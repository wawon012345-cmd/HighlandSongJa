// 起動後のヘッドホンの画面（SplashSequence._calibrationReminder）の文の下に 1 行を足す
//   「（調整済み：67ms）」/「（初期値：30ms）」（未調整→初期値）
//   調整済みか: ゲーム自身がレジストリ（PlayerPrefs）に Latency を書いたか（プラグインは読むだけ）
//   ms: ゲームが今使っているずれの値 LatencyCalibrator.latency（秒）× 1000 を整数に丸める（印が無いときのゲームの初期値は 0.03 秒）
//   文の部品の子に「HSJ Latency Note」の字の部品を作り、親（文）の最後の行の下に置く。親の透明度（groupAlpha）に従う
//   上の行から少し離す（間の既定 0.25→0.6）。間と大きさは フォント.json の "latency"（gap・size%。font_tryout で調整、F9 で読み直し）
//   原文を表示しているとき（XUnity の訳が切れているとき）は英語「(Calibrated: 67ms)」/「(Default: 30ms)」
//   自動確認のときは、画面が出切ったところで 1 回撮る（shots\<時刻>_00_ヘッドホン.png）
using System;
using System.IO;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace HighlandSongJa
{
    static class LatencyNote
    {
        internal const string Name = "HSJ Latency Note";
        static float SizeRatio = 0.8f, Gap = 0.6f;   // 字の大きさ（文の字の何倍）・文との間（文の字の大きさを 1 として）

        internal static void Configure(double gap, double sizePct)
        {
            Gap = (float)gap; SizeRatio = (float)sizePct / 100f;
            if (_note != null && _src != null) _note.fontSize = _src.fontSize * SizeRatio;
            Plugin.I.Info($"調整値の行: 間 {Gap:0.##} 大きさ {SizeRatio * 100:0}%");
        }
        static TMP_Text _src;
        static TextMeshProUGUI _note;
        static bool _searched, _shot, _logged;
        static float _offAt = -1f, _origAt = -1f, _onAt = -1f; static string _shotBase;   // 自動確認: 日本語の写真のあと、訳を止めて英語の写真も撮る
        //   写真はフレームの終わりに撮られるので、訳の切り替えは撮った 0.3 秒後にする（同じフレームで切り替えると、切り替えた後の姿が写った）

        internal static string Text()
        {
            // 調整していないときは「初期値」。調整したかは、ゲームがレジストリに Latency を書いたか
            //   （LatencyCalibrator.latencyPrefValue は Latency が無ければ初期値 0.03 秒を返す。印 PerformedInitialCalibration は見ない）
            bool done = PlayerPrefsX.HasKey("Latency");
            int ms = Mathf.RoundToInt(LatencyCalibrator.latency * 1000f);
            if (!ElementFonts.XuTranslating()) return (done ? "(Calibrated: " : "(Default: ") + ms + "ms)";
            return (done ? "（調整済み：" : "（初期値：") + ms + "ms）";
        }

        internal static void LateUpdate()
        {
            try
            {
                var ss = MonoSingleton<SplashSequence>.instance;
                if (ss == null || !ss.visible) return;
                var rem = AccessTools.Field(typeof(SplashSequence), "_calibrationReminder").GetValue(ss) as SLayout;
                if (rem == null || rem.groupAlpha <= 0f) return;
                if (_src == null && !_searched)
                {
                    _searched = true;
                    foreach (var t in rem.GetComponentsInChildren<TMP_Text>(true))
                        if (t.name != Name) { _src = t; break; }
                    Plugin.I.Info("ヘッドホンの画面の文: " + (_src == null ? "見つからない" : _src.name + " 「" + _src.text + "」"));
                }
                if (_src == null) return;
                if (_note == null) Make();
                // 要素の倍率（font_tryout の「大きさ（倍）」）も掛ける。前は毎フレーム文の大きさ×SizeRatio に戻し、倍率が効かなかった（12-24 Gemini の指摘）
                float wantSize = _src.fontSize * SizeRatio * (ElementFonts.XuTranslating() ? ElementFonts.ScaleFor(ElementFonts.PathOf(_note.transform)) : 1f);
                if (Math.Abs(_note.fontSize - wantSize) > 0.01f) _note.fontSize = wantSize;
                string s = Text();
                // 2026-12-23 要素「ヘッドホンの画面の調整済みの値」のフォントが写真では文と同じ Regular だった:
                //   部品を足したとき（AddComponent）に要素のフォントが当たり、そのあと Make が文のフォントを入れ直していた（推測）。
                //   字を入れるたびに要素のフォントを当て直す（原文の表示のときは ElementFonts が元に戻す）
                if (_note.text != s) { _note.text = s; ElementFonts.Apply(_note); }
                if (!_logged) { _logged = true; Plugin.I.Info("ヘッドホンの画面に出す: " + s); }
                Place();
                if (Calibration.AutoCheck.Value && !_shot && rem.groupAlpha >= 0.99f && Calibration.ShotDir != null)
                {
                    _shot = true;
                    _shotBase = Path.Combine(Calibration.ShotDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_00_ヘッドホン");
                    ElementDump.ShotSheet(_shotBase + ".png");
                    Plugin.I.Info("ヘッドホンの画面を撮った " + _shotBase + ".png");
                    _offAt = Time.unscaledTime + 0.3f;
                }
                else if (_offAt > 0f && Time.unscaledTime >= _offAt)
                {
                    _offAt = -1f; Calibration.XuSetTranslated(false); _origAt = Time.unscaledTime + 0.5f;
                }
                else if (_origAt > 0f && Time.unscaledTime >= _origAt)
                {
                    _origAt = -1f;
                    ElementDump.ShotSheet(_shotBase + "@原文.png");
                    Plugin.I.Info("ヘッドホンの画面（原文）を撮った " + _shotBase + "@原文.png");
                    _onAt = Time.unscaledTime + 0.3f;
                }
                else if (_onAt > 0f && Time.unscaledTime >= _onAt)
                {
                    _onAt = -1f; Calibration.XuSetTranslated(true);
                }
            }
            catch (Exception e) { Plugin.I.Info("ヘッドホンの画面の行で失敗 " + e.Message); }
        }

        static void Make()
        {
            var go = new GameObject(Name, typeof(RectTransform));
            go.layer = _src.gameObject.layer;
            go.transform.SetParent(_src.transform, false);
            _note = go.AddComponent<TextMeshProUGUI>();
            _note.raycastTarget = false; _note.enableWordWrapping = false; _note.overflowMode = TextOverflowModes.Overflow;
            _note.font = _src.font; _note.fontSharedMaterial = _src.fontSharedMaterial;
            _note.fontSize = _src.fontSize * SizeRatio;
            _note.alignment = _src.alignment;
            _note.color = _src.color;
            var rr = _note.rectTransform; var prt = _src.rectTransform;
            rr.anchorMin = Vector2.zero; rr.anchorMax = Vector2.one; rr.pivot = prt.pivot; rr.sizeDelta = Vector2.zero;   // 親と同じ四角
        }

        // 親の最後の行の下端（descender）から Gap だけ下に、行の上端（ascender）を合わせる。横の揃えは親と同じ
        static void Place()
        {
            var pi = _src.textInfo;
            if (pi == null || pi.lineCount == 0) return;
            float bottom = pi.lineInfo[pi.lineCount - 1].descender;
            _note.rectTransform.anchoredPosition = Vector2.zero;
            _note.ForceMeshUpdate();
            var ni = _note.textInfo;
            if (ni == null || ni.lineCount == 0) return;
            float y = bottom - Gap * _src.fontSize - ni.lineInfo[0].ascender;
            _note.rectTransform.anchoredPosition = new Vector2(0f, y);
        }
    }
}
