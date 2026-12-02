// 12001 双人回待机相位诊断（2026-12-02）：复现 CgCharaViewerSmoke 的 v4-twins-phase-locked，
// 把「起播瞬间另一副骨到底在播什么/时长多少/相位多少」打出来。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TwinsPhaseProbe.Run -logFile out/twins_phase.log -quit
using System;
using TkfmPlayer;
using UnityEngine;

public static class TwinsPhaseProbe
{
    const string TAG = "[twins-phase]";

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
            bootGo = new GameObject("TwinsPhaseProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectChar(12001);
            viewer.SetIdleEnabledForTest(false);
            Debug.Log($"{TAG} twins={viewer.IsTwinsMode} skels={viewer.TwinsSkeletonCount}");

            bool acted = viewer.TouchGroupForTest(1, 0);
            int g = 0;
            while (g < 600 && !viewer.LastReactAnimation.StartsWith("Act_"))
            {
                viewer.PumpTouchFrame(1f / 60f);
                g++;
            }
            Debug.Log($"{TAG} act-start acted={acted} act='{viewer.LastReactAnimation}' frames={g} delay={viewer.LastIdleDelay:F2}");
            Dump(viewer, "act-start");

            int f = 0;
            while (f < 900 && viewer.TwinAnimationOf(10034) == "Act_13")
            {
                viewer.PumpTouchFrame(1f / 60f);
                f++;
                if (f % 30 == 0) Dump(viewer, "t" + f);
            }
            Debug.Log($"{TAG} leave-act frames={f}");
            Dump(viewer, "leave-act");
            var sa35 = viewer.SkelOfNpc(10035);
            var e35 = sa35?.state?.GetCurrent(0);
            Debug.Log($"{TAG} 10035 anim='{e35?.Animation?.Name}' dur={e35?.Animation?.Duration:F3} "
                      + $"track={e35?.TrackTime:F3} loop={e35?.Loop} next={e35?.Next?.Animation?.Name}@{e35?.Next?.Delay:F2}");
            return 0;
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

    static void Dump(CgCharaViewerUi v, string tag)
    {
        var a34 = v.SkelOfNpc(10034)?.state?.GetCurrent(0);
        var a35 = v.SkelOfNpc(10035)?.state?.GetCurrent(0);
        Debug.Log($"{TAG} {tag} 34='{a34?.Animation?.Name}'@{a34?.TrackTime:F2}/{(a34?.Animation?.Duration ?? 0):F2} "
                  + $"35='{a35?.Animation?.Name}'@{a35?.TrackTime:F2}/{(a35?.Animation?.Duration ?? 0):F2} "
                  + $"delay={v.LastIdleDelay:F2}");
    }
}
