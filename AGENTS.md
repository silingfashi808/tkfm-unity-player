# p3895 —— 《天下布魔》CG 播放器 Unity 工程

Unity 2022.3.62f2；两条主线：**TkfmPlayer（CG 播放器，已完成）**、TkfmCgProbe（真机探针，已结案）；内置 spine-csharp/unity **3.8**。
行为规范/逆向结论**唯一权威**：`D:/手游文件夹/tkfm/work/player/docs/cg-playback-logic.md` 与 `work/out/unity-cg-player.md`，改播放器行为前先读后者；本文只做索引。
Python：`D:\py-uv`（所有第三方库，勿再建 venv）；ffmpeg：`C:\Users\19342.workbuddy\binaries\python\envs\default\Lib\site-packages\imageio_ffmpeg\binaries\ffmpeg-win-x86_64-v7.1.exe`。

## 一、索引

### 运行时 `Assets/TkfmPlayer/`（核心交付）

| 文件 | 职责 / 高风险口径 |
|---|---|
| `CgRunner.cs` | execute 主循环 + op 分派 + 打字机/推进/auto/快进 + StartScript 开场（PlayMusic(initBgm)、initBg≠0 时 SetAvgBg）+ ResolveSpeaker/已播放/AbortScript/Modal/VoiceKindOf。语义逐行对齐 web `main.js`；人声只认 `soundID` ∈ {1, ≥100001}（≥100001 与 CG 内 1 走 3D，1 的 3D 还需 CG 已创建）；起播句与 op16 切 CG 前 `StopVoiceBox()`；**快进 = `timeScale=10` + 强制 auto，不是压 sleep**，推进门 `max(1400,语音+300)` 再 ÷3（`FfAdvanceDivisor`）；对白 UI `EnsureDialog` 懒建（Headless 是构造后设的）；F5 起播走一次性 `PendingAutoStart`（op7 换剧本不置位，全部 `!Headless` 守卫） |
| `CgCameraFx.cs` | 相机 rig + 4 补间 + 32 Ease + mode5 运动视差 + 震动；op26/20/21/22/27/28 的 mode 越界 = **冻结该通道**（Kill 在 cmp 之前） |
| `CgPage.cs` | prefab 实例化 / Slot_nn + 装载期硬关 / op23,24,25,64,65；材质**就地替换**（禁克隆赋回）；`RemoveCensorSlotMaterials()` 幂等，op16 复用与显示激活后必须重跑；初始动画 `initial_animation \|\| animations[0]`（152 页空值）；`SetupPageBackgrounds()` 把 Background* 接回 CG 相机随 roll 转，z>0 四边形 renderQueue=2000 |
| `CgStage.cs` | 三相机 / 背景遮罩 / bundle 剥前缀 / 抓帧 / ScreenFit；非 20:9 时三相机 rect 等比居中 + 涂黑，`aspect` 必须钉 `ViewW/ViewH`；仅非无头开启；抓帧 RT 临时满视口；op33 `FitMask()`；avgBg/op33 遮罩留 BgCamera |
| `CgEffects.cs` | op12 全 mode / op33 补间 / op61 弹幕；2/3→13/15 归一化；Out 组阻塞、In 组不阻塞 |
| `CgAudioSys.cs` | op10/1/11/29/30/31；人声双单槽 + 槽级请求号（异步乱序过期丢弃，回调不掐 occupant）+ `StopVoiceBox()` + 快进 `SpeedMode` 早退但仍返回时长 + `StopEverything()` gen++；异步回调必须带 `g != gen` 守卫；**未修隐患**：PlayBgm/PlayLoopInternal 有同款乱序竞态 |
| `CgData.cs` | manifest/剧本/文本/音频索引 + `charnames_<lang>`（50000/10000 双号段）；剧本 JSON `[i,op,[args]]`；数据根 env→文件→默认；换语言重载名字表 |
| `CgEase.cs` | DOTween Ease 0..31 + 循环类型，照官方实现别优化 |
| `CgParticles.cs` | op51-55/62 粒子；三挂载点；无头必须 ManualSim；PC shader 兜底 Legacy/Particles/Additive |
| `CgActors.cs` | op2/17/63/66、cb 两层解析 + cb00000 兜底（**2026-11-29**：`ResolveCb` 由「charId≥50000 一律 −40000」改为**精确包优先**（ActorBundleFileFor 查表，零 IO）+ −40000 兜底 —— 5xxxx 有自己的 cb 包，旧规则把 cb59128/59148/59192/59286 四条敌人算成 19xxx 后全落 cb00000 占位立绘；FindCbNumber static→实例；**同日晚**：`TryResolveInner` 支持 "bundle 号≠prefab 号" 的容器包（cb21771 包内只有 cb21711_0 → 按包内唯一 +_<cloth> 变体装载，多候选不猜），修"丽日倩影 伊布利斯 spine 缺失"）、GColor 低字节、actorRoot 1600/2688；**只装 actorAy 命中的 cb bundle**（全量 287 个会 OOM），`GetAllAssetNames` + `LoadAsset`；马赛克槽位覆盖在装载 + 三处显示点幂等移除；2026-11-22 鉴赏页任务 B 加两个只读探测：`HasClothPrefab(charId,cloth)`（衣架可用性真值，EnsureBundles 幂等→名字索引）与 `AvailableSkins(actorIdx)`（骨架实际存在的 default/Lv1/Lv2/Lv3 档位，升序） |
| `CgHeadlessSession.cs` | 自泵帧；Frame 顺序 = web rAF；逐 pc 快照在 `Runner.Tick` **之前**；spine 只走 `animDt`，`timeScale` 只放快进因子 |
| `CgPlayerBootstrap.cs` | 交互入口；G/Esc/N/B(全量 2262 随机跳)/J/X；点击落在 UI 上不得推进；下拉 200px 隐藏对白框 |
| `CgDialogUi.cs` | 对白框 + 已播放台词 + 下拉隐藏状态机；原版 UI_Avg 素材；**一切按设计宽 1242 换算**（`scale=画布宽/1242`）；字体 NotoSansCJKtc-Medium；隐藏用下移出屏而非 SetActive，只有点击才恢复 |
| `CgSettingsUi.cs` | 设置弹窗；构建期 `building=true`（否则 Slider 0 回调清零音量）；9-slice `pixelsPerUnitMultiplier=100k`；胶囊三段拼；锚点定位不用 LayoutGroup |
| `CgGallery.cs` | 图鉴 UI；`webPublic/gallery.json` 优先；点击 → loading + 分帧预载 → StartScript；打开时暂停 Runner/AudioListener；edit-mode 保留同步直通路；Play 置 PendingAutoStart；2026-11-22 起**选人不再自动重定位**条带（Select 去 ScrollToSelected，预取 = 视口窗口 + 选中卡索引直接入队双路，Trim 逻辑不变）；**2026-11-29 弹窗与角色图鉴统一**：面板 660×1000、分类→职业→属性→稀有度四节坐标/按钮几何/条数同 CgCharaGridUi；分类节只 全部/单人 可点、敌人换装·双人·未归类灰禁（CG 数据只有 chars[] 单人），稀有度 N 灰禁（N 无 CG）；只读钩子 ActiveCategory/PopupCategoryCount/PopupPanelSize/PopupSectionBounds/CategoryDisabledOf/RarityDisabledOf + 5 参 ApplyFilter，冒烟 popup-panel-size-unified 等 11 项 |
| `CgLoadingUi.cs` | 底部渐变 + UIicon_023 绕 **Y 轴 0↔180° PingPong**（单程 0.8s，不是 Z 轴转圈）；dt 钳 ≤0.05s + 装载步骤前后插 4 帧；Show/Hide 包住预载 ≥0.55s，Hide 在 StartScript 之后 |
| `AndroidDataImporter.cs` | SAF tree/zip 桥接；禁引用 UnityEditor；DONE 单位随模式；StagedZipPath 与 Java `AndroidFilesDir()` 同源 |
| `AndroidImportUi.cs` | 导入覆盖层 sortingOrder=10000；`WaitForIntro` / `SetStatus`，进结果页进度清空。**2026-12-01 版式重做**（实机反馈「字体小、没风格」）：旧版无 CanvasScaler、字号即物理像素（正文 25px）+ 蓝块按钮；现按游戏 UI 白卡体系 —— 设计宽 1242（designRoot=屏宽/1242）、暗幕 UIBak_001×0.784、卡片 UIBak_045 1122×1200、标题重字 52 `#4D4785` + 紫细线、正文 44 `#4F4C72`/行距 1.35、按钮 UIbtn_006/005 418×108 字 46 `#303030`；消息按首个空行拆「标题/正文」（调用方文案不改）；素材 dataRoot/ui 优先、回退 `Resources/UiSeed/ui` 种子（首次导入无数据根也能出图）；新增 `SetBusy(bool)` 在复制/解包/跑管线期间藏按钮、`ApplyScaleForTest` 供出图。**2026-12-01 参数外置**：字号/颜色/坐标/素材名/九宫格 border 全挪到 `Resources/UiLayout/import_ui.json.bytes`（`.bytes` 走 TextAsset，Newtonsoft `JObject` 读，缺省值保留兜底）；改版式不再改 C# → 不触发 IL2CPP 重编；`ReloadLayoutForTest()` 可丢弃画布重读。外置前后三张 720×1600 出图逐像素一致 |
| `CgCharaViewerTouchUi.cs` | **触摸 + 语音（2026-11-30 正式实现，partial）**：数据 = `public/touch.json`（build_touch.py）；触摸 = 池随机 + 逐句状态机（双人轮句）/ ani>9→Act_NN、≤9→AVG_Hit / idle→AVG_Idle / emo→ChangeEmo / voice→se<id>_jp / 破衣 brk=1 3s5 次升档 clamp1..3 / 待机 touchID=100（-4s 冷却+8s 超时，mInteractWaitTime 无真值）；语音页 = 22 槽 CommonStr 10601..10622 标签 + n=14..17 需非 N + n=18..22 需羁绊 n-17 + 10176 差分 +51 + 未解锁 10410 提示；`BuildVoiceUi` 入口钮 BtnVoice（右缘 y=-140）、`chara_shot_voice.png` 出图。数据缺失（旧数据根无 touch.json）整块 no-op。**【2026-11-30 实机三项修复】**① UI 换游戏解包素材：台词气泡 = `UIbak_048` 九宫格（436×200，m_Border 218/128/215/71，143.8→463.8 宽、y=-202、字号 21、色 #4F4B71、内边距 34/17/24/54；高度 = max(119, 文本首选高+pad)，否则九宫格上下饰件被压扁）；语音入口 = `UIbtn_032`（65×44 @ 右缘 y=473，旧版是自绘深色块+文字）；新增 `BtnTalk` = `UIicon_120/121`（97×100 @ y=-167）= 气泡显示开关（真值 `ClickedTalk`→`UpdateTalkIcon` 的 mTalkParent.SetActive）；语音页 = `UIBak_045` 白卡 720×774 + `UIBak_039` 行底烘 `GradientColor` 横渐变（左 #2C1A43 → 右 #6051AD，真值 ColorLeft/Right）+ `UIicon_031` 播放图标 + `UIbtn_006` 关闭钮，标题 CommonStr 10408「声音鉴赏」、关闭 11003；14..17 N 卡**整条不生成**、18..22 灰显 alpha 0.392 + 10410。② 回正硬切修复：排队 idle 不再写 `MixDuration=0`（真值 `AddAnimation` 不写 → 走骨架 defaultMix 0.08s），且 ani 解析不到时不单独排队 idle；`EndInteract` 不再 `ChangeEmo(0)`（真值 InteractEnd 无表情复位）。③ 首点卡顿：`PrefetchTouchVoice` 在装角色时把本角色 sound 包（每角色恒 1 包）异步预载进 `bundleClipCache`，首次点击不再同步 ReadAllBytes+LoadAllAssets（实机 183~914ms）。冒烟新增 t-talk-bubble-sprite/geometry、t-voice-btn-sprite、t-talk-toggle-*、t-touch-idle-mix、t-touch-return-smooth（骨骼姿态签名换轨跳变）、t-voice-page-sprite/capture。**【2026-12-01】语音页取消全部显隐门槛**（用户要求「默认全部显示、全部可点」）：22 槽无条件生成、满不透明、`interactable=true`，标签恒 CommonStr 10601..10622；缺音频的槽只把播放图标压暗 0.45（点击走 `rel==null` 记日志）；`SetKizunaForTest` 降级为观测值 + 新增 `VoiceSlotInteractable(i)`；10410「羁绊等级{0}时开放」路径与 `VoiceUnusedAlpha=0.392` 一并删除。冒烟 t-voice-no-kizuna-lock / t-voice-kizuna-irrelevant / t-voice-locked-slot-clickable。**【2026-12-03 双人模式（按逆向结果实现）】**数据：`build_touch.py` 的 pools 改为按 `touch_zones.json` 的 prefab 实际分区保留（12020 0..23 共 24 池 / 12017 0..7 / 12014 0..6 / 10133·10203 等 23 个多分区角色 6~9 区），设备端 `StageTouchJson` 同口径（不再丢 3..97）；触摸：破衣改为「命中组首行 brk!=0」判定（不再写死 zone==1；双人块全 brk=0 → 无破衣），待机阈值改真值 **180 s**（0xBE2060=(0,180)）；语音页：`twins==1` 的组合块不再生成 22 槽，改「分区 → 组 → 句」触摸组浏览器（组行=一次点击、可整组顺序播，音长+0.5s；句行=talker 本名+台词+se；`VoiceIsTouchBrowser/VoiceTouchGroupCount/VoiceTouchLineCount/PlayVoiceTouchGroup/PlayVoiceTouchLine/PumpVoiceForTest` 为只读/冒烟钩子），单人 22 槽与 enemy 合成页不变；冒烟新增 v5-zones12020-route-own-pool / v5-voice-12020-browser(-zones/-group-label/-line-label) / v5-voice-group-play-start/-next/-end / v5-voice-line-play / v5-voice-12001-browser。**【2026-12-03 实机两项修复】**① 语音完播：`CgAudioSys.IsVoicePlaying`（2D/3D 槽 isPlaying || 异步装载计数 voiceLoadPending，对应真值 SoundBox IsPlaying(0x28)||IsLoading(0x5D)，不依赖 Tick 时钟）→ 触摸 `TickInteract`（媒体估计 → 语音未播完停在 0 → 一次性 0.5 s 收尾）与双人整组播放 `TickVoicePlaybackInternal` 都改轮询它；bundle 名表时长装载前为 0（`AudioDurationOf` 不再兜 1.5 s）也不会「上一句没播完就跳下一句」；② 语音页选中行渐变由提亮改**压暗**（#25173A→#493A79，浅色台词对比 ≈7:1），修复展开文本看不清。**【2026-12-03 双人动作→待机修复】**双人动作句的 `idle` 几乎恒等于 `ani`（12014/12017/12020 全等、12001/13001 多为 ani+1），旧实现按 `idleID>9→Act_NN` 排队 = 把动作自己再循环一次（cb12020 的 Act_19 在 3.75s 处 t 跳回 0.27 无限重播）。`IdleNameOf(id, skel, preferTrueIdle)`：双人（`IsTwinsMode`）忽略 >9、一律回 `AVG_Idle`；单人保留 `idleID>9` 彩蛋待机姿势。冒烟 v4-twins-each-idle 改为双骨均 AVG_Idle + 新增 v6-twins12020-act-started / -act-return-idle / -idle-stays |
| `CgCharaViewerUi.cs` | 角色鉴赏（首页按钮 → **网格选人页 ↔ 鉴赏页** 双状态，2026-11-22 重构：右侧 236px 文字列表退场）：canvas(1050) 内 GridRoot（CgCharaGridUi 全屏网格）+ ViewerRoot（顶栏+TouchArea+提示+右缘钮组+缩放条）两根节点切显隐；Open→网格页（spine 必须已释放），点卡→鉴赏页（ShowChar 原流程含 BeginLoad 分帧），鉴赏页返回→回网格页（ReleaseSpine(keepSelection:true)，再进别的角色不泄漏），网格页返回→OnCloseRequested；筛选弹窗开着时 Esc 只关弹窗（CgGallery 口径）；复用 CgActors（prefab 自带 "Idle" 会摘表情附件，改用 AVG_Idle）；overlay 画布不放全屏底图（网格页 GridRoot 自带底图属预期），背景走 `stage.bgCamera.backgroundColor`；换角色再 `actors.Load`（内部销毁旧实例）；bundle 不 Unload（SharedBundles 进程缓存）；编辑态手泵一帧让 mesh/bounds 可用；**仿原作看板娘触摸系统**（cb prefab Touch_00/01/02 真值多边形 PNPOLY 分区 → 反应动画 Act_NN/AVG_Hit 兜底播完回 AVG_Idle、随机非 0 表情、语音池 `(charID-9001)*1000` 号段、连点 UI_Home 真值 3s/5 次特殊反应；Interactive 服务器表缺失，分区→Act 映射为推断项）。**2026-11-22 任务 B 鉴赏页增强 + 同日五项修正（修后口径，任务书 work/tmp/agent_reports/viewer_fix_briefs_2026-11-22.md）**：①默认摆位=contain-fit 居中——baseScale=min(1,min((720-80)/bw,(1600-104-80)/bh))、localScale=(baseScale×zoom)、bounds 中心→SpineCenter(0,-52)；游戏 SPINE_DEFAULT_SCALE 静态不可得属推断项；旧「原样 scale=1」实测宽 2 倍屏占满裁切已废（冒烟 select0-scale-fit/bounds-fit，shot spine-bounds-fit 尺寸口径 ±80 盒心容差——AVG_Idle 逐帧 bounds 盒心自然漂移，精确 ±1 只在冒烟装载即刻断言）；②换装——右缘衣架 BtnR1/R2/R3 切 cb&lt;id&gt;_&lt;cloth&gt;（0/1/2），可用性=CgActors.HasClothPrefab（缺变体灰+锁标+不可点、当前高亮），换装重跑 ShowChar 等价流程（重建触摸分区、回放 diff 缺档回 0、保持 zoom、重定 fit 基准复位居中）；**修3：换角色 cloth/diff/zoom 全复位 0/0/1、装载恒 _0 变体**（冒烟 §19 fix3-* 五项）；③暴露度——束身衣 BtnCloth 循环 SetCharSkin **Lv1→Lv2→Lv3→Lv1（2026-11-23：无 0 档、按钮无数字——游戏 BtnCloth 序列化真值无 Text 子节点）**，装载即该骨架首档（DiffStates=AvailableSkins 里 &gt;0 部分，缺 Lv1 顺延、全缺 0 兜底；换角色复位=首档非 0，冒烟 §15/§19 已随口径更新）；④缩放——底部 ZoomOut−滑条−ZoomIn + **修5 双指捏合（播放器新增入口，游戏无捏合）**：activePointers 簿记+PinchStep（基线=进入时两指距离与 zoomFactor，SetZoom(pinchStartZoom×curDist/startDist)），pan/pinch 互斥、pinch 吞一次点击、ResetDragState 清簿记（冒烟 §20 p-pinch-* 八项）；SPINE_MIN/MAX_SIZE=0.5/2.5 步进 0.1、滑条双向同步、zoomFactor=相对 fit 基准乘数；⑤拖动——TouchArea 位移&gt;10 画布px 判定并抑制一次点击触摸反应，钳制口径=**相对居中基线的偏移包络**（DRAG 真值 ±860/−870..+2070 游戏 UI 像素；原样 scale=1 居中基线 cb10001 y≈-1596 已在绝对界外、绝对钳会瞬移，且 UI_ChaInfo 的 mDragPos 本就是独立累加字段，见 ApplyDrag 注释）；**修1/修4 几何=uis.bundle 序列化真值 ×0.5797/×0.5952**（探针 work/tmp/chara_grpass_dump.py：右缘 4 钮 pivot=中心、中心距右缘 131→ap.x=-76、衣架 y=268/161/54、束身衣 y=-54、Icon 真值矩形 衣架83×60@(0,3.5)/数字16×42@(23,21)/锁40×47/束身衣 Icon64×64、Zoom 组距底 360→y=-586（旧 -740 偏低已废）、滑条 348×35=**高 6/8 细条（Simple 拉伸防 9-slice border 越界）**+Handle 35×35 白圆、± 钮 Icon 53×51；旧 pivot=(1,0.5)+W/2 写法使衣架/束身衣距右缘差 35px 已废）；**底板 UIbtn_007 序列化真值 alpha=0（透明热区，只显示 Icon）**——衣架/束身衣/± 钮全部如此（探针 work/tmp/chara_color_probe.py 取证：BtnR1/R2/R3、BtnCloth、ZoomIn/Out 的 m_Color 全是 (1,1,1,0)），状态落在 Icon/数字 Text 上（可用=白×1、缺变体=白×0.235+锁、可用非当前=×0.65 自定口径；数字 Text 真值白 48 号 @(40,36)）；滑条=UIbak_001（=gallery/ui/dlg_rarebg.png）×(0,0,0,0.196) 轨道 / ×(0.18,0.729,0.973,1)=#2EB9F8 Fill / UIbak_026×白 Handle；素材 gallery/ui（hanger/cloth_icon/zoom_in/zoom_out/slider_handle/lock_icon + dlg_btn_dark/dlg_rarebg 9-slice），冒烟驱动 SetZoomForTest/DragSpineForTest/TouchAreaClickForTest/PinchZoomForTest。**【2026-12-01 去顶栏带】**（实机反馈「标题矩形占顶部、UI 显小」）：`TopBarH=104` 删除 → `BuildTopBar()` 只建左上浮动返回胶囊（`gallery/ui/btn_back.png`=UIbtn_043 150×65 @(16,-18)，与网格页同款）+ 顶部居中角色名（重字 36，替代原标题）；`SpineViewTopY 696→796`（=画布顶−4，出画自检只在真超屏时下移）、`SpineCenter→(0,0)`；`select0` 实测头顶 696→783。冒烟 viewer-no-title-band |
| `CgCharaGridUi.cs` | 角色网格选人页（CgCharaViewerUi 的 GridRoot，2026-11-22）：gallery.json chars[] 212 人，**一排 4 卡**（GridLayoutGroup constraintCount=4 + ContentSizeFitter，cell 168×493=242:710、间距 8、左右边距 12、上下 46 容纳半压边图标）；卡 = card_frame 底板 + 立绘满铺内缩 6 + prop_N 顶缘/ kind_N 底缘中央半压边 + rare 字样右下（FitSize 23）+ card_choice 薄纱选中态；**P1 缩略图分批装载**自 CgGallery 移植（thumbTex/thumbLru/EnsureGridWindow/TrimThumbCache/PumpStripLoad，Warm 25/Prefetch 15/Cap 40/预算 4ms，竖向按「首可见卡−一行」驱动；edit-mode 同步直通 + ForceStripAsync 冒烟手动泵）；**筛选与搜索弹窗**自 CgGallery.BuildPopup/SectionBar/BuildIconSection/UpdateDlgStates 自包含复制（搜索实时生效 0.18s 去抖 / edit-mode 同步、职业/属性/稀有度 AND、恢复默认/确定、UIbtn_029 菱形关闭；搜索 = CgGallery.FilteredChars/CgMatch 逐字段同构：角色字段 + cgs[] title/script/cast，不含 tag）；入口按钮=网格右上角 dlg_btn_cancel 白底 Heavy 深字带生效数，返回=左上 btn_back 胶囊；GridRoot 全屏底 Image 挡射线（网格页 TouchArea 收不到点击）；**2026-11-29 晚**：卡底板改按属性取图 `Battlebak_001..005`→`card_frame[_2..5].png`（旧版固定 001=火色，用户报"背景全红"；`prop=0` 不铺底；006 中性灰未用）；`portrait` 为空的条目不再用 spine 凑图，卡面写 `NO IMAGE`（charpics 全量清点证明游戏无图）；只读钩子 NoImageCards/CardBackFileOf/CardBackEnabledOf；**2026-11-29 修用户两项真机反馈**：①顶部大面积空白 = 网格 offsetMax 把 104px 顶栏带算了两次，现只扣 `TabBarBandH`（TabBarTop 166.6→138、TabBarBandH=183），首行卡 338→201（收回 137px）；②上下滑动要不滑好几下 = 可拖表面只有卡片槽位 116×417（列距 47.6/行距 58/padding 39 全空档，空档率 ≈26%，命中空档时射线落 GridRoot 在 ScrollRect 之外 → 滑动被吞），现 Viewport 铺全屏透明 raycast Image + decelerationRate 0.135→0.07、elasticity 0.12；只读钩子 GridViewportTop/ScrollHitSurface/ScrollDecelerationRate，冒烟 grid-viewport-top/grid-scroll-hit-surface/grid-scroll-inertia-lenient；**2026-11-29 修「稀有度默认选中 N」**：N 的真实值 0 与旧哨兵 `activeRarity==0 = 不筛` 冲突 → 新增 `rarityOn` 轴开关（`activeRarity` 只存档位值），默认态四档全不亮、点 N 才生效（88 条 rare=0）；只读钩子 RarityFilterActive/RareToggleSelected + `ApplyRarityFilter(r,on)` 直调 N 档；冒烟 grid-popup-rarity-default-none / rare-n-not-highlighted / rare-n-on / rare-n-off |
| `CgHomeUi.cs` | 首页 + 设置子页（4 轨音量/F3 帧率/F4 自动点击/F5 CG自动播放/数据包行）；PlayerPrefs 键与 CgSettingsUi 同步；F3/F4/F5 用原版 UI_Option 胶囊（UIbtn_089 蓝 ON / 089a 白 OFF，276×108，border 136/0/136/0）；`PressDataImport` 注入优先；`OnQuitRequested` |
| `CgConfirmPopup.cs` | 从 SKIP 抽离的可复用确认弹窗供首页退出用（Runner.Dialog 懒建，首页为 null）；sortingOrder=1300；编辑态只置 `QuitRequestedForTest`；Esc 分支先于 Loading.Visible |

