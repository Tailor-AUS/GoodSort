using GoodSort.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Prunes funnel events past the retention window.
///
/// This exists because the obvious template did not have it: VisionCalls has
/// been append-only since it was introduced and is never pruned. An events
/// table grows far faster, so the sweep ships with the table rather than after
/// someone notices the bill.
/// </summary>
public static class GrowthEventRetention
{
    /// <summary>How long funnel rows are kept. Also caps the funnel query window.</summary>
    public const int RetentionDays = 90;

    public static async Task<int> SweepAsync(GoodSortDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        var stale = db.GrowthEvents.Where(e => e.CreatedAt < cutoff);

        try
        {
            // Preferred: one set-based DELETE, no rows pulled into memory.
            return await stale.ExecuteDeleteAsync(ct);
        }
        catch (InvalidOperationException)
        {
            // The InMemory provider used by tests and local dev cannot
            // translate ExecuteDelete. Fall back so the sweep stays verifiable;
            // production runs SQL Server and takes the path above.
            var rows = await stale.ToListAsync(ct);
            if (rows.Count == 0) return 0;
            db.GrowthEvents.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return rows.Count;
        }
    }
}

/// <summary>
/// Scrubs anonymous funnel inputs before persistence and structured logging so
/// emails, GUIDs, street addresses, postcodes, barcodes, query/fragment tokens,
/// and CR/LF log-injection payloads never enter GrowthEvents or application logs.
/// </summary>
public static class GrowthEventSanitizer
{
    public static string? SanitizeSuburb(string? raw)
    {
        var canonical = BinDayService.CanonicalSuburb(raw);
        if (canonical is null || canonical.Length is < 2 or > 64) return null;
        if (Guid.TryParse(canonical, out _)) return null;
        foreach (var ch in canonical)
        {
            if (ch is not ((>= 'A' and <= 'Z') or ' ' or '-' or '\''))
                return null;
        }
        return canonical;
    }

    public static string? SanitizeCampaignSource(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().ToLowerInvariant();
        if (s.Length is < 2 or > 32) return null;
        if (!char.IsAsciiLetterOrDigit(s[0])) return null;
        var digitRun = 0;
        var hexOnly = true;
        foreach (var ch in s)
        {
            if (ch is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
                return null;
            if (ch is >= '0' and <= '9')
            {
                digitRun++;
                if (digitRun >= 8) return null;
            }
            else
            {
                digitRun = 0;
            }
            if (ch is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                hexOnly = false;
        }
        if (Guid.TryParse(s, out _)) return null;
        if (s.Length == 32 && hexOnly) return null;
        return s;
    }

    public static string? SanitizePath(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith('/') || raw.StartsWith("//", StringComparison.Ordinal))
            return null;
        if (raw.Contains('?') || raw.Contains('#') || raw.Contains('@'))
            return null;
        foreach (var ch in raw)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
                return null;
        }

        if (raw.StartsWith("/c/", StringComparison.Ordinal))
        {
            var cleanSource = SanitizeCampaignSource(raw[3..]);
            return cleanSource is null ? null : $"/c/{cleanSource}";
        }

        var bounded = raw.Length > 128 ? raw[..128] : raw;
        foreach (var segment in bounded.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Guid.TryParse(segment, out _)) return null;
            if (segment.Length >= 8 && segment.All(char.IsDigit)) return null;
        }
        return bounded;
    }
}

/// <summary>
/// Spent scan tokens only need to outlive the tokens themselves, which expire
/// ten minutes after issue. Seven days is far past any legitimate replay and
/// keeps the table from growing for the life of the product.
/// </summary>
public static class UsedScanTokenRetention
{
    public const int RetentionDays = 7;

    public static async Task<int> SweepAsync(GoodSortDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        var stale = db.UsedScanTokens.Where(t => t.UsedAt < cutoff);

        try
        {
            return await stale.ExecuteDeleteAsync(ct);
        }
        catch (InvalidOperationException)
        {
            // Same InMemory limitation as the sweep above.
            var rows = await stale.ToListAsync(ct);
            if (rows.Count == 0) return 0;
            db.UsedScanTokens.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return rows.Count;
        }
    }
}

