// CG 播放器调试加速器（2026-11-29）
//
// 目的：真机自动化测试时，剧本的"前置对白"要等几十秒到几分钟（cg11341 的 op16 在第 44 条
// 指令后，实测从启动到换页约 65s），严重拖慢取证。本组件提供四个可独立开关的调试能力，
// 全部由 persistentDataPath/debug.cfg 驱动，**不改变任何生产逻辑**：
//
//   noaudio=1      禁止加载与播放音频（BGM/SE/人声/循环轨全静音，且不装载 audio bundle）
//   zerowait=1     auto 推进等待时间归零（把 max(1400, 语音+300) 压成 0）
//   fastforward=1  起播即进入快进（timeScale=10 + 强制 auto）
//   autoclick=1    自动模拟点击推进剧本（每帧检查 awaitingAdvance，成立就 Advance）
//   straightto=ID  指定剧本 ID 直接起播（跳过首页交互）
//
// 典型用法（只剩 CG 画面本身的时间）：
//   noaudio=1
//   zerowait=1
//   fastforward=1
//   autoclick=1
//
// 与 CgPerfProbe 的关系：探针负责**测量**，本组件负责**加速到达测量点**。两者可同时启用
// （探针的 snapdiff 在页面稳定后接管，不受加速影响）。
//
// 安全边界：
//   - noaudio 只影响 CgAudioSys 的播放调用，不改音量状态机；关掉后音量设置仍可用。
//   - zerowait 只把自动定时器的目标时刻压到"立即"，不影响 op15 显式等待、镜头补间、
//     opacity 过场 —— 这些仍按剧本真值走（快进时由 timeScale 统一加速）。
//   - autoclick 走 Runner.Advance() 这条**外部点击同一入口**，不绕过任何守卫
//     （Frozen/transitionLock/Modal/autoMode 门一个不少），行为等价于用户点击。
//     Modal（已播放剧本面板）与 SKIP 确认弹窗期间会自动让路。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TkfmPlayer
{
    /// <summary>调试开关的全局静态状态（供 CgRunner / CgAudioSys 查询）。</summary>
    public static class CgDebugTweaks
    {
        /// <summary>禁止加载与播放音频。</summary>
        public static bool NoAudio;
        /// <summary>自动推进等待归零。</summary>
        public static bool ZeroWait;
        /// <summary>起播即快进。</summary>
        public static bool FastForward;
        /// <summary>自动模拟点击推进。</summary>
        public static bool AutoClick;
        /// <summary>直接起播的剧本 ID（空 = 走正常首页流程）。</summary>
        public static string StraightTo = "";

        public static bool AnyActive => NoAudio || ZeroWait || FastForward || AutoClick || StraightTo.Length > 0;

        public static string Describe()
        {
            if (!AnyActive) return "off";
            var parts = new List<string>();
            if (NoAudio) parts.Add("noaudio");
            if (ZeroWait) parts.Add("zerowait");
            if (FastForward) parts.Add("fastforward");
            if (AutoClick) parts.Add("autoclick");
            if (StraightTo.Length > 0) parts.Add("straightto=" + StraightTo);
            return string.Join(",", parts);
        }

        public static void Reset()
        {
            NoAudio = ZeroWait = FastForward = AutoClick = false;
            StraightTo = "";
        }
    }

    /// <summary>
    /// cfg 驱动 + 运行时执行。挂在独立 GameObject 上，[RuntimeInitializeOnLoadMethod] 自动装载。
    /// </summary>
    [DefaultExecutionOrder(21000)]   // 排在 CgPerfProbe(20000) 之后
    public class CgDebugDriver : MonoBehaviour
    {
        const string CfgName = "debug.cfg";

        CgPlayerBootstrap boot;
        CgRunner runner;
        float clickAccum;            // autoclick 的节流累加器
        readonly HashSet<string> startedScripts = new HashSet<string>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoAttach()
        {
            try
            {
                var cfg = Path.Combine(Application.persistentDataPath, CfgName);
                if (!File.Exists(cfg)) return;
                var go = new GameObject("CgDebugDriver");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<CgDebugDriver>();
            }
            catch (Exception e) { Debug.LogError("[cgdebug] attach failed: " + e); }
        }

        void Start()
        {
            try
            {
                ReadCfg(Path.Combine(Application.persistentDataPath, CfgName));
                if (!CgDebugTweaks.AnyActive)
                {
                    Debug.Log("[cgdebug] cfg 存在但无有效开关，跳过");
                    enabled = false;
                    return;
                }
                // 关栈回溯：调试日志不应污染性能测量
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
                Debug.Log($"[cgdebug] active: {CgDebugTweaks.Describe()}");

                /* noaudio 会让 ResolveVoice 返回 null → 剧本里 voiceDur 恒为 0 →
                 * auto 等待落到 Math.Max(1400, 2.0s+300) 的兜底（比正常更慢）。
                 * 单独开 noaudio 反而变慢，必须配 zerowait。这里明确告警。 */
                if (CgDebugTweaks.NoAudio && !CgDebugTweaks.ZeroWait)
                    Debug.LogWarning("[cgdebug] noaudio 单独开启会让 auto 等待落到 2300ms 兜底（更慢）；建议同时开 zerowait=1");
            }
            catch (Exception e) { Debug.LogError("[cgdebug] start failed: " + e); }
        }

        void ReadCfg(string path)
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                bool on = v != "0" && v.Length > 0 && v.ToLowerInvariant() != "false";
                switch (k)
                {
                    case "noaudio":     CgDebugTweaks.NoAudio = on; break;
                    case "zerowait":    CgDebugTweaks.ZeroWait = on; break;
                    case "fastforward": CgDebugTweaks.FastForward = on; break;
                    case "autoclick":   CgDebugTweaks.AutoClick = on; break;
                    case "straightto":  CgDebugTweaks.StraightTo = on ? v : ""; break;
                }
            }
        }

        void Update()
        {
            try
            {
                if (boot == null) boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
                runner = boot != null ? boot.Runner : null;

                // ---- 直接起播：只做一次，等 bootstrap 就绪 ----
                if (CgDebugTweaks.StraightTo.Length > 0 && boot != null && boot.Data != null)
                {
                    if (startedScripts.Add(CgDebugTweaks.StraightTo))
                        StartStraight();
                }

                if (runner == null) return;

                // ---- 快进：起播后立即进入（只做一次，避免与用户操作打架）----
                if (CgDebugTweaks.FastForward && !runner.fastForward && runner.IsPlaybackActive)
                    runner.SetFastForward(true);

                // ---- 自动点击：节流 100ms，走 Runner.Advance 这条外部点击入口 ----
                if (CgDebugTweaks.AutoClick && runner.awaitingAdvance)
                {
                    clickAccum += Time.unscaledDeltaTime;
                    if (clickAccum >= 0.1f)
                    {
                        clickAccum = 0f;
                        /* 走 Advance() 而不是私有 CompleteAdvance：保留 Frozen/transitionLock/
                         * Modal/打字机补全这一整套守卫，行为等价于用户点击。
                         * 唯一的差异是 F4「自动时点击推进」：那是**用户偏好**，记在 PlayerPrefs 里
                         * 可能是 off，但调试驱动的目的是"无人值守推进剧本"，与用户偏好无关 ——
                         * 临时把它打开，调用后立刻还原，不写入持久化。 */
                        bool savedF4 = runner.ClickAdvancesInAuto;
                        runner.ClickAdvancesInAuto = true;
                        try { runner.Advance(); }
                        finally { runner.ClickAdvancesInAuto = savedF4; }
                    }
                }
                else clickAccum = 0f;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[cgdebug] update: " + e.Message);
                enabled = false;
            }
        }

        void StartStraight()
        {
            try
            {
                // 与 CgPerfProbe 走同一条生产链路：RequestScript → 预载 → ShowPage
                if (boot.Home != null && boot.Home.Visible) boot.Home.Hide();
                boot.RequestScript(CgDebugTweaks.StraightTo);
                Debug.Log($"[cgdebug] straight-to {CgDebugTweaks.StraightTo}");
            }
            catch (Exception e) { Debug.LogError("[cgdebug] straight-to failed: " + e); }
        }
    }
}
