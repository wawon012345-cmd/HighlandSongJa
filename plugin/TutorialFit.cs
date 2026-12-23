// チュートリアルの文が横に長すぎて読めない件:
//   ゲームは吹き出し（TooltipPanel）の枠の大きさを英文で測ってから字を入れる（Tutorial.cs 502〜515 行）。
//   ShowTooltip の後で（日本語になった字と要素のフォントで）ゲームと同じ計算で枠を測り直す。
//   日本語になるのが 1 フレーム遅れる場合に備え、次のフレームでももう一度測り直す。
// 吹き出しの左が切れる件: 要素「チュートリアル」の noWrap で折り返さず、
//   日本語が上限の幅（300）より長いと枠の外へはみ出していた。要素の noWrap に合わせて折り返しを決め、
//   上限の幅は要素の maxWidth（フォント.json。0 はゲームの値）にする。真ん中の枠（MainTutorialPanel、ShowTutorial 452〜496 行）も同じく測り直す。
// 日本語の字幕と真ん中の枠が重なるときは、枠を字幕の上へずらす（LateUpdate）。
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace HighlandSongJa
{
    static class TutorialFit
    {
        static readonly AccessTools.FieldRef<Tutorial, SLayout> TipText = AccessTools.FieldRefAccess<Tutorial, SLayout>("_tooltipText");
        static readonly AccessTools.FieldRef<Tutorial, SLayout> TipLayout = AccessTools.FieldRefAccess<Tutorial, SLayout>("_tooltipLayout");
        static readonly AccessTools.FieldRef<Tutorial, SLayout> TipNubbin = AccessTools.FieldRefAccess<Tutorial, SLayout>("_tooltipNubbin");
        static readonly AccessTools.FieldRef<Tutorial, SLayout> MainText = AccessTools.FieldRefAccess<Tutorial, SLayout>("_text");
        static readonly AccessTools.FieldRef<Tutorial, SLayout> MainPanel = AccessTools.FieldRefAccess<Tutorial, SLayout>("_mainPanelLayout");
        static readonly AccessTools.FieldRef<Tutorial, List<SLayout>> Icons = AccessTools.FieldRefAccess<Tutorial, List<SLayout>>("_activeIcons");
        static readonly AccessTools.FieldRef<Tutorial, TutorialSettings> Settings = AccessTools.FieldRefAccess<Tutorial, TutorialSettings>("_settings");
        static bool _loggedTip, _loggedMain, _loggedMove;
        static Tutorial _tu;

        internal static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(Tutorial), "ShowTooltip");
            if (m == null) Plugin.I.Info("Tutorial.ShowTooltip が見つからない（吹き出しの測り直しはしない）");
            else h.Patch(m, postfix: new HarmonyMethod(typeof(TutorialFit), nameof(TipPostfix)));
            var m2 = AccessTools.Method(typeof(Tutorial), "ShowTutorial");
            if (m2 == null) Plugin.I.Info("Tutorial.ShowTutorial が見つからない（真ん中の枠の測り直しはしない）");
            else h.Patch(m2, postfix: new HarmonyMethod(typeof(TutorialFit), nameof(MainPostfix)));
        }

        static void TipPostfix(Tutorial __instance, bool tooltipPointsLeft)
        {
            if (Plugin.ModeNow == "Off") return;
            RefitTip(__instance, tooltipPointsLeft);
            Runner.Co(Later(() => RefitTip(__instance, tooltipPointsLeft)));
        }

        static void MainPostfix(Tutorial __instance)
        {
            _tu = __instance;
            if (Plugin.ModeNow == "Off") return;
            RefitMain(__instance);
            Runner.Co(Later(() => RefitMain(__instance)));
        }

        static IEnumerator Later(Action a)
        {
            yield return null;
            a();
        }

        // 要素のフォント・折り返しを当て、要素の maxWidth（無ければゲームの上限）で測る
        static Vector2 Measure(TMP_Text tmp, float gameMax, out float maxW)
        {
            ElementFonts.Apply(tmp);
            var def = ElementFonts.DefFor(tmp);
            maxW = def != null && def.maxWidth > 0f ? def.maxWidth : gameMax;
            bool wrap = def == null || !def.noWrap;
            if (tmp.enableWordWrapping != wrap) tmp.enableWordWrapping = wrap;
            if (wrap)
            {
                string cw = ClauseWrap(tmp, tmp.text, maxW);
                if (cw != tmp.text) tmp.text = cw;
            }
            Vector2 pv = tmp.GetPreferredValues(tmp.text, maxW, 500f);
            if (pv.x > maxW) pv.x = maxW;
            return pv;
        }

        // 吹き出しが字の途中で折れる件: 読点・句点・！？の後と空白で区切った一続きを
        //   <nobr> でくくり、その位置でだけ折る（字幕の SpaceWrap と同じ考え方）。一続きが 1 行の幅より長いときだけ、くくらずに字の途中で折らせる
        static bool HasJa(string s)
        {
            foreach (char ch in s) if ((ch >= '\u3040' && ch <= '\u30FF') || (ch >= '\u4E00' && ch <= '\u9FFF')) return true;
            return false;
        }
        internal static string ClauseWrap(TMP_Text t, string s, float width)
        {
            if (string.IsNullOrEmpty(s) || s.Contains("<nobr>") || !HasJa(s)) return s;
            var sb = new System.Text.StringBuilder(s.Length + 64);
            var seg = new System.Text.StringBuilder();
            bool inTag = false;
            Action flush = () =>
            {
                if (seg.Length == 0) return;
                string raw = seg.ToString();
                if (t.GetPreferredValues(raw, 100000f, 0f).x <= width) sb.Append("<nobr>").Append(raw).Append("</nobr>");
                else sb.Append(raw);
                seg.Length = 0;
            };
            foreach (char ch in s)
            {
                if (inTag) { seg.Append(ch); if (ch == '>') inTag = false; continue; }
                if (ch == '<') { inTag = true; seg.Append(ch); continue; }
                if (ch == ' ' || ch == '　' || ch == '\n') { flush(); sb.Append(ch); continue; }
                // 句読点の直後の閉じかっこは前の一続きに入れる（行の頭に「」」が来ないように）
                if (seg.Length == 0 && "」』）)".IndexOf(ch) >= 0 && sb.Length >= 7 && sb.ToString(sb.Length - 7, 7) == "</nobr>") { sb.Insert(sb.Length - 7, ch); continue; }
                seg.Append(ch);
                if ("、。！？!?，".IndexOf(ch) >= 0) flush();
            }
            flush();
            return sb.ToString();
        }

        // Tutorial.ShowTooltip 502〜521 行と同じ計算（位置は ShowTooltip が決めた基準のまま、幅だけ変わる）
        static void RefitTip(Tutorial tu, bool pointsLeft)
        {
            try
            {
                if (tu == null) return;
                var txt = TipText(tu); var lay = TipLayout(tu); var nub = TipNubbin(tu); var st = Settings(tu);
                if (txt == null || lay == null || nub == null || st == null || txt.textMeshPro == null) return;
                var tmp = txt.textMeshPro;
                float maxW;
                Vector2 pv = Measure(tmp, st.tooltipMaxTextWidth, out maxW);
                if (Mathf.Abs(txt.width - pv.x) < 0.5f && Mathf.Abs(txt.height - pv.y) < 0.5f) return;
                float w0 = txt.width, h0 = txt.height;
                txt.width = pv.x; txt.height = pv.y;
                tmp.ForceMeshUpdate();
                float num = pv.x + 2f * txt.x;
                lay.width = num;
                lay.height = pv.y + 2f * txt.y;
                nub.x = pointsLeft ? 1f : (num - 1f);
                // 位置はゲームが毎フレーム付け直す（Tutorial.cs 371 行 UpdateTooltipPos）
                if (!_loggedTip)
                {
                    _loggedTip = true;
                    Plugin.I.Info($"チュートリアルの吹き出しを日本語で測り直した（字の枠 {w0:F0}×{h0:F0} → {pv.x:F0}×{pv.y:F0}、上限の幅 {maxW:F0}、折り返し {tmp.enableWordWrapping}）");
                }
            }
            catch (Exception e) { Plugin.I.Info("チュートリアルの吹き出しの測り直しに失敗: " + e.Message); }
        }

        // Tutorial.ShowTutorial 455〜486 行と同じ計算（左の印の位置・縦の位置はゲームのまま）
        static void RefitMain(Tutorial tu)
        {
            try
            {
                if (tu == null) return;
                var txt = MainText(tu); var lay = MainPanel(tu); var st = Settings(tu); var icons = Icons(tu);
                if (txt == null || lay == null || st == null || txt.textMeshPro == null) return;
                var tmp = txt.textMeshPro;
                float maxW;
                Vector2 pv = Measure(tmp, st.maxTextWidth, out maxW);
                if (Mathf.Abs(txt.width - pv.x) < 0.5f && Mathf.Abs(txt.height - pv.y) < 0.5f) return;
                float w0 = txt.width, h0 = txt.height;
                txt.width = pv.x; txt.height = pv.y;
                tmp.ForceMeshUpdate();
                float num = txt.x + pv.x;
                SLayout right = null;
                if (icons != null) foreach (var ic in icons) if (ic != null && ic.x > txt.x) right = ic;   // 字より右の印（ShowTutorial の rightIcon）
                if (right != null) { right.x = num + st.innerPadding; num = right.x + right.width; }
                num += st.marginX;
                lay.width = num;
                lay.height = pv.y + 2f * st.marginY;
                lay.centerX = 0.5f * lay.parentRect.width;
                txt.centerY = lay.middleY;
                if (!_loggedMain)
                {
                    _loggedMain = true;
                    Plugin.I.Info($"チュートリアルの真ん中の枠を日本語で測り直した（字の枠 {w0:F0}×{h0:F0} → {pv.x:F0}×{pv.y:F0}、上限の幅 {maxW:F0}、折り返し {tmp.enableWordWrapping}）");
                }
            }
            catch (Exception e) { Plugin.I.Info("チュートリアルの真ん中の枠の測り直しに失敗: " + e.Message); }
        }

        // ---- 日本語の字幕と重なるときは真ん中の枠を上へずらす
        const float Margin = 8f;      // 字幕との間（画面の px）
        const float Speed = 900f;     // ずらす速さ（枠の単位／秒）
        static RectTransform _rt;
        static float _lastY = float.NaN, _shift;
        static readonly Vector3[] _c = new Vector3[4];

        internal static bool GuiRect(RectTransform rt, out Rect r)
        {
            r = default;
            var canvas = rt.GetComponentInParent<Canvas>();
            if (canvas == null) return false;
            var root = canvas.rootCanvas;
            Camera cam = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            rt.GetWorldCorners(_c);
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, _c[i]);
                x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y);
            }
            r = Rect.MinMaxRect(x0, Screen.height - y1, x1, Screen.height - y0);   // 左上が原点・下が +y
            return r.width > 0f && r.height > 0f;
        }

        internal static void LateUpdate(List<Rect> subs)
        {
            try
            {
                var tu = _tu;
                if (tu == null) return;
                var lay = MainPanel(tu);
                if (lay == null) return;
                var rt = lay.rectTransform;
                if (rt != _rt) { _rt = rt; _lastY = float.NaN; _shift = 0f; }
                if (!rt.gameObject.activeInHierarchy) return;
                float y = rt.anchoredPosition.y;
                bool rewritten = float.IsNaN(_lastY) || Mathf.Abs(y - _lastY) > 0.01f;   // ゲーム（SLayout の動き）が位置を書き直した
                float baseY = rewritten ? y : y - _shift;
                float applied = rewritten ? 0f : _shift;
                float target = 0f;
                Rect pr;
                if (Plugin.ModeNow != "Off" && lay.groupAlpha > 0.01f && subs.Count > 0 && GuiRect(rt, out pr) && rt.rect.height > 0f)
                {
                    float pxPer = pr.height / rt.rect.height;
                    var p0 = pr; p0.y += applied * pxPer;   // ずらす前の枠
                    float need = 0f;
                    // 英語の字幕も含めたので、上へずらした先で別の字幕（英語の上の日本語など）に重なることがある → 重ならなくなるまで繰り返す
                    for (int pass = 0; pass < 6; pass++)
                    {
                        var p1 = p0; p1.y -= need;
                        float more = 0f;
                        foreach (var s in subs)
                        {
                            if (s.xMax <= p1.xMin || s.xMin >= p1.xMax) continue;            // 横で重ならない
                            if (s.yMin - Margin >= p1.yMax || s.yMax + Margin <= p1.yMin) continue;   // 縦で重ならない
                            more = Mathf.Max(more, p1.yMax - (s.yMin - Margin));             // 枠の下を字幕の上より上に
                        }
                        if (more <= 0.01f) break;
                        need += more;
                    }
                    need = Mathf.Min(need, Mathf.Max(0f, p0.yMin));   // 画面の上へははみ出させない
                    target = need / pxPer;
                }
                if (Mathf.Abs(target - _shift) < 0.01f && !rewritten && target == 0f) { _lastY = y; return; }
                _shift = Mathf.MoveTowards(_shift, target, Speed * Time.unscaledDeltaTime);
                float ny = baseY + _shift;
                if (Mathf.Abs(ny - y) > 0.01f)
                {
                    var ap = rt.anchoredPosition; ap.y = ny; rt.anchoredPosition = ap;
                }
                _lastY = ny;
                if (target > 0f && !_loggedMove) { _loggedMove = true; Plugin.I.Info($"チュートリアルの真ん中の枠を字幕の上へずらした（{target:F0}）"); }
            }
            catch (Exception e) { if (!_loggedMove) { _loggedMove = true; Plugin.I.Info("チュートリアルの枠をずらすのに失敗: " + e.Message); } }
        }
    }
}
