using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModMcVersion
{
    public sealed class CacheItem
    {
        public string Slug { get; set; }
        public string Title { get; set; }
        public string LatestMc { get; set; }
        public string ReleaseMc { get; set; }
        public string LatestModVersion { get; set; }
        public string Note { get; set; }
        public double Score { get; set; }
        public string Source { get; set; }
        public string Url { get; set; }
        public DateTime SavedUtc { get; set; }
    }

    public sealed class CacheFile
    {
        public int Schema { get; set; }
        public Dictionary<string, CacheItem> Items { get; set; }
    }

    public static class Resolver
    {
        private const int CacheSchema = 6;
        private const int MaxCandidatesToFetch = 4;   // keeps us inside Modrinth's rate limit

        private static CacheFile _cache = new CacheFile();
        private static readonly object Gate = new object();

        private static string CacheDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModMcVersion");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        private static string CachePath { get { return Path.Combine(CacheDir, "cache.json"); } }

        public static void LoadCache()
        {
            try
            {
                if (File.Exists(CachePath))
                {
                    CacheFile c = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath));
                    if (c != null && c.Schema == CacheSchema) _cache = c;
                }
            }
            catch { }
            if (_cache == null) _cache = new CacheFile();
            if (_cache.Items == null) _cache.Items = new Dictionary<string, CacheItem>();
            _cache.Schema = CacheSchema;
        }

        public static void SaveCache()
        {
            try
            {
                string text;
                lock (Gate) text = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(CachePath, text);
            }
            catch { }
        }

        public static void ClearCache()
        {
            lock (Gate)
            {
                _cache = new CacheFile();
                _cache.Items = new Dictionary<string, CacheItem>();
            }
            _cache.Schema = CacheSchema;
            SaveCache();
        }

        private sealed class Cand
        {
            public string Slug;
            public string Title;
            public List<string> Loaders = new List<string>();
            public double Score;
            public string Mc;
            public string RelMc;
            public string ModVer;
            public bool LoaderOk;
            public bool VersionsTried;
        }

        /// <summary>Newest MC version (any type, then release-only) for the given loader.</summary>
        private static void Summarise(List<ModrinthVersion> vs, string loader,
                                      out string any, out string rel, out string modVer)
        {
            any = null; rel = null; modVer = null;
            if (vs == null) return;
            string ver = null;
            foreach (ModrinthVersion v in vs)
            {
                if (!string.IsNullOrEmpty(loader) && !Logic.IsLoader(loader, v.Loaders)) continue;
                string m = McVersion.Max(v.GameVersions);
                if (m == null) continue;
                if (McVersion.Compare(McVersion.Parse(m), McVersion.Parse(any)) > 0)
                {
                    any = m;
                    ver = v.VersionNumber ?? v.Name;
                }
                bool isRel = string.IsNullOrWhiteSpace(v.VersionType) ||
                             string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase);
                if (isRel && McVersion.Compare(McVersion.Parse(m), McVersion.Parse(rel)) > 0) rel = m;
            }
            modVer = ver;
        }

        /// <summary>Runs the Modrinth lookup and fills in e. Never throws on API errors.</summary>
        private static async Task LookupModrinthAsync(ModEntry e, string loader, string guessed,
                                                      string fileMc, CancellationToken ct)
        {
            var cands = new List<Cand>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. curated correction (most reliable)
            string forced;
            if (Logic.KnownSlugs.TryGetValue(e.ModId ?? "\u0000", out forced) ||
                Logic.KnownSlugs.TryGetValue(guessed ?? "\u0000", out forced))
            {
                if (seen.Add(forced))
                {
                    ModrinthProject fp = await Modrinth.GetProjectAsync(forced, ct).ConfigureAwait(false);
                    if (fp != null && !string.IsNullOrWhiteSpace(fp.Slug))
                        cands.Add(new Cand { Slug = fp.Slug, Title = fp.Title, Loaders = fp.Loaders ?? new List<string>(), Score = 6.0 });
                }
            }

            // 2. direct id / guessed-id lookups
            foreach (string p in new string[] { e.ModId, guessed })
            {
                if (string.IsNullOrWhiteSpace(p) || !seen.Add("id:" + p)) continue;
                ModrinthProject pr = await Modrinth.GetProjectAsync(p, ct).ConfigureAwait(false);
                if (pr == null || string.IsNullOrWhiteSpace(pr.Slug) || !seen.Add(pr.Slug)) continue;
                cands.Add(new Cand { Slug = pr.Slug, Title = pr.Title, Loaders = pr.Loaders ?? new List<string>(), Score = 3.0 });
            }

            // 3. one relevance search
            string q = !string.IsNullOrWhiteSpace(e.DisplayName) && e.DisplayName.Length <= 48
                       ? e.DisplayName
                       : (!string.IsNullOrWhiteSpace(guessed) ? guessed.Replace('-', ' ')
                          : (e.ModId ?? "").Replace('-', ' ').Replace('_', ' '));
            if (!string.IsNullOrWhiteSpace(q))
            {
                List<ModrinthHit> hits = await Modrinth.SearchAsync(q, 6, ct).ConfigureAwait(false);
                if (hits == null) hits = await Modrinth.SearchAsync(q, 6, ct).ConfigureAwait(false);
                if (hits != null)
                {
                    foreach (ModrinthHit h in hits)
                    {
                        if (string.IsNullOrWhiteSpace(h.Slug) || !seen.Add(h.Slug)) continue;
                        var loaders = new List<string>();
                        if (h.Categories != null)
                            foreach (string c in h.Categories)
                                if (Array.IndexOf(Logic.Loaders, c.ToLowerInvariant()) >= 0) loaders.Add(c);
                        cands.Add(new Cand { Slug = h.Slug, Title = h.Title, Loaders = loaders, Score = 0.5 });
                    }
                }
            }

            if (cands.Count == 0) return;

            // 4. rank by name / loader similarity (no extra requests)
            foreach (Cand c in cands)
            {
                bool loaderOk = Logic.IsLoader(loader, c.Loaders);
                c.LoaderOk = loaderOk;

                double score = c.Score;
                if (loader != null && c.Loaders.Count > 0) score += loaderOk ? 2.0 : -2.5;

                score += 2.0 * Math.Max(Logic.NameScore(e.ModId, c.Title), Logic.NameScore(e.ModId, c.Slug));
                score += 2.0 * Math.Max(Logic.NameScore(e.DisplayName, c.Title), Logic.NameScore(e.DisplayName, c.Slug));
                score += 0.8 * Math.Max(Logic.NameScore(guessed, c.Slug), Logic.NameScore(guessed, c.Title));
                c.Score = score;
            }

            // 5. fetch versions only for the best few candidates
            List<Cand> ranked = cands.OrderByDescending(delegate (Cand c) { return c.Score; })
                                     .Take(MaxCandidatesToFetch).ToList();
            foreach (Cand c in ranked)
            {
                List<ModrinthVersion> vs = await Modrinth.GetVersionsAsync(c.Slug, ct).ConfigureAwait(false);
                c.VersionsTried = true;
                if (vs == null) continue;

                string any, rel, modVer;
                Summarise(vs, loader, out any, out rel, out modVer);
                if (any == null && loader != null) Summarise(vs, null, out any, out rel, out modVer);
                if (any == null) continue;
                c.Mc = any; c.RelMc = rel; c.ModVer = modVer;

                if (fileMc != null)
                {
                    int cmpFile = McVersion.Compare(McVersion.Parse(any), McVersion.Parse(fileMc));
                    c.Score += cmpFile == 0 ? 2.5 : (cmpFile > 0 ? 0.3 : -3.0);
                }
            }

            Cand pick = null;
            foreach (Cand c in ranked)
            {
                if (c.Mc == null) continue;
                if (pick == null) { pick = c; continue; }
                if (c.Score > pick.Score + 2.0) { pick = c; continue; }
                if (pick.Score > c.Score + 2.0) continue;
                if (McVersion.Compare(McVersion.Parse(c.Mc), McVersion.Parse(pick.Mc)) > 0) pick = c;
            }

            if (pick == null)
            {
                Cand any = cands.OrderByDescending(delegate (Cand c) { return c.Score; }).First();
                e.Slug = any.Slug; e.Title = any.Title; e.Score = any.Score;
                e.Note = "有候选项目，但拿不到可解析的版本信息";
                return;
            }

            e.Slug = pick.Slug;
            e.Title = pick.Title;
            e.Score = pick.Score;
            e.Source = "Modrinth";
            e.LatestMc = pick.Mc;
            e.ReleaseMc = pick.RelMc;
            e.LatestModVersion = pick.ModVer;

            if (!pick.LoaderOk && loader != null && pick.Loaders.Count > 0)
                e.Note = "该项目没有 " + loader + " 版本（加载器不匹配）";
            else if (pick.RelMc == null) e.Note = "最新仅为预发布版";
            else if (!string.Equals(pick.Mc, pick.RelMc, StringComparison.Ordinal))
                e.Note = "最新为预发布版（正式版 " + pick.RelMc + "）";
        }

        public static async Task ResolveAsync(ModEntry e, bool useCache, CancellationToken ct)
        {
            string key = string.IsNullOrWhiteSpace(e.ModId) ? e.FileName.ToLowerInvariant() : e.ModId.ToLowerInvariant();
            if (useCache)
            {
                CacheItem ci = null;
                lock (Gate) { if (_cache.Items.ContainsKey(key)) ci = _cache.Items[key]; }
                if (ci != null && (DateTime.UtcNow - ci.SavedUtc) < TimeSpan.FromHours(12))
                {
                    e.Slug = ci.Slug; e.Title = ci.Title;
                    e.LatestMc = ci.LatestMc; e.ReleaseMc = ci.ReleaseMc;
                    e.LatestModVersion = ci.LatestModVersion;
                    e.Note = ci.Note; e.Score = ci.Score;
                    e.Source = ci.Source; e.Url = ci.Url;
                    return;
                }
            }

            string loader = Logic.InferLoader(e.FileName, e.ModId);
            e.Loader = loader;
            string fileMc = Logic.McFromFileName(e.FileName);
            string guessed = Scanner.GuessId(e.FileName);

            bool transient = false;
            try
            {
                await LookupModrinthAsync(e, loader, guessed, fileMc, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (ApiException ex)
            {
                transient = true;
                e.Note = ex.Message;
            }
            catch (Exception ex)
            {
                transient = true;
                e.Note = "查询出错：" + ex.Message;
            }

            // ---- CurseForge cross-check ---------------------------------------
            // Some mods publish only on CurseForge, and some Modrinth namesakes are
            // a different project entirely. Whenever we know the CF slug, take
            // whichever source reports the newer supported MC version.
            string cfSlug;
            if (Logic.KnownCfSlugs.TryGetValue(e.ModId ?? "\u0000", out cfSlug) ||
                Logic.KnownCfSlugs.TryGetValue(guessed ?? "\u0000", out cfSlug))
            {
                CurseForge.CfProject cf = null;
                try
                {
                    cf = await CurseForge.GetAsync(cfSlug, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (ApiException ex)
                {
                    transient = true;
                    e.Note = string.IsNullOrEmpty(e.Note) ? ex.Message : e.Note + "；" + ex.Message;
                }
                catch (Exception ex)
                {
                    transient = true;
                    e.Note = string.IsNullOrEmpty(e.Note) ? "查询出错：" + ex.Message : e.Note + "；查询出错：" + ex.Message;
                }

                CurseForge.Summary cs = CurseForge.Summarise(cf, loader);
                if (cs != null && !string.IsNullOrEmpty(cs.LatestMc))
                {
                    bool cfWins = string.IsNullOrEmpty(e.LatestMc) ||
                                  McVersion.Compare(McVersion.Parse(cs.LatestMc),
                                                    McVersion.Parse(e.LatestMc)) > 0;
                    if (cfWins)
                    {
                        e.Slug = cfSlug;
                        e.Title = cf.Title;
                        e.Source = "CurseForge";
                        e.LatestMc = cs.LatestMc;
                        e.ReleaseMc = cs.ReleaseMc;
                        e.LatestModVersion = cs.ModVersion;
                        e.Url = cs.Url;
                        e.Note = "仅 CurseForge 发布（Modrinth 无此项目或版本更旧）";
                        if (cs.ReleaseMc == null) e.Note = "最新仅为预发布版";
                        else if (!string.Equals(cs.LatestMc, cs.ReleaseMc, StringComparison.Ordinal))
                            e.Note = "最新为预发布版（正式版 " + cs.ReleaseMc + "）";
                    }
                }
            }

            if (string.IsNullOrEmpty(e.LatestMc))
            {
                if (transient)
                {
                    if (string.IsNullOrEmpty(e.Note)) e.Note = "网络请求失败";
                    e.Note += "（未写入缓存，可再次扫描重试）";
                }
                else if (string.IsNullOrEmpty(e.Slug))
                    e.Note = "Modrinth 与 CurseForge 都找不到该项目";
                else
                    e.Note = "找到了项目，但没有可解析的版本信息";
            }

            // Transient network failures must NOT be cached, otherwise one timeout
            // would stick for the whole 12-hour cache window.
            if (!transient || !string.IsNullOrEmpty(e.LatestMc))
                Store(key, e);
        }

        private static void Store(string key, ModEntry e)
        {
            lock (Gate)
            {
                _cache.Items[key] = new CacheItem
                {
                    Slug = e.Slug, Title = e.Title,
                    LatestMc = e.LatestMc, ReleaseMc = e.ReleaseMc,
                    LatestModVersion = e.LatestModVersion,
                    Note = e.Note, Score = e.Score,
                    Source = e.Source, Url = e.Url,
                    SavedUtc = DateTime.UtcNow
                };
            }
        }
    }
}
