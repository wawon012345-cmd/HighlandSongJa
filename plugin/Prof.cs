// 重さの切り分け: 翻訳 MOD を外すと、1 秒ごとの一番長いフレームが 67〜83ms → 33ms に下がった
//   （HighlandSongInputFix の measure_20261212_011526/011828/012209）。どの処理が時間を使っているかを、処理ごとに 1 秒ずつ数える。
//   使い方: メソッドの最初に `using var _p = Prof.S("名前");`。Perf.Tick が 1 秒ごとに perf\prof_<起動時刻>.tsv に書く
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

// 開発版（印 HSJ_PROF）だけ数える。配る版では S() は何もしない空の入れ物を返す（時計も表も使わない）
namespace HighlandSongJa
{
#if !HSJ_PROF
    static class Prof
    {
        internal struct Scope : System.IDisposable { public void Dispose() { } }
        internal static Scope S(string n) { return default(Scope); }
    }
#else
    static class Prof
    {
        internal class Acc { public long Total, Max; public int Count; }
        internal static readonly Dictionary<string, Acc> Accs = new Dictionary<string, Acc>();
        // 止まりの原因: 1 フレームぶんの内訳も数える（止まったフレームだけ Perf が書き出す）
        internal static readonly Dictionary<string, Acc> FrameAccs = new Dictionary<string, Acc>();
        internal static readonly Stopwatch Clock = Stopwatch.StartNew();

        internal struct Scope : System.IDisposable
        {
            readonly string _n; readonly long _t0;
            public Scope(string n) { _n = n; _t0 = Clock.ElapsedTicks; }
            public void Dispose() { Add(_n, Clock.ElapsedTicks - _t0); }
        }

        internal static Scope S(string n) { return new Scope(n); }

        /// <summary>時間（Stopwatch の刻み）を名前ごとに足す。ProfHooks（TextMeshPro などの処理）からも呼ぶ</summary>
        internal static void Add(string n, long d)
        {
            Acc a;
            if (!Accs.TryGetValue(n, out a)) Accs[n] = a = new Acc();
            a.Total += d; a.Count++; if (d > a.Max) a.Max = d;
            if (!FrameAccs.TryGetValue(n, out a)) FrameAccs[n] = a = new Acc();
            a.Total += d; a.Count++; if (d > a.Max) a.Max = d;
        }

        /// <summary>1 フレームぶんの内訳を「名前 合計ms/一番長いms/回数」で返し（write が false なら数え直すだけ）、数え直す</summary>
        internal static string FrameFlush(bool write)
        {
            var sb = write ? new StringBuilder() : null;
            double k = 1000.0 / Stopwatch.Frequency;
            foreach (var kv in FrameAccs)
            {
                if (kv.Value.Count == 0) continue;
                if (write) sb.Append(kv.Key).Append(' ').Append((kv.Value.Total * k).ToString("F1")).Append('/').Append((kv.Value.Max * k).ToString("F1")).Append('/').Append(kv.Value.Count).Append("  ");
                kv.Value.Total = 0; kv.Value.Max = 0; kv.Value.Count = 0;
            }
            return write ? sb.ToString() : null;
        }

        // 「名前 合計ms/一番長いms/回数」を並べて返し、数え直す
        internal static string Flush()
        {
            var sb = new StringBuilder();
            double k = 1000.0 / Stopwatch.Frequency;
            foreach (var kv in Accs)
            {
                if (kv.Value.Count == 0) continue;
                sb.Append(kv.Key).Append(' ').Append((kv.Value.Total * k).ToString("F1")).Append('/').Append((kv.Value.Max * k).ToString("F1")).Append('/').Append(kv.Value.Count).Append("  ");
                kv.Value.Total = 0; kv.Value.Max = 0; kv.Value.Count = 0;
            }
            return sb.ToString();
        }
    }
#endif
}
