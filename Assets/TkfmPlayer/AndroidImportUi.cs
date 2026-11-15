// 设备端导入交互：引导页（消息 + 一个主按钮 + Esc 取消）与进度/错误文字。
// 目录/文件选择交给系统内置选择器界面（Java 插件，tree/zip 两模式），
// 这里不再有输入框、权限引导页或任何硬编码路径。
// 【2026-11-14】抽成通用 WaitForIntro：首次导入（选择文件夹）与设置页
// 「导入/更新游戏包数据」（选择 zip → 结果页「完成」）共用同一套画布。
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

        /// <summary>WaitForIntro 因 Esc 退出时为 true（点击按钮/Esc 之外不会置位）。</summary>
        public static bool LastCancelled { get; private set; }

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
            yield return WaitForIntro(
                "首次启动需要导入数据\n\n"
                + "点击下面按钮，在系统文件选择器里选中解压出来的 playerdata 文件夹，"
                + "然后点「使用此文件夹」。\n\n"
                + "不需要输入路径，也不需要额外权限。",
                "选择文件夹", log);
        }

        /// <summary>
        /// 通用引导/结果页：显示 message + 主按钮 buttonText，等点击或 Esc。
        /// 点按钮 → 正常返回；Esc → LastCancelled=true 返回（调用方据此收尾）。
        /// 进度阶段的文字用 SetStatus 叠在下方，进入本方法时先清空。
        /// </summary>
        public static IEnumerator WaitForIntro(string message, string buttonText, Action<string> log)
        {
            EnsureUi();
            root.SetActive(true);
            SetMessage(message);
            ClearStatus();   // SetStatus("") 是 no-op，必须显式清（结果页不能残留上一步的进度文字）
            primaryLabel.text = buttonText;
            primary.onClick.RemoveAllListeners();
            confirmed = false;
            LastCancelled = false;
            primary.onClick.AddListener(() => confirmed = true);
            while (!confirmed)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    LastCancelled = true;
                    log(AndroidDataImporter.TAG + " Esc 取消（" + buttonText + "）");
                    yield break;
                }
                yield return null;
            }
            log(AndroidDataImporter.TAG + " 用户点击「" + buttonText + "」");
        }

        /// <summary>主消息文字（WaitForIntro 会重设；结果页/错误页可直接覆盖）。</summary>
        public static void SetMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            EnsureUi();
            message.text = msg;
        }

        /// <summary>进度/错误文字（空串忽略——进度回调里常见空帧，避免覆盖成空白闪烁）。</summary>
        public static void SetStatus(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            EnsureUi();
            status.text = msg;
        }

        /// <summary>显式清空状态行（结果页进入时用；SetStatus("") 是 no-op，清不掉残留）。</summary>
        public static void ClearStatus()
        {
            EnsureUi();
            if (status != null) status.text = "";
        }

        public static void Hide()
        {
            if (root != null) { UnityEngine.Object.Destroy(root); root = null; }
        }
    }
}
