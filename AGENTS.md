# p3895 —— 《天下布魔》CG 播放器 Unity 工程

Unity 2022.3.62f2 工程。两条主线：**TkfmPlayer（CG 播放器，已完成移植与验收）** 与
**TkfmCgProbe（APK 真机渲染探针，已结案）**。 spine-csharp 3.8 运行时随库内嵌。

> 行为规范与逆向结论的**唯一权威**在隔壁工作区：
> `D:/手游文件夹/tkfm/work/player/docs/cg-playback-logic.md` 与 `work/out/unity-cg-player.md`。
> 改播放器行为前先读后者（本文只做工程索引，不复述语义）。

## 一、目录索引

| 路径 | 类型 | 说明 |
|---|---|---|
| `Assets/TkfmPlayer/` | **核心交付** | CG 播放器运行时（12 个 C# 文件，职责见下表；含 2026-11-04 CG 图鉴、2026-11-06 原版对白框）+ `Resources/Fonts/`（游戏原版正文字体） |
| `Assets/Editor/CgPlayerCli.cs` | 工具 | 批处理入口：无头跑剧本 / 抓帧 / **showcase 视频录制**（ffmpeg stdin 管道） |
| `Assets/Editor/CgPlayerProbe.cs` | 工具 | per-op 单测（web 端 probe_cg_ops 的 53 项断言移植），退出码 0 = 全过 |
| `Assets/Editor/CgGallerySmoke.cs` | 工具 | **CG 图鉴 edit-mode 冒烟**：215 角色/621 槽、属性/稀有度/职业筛选、原生预览、真实按钮点击 + 布局矩形断言 |
| `Assets/TkfmPlayer/CgUpdateUnpacker.cs` | 增量更新 **L1**（2026-11-09） | APK 内「选 zip 直接解包」的解包合并层，**纯数据、禁止引用 UnityEditor/UnityEngine**：zip 流式读 → 以 `bundles/` 实际文件为基线差集 → 落地保留 1 字节随机前缀 → 删旧 hash → 修 `manifest.pages[].bundle_file/.bundle` 与 `bundle_index.json` 键 → 写 `filelistdata.txt`/`update_report.json`；缺项（人工挑包漏文件）记 `missing` 不阻塞。方案与事实依据见 `D:/手游文件夹/tkfm/work/out/incremental_1104/APK增量解包方案_2026-11-09.md` |
| `Assets/Editor/CgUpdateUnpackerSmoke.cs` | 工具 | **L1 冒烟**：真实更新包 PlanOnly 差集 + mini zip 落地/索引修复/缺项容错/幂等，30 项全过 |
| `Assets/TkfmPlayer/CgUpdateRuntimeProbe.cs` | 工具 | **L1/L2 真机验证探针**（`#if DEVELOPMENT_BUILD`，release 不编译）：启动后扫描 `ResolveDataRoot()/update_probe/*.zip`，自动跑 Plan/Apply + 页索引重建并写 `result.json`；用于在 MuMu/真机验证 IL2CPP 下 `System.IO.Compression`/`AssetBundle.LoadFromMemory` 可用性，无 zip 时静默返回 |
| `Assets/TkfmPlayer/CgUpdateIndexer.cs` | 增量更新 **L2a 页索引**（2026-11-09） | 读更新包里 `cg<5位>_assets_all_*` 的 CG 页 bundle → `AssetBundle.LoadFromMemory` → 按 prefab 名做页 key → Spine `SkeletonDataAsset.GetSkeletonData` 取 animations/skins → 补进 `manifest.pages`。**关键口径**：`node_scale` = SkeletonAnimation 所在 "CG" 节点 localScale（不是 prefab 根，根恒为 1）；`skeleton_scale` 恒 0.01；bounds 要除以 `SkeletonDataAsset.scale`(0.01) 才是 PC 的像素口径。幂等（已有 key 跳过） |
| `Assets/Editor/CgUpdateIndexerSmoke.cs` | 工具 | **L2a 冒烟**：新页 4 个（cg12161/62/71/72）+ **已有页 cg11061 重建回归**（node_scale=12、animations/skins 集合与 PC 完全一致）+ bounds 对齐 + 幂等，47 项全过 |
| `Assets/TkfmPlayer/CgUpdateImportFlow.cs` | 数据包导入/更新 **L3 入口**（2026-11-14；11-15 接管线） | 首页设置页「游戏数据包 → 导入/更新」编排：SAF 选 zip（`TkfmTreePickerActivity` mode=zip）→ `Inspect` 分派（含 manifest.json = **完整包**解压备份换入 filesDir/playerdata；否则 = **更新包** Plan + Apply(landExtras) 合并进 ResolveDataRoot）→ **设备端解析管线 RunPipeline（两条分支结尾都跑；数据根缺失 = 原始数据首次导入 bootstrap：空目录全落地 → 管线生成全部数据）** → 结果页「重启生效」→ 清暂存。解包/解压在工作线程防 ANR（进度 volatile 快照轮询，long 计数用 `Volatile.Read`）。设计见 `D:/手游文件夹/tkfm/work/out/settings_import_2026-11-14.md` |
| `Assets/TkfmPlayer/Import/CgSavgParser.cs` | **设备端解析管线 P1**（2026-11-15） | savg 反汇编 → `scripts/savg<id>.json` + `avgdata.json`（尾部 dataVer/particleAy/actorClothAy）。**剧本身份 = savg 资产名**（bundle 里 12 个 TextAsset 头部 avgID 与资产名错位成链，按头部命名会撞文件；PC avg_scripts.json 键用头部 avgID 是历史口径）。footer = 命令流结束到文件尾 hex（在 dataVer 段解析**之前**截）。纯 C# 无 UnityEngine |
| `Assets/TkfmPlayer/Import/CgPacketTables.cs` | **P3/P4 PacketData 表解析**（2026-11-15） | TextData（u32 count + {u32 id, u16 len, utf8}）/CharacterStr/Character_C（55B 定长）/Femdom_C（角色行 + 38B 房间行按 roomID 连接）/FemdomStr（talkStr 靠"下一房间头"启发式定界）。与 PC 产物逐字段对账 100% |
| `Assets/TkfmPlayer/Import/CgGalleryBuilder.cs` | **P2/P4**（2026-11-15） | op16 扫描（page_scripts：主页面 args[7]==1 优先，无则 cat=cg 最小号）+ gallery.json v2 组装（build_gallery.py 同口径）。`RefreshPaths` = P9 落盘后按 File.Exists 复核 preview/portrait |
| `Assets/TkfmPlayer/Import/CgDevicePipeline.cs` | **管线编排器**（2026-11-15） | 扫族自检（缺家族只禁能力不拒绝）→ L2a 增量页索引 → P1 → 表解析 → 图像计划 → P2/P4 组装（worker）→ P6 音频名表（`<bundleFile>/<assetName>`、时长 0 = 装载后取；【P4② 2026-11-18】OpenBundleAssetNames = LoadFromStream 免整包读入 + 逐包回退 + audio_ms 计时入 report，Crc32File 64KiB 缓冲；文本表【P3】只落盘 TextLang="sc" 一种语言，换语言=重导）→ manifest 合并 → P8/P9 GPU 导出（每帧限量）→ P7 UI 就位 → pipeline_report/state。`RunWrapped`+`Flatten` 手动泵嵌套协程（编辑器冒烟可脱离 StartCoroutine 驱动） |
| `Assets/TkfmPlayer/Import/CgUiSpriteExporter.cs` | **P7 UI 素材就位**（2026-11-15） | **种子复制**而非现场解析：uis bundle 容器条目只有 prefab，图集/Sprite 是无容器内嵌对象，Unity 运行时 API 拿不到（CgUisProbe 实证）→ PC export_ui_*.py 产物（391KB）内置 `Resources/UiSeed/{ui,gallery_ui}/*.bytes`，管线复制到 dataRoot/ui 与 gallery/ui。uis 升版 = 重跑 PC 四脚本 + 更新种子 |
| `Assets/Editor/CgDevicePipelineSmoke.cs` | **管线验收冒烟**（2026-11-15） | tkfm.zip 按家族抽 127 包建 device dataRoot → 跑全管线 → 与 PC 产物逐字段对账（savg 2262 共有 100% / avgdata / text 单语言（P3：sc 全字典 100% + jp/tc/en/kr 不落盘 + charnames 5 语言） / gallery 212 角色·621 CG 全字段 / avgbg 166 / 音频名表格式）——当前 ALL PASS（77s 含图像）。配套一次性探针 CgSavgProbe/CgTexProbe/CgUisProbe。**交付文档：`D:/手游文件夹/tkfm/work/out/device_import_pipeline_2026-11-15.md`** |
| `Assets/Editor/CgUpdateImportSmoke.cs` | 工具 | **L3 冒烟（42 项，全临时目录自造数据，不依赖真机包）**：DetectTopPrefix 布局识别 / 更新包 extras 落地·manifest 改写·垃圾跳过·幂等 / 完整包解压换入·备份清理·幂等·根级布局 / 首页「游戏数据包」行 UI 与点击注入 |
| `Assets/Editor/CgSettingsSmoke.cs` | 工具 | **设置弹窗 edit-mode 冒烟**：皮肤/面板 80% 高/5 轨 Slider/音量传播/静音/取消回滚/确定持久化/回到图鉴/9-slice 比例/按钮文字单行，并渲染 `out/settings_unity.png` 供人眼比对 |
| `Assets/Editor/CgFfCameraAudit.cs` | 工具 | **快进一致性体检**：同一剧本分别按"正常自动播放"与"快进"跑完，逐指令记录状态并比对 —— 镜头不得新增"到不了目标"、结束时各子系统"还在动"的集合必须一致（相机补间/震动/运动视差、op12 色带·淡化·闪光、op33 遮罩、op61 弹幕、op23 倍速、角色补间、粒子补间）、opCounts 与指令序列与结构项（页面/动画/皮肤/op25 硬关/endKind）一致、最后一句正文不被截断、推进门确实被压缩、退出快进还原 auto。默认 8 个特征剧本 × 8 项 = 64 项 |
| `Assets/Editor/CgDialogSmoke.cs` | 工具 | **对白框/已播放剧本/自动/跳过/下拉隐藏 edit-mode 冒烟（57 项）**：原版 sprite 与字体、1242 版式（正文宽/字号/换行行数/名字色）、说话人解析、三键行为、日志面板与模态冻结、SKIP 的资源卸载、**下拉隐藏状态机 14 项**（阈值 -200、0.2s 线性位移、auto/快进不强制显示、点击恢复不推进、剧本边界重置），并把画布钉成 720×1600 后渲染 `out/dialog_smoke/dialog_box.png`、`log_panel.png` 做像素断言 |
| `Assets/Editor/CgHomeSmoke.cs` | 工具 | **首页 edit-mode 冒烟（含 F3/F4/F5）**：3 按钮/标题/画布层级、OpenGallery 回调、4 轨音量（即时生效/确定持久化/取消回滚）、F3 帧率三段、F4 自动时点击推进（回调/持久化/回填/Runner 推进门）、F5 CG自动播放（默认 OFF/回调/持久化/回填/`PendingAutoStart` 起播钩子 + 反例）、角色鉴赏按钮触发 viewer 回调（横幅 Toast 已删）、Headless 不建画布 |
| `Assets/TkfmPlayer/CgCharaViewerUi.cs` | **角色鉴赏 demo**（2026-11-14） | 首页「角色鉴赏」按钮 → 列表选角色（gallery.json chars，纯文字行）+ spine 待机展示。装载复用 `CgActors`（bundle/材质修复/表情槽/**AVG_Idle 待机**——prefab 自带 "Idle" 会摘表情附件，眼睛消失）；overlay 画布(1050) 不放全屏底图（会盖死 UiCamera 渲的 spine），背景色走 `stage.bgCamera.backgroundColor`（Open 记旧值换深色、Close 还原）；适配 = Renderer bounds 反推 transChar scale/平移（视图内部装载逻辑，不是用户功能）；换角色 = 再 `actors.Load`（内部先销毁旧实例）；bundle 不 Unload（SharedBundles 进程缓存，卸载会毒化播放器侧引用）；编辑态手动泵一帧（`SAnim.Update+LateUpdate`，同 `CgHeadlessSession.Frame`）让 mesh 生成、bounds 可用。明确不做：缩放/移动/换装/暴露度/筛选/图鉴 |
| `Assets/Editor/CgCharaViewerSmoke.cs` | 工具 | **角色鉴赏 edit-mode 冒烟（22 项）**：Open/背景色切换、列表 212=按钮数、选中装载（AVG_Idle/fit 缩放/位置非装载默认屏外点）、切换销毁旧实例、未知 id 安全 no-op、PressBack 回调、关闭释放（bundle 留 SharedBundles）、重开重选、`CapturePng` 出图 `out/chara_smoke/chara_viewer.png` |
| `Assets/TkfmPlayer/CgConfirmPopup.cs` | **可复用确认弹窗**（2026-11-15，任务3） | 原版 `UI_Avg/CanvasSkipMsg` 抽离，SKIP 与首页退出共用。`Create(parent,font,spWhite/spPanel/spCancel/spApply,body,cancelText,okText,onConfirm,onCancel,sortingOrder)` / `CreateFromUiRoot(...)`（按 `dataRoot/ui` 同口径加载 4 张原版图）；自带 `Update()` 用 unscaled 推进暗幕 alpha 0→0.502 与面板 scaleY 0→1.2→1 入场动画、`StepAnimForTest(dt)`；节点层级 `CanvasSkipMsg/SkipDesign/{Mask,Background}` 与 57 项 `SkipXxx` 验收接口全部保留（转发到 `CgDialogUi.skipPopup`） | **复用动机**：`Runner.Dialog` 是 `EnsureDialog()` 懒建，首页阶段为 null，首页退出弹窗不能借用 SKIP 实例；`CgPlayerBootstrap` 另建 `exitConfirm`（文案「是否退出播放器」、sortingOrder=1300），`QuitApp()` 在 `#if UNITY_EDITOR` 只置 `QuitRequestedForTest` 不真退出；`HandleForegroundInput` ① 分支使退出弹窗 Esc 先于 `Loading.Visible` 生效（设置子页 Esc 仍走 `CancelSettings`） |
| `Assets/Editor/CgScreenFitSmoke.cs` | 工具 | **画幅自适应 edit-mode 冒烟（2026-11-15，任务1，20 项）**：`ComputeViewport` 全屏/宽屏/高屏/极端分屏/非法参数、`ApplyScreenFit` 三相机 rect+aspect、连续尺寸变化重排、`InsideView` 黑边、1×1 极窄窗 `ViewportPixels` 兜底 |
| `Assets/Editor/CgCharaShot.cs` | 工具 | **角色鉴赏渲染诊断**：viewer 画布临时切 ScreenSpaceCamera（worldCamera=stage.uiCamera）→ 三相机渲 720×1600 RT 合成出图（`CgVideoRecorder.Capture` 同款）→ `out/chara_smoke/chara_composite.png` 供人眼比对 + 像素统计断言（spine 显示区非背景占比/bbox，避开列表与顶栏；先 `stage.SetAvgBg(0)` 清掉 PausedStart 会话遗留的 initBg，否则 AVG 背景盖住深色底） |
| `Assets/Editor/BundleAB.cs` | 工具·已结案 | 桌面渲染 A/B 对照（rotate:270 / alpha 管线定案用） |
| `Assets/Editor/TkfmApkBuild.cs` `SetAndroidPaths.cs` `DiagNdk*.cs` | 工具 | **探针** APK 构建链（IL2CPP/ARM64；工具链坑见 `../out/apk/` 记录） |
| `Assets/Editor/TkfmPlayerApkBuild.cs` | 工具 | **播放器** APK 构建入口（场景 TkfmPlayer.unity / 开场图鉴、IL2CPP+ARM64+GLES3 优先、默认 Development 以便 run-as 投数据；数据不进 APK，见下） |
| `Assets/TkfmProbe/ProbeRuntime.cs` | 交付·已结案 | APK 真机探针（bundle 解密/prefab/材质双模/数值自检） |
| `Assets/Spine/` | 库 | spine-csharp + spine-unity **3.8**（`Atlas.cs`/`MeshAttachment.cs` 已修补 rotate:270 分支；勿升级） |
| `Assets/StreamingAssets/` | 数据 | cg10009.bundle（原样带 1 字节前缀）+ alpha_tex 直通 PNG（真机探针用） |
| `Assets/link.xml` | 配置 | IL2CPP 裁剪保护（反射用的 Assembly-CSharp 成员） |
| `Packages/manifest.json` | 配置 | 比模板多一条 `com.unity.nuget.newtonsoft-json 3.2.1`（CgData 解析 manifest 用） |
| `Library/` `Logs/` `UserSettings/` | 生成物 | 已 gitignore，删了会由 Unity 重建 |

### TkfmPlayer 文件职责（改代码先对号）

| 文件 | 职责 | 改动高风险点 |
|---|---|---|
| `CgRunner.cs` | execute() 主循环 + 全部 op 分派 + 打字机/推进/自动/快进 + **StartScript 开场应用（D21：PlayMusic(initBgm) + initBg≠0 时 SetAvgBg）** + **说话人 `ResolveSpeaker` / 已播放台词 / `AbortScript` 跳过卸载 / `Modal` 模态冻结 / `VoiceKindOf` 人声路由** | op 语义必须与 web 播放器 `work/player/src/main.js` 逐行对应；阻塞/非阻塞规则在注释里有机器码出处；开场时序出处 d__321.MoveNext @0x21afadc–0x21afc14；说话人分支出处 DoTalk @0x2164f5c（docs §9.1）；**人声只认 `soundID` ∈ {1, ≥100001}，且 `≥100001` 与 CG 内的 `1` 走 3D 槽（`1` 的 3D 还要求 CG 已创建，`≥100001` 门只查 CG 模式）**（`VoiceKindOf`，docs §9.2；语料 0:115818 / 1:27134 / 2..100000:10 不出声 / ≥100001:2969），起播句语音与 op16 切 CG 前都要 `audio.StopVoiceBox()`（真值 `DoTalk @0x21652b0`/`@0x21652fc`、`ShowCGPic @0x216e474`）；**快进 = `Time.timeScale=10` + 强制 auto（真值 set_GoSpeedMode @0x21622EC），不是压 sleep**——旧口径只压缩等待、相机补间照旧 1× 走，实测快进下 83%~93% 镜头指令到不了目标值（docs §10.1 D29）；快进时推进门 `max(1400, 语音+300)` 再单独 ÷3（`FfAdvanceDivisor`，只缩门不动时钟，整段模拟 305.4→183.7s）；**对白 UI 走 `EnsureDialog` 懒建**——`Headless` 是调用方在构造之后用对象初始化器置的，构造期建 UI 会把原版贴图/画布拖进批跑；**F5 起播自动进入 auto 走一次性 `PendingAutoStart`**（RequestScript/CgGallery.Play 置位、StartScript 在 `SetFastForward(false)` 之后消费一次，op7 内部换剧本不置位所以不会覆盖用户手动关掉的 auto，全部带 `!Headless` 守卫） |
| `CgCameraFx.cs` | 相机 rig + 四条独立补间 + 32 种 Ease + mode5 运动视差 + 震动 | op26/20/21/22/27/28 的 mode 边界（0..5 / 0..4）；**越界 = 冻结该通道**（Kill 在 cmp 之前，docs §10.1 D15） |
| `CgPage.cs` | 单页：prefab 实例化、Slot_nn 编号表+装载期硬关、op23/24/25/64/65 | **`FixAllMaterialsInPlace()` 是就地替换**——不要改回"克隆赋回 renderer"（会被 mesh 重建覆盖成品红）；**`RemoveCensorSlotMaterials()`（D24 二次修）是幂等静态方法**，op16 复用路径/角色显示激活后必须重跑（`SkeletonRendererCustomMaterials.OnEnable` 每次激活都会把马赛克槽位材质灌回来）；**初始动画回退 `initial_animation || animations[0]`（2026-11-08 对齐 web main.js:788，unity-cg-player.md §14.1）**——152 页 initial_animation=""（如 cg10401），删了回退就停 setup pose"退化成图片"；**`SetupPageBackgrounds()`（11-08 二次修，§15）把 Background* 节点接回 CG 相机世界**——页背景必须随 op22/28 相机 roll 转（游戏=一个相机渲染 spine+四边形），别改回 bgCamera 精灵方案（那是"角色转背景不转"的病因）；z>0 四边形 renderQueue=2000 防 contain 取景距离排序盖住人物 |
| `CgStage.cs` | 三相机分层、背景/遮罩精灵、bundle 加载（剥前缀）、抓帧、**画幅自适应 ScreenFit** | **画面等比适配（2026-11-09）**：真机屏幕≠20:9 时，三相机 `rect` 收进等比居中的画面区、四边由 `FitClearCamera` 涂黑，`aspect` 必须显式钉成 `ViewW/ViewH`（Unity 默认按整屏比例算，与 rect 无关，不钉就是全要素拉伸）；`ScreenFit` 仅 `CgPlayerBootstrap` 非无头时开启，切画幅/屏幕尺寸变化要重算，**抓帧 RT 用 `Begin/EndOffscreen` 临时满视口**（web 口径 = `main.js layoutStage()`）；op33 遮罩要 `FitMask()` 铺满；`Censors` 节点禁用逻辑（Background* 不在此禁用，见 CgPage.SetupPageBackgrounds）；**页背景已移出 bgCamera**（2026-11-08 二次修，unity-cg-player.md §15）——`SetPageBackground` 只剩清旧精灵的职责，avgBg(op9)/op33 遮罩仍在 BgCamera（游戏里它们是 UI 层不随相机转） |
| `CgEffects.cs` | op12 全 mode、op33 补间、op61 弹幕 | 2/3→13/15 归一化；Out 组阻塞、In 组不阻塞 |
| `CgAudioSys.cs` | op10 BGM / op1 语音 / op11/29/30/31 + **人声两个单槽 `voiceSource`/`voice3DSource`（真值 `mVoiceBox 0x180` / `m3DVoiceBox 0x188`）+ `StopVoiceBox()` + 快进静音 `SpeedMode`** + **`StopEverything()`（换剧本/跳过：BGM+循环轨+单发+人声全停，并递增 `gen` 作废在途的异步加载）** | headless 只记账（Enabled=false）；语音时长用 manifest 实测值；**【P6 设备端音频名表（2026-11-15）】manifest.audio 的 `<bundleFile>/<assetName>` 条目（时长恒 0）走 `LoadClipFromBundle`（LoadAsset 后 `Unload(false)` 保留 clip），装载后 `CgData.CacheDuration` 回填 + `voiceActiveUntil` 真值延长；CgRunner.DoTalk 在打字完成后补取时长再算推进门；****任何"协程加载完再起播"的回调都必须带 `g != gen` 守卫**，否则跳过剧本后还能听见刚跳掉那句的语音；人声两槽**另有槽级请求号 `voiceReq2D`/`voiceReq3D`**（`StopVoiceBox` 一并前进）——异步加载乱序落地时按过期**丢弃**，回调里不能掐槽 occupant（旧句未缓存、新句缓存命中同步起播时，旧句完成回调会把新句杀掉让旧句复活，2026-11-07 审查修）；**同时只允许一段人声**：`PlayVoice`/`PlayVoice3D` 起播前先掐自己槽里的上一条（真值 `DoTalk @0x21652b0`/`@0x21652fc` 先调 `StopVoiceBox @0x216d2c0`，docs §9.2）——旧实现每句新建音源不管旧的，正常播放会叠音，那条结论是错的；**快进不出声**：`SpeedMode` 下直接返回时长不建音源（真值 `PlayVoice @0x216d654` 的 `mGoSpeedMode` 早退），语音时长仍要返回，否则推进门会塌；**已知同类隐患（未修，2026-11-07 审查记录）**：`PlayBgm` 与 `PlayLoopInternal` 的 LoadClip 回调存在同款"乱序落地杀掉新槽"竞态——旧 BGM/循环轨未缓存（异步下载）而新的一条缓存命中同步起播时，旧请求的完成回调会破坏新槽（BGM：`bgmSource = NewSource(...)` 直接覆盖引用，旧音源泄漏且照播 = 双 BGM；循环轨：`StopLoopInternal(key)` 把新槽掐掉），触发条件苛刻（同剧本两条不同 BGM/循环轨背靠背且前者未缓存），修法同人声两槽的槽级请求号 |
| `CgData.cs` | manifest/剧本/文本/音频索引 + **`charnames_<lang>.json` 角色名表（`GetCharName`，50000/10000 双号段互查）** | 剧本 JSON 是 `[i, op, [args...]]`；数据目录定位顺序 env → 文件 → 默认路径；名字表随 `LoadText(lang)` 换语言重载 |
| `CgEase.cs` | DOTween Ease 0..31 + 循环类型 | 数值照官方实现，别"优化" |
| `CgParticles.cs` | op51-55/62 粒子：TParticle 等价、三挂载点、组播 Random/Loop/PingPong、EffectItem 自动停止 | 无头必须 ManualSim（Simulate 会把系统置 paused，守卫用自维护 playing）；PC shader 兜底 Legacy Shaders/Particles/Additive |
| `CgActors.cs` | 角色层：op2 ShowActor（9 kind + DelayedCall 推进）、op17/63/66、GSpineCharObj 等价、cb 两层解析+cb00000 兜底、SetColor 非说话者×0.5 | actorRoot 桥接缩放 1600/2688，op 内保持剧本原值；GColor 解色 r=低字节（D18）；mActorPosAy/滑入起点/showScale [未取到]→校准（PosPresets/ActorShowHeightGamePx）；**只装载本剧本 actorAy 命中的 cb bundle**（名字索引用 `GetAllAssetNames`，prefab 用 `LoadAsset` 单取）——全量 287 个 cb 一律 `LoadAllAssets` 会因 2048² 贴图瞬间 OOM（2026-11-06）；**cb 的马赛克槽位材质覆盖在装载+三处显示激活点兜底移除**（D24 二次修，cb prefab 预配置 `Mosaic_Vagina→M_SpineChar_Mosaic`，Lv3 皮肤会装马赛克网格） |
| `CgHeadlessSession.cs` | 自泵帧无头会话：时钟/spine Update/抓帧/逐 pc 快照/dump/视频 | `Frame()` 的推进顺序 = web 的 requestAnimationFrame 顺序；**逐 pc 快照在 `Runner.Tick` 之前取**（D22：上一帧状态变化先过本帧 `SAnim.Update`，否则记到 setup 姿态）；spine 速度只走 `animDt`（dt×Speed），`SAnim.timeScale` 只放快进因子（D22 修 Speed² 双乘） |
| `CgPlayerBootstrap.cs` | 交互入口（Play 模式）+ 键位；装配 CgGallery（`G` 开关图鉴、`Esc` 关闭；Play 指定剧本时 `OpenGalleryOnStart=false`）。`N` 顺序翻、**`B` 随机跳**——走 `CgData.AllScriptIds()`（scripts/savg*.json 全量 2262，图鉴的 page_scripts 只有 419），目视抽检用。**`J` 已播放剧本、`X` 跳过剧本、`SkipScript()`**（对白框三键的同款落点）；`LoadDialogueFont()` 取原版 Noto | 与无头会话共享 Runner/Stage；**点击落在 UI 上（`EventSystem.IsPointerOverGameObject`）时不得推进剧本**，否则点 ▶/SKIP/≡ 会顺带跳过一句；面板打开时输入整体不透传；**画面内下拉累计 200px → 隐藏对白框，隐藏态短按只恢复不推进、auto/快进不强制显示（2026-11-09，真值见 `cg-playback-logic.md` §9.3）** |
| `CgDialogUi.cs` | **对白框 + 已播放剧本（2026-11-06）+ 下拉隐藏状态机（2026-11-09）**：原版 `UI_Avg/CanvasTextBack`（`UIbak_002` 竖向黑渐变底、`TextName` #E5A9D3/54、`TextTalk` 白/48+黑描边）与右下三键 `BtnAuto(▶)/BtnSkip(SKIP)/BtnLog(≡)`，外加 `CanvasLog` 复刻的已播放台词面板（说话人+正文+语音重播+滚动+关闭）；素材读 `webPublic/ui`（APK 读 `dataRoot/ui`）的 `ui_avg_*.png` + `dialogue_skin.json` | **一切按 1242 设计宽换算 `scale = 画布宽/1242`**（`CanvasTextBack` 本体是 1844×800，两侧 overscan）：旧实现写死 640px 宽 + 34px 字号，在 1080/1920 屏上就是"没到最右就提前换行 + 字号偏小"；字体是工程内 `Resources/Fonts/NotoSansCJKtc-Medium.otf`（原版正文同款）；无头只建隐藏 Text，不建画布；**下拉隐藏用「对白框下移出屏」而非 `SetActive(false)`**，与 `Show()/Hide()` 解耦 —— 每句台词的 `Show()` 不会把隐藏态强制拉回，只有点击路径 `RestoreTalkByClick()` 才补间回原位 |
| `CgSettingsUi.cs` | **设置弹窗 UI**（2026-11-05）：右上角菱形菜单键（`UIbtn_001`）+ 面板（宽=屏宽、高=80% 屏高）；5 条音轨 Slider 直连 `CgAudioSys` 分轨总线、静音、回到图鉴、确定/取消；皮肤读 `webPublic/ui/skin.json`（APK 读 `dataRoot/ui`） | **构建期必须置 `building=true`**：Canvas 首次布局会让 Slider 以 0 回调，不挡就把 5 轨音量全写成 0；面板/开关 9-slice 用 `pixelsPerUnitMultiplier=100k`；胶囊滑轨用「半圆+中段+半圆」三段拼（整张圆角图 9-slice 会压成楔形）；手柄/底部按钮用锚点、别用嵌套 LayoutGroup（首帧只算外层） |
| `CgGallery.cs` | **CG 图鉴 UI**：读 `gallery.json`；底部角色条（点击选中）、上方 CG 宽卡（原生 `cgs<id>_<slot>` 512×128，点击 → **loading + 分帧预载协程 → `Runner.StartScript`**）、搜索 + 属性/稀有度/职业三组筛选；打开时 `Runner.Paused=true` + `AudioListener.pause=true` | 数据目录先找 `webPublic/gallery.json`（PC 开发时最新）再找 `dataRoot/gallery.json`；图片 LoadImage 缓存；列表重建用 `DestroyImmediate`（edit-mode 无帧尾）；**edit-mode 冒烟没有 PlayerLoop，协程不推进 → `Play()` 保留同步直通路**；`Play()` 开头按 `boot.AutoPlayOnStart` 置 `Runner.PendingAutoStart`（F5，与 RequestScript 双入口） |
| `CgLoadingUi.cs` | **加载中提示（2026-11-09，三修定案）**：复刻游戏 `UI_Loading/Bottom` —— 底部 210 高**半透明深灰→黑垂直渐变**（`UIbak_001` × `UIEffect.GradientColor` 真值合成）+ `UIicon_023` **绕 Y 轴 0↔180° PingPong 3D 翻转**（单程 0.8s、`unscaledDeltaTime`）+ `LOADING` 字样；全屏 Touchable 遮罩吞点击。素材由 `work/tools/export_ui_loading.py` 导出至 `public/ui/`（`ui_loading_icon.png` + `ui_loading_bottom.png` + `loading.json`） | **实拍录屏 3.00~3.75s（0.05s 抽帧 → `work/tmp/loading_frames/grid_icon.png`）确认：3.05s 图标压成竖细线(90°)、3.30s 展开成完整花纹(0/180°)，就是 Y 轴 3D 翻转。二修误改的 Z 轴 360° 转圈已撤销**。真正让动画看不见的是预载长同步帧使 `unscaledTime` 猛跳 → 现按帧钳制 dt≤0.05s + `PrepareScript` 每个装载步骤前后插 4 帧纯动画帧。底条漏乘 `GradientColor` 会退化成均匀白条。尺寸按设计宽 1242 换算（同 `CgDialogUi`）；`Show()/Hide()` 包住整个预载窗口且至少显示 0.55s，`Hide()` 必须在 `StartScript` 之后；edit-mode 下相位由 `TickForTest` / 反射推进 |
| `AndroidDataImporter.cs` | **SAF 桥接**（tree/zip 双模式，2026-11-14）：拉起 `TkfmTreePickerActivity` + 轮询 STATE/DETAIL/DONE；zip 模式暂存 `<filesDir>/update_incoming.zip` | 禁止引用 UnityEditor；DONE 单位随模式（tree=文件数 / zip=字节）；`StagedZipPath` 与 Java 侧同用 `AndroidFilesDir()`，不要硬编码 |
| `AndroidImportUi.cs` | 导入覆盖层（sortingOrder=10000，首次导入与设置页数据包流程共用） | 通用入口 `WaitForIntro(message, buttonText)`（Esc → `LastCancelled`）；进度用 `SetStatus` 叠加，进结果页会被清空 |
| `CgHomeUi.cs` | **首页 + 内嵌设置子页**（2026-11-14）：三个大按钮 + 设置子页（4 轨音量 / F3 帧率 / F4 自动点击推进 / F5 CG自动播放 / **「游戏数据包」导入/更新行**）；角色鉴赏按钮 → `OnOpenCharaViewer`（CgCharaViewerUi demo，未实现 Toast/横幅已删） | PlayerPrefs 键与 CgSettingsUi 字面量成套同步；不用嵌套 LayoutGroup（锚点比例定位）；数据行点击 → `PressDataImport`（注入 `OnDataImportRequested` 优先，冒烟拦截用；否则内置 `CgUpdateImportFlow.Run` 协程，`dataFlowRunning` 防重复）；**【2026-11-15 任务2/3】F3/F4/F5 按钮改为原版 UI_Option 花纹胶囊**（`pillOn`=UIbtn_089 蓝 / `pillOff`=UIbtn_089a 白，276×108、border 136/0/136/0、`pixelsPerUnitMultiplier=108/显示高`）；新增 `OnQuitRequested`/`RequestQuit()` 供首页退出弹窗注入 |

### TkfmPlayer 2026-11-15 四任务改动速查（验收记录见 `work/out/unity-cg-player-4tasks-2026-11-15.md`）

| 任务 | 落点 | 关键口径 |
|---|---|---|
| 1 画幅自适应/分屏 | `ProjectSettings.asset`（`androidResizableWindow: 1`、`androidMaxAspectRatio: 2.4`）、`TkfmAndroidPostprocess.cs`（manifest 两级幂等兜底 `resizeableActivity="true"`）、`CgStage.cs`（ScreenFit 分支 `ViewportPixels` 钳 ≥1px、aspect 防除零）、`CgScreenFitSmoke.cs`（20 项） | 分屏门槛是 manifest `resizeableActivity`（实证 APK 原为 false），**不是渲染**；运行时 `ScreenFit` contain/重排已具备；未做真机/MuMu 分屏实测 |
| 2 on/off/帧率按钮样式 | `export_ui_skin.py`（新增 `pillOn/pillOff`）、`public/ui` + `playerdata/ui`（`ui_btn_pill_*.png` + skin.json）、`CgHomeUi.cs`、`CgHomeSmoke.cs`（75 项） | 真值来自 `uis.bundle / UI_Option`：UIbtn_089 蓝=ON/选中、089a 白=OFF/未选，276×108、9-slice border (136,0,136,0)；旧 8 张 UI_Avg 素材 byte 不变（CgSettingsUi 用另一套） |
| 3 首页返回退出弹窗 | 新建 `CgConfirmPopup.cs`、`CgDialogUi.cs`（转发 57 项）、`CgPlayerBootstrap.cs`（`HandleForegroundInput`/`QuitApp`）、`CgHomeUi.cs`、`CgDialogSmoke.cs`（85 项）、`CgHomeSmoke.cs` | 复用 SKIP 的 `CanvasSkipMsg` 类（Runner.Dialog 懒建，首页为 null → 必须抽离）；退出弹窗 Esc 分支在 `HandleForegroundInput` ①，先于 `Loading.Visible`；编辑态 `QuitRequestedForTest` 不真退出 |
| 4 loading 扩展 ≥0.3s | `CgLoadingUi.cs`（`BeginScope/EndScope/TickScopeForTest`，0.3s 延迟阈值 + 引用计数）、`CgGallery.cs`（`Open` 分帧协程）、`CgCharaViewerUi.cs`（`Open/ShowChar` 分帧）、3 个冒烟（Loading 73 / Gallery 45 / Chara 36） | **短加载不闪、长到 0.3s 才显示**；起播 `PlayRoutine` 的立即 Show+0.55s 最短显示保持；三处接线是单帧同步块 → 二修拆成分帧协程（阻塞帧墙钟 delta 由下一帧 `Update` 喂 `TickScope`、帧尾才上屏），edit-mode 走同步泵直通；导入流程自带 AndroidImportUi 进度页，有意排除 |

> 验收数字（2026-11-15 统一重跑）：全工程编译 + `CgPlayerProbe` 259/259；9 个冒烟 ALL PASS；`CgScreenFitSmoke` 19/19（修了一处 float32 边界断言）；8 剧本无头批跑 exit 0 + spec 55/55 + web↔Unity 40/40。**`CgFfCameraAudit` 的 `savg12071-cam-miss-no-worse` FAIL 是 2026-11-13 就存在的既有问题**（`out/ff_audit_final.log` 已记录同样的 `op26@266`），与本次四任务无关。 |

## 二、常用命令

```bash
# per-op 单测（53 项，exit 0 = 全过；产物 probe.json）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgPlayerProbe.Run -logFile out/probe.log -- --dump D:/Unity/exp/out/probe/probe.json

# 设置弹窗冒烟（皮肤/布局/5 轨音量/静音/取消回滚/回到图鉴；exit 0 = 全过，产物 out/settings_unity.png）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgSettingsSmoke.Run -logFile out/settings_smoke.log
# 皮肤由工作区导出：python work/tools/export_ui_skin.py；再 export_unity.py 同步到 playerdata/ui

# 数据包导入/更新冒烟（42 项：prefix 识别 / 更新包 extras / 完整包换入 / 首页行 UI；
# 全临时目录自造数据，exit 0 = 全过，产物 work/out/settings_import_smoke/import_smoke.json）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgUpdateImportSmoke.Run -logFile out/update_import_smoke.log -quit

# 快进↔镜头一致性回归（改 SetFastForward / 相机补间后必跑；exit 0 = 全过）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgFfCameraAudit.Run -logFile out/ff_audit.log -- --scripts 10091,11302,12071

# 加载提示 + 预载冒烟（28 项：解包素材真值 / Show-Hide / PingPong 旋转 / op16 页集合 / 缓存初态）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgLoadingSmoke.Run -logFile out/loading_smoke.log -quit
#   素材由工作区导出：python work/tools/export_ui_loading.py；再同步 ui/ 到 playerdata
#   （或跑 export_unity.py 整目录同步；只加文件也可直接 cp 两个文件到 D:/Unity/exp/playerdata/ui/）

# CG 图鉴冒烟（216 角色/394 CG/筛选/布局/点击播放；exit 0 = 全过）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgGallerySmoke.Run -logFile out/gallery_smoke.log
# 数据由工作区生成：python work/tools/build_gallery.py [--sync-unity]
# 预览图：cd D:/py-uv && uv run --with playwright python \
#   D:/手游文件夹/tkfm/work/player/tools/render_gallery_previews.py

# 对白框 / 已播放剧本 / 自动 / 跳过 / 下拉隐藏 冒烟（57 项：原版素材与字体、1242 版式（换行宽+字号）、
# 说话人解析、三键、日志面板与模态、SKIP 卸载回图鉴、下拉隐藏状态机、渲染像素；exit 0 = 全过）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgDialogSmoke.Run -logFile out/dialog_smoke.log
# 素材由工作区导出（uis.bundle 的 UI_Avg + APK 的 font bundle）：
#   python work/tools/export_ui_dialogue.py     # ui/ui_avg_*.png + ui/dialogue_skin.json
#                                               # + Assets/TkfmPlayer/Resources/Fonts/NotoSansCJKtc-Medium.otf
#   python work/tools/export_char_names.py      # text/charnames_<lang>.json（说话人名字表）
#   cp work/player/public/ui/ui_avg_*.png work/player/public/ui/dialogue_skin.json \
#      D:/Unity/exp/playerdata/ui/              # 或跑 export_unity.py（会整目录同步）

# 首页冒烟（F3/F4/F5/角色鉴赏入口；exit 0 = 全过，产物 out/home_smoke.json）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log

# 角色鉴赏冒烟（22 项；exit 0 = 全过，产物 out/chara_smoke.json + UI 出图 chara_viewer.png）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgCharaViewerSmoke.Run -logFile out/chara_smoke.log

# 角色鉴赏渲染诊断（三相机合成出图 chara_composite.png + spine 像素统计断言；exit 0 = 全过）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgCharaShot.Run -logFile out/chara_shot.log

# 无头跑一个剧本（dump 含逐 pc 快照 + opLog + 帧统计）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgPlayerCli.Run -logFile out/cli.log -- \
  --script 10091 --dump D:/Unity/exp/out/cli/10091.json --shots D:/Unity/exp/out/cli --shot-cmd 40

# 多剧本批（一次 Unity 启动串行跑完，--dump 用 {sid} 占位；剧本级单测见
# work/player/tools/check_script_unity.py + script_checks.json）
"...Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgPlayerCli.Run -logFile out/cli_scripts.log -- \
  --scripts 10091,10282,11302,11761,12021,12071,11961,11912 \
  --dump "D:/Unity/exp/out/cli_scripts/{sid}.json"
python D:/手游文件夹/tkfm/work/player/tools/check_script_unity.py   # 8 条 spec 断言

# 剧本随机抽检（缺资源即 FAIL 口径；工作区侧工具，本工程只需数据目录齐全）
python D:/手游文件夹/tkfm/work/tools/audit_unity_coverage.py --all --pool-out work/out/coverage/pool_all.txt
python D:/手游文件夹/tkfm/work/player/tools/sweep_scripts_unity.py --n 60 --seed 20261105
#   抽检池 = 盘面审计 0-FAIL 的剧本；运行时把 [cg] 缺少页面 / [page] 装载失败 /
#   [mat] 无 straight PNG / [bg] 未导出 这类优雅降级日志直接判 FAIL，另加结构断言
#   （fatal 空、endKind ∈ {natural,fade-do-stop}、pc==cmds、errorCount=0、opCounts 逐项相等）
#   播放器代码不动：判定全在 dump 的 log 上做，保持与 web 端对账基线一致
#   数据全量导出：python work/tools/export_unity.py --all --jobs 10（215 页 bundle + 287 cb + 2262 剧本）

# showcase 视频录制（自动推进对白、打字机可见、ffmpeg 直写 mp4、无音轨）
"...Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgPlayerCli.Run -logFile out/vid.log -- \
  --script 10111 --showcase --speed 2 \
  --video D:/Unity/exp/out/video/cg10111_showcase.mp4 \
  --ffmpeg "<imageio_ffmpeg 的 ffmpeg.exe>" \
  --video-start-cmd 13 --video-max-seconds 100

# 全部 CLI 参数：--script | --scripts（多剧本循环） --lang --aspect --speed --seed --dump --shots --shot-cmd
#               --max-sim --diag --showcase --video --ffmpeg --video-start-cmd --video-max-seconds
```

数据目录：`D:/Unity/exp/playerdata`（`TKFM_PLAYERDATA` 环境变量或工程根 `playerdata-path.txt` 可覆盖；
由工作区 `work/tools/export_unity.py` 生成，**不在本仓库**）。`scripts/ text/ audio/` 引用
`work/player/public`（只读复用）。粒子库（particles/maindata bundle）与角色 cb bundle 由
export_unity.py 拷入 `bundles/`，剧本的 particleAy/actorAy 在 `avgdata.json`（savg 二进制尾部解析）。

`CgData.ResolveDataRoot()` 的候选顺序（前三个只有 PC 上存在）：env → `playerdata-path.txt` →
`D:/Unity/exp/playerdata` → **`Application.persistentDataPath/playerdata`** →
Android 内部 `getFilesDir()/playerdata` → `StreamingAssets/playerdata`。
设备上**只有 persistentDataPath / getFilesDir 这两条是真路径**：StreamingAssets 在 APK 里是
`…base.apk!/assets` 伪路径，播放器的 `File.*` IO 读不了（探针用 UnityWebRequest 才读得动）。

### Android 安装包（APK）

```bash
# 1) 出 APK（IL2CPP/ARM64；-- --rel 出不可 run-as 的 release）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod TkfmPlayerApkBuild.Build -logFile D:/Unity/exp/out/apk/player_build.log -quit

# 2) 打自包含数据载荷（默认硬链接，秒完成；manifest 的 unity.web_public 会被清空）
python D:/手游文件夹/tkfm/work/tools/pack_apk_payload.py --clean
python D:/手游文件夹/tkfm/work/tmp/check_apk_payload.py      # 上机前的载荷自检

# 3) 装机 + 投数据 + 拉起（手机连着才有效）
python D:/手游文件夹/tkfm/work/tools/pack_apk_payload.py --install
# MuMu（免真机回归）：`-s emulator-5554` 或 `-s 127.0.0.1:16384` 都能用。adb daemon 在两次 shell
# 调用之间会被回收，tcp 设备名随之丢失 → 每次先 `adb start-server` + `adb connect`，或直接用
# emulator-5554（模拟器自动发现，不依赖 connect）。
# **实测（2026-11-09）应用的真实数据根是内部 `/data/user/0/<pkg>/files/playerdata`**：
# `Application.persistentDataPath` 给的外部 `/storage/emulated/0/Android/data/<pkg>/files` 对应用本身
# 是 `Permission denied`（adb 建出来的目录属主 shell + SELinux `media_rw_data_file`，`run-as` 也 denied）。
# 所以数据/探针路径一律走 `CgData.ResolveDataRoot()` 的候选链，**不要硬编码 persistentDataPath**。
# 灌数据：`adb push` 到 `/data/local/tmp` → `run-as <pkg> cp` 到 `files/playerdata/`。
# `adb push <大目录>` 一次性推万级文件会 `libc++abi: std::bad_alloc` 崩溃（已推部分还不完整）→ 分批 ≤120。
# Git Bash 里传 `/storage/...` 会被 MSYS 改写成 `D:/workbuddy/...`，先 `export MSYS2_ARG_CONV_EXCL='*'`。
```

包名 `com.tkfm.cgplayer`。**设备上实际数据根 = `/data/user/0/com.tkfm.cgplayer/files/playerdata`（内部）**，
由 `CgData.ResolveDataRoot()` 解析得到（PC 侧数据源仍是 `D:/Unity/exp/playerdata`）。
`pack_apk_payload.py --install` 若只 push 到外部 `Android/data/...`，MuMu 上应用读不到（见上）；
真机（非 MuMu）走外部那条即可。日志 `adb logcat -s Unity`。

**构建耗时**：大头原本是 `Detecting Android SDK`（实测 645 s / 全程 910 s）——Unity 的 CheckAndroidSDK
无条件跑 `sdkmanager --list` 拉远端清单，`AndroidSdkRoot` 写全也跳不过，而 dl.google.com 不可达时它等的是
慢超时。`TkfmPlayerApkBuild.SilenceSdkManagerNetwork()` 给子进程注入 `SDKMANAGER_OPTS` 指向本机 1 端口代理，
让拉取立即 ECONNREFUSED（输出结构不变，只是不再有可安装版本列表）。核对：
`grep "Detecting Android SDK took" <日志>` 应从 645093 ms 掉到个位数千毫秒。
剩下的地板是 IL2CPP ~203 s + Gradle ~53 s（Mono 无 ARM64，换不了后端；别清 `Library/Bee`，
Defender 排除本工程目录还能再省一截）。

与 web 播放器对账（改行为后必跑）：

```bash
node work/player/serve.mjs &        # 工作区侧
cd D:/py-uv && uv run --with playwright python work/player/tools/dump_unity_baseline.py
python work/player/tools/compare_unity_baseline.py   # 30 项全 PASS 为干净
```

## 三、验收基线（2026-10-31 起，回归时对齐这些数字）

| 项 | 基线 |
|---|---|
| CgPlayerProbe | **175/175 PASS**（D1–D22 基线 + 2026-11-05 CameraEff 修正新增的 D24–D28 断言：色带几何/时长钳制/op12 回调链/op33 解色 + 2026-11-06 语音 8 项：`soundID` 路由表（0 不出声 / `2..100000` 不出声 / 1 → 2D 句语音、CG 内则 3D / ≥100001 仅 CG 模式且走 3D）、快进中 `SpeedMode` 早退不建音源、早退仍返回语音时长、空槽 `StopVoiceBox` 不计数 + 2026-11-07 `Background (1)` 回归 3 项：cg10301 非内容节点全禁用 / 存在重名节点保证样本有效 / 主 spine 仍在防全禁假阳性；2026-11-09 实跑 **195/195 PASS**（`fail=[]`，文档 175 为早期基线） |
| CgFfCameraAudit | **64/64 PASS**（8 剧本 × 8 项，2026-11-06：快进独有镜头 miss=0、结束时"还在动"的子系统集合与正常完全一致（10282 两边都剩 1 条相机补间 —— 剧本最后一条运镜比剩余脚本长，属真值行为）、opCounts/指令序列/页面·动画·皮肤·op25 硬关·endKind 全同、最后一句正文不截断（13/10/28/14/23/45/23/54 字）、整段模拟 305.4→183.7s 等、auto 进出还原） |
| CgDialogSmoke | **57/57 PASS**（2026-11-09 复验：原版素材与字体、1242 版式（正文 1050 设计宽 / 20 字一行 24 字两行 / 名字 54 号 #E5A9D3）、说话人（savg10091 actorIdx 10 → 艾可）、▶ 自动态 = 同一张 `UIbtn_002` 三角换色（白 1.0 ⇄ `CLR_HALF_WHITE` 0.5，不换图）、≡ 面板（模态冻结推进/语音按钮/遮罩 0.784）、SKIP（页面+角色+粒子释放、音频代号递增、对白隐藏、cmds 清零）+ **下拉隐藏 14 项**（-199/-201 阈值、0.2s 线性、auto/快进不强制显示、隐藏态文本与音频照常、点击恢复不推进、重起播清零）；产物 `out/dialog_smoke/dialog_box.png`、`log_panel.png`） |
| 8 剧本无头批跑（10091/10282/11302/11761/12021/12071/11961/11912，`--scripts`） | 全部到结尾、0 错误、pc == cmds，`check_script_unity.py` spec 断言 **55/55** |
| 与 web 逐 pc 对账 | **40/40 PASS**（8 剧本；endKind/opCounts/相机 1e-3/页面/**op25 硬关集合 hardHidden**；可见集为动画相位信息项，11302 剩 2 点） |
| CgGallerySmoke / CgSettingsSmoke | ALL PASS（32 项 / 设置弹窗全套） |
| 渲染品红 | 0 |
| 单剧本耗时（speed 8） | ~3s |

## 四、踩坑速查（细节见 work/out/unity-cg-player.md §五）

1. 材质替换必须**就地**（图集页/blendModeMaterials/renderer 共享同一对象）。
2. DX11 上 Android-blob shader `HasProperty("_MainTex")` 不可信，直接读 `mainTexture`。
3. `ExposedList<T>` 不实现 IList：按 `Count` 字段 + `Items` 字段反射/访问。
4. `Slot.A`（属性）可写，内部字段 r/g/b/a 不可见。
10. **UI 尺寸一律按游戏设计宽 1242 换算，别写死像素**：`CgStage.UiRoot` 的 CanvasScaler 是默认的
    ConstantPixelSize（画布 1 单位 = 1 屏幕像素），图鉴/设置各自带了 ScaleWithScreenSize 画布所以没事，
    而对白框当年写死 640px 宽 + 34px 字号，在 1080/1920 屏上就是"没到最右就提前换行 + 字号偏小"。
    `CgDialogUi` 用 `scale = 画布宽/1242` 把 `CanvasTextBack`(1844×800) 整体缩放，正文回到
    1050/1242=84.5% 屏宽、字号回到 48/1242=3.86%，与游戏截图逐比例一致。
9. **cb bundle 不能全量 `LoadAllAssets`**：`bundles/` 里有 287 个 cb（全量抽检数据），一次全装会创建几千张
   2048² 贴图，D3D11 报 `failed to create 2D texture ... 8007000e` 后 mono fatal。按 actorAy 的 cb 号
   只装需要的（含 cb00000 兜底），名字索引用 `AssetBundle.GetAllAssetNames()`，prefab 用 `LoadAsset`。
   同理 `savg` 资源名是游戏侧 `savg{0:D5}`，avgdata.json 的键归一成不补零的 `savg<id>`（2026-11-06，
   否则 339 个小号剧本丢 initBg/BGM/actors/particles）。
8. **无头手动泵帧里用 `DestroyImmediate`**（不用 `Destroy`）：`CgHeadlessSession.Frame()` 不走
   PlayerLoop，延迟销毁永不落盘，被"销毁"的色带层/旧页面会一直渲染（CgEffects/CgPage 已改）。
5. 剧本 JSON 顶层是对象（cmds 在 `cmds` 键下）；manifest `prefab` 字段不带 `.prefab` 扩展名。
6. Censors 节点 = 运行时贴图（马赛克），按游戏默认禁用；无贴图 renderer 兜底禁用。
   **【D24 二次修，2026-11-08】** prefab 里 `SkeletonRendererCustomMaterials` 的马赛克
   槽位覆盖（`Mosaic_* → M_CG_Mosaic` / cb 的 `Mosaic_Vagina → M_SpineChar_Mosaic`）
   **每次 GameObject 激活都会被 `OnEnable` 重新灌回 `CustomSlotMaterials`**——只在
   Create 时摘除一次不够：op16 复用页面重新显示（D23 路径）后马赛克材质回归，
   回退 shader + 不透明纯黑 Mosaic 贴图 = 阴部/阴茎黑色实心块（savg11853 实锤）。
   修法：`CgPage.RemoveCensorSlotMaterials()`（静态幂等）在 op16 两条复用路径
   （CgRunner）+ cb 装载/三处显示激活点（CgActors）重跑。详见
   `work/out/unity-cg-player.md` §十三。
7. spine-csharp 3.8 的 `Atlas.pages` 是私有字段（反射取）；`Skeleton` 没有 `SetSkinByName`（用 `SetSkin(string)`）。
8. 视频抓帧配速：Frame 每帧推进 dt×Speed 模拟秒，每 `round(2/Speed)` 帧取 1 帧 = 恒 30fps。
11. **export_unity.py 大 bundle × 多进程会 MemoryError**（jobs=10 实锤）：`f.read()+data[1:]`
    的整段复制翻倍内存 —— 已改 `seek(1)` 跳前缀零复制；worker 对 MemoryError 单包兜底，
    完成标记（`alpha_png/_done/`）+ 版本标记（`_exporter_version.txt`）支持断点续跑与
    算法升版自动全量重导（2026-11-08，§十三/13.7）。

## 五、外部引用（不在本仓库）

| 资源 | 路径 |
|---|---|
| 行为规范/逆向结论 | `D:/手游文件夹/tkfm/work/player/docs/cg-playback-logic.md` |
| **APK 播放器最终形态与路线**（零预导出/零白名单、游戏数据导入、缓存管理） | `D:/手游文件夹/tkfm/work/out/apk-player-final.md` |
| 播放器验收与结构文档 | `D:/手游文件夹/tkfm/work/out/unity-cg-player.md` |
| Unity 侧总索引 | `D:/手游文件夹/tkfm/work/out/unity-index.md` |
| 数据生成器 | `D:/手游文件夹/tkfm/work/tools/export_unity.py` → `D:/Unity/exp/playerdata` |
| 设备载荷打包/装机 | `D:/手游文件夹/tkfm/work/tools/pack_apk_payload.py`（`--clean` 打载荷，`--install` 装机投数据）；上机自检 `work/tmp/check_apk_payload.py` |
| 对账/基线脚本 | `D:/手游文件夹/tkfm/work/player/tools/{dump_unity_baseline,compare_unity_baseline}.py` |
| 视频产物 | `D:/Unity/exp/out/video/*.mp4` |
| rotate:270 结案文档 | `../TODO-spine-rotate270.md`、`../FINDING-rotate270.md` |
