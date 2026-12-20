// 地図の画像を DXT5 にして自前で差し替える（XUnity の画像の差し替えの置き換え）。
// わけ: XUnity は PNG を RGBA（1 枚 16MB、元は DXT5 で 4MB）に広げて差し替えるので、メモリが増え（97 枚で約 1.5GB）、
//       曲が始まるころに約 3 秒止まっていた（差し替えを止めると消えた）。
// やり方:
//   ゲームは起動の読み込みで Map.LoadAll（Resources.LoadAll<Map>("Maps")）を呼び、地図の画像（2048×2048・DXT5・ミップなし・読めない）をずっと持つ。
//   その後に、maps\<画像名>.dds（tools/install_textures.py が作る。上下反転済みの DXT5、ミップなし）を読み、
//   同じ形式の一時的な画像に入れて、Graphics.CopyTexture で元の画像の中身（GPU 側）を書き換える。
//   画像のオブジェクトはゲームのものをそのまま使うので、ゲームの参照は変わらず、メモリも増えない。
//   1 フレームに PerFrame 枚ずつ（起動の読み込みの間に終わる）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace HighlandSongJa
{
    [HarmonyPatch]
    internal static class MapTextures
    {
        const int PerFrame = 4;
        static string _dir;
        static readonly HashSet<int> Done = new HashSet<int>();   // 差し替えた画像（instance id）。Map.LoadAll がまた呼ばれても二度しない

        internal static void Bind(string pluginDir) { _dir = Path.Combine(pluginDir, "maps"); }

        [HarmonyPatch(typeof(Map), nameof(Map.LoadAll))]
        [HarmonyPostfix]
        static void AfterLoadAll()
        {
            try
            {
                if (_dir == null || !Directory.Exists(_dir)) { Plugin.I.Info("地図の画像: maps フォルダが無いので差し替えない"); return; }
                if ((SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0) { Plugin.I.Info("地図の画像: この PC では CopyTexture が使えないので差し替えない"); return; }
                Runner.Co(Replace(Map.all));
            }
            catch (Exception e) { Plugin.I.Info("地図の画像: 差し替えを始められなかった " + e); }
        }

        static IEnumerator Replace(Map[] maps)
        {
            var total = Stopwatch.StartNew();
            long busyTicks = 0, worstTicks = 0;
            int n = 0, inFrame = 0;
            var skipped = new List<string>();
            foreach (var map in maps ?? new Map[0])
            {
                var tex = map != null && map.sprite != null ? map.sprite.texture : null;
                if (tex == null || Done.Contains(tex.GetInstanceID())) continue;
                var path = Path.Combine(_dir, tex.name + ".dds");
                if (!File.Exists(path)) continue;
                var sw = Stopwatch.StartNew();
                string why = null;
                try { why = CopyInto(tex, path); }
                catch (Exception e) { why = e.Message; }
                sw.Stop(); busyTicks += sw.ElapsedTicks; worstTicks = Math.Max(worstTicks, sw.ElapsedTicks);
                if (why == null) { Done.Add(tex.GetInstanceID()); n++; }
                else skipped.Add(tex.name + "（" + why + "）");
                if (++inFrame >= PerFrame) { inFrame = 0; yield return null; }
            }
            double ms = 1000.0 / Stopwatch.Frequency;
            Plugin.I.Info($"地図の画像: {n} 枚を差し替えた（処理 {busyTicks * ms:F0}ms、1 枚で最長 {worstTicks * ms:F1}ms、終わるまで {total.ElapsedMilliseconds}ms）"
                          + (skipped.Count > 0 ? " 差し替えなかった: " + string.Join("、", skipped.ToArray()) : ""));
        }

        // 差し替えたら null、できなければわけ
        static string CopyInto(Texture2D tex, string path)
        {
            var b = File.ReadAllBytes(path);
            if (b.Length < 128 || b[0] != 'D' || b[1] != 'D' || b[2] != 'S' || b[3] != ' ') return "DDS ではない";
            int h = BitConverter.ToInt32(b, 12), w = BitConverter.ToInt32(b, 16);
            string fourcc = System.Text.Encoding.ASCII.GetString(b, 84, 4);
            if (fourcc != "DXT5") return "DXT5 ではない（" + fourcc + "）";
            int size = Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16;
            if (b.Length - 128 < size) return "データが足りない";
            if (tex.format != TextureFormat.DXT5 || tex.width != w || tex.height != h || tex.mipmapCount != 1)
                return $"元の画像の形が違う（{tex.width}×{tex.height} {tex.format} ミップ {tex.mipmapCount}）";
            var src = new Texture2D(w, h, TextureFormat.DXT5, false);
            var pin = GCHandle.Alloc(b, GCHandleType.Pinned);
            try { src.LoadRawTextureData(pin.AddrOfPinnedObject() + 128, size); }
            finally { pin.Free(); }
            src.Apply(false, true);              // GPU へ送り、CPU 側の写しは捨てる
            Graphics.CopyTexture(src, tex);      // 元の画像の中身を書き換える（GPU 側だけ。元の画像も CPU 側の写しを持たない）
            UnityEngine.Object.Destroy(src);
            return null;
        }
    }
}
