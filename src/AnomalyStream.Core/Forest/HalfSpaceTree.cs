using System.Text.Json.Serialization;

namespace AnomalyStream.Core.Forest;

/// <summary>
/// A single Extended Half-Space Tree node. Each non-leaf node holds a
/// random hyperplane (normal vector + bias). A point's traversal goes
/// LEFT if &lt;point, normal&gt; - bias &lt; 0, otherwise RIGHT.
/// Leaves track how many training points landed there — the inverse of
/// that mass becomes the anomaly contribution.
/// </summary>
public sealed class HalfSpaceTreeNode
{
    public double[]? Normal { get; set; }
    public double Bias { get; set; }
    public int Depth { get; set; }

    // Counts (leaves use Count; internal nodes track Mass for path-length scoring)
    public int Mass { get; set; }

    public HalfSpaceTreeNode? Left { get; set; }
    public HalfSpaceTreeNode? Right { get; set; }

    [JsonIgnore]
    public bool IsLeaf => Left is null && Right is null;
}

/// <summary>
/// One tree in the Extended Half-Space Forest. Constructed with a random
/// projection at every internal node. Path length acts as the anomaly
/// signal (shorter path = more anomalous).
/// </summary>
public sealed class HalfSpaceTree
{
    public HalfSpaceTreeNode Root { get; set; } = new();
    public int MaxDepth { get; set; } = 8;

    public HalfSpaceTree() { }

    public HalfSpaceTree(int dimensions, int maxDepth, Random rng)
    {
        MaxDepth = maxDepth;
        Root = BuildRecursive(dimensions, depth: 0, rng);
    }

    private HalfSpaceTreeNode BuildRecursive(int dim, int depth, Random rng)
    {
        var node = new HalfSpaceTreeNode { Depth = depth };
        if (depth >= MaxDepth) return node;

        // Random hyperplane: unit-norm normal vector, uniform bias in [-1, 1]
        node.Normal = RandomUnitVector(dim, rng);
        node.Bias = rng.NextDouble() * 2.0 - 1.0;
        node.Left = BuildRecursive(dim, depth + 1, rng);
        node.Right = BuildRecursive(dim, depth + 1, rng);
        return node;
    }

    private static double[] RandomUnitVector(int dim, Random rng)
    {
        var v = new double[dim];
        double sumSq = 0;
        for (int i = 0; i < dim; i++)
        {
            // Box-Muller for a standard normal sample
            double u1 = 1.0 - rng.NextDouble();
            double u2 = 1.0 - rng.NextDouble();
            v[i] = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            sumSq += v[i] * v[i];
        }
        double norm = Math.Sqrt(sumSq);
        for (int i = 0; i < dim; i++) v[i] /= norm;
        return v;
    }

    /// <summary>
    /// Increment the mass counters along the path the point would take.
    /// Used during training and online updates.
    /// </summary>
    public void Fit(double[] x)
    {
        var node = Root;
        while (node is not null)
        {
            node.Mass++;
            if (node.IsLeaf) break;
            node = Project(node, x) ? node.Right : node.Left;
        }
    }

    /// <summary>
    /// Return the path length (number of internal nodes traversed). Shorter
    /// paths mean the point landed in a region with little training mass —
    /// the canonical anomaly signal from Half-Space / Isolation Forests.
    /// </summary>
    public int PathLength(double[] x)
    {
        int length = 0;
        var node = Root;
        while (node is not null && !node.IsLeaf)
        {
            length++;
            if (node.Mass == 0) break; // no training data here → terminate early
            node = Project(node, x) ? node.Right : node.Left;
        }
        return length;
    }

    private static bool Project(HalfSpaceTreeNode node, double[] x)
    {
        double dot = 0;
        var n = node.Normal!;
        for (int i = 0; i < n.Length; i++) dot += n[i] * x[i];
        return dot - node.Bias >= 0;
    }
}
