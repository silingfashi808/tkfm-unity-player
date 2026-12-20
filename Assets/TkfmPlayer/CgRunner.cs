// 剧本执行器：把 web 播放器 main.js 的 execute()/handleLine/handleCg/特效调度
// 一比一搬到 C#。所有 op 语义、阻塞规则、显隐规则、数值常量与 web 端一致
// （出处见 work/player/docs/cg-playback-logic.md 与 main.js 注释）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgRunner
    {
        public CgData data;
        public CgStage stage;
        public CgCameraFx camFx;
        public CgEffects fx;
        public CgAudioSys audio;
        public CgParticles particles;               // op51-55/62（docs §5.7）
        public CgActors actors;                     // op17/63/66 角色层（docs §5.8）
        public Action<string> LogFn = s => { };

        /* 图鉴路径的音频预载交接：PrepareScript 在 loading 窗口内把本剧本的语音/音效包
         * 分帧装进 bundleClipCache，包名记在这里；StartScript 的 audio.ClearAudioCache("换剧本")
         * 靠它把刚预载的包排除在销毁名单外，否则一次整包解码会被自己清掉。
         * 非图鉴入口（开场剧本 / R / N / B）没有这个窗口，字段为 null → StartScript 自行同步预载。 */
        List<string> pendingAudioBundles;

        // ---- 配置（与 web 一致的常量）
        public const int TextTypeMs = 28;           // Com_TypeWriter 字速（近似值，见 docs §16.4）
        public const int FfHoldMs = 1000;
        /* 快进 = 全局时钟倍率，不是"压缩等待"。真值 set_GoSpeedMode @0x21622EC：
         *   0x2162338 fmov s0,#10 → UnityEngine.Time::set_timeScale（退出时回 1.0）
         *   0x2162360–0x2162370 mOriAutoAvg = mIsAutoAvg; mIsAutoAvg = 1（强制自动推进）
         *   0x2162390–0x21623a8 退出时把 auto 还原成进入前的值
         * 因为 DOTween/spine/AVG 计时都跑在 scaled time 上，镜头补间与等待一起 ×10，
         * 所以游戏快进不会把镜头甩下。旧实现只压 sleep/打字（相机仍按 1× 走），
         * 实测 83%~93% 的镜头指令到不了目标值、剧本结束时补间还在飞（docs §10.1 D29）。 */
        public const float FfTimeScale = 10f;
        public bool Headless;                       // 无头验收：不等点击、不用音频设备
        public float SpeedK = 1f;                   // 时钟加速（CLI --speed）
        /* F4：自动播放时点击是否仍推进剧本（默认允许 = 与原版行为一致）。Bootstrap 从
         * PlayerPrefs（CgHomeUi.PrefClickAdv = "tkfm.cg.player.v1.clickAdv"）注入。
         * 门在 Advance() 的补全分支之后 —— 见那里的注释与 AdvanceByAutoTimer 的绕行说明。 */
        public bool ClickAdvancesInAuto = true;

        /* 无文本 CG 展示环节不应用自动播放（首页设置页开关，默认 ON）：
         * 「无文本 CG 展示环节」= 不带对白文本的 CG/过场推进门（op16 args[7]<1 的 ShowCGPic 尾
         * 门、op65534 CgSettingOver 门，即 WaitForAdvance 的 textlessCgGate 调用点）。自动播放
         * 进行到这两个门时不武装 autoTimerAt、不自动推进，等用户点击再继续（点击不受 F4
         * 「自动时点击推进」=OFF 的拦截 —— 该门在本配置下按手动段处理）。
         * 快进（fastForward）不属于「自动播放」：长按快进的显式意图仍是继续推进，不抑制。
         * 默认 ON（=1）；由 CgPlayerBootstrap.SetNoAutoInTextlessCg 从 PlayerPrefs 注入。 */
        public bool NoAutoInTextlessCg = true;
        /* 当前推进门是否为无文本 CG 展示门（仅 WaitForAdvance 的 textlessCgGate 调用点置位，
         * CompleteAdvance/CancelAdvance 清除）。探针可读 AwaitingTextlessCgGate。 */
        bool awaitingTextlessCgGate;
        public bool AwaitingTextlessCgGate => awaitingTextlessCgGate;
        /// <summary>当前推进门：配置开启且处在无文本 CG 展示门（且非快进）→ 不应用自动播放。</summary>
        bool AutoSuppressedAtTextlessGate =>
            NoAutoInTextlessCg && awaitingAdvance && awaitingTextlessCgGate && !fastForward;

        /* F5「CG自动播放」的一次性起播标记：由「用户主动选剧本」的入口置位
         *（CgPlayerBootstrap.RequestScript / CgGallery.Play），StartScript 消费一次后清零。
         * 语义 = 「下一次起播是否自动进入 auto」，不是持久状态（持久状态在 Bootstrap.AutoPlayOnStart）。
         * op7 ChangeAvg 的内部 StartScript 不经过这两个入口，所以不会把用户手动关掉的 auto
         * 又强行打开；无头批跑两个入口都有 !Headless 守卫，逐 pc 对账基线不受影响。 */
        public bool PendingAutoStart;

        // ---- 剧本状态
        public List<int[]> cmds = new List<int[]>();
        public int pc;
        public string scriptId;
        int runToken;
        /// <summary>播放代号（探针/异步收尾守卫：新剧本/跳过会 ++，旧协程不得再动新播放）。</summary>
        public int RunToken => runToken;
        public bool running;
        public bool autoMode;
        public bool Paused;              // 探针：暂停在两条指令之间
        public bool awaitingAdvance;
        public bool fastForward;
        bool autoModeBeforeFf;                      // mOriAutoAvg 的等价物（进入快进前 auto 的状态）
        double autoTimerAt = -1;
        public string EndKind;                      // null / "natural" / "fade-do-stop"
        public int nowCgId;
        public bool cgVisible;
        /* mNowChangeSceneEffID / mTempClr：最近一次 DoSceneChange（op9/op16）的过场参数。
         * DoSceneChangeEnd 没有自己的参数，靠这两个字段决定反向过场的效果与颜色。 */
        int lastSceneEff;
        Color lastSceneColor = Color.black;
        /* D14（docs §10.1）：OpenCGMode 的 mIsCgMode —— op30 的播放门（非 CG 模式直接跳过）。
         * 真值：op16 装载/重显示 = OpenCGMode(true)、id=0 卸载 / 同 id 隐藏 = OpenCGMode(false)。
         * 【2026-12-05】OpenCGMode @0x216E898 同时 SetGobjActive(mActorObj, !isCgMode)：CG 模式整块
         * 关闭角色根对象。所以这里改成属性，setter 同步驱动 CgActors.SetCgMode（六处写入点
         * + ClearCg 全部经此，不会漏）。 */
        bool cgModeOpenField;
        public bool cgModeOpen
        {
            get => cgModeOpenField;
            set
            {
                cgModeOpenField = value;
                if (actors != null) actors.SetCgMode(value);
            }
        }
        /* mCgDic 的播放器等价物：本会话装载过的 CG id（真值字典随 UI_Avg 实例创建、
         * ChangeAvg 换剧本时重建）。ShowCGPic 的 push 写入（praAy[3]）只在 id 已在字典时执行。 */
        readonly HashSet<int> cgCreated = new HashSet<int>();

        /* ---- 播放终态通知（F1）---------------------------------------------------------
         * Execute 的调用栈里不能直接清场/切图鉴（会递归回到 StartScript/AbortScript，且旧协程
         * 还压在栈上）。终态只登记一次 (pendingEndKind, pendingEndToken)，由 Bootstrap.Update
         * 在同一 runToken 未被新播放取代时一次性消费，然后在 Execute 栈外做释放与回图鉴。
         * 终态集合：natural / fade-do-stop / skipped / load-failed / jump-failed /
         * change-avg-invalid / error —— 失败也通知，但保留各自的 kind，不静默当成功。 */
        string pendingEndKind;
        int pendingEndToken = -1;
        public string PendingEndKind => pendingEndKind;

        void MarkScriptEnd(string kind)
        {
            EndKind = kind;
            running = false;
            pendingEndKind = kind;
            pendingEndToken = runToken;
            LogFn($"[script] 终态 {kind}（pc={pc}/{cmds.Count}）");
        }

        /// <summary>一次性消费终态；播放代号已变（新剧本/预载接管）则丢弃旧通知。</summary>
        public bool TryConsumeScriptEnd(out string kind)
        {
            kind = pendingEndKind;
            bool ok = pendingEndKind != null && pendingEndToken == runToken;
            pendingEndKind = null;
            pendingEndToken = -1;
            return ok;
        }

        public void ClearPendingEnd()
        {
            pendingEndKind = null;
            pendingEndToken = -1;
        }

        /// <summary>是否仍有播放态（有页面/剧本指令/正在跑）——图鉴打开时据此决定是否释放缓存。</summary>
        public bool IsPlaybackActive => running || stage.Page != null || cmds.Count > 0;

        public bool IsReleasedForGallery { get; private set; }


        /* ---- 剧本级页面预载缓存（2026-11-09）------------------------------------------
         * 真值里 CG 是「进入 AVG 前由 Addressables 装好、mCgDic 常驻」，op16 只做显示/隐藏。
         * 旧实现把整页装载（AssetBundle.LoadFromMemory + LoadAllAssets + prefab Instantiate +
         * SkeletonAnimation.Initialize + 全局材质回退 + 直通 PNG 解码）压在 op16 那一刻同步跑，
         * 于是「剧本播到一半卡 2~5 秒」。现在点击图鉴预览图后、进入剧本前，由
         * PrepareScript() 分帧把本剧本所有 op16 页 Create 好并隐藏在这里；ShowPage() 命中
         * 缓存时只做 SetActive(true) + AttachPage，播放全程零磁盘 IO / 零贴图解码。
         * 缓存随换剧本/跳过剧本整体释放（ClearCg / AbortScript），不跨剧本驻留以控内存。 */
        readonly Dictionary<string, CgPage> pageCache = new Dictionary<string, CgPage>();
        string preparedSid;                  // 已完成预载、等待 StartScript 接手的剧本
        const int MaxPreloadPages = 8;       // 实测 2262 个剧本的 op16 唯一页数最多 3，留足余量
        /* 预载阶段做"离屏预热渲染"的页数（2026-11-26）。1 = 只热第一页：
         * 单页预热要付一次全量贴图上传 + shader 编译，第 2 页起收益递减且会拉长 loading。
         * 想全热就改 8（最大等于 MaxPreloadPages）。 */
        const int PrewarmPageCount = 1;
        public int PreloadedPageCount => pageCache.Count;
        public bool IsPrepared(string sid) => preparedSid == sid;

        // ---- 对白
        public string currentLineTextId, currentLineRaw;
        public string currentSpeaker = "";
        int currentLineActorIdx, currentLineSpCharID;      // 切语言时重算说话人用
        int currentSpeakerCharID, currentSpeakerSetClr;    // 切语言时重算名字颜色用（GetNameColor 输入）
        Typing typing;

        public readonly List<string> debugLog = new List<string>();
        public readonly Dictionary<int, int> opCounts = new Dictionary<int, int>();

        // ---- 对白 UI（原版 CanvasTextBack 复刻 + CanvasLog 已播放剧本）
        public CgDialogUi Dialog { get; private set; }
        Text hudText;

        Font uiFont;

        public CgRunner(CgData data, CgStage stage, CgCameraFx camFx, CgEffects fx, CgAudioSys audio, Font font)
        {
            this.data = data; this.stage = stage; this.camFx = camFx; this.fx = fx; this.audio = audio;
            uiFont = font;
            fx.SleepMs = Sleep;
            fx.SleepRawMs = SleepRaw;
            particles = new CgParticles(stage, data.ParticleBundleFiles()) { LogFn = s => LogFn(s) };
            actors = new CgActors(stage, stage.UiRoot) { LogFn = s => LogFn(s) };
            fx.actors = actors;                 // op12 mode20 写 mActorParentTrans（docs §5.3）
            /* R5：op12 震动落点注入（DoCameraEff 的 mIsCgMode 分支：CG→CG 相机，非 CG→角色父节点；
             * 17/18 PlayCameraShake 恒挂角色父节点）。 */
            fx.CgModeProvider = () => cgModeOpen;
            fx.ActorParentTransform = actors.ActorParentTransform;
            // F5b 3D 空间化音频接线：语音挂点来源 + 当前剧本 actorAy 长度（真值 transVoiceAy
            // 的 actorNum = mAvgData.actorAy.Length，CreateCgItem @0x21705f8）+ listener 跟随
            // CG 相机（真值 UI_Avg.Update 每帧 AudioSys.UpdatePos(mCgCameraTrans.position)）。
            audio.actors = actors;
            audio.ListenerFollow = stage.cgCamera != null ? stage.cgCamera.transform : null;
            actors.NowCgActorCountProvider = () =>
            {
                var ay = data.GetScriptExtra(scriptId)?.actors;
                return ay?.Length ?? 0;
            };
            fx.ClearTalkText = ClearTalkText;
            // 对白 UI 延后到第一次使用时建：Headless 是构造后由调用方（Bootstrap / 无头会话）
            // 用对象初始化器置的，构造期读到的一律是 false，会把原版贴图/画布也建进批跑。
        }

        void EnsureDialog()
        {
            if (Dialog != null) return;
            Dialog = CgDialogUi.Create(stage, data, audio, uiFont, Headless);
            Dialog.OnAutoToggle = ToggleAuto;
            // SKIP / X 的统一落点：先弹确认（F2）。确认后才走 OnSkip（Bootstrap.SkipScript）。
            Dialog.OnSkipRequest = RequestSkipConfirm;
            Dialog.OnSkipConfirmed = ConfirmSkip;
            Dialog.OnSkipCancelled = () => CancelSkipConfirm();
            Dialog.OnLogOpen = () => { typing?.Finish(true); SetModal(true); };
            Dialog.OnLogClose = () => SetModal(false);
            Dialog.SetAuto(autoMode);
            BuildHud();
        }

        /// <summary>对白框 SKIP 键的落点（整段终止 + 释放资源 + 回图鉴），由 CgPlayerBootstrap 挂。</summary>
        public Action OnSkip;

        /* ---------------- SKIP 确认（F2）：SKIP 按钮与 X 键共用 ---------------- */

        public void RequestSkipConfirm()
        {
            if (Headless || Dialog == null) return;
            if (Dialog.SkipConfirmVisible || Frozen) return;   // 去重：重复请求不再叠弹窗
            BeginConfirmModal();
            Dialog.ShowSkipConfirm();
        }

        public void ConfirmSkip()
        {
            if (Dialog != null) Dialog.HideSkipConfirm();
            EndConfirmModal(cancelled: false);
            LogFn("[skip] 已确认跳过");
            OnSkip?.Invoke();
        }

        public bool CancelSkipConfirm()
        {
            if (Dialog == null || !Dialog.SkipConfirmVisible) return false;
            Dialog.HideSkipConfirm();
            EndConfirmModal(cancelled: true);
            LogFn("[skip] 取消跳过，继续播放");
            return true;
        }

        // ================================================================ 时间与等待

        class PendingSleep { public double deadline; public TaskCompletionSource<bool> tcs; }
        readonly List<PendingSleep> sleeps = new List<PendingSleep>();

        // 快进不再动这里：等待时长是"模拟时间"，由时钟倍率统一加速（见 SetFastForward）
        public Task Sleep(double ms) => RegisterSleep(ms);

        public Task SleepRaw(double ms) => RegisterSleep(ms);

        Task RegisterSleep(double ms)
        {
            var tcs = new TaskCompletionSource<bool>();
            sleeps.Add(new PendingSleep { deadline = CgCameraFx.ClockMs + Math.Max(0, ms), tcs = tcs });
            return tcs.Task;
        }

        // 每帧推进（Bootstrap.Update / CLI Step 调用）
        public void Tick(double now)
        {
            if (Frozen) return;   // 确认弹窗期间不推进 sleep/打字/自动
            // 1) 到点的 sleep
            for (int i = sleeps.Count - 1; i >= 0; i--)
            {
                if (now >= sleeps[i].deadline)
                {
                    var t = sleeps[i].tcs;
                    sleeps.RemoveAt(i);
                    t.TrySetResult(true);
                }
            }
            // 2) 打字机
            TickTyping(now);
            // 3) 自动模式定时器（快进时它和镜头补间一起被时钟倍率加速，不需要单独推进）
            if (Modal) return;
            if (autoMode && awaitingAdvance && autoTimerAt >= 0 && now >= autoTimerAt)
            {
                /* 真值 UI_Avg.Update @0x2162734–0x21627E4：定时器到点只是"最早可推进"，
                 * 还要 !IsVoicePlaying() 才 DoAvgEvt。真值 IsVoicePlaying @0x21621fc 查
                 * mVoiceBox(0x180)/m3DVoiceBox(0x188) 的 mIsPlaying(0x28) || IsLoading(0x5D)，
                 * 快进（mGoSpeedMode 0x43C）恒 false —— 与我们 CgAudioSys.SpeedMode 早退一致。
                 * 旧实现只靠 max(1400, 语音时长+300) 估算：设备端 bundle 名表时长恒 0
                 * （CgDevicePipeline 写 0f，装载后 CacheDuration 才回填）时走 2.0s 兜底，
                 * 冷装载/短句会在语音播完前推进，下一句 op1 的 StopVoiceBox 直接把上一句掐掉。
                 * 语音还在播/还在装载时保持"到期态"逐帧复查：语音一停，下一帧立刻推进，
                 * 不额外加 AutoNextTime（与真值相同）。 */
                if (audio == null || !audio.IsVoicePlaying)
                {
                    /* autoTimerAt 只在真正推进（CompleteAdvance）时清 -1：AdvanceByAutoTimer
                     * 还会被「特效/角色父节点补间在飞」挡住，若在这里先清掉，下一次循环
                     * 条件 `autoTimerAt>=0` 不再成立 → 永久卡在等待态（savg11302 op65534
                     * 与 op12 1500ms 淡出并行时实测）。保持"到期态"逐帧复查，与真值一致。 */
                    AdvanceByAutoTimer();   // 绕过 F4 的点击门 —— 自动推进是 auto 自身的行为，见 Advance 注释
                }
            }
        }

        // ================================================================ 打字机（Com_TypeWriter）

        public class Typing
        {
            public string full;
            public int shown;
            /// <summary>已经写进 target.text 的字数。字速 28ms/字，而 120Hz 下每 8.3ms
            /// 就来一次 Tick —— 不比对就会每帧 Substring 一次（每秒 120 次无谓分配，
            /// 而实际只需要 ~36 次）。-1 = 还没写过。</summary>
            public int rendered = -1;
            public bool done;
            public Text target;
            public TaskCompletionSource<bool> tcs;
            public double nextAt;

            public void Finish(bool fill)
            {
                if (done) return;
                done = true;
                if (fill) { shown = full.Length; if (target != null) target.text = full; }
                tcs?.TrySetResult(true);
            }
        }

        void TickTyping(double now)
        {
            if (typing == null || typing.done) return;
            int guard = 0;
            while (!typing.done && now >= typing.nextAt && guard++ < 2000)
            {
                typing.shown++;
                typing.nextAt += TextTypeMs;
                if (typing.shown >= typing.full.Length)
                {
                    typing.target.text = typing.full;
                    var t = typing; typing = null;
                    t.Finish(false);
                    return;
                }
            }
            // 只在真正多显示了一个字时才重写文本：Substring 每次都新建字符串，
            // 且在 120Hz 下这一行原本每帧都会执行（字速 28ms ≈ 每 3~4 帧才变一次）。
            if (typing != null && !typing.done && typing.shown != typing.rendered)
            {
                typing.rendered = typing.shown;
                typing.target.text = typing.full.Substring(0, typing.shown);
            }
        }

        Typing TypeText(Text el, string text, double perMs)
        {
            var st = new Typing { full = text, target = el, tcs = new TaskCompletionSource<bool>() };
            if (string.IsNullOrEmpty(text) || perMs <= 0)
            {
                st.shown = text?.Length ?? 0;
                st.done = true;
                if (el != null) el.text = text ?? "";
                st.tcs.TrySetResult(true);
                return st;
            }
            typing = st;
            st.nextAt = CgCameraFx.ClockMs + perMs;
            return st;
        }

        // ================================================================ 对白框（CgDialogUi 转发）

        void BuildHud()
        {
            var go = new GameObject("Hud", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            var rt = (RectTransform)go.transform;
            rt.SetParent(stage.UiRoot, false);
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(12, -12);
            rt.sizeDelta = new Vector2(690, 200);
            hudText = go.AddComponent<Text>();
            hudText.font = uiFont;
            hudText.fontSize = 20;
            hudText.supportRichText = false;
            hudText.raycastTarget = false;
            // 场景/字段默认关闭（B1）：HUD 是开发期调试叠层，不能默认盖在正式画面上。
            go.SetActive(false);
        }

        /* HUD 的唯一显隐入口（B1）：隐藏时同时清空文字并禁用对象，避免"字段关了但上一次
         * 内容还挂在 Canvas 上"（旧 UpdateHud 在 !ShowHud 时直接 return，从不清已显示文字）。
         * 只动 Hud 自己的 GameObject/Text，不碰对白框与 Canvas。 */
        public bool HudVisible { get; private set; }

        public void SetHudVisible(bool v)
        {
            HudVisible = v;
            if (hudText == null) return;
            hudText.gameObject.SetActive(v);
            if (!v) hudText.text = "";
        }

        public void ShowDialog(string text)
        {
            EnsureDialog();
            Dialog.SetBody(text ?? "");
            Dialog.SetSpeaker("");
            Dialog.Show();
        }

        public void HideDialog()
        {
            if (Dialog == null) return;
            Dialog.Hide();
        }

        // 真值 ClearTalk @0x216de24：只清名字 + 正文，不隐藏对话框
        public void ClearTalkText()
        {
            if (typing != null && !typing.done) typing.Finish(true);
            if (Dialog == null) return;
            Dialog.ClearTalk();
        }

        public void SetSpeaker(string s)
        {
            currentSpeaker = s ?? "";
            if (Dialog != null) Dialog.SetSpeaker(currentSpeaker);
        }

        public void SetHud(string s) { if (hudText != null && HudVisible) hudText.text = s; }

        // ================================================================ 推进门（点击推进）

        TaskCompletionSource<bool> advanceTcs;
        double nextClickLockAt = -1;   // mBtnNextLock 的播放器等价物（模拟时刻）

        /* op7 ChangeAvg 的切换锁（真值 DoStop @0x216f3c4 开头 mIsLock=true）。
         * 从收到 ChangeAvg 到新剧本反向过场结束，旧剧本的推进/点击/自动门全部冻结；
         * 新 Execute 在锁释放前不执行第一条指令（Execute 循环顶部等待）。
         * changeAvgEpoch 用于作废旧过场的后续 fx 调用：每次 ChangeAvg / 换剧本都 +1，
         * 旧协程在 await 之后发现 epoch 变化就放弃反向过场，绝不污染新剧本。 */
        bool transitionLock;
        TaskCompletionSource<bool> transitionTcs;
        int changeAvgEpoch;
        public bool TransitionLocked => transitionLock;       // 探针/单测
        public int ChangeAvgEpoch => changeAvgEpoch;          // 探针/单测

        /* 快进时"文字显示完 → 下一句"的等待再单独压到 1/3。
         * 真值的 timeScale=10 是统一倍率（镜头/特效/等待一起快），但实测这个节奏
         * 仍然偏慢 —— 慢的部分几乎全部来自推进门本身（max(1400, 语音时长+300)）。
         * 所以只缩这道门，不动时钟倍率：镜头补间、op15 等待、op12 过场仍按 10× 走，
         * 不会重新把镜头甩下（CgFfCameraAudit 的 miss 断言守着这一点）。 */
        const double FfAdvanceDivisor = 3.0;
        static double FfAdvanceMs(double ms) => Math.Max(1.0, ms / FfAdvanceDivisor);

        /* textlessCgGate = true 的调用点 = 无文本 CG 展示环节（op16 args[7]<1 尾门 / op65534 门）：
         * 自动播放 + NoAutoInTextlessCg 开启时不武装 autoTimerAt，等点击；其它推进门（对白）不变。 */
        Task WaitForAdvance(double autoMs, bool textlessCgGate = false)
        {
            var tcs = new TaskCompletionSource<bool>();
            advanceTcs = tcs;
            awaitingAdvance = true;
            awaitingTextlessCgGate = textlessCgGate;
            if (Headless)
            {
                // 无头验收：不等点击（对齐 smoke_all 的"长按快进"跑法）
                typing?.Finish(true);
                awaitingAdvance = false;
                awaitingTextlessCgGate = false;
                advanceTcs = null;
                tcs.TrySetResult(true);
                return tcs.Task;
            }
            if (fastForward) autoMs = FfAdvanceMs(autoMs);
            /* A18 zerowait（调试）：autoMs<=0 时 autoTimerAt 置当前时刻（下一帧即到期），
             * 不能因为 `autoMs > 0` 的守卫而永远不推进。autoMode 关时仍不建定时器。
             * 无文本 CG 展示门在自动播放 + 本配置下不建定时器（AutoSuppressedAtTextlessGate）。 */
            if (autoMode && !Modal && !AutoSuppressedAtTextlessGate)
                autoTimerAt = CgCameraFx.ClockMs + Math.Max(0, autoMs);
            return tcs.Task;
        }

        // 第一次点击：还在打字 → 补全（游戏 EndText）；已打完 → 进入下一句
        public void Advance()
        {
            if (Frozen) return;              // SKIP 确认期间点击不推进
            if (transitionLock) return;      // ChangeAvg 过场期间点击不透传（真值 mIsLock）
            if (Modal) return;
            if (typing != null && !typing.done) { typing.Finish(true); return; }
            /* F4「自动时点击推进」门：Auto 播放中点击是否仍推进可配置（默认允许）。
             * 只挡这条外部点击入口；Tick 的自动定时器走 AdvanceByAutoTimer 绕过本门，
             * 否则 ClickAdvancesInAuto=false 时自动模式会把自己拦死在推进门上。
             * 例外：无文本 CG 展示门被本配置抑制自动播放时按手动段处理，点击必须能推进
             *（AutoSuppressedAtTextlessGate），否则 F4=OFF 的用户会卡死在这个门上。
             * 快进长按（SetFastForward）不是点击推进；下拉隐藏态的 RestoreTalkByClick
             * 在 Bootstrap 里就提前返回 —— 两者都不经过这里。 */
            if (autoMode && !ClickAdvancesInAuto && !AutoSuppressedAtTextlessGate) return;
            if (!awaitingAdvance) return;
            /* A8 mBtnNextLock（UI_Avg.NextStepClick @0x21714AC 0x21715BC-0x2171608）：
             *   ldr s8,[this+0x90]; fcmp Time.time; b.hi return  → 锁未到期点击直接丢弃；
             *   通过后再 `mBtnNextLock = Time.time + TIME_BTN_NEXT_LOCK(0.3)`（常量 0xBE1000+0xAEC）
             *   才 tail DoAvgEvt。锁在打字补全之后判（打字补全不受锁影响）。
             * get_CanNextClick @0x21620EC = !mIsLock(0xC9) && mActorMover(0x1F8)==null
             *   && !GEffect.IsEffing（0x234D3D0 取反）；NextStepClick 在置锁前调用它（0x21715D0）。 */
            if (CgCameraFx.ClockMs < nextClickLockAt) return;
            if (!CanNextClick()) return;
            nextClickLockAt = CgCameraFx.ClockMs + ButtonLockMs;
            CompleteAdvance();
        }

        /// <summary>真值 TIME_BTN_NEXT_LOCK = 0.3s（UI_Avg 常量，值来自 0xBE1000+0xAEC）。</summary>
        public const double ButtonLockMs = 300;

        /// <summary>下一次点击最早可用的模拟时刻（探针）。</summary>
        public double NextClickLockAt => nextClickLockAt;

        /// <summary>auto 定时器到期时刻（-1 = 未设；探针验 A18 zerowait 立即到期）。</summary>
        public double AutoTimerAt => autoTimerAt;

        /// <summary>get_CanNextClick 的等价查询（探针）。</summary>
        public bool DebugCanNextClick => CanNextClick();

        /// <summary>探针：清 mBtnNextLock（避免探针连点时被 0.3s 锁干扰）。</summary>
        public void ResetClickLock() => nextClickLockAt = -1;

        /// <summary>mBtnNextLock 剩余毫秒（探针验 0.3s 连点锁）。</summary>
        public double ButtonLockRemainingMs => Math.Max(0, nextClickLockAt - CgCameraFx.ClockMs);

        /* CanNextClick 的播放器近似：mIsLock ↔ transitionLock；mActorMover ↔ op12 mode20 的父节点补间；
         * GEffect.IsEffing ↔ Fx 的补间/色带/遮罩仍在跑（uiTweens/blindLayers/maskTween）。
         * 震动/相机 shake 不是 GEffect，不进门（真值 IsEffing 只查特效层）。 */
        bool CanNextClick()
            => !transitionLock
               && (actors == null || !actors.ActorMoverBusy)
               && (fx == null || !fx.AnyEffectBusy);

        // Tick 自动定时器到点的推进入口：与 Advance 同一套守卫，但绕过 F4 的点击门
        //（自动推进是 auto 模式自身的行为，不受「自动时点击推进」开关约束）。
        void AdvanceByAutoTimer()
        {
            if (Frozen) return;
            if (transitionLock) return;
            if (Modal) return;
            /* 配置在等待期间被打开时的兜底：撤回已武装的自动定时器，保持点击门等待。 */
            if (AutoSuppressedAtTextlessGate) { autoTimerAt = -1; return; }
            if (typing != null && !typing.done) { typing.Finish(true); return; }
            if (!awaitingAdvance) return;
            /* UI_Avg.Update @0x2162740-0x21627E4 的自动推进门：!mIsLock && mAutoAvgNextTick>0 &&
             * !GEffect.IsEffing && !IsVoicePlaying && 无设置/日志/日志滚动块；
             * 语音门在 Tick 外层（CgAudioSys.IsVoicePlaying），这里补特效与父节点补间。 */
            if (actors != null && actors.ActorMoverBusy) return;
            if (fx != null && fx.AnyEffectBusy) return;
            CompleteAdvance();
        }

        // 推进门之后的公共尾部：清等待标志、放行 advanceTcs（点击与自动定时器两条路径共用）。
        void CompleteAdvance()
        {
            awaitingAdvance = false;
            awaitingTextlessCgGate = false;
            autoTimerAt = -1;
            var t = advanceTcs;
            advanceTcs = null;
            t?.TrySetResult(true);
        }

        public void CancelAdvance()
        {
            if (typing != null && !typing.done) typing.Finish(true);
            autoTimerAt = -1;
            awaitingAdvance = false;
            awaitingTextlessCgGate = false;
            var t = advanceTcs;
            advanceTcs = null;
            t?.TrySetResult(true);
        }

        // ================================================================ 快进 / 自动 / 语言 / 画幅

        public void SetFastForward(bool on)
        {
            if (fastForward == on) return;
            fastForward = on;
            if (!Headless) Time.timeScale = on ? FfTimeScale : 1f;    // 真值就是改全局 timeScale
            audio.SpeedMode = on;                                     // 真值 PlayVoice 的 mGoSpeedMode 早退
            if (on)
            {
                autoModeBeforeFf = autoMode;
                SetAutoMode(true);                                    // 真值：mIsAutoAvg = 1
            }
            else SetAutoMode(autoModeBeforeFf);                       // 真值：还原 mOriAutoAvg
            LogFn($"[ff] {(on ? "on" : "off")} timeScale={(Headless ? 1f : Time.timeScale):F1} auto={autoMode}");
        }

        public void ToggleAuto() => SetAutoMode(!autoMode);

        void SetAutoMode(bool on)
        {
            autoMode = on;
            if (Dialog != null) Dialog.SetAuto(autoMode);
            if (autoMode && awaitingAdvance && autoTimerAt < 0 && !Modal && !AutoSuppressedAtTextlessGate)
                autoTimerAt = CgCameraFx.ClockMs + (fastForward ? FfAdvanceMs(1500) : 1500);
            if (!autoMode) autoTimerAt = -1;
            LogFn($"[auto] {(autoMode ? "on" : "off")}");
        }

        /* 模态窗口（已播放剧本面板）：打开时冻结推进 —— 快进退出、自动定时器清零，
         * 关闭时若仍停在同一句的推进门上就重新计时，避免一关就立刻跳过一句。 */
        public bool Modal { get; private set; }

        /* ---- SKIP 确认弹窗冻结（F2）---------------------------------------------------
         * 不能只靠 Paused/Modal：Paused 只在指令边界生效，正在 await 的 Sleep/相机/粒子仍在走。
         * Frozen 期间 Bootstrap 不再推进全局时钟与各子系统，Time.timeScale 置 0、AudioListener
         * 暂停，输入由 Bootstrap 早退挡住（透传点击也由确认遮罩吞掉）。进入时保存并退出快进，
         * 取消后按之前状态恢复（快进/自动/时钟/音频），并重计自动等待。 */
        public bool Frozen { get; private set; }
        bool confirmPrevPaused, confirmPrevFf, confirmPrevAuto, confirmPrevModal;
        float confirmPrevTimeScale = 1f;
        bool confirmPrevAudioPause;

        public void BeginConfirmModal()
        {
            if (Frozen) return;
            Frozen = true;
            confirmPrevPaused = Paused;
            confirmPrevFf = fastForward;
            confirmPrevAuto = autoMode;
            confirmPrevModal = Modal;
            confirmPrevTimeScale = Time.timeScale;
            confirmPrevAudioPause = AudioListener.pause;
            SetFastForward(false);            // 真值：确认期间先退出快进；auto 状态由 End 还原
            autoTimerAt = -1;
            Paused = true;                    // 指令边界也不许走
            Time.timeScale = 0f;              // 冻结 spine/DOTween 等 scaled 动画
            if (!Headless) AudioListener.pause = true;
            LogFn($"[skip] 确认弹窗：冻结输入/时钟/音频（prevFf={confirmPrevFf} prevAuto={confirmPrevAuto}）");
        }

        /// <summary>退出冻结；cancelled=true 时恢复进入前的快进/自动/时钟/音频并重计自动等待。</summary>
        public void EndConfirmModal(bool cancelled = true)
        {
            if (!Frozen) return;
            Frozen = false;
            Paused = confirmPrevPaused;
            Modal = confirmPrevModal;
            Time.timeScale = cancelled ? confirmPrevTimeScale : 1f;
            if (!Headless) AudioListener.pause = confirmPrevAudioPause;
            if (confirmPrevFf) SetFastForward(true);        // 恢复快进（内部会置 timeScale=10 与 auto）
            else SetAutoMode(cancelled ? confirmPrevAuto : autoMode);
            // 取消后重计自动等待（不看 Modal：Modal 已还原；无文本 CG 展示门被本配置抑制时不重计）
            if (autoMode && awaitingAdvance && autoTimerAt < 0 && !Modal && !AutoSuppressedAtTextlessGate)
                autoTimerAt = CgCameraFx.ClockMs + (fastForward ? FfAdvanceMs(1500) : 1500);
            LogFn($"[skip] 确认弹窗关闭（{(cancelled ? "取消，恢复现场" : "确认跳过")} timeScale={Time.timeScale:F1} ff={fastForward} auto={autoMode}）");
        }

        public void SetModal(bool v)
        {
            if (Modal == v) return;
            Modal = v;
            if (v)
            {
                SetFastForward(false);
                autoTimerAt = -1;
            }
            else if (autoMode && awaitingAdvance && !AutoSuppressedAtTextlessGate)
                autoTimerAt = CgCameraFx.ClockMs + (fastForward ? FfAdvanceMs(1000) : 1000);
        }

        public void SetSpeedK(float k)
        {
            SpeedK = k;
            // spine 的速度一律由无头会话的 animDt（dt×Speed）施加；SAnim.timeScale 保持 1，
            // 否则 Speed× 会乘两遍（D22）。快进走 Time.timeScale，见 SetFastForward。
            if (stage.Page != null && stage.Page.SAnim != null) stage.Page.SAnim.timeScale = 1;
        }

        public void SetLang(string lang)
        {
            data.LoadText(lang);
            if (!string.IsNullOrEmpty(currentLineTextId) && Dialog != null)
            {
                typing?.Finish(true);
                var raw = data.GetText(currentLineTextId) ?? $"〔未收录文本 {currentLineTextId}〕";
                currentLineRaw = raw;
                Dialog.SetBody(CgText.StripTags(raw));
                SetSpeaker(ResolveSpeaker(currentLineActorIdx, currentLineSpCharID));
                Dialog.SetSpeakerColor(currentSpeakerCharID > 0
                    ? CgDialogUi.NameColorFor(currentSpeakerCharID, currentSpeakerSetClr) : CgDialogUi.NameColor);
            }
        }

        public void SetAspect(string key)
        {
            if (stage.SetAspect(key)) camFx.ApplyTransform();
        }

        // ================================================================ 起播 / 清场

        /* 剧本里全部 id != 0 的 op16 指向的 CG 页（去重、保持首次出现顺序）。
         * 只认 args[0] 是 ShowCGPic 的真语义（docs §4.3）；id=0 是卸载不是页面。
         * 实测 2262 个剧本（按展平后的 args[0] 统计）：0 页 1580 / 1 页 652 /
         * 2 页 28 / 3 页 2，最多 3 页。 */
        public static List<string> AllCgPages(List<int[]> scriptCmds)
        {
            var seen = new HashSet<string>();
            var keys = new List<string>();
            if (scriptCmds == null) return keys;
            foreach (var c in scriptCmds)
            {
                if (c == null || c.Length < 3 || c[1] != 16 || c[2] == 0) continue;
                var key = "cg" + c[2];
                if (seen.Add(key)) keys.Add(key);
            }
            return keys;
        }

        /* 剧本会用到的全部音频 bundle（去重、保持首次出现顺序）。
         * 【2026-11-27 卡顿归因】真机实测播放期 >400ms 的尖峰全部是音频包首次整包解码，
         * 与 spine 动作无关（op23 CgAni 甚至在日志里是「同名循环 → 不重启」的空操作）：
         *   #5  op1 Talk   → se104454_jp  690ms
         *   #7  op11 Sfx   → se1021       441ms
         *   #22 op30 Loop3D → se1000125   797ms（无 [voice] 日志 = 走的是整包解码分支）
         * ID 语义对齐各 op 的调用点（cmds 是展平后的 int[]：c[0]=序号 c[1]=op c[2..]=args）：
         *   op1   args[3]==1      → 语音名 se{args[2]}（textID 当语音 ID 用，见 CgAudioSys.PlayVoice）
         *   op1   args[3]>=100001 → 语音名 se{args[3]}
         *   op11/30/31 args[0]    → se{args[0]}
         * 同一个 id 同时试 ResolveVoice 与 ResolveSfx：2D/3D 分支走哪个由 CG 状态决定，
         * 两侧都收才不会漏包；多收的包只多花一次解码，不会错播。 */
        public static List<string> AllAudioBundles(List<int[]> scriptCmds, CgData data)
        {
            var bundles = new List<string>();
            if (scriptCmds == null || data == null) return bundles;
            var ids = new HashSet<int>();
            foreach (var c in scriptCmds)
            {
                if (c == null || c.Length < 3) continue;
                switch (c[1])
                {
                    case 1:     // Talk：c[5]=args[3]=soundID 分支选择
                        if (c.Length > 5)
                        {
                            if (c[5] == 1) { if (c[4] > 0) ids.Add(c[4]); }
                            else if (c[5] >= 100001) ids.Add(c[5]);
                        }
                        break;
                    case 11:    // PlaySound
                    case 30:    // PlayLoopVoice3D
                    case 31:    // PlayLoopSound
                        if (c[2] > 0) ids.Add(c[2]);
                        break;
                }
            }
            var seen = new HashSet<string>();
            foreach (var id in ids)
            {
                string name = "se" + id;
                var voice = data.ResolveVoice(name);
                var sfx = data.ResolveSfx(name);
                for (int i = 0; i < 2; i++)
                {
                    string rel = i == 0 ? voice : sfx;
                    if (string.IsNullOrEmpty(rel)) continue;
                    int slash = rel.IndexOf('/');
                    string b = slash > 0 ? rel.Substring(0, slash) : rel;   // "<bundleFile>/<asset>"
                    if (!string.IsNullOrEmpty(b) && seen.Add(b)) bundles.Add(b);
                }
            }
            return bundles;
        }

        // ================================================================ 预载（进入剧本前）

        /* 由 CgGallery 的「点击预览图 → 显示 loading → 分帧预载 → 起播」协程驱动。
         * 每页之间 yield 一帧：AssetBundle.LoadFromMemory / LoadAllAssets / Instantiate /
         * 材质回退 / PNG 解码都是主线程同步操作，不分帧的话 loading 图标一帧都转不起来。
         * 预载失败不抛异常：页留给 ShowPage 优雅降级（真值装载失败也不崩 AVG）。 */
        public IEnumerator PrepareScript(string sid)
        {
            preparedSid = null;
            pendingAudioBundles = null;
            StopForPrepare();
            ClearCg();                       // 完整清场：销毁上一剧本的页面实例并释放旧缓存

            List<int[]> loaded = null;
            try { loaded = data.LoadScript(sid); }
            catch (Exception e) { LogFn($"[preload] 剧本读取失败 savg{sid}: {e.Message}"); }
            if (loaded != null)
            {
                var keys = AllCgPages(loaded);
                int n = Math.Min(keys.Count, MaxPreloadPages);
                LogFn($"[preload] savg{sid} op16 页 {keys.Count} 张：[{string.Join(",", keys)}]");
                /* 长同步帧（bundle 反序列化 / prefab 实例化 / 材质回退 / PNG 解码）之间
                 * 插入若干「纯动画帧」：这些帧不做事，只让 CgLoadingUi.Update() 连续推进
                 * 绕 Y 轴的翻转。实拍证明游戏图标是从一条竖线展开成完整花纹的 3D 翻转，
                 * 若只让出 2~3 帧就只剩跳变。CgLoadingUi 侧再把单帧 dt 钳到 0.05s，
                 * 长帧不会把角度整段跳过。 */
                const int SpinFramesPerStep = 4;
                for (int i = 0; i < n; i++)
                {
                    for (int f = 0; f < SpinFramesPerStep; f++) yield return null;
                    stage.WarmPageBundle(data.GetPage(keys[i]));   // 长同步帧：读盘 + 反序列化
                    for (int f = 0; f < SpinFramesPerStep; f++) yield return null;
                    CreatePageIntoCache(keys[i]);                    // 长同步帧：实例化 + 材质 + PNG
                    /* 【2026-11-26 首帧预热】只做前 PrewarmPageCount 页。
                     * 每页要付一次全量贴图上传 + shader 编译（实测单页 ~600ms 级），
                     * 3 页全做会让 loading 再多 1~2s；而用户感知的"起播卡住"几乎都发生在
                     * 第一个 op16。后续页切换本身有淡入淡出，能遮住大部分成本。
                     * 预热失败不影响功能，成本退回 op16 首帧（原来的行为）。 */
                    if (i < PrewarmPageCount
                        && pageCache.TryGetValue(keys[i], out var warmPage) && warmPage != null)
                    {
                        stage.PrewarmPageRender(warmPage);
                        for (int f = 0; f < SpinFramesPerStep; f++) yield return null;
                    }
                }
                if (keys.Count > n) LogFn($"[preload] 超过 {MaxPreloadPages} 页，余下 {keys.Count - n} 张留给 ShowPage 兜底");

                // op9 / 开场 initBg 的背景 PNG 也读进 CgStage 的 pngCache，
                // 播放中换背景只剩 Sprite 创建，不再有磁盘 IO 与 PNG 解码。
                var bgs = BackgroundPaths(loaded, sid);
                LogFn($"[preload] 背景 {bgs.Count} 张");
                foreach (var p in bgs)
                {
                    yield return null;
                    stage.LoadPng(p);
                }

                /* 【2026-11-27 播放期音频预载】真机实测播放期全部 >400ms 的尖峰都出自
                 * 音频包首次整包解码（ReadAllBytes + LoadFromMemory + LoadAllAssets<AudioClip>，
                 * 主线程同步）：语音 se104454 690ms、音效 se1021 441ms、循环语音 se1000125 797ms、
                 * 音效 se1900 175ms —— 而 op23 CgAni / op26 CgPosScale / op22 CgRotate 这些
                 * spine 侧指令一条 spike 都没有（op23 日志本身就是"同名循环 → 不重启"的空操作）。
                 * 这里把本剧本用到的包在 loading 窗口内分帧装完，播放期首次发声变成纯字典命中。
                 * 每包之间让 SpinFramesPerStep 帧，loading 的翻转图标照转 —— 观感是 loading
                 * 略长，而不是开播后每隔一句冻半秒。音质/音量/播放时序全部不变。 */
                pendingAudioBundles = AllAudioBundles(loaded, data);
                if (audio != null && pendingAudioBundles.Count > 0)
                {
                    LogFn($"[preload] 音频包 {pendingAudioBundles.Count} 个：[{string.Join(",", pendingAudioBundles)}]");
                    foreach (var b in pendingAudioBundles)
                    {
                        for (int f = 0; f < SpinFramesPerStep; f++) yield return null;
                        yield return audio.PreloadBundleAsync(b);   // 解码由引擎分帧，图标照转
                    }
                }
            }
            yield return null;      // 最后一项装载完也让 UI 再刷一帧
            /* 【2026-11-27】进播放前主动收一次托管堆。
             * 图鉴页（300+ 张缩略图 Texture2D、gallery.json、搜索字符串）产生的垃圾如果留到
             * 播放期，会在某个 op 上触发一次几百 ms 的 GC —— 实测 op23（首个动作）单帧 873ms，
             * 而那一帧的 PlayAct 连 SetAnimation 都跳过了，高度怀疑就是这个。
             * 放在 loading 窗口里收，成本被转场吃掉；[perf] 日志的 gc=/mem= 字段可验证。 */
            System.GC.Collect();
            preparedSid = sid;
            LogFn($"[preload] savg{sid} 完成，缓存 {pageCache.Count} 页（进入剧本前）");
        }

        /* 非图鉴入口（开场剧本 / R / N / B / op7 ChangeAvg）没有「点击预览图」这个窗口，
         * 但同样不能等 op16 才加载：StartScript 在自己的开头同步把页准备好，
         * 依然落在「进入 CG 之前」。Headless 批跑不走这条（见 StartScript 的 Headless 分支）。 */
        void PrepareSynchronous(List<int[]> loaded, string sid)
        {
            var keys = AllCgPages(loaded);
            int n = Math.Min(keys.Count, MaxPreloadPages);
            for (int i = 0; i < n; i++) CreatePageIntoCache(keys[i]);
            foreach (var p in BackgroundPaths(loaded, sid)) stage.LoadPng(p);
            LogFn($"[preload] 同步预载 {pageCache.Count} 页（进入剧本前）");
        }

        // op9 ChangeBgPic 的 args[0] + avgdata 的 initBg → bgNNNN.png（真值 SetBGPic，CgStage.SetAvgBg）
        List<string> BackgroundPaths(List<int[]> scriptCmds, string sid)
        {
            var ids = new HashSet<int>();
            if (scriptCmds != null)
                foreach (var c in scriptCmds)
                    if (c != null && c.Length > 2 && c[1] == 9 && c[2] != 0) ids.Add(c[2]);
            int initBg = data.GetScriptExtra(sid)?.initBg ?? 0;
            if (initBg != 0) ids.Add(initBg);
            var paths = new List<string>();
            foreach (var id in ids) paths.Add(data.AvgBgPath($"bg{id:D4}"));
            return paths;
        }

        bool CreatePageIntoCache(string key)
        {
            if (pageCache.ContainsKey(key)) return true;
            var meta = data.GetPage(key);
            if (meta == null) { LogFn($"[preload] 缺少页面 {key}"); return false; }
            try
            {
                var page = CgPage.Create(stage, meta);
                if (page.Root != null) page.Root.SetActive(false);
                page.LogFn = LogFn;
                // B3：CG 骨架事件只传 posID，播什么查 op29 的登记表（真值 GSpineCGObj.OnEvent → OnCgEvent）
                page.SpineCgEvent = (posID, ename) => audio.PlayCgEventSound(posID, ename);
                pageCache[key] = page;
                LogFn($"[preload] {key} ready（{pageCache.Count} 页常驻）");
                return true;
            }
            catch (Exception e)
            {
                LogFn($"[preload] {key} 装载失败：{e.GetType().Name}: {e.Message}");
                if (e is FileNotFoundException || e.InnerException is FileNotFoundException)
                    LogFn($"[preload] 缺 bundle —— 补导：python work/tools/export_unity.py --cgs {key}");
                return false;
            }
        }

        // 预载期间旧的 async Execute 必须停下，否则 loading 转的那几秒里上一剧本还在自走。
        void StopForPrepare()
        {
            runToken++;
            changeAvgEpoch++;              // 预载新剧本 = 放弃在途 op7 过场
            ClearPendingEnd();
            if (Frozen) EndConfirmModal(cancelled: true);
            if (Dialog != null) Dialog.HideSkipConfirm();
            SetTransitionLock(false);
            running = false;
            EndKind = null;
            CancelAdvance();
            CancelSleeps();
            SetPaused(false);
            try { audio.StopEverything(); } catch (Exception e) { LogFn("[preload] 停声异常: " + e.Message); }
            fx.ResetOverlays();
        }

        void ReleasePageCache()
        {
            foreach (var kv in pageCache)
            {
                var p = kv.Value;
                if (p != null && p.Root != null) p.Destroy();
            }
            pageCache.Clear();
        }

        public async void StartScript(string sid, bool resetPage = true, bool keepTransitionLock = false)
        {
            /* keepTransitionLock=true 只由 op7 的内部换剧本使用：锁要一直持有到反向过场结束，
             * 且不能 ++changeAvgEpoch（那会把本次 ChangeAvg 自己的 epoch 作废）。
             * 顺序必须是「先 runToken++ 再释放旧锁」：TaskCompletionSource 默认同步唤醒，
             * 先释放会让旧 Execute 的 WaitTransition 看到旧 token 仍有效而多执行一条指令。 */
            runToken++;
            int token = runToken;
            /* F5：一次性消费「起播自动进入 auto」的 pending 标记（谁置位见字段注释）。
             * 在这里就取走并清零：即使下面起播失败/被新剧本取代，也不会残留到下一次。 */
            bool autoStart = PendingAutoStart;
            PendingAutoStart = false;
            // 新播放接管：旧终态通知作废、退出回图鉴的"已释放"标记、关掉可能残留的确认弹窗。
            ClearPendingEnd();
            IsReleasedForGallery = false;
            if (Frozen) EndConfirmModal(cancelled: true);
            if (Dialog != null) Dialog.HideSkipConfirm();
            if (!keepTransitionLock)
            {
                changeAvgEpoch++;
                SetTransitionLock(false);
            }
            EnsureDialog();
            SetFastForward(false);
            SetModal(false);
            /* F5「CG自动播放」：起播后自动进入 auto。位置必须在 SetFastForward(false) 之后 ——
             * 那一步会按 autoModeBeforeFf 还原快进前的 auto（可能把 auto 关掉），先设会被覆盖。
             * !Headless 守卫：无头批跑的逐 pc 对账基线必须保持"手动推进"语义不变。 */
            if (autoStart && !Headless)
            {
                SetAutoMode(true);
                LogFn("[autoPlay] 起播自动进入 auto（F5 设置：CG自动播放 ON）");
            }
            running = false;
            EndKind = null;
            CancelAdvance();
            Dialog.ClearTalk();
            Dialog.ClearLog();
            Dialog.SetScript(sid);
            // 真值 AVG 一进场对话框就在（ClearTalk 只清字、不藏框），原版三个按钮常驻可点
            Dialog.Show();
            // 真值 OnShow(true) @0x2174FD8/0x2175078：清 mIsTalkClosed 并把对白框拉回原位。
            // 手势隐藏态只在剧本边界重置；剧本内每句台词的 Show() 不会强制重新显示。
            Dialog.ResetTalkHidden();
            audio.ClearAudioCache("换剧本", pendingAudioBundles);   // 剧本边界批量回收（docs §2.4-2）：停 BGM/循环轨/单发语音、作废在途异步加载，并销毁上一剧本驻留的 clipCache；pendingAudioBundles = 本条剧本已在 loading 窗口预载好的包，必须排除在销毁名单外
            fx.ResetOverlays();
            lastSceneEff = 0;
            lastSceneColor = Color.black;
            opCounts.Clear();
            debugLog.Clear();

            scriptId = sid;
            try { cmds = data.LoadScript(sid); }
            catch (Exception e)
            {
                LogFn($"[script] 读取失败 savg{sid}: {e.Message}");
                Dialog.Hide();
                MarkScriptEnd("load-failed");
                return;
            }
            pc = 0;

            // 粒子库装载（<PlayAvg>d__321 的 mParticleList 构建，docs §5.7）：
            // particleAy 来自 savg 尾部（avgdata.json）；空表 = 真值无粒子。
            particles.Suffix = CgParticles.SuffixForLang(data.Lang);   // 语言变体（字体粒子选错=日文字形）
            particles.Load(data.GetScriptExtra(sid)?.particles);
            actors.Load(data.GetScriptExtra(sid)?.actors);

            /* 预载交接：图鉴点击路径已由 PrepareScript() 在进入剧本前把本剧本所有 op16 页
             * Create 好并隐藏在 pageCache 里，这里只重置状态、保留缓存；
             * 其它入口（开场剧本 / R / N / B）没有那个窗口，就在自己的开头同步预载，
             * 依然是「进入 CG 之前」而不是播放中途。Headless 批跑保持旧行为不动，
             * 否则逐 pc 对账基线与 dump 日志会变。 */
            bool prepared = preparedSid == sid;
            if (resetPage)
            {
                if (prepared) ClearCg(keepPageCache: true);
                else
                {
                    ClearCg();
                    // edit-mode 冒烟（CgGallerySmoke 等）只断言剧本状态，不建真实 prefab；
                    // 无头批跑同理，保持逐 pc 对账基线不变。
                    if (!Headless && Application.isPlaying) PrepareSynchronous(cmds, sid);
                }
            }
            preparedSid = null;

            /* 非图鉴入口（开场剧本 / R / N / B）没有 PrepareScript 的 loading 窗口，
             * 这里在 clear 之后补一次同步预载（此时第一个 await 还没到，成本落在本路径自己的转场里）。
             * 图鉴路径 pendingAudioBundles 非空 = 已经在 loading 里装完了，直接跳过。 */
            if (pendingAudioBundles == null && !Headless && audio != null)
            {
                var lateBundles = AllAudioBundles(cmds, data);
                if (lateBundles.Count > 0)
                {
                    LogFn($"[preload] 音频包 {lateBundles.Count} 个（无 loading 窗口，同步装载）：[{string.Join(",", lateBundles)}]");
                    foreach (var b in lateBundles) audio.PreloadBundle(b);
                }
            }
            pendingAudioBundles = null;

            // PlayAvg 装载完成态的固定开场（d__321.MoveNext @0x21afadc–0x21afc14，先于任何指令）：
            //   PlayMusic(initBgmID) 无条件（0x24f6a28）；initBgPicID != 0 → SetBGPic(initBg, fadeAlpha:true)
            //   （0x216e2d0 w2=1）。initBg == 0 是 cbz 跳过 = "不动背景"，与 op9 的 id=0=清空语义不同。
            //   游戏的 fade 走 FadeAlpha(0.5s)：两侧播放器统一直设 alpha=1（对账确定性，偏差记录 docs §10.2）。
            //   op7 ChangeAvg 每次都重跑 PlayAvg，所以这条不问 resetPage，每次 StartScript 都应用。
            var extra = data.GetScriptExtra(sid);
            audio.PlayBgm(extra?.initBgm ?? 0);
            LogFn($"[initbgm] bgm{(extra?.initBgm ?? 0):D3}");
            if ((extra?.initBg ?? 0) != 0)
            {
                stage.SetAvgBg(extra.initBg);
                LogFn($"[initbg] bg{extra.initBg:D4}");
            }
            else
            {
                LogFn("[initbg] -");
            }

            running = true;
            try { await Execute(token); }
            catch (Exception e)
            {
                LogFn($"[error] {(e is OperationCanceledException ? "canceled" : e.ToString())}");
                if (token == runToken) MarkScriptEnd(e is OperationCanceledException ? "canceled" : "error");
                else running = false;
            }
        }

        public void ClearCg(bool keepPageCache = false)
        {
            if (keepPageCache)
            {
                // 预载交接：PrepareScript() 开头已完整清过场，stage.Page 应为 null；
                // 这里用 destroy:false 兜底，绝不销毁 pageCache 里刚预载好的实例。
                stage.DetachPage(destroy: false);
            }
            else
            {
                stage.DetachPage();      // 销毁当前显示的页
                ReleasePageCache();      // 释放本剧本预载但还没上屏的页
            }
            stage.ClearAvgBg();
            stage.SetWorldVisible(true);
            nowCgId = 0;
            cgVisible = false;
            cgModeOpen = false;
            cgCreated.Clear();       // 换剧本 = 重开 AVG，mCgDic 随实例重建
            camFx.cgCutOn = false;
            camFx.CamReset();
            LogFn($"[cg] clear{(keepPageCache ? "（保留预载页 " + pageCache.Count + " 张）" : "")}");
        }

        /* 跳过剧本（对白框 SKIP 键）：整段终止 + 释放本剧本装载的资源 + 回图鉴。
         * - runToken++ 让 Execute 在下一个 await 处退出；pending sleep 立即结清，
         *   否则协程会挂在等待里、把状态留在"半条指令"上。
         * - 页面/角色/粒子实例全部 DestroyImmediate（无头泵帧没有帧尾，延迟销毁永不落盘）。
         * - AssetBundle 走 CgStage.SharedBundles 进程级缓存，**不卸载**：Unity 同进程内
         *   同一内容的 bundle 只能 LoadFromMemory 一次，卸了下次回来就再也装不上
         *   （AGENTS §五.9 / D21 的多剧本批跑结论）。真正被释放的是实例与贴图，
         *   末尾 Resources.UnloadUnusedAssets() 让没人引用的贴图/网格回收到空闲内存。 */
        public void AbortScript()
        {
            string sid = scriptId;
            runToken++;
            changeAvgEpoch++;              // 作废在途的 op7 反向过场
            SetTransitionLock(false);      // 释放等待中的新 Execute，避免卡死
            running = false;
            if (Frozen) EndConfirmModal(cancelled: false);
            MarkScriptEnd("skipped");
            SetFastForward(false);
            SetModal(false);
            CancelAdvance();
            CancelSleeps();
            SetPaused(false);
            if (Dialog != null)
            {
                Dialog.CloseLog();
                Dialog.Hide();
            }
            audio.ClearAudioCache("跳过剧本");   // 批量回收本剧本已驻留的 clip（回图鉴浏览期间不占音频内存，docs §2.4-2）
            fx.ResetOverlays();
            particles.ReleaseAll();
            actors.ReleaseAll();
            ClearCg();
            currentLineTextId = null;
            currentLineRaw = null;
            currentSpeaker = "";
            cmds = new List<int[]>();
            pc = 0;
            LogFn($"[script] skip savg{sid}：页面/角色/粒子实例已释放，回图鉴");
            if (!Headless) Resources.UnloadUnusedAssets();
        }

        void CancelSleeps()
        {
            foreach (var s in sleeps) s.tcs.TrySetResult(true);
            sleeps.Clear();
        }

        /* 【F1 回图鉴清场】播放终态/跳过后，在 Execute 调用栈外统一释放播放资源并清空 PNG 缓存。
         * 安全顺序（与 CgStage.ClearPngCache 的契约一致）：
         *   1) 作废旧播放代号/在途过场，阻止后续 op 与新预载；
         *   2) 退出快进/等待/暂停/模态/确认冻结；
         *   3) 停音频与效果（ClearAudioCache 递增 gen，作废在途异步加载）；
         *   4) 释放当前页 + 隐藏页缓存（CgPage.Destroy 同时销毁页背景材质）；
         *   5) 清 avg 背景 Sprite，解绑共享材质后销毁 pngCache（下次装载按登记路径重绑）；
         *   6) UnloadUnusedAssets。
         * **不清 CgStage.SharedBundles**（进程级 bundle 缓存，卸了同进程再也装不回来）。 */
        public void ReleaseForGallery()
        {
            if (IsReleasedForGallery) return;
            IsReleasedForGallery = true;
            runToken++;
            changeAvgEpoch++;
            SetTransitionLock(false);
            ClearPendingEnd();
            if (Frozen) EndConfirmModal(cancelled: true);
            running = false;
            SetFastForward(false);
            SetModal(false);
            CancelAdvance();
            CancelSleeps();
            SetPaused(false);
            if (Dialog != null)
            {
                Dialog.HideSkipConfirm();
                Dialog.CloseLog();
                Dialog.Hide();
            }
            try { audio.ClearAudioCache("回图鉴"); } catch (Exception e) { LogFn("[gallery] 停声异常: " + e.Message); }
            fx.ResetOverlays();
            particles.ReleaseAll();
            actors.ReleaseAll();
            ClearCg();                        // 当前页 Destroy + 隐藏页 ReleasePageCache
            currentLineTextId = null;
            currentLineRaw = null;
            currentSpeaker = "";
            cmds = new List<int[]>();
            pc = 0;
            scriptId = null;
            EndKind = null;
            stage.ClearPngCache();
            if (!Headless) Resources.UnloadUnusedAssets();
            LogFn("[gallery] 回图鉴清场完成（页面/角色/粒子/PNG 缓存已释放；AssetBundle 缓存保留）");
        }

        // ================================================================ op 名字表（dump 出的 EAvgEffType）

        public static readonly Dictionary<int, string> OpName = new Dictionary<int, string>
        {
            { 0, "None" }, { 1, "Talk" }, { 2, "ShowActor" }, { 3, "Emotion" }, { 4, "CharSpItem" },
            { 5, "Select" }, { 6, "GoToEvent" }, { 7, "ChangeAvg" }, { 8, "SpecialPic" }, { 9, "ChangeBgPic" },
            { 10, "ChangeBgm" }, { 11, "PlaySound" }, { 12, "CameraEff" }, { 13, "Movement" }, { 14, "StoryFlag" },
            { 15, "TimeWait" }, { 16, "ShowCG" }, { 17, "CharPosScale" }, { 18, "PlayCharAni" }, { 19, "SetCharSkin" },
            { 20, "CgPos" }, { 21, "CgScale" }, { 22, "CgRotate" }, { 23, "CgAni" }, { 24, "CgSkin" },
            { 25, "CgSpItem" }, { 26, "CgPosScale" }, { 27, "CgFOV" }, { 28, "CgRotateXYZ" }, { 29, "CgSetPosSound" },
            { 30, "PlayLoopVoice3D" }, { 31, "PlayLoopSound" }, { 32, "CharScale" }, { 33, "BgMask" },
            { 51, "ParticleEffect" }, { 52, "ParticleScale" }, { 53, "ParticleRotate" }, { 54, "ParticlePlay" },
            { 55, "ParticleGroupPlay" }, { 56, "CharRotate" }, { 57, "SpecialPicPos" }, { 58, "SpecialPicMovement" },
            { 59, "SpecialPicRotate" }, { 60, "SpecialPicScale" }, { 61, "BulletScreen" }, { 62, "ParticleSortOrder" },
            { 63, "ActorColor" }, { 64, "CgSkinCombine" }, { 65, "CgSetCombineSkin" }, { 66, "ActorColorLerp" },
            { 70, "CgCutShow" }, { 71, "CgCutPost" }, { 72, "CgCutRotate" },
            { 65534, "CgSettingOver" }, { 65535, "EndAvg" },
        };

        public static string OpLabel(int op) => OpName.TryGetValue(op, out var n) ? $"op{op}({n})" : $"op{op}";

        // ================================================================ 主循环

        async Task Execute(int token)
        {
            while (pc < cmds.Count && token == runToken)
            {
                if (transitionLock) { await WaitTransition(token); if (token != runToken) return; }
                if (Paused) { await WaitUnpause(); if (token != runToken) return; }
                var c = cmds[pc++];
                int i = c[0], op = c[1];
                int[] args = SubArgs(c);
                opCounts.TryGetValue(op, out int cnt);
                opCounts[op] = cnt + 1;
                LogFn($"#{i} {OpLabel(op)} [{Join(args)}]");
                switch (op)
                {
                    case 1: await HandleLine(args, token); break;
                    case 16: await OpShowCg(args, token); break;   // DoSceneChange 包装 → ShowCGPic
                    case 23: stage.Page?.PlayAct(args); break;
                    case 24: stage.Page?.SetSkin(args.Length > 0 ? args[0] : 0); break;
                    case 25:
                        /* D8（docs §10.1）：show/close 是**严格 == 1**（SetSlot 里 `cset w2,eq` / `cset w3,eq`），
                         * 不是"非 0 即真"——解码错位塞进来的第三参（如 [2,1,103816]，与下一条 op1 的
                         * textId 相同）不再被当成"硬关"把槽位摘掉。 */
                        stage.Page?.SetSlotVisible(args.Length > 0 ? args[0] : 0,
                            args.Length > 1 && args[1] == 1,
                            args.Length > 2 && args[2] == 1);
                        break;
                    case 64: stage.Page?.CombineSkin(args.Length > 0 ? args[0] : 0); break;
                    case 65: stage.Page?.ApplyCombinedSkin(); break;
                    case 70:
                        camFx.cgCutOn = args.Length > 0 && args[0] == 1;
                        LogFn($"[cgcut] {(camFx.cgCutOn ? "开" : "关")}第二套相机（mCgCutCamera.enabled={camFx.cgCutOn}，"
                            + "挂到骨架 transCG；播放器无分格渲染，只切视角状态）");
                        break;
                    case 71: OpCgCutPos(args); break;
                    case 61: AddBullet(args); ClearBulletDelayIfNextNotBullet(); break;
                    case 3:
                        await WaitActor(actors.ChangeEmo((int)Arg(args, 0), (int)Arg(args, 1),
                            args.Length > 2 && args[2] > 0));
                        break;
                    case 4:
                        await WaitActor(actors.SetSpItem((int)Arg(args, 0), (int)Arg(args, 1),
                            args.Length > 2 && args[2] > 0));
                        break;
                    case 6:
                        /* StepJump（0x2162e98）：newStep = args0 + mAvgNowStep - 当前表项 step。
                         * 正常流里 mAvgNowStep == 表项 step，所以等价于跳到 args0。 */
                        if (!StepJump((int)Arg(args, 0), c[0]))
                        {
                            MarkScriptEnd("jump-failed");
                            return;
                        }
                        break;
                    case 7:
                        /* ChangeAvg（0x2167634）：DoStop(false) → StartEffWithColor(type=2?3:1, clr)
                         * → 回调里重新 PlayAvg(args0)。换剧本后旧 Execute 必须终止。 */
                        await OpChangeAvg(args, token);
                        return;
                    case 8:
                        /* SpecialPic（DoShowSpecialPic @0x21678a8 → CgSpecialPic.Show）：
                         * [picID, showKind, showEff, ease, showX/100, showY/100, showScale/100, showTime/1000]。
                         * 独立图层（RawImage + 贴图 specialpic/itemNNNNN.png），返回值 = GoNextWait 阻塞 ms。 */
                        await WaitActor(fx.specialPic.Show((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                            (int)Arg(args, 3), Arg(args, 4) * 0.01f, Arg(args, 5) * 0.01f, Arg(args, 6) * 0.01f,
                            (float)(Arg(args, 7) / 1000.0)));
                        break;
                    case 13:
                        /* ActorMovement（DoActorMovement @0x2169fd0）：
                         * [actorIdx, actKind, praVal, moveTime(ms), nextCmdTime(ms)]。 */
                        await WaitActor(actors.MoveActor((int)Arg(args, 0), (int)Arg(args, 1),
                            (int)Arg(args, 2), (float)(Arg(args, 3) / 1000.0), (float)(Arg(args, 4) / 1000.0)));
                        break;
                    case 18:
                        await WaitActor(actors.PlayAni((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2)));
                        break;
                    case 19:
                        await WaitActor(actors.SetCharSkin((int)Arg(args, 0), (int)Arg(args, 1)));
                        break;
                    case 32:
                        await WaitActor(actors.Flip((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2)));
                        break;
                    case 56:
                        /* DoAvgEvt 0x2163f50–0x2163f74：args1(w22) scvtf 后经 GConst.DIV_100(0.01)
                         * 送 s0 → DoCharRotate 的 rotateAngle，不是原值。 */
                        await WaitActor(actors.Rotate((int)Arg(args, 0), Arg(args, 1) / 100f,
                            (int)Arg(args, 2), (int)Arg(args, 3),
                            (float)(Arg(args, 4) / 1000.0), (float)(Arg(args, 5) / 1000.0)));
                        break;
                    case 57:
                        /* DoSpecialPicPos @0x21679B4：[x/100, y/100, setMode, moveTime/1000, ease, next/1000] */
                        await WaitActor(fx.specialPic.SetPos(Arg(args, 0) * 0.01f, Arg(args, 1) * 0.01f,
                            (int)Arg(args, 2), Arg(args, 3) / 1000.0, (int)Arg(args, 4), Arg(args, 5) / 1000.0));
                        break;
                    case 58:
                        /* DoSpecialPicMovement @0x2167BD8：[actKind, praVal, moveTime/1000, next/1000]
                         * （DoAvgEvt 块 @0x2164060：ldp s0,s1,[x20,#0x28] = move/next、ldp w1,w2,[x20,#0x20]
                         * = praVal/actKind）。四参，推进时刻是 args[3]。 */
                        await WaitActor(fx.specialPic.Move((int)Arg(args, 0), (int)Arg(args, 1),
                            Arg(args, 2) / 1000.0, Arg(args, 3) / 1000.0));
                        break;
                    case 59:
                        /* DoSpecialPicRotate @0x216802C：[angle/100, setMode, ease, moveTime/1000, next/1000] */
                        await WaitActor(fx.specialPic.Rotate(Arg(args, 0) * 0.01f, (int)Arg(args, 1),
                            (int)Arg(args, 2), Arg(args, 3) / 1000.0, Arg(args, 4) / 1000.0));
                        break;
                    case 60:
                        /* DoSpecialPicScale @0x2168214：[scale/100, setMode, moveTime/1000, ease, next/1000] */
                        await WaitActor(fx.specialPic.Scale(Arg(args, 0) * 0.01f, (int)Arg(args, 1),
                            Arg(args, 2) / 1000.0, (int)Arg(args, 3), Arg(args, 4) / 1000.0));
                        break;
                    case 72:
                        OpCgCutRotate(args);
                        break;
                    case 10: audio.PlayBgm(args.Length > 0 ? args[0] : 0); break;
                    case 11: PlaySfxOp(args); break;
                    case 30:
                        /* D14（docs §10.1）：op30 外层有 mIsCgMode 门 —— 非 CG 模式直接跳过。
                         * 语料 0 条，补齐真值。args[1] = actorIdx（PlayLoopVoice3D 第二参），
                         * 真值归一 @0x216bfc0（<10→0、>=10→-10）在 CgAudioSys.PlayLoopVoice 里。 */
                        if (!cgModeOpen) { LogFn("[voice3d] 非 CG 模式（mIsCgMode=false），跳过"); break; }
                        audio.PlayLoopVoice(args.Length > 0 ? args[0] : 0, (int)Arg(args, 1)); break;
                    case 31: PlayLoopSoundOp(args); break;
                    /* B3（docs §B3）：op29 DoSetSoundByPos(posID, idS, idE) @0x216bdac **只登记不发声**：
                     *   idS<1 → 删表项，否则 mSoundByPosDic[posID] = TPosSound(idS,idE)。
                     * 声音由 CG 骨架事件 `…/SE_0N`（posID = N-1）触发，取区间内随机一个播一次。
                     * 旧实现在这里开了一条"声道循环"（还把 posID=0 改写成 1），是"循环音效停不下来"的根因。 */
                    /* 真值 DoAvgEvt op29 块 @0x216392c-0x2163934：w1 = praAy[0] - 1 作为 posID
                     * （sub w1,w8,#1），与 GSpineCGObj.OnEvent 的 GetIdFromName(...)-1 同一空间
                     * （0 基槽位下标）。旧实现直接传 args[0]（1 基），登记键比事件键大 1：
                     * 全量语料 80.7% 的 op29 完全静音、17.6% 落到相邻槽位。 */
                    case 29: audio.SetSoundByPos((int)Arg(args, 0) - 1, (int)Arg(args, 1), (int)Arg(args, 2)); break;
                    case 15:
                    {
                        var w = OpWait(args);
                        if (w > 0) await Sleep(w);
                        break;
                    }
                    case 9: await OpChangeBg(args, token); break;
                    case 33:
                    {
                        double wait = fx.SetBgMask(args);
                        if (wait > 0) await Sleep(wait);   // 真值末尾 GoNextWait(args[4])
                        break;
                    }
                    case 65534:
                        /* A10 op65534 CgSettingOver（2026-12-05 逐指令核对）：
                         *   mAvgNowStep++ → DoSceneChangeEnd(false) @0x216CA58。
                         * eff=0 分支（0x216CC84-0x216CC98）：
                         *   tbnz toNext → 跳过；否则 get_AutoNextTime() @0x21623BC → SetAutoNextTick(t)；
                         *   strb wzr,[this+0xC9]（mIsLock=false）——**不调 DoAvgEvt**。
                         * eff=1/2/3 只启动反向过场（回调里 SetAutoNextTick），同样不推进。
                         * 结论：这是"本步结束但等下一次点击/auto 到期"的收尾，不是直接继续。
                         * 旧实现（1）自动模式硬编码 700ms 停顿、（2）手动模式直接继续 —— 都不对。
                         * 现在统一走点击门：手动再点一次；auto 用 AutoNextMs（AUTO_NEXT_TIME_AY 表
                         * 不可得，见常量注释）。 */
                        await OpCgSettingOverGate(token);
                        if (token != runToken) return;
                        break;
                    case 12: await fx.OpScreenEffect(args); break;
                    case 26: camFx.OpCamera(args, LogFn); break;   // 位置与角度是两条独立 tween，op22 自己执行
                    case 20: OpCgPos(args); break;
                    case 21: OpCgScale(args); break;
                    case 22: OpCgRotate(args); break;
                    case 27: OpCgFov(args); break;
                    case 28: OpCgRotateXYZ(args); break;
                    case 2:
                    {
                        /* docs §5.9（DoShowActor @0x2166214 的 op 块 0x2162ce8 装配）：
                         *   [actorIdx, showKind, posIdx, scale(缺省 /100=1), actionMs(缺省 kind9?常量:1000),
                         *    nextEventMs(缺省 0), isGoNext(缺省 0)]。
                         *   posIdx 必须 ∈ mActorPosAy（预设 [未取到]→校准表）；收尾 = nextEvent>0 且
                         *   非 isGoNext 时 DelayedCall 推进、否则立即（公共尾部 0x2166974 = ++ + DoAvgEvt）。
                         *   mTalkWaitMSecs/mTalkTextColor（args[5]/args[6] 的旁路写入）属对白链路，播放器不消费。 */
                        if (args.Length < 3)
                        {
                            LogFn($"[op2] argc={args.Length} < 3，游戏里抛 IndexOutOfRange（D16：跳过）");
                            break;
                        }
                        double wait = actors.ShowActor(
                            (int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                            Arg(args, 3, 100) / 100f,
                            (float)(Arg(args, 4) / 1000.0),
                            (float)(Arg(args, 5) / 1000.0),
                            args.Length > 6 && args[6] == 1);
                        if (wait > 0) await Sleep(wait);
                        break;
                    }
                    case 17:
                    {
                        /* docs §5.8.1：DoCharPosScaleSet(actorIdx, posX, posY 原值,
                         * charScale=args[3]/100, moveTime=args[4]/1000, ease=args[5],
                         * nextCmdTime=args[6]/1000 缺 0)；argc≥6（不足=真值抛 IndexOutOfRange，
                         * 播放器按 op71 先例记日志跳过）。
                         * 阻塞：next>0 → max(next,0.2)s；next<=0 → 位移补间完推进（b__205_0）。 */
                        if (args.Length < 6)
                        {
                            LogFn($"[op17] argc={args.Length} < 6，游戏里抛 IndexOutOfRange（D16：跳过）");
                            break;
                        }
                        double wait = actors.CharPosScale((int)Arg(args, 0),
                            Arg(args, 1), Arg(args, 2), Arg(args, 3) / 100f,
                            (float)(Arg(args, 4) / 1000.0), (int)Arg(args, 5), (float)(Arg(args, 6) / 1000.0));
                        if (wait > 0) await Sleep(wait);
                        break;
                    }
                    case 63:
                        /* docs §5.8.2：DoSetActorColor(actorIdx-10, GetColorFromBGR(args[1]))；
                         * 越界静默；收尾 ++ + return。 */
                        actors.SetColor((int)Arg(args, 0), (int)Arg(args, 1));
                        break;
                    case 66:
                        /* DoSetActorLerpColor(actorIdx, BGRA(args[1]), isEnable=(args[2]==1) 严格判等) */
                        actors.SetLerpColor((int)Arg(args, 0), (int)Arg(args, 1),
                            args.Length > 2 && args[2] == 1);
                        break;
                    case 51:
                    {
                        /* docs §5.7.1：SetParticle(effIdx, effPos, x/100, y/100, z/100,
                         * ease=args[5] 缺 1, playTime=args[6]/1000 缺 0, nextTime=args[7]/1000 缺 0)。
                         * 收尾 = GoNextWait(nextTime, immediate:true)：t≤0 立即推进、t>0 等 max(t,0.2)s。 */
                        double wait = particles.SetParticle(
                            (int)Arg(args, 0), (int)Arg(args, 1),
                            Arg(args, 2) / 100f, Arg(args, 3) / 100f, Arg(args, 4) / 100f,
                            (int)Arg(args, 5, 1), (float)(Arg(args, 6) / 1000.0), (float)(Arg(args, 7) / 1000.0));
                        if (wait > 0) await Sleep(wait);
                        break;
                    }
                    case 52:
                    {
                        /* SetParticleScale：三分量全 /100，其余同 op51（docs §5.7.1） */
                        double wait = particles.SetParticleScale(
                            (int)Arg(args, 0),
                            Arg(args, 1) / 100f, Arg(args, 2) / 100f, Arg(args, 3) / 100f,
                            (int)Arg(args, 4, 1), (float)(Arg(args, 5) / 1000.0), (float)(Arg(args, 6) / 1000.0));
                        if (wait > 0) await Sleep(wait);
                        break;
                    }
                    case 53:
                    {
                        /* SetParticleRotate：同 op52 结构（docs §5.7.1） */
                        double wait = particles.SetParticleRotate(
                            (int)Arg(args, 0),
                            Arg(args, 1) / 100f, Arg(args, 2) / 100f, Arg(args, 3) / 100f,
                            (int)Arg(args, 4, 1), (float)(Arg(args, 5) / 1000.0), (float)(Arg(args, 6) / 1000.0));
                        if (wait > 0) await Sleep(wait);
                        break;
                    }
                    case 54:
                        /* PlayParticle(isPlay<1 → Stop)：合并点 0x216497c = ++ + 递归 DoAvgEvt，
                         * 播放器顺序模型里就是直接继续，不等待（docs §5.7.1 收尾表）。 */
                        particles.PlayParticle((int)Arg(args, 0), Arg(args, 1) >= 1, Arg(args, 2) > 0,
                            Arg(args, 3) > 0, Arg(args, 4, 100) / 100f);
                        break;
                    case 55:
                        /* PlayGroupParticle(effIdxS, effIdxE, playType, updateTime/1000, forcePlay 缺 0)；
                         * 合并点 0x2164844 = ++ + return → 继续不等待。 */
                        particles.PlayGroupParticle((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                            (float)(Arg(args, 3) / 1000.0), (int)Arg(args, 4));
                        break;
                    case 62:
                        particles.SetParticleSortOrder((int)Arg(args, 0), (int)Arg(args, 1));
                        break;
                    case 65535:
                        /* FadeDoStop @0x216CE94（2026-12-05 逐指令核对）：Kill 延迟 → mIsLock=true
                         * → StartEff(effType=1 淡出, 1.0f, cb → DoStop(true))。即：**黑场淡出 1 秒**
                         * 后终止 AVG（210/2675 个剧本以它收尾）。旧实现立刻终止并弹"本段结束"占位
                         * ——占位文本不是游戏内容，去掉；对白框保持最后一句。 */
                        await OpFadeDoStop(token);
                        return;
                    default: break;
                }
            }
            if (token == runToken)
            {
                /* R9 自然结束（2026-12-05）：PlayAvg 的 mEndAvgCallBack `<PlayAvg>b__320_0`
                 * @0x2175CB8 尾部 b 0x216CE94 = FadeDoStop —— 与 op65535 同一路径：
                 * StartEff(FadeOut,1.0s) → DoStop(true)。所以表尾也要 1 s 黑场淡出，
                 * 但终态 kind 仍记 "natural"（与 op65535 的 "fade-do-stop" 区分）。
                 * 淡出期间 mIsLock=true：点击/auto 都不推进（awaitingAdvance=false）。 */
                LogFn("[script] end → FadeDoStop（自然结束：1.0s 黑场淡出后终止）");
                awaitingAdvance = false;
                autoTimerAt = -1;
                await fx.FadeEffect(Color.black, 1000, true);
                if (token != runToken) return;
                MarkScriptEnd("natural");
            }
        }

        /* op65535 = FadeDoStop：StartEff(FadeOut, 1.0s) → DoStop(true)。
         * 淡出期间剧本处于锁定态（mIsLock=true）：点击不推进、auto 不计时。
         * 探针入口 ProbeFadeDoStop() 走同一函数。 */
        async Task OpFadeDoStop(int token)
        {
            LogFn("[script] fade-do-stop（op65535 = FadeDoStop：黑场淡出 1.0s 后终止）");
            awaitingAdvance = false;
            autoTimerAt = -1;
            await fx.FadeEffect(Color.black, 1000, true);
            if (token != runToken) return;
            MarkScriptEnd("fade-do-stop");
        }

        public Task ProbeFadeDoStop() => OpFadeDoStop(runToken);

        /* R9 SKIP（DoSkipClick @0x217165C）的 1 s 黑场淡出。Bootstrap.SkipScript 先调它，
         * 轮询 FadeTask 完成后再 AbortScript（skipped 终态不变）。淡出期间 mIsLock=true：
         * 点击/auto 都被 transitionLock 挡住（真值 DoSkipClick → FadeDoStop 也是先锁）。 */
        public Task FadeTask { get; private set; }

        public void BeginSkipFade()
        {
            LogFn("[skip] DoSkipClick → FadeDoStop（1.0s 黑场淡出后终止）");
            awaitingAdvance = false;
            autoTimerAt = -1;
            if (typing != null && !typing.done) typing.Finish(true);
            SetTransitionLock(true);          // mIsLock
            FadeTask = fx.FadeEffect(Color.black, 1000, true);
        }

        // op11：AudioSys.PlaySound(args[0]) → SoundBox.PlaySound @0x24F6828 每次把基数复位 1.0
        //（旧实现固定 0.8，整条音效偏小）。soundID=0 不发声（沿用既有口径）。
        void PlaySfxOp(int[] args)
        {
            if (args.Length > 0 && args[0] != 0) audio.PlaySfx($"se{args[0]}", SfxBaseVolume);
        }
        public const float SfxBaseVolume = 1.0f;

        // op31：DoAvgEvt 块 @0x2163964 —— argc<2 时 layer=0，否则 layer=args[1]。
        void PlayLoopSoundOp(int[] args)
        {
            audio.PlayLoopSound(args.Length > 0 ? args[0] : 0, args.Length > 1 ? args[1] : 0);
        }

        static int[] SubArgs(int[] c)
        {
            var a = new int[c.Length - 2];
            Array.Copy(c, 2, a, 0, a.Length);
            return a;
        }

        static string Join(int[] a) => string.Join(",", a);

        static float Arg(int[] a, int i, float def = 0) => a.Length > i ? a[i] : def;

        // ================================================================ op1 对白

        /* UI_Avg.DoTalk @0x2164ea0 的名字分支（机器码 cmp w22,#9 / cmp w25,#1）：
         *   spCharID >= 1            → GData.GetCharName(spCharID)
         *   actorIdx > 9 且无 spChar → mAvgData.actorAy[actorIdx-10] 的 charID（剧本自带角色表）
         *   actorIdx <= 9 且无 spChar → 不写名字（旁白/叙述句）
         * 名字颜色真值走 GetNameColor(charID, setClr)（CgDialogUi.NameColorFor），
         * setClr = 剧本 actorNameClrAy[actorIdx-10]（仅 actor 说话路径 + dataVer>1 才有）。 */
        public string ResolveSpeaker(int actorIdx, int spCharID)
        {
            int charID = ResolveSpeakerCharID(actorIdx, spCharID, out _);
            return charID > 0 ? data.GetCharName(charID) : "";
        }

        int ResolveSpeakerCharID(int actorIdx, int spCharID, out int setClr)
        {
            int charID = 0; setClr = 0;
            if (spCharID >= 1) charID = spCharID;
            else if (actorIdx > 9)
            {
                var ex = data.GetScriptExtra(scriptId);
                int idx = actorIdx - 10;
                if (ex?.actors != null && idx >= 0 && idx < ex.actors.Length && ex.actors[idx].Length > 0)
                    charID = ex.actors[idx][0];
                // setClr 只在 actor 说话路径取（DoTalk 0x216510c：lhr nameClrAy[actorIdx-10]）
                if (ex?.nameClr != null && idx >= 0 && idx < ex.nameClr.Length) setClr = ex.nameClr[idx];
            }
            return charID;
        }

        /* op1 语音分支（DoTalk @0x2164ea0，w20 = args[3] = soundID；docs §9.2；
         * 2026-12-05 逐指令重核，分支 0x21652a4 起，>=100001 的 2D 回退落点 0x2165418）：
         *   == 1        句语音；CG 模式（mIsCgMode）且当前 CG 已在 mCgDic → 3D 人声
         *               （Play3DVoice(textID, actorIdx)），否则 2D（PlayVoice(textID)）
         *   >= 100001   同一道门：CG 模式且 CG 已在 mCgDic → Play3DVoice(soundID, actorIdx)；
         *               **否则 PlayVoice(soundID) 2D**（非 CG 模式走 cbz [0xf4] → 0x2165418
         *               `mov w1,w20`，与 ==1 的回退同构）。旧实现把"非 CG 模式"判成不出声 ——
         *               2969 条 >=100001 里凡不在 CG 下的全部静音，是错的。
         *   其它        不出声（全量 145931 条里 0 有 115818 条、1 有 27134 条、
         *               2..100000 只有 10 条、>=100001 有 2969 条）
         * 两条出声分支都先 StopVoiceBox @0x216d2c0 —— 同一时刻只留一段人声。
         * 语音名：>=100001 用 se<soundID>（2D/3D 都是它），==1 用 se<textID>。 */
        public const int VoiceNone = 0, Voice2D = 1, Voice3D = 2;

        // 最近一句 op1 的语音分支/资产名/auto 等待（探针观测）
        int lastVoiceKind = VoiceNone;
        string lastVoiceName;
        double lastAutoMs = -1;
        int lastPageCount = 1;
        int lastPageShown;
        public int LastVoiceKind => lastVoiceKind;
        public string LastVoiceName => lastVoiceName;
        public double LastAutoMs => lastAutoMs;
        /// <summary>最近一句 op1 的页数 / 已显示到第几页（0 基，探针观测 A3）。</summary>
        public int LastPageCount => lastPageCount;
        public int LastPageShown => lastPageShown;

        /* AUTO_NEXT_TIME_AY 表值不可得（2026-12-05 调查）：
         * UI_Avg.get_AutoNextTime @0x21623BC 读 UI_Avg 静态 float[3] AUTO_NEXT_TIME_AY(0x18)，
         * 索引 mAvgTextSpeed(0xEC)；数组在 UI_Avg..cctor @0x21759CC 用 InitializeArray
         * （il2cpp_array_new(3) + 0x41E7D28）从 RuntimeFieldHandle 槽 0x4F21D48/0x4F21D50 初始化。
         * 镜像里这两个槽还是编码态（UI_Avg 类在抓取会话中未初始化），metadata 里也没有
         * 可对应的 3 个 float 初值 ⇒ **表值取不到**。用统一常量替代并注明（不是真值表）。
         * 同一常量也用于 DoSceneChangeEnd(false) 的 SetAutoNextTick(AutoNextTime())。 */
        public const double AutoNextMs = 1400;

        public static int VoiceKindOf(int soundID, bool cgMode, bool cgInDict)
        {
            if (soundID == 1 || soundID >= 100001) return cgMode && cgInDict ? Voice3D : Voice2D;
            return VoiceNone;
        }

        /// <summary>op1 的语音资产名（探针用）：>=100001 → se&lt;soundID&gt;；==1 → se&lt;textID&gt;。</summary>
        public static string VoiceAssetOf(int soundID, string textId) =>
            soundID >= 100001 ? $"se{soundID}" : $"se{textId}";

        /// <summary>op1 的 auto 等待（毫秒）。【2026-12-05】args[5]=waitTick（毫秒）&gt;0 时用它：
        /// DoTalk @0x2164ea0 argc&gt;5 → mTalkWaitMSecs = args[5]×0.001，打字结束
        /// TalkTextEndFunc @0x2170900 `mTalkWaitTick&gt;0 → SetAutoNextTick(mTalkWaitTick)`；
        /// 否则走播放器缺省 max(1400, 语音时长+300)（缺省值本身不动）。
        /// 只影响"剧本显式给了等待"的句（语料 143/167078）。</summary>
        public static double AutoWaitMsOf(int[] args, double voiceDurSec)
        {
            double waitTickMs = args != null && args.Length > 5 ? args[5] : 0;
            return waitTickMs > 0 ? waitTickMs : Math.Max(1400, (voiceDurSec > 0 ? voiceDurSec : 2.0) * 1000 + 300);
        }

        async Task HandleLine(int[] args, int token)
        {
            string textId = args.Length > 2 ? args[2].ToString() : "0";
            string raw = data.GetText(textId) ?? $"〔未收录文本 {textId}〕";
            currentLineTextId = textId;
            currentLineRaw = raw;
            /* A3 op1 多页文本（2026-12-05）：UI_Avg.GetPageText @0x2682D6C =
             * raw.Split(GConst.TALK_PAGE_SPLIT, RemoveEmptyEntries)。
             * 翻页链路真值：DoTalk @0x2164EA0 只显示 mTalkPageAy[mTalkNowPage]（0x216522C）；
             * DoAvgEvt 头 @0x2162C10-0x2162C6C —— `op==1 && 0 < mTalkNowPage < mTalkPageAy.Length`
             * 时只再调 SetText(下一页)，**不递增 mAvgNowStep**；UI_Avg.SetText @0x2164E50-0x2164E84
             * 在显示时 mTalkNowPage++，非末页把 mTalkWaitTick(0x98) 清 0，末页才写 waitTick
             * 并 mAvgNowStep++、mTalkNowPage=0。故：中间页点击/auto 只翻页，末页点击才推进下一条。 */
            string[] pages = CgText.SplitPages(raw);
            if (pages.Length == 0) pages = new[] { raw };
            lastPageCount = pages.Length;
            lastPageShown = 0;
            int actorIdx = (int)Arg(args, 0), spCharID = (int)Arg(args, 4);
            currentLineActorIdx = actorIdx;
            currentLineSpCharID = spCharID;
            int setClr;
            int speakerCharID = ResolveSpeakerCharID(actorIdx, spCharID, out setClr);
            string speaker = speakerCharID > 0 ? data.GetCharName(speakerCharID) : "";
            currentSpeakerCharID = speakerCharID;
            currentSpeakerSetClr = setClr;
            ShowDialog("");
            SetSpeaker(speaker);
            // 名字颜色真值 GetNameColor(charID, setClr)（docs §9.1）：凯萨/双胞胎/女孩/自定义色各不同。
            // 无名字句（speaker 为空）复位默认色，有名字句按角色号着色。
            var nameColor = speakerCharID > 0 ? CgDialogUi.NameColorFor(speakerCharID, setClr) : CgDialogUi.NameColor;
            if (Dialog != null) Dialog.SetSpeakerColor(nameColor);
            if (speakerCharID > 0)
                LogFn($"[name] speaker={speaker} charID={speakerCharID} setClrBgr={setClr} color=#{ColorUtility.ToHtmlStringRGB(nameColor)}");
            /* A5 op1 正文色（DoAvgEvt @0x2162D78-0x2162DD0）：args[5]×0.001 → mTalkWaitMSecs(0x9C)；
             * argc != 6（即带 args[6]）时 GetColorFromBGR(args[6]) → mTalkTextColor(0xB0..0xBC)，
             * argc == 6 时把 mTalkTextOriColor(0xA0) 拷到 mTalkTextColor；UI_Avg.SetText @0x2164DC0
             * 读 mTalkTextColor 调 Com_TypeWriter.SetColor。逐句生效、下一页 SetText 重设。 */
            if (Dialog != null)
                Dialog.SetBodyColor(args.Length > 6 ? CgActors.ColorFromBGR(args[6]) : CgDialogUi.DefaultBodyColor);
            /* A6 op1 气泡态：UI_Avg.SetTalkBallon(balKind) @0x216D128 ——
             *   0x216D198 ldr [this+0x250]（mLogDataList）.Count > 1
             *   0x216D1AC balKind-1 >= 1 且 balKind-1 < 2（即 balKind ∈ {1,2}）
             * 两者与门成立才创建 mBallonVibrateEff 播一次。只由 DoTalk（首次显示）调用，
             * 翻页路径不重复触发。注意 SetTalkBallon 在 SetText **之后**调用，而 SetText 内部
             * 会 AddLog（0x2164E4C）→ Count 已含本页，故门 = "至少已有 1 条历史台词"。 */
            bool balloonWanted = pages.Length > 1 && args.Length > 1 && (args[1] == 1 || args[1] == 2);
            if (Dialog != null) Dialog.SetBalloonState(false);
            // DoTalk 的 SetTalkState 双循环（0x2165040 / 0x21653b0，名字标签之后同步执行）：
            // 说话者保持原色、其余 ×0.5；CG 模式整段跳过（mIsCgMode 门，0x2165038/0x2165194）。
            actors.SetTalkState(actorIdx, cgModeOpen);
            var t = TypeText(Dialog.BodyText, CgText.StripTags(pages[0]), Headless ? 0 : TextTypeMs);

            // 语音分支按真值走（DoTalk @0x21652a4 起，docs §9.2；2026-12-05 重核见 VoiceKindOf）：
            //   soundID == 1       → 先 StopVoiceBox，CG 模式且 CG 已装载 → 3D 人声（se<textID>），否则 2D 句语音
            //   soundID >= 100001  → 先 StopVoiceBox，CG 模式且 CG 已装载 → 3D 人声，**否则 2D**（都是 se<soundID>）
            //   其它               → 不出声（旧实现把 args[3] 当"非 0 即有语音"，多声了 2..100000 这一段）
            int soundID = (int)Arg(args, 3, 0);
            float voiceDur = 0;
            string voiceName = null;
            bool cgInDict = cgModeOpen && nowCgId != 0 && cgCreated.Contains(nowCgId);   // mCgDic 命中
            int voiceKind = VoiceKindOf(soundID, cgModeOpen, cgInDict);
            if (voiceKind != VoiceNone)
            {
                audio.StopVoiceBox();                 // 真值两条出声分支都先掐掉上一条人声
                voiceName = VoiceAssetOf(soundID, textId);
                if (data.ResolveVoice(voiceName) == null) voiceName = null;
                // F5b：Play3DVoice(voiceID, actorIdx) @0x216d3a0 带 actorIdx（DoTalk args[0] 原值，
                // 归一/回退 0 的语义在 Play3DVoice/CgActors 里，真值 @0x216d44c/@0x216d4a0）
                else voiceDur = voiceKind == Voice2D ? audio.PlayVoice(voiceName) : audio.PlayVoice3D(voiceName, actorIdx);
            }
            lastVoiceKind = voiceKind;                // 探针观测：本句实际走的语音分支
            lastVoiceName = voiceName;
            /* 已播放剧本（CanvasLog）：**逐页一条** —— 真值 AddLog 在 UI_Avg.SetText @0x2164E4C
             * 内部调用（x2 = 当前页文本），翻页的 DoAvgEvt 分支同样走 SetText → 每页各一条。
             * 因此最后一条日志 = 最后页（CgFfCameraAudit 的 lastTextLen 按最后页比）。 */
            Dialog.AddLog(speaker, CgText.StripTags(pages[0]), voiceName, nameColor);
            if (balloonWanted && Dialog.LogCount > 1) Dialog.SetBalloonState(true);
            // 【P6 设备端音频名表】bundle 名表条目的 manifest 时长恒 0 —— 打字等待期间
            // 语音装载已完成并 CacheDuration 回填，推进门在这里补取真值（装载后取）。
            if (voiceName != null && voiceDur <= 0)
            {
                var relNow = data.ResolveVoice(voiceName);
                if (relNow != null) voiceDur = data.DurationOf(relNow);
            }
            // auto 的等待：max(1400, 语音时长+300)；语音时长用 manifest 实测值（headless 也一致）。
            // op1 args[5]=waitTick（毫秒）>0 时改用它 —— 见 AutoWaitMsOf。
            var autoMs = AutoWaitMsOf(args, voiceDur > 0 ? voiceDur : 0);
            lastAutoMs = autoMs;
            /* 调试加速（CgDebugTweaks.ZeroWait，由 debug.cfg 驱动）：把自动推进门压到 0。
             * 只影响 auto 计时这一处；op15 显式等待、镜头补间、op12 过场仍按剧本真值走，
             * 因此不会让"测到的画面时刻"偏离真实时间轴。 */
            if (CgDebugTweaks.ZeroWait) autoMs = 0;
            await t.tcs.Task;                    // 打完再开始等点击（auto 计时也从这里起）
            if (token != runToken) return;
            /* 逐页等推进：中间页 mTalkWaitTick=0（SetText 清 0）→ TalkTextEndFunc @0x2170900
             * 走 AutoNextTime()（表值不可得，见 AutoNextMs）；末页才用 args[5]=waitTick/语音门。
             * 点击（Advance）在中间页只翻页，末页才让外层 Execute 的 pc++ 生效。 */
            int pageIdx = 0;
            while (true)
            {
                bool lastPage = pageIdx >= pages.Length - 1;
                double pageAutoMs = lastPage ? autoMs : AutoNextMs;
                lastAutoMs = pageAutoMs;
                if (CgDebugTweaks.ZeroWait) pageAutoMs = 0;
                await WaitForAdvance(pageAutoMs);
                if (token != runToken) return;
                if (lastPage) break;
                pageIdx++;
                lastPageShown = pageIdx;
                LogFn($"[talk] 翻页 {pageIdx + 1}/{pages.Length}");
                var tp = TypeText(Dialog.BodyText, CgText.StripTags(pages[pageIdx]), Headless ? 0 : TextTypeMs);
                Dialog.AddLog(speaker, CgText.StripTags(pages[pageIdx]), voiceName, nameColor);   // 每页一条（SetText 内 AddLog）
                await tp.tcs.Task;           // SetText 只换文字；名字/语音/气泡不重触发
                if (token != runToken) return;
            }
        }

        // ================================================================ op16 CG 装载
        //
        // 【D2（docs §10.1/§4）】op16 不直接调 ShowCGPic：块 @0x21631a0 建
        //   int[6]{args[0], args[3], args[4], args[5], args[6], args[7]}
        //   → DoSceneChange(effID=args[1], effClr=args[2], cb=ShowCGPic, arr)。
        //   args[1] 是过场特效 id（1=Fade 0.0s / 2=百叶窗 1.5s / 3=梳状 1.5s，其余即时）、
        //   args[2] 是过场颜色 —— 旧实现把它们当装载机位用，整体错 2 格（D3）。

        async Task OpShowCg(int[] args, int token)          // DoSceneChange 包装 → ShowCGPic
        {
            int eff = args.Length > 1 ? args[1] : 0;
            var color = ParseColor($"#{((uint)(args.Length > 2 ? args[2] : 0) & 0xffffff):x6}");
            int a7 = args.Length > 7 ? args[7] : 0;          // praAy[5]：>=1 装载/显示，<1 卸载/清除
            lastSceneEff = eff;
            lastSceneColor = color;
            if (eff == 2 || eff == 3)
            {
                LogFn($"[cg] op16 过场 eff={eff} {CgEffects.ColorHex(color)} 1500ms");
                await fx.RunBlindPublic(1500, true, eff == 3, color);
                if (token != runToken) return;
            }
            else if (eff == 1)
            {
                /* DoSceneChange(eff=1) = StartEffWithColor(FadeOut, 0.0s)：时长钳到 1.0s，
                 * 先 1 秒淡到实色（ShowCGPic 在回调里才执行）；之后由 op65534 / a7<1 的
                 * DoSceneChangeEnd eff=1 再 1 秒淡回。 */
                LogFn($"[cg] op16 过场 eff=1 {CgEffects.ColorHex(color)} FadeOut 1000ms（0s → 1.0s 钳制）");
                await fx.FadeEffect(color, 1000, true);
                if (token != runToken) return;
            }
            await HandleCg(args, token);
            if (token != runToken) return;
            /* ShowCGPic 尾（0x216e840）：praAy[5] >= 1 → 直接 DoAvgEvt，反向过场留给后面的
             * op65534 CgSettingOver；< 1 → 立刻 DoSceneChangeEnd(false)。
             * A10（2026-12-05）：DoSceneChangeEnd(false) 只 SetAutoNextTick(AutoNextTime()) +
             * mIsLock=false，**不调 DoAvgEvt** ⇒ 手动模式必须再点一次才继续，auto 用 AutoNextMs。 */
            if (a7 < 1)
            {
                await SceneChangeEnd(false);
                if (token != runToken) return;
                // 无文本 CG 展示门：自动播放 + NoAutoInTextlessCg 时不自动推进（等点击）。
                await WaitForAdvance(AutoNextMs, textlessCgGate: true);
            }
        }

        // ShowCGPic @0x216e404：0=卸载 / 同 id=切换（显隐翻转 + 机位照跑）/ 其它=换页
        async Task HandleCg(int[] args, int token)
        {
            /* ShowCGPic 固定动作的精确序（docs §4.3，2026-11-03 修正）：三个 id 分支先走，
             * 分支尾部的 OpenCGMode 在 0x216e630 的 mIsCgMode 门**之前**——
             *   新装载 / 同 id 重显示（OpenCGMode(true)）→ 门开 → HideAllActor 等固定动作执行
             *   同 id 可见→隐藏 / 卸载（OpenCGMode(false)）→ 门关 → 固定动作整段跳过
             * 旧实现用分支前的旧 cgModeOpen 判定：首载 CG 时错跳 HideAllActor（验收反馈
             * 'cg10282 角色 spine 全程不消失'的根因），同 id 隐藏分支又错跑。 */
            int id = args.Length > 0 ? args[0] : 0;
            // 真值 ShowCGPic 入口第一件事就是 StopVoiceBox @0x216e474（换 CG 时掐掉正在放的人声）
            audio.StopVoiceBox();
            if (id == 0)
            {
                // 真值：隐藏当前 CG → OpenCGMode(false) → mNowCgPicID=0；
                // OpenCGMode(false) 之后 mIsCgMode=false → 后面的机位块整段跳过。
                HideCg(true);
                cgModeOpen = false;
                return;
            }
            if (id == nowCgId && stage.Page != null)
            {
                if (cgVisible)
                {
                    HideCg(false);               // Hide + OpenCGMode(false) → 机位块跳过
                    cgModeOpen = false;
                }
                else
                {
                    // Show + OpenCGMode(true) → 门开 → 固定动作（HideAllActor）+ 机位/收尾照跑
                    stage.SetWorldVisible(true);
                    cgVisible = true;
                    cgModeOpen = true;
                    actors.HideAll();
                    if (Dialog != null) Dialog.HideTalk();     // 真值 ShowCGPic 尾 HideTalk：CG 模式藏对白框
                    ApplyCgLoadCamera(args, inDict: true);
                    /* 【D24 二次修 + B2】重新激活会让 SkeletonRendererCustomMaterials.OnEnable 把
                     * M_CG_Mosaic 重新灌回 CustomSlotMaterials；统一走 ReapplyCensorStrip
                     * （槽位覆盖 + Mosaic 附件 + 实际 Renderer/Separator 部件）。 */
                    CgPage.ReapplyCensorStrip(stage.Page.SAnim, stage, LogFn, stage.Page.Meta?.prefab);
                    LogFn($"[cg] 重新显示 cg{id}（机位照跑）");
                }
                return;
            }
            // id != mNowCgPicID：隐藏旧的 → mNowCgPicID=id → 在字典里 Show+ProcessCgSwitch，
            // 不在只 OpenCGMode(true)（真装载在异步链）；两条路 OpenCGMode(true) 后机位块都跑。
            string key = $"cg{id}";
            if (!data.HasPage(key)) { LogFn($"[cg] 缺少页面 {key}"); return; }
            bool inDict = cgCreated.Contains(id);
            /* 【D23】真值 ShowCGPic 的 in-dict 分支是 `cg.Show() + ProcessCgSwitch()`：
             * 复用 mCgDic 里的 CG，不重建骨架、不重置 slotStateAy（ProcessCgSwitch 只处理
             * 声音/UI 转场）。旧实现无条件 ShowPage() → CgPage.Create → BuildSlotIdxList
             * 全量硬关 Slot_nn，导致“op16[0] 隐藏 → op16[同 id] 重显示”后，剧本没有
             * 重新 show 的槽位（如 Slot_30/31 腿部）永久消失。播放器的 mCgDic 等价物
             * 只有当前页面这一份，current key 一致时直接复用。 */
            if (inDict && stage.Page != null && stage.Page.Meta.key == key)
            {
                nowCgId = id;
                cgVisible = true;
                cgModeOpen = true;
                stage.SetWorldVisible(true);
                actors.HideAll();                 // OpenCGMode(true) → 固定动作 HideAllActor
                if (Dialog != null) Dialog.HideTalk();   // 真值 ShowCGPic 尾 HideTalk（同 id 重显示）
                ApplyCgLoadCamera(args, inDict: true);
                /* 【D24 二次修 + B2】同上：复用页面重新激活后用统一入口重跑清理 */
                CgPage.ReapplyCensorStrip(stage.Page.SAnim, stage, LogFn, stage.Page.Meta?.prefab);
                LogFn($"[cg] 重新显示 {key}（复用现有页面，不重置 Slot_nn）");
                return;
            }
            bool loaded = await ShowPage(key, pc);
            if (!loaded)
            {
                // 数据不完整（bundle 未导出）时优雅降级：跳过这张 CG，对白继续跑。
                // 真值里 Addressables 装载失败也不会把整个 AVG 崩掉（RMS 走错误回调）。
                cgVisible = false;
                cgModeOpen = false;
                LogFn($"[cg] 跳过 {key}（页面装载失败，脚本继续）");
                return;
            }
            if (token != runToken) return;
            nowCgId = id;
            cgVisible = true;
            cgModeOpen = true;
            stage.SetWorldVisible(true);
            cgCreated.Add(id);
            actors.HideAll();                 // OpenCGMode(true) 在门之前 → 首载也执行 HideAllActor
            if (Dialog != null) Dialog.HideTalk();   // 真值 ShowCGPic 尾 HideTalk：首载 CG 藏对白框
            ApplyCgLoadCamera(args, inDict);
            LogFn($"[cg] show {key}{(inDict ? "（重显示：push 写入）" : "（新装载：transCG 从 (0,0,0) 起）")}");
        }

        void HideCg(bool resetId)
        {
            stage.SetWorldVisible(false);
            cgVisible = false;
            if (resetId) nowCgId = 0;
            LogFn($"[cg] hide{(resetId ? "（清空）" : "（同 id 切换）")}");
        }

        // op16 的装载机位（ShowCGPic，docs §4.3）。praAy = {args[0], args[3..7]}：
        //   praAy[1]=相机 x、praAy[2]=相机 y（/100）；praAy[3]=transCG.z（/100，**仅当 id 已在
        //   mCgDic**，新装载的 transCG 从 (0,0,0) 起）；praAy[4]=相机 roll（args[6] 原值，度）。
        //   roll 的证据：0x216e814 `scvtf s2, s0` → 0x216e82c `set_localEulerAngles(0,0,s2)`
        //   —— s2 携带 (float)praAy[4]，不是清零（docs 旧版"D4 roll 清零"是漏看 s2 寄存器）。
        //   固定动作：mCgCameraTrans 的 z 写 POS_CGCAMERA_INIT.z（播放器里是 rig 常量 -100）。
        void ApplyCgLoadCamera(int[] args, bool inDict)
        {
            float x = Arg(args, 3) / CgCameraFx.DivXY;
            float y = Arg(args, 4) / CgCameraFx.DivXY;
            float push = inDict ? Arg(args, 5) / CgCameraFx.DivZ : 0;
            float roll = Arg(args, 6);                   // 原值，不除 100
            // transCG 的 x/y（in-dict 分支写 (0, praAy[2]/100, z)，x 恒 0）——与相机 y 同值，
            // 所以重显示时 y 向净平移 = 相机 y - transCG y = 0（真值如此）
            camFx.SetCgOff(0, inDict ? y : 0);
            camFx.CamApplyNow(x, y, push, roll, rawZ: !inDict);   // fresh：transCG.z 真值=0 免钳
            LogFn($"[cg] 装载机位 x={x:F2} y={y:F2} z={camFx.st.z:F2} rot={camFx.st.rot}°"
                + $" transOff=({camFx.cgOffX:F2},{camFx.cgOffY:F2}){(inDict ? "" : "（fresh：push 不写）")}");
        }

        // 返回 false = 页面装载失败（多为 playerdata/bundles 缺少该页 bundle，未导出）；
        // 调用方（HandleCg）据此优雅降级，不让整个剧本中断。
        public async Task<bool> ShowPage(string key, int fromIndex)
        {
            var meta = data.GetPage(key);
            if (meta == null) { LogFn($"[page] 未知页面 {key}"); return false; }
            // 换页只隐藏旧页、不销毁：实例留在 pageCache 里供 op16 回切复用（真值 mCgDic）。
            // 命中预载缓存时这里只做 SetActive(true) + AttachPage —— 零磁盘 IO、零贴图解码。
            stage.DetachPage(destroy: false);
            CgPage page;
            if (!pageCache.TryGetValue(key, out page) || page == null || page.Root == null)
            {
                // 兜底：预载失败 / op7 ChangeAvg 切到没扫到的页 / 探针直接装页。
                // 正常图鉴播放路径不会走到这里。
                LogFn($"[page] {key} 未预载，播放中同步装载（降级路径）");
                if (!CreatePageIntoCache(key)) return false;
                page = pageCache[key];
            }
            /* 【2026-11-27 定位用】op16 首次上屏实测 ~800ms（[perf] spike 只报得到 408ms，
             * 之后还有一段 667ms 静默帧没有日志）。这里把 ShowPage 拆成 4 段计时，
             * 一次真机就能看出成本落在"激活 OnEnable / 定位 / 清理 / 背景"哪一段。
             * 定位完可以整段删掉（只在 Development 包里有意义）。 */
            var swShow = System.Diagnostics.Stopwatch.StartNew();
            if (page.Root != null) page.Root.SetActive(true);
            long tActive = swShow.ElapsedMilliseconds;
            page.LogFn = LogFn;   // SpineCgEvent 在 CreatePageIntoCache 里已挂一次，避免重复 +=
            /* AttachPage 自己会算 pageBounds（= page.ComputeWorldBounds()）并立刻 ApplyTransform()。
             * 【2026-11-19 回归撤销】这里曾有一行 `stage.pageBounds = null;`，把刚算好的包围盒立刻清空 →
             * ApplyTransform 的 contain 分支 `if (bb == null) return` 直接返回，相机停在上一页/默认位置，
             * spine 按 fov60 + node_scale 裸投 → 用户看到的"只有正方形显示区域"（Bug3）。
             * pageBounds 只该在"画幅切换"时清（CgStage.SetAspect），换页必须留着本页的值。 */
            stage.AttachPage(page);
            long tAttach = swShow.ElapsedMilliseconds;
            if (page.SAnim != null) page.SAnim.timeScale = 1;   // 速度走 animDt（dt×Speed），见 SetSpeedK 注释
            /* 【B2】从 pageCache 取页后 SetActive(true) 会让 SkeletonRendererCustomMaterials.OnEnable
             * 重新灌回马赛克覆盖，Separator 部件也可能重建 —— 页面真正激活后统一重跑清理。 */
            CgPage.ReapplyCensorStrip(page.SAnim, stage, LogFn, meta.prefab);
            long tCensor = swShow.ElapsedMilliseconds;
            page.RefreshPageBackgrounds();      // Bug1：复用页补齐当时缺贴图被禁用的背景四边形
            long tBg = swShow.ElapsedMilliseconds;
            LogFn($"[t] show {key} active={tActive} attach={tAttach - tActive} "
                + $"censor={tCensor - tAttach} bg={tBg - tCensor} total={tBg}ms");
            var b = stage.pageBounds;
            LogFn(b != null
                ? $"[bounds] {key} {b.Value.size.x:F0}x{b.Value.size.y:F0} unit={0.01f * meta.nodeScale:F3}"
                : $"[bounds] {key} 无法计算包围盒");
            LogFn($"[page] loaded {key} anims={meta.animations.Count} skins={meta.skins.Count}");
            LogFn($"[page] show {key} from cmd {fromIndex}");
            await Task.CompletedTask;
            return true;
        }

        TaskCompletionSource<bool> unpauseTcs;

        // op7 切换锁：Execute 在新剧本第一条指令前等待（真值 mIsLock 期间 DoAvgEvt 不被调起）
        async Task WaitTransition(int token)
        {
            while (transitionLock && token == runToken)
            {
                var tcs = transitionTcs ?? (transitionTcs = new TaskCompletionSource<bool>());
                await tcs.Task;
            }
        }

        void SetTransitionLock(bool v)
        {
            transitionLock = v;
            if (!v)
            {
                var t = transitionTcs;
                transitionTcs = null;
                t?.TrySetResult(true);
            }
        }

        async Task WaitUnpause()
        {
            if (unpauseTcs == null) unpauseTcs = new TaskCompletionSource<bool>();
            await unpauseTcs.Task;
        }

        public void SetPaused(bool v)
        {
            Paused = v;
            if (!v) { unpauseTcs?.TrySetResult(true); unpauseTcs = null; }
        }

        // 探针入口（对齐 web __player.open(scriptId, pageKey)）：先装页，再挂剧本（Paused 时停在第一条前）
        public async Task ProbeOpen(string scriptId, string pageKey)
        {
            if (!await ShowPage(pageKey, 0)) { LogFn($"[probe] 页面 {pageKey} 装载失败"); return; }
            if (pageKey.StartsWith("cg") && int.TryParse(pageKey.Substring(2), out var id))
            {
                nowCgId = id;
                cgVisible = true;
                stage.SetWorldVisible(true);
            }
            StartScript(scriptId, resetPage: false);
        }

        // ================================================================ op9 换背景

        async Task OpChangeBg(int[] args, int token)
        {
            int id = args.Length > 0 ? args[0] : 0;
            int eff = args.Length > 1 ? args[1] : 0;
            var colorHex = $"#{((uint)(args.Length > 2 ? args[2] : 0) & 0xffffff):x6}";
            var color = ParseColor(colorHex);
            lastSceneEff = eff;
            lastSceneColor = color;
            if (eff == 2 || eff == 3)
            {
                LogFn($"[bg] 过场 eff={eff} {colorHex} 1500ms");
                await fx.RunBlindPublic(1500, true, eff == 3, color);
                if (token != runToken) return;
            }
            else if (eff == 1)
            {
                /* StartEffWithColor(type=1, 0.0s)：时长钳到 1.0s，ShowBGPic 在回调里执行 */
                LogFn($"[bg] 过场 eff=1 {colorHex} FadeOut 1000ms（0s → 1.0s 钳制）");
                await fx.FadeEffect(color, 1000, true);
                if (token != runToken) return;
            }
            bool ok = stage.SetAvgBg(id);
            if (token != runToken) return;
            ClearTalkText();
            LogFn($"[bg] op9 -> {(ok ? $"bg{id:D4}" : "(空)")} (id={id} eff={eff} {colorHex})");
            /* ShowBGPic 尾：SetBGPic → ClearTalk → mAvgNowStep++ → DoAvgEvt()
             * → DoSceneChangeEnd(true)（反向擦除，cb=null 不阻塞）。 */
            _ = SceneChangeEnd(true);
        }

        /* DoSceneChangeEnd(bool toNext) @0x216ca58 —— 过场收尾（反向擦除）。
         * 真值按 mNowChangeSceneEffID（最近一次 DoSceneChange 的 effID）分支：
         *   eff=2 → ENewCamEffect.VenetianBlindIn(4)，1.5s
         *   eff=3 → ENewCamEffect.CombIn(8)，1.5s
         *   eff=1 → FadeIn(2)，0.0s → StartEffWithColor 钳到 1.0s（1 秒淡回）
         *   其它 → 无视觉（只做 AVG 收尾）
         * toNext 只决定是否传回调（回调只 SetAutoNextTick，不推进），视觉与时长相同。 */
        async Task SceneChangeEnd(bool toNext)
        {
            string tag = toNext ? "true" : "false";
            if (lastSceneEff == 2 || lastSceneEff == 3)
            {
                LogFn($"[scene] DoSceneChangeEnd({tag}) eff={lastSceneEff} "
                    + $"{CgEffects.ColorHex(lastSceneColor)} 反向过场 1500ms");
                await fx.RunBlindPublic(1500, false, lastSceneEff == 3, lastSceneColor);
            }
            else if (lastSceneEff == 1)
            {
                /* StartEffWithColor(type=2, 0.0s) 的时长被钳到 1.0s，是 1 秒 FadeIn */
                LogFn($"[scene] DoSceneChangeEnd({tag}) eff=1 "
                    + $"{CgEffects.ColorHex(lastSceneColor)} FadeIn 1000ms（0s → 1.0s 钳制）");
                await fx.FadeEffect(lastSceneColor, 1000, false);
            }
            else
            {
                LogFn($"[scene] DoSceneChangeEnd({tag}) eff={lastSceneEff} —— 无视觉（仅 AVG 收尾）");
            }
        }

        /* GColor.GetColorFromBGR @0x2792678 真值：r=v&0xff（**R 在低字节**）。
         * 旧实现按 r=高字节解析（web 同款）——灰色值碰巧无差，57/1882 个非回文颜色
         * 会 R/B 互换（docs §10.1 D18）。 */
        internal static Color ParseColor(string hex6)
        {
            uint v = Convert.ToUInt32(hex6.TrimStart('#'), 16);
            return new Color((v & 0xff) / 255f, ((v >> 8) & 0xff) / 255f, ((v >> 16) & 0xff) / 255f, 1f);
        }

        // ================================================================ 相机 op 包装

        void OpCgPos(int[] a) => camFx.CamPatch(
            Arg(a, 0) / CgCameraFx.DivXY, Arg(a, 1) / CgCameraFx.DivXY, null, null, null,
            (int)Arg(a, 2), (int)Arg(a, 3), (int)Arg(a, 4), "op20 CgPos", 5, "pos", LogFn);

        void OpCgScale(int[] a) => camFx.CamPatch(
            null, null, Arg(a, 0) / CgCameraFx.DivZ, null, null,
            (int)Arg(a, 1), (int)Arg(a, 2), (int)Arg(a, 3), "op21 CgScale", 5, "push", LogFn);

        void OpCgRotate(int[] a) => camFx.CamPatch(
            null, null, null, Arg(a, 0) / 100f, null,
            (int)Arg(a, 1), (int)Arg(a, 2), (int)Arg(a, 3), "op22 CgRotate", 5, "ang", LogFn);

        void OpCgFov(int[] a) => camFx.CamPatch(
            null, null, null, null, Arg(a, 0, 60),
            (int)Arg(a, 1), (int)Arg(a, 2), (int)Arg(a, 3), "op27 CgFOV", 4, null, LogFn);

        void OpCgRotateXYZ(int[] a)
        {
            float rx = Arg(a, 0) / 100f, ry = Arg(a, 1) / 100f;
            if (rx != 0 || ry != 0)
                LogFn($"[cam] op28 忽略 X/Y 旋转 ({rx}°, {ry}°)（需要透视相机 rig 的 X/Y 欧拉；当前只表达 Z 滚转）");
            camFx.CamPatch(
                null, null, null, Arg(a, 2) / 100f, null,
                (int)Arg(a, 3), (int)Arg(a, 4), (int)Arg(a, 5), "op28 CgRotateXYZ", 5, "ang", LogFn);
        }

        void OpCgCutPos(int[] a)
        {
            if (a.Length < 6) { LogFn($"[cgcut] op71 argc={a.Length} < 6，游戏里不执行"); return; }
            float x = Arg(a, 0) / CgCameraFx.DivXY, y = Arg(a, 1) / CgCameraFx.DivXY, z = Arg(a, 2) / CgCameraFx.DivZ;
            LogFn($"[cgcut] pos {x:F1},{y:F1},{z:F1} mode={Arg(a, 3)} ease={Arg(a, 4)} {Arg(a, 5)}ms（分格渲染未做，改走主相机）");
            camFx.CamPatch(x, y, z, null, null, (int)Arg(a, 3), (int)Arg(a, 4), (int)Arg(a, 5), "op71 CgCutPos", 4, null, LogFn);
        }

        /* op72 DoSetCgCutRotate @0x216c874：(rotateZ, setMode, easeType, actTime) →
         * 写第二套相机 mCgCutCameraTrans 的 Z 旋转。播放器没有分格渲染，与 op71 同样降级到主相机。 */
        void OpCgCutRotate(int[] a)
        {
            if (a.Length < 4) { LogFn($"[cgcut] op72 argc={a.Length} < 4，游戏里不执行"); return; }
            float rz = Arg(a, 0) / 100f;
            LogFn($"[cgcut] rotZ={rz:F1}° mode={Arg(a, 1)} ease={Arg(a, 2)} {Arg(a, 3)}ms（分格渲染未做，改走主相机）");
            camFx.CamPatch(null, null, null, rz, null,
                (int)Arg(a, 1), (int)Arg(a, 2), (int)Arg(a, 3), "op72 CgCutRotate", 4, "ang", LogFn);
        }

        // ================================================================ 新增 op 的薄包装

        async Task WaitActor(double ms)
        {
            if (ms > 0) await Sleep(ms);
        }

        /* op6 StepJump（DoAvgEvt 0x2162e98）：
         *   ldrh w9, [row + 0x20]    ; 当前表项的 step
         *   w8 = args0 + mAvgNowStep - w9 ; mAvgNowStep = w8 ; 递归 DoAvgEvt
         * 正常流 mAvgNowStep 与表项 step 相同 → 目标步号就是 args0。 */
        bool StepJump(int step, int rowStep)
        {
            if (step <= 0)
            {
                LogFn($"[op6] 目标步号 {step} <= 0，停止剧本");
                return false;
            }
            int idx = -1;
            for (int k = 0; k < cmds.Count; k++)
                if (cmds[k] != null && cmds[k].Length > 0 && cmds[k][0] == step) { idx = k; break; }
            if (idx < 0)
            {
                LogFn($"[op6] 目标步号 {step} 不在 savg{scriptId}（row step={rowStep}），停止剧本");
                return false;
            }
            pc = idx;   // 主循环下一次 cmds[pc++] 即执行目标步
            LogFn($"[op6] step {rowStep} → {step}（pc={idx}）");
            return true;
        }

        /* op7 ChangeAvg（DoChangeAvg @0x2167634）：
         *   DoStop(false)（mIsLock=true / set_GoSpeedMode(0) / FadeStopMusic / 停循环轨与震动）
         *   → StartEffWithColor(cameraEff==2 ? Comb(3) : Fade(1), 0s, GetColorFromBGR(effClr),
         *     cb=LoadAvg(args0)) → 新 AVG 装载后再反向过场（b__4/b__5）。
         * 并发口径：切换期间持 transitionLock，旧 Execute 不再推进、点击由 Advance() 丢弃；
         * 新 Execute 在锁释放前停在第一条指令前。changeAvgEpoch 作废旧协程的后续 fx 调用，
         * 用户中途 StartScript / AbortScript / 二次 ChangeAvg 时旧反向过场不会落到新剧本上。 */
        async Task OpChangeAvg(int[] args, int token)
        {
            int avgId = (int)Arg(args, 0);
            int eff = (int)Arg(args, 1);
            int clr = (int)Arg(args, 2);
            if (avgId <= 0)
            {
                LogFn($"[op7] ChangeAvg avgID={avgId} 无效，停止剧本");
                MarkScriptEnd("change-avg-invalid");
                return;
            }
            int myEpoch = ++changeAvgEpoch;
            runToken++;                       // 旧 Execute 到此为止
            int myToken = runToken;
            running = false;
            SetTransitionLock(true);          // DoStop 的 mIsLock
            /* 【切换锁必须无条件回收】set lock 之后的同步段（audio/fx/StartScript 里的
             * ClearCg/PrepareSynchronous/actors.Load）与两个 await 都可能抛异常
             * （MissingReference、bundle 异常、Addressables 空引用）。旧实现没有 try/finally，
             * 异常沿 await 冒到 Execute 的 catch → 只置 running=false，transitionLock 永远为 true，
             * 新剧本的 Execute 永久卡在 WaitTransition（无超时、无终态）。 */
            try
            {
                CancelAdvance();
                CancelSleeps();                   // 旧剧本的等待全部结清（含 DelayedCall）
                SetFastForward(false);            // DoStop: set_GoSpeedMode(0)
                audio.FadeStopBgm();              // DoStop: AudioSys.FadeStopMusic
                audio.StopAllLoops();
                audio.StopVoiceBox();
                fx.ResetOverlays();               // DoStop: VibrateEff/MotionViewEff 停止 + 旧过场失效
                autoTimerAt = -1;

                var color = ParseColor($"#{(uint)clr & 0xffffff:x6}");
                LogFn($"[op7] ChangeAvg savg{avgId} eff={eff} {CgEffects.ColorHex(color)}"
                    + $"（切换锁 epoch={myEpoch}）");
                if (eff == 2)
                {
                    await fx.RunBlindPublic(1500, true, true, color);
                }
                else
                {
                    await fx.FadeEffect(color, 1000, true);
                }
                if (myEpoch != changeAvgEpoch || myToken != runToken)
                {
                    LogFn($"[op7] 切换被新请求取代（epoch {myEpoch}→{changeAvgEpoch} token {myToken}→{runToken}），放弃旧过场");
                    return;
                }

                StartScript(avgId.ToString(), true, keepTransitionLock: true);
                int nt = runToken;
                // StartScript 的 ResetOverlays 会把遮罩 alpha 归 0；新 AVG 起播后再补反向过场。
                if (eff == 2) await fx.RunBlindPublic(1500, false, true, color);
                else await fx.FadeEffect(color, 1000, false);

                if (myEpoch == changeAvgEpoch && nt == runToken)
                    SetTransitionLock(false);     // 新剧本可以开始执行
                else
                    LogFn($"[op7] 反向过场期间剧本已再次切换（epoch={changeAvgEpoch} token={runToken}），不释放他人锁");
            }
            catch (Exception e)
            {
                LogFn($"[op7] ChangeAvg 异常：{e.GetType().Name}: {e.Message}（释放切换锁并终止）");
                Debug.LogException(e);
                // 只回收自己的锁：期间若已有新请求（epoch/token 变化），锁归它管。
                if (myEpoch == changeAvgEpoch)
                {
                    SetTransitionLock(false);
                    MarkScriptEnd("change-avg-error");
                }
            }
        }

        /* op65534 CgSettingOver：mAvgNowStep++ 后 DoSceneChangeEnd(false)。
         * 只做反向过场视觉（SceneChangeEnd），随后由 Gate 版本补点击门。 */
        async Task OpCgSettingOver()
        {
            await SceneChangeEnd(false);
        }

        /* op65534 的完整真值：DoSceneChangeEnd(false) = SetAutoNextTick(AutoNextTime()) + mIsLock=false，
         * **不调 DoAvgEvt** ⇒ 手动模式要再点一次，auto 走 AutoNextTime。 */
        async Task OpCgSettingOverGate(int token)
        {
            await OpCgSettingOver();
            if (token != runToken) return;
            // 无文本 CG 展示门：自动播放 + NoAutoInTextlessCg 时不自动推进（等点击）。
            await WaitForAdvance(AutoNextMs, textlessCgGate: true);
        }

        /* 探针：直接触发一次 op7 ChangeAvg（不依赖走到剧本第 N 步），用于切换锁/旧过场作废回归。 */
        public Task ProbeChangeAvg(int avgId, int eff, int clr)
            => OpChangeAvg(new[] { avgId, eff, clr }, runToken);

        /* 探针用：走与 op65534 相同的「收尾 + 点击门」路径（Headless/autoMode 由探针自己置成手动）。
         * 探针在返回的 Task 未完成且 awaitingAdvance==true 时断言"要再点一次"，再 Advance() 放行。 */
        public Task ProbeCgSettingOverGate() => OpCgSettingOverGate(runToken);

        /* op8 / op57–60（SpecialPic 特殊图层）：实现整体在 CgEffects.CgSpecialPic
         *（贴图 specialpic/itemNNNNN.png + RawImage，补间走 Fx.Tick 的模拟时钟），
         * Execute 里按参数表直调，见 case 8 / 57 / 58 / 59 / 60。 */

        /* A15 op61 尾（DoAvgEvt 0x2164638-0x2164648）：查下一条指令 op 码
         *   `ldrh w9,[cmdAy[step+1]+0x22]; cmp w9,#0x3D(61); b.eq 保留`
         * 下一条不是 op61 → `str wzr,[this+0x11C]`（mBulletScreenDelaySec = 0），
         * 否则保留累积延迟给同批弹幕。args[6]>=1 的清零在 AddBullet 里（另一处写入）。 */
        void ClearBulletDelayIfNextNotBullet()
        {
            if (pc < cmds.Count && cmds[pc][1] == 61) return;
            fx.bulletDelay = 0;
        }

        // ================================================================ op61 弹幕

        void AddBullet(int[] args)
        {
            int textId = args.Length > 0 ? args[0] : 0;
            string raw = data.GetText(textId.ToString());
            if (raw == null) { LogFn($"[bullet] 缺文本 {textId}"); return; }
            fx.AddBullet(args, CgText.StripTags(raw), data);
        }

        // op15 的等待（GoNextWait：t<=0 立即；0<t<200 钳到 200）
        public double OpWait(int[] args)
        {
            double ms = args.Length > 0 ? args[0] : 0;
            if (ms <= 0) return 0;
            return Math.Max(200, ms);
        }

        // ================================================================ 日志

        public void Log(string s)
        {
            debugLog.Add(s);
            // 4000 → 16384：11302/12021 这类长剧本（cb 材质诊断 + 新增 op 日志）会越过旧上限，
            // 把开头的 [particle] 装载行挤出 dump，script_checks 的 marker 断言即失效。
            // 只放大 dump 的保留窗口，不改播放行为。
            if (debugLog.Count > 16384) debugLog.RemoveAt(0);
        }

        // ================================================================ 探针 API（对齐 web __player）

        public object State() => new Dictionary<string, object>
        {
            ["page"] = stage.Page?.Meta.key,
            ["pc"] = pc,
            ["running"] = running,
            ["autoMode"] = autoMode,
            ["awaitingAdvance"] = awaitingAdvance,
            ["ff"] = fastForward,
            ["cmds"] = cmds.Count,
            ["hasSpine"] = stage.Page != null,
            ["anim"] = stage.Page?.CurrentAnimation(),
            ["cg"] = new Dictionary<string, object> { ["id"] = nowCgId, ["visible"] = cgVisible },
            ["cam"] = CamState(),
            ["particles"] = ParticleState(),
            ["actors"] = ActorState(),
            ["endKind"] = EndKind,
            ["speaker"] = currentSpeaker,
            ["logLines"] = Dialog?.LogCount ?? 0,
            ["modal"] = Modal,
        };

        // 角色层状态（探针用）
        public List<object> ActorState()
        {
            var l = new List<object>();
            foreach (var a in actors.list)
                l.Add(new Dictionary<string, object>
                {
                    ["charID"] = a.charID, ["cloth"] = a.cloth, ["name"] = a.assetName,
                    ["loaded"] = a.Root != null, ["visible"] = a.visible,
                    ["pos"] = a.transChar == null ? null : new[] { a.transChar.localPosition.x, a.transChar.localPosition.y, a.transChar.localPosition.z },
                    ["scale"] = a.transChar == null ? null : new[] { a.transChar.localScale.x, a.transChar.localScale.y, a.transChar.localScale.z },
                    ["color"] = new[] { a.setColor.r, a.setColor.g, a.setColor.b, a.setColor.a },
                    ["skelRGB"] = a.SAnim?.skeleton == null ? null : new[] { a.SAnim.skeleton.R, a.SAnim.skeleton.G, a.SAnim.skeleton.B, a.SAnim.skeleton.A },
                    ["mover"] = a.mover != null, ["scaler"] = a.scaler != null,
                });
            return l;
        }

        // 粒子层状态（探针用，对齐 TParticle 字段）
        public List<object> ParticleState()
        {
            var l = new List<object>();
            foreach (var e in particles.list)
                l.Add(new Dictionary<string, object>
                {
                    ["name"] = e.name,
                    ["loaded"] = e.gObj != null,
                    ["playing"] = e.particleSys != null && e.particleSys.isPlaying,
                    ["effPos"] = e.effPos,
                    ["pos"] = e.objTrans == null ? null : new[] { e.objTrans.localPosition.x, e.objTrans.localPosition.y, e.objTrans.localPosition.z },
                    ["scale"] = e.objTrans == null ? null : new[] { e.objTrans.localScale.x, e.objTrans.localScale.y, e.objTrans.localScale.z },
                    ["rot"] = e.objTrans == null ? null : new[] { e.objTrans.localEulerAngles.x, e.objTrans.localEulerAngles.y, e.objTrans.localEulerAngles.z },
                    ["parent"] = e.objTrans == null || e.objTrans.parent == null ? null : e.objTrans.parent.name,
                    ["sortOrder"] = e.sortOrder,
                    ["mover"] = e.mover != null, ["scaler"] = e.scaler != null, ["rotater"] = e.rotater != null,
                });
            return l;
        }

        public Dictionary<string, object> CamState() => new Dictionary<string, object>
        {
            ["state"] = new Dictionary<string, object>
            {
                ["x"] = camFx.st.x, ["y"] = camFx.st.y, ["z"] = camFx.st.z,
                ["rot"] = camFx.st.rot, ["fov"] = camFx.st.fov, ["active"] = camFx.active,
                ["cgOffX"] = camFx.cgOffX, ["cgOffY"] = camFx.cgOffY,
            },
            ["tween"] = camFx.AnyTween,
            ["lastFit"] = new Dictionary<string, object>
            {
                ["mode"] = camFx.lastFit.mode, ["dist"] = camFx.lastFit.dist,
                ["halfH"] = camFx.lastFit.halfH, ["mx"] = camFx.lastFit.mx, ["my"] = camFx.lastFit.my,
                ["th"] = camFx.lastFit.th,
            },
        };

        public List<object> VisibleInfo()
        {
            var list = new List<object>();
            var page = stage.Page;
            if (page == null || page.Skeleton == null) return list;
            for (int i = 0; i < page.Skeleton.Slots.Count; i++)
            {
                var s = page.Skeleton.Slots.Items[i];
                if (s.A < 1 || s.Attachment == null)
                    list.Add(new Dictionary<string, object>
                    {
                        ["slot"] = i + 1, ["name"] = s.Data.Name,
                        ["a"] = Math.Round(s.A, 3),
                        ["att"] = s.Attachment?.Name,
                    });
            }
            return list;
        }

        public string SlotMap() => stage.Page == null ? "" : string.Join(" ", stage.Page.slotIdxList.ConvertAll(x => x.ToString()));

        /* 探针：用内存剧本验证 op6 StepJump 的真实 pc 落点，不改当前剧本状态。
         * script 形如 cmds 的 [step, op, args...]，fromIndex 是正在执行的指令下标。 */
        public bool ProbeStepJump(List<int[]> script, int fromIndex, int targetStep)
        {
            var oldCmds = cmds;
            int oldPc = pc;
            try
            {
                cmds = script;
                pc = fromIndex + 1;
                bool ok = StepJump(targetStep, script[fromIndex][0]);
                return ok && pc >= 0 && pc < cmds.Count && cmds[pc][0] == targetStep;
            }
            finally
            {
                cmds = oldCmds;
                pc = oldPc;
            }
        }

        // 单条 op 直调（对齐 web __player.exec）：不推进 pc，用于单独验某个 op 的落地
        public object Exec(int op, int[] args)
        {
            switch (op)
            {
                case 16: _ = OpShowCg(args, runToken); break;
                case 20: OpCgPos(args); break;
                case 21: OpCgScale(args); break;
                case 22: OpCgRotate(args); break;
                case 26: camFx.OpCamera(args, LogFn); break;
                case 27: OpCgFov(args); break;
                case 28: OpCgRotateXYZ(args); break;
                case 23: stage.Page?.PlayAct(args); break;
                case 24: stage.Page?.SetSkin(args[0]); break;
                case 25: stage.Page?.SetSlotVisible(args[0], args[1] == 1, args.Length > 2 && args[2] == 1); break;
                case 64: stage.Page?.CombineSkin(args[0]); break;
                case 65: stage.Page?.ApplyCombinedSkin(); break;
                case 70:
                    camFx.cgCutOn = args[0] == 1;
                    break;
                case 71: OpCgCutPos(args); break;
                case 72: OpCgCutRotate(args); break;
                case 3: return actors.ChangeEmo((int)Arg(args, 0), (int)Arg(args, 1), args.Length > 2 && args[2] > 0);
                case 4: return actors.SetSpItem((int)Arg(args, 0), (int)Arg(args, 1), args.Length > 2 && args[2] > 0);
                case 13: return actors.MoveActor((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                    (float)(Arg(args, 3) / 1000.0), (float)(Arg(args, 4) / 1000.0));
                case 18: return actors.PlayAni((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2));
                case 19: return actors.SetCharSkin((int)Arg(args, 0), (int)Arg(args, 1));
                case 32: return actors.Flip((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2));
                case 56: return actors.Rotate((int)Arg(args, 0), Arg(args, 1) / 100f, (int)Arg(args, 2), (int)Arg(args, 3),
                    (float)(Arg(args, 4) / 1000.0), (float)(Arg(args, 5) / 1000.0));
                case 61: AddBullet(args); ClearBulletDelayIfNextNotBullet(); break;
                case 10: audio.PlayBgm(args[0]); break;
                case 11: PlaySfxOp(args); break;
                case 29: audio.SetSoundByPos(args[0] - 1, args.Length > 1 ? args[1] : 0, args.Length > 2 ? args[2] : 0); break;
                case 30:
                    if (!cgModeOpen) { LogFn("[voice3d] 非 CG 模式（mIsCgMode=false），跳过"); break; }
                    audio.PlayLoopVoice(args[0], args.Length > 1 ? args[1] : 0); break;
                case 31: PlayLoopSoundOp(args); break;
                case 65535: _ = OpFadeDoStop(runToken); break;
                case 65534: return OpCgSettingOverGate(runToken);
                case 1: return HandleLine(args, runToken);   // 探针：单句 op1（A3 翻页 / A5 颜色 / A6 气泡）
                // SpecialPic（同步落地，补间由 Fx.Tick 推进；返回阻塞 ms）
                case 8:
                    return fx.specialPic.Show((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2), (int)Arg(args, 3),
                        Arg(args, 4) * 0.01f, Arg(args, 5) * 0.01f, Arg(args, 6) * 0.01f, (float)(Arg(args, 7) / 1000.0));
                case 57:
                    return fx.specialPic.SetPos(Arg(args, 0) * 0.01f, Arg(args, 1) * 0.01f, (int)Arg(args, 2),
                        Arg(args, 3) / 1000.0, (int)Arg(args, 4), Arg(args, 5) / 1000.0);
                case 58:
                    return fx.specialPic.Move((int)Arg(args, 0), (int)Arg(args, 1), Arg(args, 2) / 1000.0, Arg(args, 3) / 1000.0);
                case 59:
                    return fx.specialPic.Rotate(Arg(args, 0) * 0.01f, (int)Arg(args, 1), (int)Arg(args, 2),
                        Arg(args, 3) / 1000.0, Arg(args, 4) / 1000.0);
                case 60:
                    return fx.specialPic.Scale(Arg(args, 0) * 0.01f, (int)Arg(args, 1), Arg(args, 2) / 1000.0,
                        (int)Arg(args, 3), Arg(args, 4) / 1000.0);
                case 2:
                    if (args.Length < 3) { LogFn($"[op2] argc={args.Length} < 3，跳过"); return -1d; }
                    return actors.ShowActor((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                        Arg(args, 3, 100) / 100f,
                        (float)(Arg(args, 4) / 1000.0),
                        (float)(Arg(args, 5) / 1000.0),
                        args.Length > 6 && args[6] == 1);
                case 17:
                    if (args.Length < 6) { LogFn($"[op17] argc={args.Length} < 6，跳过"); return -1d; }
                    return actors.CharPosScale((int)Arg(args, 0),
                        Arg(args, 1), Arg(args, 2), Arg(args, 3) / 100f,
                        (float)(Arg(args, 4) / 1000.0), (int)Arg(args, 5), (float)(Arg(args, 6) / 1000.0));
                case 63: actors.SetColor((int)Arg(args, 0), (int)Arg(args, 1)); break;
                case 66: actors.SetLerpColor((int)Arg(args, 0), (int)Arg(args, 1), args.Length > 2 && args[2] == 1); break;
                case 51:
                    return particles.SetParticle((int)Arg(args, 0), (int)Arg(args, 1),
                        Arg(args, 2) / 100f, Arg(args, 3) / 100f, Arg(args, 4) / 100f,
                        (int)Arg(args, 5, 1), (float)(Arg(args, 6) / 1000.0), (float)(Arg(args, 7) / 1000.0));
                case 52:
                    return particles.SetParticleScale((int)Arg(args, 0),
                        Arg(args, 1) / 100f, Arg(args, 2) / 100f, Arg(args, 3) / 100f,
                        (int)Arg(args, 4, 1), (float)(Arg(args, 5) / 1000.0), (float)(Arg(args, 6) / 1000.0));
                case 53:
                    return particles.SetParticleRotate((int)Arg(args, 0),
                        Arg(args, 1) / 100f, Arg(args, 2) / 100f, Arg(args, 3) / 100f,
                        (int)Arg(args, 4, 1), (float)(Arg(args, 5) / 1000.0), (float)(Arg(args, 6) / 1000.0));
                case 54:
                    particles.PlayParticle((int)Arg(args, 0), Arg(args, 1) >= 1, Arg(args, 2) > 0,
                        Arg(args, 3) > 0, Arg(args, 4, 100) / 100f);
                    break;
                case 55:
                    particles.PlayGroupParticle((int)Arg(args, 0), (int)Arg(args, 1), (int)Arg(args, 2),
                        (float)(Arg(args, 3) / 1000.0), (int)Arg(args, 4));
                    break;
                case 62:
                    particles.SetParticleSortOrder((int)Arg(args, 0), (int)Arg(args, 1));
                    break;
                case 33: return fx.SetBgMask(args);
                case 9: return OpChangeBg(args, runToken);
                case 15: return OpWait(args);
                case 12: return fx.OpScreenEffect(args);
                default: return $"unsupported op {op}";
            }
            return "ok";
        }
    }
}
