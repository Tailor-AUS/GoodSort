namespace GoodSort.Api.Data.Entities;

public class RunStop
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid RunId { get; set; }
    public Run Run { get; set; } = null!;

    public Guid BinId { get; set; }
    public Bin Bin { get; set; } = null!;

    // Privacy — pickup instruction only, no names/addresses
    public string? PickupInstruction { get; set; } // "Collect from front porch"

    // Navigation — lat/lng only, address never in our UI
    public double Lat { get; set; }
    public double Lng { get; set; }

    // Container info
    public int EstimatedContainers { get; set; }
    public int? ActualContainers { get; set; }
    public MaterialBreakdown? Materials { get; set; }

    // Status: pending → arrived → picked_up → skipped → issue_reported
    public string Status { get; set; } = "pending";
    public DateTime? ArrivedAt { get; set; }
    public DateTime? PickedUpAt { get; set; }

    // Verification photo & kerbside bag-scan manifest
    public string? PhotoUrl { get; set; }
    public int ScannedBagCount { get; set; }
    public bool ContaminationFlag { get; set; }
    public string? DiscrepancyCode { get; set; }
    public string? DiscrepancyNote { get; set; }

    public int Sequence { get; set; }

    /// <summary>
    /// True when an admin explicitly staged this stop via pilot run generation
    /// (forcePilotCollecting) while the household had not yet opted in (BinIsOut == false).
    /// Keeps the pilot stop across ordinary passes and preserves BinIsOut == false so
    /// SendRunClaimedBagOutAlert still emails the homeowner when a Runner claims the run.
    /// Cleared if the household explicitly cancels pickup.
    /// </summary>
    public bool AdminStaged { get; set; } = false;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
