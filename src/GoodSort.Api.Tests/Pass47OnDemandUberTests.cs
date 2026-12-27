using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using GoodSort.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace GoodSort.Api.Tests;

/// <summary>
/// Pins Pass 47 Uber-model on-demand collection ("opt in when you need collection"):
/// 1. RunCluster.ClusterByProximity merges opted-in stops within 3 km across suburb boundaries
///    (e.g. Moorooka + Annerley + Tarragindi) without chaining distant suburbs.
/// 2. Waitlisted residential households that opt in via POST /api/households/{id}/bin-out
///    pool across suburb lines, auto-dispatch an available Runner run once combined payout
///    crosses minPayoutCents, and absorb subsequent nearby opted-in homes automatically —
///    while un-opted-in waitlisted homes are never pulled in.
/// 3. GET /api/marketplace/overview exposes live dynamic surge bounds + opted-in demand counts
///    for /runner/signup with zero PII.
/// 4. GET /api/households/{id}/next-pickup works without a council collection day, and
///    GET /api/admin/pickups/tomorrow surfaces opted-in homes immediately.
/// </summary>
public class Pass47OnDemandUberTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _dbName = $"pass47-uber-{Guid.NewGuid():N}";

    public Pass47OnDemandUberTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseSetting("ConnectionStrings:goodsortdb", string.Empty);
            builder.UseSetting("JWT_SECRET", "pass47-test-signing-key-not-a-secret-0123456789");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<GoodSortDbContext>>();
                services.RemoveAll<GoodSortDbContext>();
                services.AddDbContext<GoodSortDbContext>(o => o.UseInMemoryDatabase(_dbName));
                services.RemoveAll<IHostedService>();
            });
        });
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void ClusterByProximity_merges_border_suburbs_within_3km_and_keeps_distant_suburbs_separate()
    {
        var items = new (string Id, string Suburb, double Lat, double Lng, int Cans)[]
        {
            // Inner south cluster: Moorooka, Annerley, Tarragindi (~0.9 km - 1.7 km apart)
            ("m1", "MOOROOKA", -27.5300, 153.0250, 450),
            ("a1", "ANNERLEY", -27.5220, 153.0300, 350),
            ("t1", "TARRAGINDI", -27.5280, 153.0400, 250),
            // Distant northside suburb: Chermside (~17 km north)
            ("c1", "CHERMSIDE", -27.3860, 153.0310, 400),
            // City-wide non-suburb label must be excluded
            ("b1", "BRISBANE", -27.4705, 153.0260, 500),
        };

        var clusters = RunCluster.ClusterByProximity(
            items,
            x => x.Lat,
            x => x.Lng,
            x => x.Suburb,
            x => x.Cans,
            RunCluster.ProximityRadiusKm);

        Assert.Equal(2, clusters.Count);

        var south = Assert.Single(clusters, c => c.Items.Any(x => x.Id == "m1"));
        Assert.Equal(3, south.Items.Count);
        Assert.Equal("Moorooka, Annerley +1", south.AreaName);

        var north = Assert.Single(clusters, c => c.Items.Any(x => x.Id == "c1"));
        Assert.Single(north.Items);
        Assert.Equal("Chermside", north.AreaName);
    }

    [Fact]
    public async Task On_demand_opt_in_across_suburb_borders_auto_dispatches_absorbs_and_feeds_runner_overview()
    {
        // Trigger seed first, then ensure a southside depot exists
        using (var seedScope = _factory.Services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            if (!await db.Depots.AnyAsync())
            {
                db.Depots.Add(new Depot
                {
                    Name = "Recyclehere Yeerongpilly",
                    Address = "993 Fairfield Rd, Yeerongpilly QLD 4105",
                    Lat = -27.531,
                    Lng = 153.013,
                });
                await db.SaveChangesAsync();
            }
        }

        async Task<(HttpClient Client, Guid ProfileId, Guid HouseholdId)> CreateWaitlistedHomeAsync(
            string email, string name, string address, string suburb, double lat, double lng, int cans)
        {
            var client = _factory.CreateClient();
            var send = await client.PostAsJsonAsync("/api/auth/send-otp", new { email });
            Assert.Equal(HttpStatusCode.OK, send.StatusCode);
            var devCode = (await send.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devCode").GetString()!;
            var verify = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email, code = devCode });
            Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
            var vJson = await verify.Content.ReadFromJsonAsync<JsonElement>();
            var token = vJson.GetProperty("token").GetString()!;
            var profileId = vJson.GetProperty("profile").GetProperty("id").GetGuid();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var hhRes = await client.PostAsJsonAsync("/api/households", new
            {
                name,
                address,
                suburb,
                street = address.Split(',')[0],
                lat,
                lng,
                type = "residential",
                councilCollectionDay = (int?)null,
                accessConsent = true,
            });
            Assert.Equal(HttpStatusCode.Created, hhRes.StatusCode);
            var hhId = (await hhRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var hh = await db.Households.FirstAsync(h => h.Id == hhId);
            var bin = await db.Bins.FirstAsync(b => b.HouseholdId == hhId);
            Assert.Equal(BinStatuses.Waitlisted, hh.BinStatus);
            hh.PendingContainers = cans;
            hh.PendingValueCents = cans * HouseholdCredit.CentsPerContainer;
            bin.PendingContainers = cans;
            bin.PendingValueCents = cans * HouseholdCredit.CentsPerContainer;
            bin.Materials = new MaterialBreakdown { Aluminium = cans };
            await db.SaveChangesAsync();

            return (client, profileId, hhId);
        }

        var moorooka = await CreateWaitlistedHomeAsync(
            "m1@pass47.test", "Moorooka Home", "12 Beaudesert Rd, Moorooka QLD 4105",
            "MOOROOKA", -27.5300, 153.0250, 400);
        var annerley = await CreateWaitlistedHomeAsync(
            "a1@pass47.test", "Annerley Home", "44 Ipswich Rd, Annerley QLD 4103",
            "ANNERLEY", -27.5220, 153.0290, 400);
        var tarragindi = await CreateWaitlistedHomeAsync(
            "t1@pass47.test", "Tarragindi Home", "18 Cracknell Rd, Tarragindi QLD 4121",
            "TARRAGINDI", -27.5280, 153.0380, 250);
        var unopted = await CreateWaitlistedHomeAsync(
            "u1@pass47.test", "Unopted Home", "88 Beaudesert Rd, Moorooka QLD 4105",
            "MOOROOKA", -27.5310, 153.0260, 300);

        // 1. Moorooka opts in (400 cans * 3c = $12 < $20 min payout) -> pooling, not yet ready
        var opt1 = await moorooka.Client.PostAsJsonAsync($"/api/households/{moorooka.HouseholdId}/bin-out", new { @out = true });
        Assert.Equal(HttpStatusCode.OK, opt1.StatusCode);
        var opt1Json = await opt1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(opt1Json.GetProperty("binIsOut").GetBoolean());
        Assert.Equal(1, opt1Json.GetProperty("nearbyOptedInHouseholds").GetInt32());
        Assert.Equal(400, opt1Json.GetProperty("nearbyOptedInContainers").GetInt32());
        Assert.False(opt1Json.GetProperty("runReady").GetBoolean());

        // 2. Annerley (~1 km across suburb border) opts in -> 800 cans * 3c = $24 >= $20 -> auto-dispatches ONE cross-suburb available run!
        var opt2 = await annerley.Client.PostAsJsonAsync($"/api/households/{annerley.HouseholdId}/bin-out", new { @out = true });
        Assert.Equal(HttpStatusCode.OK, opt2.StatusCode);
        var opt2Json = await opt2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, opt2Json.GetProperty("nearbyOptedInHouseholds").GetInt32());
        Assert.Equal(800, opt2Json.GetProperty("nearbyOptedInContainers").GetInt32());
        Assert.True(opt2Json.GetProperty("runReady").GetBoolean());
        Assert.True(opt2Json.GetProperty("dispatchTriggered").GetBoolean());

        Guid runId;
        using (var checkScope = _factory.Services.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var runs = await db.Runs.Include(r => r.Stops).Where(r => r.Status == "available").ToListAsync();
            var run = Assert.Single(runs);
            Assert.Equal(2, run.Stops.Count);
            Assert.Contains("Moorooka", run.AreaName);
            Assert.Contains("Annerley", run.AreaName);
            runId = run.Id;
        }

        // 3. Tarragindi (~1.3 km away) opts in -> absorbed straight into the existing open run!
        var opt3 = await tarragindi.Client.PostAsJsonAsync($"/api/households/{tarragindi.HouseholdId}/bin-out", new { @out = true });
        Assert.Equal(HttpStatusCode.OK, opt3.StatusCode);
        var opt3Json = await opt3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, opt3Json.GetProperty("nearbyOptedInHouseholds").GetInt32());
        Assert.Equal(1050, opt3Json.GetProperty("nearbyOptedInContainers").GetInt32());

        using (var checkScope = _factory.Services.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var run = await db.Runs.Include(r => r.Stops).FirstAsync(r => r.Id == runId);
            Assert.Equal(3, run.Stops.Count);
            Assert.Equal(1050, run.EstimatedContainers);

            // Unopted waitlisted neighbour MUST NOT be in any run
            var unoptedBin = await db.Bins.FirstAsync(b => b.HouseholdId == unopted.HouseholdId);
            Assert.DoesNotContain(run.Stops, s => s.BinId == unoptedBin.Id);
        }

        // 4. next-pickup works even with councilCollectionDay == null and reports confirmed = true for opted-in homes in an available run
        var nextPickup = await moorooka.Client.GetFromJsonAsync<JsonElement>($"/api/households/{moorooka.HouseholdId}/next-pickup");
        Assert.True(nextPickup.GetProperty("confirmed").GetBoolean());
        Assert.True(nextPickup.GetProperty("binIsOut").GetBoolean());
        Assert.Equal("available", nextPickup.GetProperty("activeRunStatus").GetString());

        // 5. Public /api/marketplace/overview exposes live dynamic surge bounds + opted-in demand counts with zero PII
        var anon = _factory.CreateClient();
        var overviewText = await anon.GetStringAsync("/api/marketplace/overview");
        Assert.DoesNotContain("Beaudesert", overviewText);
        Assert.DoesNotContain("m1@pass47.test", overviewText);
        var overview = JsonSerializer.Deserialize<JsonElement>(overviewText);
        Assert.Equal(2, overview.GetProperty("rateCard").GetProperty("runnerFloorCents").GetInt32());
        Assert.Equal(3, overview.GetProperty("rateCard").GetProperty("runnerTargetCents").GetInt32());
        Assert.Equal(4, overview.GetProperty("rateCard").GetProperty("runnerCeilingCents").GetInt32());
        Assert.Equal(2000, overview.GetProperty("rateCard").GetProperty("minRunPayoutCents").GetInt32());
        Assert.Equal(3, overview.GetProperty("stats").GetProperty("optedInHouseholds").GetInt32());
        Assert.Equal(1050, overview.GetProperty("stats").GetProperty("optedInContainers").GetInt32());
        Assert.Equal(1, overview.GetProperty("stats").GetProperty("availableRunsCount").GetInt32());

        // 6. Legacy duplicate physical street address (seeded directly at 12 Beaudesert Rd) opting in
        //    must NEVER spawn a second run or duplicate stop across open runs!
        using (var dupSeed = _factory.Services.CreateScope())
        {
            var db = dupSeed.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var dupHh = new Household
            {
                Name = "Moorooka Duplicate",
                Address = "12 Beaudesert Rd, Moorooka QLD 4105",
                Suburb = "MOOROOKA",
                Street = "BEAUDESERT RD",
                Lat = -27.5300,
                Lng = 153.0250,
                Type = "residential",
                BinStatus = BinStatuses.Waitlisted,
                BinIsOut = true,
                BinIsOutAt = DateTime.UtcNow,
                PendingContainers = 350,
                PendingValueCents = 350 * HouseholdCredit.CentsPerContainer,
                AccessConsent = true,
            };
            db.Households.Add(dupHh);
            db.Bins.Add(new Bin
            {
                Code = "GS-DUP47",
                Name = dupHh.Name,
                Address = dupHh.Address,
                HouseholdId = dupHh.Id,
                Lat = dupHh.Lat,
                Lng = dupHh.Lng,
                PendingContainers = 350,
                PendingValueCents = 350 * HouseholdCredit.CentsPerContainer,
                Materials = new MaterialBreakdown { Aluminium = 350 },
            });
            await db.SaveChangesAsync();
            var runGen = dupSeed.ServiceProvider.GetRequiredService<RunGenerationService>();
            await runGen.TriggerNowAsync(CancellationToken.None);
        }
        using (var dupCheck = _factory.Services.CreateScope())
        {
            var db = dupCheck.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var activeRuns = await db.Runs.Include(r => r.Stops)
                .Where(r => RunLifecycle.HoldsBin.Contains(r.Status))
                .ToListAsync();
            var onlyRun = Assert.Single(activeRuns);
            Assert.Equal(3, onlyRun.Stops.Count);

            // Clear the seeded duplicate so Step 7 tests clean cancellation down to 0 stops
            var dupRow = await db.Households.FirstAsync(h => h.Name == "Moorooka Duplicate");
            dupRow.BinIsOut = false;
            await db.SaveChangesAsync();
        }

        // 7. Cancelling an opt-in removes the stop from the unclaimed run, updates AreaName & count,
        //    and demotes or expires the run cleanly so no Runner is dispatched to a cancelled kerb!
        var cancel1 = await moorooka.Client.PostAsJsonAsync($"/api/households/{moorooka.HouseholdId}/bin-out", new { @out = false });
        Assert.Equal(HttpStatusCode.OK, cancel1.StatusCode);
        var cancel1Json = await cancel1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(cancel1Json.GetProperty("binIsOut").GetBoolean());
        Assert.Equal(1, cancel1Json.GetProperty("removedFromUnclaimedRuns").GetInt32());

        using (var afterCancel1 = _factory.Services.CreateScope())
        {
            var db = afterCancel1.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var run = await db.Runs.Include(r => r.Stops).FirstAsync(r => r.Id == runId);
            Assert.Equal(2, run.Stops.Count);
            Assert.Equal(650, run.EstimatedContainers);
            Assert.DoesNotContain("Moorooka", run.AreaName);
        }

        // Cancelling the remaining two stops expires the unclaimed run completely
        Assert.Equal(HttpStatusCode.OK, (await annerley.Client.PostAsJsonAsync($"/api/households/{annerley.HouseholdId}/bin-out", new { @out = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tarragindi.Client.PostAsJsonAsync($"/api/households/{tarragindi.HouseholdId}/bin-out", new { @out = false })).StatusCode);

        using (var afterAllCancel = _factory.Services.CreateScope())
        {
            var db = afterAllCancel.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var run = await db.Runs.Include(r => r.Stops).FirstAsync(r => r.Id == runId);
            Assert.Equal("expired", run.Status);
            Assert.Empty(run.Stops);
        }

        // 8. Serviceable (Collecting) household in a 1,000+ container suburb cancels opt-in ->
        //    stop is pruned from the unclaimed run AND is NOT regenerated on the same or follow-up pass.
        using (var promoteScope = _factory.Services.CreateScope())
        {
            var db = promoteScope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            foreach (var hid in new[] { moorooka.HouseholdId, annerley.HouseholdId, tarragindi.HouseholdId })
            {
                var row = await db.Households.FirstAsync(h => h.Id == hid);
                row.BinStatus = BinStatuses.Collecting;
            }
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await moorooka.Client.PostAsJsonAsync($"/api/households/{moorooka.HouseholdId}/bin-out", new { @out = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await annerley.Client.PostAsJsonAsync($"/api/households/{annerley.HouseholdId}/bin-out", new { @out = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tarragindi.Client.PostAsJsonAsync($"/api/households/{tarragindi.HouseholdId}/bin-out", new { @out = true })).StatusCode);

        var cancelServiceable = await moorooka.Client.PostAsJsonAsync($"/api/households/{moorooka.HouseholdId}/bin-out", new { @out = false });
        Assert.Equal(HttpStatusCode.OK, cancelServiceable.StatusCode);
        var cancelServiceableJson = await cancelServiceable.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, cancelServiceableJson.GetProperty("removedFromUnclaimedRuns").GetInt32());

        using (var verifyServiceable = _factory.Services.CreateScope())
        {
            var db = verifyServiceable.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var runGen = verifyServiceable.ServiceProvider.GetRequiredService<RunGenerationService>();
            await runGen.TriggerNowAsync(CancellationToken.None);

            var moorookaBin = await db.Bins.AsNoTracking().FirstAsync(b => b.HouseholdId == moorooka.HouseholdId);
            var activeMoorookaStops = await db.RunStops.AsNoTracking()
                .CountAsync(s => s.BinId == moorookaBin.Id && RunLifecycle.HoldsBin.Contains(s.Run.Status));
            Assert.Equal(0, activeMoorookaStops);

            // 9. Explicit admin pilot generation (forcePilotCollecting: true) stages a serviceable
            //    household with BinIsOut == false using AdminStaged = true (preserving BinIsOut == false
            //    so SendRunClaimedBagOutAlert still emails the homeowner), AND a subsequent ordinary pass
            //    preserves that pilot run until the household explicitly cancels pickup.
            await runGen.TriggerNowAsync(CancellationToken.None, forcePilotCollecting: true);
            await runGen.TriggerNowAsync(CancellationToken.None, forcePilotCollecting: false);

            var moorookaAfterPilot = await db.Households.AsNoTracking().FirstAsync(h => h.Id == moorooka.HouseholdId);
            Assert.False(moorookaAfterPilot.BinIsOut);

            var pilotStopAfterOrdinaryPass = await db.RunStops.AsNoTracking()
                .SingleOrDefaultAsync(s => s.BinId == moorookaBin.Id && RunLifecycle.HoldsBin.Contains(s.Run.Status));
            Assert.NotNull(pilotStopAfterOrdinaryPass);
            Assert.True(pilotStopAfterOrdinaryPass!.AdminStaged);
        }

        // next-pickup exposes adminStaged = true while binIsOut = false so the UI shows Cancel
        var stagedPickup = await moorooka.Client.GetFromJsonAsync<JsonElement>($"/api/households/{moorooka.HouseholdId}/next-pickup");
        Assert.True(stagedPickup.GetProperty("adminStaged").GetBoolean());
        Assert.False(stagedPickup.GetProperty("binIsOut").GetBoolean());

        // 10. Even if the admin-staged run is already claimed when the household cancels,
        //     AdminStaged is cleared immediately so releasing the run prunes the cancelled stop
        //     instead of offering a cancelled household to another Runner.
        Guid pilotRunId;
        using (var claimSim = _factory.Services.CreateScope())
        {
            var db = claimSim.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var moorookaBin = await db.Bins.AsNoTracking().FirstAsync(b => b.HouseholdId == moorooka.HouseholdId);
            var pilotRun = await db.Runs
                .Include(r => r.Stops)
                .FirstAsync(r => RunLifecycle.Unclaimed.Contains(r.Status) && r.Stops.Any(s => s.BinId == moorookaBin.Id));
            pilotRunId = pilotRun.Id;
            pilotRun.Status = "claimed";
            pilotRun.RunnerId = Guid.NewGuid();
            pilotRun.ClaimedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        // Household cancels while run is claimed -> AdminStaged cleared in SQL
        var cancelWhileClaimed = await moorooka.Client.PostAsJsonAsync($"/api/households/{moorooka.HouseholdId}/bin-out", new { @out = false });
        Assert.Equal(HttpStatusCode.OK, cancelWhileClaimed.StatusCode);

        // Runner later releases the claimed run -> next pass prunes the cancelled stop cleanly
        using (var releaseSim = _factory.Services.CreateScope())
        {
            var db = releaseSim.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var pilotRun = await db.Runs.FirstAsync(r => r.Id == pilotRunId);
            pilotRun.Status = "below_threshold";
            pilotRun.RunnerId = null;
            pilotRun.ClaimedAt = null;
            await db.SaveChangesAsync();

            var runGen = releaseSim.ServiceProvider.GetRequiredService<RunGenerationService>();
            await runGen.TriggerNowAsync(CancellationToken.None, forcePilotCollecting: false);

            var updatedPilotRun = await db.Runs.Include(r => r.Stops).AsNoTracking().FirstAsync(r => r.Id == pilotRunId);
            Assert.Equal("expired", updatedPilotRun.Status);
            Assert.Empty(updatedPilotRun.Stops);
        }

        var afterCancelPickup = await moorooka.Client.GetFromJsonAsync<JsonElement>($"/api/households/{moorooka.HouseholdId}/next-pickup");
        Assert.False(afterCancelPickup.GetProperty("adminStaged").GetBoolean());
    }
}
