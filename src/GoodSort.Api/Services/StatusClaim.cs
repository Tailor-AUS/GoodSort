using GoodSort.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Services;

/// <summary>
/// Claims a one-way status transition, so only one caller can perform the work
/// that follows it.
///
/// Settlement is guarded by a status check — a route must be "at_depot", a run
/// must be "completed" — and then the handler sets the status to "settled" and
/// credits money. Read, compare, write. Two requests arriving together both
/// read the old status, both pass the check, and both credit: the runner's
/// ClearedCents is incremented twice, and every picked-up stop moves its
/// household's pending credit to cleared twice. Unlike an over-payment, that
/// invents cash-out-eligible money that was never scanned.
///
/// A double-tap on a "Settle" button is enough to send two requests, so this is
/// not a theoretical concurrency puzzle.
///
/// The fix is to let the database decide who goes first: the status test lives
/// in the WHERE clause of the same statement that performs the transition, so
/// the second caller updates no rows and is turned away.
/// </summary>
public static class StatusClaim
{
    /// <summary>
    /// Moves a collection route from <paramref name="from"/> to
    /// <paramref name="to"/>. False means it was no longer in
    /// <paramref name="from"/> — someone else already claimed it.
    /// </summary>
    public static async Task<bool> TryClaimRoute(GoodSortDbContext db, Guid id, string from, string to)
    {
        var settledAt = DateTime.UtcNow;
        try
        {
            var rows = await db.Routes
                .Where(r => r.Id == id && r.Status == from)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, to)
                    .SetProperty(r => r.SettledAt, settledAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var route = await db.Routes.FirstOrDefaultAsync(r => r.Id == id && r.Status == from);
                if (route is null) return false;
                route.Status = to;
                route.SettledAt = settledAt;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically assigns a pending collection route to one driver so two concurrent
    /// claim requests cannot overwrite DriverId or dispatch two vehicles to the same kerbs.
    /// </summary>
    public static async Task<bool> TryAssignDriverToRoute(GoodSortDbContext db, Guid routeId, Guid driverId)
    {
        var claimedAt = DateTime.UtcNow;
        try
        {
            var rows = await db.Routes
                .Where(r => r.Id == routeId && r.Status == "pending")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "claimed")
                    .SetProperty(r => r.DriverId, driverId)
                    .SetProperty(r => r.ClaimedAt, claimedAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var route = await db.Routes.FirstOrDefaultAsync(r => r.Id == routeId && r.Status == "pending");
                if (route is null) return false;
                route.Status = "claimed";
                route.DriverId = driverId;
                route.ClaimedAt = claimedAt;
                return true;
            });
        }
    }

