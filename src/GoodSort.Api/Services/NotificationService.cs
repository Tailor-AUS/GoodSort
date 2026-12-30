using System.Net;
using Azure.Communication.Email;
using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Centralised transactional email sender — pickup reminders, post-pickup
/// confirmations, anything else we need to throw at Azure Communication Services.
/// </summary>
public class NotificationService
{
    private readonly GoodSortDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<NotificationService> _log;

    public NotificationService(GoodSortDbContext db, IConfiguration config, ILogger<NotificationService> log)
    { _db = db; _config = config; _log = log; }

    public static string Html(string? value) => WebUtility.HtmlEncode(value ?? "");

    public static string SingleLineSubject(string? value) =>
        (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

    public async Task SendWaitlistJoined(string email, string? name, Household hh, int containers, int needed, Guid? profileId = null)
    {
        var place = TitleSuburb(hh.Suburb);
        var placeHtml = Html(place);
        var invite = InviteLink.StreetUrl(hh.Suburb, hh.CouncilCollectionDay, profileId);
        var inviteHtml = Html(invite);
        var helloHtml = Html(string.IsNullOrWhiteSpace(name) ? "there" : name);
        var addressHtml = Html(hh.Address);
        var status = needed <= 0
            ? $"<b>{placeHtml}</b> has enough scanned volume for a driver trip. We'll tell you when to bag out."
            : $"<b>{containers}</b> container{(containers == 1 ? "" : "s")} scanned in {placeHtml}. <b>{needed}</b> more and we run a driver trip to the refund point.";
        var subject = needed <= 0
            ? $"{place} volume run is ready — bag out when we say"
            : $"Scan today in {place} — 10¢ each";
        var body = $@"
          <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
            <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Scan. Earn 10¢.</h1>
            <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
            <p style='font-size:14px;line-height:1.55'>You're on the list at <b>{addressHtml}</b>. Scan eligible cans and bottles — sort into four streams at home.</p>
            <p style='font-size:14px;line-height:1.55'>{status}</p>
            <p style='font-size:14px;line-height:1.55'>Invite neighbours to scan. Volume unlocks the run — not city-wide totals.</p>
            <p style='font-size:14px;margin:20px 0 8px'><a href='{Html(WhatsAppInvite(place, invite, containers, needed))}' style='display:inline-block;background:#25D366;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>WhatsApp the street</a></p>
            <p style='font-size:13px;margin:0 0 20px'><a href='{inviteHtml}' style='color:#16a34a;font-weight:600'>Or copy your street link →</a></p>
            <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · Brisbane</p>
          </div>";
        await Send(email, subject, body);
    }

    public async Task SendBuildingWaitlisted(string email, string? name, Household hh, Guid? profileId = null)
    {
        var place = TitleSuburb(hh.Suburb);
        var placeHtml = Html(place);
        var invite = InviteLink.StreetUrl(hh.Suburb, null, profileId);
        var inviteHtml = Html(invite);
        var helloHtml = Html(string.IsNullOrWhiteSpace(name) ? "there" : name);
        var buildingHtml = Html(string.IsNullOrWhiteSpace(hh.BuildingName) ? hh.Name : hh.BuildingName);
        var addressHtml = Html(hh.Address);
        var body = $@"
          <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
            <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>You're on the building list</h1>
            <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
            <p style='font-size:14px;line-height:1.55'>Request received for <b>{buildingHtml}</b> at <b>{addressHtml}</b>.</p>
            <p style='font-size:14px;line-height:1.55'>Common-area pickups are phase 2. Invite houses on the street to scan — suburb volume unlocks a run first.</p>
            <p style='font-size:14px;margin:20px 0 8px'><a href='{Html(WhatsAppInvite(place, invite))}' style='display:inline-block;background:#25D366;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>WhatsApp the street</a></p>
            <p style='font-size:13px;margin:0 0 20px'><a href='{inviteHtml}' style='color:#16a34a;font-weight:600'>Or copy your street link →</a></p>
            <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
          </div>";
        await Send(email, $"Building waitlist in {place}", body);
    }

    public async Task SendAreaUnlocked(string suburb, int day, Guid? excludeProfileId = null)
    {
        var place = TitleSuburb(suburb);
        var placeHtml = Html(place);
        var members = await _db.Profiles
            .Include(p => p.Household)
            .Where(p => p.Household != null
                        && p.Household.Type != "unit_complex"
                        && p.Household.Suburb != null
                        && p.Household.Suburb.ToUpper() == suburb.ToUpper()
                        && !string.IsNullOrWhiteSpace(p.Email))
            .ToListAsync();

        // The person whose scan crossed the threshold sees it in-app; mailing
        // them "your area unlocked" reads as a mistake.
        foreach (var member in WaitlistNudge.Recipients(members, excludeProfileId))
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var invite = InviteLink.StreetUrl(suburb, day, member.Id);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>{placeHtml} has enough volume</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                <p style='font-size:14px;line-height:1.55'>{placeHtml} has about {WaitlistDensity.LiveThreshold} scanned containers — enough for one driver trip. We'll email you when to bag out sorted containers on the kerb.</p>
                <p style='font-size:14px;line-height:1.55'>Invite neighbours to keep scanning so the first trip is full.</p>
                <p style='font-size:14px;margin:20px 0 8px'><a href='{Html(WhatsAppInvite(place, invite))}' style='display:inline-block;background:#25D366;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>WhatsApp the street</a></p>
                <p style='font-size:13px;margin:0 0 20px'><a href='{Html(invite)}' style='color:#16a34a;font-weight:600'>Or copy your street link →</a></p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
              </div>";
            await Send(member.Email!, $"{place} volume run unlocked", body);
        }
    }

