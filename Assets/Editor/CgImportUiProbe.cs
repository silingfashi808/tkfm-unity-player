// 一次性探针：把「导入/更新」页按设备尺寸（720×1600 画布口径）合成成 PNG，供版式核对。
// 用法：Unity.exe -batchmode -projectPath <p> -executeMethod CgImportUiProbe.Run -logFile out/import_ui.log -quit
// 产物：D:/Unity/exp/out/import_ui/
//   import_intro.png      引导页（2026-12-06 通俗化文案）
//   import_progress.png   进度页（阶段标题 + 状态行，按钮已藏）
//   import_done.png       设置页成功结果页 =「完成并重启」（2026-12-06）
//   import_fail.png       设置页失败结果页 =「重试 / 返回」（2026-12-06 新增）
//   import_boot_done.png  首次启动成功页 =「完成 / 正在继续启动…」（continueBoot 形态，2026-12-06 新增）
// 说明：AndroidImportUi 是 ScreenSpaceOverlay 画布，相机渲不到 —— 这里临时切
// ScreenSpaceCamera 挂到专用相机，按 720×1600 的 RT 出图（CgCharaShot.Capture 同款手法）。
// 按钮文案/次按钮显隐按真实流程 WaitForIntro/WaitForChoice 的口径摆好再拍（旧版一律写
// 「选择数据包」且藏次按钮，结果页出图与现实不符）。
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

    // 成功结果页文案（与 CgUpdateImportFlow.FinishPage 的最终上屏口径一致：
    // 无内部路径、「请重启播放器后生效」已换成「点击后将自动重启并生效」）
    const string SuccessText = "数据包更新完成\n\n"
        + "新增 72 · 替换 58 · 保留 1772\n"
        + "216 角色 / 632 CG / 313 spine 分类 · 2301 剧本\n\n"
        + "点击后将自动重启并生效";

    const string FailText = "导入失败\n\n"
        + "所选文件不是 zip 数据包（请选 .zip 文件）"
        + CgUpdateImportFlow.FailureAdvice;

    public static void Run()
    {
        Directory.CreateDirectory(OutDir);

        // 引导页（设置页入口：zip / 文件夹二选一）
        Show(CgUpdateImportFlow.IntroText, "选择 zip 数据包", "选择文件夹", null, false,
             "import_intro.png");

        // 进度页（真实流程：RunWorker/RunPipeline 先 BeginProgress 收掉引导页正文，
        // 再 SetBusy(true) 藏按钮 + SetStatus 刷新状态行 —— 见 CgUpdateImportFlow.RunWorker）
        AndroidImportUi.BeginProgress("正在更新数据");
        Show(null, "选择 zip 数据包", null,
             "正在更新数据\n\n已落地 72 / 200（新增） · 替换 58\n\n[update] cb spine 扫描 128/313",
             true, "import_progress.png");

        // 设置页成功结果页 =「完成并重启」
        Show(SuccessText, "完成并重启", null, null, false, "import_done.png");

        // 设置页失败结果页 =「重试 / 返回」
        Show(FailText, "重试", "返回", null, false, "import_fail.png");

        // 首次启动成功页（continueBoot）：仍是「完成」+ 正在继续启动，不重启
        Show("数据包更新完成\n\n新增 72 · 替换 58 · 保留 1772\n"
             + "216 角色 / 632 CG / 313 spine 分类 · 2301 剧本\n\n正在继续启动…",
             "完成", null, null, false, "import_boot_done.png");

        AndroidImportUi.Hide();
        Debug.Log("[import-ui] done -> " + OutDir);
        EditorApplication.Exit(0);
    }

    /// <summary>按真实页面的按钮口径摆好再出图：message=null 时保留当前正文（进度页已 BeginProgress）。</summary>
    static void Show(string message, string primaryText, string secondaryText, string status,
                     bool busy, string file)
    {
        if (message != null) AndroidImportUi.SetMessage(message);
        if (status == null) AndroidImportUi.ClearStatus();
        else AndroidImportUi.SetStatus(status);

        AndroidImportUi.SetBusy(false);          // 先放回按钮，才能设置文案/次按钮
        SetLabel("Primary", primaryText);
        SetSecondary(secondaryText != null);
        if (secondaryText != null) SetLabel("Secondary", secondaryText);
        AndroidImportUi.LayoutButtonsForTest(secondaryText != null);   // 否则两个按钮叠在正中

        Shot(file, busy);
    }

    static void Shot(string file, bool busy)
    {
        var canvasGo = GameObject.Find("TkfmImportUi");
        if (canvasGo == null) { Debug.LogError("[import-ui] 找不到 TkfmImportUi"); return; }
        var canvas = canvasGo.GetComponent<Canvas>();

        AndroidImportUi.SetBusy(busy);            // 进度页藏按钮（放在出图前，版式与现实一致）
        AndroidImportUi.ApplyScaleForTest(W, H);  // 按 RT 口径重算设计缩放
        Canvas.ForceUpdateCanvases();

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

    static void SetSecondary(bool on)
    {
        var b = GameObject.Find("TkfmImportUi")?.transform.Find("Design/Card/Secondary");
        if (b != null) b.gameObject.SetActive(on);
    }
}
