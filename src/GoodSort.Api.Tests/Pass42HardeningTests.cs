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
/// Pins Pass 42 security, concurrency, COEX rate-card, and moderation hardening:
/// 1. Dedicated per-IP rate limiting on /api/auth/verify-otp (separate bucket from /send-otp).
/// 2. Atomic single-use OTP consumption &amp; strict 5-attempt lockout under concurrent verify attempts.
/// 3. Building Syndicate moderation dedup: one member double-reporting cannot auto-hide a message;
///    two distinct peers still auto-hide; admin restore clears dedup; captain self-reject &amp;
///    last-captain rejection blocked; re-approving an approved member emits zero duplicate system rows.
/// 4. SingletonLease.TryAcquire returns false cleanly on an active held lease without throwing.
/// 5. StatusClaim.TryReleaseClaimedRun refuses releasing a run already in_progress.
/// 6. COEX 1 July 2026 SEQ rate card (8.04c handling / 18.04c gross / +7.04c net margin) across
///    CrpSettlement, /api/marketplace/overview, and /api/admin/crp-ledger.
/// </summary>
public class Pass42HardeningTests : IClassFixture<Pass42HardeningTests.Pass42Host>
{
    private readonly Pass42Host _host;
    public Pass42HardeningTests(Pass42Host host) => _host = host;

    public class Pass42Host : WebApplicationFactory<Program>
    {
        public readonly string DbName = $"pass42-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseSetting("ConnectionStrings:goodsortdb", string.Empty);
            builder.UseSetting("JWT_SECRET", "test-only-signing-key-not-a-real-secret-0123456789");
            builder.UseSetting("ADMIN_SEED_EMAIL", "admin@pass42.test");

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

    private async Task<AuthMember> SignUp(string email, string name, string? address = null, string? suburb = null)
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

