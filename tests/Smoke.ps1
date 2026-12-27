param(
    [Parameter(Mandatory)][string]$SulfurDir,
    [Parameter(Mandatory)][string]$Plugin,
    [string]$Pack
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
    $frameworkDir = "$SulfurDir\BepInEx\plugins\NpcFramework"
    $resolver.AddSearchDirectory($frameworkDir)
    $adapter = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path (Split-Path $Plugin -Parent) 'SulfurNGPlus.Npc.dll'), $options)
    $npc = [BepInEx.Bootstrap.Chainloader]::ToPluginInfo($adapter.MainModule.GetType('SulfurNGPlus.Npc.NpcPlugin'))
    $hard = @($npc.Dependencies | Where-Object Flags -eq 'HardDependency')
    if ($npc.Metadata.GUID -ne 'sulfur.ngplus.npc' -or $npc.Metadata.Version -ne $info.Metadata.Version -or
        $hard.DependencyGUID -notcontains 'sulfur.ngplus.core' -or $hard.DependencyGUID -notcontains 'chillvibes.sulfur.npcframework' -or
        ($assembly.MainModule.AssemblyReferences.Name -contains 'NpcFramework')) { throw 'NPC dependency check failed.' }
    $framework = [Reflection.Assembly]::LoadFrom("$frameworkDir\NpcFramework.dll")
    $loader = $framework.GetType('ChillVibes.Sulfur.Framework.CharacterLoader')
    $reader = $loader.GetMethod('Read', [Reflection.BindingFlags]'Static,Public,NonPublic')
    if (!$Pack) { $Pack = Join-Path (Split-Path $PSScriptRoot -Parent) 'content\Penitent' }
    $Pack = (Resolve-Path -LiteralPath $Pack).Path
    $manifest = $reader.Invoke($null, @("$Pack\character.json"))
    if ($manifest.id -cne 'sulfur.ngplus.penitent' -or $manifest.service -cne 'sulfur.ngplus.penance' -or
        $manifest.standard.Count -ne 3 -or $manifest.christmas.Count -ne 3) { throw 'Invalid Penitent pack.' }
    Add-Type -AssemblyName System.Drawing
    foreach ($png in $manifest.sprite, $manifest.serviceIcon) {
        $bitmap = [Drawing.Bitmap]::new("$Pack\$png")
        try {
            if ($bitmap.GetPixel(0,0).A -ne 0 -or $bitmap.GetPixel($bitmap.Width/2,$bitmap.Height/2).A -eq 0) {
                throw "Invalid sprite alpha: $png"
            }
        } finally { $bitmap.Dispose() }
    }
    Write-Host "PASS: $($npc.Metadata.GUID) $($npc.Metadata.Version), framework manifest reader and both PNGs."
    $game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\PerfectRandom.Sulfur.Core.dll")
    $gameplay = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\PerfectRandom.Sulfur.Gameplay.dll")
    $levelAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\PerfectRandom.Sulfur.LevelGeneration.dll")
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
        'Units.Unit::Spawn' = ''
        'Units.Unit::ReceiveDamage' = 'System.Single,PerfectRandom.Sulfur.Core.Units.DamageSourceData,PerfectRandom.Sulfur.Core.Hitmesh/Data,System.Nullable`1<UnityEngine.Vector3>'
        'Units.Npc::SetUnitSpeed' = 'System.Single'
        'Units.Npc::StartAttackCooldown' = ''
        'Stats.EntityStats::ModifyStatus' = 'PerfectRandom.Sulfur.Core.Stats.EntityAttribute,System.Single,System.Boolean'
        'Items.LootManager::SpawnLootFromKillOrDestroy' = 'UnityEngine.Vector3,PerfectRandom.Sulfur.Core.LevelGeneration.Room,System.Nullable`1<System.Int32>,System.Boolean,System.Boolean,System.Boolean'
        'Items.LootManager::SpawnCoinsDelayed' = 'System.Int32,UnityEngine.Vector3,PerfectRandom.Sulfur.Core.LevelGeneration.Room,System.Single'
        'Items.LootManager::SelectItemsFromTable' = 'PerfectRandom.Sulfur.Core.Items.LootTable'
        'Items.InventoryItem::AddExperience' = 'System.Single'
        'DevTools.DevToolsManager::AddExperienceToCurrentWeapon' = ''
        'InteractionManager::SpawnPickup' = 'UnityEngine.Vector3,System.Boolean,PerfectRandom.Sulfur.Core.Items.ItemDefinition,PerfectRandom.Sulfur.Core.LevelGeneration.Room,PerfectRandom.Sulfur.Core.Items.InventoryData,PerfectRandom.Sulfur.Core.World.Container,System.Single'
        'Pickup::SetupAndSpawn' = 'UnityEngine.Vector3,System.Boolean,PerfectRandom.Sulfur.Core.Items.ItemDefinition,PerfectRandom.Sulfur.Core.LevelGeneration.Room,PerfectRandom.Sulfur.Core.Items.InventoryData,PerfectRandom.Sulfur.Core.World.Container,System.Single'
        'InteractionManager::ExecutePickup' = 'PerfectRandom.Sulfur.Core.Pickup'
        'Items.InventoryItem::Setup' = 'UnityEngine.Vector2,PerfectRandom.Sulfur.Core.Items.ItemDefinition,PerfectRandom.Sulfur.Core.Items.ItemGrid,System.Int32,System.Int32,PerfectRandom.Sulfur.Core.Items.InventoryData,System.Boolean'
        'Items.InventoryItem::SetupStats' = 'PerfectRandom.Sulfur.Core.Items.InventoryData'
        'Items.InventoryItem::DropFromPlayer' = ''
        'Items.InventoryItem::GetSerialized' = ''
        'Items.InventoryItem::ChangeWeaponCaliber' = 'PerfectRandom.Sulfur.Core.CaliberTypes'
        'Items.InventoryItem::GetRankLevelProgress' = ''
        'Items.InventoryItem::GetRankLevelProgressNormalized' = ''
        'Items.InventoryItem::get_IsMaxRank' = ''
        'Stats.ItemStats::SetBaseAttributes' = 'PerfectRandom.Sulfur.Core.Items.InventoryItem'
        'UI.ItemDescription.ItemDescription::Setup' = 'PerfectRandom.Sulfur.Core.Items.InventoryItem'
        'Items.LootManager::SpawnLootFrom' = 'PerfectRandom.Sulfur.Core.Items.LootTable,UnityEngine.Vector3,PerfectRandom.Sulfur.Core.LevelGeneration.Room'
        'FileAccess_PC::WriteToDisk' = 'System.String,PerfectRandom.Sulfur.Core.SulfurSaveState,System.Action`1<PerfectRandom.Sulfur.Core.SaveResults>'
        'SulfurSaveState::ReadFromDisk' = 'System.Int32,System.Boolean'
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
    $npc = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.Units.Npc')
    $npcDamage = @(($npc.Methods | Where-Object { $_.Name -eq 'ReceiveDamage' -and $_.Parameters.Count -eq 4 -and $_.IsVirtual }).Body.Instructions |
        Where-Object { $_.Operand.Name -eq 'ReceiveDamage' -and $_.Operand.DeclaringType.FullName -eq 'PerfectRandom.Sulfur.Core.Units.Unit' })
    if ($npcDamage.Count -ne 1) { throw 'Npc damage override does not forward to Unit.ReceiveDamage exactly once.' }
    Assert-Sequence $npc StartAttackCooldown @('attackCooldown','nextAttackTime')
    $startNode = $levelAsm.MainModule.GetType('LevelGeneration.SpawnEnemiesNode')
    $densityIter = $startNode.NestedTypes | Where-Object Name -like '<Execute>d__*' | Select-Object -First 1
    $density = @(($densityIter.Methods | Where-Object Name -eq 'MoveNext').Body.Instructions)
    $densityHits = 0
    for ($i = 5; $i + 1 -lt $density.Count; $i++) {
        if ($density[$i].OpCode.Name -eq 'mul' -and
            $density[$i - 5].OpCode.Name -eq 'ldarg.0' -and
            $density[$i - 4].OpCode.Name -eq 'ldfld' -and $density[$i - 4].Operand.Name -eq '<validRooms>5__2' -and
            $density[$i - 3].OpCode.Name -eq 'conv.r4' -and
            $density[$i - 2].OpCode.Name -eq 'ldloc.1' -and
            $density[$i - 1].OpCode.Name -eq 'ldfld' -and $density[$i - 1].Operand.Name -eq 'packDensity' -and
            $density[$i + 1].OpCode.Name -eq 'call' -and $density[$i + 1].Operand.Name -eq 'CeilToInt' -and
            $density[$i + 1].Operand.DeclaringType.FullName -eq 'UnityEngine.Mathf') { $densityHits++ }
    }
    if ($densityHits -ne 1) { throw "Expected one density product before CeilToInt; found $densityHits." }
    $mutateType = $levelAsm.MainModule.GetType('LevelGeneration.FinalizeAndMutateUnitsNode')
    $mutate = @($mutateType.Methods | Where-Object {
        $_.Name -eq 'MutateEnemies' -and
        ($_.Parameters.ParameterType.FullName -join ',') -ceq 'LevelGeneration.LevelGenerationContext,Unity.Mathematics.Random&,System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Units.Unit>,System.Single'
    })
    if ($mutate.Count -ne 1 -or !$mutate[0].IsStatic) { throw 'Missing native MutateEnemies batch hook.' }
    $quota = @($mutate[0].Body.Instructions | Select-Object -Skip 2 -First 6 | ForEach-Object { $_.OpCode.Name })
    if (($quota -join ',') -ne 'ldarg.2,callvirt,conv.r4,ldarg.3,mul,conv.i4') { throw 'Unexpected native mutation quota sequence.' }
    $loot = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.Items.LootManager')
    $six = @($loot.Methods | Where-Object { $_.Name -eq 'SpawnLootFromKillOrDestroy' -and $_.Parameters.Count -eq 6 })[0]
    $li = @($six.Body.Instructions)
    $rollHits = 0
    for ($i = 0; $i + 8 -lt $li.Count; $i++) {
        if ($li[$i].OpCode.Name -eq 'stloc.3' -and
            $li[$i + 1].OpCode.Name -eq 'ldc.r4' -and $li[$i + 1].Operand -eq 0 -and
            $li[$i + 2].OpCode.Name -eq 'ldc.r4' -and $li[$i + 2].Operand -eq 1 -and
            $li[$i + 3].OpCode.Name -eq 'call' -and $li[$i + 3].Operand.Name -eq 'Range' -and
            $li[$i + 3].Operand.DeclaringType.FullName -eq 'UnityEngine.Random' -and
            ($li[$i + 3].Operand.Parameters.ParameterType.FullName -join ',') -eq 'System.Single,System.Single' -and
            $li[$i + 4].OpCode.Name -eq 'stloc.s' -and $li[$i + 4].Operand.Index -eq 4 -and
            $li[$i + 5].OpCode.Name -eq 'ldloc.s' -and $li[$i + 5].Operand.Index -eq 4 -and
            $li[$i + 6].OpCode.Name -eq 'ldloc.3' -and $li[$i + 7].OpCode.Name -eq 'clt' -and
            $li[$i + 8].OpCode.Name -eq 'stloc.s' -and $li[$i + 8].Operand.Index -eq 5) { $rollHits++ }
    }
    if ($rollHits -ne 1) { throw "Expected one main loot chance roll; found $rollHits." }
    foreach ($privateHook in @(
        @('GetCombinedTable', 'System.Boolean'),
        @('GetLootTypeDecision', 'System.Boolean'),
        @('SetDropOnCooldown', 'PerfectRandom.Sulfur.Core.Items.ItemType'),
        @('SetCooldownsOnLeaveChurch', ''),
        @('GetBreakableLootTable', ''),
        @('SpawnSelectedItems', 'System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Items.ItemDefinition>,UnityEngine.Vector3,PerfectRandom.Sulfur.Core.LevelGeneration.Room,System.Boolean')
    )) {
        $matchesPrivate = @($loot.Methods | Where-Object {
            $_.HasBody -and $_.Name -eq $privateHook[0] -and
            ($_.Parameters.ParameterType.FullName -join ',') -ceq $privateHook[1]
        })
        if ($matchesPrivate.Count -ne 1) { throw "Missing private reward helper: $($privateHook[0])" }
    }
    $timers = @($loot.Fields | Where-Object { $_.Name -eq 'dropCooldowns' -and $_.FieldType.FullName -eq 'System.Single[]' })
    if ($timers.Count -ne 1) { throw 'Missing loot cooldown array.' }
    $decision = ($loot.Methods | Where-Object Name -eq 'GetLootTypeDecision').Body.Instructions
    $draws = @($decision | Where-Object {
        $_.Operand.Name -eq 'Range' -and $_.Operand.DeclaringType.FullName -eq 'UnityEngine.Random' -and
        $_.Operand.ReturnType.FullName -eq 'System.Int32' -and $_.Previous.Operand.Name -eq 'get_Count' -and
        $_.Previous.Operand.DeclaringType.FullName -eq 'System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Items.ItemType>'
    })
    if ($draws.Count -ne 1) { throw 'Expected one loot category list draw.' }
    Write-Host 'PASS: bonus loot draw, scroll table path and cooldown hooks.'
    $select = @($loot.Methods | Where-Object { $_.Name -eq 'SelectItemsFromTable' -and $_.Parameters.Count -eq 1 })[0]
    $si = @($select.Body.Instructions)
    $ticketHits = 0
    for ($i = 2; $i + 1 -lt $si.Count; $i++) {
        if ($si[$i - 2].OpCode.Name -eq 'ldc.i4.0' -and $si[$i - 1].OpCode.Name -eq 'ldloc.3' -and
            $si[$i].OpCode.Name -eq 'call' -and $si[$i].Operand.Name -eq 'Range' -and
            $si[$i].Operand.DeclaringType.FullName -eq 'UnityEngine.Random' -and
            ($si[$i].Operand.Parameters.ParameterType.FullName -join ',') -eq 'System.Int32,System.Int32' -and
            $si[$i + 1].OpCode.Name -eq 'stloc.s' -and $si[$i + 1].Operand.Index -eq 5) { $ticketHits++ }
    }
    if ($ticketHits -ne 1) { throw "Expected one initial rare-loot weighted ticket; found $ticketHits." }
    $weapon = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.Weapons.Weapon')
    $xpCalls = @(($weapon.Methods | Where-Object Name -eq 'AddExperience').Body.Instructions | Where-Object {
        $_.Operand.Name -eq 'AddExperience' -and $_.Operand.DeclaringType.FullName -eq 'PerfectRandom.Sulfur.Core.Items.InventoryItem' })
    if ($xpCalls.Count -ne 1) { throw 'Weapon.AddExperience must forward once to InventoryItem.AddExperience.' }
    $dev = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.DevTools.DevToolsManager')
    $devCalls = @(($dev.Methods | Where-Object Name -eq 'AddExperienceToCurrentWeapon').Body.Instructions | Where-Object {
        $_.Operand.Name -eq 'AddExperience' -and $_.Operand.DeclaringType.FullName -eq 'PerfectRandom.Sulfur.Core.Items.InventoryItem' })
    if ($devCalls.Count -ne 1) { throw 'DevTools XP path changed; synthetic XP exclusion would be incomplete.' }
    $description = $game.MainModule.GetType('PerfectRandom.Sulfur.Core.UI.ItemDescription.ItemDescription')
    foreach ($fieldName in 'titleTextFull','titleTextShort','flavorText') {
        if (!($description.Fields | Where-Object Name -eq $fieldName)) { throw "Missing ItemDescription field: $fieldName" }
    }
    if (!($game.MainModule.GetType('PerfectRandom.Sulfur.Core.ItemDescriptionText').Fields | Where-Object Name -eq 'textComp')) {
        throw 'Missing ItemDescriptionText.textComp.'
    }
    if (!($game.MainModule.GetType('PerfectRandom.Sulfur.Core.Pickup').Fields | Where-Object Name -eq 'itemText')) {
        throw 'Missing Pickup.itemText.'
    }
    Write-Host 'PASS: 7 profile/input, 8 campaign, 5 combat, 5 reward and 16 weapon hook signatures; 8 IL sequences; weapon label fields.'
    $probe = [Reflection.Assembly]::LoadFrom($Plugin).GetType('SulfurNGPlus.GameProbe').GetMethod('Check')
    $report = [Action[string]]{param($message) Write-Host $message}
    $warn = [Action[string]]{param($message) Write-Warning $message}
    if (!$probe.Invoke($null, @($managed, $report, $warn))) { throw 'Installed game probe failed.' }
    $ignore = [Action[string]]{param($message)}
    if ($probe.Invoke($null, @($scratch, $ignore, $ignore))) { throw 'Missing assemblies accepted.' }
    Write-Host 'PASS: game metadata and missing-assembly handling.'
} finally {
    if ($adapter) { $adapter.Dispose() }
    if ($levelAsm) { $levelAsm.Dispose() }
    if ($gameplay) { $gameplay.Dispose() }
    if ($game) { $game.Dispose() }
    if ($assembly) { $assembly.Dispose() }
    if ($resolver) { $resolver.Dispose() }
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
