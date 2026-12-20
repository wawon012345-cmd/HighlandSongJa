// ボタン操作の説明を、指定せずに全部 1 行に: //   ボタン操作の説明はゲームの ButtonPrompt が「アイコンの幅＋間＋説明の字の幅（LayoutUtility.GetPreferredWidth＝1 行で出したときの幅）」で
//   並べる（ButtonPrompt.cs 578〜699 行。右揃えなら右端を保ち、左揃えなら左端を保つ）。
//   ところが並べた後で字が訳（XUnity）や日本語のフォントに変わると並べ直されず、英語の幅のまま日本語が折り返していた
//   （写真モードの左上「オプ／ション」: 枠 88px のまま）。
//   ここでは 0.5 秒ごとに見えている ButtonPrompt を調べ、説明の字の幅が 1 行の幅と違えば、ゲーム自身の並べ方（PerformLayout）を呼び直す
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace HighlandSongJa
{
    static class PromptFit
    {
        static float _next;
        static readonly HashSet<int> _logged = new HashSet<int>();
        static readonly HashSet<string> _seen = new HashSet<string>();

        // 重さの直し: 測ると、この処理が 1 秒あたり 105ms・1 回で最大 86ms を使い、毎秒の引っかかりの原因だった
        //   （perf\prof_20261212_012633.tsv）。決まりは変えずに速くする:
        //   1. 字・フォント・幅が、前に「直す必要なし」と確かめたときと同じなら測り直さない（_ok）
        //   2. 全部を探す（FindObjectsOfType）のをやめ、ButtonPrompt・ActionIconView が出たとき（OnEnable）に覚えたものだけを見る
        static readonly HashSet<ButtonPrompt> _prompts = new HashSet<ButtonPrompt>();
        static readonly HashSet<ActionIcon.ActionIconView> _icons = new HashSet<ActionIcon.ActionIconView>();
        static readonly Dictionary<int, string> _ok = new Dictionary<int, string>();
        static bool _seeded;

        internal static void Patch(HarmonyLib.Harmony h)
        {
            h.Patch(HarmonyLib.AccessTools.Method(typeof(ButtonPrompt), "OnEnable"), postfix: new HarmonyLib.HarmonyMethod(typeof(PromptFit), nameof(PromptEnabled)));
            h.Patch(HarmonyLib.AccessTools.Method(typeof(ActionIcon.ActionIconView), "OnEnable"), postfix: new HarmonyLib.HarmonyMethod(typeof(PromptFit), nameof(IconEnabled)));
        }
        static void PromptEnabled(ButtonPrompt __instance) { _prompts.Add(__instance); }
        static void IconEnabled(ActionIcon.ActionIconView __instance) { _icons.Add(__instance); }

        static string OkKey(TMPro.TMP_Text tmp, float width)
        {
            return tmp.text + "|" + (tmp.font != null ? tmp.font.GetInstanceID() : 0) + "|" + Mathf.Round(width * 10f);
        }
        static bool IsOk(TMPro.TMP_Text tmp, float width)
        {
            string k; return _ok.TryGetValue(tmp.GetInstanceID(), out k) && k == OkKey(tmp, width);
        }
        static void SetOk(TMPro.TMP_Text tmp, float width) { _ok[tmp.GetInstanceID()] = OkKey(tmp, width); }

        static void Seed()
        {
            if (_seeded) return;
            _seeded = true;   // パッチを入れる前から出ていたものを 1 回だけ拾う
            foreach (var bp in UnityEngine.Object.FindObjectsOfType<ButtonPrompt>()) _prompts.Add(bp);
            foreach (var iv in UnityEngine.Object.FindObjectsOfType<ActionIcon.ActionIconView>()) _icons.Add(iv);
        }

        internal static void Tick()
        {
            using var _prof = Prof.S("PromptFit");
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.5f;
            try
            {
                Seed();
                _prompts.RemoveWhere(x => x == null);
                _icons.RemoveWhere(x => x == null);
                WidenGroups();
                foreach (var bp in _prompts)
                {
                    var lab = bp.label;
                    if (lab == null || !lab.gameObject.activeInHierarchy || bp.layout == null) continue;
                    var tmp = lab.textMeshPro;
                    if (tmp == null) continue;
                    if (IsOk(tmp, lab.width)) continue;   // 前に確かめたときと同じ（測り直さない）
                    float want = LayoutUtility.GetPreferredWidth(lab.rectTransform);   // ゲームの並べ方が使う幅（TMP が覚えている値）
                    float fresh = tmp.GetPreferredValues(tmp.text, float.PositiveInfinity, float.PositiveInfinity).x;   // 今の字・フォントで測り直した 1 行の幅
                    float have = lab.width;
                    string key = Path(bp.transform) + "|" + tmp.text + "|" + tmp.font?.name;
                    // 並べ直しが一度も起きないことがあった（写真モードの左上は 88px のまま）。何を測っているかを 1 回ずつ書く
                    if (_seen.Add(key))
                        Plugin.I.Info("ボタン操作の説明: " + key + " 字の幅 " + have.ToString("F0") + "・並べ方の幅 " + want.ToString("F0") + "・測り直した幅 " + fresh.ToString("F0") + (bp.layout.isAnimating ? "（動いている）" : ""));
                    if (Mathf.Abs(fresh - have) <= 1f) { SetOk(tmp, have); continue; }
                    if (bp.layout.isAnimating) continue;   // 動いている間はゲームも並べ直さない（SetLayoutHorizontal の最初）
                    if (Mathf.Abs(want - fresh) > 1f) tmp.SetLayoutDirty();   // TMP の覚えている幅が古い（英語のまま）なら測り直させる
                    bp.PerformLayout();
                    int id = bp.GetInstanceID();
                    if (_logged.Add(id))
                        Plugin.I.Info("ボタン操作の説明を並べ直した: " + Path(bp.transform) + "「" + tmp.text + "」字の幅 " + have.ToString("F0") + " → " + lab.width.ToString("F0") + "（1 行の幅 " + fresh.ToString("F0") + "、並べ方の幅 " + want.ToString("F0") + " → " + LayoutUtility.GetPreferredWidth(lab.rectTransform).ToString("F0") + "）");
                }
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa: ボタン操作の説明の並べ直しで失敗 " + e); _next = Time.unscaledTime + 10f; }
        }

        // 調べると、写真モード・地図・日記・戻る などの案内の多くは ButtonPrompt ではなく、
        //   外側（SLayout）の下に Background（LayoutElement）・Button（ActionIconView）・Text (TMP)（幅は作ったときの決まった値）・Icon が並ぶ組だった
        //   （写真モードの左上: 字 88・外側 195・背景 235。並べる部品が付いていない）。
        //   ボタンの絵（ActionIconView）の親を組とし、その直下で見えている字が 1 つなら、字を 1 行で出す幅まで、
        //   字・背景・外側を足りない分だけ広げる。字より右の部品は右へずらす。画面の右半分にある組は右端を保って左へ広げる
        static readonly Dictionary<int, string> _widened = new Dictionary<int, string>();
        static void WidenGroups()
        {
            var groups = new HashSet<RectTransform>();
            foreach (var iv in _icons)
            {
                if (!iv.isActiveAndEnabled) continue;
                var g = iv.transform.parent as RectTransform;
                if (g != null && g.gameObject.activeInHierarchy) groups.Add(g);
            }
            foreach (var g in groups)
            {
                if (g.GetComponentInParent<LayoutGroup>() != null) continue;   // 並べる部品の下は動かさない（取り合いになる）
                // 選択肢の行が左右にずれ、A が後から右へ動く件:
                //   選択肢の 1 行（ChoicesWidgetChoice）も A の絵を持つので、ここで行ごと広げて横にずらしていた（ログに 227 回）。
                //   ゲームは行の横の位置を戻さないので、部品の使い回しでずれが積み重なる。選択肢の幅はゲームと Choices.cs が決めるので扱わない。
                //   チュートリアルの枠も TutorialFit.cs が測り直すので扱わない
                if (g.GetComponentInParent<ChoicesWidgetChoice>() != null || g.GetComponentInParent<Tutorial>() != null) continue;
                TMPro.TMP_Text tmp = null; int n = 0;
                foreach (Transform ch in g)
                {
                    if (!ch.gameObject.activeInHierarchy) continue;
                    var tm = ch.GetComponent<TMPro.TMP_Text>();
                    if (tm != null && !string.IsNullOrEmpty(tm.text)) { tmp = tm; n++; }
                }
                if (n != 1) continue;
                if (!HasJa(tmp.text)) continue;   // 英語（原文の写真・訳の無い字）はゲームの作ったままにする（Look further・Back まで広げていた）
                var trt = tmp.rectTransform;
                if (Mathf.Abs(trt.anchorMin.x - trt.anchorMax.x) > 0.001f) continue;   // 横に伸び縮みする字は親に合わせて変わるので扱わない
                if (IsOk(tmp, trt.rect.width)) continue;   // 前に確かめたときと同じ（測り直さない）
                float need = tmp.GetPreferredValues(tmp.text, float.PositiveInfinity, float.PositiveInfinity).x + 2f;
                float have = trt.rect.width;
                float d = need - have;
                if (d <= 1f) { SetOk(tmp, have); continue; }
                Widen(g, trt, d);
                string key = tmp.text;
                string prev;
                if (!_widened.TryGetValue(g.GetInstanceID(), out prev) || prev != key)
                {
                    _widened[g.GetInstanceID()] = key;
                    Plugin.I.Info("案内を広げた: " + Path(g) + "「" + tmp.text + "」字の幅 " + have.ToString("F0") + " → " + trt.rect.width.ToString("F0") + "（外側 " + g.rect.width.ToString("F0") + "）");
                }
            }
        }

        static bool HasJa(string s)
        {
            foreach (char ch in s) if ((ch >= '\u3040' && ch <= '\u30FF') || (ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\uFF00' && ch <= '\uFFEF')) return true;
            return false;
        }

        static void Widen(RectTransform g, RectTransform text, float d)
        {
            var canvas = g.GetComponentInParent<Canvas>();
            var root = canvas != null ? canvas.rootCanvas.transform as RectTransform : null;
            bool growLeft = false;
            if (root != null)
            {
                var c = new Vector3[4]; g.GetWorldCorners(c); var rc = new Vector3[4]; root.GetWorldCorners(rc);
                growLeft = (c[0].x + c[2].x) / 2f > (rc[0].x + rc[2].x) / 2f;
            }
            float s = g.lossyScale.x;   // 外側の中の 1 単位が世界でいくつか
            // 広げる前の子の左端（世界）と、字の中心より右かどうか
            var kids = new List<RectTransform>(); var left = new List<float>(); var right = new List<bool>();
            var tc = new Vector3[4]; text.GetWorldCorners(tc); float textMid = (tc[0].x + tc[2].x) / 2f;
            foreach (Transform ch in g)
            {
                var rt = ch as RectTransform; if (rt == null) continue;
                var cc = new Vector3[4]; rt.GetWorldCorners(cc);
                kids.Add(rt); left.Add(cc[0].x); right.Add(rt != text && (cc[0].x + cc[2].x) / 2f > textMid && ch.name != "Background");
            }
            var gc = new Vector3[4]; g.GetWorldCorners(gc); float gLeft = gc[0].x;
            // 外側: 左端を保って広げ、右半分なら全体を左へ d ずらす
            g.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, g.rect.width + d);
            g.GetWorldCorners(gc); g.position += new Vector3(gLeft - gc[0].x - (growLeft ? d * s : 0f), 0f, 0f);
            float shiftL = growLeft ? -d * s : 0f, shiftR = growLeft ? 0f : d * s;
            for (int i = 0; i < kids.Count; i++)
            {
                var rt = kids[i];
                bool grow = rt == text || rt.name == "Background";
                if (grow && Mathf.Abs(rt.anchorMin.x - rt.anchorMax.x) <= 0.001f) rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rt.rect.width + d);
                var cc = new Vector3[4]; rt.GetWorldCorners(cc);
                float want = left[i] + (right[i] ? shiftR : shiftL);
                rt.position += new Vector3(want - cc[0].x, 0f, 0f);
            }
        }

        static string Path(Transform t)
        {
            string s = t.name;
            for (var p = t.parent; p != null && s.Length < 200; p = p.parent) s = p.name + "/" + s;
            return s;
        }
    }
}
