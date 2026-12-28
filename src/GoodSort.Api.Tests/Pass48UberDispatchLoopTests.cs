using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using GoodSort.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GoodSort.Api.Tests;

/// <summary>
/// Pins Pass 48 two-sided Uber on-demand dispatch loop:
/// 1. SelectEligibleRunnersForAlert filters approval, 4-hour cooldown, active runs, and
///    service radius, picking the single highest-payout matching run per runner.
/// 2. BuildNewRunAvailableEmail omits PII, escapes HTML, strips CR/LF, and links to /runner.
/// 3. BuildRunClaimedHouseholdEmail distinguishes opted-in homes (BinIsOut == true) from
///    unnotified pilot-staged homes (BinIsOut == false).
/// 4. SendNewRunAvailableToRunners never stamps LastNudgedAt when ACS is unconfigured.
/// 5. PickupReminderService.LoadCandidateHouseholdsAsync includes opted-in waitlisted homes
///    on claimed runs while excluding un-opted waitlisted homes.
/// </summary>
public class Pass48UberDispatchLoopTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SelectEligibleRunnersForAlert_filters_approval_cooldown_active_run_and_radius_and_picks_highest_payout()
    {
        var moorookaRun = new Run
        {
            Status = "available",
            RunnerId = null,
            AreaName = "Moorooka & Annerley",
            CentroidLat = -27.5300,
            CentroidLng = 153.0250,
            EstimatedContainers = 800,
            EstimatedPayoutCents = 2400,
            ExpiresAt = Now.AddHours(6),
            CreatedAt = Now.AddMinutes(-5),
        };
        var highPayoutNearRun = new Run
        {
            Status = "available",
            RunnerId = null,
            AreaName = "Tarragindi",
            CentroidLat = -27.5280,
            CentroidLng = 153.0400,
            EstimatedContainers = 1100,
            EstimatedPayoutCents = 3300,
            ExpiresAt = Now.AddHours(6),
            CreatedAt = Now.AddMinutes(-2),
        };
        var farRun = new Run
        {
            Status = "available",
            RunnerId = null,
            AreaName = "Caboolture",
            CentroidLat = -27.0840,
            CentroidLng = 152.9510,
            EstimatedContainers = 1500,
            EstimatedPayoutCents = 4500,
            ExpiresAt = Now.AddHours(6),
            CreatedAt = Now.AddMinutes(-1),
        };
        var expiredRun = new Run
        {
            Status = "available",
            RunnerId = null,
            AreaName = "Annerley",
            CentroidLat = -27.5220,
            CentroidLng = 153.0290,
            EstimatedContainers = 2000,
            EstimatedPayoutCents = 6000,
            ExpiresAt = Now.AddMinutes(-1),
            CreatedAt = Now.AddHours(-10),
        };
        var belowThresholdRun = new Run
        {
            Status = "below_threshold",
            RunnerId = null,
            AreaName = "Yeronga",
            CentroidLat = -27.5150,
            CentroidLng = 153.0180,
            EstimatedContainers = 400,
            EstimatedPayoutCents = 1200,
            ExpiresAt = Now.AddHours(6),
            CreatedAt = Now,
        };

        var approvedInRadius = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 10.0,
            LastLat = -27.5300,
            LastLng = 153.0250,
            Profile = new Profile { Name = "Alex", Email = "alex@runner.test", LastNudgedAt = Now.AddHours(-5) },
        };
        var approvedNoCoords = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 10.0,
            LastLat = null,
            LastLng = null,
            Profile = new Profile { Name = "Sam", Email = "sam@runner.test", LastNudgedAt = null },
        };
        var pendingRunner = new RunnerProfile
        {
            ApprovalStatus = "pending",
            ServiceRadiusKm = 10.0,
            Profile = new Profile { Name = "Pending", Email = "pending@runner.test" },
        };
        var suspendedRunner = new RunnerProfile
        {
            ApprovalStatus = "suspended",
            ServiceRadiusKm = 10.0,
            Profile = new Profile { Name = "Suspended", Email = "suspended@runner.test" },
        };
        var busyRunner = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 10.0,
            Profile = new Profile { Name = "Busy", Email = "busy@runner.test" },
        };
        var cooledDownRunner = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 10.0,
            Profile = new Profile { Name = "Recent", Email = "recent@runner.test", LastNudgedAt = Now.AddHours(-2) },
        };
        var outOfRadiusRunner = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 5.0,
            LastLat = -27.3000,
            LastLng = 153.0000,
            Profile = new Profile { Name = "North", Email = "north@runner.test" },
        };
        var noEmailRunner = new RunnerProfile
        {
            ApprovalStatus = "approved",
            ServiceRadiusKm = 10.0,
            Profile = new Profile { Name = "NoMail", Email = "" },
        };

        var matches = NotificationService.SelectEligibleRunnersForAlert(
            [approvedInRadius, approvedNoCoords, pendingRunner, suspendedRunner, busyRunner, cooledDownRunner, outOfRadiusRunner, noEmailRunner],
            [moorookaRun, highPayoutNearRun, farRun, expiredRun, belowThresholdRun],
            new HashSet<Guid> { busyRunner.Id },
            Now);

        Assert.Equal(2, matches.Count);

        var alexMatch = Assert.Single(matches, m => m.Runner.Id == approvedInRadius.Id);
        Assert.Equal(highPayoutNearRun.Id, alexMatch.Run.Id);

        var samMatch = Assert.Single(matches, m => m.Runner.Id == approvedNoCoords.Id);
        Assert.Equal(farRun.Id, samMatch.Run.Id);
    }

    [Fact]
    public void BuildNewRunAvailableEmail_omits_PII_escapes_html_and_links_to_runner()
    {
        var run = new Run
        {
            AreaName = "Moorooka <script>\r\nBcc:evil@test",
            EstimatedContainers = 850,
            EstimatedPayoutCents = 2550,
            PerContainerCents = 3,
        };

        var (subject, html) = NotificationService.BuildNewRunAvailableEmail("Alex <b>", run, 3);

        Assert.DoesNotContain("\r", subject);
        Assert.DoesNotContain("\n", subject);
        Assert.Contains("$25.50", subject);
        Assert.Contains("850 cans", subject);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("Alex &lt;b&gt;", html);
        Assert.Contains("$25.50 est. payout", html);
        Assert.Contains("3 stops", html);
        Assert.Contains("3¢/container", html);
        Assert.Contains("https://thegoodsort.org/runner", html);
    }

    [Fact]
    public void BuildRunClaimedHouseholdEmail_differentiates_opted_in_from_unnotified_pilot_homes()
    {
        var optedInHh = new Household
        {
            Suburb = "MOOROOKA",
            Address = "12 Beaudesert Rd & <Unit>, Moorooka QLD 4105",
            BinIsOut = true,
        };
        var pilotHh = new Household
        {
            Suburb = "ANNERLEY",
            Address = "44 Ipswich Rd, Annerley QLD 4103",
            BinIsOut = false,
        };

        var (optedSubj, optedHtml) = NotificationService.BuildRunClaimedHouseholdEmail("Jo <A>", optedInHh);
        Assert.Contains("Runner on the way", optedSubj);
        Assert.Contains("Jo &lt;A&gt;", optedHtml);
        Assert.Contains("&lt;Unit&gt;", optedHtml);
        Assert.Contains("on-demand pickup request", optedHtml);

        var (pilotSubj, pilotHtml) = NotificationService.BuildRunClaimedHouseholdEmail(null, pilotHh);
        Assert.Contains("bag out now", pilotSubj);
        Assert.Contains("Hi there,", pilotHtml);
        Assert.Contains("44 Ipswich Rd, Annerley QLD 4103", pilotHtml);
        Assert.Contains("Open QR Bag Tags &amp; Mark on Kerb", pilotHtml);
    }

    [Fact]
    public async Task SendNewRunAvailableToRunners_does_not_stamp_LastNudgedAt_when_ACS_unconfigured()
    {
        var opts = new DbContextOptionsBuilder<GoodSortDbContext>()
            .UseInMemoryDatabase($"pass48-no-acs-{Guid.NewGuid():N}")
            .Options;
        await using var db = new GoodSortDbContext(opts);

        var profile = new Profile { Name = "Driver", Email = "driver@pass48.test", LastNudgedAt = null };
        db.Profiles.Add(profile);
        db.RunnerProfiles.Add(new RunnerProfile { ProfileId = profile.Id, Profile = profile, ApprovalStatus = "approved" });
        var depot = new Depot { Name = "Depot", Address = "1 Depot Rd", Lat = -27.53, Lng = 153.01 };
        db.Depots.Add(depot);
        var run = new Run
        {
            DropPointId = depot.Id,
            Status = "available",
            AreaName = "Moorooka",
            EstimatedContainers = 800,
            EstimatedPayoutCents = 2400,
            ExpiresAt = DateTime.UtcNow.AddHours(6),
        };
        db.Runs.Add(run);
        await db.SaveChangesAsync();

        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var svc = new NotificationService(db, cfg, NullLogger<NotificationService>.Instance);

        var sent = await svc.SendNewRunAvailableToRunners([run.Id]);
        Assert.Equal(0, sent);
        Assert.Null((await db.Profiles.AsNoTracking().FirstAsync(p => p.Id == profile.Id)).LastNudgedAt);
    }

    [Fact]
    public async Task PickupReminderService_includes_opted_in_waitlisted_home_on_claimed_run_and_excludes_unopted()
    {
        var opts = new DbContextOptionsBuilder<GoodSortDbContext>()
            .UseInMemoryDatabase($"pass48-reminders-{Guid.NewGuid():N}")
            .Options;
        await using var db = new GoodSortDbContext(opts);

        var depot = new Depot { Name = "Depot", Address = "1 Depot Rd", Lat = -27.53, Lng = 153.01 };
        db.Depots.Add(depot);

        var optedInWaitlisted = new Household
        {
            Name = "Opted In",
            Address = "10 Alpha St, Moorooka QLD 4105",
            Suburb = "MOOROOKA",
            Type = "residential",
            BinStatus = BinStatuses.Waitlisted,
            BinIsOut = true,
        };
        var unoptedWaitlisted = new Household
        {
            Name = "Unopted",
            Address = "12 Alpha St, Moorooka QLD 4105",
            Suburb = "MOOROOKA",
            Type = "residential",
            BinStatus = BinStatuses.Waitlisted,
            BinIsOut = false,
        };
        db.Households.AddRange(optedInWaitlisted, unoptedWaitlisted);

        var optedBin = new Bin { Code = "GS-48A", Name = "Opted In", Address = optedInWaitlisted.Address, HouseholdId = optedInWaitlisted.Id };
        var unoptedBin = new Bin { Code = "GS-48B", Name = "Unopted", Address = unoptedWaitlisted.Address, HouseholdId = unoptedWaitlisted.Id };
        db.Bins.AddRange(optedBin, unoptedBin);

        var claimedRun = new Run
        {
            DropPointId = depot.Id,
            Status = "claimed",
            AreaName = "Moorooka",
            ExpiresAt = DateTime.UtcNow.AddHours(6),
        };
        claimedRun.Stops.Add(new RunStop { RunId = claimedRun.Id, BinId = optedBin.Id, Lat = -27.53, Lng = 153.02 });
        claimedRun.Stops.Add(new RunStop { RunId = claimedRun.Id, BinId = unoptedBin.Id, Lat = -27.53, Lng = 153.02 });
        db.Runs.Add(claimedRun);
        await db.SaveChangesAsync();

        var candidates = await PickupReminderService.LoadCandidateHouseholdsAsync(db);

        var match = Assert.Single(candidates);
        Assert.Equal(optedInWaitlisted.Id, match.Id);
    }
}
