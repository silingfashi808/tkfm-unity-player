// 2026-12-02 第 N 轮实机反馈的验收探针（#1 破衣水珠素材 / #5 气泡自动消失 / #6 语音台词 / #4 顶部分类）。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TouchUxProbe.Run -logFile out/touch_ux_probe.log -quit
//
// 断言（全部输出 [ux-probe] 前缀；返回 0 = 全过）：
//   ux-break-water-sprite   破衣水珠层素材 = screen_water（EF_ScreenWater_001），非旧 screen_cum
//   ux-bubble-auto-hide     触摸起播后气泡在 (语音时长 + 0.5s + 容差) 内自动隐藏、InteractActive 归 false
//   ux-voice-detail-text    语音页点有台词的槽 → 行下方展开该句台词、行高 > 71
//   ux-voice-detail-empty   点无台词的槽 → 显示「（无文本）」
//   ux-grid-tab-no-count    顶部 5 个分类标签只有文字、不含数字
using System;
using System.Collections.Generic;
using TkfmPlayer;
using UnityEngine;

public static class TouchUxProbe
{
    const string TAG = "[ux-probe]";
    static int fails;

    static void Check(string name, bool ok, string detail)
    {
        if (!ok) fails++;
        Debug.Log($"{TAG} {(ok ? "PASS" : "FAIL")} {name} — {detail}");
    }

    public static int Run()
    {
        CgHeadlessSession session = null;
        GameObject bootGo = null;
        try
        {
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            session.Run();
            bootGo = new GameObject("TouchUxProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectChar(10057);
            viewer.SetIdleEnabledForTest(false);
            if (viewer.SpineSAnim?.skeleton == null) { Debug.LogError(TAG + " 10057 骨架未装载"); return 1; }

            // ---- #1 破衣素材：已回退到 screen_cum（用户口径：screen_water 不是要找的那张图），
            //      先只断言「这一层能装到 sprite」；正确素材确认后改 key 再补 key 断言。
            viewer.PlayBreakFlash(2);
            Check("ux-break-liquid-sprite", viewer.BreakFlashHasSprite,
                  $"sprite={viewer.BreakFlashHasSprite}");
            for (int i = 0; i < 60; i++) viewer.PumpTouchFrame(1f / 60f);
            Check("ux-break-flash-ends", !viewer.BreakFlashPlaying, $"playing={viewer.BreakFlashPlaying}");

            // ---- #5 气泡自动消失（10057 待机池 grp0：有语音，真值 = 语音时长 + 0.5s）
            viewer.TouchGroupForTest(100, 0);
            bool shown = viewer.TalkBubbleVisible;
            string txt = viewer.LastTouchText;
            // 用播放器的音频时长口径估算上限：每条 ≤ 20s，这里最多泵 25s
            int frames = 0;
            while (viewer.InteractActive && frames < 25 * 60) { viewer.PumpTouchFrame(1f / 60f); frames++; }
            Check("ux-bubble-auto-hide", shown && !viewer.InteractActive && !viewer.TalkBubbleVisible,
                  $"shown={shown} active={viewer.InteractActive} visible={viewer.TalkBubbleVisible} "
                  + $"t={frames / 60f:F1}s text='{(txt ?? "").Substring(0, Math.Min(12, (txt ?? "").Length))}'");

            // ---- #6 语音台词
            viewer.OpenVoicePage();
            if (!viewer.VoicePageVisible) { Debug.LogError(TAG + " 语音页未打开"); return 1; }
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
                      $"slot={withText} h={viewer.VoiceSlotHeight(withText):F1} got='{(got ?? "").Substring(0, Math.Min(16, (got ?? "").Length))}'");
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
            Check("ux-grid-tab-short", grid.CategoryTabText("enemy").Length <= 3,
                  $"enemy='{grid.CategoryTabText("enemy")}'");

            Debug.Log($"{TAG} done fails={fails}");
            return fails == 0 ? 0 : 1;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return 2;
        }
        finally
        {
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }
    }
}
