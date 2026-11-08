// 黑域隔离探针 2：完整重放剧本（CgHeadlessSession PausedStart + 手动 Pump），
// 每 0.2 模拟秒抓帧找大块纯黑；命中时当场做槽位二分 + Mosaic 槽 UV/材质诊断。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using TkfmPlayer;
using Spine.Unity;

public static class SpineBlackProbe2
{
    static string OutDir;
    static readonly List<string> Log = new List<string>();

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
        var script = Get("--script", "11853");
        var maxSim = double.Parse(Get("--maxsim", "120"));
        OutDir = Get("--out", "D:/Unity/exp/out/spine_audit/blackprobe2");
        Directory.CreateDirectory(OutDir);

        var s = new CgHeadlessSession
        {
            ScriptId = script,
            Speed = 8f,
            PausedStart = true,
            MaxSimSeconds = maxSim + 60,
        };
        s.Run();
        if (s.Fatal != null) { Log.Add("[BLK2] fatal: " + s.Fatal); Flush(); EditorApplication.Exit(2); return; }
        s.Runner.SetPaused(false);

        int slice = 0, hits = 0;
        var bisectSim = double.Parse(Get("--bisect-sim", "0"));
        bool bisected = false;
        while (s.Runner.EndKind == null && s.Fatal == null && CgCameraFx.ClockMs / 1000.0 < maxSim)
        {
            s.Pump(200);
            slice++;
            var st = s.Stage.Capture(withPng: true);
            var black = BlackBlob(st.png);
            if (black.count > 8000)
            {
                hits++;
                var p = Path.Combine(OutDir, $"hit_{slice:000}_pc{s.Runner.pc}_t{CgCameraFx.ClockMs / 1000.0:F1}.png");
                File.WriteAllBytes(p, st.png);
                Log.Add($"[BLK2] HIT slice={slice} sim={CgCameraFx.ClockMs / 1000.0:F1}s pc={s.Runner.pc} black={black.count} bbox=x[{black.x0},{black.x1}] y[{black.y0},{black.y1}] -> {Path.GetFileName(p)}");
                bool simTrigger = bisectSim > 0 && !bisected && CgCameraFx.ClockMs / 1000.0 >= bisectSim;
                if (hits <= 3 || simTrigger) { if (simTrigger) bisected = true; Bisect(s, $"hit{slice:000}"); }
            }
        }
        Log.Add($"[BLK2] done slices={slice} hits={hits} endKind={s.Runner.EndKind} fatal={(s.Fatal ?? "-")} sim={CgCameraFx.ClockMs / 1000.0:F1}s pc={s.Runner.pc}");
        Flush();
        EditorApplication.Exit(0);
    }

    static void Flush()
    {
        File.WriteAllLines(Path.Combine(OutDir, "probe2.log"), Log);
    }

    static void Bisect(CgHeadlessSession s, string tag)
    {
        var sa = UnityEngine.Object.FindObjectsOfType<SkeletonAnimation>()
            .FirstOrDefault(x => x != null && x.valid && x.gameObject.name == "CG");
        if (sa == null)
        {
            sa = UnityEngine.Object.FindObjectsOfType<SkeletonAnimation>().FirstOrDefault(x => x != null && x.valid);
            Log.Add("[BLK2] " + tag + ": CG named skeleton not found, fallback=" + (sa != null ? sa.gameObject.name : "NONE"));
        }
        if (sa == null) { Log.Add("[BLK2] " + tag + ": no skeleton"); return; }
        var skel = sa.skeleton;

        // Mosaic_* 槽位深度诊断
        foreach (var sl in skel.Slots.Items)
        {
            if (!sl.Data.Name.StartsWith("Mosaic", StringComparison.OrdinalIgnoreCase)) continue;
            var att2 = sl.Attachment;
            string line = "[MOSAIC] slot=" + sl.Data.Name
                + " att=" + (att2 == null ? "null" : att2.Name)
                + " slotA=" + sl.A.ToString("0.##")
                + " col=(" + sl.R.ToString("0.##") + "," + sl.G.ToString("0.##") + ","
                + sl.B.ToString("0.##") + "," + sl.A.ToString("0.##") + ")";
            Log.Add(line);
            if (att2 is Spine.MeshAttachment ma)
            {
                var reg = (att2 as Spine.IHasRendererObject)?.RendererObject as Spine.AtlasRegion;
                Log.Add("  region=" + (reg != null ? reg.name + "@" + reg.page.name : "?")
                    + " pageW=" + reg?.page?.width + " pageH=" + reg?.page?.height);
                float uMin = 9f, uMax = -9f, vMin = 9f, vMax = -9f;
                for (int i = 0; i + 1 < ma.UVs.Length; i += 2)
                {
                    uMin = Mathf.Min(uMin, ma.UVs[i]); uMax = Mathf.Max(uMax, ma.UVs[i]);
                    vMin = Mathf.Min(vMin, ma.UVs[i + 1]); vMax = Mathf.Max(vMax, ma.UVs[i + 1]);
                }
                Log.Add("  uvRange u=[" + uMin.ToString("0.####") + "," + uMax.ToString("0.####")
                    + "] v=[" + vMin.ToString("0.####") + "," + vMax.ToString("0.####") + "]");
                var mat = reg?.page?.rendererObject as Material;
                if (mat != null)
                {
                    var mt = mat.mainTexture as Texture2D;
                    Log.Add("  pageMat=" + mat.name + " shader=" + (mat.shader != null ? mat.shader.name : "?")
                        + " mainTex=" + (mt != null ? mt.name : "NULL") + " fmt=" + (mt != null ? mt.format.ToString() : "-")
                        + " size=" + (mt != null ? mt.width + "x" + mt.height : "-"));
                    if (mt != null && mt.isReadable && (mt.format == TextureFormat.RGBA32 || mt.format == TextureFormat.ARGB32))
                    {
                        var px = mt.GetPixels32();
                        int w = mt.width, h2 = mt.height;
                        long aSum = 0, cSum = 0; int cnt = 0;
                        int x0 = Mathf.Clamp((int)(uMin * w), 0, w - 1), x1 = Mathf.Clamp((int)(uMax * w), 0, w - 1);
                        int y0 = Mathf.Clamp((int)(vMin * h2), 0, h2 - 1), y1 = Mathf.Clamp((int)(vMax * h2), 0, h2 - 1);
                        for (int y = y0; y <= y1; y += 2)
                            for (int x = x0; x <= x1; x += 2)
                            {
                                var q = px[y * w + x]; aSum += q.a; cSum += Mathf.Max(q.r, Mathf.Max(q.g, q.b)); cnt++;
                            }
                        if (cnt > 0) Log.Add("  texSample: alphaMean=" + (aSum / cnt) + " maxRGBMean=" + (cSum / cnt));
                    }
                }
                Material custom = null;
                sa.CustomSlotMaterials.TryGetValue(sl, out custom);
                Log.Add("  customSlotMaterial=" + (custom == null ? "null(removed)" : custom.name));
            }
        }

        // SDA 图集页对象 + MeshRenderer 全部子材质
        Log.Add("[MOSAIC] CustomMaterialOverride.Count=" + sa.CustomMaterialOverride.Count);
        foreach (var kv in sa.CustomMaterialOverride)
            Log.Add("  CMO: " + (kv.Key != null ? kv.Key.name : "NULL") + " -> " + (kv.Value != null ? kv.Value.name : "NULL"));
        Log.Add("[MOSAIC] CustomSlotMaterials.Count=" + sa.CustomSlotMaterials.Count);
        foreach (var kv in sa.CustomSlotMaterials)
            Log.Add("  CSM: " + kv.Key.Data.Name + " -> " + (kv.Value != null ? kv.Value.name : "NULL"));
        var sda = sa.skeletonDataAsset;
        Log.Add("[MOSAIC] SDA=" + sda.name + " atlasAssets=" + sda.atlasAssets.Length);
        foreach (var aa in sda.atlasAssets)
        {
            var spa = aa as SpineAtlasAsset;
            if (spa == null) { Log.Add("  atlasAsset=" + aa.name + " (non-SpineAtlasAsset)"); continue; }
            var atlas = spa.GetAtlas();
            var pagesField = typeof(Spine.Atlas).GetField("Pages", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var pages = pagesField?.GetValue(atlas) as System.Collections.Generic.List<Spine.AtlasPage>;
            if (pages == null) { Log.Add("  atlas=" + spa.name + " pages 反射失败"); continue; }
            int pi = 0;
            foreach (var pg in pages)
            {
                var m = pg.rendererObject as Material;
                var mt = m != null ? m.mainTexture as Texture2D : null;
                Log.Add("  page[" + pi + "] name=" + pg.name + " mat=" + (m != null ? m.name : "NULL")
                    + " shader=" + (m != null && m.shader != null ? m.shader.name : "?")
                    + " tex=" + (mt != null ? mt.name + "/" + mt.format + "/" + mt.width + "x" + mt.height : "NULL"));
                pi++;
            }
        }
        var mr = sa.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            int si = 0;
            foreach (var m in mr.sharedMaterials)
            {
                if (m == null) { Log.Add("  submesh[" + si + "] NULL"); si++; continue; }
                var mt = m.mainTexture as Texture2D;
                int sb_ = -1;
                try { sb_ = m.GetInt("_SrcBlend"); } catch { }
                int db_ = -1;
                try { db_ = m.GetInt("_DstBlend"); } catch { }
                Log.Add("  submesh[" + si + "] mat=" + m.name + " shader=" + (m.shader != null ? m.shader.name : "?")
                    + " tex=" + (mt != null ? mt.name + "/" + mt.format : "NULL")
                    + " blend=(" + sb_ + "," + db_ + ")"
                    + " kwPMA=" + m.IsKeywordEnabled("SPINE_PMA") + " kwStraight=" + m.IsKeywordEnabled("_STRAIGHT_ALPHA_INPUT"));
                si++;
            }
        }

        // 二分渲染
        var backup = new Dictionary<Spine.Slot, Spine.Attachment>();
        foreach (var sl in skel.Slots.Items) backup[sl] = sl.Attachment;
        var groups = new (string, Func<string, bool>)[]
        {
            ("hide_mosaic", n => n.StartsWith("Mosaic", StringComparison.OrdinalIgnoreCase)),
            ("hide_jj", n => n.IndexOf("CJJ", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("FJJ", StringComparison.OrdinalIgnoreCase) >= 0),
            ("hide_vag", n => n.IndexOf("Vag", StringComparison.OrdinalIgnoreCase) >= 0),
            ("hide_slotNN", n => n.StartsWith("Slot_", StringComparison.Ordinal)),
        };
        foreach (var (name, pred) in groups)
        {
            foreach (var kv in backup) kv.Key.Attachment = pred(kv.Key.Data.Name) ? null : kv.Value;
            sa.LateUpdate();
            var st = s.Stage.Capture(withPng: true);
            var black = BlackBlob(st.png);
            File.WriteAllBytes(Path.Combine(OutDir, tag + "_" + name + ".png"), st.png);
            Log.Add("[BLK2] " + tag + "/" + name + ": black=" + black.count + " bbox=x[" + black.x0 + "," + black.x1 + "] y[" + black.y0 + "," + black.y1 + "]");
        }
        foreach (var kv in backup) kv.Key.Attachment = kv.Value;
        sa.LateUpdate();
    }

    struct Blob { public int count, x0, x1, y0, y1; }

    static Blob BlackBlob(byte[] png)
    {
        var tex = new Texture2D(2, 2);
        if (!tex.LoadImage(png)) { UnityEngine.Object.Destroy(tex); return default; }
        var px = tex.GetPixels32();
        int w = tex.width, h = tex.height;
        int count = 0, x0 = w, x1 = -1, y0 = h, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = px[y * w + x];
                if (c.r <= 8 && c.g <= 8 && c.b <= 8)
                {
                    count++;
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            }
        UnityEngine.Object.Destroy(tex);
        return new Blob { count = count, x0 = x0, x1 = x1, y0 = y0, y1 = y1 };
    }
}
