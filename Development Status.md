# SULFUR NG+ — Development status

**Last updated:** 26 December 2026 · **Installed build:** 0.7.0 · **Next:** Phase 8, awaiting go-ahead

The installed build includes campaign tracking, local NG+ profiles, the **Book of Penance**, the **Penitent** NPC, **combat and spawn modifiers**, and **passive item-drop, SULF, rare-loot and weapon-XP bonuses**. All expedition effects require both the combat and reward hook groups; if either fails to install, positive-Sin settings are blocked rather than applied incompletely. Loot-table exclusions and weapon quality remain pending. **No live Unity or gameplay verification has been run; all runtime behavior below still requires the checks in the Testing Guide.**

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| 1 | Build environment, core plugin and startup diagnostics | 0.1.0 installed; offline checks passed |
| 2 | Sin, rewards, weapon calculations and progression rules | 0.2.0 installed; 151 tests passed |
| 3 | Per-slot profiles, developer menu and logging | 0.3.0 installed; 168 tests passed; live checks pending |
| 4 | Campaign events, Witch unlock, departures, resume and area credit | 0.4.0 installed; 191 tests passed; live checks pending |
| 5 | Church NPC and player configuration panel | 0.5.0 installed; 202 tests passed; live checks pending |
| 6 | Combat, healing, enemy density and elite spawns | 0.6.0 installed; 228 tests passed; live checks pending |
| 7 | Passive loot, currency and weapon XP bonuses | 0.7.0 installed; 263 tests passed; live checks pending |
| 8 | Weapon quality, item identity, extended ranks and persistence | Planned |
| 9 | Integration, compatibility and balance testing | Planned |

Test counts are cumulative for each build. Offline checks use installed assembly metadata and temporary test data. They do not run the game.

## Phase 1 — Core plugin and build environment · 0.1.0

### Implemented

- Installed .NET SDK 10.0.405 under `%LOCALAPPDATA%\SulfurNGPlus\dotnet` without changing system PATH. Created `SulfurNGPlus.sln`, `Directory.Build.props` and the `net472` core project. Game and loader assemblies remain external references.
- Registered `sulfur.ngplus.core` for `Sulfur.exe` in [Plugin.cs](src/SulfurNGPlus/Plugin.cs). NPC Framework and Dynamic Pressure are soft dependencies. Startup logs report their registration.
- Added [GameProbe.cs](src/SulfurNGPlus/GameProbe.cs) to compare SHA-256 prefixes and inspect seven method names and parameter counts across Core, Gameplay and LevelGeneration using Mono.Cecil.
- Added [build.ps1](build.ps1) for Release builds, staging and optional installation. [Smoke.ps1](tests/Smoke.ps1) uses an isolated BepInEx configuration to check plugin discovery and probe behavior.

### Verification and limits

The Release build had zero warnings or errors. BepInEx recognized the plugin offline. All three fingerprints matched, all seven entry points were found and the probe rejected a missing assembly directory. Installed the core DLL. This build only logged diagnostics; it applied no gameplay or save patches.

## Phase 2 — Rules and progression · 0.2.0

### Implemented

- Created the Unity-independent [rules library](src/SulfurNGPlus.Rules) and [xUnit project](tests/SulfurNGPlus.Rules.Tests). The build now runs the tests and stages both the core and rules DLLs.
- `SinSelection` validates all nine ranks, including the two-point attack speed cost, against the tier cap. It calculates damage, health, movement, attack delay, density, healing and elite chance separately.
- `Rewards` calculates four passive bonuses and interpolates the five weapon quality probabilities between five-Sin milestones. The sampler uses 1,000 integer tickets and skips RNG at zero Sin.
- `WeaponRules` calculates damage, durability, starting rank, enchantment capacity and XP progress. Ranks 6 and 7 use the proposed continuation of the ×2.5 XP curve.
- `Progression` tracks a slot generation, immutable expedition settings and an area checklist. It handles first unlock, duplicate clears, full-cap eligibility, one-tier advancement and NG+8 completion. Resume checks the slot, attempt, settings, environment and stage.

### Verification and limits

151 tests passed with no failures or skips. Coverage included every Sin total against each tier, all quality tickets at each total, all 80 combinations of tier and final area, stale attempts and resume mismatches. The installed DLLs passed offline discovery and assembly checks.

