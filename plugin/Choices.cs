// 選択肢（ChoicesWidgetChoice）の文を辞書で引き、訳があれば日本語に置き換えて出す。
//   選択肢はゲームが textMeshPro.text に直接入れる（ChoicesWidgetChoice.cs 103 行）ので AnimatedTextView.Setup を通らない。
//   訳があるときだけ日本語用のフォントにし、訳が無い（英語のまま）ときはゲームのフォントに戻す（ElementFonts.Apply が Replaced を見る）。
//   訳の無い選択肢も untranslated.tsv に記録する
// 会話の選択肢（NarrativeChoicesUI）は 原文（ゲームのフォント）＋日本語（字幕のフォント・字幕の大きさ）で出す。
//   並びは設定 ChoiceStyle: Below＝英語の下に日本語 / Right＝英語の右に日本語 / JaOnly＝日本語だけ（今までどおり）。方式 Replace のときは日本語だけ。
//   吹き出しの印の選択肢だけは設定 BubbleStyle（既定 Right）で出す。日本語だけの選択肢の行の間は JaOnlyPitch 倍。
//   山の上の選択肢（PropsUI）は今までどおり日本語だけ。
//   ゲームは選択肢 1 つ分の高さを決まった値（heightPerItemExpanded）で並べる（ChoicesWidget.cs 323-324）ので、
//   2 行になった分だけ下へずらす並べ直しを ChoicesWidget.PerformLayout の後に足す。
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;

namespace HighlandSongJa
{
    static class Choices
    {
        internal static readonly HashSet<TMP_Text> Replaced = new HashSet<TMP_Text>();
        static readonly Dictionary<TMP_Text, string> EnOnly = new Dictionary<TMP_Text, string>();   // 英日にした部品 → 英語だけの字（高さの差を測る）
        // 選択を下へ動かした後に、英日の選択肢が「行く 行く」のようになる件: 英日の字の英語の部分が後から訳された
        //   （ゲームは選択の移動で字を入れ直さない。だれが書き換えたかは未確認。XUnity の書式付きの訳と同じ形）。
        //   英日にした字を覚え、ほかから書き換えられたらすぐ戻す。最初の 5 回は呼び出し元をログに書く
        static readonly Dictionary<TMP_Text, string> Shown = new Dictionary<TMP_Text, string>();
        static bool _restoring;
        static int _restoreLogged;
        static System.Reflection.MethodInfo _layout;
        static AccessTools.FieldRef<ChoicesWidget, List<ChoicesWidgetChoice>> _items;
        static AccessTools.FieldRef<ChoicesWidget, bool> _canRunOff;
        static AccessTools.FieldRef<ChoicesWidget, SLayout> _runOffIcon, _runOffTutorial, _runOffText, _runOffBg;
        static readonly List<ChoicesWidget> Widgets = new List<ChoicesWidget>();
        static int _centerLogged;
        internal static ConfigEntry<string> Style, JaFont, BubbleStyle;
        internal static ConfigEntry<float> JaSize, JaOnlyPitch;
        // 日本語だけの選択肢の行の間が開きすぎる件: 日本語だけにした会話の選択肢の部品。
        //   ゲームは 1 つ分の高さを英語の大きさの決まった値（heightPerItemExpanded）で取るので、日本語だけの選択肢はその JaOnlyPitch 倍で並べる
        static readonly HashSet<TMP_Text> JaOnlyShown = new HashSet<TMP_Text>();

        /// <summary>吹き出しの選択肢はモイラの方言のつづりの見せどころなので、吹き出しだけ日本語＋英語: /// 吹き出しの印（ChoiceIcon.Bubble）の選択肢は BubbleStyle、ほかは ChoiceStyle。BubbleStyle が Same なら全部 ChoiceStyle</summary>
        static string StyleOf(GameChoice c)
        {
            string b = BubbleStyle.Value;
            if (c.icon == ChoiceIcon.Bubble && (b == "Right" || b == "Below" || b == "JaOnly")) return b;
            return Style.Value;
        }

