using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 打印测试台：往 Windows 队列真发一份测试页，然后用两道独立证据判断到底出没出纸——
    /// ① 设备页数计数器（@PJL INFO PAGECOUNT 前后差）② PrintService 事件 307。
    /// 这两条都不依赖「spooler 说成功」，因为那正是本项目要解决的那个假成功。
    /// </summary>
    internal sealed class TestPrintPanel : UserControl
    {
        private readonly ComboBox _queue = UiKit.MakeCombo(260);
        private readonly TextBox _ip = UiKit.MakeText(130);
        private readonly NumericUpDown _wait = new NumericUpDown();
        private readonly Button _refresh = UiKit.MakeButton("刷新队列", 86);
        private readonly Button _test = UiKit.MakeButton("打印测试页", 100);
        private readonly Button _stop = UiKit.MakeButton("停止", 70);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _log = UiKit.MakeLog(170);
        private volatile bool _abort;

        public TestPrintPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            _wait.Minimum = 10; _wait.Maximum = 180; _wait.Value = 60; _wait.Increment = 5; _wait.Width = 64;

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = 34;
            bar.WrapContents = true;
            bar.Controls.Add(UiKit.MakeLabel("队列", 34));
            bar.Controls.Add(_queue);
            bar.Controls.Add(UiKit.MakeLabel("设备 IP", 54));
            bar.Controls.Add(_ip);
            bar.Controls.Add(UiKit.MakeLabel("等多久(秒)", 62));
            bar.Controls.Add(_wait);
            bar.Controls.Add(_refresh);
            bar.Controls.Add(_test);
            bar.Controls.Add(_stop);

            UiKit.Column(_list, "时间", 80);
            UiKit.Column(_list, "检查项", 150);
            UiKit.Column(_list, "结果", 460);
            UiKit.Column(_list, "结论", 260);
            _list.Dock = DockStyle.Fill;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(_list);
            content.Controls.Add(_log);
            _log.Dock = DockStyle.Bottom;
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;

            Controls.Add(content);
            Controls.Add(bar);
            Controls.Add(Tip());

            _refresh.Click += delegate { ReloadQueues(); };
            _queue.SelectedIndexChanged += delegate { PickIpFromQueue(); };
            _test.Click += delegate { RunTest(); };
            _stop.Click += delegate { _abort = true; UiKit.Log(_log, "已请求停止（已发的作业无法撤回）。"); };
            _stop.Enabled = false;

            Load += delegate { ReloadQueues(); };
        }

        private static Control Tip()
        {
            Label tip = new Label();
            tip.Dock = DockStyle.Bottom;
            tip.Height = 44;
            tip.ForeColor = UiKit.Muted;
            tip.Text = "说明：本页会真的打一张测试页（耗纸耗墨，故不默认自动跑）。判断出纸靠两道独立证据：设备页数计数器前后差、"
                + "PrintService 事件 307。spooler 报「已打印」不代表出纸 —— 只有页数真的涨了才算。设备 IP 留空则跳过页数校验，只看事件。";
            return tip;
        }

        private void ReloadQueues()
        {
            _queue.Items.Clear();
            foreach (QueueProps q in Spooler.ListQueues()) _queue.Items.Add(q.Name);
            if (_queue.Items.Count > 0) _queue.SelectedIndex = 0;
            UiKit.Log(_log, "读到 " + _queue.Items.Count + " 个队列。");
        }

        private void PickIpFromQueue()
        {
            string name = _queue.SelectedItem as string;
            if (name == null) return;
            try
            {
                QueueProps q = Spooler.GetQueue(name);
                if (q == null) return;
                Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
                if (ports.ContainsKey(q.PortName))
                {
                    PortInfo pi = ports[q.PortName];
                    _ip.Text = pi.HostAddress ?? "";
                }
                else _ip.Text = "";
            }
            catch { }
        }

        private void Row(string item, string result, string verdict, Color color)
        {
            ListViewItem it = new ListViewItem(DateTime.Now.ToString("HH:mm:ss"));
            it.SubItems.Add(item);
            it.SubItems.Add(result);
            it.SubItems.Add(verdict);
            it.ForeColor = color;
            _list.Items.Add(it);
            _list.EnsureVisible(_list.Items.Count - 1);
        }

        private void RunTest()
        {
            string name = _queue.SelectedItem as string;
            if (name == null) { UiKit.Tip("先选一个队列。"); return; }

            _abort = false;
            _list.Items.Clear();
            _log.Clear();
            _test.Enabled = false;
            _stop.Enabled = true;

            string ip = _ip.Text.Trim();
            int waitSec = (int)_wait.Value;
            DateTime started = DateTime.Now;

            UiKit.RunAsync(this, _test, delegate
            {
                UiKit.Invoke(this, delegate { Row("准备", "队列 " + name + "，设备 " + (ip.Length > 0 ? ip : "（未填，跳过页数）"), "", UiKit.Muted); });

                // 1) 打印前的页数
                long before = -1;
                if (ip.Length > 0)
                {
                    before = RawPrint.ReadPageCount(ip, 9100, 2000);
                    UiKit.Invoke(this, delegate
                    {
                        if (before < 0) Row("设备页数（前）", "读不到", "页数校验将跳过", UiKit.WarnColor);
                        else Row("设备页数（前）", before.ToString(), "", UiKit.Muted);
                    });
                }

                // 2) 发测试页（走 Windows 队列，用 printui 的 /k）
                string output;
                int rc = PrinterSystem.RunHidden("rundll32.exe",
                    "printui.dll,PrintUIEntry /k /n \"" + name + "\"", 20000, out output);
                UiKit.Invoke(this, delegate
                {
                    if (rc == 0) Row("发测试页", "printui /k 已返回成功", "", UiKit.OkColor);
                    else Row("发测试页", "printui 返回 " + rc + "（" + (output.Length > 60 ? output.Substring(0, 60) : output) + "）",
                        "队列可能拒绝接活，先看「队列与作业」", UiKit.FailColor);
                });

                // 3) 等事件与页数
                Thread.Sleep(3000);
                long after = -1;
                bool saw307 = false;
                DateTime deadline = DateTime.Now.AddSeconds(waitSec);
                while (DateTime.Now < deadline && !_abort)
                {
                    Thread.Sleep(2000);
                    if (ip.Length > 0)
                    {
                        long now = RawPrint.ReadPageCount(ip, 9100, 2000);
                        if (now >= 0) after = now;
                        if (before >= 0 && after > before) break;
                    }
                    if (!saw307) saw307 = RecentPrintedEvent(name, started);
                    if (saw307 && (ip.Length == 0 || after > before)) break;
                }
                if (!saw307) saw307 = RecentPrintedEvent(name, started);

                bool deltaUp = (before >= 0 && after > before);
                long delta = (before >= 0 && after > before) ? (after - before) : 0;

                UiKit.Invoke(this, delegate
                {
                    _test.Enabled = true;
                    _stop.Enabled = false;

                    Row("事件 307", saw307 ? "找到了" : "没找到",
                        saw307 ? "spooler 确实把数据交给了端口" : "数据根本没出队列，问题在队列/端口/驱动",
                        saw307 ? UiKit.OkColor : UiKit.FailColor);

                    if (ip.Length > 0 && before >= 0)
                    {
                        Row("设备页数（后）", after >= 0 ? after.ToString() : "读不到",
                            deltaUp ? "增加 " + delta + " 页" : "没有增加",
                            deltaUp ? UiKit.OkColor : UiKit.FailColor);
                    }

                    string verdict;
                    Color color;
                    if (deltaUp)
                    {
                        verdict = "真出纸了 —— 页数涨了 " + delta + " 页。";
                        color = UiKit.OkColor;
                    }
                    else if (saw307 && ip.Length > 0 && before >= 0)
                    {
                        verdict = "假成功：spooler 说交了端口，但设备页数没动。常见原因是驱动吐的语言设备不认，去「RAW 直发」或「驱动检测 → 判定兼容」查。";
                        color = UiKit.FailColor;
                    }
                    else if (saw307)
                    {
                        verdict = "已交给端口（未见页数增长：设备 IP 没填或读不到，请人工看是否出纸）。";
                        color = UiKit.WarnColor;
                    }
                    else
                    {
                        verdict = "连 307 都没有：作业没离开队列。先看「队列与作业」里作业状态和端口地址，再看「事件日志」里的 842。";
                        color = UiKit.FailColor;
                    }

                    ListViewItem it = new ListViewItem(DateTime.Now.ToString("HH:mm:ss"));
                    it.SubItems.Add("结论");
                    it.SubItems.Add(verdict);
                    it.SubItems.Add("");
                    it.ForeColor = color;
                    _list.Items.Add(it);
                    _list.EnsureVisible(_list.Items.Count - 1);
                    UiKit.Log(_log, verdict);
                });
            });
        }

        /// <summary>
        /// 从 PrintService/Operational 里找「本次开始之后、包含该队列名」的 307 事件。
        /// 需要管理员权限；读不到就返回 false（结论会退化成「没找到」，页面上已说明）。
        /// </summary>
        private static bool RecentPrintedEvent(string printerName, DateTime since)
        {
            try
            {
                string xpath = "*[System[(EventID=307) and TimeCreated[@SystemTime>='"
                    + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]";
                EventLogQuery q = new EventLogQuery("Microsoft-Windows-PrintService/Operational", PathType.LogName, xpath);
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord rec;
                    int guard = 0;
                    while ((rec = r.ReadEvent()) != null && guard++ < 50)
                    {
                        string msg = "";
                        try { msg = rec.FormatDescription() ?? ""; } catch { }
                        if (msg.IndexOf(printerName, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
