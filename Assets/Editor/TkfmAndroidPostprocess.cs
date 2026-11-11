// Android Gradle 生成期后处理（仅编辑器，不进 player）。
//
// 与上一版的区别：不再依赖 MANAGE_EXTERNAL_STORAGE / 手输路径，改为 SAF 系统文件选择器。
// 本脚本做两件事：
//   1) 把 Assets/Editor/TkfmTreePicker.java.txt 写进 gradle 项目的 unityLibrary 源码目录，
//      让 Gradle 在构建时编译出 com.tkfm.cgplayer.TkfmTreePickerActivity；
//   2) 在生成的 manifest 里注册这个透明 Activity，并移除旧版注入的权限。
//
// 为什么这样写而不放 Assets/Plugins/Android/*.java：Unity 官方要求 Java 源码插件放在
// Assets 下普通目录（不能放 Plugins/Android 子目录），且需要 .meta 里勾选 Android 平台；
// 通过 IPostGenerateGradleAndroidProject 直接写 gradle 源码目录可绕开 .meta 平台配置，
// 且能精确控制写入位置（上一版已验证该回调在本工程可用）。
#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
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

    public int callbackOrder => 100;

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

            // 2) manifest：注册透明 Activity、清掉旧版权限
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
