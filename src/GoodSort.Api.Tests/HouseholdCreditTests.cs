using GoodSort.Api.Data.Entities;
using GoodSort.Api.Services;

namespace GoodSort.Api.Tests;

public class HouseholdCreditTests
{
    [Fact]
    public void Unscanned_pickup_credits_eight_cents_each()
    {
        var owner = new Profile { Name = "Owner", PendingCents = 0, ClearedCents = 0 };
        var credit = HouseholdCredit.ApplyPickup([owner], [], 40);
        Assert.Equal(400, credit);
        Assert.Equal(400, owner.ClearedCents);
        Assert.Equal(0, owner.PendingCents);
    }

    [Fact]
    public void Scans_do_not_double_pay_on_top_of_runner_count()
    {
        var owner = new Profile { Name = "Owner", PendingCents = 80, ClearedCents = 0 };
        var tenScans = Enumerable.Range(0, 10)
            .Select(_ => new Scan { UserId = owner.Id, RefundCents = 10, Status = "pending" })
            .ToList();

        var credit = HouseholdCredit.ApplyPickup([owner], tenScans, 40);
        Assert.Equal(400, credit);
        Assert.Equal(400, owner.ClearedCents);
        Assert.Equal(0, owner.PendingCents);
        Assert.All(tenScans, s => Assert.Equal("settled", s.Status));
    }

    [Fact]
    public void Waitlisted_bins_never_generate_a_run()
    {
        Assert.False(HouseholdCredit.HouseholdBinIsRunnable(BinStatuses.Waitlisted, true, 40));
        Assert.False(HouseholdCredit.HouseholdBinIsRunnable(BinStatuses.Allocated, true, 40));
        Assert.True(HouseholdCredit.HouseholdBinIsRunnable(BinStatuses.Collecting, true, 0));
        Assert.True(HouseholdCredit.HouseholdBinIsRunnable(BinStatuses.Delivered, false, 8));
        Assert.False(HouseholdCredit.HouseholdBinIsRunnable(BinStatuses.Collecting, false, 0));
    }

    [Fact]
    public void Unscanned_kerb_bins_use_a_density_estimate()
    {
        Assert.Equal(20, HouseholdCredit.EstimatedContainers(0));
        Assert.Equal(37, HouseholdCredit.EstimatedContainers(37));
    }

    [Fact]
    public void Referral_rewards_are_points_only_with_zero_cash_commission()
    {
        Assert.Equal(0, HouseholdCredit.ReferralCommissionForPickup(0));
        Assert.Equal(0, HouseholdCredit.ReferralCommissionForPickup(-5));
        Assert.Equal(0, HouseholdCredit.ReferralCommissionForPickup(40));
        Assert.Equal(0, HouseholdCredit.ReferralCommissionForPickup(100));
        Assert.Equal(230, HouseholdCredit.ReferralPointsForNetwork(activeHouseholds: 2, referredContainers: 30));
    }
}
