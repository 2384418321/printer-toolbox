using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>打印前预检：批量看文档格式、页数、是否扫描件，避免「打到设备才报错」。</summary>
    internal sealed class DocPanel : UserControl
    {
        private ListView _list;
        private TextBox _path;
        private Button _pickFolder;
        private Button _pickFiles;
        private Button _scan;
        private Button _clear;
        private Label _total;
        private TextBox _log;
        private List<PdfSummary> _rows = new List<PdfSummary>();

        public DocPanel()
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
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = true;
            bar.Font = UiKit.UiFont;

            bar.Controls.Add(UiKit.MakeLabel("文件/目录", 80));
            _path = UiKit.MakeText(320);
            _path.Text = "（可以拖文件进来，也可以点下面选）";
            _path.ReadOnly = true;
            bar.Controls.Add(_path);

            _pickFolder = UiKit.MakeButton("选目录", 82);
            _pickFolder.Click += delegate { PickFolder(); };
            bar.Controls.Add(_pickFolder);

            _pickFiles = UiKit.MakeButton("选文件", 82);
            _pickFiles.Click += delegate { PickFiles(); };
            bar.Controls.Add(_pickFiles);

            _scan = UiKit.MakeButton("开始检查", 84);
            _scan.Click += delegate { Scan(); };
            bar.Controls.Add(_scan);

            _clear = UiKit.MakeButton("清空", 70);
            _clear.Click += delegate { _rows.Clear(); _list.Items.Clear(); _total.Text = "尚未检查"; };
            bar.Controls.Add(_clear);

            root.Controls.Add(bar, 0, 0);

            _total = new Label();
            _total.Dock = DockStyle.Fill;
            _total.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            _total.ForeColor = UiKit.Muted;
            _total.Text = "尚未检查。";
            root.Controls.Add(_total, 0, 1);

            _list = UiKit.MakeList();
            UiKit.Column(_list, "文件", 320);
            UiKit.Column(_list, "格式", 70);
            UiKit.Column(_list, "页数", 60);
            UiKit.Column(_list, "生产者", 150);
            UiKit.Column(_list, "加密", 60);
            UiKit.Column(_list, "大小", 80);
            UiKit.Column(_list, "提示", 160);
            _list.AllowDrop = true;
            _list.DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            _list.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0)
                {
                    _path.Text = string.Join("; ", files);
                    Scan();
                }
            };
            root.Controls.Add(_list, 0, 2);

            _log = UiKit.MakeLog(90);
            root.Controls.Add(_log, 0, 3);

            Controls.Add(root);
        }

        private static string[] Extract(System.Collections.Generic.ICollection<string> files)
        {
            var outList = new List<string>();
            foreach (string f in files) outList.Add(f);
            return outList.ToArray();
        }

        private void PickFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择要检查的目录";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _path.Text = dlg.SelectedPath;
                Scan();
            }
        }

        private void PickFiles()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Multiselect = true;
                dlg.Filter = "常用文档 (*.pdf;*.jpg;*.jpeg;*.png;*.tiff;*.tif)|*.pdf;*.jpg;*.jpeg;*.png;*.tiff;*.tif|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _path.Text = string.Join("; ", Extract(dlg.FileNames));
                Scan();
            }
        }

        private List<string> TargetFiles()
        {
            var list = new List<string>();
            string raw = _path.Text ?? "";
            if (raw.Length == 0) return list;

            foreach (string item in raw.Split(new char[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string path = item.Trim();
                if (path.Length == 0) continue;
                if (path.IndexOf('*') >= 0)
                {
                    string dir = Path.GetDirectoryName(path);
                    string pattern = Path.GetFileName(path);
                    if (dir.Length == 0) dir = ".";
                    try
                    {
                        foreach (string f in Directory.GetFiles(dir, pattern)) list.Add(f);
                    }
                    catch (Exception ex) { UiKit.Log(_log, "通配符匹配失败：" + path + "（" + ex.Message + "）"); }
                    continue;
                }
                if (Directory.Exists(path))
                {
                    try
                    {
                        foreach (string f in Directory.GetFiles(path)) list.Add(f);
                    }
                    catch (Exception ex) { UiKit.Log(_log, "读目录失败：" + path + "（" + ex.Message + "）"); }
                    continue;
                }
                if (File.Exists(path)) list.Add(path);
            }
            return list;
        }

        private void Scan()
        {
            List<string> files = TargetFiles();
            if (files.Count == 0)
            {
                UiKit.Bad("没有找到要检查的文件。");
                return;
            }
            UiKit.Log(_log, "检查 " + files.Count + " 个文件…");
            _scan.Enabled = false;
            UiKit.RunAsync(this, _scan, delegate()
            {
                List<PdfSummary> all = new List<PdfSummary>();
                long totalPages = 0;
                int totalFiles = 0, scanned = 0;
                foreach (string f in files)
                {
                    try
                    {
                        PdfSummary s = PdfInfo.Inspect(f);
                        s.SizeBytes = new FileInfo(f).Length;
                        all.Add(s);
                        totalFiles++;
                        if (s.Pages > 0) totalPages += s.Pages;
                        if (s.ScanHint.Length > 0) scanned++;
                        if (s.IsPdf && s.Pages < 0 && s.Error.Length == 0) scanned++;
                    }
                    catch (Exception ex)
                    {
                        var s = new PdfSummary();
                        s.IsPdf = false;
                        s.SizeBytes = new FileInfo(f).Length;
                        s.Error = ex.Message;
                        all.Add(s);
                        totalFiles++;
                    }
                }
                UiKit.Invoke(this, delegate { Show(all, totalFiles, totalPages, scanned, files.Count); });
            });
        }

        private void Show(List<PdfSummary> rows, int okFiles, long totalPages, int scanned, int totalFiles)
        {
            _rows = rows;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (PdfSummary s in rows)
            {
                string fmt;
                if (s.IsPdf) fmt = "PDF";
                else if (s.Error.Length > 0) fmt = "—";
                else fmt = PdfInfo.SniffFormat(s.Path);
                ListViewItem it = new ListViewItem(UiKit.OrDash(s.Path));
                it.SubItems.Add(fmt);
                it.SubItems.Add(s.Pages > 0 ? s.Pages.ToString() : "—");
                it.SubItems.Add(UiKit.OrDash(s.Producer));
                it.SubItems.Add(s.Encrypted ? "是" : "否");
                it.SubItems.Add(DiagReport.FormatSize(s.SizeBytes));
                string tip = "";
                if (s.ScanHint.Length > 0) tip = s.ScanHint;
                if (s.Encrypted) tip = (tip.Length > 0 ? tip + "；" : "") + "已加密";
                if (s.Pages < 0 && s.Error.Length == 0) tip = (tip.Length > 0 ? tip + "；" : "") + "页数未知";
                if (s.Error.Length > 0) { tip = "出错：" + s.Error; it.ForeColor = UiKit.FailColor; }
                it.SubItems.Add(tip);
                if (tip.Length > 0 && it.ForeColor == Color.Black) it.ForeColor = UiKit.WarnColor;
                _list.Items.Add(it);
            }
            _list.EndUpdate();

            _total.Text = "文件 " + okFiles + " / " + totalFiles + "　总页数 " + totalPages
                + "　疑似扫描件 " + scanned;
            _total.ForeColor = scanned > 0 ? UiKit.WarnColor : UiKit.Muted;
            UiKit.Log(_log, "检查完成：" + okFiles + "/" + totalFiles + "，总页数 " + totalPages
                + "，疑似扫描件 " + scanned + " 个。");
            if (scanned > 0) UiKit.Log(_log, "提示：扫描件没有文字层，驱动无法按格式解析；个别设备会拒打，建议换 IPP 或 RAW 直发。");
        }
    }
}
