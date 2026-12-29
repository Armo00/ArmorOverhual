using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using ArmorOverhaul.RemoteTechPerf;
using HarmonyLib;

internal static class ConfigTests
{
    // Build the in-memory directory tree without asking Unity to start a player.
    private static T Blank<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static UrlDir Directory(string name)
    {
        var dir = Blank<UrlDir>();
        AccessTools.Field(typeof(UrlDir), "_name").SetValue(dir, name);
        AccessTools.Field(typeof(UrlDir), "_children").SetValue(dir, new List<UrlDir>());
        AccessTools.Field(typeof(UrlDir), "_files").SetValue(dir, new List<UrlDir.UrlFile>());
        return dir;
    }

    internal static void Run()
    {
        const string type = "ARMOR_REMOTETECH_PERF";
        var database = Blank<GameDatabase>();
        var root = Directory("");
        AccessTools.Field(typeof(GameDatabase), "_root").SetValue(database, root);
        var parent = root;
        foreach (string folder in new[] { "zzzArmorOverhual", "Mods", "RemoteTech" })
        {
            var child = Directory(folder);
            AccessTools.Field(typeof(UrlDir), "_parent").SetValue(child, parent);
            parent.children.Add(child);
            parent = child;
        }
        var file = Blank<UrlDir.UrlFile>();
        AccessTools.Field(typeof(UrlDir.UrlFile), "_parent").SetValue(file, parent);
        AccessTools.Field(typeof(UrlDir.UrlFile), "_name").SetValue(file, "RemoteTechPerf");
        AccessTools.Field(typeof(UrlDir.UrlFile), "_fileType").SetValue(file, UrlDir.FileType.Config);
        AccessTools.Field(typeof(UrlDir.UrlFile), "_configs").SetValue(file, new List<UrlDir.UrlConfig>());
        parent.files.Add(file);
        if (RemoteTechPerfAddon.ReadOptions(database)) throw new Exception("Missing config enabled map guard");
        var node = new ConfigNode(type);
        node.AddValue("mapRendererGuard", "true");
        string[] switches = { "sharedRoutes", "querySnapshots", "singlePassAntennas" };
        foreach (string key in switches) node.AddValue(key, "false");
        file.configs.Add(new UrlDir.UrlConfig(file, node));
        if (database.GetConfigNode(type) != null || !RemoteTechPerfAddon.ReadOptions(database))
            throw new Exception("Nested config was not resolved by node type");
        foreach (string key in switches)
            if ((bool)AccessTools.Field(typeof(RemoteTechPerfAddon), key).GetValue(null))
                throw new Exception("Ignored config switch " + key);
        foreach (string value in new[] { "false", "invalid" })
        {
            node.SetValue("mapRendererGuard", value);
            if (RemoteTechPerfAddon.ReadOptions(database)) throw new Exception("Unexpected guard for " + value);
        }
        file.configs.Clear();
        RemoteTechPerfAddon.ReadOptions(database);
        foreach (string key in switches)
            if (!(bool)AccessTools.Field(typeof(RemoteTechPerfAddon), key).GetValue(null))
                throw new Exception("Missing config changed default for " + key);
        Console.WriteLine("PASS: KSP GameDatabase nested config lookup, all switches, guard enabled, disabled, invalid and missing.");
    }
}
