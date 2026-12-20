// 日記の 発見・山々・持ち物・地図 の全種類を書き出す（font_tryout の「一覧」の場面で、原文と訳のフォントを比べるため）
//   ゲームの日記と同じ作り方で文を作る（Narrative.ProduceDescriptions / ProducePeakKnowledge_Internal / MapDescriptionForJournal と同じ関数）。
//   ただし、今持っているものだけでなく ink の LIST の定義の全項目について作る:
//     発見 … LIST DiscoveredFacts の全項目 → 関数 DiscoveryDescription。アイコンは日記と同じく discoveriesSprites を順に使う
//     持ち物 … LIST Inventory の全項目 → 関数 a。アイコンは Resources.Load<Sprite>(項目の名前)、無ければ fallbackInventoryIcon
//     山々 … LIST Peaks の全項目 → 関数 getPeakName（英語 true / ゲール語 false）。アイコンは peakIconDatabase
//     地図 … Map.all の全部 → 関数 TEXT_MapJournalBlurb。画像は map.sprite
//   訳は XUnity の訳（ゲームで出るのと同じ TryTranslate）。文が空の項目は日記にも出ないので書かない
//   出力: shots\一覧\一覧.tsv（種類 / ink名 / 原文 / 訳 / 原文2 / 訳2 / アイコン）と アイコンの png
//   注意（推測）: 文が今のセーブの進み具合で変わる項目がありうる。関数を呼ぶだけでセーブはしない
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using Ink.Runtime;
using UnityEngine;
using Path = System.IO.Path;

namespace HighlandSongJa
{
    static class Catalog
    {
        static string Tr(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                var t = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                string r;
                if (t != null && t.TryTranslate(s, out r)) return r;
            }
            catch { }
            return "";
        }

        static string Cell(string s) { return (s ?? "").Replace("\r", "").Replace("\n", "\\n").Replace("\t", " "); }

        // アイコンの書き出しを置き換え。
        //   以前は図集（atlas）から四角で切り取っていたが、持ち物のアイコンが別の物や一部分になった
        //   （向きの取り違えと、形に沿って詰めた図集で隣の絵が入ること＝推測）。
        //   今は図集を丸ごと png に書き（テクスチャごとに 1 枚）、絵ごとの形（頂点・uv・三角形）を 絵.tsv に書く。
        //   アイコンの png は font_tryout が形のとおりに作る
        static readonly Dictionary<Texture, string> AtlasFile = new Dictionary<Texture, string>();
        static StringBuilder _spriteSb;

