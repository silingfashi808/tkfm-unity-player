# p3895 —— 《天下布魔》CG 播放器 Unity 工程

Unity 2022.3.62f2 工程。两条主线：**TkfmPlayer（CG 播放器，已完成移植与验收）** 与
**TkfmCgProbe（APK 真机渲染探针，已结案）**。 spine-csharp 3.8 运行时随库内嵌。

> 行为规范与逆向结论的**唯一权威**在隔壁工作区：
> `D:/手游文件夹/tkfm/work/player/docs/cg-playback-logic.md` 与 `work/out/unity-cg-player.md`。
> 改播放器行为前先读后者（本文只做工程索引，不复述语义）。

## 一、目录索引

| 路径 | 类型 | 说明 |
|---|---|---|
| `Assets/TkfmPlayer/` | **核心交付** | CG 播放器运行时（11 个 C# 文件，职责见下表；含 2026-11-04 CG 图鉴） |
| `Assets/Editor/CgPlayerCli.cs` | 工具 | 批处理入口：无头跑剧本 / 抓帧 / **showcase 视频录制**（ffmpeg stdin 管道） |
| `Assets/Editor/CgPlayerProbe.cs` | 工具 | per-op 单测（web 端 probe_cg_ops 的 53 项断言移植），退出码 0 = 全过 |
| `Assets/Editor/CgGallerySmoke.cs` | 工具 | **CG 图鉴 edit-mode 冒烟**：215 角色/621 槽、属性/稀有度/职业筛选、原生预览、真实按钮点击 + 布局矩形断言 |
| `Assets/Editor/CgSettingsSmoke.cs` | 工具 | **设置弹窗 edit-mode 冒烟**：皮肤/面板 80% 高/5 轨 Slider/音量传播/静音/取消回滚/确定持久化/回到图鉴/9-slice 比例/按钮文字单行，并渲染 `out/settings_unity.png` 供人眼比对 |
| `Assets/Editor/BundleAB.cs` | 工具·已结案 | 桌面渲染 A/B 对照（rotate:270 / alpha 管线定案用） |
| `Assets/Editor/TkfmApkBuild.cs` `SetAndroidPaths.cs` `DiagNdk*.cs` | 工具 | APK 构建链（IL2CPP/ARM64；工具链坑见 `../out/apk/` 记录） |
| `Assets/TkfmProbe/ProbeRuntime.cs` | 交付·已结案 | APK 真机探针（bundle 解密/prefab/材质双模/数值自检） |
| `Assets/Spine/` | 库 | spine-csharp + spine-unity **3.8**（`Atlas.cs`/`MeshAttachment.cs` 已修补 rotate:270 分支；勿升级） |
| `Assets/StreamingAssets/` | 数据 | cg10009.bundle（原样带 1 字节前缀）+ alpha_tex 直通 PNG（真机探针用） |
| `Assets/link.xml` | 配置 | IL2CPP 裁剪保护（反射用的 Assembly-CSharp 成员） |
| `Packages/manifest.json` | 配置 | 比模板多一条 `com.unity.nuget.newtonsoft-json 3.2.1`（CgData 解析 manifest 用） |
| `Library/` `Logs/` `UserSettings/` | 生成物 | 已 gitignore，删了会由 Unity 重建 |

### TkfmPlayer 文件职责（改代码先对号）

