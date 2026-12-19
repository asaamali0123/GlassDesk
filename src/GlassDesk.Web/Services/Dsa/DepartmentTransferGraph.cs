using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Dsa;

public sealed record TransferEdge(
    string FromDepartmentId,
    string ToDepartmentId,
    int Weight,
    IReadOnlyList<string> ComplaintPublicIds
);

public sealed record DepartmentVertex(
    string DepartmentId,
    string DepartmentName,
    string DepartmentCode,
    int OutDegree,
    int InDegree,
    int TotalOutboundWeight,
    int TotalInboundWeight
);

public sealed record RoutingCycleResult(
    IReadOnlyList<string> DepartmentPathNames,
    int BottleneckEdgeWeight
);

public sealed record PingPongComplaintResult(
    string PublicComplaintId,
    IReadOnlyList<string> HopDepartmentNames
);

public sealed record BfsReachabilityRow(
    string DepartmentId,
    string DepartmentName,
    string DepartmentCode,
    int Hops
);

/// <summary>
/// Custom C# Directed Weighted Adjacency-List Graph representing inter-department complaint transfers.
/// Implements:
/// 1. 3-Color DFS Cycle Detection O(V + E) for detecting routing loops (e.g. A -> B -> A ping-pong).
/// 2. Queue-based BFS Reachability O(V + E) for shortest transfer hop distances from a source department.
/// </summary>
public class DepartmentTransferGraph
{
    private readonly Dictionary<string, DepartmentVertex> _vertices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, (int Weight, HashSet<string> PublicIds)>> _adj =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _inDegree = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _inWeight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _outWeight = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PingPongComplaintResult> _pingPongComplaints = new();

    public int VertexCount => _vertices.Count;
    public int EdgeCount => _adj.Values.Sum(targets => targets.Count);

    public static DepartmentTransferGraph BuildFromActions(
        IEnumerable<Department> departments,
        IEnumerable<ComplaintAction> transferActions)
    {
        var graph = new DepartmentTransferGraph();

        foreach (var dept in departments)
        {
            if (!string.IsNullOrWhiteSpace(dept.Id))
            {
                graph.EnsureVertex(dept.Id, dept.Name, dept.Code);
            }
        }

        // Track ordered per-complaint hops to identify ping-pong complaints revisiting a department
        var orderedActions = transferActions
            .Where(a => !string.IsNullOrWhiteSpace(a.FromDepartmentId) &&
                        !string.IsNullOrWhiteSpace(a.ToDepartmentId) &&
                        !string.Equals(a.FromDepartmentId, a.ToDepartmentId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.TimestampUtc)
            .ToList();

        var complaintHops = new Dictionary<string, List<(string DeptId, string DeptName)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var action in orderedActions)
        {
            var fromId = action.FromDepartmentId!;
            var toId = action.ToDepartmentId!;
            var fromName = string.IsNullOrWhiteSpace(action.FromDepartmentName) ? fromId : action.FromDepartmentName;
            var toName = string.IsNullOrWhiteSpace(action.ToDepartmentName) ? toId : action.ToDepartmentName;

            graph.EnsureVertex(fromId, fromName, "");
            graph.EnsureVertex(toId, toName, "");
            graph.AddDirectedEdge(fromId, toId, action.PublicComplaintId);

            if (!string.IsNullOrWhiteSpace(action.PublicComplaintId))
            {
                if (!complaintHops.TryGetValue(action.PublicComplaintId, out var hops))
                {
                    hops = new List<(string, string)> { (fromId, fromName) };
                    complaintHops[action.PublicComplaintId] = hops;
                }
                else if (hops[^1].DeptId != fromId)
                {
                    hops.Add((fromId, fromName));
                }
                hops.Add((toId, toName));
            }
        }

        foreach (var kv in complaintHops)
        {
            var visitedDepts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasCycle = false;
            foreach (var hop in kv.Value)
            {
                if (!visitedDepts.Add(hop.DeptId))
                {
                    hasCycle = true;
                    break;
                }
            }

            if (hasCycle)
            {
                graph._pingPongComplaints.Add(new PingPongComplaintResult(
                    kv.Key,
                    kv.Value.Select(h => h.DeptName).ToList()));
            }
        }

        graph.RefreshVertexDegrees();
        return graph;
    }

    public void EnsureVertex(string id, string name, string code)
    {
        if (_vertices.TryGetValue(id, out var existing))
        {
            if (string.IsNullOrWhiteSpace(existing.DepartmentCode) && !string.IsNullOrWhiteSpace(code))
            {
                _vertices[id] = existing with { DepartmentCode = code };
            }
            return;
        }

        _vertices[id] = new DepartmentVertex(id, name, code, 0, 0, 0, 0);
        _adj[id] = new Dictionary<string, (int, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);
        _inDegree[id] = 0;
        _inWeight[id] = 0;
        _outWeight[id] = 0;
    }

