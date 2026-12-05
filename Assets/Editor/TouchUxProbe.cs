// 2026-12-02 第 N 轮实机反馈的验收探针（#1 破衣演出 / #5 气泡自动消失 / #6 语音台词 / #4 顶部分类）。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TouchUxProbe.Run -logFile out/touch_ux_probe.log -quit
//
// 【2026-12-05 修正】上一版没有自退出：断言其实 1 分钟内就全打完了，Editor 却一直挂在
//   batchmode 不退（实测日志 11:46:23 启动、11:47 已打印 done，外层看起来像"跑了 20 多分钟
//   没结果"）。现在：
//     ① 每阶段打 `phase` 心跳（含累计耗时），卡在哪一步一眼可见；
//     ② 所有等待循环都带 wall-clock 上限，超时记 FAIL 并写明 timeout，绝不无限泵帧；
//     ③ 结束在 isBatchMode 下显式 EditorApplication.Exit(code)，退出码 = 断言结果。
//   注意：Elapsed 用 Stopwatch，不用 UnityEngine.Time —— headless 里没有帧推进。
//
// 断言（全部输出 [ux-probe] 前缀；退出码 0 = 全过 / 1 = 有 FAIL / 2 = 异常）：
//   ux-break-liquid-sprite    破衣演出素材（ef62058 的 7 层贴图）全部装载成功
//   ux-break-flash-ends       破衣演出在真值 2.0s（+余量）内自行收尾，不残留
//   ux-bubble-auto-hide       触摸起播后气泡在 (语音时长 + 0.5s + 容差) 内自动隐藏、InteractActive 归 false
//   ux-voice-text-map         语音槽里既有带台词也有不带台词的（后面几条断言的前提）
//   ux-voice-detail-text      语音页点有台词的槽 → 行下方展开该句台词、行高 > 71
//   ux-voice-detail-empty     点无台词的槽 → 显示「（无文本）」
//   ux-voice-detail-exclusive 展开只发生在被点的槽，前一个槽收回（行高回 71）
//   ux-grid-tab-no-count      顶部 5 个分类标签只有文字、不含数字
//   ux-grid-tab-short         分类标签文案不超宽（敌人/换装 = 5 字，用户口径不改文案）
using System;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class TouchUxProbe
{
    const string TAG = "[ux-probe]";
    static int fails;
    static System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>已耗时（秒），用于心跳与等待上限。不用 UnityEngine.Time（headless 里不推进）。</summary>
    static float Elapsed => (float)clock.Elapsed.TotalSeconds;

    static void Phase(string name)
    {
        Debug.Log($"{TAG} phase {name} t={Elapsed:F1}s");
    }

    static void Check(string name, bool ok, string detail)
    {
        if (!ok) fails++;
        Debug.Log($"{TAG} {(ok ? "PASS" : "FAIL")} {name} t={Elapsed:F1}s — {detail}");
    }

    /// <summary>入口：只负责计时、兜异常、打收尾行、保证进程退出。</summary>
    public static int Run()
    {
        clock = System.Diagnostics.Stopwatch.StartNew();
        int code;
        try
        {
            code = Probe();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 2;
        }
        Debug.Log($"{TAG} done fails={fails} code={code} elapsed={Elapsed:F1}s");
        // batchmode 下 -quit 有时不生效（executeMethod 里有协程/资源加载时尤其明显），
        // 这里显式退出并把断言结果带成退出码，外层脚本才能可靠判定。
        if (Application.isBatchMode)
        {
            EditorApplication.Exit(code);
        }
        return code;
    }

    static int Probe()
    {
        GameObject bootGo = null;
        try
        {
            Phase("session");
            var session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            session.Run();
            Phase("bootstrap");

            bootGo = new GameObject("TouchUxProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectChar(10057);
            viewer.SetIdleEnabledForTest(false);
            if (viewer.SpineSAnim?.skeleton == null)
            {
                Debug.LogError(TAG + " 10057 骨架未装载");
                return 1;
            }
            Phase("viewer-ready");

            // ---- #1 破衣演出：UI_Home/ef62058 真值（2026-12-04 重逆向）——
            //      整屏雾/水/白渐变 + 随机水珠，总时长 2.0s；素材来自 uis.bundle 合成页。
            viewer.PlayBreakFlash(2);
            Check("ux-break-liquid-sprite", viewer.BreakFlashHasSprite,
                  $"sprite={viewer.BreakFlashHasSprite}");
            // 三组随机粒子的图集必须真的装到（实机"只有上半屏"的第一嫌疑：
            // Smoke/Twinkle/Blink 的 sprite 为 null → 下半屏只剩稀疏水珠）。
            viewer.PumpTouchFrame(0.3f);
            Check("ux-break-parts-sprite", viewer.BreakFlashPartsSprited,
                  viewer.BreakFlashSpritesInfo);
            // 整屏三层必须真的铺满画布（2026-12-05 实机：只盖上半屏 = 原点口径错）
            Check("ux-break-covers-screen", viewer.BreakFlashCoversScreen,
                  viewer.BreakFlashCoverInfo);
            // 2.0s 的演出泵 200 帧（3.33s）足够；再兜一层 8s 挂钟上限，免得某帧卡住就死循环。
            float breakDeadline = Elapsed + 8f;
            int breakFrames = 0;
            while (viewer.BreakFlashPlaying && breakFrames < 200 && Elapsed < breakDeadline)
            {
                viewer.PumpTouchFrame(1f / 60f);
                breakFrames++;
            }
            bool breakTimedOut = viewer.BreakFlashPlaying && Elapsed >= breakDeadline;
            Check("ux-break-flash-ends", !viewer.BreakFlashPlaying,
                  $"playing={viewer.BreakFlashPlaying} frames={breakFrames}"
                  + (breakTimedOut ? "（挂钟超时）" : ""));
            Phase("break-flash");

            // ---- #5 气泡自动消失（10057 待机池 grp0：有语音，真值 = 语音时长 + 0.5s）
            viewer.TouchGroupForTest(100, 0);
            bool shown = viewer.TalkBubbleVisible;
            string txt = viewer.LastTouchText;
            // 每条语音 ≤ 20s，按 25s 帧数 + 30s 挂钟双上限
            int frames = 0;
            float bubbleDeadline = Elapsed + 30f;
            while (viewer.InteractActive && frames < 25 * 60 && Elapsed < bubbleDeadline)
            {
                viewer.PumpTouchFrame(1f / 60f);
                frames++;
            }
            bool bubbleTimedOut = viewer.InteractActive;
            Check("ux-bubble-auto-hide", shown && !viewer.InteractActive && !viewer.TalkBubbleVisible,
                  $"shown={shown} active={viewer.InteractActive} visible={viewer.TalkBubbleVisible} "
                  + $"t={frames / 60f:F1}s text='{(txt ?? "").Substring(0, Math.Min(12, (txt ?? "").Length))}'"
                  + (bubbleTimedOut ? "（未收敛/超时）" : ""));
            Phase("bubble");

            // ---- #6 语音台词
            viewer.OpenVoicePage();
            if (!viewer.VoicePageVisible)
            {
                Debug.LogError(TAG + " 语音页未打开");
                return 1;
            }
            int withText = -1, withoutText = -1;
            for (int i = 0; i < 22; i++)
            {
                string t = viewer.VoiceTextOf(viewer.VoiceSlotId(i));
                if (!string.IsNullOrEmpty(t)) { if (withText < 0) withText = i; }
                else if (withoutText < 0) withoutText = i;
            }
            Check("ux-voice-text-map", withText >= 0 && withoutText >= 0,
                  $"withText={withText} withoutText={withoutText}");
            if (withText >= 0)
            {
                viewer.PlayVoiceSlot(withText);
                string got = viewer.VoiceSlotDetailText(withText);
                string want = viewer.VoiceTextOf(viewer.VoiceSlotId(withText));
                Check("ux-voice-detail-text",
                      got == want && !string.IsNullOrEmpty(got) && viewer.VoiceSlotHeight(withText) > 71f,
                      $"slot={withText} h={viewer.VoiceSlotHeight(withText):F1} "
                      + $"got='{(got ?? "").Substring(0, Math.Min(16, (got ?? "").Length))}'");
            }
            if (withoutText >= 0)
            {
                viewer.PlayVoiceSlot(withoutText);
                string got = viewer.VoiceSlotDetailText(withoutText);
                Check("ux-voice-detail-empty", got == "（无文本）" && viewer.VoiceSlotHeight(withoutText) > 71f,
                      $"slot={withoutText} h={viewer.VoiceSlotHeight(withoutText):F1} got='{got}'");
            }
            // 展开只发生在被点的槽：前一个槽必须收回
            if (withText >= 0 && withoutText >= 0 && withText != withoutText)
                Check("ux-voice-detail-exclusive", viewer.VoiceSlotDetailText(withText) == ""
                      && Math.Abs(viewer.VoiceSlotHeight(withText) - 71f) < 0.5f,
                      $"slot{withText} h={viewer.VoiceSlotHeight(withText):F1}");
            viewer.CloseVoicePage();
            Phase("voice");

            // ---- #4 顶部标签去数字 + 短名
            var grid = viewer.Grid;
            bool noDigits = true;
            string dump = "";
            foreach (var cat in new[] { "all", "solo", "enemy", "twins", "unclassified" })
            {
                string s = grid.CategoryTabText(cat);
                dump += cat + "='" + s + "' ";
                foreach (char c in s) if (c >= '0' && c <= '9') noDigits = false;
                if (string.IsNullOrEmpty(s)) noDigits = false;
            }
            Check("ux-grid-tab-no-count", noDigits, dump);
            // 「敌人/换装」是用户口径里的原文案（宁可文字多出去也不改文案），阈值放到 5 字。
            Check("ux-grid-tab-short", grid.CategoryTabText("enemy").Length <= 5,
                  $"enemy='{grid.CategoryTabText("enemy")}'");
            Phase("grid");

            return fails == 0 ? 0 : 1;
        }
        finally
        {
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }
    }
}
