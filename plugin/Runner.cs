// 毎フレームの処理とコルーチンを、プラグインとは別の消されない部品で動かす。
//   BepInEx.cfg の HideManagerGameObject = false（入れたばかりの初めの値）だと、ゲームが場面を読むときに
//   プラグインの部品（BepInEx_Manager）が消され、Update・LateUpdate・コルーチンが止まる（字幕・詩の縦書き・調整値の行が出ない）。
//   ここで作る部品は DontDestroyOnLoad ＋ HideAndDontSave（BepInEx の HideManagerGameObject = true と同じ守り方）なので、
//   設定を書き換えなくても動く。Plugin 側には Update・LateUpdate を置かない（二重に動かさない）。
using System.Collections;
using UnityEngine;

namespace HighlandSongJa
{
    class Runner : MonoBehaviour
    {
        static Runner _r;

        static Runner R
        {
            get
            {
                if (_r == null)
                {
                    var go = new GameObject("HSJ_Runner");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(go);
                    _r = go.AddComponent<Runner>();
                }
                return _r;
            }
        }

        /// <summary>毎フレームの処理を始める（Plugin.Awake から 1 回）</summary>
        internal static void Ensure() { var _ = R; }

        /// <summary>消されない部品でコルーチンを動かす</summary>
        internal static Coroutine Co(IEnumerator e) { return R.StartCoroutine(e); }

        // Unity の == は「消された部品」を null と見るので、Plugin.I != null だと
        //   プラグインの部品が消されたあと何も呼ばなくなる（詩・ms が出なくなった）。C# の参照として比べる
        static bool HasPlugin => !ReferenceEquals(Plugin.I, null);
        void Update() { if (HasPlugin) Plugin.I.DoUpdate(); }
        void LateUpdate() { if (HasPlugin) Plugin.I.DoLateUpdate(); }
        void OnDestroy()
        {
            if (_r == this) _r = null;
            if (HasPlugin) Plugin.I.Info("毎フレームの部品（HSJ_Runner）が消された");
        }
    }
}
