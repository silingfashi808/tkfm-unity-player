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
        // ---- 文本：textId -> 原文（含富文本标签）
        public Dictionary<string, string> textData = new Dictionary<string, string>();
        // ---- page_scripts：页键 -> 剧本号
        public readonly List<KeyValuePair<string, string>> pageScripts = new List<KeyValuePair<string, string>>();
        public List<string> avgbgNames = new List<string>();

        public string Lang = "sc";

        // ------------------------------------------------------------ 定位与加载

        public static string ResolveDataRoot()
        {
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
            // 工程内兜底（例如把数据放进 Assets/StreamingAssets/playerdata 的打包形态）
            string sa = Path.Combine(Application.streamingAssetsPath, "playerdata");
            if (Directory.Exists(sa)) return sa;
            throw new FileNotFoundException("找不到 playerdata（设 TKFM_PLAYERDATA 或写 playerdata-path.txt）");
        }

        public void LoadManifest()
        {
            dataRoot = ResolveDataRoot();
            string mp = Path.Combine(dataRoot, "manifest.json");
            man = JObject.Parse(File.ReadAllText(mp));
            webPublic = (string)man["unity"]["web_public"];
            if (string.IsNullOrEmpty(webPublic) || !Directory.Exists(webPublic))
                webPublic = dataRoot;   // 全量自包含的数据目录（APK 形态）可以直接平铺

            if (man["page_scripts"] is JObject ps)
                foreach (var kv in ps) pageScripts.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));

            audioIndex.Clear();
            audioDuration.Clear();
            if (man["audio"] is JObject au)
                foreach (var kv in au)
                {
                    string rel = kv.Key;                       // 相对 audio/ 的路径（可能带 voice/ 前缀）
                    audioIndex[AudioKeyOf(rel)] = rel;
                    audioDuration[AudioKeyOf(rel)] = (float?)kv.Value ?? 0f;
                }

            avgbgNames.Clear();
            if (man["avgbg"] is JArray ab)
                foreach (var t in ab) avgbgNames.Add(t.ToString());
        }

        public void LoadText(string lang)
        {
            Lang = lang;
            string p = Path.Combine(webPublic, "text", lang + ".json");
            var d = JObject.Parse(File.ReadAllText(p));
            var map = new Dictionary<string, string>();
            foreach (var kv in d) map[kv.Key] = kv.Value?.ToString() ?? "";
            textData = map;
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

        public string ScriptPath(string scriptId) => Path.Combine(webPublic, "scripts", $"savg{scriptId}.json");

        public string AudioPath(string rel) => Path.Combine(webPublic, "audio", rel.Replace('/', Path.DirectorySeparatorChar));

        public string AvgBgPath(string name) => Path.Combine(dataRoot, "avgbg", name + ".png");

        public string AlphaPngPath(string texName) => Path.Combine(dataRoot, "alpha_png", texName + ".png");

        public string BundlePath(string bundleFile) => Path.Combine(dataRoot, "bundles", bundleFile);

        public float AudioDurationOf(string name) => audioDuration.TryGetValue(name, out var d) ? d : 0f;

        // 语音解析规则与 web resolveAudio 一致：name -> name_jp -> name_zh
        public string ResolveAudio(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var c in new[] { name, name + "_jp", name + "_zh" })
                if (audioIndex.TryGetValue(c, out var rel)) return rel;
            return null;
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
            return s.Replace("\r", "");
        }
    }
}
