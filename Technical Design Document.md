# SULFUR NG+ — Technical Design Document

**Scope:** Architecture, integration requirements and evidence from game assembly inspection. See [Development status](Development%20Status.md) for the roadmap, implementation history, installed builds and verification results.

**Specification:** [Functional Design Document](Functional%20Design%20Document.txt) (FDD). Its five sections define the balance values and player-facing rules. Store those values once in `Rules` and test against the FDD. The choices labelled **proposed** below fill implementation gaps and can change independently of the agreed balance.

## 1. Environment and build

Inspected `C:\Program Files (x86)\Steam\steamapps\common\SULFUR` (`SulfurDir` below). Evidence: BepInEx startup log and configs, local NPC Framework documentation/source, and managed assembly metadata and IL read with the installed Mono.Cecil. Method names below refer to this build. A verified method signature does not guarantee it covers every gameplay path.

| Component | Observed | Implication |
|---|---|---|
| Runtime | Windows x64, Unity `6000.3.22.1864302`, Mono, CLR `4.0.30319.42000` | BepInEx Mono plugin, C#, `net472` matching the installed framework sample |
| Loader | `BepInEx 5.4.23.5`, `BepInEx/core/0Harmony.dll` | `BaseUnityPlugin`, HarmonyLib; resolve overloads explicitly |
| Game | `Sulfur_Data/Managed/PerfectRandom.Sulfur.{Core,Gameplay,LevelGeneration}.dll` | Main targets are in these assemblies; `Assembly-CSharp.dll` is insufficient |
| NPC Framework | `NpcFramework.dll` reports `chillvibes.sulfur.npcframework` 0.7.4, API 1 | The inspected startup log predates installation. No evidence of a load failure. Verify a fresh launch; the local guide calls the external service API experimental. |
| Toolchain | SDK-style `net472` projects | Use a .NET SDK with .NET Framework 4.7.2 reference assemblies available locally or via NuGet. |

Record assembly fingerprints in diagnostic logs. SHA-256 prefixes for this review: Core `25B1AF485FB96C8F`, Gameplay `E33C92D8820C911B`, LevelGeneration `B63C966C4E617891`, NPC Framework `F4DF2FA75A4C667C`. On version drift, check the actual signatures and transpiler patterns before enabling features.

### Proposed project and deploy layout

| Project | Responsibility | Deployed artifact |
|---|---|---|
| `src/SulfurNGPlus.Rules` | Pure C# calculations, progression state machine, enhancement-tier distribution, validation; no Unity dependency | `SulfurNGPlus.Rules.dll` |
| `src/SulfurNGPlus` | Plugin `sulfur.ngplus.core`, game adapters, Harmony patches, state storage, Church panel model | `SulfurNGPlus.dll` |
| `src/SulfurNGPlus.Npc` | Plugin `sulfur.ngplus.npc`, hard dependencies on core and NPC Framework; service registration and panel | `SulfurNGPlus.Npc.dll` |
| `content/Penitent` | Proposed original character pack: manifest, artwork, service icon, placement | `BepInEx/plugins/NpcFramework/Characters/Penitent/` |
| `tests/` | Rules tests, save fixtures, local assembly compatibility checks | Development only |

Place the three plugin DLLs under `BepInEx/plugins/SulfurNGPlus/`. Keep the core free of framework type references so it can restore existing equipment even when the NPC plugin fails. Do not distribute the game's DLLs, the framework, or BepInEx.

Use SDK-style projects with `-p:SulfurDir="..."`; validate paths at build time. Reference `BepInEx.dll` and `0Harmony.dll` from `BepInEx/core`, the game assemblies above, `UnityEngine`, `UnityEngine.CoreModule`, `UnityEngine.IMGUIModule`, `Unity.TextMeshPro`, `Newtonsoft.Json` and other referenced modules as required from `Sulfur_Data/Managed`. Only the NPC project references `BepInEx/plugins/NpcFramework/NpcFramework.dll`. Set external references `Private=false`. Local template: `Modders/Examples/ScriptedCounter/CounterPlugin.csproj`.

Run automated tests and isolated BepInEx discovery before staging a release. Deploy only with the game closed. See the [Testing Guide](Testing%20Guide.txt) for build and installation procedures.

## 2. Runtime architecture

`Plugin.Awake` validates dependencies and rules, resolves patch targets, then registers patch groups with distinct Harmony owner IDs. Cache reflection results. Log compatibility once; avoid reflection, file I/O and repeated logging in damage, movement and GUI loops. On shutdown dispose registrations, clear session references and unpatch only owned patches.

| Service | Owns |
|---|---|
| `SlotSession` / `StateStore` | Active save identity, validated state, durable writes and recovery |
| `ProgressionService` | First clear detection, eligible areas, clear set and tier changes |
| `ExpeditionContext` | Immutable settings captured at departure, current area, run eligibility |
| `CombatPatches` / `SpawnPatches` | Hostile classification, stat changes, spawn generation and healing |
| `LootPatches` / `EnhancementService` | Drop provenance, passive bonuses, one enhancement roll per eligible new weapon |
| `WeaponBindingStore` / `WeaponPatches` | Runtime weapon identity, serialization, derived stats, ranks and tooltip |
| `ChurchPanelModel` | Editable draft, preview, validation and commit |

Separate **expedition effects** from **persistent weapon properties**. Only apply expedition effects in eligible campaign environments with an active snapshot. At zero Sin, bypass all bonus/enhancement RNG, including any draws that might change vanilla randomness. Previously rolled equipment keeps its enhancement tier and suffix in the Church and at lower Sin. Exclude Endless from new rolls, progression, enemy changes and passive bonuses; verify existing equipment can be carried through safely.

**Failure policy:** If a required hook is missing, prevent selecting affected ranks and show the reason. Block a new NG+ activation if the current configuration cannot be applied or rewards cannot be persisted. Never award Sin for an inactive penalty. Continue loading known weapon records where safe. A failed patch group must not leave a partially installed transpiler set.

## 3. Save lifecycle and progression

### Verified paths and proposed hooks

