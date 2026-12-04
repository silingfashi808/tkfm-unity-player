// 增量更新解包器 · L1 解包合并层（纯数据）。
//
// 目标形态：APK 里选 zip 直接解包。本文件**禁止引用 UnityEditor / UnityEngine**
// （要能打进 player），只用 System.IO + Newtonsoft.Json.Linq。
//
// 事实依据（work/out/incremental_1104/APK增量解包方案_2026-11-09.md）：
//   - Android 上数据根 = <persistentDataPath>/playerdata，bundle 落 dataRoot/bundles/；
//   - bundle 前 1 字节是随机前缀，探测口径与 CgStage.cs:436 一致：
//     bytes[1]=='U' && ASCII(bytes,1,7)=="UnityFS"；落地时**保留前缀**，加载时才剥；
//   - 播放器 bundles/ 只有 CG 子集（实测 506 个），清单是游戏全量（1844 条），
//     所以基线是「目录里实际有什么」，不能按清单删/补；
//   - 旧 hash 引用必须同步重写：manifest.pages[].bundle_file / .bundle、bundle_index.json 键；
//   - 人工挑的 zip 允许缺项：清单有、包里没有 -> missing（待下载），不抛异常、不阻塞。
//
// L2（索引重建 / 图鉴数据）与 L3（图片导出 / UI）另见方案文档，本文件只做 L1。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TkfmPlayer
{
    public sealed class CgUpdatePlan
    {
        public string ZipPath;
        public string DataRoot;
        public List<string> Add = new List<string>();          // 要落地的新 bundle 文件名
        public List<string> Delete = new List<string>();       // 要删的旧 hash 名
        public List<string> Keep = new List<string>();         // 原样保留
        public List<string> RenameFrom = new List<string>();   // 与 RenameTo 一一对应
        public List<string> RenameTo = new List<string>();
        public List<string> Missing = new List<string>();      // 新清单要求、zip 里没有
        public List<string> MissingOutOfScope = new List<string>(); // 与播放器无关的全量清单项
        public int MissingOutOfScopeTotal;
        public string NewFileListText;                         // 新清单原文（用于写回基线）
        public bool HasOldBaseline;

        public Dictionary<string, string> RenameMap()
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < RenameFrom.Count; i++) d[RenameFrom[i]] = RenameTo[i];
            return d;
        }
    }

    public sealed class CgUpdateResult
    {
        public bool Ok;
        public string Error;
        public int Added, Deleted, Kept;
        public int ManifestPagesFixed, BundleIndexKeysFixed;
        public List<string> Missing = new List<string>();
        public List<string> LandedCrc32 = new List<string>();
        public string ReportPath;
        // 附加文件（landExtras=true 时）：bundle 以外的已知落点整树覆盖落地
        public int ExtrasLanded;
        public List<string> Extras = new List<string>();   // 相对 dataRoot 的路径（报告里最多记 50 条）
    }

    public static class CgUpdateUnpacker
    {
        public const string FILE_LIST = "filelistdata.txt";
        public const string REPORT = "update_report.json";
        private static readonly Regex HashSuffix =
            new Regex(@"_assets_all_[0-9a-fA-F]{32}\.bundle$", RegexOptions.Compiled);

        // playerdata 布局里已知的落点名：extras 只往这些位置写，其余条目（打包器杂物、
        // 根级散文件）跳过不落地 —— 「存到对应位置」的口径，不是"什么都拷"。
        /* memories：回忆板块的索引 + banner + UI 素材（CgMemoriesSeedExporter 的落点）。
         * 【2026-12-04】不在白名单时，用户拿"增量包 / 带 memories 的 playerdata 增量"导入会被
         * 当成垃圾文件 skip extra 丢掉 —— 表现就是"导入成功但回忆没数据"。 */
        static readonly HashSet<string> KnownTopDirs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "bundles", "scripts", "text", "audio", "gallery", "avgbg", "alpha_png", "ui", "particles", "memories" };
        static readonly HashSet<string> KnownRootFiles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "manifest.json", "gallery.json", "avgdata.json", "bundle_index.json", "filelistdata.txt", "memories.json" };

        /* 【2026-12-01】这两个根级 JSON 是**派生元数据**：设备管线每次运行都会按当前 bundles 重算
         * （gallery.json = P2/P4，avgdata.json = P1）。更新包里若带了它们，多半是打包那一刻的
         * 旧快照 —— 用旧文件盖掉本地较新的，正是实机「更新后角色变少」的放大器：L1 先把新
         * gallery 盖成旧的，管线重建时若有包打不开，就再也回不到旧数据。
         * 一律不落地，交给管线生成。bundle_index.json 保留落地（设备端没有它的重建器，
         * 覆盖它至少不会比本地更旧的情况更糟）；script/text/audio/gallery 图片是内容，不在此列。 */
        static readonly HashSet<string> DerivedRootMetadata =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "gallery.json", "avgdata.json" };

        public static string NormalizeEntry(string name) => (name ?? "").Replace('\\', '/').TrimStart('/');

        /// <summary>
        /// 识别 zip 内部的目录布局：entries 是否整体挂在某个顶层目录下（如 "playerdata/"）。
        /// 根级出现已知落点名（manifest.json / bundles/…）→ 无前缀；
        /// 否则恰好只有一个顶层目录 → 该目录为前缀；再分不清 → ""（bundle 按文件名匹配不受影响）。
        /// </summary>
        public static string DetectTopPrefix(IEnumerable<string> entryNames)
        {
            var segs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in entryNames ?? Enumerable.Empty<string>())
            {
                string n = NormalizeEntry(raw);
                if (n.Length == 0) continue;
                int slash = n.IndexOf('/');
                if (slash < 0)
                {
                    // 根级已知文件 = zip 是从 playerdata 内部打的，无前缀
                    if (KnownRootFiles.Contains(n)) return "";
                    continue;
                }
                segs.Add(n.Substring(0, slash));
            }
            if (segs.Count == 0) return "";
            foreach (var s in segs)
                if (KnownTopDirs.Contains(s)) return "";   // 顶层就是 bundles/ 等已知目录
            return segs.Count == 1 ? segs.First() + "/" : "";
        }

        /// <summary>文件名 -> 逻辑名（去掉内容哈希），与 PC 侧 bundles.json 口径一致。</summary>
        public static string Logical(string name)
        {
            return HashSuffix.Replace(Path.GetFileName(name), ".bundle");
        }

        /// <summary>剥前缀探测：与 CgStage.cs 完全同款，不写死前缀字节值。</summary>
        public static bool LooksLikeBundle(byte[] bytes)
        {
            return bytes != null && bytes.Length > 8 && bytes[1] == 'U' &&
                   Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS";
        }

        public static byte[] Stripped(byte[] bytes)
        {
            if (!LooksLikeBundle(bytes)) return bytes;
            var b = new byte[bytes.Length - 1];
            Buffer.BlockCopy(bytes, 1, b, 0, b.Length);
            return b;
        }

        private static List<string> ReadList(Stream s)
        {
            var sr = new StreamReader(s, Encoding.UTF8, true);
            var text = sr.ReadToEnd();
            return text.Split('\n').Select(x => x.Trim().TrimStart('\uFEFF'))
                       .Where(x => x.Length > 0).ToList();
        }

        private static string FindFileListEntryName(ZipArchive zip)
        {
            return zip.Entries.Where(e => Path.GetFileName(e.FullName)
                                           .Equals(FILE_LIST, StringComparison.OrdinalIgnoreCase))
                      .Select(e => e.FullName).FirstOrDefault();
        }

        /// <summary>只算差集，不落地、不解压任何 bundle。用于预览与自动化测试。</summary>
        public static CgUpdatePlan Plan(string zipPath, string dataRoot)
        {
            using (var fs = File.OpenRead(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var zipBundles = zip.Entries
                    .Where(e => e.FullName.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
                    .Select(e => Path.GetFileName(e.FullName)).Distinct().ToList();
                // 注：不读 ZipArchiveEntry.Crc32（.NET 6+ 才有，Unity 2022 的
                // .NET Standard 2.1 无此属性）；落地时自行算 CRC32 写进报告。

                string newFileListText = null;
                var flEntry = FindFileListEntryName(zip);
                if (flEntry != null)
                {
                    using (var s = zip.GetEntry(flEntry).Open())
                    using (var sr = new StreamReader(s, Encoding.UTF8, true))
                        newFileListText = sr.ReadToEnd();
                }
                return BuildPlan(dataRoot, zipPath, zipBundles, newFileListText);
            }
        }

        /// <summary>
        /// 目录源（游戏原始 files/data 目录 / 解压后的树）→ 差集计划。
        /// 与 zip 版共用 BuildPlan：差集、逻辑名改名、缺项口径完全同一份规则。
        /// 只认 *.bundle（递归），同名取第一个；filelistdata.txt 取第一个命中作新基线。
        /// </summary>
        public static CgUpdatePlan PlanFromDir(string sourceDir, string dataRoot)
        {
            var all = ListAllFiles(sourceDir);
            var bundles = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in all)
            {
                string n = Path.GetFileName(f);
                if (!n.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(n)) bundles.Add(n);
            }
            string fl = all.FirstOrDefault(
                f => Path.GetFileName(f).Equals(FILE_LIST, StringComparison.OrdinalIgnoreCase));
            string text = fl != null ? File.ReadAllText(fl) : null;
            return BuildPlan(dataRoot, sourceDir, bundles, text);
        }

        static List<string> ListAllFiles(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new DirectoryNotFoundException("数据目录不存在: " + dir);
            return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToList();
        }

        /// <summary>zip / 目录两种源共用的差集规则（本文件的唯一一份）。</summary>
        static CgUpdatePlan BuildPlan(string dataRoot, string sourceLabel,
                                      List<string> sourceBundles, string newFileListText)
        {
            var p = new CgUpdatePlan
            {
                ZipPath = sourceLabel,
                DataRoot = dataRoot,
                NewFileListText = newFileListText,
            };
            var bundlesDir = Path.Combine(dataRoot, "bundles");

            List<string> newList = null;
            if (newFileListText != null)
            {
                newList = newFileListText.Split('\n')
                    .Select(x => x.Trim().TrimStart('\uFEFF')).Where(x => x.Length > 0).ToList();
            }

            var local = Directory.Exists(bundlesDir)
                ? Directory.GetFiles(bundlesDir, "*.bundle").Select(Path.GetFileName).ToList()
                : new List<string>();
            var localSet = new HashSet<string>(local);
            var sourceSet = new HashSet<string>(sourceBundles);

            p.Add = sourceBundles.Where(n => !localSet.Contains(n)).ToList();
            var addLogical = new HashSet<string>(p.Add.Select(Logical));
            var newByLogical = sourceBundles.GroupBy(Logical)
                .ToDictionary(g => g.Key, g => g.First());
            p.Delete = local.Where(n => addLogical.Contains(Logical(n)) && !sourceSet.Contains(n)).ToList();
            foreach (var old in p.Delete)
            {
                p.RenameFrom.Add(old);
                p.RenameTo.Add(newByLogical[Logical(old)]);
            }
            p.Keep = local.Where(n => !p.Delete.Contains(n)).ToList();

            // 缺项：有旧清单时只比较「本次新增项」（精确）；没有旧清单时退化为全量清单差集，
            // 并按「逻辑名是否在播放器子集内 / 是否与源内资源同族」区分影响面。
            var oldPath = Path.Combine(dataRoot, FILE_LIST);
            List<string> oldList = null;
            if (File.Exists(oldPath))
            {
                using (var ofs = File.OpenRead(oldPath)) oldList = ReadList(ofs);
            }
            p.HasOldBaseline = oldList != null;

            if (newList != null)
            {
                var candidates = oldList != null
                    ? newList.Where(n => !new HashSet<string>(oldList).Contains(n)).ToList()
                    : newList;
                var localLogical = new HashSet<string>(local.Select(Logical));
                var sourceFamily = new HashSet<string>(sourceBundles.Select(n => Family(Logical(n))));
                foreach (var n in candidates)
                {
                    if (sourceSet.Contains(n) || localSet.Contains(n)) continue;
                    var lg = Logical(n);
                    if (localLogical.Contains(lg) || p.HasOldBaseline || sourceFamily.Contains(Family(lg)))
                        p.Missing.Add(n);
                    else
                    {
                        p.MissingOutOfScopeTotal++;
                        if (p.MissingOutOfScope.Count < 20) p.MissingOutOfScope.Add(n);
                    }
                }
            }
            return p;
        }

        /// <summary>es_001_tc -> es_001（同族语言包判定，用于把「人工挑漏」从无关项里捞出来）。</summary>
        private static string Family(string logical)
        {
            return Regex.Replace(logical, @"_(sc|tc|jp|kr|en)(\.bundle)?$", "");
        }

        /// <summary>
        /// 落地合并 + 修旧 hash 引用 + 写报告。可重复调用（幂等）。
        /// landExtras=true（2026-11-14 设置页导入）：bundle 以外的已知落点
        /// （scripts/ text/ audio/ gallery/ … gallery.json）整树覆盖落地；
        /// bundles/ 只收 *.bundle（由上面的差集逻辑管），filelistdata.txt 仍走基线写回，
        /// manifest.json 在更新分支里不出现（出现了就走完整导入，见 CgUpdateImportFlow）。
        /// </summary>
        public static CgUpdateResult Apply(string zipPath, string dataRoot, CgUpdatePlan plan = null,
                                           Action<string> log = null, bool landExtras = false)
        {
            var r = new CgUpdateResult { Ok = true };
            try
            {
                plan = plan ?? Plan(zipPath, dataRoot);
                var bundlesDir = Path.Combine(dataRoot, "bundles");
                Directory.CreateDirectory(bundlesDir);
                r.Missing.AddRange(plan.Missing);

                using (var fs = File.OpenRead(zipPath))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    foreach (var name in plan.Add)
                    {
                        var entry = zip.Entries.FirstOrDefault(
                            e => Path.GetFileName(e.FullName).Equals(name, StringComparison.OrdinalIgnoreCase));
                        if (entry == null) { r.Missing.Add(name); continue; }
                        byte[] bytes;
                        using (var s = entry.Open())
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            bytes = ms.ToArray();
                        }
                        LandBundle(name, bytes, bundlesDir, r, log);
                    }

                    if (landExtras) LandExtraFiles(zip, dataRoot, r, log);
                }

                FinishApply(zipPath, dataRoot, plan, r, log);
            }
            catch (Exception e)
            {
                r.Ok = false;
                r.Error = e.ToString();
                log?.Invoke("[update] ERROR " + e);
            }
            return r;
        }

        /// <summary>
        /// 目录源落地（游戏原始 files/data 目录 / Android 暂存的 rawdata）：
        /// 与 zip 版共用 LandBundle / LandExtrasCore / FinishApply —— 剥前缀（保留 1 字节）、
        /// 差集、逻辑名改名、报告口径全部同一份规则，不复制落地逻辑。
        /// deleteLanded=true 时每落地一个 bundle 就删源文件：**只给 Android 内部暂存副本用**
        /// （8GB 级原始数据边落边释放），用户自己的目录绝不传 true。
        /// </summary>
        public static CgUpdateResult ApplyFromDir(string sourceDir, string dataRoot, CgUpdatePlan plan = null,
                                                  Action<string> log = null, bool landExtras = false,
                                                  bool deleteLanded = false)
        {
            var r = new CgUpdateResult { Ok = true };
            try
            {
                plan = plan ?? PlanFromDir(sourceDir, dataRoot);
                var bundlesDir = Path.Combine(dataRoot, "bundles");
                Directory.CreateDirectory(bundlesDir);
                r.Missing.AddRange(plan.Missing);

                var all = ListAllFiles(sourceDir);
                var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in all)
                {
                    string n = Path.GetFileName(f);
                    if (!n.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!index.ContainsKey(n)) index[n] = f;
                    else log?.Invoke("[update] 同名 bundle 只取第一个: " + f);
                }

                foreach (var name in plan.Add)
                {
                    if (!index.TryGetValue(name, out var src)) { r.Missing.Add(name); continue; }
                    var bytes = File.ReadAllBytes(src);
                    LandBundle(name, bytes, bundlesDir, r, log);
                    if (deleteLanded)
                    {
                        try { File.Delete(src); }
                        catch (Exception e) { log?.Invoke("[update] 删除已落地源文件失败: " + src + " (" + e.Message + ")"); }
                    }
                }

                if (landExtras) LandExtraFilesFromDir(sourceDir, all, dataRoot, r, log);

                FinishApply(sourceDir, dataRoot, plan, r, log);
            }
            catch (Exception e)
            {
                r.Ok = false;
                r.Error = e.ToString();
                log?.Invoke("[update] ERROR " + e);
            }
            return r;
        }

        /// <summary>单个 bundle 的落地口径（zip / 目录共用）：校验 UnityFS+1 字节前缀 → 原样保留前缀写盘 → 记 CRC。</summary>
        static void LandBundle(string name, byte[] bytes, string bundlesDir, CgUpdateResult r, Action<string> log)
        {
            if (!LooksLikeBundle(bytes))
                throw new InvalidDataException("bundle 头不是 UnityFS(+1 字节前缀): " + name);
            File.WriteAllBytes(Path.Combine(bundlesDir, name), bytes);
            r.LandedCrc32.Add(name + ":" + Crc32(bytes));
            r.Added++;
            log?.Invoke("[update] + " + name);
        }

        /// <summary>落地后的公共收尾：删旧 hash → 修 manifest/bundle_index 引用 → 写基线 → 写报告。</summary>
        static void FinishApply(string sourceLabel, string dataRoot, CgUpdatePlan plan,
                                CgUpdateResult r, Action<string> log)
        {
            var bundlesDir = Path.Combine(dataRoot, "bundles");
            foreach (var old in plan.Delete)
            {
                var path = Path.Combine(bundlesDir, old);
                if (File.Exists(path)) { File.Delete(path); r.Deleted++; log?.Invoke("[update] - " + old); }
            }
            r.Kept = plan.Keep.Count;

            var rename = plan.RenameMap();
            r.ManifestPagesFixed = PatchManifest(Path.Combine(dataRoot, "manifest.json"), rename);
            r.BundleIndexKeysFixed = PatchBundleIndex(Path.Combine(dataRoot, "bundle_index.json"), rename);

            if (plan.NewFileListText != null)
                File.WriteAllText(Path.Combine(dataRoot, FILE_LIST), plan.NewFileListText, new UTF8Encoding(false));

            r.ReportPath = Path.Combine(dataRoot, REPORT);
            File.WriteAllText(r.ReportPath, JObject.FromObject(new
            {
                generated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                source = sourceLabel,
                zip = sourceLabel,
                hasOldBaseline = plan.HasOldBaseline,
                added = r.Added, deleted = r.Deleted, kept = r.Kept,
                rename = plan.RenameFrom.Select((x, i) => x + " -> " + plan.RenameTo[i]).ToList(),
                manifestPagesFixed = r.ManifestPagesFixed,
                bundleIndexKeysFixed = r.BundleIndexKeysFixed,
                missing = r.Missing,
                missingOutOfScopeTotal = plan.MissingOutOfScopeTotal,
                landedCrc32 = r.LandedCrc32,
                extrasLanded = r.ExtrasLanded,
                extras = r.Extras.Take(50).ToList(),
                note = "L1 只做解包合并与旧 hash 引用修复；L2 索引重建 / L3 图鉴图片见方案文档"
            }).ToString(Newtonsoft.Json.Formatting.Indented));
        }

        // 附加文件整树落地：相对路径去掉顶层前缀后，只认 playerdata 布局里的已知落点。
        // 覆盖语义（同逻辑名新包替换旧文件的镜像：整文件覆盖）。垃圾段（.DS_Store、
        // __MACOSX、点开头）一律跳过。
        // zip / 目录两种源共用 LandExtrasCore（下面两个包装只负责"枚举 + 打开流"）。
        sealed class SourceEntry
        {
            public string Rel;              // 相对路径（'/' 分隔）
            public Func<Stream> Open;
        }

        private static void LandExtraFiles(ZipArchive zip, string dataRoot, CgUpdateResult r, Action<string> log)
        {
            var entries = zip.Entries
                .Select(e => new SourceEntry { Rel = e.FullName, Open = e.Open })
                .ToList();
            LandExtrasCore(DetectTopPrefix(entries.Select(e => e.Rel)), entries, dataRoot, r, log);
        }

        private static void LandExtraFilesFromDir(string sourceDir, List<string> allFiles,
                                                  string dataRoot, CgUpdateResult r, Action<string> log)
        {
            var entries = allFiles.Select(f => new SourceEntry
            {
                Rel = Path.GetRelativePath(sourceDir, f).Replace('\\', '/'),
                Open = () => (Stream)File.OpenRead(f),
            }).ToList();
            LandExtrasCore(DetectTopPrefix(entries.Select(e => e.Rel)), entries, dataRoot, r, log);
        }

        private static void LandExtrasCore(string prefix, IEnumerable<SourceEntry> entries,
                                           string dataRoot, CgUpdateResult r, Action<string> log)
        {
            foreach (var entry in entries)
            {
                string rel = NormalizeEntry(entry.Rel);
                if (rel.EndsWith("/")) continue;                     // 目录占位条目
                if (rel.Length <= prefix.Length) continue;
                if (prefix.Length > 0)
                {
                    if (!rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    rel = rel.Substring(prefix.Length);
                }
                if (rel.Length == 0) continue;
                if (rel.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;  // 差集逻辑已管
                var segs = rel.Split('/');
                bool junk = segs.Any(s => s.Length == 0 || s.StartsWith(".") || s.StartsWith("__MACOSX"));
                string top = segs[0];
                bool known = (KnownTopDirs.Contains(top) && top != "bundles")   // bundles/ 只收 bundle
                             || KnownRootFiles.Contains(rel);
                if (junk || !known || rel == FILE_LIST)   // filelistdata.txt 走基线写回，不双写
                {
                    log?.Invoke("[update] skip extra " + rel);
                    continue;
                }
                if (DerivedRootMetadata.Contains(rel))     // 派生元数据交给管线重建，拒绝旧快照覆盖
                {
                    log?.Invoke("[update] skip derived " + rel + "（由解析管线重建，防止旧快照盖新数据）");
                    continue;
                }

                string dst = Path.Combine(dataRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                using (var s = entry.Open())
                using (var f = new FileStream(dst, FileMode.Create, FileAccess.Write))
                    s.CopyTo(f);
                r.ExtrasLanded++;
                if (r.Extras.Count < 50) r.Extras.Add(rel);
                log?.Invoke("[update] * " + rel);
            }
        }

        private static int PatchManifest(string path, Dictionary<string, string> rename)
        {
            if (!File.Exists(path) || rename.Count == 0) return 0;
            var jo = JObject.Parse(File.ReadAllText(path));
            int n = 0;
            var pages = jo["pages"] as JObject;
            if (pages == null) return 0;
            foreach (var prop in pages.Properties())
            {
                var v = prop.Value as JObject;
                if (v == null) continue;
                var bf = (string)v["bundle_file"];
                if (bf != null && rename.TryGetValue(bf, out var nn))
                { v["bundle_file"] = nn; n++; }
                var b = (string)v["bundle"];
                if (b != null)
                {
                    var key = b.EndsWith(".bundle") ? b : b + ".bundle";
                    if (rename.TryGetValue(key, out var nn2))
                    { v["bundle"] = nn2.EndsWith(".bundle") ? nn2.Substring(0, nn2.Length - 7) : nn2; }
                }
            }
            File.WriteAllText(path, jo.ToString(Newtonsoft.Json.Formatting.Indented));
            return n;
        }

        private static int PatchBundleIndex(string path, Dictionary<string, string> rename)
        {
            if (!File.Exists(path) || rename.Count == 0) return 0;
            var src = JObject.Parse(File.ReadAllText(path));
            var dst = new JObject();
            int n = 0;
            foreach (var prop in src.Properties())
            {
                if (rename.TryGetValue(prop.Name, out var nn)) { dst[nn] = prop.Value; n++; }
                else dst[prop.Name] = prop.Value;
            }
            File.WriteAllText(path, dst.ToString(Newtonsoft.Json.Formatting.Indented));
            return n;
        }

        // 与 PC 侧 merge_plan.json 的 crc32 对齐，便于人工挑包后核对
        private static readonly uint[] CrcTable = BuildCrcTable();
        private static uint[] BuildCrcTable()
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
        public static string Crc32(byte[] data)
        {
            uint c = 0xFFFFFFFFu;
            foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
            return (c ^ 0xFFFFFFFFu).ToString("x8");
        }
    }
}
