// 设置页「导入/更新游戏包数据」编排层（2026-11-14；2026-12-03 加目录源）。
//
// 入口：CgHomeUi 设置子页「游戏数据包」行 → Run(data, log)。
// 流程：引导页二选一（zip / 文件夹）→
//   zip（Android=SAF，TkfmTreePickerActivity 的 zip 模式；编辑器=OpenFilePanel）→
//       Java 流式复制到内部 update_incoming.zip → 按包内容分派两条路：
//   完整数据包（zip 里有 manifest.json，根级或单一顶层目录下）= 导入：
//       解压到 <同目录>/playerdata.importing → 校验 manifest.json →
//       备份换入数据目录（target.bak → Move → 删备份；换入失败自动回滚）。
//   更新包（其余，bundle/剧本等改动文件）= 更新：
//       CgUpdateUnpacker.Plan/Apply(landExtras) 合并进 ResolveDataRoot() 当前生效的数据根
//       （bundles 差集 + 旧 hash 引用改写 + scripts/text/audio 等附加文件），
//       再 CgUpdateIndexer.AddMissingPages 补页索引（必须主线程，AssetBundle）。
//   文件夹（2026-12-03，实机反馈 #1：不想先打 zip）：
//       Java tree 模式按内容分流 —— 根级 manifest.json = playerdata（playerdata.importing →
//       playerdata，KIND=playerdata）；否则有 *.bundle = 游戏原始数据（rawdata.importing →
//       rawdata，KIND=raw）；都不是则报错。C# 侧 RunFolderInner：
//       · playerdata → 已在目标目录（Android）则直接跑管线，编辑器路径整目录复制换入后跑管线；
//       · raw        → CgUpdateUnpacker.PlanFromDir/ApplyFromDir（与 zip 同一份差集/落地规则）
//                      + 设备端管线（空数据根 = bootstrap，首装即播）。
//   → 结果页 → 清理暂存 zip（Android；PC 上是用户自己的文件，不删）。
//
// 线程模型：Java 复制本来就异步；解包/解压（25s~分钟级）放工作线程防主线程冻结触发
// ANR，进度走 volatile 快照轮询；索引重建回主线程。
// 生效契约 = 重启播放器（apk-player-final.md §4.2 #9：manifest/gallery 都是启动期一次性解析）。
//
// 【2026-12-06 设置页「完成并重启」+ 失败重试】
//   · 设置页入口（continueBoot=false）成功结果页 = 单按钮「完成并重启」：按钮或返回键
//     都 → 清理暂存包 → RestartApp() 走 Java 独立进程跳板做**进程级重启**（不能只重载
//     场景，返回键也只关闭会让人以为「更新了没生效」）；
//     结果页正文不再出现内部存储路径（日志照打），「请重启播放器后生效」收成
//     「点击后将自动重启并生效」。
//   · 设置页失败页 = 双按钮「重试 / 返回」：重试置 retryRequested，外层 Run 循环回到
//     zip/文件夹二选一引导页；返回 = 关闭覆盖层。
//   · 首次启动入口（continueBoot=true，CgPlayerBootstrap.RunDeviceDataImport）语义不变：
//     成功页「完成」继续启动、失败页「返回重选」回选择页，都不请求重启。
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

        /* 【2026-12-06 面向用户改文案】去掉 bundle / manifest.json / Esc 这类术语：
         * 用户只需要知道「更新包 = 合并」「完整包 = 替换」「文件夹 = 已解压的数据」。
         * 手机上没有 Esc 键，统一说「返回键」。probe/冒烟直接引用本常量，避免两处走样。 */
        public const string IntroText =
            "导入 / 更新游戏数据包\n\n"
            + "选 zip 数据包：\n"
            + "· 游戏更新包（增量）：合并进现有数据\n"
            + "· 完整数据包：替换现有数据\n"
            + "选文件夹：\n"
            + "· 已解压的数据文件夹：替换现有数据\n"
            + "· 游戏原始数据目录：app 自己解析生成\n\n"
            + "按返回键取消。";

        /* 失败页通用建议（2026-12-06）：异常首行常见英文（IOException / zip 等），
         * 对用户没有可操作性，统一补一段能照做的提示（分行写，避免在括号中间折行）。
         * 真机、冒烟与出图探针共用本常量。 */
        public const string FailureAdvice =
            "\n\n提示：\n"
            + "· 确认选的是游戏数据包（zip 或数据文件夹）\n"
            + "· 检查手机存储空间是否充足\n"
            + "· 更新过程中不要强制关闭应用";

        // ---- 工作线程进度快照（主线程只读）。long 不能标 volatile（CS0677），读侧用 Volatile.Read
        static volatile string phase = "";
        static long progressDone, progressTotal, progressLanded;
        static volatile string lastLog = "";
        static Exception workerError;
        static bool continueBootHint;   // 本次流程是"接着启动"（首次导入）而非"重启后生效"（设置页）
        static bool retryRequested;     // 设置页失败页点了「重试」→ 外层 Run 循环回引导页

        /// <summary>设置页入口。onDone 在所有终态（完成/失败/取消）后回调一次。
        /// skipIntro：首次启动选择页已经说明过一轮，不再弹第二张引导页；
        /// continueBoot：导入完要接着启动（不是设置页那种"重启后生效"），结果页文案随之改写。
        /// 【2026-12-06】设置页失败页点「重试」→ retryRequested=true，本方法重新走一遍
        /// （重新弹 zip/文件夹二选一引导页）；首次启动入口不在这里重试（由启动流程回选择页）。</summary>
        public static IEnumerator Run(CgData data, Action<string> log, Action onDone = null,
                                      bool skipIntro = false, bool continueBoot = false)
        {
            try
            {
                do
                {
                    retryRequested = false;
                    yield return RunInner(data, log, skipIntro, continueBoot);
                    if (continueBoot) yield break;   // 首次启动：失败页「返回重选」交给外层
                } while (retryRequested);
            }
            finally
            {
                onDone?.Invoke();
            }
        }

        /// <summary>
        /// 目录源入口（2026-12-03）：首次启动 Java 暂存的 rawdata、设置页选的文件夹、
        /// 编辑器冒烟都走这里。根级有 manifest.json = playerdata；否则按游戏原始数据
        /// （*.bundle）处理。onDone 在所有终态后回调一次。
        /// </summary>
        public static IEnumerator RunFolder(string srcDir, Action<string> log, Action onDone = null,
                                            bool continueBoot = false)
        {
            try
            {
                do
                {
                    retryRequested = false;
                    yield return RunFolderInner(srcDir, log, continueBoot);
                    if (continueBoot) yield break;
                } while (retryRequested);   // 目录源没有引导页，重试=重跑同一目录（设置页选文件夹
                                            // 入口的重试实际由外层 Run 循环回到二选一页，见 FinishPage）
            }
            finally
            {
                AndroidImportUi.Hide();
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

            // 1) 引导页二选一：zip 数据包 / 文件夹（playerdata 或游戏原始数据）
            bool folderMode = false;
            if (!skipIntro)
            {
                yield return AndroidImportUi.WaitForChoice(IntroText, "选择 zip 数据包", "选择文件夹", log);
                if (AndroidImportUi.LastCancelled)
                {
                    AndroidImportUi.Hide();
                    yield break;
                }
                folderMode = AndroidImportUi.LastChoice == "secondary";
            }

            // 1b) 文件夹源（2026-12-03）：playerdata 目录 / 游戏原始数据目录，后续共用设备端管线
            if (folderMode)
            {
                string srcDir = null;
                string srcErr = null;
                if (isAndroid)
                {
                    AndroidImportUi.SetBusy(true);   // 复制目录期间按钮无效
                    AndroidDataImporter.StartSystemPicker();
                    if (string.IsNullOrEmpty(AndroidDataImporter.Error))
                    {
                        AndroidImportUi.BeginProgress("正在读取所选文件夹…");   // 系统选择器已返回：进入进度页，收掉导入说明
                        yield return AndroidDataImporter.WaitForResult(log, AndroidImportUi.SetStatus);
                    }
                    /* 【2026-12-06】不再在这里 SetBusy(false)：复制结束后还有同步的目录探测/
                     * 落地派发，按钮提前放回来会出现「看得见、点了没反应」的窗口。
                     * 后续 RunWorker/RunPipeline 继续藏按钮；失败/结果页 WaitForChoice/
                     * WaitForIntro 内部会 SetBusy(false)，取消路径直接 Hide。 */
                    if (!string.IsNullOrEmpty(AndroidDataImporter.Error)
                        || AndroidDataImporter.LastState == "error")
                    {
                        yield return FinishPage("导入失败\n\n" + AndroidDataImporter.Error, log, null, false);
                        yield break;
                    }
                    if (AndroidDataImporter.LastState != "done")
                    {
                        AndroidImportUi.Hide();      // 用户取消选择：静默收尾
                        yield break;
                    }
                    bool raw = AndroidDataImporter.LastKind == "raw";
                    try { srcDir = raw ? AndroidDataImporter.StagedRawDir : FullImportTarget(); }
                    catch (Exception e) { srcErr = e.Message; }   // 迭代器 catch 里不能 yield
                    log(TAG + " folder kind=" + (AndroidDataImporter.LastKind ?? "(unknown)") + " dir=" + srcDir);
                }
                else
                {
#if UNITY_EDITOR
                    AndroidImportUi.SetStatus("请在弹出的窗口里选择文件夹…");
                    srcDir = UnityEditor.EditorUtility.OpenFolderPanel(
                        "选择 playerdata 或游戏原始数据文件夹", "", "");
                    if (string.IsNullOrEmpty(srcDir)) { AndroidImportUi.Hide(); yield break; }
#else
                    AndroidImportUi.Hide();
                    yield break;
#endif
                }
                if (srcErr != null)
                {
                    yield return FinishPage("导入失败\n\n" + srcErr, log, null, false);
                    yield break;
                }
                yield return RunFolderInner(srcDir, log, continueBoot);
                yield break;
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
                AndroidImportUi.BeginProgress("正在读取数据包…");     // 系统选择器已返回：进入进度页，收掉导入说明
                yield return AndroidDataImporter.WaitForResult(log, AndroidImportUi.SetStatus);
                // 【2026-12-06】同 folder 分支：复制完不放回按钮（后面还有同步 Inspect），
                // 由 RunWorker/结果页接管按钮显隐，避免「点了没反应」。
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
                yield return FinishPage("完整数据包导入完成\n\n共 "
                    + System.Threading.Volatile.Read(ref progressLanded) + " 个文件"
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

        /// <summary>
        /// 目录源导入主体（Android 暂存目录 / 编辑器手选目录）：
        ///   · playerdata（根级 manifest.json）→ 已在目标目录（Android 的 Java 换入）就直接跑
        ///     管线补齐；编辑器路径整目录复制换入（DoFullImportFromDir）后跑管线；
        ///   · 原始数据（*.bundle）→ PlanFromDir/ApplyFromDir（与 zip 共用同一份差集/落地规则）
        ///     + 设备端管线。空数据根 = bootstrap（StagePages 建 manifest 骨架 → 全量索引/解析），
        ///     与 zip 首次导入走的是同一条管线，不另写一套。
        /// </summary>
        static IEnumerator RunFolderInner(string srcDir, Action<string> log, bool continueBoot)
        {
            continueBootHint = continueBoot;
            if (string.IsNullOrEmpty(srcDir) || !Directory.Exists(srcDir))
            {
                yield return FinishPage("导入失败\n\n文件夹不存在：" + (srcDir ?? "(空)"), log, null, false);
                yield break;
            }

            string target = null;
            string targetErr = null;
            try { target = FullImportTarget(); } catch (Exception e) { targetErr = e.Message; }
            if (targetErr != null)
            {
                yield return FinishPage("导入失败\n\n" + targetErr, log, null, false);
                yield break;
            }

            bool sameDir = SamePath(srcDir, target);
            bool hasManifest = File.Exists(Path.Combine(srcDir, "manifest.json"));
            log(TAG + " folder src=" + srcDir + " target=" + target
                + " playerdata=" + hasManifest + " same=" + sameDir);

            // ---------------- playerdata 目录 ----------------
            if (hasManifest)
            {
                if (!sameDir)
                {
                    // 编辑器 / 非暂存目录：整目录复制换入（与 zip 完整包同一套 staging/备份语义）
                    yield return RunWorker(() => DoFullImportFromDir(srcDir, target),
                        () => "正在导入数据文件夹\n\n目标 " + target + "\n\n" + ProgressLine("复制中"));
                    if (workerError != null)
                    {
                        yield return FinishPage("导入失败\n\n" + FirstLine(workerError.Message)
                            + "\n\n旧数据已保留。", log, null, false);
                        yield break;
                    }
                }
                CgPipelineReport fullReport = null;
                yield return RunPipeline(target, log, v => fullReport = v);
                yield return FinishPage("完整数据导入完成\n\n"
                    + (fullReport?.SummaryLine() ?? "")
                    + "\n\n请重启播放器后生效", log, null, false);
                yield break;
            }

            // ---------------- 游戏原始数据目录 ----------------
            bool anyBundle = false;
            string scanErr = null;
            try
            {
                foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                    if (f.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) { anyBundle = true; break; }
            }
            catch (Exception e) { scanErr = e.Message; }
            if (scanErr != null)
            {
                yield return FinishPage("导入失败\n\n无法读取所选文件夹：" + scanErr, log, null, false);
                yield break;
            }
            if (!anyBundle)
            {
                yield return FinishPage("导入失败\n\n所选文件夹既不是 playerdata（根目录没有 manifest.json），"
                    + "也不是游戏原始数据（找不到 *.bundle）。\n\n"
                    + "请选择：① 解压出来的 playerdata 文件夹本身；"
                    + "② 游戏原始数据目录（游戏 files/data，或其上层 files / 游戏根目录）。",
                    log, null, false);
                yield break;
            }

            string dirErr = null;
            try { Directory.CreateDirectory(target); } catch (Exception e) { dirErr = e.Message; }
            if (dirErr != null)
            {
                yield return FinishPage("导入失败\n\n无法创建数据目录：" + dirErr, log, null, false);
                yield break;
            }

            // Android 内部暂存的 rawdata 是副本：落地时删源文件，8GB 级导入不额外占一份空间；
            // 用户自己的目录（编辑器手选）绝不删。
            bool staged = AndroidDataImporter.IsStagedRaw(srcDir);

            CgUpdatePlan plan = null;
            yield return RunWorker(
                () => plan = CgUpdateUnpacker.PlanFromDir(srcDir, target),
                () => "正在解析原始数据\n\n" + (plan != null
                    ? "新增 " + plan.Add.Count + " · 替换 " + plan.Delete.Count + " · 保留 " + plan.Keep.Count
                    : "…"));
            if (workerError != null)
            {
                yield return FinishPage("导入失败\n\n解析原始数据出错：\n" + FirstLine(workerError.Message),
                    log, null, false);
                yield break;
            }
            log(TAG + " raw plan add=" + plan.Add.Count + " del=" + plan.Delete.Count
                + " keep=" + plan.Keep.Count + " missing=" + plan.Missing.Count);

            CgUpdateResult result = null;
            yield return RunWorker(
                () => result = CgUpdateUnpacker.ApplyFromDir(srcDir, target, plan,
                             s => { lastLog = s; log(s); }, landExtras: true, deleteLanded: staged),
                () => "正在落地原始数据\n\n" + (result != null
                    ? "已落地 " + result.Added + " / " + plan.Add.Count + " · 替换 " + result.Deleted
                    : "…")
                    + "\n\n" + LastLine(lastLog));
            if (workerError != null || result == null || !result.Ok)
            {
                string err = workerError != null ? FirstLine(workerError.Message)
                                                 : FirstLine(result?.Error ?? "未知错误");
                yield return FinishPage("导入失败\n\n" + err + "\n\n详见 update_report.json / logcat",
                    log, null, false);
                yield break;
            }

            CgPipelineReport pipeReport = null;
            yield return RunPipeline(target, log, v => pipeReport = v);

            // 暂存副本清理放 worker：同版本重导时 plan.Add=0，rawdata 里仍是 8GB 全量，
            // 主线程 Directory.Delete 会卡结果页。
            if (staged)
                yield return RunWorker(() => DeleteStagedRawDir(log), () => "正在清理暂存原始数据…");

            yield return FinishPage("原始数据导入完成\n\n新增 " + result.Added
                + " · 替换 " + result.Deleted + " · 保留 " + result.Kept
                + "\n" + (pipeReport?.SummaryLine() ?? "")
                + "\n\n请重启播放器后生效", log, null, false);
        }

        static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(
                    Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>导入成功后清掉 Android 内部暂存的 rawdata（原始数据副本，8GB 级）。</summary>
        static void DeleteStagedRawDir(Action<string> log)
        {
            string dir = AndroidDataImporter.StagedRawDir;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                Directory.Delete(dir, true);
                log?.Invoke(TAG + " 已清理暂存原始数据目录 " + dir);
            }
            catch (Exception e) { log?.Invoke(TAG + " 暂存原始数据目录清理失败（可手动删除）: " + e.Message); }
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
            AndroidImportUi.BeginProgress("正在生成播放数据…");   // 收掉引导页正文（见 RunWorker 注释）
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
            string staging = StagingPathFor(target);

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

            SwapInDirectory(staging, target);
        }

        /// <summary>
        /// 目录版完整导入（2026-12-03，编辑器/非暂存路径）：把用户选的 playerdata 目录
        /// 整树复制到 staging（跳过点开头/__MACOSX 垃圾）→ 校验 manifest.json →
        /// 与 zip 完整包共用 SwapInDirectory 的备份换入语义。
        /// </summary>
        public static void DoFullImportFromDir(string sourceDir, string target)
        {
            string staging = StagingPathFor(target);

            phase = "复制中";
            progressDone = 0;
            progressTotal = 0;
            progressLanded = 0;
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);

            var files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
            progressTotal = files.Length;
            foreach (var src in files)
            {
                string rel = Path.GetRelativePath(sourceDir, src).Replace('\\', '/');
                var segs = rel.Split('/');
                if (segs.Any(s => s.Length == 0 || s.StartsWith(".") || s.StartsWith("__MACOSX")))
                    continue;
                string dst = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(src, dst, true);
                progressDone++;
                progressLanded++;
            }

            if (!File.Exists(Path.Combine(staging, "manifest.json")))
                throw new Exception("所选文件夹根级没有 manifest.json（应选 playerdata 目录本身）");

            SwapInDirectory(staging, target);
        }

        static string StagingPathFor(string target)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(target));
            if (string.IsNullOrEmpty(parent)) throw new Exception("数据目录路径无效: " + target);
            return Path.Combine(parent, "playerdata.importing");
        }

        /// <summary>备份换入（zip 完整包 / 目录完整包共用）：target→target.bak→staging→target，
        /// 换入失败自动回滚备份。</summary>
        static void SwapInDirectory(string staging, string target)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(target));
            string backup = Path.Combine(parent, "playerdata.bak");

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

        /// <summary>终态页（2026-12-06 改）：
        ///  · 设置页成功 → 单按钮「完成并重启」；按钮或返回键都 = 清理暂存包 → 进程级重启；
        ///  · 设置页失败 → 双按钮「重试 / 返回」，重试置 retryRequested（外层 Run 回到二选一页）；
        ///  · 首次启动（continueBoot）→ 成功「完成」继续启动 / 失败「返回重选」，绝不请求重启。</summary>
        static IEnumerator FinishPage(string summary, Action<string> log, string stagedZip, bool deleteStaged)
        {
            bool failed = summary.StartsWith("导入失败", StringComparison.Ordinal);
            retryRequested = false;
            if (failed) summary += FailureAdvice;

            if (continueBootHint)
            {
                // 首次启动：成功后本次启动直接继续（不重启）；失败回选择页让用户重选。
                summary = summary.Replace("请重启播放器后生效", "正在继续启动…")
                                 .Replace("如内容有变请重启播放器", "正在继续启动…");
                yield return AndroidImportUi.WaitForIntro(summary, failed ? "返回重选" : "完成", log);
                AndroidImportUi.Hide();
                CleanupStaged(stagedZip, deleteStaged, log);
                yield break;
            }

            if (failed)
            {
                yield return AndroidImportUi.WaitForChoice(summary, "重试", "返回", log);
                retryRequested = !AndroidImportUi.LastCancelled && AndroidImportUi.LastChoice == "primary";
                AndroidImportUi.Hide();
                CleanupStaged(stagedZip, deleteStaged, log);
                log(TAG + (retryRequested ? " 用户选择重试：回到导入方式选择页" : " 用户选择返回：关闭导入页"));
                yield break;
            }

            // 成功：结果页不展示内部存储路径（日志里照打），重启提示收成一句可操作说明。
            summary = ScrubInternalPaths(summary)
                .Replace("请重启播放器后生效", "点击后将自动重启并生效")
                .Replace("如内容有变请重启播放器", "点击后将自动重启并生效");
            yield return AndroidImportUi.WaitForIntro(summary, "完成并重启", log);
            AndroidImportUi.Hide();
            // 重启前必须先把暂存包清掉：重启后进程就没了，不能再做任何收尾。
            CleanupStaged(stagedZip, deleteStaged, log);
            /* 【2026-12-06 口径】按钮与返回键语义一致：都重启生效。页面已写明
             * 「点击后将自动重启并生效」，返回键若只关闭会让人误以为「更新了没生效」，
             * 要等下次冷启动 —— 不符合「点完就生效」的预期。 */
            log(TAG + " 正在重启播放器…");
            RestartApp();
        }

        static void CleanupStaged(string stagedZip, bool deleteStaged, Action<string> log)
        {
            if (!deleteStaged || string.IsNullOrEmpty(stagedZip)) return;
            try
            {
                if (File.Exists(stagedZip)) File.Delete(stagedZip);
                log?.Invoke(TAG + " 已清理暂存包");
            }
            catch (Exception e) { log?.Invoke(TAG + " 暂存包清理失败（可手动删除）: " + e.Message); }
        }

        /// <summary>结果页面向用户：丢掉含内部存储路径的行（日志里照打原文）。
        /// 当前成功页文案已不带路径，这里是二次兜底（改文案时误加也不会漏给用户）。</summary>
        public static string ScrubInternalPaths(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            // 设备内部：/data/user/0/<pkg>/files、/data/data/<pkg>、外置 /storage/emulated/0/Android/...
            string[] markers = { "/data/user/0/", "/data/data/", "/storage/emulated/", "/storage/self/" };
            var kept = new List<string>();
            foreach (var line in s.Split('\n'))
            {
                bool internalPath = false;
                foreach (var m in markers)
                    if (line.IndexOf(m, StringComparison.Ordinal) >= 0) { internalPath = true; break; }
                if (!internalPath) kept.Add(line);
            }
            string outp = string.Join("\n", kept);
            while (outp.Contains("\n\n\n")) outp = outp.Replace("\n\n\n", "\n\n");
            return outp.TrimEnd();
        }

        // ================================================================ 重启

        /// <summary>本进程是否已请求重启（Editor/非 Android 只置位不退出，供冒烟断言）。</summary>
        public static bool RestartRequestedForTest { get; private set; }

        /// <summary>设置页失败页是否点了「重试」（外层 Run 循环据此回到引导页）。</summary>
        public static bool RetryRequestedForTest => retryRequested;

        /// <summary>冒烟用：清掉上一次的重启/重试请求。</summary>
        public static void ResetRestartAndRetryForTest()
        {
            RestartRequestedForTest = false;
            retryRequested = false;
        }

        /// <summary>
        /// 进程级重启（2026-12-06，独立进程跳板版）：manifest/gallery 等都是启动期一次性解析，
        /// 只重载场景不生效。Android 走 Java 跳板 TkfmRestartActivity（ProcessPhoenix 模式）：
        /// 跳板跑在独立进程 :restart，restart() 只以 NEW_TASK 起它（不 CLEAR_TASK —— 否则
        /// UnityPlayerActivity 被 destroy 时 Unity 会 kill 主进程，跳板来不及起来），
        /// 跳板 onCreate 里杀主进程 → 等 /proc/<pid> 消失 → 起 launcher Intent(CLEAR_TASK) 冷启动。
        /// 编辑器/其它平台只打日志 + 置 RestartRequestedForTest，绝不真的退出编辑器。
        /// </summary>
        public static void RestartApp()
        {
            RestartRequestedForTest = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity == null)
                    {
                        Debug.LogError(TAG + " 重启失败：currentActivity 为空（请手动重开播放器）");
                        return;
                    }
                    using (var restart = new AndroidJavaClass("com.tkfm.cgplayer.TkfmRestartActivity"))
                        restart.CallStatic("restart", activity);
                }
                Debug.Log(TAG + " 已请求进程级重启（TkfmRestartActivity）");
            }
            catch (Exception e)
            {
                Debug.LogError(TAG + " 重启失败（请手动重开播放器）: " + e);
            }
#else
            Debug.Log(TAG + " 编辑器/非 Android 平台：跳过真实重启（RestartRequestedForTest=true）");
#endif
        }

        /// <summary>冒烟专用：把结果/失败页按真机口径走一遍（Editor 下重启只置位）。
        /// 不重启进程，调用方手动泵协程 + 点按钮（或 AndroidImportUi.InjectCancelForTest
        /// 模拟返回键）。</summary>
        public static IEnumerator FinishPageForTest(string summary, Action<string> log, bool continueBoot = false)
        {
            continueBootHint = continueBoot;
            yield return FinishPage(summary, log, null, false);
        }

        static IEnumerator RunWorker(Action work, Func<string> status)
        {
            workerError = null;
            lastLog = "";
            /* 【2026-12-03 实机反馈】解析/落地阶段先收掉引导页正文（数据导入说明），
             * 标题换成状态行首行（"正在解析更新包" / "正在落地原始数据"…）。
             * 旧版整段工作期都留着引导页的「选 zip / 选文件夹…」说明，直到结果页才覆盖。 */
            AndroidImportUi.BeginProgress(FirstLine(status()));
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
