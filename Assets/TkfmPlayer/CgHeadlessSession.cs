// 无头会话（编辑模式批跑）：不进 Play Mode、不用协程/MonoBehaviour.Update，
// 自己泵帧 —— 时钟、spine Update、uGUI 刷新、三相机渲染、抓帧全部手工驱动。
// async 延续走 TaskCompletionSource 的同步路径（完成线程 = 主线程），
// 因此 runner.Tick 内联推进剧本，行为与 web 播放器的 requestAnimationFrame 泵一致。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgHeadlessSession
    {
        public CgData Data;
        public CgCameraFx CamFx;
        public CgStage Stage;
        public CgEffects Fx;
        public CgAudioSys Audio;
        public CgRunner Runner;

        public string ScriptId = "10091";
        public string Lang = "sc";
        public string Aspect = "20:9";
        public float Speed = 8f;
        public int Seed = 12345;
        public double MaxSimSeconds = 1200;
        public string DumpPath;
        public string ShotsDir;
        public int ShotAtCmd;                     // 跑到该指令序号（1 基 cmd i）后抓帧；0=只在结束抓

        public bool PausedStart;             // 探针：StartScript 前先暂停
        public bool DiagPerCamera;
        // ---- 视频录制（showcase）
        public bool Showcase;                // 自动推进对白（打字机可见、auto 等待），不等待点击
        public string VideoPath;             // 输出 mp4；null = 不录
        public string FfmpegExe;             // ffmpeg 可执行文件
        public int VideoStartCmd = 1;        // 从该指令（1 基 cmd 序号）起开始录
        public double VideoMaxSeconds = 120; // 录制上限（模拟秒）
        public string EndKind, Fatal;
        public double SimSeconds;
        public long WallMs;
        public int LastErrorCount;

        public int ExitCode =>
            Fatal == null && (EndKind == "natural" || EndKind == "fade-do-stop") ? 0 : 1;

        readonly List<(string tag, CgStage.FrameStats st)> shots = new List<(string, CgStage.FrameStats)>();

        public void Run()
        {
            var wall = Stopwatch.StartNew();
            UnityEngine.Random.InitState(Seed);
            CamFx = new CgCameraFx();
            Data = new CgData();
            try { Data.LoadManifest(); }
            catch (Exception e) { Fatal = "manifest 加载失败: " + e.Message; return; }
            // 【P3】LoadText 缺语言文件现在是安全 no-op（返回 false）——无头批跑必须 fail-fast：
            // 否则 --lang jp 在单语言数据根上会静默产出全"未收录文本"的垃圾校验物还 exit 0。
            try
            {
                if (!Data.LoadText(Lang))
                {
                    Fatal = $"text 加载失败: text/{Lang}.json 不存在（P3 单语言数据包只带 {Data.Lang}）";
                    return;
                }
            }
            catch (Exception e) { Fatal = "text 加载失败: " + e.Message; return; }

            var font = CgPlayerBootstrap.LoadUiFont();
            Stage = new CgStage(Data, CamFx);
            Stage.LogFn = s => UnityEngine.Debug.Log("[TKFM] " + s);
            Fx = new CgEffects(Stage, CamFx, font) { LogFn = Stage.LogFn };
            Audio = new CgAudioSys(Data, null) { LogFn = Stage.LogFn, Enabled = false };
            Runner = new CgRunner(Data, Stage, CamFx, Fx, Audio, font)
            {
                Headless = true,
                SpeedK = Speed,
            };
            Runner.particles.ManualSim = true;   // 无头批处理无 PlayerLoop，粒子手动模拟
            Runner.actors.ManualSim = true;      // 角色层 spine 动画同理手动泵
            // 同时进 debugLog（dump / 错误计数 / 等价性对照）与 Unity 日志
            Runner.LogFn = s2 =>
            {
                Runner.Log(s2);
                Stage.LogFn(s2);
            };
            // Stage/Audio 自身的日志（[bg] set / [actor] 装载 / [slots] 等）也要进 debugLog，
            // 否则 dump / 剧本级单测（script_checks）看不到它们（2026-11-04：之前只进控制台）
            Stage.LogFn = s2 =>
            {
                UnityEngine.Debug.Log("[TKFM] " + s2);
                Runner.Log(s2);
            };
            Audio.LogFn = Stage.LogFn;           // Audio 的 [bgm]/[se] 行同样进 debugLog

            if (!string.IsNullOrEmpty(ShotsDir)) Directory.CreateDirectory(ShotsDir);
            if (!string.IsNullOrEmpty(Aspect) && Aspect != "20:9") Stage.SetAspect(Aspect);
            Stage.LogFn($"[headless] script={ScriptId} lang={Lang} aspect={Aspect} speed={Speed} seed={Seed}");

            if (Showcase)
            {
                Runner.Headless = false;     // 打字机可见、auto 等待语音时长
                Runner.ToggleAuto();         // autoMode = true：自动推进，不等点击
                /* showcase = 无人值守整段录制：新配置默认会在无文本 CG 展示门等点击（op16/op65534），
                 * 录制模式显式关闭该抑制，保持连续出片。 */
                Runner.NoAutoInTextlessCg = false;
            }
            if (PausedStart) Runner.SetPaused(true);
            Stage.DiagPerCamera = DiagPerCamera;
            Runner.StartScript(ScriptId, true);

            if (VideoPath != null) StartVideo();
            if (!PausedStart) RunLoopUntilEnd();
            if (!PausedStart) MaybeSnapshot();   // 收尾补一拍：快照已挪到 Tick 前，最后一帧的 pc 不会再有下一帧来记录
            if (!PausedStart) TakeShot("end");
            StopVideo();
            EndKind = Runner.EndKind;
            LastErrorCount = CountErrors();
            wall.Stop();
            WallMs = wall.ElapsedMilliseconds;
            Stage.LogFn($"[headless] done endKind={EndKind} fatal={Fatal} sim={SimSeconds:F1}s wall={WallMs}ms pc={Runner.pc}/{Runner.cmds.Count} err={LastErrorCount}");
            if (!string.IsNullOrEmpty(DumpPath)) WriteDump();
        }

        // 逐 pc 快照（等价性对照用）：pc 变化的那一帧记录相机/显隐/动画/遮罩状态
        public class PcSnapshot
        {
            public int pc;
            public float x, y, z, rot, fov;
            public bool active, tweenBusy, anim0;
            public string anim, skin, page;
            public List<object> visible;
            public int visibleHidden;
            public List<int> hardHidden;    // op25 硬关集合（Slot_nn 编号，相位无关，对账结构项）
        }

        public readonly List<PcSnapshot> Snapshots = new List<PcSnapshot>();
        int snapLastPc = -1;

        void MaybeSnapshot()
        {
            if (Runner == null || Runner.pc == snapLastPc) return;
            snapLastPc = Runner.pc;
            var cam = CamFx;
            bool motionOn = cam.motionPos.on || cam.motionPos.ending || cam.motionPush.on || cam.motionPush.ending
                         || cam.motionAng.on || cam.motionAng.ending;
            Snapshots.Add(new PcSnapshot
            {
                pc = Runner.pc,
                x = cam.st.x, y = cam.st.y, z = cam.st.z, rot = cam.st.rot, fov = cam.st.fov,
                active = cam.active,
                tweenBusy = cam.AnyTween || motionOn || cam.vib.on || cam.shakeActive,
                anim = Runner.stage.Page?.CurrentAnimation(),
                skin = Runner.stage.Page?.Skeleton?.Skin?.Name,
                page = Runner.stage.Page?.Meta.key,
                visible = Runner.VisibleInfo(),
                visibleHidden = Runner.VisibleInfo().Count,
                // op25 硬关集合是 op 驱动、与动画采样相位无关 —— 对账的结构项用它，
                // 不再用"att=None 推断"（动画时间轴同样会改 att，2026-11-04）
                hardHidden = Runner.stage.Page == null
                    ? new List<int>()
                    : Runner.stage.Page.hardHidden.OrderBy(x => x).ToList(),
            });
        }

        // 主循环体：跑一帧（dt = 1/60 模拟帧）
        public void Frame(float dt)
        {
            CgCameraFx.ClockMs += dt * 1000.0 * Speed;
            double now = CgCameraFx.ClockMs;
            float animDt = dt * Speed;

            bool dirty = CamFx.UpdateCamera(now);
            dirty |= CamFx.UpdateMotion(now);
            dirty |= CamFx.UpdateVibrate(now, animDt);
            dirty |= CamFx.UpdateScreenShake(now);
            if (dirty) CamFx.ApplyTransform();
            Fx.UpdateBgMask(now);
            Fx.Tick(now, animDt);
            Runner.particles.Update(now, animDt);   // op51-55/62：粒子补间/组播/自动停止（docs §5.7）
            Runner.actors.Update(now, animDt);      // op17/63/66：角色补间 + spine 手动泵（docs §5.8）
            var page = Stage.Page;
            if (page != null && page.SAnim != null)
            {
                page.SAnim.Update(animDt);
                page.SAnim.LateUpdate();
                page.UpdateTsTween(now);
                page.UpdateSlotAlphas(now);   // op25 软切 0.3s alpha 补间（游戏真值 FadeAlpha 0.3f）
            }
            // 逐 pc 快照在 Tick 之前取（2026-11-04，D22）：上一帧 Tick 里产生的状态变化
            // （建页 / op23 换动画 / op24 换肤）已经过本帧 SAnim.Update 一次真实推进，
            // 姿态与状态同源。旧实现放在 Tick 之后 —— 同帧刚建/刚切的页面还停在 setup
            // 姿态：11961 pc65 三槽 att 差（web 已 apply Act_01、Unity 未 apply）与
            // 11302 pc261 a=0.275（状态 Act_03、姿态 Act_01@0）都是这一条造成的假阳性。
            MaybeSnapshot();
            Runner.Tick(now);
            // showcase：顶部 HUD 显示播放状态（抓帧前更新，随画面一起进视频）
            if (recorder != null && Runner != null && videoFrame % 30 == 0)
            {
                var st = CamFx.st;
                Runner.SetHud(
                    $"tkfm cg player (unity)  savg{ScriptId}\n" +
                    $"pc={Runner.pc}/{Runner.cmds.Count}  page={Stage.Page?.Meta.key}  anim={Stage.Page?.CurrentAnimation()}\n" +
                    $"cam=({st.x:F1},{st.y:F1},z{st.z:F1} rot{st.rot:F1} fov{st.fov:F0})  t={SimSeconds:F0}s");
            }
            Canvas.ForceUpdateCanvases();
            SimSeconds = now / 1000.0;
            CaptureVideoFrame();
        }

        // ================================================================ 视频录制

        System.Diagnostics.Process videoProc;
        CgVideoRecorder recorder;
        int videoFrame;
        double videoSimStart = -1;
        int captureEvery = 1;

        void StartVideo()
        {
            try
            {
                captureEvery = Math.Max(1, (int)Math.Round(2.0 / Math.Max(0.25, Speed)));
                recorder = new CgVideoRecorder(Stage, FfmpegExe, VideoPath);
                Stage.LogFn($"[video] 录制开始 -> {VideoPath}（startCmd={VideoStartCmd} max={VideoMaxSeconds}s 30fps）");
            }
            catch (Exception e)
            {
                Stage.LogFn($"[video] ffmpeg 启动失败: {e.Message}");
                recorder = null;
            }
        }

        void CaptureVideoFrame()
        {
            if (recorder == null) return;
            videoFrame++;
            if (Runner.pc - 1 < VideoStartCmd) return;       // 还没到起始指令
            if (videoSimStart < 0) { videoSimStart = SimSeconds; Stage.LogFn($"[video] 首帧 @pc={Runner.pc}"); }
            if (SimSeconds - videoSimStart >= VideoMaxSeconds) return;
            // 帧率配速：Frame 每帧推进 dt*Speed 模拟秒 → 每模拟秒 60/Speed 帧；
            // 每 framesPerSimSec/30 帧取 1 帧 → 视频恒为 30fps 且与模拟时长 1:1
            if (videoFrame % captureEvery != 0) return;
            recorder.Capture();
        }

        void StopVideo()
        {
            if (recorder == null) return;
            int frames = recorder.Frames;
            recorder.Dispose();
            recorder = null;
            Stage.LogFn($"[video] 完成：{frames} 帧（{frames / 30.0:F1}s @30fps）-> {VideoPath}");
        }

        // 推进模拟时间 simMs 毫秒（探针用）；返回是否中途出现 fatal
        public bool Pump(double simMs)
        {
            double target = CgCameraFx.ClockMs + simMs;
            const float dt = 1f / 60f;
            int guard = 0;
            while (CgCameraFx.ClockMs < target && Fatal == null && guard++ < 60 * 60 * 30)
                Frame(dt);
            return Fatal != null;
        }

        void RunLoopUntilEnd()
        {
            const float dt = 1f / 60f;
            int guard = 0;
            while (Runner.EndKind == null && Fatal == null)
            {
                guard++;
                Frame(dt);
                if (ShotAtCmd > 0 && Runner.pc - 1 >= ShotAtCmd)
                {
                    ShotAtCmd = 0;   // 只抓一次
                    TakeShot($"cmd{(Runner.pc - 1)}");
                }
                if (SimSeconds > MaxSimSeconds)
                {
                    Fatal = $"超时（模拟 {MaxSimSeconds}s，pc={Runner.pc}）";
                    break;
                }
                if (guard > 60 * 60 * 24) { Fatal = "帧数超限"; break; }
            }
        }

        int CountErrors()
        {
            int n = 0;
            foreach (var l in Runner.debugLog) if (l.Contains("[ERROR]")) n++;
            return n;
        }

        public void TakeShot(string tag)
        {
            var st = Stage.Capture(withPng: true);
            shots.Add((tag, st));
            if (!string.IsNullOrEmpty(ShotsDir))
            {
                string p = Path.Combine(ShotsDir, $"shot_{ScriptId}_{tag}.png");
                File.WriteAllBytes(p, st.png);
                Stage.LogFn($"[shot] {p} painted={st.paintedPct:F1}% magenta={st.magenta} centroid=({st.centroid[0]:F0},{st.centroid[1]:F0}) bbox=[{string.Join(",", st.bbox)}]");
            }
        }

        public void WriteDump()
        {
            var o = new Dictionary<string, object>
            {
                ["script"] = ScriptId,
                ["lang"] = Lang,
                ["aspect"] = Aspect,
                ["speed"] = Speed,
                ["seed"] = Seed,
                ["endKind"] = EndKind,
                ["fatal"] = Fatal,
                ["simSeconds"] = SimSeconds,
                ["wallMs"] = WallMs,
                ["pc"] = Runner?.pc ?? -1,
                ["cmds"] = Runner?.cmds.Count ?? -1,
                ["errorCount"] = LastErrorCount,
                ["opCounts"] = Runner?.opCounts.ToDictionary(kv => kv.Key.ToString(), kv => (object)kv.Value),
                ["cam"] = Runner?.CamState(),
                ["mask"] = Fx == null ? null : Fx.MaskState().ToString(),
                ["visibleInfo"] = Runner?.VisibleInfo(),
                ["slotMap"] = Runner?.SlotMap(),
                ["opCountsList"] = Runner?.opCounts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}").ToList(),
                ["snapshots"] = Snapshots.Select(sn => new Dictionary<string, object>
                {
                    ["pc"] = sn.pc,
                    ["cam"] = new[] { sn.x, sn.y, sn.z, sn.rot, sn.fov },
                    ["active"] = sn.active,
                    ["busy"] = sn.tweenBusy,
                    ["anim"] = sn.anim,
                    ["skin"] = sn.skin,
                    ["page"] = sn.page,
                    ["visible"] = sn.visible,
                    ["hardHidden"] = sn.hardHidden,
                }).ToList(),
                ["opLog"] = Runner?.debugLog.Where(l => l.StartsWith("#")).ToList(),
                ["shots"] = shots.Select(s => new Dictionary<string, object>
                {
                    ["tag"] = s.tag,
                    ["painted"] = s.st.painted,
                    ["paintedPct"] = s.st.paintedPct,
                    ["magenta"] = s.st.magenta,
                    ["meanRGB"] = new[] { s.st.rSum / (s.st.w * s.st.h), s.st.gSum / (s.st.w * s.st.h), s.st.bSum / (s.st.w * s.st.h) },
                    ["bbox"] = s.st.bbox,
                    ["centroid"] = s.st.centroid,
                }).ToList(),
                ["log"] = Runner?.debugLog,
            };
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(o, Newtonsoft.Json.Formatting.Indented);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(DumpPath)));
            File.WriteAllText(DumpPath, json, new System.Text.UTF8Encoding(false));
        }
    }

    // 把三相机合成帧直接经 stdin 管道喂给 ffmpeg（rawvideo rgba → libx264 mp4），
    // 不落 PNG 序列。行序翻转：Unity ReadPixels 自下而上，rawvideo 要自上而下。
    public class CgVideoRecorder : IDisposable
    {
        readonly CgStage stage;
        readonly Process proc;
        readonly RenderTexture rt;
        readonly Texture2D tex;
        readonly byte[] frame;
        readonly int w, h;
        public int Frames { get; private set; }

        public CgVideoRecorder(CgStage stage, string ffmpegExe, string outPath)
        {
            this.stage = stage;
            w = stage.ViewW; h = stage.ViewH;
            frame = new byte[w * h * 4];
            rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe))
                throw new FileNotFoundException("ffmpeg 不存在: " + ffmpegExe);
            var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegExe,
                Arguments = $"-y -loglevel error -f rawvideo -pix_fmt rgba -s {w}x{h} -framerate 30 -i - " +
                            $"-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -movflags +faststart \"{Path.GetFullPath(outPath)}\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            proc = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg 进程启动失败");
        }

        public void Capture()
        {
            stage.bgCamera.targetTexture = rt; stage.bgCamera.Render();
            stage.cgCamera.targetTexture = rt; stage.cgCamera.Render();
            stage.uiCamera.targetTexture = rt; stage.uiCamera.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            stage.bgCamera.targetTexture = null; stage.cgCamera.targetTexture = null; stage.uiCamera.targetTexture = null;

            var px = tex.GetPixels32();   // 自下而上
            for (int y = 0; y < h; y++)
            {
                int srcRow = (h - 1 - y) * w;
                int dstRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    var c = px[srcRow + x];
                    int o = (dstRow + x) * 4;
                    frame[o] = c.r; frame[o + 1] = c.g; frame[o + 2] = c.b; frame[o + 3] = c.a;
                }
            }
            proc.StandardInput.BaseStream.Write(frame, 0, frame.Length);
            Frames++;
        }

        public void Dispose()
        {
            try
            {
                proc.StandardInput.Close();
                if (!proc.WaitForExit(120000))
                {
                    proc.Kill();
                    stage.LogFn("[video] ffmpeg 编码超时被终止");
                }
                string err = proc.StandardError.ReadToEnd();
                if (!string.IsNullOrEmpty(err)) stage.LogFn("[video] ffmpeg stderr: " + err.TrimEnd());
            }
            catch (Exception e)
            {
                stage.LogFn("[video] 收尾异常: " + e.Message);
            }
            finally
            {
                proc.Dispose();
                UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(rt);
            }
        }
    }
}
