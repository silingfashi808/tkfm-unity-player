// 增量解包器 L1 冒烟（edit-mode，不进 Play Mode）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgUpdateUnpackerSmoke.Run -logFile out/update_unpack_smoke.log -quit
//
// 两组测试：
//   A) 真实更新包 + 真实 playerdata 做 PlanOnly（绝不落地），验证差集口径；
//   B) 临时目录 + mini zip 做 Apply，验证落地/删旧/索引修复/缺项容错/幂等。
// 临时目录在 work/out/incremental_1104/unpack_smoke/，不动真实 playerdata。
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

public static class CgUpdateUnpackerSmoke
{
    const string REAL_ZIP = @"C:/Users/19342/Downloads/1104-06更新包(2).zip";
    const string REAL_DATA = @"D:/Unity/exp/playerdata";
    const string TMP = @"D:/手游文件夹/tkfm/work/out/incremental_1104/unpack_smoke";
    const string MISSING = "es_001_tc_assets_all_fcaab51a522d9dda5f5d433b68ffe179.bundle";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[unpack-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        try
        {
            // ---------------- A) 真实包 PlanOnly ----------------
            var rp = CgUpdateUnpacker.Plan(REAL_ZIP, REAL_DATA);
            Check("real-plan.add=72", rp.Add.Count == 72, rp.Add.Count);
            Check("real-plan.delete=3", rp.Delete.Count == 3, string.Join(",", rp.Delete));
            Check("real-plan.rename=3", rp.RenameFrom.Count == 3, rp.RenameFrom.Count);
            Check("real-plan.missing-has-es001tc", rp.Missing.Contains(MISSING),
                  "missing=" + rp.Missing.Count + " first=" + (rp.Missing.FirstOrDefault() ?? "-"));
            Check("real-plan.keep~503", rp.Keep.Count >= 500, rp.Keep.Count);
            Check("real-plan.has-new-filelist", !string.IsNullOrEmpty(rp.NewFileListText),
                  rp.NewFileListText?.Length ?? 0);

            // ---------------- B) mini zip Apply ----------------
            if (Directory.Exists(TMP)) Directory.Delete(TMP, true);
            var data = Path.Combine(TMP, "playerdata");
            var bundles = Path.Combine(data, "bundles");
            Directory.CreateDirectory(bundles);
            File.Copy(Path.Combine(REAL_DATA, "manifest.json"), Path.Combine(data, "manifest.json"));
            File.Copy(Path.Combine(REAL_DATA, "bundle_index.json"), Path.Combine(data, "bundle_index.json"));

            string oldCg = "cg10106_assets_all_e73ee805bdc7a6486ddf5ac0618902f6.bundle";
            string oldMain = "maindata_assets_all_400cd8e83f611efdd3930f52d2b378ed.bundle";
            string newCg, newMain, newPage;
            byte[] newCgBytes, newMainBytes, newPageBytes;
            using (var fs = File.OpenRead(REAL_ZIP))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                newCg = z.Entries.Select(e => e.FullName).First(n => n.Contains("cg10106_assets_all_"));
                newMain = z.Entries.Select(e => e.FullName).First(n => n.Contains("maindata_assets_all_"));
                newPage = z.Entries.Select(e => e.FullName).First(n => n.Contains("cg10216_assets_all_"));
                newCgBytes = Entry(z, newCg); newMainBytes = Entry(z, newMain); newPageBytes = Entry(z, newPage);
            }
            newCg = Path.GetFileName(newCg); newMain = Path.GetFileName(newMain); newPage = Path.GetFileName(newPage);

            // 旧文件：阶段 1 只校验头，不加载 bundle，用「随机前缀 + UnityFS 头」的占位即可
            File.WriteAllBytes(Path.Combine(bundles, oldCg), FakeOld(0x34));
            File.WriteAllBytes(Path.Combine(bundles, oldMain), FakeOld(0xa6));
            // 旧清单基线：2 个旧名 + 1 个无关常驻名
            const string KEPT = "cg10011_assets_all_05a78c964790b63a7a164bc723888771.bundle";
            File.WriteAllText(Path.Combine(data, "filelistdata.txt"),
                              string.Join("\n", new[] { oldCg, oldMain, KEPT }), new UTF8Encoding(false));

            var miniZip = Path.Combine(TMP, "mini.zip");
            using (var zfs = File.Create(miniZip))
            using (var z = new ZipArchive(zfs, ZipArchiveMode.Create))
            {
                Put(z, newCg, newCgBytes); Put(z, newMain, newMainBytes); Put(z, newPage, newPageBytes);
                Put(z, "filelistdata.txt", Encoding.UTF8.GetBytes(
                    string.Join("\n", new[] { newCg, newMain, newPage, KEPT, MISSING })));
            }

            var mp = CgUpdateUnpacker.Plan(miniZip, data);
            Check("mini-plan.add=3", mp.Add.Count == 3, string.Join(",", mp.Add));
            Check("mini-plan.delete=2", mp.Delete.Count == 2, string.Join(",", mp.Delete));
            Check("mini-plan.rename=2", mp.RenameFrom.Count == 2, mp.RenameFrom.Count);
            Check("mini-plan.hasOldBaseline", mp.HasOldBaseline, mp.HasOldBaseline);
            Check("mini-plan.missing=es001tc", mp.Missing.Count == 1 && mp.Missing[0] == MISSING,
                  string.Join(",", mp.Missing));

            var r1 = CgUpdateUnpacker.Apply(miniZip, data, mp);
            Check("apply.ok", r1.Ok, r1.Error);
            Check("apply.added=3", r1.Added == 3, r1.Added);
            Check("apply.deleted=2", r1.Deleted == 2, r1.Deleted);
            Check("apply.pagesFixed=2", r1.ManifestPagesFixed == 2, r1.ManifestPagesFixed);
            Check("apply.indexKeysFixed=2", r1.BundleIndexKeysFixed == 2, r1.BundleIndexKeysFixed);
            Check("apply.missing=1", r1.Missing.Count == 1, string.Join(",", r1.Missing));

            Check("landed.newCg-exists", File.Exists(Path.Combine(bundles, newCg)), newCg);
            Check("landed.prefix-kept", CgUpdateUnpacker.LooksLikeBundle(
                  File.ReadAllBytes(Path.Combine(bundles, newCg))), "UnityFS @ offset 1");
            Check("landed.bytes-identical", File.ReadAllBytes(Path.Combine(bundles, newCg))
                  .SequenceEqual(newCgBytes), newCgBytes.Length);
            Check("landed.old-deleted", !File.Exists(Path.Combine(bundles, oldCg)) &&
                  !File.Exists(Path.Combine(bundles, oldMain)), "old gone");

            var man = JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")));
            var p61 = (string)man["pages"]["cg11061"]["bundle_file"];
            var p62 = (string)man["pages"]["cg11062"]["bundle_file"];
            Check("manifest.cg11061-rewritten", p61 == newCg, p61);
            Check("manifest.cg11062-rewritten", p62 == newCg, p62);
            Check("manifest.bundle-field-rewritten",
                  (string)man["pages"]["cg11061"]["bundle"] == newCg.Substring(0, newCg.Length - 7),
                  (string)man["pages"]["cg11061"]["bundle"]);

            var bi = JObject.Parse(File.ReadAllText(Path.Combine(data, "bundle_index.json")));
            Check("bundle_index.new-key", bi[newCg] != null, newCg);
            Check("bundle_index.old-key-gone", bi[oldCg] == null, oldCg);
            Check("report-written", File.Exists(r1.ReportPath), r1.ReportPath);

            // 幂等：第二次跑不应再落地/删除
            var r2 = CgUpdateUnpacker.Apply(miniZip, data);
            Check("idempotent.add=0", r2.Added == 0, r2.Added);
            Check("idempotent.delete=0", r2.Deleted == 0, r2.Deleted);
            Check("idempotent.ok", r2.Ok, r2.Error);
        }
        catch (Exception e)
        {
            Check("no-exception", false, e.ToString());
            Debug.LogException(e);
        }
        finally
        {
            Directory.CreateDirectory(TMP);
            File.WriteAllText(Path.Combine(TMP, "unpack_smoke.json"),
                              Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented));
            if (fails.Count > 0) Debug.LogError("[unpack-smoke] FAIL: " + string.Join(" | ", fails));
            else Debug.Log("[unpack-smoke] ALL PASS (" + result.Count + " checks)");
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

    static byte[] Entry(ZipArchive z, string name)
    {
        using (var s = z.GetEntry(name).Open())
        using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }

    static void Put(ZipArchive z, string name, byte[] bytes)
    {
        var e = z.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest);
        using (var s = e.Open()) s.Write(bytes, 0, bytes.Length);
    }
}
