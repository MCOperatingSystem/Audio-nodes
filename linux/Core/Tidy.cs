// Tidy layout: arranges nodes in columns from left to right along the wires, without overlaps.
// The longest signal path goes in one straight row, everything else sits above or below it, close to what it's
// wired to. The result depends only on the nodes and their wires, never on where the nodes were before.
// Same file on Windows (Tidy.cs in the repo root) and Linux (linux/Core/Tidy.cs): keep it C# 5.
using System;
using System.Collections.Generic;
using System.Linq;

namespace AppToMic
{
    static class Tidy
    {
        const float GapX = 90, GapY = 40, GroupGap = 80;

        // Moves the given nodes and everything wired to them (the rest stay put and are kept clear of): part of a
        // wired-up setup can't be tidied without its other end. outY / inY: how far below the top of its node a wire
        // leaves / arrives. Returns the old positions of all moved nodes so the tidy can be undone.
        public static Dictionary<Node, float[]> Arrange(Graph g, List<Node> picked, float nodeW, Func<Node, float> heightOf, Func<Link, float> outY, Func<Link, float> inY)
        {
            var old = new Dictionary<Node, float[]>();
            if (picked.Count == 0) return old;
            List<Link> links; List<Node> all;
            lock (g.Lock) { links = g.Links.ToList(); all = g.Nodes.ToList(); }
            links = links.Where(l => l.From != l.To).OrderBy(l => l.From.Id).ThenBy(l => l.To.Id).ThenBy(l => l.FromPort).ThenBy(l => l.Port).ToList();

            var near = all.ToDictionary(n => n, n => new List<Node>());
            foreach (var l in links) { near[l.From].Add(l.To); near[l.To].Add(l.From); }

            // groups of connected nodes, biggest first; lone nodes go in a grid at the end
            var seen = new HashSet<Node>(); var groups = new List<List<Node>>(); var lone = new List<Node>();
            foreach (var start in picked.Where(near.ContainsKey).OrderBy(n => n.Id))
            {
                if (!seen.Add(start)) continue;
                var grp = new List<Node>(); var stack = new Stack<Node>(); stack.Push(start);
                while (stack.Count > 0)
                {
                    var n = stack.Pop(); grp.Add(n);
                    foreach (var m in near[n]) if (seen.Add(m)) stack.Push(m);
                }
                if (grp.Count == 1) lone.Add(start); else groups.Add(grp.OrderBy(n => n.Id).ToList());
            }
            if (seen.Count == 0) return old;
            foreach (var n in seen) old[n] = new float[] { n.X, n.Y };
            float left = seen.Min(n => n.X), top = seen.Min(n => n.Y);

            float y0 = top;
            foreach (var grp in groups.OrderByDescending(x => x.Count).ThenBy(x => x[0].Id))
            {
                var inGroup = new HashSet<Node>(grp);
                new GroupLayout(grp, links.Where(l => inGroup.Contains(l.From)).ToList(), nodeW, heightOf, outY, inY).Apply(left, y0);
                y0 = grp.Max(n => n.Y + heightOf(n)) + GroupGap;
            }
            if (lone.Count > 0)
            {
                int perRow = Math.Max(1, Math.Min(6, (int)Math.Ceiling(Math.Sqrt(lone.Count))));
                float x = left, rowH = 0; int c = 0;
                foreach (var n in lone)
                {
                    if (c == perRow) { c = 0; x = left; y0 += rowH + GapY; rowH = 0; }
                    n.X = x; n.Y = y0; rowH = Math.Max(rowH, heightOf(n)); x += nodeW + GapX; c++;
                }
            }

            // keep clear of the nodes that weren't tidied: move the whole block down until nothing overlaps
            var others = all.Where(n => !seen.Contains(n)).ToList();
            for (int guard = 0; guard < 1000 && others.Count > 0; guard++)
            {
                float push = 0;
                foreach (var a in seen) foreach (var b in others)
                    if (a.X < b.X + nodeW + 20 && b.X < a.X + nodeW + 20 && a.Y < b.Y + heightOf(b) + GapY && b.Y < a.Y + heightOf(a) + GapY)
                        push = Math.Max(push, b.Y + heightOf(b) + GapY - a.Y);
                if (push <= 0) break;
                foreach (var a in seen) a.Y += push;
            }
            return old;
        }

