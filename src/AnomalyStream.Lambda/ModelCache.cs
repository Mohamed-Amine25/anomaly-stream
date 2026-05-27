using System.Diagnostics;
using AnomalyStream.Core.Forest;
using AnomalyStream.Core.Serialization;

namespace AnomalyStream.Lambda;

/// <summary>
/// In-process forest cache that survives across warm Lambda invocations.
///
/// Cold start path (per worker container, ~once every ~15 min idle):
///   1. Pull serialized forest from S3 (network ~150 ms for ~3 MB gzip)
///   2. Deserialize JSON.gz into ExtendedHalfSpaceForest (~50 ms)
///   3. Cache in static field — every subsequent invocation hits memory only
///
/// This is the single biggest perf optimization in the project.
/// Without it, every Lambda invocation would re-pull from S3 → 200 ms p50
/// latency instead of <10 ms warm latency.
/// </summary>
internal static class ModelCache
{
    private static ExtendedHalfSpaceForest? _forest;
    private static readonly SemaphoreSlim _gate = new(1, 1);

    public static int? CurrentVersion => _forest?.Version;

    public static async Task<ExtendedHalfSpaceForest> GetAsync(
        string bucket,
        string key,
        IS3ModelReader s3,
        CancellationToken ct)
    {
        if (_forest is not null) return _forest;

        await _gate.WaitAsync(ct);
        try
        {
            if (_forest is not null) return _forest; // double-checked locking

            var sw = Stopwatch.StartNew();
            await using var stream = await s3.OpenAsync(bucket, key, ct);
            _forest = await ForestSerializer.DeserializeAsync(stream);
            sw.Stop();
            Console.WriteLine($"[ModelCache] Loaded forest v{_forest.Version} " +
                              $"({_forest.Trees.Count} trees, {_forest.Dimensions}d) in {sw.ElapsedMilliseconds} ms");
            return _forest;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Force the next Get to re-fetch. Wired up to the S3:ObjectCreated
    /// event that fires when the Trainer publishes a new model artifact.
    /// </summary>
    public static void Invalidate() => _forest = null;
}
