using Amazon.S3;
using Amazon.S3.Model;

namespace AnomalyStream.Lambda;

public interface IS3ModelReader
{
    Task<Stream> OpenAsync(string bucket, string key, CancellationToken ct);
}

/// <summary>
/// Thin wrapper around AWSSDK.S3 for reading the serialized forest.
/// Kept behind an interface so unit tests can inject an in-memory stream.
/// </summary>
public sealed class S3ModelReader : IS3ModelReader
{
    private readonly IAmazonS3 _s3;

    public S3ModelReader(IAmazonS3 s3) => _s3 = s3;

    public async Task<Stream> OpenAsync(string bucket, string key, CancellationToken ct)
    {
        var resp = await _s3.GetObjectAsync(new GetObjectRequest
        {
            BucketName = bucket,
            Key = key,
        }, ct);
        return resp.ResponseStream;
    }
}
