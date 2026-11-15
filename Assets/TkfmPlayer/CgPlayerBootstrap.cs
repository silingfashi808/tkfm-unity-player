// 运行时入口：装配 数据/舞台/特效/音频/执行器，驱动全局时钟，处理交互输入。
// 交互（编辑器 Play / PC player）：
//   点击画面     推进一句 / 打字中先补全（点在对白框按钮等 UI 上时不推进）
//   画面内下拉   超过 200px 隐藏剧本文本显示区域（快进期间禁用）；隐藏态点击任意位置只重新显示、不推进
//                （自动播放/快进不强制重新显示，音频/spine/粒子照常）
//   长按 ≥1s     快进（松手退出）
//   R 重播  A 自动  J 已播放剧本  X 跳过剧本  N 下一个剧本  B 随机剧本  L 切语言  V 切画幅  S 抓帧  H 收起 HUD
//   G 图鉴  M 设置（右上角菱形键同效；弹窗内 Esc = 取消）
//   首页（OpenGalleryOnStart=true 时以首页开场，不再自动开图鉴）：CG鉴赏 → 进图鉴、
//             设置 → 首页内嵌设置子页：4 轨音量（Esc=取消）+ 播放小节（F3 帧率 30/60/120、
//             F4 自动时点击推进、F5 CG自动播放 —— 三项按下即生效即持久化，键 tkfm.cg.player.v1.*）、
//             角色鉴赏 → CgCharaViewerUi demo（列表选角色 + spine 待机展示；
//             Esc = 关闭回首页，viewer 前台时输入整体不透传）。
//             首页前台时输入整体不透传、Esc 无操作（不退出程序）；
//             图鉴 Esc 且无剧本在手 = 回首页（播放中按 G 打开的图鉴 Esc 仍直接关闭回播放）
//   对白框右下三个按钮 = ▶ 自动 / SKIP 跳过剧本 / ≡ 已播放剧本（原版 UI_Avg 的 BtnAuto/BtnSkip/BtnLog）
// 无头批跑：Editor/CgPlayerCli.cs -executeMethod CgPlayerCli.Run（headless + dump JSON）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;

namespace TkfmPlayer
{
    public class CgPlayerBootstrap : MonoBehaviour
    {
        public static CgPlayerBootstrap Instance { get; private set; }
        public static string[] CliArgs = Array.Empty<string>();   // Editor CLI 注入

        public CgData Data { get; private set; }
        public CgCameraFx CamFx { get; private set; }
        public CgStage Stage { get; private set; }
        public CgEffects Fx { get; private set; }
        public CgAudioSys Audio { get; private set; }
        public CgRunner Runner { get; private set; }
        public CgGallery Gallery { get; private set; }
        public CgSettingsUi Settings { get; private set; }
        public CgHomeUi Home { get; private set; }   // 首页（OpenGalleryOnStart=false 时不建，恒为 null）
        public CgCharaViewerUi CharaViewer { get; private set; }   // 角色鉴赏 demo（随首页建；同上恒 null 场景）
        public CgLoadingUi Loading { get; private set; }   // 原版 UI_Loading 底部旋转图标 + LOADING 提示
        public bool OpenGalleryOnStart = true;   // Play 模式先显示 CG 图鉴（编辑器菜单「播放指定剧本」会置 false）

        public bool Headless;          // CLI 无头模式
        public bool NoAudio;           // 无音频设备（批跑）
        public float Speed = 1f;       // 时钟加速
        public int Seed = 12345;
        public string ScriptId;        // 开场剧本
        /* F5「CG自动播放」（首页设置子页）：开启后每次「选好剧本起播」自动进入 auto 推进。
         * 来源 = PlayerPrefs（CgHomeUi.PrefAutoPlay = "tkfm.cg.player.v1.autoPlay"），
         * 默认 OFF（DefaultAutoPlay）。生效时机 = 下一次起播（一次性 pending，
         * 见 CgRunner.PendingAutoStart），不改当前正在播的剧本。 */
        public bool AutoPlayOnStart;
        public string DumpPath;        // CLI dump 输出
        public string ShotsDir;        // CLI 抓帧目录
        public double ShotAfterCmd;    // 跑到该指令序号后抓帧（0 = 不抓）
        public double MaxSeconds = 600;

        public bool Finished { get; internal set; }
        public string FatalError;

        Font font;
        float nextHud;
        float fpsWindowStart; int fpsFrames; float fps;
        double pressAt = -1;
        int langIdx;
        int aspectIdx = 1;
        int screenW = -1, screenH = -1;      // 上次应用画面自适应时的屏幕尺寸
        static readonly string[] Langs = { "jp", "tc", "sc", "en", "kr" };

