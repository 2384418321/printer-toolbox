using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 局域网打印机发现：按网段并发探测 9100 / 631 / 515 / 80，命中的再用 SNMP 读型号。
    /// 用于「新买的机器、只知道在哪个网段、不知道 IP」的场景。
    /// </summary>
    internal sealed class ScanPanel : UserControl
    {
        private readonly TextBox _subnet = UiKit.MakeText(120);
        private readonly NumericUpDown _from = new NumericUpDown();
        private readonly NumericUpDown _to = new NumericUpDown();
        private readonly NumericUpDown _timeout = new NumericUpDown();
        private readonly TextBox _community = UiKit.MakeText(80);
        private readonly Button _scan = UiKit.MakeButton("开始扫描", 90);
        private readonly Button _stop = UiKit.MakeButton("停止", 70);
        private readonly Button _useIp = UiKit.MakeButton("复制 IP", 80);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _log = UiKit.MakeLog(90);
        private volatile bool _abort;

        public ScanPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            _subnet.Text = LocalPrefix();
            _from.Minimum = 1; _from.Maximum = 254; _from.Value = 1; _from.Width = 56;
            _to.Minimum = 1; _to.Maximum = 254; _to.Value = 254; _to.Width = 56;
            _timeout.Minimum = 100; _timeout.Maximum = 3000; _timeout.Value = 350; _timeout.Increment = 50; _timeout.Width = 64;
            _community.Text = "public";

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 34;
            top.WrapContents = false;
            top.Controls.Add(UiKit.MakeLabel("网段", 34));
            top.Controls.Add(_subnet);
            top.Controls.Add(UiKit.MakeLabel(".", 12));
            top.Controls.Add(_from);
            top.Controls.Add(UiKit.MakeLabel("—", 12));
            top.Controls.Add(_to);
            top.Controls.Add(UiKit.MakeLabel("超时(ms)", 56));
            top.Controls.Add(_timeout);
            top.Controls.Add(UiKit.MakeLabel("团体名", 44));
            top.Controls.Add(_community);
            top.Controls.Add(_scan);
            top.Controls.Add(_stop);
            top.Controls.Add(_useIp);

            UiKit.Column(_list, "IP", 120);
            UiKit.Column(_list, "型号 / 系统描述", 340);
            UiKit.Column(_list, "9100", 56);
            UiKit.Column(_list, "631", 56);
            UiKit.Column(_list, "515", 56);
            UiKit.Column(_list, "80", 56);
            UiKit.Column(_list, "耗时", 70);
            _list.Dock = DockStyle.Fill;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(_list);
            content.Controls.Add(_log);
            _log.Dock = DockStyle.Bottom;
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Height = 90;

            Controls.Add(content);
            Controls.Add(top);
            Controls.Add(BuildTip());

            _scan.Click += delegate { StartScan(); };
            _stop.Click += delegate { _abort = true; UiKit.Log(_log, "已请求停止…"); };
            _useIp.Click += delegate { CopySelectedIp(); };
            _list.DoubleClick += delegate { CopySelectedIp(); };
            _stop.Enabled = false;
        }

        private static Control BuildTip()
        {
            Label tip = new Label();
            tip.Dock = DockStyle.Bottom;
            tip.Height = 40;
            tip.ForeColor = UiKit.Muted;
            tip.Text = "说明：扫描只发 TCP 连接与只读 SNMP 查询，不写任何配置。9100/515 通说明能收 RAW，631 通说明支持 IPP。"
                + "网段取自本机第一个可用网卡，可手工改成别的网段（需要能路由到那边）。";
            return tip;
        }

        private static string LocalPrefix()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ua.Address)) continue;
                        byte[] b = ua.Address.GetAddressBytes();
                        return b[0] + "." + b[1] + "." + b[2];
                    }
                }
            }
            catch { }
            return "192.168.1";
        }

        private void CopySelectedIp()
        {
            if (_list.SelectedItems.Count == 0) return;
            try
            {
                Clipboard.SetText(_list.SelectedItems[0].Text);
                UiKit.Log(_log, "已复制：" + _list.SelectedItems[0].Text);
            }
            catch (Exception ex) { UiKit.Log(_log, "复制失败：" + ex.Message); }
        }

        private void StartScan()
        {
            _abort = false;
            _list.Items.Clear();
            _log.Clear();

            string prefix = _subnet.Text.Trim().TrimEnd('.');
            int from = (int)_from.Value;
            int to = (int)_to.Value;
            if (to < from) { int t = from; from = to; to = t; }
            int timeout = (int)_timeout.Value;
            string community = _community.Text.Trim();
            if (community.Length == 0) community = "public";

            List<string> targets = new List<string>();
            for (int i = from; i <= to; i++) targets.Add(prefix + "." + i);

            _stop.Enabled = true;
            UiKit.Log(_log, "开始扫描 " + prefix + "." + from + " — " + prefix + "." + to
                + "（" + targets.Count + " 个地址，超时 " + timeout + "ms）");

            UiKit.RunAsync(this, _scan, delegate
            {
                DateTime t0 = DateTime.Now;
                int found = 0;
                int workers = Math.Min(64, Math.Max(8, Environment.ProcessorCount * 8));
                int next = -1;
                object gate = new object();
                List<Thread> threads = new List<Thread>();

                for (int w = 0; w < workers; w++)
                {
                    Thread th = new Thread(delegate()
                    {
                        while (true)
                        {
                            int idx;
                            lock (gate)
                            {
                                next++;
                                idx = next;
                            }
                            if (idx >= targets.Count || _abort) return;
                            string ip = targets[idx];
                            ScanOne(ip, timeout, community, ref found);
                        }
                    });
                    th.IsBackground = true;
                    threads.Add(th);
                    th.Start();
                }
                foreach (Thread th in threads) th.Join();

                double sec = (DateTime.Now - t0).TotalSeconds;
                UiKit.Invoke(this, delegate
                {
                    _stop.Enabled = false;
                    UiKit.Log(_log, "扫描结束：命中 " + found + " 台，用时 " + sec.ToString("0.0") + " 秒"
                        + (_abort ? "（已中断）" : ""));
                });
            });
        }

        private void ScanOne(string ip, int timeout, string community, ref int found)
        {
            bool p9100 = TcpOpen(ip, 9100, timeout);
            bool p631 = TcpOpen(ip, 631, timeout);
            bool p515 = TcpOpen(ip, 515, timeout);
            bool p80 = TcpOpen(ip, 80, timeout);
            if (!p9100 && !p631 && !p515 && !p80) return;

            string descr = "";
            long ms = 0;
            DateTime t0 = DateTime.Now;
            try
            {
                string d;
                if (Snmp.Probe(ip, community, 900, out d)) descr = (d ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            }
            catch { }
            ms = (long)(DateTime.Now - t0).TotalMilliseconds;

            // 只有像打印机的才报：9100/515 通，或 631 通，或 SNMP 描述里含 print
            bool looksPrinter = p9100 || p515 || p631
                || descr.ToLowerInvariant().Contains("print")
                || descr.ToLowerInvariant().Contains("jet")
                || descr.ToLowerInvariant().Contains("laser");
            if (!looksPrinter && !p80) return;

            Interlocked.Increment(ref found);
            if (descr.Length > 120) descr = descr.Substring(0, 120) + "…";

            UiKit.Invoke(this, delegate
            {
                ListViewItem it = new ListViewItem(ip);
                it.SubItems.Add(descr.Length > 0 ? descr : (looksPrinter ? "（无 SNMP，但端口像打印机）" : "（仅 80 端口）"));
                it.SubItems.Add(p9100 ? "通" : "");
                it.SubItems.Add(p631 ? "通" : "");
                it.SubItems.Add(p515 ? "通" : "");
                it.SubItems.Add(p80 ? "通" : "");
                it.SubItems.Add(ms > 0 ? ms + " ms" : "");
                if (looksPrinter) it.ForeColor = UiKit.OkColor;
                _list.Items.Add(it);
            });
        }

        private static bool TcpOpen(string ip, int port, int timeoutMs)
        {
            TcpClient c = new TcpClient();
            try
            {
                c.SendTimeout = timeoutMs;
                IAsyncResult ar = c.BeginConnect(ip, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                c.EndConnect(ar);
                return c.Connected;
            }
            catch { return false; }
            finally { try { c.Close(); } catch { } }
        }
    }
}
