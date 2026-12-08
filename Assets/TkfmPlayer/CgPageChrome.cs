// 可复用页头构件（2026-12-06 任务 C）：返回键 / 标题条 / 页签 Now 装饰。
//
// 单一真值来源 = 回忆板块页头（CgMemoriesUi，设计帧 1142×2588）：
//   返回键 UIbtn_043 276×120 @ 左 -13 / 中心距顶 168（anchor 0,1、pivot 0,0.5）
//   标题条 UIBak_024 全宽 122 高、中心距顶 440；同图 α0.5 叠加 + 48 号白字
//   页签行中心距顶 280、高 128；选中 Now 组 = 6 亮线 + 纹章 + 箭头 + 紫铭牌
//
// 回忆页画布按高度适配（1142×2588，K=1）直接用设计 px；图鉴两页与 CG 图鉴画布
// 720×1600 同样按高度适配，换算 K = 1600/2588 = 0.618239（见 CgPageChrome.K）。
// 所有几何都由设计 px × K 得到，保证三页返回键/标题条/页签与回忆页**同比例同距顶**。
//
// 素材：一律 CgMemoriesUi.ResolveUiSprite（数据根 memories/ui 优先 → APK 内置
// UiSeed/memories_ui 兜底）。取不到时各页可传入自己的 gallery/ui 加载器作最后回退。
// 9-slice 口径：素材按 PPU=100（= Canvas referencePixelsPerUnit）创建，Image.pixelsPerUnitMultiplier
// = 1/K → border 35 落在画布上就是 35×K，与回忆页（K=1、乘数 1）同比例。
using System;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public static class CgPageChrome
    {
        /// <summary>720×1600 画布（角色鉴赏/图鉴）相对回忆页设计帧 1142×2588 的换算系数。</summary>
        public const float K = 1600f / 2588f;

        // 设计 px 真值（回忆页同款）
        public const float BackW = 276f, BackH = 120f, BackX = -13f, BackY = -168f;
        public const float TitleBandH = 122f, TitleBandCenterY = 440f;
        public const float TabRowH = 128f, TabRowCenterY = 280f;

        // 画布 px（720×1600 口径）便捷常量
        public const float CanvasBackW = BackW * K;              // 170.57
        public const float CanvasBackH = BackH * K;              // 74.19
        public const float CanvasBackCenterY = -BackY * K;       // 103.87（BackY 是负的锚点偏移）
        public const float CanvasTitleCenterY = TitleBandCenterY * K;   // 272.03
        public const float CanvasTitleBandH = TitleBandH * K;    // 75.42
        public const float CanvasTabCenterY = TabRowCenterY * K; // 173.11
        public const float CanvasTabRowH = TabRowH * K;          // 79.13

        static readonly Vector4 BtnBackBorder = Vector4.zero;
        static readonly Vector4 TitleBorder = new Vector4(35, 35, 35, 35);
        static readonly Color TabIconColor = new Color(1f, 1f, 1f, 0.2353f);
        static readonly Color TabTitleColor = new Color(0.7294f, 0.4953f, 1f, 0.7843f);

        // ================================================================ 素材

        /// <summary>返回键素材：数据根 memories/ui → 内置种子；取不到再用各页自己的 gallery/ui 加载器。</summary>
        public static Sprite BackSprite(CgData data, Func<string, Sprite> galleryLoader = null)
        {
            Sprite sp = null;
            try { sp = CgMemoriesUi.ResolveUiSprite(data != null ? data.dataRoot : null, "btn_back", BtnBackBorder); }
            catch { /* 资源异常 → 回退各页加载器 */ }
            if (sp == null && galleryLoader != null) sp = galleryLoader("btn_back");
            return sp;
        }

        /// <summary>标题条素材：UIBak_024（border 35）。</summary>
        public static Sprite TitleSprite(CgData data, Func<string, Sprite> galleryLoader = null)
        {
            Sprite sp = null;
            try { sp = CgMemoriesUi.ResolveUiSprite(data != null ? data.dataRoot : null, "title_bg", TitleBorder); }
            catch { }
            if (sp == null && galleryLoader != null) sp = galleryLoader("title_bg");
            return sp;
        }

        static Sprite Decor(CgData data, string key)
        {
            try { return CgMemoriesUi.ResolveUiSprite(data != null ? data.dataRoot : null, key, Vector4.zero); }
            catch { return null; }
        }

        // ================================================================ 返回键

        /// <summary>左上返回键（UIbtn_043，Simple，不带文字）。几何与回忆页完全一致（×K）。</summary>
        public static GameObject BuildBackButton(Transform parent, CgData data, float K, Action onClick,
                                                 Func<string, Sprite> galleryLoader = null, string name = "BtnBack")
            => BuildBackButton(parent, BackSprite(data, galleryLoader), K, onClick, name);

        public static GameObject BuildBackButton(Transform parent, Sprite sprite, float K, Action onClick,
                                                 string name = "BtnBack")
        {
            var go = ImageNode(name, parent, sprite, Color.white, true);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 0.5f);
            rt.sizeDelta = new Vector2(BackW * K, BackH * K);
            rt.anchoredPosition = new Vector2(BackX * K, BackY * K);
            var img = go.GetComponent<Image>();
            img.type = Image.Type.Simple;      // UIbtn_043 自带箭头，不切九宫格
            img.raycastTarget = true;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            if (onClick != null) btn.onClick.AddListener(() => onClick());
            return go;
        }

        // ================================================================ 标题条

        /// <summary>全宽标题条（UIBak_024 九宫格 + 同图 α0.5 内层 + 居中白字）。中心距顶 440×K。</summary>
        public static GameObject BuildTitleBand(Transform parent, CgData data, Font font, float K,
                                                string text, out Text label)
            => BuildTitleBand(parent, TitleSprite(data), font, K, text, out label);

        public static GameObject BuildTitleBand(Transform parent, Sprite sprite, Font font, float K,
                                                string text, out Text label)
        {
            var band = ImageNode("TitleBar", parent, sprite, Color.white, false);
            var rt = (RectTransform)band.transform;
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(1, 1);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(0, TitleBandH * K);
            rt.anchoredPosition = new Vector2(0, -TitleBandCenterY * K);
            var img = band.GetComponent<Image>();
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 1f / K;   // 素材 PPU=1 → border 35 上屏 = 35×K
            img.raycastTarget = false;

            var inner = ImageNode("Sprite", band.transform, sprite, new Color(1, 1, 1, 0.5f), false);
            Stretch((RectTransform)inner.transform);
            var innerImg = inner.GetComponent<Image>();
            innerImg.type = Image.Type.Sliced;
            innerImg.pixelsPerUnitMultiplier = 1f / K;
            innerImg.raycastTarget = false;

            label = TextNode("TitleText", band.transform, font, Mathf.RoundToInt(48 * K),
                             Color.white, TextAnchor.MiddleCenter);
            var lrt = (RectTransform)label.transform;
            lrt.anchorMin = lrt.anchorMax = new Vector2(0.5f, 0.5f);
            lrt.pivot = new Vector2(0.5f, 0.5f);
            lrt.sizeDelta = new Vector2(1000 * K, 80 * K);
            lrt.anchoredPosition = Vector2.zero;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.text = text;
            return band;
        }

        // ================================================================ 页签 Now 装饰

        /// <summary>5 槽页签的选中装饰（回忆页 Now 组同款）：6×K 亮线 + 纹章 + 箭头 + 紫铭牌。
        /// 返回 Now 节点（页面据此 SetActive 切换选中态）。</summary>
        public static GameObject BuildTabNowDecor(RectTransform tabRt, CgData data, float K, float slotW,
                                                  float plaqueDesignW = 295f)
            => BuildTabNowDecor(tabRt, Decor(data, "tab_icon"), Decor(data, "tab_up"),
                                Decor(data, "tab_title"), K, slotW, plaqueDesignW);

        public static GameObject BuildTabNowDecor(RectTransform tabRt, Sprite icon, Sprite up, Sprite plaque,
                                                  float K, float slotW, float plaqueDesignW = 295f)
        {
            var now = new GameObject("Now", typeof(RectTransform));
            now.transform.SetParent(tabRt, false);
            var nrt = (RectTransform)now.transform;
            nrt.anchorMin = new Vector2(0, 0); nrt.anchorMax = new Vector2(1, 0);
            nrt.pivot = new Vector2(0.5f, 0);
            nrt.sizeDelta = new Vector2(0, 6f * K);
            nrt.anchoredPosition = Vector2.zero;

            var line = ImageNode("Line", now.transform, null, Color.white, false);
            Stretch((RectTransform)line.transform);

            var iconGo = ImageNode("Icon", now.transform, icon, TabIconColor, false);
            SetCentered(iconGo, 129f * K, 122f * K, 0f, 71f * K);

            var upGo = ImageNode("Up", now.transform, up, Color.white, false);
            SetCentered(upGo, 36f * K, 44f * K, 0f, 7.66f * K);
            upGo.transform.localRotation = Quaternion.Euler(0, 0, 90);

            var plaqueGo = ImageNode("Title", now.transform, plaque, TabTitleColor, false);
            SetCentered(plaqueGo, Mathf.Min(slotW, plaqueDesignW * K), 100f * K, 0f, 61f * K);
            return now;
        }

        // ================================================================ 原语

        static GameObject ImageNode(string name, Transform parent, Sprite sprite, Color color, bool raycast)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.type = Image.Type.Simple;
            img.raycastTarget = raycast;
            return go;
        }

        static Text TextNode(string name, Transform parent, Font font, int size, Color color, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = false;
            return t;
        }

        static void SetCentered(GameObject go, float w, float h, float x, float y)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, y);
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }
    }
}
