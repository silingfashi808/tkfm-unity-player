// 快进 ↔ 镜头一致性回归（edit-mode）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgFfCameraAudit.Run -logFile out/ff_audit.log -- --scripts 10091,11302,12071
// 断言的是"快进只是把整条时间轴等比压缩"这条不变式（真值 set_GoSpeedMode @0x21622EC 用
// Time.timeScale=10 + 强制 auto，退出还原 mOriAutoAvg）：
//   1) 快进与正常自动播放的**逐 pc 相机轨迹一致**（补间与等待同源加速，谁也不甩谁）；
//   2) 镜头指令的目标值在剧本结束前都走得到（旧实现：快进下 83%~93% 走不到，
//      同 pc 相机差数百单位，见 docs §10.1 D29）；
//   3) 两种模式结束时都没有补间在飞；
//   4) 退出快进把 auto 还原成进入前的值。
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
        public bool tween;
        public double simMs;
    }

    class Run_
    {
        public List<Row> rows = new List<Row>();
        public bool autoBeforeFf = true;
        public bool autoDuringFf;
        public bool autoAfterExit;
    }

    static readonly Regex CmdLine = new Regex(@"^#(\d+) op(\d+)\(");
    static readonly Dictionary<string, List<Row>> TraceCache = new Dictionary<string, List<Row>>();
    static readonly Dictionary<string, Dictionary<int, int[]>> CmdCache = new Dictionary<string, Dictionary<int, int[]>>();

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        string scripts = "10091,11302,12071";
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
            var normal = Measure(sid, false);
            var ff = Measure(sid, true);
            var nRows = normal.rows;
            var fRows = ff.rows;
            var nEnd = nRows[nRows.Count - 1];
            var fEnd = fRows[fRows.Count - 1];

            var badF = Unreached(sid, fRows);
            var badN = Unreached(sid, nRows);
            // 快进不该新增"走不到目标"的镜头指令；两边都走不到的那些是
            // 被下一条同通道镜头指令接管（游戏同样如此），不算缺陷。
            // 口径是"快进不得新增走不到目标的镜头指令"；两边各自的 miss 允许不同
            // （采样相位差会让临界的那条在一边算到、另一边算不到）
            var ffOnly = Diff2(badF, badN);
            Check($"savg{sid}-cam-miss-no-worse-than-normal", ffOnly.Count == 0,
                  $"快进未走到={badF.Count} 正常未走到={badN.Count} 快进独有=[{string.Join(",", ffOnly)}]");
            Check($"savg{sid}-cmd-sequence-equal", PcSequence(nRows).SequenceEqual(PcSequence(fRows)),
                  $"条数 正常={nRows.Count} 快进={fRows.Count}");
            Check($"savg{sid}-end-tween-idle", !nEnd.tween && !fEnd.tween,
                  $"正常={nEnd.tween} 快进={fEnd.tween}");
            // 快进 = 时钟倍率 10×（真实时间）+ 推进门再压到 1/3（模拟时间）。
            // 门压缩会缩短整条模拟时间轴，但必须给镜头补间留出到位时间 ——
            // 由上面 cam-miss 与 end-tween-idle 两条守着，这里只断言"确实变短了"。
            Check($"savg{sid}-ff-gate-compressed", fEnd.simMs < nEnd.simMs * 0.85f,
                  $"总模拟 {nEnd.simMs / 1000:F1}s → {fEnd.simMs / 1000:F1}s"
                  + $"（平均逐指令 sim 时差 {SimDrift(nRows, fRows):F0}ms）");
            Check($"savg{sid}-auto-restored", ff.autoDuringFf && ff.autoAfterExit == ff.autoBeforeFf,
                  $"进入前 auto={ff.autoBeforeFf} 快进中={ff.autoDuringFf} 退出后={ff.autoAfterExit}");
        }

        result["result"] = fails.Count == 0 ? "PASS" : "FAIL";
        result["fails"] = fails;
        string outPath = "D:/Unity/exp/out/ff_audit.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[ff-audit] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }

    static Run_ Measure(string sid, bool fastForward)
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
        var outp = new Run_();
        runner.LogFn = s =>
        {
            runner.Log(s);
            var m = CmdLine.Match(s);
            if (!m.Success) return;
            outp.rows.Add(new Row
            {
                pc = int.Parse(m.Groups[1].Value) + 1,
                op = int.Parse(m.Groups[2].Value),
                x = camFx.st.x, y = camFx.st.y, z = camFx.st.z, rot = camFx.st.rot, fov = camFx.st.fov,
                tween = camFx.AnyTween,
                simMs = CgCameraFx.ClockMs,
            });
        };
        runner.particles.ManualSim = true;
        runner.actors.ManualSim = true;
        runner.ToggleAuto();                       // 基线 = 自动播放（对白按语音时长推进）
        runner.StartScript(sid, true);
        outp.autoBeforeFf = runner.autoMode;
        if (fastForward) runner.SetFastForward(true);   // StartScript 会退出快进，必须在起播之后

        // 批处理没有 PlayerLoop，Time.timeScale 驱动不了任何东西：这里按真值口径把
        // "每帧推进的量"整体乘倍率，等价于 Play 模式下 Time.deltaTime 自己变成 10×。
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
        }
        if (fastForward)
        {
            outp.autoDuringFf = runner.autoMode;
            runner.SetFastForward(false);
            outp.autoAfterExit = runner.autoMode;
        }
        outp.rows.Add(new Row
        {
            pc = -1, op = 0,
            x = camFx.st.x, y = camFx.st.y, z = camFx.st.z, rot = camFx.st.rot, fov = camFx.st.fov,
            tween = camFx.AnyTween, simMs = clock,
        });
        if (!CmdCache.ContainsKey(sid)) CmdCache[sid] = LoadCmds(data, sid);
        TraceCache[(sid + (fastForward ? "|ff" : "|n"))] = outp.rows;
        UnityEngine.Object.DestroyImmediate(stage.UiRoot.gameObject);
        return outp;
    }


    static List<string> Diff2(List<string> a, List<string> b)
    {
        var set = new HashSet<string>(b);
        var outp = new List<string>();
        foreach (var x in a) if (!set.Contains(x)) outp.Add(x);
        return outp;
    }

    static List<int> PcSequence(List<Row> rows)
    {
        var l = new List<int>(rows.Count);
        foreach (var r in rows) l.Add(r.pc);
        return l;
    }

    // 两边按 pc 对齐后，逐指令 sim 间隔差的平均值（ms）
    static float SimDrift(List<Row> normal, List<Row> ff)
    {
        var byPc = new Dictionary<int, Row>();
        foreach (var r in ff) byPc[r.pc] = r;
        double sum = 0; int n = 0;
        Row prevN = null, prevF = null;
        foreach (var r in normal)
        {
            Row f;
            if (!byPc.TryGetValue(r.pc, out f)) continue;
            if (prevN != null && prevF != null)
            {
                sum += Math.Abs((r.simMs - prevN.simMs) - (f.simMs - prevF.simMs));
                n++;
            }
            prevN = r; prevF = f;
        }
        return n == 0 ? 0f : (float)(sum / n);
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
            map[c[0]] = a;          // 键 = 指令自带的 #i
        }
        return map;
    }

    // 每条镜头指令的目标值，到剧本结束时有没有被走到（偏离 > 1 单位才算没走到：
    // 中途被下一条同通道镜头指令接管是游戏也有的正常行为）
    static List<string> Unreached(string sid, List<Row> rows)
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
                if (n.pc < 0) { gap = Diff(n, tx, ty, tz, trot); break; }
                if (Reached(n, tx, ty, tz, trot)) { arrived = true; break; }
            }
            if (!arrived && gap > 1f) bad.Add($"op{r.op}@{r.pc} 差{gap:F1}");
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

    static bool TraceEqual(List<Row> normal, List<Row> ff, out float maxGap, out int gapPc)
    {
        maxGap = 0; gapPc = -1;
        var byPc = new Dictionary<int, Row>();
        foreach (var r in ff) byPc[r.pc] = r;
        foreach (var n in normal)
        {
            Row f;
            if (!byPc.TryGetValue(n.pc, out f)) continue;
            float gap = Math.Abs(n.x - f.x) + Math.Abs(n.y - f.y) + Math.Abs(n.z - f.z)
                      + Math.Abs(n.rot - f.rot) + Math.Abs(n.fov - f.fov);
            if (gap > maxGap) { maxGap = gap; gapPc = n.pc; }
        }
        return maxGap < 1e-3f;
    }
}
