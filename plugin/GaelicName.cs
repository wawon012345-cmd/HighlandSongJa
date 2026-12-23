// 日記の山々のゲール語名の出し方を選べるようにする（確かめるため）
//   フォント.json の "gaelic" の節（font_tryout で書く。F9 で読み直し）:
//     mode:   game（XUnity の訳のまま＝今まで通り） / original（原文のみ） / kana（カタカナのみ） / both（原文(カタカナ)）
//     font:   カタカナの部分のフォント（フォント.json の fonts の名前。空なら原文と同じフォント）
//     ratio:  カタカナの横の縮小（0.7 = 70%。Narrow.cs の <link="縮"> を使う） / spacing: 字の間（em。0 は変えない）
//     size:   カタカナの大きさ（%） / dropPeriod: both のとき原文の文末の「.」を消す
//   ruby（原文はそのまま、その下に小さく「（カタカナ）」）。ゲール語名の部品の子に「Gaelic Name Ruby」の字の部品を作る
//     rubySize: カタカナの大きさ（ゲール語名の字の大きさの %）
//     rubyDx / rubyDy: 置く所。ゲール語名の 1 行目の左右の中心・底（ベースライン）から、ゲール語名の字の大きさを 1 として右・下へ
//       （2026-12-23 から横は中心合わせ: ルビの左右の中心を原文の 1 行目の中心に。前は 1 字目の左端に合わせていた）
//     font・ratio・spacing は both と同じ値を使う。全角の（）もカタカナと同じく縮める
//   both の形: 原文（文末の . を消す）＋「(」＋カタカナ＋「)」。カッコは原文のフォントのまま
//   カタカナは XUnity の訳（HighlandUI.txt の「Lann Maol.=ラン・モール」など）。訳が無い名前は原文のまま
//   仕組み: XUnity が訳そうとしたとき（Plugin.TryHookAutoTranslator の連携）に原文とカタカナを覚えて XUnity には訳させず、
//           次のフレーム（Update）で組み立てた文を設定する
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;

namespace HighlandSongJa
{
    static class GaelicName
    {
        internal static string Mode = "game", Font = "";
        internal static float Ratio = 0.7f, Spacing = 0f, Size = 100f;
        internal static bool DropPeriod = true;
        internal static float RubySize = 50f, RubyDx = 0f, RubyDy = 0.75f;
        // 試す: 下にはみ出す字（g j p q y）を含むゲール語名だけ、カタカナをさらに下げる量（字の大きさが単位）
        internal static float RubyDescDy = 0f;
        internal static float NoteKana = 75f;
        static readonly System.Text.RegularExpressions.Regex Descender = new System.Text.RegularExpressions.Regex("[gjpqyç]");
        internal const string RubyName = "Gaelic Name Ruby";

        class Entry
        {
            public string En, Kana, Expected;
            public Transform RubyTr; public TextMeshProUGUI RubyTmp; public bool RubySearched;
            public bool HasCache;
            public TMP_FontAsset LastFont; public Material LastMat;
            public float LastSize, LastBaseY, LastLeftX, LastCfgSize, LastCfgDx, LastCfgDy, LastCfgDescDy;
            public string LastRubyText, LastParentText;
            public Color LastColor; public float LastAlpha;
            public string WrapKana, WrapFont, WrapRes; public float WrapRatio, WrapSpacing;
        }
        static readonly Dictionary<TMP_Text, Entry> Known = new Dictionary<TMP_Text, Entry>();
        static readonly HashSet<TMP_Text> Pending = new HashSet<TMP_Text>();
        static bool _hiddenWhenClosed;

        internal static void Configure(string mode, string font, double ratio, double spacing, double size, bool drop,
                                       double rubySize, double rubyDx, double rubyDy, double rubyDescDy = 0, double noteKana = 75)
        {
            Mode = string.IsNullOrEmpty(mode) ? "game" : mode;
            Font = font ?? ""; Ratio = (float)ratio; Spacing = (float)spacing; Size = (float)size; DropPeriod = drop;
            RubySize = (float)rubySize; RubyDx = (float)rubyDx; RubyDy = (float)rubyDy; RubyDescDy = (float)rubyDescDy;
            NoteKana = (float)noteKana;   // 山の通知のカタカナの大きさ（%）。ゲール語の確認アプリ（gaelic_check.bat）で決める
            Plugin.I.Info($"ゲール語名: 出し方 {Mode} フォント {(Font == "" ? "（原文と同じ）" : Font)} 横 {Ratio:0.00} 字の間 {Spacing:0.###}em 大きさ {Size:0}% 文末の.を消す {DropPeriod} ルビ 大きさ {RubySize:0}% 右 {RubyDx:0.00} 下 {RubyDy:0.00} はみ出す字があれば さらに下 {RubyDescDy:0.00}");
            foreach (var t in Known.Keys) if (t != null) Pending.Add(t);    // F9: 見えている名前を組み立て直す
        }

