// 增量更新解包器 · L2 索引重建层（页索引）。
//
// 职责：把更新包里的 **CG 页 bundle**（cg<5位>_assets_all_*.bundle）读出来，
// 用 Spine runtime 解析每个 prefab 的骨架数据，补进 manifest.pages，
// 让新增 CG 页能被 CgData.HasPage / CgStage 认出来。
//
// 与 L1 的分工：
//   L1（CgUpdateUnpacker）纯数据：落地 bundle + 修旧 hash 引用 + 写基线。
//   L2（本文件）要 UnityEngine + Spine：必须主线程，AssetBundle.LoadFromMemory。
//
// 事实依据（2026-11-09 查证，work/out/incremental_1104/APK增量解包方案_2026-11-09.md）：
//   - CgStage.InstantiatePagePrefab 只用 page.prefab 从 bundle 取 prefab；bundle_file 决定加载哪个包。
//   - CgPage 用 Meta.initialAnimation（空则回退 animations[0]）、Meta.initialSkin、Meta.nodeScale、Meta.bounds。
//   - node_scale **不是** prefab 根 scale（实测根恒为 1,1,1），而是 SkeletonAnimation 所在 "CG" 节点的
//     localScale.x（实测 cg11061=12.0 / cg11062=10.0，与 manifest 完全一致）。
//   - skeleton_scale 全表恒为 0.01（418/418 页）；bounds 只在渲染器 bounds 缺失时兜底，可为 null。
//   - 新页 key **不是** bundle 名：cg10216 bundle 里是 cg12161/cg12162 两个 prefab，
//     cg10217 → cg12171/cg12172；key 取 prefab 文件名。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Spine.Unity;
using UnityEngine;

namespace TkfmPlayer
{
    public sealed class CgIndexResult
    {
        public int Added;
        public int Scanned;
        public List<string> AddedKeys = new List<string>();
        public List<string> Failed = new List<string>();
        public List<string> Note = new List<string>();
        public string Error;
    }

    public static class CgUpdateIndexer
    {
        /// <summary>CG 页 bundle：cg + 5 位数字 + _assets_all_。</summary>
        private static readonly Regex PageBundle =
            new Regex(@"^cg\d{5}_assets_all_[0-9a-fA-F]{32}\.bundle$", RegexOptions.Compiled);

        public static bool IsPageBundle(string fileName) => PageBundle.IsMatch(fileName);

        /// <summary>
        /// 扫描给定 bundle，把 manifest.pages 里**还没有**的页补进去。
        /// 幂等：已存在的 key 一律跳过（不覆盖人工/PC 侧导出的值）。
        /// 单个包失败不影响其它包（记 Failed 继续）。
        /// </summary>
        public static CgIndexResult AddMissingPages(string dataRoot, IEnumerable<string> bundleFiles,
                                                    Action<string> log = null, bool dryRun = false)
        {
            var r = new CgIndexResult();
            try
            {
                var manPath = Path.Combine(dataRoot, "manifest.json");
                if (!File.Exists(manPath)) { r.Error = "缺少 manifest.json: " + manPath; return r; }
                var man = JObject.Parse(File.ReadAllText(manPath));
                var pages = man["pages"] as JObject;
                if (pages == null) { r.Error = "manifest.json 无 pages 对象"; return r; }

                var seen = new HashSet<string>();
                foreach (var bf in bundleFiles ?? Enumerable.Empty<string>())
                {
                    if (string.IsNullOrEmpty(bf) || !IsPageBundle(bf)) continue;
                    if (!seen.Add(bf)) continue;
                    var path = Path.Combine(dataRoot, "bundles", bf);
                    if (!File.Exists(path)) { r.Note.Add("缺包: " + bf); continue; }
                    r.Scanned++;
                    try
                    {
                        IndexOneBundle(path, bf, pages, r, log, dryRun);
                    }
                    catch (Exception e)
                    {
                        r.Failed.Add(bf + ": " + e.GetType().Name + " " + e.Message);
                        log?.Invoke("[index] FAIL " + bf + " " + e.Message);
                    }
                }

                if (!dryRun && r.Added > 0)
                    File.WriteAllText(manPath, man.ToString(Newtonsoft.Json.Formatting.Indented));
            }
            catch (Exception e)
            {
                r.Error = e.ToString();
            }
            return r;
        }

        private static void IndexOneBundle(string path, string bundleFile, JObject pages,
                                           CgIndexResult r, Action<string> log, bool dryRun)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (CgUpdateUnpacker.LooksLikeBundle(bytes))
            {
                var b = new byte[bytes.Length - 1];
                Buffer.BlockCopy(bytes, 1, b, 0, b.Length);   // 与 CgStage 同款：加载时才剥前缀
                bytes = b;
            }

            var ab = AssetBundle.LoadFromMemory(bytes);
            if (ab == null) { r.Failed.Add(bundleFile + ": LoadFromMemory 返回 null"); return; }
            try
            {
                var prefabPaths = ab.GetAllAssetNames()
                    .Where(n => n.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n).ToArray();
                // 没有 prefab 的包（纯贴图包）不是页包，跳过
                if (prefabPaths.Length == 0) return;

                var allNames = ab.GetAllAssetNames();
                foreach (var pp in prefabPaths)
                {
                    string key = Path.GetFileNameWithoutExtension(pp);
                    if (pages[key] != null) continue;          // 幂等
                    var entry = BuildPageEntry(ab, pp, key, bundleFile, allNames, log);
                    if (entry == null) { r.Failed.Add(key + ": prefab 里没有 SkeletonAnimation"); continue; }
                    r.Added++;
                    r.AddedKeys.Add(key);
                    if (!dryRun) pages[key] = entry;
                    log?.Invoke("[index] + page " + key + " (bundle " + bundleFile + ")");
                }
            }
            finally
            {
                ab.Unload(true);
            }
        }

