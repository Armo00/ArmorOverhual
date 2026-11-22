using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fix = ArmorOverhaul.RadiatorCacheFix.RadiatorCacheFix;
using Integrator = KSPCommunityFixes.Performance.KSPCFRadiatorHeatIntegrator;

// Lifecycle harness: executes the actual patch source with lightweight Unity/KSP
// stand-ins. It does not claim to simulate native heat physics or Harmony ordering.
internal static class Program
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static Vessel Vessel() { return (Vessel)new UnityEngine.GameObject().AddComponent(typeof(Vessel)); }
    static Integrator Heat(Vessel v) { return (Integrator)(v.gameObject.GetComponent(typeof(Integrator)) ?? v.gameObject.AddComponent(typeof(Integrator))); }
    static ModuleActiveRadiator Radiator(Vessel v, Integrator h)
    {
        var r = new ModuleActiveRadiator { part = new Part { vessel = v } };
        KSPCommunityFixes.Performance.ActiveRadiatorPerf.Initialize(r, h);
        r.Alias(h); return r;
    }
    static void Main()
    {
        new Fix().Awake();
        Check(HarmonyLib.Harmony.Patched.Count == 4, "all four real entry points patched");
        var a = Vessel(); var b = Vessel(); var ah = Heat(a); var bh = Heat(b);
        var moved = Radiator(a, ah); var stays = Radiator(a, ah);
        Check(Fix.RadiatorReady(moved), "normal radiator update allowed");
        ah.radiatorParts.Add(moved.part); ah.nonRadiatorParts.Add(stays.part);
        ah.active.Add(new Integrator.QueuedRadiator(moved));
        ah.active.Add(new Integrator.QueuedRadiator(stays));
        moved.part.vessel = b; moved.SetClean();
        Check(Fix.RadiatorReady(moved), "separation update allowed after migration");
        Check(ReferenceEquals(moved.CachedIntegrator, bh), "pointer migrated to destination integrator");
        Check(moved.AliasedTo(bh) && moved.IsDirty, "both list aliases migrated, module marked dirty");
        Check(ah.active.Count == 1 && ReferenceEquals(ah.active[0].Module, stays), "old queue preserves resident radiator only");
        Check(ah.radiatorParts.Count == 0 && ah.nonRadiatorParts.Count == 0, "old vessel part caches invalidated");
        Check(bh.IsDirty && bh.CachedCount == null, "destination caches invalidated");
        bh.radiatorParts.Add(moved.part); moved.SetClean();
        Check(Fix.RadiatorReady(moved) && bh.radiatorParts.Count == 1 && !moved.IsDirty, "steady state retains caches");
        bh.active.Add(new Integrator.QueuedRadiator(moved));
        Check(Fix.IntegratorReady(bh) && bh.active.Count == 1, "normal heat queue reaches original calculation");

        // Dock a part into a third vessel while its old native Vessel is destroyed.
        var c = Vessel(); b.Destroyed = true; moved.part.vessel = c;
        Check(Fix.RadiatorReady(moved), "docking with destroyed previous vessel recovers");
        var ch = Heat(c);
        Check(ReferenceEquals(moved.CachedIntegrator, ch) && moved.AliasedTo(ch), "new destination integrator created and bound");
        Check(!Fix.IntegratorReady(bh) && bh.Destroyed && bh.active.Count == 0, "invalid owner stops callback and retires integrator");
        Check(!TimingManager.Callbacks.Contains(bh.Callback), "old integration callback unregistered immediately");

        // Before that part's FixedUpdate, an already queued item must not heat the old ship.
        ch.active.Add(new Integrator.QueuedRadiator(moved)); moved.part.vessel = a;
        Check(Fix.IntegratorReady(ch) && ch.active.Count == 0, "pre-migration queued item filtered at integration boundary");
        moved.part.vessel = c;

        // Surviving GameObject with a replacement Vessel must not reuse its old integrator.
        var d = (Vessel)c.gameObject.AddComponent(typeof(Vessel)); c.Destroyed = true;
        moved.part.vessel = d;
        Check(Fix.RadiatorReady(moved), "replacement vessel component supported");
        Check(ch.Destroyed && !ReferenceEquals(moved.CachedIntegrator, ch), "same-object stale integrator replaced");
        Check(ReferenceEquals(moved.CachedIntegrator.Owner, d), "replacement integrator owns current vessel");

        var early = new ModuleActiveRadiator { part = new Part { vessel = a } };
        Check(!Fix.RadiatorReady(early), "uninitialized extra data deferred");
        KSPCommunityFixes.Performance.ActiveRadiatorPerf.Initialize(early, ah);
        Check(Fix.RadiatorReady(early), "initialization retry succeeds");
        var derived = new DerivedRadiator { part = new Part { vessel = a } };
        KSPCommunityFixes.Performance.ActiveRadiatorPerf.Initialize(derived, ah);
        derived.part.vessel = d;
        Check(Fix.RadiatorReady(derived) && ReferenceEquals(derived.CachedIntegrator.Owner, d), "SystemHeat-like derived radiator migrated");
        derived.Destroyed = true;
        var dh = Heat(d); dh.active.Add(new Integrator.QueuedRadiator(derived));
        Check(Fix.IntegratorReady(dh) && dh.active.Count == 0, "destroyed radiator removed from queue");
        var e = Vessel(); var eh = Heat(e); eh.Destroyed = true;
        Check(!Fix.IntegratorReady(eh) && !TimingManager.Callbacks.Contains(eh.Callback), "already destroyed native component callback unregistered");
        Console.WriteLine("PASS: " + checks + " lifecycle checks; native in-game verification still required.");
    }
    private sealed class DerivedRadiator : ModuleActiveRadiator { }
}

