// 画面に出た英文を、部品の場所と一緒に全部記録する（seen_texts.tsv）。
//   review_tool の「画面の英文」のタブが読み、今の訳と出どころを並べて直せるようにする。
//   記録するのは XUnity が訳しに来た字・このプラグインの字幕（AnimatedTextView.Setup）・選択肢（ChoicesWidgetChoice.Setup）。
//   同じ（部品の場所の形, 英文）は 1 回だけ書く（前の回の記録も読み込んで重ねない）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using UnityEngine;

namespace HighlandSongJa
{
    static class SeenTexts
    {
        internal static ConfigEntry<bool> Enabled;
        static string _path;
        static readonly HashSet<string> Done = new HashSet<string>();
        static bool _failed;
        // 部品の場所のうち、文や番号で変わる所をまとめる（同じ部品を 1 つにする）
        static readonly Regex Varying = new Regex(@"\(Clone\)|(?<=Dialogue Bubble View)[^/]*|(?<=Prop Choices Widget UI)[^/]*");

        internal static void Init(ConfigFile cfg, string dir)
        {
            // 配る版では既定でオフ（インストーラーの ✓ でオンにできる）
            Enabled = cfg.Bind("Review", "RecordSeenTexts", false, "画面に出た英文を部品の場所と一緒に seen_texts.tsv に記録する（訳の見直しの道具 review_tool が読む。送ってもらえると訳を足せる）");
            _path = Path.Combine(dir, "seen_texts.tsv");
            try
            {
                if (File.Exists(_path))
                    foreach (var l in File.ReadAllLines(_path, Encoding.UTF8))
                    {
                        var p = l.Split('\t');
                        if (p.Length >= 3 && !l.StartsWith("#")) Done.Add(p[1] + "\t" + p[2]);
                    }
                else File.WriteAllText(_path, "# 部品の場所（そのまま）\t部品の場所（まとめた形）\t英文（改行は \\n）\t初めて見た日時\n", new UTF8Encoding(false));
            }
            catch (Exception e) { _failed = true; Plugin.I.Info("seen_texts.tsv を用意できない: " + e.Message); }
        }

        internal static void Record(Component c, string text)
        {
            if (_failed || Enabled == null || !Enabled.Value || c == null || string.IsNullOrEmpty(text)) return;
            using var _prof = Prof.S("SeenTexts.Record");
            try
            {
                bool latin = false;
                foreach (char ch in text) if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) { latin = true; break; }
                if (!latin) return;
                string raw = ElementFonts.PathOf(c.transform);
                string norm = Varying.Replace(raw, "");
                string t = text.Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ");
                if (!Done.Add(norm + "\t" + t)) return;
                File.AppendAllText(_path, raw.Replace("\t", " ") + "\t" + norm + "\t" + t + "\t" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n", new UTF8Encoding(false));
            }
            catch (Exception e) { _failed = true; Plugin.I.Info("seen_texts.tsv に書けない: " + e.Message); }
        }
    }
}
