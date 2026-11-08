using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KSP.UI;
using KSP.UI.Screens;
using UnityEngine;
using Debug = UnityEngine.Debug;

[assembly: KSPAssembly("CraftSavePathFix", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]
[assembly: AssemblyVersion("0.1.4.0")]
[assembly: AssemblyFileVersion("0.1.4.0")]

namespace ArmorOverhaul.CraftPaths
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class CraftSavePathFix : MonoBehaviour
    {
        internal const string LogPrefix = "[CraftSavePathFix] ";
        private const string PatchId = "DrArmor.CraftSavePathFix";
        private static readonly ConditionalWeakTable<ConfigNode, Origin> Origins = new ConditionalWeakTable<ConfigNode, Origin>();
        private static readonly SaveDirectories Directories = new SaveDirectories();
        private static readonly MethodInfo NodeSave = AccessTools.Method(typeof(ConfigNode), "Save", new[] { typeof(string) });
        private static readonly MethodInfo SaveToPath = AccessTools.Method(typeof(ShipConstruction), "SaveShipToPath", new[] { typeof(string), typeof(string) });
        private static CraftSavePathFix instance;
        private static Harmony harmony;
        private static Document document;
        private static ShipConstruct owner;
        private static uint ownerId;
        private static Origin pendingOrigin;
        private static int loadDepth, saveDepth, explicitDepth, setupDepth, settingDefault;
        private static long successfulWrites;
        private static long editGeneration;
        private static WriteOperation write;
        private static OverwriteRequest overwrite;
        private static string permitOverwrite;
        private static string stockApprovedTarget;
        private static bool ready;
        private static bool organizerChecked;
        private static Exception organizerFailure;
        private static Type organizerListener;
        private static ButtonScope organizerButton;
        private static WindowScope organizerWindow;
        private static BackupRequest pendingBackup;
        private static bool creatingCommittedBackup;
        private static double lastErrorTime = -100;

        private sealed class Origin { internal string Path; internal Origin(string path) { Path = path; } }
        private sealed class LoadScope { internal Origin Previous; }
        private sealed class SaveScope
        {
            internal string Name, Sanitized;
            internal string PreviousApproval;
            internal int Undo;
            internal long Before;
        }
        private sealed class WriteOperation
        {
            internal WriteOperation Previous;
            internal string Target, Title;
            internal bool Saved;
            internal Document Document;
            internal ShipConstruct Ship;
        }
        private sealed class OverwriteRequest
        {
            internal Document Document;
            internal ShipConstruct Ship;
            internal ConfigNode Config;
            internal string Target, Name, Directory, Title;
            internal Action Completion;
            internal long Generation;
        }
        private sealed class ButtonScope { internal ButtonScope Previous; internal long Before; }
        private sealed class WindowScope
        {
            internal WindowScope Previous;
            internal object Window;
            internal long Before;
            internal bool SaveRequested;
        }
        private sealed class BackupRequest
        {
            internal object Listener;
            internal Document Document;
            internal ShipConstruct Ship;
            internal string Title;
        }
        private sealed class DeferredContinuation
        {
            internal Delegate Original;
            internal long Before;
            public void Invoke()
            {
                if (successfulWrites > Before) Original.DynamicInvoke();
                else if (overwrite != null) overwrite.Completion += delegate { Original.DynamicInvoke(); };
            }
        }

        private static bool InEditor { get { return ready && HighLogic.LoadedSceneIsEditor && EditorLogic.fetch != null; } }
        private static string CurrentTitle { get { return EditorLogic.fetch.shipNameField.text; } }
        private static string SafeName(string name) { return KSPUtil.SanitizeString(name, '_', true); }
        private static string SaveRoot { get { return PathPolicy.Full(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder)); } }
        private static string DefaultRoot { get { return Path.Combine(SaveRoot, "Ships", EditorDriver.editorFacility == EditorFacility.SPH ? "SPH" : "VAB"); } }
        private static string NewCraftDirectory { get { return Directories.Get(SaveRoot, (int)EditorDriver.editorFacility); } }
        private static bool Current
        {
            get
            {
                return InEditor && document != null && ReferenceEquals(owner, EditorLogic.fetch.ship) &&
                    document.Facility == (int)EditorDriver.editorFacility && PathPolicy.Same(document.SaveRoot, SaveRoot);
            }
        }

        public void Awake()
        {
            if (instance != null && instance != this)
            {
                UnityEngine.Object.Destroy(this);
                return;
            }
            instance = this;
            // KSPAddon.once prevents a second instantiation; it does NOT preserve the
            // component when LOADING unloads. Its event subscriptions must survive too.
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            try
            {
                harmony = new Harmony(PatchId);
                Required(typeof(EditorLogic), "ShipToLoadSelected", new[] { typeof(string), typeof(CraftBrowserDialog.LoadType) }, "FileLoadPrefix", null, "LoadFinalizer");
                Required(typeof(EditorLogic), "ShipToLoadSelected", new[] { typeof(ConfigNode), typeof(CraftBrowserDialog.LoadType) }, "NodeLoadPrefix", null, "LoadFinalizer");
                Required(typeof(EditorLogic), "StartEditor", new[] { typeof(bool) }, "StartEditorPrefix", null, null);
                Required(typeof(EditorLogic), "OnNewShipConfirm", Type.EmptyTypes, "NewShipPrefix", null, null);
                Required(typeof(EditorLogic), "saveShip", new[] { typeof(Callback) }, "SaveRequestPrefix", null, null);
                Required(typeof(EditorLogic), "onSaveConfirm", Type.EmptyTypes, "SaveConfirmPrefix", null, "SaveConfirmFinalizer");
                Required(typeof(EditorLogic), "onSaveConfirmDismiss", Type.EmptyTypes, "DismissPrefix", null, null);
                Required(typeof(ShipConstruction), "GetSavePath", new[] { typeof(string) }, null, "SavePathPostfix", null);
                Required(typeof(ShipConstruction), "SaveShipToPath", new[] { typeof(string), typeof(string) }, "WritePrefix", null, "WriteFinalizer", "SaveTranspiler");
                Required(typeof(EditorDriver), "SetDefaultSaveFolder", new[] { typeof(string) }, "DefaultPrefix", "DefaultPostfix", null);
                Required(typeof(UICraftSaveFlyoutController), "SetupSaveFolderChoices", Type.EmptyTypes, "SetupPrefix", null, "SetupFinalizer");
                Required(AccessTools.TypeByName("KSP.UI.Screens.EditorSaveFolderItem"), "SaveCraft", Type.EmptyTypes, "ExplicitPrefix", null, "ExplicitFinalizer");
                Required(typeof(CraftBrowserDialog), "pipeSelectedItem", new[] { typeof(CraftEntry), typeof(CraftBrowserDialog.LoadType) }, "BrowserPrefix", null, null);
                // The upgrade pipeline can replace the ConfigNode before SafetyNet sees it.
                Type closure = typeof(CraftBrowserDialog).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(t => AccessTools.Field(t, "sItem") != null && t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Any(m => m.Name == "<pipeSelectedItem>b__0"));
                Patch(AccessTools.Method(closure, "<pipeSelectedItem>b__0"), "UpgradedNodePrefix", null, null, null);
                Patch(AccessTools.Method(closure, "<pipeSelectedItem>b__1"), "UpgradedNodePrefix", null, null, null);
                GameEvents.onEditorStarted.Add(OnEditorStarted);
                GameEvents.onEditorLoad.Add(OnEditorLoad);
                GameEvents.onEditorShipModified.Add(OnShipModified);
                GameEvents.onGameSceneLoadRequested.Add(OnSceneRequested);
                ready = true;
                Debug.Log(LogPrefix + "v0.1.4 core ready; persistent across scenes. Craft Organizer adapters deferred until the first settled editor frame.");
            }
            catch (Exception error)
            {
                ready = false;
                if (harmony != null) harmony.UnpatchAll(PatchId);
                Debug.LogError(LogPrefix + "Disabled: required API/compatibility patch failed. " + error);
            }
        }

        public void LateUpdate()
        {
            // Unity runs LateUpdate after all editor addons' Start methods. Harmony on
            // Mono can run a target type's .cctor while preparing its detour: even a
            // seemingly harmless early patch of KCO would construct its services and
            // access HighLogic.CurrentGame.Parameters while the game is still loading.
            if (!ready || organizerChecked || !HighLogic.LoadedSceneIsEditor ||
                HighLogic.CurrentGame == null || HighLogic.CurrentGame.Parameters == null || EditorLogic.fetch == null ||
                EditorLogic.fetch.ship == null || EditorLogic.fetch.shipNameField == null) return;
            organizerChecked = true;
            try
            {
                InstallOrganizer();
                Debug.Log(LogPrefix + "Editor compatibility ready; current source=" +
                    (Current ? document.Source ?? "<import>" : "<new craft>"));
            }
            catch (Exception error)
            {
                // Do not remove the core path protections and silently fall back to
                // root-directory saving. Block our tracked saves with a visible error.
                organizerFailure = error;
                Error(new IOException("Craft Organizer compatibility failed; tracked saves are blocked, not redirected to VAB root.", error));
            }
        }

        public void OnDestroy()
        {
            if (instance != this) return;
            ready = false;
            GameEvents.onEditorStarted.Remove(OnEditorStarted);
            GameEvents.onEditorLoad.Remove(OnEditorLoad);
            GameEvents.onEditorShipModified.Remove(OnShipModified);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneRequested);
            if (harmony != null) harmony.UnpatchAll(PatchId);
            Debug.Log(LogPrefix + "Shutdown: removing patches and editor event subscriptions.");
            Clear();
            instance = null;
        }

        private static void Required(Type type, string name, Type[] args, string before, string after, string finalizer, string transpiler = null)
        {
            Patch(AccessTools.Method(type, name, args), before, after, finalizer, transpiler);
        }

        private static void Patch(MethodInfo original, string before, string after, string finalizer, string transpiler)
        {
            if (original == null) throw new MissingMethodException("Required craft path patch target is absent.");
            harmony.Patch(original, Hook(before), Hook(after), Hook(transpiler), Hook(finalizer));
        }

        private static HarmonyMethod Hook(string name)
        {
            return name == null ? null : new HarmonyMethod(typeof(CraftSavePathFix), name);
        }

        private static void Clear()
        {
            document = null;
            owner = null;
            ownerId = 0;
            pendingOrigin = null;
            overwrite = null;
            permitOverwrite = null;
            stockApprovedTarget = null;
            pendingBackup = null;
        }

        private static void SelectDefault(string path)
        {
            settingDefault++;
            try
            {
                if (!(bool)AccessTools.Method(typeof(EditorDriver), "SetDefaultSaveFolder", new[] { typeof(string) }).Invoke(null, new object[] { path }))
                    throw new DirectoryNotFoundException("Cannot select craft directory: " + path);
                Directories.Remember(SaveRoot, (int)EditorDriver.editorFacility, path);
            }
            finally { settingDefault--; }
        }

        private static bool Reserved(string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            return string.Equals(stem, SafeName(EditorLogic.autoShipName), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, "temp", StringComparison.OrdinalIgnoreCase);
        }

        private static void Bind(Origin origin)
        {
            if (!InEditor || EditorLogic.fetch.ship == null || EditorLogic.fetch.ship.Count == 0) return;
            bool working = origin != null && PathPolicy.PlayerCraft(origin.Path, SaveRoot) &&
                !PathPolicy.Historical(origin.Path) && !Reserved(origin.Path) && File.Exists(origin.Path);
            document = new Document(SaveRoot, (int)EditorDriver.editorFacility, origin == null ? null : origin.Path,
                CurrentTitle, working);
            owner = EditorLogic.fetch.ship;
            ownerId = owner.persistentId;
            overwrite = null;
            SelectDefault(working ? Path.GetDirectoryName(document.Source) : DefaultRoot);
            Debug.Log(LogPrefix + (working ? "Tracking " : "Imported/unknown source; save to this game: ") + (document.Source ?? "<ConfigNode>"));
        }

        private void OnEditorStarted()
        {
            if (!InEditor) return;
            if (pendingOrigin != null) { Bind(pendingOrigin); pendingOrigin = null; return; }
            if (document != null && document.Facility == (int)EditorDriver.editorFacility && PathPolicy.Same(document.SaveRoot, SaveRoot) &&
                EditorLogic.fetch.ship != null && (ReferenceEquals(owner, EditorLogic.fetch.ship) ||
                (ownerId != 0 && ownerId == EditorLogic.fetch.ship.persistentId &&
                (EditorDriver.StartupBehaviour.ToString() == "LOAD_FROM_CACHE" ||
                 (EditorDriver.StartupBehaviour.ToString() == "LOAD_FROM_FILE" && Reserved(EditorDriver.filePathToLoad))))))
            {
                owner = EditorLogic.fetch.ship;
                SelectDefault(document.ExplicitDirectory ?? (document.Working ? Path.GetDirectoryName(document.Source) : DefaultRoot));
                return;
            }
            Clear();
            BeginNewDocument();
        }

        private static void BeginNewDocument()
        {
            string directory = NewCraftDirectory;
            if (EditorLogic.fetch.ship != null)
            {
                document = new Document(SaveRoot, (int)EditorDriver.editorFacility, null, CurrentTitle, false);
                document.ExplicitDirectory = directory;
                owner = EditorLogic.fetch.ship;
                ownerId = owner.persistentId;
            }
            SelectDefault(directory);
            Debug.Log(LogPrefix + "New craft default directory=" + directory);
        }

        private void OnEditorLoad(ShipConstruct ship, CraftBrowserDialog.LoadType type)
        {
            if ((int)type != 0 || !InEditor) return; // Merge never changes the main document.
            if (pendingOrigin != null) { Bind(pendingOrigin); pendingOrigin = null; }
        }

        private void OnSceneRequested(GameScenes next)
        {
            if (next == GameScenes.MAINMENU) Clear();
            // Retain the current document in memory across flight/revert, not across game changes.
        }

        private void OnShipModified(ShipConstruct ship)
        {
            // Creating the first root part can replace the empty draft ShipConstruct.
            // Carry only the selected directory, never a previous file identity.
            if (InEditor && document != null && !document.Working && document.Source == null &&
                document.ExplicitDirectory != null && document.Facility == (int)EditorDriver.editorFacility &&
                PathPolicy.Same(document.SaveRoot, SaveRoot) && ReferenceEquals(ship, EditorLogic.fetch.ship))
            {
                owner = ship;
                ownerId = ship.persistentId;
            }
            if (ReferenceEquals(ship, owner)) editGeneration++;
        }

        private static void StartEditorPrefix()
        {
            if (!ready || pendingOrigin != null) return;
            if (EditorDriver.StartupBehaviour.ToString() == "LOAD_FROM_FILE" && !string.IsNullOrEmpty(EditorDriver.filePathToLoad))
            {
                // A revert may load a stock temporary craft; do not replace an existing source with it.
                if (Reserved(EditorDriver.filePathToLoad) && document != null) return;
                pendingOrigin = new Origin(PathPolicy.Full(EditorDriver.filePathToLoad));
            }
        }

        private static void NewShipPrefix()
        {
            if (!InEditor) return;
            string selected = (string)AccessTools.Method(typeof(EditorDriver), "get_DefaultCraftSavePath").Invoke(null, null);
            Directories.Remember(SaveRoot, (int)EditorDriver.editorFacility, selected);
            Clear();
            // OnEditorStarted binds the new ShipConstruct, with no previous file identity.
            SelectDefault(NewCraftDirectory);
        }

        private static void FileLoadPrefix(string __0, CraftBrowserDialog.LoadType __1, out LoadScope __state)
        {
            __state = null;
            if (!InEditor || (int)__1 != 0 || string.IsNullOrEmpty(__0)) return;
            __state = BeginLoad(new Origin(PathPolicy.Full(__0)));
        }

        private static void NodeLoadPrefix(ConfigNode __0, CraftBrowserDialog.LoadType __1, out LoadScope __state)
        {
            __state = null;
            if (!InEditor || (int)__1 != 0 || __0 == null) return;
            Origin origin;
            if (!Origins.TryGetValue(__0, out origin)) origin = new Origin(null);
            __state = BeginLoad(origin);
        }

        private static LoadScope BeginLoad(Origin origin)
        {
            var scope = new LoadScope { Previous = pendingOrigin };
            pendingOrigin = origin;
            loadDepth++;
            return scope;
        }

        private static Exception LoadFinalizer(Exception __exception, LoadScope __state)
        {
            if (__state == null) return __exception;
            loadDepth--;
            pendingOrigin = __state.Previous;
            if (__exception != null) Debug.LogError(LogPrefix + "Load failed; no source path committed. " + __exception);
            return __exception;
        }

        private static void Associate(ConfigNode node, string path)
        {
            if (node == null || string.IsNullOrEmpty(path)) return;
            Origins.Remove(node);
            Origins.Add(node, new Origin(PathPolicy.Full(path)));
        }

        private static void BrowserPrefix(CraftEntry __0, CraftBrowserDialog.LoadType __1)
        {
            if (InEditor && (int)__1 == 0 && __0 != null) Associate(__0.configNode, __0.fullFilePath);
        }

        private static void UpgradedNodePrefix(object __instance, object[] __args)
        {
            if (!InEditor) return;
            var entry = AccessTools.Field(__instance.GetType(), "sItem").GetValue(__instance) as CraftEntry;
            var type = AccessTools.Field(__instance.GetType(), "loadType").GetValue(__instance);
            if (entry == null || Convert.ToInt32(type) != 0) return;
            foreach (ConfigNode node in __args.OfType<ConfigNode>()) Associate(node, entry.fullFilePath);
        }

        private static string Target()
        {
            return document.Resolve(CurrentTitle, SafeName(CurrentTitle), DefaultRoot);
        }

        private static void RequireCompatibility()
        {
            if (!organizerChecked) throw new IOException("Editor save compatibility is still initializing. Please save again after the editor has settled.");
            if (organizerFailure != null) throw new IOException("Craft Organizer compatibility failed; saving this tracked craft is blocked.", organizerFailure);
        }

        private static bool SaveRequestPrefix(ref Callback __0, ref bool __result)
        {
            if (!Current) return true;
            try
            {
                RequireCompatibility();
                string target = Target();
                document.Validate(target, false);
                SelectDefault(Path.GetDirectoryName(target));
                Debug.Log(LogPrefix + "Save request: " + target);
                long before = successfulWrites;
                Callback callback = __0;
                __0 = delegate
                {
                    if (successfulWrites > before) { if (callback != null) callback(); }
                    else if (overwrite != null) overwrite.Completion += delegate { if (callback != null) callback(); };
                };
                return true;
            }
            catch (Exception error) { Error(error); __result = false; InputLockManager.RemoveControlLock("Saving"); return false; }
        }

        private static void SavePathPostfix(string __0, ref string __result)
        {
            if (!InEditor) return;
            // launchVessel/stock/kRPC must keep their auto-save separate from the working file.
            if (Reserved(__0)) { __result = PathPolicy.NamedFile(DefaultRoot, SafeName(__0)); return; }
            if (Current && string.Equals(SafeName(__0), SafeName(CurrentTitle), StringComparison.Ordinal)) __result = Target();
        }

        private static void SaveConfirmPrefix(out SaveScope __state)
        {
            __state = null;
            if (!Current) return;
            __state = new SaveScope
            {
                Name = (string)AccessTools.Field(typeof(EditorLogic), "vesselNameAtLastSave").GetValue(EditorLogic.fetch),
                Sanitized = (string)AccessTools.Field(typeof(EditorLogic), "vesselNameAtLastSave_Sanitized").GetValue(EditorLogic.fetch),
                Undo = (int)AccessTools.Field(typeof(EditorLogic), "undoIndexAtLastSave").GetValue(EditorLogic.fetch),
                Before = successfulWrites,
                PreviousApproval = stockApprovedTarget
            };
            // The stock handler asks whenever the sanitized title changed and the
            // destination exists. By onSaveConfirm, that question was accepted.
            // This applies to new/imported crafts too, not just loaded working files.
            string target = Target();
            stockApprovedTarget = KSPUtil.SanitizeString(CurrentTitle, '_', false) != __state.Sanitized && File.Exists(target) ? target : null;
            saveDepth++;
        }

        private static Exception SaveConfirmFinalizer(Exception __exception, SaveScope __state)
        {
            if (__state == null) return __exception;
            saveDepth--;
            stockApprovedTarget = __state.PreviousApproval;
            if (successfulWrites == __state.Before)
            {
                AccessTools.Field(typeof(EditorLogic), "vesselNameAtLastSave").SetValue(EditorLogic.fetch, __state.Name);
                AccessTools.Field(typeof(EditorLogic), "vesselNameAtLastSave_Sanitized").SetValue(EditorLogic.fetch, __state.Sanitized);
                AccessTools.Field(typeof(EditorLogic), "undoIndexAtLastSave").SetValue(EditorLogic.fetch, __state.Undo);
            }
            if (__exception != null) { Error(__exception); InputLockManager.RemoveControlLock("Saving"); }
            return __exception;
        }

        private static bool WritePrefix(ref string __0, ref string __1, ref string __result, out WriteOperation __state)
        {
            __state = null;
            if (!Current || Reserved(__0)) return true;
            bool explicitSave = explicitDepth > 0 || saveDepth == 0;
            try
            {
                RequireCompatibility();
                string target = explicitSave ? PathPolicy.NamedFile(__1, SafeName(__0)) : Target();
                document.Validate(target, explicitSave);
                if (document.NeedsConfirmation(target) && !PathPolicy.Same(permitOverwrite, target) && !PathPolicy.Same(stockApprovedTarget, target))
                {
                    AskOverwrite(target, __0, __1);
                    __result = "";
                    return false;
                }
                permitOverwrite = null;
                if (explicitSave)
                {
                    EditorLogic.fetch.ship.shipName = CurrentTitle;
                    EditorLogic.fetch.ship.shipDescription = EditorLogic.fetch.shipDescriptionField.text;
                    ShipConstruction.CreateBackup(EditorLogic.fetch.ship);
                }
                __state = BeginWrite(target);
                __0 = Path.GetFileNameWithoutExtension(target);
                __1 = Path.GetDirectoryName(target);
                return true;
            }
            catch (Exception error) { Error(error); throw; }
        }

        private static WriteOperation BeginWrite(string target)
        {
            var operation = new WriteOperation { Previous = write, Target = target, Title = CurrentTitle,
                Document = document, Ship = EditorLogic.fetch.ship };
            write = operation;
            return operation;
        }

        // Replace only the Save call INSIDE the specific editor writer, never ConfigNode.Save globally.
        private static IEnumerable<CodeInstruction> SaveTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(NodeSave))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CraftSavePathFix), "WriteNode");
                    replaced++;
                }
                // Filename may differ from the internal ship name. Keep its thumbnail keyed to that file.
                else if (instruction.Calls(AccessTools.Method(typeof(ShipConstruction), "GetPlayerCraftThumbnailName", new[] { typeof(string), typeof(string) })))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CraftSavePathFix), "ThumbnailName");
                }
                yield return instruction;
            }
            if (replaced != 1) throw new InvalidOperationException("Expected exactly one ConfigNode.Save call in the craft writer; found " + replaced);
        }

        private static bool WriteNode(ConfigNode node, string path)
        {
            WriteOperation operation = write;
            if (operation == null) return node.Save(path);
            operation.Document.Validate(operation.Target, true);
            // Delegates to the existing KSP/KSPCF writer, including ConfigNodeTempCopy.
            bool saved = node.Save(operation.Target);
            if (!saved) throw new IOException("KSP reported that the craft was not saved: " + operation.Target);
            operation.Saved = true;
            return true;
        }

        private static string ThumbnailName(string directory, string name)
        {
            return write == null ? ShipConstruction.GetPlayerCraftThumbnailName(directory, name) :
                ShipConstruction.GetPlayerCraftThumbnailName(Path.GetDirectoryName(write.Target), Path.GetFileNameWithoutExtension(write.Target));
        }

        private static Exception WriteFinalizer(Exception __exception, WriteOperation __state)
        {
            if (__state == null) return __exception;
            write = __state.Previous;
            // A thumbnail failure must not deny that the .craft itself was successfully written.
            if (__state.Saved && ReferenceEquals(document, __state.Document) && ReferenceEquals(owner, __state.Ship))
            {
                document.Commit(__state.Target, __state.Title);
                successfulWrites++;
                SelectDefault(Path.GetDirectoryName(document.Source));
                MarkEditorSaved();
                Debug.Log(LogPrefix + "Saved " + document.Source);
                CompleteBackupAfterSave(__state);
            }
            if (__exception != null) Error(__exception);
            return __exception;
        }

        private static void MarkEditorSaved()
        {
            AccessTools.Field(typeof(EditorLogic), "vesselNameAtLastSave").SetValue(EditorLogic.fetch, CurrentTitle);
            EditorLogic logic = EditorLogic.fetch;
            AccessTools.Method(typeof(EditorLogic), "SetLastSanitizedSaveName").Invoke(logic, null);
            AccessTools.Field(typeof(EditorLogic), "undoIndexAtLastSave").SetValue(logic,
                AccessTools.Field(typeof(EditorLogic), "undoLevel").GetValue(logic));
        }

        private static void AskOverwrite(string target, string name, string directory)
        {
            if (overwrite != null) return; // Keep the existing confirmation; do not turn repeated clicks into errors.
            var request = new OverwriteRequest { Document = document, Ship = owner, Target = target, Name = name,
                Directory = directory, Title = CurrentTitle, Config = ShipConstruction.ShipConfig, Generation = editGeneration };
            overwrite = request;
            PopupDialog.SpawnPopupDialog(new MultiOptionDialog("AOCraftOverwrite", "目标文件已存在，是否覆盖？\n" + target,
                "载具另存", UISkinManager.defaultSkin,
                new DialogGUIButton("覆盖", delegate
                {
                    overwrite = null;
                    if (!Current || !ReferenceEquals(document, request.Document) || !ReferenceEquals(owner, request.Ship) ||
                        CurrentTitle != request.Title || editGeneration != request.Generation || !ReferenceEquals(ShipConstruction.ShipConfig, request.Config))
                    { Error(new IOException("Craft changed while confirming. Save again; no file was overwritten.")); return; }
                    try
                    {
                        permitOverwrite = request.Target;
                        long before = successfulWrites;
                        // Treat the confirmed target as explicit, even for imported crafts.
                        ShipConstruction.SaveShipToPath(Path.GetFileNameWithoutExtension(request.Target), Path.GetDirectoryName(request.Target));
                        if (successfulWrites > before && request.Completion != null) request.Completion();
                    }
                    catch (Exception error) { Error(error); }
                    finally { permitOverwrite = null; }
                }),
                new DialogGUIButton("取消", delegate
                {
                    if (ReferenceEquals(overwrite, request)) { overwrite = null; pendingBackup = null; }
                })),
                false, UISkinManager.defaultSkin, true, "");
        }

        private static void DefaultPrefix(ref string __0)
        {
            if (!InEditor || setupDepth == 0) return;
            __0 = Current ? document.ExplicitDirectory ?? (document.Working ? Path.GetDirectoryName(document.Source) : DefaultRoot) : NewCraftDirectory;
        }

        private static void DefaultPostfix(string __0, bool __result)
        {
            if (InEditor && __result && settingDefault == 0 && setupDepth == 0)
            {
                Directories.Remember(SaveRoot, (int)EditorDriver.editorFacility, __0);
                if (Current) document.ExplicitDirectory = PathPolicy.Full(__0);
            }
        }

        private static void SetupPrefix() { setupDepth++; }
        private static Exception SetupFinalizer(Exception __exception, UICraftSaveFlyoutController __instance)
        {
            try
            {
                // Updating toggles can invoke SetDefaultSaveFolder again. This is still an internal
                // refresh, not a user's explicit Save As/default-directory selection.
                if (InEditor) AccessTools.Method(typeof(UICraftSaveFlyoutController), "UpdateSelectionRadioButtons").Invoke(__instance, null);
            }
            finally { setupDepth--; }
            return __exception;
        }
        private static void ExplicitPrefix() { explicitDepth++; }
        private static Exception ExplicitFinalizer(Exception __exception) { explicitDepth--; return __exception; }

        private static void InstallOrganizer()
        {
            if (!HighLogic.LoadedSceneIsEditor || HighLogic.CurrentGame == null ||
                HighLogic.CurrentGame.Parameters == null || EditorLogic.fetch == null)
                throw new InvalidOperationException("Craft Organizer adapters must not be installed outside a ready editor.");
            Type location = AccessTools.TypeByName("KspCraftOrganizer.FileLocationService");
            if (location == null) { Debug.Log(LogPrefix + "Craft Organizer absent; stock-only mode."); return; }
            organizerListener = AccessTools.TypeByName("KspCraftOrganizer.EditorListenerService");
            Type api = AccessTools.TypeByName("KspCraftOrganizer.KspAlImpl");
            Required(location, "getCraftSaveFilePathForShipName", new[] { typeof(string) }, "OrganizerPathPrefix", null, null);
            Required(organizerListener, "get_currentShipFile", Type.EmptyTypes, "OrganizerCurrentPrefix", null, null);
            Required(organizerListener, "canAutoSaveSomethingToDisk", Type.EmptyTypes, "OrganizerCanWritePrefix", null, null);
            Required(organizerListener, "processOnEditorLoaded", new[] { typeof(ShipConstruct), typeof(CraftBrowserDialog.LoadType) },
                "OrganizerLoadPrefix", null, "OrganizerLoadFinalizer");
            Required(AccessTools.TypeByName("KspCraftOrganizer.CurrentCraftTagsController"), "saveTagsToCraftIfNeeded", new[] { typeof(string), typeof(bool) },
                "OrganizerTagsPrefix", null, null);
            Required(AccessTools.TypeByName("KspCraftOrganizer.DirectoryServices"), "MakeNewHistoryDir", new[] { typeof(EditorFacility) },
                "HistoryPrefix", null, null);
            Required(api, "saveCurrentCraft", Type.EmptyTypes, "OrganizerSavePrefix", null, "WriteFinalizer", "SaveTranspiler");
            Required(organizerListener, "OnSaveButtonInput", Type.EmptyTypes, "OrganizerButtonPrefix", null, "OrganizerButtonFinalizer");
            Required(organizerListener, "CreateCraftBackup", new[] { typeof(ShipConstruct) }, "OrganizerBackupPrefix", null, null);
            Type saveWindow = AccessTools.TypeByName("KspCraftOrganizer.ShouldCurrentCraftBeSavedQuestionWindow");
            Required(saveWindow, "windowGUI", new[] { typeof(int) }, "OrganizerWindowPrefix", null, "OrganizerWindowFinalizer");
            Required(saveWindow, "get_okContinuation", Type.EmptyTypes, null, "OrganizerContinuationPostfix", null);
            Debug.Log(LogPrefix + "Craft Organizer adapters installed: current file, sidecars, backups and direct Save.");
        }

        private static bool OrganizerPathPrefix(string __0, ref string __result)
        {
            if (!Current || SafeName(__0) != SafeName(CurrentTitle)) return true;
            // Imported tags may be read from their original sidecar, but write adapters below
            // prohibit altering that source until an explicit working copy has been saved.
            __result = !document.Working && document.Source != null ? document.Source : Target();
            return false;
        }

        private static bool OrganizerCurrentPrefix(ref string __result)
        {
            // Its load handler first flushes the PREVIOUS craft; let it retain that old path.
            if (!Current || loadDepth != 0) return true;
            __result = Target();
            return false;
        }

        private static bool OrganizerCanWritePrefix(ref bool __result)
        {
            if (!Current || document.Working) return true;
            __result = false; // Do not write tags to imported/backup sources or a same-name existing root file.
            return false;
        }

        private static bool OrganizerTagsPrefix(string __0)
        {
            if (!Current) return true;
            // The KCO load handler can flush dirty tags of the previous working craft
            // after our onEditorStarted handler has already bound the new document.
            if (loadDepth != 0 && PathPolicy.PlayerCraft(__0, SaveRoot) && !PathPolicy.Historical(__0) && File.Exists(__0))
            {
                try { PathPolicy.ValidateDestination(__0, SaveRoot); return true; }
                catch (Exception error) { Error(error); return false; }
            }
            if (!document.Working) return false;
            try { document.Validate(Target(), false); return true; }
            catch (Exception error) { Error(error); return false; }
        }

        private static void OrganizerLoadPrefix(CraftBrowserDialog.LoadType __1, out string __state)
        {
            __state = EditorDriver.filePathToLoad;
            if (Current && (int)__1 == 0 && document.Source != null) EditorDriver.filePathToLoad = document.Source;
        }

        private static Exception OrganizerLoadFinalizer(Exception __exception, string __state)
        {
            EditorDriver.filePathToLoad = __state;
            return __exception;
        }

        private static bool HistoryPrefix(EditorFacility __0, ref string __result)
        {
            if (!Current || (int)__0 != document.Facility) return true;
            string target = Target();
            document.Validate(target, true);
            __result = PathPolicy.HistoryDirectory(target);
            Directory.CreateDirectory(__result);
            return false;
        }

        private static bool OrganizerSavePrefix(out WriteOperation __state)
        {
            __state = null;
            if (!Current) return true;
            // KCO registers NullMethod as ButtonManager's terminal scene delegate;
            // InvokeNextDelegate does NOT eventually invoke the stock Save handler.
            // Replace KCO's direct write with an explicit stock save request here,
            // preserving its confirmation UI and the remaining mod delegate chain.
            if (organizerButton != null)
            {
                AccessTools.Method(typeof(EditorLogic), "saveShip", new[] { typeof(Callback) })
                    .Invoke(EditorLogic.fetch, new object[] { new Callback(delegate {}) });
                return false;
            }
            if (organizerWindow != null) organizerWindow.SaveRequested = true;
            RequireCompatibility();
            string target = Target();
            document.Validate(target, false);
            if (document.NeedsConfirmation(target))
            {
                AskOverwrite(target, Path.GetFileNameWithoutExtension(target), Path.GetDirectoryName(target));
                return false; // A collision is a question, NOT an IOException.
            }
            EditorLogic.fetch.ship.shipName = CurrentTitle;
            EditorLogic.fetch.ship.shipDescription = EditorLogic.fetch.shipDescriptionField.text;
            __state = BeginWrite(target);
            return true;
        }

        private static void OrganizerButtonPrefix(out ButtonScope __state)
        {
            if (organizerButton == null) pendingBackup = null; // discard a cancelled/failed previous button request
            __state = new ButtonScope { Previous = organizerButton, Before = successfulWrites };
            organizerButton = __state;
        }

        private static Exception OrganizerButtonFinalizer(Exception __exception, ButtonScope __state)
        {
            organizerButton = __state.Previous;
            if (__exception != null) pendingBackup = null;
            if (__exception != null) Error(__exception);
            return __exception;
        }

        private static bool OrganizerBackupPrefix(object __instance, ShipConstruct __0)
        {
            if (!Current || organizerButton == null || creatingCommittedBackup || !ReferenceEquals(__0, owner)) return true;
            // An ordinary overwrite/new file can finish synchronously before KCO
            // reaches this backup call. Only saves waiting on confirmation defer it.
            if (successfulWrites > organizerButton.Before) return true;
            // The original handler has already checked KCO's backup settings. Save
            // the request, not a file: cancelled/failed overwrite must create nothing.
            pendingBackup = new BackupRequest { Listener = __instance, Document = document, Ship = owner, Title = CurrentTitle };
            return false;
        }

        private static void CompleteBackupAfterSave(WriteOperation operation)
        {
            BackupRequest backup = pendingBackup;
            if (backup == null || !ReferenceEquals(backup.Document, operation.Document) ||
                !ReferenceEquals(backup.Ship, operation.Ship) || backup.Title != operation.Title) return;
            pendingBackup = null;
            creatingCommittedBackup = true;
            try
            {
                AccessTools.Method(organizerListener, "CreateCraftBackup", new[] { typeof(ShipConstruct) })
                    .Invoke(backup.Listener, new object[] { operation.Ship });
            }
            catch (Exception error)
            {
                Debug.LogError(LogPrefix + "Craft saved successfully, but the requested KCO history backup failed: " + error);
                ScreenMessages.PostScreenMessage("载具已保存，但历史备份生成失败。", 10f, ScreenMessageStyle.UPPER_CENTER);
            }
            finally { creatingCommittedBackup = false; }
        }

        private static void DismissPrefix() { if (saveDepth == 0) pendingBackup = null; }

        private static void OrganizerWindowPrefix(object __instance, out WindowScope __state)
        {
            __state = new WindowScope { Previous = organizerWindow, Window = __instance, Before = successfulWrites };
            organizerWindow = __state;
        }

        private static Exception OrganizerWindowFinalizer(Exception __exception, WindowScope __state)
        {
            organizerWindow = __state.Previous;
            return __exception;
        }

        private static void OrganizerContinuationPostfix(object __instance, ref object __result)
        {
            WindowScope scope = organizerWindow;
            if (scope == null || !ReferenceEquals(scope.Window, __instance) || !scope.SaveRequested) return;
            Delegate original = __result as Delegate;
            if (original == null) return;
            var deferred = new DeferredContinuation { Original = original, Before = scope.Before };
            __result = Delegate.CreateDelegate(original.GetType(), deferred, "Invoke");
        }

        private static void Error(Exception error)
        {
            Debug.LogError(LogPrefix + error);
            if (Time.realtimeSinceStartup - lastErrorTime < 3) return;
            lastErrorTime = Time.realtimeSinceStartup;
            if (HighLogic.LoadedSceneIsEditor)
                ScreenMessages.PostScreenMessage("载具保存未完成：" + error.Message, 10f, ScreenMessageStyle.UPPER_CENTER);
        }
    }
}
