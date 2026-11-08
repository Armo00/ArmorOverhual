// Offline integration fixture, compiled ONLY into the test executable. Never shipped to GameData.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Assembly)] public sealed class KSPAssembly : Attribute { public KSPAssembly(string n, int a, int b) {} }
[AttributeUsage(AttributeTargets.Assembly)] public sealed class KSPAssemblyDependency : Attribute { public KSPAssemblyDependency(string n, int a, int b) {} }
[AttributeUsage(AttributeTargets.Class)] public sealed class KSPAddon : Attribute
{ public enum Startup { Instantly } public KSPAddon(Startup s, bool once) {} }
public delegate void Callback();
public delegate void Callback<T>(T value);
public enum EditorFacility { None, VAB, SPH }
public enum GameScenes { LOADING, MAINMENU, EDITOR, FLIGHT, SPACECENTER }
public sealed class GameParameters {}
public sealed class Game { public GameParameters Parameters = new GameParameters(); }
public static class HighLogic
{
    public static bool LoadedSceneIsEditor;
    public static string SaveFolder = "NASA";
    public static Game CurrentGame;
}
public static class KSPUtil
{
    public static string ApplicationRootPath;
    public static string SanitizeString(string s, char replacement, bool unused)
    { foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, replacement); return s; }
}
public static class InputLockManager { public static void RemoveControlLock(string s) {} }
public enum ScreenMessageStyle { UPPER_CENTER }
public static class ScreenMessages { public static void PostScreenMessage(string s, float f, ScreenMessageStyle t) {} }
namespace UnityEngine
{
    public class Object
    {
        public static void DontDestroyOnLoad(Object target)
        {
            GameObject go = target as GameObject;
            if (go == null) go = ((MonoBehaviour)target).gameObject;
            go.Persistent = true;
        }
        public static void Destroy(Object target)
        {
            MonoBehaviour component = (MonoBehaviour)target;
            if (component.gameObject.Destroyed) return;
            component.gameObject.Destroyed = true;
            var method = component.GetType().GetMethod("OnDestroy");
            if (method != null) method.Invoke(component, null);
        }
    }
    public sealed class GameObject : Object
    {
        public bool Persistent, Destroyed;
    }
    public class MonoBehaviour : Object
    {
        public readonly GameObject gameObject = new GameObject();
        protected MonoBehaviour() { SceneRuntime.Behaviours.Add(this); }
    }
    public static class SceneRuntime
    {
        internal static readonly List<MonoBehaviour> Behaviours = new List<MonoBehaviour>();
        public static bool OrganizerStarted;
        public static void ChangeScene(GameScenes next)
        {
            GameEvents.onGameSceneLoadRequested.Fire(next);
            foreach (MonoBehaviour component in Behaviours.ToArray())
                if (!component.gameObject.Persistent && !component.gameObject.Destroyed) Object.Destroy(component);
            HighLogic.LoadedSceneIsEditor = next == GameScenes.EDITOR;
        }
        public static void LateFrame()
        {
            foreach (MonoBehaviour component in Behaviours.ToArray())
            {
                if (component.gameObject.Destroyed) continue;
                var method = component.GetType().GetMethod("LateUpdate");
                if (method != null) method.Invoke(component, null);
            }
        }
    }
    public static class Debug
    {
        public static int ErrorCount;
        public static void Log(object s) { Console.WriteLine(s); }
        public static void LogError(object s) { ErrorCount++; Console.WriteLine(s); }
    }
    public static class Time { public static float realtimeSinceStartup { get { return 100; } } }
}
public class EventVoid
{
    private event Action Handlers;
    public void Add(Action a) { if (a.Target == null) throw new Exception("Static KSP event target"); Handlers += a; }
    public void Remove(Action a) { Handlers -= a; }
    public void Fire() { if (Handlers != null) Handlers(); }
}
public class EventData<T>
{
    private event Action<T> Handlers;
    public void Add(Action<T> a) { Handlers += a; }
    public void Remove(Action<T> a) { Handlers -= a; }
    public void Fire(T value) { if (Handlers != null) Handlers(value); }
}
public class EventData<T,U>
{
    private event Action<T,U> Handlers;
    public void Add(Action<T,U> a) { Handlers += a; }
    public void Remove(Action<T,U> a) { Handlers -= a; }
    public void Fire(T first, U second) { if (Handlers != null) Handlers(first, second); }
}
public static class GameEvents
{
    public static EventVoid onEditorStarted = new EventVoid();
    public static EventData<ShipConstruct,KSP.UI.Screens.CraftBrowserDialog.LoadType> onEditorLoad = new EventData<ShipConstruct,KSP.UI.Screens.CraftBrowserDialog.LoadType>();
    public static EventData<GameScenes> onGameSceneLoadRequested = new EventData<GameScenes>();
    public static EventData<ShipConstruct> onEditorShipModified = new EventData<ShipConstruct>();
}
public class ConfigNode
{
    public string Title, Payload;
    public uint Id;
    public static bool FailNext;
    [MethodImpl(MethodImplOptions.NoInlining)] public bool Save(string path)
    {
        if (FailNext) { FailNext = false; return false; }
        File.WriteAllLines(path, new[] {Title, Payload ?? "", Id.ToString()});
        return true;
    }
    public static ConfigNode Load(string path)
    { var lines = File.ReadAllLines(path); return new ConfigNode {Title = lines[0], Payload = lines[1], Id = uint.Parse(lines[2])}; }
    public ConfigNode Copy() { return new ConfigNode {Title = Title, Payload = Payload, Id = Id}; }
}
public class ShipConstruct
{
    public string shipName = "A", shipDescription, Payload;
    public uint persistentId = 1;
    public int Count { get { return 1; } }
    public ConfigNode SaveShip() { return new ConfigNode {Title = shipName, Payload = Payload, Id = persistentId}; }
    public static ShipConstruct From(ConfigNode n) { return new ShipConstruct {shipName = n.Title, Payload = n.Payload, persistentId = n.Id}; }
}
public class InputField { public string text; }
public class EditorDriver
{
    public enum StartupBehaviours { START_NEW, LOAD_FROM_CACHE, LOAD_FROM_FILE }
    public static StartupBehaviours StartupBehaviour;
    public static string filePathToLoad;
    public static string DefaultCraftSavePath { get; set; }
    public static EditorFacility editorFacility = EditorFacility.VAB;
    [MethodImpl(MethodImplOptions.NoInlining)] public static bool SetDefaultSaveFolder(string path)
    { if (!Directory.Exists(path)) return false; DefaultCraftSavePath = path; return true; }
}
public class EditorLogic
{
    public static EditorLogic fetch = new EditorLogic();
    public static string autoShipName { get { return "Auto-Saved Ship"; } }
    public ShipConstruct ship = new ShipConstruct();
    public InputField shipNameField = new InputField {text = "A"}, shipDescriptionField = new InputField {text = ""};
    public KSP.UI.Screens.CraftBrowserDialog craftBrowserDialog;
    private string vesselNameAtLastSave = "A", vesselNameAtLastSave_Sanitized = "A";
    private int undoIndexAtLastSave, undoLevel;
    [MethodImpl(MethodImplOptions.NoInlining)] public void SetLastSanitizedSaveName()
    { vesselNameAtLastSave_Sanitized = KSPUtil.SanitizeString(vesselNameAtLastSave, '_', false); }
    [MethodImpl(MethodImplOptions.NoInlining)] public void StartEditor(bool clear)
    {
        if (EditorDriver.StartupBehaviour == EditorDriver.StartupBehaviours.LOAD_FROM_FILE) ShipConstruction.ShipConfig = ConfigNode.Load(EditorDriver.filePathToLoad);
        ship = ShipConstruct.From(ShipConstruction.ShipConfig);
        shipNameField.text = ship.shipName;
        vesselNameAtLastSave = ship.shipName;
        SetLastSanitizedSaveName();
        GameEvents.onEditorStarted.Fire();
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public void OnNewShipConfirm()
    { ship = new ShipConstruct {persistentId = 200}; shipNameField.text = ship.shipName; GameEvents.onEditorStarted.Fire(); }
    [MethodImpl(MethodImplOptions.NoInlining)] public void ShipToLoadSelected(string path, KSP.UI.Screens.CraftBrowserDialog.LoadType type)
    {
        if (type != KSP.UI.Screens.CraftBrowserDialog.LoadType.Normal) return;
        EditorDriver.filePathToLoad = path;
        EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.LOAD_FROM_FILE;
        StartEditor(true);
        GameEvents.onEditorLoad.Fire(ship, type);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public void ShipToLoadSelected(ConfigNode node, KSP.UI.Screens.CraftBrowserDialog.LoadType type)
    {
        if (type != KSP.UI.Screens.CraftBrowserDialog.LoadType.Normal) return;
        ShipConstruction.ShipConfig = node;
        EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.LOAD_FROM_CACHE;
        StartEditor(true);
        GameEvents.onEditorLoad.Fire(ship, type);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public bool saveShip(Callback afterSave)
    {
        string name = KSPUtil.SanitizeString(shipNameField.text, '_', false);
        if (name != vesselNameAtLastSave_Sanitized && File.Exists(ShipConstruction.GetSavePath(name)))
        {
            PopupDialog.SpawnPopupDialog(new MultiOptionDialog("StockOverwrite", "", "", null,
                new DialogGUIButton("Yes", delegate { onSaveConfirm(); afterSave(); }), new DialogGUIButton("No", onSaveConfirmDismiss)), false, null, true, "");
            return false;
        }
        onSaveConfirm();
        afterSave();
        return true;
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public void onSaveConfirm()
    {
        onSaveConfirmDismiss();
        ship.shipName = shipNameField.text;
        ShipConstruction.CreateBackup(ship);
        vesselNameAtLastSave = ship.shipName;
        SetLastSanitizedSaveName();
        undoIndexAtLastSave = undoLevel;
        ShipConstruction.SaveShipToPath(shipNameField.text, EditorDriver.DefaultCraftSavePath);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public void onSaveConfirmDismiss() {}
}
public static class ShipConstruction
{
    public static ConfigNode ShipConfig;
    public static string LastThumbnail;
    public static void CreateBackup(ShipConstruct ship) { ShipConfig = ship.SaveShip(); }
    [MethodImpl(MethodImplOptions.NoInlining)] public static string GetSavePath(string name)
    { return Path.Combine(EditorDriver.DefaultCraftSavePath, name + ".craft"); }
    [MethodImpl(MethodImplOptions.NoInlining)] public static string SaveShipToPath(string name, string directory)
    {
        if (ShipConfig == null) return "";
        name = KSPUtil.SanitizeString(name, '_', true);
        ShipConfig.Save(Path.Combine(directory, name + ".craft"));
        LastThumbnail = GetPlayerCraftThumbnailName(directory, name);
        return directory;
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public static string GetPlayerCraftThumbnailName(string dir, string name) { return dir + "/" + name; }
}
public static class UISkinManager { public static object defaultSkin; }
public class DialogGUIButton
{
    public Callback Action;
    public DialogGUIButton(string label, Callback action) { Action = action; }
}
public class MultiOptionDialog
{
    public DialogGUIButton[] Buttons;
    public MultiOptionDialog(string id, string text, string title, object skin, params DialogGUIButton[] buttons) { Buttons = buttons; }
}
public class PopupDialog
{
    public static MultiOptionDialog Pending;
    public static void SpawnPopupDialog(MultiOptionDialog d, bool a, object b, bool c, string e) { Pending = d; }
    public static void Choose(int index) { var d = Pending; Pending = null; d.Buttons[index].Action(); }
}
namespace KSP.UI
{
    public class UICraftSaveFlyoutController
    {
        [MethodImpl(MethodImplOptions.NoInlining)] public void SetupSaveFolderChoices()
        { EditorDriver.SetDefaultSaveFolder(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB")); }
        public void UpdateSelectionRadioButtons() { EditorDriver.SetDefaultSaveFolder(EditorDriver.DefaultCraftSavePath); }
    }
}
namespace KSP.UI.Screens
{
    public class CraftEntry { public ConfigNode configNode; public string fullFilePath; }
    internal class EditorSaveFolderItem
    {
        public string Directory;
        [MethodImpl(MethodImplOptions.NoInlining)] public void SaveCraft() { ShipConstruction.SaveShipToPath(EditorLogic.fetch.shipNameField.text, Directory); }
    }
    public class CraftBrowserDialog
    {
        public enum LoadType { Normal, Merge }
        public Action<ConfigNode,LoadType> Selected;
        public void Load(CraftEntry entry, LoadType type) { pipeSelectedItem(entry, type); }
        [MethodImpl(MethodImplOptions.NoInlining)] private void pipeSelectedItem(CraftEntry sItem, LoadType loadType)
        {
            Callback<ConfigNode> success = node => { if (sItem.fullFilePath == null) throw new Exception(); Selected(node, loadType); };
            Action<int,ConfigNode> failure = (reason,node) => { if (sItem.fullFilePath == null) throw new Exception(); Selected(node, loadType); };
            if (sItem.configNode.Title == "fail") failure(0, sItem.configNode.Copy());
            else success(sItem.configNode.Copy());
        }
    }
}
namespace KspCraftOrganizer
{
    public class FileLocationService
    {
        [MethodImpl(MethodImplOptions.NoInlining)] public string getCraftSaveFilePathForShipName(string name)
        { return Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB", name + ".craft"); }
    }
    public class EditorListenerService
    {
        static EditorListenerService()
        {
            if (HighLogic.CurrentGame == null || !HighLogic.LoadedSceneIsEditor || !UnityEngine.SceneRuntime.OrganizerStarted)
                throw new InvalidOperationException("Craft Organizer service initialized before its editor Start phase");
        }
        public string Original;
        public bool BackupAfterSave = true, BackupAfterChange;
        public int NextDelegateCalls, Backups;
        public string LastBackup;
        public void NullMethod() {}
        [MethodImpl(MethodImplOptions.NoInlining)] public void OnSaveButtonInput()
        {
            new KspAlImpl().saveCurrentCraft();
            if (BackupAfterSave && !BackupAfterChange) CreateCraftBackup(EditorLogic.fetch.ship);
            NextDelegateCalls++;
            // Actual KCO start() registers NullMethod as ButtonManager's terminal
            // scene delegate. It does not hand this click to EditorLogic.saveShip.
            NullMethod();
        }
        [MethodImpl(MethodImplOptions.NoInlining)] public void CreateCraftBackup(ShipConstruct ship)
        {
            string directory = DirectoryServices.MakeNewHistoryDir(EditorDriver.editorFacility);
            Directory.CreateDirectory(directory);
            LastBackup = Path.Combine(directory, "history-" + (++Backups) + ".craft");
            ship.SaveShip().Save(LastBackup);
        }
        [MethodImpl(MethodImplOptions.NoInlining)] public string get_currentShipFile() { return Original; }
        [MethodImpl(MethodImplOptions.NoInlining)] public bool canAutoSaveSomethingToDisk() { return true; }
        [MethodImpl(MethodImplOptions.NoInlining)] public void processOnEditorLoaded(ShipConstruct ship, KSP.UI.Screens.CraftBrowserDialog.LoadType type)
        { Original = EditorDriver.filePathToLoad; }
    }
    public class CurrentCraftTagsController
    { [MethodImpl(MethodImplOptions.NoInlining)] public void saveTagsToCraftIfNeeded(string file, bool force) {} }
    public static class DirectoryServices
    { [MethodImpl(MethodImplOptions.NoInlining)] public static string MakeNewHistoryDir(EditorFacility f) { return "wrong"; } }
    public class KspAlImpl
    {
        [MethodImpl(MethodImplOptions.NoInlining)] public void saveCurrentCraft()
        { EditorLogic.fetch.ship.SaveShip().Save(ShipConstruction.GetSavePath(EditorLogic.fetch.ship.shipName)); }
    }
    public class ShouldCurrentCraftBeSavedQuestionWindow
    {
        public delegate void Procedure();
        private Procedure continuation;
        public int Choice;
        public bool Hidden;
        public Procedure okContinuation
        {
            [MethodImpl(MethodImplOptions.NoInlining)] get { return continuation; }
            set { continuation = value; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)] public void windowGUI(int id)
        {
            if (Choice == 0) { new KspAlImpl().saveCurrentCraft(); okContinuation(); Hidden = true; }
            else if (Choice == 1) Hidden = true;
            else { okContinuation(); Hidden = true; }
        }
    }
}
