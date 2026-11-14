// 设置页「导入/更新游戏包数据」冒烟（edit-mode，不进 Play Mode，全部临时目录自造数据）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgUpdateImportSmoke.Run -logFile out/update_import_smoke.log -quit
//
// 四组测试：
//   A) DetectTopPrefix：zip 内部布局识别（有前缀 / 无前缀 / 纯 bundles / 杂物混入 / 未知目录）；
//   B) 更新包：mini zip Apply(landExtras) 的落地/删旧/manifest 与 bundle_index 改写/
//      附加文件落地/垃圾跳过/filelistdata 基线写回/幂等（不依赖真机数据）；
//   C) 完整数据包：Inspect 分派 + DoFullImport 解压换入/备份回滚/前缀剥离/垃圾跳过/幂等；
//   D) 首页设置子页的「游戏数据包」行：构建、文字、点击注入（OnDataImportRequested）。
// 交互段（SAF 选择器、协程编排）真机/Play 验证，这里只测纯数据层与 UI 存在性。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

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
            using (var zfs = File.Create(updZip))
            using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
            {
                Put(z, newCg, FakeOld(0x5a));
                Put(z, "scripts/savg88888.json", scriptBytes);
                Put(z, "text/tc.json", textBytes);
                Put(z, "gallery.json", galleryBytes);
                Put(z, "audio/se1.mp3", audioBytes);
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
            Check("upd.extras=4", r1.ExtrasLanded == 4, string.Join(",", r1.Extras));
            Check("upd.extras-scripts",
                  File.ReadAllBytes(Path.Combine(data, "scripts", "savg88888.json")).SequenceEqual(scriptBytes),
                  "scripts/savg88888.json");
            Check("upd.extras-text",
                  File.ReadAllBytes(Path.Combine(data, "text", "tc.json")).SequenceEqual(textBytes),
                  "text/tc.json");
            Check("upd.extras-gallery",
                  File.ReadAllBytes(Path.Combine(data, "gallery.json")).SequenceEqual(galleryBytes),
                  "gallery.json");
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
}