        public IEnumerator Start()
        {
            Instance = this;
            if (CliArgs.Length > 0) ParseCliArgs();
            if (!Headless) Screen.sleepTimeout = SleepTimeout.NeverSleep;   // 设备上放 CG 中途不息屏

            UnityEngine.Random.InitState(Seed);
            CamFx = new CgCameraFx();
            Data = new CgData();

            yield return null;   // 让首帧的日志先出去

            // 设备端首次启动：先引导开启「所有文件访问权限」，再由用户输入解压出来的
            // playerdata 路径，最后 app 自己把数据搬进内部私有目录（属主天然正确）。
            // 内部已有数据（含之前用 run-as 手工投递的）时整段跳过。
            yield return RunDeviceDataImport();
            if (!string.IsNullOrEmpty(AndroidDataImporter.Error))
            {
                AndroidImportUi.Hide();      // 导入界面层级更高，先撤掉再看错误页
                FatalError = "数据导入失败: " + AndroidDataImporter.Error;
                Debug.LogError("[TKFM] " + FatalError);
                ShowFatal(FatalError);
                Finished = true;
                yield break;
            }

            try
            {
                Data.LoadManifest();
            }
            catch (Exception e)
            {
                FatalError = "manifest 加载失败: " + e.Message;
                Debug.LogError("[TKFM] " + FatalError);
                ShowFatal(FatalError);      // 设备上没有 logcat 可看，必须把缺数据这件事画在屏上
                Finished = true;
                yield break;
            }
            try { Data.LoadText(Data.Lang); }
            catch (Exception e) { Debug.LogWarning("[TKFM] 默认语言加载失败: " + e.Message); }

            font = LoadUiFont();
            Stage = new CgStage(Data, CamFx);
            Stage.LogFn = Log;
            if (!Headless)
            {
                // 真机 / Play：逻辑画幅 720×ViewH 等比居中放进物理屏幕，四周补黑。
                // 无头批跑（CLI/探针/所有像素断言）保持全屏，不启用此路径。
                Stage.ScreenFit = true;
                screenW = Screen.width; screenH = Screen.height;
                Stage.ApplyScreenFit(screenW, screenH);
                Log($"[fit] screen={screenW}x{screenH} view={Stage.ViewW}x{Stage.ViewH} " +
                    $"rect={Stage.Viewport} bars={Stage.ViewportPixels}");
            }
            Fx = new CgEffects(Stage, CamFx, font) { LogFn = Log };
            Audio = new CgAudioSys(Data, this) { LogFn = Log, Enabled = !NoAudio };
            Runner = new CgRunner(Data, Stage, CamFx, Fx, Audio, LoadDialogueFont())
            {
                LogFn = Log,
                Headless = Headless,
                SpeedK = Speed,
                OnSkip = SkipScript,
            };

            // F3/F4/F5：播放档位只在非无头时读取与应用 —— 无头批跑的逐 pc 对账基线不能被
            // targetFrameRate 设置扰动（它不影响 Time.timeScale 的逻辑时钟，但别动就是了），
            // CLI 也不建 UI；ClickAdvancesInAuto 对无头无意义（无头不点击、推进门直接短路）；
            // AutoPlayOnStart 同理（无头不自动推进，RequestScript 里的 pending 也被 !Headless 挡住）。
            if (!Headless)
            {
                SetTargetFps(PlayerPrefs.GetInt(CgHomeUi.PrefFps, CgHomeUi.DefaultFps));
                SetClickAdvancesInAuto(PlayerPrefs.GetInt(CgHomeUi.PrefClickAdv, CgHomeUi.DefaultClickAdv) != 0);
                AutoPlayOnStart = PlayerPrefs.GetInt(CgHomeUi.PrefAutoPlay, CgHomeUi.DefaultAutoPlay) != 0;
            }

            // CG 图鉴（非无头）。是否自动打开由 OpenGalleryOnStart 控制；
            // 编辑器菜单「播放指定剧本」会置 false，直接看片，按 G 仍可打开。
            if (!Headless)
            {
                // 加载提示必须先于图鉴建好：点击预览图后的预载窗口由它撑住画面
                Loading = CgLoadingUi.Create(Data, font);

                var galleryGo = new GameObject("CgGallery");
                Gallery = galleryGo.AddComponent<CgGallery>();
                Gallery.Initialize(this, Data, Runner, font);

                // 右上角菱形菜单键 + 原版设置弹窗（5 轨音量 / 静音 / 回到图鉴）
                var settingsGo = new GameObject("CgSettingsUi");
                Settings = settingsGo.AddComponent<CgSettingsUi>();
                Settings.Initialize(this, Data, Audio, Gallery, font);

                if (OpenGalleryOnStart)
                {
                    // 首页开场（CG鉴赏/设置/角色鉴赏），不自动 Gallery.Open()；
                    // 编辑器菜单「播放指定剧本」置 OpenGalleryOnStart=false，不建首页，行为与旧版一致。
                    Home = CgHomeUi.Create(this, Data, Audio, font);
                    Home.OnOpenGallery = () =>
                    {
                        Home.Hide();
                        Gallery.Open();
                        Settings.HideMenu(false);   // 菜单键联动照旧；图鉴在前台时 Update 每帧会再隐藏
                    };
                    Home.OnFpsChanged = SetTargetFps;                     // F3：帧率三段按钮（立即生效+持久化）
                    Home.OnClickAdvanceChanged = SetClickAdvancesInAuto;  // F4：自动时点击推进开关（同上）
                    Home.OnAutoPlayChanged = SetAutoPlayOnStart;          // F5：CG自动播放（下一次起播生效）

                    // 角色鉴赏 demo：首页 ↔ viewer 双向切换（viewer 关闭回首页，Esc 同款走 PressBack）
                    CharaViewer = CgCharaViewerUi.Create(this, Data, Stage, font);
                    Home.OnOpenCharaViewer = () =>
                    {
                        Home.Hide();
                        CharaViewer.Open();
                    };
                    CharaViewer.OnCloseRequested = () =>
                    {
                        CharaViewer.Close();
                        Home.Show();
                    };
                    Home.Show();
                }
                Settings.HideMenu(Gallery.Visible);
            }

            if (!string.IsNullOrEmpty(ShotsDir)) Directory.CreateDirectory(ShotsDir);

            Log($"[boot] data root={Data.dataRoot}");
            // Android 上把两个可投递落点都打出来：SAF 导入写内部、adb push 写外部，
            // 只有一个是实际生效的（"导入了但没变化"全靠这两行区分）。
            if (Application.platform == RuntimePlatform.Android)
                Log($"[boot] roots {CgData.DescribeAndroidRoots()}");
            Log($"[boot] scripts={Data.pageScripts.Count} audio={Data.audioIndex.Count} text={Data.textData.Count} lang={Data.Lang} view={Stage.ViewW}x{Stage.ViewH}");

            if (!string.IsNullOrEmpty(ScriptId))
                RequestScript(ScriptId);
        }

