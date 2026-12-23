// ゲームの重さの切り分け用の記録
// FPS・メモリの記録は単機能 MOD の HighlandSongPerfLog（HighlandSongMods/PerfLog）に任せて、ここからは外した。
//   ここに残すのは、このプラグインの処理ごとの時間（Prof）を 1 秒ごとに prof_<起動時刻>.tsv に書くことだけ。
//   開発版だけ: `dotnet build -c Release -p:Prof=true` で組み立てたときだけ入る（印 HSJ_PROF）。配る版には入らず、設定 [Perf] も出ない
#if HSJ_PROF
using System;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace HighlandSongJa
{
    static class Perf
    {
        internal static ConfigEntry<bool> Enabled;
        static string _path;
        internal static string FilePath { get { return _path; } }
        static float _t0 = -1f, _next;
        static float _maxDt;

        internal static void Bind(ConfigFile cfg, string dir)
        {
            Enabled = cfg.Bind("Perf", "Enabled", false, "開発版だけ: 1 秒ごとに このプラグインの処理ごとの時間を perf\\prof_<起動時刻>.tsv に書く（FPS・メモリは HighlandSongPerfLog で測る）");
            if (!Enabled.Value) return;
            var d = Path.Combine(dir, "perf");
            Directory.CreateDirectory(d);
            _path = Path.Combine(d, "prof_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".tsv");
            File.WriteAllText(_path, "時刻\t起動からの秒\t一番長い画面ms\t処理ごとの 合計ms/一番長いms/回数\n", new UTF8Encoding(false));
        }

        // 止まりの原因: 0.1 秒以上かかったフレームは、そのフレームの内訳（Prof）とゴミ集め（GC）の回数を stops_<起動時刻>.tsv に書く
        static string _stopsPath;
        static int _gc0 = -1, _gc1, _gcSec0 = -1;
        static long _mem0 = -1;
        static float _nextAtlas = 30f;
        const float StopSeconds = 0.1f;

        // 場面ごとのフレーム時間: 「B でスプリント」を待っている間（RunTrack.readyToSprint）と、曲の状態（RunTrack._state）ごとに数える。
        //   dt は 1 つ前のフレームの長さなので、1 つ前のフレームで見た場面に足す
        static RunTrack _track; static float _nextTrack;
        static readonly System.Reflection.FieldInfo StateField = HarmonyLib.AccessTools.Field(typeof(RunTrack), "_state");
        static string _scene;
        static void Scene(float dt)
        {
            if (_scene != null) Prof.Add(_scene, (long)(dt * System.Diagnostics.Stopwatch.Frequency));
            float now = Time.realtimeSinceStartup;
            if (_track == null && now >= _nextTrack) { _nextTrack = now + 1f; _track = UnityEngine.Object.FindObjectOfType<RunTrack>(); }
            var jc = MonoSingleton<JournalController>.instance; var lc = MonoSingleton<LatencyCalibrator>.instance;
            _scene = lc != null && lc.visible ? "場面.ジャンプの調整" : jc != null && jc.visible ? "場面.日記"
                   : _track == null ? null : _track.readyToSprint ? "場面.スプリント待ち" : "場面.曲 " + StateField?.GetValue(_track);
        }

        static float _nextNotes = 30f;
        static void WriteNotes(float now)
        {
            if (now < _nextNotes) return;
            _nextNotes = now + 30f;
            var sb = new StringBuilder();
            foreach (var kv in Prof.Notes)
                sb.Append(DateTime.Now.ToString("HH:mm:ss")).Append('\t').Append(now.ToString("F1")).Append('\t').Append(kv.Value.Count).Append('\t').Append(kv.Key).Append('\t')
                  .Append((kv.Value.Example ?? "").Replace("\r", "").Replace("\n", "⏎").Replace("\t", " ")).Append('\n');
            Prof.Notes.Clear();
            var p = _path.Replace("prof_", "notes_");
            if (!File.Exists(p)) File.WriteAllText(p, "時刻\t起動からの秒\t30 秒の回数\t部品\t飛ばせなかった理由\t最後の例\n", new UTF8Encoding(false));
            File.AppendAllText(p, sb.ToString(), new UTF8Encoding(false));
        }

        internal static void Tick()
        {
            if (_path == null) return;
            float now = Time.realtimeSinceStartup;
            float dt = Time.unscaledDeltaTime;
            Scene(dt);
            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(GC.MaxGeneration);
            if (_gc0 < 0) { _gc0 = gc0; _gc1 = gc1; _gcSec0 = gc0; }
            // GC が起きたフレームの長さ（GC 1 回でどれだけ止まるか）。回数が変わったのを見るのは次のフレームなので、dt（1 つ前のフレーム）を足す
            if (gc0 != _gc0) Prof.Add("GC.起きたフレーム", (long)(dt * System.Diagnostics.Stopwatch.Frequency));
            // ゲーム全体（このプラグインも含む）で 1 フレームに増えた C# のメモリ。GC が起きたフレームは負になり数えない
            long mem = GC.GetTotalMemory(false);
            if (_mem0 >= 0 && mem > _mem0) Prof.AddBytes("ゲーム全体", mem - _mem0);
            _mem0 = mem;
            // 自前のフォントの字の画像（4096×4096）がどれだけ埋まっているか: 60 秒ごとに atlas_*.tsv へ
            if (now >= _nextAtlas) { _nextAtlas = now + 60f; ElementFonts.AtlasReport(_path.Replace("prof_", "atlas_"), now); }
            bool stop = dt >= StopSeconds && _t0 >= 0;
            string frame = Prof.FrameFlush(stop || PageTurns.Wants);
            PageTurns.Tick(now, dt, gc0 - _gc0, frame);   // 日記のページめくりの記録（1 フレームに 1 行）
            if (stop)
            {
                try
                {
                    if (_stopsPath == null)
                    {
                        _stopsPath = _path.Replace("prof_", "stops_");
                        File.WriteAllText(_stopsPath, "時刻\t起動からの秒\tフレームms\tGC（世代0）\tGC（全体）\tこのプラグインと TextMeshPro の処理の 合計ms/一番長いms/回数\n", new UTF8Encoding(false));
                    }
                    File.AppendAllText(_stopsPath, DateTime.Now.ToString("HH:mm:ss.fff") + "\t" + now.ToString("F2") + "\t" + (dt * 1000f).ToString("F0") + "\t" + (gc0 - _gc0) + "\t" + (gc1 - _gc1) + "\t" + frame + "\n", new UTF8Encoding(false));
                }
                catch (Exception e) { Debug.LogWarning("HighlandSongJa Perf（止まり）: " + e.Message); }
            }
            _gc0 = gc0; _gc1 = gc1;
            if (_t0 < 0) { _t0 = now; _next = now + 1f; }
            _maxDt = Mathf.Max(_maxDt, dt);
            if (now < _next) return;
            _next = now + 1f;
            try
            {
                using (Prof.S("Perf.書く"))
                {
                    WriteNotes(now);
                    File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss") + "\t" + now.ToString("F1") + "\t" + (_maxDt * 1000f).ToString("F0") + "\t" + "GC " + (gc0 - _gcSec0) + "  " + Prof.Flush() + "\n", new UTF8Encoding(false));
                }
            }
            catch (Exception e) { Debug.LogWarning("HighlandSongJa Perf: " + e.Message); _path = null; }
            _gcSec0 = gc0;
            _maxDt = 0f;
        }
    }
}
#endif
