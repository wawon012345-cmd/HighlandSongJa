// A Highland Song の言語を決める MOD
//  - cfg の [Language] Language = Auto / en / <BepInEx\Translation にある言語のフォルダ>
//    Auto は PC の言語（表示言語）で決める。その言語のフォルダが無ければ English
//  - [Language] ShowLanguageMenu = true なら、設定画面の Graphics の見出しの前に Language の見出しと項目を出す
//    選んだ言語は cfg に書き、次の起動から効く
//  - English のときは XUnity.AutoTranslator を初期化させない（訳も画像の差し替えも止まる）。
//    日本語化の MOD（local.highlandsongja）は Current を見て、ja 以外なら動かない
//  - それ以外の言語のときは XUnity の Language をその言語にして起動させる
//    （AutoTranslatorConfig.ini の値は XUnity が読んだあとのメモリの上だけで変える）
//  - レジストリには書かない
//
// GUID を "a." で始めるのは、BepInEx が依存の無いプラグインを GUID の順（大文字小文字を区別しない）に
// 読むため（BepInEx.Bootstrap.Chainloader の SortedDictionary と Utility.TopologicalSort）。
// XUnity（gravydevsupreme.xunity.autotranslator）より先に読まれないと止められない。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace HighlandSongLanguage
{
    [BepInPlugin(Guid, "HighlandSongLanguage", "0.1.11")]
    public class LanguagePlugin : BaseUnityPlugin
    {
        public const string Guid = "a.highlandsong.language";
        const string XuGuid = "gravydevsupreme.xunity.autotranslator";

        /// <summary>この起動で使う言語（"en" か Translation のフォルダ名）。日本語化の MOD が読む</summary>
        public static string Current = "en";

        static LanguagePlugin I;
        ConfigEntry<string> _language;
        ConfigEntry<bool> _showMenu;
        ConfigEntry<bool> _speaker;
        ConfigEntry<bool> _noXu;      // XUnity を外したときの重さを測る試し（日本語化の MOD は動かしたまま XUnity だけ起動させない）   // 話者名を表示する（日本語化の MOD が ShowSpeakerNames を読む）
        /// <summary>話者名を出すか（設定画面のチェック。すぐ効く）</summary>
        public static bool ShowSpeakerNames { get { return HasI && I._speaker != null && I._speaker.Value; } }
        // BepInEx.cfg の HideManagerGameObject = false（入れたばかりの初めの値）だと、起動の直後に本体の部品が消される。
        //   Unity の == は消された部品を null と見るので、I == null だと設定画面に言語の項目を足さなかった。C# の参照として比べる
        static bool HasI => !ReferenceEquals(I, null);
        string[] _codes;      // Auto, en, その他（並びは Auto／en／フォルダ名の順）
        string[] _labels;     // 設定画面に出す名前

        // 原文に切り替えた（XUnity の訳を切った。Alt+T・自動確認の原文の写真）ときは、
        //   「言語設定」の字も原文の「Language」に戻す（上の IgnoreTextComponent で XUnity の切り替えから外れていて、日本語のまま残っていた）
        static System.Reflection.FieldInfo _xuCur, _xuMode;
        // 本体の部品が消されても動くように、毎フレームの処理は消されない部品（Ticker）から呼ぶ
        class Ticker : MonoBehaviour { void Update() { if (HasI) I.Tick(); } }

        void Tick()
        {
            var tmp = MenuPatch._ignored;
            if (tmp == null || !tmp.gameObject.activeInHierarchy || MenuPatch._jaLabel == null) return;
            try
            {
                if (_xuCur == null)
                {
                    var tp = AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.AutoTranslationPlugin");
                    if (tp == null) return;
                    _xuCur = AccessTools.Field(tp, "Current"); _xuMode = AccessTools.Field(tp, "_isInTranslatedMode");
                }
                var cur = _xuCur.GetValue(null);
                if (cur == null) return;
                string want = (bool)_xuMode.GetValue(cur) ? MenuPatch._jaLabel : "Language";
                if (tmp.text != want) tmp.text = want;
            }
            catch (Exception e) { Logger.LogError("言語設定の字の切り替えで失敗 " + e); MenuPatch._jaLabel = null; }
        }

        void Awake()
        {
            I = this;
            var tick = new GameObject("HSL_Ticker"); tick.hideFlags = HideFlags.HideAndDontSave; DontDestroyOnLoad(tick); tick.AddComponent<Ticker>();
            var langs = FindLanguages();
            _codes = new[] { "Auto", "en" }.Concat(langs).ToArray();
            _labels = _codes.Select(Label).ToArray();

            _language = Config.Bind("Language", "Language", "Auto",
                new ConfigDescription("使う言語。Auto は PC の言語で決める（その言語の訳が無ければ English）。次の起動から効く",
                    new AcceptableValueList<string>(_codes)));
            _showMenu = Config.Bind("Language", "ShowLanguageMenu", true,
                "true なら設定画面の Graphics の見出しの前に Language の見出しと項目を出す");
            _speaker = Config.Bind("Language", "ShowSpeakerNames", false, "true なら台詞の訳の前に話者名（（ヘイミッシュ）など）を出す。日本語のときだけ効く（英語には未対応）。話し手は 音声の名前 → 吹き出しの話し手 → 英文（台本で話し手が 1 人に決まる文）の順に決める。決まらない字幕（No. など）には付かない。設定画面の Show speaker names でも切り替えられる");

            _noXu = Config.Bind("Test", "WithoutXUnity", false, "試し用。true なら言語が日本語でも XUnity.AutoTranslator を起動させない（画面の文字と絵は原文のまま。字幕など日本語化の MOD の機能は動く）。重さを比べるため");
            Current = Decide(_language.Value, langs);
            Logger.LogInfo("言語: 設定 " + _language.Value + " → " + Current
                + "（PC の言語 " + CultureInfo.CurrentUICulture.Name + " / " + Application.systemLanguage
                + "、訳のある言語 " + (langs.Length == 0 ? "なし" : string.Join(",", langs)) + "）");

            var harmony = new Harmony(Guid);
            PatchXUnity(harmony);
            try { harmony.PatchAll(typeof(MenuPatch)); }
            catch (Exception e) { Logger.LogError("設定画面への差し込みに失敗 " + e); }
        }

        // BepInEx\Translation\<言語> のうち en 以外
        static string[] FindLanguages()
        {
            try
            {
                var dir = Path.Combine(Paths.BepInExRootPath, "Translation");
                if (!Directory.Exists(dir)) return new string[0];
                return Directory.GetDirectories(dir).Select(Path.GetFileName)
                    .Where(n => !n.Equals("en", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch { return new string[0]; }
        }

        static string Decide(string setting, string[] langs)
        {
            if (!setting.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                return setting.Equals("en", StringComparison.OrdinalIgnoreCase) || langs.Contains(setting) ? setting : "en";
            // PC の言語: まず表示言語（ja-JP → ja-JP、ja）、だめなら Unity の systemLanguage（Japanese → ja）
            var names = new List<string>();
            var ui = CultureInfo.CurrentUICulture;
            names.Add(ui.Name); names.Add(ui.TwoLetterISOLanguageName);
            try
            {
                var sys = Application.systemLanguage.ToString();
                foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
                    if (c.EnglishName == sys) names.Add(c.TwoLetterISOLanguageName);
            }
            catch { }
            foreach (var n in names)
                foreach (var l in langs)
                    if (string.Equals(n, l, StringComparison.OrdinalIgnoreCase)) return l;
            return "en";
        }

        static string Label(string code)
        {
            if (code == "Auto") return "Auto";
            if (code == "en") return "English";
            try { return new CultureInfo(code).EnglishName; } catch { return code; }
        }

        // XUnity の BepInEx 側の Awake の前に割り込む
        void PatchXUnity(Harmony harmony)
        {
            if (Chainloader.PluginInfos.ContainsKey(XuGuid))
            {
                Logger.LogWarning("XUnity が先に読まれている。言語の切り替えは効かない（GUID の順を確かめること）");
                return;
            }
            try
            {
                var file = Directory.GetFiles(Paths.PluginPath, "XUnity.AutoTranslator.Plugin.BepInEx.dll", SearchOption.AllDirectories).FirstOrDefault();
                if (file == null) { Logger.LogInfo("XUnity が無い"); return; }
                // BepInEx も同じ場所を Assembly.LoadFile で読むので、同じアセンブリになる
                var asm = Assembly.LoadFile(file);
                var tp = asm.GetType("XUnity.AutoTranslator.Plugin.BepInEx.AutoTranslatorPlugin");
                var awake = AccessTools.Method(tp, "Awake");
                harmony.Patch(awake, prefix: new HarmonyMethod(typeof(LanguagePlugin), nameof(XuAwakePrefix)));
                Logger.LogInfo("XUnity の起動に割り込む用意をした");
            }
            catch (Exception e) { Logger.LogError("XUnity への割り込みに失敗 " + e); }
        }

        static bool XuAwakePrefix(BaseUnityPlugin __instance)
        {
            if (I._noXu.Value && Current != "en")
            {
                I.Logger.LogWarning("試し（[Test] WithoutXUnity = true）: XUnity.AutoTranslator を起動しない");
                __instance.enabled = false;
                return false;
            }
            if (Current == "en")
            {
                I.Logger.LogInfo("English なので XUnity.AutoTranslator を起動しない");
                __instance.enabled = false;
                return false;
            }
            try
            {
                var prefs = (ExIni.IniFile)AccessTools.Property(__instance.GetType(), "Preferences").GetValue(__instance, null);
                var key = prefs["General"]["Language"];
                if (key.Value != Current)
                {
                    I.Logger.LogInfo("XUnity の Language を " + key.Value + " → " + Current + " にして起動する");
                    key.Value = Current;
                }
            }
            catch (Exception e) { I.Logger.LogError("XUnity の Language を変えられなかった " + e); }
            return true;
        }

        // 設定画面: Graphics の見出しの前に Language の見出しと項目を足す（見出し Language＝言語、項目 Language＝言語設定）
        [HarmonyPatch]
        static class MenuPatch
        {
            static bool _inside;

            [HarmonyPatch(typeof(SettingsScreen), "AddSubHeader")]
            [HarmonyPrefix]
            static void Prefix(SettingsScreen __instance, string text)
            {
                if (_inside || text != "Graphics" || !HasI || !I._showMenu.Value) return;
                _inside = true;
                try
                {
                    AccessTools.Method(typeof(SettingsScreen), "AddSubHeader").Invoke(__instance, new object[] { "Language" });
                    int idx = Math.Max(0, Array.FindIndex(I._codes, c => c.Equals(I._language.Value, StringComparison.OrdinalIgnoreCase)));
                    Action<string> onChange = label =>
                    {
                        int i = Array.IndexOf(I._labels, label);
                        if (i < 0) return;
                        I._language.Value = I._codes[i];   // cfg に書く（BepInEx が保存する）。次の起動から効く
                        I.Logger.LogInfo("言語の設定を " + I._codes[i] + " にした（次の起動から）");
                    };
                    AccessTools.Method(typeof(SettingsScreen), "AddPicker").Invoke(__instance,
                        new object[] { "Language", I._labels, I._labels[idx], onChange, null });
                    // 見出しも項目も英語は "Language" で、XUnity は字が同じだと同じ訳にする。
                    // 項目の名だけ、訳の表の "Language setting" の行の訳を当てる（English のときは "Language" のまま）
                    if (Current != "en")
                    {
                        var controls = (System.Collections.IList)AccessTools.Field(typeof(SettingsScreen), "_controls").GetValue(__instance);
                        var picker = controls[controls.Count - 1];
                        var label = (SLayout)AccessTools.Field(picker.GetType(), "_label").GetValue(picker);
                        SetItemLabel(label.textMeshPro);
                    }
                    // 話者名を表示する。日本語のときだけ出す（名前を付ける処理は日本語化の MOD にしか無い。英語には未対応）
                    if (Current.Equals("ja", StringComparison.OrdinalIgnoreCase))
                        AccessTools.Method(typeof(SettingsScreen), "AddToggle").Invoke(__instance, new object[] { "Show speaker names", I._speaker.Value,
                            (Action<bool>)(v => { I._speaker.Value = v; I.Logger.LogInfo("話者名の表示を " + v + " にした"); }) });
                    // 言語はすぐには切り替わらないので、言語の下（日本語のときは話者名の下）に赤字で知らせる。
                    //   設定画面の説明文の部品（SettingsScreen.AddInfoText）を使う
                    string note = Current.Equals("ja", StringComparison.OrdinalIgnoreCase)
                        ? "再起動後に言語が日本語（英語）になります。\n（英語に切り替えると話者表示のオプションは無くなります）"
                        : "After restarting the game, the language will change to Japanese (English).\n(If you switch to English, the speaker names option will no longer be available, and its button will disappear.)";
                    AccessTools.Method(typeof(SettingsScreen), "AddInfoText").Invoke(__instance, new object[] { "<color=#D03A2A>" + note + "</color>" });
                }
                catch (Exception e) { I.Logger.LogError("Language の項目を足せなかった " + e); }
                finally { _inside = false; }
            }

            // XUnity を使うのはこの中だけ（English のときは XUnity が動いていないので呼ばない）
            static void SetItemLabel(TMPro.TMP_Text tmp)
            {
                var t = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                string s;
                if (t != null && t.TryTranslate("Language setting", out s))
                {
                    t.IgnoreTextComponent(tmp);
                    _ignored = tmp;
                    _jaLabel = s;
                    tmp.text = s;
                }
            }

            // 設定画面の項目の部品は閉じると置き場に戻り、次に開いたとき別の項目に使い回される（SettingsScreen.RemoveContent → ReturnToPool）。
            //   上の IgnoreTextComponent の印が残ったまま「Weather and Environment」に使われ、XUnity が訳さなかった
            //   （2 回目に開いた設定だけ英語。1 回目の「言語設定」と同じ部品）。片付ける前に印を外す
            internal static TMPro.TMP_Text _ignored;
            internal static string _jaLabel;

            [HarmonyPatch(typeof(SettingsScreen), "RemoveContent")]
            [HarmonyPrefix]
            static void RemoveContentPrefix()
            {
                if (_ignored == null) return;
                try { XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default?.UnignoreTextComponent(_ignored); }
                catch (Exception e) { I.Logger.LogError("言語設定の字の印を外せなかった " + e); }
                _ignored = null;
            }

            // 2026-12-26 チェックの項目を作るたびに「薄い」印（disabled）を外す（元のゲームの不具合の直し。AltControlsFix 0.3.0 と同じ）
            //   設定の項目は部品を使い回し（Prototype は最後に戻した物から先に使う）、Setup は disabled を戻さない。
            //   「Easier music rhythms」が ON だと「Single jump button only」の部品が薄くなり、2 回目に開いた設定（プレイ中）で別の項目に移る。
            //   MOD なしでは Alternative gamepad controls、この MOD が「Show speaker names」を足すと数がずれて「少し乱暴な言葉づかいを許可」が薄くなる
            //   （12-26 Steam の写真で確認）。Single jump はこの後でゲームが disabled を設定し直す（SettingsScreen.cs 299 行）。
            //   AltControlsFix と両方入れても、同じ値を入れるだけなので害はない
            [HarmonyPatch(typeof(SettingsScreen), "AddToggle")]
            [HarmonyPostfix]
            static void AddTogglePostfix(SettingToggle __result)
            {
                try { if (__result != null && __result.disabled) __result.disabled = false; }
                catch (Exception e) { I.Logger.LogError("項目の薄い印を外せなかった " + e); }
            }
        }
    }
}