        internal static void Patch(Harmony h)
        {
            var cfg = Plugin.I.Config;
            Style = cfg.Bind("Choices", "ChoiceStyle", "Right", "会話の選択肢の出し方 / How to show dialogue choices: Below（英語の下に日本語）/ Right（英語の右に日本語）/ JaOnly（日本語だけ）");
            JaFont = cfg.Bind("Choices", "JaFont", "HSJ しねきゃぷしょん", "英日のときの日本語のフォント（<font> の名前。字幕と同じ）");
            JaSize = cfg.Bind("Choices", "JaSize", 30f, "英日のときの日本語の大きさ（字幕と同じ 30）");
            BubbleStyle = cfg.Bind("Choices", "BubbleStyle", "Right", "吹き出しの印の会話の選択肢（話す選択肢）の出し方 / How to show speech-bubble choices: Same（ChoiceStyle と同じ）/ Below / Right / JaOnly");
            JaOnlyPitch = cfg.Bind("Choices", "JaOnlyPitch", 0.75f, "日本語だけの会話の選択肢の行の間（ゲームの行の間 × この値。1 でゲームと同じ）");
            var m = AccessTools.Method(typeof(ChoicesWidgetChoice), "Setup");
            h.Patch(m, prefix: new HarmonyMethod(typeof(Choices), nameof(SetupPrefix)), postfix: new HarmonyMethod(typeof(Choices), nameof(SetupPostfix)));
            var setter = AccessTools.PropertySetter(typeof(TMP_Text), "text");
            if (setter != null) h.Patch(setter, postfix: new HarmonyMethod(typeof(Choices), nameof(TextSetPostfix)));
            foreach (var st in typeof(TMP_Text).GetMethods())   // SetText(string …) も字を直に入れる（text の代入を通らない）
                if (st.Name == "SetText" && st.GetParameters().Length > 0 && st.GetParameters()[0].ParameterType == typeof(string) && !st.IsGenericMethod)
                    h.Patch(st, postfix: new HarmonyMethod(typeof(Choices), nameof(TextSetPostfix)));
            _layout = AccessTools.Method(typeof(ChoicesWidgetChoice), "PerformLayout");
            _items = AccessTools.FieldRefAccess<ChoicesWidget, List<ChoicesWidgetChoice>>("_choiceItems");
            _canRunOff = AccessTools.FieldRefAccess<ChoicesWidget, bool>("_canRunOff");
            _runOffIcon = AccessTools.FieldRefAccess<ChoicesWidget, SLayout>("_runOffIcon");
            _runOffTutorial = AccessTools.FieldRefAccess<ChoicesWidget, SLayout>("_runOffTutorial");
            _runOffText = AccessTools.FieldRefAccess<ChoicesWidget, SLayout>("_runOffTutorialText");
            _runOffBg = AccessTools.FieldRefAccess<ChoicesWidget, SLayout>("_runOffTutorialBg");
            var lay = AccessTools.Method(typeof(ChoicesWidget), "PerformLayout");
            h.Patch(lay, postfix: new HarmonyMethod(typeof(Choices), nameof(WidgetLayoutPostfix)));
            var pos = AccessTools.Method(typeof(NarrativeChoicesWidget), "OnUIPositionUpdate");
            h.Patch(pos, postfix: new HarmonyMethod(typeof(Choices), nameof(NarrativePosPostfix)));
        }

        static int _posLogged;
        static int _widthFixLogged;
        static readonly UnityEngine.Vector3[] _corners = new UnityEngine.Vector3[4];