    public async Task SendOpsStreetReady(string suburb, int day)
    {
        var to = OpsAlert.Inbox(_config["OPS_ALERT_EMAIL"], _config["ADMIN_SEED_EMAIL"]);
        if (to is null)
        {
            _log.LogWarning("Suburb volume unlocked {Suburb} day={Day} — set ADMIN_SEED_EMAIL or OPS_ALERT_EMAIL so ops can schedule a run", suburb, day);
            return;
        }
        var place = TitleSuburb(suburb);
        var placeHtml = Html(place);
        var body = $@"
          <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
            <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>{placeHtml} hit volume threshold</h1>
            <p style='font-size:14px;line-height:1.55'>About {WaitlistDensity.LiveThreshold} scanned containers in {placeHtml} — enough for one driver trip. Suburb volume only; city-wide totals never unlock.</p>
            <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/admin/waitlist' style='display:inline-block;background:#6d28d9;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>Open the waitlist</a></p>
            <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · ops</p>
          </div>";
        await Send(to, $"{place}: schedule volume run", body);
    }

    public async Task SendWaitlistProgress(string suburb, int day, int containers, int needed, Guid? excludeProfileId)
    {
        if (!WaitlistNudge.ShouldNudgeOthers(containers, live: false)) return;
        if (MakeClient() is null) return;

        var place = TitleSuburb(suburb);
        var placeHtml = Html(place);
        var members = await _db.Profiles
            .Include(p => p.Household)
            .Where(p => p.Household != null
                        && p.Household.Type != "unit_complex"
                        && p.Household.Suburb != null
                        && p.Household.Suburb.ToUpper() == suburb.ToUpper()
                        && p.Household.BinStatus == BinStatuses.Waitlisted
                        && !string.IsNullOrWhiteSpace(p.Email))
            .ToListAsync();

        var nudgeAt = DateTime.UtcNow;
        var nudged = WaitlistNudge.NudgeRecipients(members, excludeProfileId, nudgeAt);
        var sent = 0;
        foreach (var member in nudged)
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var invite = InviteLink.StreetUrl(suburb, day, member.Id);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>{placeHtml} volume moved</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                <p style='font-size:14px;line-height:1.55'><b>{containers}</b> container{(containers == 1 ? "" : "s")} scanned in {placeHtml}. <b>{needed}</b> more and we run a driver trip to the refund point.</p>
                <p style='font-size:14px;line-height:1.55'>A neighbour just joined. WhatsApp the street again — that is how volume builds.</p>
                <p style='font-size:14px;margin:20px 0 8px'><a href='{Html(WhatsAppProgress(place, containers, needed, invite))}' style='display:inline-block;background:#25D366;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>WhatsApp the street</a></p>
                <p style='font-size:13px;margin:0 0 20px'><a href='{Html(invite)}' style='color:#16a34a;font-weight:600'>Or copy your street link →</a></p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
              </div>";
            if (await Send(member.Email!, $"{place}: {needed} more containers for a run", body))
            {
                member.LastNudgedAt = nudgeAt;
                sent++;
            }
        }

