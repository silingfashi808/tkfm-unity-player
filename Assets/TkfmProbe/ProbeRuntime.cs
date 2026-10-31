// 简易 APK 运行时探针：资源解密（1 字节前缀剥离）+ 游戏 bundle 加载 + spine CG 渲染 + 数值自检。
//
// 目标：在真机上验证 p3895（修补版 spine-csharp 3.8）能否按桌面 ab3/post_alpha 同款管线渲染 cg10092，
// 并把设备侧差异（shader 支持度、alpha 处理、性能）全部落日志。
//
// 管线（与桌面 BundleAB.cs / ab3 终版一致）：
//   StreamingAssets/cg10009.bundle（原样带 1 字节前缀）→ 内存剥离 → AssetBundle.LoadFromMemory
//   → Instantiate prefab cg10092 → 材质双模处理：
//       A) 游戏 shader 在设备上 supported → 原样保留（检查 _AlphaTex，缺则用 bundle 内 <page>_alpha 补）
//       B) 不 supported → 换 Spine/Skeleton + StreamingAssets/alpha_tex/<page>.png（straight RGBA，桌面已验证）
//   → 播 Act_01（无则第一个动画，loop）→ 2s/10s 两帧数值自检（覆盖率/品红/均值）+ 存 PNG。
//
// 全部输出：Debug.Log("[PROBE] ...") + persistentDataPath/probe_report.txt（logcat 丢了也能 adb pull）。
// 本脚本禁止引用 UnityEditor（要打进 player）。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public class ProbeRuntime : MonoBehaviour
{
    const string BundleFile = "cg10009.bundle";
    const string PrefabName = "cg10092";
    const string AnimName = "Act_01";

    readonly StringBuilder report = new StringBuilder();
    string reportPath;
    GameObject cgGo;
    Camera cam;
    Text hud;
    string lastError = "-";
    int errorCount;
    float nextFpsLog;
    int frames;
    float fpsWindowStart;
    int shotIndex;

    void Awake()
    {
        reportPath = Path.Combine(Application.persistentDataPath, "probe_report.txt");
        Application.logMessageReceived += OnLog;
    }

    void OnDestroy() { Application.logMessageReceived -= OnLog; }

    void OnLog(string condition, string stackTrace, LogType type)
    {
        if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
        {
            errorCount++;
            lastError = type + ": " + condition;
            if (!string.IsNullOrEmpty(stackTrace)) lastError += "\n  at " + FirstLine(stackTrace);
            Append("ERROR " + lastError + "\n" + stackTrace);
        }
    }

    static string FirstLine(string s)
    {
        int i = s.IndexOf('\n');
        return i > 0 ? s.Substring(0, i).Trim() : s.Trim();
    }

    void Start()
    {
        var camGo = new GameObject("ProbeCam");
        cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.1f, 0.1f, 0.12f, 1f);
        cam.orthographic = true;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = 5000f;
        cam.orthographicSize = 800f;
        cam.transform.position = new Vector3(0, 0, -500f);
        cam.tag = "MainCamera";

        BuildHud();
        Log($"=== ProbeRuntime start === pkg={Application.identifier} unity={Application.unityVersion} " +
            $"device={SystemInfo.deviceModel} api={SystemInfo.operatingSystem} gpu={SystemInfo.graphicsDeviceName} " +
            $"gfxAPI={SystemInfo.graphicsDeviceType} mem={SystemInfo.systemMemorySize}MB");
        Log($"reportPath={reportPath}");
        StartCoroutine(LoadAndRender());
    }

    void BuildHud()
    {
        var canvasGo = new GameObject("HudCanvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(720, 1600);
        canvasGo.AddComponent<GraphicRaycaster>();

        // 必须显式给 RectTransform：new GameObject 默认只有 Transform，GetComponent<RectTransform> 会是 null
        var textGo = new GameObject("HudText", typeof(RectTransform));
        textGo.transform.SetParent(canvasGo.transform, false);
        var rt = textGo.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0, 1);
        rt.anchorMax = new Vector2(0, 1);
        rt.pivot = new Vector2(0, 1);
        rt.anchoredPosition = new Vector2(10, -10);
        rt.sizeDelta = new Vector2(700, 600);
        hud = textGo.AddComponent<Text>();
        hud.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (hud.font == null) hud.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        hud.fontSize = 26;
        hud.color = Color.white;
        hud.horizontalOverflow = HorizontalWrapMode.Overflow;
        hud.verticalOverflow = VerticalWrapMode.Overflow;
        hud.supportRichText = false;
        hud.text = "tkfm probe booting...";
    }

    // ------------------------------------------------------------ 资源读取

    IEnumerator LoadBytes(string relativePath, Action<byte[]> done, Action<string> fail)
    {
        string uri;
        if (relativePath.StartsWith("http") || relativePath.StartsWith("jar:"))
            uri = relativePath;
        else if (Application.platform == RuntimePlatform.Android)
            uri = Application.streamingAssetsPath + "/" + relativePath;
        else
            uri = "file:///" + Path.Combine(Application.streamingAssetsPath, relativePath).Replace('\\', '/');

        using (var req = UnityWebRequest.Get(uri))
        {
            yield return req.SendWebRequest();
            if (req.isNetworkError || req.isHttpError || req.downloadHandler.data == null)
                fail($"{uri} -> {req.error} ({req.responseCode})");
            else
                done(req.downloadHandler.data);
        }
    }

    IEnumerator LoadAndRender()
    {
        byte[] data = null;
        yield return LoadBytes(BundleFile, b => data = b, e => Log("FAIL 读bundle: " + e));
        if (data == null) { FailState("bundle 读取失败"); yield break; }
        Log($"bundle bytes={data.Length} head={Hex(data, 8)}");

        // ---- 资源解密：1 字节前缀
        if (data.Length > 8 && Encoding.ASCII.GetString(data, 1, 7) == "UnityFS")
        {
            var b = new byte[data.Length - 1];
            Buffer.BlockCopy(data, 1, b, 0, b.Length);
            data = b;
            Log("decrypt: 1-byte prefix stripped -> UnityFS ok");
        }
        else
        {
            Log("decrypt: 未见 1 字节前缀（head 不含 UnityFS@1），按原样加载");
        }

        // ---- bundle 加载
        AssetBundle ab = null;
        try { ab = AssetBundle.LoadFromMemory(data); }
        catch (Exception e) { Log("LoadFromMemory 异常: " + e); }
        if (ab == null) { FailState("AssetBundle.LoadFromMemory 失败"); yield break; }
        var names = ab.GetAllAssetNames();
        Log($"bundle loaded: assets={names.Length} names=[{string.Join(",", names.Take(8))}]");

        // ---- prefab 实例化
        // 注意：这个 bundle 的名字表只有根 prefab，纹理/材质/TextAsset 全是引用对象（LoadAllAssets<T> 拿不到），
        // 必须用 LoadAllAssets<GameObject> 再按名挑（与桌面 BundleAB.cs 一致）。
        var prefabs = ab.LoadAllAssets<GameObject>();
        Log($"prefabs=[{string.Join(",", prefabs.Select(p => p.name))}]");
        var prefab = prefabs.FirstOrDefault(p => p.name == PrefabName)
                  ?? prefabs.FirstOrDefault(p => p.name.Contains(PrefabName))
                  ?? prefabs.FirstOrDefault();
        if (prefab == null) { FailState("bundle 内无 GameObject prefab"); yield break; }
        cgGo = Instantiate(prefab);
        Log($"instantiated prefab={prefab.name}");

        InspectSkeleton(cgGo);
        yield return StartCoroutine(FixMaterials());

        PlayAnimation(cgGo);

        yield return new WaitForSeconds(0.3f);
        FitCamera();

        yield return new WaitForSeconds(1.7f);
        yield return StartCoroutine(SelfCheck("t2"));
        yield return new WaitForSeconds(8f);
        yield return StartCoroutine(SelfCheck("t10"));
        Log("=== self-check 完成；持续运行中（FPS 每 5s）===");
    }

    // ------------------------------------------------------------ 材质

    IEnumerator FixMaterials()
    {
        var fallback = Shader.Find("Spine/Skeleton");
        int swapped = 0, kept = 0, alphaFixed = 0;
        var renderers = cgGo.GetComponentsInChildren<Renderer>(true);

        foreach (var r in renderers)
        {
            if (r == null) continue;
            var ms = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < ms.Length; i++)
            {
                var m = ms[i];
                if (m == null) { Log($"  mat[{i}] null"); continue; }
                var sh = m.shader;
                bool supported = sh != null && sh.isSupported;
                Log($"  mat[{i}] {m.name} shader={(sh == null ? "NULL" : sh.name)} supported={supported}");

                if (!supported)
                {
                    if (fallback == null) { Log("    无 Spine/Skeleton 可用，跳过"); continue; }
                    var nm = new Material(m) { shader = fallback, hideFlags = HideFlags.DontSave };
                    var mt = nm.HasProperty("_MainTex") ? nm.mainTexture as Texture2D : null;
                    if (mt != null)
                    {
                        byte[] png = null;
                        yield return LoadBytes("alpha_tex/" + mt.name + ".png",
                            b => png = b, e => Log("    [alpha] 无预合成 " + mt.name + ": " + e));
                        if (png != null)
                        {
                            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                            if (tex.LoadImage(png)) { tex.name = mt.name + "_straight"; tex.Apply(true, false); nm.mainTexture = tex; }
                        }
                        else
                        {
                            Log($"    [alpha] {mt.name} 无预合成PNG，保留 RGB（会不透明）");
                        }
                    }
                    ms[i] = nm;
                    changed = true;
                    swapped++;
                    continue;
                }

                // 游戏 shader supported：检查 _AlphaTex（游戏管线 = RGB×_AlphaTex）
                if (m.HasProperty("_AlphaTex"))
                {
                    var at = m.GetTexture("_AlphaTex");
                    if (at == null)
                    {
                        var main = m.mainTexture;
                        var key = (main != null ? main.name : m.name) + "_alpha";
                        if (main == null && m.name.Contains("_"))
                        {
                            var tail = m.name.Substring(m.name.LastIndexOf('_') + 1);
                            key = tail + "_alpha";
                        }
                        // bundle 引用对象不在名字表里；实例化后已驻留内存，用 FindObjectsOfTypeAll 找
                        Texture2D gray = null;
                        foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>())
                            if (t != null && t.name == key) { gray = t; break; }
                        if (gray != null)
                        {
                            m.SetTexture("_AlphaTex", gray);
                            m.EnableKeyword("SPINE_ALPHA_TEXTURE");
                            m.EnableKeyword("_ALPHATEXTURE_ON");
                            alphaFixed++;
                            changed = true;
                            Log($"    _AlphaTex 补 {key} ok");
                        }
                        else
                        {
                            Log($"    _AlphaTex 缺失且内存中无 {key}");
                        }
                    }
                    else
                    {
                        Log($"    _AlphaTex 已由材质自带: {at.name}");
                    }
                }
                kept++;
            }
            if (changed) r.sharedMaterials = ms;
        }
        Log($"FixMaterials: 游戏shader保留={kept} 换Spine/Skeleton={swapped} _AlphaTex补={alphaFixed}");
        HudLine($"shader: game={kept} fallback={swapped} alphaFix={alphaFixed}");
    }

    // ------------------------------------------------------------ 骨骼/动画

    void InspectSkeleton(GameObject go)
    {
        foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            var tn = c.GetType().Name;
            if (tn != "SkeletonAnimation" && tn != "SkeletonRenderer") continue;
            Log($"spine: {tn} on [{c.gameObject.name}]");
            try
            {
                var sda = c.GetType().GetField("skeletonDataAsset").GetValue(c) as UnityEngine.Object;
                Log($"  sda={(sda == null ? "NULL" : sda.name)}");
            }
            catch (Exception e) { Log("  sda 反射失败: " + e.Message); }
        }
    }

    void PlayAnimation(GameObject go)
    {
        foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            if (c == null || c.GetType().Name != "SkeletonAnimation") continue;
            var t = c.GetType();
            try
            {
                // 运行时实例化的 prefab 未必走过 Initialize；桌面 BundleAB.Inspect 也是先 Initialize 再动骨架
                try { t.GetMethod("Initialize", new[] { typeof(bool) })?.Invoke(c, new object[] { true }); } catch { }
                try { t.GetMethod("LateUpdate", Type.EmptyTypes)?.Invoke(c, null); } catch { }

                var skeleton = t.GetField("skeleton")?.GetValue(c);
                if (skeleton == null) { Log("PlayAnim: skeleton 为 null（Initialize 失败？）"); return; }
                var st = skeleton.GetType();
                var data = st.GetProperty("Data")?.GetValue(skeleton)
                        ?? st.GetField("data")?.GetValue(skeleton);
                Log($"PlayAnim: skeleton={st.Name} data={(data == null ? "NULL" : data.GetType().Name)}");
                var animsRaw = data?.GetType().GetProperty("Animations")?.GetValue(data)
                         ?? data?.GetType().GetField("animations")?.GetValue(data);
                // spine 的 ExposedList<T> 不实现 IList，必须按 Count 字段 + Items 字段反射（桌面 BundleAB 同款坑）
                Array animItems = null; int animCount = 0;
                if (animsRaw != null)
                {
                    var lt = animsRaw.GetType();
                    var cntObj = lt.GetField("Count")?.GetValue(animsRaw) ?? lt.GetProperty("Count")?.GetValue(animsRaw, null);
                    animCount = Convert.ToInt32(cntObj);
                    animItems = lt.GetField("Items")?.GetValue(animsRaw) as Array;
                }
                if (animItems == null || animCount == 0)
                {
                    Log($"PlayAnim: 动画列表空/未取到 (raw={(animsRaw == null ? "null" : animsRaw.GetType().Name + " count=" + animCount)})");
                    return;
                }
                var names = new List<string>();
                var animObjs = new List<object>();
                for (int i = 0; i < animCount && i < animItems.Length; i++)
                {
                    var a = animItems.GetValue(i);
                    if (a == null) continue;
                    animObjs.Add(a);
                    names.Add(a.GetType().GetProperty("Name")?.GetValue(a) as string);
                }
                Log("PlayAnim: anims=" + string.Join(",", names));

                string pick = names.Contains(AnimName) ? AnimName : names[0];
                var state = t.GetField("state")?.GetValue(c);
                if (state == null) { Log("PlayAnim: state 为 null（未 Initialize？）"); return; }
                var set = state.GetType().GetMethod("SetAnimation", new[] { typeof(int), typeof(Spine.Animation), typeof(bool) })
                        ?? state.GetType().GetMethod("SetAnimation", new[] { typeof(int), typeof(string), typeof(bool) });
                object[] args = set.GetParameters()[1].ParameterType == typeof(string)
                    ? new object[] { 0, pick, true }
                    : new object[] { 0, animObjs[names.IndexOf(pick)], true };
                var track = set.Invoke(state, args);
                Log($"PlayAnim: SetAnimation(0,{pick},true) ok track={(track != null)}");
                HudLine("anim: " + pick);
                return;
            }
            catch (Exception e) { Log("PlayAnim 异常: " + e); }
        }
        Log("PlayAnim: 未找到 SkeletonAnimation");
    }

    // ------------------------------------------------------------ 相机/自检

    void FitCamera()
    {
        var rs = cgGo.GetComponentsInChildren<Renderer>(false);
        if (rs.Length == 0) { Log("FitCamera: 无激活 renderer"); return; }
        var b = rs[0].bounds;
        foreach (var r in rs) { if (r != null) b.Encapsulate(r.bounds); }
        // 与自检 RT（720x1600）一致，而不是设备屏幕比例——否则取景框和桌面基线对不上
        const float W = 720f, H = 1600f;
        cam.orthographicSize = Mathf.Max(b.extents.y, b.extents.x * H / W) * 1.08f;
        cam.transform.position = new Vector3(b.center.x, b.center.y, b.min.z - 100f);
        Log($"FitCamera: bounds={b.size} orthoSize={cam.orthographicSize:F1} frame={W}x{H}");
        HudLine($"bounds {b.size.x:F0}x{b.size.y:F0}x{b.size.z:F0}");
    }

    IEnumerator SelfCheck(string tag)
    {
        const int W = 720, H = 1600;
        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        cam.targetTexture = null;

        var px = tex.GetPixels32();
        int painted = 0, magenta = 0;
        long rSum = 0, gSum = 0, bSum = 0;
        var bg = new Color32(26, 26, 31, 255);
        foreach (var c in px)
        {
            if (Mathf.Abs(c.r - bg.r) > 8 || Mathf.Abs(c.g - bg.g) > 8 || Mathf.Abs(c.b - bg.b) > 8) painted++;
            if (c.r > 200 && c.g < 60 && c.b > 200) magenta++;
            rSum += c.r; gSum += c.g; bSum += c.b;
        }
        int n = px.Length;
        float paintedPct = painted * 100f / n;
        Log($"[selfcheck:{tag}] painted={painted}({paintedPct:F1}%) magenta={magenta} " +
            $"meanRGB=({rSum / n},{gSum / n},{bSum / n}) errors={errorCount}");

        var png = tex.EncodeToPNG();
        string shotPath = Path.Combine(Application.persistentDataPath, $"probe_shot_{tag}.png");
        File.WriteAllBytes(shotPath, png);
        Log($"[selfcheck:{tag}] shot -> {shotPath}");
        HudLine($"check {tag}: painted {paintedPct:F1}% magenta {magenta}");

        Destroy(rt); Destroy(tex);
        yield break;
    }

    // ------------------------------------------------------------ 日志/HUD

    readonly List<string> hudLines = new List<string>();
    void HudLine(string s)
    {
        hudLines.Add(s);
        if (hudLines.Count > 6) hudLines.RemoveAt(0);
        RefreshHud();
    }

    void RefreshHud()
    {
        if (hud == null) return;
        var sb = new StringBuilder();
        sb.AppendLine("tkfm cgprobe");
        foreach (var l in hudLines) sb.AppendLine(l);
        sb.AppendLine($"err={errorCount} last={Truncate(lastError, 60)}");
        hud.text = sb.ToString();
    }

    static string Truncate(string s, int n) =>
        string.IsNullOrEmpty(s) ? "-" : (s.Length <= n ? s : s.Substring(0, n));

    void Append(string s)
    {
        try { File.AppendAllText(reportPath, s + Environment.NewLine); } catch { }
    }

    void Log(string s)
    {
        string line = DateTime.Now.ToString("HH:mm:ss.fff ") + s;
        Debug.Log("[PROBE] " + s);
        Append(line);
    }

    static string Hex(byte[] b, int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Mathf.Min(n, b.Length); i++) sb.Append(b[i].ToString("x2"));
        return sb.ToString();
    }

    void FailState(string why)
    {
        Log("FAIL " + why);
        HudLine("FAIL: " + why);
    }

    void Update()
    {
        frames++;
        float t = Time.realtimeSinceStartup;
        if (t - fpsWindowStart >= 5f)
        {
            float fps = frames / Mathf.Max(0.001f, t - fpsWindowStart);
            Log($"fps={fps:F1} screen={Screen.width}x{Screen.height} vSync={QualitySettings.vSyncCount} errors={errorCount}");
            HudLine($"fps {fps:F0} err {errorCount}");
            frames = 0;
            fpsWindowStart = t;
            RefreshHud();
        }
    }
}
