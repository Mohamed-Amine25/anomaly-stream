using AnomalyStream.Core.Models;

namespace AnomalyStream.Core.Forest;

/// <summary>
/// Ensemble of HalfSpaceTrees. The forest's anomaly score for a point is
/// the mean normalized path length across all trees. Implementation
/// loosely follows:
///   Tan, Ting &amp; Liu (2011), "Fast Anomaly Detection for Streaming Data"
/// with the streaming-window extension (S-EHsForest) added on top in
/// <see cref="Streaming.StreamingForest"/>.
/// </summary>
public sealed class ExtendedHalfSpaceForest
{
    public int Version { get; set; }
    public int Dimensions { get; init; }
    public int MaxDepth { get; init; }
    public List<HalfSpaceTree> Trees { get; init; } = new();

    /// <summary>Hard threshold on Score() above which a point is flagged.</summary>
    public double Threshold { get; set; } = 0.55;

    public ExtendedHalfSpaceForest() { }

    public static ExtendedHalfSpaceForest Build(
        int numTrees,
        int dimensions,
        int maxDepth,
        int? seed = null)
    {
        var rng = seed.HasValue ? new Random(seed.Value) : Random.Shared;
        var forest = new ExtendedHalfSpaceForest
        {
            Dimensions = dimensions,
            MaxDepth = maxDepth,
            Version = 1,
        };
        for (int i = 0; i < numTrees; i++)
        {
            forest.Trees.Add(new HalfSpaceTree(dimensions, maxDepth, rng));
        }
        return forest;
    }

    public void Fit(IEnumerable<double[]> trainingData)
    {
        foreach (var x in trainingData)
        {
            if (x.Length != Dimensions)
                throw new ArgumentException($"Expected {Dimensions} features, got {x.Length}");
            foreach (var tree in Trees) tree.Fit(x);
        }
    }

    public double Score(double[] x)
    {
        if (x.Length != Dimensions)
            throw new ArgumentException($"Expected {Dimensions} features, got {x.Length}");

        double sum = 0;
        foreach (var t in Trees) sum += t.PathLength(x);
        double meanPath = sum / Trees.Count;

        // Normalize: max possible path length = MaxDepth. Invert so short
        // path → high anomaly score, then squash to [0, 1].
        double normalized = 1.0 - (meanPath / MaxDepth);
        return Math.Clamp(normalized, 0.0, 1.0);
    }

    public AnomalyScore ScoreEvent(Event e) =>
        AnomalyScore.From(e, Score(e.Features), Threshold, Version);
}