        /// <summary>
        /// 统一的「起播一个剧本」入口：真机 / Play 模式一律经过图鉴的预载协程
        /// （底部 loading → 分帧预载全部 CG 页 → 起播），保证资源装载只发生在进入 CG 之前。
        /// Headless 批跑保持直接起播，逐 pc 对账基线不变。
        /// </summary>
        public void RequestScript(string sid)
        {
            if (Runner == null || string.IsNullOrEmpty(sid)) return;
            ScriptId = sid;
            /* F5：用户主动选剧本 = 一次性 pending 标记，StartScript 消费一次。
             * 图鉴点击走 Gallery.PlayScript（CgGallery.Play 里有同款置位），两条入口覆盖
             * 「选好剧本」的全部路径；op7 ChangeAvg 的内部换剧本不经过这里，所以不会把
             * 用户手动关掉的 auto 又强行打开。无头批跑绝不置位（逐 pc 对账基线不动）。 */
            if (!Headless) Runner.PendingAutoStart = AutoPlayOnStart;
            if (!Headless && Gallery != null && Application.isPlaying) { Gallery.PlayScript(sid); return; }
            Runner.StartScript(sid, resetPage: true);
        }

        void Log(string s) => Debug.Log("[TKFM] " + s);

        // Overlay Canvas：致命错误与数据导入进度共用一套，不依赖 CgStage（此时舞台还没建）。
        GameObject noticeGo;
        UnityEngine.UI.Text noticeText;

        UnityEngine.UI.Text EnsureNotice()
        {
            if (noticeGo != null) return noticeText;
            var go = new GameObject("TkfmNotice");
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 9999;
            var tgo = new GameObject("Text", typeof(RectTransform));
            tgo.transform.SetParent(go.transform, false);
            var rt = (RectTransform)tgo.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(24, 24); rt.offsetMax = new Vector2(-24, -24);
            var txt = tgo.AddComponent<UnityEngine.UI.Text>();
            txt.font = LoadUiFont();
            txt.fontSize = 28;
            txt.color = Color.white;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            noticeGo = go;
            noticeText = txt;
            return txt;
        }

        IEnumerator RunDeviceDataImport()
        {
            if (Application.platform != RuntimePlatform.Android) yield break;
            if (!AndroidDataImporter.NeedsImport()) yield break;

            while (true)
            {
                // 1) 应用内只放一个按钮，点击后拉起系统内置文件选择器。
                yield return AndroidImportUi.WaitForPick(Log);

                // 2) 系统选择器选目录 → Java 侧 ContentResolver 复制到内部私有目录。
                AndroidDataImporter.StartSystemPicker();
                if (!string.IsNullOrEmpty(AndroidDataImporter.Error)) yield break;
                yield return AndroidDataImporter.WaitForResult(Log, AndroidImportUi.SetStatus);

                if (AndroidDataImporter.LastState == "done") { AndroidImportUi.Hide(); yield break; }
                if (AndroidDataImporter.LastState == "error") yield break;

                // 用户取消选择：回到按钮页重来，不锁死。
                AndroidImportUi.SetStatus("未选择文件夹，可重新点击按钮选择。");
            }
        }