        // Stamp once, after the batch. Without this the cooldown never engages
        // and the fan-out stays quadratic in suburb size.
        if (sent > 0) await _db.SaveChangesAsync();
    }

    public async Task SendBinsOnOrder(string suburb, int? day = null)
    {
        var place = TitleSuburb(suburb);
        var placeHtml = Html(place);
        var q = _db.Profiles
            .Include(p => p.Household)
            .Where(p => p.Household != null
                        && p.Household.Type != "unit_complex"
                        && p.Household.Suburb != null
                        && p.Household.Suburb.ToUpper() == suburb.ToUpper()
                        && p.Household.BinStatus == BinStatuses.Allocated
                        && !string.IsNullOrWhiteSpace(p.Email));
        if (day is int d) q = q.Where(p => p.Household!.CouncilCollectionDay == d);
        var members = await q.ToListAsync();

        foreach (var member in members)
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Volume run is scheduled</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                <p style='font-size:14px;line-height:1.55'>We're scheduling a driver trip for {placeHtml}. We'll tell you when to bag out your sorted containers.</p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
              </div>";
            await Send(member.Email!, $"Volume run scheduled for {place}", body);
        }
    }

    public async Task SendCollectingNow(Household hh)
    {
        var place = TitleSuburb(hh.Suburb);
        var placeHtml = Html(place);
        var addressHtml = Html(hh.Address);
        await _db.Entry(hh).Collection(h => h.Members).LoadAsync();
        foreach (var member in hh.Members.Where(m => !string.IsNullOrWhiteSpace(m.Email)))
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Bag out in {placeHtml}</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                <p style='font-size:14px;line-height:1.55'>We're collecting sorted containers in {placeHtml}. Bag out eligible cans and bottles on the kerb when we tell you. We take them to a refund point or depot.</p>
                <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/household' style='color:#16a34a;font-weight:600'>Open your household →</a></p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {addressHtml}</p>
              </div>";
            await Send(member.Email!, $"The Good Sort is collecting in {place}", body);
        }
    }

    public async Task SendPickupConfirmation(Guid householdId)
    {
        var hh = await _db.Households.Include(h => h.Members).FirstOrDefaultAsync(h => h.Id == householdId);
        if (hh is null) return;

        var client = MakeClient();
        if (client is null) return;
        var sender = _config["ACS_EMAIL_SENDER"] ?? "DoNotReply@thegoodsort.org";
        var addressHtml = Html(hh.Address);

        foreach (var member in hh.Members.Where(m => !string.IsNullOrWhiteSpace(m.Email)))
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Containers collected ✨</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml}, we just collected your sorted containers.</p>
                <div style='background:#f0fdf4;border:1px solid #bbf7d0;border-radius:12px;padding:16px;margin:16px 0'>
                  <p style='font-size:12px;color:#166534;margin:0 0 4px;text-transform:uppercase;letter-spacing:.05em'>Sorting credit on your account</p>
                  <p style='font-size:28px;font-weight:800;color:#166534;margin:0'>${member.ClearedCents / 100.0:F2}</p>
                  <p style='font-size:12px;color:#166534;margin:8px 0 0'>From the runner count at pickup. Cash out via PayID or bank transfer from $20.</p>
                </div>
                <p style='font-size:13px;line-height:1.55'>Keep scanning and sorting into fresh bags at home for your next pickup.</p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {addressHtml}</p>
              </div>";
            try
            {
                var msg = new EmailMessage(sender, member.Email!, new EmailContent(SingleLineSubject("We picked up your containers — earnings updated")) { Html = body });
                await client.SendAsync(Azure.WaitUntil.Started, msg);
            }
            catch (Exception ex) { _log.LogError(ex, "Pickup confirmation email failed for {Email}", member.Email); }
        }
    }

    /// <summary>
    /// Reaches the members the counting rule made invisible: residential, joined,
    /// scanning, but with no suburb the server can use — so no cluster contains
    /// them and no other email in this class selects them.
    ///
    /// Returns how many were contacted. Off unless RECOVERY_EMAIL_ENABLED is
    /// "true": the code being ready is not the same as deciding to email real
    /// members, and that decision belongs to a person.
    /// </summary>
    public async Task<int> SendIncompleteHouseholdRecovery()
    {
        if (!IncompleteHouseholdRecovery.Enabled(_config["RECOVERY_EMAIL_ENABLED"]))
            return 0;
        if (MakeClient() is null)
            return 0;

        var candidates = await _db.Profiles
            .Include(p => p.Household)
            .Where(p => p.Household != null && !string.IsNullOrWhiteSpace(p.Email))
            .ToListAsync();

        var now = DateTime.UtcNow;
        var recipients = IncompleteHouseholdRecovery.Recipients(candidates, now);
        if (recipients.Count == 0) return 0;

        var sent = 0;
        foreach (var member in recipients)
        {
            var helloHtml = Html(string.IsNullOrWhiteSpace(member.Name) ? "there" : member.Name);
            var body = $@"
              <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>We don't know your suburb yet</h1>
                <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                <p style='font-size:14px;line-height:1.55'>Your scans and your credit are safe. But we never captured a suburb for you, so they are not counting toward a collection run — and we cannot tell you when one is close.</p>
                <p style='font-size:14px;line-height:1.55'>It takes a few seconds to fix.</p>
                <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/onboard' style='display:inline-block;background:#16a34a;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>Add your suburb</a></p>
                <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · this was our gap, not yours</p>
              </div>";

            if (await Send(member.Email!, "Add your suburb so your scans count", body))
            {
                member.LastNudgedAt = now;
                sent++;
            }
        }

        if (sent > 0) await _db.SaveChangesAsync();
        _log.LogInformation("Recovery email sent to {Count} members with no usable suburb", sent);
        return sent;
    }

    public static readonly TimeSpan RunnerAlertCooldown = TimeSpan.FromHours(4);
    public static readonly TimeSpan RunnerLocationFreshness = TimeSpan.FromHours(24);
    private static readonly SemaphoreSlim RunnerAlertLock = new(1, 1);
    private static int _runnerAlertRerunRequested;
    private const string RunnerAlertLeaseName = "runner-new-run-alerts";

    /// <summary>
    /// Returns run IDs where at least one runner alert succeeded AND zero sends failed,
    /// so partial failures keep the run pending for retry while succeeded runners stay on cooldown.
    /// </summary>
    public static HashSet<Guid> ComputeCompletedAlertRunIds(ISet<Guid> succeededRunIds, ISet<Guid> failedRunIds)
    {
        var completed = new HashSet<Guid>(succeededRunIds);
        completed.ExceptWith(failedRunIds);
        return completed;
    }

    /// <summary>
    /// Builds a sanitized household email when a Runner claims a run.
    /// Differentiates opted-in on-demand households (BinIsOut == true) from
    /// unnotified pilot-staged households (BinIsOut == false).
    /// </summary>
    public static (string Subject, string HtmlBody) BuildRunClaimedHouseholdEmail(string? memberName, Household hh)
    {
        var rawSuburb = TitleSuburb(hh.Suburb);
        var placeHtml = Html(rawSuburb);
        var addressHtml = Html(hh.Address);
        var helloHtml = Html(string.IsNullOrWhiteSpace(memberName) ? "there" : memberName);

        if (hh.BinIsOut)
        {
            var subject = SingleLineSubject($"Runner on the way — your {rawSuburb} pickup is claimed");
            var body = $@"
                  <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                    <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Runner on the way for {placeHtml}</h1>
                    <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                    <p style='font-size:14px;line-height:1.55'>A Good Sort Runner has claimed your on-demand pickup request. Check that your QR-tagged sorted bags are out at the kerb at <b>{addressHtml}</b>. Your 10¢ sorting credits clear after depot verification.</p>
                    <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/bags' style='display:inline-block;background:#16a34a;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>Open QR Bag Tags</a></p>
                    <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
                  </div>";
            return (subject, body);
        }

        var urgentSubject = SingleLineSubject($"Runner claimed your {rawSuburb} pickup — bag out now");
        var urgentBody = $@"
                  <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                    <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>Runner claimed your {placeHtml} pickup</h1>
                    <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                    <p style='font-size:14px;line-height:1.55'>A Good Sort Runner has claimed your pickup run. Seal your sorted home bags, attach QR tags, and place them at the kerb at <b>{addressHtml}</b>.</p>
                    <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/bags' style='display:inline-block;background:#16a34a;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>Open QR Bag Tags &amp; Mark on Kerb</a></p>
                    <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · {placeHtml}</p>
                  </div>";
        return (urgentSubject, urgentBody);
    }

    /// <summary>
    /// Builds a zero-PII email alert inviting an approved Runner to claim a newly available run.
    /// Never includes street addresses, household names, or member emails.
    /// </summary>
    public static (string Subject, string HtmlBody) BuildNewRunAvailableEmail(string? runnerName, Run run, int stopCount)
    {
        var rawArea = string.IsNullOrWhiteSpace(run.AreaName) ? "Brisbane" : run.AreaName.Trim();
        var areaHtml = Html(rawArea);
        var helloHtml = Html(string.IsNullOrWhiteSpace(runnerName) ? "there" : runnerName);
        var payout = (run.EstimatedPayoutCents / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var subject = SingleLineSubject($"New {rawArea} run ready — ${payout} ({run.EstimatedContainers} cans)");
        var stopLabel = stopCount == 1 ? "1 stop" : $"{stopCount} stops";
        var body = $@"
                  <div style='font-family:Inter,system-ui,sans-serif;max-width:480px;margin:0 auto;padding:32px 20px;color:#0f172a'>
                    <h1 style='font-size:22px;font-weight:800;margin:0 0 8px'>New {areaHtml} run ready</h1>
                    <p style='color:#64748b;font-size:14px;margin:0 0 16px'>Hi {helloHtml},</p>
                    <p style='font-size:14px;line-height:1.55'>An on-demand pickup run is open in <b>{areaHtml}</b>:</p>
                    <div style='background:#f0fdf4;border:1px solid #bbf7d0;border-radius:12px;padding:16px;margin:16px 0'>
                      <p style='font-size:20px;font-weight:800;color:#166534;margin:0 0 4px'>${payout} est. payout</p>
                      <p style='font-size:13px;color:#166534;margin:0'>{run.EstimatedContainers} containers · {stopLabel} · {run.PerContainerCents}¢/container</p>
                    </div>
                    <p style='font-size:14px;margin:20px 0'><a href='https://thegoodsort.org/runner' style='display:inline-block;background:#16a34a;color:#fff;font-weight:700;text-decoration:none;padding:12px 18px;border-radius:12px'>View &amp; Claim Run</a></p>
                    <p style='font-size:12px;color:#94a3b8;margin-top:24px'>The Good Sort · Brisbane Runners</p>
                  </div>";
        return (subject, body);
    }

    /// <summary>
    /// Selects eligible approved runners to notify about un-alerted available runs:
    /// skips already-alerted runs, pending/suspended runners, runners already on an active run,
    /// runners inside RunnerAlertCooldown (tracked on RunnerProfile.LastRunAlertedAt, separate
    /// from household Profile.LastNudgedAt), and runners with a fresh location outside their
    /// exact ServiceRadiusKm. Picks the single highest-payout matching run per runner.
    /// </summary>
    public static List<(RunnerProfile Runner, Run Run)> SelectEligibleRunnersForAlert(
        IEnumerable<RunnerProfile> runners,
        IEnumerable<Run> availableRuns,
        ISet<Guid> busyRunnerIds,
        DateTime utcNow)
    {
        var openRuns = availableRuns
            .Where(r => r.Status == "available"
                     && r.RunnerId == null
                     && r.ExpiresAt > utcNow
                     && r.RunnerAlertedAt == null)
            .ToList();
        if (openRuns.Count == 0) return [];

        var cooldownCutoff = utcNow - RunnerAlertCooldown;
        var locationCutoff = utcNow - RunnerLocationFreshness;
        var matches = new List<(RunnerProfile Runner, Run Run)>();

        foreach (var rp in runners)
        {
            if (rp.ApprovalStatus != "approved") continue;
            if (rp.Profile is null || string.IsNullOrWhiteSpace(rp.Profile.Email)) continue;
            if (busyRunnerIds.Contains(rp.Id)) continue;
            if (rp.LastRunAlertedAt is DateTime last && last >= cooldownCutoff) continue;

            IEnumerable<Run> matchingRuns;
            if (rp.LastLat is double lat
                && rp.LastLng is double lng
                && rp.LastLocationAt is DateTime locAt
                && locAt >= locationCutoff
                && RunCluster.HasValidCoords(lat, lng))
            {
                var maxKm = Math.Clamp(rp.ServiceRadiusKm, 1.0, 200.0);
                matchingRuns = openRuns.Where(r =>
                    RunCluster.HasValidCoords(r.CentroidLat, r.CentroidLng)
                    && RunCluster.HaversineKm(lat, lng, r.CentroidLat, r.CentroidLng) <= maxKm);
            }
            else
            {
                matchingRuns = openRuns;
            }

            var best = matchingRuns
                .OrderByDescending(r => r.EstimatedPayoutCents)
                .ThenBy(r => r.CreatedAt)
                .FirstOrDefault();
            if (best is not null)
                matches.Add((rp, best));
        }

        return matches;
    }

    /// <summary>
    /// Durably alerts eligible approved Runners about all un-alerted available runs
    /// (covering GenerateRuns, AbsorbFullBinHouseholds, and RepriceAvailableRuns promotions).
    /// Coalesces concurrent triggers via _runnerAlertRerunRequested and invokes onDeferred
    /// if the distributed lease remains busy so the caller can wake a follow-up pass.
    /// Checks MakeClient() before acquiring any lock or stamping timestamps so unconfigured
    /// ACS never suppresses future alerts.
    /// </summary>
    public async Task<int> SendPendingNewRunAlertsAsync(Action? onDeferred = null)
    {
        if (MakeClient() is null) return 0;

        if (!await RunnerAlertLock.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Interlocked.Exchange(ref _runnerAlertRerunRequested, 1);
            return 0;
        }

        try
        {
            var alertHolder = Guid.NewGuid();
            var acquired = await SingletonLease.TryAcquire(_db, RunnerAlertLeaseName, TimeSpan.FromMinutes(5), holder: alertHolder);
            for (var attempt = 0; attempt < 5 && !acquired; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300));
                acquired = await SingletonLease.TryAcquire(_db, RunnerAlertLeaseName, TimeSpan.FromMinutes(5), holder: alertHolder);
            }

            if (!acquired)
            {
                onDeferred?.Invoke();
                return 0;
            }

            try
            {
                var totalSent = 0;
                var iterations = 0;
                do
                {
                    Interlocked.Exchange(ref _runnerAlertRerunRequested, 0);
                    iterations++;
                    totalSent += await DispatchPendingNewRunAlertsOnceAsync();
                }
                while (iterations < 3 && Interlocked.Exchange(ref _runnerAlertRerunRequested, 0) == 1);

                if (Volatile.Read(ref _runnerAlertRerunRequested) == 1)
                    onDeferred?.Invoke();

                return totalSent;
            }
            finally
            {
                await SingletonLease.Release(_db, RunnerAlertLeaseName, holder: alertHolder, ct: CancellationToken.None);
            }
        }
        finally
        {
            RunnerAlertLock.Release();
        }
    }

    private async Task<int> DispatchPendingNewRunAlertsOnceAsync()
    {
        var utcNow = DateTime.UtcNow;
        var pendingRuns = await _db.Runs
            .Include(r => r.Stops)
            .Where(r => r.Status == "available"
                     && r.RunnerId == null
                     && r.ExpiresAt > utcNow
                     && r.RunnerAlertedAt == null)
            .ToListAsync();
        if (pendingRuns.Count == 0) return 0;

        var busyRunnerIds = (await _db.Runs.AsNoTracking()
            .Where(r => r.RunnerId != null
                     && (r.Status == "claimed" || r.Status == "in_progress" || r.Status == "delivering"))
            .Select(r => r.RunnerId!.Value)
            .Distinct()
            .ToListAsync()).ToHashSet();

        var runners = await _db.RunnerProfiles
            .Include(rp => rp.Profile)
            .Where(rp => rp.ApprovalStatus == "approved"
                      && rp.Profile.Email != null
                      && rp.Profile.Email != "")
            .ToListAsync();
        if (runners.Count == 0) return 0;

        var targets = SelectEligibleRunnersForAlert(runners, pendingRuns, busyRunnerIds, utcNow);
        if (targets.Count == 0) return 0;

        var succeededRunIds = new HashSet<Guid>();
        var failedRunIds = new HashSet<Guid>();
        var sent = 0;
        foreach (var (runner, run) in targets)
        {
            var (subject, body) = BuildNewRunAvailableEmail(runner.Profile.Name, run, run.Stops.Count);
            if (await Send(runner.Profile.Email!, subject, body))
            {
                runner.LastRunAlertedAt = DateTime.UtcNow;
                succeededRunIds.Add(run.Id);
                sent++;
            }
            else
            {
                failedRunIds.Add(run.Id);
            }
        }

        if (sent > 0)
        {
            var completedRunIds = ComputeCompletedAlertRunIds(succeededRunIds, failedRunIds);
            var stamp = DateTime.UtcNow;
            foreach (var run in pendingRuns)
            {
                if (completedRunIds.Contains(run.Id))
                    run.RunnerAlertedAt = stamp;
            }
            await _db.SaveChangesAsync();
        }

        return sent;
    }

    /// <summary>
    /// Emails households on a newly claimed run: urgent bag-out alert for unnotified
    /// pilot-staged homes (!BinIsOut), and a "Runner on the way" confirmation for opted-in
    /// on-demand homes (BinIsOut).
    /// </summary>
    public async Task<int> SendRunClaimedBagOutAlert(Guid runId)
    {
        if (MakeClient() is null) return 0;

        var stopBinIds = await _db.RunStops
            .Where(s => s.RunId == runId)
            .Select(s => s.BinId)
            .Distinct()
            .ToListAsync();
        if (stopBinIds.Count == 0) return 0;

        var householdIds = await _db.Bins
            .Where(b => b.HouseholdId != null && stopBinIds.Contains(b.Id))
            .Select(b => b.HouseholdId!.Value)
            .Distinct()
            .ToListAsync();
        if (householdIds.Count == 0) return 0;

        var households = await _db.Households
            .Include(h => h.Members)
            .Where(h => householdIds.Contains(h.Id))
            .ToListAsync();
        if (households.Count == 0) return 0;

        var sent = 0;
        foreach (var hh in households)
        {
            foreach (var member in hh.Members.Where(m => !string.IsNullOrWhiteSpace(m.Email)))
            {
                var (subject, body) = BuildRunClaimedHouseholdEmail(member.Name, hh);
                if (await Send(member.Email!, subject, body))
                {
                    member.LastNudgedAt = DateTime.UtcNow;
                    sent++;
                }
            }
        }

        if (sent > 0) await _db.SaveChangesAsync();
        return sent;
    }

    private async Task<bool> Send(string to, string subject, string html)
    {
        var client = MakeClient();
        if (client is null) return false;
        var sender = _config["ACS_EMAIL_SENDER"] ?? "DoNotReply@thegoodsort.org";
        try
        {
            var msg = new EmailMessage(sender, to, new EmailContent(SingleLineSubject(subject)) { Html = html });
            await client.SendAsync(Azure.WaitUntil.Started, msg);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Waitlist email failed for {Email} ({Subject})", to, subject);
            return false;
        }
    }

    private EmailClient? MakeClient()
    {
        var conn = _config["ACS_CONNECTION_STRING"];
        if (string.IsNullOrEmpty(conn)) { _log.LogWarning("ACS_CONNECTION_STRING not set — no email"); return null; }
        return new EmailClient(conn);
    }

    private static string DayName(int? day) => InviteLink.PublicDayName(day) ?? "recycling day";

    private static string TitleSuburb(string? suburb)
    {
        if (string.IsNullOrWhiteSpace(suburb)) return "your suburb";
        return string.Join(' ', suburb.ToLowerInvariant()
            .Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static string WhatsAppInvite(string place, string inviteUrl, int containers = 0, int needed = WaitlistDensity.LiveThreshold)
    {
        var text = needed <= 0
            ? $"The Good Sort in {place} has enough scanned volume for a driver trip. Scan for 10¢: {inviteUrl}"
            : $"Scan with The Good Sort in {place}. {containers}/{WaitlistDensity.LiveThreshold} containers — {needed} more for a driver trip: {inviteUrl}";
        return $"https://wa.me/?text={Uri.EscapeDataString(text)}";
    }

    private static string WhatsAppProgress(string place, int containers, int needed, string inviteUrl)
    {
        var text = $"{containers} container{(containers == 1 ? "" : "s")} scanned in {place}. {needed} more and we run a driver trip: {inviteUrl}";
        return $"https://wa.me/?text={Uri.EscapeDataString(text)}";
    }
}
