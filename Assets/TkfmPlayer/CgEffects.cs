// 屏幕特效：op12 全 mode（fade/flash/百叶窗/震动族/位移震动）、op33 BgMask、op61 弹幕。
// UI 落点 = UiCanvas（UiCamera 渲染，1 unit = 1 逻辑像素）。阻塞/非阻塞语义与 web 播放器一致。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgEffects
    {
        public CgStage stage;
        public CgCameraFx camFx;
        public CgActors actors;                      // op12 mode20 写 mActorParentTrans（docs §5.3）
        public Func<double, Task> SleepMs;           // Runner 注入（快进压缩语义）
        public Action ClearTalkText;                 // op9 的 ClearTalk 等价物
        public Action<string> LogFn = s => { };
        /* op8 / op57–60 的 SpecialPic 独立图层（UI_Avg.mImgSpecial+mTransImgSpecial 的等价物）。
         * 挂在本类下：它的位移/旋转/缩放/淡入淡出补间都走 Fx.Tick 的模拟时钟，无头泵帧与
         * Bootstrap 两条驱动路径都不需要额外接线；ResetOverlays（剧本边界）里一并复位。 */
        public readonly CgSpecialPic specialPic;

        Image fadeImage, flashImage;
        RectTransform fadeRt, flashRt;
        Font uiFont;

        // 百叶窗/梳状擦除层（10 条色带逐条翻转）
        public const int BlindCount = 10;            // NUMBEROF_VENETIANBLIND / NUMBEROF_COMB
        class BlindLayer
        {
            public RectTransform root;
            public List<Image> bars = new List<Image>();
            public bool comb;                       // true = Comb 横向色行；false = Venetian 竖向色柱
            public double step, t0;
            public bool dirOut;
            public float gapW, gapH;                // 真值 mGap（mOffset.width/height * 0.1），In 复用层时也要用
            public float[] scaleFrom = new float[BlindCount];
            public float[] scaleTarget = new float[BlindCount];
            public double[] barStart = new double[BlindCount];
        }
        readonly List<BlindLayer> blindLayers = new List<BlindLayer>();
        readonly List<(Image img, double t0, double dur, float from, float to)> uiTweens = new List<(Image, double, double, float, float)>();

        public Func<double, Task> SleepRawMs;        // 不受快进压缩（web 的 setTimeout 语义，弹幕用）

        /* R5（2026-12-05）：op12 震动落点。真值 DoCameraEff @0x21686CC 的 mode 4/5/6/9 先读
         * mIsCgMode(0xF4)：CG → mCGCameraViEff(0x3F0) 挂 CG 相机；非 CG → mAvgViEff(0x3E8) 挂
         * mActorParentTrans(0x1C8)。CgRunner 构造时注入这两个值（它持有 actors/cgModeOpen）。 */
        public Func<bool> CgModeProvider;
        public Transform ActorParentTransform;

        void SetVibrateTarget()
            => camFx.SetVibrateTarget((CgModeProvider != null && CgModeProvider()) ? null : ActorParentTransform);

        /// <summary>GEffect.IsEffing 的近似：自带补间/色带/遮罩仍在跑（A8 CanNextClick / auto 门用）。</summary>
        public bool AnyEffectBusy => uiTweens.Count > 0 || blindLayers.Count > 0 || maskTween != null;

        // ---- 验收探针（只读）：op12 色带/淡化/闪光、op33 遮罩、op61 弹幕的落地状态。
        //      快进体检要用它判断"特效有没有在剧本结束时还挂着"（详见 CgFfCameraAudit）。
        public int BlindLayerCount => blindLayers.Count;
        public int UiTweenCount => uiTweens.Count;
        public int BulletCount => bullets.Count;
        public bool MaskTweenBusy => maskTween != null;
        public float FadeAlpha => fadeImage != null && fadeImage.enabled ? fadeImage.color.a : 0f;
        /// <summary>淡出/淡入覆盖层的 RGB（探针验 op12 颜色通道：GetColorFromBGR 低字节 = R）。</summary>
        public Color FadeRgb => fadeImage != null ? fadeImage.color : Color.clear;
        public float FlashAlpha => flashImage != null && flashImage.enabled ? flashImage.color.a : 0f;

        // op33 BgMask 状态
        public float maskR, maskG, maskB, maskA;
        CgTween maskTween; Vec maskFrom, maskTo;

        // op61 弹幕
        public double bulletDelay;                   // mBulletScreenDelaySec（累积值）
        // 游戏真值（反编译 GBulletMgr / Com_BulletText，2026-11-08）：
        const int BulletLineNum = 10;          // GBulletMgr.LINE_NUM
        const float BulletYTop = 1244f;        // GBulletMgr.mYTop（InitMgr；画布中心系，上带首行）
        const float BulletYBottom = -544f;     // GBulletMgr.mYBottom（下带首行）
        const float BulletYGap = 100f;         // GBulletMgr.mYGap
        const float BulletMoveSpace = 1004f;   // Com_BulletText.MOVE_SPACE（ctor 常量）
        const float BulletShowSecs = 2f;       // GBulletMgr.DEFAULT_SHOW_SECS（hide = show + 2）
        static readonly float[] BulletMoveSpeed = { 1f, 1.5f, 2f };   // GBulletMgr.MOVE_SPEED[EAvgBulletSpeed]
        class Bullet
        {
            public RectTransform rt;           // 延迟到点才生成
            public double bornT;
            public int dir;                    // args[3]：0=RtoL 1=LtoR 2=Top 3=Bottom（决定车道带）
            public double showT, hideT;        // 车道时间窗（真值 hide = show + DEFAULT_SHOW_SECS）
            public float laneY;                // 车道 y（顶锚定系）
            public float speed;                // 播放器单位/秒（恒速，与文本宽无关——同车道不追尾的前提）
            public float width;
        }
        readonly List<Bullet> bullets = new List<Bullet>();   // 已生成、在场上的
        readonly List<Bullet>[] bulletTimeLists =             // 游戏四个 TimeList（Add 即入表，CountBullet 全表重排）
        {
            new List<Bullet>(), new List<Bullet>(), new List<Bullet>(), new List<Bullet>(),
        };
        int bulletEpoch;                                      // ClearBullets 代数（作废已排队的延迟生成）

        public CgEffects(CgStage stage, CgCameraFx camFx, Font font)
        {
            this.stage = stage; this.camFx = camFx; this.uiFont = font;
            BuildOverlays();
            specialPic = new CgSpecialPic(stage) { LogFn = s => LogFn(s) };   // LogFn 由调用方事后注入，这里延迟读
        }

        void BuildOverlays()
        {
            fadeImage = NewFullImage("Fade", 1);
            flashImage = NewFullImage("Flash", 2);
            SetAlpha(fadeImage, 0);
            SetAlpha(flashImage, 0);
        }

        Image NewFullImage(string name, int order)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(stage.UiRoot, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var img = go.AddComponent<Image>();
            img.raycastTarget = false;
            img.color = new Color(0, 0, 0, 0);
            go.transform.SetSiblingIndex(order);
            return img;
        }

        static void SetAlpha(Image img, float a)
        {
            var c = img.color; c.a = a; img.color = c;
        }

        /* op12 / op61 的颜色走 GColor.GetColorFromBGR @0x2792678（2026-12-05 逐指令核对）：
         *   ubfx w8,w0,#0,#0xff → s0 = R；ubfx w8,w0,#8,#8 → s1 = G；ubfx w8,w0,#0x10,#8 → s2 = B
         * 即 r = v & 0xff、g = (v>>8) & 0xff、b = (v>>16) & 0xff —— **R 在低字节**（int = R|G<<8|B<<16）。
         * 旧实现把低 24 位当 RRGGBB 取高字节当 R（web 同款未验证项）：R≠B 的颜色 R/B 互换，
         * 0xFF 真值是红、旧实现画成蓝。op63/op66/op9/op16 与 op33 早已按真值解，只有这里漏了。 */
        static Color FromBgrHex(int c) => CgActors.ColorFromBGR(c);

        /// <summary>探针入口：op12 / op61 的颜色解码结果（GetColorFromBGR 真值）。</summary>
        public static Color ProbeColorFromBgr(int c) => FromBgrHex(c);

        static double Now => CgCameraFx.ClockMs;

        // ================================================================ op12

        public static string EffName(int mode)
        {
            switch (mode)
            {
                case 1: return "Fade"; case 2: return "VenetianBlind"; case 3: return "Comb";
                case 4: return "Shake"; case 5: return "Vibrate"; case 6: return "VibrateContinue";
                case 7: return "Flash"; case 8: return "FlashEX"; case 9: return "ShakeNoWait";
                case 10: return "FlashMKII"; case 11: return "FadeOut"; case 12: return "FadeIn";
                case 13: return "VenetianOut"; case 14: return "VenetianIn"; case 15: return "CombOut";
                case 16: return "CombIn"; case 17: return "ShakeHorizontal"; case 18: return "ShakeVertical";
                case 19: return "StopShake"; case 20: return "MoveAndScale";
                default: return $"mode{mode}";
            }
        }

        async Task Sleep(double ms) => await SleepMs(ms);

        public async Task OpScreenEffect(int[] args)
        {
            int mode = args.Length > 0 ? args[0] : 0;
            var color = FromBgrHex(args.Length > 1 ? args[1] : 0);
            string name = EffName(mode);
            switch (mode)
            {
                case 8:
                case 10:
                {
                    /* 真链：type=1 淡到实色(mFlashEXFadeTime=args[2]) → 保持(mFlashEXContinueTime=args[3])
                     * → type=2 淡回(mFlashEXFadeTime)。起始必须从 0 淡入，旧实现一帧顶到 1。 */
                    float inMs = EffTimeMs(args.Length > 2 ? args[2] : 0);
                    float holdMs = Math.Max(0, args.Length > 3 ? args[3] : 0);
                    ClearBlindLayers();
                    ClearFadeOverlay();
                    ClearFlashOverlay();
                    flashImage.color = new Color(color.r, color.g, color.b, 0);
                    uiTweens.Add((flashImage, Now, inMs, 0, 1));
                    await Sleep(inMs);
                    if (holdMs > 0) await Sleep(holdMs);
                    uiTweens.RemoveAll(t => t.img == flashImage);
                    uiTweens.Add((flashImage, Now, inMs, 1, 0));
                    await Sleep(inMs);
                    LogFn($"[eff] {name} #{ColorHex(color)} in={inMs} hold={holdMs} out={inMs}");
                    return;
                }
                case 11:
                {
                    /* type=1 FadeOut（mFadeFrom=0）：从透明重新淡到实色；
                     * args[2]<=0 时 StartEffWithColor 钳到 1.0s。 */
                    float ms = EffTimeMs(args.Length > 2 ? args[2] : 0);
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms（阻塞，a 0→1）");
                    await FadeEffect(color, ms, true);
                    return;
                }
                case 12:
                {
                    /* type=2 FadeIn（mFadeFrom=1）：总是从满遮色开始淡到透明；
                     * args[2]<=0 时钳到 1.0s；cb=null 不阻塞。 */
                    float ms = EffTimeMs(args.Length > 2 ? args[2] : 0);
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms（不阻塞：cb=null，a 1→0）");
                    _ = FadeEffect(color, ms, false);
                    return;
                }
                case 2:
                case 3:
                {
                    /* 2026-11-05 审计更正：2/3 不是"只盖不退"，真值是
                     * Out 1.5s（回调 DoPlayCameraEffEnd(2/3)）→ ClearTalk → In 1.5s，
                     * 整段阻塞 3.0s（语料 mode 2 有 43 条）。 */
                    bool comb = mode == 3;
                    LogFn($"[eff] {name} #{ColorHex(color)} Out 1500ms → ClearTalk → In 1500ms"
                        + $"（DoPlayCameraEffEnd({mode})）");
                    await RunBlind(1500, true, comb, color);
                    ClearTalkText?.Invoke();
                    await RunBlind(1500, false, comb, color);
                    return;
                }
                case 13: case 14: case 15: case 16:
                {
                    // 13-16 取 args[2]；<=0 时 StartEffWithColor 钳到 1.0s
                    double ms = EffTimeMs(args.Length > 2 ? args[2] : 0);
                    bool dirOut = mode == 13 || mode == 15;
                    bool comb = mode >= 15;      // Comb = 横向色行；Venetian = 竖向色柱
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms 10 条{(comb ? "横" : "竖")}带");
                    var done = RunBlind(ms, dirOut, comb, color);
                    if (dirOut) await done;   // Out 组传了回调 → 等盖子落下；In 组立即推进
                    return;
                }
                case 17:
                case 18:
                {
                    /* D10（docs §10.1）：PlayCameraShake @0x216e9d8 ——
                     *   抖动时长 = args[1]/1000（LocalMove_5 的 duration），
                     *   args[3]/1000 只是**推进延迟**（DelayedCall，<=0 立即推进）。
                     * 旧实现把 args[3] 当抖动时长、args[1] 不用，正好装反。
                     * R5：落点 = mActorParentTrans（0x1C8，无 mIsCgMode 分支，0x216EA9C 起）；
                     * CG 模式下角色根被关，抖动自然不可见（不再平移 UiCamera）。 */
                    float amount = Math.Abs(args.Length > 2 ? args[2] : 0);
                    float durMs = Math.Max(0, args.Length > 1 ? args[1] : 0);
                    float delayMs = Math.Max(0, args.Length > 3 ? args[3] : 0);
                    camFx.shakeTarget = ActorParentTransform;
                    camFx.StartCameraShake(mode == 17, amount, durMs);
                    LogFn($"[eff] {name} 位移={amount}px 抖动时长={durMs}ms 推进延迟={delayMs}ms"
                        + $"（落点 {(ActorParentTransform != null ? "mActorParentTrans" : "UiCamera")}）");
                    if (delayMs > 0) await Sleep(delayMs);
                    return;
                }
                case 9:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    SetVibrateTarget();
                    camFx.StartVibrate(0, (args.Length > 1 ? args[1] : 0) / 100f, ms);
                    LogFn($"[eff] {name} 震动 {ms}ms（NoWait：不阻塞）");
                    return;
                }
                case 4:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    SetVibrateTarget();
                    camFx.StartVibrate(0, (args.Length > 1 ? args[1] : 0) / 100f, ms);
                    LogFn($"[eff] {name} 震动 {ms}ms（阻塞）");
                    await Sleep(ms);
                    return;
                }
                case 5:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 1300;
                    SetVibrateTarget();
                    camFx.StartVibrate(1, (args.Length > 1 ? args[1] : 0) / 100f, ms, 5, 0.2f);
                    LogFn($"[eff] {name} 震动 {ms}ms（TweenVibrate speed=5 interval=0.2s，阻塞）");
                    await Sleep(ms);
                    return;
                }
                case 6:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    float speed = (args.Length > 3 ? args[3] : 0) / 100f;
                    SetVibrateTarget();
                    camFx.StartVibrate(1, (args.Length > 1 ? args[1] : 0) / 100f, ms, speed, ms / 1000f);
                    LogFn($"[eff] {name} 震动 {ms}ms（speed={speed}, interval={(ms / 1000f):F2}s，不阻塞）");
                    return;
                }
                case 19:
                    camFx.StopCameraShake();
                    camFx.StopVibrate("StopShake");
                    LogFn($"[eff] {name}（停止震动）");
                    return;
                case 7:
                {
                    /* 真链（2026-11-05 审计）：type=1 0.5s 淡到实色（`fmov s0,#0.5`）
                     * → DoPlayCameraEffEnd(7) → type=2 0.3s 淡回（常量 0xBE1AEC）
                     * → In 结束才推进；共阻塞 800ms。args[2]/args[3] 不参与。 */
                    LogFn($"[eff] {name} #{ColorHex(color)} 500ms 淡到实色 → 300ms 淡回（共 800ms，阻塞）");
                    await FadeEffect(color, 500, true);
                    await FadeEffect(color, 300, false);
                    return;
                }
                case 20:
                {
                    /* D11（docs §10.1）：mode 20 读 args[9] → 要求 argc>=10（0x2169894 `cmp #9; b.ls`）。
                     * docs §5.3：pos1=(args1,args2)、pos2=(args3,args4) 不除 100；
                     * scale1/2=(args5/100,args6/100)；先写 pos1/scale1，再按 args7(ease)/args8(ms)
                     * 补间到 pos2/scale2；args9 只作推进延迟。落点 mActorParentTrans。 */
                    if (args.Length < 10)
                    {
                        LogFn($"[eff] {name} argc={args.Length} < 10（游戏 cmp #9; b.ls → 抛 IndexOutOfRange 卡住；"
                            + "播放器按宽容处理跳过）");
                        return;
                    }
                    float tweenMs = Math.Max(0, args[8]);
                    float delayMs = Math.Max(0, args[9]);
                    LogFn($"[eff] {name} 补间={tweenMs}ms ease={args[7]} 推进延迟={delayMs}ms");
                    actors?.MoveAndScale(args[1], args[2], args[3], args[4],
                        args[5] / 100f, args[6] / 100f, args[7], tweenMs);
                    if (delayMs > 0) await Sleep(delayMs);
                    return;
                }
                case 1:
                {
                    /* 真链：type=1/time=0 与回调里的 type=2/time=0 都被钳到 1.0s：
                     * 1.0s 淡到实色 → ClearTalk → 1.0s 淡回，共阻塞 2.0s。 */
                    LogFn($"[eff] {name} #{ColorHex(color)} FadeOut 1000ms → ClearTalk → FadeIn 1000ms"
                        + "（0s → 1.0s 钳制）");
                    await FadeEffect(color, 1000, true);
                    ClearTalkText?.Invoke();
                    await FadeEffect(color, 1000, false);
                    return;
                }
                default:
                    LogFn($"[op12] 未实现 {name} [{Join(args)}]（不阻塞）");
                    return;
            }
        }

        internal static string ColorHex(Color c) => $"#{((int)(c.r * 255) << 16 | (int)(c.g * 255) << 8 | (int)(c.b * 255)):x6}";
        static string Join(int[] a) => string.Join(",", a);

        // Runner/探针用的公开入口
        public Task RunBlindPublic(double ms, bool dirOut, bool comb, Color color) => RunBlind(ms, dirOut, comb, color);

        public void ClearBlindLayers()
        {
            foreach (var l in blindLayers)
                if (l.root != null) UnityEngine.Object.DestroyImmediate(l.root.gameObject);
            blindLayers.Clear();
        }

        /* CameraEff 单例：任何一次 StartEffWithColor 都会重置实例状态，fade 覆盖层随之作废 */
        public void ClearFadeOverlay()
        {
            uiTweens.RemoveAll(t => t.img == fadeImage);
            if (fadeImage != null) SetAlpha(fadeImage, 0);
        }

        public void ClearFlashOverlay()
        {
            uiTweens.RemoveAll(t => t.img == flashImage);
            if (flashImage != null) SetAlpha(flashImage, 0);
        }

        /* StartEffWithColor @0x234D2B0：effTime<=0 → mEffTime=1.0s（fcsel s0,s12,1.0,gt） */
        public static float EffTimeMs(double ms) => ms > 0 ? (float)ms : 1000f;

        /* type=1 FadeOut（0→1）/ type=2 FadeIn（1→0）。CameraEff 单例：先取代色带/flash。 */
        public Task FadeEffect(Color color, double ms, bool dirOut)
        {
            ClearBlindLayers();
            ClearFlashOverlay();
            uiTweens.RemoveAll(t => t.img == fadeImage);
            fadeImage.color = new Color(color.r, color.g, color.b, dirOut ? 0f : 1f);
            uiTweens.Add((fadeImage, Now, ms, dirOut ? 0f : 1f, dirOut ? 1f : 0f));
            return Sleep(ms);
        }

        // 百叶窗/梳状擦除：10 条色带逐条翻转；每条带的翻转时刻是 step*i（真值 DrawByEffType）
        async Task RunBlind(double ms, bool dirOut, bool comb, Color color)
        {
            BlindLayer layer = null;
            if (!dirOut)
            {
                for (int i = blindLayers.Count - 1; i >= 0; i--)
                {
                    var l = blindLayers[i];
                    if (l.root == null) { blindLayers.RemoveAt(i); continue; }
                    if (l.comb == comb) { layer = l; break; }
                }
            }
            /* CameraEff 单例：新一次 StartEffWithColor 会重置实例状态。
             * Out 直接清掉旧色带层；In 只保留要复用（同方向）的那一层。 */
            if (dirOut)
            {
                ClearBlindLayers();
            }
            else
            {
                for (int i = blindLayers.Count - 1; i >= 0; i--)
                {
                    if (blindLayers[i] == layer) continue;
                    var l = blindLayers[i];
                    if (l.root != null) UnityEngine.Object.DestroyImmediate(l.root.gameObject);
                    blindLayers.RemoveAt(i);
                }
            }
            ClearFadeOverlay();
            ClearFlashOverlay();
            if (layer == null)
            {
                layer = new BlindLayer { comb = comb };
                var go = new GameObject(comb ? "BlindComb" : "BlindVenetian", typeof(RectTransform));
                go.layer = CgStage.LayerUi;
                go.transform.SetParent(stage.UiRoot, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                go.AddComponent<RectMask2D>();       // 对应 web 的 overflow:hidden（+2px 重叠会越界）
                float gapW = (stage.ViewW + 2f) * 0.1f;   // 真值 mGap = mOffset.width*0.1
                float gapH = (stage.ViewH + 2f) * 0.1f;   // Comb 用高度算
                layer.gapW = gapW;
                layer.gapH = gapH;
                for (int i = 0; i < BlindCount; i++)
                {
                    var b = new GameObject("bar" + i, typeof(RectTransform));
                    b.layer = CgStage.LayerUi;
                    b.transform.SetParent(rt, false);
                    var brt = (RectTransform)b.transform;
                    // 几何/pivot 由 SetBarRect 统一落位（必须 pivot 先于 offset）；
                    // 这里只定初始缩放，Out/In 的 scaleFrom 会在下方循环里按真值写。
                    brt.localScale = new Vector3(0, 1, 1);
                    var img = b.AddComponent<Image>();
                    img.raycastTarget = false;
                    img.color = color;
                    layer.bars.Add(img);
                }
                layer.root = rt;
                blindLayers.Add(layer);
            }
            /* 真值节奏（InitByEffType / UpdateEffValAy @0x234c8b4）：
             * Venetian：每片填满 mGapTime=ms*0.3125，第 i 片在 (i+1)*0.2*mGapTime
             *   = (i+1)*0.0625*ms 开始，第 9 片 0.9375*ms 完成，ms 时结束；
             *   首片确实延迟一个 stagger（UpdateEffValAy 的 mNowGapTime 从 0 开始）。
             * Comb：InitByEffType 的 Comb 分支不写 mGapTime、也不置 mIsUpdateEffValAy；
             *   DrawByEffType 读的是整段 mFadeValue —— 10 行同步、全程线性，没有 stagger。 */
            layer.dirOut = dirOut;
            layer.t0 = Now;
            double fillMs = comb ? Math.Max(1, ms) : Math.Max(8, ms * 0.3125);
            double staggerMs = Math.Max(2, ms * 0.0625);
            layer.step = fillMs;
            for (int i = 0; i < layer.bars.Count; i++)
            {
                var brt = layer.bars[i].rectTransform;
                bool originLeft = comb
                    ? (dirOut ? (i % 2 == 0) : (i % 2 == 1))
                    : dirOut;                       // Venetian：Out 左 / In 右
                SetBarRect(layer, i, originLeft);   // 必须先 pivot 后 offset（见方法注释）
                layer.scaleFrom[i] = dirOut ? 0 : 1;
                layer.scaleTarget[i] = dirOut ? 1 : 0;
                layer.barStart[i] = comb ? 0 : staggerMs * (i + 1);
                var s = brt.localScale;
                s.x = layer.scaleFrom[i]; s.y = 1; s.z = 1;
                brt.localScale = s;
                layer.bars[i].color = color;
            }
            await Sleep(ms);
            if (!dirOut && layer.root != null)
            {
                // 【DestroyImmediate 而非 Destroy】无头会话（CgHeadlessSession.Frame）是手动泵帧，
                // 不走 PlayerLoop —— 延迟销毁**永不落盘**，"已销毁"的色带层会一直渲染
                // （D2 的 eff=2 Out 层曾被 ResetOverlays 销毁后仍整屏盖黑）。web 的 el.remove()
                // 是同步语义，这里用 DestroyImmediate 对齐。
                UnityEngine.Object.DestroyImmediate(layer.root.gameObject);
                blindLayers.Remove(layer);
            }
        }

        /* 叶片落位：**必须先写 anchor/pivot、再写 offsetMin/Max**。
         * Unity 的 RectTransform.pivot setter 只改 m_Pivot，不会保持矩形位置；
         * 旧实现先 offset 再改 pivot，固定锚点的轴会整体平移半个条宽（Venetian X）/
         * 半行高（Comb Y），第 0 片被推出自己的格子（左缘/顶缘裸边），
         * In 复用层再次只改 pivot 还会整体左移一条宽，右侧露边。
         * 真值几何（CameraEff.Initial @0x234D1E0 / InitByEffType @0x234D020 /
         * DrawByEffType @0x234C9E4）：mOffset=(-1,-1,W+2,H+2)，mGap=对应边*0.1，
         * 第 i 片起点 = -1 + i*mGap，条宽/高 = mGap+2；
         * Venetian Out 左锚 / In 右锚；Comb Out 偶左奇右 / In 偶右奇左（读 mFadeValue）。 */
        void SetBarRect(BlindLayer l, int i, bool originLeft)
        {
            var brt = l.bars[i].rectTransform;
            if (!l.comb)
            {
                float left = -1f + i * l.gapW;
                brt.anchorMin = new Vector2(0f, 0f);
                brt.anchorMax = new Vector2(0f, 1f);
                brt.pivot = new Vector2(originLeft ? 0f : 1f, 0.5f);
                brt.offsetMin = new Vector2(left, 0f);
                brt.offsetMax = new Vector2(left + l.gapW + 2f, 0f);
            }
            else
            {
                float top = -1f + i * l.gapH;
                brt.anchorMin = new Vector2(0f, 1f);
                brt.anchorMax = new Vector2(1f, 1f);
                brt.pivot = new Vector2(originLeft ? 0f : 1f, 1f);
                brt.offsetMin = new Vector2(0f, -(top + l.gapH + 2f));
                brt.offsetMax = new Vector2(0f, -top);
            }
        }

        // Tick：SpecialPic 图层补间 + 色带缩放 + fade/flash 的 alpha 补间 + 弹幕推进
        public void Tick(double now, float dt)
        {
            specialPic?.Tick(now);
            for (int i = uiTweens.Count - 1; i >= 0; i--)
            {
                var (img, t0, dur, from, to) = uiTweens[i];
                if (img == null) { uiTweens.RemoveAt(i); continue; }
                float t = dur <= 0 ? 1 : Mathf.Clamp01((float)((now - t0) / dur));
                SetAlpha(img, Mathf.Lerp(from, to, t));
                if (t >= 1) uiTweens.RemoveAt(i);
            }
            foreach (var l in blindLayers)
            {
                if (l.root == null || l.scaleTarget == null) continue;
                for (int i = 0; i < l.bars.Count; i++)
                {
                    float t = Mathf.Clamp01((float)((now - l.t0 - l.barStart[i]) / l.step));
                    float v = Mathf.Lerp(l.scaleFrom[i], l.scaleTarget[i], t);
                    var s = l.bars[i].rectTransform.localScale;
                    s.x = v;
                    l.bars[i].rectTransform.localScale = s;
                }
            }
            for (int i = bullets.Count - 1; i >= 0; i--)
            {
                var b = bullets[i];
                if (b.rt == null) { bullets.RemoveAt(i); continue; }
                var p = b.rt.anchoredPosition;
                p.x -= b.speed * dt;
                b.rt.anchoredPosition = p;
                if (p.x < -(stage.ViewW + b.width))
                {
                    UnityEngine.Object.DestroyImmediate(b.rt.gameObject);
                    bullets.RemoveAt(i);
                    bulletTimeLists[b.dir].Remove(b);   // 真值：UpdateMgr/Recycle 出表；车道在下次 CountBullet 才回收
                }
            }
        }

        public (int layers, int bars, bool vertical, bool covered) BlindState()
        {
            var alive = blindLayers.Where(l => l.root != null).ToList();
            var last = alive.LastOrDefault();
            if (last == null || last.bars.Count == 0) return (alive.Count, 0, false, false);
            bool covered = true;
            foreach (var b in last.bars)
            {
                if (b.rectTransform.localScale.x <= 0.9f) { covered = false; break; }
            }
            // vertical = 竖条（Venetian）；Comb 是横向色行，vertical=false
            return (alive.Count, last.bars.Count, !last.comb, covered);
        }

        /// <summary>探针用：当前最后一层第 index 片的 offsetMin/offsetMax（相对锚点）。
        /// 真值几何下 Venetian 的 offsetMin.x 恒为 -1+i*gap（与 pivot 朝左/朝右无关），
        /// Comb 的 offsetMax.y 恒为 -top = 1-i*gap。旧实现 pivot 后置会把这两个值
        /// 平移半条宽/半行（`rect` 是 pivot 相对量，测不出该偏移，必须读 offset）。</summary>
        public (Vector2 min, Vector2 max) BlindBarOffset(int index)
        {
            var l = blindLayers.LastOrDefault(x => x.root != null);
            if (l == null || index < 0 || index >= l.bars.Count) return (Vector2.zero, Vector2.zero);
            var brt = l.bars[index].rectTransform;
            return (brt.offsetMin, brt.offsetMax);
        }

        public void ResetOverlays()
        {
            if (fadeImage != null) { var c = fadeImage.color; c.a = 0; fadeImage.color = c; }
            if (flashImage != null) { var c = flashImage.color; c.a = 0; flashImage.color = c; }
            uiTweens.Clear();
            // SpecialPic 图层随剧本边界复位（杀补间、摘贴图；pngCache 里的贴图留着复用）
            specialPic?.Reset();
            camFx.StopCameraShake();
            camFx.StopAllMotion();
            camFx.StopVibrate(null);
            ClearBgMask();
            ClearBullets();
            foreach (var l in blindLayers)
                if (l.root != null) UnityEngine.Object.DestroyImmediate(l.root.gameObject);   // 同上：无头泵帧不会落盘延迟销毁
            blindLayers.Clear();
        }

        // ================================================================ op33 BgMask

        // 返回需要阻塞的毫秒（真值 GoNextWait(args[4])；参数不足 5 → 0 不阻塞）
        public double SetBgMask(int[] args)
        {
            if (args.Length < 5)
            {
                LogFn($"[bgmask] 参数不足 5 个（{Join(args)}）—— 真值 args.Length<5 直接跳过");
                return 0;
            }
            uint c = (uint)args[0];
            /* D18 真值：op33 走 GColor.GetColorFromBGRA @0x2792768，R 在低字节
             * （int = R | G<<8 | B<<16 | A<<24）。旧 Unity 实现按 AARRGGBB 解，R/B 互换。 */
            float ta = ((c >> 24) & 0xff) / 255f;
            float tr = c & 0xff, tg = (c >> 8) & 0xff, tb = (c >> 16) & 0xff;
            int setMode = args[1];
            int ease = args[2];
            double fadeMs = Math.Max(0, args[3]);
            double waitMs = Math.Max(0, args[4]);
            maskFrom = Vec.Of(maskR, maskG, maskB, rot: maskA);
            maskTo = Vec.Of(tr, tg, tb, rot: ta);

            if (setMode > 3)
            {
                LogFn($"[bgmask] setMode={setMode} >3 —— 真值什么都不做（仍按 args[4] 阻塞）");
            }
            else if (setMode == 0 || fadeMs <= 0)
            {
                maskR = tr; maskG = tg; maskB = tb; maskA = ta;
                maskTween = null;
                Apply();
                LogFn($"[bgmask] 直设 #{MaskHex()} a={ta:F3}");
            }
            else
            {
                /* D9（docs §10.1）：setMode 1=单次、2=SetLoops(-1,Restart)、3=SetLoops(-1,Yoyo)
                 * （表 0xc1c115）。旧实现把 2 当 Yoyo、3 当单次，是 §10.4 已勘误的旧读法。 */
                maskTween = new CgTween
                {
                    t0 = Now, dur = fadeMs, ease = ease,
                    loop = setMode == 2 ? CgLoop.Restart : (setMode == 3 ? CgLoop.Yoyo : CgLoop.None),
                };
                LogFn($"[bgmask] 补间 #{MaskHex()} a={ta:F3} {fadeMs}ms ease={ease} mode={setMode}"
                    + (setMode == 2 ? "（Restart 循环）" : setMode == 3 ? "（Yoyo 循环）" : ""));
            }
            /* 真值末尾 GoNextWait(args[4], immediate=true)：t<=0 立即，0<t<0.2 钳到 0.2s */
            return waitMs > 0 ? Math.Max(200, waitMs) : 0;
        }

        void Apply() => stage.ApplyBgMask(maskR, maskG, maskB, maskA);

        string MaskHex() => $"#{((int)maskR << 16 | (int)maskG << 8 | (int)maskB):x6}";

        public bool UpdateBgMask(double now)
        {
            if (maskTween == null) return false;
            var s = maskTween.At(now);
            maskR = maskFrom.x + (maskTo.x - maskFrom.x) * s.k;
            maskG = maskFrom.y + (maskTo.y - maskFrom.y) * s.k;
            maskB = maskFrom.z + (maskTo.z - maskFrom.z) * s.k;
            maskA = maskFrom.rot + (maskTo.rot - maskFrom.rot) * s.k;
            if (maskTween.loop == CgLoop.None && s.done) maskTween = null;
            Apply();
            return true;
        }

        public void ClearBgMask()
        {
            maskR = maskG = maskB = 0; maskA = 0;
            maskTween = null;
            Apply();
        }

        public (float r, float g, float b, float a, bool tween) MaskState()
            => (maskR, maskG, maskB, maskA, maskTween != null);

        // ================================================================ op61 弹幕

        // 游戏真值（反编译）：GBulletMgr.FONT_SIZE[EAvgBulletSize] = { Default 80, Big 100, Small 60 }。
        // 数组初值经 Roslyn 隐藏字段 SHA256 命名验证；UI_Avg.prefab 弹幕模板 BulletText 的
        // Text.fontSize=80（=Default 档）双重确认。画布逻辑高 GConst.UI_HEIGHT = 2688。
        static readonly int[] BulletFontSize = { 80, 100, 60 };
        const float BulletUiHeight = 2688f;

        public void AddBullet(int[] args, string text, CgData data)
        {
            if (args.Length < 6) { LogFn($"[bullet] argc={args.Length} < 6，游戏里不执行"); return; }
            if (args.Length >= 7 && args[6] >= 1) bulletDelay = 0;   // 真值：先清零累积延迟
            // 顺序很重要：真值先把 args[5]*0.001 累加进 mBulletScreenDelaySec，再取用当 delay
            bulletDelay += Math.Max(0, args[5]) / 1000.0;
            double delayMs = bulletDelay * 1000;
            var color = FromBgrHex(args.Length > 4 ? args[4] : 0xffffff);
            if (string.IsNullOrEmpty(text)) { LogFn($"[bullet] 缺文本 {args[0]}"); return; }
            int size = Mathf.Clamp(args.Length > 1 ? args[1] : 0, 0, 2);       // args[1]=EAvgBulletSize
            int speedIdx = Mathf.Clamp(args.Length > 2 ? args[2] : 0, 0, BulletMoveSpeed.Length - 1);  // args[2]=EAvgBulletSpeed
            int dir = Mathf.Clamp(args.Length > 3 ? args[3] : 0, 0, 3);        // args[3]=EAvgBulletDir
            /* 真值：AddBullet 先把弹幕压入 dir 对应的 TimeList（show=累加后的延迟，
             * hide=show+DEFAULT_SHOW_SECS），DoAvgEvt 随后调 CountBullet→GetStaticPos 全表重排车道。 */
            var b = new Bullet
            {
                dir = dir,
                showT = bulletDelay,
                hideT = bulletDelay + BulletShowSecs,
                speed = BulletMoveSpeed[speedIdx] * BulletMoveSpace * stage.ViewH / BulletUiHeight,
            };
            bulletTimeLists[dir].Add(b);
            RecountLanes(dir);
            _ = SpawnBulletLater(delayMs, text, color, size, b);   // 原始 setTimeout 语义：不受快进压缩
            LogFn($"[bullet] {args[0]} \"{Trunc(text, 16)}\" delay={delayMs}ms {ColorHex(color)} size={size} speed={speedIdx} dir={dir} laneY={b.laneY:F1}");
        }

        /* GBulletMgr.GetStaticPos（@0x27917AC）逐条移植：列表按入表顺序走，
         * 与前一条时间窗重叠（show < prev.hide）就换下一道（%LINE_NUM 回绕）；
         * show 追平 lastHide（此前所有同带弹幕都已收场）则回 0 道。
         * 车道 y = yBase + lane*yGap，RtoL/Top 用上带(1244,-100)，LtoR/Bottom 用下带(-544,+100)。 */
        void RecountLanes(int dir)
        {
            var list = bulletTimeLists[dir];
            if (list.Count == 0) return;
            bool topBand = dir == 0 || dir == 2;
            float yBase = topBand ? BulletYTop : BulletYBottom;
            float yGap = topBand ? -BulletYGap : BulletYGap;
            double lastHide = 0;
            int lane = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (i == 0) { b.laneY = GameYToTop(yBase); lastHide = b.hideT; continue; }
                if (b.showT < list[i - 1].hideT) lane = (lane + 1) % BulletLineNum;
                if (b.showT >= lastHide) { lastHide = b.hideT; lane = 0; }
                b.laneY = GameYToTop(yBase + lane * yGap);
            }
            // SetPosY 对整表生效（含未生成的：生成时用 laneY）
            foreach (var b in list)
            {
                if (b.rt == null) continue;
                var p = b.rt.anchoredPosition;
                p.y = b.laneY;
                b.rt.anchoredPosition = p;
            }
        }

        // 游戏弹幕 y 是画布中心系向上为正；播放器子弹锚定顶边 (0,1)、向下为负。
        // 上带 lane0（游戏 y=1244）应在顶边下方 1244k 处 → y_top = gameY*k - ViewH/2（负值）。
        float GameYToTop(float gameY) => gameY * (stage.ViewH / BulletUiHeight) - stage.ViewH / 2f;

        async Task SpawnBulletLater(double delayMs, string text, Color color, int size, Bullet b)
        {
            int epoch = bulletEpoch;
            if (delayMs > 0) await SleepRawMs(delayMs);
            if (epoch != bulletEpoch) return;   // 期间 ClearBullets：作废（web 版同款 isConnected 检查）
            var go = new GameObject("bullet", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(stage.UiRoot, false);
            var rt = (RectTransform)go.transform;
            var txt = go.AddComponent<Text>();
            txt.font = uiFont;
            txt.fontSize = Mathf.RoundToInt(BulletFontSize[size] * stage.ViewH / BulletUiHeight);
            txt.fontStyle = FontStyle.Normal;   // BulletText 模板无加粗
            txt.color = color;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;
            txt.text = text;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.5f);   // BulletText 模板 Outline
            outline.effectDistance = new Vector2(1, -1);         // 同上
            Canvas.ForceUpdateCanvases();
            float w = rt.rect.width;
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 0.5f);
            // 真值起点 x = HALF+1（HALF=UI_WIDTH/2），换算到播放器画布 ≈ ViewW+k；y = 车道
            rt.anchoredPosition = new Vector2(stage.ViewW + stage.ViewH / BulletUiHeight, b.laneY);
            b.rt = rt;
            b.bornT = Now;
            b.width = w;
            bullets.Add(b);
        }

        public void ClearBullets()
        {
            bulletDelay = 0;
            bulletEpoch++;
            foreach (var b in bullets)
                if (b.rt != null) UnityEngine.Object.DestroyImmediate(b.rt.gameObject);   // 同上：无头泵帧不会落盘延迟销毁
            bullets.Clear();
            for (int i = 0; i < bulletTimeLists.Length; i++) bulletTimeLists[i].Clear();
        }

        static string Trunc(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));
    }

    /* ================================================================
     * SpecialPic 图层（op8 / op57–60）= UI_Avg.mImgSpecial（UITexture : RawImage）
     * + mTransImgSpecial。真值（2026-12-05 逐指令核对，2.3.0 dump.cs + 2-binary）：
     *
     *   prefab：UI_Avg/CanvasButton/ImgSpecial —— anchor(0.5,0.5)-(0.5,0.5)、
     *     sizeDelta(100,100)、pivot(0.5,0.5)；CanvasButton 自带嵌套 Canvas（排在
     *     CanvasTextBack 之后 ⇒ 图层压在对白框之上、弹窗画布之下）。
     *   资源名 AVG_SP_PIC_NAME = "item{0:D5}"：独立 Texture2D（GTextureSys.SetTextureAsync
     *     @0x286A034 → RawImage.texture），不是 Sprite/Prefab/Spine。本地导出
     *     specialpic/itemNNNNN.png（36 张/29 id，缺 item00162）。
     *
     *   <DoShowSpecialPic>d__229.MoveNext @0x2187CE0（op8）：
     *     SetTextureAsync → SetNativeSize → (showTime<0 ? 1 : showTime)、(scale<0 ? 1 : scale)
     *     → localScale = (scale, scale, z)
     *     → showEff（EItemShowEff，跳表 0xC1C199）：Show=0 α=1 / Hide=1 α=0 /
     *       FadeIn=2 α=0→1(showTime) / FadeOut=3 α=1→0(showTime)
     *     → KillSpecialMover → showKind（EItemShowKind）：
     *       Direct=0（及越界）：anchoredPosition=(x,y)，showEff∈{0,2} 时 eulerAngles 归零，
     *         尾 GoNextWait(showTime, chkZero:true)
     *       UtoD/DtoU/LtoR/RtoLShow=1..4：eulerAngles 归零，起点 = SetSpecialPos(kind,x,y)，
     *         DOAnchorPos 到 (x,y)，OnComplete = GoNext
     *       HideToU/D/L/R=5..8：DOAnchorPos 到 SetSpecialPos(kind,x,y)，OnComplete = GoNext
     *     SetSpecialPos @0x216FF68（跳表 0xC1C176；常量 0xBE179C=1.1 / 0xBE18CC=−1.1）：
     *       纵向 kind → (showX, ±(全屏H + 图H)/2 × 1.1)；横向 kind → (±(全屏W + 图W)/2 × 1.1, showY)
     *       （全屏 = mTransFullScreen.rect，图 = mTransImgSpecial.sizeDelta）
     *
     *   DoSpecialPicPos @0x21679B4（op57：posX/100, posY/100, setMode, moveTime/1000,
     *     ease, nextCmdTime/1000）：mode 0 直设 / 1 单次 / 2 Restart / 3 Yoyo / 4 Incremental
     *     （跳表 0xC1C102），尾 GoNextWait(next, true)。
     *   DoSpecialPicMovement @0x2167BD8（op58：actKind=args[0], praVal=args[1],
     *     moveTime=args[2]/1000, nextCmdTime=args[3]/1000 —— DoAvgEvt 块 @0x2164060 的
     *     ldp s0,s1,[x20,#0x28] / ldp w1,w2,[x20,#0x20]）：
     *       UpAndDown=1 → (cur.x, cur.y − 100.0)（0xC2C80000）；LeftAndRight=2 → (cur.x + 100.0, cur.y)
     *         （0x42C80000），ease = mTweenEaseCurveAy[praVal]（曲线数组未导出 → 线性）；
     *       Shake=3 → SetShakeDuration(moveTime, praVal==0 ? 1.5 : praVal/100, cb) 后
     *         GoNextWait(next, true)；Vibrate=4 → SetVibrateSwitch(同, 0.2, 5) 后立即 ++ 递归。
     *   DoSpecialPicRotate @0x216802C（op59：angle/100, setMode, ease, moveTime/1000,
     *     next/1000）：moveTime<=0 → 视作 mode 0；mode 0 直设 / 1、4 单次 / 2 Restart / 3 Yoyo
     *     （跳表 0xC1C10B）；Z 欧拉角。
     *   DoSpecialPicScale @0x2168214（op60：scale/100, setMode, moveTime/1000, ease, next/1000）：
     *     mode 0 直设 / 1 单次 / 2、4 Restart / 3 Yoyo（跳表 0xC1C110）；localScale 的 x=y。
     * ================================================================ */
    public class CgSpecialPic
    {
        public const float OffscreenMargin = 1.1f;       // SetSpecialPos：屏外留 10% 余量
        public const float MoveDelta = 100f;             // DoSpecialPicMovement 的 ±100
        public const float ShakeDefaultRange = 1.5f;     // praVal==0 的缺省幅度
        public const float VibrateSecs = 0.2f;           // Vibrate=4：SetVibrateSwitch(·, 0.2, 5)
        /* CanvasButton 嵌套 Canvas 的 sortingOrder 未从 prefab 取到；取"紧贴 CanvasTextBack(6)
         * 之上、弹窗画布(20)之下"，与真值的层序关系（在对白框之后）一致。 */
        public const int CanvasSortOrder = 7;

        public readonly RectTransform Rt;                // mTransImgSpecial
        public readonly RawImage Img;                    // mImgSpecial（UITexture : RawImage）
        readonly CgStage stage;
        public Action<string> LogFn = s => { };

        public int PicID { get; private set; } = -1;     // 当前贴图 picID（-1 = 未装载）
        public string TexName => Img != null && Img.texture != null ? Img.texture.name : null;
        public string TexPath { get; private set; }       // 实际载入的 png 路径（LoadPng 不写 texture.name）
        public bool HasTexture => Img != null && Img.texture != null;
        public bool Visible => HasTexture && Img.enabled && Img.color.a > 0f;
        public float Alpha => Img != null ? Img.color.a : 0f;
        public Vector2 AnchoredPos => Rt != null ? Rt.anchoredPosition : Vector2.zero;
        public Vector3 LocalScale => Rt != null ? Rt.localScale : Vector3.one;
        public float AngleZ => Rt != null ? Rt.localEulerAngles.z : 0f;

        CgTween mover, rotater, scaler;                  // mSpecialMover / mSpecialRotaoer / mSpecialScaler
        Vec moverTo, rotaterTo, scalerTo;
        CgTween fader;                                   // showEff FadeIn/FadeOut 的 DOFade
        float fadeFrom, fadeTo;
        bool shaking;                                    // mSpecialVibrateEff
        double shakeT0, shakeDur;
        float shakeRange;
        Vector2 shakeBase;

        public bool MoverBusy => mover != null;
        public bool RotaterBusy => rotater != null;
        public bool ScalerBusy => scaler != null;
        public bool FaderBusy => fader != null;
        public bool Shaking => shaking;
        public int MoveLoop => mover != null ? mover.loop : CgLoop.None;
        public int RotLoop => rotater != null ? rotater.loop : CgLoop.None;
        public int ScaleLoop => scaler != null ? scaler.loop : CgLoop.None;
        public Vec MoveTo => moverTo;

        public CgSpecialPic(CgStage stage)
        {
            this.stage = stage;
            var go = new GameObject("ImgSpecial", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            Rt = (RectTransform)go.transform;
            Rt.SetParent(stage.UiRoot, false);
            Rt.anchorMin = Rt.anchorMax = new Vector2(0.5f, 0.5f);
            Rt.pivot = new Vector2(0.5f, 0.5f);
            Rt.anchoredPosition = Vector2.zero;
            Rt.sizeDelta = new Vector2(100f, 100f);
            var canvas = go.AddComponent<Canvas>();          // UI_Avg/CanvasButton 自带嵌套 Canvas
            canvas.overrideSorting = true;
            canvas.sortingOrder = CanvasSortOrder;
            Img = go.AddComponent<RawImage>();
            Img.raycastTarget = false;
            // 无贴图时 RawImage 会画一块白 quad（UGUI 对 null texture 用 s_WhiteTexture），必须关掉
            Img.enabled = false;
        }

        void SetAlpha(float a)
        {
            var c = Img.color; c.a = a; Img.color = c;      // UITexture.set_Alpha
        }

        /* 资源路径：dataRoot/specialpic/itemNNNNN.png（设备端自包含布局与 PC playerdata 同份）
         * → webPublic/specialpic/（PC 导出目录）。返回 false = 本地缺该资源（记日志、不出图）。 */
        public bool TryLoad(int picID)
        {
            if (picID <= 0) return HasTexture;              // picID=0："item00000" 装不到，沿用上一张
            string rel = $"item{picID:D5}.png";
            string p = Path.Combine(stage.Data.dataRoot, "specialpic", rel);
            if (!File.Exists(p) && !string.IsNullOrEmpty(stage.Data.webPublic)
                && !string.Equals(stage.Data.webPublic, stage.Data.dataRoot, StringComparison.OrdinalIgnoreCase))
                p = Path.Combine(stage.Data.webPublic, "specialpic", rel);
            if (!File.Exists(p))
            {
                LogFn($"[op8] SpecialPic item{picID:D5} 本地缺资源（{rel}），跳过显示");
                return false;
            }
            var tex = stage.LoadPng(p);
            if (tex == null) { LogFn($"[op8] SpecialPic item{picID:D5} 解码失败（{p}）"); return false; }
            Img.texture = tex;                              // RawImage.set_texture
            Img.SetNativeSize();                            // SetNativeSize：sizeDelta = 贴图原生像素
            Img.enabled = true;
            PicID = picID;
            TexPath = p;
            return true;
        }

        // GoNextWait(waitTime, chkZero:true)：t<=0 立即推进，否则 DelayedCall（下限 0.2s）
        public static double GoNextWaitMs(double ms) => ms > 0 ? Math.Max(200.0, ms) : 0.0;

        Vector2 FullSize()
        {
            var r = stage.UiRoot != null ? ((RectTransform)stage.UiRoot).rect.size : Vector2.zero;
            return (r.x > 1f && r.y > 1f) ? r : new Vector2(stage.ViewW, stage.ViewH);
        }

        /* SetSpecialPos(showKind, showX, showY)：滑入起点 / 滑出终点的屏外位。
         * 1、5（上）→ y = +(全屏H+图H)/2×1.1；2、6（下）→ ×(−1.1)；
         * 3、7（左）→ x = −(全屏W+图W)/2×1.1；4、8（右）→ +1.1。 */
        public Vector2 OffscreenPos(int kind, Vector2 show)
        {
            var full = FullSize();
            var pic = Rt.sizeDelta;
            switch (kind)
            {
                case 1: case 5: return new Vector2(show.x, (full.y + pic.y) * 0.5f * OffscreenMargin);
                case 2: case 6: return new Vector2(show.x, (full.y + pic.y) * 0.5f * -OffscreenMargin);
                case 3: case 7: return new Vector2((full.x + pic.x) * 0.5f * -OffscreenMargin, show.y);
                default: return new Vector2((full.x + pic.x) * 0.5f * OffscreenMargin, show.y);
            }
        }

        void KillMover() => mover = null;                   // KillSpecialMover @0x216E214
        void KillRotater() => rotater = null;               // KillSpecialRotator @0x216F390
        void KillScaler() => scaler = null;                 // KillSpecialScaler @0x216E248

        // DOAnchorPos(target, end, duration) + SetEase：duration<=0 直接到位
        void StartMove(Vector2 end, double durSec, int ease, int loop = CgLoop.None)
        {
            var cur = Rt.anchoredPosition;
            if (durSec <= 0) { Rt.anchoredPosition = end; mover = null; return; }
            mover = new CgTween
            {
                t0 = CgCameraFx.ClockMs, dur = durSec * 1000.0, ease = ease, loop = loop,
                from = Vec.Of(cur.x, cur.y, 0), to = Vec.Of(end.x, end.y, 0),
            };
            moverTo = mover.to;
        }

        void StartFade(float from, float to, double durSec)
        {
            if (durSec <= 0) { SetAlpha(to); fader = null; return; }
            fadeFrom = from; fadeTo = to;
            fader = new CgTween { t0 = CgCameraFx.ClockMs, dur = durSec * 1000.0, ease = 1, loop = CgLoop.None };
        }

        void StartShake(float range, double durSec)
        {
            shakeBase = Rt.anchoredPosition;
            shakeRange = Math.Max(0f, range);
            shakeT0 = CgCameraFx.ClockMs;
            shakeDur = Math.Max(1, durSec * 1000.0);
            shaking = true;
        }

        /* op8 DoShowSpecialPic(picID, showKind, showEff, ease, x, y, scale, showTime)：
         * x/y/scale 已 /100、showTime 已 /1000。返回阻塞毫秒：
         *   Show(1..4)/Hide(5..8) = showTime（OnComplete=GoNext）；Direct = GoNextWait(showTime,true)。 */
        public double Show(int picID, int kind, int eff, int ease, float x, float y, float scale, float timeSec)
        {
            bool loaded = TryLoad(picID);
            if (timeSec < 0) timeSec = 1f;
            if (scale < 0) scale = 1f;
            var ls = Rt.localScale;
            Rt.localScale = new Vector3(scale, scale, ls.z);
            KillMover();
            fader = null;
            switch (eff)                                     // EItemShowEff（跳表 0xC1C199）
            {
                case 1: SetAlpha(0f); break;                 // Hide
                case 2: SetAlpha(0f); StartFade(0f, 1f, timeSec); break;    // FadeIn
                case 3: SetAlpha(1f); StartFade(1f, 0f, timeSec); break;    // FadeOut
                default: SetAlpha(1f); break;                // Show（0）与越界值同块
            }
            double wait;
            if (kind >= 1 && kind <= 4)
            {
                Rt.localEulerAngles = Vector3.zero;
                var end = new Vector2(x, y);
                Rt.anchoredPosition = OffscreenPos(kind, end);        // 起点 = SetSpecialPos(kind,x,y)
                StartMove(end, timeSec, ease);
                wait = Math.Max(1.0, timeSec * 1000.0);
            }
            else if (kind >= 5 && kind <= 8)
            {
                StartMove(OffscreenPos(kind, new Vector2(x, y)), timeSec, ease);
                wait = Math.Max(1.0, timeSec * 1000.0);
            }
            else
            {
                Rt.anchoredPosition = new Vector2(x, y);
                if (eff == 0 || eff == 2) Rt.localEulerAngles = Vector3.zero;
                wait = GoNextWaitMs(timeSec * 1000.0);
            }
            LogFn($"[op8] SpecialPic id={picID} kind={kind} eff={eff} ease={ease} pos=({x:F0},{y:F0}) "
                  + $"scale={scale:F2} time={timeSec:F3}s tex={(loaded ? TexName : "无")} "
                  + $"rect=({Rt.sizeDelta.x:F0}x{Rt.sizeDelta.y:F0}) wait={wait:F0}ms");
            return wait;
        }

        /* op57 DoSpecialPicPos：mode 0 直设 / 1 单次 / 2 Restart / 3 Yoyo / 4 Incremental。
         * 返回 GoNextWait(nextCmdTime, true)。 */
        public double SetPos(float x, float y, int setMode, double moveSec, int ease, double nextSec)
        {
            KillMover();
            if (shaking) shaking = false;                    // 位置指令优先：停掉在途震动，避免它写回旧基准位
            var end = new Vector2(x, y);
            if (setMode == 0 || moveSec <= 0) Rt.anchoredPosition = end;
            else if (setMode >= 1 && setMode <= 4)
            {
                int loop = setMode == 1 ? CgLoop.None : setMode == 2 ? CgLoop.Restart
                         : setMode == 3 ? CgLoop.Yoyo : CgLoop.Incr;
                StartMove(end, moveSec, ease, loop);
            }
            LogFn($"[op57] SpecialPicPos ({x:F0},{y:F0}) mode={setMode} ease={ease} move={moveSec:F3}s next={nextSec:F3}s");
            return GoNextWaitMs(nextSec * 1000.0);
        }

        /* op58 DoSpecialPicMovement(actKind=args[0], praVal=args[1], moveTime=args[2]/1000,
         * nextCmdTime=args[3]/1000)。返回阻塞毫秒。 */
        public double Move(int actKind, int praVal, double moveSec, double nextSec)
        {
            double wait;
            var cur = Rt.anchoredPosition;
            switch (actKind)
            {
                case 1:                                     // UpAndDown：真值常量 0xC2C80000 = −100.0
                    KillMover();
                    StartMove(new Vector2(cur.x, cur.y - MoveDelta), moveSec, 1);
                    wait = GoNextWaitMs(nextSec * 1000.0);
                    break;
                case 2:                                     // LeftAndRight：0x42C80000 = +100.0
                    KillMover();
                    StartMove(new Vector2(cur.x + MoveDelta, cur.y), moveSec, 1);
                    wait = GoNextWaitMs(nextSec * 1000.0);
                    break;
                case 3:                                     // Shake：SetShakeDuration(moveTime, range, cb)
                    StartShake(praVal == 0 ? ShakeDefaultRange : praVal * 0.01f, moveSec);
                    wait = GoNextWaitMs(nextSec * 1000.0);
                    break;
                case 4:                                     // Vibrate：SetVibrateSwitch(·, 0.2, 5) 后立即递归
                    StartShake(praVal == 0 ? ShakeDefaultRange : praVal * 0.01f, VibrateSecs);
                    wait = 0;
                    break;
                default:
                    wait = 0;
                    break;
            }
            LogFn($"[op58] SpecialPicMovement kind={actKind} praVal={praVal} move={moveSec:F3}s next={nextSec:F3}s wait={wait:F0}ms");
            return wait;
        }

        /* op59 DoSpecialPicRotate(rotateAngle, setMode, easeType, moveTime, nextCmdTime)：
         * moveTime<=0 → 视作 mode 0；mode 0 直设 / 1、4 单次 / 2 Restart / 3 Yoyo。 */
        public double Rotate(float angleZ, int setMode, int ease, double moveSec, double nextSec)
        {
            if (moveSec <= 0) setMode = 0;
            KillRotater();
            if (setMode == 0 || setMode > 4)
            {
                if (setMode == 0) Rt.localEulerAngles = new Vector3(0f, 0f, angleZ);
            }
            else
            {
                int loop = setMode == 2 ? CgLoop.Restart : setMode == 3 ? CgLoop.Yoyo : CgLoop.None;
                float from = Rt.localEulerAngles.z;
                rotater = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = Math.Max(1, moveSec * 1000.0), ease = ease, loop = loop,
                    from = Vec.Of(0f, 0f, from), to = Vec.Of(0f, 0f, angleZ),
                };
                rotaterTo = rotater.to;
            }
            LogFn($"[op59] SpecialPicRotate z={angleZ:F1}° mode={setMode} ease={ease} move={moveSec:F3}s next={nextSec:F3}s");
            return GoNextWaitMs(nextSec * 1000.0);
        }

        /* op60 DoSpecialPicScale(picScale, setMode, moveTime, easeType, nextCmdTime)：
         * mode 0 直设 / 1 单次 / 2、4 Restart / 3 Yoyo。 */
        public double Scale(float s, int setMode, double moveSec, int ease, double nextSec)
        {
            KillScaler();
            if (setMode == 0 || setMode > 4)
            {
                if (setMode == 0)
                {
                    var ls = Rt.localScale;
                    Rt.localScale = new Vector3(s, s, ls.z);
                }
            }
            else if (moveSec <= 0)
            {
                var ls = Rt.localScale;
                Rt.localScale = new Vector3(s, s, ls.z);
            }
            else
            {
                int loop = (setMode == 2 || setMode == 4) ? CgLoop.Restart : setMode == 3 ? CgLoop.Yoyo : CgLoop.None;
                var ls = Rt.localScale;
                scaler = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = moveSec * 1000.0, ease = ease, loop = loop,
                    from = Vec.Of(ls.x, ls.y, ls.z), to = Vec.Of(s, s, ls.z),
                };
                scalerTo = scaler.to;
            }
            LogFn($"[op60] SpecialPicScale {s:F2} mode={setMode} ease={ease} move={moveSec:F3}s next={nextSec:F3}s");
            return GoNextWaitMs(nextSec * 1000.0);
        }

        // 剧本边界（fx.ResetOverlays）：杀补间、摘贴图、变换归零。pngCache 里的贴图留着复用。
        public void Reset()
        {
            KillMover(); KillRotater(); KillScaler();
            fader = null; shaking = false;
            if (Rt == null) return;
            Rt.anchoredPosition = Vector2.zero;
            Rt.localScale = Vector3.one;
            Rt.localEulerAngles = Vector3.zero;
            PicID = -1;
            TexPath = null;
            if (Img == null) return;
            // 先摘引用再清缓存：ReleaseForGallery 随后 ClearPngCache 会销毁 pngCache 里的贴图
            Img.texture = null;
            Img.enabled = false;
            SetAlpha(1f);
        }

        // 每帧（CgEffects.Tick，模拟时钟）
        public void Tick(double now)
        {
            if (Rt == null) return;
            if (mover != null)
            {
                var s = mover.At(now);
                var f = mover.from;
                Rt.anchoredPosition = new Vector2(
                    f.x + (moverTo.x - f.x) * s.k, f.y + (moverTo.y - f.y) * s.k);
                if (s.done) mover = null;
            }
            if (rotater != null)
            {
                var s = rotater.At(now);
                var f = rotater.from;
                Rt.localEulerAngles = new Vector3(0f, 0f, f.z + (rotaterTo.z - f.z) * s.k);
                if (s.done) rotater = null;
            }
            if (scaler != null)
            {
                var s = scaler.At(now);
                var f = scaler.from;
                Rt.localScale = new Vector3(
                    f.x + (scalerTo.x - f.x) * s.k, f.y + (scalerTo.y - f.y) * s.k, f.z + (scalerTo.z - f.z) * s.k);
                if (s.done) scaler = null;
            }
            if (fader != null)
            {
                var s = fader.At(now);
                SetAlpha(fadeFrom + (fadeTo - fadeFrom) * s.k);
                if (s.done) fader = null;
            }
            if (shaking)
            {
                // VibrateEff：震动期间随机偏移，结束 SetToOri 回原位（与 op13 同款确定性双正弦）
                if (now >= shakeT0 + shakeDur)
                {
                    Rt.anchoredPosition = shakeBase;
                    shaking = false;
                }
                else
                {
                    float ox = Mathf.Sin((float)(now * 0.07) + 1.7f) * shakeRange;
                    float oy = Mathf.Cos((float)(now * 0.09) + 2.3f) * shakeRange;
                    Rt.anchoredPosition = new Vector2(shakeBase.x + ox, shakeBase.y + oy);
                }
            }
        }
    }
}
