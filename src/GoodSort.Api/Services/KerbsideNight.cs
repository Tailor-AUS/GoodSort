using System.Globalization;
using GoodSort.Api.Data.Entities;

namespace GoodSort.Api.Services;

/// <summary>
/// Brisbane local clock helpers. Suburb runs are scheduled when volume covers
/// a trip — suburb volume unlocks scheduling, not a fixed council night.
/// </summary>
public static class KerbsideNight
{
    public static readonly TimeSpan BrisbaneOffset = TimeSpan.FromHours(10);

    public static DateTime BrisbaneLocal(DateTime utc) => utc.Kind == DateTimeKind.Utc
        ? utc + BrisbaneOffset
        : DateTime.SpecifyKind(utc, DateTimeKind.Utc) + BrisbaneOffset;

    public static int TomorrowCouncilDay(DateTime utc) =>
        (int)BrisbaneLocal(utc).Date.AddDays(1).DayOfWeek;

    public static bool IsTonightFor(int? councilDay, DateTime utc) =>
        councilDay is int day && day == TomorrowCouncilDay(utc);

    /// <summary>
    /// Optional planning date from a household's council day. Product copy no
    /// longer promises collection on this night — prefer ops-announced runs.
    /// </summary>
    public static DateTime? NextRunnerLocalDate(int? councilDay, DateTime utc)
    {
        if (councilDay is not int day || day is < 0 or > 6) return null;
        var brisbane = BrisbaneLocal(utc).Date;
        var runnerDay = (day + 6) % 7;
        var daysAhead = (runnerDay - (int)brisbane.DayOfWeek + 7) % 7;
        return brisbane.AddDays(daysAhead);
    }

    /// <summary>
    /// Serviceable houses are eligible for a suburb volume run. Council night
    /// is not the gate. Prefer <see cref="HouseholdBinIsReady"/> when pending
    /// container counts are available.
    /// </summary>
    public static bool HouseholdBinIsOnTonightRun(string? binStatus, bool binIsOut, int? councilDay, DateTime utc)
    {
        _ = binIsOut;
        _ = councilDay;
        _ = utc;
        return BinStatuses.IsServiceable(binStatus);
    }

    /// <summary>Serviceable and either bags/bin out or pending containers on the books.</summary>
    public static bool HouseholdBinIsReady(string? binStatus, bool binIsOut, int pendingContainers)
    {
        if (!BinStatuses.IsServiceable(binStatus)) return false;
        return binIsOut || pendingContainers >= 1;
    }
}

/// <summary>
/// On-demand proximity clustering (3 km radius across suburb boundaries) plus
/// suburb-level grouping helpers. City-wide labels without valid street coords
/// never become a run.
/// </summary>
public static class RunCluster
{
    public const double ProximityRadiusKm = 3.0;

    public static string? Key(string? suburb, int? day = null)
    {
        return BinDayService.CanonicalSuburb(suburb);
    }

    public static string AreaName(string? suburb, int? day = null)
    {
        var s = BinDayService.CanonicalSuburb(suburb) ?? "Nearby";
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
    }

    public static bool HasValidCoords(double lat, double lng) =>
        double.IsFinite(lat) && double.IsFinite(lng)
        && lat is >= -90 and <= 90 && lng is >= -180 and <= 180
        && (Math.Abs(lat) > 0.0001 || Math.Abs(lng) > 0.0001);

    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        const double R = 6371.0;
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLng = (lng2 - lng1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    public static IReadOnlyList<IReadOnlyList<T>> GroupByStreet<T>(
        IEnumerable<T> items,
        Func<T, string?> suburb,
        Func<T, int?> day)
    {
        return items
            .GroupBy(x => Key(suburb(x), day(x)))
            .Where(g => g.Key is not null)
            .Select(g => (IReadOnlyList<T>)g.ToList())
            .ToList();
    }

    /// <summary>
    /// Formats a proximity cluster's area label from the distinct canonical suburbs
    /// inside it: single suburb -> "Tarragindi", two -> "Moorooka &amp; Annerley",
    /// three+ -> "Moorooka, Annerley +1".
    /// </summary>
    public static string ProximityAreaName<T>(
        IEnumerable<T> items,
        Func<T, string?> suburb,
        Func<T, int> containers)
    {
        var ranked = items
            .Select(x => (Suburb: BinDayService.CanonicalSuburb(suburb(x)), Containers: Math.Max(0, containers(x))))
            .Where(x => x.Suburb is not null)
            .GroupBy(x => x.Suburb!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = AreaName(g.Key), Total = g.Sum(x => x.Containers) })
            .OrderByDescending(x => x.Total)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Name)
            .ToList();

        return ranked.Count switch
        {
            0 => "Nearby",
            1 => ranked[0],
            2 => $"{ranked[0]} & {ranked[1]}",
            _ => $"{ranked[0]}, {ranked[1]} +{ranked.Count - 2}",
        };
    }

    /// <summary>
    /// Uber-style proximity clustering: merges ready stops within <paramref name="radiusKm"/>
    /// of each cluster seed across suburb lines (keeping runs tight without city-wide chaining).
    /// Items lacking valid coordinates fall back to canonical suburb grouping.
    /// </summary>
    public static IReadOnlyList<(List<T> Items, string AreaName)> ClusterByProximity<T>(
        IEnumerable<T> items,
        Func<T, double> lat,
        Func<T, double> lng,
        Func<T, string?> suburb,
        Func<T, int> containers,
        double radiusKm = ProximityRadiusKm)
    {
        var list = items
            .Where(x => BinDayService.CanonicalSuburb(suburb(x)) is not null)
            .ToList();
        if (list.Count == 0) return [];

        var geoItems = list
            .Where(x => HasValidCoords(lat(x), lng(x)))
            .OrderByDescending(containers)
            .ToList();
        var noGeoItems = list
            .Where(x => !HasValidCoords(lat(x), lng(x)))
            .ToList();

        var result = new List<(List<T> Items, string AreaName)>();
        var assigned = new bool[geoItems.Count];

        for (var i = 0; i < geoItems.Count; i++)
        {
            if (assigned[i]) continue;
            assigned[i] = true;
            var seed = geoItems[i];
            var seedLat = lat(seed);
            var seedLng = lng(seed);
            var cluster = new List<T> { seed };

            for (var j = i + 1; j < geoItems.Count; j++)
            {
                if (assigned[j]) continue;
                var candidate = geoItems[j];
                if (HaversineKm(seedLat, seedLng, lat(candidate), lng(candidate)) <= radiusKm)
                {
                    assigned[j] = true;
                    cluster.Add(candidate);
                }
            }

            result.Add((cluster, ProximityAreaName(cluster, suburb, containers)));
        }

        foreach (var group in noGeoItems.GroupBy(x => BinDayService.CanonicalSuburb(suburb(x))!, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            result.Add((members, AreaName(group.Key)));
        }

        return result;
    }
}
