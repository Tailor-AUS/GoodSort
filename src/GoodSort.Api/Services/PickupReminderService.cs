using System.Net;
using Azure.Communication.Email;
using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Scoped worker that sends pickup reminders to households and
/// their claiming runners. Intended to be run:
///  - automatically at 6pm Brisbane local (via the hosted PickupReminderHost)
///  - manually via POST /api/admin/trigger-pickup-reminders for dry-run testing
/// Idempotent via Household.LastPickupAt.
/// </summary>
public class PickupReminderService
{
    private readonly GoodSortDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<PickupReminderService> _log;
    private static readonly TimeSpan Brisbane = BrisbaneTime.Offset;

    public PickupReminderService(GoodSortDbContext db, IConfiguration config, ILogger<PickupReminderService> log)
    { _db = db; _config = config; _log = log; }

    /// <summary>Force a reminder pass now, regardless of the time-of-day gate.</summary>
    public async Task<(int households, int runners)> TriggerNow()
    {
        var localToday = (DateTime.UtcNow + Brisbane).Date;
        var tomorrow = localToday.AddDays(1);
        var tomorrowDow = (int)tomorrow.DayOfWeek;
        var hhSent = await NotifyHouseholds(tomorrowDow, tomorrow, forceResend: true);
        var runSent = await NotifyRunners(tomorrowDow, tomorrow, forceResend: true);
        return (hhSent, runSent);
    }

    /// <summary>Called by the hosted loop — respects idempotency by date.</summary>
    public async Task<(int households, int runners)> RunIfDue()
    {
        var localNow = DateTime.UtcNow + Brisbane;
        if (localNow.Hour < 18) return (0, 0);
        var tomorrow = localNow.Date.AddDays(1);
        var tomorrowDow = (int)tomorrow.DayOfWeek;
        var hhSent = await NotifyHouseholds(tomorrowDow, tomorrow, forceResend: false);
        var runSent = await NotifyRunners(tomorrowDow, tomorrow, forceResend: false);
        return (hhSent, runSent);
    }

    /// <summary>
    /// Loads residential households currently on an active claimed or in-progress run
    /// (serviceable homes plus opted-in on-demand households with BinIsOut == true).
    /// </summary>
    public static async Task<List<Household>> LoadCandidateHouseholdsAsync(GoodSortDbContext db)
    {
        var activeBinIds = await db.RunStops
            .Where(s => s.Run.Status == "claimed" || s.Run.Status == "in_progress")
            .Select(s => s.BinId)
            .Distinct()
            .ToListAsync();
        if (activeBinIds.Count == 0) return [];

        var activeHouseholdIds = (await db.Bins
            .Where(b => b.HouseholdId != null && activeBinIds.Contains(b.Id))
            .Select(b => b.HouseholdId!.Value)
            .Distinct()
            .ToListAsync()).ToHashSet();
        if (activeHouseholdIds.Count == 0) return [];

        return await db.Households
            .Where(h => h.Type != "unit_complex"
                && activeHouseholdIds.Contains(h.Id)
                && (BinStatuses.Serviceable.Contains(h.BinStatus) || h.BinIsOut))
            .Include(h => h.Members)
            .ToListAsync();
    }

