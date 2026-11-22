using System;
using System.Collections.Generic;
using RemoteTech;
using RemoteTech.SimpleTypes;

namespace ArmorOverhaul.RemoteTechPerf
{
    // All snapshots expire with this single synchronous source-route calculation.
    // Reference keys avoid VesselSatellite.GetHashCode repeatedly reading its SPU.
    internal sealed class PathQuery
    {
        private sealed class Snapshot
        {
            internal bool Valid, Powered, Relay, HasPosition;
            internal Guid Guid;
            internal Vector3d Position;
        }
        private readonly IDictionary<Guid, List<NetworkLink<ISatellite>>> graph;
        private readonly bool restrictRelays;
        private readonly Dictionary<ISatellite, Snapshot> nodes =
            new Dictionary<ISatellite, Snapshot>(Identity<ISatellite>.Instance);
        internal int PositionReads { get; private set; }

        internal PathQuery(IDictionary<Guid, List<NetworkLink<ISatellite>>> graph, bool restrictRelays)
        {
            this.graph = graph; this.restrictRelays = restrictRelays;
        }

        private Snapshot Get(ISatellite satellite)
        {
            Snapshot snapshot;
            if (nodes.TryGetValue(satellite, out snapshot)) return snapshot;
            snapshot = new Snapshot(); nodes.Add(satellite, snapshot);
            var vessel = satellite as VesselSatellite;
            // Do not dereference an SPU list being retired during docking. Other
            // RemoteTech subsystems have their own lifecycle rules; we don't mutate it.
            if (vessel != null && (vessel.SignalProcessors == null || vessel.SignalProcessors.Count == 0)) return snapshot;
            snapshot.Valid = true;
            snapshot.Guid = satellite.Guid;
            snapshot.Powered = satellite.Powered;
            snapshot.Relay = !restrictRelays || (snapshot.Powered && satellite.CanRelaySignal);
            return snapshot;
        }

        internal bool IsValid(ISatellite satellite) { return satellite != null && Get(satellite).Valid; }

        private Vector3d Position(ISatellite satellite)
        {
            Snapshot snapshot = Get(satellite);
            if (!snapshot.HasPosition)
            {
                snapshot.Position = satellite.Position; snapshot.HasPosition = true; PositionReads++;
            }
            return snapshot.Position;
        }

        internal double Distance(ISatellite from, NetworkLink<ISatellite> edge)
        {
            return Vector3d.Distance(Position(from), Position(edge.Target));
        }

        internal IEnumerable<NetworkLink<ISatellite>> Neighbors(ISatellite satellite)
        {
            Snapshot source = Get(satellite);
            List<NetworkLink<ISatellite>> edges;
            if (!source.Valid || !source.Powered || !graph.TryGetValue(source.Guid, out edges)) yield break;
            for (int i = 0; i < edges.Count; i++)
            {
                NetworkLink<ISatellite> edge = edges[i]; Snapshot target = Get(edge.Target);
                if (target.Valid && target.Powered && target.Relay) yield return edge;
            }
        }
    }
}