### 设备端导入/增量更新（`Assets/TkfmPlayer/`）

| 文件 | 职责 |
|---|---|
| `CgUpdateUnpacker.cs` | **L1** zip 解包合并（纯数据无 Unity）：剥 1 字节前缀 → 以现有 bundles 为基线取差集 → 修 manifest/bundle_index → 写 filelistdata/report；缺项记 missing 不阻塞；**【2026-12-01】`landExtras` 不再落派生元数据**（gallery.json / avgdata.json 由管线每次重算，落地=旧快照盖新数据，是实机「更新后角色变少」的放大器；bundle_index.json 仍落地） |
| `CgUpdateIndexer.cs` | **L2a** 页索引：`LoadFromMemory` 读新 CG 页 → prefab 名做 key → skeleton 取动画/皮肤；`node_scale` 取 CG 节点 localScale（非根），`skeleton_scale=0.01`，bounds ÷ SkeletonDataAsset.scale；幂等 |
| `CgUpdateRuntimeProbe.cs` | L1/L2 真机探针（仅 DEVELOPMENT_BUILD），扫 update_probe/*.zip 自动 Plan/Apply 写 result.json |
| `CgUpdateImportFlow.cs` | **L3 入口**：SAF 选 zip → Inspect（含 manifest.json = 完整包换入；否则更新包 Plan+Apply）→ RunPipeline（数据根缺失则 bootstrap）→ 结果页重启 → 清暂存；工作线程防 ANR |
| `Import/CgSavgParser.cs` | **P1** savg 反汇编 → scripts/*.json + avgdata.json；**剧本身份 = savg 资产名**（TextAsset 头部 avgID 与文件名错位）；footer 在 dataVer 段之前截 |
| `Import/CgPacketTables.cs` | **P3/P4** TextData/CharacterStr/Character_C/Femdom_C/FemdomStr 表解析，与 PC 逐字段 100% |
| `Import/CgGalleryBuilder.cs` | **P2/P4** op16 扫描 page_scripts + gallery.json v2；`RefreshPaths` 按 File.Exists 复核图片 |
| `Import/CgDevicePipeline.cs` | 编排：扫族自检 → L2a → P1 → 表 → 图像计划 → P2/P4 → P6 音频名表（LoadFromStream 免整包读入 + 逐包回退 + crc32 64KiB）→ manifest 合并 → P8/P9 GPU 导出 → P7 UI → report/state；P3 只落 TextLang="sc" 且**对白表恒重写不设锚点**（2026-11-22：旧版"sc.json 存在即跳过"导致增量更新新台词落空，实机"〔未收录文本 175xxx〕"）；S3/S4 bin 字典 OrdinalIgnoreCase（编辑器 BuildPipeline 自建包容器键恒小写、真机 Addressables 键保真大小写）；`RunWrapped`+`Flatten` 手泵嵌套协程；**【2026-12-01】S5b 加固**：`ScanCbSpines(dataRoot,…)` 打开策略改为「前 64 字节找 UnityFS 定偏移」+ LoadFromFile(offset)/LoadFromMemory 双路径 + 失败让一帧重试；仍失败则读 `dataRoot/cb_spine_index.json`（每次扫描落盘，缺失时用 gallery.json.spines[] 兜底）沿用旧条目，**spines 绝不缩水**，失败日志带 大小/头 16 字节/mtime；`BuildGallery` 写盘前比对旧 gallery 的 chars/spines，缩水写进 report warnings；根因 = 同进程已加载的同内容 bundle 再载返回 null（角色鉴赏/语音预载常驻），由 `CgUpdateImportFlow` 在管线前 `CgStage.ReleaseSharedBundlesForImport()` + `ClearAudioCache` 释放 |
| `Import/CgUiSpriteExporter.cs` | **P7 种子复制**（uis 图集是内嵌对象，运行时 API 拿不到）：PC 导出产物内置 Resources/UiSeed → 复制到 dataRoot/ui 与 gallery/ui；uis 升版 = 重跑 PC 四脚本 + 换种子；2026-11-22 起改**逐文件幂等**（同名同长度跳过）——老数据根锚 JSON 在也照样补新种子文件（修复实机 on/off 胶囊白板） |

### Editor 工具（均为 `-executeMethod` 入口，exit 0 = 全过）

`CgPlayerCli`（跑剧本/抓帧/showcase 视频）、`CgPlayerProbe`（265 项 per-op）、`CgGallerySmoke`（角色/槽/筛选/布局/点击 + 选人不重定位）、
`CgUpdateUnpackerSmoke`（30）、`CgUpdateIndexerSmoke`（47，含 cg11061 重建回归）、`CgUpdateImportSmoke`（**56**，自造数据 + 2026-11-22 更新后对白表刷新回归 11 项 + 2026-12-01 派生元数据不落地 1 项）、
`CgDevicePipelineSmoke`（全管线对账 PC 产物，77s，ALL PASS + P7 pill 补齐 10 项）、`CgSettingsSmoke`、`CgDialogSmoke`（57）、`CgHomeSmoke`（含 F3/F4/F5）、
`CgCharaViewerSmoke`（**198**；2026-12-01 起含去顶栏 viewer-no-title-band + 语音无锁三连）、`CgScreenFitSmoke`（20）、`CgLoadingSmoke`、`CgFfCameraAudit`（8 剧本×8 项 = 64，改快进/相机后必跑）、
`CgImportUiProbe`（2026-12-01 新增：导入/更新页按 720×1600 合成出图 → `D:/Unity/exp/out/import_ui/import_{intro,progress,done}.png`，用于版式核对）、`CgCharaShot`（三相机合成出图 + 像素断言，2026-11-22 任务 B 起**双页面**：chara_shot_grid.png 网格页 4 列卡带/顶部按钮带 + chara_shot_viewer.png 鉴赏页右缘钮/缩放条 **A/B 差分**（隐藏钮组再渲一张隔离 UI 像素）+ Fill #2EB9F8 蓝像素 + spine bbox 顶满统计区/底缘条带（zoom 1.5 立绘 2735px≈171% 屏高、底部截断可见证据））、`BundleAB`/`TkfmApkBuild`/`SetAndroidPaths`/`DiagNdk*`（探针构建链，已结案）、
`TkfmPlayerApkBuild`（播放器 APK 构建，IL2CPP/ARM64/GLES3；**2026-12-01 起默认只留 `Development`**：保留 debuggable/Profiler/DEVELOPMENT_BUILD 探针，去掉 `AllowDebugging`=Script Debugging（远程断点/DEBUG 符号/IL2CPP --enable-debugger，播放器用不到且拖慢编译）；`--rel` 出 release、`--alt` 另存 `TkfmPlayer.dev_nodebug.apk` 做对照）、
`CharaSpineAudit`（逐 id spine 装载审计：prefab/动画表/skin/槽位/mesh 顶点/bounds → `D:/Unity/exp/out/chara_spine_audit.json`；2026-11-29 用它坐实「4 条 5xxxx 落 cb00000 占位」）、
`CharaThumbRender`（离屏渲染角色缩略图 256×810 透明底 contain-fit → `work/player/public/gallery/chars/`；**已废用**：2026-11-29 晚全量清点证明那 16 条游戏里没有立绘，改 NO IMAGE 口径，脚本留作备用）。

### 其他

`Assets/TkfmProbe`（已结案）、`Assets/Spine`（3.8，Atlas.cs/MeshAttachment.cs 已修 rotate:270，**勿升级**）、
`Assets/StreamingAssets`（cg10009.bundle + alpha PNG）、`Assets/link.xml`（IL2CPP 裁剪保护）、
`Packages/manifest.json`（多 `com.unity.nuget.newtonsoft-json 3.2.1`）、`Library/Logs/UserSettings`（gitignore，删了会重建）。

### 2026-11-15 四任务速查（详见 `work/out/unity-cg-player-4tasks-2026-11-15.md`）

| 任务 | 落点 | 口径 |
|---|---|---|
| 画幅自适应/分屏 | ProjectSettings（`androidResizableWindow=1`, `androidMaxAspectRatio=2.4`）、`TkfmAndroidPostprocess.cs`、`CgStage.cs`、`CgScreenFitSmoke` | 门槛是 manifest `resizeableActivity`（APK 原为 false），非渲染；未做真机分屏实测 |
| on/off·帧率按钮 | `export_ui_skin.py`、`public/ui`、`CgHomeUi.cs`、`CgHomeSmoke`(75) | 真值 UI_Option：089 蓝 ON / 089a 白 OFF |
| 首页退出弹窗 | `CgConfirmPopup.cs`、`CgDialogUi`(转发57项)、`CgPlayerBootstrap.cs`、`CgHomeUi.cs` | 抽离 SKIP 弹窗复用；编辑态不真退出 |
| loading ≥0.3s | `CgLoadingUi`（Begin/EndScope + 引用计数）、`CgGallery`/`CgCharaViewerUi` 分帧、3 冒烟 | 短加载不闪、0.3s 才显示、最短显示 0.55s；导入页自带进度，有意排除 |

> 统一重跑（2026-11-15）：编译 + `CgPlayerProbe` **259/259**，9 个冒烟 ALL PASS，`CgScreenFitSmoke` 19/19，8 剧本批跑 exit 0 + spec 55/55 + web↔Unity 40/40。
> `CgFfCameraAudit` 的 `savg12071-cam-miss-no-worse` FAIL 是 2026-11-13 既有问题（`out/ff_audit_final.log`，同样 `op26@266`），与四任务无关。

### 2026-11-22 四任务速查（详见 `D:/手游文件夹/tkfm/work/tmp/agent_reports/`）

| 任务 | 落点 | 口径 |
|---|---|---|
| 更新后对白"〔未收录文本〕" | `CgDevicePipeline.StageStringdata` | P3 对白表**恒重写**（旧版 sc.json 存在即跳过 → 更新新台词落空）；回归 = CgUpdateImportSmoke E 段 11 项（基线导入→带新 TextData 的更新包→断言 sc.json 含新条目） |
| 设置页 on/off 胶囊白板 | `CgUiSpriteExporter` + `Resources/UiSeed` | 双因：种子缺 `ui_btn_pill_on/off.png` + skin.json 旧版；P7"锚 JSON 在→整目录跳过"老数据根永远补不进。种子已对齐 PC（32 文件），P7 改逐文件幂等；实机无需重装，下次导入/更新管线自动补齐 |
| 图鉴选人自动重定位 | `CgGallery.Select` | 删 ScrollToSelected（BuildStrip 打开/切筛选路径保留）；预取窗口按当前视口 + 选中卡索引直接入队；冒烟 `select-no-reposition`，窗口断言 25→26 |
| 角色鉴赏触摸系统 | `CgCharaViewerUi` | 仿原作看板娘：Touch_00/01/02 prefab 真值多边形分区（PNPOLY，面积升序小分区优先）、反应动画分区优先 Act_11/12/13 → 随机 Act_NN → AVG_Hit 兜底、播完回 AVG_Idle、语音池 `(charID-9001)*1000`、连点 3s/5 次特殊反应（UI_Home 真值常量）；Interactive 服务器表缺失 → 分区→Act 映射等 7 项推断，见 task4 报告 |
| 角色鉴赏网格选人（2026-11-22 晚） | `CgCharaGridUi.cs`（新）+ `CgCharaViewerUi` 重构 | 右侧文字列表退场 → 全屏 4 列网格选人页 + 鉴赏页双状态（同画布 GridRoot/ViewerRoot 切换）；筛选弹窗复刻 CgGallery（自包含，不改图鉴本体，搜索含 cgs title/script/cast 逐字段同构）；缩略图 P1 分批移植（竖向「首可见卡」驱动）；冒烟 58→85 |
| 鉴赏页增强（2026-11-22 晚，任务 B） | `CgCharaViewerUi` + `CgActors` 只读探测 | 原样显示（删 FitSpine，bounds 中心平移 (0,-52)；cb10001 1432×1823≈114% 屏高）+ 衣架换装（BtnR1/R2/R3→cb&lt;id&gt;_&lt;cloth&gt;，HasClothPrefab 探测置灰）+ 束身衣暴露度（SetCharSkin default/Lv1..Lv3 循环）+ 缩放条（0.5..2.5 步进 0.1 双向）+ 拖动（抑制一次点击；钳制=相对居中基线的偏移包络 DRAG ±860/−870..+2070——原样 scale=1 基线 cb10001 y≈-1596 在绝对界外）；bundle_index 对账：cb10001 三变体齐全、253/287 多变体、34 个单变体全不在 gallery 212 人内（置灰场景用 cb10943 探测断言）；冒烟 85→123 |

> 统一重跑（2026-11-22）：`CgPlayerProbe` **265/265**、`CgUpdateImportSmoke` **53**、`CgDevicePipelineSmoke` 失败 0（text.sc 149688=149688 对账）、`CgGallerySmoke` 52 ALL PASS、`CgCharaViewerSmoke` 58/58（任务 B 后 **123/123**，见 out/chara_smoke_taskB.log）、`CgHomeSmoke` 75/75（pill 断言含）、`CgSettingsSmoke` 27/27。

### 2026-12-01 四项实机反馈（详见 `D:/手游文件夹/tkfm/work/out/四项实机反馈修复_2026-12-01.md`）

| 任务 | 落点 | 口径 |
|---|---|---|
| 鉴赏页去标题带 | `CgCharaViewerUi.BuildTopBar` / `SpineViewTopY` | 删 104px 顶栏带与「角色鉴赏」标题（改为浮动返回胶囊 + 居中角色名）；可视区顶 696→796，头顶实测 696→783 |
| 语音页去羁绊锁 | `CgCharaViewerTouchUi.RebuildVoiceSlots` | 22 槽恒显恒可点（不再按 rare/ kizuna 过滤），缺音频只压暗图标 |
| 导入/更新页美化 | `AndroidImportUi`（整份重做） | 设计宽 1242 + UIBak_045 白卡 + UIbtn_006/005 + 重字标题 + 深浅配色；`SetBusy` 工作期藏按钮；新增 `CgImportUiProbe` 出图 |
| 更新后角色变少 | `CgStage.ReleaseSharedBundlesForImport` / `ScanCbSpines` / `BuildGallery` / `LandExtraFiles` | 根因 = 同进程已加载 bundle 再载返回 null（22 cb + 8 音频包打不开）→ 管线前释放；偏移探测+重试+旧索引兜底（`cb_spine_index.json`）+ 缩水护栏；派生元数据不落更新包快照 |

> 统一重跑（2026-12-01）：`CgCharaViewerSmoke` **220 项 ALL PASS**、`CgUpdateImportSmoke` **56/56**、`CgDevicePipelineSmoke` 失败 0、`CgCharaShot` ALL PASS、`CgGallerySmoke` ALL PASS、编译 0 error。

### 2026-12-01 第二轮七项实机反馈（详见 `D:/手游文件夹/tkfm/work/out/七项实机反馈修复_2026-12-01.md`）

| 任务 | 落点 | 口径 |
|---|---|---|
| N 卡划入「单人」 | `build_gallery.build_spines` / `CgGalleryBuilder.BuildSpineItems` | solo 门槛 `isOpen==1 && rare>=1` → **只看 isOpen**（239/63/5/3）；连带 `CgCharaViewerUi.SelectChar` 找不到 `chars[]` 时回退 `ShowChar(id,-1)` |
| 眼睛钮隐藏 UI | `CgCharaViewerUi.SetImmersive` + `BuildViewTopButtons` | 游戏 `TopRight/View` = UIbtn_022（`btn_eye`）；藏 `ViewerRoot` 下除 TouchArea/BtnEye/Talk 外全部，退出逐条恢复；不跨页（Close/BackToGrid 先复位） |
| 语音页待机静音 + 选中视觉 | `CgCharaViewerTouchUi.TickIdle`/`OpenVoicePage`/`ApplyVoiceSlotHighlight` | 语音页开 = 待机计时冻结 + 掐触摸语音；选中行提亮渐变 + 左侧 `#FFE9A8` 竖条 + 图标放大 1.18，按语音时长回落 |
| 触摸动作三分支（"不是都有动作/只有一个"） | `PlayNextLine`/`AniNameOf`/`IdleNameOf` | `NextInteract` 判等 `AVG_Idle` 整块跳过（`EAvgAniKind` 4 = 2956/3671 行）；`ani 1..3` → **固定常量 `Hit`**（CHAR_HIT_NAME）；`ani>9` → `Act_NN` 且该骨真有才播 |
| 双人适配 | `CgActors.twinSkel/EmoteOn/SkelForActor` + `build_touch`/`StageTouchJson` 的 actor/talker | `GTwinsSpineCharObj.PlayAni/ChangeEmo` 的 `charidLeft==npcID ? 副骨 : 主骨`（csel 0xF0/0x30）；npcID→骨表按 **`SkeletonAnimation.gameObject.name`** = `model_<成员ID>`（不是 parent）；双人气泡按 `talkerID` 加说话者行 |
| 鉴赏 → CG 跳转 | `CgCharaViewerUi.PressCgJump`/`CgGallery.OpenAtCharacter` | 图标 UIbtn_041（`btn_cg`），单人 + 图鉴有该角色才显示；跳转 = `Close()` → `OpenAtCharacter(id)`（**不能** `Open()` 后再 `Select()`：Play 模式 Open 是分帧协程，选中会被 Refresh 的"回第一张"覆盖）；跳转前 `ResetFilters`，否则残留筛选把目标角色滤掉；edit-mode 用 `CgLookup` 注入口径 |
| 气泡用对素材（九宫格倍率反了） | `CgCharaViewerTouchUi.UiSliceMul` + `CgCharaGridUi.SliceMul` | **上屏边框 = border ÷ pixelsPerUnitMultiplier**（同 CgHomeUi.PillMultiplier）→ 应为 `1242/720=1.725`；旧值 57.97 让边框只剩 3.8px、气泡被当白带拉伸。高度下限回 119（= T+B 上屏值），单行≈等比缩放 |

> 重跑：`CgCharaViewerSmoke` **222**、`CgGallerySmoke` **67**、`CgUpdateImportSmoke` **56**、`CgDevicePipelineSmoke` 失败 0、`CgCharaShot` ALL PASS。
> APK（2026-12-01 09:49）：`D:/Unity/exp/out/apk/TkfmPlayer.apk` 97MB，只留 Development、`debuggable=true`、0 error；导入页外置前后三张出图逐像素一致；构建稳态 58.4s（详见下节三档实测）。

### 2026-12-01 第三轮实机反馈（分批；本轮 #2，详见 `D:/手游文件夹/tkfm/work/out/表情动作互斥_2026-12-01.md`）

| 任务 | 落点 | 口径 |
|---|---|---|
| 触摸表情 × 动作互斥（#2） | `CgActors.emoGuard`/`ApplyEmoGroup`/`RestoreEmoGuard` + `CgCharaViewerTouchUi.EmoGuardMissingOf` | 根因不是概率：`Hit` 的 `AttachmentTimeline` 在 t=0 把 `Emo_*` 摘 null，10001 只在 0.07s 装回 `Emo_07`（其它表情整段空）；`Idle` 则整段不装回。`ChangeEmo` 真值只写 alpha ⇒ 修法 = `ApplyEmoGroup` 记「当前组可见槽」，挂 `SkeletonAnimation.UpdateComplete`（state.Apply 之后、渲染之前）按当前皮肤装回 setup 附件；**不钉 alpha**（`AnimationState.Apply` 只回填 attachment；10198 `Act_11` 有 `Emo_09_X` ColorTimeline，钉 alpha 会压掉淡变）。`ReleaseAll` 先退订。探针 `TouchEmoProbe`：修复前 `badFrames=3` → 修复后 0；冒烟新增 `t-touch-emo-guard-hit`（0/12）、`t-touch-emo-guard-other-emo`（0/30），`CgCharaViewerSmoke` **227 PASS / 0 FAIL** |

### 2026-12-02 第三轮六项实机反馈（#3 暂缓；详见 `D:/手游文件夹/tkfm/work/out/六项实机反馈_2026-12-02.md`）

| 任务 | 落点 | 口径 |
|---|---|---|
| #1 破衣演出（**2026-12-04 重逆向后重做，推翻本条旧口径**） | `CgCharaViewerTouchUi.EnsureBreakFlash` + `gallery/ui/{ef_gradient2,ef_water_002,smoke_sheet,ef_s4}.png` + UiSeed 四份 `.bytes` | 游戏里这层不是 ef61103 三层图，而是 **`UI_Home/ef62058` 的 7 个子发射器**（Fog / Fog(1) / Water / WaterSheet / Gradient / Glow / Glow(1) / Twinkle / Blink）。触发链已核实：`UI_Home.ClickMainPic @0x2324F34` 末尾对 `mSpineClickEff(+0x408)` SetActive(false→true)，该字段由 `OnLoadComplete` 的 `FindChildGameObjectByName` 按名绑定（`ef62058` = metadata 字面量 #15890），且只在 `InteractData.isBreakCloth(+0x1A)=1` 时执行。播放器逐层复刻：sortingOrder、材质贴图、Box/Circle 尺寸、burst/rate、startLifetime/startSpeed、颜色与 sizeOverLife 全部取序列化原值，总时长 **2.0s**（lengthInSec）；坐标 `BfUnit=720/1242`（游戏设计宽 1242）。**两处容易写反的真值**：Blink 的 ColorModule 是**关闭**的（闪烁靠 sizeOverLife）；Twinkle 起始 α=1、保持到 47.9% 才淡出。曲线取值 = `scalar × curve`（Glow(1) 的 0.837→1.0 实际 1.005→1.2）。旧 key `screen_smoke`/`screen_water`/`screen_cum` 均已不引用；核实记录见 `work/out/破衣特效_重逆向_2026-12-04/核实结论_2026-12-04.md`。**坐标原点 = 屏幕底边**（`BfOriginY=-800`，画布 y = 底边 + 游戏 y×BfUnitY）：三层 `shape.pos y=1500` + 高 3000 只有按底边解释才是「从底边铺满一屏」，按屏幕中心解释会只盖上半屏（2026-12-05 实机 bug，下半屏只剩 10 颗淡烟 + 11 颗小水珠）；探针 `ux-break-covers-screen` 守住 fog/water/gradient 三层覆盖 `[-800..800]` |
| #2 10057 触摸表情消失 / 静止时没表情 | `CgActors.emoGuard` / `RebuildEmoGuard` / `ResolveEmoAttachmentName` / `RestoreEmoGuard` | ① 10057 的 `Emo_02..08` in skeleton `SlotData.AttachmentName=null`（附件只在 skin，名字=槽名）；② 它的 `AVG_Idle` 会把 `Emo_00`（默认脸）摘成 null，装载后到动画后段之前「脸上没有任何表情」。修法：守卫改成「按 A>0 现扫 + 名字三选一（setup 名→槽名→当前附件名，必须能在当前皮肤/默认皮肤查到）」，**装载期(HideNonDefaultEmo)/换肤/换表情后都 `RebuildEmoGuard`**；`RestoreEmoGuard` 只在附件被摘成 null 时补回、查不到名字就跳过（**绝不写 null**）。`TouchSpineProbe` 实测：rest 时 `Emo_00` 由 null→可解析附件；换肤 1→2→3→1 的「A>0 且附件 null」槽数不再跳变 |
| #4 顶部分类去数字 | `CgCharaGridUi.SyncCategoryTabs` / `CategoryLabel` | 顶部只写分类名（条数只留在筛选弹窗分类节）；名字保持游戏原文 **`敌人/换装`**（用户口径：宁可文字多出去一点也不改文案），`horizontalOverflow=Overflow` 单行居中、不折行 |
| #5 气泡自动消失 | `CgCharaViewerTouchUi.PlayNextLine`/`TickInteract`/`EndInteract` | 真值 `NextInteract @0x244af00`：有语音/动作 → 末条播完 + **0.5s**（mCountEnd=0x3f000000）；都没有 → **3.0s**（常量池 0xbe1b30）；`InteractEnd @0x244a1b8` 隐两个 talkGrp。旧实现只在语音在播时递减、EndInteract 不隐气泡 → "永远不消失"。**顺带修** `TrackEntry.Delay` 语义：它是"距上一条动画开始"的绝对时刻，上一轮把间隙直接传进去 → `Act_13` 只播 0.07s 就被待机顶掉；现传 `actDur+delay`（0 仍传 0） |
| #6 声音鉴赏显示台词 | `CgCharaViewerTouchUi.RebuildVoiceSlots`/`ApplyVoiceSlotDetail` | 点槽就地向下展开台词（行 71→71+h，pivot 顶对齐），文本 = touch.json 同 voiceID 行的 sc 台词；全量 5830 槽命中 1596（27.4%），其余显示「（无文本）」 |
| 复合 bug：破衣/换装后大片 spine 部件消失 | `CgActors.SetupAttachmentOn` | 上一版让 `SetupAttachmentOn` 优先取「槽当前附件名」，`SetCharSkin` 先 `SetSkin(new)` 再逐槽装附件 → 拿到的还是**旧皮肤**的名字（`BodyU_Lv1_1` 等），新皮肤里查不到 → 写 null → 部件成片消失；再触发一次时槽已是 null，回落到 setup 名才正常。现改回**setup 名为主**（与皮肤无关），只有表情槽 setup 为空时才按槽名兜底。`TouchSpineProbe`：10057 换到 Lv2 时 visNull 11 → 1，Lv3/Lv1 亦然 |
| #3 气泡九宫格排版 | — | 用户本轮明确暂缓，未动 |

> 验证：`TouchEmoDump --ids 10057,10001` 全 0；`TouchUxProbe` **9/9 PASS**（`-executeMethod TouchUxProbe.Run`）。
> **2026-12-05 探针自退出修正**：原版跑完断言不退出，Editor 一直挂 batchmode（实测断言 1 分钟内已打完、进程不退，外部误判"20 多分钟没结果"）。现在每阶段打 `phase ... t=Ns` 心跳、所有等待循环带 wall-clock 上限（破衣 8s / 气泡 30s，超时记 FAIL 并注明）、结束在 `isBatchMode` 下 `EditorApplication.Exit(code)`；**命令行必须带 `-quit`**。实测全程 35s（断言运行 6.9s）、退出码 0。

### 2026-12-03 第四轮实机反馈（三项：原点标记 / 导入说明残留 / 半屏黑回归）

| 任务 | 落点 | 口径 |
|---|---|---|
| #1 角色鉴赏「原点标记」 | `CgStage.Build` | AvgBg/PageBg 背景精灵建出即带 4×4 白占位贴图、SpriteRenderer 默认 enabled → 未装载背景时世界原点 (0,0)=画面正中一个白点（鉴赏页没有全屏底图，深色底上最明显）。改为 Build 起三张背景精灵一律 disabled，真正上屏由 `SetAvgBg`/`AttachPage` 打开。冒烟新增 `bg-placeholder-hidden`（avg=true 来自剧情 initBg，page/mask 必须 false） |
| #2 解析阶段残留导入说明 | `AndroidImportUi.BeginProgress` + `CgUpdateImportFlow` | 系统选择器返回后的复制阶段 / RunWorker（标题取状态行首行）/ RunPipeline 调 BeginProgress：清空并禁用正文、换标题；结果页 `WaitForIntro→SetMessage` 原样恢复。`CgImportUiProbe` 的进度页出图同步改 |
| #3 夏日 露露 h1/h3 半屏黑（回归） | `CgPage.CaptureBackgroundTexNames`/`SetupPageBackgrounds` + `CgStage.CompositeAlpha` | cg10301 前景四边形 `Background (1)` 材质是双贴图：`_MainTex`=cgbg10301b_rgb（alpha 恒 255）、形状在 `_AlphaTex`。2026-11-20 Bug1 改成「抓到的 _MainTex 优先」后把无 alpha 原图贴到 Sprites/Default → 不透明深色矩形盖住半屏（h1=savg10301 / h3=savg10303 共用 cg10301；h2 用 cg10302 所以正常）。修法：抓取快照带 `_AlphaTex`，取图优先级 ① `Stage.CompositeAlpha(main,alpha)` 现场合成（与 alpha_png 同算法，设备端无 alpha_png 也可用）② alpha_png ③ 无掩码时才用 _MainTex；有掩码但合成失败则不画该层。探针新增「cg10301 前景层带 alpha」（fgTex 必须 `_rgba`） |

> 验证：`CgPlayerProbe` **266 PASS / 0 FAIL**（fgTex=cgbg10301b_rgb_rgba）；`CgCharaViewerSmoke` **271 ALL PASS**（含新 `bg-placeholder-hidden`）；编译 0 error。
> APK：`D:/Unity/exp/out/apk/TkfmPlayer.apk`（2026-12-03 19:23，110 MB，`TkfmPlayerApkBuild.Build` / IL2CPP+ARM64 / result=Succeeded / errors=0；旧包备份 `TkfmPlayer_20261203_1641.apk`）。

## 二、常用命令

```bash
U="D:/Unity/2022.3.62f2/Editor/Unity.exe"; P=D:/Unity/exp/p3895
# 通用形式：$U -batchmode -projectPath $P -executeMethod <类>.Run -logFile <日志> [-quit] [-- <参数>]

$U -batchmode -projectPath $P -executeMethod CgPlayerProbe.Run -logFile out/probe.log -- --dump D:/Unity/exp/out/probe/probe.json
$U -batchmode -projectPath $P -executeMethod CgSettingsSmoke.Run -logFile out/settings_smoke.log
$U -batchmode -projectPath $P -executeMethod CgUpdateImportSmoke.Run -logFile out/update_import_smoke.log -quit
$U -batchmode -projectPath $P -executeMethod CgFfCameraAudit.Run -logFile out/ff_audit.log -- --scripts 10091,11302,12071
$U -batchmode -projectPath $P -executeMethod CgLoadingSmoke.Run -logFile out/loading_smoke.log -quit
$U -batchmode -projectPath $P -executeMethod CgGallerySmoke.Run -logFile out/gallery_smoke.log
$U -batchmode -projectPath $P -executeMethod CgDialogSmoke.Run -logFile out/dialog_smoke.log
$U -batchmode -projectPath $P -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log
$U -batchmode -projectPath $P -executeMethod CgCharaViewerSmoke.Run -logFile out/chara_smoke.log
$U -batchmode -projectPath $P -executeMethod CgCharaShot.Run -logFile out/chara_shot.log
$U -batchmode -projectPath $P -executeMethod CgPlayerCli.Run -logFile out/cli.log -- --script 10091 --dump D:/Unity/exp/out/cli/10091.json --shots D:/Unity/exp/out/cli --shot-cmd 40
$U -batchmode -projectPath $P -executeMethod CgPlayerCli.Run -logFile out/cli_scripts.log -- --scripts 10091,10282,11302,11761,12021,12071,11961,11912 --dump "D:/Unity/exp/out/cli_scripts/{sid}.json"
$U -batchmode -projectPath $P -executeMethod CgPlayerCli.Run -logFile out/vid.log -- --script 10111 --showcase --speed 2 --video D:/Unity/exp/out/video/cg10111_showcase.mp4 --ffmpeg "<imageio_ffmpeg 的 ffmpeg.exe>" --video-start-cmd 13 --video-max-seconds 100
# CLI 全部参数：--script|--scripts --lang --aspect --speed --seed --dump --shots --shot-cmd --max-sim --diag --showcase --video --ffmpeg --video-start-cmd --video-max-seconds

python D:/手游文件夹/tkfm/work/player/tools/check_script_unity.py          # 8 条 spec 断言
python D:/手游文件夹/tkfm/work/tools/audit_unity_coverage.py --all --pool-out work/out/coverage/pool_all.txt
python D:/手游文件夹/tkfm/work/player/tools/sweep_scripts_unity.py --n 60 --seed 20261105
python D:/手游文件夹/tkfm/work/tools/export_unity.py --all --jobs 10       # 全量数据导出（215 页 + 287 cb + 2262 剧本）
python D:/手游文件夹/tkfm/work/tools/build_gallery.py [--sync-unity]      # 图鉴数据
python D:/手游文件夹/tkfm/work/tools/export_ui_skin.py                    # 皮肤 → playerdata/ui
python D:/手游文件夹/tkfm/work/tools/export_ui_loading.py                 # loading 素材
python D:/手游文件夹/tkfm/work/tools/export_ui_dialogue.py                # 对白框素材 + 字体
python D:/手游文件夹/tkfm/work/tools/export_char_names.py                 # 说话人名字表
```

数据目录 `D:/Unity/exp/playerdata`（env `TKFM_PLAYERDATA` 或工程根 `playerdata-path.txt` 可覆盖，由工作区 `export_unity.py` 生成，**不在本仓库**）；
`scripts/text/audio` 只读复用 `work/player/public`。`CgData.ResolveDataRoot()` 顺序：env → playerdata-path.txt →
`D:/Unity/exp/playerdata` → persistentDataPath/playerdata → `getFilesDir()/playerdata` → StreamingAssets；
**设备上只有后两者中的 persistentDataPath / getFilesDir 是真路径**（StreamingAssets 在 APK 内是伪路径，`File.*` 读不了）。

### Android APK

```bash
$U -batchmode -projectPath $P -executeMethod TkfmPlayerApkBuild.Build -logFile D:/Unity/exp/out/apk/player_build.log -quit
# 对照构建（只留 Development 的产物另存，不覆盖主 APK）：上条命令末尾加 -- --alt
python D:/手游文件夹/tkfm/work/tools/pack_apk_payload.py --clean      # 打载荷（硬链接，manifest.unity.web_public 清空）
python D:/手游文件夹/tkfm/work/tmp/check_apk_payload.py               # 上机自检
python D:/手游文件夹/tkfm/work/tools/pack_apk_payload.py --install    # 装机投数据
```

包名 `com.tkfm.cgplayer`。**真机数据根 = `/data/user/0/com.tkfm.cgplayer/files/playerdata`（内部）**；外部 `Android/data/...` 应用自己 Permission denied，
MuMu 上 `--install` 只推外部会读不到（真机非 MuMu 走外部即可）。adb daemon 两次 shell 之间会被回收 → 每次先 `adb start-server` + `adb connect`，或直接用 `emulator-5554`；
灌数据 `adb push` 到 `/data/local/tmp` 再 `run-as <pkg> cp`，大目录必须分批 ≤120（一次性万级文件会 `std::bad_alloc`）；
Git Bash 传 `/storage/...` 要 `export MSYS2_ARG_CONV_EXCL='*'`。日志 `adb logcat -s Unity`。
**构建耗时**：`Detecting Android SDK` 原 645s（sdkmanager 拉远端清单卡慢超时），`TkfmPlayerApkBuild.SilenceSdkManagerNetwork()` 注入 `SDKMANAGER_OPTS` 指向本机 1 端口代理使其立即 ECONNREFUSED；
核对 `grep "Detecting Android SDK took" <日志>` 应降到个位数千毫秒；别清 `Library/Bee`，Defender 排除工程目录。
**2026-12-01 实测三档**（`out/apk/player_build*.log`）：① 改 C# + `Development|AllowDebugging` = **197s**（IL2CPP 123.5s / Gradle 42.9s）；② 切成只留 `Development` 的**首次** = **330s**（配置切换令 Bee 缓存全失效，C++ 编译单元 132→450，一次性成本）；③ 同配置**第二次**（无 C# 改动）= **58.4s**（IL2CPP 仅 5.1s / Gradle 30.7s / SDK 18.2s）。
 ⇒ 真正省时的不是去掉 AllowDebugging 本身，而是**把版式参数外置到 `UiLayout/import_ui.json.bytes` 后不再改 C#**：稳态从 ~197s 降到 ~58s。去掉 AllowDebugging 的收益是产物瘦身（APK 130→97MB、il2cpp 产物 814→584MB，去掉 54 个 `_Debugger.c` 与 799MB dbg.so）；`android:debuggable=true` 实测仍保留，`--enable-debugger` 消失，`run-as` 可用。

与 web 对账（改行为后必跑）：

```bash
node D:/手游文件夹/tkfm/work/player/serve.mjs &
cd D:/py-uv && uv run --with playwright python D:/手游文件夹/tkfm/work/player/tools/dump_unity_baseline.py
python D:/手游文件夹/tkfm/work/player/tools/compare_unity_baseline.py   # 30 项全 PASS 为干净
```

## 三、验收基线（回归对齐这些数字）

| 项 | 基线 |
|---|---|
| CgPlayerProbe | **265/265**（2026-11-22 起；早期 259/259 → 175/175；含 D24–D28、语音路由、Background(1) 回归） |
| CgFfCameraAudit | **64/64**（8 剧本×8 项；`savg12071-cam-miss-no-worse` 为既有 FAIL） |
| CgDialogSmoke | **57/57**（1242 版式、说话人、三键、日志模态、SKIP 卸载、下拉隐藏 14 项） |
| 8 剧本无头批跑 | 全部到结尾、0 错误、pc==cmds；`check_script_unity.py` spec **55/55** |
| 与 web 逐 pc 对账 | **40/40**（endKind/opCounts/相机 1e-3/页面/op25 硬关集合） |
| CgGallerySmoke / CgSettingsSmoke | ALL PASS；9 个冒烟统一重跑 ALL PASS |
| 渲染品红 | 0 |
| 单剧本耗时（speed 8） | ~3s |

## 四、踩坑速查（细节见 `work/out/unity-cg-player.md` §五）

1. 材质替换**就地**（图集页/blendModeMaterials/renderer 共享对象）；DX11 上 Android-blob shader 的 `HasProperty("_MainTex")` 不可信，直接读 `mainTexture`。
2. `ExposedList<T>` 不实现 IList：走 `Count`/`Items` 反射；`Slot.A` 可写但 r/g/b/a 内部字段不可见。
3. UI 尺寸一律按设计宽 **1242** 换算（CgStage.UiRoot 是 ConstantPixelSize），别写死像素。
4. cb bundle 禁全量 `LoadAllAssets`（2048² 贴图 OOM），只装 actorAy 命中的 cb + cb00000；savg 资源名是 `savg{0:D5}`，avgdata.json 键不补零，否则 339 个小号剧本丢数据。
5. 无头手泵帧用 `DestroyImmediate`（不走 PlayerLoop，`Destroy` 永不落盘）；逐 pc 快照在 `Runner.Tick` 之前取。
6. 剧本 JSON 顶层是对象（cmds 在 `cmds` 键下）；manifest `prefab` 不带 `.prefab` 扩展名。
7. Censors = 运行时马赛克贴图，按游戏默认禁用；`SkeletonRendererCustomMaterials.OnEnable` 每次激活都会灌回覆盖，必须在 op16 复用路径与 cb 显示点重跑 `RemoveCensorSlotMaterials()`。
8. spine-csharp 3.8：`Atlas.pages` 私有（反射取），`Skeleton` 用 `SetSkin(string)` 而非 SetSkinByName。
9. 抓帧配速：每帧 dt×Speed，每 `round(2/Speed)` 帧取 1 帧 = 恒 30fps。
10. `export_unity.py` 大 bundle × jobs=10 会 MemoryError（`f.read()+data[1:]` 翻倍内存），已改 `seek(1)` 零跳；完成标记 + 版本标记支持断点/升版重导。
11. 人声两槽请求号防乱序；**快进不出声但仍返回时长**；BGM/循环轨同类竞态未修。
12. 分屏门槛是 manifest `resizeableActivity`，不是渲染逻辑。

## 五、外部引用（不在本仓库）

| 资源 | 路径（相对 `D:/手游文件夹/tkfm/`） |
|---|---|
| 行为规范/逆向结论 | `work/player/docs/cg-playback-logic.md` |
| APK 播放器最终形态与路线 | `work/out/apk-player-final.md` |
| 播放器验收与结构 | `work/out/unity-cg-player.md`；总索引 `work/out/unity-index.md` |
| 数据生成 / 载荷打包 | `work/tools/export_unity.py` → `D:/Unity/exp/playerdata`；`work/tools/pack_apk_payload.py`；自检 `work/tmp/check_apk_payload.py` |
| 对账脚本 | `work/player/tools/{dump_unity_baseline,compare_unity_baseline}.py` |
| 视频产物 | `D:/Unity/exp/out/video/*.mp4` |
| rotate:270 结案 | `../TODO-spine-rotate270.md`、`../FINDING-rotate270.md` |

### 2026-12-06 五项（导入重启 / 回忆素材 / 页头统一 / 动态三角 / 图标）

| 任务 | 落点 | 口径 |
|---|---|---|
| 导入「完成并重启」 | `CgUpdateImportFlow` + `TkfmRestart.java.txt` + `TkfmAndroidPostprocess` | 设置页成功页「完成并重启」（按钮/Esc 都重启、进程级）、失败页「重试/返回」；重启跳板必须 `android:process=":restart"`（Unity `UnityPlayerActivity.onDestroy` 会 `killProcess(myPid)`，同进程跳板会被一起杀）；首次启动入口不变；`CgUpdateImportSmoke` **79** |
| 启动期种子同步 | `Import/CgSeedSync.cs` + `CgPlayerBootstrap.Start` | `<dataRoot>/.seedver` 身份戳（null→PackageManager lastUpdateTime/versionCode + base.apk 大小/mtime + SeedSetRevision）+ 逐文件内容 CRC 比对；4 目录 + memories.json；Editor 跳过（`TKFM_SEED_SYNC=1` 强制）；消费端内置种子兜底；`CgSeedSyncSmoke` **36** |
| 页头统一 | `CgPageChrome.cs` + 三角 UI（`CgCharaGridUi`/`CgCharaViewerUi`/`CgGallery`） | 设计帧 1142×2588、画布 K=1600/2588；返回键 276×120 @(-13,-168)、标题条中心 440 高 122、页签中心 280 高 128、网格视口上沿 480×K=296.75；CG 图鉴新增返回键 + 标题条（主区上沿 311.7）；回忆页几何不变 |
| 回忆背景动态三角 | `CgMemoriesFx.cs` | 三组粒子真值回放：Glass 加色 Quad + 5×1 帧（仅寿命前 28.6% 可见）、Dust 2×2 碎片按速旋转上飘、Ball 4/s+burst30；`FxUnit=100`（推断）；真值 dump `work/out/memories_bg/fx/` |
| APK 图标 | `Icons/Android/` + `TkfmAppIcon.cs` + `TkfmAndroidPostprocess` | legacy/round 各 6 档 + 自适应前景 5 档（108–432）；自适应 XML 必须写 **launcher 模块**（Unity 2022.3 自己生成的 anydpi-v26 引用默认 Unity 方块、同名资源 app 模块优先）；`color/tkfm_app_icon_bg` + `mipmap/tkfm_app_icon_fg` |

> 回归：17 项冒烟/探针全过（`out/final_regress_1206_summary.txt`）、`CgPlayerProbe` **327/0**；正式 APK
> `D:/Unity/exp/out/apk/TkfmPlayer.apk`（12-06 22:05，110MB，Succeeded/errors=0）；MuMu 实机：种子同步
> 补写 46/检查 195（1092ms）、「完成并重启」pid 5347→6758、桌面图标为头像。未 commit。

### 2026-12-19 三项（说话人名富文本 / 无文本 CG 展示门不自动播放 / APK 应用名）

- **#1 说话人名富文本（实机 bug）**：`CgDialogUi` 的 `NewText()` 统一 `supportRichText=false`，而
  `CharacterStr` 有 22 条名字带 `<color=...>`（如 59346 `<color=#E1A8D5>娜娜猫</color>`）、
  jp 13008 带 `<size=48>` → 屏幕上原样显示标签。真值 prefab `UI_Avg/CanvasTextBack/TextName` 与
  `CanvasLog/Viewport/Content/TextObj/TextName` 的 `m_FontData.m_RichText=1`（uis.bundle typetree）。
  修：`SpeakerText`（`BuildDialog`/`BuildHeadless`）与 `RebuildLog()` 的名字 `Text` 单独
  `supportRichText=true`；正文仍关（`CgText.StripTags` 已剥标签）。验证：`CgDialogSmoke` 用
  59636 绿色局部标签名渲染出绿色像素（green=960）、`log-name-richtext`、ALL PASS（102 项）。
- **#2 新配置「CG展示不自动播放」**（设置子页第 5 行，默认 ON）：`CgRunner.NoAutoInTextlessCg`
  （PlayerPrefs `tkfm.cg.player.v1.noAutoTextlessCg`，`CgHomeUi.DefaultNoAutoTextlessCg=1`；
  `CgPlayerBootstrap.SetNoAutoInTextlessCg` 即时写入）。无文本 CG 展示门 = `WaitForAdvance` 的
  `textlessCgGate:true` 调用点（op16 `args[7]<1` 的 ShowCGPic 尾门、op65534 CgSettingOver 门）：
  自动播放时这些门不武装 `autoTimerAt`、等点击；被抑制时点击不受 F4 `ClickAdvancesInAuto=false`
  拦截；快进（`fastForward`）不受抑制（长按快进仍推进）。Showcase 录制与 `CgFfCameraAudit`
  基线显式 `NoAutoInTextlessCg=false` 保持无人值守连续跑。设置子页 4→5 行：内边距 34/20→20/16、
  行间距 14→12（`SettingsLayoutFits` 断言不溢出、不压底部按钮）。验证：`CgPlayerProbe` 新增 4 项
  （默认抑制 6.6s 不推进 / F4=OFF 点击可推进 / 配置 OFF 后 AutoNextMs 自动推进 / 快进仍推进）
  **331 PASS / 0 FAIL**；`CgHomeSmoke` ALL PASS（含 noauto-*、p4b-*、胶囊等比/倍率/文字版式）；
  `CgFfCameraAudit` ALL PASS；`CgSettingsSmoke`/`CgGallerySmoke` ALL PASS。
- **#3 APK 应用名**：`ProjectSettings.asset productName` 与 `TkfmPlayerApkBuild.ConfigurePlayer`
  改为「天下布魔资源播放器」（旧 TkfmPlayer；包名仍 `com.tkfm.cgplayer`，APK 产物路径仍
  `D:/Unity/exp/out/apk/TkfmPlayer.apk`）。正式包 12-19 01:37，64MB，`--rel`，`result=Succeeded/errors=0`；
  `resources.arsc` 的 `string/app_name` 已解析为「天下布魔资源播放器」，manifest icon/roundIcon 不变。
  首页标题仍「天下布魔 CG 播放器」（仅改 APK 名）。未 commit。

### 2026-12-20 应用名缩短 + 版本 1.0.1

- 应用显示名（`productName` / launcher `app_name`）由「天下布魔资源播放器」缩短为「**tkfm资源播放器**」
  （减少桌面图标下字符截断）；`ProjectSettings.asset` 与 `TkfmPlayerApkBuild.ConfigurePlayer` 同步。
- 版本号：`bundleVersion` 1.0 → **1.0.1**，`AndroidBundleVersionCode` 1 → **2**（覆盖安装需 versionCode 递增；
  种子同步身份戳含 versionCode/lastUpdateTime，升级后会重跑一次种子同步，属预期）。
- 重新构建正式包 `D:/Unity/exp/out/apk/TkfmPlayer.apk`（12-20 20:55，64MB，`--rel`，result=Succeeded/errors=0）；
  解析成品 manifest：`versionCode=2 versionName=1.0.1`，`resources.arsc` `app_name=tkfm资源播放器`（旧长名已不存在）。
- 改动与 12-19 三项一并 commit/push 到 `origin/main`。