        static Texture2D Readable(Texture tex)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var o = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            o.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0); o.Apply();
            RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
            return o;
        }

        static string SaveTexture(Texture tex, string dir, string prefix)
        {
            string f;
            if (AtlasFile.TryGetValue(tex, out f)) return f;
            var o = Readable(tex);
            f = prefix + AtlasFile.Count.ToString("000") + "_" + Safe(tex.name) + ".png";
            File.WriteAllBytes(Path.Combine(dir, f), o.EncodeToPNG());
            UnityEngine.Object.Destroy(o);
            AtlasFile[tex] = f;
            return f;
        }

        // ファイル名に使えない字を _ にする（持ち物の図集の名前で書けないものがあった）
        static string Safe(string n)
        {
            var sb = new StringBuilder();
            foreach (char ch in n) sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch == ' ' ? '_' : ch);
            return sb.Length > 60 ? sb.ToString(0, 60) : sb.ToString();
        }

        static string F(float v) { return v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture); }

        static string SavePng(Sprite s, string dir, string name)
        {
            if (s == null) return "";
            try
            {
                string atlas = SaveTexture(s.texture, dir, "図集_");
                var sb = new StringBuilder();
                sb.Append(name).Append(".png\t").Append(s.name).Append('\t').Append(atlas).Append('\t')
                  .Append(s.texture.width).Append(' ').Append(s.texture.height).Append('\t')
                  .Append(F(s.rect.width)).Append(' ').Append(F(s.rect.height)).Append('\t')
                  .Append(F(s.pivot.x)).Append(' ').Append(F(s.pivot.y)).Append('\t').Append(F(s.pixelsPerUnit)).Append('\t');
                var v = s.vertices; var uv = s.uv; var tr = s.triangles;
                for (int i = 0; i < v.Length; i++) sb.Append(i > 0 ? ";" : "").Append(F(v[i].x)).Append(',').Append(F(v[i].y));
                sb.Append('\t');
                for (int i = 0; i < uv.Length; i++) sb.Append(i > 0 ? ";" : "").Append(F(uv[i].x)).Append(',').Append(F(uv[i].y));
                sb.Append('\t');
                for (int i = 0; i < tr.Length; i++) sb.Append(i > 0 ? " " : "").Append(tr[i]);
                _spriteSb.Append(sb).Append('\n');
                return name + ".png";
            }
            catch (Exception e) { Debug.LogWarning("HighlandSongJa 一覧: 絵を書けない " + name + " " + e.Message); return ""; }
        }

        // ゲームのフォント（TextMeshPro の SDF の図集と字の表）を書き出す。font_tryout が一覧の原文をゲームと同じ字の形で描く
        //   フォント.tsv: 名前 / 図集の png（atlasIndex 順に ; 区切り）/ pointSize scale lineHeight ascentLine descentLine baseline / padding / 図集の幅 高さ
        //   字_<名前>.tsv: unicode / atlasIndex / glyphRect x y w h（図集の左下が原点）/ 幅 高さ bearingX bearingY advance
        internal static void ExportFonts(string dir)
        {
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder("名前\t図集\t面\tpadding\t図集の大きさ\n");
            int n = 0;
            foreach (var fa in Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>())
            {
                if (fa == null || fa.name.StartsWith("HSJ") || fa.characterTable == null || fa.characterTable.Count == 0) continue;
                try
                {
                    var files = new List<string>();
                    if (fa.atlasTextures != null) foreach (var t in fa.atlasTextures) if (t != null) files.Add(SaveTexture(t, dir, "字の図集_"));
                    var fi = fa.faceInfo;
                    string safe = fa.name.Replace("/", "_").Replace(" ", "_");
                    sb.Append(fa.name).Append('\t').Append(string.Join(";", files.ToArray())).Append('\t')
                      .Append($"{F(fi.pointSize)} {F(fi.scale)} {F(fi.lineHeight)} {F(fi.ascentLine)} {F(fi.descentLine)} {F(fi.baseline)}").Append('\t')
                      .Append(fa.atlasPadding).Append('\t').Append(fa.atlasWidth).Append(' ').Append(fa.atlasHeight).Append('\n');
                    var g = new StringBuilder("unicode\tatlas\trect\tmetrics\n");
                    foreach (var ch in fa.characterTable)
                    {
                        var gl = ch.glyph; if (gl == null) continue;
                        var r = gl.glyphRect; var m = gl.metrics;
                        g.Append(ch.unicode).Append('\t').Append(gl.atlasIndex).Append('\t')
                         .Append($"{r.x} {r.y} {r.width} {r.height}").Append('\t')
                         .Append($"{F(m.width)} {F(m.height)} {F(m.horizontalBearingX)} {F(m.horizontalBearingY)} {F(m.horizontalAdvance)}").Append('\n');
                    }
                    File.WriteAllText(Path.Combine(dir, "字_" + safe + ".tsv"), g.ToString(), new UTF8Encoding(true));
                    n++;
                }
                catch (Exception e) { Debug.LogWarning("HighlandSongJa 一覧: フォントを書けない " + fa.name + " " + e.Message); }
            }
            File.WriteAllText(Path.Combine(dir, "フォント.tsv"), sb.ToString(), new UTF8Encoding(true));
            Debug.Log($"HighlandSongJa 一覧: ゲームのフォント {n} 個 → {dir}");
        }

        static string Eval(Story st, string fn, params object[] args)
        {
            if (!st.asyncContinueComplete) st.Continue();
            string o;
            st.EvaluateFunction(fn, out o, args);
            return o;
        }

        internal static void Export(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) File.Delete(old);   // 前の書き出し（以前の四角で切った絵など）を消す。このフォルダはこの処理だけが書く
            AtlasFile.Clear();
            _spriteSb = new StringBuilder("png\t絵の名前\t図集\t図集の大きさ\t絵の大きさ\tpivot\tppu\t頂点\tuv\t三角形\n");
            ExportFonts(dir);
            var narr = Narrative.instance;
            var st = narr == null ? null : narr.inkStory;
            if (st == null) { Debug.LogError("HighlandSongJa 一覧: ink の物語が無い"); return; }
            var jc = MonoSingleton<JournalController>.instance;
            var set = jc == null ? null : AccessTools.Field(typeof(JournalController), "_settings").GetValue(jc) as JournalSettings;
            var sb = new StringBuilder("種類\tink名\t原文\t訳\t原文2\t訳2\tアイコン\n");
            int nD = 0, nI = 0, nP = 0, nM = 0;

            // 発見・持ち物（Narrative.ProduceDescriptions と同じ）
            foreach (var kind in new[] { "発見", "持ち物" })
            {
                string list = kind == "発見" ? "DiscoveredFacts" : "Inventory", fn = kind == "発見" ? "DiscoveryDescription" : "a";
                ListDefinition def;
                if (!st.listDefinitions.TryListGetDefinition(list, out def)) { Debug.LogError("HighlandSongJa 一覧: LIST が無い " + list); continue; }
                int k = 0;
                foreach (var kv in def.items)
                {
                    string name = kv.Key.itemName, txt;
                    try
                    {
                        var one = new InkList(list, st); one.Add(kv.Key, kv.Value);
                        txt = Eval(st, fn, one);
                    }
                    catch (Exception e) { Debug.LogWarning($"HighlandSongJa 一覧: {kind} {name} の文を作れない {e.Message}"); continue; }
                    if (string.IsNullOrWhiteSpace(txt)) continue;
                    txt = InkStylingUtility.ParseStyling(InkStylingUtility.ProcessText(txt));
                    string icon;
                    if (kind == "発見")
                    {
                        var sp = set != null && set.discoveriesSprites != null && set.discoveriesSprites.Length > 0 ? set.discoveriesSprites[k % set.discoveriesSprites.Length] : null;
                        icon = SavePng(sp, dir, "発見の絵_" + (sp != null ? sp.name : "無し"));
                        nD++;
                    }
                    else
                    {
                        var sp = Resources.Load<Sprite>(name);
                        if (sp == null && set != null) sp = set.fallbackInventoryIcon;
                        icon = SavePng(sp, dir, "持ち物_" + name);
                        nI++;
                    }
                    // 日記の発見は頭に <line-indent=80> を付けて訳させる（JournalController.CalculateLayout_Discoveries）。訳はどちらの形でも探す
                    string ja = Tr(txt);
                    if (ja == "" && kind == "発見") ja = Tr("<line-indent=80>" + txt);
                    sb.Append(kind).Append('\t').Append(name).Append('\t').Append(Cell(txt)).Append('\t').Append(Cell(ja)).Append("\t\t\t").Append(icon).Append('\n');
                    k++;
                }
            }

            // 山々（Narrative.ProducePeakKnowledge_Internal と同じ。PeaksNotToJournal は日記に出ないので外す）
            {
                ListDefinition def;
                if (st.listDefinitions.TryListGetDefinition("Peaks", out def))
                {
                    var notJ = st.variablesState["PeaksNotToJournal"] as InkList;
                    foreach (var kv in def.items)
                    {
                        if (notJ != null && notJ.ContainsKey(kv.Key)) continue;
                        string name = kv.Key.itemName, en, ga;
                        try
                        {
                            var one = new InkList("Peaks", st); one.Add(kv.Key, kv.Value);
                            en = InkStylingUtility.ProcessText(Eval(st, "getPeakName", one, true)).Trim();
                            ga = InkStylingUtility.ProcessText(Eval(st, "getPeakName", one, false)).Trim();
                        }
                        catch (Exception e) { Debug.LogWarning($"HighlandSongJa 一覧: 山 {name} の名前を作れない {e.Message}"); continue; }
                        var sp = set != null && set.peakIconDatabase != null ? set.peakIconDatabase.SpriteWithName(name) : null;
                        string icon = SavePng(sp, dir, "山々_" + name);
                        sb.Append("山々\t").Append(name).Append('\t').Append(Cell(en)).Append('\t').Append(Cell(Tr(en))).Append('\t')
                          .Append(Cell(ga)).Append('\t').Append(Cell(Tr(ga))).Append('\t').Append(icon).Append('\n');
                        nP++;
                    }
                }
                else Debug.LogError("HighlandSongJa 一覧: LIST Peaks が無い");
            }

            // 地図（Narrative.MapDescriptionForJournal と同じ）
            if (Map.all != null)
            {
                foreach (var m in Map.all)
                {
                    if (m == null || string.IsNullOrEmpty(m.targetInkPropName)) continue;
                    string txt;
                    try
                    {
                        var lv = st.listDefinitions.FindSingleItemListWithName(m.targetInkPropName);
                        if (lv == null) continue;
                        txt = InkStylingUtility.ParseStyling(InkStylingUtility.ProcessText(Eval(st, "TEXT_MapJournalBlurb", lv.value, true)));
                    }
                    catch (Exception e) { Debug.LogWarning($"HighlandSongJa 一覧: 地図 {m.name} の文を作れない {e.Message}"); continue; }
                    string icon = SavePng(m.sprite, dir, "地図_" + m.name);
                    sb.Append("地図\t").Append(m.targetInkPropName).Append('\t').Append(Cell(txt)).Append('\t').Append(Cell(Tr(txt))).Append("\t\t\t").Append(icon).Append('\n');
                    nM++;
                }
            }
            else Debug.LogError("HighlandSongJa 一覧: Map.all が無い");

            File.WriteAllText(Path.Combine(dir, "一覧.tsv"), sb.ToString(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, "絵.tsv"), _spriteSb.ToString(), new UTF8Encoding(true));
            Debug.Log($"HighlandSongJa 一覧: 発見 {nD} / 持ち物 {nI} / 山々 {nP} / 地図 {nM} → {dir}");
        }
    }
}
