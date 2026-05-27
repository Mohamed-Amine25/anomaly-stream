namespace AnomalyStream.Core.Models;

/// <summary>
/// An incoming data point to be scored. Generic numeric feature vector —
/// callers tag it with an Id for traceability and an optional timestamp.
/// </summary>
public sealed record Event(
    string Id,
    double[] Features,
    DateTimeOffset? Timestamp = null,
    string? Source = null
);