public class KSPAssembly : Attribute { public KSPAssembly(string n, int a, int b) { } }
public class KSPAssemblyDependency : Attribute { public KSPAssemblyDependency(string n, int a, int b) { } }
public class KSPAddon : Attribute { public enum Startup { MainMenu } public KSPAddon(Startup s, bool once) { } }
public static class HighLogic { public static bool LoadedSceneIsFlight = true; }
public static class TimingManager
{
    public delegate void UpdateAction();
    public enum TimingStage { Test = 6 }
    public static readonly List<UpdateAction> Callbacks = new List<UpdateAction>();
    public static void FixedUpdateRemove(TimingStage stage, UpdateAction action) { Callbacks.Remove(action); }
}
public class Vessel : UnityEngine.Component { public Guid id = Guid.NewGuid(); }
public class Part : UnityEngine.Object { public Vessel vessel; public uint flightID; }
public class ModuleActiveRadiator : UnityEngine.Component
{
    public Part part;
    public Vessel vessel => part.vessel;
    protected List<object> adjusterCache;
    protected bool partCachesDirty;
    protected List<Part> activeRadiatorParts, nonRadiatorParts;
    public Integrator CachedIntegrator => KSPCommunityFixes.Performance.ActiveRadiatorPerf.Cached(this);
    public bool IsDirty => partCachesDirty;
    public void SetClean() { partCachesDirty = false; }
    public void Alias(Integrator h) { activeRadiatorParts = h.radiatorParts; nonRadiatorParts = h.nonRadiatorParts; }
    public bool AliasedTo(Integrator h) => ReferenceEquals(activeRadiatorParts,h.radiatorParts) && ReferenceEquals(nonRadiatorParts,h.nonRadiatorParts);
    public void SetExtra(List<object> data) { adjusterCache = data; }
    public List<object> Extra => adjusterCache;
    public void FixedUpdate() { }
    protected void CheckPartCaches() { }
    public void InternalCooling() { }
}
namespace UnityEngine
{
    public class Object
    {
        public bool Destroyed;
        public static void Destroy(Object o) { o.Destroyed = true; }
        public static bool operator ==(Object a, Object b) => ReferenceEquals(a,b) ||
            (ReferenceEquals(a,null) && !ReferenceEquals(b,null) && b.Destroyed) ||
            (ReferenceEquals(b,null) && !ReferenceEquals(a,null) && a.Destroyed);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this,o);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }
    public class Component : Object { public GameObject gameObject; }
    public class MonoBehaviour : Component { }
    public class GameObject
    {
        readonly List<Component> components = new List<Component>();
        public Component GetComponent(Type t) => components.Find(c => c != null && t.IsInstanceOfType(c));
        public Component AddComponent(Type t)
        {
            var c = (Component)Activator.CreateInstance(t); c.gameObject = this; components.Add(c);
            if (c is Integrator h) h.SetOwner((Vessel)GetComponent(typeof(Vessel)));
            return c;
        }
    }
    public static class Debug { public static void Log(object s) { } public static void LogError(object s) { throw new Exception(s.ToString()); } }
}
namespace HarmonyLib
{
    public static class AccessTools
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        public static Type TypeByName(string n) => typeof(Program).Assembly.GetType(n);
        public static FieldInfo Field(Type t,string n) { for (; t != null; t=t.BaseType) { var f=t.GetField(n,Flags); if(f!=null)return f; } return null; }
        public static MethodInfo Method(Type t,string n) => t.GetMethod(n,Flags);
    }
    public class HarmonyMethod { public HarmonyMethod(Type t,string n) { } }
    public class Harmony
    {
        public static readonly List<MethodInfo> Patched = new List<MethodInfo>();
        public Harmony(string id) { }
        public void Patch(MethodInfo m,HarmonyMethod prefix) { Patched.Add(m); }
        public void UnpatchAll(string id) { Patched.Clear(); }
    }
}
namespace KSPCommunityFixes
{
    public static class KSPCommunityFixes { public static HashSet<string> enabledPatches = new HashSet<string>{"ActiveRadiatorPerf"}; }
}
namespace KSPCommunityFixes.Performance
{
    public static class ActiveRadiatorPerf
    {
        private class ExtraModuleData : List<object> { public Integrator integrator; }
        public static void Initialize(ModuleActiveRadiator r, Integrator h) { r.SetExtra(new ExtraModuleData{integrator=h}); }
        public static Integrator Cached(ModuleActiveRadiator r) => ((ExtraModuleData)r.Extra).integrator;
    }
    public class KSPCFRadiatorHeatIntegrator : UnityEngine.Component
    {
        private Vessel vessel;
        private bool isCacheDirty;
        private int? activeRadiatorCount = 4;
        public List<QueuedRadiator> active = new List<QueuedRadiator>();
        public List<ModuleActiveRadiator> radiators = new List<ModuleActiveRadiator>();
        public List<object> deployables = new List<object>();
        public List<Part> radiatorParts = new List<Part>(), nonRadiatorParts = new List<Part>();
        private List<object> hotParts = new List<object>(), coldParts = new List<object>();
        public readonly struct QueuedRadiator { public readonly ModuleActiveRadiator Module; public QueuedRadiator(ModuleActiveRadiator m) { Module=m; } }
        public void SetOwner(Vessel v) { vessel=v; TimingManager.Callbacks.Add(Callback); }
        public TimingManager.UpdateAction Callback => DoFixedUpdate;
        public Vessel Owner => vessel;
        public bool IsDirty => isCacheDirty;
        public int? CachedCount => activeRadiatorCount;
        private void DoFixedUpdate() { }
        private void OnDestroy() { TimingManager.FixedUpdateRemove((TimingManager.TimingStage)6, Callback); }
    }
}
