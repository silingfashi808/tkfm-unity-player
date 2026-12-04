// 设备端解析管线冒烟（edit-mode batchmode，M1/M2 验收：import_parse_pipeline_plan_2026-11-15.md §五）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895
//     -executeMethod CgDevicePipelineSmoke.Run -logFile out/device_pipeline_smoke.log -quit
//
// 数据源 = tkfm.zip 的原始 bundle（设备端同款输入形态）：按家族抽出
//   avgdata/stringdata/maindata/cgpack*/charpics*/avgbg*/bgm*/uis + sound 子集 + 2 个 cg 页包
// 落地成 device dataRoot（bundles/ 平铺 + manifest.json = PC web manifest 去 audio 字段），
// 跑 CgDevicePipeline（协程手动泵），然后与 PC 产物逐字段对账：
//   A) savg 剧本 JSON：device scripts/*.json vs PC public/scripts + avg_scripts.json（2261 共有
//      逐字段 100%；57524 为 bundle 较新数据版本，白名单；bundle 独有 12 个解析健全即可）
//   B) text/sc.json + text/charnames_sc.json：全字典 100%
//   C) avgdata.json：100%（2416/57524 白名单 = PC 侧导出较旧）
//   D) gallery.json：角色/槽位/标题/属性/职业/台词数/演员/previewNative 逐字段 100%
//      （page/preview/portrait 依赖各自环境产物，报告差异不强断）
//   E) manifest.avgbg 名表 = PC 全量；音频名表条目格式 + 抽查 bgm 解析键
// 退出码 0 = 全部 PASS。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgDevicePipelineSmoke
{
    const string ROOT = @"D:/手游文件夹/tkfm";
    // 2026-12-03：PC 侧已刷新到 1202 更新包（2.3.0 / 2026-12-02），冒烟输入同步为
    // 「tkfm_merged.zip 全量 + 1202更新包覆盖」——否则 device 用旧 tkfm.zip 解析出的
    // 2274 剧本 / 149688 文本会比 PC 少，count/100% 对账必然失败。
    const string ZIP = ROOT + "/tkfm_merged.zip";
    const string ZIP_UPDATE = ROOT + "/1202更新包.zip";
    const string PC_PUBLIC = ROOT + "/work/player/public";
    const string OUT = @"D:/Unity/exp/out/device_pipeline_smoke";
    static string DataRoot => Path.Combine(OUT, "dataRoot");
    static string BundlesDir => Path.Combine(DataRoot, "bundles");

    // PC 侧导出较旧的已知差异（bundle 是更新后的数据版本，内容合法即视为 PASS）
    static readonly HashSet<string> DataVerWhitelist = new HashSet<string> { "2416", "57524" };

    public static void Run()
    {
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            Debug.Log($"[pipe-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
            if (!ok) fails.Add(name + " => " + detail);
        }

        try
        {
            PrepareBundles();

            // manifest = PC web manifest，去掉 audio（设备端要自己生成名表）与 unity.web_public
            var man = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "manifest.json")));
            man.Remove("audio");
            man.Remove("unity");
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(Path.Combine(DataRoot, "manifest.json"), man.ToString(Newtonsoft.Json.Formatting.Indented));
            // 每次冒烟都全量重跑（bundle 抽取有缓存，其余段秒级~分钟级）
            foreach (var stale in new[] { "pipeline_state.json", "pipeline_report.json" })
                try { File.Delete(Path.Combine(DataRoot, stale)); } catch { }
            // 【P3】初装语义：清掉上轮遗留的 text/（旧跑残留的 jp/tc/en/kr.json 会掩盖
            // "初装只落盘 sc"断言；charnames 是否全语言由管线本轮产出判）
            try
            {
                var textDir = Path.Combine(DataRoot, "text");
                if (Directory.Exists(textDir)) Directory.Delete(textDir, true);
            }
            catch (Exception e) { Debug.LogWarning("[pipe-smoke] text/ 清理失败（state 也可能没删掉，幂等路径会接管）: " + e.Message); }

            // 跑管线（协程手动泵；batchmode 无帧循环，yield null 直接继续）
            var report = new CgPipelineReport();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Pump(CgDevicePipeline.Run(DataRoot, new CgPipelineOptions
            {
                SkipManifestPages = true,        // 页索引另由 CgUpdateIndexerSmoke 覆盖
                SkipImages = Environment.GetEnvironmentVariable("TKFM_SMOKE_NOIMG") == "1",
                Log = m => Debug.Log("[pipe] " + m),
            }, report));
            sw.Stop();
            Debug.Log($"[pipe-smoke] pipeline {report.SummaryLine()}  {sw.Elapsed.TotalSeconds:F0}s");
            Check("pipeline.no-error", report.Error == null, report.Error);
            Check("pipeline.scripts", report.ScriptsParsed >= 2270, report.ScriptsParsed);
            Check("pipeline.gallery", report.GalleryChars >= 210 && report.GallerySlots >= 615,
                  $"{report.GalleryChars}chars/{report.GallerySlots}cgs");
            Check("pipeline.text", report.TextEntries >= 140000 && report.LanguagesWritten == 1,
                  $"{report.TextEntries}条/{report.LanguagesWritten}语言（P3 只落盘 sc）");
            Check("pipeline.audio", report.AudioEntries + report.BgmEntries > 300, report.AudioEntries + report.BgmEntries);
            Check("pipeline.audio-ms", report.AudioMs > 0,
                  $"audio={report.AudioMs:F0}ms crc={report.AudioCrcMs:F0}ms slowest={report.AudioSlowest}");
            Check("pipeline.audio-fallback", report.AudioStreamFallbacks == 0,
                  $"fallback={report.AudioStreamFallbacks}（快路径应全走通；nonzero=性能回到旧整包读入口径）");
            // 【P7 修订回归】种子 ui_btn_pill_on/off（首页 F3/F4/F5 开关）必须落到 dataRoot/ui；
            // 本 dataRoot 可能带着上一轮跑残留的 26 文件老 ui/ 目录（无 pill、旧 skin.json），
            // 正好演习"老数据根逐文件补齐"路径。
            Check("pipeline.ui-pills",
                  File.Exists(Path.Combine(DataRoot, "ui", "ui_btn_pill_on.png")) &&
                  File.Exists(Path.Combine(DataRoot, "ui", "ui_btn_pill_off.png")),
                  "ui_btn_pill_on/off.png 应由 P7 种子复制落到 dataRoot/ui");

            ReconcileScripts(Check);
            ReconcileText(Check);
            ReconcileAvgdata(Check);
            ReconcileGallery(Check);
            ReconcileManifest(Check);
            ReconcileAudioNames(Check);   // 【P4②审查收口】名表新旧两路径逐包集合相等
            ReconcileVoiceExtras(Check);  // 2026-12-03 #7：设备 touch.json 的 voicePage/extra 与音频名表对齐
            PillBackfillCase(Check);      // 【P7 修订回归】锚 JSON 在但缺 pill 的老数据根要自动补齐
        }
        catch (Exception e)
        {
            fails.Add("EXCEPTION " + e);
            Debug.LogException(e);
        }

        Debug.Log($"[pipe-smoke] == PASS {fails.Count == 0}  失败 {fails.Count} 项");
        foreach (var f in fails) Debug.Log("[pipe-smoke] FAIL: " + f);
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }

    // ---------------------------------------------------------- 协程手动泵
    static void Pump(IEnumerator it)
    {
        while (it.MoveNext()) { /* batchmode：yield null 直接继续 */ }
    }

    // ---------------------------------------------------------- 【P7 修订回归】pill 逐文件回补
    // 老实机数据根复现：锚 JSON 早已在（老版本首导建成的 ui/ 目录），但种子升版新增的
    // ui_btn_pill_on/off 在"锚在 → 整目录跳过"旧语义下永远补不进去 → 首页 F3/F4/F5 开关白板。
    // 构造同款假数据根（三锚齐 + 缺 pill + 旧长度 skin.json + 一个同名同长度应跳过的文件），
    // 跑 CgUiSpriteExporter.Export 后断言逐文件补齐；第二遍断言走零补写快速路径。
    static void PillBackfillCase(Action<string, bool, object> check)
    {
        var root = Path.Combine(OUT, "pill_case");
        var uiDir = Path.Combine(root, "ui");
        var gDir = Path.Combine(root, "gallery", "ui");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(uiDir);
        Directory.CreateDirectory(gDir);
        // 三锚用占位内容（长度 != 种子值，顺带覆盖"同名不同长度 → 重写"路径）
        File.WriteAllText(Path.Combine(uiDir, "skin.json"), "{\"stale\":true}");
        File.WriteAllText(Path.Combine(uiDir, "dialogue_skin.json"), "{\"stale\":true}");
        File.WriteAllText(Path.Combine(gDir, "ui.json"), "{\"stale\":true}");
        // 已就位文件：与种子同名同长度（ui_btn_toggle.png），应原样跳过不重写
        var toggleSeed = Resources.Load<TextAsset>("UiSeed/ui/ui_btn_toggle.png");
        File.WriteAllBytes(Path.Combine(uiDir, "ui_btn_toggle.png"), toggleSeed.bytes);

        var report = new CgPipelineReport();
        var logs = new List<string>();
        Pump(CgUiSpriteExporter.Export(root, report, m => logs.Add(m)));
        var pillOn = Path.Combine(uiDir, "ui_btn_pill_on.png");
        var pillOff = Path.Combine(uiDir, "ui_btn_pill_off.png");
        check("pill.backfilled", File.Exists(pillOn) && File.Exists(pillOff),
              $"{File.Exists(pillOn)}/{File.Exists(pillOff)}  log={string.Join(" | ", logs)}");
        var skinSeed = Resources.Load<TextAsset>("UiSeed/ui/skin.json");
        check("pill.skin-refreshed",
              File.ReadAllBytes(Path.Combine(uiDir, "skin.json")).SequenceEqual(skinSeed.bytes),
              "skin.json 应被种子新内容覆盖（同名不同长度）");
        check("pill.dialogue-refreshed",
              File.ReadAllBytes(Path.Combine(uiDir, "dialogue_skin.json"))
                  .SequenceEqual(Resources.Load<TextAsset>("UiSeed/ui/dialogue_skin.json").bytes),
              "dialogue_skin.json 应被种子内容覆盖");
        check("pill.galleryui-refreshed",
              File.ReadAllBytes(Path.Combine(gDir, "ui.json"))
                  .SequenceEqual(Resources.Load<TextAsset>("UiSeed/gallery_ui/ui.json").bytes),
              "gallery/ui.json 应被种子内容覆盖");
        check("pill.toggle-kept",
              File.ReadAllBytes(Path.Combine(uiDir, "ui_btn_toggle.png")).SequenceEqual(toggleSeed.bytes),
              "同名同长度文件应原样跳过");
        check("pill.no-seed-warning", report.Warnings.Count == 0, string.Join(" | ", report.Warnings));

        // 第二遍 = 全就位快速路径：零补写，日志走"已就绪"口径
        var report2 = new CgPipelineReport();
        var logs2 = new List<string>();
        Pump(CgUiSpriteExporter.Export(root, report2, m => logs2.Add(m)));
        check("pill.fast-path", logs2.Any(m => m.Contains("已就绪") && m.Contains("零补写")),
              string.Join(" | ", logs2));
        check("pill.fast-path-no-warning", report2.Warnings.Count == 0, string.Join(" | ", report2.Warnings));

        // ---- 回忆板块种子（2026-12-03）：memories.json + 88 banner + UI_Memories 素材
        // 【2026-12-04 修正断言】memories.json 的契约位置是**数据根根级**（消费端 CgMemoriesUi
        // 以"含 memories.json 的根"为 resRoot，banner/ui 再拼 memories/ 子目录）。旧断言跟着
        // 实现写成了 memories/memories.json，于是实现落错位置时测试照样全绿 —— 设备端表现却是
        // "导入完成，回忆板块空白"。
        var memDir = Path.Combine(DataRoot, "memories");
        check("memories.json", File.Exists(Path.Combine(DataRoot, "memories.json")), DataRoot);
        check("memories.json-not-in-subdir", !File.Exists(Path.Combine(memDir, "memories.json")), memDir);
        int banners = Directory.Exists(Path.Combine(memDir, "banner"))
            ? Directory.GetFiles(Path.Combine(memDir, "banner"), "es*.png").Length : 0;
        check("memories.banners", banners >= 88, banners);
        check("memories.ui", File.Exists(Path.Combine(memDir, "ui", "panel.png"))
              && File.Exists(Path.Combine(memDir, "ui", "btn_back.png")), "panel/btn_back");

        // ---- 剧本命名口径 + 回忆索引可解析（2026-12-04）
        // 这两条是设备端首装/导入后"回忆点进去能播"的真正前置条件：
        //   ① scripts/ 必须是 5 位补零名（与 memories.json 的 "00010" 同形）；
        //   ② memories.json 里每一条剧本引用都必须能在 scripts/ 找到文件。
        var scriptFiles = Directory.GetFiles(Path.Combine(DataRoot, "scripts"), "savg*.json");
        int notPadded = scriptFiles.Count(f =>
        {
            string stem = Path.GetFileNameWithoutExtension(f);
            return stem.Length != 9;
        });
        check("scripts.padded-names", notPadded == 0,
              $"非 5 位补零命名 {notPadded} / {scriptFiles.Length} 例:"
              + string.Join(",", scriptFiles.Where(f => Path.GetFileNameWithoutExtension(f).Length != 9)
                                            .Take(3).Select(Path.GetFileName)));

        var mdata = new CgData();
        mdata.LoadManifest(DataRoot);
        var mjo = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "memories.json")));
        var refMissing = new List<string>();
        int refTotal = 0;
        foreach (var ch in mjo["chapters"] as JArray ?? new JArray())
            foreach (var st in ch["stages"] as JArray ?? new JArray())
                foreach (var x in st["scripts"] as JArray ?? new JArray())
                {
                    refTotal++;
                    if (!mdata.HasScript(x.ToString())) refMissing.Add(x.ToString());
                }
        foreach (var ev in mjo["events"] as JArray ?? new JArray())
            foreach (var sb in ev["subs"] as JArray ?? new JArray())
                foreach (var x in sb["scripts"] as JArray ?? new JArray())
                {
                    refTotal++;
                    if (!mdata.HasScript(x.ToString())) refMissing.Add(x.ToString());
                }
        check("memories.script-refs", refTotal > 1500 && refMissing.Count == 0,
              $"引用 {refTotal} 条，缺文件 {refMissing.Count} 例:{string.Join(",", refMissing.Take(5))}");
    }

    // ---------------------------------------------------------- 数据准备
    // tkfm.zip -> dataRoot/bundles（按家族抽取；已存在的文件跳过 = 跨跑次缓存）
    static void PrepareBundles()
    {
        Directory.CreateDirectory(BundlesDir);

        // 1) 全量 merged（老文件按名跳过 = 跨跑次缓存）
        using (var z = ZipFile.OpenRead(ZIP))
        {
            var take = new List<string>();
            var voiceSub = new List<string>();
            foreach (var e in z.Entries)
            {
                string name = Path.GetFileName(e.FullName);
                if (!name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("avgdata") || name.StartsWith("stringdata") || name.StartsWith("maindata") ||
                    name.StartsWith("cgpack") || name.StartsWith("charpics") || name.StartsWith("avgbg") ||
                    name.StartsWith("bgm") || name.StartsWith("uis") || name.StartsWith("sound19_") ||
                    name.StartsWith("sound10179") || name.StartsWith("sound12020") ||
                    name.StartsWith("sound10935"))
                    take.Add(e.FullName);
                else if (Regex.IsMatch(name, @"^cg\d{5}_assets_all_") &&
                         (name.StartsWith("cg10011_") || name.StartsWith("cg10091_") || name.StartsWith("cg11961_")))
                    take.Add(e.FullName);
                else if (Regex.IsMatch(name, @"^sound\d+_jp_assets_all_"))
                    voiceSub.Add(e.FullName);
                else if (name.StartsWith("cb12001_assets_all_"))
                    take.Add(e.FullName);
            }
            foreach (var full in voiceSub.OrderBy(x => x, StringComparer.Ordinal).Take(25))
                take.Add(full);

            int landed = 0;
            foreach (var full in take.Distinct())
            {
                string dst = Path.Combine(BundlesDir, Path.GetFileName(full));
                if (File.Exists(dst) && new FileInfo(dst).Length > 0) { landed++; continue; }
                z.GetEntry(full).ExtractToFile(dst, true);
            }
            Debug.Log($"[pipe-smoke] bundles 齐备 {landed}/{take.Distinct().Count()}（从 {Path.GetFileName(ZIP)} 抽取）");
        }

        // 2) 1202 更新包覆盖：同名直接覆盖；同前缀的旧版本删掉（avgdata/stringdata/maindata/uis 等），
        //    避免两代数据同时存在、解析结果取决于枚举顺序。
        if (File.Exists(ZIP_UPDATE))
        {
            var updateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var updatePrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var zu = ZipFile.OpenRead(ZIP_UPDATE))
            {
                foreach (var e in zu.Entries)
                {
                    string name = Path.GetFileName(e.FullName);
                    if (!name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                    updateNames.Add(name);
                    updatePrefixes.Add(name.Split(new[] { "_assets_all_" }, StringSplitOptions.None)[0]);
                    zu.GetEntry(e.FullName).ExtractToFile(Path.Combine(BundlesDir, name), true);
                }
            }
            int removed = 0;
            foreach (var f in Directory.GetFiles(BundlesDir, "*.bundle"))
            {
                string name = Path.GetFileName(f);
                if (updateNames.Contains(name)) continue;
                string prefix = name.Split(new[] { "_assets_all_" }, StringSplitOptions.None)[0];
                if (updatePrefixes.Contains(prefix)) { File.Delete(f); removed++; }
            }
            Debug.Log($"[pipe-smoke] 1202 更新包覆盖 {updateNames.Count} 个包，删除旧版同前缀 {removed} 个");
        }
    }

    // ---------------------------------------------------------- A) savg 剧本
    static void ReconcileScripts(Action<string, bool, object> check)
    {
        var devDir = Path.Combine(DataRoot, "scripts");
        var devFiles = Directory.GetFiles(devDir, "savg*.json");
        check("scripts.count", devFiles.Length >= 2274, devFiles.Length);

        // PC avg_scripts.json 的键 = **字节头部 avgID**（12 处与资产名不一致且互相覆盖），
        // file 字段才是资产名。播放器/图鉴的剧本身份 = 资产名（游戏 savg{doneAvgID:D5} 按名取），
        // 所以这里按 PC 的 file 字段还原"资产名 → PC 条目"再逐字段对账。
        var pcScripts = JObject.Parse(File.ReadAllText(Path.Combine(ROOT, "work/out/avg_scripts.json")));
        var pcByAsset = new Dictionary<int, JObject>();
        foreach (var kv in pcScripts)
        {
            var file = (string)kv.Value?["file"];
            if (file != null && file.StartsWith("savg") && int.TryParse(file.Substring(4), out var aid))
                pcByAsset[aid] = (JObject)kv.Value;
        }
        int common = 0, mismatch = 0, whitelist = 0, devOnly = 0;
        var bad = new List<string>();
        foreach (var f in devFiles)
        {
            string sidStr = Path.GetFileNameWithoutExtension(f).Substring(4);
            if (!int.TryParse(sidStr, out var sid)) continue;
            var d = JObject.Parse(File.ReadAllText(f));
            if (!pcByAsset.TryGetValue(sid, out var pc)) { devOnly++; continue; }
            common++;
            if (DataVerWhitelist.Contains(sidStr)) { whitelist++; continue; }
            bool eq = (int)d["a"] == (int)pc["a"] && (int)d["b"] == (int)pc["b"]
                      && JArray.DeepEquals(d["entries"], pc["entries"])
                      && JArray.DeepEquals(d["cmds"], pc["cmds"])
                      && (string)d["footer"] == (string)pc["footer"]
                      && (string)d["file"] == (string)pc["file"];
            if (!eq)
            {
                mismatch++;
                if (bad.Count < 5) bad.Add(sidStr);
            }
        }
        check("scripts.common", common >= 2255, common);
        check("scripts.100pct", mismatch == 0, $"mismatch={mismatch} 例:{string.Join(",", bad)} (白名单={whitelist} bundle独有={devOnly})");
        check("scripts.coverage", common + devOnly == devFiles.Length, $"files={devFiles.Length} common={common} devOnly={devOnly}");
    }

    // ---------------------------------------------------------- B) 文本
    static void ReconcileText(Action<string, bool, object> check)
    {
        // 【P3】对白表只落盘 sc（sc.json 与 PC 全字典逐条相等）；其它语言不得出现；
        // charnames_<lang> 全语言保留不受影响（几百行/语言）。
        var dev = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "text", "sc.json")));
        var pc = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "text", "sc.json")));
        check("text.sc", JToken.DeepEquals(dev, pc), $"{dev.Count} vs {pc.Count}");
        foreach (var lang in new[] { "jp", "tc", "en", "kr" })
        {
            bool present = File.Exists(Path.Combine(DataRoot, "text", lang + ".json"));
            check($"text.{lang}-absent", !present, present ? "存在（P3 应只落盘 sc）" : "absent");
        }
        var devN = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "text", "charnames_sc.json")));
        var pcN = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "text", "charnames_sc.json")));
        check("charnames.sc", JToken.DeepEquals(devN, pcN), $"{devN.Count} vs {pcN.Count}");
        check("charnames.all-langs",
              new[] { "jp", "tc", "en", "kr" }.All(l => File.Exists(Path.Combine(DataRoot, "text", "charnames_" + l + ".json"))),
              "charnames_<lang> 5 语言都在（不受 P3 影响）");
    }

    // ---------------------------------------------------------- C) avgdata
    static void ReconcileAvgdata(Action<string, bool, object> check)
    {
        var dev = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "avgdata.json")));
        var pc = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "assets", "avgdata.json")));
        check("avgdata.count", dev.Count >= pc.Count, $"{dev.Count} vs {pc.Count}");
        int mismatch = 0;
        var bad = new List<string>();
        foreach (var kv in pc)
        {
            var d = dev[kv.Key] as JObject;
            var p = kv.Value as JObject;
            if (d == null || p == null) { mismatch++; if (bad.Count < 5) bad.Add(kv.Key + ":missing"); continue; }
            bool eq = (int)d["initBg"] == (int)p["initBg"] && (int)d["initBgm"] == (int)p["initBgm"]
                      && JArray.DeepEquals(d["particles"], p["particles"])
                      && JArray.DeepEquals(d["actors"], p["actors"])
                      && JArray.DeepEquals(d["nameClr"], p["nameClr"]);   // 2026-11-29 nameClr（名字自定义色）
            if (!eq)
            {
                if (!DataVerWhitelist.Contains(kv.Key))
                {
                    mismatch++;
                    if (bad.Count < 5) bad.Add(kv.Key);
                }
            }
        }
        check("avgdata.100pct", mismatch == 0, $"mismatch={mismatch} 例:{string.Join(",", bad)}（白名单=数据版本较新的 {DataVerWhitelist.Count} 个）");
        /* 名字自定义色（actorNameClrAy）专项：双胞胎剧本 savg10881 的安丝娜(50089)必须是蓝色
         * RGB(0.298,0.616,1)=BGR 0xFF9D4C=16751948。设备管线若漏写/被 skipWrite 跳过 nameClr，
         * 这里会拿到 null 而 FAIL。 */
        var twins = dev["savg10881"] as JObject;
        var twinsClr = twins?["nameClr"] as JArray;
        check("avgdata.twins-nameclr", twinsClr != null && twinsClr.Count == 3 && (int)twinsClr[1] == 16751948,
              twinsClr == null ? "nameClr 缺失" : twinsClr.ToString(Newtonsoft.Json.Formatting.None));
    }

    // ---------------------------------------------------------- D) gallery
    static void ReconcileGallery(Action<string, bool, object> check)
    {
        var dev = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "gallery.json")));
        var pc = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "gallery.json")));
        check("gallery.version", (int)dev["version"] == 2, dev["version"]);

        var devChars = ((JArray)dev["characters"]).ToDictionary(c => (int)c["id"]);
        var pcChars = ((JArray)pc["characters"]).ToDictionary(c => (int)c["id"]);
        // 2026-12-03：device 输入已升到 1202（220 角色），PC gallery.json 仍是旧版 214。
        // 新角色只增不减，按「device ⊇ PC」判，逐字段只对 PC 角色交集 100%。
        check("gallery.chars", devChars.Count >= pcChars.Count, $"{devChars.Count} vs {pcChars.Count}");

        int bad = 0;
        var details = new List<string>();
        void Cmp(string what, object a, object b)
        {
            if (!Equals(a, b))
            {
                bad++;
                if (details.Count < 30) details.Add($"{what}: dev={a} pc={b}");
            }
        }
        foreach (var kv in pcChars)
        {
            if (!devChars.TryGetValue(kv.Key, out var d))
            {
                bad++;
                if (details.Count < 30) details.Add($"char {kv.Key}: dev 缺");
                continue;
            }
            var p = kv.Value;
            foreach (var f in new[] { "name", "jp", "short", "tag", "rarity", "rarityLabel",
                                      "element", "elementLabel", "kind", "kindLabel" })
                Cmp($"char{kv.Key}.{f}", d[f], p[f]);

            var devCgs = ((JArray)d["cgs"]).ToDictionary(g => (int)g["slot"]);
            foreach (var g in (JArray)p["cgs"])
            {
                int slot = (int)g["slot"];
                if (!devCgs.TryGetValue(slot, out var dg))
                {
                    bad++;
                    if (details.Count < 30) details.Add($"char{kv.Key} slot{slot}: dev 缺");
                    continue;
                }
                foreach (var f in new[] { "script", "title", "lines", "cmds", "previewNative", "slot" })
                    Cmp($"char{kv.Key}.s{slot}.{f}", dg[f], g[f]);
                Cmp($"char{kv.Key}.s{slot}.cast", ((JArray)dg["cast"]).ToString(Newtonsoft.Json.Formatting.None),
                    ((JArray)g["cast"]).ToString(Newtonsoft.Json.Formatting.None));
                Cmp($"char{kv.Key}.s{slot}.players", ((JArray)dg["players"]).ToString(Newtonsoft.Json.Formatting.None),
                    ((JArray)g["players"]).ToString(Newtonsoft.Json.Formatting.None));
            }
        }
        check("gallery.cgs-not-shrunk", (int)dev["stats"]["cgs"] >= (int)pc["stats"]["cgs"],
              $"{dev["stats"]["cgs"]} vs {pc["stats"]["cgs"]}");
        check("gallery.fields-100pct", bad == 0, $"diff={bad}\n  " + string.Join("\n  ", details));

        // 环境依赖字段（page/preview/portrait/skipped）：只报告
        int pageDiff = 0, nativeDev = 0, nativePc = 0;
        foreach (var kv in pcChars)
        {
            if (!devChars.TryGetValue(kv.Key, out var d)) continue;
            var devCgs = ((JArray)d["cgs"]).ToDictionary(g => (int)g["slot"]);
            foreach (var g in (JArray)kv.Value["cgs"])
            {
                if (!devCgs.TryGetValue((int)g["slot"], out var dg)) continue;
                if ((string)dg["page"] != (string)g["page"]) pageDiff++;
                if ((bool)dg["previewNative"]) nativeDev++;
                if ((bool)g["previewNative"]) nativePc++;
            }
        }
        Debug.Log($"[pipe-smoke] gallery 环境差异报告: page差 {pageDiff} · native dev={nativeDev} pc={nativePc}");

        ReconcileSpines(check, dev, pc);
    }

    /// <summary>
    /// spine 分类页对账（2026-11-26）。
    /// 冒烟的 dataRoot 只抽了 cb 子集（11+1 包），PC 产物是 310 条，所以：
    ///   ① 自洽：设备端条数 == 输入 cb 家族包数（每包一条，不多不少）；
    ///   ② 交集逐字段：与 PC 同名 cb 逐条比 category/name/属性/排序/prefabs/models；
    ///   ③ 双人分支：cb12001（冒烟输入里特意放的合并 spine）必须判为 twins 且成员 = [10034,10035]；
    ///   ④ 缩略图只报告（设备端按实际落盘算、PC 按 work/player/public 算）。
    /// </summary>
    static void ReconcileSpines(Action<string, bool, object> check, JObject dev, JObject pc)
    {
        var devArr = dev["spines"] as JArray ?? new JArray();
        var pcArr = pc["spines"] as JArray ?? new JArray();
        int cbInput = Directory.GetFiles(BundlesDir, "cb*_assets_all_*.bundle")
                              .Count(f => Regex.IsMatch(Path.GetFileName(f), @"^cb\d+_assets_all_"));
        check("spines.count-selfconsistent", devArr.Count == cbInput && cbInput > 0,
              $"dev={devArr.Count} 输入cb包={cbInput}");
        if (pcArr.Count == 0) { Debug.Log("[pipe-smoke] PC 无 spines 段（未跑 build_gallery）→ 跳过交集对账"); return; }

        var pcBy = new Dictionary<int, JToken>();
        foreach (var p in pcArr) pcBy[(int)p["cb"]] = p;
        var devBy = new Dictionary<int, JToken>();
        foreach (var x in devArr) devBy[(int)x["cb"]] = x;

        int bad = 0, thumbDiff = 0, common = 0;
        var details = new List<string>();
        foreach (var kv in devBy)
        {
            if (!pcBy.TryGetValue(kv.Key, out var p)) continue;      // 冒烟子集里的包 PC 也应有；缺则不比
            common++;
            var d = kv.Value;
            foreach (var f in new[] { "category", "name", "rarity", "element", "kind", "sortVal", "innerCb" })
                if (!Equals(d[f], p[f]))
                {
                    bad++;
                    if (details.Count < 30) details.Add($"cb{kv.Key}.{f}: dev={d[f]} pc={p[f]}");
                }
            foreach (var f in new[] { "prefabs", "models", "twinsMembers" })
                if ((d[f] as JArray ?? new JArray()).ToString(Newtonsoft.Json.Formatting.None)
                    != (p[f] as JArray ?? new JArray()).ToString(Newtonsoft.Json.Formatting.None))
                {
                    bad++;
                    if (details.Count < 30) details.Add($"cb{kv.Key}.{f}: dev={d[f]} pc={p[f]}");
                }
            if ((string)d["thumbnail"] != (string)p["thumbnail"]) thumbDiff++;
        }
        check("spines.fields-100pct", bad == 0 && common > 0,
              $"common={common} diff={bad}\n  " + string.Join("\n  ", details));

        // ③ 双人分支真值：cb12001 冒烟输入里必在
        bool twinsOk = devBy.TryGetValue(12001, out var t) && (string)t["category"] == "twins"
                       && ((t["twinsMembers"] as JArray) ?? new JArray()).Select(x => (int)x)
                           .SequenceEqual(new[] { 10034, 10035 });
        check("spines.twins-branch", twinsOk,
              twinsOk ? "cb12001 → twins [10034,10035]" : "cb12001 未判为 twins 或成员不符");
        Debug.Log($"[pipe-smoke] spines thumbnail 差异 {thumbDiff}（设备端按已落盘立绘算，PC 按 work/player/public）");
    }

    // ---------------------------------------------------------- E) manifest
    static void ReconcileManifest(Action<string, bool, object> check)
    {
        var dev = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "manifest.json")));
        var pc = JObject.Parse(File.ReadAllText(Path.Combine(PC_PUBLIC, "manifest.json")));

        var devBg = new HashSet<string>(((JArray)dev["avgbg"]).Select(x => x.ToString()));
        var pcBg = new HashSet<string>(((JArray)pc["avgbg"]).Select(x => x.ToString()));
        // 1202 新增 bg0172/0174 等：device 只允许比 PC 多，PC 已有的必须都在。
        check("manifest.avgbg", pcBg.IsSubsetOf(devBg), $"dev={devBg.Count} pc={pcBg.Count}");

        var audio = dev["audio"] as JObject;
        int bundleEntries = 0, badKeys = 0;
        foreach (var kv in audio)
        {
            if (kv.Key.Contains(".bundle/")) bundleEntries++;
            else badKeys++;
        }
        check("manifest.audio-format", bundleEntries > 300 && badKeys == 0,
              $"bundle名表={bundleEntries} 非 bundle 键={badKeys}");
        // 抽查：bgm038 / 语音 se / sfx 名都能被 AudioKeyOf 解析
        string probe = audio.Properties()
            .Select(p2 => p2.Name).FirstOrDefault(n => CgData.AudioKeyOf(n) == "bgm038");
        check("manifest.audio-bgm038", probe != null, probe ?? "(无)");
        Debug.Log($"[pipe-smoke] page_scripts: device={((JObject)dev["page_scripts"]).Count} pc={((JObject)pc["page_scripts"]).Count}");
    }

    // ---------------------------------------------------------- F) 音频名表：新旧两路径逐包集合相等（P4② 收口）
    /* 【2026-11-18 审查收口】"LoadFromStream 名表与旧 LoadFromMemory 路径逐条一致"此前只是
     * 推断（同一 GetAllAssetNames API），没有断言钉死。这里对 manifest.audio 涉及的每个
     * bundle 反射调用 CgDevicePipeline.OpenBundleAssetNames（新路径，含逐包回退），与
     * 旧路径（ReadAllBytes+Stripped+LoadFromMemory+GetAllAssetNames）的原始名表做集合相等。 */
    static void ReconcileAudioNames(Action<string, bool, object> check)
    {
        var dev = JObject.Parse(File.ReadAllText(Path.Combine(DataRoot, "manifest.json")));
        var bundles = ((JObject)dev["audio"]).Properties().Select(p => p.Name)
            .Where(n => n.Contains(".bundle/"))
            // 截到 ".bundle/" 的起点再补 ".bundle"——若把斜杠包进去，File.Exists(尾带/) 恒 false
            .Select(n => n.Substring(0, n.IndexOf(".bundle/", StringComparison.Ordinal)) + ".bundle")
            .Distinct().ToList();
        check("audio-names.bundles", bundles.Count >= 10, bundles.Count + " bundles 涉及");
        var mi = typeof(CgDevicePipeline).GetMethod("OpenBundleAssetNames",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        int compared = 0, mismatched = 0;
        string firstMismatch = "";
        foreach (var b in bundles)
        {
            var path = Path.Combine(BundlesDir, b);
            if (!File.Exists(path)) continue;
            var newNames = mi.Invoke(null, new object[] { path, null }) as List<string>;
            List<string> oldNames = null;
            var ab = AssetBundle.LoadFromMemory(CgUpdateUnpacker.Stripped(File.ReadAllBytes(path)));
            if (ab != null)
            {
                try { oldNames = new List<string>(ab.GetAllAssetNames()); }
                finally { ab.Unload(true); }
            }
            bool eq = newNames != null && oldNames != null &&
                      new HashSet<string>(newNames).SetEquals(oldNames);
            if (!eq && mismatched == 0) firstMismatch = b;
            if (newNames != null && oldNames != null) compared++;
            if (mismatched == 0 && !eq) mismatched = 1;
        }
        check("audio-names-equal", compared >= 10 && mismatched == 0,
              $"{compared}/{bundles.Count} 包两路径集合相等，不一致首例={firstMismatch}");
    }

    /* 【2026-12-03 #7/#8】设备 touch.json：
     *   · 12020（双人）voiceExtra 来自 sound12020xx 包，应有 23..51；
     *   · 10179（单人）voiceExtra 来自 sound10179xx 包；
     *   · 10925（无 Interactive/无音频）也应有 spines 空条目（语音页可开、pools 空走受击）。 */
    static void ReconcileVoiceExtras(Action<string, bool, object> check)
    {
        string p = Path.Combine(DataRoot, "touch.json");
        if (!File.Exists(p)) { check("touch.exists", false, p); return; }
        var root = JObject.Parse(File.ReadAllText(p));
        var chars = root["chars"] as JObject;
        JObject Char(int id) => chars?[id.ToString()] as JObject;
        int ExtraCount(int id) => (Char(id)?["voiceExtra"] as JArray)?.Count ?? 0;
        int PageOk(int id)
        {
            int n = 0;
            foreach (var t in Char(id)?["voicePage"] as JArray ?? new JArray())
                if ((bool?)((JObject)t)["ok"] == true) n++;
            return n;
        }
        check("touch.12020-extra", ExtraCount(12020) >= 20 && PageOk(12020) >= 20,
              $"extra={ExtraCount(12020)} pageOk={PageOk(12020)}");
        check("touch.10179-extra", ExtraCount(10179) >= 5 && PageOk(10179) >= 20,
              $"extra={ExtraCount(10179)} pageOk={PageOk(10179)}");
    }
}
