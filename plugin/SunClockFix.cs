// 左上の時間帯表示（SunClock）が訳で消える・毎フレーム作り直される不具合の直し
//   SunClock.UpdateLayout は毎フレーム「_currentLabel.textMeshPro.text != 英語」を比べる。
//   XUnity が英語を日本語に訳すと、次のフレームで不一致になり、透明なまま破棄と生成を繰り返す。
//   UpdateLayout の get_text / set_text を置き換え、比較には設定時の英語を使う。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;

namespace HighlandSongJa
{
    static class SunClockFix
    {
        static readonly Dictionary<TMP_Text, string> Keys = new Dictionary<TMP_Text, string>();
        static int _getHits, _setHits;

        internal static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(SunClock), "UpdateLayout");
            if (m == null) { Plugin.I.Info("SunClock.UpdateLayout が見つからない"); return; }
            _getHits = _setHits = 0;
            h.Patch(m, transpiler: new HarmonyMethod(typeof(SunClockFix), nameof(Transpile)));
            Plugin.I.Info($"SunClock の比較修正を当てた（get {_getHits} / set {_setHits}）");
        }

        static string KeyOf(TMP_Text tmp)
        {
            string k;
            if (tmp != null && Keys.TryGetValue(tmp, out k)) return k;
            return tmp != null ? tmp.text : null;
        }

        static void SetLabel(TMP_Text tmp, string value)
        {
            if (tmp != null) Keys[tmp] = value;
            tmp.text = value;
        }

        static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
        {
            var keyOf = AccessTools.Method(typeof(SunClockFix), nameof(KeyOf));
            var setLabel = AccessTools.Method(typeof(SunClockFix), nameof(SetLabel));
            foreach (var ins in instructions)
            {
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && ins.operand is MethodInfo mi
                    && mi.DeclaringType != null && typeof(TMP_Text).IsAssignableFrom(mi.DeclaringType))
                {
                    if (mi.Name == "get_text" && mi.GetParameters().Length == 0)
                    {
                        _getHits++;
                        yield return new CodeInstruction(OpCodes.Call, keyOf);
                        continue;
                    }
                    if (mi.Name == "set_text" && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType == typeof(string))
                    {
                        _setHits++;
                        yield return new CodeInstruction(OpCodes.Call, setLabel);
                        continue;
                    }
                }
                yield return ins;
            }
        }
    }
}
