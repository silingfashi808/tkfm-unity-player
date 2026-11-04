// 播放场景的运行时驱动（验收入口 CgPlayerPlayMenu 配套）：
//   smokeMode=false（默认）：什么都不做 —— Play 模式由 CgPlayerBootstrap.HandleInput 接鼠标/键盘。
//   smokeMode=true：无显示器批跑自检 —— 等 bootstrap 起来 → 推进到角色段 → 抓帧 → 退出。
// 注意：**不能用 EditorApplication.update 驱动**（2026-11-04 实测：batchmode 的 Play 模式下
// 该回调不保证触发，自检卡在第一句对白等待点击）；这里用普通 MonoBehaviour.Update（player loop）。
using System;
using System.IO;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgPlayDriver : MonoBehaviour
    {
        public bool smokeMode;
        public int advanceToPc = 8;     // 推进到该 pc（10091 开头是 op3/op2/op15/op1，pc8 已过角色出场）
        public float bootWait = 1.5f;   // 等 bootstrap 装配（manifest/字体/Stage）
        public float poseWait = 2.0f;   // 到角色段后再等补间/淡入走完
        public string outDir;

        float tBoot, tPose = -1;
        bool done;

        void Update()
        {
            if (!smokeMode || done) return;
            var boot = CgPlayerBootstrap.Instance;
            if (boot == null || boot.Runner == null) return;

            tBoot += Time.unscaledDeltaTime;
            if (tBoot < bootWait) return;
            if (boot.Runner.pc < advanceToPc) { boot.Runner.Advance(); return; }
            if (tPose < 0) tPose = 0;
            tPose += Time.unscaledDeltaTime;
            if (tPose < poseWait) return;

            done = true;
            try
            {
                var st = boot.Stage.Capture(withPng: true);
                string dir = string.IsNullOrEmpty(outDir) ? Path.GetTempPath() : outDir;
                Directory.CreateDirectory(dir);
                string png = Path.Combine(dir, $"tkfm_playtest_{boot.Runner.scriptId}.png");
                File.WriteAllBytes(png, st.png);
                Debug.Log($"[playtest] pc={boot.Runner.pc}/{boot.Runner.cmds.Count} painted={st.paintedPct:F1}% "
                        + $"magenta={st.magenta} bbox=[{string.Join(",", st.bbox)}] -> {png}");
            }
            catch (Exception e) { Debug.LogError("[playtest] 抓帧失败 " + e); }

#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
            UnityEditor.EditorApplication.Exit(0);
#else
            Application.Quit();
#endif
        }
    }
}
