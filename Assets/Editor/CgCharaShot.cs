// 角色鉴赏渲染诊断（CgCharaShot）：走真实渲染链出图，供人眼比对 + 像素统计自检。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCharaShot.Run -logFile out/chara_shot.log
// 产物：D:/Unity/exp/out/chara_smoke/chara_composite.png（三相机合成：bg 深色底 +
// spine 立绘 + viewer UI）与 chara_shot.json（像素统计）。
//
// 做法：CgHeadlessSession（PausedStart，同 CgCharaViewerSmoke 的装配）+ CgCharaViewerUi
// → SelectIndex(0) → 手工泵 90 帧（SAnim.Update/LateUpdate + Canvas.ForceUpdateCanvases，
// 编辑态无 PlayerLoop 的同款手法，见 CgHeadlessSession.Frame）→ viewer 画布临时从
// Overlay 切 ScreenSpaceCamera（worldCamera=stage.uiCamera，sortingOrder 仍 1050 →
// 与舞台 UiCanvas=0 同相机分层渲染）→ 三相机渲进 720×1600 RT（CgVideoRecorder.Capture
// 同款）→ ReadPixels 出 PNG → 还原画布为 Overlay。
//
// 图片查看禁令（工作区 AGENTS.md §0）：本诊断不人眼看图 —— 输出 PNG 给用户验收，
// 程序侧打印/断言像素统计：spine 显示区（画面左侧 2/3，避开右侧列表 UI）的非背景
// 像素占比与 bbox，判定 spine 是否真的画出来了（背景 = bgCamera 的 #1A1521 深色底）。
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
            viewer.SelectIndex(0);
            Check("selected", viewer.SpineLoaded && viewer.SpineSAnim != null,
                  $"{viewer.SpineLoaded}/{viewer.SpineSAnim != null}");

            // 泵 90 帧：AVG_Idle 推进 1.5s，立绘进入稳定的待机循环姿态
            var sa = viewer.SpineSAnim;
            for (int i = 0; i < 90; i++)
            {
                sa.Update(1f / 60f);
                sa.LateUpdate();
                Canvas.ForceUpdateCanvases();
            }
            Check("pumped-anim", sa.state.GetCurrent(0) != null
                  && sa.state.GetCurrent(0).Animation.Name == "AVG_Idle"
                  && sa.state.GetCurrent(0).TrackTime > 1f,
                  $"{sa.state.GetCurrent(0)?.Animation?.Name} t={sa.state.GetCurrent(0)?.TrackTime:F2}");

            // viewer 画布临时切 ScreenSpaceCamera，让 uiCamera 把 UI 一起渲进 RT
            var canvasGo = viewer.transform.GetComponentInChildren<Canvas>()?.gameObject;
            var canvas = canvasGo != null ? canvasGo.GetComponent<Canvas>() : null;
            var crt = canvasGo != null ? (RectTransform)canvasGo.transform : null;
            Check("canvas-found", canvas != null, canvas != null);

            int w = stage.ViewW, h = stage.ViewH;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            var prevMode = canvas.renderMode;
            var prevCam = canvas.worldCamera;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = stage.uiCamera;
            Canvas.ForceUpdateCanvases();

            stage.bgCamera.targetTexture = rt; stage.bgCamera.Render();
            stage.cgCamera.targetTexture = rt; stage.cgCamera.Render();
            stage.uiCamera.targetTexture = rt; stage.uiCamera.Render();

            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;

            // 还原画布 + 相机
            stage.bgCamera.targetTexture = null;
            stage.cgCamera.targetTexture = null;
            stage.uiCamera.targetTexture = null;
            canvas.renderMode = prevMode;
            canvas.worldCamera = prevCam;
            Canvas.ForceUpdateCanvases();

            // PNG 落盘（人眼验收用）+ 像素统计（程序自检，不人眼看图）
            var shot = "D:/Unity/exp/out/chara_smoke/chara_composite.png";
            Directory.CreateDirectory(Path.GetDirectoryName(shot));
            File.WriteAllBytes(shot, tex.EncodeToPNG());

            // 背景 = bgCamera 的 #1A1521（(0.102,0.082,0.129)×255 ≈ (26,21,33)）。
            // spine 显示区避开右侧列表（ListW=236）与顶栏（TopBarH=104）：
            // ReadPixels 自下而上（y=0 = 屏幕底），顶栏占 y ∈ [h-104, h)、列表占 x ≥ w-236，
            // 所以统计区取 x ∈ [0, w-236)、y ∈ [0, h-104)。
            var px = tex.GetPixels32();
            int spineW = w - 236, spineYMax = h - 104;
            long nonBg = 0, total = 0;
            int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
            var bgC = (Color32)(Color)new Color(0.102f, 0.082f, 0.129f, 1f);
            for (int y = 0; y < spineYMax; y++)
                for (int x = 0; x < spineW; x++)
                {
                    var c = px[y * w + x];
                    total++;
                    if (Math.Abs(c.r - bgC.r) > 12 || Math.Abs(c.g - bgC.g) > 12 || Math.Abs(c.b - bgC.b) > 12)
                    {
                        nonBg++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            float frac = total > 0 ? nonBg / (float)total : 0f;
            result["spineArea"] = new
            {
                areaW = spineW, areaH = spineYMax,
                nonBgFrac = frac,
                bbox = new[] { minX, minY, maxX, maxY },
            };
            Check("spine-painted", frac > 0.02f && frac < 0.60f && maxX >= 0
                  && (maxX - minX) > w * 0.2f && (maxY - minY) > h * 0.2f,
                  $"nonBg={frac:P1} bbox=[{minX},{minY},{maxX},{maxY}]（0 = 空白没画出来；≥60% = 背景没铺上）");
            Debug.Log($"[chara-shot] composite -> {shot}");

            UnityEngine.Object.DestroyImmediate(tex);
            UnityEngine.Object.DestroyImmediate(rt);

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
        }

        string outPath = "D:/Unity/exp/out/chara_shot.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[chara-shot] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
