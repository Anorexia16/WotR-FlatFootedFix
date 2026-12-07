using System;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace FlatFootedFix
{
    public static class Main
    {
        public static bool Enabled { get; private set; }
        public static Settings Settings { get; private set; }
        public static UnityModManager.ModEntry ModEntry { get; private set; }

        private static Harmony s_Harmony;

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            ModEntry = modEntry;
            Settings = UnityModManager.ModSettings.Load<Settings>(modEntry);

            modEntry.OnToggle = OnToggle;
            modEntry.OnGUI = OnGUI;
            modEntry.OnSaveGUI = OnSaveGUI;
            modEntry.OnUnload = OnUnload;

            s_Harmony = new Harmony(modEntry.Info.Id);
            try
            {
                s_Harmony.PatchAll(typeof(Main).Assembly);
            }
            catch (Exception ex)
            {
                LogError("Harmony PatchAll failed", ex);
                return false;
            }

            return true;
        }

        private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            Enabled = value;
            return true;
        }

        private static bool OnUnload(UnityModManager.ModEntry modEntry)
        {
            s_Harmony?.UnpatchAll(modEntry.Info.Id);
            return true;
        }

        private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
        {
            Settings.Save(modEntry);
        }

        private static void OnGUI(UnityModManager.ModEntry modEntry)
        {
            Settings.EnableRtwpToTbmFix = GUILayout.Toggle(
                Settings.EnableRtwpToTbmFix,
                " 修复「即时制 → 回合制」切换时已出手角色变回措手不及 (Fix RTWP → Turn-Based Flat-Footed)");
            Settings.EnableTbmToRtwpFix = GUILayout.Toggle(
                Settings.EnableTbmToRtwpFix,
                " 修复「回合制 → 即时制」切换时已行动角色变措手不及并丢借机攻击 (Fix Turn-Based → RTWP Flat-Footed & AoO)");
            Settings.EnablePostCombatCleanup = GUILayout.Toggle(
                Settings.EnablePostCombatCleanup,
                " 修复脱离战斗时漏重置 HadTurnInTMBCombat 残留标记 (Reset HadTurnInTMBCombat on Combat Exit)");
        }

        public static void Log(string message)
        {
            ModEntry?.Logger?.Log($"[FlatFootedFix] {message}");
        }

        public static void LogError(string message, Exception ex = null)
        {
            if (ex != null)
                ModEntry?.Logger?.Error($"[FlatFootedFix] {message}: {ex}");
            else
                ModEntry?.Logger?.Error($"[FlatFootedFix] {message}");
        }
    }
}