        void ShowFatal(string msg)
        {
            if (Headless) return;
            EnsureNotice().text = "CG 播放器启动失败\n\n" + msg;
        }

        public static Font LoadUiFont()
        {
            // CJK 动态字体：Unity 的 OS 动态字体**不做系统级字形回退**，选中的 typeface 没有汉字就变方框。
            // PC 侧用雅黑/黑体；Android 侧要命中带 CJK 的字体名（DroidSansFallback / NotoSansCJK 是
            // AOSP 的中文回退字体，HyperOS/MIUI 另有 MiSans），"sans-serif"=Roboto 只兜底拉丁。
            string[] candidates =
            {
                "Microsoft YaHei", "微软雅黑", "SimHei",
                "Droid Sans Fallback", "NotoSansCJK-Regular", "Noto Sans CJK SC",
                "Source Han Sans SC", "MiSans", "sans-serif", "Arial"
            };
            foreach (var c in candidates)
            {
                try
                {
                    var f = Font.CreateDynamicFontFromOSFont(c, 30);
                    if (f != null) { f.name = "TkfmUi-" + c; return f; }
                }
                catch { }
            }
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        /// <summary>
        /// 对白/剧本记录用的原版字体：UI_Avg 的 TextTalk/TextName 实际就是
        /// NotoSansCJKtc-Medium（APK 的 font_assets_all bundle，由
        /// work/tools/export_ui_dialogue.py 抽成工程内 Resources/Fonts/*.otf）。
        /// 缺失时退回系统字体，只影响字形观感，不影响播放。
        /// </summary>
        public static Font LoadDialogueFont()
        {
            var f = Resources.Load<Font>("Fonts/NotoSansCJKtc-Medium");
            return f != null ? f : LoadUiFont();
        }

        // ================================================================ CLI 参数

        void ParseCliArgs()
        {
            for (int i = 0; i < CliArgs.Length; i++)
            {
                string a = CliArgs[i];
                switch (a)
                {
                    case "--script": ScriptId = Next(CliArgs, ref i); break;
                    case "--dump": DumpPath = Next(CliArgs, ref i); break;
                    case "--shots": ShotsDir = Next(CliArgs, ref i); break;
                    case "--shot-cmd": double.TryParse(Next(CliArgs, ref i), out var sc); ShotAfterCmd = sc; break;
                    case "--speed": float.TryParse(Next(CliArgs, ref i), out var sp); Speed = sp; break;
                    case "--seed": int.TryParse(Next(CliArgs, ref i), out var sd); Seed = sd; break;
                    case "--max-seconds": double.TryParse(Next(CliArgs, ref i), out var ms); MaxSeconds = ms; break;
                    case "--lang": DataLangOverride = Next(CliArgs, ref i); break;
                    case "--aspect": AspectOverride = Next(CliArgs, ref i); break;
                }
            }
            Headless = true;
            NoAudio = true;
        }

        string DataLangOverride, AspectOverride;

        static string Next(string[] args, ref int i)
        {
            i++;
            return i < args.Length ? args[i] : "";
        }

        // ================================================================ 主时钟

        void Update()
        {
            // 旋转 / 分屏 / 分辨率变化后重排画面区（切画幅由 CgStage.ApplyViewSize 内部重算）
            if (!Headless && Stage != null && (Screen.width != screenW || Screen.height != screenH))
            {
                screenW = Screen.width; screenH = Screen.height;
                Stage.ApplyScreenFit(screenW, screenH);
                Log($"[fit] screen={screenW}x{screenH} view={Stage.ViewW}x{Stage.ViewH} rect={Stage.Viewport}");
            }
            bool frozen = Runner != null && Runner.Frozen;   // SKIP 确认：冻结时钟/动画/音频/推进
            float dt = frozen ? 0f : Time.deltaTime;
            if (Runner != null && !frozen) CgCameraFx.ClockMs += dt * 1000.0 * Math.Max(0.0001, Runner.SpeedK);
            double now = CgCameraFx.ClockMs;

            if (!frozen && CamFx != null && Stage != null)
            {
                bool dirty = CamFx.UpdateCamera(now);
                dirty |= CamFx.UpdateMotion(now);
                dirty |= CamFx.UpdateVibrate(now, dt);
                dirty |= CamFx.UpdateScreenShake(now);
                if (dirty) CamFx.ApplyTransform();
                Fx?.UpdateBgMask(now);
                Fx?.Tick(now, dt);
                Runner?.particles.Update(now, dt);   // op51-55/62 粒子（docs §5.7）
                Runner?.actors.Update(now, dt);      // op17/63/66 角色层（spine 在 Play 模式自更新，这里只跑补间）
                Stage.Page?.UpdateTsTween(now);
            }
            if (!frozen)
            {
                Runner?.Tick(now);
                Audio?.Tick(now);
            }

            // CLI 抓帧钩子
            if (Headless && ShotAfterCmd > 0 && Runner != null && (Runner.pc - 1) >= ShotAfterCmd && ShotAfterCmd > 0 && !shotTaken)
            {
                shotTaken = true;
                TakeShot(ShotsDir, $"cmd{Runner.pc - 1}");
            }
            // 完成判定
            if (!Headless && Runner != null && Runner.TryConsumeScriptEnd(out var endKind))
                HandleScriptEnd(endKind);                       // 在 Execute 调用栈外清场并回图鉴
            if (Runner != null && Runner.EndKind != null && !Finished)
            {
                Finished = true;
            }
            if (Headless && now > MaxSeconds * 1000 && !Finished)
            {
                FatalError = $"超时（{MaxSeconds}s）pc={Runner?.pc}";
                Finished = true;
            }

            // 图鉴/首页/角色鉴赏在前台时隐藏菜单键（设置画布 1200 > 首页 1100，不隐藏就会浮在首页右上角）；
            // 设置弹窗打开时由它自己管菜单键显隐
            if (!Headless && Settings != null && !Settings.Visible)
                Settings.HideMenu((Gallery != null && Gallery.Visible) || (Home != null && Home.Visible)
                                  || (CharaViewer != null && CharaViewer.Visible));

            // 交互输入
            if (!Headless) HandleInput(now);

            // HUD
            if (!Headless && Runner != null && Time.unscaledTime >= nextHud) { nextHud = Time.unscaledTime + 0.5f; UpdateHud(); }
            fpsFrames++;
            if (Time.unscaledTime - fpsWindowStart >= 1f)
            {
                fps = fpsFrames / Math.Max(0.001f, Time.unscaledTime - fpsWindowStart);
                fpsFrames = 0; fpsWindowStart = Time.unscaledTime;
            }
        }

        bool shotTaken;

        public void TakeShot(string dir, string tag)
        {
            if (Stage == null) return;
            var st = Stage.Capture(withPng: true);
            if (string.IsNullOrEmpty(dir)) dir = Path.GetTempPath();
            string p = Path.Combine(dir, $"shot_{ScriptId}_{tag}.png");
            File.WriteAllBytes(p, st.png);
            Log($"[shot] {p} painted={st.paintedPct:F1}% magenta={st.magenta} bbox=[{string.Join(",", st.bbox)}]");
        }

        // ================================================================ 交互

        void HandleInput(double now)
        {
            /* Android 返回键 = KeyCode.Escape：Unity 的约定是「本帧有脚本查询过 GetKeyDown(Escape)
             * 即视为已处理」，未查询的帧走默认 onBackPressed = Activity finish()（应用直接退出）。
             * 所以这里每帧无条件先查一次（消费掉），各分支再按语义使用 —— 否则首页/普通播放这种
             * 没有 Escape 查询分支的帧，真机按返回就会退出应用。 */
            bool escDown = Input.GetKeyDown(KeyCode.Escape);

            // SKIP 确认弹窗期间：真正冻结输入（点击/长按/键盘全部不透传），只留 Esc = 取消。
            if (Runner != null && Runner.Frozen)
            {
                if (escDown) Runner.CancelSkipConfirm();
                return;
            }
            // 预载窗口（点击预览图之后、进入 CG 之前）：loading 是全屏遮罩，
            // 期间不透传点击推进 / 快进 / 切剧本 / Esc，避免旧剧本误推进或并发预载。
            if (Loading != null && Loading.Visible) return;

            // 角色鉴赏 viewer 在前台：输入整体不透传；Esc（返回键）= 关闭回首页（PressBack 语义，
            // OnCloseRequested → Close + Home.Show）。
            if (CharaViewer != null && CharaViewer.Visible)
            {
                if (escDown) CharaViewer.PressBack();
                return;
            }

            // 首页在前台：输入整体不透传（点击推进/长按快进/快捷键全不吃）。
            // Esc（返回键）无操作（已消费，不退出程序）；设置子页打开时 Esc = 取消（回滚音量 snapshot）。
            if (Home != null && Home.Visible)
            {
                if (Home.SettingsVisible && escDown) Home.CancelSettings();
                return;
            }

            // 设置弹窗打开时：只允许 Esc 取消，点击推进/长按快进/其它键都不透传
            if (Settings != null && Settings.Visible)
            {
                if (escDown) Settings.Close(true);
                return;
            }
            if (Settings != null && Input.GetKeyDown(KeyCode.M)) { Settings.Toggle(); return; }

            // 图鉴打开时：只允许 Esc 关闭，其余输入（点击推进/长按快进/R/A/N/L/V/S）都不透传。
            // Android 返回键同此分支：无剧本在手（首页进图鉴/播放结束/跳过后）按返回 = 回首页。
            if (Gallery != null)
            {
                if (Gallery.Visible)
                {
                    if (escDown)
                    {
                        Gallery.Close();
                        // 无剧本在手（首页进图鉴/播放结束/跳过后）= 回首页；
                        // 播放中按 G 打开的图鉴 Esc 仍是原行为，直接关闭回播放。
                        if (Home != null && (Runner == null || Runner.scriptId == null)) Home.Show();
                    }
                    return;
                }
                if (Input.GetKeyDown(KeyCode.G)) { Gallery.Open(); return; }
            }

            // 已播放剧本面板（对白框 ≡）打开时：只留 Esc 关闭，推进/快进/其它键都不透传
            if (Runner != null && Runner.Dialog != null && Runner.Dialog.LogVisible)
            {
                if (escDown) Runner.Dialog.CloseLog();
                return;
            }

            // 黑边不属于画面（web 端点击绑在 cv 上，留边区域不推进）
            Vector2 pointer = Input.touchCount > 0
                ? (Vector2)Input.GetTouch(0).position : (Vector2)Input.mousePosition;
            if (Input.GetMouseButtonDown(0) && (Stage == null || Stage.InsideView(pointer)))
            {
                pressAt = now;
                pressOnUi = PointerOverUi();      // 按在对白框按钮/菜单键上 → 这次点击不算推进
                // 快进在途（如上一次长按的松手被前台面板吞掉）不启动下拉跟踪；
                // 快进结束后的下一次按下重新允许下拉。
                gestureTracking = !pressOnUi && !(Runner != null && Runner.fastForward);
                gestureBegun = false;
                gestureMoved = false;
                gestureStartY = gestureLastY = pointer.y;
            }
            /* 下拉隐藏对白框：真值 EventListener.onDragStart/onDragging
             * （UI_Avg @0x2172C78 / 0x2172C9C），事件挂在全屏 BtnNext 上，所以画面内
             * 任意位置（含剧本文本显示区域）下拉都有效。累计的是屏幕像素 deltaY，
             * 越过 -200 触发；10px 起手死区对应 EventSystem.pixelDragThreshold。 */
            // 已跟踪的手势在快进开启后停止喂数：长按快进期间手指的轻微下移
            // 不许累计进下拉，否则会误触"下拉隐藏对白框"。
            if (gestureTracking && !(Runner != null && Runner.fastForward) && Input.GetMouseButton(0))
            {
                float dy = pointer.y - gestureLastY;
                gestureLastY = pointer.y;
                if (!gestureBegun)
                {
                    if (Mathf.Abs(pointer.y - gestureStartY) >= DragStartThresholdPx)
                    {
                        gestureBegun = gestureMoved = true;
                        Runner?.Dialog?.BeginGestureDrag();
                        Runner?.Dialog?.GestureDrag(pointer.y - gestureStartY);
                    }
                }
                else if (Mathf.Abs(dy) > 0.001f)
                {
                    Runner?.Dialog?.GestureDrag(dy);
                }
            }
            if (Input.GetMouseButton(0) && pressAt >= 0 && !pressOnUi && now - pressAt >= CgRunner.FfHoldMs)
            {
                pressAt = -1;                       // 只触发一次
                Runner?.SetFastForward(true);
                // 快进触发这一拍顺手复位在途下拉手势。安全：松手时 if (Runner.fastForward)
                // 分支只结束快进、不看手势标志；下次按下重新起手（对白框侧 BeginGestureDrag
                // 也会把 dragDelta 清零，半途的微小累计不会漏进下一次手势）。
                gestureTracking = gestureBegun = gestureMoved = false;
            }
            if (Input.GetMouseButtonUp(0))
            {
                double held = pressAt >= 0 ? now - pressAt : double.MaxValue;
                bool fromUi = pressOnUi;
                bool dragged = gestureMoved;
                pressAt = -1; pressOnUi = false;
                gestureTracking = gestureBegun = gestureMoved = false;
                if (Runner == null) return;
                if (Runner.fastForward) { Runner.SetFastForward(false); return; }   // 松手只结束快进
                if (fromUi || dragged) return;                                      // 拖动不误触点击
                if (held < CgRunner.FfHoldMs)
                {
                    // NextStepClick @0x21714AC：隐藏态的第一次点击只把对白框补间展开，不推进剧情。
                    if (Runner.Dialog != null && Runner.Dialog.RestoreTalkByClick()) return;
                    Runner.Advance();                                                // 短按 = 正常推进
                }
            }

            if (Input.GetKeyDown(KeyCode.R) && Runner != null && Runner.scriptId != null)
                RequestScript(Runner.scriptId);
            if (Input.GetKeyDown(KeyCode.A)) Runner?.ToggleAuto();
            if (Input.GetKeyDown(KeyCode.J) && Runner != null) Runner.Dialog?.OpenLog();
            if (Input.GetKeyDown(KeyCode.X) && Runner != null) Runner.RequestSkipConfirm();   // 与 SKIP 键同款确认
            if (Input.GetKeyDown(KeyCode.N) && Runner != null) StartNextScript();
            if (Input.GetKeyDown(KeyCode.B) && Runner != null) StartRandomScript();
            if (Input.GetKeyDown(KeyCode.L) && Runner != null)
            {
                langIdx = (langIdx + 1) % Langs.Length;
                Runner.SetLang(Langs[langIdx]);
                Log($"[lang] {Langs[langIdx]}");
            }
            if (Input.GetKeyDown(KeyCode.V)) CycleAspect();
            if (Input.GetKeyDown(KeyCode.S)) TakeShot(Path.GetTempPath(), "manual");
            if (Input.GetKeyDown(KeyCode.H) && Runner != null) SetHudVisible(!ShowHud);
        }

        bool pressOnUi;

        // 下拉隐藏对白框（UI_Avg OnGestureDragStart / OnGestureDragging）
        const float DragStartThresholdPx = 10f;   // EventSystem 默认 pixelDragThreshold
        float gestureStartY, gestureLastY;
        bool gestureTracking, gestureBegun, gestureMoved;

        // uGUI 命中判定：GraphicRaycaster 只认 raycastTarget 的 Graphic，
        // 对白框底/文字/特效都是 false，所以只有三个按钮、菜单键、图鉴/设置会拦住推进。
        static bool PointerOverUi()
        {
            var es = EventSystem.current;
            if (es == null) return false;
            try
            {
                if (Input.touchCount > 0) return es.IsPointerOverGameObject(Input.GetTouch(0).fingerId);
                return es.IsPointerOverGameObject();
            }
            catch { return false; }
        }

        /// <summary>
        /// SKIP 键：整段终止剧本（含卸载页面/角色/粒子实例与停声），回到 CG 图鉴。
        /// 与"快进"不同 —— 快进是把剧本跑完，跳过是不再跑。
        /// </summary>
        public void SkipScript()
        {
            if (Runner == null || Headless) return;
            // 确认后的落点：AbortScript 登记 skipped 终态；消费后统一清场回图鉴。
            Runner.AbortScript();
            Runner.TryConsumeScriptEnd(out var kind);
            HandleScriptEnd(kind ?? "skipped");
        }

        // ================================================================ F3/F4 播放档位

        /* F3：应用目标帧率档位（30/60/120，120 是游戏原本没有的档位，理论上由
         * targetFrameRate 实现）。为什么必须显式关 vsync：Android 默认
         * QualitySettings.vSyncCount=1 时 Application.targetFrameRate 会被垂直同步
         * 屏蔽（引擎口径：vsync 开启时 targetFrameRate 不生效），三档要各自生效
         * 就必须先 vSyncCount=0 再设目标帧率。
         * 真机验证手段：本日志的 screenRefresh 是屏幕物理刷新率，与 HUD 的 fps 读数
         * （H 键）对照即可确认 120 档在当前设备上是否真的达成 —— 屏幕只有 60Hz 时
         * targetFrameRate=120 实际只会跑到 60。无头批跑不应用（对账基线不受影响）。
         * 持久化键 CgHomeUi.PrefFps（tkfm.cg.player.v1.fps，默认 60）。 */
        public void SetTargetFps(int fps)
        {
            int v = CgHomeUi.SnapFps(fps);
            if (!Headless)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = v;
                // RefreshRate 不是 IFormattable，直接 {…:F1} 会在合成日志时抛 FormatException，
                // 手动换算成小数 Hz。
                var rr = Screen.currentResolution.refreshRateRatio;
                Log($"[fps] target={v} screenRefresh={(rr.numerator / (double)rr.denominator):F1}Hz");
            }
            PlayerPrefs.SetInt(CgHomeUi.PrefFps, v);
            PlayerPrefs.Save();
        }