/// <summary>
/// Prunes used or expired OTP codes past the 30-day audit window. Active,
/// unexpired codes are never touched even if clocks skew.
/// </summary>
public static class OtpCodeRetention
{
    public const int RetentionDays = 30;

    public static async Task<int> SweepAsync(GoodSortDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        var stale = db.OtpCodes.Where(o => o.CreatedAt < cutoff && (o.Used || o.ExpiresAt < cutoff));

        try
        {
            return await stale.ExecuteDeleteAsync(ct);
        }
        catch (InvalidOperationException)
        {
            var rows = await stale.ToListAsync(ct);
            if (rows.Count == 0) return 0;
            db.OtpCodes.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return rows.Count;
        }
    }
}

/// <summary>
/// Prunes VisionCall telemetry rows past 90 days. Daily caps only read the
/// trailing 24 hours, so 90 days keeps three months of cost history without
/// unbounded append-only table growth.
/// </summary>
public static class VisionCallRetention
{
    public const int RetentionDays = 90;

    public static async Task<int> SweepAsync(GoodSortDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        var stale = db.VisionCalls.Where(v => v.CreatedAt < cutoff);

        try
        {
            return await stale.ExecuteDeleteAsync(ct);
        }
        catch (InvalidOperationException)
        {
            var rows = await stale.ToListAsync(ct);
            if (rows.Count == 0) return 0;
            db.VisionCalls.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return rows.Count;
        }
    }
}

/// <summary>
/// Daily sweep. Mirrors PickupReminderHost: resolve a scoped DbContext per
/// pass, log and continue on failure, never let a background fault take the
/// API down.
/// </summary>
public class GrowthEventRetentionHost(IServiceProvider services, ILogger<GrowthEventRetentionHost> log)
    : BackgroundService
{
    /// <summary>Own name, so it does not block the other passes' leases.</summary>
    private const string LeaseName = "growth-event-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var retryInOneHour = false;
            try
            {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<GoodSortDbContext>();

                // One replica only. This host mirrored PickupReminderHost in
                // every respect except the part that matters — it had no lease,
                // while the app scales to ten replicas, so all ten ran the same
                // delete sweep at once. The rows deleted are the same either
                // way, so nothing looked wrong; the cost is ten concurrent
                // bulk DELETEs over the same ranges of GrowthEvents and
                // UsedScanTokens, which is how you get lock contention on the
                // table the funnel writes to on every scan.
                if (!await SingletonLease.TryAcquire(db, LeaseName, TimeSpan.FromHours(6), ct: stoppingToken))
                {
                    try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); }
                    catch (TaskCanceledException) { break; }
                    continue;
                }

                try
                {
                    var removed = await GrowthEventRetention.SweepAsync(db, stoppingToken);
                    var spent = await UsedScanTokenRetention.SweepAsync(db, stoppingToken);
                    var otps = await OtpCodeRetention.SweepAsync(db, stoppingToken);
                    var visionCalls = await VisionCallRetention.SweepAsync(db, stoppingToken);
                    if (spent > 0)
                        log.LogInformation("Pruned {Count} spent scan tokens older than {Days} days", spent, UsedScanTokenRetention.RetentionDays);
                    if (otps > 0)
                        log.LogInformation("Pruned {Count} expired OTP codes older than {Days} days", otps, OtpCodeRetention.RetentionDays);
                    if (visionCalls > 0)
                        log.LogInformation("Pruned {Count} vision call records older than {Days} days", visionCalls, VisionCallRetention.RetentionDays);
                    if (removed > 0)
                        log.LogInformation("Pruned {Count} growth events older than {Days} days", removed, GrowthEventRetention.RetentionDays);
                }
                catch
                {
                    // Release the 6-hour lease on fault so a sibling replica can
                    // retry in 1 hour rather than stranding the daily sweep.
                    try { await SingletonLease.Release(db, LeaseName, ct: CancellationToken.None); } catch { /* best-effort */ }
                    retryInOneHour = true;
                    throw;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Growth event retention sweep failed");
            }

            try { await Task.Delay(retryInOneHour ? TimeSpan.FromHours(1) : TimeSpan.FromHours(24), stoppingToken); }
            catch (TaskCanceledException) { break; }
        }
    }
}
