// 加载提示与剧本级预载（Unity 侧）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgLoadingSmoke.Run -logFile out/loading_smoke.log
// 不进 Play Mode：CgLoadingUi 的 AdvanceSpin 由 TickForTest / 反射显式推进，
// 预载链路只验静态可测部分（素材真值 / 底条半透明渐变像素 / 显示隐藏 /
// Y 轴 0↔180° PingPong 翻转 / 长帧 dt 钳制 / op16 页集合），
// 真实页面装载由 CgPlayerProbe 与 CgPlayerCli 覆盖。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgLoadingSmoke
{
    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[loading-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgLoadingUi ui = null;
        CgHeadlessSession session = null;
        try
        {
            var data = new CgData();
            data.LoadManifest();

            // ---- 1) 解包素材与版式真值（work/tools/export_ui_loading.py 产物）
            string uiRoot = null;
            foreach (var r in new[] { data.webPublic, data.dataRoot })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var p = Path.Combine(r, "ui");
                if (Directory.Exists(p)) { uiRoot = p; break; }
            }
            Check("ui-root", uiRoot != null, uiRoot);
            if (uiRoot != null)
            {
                Check("icon-png", File.Exists(Path.Combine(uiRoot, "ui_loading_icon.png")));
                Check("bottom-source-png", File.Exists(Path.Combine(uiRoot, "ui_bak_white.png")));
                Check("bottom-gradient-png", File.Exists(Path.Combine(uiRoot, "ui_loading_bottom.png")));
                var jp = Path.Combine(uiRoot, "loading.json");
                Check("loading-json", File.Exists(jp));
                if (File.Exists(jp))
                {
                    var j = JObject.Parse(File.ReadAllText(jp));
                    Check("truth-sprite", (string)j["icon"]?["sprite"] == "UIicon_023", (string)j["icon"]?["sprite"]);
                    float dur = (float?)j["icon"]?["rotation"]?["duration"] ?? -1f;
                    Check("truth-rotation-duration", Mathf.Abs(dur - 0.8f) < 0.001f, dur);
                    Check("truth-rotation-to-y", (float?)j["icon"]?["rotation"]?["to"]?[1] == 180f,
                          (float?)j["icon"]?["rotation"]?["to"]?[1]);
                    Check("truth-rotation-axis-y", (string)j["icon"]?["rotation"]?["axis"] == "y",
                          (string)j["icon"]?["rotation"]?["axis"]);
                    Check("truth-rotation-to-y", (float?)j["icon"]?["rotation"]?["toY"] == 180f,
                          (float?)j["icon"]?["rotation"]?["toY"]);
                    float clamp = (float?)j["icon"]?["runtime"]?["clampMaxDelta"] ?? -1f;
                    Check("truth-runtime-clamp", Mathf.Abs(clamp - 0.05f) < 0.001f, clamp);
                    var grad = j["bottom"]?["gradient"];
                    Check("truth-gradient-direction", (int?)grad?["direction"] == 2, (int?)grad?["direction"]);
                    Check("truth-gradient-top", Mathf.Abs(((float?)grad?["colorTop"]?[0] ?? -1f) - 0.1509434f) < 0.001f,
                          (float?)grad?["colorTop"]?[0]);
                    Check("truth-gradient-bottom", (float?)grad?["colorBottom"]?[0] == 0f,
                          (float?)grad?["colorBottom"]?[0]);
                    Check("truth-gradient-alpha", Mathf.Abs(((float?)grad?["alpha"] ?? -1f) - 0.5019608f) < 0.001f,
                          (float?)grad?["alpha"]);
                    Check("truth-text", (string)j["text"]?["value"] == "LOADING", (string)j["text"]?["value"]);
                    Check("truth-bottom", (float?)j["bottom"]?["height"] == 210f, (float?)j["bottom"]?["height"]);
                }
            }

            // ---- 2) CgLoadingUi 生命周期 + 原版 PingPong 旋转
            ui = CgLoadingUi.Create(data, CgPlayerBootstrap.LoadUiFont());
            Check("hidden-on-create", !ui.Visible);
            Check("icon-texture-used", ui.IconFileUsed == "ui_loading_icon.png", ui.IconFileUsed);
            Check("bottom-gradient-used", ui.BottomFileUsed == "ui_loading_bottom.png", ui.BottomFileUsed);

            // 底条必须是「半透明 + 垂直渐变」：直接读贴到 RawImage 上的纹理像素
            var barField = typeof(CgLoadingUi).GetField("bottomBar", BindingFlags.NonPublic | BindingFlags.Instance);
            var bar = barField != null ? (RawImage)barField.GetValue(ui) : null;
            var btex = bar != null ? bar.texture as Texture2D : null;
            Check("bottom-texture-readable", btex != null, btex != null ? btex.width + "x" + btex.height : "null");
            if (btex != null)
            {
                try
                {
                    var top = btex.GetPixel(0, btex.height - 1);   // PNG 顶部 = 深灰
                    var bot = btex.GetPixel(0, 0);                 // PNG 底部 = 黑
                    Check("bottom-semi-transparent",
                          Mathf.Abs(top.a - 0.502f) < 0.02f && Mathf.Abs(bot.a - 0.502f) < 0.02f,
                          top.a.ToString("F3") + "/" + bot.a.ToString("F3"));
                    Check("bottom-vertical-gradient", top.r > bot.r + 0.10f,
                          top.r.ToString("F3") + " -> " + bot.r.ToString("F3"));
                }
                catch (Exception e) { Check("bottom-pixel-read", false, e.Message); }
            }
            var canvas = ui.GetComponentInChildren<Canvas>(true);
            Check("canvas-overlay", canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay,
                  canvas != null ? canvas.renderMode.ToString() : "null");
            Check("canvas-above-gallery", canvas != null && canvas.sortingOrder > 1000,
                  canvas != null ? (object)canvas.sortingOrder : "null");

            var shownAt = typeof(CgLoadingUi).GetField("shownAt", BindingFlags.NonPublic | BindingFlags.Instance);
            var update = typeof(CgLoadingUi).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance);
            Check("test-hooks", shownAt != null && update != null);
            if (shownAt != null && update != null)
            {
                ui.Show();
                Check("visible-after-show", ui.Visible);
                Check("spin-start-0", Mathf.Abs(ui.CurrentSpinAngle) < 0.01f, ui.CurrentSpinAngle);

                // 实拍真值：绕 Y 轴 0↔180° PingPong、单程 0.8s
                // （录屏 3.05s 压成竖线 = 90°，3.30s 展开成完整花纹 = 0/180°）
                ui.TickForTest(0.4f);
                Check("spin-quarter-90", Mathf.Abs(ui.CurrentSpinAngle - 90f) < 1f, ui.CurrentSpinAngle);
                ui.TickForTest(0.4f);
                Check("spin-peak-180", Mathf.Abs(ui.CurrentSpinAngle - 180f) < 1f, ui.CurrentSpinAngle);
                ui.TickForTest(0.4f);
                Check("spin-pingpong-back-90", Mathf.Abs(ui.CurrentSpinAngle - 90f) < 1f, ui.CurrentSpinAngle);
                ui.TickForTest(0.4f);
                Check("spin-wrap-0", Mathf.Abs(ui.CurrentSpinAngle) < 1f, ui.CurrentSpinAngle);

                // 关键回归：必须落在 Y 轴（上一版误改 Z 轴 360° 转圈，实拍已否掉）
                ui.TickForTest(0.4f);
                var iconField = typeof(CgLoadingUi).GetField("iconRt", BindingFlags.NonPublic | BindingFlags.Instance);
                var irt = iconField != null ? (RectTransform)iconField.GetValue(ui) : null;
                Check("spin-is-y-axis", irt != null
                      && Mathf.Abs(Mathf.DeltaAngle(0, irt.localEulerAngles.y) - 90f) < 1f
                      && Mathf.Abs(Mathf.DeltaAngle(0, irt.localEulerAngles.z)) < 1f,
                      irt != null ? "y=" + irt.localEulerAngles.y.ToString("F1") + " z=" + irt.localEulerAngles.z.ToString("F1") : "null");

                // 长同步帧保护：2s 的单帧间隔必须被钳到 0.05s（≈11.25°），
                // 否则预载期间 unscaledTime 猛跳会把翻转整段跳过 = 用户看到「不转」
                ui.Show();                       // 重置相位
                var adv = typeof(CgLoadingUi).GetMethod("AdvanceSpin", BindingFlags.NonPublic | BindingFlags.Instance);
                Check("clamp-hook", adv != null);
                if (adv != null)
                {
                    adv.Invoke(ui, new object[] { 2.0f, true });
                    Check("spin-clamp-long-frame",
                          ui.CurrentSpinAngle > 0f && ui.CurrentSpinAngle < 13f, ui.CurrentSpinAngle);
                }

                ui.Hide();
                Check("hidden-after-hide", !ui.Visible);
            }

            // ---- 3) 剧本 op16 页集合：预载必须覆盖剧本里所有 CG 页，而不是只有第一张
            var cmds = data.LoadScript("10091");
            var pages = CgRunner.AllCgPages(cmds);
            Check("pages-10091-nonempty", pages.Count >= 1, string.Join(",", pages));
            // 真值：savg10091 用的是 cg10092（不是同名页）
            Check("pages-10091-key", pages.Contains("cg10092"), string.Join(",", pages));
            bool allValid = pages.Count > 0;
            foreach (var k in pages) allValid &= k.StartsWith("cg") && data.HasPage(k);
            Check("pages-10091-all-known", allValid, string.Join(",", pages));
            // 切页剧本：savg57407 有 3 张页，旧 FirstCgPage 只能拿到第一张
            var cmds2 = data.LoadScript("57407");
            var pages2 = CgRunner.AllCgPages(cmds2);
            Check("pages-multi", pages2.Count == 3, string.Join(",", pages2));
            Check("pages-dedup", new HashSet<string>(pages2).Count == pages2.Count, pages2.Count);
            Check("pages-ignores-unload", !pages2.Contains("cg0"));

            // ---- 4) 页面缓存为空 = 尚未预载（edit-mode 不建真实 prefab）
            session = new CgHeadlessSession { ScriptId = "10091", Lang = "sc", PausedStart = true, Speed = 8f };
            session.Run();
            Check("cache-initially-empty", session.Runner.PreloadedPageCount == 0, session.Runner.PreloadedPageCount);
            Check("not-prepared", !session.Runner.IsPrepared("10091"));
        }
        catch (Exception e)
        {
            Check("no-exception", false, e.ToString());
            Debug.LogException(e);
        }
        finally
        {
            // 与 CgGallerySmoke / CgDialogSmoke 同款：显式退出，否则 batchmode 会等
            // async void StartScript 的在途等待直到 300s 超时，还会占住工程锁。
            // 注：Dispose() 属于 CgVideoRecorder，不是 CgHeadlessSession，别乱调。
            if (ui != null) UnityEngine.Object.DestroyImmediate(ui.gameObject);
            File.WriteAllText("D:/Unity/exp/out/loading_smoke.json",
                              Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented));
            if (fails.Count > 0) Debug.LogError("[loading-smoke] FAIL: " + string.Join(" | ", fails));
            else Debug.Log("[loading-smoke] ALL PASS (" + result.Count + " checks)");
            EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        }
    }
}
