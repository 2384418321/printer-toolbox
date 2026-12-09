using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>一键体检：把打印子系统的常见故障逐项查出来，每项都给结论、说明和修复建议。</summary>
    internal sealed class DoctorPanel : UserControl
    {
        private Button _run;
        private Button _exportHtml;
        private Button _exportJson;
        private CheckBox _mask;
        private Button _fixSpooler;
        private Button _fixJobs;
        private Button _fixDefault;
        private ListView _list;
        private TextBox _log;
        private DoctorReport _report;
        private int _portTimeoutMs = 900;

        public DoctorPanel()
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
            bar.WrapContents = true;
            bar.Font = UiKit.UiFont;

            _run = UiKit.MakeButton("一键体检", 100);
            _run.Click += delegate { Start(); };
            bar.Controls.Add(_run);

            _fixSpooler = UiKit.MakeButton("重启 Spooler", 110);
            _fixSpooler.Click += delegate { Fix(Doctor.ACTION_RESTART_SPOOLER); };
            bar.Controls.Add(_fixSpooler);

            _fixJobs = UiKit.MakeButton("清空卡住作业", 110);
            _fixJobs.Click += delegate { Fix(Doctor.ACTION_CLEAR_JOBS); };
            bar.Controls.Add(_fixJobs);

            _fixDefault = UiKit.MakeButton("设默认打印机", 112);
            _fixDefault.Click += delegate { Fix(Doctor.ACTION_SET_DEFAULT); };
            bar.Controls.Add(_fixDefault);

            _exportHtml = UiKit.MakeButton("导出 HTML", 96);
            _exportHtml.Click += delegate { Export(".html"); };
            bar.Controls.Add(_exportHtml);

            _exportJson = UiKit.MakeButton("导出 JSON", 96);
            _exportJson.Click += delegate { Export(".json"); };
            bar.Controls.Add(_exportJson);

            _mask = UiKit.MakeCheck("导出打码", true);
            bar.Controls.Add(_mask);

            Label hint = new Label();
            hint.Text = "体检只做只读检查，不会动任何配置；要执行修复请点对应按钮。";
            hint.AutoSize = true;
            hint.ForeColor = UiKit.Muted;
            hint.Font = UiKit.UiFont;
            hint.Margin = new Padding(8, 6, 0, 2);
            bar.Controls.Add(hint);

            root.Controls.Add(bar, 0, 0);

            Label summary = new Label();
            summary.Dock = DockStyle.Fill;
            summary.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            summary.TextAlign = ContentAlignment.MiddleLeft;
            summary.Text = "尚未体检。";
            _summary = summary;
            root.Controls.Add(summary, 0, 1);

            _list = UiKit.MakeList();
            UiKit.Column(_list, "项目", 190);
            UiKit.Column(_list, "结果", 70);
            UiKit.Column(_list, "说明", 480);
            UiKit.Column(_list, "建议", 300);
            root.Controls.Add(_list, 0, 2);

            _log = UiKit.MakeLog(110);
            root.Controls.Add(_log, 0, 3);

            Controls.Add(root);
            DisableFixButtons();
        }

        private Label _summary;

        private void Start()
        {
            _report = null;
            _list.Items.Clear();
            _summary.Text = "正在体检…（每台设备会并发探测端口，稍等）";
            UiKit.Log(_log, "开始体检…");

            UiKit.RunAsync(this, _run, delegate()
            {
                DoctorReport r = Doctor.Run(delegate(string s) { UiKit.Invoke(this, delegate { UiKit.Log(_log, s); }); }, _portTimeoutMs);
                UiKit.Invoke(this, delegate { Show(r); });
            });
        }

        private void Show(DoctorReport r)
        {
            _report = r;
            _summary.Text = "结论：" + LevelText(r.Overall) + "　" + r.Summary;
            Color c = r.Overall == CheckLevel.Fail ? UiKit.FailColor
                : (r.Overall == CheckLevel.Warn ? UiKit.WarnColor
                : (r.Overall == CheckLevel.Pass ? UiKit.OkColor : UiKit.Muted));
            _summary.ForeColor = c;

            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (Check chk in r.Checks)
            {
                ListViewItem it = new ListViewItem(chk.Name);
                it.SubItems.Add(chk.LevelText);
                it.SubItems.Add(chk.Detail);
                it.SubItems.Add(chk.Hint);
                Color lc = chk.Level == CheckLevel.Pass ? UiKit.OkColor
                    : (chk.Level == CheckLevel.Fail ? UiKit.FailColor
                    : (chk.Level == CheckLevel.Warn ? UiKit.WarnColor : UiKit.Muted));
                it.ForeColor = lc;
                _list.Items.Add(it);
            }
            _list.EndUpdate();

            bool has = false;
            foreach (Check chk in r.Checks)
            {
                if (chk.Action == Doctor.ACTION_RESTART_SPOOLER) has = true;
                else if (chk.Action == Doctor.ACTION_CLEAR_JOBS) has = true;
                else if (chk.Action == Doctor.ACTION_SET_DEFAULT) has = true;
            }
            EnableFixButtons(has);
            UiKit.Log(_log, "体检完成：" + r.Summary);
        }

        private void DisableFixButtons()
        {
            _fixSpooler.Enabled = false;
            _fixJobs.Enabled = false;
            _fixDefault.Enabled = false;
        }

        private void EnableFixButtons(bool on)
        {
            _fixSpooler.Enabled = on;
            _fixJobs.Enabled = on;
            _fixDefault.Enabled = on;
        }

        private static string LevelText(CheckLevel level)
        {
            switch (level)
            {
                case CheckLevel.Pass: return "通过";
                case CheckLevel.Info: return "提示";
                case CheckLevel.Warn: return "有警告";
                case CheckLevel.Fail: return "有故障";
                default: return "无法判定";
            }
        }

        private void Fix(string action)
        {
            if (action == Doctor.ACTION_RESTART_SPOOLER)
            {
                if (MessageBox.Show("会停止打印后台处理（Spooler），清空全部缓冲目录，然后重新启动。\n"
                    + "期间所有队列的作业都会丢失、无法打印。确认执行？",
                    "重启 Spooler", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

                UiKit.Log(_log, "重启 Spooler（需管理员）…");
                UiKit.RunAsync(this, null, delegate()
                {
                    string msg;
                    bool ok = Spooler.RestartSpooler(out msg);
                    UiKit.Invoke(this, delegate
                    {
                        UiKit.Log(_log, ok ? "Spooler 已重启。" : "失败：" + msg);
                        if (!ok) UiKit.Bad(msg);
                        Start();
                    });
                });
                return;
            }

            if (action == Doctor.ACTION_CLEAR_JOBS)
            {
                List<PrinterInfo> printers;
                try { printers = PrinterSystem.GetPrinters(); }
                catch { return; }
                var targets = new List<string>();
                foreach (PrinterInfo p in printers)
                {
                    List<SpoolJob> jobs;
                    try { jobs = Spooler.ListJobs(p.Name); }
                    catch { continue; }
                    foreach (SpoolJob j in jobs)
                        if (j.IsStuck) targets.Add(p.Name + " #" + j.Id);
                }
                if (targets.Count == 0)
                {
                    UiKit.Tip("没有查到状态异常的作业。");
                    return;
                }
                if (MessageBox.Show("将取消这 " + targets.Count + " 个作业："
                    + string.Join("\n", targets.ToArray()).Substring(0, Math.Min(900, targets.Count > 0 ? targets.Count * 22 : 0))
                    + "\n\n取消掉的作业不会打出来。确认？",
                    "清空卡住作业", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

                UiKit.Log(_log, "清理作业：" + targets.Count + " 个");
                UiKit.RunAsync(this, null, delegate()
                {
                    int done = 0, failed = 0;
                    foreach (string t in targets)
                    {
                        int idx = t.LastIndexOf('#');
                        if (idx <= 0) continue;
                        string printer = t.Substring(0, idx);
                        int jobId;
                        if (!int.TryParse(t.Substring(idx + 1), out jobId)) continue;
                        string msg;
                        if (Spooler.JobControl(printer, jobId, 5, out msg)) done++;
                        else { failed++; UiKit.Log(_log, "  失败 " + printer + " #" + jobId + "：" + msg); }
                    }
                    UiKit.Invoke(this, delegate
                    {
                        UiKit.Log(_log, "完成：成功 " + done + "，失败 " + failed
                            + (failed > 0 ? "（去不掉的作业要重启 Spooler 后清缓冲目录）" : ""));
                        Start();
                    });
                });
                return;
            }

            if (action == Doctor.ACTION_SET_DEFAULT)
            {
                List<PrinterInfo> printers;
                try { printers = PrinterSystem.GetPrinters(); }
                catch { return; }
                if (printers.Count == 0)
                {
                    UiKit.Bad("本机没有打印队列，没法设默认。");
                    return;
                }
                var rows = new List<string>();
                foreach (PrinterInfo p in printers) rows.Add(p.Kind + "　" + p.Name + "　" + UiKit.OrDash(p.ResolvedIp));
                int picked = 0;
                using (Form form = new Form())
                {
                    form.Text = "选择默认打印机";
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.Size = new Size(460, 380);
                    TableLayoutPanel t = new TableLayoutPanel();
                    t.Dock = DockStyle.Fill;
                    t.Padding = new Padding(10);
                    t.ColumnCount = 1;
                    t.RowCount = 2;
                    t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    t.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

                    ListView lv = UiKit.MakeList();
                    UiKit.Column(lv, "内容", 400);
                    lv.MultiSelect = false;
                    lv.SelectedIndexChanged += delegate { picked = lv.SelectedIndices.Count > 0 ? lv.SelectedIndices[0] : -1; };
                    foreach (string row in rows)
                    {
                        lv.Items.Add(row);
                    }

                    FlowLayoutPanel bar = new FlowLayoutPanel();
                    bar.Dock = DockStyle.Fill;
                    bar.WrapContents = false;
                    Button ok = UiKit.MakeButton("设为默认", 90);
                    ok.Click += delegate { form.DialogResult = DialogResult.OK; };
                    bar.Controls.Add(ok);
                    Button cancel = UiKit.MakeButton("取消", 90);
                    cancel.Click += delegate { form.DialogResult = DialogResult.Cancel; };
                    bar.Controls.Add(cancel);

                    t.Controls.Add(lv, 0, 0);
                    t.Controls.Add(bar, 0, 1);
                    form.Controls.Add(t);
                    form.ShowDialog(this);
                }
                if (picked < 0 || picked >= printers.Count) return;
                string name = printers[picked].Name;
                UiKit.Log(_log, "设默认打印机：" + name);
                UiKit.RunAsync(this, null, delegate()
                {
                    string dmsg;
                    bool ok = PrinterSystem.SetDefaultPrinter(name, out dmsg);
                    UiKit.Invoke(this, delegate
                    {
                        UiKit.Log(_log, ok ? "已设置：" + name : "设置失败（权限不足？）");
                        Start();
                    });
                });
            }
        }

        private void Export(string ext)
        {
            if (_report == null)
            {
                UiKit.Bad("还没有体检结果。");
                return;
            }
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "HTML (*.html)|*.html|JSON (*.json)|*.json";
                dlg.FileName = "printer-doctor-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ext;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string path = dlg.FileName;
                    bool mask = _mask.Checked;
                    string body = ext == ".json" ? DiagReport.DoctorJson(_report, mask) : DiagReport.DoctorHtml(_report, mask);
                    File.WriteAllText(path, body, new UTF8Encoding(false));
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