| 文件 | 职责 | 改动高风险点 |
|---|---|---|
| `CgRunner.cs` | execute() 主循环 + 全部 op 分派 + 打字机/推进/自动/快进 + **StartScript 开场应用（D21：PlayMusic(initBgm) + initBg≠0 时 SetAvgBg）** | op 语义必须与 web 播放器 `work/player/src/main.js` 逐行对应；阻塞/非阻塞规则在注释里有机器码出处；开场时序出处 d__321.MoveNext @0x21afadc–0x21afc14 |
| `CgCameraFx.cs` | 相机 rig + 四条独立补间 + 32 种 Ease + mode5 运动视差 + 震动 | op26/20/21/22/27/28 的 mode 边界（0..5 / 0..4）；**越界 = 冻结该通道**（Kill 在 cmp 之前，docs §10.1 D15） |
| `CgPage.cs` | 单页：prefab 实例化、Slot_nn 编号表+装载期硬关、op23/24/25/64/65 | **`FixAllMaterialsInPlace()` 是就地替换**——不要改回"克隆赋回 renderer"（会被 mesh 重建覆盖成品红） |
| `CgStage.cs` | 三相机分层、背景/遮罩精灵、bundle 加载（剥前缀）、抓帧 | op33 遮罩要 `FitMask()` 铺满；`Background`/`Censors` 节点禁用逻辑 |
| `CgEffects.cs` | op12 全 mode、op33 补间、op61 弹幕 | 2/3→13/15 归一化；Out 组阻塞、In 组不阻塞 |
| `CgAudioSys.cs` | op10 BGM / op1 语音 / op11/29/30/31 | headless 只记账（Enabled=false）；语音时长用 manifest 实测值 |
| `CgData.cs` | manifest/剧本/文本/音频索引 | 剧本 JSON 是 `[i, op, [args...]]`；数据目录定位顺序 env → 文件 → 默认路径 |
| `CgEase.cs` | DOTween Ease 0..31 + 循环类型 | 数值照官方实现，别"优化" |
| `CgParticles.cs` | op51-55/62 粒子：TParticle 等价、三挂载点、组播 Random/Loop/PingPong、EffectItem 自动停止 | 无头必须 ManualSim（Simulate 会把系统置 paused，守卫用自维护 playing）；PC shader 兜底 Legacy Shaders/Particles/Additive |
| `CgActors.cs` | 角色层：op2 ShowActor（9 kind + DelayedCall 推进）、op17/63/66、GSpineCharObj 等价、cb 两层解析+cb00000 兜底、SetColor 非说话者×0.5 | actorRoot 桥接缩放 1600/2688，op 内保持剧本原值；GColor 解色 r=低字节（D18）；mActorPosAy/滑入起点/showScale [未取到]→校准（PosPresets/ActorShowHeightGamePx） |
| `CgHeadlessSession.cs` | 自泵帧无头会话：时钟/spine Update/抓帧/逐 pc 快照/dump/视频 | `Frame()` 的推进顺序 = web 的 requestAnimationFrame 顺序；**逐 pc 快照在 `Runner.Tick` 之前取**（D22：上一帧状态变化先过本帧 `SAnim.Update`，否则记到 setup 姿态）；spine 速度只走 `animDt`（dt×Speed），`SAnim.timeScale` 只放快进因子（D22 修 Speed² 双乘） |
| `CgPlayerBootstrap.cs` | 交互入口（Play 模式）+ 键位；装配 CgGallery（`G` 开关图鉴、`Esc` 关闭；Play 指定剧本时 `OpenGalleryOnStart=false`） | 与无头会话共享 Runner/Stage |
| `CgSettingsUi.cs` | **设置弹窗 UI**（2026-11-05）：右上角菱形菜单键（`UIbtn_001`）+ 面板（宽=屏宽、高=80% 屏高）；5 条音轨 Slider 直连 `CgAudioSys` 分轨总线、静音、回到图鉴、确定/取消；皮肤读 `webPublic/ui/skin.json`（APK 读 `dataRoot/ui`） | **构建期必须置 `building=true`**：Canvas 首次布局会让 Slider 以 0 回调，不挡就把 5 轨音量全写成 0；面板/开关 9-slice 用 `pixelsPerUnitMultiplier=100k`；胶囊滑轨用「半圆+中段+半圆」三段拼（整张圆角图 9-slice 会压成楔形）；手柄/底部按钮用锚点、别用嵌套 LayoutGroup（首帧只算外层） |
| `CgGallery.cs` | **CG 图鉴 UI**：读 `gallery.json`；底部角色条（点击选中）、上方 CG 宽卡（原生 `cgs<id>_<slot>` 512×128，点击 `Runner.StartScript`）、搜索 + 属性/稀有度/职业三组筛选；打开时 `Runner.Paused=true` + `AudioListener.pause=true` | 数据目录先找 `webPublic/gallery.json`（PC 开发时最新）再找 `dataRoot/gallery.json`；图片 LoadImage 缓存；列表重建用 `DestroyImmediate`（edit-mode 无帧尾） |

## 二、常用命令

