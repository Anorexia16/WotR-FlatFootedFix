# Pathfinder: WotR — Mode-Switch Flat-Footed Fix (FlatFootedFix)

![Game](https://img.shields.io/badge/Game-Pathfinder%3A%20Wrath%20of%20the%20Righteous-8B0000)
![Mod Loader](https://img.shields.io/badge/Loader-Unity%20Mod%20Manager%20(UMM)-blue)
![Save Compatibility](https://img.shields.io/badge/Save%20Compatibility-100%25%20Safe%20(Zero%20Save%20Data)-brightgreen)
![License](https://img.shields.io/badge/License-MIT-green)

**[简体中文](README.md) | English**

A lightweight, 100% save-safe **Unity Mod Manager (UMM)** bugfix patch for **Pathfinder: Wrath of the Righteous** dedicated solely to fixing a longstanding vanilla combat engine bug: **characters who have already acted in combat erroneously revert to being Flat-Footed (losing Dexterity and Dodge bonuses to AC, becoming vulnerable to Sneak Attacks, and losing Attacks of Opportunity) whenever you toggle between Real-Time With Pause (RTWP) and Turn-Based Mode (TBM) mid-combat**, along with a post-combat state leak in `UnitCombatState.Clear()`.

---

## Table of Contents

- [The Bug in Gameplay](#the-bug-in-gameplay)
- [Decompiled Root-Cause Analysis](#decompiled-root-cause-analysis)
- [How the Patch Works (Zero Double-Turn Exploits)](#how-the-patch-works-zero-double-turn-exploits)
- [Before vs. After Comparison](#before-vs-after-comparison)
- [Save & Mod Compatibility](#save--mod-compatibility)
- [Installation](#installation)
- [Building from Source](#building-from-source)
- [License](#license)

---

## The Bug in Gameplay

Under Pathfinder 1e rules, a combatant is **Flat-Footed** at the start of an encounter only **until they act (or reach their first initiative count)**. Once a character has acted in a fight, they should no longer be flat-footed due to initiative waiting. However, in vanilla *Wrath of the Righteous*, pressing `T` (or clicking the HUD toggle) to switch combat modes mid-fight triggers bugs in **both** directions:

1. **Real-Time → Turn-Based (`RTWP → TBM`)**:
   You start a fight in RTWP. Your frontliner finishes their initial initiative wait and exchanges blows for one or more rounds. You then press `T` to switch into Turn-Based Mode for tactical positioning—and suddenly **your frontliner becomes Flat-Footed again** until their first TBM turn comes up, losing all Dexterity/Dodge AC, eating full Sneak Attack damage from enemies, and failing to trigger Attacks of Opportunity (unless they have *Combat Reflexes*).
2. **Turn-Based → Real-Time (`TBM → RTWP`)**:
   You are in Round 3 of Turn-Based Mode. Your characters finish acting on their turns, and you press `T` to switch back to RTWP to clean up remaining enemies—and **every character who already acted in the current TBM round instantly becomes Flat-Footed for 3 to 6 seconds**, standing helpless against Sneak Attacks with Attacks of Opportunity disabled.

---

## Decompiled Root-Cause Analysis

Inspecting `Assembly-CSharp.dll` reveals that both flat-footed evaluation (`Kingmaker.RuleSystem.Rules.RuleCheckTargetFlatFooted.OnTrigger`) and Attack of Opportunity eligibility (`Kingmaker.Controllers.Combat.UnitCombatState.AttackOfOpportunity`) rely on `UnitCombatState.CanActInCombat`:

```csharp
// Vanilla Kingmaker.Controllers.Combat.UnitCombatState
public bool IsWaitingInitiative =>
    UnitHelper.GetRider(this.Unit) == null
    && (this.Cooldown.Initiative > 0f
        || (CombatController.IsInTurnBasedCombat() && !this.HadTurnInTMBCombat));

public bool CanActInCombat =>
    this.m_InCombat && (!this.IsWaitingInitiative || this.NotSurprised);
```

Inside `RuleCheckTargetFlatFooted.OnTrigger`, whenever `!Target.CombatState.CanActInCombat && !IgnoreVisibility` evaluates to `true`, the target is marked `IsFlatFooted = true`. Vanilla WotR contains **three interacting engine bugs** around these properties:

### Bug 1: Switching RTWP → Turn-Based (`HadTurnInTMBCombat` Is Never Updated in RTWP)

Across the entire `Assembly-CSharp.dll`, `UnitCombatState.HadTurnInTMBCombat = true` is **only** ever assigned in one method: `TurnBased.Controllers.CombatController.StartTurn`.

- During RTWP combat—even after a unit's initial `Cooldown.Initiative` has ticked down to `0f` and the unit has fought for multiple rounds—`HadTurnInTMBCombat` remains `false`.
- The instant the player toggles Turn-Based Mode ON mid-fight, `CombatController.IsInTurnBasedCombat()` becomes `true`. Consequently, `(IsInTurnBasedCombat() && !HadTurnInTMBCombat)` immediately flips to `true` and `CanActInCombat` flips to `false` (whenever `NotSurprised == false`), rendering **every combatant who already acted in RTWP flat-footed again**.

### Bug 2: Switching Turn-Based → RTWP (`CombatController.Disable()` Overloads `Cooldown.Initiative`)

When the player toggles Turn-Based Mode OFF mid-fight, `TurnBased.Controllers.CombatController.Disable()` converts the turn-based initiative queue into staggered `0..6s` RTWP delays by writing directly into **`Cooldown.Initiative`**:

```csharp
// Decompiled logic from TurnBased.Controllers.CombatController.Disable()
unit.CombatState.Cooldown.Initiative = (float)i * 6f / m_Units.Count;
if (!reachedCurrentTurn || unitInfo.Surprised)
{
    // Every unit that ALREADY acted in the current TBM round (indices before CurrentTurn) gets +6s!
    unit.CombatState.Cooldown.Initiative += 6f;
}
// After subtracting minInitiative across all units, already-acted units are left with ~3s..6s in Cooldown.Initiative!
```

Owlcat overloaded `Cooldown.Initiative` so `UnitCommandController.ShouldStartCommand` would hold back already-acted units until their next round in RTWP. However, setting `Cooldown.Initiative > 0f` also flips `IsWaitingInitiative` back to `true` and **`CanActInCombat` back to `false`**! Even in Round 5 after taking five full turns, switching to RTWP causes the engine to treat every unit that already acted this round as if they haven't rolled Round-1 initiative yet—inflicting up to **6 seconds of bogus Flat-Footed status and disabling Attacks of Opportunity**.

### Bug 3: Post-Combat State Leak in `UnitCombatState.Clear()`

When a unit exits combat (`UnitCombatState.LeaveCombat()` → `UnitCombatState.Clear()`), vanilla resets `Prepared`, `Initiative`, `NotSurprised`, `HitThisRound`, and `ExecutedAttackNumber`, but **forgets to reset `HadTurnInTMBCombat = false`**. Party members who fought a Turn-Based battle earlier on the same map carry a stale `HadTurnInTMBCombat == true` into subsequent encounters until an area transition destroys/recreates entities, creating asymmetric flat-footed behavior between companions and newly spawned enemies.

---

## How the Patch Works (Zero Double-Turn Exploits)

```mermaid
flowchart TD
    A["Unit Enters Combat (JoinCombat)"] --> B{"Finished Initial Round-1 Initiative or Acted?"}
    B -- "No (Has not reached Round-1 turn yet)" --> C["HadTurnInTMBCombat = false"]
    C --> D["Remains legitimately Flat-Footed in Round 1"]
    B -- "Yes (RTWP init reached 0 / Command acted / TBM turn started)" --> E["Set HadTurnInTMBCombat = true"]
    E --> F{"Mid-Combat Mode Switch"}
    F -- "RTWP to Turn-Based" --> G["IsWaitingInitiative is false (No bogus Flat-Footed)"]
    F -- "Turn-Based to RTWP" --> H["Transpiler decouples Defense/AoO from Action Pacing"]
    H --> H1["Not Flat-Footed + Keeps AoO + Still waits next-round cooldown"]
    G --> I["Combat Ends (UnitCombatState.Clear)"]
    H1 --> I
    I --> J["Reset HadTurnInTMBCombat = false (No cross-fight leak)"]
```

This mod addresses only the flat-footed and AoO bugs above using minimal Harmony hooks and a stack-neutral IL Transpiler:

1. **Tracking RTWP Initiative Completion & Actions**:
   - `UnitCombatCooldownsController.TickOnUnit` (`[HarmonyPostfix]`): In RTWP, as soon as a `Prepared` combatant finishes its initial Round-1 `Cooldown.Initiative <= 0f` countdown, marks `HadTurnInTMBCombat = true`.
   - `UnitCombatState.HandleUnitCommandDidAct` (`[HarmonyPostfix]`): Marks `HadTurnInTMBCombat = true` whenever a combatant executes an action command in combat.
   - `CombatController.HandleCombatStart` (`[HarmonyPrefix]`, only when `isPartyCombatStateChanged == false`, i.e., switching into TBM mid-combat): Synchronizes `HadTurnInTMBCombat = true` for all combatants whose initial RTWP initiative wait has already elapsed. Units **still** in their initial Round-1 `Cooldown.Initiative > 0f` wait keep `false` and remain legitimately flat-footed in TBM until their first turn.
2. **Decoupling Next-Round Action Pacing from Flat-Footed / AoO Checks (Anti-Exploit)**:
   - Applies a `[HarmonyTranspiler]` **exclusively** to `RuleCheckTargetFlatFooted.OnTrigger` and `UnitCombatState.AttackOfOpportunity`, replacing `cs.CanActInCombat` with `CanActOrAlreadyActedInCombat(cs)` (which returns `true` when `cs.IsInCombat && cs.HadTurnInTMBCombat`).
   - **Leaves `UnitCommandController.ShouldStartCommand` untouched**: Characters who already acted in the current TBM round **still wait their full `3..6s` stagger timer before starting their next active action in RTWP** (preventing any mode-toggle double-turn exploit), while retaining their rightful Dexterity/Dodge AC and Attacks of Opportunity during that wait.
3. **Cleaning Up on Combat Exit**:
   - `UnitCombatState.Clear` (`[HarmonyPostfix]`): Resets `HadTurnInTMBCombat = false` when leaving combat so every new encounter starts cleanly.

---

## Before vs. After Comparison

| Combat Scenario | Vanilla Behavior | Patched Behavior (`FlatFootedFix`) |
| :--- | :--- | :--- |
| Round 1 start: high-initiative enemy attacks before low-initiative unit's first action | Flat-Footed | **Flat-Footed** (matches PF1e rules) |
| Fighting in RTWP after initial initiative elapsed, then pressing `T` to enter Turn-Based | Already-acted units **revert to Flat-Footed** & lose AoOs | **Not Flat-Footed** & retain AoOs |
| Pressing `T` immediately at RTWP start while initial `Cooldown.Initiative > 0` | Unacted units are Flat-Footed | **Unacted units stay Flat-Footed**; acted units are normal |
| Finishing a unit's turn in Turn-Based Mode, then pressing `T` to switch to RTWP | Already-acted units **become Flat-Footed for 3–6s** & lose AoOs | **Not Flat-Footed**, retain AoOs, and properly wait out next-round action pacing (no free turns) |
| Starting a second encounter on the same map after a previous Turn-Based fight | Party members leak stale `HadTurnInTMBCombat = true` | **Cleanly reset to `false`** on combat exit |

---

## Save & Mod Compatibility

- **100% Save-Safe**: Pure runtime code patch. Modifies **zero** Blueprints and writes **zero** data into `.zks` save files. Safe to install, toggle in UMM, or uninstall mid-playthrough at any time without affecting saves.
- **Mod Compatibility**: Verified bytecode-clean alongside major community mods:
  - **ToyBox (`0ToyBox0`)**
  - **TabletopTweaks (`TTT-Core` / `TTT-Base`)**
  - **BubbleBuffs / ModMenu / VisualAdjustments2**

---

## Installation

1. Ensure [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21) is installed and pointed to your *Pathfinder: Wrath of the Righteous* directory.
2. Download the latest `.zip` archive from the **Releases** page.
3. Open **Unity Mod Manager** → switch to the **Mods** tab → drag and drop the `.zip` archive into the window (or extract the folder into `<GameDirectory>/Mods/`).
4. Launch the game. Press `Ctrl + F10` in-game to toggle the fix in UMM at any time.

---

## Building from Source

Requirements: Visual Studio 2022 (or MSBuild Build Tools targeting `.NET Framework 4.8`) and a local installation of *Pathfinder: Wrath of the Righteous*.

```powershell
# Override WrathInstallDir if your game is installed in a custom directory
msbuild FlatFootedFix.csproj /p:Configuration=Release /p:WrathInstallDir="E:\SteamLibrary\steamapps\common\Pathfinder Second Adventure"
```

The compiled assembly will be generated under `bin/Release/`.

---

## License

Distributed under the [MIT License](LICENSE). Free to use, fork, and integrate into community bugfix packs.
