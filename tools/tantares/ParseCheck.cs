using System;
using System.IO;
using System.Linq;
internal static class ParseCheck
{
    static int Main(string[] args)
    {
        int count=0;
        foreach(string folder in args)
        foreach(string file in Directory.GetFiles(folder,"*",SearchOption.AllDirectories)
            .Where(f=>f.EndsWith(".cfg")||f.EndsWith(".craft")))
        {
            ConfigNode node=ConfigNode.Load(file);
            if(node==null || node.nodes.Count==0) throw new Exception("KSP parser rejected: "+file);
            foreach(ConfigNode part in node.GetNodes("PART"))
            {
                if(file.EndsWith(".craft") && !part.HasValue("part")) throw new Exception("Craft id missing: "+file);
                if(file.EndsWith(".cfg") && !part.HasValue("name")) throw new Exception("Part name missing: "+file);
            }
            count++;
        }
        Console.WriteLine("PASS: installed KSP ConfigNode parser accepted "+count+" cfg/craft files; KSP executable was not launched.");
        return 0;
    }
}