        // 自動確認で使う: 出し方だけをその場で替える（ほかの値はそのまま）。見えている名前は次のフレームで組み直す
        internal static void SetMode(string mode)
        {
            Mode = mode;
            foreach (var t in Known.Keys) if (t != null) Pending.Add(t);
        }

        // 自動確認の「原文」の写真のとき true: どの出し方でも原文を出す（XUnity の訳を止めたときと同じ姿）
        static bool _showOriginal;
        internal static bool ShowOriginal
        {
            get { return _showOriginal; }
            set { _showOriginal = value; foreach (var t in Known.Keys) if (t != null) Pending.Add(t); }
        }

        static bool IsGaelic(Component c)
        {
            return c is TMP_Text && c.name == "Gaelic Name" && c.transform.parent != null && c.transform.parent.name.StartsWith("Peak");
        }

        // XUnity が訳そうとしたとき。ゲール語名なら覚えて XUnity には訳させない（true を返す）
        internal static bool Handle(Component c, string original, Func<string, string> translate, Action ignore)
        {
            if (!IsGaelic(c)) return false;
            var t = (TMP_Text)c;
            Entry e;
            // このプラグインが組み立てた字（印が入った字）は原文として覚えない。
            //   日記の項目は元の型（起動直後に組み立てた字に書き換わる）の写しなので、写しは組み立てた字を持って生まれる。
            //   それを原文と覚えると、ゲームが空の字を入れた項目にも入れ直してしまう
            if (Known.TryGetValue(t, out e) && original == e.Expected || IsBuilt(original))
            {
                ignore(); return true;
            }
            if (Mode == "game" && (e == null || e.Expected == null))
            {
                // 今まで通り XUnity に訳させる。名前は覚えておく（自動確認で出し方をその場で替えるため）
                bool latin = false;
                foreach (char ch in original) if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) { latin = true; break; }
                if (latin) Known[t] = new Entry { En = original, Kana = translate(original) };
                return false;
            }
            ignore();
            Known[t] = new Entry { En = original, Kana = translate(original) };
            Pending.Add(t);
            return true;
        }

        static bool IsBuilt(string s)
        {
            return s.Contains("<link=\"縮") || s.Contains("<font=\"HSJ ");
        }

        // ゲームがゲール語名の部品に空の字を入れたら、その部品の覚えを消す（名前の無い項目。XUnity は空の字を知らせて来ない）
        //   部品は使い回される（プール）ので、前の山の名前を入れ直さないため。ルビも隠す
        internal static void Patch(HarmonyLib.Harmony h)
        {
            var setter = HarmonyLib.AccessTools.PropertySetter(typeof(TMP_Text), "text");
            h.Patch(setter, prefix: new HarmonyLib.HarmonyMethod(typeof(GaelicName), nameof(SetTextPrefix)));
        }

        static void SetTextPrefix(TMP_Text __instance, string value)
        {
            if (!string.IsNullOrEmpty(value) || !Known.ContainsKey(__instance)) return;
            var e = Known[__instance];
            e.HasCache = false;
            Known.Remove(__instance);
            Pending.Remove(__instance);
            var rt = e.RubyTr != null ? e.RubyTr : __instance.transform.Find(RubyName);
            if (rt != null && rt.gameObject.activeSelf) rt.gameObject.SetActive(false);
        }

        internal static void Update()
        {
            using var _prof = Prof.S("GaelicName.Update");
            if (Pending.Count == 0) return;
            foreach (var t in new List<TMP_Text>(Pending))
            {
                Entry e;
                if (t == null || !Known.TryGetValue(t, out e)) continue;
                e.Expected = Build(e.En, e.Kana);
                t.text = e.Expected;
            }
            Pending.Clear();
            var dead = new List<TMP_Text>();
            foreach (var t in Known.Keys) if (t == null) dead.Add(t);
            foreach (var t in dead) Known.Remove(t);
        }

