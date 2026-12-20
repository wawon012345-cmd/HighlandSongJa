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
        const float StopSeconds = 0.1f;

        internal static void Tick()
        {
            if (_path == null) return;
            float now = Time.realtimeSinceStartup;
            float dt = Time.unscaledDeltaTime;
            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(GC.MaxGeneration);
            if (_gc0 < 0) { _gc0 = gc0; _gc1 = gc1; _gcSec0 = gc0; }
            bool stop = dt >= StopSeconds && _t0 >= 0;
            string frame = Prof.FrameFlush(stop);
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
                File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss") + "\t" + now.ToString("F1") + "\t" + (_maxDt * 1000f).ToString("F0") + "\t" + "GC " + (gc0 - _gcSec0) + "  " + Prof.Flush() + "\n", new UTF8Encoding(false));
            }
            catch (Exception e) { Debug.LogWarning("HighlandSongJa Perf: " + e.Message); _path = null; }
            _gcSec0 = gc0;
            _maxDt = 0f;
        }
    }
}
#endif
