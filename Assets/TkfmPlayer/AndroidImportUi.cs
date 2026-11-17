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
        static Text message, status, primaryLabel, secondaryLabel;
        static Button primary, secondary;
        static Font font;
        static bool confirmed;
        static int choice;   // 0=未选 1=主按钮 2=次按钮（仅 WaitForChoice 使用）

        /// <summary>WaitForIntro/WaitForChoice 因 Esc 退出时为 true（点击按钮/Esc 之外不会置位）。</summary>
        public static bool LastCancelled { get; private set; }

        /// <summary>WaitForChoice 的选择结果："primary" / "secondary"；Esc 取消时为 null。</summary>
        public static string LastChoice { get; private set; }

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
            // 次按钮（仅首次导入的二选一页用）：默认隐藏，WaitForChoice 打开、WaitForIntro 关掉。
            secondary = NewButton("Secondary", root.transform,
                new Vector2(0.12f, 0.05f), new Vector2(0.88f, 0.17f), out secondaryLabel);
            secondary.GetComponent<Image>().color = new Color(0.28f, 0.28f, 0.32f, 1f);
            secondary.gameObject.SetActive(false);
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

        /// <summary>
        /// 首次启动：两条路——原始数据包 zip（app 自己解析生成播放数据）/ 已解压的 playerdata 文件夹。
        /// 结果在 LastChoice（"primary"=zip，"secondary"=文件夹）；Esc 取消时 LastCancelled=true。
        /// </summary>
        public static IEnumerator WaitForPick(Action<string> log)
        {
            yield return WaitForChoice(
                "首次启动需要导入游戏数据\n\n"
                + "· 数据包 zip：游戏原始数据（files/data 里的 *.bundle）打成的 zip，"
                + "app 自己解析生成剧本/图鉴/文本。推荐。\n"
                + "· playerdata 文件夹：已经解压好、含 manifest.json 的完整数据目录。\n\n"
                + "不需要输入路径，也不需要额外权限。",
                "选择数据包 zip", "选择 playerdata 文件夹", log);
        }

        /// <summary>二选一引导页：主按钮 + 次按钮，等点击或 Esc（结果写 LastChoice / LastCancelled）。</summary>
        public static IEnumerator WaitForChoice(string message, string primaryText, string secondaryText,
                                                Action<string> log)
        {
            EnsureUi();
            root.SetActive(true);
            SetMessage(message);
            ClearStatus();
            primaryLabel.text = primaryText;
            secondaryLabel.text = secondaryText;
            secondary.gameObject.SetActive(true);
            primary.onClick.RemoveAllListeners();
            secondary.onClick.RemoveAllListeners();
            confirmed = false;
            choice = 0;
            LastCancelled = false;
            LastChoice = null;
            primary.onClick.AddListener(() => { choice = 1; confirmed = true; });
            secondary.onClick.AddListener(() => { choice = 2; confirmed = true; });
            while (!confirmed)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    LastCancelled = true;
                    log(AndroidDataImporter.TAG + " Esc 取消（首次导入选择页）");
                    secondary.gameObject.SetActive(false);
                    yield break;
                }
                yield return null;
            }
            LastChoice = choice == 2 ? "secondary" : "primary";
            secondary.gameObject.SetActive(false);
            log(AndroidDataImporter.TAG + " 用户点击「" + (choice == 2 ? secondaryText : primaryText) + "」");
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
            secondary.gameObject.SetActive(false);   // 单按钮页绝不能留着上一次的二选一次按钮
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