    private async Task<int> NotifyHouseholds(int tomorrowDow, DateTime tomorrowLocal, bool forceResend)
    {
        _ = tomorrowDow; // Suburb volume & claimed GoodSort runs schedule pickups — never council wheelie-bin night.
        var todayLocal = tomorrowLocal.AddDays(-1);
        var todayStartUtc = DateTime.SpecifyKind(todayLocal, DateTimeKind.Utc) - Brisbane;

        // Notify ONLY households whose bin is on an active claimed or in-progress GoodSort run.
        var candidates = await LoadCandidateHouseholdsAsync(_db);
        if (candidates.Count == 0) return 0;

        var client = MakeEmailClient();
        if (client is null) return 0;

        var sender = _config["ACS_EMAIL_SENDER"] ?? "DoNotReply@thegoodsort.org";
        var sent = 0;

        foreach (var hh in candidates)
        {
            var recipients = hh.Members
                .Where(m => !string.IsNullOrWhiteSpace(m.Email)
                    && (forceResend || m.LastNudgedAt == null || m.LastNudgedAt < todayStartUtc))
                .ToList();
            if (recipients.Count == 0) continue;

            try
            {
                foreach (var member in recipients)
                {
                    var helloHtml = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
                    var addressHtml = WebUtility.HtmlEncode(hh.Address ?? "");
                    var subject = "Bag out sorted containers — Good Sort Runner claimed your suburb run";
                    var body = $@"
                      <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                        <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Bag out sorted containers</h1>
                        <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                        <p style='font-size:14px;line-height:1.55'>A Good Sort Runner has claimed a collection run for your suburb. Place your QR-tagged sorted bags at the kerb.</p>
                        <div style='background:#f0fdf4;border:1px solid #bbf7d0;border-radius:12px;padding:16px;margin:16px 0'>
                          <p style='font-size:13px;font-weight:600;color:#166534;margin:0 0 6px'>Quick checklist</p>
                          <ul style='font-size:13px;color:#166534;margin:0;padding-left:20px'>
                            <li>Attach QR bag tags from /bags and place sorted bags on the kerb</li>
                            <li>Eligible 150mL–3L cans, plastic bottles, poppers, and glass bottles (including wine &amp; spirits)</li>
                            <li>Credits clear once the Runner drops off and the depot verifies</li>
                          </ul>
                        </div>
                        <p style='font-size:14px;margin:12px 0'><a href='https://thegoodsort.org/bags' style='color:#16a34a;font-weight:600'>Seal &amp; mark bags on the kerb →</a></p>
                        <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {addressHtml}</p>
                      </div>";
                    await SendEmail(client, sender, member.Email!, subject, body);
                    member.LastNudgedAt = DateTime.UtcNow;
                }
                // Never overwrite hh.LastPickupAt here — LastPickupAt records true physical collection only.
                sent++;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to notify household {HouseholdId}", hh.Id);
            }
        }
        if (sent > 0) await _db.SaveChangesAsync();
        _log.LogInformation("Sent active-run pickup reminders to {Count} households for {Date}", sent, tomorrowLocal.Date);
        return sent;
    }

