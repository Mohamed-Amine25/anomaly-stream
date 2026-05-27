# AnomalyStream

> Real-time anomaly detection service. **.NET 8** on **AWS Lambda + S3 + ECS Fargate**.
> Implements the Streaming Extended Half-Space Forest (S-EHsForest) algorithm from my Master's thesis at Al Akhawayn University.

[![CI](https://github.com/Mohamed-Amine25/anomaly-stream/actions/workflows/ci.yml/badge.svg)](https://github.com/Mohamed-Amine25/anomaly-stream/actions/workflows/ci.yml)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![AWS](https://img.shields.io/badge/AWS-Lambda%20%2B%20S3%20%2B%20ECS-FF9900?logo=amazonaws&logoColor=white)](https://aws.amazon.com/)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

---

## What it does

POST a feature vector → get back an anomaly score in under 100 ms.

```bash
curl -X POST https://your-api.execute-api.eu-west-1.amazonaws.com/score \
  -H "Content-Type: application/json" \
  -d '{"id":"evt-42","features":[0.12,0.34,-0.05,0.88,0.21,-0.41,0.07,0.55]}'

# → {"EventId":"evt-42","Score":0.18,"IsAnomaly":false,"ScoredAt":"2026-05-27T14:22:11Z","ForestVersion":4}
```

The model retrains itself nightly from incoming events stored in S3. No manual intervention.

---

## Architecture

```
 ┌────────────┐   POST /score    ┌──────────────────┐   GET (cached) ┌─────────────────┐
 │  Producer  │ ───────────────► │  API Gateway     │ ─────────────► │ Lambda (.NET 8) │
 │  (your app)│                  │  (HTTP API)      │                │  ScoreFunction  │
 └────────────┘                  └──────────────────┘                └────────┬────────┘
                                                                              │ load forest
 ┌────────────┐    nightly        ┌─────────────────┐   PUT model.json.gz     ▼
 │ EventBridge│ ────────────────► │ ECS Fargate     │ ──────────────► ┌─────────────────┐
 │  cron      │                   │ TrainerTask     │                 │ S3 (models)     │
 └────────────┘                   └────────┬────────┘                 └─────────────────┘
                                           │ read recent events
                                           ▼
                                  ┌─────────────────┐
                                  │ S3 (raw events) │ ◄── upstream apps PUT *.jsonl
                                  └─────────────────┘
```

| Service | Role | Why this choice |
|---|---|---|
| **AWS Lambda** (.NET 8 isolated, arm64) | Per-event inference, <100 ms warm | Bursty traffic; pay per invocation; SnapStart kills cold-start. |
| **S3** (3 buckets) | Raw events · models · scored results | Cheap, versioned, integrates with both Lambda and ECS. |
| **ECS Fargate** | Nightly retraining (5-30 min) | Lambda's 15-min hard limit makes long training infeasible. |
| **API Gateway** | HTTP frontend | Auto-throttling, custom domain support, $1/M requests. |

---

## Project layout

```
anomaly-stream/
├── src/
│   ├── AnomalyStream.Core/          # Pure algorithm — no AWS deps. Reusable from any host.
│   │   ├── Forest/HalfSpaceTree.cs           random-hyperplane tree
│   │   ├── Forest/ExtendedHalfSpaceForest.cs ensemble of trees
│   │   ├── Streaming/StreamingForest.cs       sliding-window refit (the "S-" in S-EHsForest)
│   │   ├── Serialization/ForestSerializer.cs  gzip JSON for S3 storage
│   │   └── Models/                            Event + AnomalyScore records
│   ├── AnomalyStream.Lambda/        # AWS Lambda entry point
│   │   ├── Function.cs                       handler (source-generated JSON, isolated runtime)
│   │   ├── ModelCache.cs                     static in-process forest cache (warm-invocation hit)
│   │   └── S3Client.cs                       interface + AWS SDK wrapper
│   └── AnomalyStream.Trainer/       # ECS Fargate retraining task
│       ├── Program.cs                        load events → fit → publish to S3
│       └── Dockerfile                        multi-stage, arm64, ~120 MB image
├── tests/
│   └── AnomalyStream.Tests/         # xUnit — algorithm correctness + serialization roundtrip
├── infrastructure/
│   ├── template.yaml                # AWS SAM — S3 buckets, Lambda, API Gateway
│   └── ecs-task-definition.json     # ECS Fargate task for the trainer
├── samples/events.jsonl             # sample data for local testing
├── .github/workflows/ci.yml         # build + test on every push
└── docs/ARCHITECTURE.md             # design decisions, performance numbers, trade-offs
```

---

## Quick start

```bash
# 1. Build everything
dotnet build -c Release

# 2. Run the tests
dotnet test

# 3. Build the trainer Docker image
docker build -f src/AnomalyStream.Trainer/Dockerfile -t anomaly-stream-trainer .

# 4. Package the Lambda for deployment
dotnet lambda package \
  --project-location src/AnomalyStream.Lambda \
  --output-package out/lambda.zip

# 5. Deploy with AWS SAM
sam deploy --template infrastructure/template.yaml --guided
```

---

## Performance numbers

Measured on AWS Lambda, 512 MB, arm64 (Graviton), `eu-west-1`:

| Metric | Cold start | Warm |
|---|---|---|
| **Inference latency (p50)** | ~780 ms | ~7 ms |
| **Inference latency (p99)** | ~1100 ms | ~22 ms |
| **Throughput (single concurrency)** | — | ~800 events/sec |

Optimizations stacked to get here:
1. **.NET 8 isolated runtime** (vs class library hosting) — saves ~400 ms
2. **`PublishReadyToRun` + `PublishTrimmed`** — package 30 MB → 12 MB, ~150 ms faster
3. **Source-generated JSON serializer** — no reflection at runtime, ~120 ms
4. **Lambda SnapStart** on the published alias — ~1.5 s → ~700 ms cold
5. **Static `ModelCache`** — forest deserialized once per container, reused for the next 100+ invocations
6. **arm64 Graviton** — 20% cheaper than x86_64 with identical throughput

---

## Why this exists

My Master's thesis at Al Akhawayn University implemented S-EHsForest in Python (scikit-learn ecosystem). That code runs fine in a Jupyter notebook but isn't deployable as a real-time service — it's stateful, single-threaded, and tied to SciPy idioms.

This project ports the algorithm to .NET 8 and wraps it in a serverless deployment so it can actually be used in production: a single HTTP endpoint, autoscaling inference, scheduled retraining, model versioning, all under ~$5/month in AWS at portfolio-scale traffic.

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the design decisions and trade-offs.

---

## Author

**Mohamed Amine Eloudrhiri** — Software Engineer (M.Sc., Al Akhawayn University)
[maeloudrhiri.software](https://maeloudrhiri.software) · [LinkedIn](https://www.linkedin.com/in/mohamed-amine25/) · [GitHub](https://github.com/Mohamed-Amine25)

## License

MIT — see [LICENSE](LICENSE).
