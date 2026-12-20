// 疲れ・寒さで崩れるモイラの台詞を、日本語の訳も同じ決まりで崩す（「英語どおり」）
// 英語の決まり（InkStylingUtility.ExhaustifyDialogueText、NarrativePresenter.cs 366 行でモイラの吹き出しだけに使う）:
//   疲れ: 最初の I / you / I'm / but / if を「I... I」と繰り返す（1 回）
//   寒さ: 語の頭が ch sh th ph dr cl cr c kn k m p tr t fr f br bl b なら「Th-there」（20% で「Th-th-there」）。
//         起こる確率は 1 回ごとに 0.33 ずつ下がる
//   疲れか寒さ: 2〜4 語ごとに語の後へ「...」（句読点で終わる語の後には入れない）。体力が半分以上なら間隔 +2
// 日本語: 語 → 文節（tools/make_ja_tsv.py が janome で切り、頭の読みと一緒に ja_bunsetsu.tsv に書く）
//   疲れ: 文節の頭の「私・わたし・あなた・あんた・お前・君・でも・だけど・けど・もし」を「私…私、」と繰り返す
//   寒さ: 文節の頭の音がか行・し・ち・た行・ふ・ま行・ぱ行・ば行・ど なら「ま、まだ」（20% で「ま、ま、まだ」）
//   「...」→「…」1 字
// 崩した英文と、崩す前の英文・疲れ方を ExhaustifyDialogueText の後で覚え、表示の直前（AnimatedTextView.Setup）で取り出す
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;

namespace HighlandSongJa
{
    static class Exhaust
    {
        internal class Rec { public string Line; public bool Tired, VeryTired, Cold; }
        static readonly Dictionary<string, Rec> BySig = new Dictionary<string, Rec>();
        static readonly Queue<string> Order = new Queue<string>();
        // 訳 → 文節と頭の読み
        static readonly Dictionary<string, KeyValuePair<string[], string[]>> Bunsetsu = new Dictionary<string, KeyValuePair<string[], string[]>>();
        static readonly System.Random Rnd = new System.Random();

        static readonly string[] TiredWords = { "わたし", "私", "あなた", "あんた", "お前", "君", "だけど", "けど", "でも", "もし" };
        const string StutterHeads = "かきくけこしちたてとつふまみむめもぱぴぷぺぽばびぶべぼど";
        const string PunctEnd = "、。！？…」』）,.!?";

        internal static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(InkStylingUtility), "ExhaustifyDialogueText");
            h.Patch(m, postfix: new HarmonyMethod(typeof(Exhaust), nameof(Post)));
        }

        static void Post(string dialogueLine, bool tired, bool veryTired, bool cold, string __result)
        {
            try
            {
                if (!(tired || cold) || __result == null) return;
                // 「...」を足しただけの崩しも見分けるため、句読点を残した形（Plugin.Loose: 印と _ § を除いたもの）で覚える
                string s = Plugin.Loose(__result);
                if (s.Length == 0 || s == Plugin.Loose(dialogueLine)) return;   // 崩れていない
                if (!BySig.ContainsKey(s)) { Order.Enqueue(s); while (Order.Count > 64) BySig.Remove(Order.Dequeue()); }
                BySig[s] = new Rec { Line = dialogueLine, Tired = tired, VeryTired = veryTired, Cold = cold };
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa: " + e); }
        }

        /// <summary>表示する文が、崩した英文として覚えたものなら、その記録を返す</summary>
        internal static Rec Find(string shown)
        {
            Rec r;
            return BySig.TryGetValue(Plugin.Loose(shown), out r) ? r : null;
        }

        internal static void Load(string path)
        {
            Bunsetsu.Clear();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length < 3) continue;
                Bunsetsu[p[0].Replace("\\n", "\n")] = new KeyValuePair<string[], string[]>(p[1].Replace("\\n", "\n").Split('|'), p[2].Split('|'));
            }
        }

        internal static int Count => Bunsetsu.Count;

        /// <summary>訳の文節（表に無ければ false）。通知の語の分け方に使う</summary>
        internal static bool TryParts(string ja, out string[] parts)
        {
            KeyValuePair<string[], string[]> v;
            if (ja != null && Bunsetsu.TryGetValue(ja, out v)) { parts = v.Key; return true; }
            parts = null; return false;
        }

        /// <summary>訳を英語と同じ決まりで崩す。文節の表に無い訳はそのまま</summary>
        internal static string Apply(string ja, Rec r)
        {
            KeyValuePair<string[], string[]> b;
            if (r == null || !Bunsetsu.TryGetValue(ja, out b)) return ja;
            var chunks = b.Key; var heads = b.Value;
            var sb = new StringBuilder();
            bool done = false; int n = 0; int gap = Rnd.Next(2, 5);
            for (int i = 0; i < chunks.Length; i++)
            {
                string c = chunks[i];
                if (c == "\n") { sb.Append(c); continue; }
                string head = i < heads.Length ? heads[i] : "";
                string tw = null;
                if (r.Tired && !done) foreach (var w in TiredWords) if (c.StartsWith(w)) { tw = w; break; }
                if (tw != null) { sb.Append(tw + "…"); done = true; }
                else if (r.Cold && c.Length >= 2 && Rnd.NextDouble() < 1.0 - n * 0.33)
                {
                    if (head.Length > 0 && StutterHeads.IndexOf(head[0]) >= 0)
                    {
                        sb.Append(head + "、");
                        if (Rnd.NextDouble() < 0.2) sb.Append(head + "、");
                        n++;
                    }
                }
                gap--;
                sb.Append(c);
                if (c.Length > 0 && gap <= 0 && PunctEnd.IndexOf(c[c.Length - 1]) < 0 && (r.Tired || r.Cold))
                {
                    sb.Append("…");
                    gap = Rnd.Next(2, 5) + (r.VeryTired ? 0 : 2);
                }
            }
            return sb.ToString();
        }
    }
}
