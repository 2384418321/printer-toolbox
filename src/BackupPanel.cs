using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 配置备份 / 迁移：把本机全部队列（名称、驱动、端口、地址）导成一份分号分隔的清单，
    /// 换机器或重装系统后可据此补建队列；也支持拿备份和现状做对照，找出缺了哪些。
    /// </summary>
    internal sealed class BackupPanel : UserControl
    {
        private const string Header = "队列名;驱动;端口;地址;端口号;默认";

        private readonly Button _export = UiKit.MakeButton("导出清单", 100);
        private readonly Button _import = UiKit.MakeButton("从清单补建", 110);
        private readonly Button _compare = UiKit.MakeButton("与现状对照", 110);
        private readonly Button _openDir = UiKit.MakeButton("打开文件位置", 110);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _log = UiKit.MakeLog(150);
        private string _lastFile = "";

        public BackupPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 34;
            top.WrapContents = false;
            top.Controls.Add(_export);
            top.Controls.Add(_import);
            top.Controls.Add(_compare);
            top.Controls.Add(_openDir);

            UiKit.Column(_list, "队列名", 260);
            UiKit.Column(_list, "驱动", 320);
            UiKit.Column(_list, "端口", 150);
            UiKit.Column(_list, "地址", 150);
            UiKit.Column(_list, "类型", 70);
            UiKit.Column(_list, "默认", 60);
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

            _export.Click += delegate { DoExport(); };
            _import.Click += delegate { DoImport(); };
            _compare.Click += delegate { DoCompare(); };
            _openDir.Click += delegate { OpenDir(); };

            Load += delegate { Reload(); };
        }

        private static Control Tip()
        {
            Label tip = new Label();
            tip.Dock = DockStyle.Bottom;
            tip.Height = 42;
            tip.ForeColor = UiKit.Muted;
            tip.Text = "清单是纯文本（分号分隔），一行一台打印机，可以用记事本改。「从清单补建」只补本机缺的队列，"
                + "已存在的跳过；补建时若端口不存在会先建端口。驱动名要和本机已装的驱动一致，否则会失败并提示。"
                + "换机器前先在旧机导出，把文件带到新机再补建。";
            return tip;
        }

        private void OpenDir()
        {
            if (_lastFile.Length == 0) { UiKit.Tip("还没有导出过清单。"); return; }
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + _lastFile + "\""); }
            catch (Exception ex) { UiKit.Log(_log, "打不开：" + ex.Message); }
        }

        private void Reload()
        {
            _list.Items.Clear();
            Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
            List<PrinterInfo> printers = PrinterSystem.GetPrinters();
            foreach (PrinterInfo p in printers)
            {
                PortInfo pi = ports.ContainsKey(p.PortName) ? ports[p.PortName] : null;
                ListViewItem it = new ListViewItem(p.Name);
                it.SubItems.Add(p.DriverName);
                it.SubItems.Add(p.PortName);
                it.SubItems.Add(pi != null ? pi.HostAddress : "");
                it.SubItems.Add(pi != null && pi.IsTcp ? "TCP/IP" : "其他");
                it.SubItems.Add(p.IsDefault ? "是" : "");
                _list.Items.Add(it);
            }
            UiKit.Log(_log, "本机当前 " + printers.Count + " 个队列。");
        }

        private void DoExport()
        {
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.Filter = "打印机清单|*.csv;*.txt";
            dlg.FileName = "printers-" + Environment.MachineName + "-" + DateTime.Now.ToString("yyyyMMdd") + ".csv";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
            List<PrinterInfo> printers = PrinterSystem.GetPrinters();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 打印机清单 导出时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("# 计算机 " + Environment.MachineName);
            sb.AppendLine("# 格式：" + Header);
            sb.AppendLine(Header);
            foreach (PrinterInfo p in printers)
            {
                PortInfo pi = ports.ContainsKey(p.PortName) ? ports[p.PortName] : null;
                sb.AppendLine(Esc(p.Name) + ";" + Esc(p.DriverName) + ";" + Esc(p.PortName) + ";"
                    + Esc(pi != null ? pi.HostAddress : "") + ";" + (pi != null ? pi.PortNumber.ToString() : "9100")
                    + ";" + (p.IsDefault ? "1" : "0"));
            }
            try
            {
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                _lastFile = dlg.FileName;
                UiKit.Log(_log, "已导出 " + printers.Count + " 个队列：" + dlg.FileName);
            }
            catch (Exception ex) { UiKit.Bad("导出失败：" + ex.Message); }
        }

        private void DoCompare()
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Filter = "打印机清单|*.csv;*.txt";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string err;
            List<Row> rows = ReadRows(dlg.FileName, out err);
            if (rows.Count == 0)
            {
                UiKit.Bad("读不到有效行：" + err);
                return;
            }

            Dictionary<string, PrinterInfo> have = new Dictionary<string, PrinterInfo>();
            foreach (PrinterInfo p in PrinterSystem.GetPrinters()) have[p.Name] = p;

            int missing = 0;
            int diff = 0;
            StringBuilder sb = new StringBuilder();
            foreach (Row r in rows)
            {
                if (!have.ContainsKey(r.Name))
                {
                    missing++;
                    sb.AppendLine("缺少：" + r.Name + "（驱动 " + r.Driver + "，地址 " + r.Host + "）");
                    continue;
                }
                PrinterInfo p = have[r.Name];
                if (p.DriverName != r.Driver || p.PortName != r.Port)
                {
                    diff++;
                    sb.AppendLine("不一致：" + r.Name + " 本机=(" + p.DriverName + " / " + p.PortName
                        + ") 清单=(" + r.Driver + " / " + r.Port + ")");
                }
            }
            _log.Text = sb.Length > 0 ? sb.ToString() : "清单里的队列本机都有，且驱动与端口一致。" + Environment.NewLine;
            UiKit.Log(_log, "对照完成：清单 " + rows.Count + " 条，缺 " + missing + "，不一致 " + diff + "。");
        }

        private void DoImport()
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Filter = "打印机清单|*.csv;*.txt";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string err2;
            List<Row> rows = ReadRows(dlg.FileName, out err2);
            if (rows.Count == 0) { UiKit.Bad("读不到有效行：" + err2); return; }

            List<string> drivers = PrinterSystem.GetPrinterDrivers();
            int added = 0, skipped = 0;
            List<string> failed = new List<string>();

            foreach (Row r in rows)
            {
                if (PrinterSystem.PrinterExists(r.Name)) { skipped++; continue; }

                // 驱动必须本机已装
                bool driverOk = false;
                foreach (string d in drivers)
                {
                    if (string.Equals(d, r.Driver, StringComparison.OrdinalIgnoreCase)) { driverOk = true; break; }
                }
                if (!driverOk) { failed.Add(r.Name + "：本机没有驱动「" + r.Driver + "」"); continue; }

                // 端口：不存在就先建
                string portName = r.Port;
                if (r.Host.Length > 0) portName = "IP_" + r.Host;
                if (!PrinterSystem.PortExists(portName))
                {
                    int portNo = r.PortNumber > 0 ? r.PortNumber : 9100;
                    if (!PrinterSystem.CreateTcpPort(portName, r.Host, portNo))
                    {
                        failed.Add(r.Name + "：建端口失败 " + portName);
                        continue;
                    }
                }

                string msg;
                if (PrinterSystem.CreateQueue(r.Name, r.Driver, portName, out msg))
                {
                    added++;
                    if (r.IsDefault)
                    {
                        string e2;
                        PrinterSystem.SetDefaultPrinter(r.Name, out e2);
                    }
                }
                else
                {
                    failed.Add(r.Name + "：" + msg);
                }
            }

            UiKit.Log(_log, "补建完成：新增 " + added + "，跳过已存在 " + skipped + "，失败 " + failed.Count + "。");
            foreach (string f in failed) UiKit.Log(_log, "  ✗ " + f);
            if (failed.Count > 0)
                UiKit.Log(_log, "提示：驱动缺失可以先用「驱动检测」页在线找驱动装好，再回来补建。");
            Reload();
        }

        // ---- 记录结构 / CSV 读写 ----

        private sealed class Row
        {
            public string Name = "";
            public string Driver = "";
            public string Port = "";
            public string Host = "";
            public int PortNumber = 9100;
            public bool IsDefault;
        }

        private static List<Row> ReadRows(string path, out string error)
        {
            error = "";
            List<Row> rows = new List<Row>();
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception ex) { error = ex.Message; return rows; }

            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#")) continue;
                if (line.StartsWith("队列名")) continue;
                string[] f = Split(line);
                if (f.Length < 3) continue;
                Row r = new Row();
                r.Name = f[0];
                r.Driver = f[1];
                r.Port = f[2];
                r.Host = f.Length > 3 ? f[3] : "";
                int pn;
                if (f.Length > 4 && int.TryParse(f[4], out pn)) r.PortNumber = pn;
                r.IsDefault = f.Length > 5 && f[5] == "1";
                if (r.Name.Length > 0) rows.Add(r);
            }
            return rows;
        }

        private static string[] Split(string line)
        {
            List<string> parts = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else quoted = !quoted;
                }
                else if (c == ';' && !quoted)
                {
                    parts.Add(cur.ToString());
                    cur.Length = 0;
                }
                else cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts.ToArray();
        }

        private static string Esc(string s)
        {
            if (s == null) return "";
            if (s.IndexOf(';') < 0 && s.IndexOf('"') < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
