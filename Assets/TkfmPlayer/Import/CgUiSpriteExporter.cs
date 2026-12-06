// 设备端解析管线 · P7 UI 素材就位（import_parse_pipeline_plan_2026-11-15.md）。
//
// 消费端契约：dataRoot/ui/*.png+skin.json+dialogue_skin.json+loading.json（CgSettingsUi/
// CgHomeUi/CgDialogUi/CgLoadingUi）与 dataRoot/gallery/ui/*.png+ui.json（CgGallery）。
//
// 【为什么是"种子复制"而不是从 uis bundle 现场解析（2026-11-15 探针实证）】
// 计划原文设想 = PC export_ui_*.py 四脚本移植成设备端 C# 导出器。实际堵死：
// uis bundle 的容器条目只有 161 个 prefab + 1 RenderTexture，图集纹理与 Sprite 是
// **无容器条目的内嵌对象**——Unity 运行时 API（LoadAllAssets<Sprite>/LoadAsset 按名）
// 全部拿不到（CgUisProbe 实证：sprites=0 textures=0, loadByName=false），
// 只有 UnityPy 那样的 typetree 反序列化能读。写一个 UnityFS typetree 解析器不划算，
// 而 PC 产物是同一 uis bundle（hash 稳定）的确定性输出，391KB —— 照包内字体
// （Resources/Fonts）同一模式随 app 内置，管线负责落到 dataRoot 契约位置。
// 若日后 uis bundle 升版：重跑 PC 四脚本 → 更新 Resources/UiSeed/*.bytes 即可。
//
// 种子位置 = Assets/TkfmPlayer/Resources/UiSeed/{ui,gallery_ui}/<原名>.bytes
// （TextAsset 随包打包，Android 无 StreamingAssets 文件路径问题）。
//
// 【2026-12-06】复制/比对逻辑收口到 CgSeedSync（管线 S11 与启动期 SyncOnBoot 共用）：
// 逐文件改为**内容比对**（长度相同再比 CRC32），修掉「同名同长度但内容不同永远不替换」；
// 对外签名、日志文案与 report.Warnings 语义保持不变。
using System;
using System.Collections;

namespace TkfmPlayer
{
    public static class CgUiSpriteExporter
    {
        const string TAG = "[pipeline]";

        /// <summary>主线程协程：把种子 UI 素材落到 dataRoot（逐文件内容幂等）。</summary>
        public static IEnumerator Export(string dataRoot, CgPipelineReport report, Action<string> log)
        {
            var st = CgSeedSync.SyncUi(dataRoot);
            if (report != null) report.Warnings.AddRange(st.Warnings);
            if (st.Copied > 0 || st.Missing > 0)
                log($"{TAG} UI 素材就位 {st.Copied} 个（种子缺 {st.Missing}）");
            else
                log($"{TAG} UI 素材已就绪 {st.Checked} 个（逐文件校验，零补写）");
            yield return null;
        }
    }
}
