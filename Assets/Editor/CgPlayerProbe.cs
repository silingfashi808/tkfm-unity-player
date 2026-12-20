// per-op 等价性单测：把 web 播放器 tools/probe_cg_ops.py 的 53 项断言移植到 Unity 侧。
// 末尾另有 9 项「画幅自适应」用例（2026-11-09：等比 contain + 居中补边，验证三相机 rect/aspect 与抓帧还原）。
// 用法：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod CgPlayerProbe.Run \
//     -logFile out/probe.log -- --dump D:/Unity/exp/out/probe/probe.json
// 退出码 0 = 全部 PASS。
// 判据与 web 版一一对应（镜头三分量/部分更新/FOV 轴/排队待机/op25 硬关软开/循环补间/
// BGM 记账/百叶窗/阻塞不对称/17-18 位移震动/4-5-6-9 VibrateEff/op33 遮罩/mode5 运动视差）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using TkfmPlayer;

public static class CgPlayerProbe
{
    static readonly List<string> Pass = new List<string>();
    static readonly List<string> Fail = new List<string>();
    static CgHeadlessSession s;

    static void Check(string name, bool cond, string detail = "")
    {
        (cond ? Pass : Fail).Add(name);
        Debug.Log($"[{(cond ? "PASS" : "FAIL")}] {name}  {detail}");
    }

