using System;
using System.Collections.Generic;
using System.Linq;
using ArmorOverhaul.RemoteTechPerf;
using RemoteTech;
using RemoteTech.SimpleTypes;
using UnityEngine;

internal sealed class FakeSatellite : ISatellite
{
    internal Guid Id = Guid.NewGuid();
    internal Vector3d Point;
    internal bool Power = true, Relay = true;
    internal int PositionReads, PowerReads, RelayReads, GuidReads, AntennaReads;
    internal bool ThrowOnHash = true;
    internal int Refreshes;
    internal List<IAntenna> AntennaList = new List<IAntenna>();
    public Guid Guid { get { GuidReads++; return Id; } }
    public Vector3d Position { get { PositionReads++; return Point; } }
    public bool Powered { get { PowerReads++; return Power; } }
    public bool CanRelaySignal { get { RelayReads++; return Relay; } }
    public bool Visible => true;
    public string Name { get; set; }
    public CelestialBody Body => null;
    public Color MarkColor => default;
    public bool IsCommandStation => false;
    public bool HasLocalControl => false;
    public bool isVessel => false;
    public Vessel parentVessel => null;
    public IEnumerable<IAntenna> Antennas { get { AntennaReads++; return AntennaList; } }
    public bool IsInRadioBlackout { get; set; }
    public bool PowerShutdownFlag { get; set; }
    public void OnConnectionRefresh(List<NetworkRoute<ISatellite>> routes) { Refreshes++; }
    public override int GetHashCode() => ThrowOnHash ? throw new Exception("Dynamic satellite hash used in query") : Id.GetHashCode();
}

internal static class SnapshotTests
{
    internal static void Run()
    {
        var a = new FakeSatellite { Point = new Vector3d(0,0,0) };
        var b = new FakeSatellite { Point = new Vector3d(1,0,0), Relay=false };
        var c = new FakeSatellite { Point = new Vector3d(2,0,0) };
        var graph = new Dictionary<Guid,List<NetworkLink<ISatellite>>>
        {
            [a.Id] = new List<NetworkLink<ISatellite>> {new NetworkLink<ISatellite>(b,null,LinkType.Omni)},
            [b.Id] = new List<NetworkLink<ISatellite>> {new NetworkLink<ISatellite>(c,null,LinkType.Omni)},
            [c.Id] = new List<NetworkLink<ISatellite>>()
        };
        var query=new PathQuery(graph,false);
        var routes=MultiGoalSearch.Solve<ISatellite>(a,new ISatellite[]{b,c},query.Neighbors,query.Distance);
        if(routes.Count!=2||routes[1].Length!=2||a.PositionReads!=1||b.PositionReads!=1||c.PositionReads!=1)throw new Exception("Position snapshot failure");
        if(a.PowerReads!=1||b.PowerReads!=1||c.PowerReads!=1||b.RelayReads!=0)throw new Exception("State snapshot failure");
        var restricted=new PathQuery(graph,true);
        if(MultiGoalSearch.Solve<ISatellite>(a,new ISatellite[]{c},restricted.Neighbors,restricted.Distance).Count!=0)throw new Exception("Relay restriction failure");
        b.Power=false;
        var loss=new PathQuery(graph,false);
        if(MultiGoalSearch.Solve<ISatellite>(a,new ISatellite[]{c},loss.Neighbors,loss.Distance).Count!=0)throw new Exception("Power loss not observed by fresh query");
        b.Power=true;b.Point=new Vector3d(1,4,0);
        var moved=new PathQuery(graph,false);
        routes=MultiGoalSearch.Solve<ISatellite>(a,new ISatellite[]{c},moved.Neighbors,moved.Distance);
        if(routes.Count!=1||routes[0].Length<8)throw new Exception("Position movement not observed by fresh query");
        if(new PathQuery(graph,false).Neighbors(c).Any())throw new Exception("Directed graph failure");
        Console.WriteLine("PASS: real ISatellite/Vector3d snapshots, one read per node, power/relay filtering, fresh-query movement, reference-identity keys.");
    }
}