        // ruby: 毎フレーム、見えているゲール語名の下にカタカナを置く（ゲール語名が動いても付いていく。ほかの出し方では隠す）
        internal static void LateUpdate()
        {
            using var _prof = Prof.S("GaelicName.LateUpdate");
            if (Known.Count == 0) return;
            // 日記が閉じている間は山々のゲール語名は見えないので、閉じた直後に 1 回だけルビを隠して以降は走査を省く
            bool jOpen = MonoSingleton<JournalController>.isInstantiated && MonoSingleton<JournalController>.instance.visible;
            if (!jOpen)
            {
                if (_hiddenWhenClosed) return;
                _hiddenWhenClosed = true;
                foreach (var kv in Known)
                {
                    var e = kv.Value;
                    if (e.RubyTr != null && e.RubyTr.gameObject.activeSelf) { e.RubyTr.gameObject.SetActive(false); e.HasCache = false; }
                }
                return;
            }
            _hiddenWhenClosed = false;
            foreach (var kv in Known)
            {
                var t = kv.Key;
                if (t == null) continue;
                var e = kv.Value;
                bool want = Mode == "ruby" && !_showOriginal && e.Kana != null && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text);
                if (!want)
                {
                    if (e.RubyTr != null && e.RubyTr.gameObject.activeSelf) { e.RubyTr.gameObject.SetActive(false); e.HasCache = false; }
                    continue;
                }
                if (e.RubyTr == null && !e.RubySearched)
                {
                    e.RubySearched = true;
                    e.RubyTr = t.transform.Find(RubyName);
                    if (e.RubyTr != null) e.RubyTmp = e.RubyTr.GetComponent<TextMeshProUGUI>();
                }
                try { PlaceRuby(t, e, e.Kana); }
                catch (Exception ex) { Plugin.I.Info("ゲール語名のルビで失敗 " + ex.Message); }
            }
        }

        static void PlaceRuby(TMP_Text t, Entry e, string kana)
        {
            TextMeshProUGUI r = e.RubyTmp;
            Transform rt = e.RubyTr;
            if (rt == null || r == null)
            {
                var go = new GameObject(RubyName, typeof(RectTransform));
                go.layer = t.gameObject.layer;
                go.transform.SetParent(t.transform, false);
                r = go.AddComponent<TextMeshProUGUI>();
                r.raycastTarget = false; r.enableWordWrapping = false; r.overflowMode = TextOverflowModes.Overflow;
                r.alignment = TextAlignmentOptions.TopLeft;
                rt = go.transform;
                e.RubyTr = rt; e.RubyTmp = r; e.RubySearched = true; e.HasCache = false;
            }
            var pi = t.textInfo;
            // 親の字がまだ並んでいないときは、隠したルビを出さない（前の位置で 1 フレーム出ることがあった。12-24 Gemini の指摘）
            if (pi == null || pi.characterCount == 0 || pi.lineCount == 0) return;
            if (!rt.gameObject.activeSelf)
            {
                rt.gameObject.SetActive(true);
                e.HasCache = false;
            }
            // 2026-12-23 ユーザー指摘（ルビは原文の中心に合わせるもの）: 前は親の 1 行目の 1 字目の左端に合わせていた。
            //   親の 1 行目の見える字の形の左端〜右端の中心に、ルビの見える字の形の中心を合わせる（rubyDx はそこからのずれ）
            var pl0 = pi.lineInfo[0];
            int pf = pl0.firstVisibleCharacterIndex, pl = pl0.lastVisibleCharacterIndex;
            if (pf < 0 || pl < pf || pl >= pi.characterCount) { pf = pl0.firstCharacterIndex; pl = pl0.lastCharacterIndex; }
            float baseY = pl0.baseline, leftX = (pi.characterInfo[pf].bottomLeft.x + pi.characterInfo[pl].topRight.x) / 2f;   // leftX は親の中心
            float size = t.fontSize * RubySize / 100f;
            if (e.WrapRes == null || e.WrapKana != kana || e.WrapFont != Font
                || Math.Abs(e.WrapRatio - Ratio) > 0.0001f || Math.Abs(e.WrapSpacing - Spacing) > 0.0001f)
            {
                e.WrapRes = Wrap("（" + kana + "）", false);
                e.WrapKana = kana; e.WrapFont = Font; e.WrapRatio = Ratio; e.WrapSpacing = Spacing;
            }
            string s = e.WrapRes;
            string ptxt = t.text ?? "";
            if (!e.HasCache || e.LastColor != t.color) { r.color = t.color; e.LastColor = t.color; }
            if (!e.HasCache || Math.Abs(e.LastAlpha - t.alpha) > 0.001f) { r.alpha = t.alpha; e.LastAlpha = t.alpha; }
            // 親の文字・位置・フォント・設定が変わっていなければメッシュの作り直しを省く
            if (e.HasCache && e.LastFont == t.font && e.LastMat == t.fontSharedMaterial
                && Math.Abs(e.LastSize - size) <= 0.01f && e.LastRubyText == s && e.LastParentText == ptxt
                && Math.Abs(e.LastBaseY - baseY) <= 0.01f && Math.Abs(e.LastLeftX - leftX) <= 0.01f
                && Math.Abs(e.LastCfgSize - RubySize) <= 0.01f && Math.Abs(e.LastCfgDx - RubyDx) <= 0.001f
                && Math.Abs(e.LastCfgDy - RubyDy) <= 0.001f && Math.Abs(e.LastCfgDescDy - RubyDescDy) <= 0.001f)
                return;
            var prt = t.rectTransform; var rr = r.rectTransform;
            if (rr.anchorMin != Vector2.zero) rr.anchorMin = Vector2.zero;
            if (rr.anchorMax != Vector2.one) rr.anchorMax = Vector2.one;
            if (rr.pivot != prt.pivot) rr.pivot = prt.pivot;
            if (rr.sizeDelta != Vector2.zero) rr.sizeDelta = Vector2.zero;   // 親と同じ四角（座標も親と同じになる）
            if (rr.localRotation != Quaternion.identity) rr.localRotation = Quaternion.identity;
            if (rr.localScale != Vector3.one) rr.localScale = Vector3.one;
            if (r.font != t.font) r.font = t.font;
            if (r.fontSharedMaterial != t.fontSharedMaterial) r.fontSharedMaterial = t.fontSharedMaterial;
            if (Math.Abs(r.fontSize - size) > 0.01f) r.fontSize = size;
            if (r.text != s) r.text = s;
            r.ForceMeshUpdate();
            var ri = r.textInfo;
            if (ri == null || ri.characterCount == 0 || ri.lineCount == 0) return;
            // textInfo の座標はルビの部品自身の座標（ずらし量 anchoredPosition を含まない）。親と同じ四角なので、親の座標 = ルビの座標 + ずらし量
            var rl0 = ri.lineInfo[0];
            int rf = rl0.firstVisibleCharacterIndex, rlast = rl0.lastVisibleCharacterIndex;
            if (rf < 0 || rlast < rf || rlast >= ri.characterCount) { rf = rl0.firstCharacterIndex; rlast = rl0.lastCharacterIndex; }
            float rBase = rl0.baseline, rLeft = (ri.characterInfo[rf].bottomLeft.x + ri.characterInfo[rlast].topRight.x) / 2f;   // rLeft はルビの中心
            float dy = RubyDy + (RubyDescDy != 0f && Descender.IsMatch(Plugin.Tags.Replace(ptxt, "")) ? RubyDescDy : 0f);
            var want = new Vector2(leftX + RubyDx * t.fontSize - rLeft, baseY - dy * t.fontSize - rBase);
            if ((rr.anchoredPosition - want).sqrMagnitude > 0.01f) rr.anchoredPosition = want;
            e.HasCache = true;
            e.LastFont = t.font; e.LastMat = t.fontSharedMaterial;
            e.LastSize = size; e.LastBaseY = baseY; e.LastLeftX = leftX;
            e.LastCfgSize = RubySize; e.LastCfgDx = RubyDx; e.LastCfgDy = RubyDy; e.LastCfgDescDy = RubyDescDy;
            e.LastRubyText = s; e.LastParentText = ptxt;
        }

        static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        static string Wrap(string kana, bool sized = true)
        {
            string s = kana;
            if (Math.Abs(Spacing) > 0.0001f) s = "<cspace=" + F(Spacing) + "em>" + s + "</cspace>";
            int r = Mathf.RoundToInt(Ratio * 100f);
            s = "<link=\"縮" + Mathf.Clamp(r, 20, 100) + "\">" + s + "</link>";   // 100 でも印は付ける（font_tryout が字の位置を知るため）
            if (sized && Math.Abs(Size - 100f) > 0.01f) s = "<size=" + F(Size) + "%>" + s + "</size>";
            if (!string.IsNullOrEmpty(Font)) s = "<font=\"HSJ " + Font + "\">" + s + "</font>";
            return s;
        }

        static string Build(string en, string kana)
        {
            if (_showOriginal) return en;
            switch (Mode)
            {
                case "original": return en;
                case "ruby": return DropPeriod ? en.TrimEnd().TrimEnd('.') : en;   // カタカナは下の別の部品（LateUpdate）
                case "kana": return kana != null ? Wrap(kana) : en;
                case "both":
                    if (kana == null) return en;
                    string head = DropPeriod ? en.TrimEnd().TrimEnd('.') : en;
                    return head + "(" + Wrap(kana) + ")";
                default: return kana ?? en;                     // game: XUnity の訳と同じ
            }
        }
    }
}