        // 英日の選択肢が画面の左にはみ出る件:
        //   ゲームは選択肢の枠（layout.rect）を画面内に収める（NarrativeChoicesWidget.cs 98-107・GameUI.ContstrainWithinSafeZones）が、
        //   枠の左の外に出る印や字の分は数えていない。英日で幅が広がり枠が左端に寄ると、その分が画面の外に出る。
        //   英日の選択肢があるときだけ、枠の左から出ている分を測り、その分も含めてもう一度画面内に収める
        static void NarrativePosPostfix(NarrativeChoicesWidget __instance, GameUI ui)
        {
            try
            {
                if (EnOnly.Count == 0 || ui == null || __instance.choicesWidget == null) return;
                var items = _items(__instance.choicesWidget);
                if (items == null || items.Count == 0) return;
                bool bi = false;
                foreach (var it in items)
                {
                    var tt = it.GetComponentInChildren<TextMeshProUGUI>();
                    if (tt != null && EnOnly.ContainsKey(tt)) { bi = true; break; }
                }
                if (!bi) return;
                var rt = __instance.transform as UnityEngine.RectTransform;
                if (rt == null) return;
                rt.GetWorldCorners(_corners);
                float left = _corners[0].x, min = left;
                foreach (var it in items)
                    foreach (var r in it.GetComponentsInChildren<UnityEngine.RectTransform>())
                    {
                        r.GetWorldCorners(_corners);
                        if (_corners[0].x < min) min = _corners[0].x;
                    }
                float sc = rt.lossyScale.x;
                if (sc <= 0f) return;
                float over = (left - min) / sc;
                if (over <= 1f) return;
                float pad = over + 10f;
                var lay = __instance.layout;
                var rect = lay.rect;
                rect.x -= pad; rect.width += pad + 70f;
                rect = ui.ContstrainWithinSafeZones(rect);
                rect.x += pad; rect.width -= pad + 70f;
                lay.rect = rect;
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa 選択肢を画面内に: " + e); }
        }

        /// <summary>このプラグインが英日にした選択肢の部品か（XUnity に英語の部分を訳させないため）</summary>
        internal static bool IsBilingual(UnityEngine.Component c) => c is TMP_Text tt && (EnOnly.ContainsKey(tt) || Pending.Contains(tt));
        // ログで確認: ゲームが Setup で英語（Go）を入れた瞬間に XUnity が訳し始め、字が落ち着くのを待ってから
        //   （AutoTranslationPlugin.WaitForTextStablization）、その時の字（プラグインの英日の字）に訳を当てていた。
        //   英日にする会話の選択肢は、Setup の間も XUnity に訳させない（Pending）
        static readonly HashSet<TMP_Text> Pending = new HashSet<TMP_Text>();

        static bool HasJapanese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char ch in s) if ((ch >= '぀' && ch <= 'ヿ') || (ch >= '一' && ch <= '鿿')) return true;
            return false;
        }

        // ゲームが新しい選択肢を入れる前に、戻す対象から外す（ゲームの字の入れ直しは正しい書き換え）
        static void SetupPrefix(ChoicesWidgetChoice __instance, GameChoice choice)
        {
            try
            {
                var t = __instance.GetComponentInChildren<TextMeshProUGUI>();
                if (t != null)
                {
                    Shown.Remove(t); EnOnly.Remove(t); JaOnlyShown.Remove(t);
                    if (Plugin.ModeNow != "Replace" && StyleOf(choice) != "JaOnly" && __instance.GetComponentInParent<NarrativeChoicesWidget>() != null) Pending.Add(t);
                }
            }
            catch { }
        }

        static void TextSetPostfix(TMP_Text __instance)
        {
            if (_restoring || Shown.Count == 0) return;
            string want;
            if (!Shown.TryGetValue(__instance, out want)) return;
            using var _prof = Prof.S("Choices.TextSetPostfix");
            if (__instance == null) { Shown.Remove(__instance); return; }
            string now = __instance.text;
            if (now == want) return;
            if (_restoreLogged < 5)
            {
                _restoreLogged++;
                Plugin.I.Info("英日の選択肢がほかから書き換えられたので戻した: 「" + now + "」→「" + want + "」 呼び出し元:\n" + Environment.StackTrace);
            }
            _restoring = true;
            try { __instance.text = want; } finally { _restoring = false; }
        }

