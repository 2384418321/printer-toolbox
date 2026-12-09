using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 打印统计：按队列聚合 PrintService/Operational 里的事件，
    /// 给出「打了几次、合多少页、报了几次错」。只读，不打印、不改任何配置。
    /// </summary>
    internal sealed class StatsPanel : UserControl
    {
        private readonly NumericUpDown _days = new NumericUpDown();
        private readonly ComboBox _printer = UiKit.MakeCombo(220);
        private readonly Button _load = UiKit.MakeButton("统计", 76);
        private readonly Button _export = UiKit.MakeButton("导出 CSV", 90);
        private readonly Label _summary = UiKit.MakeLabel("", 700);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _log = UiKit.MakeLog(110);

        private readonly List<Stat> _stats = new List<Stat>();

        private sealed class Stat
        {
            public string Printer = "";
            public int Jobs;
            public long Pages;
            public int Errors;
            public int NoPages;
        }

        public StatsPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            _days.Minimum = 1; _days.Maximum = 90; _days.Value = 7; _days.Width = 56;

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = 34;
            bar.WrapContents = true;
            bar.Controls.Add(UiKit.MakeLabel("最近", 34));
            bar.Controls.Add(_days);
            bar.Controls.Add(UiKit.MakeLabel("天", 18));
            bar.Controls.Add(UiKit.MakeLabel("队列", 34));
            bar.Controls.Add(_printer);
            bar.Controls.Add(_load);
            bar.Controls.Add(_export);

            UiKit.Column(_list, "队列", 300);
            UiKit.Column(_list, "作业次数（307）", 130);
            UiKit.Column(_list, "合计页数", 100);
            UiKit.Column(_list, "页数缺失的作业", 120);
            UiKit.Column(_list, "错误（842）", 100);
            UiKit.Column(_list, "平均每作业页数", 120);
            _list.Dock = DockStyle.Fill;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(_list);
            content.Controls.Add(_log);
            _log.Dock = DockStyle.Bottom;
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;
            content.Controls.Add(_summary);
            _summary.Dock = DockStyle.Top;
            _summary.Height = 24;

            Controls.Add(content);
            Controls.Add(bar);
            Controls.Add(Tip());

            _load.Click += delegate { Load2(); };
            _export.Click += delegate { DoExport(); };
            Load += delegate { FillPrinters(); };
        }

        private static Control Tip()
        {
            Label tip = new Label();
            tip.Dock = DockStyle.Bottom;
            tip.Height = 42;
            tip.ForeColor = UiKit.Muted;
            tip.Text = "说明：数据来自 PrintService/Operational（307 = 作业已交给端口，842 = 处理器报错），读该日志需要管理员权限。"
                + "页数优先取事件里的「页数 / Pages printed」，取不到就记进「页数缺失」，不做估算 —— 统计里编数字比没有更糟。";
            return tip;
        }

        private void FillPrinters()
        {
            _printer.Items.Clear();
            _printer.Items.Add("（全部队列）");
            try
            {
                foreach (QueueProps q in Spooler.ListQueues()) _printer.Items.Add(q.Name);
            }
            catch { }
            _printer.SelectedIndex = 0;

            string err;
            int level = PrinterSystem.GetIntegrityLevel();
            if (level >= 0 && level < 0x2000)
            {
                err = "当前进程权限受限，读事件日志可能被拒；结论会退化成空表。";
                UiKit.Log(_log, err);
            }
        }

        private void Load2()
        {
            _list.Items.Clear();
            _stats.Clear();
            _summary.Text = "读取中…";

            int days = (int)_days.Value;
            string only = _printer.SelectedIndex > 0 ? (_printer.SelectedItem as string) : null;
            DateTime since = DateTime.Now.AddDays(-days);

            UiKit.RunAsync(this, _load, delegate
            {
                List<Stat> list = new List<Stat>();
                string message = "";
                try
                {
                    string xpath = "*[System[(EventID=307 or EventID=842) and TimeCreated[@SystemTime>='"
                        + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]";
                    EventLogQuery q = new EventLogQuery("Microsoft-Windows-PrintService/Operational", PathType.LogName, xpath);
                    using (EventLogReader r = new EventLogReader(q))
                    {
                        EventRecord rec;
                        int cap = 20000;
                        while ((rec = r.ReadEvent()) != null && cap-- > 0)
                        {
                            string msg = "";
                            try { msg = rec.FormatDescription() ?? ""; } catch { }
                            string printer = ExtractPrinter(msg);
                            if (only != null && !string.Equals(printer, only, StringComparison.OrdinalIgnoreCase)) continue;

                            Stat s = Find(list, printer);
                            if (rec.Id == 842) s.Errors++;
                            else
                            {
                                s.Jobs++;
                                long pages = ExtractPages(msg);
                                if (pages > 0) s.Pages += pages;
                                else s.NoPages++;
                            }
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    message = "读取被拒绝：需要管理员身份。可右键「以管理员身份运行」后再统计。";
                }
                catch (Exception ex)
                {
                    message = "读取失败：" + ex.Message;
                }

                UiKit.Invoke(this, delegate
                {
                    if (message.Length > 0)
                    {
                        _summary.Text = message;
                        _summary.ForeColor = UiKit.FailColor;
                        UiKit.Log(_log, message);
                        return;
                    }
                    _summary.ForeColor = UiKit.Muted;
                    _stats.AddRange(list);
                    list.Sort(delegate(Stat a, Stat b) { return b.Jobs.CompareTo(a.Jobs); });

                    int totalJobs = 0; long totalPages = 0; int totalErr = 0;
                    foreach (Stat s in list)
                    {
                        ListViewItem it = new ListViewItem(s.Printer.Length > 0 ? s.Printer : "（未识别队列）");
                        it.SubItems.Add(s.Jobs.ToString());
                        it.SubItems.Add(s.Pages.ToString());
                        it.SubItems.Add(s.NoPages.ToString());
                        it.SubItems.Add(s.Errors.ToString());
                        it.SubItems.Add(s.Jobs > 0 ? ((double)s.Pages / s.Jobs).ToString("0.0") : "");
                        if (s.Errors > 0) it.ForeColor = UiKit.WarnColor;
                        _list.Items.Add(it);
                        totalJobs += s.Jobs; totalPages += s.Pages; totalErr += s.Errors;
                    }
                    _summary.Text = "最近 " + days + " 天：作业 " + totalJobs + " 次、合计 " + totalPages
                        + " 页、错误 " + totalErr + " 次，共 " + list.Count + " 个队列有记录。";
                    if (list.Count == 0)
                        UiKit.Log(_log, "这段时间没有记录。可能确实没打印，也可能该日志被关闭/被清空。");
                });
            });
        }

        private static Stat Find(List<Stat> list, string printer)
        {
            foreach (Stat s in list) if (s.Printer == printer) return s;
            Stat n = new Stat();
            n.Printer = printer;
            list.Add(n);
            return n;
        }

        /// <summary>
        /// 事件正文里取队列名。英文是 "was printed on printer X"，中文是「在打印机 X 上被打印」。
        /// 取不到就返回空串，汇总时会单独列成「未识别队列」，不硬猜。
        /// </summary>
        private static string ExtractPrinter(string msg)
        {
            if (msg.Length == 0) return "";
            Match m = Regex.Match(msg, @"printer\s+([^\s,;]+)", RegexOptions.IgnoreCase);
            if (m.Success) return Trim(m.Groups[1].Value);
            m = Regex.Match(msg, @"打印机\s*[：:]?\s*([^\s,，;；]+)");
            if (m.Success) return Trim(m.Groups[1].Value);
            m = Regex.Match(msg, @"on\s+([^,;]+?)\s+was printed", RegexOptions.IgnoreCase);
            if (m.Success) return Trim(m.Groups[1].Value);
            return "";
        }

        private static string Trim(string s)
        {
            if (s == null) return "";
            return s.Trim().Trim('"', '\'', '。', '，', '.');
        }

        /// <summary>页数：英文 "Pages printed: 12"，中文「页数: 12」/「打印页数：12」。取不到返回 -1。</summary>
        private static long ExtractPages(string msg)
        {
            Match m = Regex.Match(msg, @"Pages?\s+printed\s*[:：]\s*(\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return ParseLong(m.Groups[1].Value);
            m = Regex.Match(msg, @"打印页数\s*[:：]\s*(\d+)");
            if (m.Success) return ParseLong(m.Groups[1].Value);
            m = Regex.Match(msg, @"页数\s*[:：]\s*(\d+)");
            if (m.Success) return ParseLong(m.Groups[1].Value);
            return -1;
        }

        private static long ParseLong(string s)
        {
            long v;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        private void DoExport()
        {
            if (_stats.Count == 0) { UiKit.Tip("还没有统计结果，先点「统计」。"); return; }
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.Filter = "CSV|*.csv";
            dlg.FileName = "print-stats-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("队列,作业次数,合计页数,页数缺失,错误842,平均每作业页数");
                foreach (Stat s in _stats)
                {
                    sb.AppendLine(Csv(s.Printer) + "," + s.Jobs + "," + s.Pages + "," + s.NoPages + "," + s.Errors
                        + "," + (s.Jobs > 0 ? ((double)s.Pages / s.Jobs).ToString("0.0", CultureInfo.InvariantCulture) : ""));
                }
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                UiKit.Log(_log, "已导出：" + dlg.FileName);
            }
            catch (Exception ex) { UiKit.Bad("导出失败：" + ex.Message); }
        }

        private static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOf(',') < 0 && s.IndexOf('"') < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