    public static void Run()
    {
        s = new CgHeadlessSession
        {
            ScriptId = "10111",
            Lang = "sc",
            Speed = 1f,          // 探针按模拟时间采样，1:1
            PausedStart = true,  // 剧本停在第一条指令前，由探针逐条驱动
        };
        try
        {
            s.Run();             // 会因 Paused 而停在第一条指令前
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
            return;
        }
        if (s.Runner == null) { Debug.Log("[FAIL] runner 未创建"); EditorApplication.Exit(1); return; }

        var runner = s.Runner;
        var camFx = s.CamFx;
        var fx = s.Fx;

        var openTask = runner.ProbeOpen("10111", "cg10111");
        Spin(openTask);
        for (int k = 0; k < 4; k++)
        {
            s.Pump(k == 0 ? 200 : 800);
            s.Stage.DiagPerCamera = true;
            var dbg0 = s.Stage.Capture(withPng: k == 3);
            s.Stage.DiagPerCamera = false;
            if (k == 3)
            {
                Directory.CreateDirectory(@"D:/Unity/exp/out/probe");
                File.WriteAllBytes(@"D:/Unity/exp/out/probe/probe_open.png", dbg0.png);
            }
            Debug.Log($"[PROBE-DBG] open+{(k * 0.8 + 0.2):F1}s painted={dbg0.paintedPct:F1}% magenta={dbg0.magenta}");
        }
        File.WriteAllLines(@"D:/Unity/exp/out/probe/diag.txt", s.Stage.LastDiag);

        var ex = new Func<int, int[], object>((op, a) => runner.Exec(op, a));
        Func<(float x, float y, float z, float rot, float fov, float zoom, bool tween)> cam = () =>
            (camFx.st.x, camFx.st.y, camFx.st.z, camFx.st.rot, camFx.st.fov, camFx.lastFit.zoom, camFx.AnyTween);

        // ---------------- op26 基准（三分量）
        ex(26, new[] { 6000, -4000, 12000, 0, 0, 0 });
        var c0 = cam();
        Check("op26 三分量", MathF.Abs(c0.x - 60) < 0.01f && MathF.Abs(c0.y + 40) < 0.01f && MathF.Abs(c0.z - 120) < 0.01f,
            $"x={c0.x:F1} y={c0.y:F1} z={c0.z:F1} zoom={c0.zoom:F4}");

        // ---------------- op20 只动 x/y
        ex(20, new[] { 3000, 2000, 0, 0, 0 });
        var c1 = cam();
        Check("op20 只改 x/y（z 保持）",
            MathF.Abs(c1.x - 30) < 0.01f && MathF.Abs(c1.y - 20) < 0.01f && MathF.Abs(c1.z - 120) < 0.01f,
            $"x={c1.x:F1} y={c1.y:F1} z={c1.z:F1}");

        // ---------------- op21 只动 z
        ex(21, new[] { 6000, 0, 0, 0 });
        var c2 = cam();
        Check("op21 只改 z（x/y 保持）",
            MathF.Abs(c2.x - 30) < 0.01f && MathF.Abs(c2.y - 20) < 0.01f && MathF.Abs(c2.z - 60) < 0.01f,
            $"x={c2.x:F1} y={c2.y:F1} z={c2.z:F1} zoom={c2.zoom:F4}");
        Check("op21 z 变小 → 放大（zoom 变大）", c2.zoom > c0.zoom, $"zoom {c0.zoom:F4} -> {c2.zoom:F4}");

        // ---------------- 负 z 推近（2026-11-20 香草奈若方形 spine 回归）
        // 真值 DoCgSetScale @0x216b1cc 把 scaleVal 原值写 transCG.z，无正值钳制；
        // savg11241/11242/11243 整段 op26 z=-6600..-8400 靠负 z 把 CG 推满屏。
        // 旧 ClampZ=Math.Max(1,z) 把负 z 全钳成 1 → 推近失效、spine 缩成方块。
        ex(26, new[] { -169, -227, -8100, 0, 0, 0 });      // savg11241 #113 原值，立即落地
        var cn = cam();
        Check("负 z op26 不再被钳成 1（st.z=-81）", MathF.Abs(cn.z + 81f) < 0.01f,
            $"z={cn.z:F2}（旧实现会是 1）");
        Check("负 z 推近 → zoom 大于正 z 基准", cn.zoom > c0.zoom,
            $"zoom {c0.zoom:F4} -> {cn.zoom:F4}");
        ex(21, new[] { -7200, 0, 0, 0 });                   // op21 负 z 同路
        Check("负 z op21 不被钳（st.z=-72）", MathF.Abs(cam().z + 72f) < 0.01f,
            $"z={cam().z:F2}");
        ex(26, new[] { 3000, 2000, 6000, 0, 0, 0 });        // 还原 op21 之后的 x=30/y=20/z=60，别污染后续断言
        s.Pump(20);

        // ---------------- op27 fov
        ex(27, new[] { 90, 0, 0, 0 });
        var c3 = cam();
        Check("op27 fov 直设", MathF.Abs(c3.fov - 90) < 0.01f, $"fov={c3.fov:F1}");
        Check("op27 fov 变大 → 取景更宽（zoom 变小）", c3.zoom < c2.zoom, $"zoom {c2.zoom:F4} -> {c3.zoom:F4}");

        // ---------------- op22 只动 rot
        ex(22, new[] { -4000, 0, 0, 0 });
        var c4 = cam();
        Check("op22 rot=-40 且位置不动", MathF.Abs(c4.rot + 40) < 0.01f && MathF.Abs(c4.z - 60) < 0.01f,
            $"rot={c4.rot:F1} z={c4.z:F1}");

        // ---------------- op28 三轴 → 只吃 Z
        ex(28, new[] { 1000, 2000, 3000, 0, 0, 0 });
        var c5 = cam();
        Check("op28 只取 Z 轴", MathF.Abs(c5.rot - 30) < 0.01f, $"rot={c5.rot:F1}");

        // ---------------- op23：播一次 → 排队待机
        ex(23, new[] { 3, 100, 0, 1 });
        string anim = runner.stage.Page?.CurrentAnimation();
        var cur = runner.stage.Page?.State?.GetCurrent(0);
        string next = cur?.Next?.Animation?.Name;
        Check("op23 当前 Act_03 + 排队 Act_01", anim == "Act_03" && next == "Act_01", $"anim={anim} next={next}");

        // ---------------- D12（docs §10.1）：PlayAni 的 timeScale 起点沿用上一条轨道
        // 1) Act_01 直设 ts=2.0 → 带 spendMs 播 Act_02：补间起点必须是 2.0（旧实现恒从 1.0 起）
        ex(23, new[] { 1, 200, 1, 0 });                    // Act_01 loop，ts=2.0 直设
        s.Pump(50);
        ex(23, new[] { 2, 100, 1, 0, 400, 1 });            // Act_02，ts→1.0，400ms 补间
        var page12 = runner.stage.Page;
        Check("D12 op23 补间起点 = 上一条轨道 ts（2.0）", MathF.Abs(page12.TsTweenFrom - 2f) < 1e-5f,
            $"from={page12.TsTweenFrom:F3}");
        s.Pump(500);
        var cur12 = page12.State.GetCurrent(0);
        Check("D12 op23 补间到位（ts=1.0）", cur12 != null && MathF.Abs(cur12.TimeScale - 1f) < 0.02f,
            $"ts={cur12?.TimeScale:F3} anim={cur12?.Animation?.Name}");
        // 2) 同名循环再发（[0x64]=_loop 命中）→ 不重启动画，同一 TrackEntry 只调速度
        var entryBefore = page12.State.GetCurrent(0);
        ex(23, new[] { 2, 150, 1, 0, 300, 1 });            // 同为 Act_02 loop，ts→1.5
        var entryAfter = page12.State.GetCurrent(0);
        Check("D12 op23 同名循环 → 不重启（同一 TrackEntry）",
            ReferenceEquals(entryBefore, entryAfter) && MathF.Abs(page12.TsTweenFrom - 1f) < 0.05f,
            $"same={ReferenceEquals(entryBefore, entryAfter)} from={page12.TsTweenFrom:F3}");
        s.Pump(400);
        Check("D12 op23 同名循环调速到位（ts=1.5）",
            MathF.Abs(page12.State.GetCurrent(0).TimeScale - 1.5f) < 0.02f,
            $"ts={page12.State.GetCurrent(0).TimeScale:F3}");
        ex(23, new[] { 1, 100, 1, 0 });                    // 回 Act_01 ts=1.0，别影响后续
        s.Pump(100);

        // ---------------- op25 硬关/硬开（Slot_nn 编号表）
        var before = runner.VisibleInfo();
        int hiddenAtLoad = before.Count(x => ((Dictionary<string, object>)x)["att"] == null);
        var slotMap = runner.stage.Page.slotIdxList;
        int pick = slotMap.Count >= 2 ? 2 : 1;
        ex(25, new[] { pick, 1, 1 });                    // 硬开
        var onSlot = runner.stage.Page.Skeleton.Slots.Items[slotMap[pick - 1]];
        Check("装载期 Slot_nn 全部硬关", hiddenAtLoad >= 5, $"att=null 的槽位 {hiddenAtLoad} 个");
        Check("op25 编号 -> Slot_nn（硬开有名有附件）",
            onSlot.Data.Name.StartsWith("Slot_") && onSlot.Attachment != null && MathF.Abs(onSlot.A - 1) < 1e-6,
            $"{onSlot.Data.Name} att={onSlot.Attachment?.Name} a={onSlot.A}");
        ex(25, new[] { pick, 0, 1 });                    // 硬关
        var offSlot = runner.stage.Page.Skeleton.Slots.Items[slotMap[pick - 1]];
        Check("op25 硬关 -> 附件置空 + alpha 0", offSlot.Attachment == null && MathF.Abs(offSlot.A) < 1e-6,
            $"att={offSlot.Attachment?.Name} a={offSlot.A}");

        // ---------------- 软开（close=0）也恢复附件
        int i1 = slotMap[1];
        var slot1 = runner.stage.Page.Skeleton.Slots.Items[i1];
        ex(25, new[] { 2, 0, 1 });                       // 先硬关
        ex(25, new[] { 2, 1, 0 });                       // 再软开
        s.Pump(400);                                     // 【2026-11-20】软切=真值 0.3s FadeAlpha，泵过补间窗再断言
        slot1 = runner.stage.Page.Skeleton.Slots.Items[i1];
        Check("op25 软开(close=0) 也恢复附件",
            slot1.Attachment != null && MathF.Abs(slot1.A - 1) < 1e-6,
            $"att={slot1.Attachment?.Name} a={slot1.A}");

        // ---------------- D8（docs §10.1）：show/close 严格 ==1，不是"非 0 即真"
        // 语料里 135 条第三参不是 0/1（解码错位，如 [2,1,103816]）；旧实现会当成硬关把附件摘掉。
        ex(25, new[] { 3, 1, 1 });                       // 先硬开（保证有附件可摘）
        var d8a = runner.stage.Page.Skeleton.Slots.Items[slotMap[2]];
        ex(25, new[] { 3, 0, 103816 });                  // hide + close≠1 → 只 alpha=0，附件必须留着
        s.Pump(400);                                     // 【2026-11-20】软切 0.3s 补间
        Check("D8 op25 close=103816(≠1) 是软关（附件保留）",
            d8a.Attachment != null && MathF.Abs(d8a.A) < 1e-6,
            $"att={d8a.Attachment?.Name} a={d8a.A}");
        ex(25, new[] { 3, 1, 103816 });                  // show + close≠1 → 软开
        s.Pump(400);                                     // 【2026-11-20】软切 0.3s 补间
        Check("D8 op25 close=103816(≠1) 软开恢复",
            d8a.Attachment != null && MathF.Abs(d8a.A - 1) < 1e-6,
            $"att={d8a.Attachment?.Name} a={d8a.A}");
        ex(25, new[] { 3, 0, 1 });                       // 恢复装载期状态（硬关）

        // ---------------- D13（docs §10.1）：op24 不写 slotStateAy —— 换表情后 op65 仍复位硬关
        int d13HardBefore = runner.stage.Page.hardHidden.Count;
        ex(25, new[] { 1, 1, 1 });                       // 硬开 Slot_01
        ex(25, new[] { 1, 0, 1 });                       // 硬关（进 slotStateAy）
        ex(24, new[] { 1 });                             // op24 换 Face_01（旧实现在这里清硬关记录）
        ex(65, new int[0]);                              // op65：按 slotStateAy 复位硬关
        var d13s = runner.stage.Page.Skeleton.Slots.Items[slotMap[0]];
        Check("D13 op24 之后 op65 仍复位硬关槽位（附件重新置空）",
            d13s.Attachment == null && runner.stage.Page.hardHidden.Count == d13HardBefore,
            $"att={d13s.Attachment?.Name} hardHidden={runner.stage.Page.hardHidden.Count}（before={d13HardBefore}）");

        // ---------------- D17（docs §10.1）：op24 换肤装回全部 setup 附件后，游戏（SetSkin
        // 0x028648f8-0x02864990）按 slotStateAy 补刀把硬关槽位的附件重新摘掉。
        // cg10111 的 Slot_11 setup 附件是 'Air'（呼气热气；动画只带 alpha 时间轴）——
        // 旧实现没有补刀，Air 被每次换肤"复活"，cg10111（savg10111）全程不该有的热气一直显示。
        {
            var air = runner.stage.Page.Skeleton.Slots.Items[slotMap[10]];   // Slot_11 → 'Air'
            string setupName = air.Data.AttachmentName;
            ex(25, new[] { 1, 1, 1 });                   // 硬开 Slot_01（对照组）
            ex(25, new[] { 11, 0, 1 });                  // 硬关 Slot_11（Air 摘除，进硬关表）
            string afterHide = air.Attachment?.Name;
            ex(24, new[] { 1 });                         // op24 换 Face_01（补刀应把 Air 摘回去）
            string afterSkin = air.Attachment?.Name;
            var ctlSlot = runner.stage.Page.Skeleton.Slots.Items[slotMap[0]];
            string ctl = ctlSlot.Attachment?.Name;       // 对照组：非硬关槽位被装回 setup 附件
            ex(25, new[] { 11, 1, 1 });                  // op25 show：Air 唯一的装回路
            float showA = air.A;
            string showAtt = air.Attachment?.Name;
            ex(25, new[] { 1, 0, 1 });                   // 恢复装载期状态
            ex(25, new[] { 11, 0, 1 });
            Check("D17 op24 换肤不复活硬关槽位（Air 保持摘除）",
                setupName == "Air" && afterHide == null && afterSkin == null,
                $"setup={setupName} afterHide={afterHide} afterSkin={afterSkin}");
            Check("D17 op24 装回非硬关槽位的 setup 附件", ctl != null, $"Slot_01 att={ctl}");
            Check("D17 op25 show 是 Air 唯一装回路（setup 附件 + alpha 1）",
                showAtt == "Air" && MathF.Abs(showA - 1) < 1e-6, $"att={showAtt} a={showA}");
        }

        // ---------------- D9（docs §10.1）：op33 setMode 2=Restart、3=Yoyo，都是无限循环
        ex(33, new[] { 16777215, 0, 1, 0, 0 });          // 清成 a=0
        ex(33, new[] { -16777216, 2, 7, 120, 0 });       // 黑色 a=1，120ms 补间（Restart）
        s.Pump(500);                                     // 足够跑完 4+ 轮
        bool d9r = fx.MaskState().tween;
        ex(33, new[] { 16777215, 0, 1, 0, 0 });
        ex(33, new[] { -16777216, 3, 7, 120, 0 });       // Yoyo
        s.Pump(500);
        bool d9y = fx.MaskState().tween;
        ex(33, new[] { 16777215, 0, 1, 0, 0 });          // 清掉
        Check("D9 op33 setMode=2/3 补间不结束（无限循环）", d9r && d9y, $"restart={d9r} yoyo={d9y}");

        // ---------------- mode 越界 = 游戏 no-op
        ex(22, new[] { 4000, 0, 0, 0 });
        float rotBefore = cam().rot;
        ex(22, new[] { 1088, -792, 0, 0 });              // savg10093 cmd64 的原样记录
        float rotAfter = cam().rot;
        Check("op22 mode 越界 → 角度不变", MathF.Abs(rotAfter - rotBefore) < 0.01f, $"rot {rotBefore:F2} -> {rotAfter:F2}");
        float fovBefore = cam().fov;
        ex(27, new[] { 75, 9, 0, 0 });
        Check("op27 mode 越界 → fov 不变", MathF.Abs(cam().fov - fovBefore) < 0.01f, $"fov {fovBefore:F1} -> {cam().fov:F1}");

        // ---------------- D15（docs §10.1）：越界 mode 是"冻结"不是 no-op —— Kill 在 cmp 之前
        ex(26, new[] { 6000, -4000, 12000, 3, 0, 300 });   // 起一条 pan+push 的 yoyo 循环
        s.Pump(150);
        ex(22, new[] { 1088, -792, 0, 0 });                // 越界 op22（savg10093 cmd64 原样）→ 只冻结 rot
        Check("D15 op22 越界只冻结 rot（pan/push 补间还在跑）", camFx.AnyTween, $"tween={camFx.AnyTween}");
        ex(26, new[] { 5, 3, 2, 99, 0, 0 });               // 越界 op26 → pan/push 都冻结
        Check("D15 op26 越界冻结 pan/push（补间全停）", !camFx.AnyTween, $"tween={camFx.AnyTween}");
        var frozen = (x: camFx.st.x, z: camFx.st.z);
        s.Pump(250);
        Check("D15 冻结后镜头停在当前值（x/z 不再变化）",
            MathF.Abs(camFx.st.x - frozen.x) < 1e-9f && MathF.Abs(camFx.st.z - frozen.z) < 1e-9f,
            $"x {frozen.x:F3}->{camFx.st.x:F3} z {frozen.z:F3}->{camFx.st.z:F3}");

        // ---------------- D5（docs §10.1）：op26 全零 = DoCgSetPos(0,0)+DoCgSetScale(0)
        // 相机回 (0,0)、推拉归 0；**fov 不动、motion/vibrate 不停、不退回 contain**。
        ex(27, new[] { 75, 0, 0, 0 });                     // 先设一个非默认 fov
        ex(26, new[] { 20, 0, 300, 5, 4, 300 });           // 开 mode5 运动视差（pos+push 两通道）
        ex(26, new[] { 0, 0, 0, 0, 0, 0 });                // 全零 op26
        Check("D5 op26 全零 → 相机回 (0,0)、推拉归 0",
            MathF.Abs(camFx.st.x) < 1e-9f && MathF.Abs(camFx.st.y) < 1e-9f && camFx.st.z <= 1.01f,
            $"x={camFx.st.x:F2} y={camFx.st.y:F2} z={camFx.st.z:F2}");
        Check("D5 op26 全零 → fov 保持 75（不回 60）", MathF.Abs(camFx.st.fov - 75) < 1e-6f, $"fov={camFx.st.fov:F1}");
        Check("D5 op26 全零 → 仍是相机模型（不退回 contain）", camFx.active && camFx.lastFit.mode == "camera",
            $"active={camFx.active} mode={camFx.lastFit.mode}");
        Check("D5 op26 全零 → 运动视差不停", camFx.motionPos.on && camFx.motionPush.on,
            $"pos={camFx.motionPos.on} push={camFx.motionPush.on}");
        ex(26, new[] { 0, 0, 0, 5, 0, 0 });                // 收掉运动视差
        ex(27, new[] { 90, 0, 0, 0 });                     // 恢复后续用到的取景状态
        ex(26, new[] { 0, 0, 20000, 0, 0, 0 });

        // ---------------- op16 装载（D2/D3/D4，docs §4）
        // praAy = {args[0], args[3], args[4], args[5], args[6], args[7]}：
        //   相机 x/y = args[3]/args[4]（/100）、push = args[5]/100（仅 id 已装载时写）、
        //   roll = args[6]（原值，度）；args[1]/args[2] 是过场特效/颜色，不再当机位用。
        // 新装载（fresh）：push 不写 → transCG 从 (0,0,0) 起（st.z 只被 clamp 到 1）。
        ex(16, new[] { 10112, 0, 0, 200, -50, 300, 30, 1 });   // eff=0 即时
        s.Pump(400);
        var c6 = cam();
        Check("D3/D4 op16 装载机位（x/y=args[3,4]/100、roll=args[6] 原值、fresh push 不写）",
            MathF.Abs(c6.x - 2.0f) < 0.02f && MathF.Abs(c6.y + 0.5f) < 0.02f
            && c6.z <= 1.01f && MathF.Abs(c6.rot - 30) < 0.01f,
            $"x={c6.x:F2} y={c6.y:F2} z={c6.z:F2} rot={c6.rot:F1} page={runner.stage.Page?.Meta.key}");
        Check("D2 op16 装载后页面是 cg10112", runner.stage.Page?.Meta.key == "cg10112",
            $"page={runner.stage.Page?.Meta.key}");
        Check("D2 op16 装载后 cgModeOpen=true（OpenCGMode(true)）", runner.cgModeOpen, $"open={runner.cgModeOpen}");

        // 同 id 再来一次 = 切换：正在显示 → Hide + OpenCGMode(false)，机位块跳过
        ex(16, new[] { 10112, 0, 0, 500, 100, 250, -20, 1 });
        s.Pump(200);
        Check("op16 同 id 切换 → 隐藏且不写机位",
            !runner.cgVisible && !runner.cgModeOpen
            && MathF.Abs(camFx.st.x - 2.0f) < 1e-4f && MathF.Abs(camFx.st.rot - 30) < 1e-4f,
            $"visible={runner.cgVisible} open={runner.cgModeOpen} x={camFx.st.x:F2} rot={camFx.st.rot:F1}");
        // 再来一次 = 已隐藏 → Show + OpenCGMode(true) + 机位照跑（in-dict：push/roll 都写）
        ex(16, new[] { 10112, 0, 0, 500, 100, 250, -20, 1 });
        s.Pump(200);
        Check("op16 同 id 再切 → 显示 + 机位照跑（push=args[5]/100、roll=args[6]）",
            runner.cgVisible && runner.cgModeOpen
            && MathF.Abs(camFx.st.x - 5.0f) < 0.02f && MathF.Abs(camFx.st.y - 1.0f) < 0.02f
            && MathF.Abs(camFx.st.z - 2.5f) < 0.02f && MathF.Abs(camFx.st.rot + 20) < 0.01f,
            $"visible={runner.cgVisible} x={camFx.st.x:F2} y={camFx.st.y:F2} z={camFx.st.z:F2} rot={camFx.st.rot:F1}");

        // D2：eff=2 先播 1.5s 百叶窗，盖下才执行切换（真值 DoSceneChange 的回调时序）
        ex(16, new[] { 10112, 2, 0, 0, 0, 0, 0, 1 });
        s.Pump(120);
        Check("D2 op16 eff=2 百叶窗期间未执行切换（显隐未翻转）",
            fx.BlindState().layers >= 1 && runner.cgVisible,
            $"layers={fx.BlindState().layers} visible={runner.cgVisible}");
        s.Pump(1800);
        Check("D2 op16 eff=2 过场结束后才执行切换（同 id → 翻转为隐藏）",
            !runner.cgVisible && runner.stage.Page?.Meta.key == "cg10112",
            $"visible={runner.cgVisible} page={runner.stage.Page?.Meta.key}");
        fx.ResetOverlays();                              // D2 留下的 Out 色带层是给 In 复用的，这里清场

        // ---------------- 循环补间
        ex(26, new[] { 6000, -4000, 12000, 3, 0, 200 });   // yoyo
        s.Pump(700);
        Check("op26 mode3（Yoyo）循环补间不结束", cam().tween, $"tween={cam().tween}");
        ex(26, new[] { 6000, -4000, 12000, 1, 0, 200 });   // 单次
        s.Pump(700);
        Check("op26 mode1 单次补间已结束", !cam().tween, $"tween={cam().tween}");

        ex(21, new[] { 8000, 3, 0, 200 });                 // push 走 yoyo
        s.Pump(300);
        ex(20, new[] { 1000, 1000, 0, 0, 0 });             // 平移立即落地
        s.Pump(400);
        Check("op20 不打断 op21 的推拉循环", cam().tween, $"tween={cam().tween}");

        // mode2（Restart）回到起点重播：扫区间取最低点
        ex(26, new[] { 0, 0, 10000, 1, 0, 0 });
        s.Pump(100);
        float z0 = cam().z;
        ex(26, new[] { 10000, -8000, 30000, 2, 0, 800 });  // restart，目标 z=300
        var zs = new List<float>();
        for (int k = 0; k < 24; k++) { zs.Add(cam().z); s.Pump(60); }
        Check("op26 mode2（Restart）回到起点重播", zs.Min() < z0 + 40,
            $"起点 {z0:F0}，区间内最低 {zs.Min():F0}、最高 {zs.Max():F0}");

        // ---------------- op10 BGM（headless 记账：id 与文件名规则）
        ex(10, new[] { 9 });
        Check("op10 bgm009 名称与记账", s.Audio.BgmFileName(9) == "bgm009" && s.Audio.BgmState().id == 9,
            $"id={s.Audio.BgmState().id} file={s.Audio.BgmFileName(9)}");
        ex(10, new[] { 16 });
        Check("op10 换曲到 bgm016", s.Audio.BgmState().id == 16, $"id={s.Audio.BgmState().id}");
        ex(10, new[] { 0 });
        s.Pump(300);
        Check("op10 id=0 停播（headless 记账清零）", s.Audio.BgmState().id == 0, $"id={s.Audio.BgmState().id}");

        // ---------------- op12 13/14/15/16 百叶窗/梳状
        ex(12, new[] { 13, 0, 300, 0 });
        s.Pump(450);
        var b1 = fx.BlindState();
        Check("op12 mode13 生成 10 条竖向色柱且已盖住",
            b1.layers == 1 && b1.bars == 10 && b1.vertical && b1.covered,
            $"layers={b1.layers} bars={b1.bars} vert={b1.vertical} covered={b1.covered}");
        /* 几何回归（CameraEff.Initial/InitByEffType/DrawByEffType 真值）：
         * 第 0 片 offsetMin.x = mOffset.x = -1；pivot 只决定缩放方向，不能挪 rect。
         * 旧实现先 offset 再改 pivot，offsetMin.x 会读成约 +36（半条宽），左缘露裸边。
         * 注意读 offsetMin/offsetMax，不能读 rect（rect 是 pivot 相对量，测不出平移）。 */
        var o13 = fx.BlindBarOffset(0);
        Check("op12 mode13 首片 offsetMin.x=-1（pivot 不挪 rect）",
            Mathf.Abs(o13.min.x + 1f) < 0.1f,
            $"min=({o13.min.x:F2},{o13.min.y:F2}) max=({o13.max.x:F2},{o13.max.y:F2})");
        ex(12, new[] { 14, 0, 300, 0 });
        s.Pump(100);
        var o14 = fx.BlindBarOffset(0);   // In 复用同一层，改 pivot 0→1 也不能挪 rect
        Check("op12 mode14 In 首片 offsetMin.x 仍=-1（复用层不整体左移）",
            Mathf.Abs(o14.min.x + 1f) < 0.1f,
            $"min=({o14.min.x:F2},{o14.min.y:F2}) max=({o14.max.x:F2},{o14.max.y:F2})");
        s.Pump(350);
        var b2 = fx.BlindState();
        Check("op12 mode14 退开后色带层移除", b2.layers == 0, $"layers={b2.layers}");
        ex(12, new[] { 15, 0, 300, 0 });
        s.Pump(450);
        var b3 = fx.BlindState();
        Check("op12 mode15 是横向色行（Comb）", !b3.vertical && b3.bars == 10, $"vert={b3.vertical} bars={b3.bars}");
        var o15 = fx.BlindBarOffset(0);
        // 本地坐标向上为正：真值 screen top=-1 → offsetMax.y=-top=+1；旧实现会读成约 -80（下移半行）
        Check("op12 mode15 首行 offsetMax.y=+1（Comb pivot.y 不挪 rect）",
            Mathf.Abs(o15.max.y - 1f) < 0.1f,
            $"min=({o15.min.x:F2},{o15.min.y:F2}) max=({o15.max.x:F2},{o15.max.y:F2})");
        ex(12, new[] { 16, 0, 300, 0 });
        s.Pump(450);

        // ---------------- 审计：mode2 = Out 1.5s → ClearTalk → In 1.5s（共 3.0s）
        ex(12, new[] { 2, 0 });
        s.Pump(1600);
        Check("op12 mode2 Out 后进入反向 In（层仍在）", fx.BlindState().layers >= 1,
            $"layers={fx.BlindState().layers}");
        s.Pump(1700);
        Check("op12 mode2 3.0s 后色带层移除", fx.BlindState().layers == 0,
            $"layers={fx.BlindState().layers}");

        // ---------------- op12 11 阻塞 / 12 不阻塞（模拟时间度量）
        double t0 = CgCameraFx.ClockMs;
        var t11 = (Task)ex(12, new[] { 11, 0, 400, 0 });
        Spin(t11);
        double el11 = CgCameraFx.ClockMs - t0;
        s.Pump(500);
        t0 = CgCameraFx.ClockMs;
        var t12 = (Task)ex(12, new[] { 12, 0, 400, 0 });
        Spin(t12);
        double el12 = CgCameraFx.ClockMs - t0;
        s.Pump(500);
        Check("op12 mode11 阻塞（约 args[2]）", el11 >= 350 && el11 <= 600, $"elapsed={el11:F0}ms");
        Check("op12 mode12 不阻塞（cb=null）", el12 <= 200, $"elapsed={el12:F0}ms");

        // ---------------- 【2026-12-05】op12 颜色 = GColor.GetColorFromBGR @0x2792678（低字节 = R）
        {
            var cRed = CgEffects.ProbeColorFromBgr(0x0000FF);
            var cBlue = CgEffects.ProbeColorFromBgr(0xFF0000);
            var cGreen = CgEffects.ProbeColorFromBgr(0x00FF00);
            Check("op12 GetColorFromBGR 通道：0xFF=红、0xFF0000=蓝、0x00FF00=绿（旧实现 R/B 互换）",
                  cRed.r > 0.999f && cRed.g < 0.001f && cRed.b < 0.001f
                  && cBlue.b > 0.999f && cBlue.r < 0.001f && cBlue.g < 0.001f
                  && cGreen.g > 0.999f && cGreen.r < 0.001f && cGreen.b < 0.001f,
                  $"0xFF→({cRed.r:F2},{cRed.g:F2},{cRed.b:F2}) 0xFF0000→({cBlue.r:F2},{cBlue.g:F2},{cBlue.b:F2}) "
                  + $"0x00FF00→({cGreen.r:F2},{cGreen.g:F2},{cGreen.b:F2})");
            var cMix = CgEffects.ProbeColorFromBgr(0x5A5A5B);
            Check("op12 GetColorFromBGR 混合样例 0x5A5A5B → r=0x5B g=0x5A b=0x5A",
                  Mathf.Abs(cMix.r - 0x5B / 255f) < 1e-4f && Mathf.Abs(cMix.g - 0x5A / 255f) < 1e-4f
                  && Mathf.Abs(cMix.b - 0x5A / 255f) < 1e-4f,
                  $"({cMix.r:F3},{cMix.g:F3},{cMix.b:F3})");
            var tRed = (Task)ex(12, new[] { 11, 0x0000FF, 400, 0 });   // 淡出到实色 0xFF（= 红）
            Spin(tRed);
            var fc = fx.FadeRgb;
            Check("op12 mode11 淡出覆盖层 = 红（args[1]=0xFF）",
                  fc.r > 0.99f && fc.g < 0.01f && fc.b < 0.01f && fx.FadeAlpha > 0.99f,
                  $"rgb=({fc.r:F2},{fc.g:F2},{fc.b:F2}) a={fx.FadeAlpha:F2}");
            fx.ClearFadeOverlay();
            s.Pump(100);
        }

        // ---------------- op12 17 横向位移震动
        // D10（docs §10.1）：抖动时长 = args[1]/1000，args[3]/1000 只是推进延迟。
        // 用 [17, 800, 200, 900]：800ms 抖动（1.4s 后必然结束归位）、900ms 推进延迟。
        ex(12, new[] { 17, 800, 200, 900 });
        s.Pump(400);
        Check("D10 op12 mode17 抖动进行中（时长来自 args[1]）", camFx.shakeActive, $"active={camFx.shakeActive}");
        s.Pump(1000);                                    // 800ms 抖动 + 收尾余量（< 800+900）
        Check("op12 mode17 画面横向位移过", MathF.Abs(camFx.shakePeak) > 1, $"peak={camFx.shakePeak:F2}");
        Check("op12 mode17 结束后归位", !camFx.shakeActive, $"active={camFx.shakeActive}");
        // 抖动 800ms 结束后、推进延迟 900ms 未到：返回的 Task 还没完成（脚本仍在等）
        ex(12, new[] { 18, 500, 300, 900 });
        s.Pump(650);                                     // 抖动 500ms 已过、延迟 900ms 未到
        Check("D10 op12 mode18 抖完仍在等推进延迟（args[3]）",
            !camFx.shakeActive && camFx.shakePeak > 0, $"active={camFx.shakeActive} peak={camFx.shakePeak:F2}");
        camFx.StopCameraShake();                         // 清理（18 的 sleep 还挂在时钟上，随会话结束）

        // ---------------- D7/审计：mode 7 = 0.5s 淡到实色 + 回调里的 0.3s 淡回，共 0.8s
        double t7 = CgCameraFx.ClockMs;
        var task7 = (Task)ex(12, new[] { 7, 0, 118680, 117101 });
        Spin(task7);                                     // args 给"巨大值"——字面量语义下也只等 500ms
        double el7 = CgCameraFx.ClockMs - t7;
        Check("D7 op12 mode7 0.5s 淡入 + 0.3s 淡回（参数不参与）", el7 >= 750 && el7 <= 1050, $"elapsed={el7:F0}ms");
        s.Pump(100);

        // ---------------- D11（docs §10.1）：mode 20 要求 argc>=10（cmp #9; b.ls）
        t0 = CgCameraFx.ClockMs;
        var task20short = (Task)ex(12, new[] { 20, 0, 0, 0, 0, 0, 0, 1, 375 });
        Spin(task20short);
        double el20s = CgCameraFx.ClockMs - t0;
        Check("D11 op12 mode20 argc=9 → 不执行（游戏会抛异常卡住，播放器按宽容跳过）", el20s < 50, $"elapsed={el20s:F0}ms");
        t0 = CgCameraFx.ClockMs;
        var task20full = (Task)ex(12, new[] { 20, 0, 0, 0, 0, 0, 0, 1, 0, 400 });
        Spin(task20full);
        double el20f = CgCameraFx.ClockMs - t0;
        Check("D11 op12 mode20 argc=10 → 按 args[9] 阻塞", el20f >= 380 && el20f <= 600, $"elapsed={el20f:F0}ms");
        s.Pump(100);

        // ---------------- op12 4/5/6/9 VibrateEff
        ex(12, new[] { 4, 2000, 600, 0 });
        var v1 = camFx.vib;
        Check("op12 mode4 开启 Shake 且 range=args[1]/100",
            v1.on && v1.kind == 0 && MathF.Abs(v1.range - 20) < 1e-5f,
            $"on={v1.on} kind={v1.kind} range={v1.range}");
        var peaks = new List<float>();
        bool comp = false;
        bool targeted = camFx.vibrateTarget != null;
        for (int k = 0; k < 10; k++)
        {
            peaks.Add(MathF.Max(MathF.Abs(v1.a), MathF.Abs(v1.b)));
            /* R5：非 CG 的 mAvgViEff 挂角色父节点 → 相机位置不再叠 vib；
             * CG 的 mCGCameraViEff 挂 CG 相机 → lastFit 仍含 vib。 */
            float expMx = camFx.st.x + camFx.motionPos.a + (targeted ? 0f : v1.a);
            float expMy = camFx.st.y + camFx.motionPos.b + (targeted ? 0f : v1.b);
            if (MathF.Abs(v1.a) > 0.05f
                && MathF.Abs(camFx.lastFit.mx - expMx) < 1e-3f
                && MathF.Abs(camFx.lastFit.my - expMy) < 1e-3f)
                comp = true;
            s.Pump(40);
        }
        Check("op12 mode4 位移非零且不超过 2*range", peaks.Max() > 0 && peaks.Max() <= 40 + 1e-5f,
            $"peak={peaks.Max():F3} (2*range=40)");
        Check("op12 mode4 位移落点正确（非 CG → 角色父节点不叠相机）",
            comp && targeted && camFx.vibrateTarget == runner.actors.ActorParentTransform,
            $"a={v1.a:F3} b={v1.b:F3} mx={camFx.lastFit.mx:F3} my={camFx.lastFit.my:F3} target={(targeted ? "parent" : "camera")}");
        s.Pump(400);
        Check("op12 mode4 结束后位移归零且关断",
            !camFx.vib.on && MathF.Abs(camFx.vib.a) < 1e-9f && MathF.Abs(camFx.vib.b) < 1e-9f,
            $"on={camFx.vib.on} a={camFx.vib.a} b={camFx.vib.b}");

        ex(12, new[] { 9, 300, 300, 0 });
        Check("op12 mode9 也真的抖（NoWait 不是\"不抖\"）",
            camFx.vib.on && camFx.vib.kind == 0 && MathF.Abs(camFx.vib.range - 3) < 1e-5f,
            $"on={camFx.vib.on} range={camFx.vib.range}");
        s.Pump(700);
        Check("op12 mode9 时长到自动停", !camFx.vib.on, $"on={camFx.vib.on}");

        ex(12, new[] { 6, 600, 400, 200 });
        Check("op12 mode6 走 TweenVibrate 且 range/speed 来自参数",
            camFx.vib.on && camFx.vib.kind == 1 && MathF.Abs(camFx.vib.range - 6) < 1e-5f
            && MathF.Abs(camFx.vib.speed - 2) < 1e-5f && MathF.Abs(camFx.vib.interval - 0.4f) < 1e-5f,
            $"kind={camFx.vib.kind} range={camFx.vib.range} speed={camFx.vib.speed} interval={camFx.vib.interval}");
        ex(12, new[] { 5, 2000, 1000, 0 });
        Check("op12 mode5 的 vibTime/speed 是常量 0.2s / 5",
            camFx.vib.on && camFx.vib.kind == 1 && MathF.Abs(camFx.vib.range - 20) < 1e-5f
            && MathF.Abs(camFx.vib.speed - 5) < 1e-5f && MathF.Abs(camFx.vib.interval - 0.2f) < 1e-5f,
            $"kind={camFx.vib.kind} range={camFx.vib.range} speed={camFx.vib.speed} interval={camFx.vib.interval}");
        ex(12, new[] { 19 });
        Check("op12 mode19 停止震动", !camFx.vib.on && MathF.Abs(camFx.vib.a) < 1e-9f,
            $"on={camFx.vib.on} a={camFx.vib.a}");

        /* R5：CG 模式（mIsCgMode=true）→ mCGCameraViEff 挂 CG 相机，位移回到相机参数。 */
        {
            bool oldCg = runner.cgModeOpen;
            runner.cgModeOpen = true;
            var tCgVib = (Task)ex(12, new[] { 4, 400, 300 });
            s.Pump(60);
            bool camTarget = camFx.vibrateTarget == null;
            bool inCam = MathF.Abs(camFx.lastFit.mx - (camFx.st.x + camFx.motionPos.a + camFx.vib.a)) < 1e-2f;
            Check("R5 CG 模式 mode4 震动落点=CG 相机（mCGCameraViEff）",
                camTarget && camFx.vib.on && inCam,
                $"target={(camTarget ? "camera" : "parent")} on={camFx.vib.on} mx={camFx.lastFit.mx:F2} vib={camFx.vib.a:F2}");
            Spin(tCgVib);
            runner.cgModeOpen = oldCg;
        }

        // ---------------- op33 BgMask
        ex(33, new[] { -1, 0, 1, 0, 0 });                  // 0xFFFFFFFF 不透明白
        var m1 = fx.MaskState();
        Check("op33 白色遮罩（旧实现会跳过）",
            m1.a > 0.999f && Near255(m1.r) && Near255(m1.g) && Near255(m1.b),
            $"a={m1.a:F3} rgb=({m1.r:F0},{m1.g:F0},{m1.b:F0})");
        ex(33, new[] { -16777216, 0, 1, 0, 0 });           // 0xFF000000 不透明黑
        var m2 = fx.MaskState();
        Check("op33 黑色遮罩 alpha=1", m2.a > 0.999f && m2.r == 0 && m2.g == 0 && m2.b == 0,
            $"a={m2.a:F3}");
        // web 端此检查成立是因为它的 CG 恰好不盖 (4,4)；Unity 的取景下 CG/页面背景都可能覆盖角落，
        // 检查意图是"遮罩真的进到帧缓冲" —— 采样窗口里连页面背景/avgBg 精灵一起摘掉，
        // 两次采样同场景、只差遮罩开关，"角上唯一的着色者就是遮罩"才成立。
        runner.stage.SetWorldVisible(false);
        runner.stage.ClearAvgBg();
        runner.stage.ClearPageBackground();
        var cornerMasked = s.Stage.CapturePixel(4, 4);
        {
            s.Stage.DiagPerCamera = true;
            var dbg = s.Stage.Capture(withPng: true);
            s.Stage.DiagPerCamera = false;
            File.AppendAllLines(@"D:/Unity/exp/out/probe/diag.txt", s.Stage.LastDiag);
            File.WriteAllBytes(@"D:/Unity/exp/out/probe/probe_masked.png", dbg.png);
            Debug.Log($"[PROBE-DBG] masked 全帧 painted={dbg.paintedPct:F1}% magenta={dbg.magenta} bbox=[{string.Join(",", dbg.bbox)}] centroid=({dbg.centroid[0]:F0},{dbg.centroid[1]:F0})");
        }
        ex(33, new[] { 16777215, 0, 1, 0, 0 });            // 0x00FFFFFF a=0 → 清空
        var m3 = fx.MaskState();
        Check("op33 a=0 即清空（隐藏）", m3.a < 0.001f, $"a={m3.a:F3}");
        var cornerClear = s.Stage.CapturePixel(4, 4);
        {
            s.Stage.DiagPerCamera = true;
            var dbgC = s.Stage.Capture(withPng: true);
            s.Stage.DiagPerCamera = false;
            File.WriteAllBytes(@"D:/Unity/exp/out/probe/probe_clear.png", dbgC.png);
        }
        if (runner.stage.Page != null) runner.stage.SetPageBackground(runner.stage.Page.Meta);
        runner.stage.SetWorldVisible(runner.cgVisible);
        Check("op33 遮罩真的进到画面（角像素被刷成不透明黑）",
            cornerMasked[0] == 0 && cornerMasked[1] == 0 && cornerMasked[2] == 0 && cornerMasked[3] == 255
            && cornerClear[3] != 255,
            $"masked=[{string.Join(",", cornerMasked)}] clear=[{string.Join(",", cornerClear)}]");
        // 半透明蓝 0xAA00000B + 300ms 补间
        ex(33, new[] { -1442840565, 1, 7, 300, 0 });
        s.Pump(120);
        var mid = fx.MaskState();
        Check("op33 setMode=1 走补间（中途 alpha 在两端之间）",
            mid.a > 0 && mid.a < 0.667f && mid.tween,
            $"alpha={mid.a:F3} tween={mid.tween}");
        s.Pump(350);
        var fin = fx.MaskState();
        Check("op33 补间到位（alpha=0xAA/255，色 #0b0000，D18 r=低字节）",
            MathF.Abs(fin.a - 0xAA / 255f) < 0.01f && fin.r == 11 && fin.g == 0 && fin.b == 0,
            $"alpha={fin.a:F3} rgb=({fin.r:F0},{fin.g:F0},{fin.b:F0})");
        t0 = CgCameraFx.ClockMs;
        double wait33 = (double)ex(33, new[] { -16777216, 0, 1, 0, 250 });
        Check("op33 按 args[4] 阻塞", MathF.Abs((float)(wait33 - 250)) < 1f, $"wait={wait33:F0}ms（args[4]=250）");
        // GoNextWait 对 0<t<0.2s 钳到 200ms（fmax s0,s8,0.2）
        double wait33s = (double)ex(33, new[] { -16777216, 0, 1, 0, 100 });
        Check("op33 args[4]=100 → GoNextWait 钳到 200ms", wait33s >= 190 && wait33s <= 450,
            $"wait={wait33s:F0}ms");
        double wait0 = (double)ex(33, new[] { 16777215, 0, 1, 0 });
        Check("op33 参数不足 5 个 → 不阻塞不生效", wait0 == 0 && fx.MaskState().a > 0.999f,
            $"wait={wait0} a={fx.MaskState().a:F3}");
        ex(33, new[] { 16777215, 0, 1, 0, 0 });            // 清掉

        // ---------------- mode5 = MotionViewEff 运动视差
        ex(26, new[] { 0, 0, 20000, 1, 0, 0 });            // 稳定立体机位 z=200
        s.Pump(200);
        float baseX = camFx.st.x, baseZ = camFx.st.z;
        ex(26, new[] { 20, 0, 300, 5, 4, 300 });
        Check("op26 mode5 同时开启 pos 与 push 两个通道",
            camFx.motionPos.on && camFx.motionPush.on
            && MathF.Abs(camFx.motionPos.range - 0.2f) < 1e-5f && MathF.Abs(camFx.motionPush.range - 3.0f) < 1e-5f,
            $"pos={camFx.motionPos.on}/{camFx.motionPos.range} push={camFx.motionPush.on}/{camFx.motionPush.range}");
        var px = new List<float>(); var pz = new List<float>();
        for (int k = 0; k < 14; k++)
        {
            px.Add(MathF.Max(MathF.Abs(camFx.motionPos.a), MathF.Abs(camFx.motionPos.b)));
            pz.Add(MathF.Abs(camFx.motionPush.a));
            s.Pump(40);
        }
        Check("op26 mode5 相机本体没被改写",
            MathF.Abs(camFx.st.x - baseX) < 1e-5f && MathF.Abs(camFx.st.z - baseZ) < 1e-5f,
            $"x {baseX:F3}->{camFx.st.x:F3} z {baseZ:F1}->{camFx.st.z:F1}");
        Check("op26 mode5 pos 通道位移在 ±2*range 内且非零",
            px.Max() > 0.001f && px.Max() <= 0.2f * 2 + 1e-5f, $"peak={px.Max():F4}");
        Check("op26 mode5 push 通道位移在 ±2*range 内且非零",
            pz.Max() > 0.01f && pz.Max() <= 3.0f * 2 + 1e-5f, $"peak={pz.Max():F3}");
        Check("op26 mode5 渲染层跟着变（lastFit.mx = cam.x + pos.a）",
            MathF.Abs(camFx.lastFit.mx - (camFx.st.x + camFx.motionPos.a)) < 1e-3f,
            $"mx={camFx.lastFit.mx:F4} cam.x+pos.a={camFx.st.x + camFx.motionPos.a:F4}");

        // [0,0,0,5,0,0] 必须停：0.1s 渐回（能采到中间态就判渐回，否则判最终归零）
        float aBefore = camFx.motionPos.a;
        ex(26, new[] { 0, 0, 0, 5, 0, 0 });
        bool endingSeen = camFx.motionPos.ending && MathF.Abs(camFx.motionPos.a) < MathF.Abs(aBefore) + 1e-9f;
        s.Pump(300);
        Check("op26 mode5 关闭时停止（渐回或归零）",
            endingSeen || (!camFx.motionPos.on && MathF.Abs(camFx.motionPos.a) < 1e-6f),
            $"ending={endingSeen} on={camFx.motionPos.on} a={camFx.motionPos.a:F4}");

        // ---------------- D14（docs §10.1）：op30 的 mIsCgMode 门
        // op16 id=0 卸载 → OpenCGMode(false) → op30 被门住；重显示 → OpenCGMode(true) → 放行。
        // headless 音频只记账（[loop-voice] 日志），但 AudioSys 的 LogFn 不进 runner.debugLog
        // —— 探针窗口内临时接过来，用日志存在性作判据（debugLog 是滚动缓冲，不能用差值）。
        Func<string, int> logCount = tag => runner.debugLog.Count(l => l.Contains(tag));
        var savedAudioLog = s.Audio.LogFn;
        s.Audio.LogFn = l => { runner.Log(l); Debug.Log("[TKFM] " + l); };
        ex(16, new[] { 0, 0, 0 });                         // 卸载 CG
        Check("D14 op16 id=0 卸载后 cgModeOpen=false", !runner.cgModeOpen && !runner.cgVisible,
            $"open={runner.cgModeOpen} visible={runner.cgVisible}");
        ex(30, new[] { 999 });                             // 非 CG 模式 → 跳过
        Check("D14 op30 非 CG 模式被门住（不到 AudioSys）", logCount("[loop-voice]") == 0,
            $"logs={logCount("[loop-voice]")}");
        ex(16, new[] { 10112, 0, 0, 0, 0, 0, 0, 1 });      // 重显示（已隐藏 → Show + OpenCGMode(true)）
        s.Pump(400);
        Check("D14 重显示后 cgModeOpen=true", runner.cgModeOpen && runner.cgVisible,
            $"open={runner.cgModeOpen} visible={runner.cgVisible}");
        ex(30, new[] { 999 });
        Check("D14 op30 CG 模式放行（进到 AudioSys）", logCount("[loop-voice]") >= 1,
            $"logs={logCount("[loop-voice]")}");
        s.Audio.LogFn = savedAudioLog;

        // ---------------- F5（2026-11-14）环绕音效音量链 = 游戏真值
        // 反汇编定案（work/out/disasm_loop_voice/，libil2cpp.so ARM64，RVA=VA）：
        //   SoundBox.get_RealVol @0x24fa4a8：volume = base × AudioSys.mMainVolume(0x48) × mFadeFactor(0x34)，
        //     base = UseSpVol(0x5f) ? SpVol(0x60) : IsVoice(id) ? mVoiceVol(0x30) : mVol(0x2c)；
        //   op30 PlayLoopVoice3D @0x216bf14：UseSpVol=true(@0x216c20c) + SpVol=AvgLoopVol(@0x216c210/bl 0x285b040)
        //     → 循环人声只受"环绕音效"滑条（LoopVoiceVol，OnLoopVoiceChanged @0x21724dc 遍历
        //     mLoopVoiceBoxDic 逐盒 str s8,[x0,#0x60] + bl ChangeVol @0x217266c 即时生效）；
        //   op31 PlayLoopSound @0x216c298：不碰 SpVol → base=mVol（Sound observable 实时喂 SEVol，
        //     SoundBox.OnSEVol @0x24fb2fc）→ 循环音效只受"音效"滑条；
        //   闪避 UI_Avg.FadeoutLoopVoice @0x216d8f0（句语音起播 TargetFadeFactor=0）+
        //     UI_Avg.Update @0x2162910（复原 1），速率 = GData.mTimeDeltaTime/帧 → 1.0/秒
        //     （SoundBox.UpdateTargetFadeVol @0x24fa860 fadd GData+0xe78）。
        // 播放器映射：op30 → Track.Ambient、op31 → Track.Se、基数恒 1（游戏无 0.7 系数，
        // web main.js 的 op31→ambient+0.7 是自造口径，待后续对齐——本侧以反汇编为准）。
        {
            var a5 = new CgAudioSys(s.Data, null) { Enabled = false, LogFn = _ => { } };
            var vol = 0.8f;   // 模拟一条 OneShot 基数（不影响真值断言，只看乘积结构）
            var miNew = typeof(CgAudioSys).GetMethod("NewSource",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var amb = (AudioSource)miNew.Invoke(a5, new object[] { vol, true, CgAudioSys.Track.Ambient, false, null, false });
            var se = (AudioSource)miNew.Invoke(a5, new object[] { vol, true, CgAudioSys.Track.Se, false, null, false });

            Check("F5 循环轨映射：op30(voice)→Ambient(环绕音效)、op31(se)→Se(音效)",
                CgAudioSys.LoopTrackOf("voice") == CgAudioSys.Track.Ambient
                && CgAudioSys.LoopTrackOf("se") == CgAudioSys.Track.Se,
                $"{CgAudioSys.LoopTrackOf("voice")}/{CgAudioSys.LoopTrackOf("se")}");
            Check("F5 默认滑条下循环源 = base×master×轨（1×1×1）",
                MathF.Abs(amb.volume - vol) < 1e-4f && MathF.Abs(se.volume - vol) < 1e-4f,
                $"amb={amb.volume:F4} se={se.volume:F4}");

            // 环绕音效滑条只作用于 op30（真值 AvgLoopVol 只乘 UseSpVol 盒子），且即时生效
            a5.SetVolume((int)CgAudioSys.Track.Ambient, 0.3f);
            Check("F5 环绕音效滑条即时更新在途 op30（OnLoopVoiceChanged 的 ChangeVol 等价）",
                MathF.Abs(amb.volume - vol * 0.3f) < 1e-4f, $"amb={amb.volume:F4}");
            Check("F5 环绕音效滑条不影响 op31（op31 真值走 SEVol 链）",
                MathF.Abs(se.volume - vol) < 1e-4f, $"se={se.volume:F4}");
            a5.SetVolume((int)CgAudioSys.Track.Se, 0.5f);
            Check("F5 音效滑条作用于 op31 且不串 op30",
                MathF.Abs(se.volume - vol * 0.5f) < 1e-4f && MathF.Abs(amb.volume - vol * 0.3f) < 1e-4f,
                $"se={se.volume:F4} amb={amb.volume:F4}");

            // master = AudioSys.mMainVolume（get_RealVol 里独立乘因子）
            a5.SetVolume((int)CgAudioSys.Track.Master, 0.5f);
            Check("F5 master 乘在两轨之上（mMainVolume 因子）",
                MathF.Abs(amb.volume - vol * 0.3f * 0.5f) < 1e-4f
                && MathF.Abs(se.volume - vol * 0.5f * 0.5f) < 1e-4f,
                $"amb={amb.volume:F4} se={se.volume:F4}");

            // 角色声滑条与循环链无关（真值 op30 只取 SpVol、op31 只取 mVol）
            a5.SetVolume((int)CgAudioSys.Track.Voice, 0f);
            Check("F5 角色声滑条不影响循环源（op30 不含 Voice 分量）",
                MathF.Abs(amb.volume - vol * 0.3f * 0.5f) < 1e-4f
                && MathF.Abs(se.volume - vol * 0.5f * 0.5f) < 1e-4f,
                $"amb={amb.volume:F4} se={se.volume:F4}");
            a5.SetMuted(true);
            Check("F5 静音归零（AudioMute 语义）", amb.volume == 0f && se.volume == 0f,
                $"amb={amb.volume:F4} se={se.volume:F4}");
            a5.SetMuted(false);

            // 闪避（F5b 起逐角色槽 loopVoiceSlots，真值 mLoopVoiceBoxDic Dictionary<int,SoundBox>）：
            // 闪避增益是独立乘数（FadeoutLoopVoice 的 FadeFactor 因子），与轨增益共存；
            // 恢复速率 = 1.0/秒（UpdateTargetFadeVol ± mTimeDeltaTime）。反射注入 0 号槽
            //（挂真实 AudioSource，LoopVoiceSlot 是私有嵌套类只能反射构造），
            // 体积断言 fade × master × 环绕音效 的乘积结构。
            var fSlots = typeof(CgAudioSys).GetField("loopVoiceSlots",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var fVoice = typeof(CgAudioSys).GetField("voiceSource",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var slots = (System.Collections.IDictionary)fSlots.GetValue(a5);   // Dictionary<int, LoopVoiceSlot>
            var slotType = fSlots.FieldType.GetGenericArguments()[1];           // 私有嵌套 LoopVoiceSlot
            fVoice.SetValue(a5, null);                // 无句语音 → 复原方向（真值 IsVoicePlaying=false）
            a5.SetVolume((int)CgAudioSys.Track.Master, 1f);
            a5.SetVolume((int)CgAudioSys.Track.Se, 1f);
            var slot0 = System.Activator.CreateInstance(slotType);
            slotType.GetField("src").SetValue(slot0, amb);
            slotType.GetField("duck").SetValue(slot0, 0.25f);   // 闪避中（真值 FadeFactor ∈ [0,1]）
            slots[0] = slot0;
            a5.Tick(1000);
            Check("F5 闪避与轨增益共存（fade × master × 环绕音效）",
                MathF.Abs(amb.volume - vol * 0.25f * 0.3f) < 1e-4f, $"amb={amb.volume:F4}");
            a5.Tick(1500);                            // +0.5s @ 1.0/s → duck=0.75
            Check("F5 闪避恢复速率 1.0/秒（真值 mTimeDeltaTime 步进）",
                MathF.Abs((float)slotType.GetField("duck").GetValue(slot0) - 0.75f) < 1e-3f,
                $"duck={(float)slotType.GetField("duck").GetValue(slot0):F4}");
            a5.Tick(3000);                            // +1.5s → 已到 1 并锁存
            Check("F5 闪避复原到 1（TargetFadeFactor=-10 锁存语义）",
                MathF.Abs((float)slotType.GetField("duck").GetValue(slot0) - 1f) < 1e-3f
                && MathF.Abs(amb.volume - vol * 1f * 0.3f) < 1e-4f,
                $"duck={(float)slotType.GetField("duck").GetValue(slot0):F4} amb={amb.volume:F4}");
            slots.Remove(0);
        }

        // ---------------- op51–55/62 粒子（docs §5.7，Unity 复刻的 per-op 断言）
        // 装载真库：ef61009/ef61001（savg10282 主力，particles bundle）+ ef999999（确定不存在，
        // 验"装载失败占位保持 effIdx 对齐"——savg10282 语料里 11 个 effIdx 全在库内，占位路径对应缺口）。
        runner.particles.Load(new[] { 61009, 61001, 999999 });
        var plist = runner.particles.list;
        var p0 = plist[0]; var p1 = plist[1]; var pMissing = plist[2];
        Check("粒子装载 ef61009（bundle + 语言变体）", p0.gObj != null && p0.particleSys != null,
            $"gObj={p0.gObj?.name} ps={p0.particleSys != null} subs={p0.subSystems?.Length ?? 0}");
        Check("粒子装载 ef61001", p1.gObj != null && p1.particleSys != null, $"gObj={p1.gObj?.name}");
        Check("粒子缺失占位保持 effIdx 对齐（ef999999 不存在）", pMissing.gObj == null && pMissing.name == "ef999999",
            $"name={pMissing.name} gObj={pMissing.gObj == null}");
        Check("装载后初始停止（MoveNext 尾部 Stop）", p0.particleSys != null && !p0.particleSys.isPlaying);

        // op51 SetParticle：挂载点 + 直设（/100）
        var r51 = (double)ex(51, new[] { 0, 0, 10000, -5000, 0 });          // effPos=0 Camera
        Check("op51 直设 pos（/100）+ 返回等待 0",
            r51 == 0 && p0.objTrans.parent == s.Stage.cgCamera.transform
            && MathF.Abs(p0.objTrans.localPosition.x - 100) < 1e-4
            && MathF.Abs(p0.objTrans.localPosition.y + 50) < 1e-4,
            $"wait={r51} parent={p0.objTrans.parent?.name} pos=({p0.objTrans.localPosition.x:F2},{p0.objTrans.localPosition.y:F2})");
        ex(51, new[] { 0, 1, 0, 0, 0 });
        Check("op51 effPos=1 → transCG", p0.objTrans.parent == s.Stage.worldRoot, $"parent={p0.objTrans.parent?.name}");
        ex(51, new[] { 0, 2, 1000, 0, 0 });
        Check("op51 effPos=2 → mCgCutTrans（镜像 op70 的 transCG 下结构）",
            p0.objTrans.parent?.name == "mCgCutTrans" && p0.objTrans.parent.parent == s.Stage.worldRoot,
            $"parent={p0.objTrans.parent?.name}");
        ex(51, new[] { 0, 5, 0, 0, 0 });
        Check("op51 effPos=5 落 WithCG 分支（cbnz 同分支）", p0.objTrans.parent == s.Stage.worldRoot);

        // op51 补间 + 阻塞（playTime=2s、nextTime=1s）：先摆一个非零起点
        ex(51, new[] { 0, 0, 10000, -5000, 0 });
        r51 = (double)ex(51, new[] { 0, 0, 0, 0, 0, 1, 2000, 1000 });
        Check("op51 playTime>0 → mover 补间启动", p0.mover != null, $"mover={p0.mover != null}");
        Check("op51 nextTime>0 → 阻塞 ms 原值（GoNextWait immediate=true）", MathF.Abs((float)r51 - 1000) < 1e-3, $"wait={r51:F1}");
        s.Pump(500);
        var midPos = p0.objTrans.localPosition;
        Check("op51 补间中点向目标推进（未到、未完）",
            midPos.x > 60 && midPos.x < 90 && p0.mover != null,
            $"mid=({midPos.x:F2},{midPos.y:F2},{midPos.z:F2})（线性 0.25 处 ≈ 75）");
        s.Pump(1700);
        Check("op51 补间到位后 mover 清空", p0.mover == null
            && MathF.Abs(p0.objTrans.localPosition.x) < 1e-4
            && MathF.Abs(p0.objTrans.localPosition.y) < 1e-4,
            $"pos=({p0.objTrans.localPosition.x:F3},{p0.objTrans.localPosition.y:F3})");

        // op51 nextTime 80ms 钳到 200ms（GoNextWait 的 fmax(t,0.2)）
        r51 = (double)ex(51, new[] { 0, 0, 0, 0, 0, 1, 0, 80 });
        Check("op51 nextTime 80ms 钳到 200ms", MathF.Abs((float)r51 - 200) < 1e-3, $"wait={r51:F1}");
        // 越界 effIdx：CheckIdxInAyRange 静默 return（真值不推进，播放器跳过）
        var rOob = ex(51, new[] { 9, 0, 1000, 1000, 0 });
        Check("op51 越界 effIdx 静默跳过（返回 -1）", rOob is double d1 && d1 == -1, $"ret={rOob}");
        var rMiss = ex(52, new[] { 2, 100, 100, 100 });
        Check("op52 缺失占位条目静默跳过", rMiss is double d2 && d2 == -1, $"ret={rMiss}");

        // op52 scale：直设 + 补间
        ex(52, new[] { 0, 200, 200, 200 });
        Check("op52 直设 scale（/100）",
            MathF.Abs(p0.objTrans.localScale.x - 2) < 1e-4 && MathF.Abs(p0.objTrans.localScale.z - 2) < 1e-4,
            $"scale={p0.objTrans.localScale.x:F2}");
        var r52 = (double)ex(52, new[] { 0, 100, 100, 100, 1, 1000, 0 });
        Check("op52 补间启动（scaler 独立通道）", p0.scaler != null && r52 == 0, $"scaler={p0.scaler != null} wait={r52}");
        s.Pump(1100);
        Check("op52 补间到位", p0.scaler == null && MathF.Abs(p0.objTrans.localScale.x - 1) < 1e-4,
            $"scale={p0.objTrans.localScale.x:F3}");

        // op53 rotate：直设（-45°；Euler 归一化到 [0,360)）
        ex(53, new[] { 0, 0, 0, -4500 });
        float rz = p0.objTrans.localEulerAngles.z;
        Check("op53 直设 rotate（/100，-45°）", MathF.Abs(rz + 45) < 1e-3 || MathF.Abs(rz - 315) < 1e-3, $"rot.z={rz:F2}");
        // op52/53 补间互不干扰（Kill 各自的通道，真值三个 Kill 独立）
        ex(52, new[] { 0, 150, 150, 150, 1, 5000, 0 });                    // scaler 长补间
        ex(53, new[] { 0, 0, 0, 9000, 1, 5000, 0 });                       // rotater 长补间
        Check("op52/53 补间互不干扰（Kill 各自的）", p0.scaler != null && p0.rotater != null && p0.mover == null,
            $"scaler={p0.scaler != null} rotater={p0.rotater != null} mover={p0.mover == null}");
        ex(53, new[] { 0, 0, 0, 0 });                                      // 直设覆盖 → Kill rotater，scaler 保留
        Check("op53 直设 Kill rotater、scaler 保留", p0.rotater == null && p0.scaler != null,
            $"rotater={p0.rotater == null} scaler={p0.scaler != null}");

        // op54 PlayParticle：play / stop / 速度
        ex(54, new[] { 0, 1, 1, 1, 100 });                                 // force=1（绕过开关）、speed=1.0
        Check("op54 play（isPlaying）", p0.particleSys.isPlaying, $"isPlaying={p0.particleSys.isPlaying}");
        Check("op54 simulationSpeed=args[4]/100=1.0", MathF.Abs(p0.particleSys.main.simulationSpeed - 1f) < 0.02,
            $"speed={p0.particleSys.main.simulationSpeed:F2}");
        ex(54, new[] { 0, 0 });
        Check("op54 isPlay<1 → StopEmittingAndClear", !p0.particleSys.isPlaying && p0.particleSys.particleCount == 0,
            $"isPlaying={p0.particleSys.isPlaying} count={p0.particleSys.particleCount}");
        // 非 loop：mPlayEndTime = mGameSec + duration，过点自动停（EffectItem.Update 语义）
        double secBefore = CgCameraFx.ClockMs / 1000.0;
        ex(54, new[] { 0, 1, 0, 1, 100 });
        Check("op54 非 loop 记 playEndTime=mGameSec+duration", p0.playEndTime > secBefore + 0.1,
            $"end={p0.playEndTime:F2} now={secBefore:F2}");
        s.Pump(7000);
        Check("op54 非 loop 到点自动停止", !p0.particleSys.isPlaying && p0.playEndTime == 0,
            $"isPlaying={p0.particleSys.isPlaying} end={p0.playEndTime}");
        // playSpeed /100 与缺参缺省 1.0
        ex(54, new[] { 0, 1, 1, 1, 250 });
        Check("op54 playSpeed=250/100=2.5", MathF.Abs(p0.particleSys.main.simulationSpeed - 2.5f) < 0.02,
            $"speed={p0.particleSys.main.simulationSpeed:F2}");
        ex(54, new[] { 0, 1, 1, 1 });
        Check("op54 缺 speed → 缺省 1.0", MathF.Abs(p0.particleSys.main.simulationSpeed - 1f) < 0.02,
            $"speed={p0.particleSys.main.simulationSpeed:F2}");
        ex(54, new[] { 0, 0 });

        // op55 组播：Loop → 周期推进 → playType=0 组停 → PingPong 回弹 → Random
        ex(55, new[] { 0, 2, 2, 500, 1 });                                 // Loop [0,2] 每 0.5s，force
        Check("op55 Loop 立即播第一个（PlayGroupParticle 尾调 UpdateGroup）", p0.particleSys.isPlaying,
            $"isPlaying={p0.particleSys.isPlaying}");
        var loopLogs0 = runner.debugLog.Count(l => l.Contains("组 Loop"));
        s.Pump(1100);
        var loopLogs1 = runner.debugLog.Count(l => l.Contains("组 Loop"));
        Check("op55 Loop 每 updateTime 重播（≥2 个新周期）", loopLogs1 - loopLogs0 >= 2, $"logs {loopLogs0}->{loopLogs1}");
        ex(55, new[] { 0, 3, 0, 0, 0 });                                   // playType=0 组停 [0,3)
        Check("op55 playType=0 → 组内全停 + groupType 清零",
            !p0.particleSys.isPlaying && !p1.particleSys.isPlaying && runner.particles.groupType == 0,
            $"p0={p0.particleSys.isPlaying} p1={p1.particleSys.isPlaying} type={runner.particles.groupType}");
        ex(55, new[] { 0, 2, 3, 300, 0 });                                 // PingPong [0,2]
        s.Pump(700);                                                       // 0,1,2 → 回弹 1-endIdx=-1 …
        Check("op55 PingPong 过端点回弹（pra 变负）", runner.particles.groupPra < 0,
            $"pra={runner.particles.groupPra}");
        ex(55, new[] { 0, 3, 0, 0, 0 });
        UnityEngine.Random.InitState(12345);
        ex(55, new[] { 0, 2, 1, 200, 0 });                                 // Random [0,2]
        var rndLogs0 = runner.debugLog.Count(l => l.Contains("组 Random"));
        s.Pump(700);
        var rndLogs1 = runner.debugLog.Count(l => l.Contains("组 Random"));
        Check("op55 Random 按 updateTime 随机播", rndLogs1 - rndLogs0 >= 3, $"logs {rndLogs0}->{rndLogs1}");
        ex(55, new[] { 0, 3, 0, 0, 0 });
        // 组播边界：effIdxE <= effIdxS 直接 return（连 playType 都不写）
        var praBefore = runner.particles.groupPra;
        ex(55, new[] { 2, 0, 2, 300, 0 });
        Check("op55 effIdxE<=effIdxS 什么都不做", runner.particles.groupPra == praBefore && runner.particles.groupType == 0,
            $"pra={runner.particles.groupPra} type={runner.particles.groupType}");

        // op62 sortOrder：ef61009 无 SortingGroup → 真值直接忽略（bookkeeping 不写）
        ex(62, new[] { 0, 77 });
        Check("op62 无 SortingGroup 的 prefab 忽略（真值路径）", p0.sortOrder == 0,
            $"bookkeeping={p0.sortOrder}（日志见 [particle] 无 SortingGroup）");

        // 渲染检查：藏掉页面与背景精灵只留粒子层（黑底），对比基线（粒子真的画进画面）且无品红
        bool avgWasOn = s.Stage.BgLayerState().avg, pageWasOn = s.Stage.BgLayerState().page, maskWasOn = s.Stage.BgLayerState().mask;
        s.Stage.SetWorldVisible(false);
        s.Stage.SetBgLayersVisible(false);
        s.Pump(100);
        var fsBase = s.Stage.Capture();
        ex(51, new[] { 0, 1, 0, 0, 0 });                                   // 挂 transCG 原点
        ex(54, new[] { 0, 1, 1, 1, 100 });                                 // 播 ef61009（loop 保活）
        s.Pump(600);
        var fsP = s.Stage.Capture(withPng: true);
        Directory.CreateDirectory(@"D:/Unity/exp/out/probe");
        File.WriteAllBytes(@"D:/Unity/exp/out/probe/probe_particles.png", fsP.png);
        var diagR = p0.gObj.GetComponentsInChildren<ParticleSystemRenderer>();
        var diagPs = p0.gObj.GetComponentsInChildren<ParticleSystem>();
        string psDesc = string.Join(",", System.Linq.Enumerable.Select(diagPs, x =>
            x.name + ":" + (x.isPlaying ? "P" : "s") + x.particleCount + (x.enableEmission ? "" : "!em")));
        string renDesc = string.Join(",", System.Linq.Enumerable.Select(diagR, x =>
            x.name + ":" + (x.enabled ? "on" : "off") + "@" + (int)x.transform.position.x + "," + (int)x.transform.position.y));
        Check("op54 渲染：黑底上粒子层有像素（painted 明显 > 基线）", fsP.painted > fsBase.painted + 100,
            $"base={fsBase.painted} with={fsP.painted} rootCount={p0.particleSys.particleCount} ps=[{psDesc}] ren=[{renDesc}] "
            + $"cam=({s.Stage.cgCamera.transform.position.x:F0},{s.Stage.cgCamera.transform.position.y:F0},{s.Stage.cgCamera.transform.position.z:F0})");
        Check("op54 渲染：无品红（shader 兜底生效）", fsP.magenta == 0, $"magenta={fsP.magenta}");
        s.Stage.SetWorldVisible(true);
        s.Stage.RestoreBgLayers(avgWasOn, pageWasOn, maskWasOn);

        // ---------------- op17/63/66 角色层（docs §5.8）
        // 装载真链：cb10009（savg10091 的 actor charID=50009 → -40000）、cb10028（savg10282）、
        // charID=59001（→cb19001 不在本地 → 真值回退 cb00000_0）。
        runner.actors.Load(new[] { new[] { 50009, 0 }, new[] { 50028, 0 }, new[] { 59001, 0 } });
        var alist = runner.actors.list;
        var a0 = alist[0]; var a1 = alist[1]; var aFb = alist[2];
        Check("actor 装载 cb10009_0（charID-40000 两层规则）",
            a0.Root != null && a0.SAnim != null && a0.assetName == "cb10009_0",
            $"name={a0.assetName} sanim={a0.SAnim != null}");
        Check("actor 装载 cb10028_0", a1.Root != null && a1.assetName == "cb10028_0", $"name={a1.assetName}");
        Check("actor 缺失走真值回退 cb00000_0（IsAssetExists 兜底）", aFb.Root != null && aFb.assetName == "cb00000_0",
            $"name={aFb.assetName}");
        Check("actor 创建后隐藏（CreateActor 只创建不 Show）", !a0.visible && !a0.Root.activeSelf);

        // ---------------- op18 idleID=0 补循环 idle（2026-11-20 雪姬初华 h2 静止回归）
        // 真值 DoActorPlayAni @0x21674b0：两条路径都无条件 PlayIdle；idleID<=9 恒用
        // CHAR_IDLE_NAME="AVG_Idle"、loop=true。savg10742 [7] op18=[10,1,0] 即 idleID=0。
        // 旧实现 `idleID > 0 ? ... : null` → 主动画播完停末帧。全量 474 条 idleID=0 受影响。
        ex(18, new[] { 10, 1, 0 });
        var a0State = a0.SAnim.state;
        var a0Cur = a0State.GetCurrent(0);
        string a0CurName = a0Cur?.Animation?.Name;
        var a0Next = a0Cur?.Next;
        Check("op18 idleID=0 → 主动画后仍排 AVG_Idle 循环",
            a0CurName != null && a0Next != null && a0Next.Animation?.Name == "AVG_Idle" && a0Next.Loop,
            $"cur={a0CurName} next={a0Next?.Animation?.Name} loop={a0Next?.Loop}");
        // idleID>0 仍排队（原行为保留，确认没被回归掉）；cb10009 只有 AVG_Idle 系列，
        // idleID=1 与 0 同走 CHAR_IDLE_NAME 分支，验证"非 0 值也补"这条不变。
        ex(18, new[] { 10, 1, 1 });
        var a0Next2 = a0State.GetCurrent(0)?.Next;
        Check("op18 idleID=1 → 仍排队循环 idle（原行为保留）",
            a0Next2 != null && a0Next2.Animation?.Name == "AVG_Idle" && a0Next2.Loop,
            $"next={a0Next2?.Animation?.Name} loop={a0Next2?.Loop}");

        // ---------------- DoTalk SetTalkState 说话者变暗（2026-11-07 取证补齐）
        // SetTalkState @0x2860200 = isNowTalker 置位 + SetColor_2（oriColor × (talker?1:0.5)，alpha 不动）；
        // ctor @0x285fd28 只写 oriColor=白、不调 SetColor_2（0 次）→ 新装载立绘全亮，
        // ×0.5 从第一句 DoTalk 才生效；SetColor_2 对 null charSkeleton 直接 return（0x2860244→0x28602d0）。
        float SkR(CgActor x) => x.SAnim.skeleton.R;
        var aOther = a1.SAnim?.skeleton != null ? a1 : aFb;   // cb10028 无骨架时用兜底立绘对照
        Check("talk ctor 不应用变暗（首句 DoTalk 才 ×0.5）",
            MathF.Abs(SkR(a0) - 1f) < 1e-4 && MathF.Abs(a0.SAnim.skeleton.A - 1f) < 1e-4,
            $"R={SkR(a0):F3} A={a0.SAnim.skeleton.A:F3}");
        runner.actors.SetTalkState(10, false);            // actor 说话：talker = actor[0]
        Check("talk actorIdx=10 → 说话者原色、其余 ×0.5",
            MathF.Abs(SkR(a0) - 1f) < 1e-4 && a0.isNowTalker && !aOther.isNowTalker && MathF.Abs(SkR(aOther) - 0.5f) < 1e-4,
            $"a0.R={SkR(a0):F3} other.R={SkR(aOther):F3}");
        runner.actors.SetTalkState(1, false);             // 具名旁白（凯萨）→ 全员 ×0.5
        Check("talk actorIdx=1（旁白）→ 全员 ×0.5",
            MathF.Abs(SkR(a0) - 0.5f) < 1e-4 && MathF.Abs(SkR(aOther) - 0.5f) < 1e-4,
            $"a0.R={SkR(a0):F3} other.R={SkR(aOther):F3}");
        runner.actors.SetTalkState(10, true);             // CG 模式门（mIsCgMode）：整段跳过，状态保持
        Check("talk CG 模式门 → 状态不变", MathF.Abs(SkR(a0) - 0.5f) < 1e-4 && !a0.isNowTalker,
            $"a0.R={SkR(a0):F3}");
        runner.actors.SetTalkState(4, false);             // actorIdx==4 哨兵（跳转表 0xc1c0e6）→ 全员恢复原色
        Check("talk actorIdx=4 哨兵 → 全员恢复原色",
            MathF.Abs(SkR(a0) - 1f) < 1e-4 && a0.isNowTalker && aOther.isNowTalker, $"a0.R={SkR(a0):F3}");
        runner.actors.SetTalkState(1, false);             // 还原全员暗态（后续 op63 断言口径）

        // op17 CharPosScale：显示（探针原语，等价 Show()）→ 位移 + 缩放 + 阻塞
        runner.actors.ProbeShow(0);
        var r17 = (double)ex(17, new[] { 10, -2000, -200, 130, 1000, 5 });
        Check("op17 位移+缩放补间启动（pos 原值、scale/100）",
            a0.mover != null && a0.scaler != null
            && MathF.Abs(a0.mover.to.x + 2000) < 1e-3 && MathF.Abs(a0.scaler.to.x - 1.3f) < 1e-4,
            $"moverTo.x={a0.mover?.to.x:F0} scalerTo.x={a0.scaler?.to.x:F2}");
        Check("op17 next=0 → 阻塞 = 位移补间时长（b__205_0 补间完推进）", MathF.Abs((float)r17 - 1000) < 1e-3,
            $"wait={r17:F1}ms");
        s.Pump(1100);
        Check("op17 补间到位（transChar 原值坐标 + scale 1.3）",
            MathF.Abs(a0.transChar.localPosition.x + 2000) < 1e-2
            && MathF.Abs(a0.transChar.localPosition.y + 200) < 1e-2
            && MathF.Abs(a0.transChar.localScale.x - 1.3f) < 1e-3
            && a0.mover == null && a0.scaler == null,
            $"pos=({a0.transChar.localPosition.x:F0},{a0.transChar.localPosition.y:F0}) scale={a0.transChar.localScale.x:F2}");
        // nextCmdTime>0：阻塞 = max(next, 0.2)s（GoNextWait immediate:false）
        r17 = (double)ex(17, new[] { 10, 0, 0, 100, 300, 3, 80 });
        Check("op17 next=80ms 钳到 200ms（GoNextWait fmax）", MathF.Abs((float)r17 - 200) < 1e-3, $"wait={r17:F1}");
        s.Pump(250);
        r17 = (double)ex(17, new[] { 10, 500, -300, 100, 400, 1, 1500 });
        Check("op17 next=1500ms 阻塞 1500ms", MathF.Abs((float)r17 - 1500) < 1e-3, $"wait={r17:F1}");
        // 越界 actorIdx（<10 或超出 mActorCharAy）→ 静默（CheckIdxInAyRange）
        var rOob17 = ex(17, new[] { 5, 0, 0, 100, 0, 1 });
        Check("op17 越界 actorIdx 静默（返回 -1）", rOob17 is double dd && dd == -1, $"ret={rOob17}");
        var rOob17b = ex(17, new[] { 20, 0, 0, 100, 0, 1 });
        Check("op17 越界（>10+len）静默", rOob17b is double dd2 && dd2 == -1, $"ret={rOob17b}");

        // op63 ActorColor：BGR 24bit、非说话者 ×0.5（GSpineCharObj.SetColor 真值）
        ex(63, new[] { 10, 16777215 });                       // 0xFFFFFF = 白
        Check("op63 白色 ×0.5（非说话者变暗）",
            a0.SAnim.skeleton.R > 0.499f && a0.SAnim.skeleton.R < 0.501f
            && MathF.Abs(a0.SAnim.skeleton.A - 1f) < 1e-4,
            $"skelRGB=({a0.SAnim.skeleton.R:F3},{a0.SAnim.skeleton.G:F3},{a0.SAnim.skeleton.B:F3})");
        ex(63, new[] { 10, 5921371 });                        // 语料样本 0x5A5A5B
        Check("op63 BGR 样本 0x5A5A5B → R=0x5B/255×0.5",
            MathF.Abs(a0.SAnim.skeleton.R - (0x5b / 255f) * 0.5f) < 1e-4
            && MathF.Abs(a0.SAnim.skeleton.G - (0x5a / 255f) * 0.5f) < 1e-4,
            $"skelRGB=({a0.SAnim.skeleton.R:F3},{a0.SAnim.skeleton.G:F3})");
        Check("op63 setColor 缓存不衰减（原始色 ×0.5 只在应用时）",
            MathF.Abs(a0.setColor.r - 0x5b / 255f) < 1e-4,
            $"setColor.r={a0.setColor.r:F3}");
        // 越界静默
        var rOob63 = ex(63, new[] { 5, 255 });
        Check("op63 越界 actorIdx 静默", rOob63 == "ok" && alist[0].setColor.r > 0.35f && alist[0].setColor.r < 0.36f,
            $"ret={rOob63} setColor.r={alist[0].setColor.r:F3} 不变（缓存=原始色，×0.5 只在应用时）");

        // op66 ActorColorLerp：BGRA + enable 走静态色（[未取到]，占位灰）
        ex(66, new[] { 10, unchecked((int)0xFF00FF00u), 0 }); // BGRA：B=0x00 G=0xFF R=0x00 A=0xFF
        Check("op66 BGRA 解色（0xFF00FF00 → B=0x00,G=0xFF,R=0x00）",
            MathF.Abs(a0.setColor.r) < 1e-4 && MathF.Abs(a0.setColor.g - 1f) < 1e-4,
            $"setColor=({a0.setColor.r:F2},{a0.setColor.g:F2},{a0.setColor.b:F2})");
        ex(66, new[] { 10, 0, 1 });
        Check("op66 enable=true → 静态 lerp 色（占位灰 0.5）",
            MathF.Abs(a0.setColor.r - 0.5f) < 1e-4, $"setColor.r={a0.setColor.r:F2}");

        // op16 的 HideAllActor 门（docs §4.3 精确序：分支内 OpenCGMode → 0x216e630 门）。
        // 进入本段时 cg10112 = 可见（D14 重显示后无人动过 op16）。
        runner.actors.ProbeShow(0);
        Check("op16 前置：actor 已点亮", a0.visible);
        ex(16, new[] { 10112, 0, 0, 0, 0, 0, 0, 1 });      // 同 id 当前可见 → 隐藏分支（OpenCGMode(false)）
        s.Pump(100);
        Check("op16 同 id 隐藏分支不跑 HideAllActor（门关，真值如此）", a0.visible,
            $"visible={a0.visible}");
        ex(16, new[] { 0, 0, 0 });                          // 卸载（OpenCGMode(false)，门关）
        s.Pump(50);
        runner.actors.ProbeShow(0);
        ex(16, new[] { 10112, 0, 0, 0, 0, 0, 0, 1 });      // nowCgId=0 → 新装载分支（OpenCGMode(true)）
        s.Pump(100);
        Check("op16 新装载分支执行 HideAllActor（首载也隐藏，cg10282 验收项）", !a0.visible && !a0.Root.activeSelf,
            $"visible={a0.visible} active={a0.Root.activeSelf}");
        runner.actors.ProbeShow(0);
        ex(16, new[] { 10112, 0, 0, 0, 0, 0, 0, 1 });      // 同 id 可见 → 隐藏分支（CG 隐藏、actor 保持）
        s.Pump(100);
        ex(16, new[] { 10112, 0, 0, 0, 0, 0, 0, 1 });      // 同 id 当前已隐藏 → 重显示分支（OpenCGMode(true)）
        s.Pump(100);
        Check("op16 重显示分支执行 HideAllActor（门开）", !a0.visible && !a0.Root.activeSelf,
            $"visible={a0.visible} active={a0.Root.activeSelf}");

        /* 【2026-12-05】OpenCGMode @0x216E898 真值：mIsCgMode=true → SetGobjActive(mActorObj, false)，
         * 整块角色根对象关闭。CG 可见期间即使 op2/ProbeShow 把某个角色 gObj 置活也画不出来
         * （旧实现：角色照常画在 CG 上，游戏里不存在这条路径）。
         * 像素级证明：不泵帧、只切角色显隐，连抓两帧（CG 动画状态完全相同）——painted 必须相等；
         * 退出 CG 模式（op16 id=0）后同法再比，RGB 和必须变化（角色重新进画面）。 */
        var actorRootGo = runner.actors.ActorParentTransform.gameObject;
        Check("OpenCGMode(true)：角色根对象 mActorObj 关闭", runner.cgModeOpen && !actorRootGo.activeSelf,
            $"open={runner.cgModeOpen} active={actorRootGo.activeSelf}");
        runner.actors.ProbeShow(0);
        ex(17, new[] { 10, 0, 0, 100, 0, 1 });                // 瞬移回原点、scale 1.0
        s.Pump(300);
        int renInCg = 0;                                     // 只数 activeInHierarchy：
        foreach (var r in actorRootGo.GetComponentsInChildren<Renderer>(true))   // 子物体 activeSelf 可能为 true，
            if (r.gameObject.activeInHierarchy) renInCg++;   // 但父节点 inactive 时不算“画出”
        var fsShowCg = s.Stage.Capture();
        runner.actors.SetVisible(10, false);                  // actorIdx 是 10 基（InRange 内部 -10）；0 是 no-op
        var fsHideCg = s.Stage.Capture();
        runner.actors.SetVisible(10, true);
        Check("CG 模式下 op2/Show 点亮的角色不渲染（层级里 0 个活跃渲染器）",
              renInCg == 0 && a0.visible, $"activeRenderers={renInCg} visible={a0.visible}");
        Check("CG 模式下点亮角色前后像素数不变（被 mActorObj 根对象挡住）",
              fsShowCg.painted == fsHideCg.painted, $"show={fsShowCg.painted} hide={fsHideCg.painted}");
        ex(16, new[] { 0, 0, 0 });                            // 卸载 → OpenCGMode(false)：根对象重新激活
        s.Pump(100);
        Check("OpenCGMode(false)：角色根对象恢复激活（此前被点亮的角色随之出现，真值如此）",
              !runner.cgModeOpen && actorRootGo.activeSelf && a0.visible,
              $"open={runner.cgModeOpen} active={actorRootGo.activeSelf} visible={a0.visible}");

        // 渲染检查：点亮 cb10009_0 + 移到画面中央 → 有像素、无品红（CG 已卸载，非 CG 模式）
        runner.actors.SetVisible(10, true);
        ex(17, new[] { 10, 0, 0, 100, 0, 1 });                // 瞬移回原点、scale 1.0
        s.Pump(300);
        var fsA = s.Stage.Capture(withPng: true);
        File.WriteAllBytes(@"D:/Unity/exp/out/probe/probe_actor.png", fsA.png);
        runner.actors.SetVisible(10, false);                  // 同上：Capture 自带相机 Render，不需要泵帧
        var fsNoActor = s.Stage.Capture();
        runner.actors.SetVisible(0, true);
        long rgbShow = fsA.rSum + fsA.gSum + fsA.bSum, rgbHide = fsNoActor.rSum + fsNoActor.gSum + fsNoActor.bSum;
        Check("op17 渲染：退出 CG 模式后角色立绘进画面（点亮/隐藏 RGB 和不同）",
              Math.Abs(rgbShow - rgbHide) > 2000, $"show={rgbShow} hide={rgbHide}");
        Check("op17 渲染：无品红（spine 材质管线复用）", fsA.magenta == 0, $"magenta={fsA.magenta}");

        // ---------------- op2 ShowActor（docs §5.9；2026-12-05 按 DoShowActor @0x2166214 半字跳表逐块重核）
        double exWaitMs = 0;
        var r2 = (double)ex(2, new[] { 10, 1, 1 });                       // kind1 Show，posIdx=1
        Check("op2 kind1 Show：立即可见 + 真值机位（0,0）（PosMiddle，2026-11-07 取证）", a0.visible
            && MathF.Abs(a0.transChar.localPosition.x) < 1e-3
            && MathF.Abs(a0.transChar.localPosition.y) < 1e-3,
            $"visible={a0.visible} pos=({a0.transChar.localPosition.x:F0},{a0.transChar.localPosition.y:F0}) wait={r2}");
        s.Pump(350);
        Check("op2 kind1 Show：0.2s 淡入完成（skeleton.A≈1）", MathF.Abs(a0.SAnim.skeleton.A - 1f) < 0.02f,
            $"A={a0.SAnim.skeleton.A:F3}");
        ex(2, new[] { 10, 2, 1 });                                        // kind2 Hide
        Check("op2 kind2 Hide：立即隐藏", !a0.visible && !a0.Root.activeSelf);
        ex(2, new[] { 10, 3, 1, 100, 600 });                              // kind3 RtoLShow
        Check("op2 kind3 RtoLShow：从屏右起点出发", a0.visible
            && MathF.Abs(a0.transChar.localPosition.x - CgActors.OffscreenX) < 1e-3,
            $"pos.x={a0.transChar.localPosition.x:F0}");
        Check("op2 kind3 起点即不透明（Show→set_Alpha(1.0) 直设，没有 FadeAlpha 补间）",
              a0.fader == null && a0.SAnim.skeleton.A > 0.999f,
              $"fader={a0.fader != null} A={a0.SAnim.skeleton.A:F3}");
        s.Pump(300);
        Check("op2 kind3 滑入中（线性 600ms：300ms 处 x≈1000，全程不透明）",
              a0.mover != null && MathF.Abs(a0.transChar.localPosition.x - 1000f) < 40f && a0.SAnim.skeleton.A > 0.999f,
              $"pos.x={a0.transChar.localPosition.x:F1} A={a0.SAnim.skeleton.A:F3}");
        s.Pump(450);
        Check("op2 kind3 滑入到位（x→0）+ 不透明", MathF.Abs(a0.transChar.localPosition.x) < 1f
            && a0.mover == null && a0.SAnim.skeleton.A > 0.999f,
            $"pos.x={a0.transChar.localPosition.x:F1} A={a0.SAnim.skeleton.A:F3}");
        ex(2, new[] { 10, 4, 1, 100, 600 });                              // kind4 LtoRShow：起点 POS_ACTOR_HIDEL=(-2000,0)
        Check("op2 kind4 LtoRShow：从屏左起点出发且不透明",
              a0.visible && MathF.Abs(a0.transChar.localPosition.x + CgActors.OffscreenX) < 1e-3
              && a0.fader == null && a0.SAnim.skeleton.A > 0.999f,
            $"pos.x={a0.transChar.localPosition.x:F0} A={a0.SAnim.skeleton.A:F3}");
        s.Pump(700);
        Check("op2 kind4 滑入到位（x→0）", MathF.Abs(a0.transChar.localPosition.x) < 1f && a0.mover == null,
            $"pos.x={a0.transChar.localPosition.x:F1}");
        /* kind5/6：LocalMove(当前位置 → POS_ACTOR_HIDER/HIDEL=(±2000,0,0)) 后 Hide，**不改 alpha**。
         * 先把角色挪到 y=300：落点 y 必须回到 0（旧实现沿用当前 y 且叠了淡出）。 */
        ex(17, new[] { 10, 0, 300, 100, 0, 1 });
        s.Pump(50);
        Check("op2 kind5 前置：角色在 (0,300)", MathF.Abs(a0.transChar.localPosition.y - 300f) < 0.5f,
            $"pos.y={a0.transChar.localPosition.y:F1}");
        ex(2, new[] { 10, 5, 1, 100, 400 });                              // kind5 HideToR
        Check("op2 kind5 HideToR 起步：无淡出（fader 为空、alpha 保持 1）",
              a0.fader == null && a0.SAnim.skeleton.A > 0.999f && a0.mover != null,
            $"fader={a0.fader != null} A={a0.SAnim.skeleton.A:F3}");
        s.Pump(550);
        Check("op2 kind5 HideToR：滑到屏右锚点 (2000,0) 后落幕隐藏", !a0.visible
            && MathF.Abs(a0.transChar.localPosition.x - CgActors.OffscreenX) < 1f
            && MathF.Abs(a0.transChar.localPosition.y) < 1f,
            $"visible={a0.visible} pos=({a0.transChar.localPosition.x:F0},{a0.transChar.localPosition.y:F0})");
        ex(2, new[] { 10, 1, 1, 100, 0, 0, 1 });                          // kind1 isGoNext 立即回到 (0,0)
        ex(17, new[] { 10, 0, 300, 100, 0, 1 });
        s.Pump(300);
        ex(2, new[] { 10, 6, 1, 100, 400 });                              // kind6 HideToL
        Check("op2 kind6 HideToL 起步：无淡出", a0.fader == null && a0.SAnim.skeleton.A > 0.999f,
            $"fader={a0.fader != null} A={a0.SAnim.skeleton.A:F3}");
        s.Pump(550);
        Check("op2 kind6 HideToL：滑到屏左锚点 (-2000,0) 后落幕隐藏", !a0.visible
            && MathF.Abs(a0.transChar.localPosition.x + CgActors.OffscreenX) < 1f
            && MathF.Abs(a0.transChar.localPosition.y) < 1f,
            $"visible={a0.visible} pos=({a0.transChar.localPosition.x:F0},{a0.transChar.localPosition.y:F0})");
        exWaitMs = (double)ex(2, new[] { 10, 7, 1, 0, 0, 800, 0 });       // kind7 FadeIn + nextEvent=800ms
        Check("op2 kind7 nextEvent>0 → 阻塞 800ms（DelayedCall 推进）", MathF.Abs((float)exWaitMs - 800) < 1e-3,
            $"wait={exWaitMs}");
        s.Pump(900);
        exWaitMs = (double)ex(2, new[] { 10, 7, 1, 0, 0, 800, 1 });       // isGoNext=1 → 立即
        Check("op2 isGoNext=1 → 立即推进", MathF.Abs((float)exWaitMs) < 1e-3, $"wait={exWaitMs}");
        s.Pump(200);
        /* kind9 HideToD：LocalMove 到 (cur.x, cur.y − UI_HEIGHT(2688), cur.z) 后 Hide，不改 alpha；
         * actionSec<=0 的缺省时长 = 0.4s（0xBE19E4；旧实现 0.3s + 落点 -2000）。 */
        ex(17, new[] { 10, 0, 200, 100, 0, 1 });
        s.Pump(50);
        float aBefore9 = a0.SAnim.skeleton.A;   // 上一段 kind7 FadeIn 可能仍有残留；kind9 真值不改 alpha
        ex(2, new[] { 10, 9, 1, 100, 0 });                                // 缺省时长
        Check("op2 kind9 HideToD 起步：无淡出（不新建 fader、不改 alpha）",
            a0.fader == null && Mathf.Abs(a0.SAnim.skeleton.A - aBefore9) < 0.01f,
            $"fader={a0.fader != null} A={a0.SAnim.skeleton.A:F3} before={aBefore9:F3}");
        s.Pump(200);
        Check("op2 kind9 缺省 0.4s：200ms 时仍在下滑（线性半程 y≈200−1344）",
              a0.mover != null && MathF.Abs(a0.transChar.localPosition.y - (200f - CgActors.DropHeight * 0.5f)) < 40f,
            $"mover={a0.mover != null} pos.y={a0.transChar.localPosition.y:F1}");
        s.Pump(300);
        Check("op2 kind9 HideToD：滑到 cur.y−2688 并落幕", !a0.visible
            && MathF.Abs(a0.transChar.localPosition.y - (200f - CgActors.DropHeight)) < 1f,
            $"visible={a0.visible} pos.y={a0.transChar.localPosition.y:F0}");
        var rOob2 = ex(2, new[] { 99, 1, 1 });
        Check("op2 越界 actorIdx 静默（返回 -1）", rOob2 is double db9 && db9 == -1, $"ret={rOob2}");

        // ---------------- 开场 initBg/initBgm（PlayAvg 装载完成态，d__321.MoveNext @0x21afadc–0x21afc14）
        // 独立暂停会话：StartScript 同步段（装载+开场应用）跑完即停在第一条指令前，可直接断言。
        var s2 = new CgHeadlessSession { ScriptId = "10282", Lang = "sc", Speed = 1f, PausedStart = true };
        s2.Run();
        if (s2.Runner == null)
        {
            Check("initBg 开场应用", false, "session 未创建");
        }
        else
        {
            var ex2 = s2.Data.GetScriptExtra("10282");
            Check("avgdata 解析 initBg/initBgm（savg10282 = 18/7）",
                ex2 != null && ex2.initBg == 18 && ex2.initBgm == 7,
                $"initBg={ex2?.initBg} initBgm={ex2?.initBgm}");
            Check("开场 initBg 上屏（bg0018）", s2.Stage.AvgBgLoaded == "bg0018",
                $"AvgBgLoaded={s2.Stage.AvgBgLoaded}");
            Check("开场 initBgm 记账（bgm007）", s2.Audio.BgmState().id == 7,
                $"bgmId={s2.Audio.BgmState().id}");
            // op9 真图装载（playerdata/avgbg 现已 166 张全量）+ id=0 = 清空（bg0000 无图 → null）
            var t9 = s2.Runner.Exec(9, new[] { 4 });
            if (t9 is Task tt9) Spin(tt9);
            Check("op9 装载真实背景（bg0004）", s2.Stage.AvgBgLoaded == "bg0004",
                $"AvgBgLoaded={s2.Stage.AvgBgLoaded}");
            var t9z = s2.Runner.Exec(9, new[] { 0 });
            if (t9z is Task tt9z) Spin(tt9z);
            Check("op9 id=0 清空（bg0000 无图 → null）", s2.Stage.AvgBgLoaded == null,
                $"AvgBgLoaded={s2.Stage.AvgBgLoaded}");
        }

        // ---------------- op1 语音路由与快进静音
        // 真值 DoTalk @0x21652a4 / PlayVoice @0x216d654 / StopVoiceBox @0x216d2c0 / ShowCGPic @0x216e474
        Check("op1 soundID=0 不出声（全量 115818 条）",
              CgRunner.VoiceKindOf(0, false, false) == CgRunner.VoiceNone && CgRunner.VoiceKindOf(0, true, true) == CgRunner.VoiceNone,
              $"{CgRunner.VoiceKindOf(0, false, false)}/{CgRunner.VoiceKindOf(0, true, true)}");
        Check("op1 soundID=2..100000 也不出声（旧实现会误播，全量仅 10 条）",
              CgRunner.VoiceKindOf(2, true, true) == CgRunner.VoiceNone && CgRunner.VoiceKindOf(100000, true, true) == CgRunner.VoiceNone,
              $"2→{CgRunner.VoiceKindOf(2, true, true)} 100000→{CgRunner.VoiceKindOf(100000, true, true)}");
        Check("op1 soundID=1 非 CG 模式 → 2D 句语音（27134 条）",
              CgRunner.VoiceKindOf(1, false, true) == CgRunner.Voice2D, $"kind={CgRunner.VoiceKindOf(1, false, true)}");
        Check("op1 soundID=1 CG 模式且 CG 已创建 → 3D 人声、未创建 → 2D（Play3DVoice(textID, actorIdx)）",
              CgRunner.VoiceKindOf(1, true, true) == CgRunner.Voice3D && CgRunner.VoiceKindOf(1, true, false) == CgRunner.Voice2D,
              $"created→{CgRunner.VoiceKindOf(1, true, true)} not→{CgRunner.VoiceKindOf(1, true, false)}");
        /* 【2026-12-05 修正】DoTalk @0x21652a4 起：>=100001 与 ==1 走**同一道门**（mIsCgMode 且
         * mCgDic 命中 → Play3DVoice(soundID, actorIdx)），未命中/非 CG 模式 → PlayVoice(soundID) 2D
         * （非 CG 分支 cbz [0xf4] → 0x2165418 `mov w1,w20`）。旧断言"非 CG 模式不出声"是错的：
         * 2969 条里凡不在 CG 下的全被静音。 */
        Check("op1 soundID>=100001：CG 模式且 CG 已创建 → 3D；未创建/非 CG 模式 → 2D（PlayVoice(soundID)，2969 条）",
              CgRunner.VoiceKindOf(100001, true, true) == CgRunner.Voice3D
              && CgRunner.VoiceKindOf(100001, true, false) == CgRunner.Voice2D
              && CgRunner.VoiceKindOf(100001, false, true) == CgRunner.Voice2D
              && CgRunner.VoiceKindOf(100001, false, false) == CgRunner.Voice2D,
              $"mode+created→{CgRunner.VoiceKindOf(100001, true, true)} mode→{CgRunner.VoiceKindOf(100001, true, false)} "
              + $"nomode→{CgRunner.VoiceKindOf(100001, false, true)}");
        Check("op1 语音名：>=100001 → se<soundID>（2D/3D 同名），==1 → se<textID>",
              CgRunner.VoiceAssetOf(100166, "110357") == "se100166" && CgRunner.VoiceAssetOf(1, "110357") == "se110357",
              $"{CgRunner.VoiceAssetOf(100166, "110357")} / {CgRunner.VoiceAssetOf(1, "110357")}");

        // 快进期间一律不出声（真值 PlayVoice 在 mGoSpeedMode=true 时直接 return），
        // 但仍返回 manifest 时长 —— 推进门的节奏不能跟着变。
        var vAudio = new CgAudioSys(s.Data, null) { Enabled = true, SpeedMode = true, LogFn = _ => { } };
        float vd = vAudio.PlayVoice("se100166");
        Check("快进中 PlayVoice 不建音源（SpeedMode 早退）",
              vAudio.VoiceStartCount == 0 && vAudio.LiveCount == 0,
              $"start={vAudio.VoiceStartCount} live={vAudio.LiveCount}");
        Check("快进中仍返回语音时长", vd > 0f, $"dur={vd:F2}s");
        vAudio.SpeedMode = false;
        vAudio.StopVoiceBox();
        Check("StopVoiceBox 空槽时不计数", vAudio.VoiceStopCount == 0, $"stop={vAudio.VoiceStopCount}");

        // ---------------- B3（2026-11-11）op29 是"登记表"，不是循环轨
        // 真值 UI_Avg.DoSetSoundByPos @0x216bdac 只写 mSoundByPosDic（无任何 PlaySound）；
        // TPosSound.SoundID @0x2186c44 = Random.Range(idS, idE)；消费端是 CG 骨架事件
        // GSpineCGObj.OnEvent @0x2865150（posID = 事件名末段号 − 1）→ UI_Avg.OnCgEvent @0x2170674
        // → AudioSys.PlaySound_2 @0x24f6ff4（**播一次**）。旧实现把它做成"立刻开一条循环轨"，
        // 而 602 个含 op29 的剧本里有 378 个从不发 op29[posID,0,0] → "抽插循环音停不下来"（B3 主因）。
        {
            var a29 = new CgAudioSys(s2.Data, null) { Enabled = false, LogFn = _ => { } };
            a29.PlayCgEventSound(7, "probe/SE_08");
            Check("B3 未登记的事件号不出声（真值 OnCgEvent 直接 return）",
                  a29.EventSoundHit == 0 && a29.EventSoundMiss == 1,
                  $"hit={a29.EventSoundHit} miss={a29.EventSoundMiss}");

            a29.SetSoundByPos(3, 1969, 1972);
            var seen = new HashSet<int>();
            for (int i = 0; i < 600; i++) seen.Add(a29.PickSoundByPos(3));
            Check("B3 区间取号落在 [idS,idE] 且四个变体都取得到（Random.Range 含端点）",
                  seen.SetEquals(new[] { 1969, 1970, 1971, 1972 }),
                  $"seen=[{string.Join(",", seen.OrderBy(x => x))}]");

            // 边界：op29[posID, 1900, 0] → idE=0 取 idS；op29[posID, 1980, 1977] → idE<idS 取 idE。
            // （TPosSound.SoundID 还有一条 idS==0 → idE，但 op29 里 idS<1 是"删表项"，走不到，故不测。）
            a29.SetSoundByPos(5, 1900, 0);
            bool e1 = a29.PickSoundByPos(5) == 1900;
            a29.SetSoundByPos(6, 1980, 1977);
            bool e2 = a29.PickSoundByPos(6) == 1977;
            a29.SetSoundByPos(8, 1990, 1985);
            bool e3 = a29.PickSoundByPos(8) == 1985;
            Check("B3 边界语义：idE=0→idS、idE<idS→idE", e1 && e2 && e3, $"{e1}/{e2}/{e3}");

            int hitBefore = a29.EventSoundHit;
            a29.SetSoundByPos(3, 0, 0);
            a29.PlayCgEventSound(3, "probe/SE_04");
            Check("B3 op29[posID,0,0] 注销后事件静默（不再有循环/常驻音源）",
                  a29.EventSoundHit == hitBefore && a29.LiveCount == 0,
                  $"hit={a29.EventSoundHit} live={a29.LiveCount}");

            // 事件名取号：真值 StringUtil.GetIdFromName(name, 1) 取**最后一段** '_' 后 TryParse
            /* 【F5b】真值事件命中还要求 GSpineCGObj.soundPositionList[posID] 存在
             * （GSpineCGObj.OnEvent @0x28651f8 越界直接 return，根本不进 OnCgEvent）。
             * 给 a29 一个最小 rig（soundpos/SE_01+SE_02 的合成层级）让 posID=1 可命中。 */
            {
                var b3Root = new GameObject("probeB3Cg");
                var b3Sp = new GameObject("soundpos"); b3Sp.transform.SetParent(b3Root.transform, false);
                var b3Se1 = new GameObject("SE_01"); b3Se1.transform.SetParent(b3Sp.transform, false);
                var b3Se2 = new GameObject("SE_02"); b3Se2.transform.SetParent(b3Sp.transform, false);
                a29.actors = new CgActors(s2.Stage, s2.Stage.UiRoot) { LogFn = _ => { } };
                a29.actors.NowCgRoot = b3Root.transform;
                a29.SetSoundByPos(1, 1957, 1960);
                a29.PlayCgEventSound(1, "Sound/VirginaJJ_Wet/SE_02");
                Check("B3 登记后事件命中 → 走一次性 PlaySfx（不建循环轨、不留常驻音源）",
                      a29.EventSoundHit == hitBefore + 1 && a29.LiveCount == 0,
                      $"hit={a29.EventSoundHit} live={a29.LiveCount}");
                a29.actors = null;     // 摘掉 rig，后续 F5b 块用独立的音频系统
            }

            /* 【端到端 args→登记键】真值 op29 块 @0x216392c 有 `sub w1,w8,#1`：
             * 剧本 args[0] 是 1 基槽位号，posID 必须减 1 才与事件侧 GetIdFromName(...)-1 对齐。
             * 旧实现直接传 args[0]，全量语料 80.7% 的 op29 静音、17.6% 落到相邻槽位；
             * 上面那些断言只测了 SetSoundByPos 的内部自洽，所以没抓到这条。 */
            {
                /* 走真实 op 派发路径（runner.Exec(29,…) → case 29 → s2.Audio.SetSoundByPos(args[0]-1)），
                 * 用 -1 后的键查登记，验证换算而不是只看内部自洽。 */
                ex(29, new[] { 1, 1957, 1960 });                       // args[0]=1 → posID 0
                bool reg0 = runner.audio.PickSoundByPos(0) == 1957;
                bool noCross = runner.audio.PickSoundByPos(1) == 0;      // 不该登记到 1
                ex(29, new[] { 2, 1957, 1960 });                       // args[0]=2 → posID 1
                bool reg1 = runner.audio.PickSoundByPos(1) == 1957;
                Check("B3 op29 args[0] 是 1 基 → 登记键 = args[0]-1",
                      reg0 && noCross && reg1, $"pos0={reg0} noCross={noCross} pos1={reg1}");
                runner.audio.SetSoundByPos(0, 0, 0); runner.audio.SetSoundByPos(1, 0, 0);
            }

            // 数据侧：manifest 里 `se1953.wav`(4.54s 早期遗留) 与 `voice/se1953.mp3`
            // (26.958s，sound19 包里的真音效本体) 撞同一个裸名 key。索引必须显式让
            // voice/ 版赢，且时长按解析到的 rel 精确取，不能靠 manifest 插入顺序。
            string r1953 = s2.Data.ResolveSfx("se1953");
            Check("B3 音效撞键：voice/se1953.mp3 优先于根级 se1953.wav",
                  r1953 == "voice/se1953.mp3", $"rel={r1953}");
            Check("B3 时长按 rel 精确取（26.958s 本体，不是 4.54s wav）",
                  s2.Data.DurationOf(r1953) > 20f, $"dur={s2.Data.DurationOf(r1953):F2}s");
            string r1969 = s2.Data.ResolveSfx("se1969");
            Check("B3 op29 区间中段音效已随全量导出落地",
                  r1969 == "voice/se1969.mp3", $"rel={r1969}");
        }

        // ---------------- D33（docs §2.4-2）：批量清音频缓存入口 —— 真值 ClearCache/FreeALL 的对应物。
        // StopEverything 刻意保留 clipCache（剧本内复用）；批量回收走 ClearAudioCache：
        // 先整段停声（gen++ 作废在途装载），再销毁并清空 clipCache；接线在 CgRunner 换剧本/跳过两处，
        // 任意时刻最多驻留一个剧本的语音/BGM（UnloadUnusedAssets 回收不到被字段持有的 clip）。
        {
            var cAudio = new CgAudioSys(s.Data, null) { Enabled = false, LogFn = _ => { } };
            int g0 = cAudio.Generation;
            int cleared = cAudio.ClearAudioCache("probe");
            Check("D33 headless 空缓存批量清 = 安全 no-op",
                  cleared == 0 && cAudio.ClipCacheCount == 0 && cAudio.LiveCount == 0,
                  $"cleared={cleared} clips={cAudio.ClipCacheCount} live={cAudio.LiveCount}");
            Check("D33 批量清先整段停声（gen++ 作废在途）", cAudio.Generation == g0 + 1, $"{g0} → {cAudio.Generation}");
            int cleared2 = cAudio.ClearAudioCache("probe-2");
            Check("D33 重复批量清幂等", cleared2 == 0 && cAudio.Generation == g0 + 2,
                  $"cleared2={cleared2} gen={cAudio.Generation}");
        }

        // ---------------- F5b（2026-11-14）3D 空间化音频 = 游戏反汇编真值
        // 产物 work/out/disasm_spatial/（disasm_spatial.py）+ 曲线提取 dump_cg_voicepos.py：
        //   SoundBox.Awake @0x24fa53c：minDistance=0.2（rodata 0xbe1a38）、maxDistance=1.0；
        //   AudioSys.CreateSoundBox @0x24f648c：is3D fcsel → SpatialFactor 1/0 → spatialBlend；
        //   SoundBox.SetCustomRollOff @0x24fadd8：rolloffMode=Custom + SetCustomCurve(CustomRolloff)；
        //   Play3DVoice @0x216d3a0 / PlayLoopVoice @0x216bf14：挂 transVoiceAy[present].voiceTrans
        //     （Voice_XX 节点，缺节点回退 CG 根）+ SetCustomRollOff(mVoiceRollOff)；
        //   GSpineCGObj.OnEvent @0x2865150 → OnCgEvent @0x2170674 → PlaySound_2(is3D=1,
        //     soundPositionList[posID])：事件音效 3D、不设 RollOff、基数 1（SEVol 走 Se 轨）；
        //   op31 PlayLoopSound @0x216c418/0x216c4ec：GetIndependentSoundBox(AudioSys.mSoundBox)
        //     + PlaySound_3(is3D=0) → 恒 2D；闪避 FadeoutLoopVoice @0x216d8f0 只压
        //     m3DVoiceNowActorIdx 槽、UI_Avg.Update @0x21627e8 句尾复原全部（1.0/秒）。
        {
            var a3 = new CgAudioSys(s.Data, null) { Enabled = false, LogFn = _ => { } };
            var mi = typeof(CgAudioSys).GetMethod("NewSource",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var parent3d = new GameObject("probeVoiceParent").transform;

            // 1) 3D 参数与挂点（NewSource is3D 分支）
            var src3d = (AudioSource)mi.Invoke(a3, new object[] { 1f, false, CgAudioSys.Track.Voice, true, parent3d, true });
            Check("F5b spatialBlend=1（CreateSoundBox @0x24f649c fcsel → set_SpatialFactor）",
                  Mathf.Abs(src3d.spatialBlend - 1f) < 1e-5f, $"blend={src3d.spatialBlend}");
            Check("F5b minDistance=0.2（SoundBox.Awake @0x24fa5e8，rodata 0xbe1a38）",
                  Mathf.Abs(src3d.minDistance - 0.2f) < 1e-5f, $"min={src3d.minDistance}");
            Check("F5b maxDistance=1.0（SoundBox.Awake @0x24fa5fc）",
                  Mathf.Abs(src3d.maxDistance - 1f) < 1e-5f, $"max={src3d.maxDistance}");
            Check("F5c dopplerLevel=0（运镜多普勒→氦气音/提前消失的修复，见 CgAudioSys 类头 F5c）",
                  Mathf.Abs(src3d.dopplerLevel - 0f) < 1e-5f, $"doppler={src3d.dopplerLevel}");
            Check("F5b rolloffMode=Custom（SetCustomRollOff @0x24fadf4 mov w1,#2）",
                  src3d.rolloffMode == AudioRolloffMode.Custom, $"mode={src3d.rolloffMode}");
            var curve = src3d.GetCustomCurve(AudioSourceCurveType.CustomRolloff);
            Check("F5b CustomRolloff 曲线 = Voice_01 Com_HotTweenCurve.mTweenEaseCurveAy[0] 真值",
                  curve != null && curve.length == 3
                  && Mathf.Abs(curve[0].time - 0f) < 1e-5f && Mathf.Abs(curve[0].value - 1f) < 1e-5f
                  && Mathf.Abs(curve[1].time - 0.25f) < 1e-5f && Mathf.Abs(curve[1].value - 1f) < 1e-5f
                  && Mathf.Abs(curve[1].outTangent - (-1.81940758228302f)) < 1e-4f
                  && Mathf.Abs(curve[2].time - 1f) < 1e-5f && Mathf.Abs(curve[2].value - 0.5f) < 1e-5f,
                  $"keys={curve?.length} v=({curve?[0].value},{curve?[1].value},{curve?[2].value}) out1={curve?[1].outTangent}");
            Check("F5b 盒子 SetParentReset 挂 voiceTrans（@0x2593f54：换父+局部归零）",
                  src3d.transform.parent == parent3d && src3d.transform.localPosition == Vector3.zero
                  && src3d.transform.localRotation == Quaternion.identity
                  && src3d.transform.localScale == Vector3.one,
                  $"parent={src3d.transform.parent?.name} pos={src3d.transform.localPosition}");
            var src2d = (AudioSource)mi.Invoke(a3, new object[] { 1f, false, CgAudioSys.Track.Se, false, null, false });
            Check("F5b 2D 源不碰空间参数（op31/普通音效路径）",
                  Mathf.Abs(src2d.spatialBlend - 0f) < 1e-5f && src2d.rolloffMode != AudioRolloffMode.Custom,
                  $"blend={src2d.spatialBlend} mode={src2d.rolloffMode}");

            // 2) CgActors rig：Voice_XX 查找 + 缺节点回退 CG 根 + 归一/回退 0
            var rigRoot = new GameObject("probeF5bCg");
            var rigSp = new GameObject("soundpos"); rigSp.transform.SetParent(rigRoot.transform, false);
            var rigV1 = new GameObject("Voice_01"); rigV1.transform.SetParent(rigSp.transform, false);
            var rigV2 = new GameObject("Voice_02"); rigV2.transform.SetParent(rigSp.transform, false);
            var rigSe1 = new GameObject("SE_01"); rigSe1.transform.SetParent(rigSp.transform, false);
            var rigSe2 = new GameObject("SE_02"); rigSe2.transform.SetParent(rigSp.transform, false);
            var fa = new CgActors(s2.Stage, s2.Stage.UiRoot) { LogFn = _ => { } };
            fa.NowCgRoot = rigRoot.transform;             // 探针覆盖（生产走 stage.Page.Root）
            fa.NowCgActorCountFallback = 4;               // 真值 actorNum（4 > 现有 2 个 Voice 节点：
                                                          //   槽 0..3，Voice_03/04 缺节点 → 回退 CG 根）
            Check("F5b Voice_01/02 命中、Voice_03 缺节点回退 CG 根（CreateSpineCG @0x2866bf4）",
                  fa.ResolveCgVoiceTransform(0) == rigV1.transform
                  && fa.ResolveCgVoiceTransform(1) == rigV2.transform
                  && fa.ResolveCgVoiceTransform(2) == rigRoot.transform,
                  $"v0={fa.ResolveCgVoiceTransform(0)?.name} v1={fa.ResolveCgVoiceTransform(1)?.name} v2={fa.ResolveCgVoiceTransform(2)?.name}");
            Check("F5b Play3DVoice 归一 @0x216d44c（>=10→-10、<10 保持）",
                  fa.ResolveCgVoicePresent(11) == 1 && fa.ResolveCgVoicePresent(10) == 0
                  && fa.ResolveCgVoicePresent(3) == 3,
                  $"11→{fa.ResolveCgVoicePresent(11)} 10→{fa.ResolveCgVoicePresent(10)} 3→{fa.ResolveCgVoicePresent(3)}");
            Check("F5b Play3DVoice 越界回退 0 号（@0x216d4a0 CheckIdxInAyRange：15-10=5 越界→0）",
                  fa.ResolveCgVoicePresent(15) == 0, $"15→{fa.ResolveCgVoicePresent(15)}");
            Check("F5b 无 CG rig → null（调用方退回 2D）",
                  new CgActors(s2.Stage, s2.Stage.UiRoot) { LogFn = _ => { }, NowCgRoot = null }.ResolveCgVoiceTransform(0) == null,
                  "no-page → null");

            // 3) op30 逐角色槽（headless 记账路径）+ 闪避状态机
            a3.PlayLoopVoice(100166, 0);      // <10 → 0 号槽（se100166 = voice/se100166_jp.mp3 已导出）
            a3.PlayLoopVoice(100166, 11);     // 11-10=1 → 1 号槽
            a3.PlayLoopVoice(100166, 3);      // op30 归一 @0x216bfc0：<10 → 0（并入 0 号槽）
            var actors3 = new HashSet<int>(a3.LoopVoiceActors);
            Check("F5b op30 逐角色字典（mLoopVoiceBoxDic）：<10→0、>=10→-10",
                  actors3.SetEquals(new[] { 0, 1 }), $"slots=[{string.Join(",", a3.LoopVoiceActors.OrderBy(x => x))}]");
            a3.PlayLoopVoice(0, 11);          // id<100001 → 只停 1 号槽（op30 归一 <10→0：
                                              //   要寻址 1 号槽必须传 >=10，11-10=1；TryGetValue 命中才 FadeStop）
            actors3 = new HashSet<int>(a3.LoopVoiceActors);
            Check("F5b op30 id<100001 只停当前角色槽", actors3.SetEquals(new[] { 0 }),
                  $"slots=[{string.Join(",", a3.LoopVoiceActors.OrderBy(x => x))}]");
            a3.Tick(1000);                    // 起"句语音窗"（se1953 = 26.958s，窗口够长）
            float dur3 = a3.PlayVoice3D("se1953", 11);   // headless 记账：voice3DNowActor=0（无 rig→回退 0）
            Check("F5b headless PlayVoice3D 返回时长且记 m3DVoiceNowActorIdx",
                  dur3 > 20f && a3.Voice3DNowActor == 0, $"dur={dur3:F2} actor={a3.Voice3DNowActor}");
            a3.Tick(1500);                    // 窗内 0.5s：0 号槽 duck → 0.5，1 号槽（已停不存在）
            Check("F5b 闪避只压当前角色（FadeoutLoopVoice @0x216d8f0）",
                  Mathf.Abs(a3.LoopVoiceDuckOf(0) - 0.5f) < 0.06f,
                  $"duck0={a3.LoopVoiceDuckOf(0):F3}");
            a3.PlayLoopVoice(100166, 11);     // 句语音播放中给 1 号起新循环（op30 归一 <10→0，须传 11）：
                                              // 真值新盒 TargetFadeFactor=-10 满音量起
            a3.Tick(2000);
            Check("F5b 说话中新建他角色槽满音量（真值 LOCK @0x216c218）",
                  a3.LoopVoiceDuckOf(1) == 1f, $"duck1={a3.LoopVoiceDuckOf(1):F3}");
            a3.StopVoiceBox();                // 句尾
            a3.Tick(3100);
            Check("F5b 句尾复原全部（UI_Avg.Update @0x21628f0 逐盒置 1）",
                  Mathf.Abs(a3.LoopVoiceDuckOf(0) - 1f) < 1e-4f && Mathf.Abs(a3.LoopVoiceDuckOf(1) - 1f) < 1e-4f,
                  $"duck0={a3.LoopVoiceDuckOf(0):F3} duck1={a3.LoopVoiceDuckOf(1):F3}");
            a3.StopEverything();
            Check("F5b StopEverything 清全部逐角色槽（DoStop 遍历 mLoopVoiceBoxDic）",
                  a3.LoopVoiceActors.Length == 0,
                  $"slots={a3.LoopVoiceActors.Length}");

            // 4) CG 事件音效走 rig：命中 3D、越界静默（真值 OnEvent @0x28651f8 先查 soundPositionList）
            a3.actors = fa;
            a3.SetSoundByPos(0, 1957, 1960);
            int missBefore = a3.EventSoundMiss;
            a3.PlayCgEventSound(0, "SE_01");          // posID 0 → SE_01 命中
            a3.PlayCgEventSound(5, "SE_06");          // soundPositionList 只有 2 项 → 越界静默
            Check("F5b 事件音效 rig 命中 + 越界静默（不发声、不留常驻源）",
                  a3.EventSoundMiss == missBefore + 1 && a3.EventSoundHit > 0 && a3.LiveCount == 0,
                  $"miss={a3.EventSoundMiss} hit={a3.EventSoundHit} live={a3.LiveCount}");
            a3.actors = null;

            // 5) listener 跟随（AudioSys.UpdatePos @0x24f77bc：只平移 position 不写旋转）
            var followT = new GameObject("probeFfCam").transform;
            followT.position = new Vector3(3f, 4f, 5f);
            a3.ListenerFollow = followT;
            a3.Tick(4000);
            var lis = a3.CachedListener;
            Check("F5b listener 跟随 CG 相机位置（探针场景无 AudioListener 时记 no-op）",
                  lis == null || (lis.position - followT.position).magnitude < 1e-4f,
                  $"lis={lis?.position.ToString() ?? "null"}");
        }

        // ---------------- 背景节点接回相机世界（savg10301 / cg10301 黑块回归，2026-11-08 二次修）
        // 历史：第一次修（11-07）把 Background/Background (1) 全禁掉、Stage 用正交精灵另画——
        // 黑块没了，但 op22/28 相机 roll 时背景不再跟着转（游戏=一个相机渲染 spine+四边形）。
        // 二次修：节点接回 CG 相机世界，Sprites/Default + alpha_png 直通 PNG 消灭黑块的真病因
        // （无 alpha ETC1 + 回退黑材质）。四条断言互为守卫：确实存在重名节点（样本有效）、
        // censor/mosaic 仍禁用、双背景四边形启用且带直通 PNG 材质、前景/背景按 z 分队列。
        var bgMeta = s2.Data.GetPage("cg10301");
        if (bgMeta == null)
        {
            Check("cg10301 背景节点接回相机世界", false, "页面元数据缺失");
        }
        else
        {
            CgPage bgPage = null;
            try { bgPage = CgPage.Create(s2.Stage, bgMeta); }
            catch (Exception e)
            {
                Check("cg10301 背景节点接回相机世界", false, $"装载失败 {e.GetType().Name}: {e.Message}");
            }
            if (bgPage != null)
            {
                var rs = bgPage.Root.GetComponentsInChildren<Renderer>(true);
                var censorLive = rs.Where(r => r != null && r.gameObject.activeInHierarchy && r.enabled
                                && (r.gameObject.name.IndexOf("censor", StringComparison.OrdinalIgnoreCase) >= 0
                                    || r.gameObject.name.IndexOf("mosaic", StringComparison.OrdinalIgnoreCase) >= 0))
                            .Select(r => r.gameObject.name).Distinct().ToArray();
                Check("cg10301 censor/mosaic 节点全禁用", censorLive.Length == 0,
                      $"仍启用=[{string.Join(",", censorLive)}]");
                bool hasRenamed = rs.Any(r => r != null
                    && r.gameObject.name.StartsWith("Background (", StringComparison.Ordinal));
                Check("cg10301 存在重名背景节点（回归样本有效）", hasRenamed, $"found={hasRenamed}");
                var bgRends = bgPage.PageBgRenderers.Where(r => r != null).ToArray();
                var bgDesc = string.Join(",", System.Linq.Enumerable.Select(bgRends,
                    r => r.gameObject.name + ":" + r.sharedMaterial.mainTexture.name
                       + ":q" + r.sharedMaterial.renderQueue
                       + ":z" + (int)r.transform.localPosition.z));
                Check("cg10301 双背景四边形启用且带直通 PNG（相机世界）",
                    bgRends.Length == 2
                    && bgRends.All(r => r.sharedMaterial.shader.name == "Sprites/Default"
                        && r.sharedMaterial.mainTexture != null),
                    $"count={bgRends.Length} [{bgDesc}]");
                var zBg = bgRends.FirstOrDefault(r => r.transform.localPosition.z > 0);
                var zFg = bgRends.FirstOrDefault(r => r.transform.localPosition.z <= 0);
                Check("cg10301 背景/前景分层队列（z>0=2000 先于 spine，z<=0 默认按距离盖人物）",
                    zBg != null && zFg != null
                    && zBg.sharedMaterial.renderQueue == 2000
                    && zFg.sharedMaterial.renderQueue >= 3000,
                    $"bg={zBg?.sharedMaterial.renderQueue} fg={zFg?.sharedMaterial.renderQueue}");
                // 【2026-12-03 回归守卫】前景层 cgbg10301b 是双贴图（_MainTex 无 alpha、
                // 形状在 _AlphaTex）：必须用合成后的 RGBA（名字 <main>_rgba），否则把
                // 不透明深色矩形贴上去 = 夏日 露露 h1/h3「半屏黑」。
                var fgTex = zFg != null ? zFg.sharedMaterial.mainTexture as Texture2D : null;
                Check("cg10301 前景层带 alpha（_MainTex×_AlphaTex 合成，不得回退无 alpha 原图）",
                    fgTex != null && fgTex.name.EndsWith("_rgba", StringComparison.Ordinal),
                    $"fgTex={fgTex?.name ?? "null"}");
                bool spineAlive = rs.Any(r => r != null && r.gameObject.activeInHierarchy
                    && r.enabled && r.gameObject.name == "CG");
                Check("cg10301 主 spine 渲染器保留（守卫全禁假阳性）", spineAlive, $"CG active={spineAlive}");

                // —— op22 roll 带动页背景（二次修的核心行为）——
                // 同机位只转 rot、遮住 spine 只留背景四边形，背景像素必须变化。
                // 旧实现背景在正交 bgCamera 精灵上，roll 不影响它 = "角色转背景不转"（小萤 h3）。
                {
                    var cgT = bgPage.Root.transform.Find("CG");
                    var spineRends = cgT != null
                        ? cgT.GetComponentsInChildren<Renderer>(true).Where(r => r != null).ToArray()
                        : Array.Empty<Renderer>();
                    foreach (var r in spineRends) r.enabled = false;      // 只留背景四边形
                    var camfx2 = s2.Stage.camFx;
                    camfx2.CamApplyNow(0, 0, 1, 0, 60);                    // 进 rig 模式（rot=0）
                    var sumA = s2.Stage.Capture();
                    camfx2.CamSetRot(40);                                  // 只改 roll
                    var sumB = s2.Stage.Capture();
                    long dA = sumA.rSum + sumA.gSum + sumA.bSum, dB = sumB.rSum + sumB.gSum + sumB.bSum;
                    Check("op22 相机 roll 带动页背景（同机位只转 rot，背景像素必须变化）",
                        Math.Abs(dB - dA) > 1000,
                        $"RGB 和 {dA} -> {dB}（Δ{dB - dA}，spine 已隐藏，变化只能来自背景四边形）");
                    foreach (var r in spineRends) r.enabled = true;
                }
                bgPage.Destroy();
            }
        }

        // ---------------- 新增 op 状态断言（2026-11-12，不再只靠日志）
        int ai = runner.actors.list.FindIndex(x => x.Root != null && x.SAnim != null && x.SAnim.skeleton != null);
        Check("actor 样本可用于 op3/4/13/18/19/32/56", ai >= 0, $"ai={ai} count={runner.actors.list.Count}");
        if (ai >= 0)
        {
            var ac = runner.actors.list[ai];
            var sk = ac.SAnim.skeleton;
            int actorArg = ai + 10;

            // op19：演员皮肤是 Lv{id}（cb 骨架 default/Lv1/Lv2/Lv3，已用 TmpSkinProbe 取证）
            bool hasLv2 = sk.Data.FindSkin("Lv2") != null;
            ex(19, new[] { actorArg, 2 });
            Check("op19 SetCharSkin 2 → Lv2 真正换肤", hasLv2 && sk.Skin != null && sk.Skin.Name == "Lv2",
                $"hasLv2={hasLv2} skin={sk.Skin?.Name}");

            /* op18（2026-12-05 按 GSpineCharObj.PlayAni @0x2861350 / PlayIdle @0x28610A8 重核）：
             *   aniID<=9（含 0/负）→ CHAR_HIT_NAME="AVG_Hit"（受击，不循环），>9 → Act_{D2}；
             *   idleID<=9 → "AVG_Idle"（循环），>9 → Act_{D2}；playMain → idle 以 AddAnimation 排在后面。
             * 旧实现 aniID<=9 回退成 AVG_Idle，505+145 条受击指令全被播成待机。 */
            bool hasHit = sk.Data.FindAnimation("AVG_Hit") != null;
            bool hasAct11 = sk.Data.FindAnimation("Act_11") != null;
            Check("op18 骨架含 AVG_Hit（aniID<=9 的真值动画名，CHAR_HIT_NAME）", hasHit,
                $"{ac.assetName} anims={sk.Data.Animations.Count}");
            ex(18, new[] { actorArg, 1, 0 });
            string got = ac.SAnim.state.GetCurrent(0)?.Animation?.Name;
            var nextEntry = ac.SAnim.state.GetCurrent(0)?.Next;
            bool nextLoop = nextEntry != null && nextEntry.Loop;
            Check("op18 aniID=1 → 主动画 AVG_Hit（不循环）", hasHit && got == "AVG_Hit"
                && !(ac.SAnim.state.GetCurrent(0)?.Loop ?? true),
                $"got={got} loop={ac.SAnim.state.GetCurrent(0)?.Loop}");
            Check("op18 idleID=0 → 排队 AVG_Idle（循环）", nextEntry?.Animation?.Name == "AVG_Idle" && nextLoop,
                $"next={nextEntry?.Animation?.Name} loop={nextLoop}");
            ex(18, new[] { actorArg, 11, 0 });
            got = ac.SAnim.state.GetCurrent(0)?.Animation?.Name;
            Check("op18 aniID>9 → Act_XX 真正改动画", !hasAct11 || got == "Act_11", $"want={(hasAct11 ? "Act_11" : "缺 Act_11 → 保持")} got={got}");
            ex(18, new[] { actorArg, 0, 13 });
            got = ac.SAnim.state.GetCurrent(0)?.Animation?.Name;
            bool hasAct13 = sk.Data.FindAnimation("Act_13") != null;
            Check("op18 idleID>9 → Act_13 循环待机（idleID<=0 时 playMain 也走 AVG_Hit）",
                !hasAct13 || (got == "Act_13" && ac.SAnim.state.GetCurrent(0).Loop),
                $"got={got} hasAct13={hasAct13}");
            ex(18, new[] { actorArg, 0, 0 });                 // 收尾回 AVG_Idle 循环（与旧用例的起点一致）

            // op3：找出一个 Emo_XX 槽，切到它后 Slot.A 必须为 1，旧表情槽归 0
            int emoSlot = -1, emoId = -1;
            for (int i = 0; i < sk.Slots.Count; i++)
            {
                var nm = sk.Slots.Items[i].Data.Name;
                if (!nm.StartsWith("Emo_")) continue;
                int id = 0; bool okNum = int.TryParse(new string(nm.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray()), out id);
                if (okNum && id > 0) { emoSlot = i; emoId = id; break; }
            }
            if (emoSlot >= 0)
            {
                ex(3, new[] { actorArg, emoId, 1 });
                bool on = sk.Slots.Items[emoSlot].A >= 0.999f;
                int other = -1;
                for (int i = 0; i < sk.Slots.Count; i++)
                {
                    var nm = sk.Slots.Items[i].Data.Name;
                    if (i != emoSlot && nm.StartsWith("Emo_") && sk.Slots.Items[i].A < 0.001f) { other = i; break; }
                }
                Check("op3 ChangeEmo 只点亮目标 Emo 槽、旧槽归零", on && other >= 0,
                    $"emoId={emoId} slot={sk.Slots.Items[emoSlot].Data.Name} A={sk.Slots.Items[emoSlot].A:F2}");
            }
            else Check("op3 ChangeEmo", false, "骨架无 Emo_ 槽");

            // op4：找一个 Slot_XX 槽，hide/show 真正切 Slot.A
            int spSlot = -1, spId = -1;
            for (int i = 0; i < sk.Slots.Count; i++)
            {
                var nm = sk.Slots.Items[i].Data.Name;
                if (!nm.StartsWith("Slot_")) continue;
                int id = 0; bool okNum = int.TryParse(new string(nm.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray()), out id);
                if (okNum) { spSlot = i; spId = id; break; }
            }
            if (spSlot < 0)
            {
                // 当前剧本的 cb（10009/10011）没有 Slot_XX；换一个带 Slot_ 的 cb10196 取样。
                runner.actors.Load(new[] { new[] { 50196, 0 } });
                if (runner.actors.list.Count > 0 && runner.actors.list[0].SAnim != null)
                {
                    ac = runner.actors.list[0];
                    sk = ac.SAnim.skeleton;
                    actorArg = 10;
                    for (int i = 0; i < sk.Slots.Count; i++)
                    {
                        var nm = sk.Slots.Items[i].Data.Name;
                        if (!nm.StartsWith("Slot_")) continue;
                        int id = 0; bool okNum = int.TryParse(new string(nm.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray()), out id);
                        if (okNum) { spSlot = i; spId = id; break; }
                    }
                }
            }
            if (spSlot >= 0)
            {
                ex(4, new[] { actorArg, spId, 0 });
                // 【2026-12-05】SetSlot hide @0x286170C：A=0 **且 Attachment=null**（旧实现只置 A=0，
                // 动作动画的 AttachmentTimeline 会把附件装回来）
                bool hidden = sk.Slots.Items[spSlot].A < 0.001f && sk.Slots.Items[spSlot].Attachment == null;
                ex(4, new[] { actorArg, spId, 1 });
                bool shown = sk.Slots.Items[spSlot].A >= 0.999f && sk.Slots.Items[spSlot].Attachment != null;
                Check("op4 SetSpItem hide/show 真正切槽（hide 同时摘 Attachment）", hidden && shown,
                    $"slot={sk.Slots.Items[spSlot].Data.Name} hidden={hidden} shown={shown} "
                    + $"att={(sk.Slots.Items[spSlot].Attachment == null ? "null" : "set")}");
            }
            else Check("op4 SetSpItem", false, "骨架无 Slot_ 槽");

            // op32：DoCharScaleSet 实际是 transModel 的 localEulerAngles 翻转（arg>0→180）
            ac.transModel.localEulerAngles = Vector3.zero;
            ex(32, new[] { actorArg, 1, -1 });
            var e32 = ac.transModel.localEulerAngles;
            Check("op32 Flip 写 transModel euler(0,180,0)", Mathf.Abs(e32.y - 180f) < 0.5f && Mathf.Abs(e32.x) < 0.5f,
                $"euler=({e32.x:F1},{e32.y:F1},{e32.z:F1})");

            // op56：args1 经 DIV_100 后是角度；mode0 直接写 transChar Z
            ex(56, new[] { actorArg, 9000, 0, 1, 0, 0 });
            float rotZdeg = ac.transChar.localEulerAngles.z;
            Check("op56 CharRotate 9000 → 90°", Mathf.Abs(Mathf.DeltaAngle(0f, rotZdeg) - 90f) < 0.5f, $"rz={rotZdeg:F2}");
            ex(56, new[] { actorArg, 9000, 2, 1, 400, 0 });
            Check("op56 mode2 = SetLoops(-1, Restart)", ac.rotater != null && ac.rotater.loop == CgLoop.Restart,
                $"loop={ac.rotater?.loop}");
            ex(56, new[] { actorArg, 9000, 3, 1, 400, 0 });
            Check("op56 mode3 = SetLoops(-1, Yoyo)", ac.rotater != null && ac.rotater.loop == CgLoop.Yoyo,
                $"loop={ac.rotater?.loop}");
            ex(56, new[] { actorArg, 9000, 4, 1, 400, 0 });
            Check("op56 mode4 = SetLoops(-1, Incremental)", ac.rotater != null && ac.rotater.loop == CgLoop.Incr,
                $"loop={ac.rotater?.loop}");

            // op13：kind2 归位到 oriPos 再向 +100 位移；kind3/4 进入震动状态
            ex(2, new[] { actorArg, 1, 1, 100, 0, 0, 1 });
            double w13 = Convert.ToDouble(ex(13, new[] { actorArg, 2, 0, 400, 0 }));
            bool moverSet = ac.mover != null;
            for (int k = 0; k < 40; k++) s.Frame(1f / 60f);
            float dx = ac.transChar.localPosition.x - ac.oriPos.x;
            Check("op13 kind2 LocalMove 到 oriPos+100 且等待推进", moverSet && Mathf.Abs(dx - 100f) < 1f && w13 >= 190,
                $"mover={moverSet} dx={dx:F1} wait={w13:F0}ms");
            /* 【2026-12-05】kind1：先 SetToOri 回 oriPos，再补间到 (ori.x, ori.y − 100.0, ori.z)
             * （DoActorMovement @0x2169FD0 常量 0xC2C80000；旧实现 −0.045，语料 4244 条几乎原地不动）。 */
            ex(13, new[] { actorArg, 1, 0, 400, 0 });
            bool mover1 = ac.mover != null;
            Vec to1 = ac.mover?.to ?? Vec.Of(0f, 0f, 0f);
            for (int k = 0; k < 30; k++) s.Frame(1f / 60f);   // 0.5s > 400ms
            float dy1 = ac.transChar.localPosition.y - ac.oriPos.y;
            Check("op13 kind1 补间到 oriPos.y − 100（真值常量 100，旧值 0.045）",
                mover1 && Mathf.Abs(to1.y - (ac.oriPos.y - 100f)) < 1e-3 && Mathf.Abs(dy1 + 100f) < 1f,
                $"mover={mover1} to.y={to1.y:F2} ori.y={ac.oriPos.y:F2} dy={dy1:F1}");
            ex(13, new[] { actorArg, 3, 500, 300, 0 });
            Check("op13 kind3 一次性震动状态", ac.shaking && Mathf.Abs(ac.shakeRange - 5f) < 0.01f,
                $"shaking={ac.shaking} range={ac.shakeRange:F2}");
            for (int k = 0; k < 30; k++) s.Frame(1f / 60f);
            Check("op13 kind3 震动结束后回原位", !ac.shaking, $"shaking={ac.shaking}");
            ex(13, new[] { actorArg, 4, 1000, 0, 0 });
            Check("op13 kind4 SetVibrateSwitch 立即推进并进入震动", ac.shaking && runner.actors != null,
                $"shaking={ac.shaking} range={ac.shakeRange:F2}");
            ac.shaking = false;
        }

        // op12 mode20：真正写 mActorParentTrans 的 localPosition/localScale
        {
            float k = CgActors.UiK;
            Spin(fx.OpScreenEffect(new[] { 20, 100, 200, 300, 400, 200, 250, 0, 0, 0 }));
            var ap = runner.actors.ActorParentTransform;
            bool ok = ap != null
                && Mathf.Abs(ap.localPosition.x - 300f * k) < 0.5f
                && Mathf.Abs(ap.localPosition.y - 400f * k) < 0.5f
                && Mathf.Abs(ap.localScale.x - 2.5f * k) < 0.001f;
            Check("op12 mode20 MoveAndScale 写 mActorParentTrans", ok,
                ap == null ? "parent=null" : $"pos={ap.localPosition} scale={ap.localScale.x:F3} k={k:F4}");
        }

        // op6 StepJump：内存剧本，pc 必须落到目标 step；不存在则失败
        {
            var sc = new List<int[]>
            {
                new[] { 1, 1, 0 }, new[] { 2, 1, 0 }, new[] { 3, 6, 4 }, new[] { 4, 1, 0 }, new[] { 5, 1, 0 },
            };
            bool okJump = runner.ProbeStepJump(sc, 2, 4);
            bool badJump = runner.ProbeStepJump(sc, 2, 99);
            Check("op6 StepJump 跳转到目标 step", okJump, "pc→step4");
            Check("op6 StepJump 目标不存在时失败", !badJump, "step99");
        }

        // op65534（A10）：DoSceneChangeEnd(false) 只 SetAutoNextTick + mIsLock=false，不 DoAvgEvt
        // ⇒ 手动模式必须再点一次；auto 走 AutoNextMs。旧断言「不 await click」是错的。
        {
            bool oldH = runner.Headless, oldA = runner.autoMode;
            runner.Headless = false; runner.autoMode = false;
            var t = runner.ProbeCgSettingOverGate();
            int guard = 0;
            while (!t.IsCompleted && !runner.awaitingAdvance && guard++ < 600) s.Frame(1f / 60f);
            Check("op65534 手动模式停在点击门（awaitingAdvance=true）",
                !t.IsCompleted && runner.awaitingAdvance, $"done={t.IsCompleted} awaiting={runner.awaitingAdvance}");
            s.Pump(320);                       // 过 mBtnNextLock（0.3s）
            runner.Advance();
            Spin(t);
            Check("op65534 再点一次才继续", t.IsCompleted && !runner.awaitingAdvance,
                $"done={t.IsCompleted} awaiting={runner.awaitingAdvance}");
            runner.Headless = oldH; runner.autoMode = oldA;
        }

        // ---------------- 2026-12-19 新配置：无文本 CG 展示门不应用自动播放（默认 ON）
        // 真值门 = op16 args[7]<1 尾门 / op65534 门（WaitForAdvance textlessCgGate）。
        // 配置 ON + autoMode → 不建 autoTimerAt、等点击（F4=OFF 也允许点击推进）；
        // 配置 OFF → 恢复 AutoNextMs 自动推进；快进（长按）不受该配置抑制。
        {
            bool oldH = runner.Headless, oldA = runner.autoMode, oldCfg = runner.NoAutoInTextlessCg;
            bool oldClick = runner.ClickAdvancesInAuto, oldFf = runner.fastForward;
            float oldTs = Time.timeScale;
            runner.Headless = false; runner.SetFastForward(false); runner.autoMode = false;
            runner.ClickAdvancesInAuto = true;
            runner.NoAutoInTextlessCg = true;   // 默认值

            // 1) 默认 ON + auto：门停在等待态，6.6s 内不自动推进；F4=OFF 点击也推进
            runner.autoMode = true;
            runner.ResetClickLock();
            var t1 = runner.ProbeCgSettingOverGate();
            for (int k = 0; k < 300 && !runner.awaitingAdvance && !t1.IsCompleted; k++) s.Frame(1f / 60f);
            bool gate1 = runner.awaitingAdvance && runner.AwaitingTextlessCgGate && runner.AutoTimerAt < 0;
            for (int k = 0; k < 400 && !t1.IsCompleted; k++) s.Frame(1f / 60f);   // 6.6s > AutoNextMs 1.4s
            Check("无文本CG门 默认配置+auto 不武装定时器（6.6s 不自动推进）",
                gate1 && !t1.IsCompleted && runner.awaitingAdvance,
                $"gate={gate1} textless={runner.AwaitingTextlessCgGate} timer={runner.AutoTimerAt:F0} done={t1.IsCompleted}");
            runner.ClickAdvancesInAuto = false;
            runner.ResetClickLock();
            runner.Advance();
            Spin(t1);
            Check("无文本CG门 配置抑制自动时点击仍推进（不受 F4=OFF 拦截）",
                t1.IsCompleted && !runner.awaitingAdvance,
                $"done={t1.IsCompleted} awaiting={runner.awaitingAdvance} clickAdv={runner.ClickAdvancesInAuto}");
            runner.ClickAdvancesInAuto = oldClick;

            // 2) 配置 OFF + auto：恢复旧行为，AutoNextMs 到期自动推进
            runner.NoAutoInTextlessCg = false;
            runner.ResetClickLock();
            var t2 = runner.ProbeCgSettingOverGate();
            for (int k = 0; k < 300 && !runner.awaitingAdvance && !t2.IsCompleted; k++) s.Frame(1f / 60f);
            bool armed2 = runner.AutoTimerAt > 0;
            for (int k = 0; k < 180 && !t2.IsCompleted; k++) s.Frame(1f / 60f);   // 3s
            Check("无文本CG门 配置 OFF 时 auto 到期自动推进（恢复旧行为）",
                armed2 && t2.IsCompleted && !runner.awaitingAdvance,
                $"armed={armed2} done={t2.IsCompleted} awaiting={runner.awaitingAdvance}");

            // 3) 配置 ON + 快进（长按）：快进不是「自动播放」，仍自动推进
            runner.NoAutoInTextlessCg = true;
            runner.autoMode = false;
            runner.ResetClickLock();
            var t3 = runner.ProbeCgSettingOverGate();
            for (int k = 0; k < 300 && !runner.awaitingAdvance && !t3.IsCompleted; k++) s.Frame(1f / 60f);
            bool gate3 = runner.awaitingAdvance && runner.AutoTimerAt < 0;
            runner.SetFastForward(true);
            for (int k = 0; k < 180 && !t3.IsCompleted; k++) s.Frame(1f / 60f);
            Check("无文本CG门 快进仍自动推进（配置只抑制自动播放）",
                gate3 && t3.IsCompleted,
                $"gate={gate3} done={t3.IsCompleted} ff={runner.fastForward}");
            runner.SetFastForward(false);
            Time.timeScale = oldTs;
            runner.NoAutoInTextlessCg = oldCfg; runner.autoMode = oldA; runner.Headless = oldH;
            runner.ClickAdvancesInAuto = oldClick;
            if (oldFf) runner.SetFastForward(true);
            runner.ResetClickLock();
        }

        // ---------------- op7 ChangeAvg 生命周期回归（2026-11-12）
        {
            runner.SetPaused(false);   // 新剧本的 Execute 要真正跑起来才能断言 pc 推进
            var op7tA = runner.ProbeChangeAvg(51004, 1, 0);
            for (int k = 0; k < 66; k++) s.Frame(1f / 60f);   // 1.1s：正向淡出完成、新剧本已装载
            Check("op7 切换锁：新剧本过场结束前 pc==0", runner.TransitionLocked && runner.pc == 0,
                $"locked={runner.TransitionLocked} pc={runner.pc} sid={runner.scriptId} epoch={runner.ChangeAvgEpoch}");
            for (int k = 0; k < 90; k++) s.Frame(1f / 60f);   // 1.5s：反向淡入完成
            Check("op7 反向过场结束解锁并推进", !runner.TransitionLocked && op7tA.IsCompleted && runner.pc > 0,
                $"locked={runner.TransitionLocked} done={op7tA.IsCompleted} pc={runner.pc} sid={runner.scriptId}");
        }
        {
            // 反向过场中外部 StartScript：旧 OpChangeAvg 不得把剧本夺回 51004
            var op7tB = runner.ProbeChangeAvg(51004, 1, 0);
            for (int k = 0; k < 66; k++) s.Frame(1f / 60f);
            runner.StartScript("10091");
            Check("op7 外部 StartScript 同步解锁且切换剧本", !runner.TransitionLocked && runner.scriptId == "10091",
                $"locked={runner.TransitionLocked} sid={runner.scriptId}");
            for (int k = 0; k < 90; k++) s.Frame(1f / 60f);
            Check("op7 外部 StartScript 后旧反向过场不夺回剧本",
                runner.scriptId == "10091" && op7tB.IsCompleted && runner.pc > 0,
                $"sid={runner.scriptId} done={op7tB.IsCompleted} pc={runner.pc}");
        }
        {
            // 反向过场中 AbortScript：锁必须释放，旧过场不得卡死或改回剧本
            var op7tC = runner.ProbeChangeAvg(51004, 1, 0);
            for (int k = 0; k < 66; k++) s.Frame(1f / 60f);
            runner.AbortScript();
            Check("op7 AbortScript 释放切换锁并清空剧本",
                !runner.running && !runner.TransitionLocked && runner.cmds.Count == 0,
                $"running={runner.running} locked={runner.TransitionLocked} cmds={runner.cmds.Count}");
            for (int k = 0; k < 90; k++) s.Frame(1f / 60f);
            Check("op7 AbortScript 后旧过场结束不复活剧本",
                !runner.running && !runner.TransitionLocked && runner.cmds.Count == 0 && op7tC.IsCompleted,
                $"running={runner.running} locked={runner.TransitionLocked} cmds={runner.cmds.Count} done={op7tC.IsCompleted}");
        }

        // ---------------- 画幅自适应（2026-11-09，真机 1080×1920 上「全要素横向拉伸」回归）
        // 16:9 屏 / 20:9 逻辑画幅 → 左右各留 10%，画面区 864×1920 = 0.45，等比不变形。
        var vp169 = CgStage.ComputeViewport(720, 1600, 1080, 1920);
        Check("fit-16-9-x", Mathf.Abs(vp169.x - 0.1f) < 1e-4f, vp169.ToString());
        Check("fit-16-9-w", Mathf.Abs(vp169.width - 0.8f) < 1e-4f, vp169.ToString());
        Check("fit-16-9-h", Mathf.Abs(vp169.height - 1f) < 1e-4f, vp169.ToString());
        var vpExact = CgStage.ComputeViewport(720, 1600, 1080, 2400);   // 恰为 20:9 → 满屏
        Check("fit-20-9-full", Mathf.Approximately(vpExact.width, 1f) && Mathf.Approximately(vpExact.height, 1f), vpExact.ToString());
        var vp219 = CgStage.ComputeViewport(720, 1600, 1080, 2520);     // 21:9 设备 → 上下留边
        Check("fit-21-9-bars", vp219.height < 1f && vp219.y > 0f, vp219.ToString());

        // 4 档画幅 × 5 种屏幕：画面区像素宽高比必须恒等于逻辑画幅比（不拉伸的充要条件）
        int fitCases = 0, fitBad = 0;
        foreach (var vwvh in new[] { (720, 1600), (720, 1680), (720, 1440), (720, 1360) })
            foreach (var swsh in new[] { (1080, 1920), (1080, 2400), (1080, 2520), (1440, 3200), (1200, 1600) })
            {
                var r = CgStage.ComputeViewport(vwvh.Item1, vwvh.Item2, swsh.Item1, swsh.Item2);
                float pxW = r.width * swsh.Item1, pxH = r.height * swsh.Item2;
                bool ok = Mathf.Abs(pxW / pxH - (float)vwvh.Item1 / vwvh.Item2) < 1e-3f
                       && r.x >= -1e-5f && r.y >= -1e-5f
                       && r.x + r.width <= 1f + 1e-5f && r.y + r.height <= 1f + 1e-5f;
                fitCases++; if (!ok) fitBad++;
            }
        Check("fit-ratio-all-cases", fitBad == 0, $"{fitCases} 组，失败 {fitBad}");

        // 相机落地：三台相机 rect 一致、aspect 全部钉成逻辑画幅比、黑底相机启用
        s.Stage.ScreenFit = true;
        s.Stage.ApplyScreenFit(1080, 1920);
        var cams = new[] { s.Stage.bgCamera, s.Stage.cgCamera, s.Stage.uiCamera };
        bool rectOk = cams.All(c => Mathf.Abs(c.rect.x - 0.1f) < 1e-4f && Mathf.Abs(c.rect.width - 0.8f) < 1e-4f);
        bool aspectOk = cams.All(c => Mathf.Abs(c.aspect - 720f / 1600f) < 1e-4f);
        var clear = System.Array.Find(Camera.allCameras, c => c.name == "FitClearCamera");
        Check("fit-cameras-rect-aspect", rectOk && aspectOk,
              string.Join(" | ", cams.Select(c => $"{c.name} rect={c.rect} aspect={c.aspect:F4}")));
        Check("fit-clear-camera", clear != null && clear.enabled && Mathf.Approximately(clear.rect.width, 1f),
              clear == null ? "missing" : $"enabled={clear.enabled} rect={clear.rect}");
        // 设备上按 S 抓帧走 RT：应临时占满 RT，抓完把 letterbox 的 rect/aspect 还原
        s.Stage.Capture(withPng: false);
        Check("fit-capture-restore",
              cams.All(c => Mathf.Abs(c.rect.x - 0.1f) < 1e-4f && Mathf.Abs(c.aspect - 0.45f) < 1e-4f),
              string.Join(" | ", cams.Select(c => $"{c.name} rect={c.rect} aspect={c.aspect:F4}")));
        s.Stage.ScreenFit = false;
        s.Stage.ApplyScreenFit(1080, 1920);       // 还原全屏，避免污染同进程后续用例
        s.Stage.cgCamera.ResetAspect();

        // ---------------- 【2026-12-05】SpecialPic / op31 layer / op11 基数 / 字面 \n
        /* op8 资源：playerdata/specialpic/item63001.png（导出器产物）。Direct 模式只定位不走补间；
         * 这里验证“贴图真载入 + SetNativeSize + 位置/缩放/旋转指令落到同一图层”。 */
        ex(8, new[] { 63001, 0, 0, 1, 0, 0, 100, 300 });
        var sp = fx.specialPic;
        Check("op8 SpecialPic 载入 item63001（RawImage + 原生尺寸）",
              sp.PicID == 63001 && sp.HasTexture && sp.TexPath != null && sp.TexPath.Contains("item63001")
              && sp.Rt.sizeDelta.x > 1f && sp.Rt.sizeDelta.y > 1f,
              $"pic={sp.PicID} tex={sp.TexPath} size={sp.Rt.sizeDelta}");
        Check("op8 Direct 位置 (0,0) / scale 1 / alpha 1",
              Mathf.Abs(sp.AnchoredPos.x) < 0.01f && Mathf.Abs(sp.AnchoredPos.y) < 0.01f
              && Mathf.Abs(sp.LocalScale.x - 1f) < 0.01f && sp.Alpha > 0.999f,
              $"pos={sp.AnchoredPos} scale={sp.LocalScale} a={sp.Alpha:F2}");
        ex(57, new[] { 100, 50, 0, 0, 1, 0 });                  // x/100=1, y/100=0.5, mode0
        Check("op57 SpecialPicPos mode0 直设 (1,0.5)",
              Mathf.Abs(sp.AnchoredPos.x - 1f) < 0.01f && Mathf.Abs(sp.AnchoredPos.y - 0.5f) < 0.01f,
              $"pos={sp.AnchoredPos}");
        ex(58, new[] { 1, 0, 0, 0 });                           // kind1 UpAndDown，moveTime=0
        Check("op58 SpecialPicMovement kind1 → y−100（参数 next 用 args[3]，不是 args[3] 当毫秒）",
              Mathf.Abs(sp.AnchoredPos.y - (0.5f - CgSpecialPic.MoveDelta)) < 0.01f,
              $"pos={sp.AnchoredPos}");
        ex(59, new[] { 9000, 0, 1, 0, 0 });                     // angle 90°, mode0
        Check("op59 SpecialPicRotate mode0 直设 Z=90°", Mathf.Abs(Mathf.DeltaAngle(sp.AngleZ, 90f)) < 0.1f,
              $"angle={sp.AngleZ:F1}");
        ex(60, new[] { 50, 0, 0, 1, 0 });                       // scale 0.5
        Check("op60 SpecialPicScale mode0 直设 0.5", Mathf.Abs(sp.LocalScale.x - 0.5f) < 0.01f,
              $"scale={sp.LocalScale}");
        fx.specialPic.Reset();
        Check("SpecialPic Reset 清图层（贴图摘除、disabled）", !sp.HasTexture && !sp.Img.enabled,
              $"tex={sp.TexName} enabled={sp.Img.enabled}");

        ex(11, new[] { 133 });
        Check("op11 音效基数 = 1.0（SoundBox.PlaySound 复位 1.0，旧实现 0.8）",
              Mathf.Abs(s.Audio.LastSfxVolume - 1f) < 1e-4f, $"vol={s.Audio.LastSfxVolume}");
        ex(31, new[] { 1953, 1 });
        Check("op31 layer=1 建独立槽（旧实现 layer 被丢弃）",
              Array.IndexOf(s.Audio.LoopSoundKeys(), "se:1") >= 0,
              string.Join(",", s.Audio.LoopSoundKeys()));
        ex(31, new[] { 0, 1 });
        Check("op31 layer=1 stop 只关该层", Array.IndexOf(s.Audio.LoopSoundKeys(), "se:1") < 0,
              string.Join(",", s.Audio.LoopSoundKeys()));
        ex(31, new[] { 1953, 0 });
        ex(31, new[] { 0, 0 });
        Check("CgText 字面反斜杠+n → 换行（ChkEolSymbol @0x234C19C）",
              CgText.StripTags("a\\nb") == "a\nb", "a\\nb");
        Check("op1 args[5]=waitTick 优先于 max(1400, 语音+300)",
              Mathf.Abs((float)CgRunner.AutoWaitMsOf(new[] { 10, 0, 1, 0, 0, 800 }, 5.0) - 800f) < 1e-3f,
              $"{CgRunner.AutoWaitMsOf(new[] { 10, 0, 1, 0, 0, 800 }, 5.0)}");

        // ---------------- A3 多页文本（GConst.TALK_PAGE_SPLIT / GetPageText）
        {
            Check("A3 TALK_PAGE_SPLIT 常量 = '<p/>'（字面量不可静态取，语料推定）",
                CgText.TalkPageSplit == "<p/>", CgText.TalkPageSplit);
            var pg = CgText.SplitPages("a<p/>b<p/><p/>c");
            Check("A3 GetPageText 等价 Split(RemoveEmptyEntries)",
                pg.Length == 3 && pg[0] == "a" && pg[1] == "b" && pg[2] == "c",
                string.Join("|", pg));
            Check("A3 单页文本不拆分", CgText.SplitPages("abc").Length == 1);

            // 实剧本句 sc 51042 含 <p/>（2 页）。手动模式逐页点击驱动。
            const string twoPage = "51042";
            var pages = CgText.SplitPages(s.Data.GetText(twoPage) ?? "");
            bool oldH = runner.Headless, oldA = runner.autoMode;
            runner.Headless = false; runner.autoMode = false;
            runner.ResetClickLock();
            var lineT = (Task)ex(1, new[] { 0, 0, 51042, 0, 0, 0 });
            int guard = 0;
            while (!runner.awaitingAdvance && !lineT.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            Check("A3 多页句第一页显示并等待（页数=2）",
                runner.awaitingAdvance && runner.LastPageCount == 2 && runner.LastPageShown == 0
                && runner.Dialog.BodyText.text == CgText.StripTags(pages[0]),
                $"awaiting={runner.awaitingAdvance} n={runner.LastPageCount} idx={runner.LastPageShown}");
            runner.Advance();                         // 第一次点击：翻页（同时置 0.3s 锁）
            runner.Advance();                         // 打字中再点 = 补全（真值打字分支优先于锁）
            guard = 0;
            while (!runner.awaitingAdvance && !lineT.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            Check("A3 点击只翻到第二页（本句未结束）",
                !lineT.IsCompleted && runner.LastPageShown == 1 && runner.LastPageCount == 2
                && runner.Dialog.BodyText.text == CgText.StripTags(pages[1]),
                $"done={lineT.IsCompleted} idx={runner.LastPageShown} text={runner.Dialog.BodyText.text}");
            Check("A8 点击后置 0.3s 连点锁（mBtnNextLock）",
                runner.ButtonLockRemainingMs > 0 && runner.ButtonLockRemainingMs <= 300,
                $"lock={runner.ButtonLockRemainingMs:F0}ms");
            // A8：0.3s 连点锁 —— 打字已补全、锁未过期时点击丢弃
            runner.Advance();
            s.Pump(2);
            Check("A8 mBtnNextLock 0.3s 内连点被丢弃", !lineT.IsCompleted && runner.awaitingAdvance,
                $"done={lineT.IsCompleted} lock={runner.ButtonLockRemainingMs:F0}ms");
            s.Pump(320);
            runner.Advance();                         // 锁过期：末页点击 → 本句结束
            Spin(lineT);
            Check("A3 末页点击后本句结束", lineT.IsCompleted && !runner.awaitingAdvance,
                $"done={lineT.IsCompleted} awaiting={runner.awaitingAdvance}");
            runner.Headless = oldH; runner.autoMode = oldA;
        }

        // ---------------- A5 op1 args[6] 文字色（GetColorFromBGR）/ A6 气泡态
        {
            bool oldH = runner.Headless, oldA = runner.autoMode;
            runner.Headless = false; runner.autoMode = false;
            /* SetTalkBallon 的与门读 mLogDataList.Count > 1 —— 先跑两句单页把日志数抬到 2，
             * 否则"多页+balKind=1"这句在真值里本来也不会触发（首句无历史）。 */
            for (int k = 0; k < 2; k++)
            {
                runner.ResetClickLock();
                var warm = (Task)ex(1, new[] { 0, 0, 1, 0, 0, 0 });
                int wg = 0;
                while (!runner.awaitingAdvance && !warm.IsCompleted && wg++ < 600) s.Frame(1f / 60f);
                s.Pump(320); runner.ResetClickLock(); runner.Advance();
                Spin(warm);
            }
            runner.ResetClickLock();
            var t1 = (Task)ex(1, new[] { 0, 1, 51042, 0, 0, 0, 0x0000FF });   // BGR：R 在低字节 → 红
            int guard = 0;
            while (!runner.awaitingAdvance && !t1.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            var cA5a = runner.Dialog.BodyText.color;
            Check("A5 op1 args[6] 文字色（BGR 低字节=R）",
                cA5a.r > 0.99f && cA5a.g < 0.01f && cA5a.b < 0.01f, $"#{ColorUtility.ToHtmlStringRGB(cA5a)}");
            // A6：多页 + balKind=1 + 日志数>1 → 气泡态（本句 balKind=1；日志此前已有）
            Check("A6 多页 + balKind=1 + 已有日志 → BalloonActive",
                runner.LastPageCount == 2 && runner.Dialog.BalloonActive,
                $"n={runner.LastPageCount} balloon={runner.Dialog.BalloonActive}");
            // 走完这一句：翻页 → 末页
            s.Pump(320); runner.ResetClickLock(); runner.Advance();
            guard = 0;
            while (!runner.awaitingAdvance && !t1.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            s.Pump(320); runner.ResetClickLock(); runner.Advance();
            Spin(t1);
            var t2 = (Task)ex(1, new[] { 0, 0, 1, 0, 0, 0 });                 // 单页，无 args[6] → 默认白
            guard = 0;
            while (!runner.awaitingAdvance && !t2.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            var cA5b = runner.Dialog.BodyText.color;
            Check("A5 无 args[6] 回默认白（mTalkTextOriColor 路径）",
                cA5b.r > 0.99f && cA5b.g > 0.99f && cA5b.b > 0.99f, $"#{ColorUtility.ToHtmlStringRGB(cA5b)}");
            Check("A6 单页文本不触发气泡（pages>1 与门）",
                runner.LastPageCount == 1 && !runner.Dialog.BalloonActive,
                $"n={runner.LastPageCount} balloon={runner.Dialog.BalloonActive}");
            s.Pump(320); runner.ResetClickLock(); runner.Advance();
            Spin(t2);
            // balKind=0（旁白/普通）也不触发
            var t3 = (Task)ex(1, new[] { 0, 0, 51042, 0, 0, 0 });
            guard = 0;
            while (!runner.awaitingAdvance && !t3.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            Check("A6 balKind=0 不触发气泡（kind∈{1,2} 与门）", !runner.Dialog.BalloonActive,
                $"balloon={runner.Dialog.BalloonActive}");
            s.Pump(320); runner.ResetClickLock(); runner.Advance();
            guard = 0;
            while (!runner.awaitingAdvance && !t3.IsCompleted && guard++ < 600) s.Frame(1f / 60f);
            s.Pump(320); runner.ResetClickLock(); runner.Advance();
            Spin(t3);
            runner.Headless = oldH; runner.autoMode = oldA;
        }

        // ---------------- A8 get_CanNextClick：GEffect.IsEffing 期间不允许推进
        {
            bool oldH = runner.Headless;
            runner.Headless = false;
            var fadeT = fx.FadeEffect(Color.black, 150, true);
            s.Pump(40);
            bool busy = fx.AnyEffectBusy;
            bool can = runner.DebugCanNextClick;
            Spin(fadeT);
            Check("A8 GEffect.IsEffing 期间 CanNextClick=false",
                busy && !can, $"busy={busy} can={can}");
            Check("A8 特效结束后 CanNextClick=true", !fx.AnyEffectBusy && runner.DebugCanNextClick,
                $"busy={fx.AnyEffectBusy} can={runner.DebugCanNextClick}");
            fx.ResetOverlays();
            runner.Headless = oldH;
        }

        // ---------------- A18 zerowait + auto：autoMs<=0 也必须推进（旧实现永不推进）
        {
            bool oldH = runner.Headless, oldA = runner.autoMode, oldZ = CgDebugTweaks.ZeroWait;
            runner.Headless = false; runner.autoMode = true; CgDebugTweaks.ZeroWait = true;
            runner.ResetClickLock();
            var t = (Task)ex(1, new[] { 0, 0, 51042, 0, 0, 0 });   // 2 页：auto 要在两页都到期
            /* 不点任何一次；auto（zerowait）应在打字结束后逐页推进直到本句结束。
             * 旧实现 WaitForAdvance 只在 autoMs>0 时建 autoTimerAt → autoMs=0 时永不推进，
             * 这里会一直卡住，Task 不会完成。 */
            for (int k = 0; k < 300 && !t.IsCompleted; k++) s.Frame(1f / 60f);
            Check("A18 zerowait+auto 不点击也逐页走完（autoTimerAt 到期立即推进）",
                t.IsCompleted && runner.LastPageShown == 1,
                $"done={t.IsCompleted} page={runner.LastPageShown} at={runner.AutoTimerAt:F0}");
            CgDebugTweaks.ZeroWait = oldZ; runner.Headless = oldH; runner.autoMode = oldA;
            fx.ResetOverlays();
        }

        // ---------------- A15 op61：下一条不是 op61 → mBulletScreenDelaySec 归零
        {
            string raw2 = CgText.StripTags(s.Data.GetText("51042") ?? "");
            // 下一条是 op1（非 61）→ AddBullet 累积后清零（pc 已指向下一条 = cmds[2] 不存在）
            runner.cmds = new List<int[]> { new[] { 1, 1, 0 }, new[] { 2, 61, 51042, 0, 0, 0, 0xffffff, 0, 0 } };
            runner.pc = 2;
            fx.bulletDelay = 0.5;
            ex(61, new[] { 51042, 0, 0, 0, 0xffffff, 500, 0 });
            double dNextNot61 = fx.bulletDelay;
            // 下一条是 op61 → 保留累积（+500ms）
            runner.cmds = new List<int[]>
            {
                new[] { 1, 61, 51042, 0, 0, 0, 0xffffff, 0, 0 },
                new[] { 2, 61, 51042, 0, 0, 0, 0xffffff, 0, 0 },
            };
            runner.pc = 1;
            fx.bulletDelay = 0;
            ex(61, new[] { 51042, 0, 0, 0, 0xffffff, 500, 0 });
            double d3 = fx.bulletDelay;
            Check("A15 op61 下一条非 61 → 延迟归零（下一条 61 时保留）",
                dNextNot61 == 0 && Math.Abs(d3 - 0.5) < 1e-6,
                $"nextNot61={dNextNot61} next61={d3} textLen={raw2.Length}");
            fx.bulletDelay = 0;
            runner.cmds = new List<int[]>();
            runner.pc = 0;
        }

        // ---------------- R14 op23 mixDuration Round(…,2) / R15 声音点上限 10
        {
            var page = s.Stage.Page;
            if (page == null)
            {
                var open = runner.ProbeOpen("10111", "cg10111");
                Spin(open);
                page = s.Stage.Page;
            }
            if (page != null)
            {
                page.PlayAct(new[] { 1, 100, 0, 0, 0, 0, 123, 0 });
                Check("R14 op23 mixDuration = Round(raw*0.01,2)", Mathf.Abs(page.LastActMixDuration - 1.23f) < 1e-4f,
                    $"{page.LastActMixDuration}");
                Check("R15 声音点计数不超过 10", page.SoundPosCount <= 10, $"{page.SoundPosCount}");
            }
            else Check("R14/R15 需要有页面（跳过）", false, "Page=null");
        }

        // op65535 FadeDoStop：1s 淡出后 EndKind=fade-do-stop（放在最后，终止本剧本状态）。
        // 此前 op7 AbortScript 用例可能已把 EndKind 置成 "skipped"，所以中途只断言“还不是
        // fade-do-stop”，不要求 null。
        ex(65535, new int[0]);
        s.Pump(500);
        Check("op65535 FadeDoStop 淡出中（未立即结束）",
              s.Runner.EndKind != "fade-do-stop" && fx.FadeAlpha > 0.05f,
              $"end={s.Runner.EndKind} a={fx.FadeAlpha:F2}");
        s.Pump(700);
        Check("op65535 FadeDoStop 1s 后终止", s.Runner.EndKind == "fade-do-stop",
              $"end={s.Runner.EndKind} a={fx.FadeAlpha:F2}");

        // ---------------- 汇总
        Debug.Log($"[PROBE-SUMMARY] pass={Pass.Count} fail={Fail.Count}");
        if (Fail.Count > 0) Debug.Log("[PROBE-FAILS] " + string.Join(" | ", Fail));

        string dumpPath = GetArg("--dump");
        if (dumpPath != null)
        {
            var o = new Dictionary<string, object>
            {
                ["pass"] = Pass, ["fail"] = Fail,
                ["passCount"] = Pass.Count, ["failCount"] = Fail.Count,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dumpPath)));
            File.WriteAllText(dumpPath,
                Newtonsoft.Json.JsonConvert.SerializeObject(o, Newtonsoft.Json.Formatting.Indented),
                new System.Text.UTF8Encoding(false));
        }
        EditorApplication.Exit(Fail.Count == 0 ? 0 : 1);
    }

    static bool Near255(float v) => MathF.Abs(v - 255) < 0.5f;

    static void Spin(Task t)
    {
        // 内联推进模拟时间直到该 async 调用完成（OpScreenEffect / ShowPage 等的等待都走模拟时钟）
        const float dt = 1f / 60f;
        int guard = 0;
        while (!t.IsCompleted && guard++ < 60 * 60 * 10) s.Frame(dt);
    }

    static string GetArg(string name)
    {
        var all = Environment.GetCommandLineArgs();
        int idx = Array.IndexOf(all, "--");
        if (idx < 0) return null;
        for (int i = idx + 1; i < all.Length - 1; i++)
            if (all[i] == name) return all[i + 1];
        return null;
    }
}
