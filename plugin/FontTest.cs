// 試し: フォントのファイルからゲームの字の日本語フォントを作れるか（既定はオフ）
// フォントのファイル（Windows の .ttc の何番目か・MOD に同梱する .ttf）から、ゲームの字（TextMeshPro）用の日本語フォントを
// 実行中に作れるかを確かめる。[FontTest] Enabled = true のときだけ動く（既定は false）。
//   方法 1: Windows に入っているフォントを名前で開いた Font から作る（Font.CreateDynamicFontFromOSFont）
//   方法 2: new Font(ファイルの場所) から作る
//   方法 3: 中身の無い Font を作り、TMP がそれを読むとき（FontEngine.LoadFontFace(Font, ...)）だけ
//           ファイルの場所と書体番号から読むように差し替える（FontEngine.LoadFontFace(string, int, int)）
// 結果: ログ（BepInEx\LogOutput.log の「フォント試験」）と、作れたフォントで見本を出した画面 shots\<時刻>_フォント試験.png
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace HighlandSongJa
{
    static class FontTest
    {
        internal static ConfigEntry<bool> Enabled;
        static ConfigEntry<string> Fonts;
        static ConfigEntry<string> Sample;
        static ConfigEntry<float> ShowSeconds;

        // 方法 3 の Font → （ファイル, 書体番号）
        static readonly Dictionary<Font, KeyValuePair<string, int>> FileFonts = new Dictionary<Font, KeyValuePair<string, int>>();
        static int _redirected;

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("FontTest", "Enabled", false, "試し: フォントのファイルからゲームの字の日本語フォントを作れるか試す（起動 5 秒後、結果はログと shots の画面）");
            Fonts = cfg.Bind("FontTest", "Fonts",
                @"UD Digi Kyokasho NP-R|UD Digi Kyokasho NP-R|C:\Windows\Fonts\UDDigiKyokashoN-R.ttc|1",  // 公開に向けて手元の PC のパスを既定から外した
                "試すフォント。「表示名|Windows のフォント名|ファイル|書体番号」を ; でつなぐ（Windows のフォント名が空なら方法 1 は飛ばす）");
            Sample = cfg.Bind("FontTest", "Sample", "日本語の表示テスト、すべての流れの上に。小さいっ・ッ「霊」1880 Begin", "見本の文");
            ShowSeconds = cfg.Bind("FontTest", "ShowSeconds", 60f, "見本を出しておく秒数");
        }

        static void Log(string s) { Plugin.I.Info("フォント試験: " + s); }

        static bool LoadFontFacePrefix(Font font, int pointSize, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            __result = FontEngine.LoadFontFace(f.Key, pointSize, f.Value);
            _redirected++;
            return false;
        }

        static bool LoadFontFacePrefix1(Font font, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            __result = FontEngine.LoadFontFace(f.Key, 90, f.Value);
            _redirected++;
            return false;
        }

        static bool LoadFontFacePrefix3(Font font, int pointSize, int faceIndex, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            __result = FontEngine.LoadFontFace(f.Key, pointSize, f.Value);
            _redirected++;
            return false;
        }

        // 作った TMP フォントに見本の字を足してみて、足せた数・足せなかった字を書く
        static TMP_FontAsset Try(string label, Func<Font> make)
        {
            try
            {
                var font = make();
                if (font == null) { Log(label + ": Font を作れなかった"); return null; }
                var err = FontEngine.LoadFontFace(font, 90);
                Log(label + ": FontEngine.LoadFontFace(Font, 90) = " + err);
                var fa = TMP_FontAsset.CreateFontAsset(font, 90, 9, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
                if (fa == null) { Log(label + ": CreateFontAsset が null"); return null; }
                fa.name = "HSJ " + label;
                string missing;
                bool all = fa.TryAddCharacters(Sample.Value, out missing);
                Log(label + $": TryAddCharacters 全部={all} 足せなかった字=[{missing}] 字の数={fa.characterTable.Count} 顔={fa.faceInfo.familyName} {fa.faceInfo.styleName}");
                return fa.characterTable.Count > 0 ? fa : null;
            }
            catch (Exception e) { Log(label + ": 失敗 " + e); return null; }
        }

        internal static IEnumerator Run(Harmony harmony, string shotDir)
        {
            yield return new WaitForSecondsRealtime(5f);
            Log("開始");
            try
            {
                var t = typeof(FontEngine);
                harmony.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font), typeof(int) }), new HarmonyMethod(typeof(FontTest), nameof(LoadFontFacePrefix)));
                harmony.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font) }), new HarmonyMethod(typeof(FontTest), nameof(LoadFontFacePrefix1)));
                harmony.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font), typeof(int), typeof(int) }), new HarmonyMethod(typeof(FontTest), nameof(LoadFontFacePrefix3)));
                Log("FontEngine.LoadFontFace(Font, ...) の差し替えを入れた");
            }
            catch (Exception e) { Log("差し替えを入れられなかった " + e); }

            var made = new List<KeyValuePair<string, TMP_FontAsset>>();
            foreach (var entry in Fonts.Value.Split(';'))
            {
                var p = entry.Split('|');
                if (p.Length < 4) continue;
                string name = p[0], os = p[1], file = p[2];
                int face; int.TryParse(p[3], out face);
                Log($"--- {name}（Windows の名前 [{os}]、ファイル {file} 書体 {face}、ファイルあり={File.Exists(file)}）");
                if (os.Length > 0)
                {
                    var a = Try("方法1 " + name, () => Font.CreateDynamicFontFromOSFont(os, 90));
                    if (a != null) made.Add(new KeyValuePair<string, TMP_FontAsset>("方法1 " + name, a));
                }
                if (File.Exists(file))
                {
                    var b = Try("方法2 " + name, () => new Font(file));
                    if (b != null) made.Add(new KeyValuePair<string, TMP_FontAsset>("方法2 " + name, b));
                    int before = _redirected;
                    var c = Try("方法3 " + name, () => { var f = new Font("HSJ_file_" + name); FileFonts[f] = new KeyValuePair<string, int>(file, face); return f; });
                    Log($"方法3 {name}: 差し替えが効いた回数 {_redirected - before}");
                    if (c != null) made.Add(new KeyValuePair<string, TMP_FontAsset>("方法3 " + name, c));
                }
            }

            // 作れたフォントで見本を画面の上に出す（ゲームの一番手前）
            GameObject root = null;
            try
            {
                root = new GameObject("HSJ FontTest");
                UnityEngine.Object.DontDestroyOnLoad(root);
                var canvas = root.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32000;
                float y = -40f;
                foreach (var kv in made)
                {
                    var go = new GameObject(kv.Key);
                    go.transform.SetParent(root.transform, false);
                    var tx = go.AddComponent<TextMeshProUGUI>();
                    tx.font = kv.Value;
                    tx.fontSize = 40 * Screen.height / 1080f;
                    tx.color = Color.white;
                    tx.enableWordWrapping = false;
                    tx.text = kv.Key + "： " + Sample.Value;
                    var rt = tx.rectTransform;
                    rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
                    rt.pivot = new Vector2(0, 1);
                    rt.anchoredPosition = new Vector2(40f, y);
                    rt.sizeDelta = new Vector2(Screen.width - 80f, 60f);
                    y -= 70f * Screen.height / 1080f;
                }
                Log($"見本を出した: {made.Count} 個");
            }
            catch (Exception e) { Log("見本を出せなかった " + e); }

            yield return new WaitForSecondsRealtime(2f);
            Directory.CreateDirectory(shotDir);
            var shot = Path.Combine(shotDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_フォント試験.png");
            ScreenCapture.CaptureScreenshot(shot);
            Log("画面を撮った " + shot);
            yield return new WaitForSecondsRealtime(ShowSeconds.Value);
            if (root != null) UnityEngine.Object.Destroy(root);
            Log("終わり");
        }
    }
}
