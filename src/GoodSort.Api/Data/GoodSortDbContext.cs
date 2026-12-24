using GoodSort.Api.Data.Entities;
using GoodSort.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace GoodSort.Api.Data;

public class GoodSortDbContext(DbContextOptions<GoodSortDbContext> options) : DbContext(options)
{
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<Household> Households => Set<Household>();
    public DbSet<Scan> Scans => Set<Scan>();
    public DbSet<CollectionRoute> Routes => Set<CollectionRoute>();
    public DbSet<RouteStop> RouteStops => Set<RouteStop>();
    public DbSet<Depot> Depots => Set<Depot>();
    public DbSet<Bin> Bins => Set<Bin>();
    public DbSet<OtpCode> OtpCodes => Set<OtpCode>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<CashoutRequest> CashoutRequests => Set<CashoutRequest>();
    public DbSet<RunnerProfile> RunnerProfiles => Set<RunnerProfile>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<RunStop> RunStops => Set<RunStop>();
    public DbSet<RunnerRating> RunnerRatings => Set<RunnerRating>();
    public DbSet<PricingConfig> PricingConfigs => Set<PricingConfig>();
    public DbSet<VisionCall> VisionCalls => Set<VisionCall>();
    public DbSet<Recycler> Recyclers => Set<Recycler>();
    public DbSet<GrowthEvent> GrowthEvents => Set<GrowthEvent>();
    public DbSet<UsedScanToken> UsedScanTokens => Set<UsedScanToken>();
    public DbSet<SingletonLeaseRow> SingletonLeases => Set<SingletonLeaseRow>();
    public DbSet<SortedBag> SortedBags => Set<SortedBag>();
    public DbSet<RunSettlementLedger> RunSettlementLedgers => Set<RunSettlementLedger>();
    public DbSet<BuildingSyndicate> BuildingSyndicates => Set<BuildingSyndicate>();
    public DbSet<BuildingSyndicateMember> BuildingSyndicateMembers => Set<BuildingSyndicateMember>();
    public DbSet<BuildingSyndicateMessage> BuildingSyndicateMessages => Set<BuildingSyndicateMessage>();
    public DbSet<BuildingSyndicateMessageReport> BuildingSyndicateMessageReports => Set<BuildingSyndicateMessageReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SingletonLeaseRow>(e =>
        {
            // Name as the key is what makes the lease exclusive across replicas.
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(64);
        });

        modelBuilder.Entity<UsedScanToken>(e =>
        {
            // Jti as the key is the point: it is what makes a second confirm of
            // the same token fail at the database rather than at a check two
            // concurrent requests can both pass.
            e.HasKey(x => x.Jti);
            e.HasIndex(x => x.UsedAt);
        });

        // Household — owned JSON type for Materials
        modelBuilder.Entity<GrowthEvent>(e =>
        {
            // Every funnel query is "this event, over this window", and the
            // retention sweep deletes by age alone.
            e.HasIndex(g => new { g.Name, g.CreatedAt });
            e.HasIndex(g => g.CreatedAt);
            e.Property(g => g.Name).HasMaxLength(64);
            e.Property(g => g.Suburb).HasMaxLength(128);
            e.Property(g => g.Path).HasMaxLength(256);
        });

        modelBuilder.Entity<Household>(e =>
        {
            e.OwnsOne(h => h.Materials, b => b.ToJson());
            e.HasIndex(h => new { h.Lat, h.Lng });
            e.HasIndex(h => h.Suburb);
            e.HasIndex(h => new { h.Suburb, h.CouncilCollectionDay });
            e.HasIndex(h => h.BinStatus);
        });