    private async Task<int> NotifyRunners(int tomorrowDow, DateTime tomorrowLocal, bool forceResend)
    {
        // Once per run per day, the same rule the household half already used.
        //
        // This selected every claimed run with no date bound, stamped nothing,
        // and never called SaveChanges — so a run a runner claimed and did not
        // start produced one briefing email per night, indefinitely. Nothing
        // capped it: a Run has ExpiresAt for the unclaimed window, but once
        // claimed there is no expiry and no reclaim, so "claimed and abandoned"
        // is a state a row can sit in forever.
        var todayLocal = tomorrowLocal.AddDays(-1);
        var q = _db.Runs.Where(forceResend ? RunBriefing.All() : RunBriefing.Due(todayLocal));
        var runs = await q
            .Include(r => r.Runner).ThenInclude(rp => rp!.Profile)
            .Include(r => r.Stops)
            .Include(r => r.DropPoint)
            .ToListAsync();
        if (runs.Count == 0) return 0;

        var client = MakeEmailClient();
        if (client is null) return 0;

        var sender = _config["ACS_EMAIL_SENDER"] ?? "DoNotReply@thegoodsort.org";
        var sent = 0;

        foreach (var run in runs)
        {
            var email = run.Runner?.Profile?.Email;
            if (string.IsNullOrWhiteSpace(email)) continue;

            var stopsHtml = string.Join("", run.Stops.OrderBy(s => s.Sequence).Select(s =>
                $"<li>{WebUtility.HtmlEncode(s.PickupInstruction ?? $"Stop at {s.Lat:F4},{s.Lng:F4}")} — est. {s.EstimatedContainers} {(s.EstimatedContainers == 1 ? "container" : "containers")}</li>"));

            var runnerNameHtml = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(run.Runner?.Profile?.Name) ? "there" : run.Runner.Profile.Name);
            var areaNameHtml = WebUtility.HtmlEncode(run.AreaName ?? "");
            var dropNameHtml = WebUtility.HtmlEncode(run.DropPoint?.Name ?? "");
            var dropAddressHtml = WebUtility.HtmlEncode(run.DropPoint?.Address ?? "");
            var stopWord = run.Stops.Count == 1 ? "stop" : "stops";
            var containerWord = run.EstimatedContainers == 1 ? "container" : "containers";

            var subject = $"Your Good Sort run tomorrow — {run.Stops.Count} {stopWord}";
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:520px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Tomorrow's run</h1>
                <p style='font-size:14px;color:#64748b;margin:0 0 12px'>Hi {runnerNameHtml},</p>
                <p style='font-size:14px;line-height:1.55'><b>{areaNameHtml}</b> — {run.Stops.Count} {stopWord}, est. {run.EstimatedContainers} {containerWord}, est. payout <b>${run.EstimatedPayoutCents / 100.0:F2}</b>.</p>
                <ol style='font-size:13px;line-height:1.6;color:#0f172a;padding-left:20px'>{stopsHtml}</ol>
                <p style='font-size:13px;color:#64748b'>Drop off at: <b>{dropNameHtml}</b> — {dropAddressHtml}</p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>Start in the app when you're ready to roll.</p>
              </div>";
            try
            {
                await SendEmail(client, sender, email, subject, body);
                run.LastBriefedAt = todayLocal;
                sent++;
            }
            catch (Exception ex) { _log.LogError(ex, "Failed to email runner {RunnerId}", run.RunnerId); }
        }
        // Stamping without this is the same as not stamping.
        await _db.SaveChangesAsync();
        _log.LogInformation("Sent runner briefings for {Count} claimed runs on {Date}", sent, tomorrowLocal.Date);
        return sent;
    }

    private EmailClient? MakeEmailClient()
    {
        var conn = _config["ACS_CONNECTION_STRING"];
        if (string.IsNullOrEmpty(conn)) { _log.LogWarning("ACS_CONNECTION_STRING not set — skipping reminders"); return null; }
        return new EmailClient(conn);
    }

    private async Task SendEmail(EmailClient? client, string from, string to, string subject, string html)
    {
        if (client is null) return;
        var content = new EmailContent(NotificationService.SingleLineSubject(subject)) { Html = html };
        var msg = new EmailMessage(from, to, content);
        await client.SendAsync(Azure.WaitUntil.Started, msg);
    }
}

/// <summary>Hosted loop that calls PickupReminderService.RunIfDue every hour.</summary>
public class PickupReminderHost : BackgroundService
{
    private const string LeaseName = "pickup-reminders";

    private readonly IServiceProvider _services;
    private readonly ILogger<PickupReminderHost> _log;
    public PickupReminderHost(IServiceProvider services, ILogger<PickupReminderHost> log) { _services = services; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                // One replica only — see SingletonLease. The consequence here
                // is milder than duplicate driver trips but still reaches
                // members: ten copies of the same reminder email.
                var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();
                if (!await SingletonLease.TryAcquire(db, LeaseName, TimeSpan.FromMinutes(120), ct: stoppingToken))
                {
                    await Task.Delay(TimeSpan.FromMinutes(60), stoppingToken);
                    continue;
                }

                try
                {
                    var svc = scope.ServiceProvider.GetRequiredService<PickupReminderService>();
                    await svc.RunIfDue();

                    // Members whose household has no usable suburb are in no
                    // cluster and therefore in no other email's recipient query.
                    // Without this pass nothing ever reaches them again.
                    // No-ops unless RECOVERY_EMAIL_ENABLED is set.
                    var notify = scope.ServiceProvider.GetRequiredService<NotificationService>();
                    await notify.SendIncompleteHouseholdRecovery();
                }
                finally
                {
                    await SingletonLease.Release(db, LeaseName, ct: stoppingToken);
                }
            }
            catch (Exception ex) { _log.LogError(ex, "PickupReminderHost pass failed"); }
            await Task.Delay(TimeSpan.FromMinutes(60), stoppingToken);
        }
    }
}