        /* F4：自动播放时点击是否仍推进剧本。立即写 Runner（Runner 未建时只持久化，
         * Start 里 Runner 创建后会再读一次键）；Home 的开关回调直接接本方法。
         * 持久化键 CgHomeUi.PrefClickAdv（tkfm.cg.player.v1.clickAdv，1=是[默认]/0=否），
         * 与音量键 tkfm.cg.settings.v1.* 分开。 */
        public void SetClickAdvancesInAuto(bool on)
        {
            if (Runner != null) Runner.ClickAdvancesInAuto = on;
            PlayerPrefs.SetInt(CgHomeUi.PrefClickAdv, on ? 1 : 0);
            PlayerPrefs.Save();
            Log($"[clickAdv] 自动时点击推进 = {(on ? "ON" : "OFF")}");
        }

        /* F5：开启后每次「选好剧本起播」自动进入 auto 推进。默认 OFF（CgHomeUi.DefaultAutoPlay=0）。
         * 生效时机 = 下一次选剧本起播（一次性 pending：RequestScript / CgGallery.Play 置
         * Runner.PendingAutoStart，StartScript 消费一次），不打断当前正在播的剧本；
         * 用户的 A 键手动切换仍然即时生效。持久化键 CgHomeUi.PrefAutoPlay
         *（tkfm.cg.player.v1.autoPlay，1=开/0=关）。 */
        public void SetAutoPlayOnStart(bool on)
        {
            AutoPlayOnStart = on;
            PlayerPrefs.SetInt(CgHomeUi.PrefAutoPlay, on ? 1 : 0);
            PlayerPrefs.Save();
            Log($"[autoPlay] 起播自动进入 auto = {(on ? "ON" : "OFF")}（下一次选剧本起播生效）");
        }

