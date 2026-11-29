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
// 【2026-11-29 设置开关】为了在手机上也能「一键开关调试」，新增运行时可切换的主开关
// CgDebugTweaks.DebugMode：
//   - 驱动现在**恒定挂载**（不再要求 debug.cfg 存在）；debug.cfg 若存在，其四项加速作为
//     「基线」记入 CgDebugTweaks.Baseline*，开关切到调试态时据此点亮。
//   - HUD 叠层（savg/相机/fps/err）在调试态自动显示、非调试态强制隐藏（见 CgDebugDriver.UpdateHud）。
//   - 设置页新增「调试模式」胶囊开关 → CgPlayerBootstrap.SetDebugMode → 本类 ApplyDebugMode。
//   - 持久化键 tkfm.cg.player.v1.debug（1=开/0=关[默认]），由 CgPlayerBootstrap.Start 读键应用。
//   StraightTo / CharaViewerId 属一次性入场指令，仍只由 cfg 驱动，不受开关影响。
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
        /// <summary>调试主开关（设置页「调试模式」胶囊 / PlayerPrefs 驱动）。false = 全部调试关闭。</summary>
        public static bool DebugMode;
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
        /// <summary>
        /// 直接打开角色鉴赏并展示指定角色的 spine（0 = 不启用）。
        /// 值释义：&lt;100000 视为 charID/cb 号；&gt;=100000 表示 <c>页面号+100000</c> 的强制模式（预留）。
        /// </summary>
        public static int CharaViewerId;

        // ---- debug.cfg 读入的「基线」（cfg 存在时才有意义；开关切到调试态时据此点亮加速项）----
        public static bool BaselineNoAudio;
        public static bool BaselineZeroWait;
        public static bool BaselineFastForward;
        public static bool BaselineAutoClick;

        public static bool AnyActive =>
            NoAudio || ZeroWait || FastForward || AutoClick ||
            StraightTo.Length > 0 || CharaViewerId > 0;

        /// <summary>
        /// 切到「调试模式 / 正常模式」。开启时把四项加速恢复到 cfg 基线（无 cfg 则全关）。
        /// 只动 NoAudio/ZeroWait/FastForward/AutoClick；StraightTo/CharaViewerId 不动。
        /// 运行时副作用（关音频 / 快进 / 自动点击 / HUD 显隐）由 CgDebugDriver.ApplyDebugMode 承担，
        /// 因为那是 Unity 侧状态，纯数据层不该碰。
        /// </summary>
        public static void ApplyDebugMode(bool on)
        {
            DebugMode = on;
            NoAudio = on && BaselineNoAudio;
            ZeroWait = on && BaselineZeroWait;
            FastForward = on && BaselineFastForward;
            AutoClick = on && BaselineAutoClick;
        }

        public static string Describe()
        {
            if (!AnyActive) return DebugMode ? "debug-mode(无加速)" : "off";
            var parts = new List<string>();
            if (NoAudio) parts.Add("noaudio");
            if (ZeroWait) parts.Add("zerowait");
            if (FastForward) parts.Add("fastforward");
            if (AutoClick) parts.Add("autoclick");
            if (StraightTo.Length > 0) parts.Add("straightto=" + StraightTo);
            if (CharaViewerId > 0) parts.Add("charaviewer=" + CharaViewerId);
            return string.Join(",", parts);
        }

        public static void Reset()
        {
            DebugMode = false;
            NoAudio = ZeroWait = FastForward = AutoClick = false;
            BaselineNoAudio = BaselineZeroWait = BaselineFastForward = BaselineAutoClick = false;
            StraightTo = "";
            CharaViewerId = 0;
        }
    }

    /// <summary>驱动的运行时句柄（CgPlayerBootstrap.SetDebugMode 经此转调，避免每帧 FindObjectOfType）。</summary>
    public static class CgDebugRuntime
    {
        public static CgDebugDriver Driver;
    }

    /// <summary>
    /// cfg 基线 + 运行时执行 + 设置开关落点。挂在独立 GameObject 上，[RuntimeInitializeOnLoadMethod] 恒挂载。
    /// </summary>
    [DefaultExecutionOrder(21000)]   // 排在 CgPerfProbe(20000) 之后
    public class CgDebugDriver : MonoBehaviour
    {
        const string CfgName = "debug.cfg";

        CgPlayerBootstrap boot;
        CgRunner runner;
        float clickAccum;            // autoclick 的节流累加器
        readonly HashSet<string> startedScripts = new HashSet<string>();
        bool hudBootApplied;         // HUD 是否已按当前模式对「在场的 boot」应用过一次

        /* 恒定挂载：设置开关需要驱动常驻才能运行时切换（不再要求 debug.cfg 存在）。
         * 无 cfg 时基线全关，只有用户在设置里打开「调试模式」时才把 HUD / 加速点亮。 */
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoAttach()
        {
            try
            {
                var go = new GameObject("CgDebugDriver");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<CgDebugDriver>();
            }
            catch (Exception e) { Debug.LogError("[cgdebug] attach failed: " + e); }
        }

        void Awake() { CgDebugRuntime.Driver = this; }

        void OnDestroy() { if (CgDebugRuntime.Driver == this) CgDebugRuntime.Driver = null; }

        void Start()
        {
            try
            {
                var cfg = Path.Combine(Application.persistentDataPath, CfgName);
                bool hasCfg = File.Exists(cfg);
                if (hasCfg) ReadCfg(cfg);   // 只填基线（Baseline*）+ StraightTo/CharaViewerId

                // 关栈回溯：调试日志不应污染性能测量（仅在确有调试需求时改，避免影响正式日志）
                if (hasCfg || CgDebugTweaks.DebugMode)
                    Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

                /* straightto 与 charaviewer 互斥：两者都要独占首页/舞台，同时配置会互相打架。
                 * 保留 charaviewer（它不依赖 Runner，优先级更明确），忽略 straightto。 */
                if (CgDebugTweaks.StraightTo.Length > 0 && CgDebugTweaks.CharaViewerId > 0)
                {
                    Debug.LogWarning($"[cgdebug] straightto={CgDebugTweaks.StraightTo} 与 charaviewer={CgDebugTweaks.CharaViewerId} 互斥，本次只走 charaviewer");
                    CgDebugTweaks.StraightTo = "";
                }

                // 按当前模式（可能已由 Bootstrap.Start 读键置 DebugMode）应用一次运行时副作用
                ApplyDebugMode(CgDebugTweaks.DebugMode);
            }
            catch (Exception e) { Debug.LogError("[cgdebug] start failed: " + e); }
        }

        /// <summary>
        /// 应用调试模式（设置页胶囊 / Bootstrap.SetDebugMode 调用）：点亮/熄灭四项加速 + 立即刷新 HUD。
        /// 纯数据态（CgDebugTweaks.*）已在 CgDebugTweaks.ApplyDebugMode 内设置；这里只做 Unity 侧副作用。
        /// </summary>
        public void ApplyDebugMode(bool on)
        {
            CgDebugTweaks.ApplyDebugMode(on);
            if (boot == null) boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
            if (runner == null && boot != null) runner = boot.Runner;

            // 关掉调试时，把正在跑的加速副作用即时还原（否则 timeScale/自动点击会残留）
            if (!on && runner != null)
            {
                if (runner.fastForward) runner.SetFastForward(false);
                runner.ClickAdvancesInAuto = PlayerPrefs.GetInt(CgHomeUi.PrefClickAdv, CgHomeUi.DefaultClickAdv) != 0;
                clickAccum = 0f;
            }
            hudBootApplied = false;   // 模式切换：允许对在场 boot 重新按新状态同步一次 HUD
            SyncHudNow();
            Debug.Log($"[cgdebug] debug mode = {(on ? "ON" : "OFF")} : {CgDebugTweaks.Describe()}");
        }

        /* HUD 显隐策略：模式切换/驱动首次见到 boot 时同步一次 ——
         *   调试态 → 显示；非调试态 → 强制隐藏（含用户之前用 H 打开的）。
         * 一次同步后不再每帧强拉，从而保留调试态下 H 键在 Boot.HandleInput 里的手动开关手感。 */
        void SyncHudNow()
        {
            if (boot == null) return;
            bool v = CgDebugTweaks.DebugMode;
            boot.ShowHud = v;
            boot.SetHudVisible(v);
            hudBootApplied = true;
        }

        // 驱动 Start 时 bootstrap 可能还没建好 → 在 Update 里补一次（只补一次，之后交给 H 键）。
        void TryInitialHudSync()
        {
            if (hudBootApplied) return;
            if (boot == null) boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
            if (boot == null) return;
            SyncHudNow();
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
                    // 四项加速写「基线」：开关切到调试态时由 ApplyDebugMode 据此点亮；
                    // 开关为关时它们不生效（正常模式恒静音/等速/不自动点击）。
                    case "noaudio":     CgDebugTweaks.BaselineNoAudio = on; break;
                    case "zerowait":    CgDebugTweaks.BaselineZeroWait = on; break;
                    case "fastforward": CgDebugTweaks.BaselineFastForward = on; break;
                    case "autoclick":   CgDebugTweaks.BaselineAutoClick = on; break;
                    case "straightto":  CgDebugTweaks.StraightTo = on ? v : ""; break;
                    case "charaviewer":
                        /* 目标：直接打开角色鉴赏并停在该角色的 spine 展示页。
                         * 值为 cb 号（gallery.json 里 spines[].cb）；0 或空 = 不启用。
                         * 列表真值是 spines[]（309 个有效 cb：solo 214 + enemy 88 +
                         * twins 5 + unclassified 3），不是 chars[] 的 214 人 —— solo 角色上
                         * charID 与 cb 同号，敌人/双人只有 cb。双人合并骨填 cb12001/13001 等。
                         * 不要填页面号（cg10012 之类），鉴赏页按 cb 索引。 */
                        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cid))
                            CgDebugTweaks.CharaViewerId = cid > 0 ? cid : 0;
                        break;
                }
            }
        }

        void Update()
        {
            try
            {
                if (boot == null) boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
                runner = boot != null ? boot.Runner : null;

                // HUD 显隐：模式切换/首次见到 boot 时同步一次（之后交给 H 键，不每帧强拉）
                TryInitialHudSync();

                // ---- 直接起播：等 bootstrap 完全就绪（Gallery/Stage/Loading 都建好）----
                if (CgDebugTweaks.StraightTo.Length > 0 && boot != null && boot.Data != null
                    && boot.Runner != null && boot.Gallery != null)
                {
                    if (startedScripts.Add("script:" + CgDebugTweaks.StraightTo))
                        StartStraight();
                }

                // ---- 角色鉴赏直达：两段式（Open 完成后才 SelectChar，否则 chars 尚未填充）----
                if (CgDebugTweaks.CharaViewerId > 0 && boot != null && boot.CharaViewer != null)
                {
                    if (startedScripts.Add("chara:" + CgDebugTweaks.CharaViewerId))
                        StartCharaViewer();
                }
                // 轮询选中（必须在 runner==null 早退之前，鉴赏页不依赖 Runner）
                if (charaStage != 0) TickCharaViewer();

                if (runner == null) return;

                // ---- 起播兜底重试（见 TickStraightRetry 注释）----
                if (CgDebugTweaks.StraightTo.Length > 0) TickStraightRetry();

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

        int straightRetryFrames;

        void StartStraight()
        {
            try
            {
                // 与 CgPerfProbe 走同一条生产链路：RequestScript → 预载 → ShowPage
                if (boot.Home != null && boot.Home.Visible) boot.Home.Hide();
                boot.RequestScript(CgDebugTweaks.StraightTo);
                straightRetryFrames = 0;
                Debug.Log($"[cgdebug] straight-to {CgDebugTweaks.StraightTo}");
            }
            catch (Exception e) { Debug.LogError("[cgdebug] straight-to failed: " + e); }
        }

        /* RequestScript 有可能在 bootstrap 尚未完全就绪时被调用而静默无效
         * （Controller 建了但 Stage/Loading 链路还没接好）。这里做一次兜底重试：
         * 发起后 3 秒仍未进入播放态，就再 RequestScript 一次，最多 3 次。 */
        int straightRetries;
        const int StraightRetryAfterFrames = 180;   // ~3s @60fps
        const int StraightRetryMax = 3;

        void TickStraightRetry()
        {
            if (CgDebugTweaks.StraightTo.Length == 0 || runner == null) return;
            if (runner.IsPlaybackActive) { straightRetries = 0; straightRetryFrames = 0; return; }
            if (straightRetries >= StraightRetryMax) return;

            straightRetryFrames++;
            if (straightRetryFrames < StraightRetryAfterFrames) return;
            straightRetryFrames = 0;
            straightRetries++;
            Debug.LogWarning($"[cgdebug] straight-to 未进入播放态，重试 {straightRetries}/{StraightRetryMax}");
            boot.RequestScript(CgDebugTweaks.StraightTo);
        }

        /* ---- 角色鉴赏直达 --------------------------------------------------------
         * CgCharaViewerUi.Open() 走 BeginLoad 分帧（Loading 覆盖层 + 若干沉降帧），
         * 不是同步完成；而 chars 列表要等 OpenWork 里 ShowGridPage 之后才可用。
         * 所以分两步：本帧 Open()，之后每帧轮询 Visible 与 chars 就绪，再 SelectChar。
         *
         * ShowChar 是私有的，公开入口有 SelectChar(id) / SelectIndex(i) / SelectTwins(cb)，
         * 三者都走 ShowChar，所以统一用 SelectChar —— 它内部 FindIndex 找一个 id 匹配的条目，
         * 双人条目（cb12001 等）也在 chars 里，因此 cb 号同样可直达。
         * 若该 id 不在 chars（如 cb00000 占位或未收录的 bundle），退化为"停在网格页"
         * 并打日志说明，不做硬失败。 */
        int charaStage;           // 0=待 Open  1=已 Open，等 chars 就绪  2=完成
        int charaWaitFrames;
        const int CharaWaitMaxFrames = 900;   // 15s @60fps，超时放弃

        void StartCharaViewer()
        {
            try
            {
                var v = boot.CharaViewer;
                if (boot.Home != null && boot.Home.Visible) boot.Home.Hide();
                if (!v.Visible) v.Open();
                charaStage = 1;
                charaWaitFrames = 0;
                Debug.Log($"[cgdebug] charaviewer open, target id={CgDebugTweaks.CharaViewerId}");
            }
            catch (Exception e) { Debug.LogError("[cgdebug] charaviewer failed: " + e); }
        }

        /// <summary>等鉴赏页就绪后选中目标角色。返回 true 表示本帧已完成或已放弃。</summary>
        bool TickCharaViewer()
        {
            if (charaStage == 0) return true;
            var v = boot != null ? boot.CharaViewer : null;
            if (v == null) { charaStage = 0; return true; }

            charaWaitFrames++;
            if (charaWaitFrames > CharaWaitMaxFrames)
            {
                Debug.LogWarning($"[cgdebug] charaviewer 等待超时（{CharaWaitMaxFrames} 帧），放弃选中 id={CgDebugTweaks.CharaViewerId}");
                charaStage = 0;
                return true;
            }

            // 页面还没显示出来 → 继续等（BeginLoad 的分帧尚未跑到 ShowGridPage）
            if (!v.Visible) return false;

            int want = CgDebugTweaks.CharaViewerId;
            /* 完成判定用 SpineLoaded（骨架真正装好）而不是只看 SelectedId：
             * ShowChar 会先置 SelectedId 再异步 Load，之后还有表情/衣架/触摸分区若干步；
             * SpineLoaded=true 才是"可以去抓图/量性能"的时刻。
             * 双人合并骨走 SelectChar 也成立 —— chars 里就有 cb12001 这类条目。 */
            if (v.SelectedId == want && v.SpineLoaded)
            {
                Debug.Log($"[cgdebug] charaviewer ready id={want} label={v.SelectedLabel}");
                charaStage = 0;
                return true;
            }

            // 页面可见即可选中；chars 未填充时 SelectChar 内部会打"列表没有 id"并忽略，
            // 所以这里先尝试，失败就下一帧再来（最多到超时）。
            // 注意 SelectChar 失败时会打一条日志，每帧重试会刷屏 —— 用降频重试规避：
            // 前 30 帧每帧试（覆盖 Open 分帧期），之后每 30 帧试一次。
            bool chargeTry = charaWaitFrames <= 30 || (charaWaitFrames % 30 == 0);
            if (v.SelectedId != want && chargeTry) v.SelectChar(want);

            if (v.SelectedId == want && v.SpineLoaded) { charaStage = 0; return true; }

            // 首帧尝试无效时提示一次（避免刷屏）
            if (charaWaitFrames == 30)
                Debug.Log($"[cgdebug] charaviewer 尚未就绪 id={want}（selected={v.SelectedId} spineLoaded={v.SpineLoaded}），继续等待…");
            return false;
        }
    }
}
