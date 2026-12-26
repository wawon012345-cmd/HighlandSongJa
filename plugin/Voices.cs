// 冒頭の語りは同じ英文でも、遊ぶたびに話し手（ヘイミッシュ・母・二人）が変わる（台本の Joint／Hamish／Mother_VO_opening_intro）。
//   英文では話し手が決まらないので、台詞の命令（LegacyInstruction）が本文と一緒に持つ音声の名前（audioFilename、台本の # の印）で決める。
//   voice_speakers.tsv（音声の名前の頭<TAB>話者名。tools/make_ja_tsv.py が translation/台詞/音声の話者.tsv から作る）に当たれば、その名前を出す
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;

namespace HighlandSongJa
{
    static class Voices
    {
        static readonly Dictionary<string, string> AudioOf = new Dictionary<string, string>();   // 本文（Loose）→ 音声の名前
        static readonly Queue<string> Order = new Queue<string>();
        static readonly List<KeyValuePair<string, string>> Prefix = new List<KeyValuePair<string, string>>();
        // 音声ごとに訳を変える: 同じ英文を父と母が言う台詞（冒頭の語りなど）は、
        //   英文の辞書（ja.tsv）では訳を 1 つしか持てない。voice_ja.tsv（音声の名前<TAB>訳。tools/make_ja_tsv.py が
        //   translation/台詞/音声ごとの訳.tsv から作る）に音声の名前があれば、ja.tsv の訳より先にその訳を出す
        static readonly Dictionary<string, string> JaOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(LegacyInstruction), "TryParse");
            h.Patch(m, postfix: new HarmonyMethod(typeof(Voices), nameof(Post)));
        }

        static void Post(LegacyInstruction __result)
        {
            try
            {
                if (__result == null || string.IsNullOrEmpty(__result.content)) return;
                string k = Plugin.Loose(__result.content);
                if (k.Length == 0) return;
                // 2026-12-26 話者名の不具合 1: 音声の無い行は前は何もせず戻ったので、同じ英文を前に別の人が音声つきで言っていると
                //   その音声の話者名・音声ごとの訳が残っていた（Of course. など）。音声の無い行では、その英文の音声を忘れる
                //   （台詞は 1 行ずつ解析してすぐ表示する: work/decomp/Narrative.cs 2623 行）
                //   列（Order）からも外す（残すと、あとで同じ英文を音声つきで覚え直したとき古い位置のまま早く消える。12-26 Gemini の指摘）
                if (string.IsNullOrEmpty(__result.audioFilename))
                {
                    if (AudioOf.Remove(k))
                    {
                        int n = Order.Count;
                        for (int i = 0; i < n; i++) { var q = Order.Dequeue(); if (q != k) Order.Enqueue(q); }
                    }
                    return;
                }
                if (!AudioOf.ContainsKey(k)) { Order.Enqueue(k); while (Order.Count > 64) AudioOf.Remove(Order.Dequeue()); }
                AudioOf[k] = __result.audioFilename;
            }
            catch (Exception e) { UnityEngine.Debug.LogError("HighlandSongJa: " + e); }
        }

        internal static void Load(string path)
        {
            Prefix.Clear();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length >= 2 && p[0].Length > 0 && p[1].Length > 0) Prefix.Add(new KeyValuePair<string, string>(p[0], p[1]));
            }
        }

        internal static void LoadJa(string path)
        {
            JaOf.Clear();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length >= 2 && p[0].Trim().Length > 0 && p[1].Length > 0) JaOf[p[0].Trim()] = p[1].Replace("\\n", "\n");
            }
        }

        /// <summary>表示する文の音声の名前に、音声ごとの訳があればその訳（audio に音声の名前）、無ければ null</summary>
        internal static string JaFor(string shown, out string audio)
        {
            audio = null;
            if (JaOf.Count == 0 || shown == null) return null;
            if (!AudioOf.TryGetValue(Plugin.Loose(shown), out audio)) return null;
            string ja;
            // audioFilename は台本の # の印そのもの（LegacyInstruction.TryParse: tags.Random()。work/decomp/LegacyInstruction.cs 101 行）
            return JaOf.TryGetValue(audio.Trim(), out ja) ? ja : null;
        }

        /// <summary>表示する文の音声の名前が表に当たれば話者名、当たらなければ null</summary>
        internal static string SpeakerFor(string shown)
        {
            if (Prefix.Count == 0) return null;
            string a;
            if (!AudioOf.TryGetValue(Plugin.Loose(shown), out a)) return null;
            // 2026-12-24 夢の声（VOICES_VO）は音声の名前ごとに 男性の声／女性の声 の行がある: 名前が同じ行を先に使い、無ければ頭の一致（冒頭の語り）
            string at = a.Trim();
            foreach (var kv in Prefix) if (string.Equals(at, kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            foreach (var kv in Prefix) if (a.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return null;
        }
    }
}
