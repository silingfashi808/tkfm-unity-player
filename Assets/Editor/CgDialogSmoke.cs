// 对白框 / 已播放剧本 / 自动 / 跳过 —— edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgDialogSmoke.Run -logFile out/dialog_smoke.log
// 覆盖：原版素材与字体、1242 设计基准（换行宽度 + 字号）、说话人解析、
//       ▶ 自动、≡ 已播放剧本（开/关/模态/语音按钮）、SKIP 卸载回图鉴、渲染像素、
//       下拉隐藏（UI_Avg 真值：-200 阈值 / 0.2s 线性位移 / auto+快进不强制显示 /
//       点击恢复不推进 / 剧本边界重置）、SKIP 弹窗 = CanvasSkipMsg 复刻（2026-11-14：
//       入场动画 Recorded (4)/(3) 真值曲线 + 几何/素材/文字真值，12 项），共 79 项。
//       【2026-11-15 任务3】追加 5 项抽离回归：CanvasSkipMsg 已抽成独立可复用组件
//       CgConfirmPopup（供首页退出弹窗共用），验证 CgDialogUi 仍持有实例 + 全部 SkipXxx
//       转发接口不回归（类存在/参数化文案/节点层级/排序层级/确认取消回调各触发一次）。
//       （注：上一版头注释写"57 项"是陈旧口径，实际当时已有 67 条 Check。）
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
            /* CG 模式隐藏对白 UI（真值 ShowCGPic 尾 HideAllActor+HideTalk @0x216E834/0x216E83C）：
             * op16 显示 CG 后 HideTalk 整块隐藏对白框；下一句 op1 ShowDialog→Show 重新显示。
             * 10091 含 op16，跑到某句后应已重显（dialog-visible 已断言）；再验 HideTalk/ShowTalk 往返。 */
            dlg.HideTalk();
            Check("cgtalk-hidden", !dlg.DialogVisible && dlg.SpeakerText.text == "", $"visible={dlg.DialogVisible}");
            dlg.Show();
            Check("cgtalk-reshown", dlg.DialogVisible, dlg.DialogVisible);

            // ============================================================ auto 语音硬门
            /* 真值 UI_Avg.Update @0x2162734–0x21627E4：定时器到点只是"最早可推进"，
             * 还要 !IsVoicePlaying()（mVoiceBox/m3DVoiceBox 的 mIsPlaying/IsLoading）才 DoAvgEvt。
             * 旧实现只靠 max(1400, 语音时长+300) 估算，设备端 bundle 时长恒 0 走 2.0s 兜底，
             * 短句/冷装载会在语音播完前推进并掐掉上一句 —— 这里用测试缝钉住硬门。 */
            for (int i = 0; i < 400 && !runner.awaitingAdvance; i++)
            {
                CgCameraFx.ClockMs += 100;
                runner.Tick(CgCameraFx.ClockMs);
            }
            Check("auto-gate-awaiting", runner.awaitingAdvance, $"awaiting={runner.awaitingAdvance}");
            runner.ToggleAuto();
            audio.ForceVoicePlayingForTest = true;
            for (int i = 0; i < 60; i++) { CgCameraFx.ClockMs += 100; runner.Tick(CgCameraFx.ClockMs); }
            Check("auto-gate-voice-blocks", runner.awaitingAdvance,
                  $"awaiting={runner.awaitingAdvance} auto={runner.autoMode}");
            audio.ForceVoicePlayingForTest = false;
            CgCameraFx.ClockMs += 100;
            runner.Tick(CgCameraFx.ClockMs);
            Check("auto-gate-voice-end-advances", !runner.awaitingAdvance,
                  $"awaiting={runner.awaitingAdvance} pc={runner.pc}");
            runner.ToggleAuto();
            // 回到下一条推进门：后续 modal/log 用例假定 runner 停在门上（原先由首句暂停提供）
            for (int i = 0; i < 400 && !runner.awaitingAdvance; i++)
            {
                CgCameraFx.ClockMs += 100;
                runner.Tick(CgCameraFx.ClockMs);
            }
            Check("auto-gate-restore-awaiting", runner.awaitingAdvance,
                  $"awaiting={runner.awaitingAdvance} pc={runner.pc}");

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
            /* 名字颜色真值 GetNameColor(charID,setClr) @0x216CFB8：
             *   凯萨 charID=1 → (0.51,0.81,0.94)；10034 → (1,0.353,0.678)；10035 → (0.298,0.616,1)；
             *   50009/10009 女孩 → #E5A9D3；其余角色号 → 纯白；setClr!=0 → BGR 自定义色。 */
            Check("name-color-caesar", ColorClose(CgDialogUi.NameColorFor(1),
                  new Color(0.51f, 0.81f, 0.94f)), ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(1)));
            Check("name-color-twin10034", ColorClose(CgDialogUi.NameColorFor(10034),
                  new Color(1f, 0.353f, 0.678f)), ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(10034)));
            Check("name-color-twin10035", ColorClose(CgDialogUi.NameColorFor(10035),
                  new Color(0.298f, 0.616f, 1f)), ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(10035)));
            Check("name-color-girl", ColorClose(CgDialogUi.NameColorFor(50009), CgDialogUi.NameColor)
                  && ColorClose(CgDialogUi.NameColorFor(10009), CgDialogUi.NameColor),
                  ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(50009)));
            Check("name-color-other-white", ColorClose(CgDialogUi.NameColorFor(12345), Color.white),
                  ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(12345)));
            // setClr = BGR：0x0000FF00 的低字节=0x00(r) 次=0xFF(g) 再=0x00(b) → 绿（验证 r 取低字节）
            Check("name-color-custom-bgr", ColorClose(CgDialogUi.NameColorFor(99999, 0x0000FF00),
                  new Color(0f, 1f, 0f)), ColorUtility.ToHtmlStringRGB(CgDialogUi.NameColorFor(99999, 0x0000FF00)));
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

            /* ======================================================== 说话人名富文本（2026-12-19）
             * CharacterStr 有 22 条名字自带 <color=...>（tc/sc，如 "<color=#E1A8D5>娜娜猫</color>"）
             * 与 jp 13008 的 <size=48>。真值 prefab UI_Avg/CanvasTextBack/TextName 与
             * CanvasLog/Viewport/Content/TextObj/TextName 的 m_FontData.m_RichText=1（uis.bundle
             * typetree）—— 游戏 UILabel(UnityEngine.UI.Text) 开着富文本；播放器 NewText 统一
             * supportRichText=false，把标签原样画成 "<color=#E1A8D5>娜娜猫</color>"。
             * 用真实名表里的绿色局部标签名 59636 渲染：绿色像素 > 0 才证明 <color> 被解析。 */
            string taggedName = data.GetCharName(59636);
            Check("speaker-richtext-enabled", dlg.SpeakerText.supportRichText, dlg.SpeakerText.supportRichText);
            Check("speaker-tag-data", taggedName.Contains("<color="), taggedName);
            dlg.SetSpeaker(taggedName);
            dlg.SetBody("");
            Canvas.ForceUpdateCanvases();
            var withTag = RenderUi(stage, W, H, "name_richtext", out _);
            int greenName = CountColor(withTag, W, H, 0.05f, 0.45f, 0.14f, 0.24f,
                                       (r, g, b) => g > 150 && r < 110 && b < 110);
            Check("name-richtext-parsed-color", greenName > 40, $"green={greenName} name={taggedName}");
            dlg.SetSpeaker("艾可");
            dlg.SetBody("“呜哇～这个地方真的不管怎么走都是冰天雪地耶。”");
            Canvas.ForceUpdateCanvases();

            /* ======================================================== 下拉隐藏对白框
             * 真值：OnGestureDragStart @0x2172C78 / OnGestureDragging @0x2172C9C（阈值 -200 屏幕像素）、
             * TweenCloseTalk @0x216DF54（targetY = oriY - sizeDelta.y - 100，0.2s Ease.Linear）、
             * TweenCloseTalkEnd @0x216E07C、TweenOpenTalk @0x216E088、NextStepClick @0x21714AC。
             * 自动/快进走 DoAvgEvt，不经过 NextStepClick ⇒ 隐藏态不被强制重新显示。 */
            float oriY = dlg.TalkOriY;
            float hiddenY = oriY - 800f - CgDialogUi.TalkHideOffset;   // CanvasTextBack 高 800
            Check("talk-hide-initial", !dlg.TalkHiddenByGesture && !dlg.TalkTweening
                  && dlg.ButtonsActive && Mathf.Abs(dlg.TalkPanelY - oriY) < 0.01f,
                  $"closed={dlg.TalkHiddenByGesture} tween={dlg.TalkTweening} y={dlg.TalkPanelY:F1}");

            dlg.BeginGestureDrag();
            Check("gesture-start-resets", dlg.DragDelta == 0f && dlg.DragEnabled,
                  $"delta={dlg.DragDelta} draggable={dlg.DragEnabled}");
            bool fired199 = dlg.GestureDrag(-199f);
            Check("drag-199-no-close", !fired199 && !dlg.TalkHiddenByGesture
                  && Mathf.Abs(dlg.DragDelta + 199f) < 0.01f,
                  $"fired={fired199} delta={dlg.DragDelta} y={dlg.TalkPanelY:F1}");
            bool fired201 = dlg.GestureDrag(-2f);
            Check("drag-201-closes", fired201 && dlg.TalkTweening && !dlg.TalkHiddenByGesture
                  && !dlg.DragEnabled && !dlg.ButtonsActive,
                  $"fired={fired201} tween={dlg.TalkTweening} draggable={dlg.DragEnabled}");

            dlg.StepTalkTweenForTest(0.1f);
            float midY = dlg.TalkPanelY;
            Check("close-tween-linear-mid", Mathf.Abs(midY - Mathf.Lerp(oriY, hiddenY, 0.5f)) < 1f,
                  $"mid={midY:F1} expect={Mathf.Lerp(oriY, hiddenY, 0.5f):F1}");
            dlg.StepTalkTweenForTest(0.1f);
            Check("close-tween-end", !dlg.TalkTweening && dlg.TalkHiddenByGesture
                  && Mathf.Abs(dlg.TalkPanelY - hiddenY) < 0.01f && !dlg.ButtonsActive,
                  $"closed={dlg.TalkHiddenByGesture} y={dlg.TalkPanelY:F1} expect={hiddenY:F1}");
            Check("drag-locked-after-close", !dlg.GestureDrag(-500f)
                  && Mathf.Abs(dlg.DragDelta + 201f) < 0.01f,
                  $"delta={dlg.DragDelta} (应停在 -201)");

            // 每句台词的 Show() / 自动播放 / 快进都不把对白框拉回来，文本与音画照常
            dlg.Show();
            dlg.SetBody("隐藏状态下仍然在更新的台词");
            int genBeforeHide = audio.Generation;
            runner.ToggleAuto();
            runner.SetFastForward(true);
            Check("auto-ff-keep-hidden", dlg.TalkHiddenByGesture && !dlg.TalkTweening
                  && Mathf.Abs(dlg.TalkPanelY - hiddenY) < 0.01f
                  && dlg.DialogVisible && !dlg.ButtonsActive,
                  $"closed={dlg.TalkHiddenByGesture} y={dlg.TalkPanelY:F1} auto={runner.autoMode} ff={runner.fastForward}");
            Check("hidden-text-still-updates", dlg.BodyText.text == "隐藏状态下仍然在更新的台词",
                  dlg.BodyText.text);
            Check("hidden-does-not-touch-audio", audio.Generation == genBeforeHide,
                  $"{genBeforeHide} → {audio.Generation}");
            runner.SetFastForward(false);
            runner.ToggleAuto();   // 还原成关闭（FF 会还原它进入前的 auto 态）

            // 点击：只补间展开，绝不推进剧情（Bootstrap 收到 true 后直接 return）
            int pcBeforeRestore = runner.pc;
            bool restored = dlg.RestoreTalkByClick();
            Check("click-restores-not-advance", restored && !dlg.TalkHiddenByGesture
                  && dlg.TalkTweening && runner.pc == pcBeforeRestore,
                  $"restored={restored} tween={dlg.TalkTweening} pc {pcBeforeRestore}→{runner.pc}");
            dlg.StepTalkTweenForTest(CgDialogUi.TalkTweenSecs);
            Check("open-tween-end", !dlg.TalkTweening && dlg.ButtonsActive
                  && Mathf.Abs(dlg.TalkPanelY - oriY) < 0.01f,
                  $"y={dlg.TalkPanelY:F1} buttons={dlg.ButtonsActive}");
            dlg.SetBody("“呜哇～这个地方真的不管怎么走都是冰天雪地耶。”");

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
            /* 句间距真值：每块占一页固定 LOG_OBJ_Y_SIZE=450 高（CreateLogObj @0x2170D2C 的
             * InfiniteScrollCtrl.Init(0x1C2,1)）。断言内容高度 = 句数×450，且块高 450。
             * 旧实现按 preferredHeight+64 紧贴堆叠，此处会失败（内容高度远小于 句数×450）。 */
            int rows2 = dlg.LogRowCount;
            float contentH = dlg.LogContentRect != null ? dlg.LogContentRect.sizeDelta.y : -1f;
            Check("log-row-pitch-450", rows2 > 0 && Mathf.Abs(contentH - rows2 * 450f) < 1f,
                  $"rows={rows2} contentH={contentH:F1} expect={rows2 * 450f}");
            float firstRowH = dlg.LogContentRect != null && dlg.LogContentRect.childCount > 0
                ? ((RectTransform)dlg.LogContentRect.GetChild(0)).sizeDelta.y : -1f;
            Check("log-entry-height-450", Mathf.Abs(firstRowH - 450f) < 1f, firstRowH);
            // 已播放剧本名字同源富文本（CanvasLog/.../TextObj/TextName m_RichText=1）
            bool logNameRich = false;
            if (dlg.LogContentRect != null)
                foreach (Transform entry in dlg.LogContentRect)
                {
                    var ntr = entry.Find("Name");
                    var ntxt = ntr != null ? ntr.GetComponent<Text>() : null;
                    if (ntxt != null && ntxt.supportRichText) logNameRich = true;
                }
            Check("log-name-richtext", logNameRich, logNameRich);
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

            // ============================================================ SKIP 确认弹窗（F2）
            int genBefore = audio.Generation;
            dlg.SkipClickForTest();
            Check("skip-confirm-opens", dlg.SkipConfirmVisible && skipCalls == 0,
                  $"confirm={dlg.SkipConfirmVisible} calls={skipCalls}");
            Check("skip-freezes-runner", runner.Frozen && Mathf.Approximately(Time.timeScale, 0f),
                  $"frozen={runner.Frozen} timeScale={Time.timeScale}");
            dlg.SkipClickForTest();       // 去重：重复点击不叠弹窗
            Check("skip-confirm-dedup", dlg.SkipConfirmVisible && skipCalls == 0, skipCalls);

            /* ======================================================== CanvasSkipMsg 入场动画
             * 真值：PlayableDirector UI_Avg/CanvasSkipMsg/Timeline/In 绑定共享 timeline UI_AVG_In 的
             * AnimationTrack "Mask"/"Backgrount" → clip "Recorded (4)"/"(3)"（uis.bundle m_SceneBindings，
             * 流式关键帧按 AssetStudio StreamedCurveKey 的三次多项式系数口径重建）：
             * 暗幕 alpha 0→0.502 smoothstep 淡入(0.25s)、面板 scaleY 0→1.2(0.2s 过冲)→1.0(0.4s 收尾)。
             * 运行时用 unscaledDeltaTime（Runner.Frozen 置 timeScale=0，见 CgDialogUi.StepSkipAnim 注释）；
             * edit-mode 无 PlayerLoop，这里用 StepSkipAnimForTest 显式推进，风格同下拉隐藏 14 项。 */
            Check("skip-anim-initial", Mathf.Abs(dlg.SkipMaskAlpha) < 1e-3f
                  && Mathf.Abs(dlg.SkipPanelScaleY) < 1e-3f && dlg.SkipAnimPlaying && dlg.SkipAnimTime == 0f,
                  $"a={dlg.SkipMaskAlpha:F3} sy={dlg.SkipPanelScaleY:F3}");
            float animT0 = dlg.SkipAnimTime;
            dlg.SkipClickForTest();       // 去重门不重置入场动画（对齐 SkipAvgClick 的 mIsLock）
            Check("skip-anim-not-reset", dlg.SkipAnimTime == animT0 && dlg.SkipAnimPlaying, dlg.SkipAnimTime);
            dlg.StepSkipAnimForTest(0.125f);
            Check("skip-anim-mask-mid", dlg.SkipMaskAlpha > 0.2f && dlg.SkipMaskAlpha < 0.3f
                  && dlg.SkipPanelScaleY > 0.85f && dlg.SkipPanelScaleY < 1.0f,
                  $"a={dlg.SkipMaskAlpha:F3} sy={dlg.SkipPanelScaleY:F3}");
            dlg.StepSkipAnimForTest(0.075f);   // t=0.2：面板过冲峰值 1.2
            Check("skip-anim-panel-peak", Mathf.Abs(dlg.SkipPanelScaleY - 1.2f) < 0.02f
                  && dlg.SkipMaskAlpha > 0.42f && dlg.SkipMaskAlpha < 0.48f,
                  $"sy={dlg.SkipPanelScaleY:F3} a={dlg.SkipMaskAlpha:F3}");
            dlg.StepSkipAnimForTest(0.05f);    // t=0.25：暗幕到位、面板回落中
            Check("skip-anim-mask-end", Mathf.Abs(dlg.SkipMaskAlpha - 0.5019608f) < 0.003f
                  && dlg.SkipPanelScaleY > 1.1f && dlg.SkipPanelScaleY < 1.2f,
                  $"a={dlg.SkipMaskAlpha:F4} sy={dlg.SkipPanelScaleY:F3}");
            dlg.StepSkipAnimForTest(0.15f);    // t=0.4：动画收尾，停在序列化静息值
            Check("skip-anim-settled", Mathf.Abs(dlg.SkipPanelScaleY - 1f) < 0.01f
                  && Mathf.Abs(dlg.SkipMaskAlpha - 0.5019608f) < 0.003f
                  && !dlg.SkipAnimPlaying && dlg.SkipMaskBlocksRay,
                  $"sy={dlg.SkipPanelScaleY:F3} a={dlg.SkipMaskAlpha:F4} ray={dlg.SkipMaskBlocksRay}");

            /* 弹窗几何与素材真值：Background 横拉 × 800 高、按钮 416×108 @(∓275,126)、
             * 取消/确定 = UIbtn_005/006（与设置弹窗底键同素材）、文字色 #4D4785/#4F4C72/#303030。 */
            var panelRt = dlg.SkipPanelRect;
            Check("skip-panel-geometry", panelRt != null
                  && Mathf.Abs(panelRt.sizeDelta.y - 800f) < 0.5f
                  && panelRt.anchorMin == new Vector2(0f, 0.5f) && panelRt.anchorMax == new Vector2(1f, 0.5f),
                  panelRt != null ? panelRt.sizeDelta.ToString() : "null");
            var closeRt = panelRt != null ? panelRt.Find("BtnClose") as RectTransform : null;
            var okRt = panelRt != null ? panelRt.Find("BtnOk") as RectTransform : null;
            Check("skip-btn-geometry", closeRt != null && okRt != null
                  && Mathf.Abs(closeRt.sizeDelta.x - 416f) < 0.5f && Mathf.Abs(closeRt.sizeDelta.y - 108f) < 0.5f
                  && Mathf.Abs(closeRt.anchoredPosition.x + 275f) < 0.5f
                  && Mathf.Abs(closeRt.anchoredPosition.y - 126f) < 0.5f
                  && Mathf.Abs(okRt.anchoredPosition.x - 275f) < 0.5f
                  && Mathf.Abs(okRt.anchoredPosition.y - 126f) < 0.5f,
                  $"close={closeRt?.anchoredPosition} ok={okRt?.anchoredPosition}");
            Check("skip-btn-sprites", dlg.SkipCloseSprite != null && dlg.SkipCloseSprite.name == "ui_btn_cancel.png"
                  && dlg.SkipOkSprite != null && dlg.SkipOkSprite.name == "ui_btn_apply.png",
                  $"{(dlg.SkipCloseSprite != null ? dlg.SkipCloseSprite.name : "null")} / " +
                  $"{(dlg.SkipOkSprite != null ? dlg.SkipOkSprite.name : "null")}");
            var titleT = dlg.SkipTitleText;
            Check("skip-title-truth", titleT != null && titleT.fontSize == 60
                  && ColorUtility.ToHtmlStringRGB(titleT.color) == "4D4785" && titleT.text == "",
                  // 2026-11-14：prefab 原文 '確認@11001@' 是开发期残留，实际游戏运行时标题不显示
                  //（编辑器实测照翻"确认"会多出一行大字）→ 节点保留、文本置空
                  titleT != null
                      ? $"(空){titleT.fontSize} {ColorUtility.ToHtmlStringRGB(titleT.color)}"
                      : "null");
            var bodyT = dlg.SkipBodyText;
            Check("skip-body-truth", bodyT != null && bodyT.fontSize == 48
                  && ColorUtility.ToHtmlStringRGB(bodyT.color) == "4F4C72"
                  && Mathf.Abs(bodyT.lineSpacing - 1.35f) < 0.01f && bodyT.text == "要跳过本段剧情吗？",
                  bodyT != null ? $"{bodyT.text} {bodyT.fontSize}" : "null");
            var closeTxt = closeRt != null ? closeRt.Find("Text")?.GetComponent<Text>() : null;
            var okTxt = okRt != null ? okRt.Find("Text")?.GetComponent<Text>() : null;
            Check("skip-btn-text-truth", closeTxt != null && okTxt != null
                  && closeTxt.fontSize == 48 && okTxt.fontSize == 48
                  && ColorUtility.ToHtmlStringRGB(closeTxt.color) == "303030"
                  && ColorUtility.ToHtmlStringRGB(okTxt.color) == "303030"
                  && closeTxt.text == "取消" && okTxt.text == "确定",
                  $"{(closeTxt != null ? closeTxt.text : "null")}/{(okTxt != null ? okTxt.text : "null")}");

            dlg.CancelSkipConfirmForTest();
            Check("skip-cancel-restores", !dlg.SkipConfirmVisible && !runner.Frozen
                  && skipCalls == 0 && Mathf.Approximately(Time.timeScale, 1f),
                  $"confirm={dlg.SkipConfirmVisible} frozen={runner.Frozen} ts={Time.timeScale}");

            dlg.SkipClickForTest();
            dlg.ConfirmSkipForTest();     // 只有确认才 AbortScript / OnSkip
            Check("skip-handler-called", skipCalls == 1, skipCalls);
            Check("skip-stops-runner", !runner.running && runner.EndKind == "skipped",
                  $"running={runner.running} end={runner.EndKind}");
            Check("skip-unloads-page", stage.Page == null, stage.Page == null ? "null" : stage.Page.Meta.key);
            Check("skip-unloads-actors", runner.actors.list.Count == 0, runner.actors.list.Count);
            Check("skip-unloads-particles", runner.particles.list.Count == 0, runner.particles.list.Count);
            Check("skip-stops-audio", audio.Generation > genBefore, $"{genBefore} → {audio.Generation}");
            Check("skip-hides-dialog", !dlg.DialogVisible && !dlg.LogVisible, dlg.DialogVisible);
            Check("skip-clears-cmds", runner.cmds.Count == 0, runner.cmds.Count);

            /* F1：终态通知一次性消费 + 回图鉴清场（PNG 缓存清空、AssetBundle 缓存保留）。 */
            bool consumed = runner.TryConsumeScriptEnd(out var endKind);
            Check("end-notify-once", consumed && endKind == "skipped",
                  $"consumed={consumed} kind={endKind}");
            Check("end-notify-consumed", !runner.TryConsumeScriptEnd(out _), "second consume");
            int bundlesBefore = CgStage.SharedBundles.Count;
            runner.ReleaseForGallery();
            Check("release-clears-png", stage.PngCacheCount == 0 && stage.Page == null
                  && !runner.IsPlaybackActive,
                  $"png={stage.PngCacheCount} page={(stage.Page == null ? "null" : stage.Page.Meta.key)}");
            Check("release-keeps-bundles", CgStage.SharedBundles.Count >= bundlesBefore,
                  $"{bundlesBefore} → {CgStage.SharedBundles.Count}");

            /* 剧本边界（OnShow(true) @0x2174FD8 / 0x2175078）：SKIP 会 Hide()，
             * 再起一条剧本必须清掉隐藏态、按钮组恢复、对白框拉回原位。
             * 放在最后测，避免重起播扰动前面的推进/日志/SKIP 断言。 */
            dlg.Show();
            dlg.BeginGestureDrag();
            dlg.GestureDrag(CgDialogUi.TalkCloseDragValue - 1f);
            dlg.StepTalkTweenForTest(CgDialogUi.TalkTweenSecs);
            Check("reclose-before-restart", dlg.TalkHiddenByGesture, dlg.TalkHiddenByGesture);
            runner.StartScript("10091", true);
            Check("script-start-resets-hidden", !dlg.TalkHiddenByGesture && !dlg.TalkTweening
                  && dlg.ButtonsActive && Mathf.Abs(dlg.TalkPanelY - oriY) < 0.01f,
                  $"closed={dlg.TalkHiddenByGesture} y={dlg.TalkPanelY:F1} buttons={dlg.ButtonsActive}");

            /* F1：自然耗尽也必须登记终态（不再依赖手动操作/Finished 兜底），且通知可一次性消费。 */
            int endGuard = 0;
            while (runner.EndKind == null && endGuard++ < 60000)
            {
                CgCameraFx.ClockMs += 100;
                /* A8：CanNextClick 看 fx.AnyEffectBusy，而 fx 的补间由 CgEffects.Tick 推进
                 * （Bootstrap.Update / Headless Frame 每帧调）。本循环只有 runner.Tick，
                 * 不补 fx.Tick 的话任何未完成的淡入淡出都会永久挡住点击门。 */
                fx.Tick(CgCameraFx.ClockMs, 0.1f);
                runner.Tick(CgCameraFx.ClockMs);
                if (runner.awaitingAdvance) runner.Advance();
            }
            Check("end-success-kind", (runner.EndKind == "natural" || runner.EndKind == "fade-do-stop")
                  && !runner.running,
                  $"end={runner.EndKind} running={runner.running} guard={endGuard} pc={runner.pc}/{runner.cmds.Count}");
            bool naturalConsumed = runner.TryConsumeScriptEnd(out var naturalKind);
            Check("end-success-notify-once", naturalConsumed
                  && (naturalKind == "natural" || naturalKind == "fade-do-stop"),
                  $"consumed={naturalConsumed} kind={naturalKind}");

            /* ======================================================== 任务3 抽离回归（追加，不改动上面 79 项）
             * SKIP 确认弹窗已抽成独立可复用组件 CgConfirmPopup，CgDialogUi 持有实例并保留全部
             * SkipXxx 转发接口。这里复用已在手、剧本已跑到 natural 的同一个 dlg 做静态断言
             * （不新建 runner/剧本，避免同一舞台重复建 UI 扰动前面的状态）：类存在、被持有、
             * 参数化文案生效、节点层级仍能被 Find 找到、排序层级不变；再单建一个探针弹窗验证
             * 确认/取消回调各触发一次。 */
            Check("extract-popup-held", dlg != null && dlg.SkipPopup != null
                  && dlg.SkipPopup.GetType().Name == "CgConfirmPopup",
                  dlg != null && dlg.SkipPopup != null ? dlg.SkipPopup.GetType().Name : "null");
            Check("extract-body-param", dlg != null && dlg.SkipBodyText != null
                  && dlg.SkipBodyText.text == CgConfirmPopup.DefaultSkipBody
                  && dlg.SkipBodyText.text == "要跳过本段剧情吗？",
                  dlg != null && dlg.SkipBodyText != null ? dlg.SkipBodyText.text : "null");
            // 层级 CanvasSkipMsg(root) / SkipDesign / {Mask, Background} / Background 下 TitleText/Text/BtnClose/BtnOk
            var dlgRoot = dlg != null && dlg.SkipPopup != null ? dlg.SkipPopup.RootRect : null;
            Check("extract-node-tree", dlg != null && dlg.SkipPanelRect != null
                  && dlg.SkipPanelRect.Find("BtnClose") != null
                  && dlg.SkipPanelRect.Find("BtnOk") != null
                  && dlg.SkipPanelRect.Find("TitleText") != null
                  && dlg.SkipPanelRect.Find("Text") != null
                  && dlgRoot != null
                  && dlgRoot.Find("SkipDesign") != null
                  && dlgRoot.Find("SkipDesign/Mask") != null
                  && dlgRoot.Find("SkipDesign/Background") != null,
                  dlg != null && dlg.SkipPanelRect != null ? "CanvasSkipMsg/Mask/Background 层级完整" : "null");
            Check("extract-sorting-order", dlg != null && dlg.SkipPopup != null
                  && dlg.SkipPopup.SortingOrder == CgConfirmPopup.SkipSortingOrder,
                  dlg != null && dlg.SkipPopup != null ? dlg.SkipPopup.SortingOrder : -1);

            // 回调触发：新建 CgConfirmPopup 实例（素材传 null，只验参数化文案与回调，不看图）。
            var popupHost = new GameObject("CgDialogSmokePopupHost");
            int confirmHits2 = 0, cancelHits2 = 0;
            var probe = CgConfirmPopup.Create(popupHost.transform, uiFont, null, null, null, null,
                "抽离探针", "取消", "确定",
                () => confirmHits2++, () => cancelHits2++, CgConfirmPopup.SkipSortingOrder);
            probe.Show();
            probe.Confirm();
            probe.Cancel();
            probe.Confirm();
            Check("extract-callbacks", confirmHits2 == 2 && cancelHits2 == 1
                  && probe.Visible && probe.BodyString == "抽离探针",
                  $"confirm={confirmHits2} cancel={cancelHits2} body={probe.BodyString}");
            UnityEngine.Object.DestroyImmediate(popupHost);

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
