// 一次性取证（batchmode 版）：edit-mode 构建 CG 图鉴，手动相机把 UI 画进 RenderTexture 抓帧，
// 同时数值 dump 角色条卡片/图区的 RectTransform —— 量角色缩略图的实际渲染尺寸与取景。
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod CgGalleryShot.Run -logFile out/gallery_shot.log
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgGalleryShot
{
    const int W = 720, H = 1600;
    const string OutPath = "D:/Unity/exp/out/gallery_shot.png";
    const string PopupOutPath = "D:/Unity/exp/out/gallery_shot_popup.png";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        try
        {
            var session = new CgHeadlessSession { ScriptId = "10093", Lang = "sc", PausedStart = true, Speed = 8f };
            session.Run();

            var go = new GameObject("CgGalleryShot");
            var gallery = go.AddComponent<CgGallery>();
            gallery.Initialize(null, session.Data, session.Runner, CgPlayerBootstrap.LoadUiFont());
            gallery.Open();
            gallery.SelectCharacter(10025);   // 偶像伊布力斯：原生槽位 {1,3}，验证 h2 空位占位卡

            // ---- 数值 dump：canvas / 条带卡片 / 图区
            var canvasField = typeof(CgGallery).GetField("canvasGo", BindingFlags.NonPublic | BindingFlags.Instance);
            var canvasGo = (GameObject)canvasField?.GetValue(gallery);
            var canvas = canvasGo != null ? canvasGo.GetComponent<Canvas>() : null;
            Debug.Log($"[gallery-shot] canvas enabled={canvas != null && canvas.enabled} mode={canvas?.renderMode} scaleFactor={canvas?.scaleFactor} rect={(canvasGo ? (RectTransform)canvasGo.transform : null).rect}");

            var stripField = typeof(CgGallery).GetField("stripCards", BindingFlags.NonPublic | BindingFlags.Instance);
            var stripCards = (Dictionary<int, Image>)stripField?.GetValue(gallery);
            int n = 0;
            foreach (var kv in stripCards)
            {
                if (++n > 3) break;
                var card = (RectTransform)kv.Value.transform;
                var pic = card.Find("Pic") as RectTransform;
                var raw = pic != null ? pic.GetComponent<RawImage>() : null;
                Debug.Log($"[gallery-shot] card {kv.Key}: rect={card.rect} anchored={card.anchoredPosition} " +
                          $"pic={(pic != null ? pic.rect.ToString() : "null")} " +
                          $"tex={raw?.texture?.width}x{raw?.texture?.height} uv={raw?.uvRect}");
            }

            // ---- 渲染：Overlay → ScreenSpaceCamera + 手动相机 → RT
            var camGo = new GameObject("ShotCam", typeof(Camera));
            var cam = camGo.GetComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.orthographic = true;
            cam.cullingMask = ~0;
            var rt = new RenderTexture(W, H, 24);
            cam.targetTexture = rt;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler != null) scaler.enabled = false;     // 批跑下 Screen 尺寸不可靠，直接钉 scaleFactor=1 = 720×1600 1:1
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.scaleFactor = 1f;
            // 画布在设计期是 batchmode 游戏视图宽（2133），网格按它算过 cellW=900；
            // 钉成 720 后必须强制重建（edit-mode 下 CgGallery.Update 不跑，宽度 watcher 失效）
            Canvas.ForceUpdateCanvases();
            gallery.ApplyFilter(0, 0, 0, gallery.Query ?? "");
            Canvas.ForceUpdateCanvases();
            cam.Render();

            RenderTexture.active = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex.Apply();
            File.WriteAllBytes(OutPath, tex.EncodeToPNG());
            Debug.Log($"[gallery-shot] captured {OutPath} {W}x{H}");

            // ---- 第二帧：筛选与搜索弹窗（2026-11-08 合并搜索+筛选后的游戏风格弹窗）
            gallery.OpenFilterPopup();
            Canvas.ForceUpdateCanvases();
            cam.Render();
            RenderTexture.active = rt;
            var tex2 = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex2.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex2.Apply();
            File.WriteAllBytes(PopupOutPath, tex2.EncodeToPNG());
            Debug.Log($"[gallery-shot] captured {PopupOutPath} {W}x{H}");
            gallery.CloseFilterPopup();
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(3);
            return;
        }
        EditorApplication.Exit(0);
    }
}
