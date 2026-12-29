using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using ArmorOverhaul.RemoteTechPerf;
using HarmonyLib;
using RemoteTech;
using RemoteTech.SimpleTypes;
using UnityEngine;
using Edge = RemoteTech.SimpleTypes.BidirectionalEdge<RemoteTech.ISatellite>;

internal static class MapRendererTests
{
    private sealed class Processor : ISignalProcessor
    {
        public Processor(int id) { VesselId = new Guid(id, 0, 0, new byte[8]); }
        public Guid VesselId { get; }
        public string Name => "test";
        public string VesselName { get; set; }
        public bool VesselLoaded => true;
        public Vector3 Position => default;
        public CelestialBody Body => null;
        public bool Visible => true;
        public bool Powered => true;
        public bool IsCommandStation => false;
        public bool IsMaster => false;
        public bool CanRelaySignal => true;
        public RemoteTech.FlightComputer.FlightComputer FlightComputer => null;
        public Vessel Vessel => null;
    }

    private static VesselSatellite Satellite(int id)
    {
        return new VesselSatellite(new List<ISignalProcessor> { new Processor(id) });
    }

    // The live renderer initializes textures via Unity native calls. This host
    // keeps the same cache layout without requiring a graphics device.
    private sealed class Renderer
    {
        private readonly HashSet<Edge> mEdges = new HashSet<Edge>();
        internal HashSet<Edge> Edges => mEdges;
        internal int VisibilityCalls;
        internal bool SelectedPath;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void OnSatelliteUnregister(ISatellite satellite) => throw new NotImplementedException();

        // The camera and path lookup are Unity services. Model their early return
        // and make sure only usable edges can reach the real RT Visible getters.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool CheckVisibility(Edge edge)
        {
            VisibilityCalls++;
            return SelectedPath || (edge.A.Visible && edge.B.Visible && edge.Type == LinkType.Omni);
        }
    }

    // Run the installed RT callback, including its compiler-generated matching
    // predicate. Redirect just its mEdges read to the headless renderer.
    private static IEnumerable<CodeInstruction> UnregisterBody(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var original = AccessTools.DeclaredMethod(typeof(NetworkRenderer), "OnSatelliteUnregister", new[] { typeof(ISatellite) });
        var field = AccessTools.DeclaredField(typeof(NetworkRenderer), "mEdges");
        foreach (var local in original.GetMethodBody().LocalVariables)
            generator.DeclareLocal(local.LocalType);
        foreach (var instruction in PatchProcessor.GetOriginalInstructions(original, generator))
        {
            if (instruction.LoadsField(field))
                instruction.operand = AccessTools.DeclaredField(typeof(Renderer), "mEdges");
            yield return instruction;
        }
    }

    private static void ReproduceOriginal()
    {
        var vessel = Satellite(53);
        var edge = new Edge(vessel, Satellite(17), LinkType.Omni);
        var renderer = new Renderer();
        renderer.Edges.Add(edge);
        renderer.OnSatelliteUnregister(vessel);
        if (renderer.Edges.Count != 0) throw new Exception("Stable edge was not removed by RemoteTech");

        renderer.Edges.Add(edge);
        vessel.SignalProcessors[0] = new Processor(101);
        renderer.OnSatelliteUnregister(vessel);
        if (renderer.Edges.Count != 1) throw new Exception("Expected the stock renderer to retain a changed-hash edge");
        vessel.SignalProcessors.Clear();
        try { renderer.CheckVisibility(edge); }
        catch (ArgumentOutOfRangeException)
        {
            Console.WriteLine("PASS: original OnSatelliteUnregister retained a changed-hash edge and Visible reproduced the SPU exception.");
            return;
        }
        throw new Exception("Missing original SPU failure");
    }

    private static void CheckVisibility()
    {
        var renderer = new Renderer();
        var station = new FakeSatellite();
        var vessel = Satellite(12);
        var omni = new Edge(station, vessel, LinkType.Omni);
        var dish = new Edge(vessel, station, LinkType.Dish);
        if (!renderer.CheckVisibility(omni) || renderer.CheckVisibility(dish))
            throw new Exception("Valid edge filtering changed");

        var skipped = MapRendererGuard.SkippedEdges;
        vessel.SignalProcessors.Clear();
        if (renderer.CheckVisibility(omni) || renderer.CheckVisibility(dish))
            throw new Exception("Retired A or B passed the visibility guard");
        renderer.SelectedPath = true;
        vessel.SignalProcessors = null;
        if (renderer.CheckVisibility(omni) || renderer.CheckVisibility(null)
            || renderer.CheckVisibility(new Edge(null, station, LinkType.Omni)))
            throw new Exception("Invalid edge reached selected-path shortcut");
        if (renderer.VisibilityCalls != 2 || MapRendererGuard.SkippedEdges - skipped != 5)
            throw new Exception("Incorrect visibility call count");

        vessel.SignalProcessors = new List<ISignalProcessor> { new Processor(12) };
        if (!renderer.CheckVisibility(dish) || renderer.VisibilityCalls != 3)
            throw new Exception("Reactivated vessel remained hidden");
    }