        if (!string.IsNullOrWhiteSpace(address) && !string.IsNullOrWhiteSpace(suburb))
        {
            var hhRes = await client.PostAsJsonAsync("/api/households", new
            {
                name = $"{name}'s Place",
                address,
                suburb,
                type = "residential",
                lat = -27.515,
                lng = 153.031,
                councilCollectionDay = 4,
                councilArea = "Brisbane City Council",
                accessConsent = true,
            });
            Assert.Equal(HttpStatusCode.Created, hhRes.StatusCode);
            var hhId = (await hhRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var patch = await client.PatchAsJsonAsync($"/api/profiles/{profileId}", new { name, householdId = hhId });
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        return new AuthMember(client, profileId, email);
    }

    [Fact]
    public async Task Verify_otp_enforces_dedicated_per_ip_rate_limit_separate_from_send_otp()
    {
        var dbName = $"pass42-verify-rl-{Guid.NewGuid():N}";
        await using var factory = _host.WithWebHostBuilder(b =>
        {
            b.UseSetting("OTP_IP_RATE_PER_MINUTE", "2");
            b.ConfigureServices(s =>
            {
                s.RemoveAll<DbContextOptions<GoodSortDbContext>>();
                s.RemoveAll<GoodSortDbContext>();
                s.AddDbContext<GoodSortDbContext>(o => o.UseInMemoryDatabase(dbName));
            });
        });

        var client = factory.CreateClient();
        // Exhausting send-otp's 2 permits must not starve verify-otp's separate bucket.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/send-otp", new { email = "rl1@pass42.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/send-otp", new { email = "rl2@pass42.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/auth/send-otp", new { email = "rl3@pass42.test" })).StatusCode);

        // verify-otp gets its own 2-permit bucket, then returns 429 on the 3rd attempt.
        var v1 = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email = "rl1@pass42.test", code = "000000" });
        var v2 = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email = "rl2@pass42.test", code = "000000" });
        var v3 = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email = "rl1@pass42.test", code = "111111" });

        Assert.Equal(HttpStatusCode.Unauthorized, v1.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, v2.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, v3.StatusCode);
    }

    [Fact]
    public async Task Concurrent_verify_otp_redeems_code_once_and_locks_out_after_five_wrong_guesses()
    {
        var client = _host.CreateClient();
        var email = $"single-use-{Guid.NewGuid():N}@pass42.test";
        var send = await client.PostAsJsonAsync("/api/auth/send-otp", new { email });
        var code = (await send.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devCode").GetString()!;

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => _host.CreateClient().PostAsJsonAsync("/api/auth/verify-otp", new { email, code }))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));

        // 5 wrong attempts lock out the 6th attempt even with the right code
        var email2 = $"lockout-{Guid.NewGuid():N}@pass42.test";
        var send2 = await client.PostAsJsonAsync("/api/auth/send-otp", new { email = email2 });
        var code2 = (await send2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devCode").GetString()!;
        var wrong = code2 == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            var r = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email = email2, code = wrong });
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        var sixthWithReal = await client.PostAsJsonAsync("/api/auth/verify-otp", new { email = email2, code = code2 });
        Assert.Equal(HttpStatusCode.Unauthorized, sixthWithReal.StatusCode);
    }

    [Fact]
    public async Task Syndicate_deduplicates_reports_blocks_captain_self_removal_and_avoids_duplicate_join_messages()
    {
        var admin = await SignUp("admin@pass42.test", "Pass42 Admin", "10 Queen St, Brisbane City", "Brisbane City");
        var alice = await SignUp($"alice-{Guid.NewGuid():N}@pass42.test", "Alice", "Unit 1, 88 Cracknell Rd, Annerley QLD 4103", "Annerley");
        var bob = await SignUp($"bob-{Guid.NewGuid():N}@pass42.test", "Bob", "Unit 2, 88 Cracknell Rd, Annerley QLD 4103", "Annerley");
        var carol = await SignUp($"carol-{Guid.NewGuid():N}@pass42.test", "Carol", "Unit 3, 88 Cracknell Rd, Annerley QLD 4103", "Annerley");

        var aliceJoin = await (await alice.Client.PostAsync("/api/syndicates/mine/request-join", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var aliceMemberId = aliceJoin.GetProperty("myMembership").GetProperty("memberId").GetGuid();

        var bobJoin = await (await bob.Client.PostAsync("/api/syndicates/mine/request-join", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var bobMemberId = bobJoin.GetProperty("myMembership").GetProperty("memberId").GetGuid();

        var carolJoin = await (await carol.Client.PostAsync("/api/syndicates/mine/request-join", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var carolMemberId = carolJoin.GetProperty("myMembership").GetProperty("memberId").GetGuid();

        // Captain cannot remove herself / strand the building with zero captains
        var selfReject = await alice.Client.PostAsJsonAsync(
            $"/api/syndicates/mine/members/{aliceMemberId}/decision",
            new { decision = "reject" });
        Assert.Equal(HttpStatusCode.BadRequest, selfReject.StatusCode);

        // Approve Bob twice — second approve is idempotent and must not duplicate system message
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.PostAsJsonAsync($"/api/syndicates/mine/members/{bobMemberId}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.PostAsJsonAsync($"/api/syndicates/mine/members/{bobMemberId}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.PostAsJsonAsync($"/api/syndicates/mine/members/{carolMemberId}/decision", new { decision = "approve" })).StatusCode);

        var feedAfterApproves = await alice.Client.GetFromJsonAsync<JsonElement>("/api/syndicates/mine");
        var bobJoinedMsgs = feedAfterApproves.GetProperty("messages").EnumerateArray()
            .Count(m => m.GetProperty("body").GetString() == "Sorter #2 joined the building syndicate.");
        Assert.Equal(1, bobJoinedMsgs);

        // Alice posts a message; Bob reports it twice -> MUST NOT auto-hide from a single user!
        var posted = await (await alice.Client.PostAsJsonAsync("/api/syndicates/mine/messages", new { body = "Bags by the stairwell." }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var msgId = posted.GetProperty("id").GetGuid();

        var rep1 = await (await bob.Client.PostAsync($"/api/syndicates/mine/messages/{msgId}/report", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(rep1.GetProperty("duplicate").GetBoolean());
        Assert.False(rep1.GetProperty("hidden").GetBoolean());

        var rep2 = await (await bob.Client.PostAsync($"/api/syndicates/mine/messages/{msgId}/report", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(rep2.GetProperty("duplicate").GetBoolean());
        Assert.False(rep2.GetProperty("hidden").GetBoolean());

        // Second DISTINCT peer (Carol) pushes FlagCount to 2 -> auto-hides cleanly
        var rep3 = await (await carol.Client.PostAsync($"/api/syndicates/mine/messages/{msgId}/report", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(rep3.GetProperty("duplicate").GetBoolean());
        Assert.True(rep3.GetProperty("hidden").GetBoolean());

        // Admin restore clears dedup so Bob can report again if re-offending later
        var syndicateId = feedAfterApproves.GetProperty("syndicate").GetProperty("id").GetGuid();
        var restoreRes = await admin.Client.PostAsJsonAsync(
            $"/api/admin/syndicates/{syndicateId}/messages/{msgId}/moderate",
            new { action = "restore" });
        Assert.Equal(HttpStatusCode.OK, restoreRes.StatusCode);

        var repAfterRestore = await (await bob.Client.PostAsync($"/api/syndicates/mine/messages/{msgId}/report", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(repAfterRestore.GetProperty("duplicate").GetBoolean());
        Assert.False(repAfterRestore.GetProperty("hidden").GetBoolean());
    }

    [Fact]
    public async Task SingletonLease_returns_false_cleanly_on_held_lease_and_TryReleaseClaimedRun_guards_in_progress()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
        await db.Database.EnsureCreatedAsync();

        var leaseName = $"pass42-lease-{Guid.NewGuid():N}";
        var holderA = Guid.NewGuid();
        var holderB = Guid.NewGuid();
        Assert.True(await SingletonLease.TryAcquire(db, leaseName, TimeSpan.FromMinutes(30), holder: holderA));
        Assert.False(await SingletonLease.TryAcquire(db, leaseName, TimeSpan.FromMinutes(30), holder: holderB));

        var depot = new Depot { Name = "Pass42 Depot", Address = "1 Depot St", Lat = -27.53, Lng = 153.03 };
        db.Depots.Add(depot);
        var inProgressRun = new Run { DropPointId = depot.Id, Status = "in_progress", RunnerId = Guid.NewGuid() };
        db.Runs.Add(inProgressRun);
        await db.SaveChangesAsync();

        Assert.False(await StatusClaim.TryReleaseClaimedRun(
            db, inProgressRun.Id, "available", 3, 3000, 1, DateTime.UtcNow.AddHours(6)));
        Assert.Equal("in_progress", (await db.Runs.AsNoTracking().FirstAsync(r => r.Id == inProgressRun.Id)).Status);
    }

    [Fact]
    public async Task Coex_July_2026_SEQ_rate_card_is_consistent_across_public_marketplace_and_admin_ledger()
    {
        var admin = await SignUp("admin@pass42.test", "Pass42 Admin");

        var overview = await _host.CreateClient().GetFromJsonAsync<JsonElement>("/api/marketplace/overview");
        var pubCard = overview.GetProperty("rateCard");
        Assert.Equal(10.00m, pubCard.GetProperty("coexRefundCents").GetDecimal());
        Assert.Equal(8.04m, pubCard.GetProperty("coexHandlingFeeCents").GetDecimal());
        Assert.Equal(18.04m, pubCard.GetProperty("coexGrossCents").GetDecimal());

        var ledger = await admin.Client.GetFromJsonAsync<JsonElement>("/api/admin/crp-ledger");
        var adminCard = ledger.GetProperty("rateCard");
        Assert.Equal(10.00m, adminCard.GetProperty("coexRefundCents").GetDecimal());
        Assert.Equal(8.04m, adminCard.GetProperty("coexHandlingFeeCents").GetDecimal());
        Assert.Equal(18.04m, adminCard.GetProperty("coexGrossCents").GetDecimal());
        Assert.Equal(7.04m, adminCard.GetProperty("netMarginDirectCents").GetDecimal());
    }
}
