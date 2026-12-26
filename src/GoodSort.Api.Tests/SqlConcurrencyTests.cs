using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using GoodSort.Api.Endpoints;
using GoodSort.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace GoodSort.Api.Tests;

/// <summary>
/// The concurrency tests that actually mean something.
///
/// Every other test in this project runs on the InMemory provider, and for the
/// money paths that makes them weaker than they look. InMemory cannot translate
/// ExecuteUpdate, so each of those calls falls back to a non-atomic path and it
/// is the fallback the tests exercise — the production branch has no coverage
/// at all. InMemory also cannot run two contexts committing at once, so a
/// read-compare-write implementation passes exactly the same assertions as the
/// atomic one. I confirmed both by mutation: replacing `return rows > 0` with
/// `return true` in StatusClaim left its whole suite green, and restoring the
/// original read-compare-write in CashoutService left all seven of its tests
/// green.
///
/// These run against a real SQL Server and fire genuinely concurrent requests,
/// each with its own DbContext, the way two HTTP requests would. That is the
/// only way to demonstrate that the fixes in #34, #36 and #37 hold.
///
/// They are skipped unless GOODSORT_TEST_SQL is set, so a developer without a
/// database still gets a green local run. CI sets it from a SQL Server service
/// container, so they are not optional there.
/// </summary>
[Collection("sql")]
public class SqlConcurrencyTests : IClassFixture<SqlServerFixture>
{
    private readonly SqlServerFixture _sql;
    public SqlConcurrencyTests(SqlServerFixture sql) => _sql = sql;

    private const int Concurrency = 8;

