// 换肤/表情的附件解析诊断（2026-12-02 实机反馈：破衣/换装后大部分 spine 部件消失 + 待机前无表情）。
//
// 复现假设 A（部件消失）：SetCharSkin 里 `SetSkin(newSkin)` 之后逐个槽 SetupAttachmentOn，
//   若附件名取「槽当前附件名」（旧皮肤的名字）→ 新皮肤里查不到 → 写 null → 部件消失；
//   再触发一次时槽已为 null → 回落到 setup 名 → 又正常。
// 复现假设 B（待机前无表情）：Emo_00 在 default 皮肤里没有附件（只在 Lv1..3），
//   idle 动画的 AttachmentTimeline 每帧把它摘 null；只有守卫在场时才装得回来。
//
// 输出：
//   · 每个 Emo_/Blush_ 槽在 default/Lv1/Lv2/Lv3 皮肤里各有哪些附件名；
//   · rest（含逐帧）/ ChangeEmo(5) / SetCharSkin(1,2,3,1) 各阶段的可见槽、空附件槽；
//   · 守卫（emoGuard）内容：槽 → 期望附件名。
//
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod TouchSpineProbe.Run
//     -logFile out/touch_spine_probe2.log -quit -- --ids 10057,10001
using System;
using System.Collections.Generic;
using System.Reflection;
using Spine;
using Spine.Unity;
using TkfmPlayer;
using UnityEngine;

