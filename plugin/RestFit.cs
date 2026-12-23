// 休む画面の本文が語の途中で折れる件（2026-12-24 F11 20261224_022000: 「体力の回復は 祝福されてい／る」）:
//   ゲームは "Health regain will be <color=#36FF00>blessed</color>" を 1 つの文で入れ（RestWidget.cs 147〜159 行）、
//   XUnity が色の外と中を別に訳して「体力の回復は <color>祝福されている</color>」になる。TMP は日本語をどの字の間でも折るので、
//   幅が足りないと最後の 1 字だけが次の行に落ちる。チュートリアルの吹き出しと同じ ClauseWrap（空白・読点の所でだけ折る）を当てる。
//   RefreshLabels は表示中ほぼ毎フレーム呼ばれる（RestWidget.cs 180 行）ので、訳が 1 フレーム遅れても次の呼び出しで当たる。
using System;
using HarmonyLib;
using TMPro;

namespace HighlandSongJa
{
    static class RestFit
    {
        static readonly AccessTools.FieldRef<RestWidget, SLayout> Desc = AccessTools.FieldRefAccess<RestWidget, SLayout>("_temperatureDescription");
        static bool _logged;

        internal static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(RestWidget), "RefreshLabels");
            if (m == null) { Plugin.I.Info("RestWidget.RefreshLabels が見つからない（休む画面の本文の折り返しは直さない）"); return; }
            h.Patch(m, postfix: new HarmonyMethod(typeof(RestFit), nameof(Postfix)));
        }

        static void Postfix(RestWidget __instance)
        {
            try
            {
                if (Plugin.ModeNow == "Off") return;
                var d = Desc(__instance);
                TMP_Text tmp = d != null ? d.textMeshPro : null;
                if (tmp == null) return;
                string s = tmp.text;
                if (string.IsNullOrEmpty(s) || s.Contains("<nobr>")) return;
                float w = tmp.rectTransform.rect.width;
                if (w <= 0f) return;
                string cw = TutorialFit.ClauseWrap(tmp, s, w);
                if (cw == s) return;
                tmp.text = cw;
                if (!_logged) { _logged = true; Plugin.I.Info($"休む画面の本文を空白の所でだけ折るようにした（幅 {w:F0}）: {cw}"); }
            }
            catch (Exception e) { if (!_logged) { _logged = true; Plugin.I.Info("休む画面の本文の折り返しの直しに失敗: " + e.Message); } }
        }
    }
}
