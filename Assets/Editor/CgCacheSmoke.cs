// CG 资源缓存生命周期冒烟（F1/B2，2026-11-12）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCacheSmoke.Run -logFile out/cache_smoke.log
//
// 连续「装载同一页 → 回图鉴清场 → 再装载同一页」三轮，验证：
//   1) CgStage 自己 LoadPng 的贴图在清场后真正销毁（PngCacheCount 归零）；
//   2) 就地回退的共享材质登记了 PNG 路径，清场时 mainTexture 还原成 bundle 原贴图（不再引用 Stage PNG）；
//   3) 下一轮装载即使 shader 已 supported 也会重绑同一路径（material.mainTexture 与 LoadPng 新实例一致）；
//   4) 每轮装载的 PNG 数量不增长；B2 统一清理无 "实际残留" 告警。
// 不查看图片；只统计对象/材质引用/缓存数量与日志。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgCacheSmoke
{
    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        var logs = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[cache-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgStage stage = null;
        try
        {
            var data = new CgData();
            data.LoadManifest();
            var camFx = new CgCameraFx();
            stage = new CgStage(data, camFx);
            stage.LogFn = s => { logs.Add(s); Debug.Log("[TKFM] " + s); };

            const string key = "cg10012";           // savg10011 的页，真机 censor 诊断样本
            var meta = data.GetPage(key);
            Check("page-meta", meta != null, key);
            if (meta == null)
                throw new InvalidOperationException("缺少页面 " + key);

            Material firstMat = null;
            string firstPath = null;
            int firstPngCount = -1;
            var cycleInfo = new List<object>();

            for (int cycle = 1; cycle <= 3; cycle++)
            {
                bool created = true;
                CgPage page = null;
                try { page = CgPage.Create(stage, meta); }
                catch (Exception e) { created = false; Debug.LogException(e); }
                Check($"cycle{cycle}-load", created && stage.Page == null, created ? "created" : "exception");
                if (!created) break;

                stage.AttachPage(page);
                int png = stage.PngCacheCount;
                int bind = stage.PngBindingCount;
                int attached = stage.PngAttachedCount;
                Check($"cycle{cycle}-bound", png > 0 && bind > 0 && attached > 0,
                      $"png={png} bindings={bind} attached={attached}");
                if (firstPngCount < 0) firstPngCount = png;
                else Check($"cycle{cycle}-png-no-growth", png == firstPngCount, $"{firstPngCount} → {png}");

                bool got = stage.TryGetFirstPngBinding(out var m, out var p, out var isAttached);
                if (cycle == 1)
                {
                    firstMat = m;
                    firstPath = p;
                    Check("cycle1-binding-registered", got && m != null && !string.IsNullOrEmpty(p),
                          $"path={p} attached={isAttached}");
                }
                else
                {
                    Check($"cycle{cycle}-same-binding", got && ReferenceEquals(m, firstMat)
                          && p == firstPath, $"path={p} sameMat={ReferenceEquals(m, firstMat)}");
                    var reloaded = !string.IsNullOrEmpty(firstPath) ? stage.LoadPng(firstPath) : null;
                    Check($"cycle{cycle}-rebound-texture", firstMat != null && reloaded != null
                          && ReferenceEquals(firstMat.mainTexture, reloaded) && stage.IsPngAttached(firstMat),
                          $"tex={(firstMat == null || firstMat.mainTexture == null ? "null" : firstMat.mainTexture.name)}");
                }

                var boundTex = firstMat != null ? firstMat.mainTexture : null;
                int globalTex = Resources.FindObjectsOfTypeAll<Texture2D>().Length;
                cycleInfo.Add(new { cycle, png, bindings = bind, attached, globalTex });
                Debug.Log($"[cache-smoke] cycle{cycle} png={png} bindings={bind} attached={attached} globalTex={globalTex}");

                // 回图鉴清场：释放当前页 + 销毁 Stage PNG；材质应还原原贴图并标记未绑定。
                stage.DetachPage(destroy: true);
                stage.ClearPngCache();
                int globalAfter = Resources.FindObjectsOfTypeAll<Texture2D>().Length;
                Debug.Log($"[cache-smoke] cycle{cycle} after-clear globalTex={globalAfter} (before={globalTex})");
                Check($"cycle{cycle}-global-texture-no-growth", globalAfter <= globalTex,
                      $"{globalTex} → {globalAfter}");
                Check($"cycle{cycle}-png-cleared", stage.PngCacheCount == 0, stage.PngCacheCount);
                Check($"cycle{cycle}-attached-cleared", stage.PngAttachedCount == 0, stage.PngAttachedCount);
                if (firstMat != null)
                {
                    Check($"cycle{cycle}-material-unbound", !stage.IsPngAttached(firstMat),
                          $"attached={stage.IsPngAttached(firstMat)}");
                    Check($"cycle{cycle}-no-dangling-ref",
                          boundTex == null || !ReferenceEquals(firstMat.mainTexture, boundTex),
                          $"tex={(firstMat.mainTexture == null ? "null/original" : firstMat.mainTexture.name)}");
                }
            }

            int warn = logs.FindAll(s => s.Contains("censor 实际残留")).Count;
            Check("no-censor-residue-warning", warn == 0, warn);
            result["cycles"] = cycleInfo;
            result["logs"] = logs.Count;
            result["distinctPng"] = firstPngCount;

            if (fails.Count == 0) result["result"] = "PASS";
            else { result["result"] = "FAIL"; result["fails"] = fails; }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            result["result"] = "FAIL";
            result["exception"] = e.ToString();
            fails.Add("exception");
        }
        finally
        {
            if (stage != null)
            {
                if (stage.UiRoot != null) UnityEngine.Object.DestroyImmediate(stage.UiRoot.gameObject);
                if (stage.worldRoot != null) UnityEngine.Object.DestroyImmediate(stage.worldRoot.gameObject);
                if (stage.bgCamera != null) UnityEngine.Object.DestroyImmediate(stage.bgCamera.gameObject);
                if (stage.cgCamera != null) UnityEngine.Object.DestroyImmediate(stage.cgCamera.gameObject);
                if (stage.uiCamera != null) UnityEngine.Object.DestroyImmediate(stage.uiCamera.gameObject);
            }
        }

        string outPath = "D:/Unity/exp/out/cache_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[cache-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }
}
