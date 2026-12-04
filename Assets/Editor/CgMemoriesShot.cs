// 「回忆」板块出图/冒烟（2026-12-03）：真实 UI 渲染链 + 像素统计。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgMemoriesShot.Run -logFile out/memories_shot.log
// 产物：
//   D:/Unity/exp/out/memories_shot/list_main.png    主线章节列表
//   D:/Unity/exp/out/memories_shot/main_chapter.png 章节关卡列表（第一章）
//   D:/Unity/exp/out/memories_shot/list_event.png   活动 banner 列表
//   D:/Unity/exp/out/memories_shot/event_detail.png 活动详情（最新活动，子剧情+横幅）
//   D:/Unity/exp/out/memories_shot/result.json      断言/像素统计
// 断言口径：画布 720×1600、白面板在中央（像素近白占比 > 25%）；每页内容区有非白/非背景像素；
//   活动列表页有彩色 banner 像素；事件详情页 ≥ 3 行子条目。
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
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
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
            Check("canvas-1150", canvas != null && canvas.sortingOrder == 1150, canvas != null ? canvas.sortingOrder : -1);

            var shotDir = "D:/Unity/exp/out/memories_shot";
            Directory.CreateDirectory(shotDir);

            var tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "list_main.png"));
            var st = Stats(tex);
            Check("main-list-rows", ui.NowRowCount >= 20, ui.NowRowCount);
            Check("main-panel-white", st.whiteFrac > 0.25f, st.whiteFrac);
            Check("main-content-ink", st.inkFrac > 0.02f, st.inkFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            ui.ShowChapterForTest(1);
            ui.ForceLayoutForTest();
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "main_chapter.png"));
            st = Stats(tex);
            Check("chapter-rows", ui.NowRowCount >= 5, ui.NowRowCount);
            Check("chapter-title", ui.NowTitle == "第一章", ui.NowTitle);
            Check("chapter-content-ink", st.inkFrac > 0.015f, st.inkFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            ui.PressBack();
            ui.SwitchTabForTest(1);
            ui.ForceLayoutForTest();
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "list_event.png"));
            st = Stats(tex);
            Check("event-tab", ui.NowTab == 1, ui.NowTab);
            Check("event-rows", ui.NowRowCount >= 50, ui.NowRowCount);
            Check("event-banners-color", st.colorFrac > 0.02f, st.colorFrac);
            UnityEngine.Object.DestroyImmediate(tex);

            ui.ShowEventForTest(0);
            ui.ForceLayoutForTest();
            tex = Capture(canvas, cam, 720, 1600);
            WritePng(tex, Path.Combine(shotDir, "event_detail.png"));
            st = Stats(tex);
            Check("event-detail-title", !string.IsNullOrEmpty(ui.NowTitle), ui.NowTitle);
            Check("event-detail-rows", ui.NowRowCount >= 3, ui.NowRowCount);
            Check("event-detail-banner-color", st.colorFrac > 0.01f, st.colorFrac);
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
        var prevMode = canvas.renderMode;
        var prevCam = canvas.worldCamera;
        var prevScaler = scaler != null && scaler.enabled;
        var prevScale = canvas.scaleFactor;
        if (scaler != null) scaler.enabled = false;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = cam;
        canvas.scaleFactor = 1f;
        Canvas.ForceUpdateCanvases();

        cam.targetTexture = rt;
        cam.Render();

        var prevActive = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prevActive;

        cam.targetTexture = null;
        canvas.renderMode = prevMode;
        canvas.worldCamera = prevCam;
        canvas.scaleFactor = prevScale;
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
}
