// 设备端解析管线 · 「回忆」板块种子就位（2026-12-03）。
//
// 消费端契约（CgMemoriesUi）：
//   dataRoot/memories.json                 主线 31 章 / 活动 87 个
//   dataRoot/memories/banner/esNNN.png     活动图鉴缩略图（512×128）
//   dataRoot/memories/ui/*.png             UI_Memories 原版素材
//
// 为什么是"种子复制"：MemoriesStr（子剧情标题）是服务端表，包内没有；Memories_C / Stage_C /
// StageStr / EventStr 的 C# 解析虽可做，但回忆索引本质是**静态编排**（哪些关/哪些活动/顺序/
// 章节名），与剧本内容一起随版本走。PC 侧 build_memories.py 已把 1202 版本的全部真值落成
// memories.json；与 CgUiSpriteExporter 同一模式随 APK 内置，管线负责落到契约位置。
// 种子位置 = Resources/UiSeed/memories_ui/*.bytes + Resources/MemoriesSeed/**/*.bytes
// （TextAsset 随包打包，Android 无 StreamingAssets 文件路径问题）。
//
// 版本漂移防护在运行端：CgMemoriesUi.LoadData 会过滤掉 scripts/ 下不存在的剧本；
// 导入的数据比种子旧时，只是少几个条目，不会点进去 404。
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace TkfmPlayer
{
    public static class CgMemoriesSeedExporter
    {
        const string TAG = "[pipeline]";

        public static IEnumerator Export(string dataRoot, CgPipelineReport report, Action<string> log)
        {
            var dir = Path.Combine(dataRoot, "memories");
            var uiDir = Path.Combine(dir, "ui");
            var bannerDir = Path.Combine(dir, "banner");
            Directory.CreateDirectory(uiDir);
            Directory.CreateDirectory(bannerDir);

            int copied = 0, checkedFiles = 0, missing = 0;
            copied += Seed("UiSeed/memories_ui", uiDir, report, ref checkedFiles, ref missing);
            copied += Seed("MemoriesSeed/banner", bannerDir, report, ref checkedFiles, ref missing);

            // memories.json 单独一条（资源名就叫 memories.json）
            var ta = Resources.Load<TextAsset>("MemoriesSeed/memories.json");
            if (ta == null)
            {
                missing++;
                report.Warnings.Add("缺 memories.json 种子（回忆板块不可用）");
            }
            else
            {
                string dst = Path.Combine(dir, "memories.json");
                checkedFiles++;
                byte[] bytes = ta.bytes;
                if (!File.Exists(dst) || new FileInfo(dst).Length != bytes.Length)
                {
                    string tmp = dst + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(tmp, dst);
                    copied++;
                }
            }

            if (copied > 0 || missing > 0)
                log($"{TAG} 回忆素材就位 {copied} 个（种子缺 {missing}）");
            else
                log($"{TAG} 回忆素材已就绪 {checkedFiles} 个（逐文件校验，零补写）");
            yield return null;
        }

        static int Seed(string resDir, string dstDir, CgPipelineReport report,
                        ref int checkedFiles, ref int missing)
        {
            Directory.CreateDirectory(dstDir);
            var assets = Resources.LoadAll<TextAsset>(resDir);
            if (assets == null || assets.Length == 0)
            {
                missing++;
                report.Warnings.Add($"回忆种子目录缺失: {resDir}");
                return 0;
            }
            int n = 0;
            foreach (var ta in assets)
            {
                string dst = Path.Combine(dstDir, ta.name);
                byte[] bytes = ta.bytes;
                checkedFiles++;
                if (File.Exists(dst) && new FileInfo(dst).Length == bytes.Length) continue;
                string tmp = dst + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
                n++;
            }
            return n;
        }
    }
}
