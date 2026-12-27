using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using QuickLocalization.Core;
using UnityEngine;
using UnityModManagerNet;

namespace QuickLocalization
{
    internal static class UmmLocalization
    {
        private static Dictionary<string, UmmText> _packs = new Dictionary<string, UmmText>();
        private static readonly HashSet<MethodInfo> Patched = new HashSet<MethodInfo>();
        private static readonly UmmText Empty = new UmmText();
        [ThreadStatic] private static UnityModManager.ModEntry _entry;
        [ThreadStatic] private static UmmText _current;

        internal static void Reload(Harmony harmony)
        {
            _packs = UmmText.Index(Main.LoadedTextsByKey);
            if (harmony == null || !RuntimeStringTracker.IsZhCnLocale) return;
            foreach (var mod in UnityModManager.modEntries)
            {
                if (mod?.Info?.Id == null || mod == Main.ModEntry || mod.OnGUI == null ||
                    (!_packs.ContainsKey(mod.Info.Id) && !RuntimeStringTracker.RecordingEnabled)) continue;
                foreach (var callback in mod.OnGUI.GetInvocationList())
                    Patch(harmony, callback.Method, nameof(Enter), nameof(Leave));
            }
            if (Patched.Count == 0) return;
            // Patch before GUILayout calculates size. String overloads also route through Do*.
            foreach (var type in new[] { typeof(GUILayout), typeof(GUI) })
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                switch (method.Name)
                {
                    case "DoButton": case "DoRepeatButton": case "DoBox": case "DoLabel": case "DoToggle":
                    case "Box": case "Toolbar": case "SelectionGrid": break;
                    default: continue;
                }
                var args = method.GetParameters();
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].ParameterType == typeof(GUIContent) && i <= 3)
                        Patch(harmony, method, "Content" + i);
                    if (args[i].ParameterType == typeof(GUIContent[]) && (i == 1 || i == 2))
                        Patch(harmony, method, "Grid" + i);
                }
            }
            // TTT and ModKit draw checkboxes directly via GUIStyle.Draw.
            foreach (var typeName in new[] { "TabletopTweaks.Core.UMMTools.Private.UI", "ModKit.Private.UI" })
            {
                var ui = AccessTools.TypeByName(typeName);
                if (ui != null) Patch(harmony, AccessTools.Method(ui, "LabelContent", new[] { typeof(string) }), nameof(Title));
            }
        }

        private static void Patch(Harmony harmony, MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null || !Patched.Add(method)) return;
            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(UmmLocalization), prefix),
                    finalizer: finalizer == null ? null : new HarmonyMethod(typeof(UmmLocalization), finalizer));
            }
            catch (Exception ex)
            {
                Main.Logger.Warning($"UMM 菜单汉化跳过 {method}: {ex.Message}");
            }
        }

        private static void Enter(UnityModManager.ModEntry __0, out UnityModManager.ModEntry __state)
        {
            __state = _entry;
            Select(__0);
        }

        private static void Leave(UnityModManager.ModEntry __state) => Select(__state);

        private static void Select(UnityModManager.ModEntry entry)
        {
            _entry = entry;
            _current = null;
            if (entry?.Info?.Id == null || !Main.Enabled || !RuntimeStringTracker.IsZhCnLocale) return;
            if (!_packs.TryGetValue(entry.Info.Id, out _current) && RuntimeStringTracker.RecordingEnabled)
                _current = Empty;
        }

        private static void Missing(string source) => RuntimeStringTracker.RecordUmm(_entry.Info, source);
        private static string Translate(string text) =>
            _current.Translate(text, RuntimeStringTracker.RecordingEnabled ? Missing : null);

        private static void Title(ref string __0)
        {
            if (_current != null) __0 = Translate(__0);
        }

        private static GUIContent Localize(GUIContent original)
        {
            if (original == null) return null;
            string text = Translate(original.text), tooltip = Translate(original.tooltip);
            return text == original.text && tooltip == original.tooltip ? original :
                new GUIContent(original) { text = text, tooltip = tooltip };
        }

        private static void Content0(ref GUIContent __0) { if (_current != null) __0 = Localize(__0); }
        private static void Content1(ref GUIContent __1) { if (_current != null) __1 = Localize(__1); }
        private static void Content2(ref GUIContent __2) { if (_current != null) __2 = Localize(__2); }
        private static void Content3(ref GUIContent __3) { if (_current != null) __3 = Localize(__3); }
        private static void Grid1(ref GUIContent[] __1) { if (_current != null && __1 != null) __1 = Array.ConvertAll(__1, Localize); }
        private static void Grid2(ref GUIContent[] __2) { if (_current != null && __2 != null) __2 = Array.ConvertAll(__2, Localize); }
    }
}
