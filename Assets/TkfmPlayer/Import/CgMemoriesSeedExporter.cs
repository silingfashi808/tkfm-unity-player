// 设备端解析管线 · 「回忆」板块种子就位（2026-12-03）。
//
// 消费端契约（CgMemoriesUi.LoadData）：
//   dataRoot/memories.json                 ★ 在**数据根根级**（与 PC 的 webPublic/memories.json 同构）
//   dataRoot/memories/banner/esNNN.png     活动图鉴缩略图（512×128）
//   dataRoot/memories/ui/*.png             UI_Memories 原版素材
//
// 【2026-12-04 修复】旧版把 memories.json 写进 dataRoot/memories/memories.json，而消费端只认
// dataRoot/memories.json（resRoot = 含 memories.json 的根，banner/ui 再拼 memories/ 子目录）——
// 于是"导入完成但回忆板块打开就是空的 / 日志 LastError=缺少 memories.json"。首版实机是靠
// 手动投递（把 json 放在数据根）才通的，管线路径从没被真正走过。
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

            // memories.json 单独一条，落**数据根根级**（消费端契约，见文件头）
            var ta = Resources.Load<TextAsset>("MemoriesSeed/memories.json");
            if (ta == null)
            {
                missing++;
                report.Warnings.Add("缺 memories.json 种子（回忆板块不可用）");
            }
            else
            {
                string dst = Path.Combine(dataRoot, "memories.json");
                checkedFiles++;
                byte[] bytes = ta.bytes;
                /* 恒写（不做长度比对）：更新包里若带了旧版 memories.json，LandExtras 会先落地它，
                 * 紧接着这里必须用 APK 内置种子盖回来 —— 否则"索引指向新剧本、旧索引缺条目"。
                 * 240 KB 的写盘成本可以忽略。 */
                {
                    string tmp = dst + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(tmp, dst);
                    copied++;
                }
                // 旧版错位落点（memories/memories.json）清掉，避免"到底读哪份"的歧义
                string legacy = Path.Combine(dir, "memories.json");
                if (File.Exists(legacy))
                {
                    try { File.Delete(legacy); } catch { }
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
