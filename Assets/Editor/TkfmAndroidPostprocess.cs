// Android Gradle 生成期后处理（仅编辑器，不进 player）。
//
// 与上一版的区别：不再依赖 MANAGE_EXTERNAL_STORAGE / 手输路径，改为 SAF 系统文件选择器。
// 本脚本做三件事：
//   1) 把 Assets/Editor/TkfmTreePicker.java.txt 写进 gradle 项目的 unityLibrary 源码目录，
//      让 Gradle 在构建时编译出 com.tkfm.cgplayer.TkfmTreePickerActivity；
//   2) 在生成的 manifest 里注册这个透明 Activity，并移除旧版注入的权限；
//   3) 分屏兜底（2026-11-15）：给 application / UnityPlayerActivity 幂等补
//      android:resizeableActivity="true"、把偏小的 android.max_aspect 抬到 >=2.4。
//      分屏被系统禁止的根因是 resizeableActivity="false"（实证见下方注释），
//      工程侧 androidResizableWindow 未必稳定写进最终 manifest，故加这层保险。
//
// 为什么这样写而不放 Assets/Plugins/Android/*.java：Unity 官方要求 Java 源码插件放在
// Assets 下普通目录（不能放 Plugins/Android 子目录），且需要 .meta 里勾选 Android 平台；
// 通过 IPostGenerateGradleAndroidProject 直接写 gradle 源码目录可绕开 .meta 平台配置，
// 且能精确控制写入位置（上一版已验证该回调在本工程可用）。
#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Android;
using UnityEngine;

public sealed class TkfmAndroidPostprocess : IPostGenerateGradleAndroidProject
{
    const string JavaClass = "com.tkfm.cgplayer.TkfmTreePickerActivity";
    const string ActivityXml =
        "    <activity android:name=\"com.tkfm.cgplayer.TkfmTreePickerActivity\" "
        + "android:theme=\"@android:style/Theme.Translucent.NoTitleBar\" "
        + "android:exported=\"false\" />\n";
    const string OldPermissionXml =
        "    <uses-permission android:name=\"android.permission.MANAGE_EXTERNAL_STORAGE\" />\n";

    // ---- 画幅自适应 / 分屏（2026-11-15）------------------------------------
    // 分屏的系统门槛是 Activity 的 resizeableActivity=true，而不是渲染：实证解析已构建 APK
    // D:/Unity/exp/out/apk/TkfmPlayer.v4_diag.apk 的二进制 AndroidManifest.xml（analysis/axml.py）
    // 得到 resizeableActivity="false"，系统据此直接禁止分屏/多窗口。工程侧 androidResizableWindow:1
    // 让 Unity 生成 true，但该字段在部分 2022 版本不会稳定写进最终 manifest，且 Google Play /
    // 第三方插件可能在 Gradle 合并期覆盖——故在 OnPostGenerateGradleAndroidProject 里做幂等兜底。
    // application 级是全局默认、activity 级可覆盖，两级都写最稳（Android 官方口径）。
    const string ResizeAttr = "android:resizeableActivity";
    const string UnityActivity = "com.unity3d.player.UnityPlayerActivity";
    // 20:9 = 2.222，超宽/分屏窗口还可能更宽；Unity 的 maxAspectRatio setter
    // （AndroidPlayerSettings.SetAndroidMaxAspectRatioInternal）只要求值 >= 1.86，无托管上限，
    // 故 ProjectSettings 取 2.4，兜底也按 >=2.4 收敛（不必再猜上限，见报告推导）。
    const float MaxAspectMin = 2.4f;
    static readonly string ResizeAttrEsc = Regex.Escape(ResizeAttr);

    public int callbackOrder => 100;

    /* 幂等修一个开始标签 <application ...> / <activity ...> 的 resizeableActivity：
     *   已是 "true"            -> 原样返回（重复构建不重复插入、不破坏 XML）；
     *   属性存在但值不是 true  -> 整段 attr=value 换成 "true"（兼容 false/'false'/"0"）；
     *   属性不存在              -> 插在元素名之后（避开自闭合 "/>" 的 '>' 落点）。
     * 只在真正改动时打 [TkfmPostprocess] 日志。 */
    static string FixResizeTag(string tag, string label)
    {
        if (Regex.IsMatch(tag, ResizeAttrEsc + @"\s*=\s*""true"""))
            return tag;
        string attrPattern = "(" + ResizeAttrEsc + @"\s*=\s*)(""[^""]*""|'[^']*')";
        if (Regex.IsMatch(tag, attrPattern))
        {
            Debug.Log("[TkfmPostprocess] " + label + " resizeableActivity 非 true -> true");
            return Regex.Replace(tag, attrPattern, "$1\"true\"");
        }
        Debug.Log("[TkfmPostprocess] " + label + " 缺 resizeableActivity -> 补 true");
        var m = Regex.Match(tag, @"^<[A-Za-z_][\w.\-]*");
        int pos = m.Success ? m.Length : Math.Max(1, tag.IndexOf('>'));
        return tag.Insert(pos, " " + ResizeAttr + "=\"true\"");
    }

