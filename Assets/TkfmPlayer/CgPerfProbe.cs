// CG 播放器真机性能探针（2026-11-27，只测不改）
//
// 目的：把「spine 大幅动作 16.5ms/帧」拆成四份，而不是继续靠录屏猜：
//   ① 骨架推进（AnimationState.Update + Apply + UpdateWorldTransform，含 IK/约束）
//   ② mesh 生成 + 上载（SkeletonRenderer.LateUpdate：ComputeWorldVertices/deform、
//      FillVertexData→SetVertices、几何变化时的 FillTriangles + sharedMaterials 重建）
//   ③ 纯 GPU 绘制（骨架冻结、renderer 照画：填充率 + 逐片元双纹理采样 + drawcall）
//   ④ 其余（UI Canvas、脚本 op 分发、日志、present 等待）
//
// 手段：不依赖 Unity Profiler GUI（无法 CLI 驱动），改用「手动驱动 + Stopwatch + 分相渲染」：
//   - 关掉 SkeletonAnimation.enabled，自己调 Update(dt) / LateUpdate()，逐步计时；
//   - 关掉页面所有 Renderer（spine 的 LateUpdate 有 `if (!meshRenderer.enabled) return;`
//     早退，因此这一相只剩 ①，连 mesh 生成都没有）；
//   - 反过来只关组件、留 Renderer：这一相 ≈ ③ + UI；
//   - 相机 rect 缩到 0.5×0.5：片元量降到 1/4，看帧时间随填充率的斜率。
//   若 ③ 占大头且缩分辨率后线性下降 → 填充率（多层半透明）主导；
//   若 ② 占大头 → mesh/deform 主导；① 大 → 时间轴/骨骼。
//
// 触发：persistentDataPath/perf.cfg 存在即自动挂载（[RuntimeInitializeOnLoadMethod]，
// 不改任何生产代码路径）。cfg 键值一行一个：
//   script=savg10011   fps=120   warmup=1.5   sample=6   quit=1
//   phases=base,logoff,cpu,gpu,manual,halffill,noui
// 产物：persistentDataPath/perf_report.csv（逐帧）+ perf_summary.txt（分相汇总）。
// 取回：adb exec-out run-as com.tkfm.cgplayer cat files/perf_report.csv > perf.csv
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Spine.Unity;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TkfmPlayer
{
    [DefaultExecutionOrder(20000)]
    public class CgPerfProbe : MonoBehaviour
    {
        const string CfgName = "perf.cfg";
        const string CsvName = "perf_report.csv";
        const string SumName = "perf_summary.txt";

        // ---------------------------------------------------------------- 配置

        string scriptId = "savg10011";
        int fps = 120;
        float warmup = 1.5f;
        float sample = 6f;
        bool quitWhenDone = true;
        // op16 换页可能被前面的对白推得很晚（savg11341 的 op16 在第 44 条），
        // 原来硬编码 60s 会把这类剧本判成 "page never shown"。改为可配。
        float showTimeout = 60f;
        List<string> phases = new List<string> { "base", "logoff", "cpu", "gpu", "manual", "halffill", "noui" };

        // ---------------------------------------------------------------- 运行时状态

        CgPlayerBootstrap boot;
        CgStage stage;
        CgRunner runner;
        SkeletonAnimation anim;
        MeshFilter mf;
        MeshRenderer mr;

        readonly List<Renderer> pageRenderers = new List<Renderer>();
        readonly List<Camera> stageCams = new List<Camera>();
        readonly List<Rect> savedRects = new List<Rect>();

        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Stopwatch sw = new Stopwatch();

        StreamWriter csv;
        readonly StringBuilder summary = new StringBuilder();

        // 分相状态
        int phaseIdx = -1;
        float phaseT0;
        bool inSample;
        bool finished;

        // 本帧/本相统计
        double frameAcc, animAcc, meshAcc;
        float frameMs, animMs, meshMs;
        int frameCount;
        double animSum, meshSum, frameSum;
        float frameMax;
        readonly List<float> frameSamples = new List<float>();
        readonly List<float> animSamples = new List<float>();
        readonly List<float> meshSamples = new List<float>();
        double gpuSum, cpuSum, waitSum; int gpuN, cpuN, waitN;
        bool visible;
        bool wasUpdAfterInit;
        static System.Reflection.FieldInfo fWasUpd;

        // SkeletonAnimation.wasUpdatedAfterInit：false 时 LateUpdate 前导会先跑一遍 Update(0)。
        // 这一步在 PerfHooks 括号之外，是"整段 9.4ms 但括号内 0ms"的头号嫌疑，必须把它读出来。
        bool ReadWasUpdatedAfterInit()
        {
            try
            {
                if (fWasUpd == null)
                    fWasUpd = typeof(SkeletonAnimation).GetField("wasUpdatedAfterInit",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                return fWasUpd != null && (bool)fWasUpd.GetValue(anim);
            }
            catch { return false; }
        }
        readonly List<float> gpuSamples = new List<float>();

        // GPU busy（Adreno kgsl 计数器，全程可读，无需 root）
        double gpuBusyAcc, gpuTotalAcc;
        long lastBusy = -1, lastTotal = -1;

        // Unity FrameTiming：能给出连续的真实 GPU 帧时间（不受 vsync 量化影响），比帧率更有分辨力
        readonly FrameTiming[] timings = new FrameTiming[1];
        float gpuFrameMs = -1f, mainThreadMs = -1f, presentWaitMs = -1f;
        bool frameTimingSupported = true;
        CgPage lastPage;
        string forcedAct = "";      // 锁定的对照动画（自动挑顶点最多的那条），保证各相位测同一内容
        bool actResolved;
        bool autoAct = true;        // cfg act=off 可关闭

        // ==== snapdiff：视觉一致性取证（2026-11-28） ====
        /* 同一冻结姿态、同一帧内，用 RenderTexture 离屏渲染两次（裁剪优化关/开各一次）。
         * 首版用协程跨两帧抓屏，期间剧本相机补间（op26）在动，导致 99% 像素差异——
         * 是抓帧方法错误，不是优化有视觉差异。v2 改为同帧同步双抓：
         * 动画/相机/UI/打字机全部不动，唯一变量是 SkeletonClipping 的两个开关。
         * 产出 persistentDataPath/snap_off.png 与 snap_on.png。 */
        int snapStage = -1;         // -1=非 snap 相位；0=待执行；1=完成
        int snapCount = 5;          // 每次 snapdiff 抓几个姿态（cfg snapcount=N）
        // 本剧本 op16 会打开的目标页集合。预载阶段 stage.Page 已被赋值，只靠
        // "Page != null && activeInHierarchy" 会在 op16 之前就放行（抓到上一页）。
        readonly HashSet<string> expectedPages = new HashSet<string>();
        RenderTexture snapRT;

        /// <summary>把舞台相机依合成顺序渲到 RT 并读回像素。相机顺序：垫底清屏 → Bg → Cg → Ui。</summary>
        Texture2D SnapNow()
        {
            int w = Screen.width, h = Screen.height;
            if (snapRT == null) snapRT = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            string[] order = { "FitClearCamera", "BgCamera", "CgCamera", "UiCamera" };
            var prevActive = RenderTexture.active;
            foreach (var name in order)
            {
                Camera cam = null;
                foreach (var c in stageCams) if (c != null && c.gameObject.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { cam = c; break; }
                if (cam == null) continue;
                var prevT = cam.targetTexture;
                cam.targetTexture = snapRT;
                cam.Render();
                cam.targetTexture = prevT;
            }
            RenderTexture.active = snapRT;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prevActive;
            return tex;
        }

        void SnapSave(string name, Texture2D tex)
        {
            var png = tex.EncodeToPNG();
            UnityEngine.Object.Destroy(tex);
            string path = Path.Combine(Application.persistentDataPath, name);
            File.WriteAllBytes(path, png);
            Debug.Log($"[perfprobe] snap saved {name} {png.Length / 1024}KB");
        }

        /// <summary>把骨架冻结到某条动画的指定时刻（不循环）。</summary>
        void SnapFreezePoseAt(string actName, float t)
        {
            anim.enabled = false;
            anim.state.ClearTracks();
            // 动画名不存在就回落到第一条
            if (anim.skeleton.Data.FindAnimation(actName) == null && anim.skeleton.Data.Animations.Count > 0)
                actName = anim.skeleton.Data.Animations.Items[0].Name;
            anim.state.SetAnimation(0, actName, false);
            anim.state.Update(t);
            anim.state.Apply(anim.skeleton);
            anim.skeleton.UpdateWorldTransform();
        }

        /// <summary>采样计划：尽量分散到不同动画、不同时刻，覆盖更多姿态而非同一姿态重复。</summary>
        List<(string act, float t)> BuildSnapPlan(int n)
        {
            var plan = new List<(string, float)>();
            var data = anim.skeleton.Data;
            var acts = new List<string>();
            if (data.Animations.Count > 0) {
                // 优先 pickedAct（顶点最多），其余按名字排序保证可复现
                if (forcedAct.Length > 0 && data.FindAnimation(forcedAct) != null) acts.Add(forcedAct);
                foreach (var a in data.Animations) if (a.Name != forcedAct) acts.Add(a.Name);
            }
            if (acts.Count == 0) acts.Add("Act_01");
            // 时刻：在 (0, dur) 内取分散点，避开正好 0 与末尾（末帧常有断言/收尾姿态）
            float[] frac = { 0.18f, 0.37f, 0.53f, 0.71f, 0.88f };
            for (int i = 0; i < n; i++) {
                string act = acts[i % acts.Count];
                float dur = data.FindAnimation(act) != null ? data.FindAnimation(act).Duration : 2f;
                float f = frac[i % frac.Length];
                // 同一动画被采多次时错开时刻
                int round = i / acts.Count;
                if (round > 0) f = Mathf.Clamp01(f + 0.13f * round);
                plan.Add((act, Mathf.Clamp(dur * f, 0.02f, Mathf.Max(0.03f, dur - 0.02f))));
            }
            return plan;
        }

        // 其他
        int verts, submeshes, mats;
        string curAnimName = "-";
        int extraSkeletons;

        // ================================================================ 自动挂载

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoAttach()
        {
            try
            {
                var cfg = Path.Combine(Application.persistentDataPath, CfgName);
                if (!File.Exists(cfg)) return;
                var go = new GameObject("CgPerfProbe");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<CgPerfProbe>();
            }
            catch (Exception e) { Debug.LogError("[perfprobe] attach failed: " + e); }
        }

        // ================================================================ 启动

        void Start()
        {
            try
            {
                ReadCfg(Path.Combine(Application.persistentDataPath, CfgName));
                // 开发包默认给每条 Debug.Log 打完整堆栈（实测 6 行/条，1150 条/剧本全部同步写 logcat）。
                // 这里恢复成正式包口径，否则"日志开销"会污染所有相位。
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = fps;

                csv = new StreamWriter(Path.Combine(Application.persistentDataPath, CsvName), false, new UTF8Encoding(false));
                csv.WriteLine("phase,frame,t_ms,anim_ms,mesh_ms,verts,submeshes,mats,anim_name,gpu_busy_pct,gpu_ms,cpu_main_ms,page_on,vis,wait_ms");
                csv.Flush();

                summary.AppendLine("# CG 播放器性能探针 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                summary.AppendLine($"# script={scriptId} fps={fps} warmup={warmup}s sample={sample}s");
                summary.AppendLine($"# device={SystemInfo.deviceModel} gpu={SystemInfo.graphicsDeviceName} api={SystemInfo.graphicsDeviceType} " +
                                   $"screen={Screen.width}x{Screen.height} quality={QualitySettings.GetQualityLevel()} aa={QualitySettings.antiAliasing} " +
                                   $"target={Application.targetFrameRate} refresh={Screen.currentResolution.refreshRateRatio}");
                summary.AppendLine($"# gfxVer={SystemInfo.graphicsDeviceVersion} shaderLvl={SystemInfo.graphicsShaderLevel} " +
                                   $"maxTexSize={SystemInfo.maxTextureSize} vertsPerFrameLimit=n/a");
                summary.AppendLine("# phase      frames   fps   ms_avg  ms_p50  ms_p90  ms_max  anim_ms mesh_ms busy%  gpu_ms gpuP90 cpu_main");
                summary.AppendLine("# " + new string('-', 112));

                Debug.Log($"[perfprobe] start script={scriptId} fps={fps} phases={string.Join(",", phases)}");

                // 起播走生产链路（Gallery.PlayScript → 预载 → ShowPage）
                Invoke(nameof(BeginPlay), 1.5f);
            }
            catch (Exception e) { Fail("start", e); }
        }

        void BeginPlay()
        {
            try
            {
                boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
                if (boot == null) { Fail("no bootstrap", null); return; }
                // 必须先把首页收掉：RequestScript 只驱动 Runner，不会替用户点"进入 CG"，
                // 首页 Canvas 是全屏不透明面板，CG 会画在它后面 —— 屏幕上看不到，但 GPU 照画。
                if (boot.Home != null && boot.Home.Visible) boot.Home.Hide();
                // 先算出本剧本所有 op16 页，供"等真正切过去"门控使用
                try
                {
                    var cmds = boot.Data != null ? boot.Data.LoadScript(scriptId) : null;
                    if (cmds != null)
                    {
                        foreach (var k in CgRunner.AllCgPages(cmds)) expectedPages.Add(k);
                        Debug.Log($"[perfprobe] expected pages ({expectedPages.Count}): {string.Join(",", expectedPages)}");
                    }
                }
                catch (Exception e) { Debug.LogWarning("[perfprobe] collect pages failed: " + e.Message); }

                boot.RequestScript(scriptId);
                Debug.Log($"[perfprobe] RequestScript {scriptId}");
            }
            catch (Exception e) { Fail("beginplay", e); }
        }

        // ================================================================ 主循环

        void Update()
        {
            if (finished) return;
            try
            {
                if (boot == null) boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
                runner = boot != null ? boot.Runner : null;
                stage = boot != null ? boot.Stage : null;

                // 等页面真正上屏（预载 + op16 之后）
                if (phaseIdx < 0)
                {
                    if (stage == null || stage.Page == null || stage.Page.SAnim == null || stage.Page.Root == null
                        || !stage.Page.Root.activeInHierarchy)
                    {
                        if (clock.Elapsed.TotalSeconds > showTimeout) { Fail("page never shown", null); }
                        return;
                    }
                    /* 【2026-11-28 修正】预载阶段 stage.Page 就已经被赋值（CgRunner 把本剧本
                     * 所有 op16 页 Create 好放在缓存里），所以"Page != null && active" 在 op16
                     * 之前也可能成立 —— 首轮批量取证就这样抓到了上一页，三个剧本全都抓到 cg10012。
                     * 必须再校验：当前页 key 属于本剧本的 op16 页集合，且 Page 确实已显示。 */
                    string curKey = stage.Page.Meta?.key;
                    if (expectedPages.Count > 0 && !expectedPages.Contains(curKey))
                    {
                        if (clock.Elapsed.TotalSeconds > showTimeout)
                            Fail($"expected page {string.Join("/", expectedPages)} but got {curKey}", null);
                        return;   // 还没切到目标页
                    }
                    CaptureRefs();
                    StartPhase(0);
                    return;
                }

                // op16 换页：旧骨架对象会被销毁，引用必须重抓，当前相的开关要重放
                if (stage != null && stage.Page != lastPage && stage.Page != null && stage.Page.SAnim != null)
                {
                    lastPage = stage.Page;
                    if (autoAct) actResolved = false;   // 新页面的动画集合不同，重挑对照动画
                    CaptureRefs();
                    ApplyPhaseState(phases[phaseIdx]);
                }

                EnsureAct();

                // snapdiff：同帧双抓，多姿态批量。每个姿态：冻结 → off 渲染读回 → on 渲染读回。
                // 全程同一 Update 内完成多个姿态，动画/相机/UI/打字机零变量。
                // 文件名 snap_<i>_off.png / snap_<i>_on.png，i 从 1 开始。
                if (phases[phaseIdx] == "snapdiff")
                {
                    if (snapStage == 0)
                    {
                        /* 2026-11-29：只保留 AABB 预剔除（数学等价，不动顶点）。
                         * off/on 两次渲染的唯一变量就是这个开关，用来做逐字节视觉取证。 */
                        int n = Mathf.Clamp(snapCount, 1, 20);
                        var plan = BuildSnapPlan(n);
                        for (int i = 0; i < plan.Count; i++)
                        {
                            var (act, tt) = plan[i];
                            SnapFreezePoseAt(act, tt);

                            Spine.SkeletonClipping.AabbCulling = false;   // 关：原始行为
                            anim.LateUpdate();
                            SnapSave($"snap_{i + 1}_off.png", SnapNow());

                            Spine.SkeletonClipping.AabbCulling = true;    // 开：预剔除
                            anim.LateUpdate();
                            SnapSave($"snap_{i + 1}_on.png", SnapNow());

                            Debug.Log($"[perfprobe] snap {i + 1}/{plan.Count} act={act} t={tt:F3}");
                        }
                        Spine.SkeletonClipping.AabbCulling = true;        // 恢复默认
                        anim.enabled = true;
                        snapStage = 1;
                        // 写一份清单供 PC 端核对姿态
                        try {
                            var sb = new StringBuilder();
                            sb.AppendLine("page=" + (stage?.Page?.Meta?.key ?? "?"));
                            for (int i = 0; i < plan.Count; i++) sb.AppendLine($"snap_{i+1} act={plan[i].act} t={plan[i].t:F4}");
                            File.WriteAllText(Path.Combine(Application.persistentDataPath, "snap_manifest.txt"), sb.ToString(), new UTF8Encoding(false));
                        } catch { }
                        Debug.Log($"[perfprobe] snapdiff complete n={plan.Count}");
                        EndPhase();
                        return;
                    }
                    return;   // snap 相位不做采样计时
                }

                float t = (float)(clock.Elapsed.TotalSeconds - phaseT0);
                if (!inSample && t >= warmup) { inSample = true; ResetSample(); }
                if (inSample) AccumulateFrame();

                if (t >= warmup + sample) EndPhase();
            }
            catch (Exception e) { Fail("update", e); }
        }

        void LateUpdate()
        {
            // 手动驱动相：组件已 disabled，由这里按顺序推进并计时（顺序：先时间轴，再 mesh）
            if (finished || anim == null || phases.Count == 0) return;
            if (phaseIdx < 0 || phaseIdx >= phases.Count) return;
            if (phases[phaseIdx] != "manual" && phases[phaseIdx] != "manualblank" && phases[phaseIdx] != "manualbase") return;
            if (!inSample) return;   // 预热带不采样，避免首帧抖动

            try
            {
                float dt = Time.deltaTime;
                sw.Restart();
                anim.Update(dt);
                sw.Stop();
                animAcc += sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                if (phases[phaseIdx] == "manualbase") ((SkeletonRenderer)anim).LateUpdate();  // 绕开 SkeletonAnimation 的 Update(0) 前导
                else anim.LateUpdate();
                sw.Stop();
                meshAcc += sw.Elapsed.TotalMilliseconds;
                wasUpdAfterInit = ReadWasUpdatedAfterInit();
            }
            catch (Exception e) { Fail("manual", e); }
        }

        // ================================================================ 引用与统计

        void CaptureRefs()
        {
            anim = stage.Page.SAnim;
            mf = anim.GetComponent<MeshFilter>();
            mr = anim.GetComponent<MeshRenderer>();

            pageRenderers.Clear();
            foreach (var r in stage.Page.Root.GetComponentsInChildren<Renderer>(true))
                if (r != null) pageRenderers.Add(r);

            stageCams.Clear();
            savedRects.Clear();
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
            {
                if (c == null) continue;
                string n = c.gameObject.name;
                bool isStageCam = n.IndexOf("BgCamera", StringComparison.OrdinalIgnoreCase) >= 0
                               || n.IndexOf("CgCamera", StringComparison.OrdinalIgnoreCase) >= 0
                               || n.IndexOf("UiCamera", StringComparison.OrdinalIgnoreCase) >= 0
                               || n.IndexOf("FitClearCamera", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isStageCam) continue;      // 预fab 自带的相机不动
                stageCams.Add(c);
                savedRects.Add(c.rect);
            }

            extraSkeletons = 0;
            foreach (var s in UnityEngine.Object.FindObjectsOfType<SkeletonAnimation>())
                if (s != null && s != anim) extraSkeletons++;

            int clipAtt = 0; string clipNames = "";
            try
            {
                var sk = anim.skeleton;
                for (int i = 0; i < sk.Slots.Count; i++)
                {
                    var sl = sk.Slots.Items[i];
                    if (sl.Attachment is Spine.ClippingAttachment)
                    {
                        clipAtt++;
                        if (clipNames.Length < 160) clipNames += sl.Data.Name + ":" + sl.Attachment.Name + ";";
                    }
                }
            }
            catch { }
            if (autoAct && !actResolved) { actResolved = true; forcedAct = PickHeaviestAct(); }

            Debug.Log($"[perfprobe] refs anim={anim.name} renderers={pageRenderers.Count} cams={stageCams.Count} " +
                      $"extraSkeletons={extraSkeletons} root={stage.Page.Meta?.key} act={(forcedAct.Length > 0 ? forcedAct : "-")} " +
                      $"clipAtt={clipAtt} clips=[{clipNames}] singleSubmesh={anim.singleSubmesh} useClipping={anim.useClipping} " +
                      $"mask={anim.maskInteraction} fixDrawOrder={anim.fixDrawOrder} tangents={anim.calculateTangents} " +
                      $"addNormals={anim.addNormals} tintBlack={anim.tintBlack} zSpacing={anim.zSpacing}");
            DumpMeshTopology("refs");
        }

        /* ===== 2026-11-28 追加：mesh 拓扑取证（verts=4174/sub=12/mats=12 之谜） =====
         * 探针原来只读主 CG 的 mf.sharedMesh.vertexCount，而 cg10012 是 SkeletonRenderSeparator 页
         * （主 renderer 被 disableRenderingOnOverride 置 disabled、每帧 HandleRender 后提前 return），
         * 主 mesh 理论上永不更新——但实测恒定 4174/12/12。这里把主/parts 的真实拓扑全打出来。 */
        void DumpMeshTopology(string tag)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append($"[mesh-topo:{tag}] page={stage?.Page?.Meta?.key}");
                sb.Append($" mainMR.enabled={mr != null && mr.enabled}");
                sb.Append($" mainDisRO={anim.disableRenderingOnOverride}");
                if (mf != null && mf.sharedMesh != null)
                {
                    var m = mf.sharedMesh;
                    sb.Append($" mainMesh(vc={m.vertexCount},sub={m.subMeshCount}");
                    var tri = new List<int>[m.subMeshCount];
                    long totalIdx = 0;
                    for (int i = 0; i < m.subMeshCount; i++)
                    {
                        tri[i] = new List<int>(m.GetTriangles(i));
                        totalIdx += tri[i].Count;
                    }
                    sb.Append($",idx={totalIdx}");
                    sb.Append(",perSub=[" + string.Join(",", tri.Select(t => t.Count / 3)) + "])");
                }
                else
                    sb.Append(" mainMesh=null");
                // parts
                var parts = anim.GetComponentsInChildren<Spine.Unity.SkeletonPartsRenderer>(true);
                sb.Append($" parts={parts.Length}");
                for (int i = 0; i < parts.Length; i++)
                {
                    var p = parts[i];
                    var pmf = p.GetComponent<MeshFilter>();
                    var pmr = p.GetComponent<MeshRenderer>();
                    int pvc = pmf != null && pmf.sharedMesh != null ? pmf.sharedMesh.vertexCount : -1;
                    int psub = pmf != null && pmf.sharedMesh != null ? pmf.sharedMesh.subMeshCount : -1;
                    sb.Append($" [#{i} en={pmr != null && pmr.enabled} vc={pvc} sub={psub} mats={(pmr != null ? pmr.sharedMaterials.Length : -1)}]");
                }
                // separator
                var sep = anim.GetComponent<Spine.Unity.SkeletonRenderSeparator>();
                if (sep != null)
                    sb.Append($" sep(parts={sep.partsRenderers?.Count ?? -1},copyFlags={sep.copyMeshRendererFlags})");
                Debug.Log(sb.ToString());
            }
            catch (Exception e) { Debug.Log("[mesh-topo] FAIL " + e.Message); }
        }

        // 用「顶点数最多」当"最重姿态"的代理：逐个动画 apply 一遍、生成一次 mesh 读 vertexCount。
        // 目的不是找美术上动作最大的那条，而是找**每帧变换/绘制量最大**的那条，作为跨相位固定对照。
        string PickHeaviestAct()
        {
            try
            {
                var data = anim.skeleton.Data;
                if (data == null || data.Animations.Count == 0) return "";
                string best = ""; int bestV = -1;
                foreach (var a in data.Animations)
                {
                    anim.state.ClearTracks();
                    anim.state.SetAnimation(0, a.Name, false);
                    anim.state.Update(Mathf.Max(0.001f, a.Duration * 0.5f));   // 取动画中段姿态
                    anim.state.Apply(anim.skeleton);
                    anim.skeleton.UpdateWorldTransform();
                    anim.LateUpdate();
                    int v = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
                    if (v > bestV) { bestV = v; best = a.Name; }
                }
                anim.state.ClearTracks();
                Debug.Log($"[perfprobe] heaviest act = {best} verts={bestV}");
                return best;
            }
            catch (Exception e) { Debug.LogWarning("[perfprobe] pick act failed: " + e.Message); return ""; }
        }

        void EnsureAct()
        {
            if (forcedAct.Length == 0 || anim == null || anim.state == null) return;
            try
            {
                var cur = anim.state.GetCurrent(0);
                if (cur != null && cur.Animation != null && cur.Animation.Name == forcedAct) return;
                anim.state.SetAnimation(0, forcedAct, true);
            }
            catch { }
        }

        void ResetSample()
        {
            frameSamples.Clear(); animSamples.Clear(); meshSamples.Clear();
            animSum = meshSum = frameSum = 0; frameMax = 0; frameCount = 0;
            gpuBusyAcc = gpuTotalAcc = 0;
            gpuSum = cpuSum = waitSum = 0; gpuN = cpuN = waitN = 0; gpuSamples.Clear();
            ReadGpuBusy(true);
        }

        void AccumulateFrame()
        {
            frameMs = Time.unscaledDeltaTime * 1000f;
            animMs = (float)animAcc;
            meshMs = (float)meshAcc;
            animAcc = meshAcc = 0;

            SampleFrameTiming();

            frameCount++;
            frameSum += frameMs; animSum += animMs; meshSum += meshMs;
            if (frameMs > frameMax) frameMax = frameMs;
            frameSamples.Add(frameMs);
            if (animMs > 0f) animSamples.Add(animMs);
            if (meshMs > 0f) meshSamples.Add(meshMs);
            if (gpuFrameMs > 0f) { gpuSum += gpuFrameMs; gpuN++; gpuSamples.Add(gpuFrameMs); }
            if (mainThreadMs > 0f) { cpuSum += mainThreadMs; cpuN++; }
            if (presentWaitMs > 0f) { waitSum += presentWaitMs; waitN++; }
            visible = mr != null && mr.isVisible;

            ReadGpuBusy(false);

            // 顶点/材质实况（sharedMaterials 会分配数组，低频采即可）
            if (mf != null && mf.sharedMesh != null) { verts = mf.sharedMesh.vertexCount; submeshes = mf.sharedMesh.subMeshCount; }
            if (frameCount % 30 == 1 && mr != null) mats = mr.sharedMaterials.Length;
            curAnimName = stage?.Page?.CurrentActName;
            if (string.IsNullOrEmpty(curAnimName)) curAnimName = "-";
            bool pageOn = stage != null && stage.Page != null && stage.Page.Root != null && stage.Page.Root.activeInHierarchy;

            double busyPct = -1;
            if (gpuTotalAcc > 0) busyPct = 100.0 * gpuBusyAcc / gpuTotalAcc;

            csv?.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2:F2},{3:F3},{4:F3},{5},{6},{7},{8},{9:F1},{10:F2},{11:F2},{12},{13},{14:F2}",
                phases[phaseIdx], frameCount, frameMs, animMs, meshMs, verts, submeshes, mats,
                curAnimName.Replace(',', '_'), busyPct, gpuFrameMs, mainThreadMs, pageOn ? 1 : 0,
                visible ? 1 : 0, presentWaitMs));
        }

        void SampleFrameTiming()
        {
            if (!frameTimingSupported) return;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                uint n = FrameTimingManager.GetLatestTimings(1, timings);
                if (n > 0)
                {
                    gpuFrameMs = (float)timings[0].gpuFrameTime;
                    mainThreadMs = (float)timings[0].cpuMainThreadFrameTime;
                    presentWaitMs = (float)timings[0].cpuMainThreadPresentWaitTime;
                }
            }
            catch { frameTimingSupported = false; }
        }

        // Adreno: /sys/class/kgsl/kgsl-3d0/gpubusy 形如 "busy total"。实测这两个字段不能做逐帧差分
        // （单位不一致、且会清零，差分出过 400%+ 的荒谬值），只能当"自上次清零以来的累计占比"看。
        // 真正的判据用 FrameTiming.gpuFrameTime + blank 相校准；这一列仅作旁证。
        void ReadGpuBusy(bool baseline)
        {
            try
            {
                string s = File.ReadAllText("/sys/class/kgsl/kgsl-3d0/gpubusy");
                var parts = s.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;
                double b = double.Parse(parts[0]), tt = double.Parse(parts[1]);
                if (tt > 0) gpuBusyAcc = b; gpuTotalAcc = tt;
            }
            catch { }
        }

        // ================================================================ 分相

        void StartPhase(int idx)
        {
            RestoreAll();
            phaseIdx = idx;
            inSample = false;
            animAcc = meshAcc = 0;
            phaseT0 = (float)clock.Elapsed.TotalSeconds;

            string p = phases[idx];
            Debug.Log($"[perfprobe] phase#{idx} {p} warmup={warmup}s sample={sample}s");
            ApplyPhaseState(p);
        }

        // 当前相的渲染开关（换页后会重放一次）
        void ApplyPhaseState(string p)
        {
            switch (p)
            {
                case "base":
                    break;
                case "logoff":
                    SetLogging(false);
                    break;
                case "cpu":       // 只剩骨架推进：renderer 全关 → spine LateUpdate 早退
                    foreach (var r in pageRenderers) if (r != null) r.enabled = false;
                    break;
                case "gpu":       // 只剩绘制：组件停更，renderer 照画最后一份 mesh
                    anim.enabled = false;
                    break;
                case "manual":    // 手动驱动，逐段计时
                    anim.enabled = false;
                    SkeletonRenderer.PerfHooks.Reset();
                    SkeletonRenderer.PerfHooks.Enabled = true;
                    break;
                case "manualbase": // 同上，但直接调 SkeletonRenderer.LateUpdate（绕开 Update(0) 前导）
                    anim.enabled = false;
                    SkeletonRenderer.PerfHooks.Reset();
                    SkeletonRenderer.PerfHooks.Enabled = true;
                    break;
                case "halffill":  // 填充率斜率：相机 rect 缩半（面积 1/4）
                    for (int i = 0; i < stageCams.Count; i++)
                    {
                        var c = stageCams[i];
                        if (c == null) continue;
                        var r = savedRects[i];
                        c.rect = new Rect(r.x, r.y, r.width * 0.5f, r.height * 0.5f);
                    }
                    break;
                case "skipall":     // 整段跳过 LateUpdate（动画照推进、渲染照画）
                    SkeletonRenderer.PerfHooks.SkipAll = true;
                    break;
                case "skipverts":   // 只跳过 SetVertices
                    SkeletonRenderer.PerfHooks.SkipSetVertices = true;
                    break;
                case "skipupload":  // 四件事同时跳过：完全不触发 mesh 脏标记/上传
                    SkeletonRenderer.PerfHooks.SkipSetVertices = true;
                    SkeletonRenderer.PerfHooks.SkipSetUVs = true;
                    SkeletonRenderer.PerfHooks.SkipSetColors = true;
                    SkeletonRenderer.PerfHooks.SkipBounds = true;
                    break;
                case "noclipatt":   // 直接把 clipping 附件从槽位摘掉（视觉影响待评），看是否回到快路径
                    try
                    {
                        var sk = anim.skeleton;
                        for (int i = 0; i < sk.Slots.Count; i++)
                        {
                            var sl = sk.Slots.Items[i];
                            if (sl.Attachment is Spine.ClippingAttachment) sl.Attachment = null;
                        }
                        sk.UpdateWorldTransform();
                    }
                    catch { }
                    break;
                case "skipboth":    // 同时跳过 STEP1 + STEP2（指令生成 + 顶点计算/变形）
                    SkeletonRenderer.PerfHooks.SkipInstrGen = true;
                    SkeletonRenderer.PerfHooks.SkipVertBuild = true;
                    break;
                case "skipmats":    // 跳过 UpdateSharedMaterials + sharedMaterials 赋值
                    SkeletonRenderer.PerfHooks.SkipMats = true;
                    break;
                case "skiptail":    // 跳过尾段：AssignSpriteMaskMaterials / fixDrawOrder / 事件
                    SkeletonRenderer.PerfHooks.SkipTail = true;
                    break;
                case "skipinstr":   // 跳过 STEP1（遍历 drawOrder 生成子网格指令）
                    SkeletonRenderer.PerfHooks.SkipInstrGen = true;
                    break;
                case "skipvertbuild": // 跳过 STEP2（逐附件 ComputeWorldVertices + deform + 填顶点缓冲）
                    SkeletonRenderer.PerfHooks.SkipVertBuild = true;
                    break;
                case "skipuv":      // 跳过 SetUVs + SetColors
                    SkeletonRenderer.PerfHooks.SkipSetUVs = true;
                    SkeletonRenderer.PerfHooks.SkipSetColors = true;
                    break;
                case "skipbounds":  // 跳过 mesh.bounds 赋值
                    SkeletonRenderer.PerfHooks.SkipBounds = true;
                    break;
                case "skipassign":  // 跳过 meshFilter.sharedMesh 的每帧切换（双缓冲 mesh 轮换）
                    SkeletonRenderer.PerfHooks.SkipAssign = true;
                    break;
                case "nocclip":   // 关掉 clipping：GeometryNotEqual 只要命中小眼睛遮罩就恒 true，
                                  // 关掉后三角形只在附件变化时重建 → mesh 耗时若骤降即坐实"每帧重建"
                    // 【离线复核注记 2026-11-28】cg10012 这类 SkeletonRenderSeparator 页面上，
                    // 真正建 mesh 的是 SkeletonPartsRenderer，它把 useClipping 写死为 true，
                    // 因此本相位在这些页上等价空操作。要测"只关 clipping 数学"用下面两个新相位。
                    anim.useClipping = false;
                    break;
                /* ============ 2026-11-28 新增：clipping 成本拆分 ============
                 * 离线复核（work/out/clipping逐三角形裁剪_离线复核_2026-11-28.md）：
                 *   cg10012 的裁剪成本 = ClipStart 21% + ClipTriangles 79%（PC 计时）。
                 * 这两个相位在真机上验证该拆分：
                 *   clipstart —— 保留慢路径与 ClipTriangles，只跳过每帧 Triangulate+Decompose
                 *   cliptris  —— 保留 ClipStart，只跳过逐三角形 Sutherland–Hodgman
                 * 两者都保留 AddSubmesh 慢路径（区别于 skipvertbuild 的"整段跳过"）。
                 * 注意：跳过后画面不正确，仅用于计时。 */
                case "clipstart":
                    SkeletonRenderer.PerfHooks.SkipClipStart = true;
                    break;
                case "cliptris":
                    SkeletonRenderer.PerfHooks.SkipClipTris = true;
                    break;
                case "snapdiff":    // 视觉一致性取证：冻结姿态，off/on 各抓一张
                    snapStage = 0;
                    break;
                case "aabboff":     // AABB 预剔除关（原始行为），用于 A/B 对照测收益
                    Spine.SkeletonClipping.AabbCulling = false;
                    break;
                case "aabbon":
                    Spine.SkeletonClipping.AabbCulling = true;
                    break;
                case "manualblank": // 手动驱动 + 相机全关：把 mesh 生成/上载从 GPU 争用里摘出来，
                                    // 若 mesh 耗时从 4ms 掉到亚毫秒，说明之前量到的是"GPU 没画完、
                                    // 驱动阻塞 glBufferSubData"的停等，不是 CPU 真的算了 4ms
                    anim.enabled = false;
                    foreach (var c in stageCams) if (c != null) c.enabled = false;
                    SkeletonRenderer.PerfHooks.Reset();
                    SkeletonRenderer.PerfHooks.Enabled = true;
                    break;
                case "immutable": // 更强的一刀：声明三角形永不变化（视觉会错，仅测时）
                    anim.immutableTriangles = true;
                    break;
                case "blank":     // 度量校准：所有舞台相机全关（屏幕只剩清屏），gpu_ms 应显著下降
                    foreach (var c in stageCams) if (c != null) c.enabled = false;
                    break;
                case "noui":      // UI 开销：关掉 UiCamera（Canvas 不再渲染）
                    foreach (var c in stageCams)
                        if (c != null && c.gameObject.name.IndexOf("UiCamera", StringComparison.OrdinalIgnoreCase) >= 0)
                            c.enabled = false;
                    break;
            }
        }

        void EndPhase()
        {
            string p = phases[phaseIdx];
            SetLogging(true);        // 汇总行必须能落到 logcat（logoff 相内自己会再静默回去）

            double sec = frameSum / 1000.0;
            float avg = frameCount > 0 ? (float)(frameSum / frameCount) : 0;
            float p50 = Pct(frameSamples, 0.50f), p90 = Pct(frameSamples, 0.90f);
            float aAvg = animSamples.Count > 0 ? (float)(animSum / frameCount) : 0;
            float mAvg = meshSamples.Count > 0 ? (float)(meshSum / frameCount) : 0;
            double busy = gpuTotalAcc > 0 ? 100.0 * gpuBusyAcc / gpuTotalAcc : -1;
            float fpsMeas = sec > 0 ? (float)(frameCount / sec) : 0;
            double gpuAvg = gpuN > 0 ? gpuSum / gpuN : -1;
            double cpuAvg = cpuN > 0 ? cpuSum / cpuN : -1;
            float gpuP90 = Pct(gpuSamples, 0.90f);

            string line = string.Format(CultureInfo.InvariantCulture,
                "{0,-10} {1,6} {2,6:F1} {3,7:F2} {4,7:F2} {5,7:F2} {6,7:F1} {7,8:F2} {8,8:F2} {9,7:F1} {10,7:F2} {11,7:F2} {12,7:F2}",
                p, frameCount, fpsMeas, avg, p50, p90, frameMax, aAvg, mAvg, busy, gpuAvg, gpuP90, cpuAvg);
            double waitAvg = waitN > 0 ? waitSum / waitN : -1;
            line += string.Format(CultureInfo.InvariantCulture, " wait={0:F2} vis={1} skels={2}", waitAvg, visible ? 1 : 0,
                UnityEngine.Object.FindObjectsOfType<SkeletonAnimation>().Length);
            summary.AppendLine(line);
            Debug.Log("[perfprobe] " + line + $" verts={verts} sub={submeshes} mats={mats} anim={curAnimName}");
            csv?.Flush();

            if (p == "base" && !visible)
            {
                Debug.LogError("[perfprobe] base 相 mr.isVisible=0 —— CG 页没被任何相机绘制，本组数据无效（首页没关掉？）");
                Fail("page not visible", null);
                return;
            }

            if (p == "manual" || p == "manualblank" || p == "manualbase")
            {
                double n = Math.Max(1, frameCount);
                string sub = string.Format(CultureInfo.InvariantCulture,
                    "  sub[{0}] en={1} calls={2} total={3:F2} wasUpd={12} instr={4:F2} build={5:F2} fillVert={6:F2} mats={7:F2} tris={8:F2} lateVert={9:F2} assign={10:F2} tail={11:F2}  clipStart={13:F3} clipTris={14:F3}  (每帧 ms)",
                    p, SkeletonRenderer.PerfHooks.Enabled, SkeletonRenderer.PerfHooks.Calls,
                    SkeletonRenderer.PerfHooks.MsTotal / n,
                    SkeletonRenderer.PerfHooks.MsInstr / n, SkeletonRenderer.PerfHooks.MsBuild / n,
                    SkeletonRenderer.PerfHooks.MsFillVert / n, SkeletonRenderer.PerfHooks.MsMats / n,
                    SkeletonRenderer.PerfHooks.MsTris / n, SkeletonRenderer.PerfHooks.MsLateVert / n,
                    SkeletonRenderer.PerfHooks.MsAssign / n, SkeletonRenderer.PerfHooks.MsTail / n, wasUpdAfterInit,
                    SkeletonRenderer.PerfHooks.MsClipStart / n, SkeletonRenderer.PerfHooks.MsClipTris / n);
                summary.AppendLine(sub);
                Debug.Log("[perfprobe] " + sub);
                DumpMeshTopology("end:" + p);   // 每相结束再取证一次，检测顶点是否漂移
            }

            int next = phaseIdx + 1;
            if (next >= phases.Count) { Finish(); return; }
            if (p == "logoff") SetLogging(false);   // 下一相入口 RestoreAll 会恢复
            StartPhase(next);
        }

        void RestoreAll()
        {
            try
            {
                if (anim != null) { anim.enabled = true; anim.useClipping = true; anim.immutableTriangles = false; }
                SkeletonRenderer.PerfHooks.Enabled = false;
                SkeletonRenderer.PerfHooks.SkipSetVertices = false;
                SkeletonRenderer.PerfHooks.SkipSetUVs = false;
                SkeletonRenderer.PerfHooks.SkipSetColors = false;
                SkeletonRenderer.PerfHooks.SkipBounds = false;
                SkeletonRenderer.PerfHooks.SkipAssign = false;
                SkeletonRenderer.PerfHooks.SkipAll = false;
                SkeletonRenderer.PerfHooks.SkipInstrGen = false;
                SkeletonRenderer.PerfHooks.SkipVertBuild = false;
                SkeletonRenderer.PerfHooks.SkipClipStart = false;
                SkeletonRenderer.PerfHooks.SkipClipTris = false;
                SkeletonRenderer.PerfHooks.SkipMats = false;
                SkeletonRenderer.PerfHooks.SkipTail = false;
                Spine.SkeletonClipping.AabbCulling = true;   // 静态开关不属于 PerfHooks，单独复位
                foreach (var r in pageRenderers) if (r != null) r.enabled = true;
                for (int i = 0; i < stageCams.Count; i++)
                {
                    var c = stageCams[i];
                    if (c == null) continue;
                    c.rect = savedRects[i];
                    c.enabled = true;
                }
                SetLogging(true);
            }
            catch { }
        }

        // Debug.unityLogger 是 ILogger；logEnabled 在具体类 Logger 上
        static void SetLogging(bool on)
        {
            try
            {
                var lg = Debug.unityLogger as Logger;
                if (lg != null) lg.logEnabled = on;
            }
            catch { }
        }

        // ================================================================ 收尾

        void Finish()
        {
            finished = true;
            RestoreAll();
            try
            {
                summary.AppendLine();
                summary.AppendLine($"# verts={verts} submeshes={submeshes} materials={mats} renderers={pageRenderers.Count} " +
                                   $"extraSkeletons={extraSkeletons}");
                summary.AppendLine("# 口径：anim=手动驱动相里 SkeletonAnimation.Update(dt) 的耗时；mesh=同相 LateUpdate() 的耗时；" +
                                   "gpu_busy=Adreno kgsl 计数器占比（-1=读不到）。");
                File.WriteAllText(Path.Combine(Application.persistentDataPath, SumName), summary.ToString(), new UTF8Encoding(false));
                csv?.Flush(); csv?.Dispose(); csv = null;
                Debug.Log("[perfprobe] done\n" + summary);
                File.WriteAllText(Path.Combine(Application.persistentDataPath, "perf_done.txt"), DateTime.Now.ToString("s"));
            }
            catch (Exception e) { Debug.LogError("[perfprobe] finish: " + e); }

            if (quitWhenDone)
            {
#if !UNITY_EDITOR
                Application.Quit();
#endif
            }
        }

        void Fail(string where, Exception e)
        {
            if (finished) return;
            finished = true;
            RestoreAll();
            Debug.LogError($"[perfprobe] FAIL at {where}: {e}");
            try
            {
                File.WriteAllText(Path.Combine(Application.persistentDataPath, "perf_fail.txt"),
                    where + " :: " + e, new UTF8Encoding(false));
                csv?.Flush(); csv?.Dispose(); csv = null;
            }
            catch { }
        }

        static float Pct(List<float> xs, float q)
        {
            if (xs.Count == 0) return 0;
            var copy = new List<float>(xs);
            copy.Sort();
            int i = Mathf.Clamp((int)((copy.Count - 1) * q), 0, copy.Count - 1);
            return copy[i];
        }

        void ReadCfg(string path)
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "script": scriptId = v; break;
                    case "showtimeout": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out showTimeout); break;
                    case "snapcount": int.TryParse(v, out snapCount); break;
                    case "fps": int.TryParse(v, out fps); break;
                    case "warmup": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out warmup); break;
                    case "sample": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out sample); break;
                    case "quit": quitWhenDone = v != "0"; break;
                    case "act":
                        if (v == "off" || v == "0") autoAct = false;
                        else if (v != "auto" && v.Length > 0) { autoAct = false; forcedAct = v; }
                        break;
                    case "phases":
                        phases = new List<string>();
                        foreach (var s in v.Split(',')) if (s.Trim().Length > 0) phases.Add(s.Trim());
                        break;
                }
            }
            if (fps <= 0) fps = 120;
        }
    }
}
