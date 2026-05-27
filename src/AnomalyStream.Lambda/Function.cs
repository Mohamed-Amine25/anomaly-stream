using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.S3;
using AnomalyStream.Core.Models;

namespace AnomalyStream.Lambda;

// Source-generated JSON serializer — eliminates reflection at runtime,
// trims ~150 ms off cold starts and makes AOT-compatible builds easier.
[JsonSerializable(typeof(APIGatewayHttpApiV2ProxyRequest))]
[JsonSerializable(typeof(APIGatewayHttpApiV2ProxyResponse))]
[JsonSerializable(typeof(ScoreRequest))]
[JsonSerializable(typeof(AnomalyScore))]
[JsonSerializable(typeof(ErrorResponse))]
internal partial class LambdaJsonContext : JsonSerializerContext { }

public sealed record ScoreRequest(string Id, double[] Features);
public sealed record ErrorResponse(string Error);

public class Function
{
    // Static field — survives across warm invocations
    private static readonly IS3ModelReader S3Reader = new S3ModelReader(new AmazonS3Client());
    private static readonly string Bucket = Environment.GetEnvironmentVariable("MODEL_BUCKET")
                                            ?? throw new InvalidOperationException("MODEL_BUCKET env var required");
    private static readonly string Key = Environment.GetEnvironmentVariable("MODEL_KEY")
                                         ?? "models/current/forest.json.gz";

    public static async Task Main()
    {
        // Bootstrap the Lambda function with the source-generated serializer.
        // This is the .NET 8 isolated-process entrypoint pattern — strictly
        // faster cold starts than the older Class Library hosting model.
        Func<APIGatewayHttpApiV2ProxyRequest, ILambdaContext, Task<APIGatewayHttpApiV2ProxyResponse>> handler = HandleAsync;
        await LambdaBootstrapBuilder
            .Create(handler, new SourceGeneratorLambdaJsonSerializer<LambdaJsonContext>())
            .Build()
            .RunAsync();
    }

    public static async Task<APIGatewayHttpApiV2ProxyResponse> HandleAsync(
        APIGatewayHttpApiV2ProxyRequest req,
        ILambdaContext ctx)
    {
        var ct = ctx.RemainingTime > TimeSpan.FromSeconds(2)
            ? new CancellationTokenSource(ctx.RemainingTime - TimeSpan.FromSeconds(2)).Token
            : CancellationToken.None;

        try
        {
            if (string.IsNullOrEmpty(req.Body))
                return BadRequest("Missing request body");

            var payload = JsonSerializer.Deserialize<ScoreRequest>(
                req.Body, LambdaJsonContext.Default.ScoreRequest);

            if (payload is null || payload.Features is null || payload.Features.Length == 0)
                return BadRequest("Invalid payload: need Id + non-empty Features[]");

            var forest = await ModelCache.GetAsync(Bucket, Key, S3Reader, ct);
            if (payload.Features.Length != forest.Dimensions)
                return BadRequest($"Forest expects {forest.Dimensions} features; got {payload.Features.Length}");

            var score = forest.ScoreEvent(new Event(payload.Id, payload.Features));

            return new APIGatewayHttpApiV2ProxyResponse
            {
                StatusCode = 200,
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                Body = JsonSerializer.Serialize(score, LambdaJsonContext.Default.AnomalyScore),
            };
        }
        catch (JsonException ex)
        {
            return BadRequest($"Invalid JSON: {ex.Message}");
        }
        catch (Exception ex)
        {
            ctx.Logger.LogError($"Inference failed: {ex}");
            return new APIGatewayHttpApiV2ProxyResponse
            {
                StatusCode = 500,
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                Body = JsonSerializer.Serialize(new ErrorResponse("Internal error"),
                    LambdaJsonContext.Default.ErrorResponse),
            };
        }
    }

    private static APIGatewayHttpApiV2ProxyResponse BadRequest(string msg) => new()
    {
        StatusCode = 400,
        Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
        Body = JsonSerializer.Serialize(new ErrorResponse(msg), LambdaJsonContext.Default.ErrorResponse),
    };
}