The ten-area map and Hedge Maze alias are provisional. Live campaign routing, weapon XP behavior and gameplay effects were outside this build. Progression was in memory only.

## Phase 3 — Profiles and developer tools · 0.3.0

### Implemented

- [Plugin.cs](src/SulfurNGPlus/Plugin.cs) observes slot launch, new-save construction, deletion and return to menu through Harmony. It checks the active save against the launch request before binding. An unrecognized game build prevents hook installation.
- [ProfileStore.cs](src/SulfurNGPlus/Profiles/ProfileStore.cs) stores schema 1 JSON in `BepInEx/config/SulfurNGPlus/saves/slot-N.json` for slots 1–5. Records include generation UUID, revision, tier, named ranks, credited areas and a test-modified flag. Commits validate generation and revision, flush a temporary file and replace the primary while retaining the previous revision as `.bak`. Observed deletion or new-slot reuse archives old files.
- [DebugPanel.cs](src/SulfurNGPlus/DebugPanel.cs) provides the configurable F6 Church panel and a read-only overlay outside Church. Developer mode defaults to off. Editing requires confirmation of the disposable slot and generation for the current visit. The panel uses controller, cursor and pause locks.
- [DeveloperSession.cs](src/SulfurNGPlus/Profiles/DeveloperSession.cs) separates direct tier, rank and checklist changes from simulated progression events. Simulated clears use the Phase 2 rules. **Confirmed edits persist in the NG+ profile.** Seeded quality sampling runs in batches without generating items.
- [Diagnostics.cs](src/SulfurNGPlus/Diagnostics.cs) records structured events, counters and the last 100 entries. JSON exports under `BepInEx/config/SulfurNGPlus/diagnostics/` include profile settings, assembly fingerprints, Harmony owners, routes and sample results.

### Verification and limits

168 tests passed with no failures or skips. The 17 additional cases in [ProfileTests.cs](tests/SulfurNGPlus.Rules.Tests/ProfileTests.cs) cover storage, stale edits, slot reuse, authorization, simulations and recovery behavior. A forced replacement failure preserved the primary, backup and in-memory profile. The Release build had zero warnings or errors. Offline checks passed for BepInEx discovery, seven profile/input hook signatures and the original seven game entry points. Both installed DLLs matched the build outputs.

**Open checks and limitations**

- Verify startup, live slot binding, deletion/reuse, F6, input restoration and rearming on a disposable save. Verify NPC Framework registration in a fresh game log.
- Corrupt profiles require manual recovery. Slot replacement through cloud sync or while the plugin is absent can go undetected. Keep native saves and NG+ profiles together when restoring backups.
- Native expedition snapshots, inventory bindings, weapon spawning, rank editing and combat telemetry are pending. The current profile stores settings and area credit only; it does not alter native save fields.

## Phase 4 — Campaign integration · 0.4.0 · 26 December 2026

### Implemented

- [Plugin.Campaign.cs](src/SulfurNGPlus/Plugin.Campaign.cs) binds the requested active slot before `GoToLevel` clears native resume fields. Existing saves require `GetGameProgress(environmentsInOrder) >= 1` and the Endless reach checkpoint. For a live Witch death, the plugin checks the active attempt, final Church encounter, `unlocksEnvironment` and resulting checkpoint. Ordinary exits cannot credit the Witch.
- [CampaignSession.cs](src/SulfurNGPlus/Profiles/CampaignSession.cs) snapshots the selection at a stage-zero Church departure. `StartLevelRoutineGraph` tracks linked stages, including paths that bypass `GoToLevel`. Bridge and Canyon preserve the attempt without awarding credit. Death, extraction, returns and excluded routes invalidate the attempt. Returning to the menu drops the live session while retaining a saved checkpoint for resume.
- `CompleteLevel` captures the outgoing attempt and stage. `OnCompleteEnvironment` confirms the outgoing area after the native stage index advances. Credit and tier changes go through the existing progression rules and commit together. The expedition keeps its original tier and Sin through promotion.
- [ProfileStore.cs](src/SulfurNGPlus/Profiles/ProfileStore.cs) adds an optional `Resume` record to schema 1. The save and clear hooks track native transition checkpoints. Resume validates generation, attempt ID, snapshot ranks and tier, environment, stage and game tick. Missing or inconsistent data blocks credit for that run. No native save fields are written by the plugin.
- F6 shows the campaign attempt ID and snapshot Sin outside Church. Verbose logs include completion evidence, transitions, exits, rejected events, checkpoints and durable commits.

