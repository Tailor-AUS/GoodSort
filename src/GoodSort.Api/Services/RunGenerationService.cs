using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Background service that runs every 30 minutes to:
/// 1. Cluster collecting households (bags on kerb or scanned volume) into runs
/// 2. Post runs to marketplace when payout ≥ $20 threshold
/// 3. Add "bin on the kerb" households to nearby runs
/// 4. Re-price unclaimed runs every 30 minutes
/// 5. Expire old unclaimed runs after 24hrs
///
/// Waitlisted / allocated streets never generate a run. Scan volume is
/// optional — a collecting household that bags out on the kerb is enough.
/// </summary>
public class RunGenerationService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<RunGenerationService> _logger;
    private DateTime _lastRepriceAt = DateTime.MinValue;

    public RunGenerationService(IServiceProvider services, ILogger<RunGenerationService> logger)
    {
        _services = services;
        _logger = logger;
    }

    private const string LeaseName = "run-generation";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TriggerNowAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RunGenerationService error");
            }

            await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken);
        }
    }

    public async Task<(bool AcquiredLease, int AvailableRuns)> TriggerNowAsync(
        CancellationToken ct = default,
        bool forcePilotCollecting = false)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
        var pricing = scope.ServiceProvider.GetRequiredService<PricingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (!await SingletonLease.TryAcquire(db, LeaseName, TimeSpan.FromMinutes(60), ct: ct))
        {
            _logger.LogDebug("Another replica holds {Lease}; skipping this pass", LeaseName);
            var existingAvailable = await db.Runs.CountAsync(r => r.Status == "available", ct);
            return (false, existingAvailable);
        }

        try
        {
            var minPayoutCents = ResolveMinPayoutCents(config);
            await ExpireOldRuns(db, pricing, minPayoutCents);
            await AbsorbFullBinHouseholds(db, pricing, minPayoutCents);
            await GenerateRuns(db, pricing, minPayoutCents, forcePilotCollecting);

            if ((DateTime.UtcNow - _lastRepriceAt).TotalMinutes >= 30)
            {
                await pricing.RepriceAvailableRuns(minPayoutCents);
                _lastRepriceAt = DateTime.UtcNow;
            }

            var availableCount = await db.Runs.CountAsync(r => r.Status == "available", ct);
            return (true, availableCount);
        }
        finally
        {
            // Hand it back rather than making the next pass wait out
            // the whole TTL. Use CancellationToken.None so a client disconnect
            // or cancellation never strands the city-wide lease for 60 minutes.
            await SingletonLease.Release(db, LeaseName, ct: CancellationToken.None);
        }
    }

    public static readonly TimeSpan StaleClaimWindow = TimeSpan.FromHours(24);

    private async Task ExpireOldRuns(GoodSortDbContext db, PricingService pricing, int minPayoutCents)
    {
        var now = DateTime.UtcNow;
        var expired = await db.Runs
            .Where(r => RunLifecycle.Unclaimed.Contains(r.Status)
                     && r.ExpiresAt <= now)
            .ToListAsync();

        foreach (var run in expired)
        {
            run.Status = "expired";
            _logger.LogInformation("Expired run {RunId}", run.Id);
        }

        // Reclaim abandoned "claimed" runs that were never started within 24 hours so
        // an inactive runner can never permanently lock a suburb's household bins inside
        // RunLifecycle.HoldsBin.
        var staleCutoff = now - StaleClaimWindow;
        var staleClaimed = await db.Runs
            .Include(r => r.Stops)
            .Where(r => r.Status == "claimed"
                     && (r.ClaimedAt ?? r.CreatedAt) <= staleCutoff)
            .ToListAsync();

        foreach (var run in staleClaimed)
        {
            run.RunnerId = null;
            run.ClaimedAt = null;
            run.LastBriefedAt = null;
            if (run.ExpiresAt <= now)
            {
                run.Status = "expired";
            }
            else
            {
                var repriced = await pricing.CalculateRate(run);
                run.PerContainerCents = repriced.PerContainerCents;
                run.EstimatedPayoutCents = repriced.EstimatedPayoutCents;
                run.PricingTier = repriced.PricingTier;
                run.LastPricedAt = now;
                run.Status = repriced.EstimatedPayoutCents >= minPayoutCents
                    ? "available"
                    : "below_threshold";
            }
            _logger.LogInformation("Reclaimed stale claimed run {RunId} -> {Status}", run.Id, run.Status);
        }

        if (expired.Count > 0 || staleClaimed.Count > 0)
            await db.SaveChangesAsync();
    }

    public const int DefaultMinPayoutCents = 2000;
    public const int MinAllowedRunPayoutCents = 100;
    public const int MaxAllowedRunPayoutCents = 100_000;

    public static int ResolveMinPayoutCents(IConfiguration config) =>
        int.TryParse(config["MINIMUM_RUN_PAYOUT_CENTS"], out var mp)
        && mp is >= MinAllowedRunPayoutCents and <= MaxAllowedRunPayoutCents
            ? mp
            : DefaultMinPayoutCents;

    private async Task GenerateRuns(
        GoodSortDbContext db,
        PricingService pricing,
        int minPayoutCents,
        bool forcePilotCollecting = false)
    {
        // Find all bins with pending containers NOT already in an active run,
        // and collect every physical street address already held by ANY active/open run
        // so duplicate accounts at the same house can never spawn a second stop in another run.
        var activeBinIds = await db.RunStops
            .Where(s => RunLifecycle.HoldsBin.Contains(s.Run.Status))
            .Select(s => s.BinId)
            .Distinct()
            .ToListAsync();
        var activeRunHouseKeys = await LoadActiveRunHouseKeysAsync(db, activeBinIds);

        var excludedHouseholds = await db.Households
            .Where(h => (h.BinStatus == BinStatuses.Waitlisted || h.BinStatus == BinStatuses.Allocated)
                        && !(h.BinIsOut && h.PendingContainers >= 1 && h.Type != "unit_complex"))
            .Select(h => h.Id)
            .ToListAsync();

        var candidates = await db.Bins
            .Where(b => b.Status == "active"
                     && !activeBinIds.Contains(b.Id)
                     && (b.HouseholdId == null || !excludedHouseholds.Contains(b.HouseholdId.Value)))
            .ToListAsync();
        var householdIds = candidates.Where(b => b.HouseholdId.HasValue).Select(b => b.HouseholdId!.Value).Distinct().ToList();
        var households = await db.Households
            .Where(h => householdIds.Contains(h.Id))
            .ToDictionaryAsync(h => h.Id);

        // On-demand opt-in readiness (Uber model):
        // - Any residential household that explicitly opted in ("Request Pickup", BinIsOut == true)
        //   with at least 1 scanned container and a canonical suburb joins a 3 km proximity cluster
        //   immediately — no weekly council bin schedule or manual suburb-waitlist flip required.
        // - Households that have NOT opted in (BinIsOut == false) only enter a run if serviceable
        //   and their suburb pool reached WaitlistDensity.LiveThreshold (1,000 cans across >=3 homes)
        //   or an admin triggered a pilot pass (forcePilotCollecting == true).
        var allSuburbRows = await db.Households.AsNoTracking()
            .Where(h => h.Type != "unit_complex" && h.Suburb != null)
            .Select(h => new { h.Id, h.Suburb, h.Address, h.Street, h.PendingContainers })
            .ToListAsync();
        var dispatchableSuburbs = allSuburbRows
            .Select(r => new
            {
                Suburb = BinDayService.CanonicalSuburb(r.Suburb),
                HouseKey = WaitlistJoin.PhysicalHouseKey(r.Suburb, r.Address, r.Street) ?? r.Id.ToString("N"),
                Containers = Math.Max(0, r.PendingContainers),
            })
            .Where(r => r.Suburb is not null)
            .GroupBy(r => r.Suburb!)
            .Where(g => WaitlistDensity.CanDispatch(g.Sum(x => x.Containers), g.Select(x => x.HouseKey).Distinct().Count()))
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var readyBins = candidates
            .Where(b =>
            {
                if (b.HouseholdId is null) return b.PendingContainers >= 1;
                if (!households.TryGetValue(b.HouseholdId.Value, out var hh)) return false;
                var isServiceable = BinStatuses.IsServiceable(hh.BinStatus);
                var isUnitComplex = string.Equals(hh.Type, "unit_complex", StringComparison.OrdinalIgnoreCase);
                if (hh.BinIsOut && !isUnitComplex)
                {
                    if (isServiceable) return true;
                    return Math.Max(b.PendingContainers, hh.PendingContainers) >= 1
                        && WaitlistDensity.CanAllocateSuburb(hh.Suburb);
                }
                if (!isServiceable) return false;
                if (forcePilotCollecting) return b.PendingContainers >= 1 || hh.PendingContainers >= 1;
                var canonSuburb = BinDayService.CanonicalSuburb(hh.Suburb);
                return b.PendingContainers >= 1 && canonSuburb is not null && dispatchableSuburbs.Contains(canonSuburb);
            })
            .OrderByDescending(b => HouseholdCredit.EstimatedContainers(b.PendingContainers))
            .ToList();

        if (readyBins.Count == 0) return;

        var dropPoint = await db.Depots.FirstOrDefaultAsync();
        if (dropPoint == null) return;

        var clusters = new List<(List<Bin> Bins, string Area)>();
        foreach (var (groupBins, areaName) in RunCluster.ClusterByProximity(
            readyBins.Where(b => b.HouseholdId.HasValue),
            b => RunCluster.HasValidCoords(b.Lat, b.Lng) ? b.Lat : households[b.HouseholdId!.Value].Lat,
            b => RunCluster.HasValidCoords(b.Lat, b.Lng) ? b.Lng : households[b.HouseholdId!.Value].Lng,
            b => households[b.HouseholdId!.Value].Suburb,
            b => HouseholdCredit.EstimatedContainers(b.PendingContainers),
            RunCluster.ProximityRadiusKm))
        {
            clusters.Add((groupBins, areaName));
        }

        var publicBins = readyBins.Where(b => b.HouseholdId is null).ToList();
        var used = new HashSet<Guid>();
        foreach (var bin in publicBins)
        {
            if (used.Contains(bin.Id)) continue;
            var cluster = new List<Bin> { bin };
            used.Add(bin.Id);
            foreach (var other in publicBins)
            {
                if (used.Contains(other.Id)) continue;
                if (Haversine(bin.Lat, bin.Lng, other.Lat, other.Lng) <= 3.0)
                {
                    cluster.Add(other);
                    used.Add(other.Id);
                }
            }
            clusters.Add((cluster, ExtractSuburb(cluster[0].Address)));
        }

        var seenHouseKeys = new HashSet<string>(activeRunHouseKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var (rawCluster, areaName) in clusters)
        {
            // Deduplicate stops by physical street address across both existing active/open
            // runs and this pass's newly formed clusters so duplicate accounts at one house
            // never dispatch a Runner to identical stops at the same gate.
            var cluster = new List<Bin>();
            foreach (var bin in rawCluster)
            {
                if (bin.HouseholdId.HasValue && households.TryGetValue(bin.HouseholdId.Value, out var hhForKey))
                {
                    var key = WaitlistJoin.PhysicalHouseKey(hhForKey.Suburb, hhForKey.Address, hhForKey.Street);
                    if (key is not null && !seenHouseKeys.Add(key)) continue;
                }
                cluster.Add(bin);
            }
            if (cluster.Count == 0) continue;

            var totalContainers = cluster.Sum(b => HouseholdCredit.EstimatedContainers(b.PendingContainers));
            var centroidLat = cluster.Average(b => b.Lat);
            var centroidLng = cluster.Average(b => b.Lng);
            var routeDistance = EstimateRouteDistance(cluster, dropPoint);

            var materials = new MaterialBreakdown
            {
                Aluminium = cluster.Sum(b => b.Materials.Aluminium),
                Pet = cluster.Sum(b => b.Materials.Pet),
                Glass = cluster.Sum(b => b.Materials.Glass),
                Other = cluster.Sum(b => b.Materials.Other),
            };

            // Material focus
            var total = materials.Aluminium + materials.Pet + materials.Glass + materials.Other;
            var materialFocus = "mixed";
            if (total > 0)
            {
                if (materials.Aluminium > total * 0.6) materialFocus = "aluminium";
                else if (materials.Pet > total * 0.6) materialFocus = "pet";
                else if (materials.Glass > total * 0.6) materialFocus = "glass";
            }

            var weightKg = materials.Aluminium * 0.015
                         + materials.Pet * 0.025
                         + materials.Glass * 0.300
                         + materials.Other * 0.020;

            var durationMin = (int)(cluster.Count * 1 + routeDistance * 2 + 25);

            var run = new Run
            {
                DropPointId = dropPoint.Id,
                CentroidLat = centroidLat,
                CentroidLng = centroidLng,
                AreaName = areaName,
                MaterialFocus = materialFocus,
                EstimatedContainers = totalContainers,
                EstimatedWeightKg = weightKg,
                EstimatedDistanceKm = routeDistance,
                EstimatedDurationMin = durationMin,
                Materials = materials,
                ExpiresAt = DateTime.UtcNow.AddHours(18),
            };

            var sequence = 0;
            foreach (var bin in cluster)
            {
                var stopAddress = bin.HouseholdId.HasValue
                    && households.TryGetValue(bin.HouseholdId.Value, out var binHh)
                    && !string.IsNullOrWhiteSpace(binHh.Address)
                        ? binHh.Address
                        : bin.Address;
                run.Stops.Add(new RunStop
                {
                    BinId = bin.Id,
                    Lat = bin.Lat,
                    Lng = bin.Lng,
                    EstimatedContainers = HouseholdCredit.EstimatedContainers(bin.PendingContainers),
                    PickupInstruction = HouseholdCredit.PickupInstruction(bin.Name, stopAddress),
                    Materials = new MaterialBreakdown
                    {
                        Aluminium = bin.Materials.Aluminium,
                        Pet = bin.Materials.Pet,
                        Glass = bin.Materials.Glass,
                        Other = bin.Materials.Other,
                    },
                    Sequence = sequence++,
                });
            }

            db.Runs.Add(run);

            var result = await pricing.CalculateRate(run);
            run.PerContainerCents = result.PerContainerCents;
            run.EstimatedPayoutCents = result.EstimatedPayoutCents;
            run.PricingTier = result.PricingTier;
            run.LastPricedAt = DateTime.UtcNow;

            // Only post to marketplace if payout meets minimum
            run.Status = run.EstimatedPayoutCents >= minPayoutCents
                ? "available"
                : "below_threshold";

            _logger.LogInformation(
                "Run {RunId}: {Status} {Focus} — {Stops} stops, {Containers} containers, ${Payout} payout, {Weight:F1}kg in {Area}",
                run.Id, run.Status, materialFocus, cluster.Count, totalContainers,
                run.EstimatedPayoutCents / 100.0, weightKg, areaName);
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Households that flagged "my bin is full" get absorbed into the nearest
    /// existing unclaimed run, re-pricing it and promoting below-threshold runs
    /// once combined payout crosses the minimum threshold.
    /// </summary>
    private async Task AbsorbFullBinHouseholds(GoodSortDbContext db, PricingService pricing, int minPayoutCents)
    {
        // Find households with BinIsOut=true (user flagged "bin is full")
        // whose bin is NOT already in an active run
        // Was missing "delivering", so a bin whose containers were already in a
        // driver's vehicle counted as free and could be absorbed into a second
        // run — sending another driver to an emptied kerb.
        var activeBinIds = await db.RunStops
            .Where(s => RunLifecycle.HoldsBin.Contains(s.Run.Status))
            .Select(s => s.BinId)
            .Distinct()
            .ToListAsync();

        var fullBins = await db.Bins
            .Where(b => b.Status == "active"
                     && b.HouseholdId.HasValue
                     && !activeBinIds.Contains(b.Id))
            .ToListAsync();

        var fullHouseholdIds = fullBins.Select(b => b.HouseholdId!.Value).ToList();
        var flaggedHouseholds = await db.Households
            .Where(h => fullHouseholdIds.Contains(h.Id) && h.BinIsOut
                     && h.Type != "unit_complex"
                     && (BinStatuses.Serviceable.Contains(h.BinStatus)
                         || (h.PendingContainers >= 1 && h.Suburb != null)))
            .ToListAsync();

        flaggedHouseholds = flaggedHouseholds
            .Where(h => BinStatuses.IsServiceable(h.BinStatus) || WaitlistDensity.CanAllocateSuburb(h.Suburb))
            .ToList();

        if (flaggedHouseholds.Count == 0) return;

        // Find nearby available/below_threshold runs to absorb them into
        var openRuns = await db.Runs
            .Include(r => r.Stops)
            .Where(r => RunLifecycle.Unclaimed.Contains(r.Status))
            .ToListAsync();

        var existingStopBinIds = openRuns.SelectMany(r => r.Stops.Select(s => s.BinId)).Distinct().ToList();
        var existingStopBins = existingStopBinIds.Count == 0
            ? new Dictionary<Guid, Guid?>()
            : await db.Bins.AsNoTracking()
                .Where(b => existingStopBinIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.HouseholdId);
        var existingStopHhIds = existingStopBins.Values.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var existingStopHhs = existingStopHhIds.Count == 0
            ? new Dictionary<Guid, Household>()
            : await db.Households.AsNoTracking()
                .Where(h => existingStopHhIds.Contains(h.Id))
                .ToDictionaryAsync(h => h.Id);

        // Deduplicate physical addresses globally across ALL active/open runs (HoldsBin),
        // not just the single nearest run, so a second account at an already-scheduled address
        // never slips into another run.
        var activeRunHouseKeys = await LoadActiveRunHouseKeysAsync(db, activeBinIds);

        var touchedRuns = new HashSet<Run>();
        var absorbed = 0;
        foreach (var hh in flaggedHouseholds)
        {
            var bin = fullBins.FirstOrDefault(b => b.HouseholdId == hh.Id);
            if (bin is null) continue;
            if (!RunCluster.HasValidCoords(hh.Lat, hh.Lng)) continue;

            // Find the nearest open run within 5km
            var nearestRun = openRuns
                .Select(r => new { Run = r, Dist = Haversine(hh.Lat, hh.Lng, r.CentroidLat, r.CentroidLng) })
                .Where(x => x.Dist <= 5.0)
                .OrderBy(x => x.Dist)
                .FirstOrDefault();

            if (nearestRun is null) continue;

            var houseKey = WaitlistJoin.PhysicalHouseKey(hh.Suburb, hh.Address, hh.Street);
            if (houseKey is not null && !activeRunHouseKeys.Add(houseKey))
                continue;

            var addedContainers = HouseholdCredit.EstimatedContainers(bin.PendingContainers);

            // Add this bin as a new stop on the run. Explicit db.RunStops.Add is
            // required because RunStop.Id defaults to Guid.NewGuid() (non-empty),
            // which EF Core otherwise treats as an existing Modified row and throws
            // DbUpdateConcurrencyException on SaveChangesAsync.
            var newStop = new RunStop
            {
                RunId = nearestRun.Run.Id,
                BinId = bin.Id,
                Lat = bin.Lat,
                Lng = bin.Lng,
                EstimatedContainers = addedContainers,
                PickupInstruction = HouseholdCredit.PickupInstruction(hh.Name, hh.Address),
                Materials = new MaterialBreakdown
                {
                    Aluminium = bin.Materials.Aluminium,
                    Pet = bin.Materials.Pet,
                    Glass = bin.Materials.Glass,
                    Other = bin.Materials.Other,
                },
                Sequence = nearestRun.Run.Stops.Count,
            };
            db.RunStops.Add(newStop);
            nearestRun.Run.Stops.Add(newStop);
            existingStopBins[bin.Id] = hh.Id;
            existingStopHhs[hh.Id] = hh;

            nearestRun.Run.EstimatedContainers += addedContainers;
            nearestRun.Run.EstimatedDurationMin += 1; // +1 min for the extra stop
            nearestRun.Run.Materials.Aluminium += bin.Materials.Aluminium;
            nearestRun.Run.Materials.Pet += bin.Materials.Pet;
            nearestRun.Run.Materials.Glass += bin.Materials.Glass;
            nearestRun.Run.Materials.Other += bin.Materials.Other;
            nearestRun.Run.EstimatedWeightKg += bin.Materials.Aluminium * 0.015
                                             + bin.Materials.Pet * 0.025
                                             + bin.Materials.Glass * 0.300
                                             + bin.Materials.Other * 0.020;
            touchedRuns.Add(nearestRun.Run);

            // Keep hh.BinIsOut = true until settlement (or until the household brings
            // its bags back inside): RunLifecycle.HoldsBin already excludes this bin
            // from duplicate absorption while the run is active, and preserving BinIsOut
            // ensures a kerb-flagged household is re-clustered if an unclaimed run expires.
            absorbed++;

            _logger.LogInformation(
                "Absorbed full-bin household {HouseholdId} into run {RunId} ({Area})",
                hh.Id, nearestRun.Run.Id, nearestRun.Run.AreaName);
        }

        foreach (var run in touchedRuns)
        {
            var stopSuburbs = run.Stops
                .Select(s => existingStopBins.TryGetValue(s.BinId, out var hid)
                    && hid.HasValue
                    && existingStopHhs.TryGetValue(hid.Value, out var shh)
                        ? (Suburb: shh.Suburb, Containers: s.EstimatedContainers)
                        : (Suburb: (string?)null, Containers: 0))
                .Where(x => BinDayService.CanonicalSuburb(x.Suburb) is not null)
                .ToList();
            if (stopSuburbs.Count > 0)
            {
                run.AreaName = RunCluster.ProximityAreaName(stopSuburbs, x => x.Suburb, x => x.Containers);
            }

            var result = await pricing.CalculateRate(run);
            run.PerContainerCents = result.PerContainerCents;
            run.EstimatedPayoutCents = result.EstimatedPayoutCents;
            run.PricingTier = result.PricingTier;
            run.LastPricedAt = DateTime.UtcNow;
            if (run.Status == "below_threshold" && run.EstimatedPayoutCents >= minPayoutCents)
            {
                run.Status = "available";
            }
        }

        if (absorbed > 0)
            await db.SaveChangesAsync();
    }

    private static async Task<HashSet<string>> LoadActiveRunHouseKeysAsync(GoodSortDbContext db, List<Guid> activeBinIds)
    {
        if (activeBinIds.Count == 0) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeHhIds = await db.Bins.AsNoTracking()
            .Where(b => activeBinIds.Contains(b.Id) && b.HouseholdId.HasValue)
            .Select(b => b.HouseholdId!.Value)
            .Distinct()
            .ToListAsync();
        if (activeHhIds.Count == 0) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeHhs = await db.Households.AsNoTracking()
            .Where(h => activeHhIds.Contains(h.Id))
            .Select(h => new { h.Suburb, h.Address, h.Street })
            .ToListAsync();
        return activeHhs
            .Select(h => WaitlistJoin.PhysicalHouseKey(h.Suburb, h.Address, h.Street))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static double EstimateRouteDistance(List<Bin> bins, Depot dropPoint)
    {
        if (bins.Count == 0) return 0;
        var total = Haversine(dropPoint.Lat, dropPoint.Lng, bins[0].Lat, bins[0].Lng);
        for (var i = 0; i < bins.Count - 1; i++)
            total += Haversine(bins[i].Lat, bins[i].Lng, bins[i + 1].Lat, bins[i + 1].Lng);
        total += Haversine(bins[^1].Lat, bins[^1].Lng, dropPoint.Lat, dropPoint.Lng);
        return Math.Round(total * 1.4, 1);
    }

    private static string ExtractSuburb(string address)
    {
        var parts = address.Split(',');
        if (parts.Length >= 2)
        {
            var suburb = parts[^1].Trim().Split(' ').FirstOrDefault();
            if (!string.IsNullOrEmpty(suburb)) return suburb;
        }
        return "Nearby";
    }

    private static double Haversine(double lat1, double lng1, double lat2, double lng2)
    {
        const double R = 6371.0;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLng = (lng2 - lng1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}
