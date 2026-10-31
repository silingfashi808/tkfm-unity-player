// 无头批跑入口（编辑模式，不进 Play、不构建任何 APK）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgPlayerCli.Run -logFile out/cli.log \
//     -- --script 10091 --dump D:/Unity/exp/out/cli/10091.json --shots D:/Unity/exp/out/cli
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
        var s = new CgHeadlessSession();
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
