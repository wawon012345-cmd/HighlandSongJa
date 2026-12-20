// 原文の画面で「Load」が「ロード」のまま出る件:
//   ゲームは部品を Prototype（元の型）から複製して並べる（設定の自動保存の控えのボタン LoadSavePrototype など）。
//   元の型は最初は表示されていて、Prototype.Start で隠される。その間に XUnity が元の型の字「Load」を「ロード」に訳すため、
//   複製は初めから「ロード」の字で生まれ、XUnity は元の英文を知らない（Alt+T・原文の写真でも「ロード」のまま）。
//   直し: 元の型が隠れた直後に、XUnity が訳した字を元の英文に戻す。複製は英文で生まれ、表示されたときに XUnity が訳す（元の英文を覚える）
using System;
using System.Reflection;
using HarmonyLib;
using TMPro;

namespace HighlandSongJa
{
    static class PrototypeOriginal
    {
        static MethodInfo _getInfo;
        static PropertyInfo _orig, _trans, _isTr, _setting;
        static bool _ready, _failed;

        static bool Ready()
        {
            if (_ready || _failed) return _ready;
            try
            {
                var ext = AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.Extensions.ComponentExtensions");
                var info = AccessTools.TypeByName("XUnity.AutoTranslator.Plugin.Core.TextTranslationInfo");
                if (ext == null || info == null) { _failed = true; return false; }
                _getInfo = AccessTools.Method(ext, "GetTextTranslationInfo", new[] { typeof(object) });
                _orig = AccessTools.Property(info, "OriginalText");
                _trans = AccessTools.Property(info, "TranslatedText");
                _isTr = AccessTools.Property(info, "IsTranslated");
                _setting = AccessTools.Property(info, "IsCurrentlySettingText");
                _ready = _getInfo != null && _orig != null && _trans != null && _isTr != null && _setting != null;
                if (!_ready) _failed = true;
            }
            catch { _failed = true; }
            return _ready;
        }

        [HarmonyPatch(typeof(Prototype), "Start")]
        [HarmonyPostfix]
        static void StartPostfix(Prototype __instance)
        {
            try
            {
                if (!__instance.isOriginalPrototype || !Ready()) return;
                int n = 0;
                foreach (var t in __instance.GetComponentsInChildren<TMP_Text>(true))
                {
                    var info = _getInfo.Invoke(null, new object[] { t });
                    if (info == null || !(bool)_isTr.GetValue(info, null)) continue;
                    var orig = _orig.GetValue(info, null) as string;
                    var tr = _trans.GetValue(info, null) as string;
                    if (string.IsNullOrEmpty(orig) || t.text != tr) continue;
                    _setting.SetValue(info, true, null);    // XUnity に「自分で書いている」と思わせ、書き戻しを訳させない
                    try { t.text = orig; } finally { _setting.SetValue(info, false, null); }
                    _isTr.SetValue(info, false, null); _trans.SetValue(info, null, null);
                    n++;
                }
                if (n > 0) Plugin.I.Info($"元の型 {__instance.name} の字 {n} 個を英文に戻した（複製が元の英文を持つように）");
            }
            catch (Exception e) { Plugin.I.Info("元の型の字を戻せない: " + e.Message); }
        }
    }
}
