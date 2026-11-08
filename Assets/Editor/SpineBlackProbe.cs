// 黑域隔离探针：复现 cg11851 渲染中的纯黑连通域，并二分定位来源槽位。
// Unity.exe -batchmode -projectPath ... -executeMethod SpineBlackProbe.Run -logFile ... --
//   --page cg11851 --acts Act_04,Act_07,Act_09,Act_11,Act_12,Act_13 --out D:/Unity/exp/out/spine_audit/blackprobe
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using TkfmPlayer;
using Spine.Unity;

public static class SpineBlackProbe
{
    const int W = 720, H = 1600;
    static string OutDir;
    static readonly StringBuilder SB = new StringBuilder();

    public static void Run()
    {
        var all = Environment.GetCommandLineArgs();
        int idx = Array.IndexOf(all, "--");
        var args = idx < 0 ? Array.Empty<string>() : all[(idx + 1)..];
        string Get(string name, string def)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
        }
        var pageKey = Get("--page", "cg11851");
        var acts = Get("--acts", "Act_01").Split(',');
        OutDir = Get("--out", "D:/Unity/exp/out/spine_audit/blackprobe");
        Directory.CreateDirectory(OutDir);

        var data = new CgData(); data.LoadManifest();
        var camFx = new CgCameraFx();
        var stage = new CgStage(data, camFx) { LogFn = s => { SB.AppendLine(s); } };
        var meta = data.GetPage(pageKey);
        if (meta == null) { Debug.LogError($"[BLK] no meta {pageKey}"); EditorApplication.Exit(2); return; }

        var page = CgPage.Create(stage, meta);
        var skel = page.Skeleton;
        var state = page.State;

        // 槽位信息全量 dump（修复后、setup 态）
        DumpSlots(page, "setup");

        foreach (var act in acts)
        {
            var anim = skel.Data.FindAnimation(act);
            if (anim == null) { SB.AppendLine($"[BLK] no anim {act}"); continue; }
            foreach (var t in new[] { 0.0f, 0.4f, 0.8f, 1.2f, 1.6f, 2.0f, 2.6f, 3.2f, 4.0f, 5.0f, 6.5f, 8.0f })
            {
                skel.SetToSetupPose();
                if (meta.initialSkin != null && skel.Data.FindSkin(meta.initialSkin) != null)
                {
                    skel.SetSkin(meta.initialSkin);
                    skel.SetSlotsToSetupPose();
                }
                foreach (var kv in page.hardHidden)
                {
                    int k = kv - 1;
                    if (k >= 0 && k < page.slotIdxList.Count) skel.Slots.Items[page.slotIdxList[k]].Attachment = null;
                }
                state.ClearTracks();
                var e = state.SetAnimation(0, act, true);
                state.Update(0); state.Apply(skel);
                state.Update(t); state.Apply(skel);
                skel.UpdateWorldTransform();
                page.SAnim.LateUpdate();
                Shot(page, $"{act}_t{t:0.0#}", null);
            }
        }

        // 二分：挑 Act_09 t=2.0（大动作），分组隐藏
        foreach (var cfg in BisectConfigs())
        {
            skel.SetToSetupPose();
            skel.SetSkin(meta.initialSkin);
            skel.SetSlotsToSetupPose();
            state.ClearTracks();
            var e = state.SetAnimation(0, "Act_09", true);
            state.Update(0); state.Apply(skel);
            state.Update(2.0f); state.Apply(skel);
            skel.UpdateWorldTransform();
            if (cfg.Item2 != null)
            {
                foreach (var slot in skel.Slots.Items)
                {
                    if (cfg.Item2(slot.Data.Name)) slot.Attachment = null;
                }
                page.SAnim.LateUpdate();
            }
            Shot(page, $"bisect_{cfg.Item1}", cfg.Item2);
            // 复位
            skel.SetToSetupPose();
            page.SAnim.LateUpdate();
        }

        File.WriteAllText(Path.Combine(OutDir, "probe.log"), SB.ToString());
        Debug.Log("[BLK] done -> " + OutDir);
        UnityEngine.Object.DestroyImmediate(page.Root);
        EditorApplication.Exit(0);
    }

    static List<(string, Func<string, bool>)> BisectConfigs() => new List<(string, Func<string, bool>)>
    {
        ("none", null),
        ("hide_mosaic", n => n.StartsWith("Mosaic", StringComparison.OrdinalIgnoreCase)),
        ("hide_jj", n => n.IndexOf("CJJ", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("FJJ", StringComparison.OrdinalIgnoreCase) >= 0),
        ("hide_vag", n => n.IndexOf("Vag", StringComparison.OrdinalIgnoreCase) >= 0),
        ("hide_slotNN", n => n.StartsWith("Slot_", StringComparison.Ordinal)),
    };

    static void DumpSlots(CgPage page, string tag)
    {
        var skel = page.Skeleton;
        SB.AppendLine($"[BLK] slots@{tag}: {skel.Slots.Count}");
        foreach (var s in skel.Slots.Items)
        {
            var c = new Color(s.Data.R, s.Data.G, s.Data.B, s.Data.A);
            var att = s.Attachment;
            string reg = "-";
            if (att is Spine.IHasRendererObject ihro && ihro.RendererObject is Spine.AtlasRegion ar)
                reg = $"{ar.name}@{ar.page.name}";
            SB.AppendLine($"  slot={s.Data.Name} a=({c.r:0.##},{c.g:0.##},{c.b:0.##},{c.a:0.##}) att={(att == null ? "null" : att.Name)} region={reg}");
        }
    }

    static void Shot(CgPage page, string tag, Func<string, bool> hideCfg)
    {
        var root = page.Root;
        var rs = root.GetComponentsInChildren<Renderer>(false).Where(r => r != null && r.enabled).ToList();
        if (rs.Count == 0) { SB.AppendLine($"[BLK] {tag}: no renderers"); return; }
        var b = rs[0].bounds;
        foreach (var r in rs) b.Encapsulate(r.bounds);

        var camGo = new GameObject("blkCam");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(1f, 0f, 1f, 1f);   // 品红背景：黑块无处可藏
        cam.orthographic = true; cam.nearClipPlane = 0.01f; cam.farClipPlane = 5000f;
        cam.orthographicSize = Mathf.Max(b.extents.y, b.extents.x * H / (float)W) * 1.05f;
        camGo.transform.position = new Vector3(b.center.x, b.center.y, b.min.z - 100f);

        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
        rt.Create(); cam.targetTexture = rt; cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply();
        RenderTexture.active = null; rt.Release();

        // 统计纯黑像素占比 + 最大连通域 bbox（粗扫描）
        var px = tex.GetPixels32();
        int black = 0; int minX = W, minY = H, maxX = -1, maxY = -1;
        for (int y = 0; y < H; y += 2)
            for (int x = 0; x < W; x += 2)
            {
                var c = px[y * W + x];
                if (c.r <= 8 && c.g <= 8 && c.b <= 8)
                {
                    black++;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            }
        SB.AppendLine($"[BLK] {tag}: blackPx(1/4采样)={black} bbox=x[{minX},{maxX}] y[{minY},{maxY}]"
            + (hideCfg != null ? $" cfg=on" : ""));
        File.WriteAllBytes(Path.Combine(OutDir, $"{tag}.png"), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(camGo);
        UnityEngine.Object.DestroyImmediate(tex);
    }
}