        static void SetupPostfix(ChoicesWidgetChoice __instance)
        {
            using var _prof = Prof.S("Choices.Setup");
            try
            {
                var t = __instance.GetComponentInChildren<TextMeshProUGUI>();
                if (t == null) return;
                Pending.Remove(t);
                EnOnly.Remove(t);
                JaOnlyShown.Remove(t);
                string style = StyleOf(__instance.choice);
                string en = t.text, key, ja = null;
                SeenTexts.Record(t, en);   // 画面の英文を記録
                // 辞書に無くても XUnity の訳の表（山の上の「View」＝眺め など）にあれば、ここで日本語にする
                //   （XUnity が後から訳すと、このプラグインの置き換えにならず、要素のフォントが当たらなかった）
                bool found = Plugin.ModeNow != "Off" && (Plugin.Lookup(en, out key, out ja) || ElementFonts.XuTranslate(en, out ja));
                // 引用符つきの選択肢（"Yes."）は、辞書の「Yes.」と字だけの索引（yes）が重なって引けなかった。
                //   引用符を外してもう一度引く（日本語の「」は下で付ける）
                if (!found && Plugin.ModeNow != "Off")
                {
                    string q = Plugin.StripTags(en).Trim();
                    if (q.Length > 2 && (q[0] == '“' || q[0] == '"') && (q[q.Length - 1] == '”' || q[q.Length - 1] == '"'))
                        q = q.Substring(1, q.Length - 2).Trim();
                    found = Plugin.Lookup(q, out key, out ja);
                    // 斜体の印（<space><i>）と引用符が付くと
                    //   XUnity の表（HighlandUI.txt）の行と字が合わず引けなかった。印と引用符を外した形でも XUnity の表を引く
                    if (!found) found = ElementFonts.XuTranslate(q, out ja) || ElementFonts.XuTranslate(q.Replace('’', '\'').Replace('‘', '\''), out ja);
                }
                // 選択肢のフォントが付け替わらない件: XUnity は Setup の中で字を入れた時点で訳す（「The view」→「眺め」）。
                //   ここではもう日本語なので、そのまま「このプラグインが入れた訳」として扱う（untranslated.tsv にも書かない）
                if (!found && Plugin.ModeNow != "Off" && HasJapanese(en)) { ja = en; found = true; }
                if (!found)
                {
                    if (Plugin.ModeNow != "Off") Plugin.I.LogMissing(en);
                    Replaced.Remove(t);
                    // 確認用の設定で、訳の無い選択肢を赤く
                    if (ElementFonts.MarkUntranslated.Value && t.text != null && !t.text.StartsWith(ElementFonts.MarkOpen))
                        t.text = ElementFonts.MarkOpen + t.text + ElementFonts.MarkClose;
                    ElementFonts.Apply(t);   // 英語のまま → ゲームのフォントに戻す
                    return;
                }
                ja = Plugin.Ruby(Plugin.ItalicMarks(ja));
                // 英語が引用符でくくってあれば（話す選択肢）、日本語は「」でくくる
                string s = Plugin.StripTags(en).Trim();
                if (s.Length > 1 && (s[0] == '“' || s[0] == '"')) ja = Plugin.QuoteLike(s, ja);

                // 会話の選択肢は英日（方式 Replace と JaOnly のときを除く）
                bool narrative = __instance.GetComponentInParent<NarrativeChoicesWidget>() != null;
                if (narrative && Plugin.ModeNow != "Replace" && style != "JaOnly" && __instance.choice.text != null)
                {
                    // 英語は、ゲームが Setup で入れるのと同じ作り方で原文から作り直す（XUnity がすでに訳していても原文に戻る）
                    string enShow = InkStylingUtility.ParseStyling(InkStylingUtility.ProcessText(__instance.choice.text, terminatingPunctuation: false));
                    string jaTag = JaTag(ja);
                    EnOnly[t] = enShow;      // 字を入れる前に登録（XUnity が字を入れた時点で訳しに来るので）
                    t.text = style == "Right" ? enShow + "<space=0.8em>" + jaTag : enShow + "\n" + jaTag;
                    Shown[t] = t.text;   // ほかから書き換えられたら戻す（TextSetPostfix）
                    Replaced.Remove(t);      // 部品のフォントはゲームのまま（日本語は <font> で）
                    ElementFonts.Apply(t);
                    _layout?.Invoke(__instance, null);
                    return;
                }
                // JaOnly の選択肢の字が大きくなる件: JaOnly は下の「部品ごと日本語」の道を通り、
                //   全体用の要素「ゲーム中の表示」（ゲームの英語の大きさ 55 × 1.1）が当たっていた。英日の日本語の部分と同じ要素
                //   （jaPart＝会話の選択肢（日本語）。JaSize × 倍率）で描く
                if (narrative && Plugin.ModeNow != "Replace" && style == "JaOnly")
                {
                    t.text = JaTag(ja);
                    Shown[t] = t.text;
                    JaOnlyShown.Add(t);      // 行の間を詰める（WidgetLayoutPostfix）
                    Replaced.Remove(t);      // 部品のフォントはゲームのまま（日本語は <font> で）
                    ElementFonts.Apply(t);
                    _layout?.Invoke(__instance, null);
                    return;
                }

                t.text = ja;
                Replaced.Add(t);
                ElementFonts.Apply(t);
                _layout?.Invoke(__instance, null);   // 字の幅が変わったので並べ直す
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa: " + e); }
        }

        /// <summary>英日の日本語の部分。フォント.json に要素 jaPart（会話の選択肢（日本語））があれば、
        /// そのフォント（"HSJ " + 名前）・大きさ（JaSize × 倍率）・ずれ（dx・dy。日本語の字の大きさが単位、dy は正で下）を使う。
        /// 無ければ今までどおり [Choices] JaFont・JaSize</summary>
        static string JaTag(string ja)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string font; float sc, dx, dy;
            if (!ElementFonts.JaPartTag(out font, out sc, out dx, out dy))
                return "<font=\"" + JaFont.Value + "\"><size=" + JaSize.Value.ToString(ci) + ">" + ja + "</size></font>";
            string s = "";
            if (dx != 0f) s += "<space=" + (dx * JaSize.Value * sc).ToString(ci) + ">";   // em だと英語の大きさになるので、単位（日本語の大きさ）で
            s += "<font=\"HSJ " + font + "\"><size=" + (JaSize.Value * sc).ToString(ci) + ">";
            if (dy != 0f) s += "<voffset=" + (-dy).ToString(ci) + "em>";
            s += ja;
            if (dy != 0f) s += "</voffset>";
            return s + "</size></font>";
        }

