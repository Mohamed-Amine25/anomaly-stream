namespace AnomalyStream.Core.Models;

/// <summary>
/// Output of forest.Score(event). Score is in [0, 1] where higher = more
/// anomalous. IsAnomaly is a hard threshold on Score.
/// </summary>
public sealed record AnomalyScore(
    string EventId,
    double Score,
    bool IsAnomaly,
    DateTimeOffset ScoredAt,
    int ForestVersion
)
{
    public static AnomalyScore From(Event e, double score, double threshold, int version) =>
        new(e.Id, score, score >= threshold, DateTimeOffset.UtcNow, version);
}
