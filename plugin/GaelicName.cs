// 日記の山々のゲール語名の出し方を選べるようにする（確かめるため）
//   フォント.json の "gaelic" の節（font_tryout で書く。F9 で読み直し）:
//     mode:   game（XUnity の訳のまま＝今まで通り） / original（原文のみ） / kana（カタカナのみ） / both（原文(カタカナ)）
//     font:   カタカナの部分のフォント（フォント.json の fonts の名前。空なら原文と同じフォント）
//     ratio:  カタカナの横の縮小（0.7 = 70%。Narrow.cs の <link="縮"> を使う） / spacing: 字の間（em。0 は変えない）
//     size:   カタカナの大きさ（%） / dropPeriod: both のとき原文の文末の「.」を消す
//   ruby（原文はそのまま、その下に小さく「（カタカナ）」）。ゲール語名の部品の子に「Gaelic Name Ruby」の字の部品を作る
//     rubySize: カタカナの大きさ（ゲール語名の字の大きさの %）
//     rubyDx / rubyDy: 置く所。ゲール語名の 1 行目の 1 字目の左端・底（ベースライン）から、ゲール語名の字の大きさを 1 として右・下へ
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
        const string RubyName = "Gaelic Name Ruby";

        class Entry { public string En, Kana, Expected; }
        static readonly Dictionary<TMP_Text, Entry> Known = new Dictionary<TMP_Text, Entry>();
        static readonly HashSet<TMP_Text> Pending = new HashSet<TMP_Text>();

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
            Known.Remove(__instance);
            Pending.Remove(__instance);
            var rt = __instance.transform.Find(RubyName);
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
            foreach (var kv in Known)
            {
                var t = kv.Key;
                if (t == null) continue;
                var rt = t.transform.Find(RubyName);
                bool want = Mode == "ruby" && !_showOriginal && kv.Value.Kana != null && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text);
                if (!want) { if (rt != null && rt.gameObject.activeSelf) rt.gameObject.SetActive(false); continue; }
                try { PlaceRuby(t, rt, kv.Value.Kana); }
                catch (Exception ex) { Plugin.I.Info("ゲール語名のルビで失敗 " + ex.Message); }
            }
        }

        static void PlaceRuby(TMP_Text t, Transform rt, string kana)
        {
            TextMeshProUGUI r;
            if (rt == null)
            {
                var go = new GameObject(RubyName, typeof(RectTransform));
                go.layer = t.gameObject.layer;
                go.transform.SetParent(t.transform, false);
                r = go.AddComponent<TextMeshProUGUI>();
                r.raycastTarget = false; r.enableWordWrapping = false; r.overflowMode = TextOverflowModes.Overflow;
                r.alignment = TextAlignmentOptions.TopLeft;
                rt = go.transform;
            }
            else
            {
                r = rt.GetComponent<TextMeshProUGUI>();
                if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
            }
            var prt = t.rectTransform; var rr = r.rectTransform;
            rr.anchorMin = Vector2.zero; rr.anchorMax = Vector2.one; rr.pivot = prt.pivot; rr.sizeDelta = Vector2.zero;   // 親と同じ四角（座標も親と同じになる）
            rr.localRotation = Quaternion.identity; rr.localScale = Vector3.one;
            if (r.font != t.font) r.font = t.font;
            if (r.fontSharedMaterial != t.fontSharedMaterial) r.fontSharedMaterial = t.fontSharedMaterial;
            r.color = t.color; r.alpha = t.alpha;
            float size = t.fontSize * RubySize / 100f;
            if (Math.Abs(r.fontSize - size) > 0.01f) r.fontSize = size;
            string s = Wrap("（" + kana + "）", false);
            if (r.text != s) r.text = s;
            // 親（ゲール語名）の 1 行目の底と 1 字目の左端
            var pi = t.textInfo;
            if (pi == null || pi.characterCount == 0 || pi.lineCount == 0) return;
            float baseY = pi.lineInfo[0].baseline, leftX = pi.characterInfo[pi.lineInfo[0].firstCharacterIndex].origin;
            r.ForceMeshUpdate();
            var ri = r.textInfo;
            if (ri == null || ri.characterCount == 0 || ri.lineCount == 0) return;
            // textInfo の座標はルビの部品自身の座標（ずらし量 anchoredPosition を含まない）。親と同じ四角なので、親の座標 = ルビの座標 + ずらし量
            float rBase = ri.lineInfo[0].baseline, rLeft = ri.characterInfo[0].origin;
            float dy = RubyDy + (RubyDescDy != 0f && Descender.IsMatch(Plugin.Tags.Replace(t.text ?? "", "")) ? RubyDescDy : 0f);
            var want = new Vector2(leftX + RubyDx * t.fontSize - rLeft, baseY - dy * t.fontSize - rBase);
            if ((rr.anchoredPosition - want).sqrMagnitude > 0.01f) rr.anchoredPosition = want;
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
