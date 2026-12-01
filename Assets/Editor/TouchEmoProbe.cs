// 触摸「表情 + 动作」互斥探针（2026-12-01 实机反馈 #2）：
// 复现「同一次触摸既变表情又播动作 → 表情短暂消失」并定位是哪条动画把
// Emo_/Blush_ 槽的附件摘掉。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TouchEmoProbe.Run -logFile out/touch_emo_probe.log
//
// 输出（[emo-probe] 前缀）：
//   · 每个已装载骨架的动画里带 AttachmentTimeline 的槽（重点 Hit / AVG_Idle / Idle / Act_*）
//   · 10001 胸池 grp0（emo=7, ani=3 → "Hit"）起播后逐帧记录 Emo_07/Blush_07 槽的
//     attachment 名与 alpha，任何一帧「该亮的槽 attachment 变 null / A 变 0」都打点。
using System;
using System.Collections.Generic;
using Spine;
using Spine.Unity;
using TkfmPlayer;
using UnityEngine;

public static class TouchEmoProbe
{
    const string TAG = "[emo-probe]";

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
            bootGo = new GameObject("TouchEmoProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectChar(10001);
            viewer.SetIdleEnabledForTest(false);
            var sa = viewer.SpineSAnim;
            if (sa?.skeleton == null)
            {
                Debug.LogError(TAG + " 10001 骨架未装载");
                return 1;
            }
            DumpAttachmentTimelines(sa, "10001");

            // ---- 复现：胸池 grp0 = emo7 + ani3（→ "Hit"）
            Debug.Log($"{TAG} pool1.grp0 ani={viewer.TouchGroupAni(1, 0)}");
            bool ok = viewer.TouchGroupForTest(1, 0);
            Debug.Log($"{TAG} touch started={ok} react='{viewer.LastReactAnimation}' emoNpc={viewer.LastEmoNpc}");

            var sk = sa.skeleton;
            var slots = sk.Slots;
            var watch = new List<int>();
            for (int i = 0; i < slots.Count; i++)
            {
                string n = slots.Items[i].Data.Name ?? "";
                if (n == "Emo_07" || n == "Blush_07" || n.StartsWith("Emo_07_", StringComparison.Ordinal))
                    watch.Add(i);
            }
            Debug.Log($"{TAG} watch slots = {string.Join(",", watch.ConvertAll(i => slots.Items[i].Data.Name).ToArray())}");

            string lastSig = "";
            int bad = 0;
            for (int f = 0; f < 180; f++)
            {
                viewer.PumpTouchFrame(1f / 60f);
                var parts = new List<string>();
                for (int k = 0; k < watch.Count; k++)
                {
                    var s = slots.Items[watch[k]];
                    parts.Add($"{s.Data.Name}={(s.Attachment == null ? "null" : s.Attachment.Name)}@{s.A:F1}");
                }
                string sig = string.Join(" ", parts.ToArray());
                string cur = sa.state.GetCurrent(0)?.Animation?.Name ?? "-";
                if (sig != lastSig || f < 4 || f % 30 == 0)
                    Debug.Log($"{TAG} f{f:D3} anim={cur} {sig}");
                lastSig = sig;
                for (int k = 0; k < watch.Count; k++)
                {
                    var s = slots.Items[watch[k]];
                    if (s.A > 0.5f && s.Attachment == null)
                    {
                        bad++;
                        if (bad <= 8) Debug.LogWarning($"{TAG} 表情槽空 f{f} {s.Data.Name} A={s.A:F2} anim={cur}");
                    }
                }
            }
            Debug.Log($"{TAG} done badFrames={bad}");

            // 抽样：其它骨架的表情槽有没有 ColorTimeline（决定「守卫钉 A=1」是否会压掉淡入淡出）
            foreach (int id in new[] { 10002, 10018, 10023, 10183, 10198, 10901, 12001, 59128 })
            {
                viewer.SelectChar(id);
                var s2 = viewer.SpineSAnim;
                if (s2?.skeleton == null) { Debug.Log($"{TAG} sample {id}: 未装载"); continue; }
                DumpEmoColor(s2, id.ToString());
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

    static void DumpAttachmentTimelines(SkeletonAnimation sa, string who)
    {
        var data = sa.skeleton.Data;
        foreach (var anim in data.Animations)
        {
            List<string> hits = null;
            foreach (var tl in anim.Timelines)
            {
                var at = tl as AttachmentTimeline;
                if (at == null) continue;
                string slotName = sa.skeleton.Slots.Items[at.SlotIndex].Data.Name;
                if (hits == null) hits = new List<string>();
                var names = new List<string>();
                for (int i = 0; i < at.AttachmentNames.Length; i++)
                    names.Add((at.AttachmentNames[i] ?? "null") + "@" + at.Frames[i].ToString("F2"));
                hits.Add($"{slotName}[{string.Join("|", names.ToArray())}]");
            }
            if (hits != null)
                Debug.Log($"{TAG} {who} anim={anim.Name} dur={anim.Duration:F2} attach: {string.Join(", ", hits.ToArray())}");

            // 表情槽的 SlotColor 时间轴（判断「守卫钉 A=1」会不会压掉动画自带的淡入淡出）
            List<string> cols = null;
            foreach (var tl in anim.Timelines)
            {
                var ct = tl as ColorTimeline;
                if (ct == null) continue;
                string slotName = sa.skeleton.Slots.Items[ct.SlotIndex].Data.Name;
                if (!slotName.StartsWith("Emo_", StringComparison.Ordinal)
                    && !slotName.StartsWith("Blush_", StringComparison.Ordinal)) continue;
                if (cols == null) cols = new List<string>();
                cols.Add(slotName + "@" + ct.Frames[0].ToString("F2"));
            }
            if (cols != null)
                Debug.Log($"{TAG} {who} anim={anim.Name} slotColor: {string.Join(", ", cols.ToArray())}");
        }
    }

    /// <summary>只统计表情槽的 ColorTimeline（抽样多角色用，避免刷屏）。</summary>
    static void DumpEmoColor(SkeletonAnimation sa, string who)
    {
        var data = sa.skeleton.Data;
        var hits = new List<string>();
        int emoSlots = 0;
        foreach (var slot in sa.skeleton.Slots)
        {
            string n = slot.Data.Name ?? "";
            if (n.StartsWith("Emo_", StringComparison.Ordinal) || n.StartsWith("Blush_", StringComparison.Ordinal))
                emoSlots++;
        }
        foreach (var anim in data.Animations)
            foreach (var tl in anim.Timelines)
            {
                var ct = tl as ColorTimeline;
                if (ct == null) continue;
                string n = sa.skeleton.Slots.Items[ct.SlotIndex].Data.Name ?? "";
                if (!n.StartsWith("Emo_", StringComparison.Ordinal)
                    && !n.StartsWith("Blush_", StringComparison.Ordinal)) continue;
                hits.Add(anim.Name + ":" + n);
            }
        Debug.Log($"{TAG} sample {who} emoSlots={emoSlots} colorTimelines={hits.Count}"
            + (hits.Count > 0 ? " → " + string.Join(", ", hits.GetRange(0, Math.Min(8, hits.Count)).ToArray()) : ""));
    }
}
