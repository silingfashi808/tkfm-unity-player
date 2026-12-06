// CG 图鉴（Unity 侧）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgGallerySmoke.Run -logFile out/gallery_smoke.log
// 不依赖 Play Mode / MonoBehaviour.Update：CgGallery.Open/Select/ApplyFilter 都是同步的，
// 这里直接驱动并断言数据、角色条、网格、筛选和"点击播放"回调。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgGallerySmoke
{
    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[gallery-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgHeadlessSession session = null;
        CgGallery gallery = null;
        try
        {
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); }
            catch (Exception e) { Debug.LogException(e); }

            var go = new GameObject("CgGallerySmoke");
            gallery = go.AddComponent<CgGallery>();
            gallery.Initialize(null, session.Data, session.Runner, CgPlayerBootstrap.LoadUiFont());

            Check("total-chars", gallery.TotalCharacters == 214, gallery.TotalCharacters);   // 2026-11-22 归属修复后 = Femdom_C 全表（212 时代曾剔除错归的 10027/10081）
            Check("total-slots", gallery.TotalSlots == 626, gallery.TotalSlots);             // 槽位真值 = Femdom_C 调教房间表：642 房 - 16 空（doneAvgID=0）；2026-11-22 归属修复 621→626
            /* 【2026-11-15 二修】长加载窗口改分帧后的 edit-mode 回归：冒烟没有 PlayerLoop，
             * Open() 必须走「同步泵同一迭代器」直通路 —— 不起 StartCoroutine、迭代器跑完、
             * 状态同帧可断言；同时验证迭代器本身确实带 ≥1 个分帧点（运行时才生效）。 */
            gallery.ForceAsyncOpen = true;          // 模拟「运行时判定该分帧」，但仍在 edit-mode
            gallery.Open();
            Check("open-editmode-sync-path",
                  gallery.LastOpenWasAsync && !gallery.LastOpenUsedCoroutine && gallery.LastOpenDone,
                  $"async={gallery.LastOpenWasAsync} coroutine={gallery.LastOpenUsedCoroutine} done={gallery.LastOpenDone}");
            Check("open-has-frame-yields", gallery.LastOpenFrameYields >= 2,
                  gallery.LastOpenFrameYields + "（OpenPreFrames + OpenSettleFrames）");
            gallery.ForceAsyncOpen = false;
            Check("visible", gallery.Visible);
            // 背景 = 魔王寝室 bg0009（op9 同源，1024×2048；gallery/bg/bg0009.png → avgbg 兜底）
            Check("gallery-bg", gallery.BackgroundTexture != null
                    && gallery.BackgroundTexture.width == 1024 && gallery.BackgroundTexture.height == 2048,
                gallery.BackgroundTexture != null
                    ? $"{gallery.BackgroundTexture.width}x{gallery.BackgroundTexture.height}" : "null");
            // 名字带字体 = 思源黑体 Heavy（SourceHanSansCN-Heavy.otf）
            Check("sel-name-heavy-font",
                System.Text.RegularExpressions.Regex.IsMatch(gallery.SelNameFontName ?? "", "heavy",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                gallery.SelNameFontName);
            Check("strip-cards", gallery.StripCardCount == 214, gallery.StripCardCount);
            Check("textures-loaded", gallery.LoadedTextureCount >= 210, gallery.LoadedTextureCount);
            Check("grid-nonempty", gallery.GridCardCount == 3, gallery.GridCardCount);

            /* 【2026-11-17 P1】缩略图分批装载：
             * 上面这一轮是 edit-mode 同步直通（全量解码，兼容旧断言）；这里强制走异步窗口路径，
             * 断言「只解窗口 25 张 → 手动泵完 → 命中缓存不再重解」，再切回同步恢复全量缓存。
             * 【2026-11-22 选人不重定位】SelectCharacter 不再滚动条带（断言 select-no-reposition）：
             * 预取窗口改按视口位置排（首可见=0 → 25 张），选中卡若在窗口外按其索引直接入队兜底
             * （10088 在条带第 78 位 → 共 26 张）；远端窗口与驻留上限改由 ScrollStripForTest
             * 显式滚动驱动（10117 在第 100 位、10802 在第 200 位），Trim 逻辑本身不变。 */
            Check("thumb-sync-all", gallery.ThumbTexCount >= 210, gallery.ThumbTexCount);
            gallery.ForceStripAsync = true;
            gallery.ClearThumbCacheForTest();
            float nvpBefore = gallery.StripNormalizedPos;
            gallery.SelectCharacter(10088);
            Check("select-no-reposition", Mathf.Approximately(gallery.StripNormalizedPos, nvpBefore),
                $"{nvpBefore} -> {gallery.StripNormalizedPos}");
            Check("thumb-window-queued", gallery.ThumbPending == 26, gallery.ThumbPending);
            Check("thumb-not-all-loaded", gallery.ThumbTexCount == 0 && gallery.StripCardsWithTexture == 0,
                $"tex={gallery.ThumbTexCount} cards={gallery.StripCardsWithTexture}");
            gallery.PumpStripForTest();
            Check("thumb-window-loaded",
                gallery.ThumbPending == 0 && gallery.ThumbTexCount == 26 && gallery.StripCardsWithTexture == 26,
                $"pending={gallery.ThumbPending} tex={gallery.ThumbTexCount} cards={gallery.StripCardsWithTexture}");
            // 驻留上限 40：显式滚到两个远端位置（各 25 张窗口 + 15 张前向预取），
            // 解码队列消化期间也必须 Trim（否则停下滚动时会冲到 ~80 张 / 40MB）。
            gallery.ScrollStripForTest(100);
            gallery.PumpStripForTest();
            gallery.ScrollStripForTest(200);
            gallery.PumpStripForTest();
            Check("thumb-resident-cap", gallery.ThumbTexCount <= 40, gallery.ThumbTexCount);
            gallery.ForceStripAsync = false;
            gallery.ApplyFilter(0, 0, 0, "");        // Refresh(true) 重建条带 → 同步直通重新解满
            Check("thumb-restore-sync", gallery.ThumbTexCount >= 210, gallery.ThumbTexCount);

            /* 【2026-11-26 跨界面复用】角色图鉴（CgCharaGridUi）与 CG 图鉴共用一份已解码贴图。
             * 断言两件事：
             *   1) 同一数据根取到的仓库是**同一个实例**（不是各自 new 一份）；
             *   2) 同 id 的贴图在两边是**同一个 Texture2D 对象**（复用，不是各自解码）。
             * 第 2 条是复用的定义：若各自 LoadImage 一遍，引用相等就不成立。 */
            {
                var storeA = CgThumbStore.For(gallery.DataRootForTest);
                var storeB = CgThumbStore.For(gallery.DataRootForTest);
                Check("thumb-store-singleton", ReferenceEquals(storeA, storeB),
                    $"{storeA != null}/{storeB != null}");
                int probeId = gallery.FirstStripCharIdForTest;
                var texA = storeA.TryGet(probeId);
                var texB = storeB.TryGet(probeId);
                Check("thumb-store-shared-texture", texA != null && ReferenceEquals(texA, texB),
                    $"id={probeId} texA={(texA != null)} same={ReferenceEquals(texA, texB)}");
            }

            // 布局：标题在顶部；主区→筛选按钮带→角色条自上而下不重叠（搜索/筛选已并入弹窗）
            var rects = gallery.LayoutRects();
            foreach (var kv in rects)
                Debug.Log($"[gallery-smoke] rect {kv.Key} {kv.Value.xMin:F0},{kv.Value.yMin:F0} {kv.Value.width:F0}x{kv.Value.height:F0}");
            if (rects.TryGetValue("head", out var rHead) && rects.TryGetValue("back", out var rBack))
                Check("layout-back-in-head", rBack.yMin >= rHead.yMin - 1 && rBack.yMax <= rHead.yMax + 1,
                    $"back {rBack.yMin:F0}..{rBack.yMax:F0} in head {rHead.yMin:F0}..{rHead.yMax:F0}");
            if (rects.TryGetValue("head", out var rHeadT) && rects.TryGetValue("title", out var rTitle))
                Check("layout-title-below-head", rTitle.yMax <= rHeadT.yMin + 1f,
                    $"title.yMax={rTitle.yMax:F0} <= head.yMin={rHeadT.yMin:F0}");
            if (rects.TryGetValue("title", out var rTitle2) && rects.TryGetValue("main", out var rMain0))
                Check("layout-main-under-title", rMain0.yMax <= rTitle2.yMin + 1f,
                    $"main.yMax={rMain0.yMax:F0} <= title.yMin={rTitle2.yMin:F0}");
            // 2026-12-06 任务 C：页头几何与回忆页统一（画布单位 accessor，不受批跑屏幕尺寸影响）
            var gBack = gallery.BackButtonSize;
            Check("gallery-chrome-back",
                Mathf.Abs(gBack.x - CgPageChrome.CanvasBackW) < 0.1f
                && Mathf.Abs(gBack.y - CgPageChrome.CanvasBackH) < 0.1f
                && Mathf.Abs(gallery.BackCenterFromTop - CgPageChrome.CanvasBackCenterY) < 0.1f
                && Mathf.Abs(gallery.BackLeft - CgPageChrome.BackX * CgPageChrome.K) < 0.1f,
                $"size={gBack} centerTop={gallery.BackCenterFromTop:F2} left={gallery.BackLeft:F2}");
            Check("gallery-chrome-title",
                Mathf.Abs(gallery.TitleCenterFromTop - CgPageChrome.CanvasTitleCenterY) < 0.1f
                && Mathf.Abs(gallery.TitleBandHeight - CgPageChrome.CanvasTitleBandH) < 0.2f,
                $"centerTop={gallery.TitleCenterFromTop:F2} h={gallery.TitleBandHeight:F2}");
            {
                int backClicks = 0;
                gallery.OnBackRequested = () => backClicks++;
                var gbGo = GameObject.Find("GalleryBtnBack");
                var gbBtn = gbGo != null ? gbGo.GetComponent<UnityEngine.UI.Button>() : null;
                Check("gallery-back-button-exists", gbBtn != null, gbGo != null ? gbGo.name : "null");
                if (gbBtn != null) gbBtn.onClick.Invoke();
                Check("gallery-back-callback", backClicks == 1, backClicks);
                gallery.OnBackRequested = null;
            }
            if (rects.TryGetValue("head", out var rHead2) && rects.TryGetValue("filterBtn", out var rBtn)
                && rects.TryGetValue("main", out var rMain) && rects.TryGetValue("strip", out var rStrip))
            {
                Check("layout-main-under-head", rMain.yMax <= rHead2.yMin + 1f, $"{rMain.yMax:F0}<={rHead2.yMin:F0}");
                // 2026-11-08：筛选带删除；主区底 = 条带顶 + 76 的按钮预留行，按钮浮在条带右上角
                Check("layout-main-meets-strip", rStrip.yMax <= rMain.yMin + 1f,
                    $"strip.yMax={rStrip.yMax:F0} <= main.yMin={rMain.yMin:F0}");
                Check("layout-btn-above-strip", rBtn.yMin >= rStrip.yMax - 1f && rBtn.yMax <= rMain.yMin + 1f,
                    $"btn {rBtn.yMin:F0}..{rBtn.yMax:F0} strip.yMax={rStrip.yMax:F0} main.yMin={rMain.yMin:F0}");
                if (rects.TryGetValue("gridCard0", out var rCard))
                    Check("layout-card-in-main", rCard.xMin >= rMain.xMin - 1 && rCard.xMax <= rMain.xMax + 1
                        && rCard.yMin >= rMain.yMin - 1 && rCard.yMax <= rMain.yMax + 1,
                        $"{rCard.xMin:F0},{rCard.yMin:F0} {rCard.width:F0}x{rCard.height:F0}");
                if (rects.TryGetValue("stripCard0", out var rSc))
                    Check("layout-stripcard-in-strip", rSc.yMin >= rStrip.yMin - 1 && rSc.yMax <= rStrip.yMax + 1
                        && rSc.height <= rStrip.height, $"{rSc.height:F0}<={rStrip.height:F0}");
                // 2026-11-08：角色条/筛选带整体上移 BottomGap，屏幕底边要露出一条背景
                Check("layout-strip-lifted", rStrip.yMin > 0.5f, rStrip.yMin);
            }

            // 筛选入口按钮 + 弹窗（2026-11-08 合并搜索+筛选）
            Check("popup-default-closed", !gallery.IsFilterPopupOpen);
            Check("filter-btn-exists", GameObject.Find("FilterOpenBtn") != null);
            gallery.OpenFilterPopup();
            Check("popup-opens", gallery.IsFilterPopupOpen);
            Check("popup-toggles",
                gallery.PopupKindCount == 5 && gallery.PopupPropCount == 5 && gallery.PopupRareCount == 4,
                $"{gallery.PopupKindCount}/{gallery.PopupPropCount}/{gallery.PopupRareCount}");
            var rects2 = gallery.LayoutRects();
            if (rects2.TryGetValue("popup", out var rPop) && rects2.TryGetValue("popupSearch", out var rPSearch))
                Check("popup-search-in-panel",
                    rPop.xMin - 1 <= rPSearch.xMin && rPSearch.xMax <= rPop.xMax + 1
                    && rPSearch.yMax <= rPop.yMax + 1,
                    $"popup {rPop.xMin:F0},{rPop.yMin:F0} {rPop.width:F0}x{rPop.height:F0} search {rPSearch.width:F0}x{rPSearch.height:F0}");

            /* 2026-11-29：弹窗与角色图鉴 CgCharaGridUi 统一 —— 面板 660×1000、四节
             *（分类→职业→属性→稀有度），CG 侧取不到值的档位灰禁：
             *   稀有度 N（N 稀有度角色没有 CG）、分类 敌人/换装·双人·未归类（只有 spines[]，无 CG）。
             * 分类「全部」= 默认态，「单人」= 等价全集（chars[] 214 人全为单人）。 */
            Check("popup-panel-size-unified",
                Mathf.Approximately(gallery.PopupPanelSize.x, 660f)
                && Mathf.Approximately(gallery.PopupPanelSize.y, 1000f),
                gallery.PopupPanelSize.ToString());
            // 几何：四节 + 底部按钮全在面板内，且自上而下不重叠
            //（分类 → 职业 → 属性 → 稀有度 → 恢复默认/确定）
            {
                var bs = gallery.PopupSectionBounds();
                var panelB = bs.TryGetValue("Panel", out var pb) ? pb : default(Bounds);
                string detail = "";
                bool inside = true;
                foreach (var kv in bs)
                {
                    if (kv.Key == "Panel") continue;
                    if (kv.Value.min.y < panelB.min.y - 1f || kv.Value.max.y > panelB.max.y + 1f
                        || kv.Value.min.x < panelB.min.x - 1f || kv.Value.max.x > panelB.max.x + 1f)
                    {
                        inside = false;
                        detail += $"{kv.Key}[{kv.Value.min.y:F0}..{kv.Value.max.y:F0}] ";
                    }
                }
                Check("popup-sections-inside-panel", inside, detail.Length > 0 ? detail : "all inside");
                string[] chain = { "Bar_Category", "Row_Category", "Bar_Kind", "Row_Kind",
                                   "Bar_Prop", "Row_Prop", "Bar_Rare", "RareRow" };
                bool ordered = true;
                float prev = float.MaxValue;
                for (int i = 0; i < chain.Length; i++)
                {
                    if (!bs.TryGetValue(chain[i], out var b)) { ordered = false; detail += $"missing:{chain[i]} "; continue; }
                    if (b.center.y >= prev) { ordered = false; detail += $"order:{chain[i]} "; }
                    prev = b.center.y;
                }
                Check("popup-sections-ordered", ordered,
                    detail.Length > 0 ? detail : "category→kind→prop→rare 自上而下");
                if (bs.TryGetValue("RareRow", out var rr) && bs.TryGetValue("BtnReset", out var rb))
                    Check("popup-rare-above-buttons", rr.min.y > rb.max.y + 1f,
                        $"rareRow.bottom={rr.min.y:F0} btn.top={rb.max.y:F0}");
            }
            Check("popup-category-section",
                gallery.PopupCategoryCount == 5 && gallery.ActiveCategory == "all"
                && !gallery.CategoryDisabledOf("all") && !gallery.CategoryDisabledOf("solo")
                && gallery.CategoryDisabledOf("enemy") && gallery.CategoryDisabledOf("twins")
                && gallery.CategoryDisabledOf("unclassified"),
                $"n={gallery.PopupCategoryCount} cat={gallery.ActiveCategory}");
            Check("popup-rare-n-disabled", gallery.RarityDisabledOf(0) && !gallery.RarityDisabledOf(1),
                $"n={gallery.RarityDisabledOf(0)} r={gallery.RarityDisabledOf(1)}");
            var catSoloGo = GameObject.Find("Cat_solo");
            var catSoloBtn = catSoloGo != null ? catSoloGo.GetComponent<UnityEngine.UI.Button>() : null;
            var catEnemyGo = GameObject.Find("Cat_enemy");
            Check("popup-cat-solo-button", catSoloBtn != null, catSoloGo != null ? catSoloGo.name : "null");
            Check("popup-cat-enemy-disabled",
                catEnemyGo != null && catEnemyGo.GetComponent<UnityEngine.UI.Button>() == null,
                catEnemyGo != null ? catEnemyGo.name : "null");
            if (catSoloBtn != null) catSoloBtn.onClick.Invoke();
            Check("popup-cat-solo-keeps-all",
                gallery.ActiveCategory == "solo" && gallery.StripCardCount == gallery.TotalCharacters,
                $"cat={gallery.ActiveCategory} cards={gallery.StripCardCount}/{gallery.TotalCharacters}");
            gallery.SelectCategory("enemy");         // 灰禁分类：直调也应被忽略
            Check("popup-cat-disabled-ignored", gallery.ActiveCategory == "solo", gallery.ActiveCategory);
            var catAllGo = GameObject.Find("Cat_all");
            var catAllBtn = catAllGo != null ? catAllGo.GetComponent<UnityEngine.UI.Button>() : null;
            if (catAllBtn != null) catAllBtn.onClick.Invoke();
            Check("popup-cat-back-all",
                gallery.ActiveCategory == "all" && gallery.StripCardCount == gallery.TotalCharacters,
                $"cat={gallery.ActiveCategory} cards={gallery.StripCardCount}");

            gallery.CloseFilterPopup();
            Check("popup-closes", !gallery.IsFilterPopupOpen);

            // 角色卡属性控件（2026-11-07）：属性竖线 + 稀有度字样 + 职业图标（游戏解包图形）
            Check("strip-attr-widgets",
                GameObject.Find("ElemLine") != null && GameObject.Find("RareWord") != null
                && GameObject.Find("KindIcon") != null,
                $"elem={GameObject.Find("ElemLine") != null} rare={GameObject.Find("RareWord") != null} kind={GameObject.Find("KindIcon") != null}");

            // 双星之红 安丝蒂：3 个槽（10881/10882/10883）
            gallery.ApplyFilter(0, 0, 0, "");
            gallery.SelectCharacter(10088);
            Check("select-10088", gallery.SelectedCharacter == 10088, gallery.SelectedCharacter);
            Check("grid-10088", gallery.GridCardCount == 3, gallery.GridCardCount);
            // 名字带只显示选中角色全名（2026-11-07 改版：卡内无文字，名字在条带下方）
            Check("sel-name-single", gallery.SelectedCharacterName == "双星之红\u3000安丝蒂",
                gallery.SelectedCharacterName);

            // 魔管家 艾可：3 个槽（10091/10092/10093）
            gallery.SelectCharacter(10009);
            Check("grid-10009", gallery.GridCardCount == 3, gallery.GridCardCount);

            // 偶像 伊布力斯：Femdom_C 真值 [10251, 空, 10252]（第二房间仅道具奖励）
            // → 2 卡 + h2 空位占位卡；h3 = 10252（H事件2），共演的 11282 不属于她的房间
            gallery.SelectCharacter(10025);
            Check("grid-10025-empty-slot", gallery.GridCardCount == 3
                && GameObject.Find("G_empty_2") != null
                && GameObject.Find("G_10251") != null && GameObject.Find("G_10252") != null
                && GameObject.Find("G_11282") == null,
                $"children={gallery.GridCardCount}");
            gallery.SelectCharacter(10001);

            // 三维筛选：水 41 人；水+SR 3 人；水+SR+治疗 1 人
            gallery.ApplyFilter(2, 0, 0, "");
            Check("filter-water", gallery.StripCardCount == 41, gallery.StripCardCount);
            gallery.ApplyFilter(2, 2, 0, "");
            Check("filter-water-sr", gallery.StripCardCount == 3, gallery.StripCardCount);
            gallery.ApplyFilter(2, 2, 3, "");
            Check("filter-water-sr-heal", gallery.StripCardCount == 1, gallery.StripCardCount);
            Check("filter-active", gallery.ActiveElement == 2 && gallery.ActiveRarity == 2 && gallery.ActiveKind == 3,
                $"{gallery.ActiveElement}/{gallery.ActiveRarity}/{gallery.ActiveKind}");

            // 搜索：角色名
            gallery.ApplyFilter(0, 0, 0, "艾可");
            Check("search-name", gallery.StripCardCount > 0, gallery.StripCardCount);
            // ApplyFilter 的词要同步进弹窗搜索框
            gallery.OpenFilterPopup();
            Check("popup-search-sync", gallery.PopupSearchText == "艾可", gallery.PopupSearchText);
            gallery.CloseFilterPopup();

            // 搜索：剧本号 → 选中艾可；点真实 uGUI Button 播放 10091
            gallery.ApplyFilter(0, 0, 0, "10091");
            Check("search-script", gallery.GridCardCount == 1, gallery.GridCardCount);
            Check("search-script-char", gallery.SelectedCharacter == 10009, gallery.SelectedCharacter);
            var cardGo = GameObject.Find("G_10091");
            var cardBtn = cardGo != null ? cardGo.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-button-exists", cardBtn != null, cardGo != null ? cardGo.name : "null");
            if (cardBtn != null) cardBtn.onClick.Invoke();
            Check("play-closes-gallery", !gallery.Visible);
            Check("play-script-id", session.Runner.scriptId == "10091", session.Runner.scriptId);

            /* 【2026-12-01】角色鉴赏「跳 CG」入口：OpenAtCharacter(id) 把目标挂 pending，
             * 由第一次 Refresh 消费（Play 模式 Open 是分帧协程，紧接的 Select 会被覆盖，
             * 所以必须走 pending 而不是 Open()+Select）。这里顺带验证 pending 会被吃掉。 */
            gallery.OpenAtCharacter(10001);
            Check("open-at-character", gallery.SelectedCharacter == 10001
                  && gallery.PendingSelectForTest == -1,
                  $"sel={gallery.SelectedCharacter} pending={gallery.PendingSelectForTest} "
                  + $"q='{gallery.Query}' el={gallery.ActiveElement} r={gallery.ActiveRarity} "
                  + $"k={gallery.ActiveKind} cat={gallery.ActiveCategory}");

            // 新补的 19 页：10001 第 1 槽 = 10011 → cg10012 必须在 playerdata 里可播
            gallery.Open();
            gallery.ApplyFilter(0, 0, 0, "10011");
            Check("search-10011-char", gallery.SelectedCharacter == 10001, gallery.SelectedCharacter);
            Check("page-10012", session.Data.HasPage("cg10012"));
            var pg = session.Data.GetPage("cg10012");
            Check("bundle-10012", pg != null && !string.IsNullOrEmpty(pg.bundleFile)
                && File.Exists(session.Data.BundlePath(pg.bundleFile)),
                pg != null ? pg.bundleFile : "no page");
            var cardGo2 = GameObject.Find("G_10011");
            var cardBtn2 = cardGo2 != null ? cardGo2.GetComponent<UnityEngine.UI.Button>() : null;
            Check("grid-button-10011", cardBtn2 != null, cardGo2 != null ? cardGo2.name : "null");
            if (cardBtn2 != null) cardBtn2.onClick.Invoke();
            Check("play-10011", session.Runner.scriptId == "10011", session.Runner.scriptId);

            if (fails.Count == 0)
            {
                result["result"] = "PASS";
            }
            else
            {
                result["result"] = "FAIL";
                result["fails"] = fails;
            }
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
            if (gallery != null) UnityEngine.Object.DestroyImmediate(gallery.gameObject);
        }

        string outPath = "D:/Unity/exp/out/gallery_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[gallery-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }
}
