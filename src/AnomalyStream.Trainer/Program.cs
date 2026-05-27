using System.Diagnostics;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using AnomalyStream.Core.Forest;
using AnomalyStream.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace AnomalyStream.Trainer;

/// <summary>
/// Nightly retraining job. Runs as an ECS Fargate task on a schedule
/// (EventBridge cron, typically 02:00 UTC). Lives outside Lambda because
/// training can take 5-30 minutes depending on data volume — way past
/// Lambda's 15-minute hard limit.
///
/// Pipeline:
///   1. Read recent events from s3://raw-events/yyyy=*/mm=*/dd=*/*.jsonl
///   2. Build a fresh ExtendedHalfSpaceForest, fit on the data
///   3. Bump version, serialize to gzip JSON
///   4. Upload to s3://models/current/forest.json.gz (atomic via temp key + copy)
///   5. Keep a versioned archive at s3://models/archive/v{N}/forest.json.gz
/// </summary>
internal static class Program
{
    private static readonly ILoggerFactory LoggerFactory =
        Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        }));

    private static readonly ILogger Log = LoggerFactory.CreateLogger("Trainer");

    public static async Task<int> Main(string[] args)
    {
        var rawBucket = Env("RAW_EVENTS_BUCKET");
        var modelBucket = Env("MODEL_BUCKET");
        var dayPrefix = args.Length > 0 ? args[0] : DateTime.UtcNow.AddDays(-1).ToString("yyyy/MM/dd");

        var s3 = new AmazonS3Client();
        var sw = Stopwatch.StartNew();

        Log.LogInformation("Trainer starting. raw={Raw} model={Model} day={Day}",
            rawBucket, modelBucket, dayPrefix);

        // 1. Pull recent training data
        var data = await LoadRecentEventsAsync(s3, rawBucket, dayPrefix);
        if (data.Count == 0)
        {
            Log.LogWarning("No training data found under prefix {Prefix}. Skipping retrain.", dayPrefix);
            return 1;
        }
        var dimensions = data[0].Length;
        Log.LogInformation("Loaded {N} events × {D}d", data.Count, dimensions);

        // 2. Build + fit fresh forest
        var forest = ExtendedHalfSpaceForest.Build(
            numTrees: 100, dimensions: dimensions, maxDepth: 8, seed: 42);
        forest.Fit(data);

        // 3. Determine next version number
        forest.Version = await NextVersionAsync(s3, modelBucket);

        // 4. Serialize + atomic upload (temp → copy → delete temp)
        using var buf = new MemoryStream();
        await ForestSerializer.SerializeAsync(forest, buf);
        buf.Position = 0;

        var tempKey = $"models/_staging/forest-v{forest.Version}.json.gz";
        var liveKey = "models/current/forest.json.gz";
        var archiveKey = $"models/archive/v{forest.Version}/forest.json.gz";

        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = modelBucket, Key = tempKey, InputStream = buf,
            ContentType = "application/gzip",
            Metadata = { ["x-amz-meta-version"] = forest.Version.ToString() },
        });

        // Atomic-ish swap to the live key (S3 PUTs are atomic per key)
        await s3.CopyObjectAsync(modelBucket, tempKey, modelBucket, liveKey);
        await s3.CopyObjectAsync(modelBucket, tempKey, modelBucket, archiveKey);
        await s3.DeleteObjectAsync(modelBucket, tempKey);

        Log.LogInformation("✓ Trained + published forest v{V} ({Trees} trees, {D}d) in {Sec:F1}s",
            forest.Version, forest.Trees.Count, dimensions, sw.Elapsed.TotalSeconds);
        return 0;
    }

    private static async Task<List<double[]>> LoadRecentEventsAsync(IAmazonS3 s3, string bucket, string prefix)
    {
        var data = new List<double[]>();
        string? continuationToken = null;
        do
        {
            var resp = await s3.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = bucket, Prefix = prefix, ContinuationToken = continuationToken,
            });
            foreach (var obj in resp.S3Objects)
            {
                if (!obj.Key.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;
                using var getResp = await s3.GetObjectAsync(bucket, obj.Key);
                using var reader = new StreamReader(getResp.ResponseStream);
                string? line;
                while ((line = await reader.ReadLineAsync()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var doc = JsonDocument.Parse(line);
                    if (!doc.RootElement.TryGetProperty("features", out var feats)) continue;
                    var vec = new double[feats.GetArrayLength()];
                    int i = 0;
                    foreach (var f in feats.EnumerateArray()) vec[i++] = f.GetDouble();
                    data.Add(vec);
                }
            }
            continuationToken = resp.IsTruncated == true ? resp.NextContinuationToken : null;
        } while (continuationToken is not null);
        return data;
    }

    private static async Task<int> NextVersionAsync(IAmazonS3 s3, string bucket)
    {
        try
        {
            var meta = await s3.GetObjectMetadataAsync(bucket, "models/current/forest.json.gz");
            var v = meta.Metadata["x-amz-meta-version"];
            return int.TryParse(v, out var n) ? n + 1 : 1;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return 1;
        }
    }

    private static string Env(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} environment variable is required");
}