    /// <summary>As above, for a marketplace run.</summary>
    public static async Task<bool> TryClaimRun(GoodSortDbContext db, Guid id, string from, string to)
    {
        var settledAt = DateTime.UtcNow;
        try
        {
            var rows = await db.Runs
                .Where(r => r.Id == id && r.Status == from)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, to)
                    .SetProperty(r => r.SettledAt, settledAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == id && r.Status == from);
                if (run is null) return false;
                run.Status = to;
                run.SettledAt = settledAt;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically assigns an unclaimed, non-expired marketplace run to one runner,
    /// preventing two concurrent taps from dispatching two runners to the same kerbs.
    /// </summary>
    public static async Task<bool> TryAssignRunnerToRun(
        GoodSortDbContext db,
        Guid runId,
        Guid runnerId,
        int perContainerCents,
        int estimatedPayoutCents,
        int pricingTier)
    {
        var claimedAt = DateTime.UtcNow;
        try
        {
            var rows = await db.Runs
                .Where(r => r.Id == runId
                         && (r.Status == "available" || r.Status == "below_threshold")
                         && r.ExpiresAt > claimedAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "claimed")
                    .SetProperty(r => r.RunnerId, runnerId)
                    .SetProperty(r => r.ClaimedAt, claimedAt)
                    .SetProperty(r => r.PerContainerCents, perContainerCents)
                    .SetProperty(r => r.EstimatedPayoutCents, estimatedPayoutCents)
                    .SetProperty(r => r.PricingTier, pricingTier));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r =>
                    r.Id == runId
                    && (r.Status == "available" || r.Status == "below_threshold")
                    && r.ExpiresAt > claimedAt);
                if (run is null) return false;
                run.Status = "claimed";
                run.RunnerId = runnerId;
                run.ClaimedAt = claimedAt;
                run.PerContainerCents = perContainerCents;
                run.EstimatedPayoutCents = estimatedPayoutCents;
                run.PricingTier = pricingTier;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically releases a claimed run back to open dispatch before it starts,
    /// ensuring a race between runner release and runner start or admin force-release
    /// cannot clobber an in-progress run.
    /// </summary>
    public static async Task<bool> TryReleaseClaimedRun(
        GoodSortDbContext db,
        Guid runId,
        string nextStatus,
        int perContainerCents,
        int estimatedPayoutCents,
        int pricingTier,
        DateTime newExpiresAt)
    {
        var now = DateTime.UtcNow;
        try
        {
            var rows = await db.Runs
                .Where(r => r.Id == runId && r.Status == "claimed")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, nextStatus)
                    .SetProperty(r => r.RunnerId, (Guid?)null)
                    .SetProperty(r => r.ClaimedAt, (DateTime?)null)
                    .SetProperty(r => r.LastBriefedAt, (DateTime?)null)
                    .SetProperty(r => r.PerContainerCents, perContainerCents)
                    .SetProperty(r => r.EstimatedPayoutCents, estimatedPayoutCents)
                    .SetProperty(r => r.PricingTier, pricingTier)
                    .SetProperty(r => r.LastPricedAt, now)
                    .SetProperty(r => r.ExpiresAt, newExpiresAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == runId && r.Status == "claimed");
                if (run is null) return false;
                run.Status = nextStatus;
                run.RunnerId = null;
                run.ClaimedAt = null;
                run.LastBriefedAt = null;
                run.PerContainerCents = perContainerCents;
                run.EstimatedPayoutCents = estimatedPayoutCents;
                run.PricingTier = pricingTier;
                run.LastPricedAt = now;
                run.ExpiresAt = newExpiresAt;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically binds a profile's first household (<c>HouseholdId == null</c>),
    /// ensuring concurrent onboarding submissions across threads or replicas cannot
    /// create duplicate households, double-attach orphan scans, or double-credit a referrer.
    /// </summary>
    public static async Task<bool> TryClaimFirstHousehold(GoodSortDbContext db, Guid profileId, Guid householdId)
    {
        try
        {
            var rows = await db.Profiles
                .Where(p => p.Id == profileId && p.HouseholdId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.HouseholdId, householdId));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var profile = await db.Profiles.FirstOrDefaultAsync(p => p.Id == profileId && p.HouseholdId == null);
                if (profile is null) return false;
                profile.HouseholdId = householdId;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically transitions a cashout request from <c>pending</c> (or <c>processing</c>
    /// when <paramref name="allowProcessing"/> is true) to <c>cancelled</c> so concurrent
    /// cancel/refund taps can never refund <c>AmountCents</c> into <c>ClearedCents</c> twice.
    /// </summary>
    public static async Task<bool> TryCancelCashout(GoodSortDbContext db, Guid id, bool allowProcessing)
    {
        var cancelledAt = DateTime.UtcNow;
        try
        {
            var rows = allowProcessing
                ? await db.CashoutRequests
                    .Where(c => c.Id == id && (c.Status == "pending" || c.Status == "processing"))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.Status, "cancelled")
                        .SetProperty(c => c.ProcessedAt, cancelledAt))
                : await db.CashoutRequests
                    .Where(c => c.Id == id && c.Status == "pending")
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.Status, "cancelled")
                        .SetProperty(c => c.ProcessedAt, cancelledAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var row = await db.CashoutRequests.FirstOrDefaultAsync(c =>
                    c.Id == id && (c.Status == "pending" || (allowProcessing && c.Status == "processing")));
                if (row is null) return false;
                row.Status = "cancelled";
                row.ProcessedAt = cancelledAt;
                return true;
            });
        }
    }

    private static readonly SemaphoreSlim[] UserStripes =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>
    /// Serialises in-process mutations keyed to a user/profile ID using a bounded
    /// striped semaphore array (zero per-user memory growth), preventing lost updates
    /// on concurrent scan confirmations and concurrent household registrations.
    /// </summary>
    public static async Task<T> WithUserGateAsync<T>(Guid key, Func<Task<T>> work, CancellationToken ct = default)
    {
        var gate = UserStripes[(uint)key.GetHashCode() % (uint)UserStripes.Length];
        await gate.WaitAsync(ct);
        try
        {
            return await work();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The InMemory provider used by tests and local dev cannot translate
    /// ExecuteUpdate. Production atomicity across replicas comes from the single
    /// SQL Server UPDATE above; FallbackGate serialises in-process InMemory callers
    /// so local dev and integration tests observe the same single-winner contract.
    /// </summary>
    private static readonly SemaphoreSlim FallbackGate = new(1, 1);

    private static async Task<bool> FallbackClaim(GoodSortDbContext db, Func<Task<bool>> apply)
    {
        await FallbackGate.WaitAsync();
        try
        {
            if (!await apply()) return false;
            await db.SaveChangesAsync();
            return true;
        }
        finally
        {
            FallbackGate.Release();
        }
    }
}
