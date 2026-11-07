// 音频：BGM(op10) / 语音(op1) / 音效(op11、spine event) / 循环轨(op29/30/31)。
// headless（无音频设备/无头验收）下不加载、不播放，语音时长用 manifest.audio 的实测值。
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
        readonly Dictionary<string, AudioSource> loopSources = new Dictionary<string, AudioSource>();   // 'voice'/'se'/op29 通道
        double bgmFadeT0;
        public const float BgmVol = 0.5f;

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
        // 那个是图鉴的暂停语义）。所有 AudioSource 都登记在 live 里，改音量即时生效。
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
            string rel = data.ResolveAudio(name);
            if (rel == null) { LogFn($"[voice] 缺少 {name}"); return 0; }
            float dur = data.AudioDurationOf(CgData.AudioKeyOf(rel));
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
            string rel = data.ResolveAudio(name);
            if (rel == null) { LogFn($"[voice3d] 缺少 {name}"); return 0; }
            float dur = data.AudioDurationOf(CgData.AudioKeyOf(rel));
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
            string rel = data.ResolveAudio(name);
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

        // ------------------------------------------------- op29 通道循环 / op30/31 循环轨
        public void PlaySeLoop(int channel, int id1, int id2)
        {
            StopSeLoop(channel);
            if (id1 == 0) { LogFn($"[se-loop{channel}] stop"); return; }
            var picks = new List<string>();
            for (int i = id1; i <= Math.Max(id1, id2); i++)
            {
                var r = data.ResolveAudio($"se{i}");
                if (r != null) picks.Add(r);
            }
            if (picks.Count == 0) { LogFn($"[se-loop{channel}] se{id1}..se{id2} 均无音频"); return; }
            PlayLoopInternal($"ch{channel}", picks, 0.7f, loopEach: false);
            LogFn($"[se-loop{channel}] {string.Join(",", picks)}");
        }

        public void StopSeLoop(int channel) => StopLoopInternal($"ch{channel}");

        public void PlayLoopVoice(int id)
        {
            if (id == 0) { StopLoopInternal("voice"); LogFn("[loop-voice] stop"); return; }
            var r = data.ResolveAudio($"se{id}");
            if (r == null) { LogFn($"[loop-voice] se{id} 无音频文件"); return; }
            PlayLoopInternal("voice", new List<string> { r }, 1f, loopEach: true);
        }

        public void PlayLoopSound(int id)
        {
            if (id == 0) { StopLoopInternal("se"); LogFn("[loop-se] stop"); return; }
            var r = data.ResolveAudio($"se{id}");
            if (r == null) { LogFn($"[loop-se] se{id} 无音频文件"); return; }
            PlayLoopInternal("se", new List<string> { r }, 0.7f, loopEach: true);
        }

        void PlayLoopInternal(string key, List<string> rels, float vol, bool loopEach)
        {
            if (!Enabled) { LogFn($"[loop-{key}] (headless 记账: {string.Join(",", rels)})"); return; }
            int g = gen;
            host.StartCoroutine(LoadClip(rels[0], clip =>
            {
                if (clip == null || g != gen) return;
                StopLoopInternal(key);
                var src = NewSource(vol, loopEach, key == "voice" ? Track.Voice : Track.Ambient);
                src.clip = clip;
                src.Play();
                loopSources[key] = src;
                // op29 的多文件轮换（op30/31 单文件 loop）：列表 >1 时按顺序接播
                if (!loopEach && rels.Count > 1) host.StartCoroutine(RotateList(key, rels, src, vol, g));
            }));
        }

        IEnumerator RotateList(string key, List<string> rels, AudioSource first, float vol, int g)
        {
            int idx = 0;
            while (true)
            {
                if (g != gen) yield break;
                var src = loopSources.TryGetValue(key, out var cur) ? cur : null;
                if (src == null || src != first) yield break;
                if (!src.isPlaying)
                {
                    idx = (idx + 1) % rels.Count;
                    AudioClip clip = null;
                    yield return LoadClipClip(rels[idx], c => clip = c);
                    if (clip == null || g != gen || !loopSources.TryGetValue(key, out cur) || cur != src) yield break;
                    src.clip = clip;
                    src.Play();
                }
                yield return null;
            }
        }

        IEnumerator LoadClipClip(string rel, Action<AudioClip> done) => LoadClip(rel, done);

        void StopLoopInternal(string key)
        {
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
            foreach (var k in new List<string>(loopSources.Keys)) StopLoopInternal(k);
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
