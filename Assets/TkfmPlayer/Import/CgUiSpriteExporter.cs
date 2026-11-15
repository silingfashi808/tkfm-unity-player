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

        /// <summary>主线程协程：把种子 UI 素材落到 dataRoot（幂等：文件齐全即跳过）。</summary>
        public static IEnumerator Export(string dataRoot, CgPipelineReport report, Action<string> log)
        {
            var uiDir = Path.Combine(dataRoot, "ui");
            var galleryUiDir = Path.Combine(dataRoot, "gallery", "ui");
            int copied = 0, missing = 0;

            // 幂等：两份 JSON 在 = 已就位（JSON 是消费端判存在的锚）
            bool fresh = File.Exists(Path.Combine(uiDir, "skin.json"))
                         && File.Exists(Path.Combine(uiDir, "dialogue_skin.json"))
                         && File.Exists(Path.Combine(galleryUiDir, "ui.json"));
            if (fresh) { log($"{TAG} UI 素材已就绪，跳过"); yield break; }

            copied += Seed("UiSeed/ui", uiDir, report, ref missing);
            copied += Seed("UiSeed/gallery_ui", galleryUiDir, report, ref missing);
            log($"{TAG} UI 素材就位 {copied} 个（种子缺 {missing}）");
            yield return null;
        }

        /// <summary>Resources 种子整目录 → dataRoot 目标目录（跳过已存在的同名同长度文件）。</summary>
        static int Seed(string resDir, string dstDir, CgPipelineReport report, ref int missing)
        {
            Directory.CreateDirectory(dstDir);
            int n = 0;
            foreach (var ta in Resources.LoadAll<TextAsset>(resDir))
            {
                // TextAsset.name 不带 .bytes 扩展名
                string dst = Path.Combine(dstDir, ta.name);
                byte[] bytes = ta.bytes;
                if (File.Exists(dst) && new FileInfo(dst).Length == bytes.Length) continue;
                string tmp = dst + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
                n++;
            }
            if (n == 0)
            {
                missing++;
                report.Warnings.Add($"UI 种子目录缺失: {resDir}（设置/对白/图鉴弹窗皮肤退化）");
            }
            return n;
        }
    }
}
