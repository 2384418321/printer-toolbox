using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>队列与作业管理：看队列属性、看作业、暂停/取消、清队列、删除失效端口、设默认。</summary>
    internal sealed class QueuePanel : UserControl
    {
        private ListView _queues;
        private ListView _jobs;
        private Button _refresh;
        private Button _pauseJob;
        private Button _resumeJob;
        private Button _cancelJob;
        private Button _pauseQueue;
        private Button _resumeQueue;
        private Button _purgeQueue;
        private Button _deletePort;
        private Button _setDefault;
        private TextBox _log;
        private List<QueueProps> _queueData = new List<QueueProps>();
        private List<SpoolJob> _jobData = new List<SpoolJob>();

        public QueuePanel()
        {
            Dock = DockStyle.Fill;
            BuildUi();
            RefreshData();
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(8);
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = false;
            bar.Font = UiKit.UiFont;

            _refresh = UiKit.MakeButton("刷新", 70);
            _refresh.Click += delegate { RefreshData(); };
            bar.Controls.Add(_refresh);

            _pauseJob = UiKit.MakeButton("暂停作业", 92);
            _pauseJob.Click += delegate { JobCommand(1); };
            bar.Controls.Add(_pauseJob);

            _resumeJob = UiKit.MakeButton("继续作业", 92);
            _resumeJob.Click += delegate { JobCommand(2); };
            bar.Controls.Add(_resumeJob);

            _cancelJob = UiKit.MakeButton("取消作业", 92);
            _cancelJob.Click += delegate { JobCommand(3); };
            bar.Controls.Add(_cancelJob);

            _pauseQueue = UiKit.MakeButton("暂停队列", 92);
            _pauseQueue.Click += delegate { QueueCommand(1); };
            bar.Controls.Add(_pauseQueue);

            _resumeQueue = UiKit.MakeButton("恢复队列", 92);
            _resumeQueue.Click += delegate { QueueCommand(2); };
            bar.Controls.Add(_resumeQueue);

            _purgeQueue = UiKit.MakeButton("清空队列", 92);
            _purgeQueue.Click += delegate { QueueCommand(3); };
            bar.Controls.Add(_purgeQueue);

            _deletePort = UiKit.MakeButton("删除失效端口", 112);
            _deletePort.Click += delegate { DeletePort(); };
            bar.Controls.Add(_deletePort);

            _setDefault = UiKit.MakeButton("设为默认", 88);
            _setDefault.Click += delegate { SetDefault(); };
            bar.Controls.Add(_setDefault);

            root.Controls.Add(bar, 0, 0);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = 6;
            split.SplitterDistance = 460;

            _queues = UiKit.MakeList();
            UiKit.Column(_queues, "队列", 160);
            UiKit.Column(_queues, "端口", 130);
            UiKit.Column(_queues, "地址", 110);
            UiKit.Column(_queues, "驱动", 150);
            UiKit.Column(_queues, "状态", 70);
            _queues.SelectedIndexChanged += delegate { LoadJobs(); };
            split.Panel1.Controls.Add(_queues);

            _jobs = UiKit.MakeList();
            UiKit.Column(_jobs, "队列", 120);
            UiKit.Column(_jobs, "ID", 44);
            UiKit.Column(_jobs, "文档", 150);
            UiKit.Column(_jobs, "用户", 80);
            UiKit.Column(_jobs, "类型", 90);
            UiKit.Column(_jobs, "页数", 56);
            UiKit.Column(_jobs, "状态", 110);
            _jobs.MultiSelect = false;
            split.Panel2.Controls.Add(_jobs);

            root.Controls.Add(split, 0, 1);

            _log = UiKit.MakeLog(100);
            root.Controls.Add(_log, 0, 2);

            Controls.Add(root);
        }

        private void RefreshData()
        {
            UiKit.Log(_log, "读取队列…");
            _queues.BeginUpdate();
            _queues.Items.Clear();
            _queueData.Clear();
            Dictionary<string, PortInfo> ports = null;
            try { ports = PrinterSystem.GetTcpPorts(); } catch { }

            List<PrinterInfo> printers;
            try { printers = PrinterSystem.GetPrinters(); }
            catch (Exception ex)
            {
                UiKit.Log(_log, "读队列失败：" + ex.Message);
                return;
            }

            foreach (PrinterInfo p in printers)
            {
                QueueProps q = Spooler.GetQueue(p.Name);
                if (q != null) _queueData.Add(q);

                PortInfo pi;
                string addr = (p.PortName != null && ports != null && ports.TryGetValue(p.PortName, out pi))
                    ? PrinterSystem.ResolveAddress(pi.HostAddress) : "";
                if (addr.Length == 0) addr = PrinterSystem.ResolveAddress(p.PortName);

                ListViewItem it = new ListViewItem(p.Name);
                it.SubItems.Add(UiKit.OrDash(p.PortName));
                it.SubItems.Add(addr.Length > 0 ? addr : "—");
                it.SubItems.Add(UiKit.OrDash(p.DriverName));
                it.SubItems.Add(UiKit.OrDash(p.StatusText));
                _queues.Items.Add(it);
            }
            _queues.EndUpdate();
            LoadJobs();
        }

        private void LoadJobs()
        {
            int idx = _queues.SelectedIndices.Count > 0 ? _queues.SelectedIndices[0] : -1;
            string printer = idx > 0 && idx < _queues.Items.Count ? _queues.Items[idx].Text : null;

            _jobs.BeginUpdate();
            _jobs.Items.Clear();
            _jobData.Clear();
            List<SpoolJob> jobs;
            try { jobs = Spooler.ListJobs(printer); }
            catch (Exception ex)
            {
                UiKit.Log(_log, "读作业失败：" + ex.Message);
                _jobs.EndUpdate();
                return;
            }
            foreach (SpoolJob j in jobs)
            {
                _jobData.Add(j);
                ListViewItem it = new ListViewItem(j.PrinterName);
                it.SubItems.Add(j.Id.ToString());
                it.SubItems.Add(UiKit.OrDash(j.Document));
                it.SubItems.Add(UiKit.OrDash(j.User));
                it.SubItems.Add(UiKit.OrDash(j.Datatype));
                it.SubItems.Add(j.TotalPages > 0 ? j.TotalPages.ToString() : "—");
                it.SubItems.Add(j.StatusText);
                if (j.IsStuck) it.ForeColor = UiKit.FailColor;
                _jobs.Items.Add(it);
            }
            _jobs.EndUpdate();
            if (printer != null) UiKit.Log(_log, printer + " 共 " + jobs.Count + " 个作业。");
        }

        private string SelectedJobId()
        {
            int idx = _jobs.SelectedIndices.Count > 0 ? _jobs.SelectedIndices[0] : -1;
            if (idx < 0 || idx >= _jobData.Count) return "";
            return _jobData[idx].PrinterName + "|" + _jobData[idx].Id;
        }

        private void JobCommand(int command)
        {
            string sel = SelectedJobId();
            if (sel.Length == 0)
            {
                UiKit.Bad("先选中一个作业。");
                return;
            }
            int idx = sel.IndexOf('|');
            string printer = sel.Substring(0, idx);
            int jobId = int.Parse(sel.Substring(idx + 1), System.Globalization.CultureInfo.InvariantCulture);
            string text = command == 1 ? "暂停" : (command == 2 ? "继续" : "取消");
            if (MessageBox.Show("对作业 " + printer + " #" + jobId + " 执行「" + text + "」。\n确认？",
                "作业操作", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            UiKit.Log(_log, "作业 #" + jobId + " 执行" + text + "…");
            UiKit.RunAsync(this, null, delegate()
            {
                string msg;
                bool ok = Spooler.JobControl(printer, jobId, command, out msg);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, ok ? "成功" : "失败：" + msg);
                    if (!ok) UiKit.Bad(msg);
                    LoadJobs();
                });
            });
        }

        private string SelectedQueue()
        {
            int idx = _queues.SelectedIndices.Count > 0 ? _queues.SelectedIndices[0] : -1;
            if (idx < 0 || idx >= _queueData.Count) return null;
            return _queueData[idx].Name;
        }

        private void QueueCommand(int command)
        {
            string printer = SelectedQueue();
            if (printer == null)
            {
                UiKit.Bad("先选中一台队列。");
                return;
            }
            string text = command == 1 ? "暂停" : (command == 2 ? "恢复" : "清空所有作业");
            if (MessageBox.Show("对队列「" + printer + "」执行「" + text + "」。\n确认？",
                "队列操作", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            UiKit.Log(_log, printer + " 执行" + text + "…");
            UiKit.RunAsync(this, null, delegate()
            {
                string msg;
                bool ok = Spooler.QueueControl(printer, command, out msg);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, ok ? "成功" : "失败：" + msg);
                    if (!ok) UiKit.Bad(msg);
                    LoadJobs();
                    RefreshData();
                });
            });
        }

        private void DeletePort()
        {
            string printer = SelectedQueue();
            if (printer == null)
            {
                UiKit.Bad("先选中一台队列。");
                return;
            }
            QueueProps q = Spooler.GetQueue(printer);
            string port = q != null ? q.PortName : "";
            if (port.Length == 0)
            {
                UiKit.Bad("这台队列没有关联端口。");
                return;
            }
            if (MessageBox.Show("将删除端口「" + port + "」，并删掉队列「" + printer + "」。\n"
                + "删掉队列后 Windows 里的打印机会消失，需要时可重新添加。确认？",
                "删除端口", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            UiKit.Log(_log, "删除端口 " + port + " / 队列 " + printer + "…");
            UiKit.RunAsync(this, null, delegate()
            {
                string msg;
                bool ok = PrinterSystem.DeleteTcpPort(port, out msg);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, ok ? "已删除。" : "失败：" + msg);
                    if (!ok) UiKit.Bad(msg);
                    RefreshData();
                });
            });
        }

        private void SetDefault()
        {
            string printer = SelectedQueue();
            if (printer == null)
            {
                UiKit.Bad("先选中一台队列。");
                return;
            }
            UiKit.RunAsync(this, null, delegate()
            {
                string msg;
                bool ok = PrinterSystem.SetDefaultPrinter(printer, out msg);
                UiKit.Invoke(this, delegate
                {
                    UiKit.Log(_log, ok ? "默认打印机已设为 " + printer : "设置失败（权限不足？）");
                    if (!ok) UiKit.Bad("设置默认打印机失败：当前账户可能没有权限。");
                    RefreshData();
                });
            });
        }
    }
}
