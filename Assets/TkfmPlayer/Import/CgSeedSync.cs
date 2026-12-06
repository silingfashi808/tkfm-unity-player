// 设备端「种子素材」统一同步（2026-12-06）。
//
// 背景：APK 内置种子（Resources/UiSeed/*、Resources/MemoriesSeed/*）落到数据根的唯一时机
// 原本是导入/更新管线（CgDevicePipeline S11/S12 的两个 Exporter）。只升级 APK、不重新
// 导入时，版式（代码）立刻生效而素材（数据根）仍是旧版；两个 Exporter 旧规则「同名且
// 同长度跳过」还会漏掉「同长度但内容不同」的素材。本类收口：
//   · 种子集合表（4 个目录 + 单文件 memories.json）；
//   · 逐文件**内容比对**（长度相同再比 CRC32），不一致才写；
//   · 先写 .tmp 再替换的落地写法；
//   · 统计（检查 / 补写 / 种子缺失 / 耗时 / 种子签名）；
//   · 启动期同步 SyncOnBoot：用 <dataRoot>/.seedver 版本戳跳过重复比对。
//
// 版本戳设计（为什么这样组合）：
//   identity = dataPath 文件大小+mtime + Application.version + unityVersion
//              + Android PackageInfo.lastUpdateTime/versionCode + SeedSetRevision
//   · APK 覆盖安装时 dataPath（base.apk）是全新文件，大小/mtime 必变；
//   · Android 的 lastUpdateTime 由 PackageManager 在每次安装/更新时写入，是「装的是不是
//     新包」最可靠的信号（不依赖安装器是否保留 mtime）；versionCode 兜底；
//   · SeedSetRevision 是代码常量，改 Resources 种子时手动 +1（Editor/非 Android 与
//     「安装器保留 mtime」的极端情况兜底）；
//   · 种子签名（名字+长度清单哈希）在每次真正同步时写入戳文件第二行，作为诊断/审计；
//     **不参与跳过判定**——计算它必须 Resources.LoadAll 读一遍种子（TextAsset 内容会
//     全部装入内存），正好违背「戳一致 → 不读种子」的初衷。种子变化一定随 APK 更新，
//     由上面三项覆盖。
//
// Editor：PC 数据根是工具导出目录，不是设备数据根 → 默认跳过；冒烟/调试用
// TKFM_SEED_SYNC=1 或 CgSeedSync.ForceForTest 强制。
// 异常只告警、绝不阻塞启动（调用方 SyncOnBoot 内部 catch）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace TkfmPlayer
{
    public static class CgSeedSync
    {
        /// <summary>一组「Resources 种子目录 → 数据根相对目录」。</summary>
        public sealed class DirSeed
        {
            public readonly string ResDir;       // Resources 路径（不带扩展名）
            public readonly string DstRel;       // dataRoot 下的相对目录（'/' 分隔）
            public readonly string MissingWarning;
            public DirSeed(string resDir, string dstRel, string missingWarning)
            {
                ResDir = resDir; DstRel = dstRel; MissingWarning = missingWarning;
            }
        }

        // 种子集合表（顺序固定：日志/统计稳定）。新增种子目录只在这里加一行。
        public static readonly DirSeed[] UiDirs =
        {
            new DirSeed("UiSeed/ui", "ui",
                "UI 种子目录缺失: UiSeed/ui（设置/对白/图鉴弹窗皮肤退化）"),
            new DirSeed("UiSeed/gallery_ui", "gallery/ui",
                "UI 种子目录缺失: UiSeed/gallery_ui（设置/对白/图鉴弹窗皮肤退化）"),
        };
        public static readonly DirSeed[] MemoryDirs =
        {
            new DirSeed("UiSeed/memories_ui", "memories/ui", "回忆种子目录缺失: UiSeed/memories_ui"),
            new DirSeed("MemoriesSeed/banner", "memories/banner", "回忆种子目录缺失: MemoriesSeed/banner"),
        };
        public static readonly DirSeed[] AllDirs = BuildAllDirs();

        public const string MemoriesJsonSeed = "MemoriesSeed/memories.json";
        public const string MemoriesJsonMissingWarning = "缺 memories.json 种子（回忆板块不可用）";
        public const string StampFileName = ".seedver";
        public const string StampVersion = "v1";

        /* 种子集合修订号：Resources 里的种子文件有增删/内容变化时 +1。
         * 正常运行里 APK 安装身份本就会变（dataPath/lastUpdateTime），这个常量兜底
         * Editor 强制同步与非 Android 场景；改了种子别忘改它。 */
        public const int SeedSetRevision = 1;

        public sealed class Stats
        {
            public int Checked;      // 检查的种子文件数（含单文件 memories.json）
            public int Copied;       // 实际写入/替换数
            public int Missing;      // 缺失的种子目录数 + 缺失的单文件种子
            public int SeedFiles;    // 本次从 Resources 读入的 TextAsset 数（启动期「是否读种子」钩子）
            public double Ms;
            public string SeedSignature = "";
            public readonly List<string> Warnings = new List<string>();
        }

        // ---------------------------------------------------------------- 同步例程

        public static Stats SyncUi(string dataRoot) => Sync(dataRoot, UiDirs, false);
        public static Stats SyncMemories(string dataRoot) => Sync(dataRoot, MemoryDirs, true);
        public static Stats SyncAll(string dataRoot) => Sync(dataRoot, AllDirs, true);

        static Stats Sync(string dataRoot, DirSeed[] dirs, bool memoriesJson)
        {
            var sw = Stopwatch.StartNew();
            var st = new Stats();
            var sig = new StringBuilder();
            foreach (var def in dirs) SyncDir(dataRoot, def, st, sig);
            if (memoriesJson) SyncMemoriesJson(dataRoot, st, sig);
            st.SeedSignature = FnvHash(sig.ToString());
            st.Ms = sw.Elapsed.TotalMilliseconds;
            return st;
        }

        static void SyncDir(string dataRoot, DirSeed def, Stats st, StringBuilder sig)
        {
            string dstDir = Path.Combine(dataRoot, def.DstRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(dstDir);
            var assets = Resources.LoadAll<TextAsset>(def.ResDir);
            if (assets == null || assets.Length == 0)
            {
                st.Missing++;
                st.Warnings.Add(def.MissingWarning);
                return;
            }
            Array.Sort(assets, (a, b) => string.CompareOrdinal(a.name, b.name));
            foreach (var ta in assets)
            {
                if (ta == null) continue;
                st.SeedFiles++;
                st.Checked++;
                byte[] bytes = ta.bytes;
                sig.Append(def.ResDir).Append('/').Append(ta.name).Append(':').Append(bytes.Length).Append('\n');
                string dst = Path.Combine(dstDir, ta.name);
                if (File.Exists(dst) && SameContent(dst, bytes)) continue;
                WriteAtomic(dst, bytes);
                st.Copied++;
            }
        }

        static void SyncMemoriesJson(string dataRoot, Stats st, StringBuilder sig)
        {
            var ta = Resources.Load<TextAsset>(MemoriesJsonSeed);
            if (ta == null)
            {
                st.Missing++;
                st.Warnings.Add(MemoriesJsonMissingWarning);
                return;
            }
            st.SeedFiles++;
            st.Checked++;
            byte[] bytes = ta.bytes;
            sig.Append(MemoriesJsonSeed).Append(':').Append(bytes.Length).Append('\n');
            // 契约位置 = 数据根根级（消费端 CgMemoriesUi 以「含 memories.json 的根」为 resRoot）
            string dst = Path.Combine(dataRoot, "memories.json");
            if (!File.Exists(dst) || !SameContent(dst, bytes))
            {
                WriteAtomic(dst, bytes);
                st.Copied++;
            }
            // 旧版错位落点（memories/memories.json）清掉，避免「到底读哪份」的歧义
            string legacy = Path.Combine(dataRoot, "memories", "memories.json");
            if (File.Exists(legacy))
            {
                try { File.Delete(legacy); } catch { }
            }
        }

        /// <summary>长度相同再比 CRC32（旧规则只比长度 → 同长度不同内容永远不替换）。</summary>
        static bool SameContent(string dstPath, byte[] seedBytes)
        {
            try
            {
                var fi = new FileInfo(dstPath);
                if (fi.Length != seedBytes.Length) return false;
                return Crc32File(dstPath) == Crc32(seedBytes);
            }
            catch { return false; }
        }

        /// <summary>先写 .tmp 再替换（与两个 Exporter 原写法一致；不留半截文件）。</summary>
        static void WriteAtomic(string dst, byte[] bytes)
        {
            string tmp = dst + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
        }

        // ---------------------------------------------------------------- 启动期同步

        /// <summary>冒烟/调试：Editor 默认跳过，置 true 强制执行（等同 TKFM_SEED_SYNC=1）。</summary>
        public static bool ForceForTest;

        // 只读观测值（冒烟断言）
        public static bool LastStampMatched { get; private set; }
        public static int LastSeedReads { get; private set; }   // 0 = 戳一致，没读种子
        public static int LastCopied { get; private set; }
        public static int LastChecked { get; private set; }
        public static string LastStampPath { get; private set; }

        /// <summary>启动期入口：CgPlayerBootstrap.Start() 在 Data.LoadText 之后、任何 UI 之前调用。</summary>
        public static void SyncOnBoot(CgData data, Action<string> log)
        {
            if (data == null) return;
            SyncOnBoot(data.dataRoot, log);
        }

        /// <summary>启动期入口（显式数据根，冒烟用）。异常一律吞掉，只打告警。</summary>
        public static void SyncOnBoot(string dataRoot, Action<string> log)
        {
            if (string.IsNullOrEmpty(dataRoot) || !Directory.Exists(dataRoot)) return;
            LastStampMatched = false; LastSeedReads = 0; LastCopied = 0; LastChecked = 0;
            if (!BootSyncEnabled())
            {
                log?.Invoke("[seed] 编辑器下跳过启动期种子同步（TKFM_SEED_SYNC=1 可强制）");
                return;
            }
            var sw = Stopwatch.StartNew();
            try
            {
                string stampPath = Path.Combine(dataRoot, StampFileName);
                LastStampPath = stampPath;
                string identity = ComputeIdentity();
                string prev = ReadStampIdentity(stampPath);
                if (!string.IsNullOrEmpty(prev) && prev == identity)
                {
                    LastStampMatched = true;
                    log?.Invoke("[seed] 种子已是最新（戳一致）");
                    return;
                }

                var st = SyncAll(dataRoot);
                LastSeedReads = st.SeedFiles;
                LastCopied = st.Copied;
                LastChecked = st.Checked;
                if (st.Warnings.Count > 0)
                    log?.Invoke("[seed] 启动期种子同步告警: " + string.Join(" | ", st.Warnings));
                WriteStamp(stampPath, identity, st.SeedSignature, st.Copied, st.Checked);
                log?.Invoke($"[seed] 启动期种子同步：补写 {st.Copied} / 检查 {st.Checked} / 耗时 {(long)sw.Elapsed.TotalMilliseconds}ms");
            }
            catch (Exception e)
            {
                // 任何异常只告警，不阻塞启动；不写戳 → 下次启动重试。
                log?.Invoke("[seed] 启动期种子同步失败（忽略，继续启动）: " + e.Message);
            }
        }

        static bool BootSyncEnabled()
        {
            if (ForceForTest) return true;
            string env = Environment.GetEnvironmentVariable("TKFM_SEED_SYNC");
            if (!string.IsNullOrEmpty(env)
                && (env == "1" || env.Equals("true", StringComparison.OrdinalIgnoreCase))) return true;
            return !Application.isEditor;   // Editor 默认跳过（PC 数据根不是设备数据根）
        }

        // ---------------------------------------------------------------- 版本戳

        /// <summary>APK 身份指纹（见文件头「版本戳设计」）。</summary>
        public static string ComputeIdentity()
        {
            var sb = new StringBuilder(128);
            sb.Append(StampVersion)
              .Append("|rev=").Append(SeedSetRevision)
              .Append("|ver=").Append(Application.version)
              .Append("|unity=").Append(Application.unityVersion)
              .Append("|pkg=").Append(AndroidPackageStamp());
            try
            {
                string dp = Application.dataPath;
                if (!string.IsNullOrEmpty(dp) && File.Exists(dp))
                {
                    var fi = new FileInfo(dp);
                    sb.Append("|apk=").Append(fi.Length).Append('@').Append(fi.LastWriteTimeUtc.Ticks);
                }
                else sb.Append("|apk=none");
            }
            catch { sb.Append("|apk=err"); }
            return FnvHash(sb.ToString());
        }

        /* Android 上最可靠的「装的是什么包」信号：PackageManager 在每次安装/覆盖安装时
         * 更新 lastUpdateTime（不依赖安装器对文件 mtime 的处理）；versionCode 兜底。 */
        static string AndroidPackageStamp()
        {
            if (Application.platform != RuntimePlatform.Android) return "nonandroid";
            try
            {
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (act == null) return "noact";
                    string pkg = act.Call<string>("getPackageName");
                    using (var pm = act.Call<AndroidJavaObject>("getPackageManager"))
                    using (var pi = pm.Call<AndroidJavaObject>("getPackageInfo", pkg, 0))
                    {
                        long updated = pi.Get<long>("lastUpdateTime");
                        int verCode = pi.Get<int>("versionCode");
                        return pkg + ":" + verCode + ":" + updated;
                    }
                }
            }
            catch (Exception e) { return "err:" + e.GetType().Name; }
        }

        static string ReadStampIdentity(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                foreach (var line in File.ReadAllLines(path))
                {
                    if (line.StartsWith("id=", StringComparison.Ordinal)) return line.Substring(3).Trim();
                }
                return null;
            }
            catch { return null; }
        }

        static void WriteStamp(string path, string identity, string seedSig, int copied, int checkedFiles)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append(StampVersion).Append('\n');
                sb.Append("id=").Append(identity).Append('\n');
                sb.Append("seeds=").Append(seedSig).Append('\n');
                sb.Append("last=").Append(copied).Append('/').Append(checkedFiles)
                  .Append('@').Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                File.WriteAllText(path + ".tmp", sb.ToString());
                if (File.Exists(path)) File.Delete(path);
                File.Move(path + ".tmp", path);
            }
            catch { /* 戳写失败不影响本次同步结果，下次启动会重跑 */ }
        }

        // ---------------------------------------------------------------- 工具

        static DirSeed[] BuildAllDirs()
        {
            var all = new DirSeed[UiDirs.Length + MemoryDirs.Length];
            Array.Copy(UiDirs, 0, all, 0, UiDirs.Length);
            Array.Copy(MemoryDirs, 0, all, UiDirs.Length, MemoryDirs.Length);
            return all;
        }

        static string FnvHash(string s)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            return h.ToString("x16");
        }

        static readonly uint[] CrcTable = BuildCrcTable();

        static uint[] BuildCrcTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        static uint Crc32(byte[] data)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++) c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFFu;
        }

        static uint Crc32File(string path)
        {
            uint c = 0xFFFFFFFFu;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920))
            {
                var buf = new byte[81920];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    for (int i = 0; i < n; i++) c = CrcTable[(c ^ buf[i]) & 0xFF] ^ (c >> 8);
            }
            return c ^ 0xFFFFFFFFu;
        }
    }
}
