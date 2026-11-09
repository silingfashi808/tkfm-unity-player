// 增量解包 L1 的 APK 真机验证探针（**仅 Development 构建**，release 不含）。
//
// 背景：L1 是纯数据层，L3 的「选 zip」UI 尚未实现，直接编译出来的 APK 没有调用入口，
// 无法在 MuMu/真机上验证 IL2CPP 下 System.IO.Compression 是否可用、数据目录是否可写。
// 本探针提供一个最小、无 UI、不干扰正常启动的入口：
//   adb push <测试zip> 到 <persistentDataPath>/update_probe/*.zip → 启动 APK
//   → 自动跑 CgUpdateUnpacker.Plan/Apply → 日志 [update-probe] + result.json
// 目录里没有 zip 时静默返回，正式包因 #if DEVELOPMENT_BUILD 完全不编译。
//
// 数据根与 CgData.ResolveDataRoot() 在 Android 上的落点一致：
//   <Application.persistentDataPath>/playerdata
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
                var root = Application.persistentDataPath;
                var probeDir = Path.Combine(root, "update_probe");
                if (!Directory.Exists(probeDir)) return;
                var zip = Directory.GetFiles(probeDir, "*.zip").OrderBy(x => x).FirstOrDefault();
                if (zip == null) return;

                var dataRoot = Path.Combine(root, "playerdata");
                Debug.Log($"{TAG} start zip={zip} dataRoot={dataRoot} exists={Directory.Exists(dataRoot)}");

                var plan = CgUpdateUnpacker.Plan(zip, dataRoot);
                Debug.Log($"{TAG} plan add={plan.Add.Count} delete={plan.Delete.Count} " +
                          $"keep={plan.Keep.Count} missing={plan.Missing.Count} " +
                          $"hasOldBaseline={plan.HasOldBaseline}");

                var r = CgUpdateUnpacker.Apply(zip, dataRoot, plan, msg => Debug.Log(TAG + " " + msg));
                Debug.Log($"{TAG} apply ok={r.Ok} added={r.Added} deleted={r.Deleted} " +
                          $"pagesFixed={r.ManifestPagesFixed} indexKeysFixed={r.BundleIndexKeysFixed} " +
                          $"missing={r.Missing.Count} err={r.Error}");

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
    }
}
#endif