### Verification and limits

Release build: zero warnings or errors. **191 tests passed**, including 23 new [campaign cases](tests/SulfurNGPlus.Rules.Tests/CampaignTests.cs) covering all eight tiers, linked stages, Witch evidence, duplicates, stale callbacks, mismatched resume data, death, extraction and failed persistence. [Smoke.ps1](tests/Smoke.ps1) verified offline plugin discovery, 15 hook signatures, four native instruction sequences, three assembly fingerprints and seven original entry points. Both DLLs were installed and hash-checked.

- **Pending live verification:** Run P01–P07 in the [Testing Guide](Testing%20Guide.txt) on disposable saves. Check completion evidence on older saves, actual Witch unlock target, both Hedge Maze entrances, direct exits, optional routes and checkpoint timing. Direct transitions without confirmed completion receive no credit. The ten-area list remains provisional.
- `GAME_TICK` helps reject mismatches but cannot prove native file identity. Full native save/backup fingerprint matching remains part of weapon persistence. A changed tick can prevent resume credit.
- Positive-Sin tests can advance a disposable profile without changing combat difficulty. Developer mode defaults to off. Player-facing configuration, combat effects, rewards and weapon bindings remain planned.

## Phase 5 — Church NPC and Book of Penance · 0.5.0 · 26 December 2026

### Implemented

- [SulfurNGPlus.Npc.csproj](src/SulfurNGPlus.Npc/SulfurNGPlus.Npc.csproj) adds a separate `sulfur.ngplus.npc` plugin. It hard-depends on core 0.5.0 and the installed NPC Framework. The core still has no reference to framework assemblies.
- [NpcPlugin.cs](src/SulfurNGPlus.Npc/NpcPlugin.cs) registers `sulfur.ngplus.penance` in `Awake` and disposes the registration on unload. Its read-only availability check requires character ID `sulfur.ngplus.penitent`, an actor, the bound unlocked slot and no active expedition or open F6 panel. The framework resolves and opens the service after dialogue.
- [Plugin.Church.cs](src/SulfurNGPlus/Plugin.Church.cs) supplies an internal core handoff and revalidates the active slot, Church location, profile tier and attempt state. The framework owns pause, cursor and controller locks and Escape handling. Core disables F6 while the Book is open.
- [ChurchPanelModel.cs](src/SulfurNGPlus/Profiles/ChurchPanelModel.cs) captures the profile on open, keeps a separate draft and queues actions for the next tick. It validates all nine rank limits and costs, previews bonuses and quality chances through the rules library, and commits through `ProfileStore` with generation and revision checks. A successful Apply publishes the new profile, closes the panel and increments the revision once. Cancel, Back, Reset, stale visits, application errors and disposal are covered by tests. Positive ranks require an armed F6 test profile until combat hooks exist; removing ranks remains available.
- [BookPanel.cs](src/SulfurNGPlus.Npc/BookPanel.cs) renders the two-column Book with a responsive viewport, scrollable body, anchor bars, header `Sin / cap`, rank pips, signed effects and Sin costs, four passive bonuses, five colored quality probabilities and a progression summary. Its read-only Progression view lists all ten required areas and returns with the draft and scroll position intact. It supports mouse, Tab/Shift+Tab, arrow keys, Enter/Space and gamepad focus/confirm. Quality and modifier descriptions are shown on hover or keyboard focus. Drawing does not allocate ranks or consume RNG.
- [content/Penitent](content/Penitent/character.json) contains the original Penitent manifest, `penitent.png` and `book.png`; [DrawPenitent.ps1](tools/DrawPenitent.ps1) regenerates the artwork. The manifest uses the matching service ID and offers **Manage Sins**, with native **Leave**. The provisional position is offset from the existing NPCs and set for both Church layouts; adjust it with F7 if needed.
- [build.ps1](build.ps1) now stages and installs three DLLs plus the character pack. Installation preserves an existing Penitent `character.json`, so edits committed through F7 survive later builds, and verifies copied file hashes. [Smoke.ps1](tests/Smoke.ps1) checks both plugins, the core/framework isolation, the real framework manifest reader and PNG transparency.