        /* F1：播放终态（natural / fade-do-stop / skipped / load-failed / jump-failed /
         * change-avg-invalid / error）的一次性收尾。由 Update 在 Execute 调用栈外消费
         * TryConsumeScriptEnd 后进入，或由 SkipScript（确认跳过 / UI 线程）直接进入。
         * 失败态不伪装成成功：日志与 Finished 都按实际 kind 记录，只是仍然回图鉴。 */
        void HandleScriptEnd(string kind)
        {
            bool failed = kind == "load-failed" || kind == "jump-failed"
                       || kind == "change-avg-invalid" || kind == "change-avg-error"
                       || kind == "error";
            string sid = Runner != null ? Runner.scriptId : null;
            if (Runner?.Dialog != null)
            {
                Runner.Dialog.CloseLog();
                Runner.Dialog.HideSkipConfirm();
            }
            Log($"[end] savg{sid} kind={kind}{(failed ? "（播放失败，仍返回图鉴）" : "")}");
            if (failed) Debug.LogWarning($"[TKFM] [end] savg{sid} 播放失败 kind={kind}");
            Runner?.ReleaseForGallery();      // 停声/释放页面与隐藏页/清 PNG 缓存（AssetBundle 缓存保留）
            ScriptId = null;
            AudioListener.pause = false;
            Finished = false;
            if (Gallery != null) Gallery.Open();
        }

