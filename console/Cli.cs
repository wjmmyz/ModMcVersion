using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModMcVersion
{
    internal static class Cli
    {
        private static int Main(string[] argv)
        {
            Console.OutputEncoding = Encoding.UTF8;

            bool useCache = Array.IndexOf(argv, "--no-cache") < 0;
            string folder = null;
            string outPath = null;
            foreach (string a in argv)
            {
                if (a == "--no-cache") continue;
                if (folder == null) folder = a;
                else if (outPath == null) outPath = a;
            }

            if (string.IsNullOrEmpty(folder))
            {
                Console.WriteLine("用法: ModMcVersionCli <mods文件夹> [输出.tsv] [--no-cache]");
                Console.WriteLine(@"例:   ModMcVersionCli ""D:\.minecraft\versions\1.21-fabric\mods"" report.tsv");
                return 1;
            }

            if (!Directory.Exists(folder))
            {
                Console.WriteLine("文件夹不存在: " + folder);
                return 2;
            }

            Resolver.LoadCache();
            List<ModEntry> entries = Scanner.Scan(folder);
            Console.WriteLine("共 " + entries.Count + " 个 jar");

            int done = 0;
            using (var sem = new SemaphoreSlim(6))
            {
                var tasks = new List<Task>();
                foreach (ModEntry item in entries)
                {
                    ModEntry local = item;
                    tasks.Add(Task.Run(async delegate
                    {
                        await sem.WaitAsync().ConfigureAwait(false);
                        try { await Resolver.ResolveAsync(local, useCache, CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception ex) { local.Note = ex.Message; }
                        finally { sem.Release(); }
                        int d = Interlocked.Increment(ref done);
                        Console.WriteLine("[" + d + "/" + entries.Count + "] " + local.FileName
                            + "  ->  id=" + local.ModId + "  loader=" + local.Loader
                            + "  slug=" + local.Slug + "  title=" + local.Title
                            + "  latestMC=" + local.LatestMc + "  releaseMC=" + local.ReleaseMc
                            + "  score=" + local.Score.ToString("0.0"));
                    }));
                }
                Task.WaitAll(tasks.ToArray());
            }
            Resolver.SaveCache();

            var cmp = Comparer<int[]>.Create(delegate (int[] a, int[] b) { return McVersion.Compare(a, b); });

            var groups = entries
                .Where(delegate (ModEntry e) { return !string.IsNullOrEmpty(e.LatestMc); })
                .GroupBy(delegate (ModEntry e) { return e.LatestMc; })
                .Select(delegate (IGrouping<string, ModEntry> g) { return new KeyValuePair<string, int>(g.Key, g.Count()); })
                .OrderByDescending(delegate (KeyValuePair<string, int> x) { return McVersion.Parse(x.Key); }, cmp)
                .ToList();

            string newest = groups.Count > 0 ? groups[0].Key : "-";

            var sb = new StringBuilder();
            sb.AppendLine("Mod 文件\tMod ID\t项目\t数据源\t支持的最新 MC\t最新正式版 MC\t模组版本\t项目地址\t备注");
            foreach (ModEntry e in entries.OrderByDescending(delegate (ModEntry x) { return McVersion.Parse(x.LatestMc); }, cmp)
                                          .ThenBy(delegate (ModEntry x) { return x.FileName; }, StringComparer.OrdinalIgnoreCase))
            {
                string note = (e.Note ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
                sb.AppendLine(string.Join("\t", new string[]
                {
                    e.FileName ?? "", e.ModId ?? "", e.Slug ?? "", e.Source ?? "",
                    e.LatestMc ?? "", e.ReleaseMc ?? "", e.LatestModVersion ?? "", e.Url ?? "", note
                }));
            }

            Console.WriteLine();
            Console.WriteLine("Modrinth 请求 " + Modrinth.Requests + " 次，失败 " + Modrinth.Failures
                + " 次，最后错误：" + (Modrinth.LastError ?? "-"));
            Console.WriteLine("CurseForge 请求 " + CurseForge.Requests + " 次，失败 " + CurseForge.Failures
                + " 次，最后错误：" + (CurseForge.LastError ?? "-"));
            Console.WriteLine("==== 统计 ====");
            Console.WriteLine("支持的最新 MC 版本: " + newest);
            foreach (var g in groups) Console.WriteLine("  " + g.Key + "  x  " + g.Value);
            Console.WriteLine();
            foreach (ModEntry e in entries.Where(delegate (ModEntry x) { return string.IsNullOrEmpty(x.LatestMc); }))
                Console.WriteLine("未解析: " + e.FileName + "  (" + (e.Note ?? "") + ")");

            if (!string.IsNullOrEmpty(outPath))
            {
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
                Console.WriteLine("报告已写入: " + outPath);
            }
            return 0;
        }
    }
}