| Signal | Implementation |
|---|---|
| Active slot | Bind to `SulfurSaveState.active` and its `slotIndex` after successful load, before inventory reconstruction. `ReadFromDisk(int,bool)` returns an enumerator; a factory postfix alone is too early. Ignore save-menu previews. Clear caches on slot changes, deletion and return to menu. |
| Existing completed save | Use the game's `SulfurSaveState.GetGameProgress(WorldEnvironmentList) >= 1f` as the initial candidate. `SaveSlotCard` uses this threshold for retroactive completion achievements. The calculation consults `CHECKPOINTS`, including the reach key for `EndlessMode`. Resolve the live environment list and test completed, looped and incomplete slots. Never use a global Steam achievement to unlock every save. |
| First Witch kill | `PerfectRandom.Sulfur.Gameplay.WitchBossController.WitchDeath(Unit)` calls `PlayerProgress.SetEnvironmentReached(unlocksEnvironment)`. Observe the completed call in the campaign and verify the resulting checkpoint. Initialize tier 1 with zero ranks, empty clears. Do not credit this kill toward NG+1. Do not require the checkpoint to be newly set for subsequent kills. |
| Departure | Capture validated settings before campaign generation via `GameManager.GoToLevel(WorldEnvironmentIds,int,LoadingMode,string)` and verify coverage at `StartLevelRoutineGraph`. Handle resumed runs separately. Filter `GameManager.IsEndless`, Church, tutorial, debug and challenge scenes. |
| Area clear | `GameManager.CompleteLevel()` runs for individual stages. Its `OnCompleteLevelRoutine` calls `AchievementManager.OnCompleteEnvironment(WorldEnvironmentIds,WorldEnvironmentIds)` after the last level, passing current then next environment. Observe this call, credit the **outgoing** area, and verify routes that bypass it. Do not grant achievements or infer a clear from destination arrival. |
| Final area | Credit the campaign Witch through `WitchDeath` after validating the live encounter. Deduplicate with the ordinary environment event. Check that neither spawned phases nor the Endless helper count. |
| Extraction/death | Invalidate the active attempt on return, death or abandonment. `GoToChurchHub`, `GoToCarHub` and `GoToMainMenu` are cleanup candidates. A transition or extraction alone never grants a clear. Preserve earlier completed areas. |

### Area mapping

Use canonical IDs and an explicit route map, never enum ordinals. The installed `WorldEnvironmentIds` contains the following **candidate** mapping. Verify it against actual transitions and released `WorldEnvironmentList` metadata before freezing the checklist.

| Logical areas | Game IDs |
|---|---|
| Caves, Town, Sewers | `Act_01_Caves`, `Act_01_Shanty`, `Act_01_Sewers` |
| Hedge Maze, Dungeon, Castle | `Act_01_Hedgemaze`, `Act_01_Dungeon`, `Act_01_Castle` |
| Forest, Fortress | `Act_02_Forest`, `Act_02_Fortress` |
| Desert, final Witch encounter | `Act_03_Desert`, `Act_03_EndChurch` |

Trace `Act_01_HedgemazeFromChurch` as a potential alias. Check `Act_02_Bridge`, `Act_03_Canyon` and `CrumpetsHill_*` for separately clearable areas versus connectors or optional content. Do not make an unreachable environment mandatory. Verify direct exits and bossless routes; if the ordinary event is absent, add a specific validated exit hook. Record departure, stage, source/destination and completion events on a test run.

### State transitions

Bind each expedition token to its slot generation. Require the active token for clear and end events. Accept Witch death evidence only in the final encounter. Reject invalid resume data without starting a new creditable attempt. The area mapping remains provisional.

1. `tier=0` is locked; otherwise `cap=5*tier`, tier range 1–8. Verify all nine rank bounds and compute `sin=sum(rank*cost)`; reject over-cap drafts. Never trust a serialized total.
2. On departure snapshot `{slotGeneration, attemptId, tier, ranks, sin}`. Reuse through linked areas. A resumed expedition must match the saved snapshot and vanilla `RESUME_ENVIRONMENT`/`RESUME_LEVEL_INDEX`; if uncertain, withhold progression and report why.
3. Credit only a confirmed campaign clear with matching slot, attempt and tier, and `snapshot.sin == 5 * snapshot.tier`. Add the canonical ID to a set. Duplicate events, lower Sin, extraction and death cannot advance the set.
4. When every required ID is present, advance **one** tier and clear the checklist in one transaction. Keep the old rank selection. Do not recapture a higher cap mid-expedition. At tier 8 retain a completed checklist without creating tier 9.

## 4. Persistence and weapon identity

Store versioned profiles under `Paths.ConfigPath/SulfurNGPlus/saves/slot-N.json` for slots 1–5. Validate generation and revision before each commit. Flush a temporary file, replace the primary atomically and retain the previous revision. Reject invalid profiles without overwriting recovery data. Keep NG+ state separate from native save fields.

| Record | Minimum data |
|---|---|
| Profile | `schemaVersion`, slot index, slot generation UUID, unlocked tier, ranks keyed by stable modifier ID, completed area IDs, optional active attempt |
| Save generation | Generation ID, slot generation, `GAME_TICK` as a hint, native save fingerprint, inventory bindings, compatible profile revision |
| Weapon binding | Mod UUID, enhancement tier (numeric `0–4`), container path + serialized position/index, definition ID, validation fingerprint, custom XP if required, base-stat restoration data if required |

**Verified:** `InventoryItem.GetSerialized()` creates `InventoryData` with item ID, slot/grid position, attributes, attachments, enchantments and other values. `InventoryItem.SetupStats(InventoryData)` loads saved attributes. `InventoryData` is a class; its `identifier` is used for legacy ID translation. It is **not** a safe per-gun UUID. Vanilla `ItemDefinition.itemQuality` is shared across copies.

### 4.1 Verified identity transfers and proposed adapters

Use `ConditionalWeakTable` records keyed by `Pickup`, `InventoryData` and `InventoryItem`. Reinitialize bindings on pooled-object reuse. A mod UUID identifies one weapon throughout its lifetime. The following call paths were found in the local assemblies; the transfers are proposed Harmony hooks.

