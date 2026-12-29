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
        try { Run(); }
        catch (Exception error)
        {
            // Some Unity exception formatters require a running player.
            for (; error != null; error = error.InnerException)
                Console.Error.WriteLine(error.GetType().FullName + ": " + error.Message + "\n" + error.StackTrace);
            Environment.ExitCode = 1;
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run()
    {
        ConfigTests.Run();
        SnapshotTests.Run();
        AntennaTests.Run();
        MapRendererTests.Run();
        PatchTests.Run();
    }
}
