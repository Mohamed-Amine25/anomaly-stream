using System.IO.Compression;
using System.Text.Json;
using AnomalyStream.Core.Forest;

namespace AnomalyStream.Core.Serialization;

/// <summary>
/// Serializes the forest to GZIP'd JSON for storage in S3. JSON is chosen
/// for cross-language inspectability (your Python notebooks can also load
/// the model) and GZIP cuts the artifact roughly 80% versus raw JSON.
/// </summary>
public static class ForestSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        IncludeFields = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task SerializeAsync(ExtendedHalfSpaceForest forest, Stream output)
    {
        await using var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true);
        await JsonSerializer.SerializeAsync(gzip, forest, Options);
    }

    public static async Task<ExtendedHalfSpaceForest> DeserializeAsync(Stream input)
    {
        await using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: true);
        var forest = await JsonSerializer.DeserializeAsync<ExtendedHalfSpaceForest>(gzip, Options);
        return forest ?? throw new InvalidDataException("Forest JSON deserialized to null");
    }
}
