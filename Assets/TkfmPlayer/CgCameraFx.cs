// 相机 rig + 补间 + 运动视差(mode5) + 震动(op12 4/5/6/9)。
//
// 与 web 播放器的差异（有意为之）：
//   web 在 pixi 2D 里模拟透视（halfH=tan(fov/2)*dist、ySign=-1、世界层 2D 变换）；
//   Unity 直接用真相机：CgCamera 透视 + localPosition=(x,y,-100) + eulerZ=rot + fieldOfView，
//   transCG（WorldRoot）只吃 push z —— 这正是 il2cpp 反汇编里 DoCgSetPos/Scale/Rotate 的落点，
//   不再需要 pageUnit 换算（prefab 已把 skeleton scale × node scale 烤进世界单位）。
//   y 不取反（Unity 与游戏同为 y-up）；旋转符号与游戏一致：camera euler z = +rot。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgCameraFx
    {
        // ---- 依赖（Stage 注入）
        public Camera cam;               // CgCamera（透视）
        public Transform camT => cam.transform;
        public Transform worldRoot;      // transCG：push z 的落点
        public Func<Bounds?> boundsProvider;   // contain 取景用（页面 setup pose 的世界 AABB）
        public float viewAspect = 720f / 1600f;
        public Action<float, float> screenShake;   // op12 17/18 的画面位移（px，UiCamera 平移）

        // ---- 常量（web CAM）
        public const int DivXY = 100, DivZ = 100, ZOffset = 100;
        public const float FovDefault = 60f, FovMin = 1f, FovMax = 179f;

        // ---- 状态
        /* 真值初始机位 = UI_Avg 序列化 CgCamera (0,0,-100) fov60（uis_cameras.json 实测）。
         * st 只存 push（相机 z 恒 -ZOffset=-100），fov 必须初始 60 —— contain 删除后
         * !active 分支也走公式，fov=0 会 tan(0)=0 → dist 除零 NaN。 */
        public Vec st = Vec.Of(fov: FovDefault);   // x,y（世界单位，/100）、z（push，/100）、rot（度，/100）、fov（度）
        public bool active;              // false = contain 取景（还没收到带 z 的镜头指令）
        public bool enabled = true;      // 镜头开关（调试）
        public bool cgCutOn;             // op70 状态（日志用）
        /* transCG 的 x/y（docs §4.3，D3）：ShowCGPic 的 in-dict 分支把 transCG.localPosition
         * 写成 (0, praAy[2]/100, praAy[3]/100)——x 恒 0、y 与相机 y 同值（净 y 平移 = 0）。
         * DoCgSetScale（op21/26）写 (0,0,z) 会把它清零；新装载的 transCG 从 (0,0,0) 起。 */
        public float cgOffX, cgOffY;
        public void SetCgOff(float x, float y) { cgOffX = x; cgOffY = y; }

        // 四条独立补间（对应 UI_Avg 的 mCgTweenPos/Scale/Rotate/FOV，各 Kill 各的）
        public CgTween twPan, twPush, twRot, twFov;
        Vec twPanTo, twPushTo, twRotTo, twFovTo;
        public bool AnyTween => twPan != null || twPush != null || twRot != null || twFov != null;
        public void KillTweens() { twPan = twPush = twRot = twFov = null; }

        /* 【2026-11-20 负 z 修复】游戏真值：DoCgSetScale @0x216b1cc-0x216b1ec 把
         * scaleVal 原值直接写 transCG.localPosition.z（ldp s1,s2 / ldr s0 → set_localPosition），
         * **没有任何正值钳制**——负 z 是合法指令（推近/放大），全量 39 个剧本 486 条，
         * 香草奈若 savg11241/11242/11243 整段 op26 z=-6600..-8400 即靠它把 CG 推到满屏。
         * 旧实现 Math.Max(1f, z) 把这些负值全钳成 1 → 推近失效 → spine 停在原点附近的
         * 小方块（用户报的"正方形 spine"）。这里改为原值透传；fresh 装载仍由 rawZ
         * 分支显式写 0（CreateSpineCG initPos=(0,0,0)，不受钳）。
         * ApplyTransform 的 dist2=Math.Max(1,pushZ)+ZOffset 只喂 lastFit 诊断/web 对账，
         * 不影响实际渲染（worldRoot 直接用 pushZ），本轮不动以免扰动对账基线。 */
        static float GamePushZ(float z) => z;
        static float ClampFov(float v) => Math.Min(FovMax, Math.Max(FovMin, v));

        // ------------------------------------------------------------ 立即落地

        public void CamSetPan(float x, float y) { st.x = x; st.y = y; twPan = null; active = true; ApplyTransform(); }
        public void CamSetPush(float z) { st.z = GamePushZ(z); twPush = null; active = true; ApplyTransform(); }        public void CamSetRot(float rot) { st.rot = rot; twRot = null; ApplyTransform(); }
        public void CamSetFov(float fov) { st.fov = ClampFov(fov); twFov = null; ApplyTransform(); }

        public void CamApplyNow(float x, float y, float z, float rot, float fov = float.NaN, bool rawZ = false)
        {
            st.x = x; st.y = y;
            /* 【真值 2026-11-20】fresh 装载 transCG.z=0（CreateSpineCG initPos=(0,0,0)，
             * CreateCgItem.asm 0x21705c4 读 UI_Avg statics+0xBC=POS_CG_INIT）。
             * 原 ClampZ(0)=1 造成 1/100 距离偏差（≈1%）；负 z 修复后 GamePushZ 恒等，
             * rawZ 仅为保留装载语义（fresh 直接写 0，in-dict 写 args[5]/100），值不再被钳。 */
            st.z = rawZ ? z : GamePushZ(z);
            st.rot = rot;
            if (!float.IsNaN(fov)) st.fov = ClampFov(fov);
            active = true;
            KillTweens();
            ApplyTransform();
        }

        public void CamReset()
        {
            active = false;
            KillTweens();
            StopAllMotion();
            StopVibrate(null);
            StopCameraShake();
            st.fov = FovDefault;
            cgOffX = cgOffY = 0;
            ApplyTransform();
        }

        // ------------------------------------------------------------ op 落点

        static bool ModeInRange(float mode, int max = 5) => !float.IsNaN(mode) && !float.IsInfinity(mode) && mode >= 0 && mode <= max;
        public const int EffectMode = 5;

        // op26 = CGPosScale：[x, y, z, mode, ease, ms] —— pan(x,y) 与 push(z) 两条独立 tween
        public void OpCamera(int[] a, Action<string> log)
        {
            float rx = Arg(a, 0), ry = Arg(a, 1), rz = Arg(a, 2);
            float x = rx / DivXY, y = ry / DivXY, z = GamePushZ(rz / DivZ);
            int mode = a.Length > 3 ? a[3] : 0;
            int ease = a.Length > 4 ? a[4] : 0;
            int ms = a.Length > 5 ? a[5] : 0;
            if (!ModeInRange(mode, 5))
            {
                /* D15（docs §10.1）：DoCgSetPos/Scale 的 KillCgTweenPos/Scale 都在 `cmp mode,#5`
                 * 之前执行 → 越界 mode 冻结 pan/push 两条通道（停在当前值），不是 no-op。 */
                twPan = null; twPush = null;
                ApplyTransform();
                log?.Invoke($"[cam] op26 mode={mode} 越界 → 冻结 pan/push 补间（游戏 Kill 在 cmp 之前）");
                return;
            }
            if (mode == EffectMode)
            {
                SetMotionPos(x, ms / 1000f, ease);
                SetMotionPush(rz / DivZ, ms / 1000f, ease);   // 不 clamp：全零要原样进去才能判"停"
                return;
            }
            /* D5（docs §10.1）：没有"全零=复位"的特判 —— [0,0,0,…] 与普通 op26 走同一条路：
             * DoCgSetPos(0,0) 写相机 x/y、DoCgSetScale(0) 写 transCG.z，fov/motion/vibrate 一概不动。
             * 旧实现走 CamReset()（退回 contain、fov=60、停运动视差与震动）是三重过度复位。
             * DoCgSetScale 把 transCG.localPosition 写成 (0,0,z) —— cgOff 一并清零。 */
            cgOffX = cgOffY = 0;
            if (!active || mode == 0 || ms <= 0)
            {
                CamSetPan(x, y); CamSetPush(z);
                log($"[cam] op26 立即 ({x:F1},{y:F1},{z:F1})");
                return;
            }
            int loop = CgLoop.OfMode(mode);
            StartTween(ref twPan, ref twPanTo, Vec.Of(x: st.x, y: st.y), Vec.Of(x: x, y: y), ms, ease, loop);
            StartTween(ref twPush, ref twPushTo, Vec.Of(z: st.z), Vec.Of(z: z), ms, ease, loop);
            log($"[cam] op26 补间 ({x:F1},{y:F1},{z:F1}) {ms}ms ease={ease} loop={loop}");
        }

        // 部分字段更新：op20 只 x/y、op21 只 z、op22/28 只 rot、op27 只 fov
        public void CamPatch(float? px, float? py, float? pz, float? prot, float? pfov,
                             int mode, int ease, int ms, string label, int maxMode = 5, string motionKind = null,
                             Action<string> log = null)
        {
            if (!ModeInRange(mode, maxMode))
            {
                /* D15（docs §10.1）：Kill 在 `cmp mode,#MAX` 之前 → 越界 mode 冻结本指令要写的
                 * 通道（停在当前值），不是 no-op。op20 只冻 pan、op21 只冻 push、op22/28 只冻 rot、
                 * op27 只冻 fov、op71（x/y/z 全写）冻 pan+push —— 与各自方法里的 Kill 一一对应。 */
                var killed = new List<string>(4);
                if (px.HasValue || py.HasValue) { twPan = null; killed.Add("pan"); }
                if (pz.HasValue) { twPush = null; killed.Add("push"); }
                if (prot.HasValue) { twRot = null; killed.Add("rot"); }
                if (pfov.HasValue) { twFov = null; killed.Add("fov"); }
                ApplyTransform();
                log?.Invoke($"[cam] {label} mode={mode} 越界 → 冻结 [{string.Join(",", killed)}]（游戏 Kill 在 cmp 之前）");
                return;
            }
            if (mode == EffectMode)
            {
                if (motionKind == "pos") SetMotionPos(px ?? 0, ms / 1000f, ease);
                else if (motionKind == "push") SetMotionPush(pz ?? 0, ms / 1000f, ease);
                else if (motionKind == "ang") SetMotionAng(prot ?? 0, ms / 1000f, ease);
                else log?.Invoke($"[cam] {label} mode=5 但未声明 motion 通道");
                return;
            }
            bool hasZ = pz.HasValue;
            if (hasZ) cgOffX = cgOffY = 0;   // DoCgSetScale 写 transCG=(0,0,z)，cgOff 一并清零
            if (!active && !hasZ)
            {
                if (prot.HasValue) st.rot = prot.Value;
                if (pfov.HasValue) st.fov = ClampFov(pfov.Value);
                log?.Invoke($"[cam] {label} 记录 rot={st.rot:F2} fov={st.fov:F1}（等待 z）");
                return;
            }
            bool instant = !active || mode == 0 || ms <= 0;
            int loop = CgLoop.OfMode(mode);
            if (px.HasValue || py.HasValue)
            {
                float x = px ?? st.x, y = py ?? st.y;
                if (instant) CamSetPan(x, y);
                else { StartTween(ref twPan, ref twPanTo, Vec.Of(x: st.x, y: st.y), Vec.Of(x: x, y: y), ms, ease, loop); }
            }
            if (hasZ)
            {
                float z = GamePushZ(pz.Value);
                if (instant) CamSetPush(z);
                else StartTween(ref twPush, ref twPushTo, Vec.Of(z: st.z), Vec.Of(z: z), ms, ease, loop);
            }
            if (prot.HasValue)
            {
                if (instant) CamSetRot(prot.Value);
                else StartTween(ref twRot, ref twRotTo, Vec.Of(rot: st.rot), Vec.Of(rot: prot.Value), ms, ease, loop);
            }
            if (pfov.HasValue)
            {
                float fov = ClampFov(pfov.Value);
                if (instant) CamSetFov(fov);
                else StartTween(ref twFov, ref twFovTo, Vec.Of(fov: st.fov), Vec.Of(fov: fov), ms, ease, loop);
            }
            active = true;
            ApplyTransform();
        }

        static void StartTween(ref CgTween slot, ref Vec toSlot, Vec from, Vec to, int ms, int ease, int loop)
        {
            slot = new CgTween { t0 = ClockMs, dur = Math.Max(0, ms), ease = ease, loop = loop, from = from, to = to };
            toSlot = to;
        }

        // 全局实时钟（毫秒）——由 Bootstrap.Update / Editor Step 驱动，headless 下可加速
        public static double ClockMs;

        // ------------------------------------------------------------ 每帧推进

        public bool UpdateCamera(double now)
        {
            if (!AnyTween) return false;
            bool dirty = false;
            if (twPan != null)
            {
                var s = twPan.At(now);
                st.x = twPan.from.x + (twPanTo.x - twPan.from.x) * s.k;
                st.y = twPan.from.y + (twPanTo.y - twPan.from.y) * s.k;
                if (s.done) twPan = null;
                dirty = true;
            }
            if (twPush != null)
            {
                var s = twPush.At(now);
                st.z = GamePushZ(twPush.from.z + (twPushTo.z - twPush.from.z) * s.k);
                if (s.done) twPush = null;
                dirty = true;
            }
            if (twRot != null)
            {
                var s = twRot.At(now);
                st.rot = twRot.from.rot + (twRotTo.rot - twRot.from.rot) * s.k;
                if (s.done) twRot = null;
                dirty = true;
            }
            if (twFov != null)
            {
                var s = twFov.At(now);
                st.fov = ClampFov(twFov.from.fov + (twFovTo.fov - twFov.from.fov) * s.k);
                if (s.done) twFov = null;
                dirty = true;
            }
            if (dirty) ApplyTransform();
            return dirty;
        }

        // ------------------------------------------------------------ 落地到 Unity 变换

        public (string mode, float dist, float halfH, float mx, float my, float th, float zoom) lastFit;

        public void ApplyTransform()
        {
            if (cam == null || worldRoot == null) return;
            if (!enabled) return;
            /* 【游戏真值 2026-11-20，Bug3 修复】删除 contain 整页适配分支。
             * disasm 全量核对（ShowCGPic / CreateSpineCG / CreateCgItem / DoCgSetPos /
             * DoCgSetScale / DoCgSetFOV）证明游戏没有任何"按 bounds 拉相机"的逻辑：
             * UI_Avg 的 CgCamera 序列化即 (0,0,-100) fov60，op16 装载瞬间 ApplyCgLoadCamera
             * 直接写 (args[3]/100, args[4]/100, -100)，之后 op20/21/26/27 在此之上补间；
             * 装载瞬间装不下就是装不下（老页靠大 z 推拉取景，savg10091 #47 z=324）。
             * 旧 contain 分支是播放器（与 web）的发明——web 侧有意保留差异（docs 已记）。
             * !active（有页未收到机位）时按 st 初始值落地 = 真值装载前状态 (0,0,fov60)；
             * 无页（对白段/图鉴预览）保持"不动"旧行为（return，相机停在上一次机位）。 */
            if (!active && boundsProvider != null && !boundsProvider().HasValue) return;
            /* R5（2026-12-05）：震动落点分流。真值 DoCameraEff @0x21686CC 的 mode 4/5/6/9 先读
             * mIsCgMode(0xF4)：CG 模式用 mCGCameraViEff(0x3F0) 挂 CG 相机 mCgCameraTrans(0x270)；
             * 非 CG 用 mAvgViEff(0x3E8) 挂角色父节点 mActorParentTrans(0x1C8)。
             * vibrateTarget 非空（= 角色父节点）时位移写父节点，不再加进相机。 */
            float vibX = vibrateTarget == null ? vib.a : 0f;
            float vibY = vibrateTarget == null ? vib.b : 0f;
            float mx = st.x + motionPos.a + vibX;
            float my = st.y + motionPos.b + vibY;               // Unity y-up，与游戏一致，不取反
            float rotDeg = st.rot + motionAng.a;
            float pushZ = st.z + motionPush.a;
            camT.SetPositionAndRotation(
                new Vector3(mx, my, -ZOffset),
                Quaternion.Euler(0, 0, rotDeg));
            worldRoot.localPosition = new Vector3(cgOffX, cgOffY, pushZ);  // transCG（x/y 偏移 + 推拉 z）
            cam.fieldOfView = ClampFov(st.fov);
            screenShake?.Invoke(0, 0);
            float dist2 = Math.Max(1, pushZ) + ZOffset;
            float tanH2 = MathF.Tan(st.fov / 2f * MathF.PI / 180f);
            lastFit = ("camera", dist2, tanH2 * dist2, mx, my, rotDeg, 1f / (2f * tanH2 * dist2));
        }

        // ============================================================ MotionViewEff（mode5）

        public class MotionState
        {
            public bool on, ending;
            public float range, interval, tween;
            public int ease;
            public float a, b, sa, sb, ta, tb;
            public double t0, nextT, e0;
            public float ea, eb;
            public int last = -1;
        }

        public const float MotionDefaultRange = 0.2f;    // range<=0 时的常量（0xbe1a38）
        public const float MotionDefaultInterval = 0.1f;
        public const float MotionEndMs = 100;            // PositionEnd 的 LocalMove(...,0.1f)

        public MotionState motionPos = new MotionState();
        public MotionState motionPush = new MotionState();
        public MotionState motionAng = new MotionState();

        // GetRandomVector3XY 跳转表（轴向 ±2*range、对角 ±range）
        public static readonly (int dx, int dy)[] MotionDirsXY =
        {
            (1,1), (-2,0), (2,0), (1,-1), (0,2), (0,-2), (-1,1), (-1,-1),
        };
        // GetRandomVector3Z 的位移系数
        public static readonly float[] MotionDirsZ = { 1.33f, -2f, 2f, 1f, 1.66f, -1.66f, -1f, -1.33f };

        static int MotionPick(int last)
        {
            int i = UnityEngine.Random.Range(0, 8);
            if (i == last) i = (i + 1) % 8;   // 与上次相同则 +1
            return i;
        }

        void EndMotion(MotionState m)
        {
            if (!m.on && !m.ending) return;
            m.on = false; m.ending = true;
            m.e0 = ClockMs;
            m.ea = m.a; m.eb = m.b;
            m.nextT = 0;
        }

        public void StopAllMotion()
        {
            foreach (var m in new[] { motionPos, motionPush, motionAng })
            {
                m.on = false; m.ending = false;
                m.a = m.b = 0; m.nextT = 0; m.last = -1;
            }
        }

        void SetMotion(MotionState m, float range, float time, int ease, float? tweenOverride)
        {
            if (range <= 0 && time <= 0) { EndMotion(m); return; }
            if (!m.on && !m.ending)
            {
                m.on = true;
                m.a = m.b = m.sa = m.sb = m.ta = m.tb = 0;
                m.last = -1;
                m.nextT = 0;                       // SetPosSwitch 尾部直接 GetNextTargetPos()
            }
            m.ending = false;
            m.on = true;
            m.range = range > 0 ? range : MotionDefaultRange;
            m.interval = time > 0 ? time : MotionDefaultInterval;
            m.tween = tweenOverride.HasValue ? tweenOverride.Value : (time > 0 ? time : 1f);
            m.ease = ease;
        }

        public void SetMotionPos(float range, float time, int ease) => SetMotion(motionPos, range, time, ease, null);
        public void SetMotionPush(float range, float time, int ease) => SetMotion(motionPush, range, time, ease, null);
        public void SetMotionAng(float range, float time, int ease) => SetMotion(motionAng, range, time, ease, 1f); // SetAngSwitch 的 tween 恒 1.0

        public bool UpdateMotion(double now)
        {
            bool dirty = false;
            foreach (var m in new[] { motionPos, motionPush, motionAng })
            {
                if (m.ending)
                {
                    float t = Mathf.Min(1f, (float)((now - m.e0) / MotionEndMs));
                    m.a = m.ea * (1 - t);
                    m.b = m.eb * (1 - t);
                    if (t >= 1) { m.ending = false; m.a = m.b = 0; }
                    dirty = true;
                    continue;
                }
                if (!m.on) continue;
                if (now >= m.nextT)
                {
                    int i = MotionPick(m.last);
                    m.last = i;
                    if (m == motionPos)
                    {
                        var (dx, dy) = MotionDirsXY[i];
                        m.ta = dx * m.range; m.tb = dy * m.range;
                    }
                    else
                    {
                        m.ta = MotionDirsZ[i] * m.range; m.tb = 0;
                    }
                    m.sa = m.a; m.sb = m.b;
                    m.t0 = now;
                    m.nextT = now + Math.Max(16, m.interval * 1000);
                }
                float tt = m.tween > 0 ? Mathf.Min(1f, (float)((now - m.t0) / (m.tween * 1000))) : 1f;
                float e = CgEase.At(m.ease, tt);
                m.a = m.sa + (m.ta - m.sa) * e;
                m.b = m.sb + (m.tb - m.sb) * e;
                dirty = true;
            }
            if (dirty) ApplyTransform();
            return dirty;
        }

        // ============================================================ VibrateEff（op12 4/5/6/9）

        public class VibrateState
        {
            public bool on; public int kind;
            public float range, speed = 5, interval = 0.2f;
            public double until, nextT; public int last = -1;
            public float a, b, tx, ty;
        }

        public VibrateState vib = new VibrateState();

        /* R5：震动/画面抖动的落点。
         *   vibrateTarget = mActorParentTrans（非 CG 的 mAvgViEff）；null = 抖 CG 相机（mCGCameraViEff）。
         *   shakeTarget = mActorParentTrans（PlayCameraShake @0x216E9D8 恒挂 0x1C8）；null = 旧 UI 相机位移。
         * 目标位姿在起震时记下基线，停止时复位（VibrateEff 也是写 localPosition 偏移）。 */
        public Transform vibrateTarget, shakeTarget;
        Vector3 vibTargetBase, shakeTargetBase;
        bool vibTargetBaseSet, shakeTargetBaseSet;

        void ApplyVibrateOffset()
        {
            if (vibrateTarget == null) return;
            if (!vibTargetBaseSet) { vibTargetBase = vibrateTarget.localPosition; vibTargetBaseSet = true; }
            vibrateTarget.localPosition = vibTargetBase + new Vector3(vib.a, vib.b, 0f);
        }

        void RestoreVibrateOffset()
        {
            if (vibrateTarget != null && vibTargetBaseSet) vibrateTarget.localPosition = vibTargetBase;
            vibTargetBaseSet = false;
        }

        /// <summary>切换震动落点：先把旧目标的偏移复位，避免振荡残留（CG ↔ 非 CG 切换）。</summary>
        public void SetVibrateTarget(Transform t)
        {
            if (vibrateTarget == t) return;
            RestoreVibrateOffset();
            vibrateTarget = t;
        }

        public void StartVibrate(int kind, float range, double ms, float speed = 0, float interval = 0)
        {
            vib.kind = kind;
            vib.range = range > 0 ? range : (kind == 0 ? 0.5f : 0.2f);
            vib.speed = speed > 0 ? speed : 5;
            vib.interval = interval > 0 ? interval : 0.2f;
            vib.until = ClockMs + Math.Max(16, ms);
            vib.on = true;
            vib.last = -1;
            vib.nextT = 0;
            vib.a = vib.b = vib.tx = vib.ty = 0;
            RestoreVibrateOffset();             // 旧偏移复位后重新采基线（重触发不叠加）
        }

        public bool StopVibrate(string reason)
        {
            if (!vib.on && vib.a == 0 && vib.b == 0) return false;
            vib.on = false;
            vib.a = vib.b = 0;
            vib.tx = vib.ty = 0;
            RestoreVibrateOffset();
            return true;
        }

        public bool UpdateVibrate(double now, float dt)
        {
            if (!vib.on) return false;
            if (now >= vib.until) { StopVibrate("时长到"); return true; }
            if (vib.kind == 0)
            {
                int i = MotionPick(vib.last);
                vib.last = i;
                var (dx, dy) = MotionDirsXY[i];
                vib.a = dx * vib.range;
                vib.b = dy * vib.range;
            }
            else
            {
                if (now >= vib.nextT)
                {
                    int i = MotionPick(vib.last);
                    vib.last = i;
                    var (dx, dy) = MotionDirsXY[i];
                    vib.tx = dx * vib.range;
                    vib.ty = dy * vib.range;
                    vib.nextT = now + Math.Max(16, vib.interval * 1000);
                }
                float k = Mathf.Min(1f, MathF.Max(0f, dt) * vib.speed);
                vib.a += (vib.tx - vib.a) * k;
                vib.b += (vib.ty - vib.b) * k;
            }
            ApplyVibrateOffset();      // 非 CG 的 mAvgViEff：位移写角色父节点，不写相机
            return true;
        }

        // ============================================================ op12 17/18 PlayCameraShake

        int shakeGen;
        public bool shakeActive;
        public float shakePeak;
        double shakeT0; double shakeMs; float shakePx; bool shakeH;

        public void StartCameraShake(bool horizontal, float amount, double ms)
        {
            if (ms <= 0) return;
            int gen = ++shakeGen;
            shakeActive = true;
            shakePeak = 0;
            shakeH = horizontal; shakeMs = ms; shakeT0 = ClockMs;
            // web: px = max(0, amount/1000) * 720（逻辑宽）
            shakePx = MathF.Max(0, amount / 1000f) * 720f;
            shakeTargetBaseSet = false;
        }

        public bool UpdateScreenShake(double now)
        {
            if (!shakeActive) return false;
            float t = Mathf.Min(1f, (float)((now - shakeT0) / shakeMs));
            float amp = shakePx * MathF.Sin(t * MathF.PI * 6) * (1 - t);
            if (MathF.Abs(amp) > MathF.Abs(shakePeak)) shakePeak = amp;
            float dx = shakeH ? amp : 0, dy = shakeH ? 0 : amp;
            /* R5：PlayCameraShake @0x216E9D8 的落点恒为 mActorParentTrans(0x1C8)（0x216EA9C/
             * 0x216EAE4/0x216EB08 都读 0x1C8，无 mIsCgMode 分支）→ CG 模式下角色根被
             * SetGobjActive(false)，抖动自然不可见。旧实现平移 UiCamera（连对白框一起抖）是错的。 */
            if (shakeTarget != null)
            {
                if (!shakeTargetBaseSet) { shakeTargetBase = shakeTarget.localPosition; shakeTargetBaseSet = true; }
                shakeTarget.localPosition = shakeTargetBase + new Vector3(dx, dy, 0f);
            }
            else screenShake?.Invoke(dx, dy);
            if (t >= 1)
            {
                shakeActive = false;
                if (shakeTarget != null)
                {
                    if (shakeTargetBaseSet) shakeTarget.localPosition = shakeTargetBase;
                    shakeTargetBaseSet = false;
                }
                else screenShake?.Invoke(0, 0);
            }
            return true;
        }

        public void StopCameraShake()
        {
            shakeGen++;
            shakeActive = false;
            shakePeak = 0;
            if (shakeTarget != null)
            {
                if (shakeTargetBaseSet) shakeTarget.localPosition = shakeTargetBase;
                shakeTargetBaseSet = false;
            }
            else screenShake?.Invoke(0, 0);
        }

        static float Arg(int[] a, int i) => a.Length > i ? a[i] : 0;
    }
}
