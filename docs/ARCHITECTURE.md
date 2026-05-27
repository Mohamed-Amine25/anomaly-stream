# Architecture — Design Decisions and Trade-offs

This document explains the *why* behind the structure. Read it alongside the README.

---

## 1. Why split Lambda + ECS instead of just one?

The original instinct was "put everything on Lambda." It doesn't survive contact with reality:

| Concern | Lambda | ECS Fargate | Decision |
|---|---|---|---|
| Per-event inference (1-50 ms work) | ✅ Ideal — pay per invocation, scales to zero | ❌ Always-on overhead | **Lambda** |
| Nightly retraining (5-30 min, several GB RAM peak) | ❌ 15-min hard limit, 10 GB RAM ceiling, no GPU | ✅ Configurable up to 120 GB RAM, hours-long tasks | **ECS Fargate** |
| Model artifact storage | ❌ Lambda ephemeral `/tmp` is per-container | ✅ But you'd still need S3 for sharing | **S3** (both read from it) |

Splitting the workload across the right tool is the architectural decision that matters most. Forcing everything into Lambda would have meant either:
- Pre-training offline on my laptop and uploading manually (not "serverless")
- Streaming partial fits inside Lambda invocations (slow, fragile, doesn't bound retraining time)

## 2. Why source-generated JSON, isolated runtime, SnapStart, arm64?

Each of these is a small win. Stacked, they're the difference between "this is too slow for an API" and "this feels native."

**Source-generated JSON serializer** (`[JsonSerializable]` attributes in `Function.cs`)
> Without it, System.Text.Json builds the serialization plan via reflection on first use. On a cold container that's ~120 ms of latency. The source generator produces metadata at compile time so the first invocation is as fast as the thousandth.

**.NET 8 isolated process model** (vs the older Lambda-Class-Library hosting)
> Isolated runtime keeps your assemblies separate from the Lambda host. Smaller deploy, faster startup, and you control the JSON serializer. Class-library hosting has been deprecated for new projects.

**Lambda SnapStart** (`SnapStart: ApplyOn: PublishedVersions`)
> SnapStart snapshots the JVM/CLR state after `Main()` runs, then restores from snapshot on cold start. For .NET 8 it cuts ~1.5s of init time to ~200ms. Only works on published function versions (hence the `AutoPublishAlias`).

**arm64 Graviton** (`Architectures: [arm64]`)
> AWS prices arm64 Lambda at ~20% less than x86_64 with identical performance for managed runtimes. Zero downside — your .NET code is just IL.

## 3. Static `ModelCache` — the single most impactful perf optimization

A naive implementation pulls the forest from S3 on every invocation:
```
Request → Lambda starts → S3 GET (200 ms) → deserialize (50 ms) → score (5 ms) → respond
```

The reality is that Lambda **reuses containers across invocations** for ~10-15 minutes of warm idle. Storing the forest in a `static` field means:
```
First request:  Start → S3 GET → deserialize → CACHE → score → respond  (255 ms)
2nd-1000th:     Start → cached forest → score → respond                  (7 ms)
```

This is so impactful that the entire `ModelCache.cs` file is dedicated to making it correct (double-checked locking, async-safe, invalidation hook for when the model is updated).

## 4. Why S3 versioning + atomic model swap?

The trainer writes to `s3://models/_staging/forest-v{N}.json.gz`, then `CopyObject` to `s3://models/current/forest.json.gz`. Why not write directly?

- **S3 PUT is atomic per key**, but a Lambda invocation in flight while a PUT is happening can read either the old or new bytes — there's no guarantee.
- **CopyObject is also atomic** but happens server-side in microseconds — much less likely to be observed mid-flight.
- **Versioning** on the bucket means we can roll back to any prior model if the new one is bad.
- **Archival copy** to `s3://models/archive/v{N}/` preserves every version forever for reproducibility.

Combined with the metadata field `x-amz-meta-version`, the next training run can fetch the current version's number and increment monotonically — no central counter needed.

## 5. Honesty: what's not yet here

This is a portfolio project, not a production service. Things I deliberately scoped out:

- **No webhook to invalidate `ModelCache` on retrain.** Currently the cache is only invalidated by container recycling (eventually). For production, an S3 event → Lambda alias → cache invalidation via SQS or alias version bump would be the move.
- **No A/B testing.** Lambda alias weighting could send 10% of traffic to a new model version for shadow comparison.
- **No metric emission.** Should emit anomaly-score percentiles and latency histograms to CloudWatch via EMF.
- **No CDK / Terraform.** SAM is fine for one service; CDK would be cleaner once there are multiple services.
- **Local dev story is rough.** No SAM local invoke setup, no docker-compose for the trainer. Easy to add.

These are reasonable next steps if someone wanted to extend the project.

## 6. References

- Tan, S.C., Ting, K.M., Liu, T.F. (2011). **Fast Anomaly Detection for Streaming Data**. *IJCAI*.
- Eloudrhiri, M.A. (2025). **Streaming Extended Half-Space Forest for Real-Time Anomaly Detection in Data Streams**. *M.Sc. Thesis, Al Akhawayn University*.
- AWS docs: [Lambda .NET 8 isolated runtime](https://docs.aws.amazon.com/lambda/latest/dg/lambda-csharp.html), [SnapStart for .NET](https://docs.aws.amazon.com/lambda/latest/dg/snapstart.html), [Graviton2 (arm64) for Lambda](https://aws.amazon.com/blogs/aws/aws-lambda-functions-powered-by-aws-graviton2-processor-run-your-functions-on-arm-and-get-up-to-34-better-price-performance/)
