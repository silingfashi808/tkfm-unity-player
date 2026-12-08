# TODO — CG 离线播放器真机实测反馈（2026-11-11 起；状态同步至 2026-12-08）

来源：真机详细实测反馈（Redmi Turbo 3 / 24069RA21C / 澎湃 OS 3 / Android 16 / SDK 36）。

> **状态同步（2026-12-08，以本节为准）**：下文各条保留当时的原始记录，不代表当前状态。
> 当前代码为已开源的 `main` 分支（https://github.com/silingfashi808/tkfm-unity-player），
> 构建/验证入口见根目录 `README.md` 与 `AGENTS.md` §二；本轮只做了 PC batchmode/无头验证，
> **没有新的真机或 MuMu 实机验收**。
>
> | 条目 | 当前状态（2026-12-08） |
> |---|---|
> | B1 HUD 关闭 | 代码已修（场景 `ShowHud: 0` + 统一显隐入口）；真机未复验 |
> | B2 马赛克 | 11-11 真机验收通过；11-12 防复发统一入口 PC 验证通过；**GLES3 真机复验仍未做** |
> | B3 音效循环 | 代码 + 全量音频数据已修，PC 全绿；真机听感未验 |
> | F1 播完自动回图鉴 / 缓存清理 | 已实现，PC smoke 通过；真机长会话/OOM 未验 |
> | F2 SKIP 确认弹窗 / 删除返回钮 | 已实现，PC smoke 通过；真机点击手感未验 |
> | F5 / F5b / F5c 音频 | F5、F5b 已实现；F5c `dopplerLevel=0` 已入代码，**实机 A/B 未做**；F5d（近场衰减/Listener 挂点）未做 |
> | T1 分屏 | manifest + `resizeableActivity` 配置已修，APK 已多次构建；真机分屏未验 |
> | T2 on/off/帧率胶囊 | 已实现，PC 75 项 PASS |
> | T4 loading ≥0.3s | 已实现，PC 73 项 PASS；真机长加载目视未验 |
> | P1 图鉴缩略图分批 | 已实现，PC 50/50 PASS；实机复测未做 |
> | P3 单语言导入（sc） | 已实现，`CgPipelineOptions.TextLang="sc"`；实机复测未做 |
> | P4 音频名表免整包装载 | ①② 已实现（`AssetBundle.LoadFromFile` + 逐包回退），③「只解目录」未启用；设备端收益未量 |
> | 全量导入 Bug1 / Bug2 / Bug5 | Bug1 已加 bundle 内 `Texture2D` 回退；Bug2 已定案为 LoadAsset 大小写问题并修；Bug5 改读 `_animationName` backer，均已入代码 |
> | Bug3 甜蜜女仆 h2 全白 | 维持既有登记，本轮未动 |
> | 11-19 之后新增 | 触摸/语音鉴赏、双人模式、回忆板块、图鉴分类页、导入重启与种子同步、动态三角粒子、12-08 回忆渲染真值修正与图标更新均已入 `main`；PC 冒烟通过，真机未统一复验 |
>
> **仍未闭环 / 待办**：① 真机回归（GLES3 / 澎湃 OS 3 / MuMu）覆盖 B1/B2/F1/F2/F5c/P1/P3/T1/T4；
> ② F3 120fps 门槛；③ `CgFfCameraAudit` 中 savg12071 `cam-miss-no-worse` 既有 FAIL；
> ④ APK 内 `StreamingAssets` 的 alpha_tex + cg10009.bundle 约 8.9 MB 测试资产未清；
> ⑤ Bug3 与 F5d 维持登记。
>
> **历史处理范围（2026-11-12）**：B1、B2 防复发统一入口、F1、F2；B3/F3/F4 仅登记。
> 当时只做代码 + PC 侧 batchmode/无头验证，**未重新做真机或 MuMu 实机验收**；
> B2 的 2026-11-11 实机验收结论保持为历史记录，与本轮防复发代码验证分开看。

## 实测环境基线

| 项 | 值 |
|---|---|
| APK | `D:/Unity/exp/out/apk/TkfmPlayer.apk`，2026-11-11 00:17 覆盖安装，签名 `1344b0b5…9587` |
| 数据根 | `/data/user/0/com.tkfm.cgplayer/files/playerdata`（app 内部私有目录） |
| 数据 | 9332 文件 / 约 8.38 GiB，由 SAF 系统文件选择器导入（PC 侧 `D:/Unity/exp/out/payload_1109/playerdata`） |
| 数据线 | 已换新，adb 连接稳定，可实机调试 |
| 对照 | 编辑器、MuMu 模拟器均**未出现**马赛克；真机出现 |

---

## Bug

### B1 HUD 信息没有成功被关闭
- 现象：实机上 HUD 信息仍显示，未按预期关闭。
- 状态：**已实现（2026-11-12），待真机验收**。
- 根因：`TkfmPlayer.unity` 序列化 `ShowHud: 1` 覆盖 CgPlayerBootstrap 字段默认 `false`；
  `UpdateHud()` 在 `!ShowHud` 时直接 return，从不清已显示文字/对象；`CgRunner.BuildHud()` 默认激活。
