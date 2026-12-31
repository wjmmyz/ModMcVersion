using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ModMcVersion
{
    /// <summary>Raised when an online lookup fails after all retries (not "not found").</summary>
    public sealed class ApiException : Exception
    {
        public ApiException(string message) : base(message) { }
    }

    public sealed class ModrinthVersion
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("version_number")] public string VersionNumber { get; set; }
        [JsonPropertyName("version_type")] public string VersionType { get; set; }
        [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; }
        [JsonPropertyName("loaders")] public List<string> Loaders { get; set; }
        [JsonPropertyName("date_published")] public DateTimeOffset? DatePublished { get; set; }
    }

    public sealed class ModrinthProject
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("project_type")] public string ProjectType { get; set; }
        [JsonPropertyName("loaders")] public List<string> Loaders { get; set; }
        [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; }
    }

    public sealed class ModrinthHit
    {
        [JsonPropertyName("project_id")] public string ProjectId { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("categories")] public List<string> Categories { get; set; }
        [JsonPropertyName("versions")] public List<string> Versions { get; set; }
    }

    public sealed class ModrinthSearchResult
    {
        [JsonPropertyName("hits")] public List<ModrinthHit> Hits { get; set; }
    }

    /// <summary>Ordering and comparison of Minecraft version strings.</summary>
    public static class McVersion
    {
        // "1.21.4" -> {1,21,4}, "26.2" -> {26,2}. Snapshots / pre-releases -> null.
        public static int[] Parse(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            string s = v.Trim();
            if (s.Length == 0 || s.Length > 24) return null;
            string[] parts = s.Split('.');
            if (parts.Length == 0 || parts.Length > 6) return null;
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p.Length > 4) return null;
                for (int k = 0; k < p.Length; k++) if (p[k] < '0' || p[k] > '9') return null;
                nums[i] = int.Parse(p);
            }
            return nums;
        }

        public static int Compare(int[] a, int[] b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            int n = Math.Max(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        public static string Max(IEnumerable<string> versions)
        {
            string best = null;
            int[] bk = null;
            if (versions == null) return null;
            foreach (string v in versions)
            {
                int[] k = Parse(v);
                if (k == null) continue;
                if (bk == null || Compare(k, bk) > 0) { bk = k; best = v; }
            }
            return best;
        }
    }

    /// <summary>Minimal, key-less Modrinth v2 API client with polite rate limiting.</summary>
    public static class Modrinth
    {
        private static readonly HttpClient Http = CreateClient();
        private static readonly object RateGate = new object();
        private static DateTime _nextSlot = DateTime.UtcNow;
        private const int MinIntervalMs = 320;      // ~3 requests / second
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
            h.BaseAddress = new Uri("https://api.modrinth.com/v2/");
            h.Timeout = Timeout.InfiniteTimeSpan;   // per-attempt timeout below
            h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "ModMcVersion/1.0 (Windows desktop tool; github.com/local)");
            h.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return h;
        }

        private static async Task WaitSlotAsync(CancellationToken ct)
        {
            TimeSpan delay;
            lock (RateGate)
            {
                DateTime now = DateTime.UtcNow;
                if (_nextSlot < now) _nextSlot = now;
                delay = _nextSlot - now;
                _nextSlot = _nextSlot.AddMilliseconds(MinIntervalMs);
            }
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
        }

        private static async Task<T> GetJsonAsync<T>(string path, CancellationToken ct) where T : class
        {
            int[] backoff = { 800, 2000, 4000, 8000 };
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
                        using (HttpResponseMessage resp = await Http.GetAsync(path, attemptCts.Token).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            if (code == 404 || code == 410) return null;    // definitively absent

                            if (code == 429 || code >= 500)
                            {
                                last = "HTTP " + code;
                                if (attempt >= backoff.Length) break;
                                TimeSpan wait = TimeSpan.FromMilliseconds(backoff[attempt] + (code == 429 ? 1500 : 0));
                                var ra = resp.Headers.RetryAfter;
                                if (ra != null && ra.Delta.HasValue && ra.Delta.Value.TotalMilliseconds > 0 &&
                                    ra.Delta.Value.TotalSeconds <= 60)
                                    wait = ra.Delta.Value;
                                await Task.Delay(wait, ct).ConfigureAwait(false);
                                continue;
                            }

                            if (!resp.IsSuccessStatusCode)
                            {
                                last = "HTTP " + code;
                                break;
                            }

                            string body = await resp.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(body))
                            {
                                T parsed = JsonSerializer.Deserialize<T>(body);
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
            throw new ApiException("Modrinth 请求失败：" + LastError);
        }

        public static Task<ModrinthProject> GetProjectAsync(string idOrSlug, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(idOrSlug)) return Task.FromResult<ModrinthProject>(null);
            string s = idOrSlug.Trim();
            if (s.Length > 64) return Task.FromResult<ModrinthProject>(null);
            return GetJsonAsync<ModrinthProject>("project/" + Uri.EscapeDataString(s), ct);
        }

        public static async Task<List<ModrinthVersion>> GetVersionsAsync(string idOrSlug, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(idOrSlug)) return null;
            return await GetJsonAsync<List<ModrinthVersion>>(
                "project/" + Uri.EscapeDataString(idOrSlug.Trim()) + "/version", ct).ConfigureAwait(false);
        }

        public static async Task<List<ModrinthHit>> SearchAsync(string query, int limit, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            string path = "search?limit=" + limit + "&index=relevance&query=" + Uri.EscapeDataString(query.Trim());
            ModrinthSearchResult r = await GetJsonAsync<ModrinthSearchResult>(path, ct).ConfigureAwait(false);
            return r == null ? null : r.Hits;
        }
    }
}