        // 英日にした選択肢が英語だけより高くなった分
        static float Extra(ChoicesWidgetChoice c)
        {
            var t = c.GetComponentInChildren<TextMeshProUGUI>();
            string en;
            if (t == null || !EnOnly.TryGetValue(t, out en)) return 0f;
            // 選択肢の行の間が、ときどき大きく開く件: 高さの差で測ると、1 行のままでも
            //   日本語のフォントの行の高さが大きい分だけずらしていた（推測）→ 折れて行の数が増えたときだけ、増えた行の分ずらす
            // 選択肢の下が 1 行分あく件: 字の枠の幅で折り返しを測ると、ゲームが枠の幅を
            //   字の幅ちょうど（ChoicesWidgetChoice.PerformLayout の preferredWidth）にするので、端数で 2 行と数えることがあった（推測）。
            //   ゲームの選択肢は折り返さない（枠が字の幅に合わせて広がる）ので、増えるのは改行（ChoiceStyle Below）の分だけ。改行が増えたときだけ、
            //   折り返さずに測った高さの差だけずらす
            int nlJa = 0, nlEn = 0;
            foreach (char ch in t.text) if (ch == '\n') nlJa++;
            foreach (char ch in en) if (ch == '\n') nlEn++;
            if (nlJa <= nlEn) return 0f;
            float d = t.GetPreferredValues(t.text).y - t.GetPreferredValues(en).y;
            return d > 0f ? d : 0f;
        }

        // 選択肢の下の「…それとも」の案内が楕円の右に寄る件。楕円の左右・上下の中心に置き、そこからのずれで直す:
        //   ゲームは英語の文で幅を量ってから（decomp ChoicesWidget.cs 347-354: 字の枠の幅 = 英語の文の幅、楕円の幅 = それ＋80、どちらも中央）
        //   文を入れ、その後で訳・フォントが変わるので、枠の幅が訳の字と合わず中心がずれる。
        //   毎フレーム、訳の字の幅で 字の枠（幅 = 字の幅）と楕円（幅 = 字の幅＋80）を作り直し、どちらも親の中央、字の枠の上下の中心を楕円に合わせる。
        //   字は枠の中で中央揃えなので、フォント.json の dx・dy（margin でずらす）がそのまま「楕円の中心からのずれ」になる
        class RunOffCache
        {
            public TMP_Text Tmp; public string Text; public TMP_FontAsset Font;
            public float Size, ParentW, TlW, TlCx, TlCy, BgW, BgCx, BgCy;
            public UnityEngine.Vector4 Margin;
        }
        static readonly Dictionary<ChoicesWidget, RunOffCache> _runOffCache = new Dictionary<ChoicesWidget, RunOffCache>();

