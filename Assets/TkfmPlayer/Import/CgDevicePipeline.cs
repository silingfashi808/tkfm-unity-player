// 设备端解析管线 · 编排器（import_parse_pipeline_plan_2026-11-15.md §二 P1..P9）。
//
// 目标形态：用户只传原始游戏资产（更新包 zip / files/data 目录 / tkfm.zip），
// 导入完成后 app 自己解析生成播放器所需数据，重启即播 —— 全程零 PC 工具参与。
// 产物写回 dataRoot 的 PC 管线同一布局：
//   scripts/savg<id>.json  avgdata.json  text/<lang>.json  text/charnames_<lang>.json
//   gallery.json  gallery/chars|cgpreviews/*.png  avgbg/*.png  manifest.json（合并）
//   pipeline_report.json（家族自检 + 覆盖率）  pipeline_state.json（幂等基线）
//
// 线程模型（计划 §六）：
//   - AssetBundle/Texture/ReadPixels 必须**主线程**：协程逐 bundle 泵（每帧让步）；
//   - 纯字节解析（savg/PacketData/gallery 组装/写盘）在 worker 线程；
//   - 图像导出 GPU 合成（Blit→ReadPixels→EncodeToPNG），**每个 bundle 只加载一次**，
//     每帧限量防卡顿。
//
// 幂等：pipeline_state.json 记录数据源 bundle 的 CRC32；源没变 → 跳过 JSON 写盘 /
// 音频名表重扫；图像导出按"目标文件存在"跳过。ForceRedo 全量重跑。
// 例外（2026-11-22）：对白表 text/<TextLang>.json 不设锚点、每次管线运行都重写——
// 增量更新的新台词必须进表（旧版"文件存在即跳过"导致实机新增剧本"〔未收录文本 175xxx〕"）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TkfmPlayer
{
    public sealed class CgPipelineOptions
    {
        public bool ForceRedo;                  // 忽略状态基线全量重跑
        public bool SkipImages;                 // 跳过 P8/P9 图像导出（对账跑批：只验数据面）
        public bool SkipManifestPages;          // 跳过 P5 页索引补全（L2a 已跑过/对账跑批）
        public string[] Languages = { "jp", "tc", "sc", "en", "kr" };
        /* P3（2026-11-17）：对白表（TextData，14.9 万条/语言）只解析+落盘这一种语言——
         * 运行时本来就是单语言（CgData.LoadText 只读 text/<lang>.json），管线默认写 5 语言
         * 是 61 MB / 设备约 20 s 的浪费；换语言 = 换整包重新导入，不做增量补。
         * CharacterStr charnames_<lang>（几百行/语言）与 FemdomStr_sc（图鉴标题真值）不受影响。 */
        public string TextLang = "sc";
        public int ImagesPerFrame = 6;          // GPU 导出每帧上限
        public Action<string> Log;
    }

    public sealed class CgPipelineReport
    {
        public Dictionary<string, int> Families = new Dictionary<string, int>();
        public List<string> FamilyNotes = new List<string>();      // 缺失家族的影响说明
        public int ScriptsParsed, ScriptsWritten, PageScripts, Pages, PagesAdded;
        public long TextEntries; public int LanguagesWritten;
        public int GalleryChars, GallerySlots, NativePreviews, Portraits;
        public int AudioEntries, BgmEntries, AvgbgEntries;
        public int AvgbgExported, PortraitExported, CgPreviewExported;
        /* P4①（2026-11-17）：音频名表阶段耗时（先量后改的"量"——全量导入 28 min 里音频段
         * 的真实占比）。AudioMs = StageAudio 整段墙钟（含 CRC + 枚举 + 写 manifest）；
         * AudioCrcMs = 其中 839 包 × 2.45 GiB 的 CRC32 部分；AudioSlowest = 单包枚举最慢一笔。 */
        public double AudioMs, AudioCrcMs, AudioBundleMaxMs;
        public int AudioStreamFallbacks;   // P4②：快路径（LoadFromFile 偏移）失败→回退旧路径的包数（性能劣化一望即知）
        public string AudioSlowest = "";
        public List<string> Warnings = new List<string>();
        public string Error;
        public double Seconds;

        public JObject ToJson()
        {
            return new JObject
            {
                ["generated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["seconds"] = Math.Round(Seconds, 1),
                ["families"] = JObject.FromObject(Families),
                ["familyNotes"] = new JArray(FamilyNotes),
                ["scripts"] = new JObject { ["parsed"] = ScriptsParsed, ["written"] = ScriptsWritten, ["page_scripts"] = PageScripts },
                ["pages"] = new JObject { ["total"] = Pages, ["added_by_l2a"] = PagesAdded },
                ["text"] = new JObject { ["entries"] = TextEntries, ["languages"] = LanguagesWritten },
                ["gallery"] = new JObject { ["chars"] = GalleryChars, ["cgs"] = GallerySlots,
                                            ["native"] = NativePreviews, ["portraits"] = Portraits },
                ["audio"] = new JObject { ["entries"] = AudioEntries, ["bgm"] = BgmEntries,
                                          ["audio_ms"] = Math.Round(AudioMs), ["audio_crc_ms"] = Math.Round(AudioCrcMs),
                                          ["audio_bundle_max_ms"] = Math.Round(AudioBundleMaxMs), ["audio_slowest"] = AudioSlowest,
                                          ["audio_stream_fallbacks"] = AudioStreamFallbacks },
                ["avgbg"] = new JObject { ["names"] = AvgbgEntries, ["exported"] = AvgbgExported },
                ["images"] = new JObject { ["avgbg"] = AvgbgExported, ["portraits"] = PortraitExported, ["cgpreviews"] = CgPreviewExported },
                ["warnings"] = new JArray(Warnings),
                ["error"] = Error ?? "",
            };
        }

        /// <summary>§四 家族自检的"结果页一句话"（缺什么只禁能力不拒绝）。</summary>
        public string SummaryLine()
        {
            if (Error != null) return "解析失败：" + Error;
            string s = $"剧本 {ScriptsParsed} · 页 {Pages} · 图鉴 {GalleryChars}角色/{GallerySlots}CG · "
                     + $"文本 {TextEntries}条/{LanguagesWritten}语言 · 音频名 {AudioEntries + BgmEntries}";
            if (Warnings.Count > 0) s += $"\n注意 {Warnings.Count} 条（详见 pipeline_report.json）";
            return s;
        }
    }

    public static class CgDevicePipeline
    {
        public const string TAG = "[pipeline]";
        const string StateFile = "pipeline_state.json";
        const string ReportFile = "pipeline_report.json";
        public const int StateVersion = 1;

        // ============================================================ 入口

        /// <summary>主线程协程入口（宿主 = CgUpdateImportFlow / 编辑器冒烟）。终态回调 done 一次。</summary>
        public static IEnumerator Run(string dataRoot, CgPipelineOptions opt, CgPipelineReport report,
                                      Action done = null)
        {
            return RunWrapped(dataRoot, opt, report, done);
        }

        // 迭代器里不能 yield 进带 catch 的 try —— 手动泵 RunInner，MoveNext 的异常在迭代器外接住。
        static IEnumerator RunWrapped(string dataRoot, CgPipelineOptions opt, CgPipelineReport report, Action done)
        {
            opt = opt ?? new CgPipelineOptions();
            report = report ?? new CgPipelineReport();
            var sw = Stopwatch.StartNew();
            Action<string> log = m => opt.Log?.Invoke(m);
            Exception err = null;
            var it = Flatten(RunInner(dataRoot, opt, report, log));
            while (true)
            {
                bool moved;
                try { moved = it.MoveNext(); }
                catch (Exception e)
                {
                    err = e;
                    report.Error = e.ToString();
                    UnityEngine.Debug.LogError($"{TAG} 管线异常: {e}");
                    moved = false;
                }
                if (!moved) break;
                yield return it.Current;
            }

            report.Seconds = sw.Elapsed.TotalSeconds;
            try
            {
                File.WriteAllText(Path.Combine(dataRoot, ReportFile),
                    report.ToJson().ToString(Formatting.Indented), new UTF8Encoding(false));
            }
            catch (Exception e) { log($"{TAG} 报告写盘失败: {e.Message}"); }
            if (err != null) log($"{TAG} FAIL {FirstLine(report.Error)}");
            else log($"{TAG} done {report.SummaryLine()} ({report.Seconds:F1}s)");
            done?.Invoke();
        }

        /// <summary>
        /// 递归展开嵌套 IEnumerator（= Unity StartCoroutine 的嵌套协程语义）。
        /// 宿主可能不是 Unity 协程（编辑器冒烟手动泵），RunInner 里的
        /// `yield return StageX(...)` 必须在这里摊平，否则 stage 不会被执行。
        /// </summary>
        static IEnumerator Flatten(IEnumerator it)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(it);
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                if (!top.MoveNext())
                {
                    stack.Pop();
                    continue;
                }
                if (top.Current is IEnumerator nested) stack.Push(nested);
                else yield return top.Current;      // null = 让一帧（真宿主）；手动泵 = 继续
            }
        }

        static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = s.IndexOfAny(new[] { '\r', '\n' });
            return i < 0 ? s : s.Substring(0, i);
        }

        static IEnumerator RunInner(string dataRoot, CgPipelineOptions opt, CgPipelineReport report, Action<string> log)
        {
            string bundlesDir = Path.Combine(dataRoot, "bundles");
            if (!Directory.Exists(bundlesDir))
                throw new FileNotFoundException("数据根下没有 bundles/：" + dataRoot);

            // ---- S0 扫族（§四 家族自检表）
            var allBundles = Directory.GetFiles(bundlesDir, "*.bundle")
                .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var fams = Classify(allBundles);
            foreach (var kv in fams) report.Families[kv.Key] = kv.Value.Count;
            log($"{TAG} 家族: " + string.Join(" ", fams.Select(kv => kv.Key + "=" + kv.Value.Count)));
            foreach (var need in RequiredFamilies)
                if (!fams.TryGetValue(need.key, out var n) || n.Count == 0)
                {
                    report.Warnings.Add($"缺 {need.key} 家族：{need.impact}");
                    report.FamilyNotes.Add($"{need.key}: {need.impact}");
                    log($"{TAG} 缺家族 {need.key}（{need.impact}）——只禁能力不拒绝");
                }

            var state = LoadState(dataRoot);

            // ---- S1 P5 页索引（L2a 全量化；无 manifest.json = 原始数据首次导入，先建骨架）
            yield return StagePages(dataRoot, fams, opt, report, log);
            var pageKeys = ReadPageKeys(dataRoot);
            report.Pages = pageKeys.Count;

            // ---- S2 P1 savg 反汇编
            List<SavgScript> scripts = new List<SavgScript>();
            yield return StageAvgdata(dataRoot, bundlesDir, fams, opt, report, state, log, scripts);
            if (scripts.Count == 0)
                log($"{TAG} 无 savg 剧本（无 avgdata 家族）——跳过 P2/P4");

            // ---- S3/S4 stringdata + maindata（P3/P4 表）
            var textTables = new TextTables();
            yield return StageStringdata(dataRoot, bundlesDir, fams, opt, report, log, textTables);
            var mainTables = new MainTables();
            yield return StageMaindata(dataRoot, bundlesDir, fams, opt, report, log, mainTables);

            if (scripts.Count > 0 && mainTables.CharRows != null && mainTables.Femdom != null && textTables.NamesSc != null)
            {
                // ---- S5 图像导出计划：charpics / cgpack / avgbg 的贴图名扫描（主线程）
                var plan = new ImagePlan();
                yield return ScanImageNames(bundlesDir, fams, plan, report, log);

                // ---- S5b spine 分类索引：cb 家族逐包读 prefab 直接子节点（双人 = model_ ≥ 2）
                var spineIdx = new CgGalleryBuilder.SpineIndex();
                yield return ScanCbSpines(dataRoot, bundlesDir, fams, spineIdx, report, log);

                // ---- S6 P2 + P4 gallery 组装（worker；native/portrait 按"确定会落盘"写入）
                // 【真机 2026-11-16】worker 里**禁止调用 log**：导入流程的 log 链最终会写
                // AndroidImportUi 的 UI Text（SetVerticesDirty → IsActive → 主线程断言）。
                // 日志一律回到主线程收尾再打，worker 只做纯数据 + 文件 IO。
                CgGalleryBuilder.PageScriptMap op16 = null;
                int chars = 0, slots = 0;
                string galleryLog = null;
                List<string> galleryWarns = null;
                var buildDone = new ManualResetEvent(false);
                Exception workerErr = null;
                var th = new Thread(() =>
                {
                    try
                    {
                        (op16, chars, slots, galleryLog, galleryWarns) = BuildGallery(dataRoot, scripts, mainTables.CharRows,
                            textTables.NamesSc, textTables.NamesJp, mainTables.Femdom, textTables.FemdomStr,
                            textTables.TextSc, pageKeys, plan, spineIdx);
                    }
                    catch (Exception e) { workerErr = e; }
                    finally { buildDone.Set(); }
                }) { IsBackground = true, Name = "tkfm-gallery-build" };
                th.Start();
                while (!buildDone.WaitOne(100)) yield return null;
                if (workerErr != null) throw new Exception("gallery 组装失败: " + workerErr.Message, workerErr);
                if (galleryLog != null) log(galleryLog);
                if (galleryWarns != null) report.Warnings.AddRange(galleryWarns);
                report.GalleryChars = chars;
                report.GallerySlots = slots;
                report.NativePreviews = plan.Native.Count;
                report.Portraits = plan.PortraitIds.Count;
                report.PageScripts = op16.ByPage.Count;

                // ---- S7 P6 音频名表（主线程逐包 GetAllAssetNames）
                yield return StageAudio(dataRoot, bundlesDir, fams, opt, report, state, log);

                // ---- S6b P4b 触摸/语音数据（2026-11-30；2026-12-03 移到音频名表之后）：
                // Interactive + InteractiveStr + CommonStr → touch.json；#7 需要 manifest.audio
                // 判断 voicePage/voiceExtra 的真实可播条目。
                yield return StageTouchJson(dataRoot, mainTables.Interact, textTables, report, log);

                // ---- S8 manifest 合并（P2 page_scripts + scripts 清单 + P8 avgbg 名表）
                ManifestMerge(dataRoot, scripts, op16, pageKeys, plan.Avgbg.Keys.ToList(), report, log);

                // ---- S9 P8 avgbg 导出（GPU）
                yield return StageAvgbg(dataRoot, bundlesDir, plan, opt, report, log);

                // ---- S10 P9 图鉴图片导出（GPU）→ gallery.json 字段复核
                if (!opt.SkipImages)
                    yield return StageGalleryImages(dataRoot, bundlesDir, plan, opt, report, log);

                // ---- S11 P7 UI 素材就位（种子复制，见 CgUiSpriteExporter 头注：uis bundle
                //      的内嵌 Sprite 用 Unity 运行时 API 读不到，C# 现场解析不可行）
                yield return CgUiSpriteExporter.Export(dataRoot, report, log);

            }
            else if (scripts.Count == 0)
            {
                report.Warnings.Add("无剧本/表数据：图鉴与 page_scripts 未生成");
            }

            // ---- S12 回忆板块种子（memories.json + banner + UI_Memories 素材）
            // 与图鉴/文本是否齐全无关：种子自身带数据，导入早期也能打开「回忆」。
            yield return CgMemoriesSeedExporter.Export(dataRoot, report, log);

            SaveState(dataRoot, state);
        }

        // 迭代器不能带 out 参数：表解析结果用可变 holder 传回
        sealed class TextTables
        {
            public Dictionary<string, string> TextSc;
            public Dictionary<int, string[]> NamesSc, NamesJp;
            public Dictionary<int, string> FemdomStr;
            // ---- 2026-11-30 P4b 触摸/语音
            public Dictionary<int, string> InteractStrSc, InteractStrJp;
            public Dictionary<int, string> CommonStrSc, CommonStrJp;
        }

        sealed class MainTables
        {
            public Dictionary<int, CgCharRow> CharRows;
            public CgPacketTables.FemdomTable Femdom;
            public CgPacketTables.InteractTable Interact;   // 2026-11-30 P4b 触摸/语音
        }

        // ============================================================ 家族

        static readonly (string key, string impact)[] RequiredFamilies =
        {
            ("cg", "无 CG 页可播"),
            ("cb", "角色层退化 cb00000 兜底"),
            ("avgdata", "剧本无法解析（播放/图鉴不可用）"),
            ("stringdata", "对白文本与角色名缺失"),
            ("maindata", "图鉴槽位表/粒子库缺失"),
            ("cgpack", "图鉴无原生预览"),
            ("charpics", "图鉴无角色缩略图"),
            ("particles", "粒子特效缺失"),
            ("avgbg", "op9 背景缺失"),
            ("sound", "音效/台词静音"),
            ("bgm", "无 BGM"),
            ("uis", "UI 皮肤素材缺失"),
        };

        static Dictionary<string, List<string>> Classify(List<string> names)
        {
            var fams = new Dictionary<string, List<string>>();
            void Add(string k, string n)
            {
                if (!fams.TryGetValue(k, out var l)) fams[k] = l = new List<string>();
                l.Add(n);
            }
            foreach (var n in names)
            {
                if (n.StartsWith("cg", StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(n, @"^cg\d{5}_"))
                    Add("cg", n);
                else if (n.StartsWith("scg", StringComparison.OrdinalIgnoreCase)) Add("scg", n);
                else if (n.StartsWith("cb", StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(n, @"^cb\d+_"))
                    Add("cb", n);
                else if (n.StartsWith("cgpack")) Add("cgpack", n);
                else if (n.StartsWith("charpics")) Add("charpics", n);
                else if (n.StartsWith("avgbg")) Add("avgbg", n);
                else if (n.StartsWith("avgdata")) Add("avgdata", n);
                else if (n.StartsWith("stringdata")) Add("stringdata", n);
                else if (n.StartsWith("maindata")) Add("maindata", n);
                else if (n.StartsWith("particles")) Add("particles", n);
                else if (n.StartsWith("uis")) Add("uis", n);
                else if (n.StartsWith("sound")) Add("sound", n);
                else if (n.StartsWith("bgm")) Add("bgm", n);
                else if (n.StartsWith("font")) Add("font", n);
                else Add("other", n);
            }
            return fams;
        }

        // ============================================================ bundle 泵（主线程）

        /// <summary>剥 1 字节前缀加载 bundle；返回 null = 加载失败（已记 warning）。</summary>
        static AssetBundle OpenBundle(string path, CgPipelineReport report)
        {
            byte[] raw = File.ReadAllBytes(path);
            byte[] bytes = CgUpdateUnpacker.Stripped(raw);
            var ab = AssetBundle.LoadFromMemory(bytes);
            if (ab == null) report?.Warnings.Add("LoadFromMemory 失败: " + Path.GetFileName(path));
            return ab;
        }

        /* 【P4② 2026-11-18 定案】音频名表专用：免"整文件读入"。sound+bgm 839 包 2.45 GiB，旧路径
         * File.ReadAllBytes + LoadFromMemory 只为 GetAllAssetNames()，是全量导入 28 min 的大头。
         * 定案 = AssetBundle.LoadFromFile(path, crc=0, offset=1)：LZ4 包按需从盘读目录块（OS 分页，
         * 无 managed 整包拷贝），offset 从文件头跳过 1 字节随机前缀，crc=0 不校验（同旧路径口径）。
         * 走弯路的记录（都由冒烟 audio_stream_fallbacks 计数逮住）：①LoadFromStream 单参重载 +
         * Seek(1) → Unity 总把流位置重置回 0（文档明示），61/61 返回 null；②以为 LoadFromStream
         * 第三参是 offset，实为 managedReadBufferSize（传 1 仍 61/61 null）。LoadFromFile 的
         * offset 语义才是"从文件头起读"，且免去流生命周期管理（LZ4 惰性读由 Unload 收口）。
         * 名字仍走 GetAllAssetNames（小写路径）→ 归一口径不变；**与旧路径的集合相等由冒烟
         * "audio-names-equal" 断言钉死**（61 包子集逐包两路径比对，CgDevicePipelineSmoke.ReconcileAudioNames）。
         * 异常/null → 逐包回退旧 LoadFromMemory 路径（回退=旧路径同实现；回退自身失败与
         * 旧 OpenBundle 同结局：异常上抛中止导入）。 */
        static List<string> OpenBundleAssetNames(string path, CgPipelineReport report)
        {
            string fn = Path.GetFileName(path);
            AssetBundle ab = null;
            try
            {
                bool prefixed;
                using (var fs = File.OpenRead(path))
                {
                    var head = new byte[8];
                    int got = fs.Read(head, 0, 8);
                    // 前缀判定：缓冲读满(got==8)且 UnityFS@1 ⇒ 有 1 字节前缀（got 是缓冲读取数不是文件长度）。
                    prefixed = got >= 8 && head[1] == 'U' &&
                               Encoding.ASCII.GetString(head, 1, 7) == "UnityFS";
                }
                ab = prefixed ? AssetBundle.LoadFromFile(path, 0, 1) : AssetBundle.LoadFromFile(path);
                if (ab != null)
                {
                    var names = new List<string>();
                    foreach (var n in ab.GetAllAssetNames()) names.Add(n);
                    return names;
                }
                report?.Warnings.Add("LoadFromFile 返回 null，回退 LoadFromMemory: " + fn);
            }
            catch (Exception e)
            {
                report?.Warnings.Add("LoadFromFile 异常，回退 LoadFromMemory: " + fn + " " + e.Message);
            }
            finally
            {
                if (ab != null) { try { ab.Unload(true); } catch { /* 回退路径重试 */ } }
            }
            // 回退：旧路径（整文件读入；OpenBundle 同款，warning 口径一致）。计一次回退——
            // 全量导入里 nonzero 就意味着快路径（LoadFromFile 偏移）没走通（性能回到旧口径）。
            if (report != null) report.AudioStreamFallbacks++;
            byte[] raw = File.ReadAllBytes(path);
            var ab2 = AssetBundle.LoadFromMemory(CgUpdateUnpacker.Stripped(raw));
            if (ab2 == null) { report?.Warnings.Add("LoadFromMemory 失败: " + fn); return null; }
            try
            {
                var names = new List<string>();
                foreach (var n in ab2.GetAllAssetNames()) names.Add(n);
                return names;
            }
            finally { ab2.Unload(true); }
        }

        /// <summary>读 bundle 内全部 TextAsset 字节（主线程；用完立刻 Unload(true)）。</summary>
        static IEnumerator PumpTextAssets(string path, Dictionary<string, byte[]> into,
                                          CgPipelineReport report, Action<string> log)
        {
            yield return null;   // 读整包文件前让一帧
            var ab = OpenBundle(path, report);
            if (ab == null) yield break;
            try
            {
                int n = 0;
                foreach (var name in ab.GetAllAssetNames())
                {
                    var a = ab.LoadAsset<TextAsset>(name);
                    if (a != null) into[Path.GetFileNameWithoutExtension(name)] = a.bytes;
                    if (++n % 32 == 0) yield return null;   // stringdata 218 个 TextAsset 分帧
                }
                log?.Invoke($"{TAG} {Path.GetFileName(path)}: {n} TextAsset");
            }
            finally { ab.Unload(true); }
        }

        /// <summary>列 bundle 内 Texture2D 资产（不加载纹理本体；主线程）。
        /// item = (完整资产路径, 裸名)——LoadAsset 只认完整路径（大小写敏感，裸名解析不到）。</summary>
        static IEnumerator PumpTextures(string path, List<(string assetPath, string name)> texItems,
                                        CgPipelineReport report, Action<string> log)
        {
            yield return null;
            var ab = OpenBundle(path, report);
            if (ab == null) yield break;
            try
            {
                var all = ab.GetAllAssetNames();
                foreach (var n in all)
                {
                    string ext = Path.GetExtension(n).ToLowerInvariant();
                    bool looksTex = ext == ".png" || ext == ".tga" || ext == ".psd" || ext == ".exr"
                                    || ext == ".jpg" || ext == ".dds";
                    if (looksTex) texItems.Add((n, Path.GetFileNameWithoutExtension(n)));
                }
            }
            finally { ab.Unload(true); }
        }

        // ============================================================ S1 P5 页索引

        static IEnumerator StagePages(string dataRoot, Dictionary<string, List<string>> fams,
                               CgPipelineOptions opt, CgPipelineReport report, Action<string> log)
        {
            if (opt.SkipManifestPages) yield break;
            string manPath = Path.Combine(dataRoot, "manifest.json");
            if (!File.Exists(manPath))
            {
                // 原始数据首次导入：manifest.json 骨架（L2a 会把页填进来）
                File.WriteAllText(manPath, new JObject
                {
                    ["generator"] = "TkfmPlayer device pipeline",
                    ["pages"] = new JObject(),
                    ["page_scripts"] = new JObject(),
                    ["audio"] = new JObject(),
                    ["text"] = new JArray(opt.TextLang),   // P3：对白表只落盘一种语言
                }.ToString(Formatting.Indented), new UTF8Encoding(false));
                log($"{TAG} 原始数据首次导入：创建 manifest.json 骨架");
            }

            var pageBundles = new List<string>();
            if (fams.TryGetValue("cg", out var cg)) pageBundles.AddRange(cg);
            if (fams.TryGetValue("scg", out var scg)) pageBundles.AddRange(scg);
            if (pageBundles.Count == 0) yield break;

            // 增量：manifest.pages 已引用的包整包跳过（页键都在包里，重复扫只费装载时间）
            var indexed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var man = JObject.Parse(File.ReadAllText(manPath));
                if (man["pages"] is JObject pages)
                    foreach (var kv in pages)
                    {
                        var bf = (string)kv.Value?["bundle_file"];
                        if (!string.IsNullOrEmpty(bf)) indexed.Add(bf);
                    }
            }
            catch { /* manifest 损坏 = 全量重扫 */ }
            var todo = pageBundles.Where(b => !indexed.Contains(b)).ToList();
            if (todo.Count < pageBundles.Count)
                log($"{TAG} 页索引增量：{todo.Count} 个新包（已索引 {pageBundles.Count - todo.Count} 跳过）");
            if (todo.Count == 0) yield break;

            var idx = CgUpdateIndexer.AddMissingPages(dataRoot, todo, m => log(m));
            report.PagesAdded = idx.Added;
            if (idx.Failed.Count > 0)
                report.Warnings.Add($"页索引失败 {idx.Failed.Count} 个包（第一个: {idx.Failed[0]}）");
            log($"{TAG} 页索引 +{idx.Added}（扫 {idx.Scanned} 包，失败 {idx.Failed.Count}）");
            yield break;
        }

        // ============================================================ S2 P1 savg

        static IEnumerator StageAvgdata(string dataRoot, string bundlesDir, Dictionary<string, List<string>> fams,
                                 CgPipelineOptions opt, CgPipelineReport report, PipelineState state,
                                 Action<string> log, List<SavgScript> scripts)
        {
            var files = fams.TryGetValue("avgdata", out var l) ? l : new List<string>();
            if (files.Count == 0) yield break;

            string crcAll = HashOf(files.Select(f => f + ":" + Crc32File(Path.Combine(bundlesDir, f)).ToString("x8")));
            string scriptsDir = Path.Combine(dataRoot, "scripts");
            /* 【2026-12-04 回忆板块】skipWrite 多了"命名口径"这一条：旧版设备管线写的是不补零的
             * savg10.json，而回忆索引（memories.json）按 5 位字符串引用剧本 → 文件对不上。
             * 只按 avgdata CRC 跳过写盘的话，已导入过的设备根永远补不出 savg00010.json。
             * 所以既有文件里只要有一个不是 5 位补零名，就重写一遍（并清理旧名，见下）。 */
            bool skipWrite = !opt.ForceRedo && crcAll == state.AvgdataCrc &&
                             IsAllPaddedScripts(scriptsDir);

            var collected = new Dictionary<int, byte[]>();      // sid（资产名） → bytes
            foreach (var f in files)
            {
                var ab = OpenBundle(Path.Combine(bundlesDir, f), report);
                if (ab == null) continue;
                try
                {
                    int n = 0;
                    foreach (var name in ab.GetAllAssetNames())
                    {
                        var a = ab.LoadAsset<TextAsset>(name);
                        if (a == null) continue;
                        var m = System.Text.RegularExpressions.Regex.Match(name, @"savg(\d+)");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out var assetSid))
                            collected[assetSid] = a.bytes;
                        if (++n % 64 == 0) yield return null;
                    }
                    log($"{TAG} avgdata {f}: {n} 资产");
                }
                finally { ab.Unload(true); }
            }

            // worker：解析全部 savg（+写盘）。剧本号 = 资产名（字节头部 avgID 有 12 个不一致，
            // 只作诊断；与 PC avg_scripts.json / 播放器剧本号同一身份源）。
            var parsed = new List<SavgScript>();
            var parseDone = new ManualResetEvent(false);
            Exception perr = null;
            int sidNameClash = 0;
            var parseWarnings = new List<string>();     // worker 只收集，主线程再打（不碰 Unity API）
            var th = new Thread(() =>
            {
                try
                {
                    foreach (var kv in collected)
                    {
                        var s = CgSavgParser.Parse(kv.Value, kv.Key, m => parseWarnings.Add($"savg{kv.Key}: {m}"));
                        if (s != null)
                        {
                            if (s.HeaderSid != s.Sid) sidNameClash++;
                            parsed.Add(s);
                        }
                    }
                    parsed.Sort((a, b) => a.Sid.CompareTo(b.Sid));
                    /* 【2026-11-29】avgdata.json 恒重写，不再受 skipWrite(avgdataCrc) 闸门约束。
                     * 与 StageStringdata 同款修正：nameClr（actorNameClrAy）是后来新增的解析字段，
                     * 但它来自「并未变化的 avgdata bundle」—— 只要 bundle CRC 不变，旧版 skipWrite
                     * 就整份跳过、旧 avgdata.json（无 nameClr）原样保留 → 双胞胎/自定义说话人名字色
                     * 落空（安思娜应蓝却显粉）。avgdata.json 只是 2262 条剧本的小索引、重写成本可忽略，
                     * 所以无条件重写；skipWrite 仍只用来跳过「逐剧本 savg*.json」的重写。 */
                    {
                        var dir = Path.Combine(dataRoot, "scripts");
                        Directory.CreateDirectory(dir);
                        if (!skipWrite)
                        {
                            // 旧版命名（savg10.json）先清掉：不删的话每次导入都会因"存在非补零名"
                            // 重写全量，且运行端会同时看到两套同名剧本。
                            int removed = RemoveLegacyScriptNames(dir);
                            if (removed > 0) parseWarnings.Add($"scripts/ 清理旧命名文件 {removed} 个（改为 5 位补零）");
                            foreach (var s in parsed) CgSavgParser.WriteScriptJson(dir, s);
                        }
                        WriteAvgdataJson(dataRoot, parsed);
                    }
                }
                catch (Exception e) { perr = e; }
                finally { parseDone.Set(); }
            }) { IsBackground = true, Name = "tkfm-savg-parse" };
            th.Start();
            while (!parseDone.WaitOne(100)) yield return null;
            if (perr != null) throw new Exception("savg 解析失败: " + perr.Message, perr);
            foreach (var w in parseWarnings) report.Warnings.Add(w);

            scripts.AddRange(parsed);
            report.ScriptsParsed = parsed.Count;
            report.ScriptsWritten = skipWrite ? 0 : parsed.Count;
            state.AvgdataCrc = crcAll;
            log($"{TAG} savg 解析 {parsed.Count} 个（写盘 {report.ScriptsWritten}，头部 avgID≠资产名 {sidNameClash} 个）");
        }

        /// <summary>scripts/ 里是否全是 5 位补零命名（savgNNNNN.json）。任何一个是旧命名
        /// （savg10.json）就返回 false → 本次导入重写全部剧本（见 FileNameOf 注释）。</summary>
        static bool IsAllPaddedScripts(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            var files = Directory.GetFiles(dir, "savg*.json");
            if (files.Length == 0) return false;
            foreach (var f in files)
                if (!IsPaddedScriptName(Path.GetFileNameWithoutExtension(f))) return false;
            return true;
        }

        /// <summary>savgNNNNN（恰好 5 位数字）→ true。</summary>
        static bool IsPaddedScriptName(string stem)
        {
            if (stem == null || stem.Length != 9 || !stem.StartsWith("savg", StringComparison.Ordinal))
                return false;
            for (int i = 4; i < 9; i++) if (stem[i] < '0' || stem[i] > '9') return false;
            return true;
        }

        /// <summary>删掉 scripts/ 下旧命名的 savg*.json（不补零 / 位数不对）。只动本管线的产物。</summary>
        static int RemoveLegacyScriptNames(string dir)
        {
            int n = 0;
            foreach (var f in Directory.GetFiles(dir, "savg*.json"))
            {
                if (IsPaddedScriptName(Path.GetFileNameWithoutExtension(f))) continue;
                try { File.Delete(f); n++; } catch { }
            }
            return n;
        }

        /// <summary>avgdata.json：{ "savg<id>": {initBg, initBgm, actors:[[cid,cloth]], particles:[effID]} }。
        /// PC export_avgdata 同构（键 = 不补零剧本号；布表来自尾部 actorClothAy）。</summary>
        static void WriteAvgdataJson(string dataRoot, List<SavgScript> parsed)
        {
            var root = new JObject();
            foreach (var s in parsed)
            {
                var actors = new JArray();
                for (int i = 0; i < s.Entries.Length; i++)
                    actors.Add(new JArray(s.Entries[i], i < s.ActorCloth.Length ? (int)s.ActorCloth[i] : 0));
                root[SavgScript.AssetIdOf(s.Sid)] = new JObject
                {
                    ["initBg"] = s.InitBg,
                    ["initBgm"] = s.InitBgm,
                    ["actors"] = actors,
                    ["particles"] = new JArray(s.Particles.Select(x => (JToken)x).ToArray()),
                    ["nameClr"] = new JArray(s.ActorNameClr.Select(x => (JToken)x).ToArray()),
                };
            }
            File.WriteAllText(Path.Combine(dataRoot, "avgdata.json"),
                root.ToString(Formatting.Indented) + "\n", new UTF8Encoding(false));
        }

        // ============================================================ S3 stringdata

        static IEnumerator StageStringdata(string dataRoot, string bundlesDir, Dictionary<string, List<string>> fams,
                                    CgPipelineOptions opt, CgPipelineReport report, Action<string> log,
                                    TextTables tables)
        {
            var files = fams.TryGetValue("stringdata", out var l) ? l : new List<string>();
            if (files.Count == 0) { report.Warnings.Add("缺 stringdata：对白/名字/房间标题缺失"); yield break; }
            // 【P3】TextLang 是导入期口径，运行时 CgData.Lang 恒 "sc"——两者错位 = 设备端空对白。
            // 目前没有任何调用方改 TextLang；真要出非 sc 包，必须连 CgData.Lang 一起动。
            if (opt.TextLang != "sc")
                report.Warnings.Add($"TextLang={opt.TextLang} ≠ 运行时默认 sc（CgData.Lang 固定 sc）——" +
                                    "该包导入后设备端对白为空，确认真的要出非 sc 整包并同步改运行时");

            // asset 名 → bytes。OrdinalIgnoreCase：真机 stringdata/maindata 包（Addressables
            // 构建）容器键保真大小写（Assets/.../TextData_sc.bytes），而编辑器 BuildPipeline
            // 自建的包容器键恒小写（assets/.../textdata_sc.bytes，2026-11-22 诊断实证；原位
            // 补丁大小写会连 LoadAsset 一起弄坏）——宽松化让两条来源都取得到表；对真机数据
            // 是纯超集（查找键与真机键同大小写，命中集合不变）。
            var bin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
                yield return PumpTextAssets(Path.Combine(bundlesDir, f), bin, report, log);

            var done = new ManualResetEvent(false);
            Exception werr = null;
            long textEntries = 0;
            int langs = 0;
            // out 参数不能进闭包，worker 先写局部，收尾再拷出
            Dictionary<string, string> textScLocal = null;
            Dictionary<int, string[]> namesScLocal = null, namesJpLocal = null;
            Dictionary<int, string> femdomStrLocal = null;
            Dictionary<int, string> interactScLocal = null, interactJpLocal = null;
            Dictionary<int, string> commonScLocal = null, commonJpLocal = null;
            var th = new Thread(() =>
            {
                try
                {
                    var textDir = Path.Combine(dataRoot, "text");
                    Directory.CreateDirectory(textDir);
                    foreach (var lang in opt.Languages)
                    {
                        // TextData_<lang>：u32 count + {u32 id, u16 len, utf8}*
                        // 【P3 2026-11-17】对白 JSON 只解析+落盘 opt.TextLang 一种（默认 sc；
                        // 14.9 万条/语言是文本段的大头）。其它语言的 TextData_<lang> 资产
                        // 不解析不写盘——换语言 = 换整包重新导入。
                        // sc 的 map 恒解析（tables.TextSc → 图鉴台词数真值，与落盘语言无关）。
                        // 【2026-11-22】落盘恒重写，不做"文件存在即跳过"：增量更新换入新
                        // stringdata（新剧本台词 ID）时，旧版直接跳过写盘，新解析的 TextData
                        // 被丢弃，实机表现为新增剧本"〔未收录文本 175xxx〕"。管线只在导入/更新
                        // 时跑，单语言 ~11.8MB 写盘几秒，正确性优先；pipeline_state 的
                        // avgdataCrc/audioCrcs 只锚剧本/音频名表，本阶段不读 state，
                        // 不存在被旧锚点跳过的路径。
                        bool textLang = lang == opt.TextLang;
                        if ((textLang || lang == "sc") && bin.TryGetValue("TextData_" + lang, out var td))
                        {
                            if (CgPacketTables.TryReadTextData(td, out var map, out var e))
                            {
                                if (lang == "sc") textScLocal = map;
                                if (textLang)
                                {
                                    textEntries += map.Count;   // 报告口径 = 实际落盘的对白条数
                                    var jo = new JObject();
                                    foreach (var kv in map) jo[kv.Key] = kv.Value;
                                    File.WriteAllText(Path.Combine(textDir, lang + ".json"),
                                        jo.ToString(Formatting.None) + "\n", new UTF8Encoding(false));
                                    langs++;
                                }
                            }
                            else report.Warnings.Add($"TextData_{lang} 解析失败: {e}");
                        }
                        // CharacterStr_<lang>：u32 count + 行{u16 charID, 3×(u16 len, utf8)}
                        if (bin.TryGetValue("CharacterStr_" + lang, out var cs))
                        {
                            if (CgPacketTables.TryReadCharacterStr(cs, out var rows, out _))
                            {
                                if (lang == "sc") namesScLocal = rows;
                                if (lang == "jp") namesJpLocal = rows;
                                var names = new JObject();
                                foreach (var kv in rows.OrderBy(x => x.Key))
                                    if (kv.Value.Length > 0 && kv.Value[0].Length > 0)
                                        names[kv.Key.ToString()] = kv.Value[0];
                                File.WriteAllText(Path.Combine(textDir, "charnames_" + lang + ".json"),
                                    names.ToString(Formatting.None) + "\n", new UTF8Encoding(false));
                            }
                            else report.Warnings.Add($"CharacterStr_{lang} 解析失败");
                        }
                        // FemdomStr_<lang>：房间名真值（图鉴标题）
                        if (bin.TryGetValue("FemdomStr_" + lang, out var fs) && lang == "sc")
                        {
                            if (!CgPacketTables.TryReadFemdomStr(fs, out femdomStrLocal, out var e3))
                                report.Warnings.Add("FemdomStr_sc 解析失败: " + e3);
                        }
                        // InteractiveStr_<lang>：触摸台词（2026-11-30 P4b）
                        if (bin.TryGetValue("InteractiveStr_" + lang, out var isr) && (lang == "sc" || lang == "jp"))
                        {
                            if (CgPacketTables.TryReadTextData(isr, out var imap, out var e4))
                            {
                                // TryReadTextData 用 string 键（TextData 语义）；触摸表按 int 查，转一次
                                var conv = new Dictionary<int, string>(imap.Count);
                                foreach (var ikv in imap)
                                    if (int.TryParse(ikv.Key, out int ik)) conv[ik] = ikv.Value;
                                if (lang == "sc") interactScLocal = conv;
                                else interactJpLocal = conv;
                            }
                            else report.Warnings.Add("InteractiveStr_" + lang + " 解析失败: " + e4);
                        }
                        // CommonStr_<lang>：语音页标签（只取 10601..10622 + 10410）
                        if (bin.TryGetValue("CommonStr_" + lang, out var csr) && (lang == "sc" || lang == "jp"))
                        {
                            if (CgPacketTables.TryReadCommonStr(csr, out var cmap, out var e5))
                            {
                                if (lang == "sc") commonScLocal = cmap;
                                else commonJpLocal = cmap;
                            }
                            else report.Warnings.Add("CommonStr_" + lang + " 解析失败: " + e5);
                        }
                    }
                }
                catch (Exception e) { werr = e; }
                finally { done.Set(); }
            }) { IsBackground = true, Name = "tkfm-textdata" };
            th.Start();
            while (!done.WaitOne(100)) yield return null;
            if (werr != null) throw new Exception("文本表解析失败: " + werr.Message, werr);

            tables.TextSc = textScLocal;
            tables.NamesSc = namesScLocal;
            tables.NamesJp = namesJpLocal;
            tables.FemdomStr = femdomStrLocal;
            tables.InteractStrSc = interactScLocal;
            tables.InteractStrJp = interactJpLocal;
            tables.CommonStrSc = commonScLocal;
            tables.CommonStrJp = commonJpLocal;
            report.TextEntries = textEntries;
            report.LanguagesWritten = langs;
            var skipped = opt.Languages.Where(l => l != opt.TextLang && bin.ContainsKey("TextData_" + l)).ToList();
            log($"{TAG} 文本表 {textEntries} 条 / {langs} 语言（P3 只落盘 {opt.TextLang}，跳过 {string.Join("/", skipped)}）" +
                $" · 名字表 sc={(namesScLocal?.Count ?? 0)} jp={(namesJpLocal?.Count ?? 0)} · 房间名 {(femdomStrLocal?.Count ?? 0)}");
        }

        // ============================================================ S4 maindata

        static IEnumerator StageMaindata(string dataRoot, string bundlesDir, Dictionary<string, List<string>> fams,
                                  CgPipelineOptions opt, CgPipelineReport report, Action<string> log,
                                  MainTables tables)
        {
            var files = fams.TryGetValue("maindata", out var l) ? l : new List<string>();
            if (files.Count == 0) { report.Warnings.Add("缺 maindata：图鉴槽位表缺失"); yield break; }

            // 同 StageStringdata：OrdinalIgnoreCase（编辑器 BuildPipeline 自建包容器键恒小写）
            var bin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
                yield return PumpTextAssets(Path.Combine(bundlesDir, f), bin, report, log);

            if (bin.TryGetValue("Character_C", out var cc))
            {
                if (!CgPacketTables.TryReadCharacterC(cc, out var charRows, out var e))
                    report.Warnings.Add("Character_C 解析失败: " + e);
                else tables.CharRows = charRows;
            }
            else report.Warnings.Add("maindata 里没有 Character_C（图鉴稀有度/属性缺失）");

            if (bin.TryGetValue("Femdom_C", out var fc2))
            {
                if (!CgPacketTables.TryReadFemdomC(fc2, out var femdom, out var e))
                    report.Warnings.Add("Femdom_C 解析失败: " + e);
                else tables.Femdom = femdom;
            }
            else report.Warnings.Add("maindata 里没有 Femdom_C（图鉴槽位退化）");

            if (bin.TryGetValue("Interactive", out var itd))
            {
                if (!CgPacketTables.TryReadInteractive(itd, out var interact, out var e))
                    report.Warnings.Add("Interactive 解析失败: " + e);
                else tables.Interact = interact;
            }
            else report.Warnings.Add("maindata 里没有 Interactive（触摸/语音页数据缺失）");
            log($"{TAG} Character_C={tables.CharRows?.Count ?? 0} 行 · Femdom_C={tables.Femdom?.RoomIds.Count ?? 0} 角色"
                + $" · Interactive={tables.Interact?.Chars.Count ?? 0} 角色");
        }

        // ============================================================ S5 图像导出计划

        sealed class ImagePlan
        {
            public sealed class TexRef
            {
                public string Bundle;      // 文件名（bundles/ 下）
                public string AssetPath;   // bundle 内完整资产路径（LoadAsset 用）
                public string Name;        // 裸名（落盘命名 / 图鉴 preview 字段用）
            }

            /// <summary>charID → 贴图（_2_0 优先、回退 _0_0）。</summary>
            public readonly Dictionary<int, TexRef> PortraitPick = new Dictionary<int, TexRef>();
            public readonly List<int> PortraitIds = new List<int>();
            /// <summary>(charID, slot) → 贴图（非 _m 优先）。</summary>
            public readonly Dictionary<(int, int), TexRef> Native = new Dictionary<(int, int), TexRef>();
            /// <summary>avgbg 裸名（bgNNNN）→ 所在包/资产路径。</summary>
            public readonly Dictionary<string, TexRef> Avgbg = new Dictionary<string, TexRef>();
        }

        static IEnumerator ScanImageNames(string bundlesDir, Dictionary<string, List<string>> fams,
                                   ImagePlan plan, CgPipelineReport report, Action<string> log)
        {
            foreach (var f in fams.TryGetValue("charpics", out var cp) ? cp : new List<string>())
            {
                var items = new List<(string, string)>();
                yield return PumpTextures(Path.Combine(bundlesDir, f), items, report, log);
                foreach (var (assetPath, name) in items)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(name, @"^cs(\d+)_(\d)_(\d)$");
                    if (!m.Success) continue;
                    int cid = int.Parse(m.Groups[1].Value);
                    if (CgGalleryBuilder.ExcludeCharIds.Contains(cid)) continue;
                    // _2_0 权威（恒覆盖）；_0_0 只补空位（AGENTS.md §9 缩略图变体轴）
                    if (m.Groups[2].Value == "2" && m.Groups[3].Value == "0")
                        plan.PortraitPick[cid] = new ImagePlan.TexRef { Bundle = f, AssetPath = assetPath, Name = name };
                    else if (m.Groups[2].Value == "0" && m.Groups[3].Value == "0" && !plan.PortraitPick.ContainsKey(cid))
                        plan.PortraitPick[cid] = new ImagePlan.TexRef { Bundle = f, AssetPath = assetPath, Name = name };
                }
            }
            plan.PortraitIds.AddRange(plan.PortraitPick.Keys.OrderBy(x => x));

            foreach (var f in fams.TryGetValue("cgpack", out var gp) ? gp : new List<string>())
            {
                var items = new List<(string, string)>();
                yield return PumpTextures(Path.Combine(bundlesDir, f), items, report, log);
                foreach (var (assetPath, name) in items)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(name, @"^cgs(\d+)_([123])(_m)?$");
                    if (!m.Success) continue;
                    var key = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                    bool mosaic = m.Groups[3].Success;
                    if (plan.Native.TryGetValue(key, out var cur) && !cur.Name.EndsWith("_m", StringComparison.Ordinal))
                        continue;                                  // 已有非 _m：保留
                    plan.Native[key] = new ImagePlan.TexRef { Bundle = f, AssetPath = assetPath, Name = name };
                }
            }

            foreach (var f in fams.TryGetValue("avgbg", out var ab2) ? ab2 : new List<string>())
            {
                var items = new List<(string, string)>();
                yield return PumpTextures(Path.Combine(bundlesDir, f), items, report, log);
                foreach (var (assetPath, name) in items)
                    if (name.StartsWith("bg", StringComparison.Ordinal))
                        plan.Avgbg[name] = new ImagePlan.TexRef { Bundle = f, AssetPath = assetPath, Name = name };
            }
            log($"{TAG} 图像计划：缩略图 {plan.PortraitIds.Count} · 原生预览 {plan.Native.Count} · avgbg {plan.Avgbg.Count}");
        }

        // ============================================================ S5b cb spine 分类扫描
        /* 2026-11-26 角色鉴赏分类页：310 个 cb bundle 的四分类。
         * PC 侧由 work/tools/scan_cb_spines.py（UnityPy 扫 GameObject 名）产出索引；
         * 设备端等价物 = AssetBundle.LoadFromFile + 逐个 prefab LoadAsset 看**直接子节点**：
         *   单人/敌人/换装 prefab 子节点 = [Pose, model, Touch]（单个 model）
         *   双人合并 prefab 子节点      = [model_<左>, model_<右>, Pose, Touch]（≥2 个 model_<数字>）
         * 这是设备端唯一可靠的「双人」静态信号 —— Interactive 表的 twinsID 需要解析
         * 服务器二进制（2026-11-26 实测布局与 dump.cs 的 12B/22B 结构对不上，已放弃）；
         * skeleton 名（10034_0.skel）也不可用（12017/12020 的 skel 名就是组合号本身，
         * 且普通 bundle 会打包额外 skeleton，如 cb10100 内含 cb10947..10950）。
         * 代价：每次导入对 cb 家族逐包 LoadAsset(prefab) 一次；cb 家族 = 本地 287 包。
         *
         * 【2026-12-01 实机「更新后角色变少」修复】三重加固：
         *  ① 打开策略：不再假设"前缀恰好 1 字节"。先在前 64 字节里找 UnityFS 定偏移，
         *     再 LoadFromFile(path,0,offset)，失败回退 LoadFromMemory（同样按探测到的偏移裁）。
         *  ② 打不开 → 让一帧后重试一次（RunPipeline 已在管线前释放常驻 bundle，见
         *     CgStage.ReleaseSharedBundlesForImport；重试兜住"同内容仍被别处持有"的时序）。
         *  ③ 仍失败 → 读 dataRoot/cb_spine_index.json 的上次成功索引，文件名一致就沿用旧条目
         *     （prefabs/models），**绝不让 spines[] 缩水**；没有旧条目才记 warning。
         *     索引每次扫描后落盘，所以"上次成功"是滚动可用的。
         * 失败日志带文件大小 + 头 16 字节 + 修改时间，下次实机可直接定位是文件坏还是运行时冲突。 */

        const string SpineIndexFile = "cb_spine_index.json";

        static IEnumerator ScanCbSpines(string dataRoot, string bundlesDir, Dictionary<string, List<string>> fams,
                                       CgGalleryBuilder.SpineIndex outIdx, CgPipelineReport report,
                                       Action<string> log)
        {
            var files = fams.TryGetValue("cb", out var l) ? l : new List<string>();
            if (files.Count == 0) { report.Warnings.Add("缺 cb 家族：分类页只有单人类"); yield break; }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            var prev = LoadSpineIndex(dataRoot);

            var reBundle = new System.Text.RegularExpressions.Regex(@"^cb(\d+)_assets_all_.*\.bundle$");
            int scanned = 0, twins = 0, failed = 0, carried = 0;
            var failedNames = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                var fn = files[i];
                var m = reBundle.Match(fn);
                if (!m.Success) continue;
                int cb = int.Parse(m.Groups[1].Value);
                string path = Path.Combine(bundlesDir, fn);

                AssetBundle ab = OpenBundleForScan(path);
                if (ab == null)
                {
                    // ② 重试：让一帧（导入流程里 bundle 刚被释放，Unity 释放句柄是异步的）
                    yield return null;
                    ab = OpenBundleForScan(path);
                }

                if (ab == null)
                {
                    failed++;
                    failedNames.Add(fn);
                    // ③ 旧索引兜底
                    if (prev != null && prev.TryGetValue(cb, out var e) && e.Bundle == fn)
                    {
                        outIdx.Bundle[cb] = fn;
                        outIdx.Prefabs[cb] = e.Prefabs ?? new List<string>();
                        outIdx.TwinsMembers[cb] = e.Models ?? new List<int>();
                        carried++;
                    }
                    else
                    {
                        report.Warnings.Add($"cb 扫描打不开 {fn}（{DescribeFile(path)}；无旧索引可兜底 → 该角色缺席分类页）");
                    }
                    continue;
                }

                try
                {
                    outIdx.Bundle[cb] = fn;
                    var prefabs = new List<string>();
                    var members = new List<int>();
                    foreach (var an in ab.GetAllAssetNames())
                    {
                        var bare = Path.GetFileNameWithoutExtension(an);
                        if (!bare.StartsWith("cb", StringComparison.OrdinalIgnoreCase)) continue;
                        var pm = System.Text.RegularExpressions.Regex.Match(bare, @"^cb(\d+)_(\d+)$");
                        if (!pm.Success) continue;
                        prefabs.Add(bare);
                        // 只认本 bundle 的第一个 prefab（各 cloth 变体子节点结构相同）
                        if (members.Count > 0 && prefabs.Count > 1) continue;
                        var go = ab.LoadAsset<GameObject>(an);
                        if (go == null) continue;
                        foreach (Transform t in go.transform)
                        {
                            var tm = System.Text.RegularExpressions.Regex.Match(t.name, @"^model_(\d+)$");
                            if (tm.Success) members.Add(int.Parse(tm.Groups[1].Value));
                        }
                    }
                    prefabs.Sort(StringComparer.OrdinalIgnoreCase);
                    outIdx.Prefabs[cb] = prefabs;
                    outIdx.TwinsMembers[cb] = members;
                    scanned++;
                    if (members.Count >= 2) twins++;
                }
                catch (Exception e)
                {
                    // 打开了但读 prefab 失败：同样走旧索引兜底，不算"缺席"
                    report.Warnings.Add($"cb 扫描 prefab 失败 {fn}: {e.Message}");
                    if (prev != null && prev.TryGetValue(cb, out var e2) && e2.Bundle == fn)
                    {
                        outIdx.Bundle[cb] = fn;
                        outIdx.Prefabs[cb] = e2.Prefabs ?? new List<string>();
                        outIdx.TwinsMembers[cb] = e2.Models ?? new List<int>();
                        carried++;
                    }
                }
                finally
                {
                    if (ab != null) { try { ab.Unload(true); } catch { } }
                }
                if ((i & 15) == 15)
                {
                    log?.Invoke($"{TAG} cb spine 扫描 {i + 1}/{files.Count}");
                    yield return null;
                }
            }

            if (failed > 0)
            {
                report.Warnings.Add($"cb 扫描失败 {failed} 个（旧索引兜底 {carried} 个"
                    + (failed > carried ? $"，仍缺 {failed - carried} 个" : "") + "）");
                log?.Invoke($"{TAG} cb 扫描失败 {failed} 个：{string.Join(", ", failedNames.Take(8))}"
                    + (failedNames.Count > 8 ? " …" : ""));
            }
            SaveSpineIndex(dataRoot, outIdx);
            log?.Invoke($"{TAG} cb spine 扫描完成：{scanned} 包（双人合并 {twins}）· 旧索引兜底 {carried} · 失败 {failed}");
        }

        /// <summary>打开 cb bundle 供扫描：先按探测到的 UnityFS 偏移 LoadFromFile，再回退整包内存。</summary>
        static AssetBundle OpenBundleForScan(string path)
        {
            try
            {
                int off = ProbeBundleOffset(path);
                if (off < 0) return null;          // 前 64 字节里没有 UnityFS：不是 bundle（或已损坏）
                AssetBundle ab = null;
                try { ab = off > 0 ? AssetBundle.LoadFromFile(path, 0, (ulong)off) : AssetBundle.LoadFromFile(path); }
                catch { /* 落到内存路径 */ }
                if (ab != null) return ab;
                var raw = File.ReadAllBytes(path);
                if (off > 0)
                {
                    var body = new byte[raw.Length - off];
                    Buffer.BlockCopy(raw, off, body, 0, body.Length);
                    raw = body;
                }
                return AssetBundle.LoadFromMemory(raw);
            }
            catch { return null; }
        }

        /// <summary>前 64 字节里 "UnityFS" 的位置（0 = 无前缀，1..16 = 前缀长度）；-1 = 不是 UnityFS 包。</summary>
        static int ProbeBundleOffset(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var head = new byte[64];
                    int got = fs.Read(head, 0, head.Length);
                    for (int i = 0; i + 7 <= got; i++)
                    {
                        if (head[i] != 'U' || head[i + 1] != 'n' || head[i + 2] != 'i') continue;
                        if (System.Text.Encoding.ASCII.GetString(head, i, 7) == "UnityFS") return i;
                    }
                }
            }
            catch { }
            return -1;
        }

        static string DescribeFile(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                using (var fs = File.OpenRead(path))
                {
                    var head = new byte[16];
                    int got = fs.Read(head, 0, head.Length);
                    var sb = new StringBuilder();
                    for (int i = 0; i < got; i++) sb.Append(head[i].ToString("x2"));
                    return $"{fi.Length} B, head={sb}, mtime={fi.LastWriteTime:yyyy-MM-dd HH:mm}";
                }
            }
            catch (Exception e) { return "读取失败: " + e.Message; }
        }

        // ---- 上次成功索引（打不开的包据此兜底，保证分类页条目数单调不减）
        sealed class SpineIndexEntry
        {
            public string Bundle;
            public List<string> Prefabs;
            public List<int> Models;
        }

        static Dictionary<int, SpineIndexEntry> LoadSpineIndex(string dataRoot)
        {
            var map = new Dictionary<int, SpineIndexEntry>();
            try
            {
                string p = Path.Combine(dataRoot, SpineIndexFile);
                if (File.Exists(p))
                {
                    var jo = JObject.Parse(File.ReadAllText(p));
                    if (jo["bundles"] is JObject items)
                        foreach (var prop in items.Properties())
                        {
                            if (!int.TryParse(prop.Name, out int cb)) continue;
                            var v = prop.Value as JObject;
                            if (v == null) continue;
                            map[cb] = new SpineIndexEntry
                            {
                                Bundle = (string)v["bundle"],
                                Prefabs = (v["prefabs"] as JArray)?.Select(x => (string)x).Where(x => x != null).ToList(),
                                Models = (v["models"] as JArray)?.Select(x => (int)x).ToList(),
                            };
                        }
                }
            }
            catch { /* 坏索引 = 走 gallery.json 兜底 */ }

            // 【2026-12-01】索引文件缺失（本次修复前建的旧数据根）时，用现有 gallery.json 的
            // spines[] 当兜底源 —— 它同样带 cb/bundle/prefabs/twinsMembers。这样即便某些包
            // 仍然打不开，也不会在重建时把上次已经成功的 291/207 再往下砍。
            if (map.Count == 0)
            {
                try
                {
                    string gp = Path.Combine(dataRoot, "gallery.json");
                    if (File.Exists(gp))
                    {
                        var g = JObject.Parse(File.ReadAllText(gp));
                        if (g["spines"] is JArray arr)
                            foreach (var it in arr)
                            {
                                int cb = (int?)it["cb"] ?? 0;
                                if (cb <= 0) continue;
                                map[cb] = new SpineIndexEntry
                                {
                                    Bundle = (string)it["bundle"],
                                    Prefabs = (it["prefabs"] as JArray)?.Select(x => (string)x).Where(x => x != null).ToList(),
                                    Models = (it["twinsMembers"] as JArray)?.Select(x => (int)x).ToList(),
                                };
                            }
                    }
                }
                catch { }
            }
            return map;
        }

        static void SaveSpineIndex(string dataRoot, CgGalleryBuilder.SpineIndex idx)
        {
            try
            {
                var bundles = new JObject();
                foreach (var kv in idx.Bundle)
                {
                    bundles[kv.Key.ToString()] = new JObject
                    {
                        ["bundle"] = kv.Value,
                        ["prefabs"] = new JArray((idx.Prefabs.TryGetValue(kv.Key, out var pf) ? pf : new List<string>()).ToArray<object>()),
                        ["models"] = new JArray((idx.TwinsMembers.TryGetValue(kv.Key, out var mm) ? mm : new List<int>()).Select(x => (object)x).ToArray()),
                    };
                }
                var jo = new JObject { ["version"] = 1, ["bundles"] = bundles };
                File.WriteAllText(Path.Combine(dataRoot, SpineIndexFile), jo.ToString(Formatting.Indented), new UTF8Encoding(false));
            }
            catch { /* 写索引失败不影响本次运行；只是下次少了兜底 */ }
        }

        // ============================================================ S6 P2/P4 gallery（worker 内运行）

        static (CgGalleryBuilder.PageScriptMap op16, int chars, int slots, string logLine, List<string> warns) BuildGallery(
            string dataRoot, List<SavgScript> scripts,
            Dictionary<int, CgCharRow> charRows, Dictionary<int, string[]> namesSc, Dictionary<int, string[]> namesJp,
            CgPacketTables.FemdomTable femdom, Dictionary<int, string> femdomStr,
            Dictionary<string, string> textSc, HashSet<string> pageKeys, ImagePlan plan,
            CgGalleryBuilder.SpineIndex spineIdx)
        {
            // worker 线程：只做纯数据/文件 IO，绝不碰 UnityEngine / 主线程回调（见调用处注释）
            var op16 = CgGalleryBuilder.ScanOp16(scripts);
            // 已存在磁盘的立绘（分类页缩略图别名兜底按"真有的图"算，与 PC build_spines 同口径）
            var diskPortraits = PortraitIdsOnDisk(dataRoot);
            // 旧 gallery.json 的条目数（缩水护栏用；在覆盖前读）
            int oldChars = 0, oldSpines = 0;
            try
            {
                string oldPath = Path.Combine(dataRoot, "gallery.json");
                if (File.Exists(oldPath))
                {
                    var old = JObject.Parse(File.ReadAllText(oldPath));
                    oldChars = (int?)old["stats"]?["chars"] ?? (old["chars"] as JArray)?.Count ?? 0;
                    oldSpines = (int?)old["stats"]?["spines"] ?? (old["spines"] as JArray)?.Count ?? 0;
                }
            }
            catch { /* 旧文件坏了 = 不算基线 */ }

            var (json, chars, slots) = CgGalleryBuilder.Build(
                charRows, namesSc, namesJp, femdom, femdomStr, textSc ?? new Dictionary<string, string>(),
                scripts, op16, pageKeys, plan.PortraitIds,
                plan.Native.ToDictionary(kv => kv.Key, kv => kv.Value.Name), null,
                spineIdx, diskPortraits);
            File.WriteAllText(Path.Combine(dataRoot, "gallery.json"), json, new UTF8Encoding(false));
            int spineCount = spineIdx?.Bundle.Count ?? 0;

            // 【2026-12-01 缩水护栏】重建出来的条目只应该"增"（新角色/新剧本）。少了一定是上游
            // 丢了东西（bundle 打不开、表解析失败、更新包比本地旧…）—— 写进报告，别再静默覆盖。
            var warns = new List<string>();
            string shrink = "";
            if (oldSpines > 0 && spineCount < oldSpines)
            {
                shrink += $" · ⚠ spine {oldSpines}→{spineCount}（−{oldSpines - spineCount}）";
                warns.Add($"gallery spine 缩水：{oldSpines}→{spineCount}（检查 cb 扫描失败/更新包版本）");
            }
            if (oldChars > 0 && chars < oldChars)
            {
                shrink += $" · ⚠ chars {oldChars}→{chars}（−{oldChars - chars}）";
                warns.Add($"gallery 角色缩水：{oldChars}→{chars}（检查 Character_C/maindata 版本）");
            }
            return (op16, chars, slots,
                $"{TAG} gallery.json {chars} 角色 / {slots} CG / {spineCount} spine 分类（native 计划 {plan.Native.Count}）{shrink}",
                warns);
        }

        /// <summary>gallery/chars/ 下已落盘的立绘 id（worker 线程只做 File IO，安全）。</summary>
        static HashSet<int> PortraitIdsOnDisk(string dataRoot)
        {
            var set = new HashSet<int>();
            try
            {
                string dir = Path.Combine(dataRoot, "gallery", "chars");
                if (!Directory.Exists(dir)) return set;
                foreach (var f in Directory.EnumerateFiles(dir, "*.png"))
                    if (int.TryParse(Path.GetFileNameWithoutExtension(f), out int id)) set.Add(id);
            }
            catch { /* 目录不可读 = 空集，缩略图走别名兜底 */ }
            return set;
        }

        static HashSet<string> ReadPageKeys(string dataRoot)
        {
            var set = new HashSet<string>();
            try
            {
                string p = Path.Combine(dataRoot, "manifest.json");
                if (!File.Exists(p)) return set;
                var man = JObject.Parse(File.ReadAllText(p));
                if (man["pages"] is JObject pages)
                    foreach (var kv in pages) set.Add(kv.Key);
            }
            catch { }
            return set;
        }

        // ============================================================ S7 P6 音频名表

        static IEnumerator StageAudio(string dataRoot, string bundlesDir, Dictionary<string, List<string>> fams,
                               CgPipelineOptions opt, CgPipelineReport report, PipelineState state,
                               Action<string> log)
        {
            var sound = fams.TryGetValue("sound", out var a) ? a : new List<string>();
            var bgm = fams.TryGetValue("bgm", out var b) ? b : new List<string>();
            if (sound.Count == 0 && bgm.Count == 0)
            {
                report.Warnings.Add("缺 sound/bgm：静音（音频名表未生成）");
                yield break;
            }
            // 【P4①】整段墙钟（含 CRC + 枚举 + 写 manifest）→ report.audio_ms；
            // CRC 单独计时（839 包 2.45 GiB 的哈希本身也是成本）。先量后改：先看音频段在全量
            // 导入里的真实占比，再决定是否上 P4③"只解目录"。
            var stageSw = System.Diagnostics.Stopwatch.StartNew();
            var crcSw = System.Diagnostics.Stopwatch.StartNew();
            string crcAll = HashOf(sound.Concat(bgm)
                .Select(f => f + ":" + Crc32File(Path.Combine(bundlesDir, f)).ToString("x8")));
            crcSw.Stop();
            report.AudioCrcMs = crcSw.Elapsed.TotalMilliseconds;
            if (!opt.ForceRedo && crcAll == state.AudioCrcs)
            {
                // 幂等跳过：报告口径仍按现有 manifest 名表填（结果页要显示音频名数）
                if (((JObject)JObject.Parse(File.ReadAllText(Path.Combine(dataRoot, "manifest.json")))["audio"]) is JObject ex)
                {
                    report.AudioEntries = ex.Properties().Count(p2 => !CgData.AudioKeyOf(p2.Name).StartsWith("bgm", StringComparison.Ordinal));
                    report.BgmEntries = ex.Properties().Count() - report.AudioEntries;
                }
                report.AudioMs = stageSw.Elapsed.TotalMilliseconds;
                log($"{TAG} 音频名表无变化（{report.AudioEntries + report.BgmEntries} 条），跳过（CRC {crcSw.Elapsed.TotalMilliseconds:F0}ms）");
                yield break;
            }

            // 现有 manifest.audio：PC 导出的文件路径条目优先保留
            string manPath = Path.Combine(dataRoot, "manifest.json");
            JObject man = File.Exists(manPath) ? JObject.Parse(File.ReadAllText(manPath)) : new JObject();
            var audio = man["audio"] as JObject ?? new JObject();
            var existingKeys = new HashSet<string>(audio.Properties().Select(p2 => CgData.AudioKeyOf(p2.Name)));

            var entries = new List<(string bundle, string asset)>();
            var bundles = sound.Concat(bgm).ToList();
            double bundleMs = 0, bundleMaxMs = 0; string slowest = "";
            for (int i = 0; i < bundles.Count; i++)
            {
                // 【P4②】LoadFromStream 免整文件读入（失败逐包回退 LoadFromMemory），见方法注释
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var names = OpenBundleAssetNames(Path.Combine(bundlesDir, bundles[i]), report);
                sw.Stop();
                if (names == null) continue;
                bundleMs += sw.Elapsed.TotalMilliseconds;
                if (sw.Elapsed.TotalMilliseconds > bundleMaxMs)
                {
                    bundleMaxMs = sw.Elapsed.TotalMilliseconds;
                    slowest = bundles[i];
                }
                foreach (var n in names)
                {
                    string asset = Path.GetFileNameWithoutExtension(n);
                    if (asset.Length == 0 || existingKeys.Contains(asset)) continue;
                    entries.Add((bundles[i], asset));
                }
                if ((i & 15) == 15) { log($"{TAG} 音频名表 {i + 1}/{bundles.Count}"); yield return null; }
            }

            // rel 契约："<bundleFile>/<assetName>"（CgData.AudioKeyOf → 资产名；
            // CgAudioSys 以 "含 .bundle/" 判别走 bundle 加载分支；时长 0 = 装载后取 AudioClip.length）
            foreach (var (bundle, asset) in entries)
                audio[bundle + "/" + asset] = 0f;
            man["audio"] = audio;
            report.AudioEntries = entries.Count(e => !e.asset.StartsWith("bgm", StringComparison.Ordinal));
            report.BgmEntries = entries.Count - report.AudioEntries;
            state.AudioCrcs = crcAll;
            report.AudioBundleMaxMs = bundleMaxMs;
            report.AudioSlowest = slowest.Length > 0 ? $"{slowest} {bundleMaxMs:F0}ms" : "";
            report.AudioMs = stageSw.Elapsed.TotalMilliseconds;
            log($"{TAG} 音频名表 +{entries.Count}（bundle 名表，时长装载后取；整段 {stageSw.Elapsed.TotalMilliseconds:F0}ms，其中 CRC {crcSw.Elapsed.TotalMilliseconds:F0}、逐包枚举 {bundleMs:F0}，其余为让帧/写盘；回退 {report.AudioStreamFallbacks} 包）");
            File.WriteAllText(manPath, man.ToString(Formatting.Indented), new UTF8Encoding(false));
        }

        // ============================================================ S6b P4b 触摸/语音数据（2026-11-30）
        /// <summary>
        /// maindata/Interactive + stringdata/InteractiveStr_{sc,jp} + CommonStr_{sc,jp}
        /// → dataRoot/touch.json（结构 = PC work/tools/build_touch.py 产物，逐字段同构）。
        /// 【2026-12-03 #7/#8】本阶段已移到 StageAudio 之后：voicePage.ok/pack 与 voiceExtra
        /// 都按 manifest.audio 里实际存在的 se&lt;voiceID&gt;_jp 键生成；gallery.spines 里没有
        /// Interactive 行的角色（敌人/换装/双人/未归类）也补空 pools 条目，语音页可开、
        /// 触摸仍由播放器 PlayBaseHit 兜底。
        /// </summary>
        static IEnumerator StageTouchJson(string dataRoot, CgPacketTables.InteractTable interact,
                                          TextTables text, CgPipelineReport report, Action<string> log)
        {
            yield return null;
            if (interact == null) { report.Warnings.Add("touch.json 跳过：Interactive 缺失"); yield break; }
            var root = new JObject
            {
                ["version"] = 1,
                ["source"] = "maindata/Interactive + InteractiveStr_{jp,sc} + CommonStr_{jp,sc}",
                ["recordSize"] = 22,
            };
            var labels = new JObject();
            var labelsJp = new JObject();
            for (int i = 0; i < 22; i++)
            {
                int tid = 10601 + i;
                string sc = text.CommonStrSc != null && text.CommonStrSc.TryGetValue(tid, out var a) ? a
                    : (text.CommonStrJp != null && text.CommonStrJp.TryGetValue(tid, out var b) ? b : "");
                string jp = text.CommonStrJp != null && text.CommonStrJp.TryGetValue(tid, out var c) ? c : "";
                labels[tid.ToString()] = sc;
                labelsJp[tid.ToString()] = jp;
            }
            root["labels"] = labels;
            root["labelsJp"] = labelsJp;
            root["kizunaHint"] = text.CommonStrSc != null && text.CommonStrSc.TryGetValue(10410, out var kh) ? kh : "羁绊等级{0}时开放";
            var titles = new JArray();
            foreach (var id in interact.TitleCharIds) titles.Add(id);
            root["titleVoiceChars"] = titles;

            /* 【2026-12-03 #7/#8】真实可播音频集合：StageTouchJson 已移到 StageAudio 之后，
             * manifest.audio 的键经 AudioKeyOf 归一为 se<voiceID>_jp（bundle 名表或 PC mp3 条目）。
             * voicePage.ok/pack 与 voiceExtra 都从这里算，播放器再按 ResolveVoice 裁决。 */
            var voiceKeys = new HashSet<string>(StringComparer.Ordinal);
            string manPath = Path.Combine(dataRoot, "manifest.json");
            if (File.Exists(manPath))
            {
                var man = JObject.Parse(File.ReadAllText(manPath));
                if (man["audio"] is JObject au)
                    foreach (var p in au.Properties())
                    {
                        string k = CgData.AudioKeyOf(p.Name);
                        if (k.StartsWith("se", StringComparison.Ordinal) && k.EndsWith("_jp", StringComparison.Ordinal))
                            voiceKeys.Add(k);
                    }
            }
            bool HasVoice(int cid, int n) => voiceKeys.Contains("se" + (cid * 100 + n) + "_jp");
            JArray BuildVoicePage(int cid)
            {
                var a = new JArray();
                for (int n = 1; n <= 22; n++)
                {
                    bool has = HasVoice(cid, n);
                    a.Add(new JObject { ["n"] = n, ["id"] = cid * 100 + n, ["ok"] = has, ["pack"] = has });
                }
                return a;
            }
            JArray BuildVoiceExtra(int cid)
            {
                var a = new JArray();
                for (int n = 23; n <= 99; n++)
                {
                    if (!HasVoice(cid, n)) continue;
                    a.Add(new JObject { ["n"] = n, ["id"] = cid * 100 + n, ["ok"] = true, ["pack"] = true });
                }
                return a;
            }

            var charsJo = new JObject();
            foreach (var kv in interact.Chars)
            {
                int cid = kv.Key;
                var pools = new JObject();
                int unreachable = 0;
                /* 【2026-12-03 双人逆向】不再丢弃 touchID 3..97：Interactive 表本来就是按
                 * prefab 分区逐行编写的（265 角色的每一行 touchID ⊆ prefab Touch_NN ∪
                 * {98,99,100}，PC 侧已用 touch_zones.json 全量核对过）。旧版硬编码
                 * 0/1/2/98/99/100 把 12020（0..23 三变体×8 穴）、12017（0..7）、
                 * 12014（0..6）以及 10133/10203 等 23 个多分区角色的真实池全丢了，
                 * 运行时只能靠 zone>=3 回退 pool 0。现在与 PC build_touch.py 同口径：
                 * 全部保留，可达性交给 prefab 的碰撞体（点不到的分区自然没有入口）。
                 * unreachable 字段保留（恒 0），消费方兼容旧结构。 */
                // grp 连续合并（与 PC build_touch 同口径）
                var ordered = kv.Value;
                var byTouch = new SortedDictionary<int, List<JObject>>();
                JObject cur = null; int curGrp = int.MinValue;
                foreach (var r in ordered)
                {
                    if (!byTouch.TryGetValue(r.TouchID, out var list)) byTouch[r.TouchID] = list = new List<JObject>();
                    if (cur == null || r.Grp != curGrp || list.Count == 0 || !ReferenceEquals(list[list.Count - 1], cur))
                    {
                        cur = new JObject { ["grp"] = r.Grp, ["lines"] = new JArray() };
                        list.Add(cur);
                        curGrp = r.Grp;
                    }
                    string tsc = r.TalkID > 0 && text.InteractStrSc != null && text.InteractStrSc.TryGetValue(r.TalkID, out var s1) ? s1 : null;
                    string tjp = r.TalkID > 0 && text.InteractStrJp != null && text.InteractStrJp.TryGetValue(r.TalkID, out var s2) ? s2 : null;
                    ((JArray)cur["lines"]).Add(new JObject
                    {
                        ["text"] = tsc,
                        ["textJp"] = tjp,
                        ["voice"] = r.Voice > 0 ? r.Voice : 0,
                        ["ani"] = r.Ani,
                        ["idle"] = r.Idle,
                        ["emo"] = r.Emo,
                        ["brk"] = r.IsBreakCloth,
                        // 【2026-12-01】双人路由真值（与 PC build_touch.py 逐字段同构）：
                        // GTwinsSpineCharObj.PlayAni/ChangeEmo 的第一参 npcID 决定动作/表情
                        // 落主骨还是副骨；talker 决定气泡挂谁的说话者名。
                        ["actor"] = r.Actor,
                        ["talker"] = r.Talker,
                    });
                }
                foreach (var pv in byTouch)
                {
                    var arr = new JArray();
                    foreach (var g in pv.Value) arr.Add(g);
                    pools[pv.Key.ToString()] = arr;
                }
                charsJo[cid.ToString()] = new JObject
                {
                    ["twins"] = interact.TwinsBase.TryGetValue(cid, out var tw) ? tw : 0,
                    ["pools"] = pools,
                    ["voicePage"] = BuildVoicePage(cid),
                    ["voiceExtra"] = BuildVoiceExtra(cid),
                    ["unreachable"] = unreachable,
                };
            }

            /* #8：gallery.spines 里没有 Interactive 行的角色（敌人/换装/双人/未归类）也补条目，
             * pools 为空 → 语音页可开（有音频则能播）、触摸仍走 PlayBaseHit 兜底受击。 */
            string galleryPath = Path.Combine(dataRoot, "gallery.json");
            if (File.Exists(galleryPath))
            {
                try
                {
                    var g = JObject.Parse(File.ReadAllText(galleryPath));
                    foreach (var s in g["spines"] as JArray ?? new JArray())
                    {
                        int cb = (int?)s["cb"] ?? 0;
                        if (cb <= 0 || charsJo[cb.ToString()] != null) continue;
                        charsJo[cb.ToString()] = new JObject
                        {
                            ["twins"] = 0,
                            ["pools"] = new JObject(),
                            ["voicePage"] = BuildVoicePage(cb),
                            ["voiceExtra"] = BuildVoiceExtra(cb),
                            ["unreachable"] = 0,
                        };
                    }
                }
                catch (Exception e) { report.Warnings.Add("touch.json 补 spines 条目失败: " + e.Message); }
            }
            /* #8 再兜底：manifest.audio 里有 voice 但既不在 Interactive 也不在 gallery.spines
             * 的角色（换装/特殊 NPC）也补条目；voiceID=cid*100+n，cid>=9000 才算角色池。
             * se<textID>_jp（cid<9000 的老台词号段）不在此列。 */
            foreach (var k in voiceKeys)
            {
                if (!k.StartsWith("se", StringComparison.Ordinal) || !k.EndsWith("_jp", StringComparison.Ordinal))
                    continue;
                if (!int.TryParse(k.Substring(2, k.Length - 5), out int vid)) continue;
                int cid = vid / 100, n = vid % 100;
                if (cid < 9000 || n < 1 || charsJo[cid.ToString()] != null) continue;
                charsJo[cid.ToString()] = new JObject
                {
                    ["twins"] = 0,
                    ["pools"] = new JObject(),
                    ["voicePage"] = BuildVoicePage(cid),
                    ["voiceExtra"] = BuildVoiceExtra(cid),
                    ["unreachable"] = 0,
                };
            }
            root["chars"] = charsJo;
            File.WriteAllText(Path.Combine(dataRoot, "touch.json"),
                root.ToString(Formatting.None), new UTF8Encoding(false));
            log($"{TAG} touch.json：{charsJo.Count} 角色 / 标签 22 个 / 音频键 {voiceKeys.Count} 个");
        }

        // ============================================================ S8 manifest 合并

        static void ManifestMerge(string dataRoot, List<SavgScript> scripts,
                                  CgGalleryBuilder.PageScriptMap op16, HashSet<string> pageKeys,
                                  List<string> avgbgNames, CgPipelineReport report, Action<string> log)
        {
            string manPath = Path.Combine(dataRoot, "manifest.json");
            if (!File.Exists(manPath)) return;
            var man = JObject.Parse(File.ReadAllText(manPath));

            // P2 page_scripts：op16 扫描真值（本地页 ∩）；老条目保留
            var ps = man["page_scripts"] as JObject ?? new JObject();
            int updated = 0;
            foreach (var kv in op16.ByPage)
            {
                string key = "cg" + kv.Key;
                if (!pageKeys.Contains(key)) continue;
                string sid = kv.Value.ToString();
                if ((string)ps[key] != sid) { ps[key] = sid; updated++; }
            }
            man["page_scripts"] = ps;

            // scripts 清单（信息性；播放器 AllScriptIds 按目录扫描）
            var sc = man["scripts"] as JObject ?? new JObject();
            foreach (var s in scripts)
                sc[s.Sid.ToString()] = new JObject { ["file"] = "scripts/" + SavgScript.FileNameOf(s.Sid) };
            man["scripts"] = sc;

            // P8 avgbg 名表（老值保留合并）
            if (avgbgNames.Count > 0)
            {
                var prev = (man["avgbg"] as JArray)?.Select(x => x.ToString()).ToHashSet() ?? new HashSet<string>();
                var merged = new JArray(prev.Concat(avgbgNames).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
                man["avgbg"] = merged;
            }

            File.WriteAllText(manPath, man.ToString(Formatting.Indented), new UTF8Encoding(false));
            log($"{TAG} manifest 合并：page_scripts {op16.ByPage.Count}（更新 {updated}）/ scripts {scripts.Count} / avgbg {avgbgNames.Count}");
        }

        // ============================================================ S9 P8 avgbg 导出

        static IEnumerator StageAvgbg(string dataRoot, string bundlesDir, ImagePlan plan,
                               CgPipelineOptions opt, CgPipelineReport report, Action<string> log)
        {
            if (opt.SkipImages || plan.Avgbg.Count == 0) yield break;
            var outDir = Path.Combine(dataRoot, "avgbg");
            Directory.CreateDirectory(outDir);

            // 按包聚合要导的纹理（一个 bundle 只加载一次）
            var byBundle = new Dictionary<string, List<ImagePlan.TexRef>>();
            foreach (var tex in plan.Avgbg.Values)
            {
                if (!byBundle.TryGetValue(tex.Bundle, out var l)) byBundle[tex.Bundle] = l = new List<ImagePlan.TexRef>();
                l.Add(tex);
            }

            int exported = 0, frame = 0;
            foreach (var kv in byBundle)
            {
                var want = kv.Value.Where(t =>
                {
                    string dst = Path.Combine(outDir, t.Name + ".png");
                    return opt.ForceRedo || !File.Exists(dst) || new FileInfo(dst).Length == 0;
                }).ToList();
                if (want.Count == 0) continue;
                var ab = OpenBundle(Path.Combine(bundlesDir, kv.Key), report);
                if (ab == null) continue;
                try
                {
                    foreach (var tex in want)
                    {
                        var t2 = LoadTex(ab, tex.AssetPath);
                        if (t2 == null) { report.Warnings.Add($"avgbg 贴图缺失: {tex.AssetPath}"); continue; }
                        byte[] png = TextureToPng(t2, out var err);
                        UnityEngine.Object.Destroy(t2);
                        if (png == null) { report.Warnings.Add($"avgbg {tex.Name} 导出失败: {err}"); continue; }
                        WriteAtomic(Path.Combine(outDir, tex.Name + ".png"), png);
                        exported++;
                        if (++frame % Math.Max(1, opt.ImagesPerFrame) == 0) yield return null;
                    }
                }
                finally { ab.Unload(true); }
                log($"{TAG} avgbg {kv.Key}（累计导出 {exported}）");
            }
            report.AvgbgEntries = plan.Avgbg.Count;
            report.AvgbgExported = exported;
        }

        // ============================================================ S10 P9 图鉴图片导出

        static IEnumerator StageGalleryImages(string dataRoot, string bundlesDir, ImagePlan plan,
                                       CgPipelineOptions opt, CgPipelineReport report, Action<string> log)
        {
            int frame = 0;
            int budget = Math.Max(1, opt.ImagesPerFrame);

            // ---- charpics：cs<id>_<outfit>_<exposure>（_2_0 优先，回退 _0_0；AGENTS.md §9）
            var charsDir = Path.Combine(dataRoot, "gallery", "chars");
            Directory.CreateDirectory(charsDir);
            var byBundle = new Dictionary<string, List<(int cid, ImagePlan.TexRef tex)>>();
            foreach (var kv in plan.PortraitPick)
            {
                if (!byBundle.TryGetValue(kv.Value.Bundle, out var l)) byBundle[kv.Value.Bundle] = l = new List<(int, ImagePlan.TexRef)>();
                l.Add((kv.Key, kv.Value));
            }
            int portraits = 0;
            foreach (var kv in byBundle)
            {
                var want = kv.Value.Where(x =>
                {
                    string dst = Path.Combine(charsDir, x.cid + ".png");
                    return opt.ForceRedo || !File.Exists(dst) || new FileInfo(dst).Length == 0;
                }).ToList();
                if (want.Count == 0) continue;
                var ab = OpenBundle(Path.Combine(bundlesDir, kv.Key), report);
                if (ab == null) continue;
                try
                {
                    foreach (var (cid, texRef) in want)
                    {
                        var tex = LoadTex(ab, texRef.AssetPath);
                        if (tex == null) { report.Warnings.Add($"缩略图缺失: {texRef.AssetPath}"); continue; }
                        byte[] png = TextureToPng(tex, out var err);
                        UnityEngine.Object.Destroy(tex);
                        if (png == null) { report.Warnings.Add($"缩略图 {texRef.Name} 导出失败: {err}"); continue; }
                        WriteAtomic(Path.Combine(charsDir, cid + ".png"), png);
                        portraits++;
                        if (++frame % budget == 0) yield return null;
                    }
                }
                finally { ab.Unload(true); }
            }
            report.PortraitExported = portraits;
            log($"{TAG} charpics 缩略图 {plan.PortraitIds.Count}（新导出 {portraits}）");

            // ---- cgpack：cgs<id>_<slot>（非 _m 优先）
            var prevDir = Path.Combine(dataRoot, "gallery", "cgpreviews");
            Directory.CreateDirectory(prevDir);
            var byBundle2 = new Dictionary<string, List<ImagePlan.TexRef>>();
            foreach (var kv in plan.Native)
            {
                if (!byBundle2.TryGetValue(kv.Value.Bundle, out var l)) byBundle2[kv.Value.Bundle] = l = new List<ImagePlan.TexRef>();
                l.Add(kv.Value);
            }
            int previews = 0;
            foreach (var kv in byBundle2)
            {
                var want = kv.Value.Where(t =>
                {
                    string dst = Path.Combine(prevDir, t.Name + ".png");
                    return opt.ForceRedo || !File.Exists(dst) || new FileInfo(dst).Length == 0;
                }).ToList();
                if (want.Count == 0) continue;
                var ab = OpenBundle(Path.Combine(bundlesDir, kv.Key), report);
                if (ab == null) continue;
                try
                {
                    foreach (var texRef in want)
                    {
                        var tex = LoadTex(ab, texRef.AssetPath);
                        if (tex == null) { report.Warnings.Add($"预览图缺失: {texRef.AssetPath}"); continue; }
                        byte[] png = TextureToPng(tex, out var err);
                        UnityEngine.Object.Destroy(tex);
                        if (png == null) { report.Warnings.Add($"预览图 {texRef.Name} 导出失败: {err}"); continue; }
                        WriteAtomic(Path.Combine(prevDir, texRef.Name + ".png"), png);
                        previews++;
                        if (++frame % budget == 0) yield return null;
                    }
                }
                finally { ab.Unload(true); }
            }
            report.CgPreviewExported = previews;
            log($"{TAG} cgpack 原生预览 {plan.Native.Count}（新导出 {previews}）");

            // gallery.json 字段复核（preview/portrait 以实际落盘文件为准；PC 语义）
            string gjson = Path.Combine(dataRoot, "gallery.json");
            if (File.Exists(gjson))
            {
                var done = new ManualResetEvent(false);
                Exception gerr = null;
                var th = new Thread(() =>
                {
                    try { CgGalleryBuilder.RefreshPaths(gjson); }
                    catch (Exception e) { gerr = e; }
                    finally { done.Set(); }
                }) { IsBackground = true };
                th.Start();
                while (!done.WaitOne(100)) yield return null;
                if (gerr != null) report.Warnings.Add("gallery.json 复核失败: " + gerr.Message);
            }
        }

        static Texture2D LoadTex(AssetBundle ab, string assetPath)
        {
            // LoadAsset 只认 bundle 内的完整资产路径（大小写敏感；裸名解析不到，探针实证）
            return ab.LoadAsset<Texture2D>(assetPath);
        }

        static void WriteAtomic(string dst, byte[] png)
        {
            string tmp = dst + ".tmp";
            File.WriteAllBytes(tmp, png);
            if (File.Exists(dst)) File.Delete(dst);   // Unity .NET 4.x profile 没有 File.Move(overwrite)
            File.Move(tmp, dst);
        }

        /// <summary>
        /// GPU 合成导出：Blit → ReadPixels → EncodeToPNG（计划 §六：必须在有渲染帧的
        /// 上下文里做；本方法同步执行，调用方在协程里按帧限量调用）。
        /// </summary>
        static byte[] TextureToPng(Texture2D tex, out string err)
        {
            err = null;
            try
            {
                var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                Graphics.Blit(tex, rt);
                var outTex = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false, false);
                outTex.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                outTex.Apply(false, false);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                var png = outTex.EncodeToPNG();
                UnityEngine.Object.Destroy(outTex);
                return png;
            }
            catch (Exception e)
            {
                err = e.Message;
                return null;
            }
        }

        // ============================================================ 状态

        sealed class PipelineState
        {
            public int Version;
            public string AvgdataCrc = "";
            public string AudioCrcs = "";
        }

        static PipelineState LoadState(string dataRoot)
        {
            try
            {
                string p = Path.Combine(dataRoot, StateFile);
                if (!File.Exists(p)) return new PipelineState { Version = StateVersion };
                var jo = JObject.Parse(File.ReadAllText(p));
                return new PipelineState
                {
                    Version = (int?)jo["version"] ?? 0,
                    AvgdataCrc = (string)jo["avgdataCrc"] ?? "",
                    AudioCrcs = (string)jo["audioCrcs"] ?? "",
                };
            }
            catch { return new PipelineState { Version = StateVersion }; }
        }

        static void SaveState(string dataRoot, PipelineState s)
        {
            try
            {
                s.Version = StateVersion;
                File.WriteAllText(Path.Combine(dataRoot, StateFile), new JObject
                {
                    ["version"] = s.Version,
                    ["avgdataCrc"] = s.AvgdataCrc,
                    ["audioCrcs"] = s.AudioCrcs,
                }.ToString(Formatting.Indented), new UTF8Encoding(false));
            }
            catch { /* 状态写失败不影响主流程 */ }
        }

        // ============================================================ 工具

        /// <summary>名字:crc 列表的稳定指纹（任意增删/换哈希都变）。</summary>
        static string HashOf(IEnumerable<string> parts)
        {
            uint h = 2166136261u;
            foreach (var p in parts.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                foreach (var c in Encoding.UTF8.GetBytes(p + "\n"))
                {
                    h ^= c;
                    h *= 16777619;
                }
            return h.ToString("x8");
        }

        static uint Crc32File(string path)
        {
            // 【P4②】64 KiB 缓冲读——原 fs.ReadByte() 逐字节对 2.45 GiB 语料慢一个数量级；
            // 表/顺序不变，CRC 值逐位一致。
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    uint c = 0xFFFFFFFFu;
                    var buf = new byte[65536];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        for (int i = 0; i < n; i++) c = CrcTable[(c ^ buf[i]) & 0xFF] ^ (c >> 8);
                    return c ^ 0xFFFFFFFFu;
                }
            }
            catch { return 0; }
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
    }
}
