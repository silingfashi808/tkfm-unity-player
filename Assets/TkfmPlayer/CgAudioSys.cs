// 音频：BGM(op10) / 语音(op1) / 音效(op11、spine event) / 循环轨(op30/31) / 位置音登记表(op29)。
// headless（无音频设备/无头验收）下不加载、不播放，语音时长用 manifest.audio 的实测值。
// 【B3 2026-11-11】op29 是真值里的"登记表"（DoSetSoundByPos 只写 mSoundByPosDic），
// 由 CG 骨架的动画事件 SE_0N 触发 → 随机取区间内一个音效播一次；不再是"开一条循环轨"。
// 【F5 2026-11-14】循环轨音量链按反汇编真值对齐（work/out/disasm_loop_voice/）：
// op30 循环人声走"环绕音效"轨（=游戏 LoopVoiceVol，不含角色声分量），
// op31 循环音效走"音效"轨（=SEVol，不再用自造的 0.7 基数）；滑条改动经
// SetVolume→ApplyAll 即时作用于在途循环源（对齐 UI_Avg.OnLoopVoiceChanged @0x21724dc
// 遍历 mLoopVoiceBoxDic 逐盒 SpVol=新值×0.01 + ChangeVol 的即时性）。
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

        AudioSource bgmSource;
        int bgmId;
        readonly Dictionary<string, AudioClip> clipCache = new Dictionary<string, AudioClip>();
        readonly List<AudioSource> oneShots = new List<AudioSource>();
        readonly Dictionary<string, AudioSource> loopSources = new Dictionary<string, AudioSource>();   // 'voice'(op30) / 'se'(op31)
        // 每个循环槽的请求号：StopLoopInternal 递增 → 在途加载落地时比对不上就丢弃。
        // 真值的 SoundBox 是同步建好的对象（stop 作用在对象上、之后加载完成也只落在该对象），
        // 我们的轨是"加载完才建"，没有这个号就会把 stop 之后才落地的加载又播起来（B3 之一）。
        readonly Dictionary<string, int> loopReq = new Dictionary<string, int>();
        double bgmFadeT0;
        double lastTick;
        float loopVoiceDuck = 1f;          // op30 循环人声的闪避增益（FadeoutLoopVoice 的等价物）
        public const float BgmVol = 0.5f;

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
                var clip = DownloadHandlerAudioClip.GetContent(req);
                if (clip != null) clip.name = rel;
                if (g == gen && clip != null) clipCache[rel] = clip;   // null 不入缓存（= 永久 miss 反复重载）
                done(clip);
            }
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
            if (!Enabled || SpeedMode)
            {
                if (SpeedMode) LogFn("[voice] 快进中不出声（真值 PlayVoice 的 mGoSpeedMode 早退）");
                return dur;
            }
            int g = gen;
            int req = ++voiceReq2D;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen || req != voiceReq2D) return;   // 过期请求：丢弃，不去掐槽
                StopSlot(ref voiceSource);                  // 现请求仍先掐槽（回想重播不经过 StopVoiceBox）
                voiceSource = NewSource(1f, false, Track.Voice);
                voiceSource.clip = clip;
                voiceSource.Play();
                VoiceStartCount++;
            }));
            return dur;
        }

        /// <summary>真值 Play3DVoice：CG 模式下的句语音走 3D 槽（m3DVoiceBox）。
        /// 播放器不做空间化（没有角色位置的音频 rig），只保留"独立单槽 + 被 StopVoiceBox 掐掉"的语义。</summary>
        public float PlayVoice3D(string name)
        {
            string rel = data.ResolveVoice(name);
            if (rel == null) { LogFn($"[voice3d] 缺少 {name}"); return 0; }
            float dur = data.DurationOf(rel);
            LogFn($"[voice3d] {rel}");
            if (!Enabled || SpeedMode) return dur;
            int g = gen;
            int req = ++voiceReq3D;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null || g != gen || req != voiceReq3D) return;
                StopSlot(ref voice3DSource);
                voice3DSource = NewSource(1f, false, Track.Voice);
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
        /// 查登记表 → 命中就随机取一个 id **播一次**（真值 AudioSys.PlaySound_2 @0x24f6ff4）；
        /// 没登记 → 不响（真值 OnCgEvent @0x2170674 直接 return）。
        /// 真值还把 SoundBox 摆到槽位 Transform 上（3D）；播放器没有音频 rig，按 2D 一次性播。
        /// </summary>
        public void PlayCgEventSound(int posID, string evtName = null)
        {
            if (!soundByPos.TryGetValue(posID, out var ps))
            {
                EventSoundMiss++;   // 未登记 = 本该静音，不刷日志（语料里绝大多数事件都没登记）
                return;
            }
            int id = PickSoundByPos(posID);
            if (id < 1) { EventSoundMiss++; return; }
            EventSoundHit++;
            LogFn($"[spine-event] {evtName} → posID={posID} → se{id}（区间 se{ps.idS}..se{ps.idE} 随机，一次性）");
            PlaySfx($"se{id}", 0.8f);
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
         * 否则 stop 落在加载窗口里会被丢掉、加载完成又把循环起来（B3 的次要成因）。 */

        /// <summary>op30 PlayLoopVoice3D(voiceID, actorIdx)：真值 @0x216bf14。
        /// voiceID &gt;= 100001 → 起播 3D 循环人声；其余（含 0）→ **淡停**当前循环人声
        /// （<c>SoundBox.FadeStop</c> @0x216c100），不是"播 se&lt;voiceID&gt;"。
        ///
        /// 【F5 音量真值】轨 = **Ambient（环绕音效滑条）**，基数 1：
        /// 真值置 UseSpVol=true（@0x216c20c `strb w8(=1),[x22,#0x5f]`）、
        /// SpVol = GPlayerPrefs.get_AvgLoopVol（@0x216c210 `bl 0x285b040`；@0x216c214
        /// `str s0,[x22,#0x60]`，持久化键 "LoopVoiceVol"=环绕音效滑条×GConst.DIV_100(0.01)），
        /// get_RealVol @0x24fa4a8 对 UseSpVol 盒子只取 SpVol——**不含角色声（Voice）分量**，
        /// 最终 = AvgLoopVol × AudioSys.mMainVolume × FadeFactor。</summary>
        public void PlayLoopVoice(int id)
        {
            if (id < 100001)
            {
                StopLoopInternal("voice");
                LogFn($"[loop-voice] stop（id={id} < 100001，真值走 FadeStop）");
                return;
            }
            var r = data.ResolveVoice($"se{id}");
            if (r == null) { LogFn($"[loop-voice] se{id} 无音频文件"); return; }
            PlayLoopInternal("voice", r);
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
        /// （web main.js 的 0.7 基数 + ambient 轨都是自造，游戏无此系数）。</summary>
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

        /// <summary>循环槽 → 分轨映射（F5 真值）："voice"(op30 循环人声) → Ambient(环绕音效)，
        /// "se"(op31 循环音效) → Se(音效)。见 PlayLoopVoice/PlayLoopSound 的 RVA 注释。</summary>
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
                // @0x24fa4a8），op30 的"环绕音效"已体现在 Ambient 轨、op31 的"音效"已在 Se 轨；
                // 且 PlaySound @0x24f682c 每次 str 1.0 → FadeFactor(0x34) 复位，无内建衰减系数。
                var src = NewSource(1f, true, LoopTrackOf(key));
                src.clip = clip;
                if (key == "voice") loopVoiceDuck = 1f;  // 新循环人声从满音量起（真值 PlaySound 会把 FadeFactor 复位 1）
                ApplyDuck(key, src);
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

        /// <summary>
        /// 真值 UI_Avg.FadeoutLoopVoice @0x216d8f0：起播句语音时把 op30 循环人声
        /// <c>TargetFadeFactor = 0</c>（淡到静音）；句语音结束后由 <c>UI_Avg.Update</c> 复原 1。
        /// 播放器没有逐角色槽（真值按 m3DVoiceNowActorIdx 只压当前角色），单轨上做同样的闪避。
        /// </summary>
        void ApplyDuck(string key, AudioSource src)
        {
            if (key == "voice") SetFade(src, loopVoiceDuck);
        }

        public void StopAllLoops()
        {
            // 含"只有在途加载、还没建音源"的槽（只靠 loopReq 记得住），否则它会在 stop 之后落地又响起来
            var keys = new HashSet<string>(loopSources.Keys);
            foreach (var k in loopReq.Keys) keys.Add(k);
            foreach (var k in keys) StopLoopInternal(k);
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
            loopVoiceDuck = 1f;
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
        public int ClearAudioCache(string why = "batch")
        {
            StopEverything();
            int n = 0;
            foreach (var kv in clipCache)
            {
                if (kv.Value == null) continue;
                UnityEngine.Object.Destroy(kv.Value);
                n++;
            }
            clipCache.Clear();
            if (n > 0) LogFn($"[audio] 批量清缓存 {n} clips ({why})");
            return n;
        }

        // ------------------------------------------------- 基建

        AudioSource NewSource(float vol, bool loop, Track track)
        {
            var go = new GameObject("audio");
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = loop;
            src.spatialBlend = 0f;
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

            // op30 循环人声闪避：句语音在播 → 压到 0，语音播完 → 复原 1。
            // 真值是 FadeoutLoopVoice @0x216d8f0（起播时置 TargetFadeFactor=0，只压当前角色槽）
            // + UI_Avg.Update @0x2162910（!IsVoicePlaying 时对全部循环人声槽置 1）；
            // SoundBox.UpdateTargetFadeVol @0x24fa860 每帧 mFadeFactor ± GData.mTimeDeltaTime
            // （@GData+0xe78 → 每秒 1.0 的线性逼近），到位后 mTargetFadeFactor=-10 锁存。
            // 这里用同一速率（1.0/秒）线性逼近同一效果。
            if (loopSources.TryGetValue("voice", out var lv) && lv != null)
            {
                bool talking = (voiceSource != null && voiceSource.isPlaying)
                            || (voice3DSource != null && voice3DSource.isPlaying);
                float target = talking ? 0f : 1f;
                if (Mathf.Abs(loopVoiceDuck - target) > 0.0001f)
                {
                    loopVoiceDuck = Mathf.MoveTowards(loopVoiceDuck, target, (float)(dtMs / 1000.0));
                    SetFade(lv, loopVoiceDuck);
                }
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

        public (int id, string file, bool playing, float vol) BgmState()
            => (bgmId, bgmSource != null && bgmSource.clip != null ? bgmSource.clip.name : "",
                bgmSource != null && bgmSource.isPlaying, bgmSource != null ? bgmSource.volume : 0);
    }
}
