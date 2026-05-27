using AnomalyStream.Core.Forest;
using AnomalyStream.Core.Models;
using AnomalyStream.Core.Streaming;
using Xunit;

namespace AnomalyStream.Tests;

public class ForestTests
{
    [Fact]
    public void ScoresAreInUnitInterval()
    {
        var f = ExtendedHalfSpaceForest.Build(numTrees: 20, dimensions: 4, maxDepth: 6, seed: 1);
        f.Fit(SyntheticNormal(count: 500, dim: 4, seed: 2));

        var s = f.Score(new[] { 0.1, 0.2, 0.3, 0.4 });
        Assert.InRange(s, 0.0, 1.0);
    }

    [Fact]
    public void OutliersGetHigherScoresThanInliers()
    {
        // Train on points clustered near origin
        var f = ExtendedHalfSpaceForest.Build(numTrees: 50, dimensions: 3, maxDepth: 7, seed: 42);
        f.Fit(SyntheticNormal(count: 2000, dim: 3, seed: 42));

        var inlier = new[] { 0.05, -0.02, 0.01 };
        var outlier = new[] { 10.0, -8.0, 12.0 };

        double inlierScore = f.Score(inlier);
        double outlierScore = f.Score(outlier);

        Assert.True(outlierScore > inlierScore,
            $"Expected outlier score ({outlierScore:F3}) > inlier score ({inlierScore:F3})");
    }

    [Fact]
    public void ScoreEvent_TaggsAnomalousWhenAboveThreshold()
    {
        var f = ExtendedHalfSpaceForest.Build(numTrees: 30, dimensions: 2, maxDepth: 6, seed: 7);
        f.Threshold = 0.0; // force-flag everything
        f.Fit(new[] { new[] { 0.0, 0.0 } });

        var e = new Event("test-1", new[] { 1.5, -2.0 });
        var score = f.ScoreEvent(e);

        Assert.True(score.IsAnomaly);
        Assert.Equal("test-1", score.EventId);
        Assert.Equal(f.Version, score.ForestVersion);
    }

    [Fact]
    public void StreamingForest_RefitsWindow_BumpsVersion()
    {
        var seed = ExtendedHalfSpaceForest.Build(numTrees: 10, dimensions: 2, maxDepth: 5, seed: 99);
        var streaming = new StreamingForest(seed, windowSize: 64, refitEvery: 32);
        int startVersion = streaming.Forest.Version;

        for (int i = 0; i < 100; i++)
        {
            streaming.ScoreAndUpdate(new Event($"e{i}", new[] { (double)i, -i * 0.5 }));
        }

        Assert.True(streaming.Forest.Version > startVersion,
            "Streaming forest should refit (bump version) after enough events");
    }

    private static IEnumerable<double[]> SyntheticNormal(int count, int dim, int seed)
    {
        var rng = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            var v = new double[dim];
            for (int d = 0; d < dim; d++) v[d] = (rng.NextDouble() - 0.5) * 2.0; // [-1, 1]
            yield return v;
        }
    }
}
