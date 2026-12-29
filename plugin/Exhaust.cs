// 疲れ・寒さで崩れるモイラの台詞を、日本語の訳も崩す
// 英語の決まり（InkStylingUtility.ExhaustifyDialogueText、NarrativePresenter.cs 366 行でモイラの吹き出しだけに使う）:
//   空白で区切った語ごとに
//   疲れ: 最初の I / you / I'm / but / if を「I... I」と繰り返す（1 回）
//   寒さ: 語の頭が ch sh th ph dr cl cr c kn k m p tr t fr f br bl b なら「Th-there」（20% で「Th-th-there」）。
//         起こる確率は 1 回ごとに 0.33 ずつ下がる
//   疲れか寒さ: 2〜4 語ごとに語の後へ「...」（句読点で終わる語の後には入れない）。体力が半分以上なら間隔 +2
// 2026-12-23 ユーザー了承で作り直し（さいころをやめ、英語で実際に崩れた所に合わせる）:
//   ・崩した英文と崩す前の英文を語ごとに比べ、どもった語・回数（1 か 2）、「...」を足した語、疲れの繰り返しを数える
//   ・どもった語が山の名前の中の語なら、その語に当たる日本語の部分をどもらせる（translation/名前の分け方.tsv → 文節の表の 4 列目）
//   ・ほかのどもりは、英語の語に当たる日本語の文節をどもらせる（2026-12-28 ユーザー決定。語の対応は stutter_words.tsv）
//     対応の表に無い語（the・to・from など）と、表の日本語が訳に無い語だけ、文頭に近い文節から順に
//     当たる文節はあるが、頭の読みが無い（英字など。数字は 12-28 から読みを付けた）・もうどもっている・疲れの繰り返しが付くときは、別の語へは移さず捨てる
//     回数は英語と同じ（同じ文節は 2 度崩さない。足りなければ捨てる）
//   ・頭の字は実際の字（カタカナはカタカナのまま。漢字は読みの頭のひらがな）。開き括弧・_ の後ろに入れる（「き、金属の川」）
//   ・「…」は英語と同じ数。英語の文の中の位置の割合に近い文節の後へ（最後の文節の後・句読点の後には入れない）
//   ・疲れ: 英語で繰り返したときだけ、文節の頭の「私・わたし・あなた…」を「私…私」と繰り返す（当たる語が無ければしない）
// 文節の表（ja_bunsetsu.tsv）は tools/make_ja_tsv.py が janome で作る。名前の文節は中の部分を \x1f で区切る
// 崩した英文と、崩す前の英文・崩れ方を ExhaustifyDialogueText の後で覚え、表示の直前（AnimatedTextView.Setup）で取り出す
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;

namespace HighlandSongJa
{
    static class Exhaust
    {
        internal class Stutter { public int Word; public string Text; public int Reps; }
        internal class Rec
        {
            public string Line; public bool Tired, VeryTired, Cold;
            public string[] Words;                                   // 崩す前の英文を空白で区切った語
            public List<Stutter> Stutters = new List<Stutter>();     // どもった語（語の番号・語・回数）
            public List<int> Ellipses = new List<int>();             // 「...」を後ろに足した語の番号
            public bool TiredRepeat;                                 // 疲れの「I... I」があったか
        }
        class Entry { public string[] Chunks, Heads, En; }
        static readonly Dictionary<string, Rec> BySig = new Dictionary<string, Rec>();
        static readonly Queue<string> Order = new Queue<string>();
        static readonly Dictionary<string, Entry> Bunsetsu = new Dictionary<string, Entry>();

        static readonly Dictionary<string, string[]> WordJa = new Dictionary<string, string[]>();   // 英語の語 → 日本語の文節の頭（先に書いた物から探す）

        static readonly string[] TiredWords = { "わたし", "私", "あなた", "あんた", "お前", "君", "だけど", "けど", "でも", "もし" };
        const string PunctEnd = "、。！？…」』）,.!?";
        const string LeadSkip = "「『（“‘_…・ 　";
        const char PartSep = '\x1f';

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
                var r = new Rec { Line = dialogueLine, Tired = tired, VeryTired = veryTired, Cold = cold };
                Parse(r, dialogueLine, __result);
                if (!BySig.ContainsKey(s)) { Order.Enqueue(s); while (Order.Count > 64) BySig.Remove(Order.Dequeue()); }
                BySig[s] = r;
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa: " + e); }
        }

