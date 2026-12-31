using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ModMcVersion
{
    /// <summary>
    /// Key-less CurseForge metadata client. The official api.curseforge.com needs an
    /// x-api-key, so we read the public api.cfwidget.com mirror instead. It accepts a
    /// project slug (or numeric id) and returns every published file grouped by the
    /// Minecraft version it targets.
    /// </summary>
    public static class CurseForge
    {
        public sealed class CfFile
        {
            [JsonPropertyName("id")] public long Id { get; set; }
            [JsonPropertyName("url")] public string Url { get; set; }
            [JsonPropertyName("display")] public string Display { get; set; }
            [JsonPropertyName("name")] public string Name { get; set; }
            [JsonPropertyName("type")] public string Type { get; set; }
            [JsonPropertyName("version")] public string Version { get; set; }
            [JsonPropertyName("versions")] public List<string> Versions { get; set; }
            [JsonPropertyName("uploaded_at")] public DateTimeOffset? UploadedAt { get; set; }
        }

        public sealed class CfProject
        {
            [JsonPropertyName("id")] public long Id { get; set; }
            [JsonPropertyName("title")] public string Title { get; set; }
            [JsonPropertyName("urls")] public Dictionary<string, string> Urls { get; set; }
            [JsonPropertyName("versions")] public Dictionary<string, List<CfFile>> Versions { get; set; }
            [JsonPropertyName("download")] public CfFile Download { get; set; }
        }

        public sealed class Summary
        {
            public string LatestMc;
            public string ReleaseMc;
            public string ModVersion;
            public string FileName;
            public string Url;
        }

        private static readonly HttpClient Http = CreateClient();
        private static readonly object Gate = new object();
        private static DateTime _next = DateTime.UtcNow;
        private const int MinIntervalMs = 400;
        private const int AttemptTimeoutMs = 20000;

        public static int Requests;
        public static int Failures;
        public static string LastError;

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(10),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            };
            HttpClient h = new HttpClient(handler);
            h.BaseAddress = new Uri("https://api.cfwidget.com/");
            h.Timeout = Timeout.InfiniteTimeSpan;   // per-attempt timeout below
            h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
            h.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return h;
        }

        private static async Task WaitSlotAsync(CancellationToken ct)
        {
            TimeSpan delay;
            lock (Gate)
            {
                DateTime now = DateTime.UtcNow;
                if (_next < now) _next = now;
                delay = _next - now;
                _next = _next.AddMilliseconds(MinIntervalMs);
            }
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
        }

        /// <summary>Fetch a project by slug or numeric id. Returns null on 404.</summary>
        public static async Task<CfProject> GetAsync(string slug, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(slug)) return null;
            string s = slug.Trim();
            if (s.Length > 80) return null;

            int[] backoff = { 900, 2500, 5000, 9000 };
            string last = null;
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitSlotAsync(ct).ConfigureAwait(false);
                Interlocked.Increment(ref Requests);

                using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    attemptCts.CancelAfter(AttemptTimeoutMs);
                    try
                    {
                        using (HttpResponseMessage r = await Http.GetAsync(
                            "minecraft/mc-mods/" + Uri.EscapeDataString(s), attemptCts.Token).ConfigureAwait(false))
                        {
                            int code = (int)r.StatusCode;
                            if (code == 404) return null;
                            if (code == 429 || code >= 500)
                            {
                                last = "HTTP " + code;
                                if (attempt >= backoff.Length) break;
                                await Task.Delay(backoff[attempt], ct).ConfigureAwait(false);
                                continue;
                            }
                            if (!r.IsSuccessStatusCode)
                            {
                                last = "HTTP " + code;
                                break;
                            }
                            string body = await r.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(body))
                            {
                                CfProject parsed = JsonSerializer.Deserialize<CfProject>(body);
                                if (parsed != null) return parsed;
                                last = "响应解析失败";
                            }
                            else last = "服务器返回空响应";
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        last = "请求超时（" + (AttemptTimeoutMs / 1000) + " 秒）";
                    }
                    catch (Exception ex)
                    {
                        last = ex.Message;
                    }
                }

                if (attempt >= backoff.Length) break;
                await Task.Delay(backoff[attempt], ct).ConfigureAwait(false);
            }

            Interlocked.Increment(ref Failures);
            LastError = last ?? "未知错误";
            throw new ApiException("CurseForge 请求失败：" + LastError);
        }

        /// <summary>cfwidget tags every file with loader names; map ours onto theirs.</summary>
        public static string LoaderToken(string loader)
        {
            if (string.IsNullOrEmpty(loader)) return null;
            switch (loader.ToLowerInvariant())
            {
                case "fabric": return "Fabric";
                case "forge": return "Forge";
                case "neoforge": return "NeoForge";
                case "quilt": return "Quilt";
                default: return null;
            }
        }

        public static bool FileHasLoader(CfFile f, string loader)
        {
            string tok = LoaderToken(loader);
            if (tok == null || f == null || f.Versions == null) return false;
            foreach (string v in f.Versions)
                if (string.Equals(v, tok, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Newest MC version this project supports (any file, then release-only).</summary>
        public static Summary Summarise(CfProject p, string loader)
        {
            if (p == null || p.Versions == null || p.Versions.Count == 0) return null;

            string bestKey = null, bestRelKey = null;
            foreach (KeyValuePair<string, List<CfFile>> kv in p.Versions)
            {
                if (McVersion.Parse(kv.Key) == null || kv.Value == null) continue;

                bool anyHere = false, relHere = false;
                foreach (CfFile f in kv.Value)
                {
                    if (!string.IsNullOrEmpty(loader) && !FileHasLoader(f, loader)) continue;
                    anyHere = true;
                    if (string.Equals(f.Type, "release", StringComparison.OrdinalIgnoreCase)) relHere = true;
                }
                if (!anyHere) continue;

                if (McVersion.Compare(McVersion.Parse(kv.Key), McVersion.Parse(bestKey)) > 0) bestKey = kv.Key;
                if (relHere && McVersion.Compare(McVersion.Parse(kv.Key), McVersion.Parse(bestRelKey)) > 0) bestRelKey = kv.Key;
            }
            if (bestKey == null) return null;

            CfFile pick = null;
            List<CfFile> files = p.Versions[bestKey];
            if (files != null)
            {
                foreach (CfFile f in files)
                {
                    if (!string.IsNullOrEmpty(loader) && !FileHasLoader(f, loader)) continue;
                    if (pick == null) { pick = f; continue; }
                    if (f.UploadedAt.HasValue && pick.UploadedAt.HasValue && f.UploadedAt.Value > pick.UploadedAt.Value) pick = f;
                }
            }

            Summary s = new Summary();
            s.LatestMc = bestKey;
            s.ReleaseMc = bestRelKey;
            s.ModVersion = pick != null ? (pick.Version ?? pick.Name) : null;
            s.FileName = pick != null ? (pick.Name ?? pick.Display) : null;
            if (pick != null) s.Url = pick.Url;
            if (string.IsNullOrEmpty(s.Url) && p.Urls != null && p.Urls.ContainsKey("curseforge")) s.Url = p.Urls["curseforge"];
            return s;
        }
    }
}
