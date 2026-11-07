// 受控取证探针：实例化文字粒子 prefab（播放器同款回退管线），渲染到 PNG。
// 用法:
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod AlphaRingProbe.Run \
//     -logFile out/probe_ap.log -- --out D:/Unity/exp/out/verify_alpha/ptext.png --prefs ef61001,ef61005,ef61008
using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class AlphaRingProbe
{
    static string Next(string[] a, ref int i) { i++; return i < a.Length ? a[i] : null; }

    public static void Run()
    {
        var args = ParseAfterDashDash();
        string outPath = "D:/Unity/exp/out/verify_alpha/ptext.png";
        var prefs = new List<string> { "ef61001", "ef61005", "ef61008" };
        string bundlePath = "D:/Unity/exp/playerdata/bundles/particles_assets_all_7d76bf9cd88ffe9620a6e0aaefc498c2.bundle";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out") outPath = Next(args, ref i);
            else if (args[i] == "--prefs") prefs = new List<string>(Next(args, ref i).Split(','));
            else if (args[i] == "--bundle") bundlePath = Next(args, ref i);
        }

        var go = new GameObject("ProbeRoot");
        var cam = go.AddComponent<Camera>();
        cam.transform.position = new Vector3(0, 0, -10);
        cam.orthographic = true;
        cam.orthographicSize = 3f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.5f, 0.5f, 0.5f, 1f);   // 中灰底，黑环无所遁形

        // 加载 particles bundle（剥 1 字节前缀）
        var raw = File.ReadAllBytes(bundlePath);
        var data = raw;
        if (raw.Length > 8 && System.Text.Encoding.ASCII.GetString(raw, 1, 7) == "UnityFS")
        {
            data = new byte[raw.Length - 1];
            Array.Copy(raw, 1, data, 0, data.Length);
        }
        var bundle = AssetBundle.LoadFromMemory(data);
        Debug.Log($"[probe] bundle loaded, allNames={bundle.GetAllAssetNames().Length}");

        int spawned = 0;
        var roots = new List<GameObject>();
        foreach (var p in prefs)
        {
            var pf = bundle.LoadAsset<GameObject>($"Assets/ResourcesBuild/particles/{p}.prefab")
                  ?? bundle.LoadAsset<GameObject>(p);
            if (pf == null) { Debug.LogWarning($"[probe] prefab {p} 不存在"); continue; }
            var inst = UnityEngine.Object.Instantiate(pf, new Vector3(spawned * 2.2f - 2.2f, 0, 0), Quaternion.identity);
            FixParticles(inst);
            roots.Add(inst);
            spawned++;
            Debug.Log($"[probe] spawned {p}");
        }

        // 批量模式没有帧循环：手动推演粒子
        int psn = 0;
        foreach (var root in roots)
            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                psn++;
                var main = ps.main;
                var em = ps.emission;
                if (main.playOnAwake) ps.Play(true);
                var r = ps.GetComponent<ParticleSystemRenderer>();
                Debug.Log($"[probe] PS go={ps.gameObject.name} delay={main.startDelay.constant} dur={main.duration} emission={em.enabled} rate={em.rateOverTime.constant} burst={em.burstCount} mat={(r != null && r.sharedMaterials.Length > 0 ? r.sharedMaterials[0]?.name : null)}");
            }

        // 多时刻快照：0.05/0.15/0.25/0.35/0.45/0.6/0.8/1.0s
        double[] times = { 0.05, 0.15, 0.25, 0.35, 0.45, 0.6, 0.8, 1.0 };
        var rt = new RenderTexture(720, 480, 24);
        cam.targetTexture = rt;
        var tex = new Texture2D(720, 480, TextureFormat.RGBA32, false);
        foreach (var t in times)
        {
            foreach (var root in roots)
                foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
                    ps.Simulate((float)t, true, true);
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, 720, 480), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            var path = outPath.Replace(".png", $"_{t:0.00}s.png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Debug.Log($"[probe] 写出 {path}");
        }
        Debug.Log($"[probe] 完成（spawned={spawned} PS={psn}）");

        // --twice：模拟第二次打开剧本 —— 先按 CgPage.FixAllMaterialsInPlace 的真实行为
        // （Resources.FindObjectsOfTypeAll 全局扫描 + 就地换 Spine/Skeleton）污染内存里的
        // 粒子原始材质，再重新 Instantiate + 走 CgParticles 同款修复，看是否劣化。
        if (System.Array.IndexOf(args, "--twice") >= 0)
        {
            var spineFallback = Shader.Find("Spine/Skeleton");
            int polluted = 0;
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (m == null || m.shader == null || m.shader.isSupported) continue;
                if (TkfmPlayer.CgParticles.IsOriginalParticleMaterial(m)) continue;  // 修复后的 CgPage 行为
                m.shader = spineFallback;          // 与真实代码一致：不换贴图（按名字找 alpha_png 顶层会失败）
                polluted++;
            }
            Debug.Log($"[probe] 污染：就地换 Spine/Skeleton x{polluted}");

            var roots2 = new List<GameObject>();
            foreach (var p in prefs)
            {
                var pf = bundle.LoadAsset<GameObject>($"Assets/ResourcesBuild/particles/{p}.prefab")
                      ?? bundle.LoadAsset<GameObject>(p);
                if (pf == null) continue;
                var inst = UnityEngine.Object.Instantiate(pf, new Vector3(0, 0, 0), Quaternion.identity);
                FixParticles(inst);
                roots2.Add(inst);
            }
            foreach (var root in roots2)
                foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (ps.main.playOnAwake) ps.Play(true);
                    ps.Simulate(0.35f, true, true);
                }
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, 720, 480), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            var p2 = outPath.Replace(".png", "_2nd.png");
            File.WriteAllBytes(p2, tex.EncodeToPNG());
            Debug.Log($"[probe] 第二趟写出 {p2}");
        }
        EditorApplication.Exit(0);
    }

    // 与 CgParticles.FixUnsupportedShaders/FallbackTexFor 同款（加色回退 + 合成图）
    static void FixParticles(GameObject root)
    {
        var fb = Shader.Find("Legacy Shaders/Particles/Additive");
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        foreach (var r in renderers)
        {
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null || m.shader == null) continue;
                if (m.name.EndsWith("(fallback)", StringComparison.Ordinal)) continue;
                TkfmPlayer.CgParticles.RegisterOriginalParticleMaterial(m);   // 真实登记集
                // 修复后语义：登记过的原始材质无条件重建（不被 isSupported 跳过）
                var fixedMat = new Material(fb) { name = m.name + "(fallback)" };
                var compTex = LoadComposite(m.name);
                if (compTex != null) fixedMat.mainTexture = compTex;
                else if (m.HasProperty("_MainTex") && m.mainTexture is Texture2D t2) fixedMat.mainTexture = t2;
                else if (m.HasProperty("_Texture") && m.GetTexture("_Texture") is Texture2D t3) fixedMat.mainTexture = t3;
                if (m.HasProperty("_TintColor")) fixedMat.SetColor("_TintColor", m.GetColor("_TintColor"));
                if (m.HasProperty("_Color")) fixedMat.color = m.color;
                mats[i] = fixedMat;
                changed = true;
                Debug.Log($"[probe] 回退 {m.name}: {m.shader.name} -> {fb.name}（tex={fixedMat.mainTexture?.name}）");
            }
            if (changed) r.sharedMaterials = mats;
        }
    }

    static Texture2D LoadComposite(string matName)
    {
        var p = $"D:/Unity/exp/playerdata/alpha_png/particles/{matName}.png";
        if (!File.Exists(p)) return null;
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        tex.LoadImage(File.ReadAllBytes(p));
        tex.name = matName;
        return tex;
    }

    static string[] ParseAfterDashDash()
    {
        var ga = Environment.GetCommandLineArgs();
        int idx = Array.IndexOf(ga, "--");
        if (idx < 0) return Array.Empty<string>();
        var rest = new string[ga.Length - idx - 1];
        Array.Copy(ga, idx + 1, rest, 0, rest.Length);
        return rest;
    }
}
