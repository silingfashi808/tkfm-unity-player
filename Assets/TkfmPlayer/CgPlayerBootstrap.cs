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
        public CgMemoriesUi Memories { get; private set; }   // 回忆板块（2026-12-03）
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

        // ================================================================ 首页退出确认（任务3，2026-11-15）
        // 复用 CgConfirmPopup（与 CG 播放 SKIP 确认弹窗同一个类）：Runner.Dialog 懒建，首页阶段
        // 为 null，所以首页独立建一个「是否退出播放器」实例。挂在无 Canvas 祖先的普通宿主下 →
        // 弹窗自成根 ScreenSpaceOverlay 画布，sortingOrder=1300 盖住首页 1100 / 设置弹窗 1200
        //（加载 2000 / 致命错误 9999 仍在上；根画布口径避免嵌套 Canvas 层级的歧义）。
        public const int ExitConfirmSortingOrder = 1300;
        CgConfirmPopup exitConfirm;
        GameObject exitConfirmHost;
        public bool ExitConfirmVisible => exitConfirm != null && exitConfirm.Visible;
        public CgConfirmPopup ExitConfirmForTest => exitConfirm;

        // 编辑态不真退出：QuitApp 在 UNITY_EDITOR 下只置此标志 + 日志，绝不 Application.Quit
        //（那会杀掉冒烟所在的 Unity 进程）。冒烟每个用例前重置、断言「确定 → true」。
        public static bool QuitRequestedForTest;
        // 可注入退出回调（冒烟拦截用；null 时走真实/编辑态分支）。
        public Action OnQuitRequested;

        // 前台分支落点记录（edit-mode 冒烟断言用）：StepForegroundForTest 驱动的是与真机 HandleInput
        // 完全同一段 HandleForegroundInput 逻辑（分支顺序不漂移），记录本帧命中哪个前台分支、
        // 以及输入是否被前台整体吞掉（true = 不透传到点击/推进/快捷键）。
        public string LastInputBranchForTest { get; private set; }
        public bool LastInputSwallowedForTest { get; private set; }

        Font font;
        float nextHud;
        float fpsWindowStart; int fpsFrames; float fps;
        // 【性能实测 2026-11-26】帧率/长帧埋点：只在真机（非无头）跑，每 2s 一条 [perf]，
        // 单帧 >100ms 立即打 [perf] spike —— 用来定位"首个动作/首帧上屏"的卡顿尖峰。
        float perfLogAt; int perfLongFrames; float perfMaxFrameMs; float perfSpikeAt;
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

            /* 【2026-12-06 任务 B1】启动期种子同步：只升级 APK、不重新导入时，数据根里的
             * UI/回忆素材仍是旧版（种子原本只在导入管线里落地）。放在这里 = 数据根已由
             * LoadManifest 确定、任何 UI 都还没建；按 APK 身份戳幂等补写，异常只告警不阻塞。
             * Editor 默认跳过（PC 数据根不是设备数据根），冒烟用 TKFM_SEED_SYNC=1 /
             * CgSeedSync.ForceForTest 强制。 */
            CgSeedSync.SyncOnBoot(Data, Log);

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
                SetNoAutoInTextlessCg(PlayerPrefs.GetInt(CgHomeUi.PrefNoAutoTextlessCg,
                    CgHomeUi.DefaultNoAutoTextlessCg) != 0);

                /* 调试模式（设置页胶囊，2026-11-29）：默认 OFF。兼容老用法 —— 若从未在设置里
                 * 动过（无持久化键）但 persistentDataPath 里存在 debug.cfg，则视为调试开启，
                 * 保证既有「cfg 驱动自动化」流程不被这个开关破坏。用户一旦点过胶囊就以键为准。 */
                bool debugPrefMissing = !PlayerPrefs.HasKey(CgHomeUi.PrefDebug);
                bool cfgPresent = File.Exists(Path.Combine(Application.persistentDataPath, "debug.cfg"));
                bool debugOn = debugPrefMissing ? cfgPresent
                                                : PlayerPrefs.GetInt(CgHomeUi.PrefDebug, 0) != 0;
                SetDebugMode(debugOn);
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
                // 【2026-12-06 任务 C】图鉴左上返回键与 Esc 走同一条「关闭→回首页」路径。
                Gallery.OnBackRequested = CloseGalleryToHome;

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
                    Home.OnNoAutoTextlessCgChanged = SetNoAutoInTextlessCg;   // 无文本 CG 展示门不自动播放（即时+持久化）
                    Home.OnDebugChanged = SetDebugMode;                   // 调试模式：HUD + 调试加速总开关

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

                    // 回忆板块：首页 ↔ memories 双向切换；详情页 Esc 由 HandleForegroundInput 转发。
                    Memories = CgMemoriesUi.Create(this, Data, font);
                    Home.OnOpenMemories = () =>
                    {
                        Home.Hide();
                        Memories.Open();
                    };
                    Memories.OnCloseRequested = () =>
                    {
                        Memories.Close();
                        Home.Show();
                    };
                    Memories.OnPlayRequested = PlayStoryPlaylist;
                    Home.Show();

                    // 首页「是否退出播放器」确认弹窗（任务3）：与 SKIP 确认复用同一个 CgConfirmPopup 类。
                    // 只在有首页时建（OpenGalleryOnStart=false 的直接看片路径不弹）。
                    BuildExitConfirm();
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
        // ================================================================ 回忆板块播放队列
        /* 回忆的一段剧情可能由 2 个 savg 组成（Stage_C 的 avgB/avgA；活动 sub 的 avgSID/avgEID）。
         * 队列由本类持有：一段 natural/fade-do-stop 结束后先 PlayNextStory，空了才回回忆页；
         * 跳过 = 清队列后 HandleScriptEnd 走 returnToMemories 分支回回忆页。 */
        readonly List<string> storyQueue = new List<string>();
        bool returnToMemories;

        public void PlayStoryPlaylist(List<string> scripts)
        {
            if (scripts == null || scripts.Count == 0) return;
            storyQueue.Clear();
            storyQueue.AddRange(scripts);
            returnToMemories = true;
            if (Memories != null) Memories.Close();
            PlayNextStory();
        }

        void PlayNextStory()
        {
            if (storyQueue.Count == 0) return;
            string sid = storyQueue[0];
            storyQueue.RemoveAt(0);
            Log($"[memories] play savg{sid}（剩余 {storyQueue.Count}）");
            if (Gallery != null) Gallery.PlayScript(sid);
            else Runner.StartScript(sid, true);
        }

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
                // 1) 选择页：原始数据包 zip / 文件夹（playerdata 或游戏原始数据目录 files/data）
                yield return AndroidImportUi.WaitForPick(Log);
                if (AndroidImportUi.LastCancelled) continue;   // 没有数据就启动不了，回选择页

                if (AndroidImportUi.LastChoice == "primary")
                {
                    // 2a) 数据包 zip：复用设置页那条 import/update 流程。空数据根时它会走
                    //     bootstrap 分支（新建目录 → L1 全落地 → 设备端管线生成 → 结果页），
                    //     continueBoot 让结果页说"正在继续启动"，返回后本次启动直接往下走。
                    yield return CgUpdateImportFlow.Run(Data, Log, null, skipIntro: true, continueBoot: true);
                    if (DataRootReady())
                    {
                        AndroidDataImporter.SetError(null);
                        AndroidImportUi.Hide();
                        yield break;
                    }
                    AndroidDataImporter.SetError(null);
                    // 失败原因已经在流程的结果页给过，这里只回到选择页让用户重选。
                    continue;
                }

                // 2b) 文件夹：系统选择器选目录 → Java 侧 ContentResolver 复制到内部私有目录。
                // 【2026-12-03】Java 按内容分流：含 manifest.json = playerdata（旧行为，
                // 直接可用）；否则含 *.bundle = 游戏原始数据（rawdata），交给 CgUpdateImportFlow
                // 的目录源入口跑 L1 落地 + 设备端管线，完成后 DataRootReady() 才继续启动。
                AndroidDataImporter.StartSystemPicker();
                if (!string.IsNullOrEmpty(AndroidDataImporter.Error)) yield break;
                AndroidImportUi.SetBusy(true);      // 复制目录期间按钮无效（2026-12-01）
                yield return AndroidDataImporter.WaitForResult(Log, AndroidImportUi.SetStatus);
                AndroidImportUi.SetBusy(false);

                if (AndroidDataImporter.LastState == "done")
                {
                    if (AndroidDataImporter.LastKind == "raw")
                    {
                        yield return CgUpdateImportFlow.RunFolder(
                            AndroidDataImporter.StagedRawDir, Log, null, continueBoot: true);
                        if (DataRootReady())
                        {
                            AndroidDataImporter.SetError(null);
                            AndroidImportUi.Hide();
                            yield break;
                        }
                        AndroidDataImporter.SetError(null);
                        continue;   // 失败原因结果页已给过，回选择页让用户重选
                    }
                    AndroidImportUi.Hide(); yield break;   // playerdata：旧行为
                }
                if (AndroidDataImporter.LastState == "error") yield break;

                // 用户取消选择：回到选择页重来，不锁死。
                AndroidImportUi.SetStatus("未选择文件夹，可重新选择。");
            }
        }

        /// <summary>设备上是否已有可读的数据根（内部 playerdata + manifest.json）。</summary>
        static bool DataRootReady()
        {
            try { CgData.ResolveDataRoot(); return true; }
            catch { return false; }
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

        // ================================================================ 首页退出确认（任务3）
        // 素材口径：与 SKIP 弹窗同款 LoadSpriteRaw（CgConfirmPopup.CreateFromUiRoot 内部），
        // 从 data.webPublic/ui 优先、data.dataRoot/ui 兜底加载原版 ui_bak_white/panel/btn_cancel/apply.png。
        // 弹窗挂在一个普通 GameObject（无 Canvas 祖先）下 → CgConfirmPopup 自成根 Overlay 画布；
        // sortingOrder=1300 盖住首页 1100 与设置弹窗 1200。
        void BuildExitConfirm()
        {
            string uiRoot = null;
            foreach (var r in new[] { Data != null ? Data.webPublic : null, Data != null ? Data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var p = Path.Combine(r, "ui");
                if (Directory.Exists(p)) { uiRoot = p; break; }
            }
            // font 在 edit-mode 冒烟里可能还没经 Start() 赋值（SetupExitConfirmForTest 未传时）→ 兜底。
            var f = font != null ? font : LoadUiFont();
            // 宿主挂在本 Bootstrap 下：Play 模式随场景卸载，edit-mode 冒烟 DestroyImmediate(bootGo)
            // 时整棵子树一并销毁（否则弹窗画布会残留在编辑器场景里污染后续冒烟）。
            exitConfirmHost = new GameObject("CgExitConfirmHost");
            exitConfirmHost.transform.SetParent(transform, false);
            // 与 SKIP 不同：首页退出弹窗没有 CgRunner 的 HideSkipConfirm 回调链，隐藏必须由
            // 自身回调负责。确定 = 先隐藏再 QuitApp（真机随即退出；编辑态不退出也不会把弹窗
            // 留在场景里）；取消 = 隐藏、不退出。CgConfirmPopup.Confirm/Cancel 绝不自行 Hide
            //（SKIP 那边由 CgRunner 负责），所以这里两个回调都显式 Hide。
            exitConfirm = CgConfirmPopup.CreateFromUiRoot(exitConfirmHost.transform, f, uiRoot,
                CgConfirmPopup.ExitBody, "取消", "确定",
                () => { exitConfirm.Hide(); QuitApp(); },
                () => exitConfirm.Hide(), ExitConfirmSortingOrder);
        }

        /// <summary>
        /// 退出 app 的唯一落点（首页退出弹窗「确定」）。编辑态绝不真退出：
        /// UNITY_EDITOR 下只置静态标志 QuitRequestedForTest + 日志，冒烟据此断言；真机才 Application.Quit()。
        /// 工程里已有的 CgPlayDriver.cs:53 / CgFpsDriver.cs:122 也是 Application.Quit()，但那些不在
        /// 冒烟路径上 —— 本路径必须带编辑态守卫，否则 batchmode 冒烟会把编辑器一起退掉。
        /// </summary>
        public void QuitApp()
        {
            QuitRequestedForTest = true;
            if (OnQuitRequested != null) OnQuitRequested();   // 冒烟/外部注入的额外拦截点
#if UNITY_EDITOR
            Debug.Log("[TKFM] [home] 退出播放器（编辑态：仅置 QuitRequestedForTest，不真退出）");
#else
            Debug.Log("[TKFM] [home] 退出播放器");
            Application.Quit();
#endif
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
                Stage.Page?.UpdateSlotAlphas(now);   // op25 软切 0.3s alpha 补间（游戏真值 FadeAlpha 0.3f）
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
                                  || (CharaViewer != null && CharaViewer.Visible)
                                  || (Memories != null && Memories.Visible));

            // 交互输入
            if (!Headless) HandleInput(now);

            // HUD
            if (!Headless && Runner != null && Time.unscaledTime >= nextHud) { nextHud = Time.unscaledTime + 0.5f; UpdateHud(); }
            fpsFrames++;
            float frameMs = Time.unscaledDeltaTime * 1000f;
            if (!Headless && !frozen)
            {
                if (frameMs > 33.34f) { perfLongFrames++; if (frameMs > perfMaxFrameMs) perfMaxFrameMs = frameMs; }
                // 尖峰日志限流：卡顿时本身就慢，再逐条 Debug.Log（Android 同步写 logcat）会雪上加霜；
                // 2s 内最多一条，连续卡顿只在最后一条里体现（max 字段仍记录真实峰值）。
                if (frameMs > 100f && Time.unscaledTime - perfSpikeAt >= 2f)
                {
                    perfSpikeAt = Time.unscaledTime;
                    /* 带上 GC 计数：op23（首个动作）实测单帧 873ms，但 PlayAct 在同名循环下
                     * 连 SetAnimation 都跳过、ShowPage 只花 23ms —— 可疑的是托管堆 GC。
                     * g0/g1 在这一帧跳变即可确认。 */
                    Log($"[perf] spike {frameMs:F0}ms frame={Time.frameCount} pc={Runner?.pc} "
                        + $"page={Stage?.Page?.Meta?.key} gc={System.GC.CollectionCount(0)}/{System.GC.CollectionCount(1)} "
                        + $"mem={System.GC.GetTotalMemory(false) / (1024 * 1024)}MB");
                }
                if (Time.unscaledTime - perfLogAt >= 2f)
                {
                    perfLogAt = Time.unscaledTime;
                    var rr = Screen.currentResolution.refreshRateRatio;
                    Log($"[perf] fps={fps:F1} target={Application.targetFrameRate} " +
                        $"refresh={(rr.numerator / (double)rr.denominator):F1}Hz long33={perfLongFrames} max={perfMaxFrameMs:F0}ms "
                        + $"gc={System.GC.CollectionCount(0)}/{System.GC.CollectionCount(1)} "
                        + $"mem={System.GC.GetTotalMemory(false) / (1024 * 1024)}MB");
                    perfLongFrames = 0; perfMaxFrameMs = 0f;
                }
            }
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

        /* 前台面板/弹窗的 Esc 与优先级判定（任务3，2026-11-15）。
         * 【跨任务交互坑】分支顺序逐字对齐旧 HandleInput，但退出确认弹窗的 Esc 必须排在
         * Runner.Frozen 与 Loading.Visible 两处 early-return 之前 —— 任务4 的 scope loading 可能让
         * Loading.Visible 为真，若退出弹窗打开期间它被前置吞掉 Esc，弹窗就关不掉。
         *   return true  = 本帧输入被前台吞掉（整体不透传）
         *   return false = 无前台，继续走后面的点击/手势/快进/快捷键
         * LastInputBranchForTest 记录命中的分支，供 edit-mode 冒烟断言（生产环境无副作用）。*/
        /// <summary>关闭 CG 图鉴：无剧本在手（首页进图鉴/播放结束/跳过后）回首页；
        /// 播放中打开的图鉴保持原行为（关闭后回播放）。Esc 与左上返回键共用。</summary>
        void CloseGalleryToHome()
        {
            if (Gallery == null || !Gallery.Visible) return;
            Gallery.Close();
            if (Home != null && (Runner == null || Runner.scriptId == null)) Home.Show();
        }

        bool HandleForegroundInput(bool escDown, bool loadingVisible, bool mDown, bool gDown)
        {
            LastInputBranchForTest = "";

            /* ⓪ 导入/更新覆盖层（sortingOrder=10000）在前台：输入整体吞掉，尤其 Android
             * 返回键（=Esc）不能漏到下面的首页分支 —— 否则工作线程忙时按返回会把设置子页
             * 关掉（CancelSettings）或弹「是否退出播放器」，流程看起来像卡住/被中断。
             * Esc 的语义由覆盖层自己处理（WaitForChoice/WaitForIntro 循环里各自查询；
             * GetKeyDown 同一帧可被多处读到，不影响取消动作）。【2026-12-06】*/
            if (AndroidImportUi.Visible)
            {
                LastInputBranchForTest = "import-overlay";
                return true;
            }

            // ① 首页退出确认弹窗打开：整体吞输入，只留 Esc = 取消（不退出）。
            //    必须排在最前面：优先于 SKIP 冻结、优先于 Loading.Visible、优先于首页的其它分支。
            if (exitConfirm != null && exitConfirm.Visible)
            {
                if (escDown) exitConfirm.Cancel();   // onCancel → exitConfirm.Hide()
                LastInputBranchForTest = "exit-confirm";
                return true;
            }

            // ② SKIP 确认弹窗期间：真正冻结输入（点击/长按/键盘全部不透传），只留 Esc = 取消。
            if (Runner != null && Runner.Frozen)
            {
                if (escDown) Runner.CancelSkipConfirm();
                LastInputBranchForTest = "skip-frozen";
                return true;
            }
            // ③ 预载窗口（点击预览图之后、进入 CG 之前）：loading 是全屏遮罩，
            //    期间不透传点击推进 / 快进 / 切剧本 / Esc，避免旧剧本误推进或并发预载。
            if (loadingVisible) { LastInputBranchForTest = "loading"; return true; }

            // ③b 回忆板块在前台：输入整体不透传；Esc = 详情→列表→关闭回首页。
            if (Memories != null && Memories.Visible)
            {
                if (escDown) Memories.PressBack();
                LastInputBranchForTest = "memories";
                return true;
            }

            // ④ 角色鉴赏 viewer 在前台：输入整体不透传；Esc = 关闭回首页。
            if (CharaViewer != null && CharaViewer.Visible)
            {
                if (escDown) CharaViewer.PressBack();
                LastInputBranchForTest = "chara-viewer";
                return true;
            }

            // ⑤ 首页在前台：输入整体不透传。纯首页按 Esc → 弹「是否退出播放器」；
            //    设置子页打开时 Esc 仍是 CancelSettings（回滚音量 snapshot），不弹退出确认。
            if (Home != null && Home.Visible)
            {
                if (Home.SettingsVisible)
                {
                    if (escDown) Home.CancelSettings();
                    LastInputBranchForTest = "home-settings";
                }
                else if (escDown)
                {
                    if (exitConfirm != null) exitConfirm.Show();
                    LastInputBranchForTest = "home-exit-confirm-open";
                }
                else LastInputBranchForTest = "home";
                return true;
            }

            // ⑥ 设置弹窗打开时：只允许 Esc 取消，点击推进/长按快进/其它键都不透传
            if (Settings != null && Settings.Visible)
            {
                if (escDown) Settings.Close(true);
                LastInputBranchForTest = "settings";
                return true;
            }
            if (mDown && Settings != null) { Settings.Toggle(); LastInputBranchForTest = "settings-toggle"; return true; }

            // ⑦ 图鉴打开时：只允许 Esc 关闭，其余输入都不透传。
            if (Gallery != null)
            {
                if (Gallery.Visible)
                {
                    if (escDown)
                    {
                        // 【2026-12-06 任务 C】Esc 与图鉴左上返回键共用本方法（行为逐字不变）。
                        CloseGalleryToHome();
                    }
                    LastInputBranchForTest = "gallery";
                    return true;
                }
                if (gDown) { Gallery.Open(); LastInputBranchForTest = "gallery-open"; return true; }
            }

            // ⑧ 已播放剧本面板（对白框 ≡）打开时：只留 Esc 关闭，推进/快进/其它键都不透传
            if (Runner != null && Runner.Dialog != null && Runner.Dialog.LogVisible)
            {
                if (escDown) Runner.Dialog.CloseLog();
                LastInputBranchForTest = "log";
                return true;
            }

            return false;   // 无前台 → 交给 HandleInput 后半段的点击/手势/快捷键
        }

        /* edit-mode 冒烟输入注入（无 PlayerLoop / 无真实按键）：直接驱动与真机完全同一段
         * HandleForegroundInput，参数显式给出 escDown / loadingVisible，不触碰真 Input/InputSystem。
         * 返回本帧命中分支名（= LastInputBranchForTest）。生产环境不调用。*/
        public string StepForegroundForTest(bool escDown, bool loadingVisible,
                                             bool mDown = false, bool gDown = false)
        {
            LastInputSwallowedForTest = HandleForegroundInput(escDown, loadingVisible, mDown, gDown);
            return LastInputBranchForTest;
        }

        /* 【仅 edit-mode 冒烟】就地装配首页 + 退出确认弹窗，不跑 Start()（无头会话/协程都不需要）。
         * 走与生产 BuildExitConfirm 同一个方法，只是把 Home 与 font/Data 补齐到可断言的最小集。
         * 无 Home（Headless / OpenGalleryOnStart=false）时也可只建弹窗用于「安全 no-op」断言。*/
        public void SetupExitConfirmForTest(CgHomeUi home, Font f)
        {
            if (f != null) font = f;
            Home = home;
            if (exitConfirm == null) BuildExitConfirm();
        }

        /// <summary>【仅 edit-mode 冒烟】注入图鉴/首页，并按生产同一路径接返回键
        /// （Gallery.OnBackRequested = CloseGalleryToHome，与 Esc 分支共用）。</summary>
        public void SetupGalleryCloseForTest(CgGallery gallery, CgHomeUi home, CgRunner runner = null)
        {
            Gallery = gallery;
            Home = home;
            if (runner != null) Runner = runner;
            if (Gallery != null) Gallery.OnBackRequested = CloseGalleryToHome;
        }

        void HandleInput(double now)
        {
            /* Android 返回键 = KeyCode.Escape：Unity 的约定是「本帧有脚本查询过 GetKeyDown(Escape)
             * 即视为已处理」，未查询的帧走默认 onBackPressed = Activity finish()（应用直接退出）。
             * 所以这里每帧无条件先查一次（消费掉），各分支再按语义使用 —— 否则首页/普通播放这种
             * 没有 Escape 查询分支的帧，真机按返回就会退出应用。 */
            bool escDown = Input.GetKeyDown(KeyCode.Escape);

            // 前台面板/弹窗的 Esc 与优先级判定（抽成独立方法，真机与 edit-mode 冒烟共用同一段逻辑）：
            // 一旦有前台吞掉本帧输入就整体 return，后面的点击/手势/快进/快捷键一律不透传。
            bool mDown = Settings != null && Input.GetKeyDown(KeyCode.M);
            bool gDown = Gallery != null && Input.GetKeyDown(KeyCode.G);
            if (HandleForegroundInput(escDown, Loading != null && Loading.Visible, mDown, gDown)) return;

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
                Log($"[lang] {Langs[langIdx]}（实际 {Data.Lang}）");   // P3 单语言包上切缺失语言会 no-op，日志别撒谎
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
            storyQueue.Clear();                 // 跳过 = 整段剧情结束，不再续播后续剧本
            /* R9（2026-12-05）：DoSkipClick @0x217165C 尾部 b 0x216CE94 = FadeDoStop ——
             * SKIP 也要先 1 s 黑场淡出再终止（终态 kind 保持 "skipped"）。
             * 淡出期间按真值 mIsLock=true（点击/auto 不推进），结束后再 AbortScript 清场。 */
            StartCoroutine(SkipFadeCo());
        }

        bool skipFadeRunning;

        IEnumerator SkipFadeCo()
        {
            if (skipFadeRunning) yield break;
            if (Runner == null) yield break;
            skipFadeRunning = true;
            var r = Runner;
            int token = r.RunToken;             // 淡出期间若外部 StartScript/换剧本，旧协程不得再 Abort 新播放
            r.BeginSkipFade();
            var fade = r.FadeTask;
            while (fade != null && !fade.IsCompleted) yield return null;
            skipFadeRunning = false;
            if (Runner != r || r.RunToken != token) yield break;
            r.AbortScript();
            r.TryConsumeScriptEnd(out var kind);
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
                double hz = rr.numerator / (double)rr.denominator;
                /* 【2026-11-26 实测教训】120 档能不能达成，第一道门槛不是引擎也不是 GPU，
                 * 而是系统「设置 → 显示 → 屏幕刷新率」。该开关为 60 时 targetFrameRate=120
                 * 只会跑到 60，且应用侧完全无感（Android 不会为此报错）。
                 * 这里显式把不匹配喊出来，省得下次再花一晚上排查。 */
                string hint = v > hz + 1
                    ? $"  ⚠ 系统刷新率低于目标档位：需在「设置→显示→屏幕刷新率」选 {v}Hz（改完可能要重启应用），否则 {v} 档不可能达成"
                    : "";
                Log($"[fps] target={v} screenRefresh={hz:F1}Hz{hint}");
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

        /* 无文本 CG 展示环节不自动播放（首页「CG展示不自动播放」胶囊开关）：
         * 默认 ON（CgHomeUi.DefaultNoAutoTextlessCg=1）。立即写 Runner.NoAutoInTextlessCg
         * （Runner 未建时只持久化，Start 建好 Runner 后按同一键再读一次）；Runner 的判定在
         * op16 args[7]<1 / op65534 两个无文本推进门（WaitForAdvance textlessCgGate），
         * 自动播放进行到那里时不建 autoTimerAt、等点击；快进不受影响。
         * 持久化键 CgHomeUi.PrefNoAutoTextlessCg（tkfm.cg.player.v1.noAutoTextlessCg，1=ON/0=OFF）。 */
        public void SetNoAutoInTextlessCg(bool on)
        {
            if (Runner != null) Runner.NoAutoInTextlessCg = on;
            PlayerPrefs.SetInt(CgHomeUi.PrefNoAutoTextlessCg, on ? 1 : 0);
            PlayerPrefs.Save();
            Log($"[autoPlay] 无文本CG展示不自动播放 = {(on ? "ON" : "OFF")}");
        }

        /* 调试模式（2026-11-29，设置页「调试模式」胶囊开关 / 首页 Home.OnDebugChanged 落点）：
         * 打开 = HUD 叠层自动显示 + 四项加速（noaudio/zerowait/fastforward/autoclick，按 debug.cfg
         * 基线）生效；关闭 = HUD 强制隐藏 + 加速全关。实际 Unity 侧副作用落在 CgDebugDriver
         * （驱动恒挂载，CgDebugRuntime.Driver 句柄直连；驱动尚未 Start 时它会在 Start 里自应用）。
         * 持久化键 CgHomeUi.PrefDebug（tkfm.cg.player.v1.debug，1=开/0=关[默认]）。 */
        public void SetDebugMode(bool on)
        {
            if (CgDebugRuntime.Driver != null) CgDebugRuntime.Driver.ApplyDebugMode(on);
            else CgDebugTweaks.ApplyDebugMode(on);   // 兜底：驱动未挂载时至少把纯数据态设好
            PlayerPrefs.SetInt(CgHomeUi.PrefDebug, on ? 1 : 0);
            PlayerPrefs.Save();
            Log($"[debug] 调试模式 = {(on ? "ON" : "OFF")} : {CgDebugTweaks.Describe()}");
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
            /* 回忆板块的多段播放：一段播完先接下一段；队列空才回回忆页。
             * 跳过（SkipScript）会清空队列 → 直接回回忆页；图鉴入口不受影响。 */
            if (returnToMemories)
            {
                if (storyQueue.Count > 0) { PlayNextStory(); return; }
                returnToMemories = false;
                if (Memories != null) { Memories.Open(reset: false); return; }
            }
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
