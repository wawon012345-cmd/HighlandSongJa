// ジャンプのタイミング調整の画面（LatencyCalibrator）の 1 行「拍に合わせて [Space] を押してください」を、行ごと画面の中央に置く
//   2026-12-23 ユーザー了承。ゲームの作り: 親の部品「Please  _ to the beat」の中に
//     左の字 Press（右揃え・四角 791〜865）、ボタンの絵 Button、右の字 Press (1)（左揃え・947〜）が決まった位置にある。
//     英語（Tap〜to the beat.）は長さがたまたま合って中心 955 になる。日本語は左が長く、行が左に寄る
//   直し方: 左の字の左端〜右の字の右端の中心を測り、画面（いちばん上の Canvas）の中心との差だけ親を横にずらす。
//     測るのは字・大きさ・フォントが変わったときだけ（毎フレームは前の値をそのまま使う）。
//     原文を表示しているとき（XUnity の訳が止まっているとき）は元の位置に戻す
//   左の字の折り返しは フォント.json の要素「ジャンプのタイミング調整の「拍で」…」の noWrap で止める
using System;
using TMPro;
using UnityEngine;

namespace HighlandSongJa
{
    static class BeatLine
    {
        static Transform _row; static TMP_Text _left, _right;
        static bool _searched, _logged;
        static Vector3 _origPos; static bool _haveOrig;
        static string _key; static Vector3 _setPos; static bool _moved;

        internal static void LateUpdate()
        {
            try
            {
                var lc = MonoSingleton<LatencyCalibrator>.instance;
                if (lc == null || !lc.visible) return;
                // 見つけた部品が壊されていたら（作り直されたら）探し直す（12-24 Gemini の指摘）
                if (_searched && _haveOrig && _row == null) { _searched = false; _haveOrig = false; _moved = false; _key = null; }
                if (_row == null && !_searched)
                {
                    _searched = true;
                    _row = lc.transform.Find("LatencyCalibratorUI/Please  _ to the beat");
                    if (_row != null)
                    {
                        var l = _row.Find("Press"); var r = _row.Find("Press (1)");
                        _left = l != null ? l.GetComponent<TMP_Text>() : null;
                        _right = r != null ? r.GetComponent<TMP_Text>() : null;
                    }
                    Plugin.I.Info("拍に合わせての行: " + (_row == null || _left == null || _right == null ? "見つからない" : "見つけた"));
                }
                if (_row == null || _left == null || _right == null) return;
                if (!_haveOrig) { _origPos = _row.localPosition; _haveOrig = true; }

                if (!ElementFonts.XuTranslating())
                {
                    if (_moved) { _row.localPosition = _origPos; _moved = false; _key = null; }
                    return;
                }
                string key = _left.text + "\u0001" + _right.text + "\u0001" + _left.fontSize + "\u0001" + _right.fontSize + "\u0001"
                           + (_left.font != null ? _left.font.name : "") + "\u0001" + (_right.font != null ? _right.font.name : "")
                           + "\u0001" + Screen.width + "x" + Screen.height;   // 画面の大きさが変わったら測り直す（12-24 Gemini の指摘）
                if (key == _key && _moved && _row.localPosition == _setPos) return;   // 変わっていなければ前の位置のまま
                if (string.IsNullOrEmpty(_left.text) || string.IsNullOrEmpty(_right.text)) return;

                // 元の位置で測る
                _row.localPosition = _origPos;
                _left.ForceMeshUpdate(); _right.ForceMeshUpdate();
                var bl = _left.textBounds; var br = _right.textBounds;
                if (bl.size.x <= 0f || br.size.x <= 0f) return;
                float minL = _left.transform.TransformPoint(bl.min).x;
                float maxR = _right.transform.TransformPoint(br.max).x;
                var canvas = _left.canvas != null ? _left.canvas.rootCanvas : null;
                if (canvas == null) return;
                var crt = canvas.transform as RectTransform;
                float center = crt.TransformPoint(crt.rect.center).x;
                float delta = center - (minL + maxR) * 0.5f;
                var wp = _row.position; wp.x += delta; _row.position = wp;
                _setPos = _row.localPosition; _key = key; _moved = true;
                if (!_logged || Plugin.Logged.Add("beat:" + key))
                {
                    _logged = true;
                    float s = crt.lossyScale.x > 0f ? crt.lossyScale.x : 1f;
                    Plugin.I.Info($"拍に合わせての行を中央へ: 左「{_left.text}」右「{_right.text}」 ずらし {delta / s:0.0}px");
                }
            }
            catch (Exception e) { Plugin.I.Info("拍に合わせての行で失敗 " + e.Message); }
        }
    }
}
