// 角色鉴赏（CgCharaViewerUi）—— 首页「角色鉴赏」按钮的 demo（2026-11-14；
// 2026-11-22 界面重构：右侧文字列表退场，改为全屏角色网格选人页 + 鉴赏页双状态；
// 2026-11-22 任务 B 鉴赏页增强：换装/暴露度/手动缩放/拖动；
// 2026-11-22 五项修正：①右缘钮对齐游戏序列化真值（pivot=中心、中心距右缘 76）
// ②默认摆位改 contain-fit 居中（2026-11-25 已废，见下「固定比例」）
// ③换装/暴露度/缩放状态不跨角色保留 ④缩放滑条对齐游戏（6px 细轨道 + 35 白圆钮）
// ⑤新增双指捏合缩放入口，见下与各函数前注释）。
// 2026-11-25 固定比例（对齐游戏截图）：游戏 UI_ChaInfo 的 SPINE_DEFAULT_SCALE 实测为
//   (1,1,1)（OnLoadComplete @0x21EDC68），showScale 原样传给 GSpineMgr.CreateSpineChar，
//   没有按屏幕 contain-fit、也不按角色 bounds 逐个归一化 —— 角色之间的相对大小由 cb prefab
//   自身缩放决定（如 cb10018 内部 0.93）。播放器同一骨架的世界尺寸约为游戏显示尺寸的
//   1/0.761（「古代勇者 乌鲁塔」游戏/播放器截图实测），故只乘一次固定常数 SpineUnitFix。
//
// 定位：角色 spine 待机鉴赏页。两个状态在同一画布（sortingOrder=1050）内切换：
//   1) 网格页（GridRoot，CgCharaGridUi 全屏窗口）：一排 4 个角色缩略图卡、上下滑动，
//      右上角「筛选与搜索」弹窗（CgGallery 弹窗逻辑的自包含复制）；
//   2) 鉴赏页（ViewerRoot）：展示选中角色的 cb spine 立绘、播放待机动画（AVG_Idle，loop），
//      右缘衣架换装（BtnR1/R2/R3）+ 束身衣暴露度（BtnCloth）+ 底部缩放条（Zoom 组）。
// 状态机：Open → 网格页（spine 必须已释放）；点卡 → 鉴赏页（ShowChar 流程）；
// 鉴赏页返回 → 回网格页（ReleaseSpine 后再进别的角色不泄漏）；网格页返回 →
// OnCloseRequested（Bootstrap 注入 = Close + 回首页）。
// 明确不做：游戏式「全部/已获得/未获得」标签页、闲置自动 PlayDefaultInteract。
//
// /* 2026-11-22 任务 B + 五项修正（真值 = dump.cs UI_ChaInfo TypeDefIndex 805 + uis.bundle
//    序列化取证 work/tmp/chara_grpass_dump.py，任务书 work/tmp/agent_reports/viewer_fix_briefs_2026-11-22.md） */
//   - 默认摆位（2026-11-25 固定比例 + 2026-11-28 出画自检）：baseScale 恒 = SpineUnitFix
//     （0.761，游戏 scale=1 的播放器等效值），localScale = baseScale×zoomFactor；摆位 =
//     骨架原点按 showPos 落 (0,SpineOriginY=153)，随后**仅当** bounds 顶超出可视区顶
//     （SpineViewTopY=696=画布顶−顶栏104）才向下平移刚好收进（出画自检）。cb prefab 的
//     pivot 不统一，pivot 居中的角色（10001 魔王巴尔 / 47359 待宰海鲜）只钉原点会整幅
//     顶出屏幕上沿且拖不回来；曾试过统一脚线钉位（16217cc，被 6b62e85 回退）但会强制
//     改动所有角色的默认摆位（连与游戏对齐的 10018 也挪走），观感被破坏，已否决——
//     出画自检只动摆错的那几个，其余角色零变化。旧 contain-fit 已废。
//   - 换装：右缘竖排 3 衣架钮（= 游戏 BtnR1/R2/R3）切 cb<id>_<cloth>（cloth=0/1/2）。
//     可用性 = CgActors.HasClothPrefab（缺变体灰+锁不可点）；换装重跑 ShowChar 等价流程
//     （对齐游戏 CheckDiffCloth：重建触摸分区、回放当前 diff（新骨架缺档回 0）、
//     保持 zoom、重定 fit 基准复位居中）。
//   - 状态生命周期（修3）：换角色 = cloth/diff/zoom 全部复位 0/0/1、装载恒 _0 变体；
//     同角色换装的 diff 回放是游戏 CheckDiffCloth 口径，保留。
//   - 暴露度：束身衣钮（= 游戏 BtnCloth）循环 SetCharSkin Lv1→Lv2→Lv3→Lv1（2026-11-23：
//     无 0 档、按钮无数字——游戏 BtnCloth 序列化真值无 Text 子节点；装载即首档 Lv1、
//     缺档顺延；Lv3 马赛克网格由 SetCharSkin 内部 B2 清理）。
//   - 缩放：底部 ZoomOut − 滑条 − ZoomIn + 双指捏合（修5，播放器新增入口；游戏无捏合）；
//     zoomFactor 语义 = 游戏 mZoomScale（绝对倍率，1.0 = 游戏默认），实际 localScale =
//     SpineUnitFix×zoomFactor；SPINE_MIN/MAX_SIZE=0.5/2.5、步进 SPINE_SCALE_OFFSET=0.1、
//     默认 1.0 真值不变。
//   - UI 几何（修1/修4）：右缘 4 钮 anchor=右缘、pivot=中心、中心距右缘 131×0.5797=76
//     （旧 pivot=(1,0.5)+W/2 写法使衣架/束身衣差 35px，废）；衣架 y=268/161/54、束身衣
//     y=-54；Icon/数字/锁按序列化真值定矩形（见 BuildSideControls 注释）；Zoom 组距底
//     360×0.5952=214（y=-586，旧 -740 偏低已废）；滑条 348×35 = 细轨道（高 6/8，Simple
//     拉伸防 9-slice border 越界）+ 35×35 白圆钮（slider_handle.png=UIbak_026 白圆）。
//   - 拖动：TouchArea 按下→位移 >10 画布像素判定拖动（抑制本次点击触摸反应），
//     实时平移 transChar 并按游戏 DRAG_MIN/MAX 真值钳制——口径为「相对装载基线的偏移
//     包络」（±860/−870..+2070 游戏 UI 像素；localPosition 就是游戏 UI 像素值，画布像素
//     位移 ÷UiK 换算。不用绝对值钳的原委见 ApplyDrag 注释：装载基线无真值保证落在界内，
//     绝对钳会让首次拖动瞬移立绘；出画自检后 pivot 居中角色的基线下移，向下拖 -870
//     （≈518 画布 px）足以把立绘送进页面下半部）。pinch 与 pan 互斥（见 PinchStep 注释）。
//
// 装载复用 CgActors（游戏 GSpineMgr.CreateSpineChar 的一比一等价物），原因：
//   bundle 加载（剥 1 字节前缀 + CgStage.SharedBundles 进程缓存）、prefab 缺失兜底
//   cb00000_0、CgPage.FixAllMaterialsInPlace（alpha_png 直通 PNG 材质修复，否则透明区
//   发黑/发白）、马赛克槽位移除（D24 二次修）、表情槽表 + HideNonDefaultEmo、
//   PlayAvgIdleAtLoad —— 待机动画必须是 AVG_Idle 而不是 prefab 自带的 "Idle"：
//   Idle 带 AttachmentTimeline，会把 Emo_01..N 槽的附件摘成 null（眼睛消失），
//   完整结论与真值出处见 CgActors.cs 的装载注释。
//   换角色 = 再次 actors.Load（内部先 ReleaseAll 销毁旧实例）；关闭页 = actors.ReleaseAll。
//   bundle 不 Unload：CgStage.SharedBundles 是进程级缓存，Unload 会毒化播放器侧
//   同键引用（LoadBundleShared 拿到的句柄内容已失效）；内存画像与播放器切剧本一致
//   （驻留增长），demo 接受；正式版应做 LRU（另开任务，不能只改本类）。
//
// 渲染层级（关键约束）：本页 UI 是 ScreenSpaceOverlay 画布（sortingOrder=1050，
// 图鉴 1000 < 本页 1050 < 首页 1100），而 overlay 永远盖在所有相机之上 —— spine 由
// CgStage 的 UiCamera（depth=-8，ScreenSpaceCamera 画布 UiCanvas）渲染在本页画布
// **之下**，所以：
//   - 鉴赏页（ViewerRoot）不放全屏不透明底图（会把 spine 盖死）；网格页（GridRoot）
//     全屏底 Image 属预期 —— 该状态 spine 已释放，且需要它挡射线；
//   - 背景色改走 CgStage.bgCamera.backgroundColor（SolidColor 清屏，Open 时记旧值
//     换成深色、Close 还原）；FitClearCamera 的黑边不受影响；
//   - 顶栏/名字/提示只占各自矩形，spine 显示区不放任何 Graphic。
// spine 挂点 = CgStage.UiRoot（1 世界单位 = 1 逻辑像素，ViewW×ViewH=720×1600 口径，
// 见 CgStage.Build 的 D31 注释）；适配计算用 Renderer bounds（世界单位）反推
// transChar.localScale 与平移量。编辑态没有 PlayerLoop，装载后手动泵一帧
//（SAnim.Update + LateUpdate，与 CgHeadlessSession.Frame 同款手法）让 AVG_Idle
// 首帧 mesh 生成、bounds 可用；Play 模式下 SkeletonAnimation 自更新。
//
/* ================================================================================
 * 触摸交互（2026-11-22，仿原作首页看板娘系统；调研证据见
 * D:/手游文件夹/tkfm/work/tmp/agent_reports/task4_chara_touch.md）
 *
 * 【2026-11-29 起默认**关闭**】`TouchReactEnabled = false`（见字段注释）：分区→Act 映射
 * 与语音号段 `(charID-9001)*1000` 都是推断项（Interactive 表取不到真值），实机表现就是
 * "点一下冒出随机语音、画面没反应"——用户要求先把触摸音效屏蔽、触摸系统延后做。
 * 整套逻辑（分区/连点窗口/PlayReact/PlayReactVoice）一行未删，冒烟显式置 true 才跑。
 *
 * 原作口径（dump.cs / bundle 取证）：
 *   - 分区：cb prefab 每个骨架变体自带 Touch_00/01/02 三个 RectTransform +
 *     PolygonCollider2D 分区对象（UI_SpineChar.TOUCH_STR="Touch_"，点击对象名 → touchID；
 *     GetInteractData(charID, touchID) 按 分区×角色 查服务器 Interactive 表）。
 *     Touch_00 = 全身大区（兜底），Touch_01/02 = 叠在其上的小分区；本页命中测试按
 *     多边形面积升序尝试（小分区优先），直接用 prefab 真值多边形，没有才回退 bounds 三分带。
 *   - 反应：TInteractData{aniID,idleID,emoID,voiceID,actTime,...}（服务器表，静态无）。
 *     aniID>9 → GSpineCharObj.PlayAni 用 "Act_{aniID:D2}"（37 个 cb 真带 Act_11..16）；
 *     emoID → ChangeEmo；voiceID → se<voiceID>；播完回 idle（op18 同款 AddAnimation 排队）。
 *     表缺失 → 本页从该骨架**实际存在**的动画里选：分区优先 Act_1{zone+1}（推断），
 *     随机 Act_NN 次之，AVG_Hit（全部 cb 都有）兜底；语音号段 = se((charID-9001)*1000+n)
 *     （7 位角色语音池，与 cb 角色集完全对账），解析不到就静默跳过。
 *   - 手感：UI_Home.SPINE_CLICK_TIME=3 / SPINE_CLICK_COUNT=5 → 3 秒内连点 5 次触发
 *     特殊反应（真值常量；特殊动画取最高 Act_NN，无 Act 用 AVG_Hit）；反应期间再点击
 *     不重启（只累计连点计数）；闲置自动 PlayDefaultInteract 未做（正式版再议）。
 *   - 动画驱动：Play 模式 SkeletonAnimation 自更新（animDt 口径，不碰 timeScale）；
 *     edit-mode 冒烟用 PumpTouchFrame(dt) 手泵（同 PumpOneFrame 手法）。
 *
 * 输入接线：ViewerRoot 最底层放一块全透明 raycast Image（TouchArea）吃 spine 显示区的
 * 点击（overlay 画布顶层组件先收 → 点顶栏不触发触摸）；网格页时 ViewerRoot 整体
 * inactive + GridRoot 自身 Image 挡射线 → 点卡绝不触发触摸分区；viewer 在前台时
 * Bootstrap HandleForegroundInput 分支④整体吞输入，触摸点击不会透传成剧本推进。
 * ================================================================================ */