### Verification and limits

Release build: zero warnings or errors. **202 tests passed**, including 11 new [Church panel cases](tests/SulfurNGPlus.Rules.Tests/ChurchPanelTests.cs) for the FDD example, two-point attack speed, repeated Apply, Back/Cancel/Reset, stale visits, lost availability and failed writes. Offline smoke checks passed against both staged and installed files: core `0.5.0`, NPC adapter `0.5.0`, framework manifest, both PNGs, 15 hook signatures, four IL sequences and three game assembly fingerprints. All three DLLs and three pack files were installed and hash-checked.

- **Pending live verification:** Run U01–U06 in the [Testing Guide](Testing%20Guide.txt). Confirm a fresh framework log names the Penitent pack and `adapter_registered sulfur.ngplus.penance` appears; verify the NPC is visible in both Church layouts and the dialogue option opens exactly one Book panel. Exercise every input, the two views, scrolling, Apply/Cancel/Escape, F6 exclusion, lock release and a reload. No game launch or visual check has been performed for this phase.
- The artwork is an original procedural illustration, not a live-reviewed visual asset. Both Church positions are provisional. The Book uses the framework modal rather than individual owned locks; a failure inside the framework host would need framework logs to diagnose.
- Combat, reward and weapon effects are still previews. A positive test configuration can be saved and used for campaign tests, but it does not yet change gameplay.
- Developer changes mark the profile as test-modified. Profiles remain local with manual recovery and existing cloud/offline reuse limitations from Phase 3.
- **Superseded in 0.6.0:** combat hooks now back all nine modifiers. With the hook group installed, the Book allows normal positive-Sin configuration without arming a test profile and does not set `TestModified`; see Phase 6.

## Phase 6 — Combat and spawn modifiers · 0.6.0 · 26 December 2026

### Implemented

