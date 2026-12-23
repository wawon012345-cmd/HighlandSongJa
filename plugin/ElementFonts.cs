// ゲームの字（TextMeshPro）を要素ごとに別のフォントにする
//   設定ファイル: BepInEx\plugins\HighlandSongJa\fonts\フォント.json（font_tryout アプリで書く。F9 で読み直し）
//     fonts:    フォントの名前 → ファイル（絶対の場所は Windows のフォント、名前だけは fonts フォルダに同梱したもの）と書体番号
//     elements: 要素の名前・部品の場所に当てる正規表現（上から順に最初に当たったもの）・
//               os（OS にそのフォントがあるときに使う）・bundled（無いときに使う同梱のフォント）・scale（大きさの倍率）
//               os も bundled も空、または両方ファイルが無ければ、その要素はゲームのフォントのまま
//   フォントの作り方: 中身の無い Font を作り、TMP が読むときだけファイルと書体番号から読む
//   付け替える時: 字の部品が表示されたとき（TextMeshProUGUI.OnEnable の後）と、1 秒ごとの見回り（ゲームが付け直したとき用）
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace HighlandSongJa
{
    static class ElementFonts
    {
        // 原文のフォントも使えるように: game はゲームの中のフォント（TMP_FontAsset）の名前。ファイルの代わりに名前で探す
        // quote は “ ” ‘ ’ の外側の空きを詰める量（字の大きさが単位。0 で詰めない）
        // atlas は字の画像の縦横（px。0 は 4096）。2026-12-22 ユーザー了承: 実際に使う字の数に合わせて小さくし、メモリと字を足すときの重さを減らす
        [Serializable] public class FontDef { public string name; public string file; public int index; public string game; public float quote; public int atlas; }
        // 要素ごとに 位置のずれ（dx・dy。字の大きさが単位、右・下が正）・行の間（line）・字の間（char。どちらも字の大きさの 1/100）
        [Serializable] public class ElementDef { public string name; public string match; public string os; public string bundled; public float scale = 1f; public float fitMin; public bool noWrap;
                                                 public float dx, dy, line, charSp, rot;
            public float maxWidth;   // チュートリアルの幅を合わせる: 字の枠の幅の上限（0＝ゲームのまま）。今はチュートリアルだけが使う
            public bool zenDigits;   // ベルテイン祭の帯の「あと5日」の半角が見栄えが悪い: 日本語の文の 0〜9 を全角にする（タグの中は除く）
            public bool jaPart;      // 英日の会話の選択肢の日本語の部分だけに当たる要素（部品には当てない。Choices が JaPartTag で読む）
            public string bold = "";   // 太字（""＝ゲームのまま／"on"／"off"）
                                                 // 英字（アルファベット）のフォント。
                                                 //   ""＝使わない／"@orig"＝部品の元のゲームのフォント（前の jaOnly と同じ）／fonts の名前（ファイルかゲームのフォント）
                                                 public string en; }
        [Serializable] public class Settings { public FontDef[] fonts; public ElementDef[] elements; }

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> MarkUntranslated;   // 未訳を赤く出す確認用の設定
        internal const string MarkOpen = "<color=#FF3B3B>", MarkClose = "</color>";
        static readonly Dictionary<TMP_Text, Color> MarkedColor = new Dictionary<TMP_Text, Color>();

        /// <summary>画面の文字（XUnity が訳す部品）で訳の無い英文を赤くする。字幕・吹き出し・選択肢は呼ぶ側（Patches・Choices）が字に色の印を付ける</summary>
        static void MarkCheck(TMP_Text c, string text)
        {
            if (c.GetComponentInParent<AnimatedTextView>() != null || c.GetComponentInParent<ChoicesWidgetChoice>() != null) return;
            bool en = text != null && !text.StartsWith(MarkOpen) && ShownAsEnglish(text);
            Color o;
            if (en)
            {
                if (!MarkedColor.ContainsKey(c)) MarkedColor[c] = c.color;
                c.color = new Color(1f, 0.23f, 0.23f, c.color.a);
            }
            else if (MarkedColor.TryGetValue(c, out o)) { c.color = o; MarkedColor.Remove(c); }
        }
        static string _dir, _json;
        static Settings _set;
        static Regex[] _match;
        static TMP_FontAsset[] _asset;           // 要素ごとに使うフォント（null はゲームのまま）
        static string[] _which;                  // ログ用: 「名前（OS）」「名前（同梱）」
        static string[] _gameMain;               // 主のフォントが原文のフォント（ゲームの中のフォント）のときの名前（まだ読み込まれていなければ付け替えのときに探す）
        static readonly Dictionary<string, TMP_FontAsset> Made = new Dictionary<string, TMP_FontAsset>();
        static readonly Dictionary<Font, KeyValuePair<string, int>> FileFonts = new Dictionary<Font, KeyValuePair<string, int>>();
        static readonly Dictionary<int, int> ElementOf = new Dictionary<int, int>();       // 部品 → 要素（-1 は当たり無し）
        static readonly Dictionary<int, float> OrigSize = new Dictionary<int, float>();
        static readonly HashSet<int> LoggedElement = new HashSet<int>();
        static readonly HashSet<int> FitDone = new HashSet<int>();
        static bool _patched;

        static void Log(string s) { Plugin.I.Info("要素のフォント: " + s); }

        internal static void Bind(ConfigFile cfg, string pluginDir)
        {
            Enabled = cfg.Bind("ElementFonts", "Enabled", true, "要素ごとのフォント（fonts\\フォント.json）を使う");
            MarkUntranslated = cfg.Bind("Review", "MarkUntranslated", false, "確認用: 訳の無い英文を赤い字で出す（字幕・吹き出し・選択肢はこのプラグインの辞書に無いとき、画面の文字は XUnity の表に無いとき）。人の名前・ゲール語名など、わざと英語のままの字も赤くなる");
            _dir = Path.Combine(pluginDir, "fonts");
            _json = Path.Combine(_dir, "フォント.json");
        }

        internal static void Patch(Harmony h)
        {
            if (_patched) return;
            var t = typeof(FontEngine);
            h.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font), typeof(int) }), new HarmonyMethod(typeof(ElementFonts), nameof(LoadPrefix2)));
            h.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font) }), new HarmonyMethod(typeof(ElementFonts), nameof(LoadPrefix1)));
            h.Patch(AccessTools.Method(t, "LoadFontFace", new[] { typeof(Font), typeof(int), typeof(int) }), new HarmonyMethod(typeof(ElementFonts), nameof(LoadPrefix3)));
            h.Patch(AccessTools.Method(typeof(TextMeshProUGUI), "OnEnable"), postfix: new HarmonyMethod(typeof(ElementFonts), nameof(OnEnablePostfix)));
            h.Patch(AccessTools.Method(typeof(TextMeshPro), "OnEnable"), postfix: new HarmonyMethod(typeof(ElementFonts), nameof(OnEnable3DPostfix)));
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);   // 英語のまま出る文は原本のフォントに
            var addChar = AccessTools.Method(typeof(TMP_FontAsset), "TryAddCharacterInternal", new[] { typeof(uint), typeof(TMP_Character).MakeByRefType() });
            if (addChar != null) h.Patch(addChar, postfix: new HarmonyMethod(typeof(ElementFonts), nameof(AddCharPostfix)));
            else Log("TryAddCharacterInternal が無いので、字を足せなかったときのログは出ない");
            h.Patch(AccessTools.PropertySetter(typeof(TMP_Text), "fontSharedMaterial"), prefix: new HarmonyMethod(typeof(ElementFonts), nameof(SetSharedMaterialPrefix)));
            // 日記の発見は、ゲームが英語の文をそのまま
            //   GetPreferredValues に渡して項目の高さを決める（JournalController.CalculateLayout_Discoveries）。XUnity が訳すのは表示する字だけなので、
            //   高さが英語の行数になり日本語がはみ出して重なる。測る文を XUnity の訳（表示と同じ TryTranslate）に置き換えてから測る
            foreach (var m in typeof(TMP_Text).GetMethods())
                if (m.Name == "GetPreferredValues" && m.DeclaringType == typeof(TMP_Text) && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(string))
                    h.Patch(m, prefix: new HarmonyMethod(typeof(ElementFonts), nameof(MeasurePrefix)));
            _patched = true;
        }

        static bool LoadPrefix2(Font font, int pointSize, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            using var _prof = Prof.S("フォントのファイルを開く");
            __result = FontEngine.LoadFontFace(f.Key, pointSize, f.Value); return false;
        }
        static bool LoadPrefix1(Font font, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            using var _prof = Prof.S("フォントのファイルを開く");
            __result = FontEngine.LoadFontFace(f.Key, 90, f.Value); return false;
        }
        static bool LoadPrefix3(Font font, int pointSize, int faceIndex, ref FontEngineError __result)
        {
            KeyValuePair<string, int> f;
            if (font == null || !FileFonts.TryGetValue(font, out f)) return true;
            using var _prof = Prof.S("フォントのファイルを開く");
            __result = FontEngine.LoadFontFace(f.Key, pointSize, f.Value); return false;
        }

        // フォント.json を読み、要素ごとに使うフォントを決める（F9 でも呼ぶ）
        internal static void Load()
        {
            _loadGen++;   // 走っている先入れは次のフレームで止まる（F9 で読み直したら新しい設定で入れ直す）
            ElementOf.Clear(); LoggedElement.Clear();   // AdjBase・OrigFontOf は残す（F9 で読み直しても二重に足さない）
            LastApplied.Clear();   // 設定が変わったので、同じ文でも当て直す
            _set = null; _asset = null;
            if (!Enabled.Value) { Log("切"); return; }
            if (!File.Exists(_json)) { Log("設定が無い " + _json); return; }
            try { _set = Parse(File.ReadAllText(_json, Encoding.UTF8)); }
            catch (Exception e) { Log("設定を読めない " + e.Message); return; }
            if (_set == null || _set.elements == null) { Log("設定に elements が無い"); _set = null; return; }
            int n = _set.elements.Length;
            _match = new Regex[n]; _asset = new TMP_FontAsset[n]; _which = new string[n]; _gameMain = new string[n];
            for (int i = 0; i < n; i++)
            {
                var e = _set.elements[i];
                try { _match[i] = new Regex(e.match ?? "$^"); } catch (Exception x) { Log($"{e.name}: 場所の式が誤り {x.Message}"); _match[i] = new Regex("$^"); }
                string file;
                var fd = Find(e.os);
                _gameMain[i] = null;
                if (fd != null && !string.IsNullOrEmpty(fd.game)) { _gameMain[i] = fd.game; _asset[i] = FindGame(fd.game); _which[i] = fd.name + "（原文のフォント）"; }
                else if (fd != null && (file = OsFile(fd)) != null) { _asset[i] = Make(fd, file); _which[i] = fd.name + "（OS）"; }
                else if ((fd = Find(e.bundled)) != null && (file = BundledFile(fd)) != null) { _asset[i] = Make(fd, file); _which[i] = fd.name + "（同梱）"; }
                else _which[i] = "ゲームのまま";
                if (_asset[i] == null && _gameMain[i] == null) _which[i] = "ゲームのまま";
                Log($"{e.name}: {_which[i]}" + (!string.IsNullOrEmpty(e.en) ? $"（英字は {(e.en == "@orig" ? "元のゲームのフォント" : e.en)}）" : "") + $" 倍率 {e.scale}" + (e.fitMin > 0 ? $" 入らないときは {e.fitMin} まで縮める" : "")
                    + (HasAdj(e) ? $" ずれ 横 {e.dx} 縦 {e.dy} 字、行の間 +{e.line}、字の間 +{e.charSp}、傾き +{e.rot}°" : ""));
            }
            // 訳の中で <font="HSJ <名前>"> と書けるようにする（OS にあればそれ、無ければ fonts フォルダの同梱のもの）
            //   2026-12-22 ユーザー了承: 前は fonts のフォントを全部その場で作って登録していたため、どこにも使わない Klee One（教科書体の代わり）の
            //   字の画像まで作られていた。要素で作ったものだけ登録し、ほかはタグで名指しされたとき（TMP_Text.OnFontAssetRequest）に作る
            var tags = new List<string>(); var later = new List<string>();
            TagFonts.Clear();
            foreach (var fd in _set.fonts ?? new FontDef[0])
            {
                if (!string.IsNullOrEmpty(fd.game)) continue;
                string file = OsFile(fd);
                if (file == null && !string.IsNullOrEmpty(fd.file))
                {
                    var p = Path.Combine(_dir, Path.GetFileName(fd.file));
                    if (File.Exists(p)) file = p;
                }
                if (file == null) continue;
                TMP_FontAsset fa;
                if (Made.TryGetValue(file + "|" + fd.index, out fa) && fa != null) { MaterialReferenceManager.AddFontAsset(fa); tags.Add(fa.name); }
                else { TagFonts["HSJ " + fd.name] = new KeyValuePair<FontDef, string>(fd, file); later.Add("HSJ " + fd.name); }
            }
            if (!_tagHooked) { TMP_Text.OnFontAssetRequest += OnFontAssetRequest; _tagHooked = true; }
            Log("訳の <font> で使える名前: " + string.Join(" / ", tags.ToArray()) + (later.Count > 0 ? "（名指しされたときに作る: " + string.Join(" / ", later.ToArray()) + "）" : ""));
            Rescan();
            Runner.Co(PreloadJournal(_loadGen));
        }

        // 日記を初めて開いたとき・初めての見出しに入ったときの止まりを減らす: 日記の要素のフォントに、画面の訳で使う日本語の字を先に入れておく。
        //   字の形を作る処理は 1 字 0.7ms ほどで、初めて開いた瞬間に 300 字以上がまとまっていた。
        //   2026-12-22 ユーザー了承: 起動直後・調整画面の後（ヘッドホン〜詩）で FPS が 13〜53 に落ちていたため、
        //   タイトル画面が出て操作を受け付けるようになってから（TitleScreen.allowInput。1 秒のフェードインの後）始める。
        //   2026-12-22 夜 ユーザー了承: 「タイトルで何もしていない間だけ」にする（前の「タイトルが一度出たら最後まで」を置き換え）。
        //   進めるのは タイトル画面が操作を受け付けていて（allowInput）・設定画面が出ておらず・最後の入力から PreloadIdleSec 経ったフレームだけ。
        //   タイトルを抜けたら止め、またタイトルに戻ったら続きから。間に合わなかった字は今まで通りその場で入る。
        //   1 フレームに PreloadBudgetMs まで。1 回の追加にかかる時間の平均を覚え、その 1.5 倍が残りの時間に収まらないときは次のフレームへ回す。
        const double PreloadBudgetMs = 4;
        const float PreloadIdleSec = 1f;
        //   2026-12-22 夜: 前は「走っている印 _preloading」で二重に始めないようにしていたが、F9 で読み直すと古い設定のまま続き、新しい設定では入らなかった。
        //   読み直すたびに増える番号に置き換え、自分の番号でなくなった先入れは抜ける
        static int _loadGen;
        static float _lastInput;
        static Vector3 _lastMouse;

        /// <summary>タイトル画面で何もしていない（先入れを進めてよい）フレームか。入力があった時刻もここで覚える</summary>
        static bool TitleIdle()
        {
            float now = Time.realtimeSinceStartup;
            bool input = false;
            try
            {
                var mp = Input.mousePosition;
                if (Input.anyKey || (mp - _lastMouse).sqrMagnitude > 4f || Input.mouseScrollDelta.sqrMagnitude > 0f) input = true;   // ホイールも操作に数える
                _lastMouse = mp;
                if (MonoSingleton<GameInput>.isInstantiated
                    && (GameInput.move2d.sqrMagnitude > 0.04f || GameInput.selectUp || GameInput.selectDown || GameInput.selectLeft || GameInput.selectRight
                        || GameInput.selectMenuitemHeld || GameInput.rawBackWasPressed || GameInput.jumpHeld))
                    input = true;
            }
            catch { }
            if (input) _lastInput = now;
            var ts = MonoSingleton<TitleScreen>.isInstantiated ? MonoSingleton<TitleScreen>.instance : null;
            if (ts == null || !ts.allowInput) return false;
            if (MonoSingleton<SettingsScreen>.isInstantiated && MonoSingleton<SettingsScreen>.instance.visible) return false;
            return now - _lastInput >= PreloadIdleSec;
        }

        static IEnumerator PreloadJournal(int gen)
        {
            yield return null;
            float tw = Time.realtimeSinceStartup;
            _lastInput = tw;
            while (!TitleIdle()) { if (gen != _loadGen) yield break; yield return null; }
            if (gen != _loadGen) yield break;
            Log($"日記の字を先に入れる: タイトル画面で何もしていない状態を待った {Time.realtimeSinceStartup - tw:F1} 秒（起動から {Time.realtimeSinceStartup:F0} 秒）");
            var fonts = new List<TMP_FontAsset>();
            string chars = "";
            try
            {
                var tables = new HashSet<object>();   // 字の表を共有するフォントは 1 回だけ
                for (int i = 0; _set != null && i < _set.elements.Length; i++)
                {
                    KeyValuePair<FontDef, string> src;
                    // 2026-12-22 ユーザー了承: 画面の訳の字を全部（約 820 種）入れるので、字の画像が 4096 の書体だけ（今は Yomogi＝日記の本文・タブ）。
                    //   小さくした書体（851 手書き雑＝見出し・全般、教科書体＝ページ番号など）に入れると入りきらず、要る字が出なくなる
                    if (_set.elements[i].name.StartsWith("日記", StringComparison.Ordinal) && _asset[i] != null && OurAssets.Contains(_asset[i])
                        && BaseOf.TryGetValue(_asset[i], out src) && AtlasSize(src.Key) >= 4096 && tables.Add(_asset[i].characterLookupTable))
                        fonts.Add(_asset[i]);
                }
                // 手元では HighlandUI.txt、配る版では ui_hash.tsv（どちらも訳は日本語のまま入っている）
                var set = new HashSet<char>();
                foreach (var p in new[] { Path.Combine(BepInEx.Paths.BepInExRootPath, @"Translation\ja\Text\HighlandUI.txt"), Path.Combine(Path.GetDirectoryName(_dir), "ui_hash.tsv") })
                    if (File.Exists(p))
                        foreach (var line in File.ReadAllLines(p, Encoding.UTF8))
                            if (!line.StartsWith("//", StringComparison.Ordinal))
                                foreach (char c in line)
                                    // 12-22 夜: 記号（… — ’ “ ” → ① ○ ✓ など）も入れる。フォントに無い字は TryAddCharacters が飛ばすだけ
                                    if (c >= '\u3000' && c <= '\u9FFF' || c >= '\uFF01' && c <= '\uFF5E'
                                        || c >= '\u2010' && c <= '\u2027' || c >= '\u2190' && c <= '\u21FF' || c >= '\u2460' && c <= '\u27BF') set.Add(c);
                var a = new char[set.Count]; set.CopyTo(a); Array.Sort(a); chars = new string(a);
            }
            catch (Exception e) { Log("日記の字を先に入れる準備で失敗 " + e.Message); }
            var sw = new System.Diagnostics.Stopwatch(); double busy = 0, worst = 0; int added = 0;
            float t0 = Time.realtimeSinceStartup;
            const int step = 2;
            var one = new System.Diagnostics.Stopwatch(); double oneMax = 0, oneSum = 0; int calls = 0;
            int paused = 0; float pausedSec = 0;
            foreach (var fa in fonts)
                for (int i = 0; i < chars.Length;)
                {
                    if (gen != _loadGen) { Log("日記の字の先入れ: 設定を読み直したので止めた（新しい設定で入れ直す）"); yield break; }
                    if (fa == null) break;
                    // タイトルで何もしていない間だけ進める（調整画面・ゲーム中・メニュー操作中は待つ）
                    if (!TitleIdle())
                    {
                        float tp = Time.realtimeSinceStartup;
                        while (!TitleIdle()) { if (gen != _loadGen) yield break; yield return null; }
                        paused++; pausedSec += Time.realtimeSinceStartup - tp;
                    }
                    sw.Restart();
                    bool first = true;
                    using (Prof.S("ElementFonts.日記の字を先に入れる"))
                        // 1 回目は必ず行う。2 回目からは、これまでの 1 回の平均の 1.5 倍が残りの時間に収まるときだけ
                        //   12-22 夜: 前は「これまでの最長」で決めていた。最長は一度大きくなると下がらず、ほぼ毎フレーム 2 字で止まっていた（6.1 秒・803 字）
                        while (i < chars.Length && (first || sw.Elapsed.TotalMilliseconds + 1.5 * oneSum / calls <= PreloadBudgetMs))
                        {
                            first = false;
                            var part = chars.Substring(i, Math.Min(step, chars.Length - i)); i += step;
                            string missing;
                            int before = fa.characterLookupTable.Count;
                            one.Restart();
                            try { fa.TryAddCharacters(part, out missing); } catch (Exception e) { Log($"{fa.name}: 字を先に入れられない {e.Message}"); i = chars.Length; }
                            double ms = one.Elapsed.TotalMilliseconds;
                            oneMax = Math.Max(oneMax, ms); oneSum += ms; calls++;
                            added += fa.characterLookupTable.Count - before;
                        }
                    busy += sw.Elapsed.TotalMilliseconds; worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
                    yield return null;
                }
            Log($"日記の字を先に入れた: 字 {chars.Length} 種 × フォント {fonts.Count}、足した字 {added}（処理 {busy:F0}ms、1 フレームで最長 {worst:F1}ms、1 回（{step} 字）の最長 {oneMax:F1}ms・{calls} 回、終わるまで {Time.realtimeSinceStartup - t0:F1} 秒（うち操作・タイトルの外で待った {paused} 回 {pausedSec:F1} 秒）、起動から {Time.realtimeSinceStartup:F0} 秒）、1 回の平均 {(calls > 0 ? oneSum / calls : 0):F2}ms");
        }

        // フォント.json を読む（JsonUtility では elements を読めなかったので、小さな読み取りに置き換え）
        static Settings Parse(string text)
        {
            int i = 0;
            var root = Json(text, ref i) as Dictionary<string, object>;
            if (root == null) return null;
            var s = new Settings();
            var fl = new List<FontDef>();
            object o;
            if (root.TryGetValue("fonts", out o) && o is List<object>)
                foreach (var x in (List<object>)o)
                {
                    var d = x as Dictionary<string, object>; if (d == null) continue;
                    fl.Add(new FontDef { name = Str(d, "name"), file = Str(d, "file"), index = (int)Num(d, "index", 0), game = Str(d, "game"), quote = (float)Num(d, "quote", 0), atlas = (int)Num(d, "atlas", 0) });
                }
            var el = new List<ElementDef>();
            if (root.TryGetValue("elements", out o) && o is List<object>)
                foreach (var x in (List<object>)o)
                {
                    var d = x as Dictionary<string, object>; if (d == null) continue;
                    el.Add(new ElementDef { name = Str(d, "name"), match = Str(d, "match"), os = Str(d, "os"), bundled = Str(d, "bundled"), scale = (float)Num(d, "scale", 1), fitMin = (float)Num(d, "fitMin", 0),
                                            dx = (float)Num(d, "dx", 0), dy = (float)Num(d, "dy", 0), line = (float)Num(d, "line", 0), charSp = (float)Num(d, "char", 0), rot = (float)Num(d, "rot", 0),
                                            // 古いフォント.json の jaOnly: true は en = "@orig" と読み替える（アプリは保存のとき en に書き直す）
                                            en = Str(d, "en") != "" ? Str(d, "en") : (d.TryGetValue("jaOnly", out o) && o is bool && (bool)o ? "@orig" : ""), bold = Str(d, "bold"),
                                            noWrap = d.TryGetValue("noWrap", out o) && o is bool && (bool)o, maxWidth = (float)Num(d, "maxWidth", 0),
                                            jaPart = d.TryGetValue("jaPart", out o) && o is bool && (bool)o,
                                            zenDigits = d.TryGetValue("zenDigits", out o) && o is bool && (bool)o });
                }
            s.fonts = fl.ToArray(); s.elements = el.ToArray();
            // ゲール語名の出し方（GaelicName.cs）。節が無ければ game（今まで通り）
            var g = root.TryGetValue("gaelic", out o) ? o as Dictionary<string, object> : null;
            // font（アームドレモン）が OS に無ければ bundled（同梱の瀬戸フォント）を使う。アームドレモンは同梱しない
            string gFont = g != null ? Str(g, "font") : "";
            if (g != null && !string.IsNullOrEmpty(Str(g, "bundled")))
            {
                FontDef gfd = Array.Find(s.fonts, f => f.name == gFont);
                if (gfd == null || (string.IsNullOrEmpty(gfd.game) && OsFile(gfd) == null)) gFont = Str(g, "bundled");
                Log($"ゲール語のカタカナ: {gFont}");
            }
            if (g != null)
                GaelicName.Configure(Str(g, "mode"), gFont,Num(g, "ratio", 0.7), Num(g, "spacing", 0), Num(g, "size", 100),
                                     !(g.TryGetValue("dropPeriod", out o) && o is bool && !(bool)o),
                                     Num(g, "rubySize", 50), Num(g, "rubyDx", 0), Num(g, "rubyDy", 0.75), Num(g, "rubyDescDy", 0), Num(g, "noteKana", 75));
            else GaelicName.Configure("game", "", 0.7, 0, 100, true, 50, 0, 0.75);
            // ヘッドホンの画面の調整値の行（LatencyNote.cs）。節が無ければ 間 0.6・大きさ 80%
            var lt = root.TryGetValue("latency", out o) ? o as Dictionary<string, object> : null;
            LatencyNote.Configure(lt != null ? Num(lt, "gap", 0.6) : 0.6, lt != null ? Num(lt, "size", 80) : 80);
            return s;
        }
        static string Str(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is string ? (string)o : ""; }
        static double Num(Dictionary<string, object> d, string k, double def) { object o; return d.TryGetValue(k, out o) && o is double ? (double)o : def; }

        static void Ws(string t, ref int i) { while (i < t.Length && (char.IsWhiteSpace(t[i]) || t[i] == '﻿')) i++; }
        static object Json(string t, ref int i)
        {
            Ws(t, ref i);
            if (i >= t.Length) throw new FormatException("JSON が途中で終わっている");
            char c = t[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++; Ws(t, ref i);
                if (t[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(t, ref i); var k = (string)Json(t, ref i); Ws(t, ref i);
                    if (t[i] != ':') throw new FormatException(i + " 文字目に : が無い"); i++;
                    d[k] = Json(t, ref i); Ws(t, ref i);
                    if (t[i] == ',') { i++; continue; }
                    if (t[i] == '}') { i++; return d; }
                    throw new FormatException(i + " 文字目に , か } が無い");
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++; Ws(t, ref i);
                if (t[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Json(t, ref i)); Ws(t, ref i);
                    if (t[i] == ',') { i++; continue; }
                    if (t[i] == ']') { i++; return l; }
                    throw new FormatException(i + " 文字目に , か ] が無い");
                }
            }
            if (c == '"')
            {
                var sb = new StringBuilder(); i++;
                while (t[i] != '"')
                {
                    if (t[i] == '\\')
                    {
                        i++;
                        char e = t[i];
                        if (e == 'n') sb.Append('\n'); else if (e == 't') sb.Append('\t'); else if (e == 'r') sb.Append('\r');
                        else if (e == 'b') sb.Append('\b'); else if (e == 'f') sb.Append('\f');
                        else if (e == 'u') { sb.Append((char)Convert.ToInt32(t.Substring(i + 1, 4), 16)); i += 4; }
                        else sb.Append(e);
                        i++;
                    }
                    else sb.Append(t[i++]);
                }
                i++; return sb.ToString();
            }
            if (t.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (t.Substring(i).StartsWith("false")) { i += 5; return false; }
            if (t.Substring(i).StartsWith("null")) { i += 4; return null; }
            int j = i;
            while (i < t.Length && "+-0123456789.eE".IndexOf(t[i]) >= 0) i++;
            if (j == i) throw new FormatException(i + " 文字目が読めない");
            return double.Parse(t.Substring(j, i - j), System.Globalization.CultureInfo.InvariantCulture);
        }

        static FontDef Find(string name)
        {
            if (string.IsNullOrEmpty(name) || _set.fonts == null) return null;
            foreach (var f in _set.fonts) if (f.name == name) return f;
            Log("フォントの名前が fonts に無い: " + name);
            return null;
        }

        // OS のフォント: 書いてある場所、無ければ Windows のフォントのフォルダ（全員用・自分用）、
        //   ゲームの BepInEx\fonts（2026-12-24 ユーザー指示: インストーラーが、遊ぶ人がダウンロードしたアームドレモンをここに置く）でファイル名を探す
        static string OsFile(FontDef f)
        {
            if (string.IsNullOrEmpty(f.file)) return null;
            string name = Path.GetFileName(f.file);
            if (Path.IsPathRooted(f.file) && File.Exists(f.file))
            {
                // 同じ名前・同じ大きさのものが fonts フォルダにあれば、そちらを読む。字を足すたびにファイルを読むので、
                //   場所が遅いディスクだと 1 字で 150ms 以上止まることがあった
                var own = Path.Combine(_dir, name);
                try { if (File.Exists(own) && new FileInfo(own).Length == new FileInfo(f.file).Length) return own; } catch { }
                return f.file;
            }
            foreach (var d in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
                                      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts"),
                                      Path.Combine(BepInEx.Paths.BepInExRootPath, "fonts") })
            {
                var p = Path.Combine(d, name);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        // 同梱のフォント: fonts フォルダの中
        static string BundledFile(FontDef f)
        {
            if (string.IsNullOrEmpty(f.file)) return null;
            var p = Path.Combine(_dir, Path.GetFileName(f.file));
            if (File.Exists(p)) return p;
            Log("同梱のフォントが無い: " + p);
            return null;
        }

        static readonly HashSet<TMP_FontAsset> OurAssets = new HashSet<TMP_FontAsset>();
#if HSJ_PROF
        // 開発版だけ: 自前の字の画像（1 枚 4096×4096、読める画像なので CPU と GPU に 16MB ずつ）がどれだけ埋まっているか。
        //   画像を小さくできるかの判断に使う。字の画像ごとに 1 行（共有している写しは、字の数が一番多いフォントの名前で）
        internal static void AtlasReport(string path, float now)
        {
            try
            {
                var best = new Dictionary<int, TMP_FontAsset>();
                var users = new Dictionary<int, int>();
                foreach (var fa in OurAssets)
                {
                    if (fa == null || fa.atlasTextures == null || fa.atlasTextures.Length == 0 || fa.atlasTextures[0] == null) continue;
                    int id = fa.atlasTextures[0].GetInstanceID();
                    TMP_FontAsset b;
                    if (!best.TryGetValue(id, out b) || (fa.glyphTable != null && b.glyphTable != null && fa.glyphTable.Count > b.glyphTable.Count)) best[id] = fa;
                    int u; users.TryGetValue(id, out u); users[id] = u + 1;
                }
                var sb = new StringBuilder();
                if (!File.Exists(path)) sb.Append("時刻\t起動からの秒\tフォント\t画像の枚数\t幅\t高さ\t読める\t字の形の数\t字の数\t使っている高さpx\t使っている高さ%\t字の面積%\tこの画像を使うフォントの数\n");
                foreach (var kv in best)
                {
                    var fa = kv.Value; var tex = fa.atlasTextures[0];
                    int maxY = 0; long area = 0; int pad = fa.atlasPadding;
                    if (fa.glyphTable != null)
                        foreach (var g in fa.glyphTable)
                        {
                            var r = g.glyphRect;
                            if (r.width <= 0 || r.height <= 0) continue;
                            maxY = Math.Max(maxY, r.y + r.height + pad);
                            area += (long)(r.width + pad * 2) * (r.height + pad * 2);
                        }
                    sb.Append(DateTime.Now.ToString("HH:mm:ss")).Append('\t').Append(now.ToString("F0")).Append('\t').Append(fa.name).Append('\t')
                      .Append(fa.atlasTextureCount).Append('\t').Append(tex.width).Append('\t').Append(tex.height).Append('\t').Append(tex.isReadable ? "はい" : "いいえ").Append('\t')
                      .Append(fa.glyphTable != null ? fa.glyphTable.Count : 0).Append('\t').Append(fa.characterTable != null ? fa.characterTable.Count : 0).Append('\t')
                      .Append(maxY).Append('\t').Append((100.0 * maxY / tex.height).ToString("F1")).Append('\t')
                      .Append((100.0 * area / ((long)tex.width * tex.height)).ToString("F1")).Append('\t').Append(users[kv.Key]).Append('\n');
                }
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e) { Log("字の画像の埋まり具合を書けなかった " + e.Message); }
        }
#endif
        static readonly Dictionary<TMP_FontAsset, KeyValuePair<FontDef, string>> BaseOf = new Dictionary<TMP_FontAsset, KeyValuePair<FontDef, string>>();
        static readonly Dictionary<TMP_FontAsset, TMP_FontAsset> MatchOrigOf = new Dictionary<TMP_FontAsset, TMP_FontAsset>();   // 合わせた写し → 元のゲームのフォント

        // ja（作ったフォント）を、元のゲームのフォント orig の行の寸法に合わせた写し（同じ組は 1 つだけ作る）
        static TMP_FontAsset MatchTo(TMP_FontAsset ja, TMP_FontAsset orig)
        {
            KeyValuePair<FontDef, string> src;
            if (ja == null || orig == null || OurAssets.Contains(orig) || !BaseOf.TryGetValue(ja, out src)) return ja;
            return Make(src.Key, src.Value, orig) ?? ja;
        }

        // 原文のフォント: ゲームが読み込んだ TMP_FontAsset を名前で探す（このプラグインが作ったものは除く）
        static readonly Dictionary<string, TMP_FontAsset> GameFonts = new Dictionary<string, TMP_FontAsset>();
        static readonly Dictionary<int, TMP_FontAsset> SetBy = new Dictionary<int, TMP_FontAsset>();   // 部品 → このプラグインが付けたフォント
        static TMP_FontAsset FindGame(string name)
        {
            TMP_FontAsset fa;
            if (string.IsNullOrEmpty(name)) return null;
            if (GameFonts.TryGetValue(name, out fa) && fa != null) return fa;
            foreach (var a in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                if (a != null && a.name == name && !OurAssets.Contains(a)) { GameFonts[name] = a; Log($"原文のフォント {name} を見つけた"); return a; }
            return null;
        }

        // 英字のフォント en を決める（of0 は部品の元のゲームのフォント）。"@orig" なら of0、fonts の名前ならそのフォント（ファイルなら of0 の行の寸法に合わせた写し）
        static TMP_FontAsset EnAsset(string en, TMP_FontAsset of0)
        {
            if (string.IsNullOrEmpty(en)) return null;
            if (en == "@orig") return of0;
            var fd = Find(en);
            if (fd == null) return null;
            if (!string.IsNullOrEmpty(fd.game)) return FindGame(fd.game);
            string file = OsFile(fd) ?? BundledFile(fd);
            return file == null ? null : Make(fd, file, of0);
        }

        // 英字は、指定が無ければゲームのフォントのまま（英字のフォントは選べる）:
        //   英字のフォント en の写しを作り、予備（fallback）の先頭に ja を付ける。
        //   字は写しの元（英字のフォント）にあればそれで、無い字（日本語など）だけ ja で出る。行の寸法は英字のフォントのまま。orig は部品の元のゲームのフォント
        static readonly Dictionary<long, TMP_FontAsset> JaOnlyMade = new Dictionary<long, TMP_FontAsset>();
        static TMP_FontAsset JaOnly(TMP_FontAsset en, TMP_FontAsset ja, TMP_FontAsset origOf)
        {
            var orig = en;
            if (orig == null || ja == null) return ja;
            long key = ((long)orig.GetInstanceID() << 32) | (uint)ja.GetInstanceID();
            TMP_FontAsset fa;
            if (JaOnlyMade.TryGetValue(key, out fa) && fa != null) return fa;
            try
            {
                fa = UnityEngine.Object.Instantiate(orig);
                fa.name = orig.name + " +HSJ " + ja.name;
                fa.hashCode = TMP_TextUtilities.GetSimpleHashCode(fa.name);
                fa.materialHashCode = orig.materialHashCode;          // 材質は元のまま（同じ材質を使う）
                var fb = new List<TMP_FontAsset> { ja };
                if (orig.fallbackFontAssetTable != null) fb.AddRange(orig.fallbackFontAssetTable);
                fa.fallbackFontAssetTable = fb;
                UnityEngine.Object.DontDestroyOnLoad(fa);
                JaOnlyMade[key] = fa; OurAssets.Add(fa); MatchOrigOf[fa] = origOf ?? orig;
                Log($"英字のフォント: {orig.name} の写しに {ja.name} を予備として付けた（{fa.name}）");
                return fa;
            }
            catch (Exception e) { Log("日本語の字だけの写しで失敗 " + e.Message); return ja; }
        }

        // 日本語のフォントの “ ” は全角の幅で、外側に大きな空きができる（日記の発見のページなど）。
        //   字を先に入れて、字の送り幅を詰める。開き（“ ‘）は左の空き、閉じ（” ’）は右の空きを減らす。量 d ＝ quote × 字の大きさ（pointSize）
        //   ただし字の形（左の端から形までの幅・形の幅）より多くは詰めない
        // 訳の “ ” を「」に置き換えたので、「」『』も同じように詰める
        const string QuoteChars = "“”‘’「」『』";
        static void SqueezeQuotes(TMP_FontAsset fa, FontDef f)
        {
            try
            {
                string missing;
                fa.TryAddCharacters(QuoteChars, out missing);
                float d = f.quote * fa.faceInfo.pointSize;
                var sb = new StringBuilder();
                foreach (char c in QuoteChars)
                {
                    TMP_Character ch;
                    if (!fa.characterLookupTable.TryGetValue(c, out ch) || ch == null || ch.glyph == null) { sb.Append($" {c}:無し"); continue; }
                    var m = ch.glyph.metrics;
                    bool open = c == '“' || c == '‘' || c == '「' || c == '『';
                    float a0 = m.horizontalAdvance, bx0 = m.horizontalBearingX;
                    float dd;
                    if (open)
                    {
                        dd = Mathf.Min(d, Mathf.Max(0, m.horizontalBearingX));
                        m.horizontalBearingX -= dd; m.horizontalAdvance -= dd;
                    }
                    else
                    {
                        float right = m.horizontalAdvance - m.horizontalBearingX - m.width;
                        dd = Mathf.Min(d, Mathf.Max(0, right));
                        m.horizontalAdvance -= dd;
                    }
                    ch.glyph.metrics = m;
                    sb.Append($" {c}: 送り {a0:F1}→{m.horizontalAdvance:F1} 左 {bx0:F1}→{m.horizontalBearingX:F1}");
                }
                Log($"{f.name}: 引用符を詰めた（quote {f.quote}、字の大きさ {fa.faceInfo.pointSize}）{sb}");
            }
            catch (Exception e) { Log($"{f.name}: 引用符を詰めるのに失敗 {e.Message}"); }
        }

        // 訳の「」」の後に入れた幅のない空白（U+200B。ゲームに折ってよい所を教える）が、フォントの字では幅を持ち、空きに見えていた。
        //   この字の送りと形を 0 にする
        static void ZeroWidthSpace(TMP_FontAsset fa, FontDef f)
        {
            try
            {
                string missing;
                fa.TryAddCharacters("\u200B", out missing);
                TMP_Character ch;
                if (!fa.characterLookupTable.TryGetValue(0x200B, out ch) || ch == null || ch.glyph == null) { Log($"{f.name}: 幅のない空白の字は無い"); return; }
                var m = ch.glyph.metrics;
                float a0 = m.horizontalAdvance;
                m.horizontalAdvance = 0; m.width = 0; m.horizontalBearingX = 0;
                ch.glyph.metrics = m;
                Log($"{f.name}: 幅のない空白の送り {a0:F1} → 0");
            }
            catch (Exception e) { Log($"{f.name}: 幅のない空白を 0 にするのに失敗 {e.Message}"); }
        }

        // 軽くするため: 字の表（4096×4096 の Alpha8。CPU 側の写しも持つので 1 枚で約 32MB）を、
        //   元のゲームの行の寸法に合わせた写しごとに作っていた（記録では 23 個、フォントの種類は 8）。
        //   同じフォントなら字の形（Glyph）・字の表・空きの一覧を共有し、字の項目（TMP_Character。持ち主のフォントの行の寸法で描かれる）だけ別に持つ。
        //   TMP は「字の形がもう表にあれば、新しい字の項目だけ作ってその形を指す」（TMP_FontAsset.TryAddCharacterInternal）ので、写しが字を足すと共有の表に入る。
        static readonly Dictionary<string, TMP_FontAsset> GlyphHost = new Dictionary<string, TMP_FontAsset>();
        static readonly string[] SharedGlyphFields = {
            "m_GlyphTable", "m_GlyphLookupDictionary", "m_GlyphIndexList", "m_GlyphIndexListNewlyAdded",
            "m_AtlasTextures", "m_AtlasTexture", "m_UsedGlyphRects", "m_FreeGlyphRects",
            "m_GlyphsToRender", "m_GlyphsRendered", "m_GlyphsToAdd", "m_GlyphsToAddLookup",
            "m_MissingUnicodesFromFontFile", "m_FontFeatureTable" };

        // 共有できたら true（できなければ fa は自前の表のまま）
        static bool ShareGlyphs(TMP_FontAsset host, TMP_FontAsset fa, FontDef f)
        {
            try
            {
                if (host == null || host.atlasWidth != fa.atlasWidth || host.atlasHeight != fa.atlasHeight || host.atlasPadding != fa.atlasPadding
                    || host.faceInfo.pointSize != fa.faceInfo.pointSize) return false;
                var t = typeof(TMP_FontAsset);
                foreach (var n in SharedGlyphFields) if (AccessTools.Field(t, n) == null) { Log($"{f.name}: 字の表を共有できない（{n} が無い）"); return false; }
                var own = fa.atlasTextures != null && fa.atlasTextures.Length > 0 ? fa.atlasTextures[0] : null;
                foreach (var n in SharedGlyphFields) { var fi = AccessTools.Field(t, n); fi.SetValue(fa, fi.GetValue(host)); }
                AccessTools.Field(t, "m_AtlasTextureIndex").SetValue(fa, AccessTools.Field(t, "m_AtlasTextureIndex").GetValue(host));
                var tex = host.atlasTextures[0];
                if (fa.material != null) fa.material.SetTexture(ShaderUtilities.ID_MainTex, tex);
                if (own != null && own != tex) UnityEngine.Object.Destroy(own);
                return true;
            }
            catch (Exception e) { Log($"{f.name}: 字の表を共有できなかった {e.Message}"); return false; }
        }

        // 場所に日本語の入るフォント（つなぎゴシック・仕事メモ書き）は「フォントを作れない」になった（英字だけの場所のフォントは作れた）。
        //   FontEngine（ネイティブ）が英字以外の場所を開けないと見て（推測）、プラグインの fonts\_cache へ英字の名前で写して読む
        static string AsciiPath(string file)
        {
            try
            {
                bool ascii = true;
                foreach (char c in file) if (c > 127) { ascii = false; break; }
                if (ascii) return file;
                var dir = Path.Combine(_dir, "_cache");
                Directory.CreateDirectory(dir);
                var fi = new FileInfo(file);
                var p = Path.Combine(dir, "f" + ((uint)file.ToLowerInvariant().GetHashCode()).ToString("x8") + "_" + fi.Length + Path.GetExtension(file).ToLowerInvariant());
                foreach (char c in p) if (c > 127) { Log("フォントの写し先にも英字以外が入る: " + p); return file; }
                if (!File.Exists(p)) { File.Copy(file, p, true); Log($"英字以外の場所のフォントを写した: {file} → {p}"); }
                return p;
            }
            catch (Exception e) { Log("フォントを写せなかった " + file + " " + e.Message); return file; }
        }

        // タグで名指しされたときに作るフォント（"HSJ 名前" → フォントの定義とファイル）
        static readonly Dictionary<string, KeyValuePair<FontDef, string>> TagFonts = new Dictionary<string, KeyValuePair<FontDef, string>>();
        static bool _tagHooked;
        static TMP_FontAsset OnFontAssetRequest(int hash, string name)
        {
            try
            {
                foreach (var kv in TagFonts)
                    if (kv.Key == name || TMP_TextUtilities.GetSimpleHashCode(kv.Key) == hash)
                    {
                        var fa = Make(kv.Value.Key, kv.Value.Value);
                        Log($"訳の <font> で名指しされたので作った: {kv.Key}");
                        return fa;   // TMP が MaterialReferenceManager に登録する
                    }
            }
            catch (Exception e) { Log("名指しされたフォントを作れなかった " + name + " " + e.Message); }
            return null;
        }

        static int AtlasSize(FontDef f) { return f.atlas > 0 ? f.atlas : 4096; }

        /// <summary>字の画像のうち字の形が占める面積の割合（%。字の間の余白も含む）</summary>
        static double AtlasAreaPct(TMP_FontAsset fa)
        {
            var tex = fa.atlasTextures != null && fa.atlasTextures.Length > 0 ? fa.atlasTextures[0] : null;
            if (tex == null || fa.glyphTable == null) return 0;
            long area = 0; int pad = fa.atlasPadding;
            foreach (var g in fa.glyphTable)
            {
                var r = g.glyphRect;
                if (r.width > 0 && r.height > 0) area += (long)(r.width + pad * 2) * (r.height + pad * 2);
            }
            return 100.0 * area / ((long)tex.width * tex.height);
        }

        // 字の画像を小さくしたので、入りきらずに字を足せなかったときはログに出す（同じ書体・同じ字は 1 回だけ）。
        //   フォントにもともと無い字でも出る（そのときは面積が小さいままなので見分けられる）
        static readonly HashSet<string> AddFailLogged = new HashSet<string>();
        static void AddCharPostfix(TMP_FontAsset __instance, uint unicode, bool __result)
        {
            try
            {
                if (__result || !OurAssets.Contains(__instance) || unicode < 0x20) return;
                var c = char.ConvertFromUtf32((int)unicode);
                var key = (__instance.atlasTextures != null && __instance.atlasTextures.Length > 0 && __instance.atlasTextures[0] != null ? __instance.atlasTextures[0].GetInstanceID() : 0) + "|" + c;
                if (!AddFailLogged.Add(key) || AddFailLogged.Count > 200) return;
                var tex = __instance.atlasTextures[0];
                Log($"字を足せなかった: {__instance.name} 「{c}」（U+{unicode:X4}、字の画像 {tex.width}×{tex.height}、字の面積 {AtlasAreaPct(__instance):F0}%、字の形 {__instance.glyphTable.Count}）");
            }
            catch { }
        }

        static TMP_FontAsset Make(FontDef f, string file, TMP_FontAsset match = null)
        {
            string key = file + "|" + f.index + (match != null ? "|" + match.name : "");
            TMP_FontAsset fa;
            if (Made.TryGetValue(key, out fa)) return fa;
            using var _prof = Prof.S("ElementFonts.フォントを作る");
            try
            {
                var font = new Font("HSJ_file_" + f.name);
                FileFonts[font] = new KeyValuePair<string, int>(AsciiPath(file), f.index);
                // 1024・90pt では 80 字ほどで 1 枚目が溢れ、2 枚目の字が崩れた（推測）→ 4096・64pt（1 枚に数千字）
                int size = AtlasSize(f);
                fa = TMP_FontAsset.CreateFontAsset(font, 64, 6, GlyphRenderMode.SDFAA, size, size, AtlasPopulationMode.Dynamic, true);
                if (fa == null) { Log($"{f.name}: フォントを作れない（{file} 書体 {f.index}）"); return null; }
                fa.name = "HSJ " + f.name + (match != null ? " ~" + match.name : "");
                if (match != null)
                {
                    // 寸法の単位はフォントごとに違う（pointSize・scale）ので、字の大きさに対する比をそろえる
                    var o = match.faceInfo; var fi = fa.faceInfo;
                    float k = (o.scale > 0 ? o.scale : 1f) / o.pointSize * fi.pointSize / (fi.scale > 0 ? fi.scale : 1f);
                    float a0 = fi.ascentLine;
                    fi.ascentLine = o.ascentLine * k; fi.descentLine = o.descentLine * k; fi.lineHeight = o.lineHeight * k;
                    fi.capLine = o.capLine * k; fi.meanLine = o.meanLine * k;
                    fa.faceInfo = fi;
                    Log($"{f.name}: {match.name} の行の寸法に合わせた写しを作った（ascent {a0:F1} → {fi.ascentLine:F1}、字の大きさ {fi.pointSize} あたり）");
                }
                // 名前の照合用の番号は作った時の名前で計算されているので、付け直した名前で計算し直す（訳の <font="HSJ …"> 用）
                fa.hashCode = TMP_TextUtilities.GetSimpleHashCode(fa.name);
                fa.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(fa.name + " Atlas Material");
                // 軽くするため: 同じフォント（ファイル・書体・quote）の写しは、字の形と字の表を最初の 1 つと共有する
                string hostKey = file + "|" + f.index + "|q" + f.quote;
                TMP_FontAsset host;
                bool shared = GlyphHost.TryGetValue(hostKey, out host) && ShareGlyphs(host, fa, f);
                fa.isMultiAtlasTexturesEnabled = false;   // 2 枚目の表を作ると共有が崩れる（4096 の表に約 3000 字。ゲームの字は約 1450 種）
                if (!shared) GlyphHost[hostKey] = fa;
                string missing;
                fa.TryAddCharacters("あア日本語Aa1", out missing);
                // 字の形がもう共有の表にあると、TMP は字を足しても「足せなかった」と返す（TMP_FontAsset.TryAddCharacters）。一覧にあるかで数え直す
                missing = "";
                foreach (char c in "あア日本語Aa1") if (!fa.characterLookupTable.ContainsKey(c)) missing += c;
                if (f.quote > 0 && !shared) SqueezeQuotes(fa, f);   // 共有した字の形は、元のフォントで詰めてある
                ZeroWidthSpace(fa, f);
                Log($"{f.name}: 作った（字の画像 {size}×{size}、{file} 書体 {f.index}、顔 {fa.faceInfo.familyName} {fa.faceInfo.styleName}、試しの字で足せなかった字 [{missing}]"
                    + (shared ? $"、字の表は {host.name} と共有" : "、字の表は自前") + "）");
                UnityEngine.Object.DontDestroyOnLoad(fa);
                Made[key] = fa; OurAssets.Add(fa);
                if (match == null) BaseOf[fa] = new KeyValuePair<FontDef, string>(f, file);
                else MatchOrigOf[fa] = match;
                return fa;
            }
            catch (Exception e) { Log($"{f.name}: 失敗 {e}"); return null; }
        }

        // ゲームの元の材質（縁取り・影など）を残したまま、字の画像だけ付け替えたフォントのものにした写し
        //   （TMP_MaterialManager.GetFallbackMaterial と同じ作り方。ゲームが自分で材質を付け直したときも、これに差し替える）
        static readonly Dictionary<long, Material> MatCopies = new Dictionary<long, Material>();
        static readonly HashSet<Material> OurMats = new HashSet<Material>();
        static Material MatFor(TMP_FontAsset fa, Material src)
        {
            var target = fa.material;
            if (src == null || target == null) return target;
            if (src == target || OurMats.Contains(src)) return src;
            var tex = target.GetTexture(ShaderUtilities.ID_MainTex);
            if (src.GetTexture(ShaderUtilities.ID_MainTex) == tex) return src;
            long key = ((long)src.GetInstanceID() << 32) | (uint)fa.GetInstanceID();
            Material m;
            if (MatCopies.TryGetValue(key, out m) && m != null) return m;
            using var _prof = Prof.S("ElementFonts.材質の写しを作る");
            if (src.HasProperty(ShaderUtilities.ID_GradientScale) && target.HasProperty(ShaderUtilities.ID_GradientScale))
            {
                m = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
                m.SetTexture(ShaderUtilities.ID_MainTex, tex);
                m.SetFloat(ShaderUtilities.ID_GradientScale, target.GetFloat(ShaderUtilities.ID_GradientScale));
                m.SetFloat(ShaderUtilities.ID_TextureWidth, target.GetFloat(ShaderUtilities.ID_TextureWidth));
                m.SetFloat(ShaderUtilities.ID_TextureHeight, target.GetFloat(ShaderUtilities.ID_TextureHeight));
                m.SetFloat(ShaderUtilities.ID_WeightNormal, target.GetFloat(ShaderUtilities.ID_WeightNormal));
                m.SetFloat(ShaderUtilities.ID_WeightBold, target.GetFloat(ShaderUtilities.ID_WeightBold));
            }
            else m = new Material(target) { hideFlags = HideFlags.HideAndDontSave };
            m.name = src.name + " (HSJ " + fa.name + ")";
            MatCopies[key] = m; OurMats.Add(m); SrcOf[m] = src;
            Log($"材質の写しを作った: {src.name} → {fa.name}");
            return m;
        }

        // （font_tryout で 訳（フォントなし）を見る）: 自動確認の間だけ、付け替えたフォントを元に戻す
        //   部品ごとに、最初に付け替える前の フォント・行の間・大きさ・自動の大きさ を覚えておき、戻すときに使う。
        //   材質は今の写しの元（ゲームが付けた材質）に戻す（日記の全般の選ばれた項目は、ゲームが材質を替えるため）
        class Orig { public TMP_FontAsset font; public Material mat; public float spacing, size, smin, smax, cs; public bool auto, wrap; public Vector4 margin; public Quaternion rot; public FontStyles style; }
        static readonly Dictionary<TMP_Text, Orig> Saved = new Dictionary<TMP_Text, Orig>();
        // 要素の番号|部品の場所（(Clone) を除く）→ その場所で初めに覚えた、付け替える前の姿（型を写した部品を元に戻すため。Saved.Clear でも消さない）
        static readonly Dictionary<string, Orig> ProtoOrig = new Dictionary<string, Orig>();
        static int _protoLogged;
        static readonly Dictionary<Material, Material> SrcOf = new Dictionary<Material, Material>();
        static bool _suspended;

        internal static bool Suspended
        {
            get { return _suspended; }
            set
            {
                if (_suspended == value) return;
                _suspended = value;
                LastApplied.Clear();   // 止める・戻すで姿が変わるので、同じ文でも当て直す
                int n = 0;
                if (value)
                {
                    foreach (var kv in Saved)
                    {
                        if (kv.Key == null) continue;
                        RestoreOne(kv.Key, kv.Value);
                        n++;
                    }
                    Saved.Clear();
                    Log($"一時的に元のフォントへ戻した: {n} 個");
                }
                else
                {
                    Rescan();
                    Log("フォントの付け替えを戻した（付け直した）");
                }
            }
        }

        // 付け替える前の姿（Saved に覚えたもの）に戻す。Saved からは消さない（呼ぶ側で消す）
        static void RestoreOne(TMP_Text c, Orig o)
        {
            var cur = c.fontSharedMaterial;
            Material src;
            var mat = cur != null && SrcOf.TryGetValue(cur, out src) && src != null ? src : o.mat;
            c.font = o.font;
            c.fontSharedMaterial = mat;
            c.lineSpacing = o.spacing;
            c.margin = o.margin; c.characterSpacing = o.cs; c.rectTransform.localRotation = o.rot; c.fontStyle = o.style;
            c.enableAutoSizing = o.auto; c.enableWordWrapping = o.wrap; c.fontSizeMin = o.smin; c.fontSizeMax = o.smax; c.fontSize = o.size;
            int id = c.GetInstanceID();
            OrigFontOf.Remove(id); OrigSize.Remove(id); FitDone.Remove(id); AdjBase.Remove(id);
        }

        // ゲームが材質を付け直したとき（例: 日記の全般の項目を選ぶと色の違う材質になる）に、写しへ差し替える
        static void SetSharedMaterialPrefix(TMP_Text __instance, ref Material value)
        {
            using var _prof = Prof.S("ElementFonts.材質");
            try
            {
                var fa = __instance.font;
                if (fa != null && value != null && OurAssets.Contains(fa)) value = MatFor(fa, value);
            }
            catch (Exception e) { Log("材質の差し替えで失敗 " + e.Message); }
        }

        static readonly Dictionary<int, TMP_FontAsset> OrigFontOf = new Dictionary<int, TMP_FontAsset>();   // 部品 → 付け替える前のゲームのフォント

        // クリアのダイアログを 4 つの要素に分ける: クリアのダイアログが出ている間（NewGamePlus.Showing）は、
        //   確認のダイアログの部品の場所を「UI/DialogueUI/Dialogue@クリア/…」と読み替えて要素を探す（同じ部品をほかの確認のダイアログと共有するため）。
        //   要素が無ければ今までどおり「^UI/DialogueUI/」の要素に当たる。F11 の表にもこの場所を書く
        internal static string MatchPath(Transform t)
        {
            string p = PathOf(t);
            const string D = "UI/DialogueUI/Dialogue/";
            if (NewGamePlus.Showing && p.StartsWith(D)) p = "UI/DialogueUI/Dialogue@クリア/" + p.Substring(D.Length);
            return p;
        }

        /// <summary>クリアのダイアログが出た・閉じたとき: 部品 → 要素の覚えを捨てて当て直す</summary>
        internal static void ForgetElements()
        {
            ElementOf.Clear(); LoggedElement.Clear();
            try { Rescan(); } catch (Exception e) { Log("当て直しで失敗 " + e.Message); }
        }

        /// <summary>部品ではなく「文の一部」に当たる要素（match が "^@" で始まる。例 ^@クリアのダイアログ/次の目標$）で文を囲む。
        /// フォント（OS にあればそれ、無ければ同梱）は &lt;font="HSJ 名前"&gt;、倍率は &lt;size=N%&gt;（部品の大きさに対して）、dy は &lt;voffset&gt;（正で下）。
        /// 当たる要素が無ければ文をそのまま返す</summary>
        internal static string WrapPart(string pseudo, string text)
        {
            if (_set == null || _match == null || string.IsNullOrEmpty(text)) return text;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            for (int i = 0; i < _match.Length && i < _set.elements.Length; i++)
            {
                var e = _set.elements[i];
                if (e.match == null || !e.match.StartsWith("^@") || !_match[i].IsMatch(pseudo)) continue;
                FontDef fd; string font = null;
                if ((fd = Find(e.os)) != null && OsFile(fd) != null) font = fd.name;
                else if ((fd = Find(e.bundled)) != null && BundledFile(fd) != null) font = fd.name;
                string s = text;
                if (e.dy != 0f) s = "<voffset=" + (-e.dy).ToString(ci) + "em>" + s + "</voffset>";
                if (e.scale > 0f && Math.Abs(e.scale - 1f) > 0.001f) s = "<size=" + (e.scale * 100f).ToString("0.#", ci) + "%>" + s + "</size>";
                if (font != null) s = "<font=\"HSJ " + font + "\">" + s + "</font>";
                return s;
            }
            return text;
        }

        internal static string PathOf(Transform t)
        {
            var names = new List<string>();
            for (; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        static readonly HashSet<string> LoggedMeasure = new HashSet<string>();
        static readonly System.Text.RegularExpressions.Regex LeadTags = new System.Text.RegularExpressions.Regex(@"^(?:<[^<>]+>)+");
        static object _xu; static System.Reflection.FieldInfo _xuMode;
        internal static bool XuTranslating()   // XUnity の訳が入っているか（Alt+T・自動確認の原文の写真で切れる）
        {
            try
            {
                if (_xu == null)
                {
                    var tp = AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.AutoTranslationPlugin");
                    if (tp == null) return true;
                    _xu = AccessTools.Field(tp, "Current").GetValue(null);
                    _xuMode = AccessTools.Field(tp, "_isInTranslatedMode");
                    if (_xu == null) return true;
                }
                return (bool)_xuMode.GetValue(_xu);
            }
            catch { return true; }
        }
        /// <summary>XUnity の訳の表（HighlandUI.txt）で引く。先頭のタグは外して引き、付け直す。XUnity が訳していない（Alt+T）ときは false</summary>
        static bool DictTranslate(string text, out string tr)
        {
            tr = null;
            try
            {
                if (string.IsNullOrEmpty(text) || Plugin.ModeNow == "Off" || Plugin.Sig(text).Length < 4) return false;
                string k;
                if (!Plugin.Lookup(text, out k, out tr)) { tr = null; return false; }
                tr = Plugin.Ruby(Plugin.ItalicMarks(tr));
                return true;
            }
            catch { tr = null; return false; }
        }

        internal static bool XuTranslate(string text, out string tr)
        {
            tr = null;
            try
            {
                if (string.IsNullOrEmpty(text) || !XuTranslating()) return false;
                var xu = XUnity.AutoTranslator.Plugin.Core.AutoTranslator.Default;
                if (xu == null) return false;
                if (!xu.TryTranslate(text, out tr))
                {
                    var m = LeadTags.Match(text);
                    if (!m.Success || m.Length >= text.Length || !xu.TryTranslate(text.Substring(m.Length), out tr)) { tr = null; return false; }
                    tr = m.Value + tr;
                }
                return !string.IsNullOrEmpty(tr) && tr != text;
            }
            catch { tr = null; return false; }
        }

        static void MeasurePrefix(TMP_Text __instance, ref string text)
        {
            if (__instance.transform.root != null && __instance.transform.root.name == "HSJ_Overlay") return;
            using var _prof = Prof.S("ElementFonts.測る");
            try
            {
                string tr;
                // 英語の語の間が途中で大きく空く件:
                //   会話などの文（AnimatedTextView）の 1 語ずつの部品は XUnity に訳させていない（Plugin.cs の除外）のに、
                //   ここで「Look」→「見る」のように訳で幅を測っていた（語の四角の幅 = 訳の字数 × 字の大きさ）。表示は英語なので、英語のまま測る
                // その代わり、測る語の字に合わせてフォントを先に決める（アルファベットの語は原本のフォントで測る）
                if (__instance.GetComponentInParent<AnimatedTextView>() != null) { ApplyText(__instance, text); return; }
                // 先頭のタグ（発見の <line-indent=80> など）は外して訳し、付け直す（XuTranslate）
                // XUnity の表に無くプラグインの辞書にある文は、
                //   表示では Plugin の OnTranslating が辞書の訳を入れる。測るときも同じ訳で測る（条件も同じ: 字が 4 つ以上）
                if (!XuTranslate(text, out tr) && !DictTranslate(text, out tr)) return;
                string path = PathOf(__instance.transform);
                // 日記の発見の字が重なる: 訳に置き換えるだけで、測る部品のフォントは表示のフォントに替えていなかった。
                //   測る前に表示と同じ付け替え（フォント・大きさ・行の間）をする。前と後のフォントを記録に残す
                string f0 = __instance.font != null ? __instance.font.name : "（無し）";
                float s0 = __instance.fontSize, l0 = __instance.lineSpacing;
                ApplyText(__instance, tr);
                if (LoggedMeasure.Add(path) && LoggedMeasure.Count <= 20)
                    Log($"高さを測る文を訳に置き換えた {path}: {text.Substring(0, Math.Min(30, text.Length))} → {tr.Substring(0, Math.Min(30, tr.Length))}" +
                        $"（測る部品のフォント {f0} 大きさ {s0:0.#} 行の間 {l0:0.#} → {(__instance.font != null ? __instance.font.name : "（無し）")} 大きさ {__instance.fontSize:0.#} 行の間 {__instance.lineSpacing:0.#}）");
                text = tr;
            }
            catch (Exception e) { Log("高さを測る文の置き換えで失敗 " + e.Message); }
        }

        /// <summary>要素 jaPart（会話の選択肢の日本語）のフォントの名前（OS にあればそれ、無ければ同梱）・倍率・ずれ。
        /// 無いか、どちらのフォントのファイルも無ければ false（Choices は [Choices] JaFont・JaSize のまま）</summary>
        internal static bool JaPartTag(out string font, out float scale, out float dx, out float dy)
        {
            font = null; scale = 1f; dx = dy = 0f;
            if (_set == null || _set.elements == null) return false;
            foreach (var e in _set.elements)
            {
                if (!e.jaPart) continue;
                FontDef fd;
                if ((fd = Find(e.os)) != null && OsFile(fd) != null) font = fd.name;
                else if ((fd = Find(e.bundled)) != null && BundledFile(fd) != null) font = fd.name;
                else return false;
                scale = e.scale > 0f ? e.scale : 1f; dx = e.dx; dy = e.dy;
                return true;
            }
            return false;
        }

        /// <summary>部品の場所で当たる要素（無ければ null）</summary>
        internal static ElementDef DefFor(Component c)
        {
            if (_set == null || _match == null || c == null) return null;
            string p = MatchPath(c.transform);
            for (int i = 0; i < _match.Length && i < _set.elements.Length; i++)
                if (!_set.elements[i].jaPart && _match[i].IsMatch(p)) return _set.elements[i];
            return null;
        }

        /// <summary>部品の場所に当たる要素の倍率（無ければ 1）。このプラグインの字幕の大きさに使う</summary>
        internal static float ScaleFor(string path)
        {
            if (_set == null || _match == null) return 1f;
            for (int i = 0; i < _match.Length && i < _set.elements.Length; i++)
                if (!_set.elements[i].jaPart && _match[i].IsMatch(path)) { float s = _set.elements[i].scale; return s > 0f ? s : 1f; }
            return 1f;
        }

        /// <summary>英語のまま出る文か（ラテン文字があり、日本語の字が無く、XUnity の訳も無い）。数字・記号だけの文は今までどおり付け替える</summary>
        static bool ShownAsEnglish(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool latin = false;
            foreach (char ch in s)
            {
                if ((ch >= '\u3000' && ch <= '\u9fff') || (ch >= '\uff00' && ch <= '\uffef')) return false;
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) latin = true;
            }
            if (!latin) return false;
            string tr;
            return !XuTranslate(s, out tr);
        }

        // 文が変わった部品（TMP の TEXT_CHANGED）を覚え、次のフレームで当て直す（英語のまま⇔日本語 でフォントを切り替える）。
        //   作り直しの最中にフォントを替えると Unity が受け付けないので、その場では替えない
        static readonly HashSet<TMP_Text> Changed = new HashSet<TMP_Text>();
        static void OnTextChanged(UnityEngine.Object o) { var c = o as TMP_Text; if (c != null) Changed.Add(c); }
        // 軽くする（測った値: 「B でスプリント」の間、ゲームが毎フレーム英語の文を入れ直し、XUnity が日本語に戻すので、
        //   この当て直しが毎フレーム走って 1 秒あたり 15～28ms かかっていた）: 当て直したあとの 文・フォント・材質 を覚え、
        //   次の当て直しのときに 3 つとも同じなら当て直さない（同じ文なら当て直しても結果は同じ）。F9 の読み直し・止める／戻すで忘れる
        struct Applied { public string text; public TMP_FontAsset font; public Material mat; }
        static readonly Dictionary<int, Applied> LastApplied = new Dictionary<int, Applied>();
        internal static void FlushChanged()
        {
            if (Changed.Count == 0) return;
            using var _prof = Prof.S("ElementFonts.文の変化");
            var list = new List<TMP_Text>(Changed); Changed.Clear();
            Prof.Count("ElementFonts.文の変化.候補", list.Count);
            int applied = 0;
            if (LastApplied.Count > 20000) LastApplied.Clear();   // 消えた部品の分がたまり続けないように
            foreach (var c in list)
            {
                try
                {
                    if (c == null) continue;
                    int id = c.GetInstanceID();
                    Applied a;
                    bool known = LastApplied.TryGetValue(id, out a);
                    if (known && a.text == c.text && a.font == c.font && a.mat == c.fontSharedMaterial) continue;
#if HSJ_PROF
                    // 開発版だけ: 飛ばせずに当て直した部品と、その理由（1 秒 10ms 以上かかり続ける部品を突き止める）
                    if (Perf.Enabled.Value)
                    {
                        string why = !known ? "初めて" : (a.text != c.text ? "文 " : "") + (a.font != c.font ? "フォント " : "") + (a.mat != c.fontSharedMaterial ? "材質 " : "");
                        Prof.Note(id, c.transform, why, !known ? c.text : a.text + " → " + c.text + "｜" + a.font?.name + " → " + c.font?.name + "｜" + a.mat?.name + " → " + c.fontSharedMaterial?.name);
                    }
#endif
                    Apply(c);
                    applied++;
                    LastApplied[id] = new Applied { text = c.text, font = c.font, mat = c.fontSharedMaterial };
                }
                catch (Exception e) { Log("文の変化の当て直しで失敗 " + e.Message); }
            }
            Prof.Count("ElementFonts.文の変化.実行", applied);
        }

        static void OnEnablePostfix(TextMeshProUGUI __instance)
        {
            using var _prof = Prof.S("ElementFonts.OnEnable");
            Live.Add(__instance);
            try { Apply(__instance); } catch (Exception e) { Log("付け替えで失敗 " + e.Message); }
        }
        // 画面の UI でない字（TextMeshPro）は、前と同じく見回りで付け替える。ここでは控えに足すだけ
        static void OnEnable3DPostfix(TextMeshPro __instance) { Live.Add(__instance); }

        internal static void Apply(TMP_Text c) { if (c != null) { ZenDigits(c); ApplyText(c, c.text); } }

        // 要素の zenDigits: 表示する文の数字を全角にする（高さを測るときの ApplyText では書き換えない）。
        //   英語だけの文（原本）は変えない。書き換えると文の変化として次のフレームにもう一度来るが、そのときは半角の数字が無いので止まる
        static void ZenDigits(TMP_Text c)
        {
            if (_set == null || _match == null) return;
            string t = c.text;
            if (string.IsNullOrEmpty(t)) return;
            bool digit = false, nonAscii = false;
            foreach (char ch in t) { if (ch >= '0' && ch <= '9') digit = true; else if (ch > 127) nonAscii = true; }
            if (!digit || !nonAscii) return;
            var def = DefFor(c);
            if (def == null || !def.zenDigits) return;
            var sb = new StringBuilder(t.Length);
            bool tag = false;
            foreach (char ch in t)
            {
                if (ch == '<') tag = true; else if (ch == '>') tag = false;
                sb.Append(!tag && ch >= '0' && ch <= '9' ? (char)(ch - '0' + '\uFF10') : ch);
            }
            c.text = sb.ToString();
        }

        /// <summary>タグを除いて、ラテン文字があり日本語の字が無いか（置き換えた文の中のアルファベットの語。山の通知のゲール語名など）</summary>
        static readonly System.Text.RegularExpressions.Regex AnyTag = new System.Text.RegularExpressions.Regex("<[^<>]*>");
        static bool LatinOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            s = AnyTag.Replace(s, "");
            bool latin = false;
            foreach (char ch in s)
            {
                if ((ch >= '\u3000' && ch <= '\u9fff') || (ch >= '\uff00' && ch <= '\uffef')) return false;
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '\u00c0' && ch <= '\u024f')) latin = true;
            }
            return latin;
        }

        /// <summary>text は部品に出す（または測る）文。GetPreferredValues の前にも呼ぶ（測る文とフォントを合わせる）</summary>
        static void ApplyText(TMP_Text c, string text)
        {
            if (c != null && MarkUntranslated != null && MarkUntranslated.Value) { try { MarkCheck(c, text); } catch { } }
            if (_asset == null || c == null || _suspended) return;
            // 会話などの文（AnimatedTextView）の字は、このプラグインが日本語に置き換えたときだけ付け替える。
            //   英語のまま出す（吹き出しに字幕を付ける・訳が無い）ときはゲームのフォントのまま。使い回しで付け替え済みなら元に戻す
            //   （以前、要素「ゲーム中の表示」^UI/GameUI/ が吹き出しの英語にも当たり、日本語用のフォントになっていた）
            var atv = c.GetComponentInParent<AnimatedTextView>();
            // 英語の原本は原本のフォント: 日本語に置き換えた文でも、アルファベットだけの語（山の通知のゲール語名など）は付け替えない
            if (atv != null && (!Plugin.ReplacedViews.Contains(atv) || LatinOnly(text)))
            {
                Orig o;
                if (Saved.TryGetValue(c, out o)) { RestoreOne(c, o); Saved.Remove(c); }
                return;
            }
            // 選択肢も、このプラグインが日本語に置き換えたときだけ付け替える（英語のままならゲームのフォント）
            if (c.GetComponentInParent<ChoicesWidgetChoice>() != null && !Choices.Replaced.Contains(c))
            {
                Orig o;
                if (Saved.TryGetValue(c, out o)) { RestoreOne(c, o); Saved.Remove(c); }
                return;
            }
            int id = c.GetInstanceID(), el;
            if (!ElementOf.TryGetValue(id, out el))
            {
                string p = MatchPath(c.transform);
                el = -1;
                // ゲール語名のルビは GaelicName が毎フレーム親と同じフォントにする。ここでも付け替えると毎フレーム取り合いになるので当てない
                if (c.name != GaelicName.RubyName)
                for (int i = 0; i < _match.Length; i++) if (!_set.elements[i].jaPart && _match[i].IsMatch(p)) { el = i; break; }
                ElementOf[id] = el;
            }
            if (el >= 0 && _asset[el] == null && _gameMain[el] != null) _asset[el] = FindGame(_gameMain[el]);   // 原文のフォントがあとから読み込まれた
            if (el < 0 || _asset[el] == null) return;
            // 重大な留意事項: 英語の原本は、原本のゲームのフォントのまま必ず出す。訳が無くて英語のまま出る文（曲名・未訳の文など）は付け替えない。
            //   日本語の字が無く、XUnity の訳も無い（＝英語のまま出る）文だけ。訳がある文は、XUnity がすぐ日本語にするので付け替える（測る前の一瞬の英語で戻さない）
            if (!(c.transform.root != null && c.transform.root.name == "HSJ_Overlay") && ShownAsEnglish(text))
            {
                Orig o;
                if (Saved.TryGetValue(c, out o)) { RestoreOne(c, o); Saved.Remove(c); }
                return;
            }
            // 日本語の字の底が原文より高い: 元のゲームのフォントの行の寸法（ascent・descent・行の高さ）に合わせた写しを使う。
            //   TMP は 1 行目の底を「行の上端＋ascent」に置くので、寸法を元のフォントと同じ比にすると、底の位置も行の送りも英語と同じになる（揃え方によらない）。
            //   前の「行の高さの差を行の間に足す」処理（OrigSpacing）はこれに置き換えた。
            //   このプラグインの字（HSJ_Overlay の下）は元のフォントが TMP の既定のものなので、合わせない
            bool own = c.transform.root != null && c.transform.root.name == "HSJ_Overlay";
            // 原文のフォント（ゲームのフォント）を主に付けた部品は、そのフォントを元のフォントと取り違えないよう、付けたものを覚えて比べる
            TMP_FontAsset setBy;
            bool ours = c.font != null && (OurAssets.Contains(c.font) || (SetBy.TryGetValue(id, out setBy) && setBy == c.font));
            // 「…それとも」・右上の通知の見出しを font_tryout で合わせても、ゲームと一致しない: ゲームはこれらを
            //   「型」の部品（NotificationPrototype/Title・Choices Widget/TutorialPrompt/text）を写して作る。型に先に要素が当たると、写した部品は
            //   付け替え済みのフォント・大きさ・余白で生まれ、(1) 付け替える前の姿を覚えない（F11 の「要素の値」が空）、(2) 倍率とずれを
            //   型の分に重ねてもう一度かける（型は画面に無いので F9 でも直らず「起動時の値＋今の値」になる）。
            //   → 型の付け替える前の姿（ProtoOrig、部品の場所から (Clone) を除いた名前で引く）があれば、写した部品をその姿に戻してから当て直す
            if (ours && !own && !Saved.ContainsKey(c))
            {
                Orig po;
                if (ProtoOrig.TryGetValue(el + "|" + PathOf(c.transform).Replace("(Clone)", ""), out po))
                {
                    RestoreOne(c, po);
                    ours = false;
                    if (_protoLogged < 10) { _protoLogged++; Log($"型を写した部品を元の姿に戻して当て直す: {PathOf(c.transform)}（{_set.elements[el].name}）"); }
                }
            }
            if (!ours && !Saved.ContainsKey(c))   // 付け替える前の姿を覚える（Suspended で戻すため）
            {
                Saved[c] = new Orig { font = c.font, mat = c.fontSharedMaterial, spacing = c.lineSpacing, size = c.fontSize,
                                      smin = c.fontSizeMin, smax = c.fontSizeMax, auto = c.enableAutoSizing, wrap = c.enableWordWrapping, margin = c.margin, cs = c.characterSpacing,
                                      rot = c.rectTransform.localRotation, style = c.fontStyle };
                string pk = el + "|" + PathOf(c.transform).Replace("(Clone)", "");
                if (!ProtoOrig.ContainsKey(pk)) ProtoOrig[pk] = Saved[c];
            }
            if (!ours) OrigFontOf[id] = c.font;
            // 付け替えた後の部品を写して作った部品（日記の発見の測り用の項目など）は、初めから写しのフォントを持つ。
            //   元のフォントを覚えていないと合わせていないフォントに替えてしまい、行の送りが違って測った高さが合わなかった → 写しから元のフォントを引く
            else if (!OrigFontOf.ContainsKey(id) && MatchOrigOf.ContainsKey(c.font)) OrigFontOf[id] = MatchOrigOf[c.font];
            TMP_FontAsset of0;
            OrigFontOf.TryGetValue(id, out of0);
            var want = own || of0 == null ? _asset[el] : MatchTo(_asset[el], of0);
            if (!own && of0 != null && !string.IsNullOrEmpty(_set.elements[el].en))
            {
                var enA = EnAsset(_set.elements[el].en, of0);
                if (enA != null && enA != want) want = JaOnly(enA, want, of0);
            }
            if (c.font != want)
            {
                if (LoggedElement.Add(el))
                    Log(own ? $"{_set.elements[el].name} ← {_which[el]}（このプラグインの字 {PathOf(c.transform)}）"
                            : $"{_set.elements[el].name} ← {_which[el]}（初めの部品 {PathOf(c.transform)}、元のフォント {of0?.name} の行の寸法に合わせた写し {want.name}）");
                var srcMat = c.fontSharedMaterial;
                Material back;
                if (srcMat != null && SrcOf.TryGetValue(srcMat, out back) && back != null) srcMat = back;   // 写しの材質なら元の材質から作り直す
                c.font = want; SetBy[id] = want;
                c.fontSharedMaterial = MatFor(want, srcMat);
            }
            else
            {
                // 見回り: 字の画像が付け替えたフォントのものでなければ（ゲームが別の道で材質を付けた）直す
                var cur = c.fontSharedMaterial;
                if (cur != null && cur.GetTexture(ShaderUtilities.ID_MainTex) != want.material.GetTexture(ShaderUtilities.ID_MainTex))
                {
                    c.fontSharedMaterial = MatFor(want, cur);
                    Log($"{_set.elements[el].name}: 材質が付け直されていたので直した（{cur.name}、部品 {PathOf(c.transform)}）");
                }
            }
            // 入りきらないときだけ縮める。fitMin は元の大きさに対する下限の割合（0 は使わない）
            float fm = _set.elements[el].fitMin;
            if (fm > 0f && fm < 1f && !FitDone.Contains(id))
            {
                FitDone.Add(id);
                float sc0 = _set.elements[el].scale > 0f ? _set.elements[el].scale : 1f;
                float baseSize = (c.enableAutoSizing ? c.fontSizeMax : c.fontSize) * sc0;
                c.fontSizeMax = baseSize; c.fontSizeMin = baseSize * fm; c.enableAutoSizing = true;
                OrigSize[id] = baseSize / sc0;   // 倍率はここで掛けたので下では掛けない
            }
            // noWrap の要素は折り返さない（折り返すと 2 行で四角の高さに収まり、自動の大きさが縮めない。地図の「視点を戻す」）
            // 右上の通知「体力がついてき／た！」が 2 行: 前は fitMin のある要素の中でだけ効いていた。font_tryout と同じく、fitMin によらず効かせる
            if (_set.elements[el].noWrap && c.enableWordWrapping) c.enableWordWrapping = false;
            float sc = _set.elements[el].scale;
            if (sc > 0f && Math.Abs(sc - 1f) > 0.001f && !OrigSize.ContainsKey(id))
            {
                OrigSize[id] = c.fontSize;
                c.fontSize = c.fontSize * sc;
                if (c.enableAutoSizing) { c.fontSizeMax *= sc; c.fontSizeMin *= sc; }
            }
            ApplyAdj(c, id, _set.elements[el]);
            // 日記の見出しの太字: 要素の bold が on／off なら TMP の太字の指定を入れる／外す（空はゲームのまま）
            string bo = _set.elements[el].bold;
            if (bo == "off" && (c.fontStyle & FontStyles.Bold) != 0) c.fontStyle &= ~FontStyles.Bold;
            else if (bo == "on" && (c.fontStyle & FontStyles.Bold) == 0) c.fontStyle |= FontStyles.Bold;
        }

        // 位置のずれ・行の間・字の間。部品ごとに初めて当てるときの margin・字の間・行の間・字の大きさを覚え、
        //   それに足した値にする（毎回同じ値になるので、見回りや F9 の読み直しで二重に足さない。F9 で値を変えるとすぐ効く）
        //   位置は margin（字を置く四角の内側の余白）を左右・上下で逆向きに同じだけ変えて、四角そのものは動かさずに字だけずらす
        class Adj { public Vector4 margin; public float cs, ls, size; public Quaternion rot; }
        static readonly Dictionary<int, Adj> AdjBase = new Dictionary<int, Adj>();
        static bool HasAdj(ElementDef e) { return e.dx != 0f || e.dy != 0f || e.line != 0f || e.charSp != 0f || e.rot != 0f; }
        // font_tryout の一覧_登頂が写真の位置とずれる: F11 の表に、撮ったときにこの部品に当たっていた要素の名前と値を書く。
        //   font_tryout はこれを「撮ったときの値」として使う（前は font_tryout の起動時の json の値を撮ったときの値とみなしていて、
        //   撮ったあとに json を変えると位置が狂った）。形: 名前|倍率|横|縦|行の間|字の間|傾き。当たっていなければ空
        internal static string ShotNote(TMP_Text c)
        {
            try
            {
                int el;
                if (_set == null || !ElementOf.TryGetValue(c.GetInstanceID(), out el) || el < 0 || !Saved.ContainsKey(c)) return "";
                var e = _set.elements[el];
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                return string.Join("|", new[] { e.name.Replace("|", "｜").Replace("\t", " "), e.scale.ToString(ci), e.dx.ToString(ci), e.dy.ToString(ci),
                                                e.line.ToString(ci), e.charSp.ToString(ci), e.rot.ToString(ci) });
            }
            catch { return ""; }
        }

        static void ApplyAdj(TMP_Text c, int id, ElementDef e)
        {
            Adj b;
            if (!AdjBase.TryGetValue(id, out b))
            {
                if (!HasAdj(e)) return;
                b = new Adj { margin = c.margin, cs = c.characterSpacing, ls = c.lineSpacing, size = c.enableAutoSizing ? c.fontSizeMax : c.fontSize, rot = c.rectTransform.localRotation };
                AdjBase[id] = b;
            }
            float ux = e.dx * b.size, uy = e.dy * b.size;
            var want = new Vector4(b.margin.x + ux, b.margin.y + uy, b.margin.z - ux, b.margin.w - uy);
            if (c.margin != want) c.margin = want;
            if (Math.Abs(c.characterSpacing - (b.cs + e.charSp)) > 0.001f) c.characterSpacing = b.cs + e.charSp;
            if (Math.Abs(c.lineSpacing - (b.ls + e.line)) > 0.001f) c.lineSpacing = b.ls + e.line;
            // 傾き（日記のタブの見出しなど）。rot は画面で時計回りが正の度（Unity の z 回転は反時計回りが正なので符号を逆に）
            var r = b.rot * Quaternion.Euler(0f, 0f, -e.rot);
            if (Quaternion.Angle(c.rectTransform.localRotation, r) > 0.01f) c.rectTransform.localRotation = r;
        }

        // 表示された字の部品の控え。FindObjectsOfType は読み込まれた物を全部たどるので 1 回 約 28ms かかり、毎秒 1 回コマ落ちしていた
        //   （調べる処理のほうは 1ms 未満）。表示されたとき（OnEnable）に覚えておき、見回りはこの控えだけを見る。
        //   全部を探すのは、設定の読み込み・F9・止める／戻すのときだけ（Rescan）
        static readonly HashSet<TMP_Text> Live = new HashSet<TMP_Text>();
        static readonly List<TMP_Text> ScanBuf = new List<TMP_Text>();
        static void Rescan()
        {
            if (_asset == null) return;
            using var _prof = Prof.S("ElementFonts.Rescan");
            int n = 0;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<TMP_Text>()) { Live.Add(c); Apply(c); n++; }
            Prof.Count("ElementFonts.Rescan.件数", n);
        }

        // 1 秒ごとの見回り（ゲームがフォントを付け直したとき用）。1 フレームに ScanBudgetMs までずつ、何フレームかに分けて調べる
        const double ScanBudgetMs = 0.5;
        static int ScanSome(int i)
        {
            using var _prof = Prof.S("見回り.分けて");
            long end = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(ScanBudgetMs / 1000.0 * System.Diagnostics.Stopwatch.Frequency);
            int scanned = 0, active = 0;
            while (i < ScanBuf.Count)
            {
                var c = ScanBuf[i++];
                scanned++;
                try { if (c != null && c.gameObject.activeInHierarchy) { active++; Apply(c); } } catch (Exception e) { Log("見回りで失敗 " + e.Message); }
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= end) break;
            }
            Prof.Count("見回り.走査", scanned);
            Prof.Count("見回り.有効", active);
            return i;
        }
        static void ScanList()
        {
            using var _prof = Prof.S("見回り.控え");
            Live.RemoveWhere(c => c == null);   // 消えた部品
            ScanBuf.Clear(); ScanBuf.AddRange(Live);
        }
        internal static IEnumerator Watch()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(1f);
                if (_asset == null) continue;
                ScanList();
                for (int i = 0; i < ScanBuf.Count;)
                {
                    i = ScanSome(i);
                    if (i < ScanBuf.Count) yield return null;
                }
            }
        }
    }
}
