// 角色缩略图共享仓库（CgThumbStore）—— CG 图鉴（CgGallery）与角色图鉴
// （CgCharaGridUi）共用同一份已解码贴图，避免同一张 gallery/chars/<id>.png 解码两次。
//
// 【为什么需要】两个界面读的是同一份数据源（gallery.json 的 chars[].portrait →
// gallery/chars/<id>.png，build_gallery.py 从 charpics 取 cs<id>_2_0），解码路径也
// 完全相同（File.ReadAllBytes + Texture2D.LoadImage）。此前各自持有一份 texCache/
// thumbTex/LRU 队列（CgGallery 与 CgCharaGridUi 逐行同源复制），同一批 256×512 RGBA
// 在内存里存两遍；214 人 × 512KB ≈ 107MB 的重复占用。
//
// 【职责边界】本类**只管贴图的存取与淘汰**：
//   - 持有 id → Texture2D 字典、全局 LRU、缺失集合（避免反复 File.Exists）
//   - 按「所有持有者 keep 集的并集」做淘汰，上限 = StripResidentCap × 2
//   - 解码本身在这里（Load），因为两边路径完全一致
// **不属于**本类：滚动窗口计算、入队节奏、每帧预算、卡上 RawImage 回填 —— 那些与各自
// 排版（横向条带 first−1 / 竖向网格 first−Columns）和界面生命周期耦合，留在各界面里。
//
// 【ThumbTexCount 语义】各界面不再直接报仓库总数，而是用**自己的角色 id 集**切片：
//   stripPortrait.Keys.Count(id => store.Has(id))
// 这样「同步直通全量解码」仍是 214，「ClearThumbCacheForTest 后为 0」也照旧成立，
// 冒烟断言（CgGallerySmoke / CgCharaViewerSmoke）无需改口径。
//
// 【淘汰上限】单界面驻留上限 StripResidentCap=40 不变；仓库上限取 ×2=80，因为两个界面
// 可能同时存活（Bootstrap 里 Gallery 与 Viewer 都建）。任一界面滚动时淘汰那些不在
// **任何**持有者 keep 集里的旧图 —— 跨界面复用正体现在这里：从图鉴切到角色网格，
// 第一屏若已解码过就直接命中，不再重新 Load。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgThumbStore
    {
        /// <summary>仓库贴图上限（两个界面各 40，见头注释）。</summary>
        const int ResidentCap = 80;

        // 按数据根区分：PC（playerdata）与设备（files/playerdata）路径不同，纹理不能混用。
        static readonly Dictionary<string, CgThumbStore> instances = new Dictionary<string, CgThumbStore>();

        public static CgThumbStore For(string dataRoot)
        {
            string key = dataRoot ?? "";
            if (!instances.TryGetValue(key, out var s) || s == null)
            {
                s = new CgThumbStore();
                instances[key] = s;
            }
            return s;
        }

        /// <summary>某数据根被彻底释放时调用（测试/切数据目录）；正常退出由引擎回收。</summary>
        public static void Shutdown(string dataRoot)
        {
            string key = dataRoot ?? "";
            if (instances.TryGetValue(key, out var s))
            {
                s.Clear();
                instances.Remove(key);
            }
        }

        readonly Dictionary<int, Texture2D> tex = new Dictionary<int, Texture2D>();
        // 每张贴图由哪个持有者首次加载（用于「本界面持有量」淘汰；共享图只记首次者，
        // 但淘汰时另有 KeepByOthers 保护，不会误删另一界面正在用的图）。
        readonly Dictionary<int, string> ownerOf = new Dictionary<int, string>();
        readonly List<int> lru = new List<int>();                    // 尾 = 最近使用
        readonly HashSet<int> missing = new HashSet<int>();          // 确认缺失（不再重试）
        readonly Dictionary<string, HashSet<int>> keepByOwner = new Dictionary<string, HashSet<int>>();
        readonly HashSet<int> keepUnion = new HashSet<int>();

        public int Count => tex.Count;

        /// <summary>该 id 当前是否有可用贴图（不清 LRU，供计数/断言用）。</summary>
        public bool Has(int id) => tex.TryGetValue(id, out var t) && t != null;

        public bool IsMissing(int id) => missing.Contains(id);

        public void MarkMissing(int id) => missing.Add(id);

        /// <summary>命中即更新 LRU；未命中返回 null（调用方再决定是否 Load）。</summary>
        public Texture2D TryGet(int id)
        {
            if (!tex.TryGetValue(id, out var t) || t == null) return null;
            Touch(id);
            return t;
        }

        void Touch(int id)
        {
            lru.Remove(id);
            lru.Add(id);
        }

        /// <summary>
        /// 解码一张缩略图并入库。rel = gallery.json 的 portrait 相对路径（如
        /// gallery/chars/10001.png），root = gallery 数据根。失败记入 missing 并返回 null。
        /// </summary>
        public Texture2D Load(int id, string rel, string root, string owner = null)
        {
            var hit = TryGet(id);
            if (hit != null) return hit;
            if (missing.Contains(id)) return null;
            if (string.IsNullOrEmpty(rel) || string.IsNullOrEmpty(root)) { missing.Add(id); return null; }
            string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) { missing.Add(id); return null; }

            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!t.LoadImage(File.ReadAllBytes(path)))
            {
                DestroyTex(t);
                missing.Add(id);
                return null;
            }
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            tex[id] = t;
            if (owner != null) ownerOf[id] = owner;
            Touch(id);
            return t;
        }

        /// <summary>同步直通（冒烟/截图）专用：把已解码的贴图全量保留，不参与淘汰。
        /// 按持有者登记（SetKeepAll），避免两个界面互相覆盖对方的状态。</summary>
        readonly HashSet<string> keepAllOwners = new HashSet<string>();

        public void SetKeepAll(string owner, bool on)
        {
            if (owner == null) return;
            if (on) keepAllOwners.Add(owner); else keepAllOwners.Remove(owner);
        }

        bool KeepAll => keepAllOwners.Count > 0;

        /// <summary>登记某持有者当前要保留的 id 集（每次窗口移动后调用，覆盖旧集）。</summary>
        public void SetKeep(string owner, IEnumerable<int> ids)
        {
            if (owner == null) return;
            if (!keepByOwner.TryGetValue(owner, out var set))
            {
                set = new HashSet<int>();
                keepByOwner[owner] = set;
            }
            set.Clear();
            if (ids != null)
                foreach (var id in ids) set.Add(id);
        }

        /// <summary>持有者退出（界面销毁）：注销其 keep 集，并尝试淘汰。</summary>
        public void Release(string owner)
        {
            if (owner == null) return;
            if (keepByOwner.Remove(owner)) Trim();
        }

        /// <summary>
        /// 淘汰超限的旧贴图，返回被淘汰的 id（调用方据此把卡上 RawImage 退回占位色——
        /// 仓库不持有 UI 引用）。
        ///
        /// 计数口径 = **本持有者加载的贴图数**（ownerOf == owner），不是它当前窗口 keep 集
        /// 的大小 —— 窗口只 26 张，但滚过之后本界面累计解码过几十张，必须按「持有量」压回
        /// perOwnerCap（与改造前各界面自己 thumbTex.Count 的语义一致，冒烟 resident-cap 断言
        /// 正是盯着这个值）。两条规则：
        ///   1) owner 的持有量超 perOwnerCap → 按 LRU 淘汰它自己的图，但跳过
        ///      a) 它自己 keep 集里的（正在用）、b) 任何其他持有者 keep 集里的（别人正在用）；
        ///   2) 全局超 ResidentCap → 按全并集继续淘汰。
        /// 共享图只记首次加载者；第 1 条的 b) 正是「A 界面窗口里的图，B 滚动时不会挤掉」。
        /// </summary>
        public List<int> Trim(string owner = null, int perOwnerCap = 40)
        {
            var evicted = new List<int>();
            if (KeepAll) return evicted;   // 同步直通路径全量保留

            keepUnion.Clear();
            foreach (var set in keepByOwner.Values)
                foreach (var id in set) keepUnion.Add(id);

            // ---- 1) 本持有者持有量超额：淘汰它自己的、且两方都不在用的旧图
            if (owner != null)
            {
                keepByOwner.TryGetValue(owner, out var mine);
                int guard1 = 0;
                while (CountOwned(owner) > perOwnerCap && guard1++ < 4096)
                {
                    int victim = -1;
                    for (int i = 0; i < lru.Count; i++)
                    {
                        int id = lru[i];
                        if (ownerOf.TryGetValue(id, out var o) && o != owner) continue;   // 别人的
                        if (mine != null && mine.Contains(id)) continue;                  // 自己正在用
                        if (KeepByOthers(owner, id)) continue;                           // 别人正在用
                        victim = id; lru.RemoveAt(i); break;
                    }
                    if (victim < 0) break;   // 无多余可淘汰
                    EvictInto(evicted, victim);
                }
            }

            // ---- 2) 全局超额：按全并集淘汰
            int guard = 0;
            while (tex.Count > ResidentCap && guard++ < 4096)
            {
                int victim = -1;
                for (int i = 0; i < lru.Count; i++)
                    if (!keepUnion.Contains(lru[i])) { victim = lru[i]; lru.RemoveAt(i); break; }
                if (victim < 0) break;   // 保留集全在册：等窗口移动后自然可淘汰
                EvictInto(evicted, victim);
            }
            return evicted;
        }

        /// <summary>某个持有者当前仍在库里的贴图数（= 它加载过、还没被淘汰的）。</summary>
        public int CountOwned(string owner)
        {
            if (owner == null) return 0;
            int n = 0;
            foreach (var kv in ownerOf)
                if (kv.Value == owner && tex.TryGetValue(kv.Key, out var t) && t != null) n++;
            return n;
        }

        bool KeepByOthers(string owner, int id)
        {
            foreach (var kv in keepByOwner)
                if (kv.Key != owner && kv.Value.Contains(id)) return true;
            return false;
        }

        void EvictInto(List<int> evicted, int id)
        {
            if (tex.TryGetValue(id, out var t))
            {
                tex.Remove(id);
                if (t != null) DestroyTex(t);
            }
            ownerOf.Remove(id);
            evicted.Add(id);
        }

        /// <summary>丢弃单张（测试用：让某持有者能重新走解码路径，而不惊动其他持有者）。</summary>
        public void Drop(int id)
        {
            if (tex.TryGetValue(id, out var t))
            {
                tex.Remove(id);
                if (t != null) DestroyTex(t);
            }
            lru.Remove(id);
            missing.Remove(id);
            ownerOf.Remove(id);
        }

        /// <summary>清空整个仓库（销毁贴图、LRU、缺失标记、keep 集）。</summary>
        public void Clear()
        {
            foreach (var t in tex.Values) if (t != null) DestroyTex(t);
            tex.Clear();
            lru.Clear();
            missing.Clear();
            ownerOf.Clear();
            keepByOwner.Clear();
            keepUnion.Clear();
        }

        static void DestroyTex(Texture2D t)
        {
            if (t == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(t);
            else UnityEngine.Object.DestroyImmediate(t);
        }
    }
}