public static class TouchSpineProbe
{
    const string TAG = "[spine-probe]";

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
            session = new CgHeadlessSession { ScriptId = "10091", Lang = "sc", PausedStart = true, Speed = 8f };
            session.Run();
            bootGo = new GameObject("TouchSpineProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();

            foreach (int cid in ids)
            {
                Debug.Log($"{TAG} ================ id={cid}");
                viewer.SelectChar(cid);
                viewer.SetIdleEnabledForTest(false);
                var sa = viewer.SpineSAnim;
                if (sa?.skeleton == null) { Debug.LogError($"{TAG} {cid} 骨架未装载"); continue; }
                var actors = Field<CgActors>(viewer, "actors");
                Debug.Log($"{TAG} {cid} actors={(actors == null ? "null" : "ok")}");

                DumpSkinAvailability(sa, cid);
                Stats(sa, cid, "rest");
                DumpGuard(actors, sa, cid, "rest");
                WatchRest(sa, cid, 120);

                if (actors == null) continue;
                actors.ChangeEmo(10, 5, false);
                Stats(sa, cid, "emo5");
                DumpGuard(actors, sa, cid, "emo5");

                foreach (int lv in new[] { 1, 2, 3, 1 })
                {
                    actors.SetCharSkin(10, lv);
                    Stats(sa, cid, "skin" + lv);
                    DumpAll(sa, cid, "skin" + lv);
                    DumpGuard(actors, sa, cid, "skin" + lv);
                }
            }
            return 0;
        }
        catch (Exception e)
        {
            Debug.LogError($"{TAG} 崩了: {e}");
            return 2;
        }
        finally
        {
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }
    }

    static void Stats(SkeletonAnimation sa, int cid, string stage)
    {
        var sk = sa.skeleton;
        var slots = sk.Slots;
        int total = slots.Count, vis = 0, visNull = 0;
        var miss = new List<string>();
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots.Items[i];
            if (s.A <= 0.5f) continue;
            vis++;
            if (s.Attachment == null) { visNull++; if (miss.Count < 20) miss.Add("[" + i + "]" + s.Data.Name); }
        }
        Debug.Log($"{TAG} {cid} {stage,-7} skin={(sk.Skin == null ? "null" : sk.Skin.Name),-8} "
                  + $"slots={total} visible={vis} visNull={visNull}"
                  + (miss.Count > 0 ? " 空槽: " + string.Join(",", miss.ToArray()) : ""));
    }

    static void DumpAll(SkeletonAnimation sa, int cid, string stage)
    {
        var slots = sa.skeleton.Slots;
        var parts = new List<string>();
        foreach (int i in EmoSlots(slots))
        {
            var s = slots.Items[i];
            parts.Add($"[{i}]{s.Data.Name}={(s.Attachment == null ? "null" : s.Attachment.Name)}/{s.A:F1}");
        }
        Debug.Log($"{TAG}   {stage} emo: " + string.Join(" ", parts.ToArray()));
    }

    // 静止不动时逐帧看 Emo_00（默认脸）的附件是否被 idle 动画摘掉
    static void WatchRest(SkeletonAnimation sa, int cid, int frames)
    {
        var slots = sa.skeleton.Slots;
        int idx = -1;
        for (int i = 0; i < slots.Count; i++)
            if ((slots.Items[i].Data.Name ?? "") == "Emo_00") { idx = i; break; }
        if (idx < 0) return;
        string last = null;
        int changes = 0;
        for (int f = 0; f < frames; f++)
        {
            var s = slots.Items[idx];
            string cur = (s.Attachment == null ? "null" : s.Attachment.Name) + "/" + s.A.ToString("F1");
            string anim = sa.state.GetCurrent(0)?.Animation?.Name ?? "-";
            if (cur != last)
            {
                if (changes++ < 12)
                    Debug.Log($"{TAG}   rest f{f:D3} anim={anim} Emo_00={cur}");
                last = cur;
            }
            if (f > 0) viewer_pump(sa);       // 用动画自己的 Update 推进（见 viewer_pump）
        }
        Debug.Log($"{TAG}   rest {frames}帧 Emo_00 变化 {changes} 次，末态 {last}");
    }

    // 无 viewer 引用时的推进：直接按 60fps 推进 SkeletonAnimation
    static void viewer_pump(SkeletonAnimation sa)
    {
        if (sa == null) return;
        sa.Update(1f / 60f);
    }

    static void DumpGuard(CgActors actors, SkeletonAnimation sa, int cid, string stage)
    {
        if (actors == null) { Debug.Log($"{TAG}   {stage} guard: actors=null"); return; }
        var f = actors.GetType().GetField("emoGuard", BindingFlags.Instance | BindingFlags.NonPublic);
        var dict = f?.GetValue(actors) as System.Collections.IDictionary;
        if (dict == null) { Debug.Log($"{TAG}   {stage} guard: 取不到字段"); return; }
        if (!dict.Contains(sa)) { Debug.Log($"{TAG}   {stage} guard: 无（该骨架未装守卫）"); return; }
        var guard = dict[sa] as System.Collections.IDictionary;
        if (guard == null) { Debug.Log($"{TAG}   {stage} guard: null"); return; }
        var parts = new List<string>();
        foreach (System.Collections.DictionaryEntry e in guard)
        {
            int idx = (int)e.Key;
            string nm = e.Value as string;
            var s = sa.skeleton.Slots.Items[idx];
            parts.Add($"[{idx}]{s.Data.Name}→{(nm ?? "null")}(现在={(s.Attachment == null ? "null" : s.Attachment.Name)})");
        }
        Debug.Log($"{TAG}   {stage} guard({parts.Count}): " + string.Join(" ", parts.ToArray()));
    }

    static List<int> EmoSlots(ExposedList<Slot> slots)
    {
        var res = new List<int>();
        for (int i = 0; i < slots.Count; i++)
        {
            string n = slots.Items[i].Data.Name ?? "";
            if (n.StartsWith("Emo_", StringComparison.Ordinal) || n.StartsWith("Blush_", StringComparison.Ordinal))
                res.Add(i);
        }
        return res;
    }

    static void DumpSkinAvailability(SkeletonAnimation sa, int cid)
    {
        var data = sa.skeleton.Data;
        var skinNames = new List<string> { "default", "Lv1", "Lv2", "Lv3" };
        foreach (var s in data.Skins) if (!skinNames.Contains(s.Name)) skinNames.Add(s.Name);
        var slots = sa.skeleton.Slots;
        foreach (int i in EmoSlots(slots))
        {
            var row = new List<string>();
            foreach (var sn in skinNames)
            {
                var skin = data.FindSkin(sn);
                var names = new List<string>();
                if (skin != null)
                    foreach (var e in skin.GetAttachments())
                        if (e.SlotIndex == i && e.Attachment != null) names.Add(e.Name);
                row.Add(sn + "=[" + string.Join("/", names.ToArray()) + "]");
            }
            Debug.Log($"{TAG} {cid} slot[{i}] {slots.Items[i].Data.Name} setup={(slots.Items[i].Data.AttachmentName ?? "null")} "
                      + string.Join(" ", row.ToArray()));
        }
    }

    static T Field<T>(object obj, string name) where T : class
    {
        var f = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return f?.GetValue(obj) as T;
    }
}
