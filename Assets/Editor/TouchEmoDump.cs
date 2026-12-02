// 触摸表情诊断 dump（一次性排查工具，2026-12-02 实机反馈 #2：煌星 妲丝艾菲娜 10057）。
//
// 复现路径与 TouchEmoProbe 相同，但参数化角色/分区，并额外输出：
//   · 该骨架全部 Emo_/Blush_ 槽的 index / 附件名 / alpha / 附件是否为空；
//   · 每个动画里碰表情槽的 AttachmentTimeline / ColorTimeline（含关键帧时刻与附件名）；
//   · 逐段触摸（zone+group）起播后每帧的表情槽签名，统计「A>0.5 但附件 null」的帧数；
//   · EmoteOn 对 1..8 号的可用性（emoSlotIdxDic 里有没有这个 id）。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TouchEmoDump.Run -logFile out/touch_emo_dump.log -- --ids 10057,10001
using System;
using System.Collections.Generic;
using Spine;
using Spine.Unity;
using TkfmPlayer;
using UnityEngine;

public static class TouchEmoDump
{
    const string TAG = "[emo-dump]";

    public static int Run()
    {
        var ids = new List<int> { 10057, 10001 };
        var argv = Environment.GetCommandLineArgs();
        for (int i = 0; i < argv.Length; i++)
            if (argv[i] == "--ids" && i + 1 < argv.Length)
            {
                ids.Clear();
                foreach (var s in argv[i + 1].Split(','))
                    if (int.TryParse(s.Trim(), out int v)) ids.Add(v);
            }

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
            bootGo = new GameObject("TouchEmoDumpBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();

            foreach (int cid in ids)
            {
                Debug.Log($"{TAG} ================= id={cid}");
                viewer.SelectChar(cid);
                viewer.SetIdleEnabledForTest(false);
                var sa = viewer.SpineSAnim;
                if (sa?.skeleton == null) { Debug.LogError($"{TAG} {cid} 骨架未装载"); continue; }

                DumpEmoSlots(sa, cid);
                DumpEmoTimelines(sa, cid);
                DumpEmoIds(viewer, cid);

                foreach (int zone in new[] { 0, 1, 2, 100 })
                {
                    int groups = viewer.TouchPoolCount(zone);
                    for (int gi = 0; gi < Math.Min(groups, 3); gi++)
                        RunGroup(viewer, sa, cid, zone, gi);
                }
            }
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

    static void DumpEmoSlots(SkeletonAnimation sa, int cid)
    {
        var slots = sa.skeleton.Slots;
        var parts = new List<string>();
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots.Items[i];
            string n = s.Data.Name ?? "";
            if (!n.StartsWith("Emo_", StringComparison.Ordinal)
                && !n.StartsWith("Blush_", StringComparison.Ordinal)) continue;
            parts.Add($"[{i}]{n} att={(s.Attachment == null ? "null" : s.Attachment.Name)} A={s.A:F2} setup={(s.Data.AttachmentName ?? "null")}");
        }
        Debug.Log($"{TAG} {cid} emoSlots={parts.Count}");
        foreach (var p in parts) Debug.Log($"{TAG}   {p}");
    }

    static void DumpEmoTimelines(SkeletonAnimation sa, int cid)
    {
        var data = sa.skeleton.Data;
        foreach (var anim in data.Animations)
        {
            var hits = new List<string>();
            foreach (var tl in anim.Timelines)
            {
                if (tl is AttachmentTimeline at)
                {
                    string slotName = sa.skeleton.Slots.Items[at.SlotIndex].Data.Name ?? "";
                    if (!slotName.StartsWith("Emo_", StringComparison.Ordinal)
                        && !slotName.StartsWith("Blush_", StringComparison.Ordinal)) continue;
                    var names = new List<string>();
                    for (int i = 0; i < at.AttachmentNames.Length; i++)
                        names.Add((at.AttachmentNames[i] ?? "null") + "@" + at.Frames[i].ToString("F2"));
                    hits.Add("ATTACH " + slotName + "[" + string.Join("|", names.ToArray()) + "]");
                }
                else if (tl is ColorTimeline ct)
                {
                    string slotName = sa.skeleton.Slots.Items[ct.SlotIndex].Data.Name ?? "";
                    if (!slotName.StartsWith("Emo_", StringComparison.Ordinal)
                        && !slotName.StartsWith("Blush_", StringComparison.Ordinal)) continue;
                    hits.Add("COLOR " + slotName + "@" + ct.Frames[0].ToString("F2"));
                }
            }
            if (hits.Count > 0)
                Debug.Log($"{TAG} {cid} anim={anim.Name} dur={anim.Duration:F2} " + string.Join(", ", hits.ToArray()));
        }
    }

    static void DumpEmoIds(CgCharaViewerUi viewer, int cid)
    {
        var ok = new List<string>();
        for (int e = 1; e <= 10; e++)
            ok.Add(e + "=" + (viewer.EmoteForTest(cid, e) ? "Y" : "n"));
        Debug.Log($"{TAG} {cid} emoIDs(EmoteOn 可用性) " + string.Join(" ", ok.ToArray()));
    }

    static void RunGroup(CgCharaViewerUi viewer, SkeletonAnimation sa, int cid, int zone, int gi)
    {
        int ani = viewer.TouchGroupAni(zone, gi);
        bool ok = viewer.TouchGroupForTest(zone, gi);
        Debug.Log($"{TAG} {cid} zone={zone} grp={gi} ani={ani} started={ok} react='{viewer.LastReactAnimation}' "
                  + $"emoNpc={viewer.LastEmoNpc} guardSlots={viewer.EmoGuardSlotsOf(cid)}");

        var slots = sa.skeleton.Slots;
        var watch = new List<int>();
        for (int i = 0; i < slots.Count; i++)
        {
            string n = slots.Items[i].Data.Name ?? "";
            if (n.StartsWith("Emo_", StringComparison.Ordinal)
                || n.StartsWith("Blush_", StringComparison.Ordinal)) watch.Add(i);
        }

        string lastSig = "";
        int bad = 0;
        for (int f = 0; f < 240; f++)
        {
            viewer.PumpTouchFrame(1f / 60f);
            var parts = new List<string>();
            foreach (int idx in watch)
            {
                var s = slots.Items[idx];
                if (s.A <= 0.01f && s.Attachment == null) continue;      // 静默槽不刷屏
                parts.Add($"{s.Data.Name}={(s.Attachment == null ? "null" : s.Attachment.Name)}@{s.A:F2}");
            }
            string sig = string.Join(" ", parts.ToArray());
            string cur = sa.state.GetCurrent(0)?.Animation?.Name ?? "-";
            if (sig != lastSig || f == 0)
                Debug.Log($"{TAG}   f{f:D3} anim={cur} | {sig}");
            lastSig = sig;
            foreach (int idx in watch)
            {
                var s = slots.Items[idx];
                if (s.A > 0.5f && s.Attachment == null)
                {
                    bad++;
                    if (bad <= 5) Debug.LogWarning($"{TAG}   空表情槽 f{f} {s.Data.Name} A={s.A:F2} anim={cur}");
                    break;
                }
            }
        }
        Debug.Log($"{TAG} {cid} zone={zone} grp={gi} done badFrames={bad} guardMissing={viewer.EmoGuardMissingOf(cid)}");
    }
}
