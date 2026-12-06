// 角色鉴赏渲染诊断（CgCharaShot）：走真实渲染链出图，供人眼比对 + 像素统计自检。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCharaShot.Run -logFile out/chara_shot.log
// 产物（2026-11-22 任务 B 收尾改双页面）：
//   D:/Unity/exp/out/chara_smoke/chara_shot_grid.png    页 1 = 网格选人页
//   D:/Unity/exp/out/chara_smoke/chara_shot_viewer.png  页 2 = 鉴赏页（cb10001_1、diff=2、zoom=1 固定比例）
//   D:/Unity/exp/out/chara_shot.json                    两页像素统计 + 断言
//
// 做法：CgHeadlessSession（PausedStart，同 CgCharaViewerSmoke 的装配）+ CgCharaViewerUi
// → viewer 画布临时从 Overlay 切 ScreenSpaceCamera（worldCamera=stage.uiCamera，sortingOrder
// 仍 1050 → 与舞台 UiCanvas=0 同相机分层渲染）→ 三相机渲进 720×1600 RT
//（CgVideoRecorder.Capture 同款）→ ReadPixels 出 PNG → 还原画布为 Overlay。
//
// 页 1（Open 后不选人）：4 列卡带（GridLayoutGroup 真值 x 四等分带内各有非背景像素 = 卡框
// +缩略图真的铺开）+ 顶部返回/筛选按钮带（白胶囊近白像素）。
// 页 2（SelectIndex(0)→PressHanger(1)→PressClothBtn(diff≥1)→SetZoomForTest(1)，每步泵帧）：
//   - 右缘衣架/束身衣、底部缩放条的像素存在性用 **A/B 差分**隔离：A = 全 UI，B = 隐藏
//     右缘钮组+缩放条再渲一张（两 capture 之间不泵帧，spine 姿态不动）→ 差分像素只来自
//     UI（修2 contain-fit 立绘右缘 canvas x≈+320=screen 680，与右缘钮带 x≥586 重叠，
//     单张图的非背景统计会被 spine 污染，差分才是确定性证据）；
//   - 缩放条 Fill 蓝像素（#2EB9F8±容差；UIbak_001 实测纯白贴图 ×(0.18,0.729,0.973)
//     → 成色即真值）；
//   - spine 取景（2026-11-25 固定比例）：localScale=0.761×zoom、骨架原点 (0,153)；
//     允许大剑/高角色超出屏幕（游戏同款），不再 contain-fit。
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
        // 2026-11-25：可用 TKFM_SHOT_CHAR=<角色ID> 指定出图角色（默认仍走 SelectIndex(0)=10001）；
        // 指定时跳过换装/暴露度与「contain-fit 几何」断言，只出该角色默认态的鉴赏页图供比对。
        int shotChar = 0;
        int.TryParse(Environment.GetEnvironmentVariable("TKFM_SHOT_CHAR"), out shotChar);
        bool custom = shotChar > 0;
        // 2026-11-25：TKFM_SHOT_ZOOM=<倍率> 指定出图缩放（默认 1 = 游戏默认档），
        // 用于核对缩放上下限（0.5/2.5）与游戏一致。
        float shotZoom = 1f;
        if (!float.TryParse(Environment.GetEnvironmentVariable("TKFM_SHOT_ZOOM"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out shotZoom) || shotZoom <= 0f)
            shotZoom = 1f;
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

            // 4 列卡带：GridLayoutGroup 4 列、槽位 116 + 列距 47.6、左右边距 39
            //（CgCharaGridUi 2026-11-25 prefab 真值）→ 底板（比槽位宽 22）列带 x ≈
            // [5,144]/[152,292]/[300,440]/[448,588]，取整列带统计非背景占比。
            // 统计区取视口 y ∈ [200,1400)（避开顶部 HeaderH=104 按钮带与底部滚动余量）。
            int bandOk = 0;
            var bandFracs = new List<float>();
            foreach (var (x0, x1) in new[] { (5, 144), (152, 292), (300, 440), (448, 588) })
            {
                var st = NonBgStats(gridPx, w, x0, 200, x1, 1400, bgC, 12);
                bandFracs.Add(st.frac);
                if (st.frac > 0.05f && st.maxX >= 0) bandOk++;
            }
            Check("grid-4col-bands", bandOk == 4,
                  $"bands=[{string.Join(",", bandFracs.ConvertAll(f => f.ToString("P1")))}]（每列带非背景 >5%）");
            // 顶部返回（x -8..162，中心距顶 103.87）/ 筛选（x 456..696，同排）按钮带：白胶囊近白像素
            //（2026-12-06 任务 C：返回键=回忆页 UIbtn_043 170.57×74.19；两钮中心距顶均 103.87）
            int backWhite = NearWhiteCount(gridPx, w, 0, 1457, 166, 1535, 200);
            int filterWhite = NearWhiteCount(gridPx, w, 456, 1462, 696, 1530, 200);
            Check("grid-top-buttons", backWhite > 300 && filterWhite > 300,
                  $"back={backWhite} filter={filterWhite} 近白像素（白胶囊按钮带）");
            Debug.Log("[chara-shot] grid -> chara_shot_grid.png");
            WritePng(gridTex, "D:/Unity/exp/out/chara_smoke/chara_shot_grid.png");
            result["grid"] = new { bandNonBgFrac = bandFracs, backWhite, filterWhite };
            UnityEngine.Object.DestroyImmediate(gridTex);

            // ---- 页 2：鉴赏页（换装 cloth=1 → diff≥1 → zoom=1 contain-fit，每步泵帧）
            if (custom) viewer.SelectChar(shotChar); else viewer.SelectIndex(0);
            Check("viewer-selected", viewer.SpineLoaded && viewer.SpineSAnim != null,
                  $"{viewer.SpineLoaded}/{viewer.SpineSAnim != null}");
            Pump(viewer, 90);                       // AVG_Idle 推进 1.5s 到稳定待机循环
            /* 2026-11-25 固定比例口径：localScale = SpineBaseScale×zoom（0.761）；摆位横向
             * 骨架原点 x=0、垂直原点 y=153 + 出画自检（2026-11-28：仅当头顶超出屏幕顶
             * 才下移刚好收进；2026-12-01 顶栏删除后该线由 696 抬到 796）。
             * 不再断言 contain-fit —— 游戏本来就允许大剑/高角色超出屏幕。
             * 目标：bounds 高度 >1000（明显大于旧 fit 的 836），且头顶收进可视区。 */
            var sbLoad = UnionBoundsOf(viewer.SpineRoot);
            var rootLoad = viewer.SpineRoot;
            var loadPos = rootLoad != null ? rootLoad.transform.position : Vector3.zero;
            // 屏幕顶 ±40：装载瞬间钳到 796，但这里先泵了 90 帧 AVG_Idle，姿势变化会使
            // Renderer bounds 顶边自然漂移，非摆位误差；装载态精确断言在冒烟。
            if (!custom) Check("spine-fixed-placement", sbLoad.HasValue
                  && Mathf.Abs(viewer.SpineLocalScale.x - viewer.SpineBaseScale) < 1e-4f
                  && Mathf.Abs(loadPos.x) < 0.5f && sbLoad.Value.max.y < 796f + 40f
                  && sbLoad.Value.size.y > 1000f,
                  sbLoad.HasValue
                      ? $"size={sbLoad.Value.size.x:F0}×{sbLoad.Value.size.y:F0} originX={loadPos.x:F1} top={sbLoad.Value.max.y:F1} scale={viewer.SpineLocalScale.x:F3}"
                      : "bounds 不可用");
            if (!custom)
            {
                viewer.PressHanger(1);              // cb10001_1
                Pump(viewer, 30);
                viewer.PressClothBtn();             // diff 1→2（Lv2；2026-11-23 无 0 档，装载即 Lv1）
                Pump(viewer, 15);
                Check("viewer-cloth-diff-zoom", viewer.CurrentCloth == 1 && viewer.CurrentDiff >= 1,
                      $"cloth={viewer.CurrentCloth} diff={viewer.CurrentDiff}");
            }
            viewer.SetZoomForTest(shotZoom);        // 固定比例口径：默认 zoom=1（游戏默认档）出图
            Pump(viewer, 30);

            var texA = Capture(stage, canvas, uiCam, w, h);            // A = 全 UI
            // B = 隐藏右缘钮组 + 缩放条（两 capture 之间不泵帧 → spine 姿态不动 → 差分纯 UI）
            var uiGos = new List<GameObject>();
            foreach (var n in new[] { "BtnHanger1", "BtnHanger2", "BtnHanger3", "BtnCloth",
                                      "BtnZoomOut", "BtnZoomIn", "ZoomSlider", "BtnVoice" })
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

            // 右缘按钮列（A/B 差分；screen x = 画布x+360、screenY = canvasY+800。修1 真值：
            // 钮 pivot=中心、中心距右缘 76 → 图像系 x=644；衣架 canvasY=268/161/54 →
            // screenY 1068/961/854（Icon 83×60 @ (0,3.5) + 数字 16×42 @ (23,21)）；
            // 束身衣 canvasY=-54 → 746（Icon 64×64 @ (6,3.5)，档位数字在其下 y≈709））
            int h1 = DiffCount(pxA, pxB, w, 598, 1036, 692, 1116);
            int h2 = DiffCount(pxA, pxB, w, 598, 929, 692, 1009);
            int h3 = DiffCount(pxA, pxB, w, 598, 822, 692, 902);
            int clothBand = DiffCount(pxA, pxB, w, 610, 682, 692, 786);
            if (!custom) Check("viewer-hanger-bands", h1 > 60 && h2 > 60 && h3 > 60,
                  $"diff h1={h1} h2={h2} h3={h3}（衣架 1/2/3 像素，A/B 差分）");
            if (!custom) Check("viewer-cloth-band", clothBand > 60, $"diff={clothBand}（束身衣 Icon+档位数字）");
            // 底部缩放条（修4 真值：Zoom 组 y=-586 → screenY 214±32；滑条 348 宽 → x 186..534、
            // ±钮 63 @ canvas ±232 → x 96.5..159.5 / 560.5..623.5）差分 + Fill 蓝
            //（#2EB9F8=(46,185,248) ±28；zoom=1 → normalized 0.25 → Fill x≈194..277、高 8）
            int zoomBand = DiffCount(pxA, pxB, w, 90, 178, 630, 250);
            int fillBlue = ColorCount(pxA, w, 190, 205, 530, 224, 46, 185, 248, 28);
            if (!custom) Check("viewer-zoom-band", zoomBand > 500, $"diff={zoomBand}（滑条+±钮）");
            if (!custom) Check("viewer-fill-blue", fillBlue > 200,
                  $"{fillBlue} 像素 ≈#2EB9F8±28（Fill = UIbak_001×(0.18,0.729,0.973)）");
            // 安静区对照（左中 x 0..300、y 600..1000 无 UI）→ 差分应≈0（B 只隐藏了钮组）
            int quiet = DiffCount(pxA, pxB, w, 0, 600, 300, 1000);
            if (!custom) Check("viewer-quiet-region-clean", quiet < 200, $"diff={quiet}（无 UI 区不受钮组显隐影响）");

            // spine 取景统计（修2 新口径）：用 B 图避开右缘钮/缩放条 UI（B 已 SetActive(false)
            // 那组钮，故统计区可放开到全宽）。统计区 y ∈ [110,1420)：顶栏 y≥1496、名字 Text
            // 带 image y≈1434..1486（顶栏正下方，fit 后不再被全屏立绘吞掉）都排除在外。
            // 固定比例 → 立绘接近满屏（允许横向裁切），像素 bbox 高度 >900。
            var sp = NonBgStats(pxB, w, 0, 110, 720, 1420, bgC, 12);
            // 该断言只描述「默认档（zoom=1）下立绘大致占住统计区」。TKFM_SHOT_ZOOM 出来的
            // 缩放档位图必然偏离（2.5 档满屏 >85%、0.5 档 <2%），不做断言只记日志。
            bool zoomDefault = Mathf.Abs(shotZoom - 1f) < 1e-4f;
            if (zoomDefault)
                Check("spine-painted", sp.frac > 0.02f && sp.frac < 0.85f && sp.maxX >= 0,
                      $"nonBg={sp.frac:P1} bbox=[{sp.minX},{sp.minY},{sp.maxX},{sp.maxY}]");
            else
                Debug.Log($"[chara-shot] spine-painted 跳过（zoom={shotZoom:F2}）nonBg={sp.frac:P1}");
            /* 像素 bbox 只做「画到了」的日志（深色衣服/半透明区域会被 12 级差漏检，
             * 不作为几何断言）；尺寸与摆位口径以 bounds 为准。 */
            float cy = (sp.minY + sp.maxY) / 2f;
            Debug.Log($"[chara-shot] spine-bbox bbox=[{sp.minX},{sp.minY},{sp.maxX},{sp.maxY}] cy={cy:F0}（仅诊断）");
            // 换肤（diff≥1）后尺寸不缩小：SetCharSkin 只换附件，固定比例基准不变。
            var sb = UnionBoundsOf(viewer.SpineRoot);
            if (!custom) Check("spine-bounds-size-after-diff", sb.HasValue && sb.Value.size.y > 1000f,
                  sb.HasValue
                      ? $"size={sb.Value.size.x:F0}×{sb.Value.size.y:F0}（换肤后仍为固定比例，不缩小）"
                      : "bounds 不可用");

            string viewerPng = custom
                ? $"D:/Unity/exp/out/chara_smoke/chara_shot_viewer_{shotChar}{(Mathf.Abs(shotZoom - 1f) > 1e-4f ? "_z" + shotZoom.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "")}.png"
                : "D:/Unity/exp/out/chara_smoke/chara_shot_viewer.png";
            Debug.Log($"[chara-shot] viewer -> {viewerPng}");
            WritePng(texA, viewerPng);
            // 页 2b：破衣演出（2026-12-04 重逆向：UI_Home/ef62058 的 7 发射器）——
            // 手动起播到峰值帧出图，供核对「上半屏白雾/水 + 下半屏烟 + 随机水珠」是否上屏。
            string breakPng = null;
            try
            {
                viewer.PlayBreakFlash(3);
                viewer.PumpTouchFrame(0.19f);          // 峰值 = 1.5s×12.5% ≈ 0.1875s
                Canvas.ForceUpdateCanvases();
                var texB2 = Capture(stage, canvas, uiCam, w, h);
                breakPng = "D:/Unity/exp/out/chara_smoke/chara_shot_breakflash.png";
                WritePng(texB2, breakPng);
                // 数值：中心区平均亮度应显著高于默认（白屏），且非纯白（白浊纹理有暗部）
                var pxB2 = texB2.GetPixels32();
                var st2 = NonBgStats(pxB2, w, 0, 300, 720, 1300, new Color32(0x1A, 0x15, 0x21, 0xFF), 4);
                result["breakFlash"] = new
                {
                    playing = viewer.BreakFlashPlaying,
                    white = viewer.BreakFlashWhiteAlpha,
                    cum = viewer.BreakFlashCumAlpha,
                    hasSprite = viewer.BreakFlashHasSprite,
                    png = breakPng,
                };
                Debug.Log($"[chara-shot] breakflash -> {breakPng} white={viewer.BreakFlashWhiteAlpha:F2} cum={viewer.BreakFlashCumAlpha:F2}");
                UnityEngine.Object.DestroyImmediate(texB2);
                for (int i = 0; i < 40; i++) viewer.PumpTouchFrame(1f / 60f);   // 收掉
            }
            catch (Exception e) { Debug.LogWarning("[chara-shot] breakflash 失败: " + e.Message); }
            // 页 3：语音鉴赏页（2026-11-30）—— 打开 22 槽列表并出图
            string voicePng = null;
            try
            {
                viewer.OpenVoicePage();
                Pump(viewer, 5);
                Canvas.ForceUpdateCanvases();
                var texV = Capture(stage, canvas, uiCam, w, h);
                voicePng = "D:/Unity/exp/out/chara_smoke/chara_shot_voice.png";
                WritePng(texV, voicePng);
                result["voicePage"] = new
                {
                    visible = viewer.VoicePageVisible,
                    slots = viewer.VoiceSlotCount,
                    unlocked = viewer.VoiceUnlockedCount,
                    playable = viewer.VoicePagePlayableCount,
                    png = voicePng,
                };
                Debug.Log($"[chara-shot] voice -> {voicePng} slots={viewer.VoiceSlotCount} unlocked={viewer.VoiceUnlockedCount}");
                UnityEngine.Object.DestroyImmediate(texV);
                viewer.CloseVoicePage();
                Pump(viewer, 3);
            }
            catch (Exception ve)
            {
                Debug.LogWarning("[chara-shot] 语音页出图失败: " + ve.Message);
            }

            result["viewer"] = new
            {
                hangerDiff = new[] { h1, h2, h3 },
                clothBandDiff = clothBand,
                zoomBandDiff = zoomBand,
                fillBluePixels = fillBlue,
                quietRegionDiff = quiet,
                spine = new
                {
                    nonBgFrac = sp.frac,
                    bbox = new[] { sp.minX, sp.minY, sp.maxX, sp.maxY },
                    bounds = sb.HasValue
                        ? new[] { sb.Value.size.x, sb.Value.size.y, sb.Value.center.x, sb.Value.center.y }
                        : null,
                },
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

    // Renderer bounds 并集（CgCharaViewerSmoke 同款）：修2 bounds 级取景断言用
    //（UiRoot 下 1 世界单位 = 1 画布像素；screen x = 画布 x + 360、screen y = 画布 y + 800）。
    static Bounds? UnionBoundsOf(GameObject root)
    {
        if (root == null) return null;
        Bounds acc = default;
        bool has = false;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || !r.enabled) continue;
            var b = r.bounds;
            if (b.size.x <= 0f && b.size.y <= 0f) continue;
            if (!has) { acc = b; has = true; }
            else acc.Encapsulate(b);
        }
        return has ? acc : (Bounds?)null;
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