        internal static void CenterRunOff()
        {
            for (int i = Widgets.Count - 1; i >= 0; i--)
            {
                var w = Widgets[i];
                if (w == null) { _runOffCache.Remove(w); Widgets.RemoveAt(i); continue; }
                try
                {
                    if (!w.isActiveAndEnabled) continue;
                    var tl = _runOffText(w); var bg = _runOffBg(w);
                    var tmp = tl != null ? tl.textMeshPro : null;
                    if (tmp == null || bg == null || !tmp.isActiveAndEnabled || string.IsNullOrEmpty(tmp.text)) continue;
                    var m = tmp.margin;
                    float pw = tl.parentRect.width;
                    RunOffCache c;
                    if (_runOffCache.TryGetValue(w, out c) && c.Tmp == tmp && c.Text == tmp.text
                        && c.Font == tmp.font && Math.Abs(c.Size - tmp.fontSize) <= 0.01f && c.Margin == m
                        && Math.Abs(c.ParentW - pw) <= 0.5f
                        && Math.Abs(c.TlW - tl.width) <= 0.5f && Math.Abs(c.TlCx - tl.centerX) <= 0.5f && Math.Abs(c.TlCy - tl.centerY) <= 0.5f
                        && Math.Abs(c.BgW - bg.width) <= 0.5f && Math.Abs(c.BgCx - bg.centerX) <= 0.5f && Math.Abs(c.BgCy - bg.centerY) <= 0.5f)
                        continue;
                    // TMP の GetPreferredValues は正の margin だけを足すので、margin を 0 にして字そのものの幅を量る
                    if (m != UnityEngine.Vector4.zero) tmp.margin = UnityEngine.Vector4.zero;
                    float gw = tmp.GetPreferredValues(tmp.text, float.PositiveInfinity, float.PositiveInfinity).x;
                    if (m != UnityEngine.Vector4.zero) tmp.margin = m;
                    float tw = gw + m.x + m.z;                            // 字の枠（左右の margin の和は dx を変えても同じ）
                    float cx = 0.5f * pw;
                    bool fix = UnityEngine.Mathf.Abs(tl.width - tw) > 0.5f || UnityEngine.Mathf.Abs(tl.centerX - cx) > 0.5f
                            || UnityEngine.Mathf.Abs(bg.width - (gw + 80f)) > 0.5f || UnityEngine.Mathf.Abs(bg.centerX - cx) > 0.5f
                            || UnityEngine.Mathf.Abs(tl.centerY - bg.centerY) > 0.5f;
                    if (fix)
                    {
                        if (_centerLogged < 10)
                        {
                            _centerLogged++;
                            Plugin.I.Info($"「…それとも」の案内を中央に: [{Plugin.StripTags(tmp.text)}] 字の枠 幅 {tl.width:F0}→{tw:F0} 中心 {tl.centerX:F0}/{tl.centerY:F0}→{cx:F0}/{bg.centerY:F0}、楕円 幅 {bg.width:F0}→{gw + 80f:F0} 中心 {bg.centerX:F0}→{cx:F0}");
                        }
                        SLayout.WithoutAnimating(() =>
                        {
                            tl.width = tw; tl.centerX = cx; tl.centerY = bg.centerY;
                            bg.width = gw + 80f; bg.centerX = cx;
                        });
                    }
                    if (c == null) _runOffCache[w] = c = new RunOffCache();
                    c.Tmp = tmp; c.Text = tmp.text; c.Font = tmp.font; c.Size = tmp.fontSize; c.Margin = m;
                    c.ParentW = pw; c.TlW = tl.width; c.TlCx = tl.centerX; c.TlCy = tl.centerY;
                    c.BgW = bg.width; c.BgCx = bg.centerX; c.BgCy = bg.centerY;
                }
                catch (Exception e) { _runOffCache.Remove(w); Widgets.RemoveAt(i); UnityEngine.Debug.LogError("HighlandSongJa 案内を中央に: " + e); }
            }
        }