| Path | Binding rule |
|---|---|
| Fresh weapon | Bind the result of a confirmed eligible loot spawn to its `Pickup`. `Pickup.DroppedByPlayer` is implemented as `inventoryData != null`; synthesizing data for a new pickup changes native behavior. Keep null data null. |
| Pickup → grid or equipment | `InteractionManager.ExecutePickup` passes the pickup's data to `ItemGrid.AddItem`. Both `AddItemToPosition` and the auto-equip route through `InventoryUI.SpawnItemInSlot` must reach the bound item. Carry a scoped pending pickup record through the synchronous call, matched by pickup, definition and destination. Bind in the full `InventoryItem.Setup` prefix, before `SetupStats`. Ignore dummy/tooltip items. Consume only on success; a full backpack must leave the roll on the ground. Clear scope in a finalizer, including nested calls and exceptions. |
| Inventory → world | **`InventoryItem.DropFromPlayer` bypasses `GetSerialized`**: it constructs `InventoryData` inline and calls `InteractionManager.SpawnPickup`. Scope the source binding around this call; associate the passed data before pickup setup and the returned pickup afterward. Never roll again. |
| Save, stash and shop | `ItemGrid.GetSerializedContents`, `Paperdoll.GetSerializedContents` and `GameManager.SaveStashData` use `GetSerialized`. Bind its returned data in a postfix. `ShopKeeper.Exit` serializes grids; index previously bound guns in `SHOPKEEPER_INVENTORY[key].items` and `itemsHidden` where present. Vendor stock receives no new enhancement roll. Test buyback only while the native shop retains the gun. |
| Insurance | `LootManager.RescueInsuredBackpackItems` uses `GetSerialized`; `RegisterDroppedInsuredPickup` reads pickup data. Both rescue paths feed `INSURED_ITEMS`. `ChurchCollectionLootable.LootSpawnRoutine` processes legacy data then calls `SpawnPickup`. Propagate existing identity through this return path, never treat insurance as new loot. |

### 4.2 PC save transaction

**Verified:** `FileAccess_PC` uses `Application.persistentDataPath`, `Sulfur_SaveSlot_{slot}.sss` and `Sulfur_SaveSlot_{slot}-BACKUP.sss`. Both normal and explicit backup writes reach `WriteToDisk(string,SulfurSaveState,Action<SaveResults>)`. It serializes with `JsonUtility.ToJson`, UTF-8 and GZip, then replaces/moves a `.tmp` file. Its transient `.bak` is deleted. **The error handlers call the callback with an error and then flow to the common OK callback when non-null.** An OK alone is unsafe evidence of success.

1. Patch the shared path overload once on PC. Resolve paths using the game methods. Stage an immutable record before serialization: slot generation, destination kind, profile revision, list indices, container keys, equipment/grid locations, weapon UUIDs, enhancement tier, definition IDs and native item fingerprints. Include `INVENTORY`, `STASH`, insurance and retained shop items. Detect duplicate bindings. Never use a definition ID or `GAME_TICK` alone.
2. Observe callback results without changing the native caller's callback sequence. Keep an error latch per invocation. Finalize mod state once after return, only on clean completion and verified target content, even for a null callback. On error, exception, stale write or ambiguous target keep the last good generation. Compare the staged native projection with the actual decoded snapshot and record its file fingerprint. Maintain separate primary and explicit backup histories; use atomic same-directory sidecar replacement and recoverable pending metadata. Do not rely on the temporary `.bak`.
3. `SulfurSaveState.ReadFromDisk(int,bool)` delegates to a yielding PC reader which decompresses and calls `JsonUtility.FromJson<SulfurSaveState>`. Wrap the iterator, preserve null yields and disposal, and bind successfully decoded data by reference before passing it to inventory reconstruction. Choose the sidecar for the actual primary/backup source. Never activate a menu preview as the current session. Match exact location/index and native fields for the matching generation. Two identical serialized guns can only be distinguished by their position within that snapshot.
4. Reject mismatched/ambiguous generations and surface recovery instructions. Never guess between duplicates or overwrite a good backup. A missing sidecar on a genuinely new vanilla profile is normal. Archive profiles on confirmed deletion/reuse. Sidecars require separate cloud transfer. Byte-identical native snapshots cannot prove which sidecar revision belongs to a manually restored file; restore pairs together.

**Release blocker:** Prove round trips for rank 6/7, seven enchantments, current durability, identical copies, insurance, storage, sale and re-pickup. Vanilla may normalize or reject extended weapons without the plugin. Provide a backup and safe downgrade procedure before claiming uninstall compatibility; do not silently discard enchantments.

## 5. Sin modifiers

Names below use `PerfectRandom.Sulfur.Core` and its `Units`, `Stats` and `Items` namespaces unless qualified. Resolve local player and filter `Unit.IsHostileTo(player)`, `isPlayer`, `IsPlayerFaction` and `IsBoss`. Exclude vendors, allies, neutral objects and scripted props. Check charm/faction changes and pooled objects. Apply rank multipliers to fresh baseline values exactly once.

| Modifier | Proposed implementation against inspected members |
|---|---|
| Enemy / boss damage | Prefix `Unit.ReceiveDamage(float, DamageSourceData, Hitmesh.Data, Vector3?)`. Scale positive incoming damage to the player by `1 + 0.20*r` or `1 + 0.25*b` using `DamageSourceData.sourceUnit`. Verify the forwarding overload and overrides; patch one authoritative path. Test melee, projectiles, DoT, summoned damage and unattributed hazards. Never multiply friendly fire or self-damage. |
| Enemy / boss health | `Unit.Spawn()` calls `SetStartingStats()` and `SyncGameplayModifiers()`. After initialization apply an owned `StatModifier` to `EntityAttributes.Stat_MaxHealth` via `EntityStats.AddModifier`. Target `1 + 0.20*r` or `1 + 0.25*b`. Reconcile max/current status and UI once, retaining original health fraction. Remove prior owned modifier on pool reuse. Check boss phases and health bars. |
| Movement | `Npc.SetUnitSpeed(float)` changes both animator and navigation speed. Scale only movement, e.g. the `bonusMovespeedMod` read feeding `AIBase.maxSpeed`, by `1 + 0.10*r`. Keep roots, slows and animation speed intact. |
| Attack speed | `Npc.StartAttackCooldown()` writes `nextAttackTime` from `Time.time + attackCooldown`. Divide the new delay by `1 + 0.10*r`. Trace `get_weaponAttackOnCooldown`, `overrideCooldownTimer` and animation-driven attacks separately. Verify actual attacks/minute; a cooldown patch alone may miss ranged weapons. |
| Density | `LevelGeneration.SpawnEnemiesNode.Execute` iterator `MoveNext` computes `CeilToInt(validRooms * packDensity)` and separately uses `CeilToInt(packDensity) + 1` as a room limit. Transpile only the first product before rounding, multiplying by `1 + 0.20*r`. Match the field/multiply/ceil sequence exactly once. Leave `packBudget`, placement constraints, zero-budget exits and room limits intact. Measure realized density as well as the target: room limits can constrain it. |
| Elite chance | Proposed meaning: a normal campaign enemy with a native mutation. Adjust the existing batch selection fraction below. No new enemy class or Dynamic Pressure dependency. |
| Reduced healing | `EntityStats.ModifyStatus(EntityAttributes,float,bool)` forwards to `ModifyStatus(EntityAttribute,float,bool)`. Filter the latter to the player's positive `Status_CurrentHealth` recovery and multiply by `1 - 0.10*r`. Trace `Unit.HealUnit(float,Npc)` and food/regen for bypasses. Exclude initialization, loading, respawn and max-health synchronization. |