    public void AddDirectedEdge(string fromId, string toId, string? publicComplaintId = null)
    {
        if (!_adj.TryGetValue(fromId, out var targets))
        {
            targets = new Dictionary<string, (int, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);
            _adj[fromId] = targets;
        }

        if (targets.TryGetValue(toId, out var existing))
        {
            if (!string.IsNullOrWhiteSpace(publicComplaintId))
            {
                existing.PublicIds.Add(publicComplaintId);
            }
            targets[toId] = (existing.Weight + 1, existing.PublicIds);
        }
        else
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(publicComplaintId))
            {
                set.Add(publicComplaintId);
            }
            targets[toId] = (1, set);
        }
    }

    private void RefreshVertexDegrees()
    {
        foreach (var id in _vertices.Keys)
        {
            _inDegree[id] = 0;
            _inWeight[id] = 0;
            _outWeight[id] = 0;
        }

        foreach (var (fromId, targets) in _adj)
        {
            int outSum = 0;
            foreach (var (toId, data) in targets)
            {
                outSum += data.Weight;
                _inDegree[toId] = _inDegree.GetValueOrDefault(toId) + 1;
                _inWeight[toId] = _inWeight.GetValueOrDefault(toId) + data.Weight;
            }
            _outWeight[fromId] = outSum;
        }

        foreach (var id in _vertices.Keys.ToList())
        {
            var v = _vertices[id];
            _vertices[id] = v with
            {
                OutDegree = _adj.TryGetValue(id, out var t) ? t.Count : 0,
                InDegree = _inDegree.GetValueOrDefault(id),
                TotalOutboundWeight = _outWeight.GetValueOrDefault(id),
                TotalInboundWeight = _inWeight.GetValueOrDefault(id)
            };
        }
    }

    public IReadOnlyList<DepartmentVertex> GetVertices()
    {
        RefreshVertexDegrees();
        return _vertices.Values
            .OrderByDescending(v => v.TotalOutboundWeight + v.TotalInboundWeight)
            .ThenBy(v => v.DepartmentName)
            .ToList();
    }

    public IReadOnlyList<PingPongComplaintResult> GetPingPongComplaints() => _pingPongComplaints;

    public string? GetHighestTrafficDepartmentId()
    {
        RefreshVertexDegrees();
        return _vertices.Values
            .OrderByDescending(v => v.TotalOutboundWeight)
            .ThenByDescending(v => v.OutDegree)
            .ThenBy(v => v.DepartmentName)
            .Select(v => v.DepartmentId)
            .FirstOrDefault();
    }

    /// <summary>
    /// 3-Color DFS Cycle Detection (0 = White/Unvisited, 1 = Gray/Visiting, 2 = Black/Visited).
    /// Time: O(V + E), Space: O(V).
    /// </summary>
    public List<RoutingCycleResult> DetectRoutingCycles()
    {
        var color = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<string>();
        var cycles = new List<RoutingCycleResult>();
        var seenSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var nodeId in _vertices.Keys.OrderBy(k => k))
        {
            if (color.GetValueOrDefault(nodeId) == 0)
            {
                DfsVisit(nodeId, color, stack, cycles, seenSignatures);
            }
        }

        return cycles;
    }

    private void DfsVisit(
        string u,
        Dictionary<string, int> color,
        List<string> stack,
        List<RoutingCycleResult> cycles,
        HashSet<string> seenSignatures)
    {
        color[u] = 1; // Gray
        stack.Add(u);

        if (_adj.TryGetValue(u, out var neighbors))
        {
            foreach (var v in neighbors.Keys.OrderBy(k => k))
            {
                int vColor = color.GetValueOrDefault(v);
                if (vColor == 1)
                {
                    int cycleStart = stack.IndexOf(v);
                    if (cycleStart >= 0)
                    {
                        var cycleIds = stack.Skip(cycleStart).Append(v).ToList();
                        var minEdgeWeight = int.MaxValue;
                        for (int i = 0; i < cycleIds.Count - 1; i++)
                        {
                            var w = _adj[cycleIds[i]][cycleIds[i + 1]].Weight;
                            if (w < minEdgeWeight) minEdgeWeight = w;
                        }

                        var coreSorted = string.Join("|", cycleIds.Take(cycleIds.Count - 1).OrderBy(x => x));
                        if (seenSignatures.Add(coreSorted))
                        {
                            var names = cycleIds
                                .Select(id => _vertices.TryGetValue(id, out var dv)
                                    ? (string.IsNullOrWhiteSpace(dv.DepartmentCode) ? dv.DepartmentName : $"{dv.DepartmentName} ({dv.DepartmentCode})")
                                    : id)
                                .ToList();
                            cycles.Add(new RoutingCycleResult(names, minEdgeWeight == int.MaxValue ? 1 : minEdgeWeight));
                        }
                    }
                }
                else if (vColor == 0)
                {
                    DfsVisit(v, color, stack, cycles, seenSignatures);
                }
            }
        }

        stack.RemoveAt(stack.Count - 1);
        color[u] = 2; // Black
    }

    /// <summary>
    /// Queue-based Breadth-First Search (BFS) computing shortest directed transfer hop distances
    /// from sourceDepartmentId. Time: O(V + E), Space: O(V).
    /// </summary>
    public List<BfsReachabilityRow> FindReachableDepartmentsBfs(string? sourceDepartmentId)
    {
        if (string.IsNullOrWhiteSpace(sourceDepartmentId) || !_vertices.ContainsKey(sourceDepartmentId))
        {
            return new List<BfsReachabilityRow>();
        }

        var distances = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [sourceDepartmentId] = 0
        };
        var queue = new Queue<string>();
        queue.Enqueue(sourceDepartmentId);

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            int nextDist = distances[u] + 1;

            if (_adj.TryGetValue(u, out var neighbors))
            {
                foreach (var v in neighbors.Keys.OrderBy(k => k))
                {
                    if (!distances.ContainsKey(v))
                    {
                        distances[v] = nextDist;
                        queue.Enqueue(v);
                    }
                }
            }
        }

        return distances
            .Where(kv => kv.Value > 0)
            .Select(kv =>
            {
                var dv = _vertices[kv.Key];
                return new BfsReachabilityRow(dv.DepartmentId, dv.DepartmentName, dv.DepartmentCode, kv.Value);
            })
            .OrderBy(r => r.Hops)
            .ThenBy(r => r.DepartmentName)
            .ToList();
    }
}