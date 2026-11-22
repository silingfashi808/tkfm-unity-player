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
using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;

namespace TkfmPlayer
{
    public static class CgUiSpriteExporter
    {
        const string TAG = "[pipeline]";

        /// <summary>主线程协程：把种子 UI 素材落到 dataRoot（逐文件幂等：同名同长度跳过）。</summary>
        public static IEnumerator Export(string dataRoot, CgPipelineReport report, Action<string> log)
        {
            var uiDir = Path.Combine(dataRoot, "ui");
            var galleryUiDir = Path.Combine(dataRoot, "gallery", "ui");
            int copied = 0, checkedFiles = 0, missing = 0;

            // 【2026-11-22 修订】幂等语义从"锚 JSON 在 → 整目录跳过"改为逐文件比对
            // （沿用 Seed 的同名同长度跳过）。旧语义漏洞：实机数据根由老 APK 首次导入建成，
            // 三个锚 JSON（skin/dialogue_skin/gallery ui.json）早已在 → 种子升版新增的文件
            // （ui_btn_pill_on/off，首页 F3/F4/F5 开关）永远补不进去 → 开关白板。
            // 逐文件比对后：老数据根下次导入自动收敛到种子全集；种子全就位时零写入快速路径
            // （只剩 Resources.LoadAll 约 391KB 的读入开销）。
            copied += Seed("UiSeed/ui", uiDir, report, ref checkedFiles, ref missing);
            copied += Seed("UiSeed/gallery_ui", galleryUiDir, report, ref checkedFiles, ref missing);
            if (copied > 0 || missing > 0)
                log($"{TAG} UI 素材就位 {copied} 个（种子缺 {missing}）");
            else
                log($"{TAG} UI 素材已就绪 {checkedFiles} 个（逐文件校验，零补写）");
            yield return null;
        }

        /// <summary>Resources 种子整目录 → dataRoot 目标目录（逐文件幂等：跳过已存在的同名同长度文件）。</summary>
        static int Seed(string resDir, string dstDir, CgPipelineReport report, ref int checkedFiles, ref int missing)
        {
            Directory.CreateDirectory(dstDir);
            var assets = Resources.LoadAll<TextAsset>(resDir);
            if (assets == null || assets.Length == 0)
            {
                missing++;
                report.Warnings.Add($"UI 种子目录缺失: {resDir}（设置/对白/图鉴弹窗皮肤退化）");
                return 0;
            }
            int n = 0;
            foreach (var ta in assets)
            {
                // TextAsset.name 不带 .bytes 扩展名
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
