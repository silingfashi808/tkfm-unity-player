// 诊断2：枚举 UnityEditor.Android.Extensions 的 internal 类型，直接读 NDK 校验状态。

using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class DiagNdk2
{
    public static void Run()
    {
        Assembly asm = Assembly.Load("UnityEditor.Android.Extensions");
        foreach (var t in asm.GetTypes())
        {
            var full = t.FullName ?? "";
            if (!(full.Contains("NDK") || full.Contains("ExternalSDK") || full.Contains("ExtNDK"))) continue;
            Debug.Log("[Diag2] TYPE " + full);
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                Safe(() => f.GetValue(null), "  field " + f.Name);
            foreach (var p in t.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                Safe(() => p.GetValue(null, null), "  prop " + p.Name);
                // getter 也打印方法名，便于人工核对
            }
            foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (!m.IsSpecialName) Debug.Log("  method " + m.Name + "(" + string.Join(",", m.GetParameters().Select(x => x.ParameterType.Name)) + ")");
        }
        EditorApplication.Exit(0);
    }

    static void Safe(Func<object> get, string label)
    {
        try
        {
            var v = get();
            Debug.Log("[Diag2]" + label + " = " + (v is Exception e ? "EX:" + e.Message : v));
        }
        catch (Exception e) { Debug.Log("[Diag2]" + label + " <throw> " + (e.InnerException ?? e).Message); }
    }
}
