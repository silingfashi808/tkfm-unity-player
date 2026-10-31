// 一次性：把 Android 外部工具路径写进 EditorPrefs（批处理模式下没有 Preferences UI）。
// Unity 2022.3 的 AndroidExternalSDKSettings 读取这些键；NDK 校验失败时显式指定通常可绕过
// sdkmanager 远端清单拉取失败带来的探测问题。

using System.Linq;
using UnityEditor;
using UnityEngine;

public static class SetAndroidPaths
{
    const string Sdk = @"D:\Unity\2022.3.62f2\Editor\Data\PlaybackEngines\AndroidPlayer\SDK";
    const string Ndk = @"D:\Unity\2022.3.62f2\Editor\Data\PlaybackEngines\AndroidPlayer\NDK";
    const string Jdk = @"D:\Unity\2022.3.62f2\Editor\Data\PlaybackEngines\AndroidPlayer\OpenJDK";

    [MenuItem("Tools/Set Android Paths")]
    public static void Run()
    {
        // 关键：NDK 的真实 preference 键是按版本命名的 AndroidNdkRootR23B
        // （反汇编 UnityEditor.Android.Extensions: AndroidNDKRoot.DirectoryPreferenceKey）。
        EditorPrefs.SetString("AndroidNdkRootR23B", Ndk);
        EditorPrefs.SetString("AndroidNdkRoot", Ndk);   // 旧键，写了无害
        EditorPrefs.SetString("AndroidSdkRoot", Sdk);
        EditorPrefs.SetString("AndroidJdkRoot", Jdk);
        EditorPrefs.SetString("JdkPath", Jdk);
        // NDK 的环境变量兜底（AndroidNDKRoot.EnvironmentVarName）
        System.Environment.SetEnvironmentVariable("ANDROID_NDK_ROOT", Ndk);
        Debug.Log("[SetAndroidPaths] done. 当前值：");
        foreach (var k in new[] { "AndroidSdkRoot", "AndroidNdkRootR23B", "AndroidNdkRoot", "AndroidJdkRoot", "JdkPath" })
            Debug.Log($"  {k} = {EditorPrefs.GetString(k)}");
        EditorApplication.Exit(0);
    }
}