        /// <summary>崩す前と後の英文を語ごとに比べ、どもり・「...」・疲れの繰り返しを数える（ExhaustifyDialogueText の作りどおり）</summary>
        static void Parse(Rec r, string line, string result)
        {
            var orig = line.Split(' ');
            var res = result.Split(' ');
            r.Words = orig;
            int j = 0;
            for (int i = 0; i < orig.Length && j < res.Length; i++)
            {
                string w = orig[i];
                if (w.Length == 0) continue;   // 空の語は崩した文では消える
                string t = res[j];
                if (!r.TiredRepeat && t == w + "..." && j + 1 < res.Length && res[j + 1].StartsWith(w))
                {
                    r.TiredRepeat = true; j++; t = res[j];
                }
                if (t.EndsWith("...") && !w.EndsWith(".") && t.Length >= w.Length + 3)
                {
                    r.Ellipses.Add(i); t = t.Substring(0, t.Length - 3);
                }
                if (t != w)
                {
                    int diff = t.Length - w.Length;
                    for (int p = 2; p >= 1; p--)
                    {
                        if (diff <= 0 || diff % (p + 1) != 0) continue;
                        int reps = diff / (p + 1);
                        if (reps < 1 || reps > 2 || w.Length < p) continue;
                        if (t.EndsWith(w.Substring(p)) && t.StartsWith(w.Substring(0, p)))
                        { r.Stutters.Add(new Stutter { Word = i, Text = w, Reps = reps }); break; }
                    }
                }
                j++;
            }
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
                var chunks = p[1].Replace("\\n", "\n").Split('|');
                var heads = p[2].Split('|');
                var en = p.Length >= 4 ? p[3].Split('|') : new string[0];
                Bunsetsu[p[0].Replace("\\n", "\n")] = new Entry { Chunks = chunks, Heads = heads, En = en };
            }
        }

        internal static int Count => Bunsetsu.Count;
        internal static int WordCount => WordJa.Count;

        /// <summary>英語の語と日本語の文節の頭の対応（stutter_words.tsv: 英語の語形を , で<TAB>日本語を | で）。無ければ全部のどもりが文頭からになる</summary>
        internal static void LoadWords(string path)
        {
            WordJa.Clear();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length < 2) continue;
                var ja = p[1].Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var w in p[0].Split(',')) if (w.Length > 0 && ja.Length > 0) WordJa[w] = ja;
            }
        }

        static bool TryWord(string w, out string[] ja)
        {
            w = w.Replace('’', '\'');
            string n = NormWord(w);
            return WordJa.TryGetValue(n, out ja) || WordJa.TryGetValue(NormWord(w.Split('-')[0]), out ja);
        }

        /// <summary>訳の文節（表に無ければ false）。通知の語の分け方に使う</summary>
        internal static bool TryParts(string ja, out string[] parts)
        {
            Entry v;
            if (ja != null && Bunsetsu.TryGetValue(ja, out v))
            {
                parts = new string[v.Chunks.Length];
                for (int i = 0; i < parts.Length; i++) parts[i] = v.Chunks[i].Replace(PartSep.ToString(), "");
                return true;
            }
            parts = null; return false;
        }

        // 英語の語を比べる形に（小文字・前後の句読点と引用符を除く）
        static string NormWord(string w)
        {
            return w.Trim('.', ',', '!', '?', ';', ':', '"', '\'', '“', '”', '‘', '’', '(', ')', '…', '*', '_', '-').ToLowerInvariant();
        }

        static int SkipLead(string s)
        {
            int k = 0;
            while (k < s.Length && LeadSkip.IndexOf(s[k]) >= 0) k++;
            return k;
        }

        /// <summary>訳を英語の崩れ方に合わせて崩す。文節の表に無い訳はそのまま</summary>
        internal static string Apply(string ja, Rec r)
        {
            Entry b;
            if (r == null || !Bunsetsu.TryGetValue(ja, out b)) return ja;
            int n = b.Chunks.Length;
            var parts = new string[n][]; var heads = new string[n][]; var groups = new string[n][];
            for (int i = 0; i < n; i++)
            {
                parts[i] = b.Chunks[i].Split(PartSep);
                heads[i] = (i < b.Heads.Length ? b.Heads[i] : "").Split(PartSep);
                groups[i] = i < b.En.Length && b.En[i].Length > 0 ? b.En[i].Split(PartSep) : null;
            }
            var reps = new Dictionary<long, int>();   // (文節, 部分) → どもる回数
            var used = new bool[n];

            // 英文の語（比べる形）の集まり: 名前が英文にあるかを見る
            var lineWords = new HashSet<string>();
            if (r.Words != null) foreach (var w in r.Words) foreach (var sw in w.Split('-')) { var x = NormWord(sw); if (x.Length > 0) lineWords.Add(x); }

            var others = new List<Stutter>();
            foreach (var st in r.Stutters)
            {
                string first = NormWord(st.Text.Split('-')[0]);
                bool placed = false;
                for (int i = 0; i < n && !placed; i++)
                {
                    if (groups[i] == null) continue;
                    // この名前の語が全部英文にあるときだけ、名前として扱う
                    bool present = true;
                    foreach (var g in groups[i]) foreach (var gw in g.Split(' ', '-')) { var x = NormWord(gw); if (x.Length > 0 && !lineWords.Contains(x)) present = false; }
                    if (!present) continue;
                    for (int g = 0; g < groups[i].Length && g < parts[i].Length; g++)
                    {
                        bool hit = false;
                        foreach (var gw in groups[i][g].Split(' ', '-')) if (NormWord(gw) == first) hit = true;
                        if (!hit) continue;
                        long key = (long)i * 64 + g;
                        if (!reps.ContainsKey(key) && g < heads[i].Length && heads[i][g].Length > 0) { reps[key] = st.Reps; used[i] = true; }
                        placed = true; break;
                    }
                }
                if (!placed) others.Add(st);
            }
            //   疲れの繰り返し（私…私）を付ける文節は飛ばす: 英語は繰り返した語をどもらせない
            //   （work/decomp/InkStylingUtility.cs 146-150 行の else if。12-24 Gemini の指摘「私…わ、私」）
            int tiredChunk = -1;
            if (r.TiredRepeat)
                for (int i = 0; i < n && tiredChunk < 0; i++)
                {
                    if (b.Chunks[i] == "\n" || parts[i].Length == 0) continue;
                    string p0 = parts[i][0], body0 = p0.Substring(SkipLead(p0));
                    foreach (var w in TiredWords) if (body0.StartsWith(w)) { tiredChunk = i; break; }
                }
            // 名前の外のどもり: 英語の語に当たる文節へ。当たらない語だけ outside に残す
            var outside = new List<int>();
            foreach (var st in others)
            {
                string[] want;
                if (!TryWord(st.Text, out want)) { outside.Add(st.Reps); continue; }
                bool hit = false, done = false;
                foreach (var w in want)
                {
                    for (int i = 0; i < n && !done; i++)
                    {
                        if (b.Chunks[i] == "\n" || parts[i][0].Length == 0) continue;
                        string p0 = parts[i][0];
                        if (string.CompareOrdinal(p0, SkipLead(p0), w, 0, w.Length) != 0) continue;
                        // 「書いて|ある」「待って|いる」のような補助の「ある・いる」は当てない（There's → 書いてあ、ある にしない）
                        if (i > 0 && (w.StartsWith("あ") || w.StartsWith("い")) && w.Length <= 2 && (b.Chunks[i - 1].EndsWith("て") || b.Chunks[i - 1].EndsWith("で"))) continue;
                        hit = true;
                        if (used[i] || i == tiredChunk || heads[i][0].Length == 0) continue;
                        reps[(long)i * 64] = st.Reps; used[i] = true; done = true;
                    }
                    if (done) break;
                }
                if (!hit) outside.Add(st.Reps);
            }
            // 残り: 文頭に近い文節から順に
            int oi = 0;
            for (int i = 0; i < n && oi < outside.Count; i++)
            {
                if (used[i] || i == tiredChunk || b.Chunks[i] == "\n" || heads[i][0].Length == 0) continue;
                reps[(long)i * 64] = outside[oi++]; used[i] = true;
            }

            // 「…」: 英語の文の中の位置の割合に近い文節の後へ
            var ell = new bool[n];
            int words = r.Words != null ? r.Words.Length : 0;
            var content = new List<int>();
            for (int i = 0; i < n; i++) if (b.Chunks[i] != "\n" && b.Chunks[i].Length > 0) content.Add(i);
            if (words > 0 && content.Count >= 2)
                foreach (int wi in r.Ellipses)
                {
                    int t = (int)Math.Floor((wi + 1) * (double)content.Count / words) - 1;
                    t = Math.Max(0, Math.Min(content.Count - 2, t));
                    for (int d = 0; d < content.Count; d++)
                    {
                        int k = t + (d % 2 == 0 ? d / 2 : -(d / 2 + 1));
                        if (k < 0 || k > content.Count - 2) continue;
                        string c = b.Chunks[content[k]].Replace(PartSep.ToString(), "");
                        if (ell[content[k]] || c.Length == 0 || PunctEnd.IndexOf(c[c.Length - 1]) >= 0) continue;
                        ell[content[k]] = true; break;
                    }
                }

            var sb = new StringBuilder();
            bool tiredDone = !r.TiredRepeat;
            for (int i = 0; i < n; i++)
            {
                if (b.Chunks[i] == "\n") { sb.Append('\n'); continue; }
                for (int g = 0; g < parts[i].Length; g++)
                {
                    string p = parts[i][g];
                    int lead = SkipLead(p);
                    string body = p.Substring(lead);
                    sb.Append(p, 0, lead);
                    if (!tiredDone && g == 0)
                        foreach (var w in TiredWords) if (body.StartsWith(w)) { sb.Append(w + "…"); tiredDone = true; break; }
                    int rp;
                    if (reps.TryGetValue((long)i * 64 + g, out rp) && g < heads[i].Length)
                        for (int k = 0; k < rp; k++) sb.Append(heads[i][g] + "、");
                    sb.Append(body);
                }
                if (ell[i]) sb.Append('…');
            }
            return sb.ToString();
        }
    }
}
