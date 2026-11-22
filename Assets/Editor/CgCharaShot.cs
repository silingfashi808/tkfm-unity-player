// 角色鉴赏渲染诊断（CgCharaShot）：走真实渲染链出图，供人眼比对 + 像素统计自检。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCharaShot.Run -logFile out/chara_shot.log
// 产物（2026-11-22 任务 B 收尾改双页面）：
//   D:/Unity/exp/out/chara_smoke/chara_shot_grid.png    页 1 = 网格选人页
//   D:/Unity/exp/out/chara_smoke/chara_shot_viewer.png  页 2 = 鉴赏页（cb10001_1、diff=1、zoom=1.5）
//   D:/Unity/exp/out/chara_shot.json                    两页像素统计 + 断言
//
// 做法：CgHeadlessSession（PausedStart，同 CgCharaViewerSmoke 的装配）+ CgCharaViewerUi
// → viewer 画布临时从 Overlay 切 ScreenSpaceCamera（worldCamera=stage.uiCamera，sortingOrder
// 仍 1050 → 与舞台 UiCanvas=0 同相机分层渲染）→ 三相机渲进 720×1600 RT
//（CgVideoRecorder.Capture 同款）→ ReadPixels 出 PNG → 还原画布为 Overlay。
//
// 页 1（Open 后不选人）：4 列卡带（GridLayoutGroup 真值 x 四等分带内各有非背景像素 = 卡框
// +缩略图真的铺开）+ 顶部返回/筛选按钮带（白胶囊近白像素）。
// 页 2（SelectIndex(0)→PressHanger(1)→PressClothBtn(diff≥1)→SetZoomForTest(1.5)，每步泵帧）：
//   - 右缘衣架/束身衣、底部缩放条的像素存在性用 **A/B 差分**隔离：A = 全 UI，B = 隐藏
//     右缘钮组+缩放条再渲一张（两 capture 之间不泵帧，spine 姿态不动）→ 差分像素只来自
//     UI（zoom 1.5 下立绘横跨全屏，单张图的非背景统计会被 spine 污染，差分才是确定性证据）；
//   - 缩放条 Fill 蓝像素（#2EB9F8±容差；UIbak_001 实测纯白贴图 ×(0.18,0.729,0.973)
//     → 成色即真值）；
//   - spine 显示区非背景占比 + bbox：zoom 1.5 下立绘高 1823×1.5≈2735 > 1600 屏高 →
//     bbox 上下顶满统计区 + 底缘条带仍有立绘像素 = 「底部截断是游戏本相」的可见证据。
//
// 图片查看禁令（工作区 AGENTS.md §0）：本诊断不人眼看图 —— 输出 PNG 给用户验收，
// 程序侧打印/断言像素统计（背景 = bgCamera/GridRoot 的 #1A1521 ≈ (26,21,33)）。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgCharaShot
{
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[chara-shot] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        GameObject bootGo = null;
        CgHeadlessSession session = null;
        CgCharaViewerUi viewer = null;
        GameObject uiCamGo = null;
        try
        {
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); }
            catch (Exception e) { Debug.LogException(e); }
            var data = session.Data;
            var stage = session.Stage;
            // savg10091 的 initBg 在 StartScript 同步段已把 AVG 背景铺上（真值 PlayAvg 开场），
            // 会盖住 viewer 的深色底 —— 模拟「首页 → 角色鉴赏（无剧本在播）」的干净场景就清掉它
            //（SetAvgBg(0) = op9 id=0 的清空语义）。
            stage.SetAvgBg(0);

            bootGo = new GameObject("CgCharaShotBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();

            viewer = CgCharaViewerUi.Create(boot, data, stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();

            var canvasGo = viewer.transform.GetComponentInChildren<Canvas>()?.gameObject;
            var canvas = canvasGo != null ? canvasGo.GetComponent<Canvas>() : null;
            Check("canvas-found", canvas != null, canvas != null);
            int w = stage.ViewW, h = stage.ViewH;
            /* viewer 画布对象在 Default 层（overlay 画布渲染不吃层），而 stage.uiCamera
             * 只剔除 UI 层（cullingMask=1<<22）→ 直接拿 uiCamera 出图会把 viewer UI 整块
             * 剔掉（旧版合成图 UI 缺失的根因）。修法照 CgGalleryShot 的已验证口径：
             * 专用相机只渲 Default 层（viewer 画布），并把 viewer 画布的 worldCamera 指到
             * 它 + 钉 scaleFactor=1（720×1600 1:1）；相机挂在 stage.uiCamera 下继承位姿
             *（ScreenSpaceCamera 画布相对 worldCamera 定位）。spine/stage 画布仍走
             * stage.uiCamera 原路径（pixelHeight=RT 高 → stage 画布 scale=1 不动）。 */
            uiCamGo = new GameObject("CgCharaShotUiCam") { layer = CgStage.LayerUi };
            var uiCam = uiCamGo.AddComponent<Camera>();
            uiCamGo.transform.SetParent(stage.uiCamera.transform, false);   // 同位姿
            uiCam.orthographic = true;
            uiCam.orthographicSize = h / 2f;
            uiCam.nearClipPlane = stage.uiCamera.nearClipPlane;
            uiCam.farClipPlane = stage.uiCamera.farClipPlane;
            uiCam.cullingMask = 1 << 0;                 // 只渲 viewer 画布（Default 层）
            uiCam.clearFlags = CameraClearFlags.Depth;  // 不清色，叠在 bg/spine 之后

            // ---- 页 1：网格选人页（Open 后不选人；edit-mode 缩略图同步直通，泵帧只走布局）
            Pump(viewer, 12);
            var gridTex = Capture(stage, canvas, uiCam, w, h);
            var gridPx = gridTex.GetPixels32();
            var bgC = (Color32)(Color)new Color(0.102f, 0.082f, 0.129f, 1f);   // #1A1521

            // 4 列卡带：GridLayoutGroup 4 列、卡 168 + 间距 8、左右边距 12
            //（CgCharaGridUi 真值）→ 列带 x = [12,180]/[188,356]/[364,532]/[540,708]。
            // 统计区取视口 y ∈ [200,1400)（避开顶部 HeaderH=104 按钮带与底部滚动余量）。
            int bandOk = 0;
            var bandFracs = new List<float>();
            foreach (var (x0, x1) in new[] { (12, 180), (188, 356), (364, 532), (540, 708) })
            {
                var st = NonBgStats(gridPx, w, x0, 200, x1, 1400, bgC, 12);
                bandFracs.Add(st.frac);
                if (st.frac > 0.05f && st.maxX >= 0) bandOk++;
            }
            Check("grid-4col-bands", bandOk == 4,
                  $"bands=[{string.Join(",", bandFracs.ConvertAll(f => f.ToString("P1")))}]（每列带非背景 >5%）");
            // 顶部返回（x 16..166）/ 筛选（x 456..696）按钮带：白胶囊近白像素
            int backWhite = NearWhiteCount(gridPx, w, 16, 1517, 166, 1582, 200);
            int filterWhite = NearWhiteCount(gridPx, w, 456, 1516, 696, 1580, 200);
            Check("grid-top-buttons", backWhite > 300 && filterWhite > 300,
                  $"back={backWhite} filter={filterWhite} 近白像素（白胶囊按钮带）");
            Debug.Log("[chara-shot] grid -> chara_shot_grid.png");
            WritePng(gridTex, "D:/Unity/exp/out/chara_smoke/chara_shot_grid.png");
            result["grid"] = new { bandNonBgFrac = bandFracs, backWhite, filterWhite };
            UnityEngine.Object.DestroyImmediate(gridTex);

            // ---- 页 2：鉴赏页（换装 cloth=1 → diff≥1 → zoom=1.5，每步泵帧）
            viewer.SelectIndex(0);
            Check("viewer-selected", viewer.SpineLoaded && viewer.SpineSAnim != null,
                  $"{viewer.SpineLoaded}/{viewer.SpineSAnim != null}");
            Pump(viewer, 90);                       // AVG_Idle 推进 1.5s 到稳定待机循环
            viewer.PressHanger(1);                  // cb10001_1
            Pump(viewer, 30);
            viewer.PressClothBtn();                 // diff 0→1（Lv1）
            Pump(viewer, 15);
            Check("viewer-cloth-diff-zoom", viewer.CurrentCloth == 1 && viewer.CurrentDiff >= 1,
                  $"cloth={viewer.CurrentCloth} diff={viewer.CurrentDiff}");
            viewer.SetZoomForTest(1.5f);
            Pump(viewer, 30);

            var texA = Capture(stage, canvas, uiCam, w, h);            // A = 全 UI
            // B = 隐藏右缘钮组 + 缩放条（两 capture 之间不泵帧 → spine 姿态不动 → 差分纯 UI）
            var uiGos = new List<GameObject>();
            foreach (var n in new[] { "BtnHanger1", "BtnHanger2", "BtnHanger3", "BtnCloth",
                                      "BtnZoomOut", "BtnZoomIn", "ZoomSlider" })
            {
                var go = GameObject.Find(n);
                if (go != null) { uiGos.Add(go); go.SetActive(false); }
            }
            Canvas.ForceUpdateCanvases();
            var texB = Capture(stage, canvas, uiCam, w, h);
            foreach (var go in uiGos) go.SetActive(true);
            Canvas.ForceUpdateCanvases();

            var pxA = texA.GetPixels32();
            var pxB = texB.GetPixels32();

            // 右缘按钮列（A/B 差分；screenY = canvasY + 800，衣架 canvasY=270/160/50 ±35、
            // 束身衣 canvasY=-70 ±40；x = 画布 [226,342]/[261,342] → screen [586,702]/[621,702]）
            int h1 = DiffCount(pxA, pxB, w, 586, 1035, 702, 1105);
            int h2 = DiffCount(pxA, pxB, w, 586, 925, 702, 995);
            int h3 = DiffCount(pxA, pxB, w, 586, 815, 702, 885);
            int clothBand = DiffCount(pxA, pxB, w, 621, 690, 702, 770);
            Check("viewer-hanger-bands", h1 > 60 && h2 > 60 && h3 > 60,
                  $"diff h1={h1} h2={h2} h3={h3}（衣架 1/2/3 像素，A/B 差分）");
            Check("viewer-cloth-band", clothBand > 60, $"diff={clothBand}（束身衣 Icon+档位数字）");
            // 底部缩放条（x 96..624、y 28..92）差分 + Fill 蓝（#2EB9F8=(46,185,248) ±28）
            int zoomBand = DiffCount(pxA, pxB, w, 96, 28, 624, 92);
            int fillBlue = ColorCount(pxA, w, 193, 28, 527, 92, 46, 185, 248, 28);
            Check("viewer-zoom-band", zoomBand > 500, $"diff={zoomBand}（滑条+±钮）");
            Check("viewer-fill-blue", fillBlue > 200,
                  $"{fillBlue} 像素 ≈#2EB9F8±28（Fill = UIbak_001×(0.18,0.729,0.973)）");
            // 安静区对照（左中 x 0..300、y 600..1000 无 UI）→ 差分应≈0（B 只隐藏了钮组）
            int quiet = DiffCount(pxA, pxB, w, 0, 600, 300, 1000);
            Check("viewer-quiet-region-clean", quiet < 200, $"diff={quiet}（无 UI 区不受钮组显隐影响）");

            // spine 统计（用 B 图避开 UI）：统计区 x ∈ [0,560)、y ∈ [110,1490)（避开顶栏
            // y≥1496 与右缘钮列 x≥586；zoom bar y<110 已让开）。zoom 1.5 下立绘
            // 1823×1.5≈2735 > 1600 屏高 → bbox 上下顶满统计区 + 底缘条带（y<24）仍有
            // 立绘像素 = 底部截断（游戏本相）。
            var sp = NonBgStats(pxB, w, 0, 110, 560, 1490, bgC, 12);
            int bottomStrip = NonBgStats(pxB, w, 0, 0, 560, 24, bgC, 12).nonBg;
            Check("spine-painted", sp.frac > 0.02f && sp.frac < 0.85f && sp.maxX >= 0,
                  $"nonBg={sp.frac:P1} bbox=[{sp.minX},{sp.minY},{sp.maxX},{sp.maxY}]");
            Check("spine-bbox-over-100pct-screen", sp.minY <= 112 && sp.maxY >= 1487,
                  $"bbox y [{sp.minY},{sp.maxY}] 顶满统计区（立绘高 2735 ≈171% 屏高，被屏裁剪）");
            Check("spine-bottom-truncated", bottomStrip > 200,
                  $"{bottomStrip} 非背景像素 @ y<24（立绘延伸出屏底 = 底部截断）");

            Debug.Log("[chara-shot] viewer -> chara_shot_viewer.png");
            WritePng(texA, "D:/Unity/exp/out/chara_smoke/chara_shot_viewer.png");
            result["viewer"] = new
            {
                hangerDiff = new[] { h1, h2, h3 },
                clothBandDiff = clothBand,
                zoomBandDiff = zoomBand,
                fillBluePixels = fillBlue,
                quietRegionDiff = quiet,
                spine = new { nonBgFrac = sp.frac, bbox = new[] { sp.minX, sp.minY, sp.maxX, sp.maxY }, bottomStripNonBg = bottomStrip },
            };

            UnityEngine.Object.DestroyImmediate(texA);
            UnityEngine.Object.DestroyImmediate(texB);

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
            if (viewer != null) UnityEngine.Object.DestroyImmediate(viewer.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
            if (uiCamGo != null) UnityEngine.Object.DestroyImmediate(uiCamGo);
        }

        string outPath = "D:/Unity/exp/out/chara_shot.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[chara-shot] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }

    // ---- 泵帧：spine 动画（animDt 口径）+ 画布布局（编辑态无 PlayerLoop 的同款手法）
    static void Pump(CgCharaViewerUi v, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            v.PumpTouchFrame(1f / 60f);
            Canvas.ForceUpdateCanvases();
        }
    }

    // ---- 合成出图：bg → cg → stage.uiCamera（spine + stage 画布）→ uiCam（viewer 画布）。
    // viewer 画布临时切 ScreenSpaceCamera 挂到 uiCam 并钉 scaleFactor=1（CgGalleryShot
    // 同款；scaler 关闭防编辑态屏幕尺寸干扰），渲完全部还原。
    static Texture2D Capture(CgStage stage, Canvas canvas, Camera uiCam, int w, int h)
    {
        var scaler = canvas.GetComponent<UnityEngine.UI.CanvasScaler>();
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        var prevMode = canvas.renderMode;
        var prevCam = canvas.worldCamera;
        var prevScaler = scaler != null && scaler.enabled;
        var prevScale = canvas.scaleFactor;
        if (scaler != null) scaler.enabled = false;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = uiCam;
        canvas.scaleFactor = 1f;
        Canvas.ForceUpdateCanvases();

        stage.bgCamera.targetTexture = rt; stage.bgCamera.Render();   // 深色底（Open 时已置 #1A1521）
        stage.cgCamera.targetTexture = rt; stage.cgCamera.Render();
        stage.uiCamera.targetTexture = rt; stage.uiCamera.Render();   // spine（UI 层）+ stage 画布
        uiCam.targetTexture = rt; uiCam.Render();                     // viewer 画布（Default 层）

        var prevActive = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prevActive;

        stage.bgCamera.targetTexture = null;
        stage.cgCamera.targetTexture = null;
        stage.uiCamera.targetTexture = null;
        uiCam.targetTexture = null;
        canvas.renderMode = prevMode;
        canvas.worldCamera = prevCam;
        canvas.scaleFactor = prevScale;
        if (scaler != null) scaler.enabled = prevScaler;
        Canvas.ForceUpdateCanvases();
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        return tex;
    }

    static void WritePng(Texture2D tex, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, tex.EncodeToPNG());
    }

    struct RegionStat { public float frac; public int nonBg, minX, minY, maxX, maxY; }

    // 区域非背景统计（背景 = #1A1521 深色底，±tol 通道容差；ReadPixels 自下而上）
    static RegionStat NonBgStats(Color32[] px, int w, int x0, int y0, int x1, int y1, Color32 bg, int tol)
    {
        long nonBg = 0, total = 0;
        int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var c = px[y * w + x];
                total++;
                if (Math.Abs(c.r - bg.r) > tol || Math.Abs(c.g - bg.g) > tol || Math.Abs(c.b - bg.b) > tol)
                {
                    nonBg++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        return new RegionStat { frac = total > 0 ? nonBg / (float)total : 0f, nonBg = (int)nonBg, minX = minX, minY = minY, maxX = maxX, maxY = maxY };
    }

    // 近白像素计数（按钮白胶囊；ReadPixels 自下而上）
    static int NearWhiteCount(Color32[] px, int w, int x0, int y0, int x1, int y1, int thr)
    {
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var c = px[y * w + x];
                if (c.r >= thr && c.g >= thr && c.b >= thr) n++;
            }
        return n;
    }

    // 目标色像素计数（缩放条 Fill 蓝；±tolRGB 通道容差）
    static int ColorCount(Color32[] px, int w, int x0, int y0, int x1, int y1,
                          int r, int g, int b, int tol)
    {
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var c = px[y * w + x];
                if (Math.Abs(c.r - r) <= tol && Math.Abs(c.g - g) <= tol && Math.Abs(c.b - b) <= tol) n++;
            }
        return n;
    }

    // A/B 差分像素计数（任一通道差 >12 = 有变化；两图之间不泵帧 → 差分纯 UI）
    static int DiffCount(Color32[] a, Color32[] b, int w, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var ca = a[y * w + x];
                var cb = b[y * w + x];
                if (Math.Abs(ca.r - cb.r) > 12 || Math.Abs(ca.g - cb.g) > 12 || Math.Abs(ca.b - cb.b) > 12) n++;
            }
        return n;
    }
}
