using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Background service that runs every 30 minutes (or on-demand when households opt in / cancel) to:
/// 1. Expire old unclaimed runs and reclaim stale claims
/// 2. Prune cancelled household stops (BinIsOut == false) from unclaimed runs safely under atomic claim guards
/// 3. Absorb newly opted-in households into nearby open runs within 5 km
/// 4. Cluster free opted-in households by 3 km proximity into runs &amp; post when payout >= minPayoutCents
/// 5. Re-price unclaimed runs every 30 minutes
/// </summary>
public class RunGenerationService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<RunGenerationService> _logger;
    private readonly SemaphoreSlim _localPassLock = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private int _rerunRequested;
    private int _alertRetryScheduled;
    private CancellationToken _stoppingToken;
    private DateTime _lastRepriceAt = DateTime.MinValue;

    public RunGenerationService(IServiceProvider services, ILogger<RunGenerationService> logger)
    {
        _services = services;
        _logger = logger;
    }

    private const string LeaseName = "run-generation";

    private void SignalWake()
    {
        try
        {
            if (_wakeSignal.CurrentCount == 0) _wakeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            /* already signalled */
        }
    }

    /// <summary>
    /// Schedules a lightweight, alert-only follow-up retry when the runner-alert
    /// distributed lease is temporarily busy, without re-triggering the full
    /// city-wide run generation pass. Capped to 2 delayed retries so a crashed
    /// lease holder cannot spin until its 5-minute TTL expires.
    /// </summary>
    private void ScheduleAlertRetry(int attempt = 0)
    {
        if (attempt >= 2) return;
        if (Interlocked.CompareExchange(ref _alertRetryScheduled, 1, 0) != 0) return;

        var token = _stoppingToken;
        _ = Task.Run(async () =>
        {
            var retryNeeded = false;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                using var notifyScope = _services.CreateScope();
                var notif = notifyScope.ServiceProvider.GetService<NotificationService>();
                if (notif is not null)
                    await notif.SendPendingNewRunAlertsAsync(onDeferred: () => retryNeeded = true);
            }
            catch (OperationCanceledException)
            {
                retryNeeded = false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Deferred Runner alert retry failed");
            }
            finally
            {
                Interlocked.Exchange(ref _alertRetryScheduled, 0);
                if (retryNeeded && !token.IsCancellationRequested)
                    ScheduleAlertRetry(attempt + 1);
            }
        });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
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

            var wokenEarly = await _wakeSignal.WaitAsync(TimeSpan.FromMinutes(30), stoppingToken);
            if (wokenEarly)
            {
                // Brief pause so any concurrent lease holder on another replica finishes cleanly.
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    public async Task<(bool AcquiredLease, int AvailableRuns)> TriggerNowAsync(
        CancellationToken ct = default,
        bool forcePilotCollecting = false,
        bool waitIfBusy = false)
    {
        // Serialize in-process callers before touching the distributed SingletonLease so
        // concurrent requests on the same replica can never overlap or prematurely release
        // an in-flight pass's lease.
        var localAcquired = waitIfBusy
            ? await _localPassLock.WaitAsync(TimeSpan.FromSeconds(5), ct)
            : await _localPassLock.WaitAsync(TimeSpan.Zero, ct);

        if (!localAcquired)
        {
            Interlocked.Exchange(ref _rerunRequested, 1);
            SignalWake();
            using var busyScope = _services.CreateScope();
            var busyDb = busyScope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var existingAvailable = await busyDb.Runs.CountAsync(r => r.Status == "available", ct);
            return (false, existingAvailable);
        }

        var passRan = false;
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var pricing = scope.ServiceProvider.GetRequiredService<PricingService>();
            var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();

            // Unique holder per pass so even multiple instances in the same process cannot
            // re-enter or release another pass's distributed lease.
            var passHolder = Guid.NewGuid();
            var acquired = await SingletonLease.TryAcquire(db, LeaseName, TimeSpan.FromMinutes(60), holder: passHolder, ct: ct);
            if (!acquired && waitIfBusy)
            {
                // Another replica holds the distributed lease. Retry briefly so opt-in / cancel
                // changes reconcile immediately instead of waiting for the 30-minute timer.
                for (var attempt = 0; attempt < 5 && !acquired && !ct.IsCancellationRequested; attempt++)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(150), ct);
                    acquired = await SingletonLease.TryAcquire(db, LeaseName, TimeSpan.FromMinutes(60), holder: passHolder, ct: ct);
                }
            }

            if (!acquired)
            {
                Interlocked.Exchange(ref _rerunRequested, 1);
                SignalWake();
                _logger.LogDebug("Another replica holds {Lease}; queued follow-up pass", LeaseName);
                var existingAvailable = await db.Runs.CountAsync(r => r.Status == "available", ct);
                return (false, existingAvailable);
            }

            try
            {
                passRan = true;
                var minPayoutCents = ResolveMinPayoutCents(config);
                var iterations = 0;
                do
                {
                    if (!forcePilotCollecting)
                        Interlocked.Exchange(ref _rerunRequested, 0);
                    iterations++;

                    await ExpireOldRuns(db, pricing, minPayoutCents);
                    if (!forcePilotCollecting)
                    {
                        await PruneCancelledStops(db, pricing, minPayoutCents);
                    }
                    await AbsorbFullBinHouseholds(db, pricing, minPayoutCents);
                    await GenerateRuns(db, pricing, minPayoutCents, forcePilotCollecting);

                    if ((DateTime.UtcNow - _lastRepriceAt).TotalMinutes >= 30)
                    {
                        await pricing.RepriceAvailableRuns(minPayoutCents);
                        _lastRepriceAt = DateTime.UtcNow;
                    }
                }
                while (!forcePilotCollecting && iterations < 3 && Interlocked.Exchange(ref _rerunRequested, 0) == 1);

                if (Volatile.Read(ref _rerunRequested) == 1)
                {
                    SignalWake();
                }

                var availableCount = await db.Runs.CountAsync(r => r.Status == "available", ct);
                return (true, availableCount);
            }
            finally
            {
                // Hand it back rather than making the next pass wait out
                // the whole TTL. Use CancellationToken.None so a client disconnect
                // or cancellation never strands the city-wide lease for 60 minutes.
                await SingletonLease.Release(db, LeaseName, holder: passHolder, ct: CancellationToken.None);
            }
        }
        finally
        {
            _localPassLock.Release();
            // Dispatch durable DB-backed runner alerts strictly AFTER releasing both
            // SingletonLease and _localPassLock — runs even if repricing or count threw
            // after earlier runs were committed, and covers RepriceAvailableRuns promotions too.
            if (passRan)
            {
                try
                {
                    using var notifyScope = _services.CreateScope();
                    var notif = notifyScope.ServiceProvider.GetService<NotificationService>();
                    if (notif is not null)
                        await notif.SendPendingNewRunAlertsAsync(onDeferred: () => ScheduleAlertRetry(0));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to dispatch pending Runner run alerts");
                }
            }
        }
    }

    /// <summary>
    /// Removes stops belonging to households that cancelled pickup (BinIsOut == false)
    /// from any UNCLAIMED run, using durable database state (BinIsOut) and
    /// StatusClaim.TryLockUnclaimedRunForReconcile inside an atomic transaction so a
    /// concurrent runner claim can never be overwritten and multi-replica passes stay consistent.
    /// Recomputes route distance, duration, weight, centroid, AreaName, and CalculateRate.
    /// </summary>
    private async Task PruneCancelledStops(GoodSortDbContext db, PricingService pricing, int minPayoutCents)
    {
        // Load candidate non-admin-staged unclaimed stops without tracking so ExecuteUpdateAsync stays clean.
        // Admin-staged pilot stops (AdminStaged == true) stay intact while BinIsOut == false unless the
        // household explicitly cancels pickup (which clears AdminStaged in SQL).
        var candidateStops = await db.RunStops.AsNoTracking()
            .Where(s => !s.AdminStaged
                     && RunLifecycle.Unclaimed.Contains(s.Run.Status)
                     && s.Run.RunnerId == null)
            .Select(s => new { s.RunId, s.BinId })
            .ToListAsync();
        if (candidateStops.Count == 0) return;

        var binIds = candidateStops.Select(s => s.BinId).Distinct().ToList();
        var binToHh = await db.Bins.AsNoTracking()
            .Where(b => binIds.Contains(b.Id) && b.HouseholdId.HasValue)
            .ToDictionaryAsync(b => b.Id, b => b.HouseholdId!.Value);
        if (binToHh.Count == 0) return;

        var hhIds = binToHh.Values.Distinct().ToList();
        var hhStates = await db.Households.AsNoTracking()
            .Where(h => hhIds.Contains(h.Id))
            .Select(h => new { h.Id, h.BinIsOut })
            .ToDictionaryAsync(h => h.Id);

        var cancelledBinIds = new HashSet<Guid>();
        foreach (var (binId, hhId) in binToHh)
        {
            if (hhStates.TryGetValue(hhId, out var st) && !st.BinIsOut)
                cancelledBinIds.Add(binId);
        }
        if (cancelledBinIds.Count == 0) return;

        var affectedRunIds = candidateStops
            .Where(s => cancelledBinIds.Contains(s.BinId))
            .Select(s => s.RunId)
            .Distinct()
            .ToList();

        foreach (var runId in affectedRunIds)
        {
            db.ChangeTracker.Clear();
            await Atomic.RunAsync(db, async () =>
            {
                if (!await StatusClaim.TryLockUnclaimedRunForReconcile(db, runId))
                    return false;

                var run = await db.Runs
                    .Include(r => r.Stops)
                    .Include(r => r.DropPoint)
                    .FirstOrDefaultAsync(r => r.Id == runId && r.Status == "reconciling");
                if (run is null) return false;

                // Re-verify live BinIsOut inside the reconcile lock so a concurrent re-opt-in
                // cannot be pruned by a stale pre-lock read.
                var lockCandidateStops = run.Stops
                    .Where(s => !s.AdminStaged && cancelledBinIds.Contains(s.BinId))
                    .ToList();
                var toRemove = new List<RunStop>();
                if (lockCandidateStops.Count > 0)
                {
                    var lockHhIds = lockCandidateStops
                        .Select(s => binToHh.TryGetValue(s.BinId, out var hid) ? hid : (Guid?)null)
                        .Where(hid => hid.HasValue)
                        .Select(hid => hid!.Value)
                        .Distinct()
                        .ToList();
                    var liveOutMap = await db.Households.AsNoTracking()
                        .Where(h => lockHhIds.Contains(h.Id))
                        .ToDictionaryAsync(h => h.Id, h => h.BinIsOut);
                    toRemove = lockCandidateStops
                        .Where(s => binToHh.TryGetValue(s.BinId, out var hid)
                                 && liveOutMap.TryGetValue(hid, out var isOut)
                                 && !isOut)
                        .ToList();
                }

                if (toRemove.Count == 0)
                {
                    run.Status = run.EstimatedPayoutCents >= minPayoutCents ? "available" : "below_threshold";
                    if (run.Status == "below_threshold")
                        run.RunnerAlertedAt = null;
                    await db.SaveChangesAsync();
                    return false;
                }

                foreach (var stop in toRemove)
                {
                    run.Stops.Remove(stop);
                    db.RunStops.Remove(stop);
                }

                if (run.Stops.Count == 0)
                {
                    run.Status = "expired";
                    run.EstimatedContainers = 0;
                    run.EstimatedPayoutCents = 0;
                    run.EstimatedWeightKg = 0;
                    run.EstimatedDistanceKm = 0;
                    run.EstimatedDurationMin = 0;
                    run.Materials = new MaterialBreakdown();
                }
                else
                {
                    var orderedStops = run.Stops.OrderBy(s => s.Sequence).ToList();
                    for (var i = 0; i < orderedStops.Count; i++) orderedStops[i].Sequence = i;

                    run.EstimatedContainers = orderedStops.Sum(s => s.EstimatedContainers);
                    run.Materials = new MaterialBreakdown
                    {
                        Aluminium = orderedStops.Sum(s => s.Materials?.Aluminium ?? 0),
                        Pet = orderedStops.Sum(s => s.Materials?.Pet ?? 0),
                        Glass = orderedStops.Sum(s => s.Materials?.Glass ?? 0),
                        Other = orderedStops.Sum(s => s.Materials?.Other ?? 0),
                    };
                    run.EstimatedWeightKg = run.Materials.Aluminium * 0.015
                                          + run.Materials.Pet * 0.025
                                          + run.Materials.Glass * 0.300
                                          + run.Materials.Other * 0.020;
                    run.CentroidLat = orderedStops.Average(s => s.Lat);
                    run.CentroidLng = orderedStops.Average(s => s.Lng);
                    var routeDistance = run.DropPoint is not null
                        ? EstimateStopRouteDistance(orderedStops, run.DropPoint)
                        : run.EstimatedDistanceKm;
                    run.EstimatedDistanceKm = routeDistance;
                    run.EstimatedDurationMin = (int)(orderedStops.Count * 1 + routeDistance * 2 + 25);

                    var remBinIds = orderedStops.Select(s => s.BinId).Distinct().ToList();
                    var remBins = await db.Bins.AsNoTracking()
                        .Where(b => remBinIds.Contains(b.Id) && b.HouseholdId.HasValue)
                        .ToDictionaryAsync(b => b.Id, b => b.HouseholdId!.Value);
                    var remHhIds = remBins.Values.Distinct().ToList();
                    var remHhs = remHhIds.Count == 0
                        ? new Dictionary<Guid, string?>()
                        : await db.Households.AsNoTracking()
                            .Where(x => remHhIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, x => x.Suburb);
                    var suburbEntries = orderedStops
                        .Select(s => remBins.TryGetValue(s.BinId, out var hid) && remHhs.TryGetValue(hid, out var sub)
                            ? (Suburb: sub, Containers: s.EstimatedContainers)
                            : (Suburb: (string?)null, Containers: 0))
                        .Where(x => BinDayService.CanonicalSuburb(x.Suburb) is not null)
                        .ToList();
                    if (suburbEntries.Count > 0)
                        run.AreaName = RunCluster.ProximityAreaName(suburbEntries, x => x.Suburb, x => x.Containers);

                    var repriced = await pricing.CalculateRate(run);
                    run.PerContainerCents = repriced.PerContainerCents;
                    run.EstimatedPayoutCents = repriced.EstimatedPayoutCents;
                    run.PricingTier = repriced.PricingTier;
                    run.LastPricedAt = DateTime.UtcNow;
                    run.Status = run.EstimatedPayoutCents >= minPayoutCents ? "available" : "below_threshold";
                    if (run.Status == "below_threshold")
                        run.RunnerAlertedAt = null;
                }

                await db.SaveChangesAsync();
                return true;
            });
        }
        db.ChangeTracker.Clear();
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
            run.RunnerAlertedAt = null;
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
        //   joins a 3 km proximity cluster immediately (serviceable homes always; waitlisted/allocated
        //   homes once they have at least 1 scanned container and a canonical suburb).
        // - Households with BinIsOut == false are never auto-dispatched in the background; only an
        //   explicit admin pilot pass (forcePilotCollecting == true) stages serviceable homes.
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
                return forcePilotCollecting && isServiceable && (b.PendingContainers >= 1 || hh.PendingContainers >= 1);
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
                Household? binHh = null;
                if (bin.HouseholdId.HasValue)
                    households.TryGetValue(bin.HouseholdId.Value, out binHh);

                // Mark stops staged by explicit admin pilot generation without forcing
                // binHh.BinIsOut = true, so SendRunClaimedBagOutAlert still emails unnotified
                // kerbs and bag updates cannot accidentally prune admin-staged pilot runs.
                var adminStaged = forcePilotCollecting && binHh is not null && !binHh.BinIsOut;

                var stopAddress = binHh is not null && !string.IsNullOrWhiteSpace(binHh.Address)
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
                    AdminStaged = adminStaged,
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

        // Sort flaggedHouseholds descending by container count so if legacy duplicate
        // accounts exist at the same physical street address, the largest stop wins.
        var binByHhId = fullBins
            .GroupBy(b => b.HouseholdId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.PendingContainers).First());

        flaggedHouseholds = flaggedHouseholds
            .Where(h => BinStatuses.IsServiceable(h.BinStatus) || WaitlistDensity.CanAllocateSuburb(h.Suburb))
            .OrderByDescending(h => binByHhId.TryGetValue(h.Id, out var b)
                ? HouseholdCredit.EstimatedContainers(b.PendingContainers)
                : 0)
            .ThenBy(h => h.Id)
            .ToList();

        if (flaggedHouseholds.Count == 0) return;

        // Find nearby available/below_threshold runs to absorb them into
        var openRuns = await db.Runs
            .Include(r => r.Stops)
            .Include(r => r.DropPoint)
            .Where(r => RunLifecycle.Unclaimed.Contains(r.Status) && r.RunnerId == null)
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
            var orderedStops = run.Stops.OrderBy(s => s.Sequence).ToList();
            if (run.DropPoint is not null && orderedStops.Count > 0)
            {
                var routeDistance = EstimateStopRouteDistance(orderedStops, run.DropPoint);
                run.EstimatedDistanceKm = routeDistance;
                run.EstimatedDurationMin = (int)(orderedStops.Count * 1 + routeDistance * 2 + 25);
            }

            var stopSuburbs = orderedStops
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
                run.RunnerAlertedAt = null;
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

    private static double EstimateStopRouteDistance(List<RunStop> stops, Depot dropPoint)
    {
        if (stops.Count == 0) return 0;
        var total = Haversine(dropPoint.Lat, dropPoint.Lng, stops[0].Lat, stops[0].Lng);
        for (var i = 0; i < stops.Count - 1; i++)
            total += Haversine(stops[i].Lat, stops[i].Lng, stops[i + 1].Lat, stops[i + 1].Lng);
        total += Haversine(stops[^1].Lat, stops[^1].Lng, dropPoint.Lat, dropPoint.Lng);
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