        /* B1：HUD 的唯一外部显隐入口（H 键 / 场景默认值同步）。隐藏时同时清空文字，
         * 避免"字段 false 但上次内容还挂在 Canvas 上"。 */
        public void SetHudVisible(bool v)
        {
            ShowHud = v;
            if (Runner == null) return;
            Runner.SetHudVisible(v);
            if (v) UpdateHud();
        }

        // 默认关闭：HUD 是开发期调试叠层（savg 进度 / 相机 / fps / err），正式使用时会挡住画面。
        // 需要排查时按 H 可临时打开。
        public bool ShowHud = false;

        public void StartNextScript()
        {
            var ids = Data?.AllScriptIds();
            if (ids == null || ids.Count == 0 || Runner == null) return;
            int idx = ids.IndexOf(Runner.scriptId);
            idx = (idx + 1) % ids.Count;
            Log($"[picker] -> savg{ids[idx]}（{idx + 1}/{ids.Count}）");
            RequestScript(ids[idx]);
        }

        // 目视抽检用：全量剧本里盲跳一个（避开当前这个）
        public void StartRandomScript()
        {
            var ids = Data?.AllScriptIds();
            if (ids == null || ids.Count == 0 || Runner == null) return;
            int idx = UnityEngine.Random.Range(0, ids.Count);
            if (ids.Count > 1 && ids[idx] == Runner.scriptId) idx = (idx + 1) % ids.Count;
            Log($"[picker] 随机 -> savg{ids[idx]}（{idx + 1}/{ids.Count}）");
            RequestScript(ids[idx]);
        }

