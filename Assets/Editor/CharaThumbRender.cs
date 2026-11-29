// 角色鉴赏缩略图离屏渲染（CharaThumbRender）—— 一次性数据生成工具，不参与运行时。
//
// 为什么需要：图鉴缩略图唯一来源是 charpics 包的 `cs<id>_<outfit>_<exposure>`
// （256×512，只覆盖 214 个可玩角色）。角色鉴赏分类页里的敌人 / NPC / 换装 / 装置
// （10222 魔导博士、10935 無名冒險者、59128 千鹤、59286 魔导装置核心 …）在 charpics 里
// 一条都没有（2026-11-29 实测 35 个 charpics 包全扫：16 条目标 id 命中 0）→ 卡片只能
// 退化成暗色占位。本工具用**游戏自己的 spine 资源**渲染这 16 张缩略图，落盘到
// work/player/public/gallery/chars/<cb>.png，之后 build_gallery.py 会自动认（按磁盘优先）。
//
// 口径：
//   · 尺寸 256×810（= 卡面立绘槽 128×405 的 2 倍，比例 0.316 与卡片一致，RawImage
//     满铺不会拉变形；charpics 的 256×512 在卡里本来就是被横压的）；
//   · 透明底（ARGB32 + SolidColor clear alpha=0），卡片深色底板自然透出；
//   · 姿势 = 装载期 AVG_Idle 推进 0.2s（与鉴赏页首屏一致）；
//   · contain-fit 全骨架（含上下 3% 余量），不裁切 —— 敌人/装置尺寸差异大，全须全尾
//     比"半身特写"更稳（半身框对又宽又矮的装置会切掉主体）。
//
// 运行：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod CharaThumbRender.Run \
//     -logFile out/chara_thumb.log [-- --ids 10222,10935,...] [--out <dir>]
//   不给 --ids 时默认跑「gallery.json spines[] 里 thumbnail 为空且在本地有包的条目」。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CharaThumbRender
{
    const string DataRoot = "D:/Unity/exp/playerdata";
    const string DefaultOut = "D:/手游文件夹/tkfm/work/player/public/gallery/chars";
    const int W = 256, H = 810;
    const int RenderLayer = 31;              // 工程里空置的用户层，只给离屏相机用

    public static int Run()
    {
        var ids = ParseIds();
        var outDir = ParseOut(DefaultOut);
        Directory.CreateDirectory(outDir);
        Debug.Log($"[thumb] 目标 {ids.Count} 条 → {outDir}");

        var rows = new List<object>();
        CgHeadlessSession session = null;
        CgActors actors = null;
        var holder = new GameObject("ThumbRenderRoot");
        holder.transform.position = Vector3.zero;
        holder.transform.localScale = Vector3.one;

        GameObject camGo = null;
        RenderTexture rt = null;
        try
        {
            session = new CgHeadlessSession
            {
                ScriptId = "10091", Lang = "sc", PausedStart = true, Speed = 8f,
            };
            try { session.Run(); } catch (Exception e) { Debug.LogException(e); }
            var stage = session.Stage;
            if (stage == null) { Debug.LogError("[thumb] stage 不可用"); return 3; }
            try { stage.SetAvgBg(0); } catch { }
            // 关掉舞台自带的三台相机（避免它们的 TargetTexture / 状态干扰）
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
                if (c != null && c.gameObject != camGo) c.enabled = false;

            actors = new CgActors(stage, stage.UiRoot) { LogFn = s => Debug.Log("[thumb] " + s) };

            camGo = new GameObject("ThumbCam", typeof(Camera));
            var cam = camGo.GetComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);   // 全透明底
            cam.cullingMask = 1 << RenderLayer;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 5000f;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            camGo.transform.position = new Vector3(0, 0, -1000f);

            rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            rt.Create();
            cam.targetTexture = rt;

            int n = 0;
            foreach (var id in ids)
            {
                n++;
                var rec = new Dictionary<string, object> { ["id"] = id };
                try
                {
                    actors.Load(new[] { new[] { id, 0 } });
                    var a = actors.list.Count > 0 ? actors.list[0] : null;
                    string prefabName = a?.assetName ?? "";
                    rec["prefab"] = prefabName;
                    if (a?.Root == null || a.SAnim == null)
                    {
                        rec["error"] = "prefab 或 SkeletonAnimation 缺失（仍是 cb00000 占位则说明号段解析没修）";
                        rows.Add(rec);
                        Debug.LogWarning("[thumb] #" + n + " id=" + id + " 装载失败 " + prefabName);
                        continue;
                    }
                    // 挪到独立容器 + 专用层：离屏相机只渲这一层，舞台/UI 一概不进画面
                    a.Root.transform.SetParent(holder.transform, false);
                    a.Root.transform.localPosition = Vector3.zero;
                    a.Root.transform.localRotation = Quaternion.identity;
                    a.Root.SetActive(true);
                    SetLayer(a.Root.transform, RenderLayer);
                    if (!a.SAnim.valid) a.SAnim.Initialize(true);
                    for (int i = 0; i < 12; i++)          // 12 帧 ≈ AVG_Idle 推进 0.2s
                    {
                        a.SAnim.Update(1f / 60f);
                        a.SAnim.LateUpdate();
                    }

                    var bb = UnionBounds(a.Root);
                    if (!bb.HasValue)
                    {
                        rec["error"] = "bounds 为空（没有可渲染网格）";
                        rows.Add(rec);
                        Debug.LogWarning($"[thumb] #{n} id={id} bounds 空");
                        continue;
                    }
                    var b = bb.Value;
                    float aspect = (float)W / H;
                    float halfH = b.extents.y, halfW = b.extents.x;
                    float size = Mathf.Max(halfH, halfW / aspect) * 1.03f;   // contain + 3% 余量
                    cam.orthographicSize = Mathf.Max(1f, size);
                    camGo.transform.position = new Vector3(b.center.x, b.center.y, -1000f);

                    cam.Render();
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                    tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                    tex.Apply();
                    RenderTexture.active = prev;
                    var png = tex.EncodeToPNG();
                    UnityEngine.Object.DestroyImmediate(tex);

                    var path = Path.Combine(outDir, id + ".png");
                    File.WriteAllBytes(path, png);
                    rec["path"] = path;
                    rec["bounds"] = $"{b.size.x:F0}x{b.size.y:F0}";
                    rec["ortho"] = cam.orthographicSize;
                    // 落盘自检：alpha 覆盖率（0 或 1 = 渲空白了，直接报出来）
                    float cover = AlphaCoverage(png, out int opaque);
                    rec["alphaCoverage"] = cover;
                    rec["opaquePixels"] = opaque;
                    bool ok = cover > 0.02f && cover < 0.98f;
                    rec["verdict"] = ok ? "ok" : "suspect";
                    if (!ok) Debug.LogWarning("[thumb] #" + n + " id=" + id + " 覆盖率异常 cover=" + cover.ToString("P1"));
                    else Debug.Log("[thumb] #" + n + " id=" + id + " " + prefabName
                                   + " → " + Path.GetFileName(path) + " cover=" + cover.ToString("P1"));
                }
                catch (Exception e)
                {
                    rec["error"] = e.GetType().Name + ": " + e.Message;
                    Debug.LogException(e);
                }
                rows.Add(rec);
                // 下一条要重新 Load：把上一条从容器里摘掉，避免 ReleaseAll 之外残留
                try { if (actors.list.Count > 0 && actors.list[0]?.Root != null) actors.list[0].Root.transform.SetParent(null, false); } catch { }
            }

            var payload = new Dictionary<string, object>
            {
                ["generatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["outDir"] = outDir,
                ["size"] = new[] { W, H },
                ["count"] = rows.Count,
                ["rows"] = rows,
            };
            var jsonPath = "D:/Unity/exp/out/chara_thumb.json";
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath) ?? ".");
            File.WriteAllText(jsonPath, JsonConvert.SerializeObject(payload, Formatting.Indented));
            Debug.Log($"[thumb] 完成，清单 {jsonPath}");
        }
        finally
        {
            try { actors?.ReleaseAll(); } catch { }
            if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
            if (camGo != null) UnityEngine.Object.DestroyImmediate(camGo);
            UnityEngine.Object.DestroyImmediate(holder);
        }
        return 0;
    }

    // PNG → 透明像素占比（System.Drawing 不可用，用 Unity 解码）
    static float AlphaCoverage(byte[] png, out int opaque)
    {
        var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        t.LoadImage(png);
        var px = t.GetPixels32();
        int c = 0;
        for (int i = 0; i < px.Length; i++) if (px[i].a > 8) c++;
        opaque = c;
        UnityEngine.Object.DestroyImmediate(t);
        return px.Length > 0 ? c / (float)px.Length : 0f;
    }

    static Bounds? UnionBounds(GameObject root)
    {
        Bounds? bb = null;
        foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
            var b = mr.bounds;
            if (b.size.sqrMagnitude < 1e-6f) continue;
            if (!bb.HasValue) bb = b;
            else { var cur = bb.Value; cur.Encapsulate(b); bb = cur; }
        }
        return bb;
    }

    static void SetLayer(Transform t, int layer)
    {
        t.gameObject.layer = layer;
        for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
    }

    static List<int> ParseIds()
    {
        var args = Environment.GetCommandLineArgs();
        string spec = null;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--ids" && i + 1 < args.Length) spec = args[i + 1];
        if (string.IsNullOrEmpty(spec)) spec = Environment.GetEnvironmentVariable("TKFM_THUMB_IDS");
        if (!string.IsNullOrEmpty(spec))
            return spec.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                       .Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToList();

        var p = Path.Combine(DataRoot, "gallery.json");
        var list = new List<int>();
        if (!File.Exists(p)) return list;
        var jo = JObject.Parse(File.ReadAllText(p));
        foreach (var s in jo["spines"] as JArray ?? new JArray())
        {
            var thumb = (string)s["thumbnail"] ?? "";
            if (!string.IsNullOrEmpty(thumb)) continue;
            int id = (int?)s["cb"] ?? 0;
            if (id > 0) list.Add(id);
        }
        return list;
    }

    static string ParseOut(string fallback)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--out" && i + 1 < args.Length) return args[i + 1];
        var env = Environment.GetEnvironmentVariable("TKFM_THUMB_OUT");
        return string.IsNullOrEmpty(env) ? fallback : env;
    }
}
