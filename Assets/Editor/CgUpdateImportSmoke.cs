// 设置页「导入/更新游戏包数据」冒烟（edit-mode，不进 Play Mode，全部临时目录自造数据）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgUpdateImportSmoke.Run -logFile out/update_import_smoke.log -quit
//
// 六组测试：
//   A) DetectTopPrefix：zip 内部布局识别（有前缀 / 无前缀 / 纯 bundles / 杂物混入 / 未知目录）；
//   B) 更新包：mini zip Apply(landExtras) 的落地/删旧/manifest 与 bundle_index 改写/
//      附加文件落地/垃圾跳过/filelistdata 基线写回/幂等（不依赖真机数据）；
//   C) 完整数据包：Inspect 分派 + DoFullImport 解压换入/备份回滚/前缀剥离/垃圾跳过/幂等；
//   D) 首页设置子页的「游戏数据包」行：构建、文字、点击注入（OnDataImportRequested）；
//   E) 更新后对白表刷新（2026-11-22 实机 bug 回归）：基线管线跑 → Plan/Apply 带
//      "新增 TextData 条目"的更新包 → 管线重跑 → 断言 text/sc.json 含新条目
//      （旧版 StageStringdata"文件存在即跳过"会留旧表 → 实机"〔未收录文本 175xxx〕"）。
//   F) 结果页（2026-12-06）：设置页成功页「完成并重启」+ 点击置重启钩子（Editor 不退出）；
//      失败页「重试 / 返回」+ 重试标记；首次启动（continueBoot）仍「完成 / 返回重选」且不重启；
//      成功页正文无「请重启」与内部路径。
// 交互段（SAF 选择器、真机重启）真机/Play 验证，这里只测纯数据层与 UI 存在性/按钮语义。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgUpdateImportSmoke
{
    const string TMP = @"D:/手游文件夹/tkfm/work/out/settings_import_smoke";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[import-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        try
        {
            if (Directory.Exists(TMP)) Directory.Delete(TMP, true);
            Directory.CreateDirectory(TMP);

            // ---------------- A) DetectTopPrefix ----------------
            Check("prefix.playerdata", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "playerdata/manifest.json", "playerdata/bundles/x.bundle" }) == "playerdata/");
            Check("prefix.root-manifest", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "manifest.json", "bundles\\x.bundle" }) == "");
            Check("prefix.bundles-only", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "bundles/x.bundle", "filelistdata.txt" }) == "");
            Check("prefix.unknown-single", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "data/cg1_assets_all_x.bundle" }) == "data/");
            Check("prefix.junk-mixed", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "__MACOSX/._junk", "bundles/x.bundle" }) == "");
            Check("prefix.multi-unknown", CgUpdateUnpacker.DetectTopPrefix(
                new[] { "aaa/f.txt", "bbb/f.txt" }) == "");

            // ---------------- B) 更新包：Apply + landExtras ----------------
            var data = Path.Combine(TMP, "playerdata");
            var bundles = Path.Combine(data, "bundles");
            Directory.CreateDirectory(bundles);
            string oldCg = "cg99998_assets_all_00000000000000000000000000000aaa.bundle";
            string newCg = "cg99998_assets_all_00000000000000000000000000000bbb.bundle";
            File.WriteAllText(Path.Combine(data, "manifest.json"), new JObject
            {
                ["pages"] = new JObject
                {
                    ["cg99998"] = new JObject { ["bundle"] = "cg99998", ["bundle_file"] = oldCg }
                }
            }.ToString());
            File.WriteAllText(Path.Combine(data, "bundle_index.json"),
                              new JObject { [oldCg] = 1 }.ToString());
            File.WriteAllText(Path.Combine(data, "filelistdata.txt"), oldCg, new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(bundles, oldCg), FakeOld(0x34));

            var updZip = Path.Combine(TMP, "update.zip");
            var scriptBytes = Encoding.UTF8.GetBytes("{\"cmds\":[]}");
            var textBytes = Encoding.UTF8.GetBytes("{\"1\":\"hi\"}");
            var galleryBytes = Encoding.UTF8.GetBytes("{\"chars\":[]}");
            var audioBytes = new byte[] { 1, 2, 3 };
            var bannerBytes = new byte[] { 0x89, 0x50, 0x4e, 0x47, 9, 9 };
            var memoriesBytes = Encoding.UTF8.GetBytes("{\"chapters\":[],\"events\":[]}");
            using (var zfs = File.Create(updZip))
            using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
            {
                Put(z, newCg, FakeOld(0x5a));
                Put(z, "scripts/savg88888.json", scriptBytes);
                Put(z, "text/tc.json", textBytes);
                Put(z, "gallery.json", galleryBytes);
                Put(z, "audio/se1.mp3", audioBytes);
                /* 【2026-12-04】回忆素材：白名单缺 memories/ 与根级 memories.json 时会被当垃圾
                 * skip extra（设备端表现 = 导入成功但回忆没数据）。这里固定住这条落地路径。 */
                Put(z, "memories/banner/es999.png", bannerBytes);
                Put(z, "memories.json", memoriesBytes);
                Put(z, "__MACOSX/junk", new byte[] { 9 });
                Put(z, "bundles/readme.txt", new byte[] { 9 });   // bundles/ 只收 bundle
                Put(z, "readme.txt", new byte[] { 9 });           // 根级散文件不落地
                Put(z, "filelistdata.txt", Encoding.UTF8.GetBytes(newCg + "\nKEPT\n"));
            }

            Check("indexer.isPageBundle", CgUpdateIndexer.IsPageBundle(newCg) &&
                  !CgUpdateIndexer.IsPageBundle("maindata_assets_all_x.bundle"), newCg);

            var plan = CgUpdateUnpacker.Plan(updZip, data);
            Check("upd-plan.add=1", plan.Add.Count == 1 && plan.Add[0] == newCg, string.Join(",", plan.Add));
            Check("upd-plan.delete=1", plan.Delete.Count == 1 && plan.Delete[0] == oldCg,
                  string.Join(",", plan.Delete));
            Check("upd-plan.hasOldBaseline", plan.HasOldBaseline, plan.HasOldBaseline);

            var r1 = CgUpdateUnpacker.Apply(updZip, data, plan, null, landExtras: true);
            Check("upd.ok", r1.Ok, r1.Error);
            Check("upd.added=1", r1.Added == 1, r1.Added);
            Check("upd.deleted=1", r1.Deleted == 1, r1.Deleted);
            Check("upd.extras=5", r1.ExtrasLanded == 5, string.Join(",", r1.Extras));
            Check("upd.extras-memories",
                  File.ReadAllBytes(Path.Combine(data, "memories", "banner", "es999.png")).SequenceEqual(bannerBytes)
                  && File.ReadAllBytes(Path.Combine(data, "memories.json")).SequenceEqual(memoriesBytes),
                  "memories/banner/es999.png + memories.json（回忆素材不在白名单时会被 skip extra）");
            Check("upd.extras-scripts",
                  File.ReadAllBytes(Path.Combine(data, "scripts", "savg88888.json")).SequenceEqual(scriptBytes),
                  "scripts/savg88888.json");
            Check("upd.extras-text",
                  File.ReadAllBytes(Path.Combine(data, "text", "tc.json")).SequenceEqual(textBytes),
                  "text/tc.json");
            /* 【2026-12-01】gallery.json = 派生元数据：设备管线 P2/P4 每次都会重算，
             * 更新包里那份是打包时的旧快照 —— 落地即用旧盖新（实机「更新后角色变少」的放大器），
             * 现在一律跳过、只记日志。avgdata.json 同理。 */
            Check("upd.extras-gallery-skipped",
                  !File.Exists(Path.Combine(data, "gallery.json")),
                  "gallery.json 不落包内快照（由管线重建）");
            Check("upd.extras-audio",
                  File.ReadAllBytes(Path.Combine(data, "audio", "se1.mp3")).SequenceEqual(audioBytes),
                  "audio/se1.mp3");
            Check("upd.junk-skipped",
                  !File.Exists(Path.Combine(data, "readme.txt")) &&
                  !File.Exists(Path.Combine(data, "bundles", "readme.txt")),
                  "no junk landed");
            Check("upd.landed-new-bundle", File.Exists(Path.Combine(bundles, newCg)) &&
                  CgUpdateUnpacker.LooksLikeBundle(File.ReadAllBytes(Path.Combine(bundles, newCg))),
                  newCg);
            Check("upd.old-deleted", !File.Exists(Path.Combine(bundles, oldCg)), oldCg);
            var man = JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")));
            Check("upd.manifest-rewritten", (string)man["pages"]["cg99998"]["bundle_file"] == newCg,
                  (string)man["pages"]["cg99998"]["bundle_file"]);
            var bi = JObject.Parse(File.ReadAllText(Path.Combine(data, "bundle_index.json")));
            Check("upd.bundleIndex-rewritten", bi[newCg] != null && bi[oldCg] == null, newCg);
            Check("upd.filelistdata-from-zip",
                  File.ReadAllText(Path.Combine(data, "filelistdata.txt")).Contains(newCg),
                  "filelistdata.txt");
            Check("upd.report", File.Exists(r1.ReportPath), r1.ReportPath);

            var r2 = CgUpdateUnpacker.Apply(updZip, data);   // 幂等（默认不落 extras）
            Check("upd.idempotent.add=0", r2.Ok && r2.Added == 0 && r2.Deleted == 0, r2.Error);
            Check("upd.idempotent.extras=0", r2.ExtrasLanded == 0, r2.ExtrasLanded);

            // ---------------- C) 完整数据包：Inspect + DoFullImport ----------------
            var fullZip = Path.Combine(TMP, "full.zip");
            var manifestBytes = Encoding.UTF8.GetBytes("{\"pages\":{}}");
            var s1Bytes = Encoding.UTF8.GetBytes("{}");
            var bBytes = new byte[] { 0x77 };
            Array.Resize(ref bBytes, 65);
            bBytes[0] = 0x77;
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("UnityFS"), 0, bBytes, 1, 7);
            using (var zfs = File.Create(fullZip))
            using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
            {
                Put(z, "playerdata/manifest.json", manifestBytes);
                Put(z, "playerdata/scripts/s1.json", s1Bytes);
                Put(z, "playerdata/bundles/" + newCg, bBytes);
                Put(z, "playerdata/.DS_Store", new byte[] { 9 });
                Put(z, "readme.txt", new byte[] { 9 });           // 前缀外条目跳过
            }
            string prefix;
            bool fullImport;
            string err = CgUpdateImportFlow.Inspect(fullZip, out prefix, out fullImport);
            Check("full.inspect", err == null && fullImport && prefix == "playerdata/", err);

            var target = Path.Combine(TMP, "target_playerdata");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "sentinel.txt"), "old");
            CgUpdateImportFlow.DoFullImport(fullZip, prefix, target);
            Check("full.manifest", File.ReadAllBytes(Path.Combine(target, "manifest.json"))
                  .SequenceEqual(manifestBytes), "manifest.json");
            Check("full.script", File.ReadAllBytes(Path.Combine(target, "scripts", "s1.json"))
                  .SequenceEqual(s1Bytes), "scripts/s1.json");
            Check("full.bundle-bytes", File.ReadAllBytes(Path.Combine(target, "bundles", newCg))
                  .SequenceEqual(bBytes), "prefix byte kept");
            Check("full.junk-skipped", !File.Exists(Path.Combine(target, ".DS_Store")) &&
                  !File.Exists(Path.Combine(target, "readme.txt")), "no junk");
            Check("full.sentinel-gone", !File.Exists(Path.Combine(target, "sentinel.txt")), "replaced");
            Check("full.no-staging", !Directory.Exists(Path.Combine(TMP, "playerdata.importing")) &&
                  !Directory.Exists(Path.Combine(TMP, "playerdata.bak")), "clean");
            CgUpdateImportFlow.DoFullImport(fullZip, prefix, target);   // 幂等：整目录替换再来一次
            Check("full.idempotent", File.Exists(Path.Combine(target, "manifest.json")), "2nd run");

            // 根级布局（无前缀）也能识别为完整包
            var rootZip = Path.Combine(TMP, "full_root.zip");
            using (var zfs = File.Create(rootZip))
            using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
                Put(z, "manifest.json", manifestBytes);
            err = CgUpdateImportFlow.Inspect(rootZip, out prefix, out fullImport);
            Check("full.inspect-root-layout", err == null && fullImport && prefix == "", err + " prefix=" + prefix);

            // 更新包（无 manifest）→ 不走完整导入
            err = CgUpdateImportFlow.Inspect(updZip, out prefix, out fullImport);
            Check("upd.inspect-not-full", err == null && !fullImport, err);

            // ---------------- D) 首页设置子页的「游戏数据包」行 ----------------
            var homeGo = new GameObject("CgHomeUi-smoke");
            var home = homeGo.AddComponent<CgHomeUi>();
            home.Initialize(null, new CgData(), null, CgPlayerBootstrap.LoadUiFont());
            home.OpenSettingsPage();
            Check("ui.row-built", home.DataImportRowBuilt, home.DataImportRowBuilt);
            Check("ui.button-label", home.DataImportButtonLabel == "导入 / 更新", home.DataImportButtonLabel);
            var row = homeGo.transform.Find("CgHomeCanvas/SettingsPage/Panel/Content/DataPkg");
            Check("ui.row-node", row != null, "Content/DataPkg");
            int clicks = 0;
            home.OnDataImportRequested = () => clicks++;
            home.PressDataImport();
            Check("ui.click-injected", clicks == 1, clicks);
            Check("ui.no-internal-flow", !home.DataImportFlowRunning, "handler intercepts");
            UnityEngine.Object.DestroyImmediate(homeGo);

            // ---------------- E) 更新后对白表刷新（2026-11-22 实机 bug 回归）----------------
            // 复现实机链路（自造数据 + 现场构建真 AssetBundle）：
            //   基线数据根（stringdata bundle，TextData_sc 2 条）→ 管线跑 → sc.json 落 2 条
            //   → 更新包（同逻辑名新 hash bundle，TextData_sc 多一条 175182）Plan/Apply
            //   → 管线重跑 → sc.json 必须含 175182。
            // 旧版 StageStringdata 在"sc.json 已存在"时跳过写盘 → 本段 refresh.sc-has-new FAIL。
            // 第二次运行带 pipeline_state.json（第一次 SaveState 的 avgdataCrc/audioCrcs 锚点），
            // 同时钉死"锚点不会坑掉文本阶段"（StageStringdata 从不读 state）。
            const string projDir = "Assets/TempCgUpdateSmoke";
            string trRoot = Path.Combine(TMP, "text_refresh", "playerdata");
            string trBundles = Path.Combine(trRoot, "bundles");
            Directory.CreateDirectory(trBundles);
            const string OldBundle = "stringdata_assets_all_00000000000000000000000000000aaa.bundle";
            const string NewBundle = "stringdata_assets_all_00000000000000000000000000000bbb.bundle";
            try
            {
                File.WriteAllBytes(Path.Combine(trBundles, OldBundle),
                    BuildTextDataBundle(projDir, OldBundle,
                        FakeTextData((1001, "旧台词一"), (1002, "旧台词二"))));
                // 同步放一个 avgdata bundle（savg1001，安丝娜 50089 名字色=蓝 16751948），
                // 用来回归 avgdata.json 的 nameClr 恒重写（字段不随 bundle CRC 变化而补不进旧文件）。
                const string AvgBundle = "avgdata_assets_all_nameclr.bundle";
                File.WriteAllBytes(Path.Combine(trBundles, AvgBundle),
                    BuildTextAssetBundle(projDir, AvgBundle, "savg1001",
                        FakeSavg(1001, 4, 5, 50089, 16751948)));

                var trReport1 = new CgPipelineReport();
                PumpPipeline(CgDevicePipeline.Run(trRoot, new CgPipelineOptions
                {
                    SkipImages = true,
                    Log = m => Debug.Log("[pipe] " + m),
                }, trReport1));
                Check("refresh.baseline.no-error", trReport1.Error == null,
                      trReport1.Error ?? trReport1.SummaryLine().Replace('\n', ' '));

                var scPath = Path.Combine(trRoot, "text", "sc.json");
                var sc0 = File.Exists(scPath) ? JObject.Parse(File.ReadAllText(scPath)) : null;
                Check("refresh.baseline-written", sc0 != null && (string)sc0["1001"] == "旧台词一",
                      sc0 == null ? "sc.json 未生成" : $"{sc0.Count}条");
                Check("refresh.baseline-no-new", sc0 != null && sc0["175182"] == null,
                      "175182 应只在更新包之后出现");
                Check("refresh.state-anchors", File.Exists(Path.Combine(trRoot, "pipeline_state.json")),
                      "pipeline_state.json 存在（第二次运行带旧锚点也要刷新文本）");

                // 现场构建的 bundle 里资产名必须能对应 TextData_sc（PumpTextAssets 字典
                // OrdinalIgnoreCase，BuildPipeline 容器键恒小写也认）
                string bundleNames = null;
                try
                {
                    var ab = AssetBundle.LoadFromMemory(CgUpdateUnpacker.Stripped(
                        File.ReadAllBytes(Path.Combine(trBundles, OldBundle))));
                    if (ab != null)
                    {
                        try { bundleNames = string.Join(",", ab.GetAllAssetNames()); }
                        finally { ab.Unload(true); }
                    }
                }
                catch (Exception e) { bundleNames = "EX " + e.Message; }
                Check("refresh.bundle-assetname", bundleNames != null && bundleNames.Split(',')
                          .Any(n => string.Equals(Path.GetFileNameWithoutExtension(n),
                               "TextData_sc", StringComparison.OrdinalIgnoreCase)),
                      bundleNames ?? "(bundle 加载失败)");

                // 更新包：同逻辑名（stringdata.bundle）新 hash 名，TextData 多一条 175182
                string updZip2 = Path.Combine(TMP, "text_refresh", "update.zip");
                using (var zfs = File.Create(updZip2))
                using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
                    Put(z, "bundles/" + NewBundle,
                        BuildTextDataBundle(projDir, NewBundle,
                            FakeTextData((1001, "旧台词一"), (1002, "旧台词二"), (175182, "新增台词"))));
                var plan2 = CgUpdateUnpacker.Plan(updZip2, trRoot);
                Check("refresh.plan", plan2.Add.Count == 1 && plan2.Add[0] == NewBundle &&
                                       plan2.Delete.Count == 1 && plan2.Delete[0] == OldBundle,
                      $"add={string.Join(",", plan2.Add)} del={string.Join(",", plan2.Delete)}");
                var r3 = CgUpdateUnpacker.Apply(updZip2, trRoot, plan2, null, landExtras: true);
                Check("refresh.apply", r3.Ok && r3.Added == 1 && r3.Deleted == 1, r3.Error);
                Check("refresh.old-bundle-gone",
                      File.Exists(Path.Combine(trBundles, NewBundle)) &&
                      !File.Exists(Path.Combine(trBundles, OldBundle)), OldBundle);

                var trReport2 = new CgPipelineReport();
                PumpPipeline(CgDevicePipeline.Run(trRoot, new CgPipelineOptions
                {
                    SkipImages = true,
                    Log = m => Debug.Log("[pipe] " + m),
                }, trReport2));
                Check("refresh.run2.no-error", trReport2.Error == null,
                      trReport2.Error ?? trReport2.SummaryLine().Replace('\n', ' '));
                var sc1 = JObject.Parse(File.ReadAllText(scPath));
                Check("refresh.sc-has-new", (string)sc1["175182"] == "新增台词",
                      $"{sc1.Count}条; 175182={(string)sc1["175182"] ?? "(缺失)"}");
                Check("refresh.sc-keeps-old", (string)sc1["1001"] == "旧台词一",
                      (string)sc1["1001"] ?? "(缺失)");

                // ---- avgdata.json 的 nameClr 恒重写（2026-11-29 实机 bug 回归）----
                // 现场：设备旧 avgdata.json 无 nameClr（双胞胎/自定义说话人显示粉而非蓝）。
                // 把基线产物剥成"旧版无 nameClr"，再跑一次管线——此时 avgdata bundle 未变，
                // 旧实现 skipWrite=true 会整份跳过 avgdata.json → nameClr 永远补不进 → FAIL。
                var avgPath = Path.Combine(trRoot, "avgdata.json");
                var avgObj = JObject.Parse(File.ReadAllText(avgPath));
                var s1 = avgObj["savg1001"] as JObject;
                Check("refresh.nameclr.baseline",
                      s1?["nameClr"] is JArray a0 && a0.Count == 1 && (int)a0[0] == 16751948,
                      s1 == null ? "savg1001 缺失" : s1.ToString(Newtonsoft.Json.Formatting.None));
                s1.Remove("nameClr");                       // 模拟旧版文件（无该字段）
                File.WriteAllText(avgPath, avgObj.ToString(Newtonsoft.Json.Formatting.Indented));
                var trReport3 = new CgPipelineReport();
                PumpPipeline(CgDevicePipeline.Run(trRoot, new CgPipelineOptions
                {
                    SkipImages = true,
                    Log = m => Debug.Log("[pipe] " + m),
                }, trReport3));
                Check("refresh.nameclr.run3.no-error", trReport3.Error == null,
                      trReport3.Error ?? "");
                var avg2 = JObject.Parse(File.ReadAllText(avgPath));
                Check("refresh.nameclr-restored",
                      avg2["savg1001"]?["nameClr"] is JArray a1 && a1.Count == 1 && (int)a1[0] == 16751948,
                      avg2["savg1001"]?["nameClr"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "(缺失)");
            }
            finally
            {
                if (!AssetDatabase.DeleteAsset(projDir))
                    try { Directory.Delete(projDir, true); } catch { }
            }

            // ---------------- F) 结果页：完成并重启 / 重试返回（2026-12-06）----------------
            // 真机口径：设置页成功页 =「完成并重启」，点按钮**或按返回键**都 → 清理暂存包
            // → 进程级重启（Editor 下只置 RestartRequestedForTest，不退出）；失败页 =
            //「重试 / 返回」，重试置 RetryRequestedForTest（外层 Run 循环回到二选一引导页）；
            // 首次启动入口（continueBoot）保持「完成 / 返回重选」，绝不请求重启。
            // 走真实 FinishPage（FinishPageForTest），手动泵协程 + 程序化点按钮/注入返回键。
            string finishLog = "";
            Action<string> flog = s => { finishLog = s; Debug.Log("[import-smoke][finish] " + s); };

            // F1 设置页成功页：「完成并重启」+ 点击置重启钩子 + 正文无「请重启」/内部路径
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            var finish = new CoPump(CgUpdateImportFlow.FinishPageForTest(
                "完整数据包导入完成\n\n/data/user/0/com.tkfm.cgplayer/files/playerdata\n\n"
                + "共 12 个文件\n216 角色 / 632 CG / 313 spine 分类 · 2301 剧本\n\n请重启播放器后生效",
                flog));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            Check("finish.success.primary-label", ImportLabel("Primary") == "完成并重启", ImportLabel("Primary"));
            Check("finish.success.single-button", !ImportNodeActive("Secondary"), "secondary hidden");
            string finishBody = ImportBody();
            Check("finish.success.no-restart-hint", !finishBody.Contains("请重启"), finishBody);
            Check("finish.success.no-internal-path", !finishBody.Contains("/data/user/0"), finishBody);
            Check("finish.success.restart-not-yet", !CgUpdateImportFlow.RestartRequestedForTest, "before click");
            ClickImport("Primary");
            PumpToEnd(finish, 40);
            Check("finish.success.pump-done", finish.Done, "coroutine ended");
            Check("finish.success.restart-requested", CgUpdateImportFlow.RestartRequestedForTest, finishLog);

            // F1b 设置页成功页：按返回键也请求重启（2026-12-06 口径：与「完成并重启」一致）
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            AndroidImportUi.ResetCancelInjectionForTest();
            finish = new CoPump(CgUpdateImportFlow.FinishPageForTest(
                "数据包更新完成\n\n新增 0 · 替换 0 · 保留 1772\n\n请重启播放器后生效", flog));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            AndroidImportUi.InjectCancelForTest();   // 模拟手机返回键（edit-mode 无法真按键）
            PumpToEnd(finish, 40);
            Check("finish.success.esc-pump-done", finish.Done, "coroutine ended");
            Check("finish.success.esc-restart-requested",
                  AndroidImportUi.LastCancelled && CgUpdateImportFlow.RestartRequestedForTest,
                  finishLog);

            // F2 设置页失败页：重试 / 返回（重试 → 重试标记，不请求重启）
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            finish = new CoPump(CgUpdateImportFlow.FinishPageForTest(
                "导入失败\n\n所选文件不是 zip 数据包（请选 .zip 文件）", flog));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            Check("finish.fail.primary-label", ImportLabel("Primary") == "重试", ImportLabel("Primary"));
            Check("finish.fail.secondary-label", ImportLabel("Secondary") == "返回", ImportLabel("Secondary"));
            Check("finish.fail.secondary-visible", ImportNodeActive("Secondary"), "two buttons");
            Check("finish.fail.advice", ImportBody().Contains("存储空间"), ImportBody());
            ClickImport("Primary");
            PumpToEnd(finish, 40);
            Check("finish.fail.pump-done", finish.Done, "coroutine ended");
            Check("finish.fail.retry-requested",
                  CgUpdateImportFlow.RetryRequestedForTest && !CgUpdateImportFlow.RestartRequestedForTest,
                  finishLog);

            // F3 设置页失败页：返回 = 不重试、不重启
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            finish = new CoPump(CgUpdateImportFlow.FinishPageForTest("导入失败\n\n解析更新包出错", flog));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            ClickImport("Secondary");
            PumpToEnd(finish, 40);
            Check("finish.fail.back-no-retry",
                  !CgUpdateImportFlow.RetryRequestedForTest && !CgUpdateImportFlow.RestartRequestedForTest,
                  finishLog);

            // F4 首次启动成功页：仍「完成」+ 正在继续启动，不请求重启
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            finish = new CoPump(CgUpdateImportFlow.FinishPageForTest(
                "数据包更新完成\n\n新增 0 · 替换 0 · 保留 1772\n\n请重启播放器后生效", flog,
                continueBoot: true));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            Check("finish.boot.primary-label", ImportLabel("Primary") == "完成", ImportLabel("Primary"));
            Check("finish.boot.continue-hint", ImportBody().Contains("正在继续启动"), ImportBody());
            ClickImport("Primary");
            PumpToEnd(finish, 40);
            Check("finish.boot.no-restart", !CgUpdateImportFlow.RestartRequestedForTest, finishLog);

            // F5 首次启动失败页：「返回重选」单按钮，不重启/不重试
            CgUpdateImportFlow.ResetRestartAndRetryForTest();
            finish = new CoPump(CgUpdateImportFlow.FinishPageForTest(
                "导入失败\n\n复制后的数据包不存在", flog, continueBoot: true));
            PumpUntil(finish, () => ImportNode("Primary") != null, 40);
            Check("finish.boot-fail.primary-label", ImportLabel("Primary") == "返回重选", ImportLabel("Primary"));
            Check("finish.boot-fail.single-button", !ImportNodeActive("Secondary"), "secondary hidden");
            ClickImport("Primary");
            PumpToEnd(finish, 40);
            Check("finish.boot-fail.no-restart",
                  !CgUpdateImportFlow.RestartRequestedForTest && !CgUpdateImportFlow.RetryRequestedForTest,
                  finishLog);
        }
        catch (Exception e)
        {
            Check("no-exception", false, e.ToString());
            Debug.LogException(e);
        }
        finally
        {
            Directory.CreateDirectory(TMP);
            File.WriteAllText(Path.Combine(TMP, "import_smoke.json"),
                              Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented));
            if (fails.Count > 0) Debug.LogError("[import-smoke] FAIL: " + string.Join(" | ", fails));
            else Debug.Log("[import-smoke] ALL PASS (" + result.Count + " checks)");
            EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        }
    }

    static byte[] FakeOld(byte prefix)
    {
        var b = new byte[64];
        b[0] = prefix;
        Buffer.BlockCopy(Encoding.ASCII.GetBytes("UnityFS"), 0, b, 1, 7);
        return b;
    }

    static void Put(ZipArchive z, string name, byte[] bytes)
    {
        var e = z.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest);
        using (var s = e.Open()) s.Write(bytes, 0, bytes.Length);
    }

    // ---------------- E) 辅助 ----------------

    /// <summary>P3 表二进制：u32 count + count×{ u32 textID, u16 len, UTF-8 }
    /// （CgPacketTables.TryReadTextData 同构）。</summary>
    static byte[] FakeTextData(params (int id, string s)[] rows)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(rows.Length);
            foreach (var (id, s) in rows)
            {
                var b = Encoding.UTF8.GetBytes(s);
                w.Write(id);
                w.Write((ushort)b.Length);
                w.Write(b);
            }
            w.Flush();
            return ms.ToArray();
        }
    }

    /// <summary>
    /// 现场构建真 AssetBundle：内部一个 TextAsset（TextData_sc.bytes）。
    /// BuildPipeline 会把容器键小写成 "…/textdata_sc.bytes"，与真机 Addressables 包的
    /// PascalCase 键不同——管线侧 PumpTextAssets 的 asset 名字典已 OrdinalIgnoreCase
    /// （2026-11-22 诊断实证：对序列化文件原位补丁大小写会连 LoadAsset 一起弄坏，
    /// 不可走补丁路线），故这里不再处理大小写。
    /// 产物加 1 字节前缀与真机同款（Apply LooksLikeBundle / OpenBundle Stripped 口径）。
    /// projDir = Assets 下的临时资产目录（用完即删）。
    /// </summary>
    static byte[] BuildTextDataBundle(string projDir, string bundleName, byte[] textData)
    {
        return BuildTextAssetBundle(projDir, bundleName, "TextData_sc", textData);
    }

    /// <summary>通用：内部一个 TextAsset（assetName，无扩展名→.bytes）。返回带 1 字节前缀的 bundle。</summary>
    static byte[] BuildTextAssetBundle(string projDir, string bundleName, string assetName, byte[] bytes)
    {
        string outDir = Path.Combine(TMP, "bundle_build");
        Directory.CreateDirectory(outDir);
        if (Directory.Exists(projDir)) AssetDatabase.DeleteAsset(projDir);
        Directory.CreateDirectory(projDir);
        string assetPath = projDir + "/" + assetName + ".bytes";
        File.WriteAllBytes(assetPath, bytes);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        try
        {
            var build = new AssetBundleBuild
            {
                assetBundleName = bundleName,
                assetNames = new[] { assetPath },
            };
            foreach (var f in Directory.GetFiles(outDir)) File.Delete(f);
            if (!BuildPipeline.BuildAssetBundles(outDir, new[] { build },
                    BuildAssetBundleOptions.ChunkBasedCompression,
                    EditorUserBuildSettings.activeBuildTarget))
                throw new Exception("BuildPipeline.BuildAssetBundles 失败: " + bundleName);
            string built = Path.Combine(outDir, bundleName);
            if (!File.Exists(built)) throw new Exception("bundle 产物缺失: " + built);
            var raw = File.ReadAllBytes(built);
            var prefixed = new byte[raw.Length + 1];
            prefixed[0] = 0x5a;
            Buffer.BlockCopy(raw, 0, prefixed, 1, raw.Length);
            return prefixed;
        }
        finally
        {
            AssetDatabase.DeleteAsset(projDir);
        }
    }

    /// <summary>造最小合法 savg 二进制（CgSavgParser 布局）：头部 4×u16（sid,bg,bgm,actorCnt=1）
    /// + actorAy(u16) + evtCount(u16=0) + 尾部 dataVer=2 / particleCount=0 / actorClothAy(1B)
    /// / actorNameClrAy(1×i32=nameClr)。让解析器产出 actors=[[cid,0]]、nameClr=[nameClr]。</summary>
    static byte[] FakeSavg(int sid, int bg, int bgm, int charID, int nameClr)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write((ushort)sid); w.Write((ushort)bg); w.Write((ushort)bgm); w.Write((ushort)1);
            w.Write((ushort)charID);   // actorAy[0]
            w.Write((ushort)0);        // evtCount
            w.Write(2);                // dataVer
            w.Write((ushort)0);        // particleCount
            w.Write((byte)0);          // actorClothAy[0]
            w.Write(nameClr);          // actorNameClrAy[0]
            w.Flush();
            return ms.ToArray();
        }
    }

    /// <summary>batchmode 手动泵（CgDevicePipelineSmoke.Pump 同款；yield null 直接继续）。</summary>
    static void PumpPipeline(IEnumerator it)
    {
        while (it.MoveNext()) { }
    }

    // ---------------- F) 辅助：手动协程泵 + 导入覆盖层节点读取 ----------------

    /// <summary>edit-mode 手动泵协程：Unity 运行时才会自动展开 `yield return IEnumerator`，
    /// 手动 MoveNext 必须自己压栈（否则嵌套的子协程根本不执行）。</summary>
    sealed class CoPump
    {
        readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        public CoPump(IEnumerator root) { stack.Push(root); }
        public bool Done => stack.Count == 0;
        public void Step()
        {
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                if (top.Current is IEnumerator sub) { stack.Push(sub); continue; }
                return;   // 一次 yield（null / WaitForSeconds 等）算一步
            }
        }
    }

    static void PumpUntil(CoPump p, Func<bool> cond, int maxSteps)
    {
        for (int i = 0; i < maxSteps && !p.Done && !cond(); i++) p.Step();
    }

    static void PumpToEnd(CoPump p, int maxSteps)
    {
        for (int i = 0; i < maxSteps && !p.Done; i++) p.Step();
    }

    static GameObject ImportNode(string name)
    {
        var root = GameObject.Find("TkfmImportUi");
        var t = root != null ? root.transform.Find("Design/Card/" + name) : null;
        return t != null ? t.gameObject : null;
    }

    static bool ImportNodeActive(string name)
    {
        var go = ImportNode(name);
        return go != null && go.activeSelf;
    }

    static string ImportBody()
    {
        var go = ImportNode("Body");
        var t = go != null ? go.GetComponent<Text>() : null;
        return t != null ? t.text : "";
    }

    static string ImportLabel(string buttonName)
    {
        var go = ImportNode(buttonName);
        var t = go != null ? go.transform.Find("Label") : null;
        var txt = t != null ? t.GetComponent<Text>() : null;
        return txt != null ? txt.text : "";
    }

    static void ClickImport(string buttonName)
    {
        var go = ImportNode(buttonName);
        var btn = go != null ? go.GetComponent<Button>() : null;
        if (btn != null) btn.onClick.Invoke();
        else Debug.LogError("[import-smoke] 点不到导入页按钮 " + buttonName);
    }
}
