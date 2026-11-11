// 设备端导入交互：只保留「选择文件夹」按钮与进度/错误文字。
// 目录选择交给系统内置的 ACTION_OPEN_DOCUMENT_TREE 界面（Java 插件），
// 这里不再有输入框、权限引导页或任何硬编码路径。
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public static class AndroidImportUi
    {
        static GameObject root;
        static Text message, status, primaryLabel;
        static Button primary;
        static Font font;
        static bool confirmed;

        static void EnsureUi()
        {
            if (root != null) return;
            if (UnityEngine.Object.FindObjectOfType<EventSystem>() == null)
                new GameObject("ImportEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            font = CgPlayerBootstrap.LoadUiFont();
            root = new GameObject("TkfmImportUi");
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10000;
            root.AddComponent<GraphicRaycaster>();

            NewPanel("Background", root.transform, new Color(0, 0, 0, 0.88f), Vector2.zero, Vector2.one);
            message = NewText("Message", root.transform, 25, TextAnchor.MiddleCenter,
                new Vector2(0.08f, 0.55f), new Vector2(0.92f, 0.92f));
            status = NewText("Status", root.transform, 22, TextAnchor.MiddleCenter,
                new Vector2(0.08f, 0.34f), new Vector2(0.92f, 0.54f));
            primary = NewButton("Primary", root.transform,
                new Vector2(0.12f, 0.18f), new Vector2(0.88f, 0.30f), out primaryLabel);
        }

        static GameObject NewPanel(string name, Transform parent, Color color, Vector2 amin, Vector2 amax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = amin; rt.anchorMax = amax;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            go.GetComponent<Image>().color = color;
            return go;
        }

        static Text NewText(string name, Transform parent, int size, TextAnchor align, Vector2 amin, Vector2 amax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = amin; rt.anchorMax = amax;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.color = Color.white;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = false;
            return t;
        }

        static Button NewButton(string name, Transform parent, Vector2 amin, Vector2 amax, out Text label)
        {
            var go = NewPanel(name, parent, new Color(0.20f, 0.42f, 0.72f, 1f), amin, amax);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            label = NewText("Label", go.transform, 26, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            return btn;
        }

        /// <summary>等用户点「选择文件夹」（系统选择器由此拉起）。取消后可再次点击。</summary>
        public static IEnumerator WaitForPick(Action<string> log)
        {
            EnsureUi();
            root.SetActive(true);
            message.text = "首次启动需要导入数据\n\n"
                + "点击下面按钮，在系统文件选择器里选中解压出来的 playerdata 文件夹，"
                + "然后点「使用此文件夹」。\n\n"
                + "不需要输入路径，也不需要额外权限。";
            status.text = "";
            primaryLabel.text = "选择文件夹";
            primary.onClick.RemoveAllListeners();
            confirmed = false;
            primary.onClick.AddListener(() => confirmed = true);
            yield return new WaitUntil(() => confirmed);
            log(AndroidDataImporter.TAG + " 用户点击选择文件夹");
        }

        /// <summary>进度/错误文字。</summary>
        public static void SetStatus(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            EnsureUi();
            status.text = msg;
        }

        public static void Hide()
        {
            if (root != null) { UnityEngine.Object.Destroy(root); root = null; }
        }
    }
}