// UI 不依赖 skin.json（demo 从简；网格页与鉴赏页操作钮的皮肤素材都走 gallery/ui 游戏解包
// 图形，LoadTex/LoadedSprite/LoadHeavyFont = CgCharaGridUi 同款；鉴赏页不建 LayoutGroup，
// 右缘钮组/缩放条全部锚点直排）。
// 版式：锚点比例定位；网格页的单层 GridLayoutGroup + ContentSizeFitter 在
// CgCharaGridUi（工程禁嵌套 LayoutGroup —— 首帧只算外层的坑，见 CgHomeUi 头注释）。
// Headless（boot.Headless）不建画布、全部 no-op（不参入批跑）。
// edit-mode 冒烟：CgCharaViewerSmoke（网格卡数/4 列 / 分批缩略图 / 筛选弹窗 /
// 选中装载 / AVG_Idle / 切换销毁 / 未知 id 安全 no-op / 双层返回键 / 关闭释放 /
// 触摸交互 / 换装 / 暴露度 / 缩放 / 拖动 / CapturePng 出图）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    // IPointerClickHandler / IPointerDownHandler / IDragHandler / IPointerUpHandler：只有
    // TouchArea（ViewerRoot 最底层全透明 Image）起手的点击/拖动会沿父链路由到这里
    //（右缘钮组/缩放条的 Button 与 Slider 在更近的层级先接管）；见 BuildTouchArea 注释。
    public class CgCharaViewerUi : MonoBehaviour, IPointerClickHandler, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        // ---- 常量（画布 720×1600 参考系，锚点比例定位；与 CgStage.ViewW/ViewH 口径一致）
        const float ViewW = 720f, ViewH = 1600f;
        const float TopBarH = 104f;                  // 鉴赏页顶栏高（标题 + 返回）
        // 分帧加载窗口在重活之后的沉降帧数：保证 Show 之后 ≥2 次帧尾渲染才轮到 Hide
        // （引擎事实见 BeginLoad 字段注释；与 CgGallery.OpenSettleFrames 同口径）
        const int SettleFrames = 3;
        // spine 显示区（逻辑单位，UiRoot 画布中心为原点：x∈[-360,360] y∈[-800,800]）
        //   2026-11-22 重构：右侧 236px 列表删除 → 立绘居中（x=0）；
        //   顶栏占顶部 104 → 空区 y ∈ [-800, 696]，中心 -52。
        //   2026-11-22 修2：SpineCenter = 顶栏下空区中心（仅「未选中」提示文字用；立绘摆位
        //   自 2026-11-25 起改按骨架原点，见 PositionSpine）。
        static readonly Vector3 SpineCenter = new Vector3(0f, -52f, 0f);
        // 2026-11-25 固定比例真值（见文件头）：游戏 SPINE_DEFAULT_SCALE=(1,1,1)，不 fit。
        // SpineUnitFix = 游戏 scale=1 在播放器空间的等效 localScale。先用截图比例估算
        // 0.767（1593/903 × 旧 fit 0.435），再按渲染实测微调：0.767 时可见高度 1337px，
        // 游戏折算 1327.5px → 0.767×1327.5/1337 = 0.761。
        // SpineOriginY = 游戏摆位原点（showPos）的画布 y。由乌鲁塔对齐反推：固定比例
        // 0.761 下 bounds 底边落在 -778（游戏脚底 1894px）时，baseline.localPosition.y
        // =257 游戏单位 × UiK(1600/2688) ≈ 153。
        // 【2026-11-28 出画自检】pivot 靠中的角色（10001 魔王巴尔 / 47359 待宰海鲜）在原点
        // 摆位下头顶出顶栏、且下移包络（-870 游戏单位≈518 画布px）拉不回下半页。曾试过
        // "bounds 底边钉统一脚线 SpineFeetY=-778"（16217cc，后被 6b62e85 回退）——但那会
        // **强制改动所有角色的默认摆位**，连与游戏逐像素对齐的 10018 等也被挪走，观感被
        // 破坏（用户明确否决）。新口径 = 原点摆位照旧，量 bounds 后**仅当头顶超出可视区
        // 顶（SpineViewTopY=696）才向下平移刚好收进**；未超出的角色零变化；底部裁切
        // （10009 游戏同款）不处理。调查依据：全部 cb prefab 根节点 authored 摆位均为
        // (0,0)、Character_C 无位置字段 → 游戏对每个角色同一原点，逐角色差异来自骨架
        // 内部骨骼高度，不存在可读的逐角色摆位数据。
        const float SpineUnitFix = 0.761f;
        const float SpineOriginY = 153f;
        // spine 可视区顶 = 画布顶(800) − 鉴赏页顶栏(TopBarH=104)；头顶超出此线才触发下移。
        const float SpineViewTopY = 696f;
        // 配色（近黑紫底 + 淡蓝点缀，与首页背景色系一致）
        static readonly Color BarColor = new Color(0.10f, 0.08f, 0.13f, 0.92f);
        static readonly Color RowColor = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color TextColor = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color HintColor = new Color(0.62f, 0.62f, 0.70f, 1f);
        // 右缘钮组 / 缩放条配色（2026-11-22 收尾对齐 uis.bundle 序列化真值，探针
        // work/tmp/chara_color_probe.py 对 UI_ChaInfo/GrpView 全量取证）：
        //   底板 UIbtn_007 一律 alpha=0（透明，只显示 Icon；BtnR1/R2/R3、BtnCloth、
        //   ZoomIn/ZoomOut 全部 (1,1,1,0)）——点击热区由透明底板承担；
        //   衣架 Icon/数字 Text：可用=白 (1,1,1,1)（prefab 默认 R1=当前+可用）、
        //   缺变体=白×0.235 + Lock 白显（R2/R3 默认态）；「可用非当前」游戏真值无
        //   静态样本（运行时状态），取两真值之间的 0.65 自定高亮口径（推断项）；
        //   滑条 Background=UIbak_001×(0,0,0,0.196)、Fill=UIbak_001×(0.18,0.729,0.973,1)
        //   （#2EB9F8 亮蓝）、Handle=UIbak_026×白。
        static readonly Color PlateColor = new Color(1f, 1f, 1f, 0f);          // UIbtn_007 ×0
        static readonly Color HangerCurrentColor = new Color(1f, 1f, 1f, 1f);  // 当前衣架（真值亮态）
        static readonly Color HangerIdleColor = new Color(1f, 1f, 1f, 0.65f);  // 可用非当前（推断，见上）
        static readonly Color HangerLockColor = new Color(1f, 1f, 1f, 0.235f); // 缺变体（真值暗态）
        static readonly Color SliderBgColor = new Color(0f, 0f, 0f, 0.196f);        // UIbak_001 ×黑 19.6%
        static readonly Color SliderFillColor = new Color(0.18f, 0.729f, 0.973f, 1f); // #2EB9F8
        const string BgCameraBackColor = "#1A1521";   // Open 时 bgCamera 的背景（近黑紫，与首页同系）

        /* ---- 鉴赏页操作真值（dump.cs UI_ChaInfo TypeDefIndex 805；拖动边界为游戏 UI 像素，
         * 与 transChar.localPosition 同一空间，见 CgActors.cs 坐标系注释） */
        const float SpineMinSize = 0.5f;       // SPINE_MIN_SIZE
        const float SpineMaxSize = 2.5f;       // SPINE_MAX_SIZE
        const float SpineScaleOffset = 0.1f;   // SPINE_SCALE_OFFSET（ZoomIn/Out 步进）
        const float DragMinX = -860f;          // DRAG_MIN_X
        const float DragMaxX = 860f;           // DRAG_MAX_X
        const float DragMinY = -870f;          // DRAG_MIN_Y
        const float DragMaxY = 2070f;          // DRAG_MAX_Y
        const float DragThresholdCanvas = 10f; // 位移阈值（画布像素）：>10 判定拖动并抑制点击

        // ---- 右缘钮组 / 底部缩放条几何（2026-11-22 修1/修4：游戏 UI_ChaInfo/GrpView 序列化
        //      真值 1242×2688，x×0.5797(=720/1242)、y×0.5952(=1600/2688) 换算到 720×1600 画布；
        //      右缘钮 pivot=中心、中心距右缘 131→76，见 BuildSideControls/BuildZoomBar 注释）
        const float SideCenterX = 76f;         // 右缘钮中心距右缘（131×0.5797；ap.x=-76，pivot=中心）
        const float HangerW = 116f, HangerH = 70f;     // BtnR1/R2/R3 200×120（点击热区）
        const float ClothW = 81f, ClothH = 81f;        // BtnCloth 140×140（热区；视觉=140×1.2）
        const float HangerY0 = 268f, HangerGap = 107f; // 衣架 y=450/270/90 → 268/161/54
        const float ClothY = -54f;                     // 束身衣 y=-90 → -54
        const float HangerIconW = 83f, HangerIconH = 60f;  // BtnR*.Icon 110×80×1.3
        const float HangerNumW = 16f, HangerNumH = 42f;    // BtnR*.Text 28×72
        const float HangerLockW = 40f, HangerLockH = 47f;  // BtnR*.Lock 86×102×0.8
        const float ClothIconW = 64f, ClothIconH = 64f;    // BtnCloth.Icon 110×110
        const float ZoomY = -586f;                     // Zoom 组 ap y（距底 360×0.5952=214 → -586）
        const float ZoomBtnX = 232f;                   // ZoomOut/In x=±400（±232）
        const float ZoomBtnSize = 63f;                 // ZoomIn/Out 108×108×1.2
        const float ZoomIconW = 53f, ZoomIconH = 51f;  // ZoomIn/Out Icon 76×74×1.2
        const float SliderW = 348f, SliderH = 35f;     // Slider 600×60
        const float SliderTrackH = 6f;                 // Background 细条高（真值 sizeDelta.y=10）
        const float SliderFillH = 8f;                  // Fill 细条高（Fill Area 带高）
        const float SliderHandleSize = 35f;            // Handle 宽（真值 sizeDelta.x=60）
        // ---- 触摸手感常量（UI_Home 真值：dump.cs TypeDefIndex 1172）
        const float TouchSpecialWindowSec = 3f;       // SPINE_CLICK_TIME：连点窗口
        const int TouchSpecialCount = 5;              // SPINE_CLICK_COUNT：触发特殊反应的连点数
        // 7 位角色语音号段：se((charID-9001)*1000 + n)。与 287 个 cb 对账全对上
        //（10001..10022 → 1000..1021、10081/10082 → 1080/1081、10091..10095 → 1090..1094、
        // 10201 → 1200），号段内容 = 该角色的语音池（推断：原作 TInteractData.voiceID 取自这里）
        const int VoiceSegCharOffset = 9001;

        public class CharItem
        {
            public int id;
            public string name;
        }

        // ================================================================ 对外状态
        public bool Visible => canvasGo != null && canvasGo.activeSelf;
        public bool IsHeadless { get; private set; }
        public int CharCount => chars.Count;
        public int SelectedId { get; private set; } = -1;
        public int SelectedIndex { get; private set; } = -1;
        public string SelectedLabel => nameLabel != null ? nameLabel.text : "";
        public bool SpineLoaded { get; private set; }
        public string SpineAnimationName { get; private set; } = "";
        public GameObject SpineRoot => actor != null ? actor.Root : null;
        public Spine.Unity.SkeletonAnimation SpineSAnim => actor != null ? actor.SAnim : null;
        public Vector3 SpineLocalScale => spineTrans != null ? spineTrans.localScale : Vector3.zero;
        /// <summary>固定基准缩放（= SpineUnitFix 0.761）。
        /// localScale = SpineBaseScale × ZoomFactor（2026-11-25 固定比例口径；冒烟按此对账）。</summary>
        public float SpineBaseScale => baseScale;
        public Vector3 SpineLocalPosition => spineTrans != null ? spineTrans.localPosition : Vector3.zero;

        // ---- 网格页 / 鉴赏页双状态（2026-11-22 重构）
        /// <summary>网格窗口（选人页；CgCharaGridUi，含筛选弹窗与分批缩略图）。</summary>
        public CgCharaGridUi Grid => grid;
        /// <summary>网格页可见（Open 之后、点卡进鉴赏之前）。</summary>
        public bool GridVisible => grid != null && grid.Visible;
        /// <summary>鉴赏页在前台（spine 展示中；网格页 = false）。</summary>
        public bool InViewerState => viewerRootGo != null && viewerRootGo.activeSelf;

        // ---- 触摸交互（冒烟/诊断只读钩子 + 测试驱动入口，见文件头触摸注释）
        /// <summary>当前角色的触摸分区数（prefab 真值 Touch_NN 多边形；未装载 = 0）。</summary>
        public int TouchZoneCount => touchZones.Count;
        /// <summary>分区是否来自 prefab 真值多边形（false = bounds 三分带回退）。</summary>
        public bool TouchZonesFromPrefab => touchZonesFromPrefab;
        /// <summary>反应动画在播（播完回 AVG_Idle 之前）——期间再点击不重启。</summary>
        public bool ReactBusy => reactActive && reactEntry != null
                                 && actor?.SAnim?.state != null
                                 && ReferenceEquals(actor.SAnim.state.GetCurrent(0), reactEntry)
                                 && !reactEntry.IsComplete;
        /// <summary>上一次触发的反应动画名（"" = 该骨架没有可用反应动画）。</summary>
        public string LastReactAnimation => lastReactAnimation;
        /// <summary>上一次反应的分区（TouchReactZone 直调时 = 传入值）。</summary>
        public int LastReactZone => lastReactZone;
        /// <summary>上一次实际起播的语音 rel（"" = 静默跳过：无语音池 / 无音频系统 / 解析失败）。</summary>
        public string LastVoiceName => lastVoiceRel;
        /// <summary>当前角色的语音池条数（(charID-9001)*1000 号段；edit-mode 也可断言）。</summary>
        public int VoicePoolCount => SelectedId > 0 && voicePoolCache.TryGetValue(SelectedId, out var p) ? p.Count : 0;
        /// <summary>连点计数（3 秒窗口，达到 5 触发特殊反应后清零）。</summary>
        public int TouchHitCount => touchHitCount;
        /// <summary>TouchArea 是否在场且位于其容器（ViewerRoot）最底层（UI 点击优先于
        /// 触摸区的口径；网格页时 ViewerRoot 整体 inactive，网格 Image 另行挡射线）。</summary>
        public bool TouchAreaBottom => touchAreaImg != null && touchAreaImg.transform.GetSiblingIndex() == 0;

        /// <summary>Bootstrap 注入的「关闭并回首页」回调（viewer.Close + Home.Show）。
        /// null 时 PressBack 只 Close。</summary>
        public Action OnCloseRequested;

        // ---- 换装 / 暴露度 / 缩放 / 拖动（2026-11-22 任务 B；冒烟与诊断只读钩子 + 测试驱动）
        /// <summary>当前 cloth 变体（0..2；修3：换角色复位 0，同角色换装经 ChangeClothWork 更新）。</summary>
        public int CurrentCloth => currentCloth;
        /// <summary>暴露度档位（2026-11-23：1..3=Lv1..Lv3 循环档、无 0 档，装载即首档；
        /// 0 = 骨架没有任何 Lv 档时的兜底态，不进循环）。</summary>
        public int CurrentDiff => currentDiff;
        /// <summary>手动缩放乘数（UI_ChaInfo SPINE_MIN/MAX_SIZE 钳制；乘在固定基准上，1 = 游戏默认）。</summary>
        public float ZoomFactor => zoomFactor;
        /// <summary>当前角色的可用衣架数（cb&lt;id&gt;_0/_1/_2 中实际存在的变体数）。</summary>
        public int ClothCount { get { int n = 0; for (int i = 0; i < 3; i++) if (hangerAvail[i]) n++; return n; } }
        /// <summary>当前骨架实际存在的可循环暴露度档位数（1..3；cb10001 取证 3，0=default 不算）。</summary>
        public int AvailableDiffCount => SpineLoaded && actors != null ? DiffStates().Count : 0;
        /// <summary>底部缩放滑条（冒烟双向同步断言：拖滑条 → ZoomFactor）。</summary>
        public UnityEngine.UI.Slider ZoomSlider => zoomSlider;
        /// <summary>衣架可用性（false = 缺变体，UI 已置灰加锁不可点）。</summary>
        public bool HangerAvailable(int cloth) => cloth >= 0 && cloth < 3 && hangerAvail[cloth];
        /// <summary>任意角色的 cloth 变体探测（CgActors.HasClothPrefab 转发；viewer 未装载
        /// 也可用，会惰性建 actors 并装载该角色 bundle 容器——冒烟只用于少量候选）。</summary>
        public bool HasClothPrefab(int charId, int cloth)
        {
            if (IsHeadless) return false;
            if (actors == null)
            {
                if (stage == null || stage.UiRoot == null) return false;
                actors = new CgActors(stage, stage.UiRoot) { LogFn = s => Debug.Log("[TKFM] [chara] " + s) };
            }
            return actors.HasClothPrefab(charId, cloth);
        }
        /// <summary>角色表第 i 行的 id（冒烟探测用；越界 = -1）。</summary>
        public int CharIdAt(int i) => i >= 0 && i < chars.Count ? chars[i].id : -1;

        /// <summary>冒烟/外部驱动：直接设缩放（钳制 + 应用 + 滑条同步，与 ± 按钮同一路径）。</summary>
        public void SetZoomForTest(float z) => SetZoom(z);

        /// <summary>edit-mode 冒烟驱动：直接走内部拖动逻辑（OnDrag 同一条 ApplyDrag：
        /// 画布像素位移 ÷UiK → localPosition 增量 + 游戏真值钳制），并把 dragSuppressClick
        /// 置真 = 拖后一次点击被抑制（真实 OnDrag 同口径）。edit-mode 无 Input，无法走
        /// ExecuteEvents，故由冒烟直调。</summary>
        public void DragSpineForTest(float dxCanvas, float dyCanvas)
        {
            if (!SpineLoaded || spineTrans == null) return;
            dragSuppressClick = true;
            dragActive = true;
            ApplyDrag(spineTrans.localPosition, new Vector2(dxCanvas, dyCanvas));
        }

        /// <summary>edit-mode 冒烟驱动：双指捏合缩放（与 OnDrag 双指分支完全共用 PinchStep
        /// 核心，2026-11-22 修5）。首次调用建立基线（pinchStartDist=startDist、
        /// pinchStartZoom=当前 zoomFactor），其后按 curDist/pinchStartDist 比例驱动 SetZoom
        ///（钳 0.5–2.5 + ApplyZoom + 滑条同步）；进入 pinch 即置 dragSuppressClick = 捏合后
        /// 一次点击被吞（与真实双指 pinch 同口径）。edit-mode 无 Input、无法构造双指
        /// PointerEventData，故由冒烟直调。</summary>
        public void PinchZoomForTest(float startDist, float curDist) => PinchStep(startDist, curDist);

        /// <summary>冒烟驱动：TouchArea 点击的落点处理（OnPointerClick 命中后的同一路径，
        /// 含拖动抑制检查；edit-mode 无 Input 无法走 ExecuteEvents）。</summary>
        public void TouchAreaClickForTest(float uiX, float uiY) => HandleTouchAreaClick(uiX, uiY);

        /// <summary>加载窗口用的 CgLoadingUi 引用。默认读 Bootstrap 的公有 Loading 属性
        /// （Start 里于本类之前已 Create，零 Bootstrap 改动）；setter 供 edit-mode 冒烟
        /// 显式注入一个真实实例做 Begin/End 配对断言（见 ScopeLoading 注释）。</summary>
        CgLoadingUi loadingOverride;
        public CgLoadingUi Loading
        {
            get => loadingOverride != null ? loadingOverride : (boot != null ? boot.Loading : null);
            set => loadingOverride = value;
        }

        // 加载窗口是否启用（2026-11-15，同 CgGallery.Open 的 scope 口径）：
        //   Play 模式：boot.Loading 非空（Bootstrap.Start 先建 Loading 再建本类）→ 启用；
        //   edit-mode 冒烟：boot.Loading 恒为 null（Start 不跑）→ 完全 no-op，22 项断言行为不变；
        //   冒烟显式注入 Loading 时：即使 edit-mode 也只登记 Begin/End 引用计数供配对断言，
        //   编辑态没有 PlayerLoop、CgLoadingUi.Update 不推进 TickScope → 计时跨不过 0.3s
        //   → 绝不 Show/Hide，选中装载仍是同步直通路（与 !Application.isPlaying 门等价的安全）。
        CgLoadingUi ScopeLoading()
        {
            if (IsHeadless) return null;
            var l = Loading;
            if (l == null) return null;
            if (!Application.isPlaying && loadingOverride == null) return null;
            return l;
        }

        /* 【2026-11-15 二修：把长加载真正分帧，否则 loading 根本不会显示】
         * 引擎事实（验收审查指出的功能缺陷，同 CgGallery.Open 二修）：
         *   ① CgLoadingUi 的 scope 计时靠 Update() 每帧喂 Time.unscaledDeltaTime —— 单个同步
         *      阻塞帧里没有第二次 Update()，TickScope 推不动；
         *   ② SetActive(true) 要等帧尾渲染才上屏，Show+Hide 挤在一帧 = 永远看不见；
         *   ③ 阻塞帧的「下一帧」Update 会拿到这段墙钟大 delta（0.5~2s，正是 AdvanceSpin
         *      要钳 0.05 的那个 dt）→ 那才是 TickScope 跨过 0.3s、Show 的时机。
         * 旧实现把 actors.Load + FitSpine 压在一帧、BeginScope/EndScope 同帧收尾 → 长加载期间
         * loading 一律不显示。修法 = 起协程把重活拆到多个帧（照 PlayRoutine 先例）：
         *   BeginScope → [帧①：actors.Load 同步阻塞] → yield（把阻塞帧的墙钟 delta 交给下一帧
         *   Update 的 TickScope 一次跨 0.3s → Show → 帧尾上屏）→ [帧②：FitSpine + 状态一次置好]
         *   → yield×N 沉降帧 → EndScope。后续轻活因此跑在「loading 已可见」的帧里，而不是同帧
         *   Show+Hide；沉降帧保证 Show 之后 ≥2 次帧尾渲染才轮到 Hide。短加载（总耗时 <0.3s）
         *   累计不到阈值 → 全程不闪。
         * 状态在首段同步置好（StartCoroutine 调用帧就执行到第一个 yield），Close() 中途收尾
         * 也不会出现「已关但状态说已装载」的半初始化。
         * edit-mode（!Application.isPlaying / 无 Loading）：手动泵同一个迭代器到结束（yield null
         * 被忽略）→ 全同步，22 项既有冒烟 + §9 注入断言行为一字不变，绝不 StartCoroutine
         *（编辑态没有 PlayerLoop，起了也不会推进）。 */
        Coroutine loadRoutine;
        CgLoadingUi.Scope loadScope;
        bool loadScopeActive;

        // 冒烟/诊断只读钩子（不依赖 PlayerLoop；ForceAsyncLoad 是 edit-mode 注入开关）
        public bool ForceAsyncLoad;
        public bool LastLoadWasAsync { get; private set; }        // 上次加载是否「判定」该分帧
        public bool LastLoadUsedCoroutine { get; private set; }   // 上次加载是否真的 StartCoroutine（仅 Play）
        public bool LastLoadDone { get; private set; }            // 上次加载迭代器是否跑完
        public int LastLoadFrameYields { get; private set; }      // 上次加载迭代器的 yield return null 个数

        // 运行时 + 确有 Loading → 分帧协程；ForceAsyncLoad 仅让 edit-mode 冒烟模拟该「判定」。
        // 注意：是否真的走协程还要看 Application.isPlaying（edit-mode 永远同步泵），否则
        // 注入了 Loading 的 §9 冒烟会把迭代器悬挂在 PlayerLoop 里、Begin/End 失配。
        bool WantAsyncLoad() => (Application.isPlaying && ScopeLoading() != null) || ForceAsyncLoad;

        // 唯一入口：work 是纯加载步骤迭代器；ScopedSteps 在其外面包 scope Begin/End + done 标志。
        void BeginLoad(CgLoadingUi l, IEnumerator work)
        {
            bool async = WantAsyncLoad();
            LastLoadWasAsync = async;
            LastLoadUsedCoroutine = false;
            LastLoadDone = false;
            LastLoadFrameYields = 0;

            // 连点/换角色：停掉上一条在途协程（StopCoroutine 不跑迭代器 finally，故下面显式
            // EndLoadScope 兜底，防悬挂 scope 让引用计数归不了零）
            if (loadRoutine != null) { StopCoroutine(loadRoutine); loadRoutine = null; }
            EndLoadScope();

            var scoped = ScopedSteps(l, work);
            if (!Application.isPlaying || !async)
            {
                // edit-mode / 运行时无 Loading：同步泵（yield null 被忽略，Begin/End/finally 全跑到）
                while (scoped.MoveNext()) { }
                return;
            }
            // 真机 / Play：由 PlayerLoop 分帧驱动（不改 Bootstrap，直接读 boot.Loading 公有属性）
            LastLoadUsedCoroutine = true;
            loadRoutine = StartCoroutine(scoped);
        }

        IEnumerator ScopedSteps(CgLoadingUi l, IEnumerator work)
        {
            if (l != null && !loadScopeActive)
            {
                loadScope = l.BeginScope();
                loadScopeActive = true;
            }
            try
            {
                while (work.MoveNext()) yield return work.Current;   // 把 work 的分帧点透传出去
            }
            finally
            {
                // 沉降帧都在 work 体内、finally 里不含 yield（C# 迭代器约束）；这里只收尾。
                LastLoadDone = true;
                EndLoadScope();      // 最外层 EndScope 才 Hide（scopeOwnsVisible 语义）；绝不碰 PlayRoutine 的 Show
            }
        }

        // 幂等收尾：StopCoroutine / Close 都显式调用，防 Begin/End 失配
        void EndLoadScope()
        {
            if (loadScopeActive)
            {
                loadScopeActive = false;
                loadScope.End();     // → CgLoadingUi.EndScope：引用计数归零才 Hide
                loadScope = default(CgLoadingUi.Scope);
            }
        }

        // ================================================================ 初始化
        CgPlayerBootstrap boot;
        CgData data;
        CgStage stage;
        Font font;
        CgActors actors;                    // 惰性建：首次选中角色时才需要
        CgActor actor;                      // 当前展示的立绘（CgActors.list[0]）
        Transform spineTrans;
        readonly List<CharItem> chars = new List<CharItem>();
        GameObject canvasGo, viewerRootGo;
        CgCharaGridUi grid;                 // 网格窗口（选人页，见 CgCharaGridUi 头注释）
        Text nameLabel, hintLabel;
        Color prevBgColor;
        bool bgSaved;

        // ---- 触摸交互内部状态（文件头「触摸交互」注释）
        class TouchZoneInfo
        {
            public int id;                      // Touch_NN 的 N
            public PolygonCollider2D col;
            public float area;                  // 多边形面积（升序尝试 = 覆盖在上的小分区优先）
        }
        readonly List<TouchZoneInfo> touchZones = new List<TouchZoneInfo>();
        bool touchZonesFromPrefab;
        Image touchAreaImg;                     // 画布最底层的全透明 raycast Image
        bool reactActive;                       // 反应动画在播（ReactBusy 的闸门）
        Spine.TrackEntry reactEntry;            // 反应动画的 track0 entry（播完/被顶掉 = 结束）
        int reactEmo;                           // 反应期临时表情（>0 时结束回 0）
        string lastReactAnimation = "";
        int lastReactZone = -1;
        string lastVoiceRel = "";
        int touchHitCount;                      // 连点计数（TouchSpecialWindowSec 窗口）
        double touchHitWindowStart;
        double touchClock;                      // 触摸时钟：Play 由 Update 喂、edit-mode 由 PumpTouchFrame 喂
        readonly Dictionary<int, List<int>> voicePoolCache = new Dictionary<int, List<int>>();

        // ---- 换装 / 暴露度 / 缩放 / 拖动内部状态（2026-11-22 任务 B）
        int currentCloth;                       // 当前 cloth 变体（0..2）
        int currentDiff;                        // 暴露度档位（1..3 循环；0=骨架无 Lv 档的兜底，2026-11-23）
        float zoomFactor = 1f;                  // 手动缩放乘数（SPINE_MIN/MAX 口径 0.5..2.5）
        float baseScale = 0.761f;               // 固定基准（SpineUnitFix；2026-11-25 固定比例）
        readonly bool[] hangerAvail = new bool[3];
        readonly Button[] hangerButtons = new Button[3];
        readonly Image[] hangerIconImgs = new Image[3];     // 衣架图标（亮暗=状态，底板恒透明）
        readonly Text[] hangerNumTexts = new Text[3];       // 编号 1/2/3（亮暗随图标）
        readonly Image[] hangerLockImgs = new Image[3];
        Button clothButton;
        UnityEngine.UI.Slider zoomSlider;
        bool zoomSliderSyncing;                 // ApplyZoom→SyncZoomSlider 的回环抑制
        // 拖动：按下记录起点，位移 >DragThresholdCanvas 判定拖动并抑制本次点击触摸反应
        bool dragPressActive;
        Vector2 dragPressCanvas;                // 按下起点（画布坐标）
        Vector3 dragSpineStart;                 // 按下时 transChar.localPosition（游戏 UI 像素）
        bool dragActive;
        bool dragSuppressClick;
        Vector3 dragBaseline;                   // 装载基线（最近一次 PositionSpine 后的
                                                // localPosition；钳制 = 相对它的偏移包络。
                                                // 2026-11-28 出画自检后，pivot 居中角色的
                                                // 基线被下移、不再是固定 153/UiK，见 ApplyDrag 注释）
        // ---- 双指捏合缩放簿记（2026-11-22 修5，见 PinchStep 注释）：activePointers =
        // pointerId → 画布坐标（OnPointerDown 登记 / OnDrag 更新 / OnPointerUp 移除，
        // 全部抬起后必空）；pinch 基线 = 进入时两指间距 + 当时 zoomFactor（pan 与 pinch 互斥）
        readonly Dictionary<int, Vector2> activePointers = new Dictionary<int, Vector2>();
        bool pinchActive;                       // pinch 进行中（≥2 指在场即进入，<2 指即结束）
        float pinchStartDist;                   // 进入 pinch 时的两指间距（画布像素）
        float pinchStartZoom = 1f;              // 进入 pinch 时的 zoomFactor（缩放基线）
        // gallery/ui 素材（LoadTex/LoadedSprite = CgCharaGridUi 同款，本页自包含一份）
        string galleryRoot;
        Font heavyFont;
        readonly Dictionary<string, Texture2D> uiTexCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, Sprite> uiSpriteCache = new Dictionary<string, Sprite>();
        readonly Dictionary<string, Vector4> uiBorders = new Dictionary<string, Vector4>();

        public static CgCharaViewerUi Create(CgPlayerBootstrap boot, CgData d, CgStage st, Font f)
        {
            var go = new GameObject("CgCharaViewerUi");
            var ui = go.AddComponent<CgCharaViewerUi>();
            ui.Initialize(boot, d, st, f);
            return ui;
        }

        public void Initialize(CgPlayerBootstrap boot, CgData d, CgStage st, Font f)
        {
            this.boot = boot;
            data = d;
            stage = st;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            IsHeadless = boot != null && boot.Headless;
            if (IsHeadless) return;      // 无头批跑不建画布，显隐/选择接口全部 no-op
            LoadChars();
            BuildUi();
            canvasGo.SetActive(false);   // 默认隐藏，由 Bootstrap 的 OnOpenCharaViewer 打开
        }

        // 数据源与 CgGallery.LoadData 同口径：webPublic 优先、dataRoot 兜底找 gallery.json。
        // 本页（鉴赏）只取 id/name；缩略图等完整字段由网格页 CgCharaGridUi 自行加载
        //（212 张 256×512 分批解码，见其 P1 注释）。galleryRoot 留存给鉴赏页操作钮素材
        //（gallery/ui/，见 LoadTex）。
        void LoadChars()
        {
            string rootDir = null;
            foreach (var r in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (File.Exists(Path.Combine(r, "gallery.json"))) { rootDir = r; break; }
            }
            if (rootDir == null)
            {
                Debug.LogWarning("[TKFM] [chara] 找不到 gallery.json（先跑 work/tools/build_gallery.py），角色表为空");
                return;
            }
            galleryRoot = rootDir;
            var jo = JObject.Parse(File.ReadAllText(Path.Combine(rootDir, "gallery.json")));
            // 【2026-11-26 分类页】列表真值 = spines[]（310 个 cb bundle − id=0 占位 = 309），
            // 与网格 CgCharaGridUi 同一份；旧口径只读 chars[] 的 214 人，双人/敌人/未归类
            // 条目 SelectIndex 会找不到下标。spines 缺失时回退 chars[]（旧数据根）。
            var spines = jo["spines"] as JArray;
            if (spines != null && spines.Count > 0)
            {
                foreach (var s in spines)
                {
                    int cb = (int?)s["cb"] ?? 0;
                    if (cb <= 0) continue;              // cb00000 占位（id=0）不进列表
                    chars.Add(new CharItem { id = cb, name = (string)s["name"] ?? "" });
                }
            }
            else
            {
                foreach (var c in jo["chars"] as JArray ?? new JArray())
                {
                    var it = new CharItem
                    {
                        id = (int?)c["id"] ?? 0,
                        name = (string)c["name"] ?? "",
                    };
                    if (it.id > 0) chars.Add(it);
                }
            }
            Debug.Log($"[TKFM] [chara] 角色表 {chars.Count} 人 · root={rootDir}");
            LoadUiBorders();
        }

        // ================================================================ 构建
        void BuildUi()
        {
            canvasGo = new GameObject("CgCharaCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1050;   // 图鉴 1000 < 本页 1050 < 首页 1100（加载 2000 / 致命错误 9999 在上）
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ViewW, ViewH);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;      // 与 CgGallery/CgHomeUi 一致：以高度为基准
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgCharaEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            // 注意：鉴赏页不放全屏底图 —— overlay 会盖住 UiCamera 渲染的 spine（见文件头
            // 注释），背景色由 Open() 写进 CgStage.bgCamera.backgroundColor；网格页的全屏
            // 底 Image 在 GridRoot 里（spine 已释放，盖住不碍事，还挡射线）。
            BuildViewerRoot();
            BuildGridWindow();
        }

        // 鉴赏页根节点：TouchArea（最底层）+ 顶栏 + 角色名 + 提示 + 右缘钮组 + 底部缩放条。
        // 网格页打开时本根整体 inactive（spine 已释放，TouchArea 自然收不到射线）。
        // 右缘钮组/缩放条建在 TouchArea 之后（sibling 更高）→ 射线优先命中按钮，
        // 按钮上的按下/拖动不会进 TouchArea 的触摸/拖动路径。
        void BuildViewerRoot()
        {
            viewerRootGo = new GameObject("ViewerRoot", typeof(RectTransform));
            viewerRootGo.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)viewerRootGo.transform);
            BuildTouchArea();
            BuildTopBar();
            BuildSpineArea();
            BuildSideControls();
            BuildZoomBar();
        }

        // 触摸区：ViewerRoot 最底层的全透明 Image（先建 = sibling 0，顶栏后建压在上面，
        // uGUI 射线取最上层 → 点 UI 不触发触摸分区）。它吃掉 spine 显示区的点击，
        // 而 viewer 前台时 Bootstrap 分支④整体吞输入 → 触摸点击不会透传成剧本推进。
        // 点击处理不走独立转发组件（嵌套 MonoBehaviour 文件名不匹配，编辑器 AddComponent
        // 有坑）：IPointerClickHandler 由本类自己实现，ExecuteEvents 沿父链找到
        // TouchArea→ViewerRoot→canvas→本组件，顶栏返回按钮自带的 Button 在更近的层级先接管。
        void BuildTouchArea()
        {
            var go = new GameObject("TouchArea", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(viewerRootGo.transform, false);
            Stretch((RectTransform)go.transform);
            touchAreaImg = go.GetComponent<Image>();
            touchAreaImg.color = new Color(0f, 0f, 0f, 0f);   // 全透明但 raycastTarget=true
            touchAreaImg.raycastTarget = true;
        }

        // TouchArea 的点击转 HandleTouchAreaClick（overlay 画布无 worldCamera →
        // pressEventCamera=null，localPoint 就是参考系 720×1600 的画布坐标，y 向上、原点居中）。
        // 严格只认射线命中 TouchArea 本体的点击：TopBar 等无 Button 的 UI 不冒泡成角色触摸
        //（"点 UI 不穿透"）。拖动过（dragSuppressClick）则吞掉这一次点击（见下）。
        void IPointerClickHandler.OnPointerClick(PointerEventData e)
        {
            if (canvasGo == null || touchAreaImg == null) return;
            var hit = e.pointerCurrentRaycast.gameObject;
            if (hit == null || hit.transform != touchAreaImg.transform) return;
            if (CanvasPointOf(e.position, e.pressEventCamera, out var lp))
                HandleTouchAreaClick(lp.x, lp.y);
        }

        // 屏幕坐标 → 画布坐标（720×1600 参考系）。点击/按下/拖动共用。
        bool CanvasPointOf(Vector2 screenPos, Camera pressEventCamera, out Vector2 lp)
        {
            lp = default;
            var rt = canvasGo != null ? canvasGo.transform as RectTransform : null;
            if (rt == null) return false;
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screenPos, pressEventCamera, out lp);
        }

        // TouchArea 点击的落点处理（OnPointerClick 命中后路径 + 冒烟 TouchAreaClickForTest
        // 共用）：拖动过则抑制**一次**点击的触摸反应（游戏 DragMainPic 口径：拖动不是点击），
        // 抑制标记在此消费、下一次点击恢复正常。
        void HandleTouchAreaClick(float uiX, float uiY)
        {
            if (dragSuppressClick) { dragSuppressClick = false; return; }
            TouchReactAt(uiX, uiY);
        }

        // ---- 手动拖动（2026-11-22 任务 B）：TouchArea 按下→移动→抬起与点击共存。
        // 按下记录起点（画布坐标 + transChar 当时的 localPosition）；累计位移超过
        // DragThresholdCanvas（10 画布像素）判定为拖动 → 抑制本次点击的触摸反应，
        // 并以「按起点 + 画布像素位移 ÷UiK」实时平移 + 游戏真值钳制（见 ApplyDrag）。
        // 既有触摸反应系统一行未改：TouchReactAt/PlayReact/连点照旧，只是拖过的点击
        // 在 HandleTouchAreaClick 处被吞。
        void IPointerDownHandler.OnPointerDown(PointerEventData e)
        {
            dragPressActive = false;
            if (canvasGo == null || touchAreaImg == null || !SpineLoaded || spineTrans == null) return;
            var hit = e.pointerCurrentRaycast.gameObject;
            if (hit == null || hit.transform != touchAreaImg.transform) return;   // 按 UI 上不受理
            if (!CanvasPointOf(e.position, e.pressEventCamera, out var lp)) return;
            activePointers[e.pointerId] = lp;   // 修5 pinch 簿记：登记该指（TouchArea 命中守卫不变）
            dragPressActive = true;
            dragPressCanvas = lp;
            dragSpineStart = spineTrans.localPosition;
            dragActive = false;
            dragSuppressClick = false;
        }

        void IDragHandler.OnDrag(PointerEventData e)
        {
            if (!CanvasPointOf(e.position, e.pressEventCamera, out var lp)) return;
            // 修5 pinch 簿记：登记过的指更新画布坐标（未登记 = 非 TouchArea 起手，不参与 pinch）
            if (activePointers.ContainsKey(e.pointerId)) activePointers[e.pointerId] = lp;
            // 修5：双指在场 → pinch 分支（优先于单指平移，pan 与 pinch 互斥 —— 进入 pinch 时
            // dragPressActive 已置 false，本手势的单指路径不再生效；两指距离比例驱动 SetZoom）
            if (activePointers.Count >= 2)
            {
                float d = FirstTwoPointerDistance();
                PinchStep(d, d);              // 进入时以当前距离为基线，其后同参只作 curDist 用
                return;
            }
            // 修5：pinch 结束（指数 2→1/0）后剩余单指不恢复平移 —— 口径：直到全部抬起再
            // 按下的新一次手势才开始平移（dragPressActive 已在进入 pinch 时关闭），简单明确。
            if (pinchActive) return;

            if (!dragPressActive || !SpineLoaded || spineTrans == null) return;
            var total = lp - dragPressCanvas;
            if (!dragActive)
            {
                if (total.magnitude <= DragThresholdCanvas) return;
                dragActive = true;
                dragSuppressClick = true;     // 本次按下的点击将被抑制（只吞一次）
            }
            ApplyDrag(dragSpineStart, total);
        }

        void IPointerUpHandler.OnPointerUp(PointerEventData e)
        {
            activePointers.Remove(e.pointerId);   // 修5 pinch 簿记：抬起移除（全部抬起后字典空）
            if (pinchActive && activePointers.Count < 2) EndPinch();   // 指数 2→1/0：结束 pinch
            dragPressActive = false;
        }

        // ---- 双指捏合缩放（2026-11-22 修5，播放器新增入口）：游戏 UI_ChaInfo 无捏合手势
        //（缩放只有 Zoom 滑条 + ± 钮，dump.cs TypeDefIndex 805），本入口为播放器侧新增；
        // 缩放常数与钳制对齐游戏真值 —— 走 SetZoom（SPINE_MIN/MAX_SIZE 0.5–2.5 钳制 +
        // ApplyZoom + 滑条同步），倍率 = 进入 pinch 时两指间距与当前距离之比。
        //
        // 状态机（簿记 = activePointers：pointerId → 画布坐标）：
        //   登记 OnPointerDown（仅 TouchArea 命中者，与单指口径同源）→ 更新 OnDrag →
        //   移除 OnPointerUp；≥2 指在场 → PinchStep 建基线（pinchStartDist=当前两指距离、
        //   pinchStartZoom=当时 zoomFactor）；指数 2→1/0（OnPointerUp 后 <2）→ EndPinch 清基线。
        //   pan 与 pinch 互斥：进入 pinch 即 dragPressActive=false，单指平移在本手势内不再
        //   生效；pinch 结束后剩余 1 指也不恢复平移（直到全部抬起再按下才开新手势）。
        //   换角色/换装/关页：ResetDragState 一并清空簿记与基线（旧手势不跨装载保留）。
        void PinchStep(float baselineDist, float curDist)
        {
            if (!pinchActive)
            {
                pinchActive = true;
                pinchStartDist = Mathf.Max(1e-3f, baselineDist);   // 防除零（异常输入 → 撞钳制边界）
                pinchStartZoom = zoomFactor;
                dragActive = false;          // pan 与 pinch 互斥：pinch 抢占本手势的单指平移
                dragPressActive = false;     // 单指路径闸门（OnDrag）就此关闭
                dragSuppressClick = true;    // 捏合不是点击：抑制本次手势落点的触摸反应（吞一次）
            }
            SetZoom(pinchStartZoom * curDist / pinchStartDist);
        }

        // pinch 收尾：只清基线。dragSuppressClick 不在此清 —— 由下一次 OnPointerDown 复位、
        // 或由 HandleTouchAreaClick 消费（捏合后的首次点击被吞，游戏「拖动不是点击」同口径）。
        void EndPinch()
        {
            pinchActive = false;
            pinchStartDist = 0f;
            pinchStartZoom = 1f;
        }

        // 簿记中前两指的间距（登记序枚举；>2 指属罕见场景，取任意两指即可；<2 指返回 0 →
        // PinchStep 的 1e-3 下限兜底）。调用方保证 ≥2 指在场。
        float FirstTwoPointerDistance()
        {
            Vector2 a = default, b = default;
            bool first = true;
            foreach (var kv in activePointers)
            {
                if (first) { a = kv.Value; first = false; }
                else { b = kv.Value; break; }
            }
            return first ? 0f : Vector2.Distance(a, b);
        }

        // 拖动核心（OnDrag 与 DragSpineForTest 共用）。坐标系事实（CgActors.cs 头注释）：
        // transChar.localPosition 直接就是游戏 UI 像素值（父节点 mActorParentTrans 带
        // UiK=1600/2688≈0.595 桥接缩放），所以指针位移（画布像素）÷UiK = localPosition
        // 增量（×2688/1600）。
        // 钳制口径（2026-11-22 实测校准，与任务书「直接钳 localPosition」的偏差与原因）：
        // DRAG_MIN/MAX 是 UI_ChaInfo 的真值边界，但游戏 ChaInfo 视图自带 SPINE_DEFAULT_SCALE
        // 缩放，其居中 localPosition 落在边界内；本页的装载基线无此保证（原样显示时代实测
        // cb10001 y≈-1596，骨架原点在脚部，已在 -870 之外；contain-fit 时代基线随 fit
        // 缩放前移，同样没有真值保证它落在界内）—— 若按绝对值钳 localPosition，基线一旦
        // 越界，首次拖动就会把立绘瞬移（跳变）。且 UI_ChaInfo 的 mDragPos 本就
        // 是独立累加字段（0x364），偏移语义有据。故把真值边界用作「相对装载基线的拖动偏移」
        // 包络：offset = localPos - dragBaseline ∈ [DRAG_MIN..DRAG_MAX]，落点 = 基线 + 偏移。
        // 横向与向上拖动的落点与绝对值钳制一致（基线在界内或边界足够远）；仅向下方向以
        // 基线为原点延伸 -870（冒烟 drag-clamp-y-min 按偏移断言，AGENTS.md 已记口径）。
        // 基线语义（2026-11-28 出画自检口径）：dragBaseline = PositionSpine 落位（含出画
        // 下移）后的骨架 localPosition。多数角色 = 153/UiK≈257（与游戏一致的默认摆位）；
        // pivot 居中的角色（10001/47359）被下移到头顶贴可视区顶，基线随之更低。相对包络
        // 下向下拖满 DragMinY=-870（=870×UiK≈518 画布 px）时立绘整体再下移 518 画布 px，
        // 足以进入页面下半部 —— 保持不改绝对钳（16217cc 时代已论证：绝对钳会让首次拖动
        // 瞬移，因基线无真值保证落在绝对界内）。
        void ApplyDrag(Vector3 startPos, Vector2 canvasDelta)
        {
            if (spineTrans == null) return;
            float gx = startPos.x + canvasDelta.x / CgActors.UiK;
            float gy = startPos.y + canvasDelta.y / CgActors.UiK;
            float ox = Mathf.Clamp(gx - dragBaseline.x, DragMinX, DragMaxX);
            float oy = Mathf.Clamp(gy - dragBaseline.y, DragMinY, DragMaxY);
            spineTrans.localPosition = new Vector3(dragBaseline.x + ox, dragBaseline.y + oy, startPos.z);
        }

        // 换角色 / 换装 / 关页时的拖动瞬态复位（按下起点/抑制标记不跨装载保留）
        void ResetDragState()
        {
            dragPressActive = false;
            dragActive = false;
            dragSuppressClick = false;
            activePointers.Clear();     // 修5：pinch 簿记同清（指针/基线不跨装载，见 PinchStep 注释）
            pinchActive = false;
            pinchStartDist = 0f;
            pinchStartZoom = 1f;
        }

        void BuildTopBar()
        {
            var bar = Panel("TopBar", viewerRootGo.transform, BarColor);
            var brt = (RectTransform)bar.transform;
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(1, 1);
            brt.pivot = new Vector2(0.5f, 1f);
            brt.sizeDelta = new Vector2(0, TopBarH);
            brt.anchoredPosition = Vector2.zero;

            var title = NewText("Title", bar.transform, font, 40, TextColor, TextAnchor.MiddleCenter);
            title.text = "角色鉴赏";
            title.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)title.transform,
                   new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                   new Vector2(300, 56), new Vector2(0, -14));

            var back = Panel("BtnBack", bar.transform, RowColor);
            var brt2 = (RectTransform)back.transform;
            brt2.anchorMin = new Vector2(0, 1); brt2.anchorMax = new Vector2(0, 1);
            brt2.pivot = new Vector2(0, 1f);
            brt2.sizeDelta = new Vector2(140, 68);
            brt2.anchoredPosition = new Vector2(16, -18);
            var bb = back.AddComponent<Button>();
            bb.targetGraphic = back.GetComponent<Image>();
            bb.onClick.AddListener(PressBack);
            var bt = NewText("Text", back.transform, font, 30, TextColor, TextAnchor.MiddleCenter);
            bt.text = "返回";
            Stretch((RectTransform)bt.transform);

            // 当前选中角色名：顶栏下方左侧（spine 区上方），未选中时空
            nameLabel = NewText("Name", viewerRootGo.transform, font, 34, TextColor, TextAnchor.MiddleLeft);
            Anchor((RectTransform)nameLabel.transform,
                   new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                   new Vector2(ViewW - 32, 52), new Vector2(16, -(TopBarH + 10)));
        }

        // 网格窗口（选人页）：全屏 ScrollRect 网格 + 筛选弹窗，实现整体在 CgCharaGridUi
        //（含 P1 分批缩略图装载）；点卡回调回本类 SelectChar 进鉴赏页，返回按钮走
        // PressBack（网格页 = OnCloseRequested 落点，与 Bootstrap Esc 同一路径）。
        void BuildGridWindow()
        {
            var gridGo = new GameObject("CgCharaGridUi");
            gridGo.transform.SetParent(transform, false);   // 组件挂在 viewer GO（画布的兄弟）
            grid = gridGo.AddComponent<CgCharaGridUi>();
            grid.Initialize(canvasGo.transform, data, font, OnGridCardClicked);
            grid.OnBackClicked = PressBack;
            grid.OnSpineCardClicked = OnGridSpineCardClicked;
        }

        // 网格卡片点击 → 进鉴赏页（SelectChar 内部按 id 找全量列表下标，与筛选无关）
        void OnGridCardClicked(int charId) => SelectChar(charId);

        // 分类条目点击（2026-11-26）：双人条目走合并骨装载，其余与单人同一路径
        //（敌人/NPC/换装的 cb 号在 CgActors 里就是 charID=cb，ResolveCb 恒等）。
        void OnGridSpineCardClicked(int cb, string category)
        {
            if (category != CgCharaGridUi.CategoryTwins) return;   // 非双人：SelectChar 已处理
            SelectTwins(cb);
        }

        void BuildSpineArea()
        {
            // 未选中提示（spine 区中心）：选中后隐藏；本区不放任何挡 spine 的 Graphic
            hintLabel = NewText("Hint", viewerRootGo.transform, font, 30, HintColor, TextAnchor.MiddleCenter);
            hintLabel.text = "点按立绘会有反应";
            Anchor((RectTransform)hintLabel.transform,
                   new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(ViewW, 80), SpineCenter);
        }

        // 右缘竖排钮组（游戏 UI_ChaInfo/GrpView 序列化真值 1242×2688，探针取证见
        // PlateColor 注释）：BtnR1/R2/R3 200×120 anchor=右缘、pivot=中心、中心统一距右缘
        // 131px（y=450/270/90），底板 UIbtn_007×透明、Icon=UIbtn_056 衣架 110×80×1.3
        //（中心 (0,6)，可用白 / 缺变体白×0.235）+ 数字 Text 28×72（白 48 号、中心 (40,36)，
        // 亮暗随 Icon）+ 锁 UIicon_027 86×102×0.8（缺变体白显）；BtnCloth 140×140×1.2 其下
        // y=-90，Icon=UIbtn_057 110×110 恒白。2026-11-22 修1：×0.5797/×0.5952 换算到
        // 720×1600 画布 —— 4 钮 pivot=(0.5,0.5)、ap=(-76, y)、衣架 y=268/161/54、束身衣
        // y=-54；Icon/数字/锁按真值定矩形（衣架 83×60 @ (0,3.5)、数字 16×42 @ (23,21)、
        // 锁 40×47、束身衣 Icon 64×64 @ (6,3.5)），不再 Stretch 铺满按钮（旧码
        // pivot=(1,0.5)+W/2 使衣架/束身衣距右缘差 35px，已废）。
        void BuildSideControls()
        {
            for (int i = 0; i < 3; i++)
            {
                var go = SlicedButton($"BtnHanger{i + 1}", viewerRootGo.transform,
                                      new Vector2(HangerW, HangerH));
                var rt = (RectTransform)go.transform;
                Anchor(rt, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                       new Vector2(HangerW, HangerH),
                       new Vector2(-SideCenterX, HangerY0 - i * HangerGap));
                int cloth = i;
                var btn = go.GetComponent<Button>();
                btn.onClick.AddListener(() => PressHanger(cloth));
                hangerButtons[i] = btn;
                // 游戏 Icon 中心锚 (0,6)、110×80×1.3 → ×0.5797/×0.5952 ≈ 83×60 @ (0,3.5)
                var icon = UiIcon("Icon", go.transform, "gallery/ui/hanger.png",
                                  new Vector2(HangerIconW, HangerIconH));
                Anchor((RectTransform)icon.transform,
                       new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       new Vector2(HangerIconW, HangerIconH), new Vector2(0f, 3.5f));
                icon.preserveAspect = true;
                icon.color = HangerIdleColor;          // 状态由 SyncViewerControls 管理
                hangerIconImgs[i] = icon;
                var num = NewText("Num", go.transform, LoadHeavyFont(), 28, Color.white, TextAnchor.MiddleCenter);
                num.text = (i + 1).ToString();
                // 游戏真值 Text 28×72 @ (40,36)/1242 空间 → ×0.5797/×0.5952 ≈ 16×42 @ (23,21)
                Anchor((RectTransform)num.transform,
                       new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       new Vector2(HangerNumW, HangerNumH), new Vector2(23, 21));
                hangerNumTexts[i] = num;
                // 游戏 Lock 86×102×0.8、中心 (0,0) → ×0.5797 ≈ 40×47
                var lockImg = UiIcon("Lock", go.transform, "gallery/ui/lock_icon.png",
                                     new Vector2(HangerLockW, HangerLockH));
                hangerLockImgs[i] = lockImg;
                lockImg.gameObject.SetActive(false);   // 显隐由 SyncViewerControls 管理
            }
            // 束身衣（暴露度档位循环，游戏 BtnCloth：底板透明、Icon=UIbtn_057 恒白）
            var cgo = SlicedButton("BtnCloth", viewerRootGo.transform, new Vector2(ClothW, ClothH));
            var crt = (RectTransform)cgo.transform;
            Anchor(crt, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(ClothW, ClothH),
                   new Vector2(-SideCenterX, ClothY));
            clothButton = cgo.GetComponent<Button>();
            clothButton.onClick.AddListener(PressClothBtn);
            // 游戏 Icon 中心 (10,6)、110×110 → ×0.5797/×0.5952 ≈ 64×64 @ (6,3.5)
            var cicon = UiIcon("Icon", cgo.transform, "gallery/ui/cloth_icon.png",
                               new Vector2(ClothIconW, ClothIconH));
            Anchor((RectTransform)cicon.transform,
                   new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(ClothIconW, ClothIconH), new Vector2(6f, 3.5f));
            cicon.preserveAspect = true;
            cicon.color = Color.white;                 // 真值 (1,1,1,1)，不随档位变
            // 游戏 BtnCloth 序列化真值只有 Icon、无数字 Text 子节点（chara_ui_dump.txt 取证）
            // → 本页不放档位数字（2026-11-23：旧 Lv Text 已删）。
        }

        // 底部缩放条（游戏 Zoom 组序列化真值，探针取证见 PlateColor 注释）：Zoom 组
        // anchor=底中、pivot=中心、距底 360px（×0.5952=214 → 画布 y=-586，旧 -740 偏低已废）；
        // Slider 600×60（×0.5797 ≈ 348×35）、Background=全宽高 10 细条（≈6px）
        // ×(0,0,0,0.196)、Fill=高 8 细条 ×(0.18,0.729,0.973,1)=#2EB9F8、Handle=sizeDelta
        // (60,0) 宽 60 圆钮（≈35×35，高随 Handle Slide Area 撑满）=UIbak_026×白；
        // Fill Area 左右 inset 8、Handle Slide Area 无 inset。ZoomOut x=-400 / ZoomIn
        // x=+400 108×108×1.2，底板 UIbtn_007×透明、Icon=UIbtn_026a/026 76×74×1.2 白
        //（≈53×51，中心锚）。细条一律 Image.Type.Simple 整图拉伸 —— UIbak_001=
        // dlg_rarebg 的 9-slice border 8 高于条高，Sliced 会出 artifact（真值出处 B：
        // gallery/ui PNG 像素实测）；UIbak_001 对账见 export_gallery_ui.py DIALOG_TARGETS。
        void BuildZoomBar()
        {
            var sgo = new GameObject("ZoomSlider", typeof(RectTransform), typeof(UnityEngine.UI.Slider));
            sgo.transform.SetParent(viewerRootGo.transform, false);
            var srt = (RectTransform)sgo.transform;
            AnchorBottomCenter(srt, new Vector2(SliderW, SliderH), new Vector2(0f, ZoomY));
            zoomSlider = sgo.GetComponent<UnityEngine.UI.Slider>();
            zoomSlider.minValue = SpineMinSize;
            zoomSlider.maxValue = SpineMaxSize;
            zoomSlider.value = 1f;                 // 默认 1 = 原样（listener 尚未挂，无回环）
            // Background：全宽高 6 细条（真值 anchor (0,0.5)-(1,0.5)、sizeDelta (0,10)×0.5797）
            var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(sgo.transform, false);
            Anchor((RectTransform)bg.transform,
                   new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(0f, SliderTrackH), Vector2.zero);
            var bgImg = bg.GetComponent<Image>();
            var trackSp = LoadedSprite("dlg_rarebg");
            if (trackSp != null) { bgImg.sprite = trackSp; bgImg.type = Image.Type.Simple; }
            bgImg.color = SliderBgColor;           // 真值：黑 ×0.196
            bgImg.raycastTarget = false;
            // Fill Area：左右 inset 8、高 8 细带（Fill 撑满）；Simple 见函数前注释
            var fa = new GameObject("Fill Area", typeof(RectTransform));
            fa.transform.SetParent(sgo.transform, false);
            var fart = (RectTransform)fa.transform;
            fart.anchorMin = new Vector2(0f, 0.5f); fart.anchorMax = new Vector2(1f, 0.5f);
            fart.offsetMin = new Vector2(8, -SliderFillH / 2f); fart.offsetMax = new Vector2(-8, SliderFillH / 2f);
            var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(fa.transform, false);
            Stretch((RectTransform)fill.transform);
            var fillImg = fill.GetComponent<Image>();
            if (trackSp != null) { fillImg.sprite = trackSp; fillImg.type = Image.Type.Simple; }
            fillImg.color = SliderFillColor;       // 真值：#2EB9F8 亮蓝
            fillImg.raycastTarget = false;
            var hsa = new GameObject("Handle Slide Area", typeof(RectTransform));
            hsa.transform.SetParent(sgo.transform, false);
            var hrt = (RectTransform)hsa.transform;
            hrt.anchorMin = Vector2.zero; hrt.anchorMax = Vector2.one;
            hrt.offsetMin = Vector2.zero; hrt.offsetMax = Vector2.zero;   // 真值：全宽无 inset
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(hsa.transform, false);
            var hdrt = (RectTransform)handle.transform;
            // 真值 sizeDelta (60,0)：宽 35、y 向随 HSA 撑满（=SliderH 35）→ 视觉 35×35 白圆
            hdrt.sizeDelta = new Vector2(SliderHandleSize, 0f);
            hdrt.anchorMin = new Vector2(0f, 0f); hdrt.anchorMax = new Vector2(0f, 1f);
            var hImg = handle.GetComponent<Image>();
            var hTex = LoadTex("gallery/ui/slider_handle.png");
            if (hTex != null)
                hImg.sprite = Sprite.Create(hTex, new Rect(0, 0, hTex.width, hTex.height),
                                            new Vector2(0.5f, 0.5f));
            hImg.color = Color.white;              // 真值 Handle ×白
            hImg.raycastTarget = true;
            zoomSlider.targetGraphic = hImg;
            zoomSlider.handleRect = hdrt;
            zoomSlider.fillRect = (RectTransform)fill.transform;
            zoomSlider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
            zoomSlider.onValueChanged.AddListener(OnZoomSliderChanged);

            foreach (var (name, dir, rel) in new[]
                     { ("BtnZoomOut", -1f, "gallery/ui/zoom_out.png"),
                       ("BtnZoomIn", 1f, "gallery/ui/zoom_in.png") })
            {
                var go = SlicedButton(name, viewerRootGo.transform, new Vector2(ZoomBtnSize, ZoomBtnSize));
                AnchorBottomCenter((RectTransform)go.transform,
                                   new Vector2(ZoomBtnSize, ZoomBtnSize),
                                   new Vector2(dir * ZoomBtnX, ZoomY));
                var zbtn = go.GetComponent<Button>();
                if (dir < 0) zbtn.onClick.AddListener(PressZoomMinus);
                else zbtn.onClick.AddListener(PressZoomPlus);   // 方法组→UnityAction 隐式转换（三元不行）
                // 游戏 Icon 76×74×1.2 → ×0.5797 ≈ 53×51，中心锚，不再 Stretch 铺满钮
                var icon = UiIcon("Icon", go.transform, rel, new Vector2(ZoomIconW, ZoomIconH));
                Anchor((RectTransform)icon.transform,
                       new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       new Vector2(ZoomIconW, ZoomIconH), Vector2.zero);
                icon.preserveAspect = true;
                icon.color = Color.white;      // 真值 Icon ×白（底板透明，只显示 Icon）
                icon.raycastTarget = false;
            }
        }

        // ================================================================ 显隐与双状态机
        // Open → 网格页（spine 必须已释放）→ 点卡 → 鉴赏页（ShowChar 装载）→
        // 鉴赏页返回 → 回网格页（ReleaseSpine 后再进别的角色不泄漏）→
        // 网格页返回 → OnCloseRequested（Bootstrap：Close + 回首页）。
        public void Open()
        {
            if (IsHeadless || canvasGo == null || Visible) return;   // 已打开 = no-op（背景色别二次覆盖）
            /* 【2026-11-15】Open 主体（SaveBg/SetActive/布局重建）本身轻，但与 ShowChar 的
             * actors.Load 同属「任何 0.3s 以上加载」口径，一并纳入通用 scope 覆盖层。
             * 二修：运行时的分帧交给 BeginLoad（见字段注释）；edit-mode/无 Loading 同步直通。 */
            BeginLoad(ScopeLoading(), OpenWork());
        }

        // Open 的步骤迭代器：首段同步置好状态，沉降帧让 Update 推进 TickScope / 让 Show 上屏。
        IEnumerator OpenWork()
        {
            SaveBg();
            canvasGo.SetActive(true);
            ShowGridPage();                  // 打开总是从网格页进（重开不回上次的鉴赏页）
            SyncSelectionUi();
            for (int i = 0; i < SettleFrames; i++)
            {
                LastLoadFrameYields++;
                yield return null;
            }
            Debug.Log("[TKFM] [chara] open");
        }

        public void Close()
        {
            if (IsHeadless || canvasGo == null || !Visible) return;   // 已关闭 = no-op（背景色别重复还原）
            // 分帧加载协程未跑完就被返回键关闭：Stop 掉并收掉悬挂 scope
            //（StopCoroutine 不跑迭代器 finally，必须显式 EndLoadScope 兜底）
            CancelLoadRoutine();
            canvasGo.SetActive(false);
            grid?.Hide();
            ReleaseSpine();
            RestoreBg();
            Debug.Log("[TKFM] [chara] close");
        }

        // 返回按钮的统一落点（鉴赏页返回 Button / 网格页返回 Button / Bootstrap Esc / 冒烟共用）：
        //   筛选弹窗开着 → 只关弹窗（CgGallery.Update 的 Esc 口径）；
        //   鉴赏页 → 回网格页（spine 释放）；
        //   网格页 → 注入 OnCloseRequested（Bootstrap：Close + Home.Show），null 时只 Close。
        public void PressBack()
        {
            if (grid != null && grid.IsFilterPopupOpen) { grid.CloseFilterPopup(); return; }
            if (InViewerState) { BackToGrid(); return; }
            Debug.Log("[TKFM] [chara] back");
            if (OnCloseRequested != null) OnCloseRequested();
            else Close();
        }

        // ---- 页面切换（同画布两根节点的显隐；spine 只在鉴赏页存活）
        void ShowGridPage()
        {
            if (viewerRootGo != null) viewerRootGo.SetActive(false);
            grid?.Show();
        }

        void ShowViewerPage()
        {
            if (grid != null) grid.Hide();
            if (viewerRootGo != null) viewerRootGo.SetActive(true);
        }

        // 鉴赏页 → 网格页：先停掉在途装载协程（StopCoroutine 不跑迭代器 finally，显式
        // 收尾防悬挂 scope），再释放 spine —— 以「回网格后再进别的角色不泄漏」为准；
        // 背景色保持深色（画布仍可见），Close 时才还原。
        void BackToGrid()
        {
            Debug.Log("[TKFM] [chara] back-to-grid");
            CancelLoadRoutine();
            ReleaseSpine(keepSelection: true);   // 选中记录保留 → 网格卡选中态/复进同角色可用
            ShowGridPage();
            SyncSelectionUi();
        }

        void CancelLoadRoutine()
        {
            if (loadRoutine != null) { StopCoroutine(loadRoutine); loadRoutine = null; }
            EndLoadScope();
        }

        // 背景色：Open 记旧值换深色、Close 还原（bgCamera 本来就是 SolidColor 清屏，
        // 空场时清的是透明色 → 编辑器/真机上露窗口灰底，viewer 打开期间压成深色）。
        void SaveBg()
        {
            bgSaved = false;
            var cam = stage != null ? stage.bgCamera : null;
            if (cam == null) return;
            if (!ColorUtility.TryParseHtmlString(BgCameraBackColor, out var c)) return;
            prevBgColor = cam.backgroundColor;
            cam.backgroundColor = c;
            bgSaved = true;
        }

        void RestoreBg()
        {
            if (!bgSaved) return;
            var cam = stage != null ? stage.bgCamera : null;
            if (cam != null) cam.backgroundColor = prevBgColor;
            bgSaved = false;
        }

        // ================================================================ 选择与装载
        public void SelectIndex(int i)
        {
            if (IsHeadless || i < 0 || i >= chars.Count) return;
            if (SelectedIndex == i && SpineLoaded) return;   // 重复点击同一行 = no-op
            ShowChar(chars[i].id, i);
        }

        public void SelectChar(int id)
        {
            int i = chars.FindIndex(c => c.id == id);
            if (i < 0) { Debug.Log($"[TKFM] [chara] 列表没有 id={id}，忽略"); return; }
            SelectIndex(i);
        }

        /* ---- 双人模式条目（2026-11-26 分类页）
         * cb12001/13001/12014/12017/12020 = 合并 spine：一个 prefab 内 model_<左>+model_<右>
         * 两组骨，真值 GTwinsSpineCharObj 带 charSkeletonAni_L（副骨）。装载走既有
         * actors.Load(cb) —— cb 号即 charID，CgActors 会把副骨填到 SAnimAlt 并同步起播
         * AVG_Idle。鉴赏页的衣架/暴露度/触摸仍只作用于主骨（副骨不参与分区：合并 prefab 的
         * Touch_NN 挂在 Touch 节点下，天然覆盖整体）。 */
        public void SelectTwins(int cb)
        {
            if (IsHeadless) return;
            if (SelectedId == cb && SpineLoaded && IsTwinsMode) return;   // 重复点 = no-op
            ShowChar(cb, -1);
        }

        /// <summary>当前装载的是双人合并骨架（CgActors.SAnimAlt 在位）。</summary>
        public bool IsTwinsMode => actor != null && actor.SAnimAlt != null;
        /// <summary>副骨当前动画名（冒烟断言副骨与主骨同起播 AVG_Idle；非双人 = ""）。</summary>
        public string actorAltAnimationName =>
            actor?.SAnimAlt?.state?.GetCurrent(0)?.Animation?.Name ?? "";
        /// <summary>双人条目副骨节点（诊断用；非双人 = null）。</summary>
        public GameObject SpineAltRoot => actor?.SAnimAlt != null ? actor.SAnimAlt.gameObject : null;
        /// <summary>冒烟/截图用：鉴赏页 → 网格页（BackToGrid 的公开直通，语义同返回键）。</summary>
        public void BackToGridForTest() => BackToGrid();
        /// <summary>双人条目的成员（gallery.json spines[].twinsMembers；非双人为空）。</summary>
        public int[] SelectedTwinsMembers
        {
            get
            {
                var g = grid;
                return g != null && SelectedId > 0 ? g.TwinsMembersOf(SelectedId) : new int[0];
            }
        }

        /* ---- 副骨修复（2026-11-28）的冒烟只读钩子（只加成员，不改任何既有函数）----
         * 数据源 = CgActors 的同款只读探针（AltEmoHiddenStats/AltCensorResidueCount），
         * 消费方 = CgCharaViewerSmoke §21e 的 cat-twins-alt-emo-hidden / cat-twins-alt-no-mosaic。
         * 鉴赏页恒单 actor（list[0]），op 同款下标 10（InRange 的 -10 归一）。 */
        /// <summary>副骨非默认表情/腮红/extra 槽中已隐藏（A==0）的个数（cat-twins-alt-emo-hidden；
        /// 修复后应等于 SpineAltEmoSlotCount；非双人 / 未装载 = 0）。</summary>
        public int SpineAltEmoHiddenCount => (actors?.AltEmoHiddenStats(10) ?? (0, 0)).hidden;
        /// <summary>副骨非默认表情/腮红/extra 槽总数（与 SpineAltEmoHiddenCount 配对断言；
        /// 非双人 = 0，cb12001 副骨有眉毛槽 → 断言 &gt;0 防空转）。</summary>
        public int SpineAltEmoSlotCount => (actors?.AltEmoHiddenStats(10) ?? (0, 0)).total;
        /// <summary>副骨残留 censor/mosaic 覆盖数（cat-twins-alt-no-mosaic；修复后应为 0，
        /// 非双人 / 未装载 = 0）。</summary>
        public int SpineAltCensorResidueCount => actors?.AltCensorResidueCount(10) ?? 0;

        void ShowChar(int id, int index)
        {
            /* 【2026-11-15】长加载窗口（最典型的「0.3s 以上加载」）：actors.Load 会同步反序列化
             * cb prefab / 2048² 贴图，换角色 = ReleaseAll + 再 Load，单次可达 0.5~2s。
             * 二修：运行时由 BeginLoad 起分帧协程，把「重活段」与「沉降帧」分开，让
             * CgLoadingUi.Update() 有机会推进 TickScope 跨 0.3s → Show → 帧尾上屏（见字段注释）。
             * edit-mode 冒烟（CgCharaViewerSmoke 直接调用 SelectIndex/ShowChar）：同步泵，
             * 全部装配与选中装载行为一字不变，Begin/End 仍成对登记。 */
            BeginLoad(ScopeLoading(), ShowCharWork(id, index));
        }

        // 装载步骤迭代器：首段是同步阻塞的重活（Load + 定位 + 状态一次置好），
        // 之后的沉降帧 yield return null = 运行时分帧点 / 同步直通时被忽略。
        IEnumerator ShowCharWork(int id, int index)
        {
            ShowViewerPage();               // 先切到鉴赏页（网格隐藏；失败路径再切回）
            if (actors == null)
            {
                if (stage == null || stage.UiRoot == null)
                {
                    Debug.LogWarning("[TKFM] [chara] stage/UiRoot 不可用，无法装载 spine");
                    BackToGrid();           // 早退：ScopedSteps 的 finally 仍会 EndScope
                    yield break;
                }
                actors = new CgActors(stage, stage.UiRoot) { LogFn = s => Debug.Log("[TKFM] [chara] " + s) };
            }
            // 换角色 = 全部复位（2026-11-22 修3：换装/暴露度/缩放状态不跨角色保留）：
            // cloth 恒回 0（装载固定走默认变体 cb<id>_0）、zoom=1；diff 在装载后取该骨架
            // 1..3 的首档（2026-11-23：无 0 档，见 DiffStates），平移/缩放由 PositionSpine
            // 按新角色重钉原点（固定比例不变）。同角色换装的 diff 回放仍在
            // ChangeClothWork（CheckDiffCloth 口径），不受此复位影响。
            ResetDragState();
            currentCloth = 0;
            zoomFactor = 1f;
            currentDiff = 0;                        // 占位，装载后按 DiffStates 首档重置
            actors.Load(new[] { new[] { id, currentCloth } });   // 重活 ①：内部先 ReleaseAll，再反序列化 cb prefab / 2048² 贴图（同步阻塞帧）
            actor = actors.list.Count > 0 ? actors.list[0] : null;
            if (actor == null || actor.Root == null)
            {
                Debug.LogWarning($"[TKFM] [chara] 角色 {id} 装载失败");
                SpineLoaded = false;
                SpineAnimationName = "";
                spineTrans = null;
                BackToGrid();               // 装载失败回网格页（不留无 spine 的空鉴赏页）
                yield break;                // 早退：同上，finally 收尾
            }

            // 重活 ① 之后立刻插帧边界：这个阻塞帧的墙钟耗时体现在「下一帧」的
            // unscaledDeltaTime 上 → 那一帧 CgLoadingUi.Update() 的 TickScope 一次跨过 0.3s
            // → Show() → 帧尾上屏。后续定位/沉降帧于是跑在「loading 已可见」的帧里，
            // 而不是同帧 Show+Hide（这才是旧单帧块 loading 根本不显示的根因）。
            LastLoadFrameYields++;
            yield return null;

            actor.Root.SetActive(true);   // 重活 ②（较轻）：定位 / mesh 生成
            // 【2026-11-28】OnEnable 会把 SkeletonRendererCustomMaterials 序列化覆盖灌回
            // （D24 二次修机制，主/副骨各自的 SRComponent 都会），装载期清理压不住渲染器级
            // 的 M_CG_Mosaic override → 与 CG 页 Show()/op2 同口径，激活后主/副骨一起重跑。
            actors.ReapplyCensorStripAll(actor);
            spineTrans = actor.transChar;
            PumpOneFrame(actor);          // 编辑态没有 PlayerLoop：手动泵一帧生成 mesh（见头注释）
            // 暴露度初始档（2026-11-23：无 0 档）= 该骨架 1..3 中实际存在的首档（恒 Lv1 起步、
            // 缺 Lv1 的骨架顺延）。SetCharSkin 必须在 PositionSpine 之前：bounds 按最终皮肤量取
            var diffStates = DiffStates();
            currentDiff = diffStates.Count > 0 ? diffStates[0] : 0;
            if (currentDiff > 0) actors.SetCharSkin(10, currentDiff);   // 内部已重跑 censor 清理 B2
            PositionSpine(actor);         // 固定比例：localScale=SpineUnitFix×zoom；原点钉 SpineOriginY + 出画自检（仅头顶超可视区才下移，2026-11-28）
            ApplyZoom();                  // 复写 localScale=baseScale×zoomFactor（zoom=1）+ 滑条同步
            SelectedId = id;
            SelectedIndex = index;
            SpineLoaded = true;
            SpineAnimationName = actor.SAnim != null && actor.SAnim.state != null
                ? (actor.SAnim.state.GetCurrent(0)?.Animation?.Name ?? "") : "";
            ResetTouchState();            // 换角色：连点窗口/反应状态/分区全部重来
            RebuildTouchZones();          // 收集 prefab 真值 Touch_NN 多边形（定位后坐标随 transChar）
            SyncViewerControls();         // 衣架可用性/高亮、束身衣档位、缩放滑条
            SyncSelectionUi();

            // 沉降帧：保证 Show 之后 ≥2 次帧尾渲染才轮到 finally 的 EndScope→Hide。
            for (int i = 0; i < SettleFrames; i++)
            {
                LastLoadFrameYields++;
                yield return null;
            }
        }

        // 与 CgHeadlessSession.Frame 的 page.SAnim 泵法同款：Update 推进状态、LateUpdate 生成
        // mesh。编辑态必须手动泵；Play 模式下 SkeletonAnimation 自更新，这里再泵一次
        // 只是让首帧 mesh 立即可用（bounds 计算），无副作用。
        static void PumpOneFrame(CgActor a)
        {
            if (a?.SAnim == null) return;
            if (!a.SAnim.valid) a.SAnim.Initialize(true);
            a.SAnim.Update(1f / 60f);
            a.SAnim.LateUpdate();
            PumpAlt(a, 1f / 60f);         // 双人副骨同泵（edit-mode 没人喂它就不生成 mesh）
        }

        /// <summary>双人副骨的一帧推进（PumpOneFrame / PumpTouchFrame 共用）。非双人 = no-op；
        /// 副骨不泵的话 edit-mode 下 mesh/bounds 永远不生成（Play 模式 SkeletonAnimation
        /// 自更新，不受此影响）。dt 与主骨同一口径。</summary>
        static void PumpAlt(CgActor a, float dt)
        {
            var sa = a?.SAnimAlt;
            if (sa == null) return;
            if (!sa.valid) sa.Initialize(true);
            sa.Update(dt);
            sa.LateUpdate();
        }

        // 默认摆位（2026-11-25 固定比例；替代 2026-11-22 的 contain-fit）：
        // 游戏 UI_ChaInfo 真值（反汇编取证）：
        //   · OnLoadComplete @0x21EDC68 把 SPINE_DEFAULT_SCALE 写成 (1,1,1)（无 fit）；
        //   · ShowSpine 状态机 @0x21EE908 读 this+0x50..0x58 原样当 showScale；
        //   · GSpineMgr.CreateSpineChar @0x2865A68 直接 transChar.localScale = showScale；
        //   · 摆位只写 showPos（骨架原点，脚部中心），不按每个角色的 bounds 撑满屏幕。
        // 因此这里 baseScale 恒 = SpineUnitFix（只补播放器与游戏 Spine 运行时的单位差），
        // localScale = baseScale×zoomFactor；摆位 = 骨架原点按 showPos 落到 (0,SpineOriginY)。
        // 【2026-11-28 出画自检】pivot 靠中的角色（10001/47359）原点摆位下头顶出顶栏、
        // 且下移包络拉不回下半页 —— 仅对这类角色做最小下移（见 SpineViewTopY 注释）；
        // 替代被否决的"统一脚线钉位"（会挪走所有本来摆对的角色）。不能用 bounds 居中/
        // 归一化：乌鲁塔（cb10018 内部 0.93）与艾可（cb10009 内部 1.0）的原生大小差是
        // 游戏真值，抹平即失真。
        void PositionSpine(CgActor a)
        {
            if (a?.transChar == null) return;
            var b = UnionBounds(a.Root);
            baseScale = SpineUnitFix;
            float s = baseScale * zoomFactor;
            a.transChar.localScale = new Vector3(s, s, 1f);
            // 摆位：游戏 showPos 只写骨架原点 —— 原点 (0,SpineOriginY)，不按 bounds 居中、
            // 也不把脚底拉齐（各 prefab pivot 不同是 prefab 真值）。
            // 世界坐标直写（父链 mActorParentTrans 带 UiK=1600/2688 桥接，见 CgActors ctor）。
            var wp = a.transChar.position;
            a.transChar.position = new Vector3(0f, SpineOriginY, wp.z);
            // 出画自检：仅当 bounds 顶超出可视区顶（顶栏下沿）才向下平移刚好收进；
            // 未超出的角色一个都不动（10018 等与游戏对齐的默认摆位完整保留）。
            var sbFit = UnionBounds(a.Root);
            float clampDy = 0f;
            if (sbFit.HasValue && sbFit.Value.max.y > SpineViewTopY)
            {
                clampDy = sbFit.Value.max.y - SpineViewTopY;
                a.transChar.position = new Vector3(0f, SpineOriginY - clampDy, wp.z);
            }
            dragBaseline = a.transChar.localPosition;   // 拖动钳制的基线（见 ApplyDrag 注释）
            var sb2 = UnionBounds(a.Root);
            float finW = sb2.HasValue ? sb2.Value.size.x : 0f, finH = sb2.HasValue ? sb2.Value.size.y : 0f;
            Debug.Log($"[TKFM] [chara] place {a.assetName} raw={(b.HasValue ? b.Value.size.x : 0f):F0}×{(b.HasValue ? b.Value.size.y : 0f):F0} fix={baseScale:F3} zoom={zoomFactor:F2} final={finW:F0}×{finH:F0} originY={SpineOriginY:F0} clampDY={clampDy:F0} top={(sb2.HasValue ? sb2.Value.max.y : 0f):F0} scale={a.transChar.localScale.x:F2} baseline=({dragBaseline.x:F0},{dragBaseline.y:F0})");
        }

        static Bounds? UnionBounds(GameObject root)
        {
            if (root == null) return null;
            Bounds acc = default;
            bool has = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                var b = r.bounds;
                if (b.size.x <= 0f && b.size.y <= 0f) continue;   // 空 mesh（未生成）跳过
                if (!has) { acc = b; has = true; }
                else acc.Encapsulate(b);
            }
            return has ? acc : (Bounds?)null;
        }

        void ReleaseSpine(bool keepSelection = false)
        {
            actors?.ReleaseAll();      // 销毁实例（bundle 留在 SharedBundles，见头注释）
            actor = null;
            spineTrans = null;
            SpineLoaded = false;
            SpineAnimationName = "";
            if (!keepSelection)
            {
                SelectedId = -1;
                SelectedIndex = -1;
            }
            ResetTouchState();
            ResetDragState();
            SyncViewerControls();      // 未装载：衣架全部置灰加锁、束身衣/滑条回到空态
            SyncSelectionUi();
        }

        // 换角色 / 关页时的触摸状态复位（连点窗口、在播反应、临时表情、分区缓存）
        void ResetTouchState()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            reactActive = false;
            reactEntry = null;
            reactEmo = 0;
            lastReactAnimation = "";
            lastReactZone = -1;
            lastVoiceRel = "";
            touchHitCount = 0;
            touchHitWindowStart = 0;
        }

        void SyncSelectionUi()
        {
            grid?.SetSelectedId(SelectedId);      // 网格卡选中态（最近返回/选中的卡）
            if (nameLabel != null)
                nameLabel.text = SelectedId > 0 && SelectedIndex >= 0 && SelectedIndex < chars.Count
                    ? chars[SelectedIndex].name
                    : TwinsLabelOrEmpty(SelectedId);
            if (hintLabel != null) hintLabel.gameObject.SetActive(SelectedId < 0);
        }

        // 双人条目的显示名（不在 chars[] 里，取网格分类条目的全名：
        // "剪裁之红　安丝蒂 & 缝纫之蓝　安丝娜"）。非双人且不在列表内 = 空串。
        string TwinsLabelOrEmpty(int id)
        {
            if (id <= 0) return "";
            var g = grid;
            if (g == null) return "";
            var members = g.TwinsMembersOf(id);
            return members.Length >= 2 ? g.NameOfSpine(id) : "";
        }

        // ================================================================ 换装 / 暴露度 / 缩放
        // 真值 = dump.cs UI_ChaInfo（TypeDefIndex 805）：BtnR1/R2/R3 三衣架（MAX_CLOTH=3）、
        // BtnCloth 束身衣循环皮肤、SPINE_MIN/MAX_SIZE 与 SPINE_SCALE_OFFSET、DRAG_MIN/MAX。
        // 换装语义对齐游戏 CheckDiffCloth：重跑 ShowChar 等价流程（重建触摸分区、回放当前
        // diff、保持 zoom、平移复位居中）。

        /// <summary>衣架按钮入口（BtnHanger1/2/3 → cloth=0/1/2）。缺变体 / 未装载 / 同款 =
        /// no-op（按钮已 interactable=false，这里再守一层供冒烟直调）。</summary>
        public void PressHanger(int cloth)
        {
            if (IsHeadless || !SpineLoaded || cloth < 0 || cloth > 2) return;
            if (cloth == currentCloth) return;
            if (!hangerAvail[cloth] || !actors.HasClothPrefab(SelectedId, cloth)) return;   // 缺变体不可点
            BeginLoad(ScopeLoading(), ChangeClothWork(cloth));
        }

        // 换 cloth 重跑 ShowChar 等价流程（对齐游戏 CheckDiffCloth）：重装同一角色新变体
        //（CgActors.Load 内部 ReleaseAll 销毁旧实例；3 个 cloth 预制体同 bundle，走
        // SharedBundles 进程缓存零额外 IO，只多一次 prefab 实例化）→ 居中定位 → 重建触摸
        // 分区 → 回放当前 diff（新骨架缺该档则回 0）→ 保持 zoom、平移复位为居中。
        IEnumerator ChangeClothWork(int cloth)
        {
            int id = SelectedId;           // SelectedIndex 不变（同角色换装）
            ResetDragState();
            actors.Load(new[] { new[] { id, cloth } });   // 重活：反序列化新变体 prefab / 贴图
            actor = actors.list.Count > 0 ? actors.list[0] : null;
            if (actor == null || actor.Root == null)
            {
                // 理论上到不了（按钮已按可用性置灰 + PressHanger 双守）；保守回网格
                Debug.LogWarning($"[TKFM] [chara] 换装失败：{id} cloth={cloth}");
                SpineLoaded = false;
                SpineAnimationName = "";
                spineTrans = null;
                BackToGrid();
                yield break;
            }
            LastLoadFrameYields++;
            yield return null;

            actor.Root.SetActive(true);
            actors.ReapplyCensorStripAll(actor);   // 同 ShowCharWork：OnEnable 灌回兜底（主/副骨）
            spineTrans = actor.transChar;
            PumpOneFrame(actor);
            currentCloth = cloth;
            SpineLoaded = true;
            SpineAnimationName = actor.SAnim != null && actor.SAnim.state != null
                ? (actor.SAnim.state.GetCurrent(0)?.Animation?.Name ?? "") : "";
            ResetTouchState();                    // 新骨架：连点窗口/反应状态/分区全部重来
            RebuildTouchZones();
            // 回放当前 diff（CheckDiffCloth 口径）：新骨架缺该档 → 回首档（2026-11-23：无 0 档）
            var ds = DiffStates();
            if (!ds.Contains(currentDiff)) currentDiff = ds.Count > 0 ? ds[0] : 0;
            if (currentDiff > 0) actors.SetCharSkin(10, currentDiff);   // 内部已重跑 censor 清理 B2
            PositionSpine(actor);                 // 固定比例不变，重钉脚底线（换装只换附件）
            ApplyZoom();                          // 复写 localScale=baseScale×zoomFactor（保持 zoom）+ 滑条同步
            SyncViewerControls();
            for (int i = 0; i < SettleFrames; i++)
            {
                LastLoadFrameYields++;
                yield return null;
            }
        }

        /// <summary>束身衣按钮入口（BtnCloth）：暴露度档位循环 Lv1→Lv2→Lv3→Lv1（2026-11-23：
        /// 无 0 档、按钮无数字——游戏 BtnCloth 序列化真值无 Text 子节点）。
        /// 循环只在当前骨架**实际存在**的 1..3 档里推进（DiffStates 升序，缺失档自动跳过）。</summary>
        public void PressClothBtn()
        {
            if (IsHeadless || !SpineLoaded || actors == null) return;
            var avail = DiffStates();
            if (avail.Count == 0) return;
            int at = avail.IndexOf(currentDiff);
            SetDiff(avail[(at + 1) % avail.Count]);   // at<0（当前档缺失）→ 从首档开始
        }

        // 暴露度可循环档位 = AvailableSkins 里 >0 的部分（升序；0=default 只作「骨架没有任何
        // Lv 档」时的兜底态，不进循环、不显示数字）。守卫只看 actors：ShowCharWork 在
        // SpineLoaded 置位前就要用它取初始档（Load 完成 = list[0] 就绪，AvailableSkins 自带空安全）。
        List<int> DiffStates()
        {
            var res = new List<int>();
            if (actors == null) return res;
            foreach (var v in actors.AvailableSkins(10))
                if (v > 0) res.Add(v);
            return res;
        }

        void SetDiff(int diff)
        {
            currentDiff = Mathf.Clamp(diff, 0, 3);
            if (SpineLoaded && actors != null)
                actors.SetCharSkin(10, currentDiff);  // 1..3→Lv1..Lv3（内部已重跑 censor 清理 B2）
        }

        // 右缘钮组状态同步：衣架可用性（缺变体=图标/数字×0.235+锁+不可点，游戏真值暗态；
        // 当前衣架=白×1；可用非当前=白×0.65 自定口径，见 PlateColor 注释）、缩放滑条。
        // 束身衣 Icon 恒白无数字（游戏真值），无逐档状态可同步。底板恒透明（真值），
        // 状态全部落在 Icon/Text/Lock 上。装载/换装/换角色/关页后调用。
        void SyncViewerControls()
        {
            bool loaded = SpineLoaded && actor != null && SelectedId > 0 && actors != null;
            for (int i = 0; i < 3; i++)
            {
                hangerAvail[i] = loaded && actors.HasClothPrefab(SelectedId, i);
                if (hangerButtons[i] != null) hangerButtons[i].interactable = hangerAvail[i];
                Color c = !hangerAvail[i] ? HangerLockColor
                    : currentCloth == i ? HangerCurrentColor : HangerIdleColor;
                if (hangerIconImgs[i] != null) hangerIconImgs[i].color = c;
                if (hangerNumTexts[i] != null) hangerNumTexts[i].color = c;
                if (hangerLockImgs[i] != null) hangerLockImgs[i].gameObject.SetActive(!hangerAvail[i]);
            }
            SyncZoomSlider();
        }

        // ---- 手动缩放（UI_ChaInfo Zoom 组：ZoomPlus/ZoomMinus ± SPINE_SCALE_OFFSET 并钳制、
        // DragZoomSlider setValue 后更新缩放；播放器等价 = localScale=(baseScale×z, ...)，
        // zoom 语义 = 游戏绝对倍率（2026-11-25 固定比例；1=游戏默认），钳制口径不变）
        void SetZoom(float z)
        {
            zoomFactor = Mathf.Clamp(z, SpineMinSize, SpineMaxSize);
            ApplyZoom();
        }

        void PressZoomPlus() => SetZoom(zoomFactor + SpineScaleOffset);
        void PressZoomMinus() => SetZoom(zoomFactor - SpineScaleOffset);

        // 缩放落点：只写 localScale 不平移（与游戏一致，缩放绕 transChar 原点进行）；
        // localScale = baseScale×zoomFactor（固定基准 × 游戏倍率），
        // 滑条随之同步（双向：滑条 onValueChanged → zoomFactor → ApplyZoom → 同值回写无环）。
        void ApplyZoom()
        {
            zoomFactor = Mathf.Clamp(zoomFactor, SpineMinSize, SpineMaxSize);
            if (spineTrans != null)
            {
                float s = baseScale * zoomFactor;
                spineTrans.localScale = new Vector3(s, s, 1f);
            }
            SyncZoomSlider();
        }

        void SyncZoomSlider()
        {
            if (zoomSlider == null || zoomSliderSyncing) return;
            zoomSliderSyncing = true;
            zoomSlider.value = zoomFactor;
            zoomSliderSyncing = false;
        }

        // 滑条回调（用户拖动 / 冒烟 Slider.value 赋值同路）：setValue 后更新缩放
        //（统一走 ApplyZoom：baseScale×zoomFactor + 滑条回写，与 ± 按钮同一路径）
        void OnZoomSliderChanged(float v)
        {
            if (zoomSliderSyncing) return;
            zoomFactor = Mathf.Clamp(v, SpineMinSize, SpineMaxSize);
            ApplyZoom();
        }

        // ================================================================ 触摸交互
        // 分区收集：prefab 里 Touch_00/01/02（RectTransform + PolygonCollider2D）真值多边形。
        // 每个骨架变体一组，实例化后只有当前 cloth 变体在场。缺失（如 cb00000 兜底立绘）
        // → TouchZonesFromPrefab=false，命中测试回退 bounds 三分带。
        void RebuildTouchZones()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            if (actor?.Root == null) return;
            foreach (var col in actor.Root.GetComponentsInChildren<PolygonCollider2D>(true))
            {
                if (col == null) continue;
                string n = col.gameObject.name;
                if (n == null || !n.StartsWith("Touch_", StringComparison.Ordinal)) continue;
                int zone = TrailingInt(n);
                if (zone < 0 || zone > 2) continue;
                var pts = col.points;
                float a2 = 0f;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                    a2 += (pts[j].x + pts[i].x) * (pts[j].y - pts[i].y);   // 鞋带公式（2A 有符号）
                touchZones.Add(new TouchZoneInfo { id = zone, col = col, area = Mathf.Abs(a2) * 0.5f });
            }
            touchZones.Sort((x, y) => x.area.CompareTo(y.area));   // 小分区优先（Touch_00 全身大区垫底）
            touchZonesFromPrefab = touchZones.Count > 0;
        }

        // "Touch_00" 的数字后缀（CgActors.TrailingInt 的局部等价物）
        static int TrailingInt(string name)
        {
            int i = name.Length;
            while (i > 0 && (name[i - 1] < '0' || name[i - 1] > '9')) i--;
            int j = i;
            while (j > 0 && name[j - 1] >= '0' && name[j - 1] <= '9') j--;
            return int.TryParse(name.Substring(j, i - j), out int v) ? v : -1;
        }

        // 点在多边形内（PNPOLY）：查询点经 collider 自身 transform 逆变换到局部空间再判。
        // 不走 Physics2D（edit-mode 无物理步进也成立）；Touch 链（Root→Touch→Touch_NN）
        // 无旋转、xy 等比缩放，查询点的 z 不影响局部 x/y。
        static bool PointInPoly(PolygonCollider2D col, Vector3 world)
        {
            var p = col.transform.InverseTransformPoint(world);
            var pts = col.points;
            bool inside = false;
            for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
            {
                var a = pts[i]; var b = pts[j];
                if ((a.y > p.y) != (b.y > p.y)
                    && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// 屏幕坐标 → 分区。入参 = viewer 画布坐标（720×1600 参考系，y 向上原点居中）；
        /// 该坐标系与 CgStage.UiRoot 的世界 xy 一致（两边都把 1600 逻辑单位铺满屏高），
        /// 直接当世界点投给 Touch_NN 多边形 / bounds。返回 -1 = 未命中角色。
        /// </summary>
        public int TouchZoneAt(float uiX, float uiY)
        {
            if (IsHeadless || !SpineLoaded || actor?.Root == null) return -1;
            var wp = new Vector3(uiX, uiY, actor.Root.transform.position.z);
            if (touchZones.Count > 0)
            {
                // prefab 真值分区在场：以多边形为准（面积升序 = 叠加小分区优先于全身区）
                foreach (var z in touchZones)
                    if (z.col != null && z.col.enabled && PointInPoly(z.col, wp)) return z.id;
                return -1;
            }
            // 回退：bounds 三分带（上 1/3 = 头/上身 0、中 1/3 = 上身 1、下 1/3 = 下身 2）
            var b = UnionBounds(actor.Root);
            if (!b.HasValue) return -1;
            var bb = b.Value;
            if (wp.x < bb.min.x || wp.x > bb.max.x || wp.y < bb.min.y || wp.y > bb.max.y) return -1;
            float v = (wp.y - bb.min.y) / Mathf.Max(1e-3f, bb.size.y);
            return v >= 2f / 3f ? 0 : v >= 1f / 3f ? 1 : 2;
        }

        /// <summary>触摸反应总开关（2026-11-29，用户口径："触摸系统暂未实现，先屏蔽触摸音效"）。
        /// false（默认）= 点角色**不做任何反应**：不播 Act_NN/AVG_Hit、不随机表情、不播语音。
        /// 原因见 PlayReact 头注释：分区→Act 映射与语音号段都是推断项（Interactive 服务器表
        /// 缺失），落到实机就是"点一下冒出随机触摸音效、画面却没反应"。整套保留在代码里，
        /// 等触摸系统正式做的时候把这里打开（冒烟也是显式置 true 才跑 85 项触摸断言）。</summary>
        public bool TouchReactEnabled = false;

        /// <summary>
        /// 触摸主入口（TouchArea 点击 / 冒烟共用）：命中分区 → 连点计数 → 反应。
        /// 反应动画在播（ReactBusy）时再点击只累计连点计数、不重启（播完才接下一次）；
        /// 3 秒窗口内连点满 5 次 → 特殊反应（UI_Home.SPINE_CLICK_TIME/COUNT 真值）。
        /// 返回是否触发了反应（未命中角色 / 反应在播 = false）。
        /// </summary>
        public bool TouchReactAt(float uiX, float uiY)
        {
            if (!TouchReactEnabled) return false;     // 2026-11-29：系统延后实现，默认整体静默
            PollReactEnd();                       // 先收口上一次（edit-mode 没有 Update 喂轮询）
            int zone = TouchZoneAt(uiX, uiY);
            if (zone < 0) return false;
            // 连点窗口（UI_Home mClickedTime/mClickedCount）：3 秒内累计。窗口刷新时机
            // 不可考（反汇编没读），取"每次命中滚动刷新"——连点间隔都 <3s 就持续累计，
            // 反应动画时长不影响计数（反应期间点击也计入，与"连点 5 次触发"的体感一致）。
            if (touchClock - touchHitWindowStart > TouchSpecialWindowSec)
                touchHitCount = 0;
            touchHitWindowStart = touchClock;
            touchHitCount++;
            if (ReactBusy) return false;          // 反应期间再点击不重启（计数已累计）
            bool special = touchHitCount >= TouchSpecialCount;
            if (special) touchHitCount = 0;
            PlayReact(zone, special);
            return true;
        }

        /// <summary>绕过命中测试直接按分区触发反应（冒烟/外部直调；不做连点计数）。</summary>
        public void TouchReactZone(int zone, bool special = false)
        {
            if (IsHeadless || !SpineLoaded || !TouchReactEnabled) return;
            PlayReact(zone, special);
        }

        // 反应播放（TInteractData{aniID,emoID,voiceID} 的等价物，逐项见文件头触摸注释）：
        //   动画：从该骨架实际存在的动画表里选 → 播前过滤，绝不播不存在的动画；
        //         起播即排队 AVG_Idle（op18 真值口径 AddAnimation），播完自动回待机。
        //   表情：TInteractData.emoID 的近似——从该骨架真实存在的非 0 表情随机，结束回 0。
        //   语音：(charID-9001)*1000 号段随机一条，解析不到就静默跳过（不报错不刷日志）。
        void PlayReact(int zone, bool special)
        {
            lastReactZone = zone;
            lastReactAnimation = "";
            lastVoiceRel = "";
            var a = actor;
            if (a?.SAnim?.state == null || a.SAnim.skeleton?.Data == null) return;
            var data = a.SAnim.skeleton.Data;

            var acts = ActIDsOf(a);               // 该骨架实际存在的 Act_NN（升序）
            int aniID = 0;
            if (special && acts.Count > 0)
                aniID = acts[acts.Count - 1];     // 特殊反应 = 最高编号 Act_NN（推断）
            else if (!special)
            {
                int prefer = 11 + zone;           // 分区→Act_11/12/13（推断；表缺失无真值）
                if (acts.Contains(prefer)) aniID = prefer;
                else if (acts.Count > 0) aniID = acts[UnityEngine.Random.Range(0, acts.Count)];
            }

            if (aniID > 0)
            {
                actors.PlayAni(10, aniID, 0);     // actorIdx=10 = 单立绘（op 系 10 基约定）；
                reactEntry = a.SAnim.state.GetCurrent(0);   // op18 真值：SetAnimation(main,false)+排队 idle
                reactActive = reactEntry != null;
                lastReactAnimation = $"Act_{aniID:D2}";
            }
            else
            {
                var anim = data.FindAnimation("AVG_Hit");   // 全部 cb 都有的反应兜底
                if (anim != null)
                {
                    var e = a.SAnim.state.SetAnimation(0, anim, false);
                    var idle = data.FindAnimation("AVG_Idle");
                    if (idle != null) a.SAnim.state.AddAnimation(0, idle, true, 0);   // 播完回待机
                    if (e != null) e.TimeScale = 1f;
                    reactEntry = e;
                    reactActive = e != null;
                    lastReactAnimation = anim.Name;
                }
                // 连 AVG_Hit 都没有（6 个特殊 cb）：只走语音/表情，不硬凑动画
            }

            if (reactActive)
            {
                int emo = PickReactEmo(a);
                if (emo > 0)
                {
                    actors.ChangeEmo(10, emo, false);
                    reactEmo = emo;
                }
            }
            PlayReactVoice(a);
        }

        // 该骨架实际存在的 Act_NN 动画编号（升序）；每次现场扫（Animations 数量小）
        static List<int> ActIDsOf(CgActor a)
        {
            var ids = new List<int>();
            var anims = a?.SAnim?.skeleton?.Data?.Animations;
            if (anims == null) return ids;
            for (int i = 0; i < anims.Count; i++)
            {
                var n = anims.Items[i]?.Name;
                if (n != null && n.Length > 4 && n.StartsWith("Act_", StringComparison.Ordinal)
                    && int.TryParse(n.Substring(4), out int v) && v > 0)
                    ids.Add(v);
            }
            ids.Sort();
            return ids;
        }

        // 该骨架真实存在的非 0 表情（emoSlot 只含 base 组齐备的 id，ChangeEmo 不会空转）
        static int PickReactEmo(CgActor a)
        {
            if (a.emoSlot.Count == 0) return 0;
            var ids = new List<int>();
            foreach (var kv in a.emoSlot)
                if (kv.Key != 0) ids.Add(kv.Key);
            return ids.Count == 0 ? 0 : ids[UnityEngine.Random.Range(0, ids.Count)];
        }

        // 触摸语音：(charID-9001)*1000 + n 号段随机一条。三种静默跳过：无语音池 /
        // 无音频系统（edit-mode、无头）/ ResolveVoice 落空——都不报错不刷缺资源日志。
        void PlayReactVoice(CgActor a)
        {
            var pool = VoicePool(SelectedId);
            if (pool.Count == 0) return;
            var sys = boot != null ? boot.Audio : null;
            if (sys == null) return;
            int id = pool[UnityEngine.Random.Range(0, pool.Count)];
            string name = $"se{id}";
            string rel = data.ResolveVoice(name);   // 先解析，落空就不进 PlayVoice（免"缺少"日志）
            if (rel == null) return;
            sys.PlayVoice(name);
            lastVoiceRel = rel;
        }

        // 语音池收集：audioIndex 键（se<id>[_jp|_zh]）里落在该角色号段的全部 id（升序去重）。
        // 与 287 个 cb 全量对账过（见文件头注释），号段没文件的角色自然得空池。
        List<int> VoicePool(int charID)
        {
            var empty = new List<int>();
            if (charID <= 0 || data?.audioIndex == null) return empty;
            if (voicePoolCache.TryGetValue(charID, out var cached)) return cached;
            int seg = charID - VoiceSegCharOffset;
            var p = new List<int>();
            if (seg > 0)
            {
                int lo = seg * 1000 + 1, hi = seg * 1000 + 999;
                foreach (var key in data.audioIndex.Keys)
                {
                    int id = SeIdOf(key);
                    if (id >= lo && id <= hi) p.Add(id);
                }
                p.Sort();
            }
            voicePoolCache[charID] = p;
            return p;
        }

        // "se1000101_jp" → 1000101；非纯数字 se 键（音效/台词之外的形态）返回 0
        static int SeIdOf(string key)
        {
            if (key == null || key.Length < 3 || !key.StartsWith("se", StringComparison.Ordinal)) return 0;
            long v = 0;
            int i = 2;
            for (; i < key.Length && key[i] >= '0' && key[i] <= '9'; i++)
            {
                v = v * 10 + (key[i] - '0');
                if (v > int.MaxValue) return 0;
            }
            if (i == 2) return 0;
            if (i < key.Length && key[i] != '_') return 0;
            return (int)v;
        }

        // 反应结束轮询：entry 被排队的 AVG_Idle 顶掉（cur != reactEntry）或已播完
        //（IsComplete）→ 反应收口：临时表情回默认（ChangeEmo(0) 幂等）。
        void PollReactEnd()
        {
            if (!reactActive) return;
            var cur = actor?.SAnim?.state?.GetCurrent(0);
            if (reactEntry == null || cur == null || !ReferenceEquals(cur, reactEntry) || reactEntry.IsComplete)
            {
                reactActive = false;
                reactEntry = null;
                if (reactEmo > 0 && actor != null)
                {
                    actors.ChangeEmo(10, 0, false);
                    reactEmo = 0;
                }
            }
        }

        /// <summary>编辑态冒烟驱动：推进触摸时钟 + 手泵 spine 一帧（PumpOneFrame 同手法）+
        /// 反应结束轮询。Play 模式由 Update 自走（SkeletonAnimation 自更新，animDt 口径），
        /// 不要在 Play 下调用（会双倍步进动画时间）。</summary>
        public void PumpTouchFrame(float dt)
        {
            if (dt > 0f) touchClock += dt;
            var a = actor;
            if (a?.SAnim != null)
            {
                if (!a.SAnim.valid) a.SAnim.Initialize(true);
                a.SAnim.Update(dt);
                a.SAnim.LateUpdate();
            }
            PumpAlt(a, dt);               // 双人副骨同泵（edit-mode mesh 生成依赖）
            PollReactEnd();
        }

        void Update()
        {
            if (IsHeadless || canvasGo == null || !Visible) return;
            touchClock += Time.unscaledDeltaTime;
            PollReactEnd();
        }

        // ================================================================ 截图（冒烟/人眼比对）
        // 与 CgSettingsUi.CapturePng 同手法：把画布临时钉成 w×h 的 WorldSpace，
        // 用独立正交相机渲一帧再还原。spine 是相机渲染不在本画布，出图只见 UI。
        public bool CapturePng(string path, int w = 720, int h = 1600)
        {
            if (canvasGo == null || !Visible) return false;
            var canvas = canvasGo.GetComponent<Canvas>();
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            var crt = (RectTransform)canvasGo.transform;

            var camGo = new GameObject("CgCharaCaptureCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
            cam.orthographic = true;
            cam.orthographicSize = h / 2f;          // 1 canvas unit = 1 px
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
            grid?.RebuildLayoutForEdit();   // 网格页时保证网格卡布局按新画布尺寸重算

            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;

            bool ok = true;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [chara] 截图失败: " + e.Message); ok = false; }

            cam.targetTexture = null;
            DestroyNow(tex); DestroyNow(rt); DestroyNow(camGo);
            crt.SetParent(transform, false);
            crt.sizeDelta = prevSize;
            crt.localPosition = prevPos;
            canvas.renderMode = prevMode;
            canvas.worldCamera = prevCam;
            if (scaler != null) scaler.enabled = prevScaler;
            Canvas.ForceUpdateCanvases();
            return ok;
        }

        // ================================================================ 工具
        // ---- gallery/ui 素材（鉴赏页操作钮用；LoadTex/LoadedSprite/LoadHeavyFont =
        // CgCharaGridUi 同款自包含复制，galleryRoot 相对路径，编辑态/运行时同路）
        // 9-slice 边距：gallery/ui/ui.json 的 borders（Unity 语义 (l,b,r,t)）。dlg_btn_dark
        // 兜底 (30,30,30,30)；dlg_rarebg（=UIbak_001，滑条轨道/Fill 用）兜底 (8,8,8,8)
        //（CgCharaGridUi.LoadDlgBorders 同读法）。
        void LoadUiBorders()
        {
            uiBorders["dlg_btn_dark"] = new Vector4(30, 30, 30, 30);
            uiBorders["dlg_rarebg"] = new Vector4(8, 8, 8, 8);
            if (galleryRoot == null) return;
            var p = Path.Combine(galleryRoot, "gallery/ui/ui.json");
            if (!File.Exists(p)) return;
            try
            {
                var jo = JObject.Parse(File.ReadAllText(p));
                foreach (var key in new[] { "dlg_btn_dark", "dlg_rarebg" })
                    if (jo["borders"]?[key] is JArray a && a.Count == 4)
                        uiBorders[key] = new Vector4((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TKFM] [chara] ui.json 解析失败，按钮 9-slice 用默认边距: " + e.Message);
            }
        }

        Texture2D LoadTex(string rel)
        {
            if (string.IsNullOrEmpty(rel) || galleryRoot == null) return null;
            if (uiTexCache.TryGetValue(rel, out var cached)) return cached;
            string p = Path.Combine(galleryRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(p)) { uiTexCache[rel] = null; return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p)))
            {
                DestroyNow(tex);
                uiTexCache[rel] = null;
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            uiTexCache[rel] = tex;
            return tex;
        }

        // gallery/ui/<key>.png → 带边距 Sprite（9-slice；ui.json 的 borders）
        Sprite LoadedSprite(string key)
        {
            if (uiSpriteCache.TryGetValue(key, out var s) && s != null) return s;
            var tex = LoadTex("gallery/ui/" + key + ".png");
            if (tex == null) return null;
            uiBorders.TryGetValue(key, out var border);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            uiSpriteCache[key] = sp;
            return sp;
        }

        // 9-slice 底 + Button 的按钮（数字/图标由调用方加子节点）。底板按游戏真值恒透明
        //（UIbtn_007 ×(1,1,1,0)，只作点击热区；见 PlateColor 注释）。
        GameObject SlicedButton(string name, Transform parent, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = size;
            var img = go.GetComponent<Image>();
            var sp = LoadedSprite("dlg_btn_dark");
            if (sp != null) { img.sprite = sp; img.type = Image.Type.Sliced; }
            img.color = PlateColor;
            img.raycastTarget = true;      // alpha=0 也吃射线（uGUI 射线不看 alpha）
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            return go;
        }

        // 图标子节点（整图 Sprite；尺寸由调用方给，缺省铺满父钮）
        Image UiIcon(string name, Transform parent, string rel, Vector2? size = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            var tex = LoadTex(rel);
            if (tex != null)
                img.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                           new Vector2(0.5f, 0.5f));
            img.raycastTarget = false;
            if (size.HasValue) ((RectTransform)go.transform).sizeDelta = size.Value;
            return img;
        }

        // 画布坐标（中心原点）→ 挂在父节点底中锚点（ViewerRoot 全屏：底中 = (0,-800)）
        static void AnchorBottomCenter(RectTransform rt, Vector2 size, Vector2 canvasPos)
        {
            Anchor(rt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f),
                   size, new Vector2(canvasPos.x, canvasPos.y + ViewH / 2f));
        }

        Font LoadHeavyFont()
        {
            if (heavyFont == null) heavyFont = Resources.Load<Font>("Fonts/SourceHanSerifCN-Heavy");
            return heavyFont != null ? heavyFont : font;
        }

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

        // edit-mode 冒烟用 DestroyImmediate 销毁组件，OnDestroy 里不能用 Destroy
        //（CgGallery/CgHomeUi 的项目口径）。
        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            ReleaseSpine();
            if (grid != null) DestroyNow(grid.gameObject);   // 组件 GO 上有缩略图/弹窗纹理缓存
            grid = null;
            if (canvasGo != null) DestroyNow(canvasGo);
            foreach (var s in uiSpriteCache.Values) if (s != null) DestroyNow(s);   // 先 Sprite 后 Texture
            uiSpriteCache.Clear();
            foreach (var t in uiTexCache.Values) if (t != null) DestroyNow(t);
            uiTexCache.Clear();
        }
    }
}
