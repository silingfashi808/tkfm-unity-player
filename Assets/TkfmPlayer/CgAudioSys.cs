// 音频：BGM(op10) / 语音(op1) / 音效(op11、spine event) / 循环轨(op30/31) / 位置音登记表(op29)。
// headless（无音频设备/无头验收）下不加载、不播放，语音时长用 manifest 实测值。
// 【B3 2026-11-11】op29 是真值里的"登记表"（DoSetSoundByPos 只写 mSoundByPosDic），
// 由 CG 骨架的动画事件 SE_0N 触发 → 随机取区间内一个音效播一次；不再是"开一条循环轨"。
// 【F5 2026-11-14】循环轨音量链按反汇编真值对齐（work/out/disasm_loop_voice/）：
// op30 循环人声走"环绕音效"轨（=游戏 LoopVoiceVol，不含角色声分量），
// op31 循环音效走"音效"轨（=SEVol，不再用自造的 0.7 基数）；滑条改动经
// SetVolume→ApplyAll 即时作用于在途循环源（对齐 UI_Avg.OnLoopVoiceChanged @0x21724dc
// 遍历 mLoopVoiceBoxDic 逐盒 SpVol=新值×0.01 + ChangeVol 的即时性）。
// 【F5b 2026-11-14】3D 空间化按反汇编真值落地（work/out/disasm_spatial/）：
// 句语音 Play3DVoice / op30 PlayLoopVoice3D 挂到 CG 页角色槽 voiceTrans（Voice_XX 节点，
// 缺节点回退 CG 根）、spatialBlend=1 + min=0.2/max=1.0 + CustomRolloff(mVoiceRollOff 曲线)；
// op30 升级为逐角色槽（mLoopVoiceBoxDic 真值，多角色并发），闪避只压当前角色、句尾复原全部；
// CG 事件音效 3D 挂 soundPositionList[posID]（SE_XX 节点，越界静默），基数 1 不设 RollOff；
// op31 真值恒 2D（AudioSys.mSoundBox 根 + is3D=0）不动。listener 每帧平移到 CG 相机
// 位置（AudioSys.UpdatePos 真值行为）。曲线与参数真值见类头 F5b 注释与 dump_cg_voicepos.py。
// 【F5c 2026-11-17】3D 源一律 dopplerLevel=0（NewSource）。实机（MuMu）在运镜中听到
// "氦气音 / 音调扫变后语音提前消失"：listener 每帧被搬到相机 (mx,my,-100)（Tick :911），
// 音源挂 Voice_XX（世界 z≈pushZ），听者↔音源连线几乎沿 z 轴——op21/26 的 push 补间速度
// 几乎 1:1 落在径向（语料 9726 条复算 p90=152 u/s → pitch≈1.8，17.6% ≥100 u/s、3.2% 超音速
// = pitch 钳 3 一句台词 0.33s 播完，听感"提前消失"；pan 补间 p99=273 u/s 按相机-音源 x/y 距
// 投影后 p99 pitch≈1.2~1.6），op26 的 Yoyo/Restart 往复使 pitch 在一句内反复扫变。
// dopplerLevel 是真值反汇编里不存在的属性（SoundBox 也不写），游戏没有任何速度感意图 → 全关。
// 根因复算脚本：D:/手游文件夹/tkfm/work/tools/verify_doppler_speed_20261117.py；
// 文件侧排除：31007 个 mp3 帧级全量校验 0 损坏（verify_mp3_integrity_20261117.py）。
// 残差（未修，TODO 登记）：listener z=-100 而 maxDistance=1 → CustomRolloff 全程出界
// （clamp 语义 = 恒 0.5 增益），真值曲线（m_Pre/PostInfinity=2 Loop）近场设计未生效。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace TkfmPlayer
{
    public class CgAudioSys
    {
        public CgData data;
        public MonoBehaviour host;
        public bool Enabled = true;                  // false = headless
        public Action<string> LogFn = s => { };
        // 【F5b】3D 语音挂点来源（CgRunner ctor 接线 = CgActors 实例；probe 可留 null 走 2D）。
        // 真值链：Play3DVoice/PlayLoopVoice 用 mCgDic[mNowCgPicID].transVoiceAy[present].voiceTrans，
        // CG 事件音效用 GSpineCGObj.soundPositionList[posID]（见 CgActors 三个查询入口的注释）。
        public CgActors actors;
        // 【F5b】listener 跟随：真值 UI_Avg.Update @0x21626ec 起（IsPlaying && mCgCameraTrans!=null）
        // 每帧 AudioSys.UpdatePos(mCgCameraTrans.position)（@0x24f77bc → mTransRoot.set_position，
        // 只写 position 不写旋转）——AudioSys rig（含 2D 盒子根）整体平移到 CG 相机位置，
        // 3D 盒子（min=0.2/max=1）只有在 listener 跟着相机时才有正确的距离衰减。
        // 组件挂点未反汇编到（AudioSys.Awake 只调 AudioListener.volume 静态属性，无 AddComponent），
        // 按行为等价实现：Tick 里把场景中的 AudioListener 移到本 Transform 的位置。
        public Transform ListenerFollow;
        Transform listenerT;

        AudioSource bgmSource;
        int bgmId;
        readonly Dictionary<string, AudioClip> clipCache = new Dictionary<string, AudioClip>();
        readonly Dictionary<string, AssetBundle> bundleAudioBundles = new Dictionary<string, AssetBundle>();
        readonly List<AudioSource> oneShots = new List<AudioSource>();
        readonly Dictionary<string, AudioSource> loopSources = new Dictionary<string, AudioSource>();   // 'se'(op31)。
        // 【F5b】op30 循环人声不再进这个单槽字典——真值是逐角色字典
        // mLoopVoiceBoxDic Dictionary<int,SoundBox>（UI_Avg+0x1A8），多角色可并发循环。
        // 每个循环槽的请求号：StopLoopInternal 递增 → 在途加载落地时比对不上就丢弃。
        // 真值的 SoundBox 是同步建好的对象（stop 作用在对象上、之后加载完成也只落在该对象），
        // 我们的轨是"加载完才建"，没有这个号就会把 stop 之后才落地的加载又播起来（B3 之一）。
        readonly Dictionary<string, int> loopReq = new Dictionary<string, int>();
        // 【F5b】op30 逐角色循环人声槽（真值 mLoopVoiceBoxDic 的等价物；key = 归一 actorIdx）。
        sealed class LoopVoiceSlot { public AudioSource src; public int req; public float duck = 1f; }
        readonly Dictionary<int, LoopVoiceSlot> loopVoiceSlots = new Dictionary<int, LoopVoiceSlot>();
        int voice3DNowActor;               // 真值 m3DVoiceNowActorIdx（UI_Avg+0xFC）：最近一次
                                           // Play3DVoice 落位的角色；2D PlayVoice 不改写它（真值同）
        // 句语音激活窗（ms 时钟，= Tick 的 now 口径）：起播时 lastTick + 时长×1000，
        // StopVoiceBox 清零。真值 get_IsVoicePlaying @0x21621fc = mVoiceBox/m3DVoiceBox 的
        // mIsPlaying(0x28)||IsLoading(0x5D)（快进时恒 false）——播放器用"窗口 + 音源实际在播"
        // 的并集等价：加载窗口（IsLoading）由窗口覆盖，自然播完由 isPlaying 覆盖。
        double voiceActiveUntil;
        double bgmFadeT0;
        double lastTick;
        public const float BgmVol = 0.5f;

        /* ---- F5b 3D 空间化参数（全部按反汇编定案，RVA 见注释）----
         * SoundBox.Awake @0x24fa53c：AddComponent<AudioSource> 后
         *   minDistance = 0.2（rodata 0xbe1a38，@0x24fa5e8 ldr s0,[x8,#0xa38]）、
         *   maxDistance = 1.0（@0x24fa5fc fmov s0,#1.0）、playOnAwake=false；
         * AudioSys.CreateSoundBox @0x24f648c..0x24f64a0：is3D ? 1.0 : 0.0 → set_SpatialFactor
         *   （@0x24f6790 → mSound.spatialBlend）；
         * SoundBox.SetCustomRollOff @0x24fadd8：curve!=null → rolloffMode=Custom(2)（@0x24fadf4
         *   mov w1,#2 → AudioSource.set_rolloffMode）+ SetCustomCurve(CustomRolloff=0, curve)
         *   （@0x24fae1c）；curve==null → rolloffMode=Logarithmic(0)。
         * 只有句语音（Play3DVoice @0x216d55c）和 op30 循环人声（PlayLoopVoice @0x216c1f4）
         * 会 SetCustomRollOff(mVoiceRollOff)；CG 事件音效（OnCgEvent @0x2170674）不设。
         * mVoiceRollOff 曲线真值 = CG prefab soundpos/Voice_01 上 Com_HotTweenCurve
         * .mTweenEaseCurveAy[0]（CreateSpineCG 尾段 @0x2866c70 GetComponent → 数组[0] →
         * GSpineCGObj.voiceRollOff(0x80)；ShowCGPic @0x216e604 复制到 UI_Avg.mVoiceRollOff(0x2D0)）。
         * 实测（work/tools/dump_cg_voicepos.py，cg00011/cg10011 一致，weightedMode=None）：
         *   t=0.00 v=1.0（in=0 out=0）
         *   t=0.25 v=1.0（in=0 out=-1.81940758228302）
         *   t=1.00 v=0.5（in=0 out=0）
         * 即：距 0.2~0.25u 满音量，之后向 1u 处衰减到 0.5（配合 maxDistance=1，1u 外按
         * CustomRolloff 曲线外推/Clamp）。 */
        static AnimationCurve voiceRollOffCurve;
        public static AnimationCurve VoiceRollOffCurve
        {
            get
            {
                if (voiceRollOffCurve == null)
                {
                    voiceRollOffCurve = new AnimationCurve(
                        new Keyframe(0.00f, 1.0f, 0f, 0f),
                        new Keyframe(0.25f, 1.0f, 0f, -1.81940758228302f),
                        new Keyframe(1.00f, 0.5f, 0f, 0f));
                }
                return voiceRollOffCurve;
            }
        }

        /// <summary>TransformUtil.SetParentReset @0x2593f54 的等价：换父并把局部变换归零
        /// （真值 GetIndependentSoundBox 内部与 Play3DVoice/PlayLoopVoice 的复用路径都走它）。</summary>
        static void SetParentReset(Transform t, Transform parent)
        {
            t.SetParent(parent, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
        }

        /* ---- op29 的音效登记表（真值 UI_Avg.mSoundByPosDic，字段 0x2C0）----
         * op29 DoSetSoundByPos(posID, idS, idE) @0x216bdac **只登记不发声**：
         *   idS<1 → 删表项；否则 mSoundByPosDic[posID] = TPosSound(idS,idE)。
         * 消费端是 CG 骨架的动画事件（见 PlayCgEventSound）。 */
        struct PosSound { public int idS, idE; }
        readonly Dictionary<int, PosSound> soundByPos = new Dictionary<int, PosSound>();

        /* ---- 人声单槽（真值 UI_Avg.mVoiceBox 字段 0x180 / m3DVoiceBox 字段 0x188）----
         * DoTalk @0x21652b0 / 0x21652fc 在起播本句人声之前先调 StopVoiceBox @0x216d2c0
         * （里面：mVoiceBox != null && isPlaying → SoundBox.StopSound，字段置空，
         *   再对 m3DVoiceBox 做同样的事），ShowCGPic @0x216e474（op16）也调一次。
         * 所以游戏里同一时刻只有一段句语音，不会叠。 */
        AudioSource voiceSource;
        AudioSource voice3DSource;
        /* 每槽递增请求号（gen 的槽级版）：LoadClip 落地时槽号已前进 = 这句在真值里
         * 已被后续 StopVoiceBox（下一句 DoTalk / op16 / StopEverything）掐掉，直接丢弃。
         * 不能在回调里掐槽 occupant —— 旧句未缓存（异步下载）而新句缓存命中（同步起播）时，
         * 旧句的完成回调会把新句杀掉、让旧句盖在新句台词上（本地 file:// 完成顺序不保证）。 */
        int voiceReq2D;
        int voiceReq3D;
        public int VoiceStartCount { get; private set; }
        public int VoiceStopCount { get; private set; }

        /// <summary>mGoSpeedMode：快进期间句语音一律不出声（真值 PlayVoice @0x216d654 直接 return）。</summary>
        public bool SpeedMode;

        // ---- 分轨音量总线（游戏 UI_Avg.CanvasSetting 的 5 条轨）----
        // master 乘在所有轨之上；muted 直接把增益归零（不用 AudioListener.pause，
        // 那个是图鉴的暂停语义）。所有 AudioSource 都登记在 live 里，改音量即时生效
        // （对齐真值 SoundBox 的 Observable 订阅：SoundBox.Awake @0x24fa5c0 → Subscribe，
        //   OnSEVol/OnVoiceVol/OnVolume 落地即 ChangeVol）。
        //
        // 【F5 2026-11-14 音量链定案（RVA 见各 op 注释）】游戏 5 行滑条：
        //   Vol(master) / BGM / Sound(音效=se) / Voice(角色声=voice) / Surround(环绕音效=ambient)。
        // SoundBox.get_RealVol @0x24fa4a8：volume = base × AudioSys.mMainVolume(0x48) × mFadeFactor(0x34)，
        //   base = UseSpVol(0x5f) ? SpVol(0x60) : (GFunction.IsVoice(id) ? mVoiceVol(0x30) : mVol(0x2c))；
        // mVol 由 Sound observable 实时喂（=SEVol），mVoiceVol 由 Voice observable 实时喂（=VoiceVol）。
        // 由此：
        //   op30 循环人声 → Track.Ambient（环绕音效）：PlayLoopVoice3D @0x216bf14 置
        //     UseSpVol=true(0x216c20c strb #1,[x22,#0x5f])、SpVol=GPlayerPrefs.get_AvgLoopVol
        //     (0x216c210 bl 0x285b040; 0x216c214 str s0,[x22,#0x60])——**不受角色声滑条影响**；
        //   op31 循环音效 → Track.Se（音效）：PlayLoopSound @0x216c298 不碰 SpVol/UseSpVol，
        //     base = mVol = SEVol——**不挂 ambient 轨**（web main.js 的旧口径 op31→ambient 是错的）。
        public const int TrackCount = 5;
        public enum Track { Master = 0, Bgm = 1, Se = 2, Voice = 3, Ambient = 4 }
        public static readonly string[] TrackKeys = { "master", "bgm", "se", "voice", "ambient" };
        public readonly float[] Vol = { 1f, 1f, 1f, 1f, 1f };
        public bool Muted;
        sealed class LiveSource { public AudioSource src; public int track; public float baseVol; public float fade = 1f; }
        readonly List<LiveSource> live = new List<LiveSource>();

        public float Gain(int track) => Muted ? 0f : Vol[0] * Vol[Mathf.Clamp(track, 0, TrackCount - 1)];
        public float VolumeOf(int track) => Vol[Mathf.Clamp(track, 0, TrackCount - 1)];
        public bool IsMuted => Muted;
        public float[] VolumesCopy() => (float[])Vol.Clone();
        public int LiveCount { get { Prune(); return live.Count; } }
        public float[] LiveVolumes()
        {
            Prune();
            var a = new float[live.Count];
            for (int i = 0; i < live.Count; i++) a[i] = live[i].src != null ? live[i].src.volume : 0f;
            return a;
        }
        void Prune() { live.RemoveAll(r => r.src == null); }
        void Apply(LiveSource r) { if (r.src != null) r.src.volume = Mathf.Clamp01(r.baseVol * r.fade * Gain(r.track)); }
        public void ApplyAll() { Prune(); foreach (var r in live) Apply(r); }
        public void SetVolume(int track, float v)
        {
            if (track < 0 || track >= TrackCount) return;
            Vol[track] = Mathf.Clamp01(v);
            ApplyAll();
        }
        public void SetMuted(bool m) { Muted = m; ApplyAll(); }
        public void LoadState(float[] vol, bool muted)
        {
            if (vol != null) for (int i = 0; i < TrackCount && i < vol.Length; i++) Vol[i] = Mathf.Clamp01(vol[i]);
            Muted = muted;
            ApplyAll();
        }
        void Forget(AudioSource src) { live.RemoveAll(r => r.src == src || r.src == null); }
        void SetFade(AudioSource src, float f)
        {
            foreach (var r in live) if (r.src == src) { r.fade = f; Apply(r); }
        }

        public CgAudioSys(CgData data, MonoBehaviour host)
        {
            this.data = data;
            this.host = host;
        }

        public static AudioType TypeOf(string rel)
        {
            string ext = Path.GetExtension(rel)?.ToLowerInvariant();
            switch (ext)
            {
                case ".mp3": return AudioType.MPEG;
                case ".wav": return AudioType.WAV;
                case ".ogg": return AudioType.OGGVORBIS;
                default: return AudioType.UNKNOWN;
            }
        }

        IEnumerator LoadClip(string rel, Action<AudioClip> done)
        {
            if (clipCache.TryGetValue(rel, out var cached) && cached != null) { done(cached); yield break; }
            int g = gen;   // 跨批量清（ClearAudioCache）的在途装载：落地时代号已变 = 已被剧本边界作废，不再入缓存
            // 装载耗时（>30ms 才打）：2026-11-30 角色鉴赏「首点卡一下」的取证钩子 ——
            // 散文件路径 = SendWebRequest + DownloadHandlerAudioClip.GetContent（mp3 解码），
            // bundle 路径 = 整包 ReadAllBytes+LoadAllAssets（见 LoadClipFromBundle）。
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 【设备端音频名表 P6】"<bundleFile>/<assetName>" 形态 = bundle 名表条目：
            // 直接 LoadAsset<AudioClip>，时长走装载后的真值（CacheDuration 回填推进门）。
            if (rel.Contains(".bundle/"))
            {
                yield return LoadClipFromBundle(rel, g, done);
                yield break;
            }
            string path = data.AudioPath(rel);
            string uri = "file:///" + path.Replace('\\', '/').Replace(" ", "%20");
            using (var req = UnityWebRequestMultimedia.GetAudioClip(uri, TypeOf(rel)))
            {
                yield return req.SendWebRequest();
                if (req.isNetworkError || req.isHttpError || req.downloadHandler == null)
                {
                    LogFn($"[audio] 加载失败 {rel}: {req.error}");
                    done(null);
                    yield break;
                }
                long msNet = sw.ElapsedMilliseconds;
                var clip = DownloadHandlerAudioClip.GetContent(req);
                if (sw.ElapsedMilliseconds >= 30)
                    LogFn($"[audio] 装载 {rel} {sw.ElapsedMilliseconds}ms（请求 {msNet}ms / 解码 {sw.ElapsedMilliseconds - msNet}ms）");
                if (clip != null) clip.name = rel;
                if (g == gen && clip != null) clipCache[rel] = clip;   // null 不入缓存（= 永久 miss 反复重载）
                done(clip);
            }
        }

        /// <summary>
        /// 角色鉴赏首点预热：把一条语音装配进 <see cref="clipCache"/>（不播放、不改任何播放状态）。
        /// 散文件路径（PC / APK 载荷里的 mp3）在这里就是 UnityWebRequest + mp3 解码，
        /// 预热点过之后播放期再取是纯字典命中。bundle 名表条目不走这里
        /// （整包解码交给 <see cref="PreloadBundleAsync"/>，单条 LoadAsset 对这批包不可靠）。
        /// </summary>
        public void WarmVoice(string name)
        {
            if (!Enabled || SpeedMode) return;
            string rel = data.ResolveVoice(name);
            if (rel == null || rel.Contains(".bundle/")) return;
            if (clipCache.ContainsKey(rel)) return;
            host.StartCoroutine(LoadClip(rel, _ => { }));   // 装载即入缓存，回调丢弃
        }

        // bundle 名表装载：LoadAsset 后 Unload(false)（保留已加载 clip 的数据本体）。
        // 时长回填（推进门在装载后取，P6 契约）；miss 不入缓存。
        // 【Bug2 2026-11-18 定案】LoadAsset<AudioClip>(短名) 对这批 mp3 bundle 系统性 NULL：
        // GetAllAssetNames 返回**小写归一路径**（assets/resourcesbuild/music/bgm1/bgm002.mp3），
        // 但 LoadAsset 匹配需要**真实大小写全路径**（Assets/ResourcesBuild/...，Editor 探针实测：
        // 短名/带扩展名/小写全路径全 NULL，只有真实大小写全路径命中）。跨版本最稳口径 =
        // LoadAllAssets<AudioClip>() 按 name 过滤。
        // 【2026-11-18 卡顿修复】sound 包平均 46 clip/包，每次 miss 都整包解码只为拿 1 个
        // → 实机人声起播前卡 0-4s。bundleClipCache = bundleFile → 全部 clip 按 name 收纳：
        // 同包第一句付一次整包解码，其后包内任意 clip 直接命中（与 PC 版散文件 clipCache
        // 全量驻留同内存口径；剧本边界 ClearAudioCache 一并清）。
        // 【2026-11-19 BGM 无声修复】Streaming clip 需要 bundle 数据源活着；改为保存
        // bundleAudioBundles[bundleFile] = ab，不再 Unload，等待 ClearAudioCache 统一卸载。
        readonly Dictionary<string, Dictionary<string, AudioClip>> bundleClipCache =
            new Dictionary<string, Dictionary<string, AudioClip>>();

        IEnumerator LoadClipFromBundle(string rel, int g, Action<AudioClip> done)
        {
            int slash = rel.IndexOf('/');
            string bundleFile = slash > 0 ? rel.Substring(0, slash) : rel;
            string asset = slash > 0 ? rel.Substring(slash + 1) : rel;
            // 包级缓存命中：零 IO 零解码
            if (bundleClipCache.TryGetValue(bundleFile, out var pack))
            {
                var hit = pack.TryGetValue(asset, out var c0) ? c0 : null;
                if (hit != null)
                {
                    data.CacheDuration(rel, hit.length);
                    if (g == gen) clipCache[rel] = hit;
                    done(hit);
                    yield break;
                }
                LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}，已装载过整包）");
                done(null);
                yield break;
            }
            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            if (!LoadBundlePack(bundleFile, g, out var pack2, out int clipN))
            {
                done(null);
                yield break;
            }
            long msPack = sw2.ElapsedMilliseconds;
            var clip = pack2 != null && pack2.TryGetValue(asset, out var c1) ? c1 : null;
            if (clip != null)
            {
                data.CacheDuration(rel, clip.length);
                if (g == gen) clipCache[rel] = clip;
            }
            else LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}）");
            if (msPack >= 30) LogFn($"[audio] 整包 {bundleFile} {msPack}ms（{clipN} clip，取 {asset}）");
            done(clip);
        }

        /// <summary>
        /// bundle 装载 + 整包解码，写进 bundleClipCache。同步、主线程、代价随包体积线性增长，
        /// 由 <see cref="LoadClipFromBundle"/>（播放期 miss）与 <see cref="PreloadBundle"/>（loading 窗口）共用。
        /// 【2026-11-27 卡顿归因】实测播放期 &gt;400ms 的尖峰全部出自这里：语音包 4.4MB 的
        /// ReadAllBytes + LoadFromMemory + LoadAllAssets&lt;AudioClip&gt;（平均 46 clip/包）在主线程一次做完。
        /// </summary>
        bool LoadBundlePack(string bundleFile, int g, out Dictionary<string, AudioClip> pack, out int clipCount)
        {
            pack = null;
            clipCount = 0;
            string path = data.BundlePath(bundleFile);
            if (!File.Exists(path))
            {
                LogFn($"[audio] bundle 缺失 {bundleFile}");
                return false;
            }
            byte[] bytes = File.ReadAllBytes(path);
            var ab = AssetBundle.LoadFromMemory(CgUpdateUnpacker.Stripped(bytes));
            if (ab == null)
            {
                LogFn($"[audio] bundle 装载失败 {bundleFile}");
                return false;
            }
            var pack2 = new Dictionary<string, AudioClip>();
            try
            {
                foreach (var c in ab.LoadAllAssets<AudioClip>())
                {
                    if (c == null) continue;
                    pack2[c.name] = c;
                    clipCount++;
                }
            }
            catch (Exception e)
            {
                LogFn($"[audio] bundle 资产异常 {bundleFile}: {e.Message}");
            }
            // 【2026-11-19】不 Unload：Streaming clip 依赖 bundle 数据源。
            // 保存 bundle 与 clip 包，待 ClearAudioCache 统一卸载。
            if (g == gen)
            {
                bundleClipCache[bundleFile] = pack2;
                bundleAudioBundles[bundleFile] = ab;
            }
            else ab.Unload(false);   // 过期装载（剧本边界已清场）：不写回缓存，直接卸掉句柄
            pack = pack2;
            return true;
        }

        /// <summary>同步版预载：给没有 loading 窗口的入口（开场剧本 / R / N / B）兜底用。
        /// 图鉴路径一律走 <see cref="PreloadBundleAsync"/>，否则 loading 图标会整段冻住。</summary>
        public void PreloadBundle(string bundleFile)
        {
            if (string.IsNullOrEmpty(bundleFile) || bundleClipCache.ContainsKey(bundleFile)) return;
            if (!Enabled) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (LoadBundlePack(bundleFile, gen, out _, out int n))
                LogFn($"[preload] audio {bundleFile} {n} clip {sw.ElapsedMilliseconds}ms（同步）");
        }

        /// <summary>
        /// PrepareScript 窗口用：把剧本会用到的一个音频包整包装载进 bundleClipCache，
        /// 播放期首次发声就变成纯字典命中（零 IO、零解码）。已缓存则立即返回。
        /// 不改音质/音量/时序 —— 只把首次装载的成本从播放期挪到 loading。
        ///
        /// 【为什么用协程 + LoadAllAssetsAsync】实测同步版单包 183~914ms，loading 的翻转
        /// 图标会整段冻住，观感比播放期卡顿更差。读盘与 bundle 反序列化 Unity 没有异步 API
        /// （仍同步，实测占小头），整包解码走 LoadAllAssetsAsync 由引擎分摊到多帧。
        /// </summary>
        public IEnumerator PreloadBundleAsync(string bundleFile)
        {
            if (string.IsNullOrEmpty(bundleFile) || bundleClipCache.ContainsKey(bundleFile)) yield break;
            if (!Enabled) yield break;
            string path = data.BundlePath(bundleFile);
            if (!File.Exists(path)) { LogFn($"[preload] audio 缺包 {bundleFile}"); yield break; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] bytes = File.ReadAllBytes(path);
            var ab = AssetBundle.LoadFromMemory(CgUpdateUnpacker.Stripped(bytes));
            long msLoad = sw.ElapsedMilliseconds;
            if (ab == null) { LogFn($"[preload] audio 装载失败 {bundleFile}"); yield break; }
            var req = ab.LoadAllAssetsAsync<AudioClip>();
            while (!req.isDone) yield return null;      // 解码由引擎分帧，图标照转
            long msDecode = sw.ElapsedMilliseconds - msLoad;
            var pack2 = new Dictionary<string, AudioClip>();
            if (req.allAssets != null)
            {
                foreach (var o in req.allAssets)
                {
                    var c = o as AudioClip;
                    if (c == null) continue;
                    pack2[c.name] = c;
                }
            }
            bundleClipCache[bundleFile] = pack2;
            bundleAudioBundles[bundleFile] = ab;
            LogFn($"[preload] audio {bundleFile} {pack2.Count} clip {sw.ElapsedMilliseconds}ms（反序列化 {msLoad}ms / 解码 {msDecode}ms）");
        }

        /// <summary>包是否已整包装载（预载幂等与冒烟断言用）。</summary>
        public bool IsBundleLoaded(string bundleFile) =>
            !string.IsNullOrEmpty(bundleFile) && bundleClipCache.ContainsKey(bundleFile);

        /// <summary>
        /// 音频代号：StopEverything() 递增它，所有"异步加载完成后才起播"的回调
        /// 都以进入时抓到的代号为准。跳过剧本时代号已变，正在下载的上一条语音
        /// 落地也不会响（否则回到图鉴还能听见刚跳掉的台词）。
        /// </summary>
        int gen;
        public int Generation => gen;

        // ------------------------------------------------- op1 语音：返回时长（秒，0=没放）
        // 真值 DoTalk 的三分支（w20 = args[3] = soundID）：
        //   == 1        → StopVoiceBox() + （CG 模式且 CG 在字典里 ? Play3DVoice(textID, actorIdx) : PlayVoice(textID)）
        //   >= 100001   → StopVoiceBox() + （CG 模式 ? Play3DVoice(soundID, actorIdx) : 不出声）
        //   其它（0 / 2..100000）→ 既不停也不播
        // 时长一律用 manifest 实测值（快进/无头都不出声，但推进门仍按这个节奏）。
        public float PlayVoice(string name)
        {
            string rel = data.ResolveVoice(name);
            if (rel == null) { LogFn($"[voice] 缺少 {name}"); return 0; }
            float dur = data.DurationOf(rel);
            LogFn($"[voice] {rel}");
            if (SpeedMode)
            {
                LogFn("[voice] 快进中不出声（真值 PlayVoice 的 mGoSpeedMode 早退）");
                return dur;                               // 快进不记任何状态（真值同）
            }
            // 激活窗记账必须先于 !Enabled 早退——headless 也要推进闪避状态机（F5b 探针断言依赖）
            voiceActiveUntil = lastTick + dur * 1000.0;   // 真值 PlayVoice 尾随 FadeoutLoopVoice（@0x216d6ac）
            if (!Enabled) return dur;
            int g = gen;
            int req = ++voiceReq2D;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen || req != voiceReq2D) return;   // 过期请求：丢弃，不去掐槽
                // 【P6】bundle 名表条目：装载后才拿到真时长 → 激活窗（闪避）用真值延长
                if (clip.length > 0)
                    voiceActiveUntil = Math.Max(voiceActiveUntil, lastTick + clip.length * 1000.0);
                StopSlot(ref voiceSource);                  // 现请求仍先掐槽（回想重播不经过 StopVoiceBox）
                voiceSource = NewSource(1f, false, Track.Voice);
                voiceSource.clip = clip;
                voiceSource.Play();
                VoiceStartCount++;
            }));
            return dur;
        }

        /// <summary>
        /// 真值 Play3DVoice(voiceID, actorIdx) @0x216d3a0：CG 模式下的句语音走 3D 槽（m3DVoiceBox）。
        /// 【F5b 3D 化】盒子挂点 = mCgDic[mNowCgPicID].transVoiceAy[present].voiceTrans：
        ///   - actorIdx 归一 @0x216d44c（subs w8,w21,#10; csel w21,w21,w8,lt）：<c>&gt;=10 → -10</c>，
        ///     &lt;10 保持（与 CgRunner.ResolveSpeaker 的 -10 号段约定一致）；
        ///   - @0x216d4a0 CheckIdxInAyRange(transVoiceAy, idx)：越界 → actorPresent=0（回退 0 号）；
        ///     真值数组恒 ≥1 项（transCG 回退）所以不会越界崩（len==0 才会 0x1fc67c8 崩）；
        ///   - 盒子新建 → SoundBoxPool.GetIndependentSoundBox(voiceTrans) + SetCustomRollOff(mVoiceRollOff)
        ///     （@0x216d538/0x216d55c）；复用 → TransformUtil.SetParentReset(盒.SoundTransform, voiceTrans)
        ///     （@0x216d5d4）——我们把"加载完才建"的槽按同样规则：每次起播都换挂到当前角色的 voiceTrans；
        ///   - AudioSys.PlaySound_3(box, voiceID, is3D=1)（@0x216d5fc）；
        ///   - 记 m3DVoiceNowActorIdx=present（@0x216d600）→ 尾随 FadeoutLoopVoice（@0x216d618），
        ///     闪避只压该角色的 op30 循环盒（见 Tick）。
        /// 没有 CG rig（actors=null / 无页）→ 退回 2D 起播（真值不会走到这——3D 分支要求 CG 已创建；
        /// 我们保留防御性回退，语义差异见交付报告）。
        /// </summary>
        public float PlayVoice3D(string name, int actorIdx = 0)
        {
            string rel = data.ResolveVoice(name);
            if (rel == null) { LogFn($"[voice3d] 缺少 {name}"); return 0; }
            float dur = data.DurationOf(rel);
            if (SpeedMode) return dur;    // 真值 mGoSpeedMode 早退（0x216d424），不记任何状态
            int present = actors != null ? actors.ResolveCgVoicePresent(actorIdx) : 0;
            Transform at = actors != null ? actors.ResolveCgVoiceTransform(present) : null;
            voice3DNowActor = present;    // m3DVoiceNowActorIdx @0xfc（2D PlayVoice 不改写，真值同）
            LogFn($"[voice3d] {rel} actor={present}{(at != null ? " 3D" : " （无 CG rig → 2D 回退）")}");
            // 激活窗记账先于 !Enabled 早退（同 PlayVoice：headless 也要推进闪避状态机）
            voiceActiveUntil = lastTick + dur * 1000.0;   // 真值 Play3DVoice 尾随 FadeoutLoopVoice（@0x216d618）
            if (!Enabled) return dur;
            int g = gen;
            int req = ++voiceReq3D;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen || req != voiceReq3D) return;
                // 【P6】bundle 名表条目：装载后才拿到真时长 → 激活窗（闪避）用真值延长
                if (clip.length > 0)
                    voiceActiveUntil = Math.Max(voiceActiveUntil, lastTick + clip.length * 1000.0);
                StopSlot(ref voice3DSource);
                voice3DSource = NewSource(1f, false, Track.Voice, is3D: at != null, parent: at, rollOff: true);
                voice3DSource.clip = clip;
                voice3DSource.Play();
                VoiceStartCount++;
            }));
            return dur;
        }

        /// <summary>UI_Avg.StopVoiceBox @0x216d2c0：停掉句语音 + 3D 人声（两个槽都停）。
        /// 槽号一并前进 —— 加载中的那条还没起槽，靠请求号过期丢弃（真值 StopVoiceBox 是同步的，
        /// 播放器的异步窗口必须在这里收口）。</summary>
        public void StopVoiceBox()
        {
            voiceReq2D++;
            voiceReq3D++;
            voiceActiveUntil = 0;    // 句语音被掐 → 激活窗关闭（真值 IsVoicePlaying 随槽清空转 false）
            bool any = voiceSource != null || voice3DSource != null;
            StopSlot(ref voiceSource);
            StopSlot(ref voice3DSource);
            if (any)
            {
                VoiceStopCount++;
                LogFn("[voice] StopVoiceBox");
            }
        }

        void StopSlot(ref AudioSource slot)
        {
            if (slot == null) return;
            slot.Stop();
            Forget(slot);
            UnityEngine.Object.Destroy(slot.gameObject);
            slot = null;
        }

        // ------------------------------------------------- op11 / spine event 音效
        public void PlaySfx(string name, float volume = 0.8f)
        {
            string rel = data.ResolveSfx(name);
            if (rel == null) { LogFn($"[sfx] 缺少 {name}"); return; }
            if (!Enabled) return;
            int g = gen;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen) return;
                var src = NewSource(Mathf.Clamp01(volume), false, Track.Se);
                src.clip = clip;
                src.Play();
                host.StartCoroutine(DestroyAfter(src, clip.length + 0.1f));
            }));
        }

        // ------------------------------------------------- op29 登记表 + CG 事件音效
        /// <summary>
        /// 真值 UI_Avg.DoSetSoundByPos @0x216bdac：**只登记**（idS&lt;1 = 删表项），不发声。
        /// 消费端是 <see cref="PlayCgEventSound"/>（CG 骨架动画事件按 posID 触发）。
        /// </summary>
        public void SetSoundByPos(int posID, int idS, int idE)
        {
            if (posID < 0) { LogFn($"[op29] posID={posID} < 0，忽略"); return; }
            if (idS < 1)
            {
                bool had = soundByPos.Remove(posID);
                LogFn($"[op29] 注销 posID={posID}{(had ? "" : "（本来没登记）")}");
                return;
            }
            soundByPos[posID] = new PosSound { idS = idS, idE = idE };
            LogFn($"[op29] 登记 posID={posID} → se{idS}..se{idE}（事件触发时随机取一个播一次）");
        }

        /// <summary>真值 UI_Avg.TPosSound.SoundID @0x2186c44：区间内随机取一个（含端点）。
        /// 边界语义照抄：idS==0 → idE；idE==0 → idS；idE&lt;idS → idE。探针用。</summary>
        public int PickSoundByPos(int posID)
        {
            if (!soundByPos.TryGetValue(posID, out var ps)) return 0;
            if (ps.idS == 0) return ps.idE;
            if (ps.idE == 0) return ps.idS;
            int d = ps.idE - ps.idS;
            if (d == 0) return ps.idS;
            if (d < 0) return ps.idE;
            return UnityEngine.Random.Range(0, d + 1) + ps.idS;
        }

        /// <summary>
        /// CG 骨架事件（`.../SE_0N` → posID = N-1，见 GSpineCGObj.OnEvent @0x2865150）：
        /// 【F5b 真值链】OnEvent 先查 GSpineCGObj.soundPositionList（soundpos/SE_01..SE_10，
        /// 只收存在的节点）越界 → **直接 return 不发声**（@0x28651f8，含"没登记 op29"以外的
        /// 静默情形）；命中 → onEventFunc(posID, soundPositionList[posID]) → UI_Avg.OnCgEvent
        /// @0x2170674 → 查 mSoundByPosDic（没登记 → return）→ 随机取一个 id →
        /// AudioSys.PlaySound_2(id, **is3D=1**, parent=soundPositionList[posID]) @0x24f6ff4
        /// → CreateSoundBox：base vol = SEVol（IsVoice 为假，@0x24f6438 get_SEVol），
        /// SpatialFactor=1，**不设 SetCustomRollOff**（Logarithmic 默认衰减）。
        /// 播放器：登记命中且 rig 里有对应 SE 节点 → 3D 一次性播（基数 1，Se 轨）；
        /// 无 rig（无 CG 页 / 页里没有 SE_0(posID+1) 节点）→ 按真值静默记 miss。
        /// </summary>
        public void PlayCgEventSound(int posID, string evtName = null)
        {
            if (!soundByPos.TryGetValue(posID, out var ps))
            {
                EventSoundMiss++;   // 未登记 = 本该静音，不刷日志（语料里绝大多数事件都没登记）
                return;
            }
            Transform at = actors != null ? actors.ResolveCgSeTransform(posID) : null;
            if (at == null)
            {
                // 真值：soundPositionList 无该槽位（页里没 SE_0(posID+1) 节点）→ OnEvent 直接 return
                EventSoundMiss++;
                return;
            }
            int id = PickSoundByPos(posID);
            if (id < 1) { EventSoundMiss++; return; }
            EventSoundHit++;
            LogFn($"[spine-event] {evtName} → posID={posID} → se{id} 3D（区间 se{ps.idS}..se{ps.idE} 随机，一次性，{at.name}）");
            PlaySfx3D($"se{id}", at);
        }

        /// <summary>3D 一次性音效（真值 AudioSys.PlaySound_2(is3D=1, parentTrans) 的对应物）：
        /// 基数 1（真值 PlayLoadedSound 默认 vol=1，音量链 = SEVol × master × FadeFactor，走 Se 轨）、
        /// spatialBlend=1、min/max = SoundBox.Awake 真值 0.2/1.0、不设自定义 RollOff。</summary>
        public void PlaySfx3D(string name, Transform at)
        {
            string rel = data.ResolveSfx(name);
            if (rel == null) { LogFn($"[sfx3d] 缺少 {name}"); return; }
            if (!Enabled || at == null) return;
            int g = gen;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen) return;
                var src = NewSource(1f, false, Track.Se, is3D: true, parent: at, rollOff: false);
                src.clip = clip;
                src.Play();
                host.StartCoroutine(DestroyAfter(src, clip.length + 0.1f));
            }));
        }

        public int EventSoundHit { get; private set; }
        public int EventSoundMiss { get; private set; }

        // ------------------------------------------------- op10 BGM：bgm{0:D3}，一律循环
        public string BgmFileName(int id) => $"bgm{id:D3}";

        public void StopBgmNow()
        {
            if (bgmSource != null)
            {
                bgmSource.Stop();
                Forget(bgmSource);
                UnityEngine.Object.Destroy(bgmSource.gameObject);
                bgmSource = null;
            }
            bgmId = 0;
            bgmFadeT0 = 0;
        }

        public void FadeStopBgm(double ms = 250)
        {
            if (bgmSource == null) { bgmId = 0; return; }
            bgmFadeT0 = CgCameraFx.ClockMs;
            bgmId = 0;
            // 渐变在 Tick 里通过 SetFade 推进（与分轨增益相乘，不互相覆盖）
        }

        public void PlayBgm(int id)
        {
            if (id == 0) { FadeStopBgm(); return; }
            if (id == bgmId && bgmSource != null && bgmSource.isPlaying) { LogFn($"[bgm] {BgmFileName(id)} 已在播放"); return; }
            string rel = data.ResolveAudio(BgmFileName(id)) ?? $"bgm/{BgmFileName(id)}.mp3";
            string name = BgmFileName(id);
            StopBgmNow();
            if (!Enabled)
            {
                bgmId = id;
                LogFn($"[bgm] {name} (headless 记账不播放) loop");
                return;
            }
            int g = gen;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen) return;
                bgmSource = NewSource(BgmVol, true, Track.Bgm);
                bgmSource.clip = clip;
                bgmSource.Play();
                bgmId = id;
                LogFn($"[bgm] {name} {clip.length:F1}s loop");
            }));
            bgmId = id;   // 先记账，加载完成后接管音源
        }

        // ------------------------------------------------- op30 / op31 循环轨
        /* 真值把"循环"做成一条 SoundBox（对象先建、clip 后到），stop 直接作用在对象上；
         * 我们的轨是"加载完才建 AudioSource"，必须靠 loopReq 请求号把在途加载作废，
         * 否则 stop 落在加载窗口里会被丢掉、加载完成又把循环起来（B3 的次要成因）。
         * 【F5b】op31 仍是单轨 'se'（真值就是 mLoopSoundBoxList[layer] 单盒、恒 2D，
         * 见 PlayLoopSound 注释）；op30 升级为逐角色槽 loopVoiceSlots（真值
         * mLoopVoiceBoxDic Dictionary<int,SoundBox>），请求号同理逐槽一份。 */

        /// <summary>op30 PlayLoopVoice3D(voiceID, actorIdx)：真值 @0x216bf14，**逐角色字典**
        /// （mLoopVoiceBoxDic Dictionary&lt;int,SoundBox&gt;，多角色可并发循环）。
        /// voiceID &gt;= 100001 → 在该角色槽上起播 3D 循环人声；其余（含 0）→ **淡停该角色**的
        /// 循环人声（<c>SoundBox.FadeStop</c> @0x216c100，TryGetValue(actorPresent) 命中才停），
        /// 不是"播 se&lt;voiceID&gt;"。
        ///
        /// 【F5 音量真值】轨 = **Ambient（环绕音效滑条）**，基数 1：
        /// 真值置 UseSpVol=true（@0x216c20c `strb w8(=1),[x22,#0x5f]`）、
        /// SpVol = GPlayerPrefs.get_AvgLoopVol（@0x216c210 `bl 0x285b040`；@0x216c214
        /// `str s0,[x22,#0x60]`，持久化键 "LoopVoiceVol"=环绕音效滑条×GConst.DIV_100(0.01)），
        /// get_RealVol @0x24fa4a8 对 UseSpVol 盒子只取 SpVol——**不受角色声滑条影响**，
        /// 最终 = AvgLoopVol × AudioSys.mMainVolume × FadeFactor。
        ///
        /// 【F5b 3D 化/槽位真值】actorIdx 归一 @0x216bfc0（subs w8,w21,#0xa; csel w21,wzr,w8,lt）：
        /// <c>&lt;10 → 0，&gt;=10 → -10</c>（与 Play3DVoice 的归一不同：这里 &lt;10 全并到 0 号）。
        /// 挂点 = transVoiceAy[present].voiceTrans（Contains 越界回退 0 同 Play3DVoice）；
        /// 新槽：GetIndependentSoundBox + SetCustomRollOff(mVoiceRollOff) + TargetFadeFactor=-10(LOCK)
        /// （@0x216c218 fmov s0,#-10 → 新盒从满音量起）；复用：SetParentReset 换挂 + Loop(true)
        /// + PlaySound_3(is3D=1)，不再重设 RollOff/SpVol（@0x216c11c..0x216c190）。
        /// </summary>
        public void PlayLoopVoice(int id, int actorIdx = 0)
        {
            int idx = actorIdx < 10 ? 0 : actorIdx - 10;    // 真值归一 @0x216bfc0
            if (id < 100001)
            {
                // 真值 @0x216c0b4..0x216c104：TryGetValue(idx) 命中才 FadeStop（0.2s 淡停，
                // @0x24faeac DOTween → 0 + stop 回调）+ mCheckVoice=0；未命中无事发生
                StopLoopVoiceSlot(idx, $"id={id} < 100001");
                return;
            }
            var r = data.ResolveVoice($"se{id}");
            if (r == null) { LogFn($"[loop-voice] se{id} 无音频文件"); return; }
            PlayLoopVoiceInternal(idx, r);
        }

        /// <summary>op30 的逐角色槽实现（真值 mLoopVoiceBoxDic + GetIndependentSoundBox 工厂）。</summary>
        void PlayLoopVoiceInternal(int idx, string rel)
        {
            if (!loopVoiceSlots.TryGetValue(idx, out var slot))
            {
                slot = new LoopVoiceSlot();
                loopVoiceSlots[idx] = slot;
            }
            slot.req++;                       // 顶掉同角色在途加载（真值复用同对象，我们是重建）
            if (!Enabled)
            {
                LogFn($"[loop-voice] (headless 记账: {rel} actor={idx})");
                return;
            }
            int g = gen;
            int req = slot.req;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen || slot.req != req) return;
                if (slot.src != null)         // 同角色槽只留一条音源
                {
                    slot.src.Stop();
                    Forget(slot.src);
                    UnityEngine.Object.Destroy(slot.src.gameObject);
                    slot.src = null;
                }
                // 基数恒 1：真值 UseSpVol 分支只取 SpVol（=AvgLoopVol，已体现在 Ambient 轨）；
                // 且 PlaySound @0x24f682c 每次 str 1.0 → FadeFactor 复位，无内建衰减系数。
                var src = NewSource(1f, true, Track.Ambient, is3D: true,
                    parent: actors != null ? actors.ResolveCgVoiceTransform(idx) : null, rollOff: true);
                src.clip = clip;
                slot.duck = 1f;               // 新盒 TargetFadeFactor=-10 LOCK（0x216c218）= 满音量起；
                                              // 复用路径不重设（沿用槽上残留的 duck 值），真值同
                SetFade(src, slot.duck);
                src.Play();
                slot.src = src;
            }));
        }

        /// <summary>op30 停单角色循环人声（真值 FadeStop @0x216c100 的收口：我们的源是
        /// "加载完才建"，先 bump req 作废在途加载再杀现存源）。无槽时也记一条 stop——
        /// 探针 D14 用日志存在性检测 op30 是否过了 mIsCgMode 门。</summary>
        void StopLoopVoiceSlot(int idx, string why)
        {
            if (!loopVoiceSlots.TryGetValue(idx, out var slot))
            {
                LogFn($"[loop-voice] stop actor={idx}（{why}，真值 FadeStop @0x216c100；无槽）");
                return;
            }
            slot.req++;
            if (slot.src != null)
            {
                slot.src.Stop();
                Forget(slot.src);
                UnityEngine.Object.Destroy(slot.src.gameObject);
                slot.src = null;
            }
            loopVoiceSlots.Remove(idx);
            LogFn($"[loop-voice] stop actor={idx}（{why}，真值 FadeStop @0x216c100）");
        }

        /// <summary>op31 PlayLoopSound(soundID, layer)：真值 @0x216c298。
        /// soundID &gt;= 1 → 在该 layer 的 SoundBox 上 Loop(true) + PlaySound；
        /// soundID &lt; 1 → 对该 layer 的 SoundBox FadeStop。
        /// 播放器只维护一条 'se' 轨（layer 维度见文档 §B3-次要缺陷：语料 layer 恒 0/缺省）。
        ///
        /// 【F5 音量真值】轨 = **Se（音效滑条）**，基数 1：真值全程不碰 SpVol/UseSpVol
        /// （0x216c298..0x216c4f8 无任何 GPlayerPrefs/SpVol 访问；GetIndependentSoundBox
        /// @0x216c438 后直接 Loop+PlaySound_3），get_RealVol 走 mVol(0x2c) 分支
        /// （soundID&lt;100000 → GFunction.IsVoice @0x267a524 为假），mVol 由
        /// Sound observable 实时喂 SEVol（SoundBox.OnSEVol @0x24fb2fc `str s0,[x0,#0x2c]`）。
        /// 即 op31 音量 = SEVol × master × FadeFactor——**不挂环绕音效轨**
        /// （web main.js 的 0.7 基数 + ambient 轨都是自造，游戏无此系数）。
        ///
        /// 【F5b 空间真值】op31 **不做 3D**：新盒 GetIndependentSoundBox(x21) 的 x21 是
        /// AudioSys.mSoundBox（@0x216c418 `ldr x21,[x0,#0x40]`——AudioSys 的 2D 盒子根，
        /// Awake 里挂在 AudioSys 自己 GO 下），且 PlaySound_3(box, id, **is3D=0**)
        /// （@0x216c4ec `mov w3, wzr` → SpatialFactor=0）。也不 SetCustomRollOff。
        /// 所以 op31 保持 2D 单轨不动。</summary>
        public void PlayLoopSound(int id)
        {
            if (id < 1)
            {
                StopLoopInternal("se");
                LogFn("[loop-se] stop");
                return;
            }
            var r = data.ResolveSfx($"se{id}");
            if (r == null) { LogFn($"[loop-se] se{id} 无音频文件"); return; }
            PlayLoopInternal("se", r);
        }

        /// <summary>循环槽 → 分轨映射（F5 真值）：op31 "se" → Se(音效)；op30 循环人声已改为
        /// 逐角色槽（loopVoiceSlots，恒挂 Ambient），不再走字符串 key 的单轨。
        /// 保留 "voice"→Ambient 映射供探针对账。</summary>
        public static Track LoopTrackOf(string key) => key == "voice" ? Track.Ambient : Track.Se;

        void PlayLoopInternal(string key, string rel)
        {
            if (!Enabled) { LogFn($"[loop-{key}] (headless 记账: {rel})"); return; }
            int g = gen;
            int req = NextReq(key);
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen) return;
                // 期间被 stop 过（或又被新的 start 顶掉）→ 这条落地作废
                if (CurrentReq(key) != req) return;
                StopLoopInternal(key, bumpReq: false);   // 同一槽只留一条音源
                // 基数恒 1：真值 SoundBox 基数只有 UseSpVol?SpVol:mVol 两档（get_RealVol
                // @0x24fa4a8），op31 的"音效"已在 Se 轨；
                // 且 PlaySound @0x24f682c 每次 str 1.0 → FadeFactor(0x34) 复位，无内建衰减系数。
                var src = NewSource(1f, true, LoopTrackOf(key));
                src.clip = clip;
                src.Play();
                loopSources[key] = src;
            }));
        }

        int CurrentReq(string key) => loopReq.TryGetValue(key, out var v) ? v : 0;
        int NextReq(string key) { int v = CurrentReq(key) + 1; loopReq[key] = v; return v; }

        void StopLoopInternal(string key, bool bumpReq = true)
        {
            if (bumpReq) NextReq(key);                   // 作废在途加载
            if (loopSources.TryGetValue(key, out var src) && src != null)
            {
                src.Stop();
                Forget(src);
                UnityEngine.Object.Destroy(src.gameObject);
            }
            loopSources.Remove(key);
        }

        public void StopAllLoops()
        {
            // 含"只有在途加载、还没建音源"的槽（只靠 loopReq 记得住），否则它会在 stop 之后落地又响起来
            var keys = new HashSet<string>(loopSources.Keys);
            foreach (var k in loopReq.Keys) keys.Add(k);
            foreach (var k in keys) StopLoopInternal(k);
            // F5b：逐角色循环人声槽一并停（真值 DoStop @0x216f854 起遍历 mLoopVoiceBoxDic
            // 逐盒停/回收）；静默清理（不刷 stop 日志，剧本边界不该吵）
            foreach (var kv in new List<int>(loopVoiceSlots.Keys))
            {
                var slot = loopVoiceSlots[kv];
                slot.req++;
                if (slot.src != null)
                {
                    slot.src.Stop();
                    Forget(slot.src);
                    UnityEngine.Object.Destroy(slot.src.gameObject);
                    slot.src = null;
                }
            }
            loopVoiceSlots.Clear();
        }

        /// <summary>缓存 clip 条数（观测/探针用；headless/NoAudio 下恒为 0）。</summary>
        public int ClipCacheCount => clipCache.Count;

        /// <summary>
        /// 整段停声（换剧本 / 跳过剧本）：BGM + 循环轨 + 所有单发音源，并作废在途的异步加载。
        /// clipCache 保留（同一剧本内复用），只释放 AudioSource 对象。
        /// 剧本边界的批量回收（对齐真值 ClearCache/FreeALL，docs §2.4-2）走 ClearAudioCache。
        /// </summary>
        public void StopEverything()
        {
            gen++;
            StopBgmNow();
            StopAllLoops();
            StopVoiceBox();
            // 真值 UI_Avg.DoStop 会 mSoundByPosDic.Clear()（0x216f744）——剧本边界不继承上一条的登记
            soundByPos.Clear();
            foreach (var r in new List<LiveSource>(live))
            {
                if (r.src == null) continue;
                r.src.Stop();
                UnityEngine.Object.Destroy(r.src.gameObject);
            }
            live.Clear();
            oneShots.Clear();
        }

        /// <summary>
        /// 批量清音频缓存（真值 ClearCache/FreeALL 的对应物，docs §2.4-2 的修复）：
        /// 先整段停声（StopEverything：作废在途异步加载，保证没有音源还挂着要销毁的 clip），
        /// 再销毁并清空 clipCache。与 StopEverything 的分工：后者保留 clipCache 供剧本内复用，
        /// 本入口在剧本边界（换剧本 / 跳过剧本）调用 —— 任意时刻最多驻留一个剧本的语音/BGM，
        /// 长图鉴会话不再单调累积（UnloadUnusedAssets 回收不到被字段持有的 clip，只能在这里销毁）。
        /// 返回销毁的 clip 数（headless / NoAudio 下恒为 0）。
        /// </summary>
        public int ClearAudioCache(string why = "batch", ICollection<string> keepBundles = null)
        {
            StopEverything();
            /* keepBundles = 刚在 loading 窗口预载好、本剧本马上要用的包。
             * 换剧本时清缓存是对的（上一剧本的语音必须放掉），但预载发生在清理之前，
             * 一刀切会把新剧本的包连同旧剧本一起销毁 —— 白付一次整包解码。 */
            var keepRels = new HashSet<string>();
            var keepSet = keepBundles != null && keepBundles.Count > 0 ? new HashSet<string>(keepBundles) : null;
            if (keepSet != null)
            {
                foreach (var rel in clipCache.Keys)
                {
                    int slash = rel.IndexOf('/');
                    if (slash > 0 && keepSet.Contains(rel.Substring(0, slash))) keepRels.Add(rel);
                }
            }
            int n = 0;
            var dropRels = new List<string>();
            foreach (var kv in clipCache)
            {
                if (keepRels.Contains(kv.Key)) continue;
                if (kv.Value != null) { UnityEngine.Object.Destroy(kv.Value); n++; }
                dropRels.Add(kv.Key);
            }
            foreach (var k in dropRels) clipCache.Remove(k);
            // 【2026-11-18】bundle 级 clip 缓存一并清（同批 clip 会被上面销毁，留残引用会空放）
            var dropBundles = new List<string>();
            foreach (var kv in bundleClipCache)
            {
                if (keepSet != null && keepSet.Contains(kv.Key)) continue;
                foreach (var c in kv.Value.Values)
                    if (c != null) UnityEngine.Object.Destroy(c);
                dropBundles.Add(kv.Key);
            }
            foreach (var k in dropBundles) bundleClipCache.Remove(k);
            // 【2026-11-19】卸载音频 bundle——保护 Streaming clip 数据源的生命周期。
            var dropAudioBundles = new List<string>();
            foreach (var kv in bundleAudioBundles)
            {
                if (keepSet != null && keepSet.Contains(kv.Key)) continue;
                if (kv.Value != null) kv.Value.Unload(false);
                dropAudioBundles.Add(kv.Key);
            }
            foreach (var k in dropAudioBundles) bundleAudioBundles.Remove(k);
            if (n > 0) LogFn($"[audio] 批量清缓存 {n} clips ({why}){(keepSet != null ? $"，保留 {keepSet.Count} 包" : "")}");
            return n;
        }

        // ------------------------------------------------- 基建

        AudioSource NewSource(float vol, bool loop, Track track,
                              bool is3D = false, Transform parent = null, bool rollOff = false)
        {
            var go = new GameObject("audio");
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = loop;
            src.spatialBlend = 0f;
            if (is3D)
            {
                /* F5b 3D 参数（真值 SoundBox.Awake @0x24fa53c / CreateSoundBox @0x24f648c /
                 * SetCustomRollOff @0x24fadd8，详见类头注释）：
                 * spatialBlend=1（is3D fcsel）、minDistance=0.2（rodata 0xbe1a38）、
                 * maxDistance=1.0；rollOff=true 时 rolloffMode=Custom + SetCustomCurve
                 * (CustomRolloff, mVoiceRollOff 曲线)——只有句语音与 op30 循环人声设
                 * （真值 Play3DVoice @0x216d55c / PlayLoopVoice @0x216c1f4），事件音效不设。
                 * 挂点用 SetParentReset（真值 GetIndependentSoundBox 内部与复用路径 @0x2593f54
                 * 都是"换父+复位"一次挂上——Voice_01 节点在游戏里常挂 BoneFollower 跟嘴/头骨，
                 * 我们不做逐帧跟随，靠父节点自身移动，与真值行为一致且最稳）。 */
                src.spatialBlend = 1f;
                src.minDistance = 0.2f;
                src.maxDistance = 1f;
                src.dopplerLevel = 0f;   // 【F5c】实机氦气音/提前消失的定位修复（根因结论待实机 A/B 终验，见类头 F5c 注释）：2D 源不吃 doppler，3D 一律关
                if (rollOff)
                {
                    src.rolloffMode = AudioRolloffMode.Custom;
                    src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, VoiceRollOffCurve);
                }
                if (parent != null) SetParentReset(src.transform, parent);
            }
            var rec = new LiveSource { src = src, track = (int)track, baseVol = vol };
            live.Add(rec);
            Apply(rec);          // 初始音量 = base × 当前分轨增益
            return src;
        }

        IEnumerator DestroyAfter(AudioSource src, float delay)
        {
            oneShots.Add(src);
            yield return new WaitForSeconds(delay);
            oneShots.Remove(src);
            Forget(src);
            if (src != null) UnityEngine.Object.Destroy(src.gameObject);
        }

        public void Tick(double now)
        {
            double dtMs = lastTick > 0 ? Math.Max(0, now - lastTick) : 0;
            lastTick = now;

            // 【F5b】op30 循环人声闪避 —— 逐角色（真值语义）：
            //   FadeoutLoopVoice @0x216d8f0（Play3DVoice/PlayVoice 尾随调用）：把
            //   mLoopVoiceBoxDic[m3DVoiceNowActorIdx] 置 TargetFadeFactor=0（只压当前角色，
            //   且只压 mIsPlaying!=0 的盒子）；mCheckVoice = GData.mGameSec（0x438 置哨兵）。
            //   UI_Avg.Update @0x21627e8 起：句语音还在播 → 重复压当前角色盒；!IsVoicePlaying
            //   → 对字典里**全部**盒子置 TargetFadeFactor=1（复原），mCheckVoice=0。
            //   SoundBox.UpdateTargetFadeVol @0x24fa860 每帧 mFadeFactor ± GData.mTimeDeltaTime
            //   （≈1.0/秒线性逼近），到位后 mTargetFadeFactor=-10 锁存。
            // 这里用同一速率（1.0/秒）线性逼近：talking 时只压 voice3DNowActor 槽，句尾全部复原。
            // headless（无音源）也推进槽上的 duck 记账，探针可断言该状态机。
            bool talking = !SpeedMode
                        && ((voiceSource != null && voiceSource.isPlaying)
                            || (voice3DSource != null && voice3DSource.isPlaying)
                            || now < voiceActiveUntil);
            foreach (var kv in loopVoiceSlots)
            {
                var slot = kv.Value;
                float target = talking && kv.Key == voice3DNowActor ? 0f : 1f;
                if (Mathf.Abs(slot.duck - target) > 0.0001f)
                {
                    slot.duck = Mathf.MoveTowards(slot.duck, target, (float)(dtMs / 1000.0));
                    if (slot.src != null) SetFade(slot.src, slot.duck);
                }
            }

            // 【F5b】listener 跟随（真值 AudioSys.UpdatePos @0x24f77bc：CG 模式下每帧
            // mTransRoot.position = CG 相机 position，只写 position 不写旋转）。
            // 挂点未反汇编到组件（Awake 只调 AudioListener.volume 静态属性），按行为等价：
            // 场景里的 AudioListener 平移到 ListenerFollow 的位置。headless 不查（无 listener）。
            if (Enabled && ListenerFollow != null)
            {
                if (listenerT == null)
                {
                    var l = UnityEngine.Object.FindObjectOfType<AudioListener>();
                    listenerT = l != null ? l.transform : null;
                }
                if (listenerT != null) listenerT.position = ListenerFollow.position;
            }

            if (bgmSource != null && bgmId == 0 && bgmFadeT0 > 0)
            {
                float t = Mathf.Min(1f, (float)((now - bgmFadeT0) / 250.0));
                SetFade(bgmSource, 1f - t);   // fade × base × 分轨增益
                if (t >= 1)
                {
                    bgmSource.Stop();
                    Forget(bgmSource);
                    UnityEngine.Object.Destroy(bgmSource.gameObject);
                    bgmSource = null;
                    bgmFadeT0 = 0;
                }
            }
        }

        /// <summary>逐角色循环槽观测（探针用）：槽号集合。</summary>
        public int[] LoopVoiceActors { get { var a = new int[loopVoiceSlots.Keys.Count]; loopVoiceSlots.Keys.CopyTo(a, 0); return a; } }

        /// <summary>逐角色循环槽观测（探针用）：该角色槽的闪避增益（0..1；无槽返回 -1）。</summary>
        public float LoopVoiceDuckOf(int actorIdx) => loopVoiceSlots.TryGetValue(actorIdx, out var s) ? s.duck : -1f;

        /// <summary>逐角色循环槽观测（探针用）：该角色槽是否有音源在播。</summary>
        public bool LoopVoicePlaying(int actorIdx) => loopVoiceSlots.TryGetValue(actorIdx, out var s) && s.src != null;

        /// <summary>最近一次 Play3DVoice 落位的角色（真值 m3DVoiceNowActorIdx，探针用）。</summary>
        public int Voice3DNowActor => voice3DNowActor;

        /// <summary>listener 跟随缓存（探针用；找不到场景 AudioListener 时为 null）。</summary>
        public Transform CachedListener => listenerT;

        public (int id, string file, bool playing, float vol) BgmState()
            => (bgmId, bgmSource != null && bgmSource.clip != null ? bgmSource.clip.name : "",
                bgmSource != null && bgmSource.isPlaying, bgmSource != null ? bgmSource.volume : 0);
    }
}
