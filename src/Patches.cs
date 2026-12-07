using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Controllers.Combat;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic.Commands.Base;
using TurnBased.Controllers;

namespace FlatFootedFix
{
    internal static class Patches
    {
        /// <summary>
        /// Fixes vanilla oversight where UnitCombatState.Clear() (called on LeaveCombat) forgot to reset HadTurnInTMBCombat.
        /// </summary>
        [HarmonyPatch(typeof(UnitCombatState), "Clear")]
        public static class UnitCombatState_Clear_Patch
        {
            [HarmonyPostfix]
            public static void Postfix(UnitCombatState __instance)
            {
                if (Main.Enabled && Main.Settings.EnablePostCombatCleanup && __instance != null)
                {
                    __instance.HadTurnInTMBCombat = false;
                }
            }
        }

        /// <summary>
        /// Marks HadTurnInTMBCombat = true as soon as a unit executes an action in combat (e.g. in RTWP),
        /// so switching RTWP -> Turn-Based never reverts an already-acted combatant back to flat-footed.
        /// </summary>
        [HarmonyPatch(typeof(UnitCombatState), nameof(UnitCombatState.HandleUnitCommandDidAct))]
        public static class UnitCombatState_HandleUnitCommandDidAct_Patch
        {
            [HarmonyPostfix]
            public static void Postfix(UnitCombatState __instance, UnitCommand command)
            {
                if (!Main.Enabled || !Main.Settings.EnableRtwpToTbmFix || __instance == null || !__instance.IsInCombat)
                    return;

                if (command != null && command.Executor == __instance.Unit)
                {
                    __instance.HadTurnInTMBCombat = true;
                }
            }
        }

        /// <summary>
        /// Marks HadTurnInTMBCombat = true in RTWP the moment a prepared unit finishes its initial Round-1 Cooldown.Initiative wait.
        /// </summary>
        [HarmonyPatch]
        public static class UnitCombatCooldownsController_TickOnUnit_Patch
        {
            public static MethodBase TargetMethod()
            {
                Type t = AccessTools.TypeByName("Kingmaker.Controllers.Combat.UnitCombatCooldownsController");
                return t != null ? AccessTools.Method(t, "TickOnUnit", new[] { typeof(UnitEntityData) }) : null;
            }

            [HarmonyPostfix]
            public static void Postfix([HarmonyArgument(0)] UnitEntityData unit)
            {
                if (!Main.Enabled || !Main.Settings.EnableRtwpToTbmFix || unit == null || !unit.IsInCombat)
                    return;

                UnitCombatState cs = unit.CombatState;
                if (cs != null
                    && cs.Prepared
                    && !cs.HadTurnInTMBCombat
                    && !CombatController.IsInTurnBasedCombat()
                    && cs.Cooldown != null
                    && cs.Cooldown.Initiative <= 0f)
                {
                    cs.HadTurnInTMBCombat = true;
                }
            }
        }

        /// <summary>
        /// Fixes RTWP -> Turn-Based switch (HandleCombatStart with isPartyCombatStateChanged == false):
        /// preserves non-flat-footed state for all combatants whose initial RTWP initiative wait already elapsed.
        /// </summary>
        [HarmonyPatch(typeof(CombatController), "HandleCombatStart")]
        public static class TurnBasedCombatController_HandleCombatStart_Patch
        {
            [HarmonyPrefix]
            public static void Prefix([HarmonyArgument(0)] bool isPartyCombatStateChanged)
            {
                if (!Main.Enabled || !Main.Settings.EnableRtwpToTbmFix || isPartyCombatStateChanged)
                    return;

                var units = Game.Instance?.State?.Units;
                if (units == null)
                    return;

                foreach (UnitEntityData u in units)
                {
                    if (u == null || u.Destroyed || !u.IsInCombat)
                        continue;

                    UnitCombatState cs = u.CombatState;
                    if (cs != null && cs.Prepared && cs.Cooldown != null && cs.Cooldown.Initiative <= 0f)
                    {
                        cs.HadTurnInTMBCombat = true;
                    }
                }
            }
        }

        /// <summary>
        /// Fixes Turn-Based -> RTWP switch (CombatController.Disable writes next-round stagger delay into Cooldown.Initiative):
        /// prevents RuleCheckTargetFlatFooted and AttackOfOpportunity from treating combatants who ALREADY acted in combat
        /// (HadTurnInTMBCombat == true) as flat-footed, while keeping UnitCommandController's next-round action pacing intact.
        /// </summary>
        [HarmonyPatch]
        public static class FlatFootedAndAoo_CanActInCombat_Patch
        {
            private static readonly MethodInfo GetCanActInCombat =
                AccessTools.PropertyGetter(typeof(UnitCombatState), nameof(UnitCombatState.CanActInCombat));

            private static readonly MethodInfo ReplacementHelper =
                AccessTools.Method(typeof(FlatFootedAndAoo_CanActInCombat_Patch), nameof(CanActOrAlreadyActedInCombat));

            public static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(RuleCheckTargetFlatFooted), nameof(RuleCheckTargetFlatFooted.OnTrigger));
                yield return AccessTools.Method(typeof(UnitCombatState), nameof(UnitCombatState.AttackOfOpportunity));
            }

            public static bool CanActOrAlreadyActedInCombat(UnitCombatState cs)
            {
                if (cs == null)
                    return false;

                if (cs.CanActInCombat)
                    return true;

                if (Main.Enabled && Main.Settings.EnableTbmToRtwpFix && cs.IsInCombat && cs.HadTurnInTMBCombat)
                    return true;

                return false;
            }

            [HarmonyTranspiler]
            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                var codes = new List<CodeInstruction>(instructions);
                int replaced = 0;

                for (int i = 0; i < codes.Count; i++)
                {
                    if (codes[i].Calls(GetCanActInCombat))
                    {
                        var replacement = new CodeInstruction(OpCodes.Call, ReplacementHelper);
                        if (codes[i].labels != null && codes[i].labels.Count > 0)
                        {
                            replacement.labels.AddRange(codes[i].labels);
                        }
                        if (codes[i].blocks != null && codes[i].blocks.Count > 0)
                        {
                            replacement.blocks.AddRange(codes[i].blocks);
                        }
                        codes[i] = replacement;
                        replaced++;
                    }
                }

                if (replaced == 0)
                {
                    Main.LogError($"Transpiler found 0 get_CanActInCombat calls in {original?.Name}!");
                }
                else
                {
                    Main.Log($"Patched {original?.DeclaringType?.Name}.{original?.Name} ({replaced} site).");
                }

                return codes;
            }
        }
    }
}