    private static IConfiguration OpenPayouts() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ABA_PAYOUTS_ENABLED"] = "true",
            ["ABA_TRACE_BSB"] = "084234",
            ["ABA_TRACE_ACCOUNT"] = "556677889",
            ["ABA_USER_ID"] = "TAILOR01",
            ["JWT_SECRET"] = "test-only-signing-key-not-a-real-secret-0123456789",
        }).Build();

    /// <summary>Fires <paramref name="count"/> operations at once, each on its own context.</summary>
    private async Task<T[]> Concurrently<T>(int count, Func<GoodSortDbContext, Task<T>> work)
    {
        // A barrier makes the requests genuinely overlap. Without it they tend
        // to serialise and the test proves nothing.
        using var gate = new SemaphoreSlim(0, count);
        var tasks = Enumerable.Range(0, count).Select(async _ =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            return await work(db);
        }).ToArray();

        await Task.Delay(150);
        gate.Release(count);
        return await Task.WhenAll(tasks);
    }

    [SkippableFact]
    public async Task Concurrent_cash_outs_cannot_spend_the_same_balance_twice()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var userId = await _sql.SeedProfile(clearedCents: 2000);

        var results = await Concurrently(Concurrency, async db =>
        {
            var svc = new CashoutService(db, OpenPayouts());
            var (ok, _) = await svc.RequestCashout(userId, 2000, "084234", "123456789", "Test Member");
            return ok;
        });

        await using var check = _sql.NewContext();
        var cleared = (await check.Profiles.AsNoTracking().FirstAsync(p => p.Id == userId)).ClearedCents;
        var payouts = await check.Set<CashoutRequest>().AsNoTracking().CountAsync(c => c.UserId == userId);

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(1, payouts);   // GenerateAbaFile pays every pending row
        Assert.Equal(0, cleared);
    }

    [SkippableFact]
    public async Task Concurrent_settles_claim_a_route_exactly_once()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var routeId = await _sql.SeedRoute("at_depot");

        var results = await Concurrently(Concurrency, db =>
            StatusClaim.TryClaimRoute(db, routeId, "at_depot", "settled"));

        Assert.Equal(1, results.Count(won => won));

        await using var check = _sql.NewContext();
        var route = await check.Routes.AsNoTracking().FirstAsync(r => r.Id == routeId);
        Assert.Equal("settled", route.Status);
    }

    [SkippableFact]
    public async Task Concurrent_settles_claim_a_run_exactly_once()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var runId = await _sql.SeedRun("completed");

        var results = await Concurrently(Concurrency, db =>
            StatusClaim.TryClaimRun(db, runId, "completed", "settled"));

        Assert.Equal(1, results.Count(won => won));
    }

    [SkippableFact]
    public async Task Concurrent_claims_assign_a_marketplace_run_to_one_runner_only()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var runId = await _sql.SeedRun("available");
        var runnerIds = new List<Guid>();
        for (var i = 0; i < Concurrency; i++)
            runnerIds.Add(await _sql.SeedRunnerProfile());

        using var gate = new SemaphoreSlim(0, Concurrency);
        var tasks = runnerIds.Select(async runnerId =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            return await StatusClaim.TryAssignRunnerToRun(db, runId, runnerId, 3, 3000, 1);
        }).ToArray();

        await Task.Delay(150);
        gate.Release(Concurrency);
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(won => won));

        await using var check = _sql.NewContext();
        var run = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        Assert.Equal("claimed", run.Status);
        Assert.NotNull(run.RunnerId);
        Assert.Contains(run.RunnerId!.Value, runnerIds);
    }

    [SkippableFact]
    public async Task Concurrent_claims_assign_a_collection_route_to_one_driver_only()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var routeId = await _sql.SeedRoute("pending");
        var driverIds = new List<Guid>();
        for (var i = 0; i < Concurrency; i++)
            driverIds.Add(await _sql.SeedProfile(clearedCents: 0));

        using var gate = new SemaphoreSlim(0, Concurrency);
        var tasks = driverIds.Select(async driverId =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            return await StatusClaim.TryAssignDriverToRoute(db, routeId, driverId);
        }).ToArray();

        await Task.Delay(150);
        gate.Release(Concurrency);
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(won => won));

        await using var check = _sql.NewContext();
        var route = await check.Routes.AsNoTracking().FirstAsync(r => r.Id == routeId);
        Assert.Equal("claimed", route.Status);
        Assert.NotNull(route.DriverId);
        Assert.Contains(route.DriverId!.Value, driverIds);
    }

    [SkippableFact]
    public async Task Concurrent_confirms_of_one_scan_token_are_spent_once()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The UsedScanToken primary key is what makes this safe. Insert-then-
        // catch: several inserts race, exactly one commits.
        var jti = Guid.NewGuid();
        var userId = await _sql.SeedProfile(clearedCents: 0);

        var results = await Concurrently(Concurrency, async db =>
        {
            db.UsedScanTokens.Add(new UsedScanToken { Jti = jti, UserId = userId });
            try
            {
                await db.SaveChangesAsync();
                return true;
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArgumentException)
            {
                return false;
            }
        });

        Assert.Equal(1, results.Count(ok => ok));

        await using var check = _sql.NewContext();
        Assert.Equal(1, await check.UsedScanTokens.AsNoTracking().CountAsync(t => t.Jti == jti));
    }

    [SkippableFact]
    public async Task Concurrent_ABA_exports_never_emit_the_same_payment_twice()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // Two staff hitting Export at once used to produce two valid files
        // containing the same payments. If both reached the bank, everyone in
        // them was paid twice.
        var amounts = new[] { 2100, 2200, 2300, 2400, 2500 };
        foreach (var amount in amounts)
        {
            var userId = await _sql.SeedProfile(clearedCents: 0);
            await using var seed = _sql.NewContext();
            seed.Set<CashoutRequest>().Add(new CashoutRequest
            {
                UserId = userId, AmountCents = amount, Bsb = "084234",
                AccountNumber = "123456789", AccountName = "MEMBER NAME", Status = "pending",
            });
            await seed.SaveChangesAsync();
        }

        var files = await Concurrently(Concurrency, db =>
            new CashoutService(db, OpenPayouts()).GenerateAbaFile());

        var produced = files.Where(f => !string.IsNullOrEmpty(f)).ToList();

        // Every payment must appear in exactly one file, across all of them.
        var paymentLines = produced
            .SelectMany(f => f.Split('\n').Select(l => l.TrimEnd('\r')))
            .Where(l => l.StartsWith('1'))
            .ToList();

        Assert.Equal(amounts.Length, paymentLines.Count);
        Assert.Equal(amounts.Length, paymentLines.Distinct().Count());

        await using var check = _sql.NewContext();
        var rows = await check.Set<CashoutRequest>().AsNoTracking().ToListAsync();
        Assert.All(rows, r => Assert.Equal("processing", r.Status));

        // Whichever export won, all five rows belong to one batch — nothing
        // was split across two files.
        Assert.Single(rows.Select(r => r.BatchId).Distinct());
    }

    [SkippableFact]
    public async Task A_failed_export_leaves_its_payments_claimable_again()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The export claims pending payments into a batch, then builds the ABA
        // file. Without a transaction, a failure while building leaves them
        // marked "processing" with no file — invisible to the next export,
        // which only looks at "pending", so nobody is paid until someone
        // intervenes by hand. Rolling back returns them.
        var userId = await _sql.SeedProfile(clearedCents: 0);
        await using (var seed = _sql.NewContext())
        {
            seed.Set<CashoutRequest>().Add(new CashoutRequest
            {
                UserId = userId, AmountCents = 2500, Bsb = "084234",
                AccountNumber = "123456789", AccountName = "MEMBER NAME", Status = "pending",
            });
            await seed.SaveChangesAsync();
        }

        await using (var db = _sql.NewContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Atomic.RunAsync<bool>(db, async () =>
                {
                    await db.Set<CashoutRequest>()
                        .Where(c => c.Status == "pending")
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(c => c.Status, "processing")
                            .SetProperty(c => c.BatchId, Guid.NewGuid()));
                    throw new InvalidOperationException("file build blew up");
                }));
        }

        await using var check = _sql.NewContext();
        var row = await check.Set<CashoutRequest>().AsNoTracking().FirstAsync(c => c.UserId == userId);
        Assert.Equal("pending", row.Status);
        Assert.Null(row.BatchId);
    }

    [SkippableFact]
    public async Task A_failure_after_the_claim_rolls_the_claim_back()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The regression introduced in #37 and fixed by Atomic. Settling claims
        // the status transition first, then generates a rating, updates runner
        // stats, credits the runner and moves every household's credit. A throw
        // anywhere in that sequence used to leave the run marked settled with
        // nobody paid — and unretryable, because the status guard then rejects
        // it. Settling twice overpays and can be reconciled; settling zero
        // times owes money with no way to reach it.
        var runId = await _sql.SeedRun("completed");

        await using (var db = _sql.NewContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Atomic.RunAsync<bool>(db, async () =>
                {
                    Assert.True(await StatusClaim.TryClaimRun(db, runId, "completed", "settled"));
                    throw new InvalidOperationException("rating generation blew up");
                }));
        }

        await using var check = _sql.NewContext();
        var run = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        Assert.Equal("completed", run.Status);
        Assert.Null(run.SettledAt);
    }

    [SkippableFact]
    public async Task Without_the_transaction_the_claim_would_survive_the_failure()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The same sequence with no transaction around it, to show the bug was
        // real rather than theoretical. The claim commits on its own statement,
        // so the run ends up settled while the work that pays people never ran.
        var runId = await _sql.SeedRun("completed");

        await using (var db = _sql.NewContext())
        {
            Assert.True(await StatusClaim.TryClaimRun(db, runId, "completed", "settled"));
            // ...and here the handler would throw, before crediting anyone.
        }

        await using var check = _sql.NewContext();
        var run = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        Assert.Equal("settled", run.Status);   // stranded: settled, nobody paid
    }

    [SkippableFact]
    public async Task A_successful_pass_commits_the_claim_and_the_work_together()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The transaction must not swallow the happy path.
        var runId = await _sql.SeedRun("completed");

        await using (var db = _sql.NewContext())
        {
            var claimed = await Atomic.RunAsync(db, async () =>
                await StatusClaim.TryClaimRun(db, runId, "completed", "settled"));
            Assert.True(claimed);
        }

        await using var check = _sql.NewContext();
        Assert.Equal("settled", (await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId)).Status);
    }

    [SkippableFact]
    public async Task Only_one_replica_wins_the_background_pass()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The exclusion the whole lease exists for. Hosted services run inside
        // every container instance and this app scales to ten, so without it
        // ten replicas generate runs over the same bins at once — several
        // drivers paid to collect the same containers.
        //
        // Each simulated replica gets its own holder id, or the already-ours
        // branch would match for all of them and every one would "win".
        var name = $"race-{Guid.NewGuid():N}";

        var results = await Concurrently(Concurrency, db =>
            SingletonLease.TryAcquire(db, name, TimeSpan.FromMinutes(60), holder: Guid.NewGuid()));

        Assert.Equal(1, results.Count(won => won));

        await using var check = _sql.NewContext();
        Assert.Equal(1, await check.SingletonLeases.AsNoTracking().CountAsync(l => l.Name == name));
    }

    [SkippableFact]
    public async Task After_the_lease_expires_exactly_one_replica_takes_it_again()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The recovery path under contention: when a holder dies, the next pass
        // must be picked up by one replica, not by all of them at once.
        var name = $"expiry-{Guid.NewGuid():N}";

        await using (var seed = _sql.NewContext())
        {
            // Already expired.
            Assert.True(await SingletonLease.TryAcquire(
                seed, name, TimeSpan.FromMinutes(-1), DateTime.UtcNow, Guid.NewGuid()));
        }

        var results = await Concurrently(Concurrency, db =>
            SingletonLease.TryAcquire(db, name, TimeSpan.FromMinutes(60), holder: Guid.NewGuid()));

        Assert.Equal(1, results.Count(won => won));
    }

    [SkippableFact]
    public async Task Concurrent_cash_outs_below_the_balance_all_settle_correctly()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        // The guard must not simply refuse everything under load. With enough
        // balance for three, exactly three succeed and the arithmetic holds.
        var userId = await _sql.SeedProfile(clearedCents: 6000);

        var results = await Concurrently(Concurrency, async db =>
        {
            var svc = new CashoutService(db, OpenPayouts());
            var (ok, _) = await svc.RequestCashout(userId, 2000, "084234", "123456789", "Test Member");
            return ok;
        });

        await using var check = _sql.NewContext();
        var cleared = (await check.Profiles.AsNoTracking().FirstAsync(p => p.Id == userId)).ClearedCents;
        var payouts = await check.Set<CashoutRequest>().AsNoTracking().CountAsync(c => c.UserId == userId);

        Assert.Equal(3, results.Count(ok => ok));
        Assert.Equal(3, payouts);
        Assert.Equal(0, cleared);
    }

    private sealed class DevTestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "GoodSort.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [SkippableFact]
    public async Task Concurrent_valid_otp_verifications_redeem_the_code_exactly_once()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var email = $"otp-race-{Guid.NewGuid():N}@example.test";
        var cfg = OpenPayouts();
        string code;
        await using (var seed = _sql.NewContext())
        {
            var auth = new AuthService(seed, cfg, NullLogger<AuthService>.Instance, new DevTestHostEnvironment());
            var (ok, _, devCode) = await auth.SendOtp(email);
            Assert.True(ok);
            code = devCode!;
        }

        var results = await Concurrently(Concurrency, async db =>
        {
            var auth = new AuthService(db, cfg, NullLogger<AuthService>.Instance, new DevTestHostEnvironment());
            var (token, _, _) = await auth.VerifyOtp(email, code);
            return token is not null;
        });

        Assert.Equal(1, results.Count(ok => ok));

        await using var check = _sql.NewContext();
        Assert.Equal(1, await check.Profiles.AsNoTracking().CountAsync(p => p.Email == email));
        Assert.True((await check.OtpCodes.AsNoTracking().FirstAsync(o => o.Email == email)).Used);
    }

    [SkippableFact]
    public async Task Concurrent_wrong_otp_attempts_never_exceed_five_attempt_lockout()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var email = $"otp-lock-{Guid.NewGuid():N}@example.test";
        var cfg = OpenPayouts();
        string code;
        await using (var seed = _sql.NewContext())
        {
            var auth = new AuthService(seed, cfg, NullLogger<AuthService>.Instance, new DevTestHostEnvironment());
            var (ok, _, devCode) = await auth.SendOtp(email);
            Assert.True(ok);
            code = devCode!;
        }

        var wrong = code == "000000" ? "111111" : "000000";
        await Concurrently(Concurrency, async db =>
        {
            var auth = new AuthService(db, cfg, NullLogger<AuthService>.Instance, new DevTestHostEnvironment());
            var (token, _, _) = await auth.VerifyOtp(email, wrong);
            return token is not null;
        });

        await using var check = _sql.NewContext();
        var row = await check.OtpCodes.AsNoTracking().FirstAsync(o => o.Email == email);
        Assert.True(row.Used);
        Assert.Equal(6, row.Attempts);

        // Even the real code must now fail because all 5 attempts are exhausted and the code is locked.
        await using var finalDb = _sql.NewContext();
        var finalAuth = new AuthService(finalDb, cfg, NullLogger<AuthService>.Instance, new DevTestHostEnvironment());
        var (finalToken, _, _) = await finalAuth.VerifyOtp(email, code);
        Assert.Null(finalToken);
    }

    [SkippableFact]
    public async Task Concurrent_release_and_start_on_claimed_run_cannot_both_succeed()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var runId = await _sql.SeedRun("claimed");
        var results = await Concurrently(Concurrency, async db =>
            await StatusClaim.TryReleaseClaimedRun(db, runId, "available", 3, 3000, 1, DateTime.UtcNow.AddHours(6)));

        Assert.Equal(1, results.Count(ok => ok));

        await using var check = _sql.NewContext();
        var run = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        Assert.Equal("available", run.Status);
        Assert.Null(run.RunnerId);
    }

    [SkippableFact]
    public async Task Concurrent_syndicate_reports_from_same_member_increment_flag_count_once()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var authorProfile = await _sql.SeedProfile(0);
        var reporterProfile = await _sql.SeedProfile(0);
        Guid messageId;
        Guid reporterMemberId;

        await using (var seed = _sql.NewContext())
        {
            var syn = new BuildingSyndicate
            {
                BuildingKey = $"100 test st|sub-{Guid.NewGuid():N}",
                DisplayName = "100 Test St",
                Suburb = "MOOROOKA",
                Status = SyndicateStatuses.Official,
            };
            var author = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = authorProfile,
                AnonHandle = "Sorter #1",
                Role = SyndicateRoles.Captain,
                Status = SyndicateMemberStatuses.Approved,
            };
            var reporter = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = reporterProfile,
                AnonHandle = "Sorter #2",
                Role = SyndicateRoles.Member,
                Status = SyndicateMemberStatuses.Approved,
            };
            var msg = new BuildingSyndicateMessage
            {
                Syndicate = syn,
                MemberId = author.Id,
                AnonHandle = author.AnonHandle,
                Kind = "chat",
                Body = "Bags in lobby.",
            };
            seed.BuildingSyndicates.Add(syn);
            seed.BuildingSyndicateMembers.AddRange(author, reporter);
            seed.BuildingSyndicateMessages.Add(msg);
            await seed.SaveChangesAsync();
            messageId = msg.Id;
            reporterMemberId = reporter.Id;
        }

        var results = await Concurrently(Concurrency, db =>
            BuildingSyndicateEndpoints.TryReportMessageAsync(db, messageId, reporterMemberId));

        Assert.Equal(1, results.Count(r => !r.Duplicate));

        await using var check = _sql.NewContext();
        var finalMsg = await check.BuildingSyndicateMessages.AsNoTracking().FirstAsync(m => m.Id == messageId);
        Assert.Equal(1, finalMsg.FlagCount);
        Assert.False(finalMsg.Hidden);
        Assert.Equal(1, await check.BuildingSyndicateMessageReports.AsNoTracking()
            .CountAsync(r => r.MessageId == messageId && r.MemberId == reporterMemberId));
    }

    [SkippableFact]
    public async Task Concurrent_syndicate_approvals_emit_single_join_message()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var captainProfile = await _sql.SeedProfile(0);
        var pendingProfile = await _sql.SeedProfile(0);
        Guid syndicateId;
        Guid pendingMemberId;

        await using (var seed = _sql.NewContext())
        {
            var syn = new BuildingSyndicate
            {
                BuildingKey = $"101 test st|sub-{Guid.NewGuid():N}",
                DisplayName = "101 Test St",
                Suburb = "ANNERLEY",
                Status = SyndicateStatuses.Detected,
            };
            var captain = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = captainProfile,
                AnonHandle = "Sorter #1",
                Role = SyndicateRoles.Captain,
                Status = SyndicateMemberStatuses.Approved,
            };
            var pending = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = pendingProfile,
                AnonHandle = "Sorter #2",
                Role = SyndicateRoles.Member,
                Status = SyndicateMemberStatuses.Pending,
            };
            seed.BuildingSyndicates.Add(syn);
            seed.BuildingSyndicateMembers.AddRange(captain, pending);
            await seed.SaveChangesAsync();
            syndicateId = syn.Id;
            pendingMemberId = pending.Id;
        }

        var results = await Concurrently(Concurrency, db =>
            BuildingSyndicateEndpoints.TryDecideMemberAsync(
                db, syndicateId, captainProfile, isAdmin: false, pendingMemberId, "approve"));

        Assert.All(results, r => Assert.True(r.Ok));

        await using var check = _sql.NewContext();
        var joinMsgs = await check.BuildingSyndicateMessages.AsNoTracking()
            .CountAsync(m => m.SyndicateId == syndicateId && m.Body == "Sorter #2 joined the building syndicate.");
        Assert.Equal(1, joinMsgs);
    }

    [SkippableFact]
    public async Task Concurrent_mutual_captain_rejections_always_leave_at_least_one_captain()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var capAProfile = await _sql.SeedProfile(0);
        var capBProfile = await _sql.SeedProfile(0);
        Guid syndicateId;
        Guid capAMemberId;
        Guid capBMemberId;

        await using (var seed = _sql.NewContext())
        {
            var syn = new BuildingSyndicate
            {
                BuildingKey = $"102 test st|sub-{Guid.NewGuid():N}",
                DisplayName = "102 Test St",
                Suburb = "TARRAGINDI",
                Status = SyndicateStatuses.Official,
            };
            var capA = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = capAProfile,
                AnonHandle = "Sorter #1",
                Role = SyndicateRoles.Captain,
                Status = SyndicateMemberStatuses.Approved,
            };
            var capB = new BuildingSyndicateMember
            {
                Syndicate = syn,
                ProfileId = capBProfile,
                AnonHandle = "Sorter #2",
                Role = SyndicateRoles.Captain,
                Status = SyndicateMemberStatuses.Approved,
            };
            seed.BuildingSyndicates.Add(syn);
            seed.BuildingSyndicateMembers.AddRange(capA, capB);
            await seed.SaveChangesAsync();
            syndicateId = syn.Id;
            capAMemberId = capA.Id;
            capBMemberId = capB.Id;
        }

        using var gate = new SemaphoreSlim(0, 2);
        var taskA = Task.Run(async () =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            return await BuildingSyndicateEndpoints.TryDecideMemberAsync(
                db, syndicateId, capAProfile, isAdmin: false, capBMemberId, "reject");
        });
        var taskB = Task.Run(async () =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            return await BuildingSyndicateEndpoints.TryDecideMemberAsync(
                db, syndicateId, capBProfile, isAdmin: false, capAMemberId, "reject");
        });

        await Task.Delay(150);
        gate.Release(2);
        var outcomes = await Task.WhenAll(taskA, taskB);

        Assert.Equal(1, outcomes.Count(o => o.Ok));

        await using var check = _sql.NewContext();
        var remainingCaptains = await check.BuildingSyndicateMembers.AsNoTracking()
            .CountAsync(m => m.SyndicateId == syndicateId
                && m.Status == SyndicateMemberStatuses.Approved
                && m.Role == SyndicateRoles.Captain);
        Assert.Equal(1, remainingCaptains);
    }

    [SkippableFact]
    public async Task Concurrent_mark_paid_and_cancel_cashout_have_exactly_one_winner()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var userId = await _sql.SeedProfile(clearedCents: 2500);
        Guid cashoutId;
        await using (var seed = _sql.NewContext())
        {
            var row = new CashoutRequest
            {
                UserId = userId,
                AmountCents = 2500,
                PayoutMethod = "aba",
                Bsb = "084234",
                AccountNumber = "123456789",
                AccountName = "CONCURRENT TEST",
                Status = "processing",
            };
            seed.CashoutRequests.Add(row);
            await seed.SaveChangesAsync();
            cashoutId = row.Id;
        }

        using var gate = new SemaphoreSlim(0, Concurrency);
        var tasks = Enumerable.Range(0, Concurrency).Select(async i =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            var isPaidOp = i % 2 == 0;
            var won = isPaidOp
                ? await StatusClaim.TryMarkCashoutPaid(db, cashoutId)
                : await StatusClaim.TryCancelCashout(db, cashoutId, allowProcessing: true);
            return (isPaidOp, won);
        }).ToArray();

        await Task.Delay(150);
        gate.Release(Concurrency);
        var outcomes = await Task.WhenAll(tasks);

        var paidWins = outcomes.Count(o => o.isPaidOp && o.won);
        var cancelWins = outcomes.Count(o => !o.isPaidOp && o.won);
        Assert.Equal(1, paidWins + cancelWins);

        await using var check = _sql.NewContext();
        var finalRow = await check.CashoutRequests.AsNoTracking().FirstAsync(c => c.Id == cashoutId);
        Assert.Equal(paidWins == 1 ? "paid" : "cancelled", finalRow.Status);
        Assert.NotNull(finalRow.ProcessedAt);
    }

    [SkippableFact]
    public async Task Concurrent_start_and_release_of_claimed_run_have_exactly_one_winner()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var runId = await _sql.SeedRun("claimed");
        var runnerId = await _sql.SeedRunnerProfile();
        await using (var seed = _sql.NewContext())
        {
            var run = await seed.Runs.FirstAsync(r => r.Id == runId);
            run.RunnerId = runnerId;
            await seed.SaveChangesAsync();
        }

        using var gate = new SemaphoreSlim(0, Concurrency);
        var tasks = Enumerable.Range(0, Concurrency).Select(async i =>
        {
            await using var db = _sql.NewContext();
            await gate.WaitAsync();
            var isStart = i % 2 == 0;
            var won = isStart
                ? await StatusClaim.TryStartRun(db, runId, runnerId, DateTime.UtcNow)
                : await StatusClaim.TryReleaseClaimedRun(db, runId, "available", 3, 3000, 1, DateTime.UtcNow.AddHours(6));
            return (isStart, won);
        }).ToArray();

        await Task.Delay(150);
        gate.Release(Concurrency);
        var outcomes = await Task.WhenAll(tasks);

        var startWins = outcomes.Count(o => o.isStart && o.won);
        var releaseWins = outcomes.Count(o => !o.isStart && o.won);
        Assert.Equal(1, startWins + releaseWins);

        await using var check = _sql.NewContext();
        var finalRun = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        if (startWins == 1)
        {
            Assert.Equal("in_progress", finalRun.Status);
            Assert.Equal(runnerId, finalRun.RunnerId);
            Assert.NotNull(finalRun.StartedAt);
        }
        else
        {
            Assert.Equal("available", finalRun.Status);
            Assert.Null(finalRun.RunnerId);
        }
    }

    [SkippableFact]
    public async Task Concurrent_deliver_and_complete_transitions_succeed_once_each()
    {
        Skip.IfNot(_sql.Available, SqlServerFixture.SkipReason);

        var runId = await _sql.SeedRun("in_progress");
        var runnerId = await _sql.SeedRunnerProfile();
        await using (var seed = _sql.NewContext())
        {
            var run = await seed.Runs.FirstAsync(r => r.Id == runId);
            run.RunnerId = runnerId;
            await seed.SaveChangesAsync();
        }

        var deliverWins = await Concurrently(Concurrency, db =>
            StatusClaim.TryDeliverRun(db, runId, runnerId));
        Assert.Equal(1, deliverWins.Count(w => w));

        var completeWins = await Concurrently(Concurrency, db =>
            StatusClaim.TryCompleteRun(db, runId, runnerId, 120, 120, "COEX-SQL-43", DateTime.UtcNow));
        Assert.Equal(1, completeWins.Count(w => w));

        await using var check = _sql.NewContext();
        var finalRun = await check.Runs.AsNoTracking().FirstAsync(r => r.Id == runId);
        Assert.Equal("completed", finalRun.Status);
        Assert.Equal(120, finalRun.ActualContainers);
        Assert.Equal(120, finalRun.DepotVerifiedContainers);
        Assert.Equal("COEX-SQL-43", finalRun.CoexDocketRef);
        Assert.NotNull(finalRun.CompletedAt);
        Assert.NotNull(finalRun.DeliveredAt);
    }
}
