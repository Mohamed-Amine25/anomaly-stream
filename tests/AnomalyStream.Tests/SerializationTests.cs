using AnomalyStream.Core.Forest;
using AnomalyStream.Core.Serialization;
using Xunit;

namespace AnomalyStream.Tests;

public class SerializationTests
{
    [Fact]
    public async Task RoundtripPreservesScores()
    {
        var original = ExtendedHalfSpaceForest.Build(numTrees: 15, dimensions: 3, maxDepth: 6, seed: 123);
        original.Fit(new[]
        {
            new[] { 0.1, 0.2, 0.3 },
            new[] { 0.4, 0.5, 0.6 },
            new[] { 0.0, 0.0, 0.0 },
        });

        using var ms = new MemoryStream();
        await ForestSerializer.SerializeAsync(original, ms);
        ms.Position = 0;
        var restored = await ForestSerializer.DeserializeAsync(ms);

        // Same structural properties
        Assert.Equal(original.Version, restored.Version);
        Assert.Equal(original.Dimensions, restored.Dimensions);
        Assert.Equal(original.MaxDepth, restored.MaxDepth);
        Assert.Equal(original.Trees.Count, restored.Trees.Count);

        // Same scoring behavior on a fresh point
        var probe = new[] { 0.15, 0.25, 0.35 };
        Assert.Equal(original.Score(probe), restored.Score(probe), precision: 9);
    }

    [Fact]
    public async Task SerializedFormIsCompactlyGzipped()
    {
        // A modest production-shaped forest: 50 trees × depth 7 × 8 features.
        // Validate that gzip achieves at least 50% compression vs raw JSON
        // — the real win for keeping S3 model artifacts small.
        var f = ExtendedHalfSpaceForest.Build(numTrees: 50, dimensions: 8, maxDepth: 7, seed: 1);

        using var gz = new MemoryStream();
        await ForestSerializer.SerializeAsync(f, gz);

        // Compare against uncompressed JSON of the same forest
        var rawJson = System.Text.Json.JsonSerializer.Serialize(f);
        var rawBytes = System.Text.Encoding.UTF8.GetByteCount(rawJson);

        double ratio = (double)gz.Length / rawBytes;
        Assert.True(ratio < 0.5,
            $"Gzip should compress >50%. Got {gz.Length} / {rawBytes} = {ratio:P1}");
    }
}
