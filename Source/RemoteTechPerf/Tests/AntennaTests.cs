using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ArmorOverhaul.RemoteTechPerf;
using RemoteTech;
using RemoteTech.RangeModel;
using RemoteTech.SimpleTypes;

internal sealed class FakeAntenna : IAntenna
{
    internal float OmniValue, DishValue;
    public string Name => "Test";
    public Guid Guid { get; } = Guid.NewGuid();
    public bool Activated { get; set; } = true;
    public bool Powered => true;
    public bool Connected => true;
    public bool CanTarget => true;
    public Guid Target { get; set; }
    public float Dish => DishValue;
    public float Omni => OmniValue;
    public double CosAngle => .9;
    public float Consumption => 0;
    public void OnConnectionRefresh() { }
    public int CompareTo(IAntenna other) => 0;
}

internal static class AntennaTests
{
    private static void Set(object value, string name, object contents)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var type=value.GetType();var field=type.GetField(name,flags)??type.GetField("<"+name+">k__BackingField",flags);
        if(field!=null){field.SetValue(value,contents);return;}
        type.GetProperty(name,flags).SetValue(value,contents);
    }

    private static Settings BootstrapSettings()
    {
        // Only this offline test process receives a synthetic loader/settings entry.
        // No KSP process, GameData settings or running game objects are accessed.
        var loaded=(AssemblyLoader.LoadedAssembly)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(AssemblyLoader.LoadedAssembly));
        Set(loaded,"assembly",typeof(NetworkPathfinder).Assembly);Set(loaded,"url","RemoteTech/Plugins");
        if(AssemblyLoader.loadedAssemblies==null)
        {
            var field=typeof(AssemblyLoader).GetField("loadedAssemblies");
            field.SetValue(null,Activator.CreateInstance(field.FieldType));
        }
        AssemblyLoader.loadedAssemblies.Add(loaded);
        var settings=(Settings)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Settings));
        settings.SettingsLoaded=true;settings.OmniRangeClampFactor=100;settings.DishRangeClampFactor=1000;
        settings.ActiveVesselGuid=Guid.NewGuid().ToString();
        typeof(RTSettings).GetField("_instance",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,settings);
        return settings;
    }

    internal static void Run()
    {
        var settings=BootstrapSettings();var random=new Random(442);
        Func<IAntenna,ISatellite,ISatellite,bool> sees=(ant,target,source)=>ant.Target==target.Guid;
        int cases=0;
        foreach(bool additive in new[]{false,true})
        foreach(double multiplier in new[]{0,.2,1})
        {
            settings.MultipleAntennaMultiplier=multiplier;
            Func<double,double,double> formula=additive ? (a,b)=>Math.Min(a,b)+Math.Sqrt(a*b) : (a,b)=>Math.Min(a,b);
            for(int k=0;k<1000;k++)
            {
                var a=new FakeSatellite{Point=new Vector3d(0,0,0)};
                var b=new FakeSatellite{Point=new Vector3d(random.Next(0,2000),0,0)};
                foreach(var pair in new[]{(sat:a,target:b),(sat:b,target:a)})
                {
                    int count=random.Next(0,9);
                    for(int i=0;i<count;i++)pair.sat.AntennaList.Add(new FakeAntenna
                    {
                        OmniValue=random.Next(0,4)==0?0:(float)(random.NextDouble()*1000),
                        DishValue=random.Next(0,3)==0?0:(float)(random.NextDouble()*1000),Target=pair.target.Id
                    });
                }
                double distance=Vector3d.Distance(a.Point,b.Point);
                NetworkLink<ISatellite> expected=AbstractRangeModel.GetLink(a,b,formula);
                a.AntennaReads=0;b.AntennaReads=0;
                NetworkLink<ISatellite> actual=AntennaPair.Build(a,b,formula,100,1000,multiplier,sees,distance);
                if(a.AntennaReads!=1||b.AntennaReads!=1)throw new Exception("Antenna provider queried more than once");
                Equal(expected,actual);cases++;
            }
        }
        // Stable equal-score selection and dual omni/dish membership/duplicates.
        var left=new FakeSatellite();var right=new FakeSatellite();
        var dual=new FakeAntenna{OmniValue=100,DishValue=100,Target=right.Id};
        left.AntennaList.Add(dual);left.AntennaList.Add(new FakeAntenna{OmniValue=100,Target=right.Id});
        right.AntennaList.Add(new FakeAntenna{OmniValue=100,Target=left.Id});
        settings.MultipleAntennaMultiplier=0;
        Equal(AbstractRangeModel.GetLink(left,right,Math.Min),AntennaPair.Build(left,right,Math.Min,100,1000,0,sees,0));
        int tests=0;
        var invisible=AntennaPair.Build(left,right,Math.Min,100,1000,0,(ant,target,source)=>{tests++;return false;},0);
        if(invisible==null||invisible.Port!=LinkType.Omni||tests!=1)throw new Exception("FOV filtering/one predicate evaluation failure");
        Console.WriteLine("PASS: "+cases+" antenna comparisons against installed AbstractRangeModel.GetLink; Standard/Additive, bonuses, null links, exact Port/Interfaces; stable ties, dual membership and FOV filter.");
    }

    private static void Equal(NetworkLink<ISatellite> a,NetworkLink<ISatellite> b)
    {
        if((a==null)!=(b==null))throw new Exception("Link existence differs");
        if(a==null)return;
        if(!ReferenceEquals(a.Target,b.Target)||a.Port!=b.Port||a.Interfaces.Count!=b.Interfaces.Count)throw new Exception("Link metadata differs");
        for(int i=0;i<a.Interfaces.Count;i++)if(!ReferenceEquals(a.Interfaces[i],b.Interfaces[i]))throw new Exception("Interface sequence differs");
    }
}