Use prefixes/postfixes first. Where a local IL calculation must change, match the relevant field and consuming instruction, check match counts, and fail closed on drift. Never permanently modify shared ScriptableObjects, iterator fields or global Unity time.

### 5.1 Elite selection: verified native mutation path

`PerfectRandom.Sulfur.LevelGeneration.dll` contains static `LevelGeneration.FinalizeAndMutateUnitsNode.MutateEnemies(LevelGenerationContext, ref Unity.Mathematics.Random, List<Unit>, float mutationChance)`. The node's `Execute` iterator supplies its own chance and `potentialUnitsToMutate`; `ShowLevelNode.Execute` passes the ambush spawner's distinct `mutateChance`. Both reach this single method. Generation filters `UnitSO.disableMutations`. The method truncates `count * chance` to an integer, shuffles candidates, checks `PreventMutations` and `availableMutations`, removes globally disabled choices, weights by `MutationDefinition.chance` and calls `Unit.ToggleMutation`. A skipped candidate can reduce actual mutations. This is a quota, not an independent roll per enemy.

**Implementation:** Resolve the exact overload including the by-ref RNG type (`Unity.Mathematics.dll`). Prefix only `ref float __3`. For a verified campaign generation context matching the departure snapshot, set `p' = clamp01(p + 0.10f * eliteRank)`. Leave rank zero untouched. Use `fullContext.currentEnvironment` while loading; avoid stale hub state. Keep the native list, RNG, shuffle, variant weighting and restrictions. Do not patch `ToggleMutation` globally. Reject unexpected batches with bosses, protected scripted units or no valid weighted choice after exclusions: leave the vanilla call unchanged, flag the unsupported case and investigate before enabling that route. Do not reinterpret every high-cost enemy as elite.

Log batch source, original/adjusted fractions, candidate count, truncated target, skipped reasons and distinct changes in `Unit.ActiveMutations`. Compare by instance before/after, counting each unit once. Validate regular and ambush paths separately. If both receive the same units, investigate overlap before stacking any adjustment. The native mechanism is verified; equating “elite” with mutated is a proposed gameplay interpretation.

## 6. Passive rewards

For snapshot Sin `S`: item factor `1 + 0.0375*S`, SULF `1 + 0.05*S`, rare loot and XP `1 + 0.025*S`. Keep each multiplier on one path.

| Reward | Implementation |
|---|---|
| Item drops | `LootManager.SpawnLootFromKillOrDestroy(Vector3,Unit)` forwards to the six-argument overload `(Vector3,Room,int?,bool,bool,bool)`. The latter reads `LootSettings.chanceForLoot`, `chanceForLootBreakables`, `chanceForLootEndless` and `ammoDropChance`. Scale the appropriate eligible normal probability once, after vanilla penalties. Cap individual probability at 1. For an already saturated roll, test an extra item-only draw for excess expected drops; never repeat death logic, coin awards or guaranteed quest items. Preserve disabled drops, ammo assistance and cooldowns. Verify repair kits in eligible tables. |
| SULF | Trace `SpawnCoinOrHelperAmmo` → `SpawnCoinsDelayed(int,Vector3,Room,float)` and other natural money paths. Multiply the generated coin amount once with stochastic rounding. Respect `dropDisabledMoney`. Exclude wallet changes, sales, refunds, insurance, Church payouts and player drops. Check that item bonuses do not accidentally multiply coin frequency again. |
| Rare loot | In mixed tables, boost eligible Rare+ non-weapons as before. In weapon-only tables, scale Rare+ probability `p` to `min(1,p*(1+S/80))`. Preserve relative weights within each group. Native duplicate rerolls still apply. |
| Bonus loot | Add `round(S/2)` weapon and `round(S/4)` scroll tickets (half up) only to available categories. Oil stays at 10. At 40 Sin the weights are 40/15/10 out of 150 when all categories are available. For bonus scrolls, use the full scroll table excluding basic entries with probability `S/160`, retaining native weights and availability checks. |
| Loot cooldowns | Scale weapon and shared enchantment cooldowns by `1-S/120` after drops and `1-S/80` on church departure. At 40 Sin these are 240 and 60 seconds respectively. Luck costs are unchanged. |
| Weapon XP | `Weapon.AddExperience(float)` forwards to `InventoryItem.AddExperience(float)`. Patch only the latter for earned player XP. Keep vanilla eligibility checks for throwable/melee weapons. Exclude initial rank grants, loading, restoration and synthetic XP. |

**Proposed source scope for v1:** Apply weapon enhancement rolls to newly generated campaign weapon loot from enemies, bosses and randomized chests. Keep vendor stock, scripted rewards, starter gear, player drops and restored items unchanged pending explicit inclusion. Trace `LootManager.GetLootItems(Container)`, `SpawnSelectedItems`, `SpawnLootFrom` and `InteractionManager.SpawnPickup` to track provenance. `Pickup.SetupAndSpawn` also receives `InventoryData` and a container. Mere creation of a pickup does not prove it is new loot. Pass provenance through delayed spawns explicitly and dispose short-lived scopes even on exceptions.

## 7. Weapon enhancement and ranks

### Naming and persistence

The five tiers are numbered `0–4` internally and displayed as follows:

