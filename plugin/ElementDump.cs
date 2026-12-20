// 要素の書き出し用の設定（入り切りできる。既定は切）
// 要素ごとにフォントを付け替えるため、ゲームの画面の字の部品（TextMeshPro と uGUI の Text）が
// どの親の下にあるかの一覧を書き出す。
//   [ElementDump] Enabled = true のときだけ動く
//   起動してから IntervalSeconds ごとに、表示中の字の部品を全部見る（ヘッドホン・詩・タイトルの画面を拾う）
//   確認用の自動操作（AutoCheck）が日記のタブを開くたびにも見る（場面の名前は「日記_<タブ>」）
//   出力: BepInEx\plugins\HighlandSongJa\elements_<時刻>.tsv（見るたびに書き直す。途中で止まっても残る）
//     列: 初めて見た秒 / 場面 / 部品の場所（親からの名前の列） / 型 / フォント / 大きさ / 同時に見えた数 / 字の例
//   同じ場所（数字・(Clone) を除いた名前の列）＋同じフォントは 1 行にまとめる
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HighlandSongJa
{
    static class ElementDump
    {
        internal static ConfigEntry<bool> Enabled;
        static ConfigEntry<float> Interval;
        static ConfigEntry<float> Duration;

        class Row { public float T; public string Scene, Label, Path, Type, Font; public float Size; public int Count; public string Sample; }
        static readonly Dictionary<string, Row> Rows = new Dictionary<string, Row>();
        static readonly List<string> Order = new List<string>();
        static string _out;
        static float _t0;

        internal static void Bind(ConfigFile cfg, string dir)
        {
            Enabled = cfg.Bind("ElementDump", "Enabled", false, "要素の書き出し: 画面の字の部品の親・フォントの一覧を elements_<時刻>.tsv に書く");
            Interval = cfg.Bind("ElementDump", "IntervalSeconds", 2f, "起動してから何秒ごとに見るか");
            Duration = cfg.Bind("ElementDump", "DurationSeconds", 400f, "起動してから何秒まで見るか（日記のタブは自動操作のときいつでも見る）");
            _out = Path.Combine(dir, "elements_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".tsv");
        }

        internal static IEnumerator Run()
        {
            _t0 = Time.unscaledTime;
            while (Time.unscaledTime - _t0 < Duration.Value)
            {
                Snapshot("起動後");
                yield return new WaitForSecondsRealtime(Interval.Value);
            }
            Debug.Log("HighlandSongJa ElementDump: 定期の書き出しを終えた " + Rows.Count + " 行");
        }

        static readonly Regex Num = new Regex(@"\s*\(\d+\)|\(Clone\)|\d+");

        static string DumpPath(Transform t)
        {
            string p = PathOf(t, false), m = ElementFonts.MatchPath(t);
            // MatchPath は (Clone) を残すので、読み替えたときだけ頭を差し替える
            const string D = "UI/DialogueUI/Dialogue/";
            return m.StartsWith("UI/DialogueUI/Dialogue@クリア/") && p.StartsWith(D) ? "UI/DialogueUI/Dialogue@クリア/" + p.Substring(D.Length) : p;
        }

        static string PathOf(Transform t, bool norm)
        {
            var names = new List<string>();
            for (; t != null; t = t.parent) names.Add(norm ? Num.Replace(t.name, "#") : t.name);
            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        static string Clean(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ");
            return s.Length > 60 ? s.Substring(0, 60) + "…" : s;
        }

        // 表示中（activeInHierarchy）の字の部品を全部見て、まだ無い（場所＋フォント）を足す
        internal static void Snapshot(string label)
        {
            if (!Enabled.Value) return;
            try
            {
                float t = Time.unscaledTime - _t0;
                var scenes = new List<string>();
                for (int i = 0; i < SceneManager.sceneCount; i++) scenes.Add(SceneManager.GetSceneAt(i).name);
                string scene = string.Join(",", scenes.ToArray());
                var seen = new Dictionary<string, int>();
                int added = 0;
                foreach (var c in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                    added += Add(c.transform, c.GetType().Name, c.font != null ? c.font.name : "(なし)", c.fontSize, c.text, t, scene, label, seen);
                foreach (var c in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>())
                    added += Add(c.transform, "UI.Text", c.font != null ? c.font.name : "(なし)", c.fontSize, c.text, t, scene, label, seen);
                foreach (var kv in seen) if (Rows[kv.Key].Count < kv.Value) Rows[kv.Key].Count = kv.Value;
                if (added > 0 || label != "起動後")
                {
                    Write();
                    Debug.Log($"HighlandSongJa ElementDump: {label} {t:F0} 秒 新しい部品 {added}（計 {Rows.Count}）");
                }
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa ElementDump: " + e); }
        }

        static int Add(Transform tr, string type, string font, float size, string text, float t, string scene, string label, Dictionary<string, int> seen)
        {
            string key = PathOf(tr, true) + "\t" + font;
            int n; seen.TryGetValue(key, out n); seen[key] = n + 1;
            Row r;
            if (Rows.TryGetValue(key, out r))
            {
                if (r.Sample.Trim().Length == 0 && !string.IsNullOrEmpty(text)) r.Sample = Clean(text);
                return 0;
            }
            Rows[key] = new Row { T = t, Scene = scene, Label = label, Path = PathOf(tr, false), Type = type, Font = font, Size = size, Count = 1, Sample = Clean(text) };
            Order.Add(key);
            return 1;
        }

        // font_tryout の場面用: 画面を撮り、同じ瞬間に映っている TMP の字の部品を全部書く
        //   F11（いつでも）と自動確認の撮影で呼ぶ。出力は <png と同じ名前>.tsv（UTF-8）。座標は画面の左上が 0（png と同じ px）
        //   列: 部品の場所 / フォント / 大きさ（実際） / 揃え / 色 RGBA / 見える濃さ / 折り返し / 四角 x0 y0 x1 y1（RectTransform）
        //       / 字の範囲 x0 y0 x1 y1（textBounds） / 行（各行の 左 右 ベースライン 上 下 字 を | で区切る） / 字（全文）
        //       / px/単位（画面の px ÷ 部品の単位） / 傾き（度） / 最大の大きさ（自動で縮めるときは fontSizeMax）
        //       / 隠れ（字の中心で当たり判定して、いちばん上が別の Canvas の部品ならその場所。空なら見えている）
        // 別の描き先（RenderTexture）に描かれた字（日記の中身）: その描き先を貼っている部品を通して画面の位置にする
        //   貼っている部品: RawImage（uvRect）と、日記のページ JournalPage（左は uv 0〜0.5、右は 0.5〜1。JournalPage.OnPopulateMesh）
        //   rtPx は描き先の px（左下が 0）。uv が入る部品を使う。見つからなければそのまま返す
        static Vector2 ThroughRawImage(RenderTexture rt, Vector2 rtPx)
        {
            var uv = new Vector2(rtPx.x / rt.width, rtPx.y / rt.height);
            foreach (var g in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>())
            {
                if (!g.isActiveAndEnabled || g.mainTexture != rt) continue;
                Rect u;
                var ri = g as UnityEngine.UI.RawImage;
                var jp = g as JournalPage;
                if (ri != null) u = ri.uvRect;
                else if (jp != null) u = new Rect(jp.isRightPage ? 0.5f : 0f, 0f, 0.5f, 1f);
                else continue;
                if (uv.x < u.xMin - 0.001f || uv.x > u.xMax + 0.001f || uv.y < u.yMin - 0.001f || uv.y > u.yMax + 0.001f) continue;
                var r = g.rectTransform.rect;
                var local = new Vector3(r.xMin + (uv.x - u.xMin) / u.width * r.width, r.yMin + (uv.y - u.yMin) / u.height * r.height);
                var cv = g.canvas;
                Camera c2 = cv == null || cv.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.worldCamera;
                return RectTransformUtility.WorldToScreenPoint(c2, g.rectTransform.TransformPoint(local));
            }
            return rtPx;
        }

        // 描き先（RenderTexture）がどこかに貼られて見えているか（日記の次のページ用の描き先などは見えていない）
        static bool Displayed(RenderTexture rt)
        {
            foreach (var g in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>())
                if (g.isActiveAndEnabled && g.mainTexture == rt && (g is UnityEngine.UI.RawImage || g is JournalPage)) return true;
            return false;
        }

        // 字の中心の点で UI の当たり判定をして、いちばん上の部品が別の Canvas（手前の画面）なら、その部品の場所を返す（隠れている）
        //   描き先（RenderTexture）の字は調べない（貼っているページが手前にあるので）
        static readonly List<UnityEngine.EventSystems.RaycastResult> _hits = new List<UnityEngine.EventSystems.RaycastResult>();
        static string HiddenBy(TMP_Text c, Vector2 unityScreen)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es == null || c.canvas == null) return "";
            _hits.Clear();
            es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = unityScreen }, _hits);
            if (_hits.Count == 0) return "";
            // 調整画面の字が、見えていない日記のページの背景の下と判定された → 見えない部品（濃さがほぼ 0）は飛ばし、見える最初の部品で決める
            foreach (var h in _hits)
            {
                var top = h.gameObject;
                if (top == null || VisibleAlpha(top) < 0.05f) continue;
                var tc = top.GetComponentInParent<Canvas>();
                if (tc == null || tc.rootCanvas == c.canvas.rootCanvas) return "";
                // 調整画面の字に当たり判定の部品が無く、後ろのタイトルの背景・日記のページ（描き先に描く画面）が
                //   いちばん上として返った → 描き先に描く画面は飛ばし、字の画面より手前に描かれる画面のときだけ隠れとする
                var other = tc.rootCanvas;
                if (other.renderMode != RenderMode.ScreenSpaceOverlay && other.worldCamera != null && other.worldCamera.targetTexture != null) continue;
                if (DrawOrder(other) <= DrawOrder(c.canvas.rootCanvas)) return "";
                return PathOf(top.transform, false);
            }
            return "";
        }

        // 画面（Canvas）の描く順の目安: 重ね（overlay）は手前、次に並びの層・並びの番号
        static long DrawOrder(Canvas cv)
        {
            long v = (long)SortingLayer.GetLayerValueFromID(cv.sortingLayerID) * 100000L + cv.sortingOrder;
            if (cv.renderMode == RenderMode.ScreenSpaceOverlay) v += 1L << 40;
            return v;
        }

        // 部品の見た目の濃さ: 絵の色の濃さ × 親の CanvasGroup の濃さ（ignoreParentGroups まで）
        static float VisibleAlpha(GameObject g)
        {
            float a = 1f;
            var gr = g.GetComponent<UnityEngine.UI.Graphic>();
            if (gr != null) a *= gr.color.a;
            for (var t = g.transform; t != null; t = t.parent)
            {
                var cg = t.GetComponent<CanvasGroup>();
                if (cg == null || !cg.enabled) continue;
                a *= cg.alpha;
                if (cg.ignoreParentGroups) break;
            }
            return a;
        }

        // <link="縮"> のある字だけ: 字ごとの位置（font_tryout がカタカナの部分だけ描き直すため）
        //   1 字ずつ「字 印の中か(1/0) 送りの始まりx 送りの終わりx ベースラインy 形の四角 x0 y0 x1 y1（縮めたあとの頂点）」を | で区切る。座標は画面
        static string PerChar(TMP_Text c, Func<Vector3, Vector2> scr)
        {
            var ti = c.textInfo;
            if (ti == null || ti.linkCount == 0) return "";
            var inLink = new HashSet<int>();
            for (int L = 0; L < ti.linkCount; L++)
            {
                var li = ti.linkInfo[L];
                var id = li.GetLinkID();
                if (id == null || !id.StartsWith("縮")) continue;
                for (int k = li.linkTextfirstCharacterIndex; k < li.linkTextfirstCharacterIndex + li.linkTextLength; k++) inLink.Add(k);
            }
            if (inLink.Count == 0) return "";
            var parts = new List<string>();
            for (int k = 0; k < ti.characterCount; k++)
            {
                var ci = ti.characterInfo[k];
                var o = scr(new Vector3(ci.origin, ci.baseLine)); var a = scr(new Vector3(ci.xAdvance, ci.baseLine));
                string quad = "0 0 0 0";
                if (ci.isVisible)
                {
                    var v = ti.meshInfo[ci.materialReferenceIndex].vertices;
                    var p0 = scr(v[ci.vertexIndex]); var p2 = scr(v[ci.vertexIndex + 2]);
                    quad = $"{Mathf.Min(p0.x, p2.x):F1} {Mathf.Min(p0.y, p2.y):F1} {Mathf.Max(p0.x, p2.x):F1} {Mathf.Max(p0.y, p2.y):F1}";
                }
                string ch = ci.character == '|' ? "｜" : ci.character == ' ' ? "␣" : ci.character.ToString();
                parts.Add($"{ch} {(inLink.Contains(k) ? 1 : 0)} {o.x:F1} {a.x:F1} {o.y:F1} {quad}");
            }
            return string.Join("|", parts.ToArray());
        }

        // 字の本当の色は 色（頂点の色）× 材質の字の色（_FaceColor）。日記の全般のメニューは色が白で、材質の色が黒・朱
        //   （JournalController.OnSystemItemHighlightChanged が選ばれているかで材質を替える）。材質に字の色が無ければ空
        static string FaceColor(TMP_Text c)
        {
            var m = c.fontSharedMaterial;
            if (m == null || !m.HasProperty(ShaderUtilities.ID_FaceColor)) return "";
            Color32 f = m.GetColor(ShaderUtilities.ID_FaceColor);
            return $"{f.r} {f.g} {f.b} {f.a}";
        }

        internal static void ShotSheet(string png)
        {
            try
            {
                ScreenCapture.CaptureScreenshot(png);
                var sb = new StringBuilder();
                sb.Append("部品の場所\tフォント\t大きさ\t揃え\t色\t濃さ\t折り返し\t四角\t字の範囲\t行\t字\tpx/単位\t傾き\t最大の大きさ\t隠れ\t太字\t字ごと\t面の色\t要素の値\n");
                float H = Screen.height;
                foreach (var c in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                {
                    if (!c.isActiveAndEnabled || string.IsNullOrEmpty(c.text)) continue;
                    var canvas = c.canvas;
                    Camera cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                    if (canvas == null && c is TextMeshPro) cam = Camera.main;
                    float alpha = c.color.a * (c.canvasRenderer != null ? c.canvasRenderer.GetInheritedAlpha() : 1f);
                    if (alpha < 0.02f) continue;
                    bool viaRt = cam != null && cam.targetTexture != null;
                    if (viaRt && !Displayed(cam.targetTexture)) continue;   // 見えていない描き先の字は書かない
                    Func<Vector3, Vector2> scr = p =>
                    {
                        var w = c.transform.TransformPoint(p);
                        var s = RectTransformUtility.WorldToScreenPoint(cam, w);
                        if (cam != null && cam.targetTexture != null) s = ThroughRawImage(cam.targetTexture, s);
                        return new Vector2(s.x, H - s.y);
                    };
                    Func<Vector2, Vector2, string> box = (a, b) =>
                        $"{Mathf.Min(a.x, b.x):F0} {Mathf.Min(a.y, b.y):F0} {Mathf.Max(a.x, b.x):F0} {Mathf.Max(a.y, b.y):F0}";
                    var r = c.rectTransform.rect;
                    string rect = box(scr(new Vector3(r.xMin, r.yMin)), scr(new Vector3(r.xMax, r.yMax)));
                    var tb = c.textBounds;
                    string tbs = box(scr(tb.min), scr(tb.max));
                    var lines = new List<string>();
                    var ti = c.textInfo;
                    for (int i = 0; ti != null && i < ti.lineCount && i < ti.lineInfo.Length; i++)
                    {
                        var li = ti.lineInfo[i];
                        if (li.characterCount <= 0) continue;
                        var s = new StringBuilder();
                        for (int k = li.firstCharacterIndex; k <= li.lastCharacterIndex && k < ti.characterCount; k++) s.Append(ti.characterInfo[k].character);
                        var bl = scr(new Vector3(li.lineExtents.min.x, li.baseline));
                        var br = scr(new Vector3(li.lineExtents.max.x, li.baseline));
                        var top = scr(new Vector3(0, li.ascender)); var bot = scr(new Vector3(0, li.descender));
                        lines.Add($"{bl.x:F0} {br.x:F0} {bl.y:F0} {top.y:F0} {bot.y:F0} {s.ToString().Replace("|", "｜").Replace("\n", "").Replace("\t", " ")}");
                    }
                    // 画面の px と部品の単位の比・字の傾き（度。0 が水平）
                    var o0 = scr(Vector3.zero); var o1 = scr(new Vector3(100f, 0f));
                    float ppu = (o1 - o0).magnitude / 100f;
                    float ang = Mathf.Atan2(o1.y - o0.y, o1.x - o0.x) * Mathf.Rad2Deg;
                    string hidden = "";
                    if (!viaRt)
                    {
                        var cw = c.transform.TransformPoint(tb.center);
                        hidden = HiddenBy(c, RectTransformUtility.WorldToScreenPoint(cam, cw));
                    }
                    Color32 col = c.color;
                    sb.Append(DumpPath(c.transform)).Append('\t')   // クリアのダイアログは @クリア の場所（ElementFonts.MatchPath）
                      .Append(c.font != null ? c.font.name : "(なし)").Append('\t')
                      .Append(c.fontSize.ToString("F1")).Append('\t')
                      .Append(c.alignment).Append('\t')
                      .Append($"{col.r} {col.g} {col.b} {col.a}").Append('\t')
                      .Append(alpha.ToString("F2")).Append('\t')
                      .Append(c.enableWordWrapping ? "1" : "0").Append('\t')
                      .Append(rect).Append('\t').Append(tbs).Append('\t')
                      .Append(string.Join("|", lines.ToArray())).Append('\t')
                      .Append(c.text.Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ")).Append('\t')
                      .Append(ppu.ToString("F4")).Append('\t').Append(ang.ToString("F1")).Append('\t')
                      .Append((c.enableAutoSizing ? c.fontSizeMax : c.fontSize).ToString("F1")).Append('\t')
                      .Append(hidden).Append('\t')
                      .Append((c.fontStyle & FontStyles.Bold) != 0 ? "1" : "0").Append('\t')
                      .Append(PerChar(c, scr)).Append('\t')
                      .Append(FaceColor(c)).Append('\t')
                      .Append(ElementFonts.ShotNote(c)).Append('\n');   // 撮ったときの要素の名前と値（font_tryout が使う）
                }
                File.WriteAllText(Path.ChangeExtension(png, ".tsv"), sb.ToString(), new UTF8Encoding(true));
                Debug.Log("HighlandSongJa 場面を撮った " + png);
            }
            catch (Exception e) { Debug.LogError("HighlandSongJa ShotSheet: " + e); }
        }

        static void Write()
        {
            var sb = new StringBuilder();
            sb.Append("秒\t場面\tシーン\t部品の場所\t型\tフォント\t大きさ\t同時に見えた数\t字の例\n");
            foreach (var k in Order)
            {
                var r = Rows[k];
                sb.Append($"{r.T:F0}\t{r.Label}\t{r.Scene}\t{r.Path}\t{r.Type}\t{r.Font}\t{r.Size:F0}\t{r.Count}\t{r.Sample}\n");
            }
            File.WriteAllText(_out, sb.ToString(), new UTF8Encoding(true));
        }
    }
}
