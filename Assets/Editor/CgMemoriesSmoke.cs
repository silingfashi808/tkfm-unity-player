// 「回忆」板块 edit-mode 冒烟（2026-12-03）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgMemoriesSmoke.Run -logFile out/memories_smoke.log
// 覆盖：memories.json 加载（31 章 / 87 活动）、主线页签章节行、章详情关卡行/脚本、活动页签
// banner 列表、活动详情子剧情行、脚本存在性过滤、点击行 → OnPlayRequested 注入的播放清单、
// 返回链（详情→列表→关闭回调）、首页「回忆」按钮回调、Headless 不建画布。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgMemoriesSmoke
{
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[memories-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgMemoriesUi ui = null, headless = null;
        CgHomeUi home = null;
        try
        {
            var data = new CgData();
            data.LoadManifest();
            var font = CgPlayerBootstrap.LoadUiFont();

            ui = CgMemoriesUi.Create(null, data, font);
            Check("loaded", ui.Loaded, new { chapters = ui.ChapterCount, events = ui.EventCount });
            Check("chapter-count", ui.ChapterCount == 31, ui.ChapterCount);
            Check("event-count", ui.EventCount == 87, ui.EventCount);
            Check("initial-tab", ui.NowTab == 0 && ui.NowView == 0, $"{ui.NowTab}/{ui.NowView}");

            /* ---- 任务 B2：背景 Effect 三组粒子（CgMemoriesFx）
             * 固定种子 + prewarm 后推进到三组都「看得见」的时刻再断言。 */
            int guard = 0;
            while ((ui.FxVisibleCount(0) == 0 || ui.FxVisibleCount(1) == 0 || ui.FxVisibleCount(2) == 0)
                   && guard++ < 400)
                ui.FxAdvanceForTest(0.05f);
            Check("fx-groups-active",
                  ui.FxActiveCount(0) > 0 && ui.FxActiveCount(1) > 0 && ui.FxActiveCount(2) > 0,
                  $"glass={ui.FxActiveCount(0)} dust={ui.FxActiveCount(1)} ball={ui.FxActiveCount(2)}");
            Check("fx-groups-visible",
                  ui.FxVisibleCount(0) > 0 && ui.FxVisibleCount(1) > 0 && ui.FxVisibleCount(2) > 0,
                  $"glass={ui.FxVisibleCount(0)} dust={ui.FxVisibleCount(1)} ball={ui.FxVisibleCount(2)} "
                  + $"guard={guard}");
            Check("fx-glass-additive", ui.FxGlassAdditive, "Legacy Shaders/Particles/Additive");
            // 真值：alpha 0@0 → 0.829@10% → 0@100%（全寿命可见，10% 处最亮）
            Check("fx-glass-alpha-window",
                  Mathf.Abs(ui.FxGlassAlphaAt(0.1f) - 0.829f) < 0.01f
                  && ui.FxGlassAlphaAt(0.5f) > 0.4f && ui.FxGlassAlphaAt(1f) == 0f
                  && ui.FxGlassAlphaAt(0.99f) < 0.02f,
                  $"{ui.FxGlassAlphaAt(0.1f):F3}/{ui.FxGlassAlphaAt(0.5f):F3}/"
                  + $"{ui.FxGlassAlphaAt(0.99f):F3}");
            var gSize = ui.FxSizeRange(0);
            Check("fx-glass-size", gSize.x >= 599f && gSize.y <= 1001f && gSize.y > 600f,
                  $"size=[{gSize.x:F1},{gSize.y:F1}]（真值 3–5 单位 × FxUnit {CgMemoriesUi.FxUnit}）");
            var dSize = ui.FxSizeRange(1);
            var bSize = ui.FxSizeRange(2);
            Check("fx-sparkle-size",
                  dSize.y > 0.5f && dSize.y <= 30.1f && bSize.y > 0.5f && bSize.y <= 30.1f,
                  $"dust=[{dSize.x:F1},{dSize.y:F1}] ball=[{bSize.x:F1},{bSize.y:F1}]"
                  + "（0.01–0.1 单位 ×1.5 峰值 ×200 = 3–30）");
            var dFrames = ui.FxDustFrames();
            bool framesOk = dFrames.Count > 0;
            foreach (var f in dFrames) if (f < 0 || f > 3) framesOk = false;
            Check("fx-dust-frames", framesOk, string.Join(",", dFrames));
            var dRots = ui.FxDustRotRates();
            bool rotOk = dRots.Count > 0;
            foreach (var r in dRots) if (r < -3.6f || r > 4.6f) rotOk = false;
            Check("fx-dust-rotation-rate", rotOk,
                  string.Join(",", dRots.ConvertAll(r => r.ToString("F2")))
                  + "（12.566×lerp(1,-0.283,clamp(speed,0,1)) rad/s）");

            // 首页按钮：4 个 + 「回忆」回调
            home = CgHomeUi.Create(null, data, new CgAudioSys(data, null) { Enabled = false }, font);
            bool opened = false;
            home.OnOpenMemories = () => opened = true;
            home.Show();
            Check("home-four-buttons", home.HomeButtonCount == 4, home.HomeButtonCount);
            Check("home-label-memories", home.ButtonLabel(3) == "回忆", home.ButtonLabel(3));
            home.PressHomeButton(3);
            Check("home-open-memories-callback", opened, opened);

            ui.Open();
            Check("open-visible", ui.Visible, ui.Visible);
            Check("main-list-rows", ui.NowRowCount == 31, ui.NowRowCount);
            Check("main-first-row", ui.RowLabel(0).Contains("序幕"), ui.RowLabel(0));

            // 第一章（索引 1）：8 关，第一关 1-01 有 1 个剧本
            ui.ShowChapterForTest(1);
            Check("chapter-view", ui.NowView == 1 && ui.NowTitle == "第一章", $"{ui.NowView}/{ui.NowTitle}");
            Check("chapter-rows", ui.NowRowCount == 8, ui.NowRowCount);
            Check("chapter-row-1-01", ui.RowLabel(0).Contains("1-01"), ui.RowLabel(0));
            Check("stage-scripts", ui.PlayableScriptCount(1, 0) == 1, ui.PlayableScriptCount(1, 0));

            // 点击第一行 → 播放清单
            List<string> playlist = null;
            ui.OnPlayRequested = s => playlist = s;
            bool clicked = ui.ClickFirstRowForTest();
            Check("click-row", clicked && playlist != null && playlist.Count > 0,
                  playlist != null ? string.Join(",", playlist) : "(null)");
            Check("click-row-script", playlist != null && playlist[0] == "00101",
                  playlist != null ? playlist[0] : "");

            // 返回链：详情 → 列表 → 关闭
            int closed = 0;
            ui.OnCloseRequested = () => closed++;
            ui.PressBack();
            Check("back-to-list", ui.NowView == 0 && ui.NowRowCount == 31, $"{ui.NowView}/{ui.NowRowCount}");
            ui.PressBack();
            Check("back-close", !ui.Visible && closed == 1, $"{ui.Visible}/{closed}");

            // 活动页签 + 详情 + 横幅 sprite
            ui.OnPlayRequested = s => playlist = s;
            ui.OnCloseRequested = null;
            ui.Open();
            ui.SwitchTabForTest(1);
            Check("event-tab", ui.NowTab == 1 && ui.NowView == 0, $"{ui.NowTab}/{ui.NowView}");
            Check("event-rows", ui.NowRowCount == 87, ui.NowRowCount);
            Check("event-first-row", ui.RowLabel(0) == "飙雪女郎", ui.RowLabel(0));
            ui.ShowEventForTest(0);
            Check("event-detail", ui.NowView == 2 && ui.NowTitle == "飙雪女郎", $"{ui.NowView}/{ui.NowTitle}");
            Check("event-detail-rows", ui.NowRowCount == 17, ui.NowRowCount);
            /* 【2026-12-04】小标题回归：真值 = MemoriesStr[titleID]（StageStr_sc 尾部第二张表），
             * 不是 TextData_sc —— 后者同号落在主线对白上，旧版这里全是台词/「第N话」。
             * 期望值与游戏实机截图逐条一致（飙雪女郎 17 话）。 */
            Check("event-detail-labels",
                  ui.RowLabel(0) == "巴尔杯" && ui.RowLabel(1) == "有趣的点子"
                  && ui.RowLabel(2) == "喧闹中准备" && ui.RowLabel(11) == "白热化阶段",
                  $"{ui.RowLabel(0)}/{ui.RowLabel(1)}/{ui.RowLabel(2)}/{ui.RowLabel(11)}");
            playlist = null;
            ui.ClickFirstRowForTest();
            Check("event-click-play", playlist != null && playlist.Count == 1 && playlist[0] == "58901",
                  playlist != null ? string.Join(",", playlist) : "(null)");
            ui.PressBack();
            Check("event-back-list", ui.NowView == 0 && ui.NowRowCount == 87, $"{ui.NowView}/{ui.NowRowCount}");
            ui.Close();

            // 无数据根也不崩：headless 不建画布
            var go = new GameObject("CgMemoriesSmokeBoot");
            var boot = go.AddComponent<CgPlayerBootstrap>();
            boot.Headless = true;
            headless = CgMemoriesUi.Create(boot, data, font);
            int canvases = headless.gameObject.GetComponentsInChildren<Canvas>(true).Length;
            Check("headless-no-canvas", canvases == 0, canvases);
            UnityEngine.Object.DestroyImmediate(go);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            result["exception"] = e.ToString();
            fails.Add("exception");
        }
        finally
        {
            if (ui != null) UnityEngine.Object.DestroyImmediate(ui.gameObject);
            if (headless != null) UnityEngine.Object.DestroyImmediate(headless.gameObject);
            if (home != null) UnityEngine.Object.DestroyImmediate(home.gameObject);
        }

        string outPath = "D:/Unity/exp/out/memories_smoke/result.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        result["result"] = fails.Count == 0 ? "PASS" : "FAIL";
        if (fails.Count > 0) result["fails"] = fails;
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[memories-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
