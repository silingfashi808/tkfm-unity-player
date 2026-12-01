// 设置页「导入/更新游戏包数据」编排层（2026-11-14）。
//
// 入口：CgHomeUi 设置子页「游戏数据包」行 → Run(data, log)。
// 流程：系统文件选择器选一个 zip（Android=SAF，TkfmTreePickerActivity 的 zip 模式；
//       编辑器=EditorUtility.OpenFilePanel）→ Java 流式复制到内部 update_incoming.zip
//       → 按包内容分派两条路：
//   完整数据包（zip 里有 manifest.json，根级或单一顶层目录下）= 导入：
//       解压到 <同目录>/playerdata.importing → 校验 manifest.json →
//       备份换入数据目录（target.bak → Move → 删备份；换入失败自动回滚）。
//   更新包（其余，bundle/剧本等改动文件）= 更新：
//       CgUpdateUnpacker.Plan/Apply(landExtras) 合并进 ResolveDataRoot() 当前生效的数据根
//       （bundles 差集 + 旧 hash 引用改写 + scripts/text/audio 等附加文件），
//       再 CgUpdateIndexer.AddMissingPages 补页索引（必须主线程，AssetBundle）。
//   → 结果页（重启生效提示）→ 清理暂存 zip（Android；PC 上是用户自己的文件，不删）。
//
// 线程模型：Java 复制本来就异步；解包/解压（25s~分钟级）放工作线程防主线程冻结触发
// ANR，进度走 volatile 快照轮询；索引重建回主线程。
// 生效契约 = 重启播放器（apk-player-final.md §4.2 #9：manifest/gallery 都是启动期一次性解析）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace TkfmPlayer
{
    public static class CgUpdateImportFlow
    {
        public const string TAG = "[pkgimport]";
        const string IntroText =
            "导入 / 更新游戏数据包\n\n"
            + "点击下面按钮，在系统文件选择器里选一个 zip 文件：\n"
            + "· 更新包（bundle/剧本等改动文件）→ 合并进现有数据\n"
            + "· 完整数据包（含 manifest.json 的 playerdata 目录 zip）→ 替换现有数据\n\n"
            + "Esc 取消。";

        // ---- 工作线程进度快照（主线程只读）。long 不能标 volatile（CS0677），读侧用 Volatile.Read
        static volatile string phase = "";
        static long progressDone, progressTotal, progressLanded;
        static volatile string lastLog = "";
        static Exception workerError;
        static bool continueBootHint;   // 本次流程是"接着启动"（首次导入）而非"重启后生效"（设置页）

        /// <summary>设置页入口。onDone 在所有终态（完成/失败/取消）后回调一次。
        /// skipIntro：首次启动选择页已经说明过一轮，不再弹第二张引导页；
        /// continueBoot：导入完要接着启动（不是设置页那种"重启后生效"），结果页文案随之改写。</summary>
        public static IEnumerator Run(CgData data, Action<string> log, Action onDone = null,
                                      bool skipIntro = false, bool continueBoot = false)
        {
            try
            {
                yield return RunInner(data, log, skipIntro, continueBoot);
            }
            finally
            {
                onDone?.Invoke();
            }
        }

        static IEnumerator RunInner(CgData data, Action<string> log, bool skipIntro, bool continueBoot)
        {
            // 安全网：意外异常/协程被外部停止时也要撤掉覆盖层（正常终态各分支已自行 Hide，
            // 这里重复 Hide 是幂等的）。迭代器只在 try-finally 里允许 yield，所以包一层。
            try
            {
                yield return RunInnerBody(data, log, skipIntro, continueBoot);
            }
            finally
            {
                AndroidImportUi.Hide();
            }
        }

        static IEnumerator RunInnerBody(CgData data, Action<string> log, bool skipIntro, bool continueBoot)
        {
            bool isAndroid = Application.platform == RuntimePlatform.Android;
            continueBootHint = continueBoot;   // 结果页文案（FinishPage）用

            // 1) 引导页（Esc = 取消整个流程）
            if (!skipIntro)
            {
                yield return AndroidImportUi.WaitForIntro(IntroText, "选择数据包", log);
                if (AndroidImportUi.LastCancelled)
                {
                    AndroidImportUi.Hide();
                    yield break;
                }
            }

            // 2) 选 zip。Android 走 SAF（Java 复制到内部暂存），编辑器走 OpenFilePanel（用原文件）
            string zipPath = null;
            if (isAndroid)
            {
                AndroidImportUi.SetBusy(true);       // 复制 zip 期间按钮无效，先藏起来
                AndroidDataImporter.StartZipPicker();
                if (!string.IsNullOrEmpty(AndroidDataImporter.Error))
                {
                    yield return FinishPage("导入失败\n\n" + AndroidDataImporter.Error, log, null, false);
                    yield break;
                }
                yield return AndroidDataImporter.WaitForResult(log, AndroidImportUi.SetStatus);
                AndroidImportUi.SetBusy(false);
                if (AndroidDataImporter.LastState == "error")
                {
                    // 复制/校验失败（非 zip、读不了、空间不足…）必须给结果页，不能静默关层
                    yield return FinishPage("导入失败\n\n" + AndroidDataImporter.Error, log, null, false);
                    yield break;
                }
                if (AndroidDataImporter.LastState != "done")
                {
                    AndroidImportUi.Hide();   // 用户取消选择：静默收尾，可从设置页重新进入
                    yield break;
                }
                zipPath = AndroidDataImporter.StagedZipPath;
                if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
                {
                    yield return FinishPage("导入失败\n\n复制后的数据包不存在：" + zipPath, log, null, false);
                    yield break;
                }
            }
            else
            {
#if UNITY_EDITOR
                AndroidImportUi.SetStatus("请在弹出的窗口里选择数据包 zip…");
                zipPath = UnityEditor.EditorUtility.OpenFilePanel("选择游戏数据包 zip", "", "zip");
                if (string.IsNullOrEmpty(zipPath))
                {
                    AndroidImportUi.Hide();
                    yield break;
                }
#else
                AndroidImportUi.Hide();
                yield break;
#endif
            }
            log(TAG + " zip=" + zipPath);

            // 3) 分派：完整数据包（有 manifest.json） vs 更新包
            string prefix;
            bool fullImport;
            string inspectErr = Inspect(zipPath, out prefix, out fullImport);
            if (inspectErr != null)
            {
                yield return FinishPage("导入失败\n\n" + inspectErr, log, zipPath, isAndroid);
                yield break;
            }
            log(TAG + " prefix=" + prefix + " fullImport=" + fullImport);

            if (fullImport)
            {
                // ---------------- 导入：解压换入数据目录 ----------------
                string target = null;
                string targetErr = null;
                try { target = FullImportTarget(); }
                catch (Exception e) { targetErr = e.Message; }   // 迭代器 catch 里不能 yield，先记后判
                if (targetErr != null)
                {
                    yield return FinishPage("导入失败\n\n" + targetErr, log, zipPath, isAndroid);
                    yield break;
                }
                log(TAG + " full import -> " + target);
                yield return RunWorker(
                    () => DoFullImport(zipPath, prefix, target),
                    () => "正在导入完整数据包\n\n目标 " + target + "\n\n"
                        + (phase == "换入数据目录" ? "换入数据目录…" : ProgressLine("解压中")));
                if (workerError != null)
                {
                    yield return FinishPage("导入失败\n\n" + FirstLine(workerError.Message)
                        + "\n\n旧数据已保留。", log, zipPath, isAndroid);
                    yield break;
                }
                // 【设备端解析管线】完整包可能只有 bundle+manifest（原始数据形态）——
                // 管线按幂等基线补齐缺的部分（scripts/text/gallery/音频名表/图像）
                CgPipelineReport fullReport = null;
                yield return RunPipeline(target, log, v => fullReport = v);
                yield return FinishPage("完整数据包导入完成\n\n" + target
                    + "\n\n共 " + System.Threading.Volatile.Read(ref progressLanded) + " 个文件"
                    + "\n" + (fullReport?.SummaryLine() ?? "")
                    + "\n\n请重启播放器后生效",
                    log, zipPath, isAndroid);
                yield break;
            }

            // ---------------- 更新：差集合并进当前数据根 ----------------
            string dataRoot = null;
            string rootErr = null;
            try { dataRoot = CgData.ResolveDataRoot(); }
            catch (Exception e) { rootErr = e.Message; }   // 迭代器 catch 里不能 yield，先记后判
            if (rootErr != null)
            {
                // 【原始数据首次导入】没有现成数据根 = 直接拿包里的原始 bundle 建一个：
                // 空目录走 L1 差集（全落地）→ 管线解析生成全部播放数据 → 重启即播。
                string bootErr = null;
                try
                {
                    dataRoot = FullImportTarget();
                    Directory.CreateDirectory(dataRoot);
                    log(TAG + " bootstrap new dataRoot -> " + dataRoot);
                }
                catch (Exception e) { bootErr = e.Message; }   // 迭代器 catch 里不能 yield，先记后判
                if (bootErr != null)
                {
                    yield return FinishPage("导入失败\n\n无法创建数据目录：" + bootErr, log, zipPath, isAndroid);
                    yield break;
                }
            }
            log(TAG + " update -> " + dataRoot);

            CgUpdatePlan plan = null;
            yield return RunWorker(
                () => plan = CgUpdateUnpacker.Plan(zipPath, dataRoot),
                () => "正在解析更新包\n\n" + (plan != null
                    ? "新增 " + plan.Add.Count + " · 替换 " + plan.Delete.Count + " · 保留 " + plan.Keep.Count
                    : "…"));
            if (workerError != null)
            {
                yield return FinishPage("导入失败\n\n解析更新包出错：\n" + FirstLine(workerError.Message),
                    log, zipPath, isAndroid);
                yield break;
            }

            CgUpdateResult result = null;
            yield return RunWorker(
                () => result = CgUpdateUnpacker.Apply(zipPath, dataRoot, plan,
                             s => { lastLog = s; log(s); }, landExtras: true),
                () => "正在更新数据\n\n" + (result != null
                    ? "已落地 " + result.Added + " / " + plan.Add.Count + "（新增） · 替换 " + result.Deleted
                    : "…")
                    + "\n\n" + LastLine(lastLog));
            if (workerError != null || result == null || !result.Ok)
            {
                string err = workerError != null ? FirstLine(workerError.Message) : FirstLine(result?.Error ?? "未知错误");
                yield return FinishPage("导入失败\n\n" + err + "\n\n详见 update_report.json / logcat",
                    log, zipPath, isAndroid);
                yield break;
            }

            // 4) 设备端解析管线（L2a 页索引 + P1..P9：剧本/文本/图鉴/音频名表/图像导出），
            //    逐包泵 + 进度 UI；缺家族只禁能力不拒绝（§四 家族自检表）
            CgPipelineReport pipeReport = null;
            yield return RunPipeline(dataRoot, log, v => pipeReport = v);
            yield return FinishPage(UpdateSummary(result, pipeReport), log, zipPath, isAndroid);
        }

        /// <summary>设备端解析管线 + 进度 UI。log 全量，状态栏只显示 [pipeline] 短行。</summary>
        static IEnumerator RunPipeline(string dataRoot, Action<string> log, Action<CgPipelineReport> gotReport = null)
        {
            // 【2026-12-01】先释放进程内 bundle 缓存再跑管线。
            // 根因（实机「更新后单人 214→207 / 双人 5→3」）：角色鉴赏/语音预载把看过的 cb 与
            // 语音 bundle 常驻在内存（CgStage.SharedBundles / CgAudioSys.bundleClipCache），
            // 而 Unity 对**同一内容**的 bundle 只允许加载一次 —— 管线用 LoadFromFile/FromMemory
            // 再打开这些文件会直接拿到 null（S5b 报 22 个「cb 扫描打不开」、S7 报 8 个音频包），
            // 于是它们从重建的 gallery.json spines[] 里消失。必须先卸载句柄再扫描。
            ReleaseResidentBundles(log);
            AndroidImportUi.SetBusy(true);
            AndroidImportUi.SetStatus("正在生成播放数据…");
            var report = new CgPipelineReport();
            yield return CgDevicePipeline.Run(dataRoot, new CgPipelineOptions
            {
                Log = s =>
                {
                    log(s);
                    AndroidImportUi.SetStatus(PipelineStatus(s));
                },
            }, report);
            log(TAG + " pipeline " + report.SummaryLine().Replace('\n', ' '));
            AndroidImportUi.SetBusy(false);
            gotReport?.Invoke(report);
        }

        /// <summary>管线前置：释放 SharedBundles 与音频 bundle 缓存（见 RunPipeline 注释）。
        /// 编辑态/无头（无 Bootstrap）时只是空操作。</summary>
        static void ReleaseResidentBundles(Action<string> log)
        {
            try
            {
                int n = CgStage.ReleaseSharedBundlesForImport();
                var audio = CgPlayerBootstrap.Instance != null ? CgPlayerBootstrap.Instance.Audio : null;
                audio?.ClearAudioCache("import");
                log(TAG + $" 释放常驻 bundle {n} 个 + 音频包缓存（管线需重新打开同一批文件）");
            }
            catch (Exception e)
            {
                log(TAG + " 释放常驻 bundle 失败（继续，失败项会在报告里记为打不开）: " + e.Message);
            }
        }

        static string PipelineStatus(string s)
        {
            int i = s.IndexOf("[pipeline] ", StringComparison.Ordinal);
            string body = i >= 0 ? s.Substring(i + 11) : s;
            return "正在生成播放数据…\n\n" + body;
        }

        // ================================================================ 分派与落地

        /// <summary>识别 zip 布局与类型。返回错误说明，null = 成功。</summary>
        public static string Inspect(string zipPath, out string prefix, out bool fullImport)
        {
            prefix = "";
            fullImport = false;
            try
            {
                using (var fs = File.OpenRead(zipPath))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    var names = zip.Entries.Select(e => e.FullName).ToList();
                    if (names.All(n => string.IsNullOrEmpty(CgUpdateUnpacker.NormalizeEntry(n))))
                        return "zip 里没有文件";
                    prefix = CgUpdateUnpacker.DetectTopPrefix(names);
                    string manName = prefix + "manifest.json";
                    fullImport = names.Any(n =>
                        CgUpdateUnpacker.NormalizeEntry(n).Equals(manName, StringComparison.OrdinalIgnoreCase));
                }
                return null;
            }
            catch (Exception e) { return "无法读取数据包：" + e.Message; }
        }

        /// <summary>完整数据包的换入目标。Android 固定内部私有目录（与首次导入同落点，
        /// 候选顺序保证导入后优先命中）；PC 用当前数据根，没有就 persistentDataPath。</summary>
        public static string FullImportTarget()
        {
            if (Application.platform == RuntimePlatform.Android)
            {
                string f = CgData.AndroidFilesDir();
                if (string.IsNullOrEmpty(f)) throw new Exception("无法获取应用内部私有目录");
                return Path.Combine(f, "playerdata");
            }
            try { return CgData.ResolveDataRoot(); }
            catch { return Path.Combine(Application.persistentDataPath, "playerdata"); }
        }

        /// <summary>
        /// 完整导入的工作线程主体：解压（跳过前缀外/垃圾段条目）→ 校验 manifest.json →
        /// 备份换入（target → target.bak → Move → 删备份；换入失败回滚备份，旧数据不丢）。
        /// </summary>
        public static void DoFullImport(string zipPath, string prefix, string target)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(target));
            if (string.IsNullOrEmpty(parent)) throw new Exception("数据目录路径无效: " + target);
            string staging = Path.Combine(parent, "playerdata.importing");
            string backup = Path.Combine(parent, "playerdata.bak");

            phase = "解压中";
            progressDone = 0;
            progressTotal = 0;
            progressLanded = 0;
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);

            using (var fs = File.OpenRead(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                progressTotal = entries.Count;
                foreach (var entry in entries)
                {
                    string rel = CgUpdateUnpacker.NormalizeEntry(entry.FullName);
                    if (rel.EndsWith("/") || rel.Length == 0) continue;
                    if (prefix.Length > 0)
                    {
                        if (!rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        rel = rel.Substring(prefix.Length);
                    }
                    if (rel.Length == 0) continue;
                    var segs = rel.Split('/');
                    if (segs.Any(s => s.Length == 0 || s.StartsWith(".") || s.StartsWith("__MACOSX")))
                        continue;
                    string dst = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    using (var s = entry.Open())
                    using (var f = new FileStream(dst, FileMode.Create, FileAccess.Write))
                        s.CopyTo(f);
                    progressDone++;
                    progressLanded++;   // 实际落地数（结果页口径）；progressDone 在换目录阶段会被拉满
                }
            }

            if (!File.Exists(Path.Combine(staging, "manifest.json")))
                throw new Exception("数据包里没有 manifest.json（应打包 playerdata 目录本身）");

            phase = "换入数据目录";
            progressDone = progressTotal;
            if (Directory.Exists(target))
            {
                if (Directory.Exists(backup)) Directory.Delete(backup, true);
                Directory.Move(target, backup);
            }
            try
            {
                Directory.Move(staging, target);
            }
            catch
            {
                if (!Directory.Exists(target) && Directory.Exists(backup))
                {
                    try { Directory.Move(backup, target); } catch { }
                }
                throw;
            }
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
        }

        /// <summary>zip 内的 bundle 文件名（给 L2a 挑页包，不解压）。</summary>
        public static List<string> ListZipBundles(string zipPath)
        {
            var names = new List<string>();
            using (var z = ZipFile.OpenRead(zipPath))
                foreach (var e in z.Entries)
                {
                    var n = Path.GetFileName(e.FullName);
                    if (n.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) names.Add(n);
                }
            return names;
        }

        // ================================================================ 结果页与工具

        static string UpdateSummary(CgUpdateResult r, CgPipelineReport pr)
        {
            string missing = r.Missing.Count > 0
                ? "\n清单缺项 " + r.Missing.Count + " 个（见 update_report.json）" : "";
            string pipe = pr == null
                ? ""
                : pr.Error != null
                    ? "\n数据生成失败：" + pr.Error.Split('\n')[0]
                    : "\n" + pr.SummaryLine().Replace("\n", " ");
            if (r.Added == 0 && r.Deleted == 0 && r.ExtrasLanded == 0)
                return "数据已是最新\n\n新增 0 · 替换 0 · 保留 " + r.Kept + missing + pipe
                     + "\n\n如内容有变请重启播放器";
            return "数据包更新完成\n\n"
                 + "新增 " + r.Added + " · 替换 " + r.Deleted + " · 保留 " + r.Kept
                 + (r.ExtrasLanded > 0 ? "\n附加文件 " + r.ExtrasLanded + " 个" : "")
                 + missing + pipe
                 + "\n\n请重启播放器后生效";
        }

        /// <summary>终态页（结果/失败）：一个「完成」按钮收尾并清理暂存包。</summary>
        static IEnumerator FinishPage(string summary, Action<string> log, string stagedZip, bool deleteStaged)
        {
            if (continueBootHint)
                summary = summary.Replace("请重启播放器后生效", "正在继续启动…")
                                 .Replace("如内容有变请重启播放器", "正在继续启动…");
            yield return AndroidImportUi.WaitForIntro(summary, "完成", log);
            AndroidImportUi.Hide();
            if (deleteStaged && !string.IsNullOrEmpty(stagedZip))
            {
                try
                {
                    if (File.Exists(stagedZip)) File.Delete(stagedZip);
                    log?.Invoke(TAG + " 已清理暂存包");
                }
                catch (Exception e) { log?.Invoke(TAG + " 暂存包清理失败（可手动删除）: " + e.Message); }
            }
        }

        static IEnumerator RunWorker(Action work, Func<string> status)
        {
            workerError = null;
            lastLog = "";
            AndroidImportUi.SetBusy(true);      // 工作阶段藏按钮（点了也不会有反应）
            var t = new Thread(() =>
            {
                try { work(); }
                catch (Exception e) { workerError = e; }
            }) { IsBackground = true };
            t.Start();
            while (t.IsAlive)
            {
                AndroidImportUi.SetStatus(status());
                yield return new WaitForSecondsRealtime(0.3f);
            }
            AndroidImportUi.SetStatus(status());   // 收尾状态刷一次
            AndroidImportUi.SetBusy(false);        // 结果/失败页由 FinishPage 重建文案与按钮
        }

        static string ProgressLine(string label)
        {
            long done = System.Threading.Volatile.Read(ref progressDone);
            long total = System.Threading.Volatile.Read(ref progressTotal);
            return total > 0 ? label + " " + done + " / " + total : label + "…";
        }

        static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = s.IndexOfAny(new[] { '\r', '\n' });
            return i < 0 ? s : s.Substring(0, i);
        }

        static string LastLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = s.LastIndexOf('\n');
            return i < 0 || i == s.Length - 1 ? s.TrimEnd() : s.Substring(i + 1).TrimEnd();
        }
    }
}
