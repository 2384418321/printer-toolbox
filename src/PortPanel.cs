using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 端口管理：列出全部打印端口及其地址，支持「把端口整体改指到新 IP」（打印机换了地址时
    /// 一次改完所有挂在该端口上的队列）、删除端口、按端口新建队列。
    /// </summary>
    internal sealed class PortPanel : UserControl
    {
        private readonly Button _refresh = UiKit.MakeButton("刷新端口", 90);
        private readonly Button _rebind = UiKit.MakeButton("改指到新 IP", 110);
        private readonly Button _del = UiKit.MakeButton("删除端口", 90);
        private readonly Button _create = UiKit.MakeButton("按端口建队列", 110);
        private readonly Button _copy = UiKit.MakeButton("复制端口名", 100);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _log = UiKit.MakeLog(160);

        private readonly Dictionary<string, PortInfo> _ports = new Dictionary<string, PortInfo>();

        public PortPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 34;
            top.WrapContents = false;
            top.Controls.Add(_refresh);
            top.Controls.Add(_rebind);
            top.Controls.Add(_create);
            top.Controls.Add(_del);
            top.Controls.Add(_copy);

            UiKit.Column(_list, "端口名", 230);
            UiKit.Column(_list, "类型", 80);
            UiKit.Column(_list, "地址", 160);
            UiKit.Column(_list, "端口", 60);
            UiKit.Column(_list, "协议", 60);
            UiKit.Column(_list, "挂着几个队列", 110);
            UiKit.Column(_list, "队列名", 400);
            _list.Dock = DockStyle.Fill;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(_list);
            content.Controls.Add(_log);
            _log.Dock = DockStyle.Bottom;
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;

            Controls.Add(content);
            Controls.Add(top);
            Controls.Add(Tip());

            _refresh.Click += delegate { Reload(); };
            _rebind.Click += delegate { Rebind(); };
            _create.Click += delegate { CreateQueueOnPort(); };
            _del.Click += delegate { DeletePort(); };
            _copy.Click += delegate { CopyPortName(); };
            _list.DoubleClick += delegate { CopyPortName(); };
        }

        private static Control Tip()
        {
            Label tip = new Label();
            tip.Dock = DockStyle.Bottom;
            tip.Height = 40;
            tip.ForeColor = UiKit.Muted;
            tip.Text = "说明：打印机换 IP 后，不用一台台改队列——在本页把对应端口改指到新 IP 即可，挂在该端口上的队列自动跟着走。"
                + "「按端口建队列」会复用该端口并让你选驱动，适合把一台新机器加成本机队列。删除端口前会先检查是否还有队列在用它。";
            return tip;
        }

        public void Reload()
        {
            _list.Items.Clear();
            _ports.Clear();
            _log.Clear();

            Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
            List<QueueProps> queues = Spooler.ListQueues();

            // 端口 → 队列名
            Dictionary<string, List<string>> usage = new Dictionary<string, List<string>>();
            foreach (QueueProps q in queues)
            {
                string pn = q.PortName ?? "";
                if (!usage.ContainsKey(pn)) usage[pn] = new List<string>();
                usage[pn].Add(q.Name);
            }

            foreach (KeyValuePair<string, PortInfo> kv in ports)
            {
                PortInfo pi = kv.Value;
                _ports[pi.Name] = pi;
                ListViewItem it = new ListViewItem(pi.Name);
                it.SubItems.Add(pi.IsTcp ? "TCP/IP" : "本地/其他");
                it.SubItems.Add(pi.HostAddress ?? "");
                it.SubItems.Add(pi.IsTcp ? pi.PortNumber.ToString() : "");
                it.SubItems.Add(pi.IsTcp ? (pi.Protocol == 2 ? "LPR" : "RAW") : "");
                List<string> used = usage.ContainsKey(pi.Name) ? usage[pi.Name] : new List<string>();
                it.SubItems.Add(used.Count.ToString());
                it.SubItems.Add(string.Join("、", used.ToArray()));
                if (pi.IsTcp && pi.HostAddress.Length > 0) it.ForeColor = UiKit.OkColor;
                _list.Items.Add(it);
            }

            // 端口没被任何队列用到的，标红（孤儿端口）
            for (int i = 0; i < _list.Items.Count; i++)
            {
                if (_list.Items[i].SubItems[5].Text == "0") _list.Items[i].ForeColor = UiKit.WarnColor;
            }

            UiKit.Log(_log, "端口 " + _ports.Count + " 个，队列 " + queues.Count + " 个。橙色 = 没有队列在用。");
        }

        private PortInfo Selected()
        {
            if (_list.SelectedItems.Count == 0) return null;
            string name = _list.SelectedItems[0].Text;
            return _ports.ContainsKey(name) ? _ports[name] : null;
        }

        private void CopyPortName()
        {
            PortInfo pi = Selected();
            if (pi == null) { UiKit.Tip("先选一个端口。"); return; }
            try { Clipboard.SetText(pi.Name); UiKit.Log(_log, "已复制端口名：" + pi.Name); }
            catch (Exception ex) { UiKit.Log(_log, "复制失败：" + ex.Message); }
        }

        private void Rebind()
        {
            PortInfo pi = Selected();
            if (pi == null) { UiKit.Tip("先选一个端口。"); return; }
            if (!pi.IsTcp)
            {
                UiKit.Bad("这不是标准 TCP/IP 端口（可能是 WSD / USB / 本地端口），不能改 IP。");
                return;
            }

            string newIp = Input("把端口「" + pi.Name + "」改指到新的 IP\n（当前地址：" + pi.HostAddress + "，端口 " + pi.PortNumber + "）", "新 IP 地址", "");
            if (newIp == null) return;
            newIp = newIp.Trim();
            if (newIp.Length == 0) return;

            List<string> queues = PrinterSystem.PrintersOnPort(pi.Name);

            string portName = "IP_" + newIp;
            if (PrinterSystem.PortExists(portName) && portName != pi.Name)
            {
                // 已有同名端口：直接复用，把队列改挂过去
                string msg;
                bool okAll = true;
                foreach (string q in queues)
                {
                    PrinterSystem.SetPrinterPort(q, portName);
                    if (PrinterSystem.GetPrinterPort(q) != portName) okAll = false;
                }
                UiKit.Log(_log, (okAll ? "已把 " + queues.Count + " 个队列改挂到已有端口 " : "部分失败：尝试改挂到 ")
                    + portName + "。");
                Reload();
                return;
            }

            string address = PrinterSystem.ResolveAddress(newIp);
            if (address.Length == 0) address = newIp;

            if (!PrinterSystem.CreateTcpPort(portName, address, pi.PortNumber))
            {
                UiKit.Bad("创建端口失败：" + string.Join("；", PrinterSystem.LastPortLog.ToArray()));
                UiKit.Log(_log, "若提示权限不足，请用管理员身份重开本工具。");
                return;
            }

            bool allOk = true;
            foreach (string q in queues)
            {
                PrinterSystem.SetPrinterPort(q, portName);
                if (PrinterSystem.GetPrinterPort(q) != portName) allOk = false;
            }

            // 回读校验
            string readback = PrinterSystem.StandardPortHost(portName);
            UiKit.Log(_log, "新端口 " + portName + " → 回读地址：" + (readback.Length > 0 ? readback : "（空）")
                + "；改挂队列 " + queues.Count + " 个，" + (allOk ? "全部成功" : "有失败"));
            if (queues.Count > 0)
                UiKit.Log(_log, "提示：旧端口 " + pi.Name + " 仍然存在，确认新端口能出纸后可手工删除它。");
            Reload();
        }

        private void CreateQueueOnPort()
        {
            PortInfo pi = Selected();
            if (pi == null) { UiKit.Tip("先在列表里选一个端口（决定新队列走哪条路）。"); return; }

            List<string> drivers = PrinterSystem.GetPrinterDrivers();
            if (drivers.Count == 0) { UiKit.Bad("没有读到本机驱动列表。"); return; }
            drivers.Sort();

            string driver = Pick("选择驱动（会给新队列用这个驱动）", drivers, null);
            if (driver == null) return;

            string name = Input("新建队列的名称", "队列名", pi.Name + " - 队列");
            if (name == null) return;
            name = name.Trim();
            if (name.Length == 0) return;
            if (PrinterSystem.PrinterExists(name)) { UiKit.Bad("同名队列已存在：" + name); return; }

            string message;
            if (PrinterSystem.CreateQueue(name, driver, pi.Name, out message))
            {
                UiKit.Log(_log, "已创建队列：" + name + "（驱动 " + driver + "，端口 " + pi.Name + "）");
                UiKit.Log(_log, "建议接着用「设备体检」测一下能不能真出纸。");
            }
            else
            {
                UiKit.Bad("创建队列失败：" + message);
            }
            Reload();
        }

        private void DeletePort()
        {
            PortInfo pi = Selected();
            if (pi == null) { UiKit.Tip("先选一个端口。"); return; }

            List<string> queues = PrinterSystem.PrintersOnPort(pi.Name);
            if (queues.Count > 0)
            {
                UiKit.Bad("端口 " + pi.Name + " 上还挂着 " + queues.Count + " 个队列，先解绑再删："
                    + string.Join("、", queues.ToArray()));
                return;
            }
            if (MessageBox.Show(this, "确定删除端口 " + pi.Name + " 吗？", "删除端口",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            string message;
            if (PrinterSystem.DeleteTcpPort(pi.Name, out message))
                UiKit.Log(_log, "已删除端口：" + pi.Name);
            else
                UiKit.Bad("删除失败：" + message);
            Reload();
        }

        // ---- 简易输入/选择对话框 ----

        private string Input(string prompt, string caption, string defaultValue)
        {
            Form f = new Form();
            f.Text = caption;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MinimizeBox = false; f.MaximizeBox = false;
            f.Font = UiKit.UiFont;
            f.ClientSize = new Size(460, 150);

            Label lb = new Label();
            lb.Text = prompt;
            lb.SetBounds(14, 12, 430, 52);

            TextBox tb = new TextBox();
            tb.SetBounds(14, 68, 430, 26);
            tb.Text = defaultValue;

            Button ok = UiKit.MakeButton("确定", 80);
            ok.SetBounds(276, 106, 80, 30);
            ok.DialogResult = DialogResult.OK;

            Button cancel = UiKit.MakeButton("取消", 80);
            cancel.SetBounds(364, 106, 80, 30);
            cancel.DialogResult = DialogResult.Cancel;

            f.Controls.Add(lb);
            f.Controls.Add(tb);
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;

            return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
        }

        private string Pick(string prompt, List<string> items, string preselect)
        {
            Form f = new Form();
            f.Text = prompt;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MinimizeBox = false; f.MaximizeBox = false;
            f.Font = UiKit.UiFont;
            f.ClientSize = new Size(420, 300);

            ListBox lb = new ListBox();
            lb.SetBounds(12, 12, 396, 220);
            lb.Font = UiKit.UiFont;
            foreach (string s in items) lb.Items.Add(s);
            if (preselect != null)
            {
                int idx = items.IndexOf(preselect);
                if (idx >= 0) lb.SelectedIndex = idx;
            }

            Button ok = UiKit.MakeButton("确定", 80);
            ok.SetBounds(236, 244, 80, 30);
            ok.DialogResult = DialogResult.OK;

            Button cancel = UiKit.MakeButton("取消", 80);
            cancel.SetBounds(328, 244, 80, 30);
            cancel.DialogResult = DialogResult.Cancel;

            f.Controls.Add(lb);
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            lb.DoubleClick += delegate { f.DialogResult = DialogResult.OK; f.Close(); };

            if (f.ShowDialog(this) != DialogResult.OK) return null;
            return lb.SelectedItem as string;
        }
    }
}
