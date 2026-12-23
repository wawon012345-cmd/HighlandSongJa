// 確認用の自動操作（既定はオフ）
// 1) 起動時のタイミング調整画面を最初の起動だけにする機能は、単機能の MOD
//    HighlandSongCalibration（plugin_calib）へ移した。ここには無い
// 2) 確認用の自動操作（[AutoCheck] Enabled = true のときだけ。既定は false）
//    起動して StartDelaySeconds 待つ → 日記を開く → 5 つのタブを順に開いて画面を撮る（BepInEx\plugins\HighlandSongJa\shots\）→ ゲームを終わる
//    調整画面は出さない（調整画面の MOD の Mode に関係なく）
using System;
using System.Collections;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace HighlandSongJa
{
    static class Calibration
    {
        internal static ConfigEntry<bool> AutoCheck;
        internal static ConfigEntry<float> StartDelay;
        internal static ConfigEntry<float> TabDelay;
        internal static ConfigEntry<bool> QuitAfter;
        internal static ConfigEntry<bool> EnterGame;
        internal static ConfigEntry<string> NarrowTest;
        internal static ConfigEntry<float> GameSeconds;
        internal static ConfigEntry<float> GameShotInterval;
        internal static ConfigEntry<bool> Variants;
        internal static ConfigEntry<bool> CatalogOn;
        internal static ConfigEntry<bool> ResetFlow;
        internal static ConfigEntry<bool> Chosen;   // 選んだ場面だけ 訳・原文 で撮る
        internal static ConfigEntry<bool> SettingsShot;
        internal static ConfigEntry<bool> AllPages;
        internal static ConfigEntry<bool> KeepCalibration;
        internal static string ShotDir;   // 自動確認の写真の置き場（ヘッドホンの画面の写真にも使う）

        internal static void Bind(ConfigFile cfg)
        {
            AutoCheck = cfg.Bind("AutoCheck", "Enabled", false,
                "確認用の自動操作: 起動 → 日記を開く → 5 つのタブを撮る → 終わる（調整画面は出さない）");
            StartDelay = cfg.Bind("AutoCheck", "StartDelaySeconds", 25f, "起動してから日記を開くまでの秒数");
            TabDelay = cfg.Bind("AutoCheck", "TabDelaySeconds", 3f, "タブを開いてから画面を撮るまでの秒数");
            QuitAfter = cfg.Bind("AutoCheck", "QuitAfter", true, "撮り終えたらゲームを終わる");
            NarrowTest = cfg.Bind("AutoCheck", "NarrowTest", "", "試し: 日記の山々を撮ったあと、ゲール語名の後ろにこの字を足してもう 1 枚撮る（空なら撮らない。訳のファイルは変えない）");
            EnterGame = cfg.Bind("AutoCheck", "EnterGame", false, "日記のあと、タイトルの最初の項目（Begin / Continue）を実行してゲームの中を撮る");
            GameSeconds = cfg.Bind("AutoCheck", "GameSeconds", 60f, "ゲームの中を撮る長さ（秒）");
            GameShotInterval = cfg.Bind("AutoCheck", "GameShotIntervalSeconds", 5f, "ゲームの中を撮る間隔（秒）");
            Variants = cfg.Bind("AutoCheck", "Variants", true,
                "タイトルと日記の各タブで、訳（フォントあり）のほかに 訳（フォントなし）・原文 も撮る。山々ではゲール語名の出し方 4 つも撮る（font_tryout で比べる）");
            CatalogOn = cfg.Bind("AutoCheck", "Catalog", false,
                "日記を開いたとき、発見・山々・持ち物・地図の全種類の文とアイコンを shots\\一覧\\ に書き出す（font_tryout の一覧の場面用）");
            KeepCalibration = cfg.Bind("AutoCheck", "KeepCalibration", false, "自動確認の間も調整画面を飛ばさない（調整画面の流れの確認用）");
            AllPages = cfg.Bind("AutoCheck", "AllPages", false, "日記の各見出しの全ページ・全般の調整画面・クレジットを撮る（撮り分けは無し）");
            SettingsShot = cfg.Bind("AutoCheck", "SettingsShot", false, "タイトルを撮ったあと設定画面を開いて撮る（言語の項目の確認用）");
            Chosen = cfg.Bind("AutoCheck", "Chosen", false,
                "選んだ場面だけを 訳（フォントあり）と原文 で撮る。名前に番号（font_tryout の並び）: 01 ジャンプのタイミング調整・04 タイトル・16 設定・17-20 キーの割り当て・21-23 クレジット → 続きからゲームに入り 09-13 日記の 5 見出し・14 フォトモード・15 そのオプション（ヘッドホン・詩は起動の途中で撮る）");
            ResetFlow = cfg.Bind("AutoCheck", "ResetFlow", false,
                "確かめ用: 撮り分けの代わりに、タイトルの山々 → ゲームを完全にリセット → タイトルの山々 → はじめる → ゲームの中の山々 を撮る");
        }

        // font_tryout で場面ごとに 原文 / 訳（フォントあり）/ 訳（フォントなし）を比べる。
        //   撮った写真 <名前>.png の後に、同じ画面を <名前>@ゲール_<出し方>.png（山々だけ）・<名前>@訳フォント無.png・<名前>@原文.png で撮る
        //   訳（フォントなし）: このプラグインのフォントの付け替えを一時的に戻す（ElementFonts.Suspended）
        //   原文: さらに XUnity の訳を止める（Alt+T と同じ ToggleTranslation）。ゲール語名も原文にする。撮り終えたら全部元に戻す
        static Type XuType() { return AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.AutoTranslationPlugin"); }

        internal static bool XuSetTranslated(bool on)
        {
            try
            {
                var tp = XuType();
                var cur = tp == null ? null : AccessTools.Field(tp, "Current").GetValue(null);
                if (cur == null) { Debug.LogError("HighlandSongJa AutoCheck: XUnity が見つからない"); return false; }
                bool now = (bool)AccessTools.Field(tp, "_isInTranslatedMode").GetValue(cur);
                if (now != on) AccessTools.Method(tp, "ToggleTranslation").Invoke(cur, null);
                Debug.Log("HighlandSongJa AutoCheck: XUnity の訳 " + (on ? "入" : "切"));
                return true;
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa AutoCheck: XUnity の切り替えで失敗 " + e); return false; }
        }

        static IEnumerator ShootVariants(string png, bool peaks)
        {
            if (!Variants.Value) yield break;
            string stem = png.Substring(0, png.Length - 4);
            if (peaks)
            {
                string keep = GaelicName.Mode;
                foreach (var m in new[] { "game", "original", "kana", "both", "ruby" })   // ruby を足した
                {
                    GaelicName.SetMode(m);
                    yield return new WaitForSecondsRealtime(1.5f);
                    ElementDump.ShotSheet(stem + "@ゲール_" + m + ".png");
                    yield return new WaitForSecondsRealtime(1f);
                }
                GaelicName.SetMode(keep);
                yield return new WaitForSecondsRealtime(1f);
            }
            ElementFonts.Suspended = true;
            yield return new WaitForSecondsRealtime(2f);
            ElementDump.ShotSheet(stem + "@訳フォント無.png");
            yield return new WaitForSecondsRealtime(1f);
            bool xu = XuSetTranslated(false);
            GaelicName.ShowOriginal = true;
            yield return new WaitForSecondsRealtime(2f);
            if (xu) ElementDump.ShotSheet(stem + "@原文.png");
            yield return new WaitForSecondsRealtime(1f);
            if (xu) XuSetTranslated(true);
            GaelicName.ShowOriginal = false;
            ElementFonts.Suspended = false;
            yield return new WaitForSecondsRealtime(2f);
            Debug.Log("HighlandSongJa AutoCheck: 撮り分けた " + stem);
        }

        // 全般から開いた調整画面（Context.Manual）のボタンは「終える」。
        //   英語はタイトルと同じ "Continue" で訳の表では分けられないので、訳の表の "Finish calibration" の行の訳を当てる。
        //   起動時（SplashScreenAuto）はゲームが毎回 "Skip" を入れ直すので、そちらは XUnity の訳のまま
        [HarmonyPatch(typeof(LatencyCalibrator), nameof(LatencyCalibrator.Show))]
        [HarmonyPostfix]
        static void CalibratorShowPostfix(LatencyCalibrator __instance, LatencyCalibrator.Context context)
        {
            if (context != LatencyCalibrator.Context.Manual) return;
            try
            {
                var tmp = (TMPro.TMP_Text)AccessTools.Field(typeof(LatencyCalibrator), "_continueButtonText").GetValue(__instance);
                var t = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                string s;
                if (tmp != null && t != null && t.TryTranslate("Finish calibration", out s))
                {
                    _finishTmp = tmp; _finishJa = s;
                    tmp.text = ElementFonts.XuTranslating() ? s : FinishEn;
                }
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa 調整画面のボタン: " + e); }
        }

        // 原文に切り替えても『ESC：終える』のままになる件: 上の字は XUnity を通さずに書くので、XUnity の原文への切り替え（Alt+T・原文の写真）で戻らない。
        //   Plugin.Update から毎フレーム呼び、XUnity の訳が切れているときはゲームの英文（LatencyCalibrator.Show が入れる "Continue"）に戻す
        const string FinishEn = "Continue";
        static TMPro.TMP_Text _finishTmp; static string _finishJa;
        internal static void FinishLabelTick()
        {
            if (_finishTmp == null || !_finishTmp.isActiveAndEnabled) return;
            string want = ElementFonts.XuTranslating() ? _finishJa : FinishEn;
            if (_finishTmp.text != want) _finishTmp.text = want;
        }

        // 調整画面を最初の起動だけにする機能は単機能の MOD（HighlandSongCalibration）へ移した。
        //   ここは確認用の自動操作の間だけ調整画面を飛ばす（Priority.Last で最後に答えを決める）
        [HarmonyPatch(typeof(LatencyCalibrator), nameof(LatencyCalibrator.shouldPerformLaunchCalibration), MethodType.Getter)]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        static bool ShouldCalibratePrefix(ref bool __result)
        {
            if (AutoCheck != null && AutoCheck.Value && !KeepCalibration.Value) { __result = false; return false; }
            return true;
        }

        internal static IEnumerator AutoCheckRoutine(string shotDir)
        {
            Directory.CreateDirectory(shotDir);
            ShotDir = shotDir;
            Debug.Log("HighlandSongJa AutoCheck: 開始（" + StartDelay.Value + " 秒待つ）");
            if (Chosen.Value) Runner.Co(PoemShots(shotDir));   // 詩は起動の途中に出るので、待つ間に別に撮る
            yield return new WaitForSecondsRealtime(StartDelay.Value);
            // 起動が遅いと、25 秒ではまだ詩の画面だった（タイトル・調整・設定の後ろに詩が写った）。
            //   Chosen では、詩の画面（OpeningQuote の SLayout）の濃さが 0 になるまで待ち（最長 180 秒）、タイトルが出るのを 4 秒待つ。
            //   「詩が出てから 24 秒」待っても、まだ詩だった（詩は 24 秒より長く出ている）
            if (Chosen.Value)
            {
                float w0 = Time.unscaledTime;
                while (_quoteAt < 0f && Time.unscaledTime - w0 < 240f) yield return null;
                float w1 = Time.unscaledTime;
                while (Time.unscaledTime - w1 < 180f)
                {
                    var oq = UnityEngine.Object.FindObjectOfType<OpeningQuote>();
                    var ol = oq == null ? null : oq.GetComponent<SLayout>();
                    if (oq == null || !oq.gameObject.activeInHierarchy || (ol != null && ol.groupAlpha <= 0.001f && Time.unscaledTime - _quoteAt > 5f)) break;
                    yield return null;
                }
                yield return new WaitForSecondsRealtime(4f);
                Note("詩が消えるのを待った（詩が出てから " + (_quoteAt >= 0f ? (Time.unscaledTime - _quoteAt).ToString("F1") + " 秒" : "出なかった") + "）");
            }
            var jc = MonoSingleton<JournalController>.instance;
            if (jc == null) { Debug.LogError("HighlandSongJa AutoCheck: 日記が無い"); yield break; }
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            if (Chosen.Value)
            {
                yield return ChosenRoutine(shotDir, stamp, jc);
                if (QuitAfter.Value) { Debug.Log("HighlandSongJa AutoCheck: 終わる"); Application.Quit(); }
                yield break;
            }
            if (ResetFlow.Value)
            {
                yield return ResetFlowRoutine(shotDir, stamp, jc);
                if (QuitAfter.Value) { Debug.Log("HighlandSongJa AutoCheck: 終わる"); Application.Quit(); }
                yield break;
            }
            ElementDump.Snapshot("タイトル");   // 要素の書き出し（切のときは何もしない）
            ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_0_タイトル.png"));
            yield return new WaitForSecondsRealtime(1f);
            yield return ShootVariants(Path.Combine(shotDir, stamp + "_0_タイトル.png"), false);
            if (SettingsShot.Value) { yield return ShootSettings(shotDir, stamp); yield return ShootSettings(shotDir, stamp, "0c_設定_2回目"); }   // 2 回開く（項目の部品の使い回しの不具合の確認）
            if (AllPages.Value) { yield return AllPagesRoutine(shotDir, stamp, jc); if (QuitAfter.Value) { Debug.Log("HighlandSongJa AutoCheck: 終わる"); Application.Quit(); } yield break; }
            jc.Open(true);
            if (CatalogOn.Value)
            {
                yield return new WaitForSecondsRealtime(2f);
                try { Catalog.Export(Path.Combine(shotDir, "一覧")); }
                catch (Exception e) { Debug.LogError("HighlandSongJa 一覧: 失敗 " + e); }
            }
            var tryChange = AccessTools.Method(typeof(JournalController), "TryChangeSection");
            foreach (JournalSection sec in Enum.GetValues(typeof(JournalSection)))
            {
                tryChange.Invoke(jc, new object[] { sec });
                yield return new WaitForSecondsRealtime(TabDelay.Value);
                ElementDump.Snapshot("日記_" + sec);
                string p = Path.Combine(shotDir, stamp + "_" + ((int)sec + 1) + "_" + sec + ".png");
                ElementDump.ShotSheet(p);
                Debug.Log("HighlandSongJa AutoCheck: 撮った " + p);
                yield return new WaitForSecondsRealtime(1f);
                yield return ShootVariants(p, sec.ToString() == "Peaks");
                // 横に縮める（長体）の試し: 山々のゲール語名の後ろに NarrowTest の字を足して撮る（画面の字だけ。訳のファイルは変えない）
                if (sec.ToString() == "Peaks" && !string.IsNullOrEmpty(NarrowTest.Value))
                {
                    int n = 0;
                    foreach (var t in UnityEngine.Object.FindObjectsOfType<TMPro.TMP_Text>())
                        if (t.isActiveAndEnabled && t.name == "Gaelic Name") { t.text = t.text + NarrowTest.Value; n++; }
                    Debug.Log("HighlandSongJa AutoCheck: 縮める試し " + n + " 個");
                    yield return new WaitForSecondsRealtime(1.5f);
                    ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_2b_Peaks_縮.png"));
                    yield return new WaitForSecondsRealtime(1f);
                }
            }
            if (EnterGame.Value) yield return EnterGameRoutine(shotDir, stamp, jc);
            if (QuitAfter.Value)
            {
                Debug.Log("HighlandSongJa AutoCheck: 終わる");
                Application.Quit();
            }
        }

        // 日記の各見出しの全ページ（見開きごと）→ 全般の調整画面 → クレジット（3 秒ごと）を撮る
        static IEnumerator AllPagesRoutine(string shotDir, string stamp, JournalController jc)
        {
            var tryChange = AccessTools.Method(typeof(JournalController), "TryChangeSection");
            var turn = AccessTools.Method(typeof(JournalController), "TurnPage");
            var fSec = AccessTools.Field(typeof(JournalController), "_section");
            var fLeft = AccessTools.Field(typeof(JournalController), "_currentLeftPageIdx");
            var fBusy = AccessTools.Field(typeof(JournalController), "_pageTurnActive");
            jc.Open(true);
            yield return new WaitForSecondsRealtime(2f);
            foreach (JournalSection sec in Enum.GetValues(typeof(JournalSection)))
            {
                tryChange.Invoke(jc, new object[] { sec });
                yield return new WaitForSecondsRealtime(TabDelay.Value);
                for (int page = 1; page <= 40; page++)
                {
                    string p = Path.Combine(shotDir, stamp + "_P" + ((int)sec + 1) + "_" + sec + "_" + page.ToString("00") + ".png");
                    ElementDump.ShotSheet(p);
                    yield return new WaitForSecondsRealtime(1f);
                    int left = (int)fLeft.GetValue(jc);
                    turn.Invoke(jc, new object[] { 1 });
                    float w = 0f;
                    do { yield return new WaitForSecondsRealtime(0.5f); w += 0.5f; } while ((bool)fBusy.GetValue(jc) && w < 5f);
                    yield return new WaitForSecondsRealtime(1f);
                    if ((JournalSection)fSec.GetValue(jc) != sec || (int)fLeft.GetValue(jc) == left) break;   // 次の見出しへ移った・最後のページ
                }
                Debug.Log("HighlandSongJa AutoCheck: 全ページを撮った " + sec);
            }
            // 全般の調整画面（日記の「全般」から開くのと同じ Manual）
            jc.Close();
            yield return new WaitForSecondsRealtime(1.5f);
            var lc = MonoSingleton<LatencyCalibrator>.instance;
            if (lc != null)
            {
                lc.Show(LatencyCalibrator.Context.Manual);
                yield return new WaitForSecondsRealtime(3f);
                ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_Q_調整画面.png"));
                yield return new WaitForSecondsRealtime(1f);
                lc.Hide();
                yield return new WaitForSecondsRealtime(2f);
            }
            // クレジット（タイトルから開くのと同じ TitleScreen）。終わるか 240 秒まで 3 秒ごとに撮る
            var cr = MonoSingleton<Credits>.instance;
            if (cr != null)
            {
                cr.Show(CreditsContext.TitleScreen);
                float t = 0f; int n = 0;
                yield return new WaitForSecondsRealtime(2f);
                while (cr.visible && t < 240f)
                {
                    ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_R_クレジット_" + (++n).ToString("00") + ".png"));
                    yield return new WaitForSecondsRealtime(3f); t += 3f;
                }
                if (cr.visible) cr.Hide(true);
                Debug.Log("HighlandSongJa AutoCheck: クレジット " + n + " 枚");
            }
        }

        // 設定画面を開いて撮り、閉じる
        static IEnumerator ShootSettings(string shotDir, string stamp, string name = "0b_設定")
        {
            var ss = MonoSingleton<SettingsScreen>.instance;
            if (ss == null) { Debug.LogError("HighlandSongJa AutoCheck: 設定画面が無い"); yield break; }
            ss.Show();
            yield return new WaitForSecondsRealtime(2f);
            string p = Path.Combine(shotDir, stamp + "_" + name + ".png");
            ElementDump.ShotSheet(p);
            Debug.Log("HighlandSongJa AutoCheck: 撮った " + p);
            yield return new WaitForSecondsRealtime(1f);
            ss.Hide();
            yield return new WaitForSecondsRealtime(1f);
        }

        // 言語が ja 以外で日本語化が止まっているときの確認用: タイトルと設定画面だけ撮って終わる
        internal static IEnumerator LanguageOffCheck(string shotDir)
        {
            Directory.CreateDirectory(shotDir);
            Debug.Log("HighlandSongJa AutoCheck（日本語化は停止中）: 開始（" + StartDelay.Value + " 秒待つ）");
            yield return new WaitForSecondsRealtime(StartDelay.Value);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_0_タイトル.png"));
            yield return new WaitForSecondsRealtime(1f);
            yield return ShootSettings(shotDir, stamp);
            if (QuitAfter.Value) { Debug.Log("HighlandSongJa AutoCheck: 終わる"); Application.Quit(); }
        }

        // セーブをどけた状態で、リセットの前後とゲームの中の日記の山々を撮る
        //   1) タイトルの山々 2) 設定の「Reset game completely」と同じ処理（Launcher.ResetCompletely。確認の画面は通らない）→ タイトルに戻るのを待って山々
        //   3) タイトルの最初の項目（はじめる）→ 5 秒ごとに撮りながら、日記が開けるようになったら山々を撮る（180 秒まで）
        static IEnumerator ResetFlowRoutine(string shotDir, string stamp, JournalController jc)
        {
            var tryChange = AccessTools.Method(typeof(JournalController), "TryChangeSection");
            Func<string, IEnumerator> peaks = name => ShootPeaks(jc, tryChange, Path.Combine(shotDir, stamp + "_" + name + ".png"));
            ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_R1_タイトル.png"));
            yield return new WaitForSecondsRealtime(1f);
            yield return peaks("R1_タイトルの山々");
            Debug.Log("HighlandSongJa AutoCheck: ゲームを完全にリセット（Launcher.ResetCompletely）");
            Game.loaded = false;
            MonoSingleton<Launcher>.instance.ResetCompletely();
            float w = 0f;
            yield return new WaitForSecondsRealtime(3f);
            while (!Game.loaded && w < 90f) { yield return new WaitForSecondsRealtime(1f); w += 1f; }
            Debug.Log("HighlandSongJa AutoCheck: リセットの読み込み " + (Game.loaded ? "済み" : "90 秒で済まない") + "（" + w + " 秒）");
            yield return new WaitForSecondsRealtime(5f);
            ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_R2_リセット後のタイトル.png"));
            yield return new WaitForSecondsRealtime(1f);
            yield return peaks("R2_リセット後の山々");
            var ts = MonoSingleton<TitleScreen>.instance;
            var opt = ts == null ? null : AccessTools.Field(typeof(TitleScreen), "_currentOption").GetValue(ts) as SettingButton;
            if (opt == null) { Debug.LogError("HighlandSongJa AutoCheck: タイトルの項目が無い"); yield break; }
            Debug.Log("HighlandSongJa AutoCheck: タイトルの最初の項目を実行（" + opt.name + "）");
            opt.Trigger();
            int n = 0;
            for (float t = 0; t < 180f; t += 5f)
            {
                yield return new WaitForSecondsRealtime(5f);
                n++;
                ElementDump.ShotSheet(Path.Combine(shotDir, stamp + "_R3_g" + n.ToString("00") + ".png"));
                // プレイヤーがキーで日記を開ける状態か（ゲームの Update と同じ条件 canShowAndNotAlreadyVisible）
                bool can = (bool)AccessTools.Property(typeof(JournalController), "canShowAndNotAlreadyVisible").GetValue(jc, null);
                if (can && t >= 20f)
                {
                    Debug.Log("HighlandSongJa AutoCheck: ゲームの中で日記を開ける（" + (t + 5f) + " 秒）");
                    yield return peaks("R3_ゲームの中の山々");
                    yield break;
                }
                Debug.Log("HighlandSongJa AutoCheck: 日記はまだ開けない（" + (t + 5f) + " 秒）");
            }
            Debug.LogError("HighlandSongJa AutoCheck: 180 秒で日記が開かなかった");
        }

        static IEnumerator ShootPeaks(JournalController jc, System.Reflection.MethodInfo tryChange, string png)
        {
            jc.Open(true);
            yield return new WaitForSecondsRealtime(2f);
            foreach (JournalSection sec in Enum.GetValues(typeof(JournalSection)))
                if (sec.ToString() == "Peaks") tryChange.Invoke(jc, new object[] { sec });
            yield return new WaitForSecondsRealtime(TabDelay.Value);
            ElementDump.Snapshot(Path.GetFileNameWithoutExtension(png));
            ElementDump.ShotSheet(png);
            Debug.Log("HighlandSongJa AutoCheck: 撮った " + png);
            yield return new WaitForSecondsRealtime(1f);
            jc.Close();
            yield return new WaitForSecondsRealtime(2f);
        }

        // ゲームの中の画面の確認: 日記を閉じ、タイトルの最初の項目（Begin / Continue）を実行し、
        // GameSeconds の間 GameShotInterval ごとに画面を撮る（操作はしない）
        // ---- 選んだ場面だけを 訳（フォントあり）と 原文 で撮る（Chosen）
        static float _quoteAt = -1f;
        [HarmonyPatch(typeof(OpeningQuote), nameof(OpeningQuote.Show))]
        [HarmonyPostfix]
        static void QuoteShownPostfix() { _quoteAt = Time.unscaledTime; }

        // クレジットは毎フレーム自分で流れる（Credits.Update）。撮る間だけ止めて、位置はこちらで決める
        static bool _freezeCredits;
        [HarmonyPatch(typeof(Credits), "Update")]
        [HarmonyPrefix]
        static bool CreditsUpdatePrefix() { return !_freezeCredits; }

        // 原文の写真では、このプラグインの重ね書き（詩の縦書き・字幕。HSJ_Overlay）も隠す
        static GameObject _overlay;
        static void OverlayVisible(bool on)
        {
            if (_overlay == null) _overlay = GameObject.Find("HSJ_Overlay");
            if (_overlay != null) _overlay.SetActive(on);
        }

        internal static void OriginalMode(bool on, ref bool xu)
        {
            if (on) { ElementFonts.Suspended = true; xu = XuSetTranslated(false); GaelicName.ShowOriginal = true; OverlayVisible(false); }
            else { if (xu) XuSetTranslated(true); GaelicName.ShowOriginal = false; ElementFonts.Suspended = false; OverlayVisible(true); }
        }

        // 撮り直しのログ（BepInEx の LogOutput.log）が途中で切れて残らないことがあった。撮る記録は shots にも書く
        static void Note(string s, bool err = false)
        {
            if (err) Debug.LogError("HighlandSongJa AutoCheck: " + s); else Debug.Log("HighlandSongJa AutoCheck: " + s);
            try { if (ShotDir != null) File.AppendAllText(Path.Combine(ShotDir, "AutoCheck_記録.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n"); }
            catch { }
        }

        // 画面の出る動き（SLayout.Animate）が終わるまで待つ。設定画面が 2 秒で出きらず、出る前に撮っていた
        static IEnumerator WaitShown(SLayout lay, string what, float timeout = 20f)
        {
            float t0 = Time.unscaledTime; int frames = 0;
            while ((lay.isAnimating || lay.groupAlpha < 0.999f) && Time.unscaledTime - t0 < timeout) { frames++; yield return null; }
            for (int i = 0; i < 10; i++) yield return null;
            Note(what + " が出た: " + (Time.unscaledTime - t0).ToString("F1") + " 秒 " + frames + " フレーム 濃さ " + lay.groupAlpha.ToString("F2") + (lay.isAnimating ? "（まだ動いている）" : ""));
        }

        // 訳（フォントあり）を撮り、原文に切り替えて <名前>@原文.png を撮り、元に戻す
        static IEnumerator ShootTwo(string png, string snap = null)
        {
            if (snap != null) ElementDump.Snapshot(snap);
            ElementDump.ShotSheet(png);
            yield return new WaitForSecondsRealtime(1f);
            bool xu = false;
            OriginalMode(true, ref xu);
            yield return new WaitForSecondsRealtime(2f);
            if (xu) ElementDump.ShotSheet(png.Substring(0, png.Length - 4) + "@原文.png");
            yield return new WaitForSecondsRealtime(1f);
            OriginalMode(false, ref xu);
            yield return new WaitForSecondsRealtime(2f);
            Note("訳と原文を撮った " + Path.GetFileName(png) + (xu ? "" : "（原文は撮れなかった: XUnity の切り替えが無い）"));
        }

        // 冒頭の詩: 出てから 12 秒で消え始める（SplashSequence の待ちは実時間で、ゲームの時間を止めても止まらない）ので、
        //   出そろう 9 秒あとに訳、すぐ原文に切り替えて撮る
        static IEnumerator PoemShots(string shotDir)
        {
            float t0 = Time.unscaledTime;
            while (_quoteAt < 0f && Time.unscaledTime - t0 < 240f) yield return null;
            if (_quoteAt < 0f) { Debug.LogError("HighlandSongJa AutoCheck: 詩が出なかった"); yield break; }
            while (Time.unscaledTime < _quoteAt + 9f) yield return null;
            string png = Path.Combine(shotDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_00b_詩.png");
            ElementDump.ShotSheet(png);
            yield return new WaitForSecondsRealtime(0.3f);
            bool xu = false;
            OriginalMode(true, ref xu);
            yield return new WaitForSecondsRealtime(0.8f);
            if (xu) ElementDump.ShotSheet(png.Substring(0, png.Length - 4) + "@原文.png");
            yield return new WaitForSecondsRealtime(0.3f);
            OriginalMode(false, ref xu);
            Note("詩を撮った（出てから " + (Time.unscaledTime - _quoteAt).ToString("F1") + " 秒）");
        }

        // 部品の画面の縦の位置（下が 0 の画面の px）
        static float ScreenY(RectTransform rt)
        {
            var cv = rt.GetComponentInParent<Canvas>();
            var cam = cv == null || cv.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.rootCanvas.worldCamera;
            return RectTransformUtility.WorldToScreenPoint(cam, rt.position).y;
        }

        // font_tryout の場面の並びに合わせて、名前に番号を付ける（font_tryout はこの番号の順に並べる）。
        //   01 ジャンプのタイミング調整 / 04 タイトル / 09-13 ゲームの中の日記（発見・山々・持ち物・地図の最初のページ、全般）/
        //   14 フォトモード / 15 そのオプション / 16 設定 / 17-20 キーの割り当て（上・中1・中2・下）/ 21-23 クレジット（始め・楽曲・終わり）。
        //   02 ヘッドホン・03 詩・05-08 一覧は font_tryout の側で作る（ヘッドホン・詩は自動確認の起動の途中でも撮る）。
        //   前はタイトルの日記の 5 見出しと 2 回目の設定も撮っていたが、ゲームの中の日記に替え、2 回目の設定は止めた
        static IEnumerator ChosenRoutine(string shotDir, string stamp, JournalController jc)
        {
            Func<string, string> P = n => Path.Combine(shotDir, stamp + "_" + n + ".png");
            var tryChange = AccessTools.Method(typeof(JournalController), "TryChangeSection");
            // タイトル
            yield return ShootTwo(P("04_タイトル"), "タイトル");
            // 全般 → ジャンプのタイミング調整（日記から開くのと同じ Manual）
            var lc = MonoSingleton<LatencyCalibrator>.instance;
            if (lc != null)
            {
                lc.Show(LatencyCalibrator.Context.Manual);
                yield return new WaitForSecondsRealtime(3f);
                yield return ShootTwo(P("01_ジャンプのタイミング調整"), "ジャンプのタイミング調整");
                lc.Hide();
                yield return new WaitForSecondsRealtime(2f);
            }
            // 全般 → 設定（「天候と環境」が英語のまま出る件の記録も取る）
            var ss = MonoSingleton<SettingsScreen>.instance;
            if (ss != null)
            {
                ss.Show();
                yield return WaitShown(AccessTools.Field(typeof(SettingsScreen), "_layout").GetValue(ss) as SLayout, "設定画面");
                yield return new WaitForSecondsRealtime(0.5f);
                LogWeather(ss);
                yield return ShootTwo(P("16_設定"), "設定");
                // 「キーボードの割り当てを変える」の画面（操作の名前の訳）を、上と下の 2 枚撮る。
                //   ゲームのボタンと同じ SetRemapControlsPageVisible で開き、下は SelectPrevNextControl(+1) で最後の項目まで選んでゲームに送らせる
                var remap = AccessTools.Method(typeof(SettingsScreen), "SetRemapControlsPageVisible");
                var nextCtl = AccessTools.Method(typeof(SettingsScreen), "SelectPrevNextControl");
                if (remap != null && nextCtl != null)
                {
                    remap.Invoke(ss, new object[] { true });
                    yield return new WaitForSecondsRealtime(1.5f);
                    yield return ShootTwo(P("17_キーの割り当て_上"), "キーの割り当て_上");
                    var ctls = (System.Collections.IList)AccessTools.Field(typeof(SettingsScreen), "_controls").GetValue(ss);
                    // 1 画面に約 10 項目。上・下の 2 枚では間（寄る〜前の地図）が写らなかったので、19・27 番目を選んだ所でも撮る
                    for (int i = 0; ctls != null && i < ctls.Count; i++)
                    {
                        nextCtl.Invoke(ss, new object[] { 1 });
                        yield return new WaitForSecondsRealtime(0.1f);
                        if (i == 18 || i == 26)
                        {
                            yield return new WaitForSecondsRealtime(2f);
                            yield return ShootTwo(P(i == 18 ? "18_キーの割り当て_中1" : "19_キーの割り当て_中2"), "キーの割り当て_中");
                        }
                    }
                    yield return new WaitForSecondsRealtime(2f);
                    yield return ShootTwo(P("20_キーの割り当て_下"), "キーの割り当て_下");
                    remap.Invoke(ss, new object[] { false });
                    yield return new WaitForSecondsRealtime(1f);
                }
                else Note("キーの割り当ての画面を開く関数が見つからない");
                ss.Hide();
                yield return new WaitForSecondsRealtime(1.5f);
            }
            // 全般 → クレジット: 止めて 始め・楽曲・終わり
            var cr = MonoSingleton<Credits>.instance;
            if (cr != null) yield return CreditsShots(cr, P);
            // 続きからゲームに入り、全般・フォトモード・そのオプション（フォトモードはゲームの中でしか開けない。JournalController の Photo Mode の disabled）
            yield return InGameShots(jc, tryChange, P);
        }

        static IEnumerator CreditsShots(Credits cr, Func<string, string> P)
        {
            cr.Show(CreditsContext.TitleScreen);
            yield return new WaitForSecondsRealtime(3f);
            _freezeCredits = true;
            var box = AccessTools.Field(typeof(Credits), "_scrollingContainer").GetValue(cr) as SLayout;
            var lay = AccessTools.Field(typeof(Credits), "_layout").GetValue(cr) as SLayout;
            if (box == null || lay == null) { Debug.LogError("HighlandSongJa AutoCheck: クレジットの部品が無い"); _freezeCredits = false; yield break; }
            float lo = -(box.height - lay.canvasHeight), hi = 0f;
            box.y = 0f;
            yield return new WaitForSecondsRealtime(0.5f);
            yield return ShootTwo(P("21_クレジット_始め"), "クレジット_始め");
            // 楽曲: 「使用楽曲」（talisk etc）と「An Ataireachd Àrd」（gaelic song）の真ん中を画面の真ん中に（二分探索）
            RectTransform a = null, b = null;
            foreach (var t in box.GetComponentsInChildren<RectTransform>(true))
            {
                if (t.name == "talisk etc" && a == null) a = t;
                if (t.name == "gaelic song" && b == null) b = t;
            }
            if (a != null && b != null)
            {
                float target = Screen.height * 0.5f, l = lo, h = hi;
                box.y = l; yield return null; float fl = (ScreenY(a) + ScreenY(b)) / 2f - target;
                for (int i = 0; i < 30; i++)
                {
                    float m = (l + h) / 2f;
                    box.y = m; yield return null;
                    float fm = (ScreenY(a) + ScreenY(b)) / 2f - target;
                    if (Math.Sign(fm) == Math.Sign(fl)) { l = m; fl = fm; } else h = m;
                }
                Note("クレジットの楽曲の位置 y=" + box.y.ToString("F0") + "（範囲 " + lo.ToString("F0") + "〜0）");
                yield return new WaitForSecondsRealtime(0.5f);
                yield return ShootTwo(P("22_クレジット_楽曲"), "クレジット_楽曲");
            }
            else Debug.LogError("HighlandSongJa AutoCheck: クレジットの楽曲の部品が見つからない");
            // 終わり: 以前 box.y = lo（ゲームの Update の下限と同じ式）にしたら、字がすべて画面の上に抜けた
            //   （inkle の字の位置 始め 753 → 楽曲 -2513 → 終わり -8697、上が 0 の px）。
            //   一番下に見える部品（字・絵。画面の 8 割より高いものは背景として除く）の下の縁を、画面の下から 1 割の所に置く（二分探索）
            RectTransform last = null; float lastY = float.MaxValue;
            box.y = 0f; yield return null;
            var wc = new Vector3[4];
            foreach (var g in box.GetComponentsInChildren<UnityEngine.UI.Graphic>(false))
            {
                if (!g.enabled || g.color.a <= 0f) continue;
                g.rectTransform.GetWorldCorners(wc);
                var cv = g.canvas; var cam = cv == null || cv.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.rootCanvas.worldCamera;
                float y0 = RectTransformUtility.WorldToScreenPoint(cam, wc[0]).y, y1 = RectTransformUtility.WorldToScreenPoint(cam, wc[1]).y;
                if (y1 - y0 > Screen.height * 0.8f) continue;
                if (y0 < lastY) { lastY = y0; last = g.rectTransform; }
            }
            if (last != null)
            {
                Func<float> bottom = () =>
                {
                    last.GetWorldCorners(wc);
                    var cv = last.GetComponentInParent<Canvas>(); var cam = cv == null || cv.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.rootCanvas.worldCamera;
                    return RectTransformUtility.WorldToScreenPoint(cam, wc[0]).y;
                };
                float target = Screen.height * 0.1f, l = lo, h = hi;
                box.y = l; yield return null; float fl = bottom() - target;
                for (int i = 0; i < 30; i++)
                {
                    float m = (l + h) / 2f;
                    box.y = m; yield return null;
                    float fm = bottom() - target;
                    if (Math.Sign(fm) == Math.Sign(fl)) { l = m; fl = fm; } else h = m;
                }
                Note("クレジットの終わり: 一番下の部品 " + last.name + "（親 " + (last.parent == null ? "" : last.parent.name) + "）を下から 1 割に。y=" + box.y.ToString("F0") + "（ゲームの下限 " + lo.ToString("F0") + "、高さ " + box.height.ToString("F0") + "、画面の高さ " + lay.canvasHeight.ToString("F0") + "）");
            }
            else { box.y = lo; Note("クレジットの終わり: 見える部品が無いので下限 " + lo.ToString("F0") + " に", true); }
            yield return new WaitForSecondsRealtime(0.5f);
            yield return ShootTwo(P("23_クレジット_終わり"), "クレジット_終わり");
            _freezeCredits = false;
            cr.Hide(true);
            yield return new WaitForSecondsRealtime(2f);
        }

        static IEnumerator InGameShots(JournalController jc, System.Reflection.MethodInfo tryChange, Func<string, string> P)
        {
            var ts = MonoSingleton<TitleScreen>.instance;
            var opt = ts == null ? null : AccessTools.Field(typeof(TitleScreen), "_currentOption").GetValue(ts) as SettingButton;
            if (opt == null) { Debug.LogError("HighlandSongJa AutoCheck: タイトルの項目が無い"); yield break; }
            Debug.Log("HighlandSongJa AutoCheck: タイトルの最初の項目を実行（ゲームに入る）");
            opt.Trigger();
            float w = 0f;
            while (!(Game.instance != null && Game.instance.inActiveGameplay) && w < 180f) { yield return new WaitForSecondsRealtime(1f); w += 1f; }
            if (w >= 180f) { Debug.LogError("HighlandSongJa AutoCheck: ゲームに入れなかった"); yield break; }
            yield return new WaitForSecondsRealtime(8f);
            jc.Open(true);
            yield return new WaitForSecondsRealtime(2f);
            // ゲームの中の日記の 5 見出し（最初のページ）。09 発見・10 山々・11 持ち物・12 地図・13 全般
            string[] jname = { "日記_発見", "日記_山々", "日記_持ち物", "日記_地図", "日記_全般" };
            foreach (JournalSection sec in Enum.GetValues(typeof(JournalSection)))
            {
                int i = (int)sec;
                tryChange.Invoke(jc, new object[] { sec });
                yield return new WaitForSecondsRealtime(TabDelay.Value);
                string nm = i < jname.Length ? jname[i] : sec.ToString();
                yield return ShootTwo(P((9 + i).ToString("00") + "_" + nm), nm);
            }
            jc.Close();
            yield return new WaitForSecondsRealtime(1.5f);
            var pm = MonoSingleton<PhotoMode>.instance;
            if (pm == null) { Debug.LogError("HighlandSongJa AutoCheck: フォトモードが無い"); yield break; }
            pm.Show();
            yield return new WaitForSecondsRealtime(3f);
            yield return ShootTwo(P("14_フォトモード"), "フォトモード");
            AccessTools.Method(typeof(PhotoMode), "ToggleOptions").Invoke(pm, null);
            yield return new WaitForSecondsRealtime(2f);
            yield return ShootTwo(P("15_フォトモード_オプション"), "フォトモード_オプション");
            pm.Hide();
            yield return new WaitForSecondsRealtime(2f);
        }

        // 「天候と環境」（Weather and Environment）が訳の表にあるのに英語で出る件（記録を取って調べる）
        static void LogWeather(SettingsScreen ss)
        {
            try
            {
                var t = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                foreach (var tx in ss.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    string s = tx.text ?? "";
                    if (s.IndexOf("Weather", StringComparison.OrdinalIgnoreCase) < 0 && s.IndexOf("天候", StringComparison.Ordinal) < 0) continue;
                    var codes = new System.Text.StringBuilder();
                    foreach (char c in s) codes.Append(((int)c).ToString("X4")).Append(' ');
                    string r = null;
                    bool ok = t != null && t.TryTranslate(s, out r);
                    Note("天候の調べ: 部品 " + tx.name + "（" + tx.GetType().Name + "、表示 " + tx.isActiveAndEnabled + "）字「" + s + "」字の番号 " + codes + " XUnity の訳 " + (ok ? "「" + r + "」" : "無し"));
                }
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa 天候の調べ: 失敗 " + e); }
        }

        static IEnumerator EnterGameRoutine(string shotDir, string stamp, JournalController jc)
        {
            jc.Close();
            yield return new WaitForSecondsRealtime(2f);
            var ts = MonoSingleton<TitleScreen>.instance;
            var opt = ts == null ? null : AccessTools.Field(typeof(TitleScreen), "_currentOption").GetValue(ts) as SettingButton;
            if (opt == null) { Debug.LogError("HighlandSongJa AutoCheck: タイトルの項目が無い"); yield break; }
            Debug.Log("HighlandSongJa AutoCheck: タイトルの最初の項目を実行");
            opt.Trigger();
            int n = 0;
            for (float t = 0; t < GameSeconds.Value; t += GameShotInterval.Value)
            {
                yield return new WaitForSecondsRealtime(GameShotInterval.Value);
                n++;
                ElementDump.Snapshot("ゲーム_" + n);
                string p = Path.Combine(shotDir, stamp + "_g" + n.ToString("00") + ".png");
                ElementDump.ShotSheet(p);
                Debug.Log("HighlandSongJa AutoCheck: 撮った " + p);
            }
        }
    }
}
