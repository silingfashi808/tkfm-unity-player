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
//
// 【2026-12-06】复制/比对逻辑收口到 CgSeedSync（管线 S12 与启动期 SyncOnBoot 共用）：
// 逐文件内容比对（长度相同再比 CRC32；旧「同长度即跳过」会漏掉同长不同内容的素材）。
// memories.json 仍落数据根根级并清理旧错位落点；对外签名/日志文案不变。
using System;
using System.Collections;

namespace TkfmPlayer
{
    public static class CgMemoriesSeedExporter
    {
        const string TAG = "[pipeline]";

        public static IEnumerator Export(string dataRoot, CgPipelineReport report, Action<string> log)
        {
            var st = CgSeedSync.SyncMemories(dataRoot);
            if (report != null) report.Warnings.AddRange(st.Warnings);
            if (st.Copied > 0 || st.Missing > 0)
                log($"{TAG} 回忆素材就位 {st.Copied} 个（种子缺 {st.Missing}）");
            else
                log($"{TAG} 回忆素材已就绪 {st.Checked} 个（逐文件校验，零补写）");
            yield return null;
        }
    }
}
