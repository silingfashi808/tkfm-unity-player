// 设备端数据导入（SAF 版）：由系统内置文件选择器选目录，Java 插件流式复制到内部私有目录。
//
// 为什么改掉手输路径：上一版用 System.IO.File.Exists 直接校验共享存储里
// 「输入路径/manifest.json」，FUSE 路径上权限或路径格式任何一环不成立都会返回 false，
// 表现成「输什么路径都报找不到」。新版完全不碰这条链：
//   - 目录由 ACTION_OPEN_DOCUMENT_TREE 系统选择器给出（content:// tree URI）；
//   - 复制由 Java 侧 ContentResolver 完成，不把 content:// 转成文件系统路径；
//   - manifest.json 校验在复制完成后、app 内部私有目录里做（那里 File.exists 一定可靠）。
// 因此不再需要 MANAGE_EXTERNAL_STORAGE，也不需要用户手输任何路径。
//
// 【2026-11-14】zip 模式（设置页「导入/更新游戏包数据」）：同一个透明 Activity，
// intent extra mode=zip 时走 ACTION_OPEN_DOCUMENT 选单个 zip，Java 流式复制到
// <filesDir>/update_incoming.zip（魔数校验、.part 原子改名），解析/落地在
// CgUpdateImportFlow。DONE 的单位随模式变化：tree=文件数、zip=字节数。
//
// 【2026-12-03】tree 模式识别两种目录（实机反馈 #1：不想先打 zip）：
//   有根级 manifest.json           → 旧行为：playerdata.importing → playerdata，KIND=playerdata
//   没有 manifest 但找到 *.bundle  → 游戏原始数据：rawdata.importing → rawdata，KIND=raw
//   两者都不是                     → 明确报错（列出支持的两类目录）
// C# 侧读 LastKind 决定后续：playerdata 直接可用；raw 走 CgUpdateImportFlow 的目录源
// 管线（空数据根 bootstrap + L1 全量落地 + 设备端解析管线）。
//
// 禁止引用 UnityEditor（要能打进 player）。
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace TkfmPlayer
{
    public static class AndroidDataImporter
    {
        public const string TAG = "[import]";
        const string JavaClass = "com.tkfm.cgplayer.TkfmTreePickerActivity";

        public static string Error { get; private set; }
        public static string LastState { get; private set; }

        /// <summary>当前/上次拉起的选择器模式："tree"（目录）或 "zip"（数据包）。</summary>
        public static string Mode { get; private set; }

        /// <summary>
        /// tree 模式下 Java 侧的目录识别结果："playerdata" / "raw"。
        /// 只在 LastState=="done" 时有意义；旧 Java 端/读取失败时为 null（按 playerdata 处理）。
        /// </summary>
        public static string LastKind { get; private set; }

        /// <summary>
        /// zip 模式下 Java 侧复制完成后的暂存包路径（&lt;filesDir&gt;/update_incoming.zip）。
        /// Java 用同一个 getFilesDir()，两端口径一致；非 Android 返回 null。
        /// </summary>
        public static string StagedZipPath
        {
            get
            {
                string f = CgData.AndroidFilesDir();
                return string.IsNullOrEmpty(f) ? null : Path.Combine(f, "update_incoming.zip");
            }
        }

        /// <summary>
        /// tree 模式识别为原始游戏数据时的暂存目录（&lt;filesDir&gt;/rawdata）。
        /// Java 已把用户选的整棵树复制到这里；C# 用 CgUpdateUnpacker.PlanFromDir/ApplyFromDir 落地。
        /// </summary>
        public static string StagedRawDir
        {
            get
            {
                string f = CgData.AndroidFilesDir();
                return string.IsNullOrEmpty(f) ? null : Path.Combine(f, "rawdata");
            }
        }

        /// <summary>该目录是否就是 Java 暂存的 rawdata 副本（决定落地时能否删源文件释放空间）。</summary>
        public static bool IsStagedRaw(string dir)
        {
            string r = StagedRawDir;
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(r)) return false;
            return string.Equals(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                 Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                 StringComparison.OrdinalIgnoreCase);
        }

        public static void SetError(string msg) { Error = msg; }

        /// <summary>内部私有目录里是否还没有数据根（有则整个导入流程跳过）。</summary>
        public static bool NeedsImport()
        {
            if (Application.platform != RuntimePlatform.Android) return false;
            string filesDir = CgData.AndroidFilesDir();
            if (string.IsNullOrEmpty(filesDir)) return true;
            string m = Path.Combine(filesDir, "playerdata", "manifest.json");
            try { return !(File.Exists(m) && new FileInfo(m).Length > 0); }
            catch { return true; }
        }

        /// <summary>拉起透明 Activity，由它打开系统「选择文件夹」界面（tree 模式）。</summary>
        public static void StartSystemPicker()
        {
            StartPicker("tree");
        }

        /// <summary>拉起透明 Activity 的 zip 模式：系统「选择文件」界面选一个 zip 数据包。</summary>
        public static void StartZipPicker()
        {
            StartPicker("zip");
        }

        static void StartPicker(string mode)
        {
            Error = null;
            LastState = null;
            LastKind = null;
            Mode = mode;
            try
            {
                // 先清掉上一轮的 STATE/DETAIL/DONE/KIND：startActivity 是异步的，透明 Activity
                // onCreate 里的重置来不及跑，轮询端（WaitForResult）可能立刻读到上一轮的
                // done——实测 2026-11-15 真机第二轮导入把第一轮的 zip 当成了本轮结果。
                using (var jc = new AndroidJavaClass(JavaClass))
                {
                    jc.SetStatic("STATE", "idle");
                    jc.SetStatic("DETAIL", "");
                    jc.SetStatic("DONE", 0L);
                    jc.SetStatic("KIND", "");
                }
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = new AndroidJavaObject("android.content.Intent"))
                {
                    string pkg = act.Call<string>("getPackageName");
                    intent.Call<AndroidJavaObject>("setClassName", pkg, JavaClass);
                    if (mode != "tree") intent.Call<AndroidJavaObject>("putExtra", "mode", mode);
                    act.Call("startActivity", intent);
                }
            }
            catch (Exception e) { Error = "无法启动系统文件选择器：" + e.Message; }
        }

        static string ReadState()
        {
            using (var c = new AndroidJavaClass(JavaClass)) return c.GetStatic<string>("STATE");
        }

        static string ReadDetail()
        {
            using (var c = new AndroidJavaClass(JavaClass)) return c.GetStatic<string>("DETAIL");
        }

        static long ReadDone()
        {
            using (var c = new AndroidJavaClass(JavaClass)) return c.GetStatic<long>("DONE");
        }

        static string ReadKind()
        {
            using (var c = new AndroidJavaClass(JavaClass)) return c.GetStatic<string>("KIND");
        }

        /// <summary>
        /// 轮询 Java 侧复制状态。完成：LastState=done；出错：LastState=error 且 Error 有值；
        /// 用户取消选择：LastState=cancel（上层可重新显示选择按钮）。
        /// 进度文案随 Mode：tree=文件数、zip=字节数（DONE 的单位同口径）。
        /// </summary>
        public static IEnumerator WaitForResult(Action<string> log, Action<string> notice)
        {
            Error = null;
            LastState = null;
            LastKind = null;
            string last = "";
            bool zip = Mode == "zip";
            while (true)
            {
                string st, detail;
                long done;
                try { st = ReadState(); detail = ReadDetail(); done = ReadDone(); }
                catch (Exception e) { Error = "无法读取导入状态：" + e.Message; yield break; }

                if (st != last)
                {
                    log(TAG + " state=" + st + " " + detail);
                    last = st;
                }
                if (st == "copying")
                {
                    notice(zip
                        ? "正在复制数据包\n\n已复制 " + (done / 1048576.0).ToString("F1") + " MB\n\n稍候，请勿关闭应用"
                        : "正在从系统选中的文件夹复制数据\n\n已复制 " + done + " 个文件\n\n稍候，请勿关闭应用");
                }

                if (st == "done")
                {
                    LastState = "done";
                    try { LastKind = ReadKind(); } catch { LastKind = null; }
                    log(TAG + " " + detail + " kind=" + (LastKind ?? "(unknown)"));
                    yield break;
                }
                if (st == "error") { LastState = "error"; Error = detail; yield break; }
                if (st == "cancel") { LastState = "cancel"; log(TAG + " 用户取消选择"); yield break; }

                yield return new WaitForSecondsRealtime(0.4f);
            }
        }
    }
}
