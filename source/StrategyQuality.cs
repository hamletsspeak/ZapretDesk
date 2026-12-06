using System;
using System.Collections.Generic;
using System.Linq;

// Scores the application-level HTTPS checks. An unsuccessful check does not
// establish a cause, and a single successful request is not a stable result.
internal static class StrategyQuality {
    internal static bool IsUsable(StrategyResult result) {
        return result != null && result.Error == null && result.Attempts >= 2 &&
            result.Sites > 0 && result.SuccessfulBySite != null &&
            result.SuccessfulBySite.Length == result.Sites &&
            result.SuccessfulBySite.All(count => count >= 0 && count <= result.Attempts);
    }

    internal static bool IsFullyStable(StrategyResult result) {
        return IsUsable(result) && StableCount(result) == result.Sites;
    }

    internal static bool Improves(StrategyResult baseline, StrategyResult candidate) {
        if (!IsUsable(baseline) || !IsUsable(candidate) || baseline.Sites != candidate.Sites)
            return false;

        bool gain = false;
        for (int site = 0; site < baseline.Sites; site++) {
            int before = baseline.SuccessfulBySite[site];
            bool afterStable = candidate.SuccessfulBySite[site] == candidate.Attempts;
            if (before == baseline.Attempts && !afterStable) return false;
            if (before == 0 && afterStable) gain = true;
        }
        return gain;
    }

    internal static StrategyResult[] Rank(StrategyResult baseline, IEnumerable<StrategyResult> candidates) {
        return OrderByMeasurements(candidates.Where(candidate => Improves(baseline, candidate))).ToArray();
    }

    internal static IOrderedEnumerable<StrategyResult> OrderByMeasurements(IEnumerable<StrategyResult> results) {
        return results.OrderByDescending(StableCount)
            .ThenByDescending(candidate => (decimal)candidate.SuccessfulBySite.Sum() / candidate.Attempts)
            .ThenBy(candidate => candidate.Passed == 0 ? long.MaxValue : candidate.Median)
            .ThenBy(candidate => candidate.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.File, StringComparer.Ordinal);
    }

    internal static StrategyResult Combine(StrategyResult first, StrategyResult second) {
        if (!IsUsable(first) || !IsUsable(second) || first.Sites != second.Sites ||
            !string.Equals(first.File, second.File, StringComparison.OrdinalIgnoreCase))
            return null;

        int attempts = first.Attempts + second.Attempts;
        var counts = Enumerable.Range(0, first.Sites)
            .Select(site => first.SuccessfulBySite[site] + second.SuccessfulBySite[site])
            .ToArray();
        int stable = counts.Count(count => count == attempts);
        // The individual medians cannot reconstruct a pooled median.
        // The slower run is used for conservative comparison.
        long latency = Math.Max(first.Median, second.Median);
        string details = string.Join("\n\n", new[]{first.Details, second.Details}
            .Where(item => !string.IsNullOrWhiteSpace(item)));
        return new StrategyResult(first.File, counts.Sum(), stable, first.Sites, latency, details,
            null, counts, attempts);
    }

    static int StableCount(StrategyResult result) {
        return result.SuccessfulBySite.Count(count => count == result.Attempts);
    }
}