        // One connected group. Every node gets a column; a wire that skips columns gets a "slot" of its own in each
        // column it passes, so there's room for it between the nodes. Then the order in the columns is improved step
        // by step, judged by the finished picture: short and level wires, few crossings, none running behind a node.
        class GroupLayout
        {
            class Wire
            {
                public int From, To; public float OutY, InY, Weight;
                public int[] Path;       // slots from sender to receiver
                public float[] In, Out;  // how much of its climb the curve has done at the left / right edge of each column passed
            }

            readonly List<Node> nodes; readonly float nodeW;
            readonly List<Wire> wires = new List<Wire>();
            int[] layer; int cols;                        // per slot (nodes first, then the wires' slots)
            float[] height; bool[] main;                  // main: on the main path, always in the straight row
            const float Bend = 80;                        // what a wire that isn't level costs, on top of its climb
            struct End { public int Slot; public float Shift, Weight; }
            End[][] before, after;                        // per slot: where a neighbour would like it (neighbour's Y + Shift)
            List<List<int>> branches;                     // what's left of the group without the main path, in connected pieces
            float[] y; int budget;

            public GroupLayout(List<Node> grp, List<Link> links, float nodeW, Func<Node, float> heightOf, Func<Link, float> outY, Func<Link, float> inY)
            {
                nodes = grp; this.nodeW = nodeW;
                int n = grp.Count;
                var index = new Dictionary<Node, int>();
                for (int i = 0; i < n; i++) index[grp[i]] = i;
                var outs = new List<int>[n];
                for (int i = 0; i < n; i++) outs[i] = new List<int>();
                foreach (var l in links) outs[index[l.From]].Add(index[l.To]);
                var rank = Ranks(outs);
                // wires that loop back (feedback) don't count for the layout
                foreach (var l in links)
                {
                    int a = index[l.From], b = index[l.To];
                    if (rank[a] >= rank[b]) continue;
                    var kind = l.From.KindOut(l.FromPort);
                    bool signal = kind == PortKind.Audio || kind == PortKind.Video || kind == PortKind.Text;
                    wires.Add(new Wire { From = a, To = b, OutY = outY(l), InY = inY(l), Weight = signal && l.Port < Node.BitPort ? 2 : 1 });
                }
                var order = Enumerable.Range(0, n).OrderBy(i => rank[i]).ToArray();
                Columns(order);
                Slots(MainPath(order), heightOf);
            }

            public void Apply(float left, float top)
            {
                var col = Search();
                Place(col);
                float up = Enumerable.Range(0, nodes.Count).Min(i => y[i]);
                for (int i = 0; i < nodes.Count; i++)
                {
                    nodes[i].X = left + layer[i] * (nodeW + GapX);
                    nodes[i].Y = top + (float)Math.Round(y[i] - up);
                }
            }

            // ---- preparation

            // a position for every node so that all wires except feedback go from a lower to a higher one
            static int[] Ranks(List<int>[] outs)
            {
                int n = outs.Length, next = n - 1;
                var ins = new int[n]; foreach (var o in outs) foreach (int m in o) ins[m]++;
                var rank = new int[n]; var visited = new bool[n];
                foreach (int root in Enumerable.Range(0, n).OrderBy(i => ins[i] > 0 ? 1 : 0).ThenBy(i => i))
                {
                    if (visited[root]) continue;
                    var stack = new Stack<int[]>(); stack.Push(new[] { root, 0 }); visited[root] = true;
                    while (stack.Count > 0)
                    {
                        var at = stack.Peek();
                        if (at[1] == outs[at[0]].Count) { rank[at[0]] = next--; stack.Pop(); continue; }
                        int m = outs[at[0]][at[1]++];
                        if (!visited[m]) { visited[m] = true; stack.Push(new[] { m, 0 }); }
                    }
                }
                return rank;
            }

            // column = longest path from a node with no inputs, then nodes with room to move go next to what they feed
            void Columns(int[] order)
            {
                int n = nodes.Count;
                layer = new int[n];
                var into = wires.ToLookup(w => w.To); var from = wires.ToLookup(w => w.From);
                foreach (int i in order) foreach (var w in into[i]) layer[i] = Math.Max(layer[i], layer[w.From] + 1);
                bool moved = true;
                for (int pass = 0; moved && pass < 2 * n + 10; pass++)
                {
                    moved = false;
                    foreach (int i in order.Reverse())
                    {
                        int feeds = from[i].Count(), fed = into[i].Count();
                        int to = feeds > 0 && feeds >= fed ? from[i].Min(w => layer[w.To]) - 1 : fed > 0 ? into[i].Max(w => layer[w.From]) + 1 : layer[i];
                        if (to != layer[i]) { layer[i] = to; moved = true; }
                    }
                }
                int first = layer.Min();
                for (int i = 0; i < n; i++) layer[i] -= first;
                cols = layer.Max() + 1;
            }

