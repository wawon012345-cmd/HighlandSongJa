// 日記のページめくりがつかえる原因を確かめる記録。開発版（印 HSJ_PROF）だけ
//   日記が開いている間、1 フレームに 1 行を perf\turns_<起動時刻>.tsv に書く。ためておき、日記を閉じたとき・ゲームを終えるときにまとめて書く
//   （めくっている間に書くと、それ自体がつかえの元になるため）。1 回のめくりごとの表は tools/重さの集計.py turns が作る。
//   1 行 ＝ 前の Tick から今の Tick まで。長さ（unscaledDeltaTime）だけは 1 行あとに出る（集計側で直す）。
//   出来事: 開く／閉じる／始 <見出し> <左のページ>／速く <倍率>（めくっている途中の入力）／押 <向き>／見出し <名前>／端（これ以上めくれない）／
//           1倍へ（最後の加速から 1 秒たってゲームが速さを戻した。「めくり中」が付けば途中で遅くなった）
#if HSJ_PROF
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace HighlandSongJa
{
    static class PageTurns
    {
        static readonly AccessTools.FieldRef<JournalController, SLayout> LayoutOf = AccessTools.FieldRefAccess<JournalController, SLayout>("_layout");
        static readonly AccessTools.FieldRef<JournalController, bool> TurningOf = AccessTools.FieldRefAccess<JournalController, bool>("_pageTurnActive");
        static readonly AccessTools.FieldRef<JournalController, JournalSection> SectionOf = AccessTools.FieldRefAccess<JournalController, JournalSection>("_section");
        static readonly AccessTools.FieldRef<JournalController, int> PageOf = AccessTools.FieldRefAccess<JournalController, int>("_currentLeftPageIdx");
        static readonly AccessTools.FieldRef<JournalController, float> CoolOf = AccessTools.FieldRefAccess<JournalController, float>("_timeScalarCoolDownTimer");

        static string _path;
        static readonly StringBuilder Buf = new StringBuilder();
        static readonly StringBuilder Events = new StringBuilder();
        static readonly Dictionary<MethodBase, string> Names = new Dictionary<MethodBase, string>();
        static bool _wasOpen;

        internal static void Install(Harmony h, string profPath)
        {
            _path = profPath.Replace("prof_", "turns_");
            Application.quitting += Write;
            var J = typeof(JournalController);
            // 時間を数える処理（中で呼ぶ処理の時間も含む）
            Time(h, J, "Open", "日記.開く");
            Time(h, J, "CalculateLayoutIfNecessary", "日記.割り付け");
            Time(h, J, "CreateDoublePageContent", "日記.ページを作る");
            Time(h, J, "DestroyPageContent", "日記.ページを片付ける");
            Time(h, J, "Update", "日記.Update全体");
            Time(h, typeof(Main), "TrySave", "ゲーム.保存");
            Time(h, typeof(PlayerPrefsX), "Save", "ゲーム.設定の保存");
            Time(h, typeof(UnityEngine.UI.CanvasUpdateRegistry), "PerformUpdate", "描く前.UIの作り直し");
            Time(h, typeof(TMPro.TMP_UpdateManager), "DoRebuilds", "描く前.TMPの作り直し");
            // 出来事
            Event(h, "Open", nameof(OnOpen)); Event(h, "Close", nameof(OnClose)); Event(h, "TurnTo", nameof(OnTurnTo));
            Event(h, "TurnPage", nameof(OnPress)); Event(h, "TryChangeSection", nameof(OnSection)); Event(h, "FailedPageTurnEffect", nameof(OnEdge));
            Patch(h, J, "TurnFaster", null, nameof(OnFaster));
            h.Patch(AccessTools.Method(J, "Update"), prefix: new HarmonyMethod(typeof(Cool), nameof(Cool.Before)), postfix: new HarmonyMethod(typeof(Cool), nameof(Cool.After)));
        }

        static void Time(Harmony h, Type t, string method, string name)
        {
            var m = AccessTools.Method(t, method);
            if (m == null) { Plugin.I.Info("ページめくりの記録: " + t.Name + "." + method + " が無い"); return; }
            Names[m] = name;
            try { h.Patch(m, prefix: new HarmonyMethod(typeof(PageTurns), nameof(Pre)) { priority = Priority.First }, postfix: new HarmonyMethod(typeof(PageTurns), nameof(Post)) { priority = Priority.Last }); }
            catch (Exception e) { Plugin.I.Info("ページめくりの記録: " + method + " に付けられなかった " + e.Message); }
        }
        static void Event(Harmony h, string method, string prefix) { Patch(h, typeof(JournalController), method, prefix, null); }
        static void Patch(Harmony h, Type t, string method, string pre, string post)
        {
            try { h.Patch(AccessTools.Method(t, method), prefix: pre == null ? null : new HarmonyMethod(typeof(PageTurns), pre), postfix: post == null ? null : new HarmonyMethod(typeof(PageTurns), post)); }
            catch (Exception e) { Plugin.I.Info("ページめくりの記録: " + method + " に付けられなかった " + e.Message); }
        }

        static void Pre(out long __state) { __state = Prof.Clock.ElapsedTicks; }
        static void Post(long __state, MethodBase __originalMethod)
        {
            string n;
            if (Names.TryGetValue(__originalMethod, out n)) Prof.Add(n, Prof.Clock.ElapsedTicks - __state);
        }

        static void Ev(string s) { if (Events.Length > 0) Events.Append("、"); Events.Append(s); }
        static void OnOpen() { Ev("開く"); }
        static void OnClose() { Ev("閉じる"); }
        static void OnTurnTo(JournalSection newSection, int newLeftPageIdx) { Ev("始 " + newSection + " " + newLeftPageIdx); }
        static void OnPress(int dir) { Ev("押 " + dir); }
        static void OnSection(JournalSection newSection) { Ev("見出し " + newSection); }
        static void OnEdge() { Ev("端"); }
        static void OnFaster(JournalController __instance) { Ev("速く " + LayoutOf(__instance).timeScale.ToString("F1")); }
        // 別のクラスにするわけ: Harmony の __state は同じクラスの前と後で 1 つを共有する。Update には上の Pre／Post（long）も付くので、ここに置くとぶつかる
        static class Cool
        {
            internal static void Before(JournalController __instance, out float __state) { __state = CoolOf(__instance); }
            internal static void After(JournalController __instance, float __state)
            {
                // 閉じた・開いたときも 0 に戻るので、日記が開いたままのときだけ
                if (__state > 0f && CoolOf(__instance) <= 0f && __instance.visible && Events.ToString().IndexOf("開く", StringComparison.Ordinal) < 0)
                    Ev(TurningOf(__instance) ? "1倍へ（めくり中）" : "1倍へ");
            }
        }

        // フレームのどこで時間を使ったか: Update の始め → LateUpdate → 描き終わり → 次の Update の始め（待ちと次のフレームの初めの処理を含む）
        static long _tLate, _tEnd;
        internal static void MarkLate() { _tLate = Prof.Clock.ElapsedTicks; }
        internal static System.Collections.IEnumerator MarkEnd()
        {
            var w = new WaitForEndOfFrame();
            while (true) { yield return w; _tEnd = Prof.Clock.ElapsedTicks; }
        }
        static long _tUpdate;

        /// <summary>このフレームを書くか（日記が開いている・いま閉じた・開いた）。Perf.Tick が内訳を作る前に聞く</summary>
        internal static bool Wants { get { return _path != null && (_wasOpen || Events.Length > 0 || Open); } }
        static bool Open { get { return MonoSingleton<JournalController>.isInstantiated && MonoSingleton<JournalController>.instance.visible; } }

        internal static void Tick(float now, float dt, int gc, string frame)
        {
            if (_path == null) return;
            long t = Prof.Clock.ElapsedTicks;
            if (Wants && MonoSingleton<JournalController>.isInstantiated)
            {
                double k = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                var j = MonoSingleton<JournalController>.instance;
                Buf.Append(now.ToString("F3")).Append('\t').Append((dt * 1000f).ToString("F1")).Append('\t').Append(SectionOf(j)).Append('\t').Append(PageOf(j)).Append('\t')
                   .Append(TurningOf(j) ? 1 : 0).Append('\t').Append(LayoutOf(j).timeScale.ToString("F1")).Append('\t').Append(Events).Append('\t')
                   .Append(((_tLate - _tUpdate) * k).ToString("F1")).Append('\t').Append(((_tEnd - _tLate) * k).ToString("F1")).Append('\t').Append(((t - _tEnd) * k).ToString("F1")).Append('\t')
                   .Append(gc).Append('\t').Append(frame).Append('\n');
            }
            Events.Length = 0;
            bool open = Open;
            if (_wasOpen && !open) Write();
            _wasOpen = open;
            _tUpdate = t;
        }

        static void Write()
        {
            if (_path == null || Buf.Length == 0) return;
            try
            {
                if (!File.Exists(_path)) File.WriteAllText(_path, "起動からの秒\tフレームms\t見出し\t左のページ\tめくり中\t倍率\t出来事\tUpdate～LateUpdate ms\t描画 ms\t次のUpdateまで ms\tGC\t処理の 合計ms/一番長いms/回数\n", new UTF8Encoding(false));
                File.AppendAllText(_path, Buf.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e) { Debug.LogWarning("HighlandSongJa ページめくりの記録: " + e.Message); }
            Buf.Length = 0;
        }
    }
}
#endif
