using System;
using System.Reflection;
internal static class FrameworkProgram
{
    static void Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, a) =>
        {
            string name = new AssemblyName(a.Name).Name + ".dll";
            foreach (string dir in new[] { "KSP_x64_Data/Managed", "GameData/000_Harmony", "GameData/RemoteTech/Plugins" })
            {
                string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, name));
                if (System.IO.File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run()
    {
        SnapshotTests.Run();
        AntennaTests.Run();
        PatchTests.Run();
    }
}