        void CycleAspect()
        {
            aspectIdx = (aspectIdx + 1) % CgStage.Aspects.Length;
            Runner?.SetAspect(CgStage.Aspects[aspectIdx].key);
        }

        void UpdateHud()
        {
            if (Runner == null) return;
            // 同步显隐（含场景默认关闭/字段外部修改）；隐藏时 Runner 会清空文字并禁用对象。
            Runner.SetHudVisible(ShowHud);
            if (!ShowHud) return;
            var cam = CamFx.st;
            Runner.SetHud(
                $"tkfm cg player (unity)\n" +
                $"savg{Runner.scriptId} pc={Runner.pc}/{Runner.cmds.Count} page={Stage.Page?.Meta.key} anim={Stage.Page?.CurrentAnimation()}\n" +
                $"cam=({cam.x:F1},{cam.y:F1},z{cam.z:F1} rot{cam.rot:F1} fov{cam.fov:F0} {(CamFx.active ? "cam" : "contain")}) ff={Runner.fastForward} auto={Runner.autoMode}\n" +
                $"fps={fps:F0} err={lastErrCount}");
        }

        int lastErrCount;

        void OnEnable() { Application.logMessageReceived += OnLog; }

        void OnDisable()
        {
            Application.logMessageReceived -= OnLog;
            // 快进 = Time.timeScale（真值同款），而 timeScale 是全局状态、不随域重载复位；
            // 长按中直接停 Play 会把编辑器留在 10×，下一次进 Play 一切自走。
            if (Runner != null) Runner.SetFastForward(false);
            Time.timeScale = 1f;
        }

        void OnLog(string cond, string trace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            {
                lastErrCount++;
                if (Headless) Log($"[ERROR] {cond}");
            }
        }
    }
}
