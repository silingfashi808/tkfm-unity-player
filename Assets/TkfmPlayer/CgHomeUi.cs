// 首页（CgHomeUi）+ 内嵌设置子页（2026-11-14 新增）。
//
// 定位：播放器的起始界面。CgPlayerBootstrap 在 OpenGalleryOnStart=true 时以首页开场
//（不再自动开图鉴）；=false（编辑器菜单「播放指定剧本」直接看片）时不建本组件。
// 三个入口：
//   CG鉴赏   → 触发 OnOpenGallery（Bootstrap 注入：Home.Hide + Gallery.Open + 菜单键联动照旧）
//   设置     → 打开同一画布内的设置子页：4 条音轨（主音量/BGM/音效/角色声 =
//              CgAudioSys track 0..3 的 master/bgm/se/voice）；环绕音效(track 4)不进首页，
//              仍是 CgSettingsUi 弹窗（5 轨 + 静音）的职责。改动即时生效
//              audio.SetVolume；确定 = PlayerPrefs 持久化，取消 = snapshot 回滚
//             （audio.LoadState，与 CgSettingsUi.Open/Close 同一套）。
//   播放小节（F3/F4/F5 + 无文本 CG 展示门 + 调试，2026-12-19）：
//              帧率（30/60/120 三段「花纹胶囊」按钮）、「自动时点击推进」、「CG自动播放」、
//              「CG展示不自动播放」（默认 ON：自动播放遇到无文本 CG 展示门 op16 args[7]<1 /
//              op65534 时等待点击，不自动推进；落点 CgRunner.NoAutoInTextlessCg）、「调试模式」。
//              右侧「花纹胶囊」开关。样式 = 游戏原版设置页 UI_Option：ON/选中 = UIbtn_089
//              蓝色渐变胶囊（银边+左右菱形饰件+白字），OFF/未选 = UIbtn_089a 白-淡紫同款
//              胶囊（深字 #4F4C72）。素材由 work/tools/export_ui_skin.py 导出，真值出处
//              work/tmp/fps_toggle_probe/fps_toggle_probe.json（uis.bundle / UI_Option typetree）。
//              注意：CgSettingsUi 静音行的 ui_btn_toggle/toggleOn 是 UI_Avg 的另一套真值
//              （白色圆角方块 + 预乘蓝），首页这三行不复用、也不改动它们。
//              F5 = 每次「选好剧本起播」时自动进入 auto 推进（默认 OFF，
//              一次性生效于下一次起播，见 CgRunner.PendingAutoStart）。
//              这些行没有「取消回滚」语义：按下即经 Bootstrap 注入的回调立即生效并
//              持久化（见 OnFpsChanged / OnClickAdvanceChanged / OnAutoPlayChanged /
//              OnNoAutoTextlessCgChanged），打开子页时从 PlayerPrefs 回填（音量行仍走
//              CgAudioSys + snapshot）。播放中的 CgSettingsUi 弹窗是游戏复刻件，不加这几项。
//              【2026-11-29】第四行「调试模式」（默认 OFF）：打开 = HUD 叠层自动显示 + 四项
//              调试加速（noaudio/zerowait/fastforward/autoclick，按 debug.cfg 基线）生效，
//              关闭 = HUD 强制隐藏 + 加速全关。落点 CgPlayerBootstrap.SetDebugMode，
//              持久化键 tkfm.cg.player.v1.debug（与 F3/F4/F5 同命名空间）。
//   数据小节（2026-11-14）：「游戏数据包」行 —— label 左 + 右侧「导入/更新」丝带按钮
//              （ui_btn_apply 整图拉伸，同首页大按钮做法）。点击 → PressDataImport：
//              冒烟/外部注入走 OnDataImportRequested，运行时内置协程
//              CgUpdateImportFlow.Run（系统文件选择器选 zip → 解包/换入 → 结果页，
//              沿用首次导入的 SAF 链路与 AndroidImportUi 覆盖层）。
//   角色鉴赏（2026-11-14）→ 打开角色鉴赏 demo（OnOpenCharaViewer 注入：Bootstrap 落在
//              Home.Hide + CgCharaViewerUi.Open；「功能暂时未实现」Toast/横幅已随 demo
//              下线，横幅/Toast 全套代码一并删除）。
//
// 层级：自带 Canvas sortingOrder=1100 —— 图鉴(1000)之上、CgSettingsUi 设置弹窗(1200)之下
//       （M 键/菱形菜单键唤出的设置弹窗盖在首页上属预期），加载提示(2000)/致命错误(9999)仍在其上。
//
// 输入契约（实现在 CgPlayerBootstrap.HandleForegroundInput，本类不读键盘）：
//   Home.Visible 时输入整体不透传；
//   【任务3 2026-11-15】纯首页按 Esc（系统返回键）= 弹「是否退出播放器」确认弹窗
//     （复用 CgConfirmPopup，确定 → QuitApp 退出 app，取消/Esc → 关闭弹窗、不退出）；
//     弹窗打开期间输入整体吞掉，Esc = 取消；弹窗的 Esc 优先级高于 Runner.Frozen 与
//     预载 Loading.Visible（避免任务4 scope loading 重叠时弹窗关不掉）。
//   设置子页打开（SettingsVisible）时 Esc = 取消（回滚 snapshot），不弹退出确认。
//
// 皮肤：与 CgSettingsUi.FindUiRoot 同口径 —— data.webPublic/ui 优先、data.dataRoot/ui 兜底，
//       skin.json 的 colors/sprites（ui_bak_panel/ui_bak_row/ui_bak_white/ui_btn_apply/
//       ui_btn_cancel/ui_bak_handle/ui_btn_pill_on/ui_btn_pill_off）；白底面板、淡蓝点缀
//       （skin 的 blue/title 色），按钮文字深色。
//       9-slice 口径照抄 CgSettingsUi.SliceTo：sprite 以 PPU=100 创建，
//       pixelsPerUnitMultiplier = 100k，k = min(控件宽/设计宽, 控件高/设计高)；
//       ui_bak_panel 的设计尺寸与设置弹窗同源（1142×2060，游戏 1242 设计宽口径）。
//       胶囊按钮另用一套：m_Border=(136,0,136,0)，pixelsPerUnitMultiplier=108/显示高
//       （让左右 136px 菱形饰件区随高度等比缩放，见 PillMultiplier/StylePill）。
//
// 持久化：PlayerPrefs 键必须与 CgSettingsUi 成套一致：
//   "tkfm.cg.settings.v1" + ".vol." + CgAudioSys.TrackKeys[i]（i=0..3） 与 ".muted"。
//   CgSettingsUi.PrefKey 是 private 常量，这里只能用同样字面量 —— 两处需同步，不要改 CgSettingsUi。
//   muted 标志本页不读不写（CgSettingsUi.LoadPrefs 在 Bootstrap 里先于本组件把完整状态
//   灌进同一个 CgAudioSys，首页只需保证音量键成套写入）。
//   F3/F4/F5 的播放配置用独立命名空间（与音量键分开，键名常量 public 给 Bootstrap 读/写）：
//   "tkfm.cg.player.v1.fps"（int 30/60/120，默认 60）、"tkfm.cg.player.v1.clickAdv"（int 1/0，默认 1）、
//   "tkfm.cg.player.v1.autoPlay"（int 1/0，默认 0 = OFF）、
//   "tkfm.cg.player.v1.noAutoTextlessCg"（int 1/0，默认 1 = ON：自动播放时不自动推进无文本 CG 展示门）、
//   "tkfm.cg.player.v1.debug"（int 1/0，默认 0 = OFF）。
//
// 版式：首页不用嵌套 LayoutGroup（CgSettingsUi 的坑：嵌套布局组首帧只算外层，子级停在
//       RectTransform 默认的 100x100），标题与 3 个大按钮全部锚点比例定位，版式确定性优先；
//       设置子页结构与 CgSettingsUi 相同（Content → Rows 纵向布局 + 底部按钮 SliceIn 锚定），
//       重建用两遍 LayoutRebuilder.ForceRebuildLayoutImmediate。
// Headless：不建任何画布（不参入批跑），所有显隐/设置接口均为 no-op。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgHomeUi : MonoBehaviour
    {
        // ---- 常量（版式以 720×1600 参考分辨率推导，锚点比例定位）----
        static readonly string[] TrackLabels = { "主音量", "BGM", "音效", "角色声" };   // = CgSettingsUi.TrackLabels[0..3]；环绕音效(4)不进首页
        static readonly string[] HomeButtonNames = { "BtnGallery", "BtnSettings", "BtnChara", "BtnMemories" };
        static readonly string[] HomeButtonLabels = { "CG鉴赏", "设置", "角色鉴赏", "回忆" };
        // 4 个大按钮中心的纵向锚点（首页白面板高度比例；2026-12-03 新增「回忆」，
        // 由 3 档 0.66/0.48/0.30 重排为 4 档，间距 0.145×920≈133 > 按钮高 128）
        static readonly float[] BtnAnchorY = { 0.72f, 0.575f, 0.43f, 0.285f };
        // PlayerPrefs 键前缀：与 CgSettingsUi.PrefKey（private）字面量完全一致，两处需同步。
        const string PrefKey = "tkfm.cg.settings.v1";
        // ---- F3/F4/F5 播放配置（独立命名空间，与音量键 tkfm.cg.settings.v1.* 分开）：
        //      fps = 目标帧率档位（30/60/120，默认 60；120 是游戏原本没有的档位）；
        //      clickAdv = 自动播放时点击是否仍推进（1=是[默认]/0=否）；
        //      autoPlay = 每次选好剧本起播时自动进入 auto（1=是/0=否[默认]）。
        //      noAutoTextlessCg = 自动播放时无文本 CG 展示环节不应用自动播放（1=是[默认]/0=否）。
        //      Bootstrap 负责读键应用（targetFrameRate / Runner.ClickAdvancesInAuto /
        //      Runner.PendingAutoStart / Runner.NoAutoInTextlessCg），并在注入的回调里持久化
        //      —— 本类只建 UI、回填与转发。
        public const string PrefPlayerKey = "tkfm.cg.player.v1";
        public const string PrefFps = PrefPlayerKey + ".fps";
        public const string PrefClickAdv = PrefPlayerKey + ".clickAdv";
        public const string PrefAutoPlay = PrefPlayerKey + ".autoPlay";
        public const string PrefNoAutoTextlessCg = PrefPlayerKey + ".noAutoTextlessCg";
        // 调试模式（2026-11-29）：HUD 叠层 + 调试加速（CgDebugTweaks）总开关。默认 OFF。
        public const string PrefDebug = PrefPlayerKey + ".debug";
        public const int DefaultFps = 60;
        public const int DefaultClickAdv = 1;
        public const int DefaultAutoPlay = 0;   // F5 默认 OFF（保持原版"起播手动推进"手感）
        public const int DefaultNoAutoTextlessCg = 1;   // 无文本 CG 展示环节不自动播放：默认 ON
        public const int DefaultDebug = 0;      // 调试模式默认 OFF（正式使用不显示 HUD/不加速）
        public static readonly int[] FpsChoices = { 30, 60, 120 };
        const string HomeTitle = "天下布魔 CG 播放器";
        const float PanelW = 620f, PanelH = 920f;    // 首页白面板（画布 720×1600 参考系下的尺寸）
        const float BtnW = 460f, BtnH = 128f;        // 首页大按钮
        const float ROW_H = 88f, ROW_GAP = 14f;      // 设置子页行尺寸（同 CgSettingsUi）
        const float TRACK_H = 10f;                   // 音量轨道/填充条的高度（胶囊直径，同 CgSettingsUi）
        // ui_bak_panel 的设计尺寸（游戏 1242 设计宽口径；CgSettingsUi.SliceTo 对 CanvasSetting
        // 面板用的同一对数值，9-slice 边框随控件尺寸等比换算）
        const float PanelDesignW = 1142f, PanelDesignH = 2060f;

        // ---- 原版 UI_Option 花纹胶囊按钮（UIbtn_089 蓝=ON/选中、UIbtn_089a 白=OFF/未选中）----
        // 真值：uis.bundle / UI_Option prefab typetree（dump 在
        //       work/tmp/fps_toggle_probe/fps_toggle_probe.json）：sprite 276×108，
        //       m_Border=(136,0,136,0)（Unity 口径 x=left,y=bottom,z=right,w=top；
        //       左右各 136px 固定区装菱形饰件，中段拉伸），四角 alpha=0。
        //       FpsBox 三个按钮 360×108 内画 276×108 sliced sprite，内嵌 Text 276×80 @(0,5)；
        //       原版开关行 320×108 内画 276×108 胶囊，Text 90×80 @(0,5)。
        //       选中键 = 蓝胶囊 + 白字(1,1,1)，未选中 = 白胶囊 + #4F4C72(0.3098,0.2941,0.4431)。
        //   （probe json 实证：Btn_0 选中 Text 白(1,1,1)，Btn_1/2 未选 #4F4C72；Mute 行同款。）
        // 显示口径（本工程 720×1600 参考系，行高 ROW_H=88）：沿用旧 toggle 槽位 220×64 的
        //   显示高 PillShowH=64（不动行版式），宽按 276:108 等比 = 276/108*64 ≈ 163.6。
        //   F3 三段按钮由横向布局把高度撑成 56，宽度由布局均分（原版 FpsBox 也是 360×108
        //   按钮里 sliced 276×108、中段横向拉伸，比例不强制 276:108）。
        // 9-slice 换算：Get() 里 sprite 以 PPU=100 创建、canvas referencePixelsPerUnit=100
        //   → 上屏边框(UI 单位) = m_Border / pixelsPerUnitMultiplier。要让左右 136 饰件区
        //   随显示高 showH 等比缩放（border_UIpx = 136 * showH/108），解得
        //   pixelsPerUnitMultiplier = 108/showH（= 设计高/显示高，同 SliceTo 的设计尺寸口径）。
        const float PillDesignW = 276f, PillDesignH = 108f;  // 胶囊 sprite 原始尺寸 / 9-slice 设计基准
        const float PillShowH = 64f;                          // F4/F5 开关胶囊的显示高（旧槽位高）
        const float PillShowW = PillDesignW / PillDesignH * PillShowH; // ≈163.6，等比显示宽
        const float PillTextHFrac = 80f / PillDesignH;        // 原版 Text 高 80 / 108 基准
        const float PillTextYFrac = 5f / PillDesignH;         // 原版 Text y 偏移 +5 / 108 基准
        // F3 三段按钮：3 枚 276:108 等比小胶囊居中排在 label 右侧（原版 FpsBox 是 3 个
        //   360×108 大按钮，我们行宽只有 ~580，等比缩小到能并排放下 3 枚 + 间距）。
        //   Choices 容器宽 = 行宽 580 - 238（左 190+24、右 24 缩进）≈ 342；
        //   3*104 + 2*8 = 328 < 342，留 14px 余量不溢出（钉 720×1600 画布实测）。
        const float FpsPillW = 104f;
        const float FpsPillH = FpsPillW * PillDesignH / PillDesignW;  // ≈40.7，等比 276:108
        const float FpsPillGap = 8f;

        // ================================================================ 对外状态
        public bool Visible => canvasGo != null && canvasGo.activeSelf;
        public bool SettingsVisible => settingsRoot != null && settingsRoot.activeSelf;
        public bool IsHeadless { get; private set; }
        public bool CanvasCreated => canvasGo != null;
        public int CanvasOrder => canvasGo != null ? canvasGo.GetComponent<Canvas>().sortingOrder : -1;

        /// <summary>Bootstrap 注入的「进 CG 图鉴」回调（Home.Hide + Gallery.Open + 菜单键联动）。</summary>
        public Action OnOpenGallery;

        /// <summary>
        /// Bootstrap 注入的「打开角色鉴赏」回调（Home.Hide + CgCharaViewerUi.Open）。
        /// </summary>
        public Action OnOpenCharaViewer;

        /// <summary>
        /// F3：Bootstrap 注入的「帧率档位变更」回调 —— 立即应用 targetFrameRate 并持久化
        /// 到 PrefFps（CgPlayerBootstrap.SetTargetFps）。
        /// </summary>
        public Action<int> OnFpsChanged;

        /// <summary>
        /// F4：Bootstrap 注入的「自动时点击推进」开关回调 —— 立即写 Runner.ClickAdvancesInAuto
        /// 并持久化到 PrefClickAdv（CgPlayerBootstrap.SetClickAdvancesInAuto）。
        /// </summary>
        public Action<bool> OnClickAdvanceChanged;

        /// <summary>
        /// F5：Bootstrap 注入的「CG自动播放」开关回调 —— 持久化到 PrefAutoPlay
        /// （CgPlayerBootstrap.SetAutoPlayOnStart；生效时机 = 下一次选剧本起播）。
        /// </summary>
        public Action<bool> OnAutoPlayChanged;

        /// <summary>
        /// 无文本 CG 展示环节不自动播放：Bootstrap 注入的开关回调 —— 立即写
        /// Runner.NoAutoInTextlessCg 并持久化到 PrefNoAutoTextlessCg
        /// （CgPlayerBootstrap.SetNoAutoInTextlessCg）。默认 ON。
        /// </summary>
        public Action<bool> OnNoAutoTextlessCgChanged;

        /// <summary>
        /// 调试模式：Bootstrap 注入的开关回调 —— 打开/关闭 HUD 叠层 + 调试加速
        /// （CgPlayerBootstrap.SetDebugMode；持久化到 PrefDebug）。
        /// </summary>
        public Action<bool> OnDebugChanged;

        /// <summary>
        /// 「导入/更新游戏数据包」入口的注入点（冒烟用 flag 拦截）。null 时 PressDataImport
        /// 走内置协程 CgUpdateImportFlow.Run。
        /// </summary>
        public Action OnDataImportRequested;

        // ---- 首页退出确认（任务3，2026-11-15）：只留一个注入点，退出动作本身在
        //      CgPlayerBootstrap 侧（QuitApp / 编辑态不真退出）。首页当前没有「退出」按钮，
        //      返回键弹窗由 Bootstrap.HandleForegroundInput 驱动，本类不读键盘、不改
        //      Visible / SettingsVisible 语义（Esc 在设置子页仍走 CancelSettings）。
        //      未来若首页加「退出」按钮，统一落点 = RequestQuit() → 此回调。
        /// <summary>「回忆」入口（Bootstrap 挂 Home.Hide + Memories.Open；未注入只告警）。</summary>
        public Action OnOpenMemories;

        /// <summary>「请求退出播放器」的注入点（Bootstrap 挂 QuitApp；冒烟可拦截）。</summary>
        public Action OnQuitRequested;
        /// <summary>退出请求的统一落点（按钮/未来入口共用），未注入回调时安全 no-op。</summary>
        public void RequestQuit()
        {
            if (OnQuitRequested == null) { Debug.LogWarning("[TKFM] [home] OnQuitRequested 未注入"); return; }
            OnQuitRequested();
        }

        public int SliderCount => sliders.Count;
        public string TitleLabel => titleText != null ? titleText.text : "";
        public string ButtonLabel(int i) => i >= 0 && i < homeBtnTexts.Count ? homeBtnTexts[i].text : "";
        public int HomeButtonCount => homeButtons.Count;
        public string SliderLabel(int i) => i >= 0 && i < TrackLabels.Length ? TrackLabels[i] : "";
        public Slider SliderAt(int i) => i >= 0 && i < sliders.Count ? sliders[i] : null;
        public float SliderValue(int i) => i >= 0 && i < sliders.Count ? sliders[i].value : -1f;

        // ---- F3/F4/F5 验收接口（edit-mode 冒烟断言用）
        public int FpsButtonCount => fpsButtons.Count;
        public string FpsButtonLabel(int i) => i >= 0 && i < fpsTexts.Count ? fpsTexts[i].text : "";
        public int FpsSelectedIndex => fpsSelected;
        public int FpsSelectedValue => fpsSelected >= 0 && fpsSelected < FpsChoices.Length
            ? FpsChoices[fpsSelected] : -1;
        public bool ClickAdvancesUi => clickAdvOn;                  // 「自动时点击推进」的 UI 态
        public string ClickAdvToggleText => clickAdvText != null ? clickAdvText.text : "";
        public bool AutoPlayUi => autoPlayOn;                       // F5「CG自动播放」的 UI 态
        public string AutoPlayToggleText => autoPlayText != null ? autoPlayText.text : "";
        public bool NoAutoTextlessCgUi => noAutoTextlessCgOn;           // 「CG展示不自动播放」的 UI 态
        public string NoAutoTextlessCgToggleText => noAutoTextlessCgText != null ? noAutoTextlessCgText.text : "";
        public bool DebugUi => debugOn;                             // 「调试模式」的 UI 态
        public string DebugToggleText => debugText != null ? debugText.text : "";
        // UI_Option 未选中/深字色 #4F4C72 (0.3098,0.2941,0.4431) —— FpsBox Btn_1/2 的
        // UILabel.m_Color 真值（fps_toggle_probe.json），冒烟断言取同一处口径。
        public static Color PillDeepColor => new Color(0.3098f, 0.2941f, 0.4431f, 1f);

        // ---- 数据小节验收接口（edit-mode 冒烟断言用）
        public bool DataImportRowBuilt => dataImportText != null;
        public string DataImportButtonLabel => dataImportText != null ? dataImportText.text : "";
        public bool DataImportFlowRunning => dataFlowRunning;

        CgData data;
        CgAudioSys audio;
        Font font;
        string uiRoot;
        JObject skin;
        readonly Dictionary<string, Color> skinColors = new Dictionary<string, Color>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly List<Texture2D> texCache = new List<Texture2D>();
        readonly List<Slider> sliders = new List<Slider>();
        readonly List<Text> valueTexts = new List<Text>();
        readonly List<Button> homeButtons = new List<Button>();
        readonly List<Text> homeBtnTexts = new List<Text>();
        readonly List<Button> fpsButtons = new List<Button>();      // F3：帧率三段按钮
        readonly List<Image> fpsImages = new List<Image>();         // 选中态改色用
        readonly List<Text> fpsTexts = new List<Text>();            // 档位文字（30/60/120）
        Image clickAdvBg;                                           // F4：toggle 底图（toggle/toggleOn 换图）
        Text clickAdvText;
        bool clickAdvOn = true;                                     // 「自动时点击推进」UI 态（默认 ON）
        Image autoPlayBg;                                           // F5：同款 toggle（起播自动进入 auto）
        Text autoPlayText;
        bool autoPlayOn;                                            // 「CG自动播放」UI 态（默认 OFF）
        Image noAutoTextlessCgBg;                                   // 无文本 CG 展示门不自动播放：同款 toggle（默认 ON）
        Text noAutoTextlessCgText;
        bool noAutoTextlessCgOn = true;                             // UI 态默认 ON（DefaultNoAutoTextlessCg=1）
        Image debugBg;                                              // 调试模式：同款 toggle（HUD + 加速）
        Text debugText;
        bool debugOn;                                               // 「调试模式」UI 态（默认 OFF）
        int fpsSelected = 1;                                        // FpsChoices 的索引（默认 60）
        Text dataImportText;                                        // 数据小节：按钮文字
        bool dataFlowRunning;                                       // 导入/更新流程进行中（防重复拉起）

        GameObject canvasGo, panelGo, settingsRoot, settingsPanelGo, rowsGo, playbackRowsGo;
        Text titleText;
        Sprite circleSprite;
        float[] snapshotVol;
        bool snapshotMuted;
        bool building;                   // 构建 UI 期间屏蔽 Slider 回调（CgSettingsUi 同款闸门）

        // ================================================================ 初始化
        public static CgHomeUi Create(CgPlayerBootstrap boot, CgData d, CgAudioSys a, Font f)
        {
            var go = new GameObject("CgHomeUi");
            var ui = go.AddComponent<CgHomeUi>();
            ui.Initialize(boot, d, a, f);
            return ui;
        }

        public void Initialize(CgPlayerBootstrap boot, CgData d, CgAudioSys a, Font f)
        {
            data = d;
            audio = a;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            IsHeadless = boot != null && boot.Headless;
            if (IsHeadless) return;      // 无头批跑不建画布，显隐/设置接口全部 no-op
            uiRoot = FindUiRoot();
            LoadSkin();
            BuildUi();
            LoadPrefs();
            SyncSliders();
            SyncPlaybackPrefs();         // F3/F4/F5：播放三行初始态（键缺省 = 60 / ON / OFF）
            canvasGo.SetActive(false);   // 默认隐藏，由 Bootstrap 的 Show() 显式打开
        }

        // 与 CgSettingsUi.FindUiRoot 同口径：PC 优先 webPublic，APK 用 dataRoot
        string FindUiRoot()
        {
            foreach (var r in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var p = Path.Combine(r, "ui");
                if (Directory.Exists(p)) return p;
            }
            return null;
        }

        void LoadSkin()
        {
            if (uiRoot == null) return;
            var p = Path.Combine(uiRoot, "skin.json");
            if (!File.Exists(p)) return;
            try
            {
                skin = JObject.Parse(File.ReadAllText(p));
                var colors = skin["colors"] as JObject;
                if (colors != null)
                    foreach (var kv in colors) skinColors[kv.Key] = ParseCss(kv.Value.ToString());
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [home] skin.json 解析失败: " + e.Message); }
        }

        Color C(string key, Color fallback)
        {
            Color c;
            return skinColors.TryGetValue(key, out c) ? c : fallback;
        }

        static Color ParseCss(string s)
        {
            if (string.IsNullOrEmpty(s)) return Color.white;
            s = s.Trim();
            if (s.StartsWith("#"))
            {
                Color c;
                return ColorUtility.TryParseHtmlString(s, out c) ? c : Color.white;
            }
            if (s.StartsWith("rgba"))
            {
                int a = s.IndexOf('('), b = s.LastIndexOf(')');
                if (a < 0 || b <= a) return Color.white;
                var p = s.Substring(a + 1, b - a - 1).Split(',');
                if (p.Length < 4) return Color.white;
                return new Color(
                    float.Parse(p[0], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[1], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[2], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[3], CultureInfo.InvariantCulture));
            }
            return Color.white;
        }

        // ================================================================ 皮肤资源（CgSettingsUi 同款）
        Sprite Get(string key)
        {
            Sprite cached;
            if (spriteCache.TryGetValue(key, out cached)) return cached;
            string file = null;
            var arr = skin != null ? skin["sprites"]?[key]?["border"] as JArray : null;
            var node = skin != null ? skin["sprites"]?[key] : null;
            if (node != null) file = (string)node["file"];
            if (string.IsNullOrEmpty(file)) file = FallbackFile(key);
            Vector4 border = arr != null && arr.Count >= 4
                ? new Vector4((float)arr[0], (float)arr[1], (float)arr[2], (float)arr[3])
                : FallbackBorder(key);
            var tex = LoadTex(file);
            if (tex == null) { spriteCache[key] = null; return null; }
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sp.name = key;
            spriteCache[key] = sp;
            return sp;
        }

        Texture2D LoadTex(string file)
        {
            if (uiRoot == null || string.IsNullOrEmpty(file)) return null;
            var p = Path.Combine(uiRoot, file);
            if (!File.Exists(p)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p))) { DestroyNow(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = file;
            texCache.Add(tex);
            return tex;
        }

        static string FallbackFile(string key)
        {
            switch (key)
            {
                case "panel": return "ui_bak_panel.png";
                case "row": return "ui_bak_row.png";
                case "white": return "ui_bak_white.png";
                case "handle": return "ui_bak_handle.png";
                case "apply": return "ui_btn_apply.png";
                case "cancel": return "ui_btn_cancel.png";
                case "toggle": return "ui_btn_toggle.png";
                case "toggleOn": return "ui_btn_toggle_on.png";
                // 2026-11-15 新增：UI_Option 花纹胶囊（CgHomeUi F3 帧率 / F4 F5 开关用）。
                // 文件由 work/tools/export_ui_skin.py 导出，与 ui_btn_toggle*（UI_Avg 真值）互不干扰。
                case "pillOn": return "ui_btn_pill_on.png";     // UIbtn_089 蓝
                case "pillOff": return "ui_btn_pill_off.png";   // UIbtn_089a 白
                default: return null;
            }
        }

        static Vector4 FallbackBorder(string key)   // [left, bottom, right, top]，抄自 UI_Avg
        {
            switch (key)
            {
                case "panel": return new Vector4(123, 123, 123, 123);
                case "row": return new Vector4(23, 23, 23, 23);
                case "white": return new Vector4(10, 10, 10, 10);
                case "apply": case "cancel": return new Vector4(230, 0, 180, 0);
                case "toggle": case "toggleOn": return new Vector4(50, 86, 50, 18);   // 抄自 CgSettingsUi
                // UI_Option 胶囊 m_Border=(136,0,136,0)：左右 136 固定菱形饰件区、上下 0（整高拉伸）。
                // 出处 work/tmp/fps_toggle_probe/fps_toggle_probe.json 的 UIbtn_089/089a.border。
                case "pillOn": case "pillOff": return new Vector4(136, 0, 136, 0);
                default: return Vector4.zero;
            }
        }

        // ================================================================ 构建
        void BuildUi()
        {
            building = true;
            canvasGo = new GameObject("CgHomeCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1100;   // 图鉴 1000 < 首页 1100 < 设置弹窗 1200（加载 2000 / 致命错误 9999 仍在其上）
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;      // 与 CgGallery/CgSettingsUi 一致：以高度为基准
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgHomeEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            BuildHomePage();
            BuildSettingsPage();
            ApplySlicing();              // 子页按 active 状态建好、切好 9-slice 再关
            settingsRoot.SetActive(false);
            building = false;
        }

        void BuildHomePage()
        {
            // 背景：近黑底（与设置截图背景同色系），挡住下层的播放画面残影
            var bg = Panel("Backdrop", canvasGo.transform, new Color(0.10f, 0.08f, 0.13f, 1f));
            Stretch((RectTransform)bg.transform);

            // 白面板：ui_bak_panel 9-slice（设计尺寸见 PanelDesignW/H 注释）
            panelGo = Panel("Panel", canvasGo.transform, Color.white);
            var prt = (RectTransform)panelGo.transform;
            prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0.5f, 0.5f);
            prt.sizeDelta = new Vector2(PanelW, PanelH);
            var pi = panelGo.GetComponent<Image>();
            pi.sprite = Get("panel"); pi.type = Image.Type.Sliced;

            // 标题：居中，skin title 色（淡蓝紫 #4D4785）
            titleText = NewText("Title", panelGo.transform, font, 46,
                                C("title", new Color(0.302f, 0.278f, 0.522f)), TextAnchor.MiddleCenter);
            titleText.text = HomeTitle;
            titleText.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)titleText.transform,
                   new Vector2(0.5f, 0.84f), new Vector2(0.5f, 0.84f), new Vector2(0.5f, 0.5f),
                   new Vector2(PanelW - 60f, 80f), Vector2.zero);

            // 3 个大按钮：丝带整图拉伸（同 CgSettingsUi.Bottom 的 ui_btn_apply 口径），文字深色。
            // 不用嵌套 LayoutGroup：锚点比例定位（面板高度 0.66/0.48/0.30），版式确定性优先。
            for (int i = 0; i < HomeButtonNames.Length; i++)
            {
                var go = Panel(HomeButtonNames[i], panelGo.transform, Color.white);
                var brt = (RectTransform)go.transform;
                var ay = new Vector2(0.5f, BtnAnchorY[i]);
                brt.anchorMin = ay; brt.anchorMax = ay; brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(BtnW, BtnH);
                var img = go.GetComponent<Image>();
                img.sprite = Get("apply"); img.type = Image.Type.Simple;   // 丝带整图拉伸，不做 9-slice
                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                int idx = i;
                btn.onClick.AddListener(() => PressHomeButton(idx));
                var t = NewText("Text", go.transform, font, 36,
                                C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
                t.text = HomeButtonLabels[i];
                t.fontStyle = FontStyle.Bold;
                Stretch((RectTransform)t.transform);
                homeButtons.Add(btn);
                homeBtnTexts.Add(t);
            }
        }

        void BuildSettingsPage()
        {
            // 全屏遮罩（显示时盖住首页按钮层）+ 白面板（宽=屏宽、高=80% 屏高，同 CgSettingsUi 弹窗）
            settingsRoot = Panel("SettingsPage", canvasGo.transform, C("mask", new Color(0, 0, 0, 0.502f)));
            Stretch((RectTransform)settingsRoot.transform);
            settingsPanelGo = Panel("Panel", settingsRoot.transform, Color.white);
            var prt = (RectTransform)settingsPanelGo.transform;
            prt.anchorMin = new Vector2(0, 0.10f);
            prt.anchorMax = new Vector2(1, 0.90f);
            prt.offsetMin = prt.offsetMax = Vector2.zero;
            var pi = settingsPanelGo.GetComponent<Image>();
            pi.sprite = Get("panel"); pi.type = Image.Type.Sliced;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(settingsPanelGo.transform, false);
            var crt = (RectTransform)content.transform;
            Stretch(crt);
            crt.offsetMin = new Vector2(30, 20); crt.offsetMax = new Vector2(-30, -20);
            var vlg = content.GetComponent<VerticalLayoutGroup>();
            // 2026-12-19 新增「CG展示不自动播放」行（播放小节 4→5 行）：面板可用高度 1186，
            // 5 行下总高 1206 会顶出面板 → 略缩内边距与行间距（1196 ≤ 1204，8px 余量）。
            vlg.padding = new RectOffset(40, 40, 20, 16);
            vlg.spacing = 12;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;

            var title = NewText("Title", content.transform, font, 40,
                                C("title", new Color(0.302f, 0.278f, 0.522f)), TextAnchor.MiddleCenter);
            title.text = "设置"; title.fontStyle = FontStyle.Bold;
            AddLayout(title.gameObject, 72);

            // 4 条音轨（track 0..3，无环绕音效）
            rowsGo = new GameObject("Rows", typeof(RectTransform), typeof(VerticalLayoutGroup));
            rowsGo.transform.SetParent(content.transform, false);
            AddLayout(rowsGo, TrackLabels.Length * ROW_H + (TrackLabels.Length - 1) * ROW_GAP);
            var rlg = rowsGo.GetComponent<VerticalLayoutGroup>();
            rlg.spacing = ROW_GAP;
            rlg.childAlignment = TextAnchor.UpperCenter;
            rlg.childControlWidth = true; rlg.childForceExpandWidth = true;
            rlg.childControlHeight = true; rlg.childForceExpandHeight = false;
            for (int i = 0; i < TrackLabels.Length; i++) NewTrackRow(i);

            // ---- F3/F4/F5 + 无文本 CG 展示门 + 调试「播放」小节：帧率（30/60/120 三段按钮）+
            //      自动时点击推进 + CG自动播放 + CG展示不自动播放 + 调试模式（五个行/toggle）。
            //      加在 4 条音轨行下面，行高/间距与音轨行同款；单独一个纵向容器，高度先算死
            //      （5 行 + 4 间距），与 Rows 同一套版式确定性优先。
            playbackRowsGo = new GameObject("PlaybackRows", typeof(RectTransform), typeof(VerticalLayoutGroup));
            playbackRowsGo.transform.SetParent(content.transform, false);
            AddLayout(playbackRowsGo, 5 * ROW_H + 4 * ROW_GAP);
            var plg = playbackRowsGo.GetComponent<VerticalLayoutGroup>();
            plg.spacing = ROW_GAP;
            plg.childAlignment = TextAnchor.UpperCenter;
            plg.childControlWidth = true; plg.childForceExpandWidth = true;
            plg.childControlHeight = true; plg.childForceExpandHeight = false;
            NewFpsRow(playbackRowsGo.transform);
            NewClickAdvRow(playbackRowsGo.transform);
            NewAutoPlayRow(playbackRowsGo.transform);
            NewNoAutoTextlessCgRow(playbackRowsGo.transform);   // 无文本 CG 展示门不自动播放（默认 ON）
            NewDebugRow(playbackRowsGo.transform);   // 调试模式：HUD + 调试加速总开关（2026-11-29）

            // ---- 数据小节：「游戏数据包」行（label 左 + 「导入/更新」按钮右），2026-11-14。
            //      直接挂 content（单行，无需独立容器），与 CgSettingsUi 的静音行同款做法。
            NewDataImportRow(content.transform);

            var sep = Panel("Sep", content.transform, C("lineTint", new Color(0.439f, 0.439f, 0.439f, 0.502f)));
            sep.GetComponent<Image>().raycastTarget = false;
            AddLayout(sep, 2);

            // ---- 取消 / 确定：整枚「丝带」按钮整图拉伸（= CgSettingsUi.Bottom 的做法）。
            //      底部两键不用 HorizontalLayoutGroup：嵌套布局组首帧只算外层，子级会停在
            //      RectTransform 默认的 100x100。按比例锚定，版式确定性更好。
            var bottom = new GameObject("Bottom", typeof(RectTransform));
            bottom.transform.SetParent(content.transform, false);
            AddLayout(bottom, 84);
            var cancelBtn = MakeSkinButton("BtnCancel", bottom.transform, "cancel", "取消", 84, 0, CancelSettings);
            var applyBtn = MakeSkinButton("BtnApply", bottom.transform, "apply", "确定", 84, 0, ApplySettings);
            SliceIn((RectTransform)bottom.transform, cancelBtn, 0f, 0.46f);
            SliceIn((RectTransform)bottom.transform, applyBtn, 0.54f, 1f);
        }

        GameObject NewRowBackground(string name, Transform parent)
        {
            var row = Panel(name, parent, C("rowTint", new Color(0.302f, 0.278f, 0.522f, 0.071f)));
            var img = row.GetComponent<Image>();
            img.sprite = Get("row"); img.type = Image.Type.Sliced;
            img.raycastTarget = false;
            AddLayout(row, ROW_H);
            return row;
        }

        // 与 CgSettingsUi.NewTrackRow 同款：label 左 / 胶囊 Slider 中 / 数值右
        void NewTrackRow(int track)
        {
            var row = NewRowBackground("Track_" + CgAudioSys.TrackKeys[track], rowsGo.transform);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = TrackLabels[track];
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            var sgo = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
            sgo.transform.SetParent(row.transform, false);
            var srt = (RectTransform)sgo.transform;
            srt.anchorMin = new Vector2(0, 0.5f); srt.anchorMax = new Vector2(1, 0.5f);
            srt.pivot = new Vector2(0.5f, 0.5f);
            srt.sizeDelta = new Vector2(-380, 48);
            srt.anchoredPosition = new Vector2(48, 0);

            // 轨道：固定 10 高的胶囊，两端圆角；raycastTarget=true 让点轨道也能拖动
            var bg = Panel("Background", sgo.transform, Color.clear);
            var bgi = bg.GetComponent<Image>(); bgi.raycastTarget = true; bgi.color = Color.clear;
            var brt = (RectTransform)bg.transform;
            brt.anchorMin = new Vector2(0, 0.5f); brt.anchorMax = new Vector2(1, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(-46, TRACK_H);
            brt.anchoredPosition = Vector2.zero;
            MakeCapsule(brt, C("trackTint", new Color(0, 0, 0, 0.196f)), TRACK_H);

            var fa = new GameObject("Fill Area", typeof(RectTransform));
            fa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)fa.transform);
            ((RectTransform)fa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)fa.transform).offsetMax = new Vector2(-23, 0);
            // Fill 只当容器：Slider 会把它的 anchorMax.x 拉成当前值，真正画条的是子节点 Bar
            var fill = new GameObject("Fill", typeof(RectTransform));
            fill.transform.SetParent(fa.transform, false);
            var frt = (RectTransform)fill.transform;
            frt.anchorMin = Vector2.zero; frt.anchorMax = Vector2.one;
            frt.offsetMin = frt.offsetMax = Vector2.zero;
            var bar = Panel("Bar", fill.transform, Color.clear);
            var fi = bar.GetComponent<Image>(); fi.raycastTarget = false;
            var bart = (RectTransform)bar.transform;
            bart.anchorMin = new Vector2(0, 0.5f); bart.anchorMax = new Vector2(1, 0.5f);
            bart.pivot = new Vector2(0.5f, 0.5f);
            bart.sizeDelta = new Vector2(0, TRACK_H); bart.anchoredPosition = Vector2.zero;
            MakeCapsule(bart, C("blue", new Color(0.180f, 0.729f, 0.973f)), TRACK_H);

            var hsa = new GameObject("Handle Slide Area", typeof(RectTransform));
            hsa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)hsa.transform);
            ((RectTransform)hsa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)hsa.transform).offsetMax = new Vector2(-23, 0);
            // 手柄：Slider 会把 handleRect 上下 anchor 拉满（正圆会被拉成椭圆），
            // 所以 handleRect 只当容器，正圆由里面的 Dot 固定 26x26 画。
            var handle = Panel("Handle", hsa.transform, Color.clear);
            var hi0 = handle.GetComponent<Image>(); hi0.raycastTarget = false;
            var hrt = (RectTransform)handle.transform;
            hrt.anchorMin = new Vector2(0, 0); hrt.anchorMax = new Vector2(0, 1);
            hrt.pivot = new Vector2(0.5f, 0.5f);
            hrt.sizeDelta = Vector2.zero; hrt.anchoredPosition = Vector2.zero;

            var dot = Panel("Dot", handle.transform, Color.white);
            var hi = dot.GetComponent<Image>();
            hi.sprite = Get("handle"); hi.type = Image.Type.Simple; hi.preserveAspect = true;
            var drt = (RectTransform)dot.transform;
            drt.anchorMin = new Vector2(0.5f, 0.5f); drt.anchorMax = new Vector2(0.5f, 0.5f);
            drt.pivot = new Vector2(0.5f, 0.5f);
            drt.sizeDelta = new Vector2(26, 26); drt.anchoredPosition = Vector2.zero;
            dot.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.35f);

            var sl = sgo.GetComponent<Slider>();
            sl.fillRect = frt;
            sl.handleRect = hrt;
            sl.targetGraphic = hi;
            sl.direction = Slider.Direction.LeftToRight;
            sl.minValue = 0f; sl.maxValue = 1f; sl.wholeNumbers = false;
            int idx = track;
            sl.onValueChanged.AddListener(v => OnSliderChanged(idx, v));
            sliders.Add(sl);

            var val = NewText("Val", row.transform, font, 30,
                              C("value", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleRight);
            Anchor((RectTransform)val.transform, new Vector2(1, 0), new Vector2(1, 1),
                   new Vector2(1, 0.5f), new Vector2(90, 0), new Vector2(-24, 0));
            val.text = "100";
            valueTexts.Add(val);
        }

        // F3：帧率行 —— label 左（同音轨行）+ 右侧三段「花纹胶囊」按钮 30/60/120。
        // 2026-11-15 改成游戏原版 UI_Option/FpsBox 样式（uis.bundle 真值见文件头常量注释）：
        //   选中 = UIbtn_089 蓝胶囊 + 白字；未选中 = UIbtn_089a 白胶囊 + #4F4C72 深字。
        //   胶囊按 276:108 原比例显示（FpsPillW/FpsPillH），Image.Type.Sliced +
        //   pixelsPerUnitMultiplier=108/显示高 让左右 136px 菱形饰件区随高度等比缩放。
        //   3 枚胶囊居中排在 label 右侧，行背景/label/布局容器沿用旧版式（只改按钮本体）。
        void NewFpsRow(Transform parent)
        {
            var row = NewRowBackground("Fps", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "帧率";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            // 三段按钮容器：从 label 右缘（214）拉伸到行右缘 -24，高沿用旧 56 垂直居中。
            // 里面不再三等分铺满，而是放 3 枚等比小胶囊（固定宽 FpsPillW、间距 FpsPillGap）。
            var group = new GameObject("Choices", typeof(RectTransform));
            group.transform.SetParent(row.transform, false);
            var grt = (RectTransform)group.transform;
            grt.anchorMin = new Vector2(0, 0.5f); grt.anchorMax = new Vector2(1, 0.5f);
            grt.pivot = new Vector2(0.5f, 0.5f);
            grt.sizeDelta = new Vector2(-(190 + 24) - 24, 56);   // 左缩进 214、右缩进 24
            grt.anchoredPosition = new Vector2(((190 + 24) - 24) / 2f, 0);

            // 3 枚胶囊整体居中：总宽 = 3*FpsPillW + 2*FpsPillGap，起点 = -总宽/2 + FpsPillW/2
            float totalW = FpsChoices.Length * FpsPillW + (FpsChoices.Length - 1) * FpsPillGap;
            for (int i = 0; i < FpsChoices.Length; i++)
            {
                var b = Panel("Fps" + FpsChoices[i], group.transform, Color.white);
                var brt = (RectTransform)b.transform;
                float cx = -totalW / 2f + FpsPillW / 2f + i * (FpsPillW + FpsPillGap);
                brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(FpsPillW, FpsPillH);   // 276:108 等比
                brt.anchoredPosition = new Vector2(cx, 0);
                var img = b.GetComponent<Image>();
                img.sprite = Get("pillOff"); img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = PillMultiplier(FpsPillH);
                var btn = b.AddComponent<Button>();
                btn.targetGraphic = img;
                // 文字版式：原版 108 基准下 80 高、y +5；按实际显示高 FpsPillH 换算。
                var t = NewText("Text", b.transform, font, 24, PillDeepColor, TextAnchor.MiddleCenter);
                t.text = FpsChoices[i].ToString();   // 沿用我们的 30/60/120（原版文案是 30/45/60 fps）
                AnchorPillText((RectTransform)t.transform, FpsPillH);
                int idx = i;
                btn.onClick.AddListener(() => PressFpsButton(idx));
                fpsButtons.Add(btn);
                fpsImages.Add(img);
                fpsTexts.Add(t);
            }
            SetFpsSelected(fpsSelected);   // 构建期先按默认（60）换上蓝胶囊 + 白字
        }

        // F4：「自动时点击推进」行 —— label 左 + 右侧「花纹胶囊」开关。
        // 2026-11-15 改成 UI_Option 开关行样式：ON = UIbtn_089 蓝胶囊 + 白字，
        // OFF = UIbtn_089a 白胶囊 + #4F4C72 深字（与 CgSettingsUi 的 UI_Avg 白色方块
        // ui_btn_toggle/toggleOn 是两套真值，互不动）。胶囊按 276:108 等比 = PillShowW×PillShowH。
        void NewClickAdvRow(Transform parent)
        {
            var row = NewRowBackground("ClickAdv", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "自动时点击推进";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(240, 0), new Vector2(24, 0));

            var mb = Panel("BtnClickAdv", row.transform, Color.white);
            clickAdvBg = mb.GetComponent<Image>();
            clickAdvBg.sprite = Get("pillOff"); clickAdvBg.type = Image.Type.Sliced;
            clickAdvBg.pixelsPerUnitMultiplier = PillMultiplier(PillShowH);
            // 旧槽位 220×64 → 等比 276:108 的 PillShowW×PillShowH（≈163.6×64），右缘 -24 不变。
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(PillShowW, PillShowH), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = clickAdvBg;
            btn.onClick.AddListener(PressClickAdvToggle);
            clickAdvText = NewText("TextClickAdv", mb.transform, font, 26,
                                   C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            clickAdvText.text = "ON";
            AnchorPillText((RectTransform)clickAdvText.transform, PillShowH);
        }

        // F5：「CG自动播放」行 —— label 左 + 右侧「花纹胶囊」开关，做法与 F4 行完全同款。
        // 开启后每次「选好剧本起播」自动进入 auto 推进（一次性 pending，见 CgRunner.PendingAutoStart）。
        void NewAutoPlayRow(Transform parent)
        {
            var row = NewRowBackground("AutoPlay", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "CG自动播放";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(240, 0), new Vector2(24, 0));

            var mb = Panel("BtnAutoPlay", row.transform, Color.white);
            autoPlayBg = mb.GetComponent<Image>();
            autoPlayBg.sprite = Get("pillOff"); autoPlayBg.type = Image.Type.Sliced;
            autoPlayBg.pixelsPerUnitMultiplier = PillMultiplier(PillShowH);
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(PillShowW, PillShowH), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = autoPlayBg;
            btn.onClick.AddListener(PressAutoPlayToggle);
            autoPlayText = NewText("TextAutoPlay", mb.transform, font, 26,
                                   C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            autoPlayText.text = "OFF";
            AnchorPillText((RectTransform)autoPlayText.transform, PillShowH);
        }

        // 无文本 CG 展示环节不自动播放（2026-12-19）—— label 左 + 右侧「花纹胶囊」开关，做法与
        // F4/F5 行完全同款。默认 ON：自动播放遇到 op16 args[7]<1 / op65534 的无文本 CG 展示门时
        // 等待点击、不自动推进；落点 CgRunner.NoAutoInTextlessCg（Bootstrap.SetNoAutoInTextlessCg）。
        void NewNoAutoTextlessCgRow(Transform parent)
        {
            var row = NewRowBackground("NoAutoTextlessCg", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "CG展示不自动播放";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(300, 0), new Vector2(24, 0));

            var mb = Panel("BtnNoAutoTextlessCg", row.transform, Color.white);
            noAutoTextlessCgBg = mb.GetComponent<Image>();
            noAutoTextlessCgBg.sprite = Get("pillOff"); noAutoTextlessCgBg.type = Image.Type.Sliced;
            noAutoTextlessCgBg.pixelsPerUnitMultiplier = PillMultiplier(PillShowH);
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(PillShowW, PillShowH), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = noAutoTextlessCgBg;
            btn.onClick.AddListener(PressNoAutoTextlessCgToggle);
            noAutoTextlessCgText = NewText("TextNoAutoTextlessCg", mb.transform, font, 26,
                                           C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            noAutoTextlessCgText.text = "ON";
            AnchorPillText((RectTransform)noAutoTextlessCgText.transform, PillShowH);
        }

        // 调试模式行（2026-11-29）—— label 左 + 右侧「花纹胶囊」开关，做法与 F4/F5 行完全同款。
        // 打开 = HUD 叠层自动显示 + 四项调试加速（noaudio/zerowait/fastforward/autoclick）生效；
        // 关闭 = HUD 强制隐藏 + 加速全关。落点 = CgPlayerBootstrap.SetDebugMode（持久化 PrefDebug）。
        void NewDebugRow(Transform parent)
        {
            var row = NewRowBackground("Debug", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "调试模式";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(240, 0), new Vector2(24, 0));

            var mb = Panel("BtnDebug", row.transform, Color.white);
            debugBg = mb.GetComponent<Image>();
            debugBg.sprite = Get("pillOff"); debugBg.type = Image.Type.Sliced;
            debugBg.pixelsPerUnitMultiplier = PillMultiplier(PillShowH);
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(PillShowW, PillShowH), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = debugBg;
            btn.onClick.AddListener(PressDebugToggle);
            debugText = NewText("TextDebug", mb.transform, font, 26,
                                C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            debugText.text = "OFF";
            AnchorPillText((RectTransform)debugText.transform, PillShowH);
        }

        // 数据小节：「游戏数据包」行 —— label 左（同音轨行）+ 右侧「导入/更新」丝带按钮
        // （ui_btn_apply 整图拉伸，尺寸/锚点同 F4 toggle 行的 220×64）。
        void NewDataImportRow(Transform parent)
        {
            var row = NewRowBackground("DataPkg", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "游戏数据包";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            var mb = Panel("BtnDataImport", row.transform, Color.white);
            var img = mb.GetComponent<Image>();
            img.sprite = Get("apply"); img.type = Image.Type.Simple;   // 丝带整图拉伸，不做 9-slice
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(220, 64), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(PressDataImport);
            dataImportText = NewText("TextDataImport", mb.transform, font, 26,
                                     C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            dataImportText.text = "导入 / 更新";
            Stretch((RectTransform)dataImportText.transform);
        }

        // ================================================================ 显隐与入口
        public void Show()
        {
            if (IsHeadless || canvasGo == null) return;
            canvasGo.SetActive(true);
            if (settingsRoot != null) settingsRoot.SetActive(false);   // 回到纯首页（无待回滚的改动）
            ApplySlicing();
            Debug.Log("[TKFM] [home] show");
        }

        public void Hide()
        {
            if (IsHeadless || canvasGo == null) return;
            canvasGo.SetActive(false);
            Debug.Log("[TKFM] [home] hide");
        }

        public void OpenGallery()
        {
            if (OnOpenGallery == null) { Debug.LogWarning("[TKFM] [home] OnOpenGallery 未注入"); return; }
            OnOpenGallery();
        }

        // 「回忆」入口（2026-12-03）：与 OpenGallery/OpenCharaViewer 同口径，回调未注入只告警
        public void OpenMemories()
        {
            if (OnOpenMemories == null) { Debug.LogWarning("[TKFM] [home] OnOpenMemories 未注入"); return; }
            OnOpenMemories();
        }

        // 「角色鉴赏」入口：打开 CgCharaViewerUi demo（回调未注入只告警，同 OpenGallery 口径）
        public void OpenCharaViewer()
        {
            if (OnOpenCharaViewer == null) { Debug.LogWarning("[TKFM] [home] OnOpenCharaViewer 未注入"); return; }
            OnOpenCharaViewer();
        }

        // 首页 3 个按钮的统一落点（Button.onClick 与冒烟直接调用共用）
        public void PressHomeButton(int i)
        {
            switch (i)
            {
                case 0: OpenGallery(); break;
                case 1: OpenSettingsPage(); break;
                case 2: OpenCharaViewer(); break;
                case 3: OpenMemories(); break;
            }
        }

        // ================================================================ 设置子页
        public void OpenSettingsPage()
        {
            if (IsHeadless || settingsRoot == null || SettingsVisible) return;
            snapshotVol = audio != null ? audio.VolumesCopy() : null;   // 取消回滚的 snapshot（CgSettingsUi.Open 同款）
            snapshotMuted = audio != null && audio.IsMuted;
            settingsRoot.SetActive(true);
            ApplySlicing();
            SyncSliders();
            SyncPlaybackPrefs();   // F3/F4/F5：播放三行从 PlayerPrefs 回填（音量行走 CgAudioSys）
            Debug.Log("[TKFM] [home] settings open");
        }

        public void ApplySettings()
        {
            if (!SettingsVisible) return;
            SavePrefs();
            settingsRoot.SetActive(false);
            Debug.Log("[TKFM] [home] settings apply");
        }

        public void CancelSettings()
        {
            if (!SettingsVisible) return;
            if (audio != null && snapshotVol != null) audio.LoadState(snapshotVol, snapshotMuted);
            settingsRoot.SetActive(false);
            SyncSliders();               // 回填滑条，下次打开显示回滚后的值
            Debug.Log("[TKFM] [home] settings cancel");
        }

        /// <summary>关闭设置子页（Esc / 通用关闭入口）。本页只有取消语义，等价于 CancelSettings。</summary>
        public void CloseSettingsPage() => CancelSettings();

        void OnSliderChanged(int track, float v)
        {
            // 构建期闸门：Canvas 首次布局重建会让 Slider 以 0 回调一次，
            // 不挡住就会把 4 条轨道的音量全写成 0（CgSettingsUi 同款坑）。
            if (building) return;
            if (audio != null) audio.SetVolume(track, v);   // 即时生效到分轨总线
            if (track < valueTexts.Count) valueTexts[track].text = Mathf.RoundToInt(v * 100).ToString();
        }

        public void SyncSliders()
        {
            if (audio == null) return;
            for (int i = 0; i < sliders.Count; i++)
            {
                sliders[i].SetValueWithoutNotify(audio.VolumeOf(i));
                if (i < valueTexts.Count) valueTexts[i].text = Mathf.RoundToInt(audio.VolumeOf(i) * 100).ToString();
            }
        }

        // PlayerPrefs 键与 CgSettingsUi 成套一致（见文件头注释）：.vol.master/.vol.bgm/.vol.se/.vol.voice + .muted
        void SavePrefs()
        {
            if (audio == null) return;
            for (int i = 0; i < TrackLabels.Length; i++)   // i=0..3（环绕音效不在本页，键留给 CgSettingsUi）
                PlayerPrefs.SetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], audio.VolumeOf(i));
            PlayerPrefs.SetInt(PrefKey + ".muted", audio.IsMuted ? 1 : 0);
            PlayerPrefs.Save();
        }

        void LoadPrefs()
        {
            // 只读音量、不覆盖 muted（muted 由 CgSettingsUi.LoadPrefs 负责，见文件头注释）
            if (audio == null || !PlayerPrefs.HasKey(PrefKey + ".muted")) return;
            for (int i = 0; i < TrackLabels.Length; i++)
            {
                float v = PlayerPrefs.GetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], 1f);
                audio.SetVolume(i, v);
            }
        }

        // ================================================================ 播放小节（F3/F4/F5）

        // 把任意整数吸附到 {30,60,120} 里最近的一档（手改 PlayerPrefs 出现脏值时的兜底）。
        public static int SnapFps(int v)
        {
            int best = FpsChoices[0];
            foreach (int f in FpsChoices)
                if (Math.Abs(f - v) < Math.Abs(best - v)) best = f;
            return best;
        }

        // F3/F4/F5：从 PlayerPrefs 回填播放三行（音量行由 SyncSliders 从 CgAudioSys 回填）。
        // 这三行没有「取消回滚」语义 —— 按下即生效即持久化，所以直接读键；
        // 打开设置子页与 Initialize 各调用一次，保证 UI 恒等于持久化状态。
        public void SyncPlaybackPrefs()
        {
            if (IsHeadless || fpsImages.Count == 0) return;
            int idx = Array.IndexOf(FpsChoices, SnapFps(PlayerPrefs.GetInt(PrefFps, DefaultFps)));
            SetFpsSelected(idx < 0 ? 1 : idx);   // 兜底索引 1 = 默认 60
            SetClickAdvUi(PlayerPrefs.GetInt(PrefClickAdv, DefaultClickAdv) != 0);
            SetAutoPlayUi(PlayerPrefs.GetInt(PrefAutoPlay, DefaultAutoPlay) != 0);
            SetNoAutoTextlessCgUi(PlayerPrefs.GetInt(PrefNoAutoTextlessCg, DefaultNoAutoTextlessCg) != 0);
            SetDebugUi(PlayerPrefs.GetInt(PrefDebug, DefaultDebug) != 0);
        }

        // 帧率三段按钮的统一落点（Button.onClick 与冒烟共用）：更新选中态 → 通知 Bootstrap。
        // 立即应用 targetFrameRate 与 PlayerPrefs 持久化都在回调里（CgPlayerBootstrap.SetTargetFps）。
        public void PressFpsButton(int i)
        {
            if (building || i < 0 || i >= FpsChoices.Length) return;
            SetFpsSelected(i);
            Debug.Log($"[TKFM] [home] 帧率档位 -> {FpsChoices[i]}");
            OnFpsChanged?.Invoke(FpsChoices[i]);
        }

        void SetFpsSelected(int idx)
        {
            fpsSelected = idx;
            for (int i = 0; i < fpsImages.Count; i++)
            {
                bool on = i == idx;
                // 选中 = UIbtn_089 蓝胶囊 + 白字；未选中 = UIbtn_089a 白胶囊 + #4F4C72 深字。
                // 真值（UI_Option/FpsBox typetree，fps_toggle_probe.json）：Btn_0 选中键
                // UILabel 白(1,1,1)、Btn_1/2 未选 #4F4C72；silver/蓝胶囊换图见
                // 「静音模式 ON 序列化为 UIbtn_089」。颜色全在 sprite 里，Image.color 恒白
                //（StylePill 保证），不再用 tint 把白图染蓝/改浅底。
                if (fpsImages[i] != null)
                    StylePill(fpsImages[i], on, FpsPillH);
                if (i < fpsTexts.Count && fpsTexts[i] != null)
                    fpsTexts[i].color = on ? Color.white : PillDeepColor;
            }
        }

        // 「自动时点击推进」开关的统一落点：翻转 UI 态 → 通知 Bootstrap
        //（立即写 Runner.ClickAdvancesInAuto + 持久化，见 CgPlayerBootstrap.SetClickAdvancesInAuto）。
        public void PressClickAdvToggle()
        {
            if (building) return;
            SetClickAdvUi(!clickAdvOn);
            Debug.Log($"[TKFM] [home] 自动时点击推进 -> {(clickAdvOn ? "ON" : "OFF")}");
            OnClickAdvanceChanged?.Invoke(clickAdvOn);
        }

        void SetClickAdvUi(bool on)
        {
            clickAdvOn = on;
            // ON = 蓝胶囊 pillOn(UIbtn_089) + 白字；OFF = 白胶囊 pillOff(UIbtn_089a) + 深字
            //（别接反；颜色全在 sprite，文字色规则与 F3 一致：ON 白 / OFF #4F4C72）。
            if (clickAdvBg != null) StylePill(clickAdvBg, on, PillShowH);
            if (clickAdvText != null)
            {
                clickAdvText.text = on ? "ON" : "OFF";
                clickAdvText.color = on ? Color.white : PillDeepColor;
            }
        }

        // F5「CG自动播放」开关的统一落点：翻转 UI 态 → 通知 Bootstrap
        //（持久化到 PrefAutoPlay，生效时机 = 下一次选剧本起播，见 CgPlayerBootstrap.SetAutoPlayOnStart）。
        public void PressAutoPlayToggle()
        {
            if (building) return;
            SetAutoPlayUi(!autoPlayOn);
            Debug.Log($"[TKFM] [home] CG自动播放 -> {(autoPlayOn ? "ON" : "OFF")}");
            OnAutoPlayChanged?.Invoke(autoPlayOn);
        }

        void SetAutoPlayUi(bool on)
        {
            autoPlayOn = on;
            if (autoPlayBg != null) StylePill(autoPlayBg, on, PillShowH);
            if (autoPlayText != null)
            {
                autoPlayText.text = on ? "ON" : "OFF";
                autoPlayText.color = on ? Color.white : PillDeepColor;
            }
        }

        // 无文本 CG 展示门不自动播放开关的统一落点：翻转 UI 态 → 通知 Bootstrap
        //（立即写 Runner.NoAutoInTextlessCg + 持久化，见 CgPlayerBootstrap.SetNoAutoInTextlessCg）。
        public void PressNoAutoTextlessCgToggle()
        {
            if (building) return;
            SetNoAutoTextlessCgUi(!noAutoTextlessCgOn);
            Debug.Log($"[TKFM] [home] CG展示不自动播放 -> {(noAutoTextlessCgOn ? "ON" : "OFF")}");
            OnNoAutoTextlessCgChanged?.Invoke(noAutoTextlessCgOn);
        }

        void SetNoAutoTextlessCgUi(bool on)
        {
            noAutoTextlessCgOn = on;
            if (noAutoTextlessCgBg != null) StylePill(noAutoTextlessCgBg, on, PillShowH);
            if (noAutoTextlessCgText != null)
            {
                noAutoTextlessCgText.text = on ? "ON" : "OFF";
                noAutoTextlessCgText.color = on ? Color.white : PillDeepColor;
            }
        }

        // 「调试模式」开关的统一落点：翻转 UI 态 → 通知 Bootstrap
        //（打开/关闭 HUD + 调试加速，持久化到 PrefDebug，见 CgPlayerBootstrap.SetDebugMode）。
        public void PressDebugToggle()
        {
            if (building) return;
            SetDebugUi(!debugOn);
            Debug.Log($"[TKFM] [home] 调试模式 -> {(debugOn ? "ON" : "OFF")}");
            OnDebugChanged?.Invoke(debugOn);
        }

        void SetDebugUi(bool on)
        {
            debugOn = on;
            if (debugBg != null) StylePill(debugBg, on, PillShowH);
            if (debugText != null)
            {
                debugText.text = on ? "ON" : "OFF";
                debugText.color = on ? Color.white : PillDeepColor;
            }
        }

        // ================================================================ 数据小节（导入/更新游戏包数据）

        // 「导入/更新」按钮的统一落点（Button.onClick 与冒烟共用）：
        // 注入了 OnDataImportRequested 就交给外部（冒烟拦截），否则起内置导入流程。
        // 流程进行中不重复拉起（覆盖层全屏，正常点不到按钮，防的是脚本/连点）。
        public void PressDataImport()
        {
            if (building) return;
            Debug.Log("[TKFM] [home] 导入/更新游戏数据包");
            if (OnDataImportRequested != null)
            {
                OnDataImportRequested();
                return;
            }
            StartDataImportFlow();
        }

        void StartDataImportFlow()
        {
            if (IsHeadless || dataFlowRunning) return;
            dataFlowRunning = true;
            StartCoroutine(CgUpdateImportFlow.Run(data,
                s => Debug.Log("[TKFM] [home] " + s),
                () => dataFlowRunning = false));
        }

        Vector2 lastScreen;
        void Update()
        {
            // 分辨率变化后重新切 9-slice（窗口拉伸时边框不变形，同 CgSettingsUi）
            var s = new Vector2(Screen.width, Screen.height);
            if (s == lastScreen) return;
            lastScreen = s;
            if (Visible) ApplySlicing();
        }

        // 9-slice 的切片宽度按「控件尺寸 / 游戏设计尺寸」等比缩放，与 CgSettingsUi.SliceTo 同一口径。
        // sprite 以 PPU=100 创建，Image.pixelsPerUnitMultiplier 取 100k 时，上屏边框像素正好是
        // m_Border*k（k = min(宽比, 高比)，只缩竖不缩横会把内容区挤成 0）。
        void ApplySlicing()
        {
            if (panelGo == null) return;
            Canvas.ForceUpdateCanvases();
            // 嵌套布局组（Content → Rows → 按钮）一次重建只能算完外层，子级要等下一帧；
            // 连推两遍，保证首帧就是最终版式（CgSettingsUi.ApplySkinSlicing 同款）。
            if (settingsPanelGo != null && settingsRoot.activeSelf)
            {
                var content = settingsPanelGo.transform.Find("Content") as RectTransform;
                if (content != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                    if (rowsGo != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)rowsGo.transform);
                    if (playbackRowsGo != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)playbackRowsGo.transform);
                    LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                }
                SliceTo(settingsPanelGo.GetComponent<Image>(), PanelDesignW, PanelDesignH);
            }
            SliceTo(panelGo.GetComponent<Image>(), PanelDesignW, PanelDesignH);
            ApplyPillSlicing();   // 胶囊按钮的 9-slice 乘数随控件尺寸重算（窗口拉伸/画布重建后）
        }

        // 胶囊按钮的 pixelsPerUnitMultiplier 只跟显示高有关（StylePill/PillMultiplier 口径），
        // 布局重建后 rect.height 可能变（如画布尺寸变化），这里按实际高度刷新一遍。
        void ApplyPillSlicing()
        {
            Canvas.ForceUpdateCanvases();
            for (int i = 0; i < fpsImages.Count; i++)
                if (fpsImages[i] != null) fpsImages[i].pixelsPerUnitMultiplier = PillMultiplier(fpsImages[i].rectTransform.rect.height);
            if (clickAdvBg != null) clickAdvBg.pixelsPerUnitMultiplier = PillMultiplier(clickAdvBg.rectTransform.rect.height);
            if (autoPlayBg != null) autoPlayBg.pixelsPerUnitMultiplier = PillMultiplier(autoPlayBg.rectTransform.rect.height);
            if (noAutoTextlessCgBg != null) noAutoTextlessCgBg.pixelsPerUnitMultiplier = PillMultiplier(noAutoTextlessCgBg.rectTransform.rect.height);
            if (debugBg != null) debugBg.pixelsPerUnitMultiplier = PillMultiplier(debugBg.rectTransform.rect.height);
        }

        /// <summary>
        /// 把首页画布（当前应处于「设置子页打开」态）渲染成一张 PNG 供人眼比对胶囊样式。
        /// 与 CgSettingsUi.CapturePng 同款：临时切 WorldSpace + 1:1 正交相机把版式钉在 w×h，
        /// 抓完还原 Overlay + Scaler。edit-mode 无 PlayerLoop，全程同步。
        /// 冒烟对这张 PNG 只做像素统计（不查看内容）。
        /// </summary>
        public bool CapturePng(string path, int w, int h,
                               out Color32[] pixels, out Dictionary<string, Rect> pillRects)
        {
            pixels = null;
            pillRects = new Dictionary<string, Rect>();
            if (canvasGo == null || !Visible) return false;
            var canvas = canvasGo.GetComponent<Canvas>();
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            var crt = (RectTransform)canvasGo.transform;

            var camGo = new GameObject("CgHomeCaptureCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
            cam.orthographic = true;
            cam.orthographicSize = h / 2f;           // 1 canvas unit = 1 px
            cam.transform.position = new Vector3(0, 0, -100f);
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 1000f;

            var prevMode = canvas.renderMode;
            var prevCam = canvas.worldCamera;
            var prevSize = crt.sizeDelta;
            var prevPos = crt.localPosition;
            bool prevScaler = scaler != null && scaler.enabled;

            if (scaler != null) scaler.enabled = false;
            canvas.renderMode = RenderMode.WorldSpace;
            crt.SetParent(null, false);
            crt.sizeDelta = new Vector2(w, h);
            crt.localPosition = Vector3.zero;
            Canvas.ForceUpdateCanvases();
            ApplySlicing();          // 钉尺寸后重算全部 9-slice（面板 + 胶囊）

            // 画布被钉成 W×H 的 WorldSpace 这一刻取按钮矩形（供冒烟按中心区采样像素）。
            // 必须在还原 Overlay 之前取，否则量到的是 batchmode 屏幕尺寸下的另一套版式。
            pillRects = CapturePillRects(w, h);

            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            pixels = tex.GetPixels32();

            bool ok = true;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [home] 截图失败: " + e.Message); ok = false; }

            cam.targetTexture = null;
            DestroyNow(tex); DestroyNow(rt); DestroyNow(camGo);
            crt.SetParent(transform, false);
            crt.sizeDelta = prevSize;
            crt.localPosition = prevPos;
            canvas.renderMode = prevMode;
            canvas.worldCamera = prevCam;
            if (scaler != null) scaler.enabled = prevScaler;
            Canvas.ForceUpdateCanvases();
            ApplySlicing();
            return ok;
        }

        // 画布处于「钉死 w×h 的 WorldSpace」时，把 5 枚胶囊按钮的矩形量成
        // 「画布左上角为原点、y 向下」的像素 Rect（与 GetPixels32 的行序一致）。
        Dictionary<string, Rect> CapturePillRects(int w, int h)
        {
            var d = new Dictionary<string, Rect>();
            void Add(string key, Image img)
            {
                if (img == null) return;
                var rt = img.rectTransform;
                var corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                // 画布 pivot=0.5,0.5、localScale=1、position=0 → 世界坐标原点在画布中心，
                // corners[0]=左下、corners[2]=右上。换算到左上角原点（y 向下）。
                float x0 = corners[0].x + w / 2f;
                float y0 = h / 2f - corners[2].y;   // corners[2].y = 上边缘（最大 y）
                d[key] = new Rect(x0, y0, rt.rect.width, rt.rect.height);
            }
            for (int i = 0; i < fpsImages.Count; i++) Add("fps" + i, fpsImages[i]);
            Add("clickAdv", clickAdvBg);
            Add("autoPlay", autoPlayBg);
            Add("noAutoTextlessCg", noAutoTextlessCgBg);
            Add("debug", debugBg);
            return d;
        }

        static void SliceTo(Image img, float designW, float designH)
        {
            if (img == null || img.sprite == null) return;
            var r = img.rectTransform.rect;
            if (r.width <= 1f || r.height <= 1f) return;
            float k = Mathf.Min(r.width / designW, r.height / designH);
            img.pixelsPerUnitMultiplier = Mathf.Max(0.01f, 100f * k);
        }

        // ---- 胶囊按钮专用 9-slice（UI_Option / UIbtn_089 口径）----
        // 上屏边框 = sprite.border / pixelsPerUnitMultiplier（sprite PPU=100、canvas
        // referencePixelsPerUnit=100）。让左右 136 饰件区随显示高 showH 等比缩放：
        //   border_UIpx = 136 * showH/108  →  pixelsPerUnitMultiplier = 108/showH。
        // 与 SliceTo 同一套「设计尺寸 / 显示尺寸」推导，但这里只按高度一个维度（胶囊是
        // 左右饰件固定、中段横向拉伸，宽度由布局给，不需要 min(宽比,高比)）。
        static float PillMultiplier(float showH)
        {
            // 108 = PillDesignH；showH<=1 时钳到 0.01 防除零（ApplySlicing 早退已挡掉 0 高控件）
            return Mathf.Max(0.01f, PillDesignH / Mathf.Max(1f, showH));
        }

        // 给一枚胶囊 Image 上 sprite、切 Sliced、设 pixelsPerUnitMultiplier。
        // 实例方法（Get() 走本实例的 spriteCache）：冒烟会同时建 4 个 CgHomeUi，
        // 不能用静态委托桥接把各实例的贴图缓存串到一起（否则先销毁的实例会带走别人的 sprite）。
        // on=true → pillOn(蓝/UIbtn_089)，false → pillOff(白/UIbtn_089a)。
        void StylePill(Image img, bool on, float showH)
        {
            if (img == null) return;
            img.sprite = Get(on ? "pillOn" : "pillOff");
            img.type = Image.Type.Sliced;
            img.color = Color.white;                 // 不再用纯色填充改蓝/浅底，颜色全在 sprite 里
            img.pixelsPerUnitMultiplier = PillMultiplier(showH);
        }

        // Text 版式：原版 108 高基准下 Text 高 80、y 偏移 +5；换算到实际显示高 showH，
        // 用锚点比例定位（高 = 80/108*showH，y = 5/108*showH），与按钮宽解耦。
        static void AnchorPillText(RectTransform rt, float showH)
        {
            rt.anchorMin = new Vector2(0, 0.5f); rt.anchorMax = new Vector2(1, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(0, PillTextHFrac * showH);
            rt.anchoredPosition = new Vector2(0, PillTextYFrac * showH);
        }

        // ================================================================ 验收接口
        /// <summary>
        /// 胶囊按钮的验收探针（2026-11-15 UI_Option 样式补全冒烟用）。
        /// 字段全部取自真实控件，不做目测：sprite 名 / 类型 / color / 边框 / 实际矩形 / 文字色。
        /// 出处：UI_Option typetree（work/tmp/fps_toggle_probe/fps_toggle_probe.json）。
        /// </summary>
        public class PillProbe
        {
            public string SpriteName;       // "pillOn" / "pillOff"（Get 给 sprite 起的名）
            public Image.Type ImgType;
            public bool IsWhiteTint;        // Image.color == Color.white（颜色在 sprite 里，不靠 tint）
            public Vector4 Border;          // sprite.border（应 = (136,0,136,0)）
            public float Multiplier;        // pixelsPerUnitMultiplier（应 = 108/显示高）
            public float Width, Height;     // RectTransform.rect 实际宽高
            public Color TextColor;
            public string Text;
            public float TextH, TextY;      // Text 的高与 y 偏移（108 基准换算后的实际值）
            public float BorderUiPx => Border.x / Multiplier + Border.z / Multiplier;  // 左右换算后的 UI px 合计
        }

        static PillProbe Probe(Image img, Text txt)
        {
            var p = new PillProbe();
            if (img != null)
            {
                p.SpriteName = img.sprite != null ? img.sprite.name : "";
                p.ImgType = img.type;
                p.IsWhiteTint = img.color == Color.white;
                p.Border = img.sprite != null ? img.sprite.border : Vector4.zero;
                p.Multiplier = img.pixelsPerUnitMultiplier;
                var r = img.rectTransform.rect;
                p.Width = r.width; p.Height = r.height;
            }
            if (txt != null)
            {
                p.TextColor = txt.color;
                p.Text = txt.text;
                var tr = txt.rectTransform;
                p.TextH = tr.rect.height;
                p.TextY = tr.anchoredPosition.y;
            }
            return p;
        }

        /// <summary>F3 三段按钮各自的胶囊探针（按 30/60/120 顺序）。</summary>
        public PillProbe FpsPill(int i) =>
            i >= 0 && i < fpsImages.Count ? Probe(fpsImages[i], i < fpsTexts.Count ? fpsTexts[i] : null) : null;
        /// <summary>F4「自动时点击推进」开关胶囊探针。</summary>
        public PillProbe ClickAdvPill() => Probe(clickAdvBg, clickAdvText);
        /// <summary>F5「CG自动播放」开关胶囊探针。</summary>
        public PillProbe AutoPlayPill() => Probe(autoPlayBg, autoPlayText);
        /// <summary>「CG展示不自动播放」开关胶囊探针。</summary>
        public PillProbe NoAutoTextlessCgPill() => Probe(noAutoTextlessCgBg, noAutoTextlessCgText);
        /// <summary>「调试模式」开关胶囊探针。</summary>
        public PillProbe DebugPill() => Probe(debugBg, debugText);

        // 验收用：9-slice 实际用的 pixelsPerUnitMultiplier（应随控件尺寸等比变化）
        public Dictionary<string, float> SliceMultipliers()
        {
            var d = new Dictionary<string, float>();
            Canvas.ForceUpdateCanvases();
            var pi = panelGo != null ? panelGo.GetComponent<Image>() : null;
            if (pi != null) d["homePanel"] = pi.pixelsPerUnitMultiplier;
            var si = settingsPanelGo != null && settingsRoot.activeSelf ? settingsPanelGo.GetComponent<Image>() : null;
            if (si != null) d["settingsPanel"] = si.pixelsPerUnitMultiplier;
            return d;
        }

        // 验收用：设置子页纵向版式是否完整落在设置面板内（2026-12-19 加第 5 行后的溢出守卫）：
        // 播放小节 5 行完整在面板内、底部按钮条完整在面板内、且二者不重叠。
        public bool SettingsLayoutFits(out string detail)
        {
            detail = "";
            if (settingsPanelGo == null || playbackRowsGo == null) return false;
            Canvas.ForceUpdateCanvases();
            var prt = (RectTransform)settingsPanelGo.transform;
            LayoutRebuilder.ForceRebuildLayoutImmediate(prt.Find("Content") as RectTransform);
            Canvas.ForceUpdateCanvases();
            Vector3[] pc = new Vector3[4], bc = new Vector3[4], bb = new Vector3[4];
            prt.GetWorldCorners(pc);
            ((RectTransform)playbackRowsGo.transform).GetWorldCorners(bc);
            var bottom = prt.Find("Content/Bottom") as RectTransform;
            if (bottom == null) return false;
            bottom.GetWorldCorners(bb);
            bool playbackIn = bc[0].y >= pc[0].y - 0.5f && bc[2].y <= pc[2].y + 0.5f
                              && bc[0].x >= pc[0].x - 0.5f && bc[2].x <= pc[2].x + 0.5f;
            bool bottomIn = bb[0].y >= pc[0].y - 0.5f && bb[2].y <= pc[2].y + 0.5f;
            bool noOverlap = bc[0].y >= bb[2].y - 0.5f;
            detail = $"panelY=[{pc[0].y:F1},{pc[2].y:F1}] playbackY=[{bc[0].y:F1},{bc[2].y:F1}] "
                   + $"bottomY=[{bb[0].y:F1},{bb[2].y:F1}] in={playbackIn}/{bottomIn} noOverlap={noOverlap}";
            return playbackIn && bottomIn && noOverlap;
        }

        // 验收用：画布/首页面板/设置面板的 rect（canvas 单位，不随屏幕 DPI 变）
        public Dictionary<string, Rect> LayoutRects()
        {
            var d = new Dictionary<string, Rect>();
            Canvas.ForceUpdateCanvases();
            void Add(string k, GameObject go)
            {
                if (go == null) return;
                var r = ((RectTransform)go.transform).rect;
                d[k] = new Rect(r.x, r.y, r.width, r.height);
            }
            Add("canvas", canvasGo);
            Add("homePanel", panelGo);
            if (settingsRoot != null && settingsRoot.activeSelf) Add("settingsPanel", settingsPanelGo);
            if (rowsGo != null) Add("rows", rowsGo);
            return d;
        }

        // ================================================================ 工具（CgSettingsUi 同款）
        GameObject Panel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = true;
            return go;
        }

        Text NewText(string name, Transform parent, Font f, int size, Color color, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = f;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        GameObject MakeSkinButton(string name, Transform parent, string spriteKey,
                                  string label, float h, float w, Action onClick)
        {
            var go = Panel(name, parent, Color.white);
            var img = go.GetComponent<Image>();
            img.sprite = Get(spriteKey);
            img.type = Image.Type.Simple;     // 丝带按钮整图拉伸，不做 9-slice（见 BuildSettingsPage 注释）
            AddLayout(go, h, w);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            var t = NewText("Text", go.transform, font, 32,
                            C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            t.text = label;
            Stretch((RectTransform)t.transform);
            return go;
        }

        // 程序生成圆角白块（32x32，圆角 15）做 9-slice：轨道/填充两端是圆的。
        // 胶囊 = 左半圆 + 中段 + 右半圆（整张圆角图 9-slice 会压成楔形，CgSettingsUi 同款结论）。
        void MakeCapsule(RectTransform parent, Color color, float h)
        {
            var circle = CircleSprite();
            for (int i = 0; i < 2; i++)
            {
                var cap = Panel(i == 0 ? "CapL" : "CapR", parent, color);
                var ci = cap.GetComponent<Image>();
                ci.sprite = circle; ci.type = Image.Type.Simple; ci.raycastTarget = false;
                var crt = (RectTransform)cap.transform;
                float ax = i == 0 ? 0f : 1f;
                crt.anchorMin = new Vector2(ax, 0.5f); crt.anchorMax = new Vector2(ax, 0.5f);
                crt.pivot = new Vector2(0.5f, 0.5f);
                crt.sizeDelta = new Vector2(h, h);
                crt.anchoredPosition = new Vector2(i == 0 ? h / 2f : -h / 2f, 0f);
            }
            var mid = Panel("Mid", parent, color);
            var mi = mid.GetComponent<Image>();
            mi.sprite = Get("white"); mi.type = Image.Type.Sliced; mi.raycastTarget = false;
            var mrt = (RectTransform)mid.transform;
            mrt.anchorMin = new Vector2(0, 0.5f); mrt.anchorMax = new Vector2(1, 0.5f);
            mrt.pivot = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(-h, h); mrt.anchoredPosition = Vector2.zero;
        }

        // 程序生成实心圆（16x16），做胶囊两端；Simple 绘制，尺寸由 RectTransform 定
        Sprite CircleSprite()
        {
            if (circleSprite != null) return circleSprite;
            const int n = 16;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    px[y * n + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(r - d + 0.5f) * 255f));
                }
            tex.SetPixels32(px);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply();
            texCache.Add(tex);
            circleSprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 1f, 0,
                                         SpriteMeshType.FullRect);
            circleSprite.name = "circle";
            return circleSprite;
        }

        // 把 child 水平切到 parent 的 [x0,x1] 区间并铺满高度
        static void SliceIn(RectTransform parent, GameObject child, float x0, float x1)
        {
            var rt = (RectTransform)child.transform;
            rt.anchorMin = new Vector2(x0, 0f);
            rt.anchorMax = new Vector2(x1, 1f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static void Anchor(RectTransform rt, Vector2 min, Vector2 max, Vector2 pivot, Vector2 size, Vector2 pos)
        {
            rt.anchorMin = min; rt.anchorMax = max; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
        }

        static void AddLayout(GameObject go, float h, float w = -1f)
        {
            var le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.preferredHeight = h; le.minHeight = h;
            if (w > 0) { le.preferredWidth = w; le.minWidth = w; }
            else { le.preferredWidth = 100f; le.flexibleWidth = 1f; }   // 交给父级均分
        }

        // edit-mode 冒烟用 DestroyImmediate 销毁组件，OnDestroy 里不能用 Destroy
        // （CgGallery/CgLoadingUi 的项目口径）。
        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            foreach (var sp in spriteCache.Values) if (sp != null) DestroyNow(sp);
            foreach (var t in texCache) if (t != null) DestroyNow(t);
            spriteCache.Clear(); texCache.Clear();
            if (canvasGo != null) DestroyNow(canvasGo);
        }
    }
}
