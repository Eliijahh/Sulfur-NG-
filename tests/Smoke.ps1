param(
    [Parameter(Mandatory)][string]$SulfurDir,
    [Parameter(Mandatory)][string]$Plugin
)
$ErrorActionPreference = 'Stop'
$managed = "$SulfurDir\Sulfur_Data\Managed"
$core = "$SulfurDir\BepInEx\core"
$scratch = "$([IO.Path]::GetTempPath())opencode\ngplus-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path "$scratch\config" -Force | Out-Null
try {
    foreach ($file in "$managed\UnityEngine.CoreModule.dll", "$managed\UnityEngine.dll",
                      "$core\Mono.Cecil.dll", "$core\BepInEx.dll") {
        [void][Reflection.Assembly]::LoadFrom($file)
    }
    # Supply the paths normally set by the preloader. Keep all loader writes isolated.
    $init = [BepInEx.Paths].GetMethod('SetExecutablePath', [Reflection.BindingFlags]'Static,Public,NonPublic')
    [void]$init.Invoke($null, @("$SulfurDir\Sulfur.exe", $scratch, $managed, [string[]]@($core)))
    if ([BepInEx.Paths]::ConfigPath -ne "$scratch\config") { throw 'Loader isolation failed.' }
    $resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
    $resolver.AddSearchDirectory($core)
    $resolver.AddSearchDirectory($managed)
    $resolver.AddSearchDirectory((Split-Path $Plugin -Parent))
    $options = [Mono.Cecil.ReaderParameters]::new()
    $options.AssemblyResolver = $resolver
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Plugin, $options)
    $rules = $assembly.MainModule.AssemblyReferences | Where-Object Name -eq 'SulfurNGPlus.Rules'
    if (!$rules -or !$resolver.Resolve($rules).MainModule.GetType('SulfurNGPlus.Rules.Progression')) {
        throw 'Missing rules dependency.'
    }
    $type = $assembly.MainModule.GetType('SulfurNGPlus.Plugin')
    $info = [BepInEx.Bootstrap.Chainloader]::ToPluginInfo($type)
    if ($info.Metadata.GUID -ne 'sulfur.ngplus.core' -or
        $info.Processes.ProcessName -notcontains 'Sulfur.exe' -or
        ($info.Dependencies | Where-Object { $_.Flags -ne 'SoftDependency' })) {
        throw 'Unexpected plugin metadata, process filter or required dependency.'
    }
    Write-Host "BepInEx discovery: $($info.Metadata.GUID) $($info.Metadata.Version)"
    $game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\PerfectRandom.Sulfur.Core.dll")
    $gameplay = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\PerfectRandom.Sulfur.Gameplay.dll")
    $level = 'WorldEnvironmentIds,System.Int32,PerfectRandom.Sulfur.Core.LoadingMode,System.String'
    $targets = @{
        'UI.MenuManager::LaunchGameForSlotRoutine' = 'System.Int32,System.Boolean,System.Nullable`1<PerfectRandom.Sulfur.Core.SulfurSave/Difficulty>,System.Nullable`1<System.Boolean>'
        'SulfurSaveState::.ctor' = 'System.Int32'
        'SulfurSaveState::DeleteSlotData' = 'System.Int32'
        'GameManager::GoToMainMenu' = 'System.Boolean'
        'Input.InputReader::NavigateCancel' = 'UnityEngine.InputSystem.InputAction/CallbackContext'
        'Input.InputReader::CancelMenu' = 'UnityEngine.InputSystem.InputAction/CallbackContext'
        'Input.InputReader::PauseMenu' = 'UnityEngine.InputSystem.InputAction/CallbackContext'
        'GameManager::GoToLevel' = $level
        'GameManager::StartLevelRoutineGraph' = $level
        'GameManager::PlayerDied' = ''
        'GameManager::CompleteLevel' = ''
        'DataStorage.PlayerProgress::SaveResumeState' = 'WorldEnvironmentIds,System.Int32,System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Stats.BuffDefinition>,System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Stats.EntityStatusData>'
        'DataStorage.PlayerProgress::ClearResumeState' = ''
        'AchievementManager::OnCompleteEnvironment' = 'WorldEnvironmentIds,WorldEnvironmentIds'
        'WitchBossController::WitchDeath' = 'PerfectRandom.Sulfur.Core.Units.Unit'
    }
    foreach ($key in $targets.Keys) {
        $class, $method = $key -split '::'
        $target = $game.MainModule.GetType("PerfectRandom.Sulfur.Core.$class")
        if ($class -eq 'AchievementManager') { $target = $game.MainModule.GetType($class) }
        if ($class -eq 'WitchBossController') { $target = $gameplay.MainModule.GetType("PerfectRandom.Sulfur.Gameplay.$class") }
        $found = @($target.Methods | Where-Object {
            $_.Name -ceq $method -and $_.HasBody -and
            ($_.Parameters.ParameterType.FullName -join ',') -ceq $targets[$key]
        })
        if ($found.Count -ne 1) { throw "Missing or ambiguous hook: $key" }
    }
    $witch = $gameplay.MainModule.GetType('PerfectRandom.Sulfur.Gameplay.WitchBossController')
    $field = $witch.Fields | Where-Object Name -eq 'unlocksEnvironment'
    if ($field.FieldType.FullName -ne 'WorldEnvironmentIds') { throw 'Missing Witch checkpoint field.' }
    $manager = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.GameManager')
    function Assert-Sequence($type, $method, [string[]]$names) {
        $body = ($type.Methods | Where-Object Name -eq $method).Body
        $last = -1
        foreach ($name in $names) {
            $matchesFound = @($body.Instructions | Where-Object { $_.Operand.Name -ceq $name })
            if ($matchesFound.Count -ne 1 -or $matchesFound[0].Offset -le $last) {
                throw "Unexpected campaign IL: $($type.Name)::$method at $name"
            }
            $last = $matchesFound[0].Offset
        }
    }
    $startup = $manager.NestedTypes | Where-Object Name -like '<DoStartup>*'
    $completion = $manager.NestedTypes | Where-Object Name -like '<OnCompleteLevelRoutine>*'
    Assert-Sequence $startup MoveNext @('RESUME_ENVIRONMENT','RESUME_LEVEL_INDEX','GoToLevel')
    Assert-Sequence $manager GoToLevel @('ClearResumeState','SwitchLevelRoutine')
    Assert-Sequence $completion MoveNext @('ClearResumeState','set_currentLevelIndex','GetNextEnvironment','OnCompleteEnvironment')
    Assert-Sequence $witch WitchDeath @('unlocksEnvironment','SetEnvironmentReached')
    Write-Host 'PASS: 7 profile/input and 8 campaign hook signatures; 4 campaign IL sequences.'
    $probe = [Reflection.Assembly]::LoadFrom($Plugin).GetType('SulfurNGPlus.GameProbe').GetMethod('Check')
    $report = [Action[string]]{param($message) Write-Host $message}
    $warn = [Action[string]]{param($message) Write-Warning $message}
    if (!$probe.Invoke($null, @($managed, $report, $warn))) { throw 'Installed game probe failed.' }
    $ignore = [Action[string]]{param($message)}
    if ($probe.Invoke($null, @($scratch, $ignore, $ignore))) { throw 'Missing assemblies accepted.' }
    Write-Host 'PASS: game metadata and missing-assembly handling.'
} finally {
    if ($gameplay) { $gameplay.Dispose() }
    if ($game) { $game.Dispose() }
    if ($assembly) { $assembly.Dispose() }
    if ($resolver) { $resolver.Dispose() }
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