| Tier | Display label | Weapon name display |
|---:|---|---|
| 0 | Standard | `Long Gun` (no suffix) |
| 1 | +1 | `Long Gun +1` |
| 2 | +2 | `Long Gun +2` |
| 3 | +3 | `Long Gun +3` |
| 4 | +4 | `Long Gun +4` |

Use the suffix **only** on the individual weapon instance's displayed name. Do not change `ItemDefinition.displayName`, native `ItemQuality` (`Common` through `Legendary`) or native loot-rarity labels/colors. Store the tier as its numeric value, not as a formatted name. Where this document says "weapon" or "enhancement tier", it refers to this instance property; "quality" is reserved for the game's native item rarity.

### Enhancement roll

Use the FDD's nine probability rows exactly. For intermediate Sin, linearly interpolate adjacent rows with `t=(S%5)/5.0`, using the final row directly at 40. This rewards every point; it also permits small `+3`/`+4` chances between the listed milestones. Validate nonnegative rows summing to 100. The panel displays `SinSelection.Rewards.EnhancementPercent`; `Rewards.RollEnhancement` samples this distribution using a separate injectable integer RNG. No passive rare loot multiplier on this roll.

The game already defines native `ItemQuality` with the names Common, Uncommon, Rare, Epic and Legendary. Do not reuse that enum or its labels for NG+ tiers. Keep the NG+ enhancement tier on the weapon instance, separate from the shared definition and native loot rarity. Restrict initial support to rank-capable guns (`ItemDefinition.HasRank`, `WeaponSO`, verified XP eligibility). Test exotic weapons before enabling. Standard and pre-mod weapons use vanilla behavior.

### Stat and rank handling

- For enhancement tier `t=0..4` (Standard `0`, `+1` `1`, `+2` `2`, `+3` `3`, `+4` `4`), base damage factor `1+0.05*t`, max durability factor `1+0.25*t`. Starting ranks `[0,1,1,2,3]`, caps `[5,5,5,6,7]`. No automatic oils or enchantments.
- **Verified load order:** full `InventoryItem.Setup` calls `SetupStats`, then restores attachments, enchantments and caliber. `ItemStats.SerializedAttributeData()` emits active entries, but `LoadAttributesFromData()` restores only `Durability` (11) and `Experience` (13), clearing their modifier lists. Never encode the enhancement tier as a synthetic item attribute. Preserve vanilla XP and current condition. Missing XP normally initializes to zero.
- Postfix `ItemStats.SetBaseAttributes(InventoryItem)` after vanilla defaults, scoped to the bound item. Read the fresh `Damage` and `MaxDurability` bases via `GetBaseAttribute`, apply the enhancement tier once via `SetAttributeBaseValue`, and let native condition initialization use that maximum. Restore saved current durability unchanged. Seed starting XP in `SetupStats` postfix only for a newly rolled item with no saved XP. `ChangeWeaponCaliber` calls `SetDamageAmountFromItem`; reapply just the damage factor to a fresh vanilla result when the method actually wrote damage. Test caliber, override-damage and pellet paths, equipment copies, oil removal and `LimitMaxDurabiliy` (installed spelling). Never scale `Weapon.GetDamage` again.
- Verified `InventoryItem.GetRankLevelProgress()` uses XP thresholds `0, 50, 125, 312.5, 781.25, 1953.125`. `GetRankLevel()` truncates progress. Seed `ItemAttributes.Experience` once at the starting threshold. **Proposed:** continue the existing ×2.5 curve to `4882.8125` and `12207.03125` total XP for ranks 6 and 7; playtest time-to-cap.
- Patch three `InventoryItem` methods only for extended instances: `GetRankLevelProgress()` returns `rank + (xp - threshold[rank]) / (threshold[rank+1] - threshold[rank])` above rank 5, capped before indexing; `get_IsMaxRank()` uses `rank >= cap`; `GetRankLevelProgressNormalized()` returns 1 at cap and the fractional progress otherwise. Preserve vanilla behavior below rank 5. Both vanilla cap checks compare to exactly 5. `Weapon.IsMaxRank` delegates; `Npc.RegisterExpAttributionDamage`, `RegisterExpAttributionHits` and `DistributeExperience` consult it. Verify real kill XP past rank 5.
- **Verified consumers:** `EmptyEnchantmentSlots()` subtracts enchantments from rank. `Paperdoll`, `ItemGrid` and item compatibility use the free-slot getter. `GetSerializedEnchantments()` allocates by list count; `SetupEnchantmentsFromData()` iterates the array length, then limits durability. `PlayerHUD.SetWeaponSlot` and `ItemDescription.Setup` use rank text and normalized progress; description rows are pooled and count empty slots by subtraction. No fixed five-entry limit appeared on those paths. Keep existing slot checks and inspect visual overflow live. `SacrificeStation.UpdateCombination` uses rank **at least** 5; preserve this separate vanilla requirement for Telia.
- Display the enhancement suffix, rank/cap and bonuses on the individual weapon instance: append ` +N` to its displayed name (`Long Gun +2`; Standard keeps the plain name) in `ItemDescription.Setup(InventoryItem)` and instance-aware pickup, grid, stash and equipped-HUD views. Add a tooltip line such as `Enhancement +2: +10% damage, +50% durability, starts at rank 1, max rank 5`. Do not rename/recolor `ItemDefinition`, its `displayName`, native `ItemQuality`, or `LootManager.GetQualityDefinition`; native rarity colors may still color the shared name text. Clear stale suffixes/tooltips on UI reuse. Weapons of the same model can have different enhancement tiers and suffixes.

## 8. Church configuration and compatibility

### 8.1 NPC interaction

Use the installed `ChillVibes.Sulfur.Framework` API. Register `sulfur.ngplus.penance` via `NpcServiceRegistry.Register(id, open, available)` in the NPC plugin's `Awake`; dispose its `IDisposable` on teardown. Match the `service` field in `character.json`, supply `serviceLabel`, and test both `standard` and `christmas` placements with the framework's F7 editor. Use an original asset and unique character ID. Reference `Modders/01-CHARACTER-PACK-REFERENCE.txt`, `03-SCRIPTED-INTERACTIONS.md`, `Examples/ScriptedCounter/CounterPlugin.cs` and `Source/ScriptedServiceHost.cs`.

