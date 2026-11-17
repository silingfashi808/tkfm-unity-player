// 增量解包 L1 的 APK 真机验证探针（**仅 Development 构建**，release 不含）。
//
// 背景：L1 是纯数据层，L3 的「选 zip」UI 尚未实现，直接编译出来的 APK 没有调用入口，
// 无法在 MuMu/真机上验证 IL2CPP 下 System.IO.Compression 是否可用、数据目录是否可写。
// 本探针提供一个最小、无 UI、不干扰正常启动的入口：
//   adb push <测试zip> 到 <persistentDataPath>/update_probe/*.zip → 启动 APK
//   → 自动跑 CgUpdateUnpacker.Plan/Apply → 日志 [update-probe] + result.json
// 目录里没有 zip 时静默返回，正式包因 #if DEVELOPMENT_BUILD 完全不编译。
//
// 数据根不自己猜，直接复用 CgData.ResolveDataRoot()——与播放器完全相同的一串候选。
// MuMu 上实测：persistentDataPath 指向的 /storage/emulated/0/Android/data/<pkg>/files
// 对应用是 Permission denied（adb 建的目录在 MuMu 上读不了），真实数据在
// /data/user/0/<pkg>/files/playerdata；探针若硬编码 persistentDataPath 会在错误路径上失败。
#if DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TkfmPlayer
{
    public static class CgUpdateRuntimeProbe
    {
        public const string TAG = "[update-probe]";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Run()
        {
            try
            {
                // 首次安装还没有数据根：探针没有可用的落点，直接跳过（以前这里会抛 FileNotFoundException
                // 并在冷启日志里留一条 Error，看着像启动失败）。
                string dataRoot;
                try { dataRoot = CgData.ResolveDataRoot(); }
                catch (FileNotFoundException) { return; }
                var probeDir = Path.Combine(dataRoot, "update_probe");
                if (!Directory.Exists(probeDir)) return;
                var zip = Directory.GetFiles(probeDir, "*.zip").OrderBy(x => x).FirstOrDefault();
                if (zip == null) return;

                Debug.Log($"{TAG} start zip={zip} dataRoot={dataRoot} exists={Directory.Exists(dataRoot)}");

                var plan = CgUpdateUnpacker.Plan(zip, dataRoot);
                Debug.Log($"{TAG} plan add={plan.Add.Count} delete={plan.Delete.Count} " +
                          $"keep={plan.Keep.Count} missing={plan.Missing.Count} " +
                          $"hasOldBaseline={plan.HasOldBaseline}");

                var r = CgUpdateUnpacker.Apply(zip, dataRoot, plan, msg => Debug.Log(TAG + " " + msg));
                Debug.Log($"{TAG} apply ok={r.Ok} added={r.Added} deleted={r.Deleted} " +
                          $"pagesFixed={r.ManifestPagesFixed} indexKeysFixed={r.BundleIndexKeysFixed} " +
                          $"missing={r.Missing.Count} err={r.Error}");

                // L2：把 zip 里的 CG 页 bundle 解析成 manifest.pages 条目（幂等，已存在的 key 跳过）。
                // 只看 zip 内的包而不是全目录：zip 里页包通常就几个，扫全目录要加载 200+ 个 bundle。
                var ir = new CgIndexResult();
                if (r.Ok)
                {
                    var zipBundles = ListZipBundles(zip);
                    ir = CgUpdateIndexer.AddMissingPages(dataRoot, zipBundles, msg => Debug.Log(TAG + " " + msg));
                    Debug.Log($"{TAG} index added={ir.Added} scanned={ir.Scanned} failed={ir.Failed.Count} " +
                              $"keys={string.Join(",", ir.AddedKeys)} err={ir.Error}");
                }

                var result = new JObject
                {
                    ["zip"] = zip,
                    ["dataRoot"] = dataRoot,
                    ["dataRootExists"] = Directory.Exists(dataRoot),
                    ["ok"] = r.Ok,
                    ["error"] = r.Error ?? "",
                    ["added"] = r.Added,
                    ["deleted"] = r.Deleted,
                    ["kept"] = r.Kept,
                    ["manifestPagesFixed"] = r.ManifestPagesFixed,
                    ["bundleIndexKeysFixed"] = r.BundleIndexKeysFixed,
                    ["pagesAdded"] = ir.Added,
                    ["pagesScanned"] = ir.Scanned,
                    ["pageKeys"] = JArray.FromObject(ir.AddedKeys),
                    ["indexFailed"] = JArray.FromObject(ir.Failed),
                    ["indexError"] = ir.Error ?? "",
                    ["missing"] = JArray.FromObject(plan.Missing),
                    ["rename"] = JArray.FromObject(plan.RenameFrom.Select((x, i) => x + " -> " + plan.RenameTo[i]).ToList()),
                    ["landedCrc32"] = JArray.FromObject(r.LandedCrc32),
                    ["report"] = r.ReportPath ?? ""
                };
                File.WriteAllText(Path.Combine(probeDir, "result.json"), result.ToString(Newtonsoft.Json.Formatting.Indented));
                Debug.Log($"{TAG} result.json written; DONE ok={r.Ok}");
            }
            catch (Exception e)
            {
                Debug.LogError($"{TAG} EXCEPTION {e}");
            }
        }

        /// <summary>zip 内的 bundle 文件名（只用于 L2 挑页包，不解压）。</summary>
        private static System.Collections.Generic.List<string> ListZipBundles(string zipPath)
        {
            var names = new System.Collections.Generic.List<string>();
            using (var z = System.IO.Compression.ZipFile.OpenRead(zipPath))
                foreach (var e in z.Entries)
                {
                    var n = Path.GetFileName(e.FullName);
                    if (n.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) names.Add(n);
                }
            return names;
        }
    }
}
#endif
