using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using RemoteTech;
using RemoteTech.SimpleTypes;

class Node
{
    public int Id;
    public double X,Y,Z;
    public List<NetworkLink<Node>> Edges = new();
}
class Program
{
    static long expanded, distances;
    static double Distance(Node a,Node b) { distances++; return Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2)+Math.Pow(a.Z-b.Z,2)); }
    static IEnumerable<NetworkLink<Node>> Neighbors(Node n) { expanded++; return n.Edges; }
    static List<NetworkRoute<Node>> Original(Node s,Node[] goals)
    {
        var routes = new List<NetworkRoute<Node>>();
        foreach(var g in goals) { var r=NetworkPathfinder.Solve(s,g,Neighbors,(a,l)=>Distance(a,l.Target),Distance); if(r.Exists)routes.Add(r); }
        routes.Sort((a,b)=>a.Length.CompareTo(b.Length)); return routes;
    }
    static List<NetworkRoute<Node>> Combined(Node start,Node[] goals)
    {
        return ArmorOverhaul.RemoteTechPerf.MultiGoalSearch.Solve(start,goals,Neighbors,(n,e)=>Distance(n,e.Target));
    }
    static (Node start,Node[] goals) Graph(int seed,string mode)
    {
        var random=new Random(seed);var nodes=Enumerable.Range(0,102).Select(i=>new Node{Id=i,X=random.NextDouble()*100,Y=random.NextDouble()*100,Z=random.NextDouble()*100}).ToArray();
        for(int i=0;i<nodes.Length;i++)for(int j=0;j<nodes.Length;j++)
        {
            if(i==j)continue;
            bool connect=mode=="unreachable" ? i<41&&j<41&&random.NextDouble()<.15 : random.NextDouble()<.06;
            if(mode=="direct"&&i==0&&j>=41)connect=true;
            if(connect)nodes[i].Edges.Add(new NetworkLink<Node>(nodes[j],null,LinkType.None));
        }
        return (nodes[0],nodes.Skip(41).ToArray());
    }
    static object Measure(Func<Node,Node[],List<NetworkRoute<Node>>> solve,(Node start,Node[] goals)[] graphs)
    {
        expanded=0;distances=0;long before=GC.GetAllocatedBytesForCurrentThread();var sw=Stopwatch.StartNew();int routes=0;
        for(int i=0;i<500;i++) {var g=graphs[i%graphs.Length];routes+=solve(g.start,g.goals).Count;}
        sw.Stop();return new{Milliseconds=sw.Elapsed.TotalMilliseconds,AllocatedBytes=GC.GetAllocatedBytesForCurrentThread()-before,Expanded=expanded,DistanceCalls=distances,Routes=routes};
    }
    static void EdgeCases()
    {
        var a=new Node{Id=0,X=0}; var b=new Node{Id=1,X=1};var c=new Node{Id=2,X=2};var d=new Node{Id=3,X=3};
        var ab=new NetworkLink<Node>(b,null,LinkType.Omni);var bc=new NetworkLink<Node>(c,null,LinkType.Dish);
        a.Edges.Add(ab);b.Edges.Add(bc);c.Edges.Add(new NetworkLink<Node>(b,null,LinkType.Omni));
        var r=Combined(a,new[]{a,c,c,d,b});
        if(r.Count!=3||r[0].Goal!=b||r[1].Goal!=c||r[2].Goal!=c||!ReferenceEquals(r[1].Links[1],bc))throw new Exception("Directed/duplicate/unreachable/link metadata regression");
        if(Combined(d,new[]{a}).Count!=0||Combined(a,Array.Empty<Node>()).Count!=0)throw new Exception("Empty graph regression");
        var zero=new Node{Id=4,X=0};a.Edges.Add(new NetworkLink<Node>(zero,null,LinkType.None));
        if(Combined(a,new[]{zero}).Count!=0)throw new Exception("Zero-length edge regression");
        var saved=a.Edges;a.Edges=new List<NetworkLink<Node>>();
        if(Combined(a,new[]{c}).Count!=0)throw new Exception("Topology invalidation regression");
        a.Edges=saved;if(Combined(a,new[]{c}).Count!=1)throw new Exception("Topology restore regression");
        Console.WriteLine("PASS: directed edges, duplicate goals, unreachable/empty/zero edges, link metadata, fresh-query topology.");
    }
    static void Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_,a)=>
        {
            string name=new AssemblyName(a.Name).Name+".dll";
            foreach(var dir in new[]{"KSP_x64_Data/Managed","GameData/000_Harmony","GameData/RemoteTech/Plugins"})
            {string p=System.IO.Path.GetFullPath(System.IO.Path.Combine(dir,name));if(System.IO.File.Exists(p))return Assembly.LoadFrom(p);}
            return null;
        };
        SnapshotTests.Run();
        AntennaTests.Run();
        EdgeCases();
        var output=new List<object>();
        foreach(string mode in new[]{"mixed","unreachable","direct"})
        {
            var graphs=Enumerable.Range(1,20).Select(s=>Graph(s,mode)).ToArray();
            foreach(var g in graphs)
            {
                var a=Original(g.start,g.goals).ToDictionary(r=>r.Goal);var b=Combined(g.start,g.goals).ToDictionary(r=>r.Goal);
                if(a.Count!=b.Count)throw new Exception("Reachability differs");
                foreach(var r in a)if(!b.TryGetValue(r.Key,out var path)||Math.Abs(r.Value.Length-path.Length)>1e-7)throw new Exception("Distance differs");
                foreach(var r in b.Values)
                {var n=g.start;double length=0;foreach(var link in r.Links){if(!n.Edges.Contains(link))throw new Exception("Invalid path link");length+=Distance(n,link.Target);n=link.Target;}if(Math.Abs(length-r.Length)>1e-7)throw new Exception("Path cost differs");}
            }
            output.Add(new{Mode=mode,GraphsVerified=graphs.Length,Queries=500,Original=Measure(Original,graphs),Combined=Measure(Combined,graphs)});
        }
        Console.WriteLine(JsonSerializer.Serialize(output,new JsonSerializerOptions{WriteIndented=true}));
    }
}
