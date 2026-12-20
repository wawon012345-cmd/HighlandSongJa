// クリア時のダイアログを日本語にする（XUnity の表だけでは 1 行目しか訳せない）:
//   ゲームは台本の newGamePlusText を 1 つの文で受け取り（decomp Narrative.cs 3597-3608）、見出し・本文・ボタンに分けて Dialogue.Show に渡す。
//   XUnity の sr:（分けて訳す行）は 1 行目しか効かなかった（2 行目からは英語のまま。理由は未確認）。
//   → NewGamePlusText の戻り値を、プラグインが行ごとに XUnity の表（HighlandUI.txt）で訳してから渡す。
//     「<b>見出し</b>: 値」の行は見出しと値を別々に、「<br>本文」の行は文（. ? ! の後）ごとに引く。引けない所は英語のまま残し、ログに書く
using System;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
// クリアのダイアログを 4 つの要素に: 見出し・成績・次の目標の文・ボタン: //   ・クリアのダイアログが出ている間 Showing を立て、ElementFonts.MatchPath が部品の場所を「Dialogue@クリア」と読み替える
//     （Dialogue.Show の見出しが、最後に作った旅の終わりの見出しと同じなら、クリアのダイアログ）
//   ・「次は〜できるかな」の段落（<br> の行）は、要素「^@クリアのダイアログ/次の目標$」のフォント・倍率で囲む（ElementFonts.WrapPart）
//   ・段落は文ごとに改行する（「…引き継がれる。」で 1 行、次の文で 1 行。行の途中で折れて「る。」だけ次の行に出るのを避ける）

namespace HighlandSongJa
{
    static class NewGamePlus
    {
        static readonly Regex HeadLine = new Regex(@"^<b>(.+?)</b>:\s*(.*)$");
        static readonly Regex Sentence = new Regex(@"(?<=[.?!])\s+");

        internal static bool Showing;      // クリアのダイアログが出ている
        static string _lastTitle;           // 最後に作った旅の終わりの見出し（訳したあと）

        internal static void Patch(Harmony h)
        {
            var show = AccessTools.Method(typeof(Dialogue), "Show");
            if (show != null) h.Patch(show, prefix: new HarmonyMethod(typeof(NewGamePlus), nameof(ShowPrefix)));
            else Plugin.I.Info("旅の終わりの文: Dialogue.Show が見つからない（クリアのダイアログの要素は当たらない）");
            var m = AccessTools.Method(typeof(Narrative), "NewGamePlusText");
            if (m == null) { Plugin.I.Info("旅の終わりの文: NewGamePlusText が見つからない"); return; }
            h.Patch(m, postfix: new HarmonyMethod(typeof(NewGamePlus), nameof(Postfix)));
        }

        static string Tr(string s, StringBuilder miss)
        {
            if (string.IsNullOrWhiteSpace(s)) return s;
            if (ElementFonts.XuTranslate(s, out var t)) return t;
            if (System.Linq.Enumerable.Any(s, char.IsLetter)) miss.Append(" [").Append(s).Append(']');
            return s;
        }

        static void ShowPrefix(string title)
        {
            try
            {
                bool now = title != null && title == _lastTitle;
                if (now == Showing) return;
                Showing = now;
                ElementFonts.ForgetElements();
                Plugin.I.Info(now ? "クリアのダイアログの要素に切り替えた" : "確認のダイアログの要素に戻した");
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa クリアのダイアログ: " + e); }
        }

        static void Postfix(ref Narrative.NewGamePlusStrings __result)
        {
            try
            {
                if (Plugin.ModeNow == "Off") return;
                var miss = new StringBuilder();
                string en = __result.subtitle;
                __result.title = Tr(__result.title, miss);
                __result.buttonText = Tr(__result.buttonText, miss);
                if (!string.IsNullOrEmpty(en))
                {
                    var lines = en.Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i];
                        var hm = HeadLine.Match(ln);
                        if (hm.Success)
                        {
                            lines[i] = "<b>" + Tr(hm.Groups[1].Value, miss) + "</b>：" + Tr(hm.Groups[2].Value, miss);
                            continue;
                        }
                        string pre = "";
                        if (ln.StartsWith("<br>")) { pre = "<br>"; ln = ln.Substring(4); }
                        // 文ごとに引いて改行でつなぐ。全部の文が引けなければ、前と同じく段落ごと引く（引けなければ文ごとのまま）
                        var parts = Sentence.Split(ln);
                        var tr = new string[parts.Length]; bool all = true;
                        for (int k = 0; k < parts.Length; k++)
                        {
                            if (string.IsNullOrWhiteSpace(parts[k])) { tr[k] = ""; continue; }
                            if (ElementFonts.XuTranslate(parts[k], out var t1)) tr[k] = t1; else { all = false; tr[k] = parts[k]; }
                        }
                        string body;
                        if (all) body = string.Join("\n", System.Array.FindAll(tr, x => x.Length > 0));
                        else if (ElementFonts.XuTranslate(ln, out var whole)) body = whole;
                        else
                        {
                            var sb = new StringBuilder();
                            foreach (var p in parts) sb.Append(Tr(p, miss));
                            body = sb.ToString();
                        }
                        lines[i] = pre + ElementFonts.WrapPart("@クリアのダイアログ/次の目標", body);
                    }
                    __result.subtitle = string.Join("\n", lines);
                }
                _lastTitle = __result.title;
                Plugin.I.Info("旅の終わりの文を訳した: " + __result.title + " / " + __result.subtitle.Replace("\n", "｜") + " / " + __result.buttonText
                              + (miss.Length > 0 ? "　引けなかった:" + miss : ""));
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa 旅の終わりの文: " + e); }
        }
    }
}
