// 屏幕特效：op12 全 mode（fade/flash/百叶窗/震动族/位移震动）、op33 BgMask、op61 弹幕。
// UI 落点 = UiCanvas（UiCamera 渲染，1 unit = 1 逻辑像素）。阻塞/非阻塞语义与 web 播放器一致。
using System;
using System.Collections.Generic;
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
        public Func<double, Task> SleepMs;           // Runner 注入（快进压缩语义）
        public Action ClearTalkText;                 // op9 的 ClearTalk 等价物
        public Action<string> LogFn = s => { };

        Image fadeImage, flashImage;
        RectTransform fadeRt, flashRt;
        Font uiFont;

        // 百叶窗/梳状擦除层（10 条色带逐条翻转）
        public const int BlindCount = 10;            // NUMBEROF_VENETIANBLIND / NUMBEROF_COMB
        class BlindLayer
        {
            public RectTransform root;
            public List<Image> bars = new List<Image>();
            public bool vertical;
            public double step, t0;
            public bool dirOut;
            public float[] scaleFrom = new float[BlindCount];
            public float[] scaleTarget = new float[BlindCount];
            public double[] barStart = new double[BlindCount];
        }
        readonly List<BlindLayer> blindLayers = new List<BlindLayer>();
        readonly List<(Image img, double t0, double dur, float from, float to)> uiTweens = new List<(Image, double, double, float, float)>();

        public Func<double, Task> SleepRawMs;        // 不受快进压缩（web 的 setTimeout 语义，弹幕用）

        // op33 BgMask 状态
        public float maskR, maskG, maskB, maskA;
        CgTween maskTween; Vec maskFrom, maskTo;

        // op61 弹幕
        public double bulletDelay;                   // mBulletScreenDelaySec（累积值）
        class Bullet { public RectTransform rt; public float speed; public double bornT; public float width; }
        readonly List<Bullet> bullets = new List<Bullet>();

        public CgEffects(CgStage stage, CgCameraFx camFx, Font font)
        {
            this.stage = stage; this.camFx = camFx; this.uiFont = font;
            BuildOverlays();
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

        static Color FromBgrHex(int c)
        {
            // web: '#'+((args|0)>>>0 & 0xffffff) —— 取低 24 位按 RRGGBB 用（未验证项，与 web 一致）
            int r = ((c & 0xffffff) >> 16) & 0xff, g = ((c & 0xffffff) >> 8) & 0xff, b = c & 0xff;
            return new Color(r / 255f, g / 255f, b / 255f, 1f);
        }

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
                    // FlashEX / FlashMKII：即时顶到纯色 → 保持 → 淡出（web 的 CSS 时序）
                    float inMs = Math.Max(16, args.Length > 2 ? args[2] : 50);
                    float holdMs = Math.Max(0, args.Length > 3 ? args[3] : 0);
                    flashImage.color = color;
                    SetAlpha(flashImage, 1);
                    await Sleep(inMs);
                    if (holdMs > 0) await Sleep(holdMs);
                    uiTweens.Add((flashImage, Now, inMs, 1, 0));
                    await Sleep(inMs);
                    LogFn($"[eff] {name} #{ColorHex(color)} in={inMs} hold={holdMs} out={inMs}");
                    return;
                }
                case 11:
                {
                    /* 【验收修复】必须在覆盖 color **之前**采 from：旧实现先 `fadeImage.color = color`
                     * （alpha 顶到 1）再采 from=1 → 补间 1→1 无效 = FadeOut 瞬切黑。
                     * web 端 CSS transition 之所以对，是浏览器自动从"当前透明度"动画 —— 这里对齐：
                     * 只换色不动 alpha，补间 当前a → 1。 */
                    float ms = Math.Max(16, args.Length > 2 ? args[2] : 300);
                    float from = fadeImage.color.a;
                    fadeImage.color = new Color(color.r, color.g, color.b, from);
                    uiTweens.Add((fadeImage, Now, ms, from, 1));
                    await Sleep(ms);
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms（阻塞，a {from:F2}→1）");
                    return;
                }
                case 12:
                {
                    /* FadeIn：从**当前** alpha 补间到 0（web 同款语义：CSS opacity → '0'）。
                     * 紧跟 mode 11 之后时当前=1 → 1→0 黑幕升起；单发时当前=0 → 无视觉（对齐 web）。 */
                    float ms = Math.Max(16, args.Length > 2 ? args[2] : 300);
                    float from = fadeImage.color.a;
                    fadeImage.color = new Color(color.r, color.g, color.b, from);
                    uiTweens.Add((fadeImage, Now, ms, from, 0));
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms（不阻塞：cb=null，a {from:F2}→0）");
                    return;
                }
                case 2:
                case 3:
                case 13: case 14: case 15: case 16:
                {
                    // 2/3 是字面量 1.5s 的"只盖不退"版（mode 13/15 同源）；13-16 取 args[2]
                    int effMode = mode == 2 ? 13 : mode == 3 ? 15 : mode;
                    double ms = (mode == 2 || mode == 3) ? 1500 : Math.Max(16, args.Length > 2 ? args[2] : 1000);
                    bool dirOut = effMode == 13 || effMode == 15;
                    bool vertical = effMode >= 15;
                    LogFn($"[eff] {name} #{ColorHex(color)} {ms}ms 10 条{(vertical ? "纵" : "横")}带");
                    var done = RunBlind(ms, dirOut, vertical, color);
                    if (dirOut) await done;   // Out 组传了回调 → 等盖子落下；In 组立即推进
                    return;
                }
                case 17:
                case 18:
                {
                    /* D10（docs §10.1）：PlayCameraShake @0x216e9d8 ——
                     *   抖动时长 = args[1]/1000（LocalMove_5 的 duration），
                     *   args[3]/1000 只是**推进延迟**（DelayedCall，<=0 立即推进）。
                     * 旧实现把 args[3] 当抖动时长、args[1] 不用，正好装反。 */
                    float amount = Math.Abs(args.Length > 2 ? args[2] : 0);
                    float durMs = Math.Max(0, args.Length > 1 ? args[1] : 0);
                    float delayMs = Math.Max(0, args.Length > 3 ? args[3] : 0);
                    camFx.StartCameraShake(mode == 17, amount, durMs);
                    LogFn($"[eff] {name} 位移={amount}px 抖动时长={durMs}ms 推进延迟={delayMs}ms");
                    if (delayMs > 0) await Sleep(delayMs);
                    return;
                }
                case 9:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    camFx.StartVibrate(0, (args.Length > 1 ? args[1] : 0) / 100f, ms);
                    LogFn($"[eff] {name} 震动 {ms}ms（NoWait：不阻塞）");
                    return;
                }
                case 4:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    camFx.StartVibrate(0, (args.Length > 1 ? args[1] : 0) / 100f, ms);
                    LogFn($"[eff] {name} 震动 {ms}ms（阻塞）");
                    await Sleep(ms);
                    return;
                }
                case 5:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 1300;
                    camFx.StartVibrate(1, (args.Length > 1 ? args[1] : 0) / 100f, ms, 5, 0.2f);
                    LogFn($"[eff] {name} 震动 {ms}ms（TweenVibrate speed=5 interval=0.2s，阻塞）");
                    await Sleep(ms);
                    return;
                }
                case 6:
                {
                    float ms = (args.Length > 2 ? args[2] : 0) != 0 ? args[2] : 200;
                    float speed = (args.Length > 3 ? args[3] : 0) / 100f;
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
                    /* D7（docs §10.1）：mode 7 = `StartEffWithColor(type=1, 0.5s 字面量, color, cb)`
                     * （0x2168e8c `fmov s0,#0.5`），args[2]/args[3] 根本没读，阻塞到过场结束
                     * （EffEndFunc 组）。type=1 的视觉与 mode 1 同样未确证（docs §10.2），不做视觉。 */
                    LogFn($"[eff] {name} #{ColorHex(color)} StartEffWithColor(type=1, 0.5s 字面量)："
                        + "args[2]/args[3] 不参与；type=1 视觉未确证，按字面量阻塞 500ms");
                    await Sleep(500);
                    return;
                }
                case 20:
                {
                    /* D11（docs §10.1）：mode 20 读 args[9] → 要求 argc>=10（0x2169894 `cmp #9; b.ls`）。
                     * 旧实现无门槛，缺参时用 0 兜底继续跑。语料恒 10，0 命中，属补齐真值。 */
                    if (args.Length < 10)
                    {
                        LogFn($"[eff] {name} argc={args.Length} < 10（游戏 cmp #9; b.ls → 抛 IndexOutOfRange 卡住；"
                            + "播放器按宽容处理跳过）");
                        return;
                    }
                    float tweenMs = Math.Max(0, args[8]);
                    float delayMs = Math.Max(0, args[9]);
                    LogFn($"[eff] {name} 补间={tweenMs}ms ease={args[7]} 推进延迟={delayMs}ms（作用于 AVG 角色层，不做）");
                    if (delayMs > 0) await Sleep(delayMs);
                    return;
                }
                case 1:
                    LogFn($"[eff] {name} #{ColorHex(color)} StartEffWithColor(type=1, 0.0s)：type=1 效果未确证，不做视觉");
                    return;
                default:
                    LogFn($"[op12] 未实现 {name} [{Join(args)}]（不阻塞）");
                    return;
            }
        }

        static string ColorHex(Color c) => $"#{((int)(c.r * 255) << 16 | (int)(c.g * 255) << 8 | (int)(c.b * 255)):x6}";
        static string Join(int[] a) => string.Join(",", a);

        // Runner/探针用的公开入口
        public Task RunBlindPublic(double ms, bool dirOut, bool vertical, Color color) => RunBlind(ms, dirOut, vertical, color);

        // 百叶窗/梳状擦除：10 条色带逐条翻转；每条带的翻转时刻是 step*i（真值 DrawByEffType）
        async Task RunBlind(double ms, bool dirOut, bool vertical, Color color)
        {
            BlindLayer layer = null;
            if (!dirOut)
            {
                for (int i = blindLayers.Count - 1; i >= 0; i--)
                {
                    var l = blindLayers[i];
                    if (l.root == null) { blindLayers.RemoveAt(i); continue; }
                    if (l.vertical == vertical) { layer = l; break; }
                }
            }
            if (layer == null)
            {
                layer = new BlindLayer { vertical = vertical };
                var go = new GameObject(vertical ? "BlindV" : "BlindH", typeof(RectTransform));
                go.layer = CgStage.LayerUi;
                go.transform.SetParent(stage.UiRoot, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                for (int i = 0; i < BlindCount; i++)
                {
                    var b = new GameObject("bar" + i, typeof(RectTransform));
                    b.layer = CgStage.LayerUi;
                    b.transform.SetParent(rt, false);
                    var brt = (RectTransform)b.transform;
                    if (vertical)
                    {
                        // Comb：纵向条，横排（flexDirection row）
                        brt.anchorMin = new Vector2(i / (float)BlindCount, 0);
                        brt.anchorMax = new Vector2((i + 1) / (float)BlindCount, 1);
                        brt.pivot = new Vector2(0, 0.5f);
                    }
                    else
                    {
                        // Venetian：横向条，纵排，从上往下翻
                        brt.anchorMin = new Vector2(0, 1 - (i + 1) / (float)BlindCount);
                        brt.anchorMax = new Vector2(1, 1 - i / (float)BlindCount);
                        brt.pivot = new Vector2(0.5f, 1);
                    }
                    brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;
                    var img = b.AddComponent<Image>();
                    img.raycastTarget = false;
                    img.color = color;
                    brt.localScale = new Vector3(vertical ? 0 : 1, vertical ? 1 : 0, 1);
                    layer.bars.Add(img);
                }
                layer.root = rt;
                blindLayers.Add(layer);
            }
            layer.dirOut = dirOut;
            layer.t0 = Now;
            double step = Math.Max(8, ms / (BlindCount + 1));
            layer.step = step;
            for (int i = 0; i < layer.bars.Count; i++)
            {
                layer.scaleFrom[i] = dirOut ? 0 : 1;
                layer.scaleTarget[i] = dirOut ? 1 : 0;
                layer.barStart[i] = step * i;
                var s = layer.bars[i].rectTransform.localScale;
                if (layer.vertical) s.x = layer.scaleFrom[i]; else s.y = layer.scaleFrom[i];
                layer.bars[i].rectTransform.localScale = s;
            }
            await Sleep(step * (BlindCount + 1));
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

        // Tick：色带缩放 + fade/flash 的 alpha 补间 + 弹幕推进
        public void Tick(double now, float dt)
        {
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
                    if (l.vertical) s.x = v; else s.y = v;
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
                if (p.x < -(stage.ViewW + b.width)) { UnityEngine.Object.DestroyImmediate(b.rt.gameObject); bullets.RemoveAt(i); }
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
                float v = last.vertical ? b.rectTransform.localScale.x : b.rectTransform.localScale.y;
                if (v <= 0.9f) { covered = false; break; }
            }
            return (alive.Count, last.bars.Count, last.vertical, covered);
        }

        public void ResetOverlays()
        {
            if (fadeImage != null) { var c = fadeImage.color; c.a = 0; fadeImage.color = c; }
            if (flashImage != null) { var c = flashImage.color; c.a = 0; flashImage.color = c; }
            uiTweens.Clear();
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
            float ta = ((c >> 24) & 0xff) / 255f;
            float tr = (c >> 16) & 0xff, tg = (c >> 8) & 0xff, tb = c & 0xff;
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
            return waitMs;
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

        public void AddBullet(int[] args, string text, CgData data)
        {
            if (args.Length < 6) { LogFn($"[bullet] argc={args.Length} < 6，游戏里不执行"); return; }
            if (args.Length >= 7 && args[6] >= 1) bulletDelay = 0;   // 真值：先清零累积延迟
            // 顺序很重要：真值先把 args[5]*0.001 累加进 mBulletScreenDelaySec，再取用当 delay
            bulletDelay += Math.Max(0, args[5]) / 1000.0;
            double delayMs = bulletDelay * 1000;
            var color = FromBgrHex(args.Length > 4 ? args[4] : 0xffffff);
            if (string.IsNullOrEmpty(text)) { LogFn($"[bullet] 缺文本 {args[0]}"); return; }
            _ = SpawnBulletLater(delayMs, text, color);   // 原始 setTimeout 语义：不受快进压缩
            LogFn($"[bullet] {args[0]} \"{Trunc(text, 16)}\" delay={delayMs}ms {ColorHex(color)}");
        }

        async Task SpawnBulletLater(double delayMs, string text, Color color)
        {
            if (delayMs > 0) await SleepRawMs(delayMs);
            var go = new GameObject("bullet", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(stage.UiRoot, false);
            var rt = (RectTransform)go.transform;
            var txt = go.AddComponent<Text>();
            txt.font = uiFont;
            txt.fontSize = 22;
            txt.fontStyle = FontStyle.Bold;
            txt.color = color;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;
            txt.text = text;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = Color.black;
            outline.effectDistance = new Vector2(2, -2);
            Canvas.ForceUpdateCanvases();
            float w = rt.rect.width;
            float top = 8 + UnityEngine.Random.Range(0f, 62f);
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 0.5f);
            rt.anchoredPosition = new Vector2(stage.ViewW, -top);
            bullets.Add(new Bullet { rt = rt, width = w, speed = (stage.ViewW + w) / 7f, bornT = Now });
            // web: translateX 0 → -(100vw + 100%)，7s 线性
        }

        public void ClearBullets()
        {
            bulletDelay = 0;
            foreach (var b in bullets)
                if (b.rt != null) UnityEngine.Object.DestroyImmediate(b.rt.gameObject);   // 同上：无头泵帧不会落盘延迟销毁
            bullets.Clear();
        }

        static string Trunc(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));
    }
}