Use the normal Church conversation. After the first Witch clear, offer **Manage Sins** (`serviceLabel`) to open the Book of Penance. The native **Leave** option ends the conversation without opening the panel. Gate the service on a valid active slot, unlocked tier, `GameManager.IsPlayerAtChurch`, no active expedition and the framework's safe dialogue handoff. The host checks `Running` before opening and owns pause, controller and cursor locks. Do not acquire duplicate locks or open a second conversation.

### 8.2 Book of Penance — configuration view

Create a fresh `NpcServicePanel` and `ChurchPanelModel` per visit. Use a two-column Unity IMGUI modal. The example shows an unlocked NG+4 profile with a **draft** of 16/20 Sin; the checklist count is illustrative.

```text
                         BOOK OF PENANCE
 NG+4                 Sin 16 / 20                 [########--]
 ----------------------------------------------------------------
 SINS                                | PASSIVE BONUSES
                  Rank    Effect Sin | Item drop rate         +60%
 Enemy damage     [-] 3/5 [+] +60% 3 | SULF drops             +80%
 Enemy health     [-] 2/5 [+] +40% 2 | Rare loot chance       +40%
 Movement speed   [-] 1/3 [+] +10% 1 | Weapon XP              +40%
 Attack speed     [-] 2/3 [+] +20% 4 | --------------------------
 Enemy density    [-] 2/5 [+] +40% 2 | ENHANCEMENT CHANCES
 Elite chance     [-] 1/3 [+]+10pp 1 | Standard               22.2%
 Reduced healing  [-] 1/5 [+] -10% 1 | +1                     32.2%
 Boss damage      [-] 1/4 [+] +25% 1 | +2                     29.0%
 Boss health      [-] 1/4 [+] +25% 1 | +3                     13.0%
                                     | +4                      3.6%
                                     | --------------------------
                                     | PROGRESSION   4/10 cleared
                                     | Reach 20 Sin to progress
                                     | toward NG+5.
 ----------------------------------------------------------------
 [ Reset ]       [ Progression ]            [ Cancel ] [ Apply ]
```

- **Header:** Show unlocked tier, draft Sin, current cap and a bar filled to `draftSin / cap`. Changing ranks never changes the unlocked tier. Do not render the editor for a locked profile.
- **Sin rows:** Display all nine modifiers in FDD order. Between minus and plus, draw one circle per available rank, filling allocated ranks, with numeric rank/max as shown above. Display the signed total effect and allocated Sin cost (`rank × cost`). Spell out percentage points for elite chance in its description. On hover or focus, explain the effect, per-rank cost and any disabled action.
- **Controls:** Minus removes one rank and disables at zero. Plus adds one rank and disables at max rank, insufficient remaining Sin or an unavailable hook. Attack speed costs two Sin per rank: at 19/20 it cannot increase. Allow removing ranks from a configuration that has become unsupported.
- **Passive bonuses:** Recompute the four live percentages from the draft using section 6. Format up to two decimal places, retaining values such as `+18.75%`. Show zero at zero Sin.
- **Enhancement chances:** Show all five probabilities with the tier labels `Standard`, `+1`, `+2`, `+3` and `+4` (and their existing accent colors) and percentages even for unavailable tiers. Use section 7's distribution without drawing RNG. Display one decimal place when needed. Hover or keyboard focus reveals base damage, maximum durability, starting rank, maximum rank and extra enchantment slots from the same enhancement-tier definition used by the weapon code. Example: **+4 — +20% damage, +100% max durability, starts at rank 3, max rank 7, +2 unlockable slots**. The tooltip on an individual weapon uses its name and tier, for example `Long Gun +4`, and explains the same bonuses; `Standard` weapons have no name suffix and show vanilla stats.
- **Progression summary:** Display confirmed clears, required Sin and the next tier. Below cap, explain that the draft earns rewards but cannot advance the checklist. At cap, indicate eligibility after Apply. At NG+8 show final-tier completion status and never offer NG+9.

### 8.3 Progression view

**Progression** switches the existing panel to a read-only view. Use the validated canonical area list from section 3 for the count, order and labels. Display a check mark for each credited clear, an empty circle otherwise, and a bar filled to `completed / required`. Count each required area once. The player's draft never changes these results.

```text
            NG+4 PROGRESSION
       Clear all areas at 20 Sin

       [x] Caves         [ ] Castle
       [x] Town          [ ] Forest
       [x] Sewers        [ ] Shav'wani Fortress
       [x] Hedge Maze    [ ] Desert
       [ ] Dungeon       [ ] Beyond the Veil

       [####------]  4/10 cleared
       Next unlock: NG+5 (25 Sin)
                  [ Back ]
```

**Back** returns to the configuration view with draft, scroll position and focus preserved. Do not create a nested framework service. The framework's Escape/cancel input closes the entire service from either view.

### 8.4 Editing, input and persistence

1. Capture the slot generation, tier, profile revision and a deep copy of saved ranks on open. Keep the draft separate from saved settings and `ExpeditionContext`. Share an immutable `new SinSelection(tier, ranks, available)` preview across both views.
2. `Draw` renders the current model and queues discrete button/key actions. `Tick` consumes each action once and updates the preview for the next draw. IMGUI layout/repaint must never allocate ranks twice, grant rewards, consume random numbers or write state.
3. **Reset** sets draft ranks to zero and refreshes the preview. It preserves unlocks, credited areas and acquired weapons. **Cancel** calls `context.Close()` and discards the draft. Closing via Escape, scene change, actor loss or exception also discards uncommitted edits. `Dispose()` clears pending actions and temporary UI resources.
4. **Apply** rechecks Church eligibility, slot generation, profile revision, tier, rank limits, costs and hook availability. Reject stale sessions. Disable repeat submissions while committing. Save the profile atomically, then publish the new settings and close. On write failure retain the prior active configuration, keep the draft editable and show an error. The next departure snapshots only committed settings.
5. Use dark backgrounds, yellow accents, legible game-style type and visible keyboard focus. Scale against the available viewport; keep header and footer accessible and scroll the body on small displays. Support mouse buttons, Tab/Shift+Tab focus, left/right rank changes on focused rows and Enter/Space activation. Provide controller navigation and confirm where compatible with the framework's input lock. Let the host handle Escape and cancel. Keep hover/focus descriptions inside the screen.

### 8.5 Framework fallback

- If NPC Framework fails to load, preserve the profile and weapon restoration. **Proposed fallback:** a configurable Church-only key opens the same model only after independent input/pause cleanup is proven. Otherwise report configuration unavailable and keep new expeditions at zero Sin. Never trap the player in an uneditable high-difficulty setup.

