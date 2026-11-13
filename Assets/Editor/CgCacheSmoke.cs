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
                    /* 按 (材质, 页) 查，不再依赖 TryGetFirstPngBinding 的遍历顺序
                     * （同一页有多个登记材质，顺序不稳定，旧断言会随机报 sameMat=False）。 */
                    string pNow = firstMat != null ? stage.GetPngBindingPath(firstMat, meta.prefab) : null;
                    Check($"cycle{cycle}-same-binding", firstMat != null && pNow == firstPath,
                          $"path={pNow} (first={firstPath})");
                    var reloaded = !string.IsNullOrEmpty(firstPath) ? stage.LoadPng(firstPath) : null;
                    Check($"cycle{cycle}-rebound-texture", firstMat != null && reloaded != null
                          && ReferenceEquals(firstMat.mainTexture, reloaded)
                          && stage.IsPngAttached(firstMat, meta.prefab),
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
                    Check($"cycle{cycle}-material-unbound", !stage.IsPngAttached(firstMat, meta.prefab),
                          $"attached={stage.IsPngAttached(firstMat, meta.prefab)}");
                    Check($"cycle{cycle}-no-dangling-ref",
                          boundTex == null || !ReferenceEquals(firstMat.mainTexture, boundTex),
                          $"tex={(firstMat.mainTexture == null ? "null/original" : firstMat.mainTexture.name)}");
                }
            }

            int warn = logs.FindAll(s => s.Contains("censor 实际残留")).Count;
            Check("no-censor-residue-warning", warn == 0, warn);

            /* 【跨页污染回归 2026-11-13】同一 bundle 的不同 prefab 共用 Material
             * （cg10031/cg10032 都在 cg10003_assets_all_*）。旧实现 pngBindings 以 Material
             * 单键登记：先装的页把 pageDir 钉死，后装的页拿不到自己的 straight-alpha PNG，
             * 主贴图停在 ETC_RGB4（无 alpha）→ 透明区露出黑/白/红/黄。
             * 这里在同一 Stage 上按 A→清场→B 与 B→清场→A 两个方向各跑一遍，断言每个方向
             * 目标页的材质都绑到了**本页**的 PNG（RGBA32 + IsPngAttached(m, pageDir)）。 */
            Check("cross-page-same-bundle-rebind", CrossPageRebind(stage,
                "cg10032", "cg10031", Check), "cg10032→cg10031");
            Check("cross-page-same-bundle-rebind-rev", CrossPageRebind(stage,
                "cg10031", "cg10032", Check), "cg10031→cg10032");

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

    /* 跨页重绑回归：play(pageA) → 清场 → play(pageB)，断言 pageB 的每个材质都绑着
     * **本页**的 alpha PNG（format RGBA32），且没有材质还停在 ETC_RGB4。
     * 只查对象/格式/绑定关系，不读像素、不看图。 */
    static bool CrossPageRebind(CgStage stage, string pageA, string pageB,
                                Action<string, bool, object> check)
    {
        var data = stage.Data;
        var metaA = data.GetPage(pageA);
        var metaB = data.GetPage(pageB);
        if (metaA == null || metaB == null) return false;

        // A：装页 → 立刻清场（模拟"回图鉴"），A 的登记留在 pngBindings 里
        var pa = CgPage.Create(stage, metaA);
        if (pa == null) return false;
        stage.AttachPage(pa);
        int aBound = stage.PngAttachedCount;
        stage.DetachPage(destroy: true);
        stage.ClearPngCache();

        // B：同一 Stage 再装
        var pb = CgPage.Create(stage, metaB);
        if (pb == null) return false;
        stage.AttachPage(pb);

        int total = 0, good = 0, opaque = 0, noPng = 0;
        var misses = new List<string>();
        foreach (var r in pb.Root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null) continue;
            foreach (var m in r.sharedMaterials)
            {
                if (m == null || m.mainTexture == null) continue;
                if (CgPage.IsCensorMaterial(m)) continue;      // 马赛克/遮罩不参与
                // 页背景四边形是 SetupPageBackgrounds 新建的 TkfmPageBg_*（Sprites/Default），
                // 不走 spine 图集材质回退管线，不参与本断言。
                if (m.name.StartsWith("TkfmPageBg_")) continue;
                total++;
                bool attached = stage.IsPngAttached(m, metaB.prefab);
                if (attached) good++;
                else
                {
                    // 没有对应 alpha PNG 的材质（背景/无导出的图集页）不算回归：
                    // 这类材质本来就不该被绑直通图。
                    string mtName = m.mainTexture.name;
                    bool pngExists = File.Exists(data.AlphaPngPathIn(metaB.prefab, mtName))
                                  || File.Exists(data.AlphaPngPath(mtName));
                    if (pngExists) misses.Add($"{m.name} shader={m.shader.name} tex={mtName}");
                    else noPng++;
                }
                if (m.mainTexture is Texture2D t2 && t2.format == TextureFormat.ETC_RGB4) opaque++;
            }
        }
        foreach (var s in misses) Debug.Log($"[cache-smoke]   miss {pageB}: {s}");
        Debug.Log($"[cache-smoke] cross-page {pageA}→{pageB}: A绑定={aBound} "
            + $"B材质={total} 已绑本页PNG={good} 无PNG可绑={noPng} 应绑未绑={misses.Count} 仍无alpha={opaque}");
        stage.DetachPage(destroy: true);
        stage.ClearPngCache();
        return total > 0 && misses.Count == 0 && opaque == 0;
    }
}