- 修复：
  - 场景 `Assets/Scenes/TkfmPlayer.unity` 的 `ShowHud` 改为 `0`；
  - `CgRunner.BuildHud()` 创建即 `SetActive(false)`；新增 `SetHudVisible(bool)` 唯一显隐入口
    （隐藏时清空文字并禁用 Hud 对象，不碰对白框/Canvas）；
  - `CgPlayerBootstrap.SetHudVisible(bool)` + `H` 键/`UpdateHud()` 同步调用；
    `SetHud(string)` 仅在 `HudVisible` 时写文字。
  - 代码：[CgRunner.cs:294](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L294)、
    [CgRunner.cs:318](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L318)、
    [CgPlayerBootstrap.cs:548](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgPlayerBootstrap.cs#L548)。
- 验证：本轮仅静态检查场景值 + batchmode 编译通过；未上真机。

### B2 阴部出现马赛克（本轮排查）
- 现象：**真机**播放 CG 时阴部出现马赛克；**编辑器与 MuMu 模拟器均无**。
- 严重度：高（用户称「极其离谱」）。
- 状态：**2026-11-11 修复并通过用户实机验收（历史记录）；2026-11-12 补防复发统一入口，
  PC 侧验证通过，真机待下一轮复验**。
- 已知代码面：`CgPage.DisableNonContentNodes()` / `RemoveCensorSlotMaterials()` /
  `FixAllMaterialsInPlace()` / `DisableTexturelessRenderers()`；
  `CgRunner` 页面复用重跑、`CgActors` 角色激活重跑。

#### 实测证据（2026-11-11，新数据线 / adb 稳定）

1. SAF 版导入已生效：内部 `playerdata` 9332 文件，启动日志
   `[boot] scripts=419 audio=191 text=149688 lang=sc view=720x1600` —— 上一轮 APK 的数据链路在真机验收通过。
2. 真机复现 CG 装载（`[gallery] play savg10011` → `[prefab] 选中 pick=cg10012`）：
   - `[prefab] 禁用节点 Censors`、`Censor_N1`
   - `[mat] 移除 censor/mosaic 槽位材质 Slot_16` → `slot=0, atlas=0`（CustomSlotMaterials 已清空）
   - `[mat] 就地替换不支持 shader 的材质 x3`（MuMu 文档 §10.5 记录为 `x2`）
   - 无 `[prefab] 禁用无贴图 renderer` 日志
3. 数据一致性：设备与 PC 载荷 `bundles/` 均 506 文件 / 3,629,811,974 字节；
   `alpha_png/Mosaic.png`(294 B)、`CensorMask2.png`(13727 B) 两端大小一致。**排除数据差异**。
4. 既有取证（`对照分析-html-vs-unity.md` §4.2、`spine_obfuscation_report.md` §9.3、
   `unity-cg-player.md` §十三）：`*_Censor` 材质 shader 为
   `Spine/RGBA/Skeleton RGBA Pixelation`（`_Pixelation=0.03`），`M_CG_Mosaic` 为
   `...Pixelation NonOutline` + 128×128 纯黑 `Mosaic` 贴图；`Censors` 节点是空 Transform；
   马赛克材质**有贴图**，所以 `DisableTexturelessRenderers()` 够不到；
   web 播放器从不导出 censor/mosaic 材质 → 永远等价「马赛克关」。

#### 阶段性结论（当时的推断；下方诊断包实测已坐实）

- **已证实**：马赛克不是新的 SAF 导入或数据差异造成的；真机上 censor 节点禁用与
  `CustomSlotMaterials` 摘除都已生效（日志 `slot=0`）。
- **推断（主因）**：`CgPage.FixAllMaterialsInPlace()` 第 215 行
  `if (m.shader.isSupported) continue` —— 真机 GLES3 上游戏 shader blob 是 GLES 变体、
  被判 supported（构建强制 GLES3 优先正是为此），于是 `*_Censor` / Pixelation 材质
  **不会被替换**，像素化效果保留并上屏；编辑器/MuMu 上该 shader 不受支持 → 被换成
  `Spine/Skeleton` + straight PNG，像素化效果随之消失（属于「顺便」修好，不是设计）。
  这是真机与模拟器/编辑器的环境差异。
- **推断（次因/覆盖缺口）**：现有清理只作用于 `CustomSlotMaterials`；atlas 默认页材质、
  `SetSkin` / `CombineSkin` 重新挂上的 `Mosaic_*` 网格、`SkeletonRenderSeparator` 子部件
  未覆盖；`Censors` 空节点禁用等于 no-op。
- **对照可靠性提示**：MuMu 报告 §10.5 明确写「未验：人眼可见的东西」，
  所以「模拟器没有马赛克」不是受控对照，可能未测到同一页/同一皮肤。

#### 诊断包实测（2026-11-11，主因已坐实，不再是推断）

出了带 `[mat-diag]` 明细日志的临时包，真机复现 `savg10011 → cg10012`，关键行：

```
slot=Slot_16 mat=CG10001_02_CG10001_02_Censor shader=Spine/RGBA/Skeleton RGBA Pixelation supported=True
renderer.submesh[13] mat=..._Censor shader=...Pixelation supported=True censor=True
global mat=CensorMaterial shader=FX/Censor (Masked Smooth) supported=True censor=True
汇总 scanned=25 supported跳过=22 censor命中=3 实际替换=3
```

- 真机上 censor 材质 shader **全部 supported=True**，被 `CgPage.cs:215` 的
  `if (m.shader.isSupported) continue` 跳过 → 像素化效果原样上屏。
- **`renderer.submesh[13]` 直接挂着 `*_Censor` 材质**，不经过 `CustomSlotMaterials`
  字典，所以 `RemoveCensorSlotMaterials()` 清到 `slot=0` 也够不到它。
  这是「清了字典仍有马赛克」的真正原因。
- 编辑器 / MuMu 上这些游戏 shader 不受支持才被换成 `Spine/Skeleton` + straight PNG，
  马赛克是「顺带」消失的 —— 即上一节推断成立，且是全局性的（所有 CG 都有）。

#### 修复与验证（2026-11-11 已实施）

- 改动仅 `CgPage.cs`：抽出 `IsCensorMaterial()` 公共判定；
  `FixAllMaterialsInPlace` 增加例外 —— `if (m.shader.isSupported && !censor) continue`，
  即 censor 材质**不受 isSupported 门槛限制**，强制走与编辑器相同的回退路径
  （`Spine/Skeleton` + straight PNG），并打印 `[mat] 强制回退 censor 材质 ...`。
- 真机日志验证（修复包，pid 1654）：
  ```
  [mat] 强制回退 censor 材质 CensorMaterial shader=FX/Censor (Masked Smooth)
  [mat] 强制回退 censor 材质 CG10001_02_..._Censor shader=Spine/RGBA/Skeleton RGBA Pixelation
  汇总 scanned=25 supported跳过=19 censor命中=3 实际替换=6   （修复前 22 / 3 / 3）
  下一轮扫描：CensorMaterial shader=Spine/Skeleton      （就地改同一对象生效）
  [boot] scripts=419 audio=191 text=149688
  ```
- 诊断日志仍在包内（会重复打印「强制回退」，属幂等无害）；如需精简，下一版可加
  `m.shader != fallback` 条件避免重复替换。
- **用户实机验收通过（2026-11-11）**：所有 CG 的马赛克已消失。
- 备份：`TkfmPlayer.v4_diag.apk`（诊断版）、`TkfmPlayer.v3_saf.apk` 等。

#### 补充标注（验收后追加）：多路径加载、环境依赖、防复发待办

**1. 马赛克材质有多条加载路径，且结果受运行环境影响**

- 已见/待防的加载路径：
  - `SkeletonRendererCustomMaterials.CustomSlotMaterials`（`OnEnable` 会反复灌回，D24 已处理）；
  - `renderer.sharedMaterials` 的 **submesh 直挂**（本次真机元凶，清字典够不到）；
  - atlas 默认页材质 / `SkeletonDataAsset` 的材质表；
  - `SetSkin` / `CombineSkin` 重新挂载的 `Mosaic_*` 附件；
  - `SkeletonRenderSeparator` 子部件；
  - 空 `Censors` 节点（禁用等于 no-op）、有贴图的马赛克材质
    （`DisableTexturelessRenderers()` 够不到）。
- 环境依赖：同一材质的 `shader.isSupported` 随图形 API（真机 GLES3 / Vulkan /
  编辑器 D3D）、GPU 驱动、shader blob 变体而变。真机 GLES3 为 `True`、
  编辑器与 MuMu 为不支持 —— 所以「换个环境才出现 / 消失」是常态，
  **不能只靠单一环境验收**；清理逻辑必须与 `isSupported` 解耦（本次已做）。
- 回归基线：至少在「真机 GLES3」「Unity 编辑器」「MuMu 模拟器」三处各看一页 CG，
  并核对启动日志里是否还有 `supported=True` 的 censor / Pixelation 材质残留。

**2. 后续至少补两个函数防止复发，并从资源角度直接去除马赛克相关资源（2026-11-12 已实现）**

- `CgPage.StripCensorMaterialsInPlace(stage, log, pageDir)`：把现在内联在
  `FixAllMaterialsInPlace` 的 censor 例外逻辑抽成独立、与 `isSupported` 解耦的
  统一清理入口，供所有装载路径复用，避免每条新路径各写一遍。
- `CgPage.ReapplyCensorStrip(sa, stage, log)`：在页面重新激活、`SetSkin`、
  `CombineSkin`、部件重建后统一重跑，替代 `CgRunner` / `CgActors` 里散落的多处调用，
  避免新增路径漏兜。D24 → 本次已是**第二次同类复发**，统一入口是必要的。
- 配套自检：上述函数输出剩余 censor 材质数 / 剩余 `Pixelation` shader 数，
  任何环境出现 `censorRemain > 0` 即在启动日志报警。

#### 防复发统一入口实施（2026-11-12，代码 + PC 无头验证；真机验收待下一轮）

- `CgPage.StripCensorMaterialsInPlace(stage, log, pageDir)`：全局扫描已加载 `Material`，
  按 `HasCensorShader()`（Pixelation/Censor shader）判定**实际残留**，与 `isSupported` 解耦；
  已回退但名字/贴图仍含 censor/mosaic 的材质不计入实际残留、不重复替换。
- `CgPage.ReapplyCensorStrip(sa, stage, log, pageDir)`：统一处理
  `CustomSlotMaterials` → 明确 `Mosaic/Censor` 附件（只摘 Attachment、不销毁槽位）→
  实际子 `Renderer` / `SkeletonRenderSeparator.partsRenderers` 材质回退 → 输出
  `Pixelation/Mosaic` 实际残留统计并 `[mat][WARN]` 告警；幂等。
- 调用点：`CgPage.Create`（替代原来的单次摘除）、`CgRunner.ShowPage` 的
  `SetActive(true)+AttachPage` 之后、op16 两条复用重显示路径、`CgPage.SetSkin` /
  `ApplyCombinedSkin`、`CgActors.Load` / `SetCharSkin` / `PlaceAndShow` / `SetVisible` / `ProbeShow`。
  部件重建：`SkeletonRenderSeparator` 的 `partsRenderers` 在 GameObject 激活时（OnEnable）
  创建/重挂，因此由激活后的 `ReapplyCensorStrip` 覆盖；工程内无运行期 `AddPartsRenderer`
  路径，未额外挂常驻监听（代码注释已写明生命周期）。
- 验证（PC）：
  - 无头 savg10011 / savg11853：日志无 `censor 实际残留` 告警；11853 每次激活
    `摘 Mosaic/Censor 附件 2`、`替换 0`（说明之前已就地回退、清理幂等）；
  - `CgCacheSmoke`：3 轮同页装载/清场，`censor 实际残留` 告警 0；
  - `CgPlayerProbe` 227 PASS / 0 FAIL。
- **局限**：本轮未上真机，GLES3 上 `supported=True` 的 censor/Pixelation 分支未重新实测；
  2026-11-11 的真机验收只覆盖“强制回退”修复本身。
- 代码入口：[CgPage.cs:378](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgPage.cs#L378)（全局清理）、
  [CgPage.cs:453](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgPage.cs#L453)（统一重跑/残留统计）。

### B3 音效播放逻辑可能有误，或音效缓存逻辑有误
- 现象：实机音效播放/缓存行为可疑。部分 CG 的「抽插循环音效」出现后不消失，直到 CG 停止播放。
- 状态：**已修复（2026-11-11，代码 + 全量音频数据 + 无头验证全绿），待真机听感验收**。全文
  `work/out/B3-音效循环不消失-根因-2026-11-11.md`（§8 实施记录）。
- 验收：Unity batchmode 编译无 `error CS`；`CgPlayerProbe` **203 PASS / 0 FAIL**
  （B3 相关 8 项全过，含索引撞键优先级）；无头回放 savg10011 见
  `out/cli_b3_10011_v2.log` —— op29 只登记、spine 事件按 posID 随机一次性、
  注销后静默、无 `[sfx] 缺少`、无 `se-loop` 常驻轨。
- 根因（两条独立缺陷叠加）：
  1. **op29 `DoSetSoundByPos` 语义错**。真值只写 `mSoundByPosDic[posID] = TPosSound(idS,idE)`
     （`0x216bdac` 全程无 PlaySound），由 spine 事件触发 `GSpineCGObj.OnEvent`（事件名末段取号 −1）
     → `UI_Avg.OnCgEvent`（`0x2170674`）→ `TPosSound.SoundID`（`0x2186c44` = `Random.Range(idS,idE)`）
     → `AudioSys.PlaySound_2` **播一次**。播放器却实现成"立刻开一条循环轨"
     （`CgRunner.cs:758` → `CgAudioSys.PlaySeLoop`），而 602 个含 op29 的剧本里
     **378 个从头到尾不发 `op29[posID,0,0]`**（真值不需要停），因此响到剧本/CG 结束；
     176 个的 id 段落在已导出文件里 → 可闻。
  2. **音频索引键冲突（结果脆弱，非听感主因）**：`CgData.AudioKeyOf` 去目录去扩展名，
     `audio/se1953.wav`(4.54s 早期遗留) 与 `audio/voice/se1953.mp3`(26.958s)
     撞同一个 key，谁生效只看 manifest 插入顺序。
     > 更正：全量导出后核实 26.958s 那份是 `sound19_assets_all_*.bundle` 里裸名 `se1953` 的
     > **音效本体，不是对白语音**；台词恒为 `se<7 位 textId>_jp`。初查结论"循环 27 秒台词"作废。
- 同批缺陷（均已随本轮修掉）：循环轨加 `loopReq` 请求号作废在途加载；spine 事件改为
  只在 posID 已登记时响、不再读 `e.Data.AudioPath`；`op29[0,…]` 不再改写成 ch1；
  op30 `id<100001` 走淡停 + `Tick` 闪避（等价 `FadeoutLoopVoice`）；`StopEverything` 清登记表。
- 数据：全量音频导出完成（30881/31887 命中，28645 条新写，1.47GB）；`export_voice.py` 的
  op29 改为导出整段 `[idS,idE]`（真值是区间随机，只导两端会有一半触发静音）；
  `playerdata/manifest.json` 的 audio 已同步到 30907 条（备份 `.bak_b3`）。
- 下一步：设备连上后跑 `python work/tools/pack_apk_payload.py --install`
  （脚本会从 playerdata manifest 重建载荷并把全量音频链接进去），再验收
  savg10011 / savg10012 / savg10043 的听感；`soundLayer` / `actorIdx` 维度仍未建模（语料暂不触发）。

---

## 新需求

### F1 剧本播放完毕后自动回到图鉴 + 图鉴加载时批量清理 CG 缓存
- 播放结束后自动返回图鉴（不再依赖手动操作）。
- 加载 CG 图鉴时对 `pngCache` / 页面缓存做**批量清理**（当前 `CgStage.pngCache` 只增不减，长会话 OOM 风险，见 `apk-player-final.md` §10.4）。
- 状态：**已实现（2026-11-12），PC 侧 smoke/无头验证通过，真机长会话待验**。
- 实现：
  - 终态一次性通知：`CgRunner.MarkScriptEnd(kind)` 登记 `(pendingEndKind, pendingEndToken)`，
    `Bootstrap.Update` 用 `TryConsumeScriptEnd` 在 Execute 调用栈外消费；终态覆盖
    `natural / fade-do-stop / skipped / load-failed / jump-failed / change-avg-invalid / error`，
    成功/失败 kind 分开记录（失败日志 + Warning，不静默当成功），`running=false` 统一。
  - `CgRunner.ReleaseForGallery()` 安全顺序：作废 token/在途过场 → 退出快进/等待/暂停/模态/确认冻结
    → `ClearAudioCache` + `fx.ResetOverlays` → 释放当前页与隐藏页 → 清 avg 背景 Sprite/页背景材质
    → 解绑材质对 Stage PNG 的引用并 `Destroy` PNG → `UnloadUnusedAssets`；**不清 `CgStage.SharedBundles`**。
  - `CgStage` 新增材质↔PNG 登记（`BindMaterialPng` / `NeedsPngRebind` / `UnbindAllMaterialPng`）：
    就地回退的共享材质记录 PNG 路径/pageDir/bundle 原贴图；清场时 `mainTexture` 还原原贴图并标记未绑定，
    下一轮同 pageDir 装载即使 shader 已 supported 也会重新 `LoadPng` 重绑；不同 pageDir 的登记材质不会被顺带重载。
  - 图鉴打开时仅在**无播放态**执行批量清理（`CgGallery.Open` → `!runner.IsPlaybackActive`）；
    播放中按 G 打开图鉴仍保持“暂停可恢复”的旧语义。
- 验证：
  - 新增 `Assets/Editor/CgCacheSmoke.cs`：同一页 `cg10012` 连续 3 轮装载→清场→装载→清场；
    `pngCache` 每轮 9→0、材质绑定 11 条 attached→0、全局 `Texture2D` 计数 107→98 且三轮不增长；
    第二轮起材质 `mainTexture` 与 `LoadPng` 新实例一致（证明重绑），清场后不再引用旧 PNG。
  - `CgDialogSmoke`：`end-success-kind`（10091 = fade-do-stop）、`end-success-notify-once`、
    `release-clears-png`、`release-keeps-bundles` 全 PASS。
  - 8 剧本无头批跑全部 exit 0 / endKind 正常；`check_script_unity.py` **55/55**；
    web↔Unity 逐 pc 对账 **40/40 PASS**。
- 局限：未做真机长会话/多次进出图鉴的实机 OOM 观察；未验证 120fps 下缓存行为（F3 未做）。
- 代码入口：[CgRunner.cs:76](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L76)（终态登记）、
  [CgRunner.cs:872](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L872)（清场）、
  [CgStage.cs:469](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgStage.cs#L469)（PNG 解绑/销毁）、
  [CgGallery.cs:1290](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgGallery.cs#L1290)（图鉴 Open 清理）、
  [CgCacheSmoke.cs:1](file:///D:/Unity/exp/p3895/Assets/Editor/CgCacheSmoke.cs#L1)（3 轮装载/清场验证）。

### F2 删除「回到图鉴」按钮及对应逻辑；SKIP 新增确认弹窗
- 删除现有「回到图鉴」按钮及其逻辑（与 F1 的自动返回配合）。
- SKIP 点击后先弹确认框，确认才跳过，防误触。
- 状态：**已实现（2026-11-12），PC 侧 smoke 通过，真机手感待验**。
- 实现：
  - `CgSettingsUi` 删除 `BtnBack`、`BackToGalleryHandler` 字段/默认赋值、`BackToGallery()`；
    保留 5 轨音量/静音/取消回滚/确定持久化语义。
  - `CgDialogUi` 新增 SKIP 确认弹窗（全屏遮罩 + 丝带按钮，复用 `ui_btn_apply/cancel` 与 1242 设计宽）；
    SKIP 按钮只发 `OnSkipRequest`，确认才 `OnSkipConfirmed`，取消 `OnSkipCancelled`。
  - `CgRunner.RequestSkipConfirm()` 去重；`BeginConfirmModal/EndConfirmModal`：
    冻结期间 `Frozen=true`、`Paused=true`、`Time.timeScale=0`、`AudioListener.pause=true`，
    Bootstrap 停全局时钟/相机/特效/粒子/角色/音频并早退输入；进入时退出快进，取消后恢复
    快进/自动/时钟/音频并重计自动等待；`Esc` = 取消。
  - `X` 键与 SKIP 按钮统一走 `Runner.RequestSkipConfirm()`；确认后 `AbortScript` + F1 收尾回图鉴。
- 验证：`CgDialogSmoke` 新增 `skip-confirm-opens / skip-freezes-runner / skip-confirm-dedup /
  skip-cancel-restores / skip-handler-called` 等全 PASS；`CgSettingsSmoke` 新增
  `no-back-to-gallery-button / no-back-to-gallery-api` 全 PASS，原音量/静音/取消/确定断言全 PASS。
- 局限：未真机验证确认弹窗的点击区域/字体观感与长按快进手势互斥手感。
- 代码入口：[CgDialogUi.cs:486](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgDialogUi.cs#L486)（确认弹窗）、
  [CgRunner.cs:170](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L170)（去重/冻结入口）、
  [CgRunner.cs:466](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgRunner.cs#L466)（冻结/恢复）、
  [CgSettingsUi.cs:191](file:///D:/Unity/exp/p3895/Assets/TkfmPlayer/CgSettingsUi.cs#L191)（已删 BtnBack）。



### F5 环绕音效对齐游戏真值
- 反汇编定案（`work/tools/disasm_loop_voice.py` → `work/out/disasm_loop_voice/`，37 个 asm）：
  环绕音效滑条 = `LoopVoiceVol`，**只**乘 op30 循环人声（`SoundBox.get_RealVol @0x24fa4a8` 的
  UseSpVol 分支短路了角色声分量）；op31 循环音效走音效链（SEVol）、基数恒 1（游戏无 0.7 系数，
  web main.js 的 op31→ambient+0.7 是自造口径，web 侧待对齐）；闪避线性 1.0/秒、句尾全员复原、
  到位锁存（`UpdateTargetFadeVol @0x24fa860`）；dump.cs:55864 的类是划船小游戏 `UI_Rowing`
  （复制了 AVG 设置面板，写同一份持久化）。
- 状态：**已实现（2026-11-14，PC 侧验收）**。op30 → Track.Ambient、op31 → Track.Se、基数 1、
  滑条即时更新在途循环源、闪避速率对齐；CgPlayerProbe +11 项（239/239 PASS）。

### F5b 空间化音频（环绕音效 100%）
- 状态：**已实现（2026-11-14，PC 侧验收）**。反汇编定案（`work/tools/disasm_spatial.py`
  25 asm + `dump_cg_voicepos.py` 曲线提取）：
  - 3D 挂点 = CG prefab `soundpos/Voice_XX` 节点（`transVoiceAy`，缺节点回退 transCG），
    事件音效 = `SE_XX`（`soundPositionList`，越界静默）——**不是角色骨架**；
  - 3D 参数 = SoundBox.Awake 真值：spatialBlend=1、min=0.2、max=1.0、
    CustomRolloff(mVoiceRollOff = Voice_01 的 Com_HotTweenCurve[0]，关键帧
    (0,1)/(0.25,1)/(1,0.5))；事件音效不设 RollOff；op31 恒 2D 不动；
  - op30 升级逐角色槽（mLoopVoiceBoxDic 真值，多角色并发），闪避只压当前角色、句尾复原全部
    （1.0/秒）；归一两处不同：Play3DVoice ≥10→-10、PlayLoopVoice <10→0，均照抄；
  - listener 按行为真值实现：每帧平移到 CG 相机位置（AudioSys.UpdatePos，只写 position）；
  - 残差：SoundBox 池化不复刻（可听等价）、stop 瞬时（真值 0.2s 淡停）、listener 组件挂点未定案。
  验收：CgPlayerProbe **259/259**（F5b +20）、四套冒烟全绿、8 剧本 CLI + spec 55/55。

---

## 本轮验证记录（2026-11-12，PC 侧）

全部为 `D:/Unity/2022.3.62f2/Editor/Unity.exe -batchmode -projectPath D:/Unity/exp/p3895`，
未构建/安装 APK，未做真机或 MuMu 实机验证。

| 命令（executeMethod） | 结果 | 产物 |
|---|---|---|
| `CgSettingsSmoke.Run` | exit 0，ALL PASS（含 F2 删除按钮断言） | `out/settings_smoke.log`、`D:/Unity/exp/out/settings_smoke.json` |
| `CgDialogSmoke.Run` | exit 0，ALL PASS（SKIP 确认/冻结/取消、终态一次性消费、ReleaseForGallery） | `out/dialog_smoke.log`、`D:/Unity/exp/out/dialog_smoke/smoke.json` |
| `CgCacheSmoke.Run`（新增） | exit 0，ALL PASS（3 轮同页装载/清场；PNG 9→0、绑定 11→0、全局 Texture2D 107→98 不增长；重绑成功） | `out/cache_smoke.log`、`D:/Unity/exp/out/cache_smoke.json` |
| `CgGallerySmoke.Run` | exit 0，ALL PASS | `out/gallery_smoke.log` |
| `CgPlayerProbe.Run` | **227 PASS / 0 FAIL** | `out/probe_b1b2f1f2.log`、`D:/Unity/exp/out/probe/probe_b1b2f1f2.json` |
| `CgPlayerCli.Run --scripts 10091,10282,11302,11761,12021,12071,11961,11912` | 8/8 exit 0、endKind 正常 | `out/cli_regress_b1b2f1f2.log`、`D:/Unity/exp/out/cli_regress_b1b2f1f2/*.json` |
| `check_script_unity.py` | **55/55 PASS** | 同上 dump |
| `compare_unity_baseline.py`（用新 dump 对既有 web baseline） | **40/40 PASS**（11302/11912 可见集差异为动画相位信息项） | 控制台输出 |
| 无头 savg10011 / savg11853 | exit 0；`censor 实际残留` 0 次；11853 fade-do-stop pc350/350 | `out/cli_b2_10011_v2.log`、`out/cli_b2_11853.log` |

静态检查：`Assets/Scenes/TkfmPlayer.unity` 序列化 `ShowHud: 0`。

**实际局限 / 未做**：
- B1/B2/F1/F2 的**真机**（GLES3 / 澎湃 OS 3）验收、MuMu 对照、长会话多次进出图鉴的实机内存观察均未在本轮执行。
- B2 的 2026-11-11 实机验收仍是历史结论；本轮新增的是“防复发统一入口 + PC 侧幂等/残留统计”，不能当作新的真机通过记录。
- F1 的图鉴批量清理依赖 `ReleaseForGallery` 的显式调用；若未来新增绕过 `CgGallery.Open`/`HandleScriptEnd` 的装载入口，需要同样调用。
- F2 确认弹窗的观感/点击手感未做真机目视；本轮只用 UI 结构、状态与日志断言。

## 新需求（2026-11-15 四任务，统一验收）

来源：用户「unity侧cg播放器需要补全功能，优化用户体验」。本轮由 4 个子代理并行写码 + 主代理统一验收，
**只做 PC batchmode / 无头 / 静态审查，未做真机或 MuMu 实机验收**（分屏、返回键、长加载观感需上机）。
完整验收记录：`D:/手游文件夹/tkfm/work/out/unity-cg-player-4tasks-2026-11-15.md`。

### T1 画幅自适应 / 分屏
- 状态：**已实现（2026-11-15，PC 侧验收）**。
- 根因实证：解析已构建 APK `TkfmPlayer.v4_diag.apk` 的二进制 manifest 得 `resizeableActivity="false"`
  （挂在 UnityPlayerActivity 上），系统据此直接禁止分屏——门槛是 manifest，不是画面渲染。
- 实现：`ProjectSettings.asset` `androidResizableWindow: 0→1`、`androidMaxAspectRatio: 2.1→2.4`
  （20:9=2.222 原本会被 letterbox）；`TkfmAndroidPostprocess.cs` 在 Gradle 生成期对
  `<application>` 与 `UnityPlayerActivity` 两级幂等补 `android:resizeableActivity="true"`、
  已有 `android.max_aspect` <2.4 才抬高（不新增，避免与 Unity 生成项重复）；
  `CgStage.ApplyScreenFit` 的极端分屏窗口把 `ViewportPixels` 宽高钳 ≥1px、aspect 防除零
  （相机 rect 仍用纯归一化 r，contain 语义/无头分支/Offscreen 路径未动）。
- 运行时 `ScreenFit`（三相机 contain 居中、`aspect` 钉死、`FitClearCamera` 黑边、`InsideView`、
  `Bootstrap.Update` 的 Screen 尺寸变化重排）本就具备，本次只补系统配置与极端尺寸健壮性。
- 验收：`CgScreenFitSmoke` **19/19 PASS**（初跑 18/19，唯一失败是冒烟自己把 float32 的
  `r.x*1080=108.0000229` 当整数 108 撞 `Rect.Contains` 边界，已改为画面区内缩 2px 点）。
- 局限：未构建新 APK（900s）、未做真机/MuMu 分屏实测；manifest 兜底的实际产物需出包后解析确认。

### T2 on/off/帧率 UI 按钮样式补全
- 状态：**已实现（2026-11-15，PC 侧验收）**。
- 真值：`uis.bundle / UI_Option`（用户参考截图）的 `UIbtn_089`=蓝胶囊(ON/选中)、
  `UIbtn_089a`=白胶囊(OFF/未选)，276×108、9-slice border (136,0,136,0)、四角透明；
  原版 FPS 弹窗 Btn_0/1/2 与设置页开关行同款。
- 实现：`work/tools/export_ui_skin.py` 新增 `pillOn/pillOff` 导出（ETC1+alpha 合成、按
  `m_RD.textureRect` 裁剪翻 Y、像素断言中心色），`public/ui` 与 `playerdata/ui` 同步
  （旧 8 张 UI_Avg 素材 byte 级不变，CgSettingsUi 静音行仍用旧的 toggle/toggleOn）；
  `CgHomeUi` 的 F3 三段与 F4/F5 开关改用胶囊（等比 276:108、
  `pixelsPerUnitMultiplier=108/显示高` 让 136px 饰件区随高度缩放、ON 白字/OFF #4F4C72）。
- 验收：`CgHomeSmoke` **75 项 ALL PASS**（含 14 项 pill 断言 + CapturePng 像素断言）；
  CgSettingsSmoke / CgGallerySmoke / CgLoadingSmoke 回归全绿。
- 推导非真值：显示尺寸（原版 360×108 放不进首页窄行，等比缩为 104×40.7 / 163.6×64）、
  multiplier 公式（uGUI 9-slice 反推，原版是 NGUI UISprite）、文案 30/60/120 沿用现有档位。


### T4 loading 扩展到任何 ≥0.3s 的加载
- 状态：**已实现（2026-11-15，PC 侧验收；审查打回一次后二修）**。
- 实现：`CgLoadingUi` 新增 `BeginScope/EndScope/TickScopeForTest` —— 0.3s 延迟阈值 +
  引用计数（嵌套 scope 只有最外层 End 才 Hide）+ `scopeOwnsVisible`（不抢 `PlayRoutine`
  的立即 Show/0.55s 最短显示/0.18s SpinIn）。落点：`CgGallery.Open`（ReleaseForGallery+
  Refresh）、`CgCharaViewerUi.Open/ShowChar`（actors.Load+FitSpine）。
- **审查打回**：一修把三处接成单帧同步块，帧内没有 `Update` 推 `TickScope`、且
  `SetActive` 要帧尾才上屏 → 真机长加载期间 loading 根本不显示。二修改为运行时分帧协程
  （`OpenPreFrames=2`/`OpenSettleFrames=3`/`SettleFrames=3`，阻塞帧墙钟 delta 由下一帧
  `Update` 一次喂给 `TickScope` 跨阈值），edit-mode 手动泵同一迭代器同步直通（不起
  `StartCoroutine`），连点用 `openRoutine`/`loadRoutine` + `StopCoroutine` 前显式收悬挂 scope。
- 有意排除：数据包导入/更新（`CgUpdateImportFlow`）自带 `AndroidImportUi` 全屏进度页，
  再套 loading 会重复盖层。
- 验收：`CgLoadingSmoke` **73 项**（25 项 scope + 5 项 frame-*）、`CgGallerySmoke` 45、
  `CgCharaViewerSmoke` 36，全 PASS。

### 统一验收数字（2026-11-15）

| 项 | 结果 |
|---|---|
| 全工程编译 + `CgPlayerProbe` | **259 PASS / 0 FAIL**（`acceptance_00_compile.log`） |
| 9 个冒烟（Gallery/Settings/Home/Dialog/Loading/Chara/Import/Cache/ScreenFit） | 全部 ALL PASS（Home 75 / Dialog 85 / Loading 73 / Gallery 45 / Chara 36 / Import 42 / Cache 35 / Settings 27 / ScreenFit 19） |
| 8 剧本无头批跑 | exit 0、8 dump、`check_script_unity.py` **55/55** |
| web↔Unity 逐 pc 对账 | **40/40 PASS** |
| `CgFfCameraAudit` | `savg12071-cam-miss-no-worse` FAIL（正常=1/快进=2/op26@266）——**既有问题**：`out/ff_audit_final.log`（2026-11-13，本次任务前两天）已记录同样 FAIL，与四任务无关；本次未修 |

**局限 / 未做**：① 未构建新 APK、未做真机/MuMu 分屏与返回键实测（系统分屏与 Android 返回键
只能在设备上验）；② T4 的分帧时序依据 Unity 帧模型推定，未做真机长加载目视；
③ `CgFfCameraAudit` 的既有 12071 失败未修（不属本轮范围）；
④ 并行写码期 A 违规跑过 Unity 冒烟、与 C 中间态撞过一次全工程编译失败，最终数字以
主代理统一重跑为准。

## 首次启动导入：zip / 文件夹两条路（2026-11-17）

- 背景：设备端解析管线（11-15）已经能「只传原始 bundle → 自解析 → 播放」，但入口只在设置页；
  而设置页要等 `manifest.json` 加载成功才会建（`CgPlayerBootstrap.cs:124` 失败即 `yield break`）。
  实机清空数据后实测：首启页只有一个「选择文件夹」按钮，Java 侧硬校验 `manifest.json`
  （`TkfmTreePicker.java.txt:239`），纯原始包（`files/data/*.bundle`，无 manifest）**根本进不来**。
- 状态：**已实现并 MuMu 实测通过（2026-11-17）**。
- 改动：
  - `AndroidImportUi.WaitForPick` 改二选一页（`WaitForChoice` + 次按钮）：主「选择数据包 zip」/
    次「选择 playerdata 文件夹」；单按钮页 `WaitForIntro` 会显式隐藏次按钮。
  - `CgPlayerBootstrap.RunDeviceDataImport`：zip 分支直接复用 `CgUpdateImportFlow.Run`
    （`skipIntro: true` 避免第二张引导页，`continueBoot: true` 让结果页说"正在继续启动…"）；
    空数据根走它已有的 bootstrap 分支（L1 全落地 → 管线 → 结果页），返回后
    `DataRootReady()` 为真就**继续本次启动**，不用重启。
  - `CgUpdateRuntimeProbe` 在无数据根时直接跳过（以前冷启必记一条 FileNotFoundException）。
- MuMu 实测（1080×1920 / GLES3 / 清空数据后）：
  - 小包（avgdata+stringdata+maindata+cg10001+cgshare，39.7 MB）：复制→落地 5 包→管线
    剧本 2274 / 文本 748440×5 / 图鉴 212 角色 621 CG / UI 种子 53 → 点完成→**直接进首页**。
  - 原始包 `raw_assets_test.zip`（692 MB / 110 包）：家族 cg=2 cb=4 charpics=35 cgpack=17
    avgbg=12 uis=1 sound=4 bgm=31 → 页索引 +4（cg10111/10112/10911/10912）、缩略图 486、
    原生预览 626、avgbg 166、音频名 334，全段 2 分 49 秒（14:06:04→14:08:53）。
  - 播放验证：图鉴点角色 10011 → `play savg10111` → `bundle cg10011…loaded` →
    `[page]`/prefab `cg10112` 正常，CG 区白度 3.4%（无白屏）、材质走游戏原 shader。
- 回归：`CgUpdateImportSmoke` **42/42 ALL PASS**（设置页入口未受影响）。
- 遗留：APK 仍带 `Assets/StreamingAssets` 的 alpha_tex + cg10009.bundle 约 8.9 MB 测试资产（未清）。

## 图鉴/加载性能优化（2026-11-17 登记，**未改代码**）

来源：全量 `tkfm.zip`（1830 bundle / 7.5 GB）在 MuMu 上整包导入后的实机观察。

### P1 图鉴角色条带分批异步加载（P1+P2 合并实现）

- 状态：**已实现（2026-11-17），edit-mode 冒烟 50/50 全过；实机待复测**。
- 实测现象：`[gallery] open` 16:23:08 → 16:23:13 截图仍是空卡（卡面区 mean 42.9 / σ22.8，
  文案「没有匹配的角色」）→ 16:23:25 才出图（mean 97.5 / σ58.8）。**每次打开都约 17 s**，
  不是首次特有。
- 定位：`CgGallery.BuildStrip`（CgGallery.cs:853）一次为 212 个角色建卡并同步
  `LoadTex(c.portrait)`（`File.ReadAllBytes` + `Texture2D.LoadImage`，256×512 PNG ≈170 KB/张）；
  `Refresh(true)` 在 `Open` 协程里仍是一整段同步重活，`CgLoadingUi` 的 scope 能提示但减不了负；
  `ReleaseForGallery` 每次清 PNG 缓存 → 每次打开重新解码。
- 目标行为（用户 2026-11-17 口径）：
  1. 默认只显示「选中角色对应的 CG 预览图 + 25 个角色缩略图 + 卡框/文字样式」；
  2. 滑动时每滚过 15 个角色缩略图，预加载接下来的 15 个；
  3. 同一时刻最多 40 个角色缩略图在解码/上传；
  4. 打开瞬间保留上一帧画面 + 明确 loading，消除「空卡 17 秒」。
- 实现（`CgGallery.cs`）：
  - 卡壳（底板 / 属性竖线 / 职业图标 / 稀有度字样）仍一次建满 → 布局、滚动、点击选人、
    `StripCardCount` 与旧行为完全一致；**只有立绘贴图**改按窗口解码；
  - `stripVis` = 最近一次 `BuildStrip` 的顺序；`FirstVisibleStripIndex()` 用
    `stripScroll.horizontalNormalizedPosition × (总数 - 一屏卡数)` 换算首可见卡（卡距 137）；
  - `EnsureStripWindow(first)`：窗口 = 首可见卡 −1 起 25 张；`|first − anchor| ≥ 15` 时
    再向前补 15 张；快速甩动跨度 > 25 张时丢弃旧队列，避免可见卡排在旧任务后面；
  - `PumpStripLoad(4ms)`：`Update` 每帧按毫秒预算解码（一张一帧级别），滚动手感不受影响；
  - `thumbTex` 跨次保留（关闭图鉴不清）+ LRU，驻留上限 40 张（≈20 MB RGBA），
    超出只释放窗口外的旧贴图并把卡面退回占位色；
  - `Open()` 在 loading 覆盖下最多等 1.2 s / 40 帧把首批解完（`StripOpenWaitMs`），
    之后剩余窗口由 `Update` 续，不再出现整屏空卡；
  - 同步直通：`SyncStripLoad = ForceStripSync || (!isPlaying && !ForceStripAsync)`，
    edit-mode 冒烟/截图（`CgGalleryShot`）行为与旧实现一字不差。
- 冒烟（`CgGallerySmoke` 45 → **50/50 ALL PASS**，新增 5 项）：
  `thumb-sync-all 212` / `thumb-window-queued 25` / `thumb-not-all-loaded tex=0 cards=0` /
  `thumb-window-loaded tex=25 cards=25` / `thumb-restore-sync 212`；`CgHomeSmoke` 也 ALL PASS。
- 风险与后手：`LoadTex` 仍把 miss 缓存成 null（预览/UI 用），缩略图侧另用 `thumbMissing`
  区分「未加载」与「确认缺失」；驻留上限 40 若在真机上仍嫌内存高，可下调到 30（窗口 25 + 预取 5）。
- 验收（实机）：MuMu 打开图鉴 ≤1 s 出现前 25 张卡（loading 覆盖）、滚到第 200 张不卡；
  `CgGallerySmoke`/`CgHomeSmoke` 不回归；真机复测。

### P2 角色/CG 装载占位提示

- 现状：角色鉴赏 `ShowChar` 装 cb bundle（全量 310 个包，单包 5 MB 级）期间左画布是空的；
  CG 起播预载页面时同款。
- 目标：装载期间显示「正在加载立绘 / 正在加载页面…」占位（复用 `CgLoadingUi` scope，
  不新增 UI 类），**与「缺少页面 / cb 回退兜底」提示并存**，不互相覆盖。

### P3 导入只导一种语言（默认 sc；换语言 = 重新导入）
- 状态：**已实现（2026-11-18），CgDevicePipelineSmoke 全过；实机待复测**。
  `CgPipelineOptions.TextLang="sc"`：TextData 只解析+落盘一种语言（149 688 条/1 语言，
  sc.json 与 PC 全字典逐条相等；jp/tc/en/kr 不落盘）；charnames_<lang> 5 语言与
  FemdomStr_sc 不受影响（冒烟断言钉死）。运行时 `CgData.LoadText` 缺语言文件 = 记
  warning 保持当前语言（切语言安全 no-op，不现场生成）；设置页/调试键 L 的 UI 不动。
  冒烟含"初装语义"清理（text/ 整目录删后重跑）。

- 用户 2026-11-17 更正口径：**运行时本来就是单语言**（`CgData.LoadText(lang)` 只读
  `text/<lang>.json`，切语言 `CgRunner.cs:569` 才换一份），所以缺的不是"加载"而是"生成"——
  管线默认写 5 语言（748 440 条 / 61 MB / 设备约 20 s）。
- 定稿做法：导入期**只生成/落盘一种语言**（大概率只用中文 `sc`）；别的语言不做增量补，
  而要换语言就换整包重新导入。
- 附带登记（**大概率不用做**）：设置页「语言」切换保留 UI 不动；真要支持也优先做
  "提示需重新导入"，不做事后现场生成。
- 注意：`text/charnames_<lang>` 与 gallery 标题（FemdomStr/sc 真值）不受影响。
- 验收：全量导入缩短；`text/` 初装只有 sc；sc 下对白/角色名/标题正确。

### P4 音频名表免整包装载（方案已定，2026-11-17）
- 状态：**①先量 + ②免整文件读入已实现（2026-11-18），CgDevicePipelineSmoke 全过；实机待复测**。
  定案实现：`OpenBundleAssetNames()` = 读 8 字节判前缀（UnityFS@1）→
  **`AssetBundle.LoadFromFile(path, crc=0, offset=1)`**（LZ4 按需从盘读目录块，offset 从文件头
  跳过 1 字节随机前缀，免整包 managed 拷贝、免流生命周期管理）→ `GetAllAssetNames()`；
  异常/null **逐包回退**旧 ReadAllBytes+LoadFromMemory 路径；名字口径不变。
  走弯路记录（都被 `audio_stream_fallbacks` 计数逮住）：LoadFromStream 单参重载 Unity 总把流
  位置重置回 0（文档明示）→ 61/61 null；其第三参是 managedReadBufferSize 不是 offset。
  `Crc32File` 改 64 KiB 缓冲读（CRC 值逐位一致）。
  计时进 `pipeline_report.json`：`audio_ms`（整段墙钟）/`audio_crc_ms`/`audio_bundle_max_ms`
  +`audio_slowest`。冒烟（127 包子集，1718 名）：整段 3 002 ms = CRC 2 141 + 枚举 821，
  单包最慢 8 ms（LoadFromFile 偏移路径；冒烟并新增 audio-names-equal=61/61 名表新旧两路径
  逐包集合相等、audio-fallback=0 断言）——CRC 已是音频段大头，设备端 839 包/2.45 GiB 的
  真实占比与收益明天实机测（audio_ms 直接可读）。
  ③"只解目录"**未启用**（按定稿：仅当 ② 实机仍不达标再上）。
  【2026-11-18 审查收口】report 加 `audio_stream_fallbacks` 计数（设备端 LoadFromStream 没走通一眼即知）；
  冒烟新增 `audio-names-equal` 断言——manifest.audio 涉及的每个 bundle 反射调
  OpenBundleAssetNames（新路径）与旧路径（ReadAllBytes+Stripped+LoadFromMemory）原始名表
  **逐包集合相等**，"名表与旧路径逐条一致"从推断变成被钉死的测试事实。

- 事实：sound 808 个（2.21 GiB）+ bgm 31 个（0.24 GiB）= **839 包 / 2.45 GiB**；
  `StageAudio` 逐个 `OpenBundle`（`File.ReadAllBytes` 整文件读入 + 剥 1 字节前缀 +
  `LoadFromMemory`）**只为 `GetAllAssetNames()`**，是全量导入 28 分钟里的大头。
- 关键结论（不变）：索引期装载与播放路径**完全独立**——播放走
  `CgAudioSys.LoadClipFromBundle`，按表里的 `<bundleFile>/<assetName>` 单独装载那一个包；
  索引表只是 name→(bundle, asset) 映射。但**表不能省**：缺条目 = 查不到 rel = 真静音。
- 定稿方案（按代价从低到高，逐级验收，后一级不满意再不启用前一级）：
  1. **先量**：`StageAudio` 已有"16 包一行"进度；给每包加 Stopwatch 并把
     `audio_ms` 写进 `pipeline_report.json`，先确认音频阶段在整段里的真实占比
     （上一轮 28 分钟是整段，未拆分）。
  2. **免"整文件读入"**（主改，零正确性风险）：`OpenBundle` 改 `FileStream` → `Seek(1)` →
     `AssetBundle.LoadFromStream(stream)`（LZ4 按需解压，只碰目录块），名字仍走
     `GetAllAssetNames()`、归一仍走 `Path.GetFileNameWithoutExtension` ⇒ 名表天然逐条不变；
     装载失败逐包回退现有 `LoadFromMemory` 路径。
     顺带：`Crc32File` 现在是 `fs.ReadByte()` 逐字节（2.45 GiB 又走一遍），改 64 KiB 缓冲读，
     CRC 值不变。
  3. **只解目录**（仅当 2 仍不达标，目标：音频阶段 < 2 min）：自写 UnityFS 头 + `BlockInfo`
     + SerializedFile 目录读取，只取内建类 142（AssetBundle）的 `m_Container` 名字表——
     **不需要 typetree**（142 是固定布局，与 `CgUiSpriteExporter` 头注里"不写 typetree
     解析器不划算"的判断不冲突），LZ4 block 解压自实现（约 60 行）；解析失败逐包回退 2。
     风险只在名字归一（大小写/扩展名），所以启用前必须先跑"新表 vs 现有 manifest.audio
     37 796 条逐条相等"的对比。
- 明确不做：**不猜名字**（按 bundle 名/剧本号推导）——错一条就是真静音，导入期也发现不了。
- 验收：① 名表与现有 37 796 条逐条相等；② 音频阶段耗时改前/改后对比；
  ③ 随机抽 20 条语音实播（台词 `se<id>_jp` + 音效 `se<id>` 各占一半）；
  ④ 重导幂等（CRC 跳过仍生效）。

## CG 音频"氦气音 / 语音提前消失"（2026-11-17 实机反馈，已修代码，待实机 A/B）

来源：F5b 空间化 APK 在 MuMu 实机播放 CG 时的音频反馈；两现象同源定位。

### 现象

- ① 运镜中句语音 / op30 循环人声变"氦气音"（音调整体升高、语速变快）；
- ② 音调扫变后语音提前消失 / 变无声。2D 语音、op31、静止页面不受影响。

### 定位（代码层证据已核实；根因结论待实机 A/B 最终确认）

- F5b（e3578dc）把句语音/op30 3D 化（spatialBlend=1、min 0.2/max 1.0、CustomRolloff），
  且 listener 每帧被搬到 CG 相机位置（CgRunner.cs:160 → CgAudioSys.Tick :911，相机恒
  (mx,my,-100)）；全工程无 dopplerLevel/pitch 写入 → 多普勒默认 1.0（AudioManager
  Doppler Factor=1）全程生效。
- 音源挂 Voice_XX（世界 z≈pushZ）而听者 z 恒 -100，连线几乎沿 z 轴：op21/26 的
  push（z）补间速度几乎 1:1 落在径向——语料复算（D:/手游文件夹/tkfm/work/tools/
  verify_doppler_speed_20261117.py）：9726 条 push 补间 p90=152 u/s（pitch≈1.8）、
  17.6% ≥100 u/s、3.2% 超音速（pitch 钳 3 → 一句台词 0.33 s 播完 = "提前消失"）；
  pan 补间（10992 条，p99=273 u/s）按相机-音源 x/y 距投影后 pitch p99≈1.2~1.6。
  op26 的 Yoyo/Restart 往复使 pitch 在一句内反复扫变（"音调变化"）。
- 文件侧排除：31007 个 mp3 帧级全量校验 0 损坏（verify_mp3_integrity_20261117.py，
  结果 work/out/verify_mp3_integrity_20261117.json）。

### 修复（F5c，本轮）

- NewSource 3D 分支统一 `dopplerLevel = 0`（真值反汇编不写 dopplerLevel、SoundBox
  也不写，游戏无速度感意图；2D 源不吃 doppler，无需处理）。改动仅此一处属性。

### 验收（实机 A/B，待做）

- 同一剧本、同样运镜，F5b 旧包 vs F5c 新包对比：①② 应完全消失；
  音量/左右声像如有可感变化单独记录（见残差——listener z=-100 下 3D 源
  CustomRolloff 全程出界，Unity clamp 语义 = 恒 0.5 增益）。
- 残差（不属本轮，F5d 候选）：maxDistance=1 的近场衰减设计未生效、真值曲线
  m_Pre/PostInfinity=2（Loop）未复刻；要修需先定"真值 AudioListener 挂点"
  （反汇编未找到组件——相机 / CG 页面 / 不动三假设，A/B 实测定案）。

## 全量导入实机测试 5 bug（2026-11-18，MuMu+真机稳定复现）

背景：tkfm.zip 全量（1830 bundle）走自解析管线导入后出现；与"上次大改（设备端管线直接读
bundle、不再依赖 PC 导出数据）"相关。

### Bug2 音频完全无声（最重，定位未闭环——需实机日志）
- 现象：开播放器到 CG 播完全程无声（bgm/语音/音效全哑）。
- 代码面已排除：名表键格式（bundle/asset，AudioKeyOf 取 basename）✔；解析链
  ResolveAudio/ResolveVoice（name→_jp→_zh）✔；装载链 LoadClip→Contains(".bundle/")→
  LoadClipFromBundle（LoadAsset<AudioClip> 带 mp3/wav/ogg 三连兜底）✔；音量链
  （LoadPrefs 默认全 1，LoadState 只在有持久化时覆盖）✔。
- 110 包会话的旁证：`[audio] bundle 里没有 bgm002（bgm1_…bundle）`——说明"ab 装载成功、
  LoadAsset miss"是**个别包资产不齐**的正常 miss，不是全哑的机制。
- 三个候选假设（设备回来跑 diagnose_full_import.sh 分辨）：
  A) manifest.audio 没生成/为空（全量换入分支的 StageAudio 出问题）→ 日志特征：无任何
     [audio] 行（rel==null 走"缺少 X"分支）；
  B) LoadAsset<AudioClip> 在真机对 mp3 bundle 批量 null（编解码/裁剪问题）→ 特征：刷屏
     "bundle 里没有 bgmXXX"；
  C) AudioListener/AudioSource 层面（图鉴 UI 静音、AudioListener.pause 残留）→ 特征：
     [audio] 有正常起播日志但听不见。
- 【2026-11-18 定案（铁证）】假设 B 变体成立：**LoadAsset 短名对本批 mp3 bundle 系统性 NULL**。
  Editor 探针（bgm1.bundle）：GetAllAssetNames=小写路径、LoadAllAssets 3 个 clip 完好、
  LoadAsset("bgm002"/"bgm002.mp3"/小写全路径) 全 NULL、**真实大小写全路径命中**——
  LoadAsset 匹配用 bundle 内真实大小写路径，GetAllAssetNames 的小写只是展示归一。
  110 包时的"bundle 里没有 bgm002"是同根因（当时误判为包资产不齐）。
- 修复（1eaad33）：LoadClipFromBundle 改 LoadAllAssets<AudioClip>() 按 name 过滤；
  CgPage 背景 bundle 回退同口径。CgActors.LoadPrefab（GameObject 小写路径实测可用）留证不动。
- 全量导入报告（实机）：整段 59.3s vs 28min 基线；audio 37 462 条、fallbacks=0、
  CRC 18 417ms 占 94%；P3 text 149 688/1 语言；L2a manifest 与 PC 真值同形态。

### Bug1 早期角色 CG 背景图消失（已定位，待修）
- 规律确认：只有早期角色 CG（背景=页外 Background 四边形）丢背景；后期 CG 背景
  在 spine 图层内不受影响。用户观察与代码一致。
- 根因：SetupPageBackgrounds()（CgPage.cs:106）依赖 alpha_png/<贴图名>.png
  （PC 导出直通 PNG）——设备端自解析管线产物**没有 alpha_png 目录**，PNG 全 miss
  → Background 节点全部禁用。manifest.pages[].background 字段（PC 有 cgbg*.webp
  约 100 页）在 L2a 里写死 null，但运行时消费方是 CgPage 的 _MainTex 名而非该字段。
- 修法 B（定案）：SetupPageBackgrounds 的 PNG miss 时回退**直接从页 bundle
  LoadAsset<Texture2D>(texName)**（cgbg 贴图与 prefab 同包），零导入成本、免导出。
  修法 A（备选）：管线加 cgbg 贴图导出清单进 alpha_png。

### Bug5 CG 首个动作静止（已修，待实机验证）
- 根因：L2a 索引器写 `sanim.AnimationName`——该属性 valid 后返回 track0 **当前**动画，
  索引期实例刚 Instantiate，值随机（null/setup/错动作）→ 播放时
  SetAnimation(0, 错名) 整段静止（"性诞驯鹿 希依 h1/h3"）。
- 修复（CgUpdateIndexer.cs）：改读 prefab 序列化的 _animationName backer 字段（反射），
  SkeletonData.FindAnimation 命中才写、否则写 ""（CgPage 回退 animations[0]，与 PC
  manifest 152 页空值同语义）。

### Bug4 少数 CG spine 只有方形显示区（疑似与 Bug5 同源，先验证后修）
- 推测链：initial_animation 错 → 骨架停在 setup pose → Renderer bounds 塌成局部
  → contain 取景按塌掉的 bounds 算 → 显示区方形。Bug5 修复后大概率随之消失；
  若仍在，查 L2a bounds（按 initialSkin 的 GetBounds）与 CgPage.ComputeWorldBounds
  的 Renderer bounds 路径。

### Bug3 甜蜜女仆 星空奈奈美 h2 全白（已知，登记不动）
- 与本轮改动无关的既有项，维持已知口径。

## 记录约定

- 本文件只登记问题与需求，不写未经实测的根因结论。
- 每条完成后在此更新状态与对应提交/文档链接。
