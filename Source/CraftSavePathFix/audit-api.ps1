$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
Add-Type -Path (Join-Path $taskRoot 'KSP_x64_Data/Managed/Mono.Cecil.dll')
$taskGame = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $taskRoot 'KSP_x64_Data/Managed/Assembly-CSharp.dll'))
$taskOrganizer = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $taskRoot 'GameData/KspCraftOrganizer/Plugins/KspCraftOrganizerPlugin.dll'))
$taskCount = 0
function Require-CraftMethod($assembly, [string]$typeName, [string]$name, [string[]]$parameters) {
    $taskType = @($assembly.MainModule.Types | Where-Object {$_.FullName -eq $typeName})
    if($taskType.Count -ne 1) {throw "Missing/ambiguous type $typeName"}
    $taskMatches = @($taskType[0].Methods | Where-Object {
        $_.Name -eq $name -and (($_.Parameters | ForEach-Object {$_.ParameterType.FullName}) -join '|') -eq ($parameters -join '|')
    })
    if($taskMatches.Count -ne 1) {throw "Missing/ambiguous API $typeName::$name($parameters)"}
    $script:taskCount++
    return $taskMatches[0]
}
$taskSpecs = @(
    @('EditorLogic','ShipToLoadSelected',@('System.String','KSP.UI.Screens.CraftBrowserDialog/LoadType')),
    @('EditorLogic','ShipToLoadSelected',@('ConfigNode','KSP.UI.Screens.CraftBrowserDialog/LoadType')),
    @('EditorLogic','StartEditor',@('System.Boolean')),
    @('EditorLogic','OnNewShipConfirm',@()),
    @('EditorLogic','saveShip',@('Callback')),
    @('EditorLogic','onSaveConfirm',@()),
    @('EditorLogic','onSaveConfirmDismiss',@()),
    @('EditorLogic','SetLastSanitizedSaveName',@()),
    @('ShipConstruction','GetSavePath',@('System.String')),
    @('ShipConstruction','SaveShipToPath',@('System.String','System.String')),
    @('ShipConstruction','GetPlayerCraftThumbnailName',@('System.String','System.String')),
    @('EditorDriver','SetDefaultSaveFolder',@('System.String')),
    @('EditorDriver','get_DefaultCraftSavePath',@()),
    @('KSP.UI.UICraftSaveFlyoutController','SetupSaveFolderChoices',@()),
    @('KSP.UI.UICraftSaveFlyoutController','UpdateSelectionRadioButtons',@()),
    @('KSP.UI.Screens.EditorSaveFolderItem','SaveCraft',@()),
    @('KSP.UI.Screens.CraftBrowserDialog','pipeSelectedItem',@('KSP.UI.Screens.CraftEntry','KSP.UI.Screens.CraftBrowserDialog/LoadType'))
)
foreach($taskSpec in $taskSpecs) { $null = Require-CraftMethod $taskGame $taskSpec[0] $taskSpec[1] $taskSpec[2] }
foreach($taskField in @('vesselNameAtLastSave','vesselNameAtLastSave_Sanitized','undoIndexAtLastSave','undoLevel')) {
    if(!($taskGame.MainModule.Types | Where-Object {$_.Name -eq 'EditorLogic'}).Fields.Where({$_.Name -eq $taskField})) {throw "Missing field $taskField"}
    $taskCount++
}
$taskBrowser = $taskGame.MainModule.Types | Where-Object {$_.FullName -eq 'KSP.UI.Screens.CraftBrowserDialog'}
$taskClosures = @($taskBrowser.NestedTypes | Where-Object {
    $_.Fields.Where({$_.Name -eq 'sItem'}).Count -gt 0 -and $_.Methods.Where({$_.Name -eq '<pipeSelectedItem>b__0'}).Count -gt 0
})
if($taskClosures.Count -ne 1 -or $taskClosures[0].Methods.Where({$_.Name -eq '<pipeSelectedItem>b__1'}).Count -ne 1) {
    throw 'Upgrade pipeline callback does not match captured-source adapter.'
}
$taskCount++
$taskOrgSpecs = @(
    @('KspCraftOrganizer.FileLocationService','getCraftSaveFilePathForShipName',@('System.String')),
    @('KspCraftOrganizer.EditorListenerService','get_currentShipFile',@()),
    @('KspCraftOrganizer.EditorListenerService','canAutoSaveSomethingToDisk',@()),
    @('KspCraftOrganizer.EditorListenerService','processOnEditorLoaded',@('ShipConstruct','KSP.UI.Screens.CraftBrowserDialog/LoadType')),
    @('KspCraftOrganizer.CurrentCraftTagsController','saveTagsToCraftIfNeeded',@('System.String','System.Boolean')),
    @('KspCraftOrganizer.DirectoryServices','MakeNewHistoryDir',@('EditorFacility')),
    @('KspCraftOrganizer.KspAlImpl','saveCurrentCraft',@()),
    @('KspCraftOrganizer.EditorListenerService','OnSaveButtonInput',@()),
    @('KspCraftOrganizer.EditorListenerService','CreateCraftBackup',@('ShipConstruct')),
    @('KspCraftOrganizer.ShouldCurrentCraftBeSavedQuestionWindow','windowGUI',@('System.Int32')),
    @('KspCraftOrganizer.ShouldCurrentCraftBeSavedQuestionWindow','get_okContinuation',@())
)
foreach($taskSpec in $taskOrgSpecs) { $null = Require-CraftMethod $taskOrganizer $taskSpec[0] $taskSpec[1] $taskSpec[2] }
# KCO owns the actual save; its ButtonManager terminal delegate is empty. The
# integration fixture must never assume InvokeNextDelegate calls stock Save.
$taskOrgStart = Require-CraftMethod $taskOrganizer 'KspCraftOrganizer.EditorListenerService' 'start' @()
$taskOrgNull = Require-CraftMethod $taskOrganizer 'KspCraftOrganizer.EditorListenerService' 'NullMethod' @()
$taskInit = @($taskOrgStart.Body.Instructions | Where-Object {
    $_.Operand -and $_.Operand.ToString() -eq 'System.Void ButtonManager.BtnManager::InitializeListener(UnityEngine.UI.Button,UnityEngine.Events.UnityAction,System.String)'
})
if($taskInit.Count -ne 1) {throw 'KCO ButtonManager initialization shape changed.'}
$taskNullDelegate = $taskInit[0].Previous.Previous.Previous
if($taskNullDelegate.OpCode.Name -ne 'ldftn' -or $taskNullDelegate.Operand.FullName -ne $taskOrgNull.FullName -or
    @($taskOrgNull.Body.Instructions | Where-Object {$_.OpCode.Name -ne 'nop'}).Count -ne 1 -or
    $taskOrgNull.Body.Instructions[-1].OpCode.Name -ne 'ret') {
    throw 'KCO terminal delegate no longer matches the empty callback in the integration fixture.'
}
$taskCount++
foreach($taskWriter in @(
    (Require-CraftMethod $taskGame 'ShipConstruction' 'SaveShipToPath' @('System.String','System.String')),
    (Require-CraftMethod $taskOrganizer 'KspCraftOrganizer.KspAlImpl' 'saveCurrentCraft' @())
)) {
    $taskCalls = @($taskWriter.Body.Instructions | Where-Object {$_.Operand -and $_.Operand.ToString() -eq 'System.Boolean ConfigNode::Save(System.String)'})
    if($taskCalls.Count -ne 1) {throw "Unsafe transpiler shape for $($taskWriter.FullName): expected exactly one Save(string)."}
    $taskCount++
}
$taskPlugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $taskRoot 'BuildArtifacts/CraftSavePathFix/CraftSavePathFix.dll'))
$taskPluginType = $taskPlugin.MainModule.Types | Where-Object {$_.FullName -eq 'ArmorOverhaul.CraftPaths.CraftSavePathFix'}
$taskAwake = $taskPluginType.Methods | Where-Object {$_.Name -eq 'Awake'}
$taskLate = $taskPluginType.Methods | Where-Object {$_.Name -eq 'LateUpdate'}
if(!($taskAwake.Body.Instructions | Where-Object {$_.Operand -and $_.Operand.ToString() -match 'UnityEngine.Object::DontDestroyOnLoad'})) {
    throw 'Regression: compiled bootstrap does not survive scene unload.'
}
$taskCount++
if($taskAwake.Body.Instructions | Where-Object {$_.Operand -and $_.Operand.ToString() -match 'CraftSavePathFix::InstallOrganizer'}) {
    throw 'Regression: compiled Awake initializes Craft Organizer too early.'
}
$taskCount++
if(!($taskLate.Body.Instructions | Where-Object {$_.Operand -and $_.Operand.ToString() -match 'CraftSavePathFix::InstallOrganizer'})) {
    throw 'Deferred editor compatibility installation is missing.'
}
$taskCount++
$taskOrgSaveHook = $taskPluginType.Methods | Where-Object {$_.Name -eq 'OrganizerSavePrefix'}
if(!($taskOrgSaveHook.Body.Instructions | Where-Object {$_.OpCode.Name -eq 'ldstr' -and $_.Operand -eq 'saveShip'}) -or
    !($taskOrgSaveHook.Body.Instructions | Where-Object {$_.Operand -and $_.Operand.ToString() -match 'System.Reflection.MethodBase::Invoke'})) {
    throw 'KCO button save replacement does not explicitly invoke the stock save request.'
}
$taskCount++
if($taskPlugin.Name.Version.ToString() -ne '0.1.4.0') {throw 'Unexpected deployed assembly version.'}
$taskCount++
Write-Output "PASS: $taskCount installed-game API/IL checks (KSP executable not run)."
