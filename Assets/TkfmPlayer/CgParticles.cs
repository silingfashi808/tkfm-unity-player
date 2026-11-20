// op51–55 / op62 粒子：UI_Avg.mParticleList 的一比一等价物。
// 真值出处（docs §5.7，全部 [实测]）：
//   装载链  <PlayAvg>d__321.MoveNext —— GetEffectName(ef{0:D5}) → _jp 语言后缀 →
//           Instantiate → 记 TParticle → **装载后立即 Stop**（初始不播）
//   SetParticle  @0x21657c8   effPos 挂载点 + KillParticleMover + LocalMove_4/SetPos + GoNextWait(nextTime,true)
//   SetParticleScale/Rotate @0x2165c64/0x2165e08  同构（scaler/rotater 各自独立 Kill）
//   PlayParticle @0x2165fac   isPlay<1 → Stop()；否则 Play(isLoop>0, forcePlay>0, playSpeed)
//   TParticle.Play @0x2186db0 isPlaying → 先 Stop；非 loop 记 playEndTime=mGameSec+duration；
//                             (mAvgParticleFlag|forcePlay)==0 → 不播；全子系统 simulationSpeed=playSpeed
//   EffectItem.Update @0x234d710  mPlayEndTime>0 且 < mGameSec → Stop（自动停止）
//   PlayGroupParticle @0x21660d0 + UpdatePlayParticleGroup @0x2164a74  组播 Random/Loop/PingPong
// 缺失脚本等价说明：prefab 里的 EffectItem 在本工程是 missing script，
// 其 mPlayEndTime/mIsLoopEff/mIsDestroyAuto 语义由 Entry 字段 + Update() 复刻。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgParticles
    {
        // = UI_Avg.TParticle（0x60B 值类型 → 引用类等价；字段偏移见 dump.cs TypeDef 692）
        public class Entry
        {
            public string name;                    // efXXXXXX（effID 格式化名）
            public GameObject gObj;                // +0x00
            public Transform objTrans;             // +0x08
            public ParticleSystem particleSys;     // +0x18（根上的主系统）
            public ParticleSystem[] subSystems;    // +0x10 subParticleModuleAy 的运行时等价
            public bool isLoopEff;                 // EffectItem.mIsLoopEff 等价（Play 记录）
            public double playEndTime;             // EffectItem.mPlayEndTime（mGameSec 系，秒）
            public bool playing;
            public CgTween mover, scaler, rotater; // +0x30/+0x38/+0x40（三条独立补间，各 Kill 各的）
            public Vec moverTo, scalerTo, rotaterTo;
            public int effPos = -1;                // 最后一次 SetParticle 的挂载点（探针用）
            public int sortOrder;                  // SortingGroup.sortingOrder
        }

        public CgStage stage;
        public Action<string> LogFn = s => { };
        public bool FlagOn = true;                 // GData.mAvgParticleFlag（游戏默认开；forcePlay 绕过）
        /* 语言变体后缀（GetLanguageTranslateName 的播放器等价）。
         * 粒子库的字体粒子按语言分树：ef61003_jp=日文字形、ef61003(_ct)=HCGText_Chu_ct=粉色「啾」。
         * base（无后缀）资产本身就是繁中（台湾源资产，base 树里挂 HCGText_*_ct）——库中没有 _cn，
         * 简中在游戏里走 IsAssetExists 回退到 base，效果同 _ct。默认 _ct 对齐繁中/简中表现。 */
        public string Suffix = "_ct";

        // 播放器语言 → 粒子变体后缀（CgData.Lang：sc/tc=中、jp、en、kr）
        public static string SuffixForLang(string lang) => lang switch
        {
            "jp" => "_jp",
            "en" => "_en",
            "kr" => "_kr",
            _ => "_ct",                           // sc / tc / 其它 → 中文字形（base 即 _ct 材质）
        };
        /* 无头批处理没有 PlayerLoop，ParticleSystem 的自动模拟不跑（同 DestroyImmediate 坑，
         * AGENTS.md 踩坑 #8 同类）——CgHeadlessSession 置 true 后由 Update() 手动 Simulate；
         * Play 模式（CgPlayerBootstrap）保持 false 走引擎自动模拟。 */
        public bool ManualSim;

        public readonly List<Entry> list = new List<Entry>();   // mParticleList（含装载失败的占位）

        // mParticleGroup*（UI_Avg +0x100..0x118）
        public int groupStart, groupEnd, groupType, groupPra;
        public float groupTime, groupDt;
        public bool groupForce;

        Transform camParent, cgParent, cutParent;  // effPos 0/1/2 的挂载点
        readonly List<AssetBundle> bundles = new List<AssetBundle>();
        readonly Dictionary<string, Dictionary<string, GameObject>> nameCaches = new Dictionary<string, Dictionary<string, GameObject>>();
        bool bundlesTried;
        string[] bundleFiles = new string[0];

        static double GameSec => CgCameraFx.ClockMs / 1000.0;   // GData.mGameSec 等价物

        public CgParticles(CgStage stage, string[] particleBundleFiles)
        {
            this.stage = stage;
            bundleFiles = particleBundleFiles ?? new string[0];
            camParent = stage.cgCamera.transform;   // mCgCameraTrans（相机自己，跟随 pan/rot）
            cgParent = stage.worldRoot;             // transCG
            // mCgCutTrans（分格层）：播放器无分格渲染（§10.2），镜像 op70 的
            // "SetParentReset 到 transCG 下" 结构，挂在 worldRoot 下、op71 不驱动它。
            var cut = new GameObject("mCgCutTrans") { layer = CgStage.LayerCg };
            cut.transform.SetParent(stage.worldRoot, false);
            cutParent = cut.transform;
        }

        // ---------------------------------------------------------------- 装载

        public void Load(int[] effIds)
        {
            ReleaseAll();
            list.Clear();
            groupStart = groupEnd = groupType = groupPra = 0;
            groupTime = groupDt = 0;
            groupForce = false;
            if (effIds == null) return;
            foreach (var eff in effIds)
            {
                var e = new Entry { name = $"ef{eff:D5}" };
                list.Add(e);                        // 失败也占位，保持 effIdx 对齐（真值数组语义）
                var prefab = LoadPrefab(e.name);
                if (prefab == null)
                {
                    LogFn($"[particle] 缺少 prefab {e.name}（不在本地 bundle；真值此时 RMS 装载失败）");
                    continue;
                }
                e.gObj = UnityEngine.Object.Instantiate(prefab);
                e.gObj.name = e.name;
                SetLayer(e.gObj.transform, CgStage.LayerCg);
                e.objTrans = e.gObj.transform;
                e.particleSys = e.gObj.GetComponent<ParticleSystem>();
                e.subSystems = e.gObj.GetComponentsInChildren<ParticleSystem>(true);
                var sg = e.gObj.GetComponent<UnityEngine.Rendering.SortingGroup>();
                if (sg != null) e.sortOrder = sg.sortingOrder;
                FixUnsupportedShaders(e.gObj);
                // 装载后的固定动作（MoveNext 尾部）：初始 Stop，留在场景根不动
                if (e.particleSys != null) e.particleSys.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                LogFn($"[particle] 装载 {e.name} ps={(e.particleSys != null)} subs={e.subSystems.Length}");
            }
            LogFn($"[particle] mParticleList={list.Count}");
        }

        public void ReleaseAll()
        {
            foreach (var e in list)
                if (e.gObj != null) UnityEngine.Object.DestroyImmediate(e.gObj);
            list.Clear();
        }

        // 游戏按"资产名"装载（Addressables key = 文件名主干）。语言后缀规则：
        // GetLanguageTranslateName(name, chkExists=1) —— 先试 name_jp，IsAssetExists 不过回退原名。
        GameObject LoadPrefab(string name)
        {
            if (!bundlesTried)
            {
                bundlesTried = true;
                foreach (var f in bundleFiles)
                {
                    try
                    {
                        var path = stage.Data.BundlePath(f);
                        // 进程级缓存（CgStage.SharedBundles）：多剧本批跑会话 2+ 的粒子库
                        // bundle 不复用就 LoadFromMemory 返回 null（2026-11-04）
                        if (CgStage.SharedBundles.TryGetValue(path, out var cached) && cached)
                        {
                            bundles.Add(cached);
                            continue;
                        }
                        var bytes = File.ReadAllBytes(path);
                        if (bytes.Length > 8 && bytes[1] == 'U' && System.Text.Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS")
                        {
                            var b2 = new byte[bytes.Length - 1];
                            Buffer.BlockCopy(bytes, 1, b2, 0, b2.Length);
                            bytes = b2;                     // 资源解密：1 字节前缀
                        }
                        var ab = CgStage.LoadBundleShared(path, bytes);
                        if (ab != null) bundles.Add(ab);
                        else LogFn($"[particle] bundle 加载失败 {f}");
                    }
                    catch (Exception ex) { LogFn($"[particle] bundle 异常 {f}: {ex.Message}"); }
                }
                LogFn($"[particle] 粒子库 bundle {bundles.Count}/{bundleFiles.Length}");
            }
            foreach (var ab in bundles)
            {
                // LoadAsset 按名匹配不到（容器键是全路径），与 CgStage 同款：LoadAllAssets + 名字缓存
                if (!nameCaches.TryGetValue(ab.name, out var cache))
                {
                    cache = new Dictionary<string, GameObject>();
                    foreach (var g in ab.LoadAllAssets<GameObject>())
                        if (!cache.ContainsKey(g.name)) cache[g.name] = g;
                    nameCaches[ab.name] = cache;
                    LogFn($"[particle] {ab.name} 索引 {cache.Count} 个 prefab");
                }
                // 语言变体优先（GetLanguageTranslateName：origin+后缀），不过回退原名；
                // 字体粒子（ef61003 等）的语言字形在变体树里，选错后缀会把「啾」放成日文字形
                if (!string.IsNullOrEmpty(Suffix) && cache.TryGetValue(name + Suffix, out var p)) return p;
                if (cache.TryGetValue(name, out p)) return p;
            }
            return null;
        }

        // PC 渲染兜底：bundle 里 Android blob / 无源码 shader（Custom/Particles/*EX、
        // Amplify/Particle_ScreenDistor、InternalErrorShader）在 DX11 上 isSupported=false → 粉红。
        // 首选游戏主力同款内置加色 shader，没有再退 Standard Unlit。
        static readonly Shader FallbackShader =
            Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Particles/Standard Unlit");
        static Texture2D blobTex;   // 原材质既没合成图也没贴图时的软圆点最后兜底

        /* 贴图真相（docs §5.7.5）：游戏粒子 shader 是**双贴图**——RGB 存 `_MainTex`/`_Texture`、
         * alpha 形状掩码存 `_AlphaTex`/`_AlphaTexture`（粉爱心/「啾」字的形状在掩码里）。
         * 单拷 _MainTex 会把全帧 RGB 当形状 → 白色光晕（首版验收暴露）。
         * export_unity.py 已把双贴图预合成为 RGBA PNG（alpha_png/particles/<材质名>.png），
         * 取图顺序：合成图 → **运行时合成** → 原材质 mainTexture/_Texture → BlobTex。
         *
         * 【Bug6 2026-11-19】设备端自解析管线不产出 alpha_png/particles/，真机 GLES3 上
         * 粒子 shader 也不 supported（走 FallbackShader = Legacy Additive），于是单拷
         * _MainTex（ETC1 RGB，alpha 恒 1）× Additive = **整矩形不透明**：
         * 用户看到的"粉色颜文字播放时约 0.2s 的白色正方形边框"。0.2s 是
         * colorOverLifetime 的 alpha 爬升 + op54/op55 的 Stop 时间窗。
         * 根因不是"贴图晚到"（前一版加的 Simulate 预热无效：Play 会重置；且真机不走 ManualSim），
         * 而是 **alpha 掩码从来没被乘进来**。这里在无合成图时现场合成。 */
        Texture2D FallbackTexFor(Material m)
        {
            var comp = stage.LoadPng(stage.Data.AlphaPngPath("particles/" + m.name));
            if (comp != null) return comp;
            // 运行时合成 _MainTex × _AlphaTex（与导出端逐像素同口径）
            var live = stage.CompositeAlphaTex(m, "particles/" + m.name);
            if (live != null) return live;
            if (m.HasProperty("_MainTex") && m.mainTexture is Texture2D t2) return t2;
            if (m.HasProperty("_Texture") && m.GetTexture("_Texture") is Texture2D t3) return t3;
            return BlobTex();
        }

        static Texture2D BlobTex()
        {
            if (blobTex != null) return blobTex;
            const int n = 64;
            blobTex = new Texture2D(n, n, TextureFormat.RGBA32, false, true);
            var px = new Color32[n * n];
            var c = new Color32(255, 255, 255, 255);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x - n / 2f + 0.5f) / (n / 2f), dy = (y - n / 2f + 0.5f) / (n / 2f);
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    c.a = (byte)Mathf.RoundToInt(255 * Mathf.Clamp01(1f - d));
                    px[y * n + x] = c;
                }
            blobTex.SetPixels32(px);
            blobTex.Apply(false, true);
            blobTex.name = "particle-fallback-blob";
            return blobTex;
        }
        // 【缓存污染防护 2026-11-07】粒子 bundle 走 CgStage.LoadBundleShared 进程级缓存，
        // 原始材质对象常驻内存。CgPage/CgActors.FixAllMaterialsInPlace 的全局扫描
        // （Resources.FindObjectsOfTypeAll）会把它们"就地"换成 Spine/Skeleton（贴图按名字
        // 在 alpha_png 顶层找不到 → 保留 ETC1 RGB）。下一次实例化 prefab 时本类看到
        // isSupported=true 就跳过 → 渲染器带污染材质：ETC1 RGB（alpha=1）× One/OneMinusSrcAlpha
        // = 整矩形不透明，表现为"文字粒子出现黑区/白块"（第一次播放正常、同会话再开剧本必坏）。
        // 对策：登记见过的原始粒子材质 —— 本类对它们无条件重建 fallback（自愈），
        // CgPage.FixAllMaterialsInPlace 则跳过它们（断根）。
        static readonly HashSet<Material> originalParticleMaterials = new HashSet<Material>();
        public static bool IsOriginalParticleMaterial(Material m) =>
            m != null && originalParticleMaterials.Contains(m);

        // 供探针/外部管线登记（真实登记路径在 FixUnsupportedShaders 内）
        public static void RegisterOriginalParticleMaterial(Material m)
        {
            if (m != null && !m.name.EndsWith("(fallback)", StringComparison.Ordinal))
                originalParticleMaterials.Add(m);
        }

        void FixUnsupportedShaders(GameObject root)
        {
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
                    // 登记原始材质（fallback 材质不登记）——防 spine 侧全局扫描就地污染（2026-11-07）。
                    originalParticleMaterials.Add(m);
                    /* 【Bug6 2026-11-20，游戏真值】加 isSupported 门槛：
                     * 游戏粒子 shader（Custom/Particles/Alpha Blended EX / AdditiveEX 等）在真机
                     * GLES3 有 blob（platforms [5,9] 实测），且是无条件 tex2D(_AlphaTex) 的双贴图
                     * 语义 —— supported 时应原样上屏，让 _AlphaTex 掩码生效（RGB 贴图自带的
                     * 出血白边被掩码裁掉）；旧实现无条件换 Legacy Additive + 单张 _MainTex，
                     * 白边×Additive=整矩形白块（0.2s 白框的形状成因）。
                     * 只有 isSupported=false（编辑器 DX11 / 老 GPU）才落到 fallback + 合成图。 */
                    if (m.shader.isSupported && !m.shader.name.StartsWith("Spine/", StringComparison.Ordinal))
                    {
                        LogFn($"[particle] shader 保留（supported，游戏真值双贴图路径）{m.shader.name}（{m.name}）");
                        continue;
                    }
                    /* shader 名是 Spine/* 的"supported"材质 = 被 spine 侧全局扫描污染过的粒子材质
                     * （2026-11-07 事故形态）—— 仍走重建 fallback 自愈。 */
                    var fb = FallbackShader != null && FallbackShader.isSupported
                        ? FallbackShader
                        : Shader.Find("Particles/Additive");
                    if (fb == null) continue;
                    var fixedMat = new Material(fb) { name = m.name + "(fallback)" };
                    fixedMat.mainTexture = FallbackTexFor(m);
                    if (m.HasProperty("_TintColor")) fixedMat.SetColor("_TintColor", m.GetColor("_TintColor"));
                    if (m.HasProperty("_Color")) fixedMat.color = m.color;
                    mats[i] = fixedMat;
                    changed = true;
                    LogFn($"[particle] shader 回退 {m.shader.name} -> {fb.name}（{m.name}）");
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        // ---------------------------------------------------------------- 五个 op 方法

        // CheckIdxInAyRange（0x2c17998）：不过 = 静默 return（真值如此，不推进、不报错）
        Entry InRange(int effIdx)
        {
            if (effIdx < 0 || effIdx >= list.Count) return null;
            return list[effIdx];
        }

        Transform ParentOf(int effPos)
        {
            switch (effPos)
            {
                case 0: return camParent;       // Camera（CG 模式 mCgCameraTrans；AVG 模式 mActorParentTrans——
                                                // 播放器无独立角色相机，统一挂相机，见 docs §10.2 D18）
                case 2: return cutParent;       // CgCut
                default: return cgParent;       // WithCG（含 3/5 等解码噪声：cbnz 落同分支）
            }
        }

        // SetParticle @0x21657c8。playTime/nextTime 单位秒（op 块已 /1000）。
        // 返回 nextTime 语义的等待毫秒（t<=0 → 0；t>0 → max(t,0.2)*1000），由 Runner 决定阻塞。
        public double SetParticle(int effIdx, int effPos, float x, float y, float z, int ease, float playTime, float nextTime)
        {
            var e = InRange(effIdx);
            if (e == null) return -1;
            if (e.objTrans == null) { LogFn($"[particle] {e.name} 未装载，SetParticle 跳过"); return -1; }
            e.effPos = effPos;
            var target = ParentOf(effPos);
            if (e.objTrans.parent != target) e.objTrans.SetParent(target, true);   // SetParentKeepScale（worldPositionStays 语义按游戏为保变换值）
            e.mover = null;                                                        // KillParticleMover
            var to = Vec.Of(x, y, z);
            if (playTime > 0)
            {
                var from = e.objTrans.localPosition;
                e.mover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = Mathf.Max(0, playTime) * 1000.0,
                    ease = ease, loop = CgLoop.None, from = Vec.Of(from.x, from.y, from.z), to = to,
                };
                e.moverTo = to;
                LogFn($"[particle] {e.name} pos tween ({from.x:F1},{from.y:F1},{from.z:F1})->({x:F1},{y:F1},{z:F1}) ease={ease} {playTime:F2}s effPos={effPos}");
            }
            else
            {
                e.objTrans.localPosition = new Vector3(x, y, z);
                LogFn($"[particle] {e.name} pos ({x:F1},{y:F1},{z:F1}) effPos={effPos}");
            }
            return GoNextWaitMs(nextTime);
        }

        public double SetParticleScale(int effIdx, float sx, float sy, float sz, int ease, float playTime, float nextTime)
        {
            var e = InRange(effIdx);
            if (e == null || e.objTrans == null) return -1;
            e.scaler = null;                                                       // KillParticleScaler
            var to = Vec.Of(sx, sy, sz);
            if (playTime > 0)
            {
                var s = e.objTrans.localScale;
                e.scaler = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = playTime * 1000.0,
                    ease = ease, loop = CgLoop.None, from = Vec.Of(s.x, s.y, s.z), to = to,
                };
                e.scalerTo = to;
                LogFn($"[particle] {e.name} scale tween ({s.x:F2},{s.y:F2},{s.z:F2})->({sx:F2},{sy:F2},{sz:F2}) ease={ease} {playTime:F2}s");
            }
            else
            {
                e.objTrans.localScale = new Vector3(sx, sy, sz);
                LogFn($"[particle] {e.name} scale ({sx:F2},{sy:F2},{sz:F2})");
            }
            return GoNextWaitMs(nextTime);
        }

        public double SetParticleRotate(int effIdx, float rx, float ry, float rz, int ease, float playTime, float nextTime)
        {
            var e = InRange(effIdx);
            if (e == null || e.objTrans == null) return -1;
            e.rotater = null;                                                      // KillParticleRotater
            var to = Vec.Of(rx, ry, rz);
            if (playTime > 0)
            {
                var r = e.objTrans.localEulerAngles;
                e.rotater = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = playTime * 1000.0,
                    ease = ease, loop = CgLoop.None, from = Vec.Of(r.x, r.y, r.z), to = to,
                };
                e.rotaterTo = to;
                LogFn($"[particle] {e.name} rot tween ({r.x:F1},{r.y:F1},{r.z:F1})->({rx:F1},{ry:F1},{rz:F1}) ease={ease} {playTime:F2}s");
            }
            else
            {
                e.objTrans.localEulerAngles = new Vector3(rx, ry, rz);
                LogFn($"[particle] {e.name} rot ({rx:F1},{ry:F1},{rz:F1})");
            }
            return GoNextWaitMs(nextTime);
        }

        // GoNextWait(t, immediate: true)：t<=0 → 0（立即推进）；t>0 → max(t, 0.2)s（docs §1.5）
        static double GoNextWaitMs(float t)
        {
            if (t <= 0) return 0;
            return Math.Max(t, 0.2f) * 1000.0;
        }

        // TParticle.Play @0x2186db0
        public void PlayParticle(int effIdx, bool isPlay, bool isLoop, bool forcePlay, float playSpeed)
        {
            var e = InRange(effIdx);
            if (e == null || e.particleSys == null) return;
            if (!isPlay) { Stop(e); return; }
            Play(e, isLoop, forcePlay, playSpeed);
        }

        void Stop(Entry e)
        {
            // TParticle.Stop：Stop(withChildren=true, StopEmittingAndClear)
            e.particleSys.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            e.playing = false;
            e.playEndTime = 0;
            LogFn($"[particle] {e.name} stop");
        }

        void Play(Entry e, bool isLoop, bool forcePlay, float playSpeed)
        {
            if (e.particleSys.isPlaying)
                e.particleSys.Stop(true, ParticleSystemStopBehavior.StopEmitting);   // Stop_2：不清空
            // 非 loop：mPlayEndTime = mGameSec + duration（绝对时刻，EffectItem 自动停）
            e.isLoopEff = isLoop;
            e.playEndTime = isLoop ? 0 : GameSec + e.particleSys.main.duration;
            // (mAvgParticleFlag | forcePlay) == 0 → 不播（真值直接 return）
            if (!FlagOn && !forcePlay) { LogFn($"[particle] {e.name} 粒子开关关且非 forcePlay，不播"); return; }
            var main = e.particleSys.main;
            main.simulationSpeed = Mathf.Max(0.0001f, playSpeed);
            foreach (var ps in e.subSystems)
            {
                if (ps == null) continue;
                var m = ps.main;
                m.simulationSpeed = Mathf.Max(0.0001f, playSpeed);
            }
            e.particleSys.Play(true);
            e.playing = true;
            LogFn($"[particle] {e.name} play loop={isLoop} force={forcePlay} speed={playSpeed:F2} dur={e.particleSys.main.duration:F2}s");
        }

        // PlayGroupParticle @0x21660d0
        public void PlayGroupParticle(int effIdxS, int effIdxE, int playType, float updateTime, int forcePlay)
        {
            if (effIdxE <= effIdxS) return;                    // 真值：<= 直接 return
            if (playType != 0)
            {
                groupStart = effIdxS; groupEnd = effIdxE; groupType = playType;
                groupTime = updateTime; groupDt = 0;
                groupPra = effIdxS; groupForce = forcePlay > 0;
                UpdatePlayParticleGroup();
            }
            else
            {
                groupType = 0;
                for (int i = effIdxS; i < effIdxE; i++)
                {
                    var e = InRange(i);
                    if (e != null && e.particleSys != null) Stop(e);
                }
                LogFn($"[particle] 组停 [{effIdxS},{effIdxE})");
            }
        }

        // UpdatePlayParticleGroup @0x2164a74
        public void UpdatePlayParticleGroup()
        {
            switch (groupType)
            {
                case 1:    // Random：Random.Range(start, end+1)（含端点）
                {
                    int idx = UnityEngine.Random.Range(groupStart, groupEnd + 1);
                    var e = InRange(idx);
                    if (e != null && e.particleSys != null)
                        Play(e, isLoop: false, groupForce, 1f);
                    LogFn($"[particle] 组 Random idx={idx} [{groupStart},{groupEnd}]");
                    break;
                }
                case 2:    // Loop：PlayPra 越界或 > endIdx → 回 startIdx
                {
                    if (groupPra < 0 || groupPra >= list.Count || groupPra > groupEnd)
                        groupPra = groupStart;
                    var e = InRange(groupPra);
                    if (e != null && e.particleSys != null)
                        Play(e, isLoop: false, groupForce, 1f);
                    LogFn($"[particle] 组 Loop idx={groupPra}");
                    groupPra++;
                    break;
                }
                case 3:    // PingPong：idx=|PlayPra|；过端点往回弹（1-endIdx 起，负向走回 0 再回升）
                {
                    int idx = Mathf.Abs(groupPra);
                    var e = InRange(idx);
                    if (e != null && e.particleSys != null)
                        Play(e, isLoop: false, groupForce, 1f);
                    LogFn($"[particle] 组 PingPong idx={idx} (pra={groupPra})");
                    groupPra++;
                    if (groupPra > groupEnd) groupPra = 1 - groupEnd;
                    break;
                }
            }
        }

        // SetParticleSortOrder @0x2165594：particleSortGroup 为空的 prefab（如 ef61009）真值直接跳过，
        // 不写 renderer 排序——顺序严格对齐。
        public void SetParticleSortOrder(int effIdx, int sortOrder)
        {
            var e = InRange(effIdx);
            if (e == null || e.gObj == null) return;
            var sg = e.gObj.GetComponent<UnityEngine.Rendering.SortingGroup>();
            if (sg == null) { LogFn($"[particle] {e.name} 无 SortingGroup，sortOrder 忽略（真值）"); return; }
            sg.sortingOrder = sortOrder;
            e.sortOrder = sortOrder;
            // EffectItem.SetSortingGroup 的子 renderer 排序同步（真值走 RendererSortOrder 组件）
            foreach (var r in e.gObj.GetComponentsInChildren<Renderer>(true))
                r.sortingOrder = sortOrder;
            LogFn($"[particle] {e.name} sortOrder={sortOrder}");
        }

        // ---------------------------------------------------------------- 每帧推进

        // 返回是否有变化（需要渲染）。dt = 模拟帧长（秒）。
        public bool Update(double now, float dt)
        {
            bool dirty = false;
            // 组播计时（UI_Avg.Update 0x216298c：time>0 && playType>=1 && CheckTimeOut_Delta）
            if (groupTime > 0 && groupType >= 1)
            {
                groupDt += dt;
                if (groupDt >= groupTime)
                {
                    groupDt = 0;
                    UpdatePlayParticleGroup();
                    dirty = true;
                }
            }
            foreach (var e in list)
            {
                if (e.gObj == null) continue;
                bool touched = false;
                if (e.mover != null)
                {
                    var s = e.mover.At(now);
                    var f = e.mover.from;
                    e.objTrans.localPosition = new Vector3(
                        f.x + (e.moverTo.x - f.x) * s.k,
                        f.y + (e.moverTo.y - f.y) * s.k,
                        f.z + (e.moverTo.z - f.z) * s.k);
                    if (s.done) e.mover = null;
                    touched = true;
                }
                if (e.scaler != null)
                {
                    var s = e.scaler.At(now);
                    var f = e.scaler.from;
                    e.objTrans.localScale = new Vector3(
                        f.x + (e.scalerTo.x - f.x) * s.k,
                        f.y + (e.scalerTo.y - f.y) * s.k,
                        f.z + (e.scalerTo.z - f.z) * s.k);
                    if (s.done) e.scaler = null;
                    touched = true;
                }
                if (e.rotater != null)
                {
                    var s = e.rotater.At(now);
                    var f = e.rotater.from;
                    e.objTrans.localEulerAngles = new Vector3(
                        f.x + (e.rotaterTo.x - f.x) * s.k,
                        f.y + (e.rotaterTo.y - f.y) * s.k,
                        f.z + (e.rotaterTo.z - f.z) * s.k);
                    if (s.done) e.rotater = null;
                    touched = true;
                }
                // EffectItem.Update 等价：playEndTime 过点 → Stop；播完不销毁（等价于视觉停止）
                if (e.particleSys != null)
                {
                    if (ManualSim && e.playing)
                    {
                        // 无头：手动推进整棵粒子树。Simulate 一次会把系统置为 paused
                        //（文档："fast-forwards..., then pauses"），所以守卫用自维护的 playing
                        // 标志，不能看 isPlaying。speed 参与推进量。
                        var m = e.particleSys.main;
                        e.particleSys.Simulate(Mathf.Max(0f, (float)(dt * m.simulationSpeed)), true, false);
                        touched |= e.particleSys.particleCount > 0;
                    }
                    if (e.playEndTime > 0 && e.playEndTime < GameSec)
                    {
                        e.playEndTime = 0;
                        e.particleSys.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        e.playing = false;
                        touched = true;
                        LogFn($"[particle] {e.name} 自动停止（mPlayEndTime 过点）");
                    }
                    else if (e.playing && e.playEndTime <= 0 && !e.particleSys.IsAlive(true))
                    {
                        e.playing = false;      // 循环粒子永不进来；单发粒子播完后记停止
                    }
                }
                dirty |= touched;
            }
            return dirty;
        }
    }
}
