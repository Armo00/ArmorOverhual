using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RemoteTech.SimpleTypes;

namespace ArmorOverhaul.RemoteTechPerf
{
    internal sealed class Identity<T> : IEqualityComparer<T> where T : class
    {
        internal static readonly Identity<T> Instance = new Identity<T>();
        public bool Equals(T a, T b) { return ReferenceEquals(a, b); }
        public int GetHashCode(T item) { return RuntimeHelpers.GetHashCode(item); }
    }

    // One synchronous query, with no retained graph/state across physics ticks.
    internal static class MultiGoalSearch
    {
        private sealed class State<T> where T : class
        {
            internal T Item;
            internal double Cost;
            internal bool Closed;
            internal State<T> Previous;
            internal NetworkLink<T> Incoming;
        }

        private struct Entry<T> where T : class
        {
            internal State<T> State;
            internal double Cost;
            internal long Order;
        }

        // net472-compatible heap. Stable ties avoid route churn within a snapshot.
        private sealed class Heap<T> where T : class
        {
            private readonly List<Entry<T>> items = new List<Entry<T>>();
            private long serial;
            internal int Count { get { return items.Count; } }
            private static bool Before(Entry<T> a, Entry<T> b)
            {
                return a.Cost < b.Cost || (a.Cost == b.Cost && a.Order < b.Order);
            }
            internal void Push(State<T> state)
            {
                var entry = new Entry<T> { State = state, Cost = state.Cost, Order = serial++ };
                int i = items.Count; items.Add(entry);
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (!Before(entry, items[parent])) break;
                    items[i] = items[parent]; i = parent;
                }
                items[i] = entry;
            }
            internal Entry<T> Pop()
            {
                Entry<T> first = items[0], last = items[items.Count - 1];
                items.RemoveAt(items.Count - 1);
                if (items.Count == 0) return first;
                int i = 0;
                while (2 * i + 1 < items.Count)
                {
                    int child = 2 * i + 1;
                    if (child + 1 < items.Count && Before(items[child + 1], items[child])) child++;
                    if (!Before(items[child], last)) break;
                    items[i] = items[child]; i = child;
                }
                items[i] = last;
                return first;
            }
        }

        internal static List<NetworkRoute<T>> Solve<T>(T start, IList<T> targets,
            Func<T, IEnumerable<NetworkLink<T>>> neighbors, Func<T, NetworkLink<T>, double> distance) where T : class
        {
            var states = new Dictionary<T, State<T>>(Identity<T>.Instance);
            var remaining = new HashSet<T>(Identity<T>.Instance);
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] != null && !ReferenceEquals(start, targets[i])) remaining.Add(targets[i]);
            var result = new List<NetworkRoute<T>>(targets.Count);
            if (remaining.Count == 0) return result;
            var root = new State<T> { Item = start, Cost = 0 };
            states.Add(start, root);
            var heap = new Heap<T>(); heap.Push(root);
            while (heap.Count > 0)
            {
                Entry<T> entry = heap.Pop(); State<T> current = entry.State;
                if (current.Closed || entry.Cost != current.Cost) continue;
                current.Closed = true;
                if (remaining.Remove(current.Item) && remaining.Count == 0) break;
                foreach (NetworkLink<T> edge in neighbors(current.Item))
                {
                    double step = distance(current.Item, edge), cost = current.Cost + step;
                    // Preserve RT's suppression of zero-length / rounded-away edges.
                    if (cost == current.Cost || double.IsInfinity(cost) || double.IsNaN(cost)) continue;
                    if (step < 0) throw new InvalidOperationException("Negative RemoteTech edge length");
                    State<T> next;
                    if (states.TryGetValue(edge.Target, out next))
                    {
                        if (next.Closed || cost >= next.Cost) continue;
                    }
                    else
                    {
                        next = new State<T> { Item = edge.Target }; states.Add(edge.Target, next);
                    }
                    next.Cost = cost; next.Previous = current;
                    // Retain the edge from this actual predecessor, including its
                    // source-specific antenna Interfaces and Port metadata.
                    next.Incoming = edge; heap.Push(next);
                }
            }
            // Preserve goal input order/multiplicity before RT's length sort.
            for (int i = 0; i < targets.Count; i++)
            {
                State<T> end;
                if (targets[i] == null || !states.TryGetValue(targets[i], out end) || !end.Closed || end.Previous == null) continue;
                var links = new List<NetworkLink<T>>();
                for (State<T> n = end; n.Previous != null; n = n.Previous) links.Add(n.Incoming);
                links.Reverse(); result.Add(new NetworkRoute<T>(start, links, end.Cost));
            }
            result.Sort((a, b) => a.Length.CompareTo(b.Length));
            return result;
        }
    }
}
