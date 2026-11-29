// 角色 spine 装载审计（CharaSpineAudit）—— 一次性诊断工具，不参与播放器运行时。
//
// 用途：回答「敌人/换装分类里某些条目点了什么都不显示 / 疑似资源缺失」到底是哪一类：
//   ① prefab 没有（ResolveAssetName 落空 → CgActors 走 cb00000 兜底）
//   ② prefab 有但 SkeletonAnimation 不可用 / 无 skin / 无槽位
//   ③ 骨架能装载但动画表里没有 AVG_Idle（PlayAvgIdleAtLoad 空转，姿势停留 setup pose）
//   ④ 骨架齐全但所有 renderer 的 mesh 顶点为 0（attachments 全空）
//   ⑤ 完全正常 —— 那问题在 UI 侧（缩略图/卡片），不在资源
//
// 做法：CgHeadlessSession（PausedStart）拿 CgData/CgStage → new CgActors → 逐 id Load →
//       Root.SetActive(true) → 手工泵 AVG_Idle 若干帧（edit-mode 没 PlayerLoop）→
//       统计 SAnim 有效位/动画表/skin/槽位/renderer 数/mesh 顶点总数/bounds。
//
// 运行：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod CharaSpineAudit.Run \
//     -logFile out/chara_spine_audit.log -- --ids 10222,10935,59286
//   不给 --ids 时默认跑「gallery.json spines[] 里 category!=solo 的全部条目」。
// 产物：out/chara_spine_audit.json
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CharaSpineAudit
{
    const string DataRoot = "D:/Unity/exp/playerdata";
    const string OutPath = "D:/Unity/exp/out/chara_spine_audit.json";

    public static int Run()
    {
        var ids = ParseIds();
        var rows = new List<object>();
        var fails = new List<int>();

        CgHeadlessSession session = null;
        CgActors actors = null;
        try
        {
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); } catch (Exception e) { Debug.LogException(e); }
            var stage = session.Stage;
            if (stage == null) { Debug.LogError("[spine-audit] stage 不可用"); return 3; }
            try { stage.SetAvgBg(0); } catch { }

            actors = new CgActors(stage, stage.UiRoot) { LogFn = s => Debug.Log("[spine-audit] " + s) };

            int n = 0;
            foreach (var id in ids)
            {
                n++;
                var rec = new Dictionary<string, object> { ["id"] = id, ["index"] = n };
                try
                {
                    actors.Load(new[] { new[] { id, 0 } });
                    var a = actors.list.Count > 0 ? actors.list[0] : null;
                    rec["prefab"] = a?.assetName ?? "";
                    rec["root"] = a?.Root != null;
                    rec["sanim"] = a?.SAnim != null;
                    if (a?.SAnim != null)
                    {
                        if (!a.SAnim.valid) a.SAnim.Initialize(true);
                        a.Root.SetActive(true);            // 触发 OnEnable（同 ShowCharWork）
                        for (int i = 0; i < 6; i++)        // 泵 6 帧 AVG_Idle
                        {
                            a.SAnim.Update(1f / 60f);
                            a.SAnim.LateUpdate();
                        }
                        var sk = a.SAnim.skeleton;
                        var data = sk?.Data;
                        var anims = new List<string>();
                        if (data?.Animations != null)
                            for (int i = 0; i < data.Animations.Count; i++)
                                anims.Add(data.Animations.Items[i].Name);
                        var skins = new List<string>();
                        if (data?.Skins != null)
                            for (int i = 0; i < data.Skins.Count; i++)
                                skins.Add(data.Skins.Items[i].Name);
                        rec["skeletonName"] = data?.Name ?? "";
                        rec["animCount"] = anims.Count;
                        rec["anims"] = anims.Count > 40 ? anims.Take(40).Concat(new[] { "…" }).ToList() : anims;
                        rec["hasAvgIdle"] = anims.Contains("AVG_Idle");
                        rec["hasAvgHit"] = anims.Contains("AVG_Hit");
                        rec["skinCount"] = skins.Count;
                        rec["skins"] = skins.Count > 8 ? skins.Take(8).ToList() : skins;
                        rec["slotCount"] = data?.Slots?.Count ?? 0;
                        rec["boneCount"] = data?.Bones?.Count ?? 0;
                        rec["currentAnim"] = a.SAnim.state?.GetCurrent(0)?.Animation?.Name ?? "";
                        // 渲染面：所有 MeshFilter 的顶点数（0 = 什么都没画）
                        int verts = 0, renderers = 0;
                        Bounds? bb = null;
                        foreach (var mr in a.Root.GetComponentsInChildren<MeshRenderer>(true))
                        {
                            renderers++;
                            var mf = mr.GetComponent<MeshFilter>();
                            if (mf != null && mf.sharedMesh != null) verts += mf.sharedMesh.vertexCount;
                            var b = mr.bounds;
                            if (b.size.sqrMagnitude > 1e-6f)
                                bb = bb.HasValue ? Encapsulate(bb.Value, b) : b;
                        }
                        rec["meshRenderers"] = renderers;
                        rec["meshVerts"] = verts;
                        rec["bounds"] = bb.HasValue
                            ? $"{bb.Value.size.x:F0}x{bb.Value.size.y:F0}@({bb.Value.center.x:F0},{bb.Value.center.y:F0})"
                            : "none";
                        rec["boundsEmpty"] = !bb.HasValue;
                    }
                    else
                    {
                        rec["error"] = "SAnim 缺失（prefab 里没有 SkeletonAnimation，或 prefab 未装载）";
                    }
                    bool ok = a?.Root != null && a.SAnim != null && (int)rec["meshVerts"] > 0;
                    rec["verdict"] = ok ? "ok" : "empty";
                    if (!ok) fails.Add(id);
                }
                catch (Exception e)
                {
                    rec["error"] = e.GetType().Name + ": " + e.Message;
                    rec["verdict"] = "exception";
                    fails.Add(id);
                    Debug.LogException(e);
                }
                rows.Add(rec);
                Debug.Log($"[spine-audit] #{n} id={id} {rec.GetValueOrDefault("prefab")} "
                          + $"verdict={rec.GetValueOrDefault("verdict")} "
                          + $"anims={rec.GetValueOrDefault("animCount")} "
                          + $"verts={rec.GetValueOrDefault("meshVerts")} "
                          + $"bounds={rec.GetValueOrDefault("bounds")}");
            }
        }
        finally
        {
            try { actors?.ReleaseAll(); } catch { }
        }

        var payload = new Dictionary<string, object>
        {
            ["generatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["count"] = rows.Count,
            ["empty"] = fails,
            ["rows"] = rows,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(OutPath) ?? ".");
        File.WriteAllText(OutPath, JsonConvert.SerializeObject(payload, Formatting.Indented), new UTF8Encoding(false));
        Debug.Log($"[spine-audit] 写入 {OutPath}；空/异常 {fails.Count} 条：{string.Join(",", fails)}");
        return fails.Count == 0 ? 0 : 1;
    }

    static Bounds Encapsulate(Bounds a, Bounds b)
    {
        a.Encapsulate(b);
        return a;
    }

    static List<int> ParseIds()
    {
        var args = Environment.GetCommandLineArgs();
        string spec = null;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--ids" && i + 1 < args.Length) spec = args[i + 1];
        if (string.IsNullOrEmpty(spec))
            spec = Environment.GetEnvironmentVariable("TKFM_AUDIT_IDS");
        if (!string.IsNullOrEmpty(spec))
            return spec.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                       .Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToList();

        // 默认：spines[] 里非 solo 的全部（敌人/换装 88 + 双人 5 + 未归类 3）
        var p = Path.Combine(DataRoot, "gallery.json");
        if (!File.Exists(p)) return new List<int>();
        var jo = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(p));
        var list = new List<int>();
        foreach (var s in jo["spines"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
        {
            var cat = (string)s["category"] ?? "";
            if (cat == "solo") continue;
            int id = (int?)s["cb"] ?? 0;
            if (id > 0) list.Add(id);
        }
        return list;
    }
}
