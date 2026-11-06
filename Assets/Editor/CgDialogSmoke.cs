// 对白框 / 已播放剧本 / 自动 / 跳过 —— edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgDialogSmoke.Run -logFile out/dialog_smoke.log
// 覆盖：原版素材与字体、1242 设计基准（换行宽度 + 字号）、说话人解析、
//       ▶ 自动、≡ 已播放剧本（开/关/模态/语音按钮）、SKIP 卸载回图鉴、渲染像素。
// 退出码 0 = 全过；产物 out/dialog_smoke/dialog_box.png、log_panel.png。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgDialogSmoke
{
    const int W = 720, H = 1600;

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[dialog-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgStage stage = null;
        CgRunner runner = null;
        GameObject host = null;
        try
        {
            var camFx = new CgCameraFx();
            var data = new CgData();
            data.LoadManifest();
            data.LoadText("sc");
            Check("char-names", data.GetCharName(50009).Length > 0, data.GetCharName(50009));

            var uiFont = CgPlayerBootstrap.LoadDialogueFont();
            Check("game-font", uiFont != null && uiFont.name.Contains("NotoSansCJK"), uiFont != null ? uiFont.name : "null");

            stage = new CgStage(data, camFx);
            stage.LogFn = s => Debug.Log("[TKFM] " + s);
            var fx = new CgEffects(stage, camFx, uiFont) { LogFn = s => Debug.Log("[TKFM] " + s) };
            var audio = new CgAudioSys(data, null) { LogFn = s => { }, Enabled = false };
            host = new GameObject("CgDialogSmoke");
            runner = new CgRunner(data, stage, camFx, fx, audio, uiFont) { LogFn = s => { }, Headless = false };
            int skipCalls = 0;
            runner.OnSkip = () => { runner.AbortScript(); skipCalls++; };

            // ============================================================ 起播 → 第一句对白
            runner.StartScript("10091", true);
            var dlg = runner.Dialog;
            Check("dialog-built", dlg != null && !dlg.Headless);
            Check("sprites-from-game",
                  dlg.DialogBackSprite != null && dlg.AutoSprite != null
                  && dlg.SkipSprite != null && dlg.LogSprite != null,
                  string.Join(",", new[]
                  {
                      dlg.DialogBackSprite == null ? "-" : dlg.DialogBackSprite.name,
                      dlg.AutoSprite == null ? "-" : dlg.AutoSprite.name,
                      dlg.SkipSprite == null ? "-" : dlg.SkipSprite.name,
                      dlg.LogSprite == null ? "-" : dlg.LogSprite.name,
                  }));
            Check("three-buttons", dlg.ButtonCount == 3, dlg.ButtonCount);

            int guard = 0;
            while (dlg.LogCount == 0 && guard++ < 4000)
            {
                CgCameraFx.ClockMs += 100;
                runner.Tick(CgCameraFx.ClockMs);
                if (runner.awaitingAdvance) runner.Advance();
            }
            Check("first-line-reached", dlg.LogCount > 0, $"pc={runner.pc} log={dlg.LogCount} guard={guard}");
            Check("speaker-name", runner.currentSpeaker == "艾可", runner.currentSpeaker);
            Check("log-speaker", dlg.LogCount > 0 && dlg.LogEntries[0].speaker == "艾可",
                  dlg.LogCount > 0 ? dlg.LogEntries[0].speaker : "-");
            Check("log-text", dlg.LogCount > 0 && dlg.LogEntries[0].text.Length > 0,
                  dlg.LogCount > 0 ? dlg.LogEntries[0].text : "-");
            Check("dialog-visible", dlg.DialogVisible, dlg.DialogVisible);

            // ============================================================ 版式：1242 设计基准
            // 把舞台画布临时钉成 720x1600（与 CgSettingsSmoke 同法），版式与屏宽解耦、可断言
            var canvas = stage.UiRoot.GetComponent<Canvas>();
            var canvasRt = (RectTransform)stage.UiRoot;
            var scaler = canvasRt.GetComponent<CanvasScaler>();
            var prevMode = canvas.renderMode;
            var prevSize = canvasRt.sizeDelta;
            var prevPos = canvasRt.localPosition;
            var prevScale = canvasRt.localScale;
            bool prevScaler = scaler != null && scaler.enabled;
            if (scaler != null) scaler.enabled = false;
            canvas.renderMode = RenderMode.WorldSpace;
            canvasRt.sizeDelta = new Vector2(W, H);
            canvasRt.localPosition = Vector3.zero;
            canvasRt.localScale = Vector3.one;
            Canvas.ForceUpdateCanvases();
            dlg.RefreshLayoutForTest();
            Canvas.ForceUpdateCanvases();

            float k = W / 1242f;
            Check("design-scale", Mathf.Abs(dlg.DesignScale - k) < 0.01f, $"{dlg.DesignScale:F4} vs {k:F4}");

            var bodyRt = dlg.BodyText.rectTransform;
            Check("body-width-design", Mathf.Abs(bodyRt.sizeDelta.x - 1050f) < 0.5f, bodyRt.sizeDelta.x);
            float bodyPx = 1050f * dlg.DesignScale;
            float rightMarginPx = W / 2f - (-520f + 1050f) * dlg.DesignScale;
            Check("body-right-margin", rightMarginPx > 30f && rightMarginPx < 90f, rightMarginPx);
            Check("body-font-em", Mathf.Abs(dlg.BodyText.fontSize * dlg.DesignScale - 48f * k) < 1.5f,
                  $"{dlg.BodyText.fontSize}×{dlg.DesignScale:F3}");
            Check("body-not-hardcoded-640", bodyPx > 560f, bodyPx);

            // 提前换行的回归：20 个全角字（960 设计单位 < 1050）一行放得下，24 个必须折行
            dlg.BodyText.text = new string('測', 20);
            Canvas.ForceUpdateCanvases();
            int lines20 = dlg.BodyText.cachedTextGenerator.lineCount;
            dlg.BodyText.text = new string('測', 24);
            Canvas.ForceUpdateCanvases();
            int lines24 = dlg.BodyText.cachedTextGenerator.lineCount;
            Check("wrap-width", lines20 == 1 && lines24 == 2, $"20字={lines20}行 24字={lines24}行");

            var nameRt = dlg.SpeakerText.rectTransform;
            Check("name-pos", Mathf.Abs(nameRt.anchoredPosition.x + 520f) < 0.5f
                  && Mathf.Abs(nameRt.anchoredPosition.y - 106f) < 0.5f, nameRt.anchoredPosition.ToString());
            Check("name-color", ColorClose(dlg.SpeakerText.color, new Color(0.898f, 0.663f, 0.827f)),
                  ColorUtility.ToHtmlStringRGB(dlg.SpeakerText.color));
            Check("body-color-white", ColorClose(dlg.BodyText.color, Color.white),
                  ColorUtility.ToHtmlStringRGB(dlg.BodyText.color));
            Check("outline-on-text", dlg.BodyText.GetComponent<Outline>() != null
                  && dlg.SpeakerText.GetComponent<Outline>() != null);

            // ============================================================ 渲染像素（不靠目视）
            dlg.BodyText.text = "“呜哇～这个地方真的不管怎么走都是冰天雪地耶。”";
            dlg.SetSpeaker("艾可");
            Canvas.ForceUpdateCanvases();
            var withDialog = RenderUi(stage, W, H, "dialog_box", out var boxPng);
            dlg.Hide();
            Canvas.ForceUpdateCanvases();
            var without = RenderUi(stage, W, H, "dialog_hidden", out _);
            dlg.Show();
            // 行号 0 = 屏幕底行；对白框在底部 29%（800/1242 屏宽），名字/按钮在 18% 一线、正文在其下
            int diffBottom = CountDiff(withDialog, without, W, H, 0f, 0.40f);
            Check("dialog-paints-bottom", diffBottom > 800, diffBottom);
            int pink = CountColor(withDialog, W, H, 0.05f, 0.40f, 0.15f, 0.23f,
                                  (r, g, b) => r > 170 && g > 110 && g < 200 && b > 150 && b < 230 && r - g > 30);
            Check("name-pink-pixels", pink > 60, pink);
            int white = CountColor(withDialog, W, H, 0.05f, 0.85f, 0.06f, 0.15f,
                                   (r, g, b) => r > 200 && g > 200 && b > 200);
            Check("body-white-pixels", white > 200, white);
            int btnWhite = CountColor(withDialog, W, H, 0.60f, 0.96f, 0.15f, 0.22f,
                                      (r, g, b) => r > 170 && g > 170 && b > 170);
            Check("button-icons-paint", btnWhite > 120, btnWhite);

            // ============================================================ ▶ 自动
            // 原版 AutoSwitchClick @0x2171378：开关态是同一个 UIbtn_002 三角的**颜色**
            // （开 = 白，关 = GColor.CLR_HALF_WHITE (1,1,1,0.5) 发灰），不换图
            var autoSprite = dlg.AutoSprite;
            Check("auto-off-by-default", ColorClose(dlg.AutoIconColor, CgDialogUi.AutoOffColor)
                  && Mathf.Abs(dlg.AutoIconColor.a - 0.5f) < 1e-4f, dlg.AutoIconColor.ToString());
            dlg.AutoClickForTest();
            Check("auto-on-white-triangle", runner.autoMode && dlg.AutoSprite == autoSprite
                  && Mathf.Abs(dlg.AutoIconColor.a - 1f) < 1e-4f
                  && dlg.AutoIconColor.r > 0.99f && dlg.AutoIconColor.g > 0.99f && dlg.AutoIconColor.b > 0.99f,
                  $"auto={runner.autoMode} sprite={(dlg.AutoSprite == null ? "null" : dlg.AutoSprite.name)} color={dlg.AutoIconColor}");
            dlg.AutoClickForTest();
            Check("auto-off-grey-triangle", !runner.autoMode && dlg.AutoSprite == autoSprite
                  && Mathf.Abs(dlg.AutoIconColor.a - 0.5f) < 1e-4f, dlg.AutoIconColor.ToString());

            // ============================================================ ≡ 已播放剧本
            dlg.AddLog("测试角色", "这是一条用于检查语音按钮的记录。", "se100166");
            dlg.AddLog("", "旁白句没有说话人，也没有语音按钮。", null);
            int before = dlg.LogCount;
            dlg.LogClickForTest();
            Check("log-open", dlg.LogVisible && dlg.LogRowCount == before, $"{dlg.LogVisible} rows={dlg.LogRowCount}");
            Check("log-modal", runner.Modal, runner.Modal);
            Check("log-title", dlg.LogTitle == "已播放剧本", dlg.LogTitle);
            Check("log-count-text", dlg.LogCountText.Contains("句") && dlg.LogCountText.Contains("savg10091"),
                  dlg.LogCountText);
            Check("log-mask-alpha", Mathf.Abs(dlg.LogMaskAlpha - 0.784f) < 1e-3f, dlg.LogMaskAlpha);
            Check("log-voice-button", dlg.LogVoiceButtonCount >= 2, dlg.LogVoiceButtonCount);
            Canvas.ForceUpdateCanvases();
            RenderUi(stage, W, H, "log_panel", out var logPng);
            dlg.CloseLog();
            Check("log-close", !dlg.LogVisible && !runner.Modal, $"{dlg.LogVisible} modal={runner.Modal}");

            // 面板打开期间不推进：停在推进门上，pc 不动
            runner.ToggleAuto();
            int pcBefore = runner.pc;
            dlg.OpenLog();
            for (int i = 0; i < 60; i++) { CgCameraFx.ClockMs += 100; runner.Tick(CgCameraFx.ClockMs); }
            Check("modal-blocks-advance", runner.pc == pcBefore && runner.awaitingAdvance,
                  $"pc {pcBefore}→{runner.pc} awaiting={runner.awaitingAdvance} auto={runner.autoMode}");
            dlg.CloseLog();
            runner.ToggleAuto();

            // ============================================================ SKIP 跳过剧本
            int genBefore = audio.Generation;
            dlg.SkipClickForTest();
            Check("skip-handler-called", skipCalls == 1, skipCalls);
            Check("skip-stops-runner", !runner.running && runner.EndKind == "skipped",
                  $"running={runner.running} end={runner.EndKind}");
            Check("skip-unloads-page", stage.Page == null, stage.Page == null ? "null" : stage.Page.Meta.key);
            Check("skip-unloads-actors", runner.actors.list.Count == 0, runner.actors.list.Count);
            Check("skip-unloads-particles", runner.particles.list.Count == 0, runner.particles.list.Count);
            Check("skip-stops-audio", audio.Generation > genBefore, $"{genBefore} → {audio.Generation}");
            Check("skip-hides-dialog", !dlg.DialogVisible && !dlg.LogVisible, dlg.DialogVisible);
            Check("skip-clears-cmds", runner.cmds.Count == 0, runner.cmds.Count);

            // 恢复画布
            canvas.renderMode = prevMode;
            canvasRt.sizeDelta = prevSize;
            canvasRt.localPosition = prevPos;
            canvasRt.localScale = prevScale;
            if (scaler != null) scaler.enabled = prevScaler;

            if (fails.Count == 0) result["result"] = "PASS";
            else { result["result"] = "FAIL"; result["fails"] = fails; }
            result["png"] = new[] { boxPng, logPng };
            Debug.Log($"[dialog-smoke] png {boxPng} | {logPng}");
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
            if (host != null) UnityEngine.Object.DestroyImmediate(host);
            if (stage != null) UnityEngine.Object.DestroyImmediate(stage.UiRoot.gameObject);
        }

        string outPath = "D:/Unity/exp/out/dialog_smoke/smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[dialog-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }

    static bool ColorClose(Color a, Color b) =>
        Mathf.Abs(a.r - b.r) < 0.02f && Mathf.Abs(a.g - b.g) < 0.02f && Mathf.Abs(a.b - b.b) < 0.02f;

    // 只渲染 UI 相机（黑底），返回像素 + 落一张 PNG 供人工复核。
    // 调用前舞台画布已被钉成 W×H 的 WorldSpace —— 版式与真机屏宽解耦，像素断言才可复现。
    static Color32[] RenderUi(CgStage stage, int w, int h, string tag, out string pngPath)
    {
        var cam = stage.uiCamera;
        var prevTarget = cam.targetTexture;
        var prevClear = cam.clearFlags;
        var prevBg = cam.backgroundColor;
        var prevAspect = cam.aspect;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0, 0, 0, 1);
        cam.aspect = (float)w / h;
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        cam.targetTexture = rt;
        cam.Render();
        var prevActive = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prevActive;
        cam.targetTexture = prevTarget;
        cam.clearFlags = prevClear;
        cam.backgroundColor = prevBg;
        cam.aspect = prevAspect;
        UnityEngine.Object.Destroy(rt);

        string dir = "D:/Unity/exp/out/dialog_smoke";
        Directory.CreateDirectory(dir);
        var px = tex.GetPixels32();
        byte[] png = tex.EncodeToPNG();
        UnityEngine.Object.Destroy(tex);
        pngPath = Path.Combine(dir, tag + ".png");
        File.WriteAllBytes(pngPath, png);
        return px;
    }

    // 行序与 GetPixels32 一致：y=0 是屏幕**底**行，所以 [y0,y1] 读作"离底的比例"
    static int CountDiff(Color32[] a, Color32[] b, int w, int h, float y0, float y1)
    {
        int n = 0;
        int rowLo = (int)(h * y0), rowHi = (int)(h * y1);
        for (int y = rowLo; y < rowHi; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b) n++;
            }
        return n;
    }

    static int CountColor(Color32[] px, int w, int h, float x0, float x1, float y0, float y1,
                          Func<byte, byte, byte, bool> pred)
    {
        int n = 0;
        int colLo = (int)(w * x0), colHi = (int)(w * x1);
        int rowLo = (int)(h * y0), rowHi = (int)(h * y1);
        for (int y = rowLo; y < rowHi; y++)
            for (int x = colLo; x < colHi; x++)
            {
                var p = px[y * w + x];
                if (pred(p.r, p.g, p.b)) n++;
            }
        return n;
    }
}
