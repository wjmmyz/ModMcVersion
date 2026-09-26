using System;
using System.Collections.Generic;
using System.Text;

namespace ModMcVersion
{
    /// <summary>Small shared helpers: loader inference, name matching, version order.</summary>
    public static class Logic
    {
        public static readonly string[] Loaders =
            { "fabric", "neoforge", "forge", "quilt", "bukkit", "paper", "spigot" };

        /// <summary>
        /// Built-in corrections for mod ids whose Modrinth slug cannot be derived
        /// from the name (renamed, split, or shadowed by an unrelated project).
        /// Users can add more in ModMcVersion.overrides.tsv (see Overrides.cs).
        /// </summary>
        public static readonly Dictionary<string, string> KnownSlugs =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "betterstats",     "better-stats" },              // vs. an unrelated Bukkit plugin
            { "imblocker",       "imblocker-original" },        // vs. the dead 1.20.1 fork
            { "itemphysiclite",  "itemphysic-lite" },          // vs. ItemPhysic Lite Config
            { "voicechat-bukkit","simple-voice-chat" },
            { "voicechat",       "simple-voice-chat" },
            { "enchdesc",        "lullaby6-enchantment-descriptions" },
            { "agrarian_reform", "vanilla-outsider-agrarian-reform" },
            { "lambdynlights",   "lambdynamiclights" },
        };

        /// <summary>
        /// CurseForge slugs, used as a fallback for mods that are CurseForge-only or
        /// whose Modrinth namesake is a different project (e.g. Enchantment Descriptions).
        /// Only confirmed slug -> project pairs belong here; a wrong slug just 404s.
        /// </summary>
        public static readonly Dictionary<string, string> KnownCfSlugs =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "enchdesc",       "enchantment-descriptions" },
            { "betteradvancements", "better-advancements" },
            { "betterstats",    "better-stats" },
            { "imblocker",      "imblocker" },
            { "itemphysiclite", "itemphysic-lite" },
            { "agrarian_reform","agrarian-reform" },
            { "lambdynlights",  "lambdynamiclights" },
            { "inventoryhud",   "inventory-hud-forge" },
            { "xaerominimap",   "xaeros-minimap" },
            { "xaeroworldmap",  "xaeros-world-map" },
            { "mousetweaks",    "mouse-tweaks" },
            { "trade_cycling",  "trade-cycling" },
            { "fabric-language-kotlin", "fabric-language-kotlin" },
            { "reeses-sodium-options", "reeses-sodium-options" },
            { "jei",            "jei" },
            { "neat",           "neat" },
            { "appleskin",      "appleskin" },
            { "controlling",    "controlling" },
            { "modmenu",        "modmenu" },
            { "sodium",         "sodium" },
            { "lithium",        "lithium" },
            { "jade",           "jade" },
            { "fabric-api",     "fabric-api" },
            { "litematica",     "litematica" },
            { "malilib",        "malilib" },
            { "tweakeroo",      "tweakeroo" },
            { "betterf3",       "betterf3" },
            { "searchables",    "searchables" },
            { "creativecore",   "creativecore" },
            { "tcdcommons",     "tcdcommons" },
            { "prickle",        "prickle" },
            { "continuity",     "continuity" },
            { "immediatelyfast","immediatelyfast" },
        };

        public static string InferLoader(string fileName, string modId)
        {
            string s = ((fileName ?? "") + " " + (modId ?? "")).ToLowerInvariant();
            if (s.Contains("bukkit")) return "bukkit";
            if (s.Contains("neoforge")) return "neoforge";
            if (s.Contains("quilt")) return "quilt";
            if (s.Contains("fabric")) return "fabric";
            if (s.Contains("forge")) return "forge";
            return null;
        }

        public static bool IsLoader(string loader, IList<string> l)
        {
            if (string.IsNullOrEmpty(loader) || l == null) return false;
            foreach (string x in l)
                if (string.Equals(x, loader, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Minecraft version embedded in the jar file name, if any.</summary>
        public static string McFromFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            string s = fileName.ToLowerInvariant();
            var found = new List<string>();
            for (int i = 0; i + 2 < s.Length; i++)
            {
                if (s[i] != 'm' || s[i + 1] != 'c') continue;
                int j = i + 2;
                while (j < s.Length && s[j] == '.') j++;
                int st = j;
                while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '.')) j++;
                string v = s.Substring(st, j - st).TrimEnd('.');
                if (v.Length > 0 && v[0] >= '0' && v[0] <= '9') found.Add(v);
            }
            if (found.Count == 0) return null;
            string best = null;
            foreach (string v in found)
                if (best == null || McVersion.Compare(McVersion.Parse(v), McVersion.Parse(best)) > 0) best = v;
            return best;
        }

        public static List<string> Tokens(string s)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(s)) return list;
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else { if (sb.Length > 0) { list.Add(sb.ToString()); sb.Length = 0; } }
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list;
        }

        public static double NameScore(string a, string b)
        {
            string x = string.Join("", Tokens(a));
            string y = string.Join("", Tokens(b));
            if (x.Length == 0 || y.Length == 0) return 0;
            if (x == y) return 3.0;
            if (x.Contains(y) || y.Contains(x)) return 2.0;
            return Similarity(x, y);
        }

        /// <summary>1 - normalized Levenshtein distance, in [0,1].</summary>
        public static double Similarity(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return 0;
            if (a == b) return 1;
            int[] prev = new int[b.Length + 1];
            int[] cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int d = prev[j] + 1;
                    int ins = cur[j - 1] + 1;
                    int sub = prev[j - 1] + cost;
                    int m = d < ins ? d : ins;
                    cur[j] = m < sub ? m : sub;
                }
                int[] t = prev; prev = cur; cur = t;
            }
            double dist = prev[b.Length];
            int len = Math.Max(a.Length, b.Length);
            return 1.0 - dist / len;
        }
    }
}
