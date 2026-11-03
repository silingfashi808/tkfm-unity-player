// 无头批跑入口（编辑模式，不进 Play、不构建任何 APK）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgPlayerCli.Run -logFile out/cli.log \
//     -- --script 10091 --dump D:/Unity/exp/out/cli/10091.json --shots D:/Unity/exp/out/cli
// 多剧本循环（剧本级回归一次 Unity 启动跑完；--dump 用 {sid} 占位）：
//   -- --scripts 10091,10282,11302 --dump "D:/Unity/exp/out/cli/{sid}.json"
// 退出码：0 = 剧本跑到结尾（natural / fade-do-stop）且无 fatal；1 = 失败。
using System;
using UnityEditor;
using UnityEngine;
using TkfmPlayer;

public static class CgPlayerCli
{
    public static void Run()
    {
        var args = ParseAfterDashDash();
        // 多剧本模式：--scripts a,b,c（--dump 里 {sid} 会被替换；其余参数逐会话复用）
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--scripts")
            {
                RunScripts(Next(args, ref i), args);
                return;
            }
        }
        var s = new CgHeadlessSession();
        Apply(s, args);
        try
        {
            s.Run();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            s.Fatal = e.ToString();
        }
        Debug.Log($"[CLI] exit={s.ExitCode} endKind={s.EndKind} fatal={s.Fatal}");
        EditorApplication.Exit(s.ExitCode);
    }

    static void Apply(CgHeadlessSession s, string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--script": s.ScriptId = Next(args, ref i); break;
                case "--lang": s.Lang = Next(args, ref i); break;
                case "--aspect": s.Aspect = Next(args, ref i); break;
                case "--speed": s.Speed = float.Parse(Next(args, ref i)); break;
                case "--seed": s.Seed = int.Parse(Next(args, ref i)); break;
                case "--dump": s.DumpPath = Next(args, ref i); break;
                case "--shots": s.ShotsDir = Next(args, ref i); break;
                case "--shot-cmd": s.ShotAtCmd = int.Parse(Next(args, ref i)); break;
                case "--max-sim": s.MaxSimSeconds = double.Parse(Next(args, ref i)); break;
                case "--diag": s.DiagPerCamera = true; break;
                case "--showcase": s.Showcase = true; break;
                case "--video": s.VideoPath = Next(args, ref i); break;
                case "--ffmpeg": s.FfmpegExe = Next(args, ref i); break;
                case "--video-start-cmd": s.VideoStartCmd = int.Parse(Next(args, ref i)); break;
                case "--video-max-seconds": s.VideoMaxSeconds = double.Parse(Next(args, ref i)); break;
            }
        }
    }

    // 多剧本循环：每个剧本一个独立会话（fresh CgData/CgStage，等价于逐次单跑）；
    // --dump 的 {sid} 占位符替换成剧本号。任一剧本失败 → 整体退出码 1。
    static void RunScripts(string list, string[] args)
    {
        int bad = 0;
        foreach (var raw in list.Split(','))
        {
            var sid = raw.Trim();
            if (sid.Length == 0) continue;
            var s = new CgHeadlessSession();
            Apply(s, args);
            s.ScriptId = sid;
            if (!string.IsNullOrEmpty(s.DumpPath) && s.DumpPath.Contains("{sid}"))
                s.DumpPath = s.DumpPath.Replace("{sid}", sid);
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                s.Run();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                s.Fatal = e.ToString();
            }
            t0.Stop();
            Debug.Log($"[CLI] savg{sid} exit={s.ExitCode} endKind={s.EndKind} fatal={s.Fatal} wall={t0.ElapsedMilliseconds}ms");
            if (s.ExitCode != 0) bad++;
        }
        EditorApplication.Exit(bad == 0 ? 0 : 1);
    }

    // 会话内延迟应用的画幅（Stage 建好后再 SetAspect）
    static string Next(string[] a, ref int i) { i++; return i < a.Length ? a[i] : ""; }

    static string[] ParseAfterDashDash()
    {
        var all = Environment.GetCommandLineArgs();
        int idx = Array.IndexOf(all, "--");
        if (idx < 0) return Array.Empty<string>();
        var rest = new string[all.Length - idx - 1];
        Array.Copy(all, idx + 1, rest, 0, rest.Length);
        return rest;
    }
}
