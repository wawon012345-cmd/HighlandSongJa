// 訳の中の印を付けた部分だけ、字を横に縮める（長体）。山々のゲール語名の後ろのカタカナ用
//   書き方: <link="縮">（デーラ・フォルタン）</link>      … 設定 [Narrow] Ratio の割合（既定 0.7）
//           <link="縮60">（デーラ・フォルタン）</link>    … 60%
//   フォントを替えるときは中に <font="HSJ <フォント.json の名前>"> を書く（例 <font="HSJ UD教科書体NP-R">）。
//     フォント.json の fonts にあるフォントは、ここで全部 TMP に登録する（要素に当てていなくても使える）
//   仕組み: 1) 字を設定するとき（TMP_Text.text）に、印の中へ <mspace=0.70em> を入れる → TMP が並べる時点で 1 字の送りが 0.7 字になる
//              （折り返し・自動の縮小も詰めた幅で計算される）。全角の字（カタカナ・（）・「・」）は送りが 1 字なので、ちょうど詰まる
//           2) 並べたあと（TEXT_CHANGED）、印の中の字の形を、字の中心を軸に横 0.7 倍にする
using System;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace HighlandSongJa
{
    static class Narrow
    {
        internal static ConfigEntry<float> Ratio;
        static readonly Regex Mark = new Regex("<link=\"縮(\\d*)\">(?!<mspace)");
        static readonly Regex MarkEnd = new Regex("(<link=\"縮\\d*\"><mspace=[\\d.]+em>.*?)</link>", RegexOptions.Singleline);

        internal static void Bind(ConfigFile cfg)
        {
            Ratio = cfg.Bind("Narrow", "Ratio", 0.7f, "訳の <link=\"縮\">…</link> の中の字を横に縮める割合（<link=\"縮60\"> のように書けば 60%）");
        }

        internal static void Patch(Harmony h)
        {
            h.Patch(AccessTools.PropertySetter(typeof(TMP_Text), "text"), prefix: new HarmonyMethod(typeof(Narrow), nameof(TextPrefix)));
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);
        }

        static float RatioOf(string digits)
        {
            int p;
            if (!string.IsNullOrEmpty(digits) && int.TryParse(digits, out p) && p > 0 && p <= 100) return p / 100f;
            return Mathf.Clamp(Ratio.Value, 0.2f, 1f);
        }

        // 1) 印の中へ <mspace> を入れる（もう入っていれば何もしない）
        static void TextPrefix(ref string value)
        {
            try
            {
                if (value == null || value.IndexOf("<link=\"縮", StringComparison.Ordinal) < 0) return;
                using var _prof = Prof.S("Narrow.TextPrefix");
                value = Mark.Replace(value, m => m.Value + "<mspace=" + RatioOf(m.Groups[1].Value).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "em>");
                value = MarkEnd.Replace(value, m => m.Groups[1].Value.EndsWith("</mspace>") ? m.Value : m.Groups[1].Value + "</mspace></link>");
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa Narrow: " + e); }
        }

        // 2) 並べたあと、印の中の字の形を横に縮める
        static void OnTextChanged(UnityEngine.Object obj)
        {
            var t = obj as TMP_Text;
            if (t == null) return;
            try
            {
                var ti = t.textInfo;
                if (ti == null || ti.linkCount == 0) return;
                using var _prof = Prof.S("Narrow.OnTextChanged");
                bool changed = false;
                for (int L = 0; L < ti.linkCount; L++)
                {
                    var li = ti.linkInfo[L];
                    string id = li.GetLinkID();
                    if (id == null || !id.StartsWith("縮")) continue;
                    float r = RatioOf(id.Substring(1));
                    for (int k = li.linkTextfirstCharacterIndex; k < li.linkTextfirstCharacterIndex + li.linkTextLength && k < ti.characterCount; k++)
                    {
                        var ci = ti.characterInfo[k];
                        if (!ci.isVisible) continue;
                        var v = ti.meshInfo[ci.materialReferenceIndex].vertices;
                        int vi = ci.vertexIndex;
                        float cx = (v[vi].x + v[vi + 2].x) / 2f;
                        for (int j = 0; j < 4; j++) v[vi + j].x = cx + (v[vi + j].x - cx) * r;
                        changed = true;
                    }
                }
                if (changed) t.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa Narrow: " + e); }
        }
    }
}
