// 訳の表をハッシュに。範囲は HighlandUI.txt の E〜M: 配る版では E〜M の普通の行を HighlandUI.txt から外し、
//   英文のハッシュを鍵にした ui_hash.tsv（tools/hash_tables.py が作る）に入れる。XUnity が訳を引く TextTranslationCache.TryGetTranslation の
//   前に、このハッシュの表を引く（見つかれば XUnity の表は引かない）。
//   前に引く理由: XUnity は普通の行 → 正規表現の行 の順に引く（TextTranslationCache.cs 1035〜1425 行）。後から引くと、今まで普通の行で
//   訳していた文が先に正規表現の行に当たりうる。引く形も XUnity と同じ順（字の並べ直し前 → 前後の空白を除いた形 → 中の空白をそろえた形 → 両方）
//   ui_hash.tsv が無い（手元の開発用の形）ときは何もしない（Harmony も当てない）
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace HighlandSongJa
{
    static class XuHash
    {
        static readonly Dictionary<string, string> Table = new Dictionary<string, string>();
        static bool _patched;
        static PropertyInfo _t, _tExt, _tInt, _tFull, _lead, _trail, _isTemplated;
        static MethodInfo _untemplate;

        internal static int Count => Table.Count;

        internal static void Load(string path)
        {
            Table.Clear();
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length == 0 || lines[0].Trim() != Plugin.HashHeader) { Plugin.I.Info("ui_hash.tsv の 1 行目が違うので読まない"); return; }
            foreach (var line in lines)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0 || tab == line.Length - 1) continue;
                Table[line.Substring(0, tab)] = Unescape(line.Substring(tab + 1));
            }
            Plugin.I.Info($"画面の文字の訳（ハッシュの表 ui_hash.tsv）: {Table.Count} 件");
        }

        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char d = s[++i];
                    sb.Append(d == 'n' ? '\n' : d == 'r' ? '\r' : d == 't' ? '\t' : d);
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        internal static void Patch(Harmony h)
        {
            if (_patched || Table.Count == 0) return;
            var asm = typeof(XUnity.AutoTranslator.Plugin.Core.AutoTranslator).Assembly;
            var cache = asm.GetType("XUnity.AutoTranslator.Plugin.Core.TextTranslationCache");
            var ut = asm.GetType("XUnity.AutoTranslator.Plugin.Core.UntranslatedText");
            if (cache == null || ut == null) { Plugin.I.Info("XUnity の訳の表の型が見つからない。ハッシュの表は使えない"); return; }
            var m = AccessTools.Method(cache, "TryGetTranslation", new[] { ut, typeof(bool), typeof(bool), typeof(int), typeof(string).MakeByRefType() });
            if (m == null) { Plugin.I.Info("XUnity の TryGetTranslation が見つからない。ハッシュの表は使えない"); return; }
            _t = AccessTools.Property(ut, "TemplatedOriginal_Text");
            _tExt = AccessTools.Property(ut, "TemplatedOriginal_Text_ExternallyTrimmed");
            _tInt = AccessTools.Property(ut, "TemplatedOriginal_Text_InternallyTrimmed");
            _tFull = AccessTools.Property(ut, "TemplatedOriginal_Text_FullyTrimmed");
            _lead = AccessTools.Property(ut, "LeadingWhitespace");
            _trail = AccessTools.Property(ut, "TrailingWhitespace");
            _isTemplated = AccessTools.Property(ut, "IsTemplated");
            _untemplate = AccessTools.Method(ut, "Untemplate", new[] { typeof(string) });
            h.Patch(m, prefix: new HarmonyMethod(typeof(XuHash), nameof(Prefix)));
            _patched = true;
            Plugin.I.Info("XUnity の訳の表の前にハッシュの表を引くようにした");
        }

        static string S(PropertyInfo p, object o) { return p == null ? null : p.GetValue(o, null) as string; }

        static bool Find(string s, out string ja)
        {
            ja = null;
            return !string.IsNullOrEmpty(s) && Table.TryGetValue(Plugin.Hash(s), out ja);
        }

        // 見つかれば XUnity の元の処理を飛ばす（false を返す）
        static bool Prefix(object key, ref string value, ref bool __result)
        {
            try
            {
                if (key == null || Table.Count == 0) return true;
                string t = S(_t, key), ext = S(_tExt, key), inn = S(_tInt, key), full = S(_tFull, key);
                string lead = S(_lead, key) ?? "", trail = S(_trail, key) ?? "";
                bool templated = _isTemplated != null && (bool)_isTemplated.GetValue(key, null);
                string ja;
                for (int pass = templated ? 0 : 1; pass < 2; pass++)
                {
                    Func<string, string> u = x => pass == 0 && x != null ? _untemplate.Invoke(key, new object[] { x }) as string : x;
                    if (Find(u(t), out ja)) { value = ja; __result = true; return false; }
                    if (!ReferenceEquals(ext, t) && Find(u(ext), out ja)) { value = lead + ja + trail; __result = true; return false; }
                    if (!ReferenceEquals(inn, t) && Find(u(inn), out ja)) { value = ja; __result = true; return false; }
                    if (!ReferenceEquals(full, inn) && Find(u(full), out ja)) { value = lead + ja + trail; __result = true; return false; }
                }
            }
            catch (Exception e) { Plugin.I.Info("ハッシュの表を引けない: " + e.Message); Table.Clear(); }
            return true;
        }
    }
}