    /* android.max_aspect 兜底：只在 meta-data 已存在且 android:value < MaxAspectMin 时抬高。
     * 不存在时【不新增】——Unity 的 androidMaxAspectRatio 会自己生成同名 meta-data，这里再插一份
     * 会重复冲突；取舍是「让工程字段管生成、本兜底只纠偏被插件改小的值」。 */
    static string FixMaxAspect(string s)
    {
        bool found = false;
        s = Regex.Replace(s, @"<meta-data\b[^>]*>", m =>
        {
            var tag = m.Value;
            if (!tag.Contains("android.max_aspect")) return tag;
            found = true;
            var vm = Regex.Match(tag, @"android:value\s*=\s*([""'])([^""']*)\1");
            if (!vm.Success) return tag;
            if (!float.TryParse(vm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return tag;                        // 资源引用/非法值：不动，避免破坏 XML
            if (v >= MaxAspectMin) return tag;    // 幂等：已达标
            string nv = MaxAspectMin.ToString("F1", CultureInfo.InvariantCulture);
            Debug.Log("[TkfmPostprocess] android.max_aspect " + vm.Groups[2].Value + " -> " + nv);
            int a = vm.Groups[2].Index, b = vm.Groups[2].Length;
            return tag.Substring(0, a) + nv + tag.Substring(a + b);
        });
        if (!found)
            Debug.Log("[TkfmPostprocess] 无 android.max_aspect meta-data，依赖 Unity androidMaxAspectRatio 生成（不新增，避免重复）");
        return s;
    }

    // 分屏系统门槛兜底：application 级（全局默认）+ UnityPlayerActivity 级（可覆盖默认）都补 true，
    // 再纠偏 android.max_aspect。整体幂等：返回改动后的 manifest，调用方比较前后串决定是否写回。
    static string ApplySplitScreenFixes(string s)
    {
        s = Regex.Replace(s, @"<application\b[^>]*>", m => FixResizeTag(m.Value, "application"));
        s = Regex.Replace(s, @"<activity\b[^>]*>", m =>
            m.Value.Contains(UnityActivity) ? FixResizeTag(m.Value, "UnityPlayerActivity") : m.Value);
        s = FixMaxAspect(s);
        return s;
    }

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "launcher")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "unityLibrary"))) break;
            }
            if (dir == null) return;

            // 1) Java 源码 -> unityLibrary/src/main/java/com/tkfm/cgplayer/
            string src = Path.Combine(Application.dataPath, "Editor", "TkfmTreePicker.java.txt");
            if (!File.Exists(src))
            {
                Debug.LogError("[TkfmPostprocess] 缺少 Java 源码模板：" + src);
                return;
            }
            string javaDir = Path.Combine(dir.FullName, "unityLibrary", "src", "main", "java", "com", "tkfm", "cgplayer");
            Directory.CreateDirectory(javaDir);
            string javaDst = Path.Combine(javaDir, "TkfmTreePickerActivity.java");
            File.WriteAllText(javaDst, File.ReadAllText(src));
            Debug.Log("[TkfmPostprocess] Java 源码 -> " + javaDst);

            // 2) manifest：注册透明 Activity、清掉旧版权限、分屏 resizeableActivity 兜底
            var files = Directory.GetFiles(dir.FullName, "AndroidManifest.xml", SearchOption.AllDirectories)
                .Where(f => !f.Replace('\\', '/').Contains("/build/") &&
                            !f.Replace('\\', '/').Contains("/intermediates/"))
                .ToArray();
            foreach (var f in files)
            {
                string s = File.ReadAllText(f);
                if (!s.Contains("<application")) continue;
                bool changed = false;
                if (!s.Contains(JavaClass))
                {
                    int end = s.LastIndexOf("</application>", StringComparison.Ordinal);
                    if (end >= 0) { s = s.Insert(end, ActivityXml); changed = true; }
                }
                if (s.Contains(OldPermissionXml)) { s = s.Replace(OldPermissionXml, ""); changed = true; }

                // 分屏兜底：仅在含 <application> 的 manifest 上做；ApplySplitScreenFixes 幂等，
                // 重复构建若已达标则不改串（changed 不置位），不会重复插入或破坏 XML。
                string before = s;
                s = ApplySplitScreenFixes(s);
                if (!string.Equals(s, before, StringComparison.Ordinal)) changed = true;

                if (changed)
                {
                    File.WriteAllText(f, s);
                    Debug.Log("[TkfmPostprocess] manifest -> " + f);
                }
            }
        }
        catch (Exception e) { Debug.LogError("[TkfmPostprocess] 后处理失败：" + e); }
    }
}
#endif
