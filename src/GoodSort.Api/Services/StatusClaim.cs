using GoodSort.Api.Data;
using Microsoft.Data.SqlClient;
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
    /// Atomically transitions an unclaimed marketplace run (RunnerId == null and Status in
    /// available/below_threshold) into transient "reconciling" state inside an Atomic
    /// transaction so a concurrent runner claim cannot race with stop pruning or repricing.
    /// </summary>
    public static async Task<bool> TryLockUnclaimedRunForReconcile(GoodSortDbContext db, Guid runId)
    {
        try
        {
            var rows = await db.Runs
                .Where(r => r.Id == runId
                         && r.RunnerId == null
                         && (r.Status == "available" || r.Status == "below_threshold"))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "reconciling"));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r =>
                    r.Id == runId
                    && r.RunnerId == null
                    && (r.Status == "available" || r.Status == "below_threshold"));
                if (run is null) return false;
                run.Status = "reconciling";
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
                    .SetProperty(r => r.RunnerAlertedAt, (DateTime?)null)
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
                run.RunnerAlertedAt = null;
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
    /// Atomically transitions a claimed marketplace run to <c>in_progress</c>,
    /// preventing concurrent runner/admin release or double-start requests from
    /// clobbering status or runner assignment.
    /// </summary>
    public static async Task<bool> TryStartRun(
        GoodSortDbContext db,
        Guid runId,
        Guid? expectedRunnerId,
        DateTime startedAt)
    {
        try
        {
            var query = db.Runs.Where(r => r.Id == runId && r.Status == "claimed");
            if (expectedRunnerId is Guid rid)
                query = query.Where(r => r.RunnerId == rid);

            var rows = await query.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, "in_progress")
                .SetProperty(r => r.StartedAt, startedAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r =>
                    r.Id == runId
                    && r.Status == "claimed"
                    && (expectedRunnerId == null || r.RunnerId == expectedRunnerId));
                if (run is null) return false;
                run.Status = "in_progress";
                run.StartedAt = startedAt;
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically transitions an <c>in_progress</c> marketplace run to <c>delivering</c>,
    /// preventing concurrent admin force-release from being overwritten back to delivering.
    /// </summary>
    public static async Task<bool> TryDeliverRun(
        GoodSortDbContext db,
        Guid runId,
        Guid? expectedRunnerId)
    {
        try
        {
            var query = db.Runs.Where(r => r.Id == runId && r.Status == "in_progress");
            if (expectedRunnerId is Guid rid)
                query = query.Where(r => r.RunnerId == rid);

            var rows = await query.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, "delivering"));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r =>
                    r.Id == runId
                    && r.Status == "in_progress"
                    && (expectedRunnerId == null || r.RunnerId == expectedRunnerId));
                if (run is null) return false;
                run.Status = "delivering";
                return true;
            });
        }
    }

    /// <summary>
    /// Atomically transitions a <c>delivering</c> marketplace run to <c>completed</c>
    /// together with its depot-verified count and docket reference, preventing races
    /// against admin force-release or double-submit.
    /// </summary>
    public static async Task<bool> TryCompleteRun(
        GoodSortDbContext db,
        Guid runId,
        Guid? expectedRunnerId,
        int actualContainers,
        int? depotVerifiedContainers,
        string? coexDocketRef,
        DateTime completedAt)
    {
        try
        {
            var query = db.Runs.Where(r => r.Id == runId && r.Status == "delivering");
            if (expectedRunnerId is Guid rid)
                query = query.Where(r => r.RunnerId == rid);

            var rows = await query.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, "completed")
                .SetProperty(r => r.CompletedAt, completedAt)
                .SetProperty(r => r.DeliveredAt, completedAt)
                .SetProperty(r => r.ActualContainers, actualContainers)
                .SetProperty(r => r.DepotVerifiedContainers, depotVerifiedContainers)
                .SetProperty(r => r.CoexDocketRef, coexDocketRef));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var run = await db.Runs.FirstOrDefaultAsync(r =>
                    r.Id == runId
                    && r.Status == "delivering"
                    && (expectedRunnerId == null || r.RunnerId == expectedRunnerId));
                if (run is null) return false;
                run.Status = "completed";
                run.CompletedAt = completedAt;
                run.DeliveredAt = completedAt;
                run.ActualContainers = actualContainers;
                run.DepotVerifiedContainers = depotVerifiedContainers;
                run.CoexDocketRef = coexDocketRef;
                return true;
            });
        }
    }

    /// <summary>
    /// Acquires a transaction-scoped SQL Server row lock (<c>UPDLOCK, ROWLOCK</c>) on
    /// <c>[Runs]</c> inside <see cref="Atomic.RunAsync{T}"/> so multi-statement operations
    /// such as admin force-release strictly serialise against concurrent run transitions.
    /// </summary>
    public static async Task AcquireRunRowLockAsync(GoodSortDbContext db, Guid runId, CancellationToken ct = default)
    {
        if (IsInMemory(db)) return;

        await db.Runs
            .FromSqlInterpolated($"SELECT * FROM [Runs] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {runId}")
            .AsNoTracking()
            .Select(r => r.Id)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Atomically marks a <c>pending</c> or <c>processing</c> cashout request as <c>paid</c>
    /// so concurrent <c>/mark-paid</c> and <c>/cancel</c> or <c>/refund</c> requests can
    /// never both succeed and double-credit <c>ClearedCents</c>.
    /// </summary>
    public static async Task<bool> TryMarkCashoutPaid(GoodSortDbContext db, Guid id)
    {
        var paidAt = DateTime.UtcNow;
        try
        {
            var rows = await db.CashoutRequests
                .Where(c => c.Id == id && (c.Status == "processing" || c.Status == "pending"))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, "paid")
                    .SetProperty(c => c.ProcessedAt, c => c.ProcessedAt ?? paidAt));
            return rows > 0;
        }
        catch (InvalidOperationException)
        {
            return await FallbackClaim(db, async () =>
            {
                var row = await db.CashoutRequests.FirstOrDefaultAsync(c =>
                    c.Id == id && (c.Status == "processing" || c.Status == "pending"));
                if (row is null) return false;
                row.Status = "paid";
                row.ProcessedAt ??= paidAt;
                return true;
            });
        }
    }

    /// <summary>
    /// Returns true when <paramref name="ex"/> represents a SQL Server unique/PK
    /// violation (2627 / 2601) — or an InMemory duplicate key error — rather than a
    /// transient SQL deadlock or timeout that should be allowed to retry.
    /// </summary>
    public static bool IsDuplicateKeyViolation(GoodSortDbContext db, Exception ex)
    {
        if (ex is DbUpdateException dbEx)
        {
            for (Exception? cur = dbEx.InnerException; cur is not null; cur = cur.InnerException)
            {
                if (cur is SqlException sqlEx && (sqlEx.Number == 2627 || sqlEx.Number == 2601))
                    return true;
            }
        }

        return IsInMemory(db) && ex is ArgumentException or InvalidOperationException;
    }

    public static bool IsInMemory(GoodSortDbContext db) =>
        db.Database.ProviderName?.Contains("InMemory", StringComparison.OrdinalIgnoreCase) == true;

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
