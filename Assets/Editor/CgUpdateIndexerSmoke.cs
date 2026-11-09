// 增量解包器 L2（页索引）冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgUpdateIndexerSmoke.Run -logFile out/indexer_smoke.log -quit
//
// 三组测试，全部在临时目录里跑（不动 D:/Unity/exp/playerdata）：
//   A) 新页：从更新包提取 cg10216/cg10217 → AddMissingPages → 断言 4 页
//      （cg12161/cg12162/cg12171/cg12172，key 来自 prefab 名而不是 bundle 名）
//   B) 回归：把已有页 cg11061（cg10106 bundle）的条目从临时 manifest 删掉后重建，
//      断言 node_scale=12.0、animations/skins 与 PC 侧原值一致 —— 这是"算得对不对"的硬证据
//   C) 幂等：再跑一次 added=0
//
// 平台前提：Android bundle 只能在 Android 构建目标下 LoadFromMemory，
// 脚本会检查 activeBuildTarget，不是 Android 就先切过去。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgUpdateIndexerSmoke
{
    const string REAL_ZIP = @"C:/Users/19342/Downloads/1104-06更新包(2).zip";
    const string BASE_ZIP = @"D:/手游文件夹/tkfm/tkfm.zip";
    const string SRC_DATA = @"D:/Unity/exp/playerdata";
    const string TMP = @"D:/手游文件夹/tkfm/work/out/incremental_1104/indexer_smoke";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[indexer-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        try
        {
            // ---------------- 平台前提 ----------------
            var bt = EditorUserBuildSettings.activeBuildTarget;
            Debug.Log($"[indexer-smoke] activeBuildTarget={bt}");
            if (bt != BuildTarget.Android)
            {
                Debug.Log("[indexer-smoke] 切换到 Android 构建目标（Android bundle 只能在 Android 目标下加载）");
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                bt = EditorUserBuildSettings.activeBuildTarget;
            }
            Check("platform.is-android", bt == BuildTarget.Android, bt.ToString());

            // ---------------- 准备临时 dataRoot ----------------
            var data = Path.Combine(TMP, "playerdata");
            var bundlesDir = Path.Combine(data, "bundles");
            if (Directory.Exists(TMP)) Directory.Delete(TMP, true);
            Directory.CreateDirectory(bundlesDir);
            File.Copy(Path.Combine(SRC_DATA, "manifest.json"), Path.Combine(data, "manifest.json"));
            var origPages = (JObject)JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")))["pages"];

            // 新页来源：更新包里的 cg10216 / cg10217
            var added = Extract(REAL_ZIP, bundlesDir, n =>
                n.StartsWith("cg10216_", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("cg10217_", StringComparison.OrdinalIgnoreCase));
            Check("prepare.new-bundles=2", added.Count == 2, string.Join(",", added));

            // 回归来源：基线包里的 cg10106（manifest 里 cg11061/cg11062 指向它）
            var baseBundles = Extract(BASE_ZIP, bundlesDir, n =>
                n.Contains("cg10106_assets_all_"), prefix: "files/data/");
            Check("prepare.base-bundle=1", baseBundles.Count == 1, string.Join(",", baseBundles));

            // ---------------- A) 新页 ----------------
            var r1 = CgUpdateIndexer.AddMissingPages(data, added);
            Check("A.no-error", string.IsNullOrEmpty(r1.Error), r1.Error);
            Check("A.added=4", r1.Added == 4, r1.Added + " keys=" + string.Join(",", r1.AddedKeys));
            Check("A.failed=0", r1.Failed.Count == 0, string.Join(" | ", r1.Failed));

            var man1 = JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")));
            var pg1 = (JObject)man1["pages"];
            var expect = new[] { "cg12161", "cg12162", "cg12171", "cg12172" };
            foreach (var k in expect)
                Check("A.has-page." + k, pg1[k] != null, pg1[k] == null ? "(缺)" : "ok");

            // 逐页字段检查
            foreach (var k in expect)
            {
                var p = pg1[k] as JObject;
                if (p == null) continue;
                var anims = p["animations"] as JArray;
                var skins = p["skins"] as JArray;
                float ns = (float?)p["node_scale"] ?? 0f;
                string bf = (string)p["bundle_file"];
                string pre = (string)p["prefab"];
                Check($"A.page.{k}.anims", anims != null && anims.Count > 0, anims?.Count ?? 0);
                Check($"A.page.{k}.skins", skins != null && skins.Count > 0, skins?.Count ?? 0);
                Check($"A.page.{k}.node_scale>0", ns > 0f, ns);
                Check($"A.page.{k}.prefab==key", pre == k, pre);
                // 4 个新页分布在 cg10216 / cg10217 两个包里（cg121xx → 1216 包，cg1217x → 1217 包）
                string expectBundle = k.StartsWith("cg1216") ? "cg10216" : "cg10217";
                Check($"A.page.{k}.bundle_file", !string.IsNullOrEmpty(bf) && bf.StartsWith(expectBundle),
                      bf + " 期望前缀 " + expectBundle);
                Check($"A.page.{k}.skel", !string.IsNullOrEmpty((string)p["skeleton"]), (string)p["skeleton"]);
                Check($"A.page.{k}.atlas", !string.IsNullOrEmpty((string)p["atlas"]), (string)p["atlas"]);
            }

            // 原有页不许被动过
            Check("A.old-pages-intact", pg1["cg11061"] != null && pg1["cg11061"].ToString().Contains("10106_01"),
                  "cg11061 仍在");

            // ---------------- B) 回归：已有页重建 ----------------
            var orig61 = origPages["cg11061"] as JObject;
            var origAnims = new HashSet<string>((origPages["cg11061"]?["animations"] as JArray ?? new JArray())
                                                .Select(x => x.ToString()));
            var origSkins = new HashSet<string>((origPages["cg11061"]?["skins"] as JArray ?? new JArray())
                                                .Select(x => x.ToString()));
            float origNs = (float?)origPages["cg11061"]?["node_scale"] ?? -1f;

            // 从临时 manifest 里删掉 cg11061，让它走一次完整重建
            var man2 = JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")));
            ((JObject)man2["pages"]).Remove("cg11061");
            File.WriteAllText(Path.Combine(data, "manifest.json"), man2.ToString(Newtonsoft.Json.Formatting.Indented));

            var r2 = CgUpdateIndexer.AddMissingPages(data, baseBundles, log: s => Debug.Log("[indexer-smoke] " + s));
            Check("B.no-error", string.IsNullOrEmpty(r2.Error), r2.Error);
            Check("B.rebuilt-cg11061", r2.AddedKeys.Contains("cg11061"),
                  string.Join(",", r2.AddedKeys) + " failed=" + string.Join(" | ", r2.Failed));

            var man3 = JObject.Parse(File.ReadAllText(Path.Combine(data, "manifest.json")));
            var p61 = man3["pages"]?["cg11061"] as JObject;
            if (p61 != null)
            {
                var newAnims = new HashSet<string>((p61["animations"] as JArray ?? new JArray()).Select(x => x.ToString()));
                var newSkins = new HashSet<string>((p61["skins"] as JArray ?? new JArray()).Select(x => x.ToString()));
                float newNs = (float?)p61["node_scale"] ?? -1f;
                Check("B.node_scale==12", Math.Abs(newNs - 12f) < 1e-4, $"new={newNs} pc={origNs}");
                Check("B.animations-set-equal", newAnims.SetEquals(origAnims),
                      $"new={newAnims.Count} pc={origAnims.Count} 缺={string.Join(",", origAnims.Except(newAnims).Take(5))}");
                Check("B.skins-set-equal", newSkins.SetEquals(origSkins),
                      $"new={newSkins.Count} pc={origSkins.Count} 缺={string.Join(",", origSkins.Except(newSkins).Take(5))}");

                // bounds 只是兜底，但口径错了会在渲染器 bounds 缺失时把页面画小 100 倍 —— 必须对齐数量级。
                // 实测：x 上下界精确一致（-2571.4 vs -2571 / 2440.9 vs 2441）；
                //       y 上界比 PC 小约 12%（PC 侧 pixi-spine 的 bounds 含更多附件/蒙皮），
                //       这是已知偏差，运行时以 Renderer.bounds 为准，故 y 容差放到 25%。
                var newB = p61["bounds"] as JArray;
                var pcB = orig61?["bounds"] as JArray;
                bool xNear = newB != null && pcB != null && newB.Count >= 4 && pcB.Count >= 4 &&
                             Math.Abs((float)newB[0] - (float)pcB[0]) <= Math.Max(3f, Math.Abs((float)pcB[0]) * 0.02f) &&
                             Math.Abs((float)newB[2] - (float)pcB[2]) <= Math.Max(3f, Math.Abs((float)pcB[2]) * 0.02f);
                bool yNear = newB != null && pcB != null && newB.Count >= 4 && pcB.Count >= 4 &&
                             Math.Abs((float)newB[1] - (float)pcB[1]) <= Math.Abs((float)pcB[1]) * 0.25f &&
                             Math.Abs((float)newB[3] - (float)pcB[3]) <= Math.Abs((float)pcB[3]) * 0.25f;
                Check("B.bounds-x-exact", xNear,
                      $"new={newB?.ToString(Newtonsoft.Json.Formatting.None)} pc={pcB?.ToString(Newtonsoft.Json.Formatting.None)}");
                Check("B.bounds-y-close", yNear,
                      $"new={newB?.ToString(Newtonsoft.Json.Formatting.None)} pc={pcB?.ToString(Newtonsoft.Json.Formatting.None)}");
                Debug.Log($"[indexer-smoke] rebuilt cg11061 anims=[{string.Join(",", newAnims)}] " +
                          $"ns={newNs} bounds={p61["bounds"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "null"}" +
                          $" (pc bounds={orig61?["bounds"]?.ToString(Newtonsoft.Json.Formatting.None)})");
            }

            // ---------------- C) 幂等 ----------------
            var r3 = CgUpdateIndexer.AddMissingPages(data, added.Concat(baseBundles));
            Check("C.idempotent.added=0", r3.Added == 0, r3.Added);

            result["addedKeys"] = r1.AddedKeys;
            result["fails"] = fails;
            Debug.Log($"[indexer-smoke] DONE fails={fails.Count} added={r1.Added} " +
                      $"keys={string.Join(",", r1.AddedKeys)}");
        }
        catch (Exception e)
        {
            fails.Add("EXCEPTION " + e);
            Debug.LogError("[indexer-smoke] EXCEPTION " + e);
        }

        Directory.CreateDirectory(TMP);
        File.WriteAllText(Path.Combine(TMP, "indexer_smoke.json"),
            JObject.FromObject(new { fails, result }).ToString(Newtonsoft.Json.Formatting.Indented));
        if (Application.isBatchMode) EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }

    /// <summary>把 zip 里匹配的条目解到 bundlesDir，返回落地文件名。</summary>
    static List<string> Extract(string zipPath, string bundlesDir, Func<string, bool> match,
                                string prefix = "")
    {
        var landed = new List<string>();
        using (var z = ZipFile.OpenRead(zipPath))
        {
            foreach (var e in z.Entries)
            {
                var name = Path.GetFileName(e.FullName);
                if (!name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                if (prefix.Length > 0 && !e.FullName.Replace('\\', '/').StartsWith(prefix,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (!match(name)) continue;
                var dst = Path.Combine(bundlesDir, name);
                if (!File.Exists(dst)) e.ExtractToFile(dst);
                landed.Add(name);
            }
        }
        return landed;
    }
}
