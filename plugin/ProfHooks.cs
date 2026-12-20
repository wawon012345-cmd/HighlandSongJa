// 止まりの原因を開発版で確かめる: このプラグインの外で動く、止まりの元と疑う処理の時間を数える。開発版（印 HSJ_PROF）だけ
//   ・TextMeshPro が日本語の字をアトラスに描き足す処理（TMP_FontAsset の TryAddCharacterInternal / TryAddCharacters / TryAddGlyphsToNewAtlasTexture / SetupNewAtlasTexture）
//   ・字を設定する処理（TMP_Text.text の set）。前と後を一番外側に置くので、XUnity の差し込み（訳への置き換え）の時間も含む
//   名前は「TMP.<処理名>」。Prof に足すので、prof_*.tsv と stops_*.tsv（止まったフレームの内訳）に出る
#if HSJ_PROF
using System;
using System.Reflection;
using HarmonyLib;
using TMPro;

namespace HighlandSongJa
{
    static class ProfHooks
    {
        static readonly string[] FontAssetMethods = { "TryAddCharacterInternal", "TryAddCharacters", "TryAddGlyphsToNewAtlasTexture", "SetupNewAtlasTexture" };
        static readonly string[] XuMethods = { "Update", "LateUpdate", "Hook_TextChanged", "Hook_TextChanged_WithResult", "Hook_ImageChanged", "Hook_ImageChangedOnComponent", "TranslateTexture" };

        internal static void Install(Harmony h)
        {
            var pre = new HarmonyMethod(typeof(ProfHooks), nameof(Pre)) { priority = Priority.First };
            var post = new HarmonyMethod(typeof(ProfHooks), nameof(Post)) { priority = Priority.Last };
            int n = 0;
            foreach (var m in typeof(TMP_FontAsset).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (Array.IndexOf(FontAssetMethods, m.Name) < 0 || m.IsAbstract || m.ContainsGenericParameters) continue;
                try { h.Patch(m, prefix: pre, postfix: post); n++; } catch (Exception e) { Plugin.I.Info("重さの数え: " + m.Name + " に付けられなかった " + e.Message); }
            }
            var setText = AccessTools.PropertySetter(typeof(TMP_Text), "text");
            if (setText != null) { try { h.Patch(setText, prefix: pre, postfix: post); n++; } catch (Exception e) { Plugin.I.Info("重さの数え: TMP_Text.text に付けられなかった " + e.Message); } }
            // 止まりの原因の候補: XUnity が地図などの画像（2048x2048 の PNG）を差し替えるときの読み込み（ImageConversion.LoadImage）
            foreach (var m in typeof(UnityEngine.ImageConversion).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "LoadImage") continue;
                try { h.Patch(m, prefix: pre, postfix: post); n++; } catch (Exception e) { Plugin.I.Info("重さの数え: LoadImage に付けられなかった " + e.Message); }
            }
            // XUnity の毎フレームの処理と、字・画像が変わったときの処理（訳への置き換え・画像の差し替え）
            var xu = AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.AutoTranslationPlugin");
            if (xu != null)
                foreach (var m in xu.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (Array.IndexOf(XuMethods, m.Name) < 0 || m.IsAbstract || m.ContainsGenericParameters) continue;
                    try { h.Patch(m, prefix: pre, postfix: post); n++; } catch (Exception e) { Plugin.I.Info("重さの数え: XUnity の " + m.Name + " に付けられなかった " + e.Message); }
                }
            Plugin.I.Info("重さの数え: TextMeshPro・画像の読み込み・XUnity の処理 " + n + " 個に付けた");
        }

        static void Pre(out long __state) { __state = Prof.Clock.ElapsedTicks; }
        static void Post(long __state, MethodBase __originalMethod)
        {
            var t = __originalMethod.DeclaringType;
            string head = t == typeof(UnityEngine.ImageConversion) ? "画像." : t != null && t.Name == "AutoTranslationPlugin" ? "XU." : "TMP.";
            Prof.Add(head + __originalMethod.Name, Prof.Clock.ElapsedTicks - __state);
        }
    }
}
#endif
