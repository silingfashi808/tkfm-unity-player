// 「回忆」板块出图/冒烟（2026-12-05 v2）：按 UI_Memories prefab 真值的几何 + 真实渲染。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgMemoriesShot.Run -logFile out/memories_shot.log
// 产物：
//   D:/Unity/exp/out/memories_shot/list_main.png    主线章节列表（720×1600，9:20）
//   D:/Unity/exp/out/memories_shot/main_chapter.png 章节关卡列表（第一章）
//   D:/Unity/exp/out/memories_shot/list_event.png   活动 banner 列表
//   D:/Unity/exp/out/memories_shot/event_detail.png 活动详情（最新活动，子剧情）
//   D:/Unity/exp/out/memories_shot/result.json      断言/像素统计
// 断言口径：设计基准 1142×2588（CanvasScaler 按高度适配）；标题条 122 高、中心距顶 440；
//   列表 1242×1858、中心距顶 1409；页签 420×128 @ x=±275,y=280；返回 276×120；
//   活动 banner 928×284、行距 400；子剧情 1000×134、行距 150；滚动条 10/把手 20。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgMemoriesShot
{
    static bool Near(float a, float b, float eps = 0.75f) => Mathf.Abs(a - b) <= eps;

    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            if (detail is Vector2 v) detail = $"({v.x:0.##},{v.y:0.##})";
            else if (detail is Vector3 v3) detail = $"({v3.x:0.##},{v3.y:0.##},{v3.z:0.##})";
            else if (detail is Vector4 v4) detail = $"({v4.x:0.##},{v4.y:0.##},{v4.z:0.##},{v4.w:0.##})";
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[memories-shot] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgMemoriesUi ui = null;
        Camera cam = null;
        try
        {
            var data = new CgData();
            data.LoadManifest();
            var font = CgPlayerBootstrap.LoadUiFont();
            ui = CgMemoriesUi.Create(null, data, font);
            Check("loaded", ui.Loaded, new { chapters = ui.ChapterCount, events = ui.EventCount });
            if (!ui.Loaded) throw new Exception("memories.json 未加载: " + ui.LastError);

            ui.Open();
            ui.ForceLayoutForTest();
            cam = BuildCam();
            var canvas = ui.GetComponentInChildren<Canvas>(true);
            var scaler = canvas.GetComponent<CanvasScaler>();
            Check("canvas-1150", canvas != null && canvas.sortingOrder == 1150, canvas != null ? canvas.sortingOrder : -1);
            Check("canvas-1142x2588", scaler != null && Near(scaler.referenceResolution.x, 1142)
                  && Near(scaler.referenceResolution.y, 2588) && Near(scaler.matchWidthOrHeight, 1f),
                  scaler != null ? $"{scaler.referenceResolution}/{scaler.matchWidthOrHeight}" : "(null)");
            var canvasW = DesignCanvasWidth(scaler);
            Check("canvas-height-fit-width", Near(canvasW, 1164.6f, 2f), canvasW);

            // ---- 共用骨架几何（prefab 真值）
            Check("back-size", Near(ui.BackButtonSize.x, 276) && Near(ui.BackButtonSize.y, 120), ui.BackButtonSize);
            Check("tab-size", Near(ui.TabSize.x, 420) && Near(ui.TabSize.y, 128), ui.TabSize);
            Check("tab-centers", Near(ui.TabCenterFromTop(0).x, -275) && Near(ui.TabCenterFromTop(1).x, 275)
                  && Near(ui.TabCenterFromTop(0).y, 280), $"{ui.TabCenterFromTop(0)}/{ui.TabCenterFromTop(1)}");
            Check("tab-now-initial", ui.TabNowVisible(0) && !ui.TabNowVisible(1),
                  $"{ui.TabNowVisible(0)}/{ui.TabNowVisible(1)}");
            var tbs = ui.TitleBarSize;
            Check("title-bar", Near(tbs.y, 122) && tbs.x > canvasW - 4f, tbs);
            Check("title-bar-center", Near(ui.TitleBarCenterFromTop.y, 440), ui.TitleBarCenterFromTop);
            /* 【2026-12-06 任务 C】页头统一到 720×1600 口径后，回忆页（K=1）的页头几何
             * 必须与 CgPageChrome 常量完全对齐（三页返回键/标题条/页签同一真值）。 */
            Check("chrome-720-back",
                  Mathf.Abs(ui.BackButtonSizeCanvas.x * CgPageChrome.K - CgPageChrome.CanvasBackW) < 0.05f
                  && Mathf.Abs(ui.BackButtonSizeCanvas.y * CgPageChrome.K - CgPageChrome.CanvasBackH) < 0.05f
                  && Mathf.Abs(ui.BackCenterFromTop * CgPageChrome.K - CgPageChrome.CanvasBackCenterY) < 0.05f
                  && Mathf.Abs(ui.BackLeft * CgPageChrome.K - CgPageChrome.BackX * CgPageChrome.K) < 0.05f,
                  $"{ui.BackButtonSizeCanvas}×K center={ui.BackCenterFromTop:F2} left={ui.BackLeft:F2}");
            Check("chrome-720-title",
                  Mathf.Abs(ui.TitleBarCenterFromTop.y * CgPageChrome.K - CgPageChrome.CanvasTitleCenterY) < 0.05f,
                  ui.TitleBarCenterFromTop.y * CgPageChrome.K);
            Check("chrome-720-tab",
                  Mathf.Abs(ui.TabCenterFromTop(0).y * CgPageChrome.K - CgPageChrome.CanvasTabCenterY) < 0.05f,
                  ui.TabCenterFromTop(0).y * CgPageChrome.K);
            var ls = ui.ListSize;
            Check("list-size", Near(ls.x, 1242) && Near(ls.y, 1858), ls);
            Check("list-center", Near(ui.ListCenterFromTop.y, 1294 + 115), ui.ListCenterFromTop);

            var shotDir = "D:/Unity/exp/out/memories_shot";
            Directory.CreateDirectory(shotDir);

            var tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "list_main.png"));
            var st = Stats(tex);
            Check("main-list-rows", ui.NowRowCount >= 20, ui.NowRowCount);
            Check("main-row-size", ui.RowForTest(0) != null
                  && Near(ui.RowForTest(0).rect.width, 1000) && Near(ui.RowForTest(0).rect.height, 134),
                  ui.RowForTest(0) != null ? ui.RowForTest(0).rect.size : Vector2.zero);
            Check("main-white-plates", st.whiteFrac > 0.03f, st.whiteFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            /* ---- 任务 B2：背景 Effect（Glass 大光片 / Dust 小碎片 / Ball 光球）
             * 三个固定时间点出图；每次先推进到三组都可见。 */
            for (int i = 0; i < 3; i++)
            {
                AdvanceFxUntilVisible(ui);
                Canvas.ForceUpdateCanvases();
                tex = Capture(canvas, cam, 720, 1600);
                WritePng(tex, Path.Combine(shotDir, $"fx_{i}.png"));
                Debug.Log($"[memories-shot] fx{i} glass={ui.FxVisibleCount(0)} "
                          + $"dust={ui.FxVisibleCount(1)} ball={ui.FxVisibleCount(2)}");
                UnityEngine.Object.DestroyImmediate(tex);
                ui.FxAdvanceForTest(0.63f + i * 0.21f);
            }
            Check("fx-frame-groups",
                  ui.FxVisibleCount(0) > 0 && ui.FxVisibleCount(1) > 0 && ui.FxVisibleCount(2) > 0,
                  $"glass={ui.FxVisibleCount(0)} dust={ui.FxVisibleCount(1)} ball={ui.FxVisibleCount(2)}");

            ui.ShowChapterForTest(1);
            ui.ForceLayoutForTest();
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "main_chapter.png"));
            st = Stats(tex);
            Check("chapter-rows", ui.NowRowCount >= 5, ui.NowRowCount);
            Check("chapter-title", ui.NowTitle == "第一章", ui.NowTitle);
            Check("chapter-row-size", ui.RowForTest(0) != null
                  && Near(ui.RowForTest(0).rect.width, 1000) && Near(ui.RowForTest(0).rect.height, 134),
                  ui.RowForTest(0) != null ? ui.RowForTest(0).rect.size : Vector2.zero);
            UnityEngine.Object.DestroyImmediate(tex);

            ui.PressBack();
            ui.SwitchTabForTest(1);
            ui.ForceLayoutForTest();
            Check("event-tab-now", !ui.TabNowVisible(0) && ui.TabNowVisible(1),
                  $"{ui.TabNowVisible(0)}/{ui.TabNowVisible(1)}");
            Check("event-rows", ui.NowRowCount >= 50, ui.NowRowCount);
            Check("banner-item-size", Near(ui.BannerItemSize.x, 928) && Near(ui.BannerItemSize.y, 284), ui.BannerItemSize);
            var r0 = ui.RowForTest(0); var r1 = ui.RowForTest(1);
            Check("banner-row-size", r0 != null && Near(r0.rect.width, 928) && Near(r0.rect.height, 284),
                  r0 != null ? r0.rect.size : Vector2.zero);
            Check("banner-step", r0 != null && r1 != null
                  && Near(Mathf.Abs(r1.anchoredPosition.y - r0.anchoredPosition.y), 400),
                  r0 != null && r1 != null ? Mathf.Abs(r1.anchoredPosition.y - r0.anchoredPosition.y) : -1);
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "list_event.png"));
            st = Stats(tex);
            Check("event-banners-color", st.colorFrac > 0.15f, st.colorFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            // 与游戏活动回忆截图同视角的对比帧（活动 banner + 背景粒子）
            AdvanceFxUntilVisible(ui);
            Canvas.ForceUpdateCanvases();
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "fx_event.png"));
            UnityEngine.Object.DestroyImmediate(tex);

            ui.ShowEventForTest(0);
            ui.ForceLayoutForTest();
            Check("event-detail-title", ui.NowTitle == "飙雪女郎", ui.NowTitle);
            Check("event-detail-rows", ui.NowRowCount >= 3, ui.NowRowCount);
            Check("sub-item-size", Near(ui.SubItemSize.x, 1000) && Near(ui.SubItemSize.y, 134), ui.SubItemSize);
            var s0 = ui.RowForTest(0); var s1 = ui.RowForTest(1);
            Check("sub-row-size", s0 != null && Near(s0.rect.width, 1000) && Near(s0.rect.height, 134),
                  s0 != null ? s0.rect.size : Vector2.zero);
            Check("sub-step", s0 != null && s1 != null
                  && Near(Mathf.Abs(s1.anchoredPosition.y - s0.anchoredPosition.y), 150),
                  s0 != null && s1 != null ? Mathf.Abs(s1.anchoredPosition.y - s0.anchoredPosition.y) : -1);
            Check("scroll-track", Near(ui.ScrollTrackSize.x, 10) && Near(ui.ScrollTrackSize.y, 1818), ui.ScrollTrackSize);
            Check("scroll-handle-width", Near(ui.ScrollHandleSize.x, 20), ui.ScrollHandleSize);
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "event_detail.png"));
            st = Stats(tex);
            Check("event-detail-white-plates", st.whiteFrac > 0.05f, st.whiteFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            /* 【2026-12-07】16:9 对照帧（与用户给的 864×1536 游戏截图同口径）：按高度适配时
             * 画布宽 = 2588×864/1536 = 1455.75，子条 1000 占 68.7%、两侧留白 15.6%。 */
            tex = Capture(canvas, cam, 864, 1536);
            WritePng(tex, Path.Combine(shotDir, "event_detail_16x9.png"));
            st = Stats(tex);
            Check("event-detail-16x9-white-plates", st.whiteFrac > 0.03f, st.whiteFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            ui.Close();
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
            if (cam != null) UnityEngine.Object.DestroyImmediate(cam.gameObject);
        }

        string outPath = "D:/Unity/exp/out/memories_shot/result.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        result["result"] = fails.Count == 0 ? "PASS" : "FAIL";
        if (fails.Count > 0) result["fails"] = fails;
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[memories-shot] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }

    // 720×1600（9:20）屏、按高度适配 1142×2588 时的画布逻辑宽（= 720*2588/1600 = 1164.6）
    static float DesignCanvasWidth(CanvasScaler scaler)
    {
        if (scaler == null) return 0f;
        return 720f * scaler.referenceResolution.y / 1600f;
    }

    static Camera BuildCam()
    {
        var go = new GameObject("MemoriesShotCam", typeof(Camera));
        var cam = go.GetComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
        cam.cullingMask = 1 << 0;   // 画布在 Default 层
        cam.orthographic = true;
        cam.orthographicSize = 800;
        cam.transform.position = new Vector3(0, 0, -100);
        cam.depth = 100;
        return cam;
    }

    static Texture2D Capture(Canvas canvas, Camera cam, int w, int h)
    {
        var scaler = canvas.GetComponent<CanvasScaler>();
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        var cr = canvas.GetComponent<RectTransform>();
        var prevMode = canvas.renderMode;
        var prevCam = canvas.worldCamera;
        var prevScaler = scaler != null && scaler.enabled;
        var prevScale = canvas.scaleFactor;
        var prevPos = cr.position;
        var prevLocalScale = cr.localScale;
        var prevSize = cr.sizeDelta;
        var prevPivot = cr.pivot;
        var prevAmin = cr.anchorMin;
        var prevAmax = cr.anchorMax;
        var prevApos = cr.anchoredPosition;
        if (scaler != null) scaler.enabled = false;

        /* 【2026-12-05】batchmode 的屏幕是 640×480，CanvasScaler/相机 RT 的自动口径会把
         * 画布算成 1035×776（UI 被压扁）。这里改成 WorldSpace 画布 + 手动逻辑尺寸：
         * 设计高 2588、宽 = 720*2588/1600 = 1164.6（= 按高度适配），1 world unit = 1 RT 像素，
         * 画布中心对齐相机中心、相机正交半高 1294 —— 与 9:20 真机（720×1600 逻辑）的渲染口径一致。 */
        float designW = w * 2588f / h;
        const float designH = 2588f;
        canvas.renderMode = RenderMode.WorldSpace;
        cr.anchorMin = cr.anchorMax = cr.pivot = new Vector2(0.5f, 0.5f);
        cr.sizeDelta = new Vector2(designW, designH);
        cr.anchoredPosition = Vector2.zero;
        cr.localScale = Vector3.one;
        cr.position = Vector3.zero;   // 画布中心对齐相机中心
        Canvas.ForceUpdateCanvases();

        float prevOrtho = cam.orthographicSize;
        cam.orthographicSize = designH * 0.5f;   // 整幅 2588 设计高映射到 RT 1600px
        cam.targetTexture = rt;
        cam.Render();

        var prevActive = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prevActive;

        cam.targetTexture = null;
        cam.orthographicSize = prevOrtho;
        canvas.renderMode = prevMode;
        canvas.worldCamera = prevCam;
        canvas.scaleFactor = prevScale;
        cr.anchorMin = prevAmin; cr.anchorMax = prevAmax; cr.pivot = prevPivot;
        cr.sizeDelta = prevSize; cr.anchoredPosition = prevApos;
        cr.localScale = prevLocalScale;
        cr.position = prevPos;
        if (scaler != null) scaler.enabled = prevScaler;
        Canvas.ForceUpdateCanvases();
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        return tex;
    }

    struct ImgStats { public float whiteFrac, inkFrac, colorFrac; }
    static ImgStats Stats(Texture2D tex)
    {
        var px = tex.GetPixels32();
        int white = 0, ink = 0, color = 0;
        foreach (var p in px)
        {
            int max = Mathf.Max(p.r, Mathf.Max(p.g, p.b));
            int min = Mathf.Min(p.r, Mathf.Min(p.g, p.b));
            if (p.r > 235 && p.g > 235 && p.b > 235) white++;
            else if (max < 120 && min >= 0) ink++;
            if (max - min > 40) color++;
        }
        return new ImgStats
        {
            whiteFrac = white / (float)px.Length,
            inkFrac = ink / (float)px.Length,
            colorFrac = color / (float)px.Length,
        };
    }

    static void WritePng(Texture2D tex, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, tex.EncodeToPNG());
    }

    /// <summary>推进背景 Effect 直到 Glass/Dust/Ball 三组同时可见（最多 20s 模拟时间）。</summary>
    static void AdvanceFxUntilVisible(CgMemoriesUi ui)
    {
        int guard = 0;
        while ((ui.FxVisibleCount(0) == 0 || ui.FxVisibleCount(1) == 0 || ui.FxVisibleCount(2) == 0)
               && guard++ < 400)
            ui.FxAdvanceForTest(0.05f);
    }
}
