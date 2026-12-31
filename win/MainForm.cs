using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModMcVersion
{
    public sealed class MainForm : Form
    {
        private readonly TextBox _folder = new TextBox();
        private readonly Button _browse = new Button();
        private readonly Button _scan = new Button();
        private readonly CheckBox _cache = new CheckBox();
        private readonly ListView _list = new ListView();
        private readonly ProgressBar _bar = new ProgressBar();
        private readonly Label _status = new Label();
        private readonly Button _export = new Button();

        private CancellationTokenSource _cts;
        private List<ModEntry> _entries = new List<ModEntry>();
        private bool _busy;
        private bool _dpiScaled;

        public MainForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "ModMcVersion - 获取 mod 支持的最新 Minecraft 版本";
            ClientSize = new Size(1180, 700);
            MinimumSize = new Size(900, 520);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);

            var lbl = new Label();
            lbl.Text = "mods 文件夹：";
            lbl.AutoSize = false;
            lbl.Left = 12; lbl.Top = 15; lbl.Width = 112;
            lbl.TextAlign = ContentAlignment.MiddleLeft;

            _folder.Left = 106; _folder.Top = 11; _folder.Width = 700;
            _folder.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _folder.PlaceholderText = @"例如 D:\.minecraft\versions\<整合包名>\mods";
            _folder.Text = "";

            _browse.Text = "浏览...";
            _browse.Left = 814; _browse.Top = 10; _browse.Width = 76;
            _browse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _browse.Click += delegate { Browse(); };

            _scan.Text = "开始扫描";
            _scan.Left = 898; _scan.Top = 10; _scan.Width = 100;
            _scan.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _scan.Click += delegate { StartScan(); };

            _cache.Text = "使用缓存";
            _cache.Left = 1008; _cache.Top = 12; _cache.Width = 100;
            _cache.Checked = true;
            _cache.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            _list.Left = 12; _list.Top = 46; _list.Width = 1156; _list.Height = 566;
            _list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.GridLines = true;
            _list.HideSelection = false;
            _list.ShowItemToolTips = true;
            _list.Columns.Add("Mod 文件", 360);
            _list.Columns.Add("Mod ID", 140);
            _list.Columns.Add("项目", 180);
            _list.Columns.Add("数据源", 82);
            _list.Columns.Add("支持的最新 MC", 110);
            _list.Columns.Add("最新正式版 MC", 110);
            _list.Columns.Add("模组版本", 150);
            _list.Columns.Add("备注", 220);

            _bar.Left = 12; _bar.Top = 622; _bar.Width = 600; _bar.Height = 22;
            _bar.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            _status.Left = 12; _status.Top = 652; _status.Width = 900; _status.Height = 20;
            _status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _status.Text = "就绪。";

            _export.Text = "导出 TSV";
            _export.Left = 1046; _export.Top = 620; _export.Width = 122; _export.Height = 28;
            _export.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _export.Enabled = false;
            _export.Click += delegate { Export(); };

            Controls.Add(lbl);
            Controls.Add(_folder);
            Controls.Add(_browse);
            Controls.Add(_scan);
            Controls.Add(_cache);
            Controls.Add(_list);
            Controls.Add(_bar);
            Controls.Add(_status);
            Controls.Add(_export);

            Load += delegate
            {
                ApplyDpiScale();
                if (Directory.Exists(_folder.Text)) StartScan();
            };
            FormClosing += delegate { if (_cts != null) _cts.Cancel(); };
        }

        /// <summary>Scale the hand-laid-out form once to match the monitor DPI.</summary>
        private void ApplyDpiScale()
        {
            if (_dpiScaled) return;
            _dpiScaled = true;
            float scale = DeviceDpi / 96f;
            if (scale <= 1.01f) return;
            SuspendLayout();
            Scale(new SizeF(scale, scale));
            MinimumSize = new Size((int)(MinimumSize.Width * scale), (int)(MinimumSize.Height * scale));
            ResumeLayout(true);
        }

        private void Browse()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "选择 mods 文件夹";
                if (Directory.Exists(_folder.Text)) d.SelectedPath = _folder.Text;
                if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath;
            }
        }

        private async void StartScan()
        {
            if (_busy)
            {
                if (_cts != null) _cts.Cancel();
                return;
            }

            string folder = _folder.Text.Trim().Trim('"');
            if (!Directory.Exists(folder))
            {
                MessageBox.Show(this, "文件夹不存在：\r\n" + folder, "ModMcVersion",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _busy = true;
            _scan.Text = "停止";
            _export.Enabled = false;
            _list.Items.Clear();
            _entries = new List<ModEntry>();
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;
            bool useCache = _cache.Checked;

            Resolver.LoadCache();
            _bar.Style = ProgressBarStyle.Marquee;
            _status.Text = "正在读取 jar 文件...";

            try
            {
                List<ModEntry> found = await Task.Run(() => Scanner.Scan(folder), ct);
                _entries = found;
                _status.Text = string.Format("共 {0} 个 jar，正在查询 Modrinth...", found.Count);
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Maximum = Math.Max(1, found.Count);
                _bar.Value = 0;

                int done = 0;
                using (var sem = new SemaphoreSlim(6))
                {
                    var tasks = new List<Task>();
                    foreach (ModEntry item in found)
                    {
                        ModEntry local = item;
                        tasks.Add(Task.Run(async delegate
                        {
                            await sem.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                await Resolver.ResolveAsync(local, useCache, ct).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) { }
                            catch (Exception ex) { local.Note = ex.Message; }
                            finally { sem.Release(); }
                            int d = Interlocked.Increment(ref done);
                            UpdateProgress(d, found.Count, local);
                        }, ct));
                    }
                    try { await Task.WhenAll(tasks); } catch { }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            Resolver.SaveCache();
            Render();
            _busy = false;
            _cts = null;
            _scan.Text = "开始扫描";
            _bar.Style = ProgressBarStyle.Continuous;
            _bar.Value = _bar.Maximum;
        }

        private void UpdateProgress(int done, int total, ModEntry e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (done <= _bar.Maximum) _bar.Value = done;
                    _status.Text = string.Format("已查询 {0}/{1}：{2}", done, total, e.FileName);
                }));
            }
            catch { }
        }

        private void Render()
        {
            var cmp = Comparer<int[]>.Create(delegate (int[] a, int[] b) { return McVersion.Compare(a, b); });

            _list.BeginUpdate();
            _list.Items.Clear();
            List<ModEntry> sorted = _entries
                .OrderByDescending(delegate (ModEntry e) { return McVersion.Parse(e.LatestMc); }, cmp)
                .ThenBy(delegate (ModEntry e) { return e.FileName; }, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (ModEntry e in sorted)
            {
                var it = new ListViewItem(e.FileName ?? "");
                it.SubItems.Add(e.ModId ?? "");
                it.SubItems.Add(e.Slug ?? "");
                it.SubItems.Add(e.Source ?? "");
                it.SubItems.Add(string.IsNullOrEmpty(e.LatestMc) ? "-" : e.LatestMc);
                it.SubItems.Add(string.IsNullOrEmpty(e.ReleaseMc) ? "-" : e.ReleaseMc);
                it.SubItems.Add(e.LatestModVersion ?? "");
                it.SubItems.Add(e.Note ?? "");
                it.ForeColor = string.IsNullOrEmpty(e.LatestMc) ? Color.FromArgb(160, 60, 0) : Color.FromArgb(20, 90, 20);
                it.ToolTipText = BuildTip(e);
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            FitColumns();

            var groups = _entries
                .Where(delegate (ModEntry e) { return !string.IsNullOrEmpty(e.LatestMc); })
                .GroupBy(delegate (ModEntry e) { return e.LatestMc; })
                .Select(delegate (IGrouping<string, ModEntry> g) { return new KeyValuePair<string, int>(g.Key, g.Count()); })
                .OrderByDescending(delegate (KeyValuePair<string, int> x) { return McVersion.Parse(x.Key); }, cmp)
                .ToList();

            string newest = groups.Count > 0 ? groups[0].Key : "-";
            string top = string.Join("   |   ", groups.Take(4).Select(delegate (KeyValuePair<string, int> x)
            {
                return x.Key + " x " + x.Value;
            }).ToArray());
            _status.Text = string.Format("共 {0} 个 mod。支持的最新 MC 版本：{1}    {2}", _entries.Count, newest, top);
            _export.Enabled = _entries.Count > 0;
        }

        /// <summary>Fits every column to its widest visible text, with a sane cap.</summary>
        private void FitColumns()
        {
            float scale = DeviceDpi / 96f;
            int pad = (int)(18 * scale);
            int[] baseCaps = { 560, 200, 260, 92, 132, 132, 250, 360 };
            for (int c = 0; c < _list.Columns.Count; c++)
            {
                int need = TextRenderer.MeasureText(_list.Columns[c].Text, _list.Font).Width + pad;
                foreach (ListViewItem it in _list.Items)
                {
                    if (c >= it.SubItems.Count) continue;
                    string s = it.SubItems[c].Text;
                    if (string.IsNullOrEmpty(s)) continue;
                    int w = TextRenderer.MeasureText(s, _list.Font, new Size(8192, 128),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + pad;
                    if (w > need) need = w;
                }
                int cap = baseCaps[Math.Min(c, baseCaps.Length - 1)];
                _list.Columns[c].Width = Math.Min(need, (int)(cap * scale));
            }
        }

        private static string BuildTip(ModEntry e)
        {
            var sb = new StringBuilder();
            sb.AppendLine("文件: " + e.FileName);
            sb.AppendLine("Mod ID: " + (e.ModId ?? ""));
            sb.AppendLine("项目: " + (e.Title ?? "") + (string.IsNullOrEmpty(e.Slug) ? "" : "  [" + e.Slug + "]"));
            sb.AppendLine("数据源: " + (e.Source ?? ""));
            sb.AppendLine("最新支持 MC: " + (string.IsNullOrEmpty(e.LatestMc) ? "-" : e.LatestMc)
                          + "    最新正式版 MC: " + (string.IsNullOrEmpty(e.ReleaseMc) ? "-" : e.ReleaseMc));
            sb.AppendLine("模组版本: " + (e.LatestModVersion ?? ""));
            if (!string.IsNullOrEmpty(e.Url)) sb.AppendLine("地址: " + e.Url);
            if (!string.IsNullOrEmpty(e.Note)) sb.AppendLine("备注: " + e.Note);
            return sb.ToString().TrimEnd();
        }

        private void Export()
        {
            using (var d = new SaveFileDialog())
            {
                d.Filter = "TSV 文件 (*.tsv)|*.tsv|CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*";
                d.FileName = "mod_mc_versions.tsv";
                try
                {
                    string parent = Path.GetDirectoryName(_folder.Text.Trim());
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) d.InitialDirectory = parent;
                }
                catch { }
                if (d.ShowDialog(this) != DialogResult.OK) return;

                var sb = new StringBuilder();
                sb.AppendLine("Mod 文件\tMod ID\t项目\t数据源\t支持的最新 MC\t最新正式版 MC\t模组版本\t项目地址\t备注");
                foreach (ModEntry e in _entries)
                {
                    string note = (e.Note ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
                    sb.AppendLine(string.Join("\t", new string[]
                    {
                        e.FileName ?? "", e.ModId ?? "", e.Slug ?? "", e.Source ?? "",
                        e.LatestMc ?? "", e.ReleaseMc ?? "", e.LatestModVersion ?? "", e.Url ?? "", note
                    }));
                }
                try
                {
                    File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true));
                    _status.Text = "已导出：" + d.FileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