### 8.6 Framework discovery and service lifecycle

**Verified locally:** `LogOutput.log` was last written 26 Dec 2026 at 00:29:55; `NpcFramework.dll` was created in this installation at 14:26:20 that day. The older file modification date belongs to the packaged DLL. All its assembly references have matching filenames in `Managed` or `BepInEx/core`. It references BepInEx 5.4.21.0 and Harmony 2.9.0.0; installed versions are 5.4.23.5 and 2.9.0.0. `chillvibes.sulfur.femmesoule` is a soft dependency. This establishes prerequisites, not successful runtime binding.

- `NpcFramework.Awake` scans immediate subdirectories of `Characters` beside the framework DLL. Pack discovery precedes the dependent plugin's `Awake`. `Greet` resolves the service dynamically, so register once in the adapter and keep its `IDisposable`. Use a unique character ID and validate `ctx.CharacterId`. The availability predicate runs during greeting and again on service opening: keep it read-only and tolerate the dialogue state. Let the host check `Running` on handoff.
- `ScriptedServiceHost` uses padlock 121; native `LockStatePadlock` currently spans 0–11. Reserve a distinct collision-checked ID for developer/fallback UI, exclude simultaneous panels, and release only owned locks. Do not claim 120 (built-in dice) or 121. Verify cancel, unload and exceptions restore input.
- Log `adapter_registered` separately from framework readiness. Diagnose in order: BepInEx plugin discovery → `NPC_FRAMEWORK_READY` and `NPC_FRAMEWORK_PACK` → Church placement/visibility → registry availability → `NPC_FRAMEWORK_SCRIPT opened sulfur.ngplus.penance`. Check `NPC_FRAMEWORK_LOAD_ERROR`, `NPC_FRAMEWORK_PACK_ERROR` and `NPC_FRAMEWORK_SCRIPT_ERROR` at the corresponding stage. Avoid treating a hidden/invalid pack as a missing framework.

### Installed mod conflicts

| Installed mod | Action |
|---|---|
| Dynamic Pressure 2.1.0 (`ryuka.sulfur.dynamicpressure`) | Enabled, `Heavy`, `BossHealthMultiplier=1`, `EliteMultiplier=1`. See section 8.7 for patch boundaries and stacking policy. |
| RarityColors 1.0.0 (`ItemQualityDisplay.dll`) | Contains `Patch_ItemDescription_Setup`. Keep native rarity color on the shared name; append the enhancement suffix to the individual weapon name and put bonus details in the tooltip. Check for duplicate/conflicting color text and make clear that the `+N` suffix is weapon enhancement, not native rarity. |
| Enemy Health Bars 0.2.0 | Confirm correct current/max health at spawn and phase changes. |
| SULFUR Mod Options 0.3.8 | Optional diagnostics/settings integration only. No expedition-time rank editing. |

### 8.7 Dynamic Pressure coexistence

Inspected `BepInEx/plugins/Pressure/Dynamic Pressure.dll`, SHA-256 prefix `CF57F21B3C956774`. Its Harmony owner string is `ryuka.sulfur.dynamicpressure`. Detect the plugin by GUID and confirm actual owners with `Harmony.GetPatchInfo`. Use string-based ordering and optional reflection; no required reference or configuration changes.

| Verified behavior | NG+ policy |
|---|---|
| `OnSpawnEnemiesExecutePrefix` reads `packBudget` into `_capturedPackBudget` for the director. | Alter the vanilla density product only (section 5). Leave the captured budget and reinforcement director alone. Count additional enemies separately. |
| `SpawnOneAsync` awaits `UnitSO.SpawnUnitAsync`, adds `DynamicPressureSpawnMarker`, then has its own `TryApplyMutation` path using preset chance, `EliteMultiplier` and an allowed list. | Keep the section 5.1 quota on native batches only. Apply normal hostile combat scaling once to reinforcements. Detect the marker after registration for telemetry; it may not exist at `Unit.Spawn` time. Never force a second mutation or modify Pressure's multiplier. |
| `OnUnitSpawnPostfix` calls `BossHealthScaler.OnUnitSpawned`. `IsBoss` checks the same boss bit (8) as `Npc.IsBoss`. `Apply` removes its own source `1146114632`, uses `StatModType.PercentMult` for factors above 1 and preserves health fraction. `CharacterStat.CalculateFinalValue` multiplies these modifiers. | Proposed: order NG+ spawn postfix after Pressure with `HarmonyAfter`, reserve a distinct source, replace only our modifier and preserve current/max ratio. Independent user-selected factors multiply: Pressure 1.5 × NG+ 2 = 3 times base HP. Warn when both exceed 1 and expose both in diagnostics. Never silently disable another mod or stack regular enemy HP on bosses. |
| Damage prefix/postfix capture health deltas and report player hits. `ReadGear` records numeric weapon rank. Pressure patches `AllDeadTrigger` to filter marked reinforcements and observes level transitions. | Keep one player incoming damage adjustment. Do not patch Pressure's reporting, rank logging or clear filters. Award area credit only through the native signals in section 3. Verify a transition with reinforcements active. |

### 8.8 Static review outcome and live gates

| Area | Static finding | Required evidence in Testing Guide.txt |
|---|---|---|
| Elites | Native quota hook identified; mutation interpretation proposed | C04–C05: regular/ambush batches and exclusions |
| Weapon identity | Pickup, drop, inventory and PC file paths traced | W06–W08: stable round trips and failure recovery |
| Extended ranks | Three cap/progress hooks; variable-length enchantment serialization | W09–W10: earned XP, UI, seven slots and stat rebuilds |
| NPC Framework | Old log predates DLL; registration and lock lifecycle verified in source | U05–U06: fresh startup and service handoff |
| Dynamic Pressure | Patch owner and shared paths identified; multiplicative HP proposed | D01–D04: controlled comparison with and without Pressure |

## 9. Developer tools and test infrastructure

Provide guarded Church fixtures, simulated progression, enhancement sampling and diagnostic exports. Persist simulation changes only in the armed NG+ profile. See [Testing Guide.txt](Testing%20Guide.txt) for procedures and pass criteria.

### 9.1 Activation and isolation

