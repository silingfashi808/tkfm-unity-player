// A/B 诊断：spine 运行时版本对照 + 区域/UV 正确性验证 + ETC1 alpha 合成
//
// 2026-10-31 更新：
//   1. 换到真正的 cg10092 bundle（游戏把 cg10092 的内容打进了 cg10009_assets_all_6ccd*.bundle，
//      prefab=cg10091/cg10092/cg10092_dmm，骨架=CG10009_01/02）。
//   2. 图集页是 ETC1 RGB(fmt=34) 无 alpha，真实透明度在 <page>_alpha 灰度贴图，
//      由材质 _AlphaTex 在 shader 里相乘。桌面编辑器的 Spine/Skeleton 不会启用
//      ETC1_EXTERNAL_ALPHA，所以这里按 work/tools/export_web.py 的同款逻辑在 CPU 端
//      合成回 RGBA（straight→PMA，配 Spine/Skeleton）。
//      设 AB_NOALPHA=1 可关掉合成，用于对照「缺 alpha = 不透明矩形」的旧缺陷。
//
// 用法：Unity.exe -batchmode -projectPath <proj> -executeMethod BundleAB.Run -logFile ... -quit

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class BundleAB
{
    const string BUNDLE = @"D:\Unity\exp\bundles\cg10009_assets_all_6ccdc2aa9eafe3cc50c4f2e89bd83c65.bundle";
    const string OUT_DIR = @"D:\Unity\exp\out";
    const int W = 720, H = 1600;

    static readonly StringBuilder SB = new StringBuilder();
    static string Tag;
    static bool ComposeAlpha => Environment.GetEnvironmentVariable("AB_NOALPHA") == null;
    static Dictionary<string, Texture2D> texMap;
    static Dictionary<string, Texture2D> composedCache;
    static int composedCount;
    static AssetBundle curAb;

    public static void Run()
    {
        Directory.CreateDirectory(OUT_DIR);
        // 标签由 -batchmode 的 projectPath 决定：p3800 / p3895
        var proj = Application.dataPath.Replace("/Assets", "");
        Tag = proj.Contains("p3895") ? "3895" : (proj.Contains("p3800") ? "3800" : "cur");

        Line($"=== BundleAB run  tag={Tag} proj={proj} unity={Application.unityVersion} composeAlpha={ComposeAlpha}");
        Fingerprint();

        var bytes = File.ReadAllBytes(BUNDLE);
        if (bytes.Length > 8 && Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS")
        {
            var b = new byte[bytes.Length - 1];
            Buffer.BlockCopy(bytes, 1, b, 0, b.Length);
            bytes = b;
        }
        var tmp = Path.Combine(Path.GetTempPath(), "ab_" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(tmp, bytes);
        var ab = AssetBundle.LoadFromFile(tmp);
        if (ab == null) { Line("LOAD FAILED"); return; }
        try
        {
            curAb = ab;
            BuildTexMap(ab);
            Work(ab);
        }
        catch (Exception e) { Line("异常: " + e); }
        finally { ab.Unload(true); File.Delete(tmp); }

        File.WriteAllText(Path.Combine(OUT_DIR, $"ab_{Tag}.txt"), SB.ToString(), new UTF8Encoding(false));
        Debug.Log("[AB] done " + Tag);
    }

    // ---------------------------------------------------------------- 指纹

    static void Fingerprint()
    {
        foreach (var f in new[] { "Atlas.cs", "SkeletonBinary.cs", "AttachmentLoader.cs", "SkeletonJson.cs" })
        {
            var p = Path.Combine(Application.dataPath, "Spine", "Runtime", "spine-csharp", f);
            if (!File.Exists(p)) { Line($"  fp {f} = (missing)"); continue; }
            using var md5 = MD5.Create();
            var h = string.Concat(md5.ComputeHash(File.ReadAllBytes(p)).Select(x => x.ToString("x2")));
            Line($"  fp spine-csharp/{f} = {h}");
        }
    }

    // ------------------------------------------------- ETC1 alpha 合成（对齐 export_web.py）

    static void BuildTexMap(AssetBundle ab)
    {
        texMap = new Dictionary<string, Texture2D>();
        var all = ab.LoadAllAssets();
        foreach (var o in all)
        {
            var t = o as Texture2D;
            if (t != null && !texMap.ContainsKey(t.name)) texMap[t.name] = t;
        }
        var texNames = string.Join(",", texMap.Keys.Take(6));
        Line($"  LoadAllAssets={all.Length} texmap={texMap.Count} _alpha={texMap.Keys.Count(n => n.EndsWith("_alpha"))} 样例:[{texNames}]");
        composedCache = new Dictionary<string, Texture2D>();
    }

    const string ALPHA_TEX_DIR = @"D:\Unity\exp\out\alpha_tex";

    // 从磁盘加载 Python 预合成的 RGBA 页（export_web.py 同款逻辑：ETC1 RGB + <page>_alpha 灰度）。
    // 关键：游戏是「直通 alpha」管线（自制 Spine/RGBA/Skeleton RGBA：straight 纹理，
    // 混合对 RGB 不预乘），半透明部件（红晕/汗/雾）RGB 保持原值才够鲜艳。
    // Spine/Skeleton 的混合因子是 One/OneMinusSrcAlpha，喂 straight 纹理即等价于游戏表现。
    // 设 AB_PMA=1 可切回预乘对照（会把红晕压暗发灰——旧缺陷现象）。
    static Texture2D GetComposed(Texture2D rgb, Material m)
    {
        if (rgb == null) return null;
        if (composedCache.TryGetValue(rgb.name, out var cached)) return cached;

        Texture2D result = rgb;
        var png = Path.Combine(ALPHA_TEX_DIR, rgb.name + ".png");
        bool pma = Environment.GetEnvironmentVariable("AB_PMA") == "1";
        if (ComposeAlpha && File.Exists(png))
        {
            try
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                bool ok = tex.LoadImage(File.ReadAllBytes(png));
                tex.name = rgb.name + (pma ? "_pma" : "_straight");
                if (pma)
                {
                    var px = tex.GetPixels32();
                    var dst = new Color32[px.Length];
                    for (int i = 0; i < px.Length; i++)
                    {
                        byte av = px[i].a;
                        dst[i] = new Color32(
                            (byte)((px[i].r * av + 127) / 255),
                            (byte)((px[i].g * av + 127) / 255),
                            (byte)((px[i].b * av + 127) / 255),
                            av);
                    }
                    tex.SetPixels32(dst);
                }
                tex.Apply(true, false);
                composedCount++;
                Line($"  [alpha] {rgb.name} <- {Path.GetFileName(png)} ok={ok} mode={(pma ? "PMA" : "STRAIGHT")} {tex.width}x{tex.height}");
                result = tex;
            }
            catch (Exception e) { Line($"  [alpha] {rgb.name} 合成失败: {e.Message}"); }
        }
        else if (ComposeAlpha)
        {
            Line($"  [alpha] {rgb.name}: 无预合成PNG（{Path.GetFileName(png)}），保留原纹理");
        }
        composedCache[rgb.name] = result;
        return result;
    }

    // ------------------------------------------------- 红晕诊断（cg10092 专用）

    // cheek 区域在页内的 UV 矩形（Unity v 翻转后）；px/py = 晕形内部的高alpha采样点（GetPixel 自底向上 y）
    static readonly (string page, float u0, float u1, float v0, float v1, int px, int py)[] CheekRects =
    {
        ("CG10009_02",  2f/2048,  485f/2048, 1-2035f/2048, 1-1862f/2048, 1512, 1848), // Face_Cheek_03 内部
        ("CG10009_022", 1833f/2048, 2016f/2048, 1-1538f/2048, 1-1035f/2048, 1833, 1012), // Face_Cheek_02 内部
    };

    static void Diagnose(GameObject go)
    {
        Line("  [diag] ---- 红晕诊断 ----");
        // 1) 材质/纹理实际状态（按材质名匹配页；合成纹理经 LoadImage 名字为空，所以不能按纹理名匹配）
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || r.gameObject.name != "CG") continue;
            var ms = r.sharedMaterials;
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i] == null) continue;
                var mt = ms[i].mainTexture as Texture2D;
                if (mt == null) continue;
                foreach (var cr in CheekRects)
                {
                    if (!(ms[i].name != null && ms[i].name.Contains(cr.page))) continue;
                    var c = mt.GetPixel(cr.px, cr.py);
                    Line($"  [diag] submesh[{i}] mat={ms[i].name} texName=\"{mt.name}\" fmt={mt.format} " +
                         $"采样({cr.px},{cr.py})=({c.r:F2},{c.g:F2},{c.b:F2},{c.a:F2})");
                }
            }
        }
        // 材质->纹理名映射总表（定位错配）
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || r.gameObject.name != "CG") continue;
            var ms = r.sharedMaterials;
            for (int i = 0; i < ms.Length; i++)
                if (ms[i] != null && ms[i].mainTexture != null)
                    Line($"  [diag] MAP submesh[{i}] mat={ms[i].name} -> tex=\"{ms[i].mainTexture.name}\"");
        }
        // 2) 顶点色：落在 cheek UV 矩形内的顶点
        foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf == null || mf.sharedMesh == null || mf.gameObject.name != "CG") continue;
            var mesh = mf.sharedMesh;
            var rr = mf.GetComponent<Renderer>();
            var ms = rr != null ? rr.sharedMaterials : new Material[0];
            var uvs = mesh.uv; var cols = mesh.colors32;
            Line($"  [diag] mesh submesh={mesh.subMeshCount} 材质数={ms.Length} 顶点={uvs.Length}");
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var matName = s < ms.Length && ms[s] != null ? ms[s].name : "null";
                var idx = mesh.GetIndices(s);
                int hit = 0; Color32 acc = default; int addA0 = 0;
                foreach (var vi in idx)
                {
                    if (vi >= uvs.Length) continue;
                    var uv = uvs[vi];
                    foreach (var cr in CheekRects)
                    {
                        if (uv.x >= cr.u0 && uv.x <= cr.u1 && uv.y >= cr.v0 && uv.y <= cr.v1)
                        {
                            hit++; acc = cols[vi];
                            if (cols[vi].a == 0) addA0++;
                            break;
                        }
                    }
                }
                if (hit > 0)
                    Line($"  [diag] submesh[{s}] mat={matName} cheek顶点={hit}/{idx.Length} 顶点色样本=({acc.r},{acc.g},{acc.b},{acc.a}) a=0个数={addA0}");
            }
        }
        // 3) 隔离渲染：只留 cheek 槽位（ExposedList<T> 不实现 IList，用 Items+Count 反射）
        var skelAnim = go.GetComponentsInChildren<Component>(true)
                         .FirstOrDefault(c => c != null && c.GetType().Name == "SkeletonAnimation");
        if (skelAnim != null)
        {
            var skel = skelAnim.GetType().GetField("skeleton")?.GetValue(skelAnim);
            object slotsObj = skel?.GetType().GetField("slots", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(skel);
            int kept = 0, nulled = 0;
            if (slotsObj != null)
            {
                var st = slotsObj.GetType();
                int count = Convert.ToInt32(st.GetField("Count")?.GetValue(slotsObj) ?? st.GetProperty("Count")?.GetValue(slotsObj) ?? 0);
                var items = st.GetField("Items")?.GetValue(slotsObj) as Array;
                for (int i = 0; items != null && i < count; i++)
                {
                    var s = items.GetValue(i);
                    if (s == null) continue;
                    var sd = s.GetType().GetField("data", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(s);
                    var nm = sd?.GetType().GetProperty("Name")?.GetValue(sd) as string;
                    if (nm == "Slot_01" || nm == "Slot_02" || nm == "Slot_03") { kept++; continue; }
                    var prop = s.GetType().GetProperty("Attachment");
                    if (prop != null && prop.CanWrite) { prop.SetValue(s, null); nulled++; }
                }
            }
            Line($"  [diag] 槽位隔离: slots={slotsObj?.GetType().Name ?? "null"} 保留cheek={kept} 置空={nulled}");
            try { skelAnim.GetType().GetMethod("LateUpdate", Type.EmptyTypes)?.Invoke(skelAnim, null); } catch { }
            var rs = go.GetComponentsInChildren<Renderer>(true).Where(r => r != null && r.gameObject.activeInHierarchy).ToList();
            Shot(go, rs, "diag_cheek", "diag");
        }
    }

    // ---------------------------------------------------------------- 主体

    static void Work(AssetBundle ab)
    {
        var prefabs = ab.LoadAllAssets(typeof(GameObject)).Cast<GameObject>().Where(g => g != null)
                        .OrderBy(g => g.name).ToList();
        Line($"prefab: {string.Join(", ", prefabs.Select(p => p.name))}");

        foreach (var p in prefabs)
        {
            var go = UnityEngine.Object.Instantiate(p);
            Line("");
            Line($"---- prefab {p.name} ----");
            try { Inspect(go); Render(go, p.name); if (p.name == "cg10092") Diagnose(go); }
            catch (Exception e) { Line("  " + e); }
            UnityEngine.Object.DestroyImmediate(go);
        }
        Line($"  composed alpha textures: {composedCount}");
    }

    static void Inspect(GameObject go)
    {
        foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            var tn = c.GetType().Name;
            if (tn != "SkeletonAnimation" && tn != "SkeletonRenderer") continue;

            var sda = c.GetType().GetField("skeletonDataAsset", BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(c);
            Line($"  {tn} on [{c.gameObject.name}] sda={(sda == null ? "NULL" : ((UnityEngine.Object)sda).name)}");
            if (sda == null) continue;

            var af = sda.GetType().GetField("atlasAssets", BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            if (af?.GetValue(sda) is IList atlases)
            {
                foreach (var a in atlases)
                {
                    if (a == null) { Line("   atlasAssets 含 null"); continue; }
                    var atlas = a.GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(a, null);
                    if (atlas == null) { Line("   GetAtlas=null"); continue; }
                    var at = atlas.GetType();
                    var pages = at.GetField("Pages")?.GetValue(atlas) as IList
                                ?? at.GetProperty("Pages")?.GetValue(atlas) as IList;
                    Line($"   atlas [{(a as UnityEngine.Object)?.name ?? a.GetType().Name}] pages={(pages?.Count ?? -1)}");

                    if (pages != null)
                        for (int i = 0; i < pages.Count; i++)
                        {
                            var pg = pages[i];
                            var tex = pg.GetType().GetField("rendererObject")?.GetValue(pg);
                            var mt = (tex as Material)?.mainTexture;
                            Line($"     PAGE[{i}] name={F(pg, "name")} size={F(pg, "width")}x{F(pg, "height")} tex={(mt == null ? "null" : mt.name + " " + mt.width + "x" + mt.height)}");
                        }
                }
            }

            var get = sda.GetType().GetMethod("GetSkeletonData", new[] { typeof(bool) });
            object data = null;
            try { data = get?.Invoke(sda, new object[] { false }); } catch (Exception e) { Line("   GetSkeletonData: " + (e.InnerException ?? e).Message); }
            if (data != null)
            {
                var dt = data.GetType();
                Line($"   bones={C(dt, data, "Bones")} slots={C(dt, data, "Slots")} skins={C(dt, data, "Skins")} anims={C(dt, data, "Animations")} events={C(dt, data, "Events")}");
            }
            try { c.GetType().GetMethod("Initialize", new[] { typeof(bool) })?.Invoke(c, new object[] { true }); } catch { }
            try { c.GetType().GetMethod("LateUpdate", Type.EmptyTypes)?.Invoke(c, null); } catch { }
        }

        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null) continue;
            var ms = r.sharedMaterials;
            var desc = ms.Select((m, i) => $"{i}:{(m == null ? "null" : m.name + "->" + (m.mainTexture == null ? "null" : m.mainTexture.name))}");
            Line($"  R [{r.gameObject.name}] submesh={ms.Length} mats=" + string.Join(" | ", desc));
        }
        foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
        { try { ps.Play(); ps.Simulate(1.2f, true, true); } catch { } }
    }

    static void Render(GameObject go, string name)
    {
        var renderers = go.GetComponentsInChildren<Renderer>(true).Where(r => r != null).ToList();
        Shot(go, renderers, name, "full");

        var spineSet = new HashSet<GameObject>();
        foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            var tn = c.GetType().Name;
            if (tn == "SkeletonAnimation" || tn == "SkeletonRenderer") spineSet.Add(c.gameObject);
        }
        foreach (var r in renderers)
        {
            bool isSpine = false;
            for (var t = r.transform; t != null; t = t.parent) if (spineSet.Contains(t.gameObject)) { isSpine = true; break; }
            if (!isSpine) r.gameObject.SetActive(false);
        }
        foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true)) ps.gameObject.SetActive(false);
        Shot(go, go.GetComponentsInChildren<Renderer>(true).Where(r => r != null && r.gameObject.activeInHierarchy).ToList(), name, "spine");
    }

    static void Shot(GameObject go, List<Renderer> rs, string name, string tag)
    {
        var b = new Bounds(Vector3.zero, Vector3.zero);
        bool has = false;
        foreach (var r in rs) { if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds); }

        var camGo = new GameObject("C");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.1f, 0.1f, 0.12f, 1f);
        cam.orthographic = true; cam.nearClipPlane = 0.01f; cam.farClipPlane = 5000f;
        if (has && b.size.sqrMagnitude > 1e-4f)
        {
            cam.orthographicSize = Mathf.Max(b.extents.y, b.extents.x * H / (float)W) * 1.08f;
            camGo.transform.position = new Vector3(b.center.x, b.center.y, b.min.z - 100f);
        }
        else { cam.orthographicSize = 800f; camGo.transform.position = new Vector3(0, 0, -500f); }

        // 不支持的 shader 换成 Spine/Skeleton（PMA）；同时把 ETC1 RGB 页换成 CPU 合成的 PMA RGBA
        var fallback = Shader.Find("Spine/Skeleton");
        foreach (var r in rs)
        {
            var ms = r.sharedMaterials; bool ch = false;
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i] == null) continue;
                var m = ms[i];
                if (m.shader == null || !m.shader.isSupported)
                {
                    if (fallback == null) continue;
                    m = new Material(m) { shader = fallback };
                    ch = true;
                }
                var mt = m.HasProperty("_MainTex") ? m.mainTexture as Texture2D : null;
                if (mt != null)
                {
                    var comp = GetComposed(mt, m);
                    if (comp != mt) { m.mainTexture = comp; ch = true; }
                }
                ms[i] = m;
            }
            if (ch) r.sharedMaterials = ms;
        }

        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
        rt.Create(); cam.targetTexture = rt; cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply();
        RenderTexture.active = null;
        var px = tex.GetPixels32();
        int painted = px.Count(c => Math.Abs(c.r - 26) > 8 || Math.Abs(c.g - 26) > 8 || Math.Abs(c.b - 31) > 8);
        int magenta = px.Count(c => c.r > 200 && c.g < 60 && c.b > 200);
        Line($"  [{tag}] painted={painted}({painted * 100.0 / px.Length:F1}%) magenta={magenta} bounds={(has ? b.size.ToString() : "none")}");
        File.WriteAllBytes(Path.Combine(OUT_DIR, $"ab{Tag}_{name}_{tag}.png"), tex.EncodeToPNG());
        cam.targetTexture = null;
        UnityEngine.Object.DestroyImmediate(camGo);
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(tex);
    }

    // 反射小工具：字段优先，属性兜底；ExposedList 的 Count 是字段
    static string F(object o, string n)
    {
        if (o == null) return "?";
        var t = o.GetType();
        var f = t.GetField(n); if (f != null) return Convert.ToString(f.GetValue(o));
        var q = t.GetField("_" + n); if (q != null) return Convert.ToString(q.GetValue(o));
        var p = t.GetProperty(n); if (p != null) return Convert.ToString(p.GetValue(o));
        return "?";
    }
    static int I(object o, string n) { var s = F(o, n); return int.TryParse(s, out var v) ? v : -1; }
    static float Fl(object o, string n) { var s = F(o, n); return float.TryParse(s, out var v) ? v : float.NaN; }
    static int C(Type t, object o, string n)
    {
        var v = t.GetProperty(n)?.GetValue(o) ?? t.GetField(n)?.GetValue(o);
        if (v == null) return -1;
        var cf = v.GetType().GetField("Count");
        if (cf != null && cf.GetValue(v) is int i) return i;
        var cp = v.GetType().GetProperty("Count");
        if (cp != null && cp.GetValue(v) is int j) return j;
        return -1;
    }

    static void Line(string s) { SB.AppendLine(s); Debug.Log("[AB] " + s); }
}
