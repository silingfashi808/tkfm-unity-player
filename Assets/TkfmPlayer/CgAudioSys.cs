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
        float bgmFadeFrom; double bgmFadeT0;
        public const float BgmVol = 0.5f;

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
                clipCache[rel] = clip;
                done(clip);
            }
        }

        // ------------------------------------------------- op1 语音：返回时长（秒，0=没放）
        public float PlayVoice(string name)
        {
            string rel = data.ResolveAudio(name);
            if (rel == null) { LogFn($"[voice] 缺少 {name}"); return 0; }
            LogFn($"[voice] {rel}");
            if (!Enabled) return data.AudioDurationOf(CgData.AudioKeyOf(rel));
            float dur = 0;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null) return;
                var src = NewSource(vol: 1f);
                src.clip = clip;
                src.Play();
                dur = clip.length;
            }));
            return dur;   // 异步加载下首帧拿不到时长 → headless/自动模式走 manifest 时长
        }

        // ------------------------------------------------- op11 / spine event 音效
        public void PlaySfx(string name, float volume = 0.8f)
        {
            string rel = data.ResolveAudio(name);
            if (rel == null) { LogFn($"[sfx] 缺少 {name}"); return; }
            if (!Enabled) return;
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null) return;
                var src = NewSource(vol: Mathf.Clamp01(volume));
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
                UnityEngine.Object.Destroy(bgmSource.gameObject);
                bgmSource = null;
            }
            bgmId = 0;
        }

        public void FadeStopBgm(double ms = 250)
        {
            if (bgmSource == null) { bgmId = 0; return; }
            bgmFadeFrom = bgmSource.volume;
            bgmFadeT0 = CgCameraFx.ClockMs;
            bgmId = 0;
            // 渐变在 Tick 里推进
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
            host.StartCoroutine(LoadClip(rel, clip =>
            {
                if (clip == null) return;
                bgmSource = NewSource(vol: BgmVol, loop: true);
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
            host.StartCoroutine(LoadClip(rels[0], clip =>
            {
                if (clip == null) return;
                StopLoopInternal(key);
                var src = NewSource(vol: vol, loop: loopEach);
                src.clip = clip;
                src.Play();
                loopSources[key] = src;
                // op29 的多文件轮换（op30/31 单文件 loop）：列表 >1 时按顺序接播
                if (!loopEach && rels.Count > 1) host.StartCoroutine(RotateList(key, rels, src, vol));
            }));
        }

        IEnumerator RotateList(string key, List<string> rels, AudioSource first, float vol)
        {
            int idx = 0;
            while (true)
            {
                var src = loopSources.TryGetValue(key, out var cur) ? cur : null;
                if (src == null || src != first) yield break;
                if (!src.isPlaying)
                {
                    idx = (idx + 1) % rels.Count;
                    AudioClip clip = null;
                    yield return LoadClipClip(rels[idx], c => clip = c);
                    if (clip == null || !loopSources.TryGetValue(key, out cur) || cur != src) yield break;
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
                UnityEngine.Object.Destroy(src.gameObject);
            }
            loopSources.Remove(key);
        }

        public void StopAllLoops()
        {
            foreach (var k in new List<string>(loopSources.Keys)) StopLoopInternal(k);
        }

        // ------------------------------------------------- 基建

        AudioSource NewSource(float vol, bool loop = false)
        {
            var go = new GameObject("audio");
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = loop;
            src.volume = vol;
            src.spatialBlend = 0f;
            return src;
        }

        IEnumerator DestroyAfter(AudioSource src, float delay)
        {
            oneShots.Add(src);
            yield return new WaitForSeconds(delay);
            oneShots.Remove(src);
            if (src != null) UnityEngine.Object.Destroy(src.gameObject);
        }

        public void Tick(double now)
        {
            if (bgmSource != null && bgmId == 0 && bgmFadeT0 > 0)
            {
                float t = Mathf.Min(1f, (float)((now - bgmFadeT0) / 250.0));
                bgmSource.volume = bgmFadeFrom * (1 - t);
                if (t >= 1)
                {
                    bgmSource.Stop();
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