            // the longest chain of wires; sound, video and text wires count double, so it follows the signal
            List<Wire> MainPath(int[] order)
            {
                var into = wires.ToLookup(w => w.To);
                var len = new float[nodes.Count]; var via = new Wire[nodes.Count];
                int end = order[0];
                foreach (int i in order)
                {
                    foreach (var w in into[i])
                        if (len[w.From] + w.Weight > len[i]) { len[i] = len[w.From] + w.Weight; via[i] = w; }
                    if (len[i] > len[end]) end = i;
                }
                var path = new List<Wire>();
                for (var w = via[end]; w != null; w = via[w.From]) path.Add(w);
                return path;
            }

            void Slots(List<Wire> path, Func<Node, float> heightOf)
            {
                int n = nodes.Count;
                var layers = layer.ToList(); var onMain = new HashSet<int>();
                foreach (var w in path) { onMain.Add(w.From); onMain.Add(w.To); }
                foreach (var w in wires)
                {
                    var p = new List<int> { w.From };
                    for (int c = layer[w.From] + 1; c < layer[w.To]; c++)
                    {
                        if (path.Contains(w)) onMain.Add(layers.Count);
                        p.Add(layers.Count); layers.Add(c);
                    }
                    p.Add(w.To); w.Path = p.ToArray();
                    int span = p.Count - 1;
                    w.In = new float[span]; w.Out = new float[span];
                    float width = span * (nodeW + GapX) - nodeW;
                    for (int k = 1; k < span; k++)
                    {
                        float x = k * (nodeW + GapX) - nodeW;
                        w.In[k] = Climb(x / width); w.Out[k] = Climb((x + nodeW) / width);
                    }
                }
                layer = layers.ToArray();
                int all = layer.Length;
                height = new float[all]; main = new bool[all]; y = new float[all];
                for (int i = 0; i < all; i++) { height[i] = i < n ? heightOf(nodes[i]) : 0; main[i] = onMain.Contains(i); }

                var bef = new List<End>[all]; var aft = new List<End>[all];
                for (int i = 0; i < all; i++) { bef[i] = new List<End>(); aft[i] = new List<End>(); }
                foreach (var w in wires)
                    for (int k = 0; k + 1 < w.Path.Length; k++)
                    {
                        int a = w.Path[k], b = w.Path[k + 1];
                        float shift = (a < n ? w.OutY : 0) - (b < n ? w.InY : 0);
                        bef[b].Add(new End { Slot = a, Shift = shift, Weight = w.Weight });
                        aft[a].Add(new End { Slot = b, Shift = -shift, Weight = w.Weight });
                    }
                before = bef.Select(x => x.ToArray()).ToArray(); after = aft.Select(x => x.ToArray()).ToArray();

                branches = new List<List<int>>(); var seen = new bool[all];
                for (int s = 0; s < all; s++)
                {
                    if (seen[s] || main[s]) continue;
                    var piece = new List<int>(); var stack = new Stack<int>(); stack.Push(s); seen[s] = true;
                    while (stack.Count > 0)
                    {
                        int i = stack.Pop(); piece.Add(i);
                        foreach (var e in before[i].Concat(after[i])) if (!seen[e.Slot] && !main[e.Slot]) { seen[e.Slot] = true; stack.Push(e.Slot); }
                    }
                    branches.Add(piece);
                }
            }

            // the share of its height difference a wire (the editor's curve) has covered at the given share of its width
            static float Climb(float part)
            {
                double lo = 0, hi = 1;
                for (int i = 0; i < 30; i++)
                {
                    double u = (lo + hi) / 2, v = 1 - u;
                    if (1.5 * v * u + u * u * u < part) lo = u; else hi = u;   // both handles sit halfway across
                }
                return (float)(lo * lo * (3 - 2 * lo));
            }

            // ---- search

