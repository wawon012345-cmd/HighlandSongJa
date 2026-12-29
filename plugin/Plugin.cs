// A Highland Song 日本語表示プラグイン
// 入口: AnimatedTextView.Setup(text, ...) … モノローグ・吹き出し・字幕・通知・冒頭の詩が通る
//   Subtitle … 英語はそのまま、辞書の日本語を英語の文の隣（吹き出しは引き出し線の反対側）に出す
//   Replace  … 英語を日本語に置き換え、日本語を短い部品に分けて空白幅 0 で並べる
//   Off      … 何もしない（辞書に無い文の記録だけ行う）
// 辞書: BepInEx\plugins\HighlandSongJa\ja.tsv（英文<TAB>日本語、改行は \n と書く）
// 辞書に無い文: BepInEx\plugins\HighlandSongJa\untranslated.tsv に 1 回ずつ記録
// F9: 辞書の読み直し / Ctrl+F10: 方式の切り替え（Auto→Subtitle→Replace→Off。その回だけ、設定ファイルには書かない。）
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HighlandSongJa
{
    [BepInPlugin("local.highlandsongja", "HighlandSongJa", "0.4.103")]
    // 言語の MOD（a.highlandsong.language）があれば、その後に読み、言語が ja のときだけ動く
    [BepInDependency("a.highlandsong.language", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ConfigEntry<string> Mode;
        // 以前は F10 だけで切り替えていたが、F11 の隣の F10 が 2 回押され、方式が Replace→Off になり、設定ファイルにも書かれていた。
        //   切り替えは Ctrl＋F10 にし、その回だけ（設定ファイルには書かない）にする。方式を読むところは全部 ModeNow を使う
        static string _modeOverride;
        internal static string ModeNow { get => _modeOverride ?? Mode.Value; set => _modeOverride = value; }
        static ConfigEntry<int> FontSize;
        static ConfigEntry<int> MaxLines;
        internal static ConfigEntry<float> MaxWidth;   // 字幕の枠の幅の上限（画面の幅に対する割合）
        static ConfigEntry<string> Reveal;             // 訳の出し方（Sync / After / Instant）
        static ConfigEntry<float> Gap;                 // 英語の字と訳の枠の間
        static ConfigEntry<int> ChunkChars;
        // 冒頭の詩の縦書きの調整（ユーザーが気づいたら直せるように。F9 で読み直し）
        static ConfigEntry<int> PoemFontSize;
        static ConfigEntry<float> PoemCharStep, PoemColumnStep, PoemStanzaGap, PoemTopOffset, PoemRightMargin;
        static ConfigEntry<bool> F11Shots;

        internal static readonly Dictionary<string, string> Dict = new Dictionary<string, string>();
        // 表示の直前の文は斜体などの印（<i>…</i><space=…>）が 1 語ずつ入っていて辞書の英文と合わない。
        //   印を除いた形（Loose）と、字と数字だけの形（Sig）でも引けるようにする（Lookup。表示の直前で文をそのまま引く処理を置き換え）
        static readonly Dictionary<string, string> LooseKey = new Dictionary<string, string>();   // Loose → 辞書の英文（訳が食い違えば null）
        static readonly Dictionary<string, string> SigKey = new Dictionary<string, string>();     // Sig → 辞書の英文（訳が食い違えば null）
        // 大文字・小文字の違いだけで引けない文があるので: Loose を小文字にした索引
        static readonly Dictionary<string, string> LooseLowerKey = new Dictionary<string, string>();
        // 話者名（speakers.tsv。話し手が台本で 1 人に決まる文だけ。tools/make_ja_tsv.py が作る）
        internal static readonly Dictionary<string, string> Speakers = new Dictionary<string, string>();
        static System.Reflection.PropertyInfo _showSpeakerProp; static bool _showSpeakerLooked;
        /// <summary>言語の MOD の「話者名を表示する」（無ければ false）</summary>
        internal static bool ShowSpeakerNames()
        {
            if (!_showSpeakerLooked)
            {
                _showSpeakerLooked = true;
                BepInEx.PluginInfo li;
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("a.highlandsong.language", out li) && !ReferenceEquals(li.Instance, null))   // 消された部品も「ある」と見る
                    _showSpeakerProp = li.Instance.GetType().GetProperty("ShowSpeakerNames");
            }
            try { return _showSpeakerProp != null && (bool)_showSpeakerProp.GetValue(null, null); } catch { return false; }
        }
        /// <summary>話者名を付けた訳（付けないときは ja のまま）</summary>
        internal static string WithSpeaker(string normText, string ja, string shown = null, Component view = null)
        {
            string who;
            if (!ShowSpeakerNames()) return ja;
            // 2026-12-26 話者名の不具合 2: 右上の通知の本文（A carved toy wolf. など台本ではモイラの台詞）や冒頭の詩にも付いていた。
            //   話者名は吹き出しと字幕だけに付ける（通知・詩も AnimatedTextView なので、ここで外す。work/decomp/Notification.cs 35・38 行、OpeningQuote.cs 15・18 行）
            if (view != null && (view.GetComponentInParent<Notification>() != null || view.GetComponentInParent<OpeningQuote>() != null)) return ja;
            // 音声の名前で話し手が決まる行（冒頭の語り・夢の声）は、それを先に使う（Voices.cs）
            who = shown != null ? Voices.SpeakerFor(shown) : null;
            // 2026-12-24 ユーザー指示「すべての対話に話者を」: 吹き出しは部品の名前に話し手の記号がある（WOODSMAN: … など）。
            //   speakers.tsv の「@記号<TAB>表示名」で引く。同じ英文を何人もが言う行（Aye. など）も話し手が決まる
            if (who == null)
            {
                string code = BubbleSpeaker(view);
                if (code != null) Speakers.TryGetValue(K(Norm("@" + code)), out who);
            }
            if (who == null && !Speakers.TryGetValue(normText, out who)) return ja;
            return "（" + who + "）" + ja;
        }
        internal static readonly HashSet<string> Logged = new HashSet<string>();
        // 表示中の文（AnimatedTextView ごと）。挿入順を保つ
        internal static readonly List<KeyValuePair<AnimatedTextView, string>> Active = new List<KeyValuePair<AnimatedTextView, string>>();
        internal static readonly HashSet<AnimatedTextView> ShoutViews = new HashSet<AnimatedTextView>();   // 英語が大文字だけの文（叫び）
        internal static readonly HashSet<AnimatedTextView> ReplacedViews = new HashSet<AnimatedTextView>();   // 日本語に置き換えて出している文
        // 冒頭の詩（OpeningQuote の本文）: 画面右に縦書き、英語の連が出始めたらその連の訳を出す
        internal class Poem { public AnimatedTextView View; public int[] StanzaFirstWord; public string[][] JaStanzas; public bool[] Logged; public float T0; }
        internal static readonly List<Poem> Poems = new List<Poem>();

        string _dir, _dictPath, _missPath;

        void Awake()
        {
            // 言語の MOD が ja 以外を選んでいたら何もしない（Update なども止める）
            BepInEx.PluginInfo li;
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("a.highlandsong.language", out li) && !ReferenceEquals(li.Instance, null))   // 消された部品も「ある」と見る
            {
                var cur = li.Instance.GetType().GetField("Current")?.GetValue(null) as string;
                if (cur != "ja")
                {
                    Logger.LogInfo("言語が " + cur + " なので日本語化は動かない");
                    // 確認用の自動操作が入のときだけ、調整画面を飛ばしてタイトルと設定画面を撮る（ふだんは何もしない）
                    Calibration.Bind(Config);
                    if (Calibration.AutoCheck.Value)
                    {
                        new Harmony("local.highlandsongja").PatchAll(typeof(Calibration));
                        Runner.Co(Calibration.LanguageOffCheck(Path.Combine(Path.Combine(Paths.PluginPath, "HighlandSongJa"), "shots")));
                    }
                    enabled = false;
                    return;
                }
            }
            I = this;
            Mode = Config.Bind("General", "TextMode", "Auto", "Auto（通知・設定の説明は置き換え、詩・ムービー字幕・モノローグは字幕）/ Subtitle / Replace / Off");
            FontSize = Config.Bind("Subtitle", "FontSize", 30, "1080p での文字の大きさ");
            // 字幕・詩のフォントは fonts\フォント.json の要素「字幕（日本語）」「詩の縦書き（日本語）」で決める（[Subtitle] OsFont は使わない）
            MaxLines = Config.Bind("Subtitle", "MaxLines", 3, "同時に出す字幕の最大数");
            MaxWidth = Config.Bind("Subtitle", "MaxWidth", 0.6f, "字幕の枠の幅の上限（画面の幅に対する割合）。枠の幅は日本語の訳に要る幅で決め、これを越えると折り返す");
            // 原文が 1 語ずつ浮かび上がるのに合わせて訳を出す
            Reveal = Config.Bind("Subtitle", "Reveal", "Sync", "訳の出し方。Sync（原文が出た割合に合わせて訳の字を先頭から出す）/ After（原文が出きってから全文）/ Instant（すぐ全文）");
            Gap = Config.Bind("Subtitle", "Gap", 6f, "英語の字と訳の枠の間（1080p の px）");
            ChunkChars = Config.Bind("Replace", "ChunkChars", 3, "置き換え方式で日本語を何文字ずつの部品にするか（訳文に空白があれば空白を優先）");
            PoemFontSize = Config.Bind("Poem", "FontSize", 30, "冒頭の詩（縦書き）の文字の大きさ（1080p）");
            PoemCharStep = Config.Bind("Poem", "CharStep", 1.12f, "上下の字の送り（文字の大きさの何倍）。大きいほど列が長くなる");
            PoemColumnStep = Config.Bind("Poem", "ColumnStep", 1.6f, "列と列の間（文字の大きさの何倍）");
            PoemStanzaGap = Config.Bind("Poem", "StanzaGap", 1.0f, "連と連の間に足す空き（文字の大きさの何倍）");
            PoemTopOffset = Config.Bind("Poem", "TopOffset", -140f, "列の始まりの上下のずらし（1080p の px、正で下へ）。0 は英語の詩の 1 行目の高さ。");
            PoemRightMargin = Config.Bind("Poem", "RightMargin", 82f, "画面の右端から空ける幅（1080p の px）。右下の ↵ の印に掛からないように。");
            // 2026-12-22 夜 ユーザー了承: 配る版では F11 の撮影を最初は切る（押すと約 1.3 秒英語に切り替わり、その間に日記の並びが計算されると字が重なるため）。
            //   開発版は今まで通り入。設定ファイルで true にすれば配る版でも撮れる
#if HSJ_PROF
            const bool f11Default = true;
#else
            const bool f11Default = false;
#endif
            F11Shots = Config.Bind("Debug", "F11Shots", f11Default,
                "true で F11 を押すと画面の写真と部品の表を shots\\場面\\ に保存する（訳の確認用）。撮る間の約 1.3 秒、画面が英語に切り替わる / Press F11 to save a screenshot and a table of UI parts (for checking translations). The screen switches to English for about 1.3 s while shooting.");

            _dir = Path.Combine(Paths.PluginPath, "HighlandSongJa");
            Directory.CreateDirectory(_dir);
            _dictPath = Path.Combine(_dir, "ja.tsv");
            _missPath = Path.Combine(_dir, "untranslated.tsv");
            if (File.Exists(_missPath))
                foreach (var l in File.ReadAllLines(_missPath, Encoding.UTF8)) Logged.Add(l.Split('\t')[0]);
            LoadDict();
#if HSJ_PROF
            Perf.Bind(Config, _dir);    // 重さの切り分け用の記録（開発版だけ。処理ごとの時間）
#endif
            Calibration.Bind(Config);   // 調整画面を最初の起動だけに・確認用の自動操作
            MapTextures.Bind(_dir);     // 地図の画像を DXT5 で自前で差し替える（XUnity の画像の差し替えと TexKeys の置き換え）
            var harmony = new Harmony("local.highlandsongja");
            harmony.PatchAll(typeof(Patches));
            harmony.PatchAll(typeof(MapTextures));
            harmony.PatchAll(typeof(Calibration));
            harmony.PatchAll(typeof(PrototypeOriginal));   // 元の型（Prototype）の字を英文に戻す
            try { XuHash.Patch(harmony); } catch (Exception e) { Logger.LogError("ハッシュの表（ui_hash.tsv）を XUnity につなげない: " + e); }   // 配る版だけ
#if HSJ_PROF
            if (Perf.Enabled.Value) ProfHooks.Install(harmony);   // 開発版だけ: TextMeshPro の字の描き足しなどの時間も数える
            if (Perf.Enabled.Value)
            {
                try { PageTurns.Install(harmony, Perf.FilePath); Runner.Co(PageTurns.MarkEnd()); }   // 開発版だけ: 日記のページめくりの記録
                catch (Exception e) { Logger.LogError("ページめくりの記録を入れられない: " + e); }
            }
#endif
            if (Calibration.AutoCheck.Value)
                Runner.Co(Calibration.AutoCheckRoutine(Path.Combine(_dir, "shots")));
            ElementFonts.Bind(Config, _dir);  // 要素ごとのフォント（fonts\フォント.json）
            try { ElementFonts.Patch(harmony); ElementFonts.Load(); Runner.Co(ElementFonts.Watch()); }
            catch (Exception e) { Logger.LogError("要素のフォントを入れられない: " + e); }
            try { Voices.Patch(harmony); }   // 音声の名前で話し手を決める（冒頭の語り）
            catch (Exception e) { Logger.LogError("音声の話者の処理を入れられない: " + e); }
            try { TutorialFit.Patch(harmony); } catch (Exception e) { Logger.LogError("チュートリアルの吹き出しの測り直しを入れられない: " + e); }
            try { RestFit.Patch(harmony); } catch (Exception e) { Logger.LogError("休む画面の本文の折り返しの直しを入れられない: " + e); }
            try { Choices.Patch(harmony); }   // 選択肢の訳
            catch (Exception e) { Logger.LogError("選択肢の処理を入れられない: " + e); }
            try { NewGamePlus.Patch(harmony); } catch (Exception e) { Logger.LogError("旅の終わりの文の処理を入れられない: " + e); }   // クリア時のダイアログ
            try { Exhaust.Patch(harmony); }   // 疲れ・寒さの崩し
            catch (Exception e) { Logger.LogError("崩しの処理を入れられない: " + e); }
            // 「…それとも立ち去る。」のボタンの絵は別の MOD（mod_runoffkeys/HighlandSongRunOffKeys）にした
            try { PromptFit.Patch(harmony); }   // ボタン操作の説明の並べ直しを軽く（出た部品を覚える）
            catch (Exception e) { Logger.LogError("ボタン操作の説明の並べ直しを入れられない: " + e); }
            try { GaelicName.Patch(harmony); }   // 空の字が入ったゲール語名の覚えを消す
            catch (Exception e) { Logger.LogError("ゲール語名の空の字の処理を入れられない: " + e); }
            try { SunClockFix.Patch(harmony); }  // 時間帯表示の比較ずれ（消える・毎フレーム作り直し）を防ぐ
            catch (Exception e) { Logger.LogError("時間帯表示の修正を入れられない: " + e); }
            Narrow.Bind(Config);   // 訳の <link="縮"> の字を横に縮める（長体）
            try { Narrow.Patch(harmony); }
            catch (Exception e) { Logger.LogError("横に縮める処理を入れられない: " + e); }
            ElementDump.Bind(Config, _dir);   // 要素の書き出し（既定は切）
            if (ElementDump.Enabled.Value) Runner.Co(ElementDump.Run());
            FontTest.Bind(Config);      // 試し: フォントのファイルからゲームの字の日本語フォントを作れるか
            if (FontTest.Enabled.Value)
                Runner.Co(FontTest.Run(harmony, Path.Combine(_dir, "shots")));
            Runner.Ensure();   // 毎フレームの処理を消されない部品で動かす（Runner.cs）
            Logger.LogInfo($"HighlandSongJa 読み込み: 辞書 {Dict.Count} 件, 崩しの文節 {Exhaust.Count} 件, どもりの語 {Exhaust.WordCount} 語, 方式 {ModeNow}, 自動確認 {Calibration.AutoCheck.Value}, 要素の書き出し {ElementDump.Enabled.Value}");
        }

        // 訳の表をハッシュに: 配る版の ja.tsv・speakers.tsv は英文の代わりにハッシュ（FNV-1a 64 bit）を鍵にする。
        //   1 行目が「#hsj-hash 1」ならハッシュの表（tools/hash_tables.py が作る）。辞書の鍵はすべて K() を通す（英文の表なら英文のまま）
        internal const string HashHeader = "#hsj-hash 1";
        internal static bool Hashed;
        internal static string Hash(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(s ?? "")) { h ^= b; h *= 1099511628211UL; }
            return h.ToString("x16");
        }
        internal static string K(string s) => Hashed ? Hash(s) : s;

        internal static string Norm(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            bool sp = false;
            foreach (char c0 in s)
            {
                char c = c0;
                if (c == '\u2019' || c == '\u2018') c = '\'';
                else if (c == '\u201C' || c == '\u201D') c = '"';
                if (c == '\r') continue;
                if (c == ' ' || c == '\t') { sp = true; continue; }
                if (sp && sb.Length > 0 && c != '\n') sb.Append(' ');
                sp = false;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        static readonly System.Text.RegularExpressions.Regex LineLead = new System.Text.RegularExpressions.Regex(@"^((?:<br>|\s)*)(.*)$");
        static readonly System.Text.RegularExpressions.Regex BoldHead = new System.Text.RegularExpressions.Regex(@"^<b>([^<]+)</b>(.*)$");

        static bool HasLatin(string s)
        {
            foreach (char ch in s) if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) return true;
            return false;
        }

        /// <summary>複数行の文を行ごとに訳す（旅の終わりの画面）。英字のある行が 1 つでも訳せなければ null</summary>
        internal static string TranslateLines(string s, Func<string, string> tr1)
        {
            var lines = s.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string L = lines[i];
                if (!HasLatin(StripTags(L))) continue;
                string x = tr1(L);
                if (x != null) { lines[i] = x; continue; }
                var lead = LineLead.Match(L);
                string head = lead.Groups[1].Value, rest = lead.Groups[2].Value;
                var b = BoldHead.Match(rest);
                if (b.Success)
                {
                    string lab = tr1(b.Groups[1].Value);
                    string tail = b.Groups[2].Value;
                    string tailT = HasLatin(tail) ? tr1(tail) : tail;
                    if (lab == null || tailT == null) return null;
                    lines[i] = head + "<b>" + lab + "</b>" + tailT;
                    continue;
                }
                if (head.Length > 0 && (x = tr1(rest)) != null) { lines[i] = head + x; continue; }
                return null;
            }
            return string.Join("\n", lines);
        }

        /// <summary>&lt;…&gt; の印を除く</summary>
        // 話す選択肢（英語が “ ” でくくってある）の訳を「」でくくる。
        // 2026-12-23 ユーザー指摘: 前は「訳が「で始まれば付けない」だったので、「王の鼻」の方が合うかも？ には外側が付かず、
        //   じゃあ「とげの塔」かも？ には付いて、そろわなかった。訳の全体が 1 組の「」でくくってあるときだけ付けない
        internal static string QuoteWhole(string ja)
        {
            string p = StripTags(ja).Trim();
            bool whole = p.Length >= 2 && p[0] == '「' && p[p.Length - 1] == '」';
            if (whole)
            {
                int depth = 0;
                for (int i = 0; i < p.Length && whole; i++)
                {
                    if (p[i] == '「') depth++;
                    else if (p[i] == '」') { depth--; if (depth == 0 && i != p.Length - 1) whole = false; }
                }
                if (depth != 0) whole = false;
            }
            // 2026-12-23 ユーザー了承: 文全体を「」でくくるときは、中の「」を『』に（「ここは『王の鼻』？」）。
            //   すでに全体が「」なら、その内側（2 段目から）の「」を『』に。<…> の印の中は変えない
            var sb = new StringBuilder(ja.Length + 2);
            int d = whole ? 0 : 1; bool tag = false;
            foreach (char ch in ja)
            {
                if (ch == '<') tag = true;
                else if (ch == '>') tag = false;
                if (!tag && ch == '「') { d++; sb.Append(d >= 2 ? '『' : '「'); continue; }
                if (!tag && ch == '」') { sb.Append(d >= 2 ? '』' : '」'); d--; continue; }
                sb.Append(ch);
            }
            return whole ? sb.ToString() : "「" + sb.ToString() + "」";
        }

        // 2026-12-28 ユーザー指摘: 山頂の選択肢 “The Demon’s Wall”? は、引用符が名前だけに付いていて「?」は外にある
        //   （台本 peak_interactable の - "名前"?）。文全体を話す選択肢ではないので、外側の「」を足さない（「魔物の壁」？）。
        //   名前だけの引用か: 引用符で始まり、次の引用符の後ろが ? ! . , … だけのとき
        internal static bool QuotedNameOnly(string en)
        {
            string p = StripTags(en).Trim();
            if (p.Length < 4 || (p[0] != '“' && p[0] != '"')) return false;
            int k = p.IndexOfAny(new[] { '”', '"' }, 1);
            if (k < 2 || k == p.Length - 1) return false;
            for (int i = k + 1; i < p.Length; i++) if ("?!.,…".IndexOf(p[i]) < 0) return false;
            return true;
        }

        /// <summary>引用符つきの英語の訳に、英語と同じ範囲で「」を付ける（名前だけ、または文全体）</summary>
        internal static string QuoteLike(string en, string ja)
        {
            if (!QuotedNameOnly(en)) return QuoteWhole(ja);
            if (StripTags(ja).IndexOf('「') >= 0) return ja;   // 辞書の訳にもう付いている
            int e = ja.Length;
            while (e > 0 && "？！。、…?!.,".IndexOf(ja[e - 1]) >= 0) e--;
            return "「" + ja.Substring(0, e) + "」" + ja.Substring(e);
        }

        internal static string StripTags(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            bool tag = false;
            foreach (char c in s)
            {
                if (c == '<') { tag = true; continue; }
                if (tag) { if (c == '>') tag = false; continue; }
                sb.Append(c);
            }
            return sb.ToString();
        }
        /// <summary>印と、台本の斜体・色の記号（_ §）を除いて空白をそろえた形</summary>
        internal static string Loose(string s) => Norm(StripTags(s).Replace("_", "").Replace("§", ""));
        /// <summary>字と数字だけ（小文字）。句読点・大文字小文字・空白の違いを見ない</summary>
        internal static string Sig(string s)
        {
            var t = StripTags(s);
            var sb = new StringBuilder(t.Length);
            foreach (char c in t) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
        static void AddIndex(Dictionary<string, string> idx, string k, string key)
        {
            if (k.Length == 0) return;
            string old;
            if (!idx.TryGetValue(k, out old)) idx[k] = key;
            // 同じ形で訳が違う文がある → この形では引かない。
            //   斜体の印の有無だけの違い（_ことば_ と ことば）は食い違いと見ない
            else if (old != null && old != key && Dict[old].Replace("_", "") != Dict[key].Replace("_", "")) idx[k] = null;
        }
        /// <summary>訳の _ことば_ を &lt;i&gt;ことば&lt;/i&gt; にする（_ が 1 つだけなら残す）</summary>
        internal static string ItalicMarks(string ja)
        {
            int n = 0; foreach (char c in ja) if (c == '_') n++;
            if (n < 2) return ja;
            var sb = new StringBuilder(ja.Length + 8);
            bool on = false; int seen = 0;
            foreach (char c in ja)
            {
                if (c == '_' && (on || seen < n - (n % 2))) { sb.Append(on ? "</i>" : "<i>"); on = !on; seen++; continue; }
                sb.Append(c);
            }
            return sb.ToString();
        }
        // 訳の {親字|るび} を TMP の印でルビにする（るびは半分の大きさで親字の上の中央）。
        //   TMP にルビの印は無いので、親字の後で左へ戻り（負の space）、上げて（voffset）半分の大きさで書き、親字の後ろへ進め直す
        static readonly System.Text.RegularExpressions.Regex RubyMark = new System.Text.RegularExpressions.Regex(@"\{([^{}|]+)\|([^{}|]+)\}");
        internal static readonly System.Text.RegularExpressions.Regex RubyTags = new System.Text.RegularExpressions.Regex(@"<space=-[0-9.]+em><voffset=0\.9em><size=50%>[^<]*</size></voffset><space=-?[0-9.]+em>");
        internal static string Ruby(string ja)
        {
            if (ja == null || ja.IndexOf('{') < 0) return ja;
            return RubyMark.Replace(ja, m =>
            {
                string b = m.Groups[1].Value, r = m.Groups[2].Value;
                float bw = b.Length, rw = r.Length * 0.5f;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // 行の終わりでルビの途中から折り返されないよう、親字からルビの終わりまでを <nobr> でくくる
                return "<nobr>" + b + "<space=-" + ((bw + rw) / 2f).ToString("0.###", ci) + "em><voffset=0.9em><size=50%>" + r + "</size></voffset><space=" + ((bw - rw) / 2f).ToString("0.###", ci) + "em></nobr>";
            });
        }
        // ムービーの字幕は「MOIRA: 」「HAMISH: 」が頭に付いて届き、辞書の英文（名前なし）と合わない。
        //   名前を外して引き、訳の頭に「モイラ：」の形で名前を付ける（ja.tsv の名前付きの訳と同じ形）
        static readonly System.Text.RegularExpressions.Regex NamePrefix = new System.Text.RegularExpressions.Regex(@"^([A-Z][A-Z_]*) ?: (.+)$", System.Text.RegularExpressions.RegexOptions.Singleline);
        static readonly Dictionary<string, string> PrefixNames = new Dictionary<string, string> { { "MOIRA", "モイラ" }, { "HAMISH", "ヘイミッシュ" } };
        /// <summary>頭の名前を外して引く。見つかれば訳は「名前：訳」</summary>
        internal static bool LookupNamePrefixed(string text, out string key, out string ja)
        {
            key = null; ja = null;
            var m = NamePrefix.Match(Loose(text));
            if (!m.Success || !Lookup(m.Groups[2].Value, out key, out ja)) return false;
            string name;
            if (!PrefixNames.TryGetValue(m.Groups[1].Value, out name)) name = m.Groups[1].Value;
            ja = name + "：" + ja;
            return true;
        }
        static readonly System.Text.RegularExpressions.Regex NonItalicTag = new System.Text.RegularExpressions.Regex(@"<(?!/?i>)[^>]*>");
        static readonly System.Text.RegularExpressions.Regex PunctInItalic = new System.Text.RegularExpressions.Regex(@"([.!?,…]+)_");
        /// <summary>斜体の印 &lt;i&gt; を辞書の書き方 _…_ にした形（ほかの印は除く。続く斜体はつなぎ、斜体の中の終わりの句読点は外に出す）</summary>
        internal static string ItalicKey(string text)
        {
            string t = NonItalicTag.Replace(text, "").Replace("<i>", "_").Replace("</i>", "_");
            while (t.Contains("_ _")) t = t.Replace("_ _", " ");
            t = PunctInItalic.Replace(t, "_$1");
            return Norm(t);
        }
        /// <summary>同じ英文でも、話し手によって訳を変える:
        ///   吹き出しの話し手ごとの訳。辞書の「@話し手|英文」（translation/台詞/話し手ごとの訳.tsv → tools/make_ja_tsv.py）を引く。
        ///   話し手は吹き出しの名前「Dialogue Bubble View InkInteractable - WHITTLING_GIANT: …」（DialogueBubbleView.Setup が Setup の前に付ける）から取る</summary>
        internal static string SpeakerJa(Component view, string text)
        {
            if (view == null || string.IsNullOrEmpty(text)) return null;
            string ja;
            // 通知の文に改行を入れたい: 右上の通知だけの訳「@通知|英文」（translation/台詞/通知の改行.tsv）
            if (view.GetComponentInParent<Notification>() != null)
                return Dict.TryGetValue(K("@通知|" + Norm(text)), out ja) ? ja : null;
            string spk = BubbleSpeaker(view);
            if (spk == null) return null;
            return Dict.TryGetValue(K("@" + spk + "|" + Norm(text)), out ja) ? ja : null;
        }

        /// <summary>吹き出しの話し手の記号（「Dialogue Bubble View InkInteractable - WHITTLING_GIANT: …」→ WHITTLING_GIANT）。吹き出しでなければ null</summary>
        internal static string BubbleSpeaker(Component view)
        {
            if (view == null) return null;
            var b = view.GetComponentInParent<DialogueBubbleView>();
            if (b == null) return null;
            string n = b.gameObject.name; const string P = "Dialogue Bubble View ";
            if (!n.StartsWith(P, StringComparison.Ordinal)) return null;
            int c = n.IndexOf(": ", P.Length, StringComparison.Ordinal);
            if (c < 0) return null;
            string spk = n.Substring(P.Length, c - P.Length);
            int d = spk.LastIndexOf(" - ", StringComparison.Ordinal);
            if (d >= 0) spk = spk.Substring(d + 3);
            spk = spk.Trim();
            return spk.Length > 0 ? spk : null;
        }

        /// <summary>辞書を引く: そのまま → 印を除いた形 → 字と数字だけの形。見つかれば辞書の英文（key）と訳</summary>
        internal static bool Lookup(string text, out string key, out string ja)
        {
            key = K(Norm(text));
            if (Dict.TryGetValue(key, out ja)) return true;
            // 斜体の印（<i>）が語ごとに入った文:
            //   辞書には斜体の印つき（_good_）と無し（good）の 2 行があり訳が違うので、印を除いた形の索引が使えず字幕が出なかった。
            //   <i>…</i> を辞書の印 _…_ にした形でも引く
            //   台本のままの「_ことば._」（句読点が斜体の内側）も同じ形にして引く
            if (text != null && (text.IndexOf("<i>", StringComparison.Ordinal) >= 0 || text.IndexOf('_') >= 0))
            {
                string ik = K(ItalicKey(text));
                if (Dict.TryGetValue(ik, out ja)) { key = ik; return true; }
            }
            string k;
            if (LooseKey.TryGetValue(K(Loose(text)), out k) && k != null) { key = k; ja = Dict[k]; return true; }
            if (LooseLowerKey.TryGetValue(K(Loose(text).ToLowerInvariant()), out k) && k != null) { key = k; ja = Dict[k]; return true; }
            if (SigKey.TryGetValue(K(Sig(text)), out k) && k != null) { key = k; ja = Dict[k]; return true; }
            ja = null; return false;
        }

        void LoadDict()
        {
            Dict.Clear();
            if (!File.Exists(_dictPath)) { File.WriteAllText(_dictPath, "# 英文<TAB>日本語（改行は \\n）\n", new UTF8Encoding(false)); return; }
            var all = File.ReadAllLines(_dictPath, Encoding.UTF8);
            Hashed = all.Length > 0 && all[0].Trim() == HashHeader;
            LooseKey.Clear(); SigKey.Clear(); LooseLowerKey.Clear();
            if (Hashed)
            {
                // ハッシュの表: 鍵<TAB>訳<TAB>Loose<TAB>Sig<TAB>Loose の小文字（斜体の形の行も入っている。並びは英文の表を読んだときと同じ）
                var rows = new List<string[]>();
                foreach (var line in all)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var p = line.Split('\t');
                    if (p.Length < 2 || p[1].Length == 0) continue;
                    Dict[p[0]] = p[1].Replace("\\n", "\n");
                    rows.Add(p);
                }
                foreach (var p in rows)
                {
                    if (p.Length >= 3) AddIndex(LooseKey, p[2], p[0]);
                    if (p.Length >= 4) AddIndex(SigKey, p[3], p[0]);
                    if (p.Length >= 5) AddIndex(LooseLowerKey, p[4], p[0]);
                }
            }
            else
            {
                foreach (var line in all)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var p = line.Split('\t');
                    if (p.Length < 2 || p[1].Length == 0) continue;
                    Dict[Norm(p[0].Replace("\\n", "\n"))] = p[1].Replace("\\n", "\n");
                }
                // 辞書は句読点を斜体の内側に書く（_ことば?_）が、
                //   ItalicKey は句読点を外に出す（_that_?）ので合わなかった。辞書の英文も同じ形にしたものを足す（無いときだけ）
                //   （ハッシュの表では tools/hash_tables.py が同じ行を足してある）
                var italicForms = new List<KeyValuePair<string, string>>();
                foreach (var kv in Dict)
                    if (kv.Key.IndexOf('_') >= 0)
                    {
                        string nk = Norm(PunctInItalic.Replace(kv.Key, "_$1"));
                        if (nk != kv.Key) italicForms.Add(new KeyValuePair<string, string>(nk, kv.Value));
                    }
                foreach (var kv in italicForms) if (!Dict.ContainsKey(kv.Key)) Dict[kv.Key] = kv.Value;
                foreach (var key in Dict.Keys)
                {
                    if (key.StartsWith("@")) continue;   // 話し手ごとの訳（@話し手|英文）はゆるい引き方の索引に入れない
                    AddIndex(LooseKey, Loose(key), key); AddIndex(SigKey, Sig(key), key); AddIndex(LooseLowerKey, Loose(key).ToLowerInvariant(), key);
                }
            }
            // 疲れ・寒さの崩し用の文節（tools/make_ja_tsv.py が作る）
            Exhaust.Load(Path.Combine(_dir, "ja_bunsetsu.tsv"));
            Exhaust.LoadWords(Path.Combine(_dir, "stutter_words.tsv"));   // どもった英語の語 → 訳の文節（translation/どもりの語.tsv）
            SeenTexts.Init(Config, _dir);
            Voices.Load(Path.Combine(_dir, "voice_speakers.tsv"));   // 音声の名前の頭 → 話者名
            Voices.LoadJa(Path.Combine(_dir, "voice_ja.tsv"));       // 音声の名前 → その音声だけの訳
            // 話者名（speakers.tsv: 英文<TAB>表示名）
            Speakers.Clear();
            var sp = Path.Combine(_dir, "speakers.tsv");
            if (File.Exists(sp))
            {
                var sl = File.ReadAllLines(sp, Encoding.UTF8);
                bool spHashed = sl.Length > 0 && sl[0].Trim() == HashHeader;
                if (spHashed != Hashed) Logger.LogWarning($"speakers.tsv と ja.tsv の形が違う（ハッシュ: speakers {spHashed} / ja {Hashed}）。話者名が出ない");
                foreach (var line in sl)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var p = line.Split('\t');
                    if (p.Length >= 2 && p[1].Length > 0) Speakers[spHashed ? p[0] : Norm(p[0].Replace("\\n", "\n"))] = p[1];
                }
            }
            XuHash.Load(Path.Combine(_dir, "ui_hash.tsv"));   // 配る版だけ: HighlandUI.txt の E〜M の訳（ハッシュの表）
        }

        internal void Info(string s) { Logger.LogInfo(s); }

        internal void LogMissing(string text)
        {
            var key = Loose(text).Replace("\n", "\\n");   // 印を除いて記録（台詞の一覧の英文と比べやすく）
            if (key.Length == 0 || !Logged.Add(key)) return;
            try { File.AppendAllText(_missPath, key + "\t\n", new UTF8Encoding(false)); } catch { }
        }

        // 置き換え方式: 日本語を部品に分け、空白でつなぐ（ゲームが空白で分けるため）
        /// <summary>山の通知のゲール語の行。1 段目は原文の語（置き換えでは語の間が 0 なので &lt;space&gt; で間を付ける）、
        ///   2 段目はカタカナを「・」ごとの語（75% の大きさ）にして、幅（maxWidth）に入るように改行する。行を \n で分けるとゲームは折り返さないので、ここで分ける</summary>
        internal static string GaelicWithKana(string en, string kana, float maxWidth)
        {
            const float Size = 42f;   // 通知の語の字の大きさ（F11 の tsv）
            float KanaScale = GaelicName.NoteKana / 100f;   // フォント.json の gaelic.noteKana（%）
            var en0 = en.Trim().Split(' ');
            var lines = new List<string>();
            var cur = new List<string>(); float w = 0f;
            for (int i = 0; i < en0.Length; i++)
            {
                // ゲール語名が 2 行に折れる件: 見込み（字の大きさの 0.45 倍）は実際（約 0.27 倍）の 1.7 倍で、
                //   入る行を分けていた。ゲームの字（SueEllenFrancisco）の送り幅で量る（フォントが見つからなければ 0.3 倍の見込み）
                float ww = LatinWidth(en0[i], Size);
                if (cur.Count > 0 && w + ww > maxWidth) { lines.Add(string.Join(" ", cur.ToArray())); cur.Clear(); w = 0f; }
                // 語の後ろに付けた間は詰まって見えた（推測: 語の幅を測るとき末尾の間が数えられない）。
                //   間は次の語の前に付ける（行の頭の語には付けない）
                cur.Add((cur.Count > 0 ? "<space=0.6em>" : "") + en0[i]); w += ww + Size * 0.6f;
            }
            if (cur.Count > 0) lines.Add(string.Join(" ", cur.ToArray()));
            var segs = new List<string>(); var sb = new StringBuilder();
            foreach (char c in kana) { sb.Append(c); if (c == '・') { segs.Add(sb.ToString()); sb.Clear(); } }
            if (sb.Length > 0) segs.Add(sb.ToString());
            cur.Clear(); w = 0f;
            foreach (var s in segs)
            {
                float ww = s.Length * Size * KanaScale;
                if (cur.Count > 0 && w + ww > maxWidth) { lines.Add(string.Join(" ", cur.ToArray())); cur.Clear(); w = 0f; }
                cur.Add("<size=" + GaelicName.NoteKana.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%>" + s + "</size>"); w += ww;
            }
            if (cur.Count > 0) lines.Add(string.Join(" ", cur.ToArray()));
            if (!_gaelicLogged) { _gaelicLogged = true; I.Info($"山の通知のゲール語名: 幅 {maxWidth} → {string.Join(" / ", lines.ToArray())}"); }
            return string.Join("\n", lines.ToArray());
        }
        static bool _gaelicLogged;
        static TMP_FontAsset _sueEllen; static bool _sueEllenSearched;
        /// <summary>英字の語の幅（ゲームの通知の字 SueEllenFrancisco の送り幅。見つからない字・フォントは字の大きさの 0.3 倍）</summary>
        internal static float LatinWidth(string w, float size)
        {
            if (!_sueEllenSearched)
            {
                _sueEllenSearched = true;
                foreach (var a in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                    if (a != null && a.name.StartsWith("SueEllenFrancisco", StringComparison.Ordinal)) { _sueEllen = a; break; }
            }
            float x = 0f;
            foreach (char c in w)
            {
                TMP_Character ch;
                if (_sueEllen != null && _sueEllen.characterLookupTable != null && _sueEllen.characterLookupTable.TryGetValue(c, out ch) && ch != null && ch.glyph != null)
                    x += ch.glyph.metrics.horizontalAdvance * size / _sueEllen.faceInfo.pointSize;
                else x += size * 0.3f;
            }
            return x;
        }

        /// <summary>通知の文が右で切れる・行の終わりが「「」になる件:
        ///   右上の通知の本文を、このプラグインが行に分ける。ゲームは語の幅を元のフォント（SueEllenFrancisco）で量って折り返すが、
        ///   その後このプラグインが日本語のフォント（Yomogi など、全角 1 字＝字の大きさ）に替えるので、量った幅より広がって右へはみ出していた。
        ///   行を \n で分けるとゲームは折り返さない（AnimatedTextView.Setup → LineBreaker.PositionWords）。
        ///   訳に改行（辞書の \n）があればそこで分け、さらに 1 行が幅を越える所だけ語の間で分ける。行の長さはなるべくそろえる</summary>
        internal static string NotifyWrap(string ja, float maxWidth, float scale)
        {
            float size = 42f * (scale > 0f ? scale : 1f);   // 通知の語の字の大きさ（F11 の tsv で 42。要素の倍率を掛ける）
            if (maxWidth <= 0f) return Chunk(ja);
            var outLines = new List<string>();
            foreach (var para in ja.Split('\n'))
            {
                var words = new List<string>();
                foreach (var w in Chunk(para).Split(' ')) if (w.Length > 0) words.Add(w);
                MoveOpenBrackets(words);
                if (words.Count == 0) continue;
                var ws = new List<float>(); float total = 0f;
                foreach (var w in words) { float x = WordWidth(w, size); ws.Add(x); total += x; }
                int n = Math.Max(1, Mathf.CeilToInt(total / maxWidth));
                float target = total / n;
                var cur = new List<string>(); float lw = 0f;
                for (int i = 0; i < words.Count; i++)
                {
                    // 行が空でなく、入れると幅を越える、または行の目安（全体÷行数）を語の半分以上越えるなら次の行へ
                    if (cur.Count > 0 && (lw + ws[i] > maxWidth || (lw + ws[i] / 2f > target && outLines.Count + 1 < n)))
                    { outLines.Add(string.Join(" ", cur.ToArray())); cur.Clear(); lw = 0f; }
                    cur.Add(words[i]); lw += ws[i];
                }
                if (cur.Count > 0) outLines.Add(string.Join(" ", cur.ToArray()));
            }
            string r = string.Join("\n", outLines.ToArray());
            if (Logged.Add("notewrap:" + ja)) I.Info($"通知の本文を行に分けた（幅 {maxWidth}・字 {size}）: {r.Replace("\n", " / ")}");
            return r;
        }

        /// <summary>通知の行の幅: ゲームの幅（maxWidth）と、文の左端から画面の右端まで（余白 24）の小さい方（UI の単位）</summary>
        internal static float NoteWidth(Component view, float maxWidth)
        {
            try
            {
                var rt = view.transform as RectTransform;
                var cv = view.GetComponentInParent<Canvas>();
                if (rt != null && cv != null)
                {
                    var c = new Vector3[4]; rt.GetWorldCorners(c);
                    var cam = cv.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.worldCamera;
                    float left = RectTransformUtility.WorldToScreenPoint(cam, c[0]).x;
                    float sf = cv.rootCanvas.scaleFactor > 0f ? cv.rootCanvas.scaleFactor : 1f;
                    float avail = (Screen.width - left) / sf - 24f;
                    if (Logged.Add("notewidth")) I.Info($"通知の幅: ゲーム {maxWidth}・画面の右端まで {avail:0}（左 {left:0}px・倍率 {sf:0.###}）");
                    if (avail > 200f && (maxWidth <= 0f || avail < maxWidth)) return avail;   // 量り違い（画面の外にいる間など）で狭くなりすぎないよう 200 未満は使わない
                }
            }
            catch (Exception e) { I.Info("通知の幅を量れない: " + e.Message); }
            return maxWidth;
        }

        /// <summary>語の幅の見込み: タグを除き、全角は字の大きさ、半角は半分</summary>
        static float WordWidth(string w, float size)
        {
            float x = 0f; bool tag = false;
            foreach (char c in w)
            {
                if (c == '<') { tag = true; continue; }
                if (tag) { if (c == '>') tag = false; continue; }
                if (c == '\u200B') continue;
                x += (c < '\u2E80' && !(c >= '\u2010' && c <= '\u2027')) ? size * 0.5f : size;
            }
            return x;
        }

        /// <summary>語の終わりの開きかっこ（「『（）を次の語の頭へ移す（行の終わりに「 だけが残らないように）</summary>
        internal static void MoveOpenBrackets(List<string> words)
        {
            for (int i = 0; i + 1 < words.Count; i++)
            {
                string w = words[i]; int k = w.Length;
                while (k > 0 && "「『（〈《【".IndexOf(w[k - 1]) >= 0) k--;
                if (k == w.Length || k == 0) continue;
                words[i + 1] = w.Substring(k) + words[i + 1];
                words[i] = w.Substring(0, k);
            }
        }

        // 右上の通知が右で切れる件: 訳に空白があると空白の所でしか
        //   分けず、長い語が通知の幅（ゲームは語の単位で折り返す）を越えていた。文節の表（ja_bunsetsu.tsv）があれば文節で分け、
        //   無ければ空白で分けた語をさらに ChunkChars の字数で分ける。どちらも長い文節（LongPart 字を超える）は字数で分ける
        const int LongPart = 6;
        static bool IsHira(char c) => c >= 'ぁ' && c <= 'ゖ';
        internal static string Chunk(string ja)
        {
            string[] bp;
            if (ja.IndexOf('<') < 0 && ja.IndexOf('\n') < 0 && Exhaust.TryParts(ja, out bp))
            {
                var words = new List<string>();
                foreach (var b in bp)
                {
                    string w = b.Trim();
                    if (w.Length == 0) continue;
                    // 「追放」「した」のように漢字・カタカナで終わる文節の後のひらがなの文節は、短ければつなぐ
                    if (words.Count > 0 && IsHira(w[0]) && !IsHira(words[words.Count - 1][words[words.Count - 1].Length - 1])
                        && words[words.Count - 1].IndexOf(' ') < 0 && words[words.Count - 1].Length + w.Length <= LongPart)
                    { words[words.Count - 1] += w; continue; }
                    if (w.Length > LongPart) words.Add(ChunkChars0(w)); else words.Add(w);
                }
                if (words.Count > 0) return string.Join(" ", words.ToArray());
            }
            var lines = ja.Split('\n');
            var outLines = new List<string>();
            foreach (var line in lines)
            {
                var toks = line.Split(' ');
                for (int t = 0; t < toks.Length; t++)
                    if (!line.Contains(" ") || toks[t].Length > LongPart) toks[t] = ChunkChars0(toks[t]);
                outLines.Add(string.Join(" ", toks));
            }
            return string.Join("\n", outLines.ToArray());
        }

        // 字数（ChunkChars）と句読点で語に分ける（禁則: 句読点・小さい字・長音を行の頭にしない）
        static string ChunkChars0(string line)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            int n = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '<') // タグは丸ごと
                {
                    int e = line.IndexOf('>', i);
                    if (e < 0) e = line.Length - 1;
                    cur.Append(line, i, e - i + 1); i = e; continue;
                }
                cur.Append(c); n++;
                bool punct = "、。！？…」』）".IndexOf(c) >= 0;
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                bool nextNoStart = next != '\0' && "、。！？…ーっゃゅょぁぃぅぇぉッャュョァィゥェォ」』）".IndexOf(next) >= 0;
                if ((punct || n >= ChunkChars.Value) && !nextNoStart)
                {
                    parts.Add(cur.ToString()); cur.Clear(); n = 0;
                }
            }
            if (cur.Length > 0) parts.Add(cur.ToString());
            return string.Join(" ", parts.ToArray());
        }

        // 呼ぶのは Runner（消されない部品）。Plugin 自身の Update は置かない
        internal void DoUpdate()
        {
            using var _prof = Prof.S("Update全体");
#if HSJ_PROF
            Perf.Tick();
#endif
            using var _mem = Prof.M("Update全体");   // 開発版だけ: この処理で増えた C# のメモリ（GC の元）。記録を書く Perf.Tick の分は数えない
            if (Input.GetKeyDown(KeyCode.F9))
            {
                LoadDict(); Config.Reload(); _vShift.Clear();
                foreach (var v in _subs) v.HasLayout = false;
                foreach (var v in _shouts) v.HasLayout = false;
                foreach (var v in _titles) v.HasLayout = false;
                foreach (var v in _chars) v.HasCache = false;
                ElementFonts.Load();
                Logger.LogInfo($"辞書と設定を読み直し: {Dict.Count} 件");
            }
            // F11: font_tryout の場面を撮る（訳と、原文へ切り替えた画面を両方 shots\場面\ に保存）
            if (F11Shots.Value && Input.GetKeyDown(KeyCode.F11) && !_f11Shooting)
            {
                var d = Path.Combine(Path.Combine(_dir, "shots"), "場面");
                Directory.CreateDirectory(d);
                Runner.Co(F11ShootPair(Path.Combine(d, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_F11.png")));
            }
            if (Input.GetKeyDown(KeyCode.F10) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            {
                ModeNow = ModeNow == "Auto" ? "Subtitle" : ModeNow == "Subtitle" ? "Replace" : ModeNow == "Replace" ? "Off" : "Auto";
                Active.Clear();
                Logger.LogInfo("方式（この回だけ。設定ファイルは " + Mode.Value + " のまま）: " + ModeNow);
            }
            // 消えた・プールに戻ったものを掃除
            Active.RemoveAll(kv => kv.Key == null);
            Poems.RemoveAll(p => p.View == null);
            if (!_xuHooked) TryHookAutoTranslator();
            GaelicName.Update();
            using (Prof.S("Calibration.FinishLabelTick")) Calibration.FinishLabelTick();   // 調整画面の「終える」を原文の切り替えに合わせる
            ElementFonts.FlushChanged();   // 文が変わった部品のフォントを当て直す（英語のまま出る文は原本のフォント）
            PromptFit.Tick();   // ボタン操作の説明を 1 行に（並べ直し）
            if (Time.unscaledTime > _nextAlive) { _nextAlive = Time.unscaledTime + 10f; Logger.LogInfo($"Update 動作中 字幕 {Active.Count} 件 詩 {Poems.Count} 件"); }
        }

        // --- AutoTranslator との連携
        // AnimatedTextView の 1 語ずつの部品は AutoTranslator に訳させない（字幕・置き換えはこのプラグインが担当）
        // それ以外の文字で AutoTranslator の辞書に無いものを ui_untranslated.tsv に記録
        bool _xuHooked;
        float _xuNextTry;
        int _xuIgnored;
        int _xuFilled;   // XUnity の表に無くプラグインの辞書で訳した数
        static readonly HashSet<string> UiLogged = new HashSet<string>();

        void TryHookAutoTranslator()
        {
            if (Time.unscaledTime < _xuNextTry) return;
            _xuNextTry = Time.unscaledTime + 1f;
            try
            {
                var t = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                if (t == null) return;
                var uiMiss = Path.Combine(_dir, "ui_untranslated.tsv");
                if (File.Exists(uiMiss)) foreach (var l in File.ReadAllLines(uiMiss, Encoding.UTF8)) UiLogged.Add(l);
                t.RegisterOnTranslatingCallback(ctx =>
                {
                    var c = ctx.Component as Component;
                    if (c == null) return;
                    if (c.name == LatencyNote.Name) { ctx.IgnoreComponent(); return; }   // このプラグインが出す行は訳させない
                    // 曲名（右下の NowPlaying）は原本のまま（訳は別の単機能 MOD で。保留）。訳の表の地名（Prater Park など）で訳させない
                    if (c.transform.parent != null && c.transform.parent.name == "NowPlaying") { ctx.IgnoreComponent(); return; }
                    // 英日の選択肢の英語の部分（Go anyway）を XUnity が「それでも行く」にしていた
                    if (Choices.IsBilingual(c)) { ctx.IgnoreComponent(); return; }
                    // 日記の山々のゲール語名: 出し方の設定（フォント.json の gaelic）に従ってこのプラグインが組み立てる
                    if (GaelicName.Handle(c, ctx.OriginalText, s2 => { string tr2; return t.TryTranslate(s2, out tr2) ? tr2 : null; }, () => ctx.IgnoreComponent()))
                        return;
                    if (c.GetComponentInParent<AnimatedTextView>() != null)
                    {
                        ctx.IgnoreComponent();
                        if (++_xuIgnored % 200 == 1) Logger.LogInfo($"AutoTranslator から除外した 1 語部品: 累計 {_xuIgnored}");
                        return;
                    }
                    var s = ctx.OriginalText;
                    if (string.IsNullOrEmpty(s) || s.Trim().Length == 0) return;
                    bool hasLatin = false;
                    foreach (char ch in s) if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) { hasLatin = true; break; }
                    if (!hasLatin) return;
                    SeenTexts.Record(c, s);   // 画面の英文を記録（review_tool の「画面の英文」）
                    string tr;
                    if (t.TryTranslate(s, out tr)) return;
                    // 旅の終わりの画面: 「<b>Days to the sea</b>: 5\n<b>Maps located</b>: …」が
                    //   英語のままだった。XUnity の表に行ごとの訳はあるが、全体では引けない。行ごと（<b>見出し</b> と続きも別々）に XUnity の表で引き、全部訳せたら入れる
                    if (s.IndexOf('\n') >= 0)
                    {
                        string ml = TranslateLines(s, s2 => { string x; return t.TryTranslate(s2, out x) ? x : null; });
                        if (ml != null) { ctx.OverrideTranslatedText(ml); return; }
                    }
                    // プラグインの辞書（ja.tsv）に訳があるのに、
                    //   XUnity だけが訳す部品（道の前の案内など）では英語のままだった。XUnity の表に無いときは、プラグインの辞書の訳を入れる。
                    //   字が 4 つ未満（キーの表示 A・LT など）は引かない
                    if (ModeNow != "Off" && Sig(s).Length >= 4)
                    {
                        string k2, ja2;
                        string plain = StripTags(s).Trim();
                        bool quoted = plain.Length > 2 && (plain[0] == '“' || plain[0] == '"');
                        string bare = quoted ? plain.Trim('“', '”', '"').Trim() : plain;
                        if (Lookup(s, out k2, out ja2) || (bare != s && Lookup(bare, out k2, out ja2)))
                        {
                            ja2 = Ruby(ItalicMarks(ja2));
                            if (quoted) ja2 = QuoteLike(s, ja2);
                            ctx.OverrideTranslatedText(ja2);
                            if (++_xuFilled <= 20) Logger.LogInfo($"XUnity の表に無い字をプラグインの辞書で訳した: {k2}");
                            return;
                        }
                    }
                    var key = s.Replace("\r", "").Replace("\n", "\\n");
                    if (UiLogged.Add(key))
                        try { File.AppendAllText(uiMiss, key + "\n", new UTF8Encoding(false)); } catch { }
                });
                _xuHooked = true;
                Logger.LogInfo("AutoTranslator と連携しました");
            }
            catch (Exception e) { _xuHooked = true; Logger.LogWarning("AutoTranslator と連携できません: " + e.Message); }
        }

        bool _f11Shooting;
        // F11 で原文を撮る間（ModeNow が "Off"）の、撮る前の方式。撮っていないときは null
        //   この間に始まった文は字幕に登録されず、撮り終えても英語のままだった → 字幕・詩の登録だけはこの方式で行う（SetupPrefix）
        //   描画は ModeNow が "Off" の間は止まる（DoLateUpdate）ので、原文の写真に訳は写らない
        internal static string ShotMode;
        // 訳を撮ったあと、自動確認と同じ OriginalMode で原文へ切り替えて @原文.png を撮り、元の状態へ戻す
        System.Collections.IEnumerator F11ShootPair(string png)
        {
            _f11Shooting = true;
            bool xu = false, switched = false;
            string prevOverride = _modeOverride;
            try
            {
                ElementDump.ShotSheet(png);
                yield return new WaitForSecondsRealtime(0.3f);
                ShotMode = prevOverride ?? Mode.Value;
                _modeOverride = "Off";
                Calibration.OriginalMode(true, ref xu);
                switched = true;
                yield return new WaitForSecondsRealtime(1.0f);
                if (xu) ElementDump.ShotSheet(png.Substring(0, png.Length - 4) + "@原文.png");
                yield return new WaitForSecondsRealtime(0.3f);
            }
            finally
            {
                if (switched) Calibration.OriginalMode(false, ref xu);
                _modeOverride = prevOverride;
                ShotMode = null;
                _f11Shooting = false;
            }
        }

        float _nextAlive;
        void OnDisable() { Logger.LogWarning("プラグインのオブジェクトが無効になった"); }
        void OnDestroy() { Logger.LogWarning("プラグインのオブジェクトが消された（毎フレームの処理は HSJ_Runner で続ける）"); }

        // --- 字幕と詩の縦書きを OnGUI から TMP の部品に置き換え
        //   画面の一番手前のキャンバス HSJ_Overlay の下に TextMeshProUGUI を置き、毎フレーム（LateUpdate）位置と字を決める
        //   フォントは要素ごとのフォント（fonts\フォント.json）で決める: 部品の場所は HSJ_Overlay/Subtitle/… と HSJ_Overlay/Poem/…
        //   位置の決め方は OnGUI のときと同じ（GUI の座標: 左上が原点、下向きが +y。キャンバスの 1 単位 = 画面の 1 px）
        GameObject _root;
        RectTransform _subRoot, _poemRoot, _shoutRoot, _titleRoot;
        class SubView
        {
            public RectTransform Box; public Image Bg; public TextMeshProUGUI Text, Shadow;
            public CanvasGroup Group; public float LastGroupAlpha = -1f;   // 枠ごとの濃さ（冒頭の詩の題で使う）
            public bool HasLayout, LastWrapped;
            public string LastJa, LastJaShown, LastShShown;
            public int LastJaPlainLen, LastShPlainLen, LastVis = -1, LastShVis = -1;
            public float LastSize, LastSrcW, LastPad, LastWMax, LastLineSpacing, LastW, LastH;
            public TMP_FontAsset LastFont; public Material LastMat;
            public float LastX = float.NaN, LastY = float.NaN, LastBoxW = float.NaN, LastBoxH = float.NaN, LastScale = float.NaN;
            // 箱を字の上下に合わせる（12-23）: 字の上端が字の四角の上端からどれだけ下か（要素の縦のずれ dy の分は除く）・測ったときの縦のずれ（margin.y）
            public float LastTopOff, LastMarginY;
        }
        class CharView
        {
            public TextMeshProUGUI Text, Shadow;
            public bool HasCache;
            public char LastChar;
            public TMP_FontAsset LastFont; public Material LastMat;
            public float LastSize, LastAlpha = -1f, LastX = float.NaN, LastY = float.NaN, LastCell, LastRot, LastOff;
        }
        readonly List<SubView> _subs = new List<SubView>();
        readonly List<SubView> _shouts = new List<SubView>();   // 叫び（英語が大文字だけ）の字幕。部品の場所 HSJ_Overlay/Shout/…（要素「字幕（叫び）」）
        int _shoutsUsed;
        int _subsShown, _shoutsShown, _charsShown;
        // 2026-12-23 ユーザー指示（原文は詩の題と本文でフォントが違うので、日本語の題も字幕と別に選びたい）:
        //   冒頭の詩の題の訳は別の部品 HSJ_Overlay/PoemTitle/…（要素「詩の題（日本語）」）に出す
        readonly List<SubView> _titles = new List<SubView>();
        int _titlesUsed, _titlesShown;
        readonly List<CharView> _chars = new List<CharView>();
        bool _drawErrorLogged;

        void EnsureRoot()
        {
            if (_root != null) return;
            _root = new GameObject("HSJ_Overlay");
            DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            _subRoot = NewRect("Subtitle", _root.transform);
            _poemRoot = NewRect("Poem", _root.transform);
            _shoutRoot = NewRect("Shout", _root.transform);
            _titleRoot = NewRect("PoemTitle", _root.transform);
        }

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = Vector2.zero;
            return rt;
        }

        static TextMeshProUGUI NewText(string name, Transform parent)
        {
            var rt = NewRect(name, parent);
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            t.raycastTarget = false;
            t.overflowMode = TextOverflowModes.Overflow;
            return t;
        }

        // GUI の座標の四角に置く（rot は時計回りの角度）
        static void Place(RectTransform rt, float x, float y, float w, float h, float rot = 0f)
        {
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(x + w / 2f, -(y + h / 2f));
            rt.sizeDelta = new Vector2(w, h);
            rt.localEulerAngles = new Vector3(0, 0, -rot);
        }

        SubView GetSub(int i, bool shout = false, bool title = false)
        {
            var list = title ? _titles : shout ? _shouts : _subs;
            while (list.Count <= i)
            {
                var box = NewRect("Box", title ? _titleRoot : shout ? _shoutRoot : _subRoot);
                var v = new SubView { Box = box };
                v.Bg = box.gameObject.AddComponent<Image>();
                v.Bg.color = new Color(0, 0, 0, 0.45f);
                v.Bg.raycastTarget = false;
                v.Group = box.gameObject.AddComponent<CanvasGroup>();
                v.Group.blocksRaycasts = false; v.Group.interactable = false;
                v.Shadow = NewText("Shadow", box);
                v.Text = NewText("Text", box);
                list.Add(v);
            }
            return list[i];
        }

        CharView GetChar(int i)
        {
            while (_chars.Count <= i)
            {
                var v = new CharView { Shadow = NewText("Shadow", _poemRoot), Text = NewText("Char", _poemRoot) };
                _chars.Add(v);
            }
            return _chars[i];
        }

        bool _journalLogged;
        readonly List<Rect> _subRects = new List<Rect>();

        internal void DoLateUpdate()
        {
            using var _prof = Prof.S("LateUpdate全体");
            using var _mem = Prof.M("LateUpdate全体");
#if HSJ_PROF
            PageTurns.MarkLate();
#endif
            GaelicName.LateUpdate();
            using (Prof.S("Choices.CenterRunOff")) Choices.CenterRunOff();     // 会話の選択肢の下の「…それとも立ち去る」を楕円の中央に
            using (Prof.S("LatencyNote")) LatencyNote.LateUpdate();   // ヘッドホンの画面の文の下に（調整済み：○○ms）   // ゲール語名の下のカタカナ（ruby）を置く
            using (Prof.S("BeatLine")) BeatLine.LateUpdate();         // ジャンプのタイミング調整の「拍に合わせて [Space] を押してください」を画面の中央に
            int subs = 0, chars = 0;
            _shoutsUsed = 0; _titlesUsed = 0;
            try
            {
                // 日記が開いている間は字幕・詩を出さない（英語は日記の下に隠れている）
                var jcv = MonoSingleton<JournalController>.instance;
                // 地図を横に出して場所を確かめる間（mapConfirmActive）は、
                //   日記が画面の右に寄り、左の吹き出しは見えているので、字幕を出す
                bool journal = jcv != null && jcv.visible && !jcv.mapConfirmActive;
                if (journal && !_journalLogged) { _journalLogged = true; Logger.LogInfo("日記が開いているので字幕を出さない"); }
                if (!journal) _journalLogged = false;
                if (!journal && ModeNow != "Off" && ModeNow != "Replace" && (Active.Count > 0 || Poems.Count > 0))
                {
                    EnsureRoot();
                    using (Prof.S("LayoutSubtitles")) subs = LayoutSubtitles();
                    using (Prof.S("LayoutPoems")) chars = LayoutPoems();
                }
            }
            catch (Exception e) { if (!_drawErrorLogged) { _drawErrorLogged = true; Logger.LogError("字幕・詩の表示で失敗: " + e); } }
            for (int i = subs; i < _subsShown && i < _subs.Count; i++) if (_subs[i].Box.gameObject.activeSelf) _subs[i].Box.gameObject.SetActive(false);
            _subsShown = subs;
            for (int i = _shoutsUsed; i < _shoutsShown && i < _shouts.Count; i++) if (_shouts[i].Box.gameObject.activeSelf) _shouts[i].Box.gameObject.SetActive(false);
            _shoutsShown = _shoutsUsed;
            for (int i = _titlesUsed; i < _titlesShown && i < _titles.Count; i++) if (_titles[i].Box.gameObject.activeSelf) _titles[i].Box.gameObject.SetActive(false);
            _titlesShown = _titlesUsed;
            // 出ている日本語の字幕の四角を渡し、チュートリアルの真ん中の枠が重なれば上へずらす
            _subRects.Clear();
            Rect sr;
            for (int i = 0; i < subs && i < _subs.Count; i++) if (ScreenRectOf(_subs[i].Box, out sr)) _subRects.Add(sr);
            for (int i = 0; i < _shoutsUsed && i < _shouts.Count; i++) if (ScreenRectOf(_shouts[i].Box, out sr)) _subRects.Add(sr);
            for (int i = 0; i < _titlesUsed && i < _titles.Count; i++) if (ScreenRectOf(_titles[i].Box, out sr)) _subRects.Add(sr);
            // チュートリアルの枠が英語の字幕に重なる件:
            //   日本語の字幕だけを見ていたので、英語の字幕（ゲームの字）と重なっても動かさなかった → 日本語の字幕を出している英語の文の四角も渡す
            if (subs > 0)
                for (int i = Math.Max(0, Active.Count - MaxLines.Value); i < Active.Count; i++)
                    if (Active[i].Key != null && WordsRectOf(Active[i].Key, out sr)) _subRects.Add(sr);
            using (Prof.S("TutorialFit.LateUpdate")) TutorialFit.LateUpdate(_subRects);
            using (Prof.S("LookFurtherFit.LateUpdate")) LookFurtherFit.LateUpdate(_subRects);   // 「遠くを見る」の案内を字幕の上へ
            for (int i = chars; i < _charsShown && i < _chars.Count; i++)
            {
                if (_chars[i].Text.gameObject.activeSelf) _chars[i].Text.gameObject.SetActive(false);
                if (_chars[i].Shadow.gameObject.activeSelf) _chars[i].Shadow.gameObject.SetActive(false);
            }
            _charsShown = chars;
        }

        // 英語の文（AnimatedTextView）の画面上の四角を毎フレーム測り、その隣に日本語を出す
        //   吹き出し（DialogueBubbleView）: 引き出し線（_tailLayout）と反対の側。線が下に出ていれば上、上に出ていれば下
        //   それ以外（ムービー・会話の字幕など）: 英語の上。英語が 2 段になれば四角が高くなるので日本語も上へずれる
        //   画面からはみ出すときは反対の側に出す
        static readonly Vector3[] _corners = new Vector3[4];
        static readonly AccessTools.FieldRef<DialogueBubbleView, SLayout> TailRef = AccessTools.FieldRefAccess<DialogueBubbleView, SLayout>("_tailLayout");
        static readonly AccessTools.FieldRef<DialogueBubbleView, SLayout> BubbleBgRef = AccessTools.FieldRefAccess<DialogueBubbleView, SLayout>("_background");

        // GUI の座標（左上が原点、下向きが +y）での四角。測れなければ false
        static bool ScreenRectOf(Component c, out Rect r)
        {
            r = default;
            var rt = c == null ? null : c.transform as RectTransform;
            if (rt == null || !rt.gameObject.activeInHierarchy) return false;
            var canvas = rt.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (canvas != null) { canvas = canvas.rootCanvas; if (canvas.renderMode != RenderMode.ScreenSpaceOverlay) cam = canvas.worldCamera; }
            rt.GetWorldCorners(_corners);
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                var p = RectTransformUtility.WorldToScreenPoint(cam, _corners[i]);
                x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y);
            }
            r = Rect.MinMaxRect(x0, Screen.height - y1, x1, Screen.height - y0);
            return r.width > 0 || r.height > 0;
        }

        static Rect Union(Rect a, Rect b) => Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin), Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));

        bool _rectErrorLogged;
        float _nextPosLog;
        internal static readonly System.Text.RegularExpressions.Regex Tags = new System.Text.RegularExpressions.Regex("<[^>]+>");

        // 吹き出しごとに、訳を英語の上・下のどちらに置いたか
        static readonly Dictionary<AnimatedTextView, bool> _side = new Dictionary<AnimatedTextView, bool>();
        // 画面からはみ出したので、望む側の反対へ移している文（同じ文の間だけ覚える）
        //   英語の位置がカメラの揺れで 1px 動くだけで、はみ出す／はみ出さないが入れ替わり、訳が上下を行き来していた
        //   → 一度移したら、望む側に FlipBackMargin 以上の余裕ができるまで戻さない
        static readonly HashSet<AnimatedTextView> _flipped = new HashSet<AnimatedTextView>();
        const float FlipBackMargin = 24f;   // 1080px の画面での px（scale を掛けて使う）
        internal static void ClearSide(AnimatedTextView v) { if (v != null) { _side.Remove(v); _flipped.Remove(v); } }

        /// <summary>英語の字（1 語ずつの部品）の四角を合わせた画面の四角。部品が無ければ false</summary>
        static bool WordsRectOf(AnimatedTextView view, out Rect r)
        {
            r = default;
            var ws = WordsRef(view);
            if (ws == null || ws.Count == 0) return false;
            bool any = false;
            foreach (var w in ws)
            {
                Rect wr;
                if (w == null || !ScreenRectOf(w, out wr)) continue;
                r = any ? Union(r, wr) : wr; any = true;
            }
            return any;
        }

        /// <summary>原文の出た割合（0〜1）。Instant は 1、After は出きるまで 0</summary>
        static float RevealProgress(AnimatedTextView view)
        {
            string mode = Reveal.Value;
            if (string.Equals(mode, "Instant", StringComparison.OrdinalIgnoreCase)) return 1f;
            var ws = WordsRef(view);
            if (ws == null || ws.Count == 0) return 1f;
            float max = MaxAlphaRef(view); if (max <= 0f) max = 1f;
            float sum = 0f;
            foreach (var w in ws) if (w != null) sum += Mathf.Clamp01(w.alpha / max);
            float p = sum / ws.Count;
            if (string.Equals(mode, "After", StringComparison.OrdinalIgnoreCase)) return p >= 0.999f ? 1f : 0f;
            return p >= 0.999f ? 1f : p;
        }

        /// <summary>見せる字の数（TMP の maxVisibleCharacters。字の数はタグを除いた長さで数える）</summary>
        static int VisibleCountLen(int plainLen, float prog)
        {
            if (prog >= 1f) return 99999;
            return Mathf.Clamp(Mathf.CeilToInt(plainLen * prog), 0, plainLen);
        }

        // 字幕の折り返しは空白の位置だけで: 空白（半角・全角）・改行で区切った一続きを <nobr> でくくる。
        //   一続きが 1 行の幅（width）より長いときだけ、くくらずに TMP の折り返しに任せる（はみ出さないように）。
        //   字幕は毎フレーム組み直すので、同じ文・幅・大きさ・フォントの結果を覚えて、計算は文が変わったときだけにする
        static readonly Dictionary<string, string> _spaceWrap = new Dictionary<string, string>();
        // 全角の空白は半角の空白より先に折る:
        //   全角の空白（文の切れ目）で折ることを半角の空白より先にする。全角の空白・改行で区切った文が 1 行に入るなら文ごと <nobr> でくくり
        //   （文の中では折らない）、入らない文だけ、その中を半角の空白で区切った一続きごとにくくる（一続きも入らなければくくらない）
        static string SpaceWrap(TMP_Text t, string s, float width)
        {
            string key = s + "\u0001" + Mathf.RoundToInt(width) + "\u0001" + t.fontSize + "\u0001" + (t.font != null ? t.font.name : "");
            string hit;
            if (_spaceWrap.TryGetValue(key, out hit)) return hit;
            if (_spaceWrap.Count > 256) _spaceWrap.Clear();
            var sb = new StringBuilder(s.Length + 64);
            var sent = new StringBuilder();
            bool inTag = false;
            Action flush = () =>
            {
                if (sent.Length == 0) return;
                string raw = sent.ToString();
                string inner = raw.Replace("<nobr>", "").Replace("</nobr>", "");   // ルビの <nobr> は外側でくくるので要らない
                if (t.GetPreferredValues(inner, 100000f, 0).x <= width) sb.Append("<nobr>").Append(inner).Append("</nobr>");
                else sb.Append(HalfWrap(t, raw, width));
                sent.Length = 0;
            };
            foreach (char ch in s)
            {
                if (inTag) { sent.Append(ch); if (ch == '>') inTag = false; continue; }
                if (ch == '<') { inTag = true; sent.Append(ch); continue; }
                if (ch == '　' || ch == '\n') { flush(); sb.Append(ch); continue; }
                sent.Append(ch);
            }
            flush();
            string res = sb.ToString();
            _spaceWrap[key] = res;
            return res;
        }

        // 字幕の折り返しは空白の位置だけで: 半角の空白で区切った一続きを <nobr> でくくる。
        //   一続きが 1 行の幅（width）より長いときだけ、くくらずに TMP の折り返しに任せる（はみ出さないように）
        static string HalfWrap(TMP_Text t, string s, float width)
        {
            var sb = new StringBuilder(s.Length + 32);
            var seg = new StringBuilder();
            bool inTag = false;
            Action flush = () =>
            {
                if (seg.Length == 0) return;
                string raw = seg.ToString();
                string inner = raw.Replace("<nobr>", "").Replace("</nobr>", "");
                if (t.GetPreferredValues(inner, 100000f, 0).x <= width) sb.Append("<nobr>").Append(inner).Append("</nobr>");
                else sb.Append(raw);
                seg.Length = 0;
            };
            foreach (char ch in s)
            {
                if (inTag) { seg.Append(ch); if (ch == '>') inTag = false; continue; }
                if (ch == '<') { inTag = true; seg.Append(ch); continue; }
                if (ch == ' ') { flush(); sb.Append(ch); continue; }
                seg.Append(ch);
            }
            flush();
            return sb.ToString();
        }

        /// <summary>空白（半角・全角）・改行で区切った一続きのうち、いちばん長いものの幅</summary>
        static float LongestSegment(TMP_Text t, string s)
        {
            float max = 0f;
            var seg = new StringBuilder();
            bool inTag = false;
            Action flush = () =>
            {
                if (seg.Length == 0) return;
                float w = t.GetPreferredValues(seg.ToString().Replace("<nobr>", "").Replace("</nobr>", ""), 100000f, 0).x;
                if (w > max) max = w;
                seg.Length = 0;
            };
            foreach (char ch in s)
            {
                if (inTag) { seg.Append(ch); if (ch == '>') inTag = false; continue; }
                if (ch == '<') { inTag = true; seg.Append(ch); continue; }
                if (ch == ' ' || ch == '　' || ch == '\n') { flush(); continue; }
                seg.Append(ch);
            }
            flush();
            return max;
        }

        int LayoutSubtitles()
        {
            float scale = Screen.height / 1080f;
            float size = Mathf.Max(10, Mathf.RoundToInt(FontSize.Value * scale));
            float pad = 8 * scale, gap = Gap.Value * scale;
            if (_side.Count > 64 || _flipped.Count > 64) { _side.Clear(); _flipped.Clear(); }   // 2 つは一緒に消す（Gemini の指摘 12-22）
            bool log = Time.unscaledTime > _nextPosLog;
            if (log) _nextPosLog = Time.unscaledTime + 2f;
            int n = 0;
            int from = Math.Max(0, Active.Count - MaxLines.Value);
            for (int i = from; i < Active.Count; i++)
            {
                var view = Active[i].Key;
                string ja = Active[i].Value;
                Rect src;
                if (!ScreenRectOf(view, out src))
                {
                    if (!_rectErrorLogged) { _rectErrorLogged = true; Logger.LogWarning("英語の文の位置を測れない: " + (view == null ? "null" : view.name)); }
                    continue;
                }
                // 吹き出しの影（_background）は字よりずっと大きく（高さ 432px）、訳が字から離れ、
                //   影が画面の上にはみ出すと訳が下へ飛んでいた → 英語の字（1 語ずつの部品）の四角だけで測る（影は使わない）
                Rect words;
                if (WordsRectOf(view, out words)) src = words;
                bool above = true;
                string why = "字幕";
                var bubble = view.GetComponent<DialogueBubbleView>();
                if (bubble != null)
                {
                    bool kept;
                    if (_side.TryGetValue(view, out kept)) { above = kept; why = "吹き出し・前と同じ側"; }
                    else
                    {
                        Rect tail;
                        if (ScreenRectOf(TailRef(bubble), out tail))
                        {
                            // 線が英語の四角の中心より下にあれば、話し手は下 → 日本語は上
                            above = tail.center.y >= src.center.y;
                            why = above ? "吹き出し・線は下" : "吹き出し・線は上";
                            // 一度下になると次の文でも下のまま: 覚えるのは線から決めた望む側だけ。
                            //   はみ出して反対側へ移した結果は覚えない。新しい文（Setup）のたびに消す（ClearSide）
                            _side[view] = above;
                        }
                    }
                }
                // 叫び（英語が大文字だけ）は別の部品（要素「字幕（叫び）」）に出し、font_tryout でフォント・大きさを選べるように
                bool shout = ShoutViews.Contains(view);
                bool title = QuoteLayoutOf(view) != null;   // 冒頭の詩の画面の中で字幕になるのは題だけ（本文は縦書き）
                var v = title ? GetSub(_titlesUsed++, false, true) : shout ? GetSub(_shoutsUsed++, true) : GetSub(n++);
                if (!v.Box.gameObject.activeSelf) { v.Box.gameObject.SetActive(true); v.HasLayout = false; v.LastX = float.NaN; v.LastVis = -1; v.LastShVis = -1; v.LastGroupAlpha = -1f; }   // 先に出す（要素のフォントが OnEnable で付く）
                var t = v.Text;
                float size0 = size;
                // 字の大きさに要素の倍率を掛ける（font_tryout の「大きさ（倍）」がゲームでも効くように。字幕（日本語）は 1.0）
                size = Mathf.Round(size * ElementFonts.ScaleFor(title ? "HSJ_Overlay/PoemTitle/Box/Text" : shout ? "HSJ_Overlay/Shout/Box/Text" : "HSJ_Overlay/Subtitle/Box/Text"));
                var sh = v.Shadow;
                float wMax = Screen.width * MaxWidth.Value;
                bool needMeasure = !v.HasLayout || v.LastJa != ja || Math.Abs(v.LastSize - size) > 0.01f
                    || Math.Abs(v.LastPad - pad) > 0.01f || Math.Abs(v.LastWMax - wMax) > 0.5f
                    || v.LastFont != t.font || v.LastMat != t.fontSharedMaterial
                    || Math.Abs(v.LastLineSpacing - t.lineSpacing) > 0.001f
                    || Math.Abs(v.LastMarginY - t.margin.y) > 0.01f
                    || (v.LastWrapped && Math.Abs(v.LastSrcW - src.width) > 0.5f);
                if (needMeasure)
                {
                    if (Math.Abs(t.fontSize - size) > 0.01f) t.fontSize = size;
                    if (!t.richText) t.richText = true;
                    if (!t.enableWordWrapping) t.enableWordWrapping = true;
                    if (t.alignment != TextAlignmentOptions.Top) t.alignment = TextAlignmentOptions.Top;
                    if (t.color != Color.white) t.color = Color.white;
                    if (sh.font != t.font) sh.font = t.font;
                    if (sh.fontSharedMaterial != t.fontSharedMaterial) sh.fontSharedMaterial = t.fontSharedMaterial;
                    if (Math.Abs(sh.lineSpacing - t.lineSpacing) > 0.001f) sh.lineSpacing = t.lineSpacing;
                    // 影は <nobr> を使うので richText にする（影の文はタグを外してあるので、ほかの印は入らない）
                    if (Math.Abs(sh.fontSize - size) > 0.01f) sh.fontSize = size;
                    if (!sh.richText) sh.richText = true;
                    if (!sh.enableWordWrapping) sh.enableWordWrapping = true;
                    if (sh.alignment != TextAlignmentOptions.Top) sh.alignment = TextAlignmentOptions.Top;
                    var shCol = new Color(0, 0, 0, 0.9f);
                    if (sh.color != shCol) sh.color = shCol;
                    string shPlain = Tags.Replace(RubyTags.Replace(ja, ""), "");   // 影にはルビを付けない（印を除くとルビが親字の後ろに並ぶため）

                    // 枠の幅は英語の幅ではなく、日本語の訳に要る幅（折り返さないときの幅）で決める。上限を越えたら折り返す
                    // 半端な所で 2 行になるのを避ける: 1 行に収まらないときは、英語の字と同じ幅で折り返す（上限は同じ）
                    float w1 = t.GetPreferredValues(ja, 100000f, 0).x + pad * 2 + 1f;
                    float w = w1 <= wMax ? w1 : Mathf.Min(src.width + pad * 2 + 1f, wMax);
                    // 折り返すときは空白の位置だけで折る（字の途中で折らない）。1 行に収まるときは何もしない
                    string jaShown = ja, shShown = shPlain;
                    bool wrapped = w1 > w;
                    if (wrapped)
                    {
                        // 空白で区切った一続きが英語の幅より長いと、字の途中で折れていた。
                        //   一続きが入る幅まで枠を広げる（上限 wMax まで）
                        float seg = LongestSegment(t, ja) + pad * 2 + 1f;
                        if (seg > w) w = Mathf.Min(seg, wMax);
                        jaShown = SpaceWrap(t, ja, w - pad * 2);
                        shShown = SpaceWrap(t, shPlain, w - pad * 2);
                    }
                    if (t.text != jaShown) t.text = jaShown;
                    if (sh.text != shShown) sh.text = shShown;
                    float h = t.GetPreferredValues(jaShown, w - pad * 2, 0).y + pad * 2;
                    // 2026-12-23 ユーザー指示（案 2）: 箱を字の上下に合わせ、要素の縦のずれ（dy）は箱ごと動かす。
                    //   前は箱の高さ＝GetPreferredValues の高さ＋上下 pad で、dy（margin.y、ElementFonts.ApplyAdj）は字だけを下げたので、
                    //   字と箱の上下の空きがずれた（F11 14:56:27 で上 14・下 7）。正の margin.y は GetPreferredValues の高さにも足される
                    //   （work/decomp_tmp/TMP_Text.cs 4096 行）。行の間（line）が 1 行の高さを変えるかは未確認（12-24 Gemini は変えないと読んだ）。
                    //   ルビ（<voffset>）の字は行の上端（ascender）に入る（同 3824・3827 行の Max）。
                    //   実際に並べた行の上端（1 行目の ascender）〜下端（最後の行の descender）を測り、箱はそれに上下 pad を足した高さにする。
                    //   dy 0・line 0 なら前と同じ（GetPreferredValues の高さも ascender − descender）
                    float topOff = 0f;
                    {
                        var tr0 = t.rectTransform; tr0.anchorMin = tr0.anchorMax = new Vector2(0, 1);
                        Place(tr0, pad, pad, w - pad * 2, Mathf.Max(h - pad * 2, 1f));
                        t.maxVisibleCharacters = 99999; v.LastVis = -1;   // 全部の字で行を測る（下で出す字数に戻す）
                        t.ForceMeshUpdate();
                        var ti = t.textInfo;
                        if (ti != null && ti.lineCount > 0)
                        {
                            float asc = ti.lineInfo[0].ascender, desc = ti.lineInfo[ti.lineCount - 1].descender;
                            if (asc > desc)
                            {
                                topOff = tr0.rect.yMax - asc - t.margin.y;
                                h = (asc - desc) + pad * 2;
                            }
                        }
                    }
                    v.LastTopOff = topOff; v.LastMarginY = t.margin.y; v.LastX = float.NaN;   // 置き直す
                    v.HasLayout = true; v.LastWrapped = wrapped;
                    v.LastJa = ja; v.LastJaShown = jaShown; v.LastShShown = shShown;
                    v.LastJaPlainLen = Tags.Replace(ja, "").Length; v.LastShPlainLen = shPlain.Length;
                    v.LastSize = size; v.LastSrcW = src.width; v.LastPad = pad; v.LastWMax = wMax;
                    v.LastFont = t.font; v.LastMat = t.fontSharedMaterial; v.LastLineSpacing = t.lineSpacing;
                    v.LastW = w; v.LastH = h;
                }
                float wCur = v.LastW, hCur = v.LastH;
                // 原文が出るのに合わせて訳を出す（Sync: 原文の語の不透明さの合計の割合だけ、訳の字を先頭から出す）
                float prog = RevealProgress(view);
                // 冒頭の詩の題（The Pilgrims' Aiding）: 原文は語がほぼ一緒に薄く出るので、訳も 1 字ずつではなく全部の字を原文の濃さで出す。
                //   場面ごと消えるとき（OpeningQuote.Hide の groupAlpha、2 秒）は本文の縦書きと同じく一緒に消す（前は題だけ残った）
                float boxAlpha = 1f;
                var oqLayout = QuoteLayoutOf(view);
                //   12-22 ユーザー指定: 原文が出きるとき（最後の語のフェードイン）に合わせて、訳の全文を一緒にフェードインする
                if (oqLayout != null) { boxAlpha = LastWordProgress(view) * oqLayout.groupAlpha; prog = 1f; }
                if (Math.Abs(v.LastGroupAlpha - boxAlpha) > 0.002f) { v.Group.alpha = boxAlpha; v.LastGroupAlpha = boxAlpha; }
                int vis = VisibleCountLen(v.LastJaPlainLen, prog);
                int shVis = VisibleCountLen(v.LastShPlainLen, prog);
                if (v.LastVis != vis) { t.maxVisibleCharacters = vis; v.LastVis = vis; }
                if (v.LastShVis != shVis) { sh.maxVisibleCharacters = shVis; v.LastShVis = shVis; }
                // 要素の縦のずれ（dy）は箱ごと動かす（12-23）。はみ出しの判定もずらした後の位置で（12-24 Gemini の指摘）
                float yAbove = src.yMin - gap - hCur + v.LastMarginY, yBelow = src.yMax + gap + v.LastMarginY;
                bool want = above, wasFlipped = _flipped.Contains(view);
                float back = wasFlipped ? FlipBackMargin * scale : 0f;   // 反対側へ移している間は、戻すのに余裕を求める
                bool fitsAbove = yAbove >= 0, fitsBelow = yBelow + hCur <= Screen.height;
                // 望む側に余裕があれば望む側。余裕が無くても、反対側がはみ出し望む側には入るなら望む側（英語に重ねないため）
                if (want) above = yAbove >= back || (fitsAbove && !fitsBelow);
                else above = !(Screen.height - (yBelow + hCur) >= back || (fitsBelow && !fitsAbove));
                if (above != want) { if (!wasFlipped) _flipped.Add(view); why += "・はみ出して反対側"; }
                else if (wasFlipped) _flipped.Remove(view);
                float y = above ? yAbove : yBelow;
                float x = Mathf.Clamp(src.center.x - wCur / 2f, 0, Screen.width - wCur);
                y = Mathf.Clamp(y, 0, Screen.height - hCur);
                if (log) Logger.LogInfo($"字幕の位置 [{why}] 英語 {src} → 日本語 {(above ? "上" : "下")} ({x:F0}, {y:F0}, {wCur:F0}, {hCur:F0}) フォント {(t.font != null ? t.font.name : "なし")}");
                if (float.IsNaN(v.LastX) || Math.Abs(v.LastX - x) > 0.25f || Math.Abs(v.LastY - y) > 0.25f
                    || Math.Abs(v.LastBoxW - wCur) > 0.25f || Math.Abs(v.LastBoxH - hCur) > 0.25f || Math.Abs(v.LastScale - scale) > 0.001f)
                {
                    v.Box.pivot = new Vector2(0, 1);
                    v.Box.anchoredPosition = new Vector2(x, -y);
                    v.Box.sizeDelta = new Vector2(wCur, hCur);
                    v.Box.localEulerAngles = Vector3.zero;
                    // 字の上端が箱の上端から pad の所に来るよう、字の四角を上へ（字の四角の中の空き topOff と dy の margin.y の分）ずらす
                    //   影は自分の margin.y で引く（影の部品にも要素が当たり同じずれが入るが、値が違っても字から 2px 下に来るように。12-24 Gemini の指摘）
                    float ty = pad - v.LastTopOff - v.LastMarginY;
                    float tys = pad - v.LastTopOff - sh.margin.y;
                    var tr = t.rectTransform; tr.anchorMin = tr.anchorMax = new Vector2(0, 1); Place(tr, pad, ty, wCur - pad * 2, hCur - pad * 2);
                    var sr = sh.rectTransform; sr.anchorMin = sr.anchorMax = new Vector2(0, 1); Place(sr, pad + 2 * scale, tys + 2 * scale, wCur - pad * 2, hCur - pad * 2);
                    v.LastX = x; v.LastY = y; v.LastBoxW = wCur; v.LastBoxH = hCur; v.LastScale = scale;
                }
                size = size0;
            }
            return n;
        }

        // --- 冒頭の詩（画面右に縦書き・英語の 1 連が出るのと同時にその連の訳を出す）
        static readonly AccessTools.FieldRef<AnimatedTextView, List<SLayout>> WordsRef = AccessTools.FieldRefAccess<AnimatedTextView, List<SLayout>>("_wordLayouts");
        static readonly AccessTools.FieldRef<AnimatedTextView, float> MaxAlphaRef = AccessTools.FieldRefAccess<AnimatedTextView, float>("_maxWordAlpha");
        float _nextPoemLog;

        // 英語の文が冒頭の詩の画面（OpeningQuote）の中にあれば、その画面の SLayout（groupAlpha で場面ごと薄くなる）。無ければ null。
        //   毎フレーム親をたどらないよう、文の部品ごとに覚える（部品は使い回されるが、親は変わらない）
        static readonly Dictionary<AnimatedTextView, SLayout> _quoteLayout = new Dictionary<AnimatedTextView, SLayout>();
        /// <summary>最後の語の濃さ（0〜1）。ゲームは語を順にフェードインするので、これが 1 なら原文が出きっている</summary>
        static float LastWordProgress(AnimatedTextView view)
        {
            var ws = WordsRef(view);
            if (ws == null || ws.Count == 0) return 1f;
            float max = MaxAlphaRef(view); if (max <= 0f) max = 1f;
            for (int i = ws.Count - 1; i >= 0; i--)
                if (ws[i] != null) return Mathf.Clamp01(ws[i].alpha / max);
            return 1f;
        }

        static SLayout QuoteLayoutOf(AnimatedTextView view)
        {
            SLayout l;
            if (_quoteLayout.TryGetValue(view, out l)) return l;
            if (_quoteLayout.Count > 64) _quoteLayout.Clear();
            var oq = view.GetComponentInParent<OpeningQuote>();
            l = oq != null ? oq.GetComponent<SLayout>() : null;
            _quoteLayout[view] = l;
            return l;
        }

        // AnimatedTextView.Setup と同じ分け方（行は \n、語は空白。空の行も 1 語と数える）で、各連の最初の語の番号を出す
        internal static int[] StanzaStarts(string text)
        {
            var starts = new List<int>();
            int idx = 0;
            bool newStanza = true;
            foreach (var line in text.TrimEnd().Split('\n'))
            {
                if (line.Trim().Length == 0) newStanza = true;
                else if (newStanza) { starts.Add(idx); newStanza = false; }
                idx += line.Split(' ').Length;
            }
            return starts.ToArray();
        }

        int LayoutPoems()
        {
            if (Poems.Count == 0) return 0;
            float scale = Screen.height / 1080f;
            float size = Mathf.Max(10, Mathf.RoundToInt(PoemFontSize.Value * scale));
            bool log = Time.unscaledTime > _nextPoemLog;
            if (log) _nextPoemLog = Time.unscaledTime + 2f;
            int n = 0;
            foreach (var p in Poems)
            {
                Rect src;
                if (!ScreenRectOf(p.View, out src)) continue;
                var words = WordsRef(p.View);
                if (words == null || words.Count == 0) continue;
                // 場面ごと消えるとき（OpeningQuote.Hide の groupAlpha）は日本語も一緒に消す
                float group = 1f;
                var oq = p.View.GetComponentInParent<OpeningQuote>();
                if (oq != null) { var ol = oq.GetComponent<SLayout>(); if (ol != null) group = ol.groupAlpha; }

                float cell = size * PoemCharStep.Value, pitch = size * PoemColumnStep.Value, stanzaGap = size * PoemStanzaGap.Value;
                int maxChars = 0, cols = 0;
                foreach (var st in p.JaStanzas) foreach (var l in st) { cols++; maxChars = Mathf.Max(maxChars, l.Length); }
                int nSt = p.JaStanzas.Length;
                float blockW = cols * pitch + Mathf.Max(0, nSt - 1) * stanzaGap;
                float top = src.yMin + PoemTopOffset.Value * scale, bottomLimit = Screen.height - 40 * scale;
                if (top + maxChars * cell > bottomLimit) top = Mathf.Max(20 * scale, bottomLimit - maxChars * cell);
                // 英語の右の空き（英語の右端〜画面の右端）の中央に置く
                float regionL = src.xMax + 30 * scale, regionR = Screen.width - PoemRightMargin.Value * scale;   // 右下の ↵ の印に掛からないように
                float xRight = Mathf.Min(regionR, (regionL + regionR) / 2f + blockW / 2f);
                if (log) Logger.LogInfo($"詩の縦書き 英語 {src} → 右端 x {xRight:F0} 幅 {blockW:F0} 上 {top:F0} 文字 {cell:F0}px 群α {group:F2}");

                float x = xRight - pitch / 2f;   // 1 列目の中心
                for (int s = 0; s < nSt; s++)
                {
                    float a = 0f;
                    if (s < p.StanzaFirstWord.Length && p.StanzaFirstWord[s] < words.Count && words[p.StanzaFirstWord[s]] != null)
                        a = Mathf.Clamp01(words[p.StanzaFirstWord[s]].alpha / Mathf.Max(0.01f, MaxAlphaRef(p.View)));
                    if (a > 0.001f && p.Logged != null && s < p.Logged.Length && !p.Logged[s]) { p.Logged[s] = true; Logger.LogInfo($"詩の連 {s + 1} を出した（本文の表示開始から {Time.unscaledTime - p.T0:F1} 秒）"); }
                    a *= group;
                    foreach (var line in p.JaStanzas[s])
                    {
                        if (a > 0.001f) n = LayoutColumn(line, x, top, cell, size, a, n);
                        x -= pitch;
                    }
                    x -= stanzaGap;
                }
            }
            return n;
        }

        // 句読点・小さい仮名の縦書きの位置:
        //   使っているフォントの字の形の位置を測り、字の中心を「田」の中心について点対称の所へ動かす
        //   （横書きで左下にある「、」は右上へ、下寄りの小さい「っ」は上寄りへ）。どのフォントでも同じ考えで合う
        //   TMP に置き換え: 字の形は TMP のフォントの字の大きさ（glyph metrics）から測る
        const string VerticalMoveChars = "、。，．ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮ";
        const string VerticalRotateChars = "ー－～〜…‥「」『』（）()―—-";
        readonly Dictionary<string, Vector2> _vShift = new Dictionary<string, Vector2>();

        Vector2 VerticalShift(TMP_FontAsset fa, char c, float size)
        {
            if (fa == null) return Vector2.zero;
            string key = fa.GetInstanceID() + "|" + c + "|" + size;
            Vector2 v;
            if (_vShift.TryGetValue(key, out v)) return v;
            v = Vector2.zero;
            string missing;
            fa.TryAddCharacters(c + "田", out missing);
            TMP_Character ci, ri;
            if (fa.characterLookupTable.TryGetValue(c, out ci) && fa.characterLookupTable.TryGetValue('田', out ri) && ci.glyph != null && ri.glyph != null)
            {
                var fi = fa.faceInfo;
                float k = size / fi.pointSize * (fi.scale > 0 ? fi.scale : 1f);
                var cm = ci.glyph.metrics; var rm = ri.glyph.metrics;
                // 中央揃えは字の送り幅の箱を升目の中央に置く → 升目の中心から見たインクの中心 x = 形の中心 - 送り幅/2
                float cx = cm.horizontalBearingX + cm.width / 2f - cm.horizontalAdvance / 2f, rx = rm.horizontalBearingX + rm.width / 2f - rm.horizontalAdvance / 2f;
                float cy = cm.horizontalBearingY - cm.height / 2f, ry = rm.horizontalBearingY - rm.height / 2f;   // 字の線（ベースライン）から上が正
                v = new Vector2(2f * (rx - cx) * k, 2f * (cy - ry) * k);                                          // GUI の座標（下が正）
                Logger.LogInfo($"縦書きの位置 「{c}」 {fa.name} 大きさ {size}: 形 x {cm.horizontalBearingX}+{cm.width} y {cm.horizontalBearingY}-{cm.height} 送り {cm.horizontalAdvance} / 田 x {rm.horizontalBearingX}+{rm.width} y {rm.horizontalBearingY}-{rm.height} 送り {rm.horizontalAdvance} → 右へ {v.x:F1} 下へ {v.y:F1} px");
            }
            else Logger.LogInfo($"縦書きの位置 「{c}」 {fa.name}: 字の形が無いので動かさない（足せなかった字 [{missing}]）");
            _vShift[key] = v;
            return v;
        }

        // 1 列を上から下へ 1 字ずつ置く。句読点・小さい仮名は VerticalShift で動かし、伸ばし棒・括弧・…は 90 度回す
        int LayoutColumn(string line, float cx, float top, float cell, float size, float alpha, int n)
        {
            float y = top;
            float off = 2f * Screen.height / 1080f;
            foreach (char c in line)
            {
                var v = GetChar(n++);
                var t = v.Text;
                var sh = v.Shadow;
                if (!t.gameObject.activeSelf) { t.gameObject.SetActive(true); v.HasCache = false; }   // 先に出す（要素のフォントが OnEnable で付く）
                if (!sh.gameObject.activeSelf) { sh.gameObject.SetActive(true); v.HasCache = false; }
                bool styleChanged = !v.HasCache || v.LastChar != c || v.LastFont != t.font || v.LastMat != t.fontSharedMaterial || Math.Abs(v.LastSize - size) > 0.01f;
                if (styleChanged)
                {
                    string s = c.ToString();
                    if (Math.Abs(t.fontSize - size) > 0.01f) t.fontSize = size;
                    if (t.enableWordWrapping) t.enableWordWrapping = false;
                    if (t.richText) t.richText = false;
                    if (t.alignment != TextAlignmentOptions.Center) t.alignment = TextAlignmentOptions.Center;
                    if (t.text != s) t.text = s;
                    if (sh.font != t.font) sh.font = t.font;
                    if (sh.fontSharedMaterial != t.fontSharedMaterial) sh.fontSharedMaterial = t.fontSharedMaterial;
                    if (Math.Abs(sh.fontSize - size) > 0.01f) sh.fontSize = size;
                    if (sh.enableWordWrapping) sh.enableWordWrapping = false;
                    if (sh.richText) sh.richText = false;
                    if (sh.alignment != TextAlignmentOptions.Center) sh.alignment = TextAlignmentOptions.Center;
                    if (sh.text != s) sh.text = s;
                    v.LastChar = c; v.LastFont = t.font; v.LastMat = t.fontSharedMaterial; v.LastSize = size;
                    v.LastAlpha = -1f; v.LastX = float.NaN;
                }
                if (Math.Abs(v.LastAlpha - alpha) > 0.002f)
                {
                    t.color = new Color(1, 1, 1, alpha);
                    sh.color = new Color(0, 0, 0, 0.9f * alpha);
                    v.LastAlpha = alpha;
                }
                float dx = 0, dy = 0;
                if (VerticalMoveChars.IndexOf(c) >= 0) { var d = VerticalShift(t.font, c, size); dx = d.x; dy = d.y; }
                float rot = VerticalRotateChars.IndexOf(c) >= 0 ? 90f : 0f;
                float x0 = cx - cell / 2f + dx, y0 = y + dy;
                if (float.IsNaN(v.LastX) || Math.Abs(v.LastX - x0) > 0.25f || Math.Abs(v.LastY - y0) > 0.25f
                    || Math.Abs(v.LastCell - cell) > 0.25f || Math.Abs(v.LastRot - rot) > 0.1f || Math.Abs(v.LastOff - off) > 0.1f)
                {
                    Place(t.rectTransform, x0, y0, cell, cell, rot);
                    Place(sh.rectTransform, x0 + off, y0 + off, cell, cell, rot);
                    v.LastX = x0; v.LastY = y0; v.LastCell = cell; v.LastRot = rot; v.LastOff = off;
                }
                v.HasCache = true;
                y += cell;
            }
            return n;
        }
    }

    static class Patches
    {
        [HarmonyPatch(typeof(AnimatedTextView), nameof(AnimatedTextView.Setup))]
        [HarmonyPrefix]
        static void SetupPrefix(AnimatedTextView __instance, ref string text, AnimatedTextViewSettings ____settings, out float __state)
        {
            __state = -1f;
            try
            {
                string ja, key;
                // 疲れ・寒さで崩れたモイラの台詞なら、崩す前の文で引いて、訳も同じ決まりで崩す
                var ex = Exhaust.Find(text);
                SeenTexts.Record(__instance, ex != null ? ex.Line : text);   // 画面の英文を記録
                bool found = ex != null ? Plugin.Lookup(ex.Line, out key, out ja) : Plugin.Lookup(text, out key, out ja);
                // 話し手ごとの訳（巨人の Why? など）があれば、英文だけの訳より先に使う
                string sja = Plugin.SpeakerJa(__instance, ex != null ? ex.Line : text);
                if (sja != null)
                {
                    if (!found) key = Plugin.K(Plugin.Norm(ex != null ? ex.Line : text));
                    ja = sja; found = true;
                    if (Plugin.Logged.Add("spk:" + __instance.name)) Plugin.I.Info("話し手ごとの訳を使った: " + __instance.name + " → " + sja);
                }
                // 音声ごとの訳（voice_ja.tsv）があれば、英文の辞書の訳より先に使う（Voices.cs）
                string audio, vja = Voices.JaFor(ex != null ? ex.Line : text, out audio);
                if (vja != null)
                {
                    ja = vja; found = true;
                    if (Plugin.Logged.Add("voice:" + audio)) Plugin.I.Info("音声ごとの訳を使った: " + audio + " → " + vja);
                }
                bool named = false;   // ムービーの字幕の「MOIRA: 」付き（訳に名前を付けたので話者名は足さない）
                if (!found && ex == null) found = named = Plugin.LookupNamePrefixed(text, out key, out ja);
                // 未訳の文が日本語用フォントで出る件: 使い回しの部品が前の文で付けた印
                //   （置き換えた・字幕・詩・叫び）を、訳があるかを調べる前に消す。前は訳が無いと消さずに戻り、前の「置き換えた」が残っていた
                Plugin.Active.RemoveAll(kv => kv.Key == __instance);
                Plugin.Poems.RemoveAll(p => p.View == __instance);
                Plugin.ReplacedViews.Remove(__instance);
                Plugin.ShoutViews.Remove(__instance);
                if (!found)
                {
                    Plugin.I.LogMissing(ex != null ? ex.Line : text);
                    // 確認用の設定で、訳の無い字幕・吹き出しを赤く
                    if (ElementFonts.MarkUntranslated.Value && !string.IsNullOrEmpty(text) && !text.StartsWith(ElementFonts.MarkOpen))
                        text = ElementFonts.MarkOpen + text + ElementFonts.MarkClose;
                    return;
                }
                if (ex != null) ja = Exhaust.Apply(ja, ex);
                ja = Plugin.Ruby(Plugin.ItalicMarks(ja));   // ルビと、訳の斜体の印 _ことば_ を <i> に（訳の決まり.md「斜体の印は訳にも残す」）
                if (!named) ja = Plugin.WithSpeaker(key, ja, ex != null ? ex.Line : text, __instance);   // 話者名
                string mode = Plugin.ModeNow;
                // F11 で原文を撮っている間: 字幕・詩の登録だけは撮る前の方式で行う（描画は撮り終えるまで止まる）。
                //   文を書き換える置き換え（通知など）は、原文の写真に日本語が写るのでしない（英語のまま。保留事項）
                bool shotHold = mode == "Off" && Plugin.ShotMode != null;
                if (shotHold) mode = Plugin.ShotMode;
                // 冒頭の詩の本文（連が空行で分かれている）: 縦書き・連ごと（横の字幕を置き換え）
                if (mode != "Off" && mode != "Replace" && ja.Contains("\n\n") && __instance.GetComponentInParent<OpeningQuote>() != null)
                {
                    var st = ja.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
                    var jaSt = new string[st.Length][];
                    for (int i = 0; i < st.Length; i++) jaSt[i] = st[i].Split('\n');
                    Plugin.Poems.Add(new Plugin.Poem { View = __instance, StanzaFirstWord = Plugin.StanzaStarts(text), JaStanzas = jaSt, Logged = new bool[jaSt.Length], T0 = Time.unscaledTime });
                    Plugin.I.Info($"詩（縦書き）: 連 {jaSt.Length}、英語の連の最初の語 {string.Join(",", Array.ConvertAll(Plugin.StanzaStarts(text), x => x.ToString()))}");
                    return;
                }
                if (mode == "Auto")
                    mode = (__instance.GetComponentInParent<Notification>() != null || __instance.GetComponentInParent<SettingControl>() != null) ? "Replace" : "Subtitle";
                // 英語が大文字だけの文は叫んでいるので、字幕も少し大きく
                bool hasUpper = false, hasLower = false;
                foreach (char ch in ex != null ? ex.Line : text) { if (char.IsUpper(ch)) hasUpper = true; else if (char.IsLower(ch)) hasLower = true; }
                if (hasUpper && !hasLower) Plugin.ShoutViews.Add(__instance); else Plugin.ShoutViews.Remove(__instance);
                if (mode == "Subtitle")
                {
                    Plugin.Active.Add(new KeyValuePair<AnimatedTextView, string>(__instance, ja));
                    Plugin.I.Info((shotHold ? "字幕（F11 の撮影中に登録）: " : "字幕: ") + ja.Replace("\n", " / "));
                }
                else if (mode == "Replace" && !shotHold && ____settings != null)
                {
                    // 山の通知のゲール語名は「原文のアルファベット／カタカナ」の 2 段（日本語名は上の行の文）
                    bool inNote = __instance.GetComponentInParent<Notification>() != null;
                    text = __instance.name == "GaelicAnimated" && inNote
                        ? Plugin.GaelicWithKana(text, ja, ____settings.maxWidth)
                        : inNote ? Plugin.NotifyWrap(ja, Plugin.NoteWidth(__instance, ____settings.maxWidth), ElementFonts.ScaleFor(ElementFonts.MatchPath(__instance.transform) + "/WordProto(Clone)"))
                        : Plugin.Chunk(ja);
                    Plugin.ReplacedViews.Add(__instance);   // 日本語に置き換えた文（この字だけ日本語用のフォントにする）
                    __state = ____settings.spaceWidth;
                    ____settings.spaceWidth = 0f;
                }
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa: " + e); }
        }

        [HarmonyPatch(typeof(AnimatedTextView), nameof(AnimatedTextView.Setup))]
        [HarmonyPostfix]
        static void SetupPostfix(AnimatedTextView __instance, AnimatedTextViewSettings ____settings, float __state)
        {
            if (__state >= 0f && ____settings != null) ____settings.spaceWidth = __state;
            Plugin.ClearSide(__instance);   // 吹き出しの部品が使い回されても、新しい文では訳の側を決め直す
            // 使い回しの字（OnEnable を通らないもの）にも、置き換えたかどうかに合わせたフォントをすぐ当てる
            try { foreach (var t in __instance.GetComponentsInChildren<TMPro.TMP_Text>(true)) ElementFonts.Apply(t); }
            catch (Exception e) { Debug.LogError("HighlandSongJa: " + e); }
        }

        [HarmonyPatch(typeof(AnimatedTextView), nameof(AnimatedTextView.CompleteAndReset))]
        [HarmonyPrefix]
        static void ResetPrefix(AnimatedTextView __instance)
        {
            Plugin.ReplacedViews.Remove(__instance);
            Plugin.ShoutViews.Remove(__instance);
            Plugin.Active.RemoveAll(kv => kv.Key == __instance);
            Plugin.Poems.RemoveAll(p => p.View == __instance);
        }
    }
}
