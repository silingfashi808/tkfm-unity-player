// 语音加载延迟探针（实机反馈 #2「语音虽异步加载，但加载时间长、卡顿明显」的验收钩子）。
//
// 用法（Play 模式；不需要 -batchmode，音频设备/GPU 都无所谓，但 Play 模式必须有窗口）：
//   Unity.exe -projectPath D:/Unity/exp/p3895 -executeMethod VoiceLatencyProbe.Run \
//     -logFile D:/Unity/exp/out/voice_latency.log
// 可选环境变量：
//   TKFM_VOICE_BUNDLES=<n>   测几个 sound 包（默认 3）
//   TKFM_VOICE_OUT=<path>    JSON 输出路径（默认 D:/Unity/exp/out/voice_latency.json）
//
// 断言口径（CgAudioSys 2026-12-03 改造）：
//   ① PreloadBundleAsync 只挂载 bundle：LoadedClipCountOf(bundle) 必须仍为 0；
//   ② 首次 PreloadClipAsync（= LoadClipFromBundle 单条路径）后包内只驻留 1 条 clip；
//      WholePackFallbackCount 必须恒 0（整包 LoadAllAssets 只在单条 API 失效时兜底）；
//   ③ 第二次同 rel 必须字典命中：耗时不高于首次、包内 clip 数不变；
//   ④ ClearAudioCache 后 MountedBundleCount / LoadedClipCount 归零。
using System;
using System.Collections;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VoiceLatencyProbe
{
    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("VoiceLatencyDriver").AddComponent<VoiceLatencyDriver>();
        EditorApplication.isPlaying = true;
    }
}

public class VoiceLatencyDriver : MonoBehaviour
{
    IEnumerator Start()
    {
        int want = 3;
        if (int.TryParse(Environment.GetEnvironmentVariable("TKFM_VOICE_BUNDLES"), out var w) && w > 0) want = w;
        string outPath = Environment.GetEnvironmentVariable("TKFM_VOICE_OUT");
        if (string.IsNullOrEmpty(outPath)) outPath = "D:/Unity/exp/out/voice_latency.json";

        var cases = new List<Dictionary<string, object>>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail)
        {
            Debug.Log($"[voice-probe] {(ok ? "PASS" : "FAIL")} {name}  {detail}");
            if (!ok) fails.Add($"{name} => {detail}");
        }

        CgAudioSys audio = null;
        {
            var data = new CgData();
            data.LoadManifest();
            var host = new GameObject("CgAudioHost");
            audio = new CgAudioSys(data, host.AddComponent<AudioHostDriver>())
            {
                Enabled = true,
                LogFn = s => Debug.Log("[voice-probe][audio] " + s),
            };

            // audioIndex 的 value = rel（bundle 名表条目形如 "<bundle>.bundle/<asset>"）
            var byBundle = new Dictionary<string, List<string>>();
            foreach (var kv in data.audioIndex)
            {
                string rel = kv.Value;
                int i = rel.IndexOf(".bundle/", StringComparison.Ordinal);
                if (i < 0) continue;
                string b = rel.Substring(0, i + 7);
                if (!byBundle.TryGetValue(b, out var list)) byBundle[b] = list = new List<string>();
                if (!list.Contains(rel)) list.Add(rel);
            }
            var bundles = byBundle.Keys.OrderBy(x => x, StringComparer.Ordinal).Take(want).ToList();
            Check("probe: 找到 sound 包", bundles.Count > 0, $"bundles={bundles.Count}");

            foreach (var b in bundles)
            {
                string rel = byBundle[b][0];
                audio.ResetLoadStats();

                var swMount = Stopwatch.StartNew();
                yield return audio.PreloadBundleAsync(b);
                swMount.Stop();
                bool mounted = audio.IsBundleMounted(b);
                int afterMount = audio.LoadedClipCountOf(b);

                var swFirst = Stopwatch.StartNew();
                yield return audio.PreloadClipAsync(rel);
                swFirst.Stop();
                int afterFirst = audio.LoadedClipCountOf(b);
                bool cached = audio.IsClipCached(rel);

                var swSecond = Stopwatch.StartNew();
                yield return audio.PreloadClipAsync(rel);
                swSecond.Stop();
                int afterSecond = audio.LoadedClipCountOf(b);

                var row = new Dictionary<string, object>
                {
                    ["bundle"] = b,
                    ["rel"] = rel,
                    ["mountWallMs"] = swMount.ElapsedMilliseconds,
                    ["afterMountClips"] = afterMount,
                    ["mounted"] = mounted,
                    ["firstWallMs"] = swFirst.ElapsedMilliseconds,
                    ["firstSingleAsset"] = audio.LastClipLoadWasSingle,
                    ["firstReportedTotalMs"] = audio.LastClipLoadMs,
                    ["firstReportedDecodeMs"] = audio.LastClipLoadDecodeMs,
                    ["afterFirstClips"] = afterFirst,
                    ["clipCached"] = cached,
                    ["secondWallMs"] = swSecond.ElapsedMilliseconds,
                    ["afterSecondClips"] = afterSecond,
                    ["mountCount"] = audio.BundleMountCount,
                    ["clipLoadCount"] = audio.ClipLoadCount,
                    ["clipFailCount"] = audio.ClipLoadFailCount,
                    ["singleAssetMissCount"] = audio.SingleAssetMissCount,
                    ["wholePackFallbacks"] = audio.WholePackFallbackCount,
                    ["memoryFallbacks"] = audio.BundleMemoryFallbackCount,
                };
                cases.Add(row);

                Check($"挂载不整包解码 {b}", mounted && afterMount == 0, $"mounted={mounted} clips={afterMount}");
                Check($"首点只加载 1 条 {b}", afterFirst == 1 && cached,
                    $"clips={afterFirst} single={audio.LastClipLoadWasSingle} cached={cached}");
                Check($"未走整包兜底 {b}", audio.WholePackFallbackCount == 0 && audio.SingleAssetMissCount == 0,
                    $"packFallbacks={audio.WholePackFallbackCount} singleMiss={audio.SingleAssetMissCount}");
                Check($"二次点击零装载 {b}", afterSecond == afterFirst && swSecond.ElapsedMilliseconds <= Math.Max(5, swFirst.ElapsedMilliseconds),
                    $"second={swSecond.ElapsedMilliseconds}ms first={swFirst.ElapsedMilliseconds}ms clips={afterSecond}");
                Check($"单包只挂一次 {b}", audio.BundleMountCount == 1, $"mounts={audio.BundleMountCount}");
            }

            audio.ClearAudioCache("voice-latency-probe");
            Check("ClearAudioCache 释放包与 clip", audio.MountedBundleCount == 0 && audio.LoadedClipCount == 0,
                $"mounted={audio.MountedBundleCount} clips={audio.LoadedClipCount}");
        }

        var root = new Dictionary<string, object>
        {
            ["ok"] = fails.Count == 0,
            ["cases"] = cases,
            ["fails"] = fails,
        };
        try
        {
            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, JsonConvert.SerializeObject(root, Formatting.Indented));
            Debug.Log($"[voice-probe] 结果 → {outPath} · ok={fails.Count == 0} · 失败 {fails.Count}");
        }
        catch (Exception e) { Debug.LogException(e); }

        yield return null;
        EditorApplication.isPlaying = false;
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }
}

/// <summary>CgAudioSys 的宿主：只提供 MonoBehaviour 壳（PreloadClipAsync 由驱动协程 yield）。</summary>
public class AudioHostDriver : MonoBehaviour { }
