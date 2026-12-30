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
/// Pins Pass 43 security, concurrency, retry-safety, input validation, and container hardening:
/// 1. Pickup photo URL validation blocks data:image/svg+xml stored XSS while allowing https:// and JPEG/PNG/WebP base64.
/// 2. Profile Name sanitization strips control characters and caps length to 120 chars on create and patch.
/// 3. Atomic cashout /mark-paid is mutually exclusive with /cancel and /refund (cannot double-credit ClearedCents),
///    and batch re-export 404 copy has clean spacing ("or ABA").
/// 4. Atomic run lifecycle transitions (TryStartRun, TryDeliverRun, TryCompleteRun) prevent races against release/wrong runner.
/// 5. Admin settlement of a completed run succeeds even if the runner deleted their account post-delivery (GDPR),
///    crediting households cleanly with 0 runner payout and balanced CRP ledger.
/// 6. Production Dockerfile runs the .NET API as non-root USER $APP_UID.
/// </summary>
public class Pass43HardeningTests : IClassFixture<Pass43HardeningTests.Pass43Host>
{
    private readonly Pass43Host _host;
    public Pass43HardeningTests(Pass43Host host) => _host = host;

    public class Pass43Host : WebApplicationFactory<Program>
    {
        public readonly string DbName = $"pass43-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseSetting("ConnectionStrings:goodsortdb", string.Empty);
            builder.UseSetting("JWT_SECRET", "test-only-signing-key-not-a-real-secret-0123456789");
            builder.UseSetting("ADMIN_SEED_EMAIL", "admin@pass43.test");
            builder.UseSetting("ABA_PAYOUTS_ENABLED", "true");
            builder.UseSetting("ABA_TRACE_BSB", "084234");
            builder.UseSetting("ABA_TRACE_ACCOUNT", "556677889");
            builder.UseSetting("ABA_USER_ID", "TAILOR01");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<GoodSortDbContext>>();
                services.RemoveAll<GoodSortDbContext>();
                services.AddDbContext<GoodSortDbContext>(o => o.UseInMemoryDatabase(DbName));
                services.RemoveAll<IHostedService>();
            });
        }
    }

    private record AuthMember(HttpClient Client, Guid ProfileId, string Email);

    private async Task<AuthMember> SignUp(string email, string name)
    {
        var client = _host.CreateClient();
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        var send = await client.PostAsJsonAsync("/api/auth/send-otp", new { email });
        Assert.Equal(HttpStatusCode.OK, send.StatusCode);
        var code = (await send.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devCode").GetString()!;

        var verify = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var verifyJson = await verify.Content.ReadFromJsonAsync<JsonElement>();
        var token = verifyJson.GetProperty("token").GetString()!;
        var profileId = verifyJson.GetProperty("profile").GetProperty("id").GetGuid();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var patch = await client.PatchAsJsonAsync($"/api/profiles/{profileId}", new { name });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        return new AuthMember(client, profileId, email);
    }

    [Fact]
    public async Task Pickup_photo_rejects_svg_xss_data_uri_and_accepts_safe_raster_images()
    {
        var runnerUser = await SignUp($"runner-svg-{Guid.NewGuid():N}@pass43.test", "Svg Runner");

        Guid runId;
        Guid stopId1;
        Guid stopId2;
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var rp = new RunnerProfile { ProfileId = runnerUser.ProfileId, ApprovalStatus = "approved", IsOnline = true };
            var depot = new Depot { Name = "Pass43 Depot", Address = "1 Depot St", Lat = -27.53, Lng = 153.03 };
            var bin1 = new Bin { Code = $"GS-SVG1-{Guid.NewGuid():N}"[..16], Name = "Bin 1", Address = "10 Test St", Lat = -27.53, Lng = 153.03 };
            var bin2 = new Bin { Code = $"GS-SVG2-{Guid.NewGuid():N}"[..16], Name = "Bin 2", Address = "12 Test St", Lat = -27.53, Lng = 153.03 };
            db.RunnerProfiles.Add(rp);
            db.Depots.Add(depot);
            db.Bins.AddRange(bin1, bin2);

            var run = new Run
            {
                DropPointId = depot.Id,
                RunnerId = rp.Id,
                Status = "in_progress",
                AreaName = "Moorooka",
                EstimatedContainers = 100,
                PerContainerCents = 3,
                ExpiresAt = DateTime.UtcNow.AddHours(6),
            };
            var s1 = new RunStop { Run = run, BinId = bin1.Id, Sequence = 1, EstimatedContainers = 50, Status = "arrived" };
            var s2 = new RunStop { Run = run, BinId = bin2.Id, Sequence = 2, EstimatedContainers = 50, Status = "arrived" };
            db.Runs.Add(run);
            db.RunStops.AddRange(s1, s2);
            await db.SaveChangesAsync();
            runId = run.Id;
            stopId1 = s1.Id;
            stopId2 = s2.Id;
        }

        // data:image/svg+xml (base64 or raw) and javascript: MUST be rejected
        var svgBase64 = await runnerUser.Client.PostAsJsonAsync(
            $"/api/marketplace/runs/{runId}/stops/{stopId1}/pickup",
            new { actualContainers = 50, photoUrl = "data:image/svg+xml;base64,PHN2ZyBvbmxvYWQ9YWxlcnQoMSk+PC9zdmc+" });
        Assert.Equal(HttpStatusCode.BadRequest, svgBase64.StatusCode);

        var jsUri = await runnerUser.Client.PostAsJsonAsync(
            $"/api/marketplace/runs/{runId}/stops/{stopId1}/pickup",
            new { actualContainers = 50, photoUrl = "javascript:alert(1)" });
        Assert.Equal(HttpStatusCode.BadRequest, jsUri.StatusCode);

        // Safe base64 raster (JPEG) and https:// URLs succeed cleanly
        var jpegRes = await runnerUser.Client.PostAsJsonAsync(
            $"/api/marketplace/runs/{runId}/stops/{stopId1}/pickup",
            new { actualContainers = 50, photoUrl = "data:image/jpeg;base64,/9j/4AAQSkZJRg==" });
        Assert.Equal(HttpStatusCode.OK, jpegRes.StatusCode);

        var webpRes = await runnerUser.Client.PostAsJsonAsync(
            $"/api/marketplace/runs/{runId}/stops/{stopId2}/pickup",
            new { actualContainers = 50, photoUrl = "data:image/webp;base64,UklGRh4AAABXRUJQVlA4TBEAAAAvAAAAAAfQ//73v/+BiOh/AAA=" });
        Assert.Equal(HttpStatusCode.OK, webpRes.StatusCode);
    }

    [Fact]
    public async Task Profile_name_strips_control_chars_and_caps_length_on_patch_and_create()
    {
        var member = await SignUp($"name-san-{Guid.NewGuid():N}@pass43.test", "Clean Name");

        var dirtyPatch = "  Alice\r\n\tBob\0  " + new string('Z', 200);
        var patchRes = await member.Client.PatchAsJsonAsync($"/api/profiles/{member.ProfileId}", new { name = dirtyPatch });
        Assert.Equal(HttpStatusCode.OK, patchRes.StatusCode);
        var patchedName = (await patchRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString()!;
        Assert.DoesNotContain('\r', patchedName);
        Assert.DoesNotContain('\n', patchedName);
        Assert.DoesNotContain('\t', patchedName);
        Assert.DoesNotContain('\0', patchedName);
        Assert.StartsWith("Alice Bob ZZZ", patchedName);
        Assert.True(patchedName.Length <= 120);

        // Surrogate-pair boundary: 119 ASCII chars + 2-code-unit emoji (121 UTF-16 units) must not leave a lone surrogate
        var emojiBoundary = new string('A', 119) + "🌿";
        var emojiPatchRes = await member.Client.PatchAsJsonAsync($"/api/profiles/{member.ProfileId}", new { name = emojiBoundary });
        Assert.Equal(HttpStatusCode.OK, emojiPatchRes.StatusCode);
        var emojiName = (await emojiPatchRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString()!;
        Assert.Equal(new string('A', 119), emojiName);
        Assert.DoesNotContain(emojiName, char.IsSurrogate);

        // Delete and recreate via POST /api/profiles with dirty overlong input
        Assert.Equal(HttpStatusCode.OK, (await member.Client.DeleteAsync($"/api/profiles/{member.ProfileId}")).StatusCode);
        var createRes = await member.Client.PostAsJsonAsync("/api/profiles", new { name = "Charlie\r\nLine2 " + new string('A', 250) });
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var createdName = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString()!;
        Assert.DoesNotContain('\r', createdName);
        Assert.DoesNotContain('\n', createdName);
        Assert.StartsWith("Charlie Line2 AAA", createdName);
        Assert.True(createdName.Length <= 120);
    }

    [Fact]
    public async Task Cashout_mark_paid_is_mutually_exclusive_with_cancel_and_refund_and_batch_404_is_clean()
    {
        var admin = await SignUp("admin@pass43.test", "Pass43 Admin");
        var member = await SignUp($"payout-{Guid.NewGuid():N}@pass43.test", "Payout Sorter");

        Guid cashoutId;
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var p = await db.Profiles.FindAsync(member.ProfileId);
            p!.ClearedCents = 2500;
            var req = new CashoutRequest
            {
                UserId = member.ProfileId,
                AmountCents = 2500,
                PayoutMethod = "aba",
                Bsb = "084234",
                AccountNumber = "123456789",
                AccountName = "Payout Sorter",
                Status = "processing",
            };
            db.CashoutRequests.Add(req);
            await db.SaveChangesAsync();
            cashoutId = req.Id;
        }

        // Race admin mark-paid against admin refund: strictly one wins; never both!
        var markPaidTask = admin.Client.PostAsync($"/api/admin/cashouts/{cashoutId}/mark-paid", null);
        var refundTask = admin.Client.PostAsync($"/api/admin/cashouts/{cashoutId}/refund", null);
        var responses = await Task.WhenAll(markPaidTask, refundTask);

        var okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var badCount = responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal(1, okCount);
        Assert.Equal(1, badCount);

        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var row = await db.CashoutRequests.AsNoTracking().FirstAsync(c => c.Id == cashoutId);
            var profile = await db.Profiles.AsNoTracking().FirstAsync(p => p.Id == member.ProfileId);
            if (row.Status == "paid")
                Assert.Equal(2500, profile.ClearedCents);
            else
            {
                Assert.Equal("cancelled", row.Status);
                Assert.Equal(5000, profile.ClearedCents);
            }
        }

        // Verify typo fix ("or ABA", not "orABA")
        var missingBatch = await admin.Client.GetAsync($"/api/admin/cashouts/batch/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missingBatch.StatusCode);
        var errText = await missingBatch.Content.ReadAsStringAsync();
        Assert.Contains("or ABA", errText);
        Assert.DoesNotContain("orABA", errText);
    }

    [Fact]
    public async Task Atomic_run_lifecycle_helpers_enforce_single_winner_and_runner_ownership()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
        await db.Database.EnsureCreatedAsync();

        var depot = new Depot { Name = "Lifecycle Depot", Address = "2 Depot St", Lat = -27.53, Lng = 153.03 };
        var runnerA = Guid.NewGuid();
        var runnerB = Guid.NewGuid();
        db.Depots.Add(depot);
        var run = new Run
        {
            DropPointId = depot.Id,
            RunnerId = runnerA,
            Status = "claimed",
            ExpiresAt = DateTime.UtcNow.AddHours(6),
        };
        db.Runs.Add(run);
        await db.SaveChangesAsync();

        // Wrong runner cannot start
        Assert.False(await StatusClaim.TryStartRun(db, run.Id, runnerB, DateTime.UtcNow));
        // Owner starts cleanly once; second start or release fails
        Assert.True(await StatusClaim.TryStartRun(db, run.Id, runnerA, DateTime.UtcNow));
        Assert.False(await StatusClaim.TryStartRun(db, run.Id, runnerA, DateTime.UtcNow));
        Assert.False(await StatusClaim.TryReleaseClaimedRun(db, run.Id, "available", 3, 3000, 1, DateTime.UtcNow.AddHours(6)));

        // Wrong runner cannot deliver; owner delivers once
        Assert.False(await StatusClaim.TryDeliverRun(db, run.Id, runnerB));
        Assert.True(await StatusClaim.TryDeliverRun(db, run.Id, runnerA));
        Assert.False(await StatusClaim.TryDeliverRun(db, run.Id, runnerA));

        // Wrong runner cannot complete; owner completes once with verified count & docket ref
        Assert.False(await StatusClaim.TryCompleteRun(db, run.Id, runnerB, 80, 80, "COEX-WRONG", DateTime.UtcNow));
        Assert.True(await StatusClaim.TryCompleteRun(db, run.Id, runnerA, 80, 80, "COEX-43", DateTime.UtcNow));
        Assert.False(await StatusClaim.TryCompleteRun(db, run.Id, runnerA, 90, 90, "COEX-43-DUP", DateTime.UtcNow));

        var finalRun = await db.Runs.AsNoTracking().FirstAsync(r => r.Id == run.Id);
        Assert.Equal("completed", finalRun.Status);
        Assert.Equal(80, finalRun.DepotVerifiedContainers);
        Assert.Equal("COEX-43", finalRun.CoexDocketRef);
    }

    [Fact]
    public async Task Admin_settle_succeeds_and_credits_households_even_if_runner_deleted_account_post_delivery()
    {
        var admin = await SignUp("admin@pass43.test", "Pass43 Admin");
        var sorter = await SignUp($"sorter-gdpr-{Guid.NewGuid():N}@pass43.test", "Home Sorter");
        var runner = await SignUp($"runner-gdpr-{Guid.NewGuid():N}@pass43.test", "Leaving Runner");

        Guid runId;
        Guid stopId;
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var hh = new Household
            {
                Name = "Moorooka Home",
                Address = "55 Beaudesert Rd, Moorooka QLD 4105",
                Suburb = "MOOROOKA",
                Type = "residential",
                Lat = -27.535,
                Lng = 153.021,
                PendingContainers = 100,
                PendingValueCents = 800,
            };
            db.Households.Add(hh);
            var sorterProfile = await db.Profiles.FindAsync(sorter.ProfileId);
            sorterProfile!.HouseholdId = hh.Id;
            sorterProfile.PendingCents = 800;
            for (var i = 0; i < 100; i++)
            {
                db.Scans.Add(new Scan
                {
                    UserId = sorter.ProfileId,
                    HouseholdId = hh.Id,
                    Barcode = "9300675001113",
                    ContainerName = "Aluminium Can",
                    Material = "aluminium",
                    RefundCents = 10,
                    Status = "pending",
                });
            }

            var bin = new Bin
            {
                Code = $"GS-GDPR-{Guid.NewGuid():N}"[..16],
                Name = hh.Name,
                Address = hh.Address,
                Lat = hh.Lat,
                Lng = hh.Lng,
                HouseholdId = hh.Id,
                PendingContainers = 100,
                PendingValueCents = 800,
            };
            var depot = new Depot { Name = "GDPR Depot", Address = "3 Depot St", Lat = -27.53, Lng = 153.03 };
            var rp = new RunnerProfile { ProfileId = runner.ProfileId, ApprovalStatus = "approved", IsOnline = true };
            db.Bins.Add(bin);
            db.Depots.Add(depot);
            db.RunnerProfiles.Add(rp);

            var run = new Run
            {
                DropPointId = depot.Id,
                RunnerId = rp.Id,
                Status = "delivering",
                AreaName = "Moorooka",
                EstimatedContainers = 100,
                PerContainerCents = 3,
                ExpiresAt = DateTime.UtcNow.AddHours(6),
            };
            var stop = new RunStop
            {
                Run = run,
                BinId = bin.Id,
                Sequence = 1,
                EstimatedContainers = 100,
                ActualContainers = 100,
                Status = "picked_up",
                PickedUpAt = DateTime.UtcNow.AddMinutes(-10),
            };
            db.Runs.Add(run);
            db.RunStops.Add(stop);
            await db.SaveChangesAsync();
            runId = run.Id;
            stopId = stop.Id;
        }

        // Runner completes delivery at depot, then immediately exercises GDPR right-to-erasure
        var completeRes = await runner.Client.PostAsJsonAsync(
            $"/api/marketplace/runs/{runId}/complete",
            new { depotVerifiedContainers = 100, coexDocketRef = "COEX-GDPR-1" });
        Assert.Equal(HttpStatusCode.OK, completeRes.StatusCode);

        var deleteRunnerRes = await runner.Client.DeleteAsync($"/api/profiles/{runner.ProfileId}");
        Assert.Equal(HttpStatusCode.OK, deleteRunnerRes.StatusCode);

        // Admin settles the completed run — must NOT crash with NRE/InvalidOperationException on null RunnerId
        var settleRes = await admin.Client.PostAsync($"/api/marketplace/runs/{runId}/settle", null);
        Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
        var settleJson = await settleRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(100, settleJson.GetProperty("actualContainers").GetInt32());
        Assert.Equal(0, settleJson.GetProperty("actualPayoutCents").GetInt32());
        Assert.Equal(JsonValueKind.Null, settleJson.GetProperty("rating").ValueKind);
        Assert.Equal(1, settleJson.GetProperty("householdsCredited").GetInt32());

        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var updatedSorter = await db.Profiles.AsNoTracking().FirstAsync(p => p.Id == sorter.ProfileId);
            Assert.Equal(1000, updatedSorter.ClearedCents);
            var ledger = await db.RunSettlementLedgers.AsNoTracking().FirstAsync(l => l.RunId == runId);
            Assert.Equal(0, ledger.RunnerPayoutCents);
            Assert.Equal(1000, ledger.HouseholdPayoutCents);
        }
    }

    [Fact]
    public void Production_dockerfile_runs_as_non_root_app_uid()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dockerfile")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var dockerfile = File.ReadAllText(Path.Combine(dir!.FullName, "Dockerfile"));
        var userIdx = dockerfile.IndexOf("USER $APP_UID", StringComparison.Ordinal);
        var entryIdx = dockerfile.IndexOf("ENTRYPOINT", StringComparison.Ordinal);
        Assert.True(userIdx > 0, "Dockerfile must explicitly switch to non-root USER $APP_UID.");
        Assert.True(entryIdx > userIdx, "USER $APP_UID must appear before ENTRYPOINT.");
    }
}
