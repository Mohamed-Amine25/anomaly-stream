using AnomalyStream.Core.Forest;
using AnomalyStream.Core.Models;

namespace AnomalyStream.Core.Streaming;

/// <summary>
/// Streaming wrapper around <see cref="ExtendedHalfSpaceForest"/>.
///
/// Real-world telemetry drifts over time — the distribution of normal
/// events at hour 1 isn't the same as at hour 24. This wrapper maintains
/// a sliding window of the latest N points and periodically rebuilds the
/// forest from that window, so the model tracks concept drift.
///
/// This is the "S-EHsForest" piece of the algorithm: Streaming Extended
/// Half-Space Forest. The S- prefix is the streaming/window extension.
/// </summary>
public sealed class StreamingForest
{
    private readonly Queue<double[]> _window;
    private readonly int _windowSize;
    private readonly int _refitEvery;
    private int _eventsSinceRefit;

    public ExtendedHalfSpaceForest Forest { get; private set; }

    public StreamingForest(ExtendedHalfSpaceForest forest, int windowSize = 2048, int refitEvery = 512)
    {
        Forest = forest;
        _windowSize = windowSize;
        _refitEvery = refitEvery;
        _window = new Queue<double[]>(windowSize);
    }

    /// <summary>
    /// Score a single event, then incorporate it into the rolling window.
    /// Triggers a forest refit every <c>refitEvery</c> events so the model
    /// stays current with the live distribution.
    /// </summary>
    public AnomalyScore ScoreAndUpdate(Event e)
    {
        var score = Forest.ScoreEvent(e);

        // Window maintenance — drop oldest if full, add newest
        if (_window.Count >= _windowSize) _window.Dequeue();
        _window.Enqueue(e.Features);

        _eventsSinceRefit++;
        if (_eventsSinceRefit >= _refitEvery && _window.Count >= _windowSize / 4)
        {
            RefitFromWindow();
            _eventsSinceRefit = 0;
        }

        return score;
    }

    private void RefitFromWindow()
    {
        // Rebuild trees from current window. A real implementation could
        // do this in a background task and atomically swap forest references,
        // but for the per-Lambda-invocation use case, in-line is fine.
        var refit = ExtendedHalfSpaceForest.Build(
            numTrees: Forest.Trees.Count,
            dimensions: Forest.Dimensions,
            maxDepth: Forest.MaxDepth,
            seed: Random.Shared.Next());
        refit.Threshold = Forest.Threshold;
        refit.Version = Forest.Version + 1;
        refit.Fit(_window);
        Forest = refit;
    }
}
