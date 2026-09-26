using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace ModMcVersion
{
    public sealed class ModEntry
    {
        public string FileName;
        public string ModId;
        public string DisplayName;
        public string ModVersion;
        public bool HasFabricMeta;
        public string Slug;
        public string Title;
        public string Loader;
        public double Score;
        public string LatestMc;
        public string ReleaseMc;
        public string LatestModVersion;
        public string Note;
        public string Source;
        public string Url;
    }

    public static class Scanner
    {
        public static List<ModEntry> Scan(string folder)
        {
            var list = new List<ModEntry>();
            if (!Directory.Exists(folder)) return list;
            string[] files = Directory.GetFiles(folder, "*.jar", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files) list.Add(Inspect(f));
            return list;
        }

        public static ModEntry Inspect(string path)
        {
            var e = new ModEntry();
            try { e.FileName = Path.GetFileName(path); } catch { e.FileName = path; }
            try
            {
                using (ZipArchive zip = ZipFile.OpenRead(path))
                {
                    ZipArchiveEntry meta = zip.GetEntry("fabric.mod.json");
                    if (meta == null) meta = zip.GetEntry("quilt.mod.json");
                    if (meta != null)
                    {
                        ReadFabricMeta(meta, e);
                        e.HasFabricMeta = meta.FullName == "fabric.mod.json";
                    }
                }
            }
            catch (Exception ex)
            {
                e.Note = "无法读取 jar：" + ex.Message;
            }
            if (string.IsNullOrWhiteSpace(e.ModId)) e.ModId = GuessId(e.FileName);
            return e;
        }

        private static void ReadFabricMeta(ZipArchiveEntry entry, ModEntry e)
        {
            try
            {
                using (Stream s = entry.Open())
                using (JsonDocument doc = JsonDocument.Parse(s))
                {
                    JsonElement r = doc.RootElement;
                    JsonElement v;
                    if (r.TryGetProperty("id", out v) && v.ValueKind == JsonValueKind.String) e.ModId = v.GetString();
                    if (r.TryGetProperty("name", out v) && v.ValueKind == JsonValueKind.String) e.DisplayName = v.GetString();
                    if (r.TryGetProperty("version", out v) && v.ValueKind == JsonValueKind.String) e.ModVersion = v.GetString();
                }
            }
            catch { }
        }

        public static string GuessId(string fileName)
        {
            string s = fileName ?? "";
            if (s.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            int close = s.LastIndexOf(']');
            if (s.StartsWith("[") && close > 0 && close < s.Length - 1) s = s.Substring(close + 1);
            s = s.Trim().ToLowerInvariant();
            string[] cut = { "+", "-fabric", "_fabric", ".fabric", "-forge", "_forge", "-neoforge", "-quilt" };
            foreach (string c in cut)
            {
                int i = s.IndexOf(c, StringComparison.Ordinal);
                if (i > 0) s = s.Substring(0, i);
            }
            var parts = s.Split(new char[] { '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            while (parts.Count > 1)
            {
                string last = parts[parts.Count - 1];
                bool numeric = last.Length > 0;
                foreach (char ch in last)
                {
                    if (!char.IsDigit(ch) && ch != '.') { numeric = false; break; }
                }
                if (numeric) parts.RemoveAt(parts.Count - 1);
                else break;
            }
            return string.Join("-", parts);
        }
    }
}
