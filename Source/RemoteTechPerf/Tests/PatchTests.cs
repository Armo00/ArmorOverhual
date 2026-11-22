using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ArmorOverhaul.RemoteTechPerf;
using HarmonyLib;
using RemoteTech;
using RemoteTech.RangeModel;
using RemoteTech.SimpleTypes;

internal static class PatchTests
{
    internal static void Run()
    {
        // Run last, so baseline comparisons above always use the unpatched DLL.
        // This detours managed methods in THIS test executable only, never KSP.
        var harmony=new Harmony("DrArmor.RemoteTechPerf.OfflineSmoke");
        try
        {
            typeof(RemoteTechPerfAddon).GetField("nextReport",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,long.MaxValue);
            RemoteTechPerfAddon.Install(harmony);
            var a=new FakeSatellite{ThrowOnHash=false,Point=new Vector3d(0,0,0)};
            var b=new FakeSatellite{ThrowOnHash=false,Point=new Vector3d(10,0,0)};
            var c=new FakeSatellite{ThrowOnHash=false,Point=new Vector3d(20,0,0)};
            var graph=new Dictionary<Guid,List<NetworkLink<ISatellite>>>
            {
                [a.Id]=new List<NetworkLink<ISatellite>>{new NetworkLink<ISatellite>(b,null,LinkType.Omni)},
                [b.Id]=new List<NetworkLink<ISatellite>>{new NetworkLink<ISatellite>(c,null,LinkType.Dish)},
                [c.Id]=new List<NetworkLink<ISatellite>>()
            };
            var manager=(NetworkManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(NetworkManager));
            AccessTools.Field(typeof(NetworkManager),"<Graph>k__BackingField").SetValue(manager,graph);
            AccessTools.Field(typeof(NetworkManager),"<GroundStations>k__BackingField").SetValue(manager,
                new Dictionary<Guid,ISatellite>{{b.Id,b},{c.Id,c}});
            var cache=new Dictionary<ISatellite,List<NetworkRoute<ISatellite>>>();
            AccessTools.Field(typeof(NetworkManager),"mConnectionCache").SetValue(manager,cache);
            foreach(bool snapshots in new[]{false,true})
            {
                typeof(RemoteTechPerfAddon).GetField("querySnapshots",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,snapshots);
                manager.FindPath(a,Enumerable.Empty<ISatellite>());
                if(cache[a].Count!=2||cache[a][1].Length!=20)throw new Exception("Patched FindPath/cache injection failure");
            }
            if(a.Refreshes!=2)throw new Exception("Connection callback cadence changed");
            a.AntennaList.Add(new FakeAntenna{OmniValue=100,Target=b.Id});
            b.AntennaList.Add(new FakeAntenna{OmniValue=100,Target=a.Id});
            var link=AbstractRangeModel.GetLink(a,b,Math.Min);
            if(link==null||link.Port!=LinkType.Omni||link.Interfaces.Count!=1)throw new Exception("Patched GetLink/result injection failure");
            Console.WriteLine("PASS: real Harmony intercepted installed FindPath/GetLink; private cache and result injection, step1/step2 switches, one connection callback/query.");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}