- [CombatMath.cs](src/SulfurNGPlus.Rules/CombatMath.cs) contains testable scalar rules for damage, healing, movement, attack delay, density and elite chance. Positive finite inputs scale; zero, negative and non-finite values pass through. Rank zero returns the original value. Boss damage and health use their own ranks.
- [CombatRuntime.cs](src/SulfurNGPlus/Combat/CombatRuntime.cs) owns one separate Harmony instance, `sulfur.ngplus.core.combat`. All combat patches install as one group. If a signature, field or IL match fails, the group is removed, the error is logged, and profiles, campaign tracking and the Book remain available. `Supports` then returns false, so the Book blocks positive ranks (saved ranks can still be removed) and a departure with any unavailable positive rank is rejected with `inactive_modifier`. Rank-zero departures still work.
- **Damage:** one prefix on `Unit.ReceiveDamage(float, DamageSourceData, Hitmesh.Data, Vector3?)`. It only scales positive damage whose target has `isPlayer`, whose source is a hostile unit (using `sourceUnit`, falling back to the weapon owner), and which is not self-damage. Boss sources use `BossDamage`; other enemies use `EnemyDamage`. The `DamageTypes`/`IDamager` overload still forwards to this one path. Friendly fire, unattributed sources and non-player targets are untouched.
- **Health:** a prefix on `Unit.Spawn` removes our previous `Stat_MaxHealth` modifier (`SourceId = 0x4E475048`, distinct from Pressure's `1146114632`) for pooled reuse. A postfix ordered after `ryuka.sulfur.dynamicpressure` adds `factor - 1` as a `PercentMult` modifier on eligible hostile non-player units. It uses `BossHealth` or `EnemyHealth`, never both. Vanilla `EntityStats.AddModifier` preserves current/max health fraction and native `EnemyHealthCoefficient` remains; Pressure and NG+ multiply independently.
- **Movement:** a postfix on `Npc.SetUnitSpeed` scales only the resulting navigation `maxSpeed`; the method's `animator.speed` write is unchanged. Rooted units remain at zero. On spawn, if movement scaling has ever been applied, the vanilla speed expression is recomputed from current animation/status values so pooled enemies do not retain an old multiplier. Only hostile, non-player, non-civilian, non-protected NPCs qualify.
- **Attack speed:** a postfix on `Npc.StartAttackCooldown` writes `Time.time + attackCooldown / AttackSpeedFactor` for eligible enemies. Both `DoneAttacking` and `DoneShooting` call this method. Spawn-only `overrideCooldownTimer`, weapon reload checks, and animation speed are left unchanged.
- **Reduced healing:** a prefix on `EntityStats.ModifyStatus(EntityAttribute, float, bool)` scales positive `Status_CurrentHealth` recovery for the player only. Negative damage, startup/loading `SetStatus` calls and max-health synchronization are excluded. `Unit.HealUnit`, food/regen paths that call `ModifyStatus`, and direct `ModifyStatus` callers funnel through this method.
- **Density:** [DensityPatch.cs](src/SulfurNGPlus/Combat/DensityPatch.cs) transpiles only the `ldarg.0; ldfld <validRooms>5__2; conv.r4; ldloc.1; ldfld packDensity; mul; call CeilToInt` product in `SpawnEnemiesNode/<Execute>d__8.MoveNext`. It inserts `DensityPatch.ScaleValue` before rounding. The room-limit `CeilToInt(packDensity) + 1`, `packBudget`, placement logic and zero-budget exits are unchanged. Missing or duplicate products throw and fail the combat group closed.
- **Elite chance:** prefix/postfix on static `FinalizeAndMutateUnitsNode.MutateEnemies(LevelGenerationContext, ref Random, List<Unit>, float)` change only the chance argument to `min(1, p + 0.10 * rank)` for an eligible campaign batch. The prefix validates active snapshot identity, matching `LevelGenerationContext.currentEnvironment`, `Normal` loading mode, candidate safety and at least one allowed weighted mutation after `GameSettings.disabledMutations`. Bosses, civilians, protected NPCs, mutation-disabled units, invalid contexts and no-choice batches leave the vanilla call unchanged and emit one warning per reason. The native list, RNG, shuffle, node weights, `PreventMutations` checks and `ToggleMutation` behavior are untouched. Verbose events include environment, candidates, base/adjusted chance, target, ready/skip counts and distinct `ActiveMutations` changes by instance.
- **Scope:** every hook reads `CampaignSession.Active.Selection` only while an eligible campaign attempt is active and not Endless. Zero Sin bypasses all effects. The Book no longer requires an armed developer profile when combat hooks are installed, and normal Book changes no longer set `TestModified`. The debug panel label now reflects that combat is active while loot/weapon bonuses remain previews.
- [Diagnostics.cs](src/SulfurNGPlus/Diagnostics.cs) exports a `combat` section: hook support, source IDs, active snapshot Sin and boss factor, Pressure registration/effective factor and stacking state, elite batch counters and last sample, and per-effect call count with last before/after values. Debug **Reset counters** and slot binding clear these samples. Combat hooks log only aggregate samples, not per-hit lines.
- **Superseded in 0.7.0:** positive ranks now require both the combat and passive reward hook groups. The Book and departure gate use `ExpeditionHooksReady` rather than combat alone.

### Verification and limits

Release build: zero warnings or errors. **228 tests passed**, including 15 [combat math cases](tests/SulfurNGPlus.Rules.Tests/CombatMathTests.cs), nine unavailable-modifier departure cases, and two [density transpiler fixtures](tests/SulfurNGPlus.Rules.Tests/DensityPatchTests.cs). [Smoke.ps1](tests/Smoke.ps1) passed against staged and installed 0.6.0 files: 20 hook signatures (7 profile/input, 8 campaign, 5 combat), six checked IL sequences, three game fingerprints and seven startup probe entry points. Both plugin versions are 0.6.0 and all three DLLs were hash-checked after installation.

- **No live verification:** The game was not launched. Startup, actual Harmony binding on Mono, damage/health/healing values, pooled reuse, Pressure ordering, density realization, elite batches and the Book's new availability message all need tests C01–C05 and D01–D04 in the [Testing Guide](Testing%20Guide.txt).
- Projectile/DoT/status damage only scales when the game populates `sourceUnit` or an enemy-owned `sourceWeapon`; missing or dynamically changing sources must be checked live. Hazards with no source are deliberately untouched.
- Boss health relies on native `IsBoss` and needs phase-change/health-bar checks. Elite semantics treat native mutations as elites; ambush/regular batch source is not distinguished in the hook log beyond context and candidate details. Overlap between batches is logged for diagnosis, not deduplicated.
- Attack speed changes the post-attack cooldown only; animation length or weapon reload can still cap observed attacks per minute. Movement recomputation depends on `Npc.SetUnitSpeed` and the cached `navMeshAgent.maxSpeed`; other mods writing that field directly are outside this hook.
- Pressure's effective boss factor is read by reflection for diagnostics and warning; if its internal property changes, NG+ still multiplies independently but the combined diagnostic may be absent. Its marker/reinforcement telemetry and preset mutation path were not modified.

## Phase 7 — Passive loot, SULF, rare loot and weapon XP · 0.7.0 · 26 December 2026

### Implemented

- [RewardMath.cs](src/SulfurNGPlus.Rules/RewardMath.cs) adds pure formulas for the four per-Sin curves (`+3.75%`, `+5%`, `+2.5%`, `+2.5%`; maximum `×2.5`, `×3`, `×2`, `×2`), capped drop probability, excess item draws, stochastic coin rounding, rare-ticket threshold and weapon-XP scaling. All inputs are unchanged at zero Sin; stochastic helpers return immediately when no fraction exists so zero does not consume RNG.
- [RewardsRuntime.cs](src/SulfurNGPlus/Passives/RewardsRuntime.cs) owns a separate Harmony instance, `sulfur.ngplus.core.rewards`. All four passive paths install as one group. If any method, delegate, reflected helper or IL pattern is missing, the group is removed, `reward_hook_error` is logged, and `installed=false`. [Plugin.cs](src/SulfurNGPlus/Plugin.cs) now combines combat and rewards in `ExpeditionHooksReady`; the Book disables rank increases and departure rejects positive ranks until both groups are installed. Zero-Sin play remains available. No reward hook edits saved profiles or native tables.
- **Item drops:** [ItemDropPatch.cs](src/SulfurNGPlus/Passives/ItemDropPatch.cs) inserts one call after `stloc.3` and before the native `ldc.r4 0 / ldc.r4 1 / Random.Range(float,float) / clt` sequence in the six-argument `LootManager.SpawnLootFromKillOrDestroy`. The native multiplied chance (loot chance × luck, already including vanilla penalties) is treated as `min(1, chance) * itemFactor`. The helper caps the native roll chance at 1 and records the uncapped target. A prefix pushes the call context; a postfix computes `floor(excess)` plus a Bernoulli remainder and, only then, makes item-only extra drops. For normal kills it requests `GetCombinedTable(true)` (no Quest, no coins); for breakables it requests `GetBreakableLootTable()`. It selects through the same `SelectItemsFromTable` and calls native `SpawnSelectedItems` so cooldowns and luck consumption remain intact; an empty extra selection is skipped instead of falling back to coins. Original death logic, rubber-band/ammo assistance, `dropDisabledMoney` gating of base coins, and `ammoDropChance` are not re-run.
- **SULF:** a prefix on `LootManager.SpawnCoinsDelayed(int, Vector3, Room, float)` scales the amount passed into the native coroutine only while an expedition snapshot is active. The sole caller is `SpawnCoinOrHelperAmmo`, which already returns before starting coins when `dropDisabledMoney` is true. `RewardMath.StochasticRound` produces `floor(amount × sulfFactor)` plus one coin when a fresh roll is below the fractional part. `SpawnMoney`, Cousin/scripted payouts, wallet transactions, sales, refunds, insurance and the Church are untouched. Extra item draws never call this path.
- **Rare loot:** [RareLootPatch.cs](src/SulfurNGPlus/Passives/RareLootPatch.cs) wraps only the initial `Random.Range(0, totalWeight)` in `LootManager.SelectItemsFromTable`. It treats entries with `itemQuality >= Rare` as rare when their `ItemType` is neither `Weapon` nor `Quest`, using the same expanded `(int)lootWeight` ticket list built by vanilla. Native rare probability `p = rareWeight / totalWeight` becomes `target = min(1, p × rareLootFactor)`; a rounded ticket threshold assigns the original ticket to a group, and one additional within-group draw selects uniformly from that group's original ticket positions, preserving relative weights. All-weapon, quest-only, empty or single-group tables are unchanged. At factor 1 the native ticket and RNG stream are returned untouched. The rest of `SelectItemsFromTable`, including duplicate checks, luck-based common upgrade, `onLootTableRoll` and cooldowns, still runs.
- **Weapon XP:** a prefix on `InventoryItem.AddExperience(float)` mirror-checks vanilla throwable and melee exclusions, then scales positive finite XP for the active campaign snapshot. `Weapon.AddExperience` remains an unmodified forwarder; initial rank grants and loading/restoration use stats setup rather than this method. The only other native caller, `DevToolsManager.AddExperienceToCurrentWeapon`, is marked by a prefix so its 100-XP command is excluded for that frame. `Npc.DistributeExperience` remains the single earned-XP path, including its vanilla weapon attribution and bonus-XP calculations.
- **Availability and UI:** the Book now says drops, SULF and weapon XP apply on the next expedition while weapon quality remains a preview. On missing combat or reward hooks it shows the general expedition-hook error and still allows rank removal. Startup logs `rewards_hooks_ready source=native passive=4 ...` and `Expedition effects=ready (combat=True, rewards=True)`.
- **Diagnostics:** [Diagnostics.cs](src/SulfurNGPlus/Diagnostics.cs) adds a `rewards` export alongside `combat`: installed flags, active snapshot Sin, four factors, counters (`itemDropRolls`, `extraItemDraws`, `sulfAmountEvents`, `sulfCoinsAdded`, `rareSelectionsAdjusted`, `weaponXpEvents`, `weaponXpBonusAdded`), last before/after samples per key and hook errors. Debug **Reset counters** and slot binding clear both combat and reward samples.

### Verification and limits

Release build: zero warnings or errors. **263 tests passed**, including 33 [reward math cases](tests/SulfurNGPlus.Rules.Tests/RewardMathTests.cs) across all 41 Sin totals and two [transpiler fixtures](tests/SulfurNGPlus.Rules.Tests/RewardPatchTests.cs) for the loot-chance and rare-ticket transforms. [Smoke.ps1](tests/Smoke.ps1) passed against staged and installed 0.7.0 files: 25 hook signatures (7 profile/input, 8 campaign, 5 combat, 5 reward), eight IL sequences, three reflected reward helper signatures, three assembly fingerprints and seven startup probe entry points. Both plugins report 0.7.0 and all three installed DLL hashes match the build. The game was not launched.

- **Pending live verification:** Run L01–L04 and the controlled reward checks in the [Testing Guide](Testing%20Guide.txt), including the `rewards` diagnostics block. Actual native Harmony binding, RNG changes, loot and SULF counts, cooldowns, luck interactions and weapon XP are unverified in Unity.
- **Item-drop probability:** `item_drop_chance` currently records the saturated native probability and the uncapped target, not separate base/cap events. Extra draws are counted, not individually identified. The `GetCombinedTable(true)` extra draw can choose any allowed non-quest table type (weapons, equipment, gadgets, attachments, enchantments/oils, valuables), so exact realized loot mix needs live sampling. Immediate extra selection is skipped rather than substituting coins or ammo.
- **SULF:** scaling covers the delayed coin drops from `SpawnCoinOrHelperAmmo`; other `SpawnMoney` payouts are intentionally excluded. Coin frequency still varies with the native loot roll, which is intentionally scaled by item drop rate; only the coin amount is multiplied by the SULF factor.
- **Rare loot:** the target applies to the initial weighted ticket before vanilla duplicate/luck-upgrade logic, so final observed rare-or-better frequency can differ from `p × factor`; exclusions are a proposed `ItemType` interpretation and need real drop-table checks. The target uses a rounded integer ticket out of native total weight.
- **Weapon XP:** `InventoryItem.AddExperience` would also scale another mod's direct XP grant during an active expedition. The developer 100-XP path is suppressed by frame marker; no other native XP-granting callers were found. Earned XP still uses vanilla rank-up and max-rank behavior; extended ranks remain Phase 8.
- **No live Unity or gameplay verification** has been performed for any prior phase either. Phase 7 completion covers implementation, automated math/fixture tests, static compatibility checks, packaging and installation only.

## Maintaining this record

For each phase, update the roadmap and add a dated entry with the build version, implemented changes and source links, checks actually run, deployment status and remaining limitations. Record live results separately from offline checks. Keep planned work in the roadmap until implementation starts.

Related documents: [Functional design](Functional%20Design%20Document.txt) · [Technical design](Technical%20Design%20Document.md) · [Testing procedures](Testing%20Guide.txt)
