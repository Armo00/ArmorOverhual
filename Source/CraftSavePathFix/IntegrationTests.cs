using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ArmorOverhaul.CraftPaths;
using KSP.UI.Screens;

internal static class IntegrationTests
{
    private static int checks;
    private static string vab, nested;
    private static EditorLogic Editor { get { return EditorLogic.fetch; } }
    private static string Fixture(string dir, string filename, string title, uint id)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, filename + ".craft");
        new ConfigNode {Title = title, Payload = "original", Id = id}.Save(path);
        return path;
    }
    private static void Check(bool result, string name)
    { checks++; if (!result) throw new Exception("FAIL: " + name); Console.WriteLine("PASS " + name); }
    private static void Save() { Editor.saveShip(delegate {}); }
    private static bool Ready(string field)
    { return (bool)typeof(CraftSavePathFix).GetField(field, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null); }
    private static bool HasPatch(Type type, string method, Type[] args)
    {
        Patches info = Harmony.GetPatchInfo(AccessTools.Method(type, method, args));
        return info != null && info.Owners.Contains("DrArmor.CraftSavePathFix");
    }

    private static int Main()
    {
        CraftSavePathFix plugin = null;
        try
        {
            KSPUtil.ApplicationRootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "integration", Guid.NewGuid().ToString("N"));
            vab = Path.Combine(KSPUtil.ApplicationRootPath, "saves", "NASA", "Ships", "VAB");
            nested = Path.Combine(vab, "Alt_History");
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(vab), "SPH"));
            EditorDriver.DefaultCraftSavePath = vab;
            string source = Fixture(nested, "A", "A", 10), rootCopy = Fixture(vab, "A", "A", 20);
            HighLogic.LoadedSceneIsEditor = false;
            HighLogic.CurrentGame = null;
            // Negative control: mimic v0.1.0's missing DontDestroyOnLoad using the
            // same Unity unload simulation, proving this test can detect that bug.
            var unprotected = new CraftSavePathFix();
            unprotected.Awake();
            unprotected.gameObject.Persistent = false;
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.MAINMENU);
            Check(unprotected.gameObject.Destroyed && !Ready("ready"), "negative control reproduces old scene-owned bootstrap destruction");
            Check(!HasPatch(typeof(ShipConstruction), "SaveShipToPath", new[] {typeof(string),typeof(string)}), "negative control confirms old lifecycle removes save patch");
            plugin = new CraftSavePathFix();
            plugin.Awake();
            Check(Ready("ready") && plugin.gameObject.Persistent, "bootstrap registers as DontDestroyOnLoad before loading scene ends");
            Check(!Ready("organizerChecked"), "bootstrap does not install KCO during LOADING");
            UnityEngine.SceneRuntime.LateFrame();
            Check(!Ready("organizerChecked"), "loading LateUpdate cannot initialize KCO services without CurrentGame");
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.MAINMENU);
            Check(!plugin.gameObject.Destroyed && Ready("ready"), "LOADING to MAINMENU does not destroy or disable plugin");
            Check(HasPatch(typeof(ShipConstruction), "SaveShipToPath", new[] {typeof(string),typeof(string)}), "save patch survives first scene unload");
            UnityEngine.SceneRuntime.LateFrame();
            Check(!Ready("organizerChecked"), "MAINMENU cannot trigger KCO service initialization");
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.SPACECENTER);
            HighLogic.CurrentGame = new Game();
            UnityEngine.SceneRuntime.LateFrame();
            Check(!Ready("organizerChecked"), "loaded save in SPACECENTER is insufficient for KCO initialization");
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.EDITOR);
            HighLogic.CurrentGame = null;
            UnityEngine.SceneRuntime.LateFrame();
            Check(!Ready("organizerChecked"), "editor frame without CurrentGame is guarded");
            HighLogic.CurrentGame = new Game {Parameters = null};
            UnityEngine.SceneRuntime.LateFrame();
            Check(!Ready("organizerChecked"), "editor frame with uninitialized Game.Parameters cannot initialize KCO");
            HighLogic.CurrentGame = new Game();
            Editor.ShipToLoadSelected(source, CraftBrowserDialog.LoadType.Normal);
            Editor.ship.Payload = "before compatibility ready";
            Save();
            Check(ConfigNode.Load(source).Payload == "original" && ConfigNode.Load(rootCopy).Payload == "original",
                "save before compatibility readiness is blocked, not silently written to root");
            // Model Unity ordering: every editor addon's Start completes before LateUpdate.
            UnityEngine.SceneRuntime.OrganizerStarted = true;
            UnityEngine.SceneRuntime.LateFrame();
            Check(Ready("organizerChecked") && Ready("ready"), "KCO installs only in settled editor LateUpdate");
            Check(HasPatch(typeof(KspCraftOrganizer.EditorListenerService), "get_currentShipFile", Type.EmptyTypes), "deferred KCO adapter actually installed");
            var duplicate = new CraftSavePathFix();
            duplicate.Awake();
            Check(duplicate.gameObject.Destroyed && Ready("ready"), "duplicate bootstrap destroys itself without removing live patches");
            var listener = new KspCraftOrganizer.EditorListenerService();
            GameEvents.onEditorLoad.Add(listener.processOnEditorLoaded);
            Editor.ShipToLoadSelected(source, CraftBrowserDialog.LoadType.Normal);
            Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, nested), "real Harmony load hook follows directory");
            Editor.ship.Payload = "edited";
            Save();
            Check(ConfigNode.Load(source).Payload == "edited", "stock save hook writes original file");
            Check(ConfigNode.Load(rootCopy).Payload == "original", "root duplicate not overwritten");
            FieldInfo failure = typeof(CraftSavePathFix).GetField("organizerFailure", BindingFlags.NonPublic | BindingFlags.Static);
            failure.SetValue(null, new Exception("simulated adapter failure"));
            Editor.ship.Payload = "must be blocked";
            Save();
            Check(ConfigNode.Load(source).Payload == "edited" && ConfigNode.Load(rootCopy).Payload == "original",
                "adapter failure keeps core path hooks and blocks unsafe tracked saving");
            failure.SetValue(null, null);
            Check(ShipConstruction.LastThumbnail == Path.Combine(nested, "A").Replace('\\','/') || ShipConstruction.LastThumbnail == nested + "/A", "thumbnail uses source parent");
            Check(PathPolicy.Same(new KspCraftOrganizer.FileLocationService().getCraftSaveFilePathForShipName("A"), source), "KCO metadata root-rebuilding overridden");
            Check(PathPolicy.Same(listener.get_currentShipFile(), source), "KCO current-file state agrees");
            new KSP.UI.UICraftSaveFlyoutController().SetupSaveFolderChoices();
            Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, nested), "flyout rebuild cannot reset directory to root");
            Check(PathPolicy.Same(ShipConstruction.GetSavePath(EditorLogic.autoShipName), Path.Combine(vab, "Auto-Saved Ship.craft")), "launch autosave remains separate at root");
            Editor.shipNameField.text = "Renamed";
            Save();
            string renamed = Path.Combine(nested, "Renamed.craft");
            Check(File.Exists(renamed) && File.Exists(source), "rename creates sibling and preserves old craft");
            Editor.ship.Payload = "renamed edit";
            new KspCraftOrganizer.KspAlImpl().saveCurrentCraft();
            Check(ConfigNode.Load(renamed).Payload == "renamed edit", "KCO direct Save uses shared destination");
            Check(PathPolicy.Same(KspCraftOrganizer.DirectoryServices.MakeNewHistoryDir(EditorFacility.VAB), Path.Combine(nested, "Renamed_Backup")), "KCO backup stays beside source with separator");

            string disk = Fixture(nested, "Filename", "InternalTitle", 30);
            Editor.ShipToLoadSelected(disk, CraftBrowserDialog.LoadType.Normal);
            new KSP.UI.UICraftSaveFlyoutController().SetupSaveFolderChoices();
            Editor.ship.Payload = "different name";
            Save();
            Check(ConfigNode.Load(disk).Payload == "different name" && !File.Exists(Path.Combine(nested, "InternalTitle.craft")), "exact filename preserved independently of internal title");

            ConfigNode accepted = null;
            var browser = new CraftBrowserDialog {Selected = delegate(ConfigNode node, CraftBrowserDialog.LoadType t) { accepted = node; }};
            Editor.craftBrowserDialog = browser;
            browser.Load(new CraftEntry {fullFilePath = source, configNode = ConfigNode.Load(source)}, CraftBrowserDialog.LoadType.Normal);
            Check(PathPolicy.Same(ShipConstruction.GetSavePath("InternalTitle"), disk), "SafetyNet wait/cancel leaves old document active");
            // Now accept the upgraded node; path must survive even though it is a different ConfigNode object.
            Editor.ShipToLoadSelected(accepted, CraftBrowserDialog.LoadType.Normal);
            Check(PathPolicy.Same(listener.get_currentShipFile(), source), "SafetyNet ConfigNode load retains captured path");
            Editor.ship.Payload = "safetynet edit";
            Save();
            Check(ConfigNode.Load(source).Payload == "safetynet edit", "save after SafetyNet node upgrade reaches original");

            browser.Load(new CraftEntry {fullFilePath = disk, configNode = ConfigNode.Load(disk)}, CraftBrowserDialog.LoadType.Merge);
            Editor.ShipToLoadSelected(accepted, CraftBrowserDialog.LoadType.Merge);
            Check(PathPolicy.Same(ShipConstruction.GetSavePath("A"), source), "merge does not replace source identity");

            string history = Fixture(Path.Combine(nested, "A_Backup"), "26.11.08_10.00.00.000", "A", 10);
            Editor.ShipToLoadSelected(history, CraftBrowserDialog.LoadType.Normal);
            Check(!listener.canAutoSaveSomethingToDisk(), "backup restore cannot auto-write historical tags");
            Editor.ship.Payload = "restore";
            Save();
            Check(PopupDialog.Pending != null, "backup import asks before overwriting root collision");
            PopupDialog.Choose(1);
            Check(ConfigNode.Load(rootCopy).Payload == "original" && ConfigNode.Load(history).Payload == "original", "cancel leaves root and backup unchanged");
            Save();
            PopupDialog.Choose(0);
            Check(ConfigNode.Load(rootCopy).Payload == "restore" && ConfigNode.Load(history).Payload == "original", "confirmed restore writes working copy, not history");

            Editor.ShipToLoadSelected(source, CraftBrowserDialog.LoadType.Normal);
            Editor.ship.Payload = "before failure";
            ConfigNode.FailNext = true;
            bool threw = false;
            try { Save(); } catch (IOException) { threw = true; }
            Check(threw && ConfigNode.Load(source).Payload == "safetynet edit", "writer failure does not report success or overwrite old contents");
            Editor.ship.Payload = "after retry";
            Save();
            Check(ConfigNode.Load(source).Payload == "after retry", "retry still targets original after failure");

            string autosave = Fixture(vab, "Auto-Saved Ship", "A", 10);
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.FLIGHT);
            Check(!plugin.gameObject.Destroyed && HasPatch(typeof(ShipConstruction), "SaveShipToPath", new[] {typeof(string),typeof(string)}), "editor to FLIGHT keeps plugin and save patch alive");
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.EDITOR);
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.LOAD_FROM_FILE;
            EditorDriver.filePathToLoad = autosave;
            Editor.StartEditor(true);
            Editor.ship.Payload = "reverted edit";
            Save();
            Check(ConfigNode.Load(source).Payload == "reverted edit", "revert via autosave retains original working source");
            Check(ConfigNode.Load(autosave).Payload == "original", "revert does not convert autosave into working source");

            string explicitDir = Path.Combine(vab, "Explicit");
            Directory.CreateDirectory(explicitDir);
            EditorDriver.SetDefaultSaveFolder(explicitDir);
            Editor.ship.Payload = "explicit default edit";
            Save();
            string explicitFile = Path.Combine(explicitDir, "A.craft");
            Check(ConfigNode.Load(explicitFile).Payload == "explicit default edit", "user default selection wins over loaded source");
            Check(ConfigNode.Load(source).Payload == "reverted edit", "explicit default selection preserves previous source");
            Editor.ship.Payload = "second explicit edit";
            Save();
            Check(ConfigNode.Load(explicitFile).Payload == "second explicit edit", "future ordinary saves follow successful explicit default");

            var folderItem = new EditorSaveFolderItem {Directory = nested};
            folderItem.SaveCraft();
            Check(PopupDialog.Pending != null, "explicit dropdown collision asks before overwrite");
            PopupDialog.Choose(1);
            Check(ConfigNode.Load(source).Payload == "reverted edit", "cancelled dropdown collision leaves file untouched");
            folderItem.SaveCraft();
            PopupDialog.Choose(0);
            Check(ConfigNode.Load(source).Payload == "second explicit edit", "confirmed dropdown updates target and source context");

            Editor.shipNameField.text = "Renamed";
            Save();
            Check(PopupDialog.Pending != null, "renaming into existing sibling preserves stock overwrite prompt");
            PopupDialog.Choose(1);
            Check(ConfigNode.Load(renamed).Payload == "renamed edit", "cancelled rename preserves existing sibling");
            Save();
            PopupDialog.Choose(0);
            Check(ConfigNode.Load(renamed).Payload == "second explicit edit", "accepted stock rename collision overwrites chosen sibling");

            Editor.ShipToLoadSelected(source, CraftBrowserDialog.LoadType.Normal);
            File.SetAttributes(source, FileAttributes.ReadOnly);
            Editor.ship.Payload = "must not write";
            int callbacks = 0;
            Editor.saveShip(delegate { callbacks++; });
            Check(callbacks == 0 && ConfigNode.Load(source).Payload == "second explicit edit", "read-only failure blocks continuation and preserves file");
            File.SetAttributes(source, FileAttributes.Normal);
            string moved = source + ".moved";
            File.Move(source, moved);
            Save();
            Check(!File.Exists(source) && ConfigNode.Load(rootCopy).Payload == "restore", "moved source cannot silently create a root duplicate");
            File.Move(moved, source);

            Editor.ShipToLoadSelected(new ConfigNode {Title = "Unknown", Payload = "node-only", Id = 111}, CraftBrowserDialog.LoadType.Normal);
            Save();
            Check(ConfigNode.Load(Path.Combine(vab, "Unknown.craft")).Payload == "node-only", "unknown ConfigNode source saves new local craft instead of reusing stale path");
            string sph = Path.Combine(Path.GetDirectoryName(vab), "SPH");
            string plane = Fixture(Path.Combine(sph, "Aircraft"), "Plane", "Plane", 123);
            EditorDriver.editorFacility = EditorFacility.SPH;
            Editor.ShipToLoadSelected(plane, CraftBrowserDialog.LoadType.Normal);
            Editor.ship.Payload = "plane edit";
            Save();
            Check(ConfigNode.Load(plane).Payload == "plane edit", "SPH subfolder saves independently of VAB context");
            EditorDriver.editorFacility = EditorFacility.VAB;

            Editor.shipNameField.text = "A";
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.MAINMENU);
            HighLogic.CurrentGame = null;
            Check(!plugin.gameObject.Destroyed && Ready("ready"), "return to MAINMENU keeps bootstrap while clearing document");
            UnityEngine.SceneRuntime.ChangeScene(GameScenes.EDITOR);
            HighLogic.CurrentGame = new Game();
            HighLogic.SaveFolder = "OtherGame";
            string otherVab = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
            string otherCraft = Fixture(otherVab, "Other", "Other", 100);
            Editor.ShipToLoadSelected(otherCraft, CraftBrowserDialog.LoadType.Normal);
            Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, otherVab), "changing game cannot leak old save directory");
            HighLogic.SaveFolder = "NASA";
            Editor.ShipToLoadSelected(otherCraft, CraftBrowserDialog.LoadType.Normal);
            Editor.ship.Payload = "imported";
            Save();
            Check(ConfigNode.Load(otherCraft).Payload == "original", "cross-save import never overwrites source game");
            Check(ConfigNode.Load(Path.Combine(vab, "Other.craft")).Payload == "imported", "cross-save import saves into current game");
            Editor.OnNewShipConfirm();
            Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, vab), "New retains selected root while clearing previous file identity");
            Check(File.Exists(source), "New does not delete previous craft");
            CheckOrganizerOverwriteFlow(listener);
            CheckNewCraftDirectory(listener);
            Console.WriteLine("PASS: " + checks + " Harmony integration checks in simulated game; KSP was not launched.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { if (plugin != null) plugin.OnDestroy(); }
    }

    private static void CheckOrganizerOverwriteFlow(KspCraftOrganizer.EditorListenerService listener)
    {
        string input = Fixture(nested, "CZ-3I", "CZ-3I", 300);
        string target = Fixture(nested, "CZ-3B", "CZ-3B", 301);
        string root = Fixture(vab, "CZ-3B", "CZ-3B", 302);
        // The installed KCO ends its ButtonManager chain at NullMethod. This
        // same-name click must still invoke stock Save without another delegate.
        Editor.ShipToLoadSelected(target, CraftBrowserDialog.LoadType.Normal);
        Editor.ship.Payload = "same-name button edit";
        int initialBackups = listener.Backups, initialNext = listener.NextDelegateCalls;
        listener.OnSaveButtonInput();
        Check(ConfigNode.Load(target).Payload == "same-name button edit" && PopupDialog.Pending == null,
            "KCO button writes current subfolder file despite terminal NullMethod");
        Check(ConfigNode.Load(root).Payload == "original" && listener.NextDelegateCalls == initialNext + 1,
            "KCO button preserves root duplicate and remaining ButtonManager delegates");
        Check(listener.Backups == initialBackups + 1 && ConfigNode.Load(listener.LastBackup).Payload == "same-name button edit",
            "synchronous button save creates exactly one requested backup of saved version");
        Editor.ship.Payload = "failed button edit";
        ConfigNode.FailNext = true;
        bool failedButton = false;
        try { listener.OnSaveButtonInput(); } catch (TargetInvocationException) { failedButton = true; }
        Check(failedButton && ConfigNode.Load(target).Payload == "same-name button edit" && listener.Backups == initialBackups + 1,
            "failed button write preserves target and creates no save-triggered backup");
        Fixture(nested, "CZ-3B", "CZ-3B", 301);
        Editor.ShipToLoadSelected(input, CraftBrowserDialog.LoadType.Normal);
        Editor.shipNameField.text = "CZ-3B";
        Editor.ship.Payload = "new CZ-3B";
        int errors = UnityEngine.Debug.ErrorCount, backups = listener.Backups, next = listener.NextDelegateCalls;
        listener.OnSaveButtonInput();
        Check(PopupDialog.Pending != null, "KCO button with terminal NullMethod asks on CZ-3I to existing CZ-3B");
        Check(listener.NextDelegateCalls == next + 1, "replacement save request preserves the next ButtonManager delegate");
        Check(UnityEngine.Debug.ErrorCount == errors, "ordinary same-name collision produces no error");
        Check(ConfigNode.Load(target).Payload == "original" && ConfigNode.Load(root).Payload == "original", "no target is written before confirmation");
        Check(listener.Backups == backups, "KCO save-triggered backup waits for successful confirmation");
        PopupDialog.Choose(1);
        Check(ConfigNode.Load(target).Payload == "original" && listener.Backups == backups, "cancel changes neither target nor save-triggered backup");
        listener.OnSaveButtonInput();
        PopupDialog.Choose(0);
        Check(ConfigNode.Load(target).Payload == "new CZ-3B", "confirm overwrites Alt_History/CZ-3B");
        Check(PopupDialog.Pending == null, "one stock confirmation completes button save without a second popup");
        Check(ConfigNode.Load(root).Payload == "original" && ConfigNode.Load(input).Payload == "original", "confirm preserves VAB root copy and original CZ-3I");
        Check(listener.Backups == backups + 1 && ConfigNode.Load(listener.LastBackup).Payload == "new CZ-3B", "one post-save KCO backup contains confirmed saved version");
        Check(UnityEngine.Debug.ErrorCount == errors, "confirm completes without the old save-first exception");
        listener.BackupAfterSave = false;
        Editor.ship.Payload = "backup disabled";
        listener.OnSaveButtonInput();
        Check(listener.Backups == backups + 1 && ConfigNode.Load(target).Payload == "backup disabled", "KCO backup preference remains respected");
        listener.BackupAfterSave = true;

        Editor.shipNameField.text = "CZ-3I";
        Editor.ship.Payload = "direct save";
        new KspCraftOrganizer.KspAlImpl().saveCurrentCraft();
        Check(PopupDialog.Pending != null && UnityEngine.Debug.ErrorCount == errors, "direct KCO collision also asks instead of throwing");
        PopupDialog.Choose(1);
        Check(ConfigNode.Load(input).Payload == "original", "cancel direct KCO overwrite preserves target");
        new KspCraftOrganizer.KspAlImpl().saveCurrentCraft();
        PopupDialog.Choose(0);
        Check(ConfigNode.Load(input).Payload == "direct save", "confirm direct KCO overwrite writes selected target");

        string nextCraft = Fixture(vab, "Next", "Next", 400);
        Editor.ShipToLoadSelected(input, CraftBrowserDialog.LoadType.Normal);
        Editor.shipNameField.text = "CZ-3B";
        Editor.ship.Payload = "save then load";
        int continuations = 0;
        var window = new KspCraftOrganizer.ShouldCurrentCraftBeSavedQuestionWindow
        {
            okContinuation = delegate
            {
                Check(ConfigNode.Load(target).Payload == "save then load", "load continuation runs only AFTER successful overwrite");
                continuations++;
                Editor.ShipToLoadSelected(nextCraft, CraftBrowserDialog.LoadType.Normal);
            }
        };
        window.windowGUI(0);
        Check(PopupDialog.Pending != null && continuations == 0, "Save-and-load window waits at overwrite question");
        PopupDialog.Choose(1);
        Check(continuations == 0 && Editor.shipNameField.text == "CZ-3B", "cancel Save-and-load overwrite leaves current craft loaded");
        window.windowGUI(0);
        PopupDialog.Choose(0);
        Check(continuations == 1 && Editor.shipNameField.text == "Next", "confirmed Save-and-load resumes exactly once");
        Check(UnityEngine.Debug.ErrorCount == errors, "Save-and-load collision emits no error");

        Editor.ShipToLoadSelected(input, CraftBrowserDialog.LoadType.Normal);
        Editor.shipNameField.text = "CZ-3B";
        Editor.ship.Payload = "discard this edit";
        window.Choice = 2;
        window.okContinuation = delegate { continuations++; Editor.ShipToLoadSelected(nextCraft, CraftBrowserDialog.LoadType.Normal); };
        window.windowGUI(0);
        Check(continuations == 2 && PopupDialog.Pending == null && ConfigNode.Load(target).Payload == "save then load",
            "Don't Save and load retains original immediate-load behavior");
    }

    private static void CheckNewCraftDirectory(KspCraftOrganizer.EditorListenerService listener)
    {
        string parent = Fixture(nested, "Parent", "Parent", 500);
        Editor.ShipToLoadSelected(parent, CraftBrowserDialog.LoadType.Normal);
        Editor.OnNewShipConfirm();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, nested), "New retains loaded craft's selected subfolder");
        new KSP.UI.UICraftSaveFlyoutController().SetupSaveFolderChoices();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, nested), "new-craft flyout rebuild does not reset selected subfolder");
        Editor.shipNameField.text = "Fresh";
        Editor.ship.Payload = "fresh design";
        listener.OnSaveButtonInput();
        Check(ConfigNode.Load(Path.Combine(nested, "Fresh.craft")).Payload == "fresh design", "new craft Save uses remembered subfolder");
        Check(!File.Exists(Path.Combine(vab, "Fresh.craft")) && ConfigNode.Load(parent).Payload == "original", "new craft neither creates root duplicate nor overwrites previous source");

        Editor.OnNewShipConfirm();
        Editor.shipNameField.text = "Parent";
        Editor.ship.Payload = "replacement design";
        int errors = UnityEngine.Debug.ErrorCount;
        listener.OnSaveButtonInput();
        Check(PopupDialog.Pending != null && UnityEngine.Debug.ErrorCount == errors, "new craft named like previous source asks before overwrite without error");
        PopupDialog.Choose(1);
        Check(ConfigNode.Load(parent).Payload == "original", "cancel new-craft collision preserves previous file");
        listener.OnSaveButtonInput();
        PopupDialog.Choose(0);
        Check(ConfigNode.Load(parent).Payload == "replacement design", "confirm new-craft collision writes only selected subfolder target");

        string selected = Path.Combine(vab, "NewCategory");
        Directory.CreateDirectory(selected);
        EditorDriver.SetDefaultSaveFolder(selected);
        Editor.OnNewShipConfirm();
        Editor.shipNameField.text = "ChosenFolder";
        Editor.ship.Payload = "chosen folder design";
        listener.OnSaveButtonInput();
        Check(ConfigNode.Load(Path.Combine(selected, "ChosenFolder.craft")).Payload == "chosen folder design", "explicit selected Save directory survives New");

        EditorDriver.editorFacility = EditorFacility.SPH;
        string aircraft = Path.Combine(Path.GetDirectoryName(vab), "SPH", "NewAircraft");
        Directory.CreateDirectory(aircraft);
        EditorDriver.SetDefaultSaveFolder(aircraft);
        Editor.OnNewShipConfirm();
        Editor.shipNameField.text = "NewPlane";
        Editor.ship.Payload = "new plane";
        listener.OnSaveButtonInput();
        Check(ConfigNode.Load(Path.Combine(aircraft, "NewPlane.craft")).Payload == "new plane", "new SPH craft uses independently selected SPH folder");
        EditorDriver.editorFacility = EditorFacility.VAB;
        Editor.OnNewShipConfirm();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, selected), "return to VAB restores VAB selection, not SPH selection");
        EditorDriver.SetDefaultSaveFolder(vab);
        Editor.OnNewShipConfirm();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, vab), "explicit root selection is retained by New");

        HighLogic.SaveFolder = "FreshOtherGame";
        string otherVab = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
        Directory.CreateDirectory(otherVab);
        Editor.OnNewShipConfirm();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, otherVab), "New in another save does not inherit previous save's directory");
        HighLogic.SaveFolder = "NASA";
        Editor.OnNewShipConfirm();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, vab), "returning to original save restores its own selection");

        UnityEngine.SceneRuntime.ChangeScene(GameScenes.MAINMENU);
        UnityEngine.SceneRuntime.ChangeScene(GameScenes.EDITOR);
        HighLogic.SaveFolder = "BlankGame";
        string blankRoot = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
        string workshop = Path.Combine(blankRoot, "Workshop");
        Directory.CreateDirectory(workshop);
        EditorDriver.SetDefaultSaveFolder(workshop);
        new KSP.UI.UICraftSaveFlyoutController().SetupSaveFolderChoices();
        Check(PathPolicy.Same(EditorDriver.DefaultCraftSavePath, workshop), "folder selection with no loaded document survives flyout rebuild");
        Editor.OnNewShipConfirm();
        Editor.ship = new ShipConstruct {persistentId = 700, Payload = "first root part"};
        GameEvents.onEditorShipModified.Fire(Editor.ship);
        Editor.shipNameField.text = "BlankDraft";
        listener.OnSaveButtonInput();
        Check(ConfigNode.Load(Path.Combine(workshop, "BlankDraft.craft")).Payload == "first root part", "first root-part replacement retains selected folder in a new draft");
        Check(!File.Exists(Path.Combine(blankRoot, "BlankDraft.craft")), "new draft without any previously loaded craft never falls back to root");
    }
}