        // Profile
        modelBuilder.Entity<Profile>(e =>
        {
            e.HasOne(p => p.Household)
                .WithMany(h => h.Members)
                .HasForeignKey(p => p.HouseholdId)
                .OnDelete(DeleteBehavior.SetNull);

            e.Property(p => p.Badges)
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()
                );

            e.HasIndex(p => p.Email).IsUnique().HasFilter("[Email] IS NOT NULL");
            e.HasIndex(p => p.Phone).HasFilter("[Phone] IS NOT NULL");
            e.Property(p => p.PreferredPayoutMethod).HasMaxLength(16);
            e.Property(p => p.PayIdType).HasMaxLength(16);
            e.Property(p => p.PayIdValue).HasMaxLength(128);
            e.Property(p => p.BankBsb).HasMaxLength(16);
            e.Property(p => p.BankAccountNumber).HasMaxLength(32);
            e.Property(p => p.BankAccountName).HasMaxLength(128);
        });

        // Scan
        modelBuilder.Entity<Scan>(e =>
        {
            e.HasOne(s => s.User)
                .WithMany(p => p.Scans)
                .HasForeignKey(s => s.UserId);

            e.HasIndex(s => s.UserId);
            e.HasIndex(s => s.HouseholdId);
            e.HasIndex(s => s.Status);
        });

        // Route
        modelBuilder.Entity<CollectionRoute>(e =>
        {
            e.HasOne(r => r.Driver)
                .WithMany()
                .HasForeignKey(r => r.DriverId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(r => r.Depot)
                .WithMany()
                .HasForeignKey(r => r.DepotId);

            e.HasIndex(r => r.Status);
            e.HasIndex(r => r.DriverId);
        });

        // RouteStop
        modelBuilder.Entity<RouteStop>(e =>
        {
            e.HasOne(s => s.Route)
                .WithMany(r => r.Stops)
                .HasForeignKey(s => s.RouteId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(s => s.Household)
                .WithMany()
                .HasForeignKey(s => s.HouseholdId)
                .OnDelete(DeleteBehavior.NoAction);

            e.OwnsOne(s => s.Materials, b => b.ToJson());
            e.HasIndex(s => s.RouteId);
        });

        // Collection
        modelBuilder.Entity<Collection>(e =>
        {
            e.HasOne(c => c.User)
                .WithMany(p => p.Collections)
                .HasForeignKey(c => c.UserId);

            e.HasOne(c => c.Route)
                .WithMany()
                .HasForeignKey(c => c.RouteId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasIndex(c => c.UserId);
        });

        // OTP codes
        modelBuilder.Entity<OtpCode>(e =>
        {
            e.HasIndex(o => o.Email);
            e.HasIndex(o => o.ExpiresAt);
        });

        // Bin
        modelBuilder.Entity<Bin>(e =>
        {
            e.OwnsOne(b => b.Materials, b => b.ToJson());
            e.HasIndex(b => b.Code).IsUnique();
            e.HasIndex(b => new { b.Lat, b.Lng });
            e.HasIndex(b => b.Status);
        });

        // Scan → Bin relationship
        modelBuilder.Entity<Scan>(e =>
        {
            e.HasOne(s => s.Bin)
                .WithMany()
                .HasForeignKey(s => s.BinId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(s => s.BinId);
            e.HasIndex(s => s.BinCode);
        });

        // RunnerProfile
        modelBuilder.Entity<RunnerProfile>(e =>
        {
            e.HasOne(rp => rp.Profile)
                .WithOne()
                .HasForeignKey<RunnerProfile>(rp => rp.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);

            e.Property(rp => rp.Badges)
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()
                );

            e.Property(rp => rp.ApprovalStatus).HasMaxLength(24).HasDefaultValue("approved");
            e.Property(rp => rp.AdminNote).HasMaxLength(280);

            e.HasIndex(rp => rp.ProfileId).IsUnique();
            e.HasIndex(rp => rp.IsOnline);
            e.HasIndex(rp => rp.Level);
            e.HasIndex(rp => rp.ApprovalStatus);
        });

        // Run
        modelBuilder.Entity<Run>(e =>
        {
            e.HasOne(r => r.Runner)
                .WithMany(rp => rp.Runs)
                .HasForeignKey(r => r.RunnerId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(r => r.DropPoint)
                .WithMany()
                .HasForeignKey(r => r.DropPointId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasOne(r => r.Rating)
                .WithOne(rr => rr.Run)
                .HasForeignKey<RunnerRating>(rr => rr.RunId)
                .OnDelete(DeleteBehavior.Cascade);

            e.OwnsOne(r => r.Materials, b => b.ToJson());

            e.HasIndex(r => r.Status);
            e.HasIndex(r => r.RunnerId);
            e.HasIndex(r => new { r.CentroidLat, r.CentroidLng });
            e.HasIndex(r => r.ExpiresAt);
        });

        // RunStop
        modelBuilder.Entity<RunStop>(e =>
        {
            e.HasOne(s => s.Run)
                .WithMany(r => r.Stops)
                .HasForeignKey(s => s.RunId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(s => s.Bin)
                .WithMany()
                .HasForeignKey(s => s.BinId)
                .OnDelete(DeleteBehavior.NoAction);

            e.OwnsOne(s => s.Materials, b => b.ToJson());

            e.HasIndex(s => s.RunId);
            e.HasIndex(s => s.Status);
        });

        // RunnerRating
        modelBuilder.Entity<RunnerRating>(e =>
        {
            e.HasOne(rr => rr.Runner)
                .WithMany()
                .HasForeignKey(rr => rr.RunnerId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasIndex(rr => rr.RunnerId);
        });

        // PricingConfig
        modelBuilder.Entity<PricingConfig>(e =>
        {
            e.HasIndex(pc => pc.IsActive);
        });

        // VisionCall — one row per Tailor Vision / Azure OpenAI call for cost tracking
        modelBuilder.Entity<VisionCall>(e =>
        {
            e.HasIndex(v => v.CreatedAt);
            e.HasIndex(v => v.Provider);
        });

        // SortedBag — 4-stream QR bag tags linking household scans to Runner kerbside verification
        modelBuilder.Entity<SortedBag>(e =>
        {
            e.HasOne(b => b.Household)
                .WithMany()
                .HasForeignKey(b => b.HouseholdId)
                .OnDelete(DeleteBehavior.Cascade);

            e.Property(b => b.Code).HasMaxLength(32);
            e.Property(b => b.Stream).HasMaxLength(24);
            e.Property(b => b.Status).HasMaxLength(24);
            e.Property(b => b.DiscrepancyCode).HasMaxLength(32);
            e.Property(b => b.DiscrepancyNote).HasMaxLength(280);

            e.HasIndex(b => b.Code).IsUnique();
            e.HasIndex(b => b.HouseholdId);
            e.HasIndex(b => b.Status);
            e.HasIndex(b => b.RunId);
            e.HasIndex(b => b.RunStopId);
        });

        // RunSettlementLedger — immutable per-run COEX 18.04¢ CRP ledger
        modelBuilder.Entity<RunSettlementLedger>(e =>
        {
            e.HasOne(l => l.Run)
                .WithMany()
                .HasForeignKey(l => l.RunId)
                .OnDelete(DeleteBehavior.Cascade);

            e.Property(l => l.AreaName).HasMaxLength(128);
            e.Property(l => l.SettlementMode).HasMaxLength(24);
            e.Property(l => l.CoexDocketRef).HasMaxLength(64);

            e.HasIndex(l => l.RunId).IsUnique();
            e.HasIndex(l => l.CreatedAt);
        });

        modelBuilder.Entity<Scan>(e =>
        {
            e.HasIndex(s => s.SortedBagId);
        });

        modelBuilder.Entity<CashoutRequest>(e =>
        {
            e.Property(c => c.PayoutMethod).HasMaxLength(16);
            e.Property(c => c.PayIdType).HasMaxLength(16);
            e.Property(c => c.PayIdValue).HasMaxLength(128);
            e.HasIndex(c => new { c.Status, c.PayoutMethod });
        });

        // BuildingSyndicate — anonymous office/residential building pools & channels
        modelBuilder.Entity<BuildingSyndicate>(e =>
        {
            e.Property(s => s.BuildingKey).HasMaxLength(200);
            e.Property(s => s.DisplayName).HasMaxLength(160);
            e.Property(s => s.Suburb).HasMaxLength(80);
            e.Property(s => s.BuildingKind).HasMaxLength(24);
            e.Property(s => s.Status).HasMaxLength(24);
            e.Property(s => s.PickupStatus).HasMaxLength(24);
            e.Property(s => s.DropSpot).HasMaxLength(32);
            e.Property(s => s.PickupWindow).HasMaxLength(32);
            e.Property(s => s.PickupRequestedByHandle).HasMaxLength(48);

            e.HasIndex(s => s.BuildingKey).IsUnique();
            e.HasIndex(s => s.Suburb);
            e.HasIndex(s => s.Status);
        });

        modelBuilder.Entity<BuildingSyndicateMember>(e =>
        {
            e.HasOne(m => m.Syndicate)
                .WithMany(s => s.Members)
                .HasForeignKey(m => m.SyndicateId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(m => m.Profile)
                .WithMany()
                .HasForeignKey(m => m.ProfileId)
                .OnDelete(DeleteBehavior.NoAction);

            e.Property(m => m.AnonHandle).HasMaxLength(48);
            e.Property(m => m.Role).HasMaxLength(24);
            e.Property(m => m.Status).HasMaxLength(24);
            e.Property(m => m.VotedDropSpot).HasMaxLength(32);
            e.Property(m => m.VotedPickupWindow).HasMaxLength(32);

            e.HasIndex(m => new { m.SyndicateId, m.ProfileId }).IsUnique();
            e.HasIndex(m => m.ProfileId);
            e.HasIndex(m => m.Status);
        });

        modelBuilder.Entity<BuildingSyndicateMessage>(e =>
        {
            e.HasOne(m => m.Syndicate)
                .WithMany(s => s.Messages)
                .HasForeignKey(m => m.SyndicateId)
                .OnDelete(DeleteBehavior.Cascade);

            e.Property(m => m.AnonHandle).HasMaxLength(48);
            e.Property(m => m.Kind).HasMaxLength(16);
            e.Property(m => m.Body).HasMaxLength(320);

            e.HasIndex(m => new { m.SyndicateId, m.CreatedAt });
            e.HasIndex(m => m.Flagged);
        });

        modelBuilder.Entity<BuildingSyndicateMessageReport>(e =>
        {
            e.HasKey(r => new { r.MessageId, r.MemberId });

            e.HasOne(r => r.Message)
                .WithMany()
                .HasForeignKey(r => r.MessageId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasIndex(r => r.MemberId);
        });

        // Seed default pricing config (static CreatedAt)
        modelBuilder.Entity<PricingConfig>().HasData(new PricingConfig
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000010"),
            CreatedAt = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        // Seed depots — COEX Containers for Change depots near Moorooka
        modelBuilder.Entity<Depot>().HasData(
            new Depot
            {
                Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
                Name = "RECAN Yeerongpilly (Containers for Change)",
                Address = "993 Fairfield Rd, Yeerongpilly QLD 4105",
                Lat = -27.5310,
                Lng = 153.0130,
                CreatedAt = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            },
            new Depot
            {
                Id = Guid.Parse("00000000-0000-0000-0000-000000000002"),
                Name = "Containers for Change Salisbury",
                Address = "9/655 Toohey Rd, Salisbury QLD 4107",
                Lat = -27.5530,
                Lng = 153.0340,
                CreatedAt = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            }
        );
    }
}
