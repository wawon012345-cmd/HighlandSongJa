// ズームアウトの「遠くを見る」の案内（LookFurtherPrompt。画面の下の真ん中）が、
//   モノローグの字幕（英語の字とその上の日本語の字幕）に重なる。英語のゲームでも英語の字幕とほぼ重なる位置。
//   字幕が出ていて重なるときだけ、案内を字幕（日本語の字幕も含む）より上へずらす。字幕が消えたら元へ戻す。
//   ずらし方はチュートリアルの枠（TutorialFit.LateUpdate）と同じ: 重ならなくなるまで上へ、少しずつ動かす
using System;
using System.Collections.Generic;
using UnityEngine;

namespace HighlandSongJa
{
    static class LookFurtherFit
    {
        const float Margin = 8f;      // 字幕との間（画面の px）
        const float Speed = 900f;     // ずらす速さ（枠の単位／秒）
        static LookFurtherPrompt _p;
        static RectTransform _rt;
        static float _lastY = float.NaN, _shift, _findAt;
        static bool _logged;

        internal static void LateUpdate(List<Rect> subs)
        {
            try
            {
                if (_p == null)
                {
                    if (Time.unscaledTime < _findAt) return;
                    _findAt = Time.unscaledTime + 2f;
                    _p = UnityEngine.Object.FindObjectOfType<LookFurtherPrompt>();
                    if (_p == null) return;
                }
                var rt = _p.transform as RectTransform;
                if (rt == null) return;
                if (rt != _rt) { _rt = rt; _lastY = float.NaN; _shift = 0f; }
                if (!rt.gameObject.activeInHierarchy) return;
                float y = rt.anchoredPosition.y;
                bool rewritten = float.IsNaN(_lastY) || Mathf.Abs(y - _lastY) > 0.01f;   // ゲームが位置を書き直した
                float baseY = rewritten ? y : y - _shift;
                float applied = rewritten ? 0f : _shift;
                float target = 0f;
                var lay = _p.layout;
                Rect pr;
                if (Plugin.ModeNow != "Off" && lay != null && lay.groupAlpha > 0.01f && subs.Count > 0 && TutorialFit.GuiRect(rt, out pr) && rt.rect.height > 0f)
                {
                    float pxPer = pr.height / rt.rect.height;
                    var p0 = pr; p0.y += applied * pxPer;   // ずらす前の枠
                    float need = 0f;
                    for (int pass = 0; pass < 6; pass++)
                    {
                        var p1 = p0; p1.y -= need;
                        float more = 0f;
                        foreach (var s in subs)
                        {
                            if (s.xMax <= p1.xMin || s.xMin >= p1.xMax) continue;
                            if (s.yMin - Margin >= p1.yMax || s.yMax + Margin <= p1.yMin) continue;
                            more = Mathf.Max(more, p1.yMax - (s.yMin - Margin));
                        }
                        if (more <= 0.01f) break;
                        need += more;
                    }
                    need = Mathf.Min(need, Mathf.Max(0f, p0.yMin));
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
                if (target > 0f && !_logged) { _logged = true; Plugin.I.Info($"「遠くを見る」の案内を字幕の上へずらした（{target:F0}）"); }
            }
            catch (Exception e) { if (!_logged) { _logged = true; Plugin.I.Info("「遠くを見る」の案内をずらすのに失敗: " + e.Message); } }
        }
    }
}
