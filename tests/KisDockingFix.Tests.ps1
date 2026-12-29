# Run with Windows PowerShell in a separate process. No game or save is opened.
param([string]$Plugin = (Join-Path $PSScriptRoot '../../../BuildArtifacts/KisDockingFix/bin/KisDockingFix.dll'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$managed = Join-Path $root KSP_x64_Data/Managed
$refs = foreach ($name in 'UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','UnityEngine.AnimationModule','UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','Assembly-CSharp') {
    [Reflection.Assembly]::LoadFrom((Join-Path $managed "$name.dll")).Location
}
foreach ($path in '000_Harmony/0Harmony.dll','KIS/Plugins/KSPDev_Utils.2.6.dll','KIS/Plugins/KIS.dll') {
    $kis = [Reflection.Assembly]::LoadFrom((Join-Path $root "GameData/$path"))
}
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Plugin).Path)
$patch = $asm.GetType('ArmorOverhaul.KisDockingFix.KisDockingFix',$true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$target = $kis.GetType('KIS.KIS_Shared',$true).GetMethod('SeparateDockingNodes',$flags)
if ($asm.GetReferencedAssemblies().Name -contains 'KIS') { throw 'Hard dependency on KIS' }

# Real KSP modules, event lists and delegates. Stand in for Unity object identity
# and record calls in place of stock flight physics.
Add-Type -ReferencedAssemblies ($refs + @([HarmonyLib.Harmony].Assembly.Location,$kis.Location)) -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using HarmonyLib;

public static class KisFixture
{
    public static Action Install;
    public static MethodInfo Target;
    public static int RegularCalls;
    public static void IgnoreUnityMessage(Part p, KIS.KIS_Shared.MessageAction a, AttachNode src, Part target, AttachNode dst) {}
    public static void IgnoreLog(string msg, object[] args) {}
    public static void CountRegular(Part p, float force) { RegularCalls++; }
    public static IEnumerable<CodeInstruction> StubPhysics(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            var method = op.operand as MethodInfo;
            if (method != null)
            {
                if (method.Name == "SendKISMessage") op.operand = typeof(KisFixture).GetMethod("IgnoreUnityMessage");
                if (method.Name == "Fine") op.operand = typeof(KisFixture).GetMethod("IgnoreLog");
                if (method.DeclaringType == typeof(Part) && method.Name == "decouple")
                {
                    op.opcode = OpCodes.Call;
                    op.operand = typeof(KisFixture).GetMethod("CountRegular");
                }
            }
            yield return op;
        }
    }
    static void Check(bool value, string hint) { if (!value) throw new Exception(hint); }
    static T Blank<T>() { return (T)FormatterServices.GetUninitializedObject(typeof(T)); }
    static void Field<T>(object obj, string name, object value)
    {
        typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(obj,value);
    }
    static T Component<T>() where T : UnityEngine.Object
    {
        T obj = Blank<T>();
        // Unity 2019's null comparison only tests this field for zero.
        Field<UnityEngine.Object>(obj, "m_CachedPtr", new IntPtr(1));
        return obj;
    }
    static Part MakePart(params ModuleDockingNode[] ports)
    {
        var part = Component<Part>();
        var modules = Blank<PartModuleList>();
        Field<PartModuleList>(modules, "modules", new List<PartModule>(ports));
        Field<Part>(part, "modules", modules);
        Field<Part>(part, "cachedModuleLists", new Dictionary<Type,List<PartModule>>());
        foreach (var port in ports) port.part = part;
        return part;
    }
    static ModuleDockingNode Port()
    {
        var port = Component<ModuleDockingNode>();
        port.undockEjectionForce = 3.25f;
        port.state = "Ready";
        Field<PartModule>(port, "events", new BaseEventList(new object()));
        return port;
    }
    static BaseEvent Bind(ModuleDockingNode port, string name, BaseEventDelegate handler)
    {
        var ev = new BaseEvent(port.Events, name, handler, new KSPEvent { active=true, guiActive=true });
        port.Events.Add(ev);
        return ev;
    }
    static bool Separate(Part child, Part parent)
    {
        return (bool)Target.Invoke(null, new object[] { child, parent });
    }
    static void FirstStep(Part child, Part parent, int expected)
    {
        child.parent = parent;
        RegularCalls = 0;
        var start = Target.DeclaringType.GetMethod("AsyncDecoupleAssembly");
        var task = (System.Collections.IEnumerator)start.Invoke(null, new object[] { child, null });
        Check(task.MoveNext() && task.Current is UnityEngine.WaitForFixedUpdate, "KIS coroutine did not reach physics wait");
        Check(RegularCalls == expected, "unexpected number of Part.decouple calls");
    }
    public static void Run()
    {
        var port = Port();
        var peer = Port();
        var child = MakePart(port);
        var parent = MakePart(peer);
        var other = MakePart();
        int undocks = 0, splits = 0;
        bool fail = false;
        var undock = Bind(port, "Undock", delegate {
            Check(port.undockEjectionForce == 0, "undock impulse");
            undocks++;
            if (fail) throw new InvalidOperationException("test failure");
        });
        var decouple = Bind(port, "Decouple", delegate {
            Check(port.undockEjectionForce == 0, "decouple impulse");
            splits++;
        });
        decouple.active = false;
        port.referenceNode = Blank<AttachNode>();
        peer.state = "PreAttached";
        peer.referenceNode = Blank<AttachNode>();
        peer.referenceNode.attachedPart = child;

        // Source is mounted by its bottom. The top docking face is free.
        bool reproduced = false;
        try { Separate(child, parent); }
        catch (TargetInvocationException ex) { reproduced = ex.InnerException is NullReferenceException; }
        Check(reproduced && port.undockEjectionForce == 0f, "original KIS reproduction failed");
        port.undockEjectionForce = 3.25f;
        Install();
        Check(!Separate(child, parent), "back-mounted port must follow the regular KIS path");
        Check(!Separate(child, parent) && undocks == 0 && splits == 0, "retry");
        Check(port.undockEjectionForce == 3.25f, "idle force changed");
        Check(!Separate(other, parent), "ordinary part");
        FirstStep(child, parent, 1);
        FirstStep(other, parent, 1);

        decouple.active = true;
        port.referenceNode = null;
        Check(!Separate(child, parent), "missing reference");
        port.referenceNode = Blank<AttachNode>();
        port.referenceNode.attachedPart = other;
        Check(!Separate(child, parent), "wrong reference");
        port.referenceNode.attachedPart = parent;
        Check(Separate(child, parent) && splits == 1 && undocks == 0, "matching stack event");
        Check(port.undockEjectionForce == 3.25f, "stack force restoration");

        port.otherNode = peer;
        peer.otherNode = port;
        port.state = "Docked (docker)";
        peer.state = "Docked (dockee)";
        Check(Separate(child, parent) && undocks == 1 && splits == 1, "prefer real dock");
        FirstStep(child, parent, 0);
        Check(undocks == 2 && splits == 1, "coroutine must invoke exactly one event for a real dock");
        Check(port.undockEjectionForce == 3.25f, "dock force restoration");
        Check(!Separate(child, other), "unrelated target");
        decouple.active = false;
        undock.guiActive = false;
        Check(!Separate(child, parent), "hidden event");
        undock.guiActive = true;
        undock.active = false;
        Check(!Separate(child, parent), "disabled event");
        undock.active = true;
        Check(Separate(MakePart(Port(), port), parent) && undocks == 3 && splits == 1, "multiple ports and missing events");
        fail = true;
        bool propagated = false;
        try { Separate(port.part, parent); }
        catch (Exception e) { propagated = e.GetBaseException().Message == "test failure"; }
        Check(propagated && port.undockEjectionForce == 3.25f, "exception propagation and force restoration");
    }
}
'@
[KisFixture]::Target = $target
# Run KIS's actual iterator until its first physics wait. The test process
# replaces Unity messaging and counts ordinary separations without physics.
$fixture = [HarmonyLib.Harmony]::new('DrArmor.KisDockingFix.Tests')
$iterator = $target.DeclaringType.GetMethod('AsyncDecoupleAssembly').Invoke($null,@($null,$null))
$step = $iterator.GetType().GetMethod('MoveNext',[Reflection.BindingFlags]'Instance,NonPublic,Public')
[void]$fixture.Patch($step,$null,$null,[HarmonyLib.HarmonyMethod]::new([KisFixture].GetMethod('StubPhysics')))
[KisFixture]::Install = {
    [void]$patch.GetMethod('Install',$flags).Invoke($null,@($kis))
    if ([HarmonyLib.Harmony]::GetPatchInfo($target).Prefixes.owner -notcontains 'DrArmor.KisDockingFix') { throw 'Patch missing' }
}
[KisFixture]::Run()
'PASS original failure reproduced, KIS stack fallback and retry, event selection, multiple ports, missing references and force restoration.'
