// 数据层：manifest / 剧本 / 文本 / 音频索引 的加载与查询。
//
// 数据目录（PC 上由 work/tools/export_unity.py 生成，默认 D:/Unity/exp/playerdata）：
//   manifest.json   页索引 = web manifest + pages[].bundle/.bundle_file/.prefab + unity.{...}
//   bundles/        原版 CG bundle（保留 1 字节前缀）
//   alpha_png/      straight RGBA 页（PC 材质回退用）
//   avgbg/          op9 背景 PNG
// scripts/ text/ audio/ 复用 web public（manifest.unity.web_public 指过去）。
// 换机器/换路径：环境变量 TKFM_PLAYERDATA 或 <project>/playerdata-path.txt。
//
// 本脚本禁止引用 UnityEditor（要能打进 player）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TkfmPlayer
{
    public class PageMeta
    {
        public string key;
        public string skeleton, atlas, background, bundleFile, prefab;
        public List<string> textures = new List<string>();
        public float nodeScale = 1f, skeletonScale = 0.01f;
        public string initialAnimation, initialSkin;
        public float[] bounds;          // spine 像素 [minX,minY,maxX,maxY]
        public List<string> animations = new List<string>();
        public List<string> skins = new List<string>();
    }

    public class CgData
    {
        public string dataRoot;         // playerdata 根（manifest.json / bundles/ / alpha_png/ / avgbg/）
        public string webPublic;        // web public 根（scripts/ text/ audio/）
        JObject man;

        // ---- 音频索引：资源名（se1001125 / se1001125_jp ...）-> 相对 audio/ 的路径
        public readonly Dictionary<string, string> audioIndex = new Dictionary<string, string>();
        public readonly Dictionary<string, float> audioDuration = new Dictionary<string, float>();
        // rel（audio/ 下的相对路径）→ 时长：裸名 key 会撞车（音效 vs 台词），按 rel 精确取
        public readonly Dictionary<string, float> audioDurationByRel = new Dictionary<string, float>();
        // ---- 文本：textId -> 原文（含富文本标签）
        public Dictionary<string, string> textData = new Dictionary<string, string>();
        // ---- 角色号 -> 名字：游戏原表 CharacterStr_<lang>（work/tools/export_char_names.py
        //      导出成 text/charnames_<lang>.json，3686 行全量）。
        //      对白说话人（UI_Avg.DoTalk → GData.GetCharName）与已播放剧本面板都查这张表；
        //      gallery.json 只有 215 个 R+ 角色，覆盖不到 NPC 与 50000 号段。
        public readonly Dictionary<int, string> charNames = new Dictionary<int, string>();
        // ---- page_scripts：页键 -> 剧本号
        public readonly List<KeyValuePair<string, string>> pageScripts = new List<KeyValuePair<string, string>>();
        public List<string> avgbgNames = new List<string>();
        // ---- avgdata.json（export_unity.py 从 savg 二进制头部+尾部解出，docs §5.7/§5.8）：
        //      sid -> initBgPicID/initBgmID / particleAy / (actorAy+actorClothAy)。
        //      没有条目的剧本 = 真值里各表为空、开场不设背景。
        public class ScriptExtra
        {
            public int[][] actors = new int[0][];      // [charID, cloth]
            public int[] nameClr = new int[0];         // actorNameClrAy：每 actor 的名字自定义色 BGR（0=无）
            public int[] particles = new int[0];       // effID[]
            public int initBg;                         // savg 头部 initBgPicID（TAvgData+0x16）
            public int initBgm;                        // savg 头部 initBgmID（TAvgData+0x18）
        }
        readonly Dictionary<string, ScriptExtra> scriptExtras = new Dictionary<string, ScriptExtra>();

        public string Lang = "sc";

        // ------------------------------------------------------------ 定位与加载

        public static string ResolveDataRoot()
        {
            // 候选顺序 = 开发机优先（环境变量/工程内提示文件/PC 默认目录），设备上前三个都不存在。
            // 【Android 顺序修正 2026-11-13】内部私有目录（getFilesDir）必须排在
            // Application.persistentDataPath **之前**：SAF 导入（AndroidDataImporter）写的是
            // getFilesDir()/playerdata，而 persistentDataPath 在 Android 上是外部私有目录
            // /storage/emulated/0/Android/data/<包名>/files。旧顺序先命中后者，于是只要设备上
            // 曾用 adb push 投过一份旧数据，用户走完 SAF 导入后仍然读到旧目录 ——
            // 表现就是"导入成功但没生效 / 换个运行又正常"，且日志里看不出来。
            string env = Environment.GetEnvironmentVariable("TKFM_PLAYERDATA");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) return env;
            string proj = Path.GetDirectoryName(Application.dataPath);
            string hint = Path.Combine(proj, "playerdata-path.txt");
            if (File.Exists(hint))
            {
                string p = File.ReadAllText(hint).Trim();
                if (p.Length > 0 && Directory.Exists(p)) return p;
            }
            string def = @"D:\Unity\exp\playerdata";
            if (Directory.Exists(def)) return def;
            // Android：内部私有目录（SAF 导入落点）优先于外部私有目录（adb push 落点）
            foreach (var cand in AndroidInternalRoots())
                if (File.Exists(Path.Combine(cand, "manifest.json"))) return cand;
            string pd = Path.Combine(Application.persistentDataPath, "playerdata");
            if (File.Exists(Path.Combine(pd, "manifest.json"))) return pd;
            // 工程内兜底（例如把数据放进 Assets/StreamingAssets/playerdata 的打包形态）
            string sa = Path.Combine(Application.streamingAssetsPath, "playerdata");
            if (Directory.Exists(sa)) return sa;
            throw new FileNotFoundException(
                $"找不到 playerdata：请把自包含数据目录（含 manifest.json）放到 {pd}"
                + (Application.platform == RuntimePlatform.Android ? $" 或 {AndroidInternalRoot()}" : "")
                + "，或设环境变量 TKFM_PLAYERDATA / 写 <工程根>/playerdata-path.txt");
        }

        /// <summary>诊断用：把 Android 两个落点各自是否存在/大小打出来（"导入了但没生效"排查）。</summary>
        public static string DescribeAndroidRoots()
        {
            if (Application.platform != RuntimePlatform.Android) return "(非 Android)";
            var sb = new System.Text.StringBuilder();
            void Probe(string tag, string p)
            {
                string m = p == null ? null : Path.Combine(p, "manifest.json");
                bool ok = m != null && File.Exists(m);
                long len = ok ? new FileInfo(m).Length : 0;
                sb.Append($"{tag}={p ?? "-"} manifest={(ok ? len + "B" : "缺失")}; ");
            }
            Probe("内部(getFilesDir)", AndroidInternalRoot());
            Probe("外部(persistentDataPath)", Path.Combine(Application.persistentDataPath, "playerdata"));
            return sb.ToString();
        }

        // Android 上数据的两个可投递落点：persistentDataPath 通常在外部私有目录
        // （/storage/emulated/0/Android/data/<包名>/files），OEM 或无外置存储时落回内部
        // /data/data/<包名>/files。adb push 只能写前者、run-as cp 只能写后者，所以两个都探。
        static string AndroidInternalRoot()
        {
            string p = AndroidFilesDir();
            return string.IsNullOrEmpty(p) ? null : Path.Combine(p, "playerdata");
        }

        static IEnumerable<string> AndroidInternalRoots()
        {
            if (Application.platform != RuntimePlatform.Android) yield break;
            var r = AndroidInternalRoot();
            if (r != null) yield return r;
        }

        public static string AndroidFilesDir()
        {
            try
            {
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var dir = act == null ? null : act.Call<AndroidJavaObject>("getFilesDir"))
                    return dir == null ? null : dir.Call<string>("getAbsolutePath");
            }
            catch { return null; }
        }

        /// <param name="rootOverride">测试/直连用：指定数据根，不走 ResolveDataRoot 的候选链
        /// （设备端布局冒烟要拿临时 dataRoot 验证"回忆索引 → scripts 文件"是否真能对上）。</param>
        public void LoadManifest(string rootOverride = null)
        {
            dataRoot = string.IsNullOrEmpty(rootOverride) ? ResolveDataRoot() : rootOverride;
            string mp = Path.Combine(dataRoot, "manifest.json");
            man = JObject.Parse(File.ReadAllText(mp));
            // 【设备端管线 manifest】unity.web_public 可缺（原始数据导入形态）→ 直接平铺 dataRoot
            webPublic = (string)man["unity"]?["web_public"];
            if (string.IsNullOrEmpty(webPublic) || !Directory.Exists(webPublic))
                webPublic = dataRoot;   // 全量自包含的数据目录（APK 形态）可以直接平铺

            if (man["page_scripts"] is JObject ps)
                foreach (var kv in ps) pageScripts.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));

            audioIndex.Clear();
            audioDuration.Clear();
            audioDurationByRel.Clear();
            if (man["audio"] is JObject au)
                foreach (var kv in au)
                {
                    string rel = kv.Key.Replace('\\', '/');   // 相对 audio/ 的路径（可能带 voice/ 前缀）
                    string key = AudioKeyOf(rel);
                    float dur = (float?)kv.Value ?? 0f;
                    // 【B3 2026-11-11】同一裸名 key 会撞：根级 `se<id>.wav`（早期遗留）
                    // 与 `voice/se<id>.mp3`（sound19 包里的真音效）。显式规定后者优先，
                    // 不再让结果取决于 manifest 的键插入顺序（旧实现是"谁排后面谁赢"）。
                    if (!IsVoiceSfx(rel, key) && audioIndex.TryGetValue(key, out var prev)
                        && IsVoiceSfx(prev, key))
                        continue;
                    audioIndex[key] = rel;
                    audioDuration[key] = dur;
                    audioDurationByRel[rel] = dur;
                }

            avgbgNames.Clear();
            if (man["avgbg"] is JArray ab)
                foreach (var t in ab) avgbgNames.Add(t.ToString());

            // 数据根是设备侧最难从现象反推的一项（黑屏到底是没数据、还是数据不全），
            // 无论交互还是无头都先把它打到日志里。
            Debug.Log($"[data] root={dataRoot} webPublic={webPublic} pages={(man["pages"] as JObject)?.Count ?? 0}");
            scriptExtras.Clear();
            string ap = Path.Combine(dataRoot, "avgdata.json");
            if (File.Exists(ap))
            {
                var ad = JObject.Parse(File.ReadAllText(ap));
                foreach (var kv in ad)
                {
                    var se = new ScriptExtra();
                    if (kv.Value is JObject o)
                    {
                        if (o["actors"] is JArray ac)
                        {
                            se.actors = new int[ac.Count][];
                            for (int i = 0; i < ac.Count; i++)
                            {
                                var a = (JArray)ac[i];
                                se.actors[i] = new[] { (int)a[0], (int)a[1] };
                            }
                        }
                        if (o["particles"] is JArray pt)
                        {
                            se.particles = new int[pt.Count];
                            for (int i = 0; i < pt.Count; i++) se.particles[i] = (int)pt[i];
                        }
                        if (o["nameClr"] is JArray ncl)
                        {
                            se.nameClr = new int[ncl.Count];
                            for (int i = 0; i < ncl.Count; i++) se.nameClr[i] = (int)ncl[i];
                        }
                        se.initBg = (int?)o["initBg"] ?? 0;
                        se.initBgm = (int?)o["initBgm"] ?? 0;
                    }
                    scriptExtras[kv.Key] = se;
                }
            }
        }

        // 角色名表：text/charnames_<lang>.json（CharacterStr_<lang> 的原版导出）。
        void LoadCharNames()
        {
            charNames.Clear();
            string p = Path.Combine(webPublic, "text", "charnames_" + Lang + ".json");
            if (!File.Exists(p)) return;
            try
            {
                var jo = JObject.Parse(File.ReadAllText(p));
                foreach (var kv in jo)
                {
                    int id;
                    if (int.TryParse(kv.Key, out id) && kv.Value != null)
                    {
                        var s = kv.Value.ToString();
                        if (s.Length > 0) charNames[id] = s;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[data] charnames 读取失败: " + e.Message);
            }
        }

        /* GData.GetCharName 的等价物。剧本 actorAy 用的是 50000 号段（如 50009=艾可），
         * 图鉴/角色卡用 10000 号段（10009=魔管家　艾可），两边都要能查到 ——
         * 与 work/tools/build_gallery.py 的 `for q in (cid, cid - 40000)` 同一口径。
         * 查不到（真值也没有该角色行）返回空串，走真值"不写名字"的旁白分支。 */
        public string GetCharName(int charID)
        {
            string n;
            if (charNames.TryGetValue(charID, out n)) return n;
            if (charID >= 50000 && charNames.TryGetValue(charID - 40000, out n)) return n;
            if (charID < 10000 && charNames.TryGetValue(charID + 40000, out n)) return n;
            return "";
        }

        // 剧本的 particleAy / actorAy（无条目 = 真值空表）
        public ScriptExtra GetScriptExtra(string sid)
        {
            /* 【2026-12-03 回忆板块】脚本资产名是 5 位补零（savg00101），而 avgdata.json 的键
             * 按 export_unity 口径归一成不补零（savg101）。旧实现只查 $"savg{sid}"：图鉴传
             * "10011" 无前导零所以一直正常；回忆传 "00101" 时 initBg/initBgm/actorAy/
             * particleAy 全部落空（实机表现为主线剧情黑背景、无角色、无粒子）。两种形态都查。 */
            if (scriptExtras.TryGetValue($"savg{sid}", out var se)) return se;
            int n;
            if (int.TryParse(sid, out n) && scriptExtras.TryGetValue($"savg{n}", out se)) return se;
            return null;
        }

        // scripts/savg*.json 的全量剧本号，升序（抽检时 N 顺序翻、B 随机跳）。
        // manifest.page_scripts 只有图鉴关联的 419 个，覆盖不到全量 2262。
        List<string> allScriptIds;
        public List<string> AllScriptIds()
        {
            if (allScriptIds != null) return allScriptIds;
            allScriptIds = new List<string>();
            var dir = Path.Combine(webPublic, "scripts");
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "savg*.json"))
                {
                    var id = Path.GetFileNameWithoutExtension(f).Substring(4);
                    if (int.TryParse(id, out _)) allScriptIds.Add(id);
                }
            allScriptIds.Sort((a, b) => int.Parse(a).CompareTo(int.Parse(b)));
            if (allScriptIds.Count == 0)
                foreach (var kv in pageScripts)
                    if (!allScriptIds.Contains(kv.Value)) allScriptIds.Add(kv.Value);
            return allScriptIds;
        }

        public bool LoadText(string lang)
        {
            string p = Path.Combine(webPublic, "text", lang + ".json");
            // 【P3 2026-11-17】单语言数据包只随包落盘 sc 一种对白表（管线 CgPipelineOptions.TextLang），
            // 换语言 = 换整包重新导入。缺文件时保持当前语言不动（不现场生成、也不换 Lang——
            // 否则会"名字已换语言、对白还是旧语言"混排）；设置页/调试键 L 切换安全 no-op。
            // 返回 false = 没切成（调用方要 fail-fast 的场景自己判断，如无头批跑 CgHeadlessSession）。
            if (!File.Exists(p))
            {
                Debug.LogWarning($"[data] text/{lang}.json 不存在（单语言数据包，当前语言 {Lang} 保持不变）");
                return false;
            }
            var d = JObject.Parse(File.ReadAllText(p));   // 解析失败抛异常 → Lang/textData 都保持旧值（不混排）
            var map = new Dictionary<string, string>();
            foreach (var kv in d) map[kv.Key] = kv.Value?.ToString() ?? "";
            textData = map;
            Lang = lang;   // 全部成功后才换语言（含名字表）
            LoadCharNames();   // 名字表按语言走，切语言时要跟着换
            return true;
        }

        // manifest.audio 的键是"相对 audio/ 的路径"，查表用 basename 去扩展名（同 web 的 audioKeyOf）
        public static string AudioKeyOf(string rel)
        {
            string baseName = rel.Replace('\\', '/');
            int i = baseName.LastIndexOf('/');
            if (i >= 0) baseName = baseName.Substring(i + 1);
            int dot = baseName.LastIndexOf('.');
            return dot > 0 ? baseName.Substring(0, dot) : baseName;
        }

        // ------------------------------------------------------------ 查询

        public bool HasPage(string key) => man["pages"]?[key] != null;

        public PageMeta GetPage(string key)
        {
            var t = man["pages"]?[key] as JObject;
            if (t == null) return null;
            var p = new PageMeta { key = key };
            p.skeleton = (string)t["skeleton"];
            p.atlas = (string)t["atlas"];
            p.background = (string)t["background"];
            p.bundleFile = (string)t["bundle_file"];
            p.prefab = (string)t["prefab"];
            if (t["textures"] is JArray tx) foreach (var x in tx) p.textures.Add(x.ToString());
            p.nodeScale = (float?)t["node_scale"] ?? 1f;
            p.skeletonScale = (float?)t["skeleton_scale"] ?? 0.01f;
            p.initialAnimation = (string)t["initial_animation"];
            p.initialSkin = (string)t["initial_skin"];
            if (t["bounds"] is JArray b && b.Count >= 4)
                p.bounds = new[] { (float)b[0], (float)b[1], (float)b[2], (float)b[3] };
            if (t["animations"] is JArray an) foreach (var x in an) p.animations.Add(x.ToString());
            if (t["skins"] is JArray sk) foreach (var x in sk) p.skins.Add(x.ToString());
            return p;
        }

        public IEnumerable<string> PageKeys()
        {
            if (man["pages"] is JObject pages)
                foreach (var kv in pages) yield return kv.Key;
        }

        /* 【2026-12-04 回忆板块】剧本号有两套书写法，必须在**运行端**兜住：
         *   · 回忆索引 memories.json 用游戏资产名的 5 位补零形态："00010"、"00101"、"58901"；
         *   · 图鉴/页索引用的是不补零的 "10011"、"58901"；
         *   · 设备端旧版管线落盘的是不补零文件 savg10.json，新版是补零 savg00010.json。
         * 旧实现直接拼 $"savg{sid}.json"，于是设备端主线回忆全部 404（ScriptExists 被过滤光），
         * 而图鉴因为 id 恒 ≥10000 一直正常 —— 这类"恰好对齐"的巧合不能当契约。
         * 这里先按原样查，再按 int 归一试补零/不补零两种文件名。 */
        public string ScriptPath(string scriptId)
        {
            var dir = Path.Combine(webPublic, "scripts");
            string exact = Path.Combine(dir, $"savg{scriptId}.json");
            if (File.Exists(exact)) return exact;
            int n;
            if (int.TryParse(scriptId, out n))
            {
                string p5 = Path.Combine(dir, $"savg{n:D5}.json");
                if (File.Exists(p5)) return p5;
                string pn = Path.Combine(dir, $"savg{n}.json");
                if (File.Exists(pn)) return pn;
            }
            return exact;   // 都不存在：返回原样路径，让异常信息直接指到差的那个文件
        }

        /// <summary>剧本是否可播（回忆列表过滤用；与 ScriptPath 同一套归一规则）。</summary>
        public bool HasScript(string scriptId) => !string.IsNullOrEmpty(scriptId) && File.Exists(ScriptPath(scriptId));

        public string AudioPath(string rel) => Path.Combine(webPublic, "audio", rel.Replace('/', Path.DirectorySeparatorChar));

        public string AvgBgPath(string name) => Path.Combine(dataRoot, "avgbg", name + ".png");

        public string AlphaPngPath(string texName) => Path.Combine(dataRoot, "alpha_png", texName + ".png");

        // 【同名多版贴图 2026-11-08】分页目录：同一 bundle 内多个正式版 prefab（如花嫁兰儿
        // cg11961/11962/11963）各自独立打包同名贴图页（CG10196_01 等），平铺文件只能服务
        // 其中一个页。导出端对"冲突名"按 prefab 落子目录 alpha_png/<prefab>/<tex>.png，
        // 此处给出分页路径；调用方先用它、取不到再回退平铺。
        public string AlphaPngPathIn(string subDir, string texName) =>
            string.IsNullOrEmpty(subDir)
                ? Path.Combine(dataRoot, "alpha_png", texName + ".png")
                : Path.Combine(dataRoot, "alpha_png", subDir, texName + ".png");

        public string BundlePath(string bundleFile) => Path.Combine(dataRoot, "bundles", bundleFile);

        // 粒子库 bundle（op51-55/op62，docs §5.7）：bundles/ 下 particles_* 与 maindata_*
        public string[] ParticleBundleFiles()
        {
            var dir = Path.Combine(dataRoot, "bundles");
            if (!Directory.Exists(dir)) return new string[0];
            return Directory.GetFiles(dir, "*.bundle")
                .Where(f =>
                {
                    var n = Path.GetFileName(f);
                    return n.StartsWith("particles") || n.StartsWith("maindata");
                })
                .Select(Path.GetFileName)
                .OrderBy(n => n.StartsWith("particles") ? 0 : 1)   // particles 优先
                .ToArray();
        }

        // 角色层 bundle（op17/63/66，docs §5.8）：bundles/ 下 cb*_assets_all_*.bundle
        public string[] ActorBundleFiles()
        {
            var dir = Path.Combine(dataRoot, "bundles");
            if (!Directory.Exists(dir)) return new string[0];
            return Directory.GetFiles(dir, "cb*.bundle").Select(Path.GetFileName).OrderBy(n => n).ToArray();
        }

        // 单个 cb 编号 -> 文件名（同号多哈希取第一个；不命中 = 本地没有这个角色数据）
        public string ActorBundleFileFor(int cbNum)
        {
            var dir = Path.Combine(dataRoot, "bundles");
            if (!Directory.Exists(dir)) return null;
            var files = Directory.GetFiles(dir, $"cb{cbNum:D5}_assets_all_*.bundle");
            return files.Length > 0 ? Path.GetFileName(files[0]) : null;
        }

        public float AudioDurationOf(string name) => audioDuration.TryGetValue(name, out var d) ? d : 0f;

        /// <summary>voice/ 下、名字不带语言后缀的 = 音效本体（台词恒 `se&lt;id&gt;_jp`）。</summary>
        static bool IsVoiceSfx(string rel, string key) =>
            rel != null && rel.StartsWith("voice/") &&
            !key.EndsWith("_jp") && !key.EndsWith("_zh");

        // 解析规则与 web resolveAudio 一致：name -> name_jp -> name_zh
        public string ResolveAudio(string name)
        {
            /* 调试加速（CgDebugTweaks.NoAudio）：在解析层直接返回 null，
             * 调用方全都把 null 当"没有这个音频文件"处理 → 既不入账也不装载、不播放。
             * 比逐个拦截播放函数更彻底（含 BGM/SE/人声/循环轨的全部调用点）。 */
            if (CgDebugTweaks.NoAudio) return null;
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var c in new[] { name, name + "_jp", name + "_zh" })
                if (audioIndex.TryGetValue(c, out var rel)) return rel;
            return null;
        }

        /* ---- 【B3 2026-11-11】音效 / 语音分开解析 ----------------------------------
         * audioIndex 的 key 是"去目录去扩展名"，`se<id>` 这个命名空间被音效与台词共用。
         * 全量导出（export_voice.py）的命名约定把两类分开：
         *   音效 = `se<id>` / `se<id>.mp3`（不带语言后缀）  台词 = `se<textId>_jp.mp3`
         * 索引构建时 voice/ 下的裸名音效显式优先于根级同名 wav（见 LoadManifest），
         * 所以这里只需按"候选顺序"区分：音效先裸名、台词先 _jp。
         * 时长按解析到的 rel 精确查（audioDuration 的裸名 key 同样会撞，见 DurationOf）。 */
        public string ResolveSfx(string name) => ResolveAudio(name);

        public string ResolveVoice(string name)
        {
            if (CgDebugTweaks.NoAudio) return null;   // 调试加速：见 ResolveAudio 注释
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var c in new[] { name + "_jp", name + "_zh", name })
                if (audioIndex.TryGetValue(c, out var rel)) return rel;
            return null;
        }

        /// <summary>按 rel（相对 audio/ 的路径）取时长：避免裸名 key 撞车取到另一份文件的时长。</summary>
        public float DurationOf(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return 0f;
            if (audioDurationByRel.TryGetValue(rel, out var d)) return d;
            return AudioDurationOf(AudioKeyOf(rel));
        }

        /// <summary>
        /// 【设备端音频名表 P6】bundle 装载后的实测时长回填（manifest 里 bundle 名表条目时长恒 0，
        /// 推进门在装载后取真值）。后续同一 rel 直接命中缓存，不再依赖装载。
        /// </summary>
        public void CacheDuration(string rel, float seconds)
        {
            if (string.IsNullOrEmpty(rel) || seconds <= 0f) return;
            audioDuration[AudioKeyOf(rel)] = seconds;
            audioDurationByRel[rel] = seconds;
        }

        // ------------------------------------------------------------ 剧本

        public List<int[]> LoadScript(string scriptId)
        {
            string p = ScriptPath(scriptId);
            var root = JObject.Parse(File.ReadAllText(p));
            var cmds = root["cmds"] as JArray;
            if (cmds == null) throw new InvalidDataException($"savg{scriptId}.json 没有 cmds 数组");
            var list = new List<int[]>(cmds.Count);
            foreach (var c in cmds)
            {
                var arr = (JArray)c;
                var raw = arr.Count > 2 ? arr[2] as JArray : null;
                var args = new int[raw?.Count ?? 0];
                for (int i = 0; i < args.Length; i++) args[i] = (int?)raw[i] ?? 0;
                list.Add(new[] { (int)arr[0], (int)arr[1] }.AppendVars(args));
            }
            return list;
        }

        public string GetText(string textId) => textData.TryGetValue(textId, out var s) ? s : null;
    }

    internal static class ArrayExt
    {
        public static int[] AppendVars(this int[] head, int[] tail)
        {
            var r = new int[head.Length + tail.Length];
            head.CopyTo(r, 0);
            tail.CopyTo(r, head.Length);
            return r;
        }
    }

    // 富文本剥离（web stripTags 同款：<p/> 换行、去 i/b/u/s/color/size/0/1 标签）
    public static class CgText
    {
        /* GConst.TALK_PAGE_SPLIT（dump.cs GConst 字段 0x190，string[]）。
         * 静态链（2026-12-05）：
         *   GConst..cctor @0x2853084 → 0x2853F30 `mov w1,#1` + il2cpp_array_new → **长度 1**，
         *   唯一元素从元数据字面量槽 0x4F4FB88 取（运行时 String*，镜像里解不出内容）。
         *   UI_Avg.GetPageText @0x2682D6C：`String.Split(TALK_PAGE_SPLIT, RemoveEmptyEntries)`
         *   （x1 = [GConst+0xB8]+0x190，w2 = 1）。
         * 字面量值**不能**静态直读（槽里是运行时堆指针；metadata usage pair 表未定位）。
         * 语料证据（public/text/{jp,sc}.json，15.4 万条）：
         *   '<p/>' jp 524 / sc 128 条，且都是句中分段标记（「…。<p/>大半是…」）；
         *   '/' 的 524 条全部来自 '<p/>'；全角 '／' 仅 4/5 条；字面 '\n' 0 条。
         *   若原样显示 '<p/>' 会露出标签（不可能），代码里也没有第二个分段入口 ⇒ 取 '<p/>'。
         * **标注为不确定**：值是按语料推定的，不是反汇编直读。 */
        public const string TalkPageSplit = "<p/>";

        /// <summary>GetPageText 等价：Split(TALK_PAGE_SPLIT, RemoveEmptyEntries)。返回原始页（未剥标签）。</summary>
        public static string[] SplitPages(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return System.Array.Empty<string>();
            return raw.Split(new[] { TalkPageSplit }, System.StringSplitOptions.RemoveEmptyEntries);
        }

        public static string StripTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = System.Text.RegularExpressions.Regex.Replace(s, @"<p\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"</?(i|b|u|s)>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"<color=[^>]*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = s.Replace("</color>", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"<size=[^>]*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = s.Replace("</size>", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[01]>", "");
            // 【2026-12-05】字面量反斜杠+n 也是换行：Com_TypeWriter.ChkEolSymbol @0x234C19C 逐字
            // 判 '\' 且下一字 'n' → 换行并跳过两字。旧实现原样输出 "\n" 两个字符，对白里直接
            // 露出反斜杠。
            s = s.Replace("\\n", "\n");
            return s.Replace("\r", "");
        }
    }
}
