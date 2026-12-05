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
// 【2026-12-03】设备端 bundle 音频改为"挂载一次 + 按单条 LoadAssetAsync"（真值
// SoundBox.LocalLoadSound → RMS.LoadAssetCoroutine），不再整包 LoadAllAssets 解码：
// 首次点击成本从 183~914ms 降到单条 mp3 装载；详见 bundle 段注释与工作区报告
// work/out/音频加载优化_2026-12-03.md。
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
        readonly List<AudioSource> oneShots = new List<AudioSource>();
        readonly Dictionary<string, AudioSource> loopSources = new Dictionary<string, AudioSource>();   // 'se'(op31)。
        // 【F5b】op30 循环人声不再进这个单槽字典——真值是逐角色字典
        // mLoopVoiceBoxDic Dictionary<int,SoundBox>（UI_Avg+0x1A8），多角色可并发循环。
        // 每个循环槽的请求号：StopLoopInternal 递增 → 在途加载落地时比对不上就丢弃。
        // 真值的 SoundBox 是同步建好的对象（stop 作用在对象上、之后加载完成也只落在该对象），
        // 我们的轨是"加载完才建"，没有这个号就会把 stop 之后才落地的加载又播起来（B3 之一）。
        readonly Dictionary<string, int> loopReq = new Dictionary<string, int>();
        /* op31 的多 layer（2026-12-05）：真值 DoAvgEvt op31 块 @0x2163964 —— argc<2 时 layer=0，
         * 否则 w2=args[1]，PlayLoopSound(soundID, layer) 按 layer 取 mLoopSoundBoxList[layer]。
         * 播放器每 layer 一个槽：layer 0 = "se"（沿用旧键），其余 = "se:<layer>"。
         * FadeStop（soundID<1）的在途淡出：SoundBox.FadeStop @0x24FAEAC = TargetFadeFactor=-10
         * 锁存 + Kill 补间 + FadeVolume(0, 0.2s)，0.2s 后 Stop/回收（旧实现是硬切）。 */
        public const double LoopFadeOutMs = 200.0;
        sealed class LoopFade { public AudioSource src; public double t0; public float from = 1f; }
        readonly List<LoopFade> loopFades = new List<LoopFade>();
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
        /* 在途加载的句语音条数（真值 SoundBox.IsLoading 0x5D 的等价物）。
         * 【2026-12-03 双人触摸「一句没播完就跳下一句」根因】bundle 名表条目的时长在装载前
         * 恒 0（CgData.DurationOf=0 → 旧 AudioDurationOf 兜 1.5 s），而 PlayVoice 是异步装载：
         * 用"时长+0.5s"当推进门会在语音还没起播/没播完时就到点。现在由 IsVoicePlaying
         * 统一裁决（isPlaying || 装载中 || 激活窗未到），触摸/语音页都改问它。 */
        int voiceLoadPending;
        double bgmFadeT0;
        double lastTick;
        public const float BgmVol = 0.5f;

        /// <summary>
        /// 真值 UI_Avg.get_IsVoicePlaying @0x21621fc 的等价物（mVoiceBox/m3DVoiceBox 的
        /// mIsPlaying(0x28) || IsLoading(0x5D)；快进 mGoSpeedMode 时恒 false）。
        /// 触摸逐句推进 / 语音页整组播放用它做「本句语音是否真的播完」的判据：
        ///   · 2D/3D 槽正在播（isPlaying）→ true；
        ///   · 异步装载中（voiceLoadPending&gt;0，对应 IsLoading）→ true；
        ///   · 否则 false。**不依赖 Tick 时钟**（鉴赏页里 Runner 可能没在推进 ClockMs，
        ///     用激活窗会卡住）——无音频/加载失败的句子据此立即放行，不会卡死整组。
        /// </summary>
        /// <summary>测试缝：模拟句语音仍在播/装载（真值 mIsPlaying/mIsLoading）。
        /// 只给 CgDialogSmoke 的 auto 硬门回归用；SpeedMode 仍优先返回 false（同 mGoSpeedMode）。</summary>
        public bool ForceVoicePlayingForTest { get; set; }

        public bool IsVoicePlaying
        {
            get
            {
                if (SpeedMode) return false;
                if (ForceVoicePlayingForTest) return true;
                if (voiceSource != null && voiceSource.isPlaying) return true;
                if (voice3DSource != null && voice3DSource.isPlaying) return true;
                return voiceLoadPending > 0;
            }
        }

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
            // bundle 路径 = 挂载 + 单条 LoadAssetAsync（见 LoadClipFromBundle，2026-12-03 起）。
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 【设备端音频名表 P6】"<bundleFile>/<assetName>" 形态 = bundle 名表条目：
            // 挂载 + 单条 LoadAssetAsync，时长走装载后的真值（CacheDuration 回填推进门）。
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
        /// 散文件路径（PC / APK 载荷里的 mp3）在这里就是 UnityWebRequest + mp3 解码；
        /// 设备端 bundle 名表条目（`&lt;bundle&gt;.bundle/&lt;asset&gt;`）走 2026-12-03 的单条
        /// 异步路径（挂载 bundle + LoadAssetAsync，只解码这一条，见 <see cref="LoadClipFromBundle"/>）。
        /// 预热点过之后播放期再取是纯字典命中。
        /// </summary>
        public void WarmVoice(string name)
        {
            if (!Enabled || SpeedMode) return;
            string rel = data.ResolveVoice(name);
            if (rel == null) return;
            if (clipCache.ContainsKey(rel)) return;
            host.StartCoroutine(LoadClip(rel, _ => { }));   // 装载即入缓存，回调丢弃
        }

        /* ============================================================ bundle 音频：按需单条异步装载
         * 【2026-12-03 实机反馈 #2「语音是异步加载，但加载时间长、卡顿明显」重做】
         * 真值（work/out/disasm_touch/SoundBox__LocalLoadSound.asm @0x24faa20）：
         *   RMSPreLoadMgr.GetResObj(soundName) 命中 → PlayLoadedSound；
         *   未命中 → 置 loading 标志(0x5D) → RMS.LoadAssetCoroutine_2(soundName, EndEvent, ErrorEvent)
         *   —— **按单条资产异步**，不是整包 LoadAllAssets。UI_ChaInfo.ClickedVoiceObj 也只调
         *   AudioSys.PlaySound(voiceID)，没有任何"整包预解码"。
         * 旧实现（2026-11-18 卡顿修复）为了绕开"LoadAsset 短名系统性 NULL"改成整包
         * LoadAllAssets<AudioClip>：同包平均 46 条全解码，首次 miss 实机主线程冻结 183~914ms。
         *
         * 现在三层：
         *   ① 挂载：AssetBundle.LoadFromFileAsync(path, crc=0, offset) —— 异步、按需从盘读，
         *      避免 File.ReadAllBytes + LoadFromMemory 的 managed 整包拷贝。
         *      offset = 文件头前 64 字节里 "UnityFS" 的位置（数据文件可能带 1 字节非 UnityFS
         *      前缀；与设备导入 CgDevicePipeline.ProbeBundleOffset 同口径，且能覆盖
         *      "前缀不止 1 字节"的实机包）。失败/探测不到 → 回退 LoadFromMemory（旧路径）。
         *   ② 单条：GetAllAssetNames() 建 name→path 映射 → ab.LoadAssetAsync<AudioClip>(path)。
         *      映射大小写不敏感，收全路径 / 去扩展 basename / 带扩展 basename；实际传给
         *      LoadAssetAsync 的是 GetAllAssetNames 返回的**原样字符串**（旧结论"只有真实
         *      大小写全路径命中"不再需要手工重建大小写）。
         *   ③ 兜底：单条 API 若返回 null（对个别包不可用），该包标记 singleAssetUnreliable，
         *      改走整包 LoadAllAssetsAsync —— 只在必要时，仍由引擎分帧。
         * 同一 bundle 只挂一次；同一 clip 的并发请求复用一个 AssetBundleRequest；同一 bundle
         * 的整包兜底请求也共享。所有 Unity API 都在主线程协程里。Streaming clip 依赖 bundle
         * 数据源，句柄常驻 bundleStates，只有 ClearAudioCache 才 Unload(false)。
         */
        sealed class AudioBundleState
        {
            public string bundleFile;
            public AssetBundle ab;                       // 已挂载句柄（Streaming clip 的数据源）
            public AssetBundleCreateRequest mountReq;    // 在途挂载（同包并发复用）
            public bool mountStarted, mountFailed, disposed;
            public bool mountUsedMemoryFallback;
            public int mountOffset;
            public System.Diagnostics.Stopwatch mountSw;
            public Dictionary<string, string> pathByName;   // 归一 key → GetAllAssetNames 原样路径
            public readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
            public readonly Dictionary<string, AssetBundleRequest> clipReqs = new Dictionary<string, AssetBundleRequest>();
            public Dictionary<string, AudioClip> pack;      // 整包兜底（仅 singleAssetUnreliable 时建）
            public AssetBundleRequest packReq;
            public bool singleAssetUnreliable;
        }
        readonly Dictionary<string, AudioBundleState> bundleStates = new Dictionary<string, AudioBundleState>();

        // ---- 观测钩子（Editor 探针 / 冒烟断言；只读，ResetLoadStats 后从 0 计）----
        public int BundleMountCount { get; private set; }
        public int BundleMountFailCount { get; private set; }
        public int BundleMemoryFallbackCount { get; private set; }
        public int ClipLoadCount { get; private set; }            // 单条异步成功次数
        public int ClipLoadFailCount { get; private set; }        // 最终取不到 clip 的次数
        public int SingleAssetMissCount { get; private set; }     // LoadAssetAsync 返回 null（随后整包兜底）
        public int WholePackFallbackCount { get; private set; }   // 整包 LoadAllAssetsAsync 次数（正常应恒 0）
        public long LastBundleMountMs { get; private set; }
        public long LastClipLoadMs { get; private set; }          // 端到端（含挂载）
        public long LastClipLoadDecodeMs { get; private set; }    // 挂载完成后的单条装载
        public bool LastClipLoadWasSingle { get; private set; }
        public int MountedBundleCount { get { int n = 0; foreach (var s in bundleStates.Values) if (s.ab != null) n++; return n; } }
        public int LoadedClipCount { get { int n = 0; foreach (var s in bundleStates.Values) n += s.pack != null ? s.pack.Count : s.clips.Count; return n; } }
        public int InFlightClipLoads { get { int n = 0; foreach (var s in bundleStates.Values) n += s.clipReqs.Count; return n; } }

        public void ResetLoadStats()
        {
            BundleMountCount = BundleMountFailCount = BundleMemoryFallbackCount = 0;
            ClipLoadCount = ClipLoadFailCount = SingleAssetMissCount = WholePackFallbackCount = 0;
            LastBundleMountMs = LastClipLoadMs = LastClipLoadDecodeMs = 0;
            LastClipLoadWasSingle = false;
        }

        AudioBundleState StateOf(string bundleFile)
        {
            if (!bundleStates.TryGetValue(bundleFile, out var st))
            {
                st = new AudioBundleState { bundleFile = bundleFile };
                bundleStates[bundleFile] = st;
            }
            return st;
        }

        /// <summary>文件头前 64 字节里 "UnityFS" 的位置（0 = 无前缀；&gt;0 = 前缀长度；-1 = 不是 UnityFS 包）。
        /// 与 CgDevicePipeline.ProbeBundleOffset 同口径（比"首字节非 U 就 offset=1"稳：
        /// 2026-12-01 实机出现过前缀不止 1 字节的包）。</summary>
        static int ProbeBundleOffset(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var head = new byte[64];
                    int got = fs.Read(head, 0, head.Length);
                    for (int i = 0; i + 7 <= got; i++)
                    {
                        if (head[i] != 'U' || head[i + 1] != 'n' || head[i + 2] != 'i') continue;
                        if (System.Text.Encoding.ASCII.GetString(head, i, 7) == "UnityFS") return i;
                    }
                }
            }
            catch { }
            return -1;
        }

        /// <summary>挂载一个音频 bundle：同包只挂一次，并发协程共享同一个 AssetBundleCreateRequest。
        /// 先 LoadFromFileAsync（offset 跳过前缀），失败回退旧的内存装载。</summary>
        IEnumerator EnsureBundleMounted(AudioBundleState st)
        {
            if (st.ab != null || st.mountFailed || st.disposed) yield break;
            if (!st.mountStarted)
            {
                st.mountStarted = true;
                st.mountSw = System.Diagnostics.Stopwatch.StartNew();
                string path = data.BundlePath(st.bundleFile);
                if (!File.Exists(path))
                {
                    st.mountFailed = true;
                    BundleMountFailCount++;
                    LogFn($"[audio] bundle 缺失 {st.bundleFile}");
                    yield break;
                }
                st.mountOffset = ProbeBundleOffset(path);
                if (st.mountOffset >= 0)
                {
                    try
                    {
                        st.mountReq = st.mountOffset > 0
                            ? AssetBundle.LoadFromFileAsync(path, 0u, (ulong)st.mountOffset)
                            : AssetBundle.LoadFromFileAsync(path);
                    }
                    catch (Exception e)
                    {
                        LogFn($"[audio] LoadFromFileAsync 异常 {st.bundleFile}: {e.Message}");
                        st.mountReq = null;
                    }
                }
                if (st.mountReq == null)
                {
                    MountBundleFromMemory(st);   // 同步回退（函数内记账后返回）
                    yield break;
                }
            }
            if (st.mountReq != null && !st.mountReq.isDone) yield return st.mountReq;
            if (st.ab != null || st.mountFailed || st.disposed) yield break;
            AssetBundle ab = null;
            try { ab = st.mountReq != null ? st.mountReq.assetBundle : null; }
            catch (Exception e) { LogFn($"[audio] LoadFromFileAsync 结果异常 {st.bundleFile}: {e.Message}"); }
            st.mountReq = null;
            if (ab != null) FinishMount(st, ab, false);
            else MountBundleFromMemory(st);
        }

        /// <summary>挂载失败/异步不可用时的旧路径同步兜底（整文件读入 + 按探测偏移剥前缀）。
        /// 比 CgUpdateUnpacker.Stripped 多覆盖"前缀不止 1 字节"的实机包。</summary>
        void MountBundleFromMemory(AudioBundleState st)
        {
            BundleMemoryFallbackCount++;
            string path = data.BundlePath(st.bundleFile);
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                int off = st.mountOffset;
                if (off < 0) off = CgUpdateUnpacker.LooksLikeBundle(raw) ? 1 : 0;
                byte[] body = raw;
                if (off > 0 && raw.Length > off)
                {
                    body = new byte[raw.Length - off];
                    Buffer.BlockCopy(raw, off, body, 0, body.Length);
                }
                var ab = AssetBundle.LoadFromMemory(body);
                if (ab != null) { FinishMount(st, ab, true); return; }
            }
            catch (Exception e) { LogFn($"[audio] bundle 内存装载异常 {st.bundleFile}: {e.Message}"); }
            st.mountFailed = true;
            BundleMountFailCount++;
            LogFn($"[audio] bundle 装载失败 {st.bundleFile}");
        }

        void FinishMount(AudioBundleState st, AssetBundle ab, bool memory)
        {
            if (st.disposed) { try { ab.Unload(false); } catch { } return; }   // 清理后才落地：不留无用句柄
            st.ab = ab;
            st.mountUsedMemoryFallback = memory;
            LastBundleMountMs = st.mountSw != null ? st.mountSw.ElapsedMilliseconds : 0;
            BundleMountCount++;
            LogFn($"[audio] bundle 挂载 {st.bundleFile} {LastBundleMountMs}ms"
                + (memory ? "（内存回退）" : $"（LoadFromFileAsync offset={st.mountOffset}）"));
        }

        /// <summary>GetAllAssetNames → 归一映射（每包只建一次）。key 收全路径 / 带扩展 basename /
        /// 去扩展 basename，大小写不敏感；value 是 GetAllAssetNames 的原样字符串。</summary>
        bool EnsureAssetMap(AudioBundleState st)
        {
            if (st.pathByName != null) return true;
            if (st.ab == null) return false;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in st.ab.GetAllAssetNames())
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    string full = p.Replace('\\', '/');
                    map[full] = p;
                    string file = Path.GetFileName(full);
                    if (!string.IsNullOrEmpty(file)) map[file] = p;
                    string bare = Path.GetFileNameWithoutExtension(full);
                    if (!string.IsNullOrEmpty(bare)) map[bare] = p;
                }
            }
            catch (Exception e) { LogFn($"[audio] GetAllAssetNames 异常 {st.bundleFile}: {e.Message}"); }
            st.pathByName = map;
            return true;
        }

        static string ResolveAssetPath(AudioBundleState st, string asset)
        {
            if (st.pathByName == null) return null;
            string key = asset.Replace('\\', '/');
            if (st.pathByName.TryGetValue(key, out var p)) return p;
            string bare = Path.GetFileNameWithoutExtension(key);
            if (!string.IsNullOrEmpty(bare) && st.pathByName.TryGetValue(bare, out p)) return p;
            string file = Path.GetFileName(key);
            if (!string.IsNullOrEmpty(file) && st.pathByName.TryGetValue(file, out p)) return p;
            return null;
        }

        /// <summary>整包兜底（只有单条 API 对某包不可用才走）。同包并发共享同一个请求。</summary>
        IEnumerator EnsureWholePack(AudioBundleState st)
        {
            if (st.pack != null || st.disposed || st.ab == null) yield break;
            if (st.packReq == null)
            {
                try { st.packReq = st.ab.LoadAllAssetsAsync<AudioClip>(); }
                catch (Exception e)
                {
                    LogFn($"[audio] LoadAllAssetsAsync 异常 {st.bundleFile}: {e.Message}");
                    st.packReq = null;
                }
                if (st.packReq == null) yield break;
                WholePackFallbackCount++;
                LogFn($"[audio] 整包兜底 {st.bundleFile}（单条 LoadAssetAsync 不可用，已缓存 {st.clips.Count} 条）");
            }
            if (!st.packReq.isDone) yield return st.packReq;
            if (st.pack != null || st.disposed) yield break;
            var pack = new Dictionary<string, AudioClip>();
            UnityEngine.Object[] all = null;
            try { all = st.packReq.allAssets; }
            catch (Exception e) { LogFn($"[audio] 整包结果异常 {st.bundleFile}: {e.Message}"); }
            if (all != null)
                foreach (var o in all)
                {
                    var c = o as AudioClip;
                    if (c != null) pack[c.name] = c;
                }
            st.pack = pack;
            st.packReq = null;
        }

        /// <summary>一条 clip 落地：回填时长（推进门 P6 契约）+ 入 rel 缓存（gen 守卫）+ 回调。</summary>
        void CompleteClip(string rel, AudioClip clip, int g, Action<AudioClip> done)
        {
            if (clip == null) { done(null); return; }
            data.CacheDuration(rel, clip.length);
            if (g == gen) clipCache[rel] = clip;
            done(clip);
        }

        IEnumerator LoadClipFromBundle(string rel, int g, Action<AudioClip> done)
        {
            int slash = rel.IndexOf('/');
            string bundleFile = slash > 0 ? rel.Substring(0, slash) : rel;
            string asset = slash > 0 ? rel.Substring(slash + 1) : rel;
            var st = StateOf(bundleFile);
            var totalSw = System.Diagnostics.Stopwatch.StartNew();

            // 1) 已解出的单条缓存：零 IO 零解码（保持"同帧回调"契约）
            if (st.clips.TryGetValue(asset, out var hit) && hit != null)
            {
                CompleteClip(rel, hit, g, done);
                yield break;
            }
            if (st.pack != null)
            {
                if (st.pack.TryGetValue(asset, out var ph) && ph != null) CompleteClip(rel, ph, g, done);
                else
                {
                    ClipLoadFailCount++;
                    LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}，已装载过整包）");
                    done(null);
                }
                yield break;
            }

            // 2) 挂载（同包复用；并发协程等同一个 create request）
            if (st.ab == null) yield return EnsureBundleMounted(st);
            if (st.disposed || st.ab == null)
            {
                if (!st.disposed) { ClipLoadFailCount++; LogFn($"[audio] bundle 装载失败 {bundleFile}"); }
                done(null);
                yield break;
            }

            // 3) 挂载窗口里可能已被别的协程解出来，复核一次
            if (st.clips.TryGetValue(asset, out hit) && hit != null) { CompleteClip(rel, hit, g, done); yield break; }
            if (st.pack != null)
            {
                if (st.pack.TryGetValue(asset, out var ph2) && ph2 != null) CompleteClip(rel, ph2, g, done);
                else { ClipLoadFailCount++; LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}）"); done(null); }
                yield break;
            }

            // 4) 单条异步（真值 SoundBox.LocalLoadSound → RMS.LoadAssetCoroutine 口径）
            if (!st.singleAssetUnreliable && EnsureAssetMap(st))
            {
                string exact = ResolveAssetPath(st, asset);
                if (exact == null)
                {
                    // GetAllAssetNames 未命中 = 包里真的没有；不白解码整包
                    ClipLoadFailCount++;
                    LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}，GetAllAssetNames 未命中）");
                    done(null);
                    yield break;
                }
                long t0 = totalSw.ElapsedMilliseconds;
                if (!st.clipReqs.TryGetValue(exact, out var req) || req == null)
                {
                    try { req = st.ab.LoadAssetAsync<AudioClip>(exact); }
                    catch (Exception e)
                    {
                        LogFn($"[audio] LoadAssetAsync 异常 {asset}（{bundleFile}）: {e.Message}");
                        req = null;
                    }
                    if (req == null) st.singleAssetUnreliable = true;
                    else st.clipReqs[exact] = req;
                }
                if (req != null)
                {
                    if (!req.isDone) yield return req;
                    st.clipReqs.Remove(exact);
                    // 并发请求：先落地的那个已入缓存 → 本次按命中处理，不重复计数
                    if (st.clips.TryGetValue(asset, out var shared) && shared != null)
                    {
                        CompleteClip(rel, shared, g, done);
                        yield break;
                    }
                    AudioClip clip = null;
                    try { clip = req.asset as AudioClip; }
                    catch (Exception e) { LogFn($"[audio] LoadAssetAsync 结果异常 {asset}（{bundleFile}）: {e.Message}"); }
                    if (clip != null)
                    {
                        if (st.disposed) { done(null); yield break; }
                        LastClipLoadMs = totalSw.ElapsedMilliseconds;
                        LastClipLoadDecodeMs = LastClipLoadMs - t0;
                        LastClipLoadWasSingle = true;
                        ClipLoadCount++;
                        st.clips[asset] = clip;
                        if (LastClipLoadMs >= 30)
                            LogFn($"[audio] 单条 {asset} ← {bundleFile} {LastClipLoadMs}ms（装载 {LastClipLoadDecodeMs}ms，包内驻留 {st.clips.Count}）");
                        CompleteClip(rel, clip, g, done);
                        yield break;
                    }
                    // 返回 null：单条 API 对这批包不可用 → 标记后整包兜底（每包只用一次）
                    st.singleAssetUnreliable = true;
                    SingleAssetMissCount++;
                    LogFn($"[audio] LoadAssetAsync 未命中 {asset}（{bundleFile}），回退整包");
                }
            }

            // 5) 整包兜底
            yield return EnsureWholePack(st);
            if (st.pack != null && st.pack.TryGetValue(asset, out var pc) && pc != null)
            {
                LastClipLoadMs = totalSw.ElapsedMilliseconds;
                LastClipLoadDecodeMs = LastClipLoadMs;
                LastClipLoadWasSingle = false;
                CompleteClip(rel, pc, g, done);
            }
            else
            {
                ClipLoadFailCount++;
                LogFn($"[audio] bundle 里没有 {asset}（{bundleFile}）");
                done(null);
            }
        }

        /// <summary>同步版预载：只挂载 bundle（LoadFromFile + 前缀偏移），**不整包解码**。
        /// 给没有 loading 窗口的入口（开场剧本 / R / N / B）兜底 —— 比整包解码便宜两个量级，
        /// 首次发声由 <see cref="LoadClipFromBundle"/> 走单条异步（引擎分帧）。
        /// 已挂载 / 异步挂载在途则立即返回（交给在途请求）。</summary>
        public void PreloadBundle(string bundleFile)
        {
            if (string.IsNullOrEmpty(bundleFile) || !Enabled) return;
            var st = StateOf(bundleFile);
            if (st.ab != null || st.mountStarted) return;
            string path = data.BundlePath(bundleFile);
            if (!File.Exists(path))
            {
                st.mountFailed = true;
                BundleMountFailCount++;
                LogFn($"[preload] audio 缺包 {bundleFile}");
                return;
            }
            st.mountStarted = true;
            st.mountSw = System.Diagnostics.Stopwatch.StartNew();
            st.mountOffset = ProbeBundleOffset(path);
            AssetBundle ab = null;
            if (st.mountOffset >= 0)
            {
                try
                {
                    ab = st.mountOffset > 0
                        ? AssetBundle.LoadFromFile(path, 0u, (ulong)st.mountOffset)
                        : AssetBundle.LoadFromFile(path);
                }
                catch (Exception e) { LogFn($"[preload] audio LoadFromFile 异常 {bundleFile}: {e.Message}"); }
            }
            if (ab != null) FinishMount(st, ab, false);
            else MountBundleFromMemory(st);
        }

        /// <summary>
        /// PrepareScript 窗口用：**只挂载 bundle handle**（LoadFromFileAsync，异步、无 managed
        /// 整包拷贝），不整包解码。已挂载立即返回。播放期首次发声由单条 LoadAssetAsync 完成
        /// （真值 SoundBox.LocalLoadSound 口径），不再出现整包 183~914ms 的主线程冻结。
        /// 需要"首点零等待"的入口用 <see cref="PreloadClipAsync(string)"/> 把具体几条排进来。
        /// </summary>
        public IEnumerator PreloadBundleAsync(string bundleFile)
        {
            if (string.IsNullOrEmpty(bundleFile) || !Enabled) yield break;
            var st = StateOf(bundleFile);
            if (st.ab != null) yield break;
            yield return EnsureBundleMounted(st);
        }

        /// <summary>按单条资产异步预载（不播放、不改任何播放状态）。bundle 名表条目
        /// （`&lt;bundle&gt;.bundle/&lt;asset&gt;`）与散文件都支持，已缓存立即返回。
        /// 语音页打开 / 角色装载时把"点开就会播"的几条排进来，首次点击即纯字典命中。</summary>
        public IEnumerator PreloadClipAsync(string rel)
        {
            if (!Enabled || string.IsNullOrEmpty(rel)) yield break;
            if (clipCache.ContainsKey(rel)) yield break;
            yield return LoadClip(rel, _ => { });
        }

        /// <summary>多条顺序预载（不插帧，只串行等每条落地；插帧节奏由调用方控制）。</summary>
        public IEnumerator PreloadClipsAsync(IEnumerable<string> rels)
        {
            if (rels == null) yield break;
            foreach (var rel in rels)
            {
                if (string.IsNullOrEmpty(rel)) continue;
                yield return PreloadClipAsync(rel);
            }
        }

        /// <summary>包是否已挂载（预载幂等与冒烟断言用）。2026-12-03 起语义从"整包解码完"
        /// 改为"bundle handle 已挂载"—— clip 仍按需单条装载。</summary>
        public bool IsBundleLoaded(string bundleFile) =>
            !string.IsNullOrEmpty(bundleFile) && bundleStates.TryGetValue(bundleFile, out var st) && st.ab != null;

        /// <summary>同 <see cref="IsBundleLoaded"/>（语义更直白的别名）。</summary>
        public bool IsBundleMounted(string bundleFile) => IsBundleLoaded(bundleFile);

        /// <summary>该包当前驻留的 clip 数（单条缓存 + 整包兜底）。探针断言"只加载 1 条"用。</summary>
        public int LoadedClipCountOf(string bundleFile)
        {
            if (string.IsNullOrEmpty(bundleFile) || !bundleStates.TryGetValue(bundleFile, out var st)) return 0;
            return st.pack != null ? st.pack.Count : st.clips.Count;
        }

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
            voiceLoadPending++;      // IsLoading 记账（IsVoicePlaying 在装载期间为 true）
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                voiceLoadPending = Math.Max(0, voiceLoadPending - 1);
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
            voiceLoadPending++;      // IsLoading 记账（同 PlayVoice）
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                voiceLoadPending = Math.Max(0, voiceLoadPending - 1);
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
            voiceLoadPending = 0;    // 在途加载的请求号已过期 → 不再算 IsLoading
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
        /// <summary>最近一次 PlaySfx 的基数（探针用；-1 = 还没播过）。op11 真值 = 1.0。</summary>
        public float LastSfxVolume { get; private set; } = -1f;

        /// <summary>volume 缺省 0.8 只留给既有调用点（角色鉴赏触摸 se133）；op11 由 CgRunner.PlaySfxOp
        /// 显式传 1.0 —— SoundBox.PlaySound @0x24F6828 每次把基数复位 1.0（2026-12-05）。</summary>
        public void PlaySfx(string name, float volume = 0.8f)
        {
            string rel = data.ResolveSfx(name);
            if (rel == null) { LogFn($"[sfx] 缺少 {name}"); return; }
            LastSfxVolume = volume;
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
         * 【2026-12-05】op31 按 layer 分槽（真值 mLoopSoundBoxList[layer] 逐盒、恒 2D，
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
                // 真值就是 FadeStop（0.2s 淡出）：从槽当前的闪避增益起淡到 0 再回收
                var src = slot.src;
                slot.src = null;
                if (Enabled)
                    loopFades.Add(new LoopFade { src = src, t0 = CgCameraFx.ClockMs, from = slot.duck });
                else KillSource(src);
            }
            loopVoiceSlots.Remove(idx);
            LogFn($"[loop-voice] stop actor={idx}（{why}，真值 FadeStop @0x216c100）");
        }

        /// <summary>op31 PlayLoopSound(soundID, layer)：真值 @0x216c298。
        /// soundID &gt;= 1 → 在该 layer 的 SoundBox 上 Loop(true) + PlaySound；
        /// soundID &lt; 1 → 对该 layer 的 SoundBox FadeStop（0.2s 淡出）。
        /// 【2026-12-05】layer 维度落地：DoAvgEvt op31 块 @0x2163964 `argc<2 → w2=0，否则 w2=args[1]`
        /// → PlayLoopSound(soundID, w2)，盒子取 mLoopSoundBoxList[layer]。每 layer 独立槽
        /// （旧实现只有一条 'se' 轨，args[1] 被丢弃）。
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
        /// 所以 op31 保持 2D。</summary>
        public void PlayLoopSound(int id, int layer = 0)
        {
            string key = LoopKey(layer);
            if (id < 1)
            {
                // 真值 soundID<1 → 该 layer 盒子的 FadeStop @0x24FAEAC：0.2s 淡出后 Stop（不是硬切）
                loopBook.Remove(key);
                StopLoopInternal(key, fade: true);
                LogFn($"[loop-se] stop layer={layer}");
                return;
            }
            var r = data.ResolveSfx($"se{id}");
            if (r == null) { LogFn($"[loop-se] se{id} 无音频文件"); return; }
            loopBook.Add(key);
            PlayLoopInternal(key, r, layer);
        }

        /// <summary>op31 的 layer → 槽键（layer 0 = 旧键 "se"，探针/日志口径不变）。</summary>
        public static string LoopKey(int layer) => layer <= 0 ? "se" : "se:" + layer;

        // 槽位记账（headless 也写）：当前"已请求播放、未被 stop"的 op31 槽键
        readonly HashSet<string> loopBook = new HashSet<string>();

        /// <summary>循环槽观测（探针用）：当前在播/在途/已记账的 op31 槽键集合（排序）。</summary>
        public string[] LoopSoundKeys()
        {
            var keys = new SortedSet<string>(loopBook, StringComparer.Ordinal);
            foreach (var k in loopSources.Keys) keys.Add(k);
            var a = new string[keys.Count];
            keys.CopyTo(a);
            return a;
        }

        /// <summary>循环槽观测（探针用）：该 op31 槽是否有音源在播。</summary>
        public bool LoopSoundPlaying(int layer) =>
            loopSources.TryGetValue(LoopKey(layer), out var s) && s != null && s.isPlaying;

        /// <summary>循环槽观测（探针用）：在途 FadeStop 淡出中的音源条数。</summary>
        public int LoopFadeCount => loopFades.Count;

        /// <summary>循环槽 → 分轨映射（F5 真值）：op31 "se" → Se(音效)；op30 循环人声已改为
        /// 逐角色槽（loopVoiceSlots，恒挂 Ambient），不再走字符串 key 的单轨。
        /// 保留 "voice"→Ambient 映射供探针对账。</summary>
        public static Track LoopTrackOf(string key) => key == "voice" ? Track.Ambient : Track.Se;

        void PlayLoopInternal(string key, string rel, int layer = 0)
        {
            if (!Enabled) { LogFn($"[loop-se] (headless 记账: {rel} layer={layer})"); return; }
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

        /* 槽停：bumpReq 作废在途加载；有音源时 fade=true 走 0.2s 淡出（FadeStop），否则立即回收。
         * 淡出中的音源已从 loopSources 摘除——同槽新的 PlayLoopSound 可以立刻起新源，
         * 与真值"FadeStop 的 DOTween 作用于被回收的旧盒引用"互不打架。 */
        void StopLoopInternal(string key, bool bumpReq = true, bool fade = false)
        {
            if (bumpReq) NextReq(key);                   // 作废在途加载
            if (loopSources.TryGetValue(key, out var src) && src != null)
            {
                loopSources.Remove(key);
                if (fade && Enabled)
                {
                    loopFades.Add(new LoopFade { src = src, t0 = CgCameraFx.ClockMs });
                    return;
                }
                KillSource(src);
                return;
            }
            loopSources.Remove(key);
        }

        void KillSource(AudioSource src)
        {
            if (src == null) return;
            src.Stop();
            Forget(src);
            UnityEngine.Object.Destroy(src.gameObject);
        }

        public void StopAllLoops()
        {
            // 含"只有在途加载、还没建音源"的槽（只靠 loopReq 记得住），否则它会在 stop 之后落地又响起来
            var keys = new HashSet<string>(loopSources.Keys);
            foreach (var k in loopReq.Keys) keys.Add(k);
            foreach (var k in keys) StopLoopInternal(k);   // 剧本边界：立即回收，不淡出
            foreach (var f in loopFades) KillSource(f.src);
            loopFades.Clear();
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

        /// <summary>某条 rel 是否已在缓存（rel 级 clipCache 或所属 bundle 的单条缓存）。
        /// 探针断言"第二次点击零装载"用。</summary>
        public bool IsClipCached(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return false;
            if (clipCache.TryGetValue(rel, out var c) && c != null) return true;
            int slash = rel.IndexOf('/');
            if (slash <= 0) return false;
            return bundleStates.TryGetValue(rel.Substring(0, slash), out var st)
                && st.clips.TryGetValue(rel.Substring(slash + 1), out var bc) && bc != null;
        }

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
            loopFades.Clear();     // 淡出中的循环源也在上面的 live 遍历里一并销毁了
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
             * 一刀切会把新剧本的包连同旧剧本一起销毁 —— 白付一次挂载/单条装载。 */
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
            /* 【2026-12-03】bundle 级缓存：先销毁单条/整包 clip，再 Unload(false) 句柄
             * （Streaming clip 依赖 bundle 数据源，必须先停声/销毁 clip —— StopEverything
             * 已在上面做过）。keepBundles = 本剧本马上要用的包（预载发生在清理之前），整包跳过。
             * disposed 让在途协程落地时不写回缓存；挂载请求若在清理后才完成，由该协程
             * 自己 Unload（FinishMount 见 disposed），不泄漏句柄。 */
            var dropBundles = new List<string>();
            foreach (var kv in bundleStates)
            {
                if (keepSet != null && keepSet.Contains(kv.Key)) continue;
                var st = kv.Value;
                st.disposed = true;
                foreach (var c in st.clips.Values)
                    if (c != null) UnityEngine.Object.Destroy(c);
                if (st.pack != null)
                    foreach (var c in st.pack.Values)
                        if (c != null) UnityEngine.Object.Destroy(c);
                st.clips.Clear();
                st.pack = null;
                st.packReq = null;
                st.clipReqs.Clear();
                if (st.ab != null) { st.ab.Unload(false); st.ab = null; }
                dropBundles.Add(kv.Key);
            }
            foreach (var k in dropBundles) bundleStates.Remove(k);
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

            // op30/op31 停循环的 FadeStop：SoundBox.FadeVolume(0, 0.2s) 线性淡到 0 后 Stop/回收
            for (int i = loopFades.Count - 1; i >= 0; i--)
            {
                var f = loopFades[i];
                if (f.src == null) { loopFades.RemoveAt(i); continue; }
                float t = Mathf.Min(1f, (float)((now - f.t0) / LoopFadeOutMs));
                SetFade(f.src, f.from * (1f - t));
                if (t >= 1) { KillSource(f.src); loopFades.RemoveAt(i); }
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
