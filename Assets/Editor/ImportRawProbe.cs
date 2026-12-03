// 目录源导入（游戏原始 files/data 目录）纯数据层冒烟（edit-mode，不进 Play Mode）。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod ImportRawProbe.Run -logFile out/import_raw_probe.log -quit
//
// 覆盖 2026-12-03 实机反馈 #1 的 L1 部分（不碰 SAF / UI / 设备管线）：
//   A) PlanFromDir：空数据根 → 全量 Add；带 filelistdata.txt 时作为新基线；
//   B) ApplyFromDir：bundle 原样落地（1 字节前缀保留）、filelist 基线写回、报告、垃圾不落地；
//   C) 幂等：第二次 Add=0 / Delete=0 / Keep=N；
//   D) 更新语义：同逻辑名新 hash → Add=1 / Delete=1 / Rename 1 对；
//   E) deleteLanded（Android 暂存副本专用）：只删已落地 bundle，非 bundle 文件保留；
//   F) 错误路径：目录不存在 → DirectoryNotFoundException。
// 目录布局模拟游戏 files/data（bundle 全平铺 + filelistdata.txt），临时目录自造数据。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class ImportRawProbe
{
    const string TMP = @"D:/手游文件夹/tkfm/work/out/import_raw_probe";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[raw-probe] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        try
        {
            if (Directory.Exists(TMP)) Directory.Delete(TMP, true);

            // ---------------- A) PlanFromDir：空数据根 ----------------
            string raw = Path.Combine(TMP, "files", "data");   // 模拟游戏 files/data
            Directory.CreateDirectory(raw);
            string b1 = "cg90001_assets_all_00000000000000000000000000000001.bundle";
            string b2 = "avgdata_assets_all_00000000000000000000000000000002.bundle";
            string b3 = "stringdata_assets_all_00000000000000000000000000000003.bundle";
            File.WriteAllBytes(Path.Combine(raw, b1), FakeBundle(0x11));
            File.WriteAllBytes(Path.Combine(raw, b2), FakeBundle(0x12));
            File.WriteAllBytes(Path.Combine(raw, b3), FakeBundle(0x13));
            File.WriteAllText(Path.Combine(raw, "readme.txt"), "not a bundle");
            File.WriteAllText(Path.Combine(raw, "filelistdata.txt"),
                              string.Join("\n", new[] { b1, b2, b3 }), new UTF8Encoding(false));

            string target = Path.Combine(TMP, "playerdata");
            var plan = CgUpdateUnpacker.PlanFromDir(raw, target);
            Check("plan.add=3", plan.Add.Count == 3, string.Join(",", plan.Add));
            Check("plan.delete=0", plan.Delete.Count == 0, plan.Delete.Count);
            Check("plan.keep=0", plan.Keep.Count == 0, plan.Keep.Count);
            Check("plan.filelist-baseline", !string.IsNullOrEmpty(plan.NewFileListText),
                  plan.NewFileListText?.Length ?? 0);

            // ---------------- B) ApplyFromDir：落地口径 ----------------
            var r1 = CgUpdateUnpacker.ApplyFromDir(raw, target, plan, null, landExtras: true);
            Check("apply.ok", r1.Ok, r1.Error);
            Check("apply.added=3", r1.Added == 3, r1.Added);
            Check("apply.bundle-bytes-prefix-kept",
                  File.ReadAllBytes(Path.Combine(target, "bundles", b1)).SequenceEqual(FakeBundle(0x11)),
                  b1);
            Check("apply.filelist-written",
                  File.ReadAllText(Path.Combine(target, "filelistdata.txt")).Contains(b1),
                  "filelistdata.txt");
            Check("apply.report", File.Exists(r1.ReportPath), r1.ReportPath);
            Check("apply.junk-skipped", !File.Exists(Path.Combine(target, "readme.txt")), "readme.txt");

            // ---------------- C) 幂等 ----------------
            var plan2 = CgUpdateUnpacker.PlanFromDir(raw, target);
            Check("idem.plan.add=0", plan2.Add.Count == 0, plan2.Add.Count);
            Check("idem.plan.keep=3", plan2.Keep.Count == 3, plan2.Keep.Count);
            var r2 = CgUpdateUnpacker.ApplyFromDir(raw, target, plan2);
            Check("idem.apply", r2.Ok && r2.Added == 0 && r2.Deleted == 0, r2.Error);

            // ---------------- D) 更新语义：同逻辑名新 hash ----------------
            string b1new = "cg90001_assets_all_0000000000000000000000000000000f.bundle";
            File.Delete(Path.Combine(raw, b1));
            File.WriteAllBytes(Path.Combine(raw, b1new), FakeBundle(0x22));
            var plan3 = CgUpdateUnpacker.PlanFromDir(raw, target);
            Check("upd.plan.add=1", plan3.Add.Count == 1 && plan3.Add[0] == b1new,
                  string.Join(",", plan3.Add));
            Check("upd.plan.delete=1", plan3.Delete.Count == 1 && plan3.Delete[0] == b1,
                  string.Join(",", plan3.Delete));
            Check("upd.plan.rename", plan3.RenameFrom.Count == 1 && plan3.RenameTo[0] == b1new,
                  string.Join(",", plan3.RenameFrom) + " -> " + string.Join(",", plan3.RenameTo));
            var r3 = CgUpdateUnpacker.ApplyFromDir(raw, target, plan3, null, landExtras: true);
            Check("upd.ok", r3.Ok && r3.Added == 1 && r3.Deleted == 1, r3.Error);
            Check("upd.old-gone", !File.Exists(Path.Combine(target, "bundles", b1)), b1);
            Check("upd.new-present", File.Exists(Path.Combine(target, "bundles", b1new)), b1new);

            // ---------------- E) deleteLanded（Android 暂存副本专用） ----------------
            string raw2 = Path.Combine(TMP, "raw2");
            Directory.CreateDirectory(raw2);
            string c1 = "cb90001_assets_all_00000000000000000000000000000004.bundle";
            File.WriteAllBytes(Path.Combine(raw2, c1), FakeBundle(0x33));
            File.WriteAllText(Path.Combine(raw2, "filelistdata.txt"), c1, new UTF8Encoding(false));
            string target2 = Path.Combine(TMP, "playerdata2");
            var r4 = CgUpdateUnpacker.ApplyFromDir(raw2, target2, null, null, landExtras: true,
                                                   deleteLanded: true);
            Check("move.ok", r4.Ok && r4.Added == 1, r4.Error);
            Check("move.bundle-source-deleted", !File.Exists(Path.Combine(raw2, c1)), c1);
            Check("move.filelist-kept", File.Exists(Path.Combine(raw2, "filelistdata.txt")),
                  "filelistdata.txt");
            Check("move.target-landed", File.Exists(Path.Combine(target2, "bundles", c1)), c1);

            // ---------------- F) 错误路径 ----------------
            bool threw = false;
            try { CgUpdateUnpacker.PlanFromDir(Path.Combine(TMP, "nope"), target); }
            catch (DirectoryNotFoundException) { threw = true; }
            Check("error.missing-dir", threw, "DirectoryNotFoundException");
        }
        catch (Exception e)
        {
            Check("no-exception", false, e.ToString());
            Debug.LogException(e);
        }
        finally
        {
            Directory.CreateDirectory(TMP);
            File.WriteAllText(Path.Combine(TMP, "raw_probe.json"),
                              Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented));
            if (fails.Count > 0) Debug.LogError("[raw-probe] FAIL: " + string.Join(" | ", fails));
            else Debug.Log("[raw-probe] ALL PASS (" + result.Count + " checks)");
            EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        }
    }

    /// <summary>真机同款 bundle 头：1 字节随机前缀 + "UnityFS"（LooksLikeBundle 口径）。</summary>
    static byte[] FakeBundle(byte prefix)
    {
        var b = new byte[64];
        b[0] = prefix;
        Buffer.BlockCopy(Encoding.ASCII.GetBytes("UnityFS"), 0, b, 1, 7);
        return b;
    }
}
