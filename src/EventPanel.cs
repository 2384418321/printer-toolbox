using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>
    /// 打印事件日志查看：读 Microsoft-Windows-PrintService/Operational，
    /// 307 = 作业已交给端口（不代表出纸），842 = 打印处理器返回错误，808/805 等为作业/队列事件。
    /// </summary>
    internal sealed class EventPanel : UserControl
    {
        private const string Channel = "Microsoft-Windows-PrintService/Operational";

        private readonly ComboBox _mode = UiKit.MakeCombo(180);
        private readonly NumericUpDown _count = new NumericUpDown();
        private readonly Button _load = UiKit.MakeButton("读取", 70);
        private readonly Button _export = UiKit.MakeButton("导出日志", 90);
        private readonly Button _open = UiKit.MakeButton("打开事件查看器", 120);
        private readonly ListView _list = UiKit.MakeList();
        private readonly TextBox _detail = UiKit.MakeLog(140);
        private readonly Label _state = UiKit.MakeLabel("", 640);

        private readonly List<EventRecordInfo> _cache = new List<EventRecordInfo>();

        private sealed class EventRecordInfo
        {
            public DateTime Time;
            public int Id;
            public string Level = "";
            public string Message = "";
        }

        public EventPanel()
        {
            Dock = DockStyle.Fill;
            Padding = new Padding(8);
            Font = UiKit.UiFont;
            BackColor = SystemColors.Window;

            _mode.Items.Add("全部事件");
            _mode.Items.Add("只看出纸类（307 / 842）");
            _mode.Items.Add("只看错误与警告");
            _mode.SelectedIndex = 0;
            _mode.Width = 180;

            _count.Minimum = 20; _count.Maximum = 5000; _count.Value = 300; _count.Increment = 50;
            _count.Width = 70;

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 34;
            top.WrapContents = false;
            top.Controls.Add(UiKit.MakeLabel("筛选", 34));
            top.Controls.Add(_mode);
            top.Controls.Add(UiKit.MakeLabel("条数", 34));
            top.Controls.Add(_count);
            top.Controls.Add(_load);
            top.Controls.Add(_export);
            top.Controls.Add(_open);

            UiKit.Column(_list, "时间", 150);
            UiKit.Column(_list, "事件", 62);
            UiKit.Column(_list, "级别", 70);
            UiKit.Column(_list, "摘要", 620);
            _list.Dock = DockStyle.Fill;
            _list.HideSelection = false;

            _detail.Multiline = true;
            _detail.ScrollBars = ScrollBars.Vertical;
            _detail.Dock = DockStyle.Bottom;
            _detail.Height = 140;
            _detail.ReadOnly = true;

            _state.Dock = DockStyle.Bottom;
            _state.Height = 22;
            _state.ForeColor = UiKit.Muted;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(_list);
            content.Controls.Add(_detail);
            content.Controls.Add(_state);

            Controls.Add(content);
            Controls.Add(top);

            _list.SelectedIndexChanged += delegate { ShowDetail(); };
            _load.Click += delegate { LoadEvents(); };
            _export.Click += delegate { ExportLog(); };
            _open.Click += delegate { OpenViewer(); };
        }

        private void OpenViewer()
        {
            try
            {
                Process.Start("eventvwr.msc");
            }
            catch (Exception ex) { UiKit.Bad("打不开事件查看器：" + ex.Message); }
        }

        private void LoadEvents()
        {
            _list.Items.Clear();
            _detail.Clear();
            _cache.Clear();
            _load.Enabled = false;
            _state.Text = "读取中…";

            int want = (int)_count.Value;
            int mode = _mode.SelectedIndex;

            UiKit.RunAsync(this, _load, delegate
            {
                List<EventRecordInfo> rows = new List<EventRecordInfo>();
                string err = "";
                try
                {
                    EventLogQuery q = new EventLogQuery(Channel, PathType.LogName);
                    using (EventLogReader r = new EventLogReader(q))
                    {
                        EventRecord rec;
                        while ((rec = r.ReadEvent()) != null && rows.Count < want)
                        {
                            EventRecordInfo info = new EventRecordInfo();
                            info.Time = rec.TimeCreated.HasValue ? rec.TimeCreated.Value : DateTime.MinValue;
                            info.Id = rec.Id;
                            info.Level = LevelText(rec.Level);
                            try { info.Message = (rec.FormatDescription() ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); }
                            catch { info.Message = "（无法解析内容，可能需要管理员权限）"; }

                            bool take;
                            if (mode == 1) take = (info.Id == 307 || info.Id == 842);
                            else if (mode == 2) take = (rec.Level.HasValue && rec.Level.Value <= 3);
                            else take = true;
                            if (take) rows.Add(info);
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    err = "读取被拒绝：需要以管理员身份运行才能读该日志。";
                }
                catch (Exception ex)
                {
                    err = "读取失败：" + ex.Message;
                }

                UiKit.Invoke(this, delegate
                {
                    _load.Enabled = true;
                    if (err.Length > 0)
                    {
                        _state.Text = err;
                        _state.ForeColor = UiKit.FailColor;
                        UiKit.Log(_detail, err);
                        UiKit.Log(_detail, "提示：PrintService/Operational 默认只对管理员开放；也可点「打开事件查看器」手工查看。");
                        return;
                    }
                    _cache.AddRange(rows);
                    foreach (EventRecordInfo info in rows)
                    {
                        ListViewItem it = new ListViewItem(info.Time == DateTime.MinValue ? "" : info.Time.ToString("MM-dd HH:mm:ss"));
                        it.SubItems.Add(info.Id.ToString());
                        it.SubItems.Add(info.Level);
                        string msg = info.Message.Length > 160 ? info.Message.Substring(0, 160) + "…" : info.Message;
                        it.SubItems.Add(msg);
                        if (info.Id == 842 || info.Level == "错误") it.ForeColor = UiKit.FailColor;
                        else if (info.Id == 307) it.ForeColor = UiKit.OkColor;
                        else if (info.Level == "警告") it.ForeColor = UiKit.WarnColor;
                        _list.Items.Add(it);
                    }
                    _state.ForeColor = UiKit.Muted;
                    _state.Text = "共 " + rows.Count + " 条（307=已交给端口，842=处理器报错，均不等于出纸）";
                });
            });
        }

        private void ShowDetail()
        {
            if (_list.SelectedIndices.Count == 0) return;
            int i = _list.SelectedIndices[0];
            if (i < 0 || i >= _cache.Count) return;
            EventRecordInfo info = _cache[i];
            _detail.Clear();
            _detail.AppendText("时间：" + (info.Time == DateTime.MinValue ? "" : info.Time.ToString("yyyy-MM-dd HH:mm:ss")) + Environment.NewLine);
            _detail.AppendText("事件：" + info.Id + "  级别：" + info.Level + Environment.NewLine);
            _detail.AppendText(new string('-', 60) + Environment.NewLine);
            _detail.AppendText(info.Message + Environment.NewLine);
        }

        private void ExportLog()
        {
            if (_cache.Count == 0) { UiKit.Tip("没有可导出的记录，先点「读取」。"); return; }
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.Filter = "文本文件|*.txt";
            dlg.FileName = "print-events-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("打印服务事件（" + Environment.NewLine + Channel + " 导出时间 " + DateTime.Now + "）");
                sb.AppendLine(new string('=', 70));
                foreach (EventRecordInfo info in _cache)
                {
                    sb.AppendLine(info.Time.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + info.Id + "] [" + info.Level + "]");
                    sb.AppendLine("  " + info.Message);
                }
                File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
                UiKit.Log(_detail, "已导出：" + dlg.FileName);
            }
            catch (Exception ex) { UiKit.Bad("导出失败：" + ex.Message); }
        }

        private static string LevelText(byte? level)
        {
            if (!level.HasValue) return "";
            switch (level.Value)
            {
                case 1: return "严重";
                case 2: return "错误";
                case 3: return "警告";
                case 4: return "信息";
                case 5: return "详细";
                default: return "级别" + level.Value;
            }
        }
    }
}
