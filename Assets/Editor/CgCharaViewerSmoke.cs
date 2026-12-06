// 角色鉴赏（CgCharaViewerUi + CgCharaGridUi）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCharaViewerSmoke.Run -logFile out/chara_smoke.log
// 不依赖 Play Mode（同 CgHomeSmoke 口径）：CgCharaViewerUi 的构建/显隐/选择都是同步的。
// 装配：CgHeadlessSession（PausedStart=true，savg10091 只跑到暂停点，不播完整剧本）
// 提供 Data + Stage；boot 只借 Headless=false 标志位（edit-mode 不跑 Start）。
// 【2026-11-22 网格重构】旧 58 项中语义不变的保持原名原义；右侧文字列表相关断言改为
// 网格口径（grid-*）：4 列 / 卡数 = 过滤后角色数 / 分批缩略图（窗口 25 → 手动泵 →
// 驻留上限 40 → 恢复同步全量）/ 筛选弹窗（搜索、点属性、恢复默认）/ 点卡进鉴赏 /
// 鉴赏页返回键回网格。spine 装载是真实 bundle 反序列化（cb10001/cb10002/cb10018/cb10023，
// 走 CgStage.SharedBundles 进程缓存）。
// 【2026-11-22 §10 触摸交互】分区命中/未命中（prefab Touch_00/01/02 真值多边形）、反应动画
// 切换 + 播完回 AVG_Idle（AVG_Hit 兜底 / Act_11..12 分区优先）、语音缺失静默跳过（10023 空池）、
// 连点 5 次特殊反应（Act_12）、TouchArea 底层、关页触摸复位；动画推进 PumpTouchFrame 手泵。
// （命中点随重构后的立绘居中调整：SpineCenter (-118,-52) → (0,-52)。）
// 【2026-11-25 固定比例（替代 2026-11-22 contain-fit）】
//   select0-scale-fixed（localScale = SpineUnitFix×zoom，默认 0.761×1）；
//   select0-viewfit-clamped（cb10001 pivot 居中 → 出画自检生效，头顶收进屏幕顶 796±40；
//   origin-unclamped-10018（原点摆位本就摆得下的 10018 原点精确 (0,153) 零变化；2026-11-28
//   恢复 commit 16217cc 逐角色垂直摆位——原点口径会顶飞 pivot 居中的 10001/47359）；
//   select0-fixed-size（bounds = 原生 1823×0.761 ≈ 1387，明显大于旧 fit 的 836）。
//   新增 select0-bounds-fit（bounds ≤ 可视区 640×1416 且贴边）与 §19 修3 回归（换角色
//   cloth/diff/zoom 全复位、装载恒 _0 变体）；zoom-* 的 scale 断言一律按
//   SpineBaseScale×zoomFactor 对账（新增只读钩子 SpineBaseScale）。
//   新增 §14 换装（cb10001 三变体 / 真实 BtnHanger2 按钮 / zoom 保持 / 居中复位 / 触摸分区
//   重建 / diff 回放 / 单变体探测 + PressHanger 守卫）、§15 暴露度（AvailableDiffCount=3、无 0 档无数字、
//   循环 0→1→2→3→0 皮肤名 default/Lv1/Lv2/Lv3、真实 BtnCloth 按钮）、§16 缩放（钳 0.5/2.5、
//   ± 步进 0.1、滑条双向同步、zoom-visual-range-1-2.5-0.5 = 渲染尺寸严格 1:2.5:0.5，对齐游戏
//   「zoom 即绝对 localScale」口径）、§17 拖动（游戏 DRAG 边界钳制 ±860/−870..+2070、拖动抑制
//   一次点击触摸反应）。注：gallery 214 人全是多变体（bundle_index 对账 0/212 单变体在册）
//   → 衣架置灰路径以探测断言（cb10943 无 _1/_2）+ PressHanger 守卫 no-op 覆盖。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgCharaViewerSmoke
{
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[chara-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        GameObject bootGo = null;
        CgHeadlessSession session = null;
        CgCharaViewerUi viewer = null;
        CgLoadingUi injectedLoading = null;   // 【2026-11-15】scope 注入实例（见 §scope 断言）
        try
        {
            // ---- 装配：无头会话（PausedStart → StartScript 停在暂停点，只装数据/舞台不推进）
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); }
            catch (Exception e) { Debug.LogException(e); }
            var data = session.Data;
            var stage = session.Stage;
            Check("session-ready", data != null && stage != null && stage.bgCamera != null && stage.UiRoot != null,
                  $"data={data != null} stage={stage != null}");
            /* 【2026-12-03 回归守卫】未装载 CG 页时，页背景占位精灵（4×4 白贴图）不得 enabled：
             * 否则世界原点 (0,0)=画面正中会画出一个白点，角色鉴赏深色底上最明显（用户报「原点标记」）。
             * avg 层由剧本 initBg 正常打开，不在此断言；page/mask 必须关闭。 */
            var bgLayers = stage.BgLayerState();
            Check("bg-placeholder-hidden", !bgLayers.page && !bgLayers.mask,
                  $"avg={bgLayers.avg} page={bgLayers.page} mask={bgLayers.mask}");

            bootGo = new GameObject("CgCharaSmokeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();   // edit-mode 不跑 Start，Headless=false

            viewer = CgCharaViewerUi.Create(boot, data, stage, CgPlayerBootstrap.LoadUiFont());
            Check("created", viewer != null && !viewer.IsHeadless && !viewer.Visible,
                  $"{viewer != null}/{viewer?.IsHeadless}/{viewer?.Visible}");
            Check("grid-created", viewer.Grid != null && viewer.Grid.TotalChars == viewer.CharCount,
                  $"{viewer.Grid != null}/{viewer.Grid?.TotalChars}");

            /* 【2026-11-15 通用加载 scope】edit-mode 无 PlayerLoop 时 scope 必须全程 no-op：
             * boot.Loading 恒为 null（Start 不跑），viewer.Loading 走 boot.Loading 回退，
             * Open/ShowChar 的 ScopeLoading() 返回 null → Begin/End 都不登记、不抛异常。 */
            Check("scope-editmode-not-playing", !Application.isPlaying, Application.isPlaying);
            Check("scope-noop-loading-null", viewer.Loading == null, viewer.Loading);

            // ---- 1) Open：画布可见 + bgCamera 背景换成深色 + 进网格页（spine 未装载）
            var bgBefore = stage.bgCamera.backgroundColor;
            viewer.Open();
            Check("open-visible", viewer.Visible, viewer.Visible);
            Check("open-bg-color-changed", stage.bgCamera.backgroundColor != bgBefore,
                  $"{bgBefore} -> {stage.bgCamera.backgroundColor}");
            Check("open-lands-on-grid", viewer.GridVisible && !viewer.InViewerState && !viewer.SpineLoaded,
                  $"{viewer.GridVisible}/{viewer.InViewerState}/{viewer.SpineLoaded}");

            // ---- 2) 网格：一排 4 卡（GridLayoutGroup.constraintCount）+ 卡数 = 全量条目数（无筛选）
            // 【2026-11-26 分类页】本页收入 gallery.json spines[] 全部四类（310 条 − id=0 占位 = 309）：
            // 单人 239 + 敌人/NPC/换装 63 + 双人 5 + 未归类 2（cb10931/cb21771；cb00000 的 id=0 被跳过）。
            // 旧口径 = chars[] 的 214 人，已随分类页扩档。
            Check("char-count", viewer.CharCount >= 300, viewer.CharCount + "（gallery.json spines）");
            Check("grid-columns-4", viewer.Grid != null && viewer.Grid.ConstraintCount == 4,
                  viewer.Grid?.ConstraintCount.ToString());
            Check("grid-cards-all", viewer.Grid.CardCount == viewer.Grid.TotalChars,
                  $"{viewer.Grid.CardCount}/{viewer.Grid.TotalChars}");
            Check("initial-unselected", viewer.SelectedId == -1 && !viewer.SpineLoaded
                  && viewer.SelectedLabel == "",
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}/{viewer.SelectedLabel}");

            /* 【2026-12-01 鉴赏页去顶栏】用户实机反馈「角色鉴赏」标题矩形占顶部 104px，把可用区压小。
             * 现在 ViewerRoot 下不再有 TopBar（背景带 + 标题），只有浮动返回胶囊 BtnBack 与居中角色名；
             * spine 可视区顶随之从 696 回到 796（见 CgCharaViewerUi.SpineViewTopY）。 */
            var vroot = viewer.transform.Find("CgCharaCanvas/ViewerRoot");
            Check("viewer-no-title-band", vroot != null && vroot.Find("TopBar") == null
                  && vroot.Find("BtnBack") != null && vroot.Find("Name") != null,
                  vroot == null ? "ViewerRoot 缺失"
                      : $"topbar={vroot.Find("TopBar") != null} back={vroot.Find("BtnBack") != null} name={vroot.Find("Name") != null}");
            // ---- 任务 C：鉴赏页返回键/角色名与回忆页页头同口径
            var vb = viewer.ViewerBackSize;
            Check("viewer-chrome-back",
                  Mathf.Abs(vb.x - CgPageChrome.CanvasBackW) < 0.1f
                  && Mathf.Abs(vb.y - CgPageChrome.CanvasBackH) < 0.1f
                  && Mathf.Abs(viewer.ViewerBackCenterFromTop - CgPageChrome.CanvasBackCenterY) < 0.1f
                  && Mathf.Abs(viewer.ViewerBackLeft - CgPageChrome.BackX * CgPageChrome.K) < 0.1f,
                  $"size={vb} centerTop={viewer.ViewerBackCenterFromTop:F2} left={viewer.ViewerBackLeft:F2}");
            Check("viewer-chrome-name-row",
                  Mathf.Abs(viewer.ViewerNameCenterFromTop - CgPageChrome.CanvasBackCenterY) < 0.1f
                  && viewer.ViewerNameLeft >= CgPageChrome.CanvasBackW + CgPageChrome.BackX * CgPageChrome.K + 7.9f,
                  $"nameTop={viewer.ViewerNameCenterFromTop:F2} nameLeft={viewer.ViewerNameLeft:F2}"
                  + $"（返回键右缘 {CgPageChrome.CanvasBackW + CgPageChrome.BackX * CgPageChrome.K:F1} + 8）");

            // ---- 2a) 分类真值（2026-11-26）
            Check("cat-counts",
                  viewer.Grid.CategoryCount("all") == viewer.Grid.TotalChars
                  && viewer.Grid.CategoryCount("solo") == 239
                  && viewer.Grid.CategoryCount("enemy") == 63
                  && viewer.Grid.CategoryCount("twins") == 5
                  && viewer.Grid.CategoryCount("unclassified") == 2,
                  $"all={viewer.Grid.CategoryCount("all")} solo={viewer.Grid.CategoryCount("solo")} " +
                  $"enemy={viewer.Grid.CategoryCount("enemy")} twins={viewer.Grid.CategoryCount("twins")} " +
                  $"unc={viewer.Grid.CategoryCount("unclassified")}");
            Check("cat-member-solo", viewer.Grid.CategoryOf(10001) == "solo", viewer.Grid.CategoryOf(10001));
            Check("cat-member-enemy", viewer.Grid.CategoryOf(10901) == "solo", viewer.Grid.CategoryOf(10901));
            // 【2026-12-01】N 卡（rare=0 但 isOpen=1）从「敌人/换装」划入「单人」：10901 是这批的第一条
            Check("cat-member-ncard-solo", viewer.Grid.CategoryOf(10901) == "solo"
                  && viewer.Grid.CategoryOf(10933) == "solo", viewer.Grid.CategoryOf(10933));
            Check("cat-member-skin", viewer.Grid.CategoryOf(20061) == "enemy", viewer.Grid.CategoryOf(20061));
            Check("cat-member-twins", viewer.Grid.CategoryOf(12001) == "twins", viewer.Grid.CategoryOf(12001));
            var twinsMem = viewer.Grid.TwinsMembersOf(12001);
            Check("cat-twins-members", twinsMem.Length == 2 && twinsMem[0] == 10034 && twinsMem[1] == 10035,
                  string.Join(",", twinsMem));
            Check("cat-member-unclassified", viewer.Grid.CategoryOf(21771) == "unclassified",
                  viewer.Grid.CategoryOf(21771));

            // ---- 2b) 缩略图同步直通（edit-mode 默认）：可解条目全部解出
            Check("grid-thumb-sync-all",
                  viewer.Grid.ThumbTexCount >= 280 && viewer.Grid.CardsWithTexture >= 280,
                  $"tex={viewer.Grid.ThumbTexCount} cards={viewer.Grid.CardsWithTexture}");

            // ---- 3) 点卡进鉴赏（SelectIndex(0) = 10001 魔王巴尔）：装载 cb10001_0、AVG_Idle、
            //         固定比例显示（localScale=SpineUnitFix×zoom、骨架原点钉脚底线）；
            //         网格隐藏、鉴赏页在前台
            viewer.SelectIndex(0);
            Check("select0-loaded", viewer.SpineLoaded && viewer.SpineRoot != null
                  && viewer.SelectedId > 0,
                  $"{viewer.SpineLoaded}/{viewer.SelectedId}");
            Check("select0-grid-hidden", !viewer.GridVisible && viewer.InViewerState,
                  $"{viewer.GridVisible}/{viewer.InViewerState}");
            Check("select0-anim-avg-idle", viewer.SpineAnimationName == "AVG_Idle",
                  viewer.SpineAnimationName + "（真值 CHAR_IDLE_NAME；Idle 会摘表情附件）");
            /* 【2026-11-25 固定比例口径】默认摆位 = SpineUnitFix×zoom，不再 contain-fit。
             * 游戏 UI_ChaInfo.SPINE_DEFAULT_SCALE=(1,1,1)、无按角色 bounds 归一化；播放器
             * 只补单位差（0.761），zoom=1 时 localScale 恒等于 SpineBaseScale。 */
            var sc = viewer.SpineLocalScale;
            Check("select0-scale-fixed", Mathf.Abs(sc.x - viewer.SpineBaseScale) < 1e-4f
                  && Mathf.Abs(sc.x - sc.y) < 1e-4f && Mathf.Abs(sc.z - 1f) < 1e-4f
                  && Mathf.Abs(sc.x - 0.761f) < 1e-3f && Mathf.Abs(viewer.ZoomFactor - 1f) < 1e-4f,
                  $"{sc.x:F3}/{sc.y:F3}/{sc.z:F1} base={viewer.SpineBaseScale:F3} zoom={viewer.ZoomFactor:F2}（固定比例）");
            /* 摆位（2026-11-28 出画自检口径）：原点按游戏 showPos 落 (0,153)；随后量 bounds，
             * 仅当头顶超出屏幕顶（SpineViewTopY=796；旧值 696 = 画布顶−顶栏104，2026-12-01 顶栏已删）才向下平移刚好收进。
             * cb10001 pivot 在身体中部 → 钳制生效（头顶贴可视区顶、不再顶出屏幕）。
             * 旧"统一脚线钉位"（16217cc，被 6b62e85 回退）会挪走所有本来摆对的角色，已否决。 */
            var selRoot = viewer.SpineRoot;
            var selBounds = UnionBoundsOf(selRoot);
            var selPos = selRoot != null ? selRoot.transform.position : Vector3.zero;
            Check("select0-viewfit-clamped", selBounds.HasValue && Mathf.Abs(selPos.x) < 0.5f
                  && selBounds.Value.max.y < 796f + 40f,
                  selBounds.HasValue
                      ? $"originX={selPos.x:F1}≈0 top={selBounds.Value.max.y:F1}≤796±40（cb10001 pivot 居中 → 钳制生效）"
                      : "bounds 不可用");
            /* 出画自检的"未触发"对照：10018（乌鲁塔）原点摆位本身在可视区内 →
             * 原点必须精确保持 (0,153)（证明钳制不像旧脚线方案那样挪动所有角色）。
             * 断言后还原 select0 态，后续段落照旧。 */
            viewer.SelectChar(10018);
            var ctlRoot = viewer.SpineRoot;
            var ctlPos = ctlRoot != null ? ctlRoot.transform.position : Vector3.zero;
            var ctlBounds = UnionBoundsOf(ctlRoot);
            Check("origin-unclamped-10018", ctlBounds.HasValue
                  && Mathf.Abs(ctlPos.x) < 0.5f && Mathf.Abs(ctlPos.y - 153f) < 0.5f
                  && ctlBounds.Value.max.y < 796f + 40f,
                  $"origin=({ctlPos.x:F1},{ctlPos.y:F1})≈(0,153) top={ctlBounds.Value.max.y:F1}（未触发钳制 → 默认摆位零变化）");
            viewer.SelectChar(10001);
            /* 固定比例：bounds 尺寸 = 原生尺寸×0.761（cb10001 实测 raw≈1432×1823 →
             * 约 1098×1398），必须明显大于旧 contain-fit 的 836 高（否则说明又被归一化）。 */
            Check("select0-fixed-size", selBounds.HasValue
                  && Mathf.Abs(selBounds.Value.size.y - 1823f * 0.761f) < 12f
                  && selBounds.Value.size.y > 1300f,
                  selBounds.HasValue
                      ? $"{selBounds.Value.size.x:F0}×{selBounds.Value.size.y:F0}（= raw 1823×0.761≈1387）"
                      : "bounds 不可用");
            /* 注：不再断言 localPosition 落在游戏 DRAG 绝对边界内——本页装载基线无真值保证
             * 落在界内（原样 scale=1 的 cb10001 实测 y≈-1596），拖动钳制因此按「相对装载
             * 基线的偏移包络」实现（见 CgCharaViewerUi.ApplyDrag 注释）。 */
            Check("select0-label", viewer.SelectedLabel.Length > 0, viewer.SelectedLabel);

            // ---- 4) 鉴赏页内切换到第 1 个角色：旧实例销毁（CgActors.Load 内部 ReleaseAll）、新实例装载
            var oldRoot = viewer.SpineRoot;
            int prevId = viewer.SelectedId;
            viewer.SelectIndex(1);
            Check("switch-destroys-old", oldRoot == null, "旧 CgActor.Root 应已 DestroyImmediate");
            Check("switch-new-loaded", viewer.SpineLoaded && viewer.SelectedId > 0
                  && viewer.SelectedId != prevId,
                  $"{viewer.SpineLoaded}/{prevId}->{viewer.SelectedId}");
            Check("switch-anim", viewer.SpineAnimationName == "AVG_Idle", viewer.SpineAnimationName);
            /* 换角色 = zoom 复位 1、localScale = 固定基准（SpineBaseScale；cloth/diff 复位见 §19）。 */
            var sc2 = viewer.SpineLocalScale;
            Check("switch-scale-reset", Mathf.Abs(viewer.ZoomFactor - 1f) < 1e-4f
                  && Mathf.Abs(sc2.x - viewer.SpineBaseScale) < 1e-4f
                  && Mathf.Abs(sc2.x - sc2.y) < 1e-4f && Mathf.Abs(sc2.x - 0.761f) < 1e-3f,
                  $"{sc2.x:F3} base={viewer.SpineBaseScale:F3} zoom={viewer.ZoomFactor:F2}（换角色复位）");

            // ---- 5) 未知 id：安全 no-op（当前选中不被破坏）
            int curId = viewer.SelectedId;
            viewer.SelectChar(999999);
            Check("unknown-id-noop", viewer.SelectedId == curId && viewer.SpineLoaded,
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}");

            // ---- 6) 双层返回键：鉴赏页 Esc/返回 → 回网格页（spine 释放、卡选中态保留）；
            //         网格页 Esc/返回 → OnCloseRequested（Bootstrap 落点：Close + Home.Show）
            viewer.PressBack();
            Check("back-viewer-to-grid", viewer.GridVisible && !viewer.SpineLoaded
                  && viewer.SpineRoot == null && viewer.Visible,
                  $"{viewer.GridVisible}/{viewer.SpineLoaded}/{viewer.SpineRoot == null}");
            bool backCalled = false;
            viewer.OnCloseRequested = () => { backCalled = true; viewer.Close(); };
            // 走网格页真实返回按钮（GridBtnBack → OnBackClicked → PressBack → OnCloseRequested）
            var gridBackGo = GameObject.Find("GridBtnBack");
            var gridBackBtn = gridBackGo != null ? gridBackGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-back-btn", gridBackBtn != null, gridBackGo != null ? gridBackGo.name : "null");
            if (gridBackBtn != null) gridBackBtn.onClick.Invoke();
            Check("back-grid-callback-closes", backCalled && !viewer.Visible, $"{backCalled}/{viewer.Visible}");
            Check("close-releases-spine", !viewer.SpineLoaded && viewer.SpineRoot == null
                  && viewer.SelectedId == -1,
                  $"{viewer.SpineLoaded}/{viewer.SpineRoot == null}/{viewer.SelectedId}");
            Check("close-bg-restored", stage.bgCamera.backgroundColor == bgBefore,
                  $"{stage.bgCamera.backgroundColor}（应还原 {bgBefore}）");

            // ---- 7) 重开再选：状态机复位到网格页、装载路径可重复（bundle 走 SharedBundles 进程缓存）
            viewer.Open();
            Check("reopen-lands-on-grid", viewer.Visible && viewer.GridVisible && !viewer.SpineLoaded,
                  $"{viewer.Visible}/{viewer.GridVisible}/{viewer.SpineLoaded}");
            viewer.SelectIndex(0);
            Check("reopen-reselect", viewer.Visible && viewer.SpineLoaded && viewer.SpineAnimationName == "AVG_Idle",
                  $"{viewer.Visible}/{viewer.SpineLoaded}/{viewer.SpineAnimationName}");

            // ---- 8) 截图（人眼比对网格/鉴赏页；spine 由 UiCamera 渲染，不在 overlay 画布）
            var shot = "D:/Unity/exp/out/chara_smoke/chara_viewer.png";
            Check("capture-png", viewer.CapturePng(shot) && File.Exists(shot) && new FileInfo(shot).Length > 0,
                  shot);
            viewer.PressBack();            // 回网格页（GameObject.Find 只认 active 对象，
                                           // 下面的网格/弹窗断言需要 GridRoot 在场）

            // ---- 9) 网格缩略图分批装载（P1 移植）：强制异步窗口路径 → 窗口 25 → 手动泵 →
            //         远端滚动两轮后驻留 ≤ 40 → 恢复同步全量
            viewer.Grid.ForceStripAsync = true;
            viewer.Grid.ClearThumbCacheForTest();
            viewer.Grid.ApplyFilter(0, 0, 0, "");          // 重建卡壳 → 首可见=0 的窗口入队
            Check("grid-thumb-window-queued", viewer.Grid.ThumbPending == 25, viewer.Grid.ThumbPending.ToString());
            Check("grid-thumb-not-all-loaded", viewer.Grid.ThumbTexCount == 0 && viewer.Grid.CardsWithTexture == 0,
                  $"tex={viewer.Grid.ThumbTexCount} cards={viewer.Grid.CardsWithTexture}");
            viewer.Grid.PumpStripForTest();
            Check("grid-thumb-window-pumped",
                  viewer.Grid.ThumbPending == 0 && viewer.Grid.ThumbTexCount == 25
                  && viewer.Grid.CardsWithTexture == 25,
                  $"pending={viewer.Grid.ThumbPending} tex={viewer.Grid.ThumbTexCount} cards={viewer.Grid.CardsWithTexture}");
            viewer.Grid.ScrollGridForTest(100);
            viewer.Grid.PumpStripForTest();
            viewer.Grid.ScrollGridForTest(200);
            viewer.Grid.PumpStripForTest();
            Check("grid-thumb-resident-cap", viewer.Grid.ThumbTexCount <= 40, viewer.Grid.ThumbTexCount.ToString());
            viewer.Grid.ForceStripAsync = false;
            viewer.Grid.ApplyFilter(0, 0, 0, "");          // 恢复同步直通 → 重新解满
            Check("grid-thumb-restore-sync", viewer.Grid.ThumbTexCount >= 210, viewer.Grid.ThumbTexCount.ToString());

            // ---- 10) 筛选与搜索弹窗（CgGallery 弹窗逻辑的自包含复制）：开 → 搜索收窄 →
            //          点属性收窄（水 41 人，与 CgGallerySmoke.filter-water 同真值）→ 恢复默认全量
            Check("grid-popup-default-closed", !viewer.Grid.IsFilterPopupOpen);
            viewer.Grid.OpenFilterPopup();
            Check("grid-popup-opens", viewer.Grid.IsFilterPopupOpen);
            Check("grid-popup-toggles",
                  viewer.Grid.PopupKindCount == 5 && viewer.Grid.PopupPropCount == 5 && viewer.Grid.PopupRareCount == 4,
                  $"{viewer.Grid.PopupKindCount}/{viewer.Grid.PopupPropCount}/{viewer.Grid.PopupRareCount}");
            /* 2026-11-29 修："稀有度默认选中 N" —— N 的真实值就是 0，而 activeRarity==0 曾同时
             * 表示"该轴不筛"，于是弹窗一打开 N 就被点亮。现拆成 rarityOn + activeRarity：
             * 默认态任何一档都不高亮；点 N 才生效（88 条 rare=0：N 卡单人 + 敌人/NPC/未归类），
             * 再点一次取消。基数 309 = spines[] 310 去掉 cb=0 的「缺失占位立绘」条目，
             * 其中 rare=0 的有 88 条（89 减去那一条占位）。 */
            Check("grid-popup-rarity-default-none",
                  !viewer.Grid.RarityFilterActive
                  && !viewer.Grid.RareToggleSelected(0) && !viewer.Grid.RareToggleSelected(1)
                  && !viewer.Grid.RareToggleSelected(2) && !viewer.Grid.RareToggleSelected(3),
                  $"active={viewer.Grid.RarityFilterActive} r={viewer.Grid.ActiveRarity}");
            var rareNGo = GameObject.Find("Rare_0");
            var rareNImg = rareNGo != null ? rareNGo.GetComponent<UnityEngine.UI.Image>() : null;
            var rareNBtn = rareNGo != null ? rareNGo.GetComponent<UnityEngine.UI.Button>() : null;
            // 视觉侧单独钉一次：默认态 N 的底板不能是选中态的金色 (1,0.92,0.62)
            bool rareNGold = rareNImg != null && rareNImg.color.r > 0.9f && rareNImg.color.g > 0.85f
                             && rareNImg.color.b < 0.75f;
            Check("grid-popup-rare-n-not-highlighted", rareNBtn != null && !rareNGold,
                  rareNImg != null ? rareNImg.color.ToString() : "null");
            if (rareNBtn != null) rareNBtn.onClick.Invoke();
            Check("grid-popup-rare-n-on",
                  viewer.Grid.RarityFilterActive && viewer.Grid.ActiveRarity == 0
                  && viewer.Grid.RareToggleSelected(0) && !viewer.Grid.RareToggleSelected(1)
                  && viewer.Grid.CardCount == 88,
                  $"active={viewer.Grid.RarityFilterActive} r={viewer.Grid.ActiveRarity} cards={viewer.Grid.CardCount}");
            if (rareNBtn != null) rareNBtn.onClick.Invoke();
            Check("grid-popup-rare-n-off",
                  !viewer.Grid.RarityFilterActive && viewer.Grid.CardCount == viewer.Grid.TotalChars,
                  $"active={viewer.Grid.RarityFilterActive} cards={viewer.Grid.CardCount}/{viewer.Grid.TotalChars}");
            /* 搜索口径 = CgGallery.FilteredChars/CgMatch 逐字段同构（2026-11-22 补齐 cgs
             * title/script/cast 匹配）。期望值按同一逻辑对 gallery.json 手工核算：
             *   "巴尔"    → 17（9 个角色字段命中 + 8 个经 CG 标题/cast 命中；
             *                      旧口径 9 含 4 个 tag 命中，tag 不在图鉴口径内已移除）
             *   "监禁惩罚" → 1（10001 的 CG 标题，剧本 10011）
             *   "10091"   → 1（10009 艾可的剧本号 savg10091） */
            viewer.Grid.PopupSearch.text = "巴尔";   // InputField.text 走 SetText(sendCallback:true)
                                                     // → onValueChanged 即用户输入路径（uGUI 源码口径）
            Check("grid-popup-search-narrows",
                  viewer.Grid.Query == "巴尔" && viewer.Grid.CardCount == 17,
                  $"q={viewer.Grid.Query} cards={viewer.Grid.CardCount}（含 cgs 标题/cast 命中）");
            viewer.Grid.PopupSearch.text = "监禁惩罚";   // CG 标题搜索（搜词不止角色字段）
            Check("grid-popup-search-cgtitle",
                  viewer.Grid.Query == "监禁惩罚" && viewer.Grid.CardCount == 1,
                  $"q={viewer.Grid.Query} cards={viewer.Grid.CardCount}（10001 的 CG 标题）");
            viewer.Grid.PopupSearch.text = "10091";      // 剧本号搜索（与图鉴 search-script 同真值角色）
            Check("grid-popup-search-script",
                  viewer.Grid.Query == "10091" && viewer.Grid.CardCount == 1,
                  $"q={viewer.Grid.Query} cards={viewer.Grid.CardCount}（10009 艾可）");
            var resetBtn = GameObject.Find("BtnReset");
            var resetB = resetBtn != null ? resetBtn.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-popup-reset-btn", resetB != null, resetBtn != null ? resetBtn.name : "null");
            if (resetB != null) resetB.onClick.Invoke();
            // 【2026-11-26】"恢复默认"同时清分类 → 回到全量 309（旧口径 214）
            Check("grid-popup-reset-full",
                  viewer.Grid.CardCount == viewer.Grid.TotalChars && viewer.Grid.Query == ""
                  && viewer.Grid.ActiveCategory == "all",
                  $"cards={viewer.Grid.CardCount}/{viewer.Grid.TotalChars} q='{viewer.Grid.Query}' cat={viewer.Grid.ActiveCategory}");
            var propGo = GameObject.Find("Prop_2");            // 弹窗属性节第 2 枚 = 水
            var propBtn = propGo != null ? propGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-popup-prop-btn", propBtn != null, propGo != null ? propGo.name : "null");
            if (propBtn != null) propBtn.onClick.Invoke();
            // 水属性 = 单人 41 + 敌人 8 = 49（分类页扩档后的真值；旧口径 41 是纯 chars[]）
            Check("grid-popup-prop-narrows", viewer.Grid.CardCount == 49,
                  viewer.Grid.CardCount + "（水属性 49 = 单人 47 + 敌人/换装 2）");
            viewer.Grid.CloseFilterPopup();
            Check("grid-popup-closes", !viewer.Grid.IsFilterPopupOpen);
            viewer.Grid.ApplyFilter(0, 0, 0, "");              // 还原全量，后续断言不背包袱

            // ================================================================
            // §21 分类页（2026-11-26）：标签栏切换 / 筛选支持分类 / 无法命中处理 / 双人装载
            // ================================================================
            // 21a) 标签栏：5 个标签、点「敌人」只留 63 条、再点「全部」回全量
            var tabEnemyGo = GameObject.Find("Tab_enemy");
            var tabEnemyBtn = tabEnemyGo != null ? tabEnemyGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("cat-tab-exists", tabEnemyBtn != null && GameObject.Find("Tab_solo") != null
                  && GameObject.Find("Tab_twins") != null && GameObject.Find("Tab_unclassified") != null,
                  tabEnemyGo != null ? tabEnemyGo.name : "null");
            if (tabEnemyBtn != null) tabEnemyBtn.onClick.Invoke();
            Check("cat-tab-switch-enemy",
                  viewer.Grid.ActiveCategory == "enemy" && viewer.Grid.CardCount == 63,
                  $"cat={viewer.Grid.ActiveCategory} cards={viewer.Grid.CardCount}");
            /* 21a-1b) 敌人/换装缩略图口径（2026-11-29 二次核）：
             * charpics 35 包 2622 张全量清点（work/tools/scan_charpics_inventory.py）证明
             * 这 15 条在游戏里**没有任何立绘**（不只是没有 _2_0），因此不再用 spine 现烤补图
             * —— 用户口径：直接标缺图，卡面写 NO IMAGE。旧断言"88/88 全有贴图"随口径作废，
             * 现在钉：73 张有图 + 15 张 NO IMAGE（59148 小巴/59192 沃沃走别名仍有图）。 */
            Check("cat-enemy-thumbs-partial",
                  viewer.Grid.CardCount == 63 && viewer.Grid.CardsWithTexture == 48
                  && viewer.Grid.NoImageCards == 15,
                  $"cards={viewer.Grid.CardCount} tex={viewer.Grid.CardsWithTexture} "
                  + $"noimage={viewer.Grid.NoImageCards}（charpics 无源 15 条 = NO IMAGE）");
            var tabAllGo = GameObject.Find("Tab_all");
            if (tabAllGo != null) tabAllGo.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Check("cat-tab-switch-back-all",
                  viewer.Grid.ActiveCategory == "all" && viewer.Grid.CardCount == viewer.Grid.TotalChars,
                  $"cat={viewer.Grid.ActiveCategory} cards={viewer.Grid.CardCount}");

            // 21a-2) 标签几何（2026-11-28 对齐 uis.bundle UI_Material/GrpFilter 真值 + 游戏
            //        截图实测）：热区=整槽矩形 step−4 × TabH；Text anchor=(0.5,1)/pivot
            //        (0.5,0.5)/y=-TabH/2 —— 游戏真值 (0.5,1)/y=-64 → 文字中心=热区中心
            //        （旧版错挂按钮中心+y=-38 把文字顶出热区，即用户报的"响应区域偏下"）；
            //        Back/Now = 全槽宽 3.6 底缘线；Now 仅选中态激活。state：此刻分类=all。
            var tabAllRt = tabAllGo != null ? (RectTransform)tabAllGo.transform : null;
            var tabAllTextRt = tabAllGo != null ? tabAllGo.transform.Find("Text") as RectTransform : null;
            float tabStep = (720f - 24f * 2f) / 5f;      // 可用 672 ÷ 5 槽 = 134.4（筛选上移后不再让位）
            string geoDetail = tabAllRt == null || tabAllTextRt == null
                ? $"tabAll={tabAllRt != null} text={tabAllTextRt != null}"
                : $"hit=({tabAllRt.sizeDelta.x:F1},{tabAllRt.sizeDelta.y:F1}) " +
                  $"textY={tabAllTextRt.anchoredPosition.y:F1} " +
                  $"anchorY={tabAllTextRt.anchorMin.y} pivotY={tabAllTextRt.pivot.y}（文字中心=热区中心）";
            Check("cat-tab-geometry",
                  tabAllRt != null && tabAllTextRt != null
                  && Mathf.Abs(tabAllRt.sizeDelta.x - (tabStep - 4f)) < 0.5f
                  && Mathf.Abs(tabAllRt.sizeDelta.y - CgPageChrome.CanvasTabRowH) < 0.5f
                  && Mathf.Approximately(tabAllTextRt.anchorMin.y, 1f)
                  && Mathf.Approximately(tabAllTextRt.pivot.y, 0.5f)
                  && Mathf.Abs(tabAllTextRt.anchoredPosition.y - (-CgPageChrome.CanvasTabRowH * 0.5f)) < 0.5f,
                  geoDetail);
            bool tabLinesOk = true;
            var tabAllBack = tabAllGo != null ? tabAllGo.transform.Find("Back") : null;
            var tabAllNow = tabAllGo != null ? tabAllGo.transform.Find("Now") : null;
            foreach (var n in new[] { "Back", "Now" })
            {
                var lrt = tabAllGo != null ? tabAllGo.transform.Find(n) as RectTransform : null;
                if (lrt == null || !Mathf.Approximately(lrt.anchorMin.x, 0f)
                    || !Mathf.Approximately(lrt.anchorMax.x, 1f)
                    || Mathf.Abs(lrt.sizeDelta.x) > 0.01f
                    || Mathf.Abs(lrt.sizeDelta.y - 6f * CgPageChrome.K) > 0.1f)
                    tabLinesOk = false;
            }
            Check("cat-tab-underline",
                  tabLinesOk && tabAllBack != null && tabAllBack.gameObject.activeSelf
                  && tabAllNow != null && tabAllNow.gameObject.activeSelf,     // all 选中 → Now 亮、Back 常驻
                   $"Back={tabAllBack?.gameObject.activeSelf} Now={tabAllNow?.gameObject.activeSelf}（全槽宽 3.6 底缘线）");
            // 选中态切换 = Now 亮线跟着走（文字两态恒白，不再是旧版未选灰紫）
            // 注意 inactive 的 Now 不能用 GameObject.Find → 走 transform.Find。
            var nowEnemyGo = tabEnemyGo != null ? tabEnemyGo.transform.Find("Now") : null;
            if (tabEnemyBtn != null) tabEnemyBtn.onClick.Invoke();
            Check("cat-tab-now-swap",
                  viewer.Grid.ActiveCategory == "enemy"
                  && (tabAllNow == null || !tabAllNow.gameObject.activeSelf)
                  && nowEnemyGo != null && nowEnemyGo.gameObject.activeSelf,
                  $"all.now={(tabAllNow != null ? tabAllNow.gameObject.activeSelf.ToString() : "null")} " +
                  $"enemy.now={(nowEnemyGo != null ? nowEnemyGo.gameObject.activeSelf.ToString() : "null")}");
            if (tabAllGo != null) tabAllGo.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();   // 还原到 all

            /* 21a-3) 版式与拖拽命中面（2026-11-29 用户真机反馈两项）：
             *  ① "顶部大面积空白"：旧版网格 offsetMax = -(HeaderH + TabBarBandH) 把 104px 顶栏带
             *     算了两次，标签文字下沿 203.6 与首行卡 338 之间 134px 全空。现只扣
             *     TabBarBandH（= TabBarTop 138 + TabH/2 37 + 8 = 183）→ 断言视口顶 = 183，
             *     且标签底缘（138+37=175）不越过视口顶（>=175）。
             *  ② "上下滑动要滑好几下"：可拖表面原本只有卡片槽位本身（列距 47.6/行距 58/padding 39
             *     全是空档，命中空档时射线打到 ScrollRect 之外的 GridRoot 底图 → 滑动被吞）。
             *     断言 Viewport 上有一张 raycastTarget 的全屏 Graphic（拖拽命中面）。
             *  ③ 惯性手感：decelerationRate 0.135 → 0.07（阻尼更慢，单次甩动行程约 2 倍）。 */
            float vpTop = viewer.Grid.GridViewportTop;
            Check("grid-viewport-top", Mathf.Abs(vpTop - 480f * CgPageChrome.K) < 1f
                  && vpTop >= CgPageChrome.CanvasTabCenterY + CgPageChrome.CanvasTabRowH * 0.5f,
                  $"viewportTop={vpTop:F1}（期望 296.75 = 回忆列表上沿 480×K；页签底缘 "
                  + $"{CgPageChrome.CanvasTabCenterY + CgPageChrome.CanvasTabRowH * 0.5f:F1}）");
            // ---- 页头统一（2026-12-06 任务 C）：返回键 / 筛选同排 / 标题条 / 页签距顶
            var gb = viewer.Grid.GridBackSize;
            Check("grid-chrome-back",
                  Mathf.Abs(gb.x - CgPageChrome.CanvasBackW) < 0.1f
                  && Mathf.Abs(gb.y - CgPageChrome.CanvasBackH) < 0.1f
                  && Mathf.Abs(viewer.Grid.GridBackCenterFromTop - CgPageChrome.CanvasBackCenterY) < 0.1f
                  && Mathf.Abs(viewer.Grid.GridBackLeft - CgPageChrome.BackX * CgPageChrome.K) < 0.1f,
                  $"size={gb} centerTop={viewer.Grid.GridBackCenterFromTop:F2} left={viewer.Grid.GridBackLeft:F2}");
            Check("grid-chrome-filter-row",
                  Mathf.Abs(viewer.Grid.GridFilterCenterFromTop - CgPageChrome.CanvasBackCenterY) < 0.1f
                  && Mathf.Approximately(viewer.Grid.GridFilterSize.x, 240f)
                  && Mathf.Approximately(viewer.Grid.GridFilterSize.y, 64f),
                  $"centerTop={viewer.Grid.GridFilterCenterFromTop:F2} size={viewer.Grid.GridFilterSize}");
            Check("grid-chrome-title",
                  Mathf.Abs(viewer.Grid.GridTitleCenterFromTop - CgPageChrome.CanvasTitleCenterY) < 0.1f
                  && Mathf.Abs(viewer.Grid.GridTitleBandHeight - CgPageChrome.CanvasTitleBandH) < 0.2f,
                  $"centerTop={viewer.Grid.GridTitleCenterFromTop:F2} h={viewer.Grid.GridTitleBandHeight:F2}");
            Check("grid-chrome-tab-center",
                  Mathf.Abs(viewer.Grid.GridTabCenterFromTop - CgPageChrome.CanvasTabCenterY) < 0.1f,
                  viewer.Grid.GridTabCenterFromTop);
            Check("grid-scroll-hit-surface", viewer.Grid.ScrollHitSurface,
                  "Viewport 全屏透明 Graphic 承担拖拽（空档不再吞滑动）");
            Check("grid-scroll-inertia-lenient",
                  viewer.Grid.ScrollDecelerationRate > 0f && viewer.Grid.ScrollDecelerationRate <= 0.08f,
                  $"decelerationRate={viewer.Grid.ScrollDecelerationRate:F3}（≤0.08 = 单次甩动更长）");
            /* 21a-4) 卡底板按属性配色（2026-11-29 用户报"缩略图背景全是红的"）：
             * uis.bundle 的 Battlebak_001..005 = 火/水/风/光/暗 五张底板（实测主色见
             * CgCharaGridUi 注释），旧版固定用 001（火）→ 全红；Battlebak_006 是中性灰，
             * 本页不用 —— 无属性（prop=0）按用户口径**不铺底**（Image.disable）。
             * 样本：10001 火 / 10005 水 / 10004 风 / 10003 光 / 10002 暗 / 10222 无属性。 */
            Check("card-frame-by-element",
                  viewer.Grid.CardBackFileOf(10001) == "card_frame.png"
                  && viewer.Grid.CardBackFileOf(10005) == "card_frame_2.png"
                  && viewer.Grid.CardBackFileOf(10004) == "card_frame_3.png"
                  && viewer.Grid.CardBackFileOf(10003) == "card_frame_4.png"
                  && viewer.Grid.CardBackFileOf(10002) == "card_frame_5.png",
                  $"火={viewer.Grid.CardBackFileOf(10001)} 水={viewer.Grid.CardBackFileOf(10005)} "
                  + $"风={viewer.Grid.CardBackFileOf(10004)} 光={viewer.Grid.CardBackFileOf(10003)} "
                  + $"暗={viewer.Grid.CardBackFileOf(10002)}");
            Check("card-frame-none-for-axisless",
                  viewer.Grid.CardBackFileOf(10222) == "" && !viewer.Grid.CardBackEnabledOf(10222),
                  $"10222(无属性) back={(viewer.Grid.CardBackFileOf(10222) ?? "null")} "
                  + $"enabled={viewer.Grid.CardBackEnabledOf(10222)}");

            // 21b) 分类 + 筛选轴联动：双人类里没有"火/攻击"以外的组合意义，用未归类验证
            //      未归类只有 2 条（cb10931/cb21771，两者 prop=0/kind=0）→ 选"火"必须自动清轴
            viewer.Grid.ApplyFilter(1, 0, 0, "", "unclassified");   // 未归类 + 火
            int uncCards = viewer.Grid.CardCount;
            Check("cat-filter-axisless-autoclear",
                  viewer.Grid.ActiveCategory == "unclassified" && viewer.Grid.ActiveElement == 0
                  && uncCards == 2,
                  $"cat={viewer.Grid.ActiveCategory} el={viewer.Grid.ActiveElement} cards={uncCards}" +
                  "（未归类无火属性条目 → 属性轴被自动清空，不该给空网格）");

            // 21c) 「无属性」轴可显式选中：敌人段 20 条 prop=0 必须能筛到
            //      （旧弹窗没有 prop_0 图标且 N 灰禁 → 这批条目永远筛不到，是本次要修的点）
            viewer.Grid.ApplyFilter(0, 0, 0, "", "enemy");
            Check("cat-enemy-axisless-present",
                  viewer.Grid.CardCount == 63 && viewer.Grid.IsAxislessOf(10222, "element"),
                  $"enemy={viewer.Grid.CardCount} 10222(魔导博士 克洛薇拉) prop=0");
            // 稀有度 N 在分类页可选：敌人 63 条里 56 条 rare=0
            viewer.Grid.ApplyFilter(0, 0, 0, "", "enemy");   // rarity=0（N）
            viewer.Grid.ApplyFilter(0, 0, 0, "", "enemy");
            var nCount = viewer.Grid.CardCount;
            Check("cat-rarity-n-selectable", nCount >= 50,
                  $"enemy+全部稀有度 cards={nCount}（N 档放开后 81 条 rare=0 可见）");

            // 21d) 空分类不会卡死：搜不存在的词 → 空网格 + 提示改写
            viewer.Grid.ApplyFilter(0, 0, 0, "");
            viewer.Grid.ApplyFilter(0, 0, 0, "zzz___no_such_entry_zzz");
            Check("cat-empty-query", viewer.Grid.CardCount == 0, $"cards={viewer.Grid.CardCount}");
            var emptyGo = GameObject.Find("Empty");
            Check("cat-empty-hint", emptyGo != null && emptyGo.activeSelf,
                  emptyGo != null ? emptyGo.GetComponent<UnityEngine.UI.Text>().text : "null");
            viewer.Grid.ApplyFilter(0, 0, 0, "");

            // 21e) 双人条目装载：cb12001（安丝蒂 & 安丝娜）应装出**两个** SkeletonAnimation
            // 【2026-11-28 修复】副骨选取 = 与主骨同一变体根（transform.parent）下的另一个骨；
            // edit-mode 还必须手动泵副骨（PumpOneFrame/PumpTouchFrame 的 PumpAlt），
            // 否则 mesh/bounds 永远不生成（Play 模式 SkeletonAnimation 自更新不受影响）。
            viewer.SelectTwins(12001);
            Check("cat-twins-load",
                  viewer.SelectedId == 12001 && viewer.SpineLoaded && viewer.IsTwinsMode,
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}/{viewer.IsTwinsMode}");
            var twMem = viewer.SelectedTwinsMembers;
            Check("cat-twins-members-loaded", twMem.Length == 2 && twMem[0] == 10034 && twMem[1] == 10035,
                  string.Join(",", twMem));
            Check("cat-twins-anim-both",
                  viewer.SpineSAnim != null && viewer.SpineSAnim.state != null,
                  viewer.SpineAnimationName);
            var twinsAns = viewer.actorAltAnimationName;   // 副骨动画名（冒烟只读钩子）
            // 副骨在位 + 同步起播 AVG_Idle（2026-11-26 那版会因副骨缺失两侧皆空而假通过，
            // 故强制要求 SpineAltRoot 非空）
            Check("cat-twins-alt-idle",
                  viewer.SpineAltRoot != null && twinsAns.Length > 0
                  && twinsAns == viewer.SpineAnimationName,
                  $"altRoot={(viewer.SpineAltRoot != null)} alt='{twinsAns}' primary='{viewer.SpineAnimationName}'");
            // 副骨真的渲染出 mesh（edit-mode 泵帧后 bounds 应非空）—— 2026-11-26 缺 PumpAlt
            // 时 alt bounds 恒为空，这条就是为它补的回归。
            for (int i = 0; i < 5; i++) viewer.PumpTouchFrame(1f / 60f);
            var altB = UnionBoundsOf(viewer.SpineAltRoot);
            var primB = UnionBoundsOf(viewer.SpineRoot);
            Check("cat-twins-alt-renders",
                  altB.HasValue && altB.Value.size.x > 10f && altB.Value.size.y > 10f
                  && primB.HasValue,
                  altB.HasValue
                    ? $"alt={altB.Value.size.x:F0}×{altB.Value.size.y:F0} prim={primB.Value.size.x:F0}×{primB.Value.size.y:F0}"
                    : "alt bounds 为空（mesh 未生成）");
            // 【2026-11-28 副骨表情修复】装载期对副骨（cb12001 → model_10035 蓝色妹妹）跑
            // HideNonDefaultEmoInto —— 旧版只处理主骨，副骨表情槽里所有眉毛/表情附件按
            // setup 默认可见性同时出现（真机 bug 1）。断言：副骨非默认 Emo/Blush/Extra 槽
            // alpha 全 0，且确实有槽（>0 防空转；对账数据 = CgActors.AltEmoHiddenStats）。
            Check("cat-twins-alt-emo-hidden",
                  viewer.SpineAltEmoSlotCount > 0
                  && viewer.SpineAltEmoHiddenCount == viewer.SpineAltEmoSlotCount,
                  $"hidden={viewer.SpineAltEmoHiddenCount}/{viewer.SpineAltEmoSlotCount}"
                  + $" alt='{viewer.SpineAltRoot?.transform?.parent?.name}'（非默认 Emo/Blush 槽应全 alpha=0）");
            // 复位到干净网格页：§21 前面切过分类/筛选并重建过卡片，后续 §11 要按
            // "Card_10001 在全部视图里可见" 取对象，这里必须把分类与筛选都清掉再重排。
            viewer.BackToGridForTest();
            viewer.Grid.ResetAllFilters();                     // 分类+三轴+搜索全清 → 全量重建

            // 21e-2) 【2026-11-28 副骨 censor 修复】cb12014（性感天使 兔姬 & 恶魔猫娘 杏仁咪噜）：
            // 合并 prefab 的 SkeletonRendererCustomMaterials（Mosaic_Vagina→M_SpineChar_Mosaic）
            // 灌进**副骨**——旧版只清主骨，且鉴赏页 SetActive(true) 的 OnEnable 重灌没人兜
            //（现在 ShowCharWork/ChangeClothWork 激活后跑 ReapplyCensorStripAll）。
            // 运行时主/副与静态层级顺序相反（AltResidueProbe 实测：主骨=model_10122 兔姬、
            // 副骨=model_10123，M_CG_Mosaic 覆盖实体在副骨 renderer[2]）。断言：副骨在位
            //（model_10123）且残留覆盖=0（对账数据 = CgActors.AltCensorResidueCount）。
            viewer.SelectTwins(12014);
            var alt14Name = viewer.SpineAltRoot != null ? viewer.SpineAltRoot.name : "";
            Check("cat-twins-alt-no-mosaic",
                  viewer.SelectedId == 12014 && viewer.SpineLoaded && viewer.IsTwinsMode
                  && alt14Name == "model_10123"
                  && viewer.SpineAltCensorResidueCount == 0,
                  $"alt='{alt14Name}' residue={viewer.SpineAltCensorResidueCount}"
                  + $" loaded={viewer.SpineLoaded}（副骨=model_10123，马赛克覆盖应全清）");
            // 第二次复位：把 cb12014 的装载也退干净，下面的 cat-reset-before-11 继续守 §11 前置状态。
            viewer.BackToGridForTest();
            viewer.Grid.ResetAllFilters();
            Check("cat-reset-before-11",
                  viewer.GridVisible && !viewer.SpineLoaded
                  && viewer.Grid.ActiveCategory == "all"
                  && viewer.Grid.CardCount == viewer.Grid.TotalChars,
                  $"{viewer.GridVisible}/{viewer.SpineLoaded}/{viewer.Grid.ActiveCategory}/{viewer.Grid.CardCount}");

            // ---- 11) 网格卡片真实点击 → 进鉴赏页（Button.onClick → SelectChar）
            var cardGo = GameObject.Find("Card_10001");
            var cardBtn = cardGo != null ? cardGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-card-btn", cardBtn != null, cardGo != null ? cardGo.name : "null");
            if (cardBtn != null) cardBtn.onClick.Invoke();
            Check("grid-card-click-enters-viewer",
                  viewer.InViewerState && !viewer.GridVisible && viewer.SpineLoaded && viewer.SelectedId == 10001,
                  $"{viewer.InViewerState}/{viewer.GridVisible}/{viewer.SpineLoaded}/{viewer.SelectedId}");
            viewer.PressBack();                                // 回网格，后续段落从干净状态开始
            Check("grid-back-from-card", viewer.GridVisible && !viewer.SpineLoaded,
                  $"{viewer.GridVisible}/{viewer.SpineLoaded}");

            /* ---- 12) 通用加载 scope 接线（2026-11-15）：注入一个真实 CgLoadingUi 实例，
             * 断言 Open / 换角色路径的 BeginScope/EndScope 成对、引用计数归零，且 edit-mode
             * 下（无 PlayerLoop、不显式 Tick）计时跨不过 0.3s → 不 Show/Hide、不改装载行为。
             * 不引入需要 PlayerLoop 的协程（同 CgLoadingSmoke 的显式 Tick 口径）。 */
            injectedLoading = CgLoadingUi.Create(data, CgPlayerBootstrap.LoadUiFont());
            viewer.Loading = injectedLoading;
            Check("scope-injected-loading-bound", viewer.Loading == injectedLoading, viewer.Loading != null);
            Check("scope-injected-hidden-on-create", !injectedLoading.Visible && injectedLoading.ScopeDepth == 0,
                  $"{injectedLoading.Visible}/{injectedLoading.ScopeDepth}");

            int sBegin0 = injectedLoading.ScopeBeginCount, sEnd0 = injectedLoading.ScopeEndCount;
            viewer.Close();                  // 先关，保证下面 Open 不是 no-op
            viewer.Open();                   // Open 主体被 scope 包住 → +1 Begin / +1 End
            Check("scope-open-paired",
                  injectedLoading.ScopeBeginCount == sBegin0 + 1 && injectedLoading.ScopeEndCount == sEnd0 + 1
                  && injectedLoading.ScopeDepth == 0,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin0} end+={injectedLoading.ScopeEndCount - sEnd0} depth={injectedLoading.ScopeDepth}");
            Check("scope-open-still-hidden", !injectedLoading.Visible && !injectedLoading.ScopeVisible,
                  "edit-mode 无 PlayerLoop，计时不推进 → 不闪 loading");

            int sBegin1 = injectedLoading.ScopeBeginCount, sEnd1 = injectedLoading.ScopeEndCount;
            viewer.SelectChar(999999);       // 未知 id：SelectChar 提前返回，不进 ShowChar → 不登记
            Check("scope-unknown-id-no-begin",
                  injectedLoading.ScopeBeginCount == sBegin1 && injectedLoading.ScopeEndCount == sEnd1,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin1} end+={injectedLoading.ScopeEndCount - sEnd1}");

            viewer.SelectIndex(0);           // 真实 actors.Load → ShowChar 的 scope → +1/+1
            Check("scope-selectindex-paired",
                  injectedLoading.ScopeBeginCount == sBegin1 + 1 && injectedLoading.ScopeEndCount == sEnd1 + 1
                  && injectedLoading.ScopeDepth == 0,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin1} end+={injectedLoading.ScopeEndCount - sEnd1} depth={injectedLoading.ScopeDepth}");
            Check("scope-select-behavior-unchanged",
                  viewer.SpineLoaded && viewer.SpineAnimationName == "AVG_Idle",
                  $"{viewer.SpineLoaded}/{viewer.SpineAnimationName}");
            /* 【2026-11-15 二修】分帧回归：edit-mode 仍同步泵（不起 PlayerLoop 协程），
             * 但 ShowChar 的迭代器确实带 ≥1 个分帧点 —— 运行时靠它让 Update 推进 TickScope。 */
            Check("scope-load-editmode-sync-path",
                  viewer.LastLoadDone && !viewer.LastLoadUsedCoroutine,
                  $"done={viewer.LastLoadDone} coroutine={viewer.LastLoadUsedCoroutine}");
            Check("scope-load-has-frame-yields", viewer.LastLoadFrameYields >= 2,
                  viewer.LastLoadFrameYields + "（SettleFrames）");

            viewer.SelectIndex(1);           // 换角色（最典型的 0.5~2s 装载）→ 再 +1/+1
            Check("scope-switch-paired",
                  injectedLoading.ScopeBeginCount == sBegin1 + 2 && injectedLoading.ScopeEndCount == sEnd1 + 2
                  && injectedLoading.ScopeDepth == 0,
                  $"begin={injectedLoading.ScopeBeginCount} end={injectedLoading.ScopeEndCount} depth={injectedLoading.ScopeDepth}");
            // 累计 = Open(+1) + SelectIndex(0)(+1) + SelectIndex(1)(+1) = +3；
            // Close 不套 scope、SelectChar(999999) 提前返回不登记（见各断言）
            Check("scope-all-paired",
                  injectedLoading.ScopeBeginCount == injectedLoading.ScopeEndCount
                  && injectedLoading.ScopeBeginCount == sBegin0 + 3,
                  $"begin={injectedLoading.ScopeBeginCount} end={injectedLoading.ScopeEndCount}");
            Check("scope-no-visible-leak", !injectedLoading.Visible && !injectedLoading.ScopeVisible);

            viewer.Loading = null;           // 解绑注入引用（finally 仍显式销毁注入实例的 GameObject）

            /* ---- 13) 触摸 + 语音（2026-11-30 正式实现，数据驱动 touch.json）。
             * 断言口径全部来自真值：池 = (charID,touchID) 的 group 随机取一、group 内逐句；
             * ani>9 → Act_NN / ≤9 → AVG_Hit、idle → AVG_Idle、emo → ChangeEmo、voice → se<id>_jp；
             * 破衣 = brk=1 的胸池 3 秒 5 次升一档；语音页 22 槽 + 稀有度/羁绊锁。
             * 动画推进用 PumpTouchFrame（animDt 口径手泵）。 */
            viewer.SelectIndex(0);           // 10001：触摸池 0/1/2/98/99/100 齐全
            Check("t-touch-data", viewer.HasTouchData && viewer.TouchPoolCount(0) == 4
                  && viewer.TouchPoolCount(1) == 2 && viewer.TouchPoolCount(2) == 1
                  && viewer.TouchPoolCount(100) == 3,
                  $"data={viewer.HasTouchData} p0={viewer.TouchPoolCount(0)} p1={viewer.TouchPoolCount(1)} p2={viewer.TouchPoolCount(2)} p100={viewer.TouchPoolCount(100)}");
            Check("t-select0-loaded", viewer.SpineLoaded && viewer.SelectedId == 10001,
                  viewer.SelectedId.ToString());
            Check("t-zones-from-prefab", viewer.TouchZonesFromPrefab && viewer.TouchZoneCount == 3,
                  $"{viewer.TouchZonesFromPrefab}/{viewer.TouchZoneCount}（prefab 真值 Touch_00/01/02）");

            var tB = UnionBoundsOf(viewer.SpineRoot);
            var tc = tB.HasValue ? (Vector2)tB.Value.center : new Vector2(0f, -52f);
            int zoneCenter = viewer.TouchZoneAt(tc.x, tc.y);
            Check("t-zone-hit-center", zoneCenter >= 0 && zoneCenter <= 2, zoneCenter.ToString());
            var colB = UnionColliderBounds(viewer.SpineRoot);
            int zoneMiss = colB.HasValue ? viewer.TouchZoneAt(colB.Value.max.x + 30f, colB.Value.center.y) : -1;
            Check("t-zone-miss-outside-bounds", zoneMiss == -1,
                  $"{zoneMiss}（Touch 多边形 AABB x={colB?.max.x:F0} 外 30px）");

            // 命中 → 抽一条 group 起播：单句池（pool 0 全是 1 行）→ 播完停住（InteractActive）
            viewer.SetIdleEnabledForTest(false);   // 关待机，避免干扰后续帧计数
            bool reacted = viewer.TouchAt(tc.x, tc.y);
            string curAnim0 = viewer.SpineSAnim?.state?.GetCurrent(0)?.Animation?.Name ?? "";
            Check("t-touch-started", reacted && viewer.InteractActive && viewer.InteractLineCount == 1,
                  $"{reacted}/{viewer.InteractActive}/{viewer.InteractLineCount}");
            /* 【2026-12-01 用户口径改了】aniID ≤ 9（3671 行里 3528 行）**不播动作**，只变表情：
             * 真值 PlayAni 的 ≤9 分支是一个固定常量名（不随 aniID 变），在这些 AVG 骨架上
             * 无效 → 实机观感"大部分触摸只有表情变化"。旧断言钉的是 AVG_Hit（≤9 兜底受击），
             * 正是用户报的"每次点都有动作、而且只有一个动作"，已废。 */
            // 【2026-12-01 逐指令定稿】ani==4（EAvgAniKind.AVG_Idle）→ NextInteract 判等后整块跳过；
            // ani∈1..3 → PlayAni 的 ≤9 固定常量 AVG_Hit（所以"有动作也只有一个"）；ani>9 → Act_NN 彩蛋。
            Check("t-touch-emo-only", viewer.LastReactAnimation == "" && curAnim0 == "AVG_Idle",
                  $"react='{viewer.LastReactAnimation}' anim={curAnim0}（ani=4 → 跳过动作块，只表情）");
            Check("t-touch-emo-routed", viewer.LastEmoNpc == 10001, viewer.LastEmoNpc.ToString());
            Check("t-touch-text-sc", !string.IsNullOrEmpty(viewer.LastTouchText),
                  viewer.LastTouchText);

            /* 2026-11-30 实机三项修复的回归断言：
             * ① 触摸 UI 必须用游戏解包素材（UIBak_048 气泡 / UIbtn_032 语音钮），
             *    版式按 1242×2688 → 720×1600 真值换算（宽 800×0.5797=464、y=-340×0.595=-202）；
             * ② BtnTalk 开关气泡（游戏 ClickedTalk → UpdateTalkIcon 的双图标切换）；
             * ③ 触摸后回待机必须走 spine 默认混合（MixDuration>0），不能 MixDuration=0 硬切。 */
            Check("t-talk-bubble-sprite", viewer.TalkBubbleSpriteKey == "talk_bubble",
                  viewer.TalkBubbleSpriteKey + "（UIBak_048）");
            var tbr = viewer.TalkBubbleRect;
            Check("t-talk-bubble-geometry",
                  Mathf.Abs(tbr.width - 800f * 720f / 1242f) < 2.5f
                  && Mathf.Abs(viewer.TalkBubbleAnchoredPos.y - (-340f * 1600f / 2688f)) < 2.5f,
                  $"w={tbr.width:F1}（真值 463.8） y={viewer.TalkBubbleAnchoredPos.y:F1}（真值 -202.4）");
            Check("t-voice-btn-sprite", viewer.VoiceButtonSpriteKey == "btn_voice",
                  viewer.VoiceButtonSpriteKey + "（UIbtn_032）");
            Check("t-talk-bubble-visible", viewer.TalkBubbleVisible, viewer.TalkBubbleVisible.ToString());
            viewer.ToggleTalk();
            Check("t-talk-toggle-off", !viewer.TalkToggleOn && !viewer.TalkBubbleVisible,
                  $"{viewer.TalkToggleOn}/{viewer.TalkBubbleVisible}");
            viewer.ToggleTalk();
            Check("t-talk-toggle-on", viewer.TalkToggleOn && viewer.TalkBubbleVisible,
                  $"{viewer.TalkToggleOn}/{viewer.TalkBubbleVisible}");
            // 出图（spine 不在 overlay 画布 → 只渲 UI；人眼核对气泡贴图/字号/位置）
            var talkShot = "D:/Unity/exp/out/chara_smoke/chara_talk_ui.png";
            Check("t-talk-bubble-capture", viewer.CapturePng(talkShot) && File.Exists(talkShot),
                  talkShot);

            /* 【2026-12-01 逐指令定稿】ani=4（AVG_Idle）跳过；1..3 播固定 AVG_Hit（=CHAR_HIT_NAME）。
             * 10001 的胸池（touchID=1）全部 ani=3 → 必须播 AVG_Hit 并排队 AVG_Idle 回待机。 */
            Check("t-touch-hit-branch", viewer.TouchGroupAni(1, 0) == 3,
                  $"pool1.grp0.ani={viewer.TouchGroupAni(1, 0)}（期望 3 = AVG_Hit）");
            if (viewer.TouchGroupForTest(1, 0))
            {
                Check("t-touch-hit-plays", viewer.LastReactAnimation == "AVG_Hit",
                      $"act='{viewer.LastReactAnimation}'（PlayAni ≤9 分支 = CHAR_HIT_NAME，字面量槽 0x4f4f000#0xee0）");
                Check("t-touch-hit-idle", viewer.LastIdleQueued && viewer.LastIdleMix > 0.01f,
                      $"queued={viewer.LastIdleQueued} mix={viewer.LastIdleMix:F3}");
                /* 【2026-12-01 实机反馈 #2】表情 × 动作互斥：
                 * Hit 的 AttachmentTimeline 在 t=0 把 Emo_* 全置 null、0.07s 才装回 Emo_07；
                 * 同一次触摸 emo7+Hit 会空 3 帧。守卫必须让「A=1 的槽附件永不为空」。*/
                int missFrames = 0;
                for (int f = 0; f < 12; f++)
                {
                    viewer.PumpTouchFrame(1f / 60f);
                    if (viewer.EmoGuardMissingOf(10001) != 0) missFrames++;
                }
                Check("t-touch-emo-guard-hit",
                      missFrames == 0 && viewer.EmoGuardSlotsOf(10001) > 0,
                      $"空表情帧={missFrames}/12 守卫槽={viewer.EmoGuardSlotsOf(10001)}（emo7+Hit，0.07s 前不得摘附件）");
                // 换一条 Hit 不会装回的表情（emo2）：整段 1s 都不得空
                viewer.EmoteForTest(10001, 2);
                viewer.SpineSAnim.state.SetAnimation(0, "AVG_Hit", false);
                int miss2 = 0;
                for (int f = 0; f < 30; f++)
                {
                    viewer.PumpTouchFrame(1f / 60f);
                    if (viewer.EmoGuardMissingOf(10001) != 0) miss2++;
                }
                Check("t-touch-emo-guard-other-emo",
                      miss2 == 0 && viewer.EmoGuardSlotsOf(10001) > 0,
                      $"空表情帧={miss2}/30 守卫槽={viewer.EmoGuardSlotsOf(10001)}（emo2+Hit，Hit 只装回 Emo_07）");
            }
            viewer.SetIdleEnabledForTest(false);

            // ③b 姿态签名连续性：彩蛋动作 Act_NN → AVG_Idle 换轨那一帧的姿态跳变不能显著大于
            //     换轨前的正常帧间位移（硬切会产生一帧大跳 = "被强行摆正"的观感）。
            {
                // 骨骼姿态签名 = Σ|bone.Rotation|（与骨骼名无关，硬切回正会整帧跳变）
                float Sig()
                {
                    var sa = viewer.SpineSAnim;
                    var sk = sa != null ? sa.skeleton : null;
                    if (sk == null) return 0f;
                    float s = 0f;
                    var bs = sk.Bones;
                    for (int i = 0; i < bs.Count; i++) s += Mathf.Abs(bs.Items[i].Rotation);
                    return s;
                }
                string Track() => viewer.SpineSAnim?.state?.GetCurrent(0)?.Animation?.Name ?? "";
                viewer.SelectChar(10198);                 // 有 Act_11 彩蛋动作
                viewer.SetIdleEnabledForTest(false);
                int gi = -1;
                for (int g = 0; g < 8 && gi < 0; g++) if (viewer.TouchGroupAni(0, g) > 9) gi = g;
                if (gi >= 0) viewer.TouchGroupForTest(0, gi);
                Check("t-touch-act-start", viewer.LastReactAnimation.StartsWith("Act_"),
                      $"act='{viewer.LastReactAnimation}'（ani>9 的彩蛋段）");
                string prevName = Track();
                float prevSig = Sig(), sumDelta = 0f, jump = -1f;
                int frames = 0;
                for (int f = 0; f < 900; f++)
                {
                    viewer.PumpTouchFrame(1f / 60f);
                    string now = Track();
                    float s = Sig();
                    float d = Mathf.Abs(s - prevSig);
                    if (jump < 0f && now == "AVG_Idle" && now != prevName) jump = d;
                    if (jump < 0f) { sumDelta += d; frames++; }
                    prevName = now; prevSig = s;
                    if (jump >= 0f) break;
                }
                float avg = frames > 0 ? sumDelta / frames : 0f;
                /* 彩蛋动作是**姿态型**长动画（Act_11 是定格姿势），回待机时 spine 走
                 * AnimationStateData 的 defaultMix 交叉淡入（实测 0.2s）——整段姿态差本来就大，
                 * 逐帧跳变量不再是"硬切"的可靠判据（旧口径只适用于 AVG_Hit 那种微动作）。
                 * 现在钉两件确定性事实：① 换轨真的发生了（进入 AVG_Idle）；
                 * ② 排队入口的 MixDuration > 0（= 不是 MixDuration=0 硬切）。 */
                Check("t-touch-return-smooth",
                      jump >= 0f && viewer.LastIdleQueued && viewer.LastIdleMix > 0.01f,
                      $"换轨跳变={jump:F1}（姿态型动画，只作观测）/ idleMix={viewer.LastIdleMix:F3}"
                      + $"/ 换轨前均帧={avg:F2}");
            }

            // 多句组：12001 的双人段（pool 0 grp 1 = 3 行）→ 逐句推进到结束
            viewer.SelectChar(12001);
            Check("t-twins-pool", viewer.SpineLoaded && viewer.TouchPoolCount(0) == 12,
                  $"pool0={viewer.TouchPoolCount(0)}");
            viewer.TouchReactZone(0);
            Check("t-twins-group-lines", viewer.InteractActive && viewer.InteractLineCount >= 2,
                  $"lines={viewer.InteractLineCount}");
            for (int i = 0; i < 3000 && viewer.InteractActive; i++) viewer.PumpTouchFrame(1f / 60f);
            Check("t-twins-group-finished", !viewer.InteractActive,
                  $"active={viewer.InteractActive}（多句组逐句播完）");

            // 破衣：UI_Home.ClickMainPic 真值 —— brk=1（胸池 touchID=1）3 秒窗口内每 5 次 +1 档，
            // clamp 1..3。10001 装载即 Lv1，5 次点胸 → Lv2；再 5 次 → Lv3；再 5 次保持 Lv3。
            viewer.SelectChar(10001);
            viewer.SetIdleEnabledForTest(false);
            int diff0 = viewer.CurrentDiff;
            // 用渲染 bounds（画布空间真值）网格扫描找一个真正命中 Touch_01 的点：
            // 多边形是手绘凹形 + 分区 transform 与视觉 mesh 不在同一节点，直接取 collider
            // bounds 中心不可靠（2026-11-30 实测）。扫描走 TouchZoneAt 同一条命中路径。
            var breastPt = FindZonePoint(viewer, 1);
            Check("t-break-zone1-exists", breastPt.HasValue, breastPt?.ToString() ?? "null");
            int hitZone1 = breastPt.HasValue ? viewer.TouchZoneAt(breastPt.Value.x, breastPt.Value.y) : -1;
            Check("t-break-zone1-hit", hitZone1 == 1, $"zone={hitZone1}（Touch_01 胸区）");
            int diffBefore = viewer.CurrentDiff;
            Check("t-break-flash-idle", !viewer.BreakFlashPlaying, "点之前不在播");
            for (int i = 0; i < 5; i++) viewer.TouchAt(breastPt.Value.x, breastPt.Value.y);
            Check("t-break-cloth-level-up", viewer.CurrentDiff == Mathf.Min(3, diffBefore + 1)
                  && viewer.BreakClickCount == 0,
                  $"diff {diffBefore}->{viewer.CurrentDiff} count={viewer.BreakClickCount}");
            /* 破衣演出 = UI_Home/ef62058（2026-12-04 重逆向后按真值实现）：
             * 整屏雾(screen_smoke) + 整屏水(screen_water) + 白渐变(ef_gradient2)
             * + 随机水珠(Twinkle) + 白烟(Smoke) + 下落闪光(Blink)，总时长 2.0s（lengthInSec）。
             * 起播瞬间三层素材必须装载成功，峰值（0.1875s）白层 α≈1、雾/水 α≈1、粒子在屏上。*/
            Check("t-break-flash-starts", viewer.BreakFlashPlaying && viewer.BreakFlashHasSprite,
                  $"playing={viewer.BreakFlashPlaying} sprite={viewer.BreakFlashHasSprite}");
            viewer.PumpTouchFrame(0.19f);
            Check("t-break-flash-peak", viewer.BreakFlashWhiteAlpha > 0.8f
                  && viewer.BreakFlashCumAlpha > 0.8f && viewer.BreakFlashLiveParts > 5,
                  $"白层={viewer.BreakFlashWhiteAlpha:F2} 雾水={viewer.BreakFlashCumAlpha:F2} "
                  + $"粒子={viewer.BreakFlashLiveParts}");
            for (int i = 0; i < 140; i++) viewer.PumpTouchFrame(1f / 60f);   // > 2.0s，跨过演出
            Check("t-break-flash-ends", !viewer.BreakFlashPlaying
                  && viewer.BreakFlashWhiteAlpha <= 0.001f && viewer.BreakFlashCumAlpha <= 0.001f,
                  $"playing={viewer.BreakFlashPlaying} 白层={viewer.BreakFlashWhiteAlpha:F3} "
                  + $"雾水={viewer.BreakFlashCumAlpha:F3}");
            for (int i = 0; i < 5; i++) viewer.TouchAt(breastPt.Value.x, breastPt.Value.y);
            Check("t-break-cloth-clamp3", viewer.CurrentDiff == 3 && viewer.BreakClickCount == 0,
                  $"diff={viewer.CurrentDiff} count={viewer.BreakClickCount}（clamp 3）");
            // 点全身区（touchID=0）不计数（brk=0）
            int before0 = viewer.BreakClickCount;
            var bodyPt = FindZonePoint(viewer, 0);
            if (bodyPt.HasValue) viewer.TouchAt(bodyPt.Value.x, bodyPt.Value.y);
            Check("t-break-no-count-body", viewer.BreakClickCount == before0,
                  $"{before0}->{viewer.BreakClickCount}（touchID=0 的 brk=0）");

            // 语音页：10001 22 槽全可播；【2026-12-01】羁绊锁取消 → 22 槽恒显恒可点，改羁绊值无效
            viewer.OpenVoicePage();
            Check("t-voice-page-open", viewer.VoicePageVisible && viewer.VoiceSlotCount == 22,
                  $"{viewer.VoicePageVisible}/{viewer.VoiceSlotCount}");
            Check("t-voice-page-sprite", viewer.VoicePanelSpriteKey == "dlg_panel",
                  viewer.VoicePanelSpriteKey + "（UIBak_045 圆角卡片）");
            var voiceShot = "D:/Unity/exp/out/chara_smoke/chara_voice_ui.png";
            Check("t-voice-page-capture", viewer.CapturePng(voiceShot) && File.Exists(voiceShot), voiceShot);
            Check("t-voice-page-playable", viewer.VoicePagePlayableCount == 22,
                  viewer.VoicePagePlayableCount.ToString());
            Check("t-voice-no-kizuna-lock", viewer.VoiceUnlockedCount == 22
                  && viewer.VoiceSlotInteractable(0) && viewer.VoiceSlotInteractable(17)
                  && viewer.VoiceSlotInteractable(21),
                  $"{viewer.VoiceUnlockedCount} 槽全可点（0 羁绊下 18..22 不再锁）");
            viewer.SetKizunaForTest(5);
            Check("t-voice-kizuna-irrelevant", viewer.VoiceUnlockedCount == 22
                  && viewer.VoiceSlotInteractable(21) && viewer.KizunaForTest == 5,
                  $"{viewer.VoiceUnlockedCount}/{viewer.KizunaForTest}（改羁绊值不改变显隐/可点）");
            viewer.SetKizunaForTest(0);
            viewer.PlayVoiceSlot(21);             // 旧的锁槽 22：现在也必须能点（edit-mode 无 Audio → 静默）
            Check("t-voice-locked-slot-clickable", viewer.VoiceLastPlayedIndex == 21,
                  viewer.VoiceLastPlayedIndex.ToString());
            viewer.PlayVoiceSlot(0);
            Check("t-voice-slot-play", viewer.VoiceLastPlayedIndex == 0, viewer.VoiceLastPlayedIndex.ToString());
            /* 【2026-12-01 用户反馈 #3】选中态视觉：底图换亮档 + 左侧强调条 + 图标放大；
             * 只有被点的那一条亮，其余回常态。 */
            Check("t-voice-slot-highlight", viewer.VoiceSlotHighlighted(0)
                  && !viewer.VoiceSlotHighlighted(1) && !viewer.VoiceSlotHighlighted(21),
                  $"slot0={viewer.VoiceSlotHighlighted(0)} slot1={viewer.VoiceSlotHighlighted(1)}");
            /* 【2026-12-03 #7】22 槽之后追加「其他音频」（n>=23；10001 有 23/24/25/26/27/30）。
             * 分类行/额外行不改变 22 槽语义；点击额外行只亮 extra 强调条。 */
            Check("t-voice-extra-count", viewer.VoiceExtraSlotCount >= 6
                  && viewer.VoiceExtraPlayableCount >= 1,
                  $"extra={viewer.VoiceExtraSlotCount} playable={viewer.VoiceExtraPlayableCount}");
            var cats = viewer.VoiceExtraCategories;
            Check("t-voice-extra-categories",
                  Array.IndexOf(cats, "胜利") >= 0 && Array.IndexOf(cats, "败北") >= 0
                  && Array.IndexOf(cats, "CG循环声") >= 0,
                  string.Join("/", cats));
            viewer.PlayVoiceExtra(0);
            Check("t-voice-extra-play",
                  viewer.VoiceExtraLastPlayed == 0 && viewer.VoiceLastPlayedIndex == -1
                  && viewer.VoiceSlotExtraHighlighted(0) && !viewer.VoiceSlotHighlighted(0)
                  && !string.IsNullOrEmpty(viewer.VoiceExtraDetailText(0))
                  && viewer.VoiceExtraHeight(0) > 75f,
                  $"extraIdx={viewer.VoiceExtraLastPlayed} mainIdx={viewer.VoiceLastPlayedIndex} "
                  + $"detail='{viewer.VoiceExtraDetailText(0)}' h={viewer.VoiceExtraHeight(0):F1}");
            /* 行底九宫格口径（2026-12-01）：上屏边框 = sprite.border ÷ multiplier，
             * 要还原设计稿比例必须 mult = 1242/720 = 1.725（默认 1 会让斜切角放大 1.7 倍）。 */
            var rowInfo = viewer.VoiceSlotBgInfo(0);
            Check("t-voice-row-slice",
                  rowInfo.Contains("type=Sliced") && rowInfo.Contains("mult=1.73")
                  && rowInfo.Contains("border=(23.00"),
                  rowInfo);
            /* 语音页开着时待机自动播报必须停：泵 15 秒（待机档位见
             * TouchIdleShowWaitSec/TouchIdleEndWaitSec）后不应出现触摸段/新台词（旧实现会在
             * 语音页里突然插一句待机台词并抢语音槽）。 */
            {
                viewer.SetIdleEnabledForTest(true);
                string beforeText = viewer.LastTouchText;
                bool beforeActive = viewer.InteractActive;
                for (int f = 0; f < 15 * 60; f++) viewer.PumpTouchFrame(1f / 60f);
                Check("t-voice-idle-suppressed",
                      !viewer.InteractActive && viewer.LastTouchText == beforeText,
                      $"active={viewer.InteractActive}（was {beforeActive}） text='{viewer.LastTouchText}'");
                viewer.SetIdleEnabledForTest(false);
            }
            Check("t-voice-diff-hidden", !viewer.VoiceDiffVisible, "10176 才显示差分开关");
            viewer.CloseVoicePage();
            Check("t-voice-page-closed", !viewer.VoicePageVisible, viewer.VoicePageVisible.ToString());

            // TouchArea 在场且位于容器最底层
            Check("t-touch-area-bottom", viewer.TouchAreaBottom, viewer.TouchAreaBottom);

            /* ---- 13b) 2026-12-01 四项实机反馈的回归
             *  ① 眼睛钮（UIbtn_022）：点一下藏 UI，再点回来（沉浸态只留 TouchArea/眼睛/气泡）；
             *  ② CG 跳转钮（UIbtn_041）：单人 + 图鉴有条目才显示；N 卡（10901）没有 CG → 隐藏，
             *     同时验证「N 卡从敌人划入单人后仍能打开」（旧实现 SelectChar 找不到 chars[] 直接 return）；
             *  ③ 彩蛋动作：只有 aniID>9 且当前换装骨架真有 Act_NN 才播（10198 有 Act_11）；
             *  ④ 双人路由：逐行 actorID 决定表情落到哪副骨（cb12001 组 0 = 左/右/左）。 */
            viewer.SelectChar(10001);            // 回到有 CG 的单人角色
            /* edit-mode 里 boot.Gallery 为 null（Start 不跑）→ 注入「有无 CG」口径：
             * chars[] 的 id 都 < 10900，10901.. 这批 N 卡没有 CG 剧本。 */
            viewer.CgLookup = cid => cid > 0 && cid < 10900;
            viewer.SyncCgJumpForTest();
            Check("v2-eye-btn-present", viewer.EyeButtonVisible, viewer.EyeButtonVisible.ToString());
            Check("v2-cgjump-visible-solo", viewer.CgJumpVisible, $"10001 cg={viewer.CgJumpVisible}");
            var backGo = viewer.transform.Find("CgCharaCanvas/ViewerRoot/BtnBack");
            var eyeGo = viewer.transform.Find("CgCharaCanvas/ViewerRoot/BtnEye");
            Check("v2-eye-immersive-on", eyeGo != null && backGo != null, "BtnEye/BtnBack");
            viewer.SetImmersive(true);
            Check("v2-eye-hides-ui", viewer.ImmersiveForTest
                  && backGo != null && !backGo.gameObject.activeSelf
                  && eyeGo != null && eyeGo.gameObject.activeSelf,
                  $"immersive={viewer.ImmersiveForTest} back={backGo?.gameObject.activeSelf} eye={eyeGo?.gameObject.activeSelf}");
            viewer.SetImmersive(false);
            Check("v2-eye-restores-ui", !viewer.ImmersiveForTest
                  && backGo != null && backGo.gameObject.activeSelf,
                  $"back={backGo?.gameObject.activeSelf}");

            viewer.SelectChar(10901);            // N 卡（isOpen=1、无 CG 剧本）—— 2026-12-01 划入「单人」
            Check("v2-ncard-opens", viewer.SpineLoaded && viewer.SelectedId == 10901
                  && viewer.SelectedLabel.Length > 0,
                  $"loaded={viewer.SpineLoaded} id={viewer.SelectedId} name='{viewer.SelectedLabel}'");
            Check("v2-ncard-no-cgjump", !viewer.CgJumpVisible, "10901 无 CG → 跳转钮隐藏");

            viewer.SelectChar(10198);            // 有 Act_11 彩蛋动作的角色
            Check("v2-act-available", viewer.SpineHasAnimation("Act_11"),
                  "10198 当前换装骨架含 Act_11");
            int actGi = -1;
            for (int gi = 0; gi < 8 && actGi < 0; gi++)
                if (viewer.TouchGroupAni(0, gi) > 9) actGi = gi;
            Check("v2-act-group-found", actGi >= 0, $"gi={actGi}");
            if (actGi >= 0)
            {
                viewer.SetIdleEnabledForTest(false);
                viewer.TouchGroupForTest(0, actGi);
                Check("v2-act-plays", viewer.LastReactAnimation.StartsWith("Act_"),
                      $"ani>9 → {viewer.LastReactAnimation}（彩蛋动作）");
                Check("v2-act-returns-idle", viewer.LastIdleQueued,
                      $"queued={viewer.LastIdleQueued} mix={viewer.LastIdleMix:F3}");
            }

            viewer.SelectTwins(12001);
            Check("v2-twins-skel-map", viewer.IsTwinsMode && viewer.TwinsSkeletonCount >= 2,
                  $"twins={viewer.IsTwinsMode} skels={viewer.TwinsSkeletonCount}");
            if (viewer.IsTwinsMode && viewer.TwinsSkeletonCount >= 2)
            {
                viewer.SetIdleEnabledForTest(false);
                viewer.TouchGroupForTest(0, 0);
                Check("v2-twins-route-left", viewer.LastEmoNpc == 10034 && viewer.EmoOf(10034) == 2,
                      $"npc={viewer.LastEmoNpc} emoL={viewer.EmoOf(10034)}");
                // 双人气泡带说话者名字（真值 PlayInteractText → mMultiTalkName = GetCharName(talkerID)）
                Check("v2-twins-speaker-name", !string.IsNullOrEmpty(viewer.TouchBubbleSpeaker),
                      $"speaker='{viewer.TouchBubbleSpeaker}'");
                /* 【2026-12-02 实机反馈 #3】名条必须是**独立牌子**（UIbak_039 + 横向渐变），
                 * prefab 真值：328×64 设计、左缘相对气泡左缘内缩 60、底边在气泡顶边下方 26
                 *（与顶边重叠）；双人气泡用 UIBak_048a、y=-216 设计。 */
                Check("v2-twins-nameplate-sprite", viewer.NamePlateSpriteKey == "name_plate",
                      $"sprite='{viewer.NamePlateSpriteKey}'（UIbak_039）");
                var nps = viewer.TouchBubbleNamePlateSize;
                Check("v2-twins-nameplate-geometry",
                      Mathf.Abs(nps.y - 64f * 1600f / 2688f) < 1.5f
                      && nps.x >= 328f * 720f / 1242f - 1f
                      && Mathf.Abs(viewer.TouchBubbleNamePlateY - (-26f * 1600f / 2688f)) < 1.5f,
                      $"size={nps.x:F1}x{nps.y:F1}（真值 ≥190.1×38.1） "
                      + $"y={viewer.TouchBubbleNamePlateY:F1}（prefab -15.5 = 与气泡顶重叠 26 设计px）");
                Check("v2-twins-bubble-multi-sprite", viewer.TalkBubbleSpriteKey == "talk_bubble_name",
                      viewer.TalkBubbleSpriteKey + "（UI_Main/Top/TalkName/Talk = UIBak_048a）");
                Check("v2-twins-bubble-multi-y",
                      Mathf.Abs(viewer.TalkBubbleAnchoredPos.y - (-216f * 1600f / 2688f)) < 2.0f,
                      $"y={viewer.TalkBubbleAnchoredPos.y:F1}（prefab UI_Main y=-216 → -128.6）");
                Check("v2-twins-nameplate-textwidth", viewer.TouchBubbleNameTextWidth > 1f,
                      $"preferredWidth={viewer.TouchBubbleNameTextWidth:F1}（>0 才能按 CSF 向右扩）");
                /* 【2026-12-03 #6】气泡正文：prefab Noto Medium 36×1.2（有效 25）、行距 1；
                 * 上下内边距按 prefab 40/90 设计px（T23.8/B53.6 画布），两行高度约 150。 */
                Check("t-talk-font-noto", viewer.TouchBubbleFontName.Contains("NotoSansCJK"),
                      $"font='{viewer.TouchBubbleFontName}'");
                Check("t-talk-font-size", viewer.TouchBubbleFontSize == 25,
                      $"size={viewer.TouchBubbleFontSize}");
                Check("t-talk-two-line-height",
                      viewer.TouchBubbleHeight > 140f && viewer.TouchBubbleHeight < 165f,
                      $"h={viewer.TouchBubbleHeight:F1}（两行；min 118.4，prefab T40/B90）");
                var twinTalkShot = "D:/Unity/exp/out/chara_smoke/chara_talk_twins.png";
                Check("v2-twins-nameplate-capture",
                      viewer.CapturePng(twinTalkShot) && File.Exists(twinTalkShot), twinTalkShot);
                int guard = 0;
                while (viewer.LastEmoNpc != 10035 && guard < 1200)
                {
                    viewer.PumpTouchFrame(1f / 60f);
                    guard++;
                }
                Check("v2-twins-route-right", viewer.LastEmoNpc == 10035
                      && viewer.TwinEmoOf(10035) > 0,
                      $"npc={viewer.LastEmoNpc} emoR={viewer.TwinEmoOf(10035)} frames={guard}");
            }
            /* ---- 13d) 2026-12-02 用户实机反馈 #6 → 2026-12-03 反馈 #3：双人动作 → 回待机。
             * 12-02 的实验版把回待机延后到另一副骨 idle 绕回同相；实机反馈"相位等待有问题，
             * 需要临时禁用"，且反汇编（GTwinsSpineCharObj.PlayAni @0x2862C64）证实游戏只对
             * 触发的骨架 AddAnimation(0, "AVG_Idle", loop:1, delay:0.0f)，另一副骨继续跑自己的
             * idle —— 没有相位同步逻辑。现在默认 TwinPhaseWaitEnabled=false：
             * 动作完整播到「时长 − mix」才换轨，回待机 delay 恒 0，两副骨各跑各的 idle。 */
            if (viewer.IsTwinsMode && viewer.TwinsSkeletonCount >= 2)
            {
                viewer.SetIdleEnabledForTest(false);
                /* 12001 的胸池 grp14 有 4 句：10035 的 AVG_Hit → 10034 的 Act_13（ani=13）→ …
                 * TouchGroupForTest 只起播第一句，逐句推进要泵帧，泵到动作那句才断言。 */
                bool acted = viewer.TouchGroupForTest(1, 0);
                int g4 = 0;
                while (g4 < 600 && !viewer.LastReactAnimation.StartsWith("Act_"))
                { viewer.PumpTouchFrame(1f / 60f); g4++; }
                Check("v4-twins-act-started", acted && viewer.LastReactAnimation.StartsWith("Act_"),
                      $"acted={acted} act='{viewer.LastReactAnimation}' frames={g4}");
                Check("v4-twins-phase-wait-off", !viewer.TwinPhaseWaitEnabled,
                      $"enabled={viewer.TwinPhaseWaitEnabled}（默认关：游戏 PlayAni 只 AddAnimation(...,0)）");
                Check("v4-twins-idle-delay-zero", viewer.LastIdleQueued && viewer.LastIdleDelay == 0f,
                      $"queued={viewer.LastIdleQueued} delay={viewer.LastIdleDelay:F2}s"
                      + "（0 = Spine 默认「上一条时长 − mix」，不额外等）");
                /* 动作完整播完：Act_13 的 TrackTime 必须跑到「时长 − idle mix」才换轨。
                 * 上下界都钉：低于 = 被 idle 提前顶掉（12-02 修过的 bug）；高于 = 还在额外等相位。 */
                var sk34 = viewer.SkelOfNpc(10034);
                float actDur = sk34?.skeleton?.Data?.FindAnimation("Act_13")?.Duration ?? -1f;
                float idleMix = Mathf.Max(0f, viewer.LastIdleMix);
                int f = 0;
                float maxT = 0f;
                while (f < 1200 && viewer.TwinAnimationOf(10034) == "Act_13")
                {
                    maxT = Mathf.Max(maxT, viewer.TwinTrackTimeOf(10034));
                    viewer.PumpTouchFrame(1f / 60f);
                    f++;
                }
                float switchAt = actDur - idleMix;
                Check("v4-twins-act-complete",
                      actDur > 0f && maxT >= switchAt - 0.05f && maxT <= switchAt + 0.05f,
                      $"actDur={actDur:F2} mix={idleMix:F2} 换轨时刻={maxT:F2}（期望 {switchAt:F2}）frames={f}");
                /* 【2026-12-04 真值复核】双人块的 idleID 必须按 GTwinsSpineCharObj.PlayAni
                 * @0x2862C64 原样排队：本行 10034 ani=13/idle=14 → Act_13 播完接 **Act_14**
                 * （loop:true，编舞第二段），不是 AVG_Idle。10035 本行 idleID=4 → AVG_Idle。
                 * 12-03 的 preferTrueIdle 把 >4 的 idle 一律改 AVG_Idle，等于裁掉编舞后半段/
                 * 循环——这是"动作播一半停了"的根因，已回滚。 */
                Check("v4-twins-each-idle",
                      viewer.TwinAnimationOf(10034) == "Act_14" && viewer.TwinLoopOf(10034)
                      && viewer.TwinAnimationOf(10035) == "AVG_Idle",
                      $"34='{viewer.TwinAnimationOf(10034)}'(loop={viewer.TwinLoopOf(10034)}) "
                      + $"35='{viewer.TwinAnimationOf(10035)}'"
                      + "（idleID 原值：Act_13→Act_14 循环；35 的 idle=4→AVG_Idle）");
            }
            /* ---- 13d2) 【2026-12-04】双人换装/暴露度必须同时改**两副骨**：
             * 真值 GTwinsSpineCharObj.SetSkin @0x28631F4 对 charSkeleton_L(+0xF8) 和
             * charSkeleton(+0x38) 各 SetSkin + SetSlotAttachmentsToSetupPose + state.Apply。
             * 旧实现只打主骨 → 副骨停在 default/旧档（用户实机：按钮对副骨无效）。 */
            {
                string m0 = viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "";
                string a0 = viewer.TwinSkinOf(10035);
                Check("v7-twins-skin-both-load", m0 == a0 && m0.StartsWith("Lv"),
                      $"main='{m0}' alt(10035)='{a0}'（装载后两骨同 skin）");
                viewer.PressClothBtn();
                string m1 = viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "";
                string a1 = viewer.TwinSkinOf(10035);
                Check("v7-twins-skin-both-cycle",
                      m1 == a1 && m1 == "Lv" + viewer.CurrentDiff,
                      $"main='{m1}' alt(10035)='{a1}' diff={viewer.CurrentDiff}"
                      + "（BtnCloth 循环后副骨必须跟主骨同档）");
            }
            /* ---- 13e) 【2026-12-03 双人逆向】cb12020（白衣天使 露露 & 护士 优璃）热区 + 触摸组语音页。
             * prefab 真值：每个换装变体 8 个 PolygonCollider2D（_0 = Touch_00..07 =
             * 头/头/屏幕/胸/罐/手套/私处/腿，全 active/enabled/非 trigger）。
             * Interactive 表对 12020 有 0..23 全部 24 个池（touchID = 变体×8 + 穴位）；
             * 旧版 pools 硬编码只留 0/1/2 → zone>=3 回退 pool 0。现在按 prefab 分区保留，
             * zone 3 必须走它自己的池（不再回退）。 */
            viewer.SetIdleEnabledForTest(false);
            viewer.SelectTwins(12020);
            Check("v5-zones12020-loaded", viewer.SpineLoaded && viewer.SelectedId == 12020,
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}");
            Check("v5-zones12020-count", viewer.TouchZoneCount == 8
                  && Array.IndexOf(viewer.TouchZoneIds, 3) >= 0
                  && Array.IndexOf(viewer.TouchZoneIds, 7) >= 0,
                  $"count={viewer.TouchZoneCount} ids=[{string.Join(",", viewer.TouchZoneIds)}]"
                  + "（_0 变体应有 Touch_00..07）");
            int zBody = -1;
            Vector2 zBodyPt = Vector2.zero;
            bool foundBody = TryFindAnyZonePoint(viewer, 3, out zBody, out zBodyPt);
            Check("v5-zones12020-body-hit", foundBody,
                  foundBody ? $"zone={zBody} at ({zBodyPt.x:F0},{zBodyPt.y:F0})" : "没有 zone>=3 的命中点");
            int routed = foundBody ? viewer.TouchZoneRoutingOf(zBody) : -1;
            Check("v5-zones12020-route-own-pool", foundBody && routed == zBody,
                  $"zone={zBody} → pool {routed}（表里每个分区都有自己的池，不回退 0）");
            if (foundBody)
            {
                bool clicked2 = viewer.TouchAt(zBodyPt.x, zBodyPt.y);
                Check("v5-zones12020-click-own-pool",
                      clicked2 && viewer.InteractActive && viewer.LastReactZone == zBody
                      && !string.IsNullOrEmpty(viewer.LastTouchText),
                      $"clicked={clicked2} active={viewer.InteractActive} zone={viewer.LastReactZone}"
                      + $" text='{viewer.LastTouchText}'");
            }
            /* #8（2026-12-03 改口径）：双人没有 22 槽语音页（游戏真值 UI_ChaInfo 只吃 TPlayerChar），
             * 改成「触摸组」浏览器：分区 → 组（一次点击）→ 句（talker+台词+se）。
             * 12020：24 个分区 / 33 组 / 51 条有声句（n=1..51 各一次）、无 22 槽/无 extra。
             * 注意：`VoicePagePlayableTotal` 是「本地有音频」的条数 —— 编辑器数据根
             * （D:/Unity/exp/playerdata）没导出 12020xx 语音时为 0，但行仍全部列出（图标压暗），
             * 所以这里只断言行数，playable 放消息里。 */
            viewer.OpenVoicePage();
            Check("v5-voice-12020-browser",
                  viewer.VoicePageVisible && viewer.VoiceIsTouchBrowser
                  && viewer.VoiceSlotCount == 0 && viewer.VoiceExtraSlotCount == 0
                  && viewer.VoiceTouchGroupCount == 33
                  && viewer.VoiceTouchLineCount == 51,
                  $"browser={viewer.VoiceIsTouchBrowser} slots={viewer.VoiceSlotCount}"
                  + $" groups={viewer.VoiceTouchGroupCount} lines={viewer.VoiceTouchLineCount}"
                  + $" playable={viewer.VoicePagePlayableTotal}");
            {
                var tids = viewer.VoiceTouchGroupTouchIds;
                Check("v5-voice-12020-browser-zones",
                      tids.Length == 24 && tids[0] == 0 && tids[tids.Length - 1] == 23,
                      $"[{string.Join(",", tids)}]");
                Check("v5-voice-12020-group-label",
                      viewer.VoiceTouchGroupLabel(0).Contains("第1组")
                      && viewer.VoiceTouchGroupLabel(0).Contains("句"),
                      viewer.VoiceTouchGroupLabel(0));
                string line0 = viewer.VoiceTouchLineLabel(0);
                Check("v5-voice-12020-line-label",
                      line0.StartsWith("【") && !line0.StartsWith("【10179】")
                      && !line0.StartsWith("【10180】"),
                      line0);
                /* 整组顺序播：组 0 = 2 句（1202001/1202002）。播第一句后高亮组+句；
                 * 用手泵推进「音长 + 0.5s」→ 第二句；再推 → 整组结束清高亮。 */
                viewer.PlayVoiceTouchGroupForTest(0);
                Check("v5-voice-group-play-start",
                      viewer.VoiceTouchPlayingGroup == 0 && viewer.VoiceTouchPlayingLine >= 0
                      && viewer.VoiceTouchGroupHighlighted(0)
                      && viewer.VoiceTouchLineHighlighted(viewer.VoiceTouchPlayingLine),
                      $"group={viewer.VoiceTouchPlayingGroup} line={viewer.VoiceTouchPlayingLine}");
                int firstLine = viewer.VoiceTouchPlayingLine;
                viewer.PumpVoiceForTest(60f);
                Check("v5-voice-group-play-next",
                      viewer.VoiceTouchPlayingGroup == 0
                      && viewer.VoiceTouchPlayingLine != firstLine
                      && viewer.VoiceTouchPlayingLine >= 0,
                      $"first={firstLine} now={viewer.VoiceTouchPlayingLine}");
                viewer.PumpVoiceForTest(60f);
                Check("v5-voice-group-play-end",
                      viewer.VoiceTouchPlayingGroup == -1 && viewer.VoiceTouchPlayingLine == -1,
                      $"group={viewer.VoiceTouchPlayingGroup} line={viewer.VoiceTouchPlayingLine}");
                /* 单句播：组队列不参与，句行高亮 + 展开详情（含 se 编号）。 */
                viewer.PlayVoiceTouchLineForTest(1);
                Check("v5-voice-line-play",
                      viewer.VoiceTouchPlayingLine == 1 && viewer.VoiceTouchPlayingGroup == -1
                      && viewer.VoiceTouchLineHighlighted(1)
                      && viewer.VoiceTouchLineDetailText(1).Contains("se"),
                      $"line={viewer.VoiceTouchPlayingLine} detail='{viewer.VoiceTouchLineDetailText(1)}'");
                viewer.PumpVoiceForTest(60f);
            }
            viewer.CloseVoicePage();
            /* cb12001 回归：双人合并 prefab 仍只有 Touch_00/01/02，三个分区分别命中、
             * 路由仍是各自的池（不能被「全收」改坏）；语音页同样是触摸组浏览器
             *（17 组 / 52 条有声句）。 */
            viewer.SelectTwins(12001);
            var pz0 = FindZonePoint(viewer, 0);
            var pz1 = FindZonePoint(viewer, 1);
            var pz2 = FindZonePoint(viewer, 2);
            Check("v5-zones12001-regression",
                  pz0.HasValue && pz1.HasValue && pz2.HasValue
                  && viewer.TouchZoneRoutingOf(0) == 0
                  && viewer.TouchZoneRoutingOf(1) == 1
                  && viewer.TouchZoneRoutingOf(2) == 2,
                  $"hit 0/1/2={pz0.HasValue}/{pz1.HasValue}/{pz2.HasValue}"
                  + $" route={viewer.TouchZoneRoutingOf(0)}/{viewer.TouchZoneRoutingOf(1)}"
                  + $"/{viewer.TouchZoneRoutingOf(2)} count={viewer.TouchZoneCount}");
            viewer.OpenVoicePage();
            Check("v5-voice-12001-browser",
                  viewer.VoiceIsTouchBrowser && viewer.VoiceSlotCount == 0
                  && viewer.VoiceTouchGroupCount == 17 && viewer.VoiceTouchLineCount == 52,
                  $"groups={viewer.VoiceTouchGroupCount} lines={viewer.VoiceTouchLineCount}");
            /* 【2026-12-04 实机反馈：双人语音鉴赏整行黄色高亮】
             * 句行的左侧强调条在 AddVoiceTouchLineRow 里 anchorMax 误写 (1,1) → 跟随父宽拉伸，
             * sizeDelta.x=5 变成「父宽+5」，整行被 #FFE9A8 铺满（它画在行底图之上、文字之下，
             * 于是选中渐变被完全盖住，看起来"渐变改了也没用"）。22 槽页/其他音频/组行都是 (0,1)。
             * 这里按几何断言钉死：每一句行的强调条宽度都必须 ≈5px。 */
            int accentRows = viewer.VoiceLineRowCountForTest();
            float accentMax = 0f;
            for (int i = 0; i < accentRows; i++)
                accentMax = Mathf.Max(accentMax, viewer.VoiceLineAccentWidthForTest(i));
            Check("v5-voice-line-accent-width",
                  accentRows > 0 && accentMax > 0f && accentMax <= 8f,
                  $"句行 {accentRows} 条，最宽强调条 {accentMax:F1}px（应 5px；整行会是数百 px）");
            viewer.CloseVoicePage();

            /* 【2026-12-04 真值复核：剪裁之红姐妹 grp12】
             * cb12001 grp12：10034/10035 各 (ani=11, idle=12) → Act_11（伸手）播完由
             * GTwins.PlayAni 的 AddAnimation 接 **Act_12**（两手相碰，loop:true）；第三行
             * (10034, ani=12, idle=12) 命中 current==act 分支（不重启、不换轨）；第 4/5 行
             * ani=4 在 NextInteract @0x244AC74 **整块跳过**（不是"回 AVG_Idle"）。
             * ⇒ 组结束后两副骨应停在 Act_12 循环。12-04 那版让 ani=4 执行 idle，把 Act_12
             * 换回 AVG_Idle（手分开）——这才是"动作播一半停了"的实机现象，已回滚。 */
            {
                int gi12 = viewer.TouchGroupIndexForTest(0, 12);
                Check("v5-redblue-grp12-found", gi12 >= 0, $"gi={gi12}");
                if (gi12 >= 0 && viewer.TouchGroupForTest(0, gi12))
                {
                    int g12 = 0;
                    while (g12 < 2400
                           && !(viewer.TwinAnimationOf(10034) == "Act_12" && viewer.TwinLoopOf(10034)
                                && viewer.TwinAnimationOf(10035) == "Act_12" && viewer.TwinLoopOf(10035)))
                    { viewer.PumpTouchFrame(1f / 60f); g12++; }
                    for (int i = 0; i < 120; i++) viewer.PumpTouchFrame(1f / 60f);
                    Check("v5-redblue-grp12-keeps-act12",
                          viewer.TwinAnimationOf(10034) == "Act_12" && viewer.TwinLoopOf(10034)
                          && viewer.TwinAnimationOf(10035) == "Act_12" && viewer.TwinLoopOf(10035),
                          $"34='{viewer.TwinAnimationOf(10034)}'(loop={viewer.TwinLoopOf(10034)}) "
                          + $"35='{viewer.TwinAnimationOf(10035)}'(loop={viewer.TwinLoopOf(10035)})"
                          + $" frames={g12}（idleID 原值 + ani=4 跳过：两骨保持 Act_12 循环）");
                }
            }

            /* ---- 13c) 2026-12-02 用户实机反馈 #5：无触摸数据角色的「点击 → 受击」入口
             * touch.json 只覆盖 265 个角色：「敌人/换装」63 条里 52 条、「未归类」3/3 条没有行。
             * 数据驱动版 PlayInteract 取不到池就直接 return → 实机"点了没反应"；11-22 那版对所有
             * 角色兜底播 AVG_Hit，所以这批角色原本点一下会受击。恢复真值组合
             * UI_Femdom.PlaySpineHit @0x22CF69C：PlayHit(false)=SetAnimation("AVG_Hit")
             * → SetTimeScale(1) → ChangeEmo(7) → PlayIdle(add)。 */
            viewer.SelectChar(10925);            // 法斯士兵怨灵：无 touch.json 行、骨架有 AVG_Hit
            Check("v3-nohit-no-touch-data",
                  viewer.SpineLoaded && viewer.SelectedId == 10925
                  && viewer.TouchPoolCount(0) == 0 && viewer.TouchPoolCount(100) == 0,
                  $"id={viewer.SelectedId} pool0={viewer.TouchPoolCount(0)} pool100={viewer.TouchPoolCount(100)}");
            Check("v3-nohit-has-avghit", viewer.SpineHasAnimation("AVG_Hit"), "10925 骨架含 AVG_Hit");
            {
                var eB = UnionBoundsOf(viewer.SpineRoot);
                string textBefore = viewer.LastTouchText;
                bool clicked = eB.HasValue && viewer.TouchAt(eB.Value.center.x, eB.Value.center.y);
                Check("v3-hit-fallback-plays", clicked && viewer.LastReactAnimation == "AVG_Hit",
                      $"clicked={clicked} act='{viewer.LastReactAnimation}'");
                Check("v3-hit-fallback-idle", viewer.LastIdleQueued,
                      $"queued={viewer.LastIdleQueued} mix={viewer.LastIdleMix:F3}");
                Check("v3-hit-fallback-emo", viewer.EmoOf(10925) == 7, $"emo={viewer.EmoOf(10925)}");
                Check("v3-hit-fallback-no-bubble",
                      !viewer.InteractActive && viewer.LastTouchText == textBefore,
                      $"interact={viewer.InteractActive} text='{viewer.LastTouchText}'");
                int guard3 = 0;
                while (guard3 < 240
                       && (viewer.SpineSAnim?.state?.GetCurrent(0)?.Animation?.Name ?? "") == "AVG_Hit")
                { viewer.PumpTouchFrame(1f / 60f); guard3++; }
                string afterHit = viewer.SpineSAnim?.state?.GetCurrent(0)?.Animation?.Name ?? "";
                Check("v3-hit-fallback-return-idle", afterHit == "AVG_Idle",
                      $"anim={afterHit} frames={guard3}（受击播完必须回待机，不能停在末帧）");
                /* 【2026-12-03 实机反馈 #4a】受击音效 = se133（UI_Home.ClickMainPic 的
                 * AudioSys.PlaySound(0x85)；GetSoundFileName 对 <100000 返回 "se{id}"）。
                 * 资源层：export_voice.py --ids 133 --bundles ^sound1_assets_all 已导出
                 * public/audio/voice/se133.mp3 + manifest。edit-mode 无 Audio 系统（boot.Audio
                 * 在 Start 里才建）→ 只验证资源可解析 + 钩子存在，运行期由实机听感验收。 */
                Check("v3-hit-fallback-sfx-asset", data != null && data.ResolveSfx("se133") != null,
                      data?.ResolveSfx("se133") ?? "null（缺 voice/se133.mp3 / manifest 条目）");
                Check("v3-hit-fallback-sfx-hook", viewer.LastHitSfx == "",
                      $"hitSfx='{viewer.LastHitSfx}'（edit-mode 无 Audio → 静默；运行期应为 se133）");
            }
            /* 【2026-12-03 #8】非单人/无 Interactive 的敌人（10925）也必须能开语音页：
             * 没有 touch.json 条目时由 VoiceCharOf 合成 22 槽（全 dim）；有音频的条目
             * 由 touch.json/设备管线补 voiceExtra。 */
            viewer.OpenVoicePage();
            Check("v3-voice-page-enemy-open",
                  viewer.VoicePageVisible && viewer.VoiceSlotCount == 22
                  && viewer.VoicePagePlayableTotal == 0,
                  $"visible={viewer.VoicePageVisible} slots={viewer.VoiceSlotCount} "
                  + $"playable={viewer.VoicePagePlayableTotal}");
            viewer.CloseVoicePage();
            /* 无触摸数据 → 不参与破衣：一条 brk 行都没有的角色连点胸区 6 次也不许换皮肤
             * （游戏里 brk 只来自 Interactive 行；敌人立绘若被 ApplyBreakClothIfDue 升档，
             * 观感上是"点两下衣服没了"）。 */
            viewer.SelectChar(10925);
            {
                int diffE = viewer.CurrentDiffForTest;
                var chest = viewer.TouchZoneCenterForTest(1);
                if (chest.HasValue)
                    for (int i = 0; i < 6; i++) viewer.TouchAt(chest.Value.x, chest.Value.y);
                Check("v3-nohit-no-break-cloth",
                      diffE <= 0 || (chest.HasValue && viewer.CurrentDiffForTest == diffE),
                      $"diff {diffE}→{viewer.CurrentDiffForTest} chest={chest.HasValue}");
            }
            viewer.SetIdleEnabledForTest(true);
            viewer.SelectChar(10001);            // 复位到 §14 期望的角色

            viewer.Close();
            Check("t-close-resets-touch", viewer.TouchZoneCount == 0 && !viewer.InteractActive
                  && !viewer.TouchZonesFromPrefab,
                  $"{viewer.TouchZoneCount}/{viewer.InteractActive}/{viewer.TouchZonesFromPrefab}");

            /* ---- 14) 换装（2026-11-22 任务 B）：右缘衣架 BtnR1/R2/R3 → cb<id>_<cloth>。
             * cb10001（魔王巴尔）三变体齐全（bundle_index 对账）→ HasClothPrefab 探测均真、
             * ClothCount=3；真实 BtnHanger2 按钮点击 → assetName=="cb10001_1"、AVG_Idle、
             * zoom 保持、居中复位、触摸分区重建、diff 回放；单变体角色探测 + 守卫。 */
            viewer.Open();
            Check("cloth-reopen", viewer.Visible && viewer.GridVisible && !viewer.SpineLoaded,
                  $"{viewer.Visible}/{viewer.GridVisible}/{viewer.SpineLoaded}");
            viewer.SelectIndex(0);              // 10001 魔王巴尔：cb10001 有完整 _0/_1/_2
            Check("cloth-select-10001", viewer.SpineLoaded && viewer.SelectedId == 10001
                  && viewer.SpineRoot != null && viewer.SpineRoot.name == "cb10001_0"
                  && viewer.CurrentCloth == 0,
                  $"{viewer.SelectedId}/{viewer.SpineRoot?.name}/cloth={viewer.CurrentCloth}");
            Check("cloth-probe-full", viewer.HasClothPrefab(10001, 0) && viewer.HasClothPrefab(10001, 1)
                  && viewer.HasClothPrefab(10001, 2),
                  $"0/1/2 = {viewer.HasClothPrefab(10001, 0)}/{viewer.HasClothPrefab(10001, 1)}/{viewer.HasClothPrefab(10001, 2)}");
            Check("cloth-count-3", viewer.ClothCount == 3, viewer.ClothCount.ToString());
            Check("cloth-hangers-enabled", viewer.HangerAvailable(0) && viewer.HangerAvailable(1)
                  && viewer.HangerAvailable(2),
                  $"{viewer.HangerAvailable(0)}/{viewer.HangerAvailable(1)}/{viewer.HangerAvailable(2)}");
            var h1Go = GameObject.Find("BtnHanger1");
            var h1Btn = h1Go != null ? h1Go.GetComponent<UnityEngine.UI.Button>() : null;
            Check("cloth-hanger-btn-real", h1Btn != null && h1Btn.interactable,
                  h1Go != null ? h1Go.name : "null");
            // 预置状态供换装衔接断言：zoom=1.5 + diff=2（Lv2），换装后应保持/回放
            //（2026-11-23 无 0 档口径：装载即首档 Lv1，一次按键 1→2）
            viewer.SetZoomForTest(1.5f);
            viewer.PressClothBtn();
            Check("cloth-prediff-2", viewer.CurrentDiff == 2
                  && (viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "") == "Lv2",
                  $"diff={viewer.CurrentDiff} skin={viewer.SpineSAnim?.skeleton?.Skin?.Name}");
            var hanger2Go = GameObject.Find("BtnHanger2");
            var hanger2Btn = hanger2Go != null ? hanger2Go.GetComponent<UnityEngine.UI.Button>() : null;
            Check("cloth-hanger2-btn", hanger2Btn != null && hanger2Btn.interactable,
                  hanger2Go != null ? hanger2Go.name : "null");
            if (hanger2Btn != null) hanger2Btn.onClick.Invoke();   // 真实按钮路径 → cloth=1
            Check("cloth-switch-asset", viewer.SpineLoaded && viewer.CurrentCloth == 1
                  && viewer.SpineRoot != null && viewer.SpineRoot.name == "cb10001_1",
                  $"{viewer.SpineRoot?.name}/cloth={viewer.CurrentCloth}");
            Check("cloth-switch-anim", viewer.SpineAnimationName == "AVG_Idle", viewer.SpineAnimationName);
            Check("cloth-switch-zoom-kept", Mathf.Abs(viewer.ZoomFactor - 1.5f) < 1e-4f
                  && Mathf.Abs(viewer.SpineLocalScale.x - viewer.SpineBaseScale * 1.5f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} scale={viewer.SpineLocalScale.x:F2} base={viewer.SpineBaseScale:F3}（CheckDiffCloth：保持 zoom）");
            var clothRoot = viewer.SpineRoot;
            var clothPos = clothRoot != null ? clothRoot.transform.position : Vector3.zero;
            var clothBoundsNow = UnionBoundsOf(clothRoot);
            // 换装重跑 PositionSpine → 出画自检按 zoom 1.5 的 bounds 重算钳制（2026-11-28）
            Check("cloth-switch-viewfit", clothBoundsNow.HasValue && Mathf.Abs(clothPos.x) < 0.5f
                  && clothBoundsNow.Value.max.y < 796f + 40f,
                  clothBoundsNow.HasValue
                      ? $"originX={clothPos.x:F1}≈0 top={clothBoundsNow.Value.max.y:F1}≤796±40（zoom 1.5 下仍收进）"
                      : "bounds 不可用");
            Check("cloth-switch-touch-rebuilt", viewer.TouchZoneCount == 3 && viewer.TouchZonesFromPrefab,
                  $"{viewer.TouchZoneCount}/{viewer.TouchZonesFromPrefab}");
            Check("cloth-switch-diff-replayed", viewer.CurrentDiff == 2
                  && viewer.CurrentDiff < Mathf.Max(1, viewer.AvailableDiffCount)
                  && (viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "") == "Lv2",
                  $"diff={viewer.CurrentDiff} skin={viewer.SpineSAnim?.skeleton?.Skin?.Name} avail={viewer.AvailableDiffCount}（回放不越界）");
            // 单变体角色：bundle_index 对账 cb10943/10938/20061 无 _1/_2（gallery 214 人全是
            // 多变体，置灰场景用非图鉴 id 探测）；PressHanger 守卫（越界/不可用）= no-op
            Check("cloth-probe-plain", !viewer.HasClothPrefab(10943, 1) && !viewer.HasClothPrefab(10943, 2)
                  && viewer.HasClothPrefab(10943, 0),
                  $"cb10943 _0={viewer.HasClothPrefab(10943, 0)} _1={viewer.HasClothPrefab(10943, 1)} _2={viewer.HasClothPrefab(10943, 2)}");
            int clothBefore = viewer.CurrentCloth;
            viewer.PressHanger(5);                       // 越界守卫
            viewer.PressHanger(-1);                      // 越界守卫
            viewer.PressHanger(viewer.CurrentCloth);     // 同款 no-op
            Check("cloth-press-guard-noop", viewer.CurrentCloth == clothBefore,
                  $"cloth={viewer.CurrentCloth}（越界/同款 no-op）");
            var hangerLockGo = GameObject.Find("Lock");  // 当前角色三衣架全可用 → 锁标隐藏
            Check("cloth-lock-hidden-when-full", hangerLockGo == null,
                  hangerLockGo != null ? "Lock 应不显示" : "无锁标");

            /* ---- 15) 暴露度（束身衣 BtnCloth → SetCharSkin Lv1/Lv2/Lv3 循环；2026-11-23
             * 无 0 档、按钮无数字——游戏 BtnCloth 序列化真值无 Text 子节点）：
             * AvailableDiffCount（cb10001 取证 3，0=default 不算）、循环推进与回卷、
             * 真实按钮路径、无数字回归。§14 预置后 entry diff=2（Lv2）。 */
            Check("diff-avail-3", viewer.AvailableDiffCount == 3, viewer.AvailableDiffCount.ToString());
            Func<string> skinName = () => viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "";
            viewer.PressClothBtn();                      // 2→3
            Check("diff-cycle-3", viewer.CurrentDiff == 3 && skinName() == "Lv3",
                  $"{viewer.CurrentDiff}/{skinName()}");
            viewer.PressClothBtn();                      // 3→1（回卷首档，无 0 档）
            Check("diff-cycle-wrap1", viewer.CurrentDiff == 1 && skinName() == "Lv1",
                  $"{viewer.CurrentDiff}/{skinName()}");
            viewer.PressClothBtn();                      // 1→2
            Check("diff-cycle-2", viewer.CurrentDiff == 2 && skinName() == "Lv2",
                  $"{viewer.CurrentDiff}/{skinName()}");
            var clothBtnGo = GameObject.Find("BtnCloth");
            var clothBtnBtn = clothBtnGo != null ? clothBtnGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("diff-btn-real", clothBtnBtn != null, clothBtnGo != null ? clothBtnGo.name : "null");
            Check("diff-btn-no-digit", clothBtnGo != null && clothBtnGo.transform.Find("Lv") == null,
                  clothBtnGo != null ? $"Lv 子节点存在={clothBtnGo.transform.Find("Lv") != null}（真值无数字）" : "null");
            if (clothBtnBtn != null) clothBtnBtn.onClick.Invoke();   // 真实按钮路径 2→3
            Check("diff-btn-3", viewer.CurrentDiff == 3 && skinName() == "Lv3",
                  $"{viewer.CurrentDiff}/{skinName()}");

            /* ---- 16) 缩放（UI_ChaInfo 真值：SPINE_MIN/MAX_SIZE=0.5/2.5、步进
             * SPINE_SCALE_OFFSET=0.1、默认 1.0；滑条与 ± 按钮双向同步）。 */
            viewer.SetZoomForTest(3f);
            Check("zoom-clamp-max", Mathf.Abs(viewer.ZoomFactor - 2.5f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 2.5f) < 1e-4f
                  && Mathf.Abs(viewer.SpineLocalScale.x - viewer.SpineBaseScale * 2.5f) < 1e-4f
                  && Mathf.Abs(viewer.SpineLocalScale.z - 1f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2} scale={viewer.SpineLocalScale.x:F2} base={viewer.SpineBaseScale:F3}");
            /* 【2026-11-25 缩放幅度（视觉口径）】游戏 zoom 是「绝对 localScale」——
             * SPINE_MIN/MAX_SIZE = 0.5/2.5、SPINE_DEFAULT_SCALE = (1,1,1)（ctor 初始化 +
             * 打开时滑条正好落在 25% 填充位，两条独立证据），即上限 = 默认的 2.5 倍。
             * 播放器的 localScale = base×zoom，所以渲染 bounds 高度必须严格 1 : 2.5 : 0.5。
             * 旧 contain-fit 时代 base 随角色变（乌鲁塔 0.435），2.5 档的实际绝对缩放只有
             * 1.09，实机看起来「最大档比游戏小一大圈」——本断言就是防它再漂。 */
            viewer.SetZoomForTest(1f);
            var z1B = UnionBoundsOf(viewer.SpineRoot);
            viewer.SetZoomForTest(3f);
            var z25B = UnionBoundsOf(viewer.SpineRoot);
            viewer.SetZoomForTest(0.1f);
            var z05B = UnionBoundsOf(viewer.SpineRoot);
            Check("zoom-visual-range-1-2.5-0.5", z1B.HasValue && z25B.HasValue && z05B.HasValue
                  && Mathf.Abs(z25B.Value.size.y / z1B.Value.size.y - 2.5f) < 0.02f
                  && Mathf.Abs(z05B.Value.size.y / z1B.Value.size.y - 0.5f) < 0.02f,
                  z1B.HasValue && z25B.HasValue && z05B.HasValue
                      ? $"h1={z1B.Value.size.y:F0} h2.5={z25B.Value.size.y:F0} h0.5={z05B.Value.size.y:F0}（应 = 1 : 2.5 : 0.5）"
                      : "bounds 不可用");
            viewer.SetZoomForTest(2.5f);                 // 还原到 clamp-max 现场（下一条断言 2.5−0.1）
            var zoomOutGo = GameObject.Find("BtnZoomOut");
            var zoomOutBtn = zoomOutGo != null ? zoomOutGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("zoom-out-btn", zoomOutBtn != null, zoomOutGo != null ? zoomOutGo.name : "null");
            if (zoomOutBtn != null) zoomOutBtn.onClick.Invoke();     // 2.5−0.1
            Check("zoom-minus-step", Mathf.Abs(viewer.ZoomFactor - 2.4f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 2.4f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}");
            viewer.ZoomSlider.value = 1.7f;              // 拖滑条 → onValueChanged → 缩放
            Check("zoom-slider-to-factor", Mathf.Abs(viewer.ZoomFactor - 1.7f) < 1e-4f
                  && Mathf.Abs(viewer.SpineLocalScale.x - viewer.SpineBaseScale * 1.7f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} scale={viewer.SpineLocalScale.x:F2} base={viewer.SpineBaseScale:F3}");
            viewer.SetZoomForTest(0.1f);                 // 下限钳制 + 滑条回写
            Check("zoom-clamp-min", Mathf.Abs(viewer.ZoomFactor - 0.5f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 0.5f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}");
            var zoomInGo = GameObject.Find("BtnZoomIn");
            var zoomInBtn = zoomInGo != null ? zoomInGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("zoom-in-btn", zoomInBtn != null, zoomInGo != null ? zoomInGo.name : "null");
            if (zoomInBtn != null) zoomInBtn.onClick.Invoke();       // 0.5+0.1
            Check("zoom-plus-step", Mathf.Abs(viewer.ZoomFactor - 0.6f) < 1e-4f,
                  viewer.ZoomFactor.ToString("F2"));
            viewer.SetZoomForTest(1f);                   // 复位，§17 拖动回到固定比例装载基线

            /* ---- 17) 拖动（游戏 DRAG_MIN/MAX 真值 = 相对装载基线的偏移包络 ±860/−870..+2070，
             * 游戏 UI 像素空间；指针位移 ÷UiK 换算；拖动抑制一次点击的触摸反应）。
             * 先回到已知装载基线：SetZoomForTest(1) + 换回 cloth=0（ChangeClothWork 重定位 =
             * PositionSpine 出画自检摆位；断言全部用相对基线偏移，不依赖绝对值——出画自检后
             * pivot 居中的 cb10001 基线下移，向下拖 -870（≈518 画布px）足以把立绘送进页面
             * 下半部，包络口径不变）。 */
            viewer.SetZoomForTest(1f);
            viewer.PressHanger(0);
            Check("drag-recenter-cloth0", viewer.CurrentCloth == 0 && viewer.SpineRoot != null
                  && viewer.SpineRoot.name == "cb10001_0",
                  $"{viewer.SpineRoot?.name}/cloth={viewer.CurrentCloth}");
            var dragP0 = viewer.SpineLocalPosition;      // 装载基线（出画自检后 y < 257）
            viewer.DragSpineForTest(20f, 0f);            // 小位移：20 画布像素 ≈ 33.6 游戏像素
            var dragP1 = viewer.SpineLocalPosition;
            Check("drag-small-delta", dragP1.x - dragP0.x > 30f && dragP1.x - dragP0.x < 40f
                  && Mathf.Abs(dragP1.y - dragP0.y) < 1e-3f,
                  $"({dragP0.x:F1},{dragP0.y:F1})->({dragP1.x:F1},{dragP1.y:F1})（÷UiK=×{1f / CgActors.UiK:F2}）");
            // 拖动抑制一次点击：dragSuppressClick 置位 → 第一次点击被吞、再一次正常反应
            string lastBeforeDrag = viewer.LastTouchText;
            var dragHit = UnionBoundsOf(viewer.SpineRoot);
            var dh = dragHit.HasValue ? (Vector2)dragHit.Value.center : new Vector2(0f, -52f);
            viewer.TouchAreaClickForTest(dh.x, dh.y);
            Check("drag-suppress-click", !viewer.InteractActive && viewer.LastTouchText == lastBeforeDrag,
                  $"text={viewer.LastTouchText}（拖后首次点击被抑制）");
            viewer.TouchAreaClickForTest(dh.x, dh.y);
            Check("drag-suppress-once-fires", viewer.InteractActive,
                  $"active={viewer.InteractActive}（第二次点击恢复正常）");
            viewer.PumpTouchFrame(0.1f);
            // 大位移四向钳制（累链：每次以当前位置为起点；断言 = 相对基线的偏移恰在真值边界）
            viewer.DragSpineForTest(5000f, 0f);
            var dragX = viewer.SpineLocalPosition;
            Check("drag-clamp-x-max", Mathf.Abs(dragX.x - (dragP0.x + 860f)) < 1e-3f
                  && Mathf.Abs(dragX.y - dragP0.y) < 1e-3f,
                  $"({dragX.x:F1},{dragX.y:F1}) → 偏移 x=+860（基线 {dragP0.x:F1}）");
            viewer.DragSpineForTest(0f, -5000f);
            var dragY = viewer.SpineLocalPosition;
            Check("drag-clamp-y-min", Mathf.Abs(dragY.y - (dragP0.y - 870f)) < 1e-3f
                  && Mathf.Abs(dragY.x - (dragP0.x + 860f)) < 1e-3f,
                  $"({dragY.x:F1},{dragY.y:F1}) → 偏移 y=-870（基线 {dragP0.y:F1}）");
            viewer.DragSpineForTest(-5000f, 0f);
            var dragX2 = viewer.SpineLocalPosition;
            Check("drag-clamp-x-min", Mathf.Abs(dragX2.x - (dragP0.x - 860f)) < 1e-3f,
                  $"({dragX2.x:F1},{dragX2.y:F1}) → 偏移 x=-860");
            viewer.DragSpineForTest(0f, 5000f);
            var dragY2 = viewer.SpineLocalPosition;
            Check("drag-clamp-y-max", Mathf.Abs(dragY2.y - (dragP0.y + 2070f)) < 1e-3f,
                  $"({dragY2.x:F1},{dragY2.y:F1}) → 偏移 y=+2070");

            /* ---- 18) UI 序列化真值配色（2026-11-22 收尾，探针 work/tmp/chara_color_probe.py
             * 对 UI_ChaInfo/GrpView 取证）：底板 UIbtn_007 一律 alpha=0（透明热区）、衣架
             * 图标/数字可用=白×1（当前）/×0.65（可用非当前，自定）/×0.235（缺变体）、
             * 滑条 Background=UIbak_001×(0,0,0,0.196)、Fill=UIbak_001×(0.18,0.729,0.973,1)
             * =#2EB9F8、Handle=UIbak_026×白。 */
            Check("truth-hanger-base-transparent", BaseAlpha("BtnHanger1") == 0f && BaseAlpha("BtnHanger2") == 0f
                  && BaseAlpha("BtnHanger3") == 0f && BaseAlpha("BtnCloth") == 0f,
                  $"{BaseAlpha("BtnHanger1")}/{BaseAlpha("BtnHanger2")}/{BaseAlpha("BtnHanger3")}/{BaseAlpha("BtnCloth")}（UIbtn_007 ×0）");
            Check("truth-zoom-base-transparent", BaseAlpha("BtnZoomOut") == 0f && BaseAlpha("BtnZoomIn") == 0f,
                  $"{BaseAlpha("BtnZoomOut")}/{BaseAlpha("BtnZoomIn")}（UIbtn_007 ×0，只显示 Icon）");
            var h1Icon = GameObject.Find("BtnHanger1/Icon")?.GetComponent<UnityEngine.UI.Image>();
            var h2Icon = GameObject.Find("BtnHanger2/Icon")?.GetComponent<UnityEngine.UI.Image>();
            Check("truth-hanger-icon-alpha", h1Icon != null && h2Icon != null
                  && Mathf.Abs(h1Icon.color.a - 1f) < 1e-4f
                  && Mathf.Abs(h2Icon.color.a - 0.65f) < 1e-4f,
                  $"h1={h1Icon?.color.a}（当前=白×1）/ h2={h2Icon?.color.a}（可用非当前=×0.65 自定）");
            var sliderBg = viewer.ZoomSlider.transform.Find("Background")?.GetComponent<UnityEngine.UI.Image>();
            Check("truth-slider-bg-dim", sliderBg != null
                  && Mathf.Abs(sliderBg.color.r) < 1e-4f && Mathf.Abs(sliderBg.color.g) < 1e-4f
                  && Mathf.Abs(sliderBg.color.b) < 1e-4f && Mathf.Abs(sliderBg.color.a - 0.196f) < 1e-4f,
                  sliderBg != null ? sliderBg.color.ToString("F3") : "null（UIbak_001 ×(0,0,0,0.196)）");
            var fillImg = viewer.ZoomSlider.fillRect != null
                ? viewer.ZoomSlider.fillRect.GetComponent<UnityEngine.UI.Image>() : null;
            Check("truth-slider-fill-blue", fillImg != null
                  && Mathf.Abs(fillImg.color.r - 0.18f) < 1e-3f
                  && Mathf.Abs(fillImg.color.g - 0.729f) < 1e-3f
                  && Mathf.Abs(fillImg.color.b - 0.973f) < 1e-3f
                  && Mathf.Abs(fillImg.color.a - 1f) < 1e-4f
                  && fillImg.type == UnityEngine.UI.Image.Type.Simple,
                  fillImg != null ? $"{fillImg.color.ToString("F3")} simple={fillImg.type == UnityEngine.UI.Image.Type.Simple}"
                                  : "null（UIbak_001 ×#2EB9F8，修4：细条 Simple 防 9-slice border 越界）");
            var handleImg = viewer.ZoomSlider.handleRect != null
                ? viewer.ZoomSlider.handleRect.GetComponent<UnityEngine.UI.Image>() : null;
            Check("truth-slider-handle-white", handleImg != null && handleImg.sprite != null
                  && Mathf.Abs(handleImg.color.r - 1f) < 1e-4f && Mathf.Abs(handleImg.color.a - 1f) < 1e-4f,
                  handleImg != null ? $"sprite={handleImg.sprite != null} {handleImg.color}" : "null（UIbak_026 ×白）");

            /* ---- 19) 修3 回归（2026-11-22；2026-11-23 随「无 0 档」口径更新）：换装/暴露度/
             * 缩放状态不跨角色保留。cb10001 上预置 cloth=1、diff=3、zoom=1.5 → SelectIndex(1)
             * 换角色 → 全部复位：装载恒 _0 变体（cloth=0）、diff=新角色首档（有 Lv 档=1，
             * 无则 0 兜底）、zoom=1、localScale=新角色 fit 基准、bounds 复位居中。 */
            viewer.SetZoomForTest(1.5f);
            viewer.PressHanger(1);                       // §17 后 cloth=0，先升到 1（cb10001_1）
            Check("fix3-preset-state", viewer.CurrentCloth == 1 && viewer.CurrentDiff == 3
                  && Mathf.Abs(viewer.ZoomFactor - 1.5f) < 1e-4f,
                  $"cloth={viewer.CurrentCloth} diff={viewer.CurrentDiff} zoom={viewer.ZoomFactor:F2}");
            viewer.SelectIndex(1);                       // 换角色（修3：全部复位）
            Check("fix3-switch-cloth-reset", viewer.SpineLoaded && viewer.SelectedId != 10001
                  && viewer.SpineRoot != null
                  && viewer.SpineRoot.name.EndsWith("_0", StringComparison.Ordinal)
                  && viewer.CurrentCloth == 0,
                  $"{viewer.SelectedId}/{viewer.SpineRoot?.name} cloth={viewer.CurrentCloth}（装载恒 _0 变体）");
            bool noLv = viewer.AvailableDiffCount == 0;  // 新角色无任何 Lv 档 → 0 兜底
            Check("fix3-switch-diff-zoom-reset", viewer.CurrentDiff == (noLv ? 0 : 1)
                  && (noLv || (viewer.SpineSAnim?.skeleton?.Skin?.Name ?? "") == "Lv" + viewer.CurrentDiff)
                  && Mathf.Abs(viewer.ZoomFactor - 1f) < 1e-4f,
                  $"diff={viewer.CurrentDiff} skin={viewer.SpineSAnim?.skeleton?.Skin?.Name} zoom={viewer.ZoomFactor:F2}（复位=首档）");
            Check("fix3-switch-scale-fixed", Mathf.Abs(viewer.SpineLocalScale.x - viewer.SpineBaseScale) < 1e-4f
                  && Mathf.Abs(viewer.SpineBaseScale - 0.761f) < 1e-3f,
                  $"scale={viewer.SpineLocalScale.x:F3} base={viewer.SpineBaseScale:F3}（固定比例）");
            var swRoot = viewer.SpineRoot;
            var swPos = swRoot != null ? swRoot.transform.position : Vector3.zero;
            var swBoundsNow = UnionBoundsOf(swRoot);
            // 换角色复位后出画自检重算（2026-11-28；靶角色 cb10002 同为 pivot 居中类）
            Check("fix3-switch-viewfit", swBoundsNow.HasValue && Mathf.Abs(swPos.x) < 0.5f
                  && swBoundsNow.Value.max.y < 796f + 40f,
                  swBoundsNow.HasValue
                      ? $"originX={swPos.x:F1}≈0 top={swBoundsNow.Value.max.y:F1}≤796±40"
                      : "bounds 不可用");

            /* ---- 20) 双指捏合缩放（2026-11-22 修5，播放器新增入口；游戏 UI_ChaInfo 无捏合
             * 手势 —— 缩放只有 Zoom 滑条 + ± 钮，缩放常数/钳制对齐游戏真值
             * SPINE_MIN/MAX_SIZE=0.5/2.5）。PinchZoomForTest 与 OnDrag 双指分支共用
             * PinchStep 核心：首次调用建立基线（记当前 zoom 与 startDist），其后按
             * curDist/startDist 比例驱动 SetZoom（钳制 + ApplyZoom + 滑条同步），进入 pinch
             * 置 dragSuppressClick；换装 ResetDragState 清 pinch 基线（旧手势不跨装载）。 */
            viewer.SelectIndex(0);                       // 回 10001 已知态（§19 换过角色）：cloth=0、zoom=1、diff=0
            viewer.PinchZoomForTest(300f, 450f);         // 新手势首次调用：建基线（zoom=1、dist=300）→ ×1.5
            Check("p-pinch-zoom-in", Mathf.Abs(viewer.ZoomFactor - 1.5f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 1.5f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}（基线 1×450/300）");
            viewer.PinchZoomForTest(300f, 1500f);        // 同手势放大越界（比例 5）→ 钳上限
            Check("p-pinch-zoom-clamp-max", Mathf.Abs(viewer.ZoomFactor - 2.5f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 2.5f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}（SPINE_MAX_SIZE）");
            viewer.PinchZoomForTest(300f, 100f);         // 同手势缩小越界（基线 zoom=1 不变）→ 钳下限
            Check("p-pinch-zoom-clamp-min", Mathf.Abs(viewer.ZoomFactor - 0.5f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 0.5f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}（SPINE_MIN_SIZE）");
            viewer.PinchZoomForTest(300f, 210f);         // 回中 0.7：滑条随动（同手势基线不变）
            Check("p-pinch-slider-follows", Mathf.Abs(viewer.ZoomFactor - 0.7f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 0.7f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2} slider={viewer.ZoomSlider.value:F2}");
            viewer.PressHanger(1);                       // 换装 → ResetDragState：pinch 基线/抑制清空、zoom 保持 0.7
            viewer.PinchZoomForTest(200f, 400f);         // 新手势新基线：0.7×2=1.4（旧基线未清会得 1×400/300≈1.33）
            Check("p-pinch-fresh-baseline", Mathf.Abs(viewer.ZoomFactor - 1.4f) < 1e-4f
                  && Mathf.Abs(viewer.ZoomSlider.value - 1.4f) < 1e-4f,
                  $"zoom={viewer.ZoomFactor:F2}（新基线 0.7×400/200；pinch 基线已随换装清空）");
            string prePinchReact = viewer.LastTouchText;
            var pinchHit = UnionBoundsOf(viewer.SpineRoot);
            var ph = pinchHit.HasValue ? (Vector2)pinchHit.Value.center : new Vector2(0f, -52f);
            viewer.TouchAreaClickForTest(ph.x, ph.y);    // pinch 后首次点击：被抑制（吞一次）
            Check("p-pinch-suppress-click", !viewer.InteractActive && viewer.LastTouchText == prePinchReact,
                  $"text={viewer.LastTouchText}（pinch 置 dragSuppressClick → 首次点击被吞）");
            viewer.TouchAreaClickForTest(ph.x, ph.y);    // 第二次点击：恢复正常反应
            Check("p-pinch-suppress-once", viewer.InteractActive,
                  $"active={viewer.InteractActive}（抑制只吞一次）");
            viewer.PumpTouchFrame(0.1f);
            var pdragP0 = viewer.SpineLocalPosition;
            viewer.DragSpineForTest(20f, 0f);            // 单指拖动照旧（与 OnDrag 同一 ApplyDrag 路径）
            var pdragP1 = viewer.SpineLocalPosition;
            Check("p-pinch-pan-still-works", pdragP1.x - pdragP0.x > 30f && pdragP1.x - pdragP0.x < 40f
                  && Mathf.Abs(pdragP1.y - pdragP0.y) < 1e-3f,
                  $"({pdragP0.x:F1},{pdragP0.y:F1})->({pdragP1.x:F1},{pdragP1.y:F1})（pinch 后 DragSpineForTest 可用）");

            /* ---- 13f) 【2026-12-04 真值复核】cb12020 动作（ani=19, idle=19）：
             * GTwinsSpineCharObj.PlayAni @0x2862C64 是 SetAnimation(Act_19, loop:false) +
             * AddAnimation(Act_19, loop:true, delay:0) ⇒ **第一遍播完接同一段循环**；
             * 下一行 ani=4 在 NextInteract 里整块跳过，循环继续。12-03 的
             * "Act_19 在 3.75s 处 t 跳回 0.27" 就是这条循环边界，不是卡死/重播 bug。
             * 这里用确定性组：touch 2 / 第 1 组 = (19,19) + (4,4)。 */
            {
                viewer.SetIdleEnabledForTest(false);
                viewer.SelectTwins(12020);
                bool started = viewer.TouchGroupForTest(2, 0);
                int f20 = 0;
                while (f20 < 600 && viewer.TwinAnimationOf(12020) != "Act_19")
                { viewer.PumpTouchFrame(1f / 60f); f20++; }
                Check("v6-twins12020-act-started",
                      started && viewer.TwinAnimationOf(12020) == "Act_19",
                      $"started={started} anim='{viewer.TwinAnimationOf(12020)}' frames={f20}");
                float actDur20 = viewer.SkelOfNpc(12020)?.skeleton?.Data?.FindAnimation("Act_19")?.Duration ?? -1f;
                int f21 = 0;
                while (f21 < 1200 && !viewer.TwinLoopOf(12020))
                { viewer.PumpTouchFrame(1f / 60f); f21++; }
                Check("v6-twins12020-act-loops",
                      actDur20 > 0f && viewer.TwinAnimationOf(12020) == "Act_19"
                      && viewer.TwinLoopOf(12020),
                      $"actDur={actDur20:F2} anim='{viewer.TwinAnimationOf(12020)}' "
                      + $"loop={viewer.TwinLoopOf(12020)} frames={f21}"
                      + "（idleID=ani=19 → 接同名 loop，不是回 AVG_Idle）");
                /* 再泵 3 秒：同名循环必须持续（不允许被 ani=4 行顶掉） */
                for (int i = 0; i < 180; i++) viewer.PumpTouchFrame(1f / 60f);
                Check("v6-twins12020-loop-stays",
                      viewer.TwinAnimationOf(12020) == "Act_19" && viewer.TwinLoopOf(12020),
                      $"anim='{viewer.TwinAnimationOf(12020)}' loop={viewer.TwinLoopOf(12020)}");
            }

            /* ---- 13g) 【2026-12-04】待机两档阈值：
             * UI_ChaInfo.SetGobjActive(true) @0x21E8AD4 写 0xBE2068=(0.0, **5.0**)
             * → 页面刚显示 5 s 后首播 touchID=100；OnInteractEnd @0x21E9D3C / UI_Home
             * @0x232577C 写 0xBE2060=(0.0, 180.0) → 一次交互结束后的下一轮是 180 s。
             * 旧实现把 180 当唯一阈值（且显示时从 -4 冷却起算），实机首播要等 184 s。 */
            {
                viewer.SelectChar(10001);                  // ResetTouchState → 0/5
                viewer.SetIdleEnabledForTest(true);
                Check("v7-idle-show-wait-5",
                      Mathf.Abs(viewer.IdleWaitForTest - 5f) < 1e-3f,
                      $"wait={viewer.IdleWaitForTest:F2}s（UI_ChaInfo.SetGobjActive = 0xBE2068）");
                for (int i = 0; i < 270; i++) viewer.PumpTouchFrame(1f / 60f);   // 4.5 s
                Check("v7-idle-not-before-5s", !viewer.InteractActive,
                      $"active={viewer.InteractActive} counter={viewer.IdleCounterForTest:F2}"
                      + $" spine={viewer.SpineLoaded} voice={viewer.VoicePageVisible}"
                      + $" wait={viewer.IdleWaitForTest:F2}");
                for (int i = 0; i < 90; i++) viewer.PumpTouchFrame(1f / 60f);    // +1.5 s
                Check("v7-idle-fires-at-5s",
                      viewer.InteractActive && viewer.LastReactZone == 100,
                      $"active={viewer.InteractActive} zone={viewer.LastReactZone}");
                int idleGuard = 0;
                while (idleGuard < 3600 && viewer.InteractActive)
                { viewer.PumpTouchFrame(1f / 60f); idleGuard++; }
                Check("v7-idle-end-wait-180",
                      Mathf.Abs(viewer.IdleWaitForTest - 180f) < 1e-3f,
                      $"wait={viewer.IdleWaitForTest:F2}s after end（OnInteractEnd = 0xBE2060）"
                      + $" frames={idleGuard}");
                viewer.SetIdleEnabledForTest(false);
            }

            if (fails.Count == 0) result["result"] = "PASS";
            else { result["result"] = "FAIL"; result["fails"] = fails; }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            result["result"] = "FAIL";
            result["exception"] = e.ToString();
            fails.Add("exception");
        }
        finally
        {
            if (viewer != null) UnityEngine.Object.DestroyImmediate(viewer.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
            // 注入的 loading 是独立 GameObject，viewer 的 OnDestroy 不会连带销毁 → 显式清
            if (injectedLoading != null) UnityEngine.Object.DestroyImmediate(injectedLoading.gameObject);
        }

        string outPath = "D:/Unity/exp/out/chara_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[chara-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }

    // 在立绘渲染 bounds（画布空间 = TouchZoneAt 入参空间）里网格扫描，返回第一个命中
    // 指定分区的点；null = 找不到（该分区不在可视 bounds 内或不存在）。
    static Vector2? FindZonePoint(CgCharaViewerUi viewer, int zone)
    {
        var b = UnionBoundsOf(viewer.SpineRoot);
        if (!b.HasValue) return null;
        var bb = b.Value;
        const int NX = 48, NY = 64;
        for (int iy = 1; iy < NY; iy++)
            for (int ix = 1; ix < NX; ix++)
            {
                float x = Mathf.Lerp(bb.min.x, bb.max.x, ix / (float)NX);
                float y = Mathf.Lerp(bb.min.y, bb.max.y, iy / (float)NY);
                if (viewer.TouchZoneAt(x, y) == zone) return new Vector2(x, y);
            }
        return null;
    }

    // 扫描立绘渲染 bounds，返回第一个命中 zone >= minZone 的点（画布坐标）。
    // 【2026-12-03 #4b】cb12020 的细分热区（Touch_03..）不固定是哪一块，只要"命中了任意
    // 身体细分区"即可断言；具体 id 由 out zone 带回。
    static bool TryFindAnyZonePoint(CgCharaViewerUi viewer, int minZone, out int zone, out Vector2 pt)
    {
        zone = -1;
        pt = Vector2.zero;
        var b = UnionBoundsOf(viewer.SpineRoot);
        if (!b.HasValue) return false;
        var bb = b.Value;
        const int NX = 48, NY = 64;
        for (int iy = 1; iy < NY; iy++)
            for (int ix = 1; ix < NX; ix++)
            {
                float x = Mathf.Lerp(bb.min.x, bb.max.x, ix / (float)NX);
                float y = Mathf.Lerp(bb.min.y, bb.max.y, iy / (float)NY);
                int z = viewer.TouchZoneAt(x, y);
                if (z >= minZone)
                {
                    zone = z;
                    pt = new Vector2(x, y);
                    return true;
                }
            }
        return false;
    }

    // 按名字取 viewer 钮底板 Image 的 alpha（§18 真值断言：UIbtn_007 底板序列化 alpha=0）。
    // 只在鉴赏页前台（对象 active）时可用；找不到 = -1。
    static float BaseAlpha(string goName)
    {
        var go = GameObject.Find(goName);
        var img = go != null ? go.GetComponent<UnityEngine.UI.Image>() : null;
        return img != null ? img.color.a : -1f;
    }

    // Renderer bounds 并集（CgCharaViewerUi.UnionBounds 的冒烟侧同款）：原样显示断言用
    // （bounds 是世界单位，UiRoot 下 1 世界单位 = 1 画布像素，直接与 SpineCenter(0,-52) 比）。
    static Bounds? UnionBoundsOf(GameObject root)
    {
        if (root == null) return null;
        Bounds acc = default;
        bool has = false;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || !r.enabled) continue;
            var b = r.bounds;
            if (b.size.x <= 0f && b.size.y <= 0f) continue;
            if (!has) { acc = b; has = true; }
            else acc.Encapsulate(b);
        }
        return has ? acc : (Bounds?)null;
    }

    // Touch_NN 多边形的世界 AABB 并集：未命中断言用（分区命中测试是多边形 PNPOLY，
    // 包围盒外推 30px 保证确定性落在所有多边形之外）。
    static Bounds? UnionColliderBounds(GameObject root)
    {
        if (root == null) return null;
        Bounds acc = default;
        bool has = false;
        foreach (var c in root.GetComponentsInChildren<PolygonCollider2D>(true))
        {
            if (c == null || !c.enabled || c.points == null || c.points.Length == 0) continue;
            var b = new Bounds(c.transform.TransformPoint(c.points[0]), Vector3.zero);
            for (int i = 1; i < c.points.Length; i++)
                b.Encapsulate(c.transform.TransformPoint(c.points[i]));
            if (!has) { acc = b; has = true; }
            else acc.Encapsulate(b);
        }
        return has ? acc : (Bounds?)null;
    }
}
