# SULFUR NG+ — Development status

**Last updated:** 26 December 2026 · **Installed build:** 0.4.0 · **Next:** Phase 5, awaiting approval

The installed plugin includes campaign tracking, local NG+ profiles and developer tools. NG+1 recognition runs independently of developer mode. Positive-Sin progression is restricted to developer-modified profiles with developer mode enabled while combat modifiers and rewards are pending. **Unity startup and in-game behavior remain unverified.**

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| 1 | Build environment, core plugin and startup diagnostics | 0.1.0 installed; offline checks passed |
| 2 | Sin, rewards, weapon calculations and progression rules | 0.2.0 installed; 151 tests passed |
| 3 | Per-slot profiles, developer menu and logging | 0.3.0 installed; 168 tests passed; live checks pending |
| 4 | Campaign events, Witch unlock, departures, resume and area credit | 0.4.0 installed; 191 tests passed; live checks pending |
| 5 | Church NPC and player configuration panel | Planned |
| 6 | Combat, healing, enemy density and elite spawns | Planned |
| 7 | Passive loot, currency and weapon XP bonuses | Planned |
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

## Maintaining this record

For each phase, update the roadmap and add a dated entry with the build version, implemented changes and source links, checks actually run, deployment status and remaining limitations. Record live results separately from offline checks. Keep planned work in the roadmap until implementation starts.

Related documents: [Functional design](Functional%20Design%20Document.txt) · [Technical design](Technical%20Design%20Document.md) · [Testing procedures](Testing%20Guide.txt)