            List<int>[] Search()
            {
                // a set amount of work and not of time, so the result is the same on every PC
                budget = Math.Max(300, Math.Min(12000, 40000000 / (layer.Length * 60 + wires.Count * wires.Count)));
                List<int>[] best = null; double bestCost = double.MaxValue;
                int left = budget; uint dice = 1;
                for (int start = 0; start < 2; start++)
                {
                    budget = left / 3;
                    var col = new List<int>[cols];
                    for (int c = 0; c < cols; c++) col[c] = Enumerable.Range(0, layer.Length).Where(i => layer[i] == c && main[i]).ToList();
                    // start with the branches below the main path, or alternating
                    for (int b = 0; b < branches.Count; b++)
                        foreach (int s in branches[b]) { if (start == 1 && b % 2 == 1) col[layer[s]].Insert(0, s); else col[layer[s]].Add(s); }
                    double cost = Improve(ref col);
                    if (cost < bestCost - 0.01) { bestCost = cost; best = col; }
                }
                // with the work that's left: shake the best one up a little and see if it settles into something better
                var loose = Enumerable.Range(0, layer.Length).Where(s => !main[s]).ToList();
                budget = left / 3;
                while (budget > 0 && loose.Count > 0)
                {
                    var col = best.Select(c => c.ToList()).ToArray();
                    for (int k = 0; k < 3; k++)
                    {
                        int s = loose[Next(ref dice, loose.Count)]; var c = col[layer[s]];
                        c.Remove(s); c.Insert(Next(ref dice, c.Count + 1), s);
                    }
                    double cost = Improve(ref col);
                    if (cost < bestCost - 0.01) { bestCost = cost; best = col; }
                }
                return best;
            }

            // its own dice (always the same rolls), as Random may differ between .NET versions
            static int Next(ref uint dice, int below) { dice = unchecked(dice * 1664525 + 1013904223); return (int)((dice >> 8) % (uint)below); }

            double Try(List<int>[] col) { budget--; Place(col); return Cost(col); }

            double Improve(ref List<int>[] col)
            {
                double cost = Try(col);
                bool better = true;
                while (better && budget > 0)
                {
                    better = false;
                    // whole branches: right above or below the main path, or all the way out
                    foreach (var piece in branches)
                        for (int to = 0; to < 4 && budget > 0; to++)
                        {
                            var next = MoveBranch(col, new HashSet<int>(piece), to);
                            double c = Try(next);
                            if (c < cost - 0.01) { cost = c; col = next; better = true; }
                        }
                    // single nodes and wire slots within their column
                    for (int c = 0; c < cols; c++)
                        foreach (int s in col[c].ToList())
                        {
                            if (main[s]) continue;
                            int at = col[c].IndexOf(s), reach = col[c].Count <= 12 ? 12 : 3;
                            for (int to = Math.Max(0, at - reach); to <= Math.Min(col[c].Count - 1, at + reach) && budget > 0; to++)
                            {
                                if (to == col[c].IndexOf(s)) continue;
                                var was = col[c];
                                var moved = was.ToList(); moved.Remove(s); moved.Insert(to, s);
                                col[c] = moved;
                                double k = Try(col);
                                if (k < cost - 0.01) { cost = k; better = true; } else col[c] = was;
                            }
                        }
                }
                return cost;
            }

            List<int>[] MoveBranch(List<int>[] col, HashSet<int> piece, int to)
            {
                var res = new List<int>[cols];
                for (int c = 0; c < cols; c++)
                {
                    var part = col[c].Where(piece.Contains).ToList();
                    var rest = col[c].Where(s => !piece.Contains(s)).ToList();
                    int row = rest.FindIndex(s => main[s]);
                    int at = to == 0 ? 0 : to == 1 ? rest.Count : row < 0 ? (to == 2 ? 0 : rest.Count) : to == 2 ? row : row + 1;
                    rest.InsertRange(at, part);
                    res[c] = rest;
                }
                return res;
            }

            // how bad the picture is, in pixels of wire going up or down
            double Cost(List<int>[] col)
            {
                double cost = 0;
                foreach (var w in wires)
                {
                    float a = y[w.From] + w.OutY, b = y[w.To] + w.InY, d = Math.Abs(b - a);
                    cost += w.Weight * (d + (d > 1 ? Bend : 0));
                    for (int k = 1; k < w.In.Length; k++)   // the columns it passes
                    {
                        float p = a + (b - a) * w.In[k], q = a + (b - a) * w.Out[k], lo = Math.Min(p, q) - 8, hi = Math.Max(p, q) + 8;
                        foreach (int s in col[layer[w.From] + k])
                            if (height[s] > 0 && y[s] < hi && y[s] + height[s] > lo) cost += 1200;
                    }
                }
                for (int i = 0; i < wires.Count; i++)
                    for (int j = i + 1; j < wires.Count; j++)
                        if (Cross(wires[i], wires[j])) cost += 200;
                for (int i = 0; i < nodes.Count; i++) cost += Math.Abs(y[i]) * 0.05;   // no taller than needed
                return cost;
            }

