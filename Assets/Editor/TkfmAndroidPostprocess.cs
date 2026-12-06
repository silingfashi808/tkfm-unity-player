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
    /* 2026-12-06 进程级重启跳板（ProcessPhoenix 模式，见 TkfmRestart.java.txt）：
     * 必须跑在独立进程 :restart —— Unity 的 UnityPlayerActivity.onDestroy() 会
     * Process.killProcess(myPid())，同进程跳板会被一起杀掉，来不及重启。
     * 独立 taskAffinity 让它不混进 app 任务栈（主进程 CLEAR_TASK 冷启动时不受影响）；
     * excludeFromRecents/noHistory 让它不出现在最近任务里；exported=false 禁止外部拉起。 */
    const string RestartClass = "com.tkfm.cgplayer.TkfmRestartActivity";
    const string RestartActivityXml =
        "    <activity android:name=\"com.tkfm.cgplayer.TkfmRestartActivity\" "
        + "android:process=\":restart\" "
        + "android:taskAffinity=\"com.tkfm.cgplayer.restart\" "
        + "android:theme=\"@android:style/Theme.Translucent.NoTitleBar\" "
        + "android:exported=\"false\" "
        + "android:excludeFromRecents=\"true\" "
        + "android:noHistory=\"true\" />\n";
    const string OldPermissionXml =
        "    <uses-permission android:name=\"android.permission.MANAGE_EXTERNAL_STORAGE\" />\n";

    /* 自适应图标（任务 D，2026-12-06）：
     * Unity 的 Android 图标槽位（TkfmAppIcon.Apply 写入）会生成本地 mipmap，但自适应
     * 图标的前景/背景合成层由这里确定性落盘，避免不同 Unity 小版本生成名不一致：
     *   mipmap-anydpi-v26/app_icon.xml       background=@color/tkfm_app_icon_bg
     *                                        foreground=@mipmap/tkfm_app_icon_fg
     *   mipmap-anydpi-v26/app_icon_round.xml 同上（manifest 的 roundIcon 也指向它）
     *   values/tkfm_app_icon.xml             #FF181520（仅 unityLibrary 定义一份）
     *   mipmap-{xxxhdpi..mdpi}/tkfm_app_icon_fg.png  432/324/216/162/108
     * （81 没有对应 dpi 桶，忽略；mdpi=108 是 Android 108dp 前景的基准密度。）
     *
     * 【必须写两个模块】Unity 2022 的 Gradle 工程把 app_icon.png / app_icon_round.xml
     * 放在 `launcher/src/main/res`（application 模块），而 unityLibrary 只是依赖库；
     * Android 资源合并时 application 模块同名资源优先。只写 unityLibrary 时，APK 里
     * 实际生效的仍是 launcher 自带的 ic_launcher_background/foreground 默认图标
     * （2026-12-06 第一次 --alt 构建实测 adaptive-xml 仍是 ic_launcher_*）。
     * 因此两个模块都写；重复构建按内容比较，零写入。 */
    const string AdaptiveIconXml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<adaptive-icon xmlns:android=\"http://schemas.android.com/apk/res/android\">\n"
        + "    <background android:drawable=\"@color/tkfm_app_icon_bg\" />\n"
        + "    <foreground android:drawable=\"@mipmap/tkfm_app_icon_fg\" />\n"
        + "</adaptive-icon>\n";
    const string AdaptiveColorXml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<resources>\n"
        + "    <color name=\"tkfm_app_icon_bg\">#FF181520</color>\n"
        + "</resources>\n";
    static readonly string[,] AdaptiveForegrounds =
    {
        { "xxxhdpi", "432" },
        { "xxhdpi", "324" },
        { "xhdpi", "216" },
        { "hdpi", "162" },
        { "mdpi", "108" },
    };

    // Java 模板 → gradle 源码文件名。新增 Java 类只需在这里加一行 + 一份 *.java.txt。
    // （2026-12-06 从单文件改成表：原 TkfmTreePickerActivity 的写入路径与日志保持不变。）
    static readonly string[,] JavaSources =
    {
        { "TkfmTreePicker.java.txt", "TkfmTreePickerActivity.java" },
        { "TkfmRestart.java.txt", "TkfmRestartActivity.java" },
    };

    // manifest 里要注册的 Activity（class 名, 片段）。幂等：已含 class 名就跳过。
    static readonly string[,] Activities =
    {
        { JavaClass, ActivityXml },
        { RestartClass, RestartActivityXml },
    };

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

    // 按内容写文本：相同则零写入（幂等）。
    static void WriteIfChanged(string file, string text, ref int changed)
    {
        if (File.Exists(file) && string.Equals(File.ReadAllText(file), text, StringComparison.Ordinal))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, text);
        changed++;
    }

    // 按字节拷 PNG：相同则零写入（幂等）。
    static bool CopyIfChanged(string src, string dst, ref int changed)
    {
        if (!File.Exists(src))
        {
            Debug.LogError("[TkfmPostprocess] 缺图标源文件：" + src);
            return false;
        }
        if (File.Exists(dst) && File.ReadAllBytes(src).SequenceEqual(File.ReadAllBytes(dst)))
            return true;
        Directory.CreateDirectory(Path.GetDirectoryName(dst));
        File.Copy(src, dst, true);
        changed++;
        return true;
    }

    /* 自适应图标落盘：app_icon.xml + app_icon_round.xml 覆盖 Unity 生成的自适应 XML
     * （若同名），五个 dpi 桶提供前景。所有路径在模块的 src/main/res。
     *
     * color 资源只允许定义一份（review 要求）：统一由 unityLibrary 提供，launcher 的
     * app_icon.xml 通过资源合并引用同一个 @color/tkfm_app_icon_bg；launcher 里若残留
     * 旧版写入的同名 values 文件则删除，避免重复定义。 */
    static void ApplyAdaptiveIcon(string resDir, bool ownColor)
    {
        int changed = 0;
        WriteIfChanged(Path.Combine(resDir, "mipmap-anydpi-v26", "app_icon.xml"), AdaptiveIconXml, ref changed);
        WriteIfChanged(Path.Combine(resDir, "mipmap-anydpi-v26", "app_icon_round.xml"), AdaptiveIconXml, ref changed);

        string colorFile = Path.Combine(resDir, "values", "tkfm_app_icon.xml");
        if (ownColor)
        {
            WriteIfChanged(colorFile, AdaptiveColorXml, ref changed);
        }
        else if (File.Exists(colorFile))
        {
            File.Delete(colorFile);
            changed++;
        }

        string srcDir = Path.Combine(Application.dataPath, "TkfmPlayer", "Icons", "Android");
        for (int i = 0; i < AdaptiveForegrounds.GetLength(0); i++)
        {
            string dpi = AdaptiveForegrounds[i, 0];
            string size = AdaptiveForegrounds[i, 1];
            string src = Path.Combine(srcDir, "app_icon_fg_" + size + ".png");
            string dst = Path.Combine(resDir, "mipmap-" + dpi, "tkfm_app_icon_fg.png");
            CopyIfChanged(src, dst, ref changed);
        }
        Debug.Log("[TkfmPostprocess] adaptive icon -> " + resDir
                  + (changed > 0 ? $"（写入 {changed} 个文件）" : "（已是最新，零写入）"));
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
            //    2026-12-06 起支持多个模板（原来的 tree picker 写入路径/日志逐字不变）。
            string javaDir = Path.Combine(dir.FullName, "unityLibrary", "src", "main", "java", "com", "tkfm", "cgplayer");
            Directory.CreateDirectory(javaDir);
            for (int i = 0; i < JavaSources.GetLength(0); i++)
            {
                string src = Path.Combine(Application.dataPath, "Editor", JavaSources[i, 0]);
                if (!File.Exists(src))
                {
                    Debug.LogError("[TkfmPostprocess] 缺少 Java 源码模板：" + src);
                    continue;
                }
                string javaDst = Path.Combine(javaDir, JavaSources[i, 1]);
                File.WriteAllText(javaDst, File.ReadAllText(src));
                Debug.Log("[TkfmPostprocess] Java 源码 -> " + javaDst);
            }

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
                for (int i = 0; i < Activities.GetLength(0); i++)
                {
                    if (s.Contains(Activities[i, 0])) continue;
                    int end = s.LastIndexOf("</application>", StringComparison.Ordinal);
                    if (end >= 0) { s = s.Insert(end, Activities[i, 1]); changed = true; }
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

            // 3) 自适应图标：v26 XML（app_icon + app_icon_round）+ 背景色 + 前景 mipmap。
            //    必须同时写 unityLibrary（任务口径路径）与 launcher（application 模块，
            //    资源合并优先级更高），否则 APK 里仍生效 launcher 的默认图标。
            //    color 只由 unityLibrary 定义一份，launcher 引用同一个资源名。
            string unityRes = Path.Combine(dir.FullName, "unityLibrary", "src", "main", "res");
            ApplyAdaptiveIcon(unityRes, true);
            string launcherRes = Path.Combine(dir.FullName, "launcher", "src", "main", "res");
            if (Directory.Exists(Path.Combine(dir.FullName, "launcher")))
                ApplyAdaptiveIcon(launcherRes, false);
        }
        catch (Exception e) { Debug.LogError("[TkfmPostprocess] 后处理失败：" + e); }
    }
}
#endif