        // ゲームの並べ方（ChoicesWidget.cs 305-373）を、高くなった分だけずらしてやり直す
        static void WidgetLayoutPostfix(ChoicesWidget __instance)
        {
            using var _prof = Prof.S("Choices.並べ");
            if (__instance != null && !Widgets.Contains(__instance)) Widgets.Add(__instance);
            try
            {
                if ((EnOnly.Count == 0 && JaOnlyShown.Count == 0) || __instance.GetComponentInParent<NarrativeChoicesWidget>() == null) return;
                var items = _items(__instance);
                if (items == null || items.Count == 0) return;
                // 英日の選択肢の横の位置が行ごとにずれる件: 原因を調べるため、選択肢ごとの横の位置・幅を記録する（20 回まで）
                if (_posLogged < 20)
                {
                    _posLogged++;
                    var sb = new System.Text.StringBuilder("英日の選択肢の横の位置:");
                    foreach (var it in items)
                    {
                        var tl = it.GetComponentInChildren<TextMeshProUGUI>();
                        var ts = tl != null ? tl.GetComponent<SLayout>() : null;
                        sb.Append($" [{(tl != null ? Plugin.StripTags(tl.text) : "?")}] 枠 x {it.layout.x:F0} 幅 {it.layout.width:F0} 目標の幅 {it.targetWidth:F0} 字 x {(ts != null ? ts.x : -1):F0} 幅 {(ts != null ? ts.width : -1):F0} 選択 {it.highlighted};");
                    }
                    Plugin.I.Info(sb.ToString());
                }
                // ボタンの印（A）が右から左へ動く件: 選択肢の部品は使い回され（Prototype のプール）、
                //   ゲームは作るときに選ばれている 1 つしか幅を目標の幅にそろえない（ほかは選択が変わったときに初めてそろう。ChoicesWidgetChoice の highlighted）。
                //   A は幅の右に付くので、前の選択肢の幅のまま出て後から動く → 並べた後で全部の幅を目標の幅にすぐそろえる
                foreach (var it in items)
                {
                    if (it == null || it.layout == null || UnityEngine.Mathf.Abs(it.layout.targetWidth - it.targetWidth) <= 0.5f) continue;
                    if (_widthFixLogged < 20) { _widthFixLogged++; Plugin.I.Info($"選択肢の幅をそろえた: {it.layout.width:F0}（行き先 {it.layout.targetWidth:F0}）→ {it.targetWidth:F0}"); }
                    var item = it;
                    SLayout.WithoutAnimating(() => { item.layout.width = item.targetWidth; });
                }
                var st = __instance.settings;
                float num = st.firstChoiceY, total = 0f;
                float pitch = UnityEngine.Mathf.Clamp(JaOnlyPitch.Value, 0.3f, 2f);
                for (int i = 0; i < items.Count; i++)
                {
                    // 日本語だけの選択肢は行の間を JaOnlyPitch 倍に（英日・英語のままの選択肢はゲームの間＋英日で増えた行の分）
                    var tt = items[i].GetComponentInChildren<TextMeshProUGUI>();
                    float ex = tt != null && JaOnlyShown.Contains(tt) ? st.heightPerItemExpanded * (pitch - 1f) : Extra(items[i]);
                    items[i].layout.y = num;
                    num += st.heightPerItemExpanded + ex;
                    total += ex;
                }
                if (UnityEngine.Mathf.Abs(total) <= 0.01f) return;
                var icon = _runOffIcon(__instance);
                if (_canRunOff(__instance) && icon != null)
                {
                    num += st.marginToRunOff;
                    icon.y = num;
                    num += st.heightPerItemExpanded;
                    var tut = _runOffTutorial(__instance);
                    if (tut != null) tut.originY = icon.centerY;
                    num += st.runOffTutorialHeight;
                }
                __instance.layout.height = num + 30f;
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa 選択肢の並べ直し: " + e); }
        }
    }
}
