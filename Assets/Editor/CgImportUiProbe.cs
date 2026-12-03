// 一次性探针：把「导入/更新」页按设备尺寸（720×1600 画布口径）合成成 PNG，供版式核对。
// 用法：Unity.exe -batchmode -projectPath <p> -executeMethod CgImportUiProbe.Run -logFile out/import_ui.log -quit
// 产物：D:/Unity/exp/out/import_ui/import_intro.png / import_progress.png / import_done.png
// 说明：AndroidImportUi 是 ScreenSpaceOverlay 画布，相机渲不到 —— 这里临时切
// ScreenSpaceCamera 挂到专用相机，按 720×1600 的 RT 出图（CgCharaShot.Capture 同款手法）。
using System;
using System.IO;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgImportUiProbe
{
    const int W = 720, H = 1600;
    const string OutDir = "D:/Unity/exp/out/import_ui";

    public static void Run()
    {
        Directory.CreateDirectory(OutDir);

        // 引导页
        AndroidImportUi.SetMessage(
            "导入 / 更新游戏数据包\n\n"
            + "点击下面按钮，在系统文件选择器里选一个 zip 文件：\n"
            + "· 更新包（bundle/剧本等改动文件）→ 合并进现有数据\n"
            + "· 完整数据包（含 manifest.json 的 playerdata 目录 zip）→ 替换现有数据\n\n"
            + "Esc 取消。");
        AndroidImportUi.ClearStatus();
        Shot("import_intro.png");

        // 进度页（真实流程：RunWorker/RunPipeline 先 BeginProgress 收掉引导页正文，
        // 再 SetBusy(true) 藏按钮 + SetStatus 刷新状态行 —— 见 CgUpdateImportFlow.RunWorker）
        AndroidImportUi.BeginProgress("正在更新数据");
        AndroidImportUi.SetBusy(true);
        AndroidImportUi.SetStatus("正在更新数据\n\n已落地 72 / 200（新增） · 替换 58\n\n[update] cb spine 扫描 128/313");
        Shot("import_progress.png");

        // 结果页（WaitForIntro 内部会 SetBusy(false) 放回按钮）
        AndroidImportUi.SetBusy(false);
        AndroidImportUi.SetMessage("数据包更新完成\n\n"
            + "/data/user/0/com.tkfm.cgplayer/files/playerdata\n\n"
            + "新增 72 · 替换 58 · 保留 1772\n"
            + "216 角色 / 632 CG / 313 spine 分类 · 2301 剧本\n\n"
            + "请重启播放器后生效");
        AndroidImportUi.ClearStatus();
        Shot("import_done.png");

        AndroidImportUi.Hide();
        Debug.Log("[import-ui] done -> " + OutDir);
        EditorApplication.Exit(0);
    }

    static void Shot(string file)
    {
        var canvasGo = GameObject.Find("TkfmImportUi");
        if (canvasGo == null) { Debug.LogError("[import-ui] 找不到 TkfmImportUi"); return; }
        var canvas = canvasGo.GetComponent<Canvas>();

        // 按钮文案（真实流程由 WaitForIntro/WaitForChoice 写；探针直接填，出图才完整）
        SetLabel("Primary", "选择数据包");
        SetLabel("Secondary", "选择 playerdata 文件夹");
        var sec = canvasGo.transform.Find("Design/Card/Secondary");
        if (sec != null) sec.gameObject.SetActive(false);

        var camGo = new GameObject("ImportShotCam");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
        cam.orthographic = true;
        cam.orthographicSize = H / 2f;
        cam.cullingMask = ~0;
        cam.transform.position = new Vector3(0, 0, -50);

        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
        rt.Create();

        var prevMode = canvas.renderMode;
        var prevCam = canvas.worldCamera;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = cam;
        canvas.scaleFactor = 1f;
        AndroidImportUi.ApplyScaleForTest(W, H);     // 按 RT 口径重算设计缩放
        Canvas.ForceUpdateCanvases();

        cam.targetTexture = rt;
        cam.Render();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        cam.targetTexture = null;

        File.WriteAllBytes(Path.Combine(OutDir, file), tex.EncodeToPNG());
        Debug.Log("[import-ui] " + file);

        UnityEngine.Object.DestroyImmediate(tex);
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        canvas.renderMode = prevMode;
        canvas.worldCamera = prevCam;
        UnityEngine.Object.DestroyImmediate(camGo);
        Canvas.ForceUpdateCanvases();
    }

    static void SetLabel(string buttonName, string text)
    {
        var b = GameObject.Find("TkfmImportUi")?.transform.Find("Design/Card/" + buttonName + "/Label");
        var t = b != null ? b.GetComponent<Text>() : null;
        if (t != null) t.text = text;
    }
}
