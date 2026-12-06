// APK 图标应用（任务 D，2026-12-06，仅编辑器）。
//
// Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//   -executeMethod TkfmAppIcon.Apply -logFile out/app_icon_apply.log -quit
//
// 做两件事（幂等，可重复执行）：
//   1) 把 Assets/TkfmPlayer/Icons/Android/app_icon_*.png 的导入设置统一成：
//      Default、sRGB、Alpha Is Transparency（仅前景）、无 mipmap、Clamp、
//      Bilinear、Uncompressed、NPOT=None、MaxSize 512（覆盖最大 432）。
//   2) 写入 Android 平台图标槽位（ProjectSettings.asset 的 m_BuildTargetPlatformIcons）：
//      Kind 0 Legacy  192/144/96/72/48/36 -> app_icon_legacy_*.png
//      Kind 1 Round   192/144/96/72/48/36 -> app_icon_round_*.png
//      Kind 2 Adaptive 432/324/216/162/108/81 -> app_icon_fg_*.png
//      写完后逐槽读回并打日志。
//
// 为什么用 SerializedObject 而不是 PlayerSettings.SetPlatformIcons：
//   2022.3 的托管 API 名称/签名在不同小版本间有变动，而 ProjectSettings.asset 里
//   m_BuildTargetPlatformIcons → m_Icons[] 的 m_Kind/m_Width/m_Height/m_Textures
//   结构已在本工程实测确认（18 个 Android 槽位齐全），直接按结构写最确定。
//   构建期的 PlayerSettings 读的是同一份 native 序列化数据。
#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class TkfmAppIcon
{
    public const string IconDir = "Assets/TkfmPlayer/Icons/Android";
    const string SettingsPath = "ProjectSettings/ProjectSettings.asset";

    static readonly int[] LegacySizes = { 192, 144, 96, 72, 48, 36 };
    static readonly int[] FgSizes = { 432, 324, 216, 162, 108, 81 };

    // Kind: 0=Legacy, 1=Round, 2=Adaptive（与 ProjectSettings.asset 的 m_Kind 一致）
    const int KindLegacy = 0, KindRound = 1, KindAdaptive = 2;

    public static void Apply()
    {
        try
        {
            ConfigureImporters();
            AssignPlatformIcons();
            AssetDatabase.SaveAssets();
            Debug.Log("[TkfmAppIcon] 图标槽位应用完成");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogError("[TkfmAppIcon] 失败：" + e);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
    }

    // ================================================================ 导入设置

    static void ConfigureImporters()
    {
        foreach (int size in LegacySizes)
        {
            Configure($"app_icon_legacy_{size}.png", false);
            Configure($"app_icon_round_{size}.png", false);
        }
        foreach (int size in FgSizes)
            Configure($"app_icon_fg_{size}.png", true);
    }

    static void Configure(string file, bool alpha)
    {
        string path = IconDir + "/" + file;
        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
        if (imp == null)
            throw new FileNotFoundException("图标文件未导入/不存在：" + path);

        bool dirty = false;
        if (imp.textureType != TextureImporterType.Default) { imp.textureType = TextureImporterType.Default; dirty = true; }
        if (imp.textureShape != TextureImporterShape.Texture2D) { imp.textureShape = TextureImporterShape.Texture2D; dirty = true; }
        if (!imp.sRGBTexture) { imp.sRGBTexture = true; dirty = true; }
        if (imp.alphaIsTransparency != alpha) { imp.alphaIsTransparency = alpha; dirty = true; }
        if (imp.alphaSource != (alpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None))
        {
            imp.alphaSource = alpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            dirty = true;
        }
        if (imp.mipmapEnabled) { imp.mipmapEnabled = false; dirty = true; }
        if (imp.wrapMode != TextureWrapMode.Clamp) { imp.wrapMode = TextureWrapMode.Clamp; dirty = true; }
        if (imp.filterMode != FilterMode.Bilinear) { imp.filterMode = FilterMode.Bilinear; dirty = true; }
        if (imp.anisoLevel != 1) { imp.anisoLevel = 1; dirty = true; }
        if (imp.textureCompression != TextureImporterCompression.Uncompressed)
        {
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            dirty = true;
        }
        if (imp.crunchedCompression) { imp.crunchedCompression = false; dirty = true; }
        if (imp.npotScale != TextureImporterNPOTScale.None) { imp.npotScale = TextureImporterNPOTScale.None; dirty = true; }
        if (imp.maxTextureSize != 512) { imp.maxTextureSize = 512; dirty = true; }
        if (imp.isReadable) { imp.isReadable = false; dirty = true; }

        if (dirty)
        {
            imp.SaveAndReimport();
            Debug.Log($"[TkfmAppIcon] 导入设置 -> {file} (alpha={alpha})");
        }
    }

    // ================================================================ 图标槽位

    static void AssignPlatformIcons()
    {
        var assets = AssetDatabase.LoadAllAssetsAtPath(SettingsPath);
        if (assets == null || assets.Length == 0)
            throw new InvalidOperationException("读不到 " + SettingsPath);
        var so = new SerializedObject(assets[0]);
        var targets = so.FindProperty("m_BuildTargetPlatformIcons");
        if (targets == null || !targets.isArray)
            throw new InvalidOperationException("ProjectSettings 缺 m_BuildTargetPlatformIcons");

        bool dirty = false, foundAndroid = false;
        int slots = 0;
        for (int i = 0; i < targets.arraySize; i++)
        {
            var target = targets.GetArrayElementAtIndex(i);
            var bt = target.FindPropertyRelative("m_BuildTarget");
            if (bt == null || bt.stringValue != "Android") continue;
            foundAndroid = true;

            var icons = target.FindPropertyRelative("m_Icons");
            if (icons == null) throw new InvalidOperationException("Android 条目缺 m_Icons");
            for (int j = 0; j < icons.arraySize; j++)
            {
                var icon = icons.GetArrayElementAtIndex(j);
                int kind = icon.FindPropertyRelative("m_Kind").intValue;
                int w = icon.FindPropertyRelative("m_Width").intValue;
                int h = icon.FindPropertyRelative("m_Height").intValue;
                string file = FileFor(kind, w);
                if (file == null || w != h)
                {
                    Debug.LogWarning($"[TkfmAppIcon] 跳过未定义槽位 kind={kind} {w}x{h}");
                    continue;
                }

                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(IconDir + "/" + file);
                if (tex == null)
                    throw new FileNotFoundException($"槽位 kind={kind} {w} 需要 {file}，但读不到纹理");

                var texs = icon.FindPropertyRelative("m_Textures");
                if (texs == null) throw new InvalidOperationException("槽位缺 m_Textures");
                if (texs.arraySize != 1) { texs.arraySize = 1; dirty = true; }
                var slot = texs.GetArrayElementAtIndex(0);
                if (slot.objectReferenceValue != tex)
                {
                    slot.objectReferenceValue = tex;
                    dirty = true;
                }
                slots++;
            }
        }
        if (!foundAndroid) throw new InvalidOperationException("m_BuildTargetPlatformIcons 里没有 Android");

        if (dirty)
        {
            so.ApplyModifiedPropertiesWithoutUndo();
            Debug.Log($"[TkfmAppIcon] 写入 Android 图标槽位 {slots} 个");
        }
        else
        {
            Debug.Log($"[TkfmAppIcon] Android 图标槽位已是最新 {slots} 个（零写入）");
        }

        // 读回：直接打印序列化真值，确认上面写进去了
        for (int i = 0; i < targets.arraySize; i++)
        {
            var target = targets.GetArrayElementAtIndex(i);
            if (target.FindPropertyRelative("m_BuildTarget").stringValue != "Android") continue;
            var icons = target.FindPropertyRelative("m_Icons");
            for (int j = 0; j < icons.arraySize; j++)
            {
                var icon = icons.GetArrayElementAtIndex(j);
                int kind = icon.FindPropertyRelative("m_Kind").intValue;
                int w = icon.FindPropertyRelative("m_Width").intValue;
                var texs = icon.FindPropertyRelative("m_Textures");
                var tex = texs != null && texs.arraySize > 0
                    ? texs.GetArrayElementAtIndex(0).objectReferenceValue as Texture2D : null;
                Debug.Log($"[TkfmAppIcon] slot kind={KindName(kind)} {w} -> "
                          + (tex != null ? tex.name : "(空)")
                          + $" path={AssetDatabase.GetAssetPath(tex)}");
            }
        }
    }

    static string FileFor(int kind, int width)
    {
        switch (kind)
        {
            case KindLegacy: return Array.IndexOf(LegacySizes, width) >= 0 ? $"app_icon_legacy_{width}.png" : null;
            case KindRound: return Array.IndexOf(LegacySizes, width) >= 0 ? $"app_icon_round_{width}.png" : null;
            case KindAdaptive: return Array.IndexOf(FgSizes, width) >= 0 ? $"app_icon_fg_{width}.png" : null;
            default: return null;
        }
    }

    static string KindName(int kind)
    {
        switch (kind) { case 0: return "Legacy"; case 1: return "Round"; case 2: return "Adaptive"; default: return "?" + kind; }
    }
}
#endif
