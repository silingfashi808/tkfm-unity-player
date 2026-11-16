// 画幅自适应 / 分屏 edit-mode 冒烟（2026-11-15）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgScreenFitSmoke.Run -logFile out/screen_fit_smoke.log
// 纯数值断言：不读图、不建画布像素、不跑 PlayerLoop、不进 Play Mode。
// 分屏的系统门槛是 manifest 的 android:resizeableActivity（见 TkfmAndroidPostprocess），
// 渲染侧 CgStage.ScreenFit 早已具备；这里只回归 ComputeViewport / ApplyScreenFit / InsideView
// 在常规与【分屏极端窗口】下的数值正确性，以及无头（ScreenFit=false）语义不被破坏。
//
// 为什么独立成文件：同一工程里有并行 agent 在改 CgGallerySmoke.cs / 各 UI 冒烟，
// 新开一个 edit-mode 冒烟避免抢同一文件；本文件不触碰任何并行任务的文件。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgScreenFitSmoke
{
    static readonly Rect FullRect = new Rect(0, 0, 1, 1);
    const float Eps = 1e-4f;
    const float RatioEps = 1e-3f;
    const float ViewAspect = 720f / 1600f;   // = 0.45，逻辑画幅 20:9

    static bool Near(float a, float b, float eps = Eps) => Mathf.Abs(a - b) <= eps;
    static bool RectEq(Rect a, Rect b, float eps = Eps) =>
        Near(a.x, b.x, eps) && Near(a.y, b.y, eps) && Near(a.width, b.width, eps) && Near(a.height, b.height, eps);

    // 有效画面区：x/y 在 [0,1]、w/h>0、右下不越界、面积>0、且等比（像素宽高比 == 逻辑画幅比）。
    static bool ValidViewport(Rect r, int viewW, int viewH, int screenW, int screenH, out string detail)
    {
        float pxW = r.width * screenW, pxH = r.height * screenH;
        bool bounds = r.x >= -Eps && r.y >= -Eps && r.x + r.width <= 1f + Eps && r.y + r.height <= 1f + Eps;
        bool positive = r.width > 0f && r.height > 0f && r.width * r.height > 0f;
        bool ratio = !Mathf.Approximately(pxW, 0f) && !Mathf.Approximately(pxH, 0f)
                  && Mathf.Abs(pxW / pxH - (float)viewW / viewH) < RatioEps;
        detail = $"rect=({r.x:F4},{r.y:F4},{r.width:F4},{r.height:F4}) px={pxW:F1}x{pxH:F1} " +
                 $"ratio={(pxH > 0 ? pxW / pxH : 0):F4} bounds={bounds} positive={positive} ratioOk={ratio}";
        return bounds && positive && ratio;
    }

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        int passed = 0;
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (ok) passed++; else fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[screenfit-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgStage stage = null;
        try
        {
            // ---- 静态纯数值：ComputeViewport ------------------------------------
            // 1) 恰好 20:9 的全屏 1080×2400 → 满屏，无留边
            var full = CgStage.ComputeViewport(720, 1600, 1080, 2400);
            Check("fit-20-9-fullscreen", RectEq(full, FullRect), full.ToString());

            // 2) 屏更宽（1920×1080）→ 左右留边、居中、w<1、h≈1
            var wide = CgStage.ComputeViewport(720, 1600, 1920, 1080);
            bool wideCentered = Near(wide.x + wide.width * 0.5f, 0.5f) && Near(wide.y, 0f);
            Check("fit-wider-screen-pillarbox",
                wide.width < 1f && Near(wide.height, 1f) && wideCentered && wide.x > 0f,
                $"rect={wide} centered={wideCentered}");

            // 3) 屏更高（600×1600）→ 上下留边、h<1、w≈1、居中
            var tall = CgStage.ComputeViewport(720, 1600, 600, 1600);
            bool tallCentered = Near(tall.y + tall.height * 0.5f, 0.5f) && Near(tall.x, 0f);
            Check("fit-taller-screen-letterbox",
                tall.height < 1f && Near(tall.width, 1f) && tallCentered && tall.y > 0f,
                $"rect={tall} centered={tallCentered}");

            // 4) 极端分屏：竖分屏半宽 360×1600
            var splitV = CgStage.ComputeViewport(720, 1600, 360, 1600);
            Check("fit-split-portrait-360x1600",
                ValidViewport(splitV, 720, 1600, 360, 1600, out var splitVDetail), splitVDetail);

            // 5) 极端分屏：横分屏扁窗 1600×400
            var splitH = CgStage.ComputeViewport(720, 1600, 1600, 400);
            Check("fit-split-landscape-1600x400",
                ValidViewport(splitH, 720, 1600, 1600, 400, out var splitHDetail), splitHDetail);

            // 6) 非法输入兜底（screenW<=0 / screenH<=0 / viewW<=0 / viewH<=0）一律 FullRect
            Check("fit-invalid-args-fullrect",
                RectEq(CgStage.ComputeViewport(720, 1600, 0, 1600), FullRect) &&
                RectEq(CgStage.ComputeViewport(720, 1600, 1080, 0), FullRect) &&
                RectEq(CgStage.ComputeViewport(0, 1600, 1080, 2400), FullRect) &&
                RectEq(CgStage.ComputeViewport(720, 0, 1080, 2400), FullRect),
                "screenW<=0 / screenH<=0 / viewW<=0 / viewH<=0");

            // ---- 实例：构造 CgStage（纯数值路径，不渲染、不加载 manifest）------
            stage = new CgStage(new CgData(), new CgCameraFx());
            var clearField = typeof(CgStage).GetField("clearCamera", BindingFlags.NonPublic | BindingFlags.Instance);
            var clear = clearField != null ? clearField.GetValue(stage) as Camera : null;
            Check("stage-cameras-exist",
                stage.bgCamera != null && stage.cgCamera != null && stage.uiCamera != null && clear != null,
                $"bg={stage.bgCamera != null} cg={stage.cgCamera != null} ui={stage.uiCamera != null} clear={clear != null}");

            var cams = new[] { stage.bgCamera, stage.cgCamera, stage.uiCamera };
            Func<bool> allFullRect = () => cams.All(c => c != null && RectEq(c.rect, FullRect));
            Func<bool> allAspectPinned = () => cams.All(c => c != null && Near(c.aspect, ViewAspect));

            // 7) 无头语义：ScreenFit=false → 返回 false、三相机满视口、黑底相机关闭
            stage.ScreenFit = false;
            bool barsOff = stage.ApplyScreenFit(1080, 1920);
            Check("headless-apply-returns-false", !barsOff, "bars=" + barsOff);
            Check("headless-cameras-fullrect", allFullRect(),
                string.Join(" | ", Array.ConvertAll(cams, c => c == null ? "null" : c.rect.ToString())));
            Check("headless-clear-camera-off", clear != null && !clear.enabled,
                clear == null ? "missing" : "enabled=" + clear.enabled);

            // 8) ScreenFit=false 时 InsideView 恒 true（黑边点击拦截不生效，无头不拦截）
            Check("headless-insideview-always-true",
                stage.InsideView(new Vector2(0, 0)) && stage.InsideView(new Vector2(20, 960))
                && stage.InsideView(new Vector2(1079, 1919)) && stage.InsideView(new Vector2(9999, 9999)),
                "四角/屏外点都视为画面内");

            // ---- 分屏尺寸连续变化：ViewportPixels 同步 + aspect 恒定 ------------
            stage.ScreenFit = true;
            // 9) 竖分屏 360×1600：rect=(0,0.25,1,0.5)，像素=(0,400,360,800)，三相机 aspect=0.45
            stage.ApplyScreenFit(360, 1600);
            var vp1 = stage.ViewportPixels;
            Check("split-step1-viewportpixels",
                Near(vp1.x, 0f) && Near(vp1.y, 400f) && Near(vp1.width, 360f) && Near(vp1.height, 800f),
                vp1.ToString());
            Check("split-step1-aspect-pinned", allAspectPinned(),
                string.Join(" | ", Array.ConvertAll(cams, c => c == null ? "null" : c.aspect.ToString("F4"))));
            Check("split-step1-viewport-normalized",
                Near(stage.Viewport.x, 0f) && Near(stage.Viewport.y, 0.25f)
                && Near(stage.Viewport.width, 1f) && Near(stage.Viewport.height, 0.5f),
                stage.Viewport.ToString());

            // 10) 再切 720×1600（恰好 20:9）→ 满屏：ViewportPixels 同步成 (0,0,720,1600)
            stage.ApplyScreenFit(720, 1600);
            var vp2 = stage.ViewportPixels;
            Check("split-step2-viewportpixels-synced",
                Near(vp2.x, 0f) && Near(vp2.y, 0f) && Near(vp2.width, 720f) && Near(vp2.height, 1600f)
                && !RectEq(vp1, vp2),
                "step1=" + vp1 + " step2=" + vp2);
            Check("split-step2-aspect-still-pinned", allAspectPinned(),
                string.Join(" | ", Array.ConvertAll(cams, c => c == null ? "null" : c.aspect.ToString("F4"))));

            // ---- InsideView：黑边拦截（ScreenFit=true）-------------------------
            // 1080×1920 → 左右各 10% 黑边，画面区像素约 (108,0,864,1920)。
            // 注意 r.x*screenW 是 float32（实测 108.0000229），别拿硬编码整数 108 去撞
            // Rect.Contains 的 x>=xMin 边界：那测的是浮点精度、不是 InsideView 语义。
            // 内缩 2px 取「画面区左下内侧点」，才是真正要断言的「画面区内」。
            stage.ApplyScreenFit(1080, 1920);
            var vpPic = stage.ViewportPixels;
            var innerLowLeft = new Vector2(vpPic.xMin + 2f, vpPic.yMin + 2f);
            Check("fit-insideview-in-picture",
                stage.InsideView(new Vector2(540, 960)) && stage.InsideView(innerLowLeft),
                "画面区中心 / 画面区左下内侧点 " + innerLowLeft);
            Check("fit-insideview-in-blackbar",
                !stage.InsideView(new Vector2(20, 960)) && !stage.InsideView(new Vector2(1060, 960)),
                "左黑边 x=20 / 右黑边 x=1060");

            // 12) 极端窗口像素口径兜底：极窄 1×1 也不产生 <=0 的 ViewportPixels 宽高
            stage.ApplyScreenFit(1, 1);
            var vpTiny = stage.ViewportPixels;
            Check("fit-tiny-window-no-zero-pixels",
                vpTiny.width >= 1f && vpTiny.height >= 1f && allAspectPinned(),
                "1x1 -> " + vpTiny + " aspect=" + (stage.uiCamera != null ? stage.uiCamera.aspect.ToString("F4") : "null"));

            if (fails.Count == 0) result["result"] = "PASS";
            else { result["result"] = "FAIL"; result["fails"] = fails; }
            result["passed"] = passed;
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
            // edit-mode 无帧尾：立即销毁本冒烟创建的 CgStage 对象（与 CgCacheSmoke 同款），
            // 不影响并行任务在场景里的对象。
            if (stage != null)
            {
                if (stage.UiRoot != null) UnityEngine.Object.DestroyImmediate(stage.UiRoot.gameObject);
                if (stage.worldRoot != null) UnityEngine.Object.DestroyImmediate(stage.worldRoot.gameObject);
                if (stage.bgCamera != null) UnityEngine.Object.DestroyImmediate(stage.bgCamera.gameObject);
                if (stage.cgCamera != null) UnityEngine.Object.DestroyImmediate(stage.cgCamera.gameObject);
                if (stage.uiCamera != null) UnityEngine.Object.DestroyImmediate(stage.uiCamera.gameObject);
                var cf = typeof(CgStage).GetField("clearCamera", BindingFlags.NonPublic | BindingFlags.Instance);
                var cc = cf != null ? cf.GetValue(stage) as Camera : null;
                if (cc != null) UnityEngine.Object.DestroyImmediate(cc.gameObject);
            }
        }

        string outPath = "D:/Unity/exp/out/screen_fit_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[screenfit-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} pass={passed} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }
}