            bool Cross(Wire v, Wire w)
            {
                int from = Math.Max(layer[v.From], layer[w.From]), to = Math.Min(layer[v.To], layer[w.To]);
                if (from >= to) return false;
                float d0 = At(v, from, true) - At(w, from, true), d1 = At(v, to, false) - At(w, to, false);
                return d0 > 1 && d1 < -1 || d0 < -1 && d1 > 1;
            }

            // height of a wire at the right or left edge of a column
            float At(Wire w, int column, bool right)
            {
                int k = column - layer[w.From];
                float a = y[w.From] + w.OutY, b = y[w.To] + w.InY;
                return k == 0 ? a : k == w.In.Length ? b : a + (b - a) * (right ? w.Out[k] : w.In[k]);
            }

            // ---- heights for a given order: the main path at 0, everything else as level with its neighbours as fits

            void Place(List<int>[] col)
            {
                Array.Clear(y, 0, y.Length);
                for (int pass = 0; pass < 7; pass++)
                    for (int k = 0; k < cols; k++)
                    {
                        int c = pass % 2 == 0 ? k : cols - 1 - k;
                        var list = col[c];
                        int row = list.FindIndex(s => main[s]);
                        if (row < 0) { Stack(list, 0, list.Count, 1, float.MinValue); continue; }
                        y[list[row]] = 0;
                        Stack(list, row + 1, list.Count, 1, Room(list[row], row + 1 < list.Count ? list[row + 1] : -1));
                        Stack(list, row - 1, -1, -1, row > 0 ? Room(list[row - 1], list[row]) : 0);
                    }
            }

            // the least distance between the tops of two slots, one right below the other
            float Room(int upper, int lower)
            {
                if (lower < 0) return 0;
                return height[upper] + (height[upper] > 0 && height[lower] > 0 ? GapY : 20);
            }

            // Slots list[i], list[i + step] ... stacked away from the main path (step 1: down, -1: up), the first at least
            // "min" away from it. Each goes where it wants to be; where they'd overlap, they move together as one block.
            void Stack(List<int> list, int i, int end, int step, float min)
            {
                var blocks = new List<Block>(); float offset = 0;
                for (int prev = -1; i != end; prev = list[i], i += step)
                {
                    int s = list[i];
                    if (prev >= 0) offset += step > 0 ? Room(prev, s) : Room(s, prev);
                    var b = new Block(); b.Slots.Add(s); b.Offsets.Add(offset);
                    foreach (var e in before[s]) b.Wants.Add(new KeyValuePair<float, float>(step * (y[e.Slot] + e.Shift) - offset, e.Weight));
                    foreach (var e in after[s]) b.Wants.Add(new KeyValuePair<float, float>(step * (y[e.Slot] + e.Shift) - offset, e.Weight));
                    b.At = Math.Max(min, Middle(b.Wants));
                    while (blocks.Count > 0 && blocks[blocks.Count - 1].At >= b.At)
                    {
                        var a = blocks[blocks.Count - 1]; blocks.RemoveAt(blocks.Count - 1);
                        a.Slots.AddRange(b.Slots); a.Offsets.AddRange(b.Offsets); a.Wants.AddRange(b.Wants);
                        a.At = Math.Max(min, Middle(a.Wants)); b = a;
                    }
                    blocks.Add(b);
                }
                foreach (var b in blocks)
                    for (int k = 0; k < b.Slots.Count; k++) y[b.Slots[k]] = step * (b.At + b.Offsets[k]);
            }

            class Block
            {
                public readonly List<int> Slots = new List<int>(); public readonly List<float> Offsets = new List<float>();
                public readonly List<KeyValuePair<float, float>> Wants = new List<KeyValuePair<float, float>>();
                public float At;
            }

            // The height with the least wire going up or down (as in Cost): level with one neighbour rather than halfway
            // between two. With many wires the weighted median, which is nearly the same and quick to find.
            static float Middle(List<KeyValuePair<float, float>> wants)
            {
                wants.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Value.CompareTo(b.Value));
                float total = 0, sum = 0, best = 0, bestCost = float.MaxValue;
                foreach (var w in wants) total += w.Value;
                foreach (var w in wants)
                {
                    sum += w.Value;
                    if (wants.Count > 8) { if (sum * 2 >= total) return w.Key; continue; }
                    float cost = 0;
                    foreach (var v in wants) { float d = Math.Abs(v.Key - w.Key); cost += v.Value * (d + (d > 1 ? Bend : 0)); }
                    if (cost < bestCost - 0.01f) { bestCost = cost; best = w.Key; }
                }
                return best;
            }
        }
    }
}