Add a `Developer` section to `BepInEx/config/sulfur.ngplus.core.cfg`:

```ini
[Developer]
Enabled = false
ToggleKey = F6
VerboseLogging = false
```

Use BepInEx `ConfigEntry` and `KeyboardShortcut`; F6 is a configurable proposal avoiding the known F7–F10 bindings. When disabled, do not register the panel, command handlers, verbose probes or simulation jobs. Normal errors and compatibility warnings remain available. Keep the developer panel independent of NPC Framework, sharing the validated fallback modal lock/cleanup code from section 8. Never open over dialogue, another panel, loading or save operations. During expeditions expose only read-only diagnostics via an overlay without taking gameplay input.

Show a permanent **TEST** banner when armed. On each Church visit require explicit confirmation of the active disposable slot and its generation ID before mutations. Store this authorization in memory only; clear it on departure, reload, deletion, slot change or disable. Bind each queued action to the same slot generation and revision. Recheck authorization on execution, serialize actions on the main thread and reject stale or repeated submissions. Never edit other saves, vanilla completion flags, achievements or difficulty. Warn that spawned items can enter native saves. Require confirmation for resets and direct tier changes. Persist test changes only through the normal profile and inventory paths.

### 9.2 Developer panel

Display slot index and generation, profile revision, tier (`0..8`), calculated cap, ranks, selected and snapshotted Sin, attempt ID, raw and canonical area, required/credited areas, hook health, last decision and save result. Draw separate **Fixture setup** and **Simulate event** groups so direct edits cannot be mistaken for tested transitions.

| Controls | Implementation contract |
|---|---|
| Set tier ± / Reset NG+ | Fixture only. Set tier directly, clear ranks, attempts and checklist; reset means tier 0. Do not delete weapon bindings. A genuinely completed save may unlock again on reload. |
| Mark vanilla clear | Inject the same first-clear domain event used by the campaign adapter. Never write a vanilla checkpoint. |
| Clear modifiers / Allocate maximum / Max selected rank / Set ranks | Use the production validator and commit path. Maximum fills the exact cap with valid ranks, accounting for attack speed cost. Reject invalid requests with a reason. Report missing hooks instead of granting free Sin. |
| Reset areas / All except selected | Seed only the current tier's checklist from the canonical route map. Allow any outstanding area, including the Witch. Never change tier here. |
| Complete selected area / Complete all | Build a synthetic campaign attempt from current settings; default selection to the last observed eligible area. Submit events to the real `ProgressionService` checks. Stop a batch on tier change. No direct tier increment or game achievement calls. |
| Spawn test weapon / Set equipped rank | Choose eligible definition and enhancement tier, then use the normal binding/stat initialization path with a forced tier. Set XP to a valid threshold without reward multipliers. Reject unsupported items, over-cap ranks and reductions that would orphan enchantments. |
| Simulate enhancement rolls | Choose Sin 0–40, seed and count (default 10,000). Use the production sampler with private RNG and no actual drops. Show expected and observed counts for `Standard`, `+1`, `+2`, `+3` and `+4`. Run in bounded batches, cancel on close. |
| Reset counters / Export diagnostics | Reset only telemetry. Export a redacted summary of current state, patch compatibility, counters, sample results and recent decisions. No raw saves, player identifiers or absolute user paths. |

### 9.3 Logging and measurements

Use `BaseUnityPlugin.Logger` with a consistent `[NG+]` prefix. Keep startup version/patch status, save failures and disabled features visible normally. With developer logging enabled emit structured `key=value` events to the BepInEx log and a bounded in-memory history. Include session sequence, source (`native`, `simulation`, `fixture`), slot generation, revision, attempt, tier, Sin/cap and event-specific fields. Annotate profiles modified by fixtures separately from the origin of subsequent native events.

- Log slot bind/unbind, completion evidence, departure/resume, extraction/death, raw transition IDs, outgoing area, eligibility, clear counts, tier changes, new cap, checklist reset and persistence success/failure. Distinguish an in-memory decision from a durable commit. Log rejected attempts with reason codes such as `below_cap`, `duplicate`, `stale_attempt`, `not_campaign`, `unmapped_area` and `not_armed`.
- Collect per-area counts of eligible spawns, elites, packs, kills, drop opportunities, items by category, ammunition, repair kits, SULF amounts, XP and enhancement tier by source. Separate vanilla generation from reinforcements, and simulated observations from real ones. Sample pre/post damage, HP, movement, attack intervals, healing and weapon stats; log binding transfer/restore using short diagnostic IDs. Aggregate hot events and rate-limit repeated warnings.
- For the review cases also record mutation batch type/target/eligible/skips and before/after counts, observed save callback sequence and destination kind, binding path and generation match, XP threshold and free slots, modal open/dispose, boss modifier sources and HP fractions. Add test-only storage fakes for error-then-OK callbacks, null callbacks and interrupted writes; never induce real disk exhaustion.
- Export timestamped JSON below `Paths.ConfigPath/SulfurNGPlus/diagnostics/`, outside save data. Include assembly fingerprints, registered Harmony owners, route map, active settings, sample sizes and RNG seed where applicable. Report export failures without interrupting play.

Example correlated events, with illustrative IDs and area count:

```text
[NG+] event=clear source=native slot=1 gen=A attempt=42 tier=3 sin=15 cap=15 area=Caves result=credited count=10/10
[NG+] event=advance source=native slot=1 gen=A attempt=42 oldTier=3 tier=4 cap=20 clears=0
[NG+] event=commit slot=1 gen=A revision=18 result=OK
```

### 9.4 Automated harness and delivery order

Use `tests/SulfurNGPlus.Rules.Tests` with a .NET test runner, independent of Unity and the game install. Inject save storage, RNG, route catalogue and event sources. Provide synthetic profiles, delayed/failed writes and duplicate/reordered event fixtures. Use independent expected constants from the FDD. Add a local `tests/SulfurNGPlus.Compatibility.Tests` project using `SulfurDir` for signature, overload, iterator and IL match-count checks; never commit game binaries or personal saves.

Deliver in order: rules and storage harness → read-only game probes → developer controls and progression → NPC and weapon round-trip prototypes → combat, loot and enhancement instrumentation → integration and release validation. A simulated pass establishes rule behavior only. Native area hooks, elite coverage, NPC behavior and extended-rank persistence require live evidence before release.