        private static JObject BuildPageEntry(AssetBundle ab, string prefabPath, string key,
                                              string bundleFile, string[] allNames, Action<string> log)
        {
            var prefab = ab.LoadAsset<GameObject>(prefabPath);
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab);
            try
            {
                var sanim = go.GetComponentInChildren<SkeletonAnimation>(true);
                if (sanim == null || sanim.skeletonDataAsset == null) return null;

                var sda = sanim.skeletonDataAsset;
                var data = sda.GetSkeletonData(true);
                if (data == null) return null;

                var anims = new JArray();
                foreach (var a in data.Animations) anims.Add(a.Name);
                var skins = new JArray();
                foreach (var s in data.Skins) skins.Add(s.Name);

                /* 【Bug5 2026-11-18】initial_animation 口径修复（实机"性诞驯鹿 希依 h1/h3 首个动作
                 * 静止"）：此前写 sanim.AnimationName —— 该属性在 valid 后返回 track0 **当前**动画名，
                 * 索引期实例刚 Instantiate，track0 状态取决于 prefab 自带初始化时序，写下的值随机
                 * （null/setup/错动作），播放时 SetAnimation(0, 错名) 即整段静止。
                 * 改为与 PC 同口径：读 prefab 序列化的 _animationName（SkeletonRenderer backer 字段，
                 * 反射取），SkeletonData.FindAnimation 命中才写，否则写 ""（CgPage 回退 animations[0]，
                 * 与 PC manifest 152 页空值同语义）。 */
                string initialAnim = "";
                try
                {
                    var f = typeof(Spine.Unity.SkeletonRenderer).GetField("_animationName",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? typeof(Spine.Unity.SkeletonAnimation).GetField("_animationName",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var serialized = f?.GetValue(sanim) as string;
                    if (!string.IsNullOrEmpty(serialized) && data.FindAnimation(serialized) != null)
                        initialAnim = serialized;
                }
                catch { /* 反射失败 → 空，走回退 */ }

                float nodeScale = sanim.transform.localScale.x;
                if (nodeScale <= 0f) nodeScale = 1f;          // 理论不会发生，防御

                // bounds 只是渲染器 bounds 缺失时的兜底（CgPage.ComputeWorldBounds），
                // 算不出来就留 null —— 运行时用 Renderer.bounds，不影响播放。
                // 口径必须与 PC 侧 spine_index 一致：**像素单位**（未乘 skeleton scale），
                // 且按 prefab 的 initialSkin 取附件（实测 default 与 Face_01 的高度不同）。
                JArray bounds = null;
                try
                {
                    var skel = new global::Spine.Skeleton(data);
                    string initSkin = sanim.initialSkinName;
                    if (!string.IsNullOrEmpty(initSkin) && data.FindSkin(initSkin) != null)
                        skel.SetSkin(initSkin);
                    skel.SetToSetupPose();
                    skel.UpdateWorldTransform();
                    float[] buf = null;
                    skel.GetBounds(out float bx, out float by, out float bw, out float bh, ref buf);
                    // 骨骼数据是 SkeletonDataAsset.scale（Unity 侧默认 0.01）缩放过的，
                    // 而 manifest 的 bounds 是 spine 像素单位（PC 侧 spine_index 口径）→ 除回去。
                    float sc = Math.Abs(sda.scale) > 1e-6f ? Math.Abs(sda.scale) : 1f;
                    if (float.IsFinite(bx) && float.IsFinite(by) && bw > 0 && bh > 0)
                        bounds = new JArray(bx / sc, by / sc, (bx + bw) / sc, (by + bh) / sc);
                    log?.Invoke($"[index] {key} boundsScale={sc:F4} skin={(string.IsNullOrEmpty(initSkin) ? "(setup)" : initSkin)} " +
                                $"raw=[{bx:F1},{by:F1},{bw:F1},{bh:F1}] -> [{bx / sc:F0},{by / sc:F0},{(bx + bw) / sc:F0},{(by + bh) / sc:F0}]");
                }
                catch { /* 缺贴图时 region attachment 可能建不出来，忽略 */ }

                var atlases = sda.atlasAssets != null
                    ? sda.atlasAssets.Where(a => a != null).Select(a => a.name).ToArray()
                    : Array.Empty<string>();
                string atlasName = atlases.Length > 0
                    ? (atlases[0].EndsWith(".atlas") ? atlases[0] : atlases[0] + ".atlas")
                    : null;
                string skelName = string.IsNullOrEmpty(sda.name) ? null
                    : (sda.name.EndsWith(".skel") ? sda.name : sda.name + ".skel");

                // textures 运行时不消费（CgData 只解析不读），按 bundle 内贴图名填，便于人工核对
                var texs = new JArray();
                foreach (var n in allNames.Where(n => n.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                                          .Select(Path.GetFileNameWithoutExtension).Distinct())
                    texs.Add(n);

                return new JObject
                {
                    ["skeleton"] = skelName,
                    ["atlas"] = atlasName,
                    ["textures"] = texs,
                    ["background"] = null,
                    ["node_scale"] = nodeScale,
                    ["skeleton_scale"] = 0.01f,
                    ["initial_animation"] = initialAnim,   // Bug5 修复：序列化口径（PC 同款），不再读实例 track0
                    ["initial_skin"] = sanim.initialSkinName ?? "",
                    ["animations"] = anims,
                    ["skins"] = skins,
                    ["bounds"] = bounds,
                    ["bundle"] = Path.GetFileNameWithoutExtension(bundleFile),
                    ["bundle_file"] = bundleFile,
                    ["prefab"] = key,
                };
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
