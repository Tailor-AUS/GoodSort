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
/// Pins Pass 45 backend behavior:
/// 1. PII-free campaign source sanitization (/c/&lt;slug&gt;) on GrowthEventSanitizer and /api/growth/events.
/// 2. /api/admin/live-feed aggregates topSources from campaign_landed events and surfaces clean source details.
/// 3. /api/admin/pickups/tomorrow returns seeded COEX depots, rateCard, and dropPoint/stopDetails on runs for courier manifest dispatch.
/// </summary>
public class Pass45AttributionAndDispatchTests : IClassFixture<Pass45AttributionAndDispatchTests.Pass45Host>
{
    private readonly Pass45Host _host;
    public Pass45AttributionAndDispatchTests(Pass45Host host) => _host = host;

    public class Pass45Host : WebApplicationFactory<Program>
    {
        public readonly string DbName = $"pass45-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseSetting("ConnectionStrings:goodsortdb", string.Empty);
            builder.UseSetting("JWT_SECRET", "test-only-signing-key-not-a-real-secret-0123456789");
            builder.UseSetting("COEX_CRP_ACTIVE", "false");
            builder.UseSetting("ADMIN_SEED_EMAIL", "admin@pass45.test");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<GoodSortDbContext>>();
                services.RemoveAll<GoodSortDbContext>();
                services.AddDbContext<GoodSortDbContext>(o => o.UseInMemoryDatabase(DbName));
                services.RemoveAll<IHostedService>();
            });
        }
    }

    private async Task<HttpClient> SignUpAdmin(string email)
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
        var token = (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Theory]
    [InlineData("st-lizzies", "st-lizzies")]
    [InlineData("Flyer-Moorooka", "flyer-moorooka")]
    [InlineData("fb_tarragindi", "fb_tarragindi")]
    [InlineData("a", null)]
    [InlineData("550e8400-e29b-41d4-a716-446655440000", null)]
    [InlineData("550e8400e29b41d4a716446655440000", null)]
    [InlineData("0412345678", null)]
    [InlineData("knox@tailor.au", null)]
    [InlineData("bad/path", null)]
    public void SanitizeCampaignSource_allows_slugs_and_rejects_PII_tokens(string raw, string? expected)
    {
        Assert.Equal(expected, GrowthEventSanitizer.SanitizeCampaignSource(raw));
    }

    [Fact]
    public void SanitizePath_validates_campaign_virtual_paths_strictly()
    {
        Assert.Equal("/c/st-lizzies", GrowthEventSanitizer.SanitizePath("/c/st-lizzies"));
        Assert.Equal("/c/flyer-moorooka", GrowthEventSanitizer.SanitizePath("/c/Flyer-Moorooka"));
        Assert.Null(GrowthEventSanitizer.SanitizePath("/c/550e8400-e29b-41d4-a716-446655440000"));
        Assert.Null(GrowthEventSanitizer.SanitizePath("/c/0412345678"));
        Assert.Null(GrowthEventSanitizer.SanitizePath("/c/user@example.com"));
        Assert.Null(GrowthEventSanitizer.SanitizePath("/c/a"));
    }

    [Fact]
    public async Task LiveFeed_aggregates_topSources_from_campaign_landed_events()
    {
        var admin = await SignUpAdmin("admin@pass45.test");

        var anon = _host.CreateClient();
        foreach (var (suburb, path) in new[]
        {
            ("Tarragindi", "/c/st-lizzies"),
            ("Tarragindi", "/c/st-lizzies"),
            ("Moorooka", "/c/flyer-moorooka"),
            ("Moorooka", "/c/550e8400-e29b-41d4-a716-446655440000"), // must be scrubbed to null
        })
        {
            var resp = await anon.PostAsJsonAsync("/api/growth/events", new
            {
                name = "campaign_landed",
                suburb,
                path,
            });
            Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        }

        var feed = await admin.GetFromJsonAsync<JsonElement>("/api/admin/live-feed?minutes=60&limit=50");
        var sources = feed.GetProperty("topSources").EnumerateArray().ToList();
        Assert.Equal(2, sources.Count);
        Assert.Equal("st-lizzies", sources[0].GetProperty("source").GetString());
        Assert.Equal(2, sources[0].GetProperty("events").GetInt32());
        Assert.Equal("flyer-moorooka", sources[1].GetProperty("source").GetString());
        Assert.Equal(1, sources[1].GetProperty("events").GetInt32());

        var stream = feed.GetProperty("stream").EnumerateArray().ToList();
        Assert.Contains(stream, item =>
            item.GetProperty("title").GetString() == "Landed from campaign / flyer"
            && (item.GetProperty("detail").GetString() ?? "").Contains("Source: st-lizzies"));
    }

    [Fact]
    public async Task PickupsTomorrow_returns_depots_rateCard_and_run_manifest_stopDetails()
    {
        var admin = await SignUpAdmin("admin@pass45.test");

        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
            var depot = await db.Depots.OrderBy(d => d.Name).FirstAsync();
            var hh = new Household
            {
                Name = "Hamilton Rd Place",
                Address = "14 Hamilton Rd, Moorooka QLD 4105",
                Suburb = "MOOROOKA",
                Type = "residential",
                BinStatus = BinStatuses.Collecting,
                BinIsOut = true,
                PendingContainers = 320,
                Lat = -27.535,
                Lng = 153.025,
            };
            db.Households.Add(hh);
            var bin = new Bin
            {
                Code = "GS-P45-01",
                Name = "Hamilton Rd Bin",
                Address = hh.Address,
                Lat = hh.Lat,
                Lng = hh.Lng,
                HouseholdId = hh.Id,
            };
            db.Bins.Add(bin);
            var run = new Run
            {
                AreaName = "MOOROOKA",
                Status = "available",
                DropPointId = depot.Id,
                EstimatedContainers = 320,
                PerContainerCents = 3,
                EstimatedPayoutCents = 960,
                ExpiresAt = DateTime.UtcNow.AddHours(6),
            };
            run.Stops.Add(new RunStop
            {
                BinId = bin.Id,
                Sequence = 1,
                EstimatedContainers = 320,
                Lat = hh.Lat,
                Lng = hh.Lng,
            });
            db.Runs.Add(run);
            await db.SaveChangesAsync();
        }

        var pickups = await admin.GetFromJsonAsync<JsonElement>("/api/admin/pickups/tomorrow");
        var depots = pickups.GetProperty("depots").EnumerateArray().ToList();
        Assert.True(depots.Count >= 2, "Expected seeded Yeerongpilly & Salisbury COEX depots");
        Assert.Contains(depots, d => (d.GetProperty("address").GetString() ?? "").Contains("993 Fairfield Rd"));

        var rateCard = pickups.GetProperty("rateCard");
        Assert.Equal(10, rateCard.GetProperty("sorterCents").GetInt32());
        Assert.Equal(10, rateCard.GetProperty("coexRefundCents").GetInt32());
        Assert.False(rateCard.GetProperty("crpActive").GetBoolean());

        var runs = pickups.GetProperty("runs").EnumerateArray().ToList();
        var moorookaRun = runs.Single(r => r.GetProperty("areaName").GetString() == "MOOROOKA");
        Assert.False(string.IsNullOrWhiteSpace(moorookaRun.GetProperty("dropPointName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(moorookaRun.GetProperty("dropPointAddress").GetString()));
        var stopDetails = moorookaRun.GetProperty("stopDetails").EnumerateArray().ToList();
        Assert.Single(stopDetails);
        Assert.Equal("Hamilton Rd Place", stopDetails[0].GetProperty("householdName").GetString());
        Assert.Equal("14 Hamilton Rd, Moorooka QLD 4105", stopDetails[0].GetProperty("address").GetString());
        Assert.True(stopDetails[0].GetProperty("binIsOut").GetBoolean());
    }

    [Fact]
    public async Task AdminFunnel_returns_campaignSources_and_accepts_social_events()
    {
        var admin = await SignUpAdmin("admin@pass45.test");
        var anon = _host.CreateClient();

        foreach (var (name, path) in new[]
        {
            ("campaign_landed", "/c/instagram"),
            ("campaign_landed", "/c/instagram"),
            ("campaign_landed", "/c/ig-story"),
            ("in_app_browser_detected", "/iab/instagram"),
            ("story_card_generated", "/invite"),
        })
        {
            var resp = await anon.PostAsJsonAsync("/api/growth/events", new
            {
                name,
                suburb = "Moorooka",
                path,
            });
            Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        }

        var funnel = await admin.GetFromJsonAsync<JsonElement>("/api/admin/funnel?days=30&suburb=Moorooka");
        var events = funnel.GetProperty("events");
        Assert.True(events.GetProperty("in_app_browser_detected").GetInt64() >= 1);
        Assert.True(events.GetProperty("story_card_generated").GetInt64() >= 1);

        var sources = funnel.GetProperty("campaignSources").EnumerateArray().ToList();
        Assert.Contains(sources, s => s.GetProperty("source").GetString() == "instagram" && s.GetProperty("count").GetInt64() >= 2);
        Assert.Contains(sources, s => s.GetProperty("source").GetString() == "ig-story" && s.GetProperty("count").GetInt64() >= 1);
    }
}