    private static void CheckCleanup()
    {
        var renderer = new Renderer();
        var original = renderer.Edges;
        var retired = Satellite(53);
        var current = Satellite(101);
        var station = new FakeSatellite { ThrowOnHash = false };
        var survivor = new Edge(station, current, LinkType.Dish);
        original.Add(survivor);
        var rebuilds = MapRendererGuard.Rebuilds;
        original.Add(new Edge(station, retired, LinkType.Omni));
        renderer.OnSatelliteUnregister(retired);
        if (!ReferenceEquals(original, renderer.Edges) || original.Count != 1)
            throw new Exception("Ordinary cleanup rebuilt the cache");

        original.Add(new Edge(retired, station, LinkType.Omni));
        original.Add(new Edge(current, retired, LinkType.Dish));
        retired.SignalProcessors[0] = new Processor(101);
        renderer.OnSatelliteUnregister(retired);
        retired.SignalProcessors.Clear();
        renderer.OnSatelliteUnregister(Satellite(53));
        if (MapRendererGuard.Rebuilds != rebuilds + 1 || renderer.Edges.Count != 1
            || !renderer.Edges.Contains(survivor) || !renderer.Edges.Remove(survivor))
            throw new Exception("Residual edges or same-GUID replacement mishandled");

        var temporary = Satellite(8);
        var next = Satellite(54);
        var temporaryEdge = new Edge(temporary, station, LinkType.Omni);
        var nextEdge = new Edge(station, next, LinkType.Omni);
        renderer.Edges.Add(temporaryEdge);
        renderer.Edges.Add(nextEdge);
        temporary.SignalProcessors.Clear();
        next.SignalProcessors[0] = new Processor(55);
        renderer.OnSatelliteUnregister(next);
        next.SignalProcessors.Clear();
        temporary.SignalProcessors.Add(new Processor(8));
        if (!renderer.CheckVisibility(temporaryEdge) || renderer.CheckVisibility(nextEdge)
            || renderer.Edges.Count != 2 || MapRendererGuard.Rebuilds != rebuilds + 1)
            throw new Exception("Unsafe rehash or loss of temporarily unavailable satellite");
    }

    private static void CheckBatch()
    {
        var renderer = new Renderer();
        var station = new FakeSatellite { ThrowOnHash = false };
        var retired = Satellite(5000);
        renderer.Edges.Add(new Edge(retired, station, LinkType.Omni));
        for (int i = 1; i <= 4096; i++)
            renderer.Edges.Add(new Edge(station, Satellite(i), LinkType.Omni));

        // A single bad edge used to abort Where(...).ToList() for the whole map.
        retired.SignalProcessors.Clear();
        var visible = renderer.Edges.Where(renderer.CheckVisibility).ToList();
        if (visible.Count != 4096 || renderer.VisibilityCalls != 4096)
            throw new Exception("One invalid edge interrupted a batch of valid edges");
        retired.SignalProcessors.Add(new Processor(5001));
        renderer.OnSatelliteUnregister(retired);
        if (renderer.Edges.Count != visible.Count || !renderer.Edges.SetEquals(visible))
            throw new Exception("Bulk cache repair changed unrelated links");
    }

    internal static void Run()
    {
        var host = new Harmony("DrArmor.RemoteTechPerf.OfflineRendererHost");
        var guard = new Harmony(MapRendererGuard.PatchId);
        var performance = new Harmony("DrArmor.RemoteTechPerf.OfflineMapPerf");
        try
        {
            var visible = AccessTools.DeclaredMethod(typeof(NetworkRenderer), "CheckVisibility", new[] { typeof(Edge) });
            var field = AccessTools.DeclaredField(typeof(NetworkRenderer), "mEdges");
            if (visible == null || visible.ReturnType != typeof(bool) || field?.FieldType != typeof(HashSet<Edge>))
                throw new Exception("Installed renderer signature differs from test host");
            var unregister = AccessTools.DeclaredMethod(typeof(Renderer), "OnSatelliteUnregister");
            host.Patch(unregister, transpiler: new HarmonyMethod(typeof(MapRendererTests), nameof(UnregisterBody)));
            ReproduceOriginal();
            MapRendererGuard.Install(guard, typeof(Renderer));
            CheckVisibility();
            CheckCleanup();
            CheckBatch();
            RemoteTechPerfAddon.Install(performance);
            CheckVisibility();
            CheckCleanup();
            CheckBatch();
            guard.UnpatchAll(guard.Id);
            ReproduceOriginal();
            if (!Harmony.HasAnyPatches(performance.Id)) throw new Exception("Map rollback removed performance patches");
            Console.WriteLine("PASS: map guard alone and with routing/antenna patches, 4096 valid links plus one retired edge, same-GUID replacement, temporary SPU loss, rollback.");
        }
        finally
        {
            guard.UnpatchAll(guard.Id);
            performance.UnpatchAll(performance.Id);
            host.UnpatchAll(host.Id);
        }
    }
}