```bash
# per-op 单测（53 项，exit 0 = 全过；产物 probe.json）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgPlayerProbe.Run -logFile out/probe.log -- --dump D:/Unity/exp/out/probe/probe.json

# 设置弹窗冒烟（皮肤/布局/5 轨音量/静音/取消回滚/回到图鉴；exit 0 = 全过，产物 out/settings_unity.png）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgSettingsSmoke.Run -logFile out/settings_smoke.log
# 皮肤由工作区导出：python work/tools/export_ui_skin.py；再 export_unity.py 同步到 playerdata/ui

# CG 图鉴冒烟（216 角色/394 CG/筛选/布局/点击播放；exit 0 = 全过）
"D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
  -executeMethod CgGallerySmoke.Run -logFile out/gallery_smoke.log
# 数据由工作区生成：python work/tools/build_gallery.py [--sync-unity]
# 预览图：cd D:/py-uv && uv run --with playwright python \
#   D:/手游文件夹/tkfm/work/player/tools/render_gallery_previews.py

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

与 web 播放器对账（改行为后必跑）：

```bash
node work/player/serve.mjs &        # 工作区侧
cd D:/py-uv && uv run --with playwright python work/player/tools/dump_unity_baseline.py
python work/player/tools/compare_unity_baseline.py   # 30 项全 PASS 为干净
```

## 三、验收基线（2026-10-31，回归时对齐这些数字）

| 项 | 基线 |
|---|---|
| CgPlayerProbe | **161/161 PASS**（D1–D21、op51-55/62 粒子 37 条、op17/63/66 角色层 21 条、op2 十条、D20 op16 门序三条、D21 开场 initBg/initBgm 五条，2026-11-04） |
| 8 剧本无头批跑（10091/10282/11302/11761/12021/12071/11961/11912，`--scripts`） | 全部到结尾、0 错误、pc == cmds，`check_script_unity.py` spec 断言全过 |
| 与 web 逐 pc 对账 | **40/40 PASS**（8 剧本；endKind/opCounts/相机 1e-3/页面/**op25 硬关集合 hardHidden**；可见集为动画相位信息项，11302 剩 2 点） |
| 渲染品红 | 0 |
| 单剧本耗时（speed 8） | ~3s |

## 四、踩坑速查（细节见 work/out/unity-cg-player.md §五）

1. 材质替换必须**就地**（图集页/blendModeMaterials/renderer 共享同一对象）。
2. DX11 上 Android-blob shader `HasProperty("_MainTex")` 不可信，直接读 `mainTexture`。
3. `ExposedList<T>` 不实现 IList：按 `Count` 字段 + `Items` 字段反射/访问。
4. `Slot.A`（属性）可写，内部字段 r/g/b/a 不可见。
8. **无头手动泵帧里用 `DestroyImmediate`**（不用 `Destroy`）：`CgHeadlessSession.Frame()` 不走
   PlayerLoop，延迟销毁永不落盘，被"销毁"的色带层/旧页面会一直渲染（CgEffects/CgPage 已改）。
5. 剧本 JSON 顶层是对象（cmds 在 `cmds` 键下）；manifest `prefab` 字段不带 `.prefab` 扩展名。
6. Censors 节点 = 运行时贴图（马赛克），按游戏默认禁用；无贴图 renderer 兜底禁用。
7. spine-csharp 3.8 的 `Atlas.pages` 是私有字段（反射取）；`Skeleton` 没有 `SetSkinByName`（用 `SetSkin(string)`）。
8. 视频抓帧配速：Frame 每帧推进 dt×Speed 模拟秒，每 `round(2/Speed)` 帧取 1 帧 = 恒 30fps。

## 五、外部引用（不在本仓库）

| 资源 | 路径 |
|---|---|
| 行为规范/逆向结论 | `D:/手游文件夹/tkfm/work/player/docs/cg-playback-logic.md` |
| **APK 播放器最终形态与路线**（零预导出/零白名单、游戏数据导入、缓存管理） | `D:/手游文件夹/tkfm/work/out/apk-player-final.md` |
| 播放器验收与结构文档 | `D:/手游文件夹/tkfm/work/out/unity-cg-player.md` |
| Unity 侧总索引 | `D:/手游文件夹/tkfm/work/out/unity-index.md` |
| 数据生成器 | `D:/手游文件夹/tkfm/work/tools/export_unity.py` → `D:/Unity/exp/playerdata` |
| 对账/基线脚本 | `D:/手游文件夹/tkfm/work/player/tools/{dump_unity_baseline,compare_unity_baseline}.py` |
| 视频产物 | `D:/Unity/exp/out/video/*.mp4` |
| rotate:270 结案文档 | `../TODO-spine-rotate270.md`、`../FINDING-rotate270.md` |
