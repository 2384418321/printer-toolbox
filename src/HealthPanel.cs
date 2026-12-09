using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>耗材与设备健康：IPP（标准）+ SNMP（厂商扩展）双通道，谁有数据用谁，读不到就写未知。</summary>
    internal sealed class HealthPanel : UserControl
    {
        private ComboBox _ip;
        private TextBox _community;
        private CheckBox _useSnmp;
        private CheckBox _useIpp;
        private NumericUpDown _ippTimeout;
        private NumericUpDown _snmpTimeout;
        private Button _probe;
        private Button _probeIpp;
        private Button _probeSnmp;
        private Button _import;
        private Button _export;
        private ListView _supplies;
        private ListView _facts;
        private TextBox _log;
        private Label _verdict;
        private DeviceHealth _last;
        private readonly List<DeviceHealth> _history = new List<DeviceHealth>();

        public HealthPanel()
        {
            Dock = DockStyle.Fill;
            BuildUi();
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(8);
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = false;
            bar.FlowDirection = FlowDirection.LeftToRight;
            bar.Font = UiKit.UiFont;

            bar.Controls.Add(UiKit.MakeLabel("设备 IP", 56));
            _ip = UiKit.MakeCombo(150);
            bar.Controls.Add(_ip);

            _probe = UiKit.MakeButton("探测（IPP+SNMP）", 132);
            _probe.Click += delegate { StartProbe(true, true); };
            bar.Controls.Add(_probe);

            _probeIpp = UiKit.MakeButton("只读 IPP", 86);
            _probeIpp.Click += delegate { StartProbe(true, false); };
            bar.Controls.Add(_probeIpp);

            _probeSnmp = UiKit.MakeButton("只读 SNMP", 90);
            _probeSnmp.Click += delegate { StartProbe(false, true); };
            bar.Controls.Add(_probeSnmp);

            bar.Controls.Add(UiKit.MakeLabel("community", 72));
            _community = UiKit.MakeText(90);
            _community.Text = "public";
            bar.Controls.Add(_community);

            _useIpp = UiKit.MakeCheck("IPP", true);
            bar.Controls.Add(_useIpp);
            _useSnmp = UiKit.MakeCheck("SNMP", true);
            bar.Controls.Add(_useSnmp);

            bar.Controls.Add(UiKit.MakeLabel("IPP 超时 ms", 78));
            _ippTimeout = new NumericUpDown();
            _ippTimeout.Minimum = 300;
            _ippTimeout.Maximum = 30000;
            _ippTimeout.Increment = 500;
            _ippTimeout.Value = 3000;
            _ippTimeout.Width = 70;
            _ippTimeout.Font = UiKit.UiFont;
            bar.Controls.Add(_ippTimeout);

            bar.Controls.Add(UiKit.MakeLabel("SNMP 超时 ms", 84));
            _snmpTimeout = new NumericUpDown();
            _snmpTimeout.Minimum = 200;
            _snmpTimeout.Maximum = 10000;
            _snmpTimeout.Increment = 200;
            _snmpTimeout.Value = 1200;
            _snmpTimeout.Width = 70;
            _snmpTimeout.Font = UiKit.UiFont;
            bar.Controls.Add(_snmpTimeout);

            _import = UiKit.MakeButton("从队列导入", 96);
            _import.Click += delegate { ImportFromQueues(); };
            bar.Controls.Add(_import);

            _export = UiKit.MakeButton("导出报告", 86);
            _export.Click += delegate { Export(); };
            bar.Controls.Add(_export);

            bar.WrapContents = true;
            root.Controls.Add(bar, 0, 0);

            _verdict = new Label();
            _verdict.Dock = DockStyle.Fill;
            _verdict.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            _verdict.TextAlign = ContentAlignment.MiddleLeft;
            _verdict.Text = "选一台设备，点「探测」。IPP 给标准状态与墨量，SNMP 给厂商扩展（页数、控制台提示）。";
            root.Controls.Add(_verdict, 0, 1);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = 6;
            split.SplitterDistance = 430;

            _supplies = UiKit.MakeList();
            UiKit.Column(_supplies, "耗材", 180);
            UiKit.Column(_supplies, "颜色", 66);
            UiKit.Column(_supplies, "剩余", 70);
            UiKit.Column(_supplies, "来源", 76);
            UiKit.Column(_supplies, "状态", 90);
            split.Panel1.Controls.Add(_supplies);

            _facts = UiKit.MakeList();
            UiKit.Column(_facts, "项目", 190);
            UiKit.Column(_facts, "值", 380);
            split.Panel2.Controls.Add(_facts);

            root.Controls.Add(split, 0, 2);

            _log = UiKit.MakeLog(110);
            root.Controls.Add(_log, 0, 3);

            Controls.Add(root);
        }

        private void ImportFromQueues()
        {
            List<PrinterInfo> printers = PrinterSystem.GetPrinters();
            Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _ip.Items.Clear();
            foreach (PrinterInfo p in printers)
            {
                PortInfo pi;
                if (p.PortName == null || !ports.TryGetValue(p.PortName, out pi)) continue;
                string host = PrinterSystem.ResolveAddress(pi.HostAddress);
                if (string.IsNullOrEmpty(host) || !seen.Add(host)) continue;
                _ip.Items.Add(host);
            }
            if (_ip.Items.Count > 0)
            {
                _ip.Text = _ip.Items[0].ToString();
                UiKit.Log(_log, "从队列导入 " + _ip.Items.Count + " 个设备地址。");
            }
            else UiKit.Log(_log, "队列里没有带网络地址的打印机。");
        }

        private string TargetIp()
        {
            string ip = _ip.Text == null ? "" : _ip.Text.Trim();
            if (ip.Length == 0)
            {
                UiKit.Bad("先填设备 IP（可以点「从队列导入」）。");
                return "";
            }
            return ip;
        }

        private void StartProbe(bool doIpp, bool doSnmp)
        {
            string ip = TargetIp();
            if (ip.Length == 0) return;
            if (!doIpp && !doSnmp) doIpp = true;
            int ippMs = (int)_ippTimeout.Value;
            int snmpMs = (int)_snmpTimeout.Value;
            string community = _community.Text.Trim();
            if (community.Length == 0) community = "public";
            UiKit.Log(_log, "开始探测 " + ip + "（IPP=" + doIpp + "，SNMP=" + doSnmp + "）…");

            UiKit.RunAsync(this, _probe, delegate()
            {
                DeviceHealth h = DeviceProbe.Probe(ip, "/ipp/print", community, ippMs, snmpMs, doSnmp && _useSnmp.Checked);
                if (!doIpp)
                {
                    // 只读 SNMP：把 IPP 那半段清掉，避免展示成「IPP 探测过」
                    h.IppState = -1;
                    h.Notes.Add("（本次只读 SNMP）");
                }
                UiKit.Invoke(this, delegate() { ShowHealth(h); });
            });
        }

        private void ShowHealth(DeviceHealth h)
        {
            _last = h;
            _history.Add(h);

            _supplies.BeginUpdate();
            _supplies.Items.Clear();
            foreach (Supply s in h.Supplies)
            {
                ListViewItem it = new ListViewItem(s.Name);
                it.SubItems.Add(UiKit.OrDash(s.Color));
                it.SubItems.Add(s.PercentText);
                it.SubItems.Add(s.Source);
                string state = s.IsEmpty ? "无墨/用完" : (s.IsLow ? "偏低" : (s.Unknown ? "未知" : "正常"));
                it.SubItems.Add(state);
                if (s.IsEmpty) it.ForeColor = UiKit.FailColor;
                else if (s.IsLow) it.ForeColor = UiKit.WarnColor;
                else if (s.Unknown) it.ForeColor = UiKit.Muted;
                _supplies.Items.Add(it);
            }
            _supplies.EndUpdate();

            List<string[]> facts = new List<string[]>();
            Add(facts, "IP", h.Ip);
            Add(facts, "名称", h.Name);
            Add(facts, "型号", h.Model);
            Add(facts, "序列号", h.Serial);
            Add(facts, "UUID", h.Uuid);
            Add(facts, "位置", h.Location);
            Add(facts, "IPP 状态", h.IppOk ? h.StateText : "（未探测/不可达）");
            Add(facts, "状态原因", h.StateReasons);
            Add(facts, "状态消息", h.StateMessage);
            Add(facts, "接受新作业", h.Accepting ? "是" : "否");
            Add(facts, "排队作业数", h.QueuedJobs >= 0 ? h.QueuedJobs.ToString() : "");
            Add(facts, "支持格式", h.FormatsText);
            Add(facts, "支持作业操作", JoinOps(h.Operations));
            Add(facts, "双面", JoinList(h.Sides));
            Add(facts, "颜色模式", JoinList(h.ColorModes));
            Add(facts, "打印质量", JoinList(h.Qualities));
            Add(facts, "可用介质", JoinList(h.MediaReady));
            Add(facts, "总页数", h.PageCount > 0 ? h.PageCount.ToString() : "");
            Add(facts, "在线时长", h.SnmpUpTime ?? "");
            Add(facts, "SNMP 型号", h.SnmpName);
            Add(facts, "SNMP 状态", h.SnmpStatus);
            Add(facts, "控制台提示", JoinList(h.ConsoleLines));
            Add(facts, "IPP 耗时", h.IppElapsedMs + " ms");
            Add(facts, "SNMP 耗时", h.SnmpElapsedMs + " ms");
            Add(facts, "备注", JoinList(h.Notes));
            Add(facts, "错误", h.Error);

            _facts.BeginUpdate();
            _facts.Items.Clear();
            foreach (string[] kv in facts)
            {
                if (string.IsNullOrEmpty(kv[1])) continue;
                ListViewItem it = new ListViewItem(kv[0]);
                it.SubItems.Add(kv[1]);
                _facts.Items.Add(it);
            }
            _facts.EndUpdate();

            _verdict.Text = h.Verdict;
            if (h.Level >= 2) _verdict.ForeColor = UiKit.FailColor;
            else if (h.Level == 1) _verdict.ForeColor = UiKit.WarnColor;
            else if (h.IppOk || h.SnmpStatus != null) _verdict.ForeColor = UiKit.OkColor;
            else _verdict.ForeColor = UiKit.Muted;
            UiKit.Log(_log, h.Ip + "：" + h.Verdict);
            if (!string.IsNullOrEmpty(h.Error)) UiKit.Log(_log, "  错误：" + h.Error);
            if (h.Notes != null && h.Notes.Count > 0) UiKit.Log(_log, "  备注：" + string.Join("；", h.Notes.ToArray()));
        }

        private static string JoinList(List<string> items)
        {
            if (items == null || items.Count == 0) return "";
            return string.Join("、", items.ToArray());
        }

        private static string JoinOps(List<int> ops)
        {
            if (ops == null || ops.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            foreach (int op in ops)
            {
                if (sb.Length > 0) sb.Append('、');
                sb.Append("0x").Append(op.ToString("X4"));
            }
            return sb.ToString();
        }

        private static void Add(List<string[]> list, string key, string value)
        {
            list.Add(new string[] { key, value ?? "" });
        }

        private void Export()
        {
            if (_last == null)
            {
                UiKit.Bad("还没有探测结果。");
                return;
            }
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "报告 (*.html)|*.html|文本 (*.txt)|*.txt|JSON (*.json)|*.json";
                dlg.FileName = "printer-health-" + _last.Ip.Replace('.', '_') + "-"
                    + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".html";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string path = dlg.FileName;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".json") File.WriteAllText(path, DiagReport.HealthJson(_last, true), Encoding.UTF8);
                    else if (ext == ".txt") File.WriteAllText(path, DiagReport.HealthText(_last, true), Encoding.UTF8);
                    else File.WriteAllText(path, DiagReport.HealthHtml(_last, true), Encoding.UTF8);
                    UiKit.Log(_log, "已导出：" + path);
                }
                catch (Exception ex)
                {
                    UiKit.Bad("导出失败：" + ex.Message);
                }
            }
        }
    }
}
