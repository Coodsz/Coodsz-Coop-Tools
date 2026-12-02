using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>
/// Calls and delegates between the mod's own methods. A call to a virtual method also reaches every mod override of
/// it with the same name and parameter count, so a call through an interface or base class isn't lost.
/// </summary>
internal sealed class CallGraph
{
    private readonly ILookup<(string Name, int Parameters), MethodDefinition> _virtuals;
    private readonly Dictionary<MethodDefinition, HashSet<MethodDefinition>> _edges = new();

    internal CallGraph(IEnumerable<MethodDefinition> methods)
    {
        _virtuals = methods.Where(m => m.IsVirtual).ToLookup(m => (m.Name, m.Parameters.Count));
    }

    /// <summary>A call from one mod method to another, plus every mod override it could dispatch to.</summary>
    internal void AddCall(MethodDefinition from, MethodDefinition to)
    {
        AddEdge(from, to);
        // Abstract methods are always virtual in IL, so IsVirtual covers them.
        if (!to.IsVirtual) return;
        foreach (var other in _virtuals[(to.Name, to.Parameters.Count)]) AddEdge(from, other);
    }

    /// <summary>One mod method reaching exactly one other, such as a delegate made with ldftn.</summary>
    internal void AddEdge(MethodDefinition from, MethodDefinition to)
    {
        if (!_edges.TryGetValue(from, out var set)) _edges[from] = set = new HashSet<MethodDefinition>();
        set.Add(to);
    }

    /// <summary>Every method some mod method calls or makes a delegate to.</summary>
    internal HashSet<MethodDefinition> Called() => _edges.Values.SelectMany(targets => targets).ToHashSet();

    /// <summary>Every method reachable from the start methods, the start methods included.</summary>
    internal HashSet<MethodDefinition> Reach(IEnumerable<MethodDefinition> starts) => Walk(starts).Keys.ToHashSet();

    /// <summary>
    /// A breadth first walk from the start methods: each reached method with the method it was first reached from
    /// (null for a start), so a path back to a start can be rebuilt.
    /// </summary>
    internal Dictionary<MethodDefinition, MethodDefinition?> Walk(IEnumerable<MethodDefinition> starts)
    {
        var parent = new Dictionary<MethodDefinition, MethodDefinition?>();
        var queue = new Queue<MethodDefinition>();
        foreach (var start in starts)
            if (parent.TryAdd(start, null)) queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var method = queue.Dequeue();
            if (!_edges.TryGetValue(method, out var next)) continue;
            foreach (var callee in next)
                if (parent.TryAdd(callee, method)) queue.Enqueue(callee);
        }
        return parent;
    }
}
