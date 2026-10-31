// 诊断：为什么 Unity 说 NDK not found / invalid。
// 反射列出 UnityEditor.Android.Extensions 里的 NDK 相关静态成员与当前解析值。

using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class DiagNdk
{
    public static void Run()
    {
        Assembly asm = null;
        try { asm = Assembly.Load("UnityEditor.Android.Extensions"); }
        catch (Exception e) { Debug.Log("[DiagNdk] load fail: " + e.Message); EditorApplication.Exit(1); }

        foreach (var t in asm.GetExportedTypes())
        {
            var full = t.FullName;
            if (full == null || !(full.Contains("NDK") || full.Contains("ExternalSDK") || full.Contains("SDKManager"))) continue;
            Debug.Log("[DiagNdk] TYPE " + full);
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                SafeLog(() => f.GetValue(null), "field " + f.Name);
            foreach (var p in t.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                SafeLog(() => p.GetValue(null, null), "prop " + p.Name);
        }

        // EditorPrefs 里存的
        foreach (var k in new[] { "AndroidSdkRoot", "AndroidNdkRoot", "AndroidJdkRoot", "JdkPath" })
            Debug.Log($"[DiagNdk] prefs {k} = '{EditorPrefs.GetString(k)}'");
        EditorApplication.Exit(0);
    }

    static void SafeLog(Func<object> get, string label)
    {
        try { Debug.Log("[DiagNdk]   " + label + " = " + get()); }
        catch (Exception e) { Debug.Log("[DiagNdk]   " + label + " <err> " + e.InnerException?.Message ?? e.Message); }
    }
}
