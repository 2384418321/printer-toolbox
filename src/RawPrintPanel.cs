using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>RAW 9100 直发：绕开 Windows 驱动，自己带 PJL 语言头把文件送到端口，再用页数差验证是否真出纸。</summary>
    internal sealed class RawPrintPanel : UserControl
    {
        private static readonly string[] LANGUAGES = new string[]
        {
            "自动（先问设备）", "JPEG", "PCLXL", "PCL5", "PCL3GUI", "PCLM", "RASTER", "URF", "TIFF", "PDF（多数设备不支持）"
        };

        private ComboBox _ip;
        private NumericUpDown _port;
        private ComboBox _language;
        private TextBox _file;
        private Button _pickFile;
        private Button _probeLang;
        private Button _send;
        private Button _sendRaw;
        private Button _pageCount;
        private TextBox _log;

        public RawPrintPanel()
        {
            Dock = DockStyle.Fill;
            BuildUi();
            ImportFromQueues();
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(8);
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = false;
            bar.Font = UiKit.UiFont;

            bar.Controls.Add(UiKit.MakeLabel("设备地址", 72));
            _ip = UiKit.MakeCombo(200);
            _ip.DropDownStyle = ComboBoxStyle.DropDownList;
            bar.Controls.Add(_ip);

            bar.Controls.Add(UiKit.MakeLabel("端口", 46));
            _port = new NumericUpDown();
            _port.Dock = DockStyle.Fill;
            _port.Minimum = 1;
            _port.Maximum = 65535;
            _port.Value = 9100;
            _port.Width = 66;
            bar.Controls.Add(_port);

            bar.Controls.Add(UiKit.MakeLabel("语言", 46));
            _language = UiKit.MakeCombo(150);
            _language.DropDownStyle = ComboBoxStyle.DropDownList;
            _language.Items.AddRange(LANGUAGES);
            _language.SelectedIndex = 0;
            bar.Controls.Add(_language);

            _probeLang = UiKit.MakeButton("读设备语言", 92);
            _probeLang.Click += delegate { ProbeLanguages(); };
            bar.Controls.Add(_probeLang);

            _pageCount = UiKit.MakeButton("读页数", 76);
            _pageCount.Click += delegate { ReadPageCount(); };
            bar.Controls.Add(_pageCount);

            root.Controls.Add(bar, 0, 0);

            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.Padding = new Padding(0, 6, 0, 6);
            _file = UiKit.MakeText(340);
            _file.ReadOnly = true;
            _file.Dock = DockStyle.Fill;
            _file.Text = "（选一个要直发的文件：JPEG 最稳，PDF 多数设备不吃）";
            p.Controls.Add(_file);

            _pickFile = UiKit.MakeButton("选文件", 76);
            _pickFile.Click += delegate { PickFile(); };
            p.Controls.Add(_pickFile);

            _send = UiKit.MakeButton("直发（带 PJL 头）", 130);
            _send.Click += delegate { Send(true); };
            p.Controls.Add(_send);

            _sendRaw = UiKit.MakeButton("裸发（不加头）", 110);
            _sendRaw.Click += delegate { Send(false); };
            p.Controls.Add(_sendRaw);

            root.Controls.Add(p, 0, 1);

            _log = UiKit.MakeLog(120);
            root.Controls.Add(_log, 0, 2);

            Controls.Add(root);
        }

        private void ImportFromQueues()
        {
            var list = new List<string>();
            try
            {
                List<PrinterInfo> printers = PrinterSystem.GetPrinters();
                Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
                foreach (PrinterInfo p in printers)
                {
                    PortInfo pi;
                    if (p.PortName != null && ports.TryGetValue(p.PortName, out pi))
                    {
                        string addr = PrinterSystem.ResolveAddress(pi.HostAddress);
                        if (addr.Length > 0 && list.IndexOf(addr) < 0) list.Add(addr);
                    }
                }
                foreach (PortInfo pi in ports.Values)
                {
                    string addr = PrinterSystem.ResolveAddress(pi.HostAddress);
                    if (addr.Length > 0 && list.IndexOf(addr) < 0) list.Add(addr);
                }
            }
            catch { }
            foreach (string a in list) _ip.Items.Add(a);
            if (_ip.Items.Count > 0) _ip.SelectedIndex = 0;
        }

        private string Address()
        {
            return _ip.SelectedIndex >= 0 ? _ip.Text : "";
        }

        private string FilePath()
        {
            string t = _file.Text ?? "";
            if (t.Length > 0 && File.Exists(t)) return t;
            if (t.Length > 0)
            {
                string dir = System.IO.Path.GetDirectoryName(t);
                string name = System.IO.Path.GetFileName(t);
                if (dir.Length == 0) dir = ".";
                try
                {
                    foreach (string f in System.IO.Directory.GetFiles(dir, name)) return f;
                }
                catch { }
            }
            return "";
        }

        private void PickFile()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "可直发的文件 (*.jpg;*.jpeg;*.png;*.tiff;*.tif;*.pcl;*.pclx;*.pdf)|*.jpg;*.jpeg;*.png;*.tiff;*.tif;*.pcl;*.pclx;*.pdf|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _file.Text = dlg.FileName;
            }
        }

        private void ProbeLanguages()
        {
            string ip = Address();
            if (ip.Length == 0) { UiKit.Bad("先填设备地址。"); return; }
            UiKit.Log(_log, "问 " + ip + " 支持哪些语言（@PJL INFO CONFIG）…");
            UiKit.RunAsync(this, _probeLang, delegate()
            {
                int t = 1500;
                List<string> langs = RawPrint.Languages(ip, t);
                UiKit.Invoke(this, delegate
                {
                    if (langs.Count == 0)
                    {
                        UiKit.Log(_log, "没有回应，或这台设备不认 PJL。RAW 直发可能不适用，建议用 IPP 直发。");
                        UiKit.Bad("设备没有回应语言表，RAW 通道不一定适用。");
                    }
                    else
                    {
                        UiKit.Log(_log, "设备语言：" + string.Join(" / ", langs));
                        foreach (string l in langs)
                            if (_language.Items.IndexOf(l) >= 0 && _language.SelectedIndex == 0)
                                _language.SelectedItem = l;
                    }
                });
            });
        }

        private void ReadPageCount()
        {
            string ip = Address();
            if (ip.Length == 0) { UiKit.Bad("先填设备地址。"); return; }
            UiKit.Log(_log, "读 " + ip + " 的页数…");
            UiKit.RunAsync(this, _pageCount, delegate()
            {
                long pages = RawPrint.ReadPageCount(ip, int.Parse(_port.Value.ToString()), 1500);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, pages > 0 ? "当前页数 " + pages : "没有读到页数（设备不回应或没有 PJL）。");
                });
            });
        }

        private void Send(bool withPjL)
        {
            string ip = Address();
            int port = int.Parse(_port.Value.ToString());
            string path = FilePath();
            if (ip.Length == 0) { UiKit.Bad("先填设备地址。"); return; }
            if (path.Length == 0) { UiKit.Bad("先选要发送的文件。"); return; }

            string lang = _language.SelectedIndex > 0 ? _language.Text : "";
            if (withPjL && lang.Length == 0)
            {
                if (MessageBox.Show("还没有指定语言。RAW 直发时语言声明是关键 —— 声明错了设备会直接丢文档。\n"
                    + "要「按设备支持的语言」自动选一个吗？", "需要语言",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    lang = AutoPickLanguage(ip);
                }
                else
                {
                    return;
                }
                if (lang.Length == 0)
                {
                    UiKit.Bad("拿不到设备语言，无法自动决定。请手动在语言里选一个。");
                    return;
                }
            }

            if (MessageBox.Show("将把「" + System.IO.Path.GetFileName(path) + "」"
                + (withPjL ? "（带 PJL 语言头 " + lang + "）" : "（裸发）")
                + " 直接送到 " + ip + ":" + port + "。\n这会绕过 Windows 队列，确认？",
                "RAW 直发", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            UiKit.Log(_log, "直发 " + path + " → " + ip + ":" + port
                + (withPjL ? "（语言 " + lang + "）" : "（裸发）") + " …");
            UiKit.RunAsync(this, _send, delegate()
            {
                string msg;
                bool ok = withPjL
                    ? RawPrint.SendAndVerify(ip, port, path, lang, 2000, out msg)
                    : RawPrint.SendFileRaw(ip, port, path, 2000, out msg);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, msg.Length > 0 ? msg : "已发送。");
                    if (!ok) UiKit.Bad(msg.Length > 0 ? msg : "发送失败。");
                });
            });
        }

        private string AutoPickLanguage(string ip)
        {
            List<string> langs = RawPrint.Languages(ip, 1500);
            if (langs.Count == 0) return "";
            foreach (string prefer in new string[] { "JPEG", "URF", "RASTER", "PCLM", "PCLXL", "PCL5", "PCL3GUI", "TIFF" })
                if (langs.IndexOf(prefer) >= 0) return prefer;
            return langs[0];
        }
    }
}
