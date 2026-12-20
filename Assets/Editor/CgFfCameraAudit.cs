// 快进一致性体检（edit-mode）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgFfCameraAudit.Run -logFile out/ff_audit.log -- --scripts 10091,10282,...
// 口径：同一剧本分别按「正常自动播放」与「快进」跑完，逐条指令记录状态，最后比对。
// 不变式来自真值 set_GoSpeedMode @0x21622EC（Time.timeScale=10 + 强制 auto + 退出还原）：
// 快进只是把整条时间轴等比压缩，所以除了"更快"，什么都不该变。
//   1) 镜头：快进不得新增"到不了目标值"的镜头指令；
//   2) 结束时各子系统的"还在动"集合必须与正常完全一致（相机补间/震动/运动视差、
//      op12 色带·淡化·闪光、op33 遮罩、op61 弹幕、op23 倍速、op2/17 角色补间、op51-55 粒子）；
//   3) 结构项一致：opCounts、指令序列、页面/动画/皮肤、op25 硬关集合、endKind；
//   4) 打字机不得被截断（最后一句正文长度 = 原文长度）；
//   5) 推进门确实被压缩（整段模拟时长显著变短）；退出快进 auto 还原。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgFfCameraAudit
{
    class Row
    {
        public int pc, op;
        public float x, y, z, rot, fov;
        public bool camTween;
        public double simMs;
    }

    class Snap
    {
        public string residue = "";
        public string page, anim, skin, endKind;
        public int hardHidden, cmds, lastTextLen, expectedTextLen;
        public double simMs;
        public Dictionary<string, int> busy = new Dictionary<string, int>();
    }

    class Pass
    {
        public List<Row> rows = new List<Row>();
        /* 帧级相机采样（2026-12-05）：只在 camFx.AnyTween 时记录。op 边界采样对 yoyo 补间的
         * 折返点（target 只在 t=dur 一瞬间精确出现）分辨率不足：正常速度 33ms/帧能碰巧采到，
         * 快进 333ms/帧就采不到 → 误报"快进独有的未走到"。这里补上补间期间的真实轨迹。 */
        public List<Row> frames = new List<Row>();
        public Snap snap = new Snap();
        public Dictionary<int, int> opCounts = new Dictionary<int, int>();
        public bool autoBeforeFf, autoDuringFf, autoAfterExit;
    }

    static readonly Regex CmdLine = new Regex(@"^#(\d+) op(\d+)\(");
    static readonly Dictionary<string, Dictionary<int, int[]>> CmdCache = new Dictionary<string, Dictionary<int, int[]>>();

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        string scripts = "10091,10282,11302,11761,12021,12071,11961,11912";
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--scripts") scripts = args[i + 1];

        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[ff-audit] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        foreach (var sid in scripts.Split(','))
        {
            if (string.IsNullOrEmpty(sid)) continue;
            var n = Measure(sid, false);
            var f = Measure(sid, true);

            var missN = Unreached(sid, n.rows, n.frames);
            var missF = Unreached(sid, f.rows, f.frames);
            var ffOnly = missF.Except(missN).ToList();
            Check($"savg{sid}-cam-miss-no-worse", ffOnly.Count == 0,
                  $"正常未走到={missN.Count} 快进未走到={missF.Count} 快进独有=[{string.Join(",", ffOnly)}]");

            Check($"savg{sid}-residue-same", n.snap.residue == f.snap.residue,
                  $"正常=[{n.snap.residue}] 快进=[{f.snap.residue}]");
            Check($"savg{sid}-opcounts-same", DiffOps(n.opCounts, f.opCounts) == "",
                  DiffOps(n.opCounts, f.opCounts));
            Check($"savg{sid}-cmd-seq-same", n.rows.Select(r => r.pc).SequenceEqual(f.rows.Select(r => r.pc)),
                  $"条数 正常={n.rows.Count} 快进={f.rows.Count}");
            Check($"savg{sid}-structure-same",
                  n.snap.page == f.snap.page && n.snap.anim == f.snap.anim && n.snap.skin == f.snap.skin
                  && n.snap.hardHidden == f.snap.hardHidden && n.snap.endKind == f.snap.endKind,
                  $"正常 page={n.snap.page} anim={n.snap.anim} skin={n.snap.skin} hard={n.snap.hardHidden} end={n.snap.endKind}"
                  + $" | 快进 page={f.snap.page} anim={f.snap.anim} skin={f.snap.skin} hard={f.snap.hardHidden} end={f.snap.endKind}");
            Check($"savg{sid}-last-line-complete",
                  n.snap.lastTextLen == n.snap.expectedTextLen && f.snap.lastTextLen == n.snap.expectedTextLen,
                  $"最后一句原文 {n.snap.expectedTextLen} 字，正常记录 {n.snap.lastTextLen}，快进记录 {f.snap.lastTextLen}");
            Check($"savg{sid}-gate-compressed", f.snap.simMs < n.snap.simMs * 0.85,
                  $"整段模拟 {n.snap.simMs / 1000:F1}s → {f.snap.simMs / 1000:F1}s（真实时间再 ÷{CgRunner.FfTimeScale:F0}）");
            Check($"savg{sid}-auto-restored", f.autoDuringFf && f.autoAfterExit == f.autoBeforeFf,
                  $"进入前 auto={f.autoBeforeFf} 快进中={f.autoDuringFf} 退出后={f.autoAfterExit}");
            result[$"savg{sid}-busy"] = new { normal = n.snap.busy, fastForward = f.snap.busy };
        }

        result["result"] = fails.Count == 0 ? "PASS" : "FAIL";
        result["fails"] = fails;
        string outPath = "D:/Unity/exp/out/ff_audit.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[ff-audit] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }

    static Pass Measure(string sid, bool fastForward)
    {
        CgCameraFx.ClockMs = 0;
        var camFx = new CgCameraFx();
        var data = new CgData();
        data.LoadManifest();
        data.LoadText("sc");
        var font = CgPlayerBootstrap.LoadUiFont();
        var stage = new CgStage(data, camFx);
        stage.LogFn = s => { };
        var fx = new CgEffects(stage, camFx, font) { LogFn = s => { } };
        var audio = new CgAudioSys(data, null) { LogFn = s => { }, Enabled = false };
        var runner = new CgRunner(data, stage, camFx, fx, audio, font) { Headless = false, SpeedK = 1f };
        var p = new Pass();
        runner.LogFn = s =>
        {
            runner.Log(s);
            var m = CmdLine.Match(s);
            if (!m.Success) return;
            int op = int.Parse(m.Groups[2].Value);
            p.opCounts[op] = p.opCounts.TryGetValue(op, out int c) ? c + 1 : 1;
            p.rows.Add(new Row
            {
                pc = int.Parse(m.Groups[1].Value) + 1,
                op = op,
                x = camFx.st.x, y = camFx.st.y, z = camFx.st.z, rot = camFx.st.rot, fov = camFx.st.fov,
                camTween = camFx.AnyTween,
                simMs = CgCameraFx.ClockMs,
            });
        };
        runner.particles.ManualSim = true;
        runner.actors.ManualSim = true;
        /* 基线 = 自动播放（对白按语音时长推进）；新配置「无文本 CG 展示门不自动播放」默认 ON
         * 会让自动播放停在 op16 args[7]<1 / op65534 门等点击（无人值守审计会卡住），
         * 这里显式关闭以保持「普通自动 vs 快进」同一连续时间轴的对照口径。 */
        runner.NoAutoInTextlessCg = false;
        runner.ToggleAuto();                       // 基线 = 自动播放（对白按语音时长推进）
        runner.StartScript(sid, true);
        p.autoBeforeFf = runner.autoMode;
        if (fastForward) runner.SetFastForward(true);   // StartScript 会退出快进，必须起播之后再开

        // 批处理没有 PlayerLoop，Time.timeScale 驱动不了任何东西：按真值口径把每帧推进量
        // 整体乘倍率，等价于 Play 模式下 Time.deltaTime 自己变成 10×。
        float scale = fastForward ? CgRunner.FfTimeScale : 1f;
        double clock = 0;
        const float dt = 1f / 30f;
        for (int frame = 0; frame < 400000 && runner.EndKind == null; frame++)
        {
            clock += dt * 1000.0 * scale;
            CgCameraFx.ClockMs = clock;
            bool dirty = camFx.UpdateCamera(clock) | camFx.UpdateMotion(clock)
                       | camFx.UpdateVibrate(clock, dt * scale) | camFx.UpdateScreenShake(clock);
            if (dirty) camFx.ApplyTransform();
            fx.UpdateBgMask(clock);
            fx.Tick(clock, dt * scale);
            runner.particles.Update(clock, dt * scale);
            runner.actors.Update(clock, dt * scale);
            if (stage.Page != null)
            {
                stage.Page.UpdateTsTween(clock);
                if (stage.Page.SAnim != null) stage.Page.SAnim.Update(dt * scale);
            }
            runner.Tick(clock);
            if (camFx.AnyTween)
                p.frames.Add(new Row
                {
                    pc = runner.pc, op = -1,
                    x = camFx.st.x, y = camFx.st.y, z = camFx.st.z, rot = camFx.st.rot, fov = camFx.st.fov,
                    simMs = clock,
                });
        }
        if (fastForward)
        {
            p.autoDuringFf = runner.autoMode;
            runner.SetFastForward(false);
            p.autoAfterExit = runner.autoMode;
        }

        // ---- 收尾体检
        var s = p.snap;
        var b = s.busy;
        void Busy(string key, bool on) { if (on) b[key] = b.TryGetValue(key, out int v) ? v + 1 : 1; }
        bool camMotion = camFx.motionPos.on || camFx.motionPos.ending || camFx.motionPush.on
                      || camFx.motionPush.ending || camFx.motionAng.on || camFx.motionAng.ending;
        Busy("相机补间", camFx.AnyTween);
        Busy("相机震动", camFx.vib.on);
        Busy("运动视差", camMotion);
        Busy("op33遮罩", fx.MaskTweenBusy);
        Busy("op12色带", fx.BlindLayerCount > 0);
        Busy("op12淡化闪光", fx.UiTweenCount > 0);
        Busy("op61弹幕", fx.BulletCount > 0);
        var page = stage.Page;
        Busy("op23倍速", page != null && page.tsEntry != null && page.TsTweenDur > 0
                        && clock < page.TsTweenT0 + page.TsTweenDur);
        foreach (var a in runner.actors.list)
            Busy("角色补间", a.mover != null || a.scaler != null || a.fader != null || a.pendingHide);
        foreach (var e in runner.particles.list)
            Busy("粒子补间", e.mover != null || e.scaler != null || e.rotater != null);
        s.residue = string.Join(",", b.Keys.OrderBy(k => k).Select(k => $"{k}×{b[k]}"));
        s.page = page?.Meta.key;
        s.anim = page?.CurrentAnimation();
        s.skin = page?.Skeleton?.Skin?.Name;
        s.hardHidden = page?.hardHidden.Count ?? -1;
        s.endKind = runner.EndKind;
        s.cmds = runner.cmds.Count;
        // 剧本结束时正文会被 ShowDialog("— 本段…结束 —") 覆盖，所以取台词记录的最后一条
        s.lastTextLen = runner.Dialog != null && runner.Dialog.LogCount > 0
            ? runner.Dialog.LogEntries[runner.Dialog.LogCount - 1].text.Length : -1;
        s.expectedTextLen = ExpectedLastLine(data, sid);
        s.simMs = clock;

        if (!CmdCache.ContainsKey(sid)) CmdCache[sid] = LoadCmds(data, sid);
        UnityEngine.Object.DestroyImmediate(stage.UiRoot.gameObject);
        return p;
    }

    // 剧本最后一条 op1 的正文长度。拍平后的 cmds 是 [i, op, args...]，
    // op1 的 textId 在 args[2]（= 下标 4），不是 args[0]。
    // A3（2026-12-05）：日志逐页一条（AddLog 在 SetText @0x2164E4C 内）→ 末页才是最后一条。
    static int ExpectedLastLine(CgData data, string sid)
    {
        int lastId = 0;
        foreach (var c in data.LoadScript(sid))
            if (c[1] == 1 && c.Length > 4) lastId = c[4];
        var raw = lastId > 0 ? data.GetText(lastId.ToString()) : null;
        if (raw == null) return 0;
        var pages = CgText.SplitPages(raw);
        string lastPage = pages.Length > 0 ? pages[pages.Length - 1] : raw;
        return CgText.StripTags(lastPage).Length;
    }

    static string DiffOps(Dictionary<int, int> a, Dictionary<int, int> b)
    {
        var keys = new SortedSet<int>(a.Keys);
        foreach (var k in b.Keys) keys.Add(k);
        var d = new List<string>();
        foreach (var k in keys)
        {
            a.TryGetValue(k, out int x); b.TryGetValue(k, out int y);
            if (x != y) d.Add($"op{k}:{x}≠{y}");
        }
        return string.Join(",", d);
    }

    static bool IsCamOp(int op) => op == 20 || op == 21 || op == 22 || op == 26 || op == 27 || op == 28;

    static void Target(int op, int[] a, out float? px, out float? py, out float? pz, out float? prot)
    {
        px = py = pz = prot = null;
        float Arg(int i, float d = 0) => a != null && a.Length > i ? a[i] : d;
        switch (op)
        {
            case 20: px = Arg(0) / 100f; py = Arg(1) / 100f; break;
            case 21: pz = Math.Max(1f, Arg(0) / 100f); break;
            case 22: prot = Arg(0) / 100f; break;
            case 26: px = Arg(0) / 100f; py = Arg(1) / 100f; pz = Math.Max(1f, Arg(2) / 100f); break;
            case 28: prot = Arg(2) / 100f; break;
        }
    }

    static Dictionary<int, int[]> LoadCmds(CgData data, string sid)
    {
        var map = new Dictionary<int, int[]>();
        foreach (var c in data.LoadScript(sid))
        {
            var a = new int[c.Length - 2];
            Array.Copy(c, 2, a, 0, a.Length);
            map[c[0]] = a;
        }
        return map;
    }

    // 镜头指令的目标值在剧本结束前有没有被走到（偏离 > 1 单位才算没走到；
    // 中途被下一条同通道指令接管是游戏也有的正常行为，两边都会算 miss）
    static List<string> Unreached(string sid, List<Row> rows, List<Row> frames)
    {
        var cmds = CmdCache[sid];
        var bad = new List<string>();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (!IsCamOp(r.op)) continue;
            int[] args = cmds.TryGetValue(r.pc - 1, out var c) ? c : null;
            float? tx, ty, tz, trot;
            Target(r.op, args, out tx, out ty, out tz, out trot);
            if (tx == null && ty == null && tz == null && trot == null) continue;
            bool arrived = false;
            float gap = 0;
            for (int j = i + 1; j < rows.Count; j++)
            {
                var n = rows[j];
                if (Reached(n, tx, ty, tz, trot)) { arrived = true; break; }
                if (j == rows.Count - 1) gap = Diff(n, tx, ty, tz, trot);
            }
            /* 补间期间帧级轨迹（yoyo 折返点/快进稀疏采样）：目标只要在之后的补间轨迹里出现过
             * 就算"走到了"（op 边界那一刻没采到不代表补间没到）。 */
            if (!arrived && frames != null)
            {
                for (int j = 0; j < frames.Count; j++)
                    if (frames[j].simMs > r.simMs && Reached(frames[j], tx, ty, tz, trot)) { arrived = true; break; }
                if (!arrived && frames.Count > 0) gap = Diff(frames[frames.Count - 1], tx, ty, tz, trot);
            }
            if (!arrived && gap > 1f) bad.Add($"op{r.op}@{r.pc}");
        }
        return bad;
    }

    static float Diff(Row at, float? tx, float? ty, float? tz, float? trot)
    {
        float d = 0;
        if (tx.HasValue) d += Math.Abs(at.x - tx.Value);
        if (ty.HasValue) d += Math.Abs(at.y - ty.Value);
        if (tz.HasValue) d += Math.Abs(at.z - tz.Value);
        if (trot.HasValue) d += Math.Abs(at.rot - trot.Value) * 0.01f;
        return d;
    }

    static bool Reached(Row r, float? tx, float? ty, float? tz, float? trot)
    {
        const float eps = 1e-3f;
        if (tx.HasValue && Math.Abs(r.x - tx.Value) > eps) return false;
        if (ty.HasValue && Math.Abs(r.y - ty.Value) > eps) return false;
        if (tz.HasValue && Math.Abs(r.z - tz.Value) > eps) return false;
        if (trot.HasValue && Math.Abs(r.rot - trot.Value) > eps) return false;
        return tx.HasValue || ty.HasValue || tz.HasValue || trot.HasValue;
    }
}
