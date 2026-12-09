using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>打印机工具箱主窗口：十四个页签。</summary>
    internal sealed class ToolboxForm : Form
    {
        private MainForm embedded;
        private DriverPanel driverPanel;
        private Label status;

        public ToolboxForm()
        {
            Text = "打印机工具箱";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 740);
            MinimumSize = new Size(960, 620);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(245, 246, 248);

            try
            {
                string ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
                if (File.Exists(ico)) Icon = new Icon(ico);
            }
            catch { }

            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Font = new Font("Microsoft YaHei UI", 9F);

            // --- 页签 1：IP 校准 / 队列（复用原来的主窗体） ---
            embedded = new MainForm();
            embedded.TopLevel = false;
            embedded.FormBorderStyle = FormBorderStyle.None;
            embedded.Dock = DockStyle.Fill;
            TabPage tp1 = new TabPage("校准 / 队列");
            tp1.BackColor = Color.White;
            tp1.Controls.Add(embedded);
            tabs.TabPages.Add(tp1);

            // --- 页签 2：共享修复 ---
            TabPage tp2 = new TabPage("共享修复");
            tp2.BackColor = Color.White;
            tp2.Controls.Add(new SharedFixPanel());
            tabs.TabPages.Add(tp2);

            // --- 页签 3：驱动检测 ---
            driverPanel = new DriverPanel();
            TabPage tp3 = new TabPage("驱动检测");
            tp3.BackColor = Color.White;
            tp3.Controls.Add(driverPanel);
            tabs.TabPages.Add(tp3);

            // --- 页签 4：队列与作业 ---
            TabPage tp4 = new TabPage("队列与作业");
            tp4.BackColor = Color.White;
            tp4.Controls.Add(new QueuePanel());
            tabs.TabPages.Add(tp4);

            // --- 页签 5：设备体检 ---
            TabPage tp5 = new TabPage("设备体检");
            tp5.BackColor = Color.White;
            tp5.Controls.Add(new HealthPanel());
            tabs.TabPages.Add(tp5);

            // --- 页签 6：一键体检 ---
            TabPage tp6 = new TabPage("一键体检");
            tp6.BackColor = Color.White;
            tp6.Controls.Add(new DoctorPanel());
            tabs.TabPages.Add(tp6);

            // --- 页签 7：文档预检 ---
            TabPage tp7 = new TabPage("文档预检");
            tp7.BackColor = Color.White;
            tp7.Controls.Add(new DocPanel());
            tabs.TabPages.Add(tp7);

            // --- 页签 8：RAW 直发 ---
            TabPage tp8 = new TabPage("RAW 直发");
            tp8.BackColor = Color.White;
            tp8.Controls.Add(new RawPrintPanel());
            tabs.TabPages.Add(tp8);

            // --- 页签 9：局域网发现 ---
            TabPage tp9b = new TabPage("局域网发现");
            tp9b.BackColor = Color.White;
            tp9b.Controls.Add(new ScanPanel());
            tabs.TabPages.Add(tp9b);

            // --- 页签 10：事件日志 ---
            TabPage tp9c = new TabPage("事件日志");
            tp9c.BackColor = Color.White;
            tp9c.Controls.Add(new EventPanel());
            tabs.TabPages.Add(tp9c);

            // --- 页签 11：端口管理 ---
            TabPage tp9d = new TabPage("端口管理");
            tp9d.BackColor = Color.White;
            tp9d.Controls.Add(new PortPanel());
            tabs.TabPages.Add(tp9d);

            // --- 页签 12：备份迁移 ---
            TabPage tp9e = new TabPage("备份迁移");
            tp9e.BackColor = Color.White;
            tp9e.Controls.Add(new BackupPanel());
            tabs.TabPages.Add(tp9e);

            // --- 页签 13：打印测试台 ---
            TabPage tp9f = new TabPage("打印测试台");
            tp9f.BackColor = Color.White;
            tp9f.Controls.Add(new TestPrintPanel());
            tabs.TabPages.Add(tp9f);

            // --- 页签 14：打印统计 ---
            TabPage tp9g = new TabPage("打印统计");
            tp9g.BackColor = Color.White;
            tp9g.Controls.Add(new StatsPanel());
            tabs.TabPages.Add(tp9g);

            // --- 页签 15：说明 ---
            TabPage tp9 = new TabPage("说明");
            tp9.BackColor = Color.White;
            tp9.Controls.Add(BuildAbout());
            tabs.TabPages.Add(tp9);

            Controls.Add(tabs);

            Shown += delegate
            {
                try { embedded.Show(); }
                catch { }
                if (driverPanel != null) driverPanel.ScanDevices();
            };
        }

        private Control BuildAbout()
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.Padding = new Padding(14);

            TextBox t = new TextBox();
            t.Dock = DockStyle.Fill;
            t.Multiline = true;
            t.ReadOnly = true;
            t.ScrollBars = ScrollBars.Vertical;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Color.White;
            t.Font = new Font("Microsoft YaHei UI", 9.5F);
            t.Text = AboutText();

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom;
            bar.Height = 40;
            bar.FlowDirection = FlowDirection.LeftToRight;

            Button b1 = new Button();
            b1.Text = "打开程序目录";
            b1.Width = 130;
            b1.Height = 28;
            b1.Margin = new Padding(0, 6, 8, 0);
            b1.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(AppDomain.CurrentDomain.BaseDirectory) { UseShellExecute = true }); }
                catch { }
            };

            Button b2 = new Button();
            b2.Text = "打开数据目录";
            b2.Width = 130;
            b2.Height = 28;
            b2.Margin = new Padding(0, 6, 8, 0);
            b2.Click += delegate
            {
                try
                {
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "PrinterToolbox");
                    Directory.CreateDirectory(dir);
                    Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
                }
                catch { }
            };

            status = new Label();
            status.AutoSize = false;
            status.Width = 520;
            status.Height = 28;
            status.Margin = new Padding(6, 6, 0, 0);
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = Color.FromArgb(90, 90, 90);
            status.Text = "管理员：" + (PrinterSystem.IsAdmin() ? "有" : "没有")
                        + "　完整性：" + PrinterSystem.IntegrityText()
                        + "　版本：1.0.0.0";

            bar.Controls.Add(b1);
            bar.Controls.Add(b2);
            bar.Controls.Add(status);

            p.Controls.Add(t);
            p.Controls.Add(bar);
            return p;
        }

        private static string AboutText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("打印机工具箱　1.0");
            sb.AppendLine();
            sb.AppendLine("十四个页签，各管一件事：");
            sb.AppendLine();
            sb.AppendLine("【校准 / 队列】");
            sb.AppendLine("· 扫描本网段，按 UUID / 序列号 / 型号认出网络打印机；队列端口指错地址时一键改到正确 IP。");
            sb.AppendLine("· 添加打印机（网络 IP、共享路径、USB），删除队列，设为默认，打测试页。");
            sb.AppendLine("· 所有写操作走多条路线（Add-PrinterPort / prnport.vbs / WMI），每条失败原因都写进日志。");
            sb.AppendLine();
            sb.AppendLine("【共享修复】");
            sb.AppendLine("· 九项常用的共享/打印服务修复，每项都标了副作用等级。");
            sb.AppendLine("· 改注册表前自动备份原值到 ProgramData\\PrinterToolbox\\backup，随时「还原上一次」。");
            sb.AppendLine("· 标「降安全」的项是把 Windows 的安全缓解关掉（比如 PrintNightmare 相关的那几条），");
            sb.AppendLine("  只在客户端实在改不动时用，用完最好还原。");
            sb.AppendLine();
            sb.AppendLine("【驱动检测】");
            sb.AppendLine("· ① 扫描设备：把本机打印队列和 PnP 设备（含没装驱动的）一起列出来。");
            sb.AppendLine("· ② 读驱动库：队列在用驱动 + 系统签名驱动库 + 你自己的驱动文件夹，三合一。");
            sb.AppendLine("· ③ 自动匹配：按型号词元和厂商给每台待装设备挑驱动，给不出就明说「库里没匹配」。");
            sb.AppendLine("· 装驱动：只装本地有 INF 的条目（pnputil /add-driver /install），需要管理员。");
            sb.AppendLine("· 驱动入口：只跳转打印机驱动网的站内搜索页，不代下、不代跑任何第三方安装包。");
            sb.AppendLine();
            sb.AppendLine("【队列与作业】");
            sb.AppendLine("· 左边列本机所有队列（端口、解析出的地址、在用驱动、状态），右边列每台队列的作业。");
            sb.AppendLine("· 作业可以暂停 / 继续 / 取消；队列可以暂停 / 恢复 / 清空，卡住的作业会标红。");
            sb.AppendLine("· 「删除失效端口」：端口地址已经对不上时，删掉旧端口和队列，再重新添加。");
            sb.AppendLine();
            sb.AppendLine("【设备体检】");
            sb.AppendLine("· 直接问设备要 IPP 属性和 SNMP 状态：型号、序列号、支持格式、接受新作业、耗材余量、总页数。");
            sb.AppendLine("· 地址可以手填，也可以「从队列导入」自动把本机所有网络打印机的地址填进去。");
            sb.AppendLine("· 耗材和各项属性分两列列出来，缺墨、缺纸、不接受作业都标成红色提醒。");
            sb.AppendLine();
            sb.AppendLine("【一键体检】");
            sb.AppendLine("· 一条命令把整台机器的打印子系统查一遍：队列、端口、驱动、IP、网络、作业、权限，逐项给结论和建议。");
            sb.AppendLine("· 顺手给出能一键修复的动作：重启 Spooler、清掉卡住的作业、设默认打印机（都在页内按钮上）。");
            sb.AppendLine("· 报告可以导出 HTML / JSON，勾选「打码」后把内网 IP、序列号、主机名换成占位符再导出。");
            sb.AppendLine();
            sb.AppendLine("【文档预检】");
            sb.AppendLine("· 批量看一个目录或一堆文件：格式、页数、生成器、是否加密、是不是扫描件。");
            sb.AppendLine("· 打印前先过一遍，能提前发现「扫成图片的 PDF」「加密打不开」「页数异常」，不必打到设备才知道。");
            sb.AppendLine();
            sb.AppendLine("【RAW 直发】");
            sb.AppendLine("· 绕过 Windows 队列和驱动，自己带 PJL 语言头把文件直接送到 9100 端口，再用页数差判断是否真的出纸。");
            sb.AppendLine("· 先「读设备语言」问设备支持什么，再按支持的语言自动挑一个最稳的（JPEG 优先）。");
            sb.AppendLine("· 注意：语言声明错了设备会直接丢文档 —— 这也是它能在驱动输出语言和设备接受语言对不上时兜底的原因。");
            sb.AppendLine();
            sb.AppendLine("【局域网发现】");
            sb.AppendLine("· 按网段并发扫 9100 / 631 / 515 / 80，命中的再用 SNMP 读型号；只知道「机器在这个网段」时用它定位 IP。");
            sb.AppendLine("· 双开页面也能用：扫描不写任何配置，纯粹只读探测，随时可停。");
            sb.AppendLine();
            sb.AppendLine("【事件日志】");
            sb.AppendLine("· 读 PrintService/Operational：307 = 作业已交给端口（不等于出纸）、842 = 打印处理器报错。");
            sb.AppendLine("· 支持只看错误、只看 307/842、导出成文本；读不到时提示需要管理员，并给一键打开事件查看器。");
            sb.AppendLine();
            sb.AppendLine("【端口管理】");
            sb.AppendLine("· 列出全部端口和地址，标出没有队列在用的孤儿端口。");
            sb.AppendLine("· 「改指到新 IP」= 建新端口 + 把挂在上面的队列整体改挂过去，打印机换地址时一次改完。");
            sb.AppendLine("· 也能按端口新建队列（选驱动），删除端口前会先检查有没有队列在用。");
            sb.AppendLine();
            sb.AppendLine("【备份迁移】");
            sb.AppendLine("· 把本机所有队列（名称 / 驱动 / 端口 / 地址）导出成一行一台的文本清单。");
            sb.AppendLine("· 换机器或重装系统后「从清单补建」：只补缺的，驱动不在本机会明确报出来；也能拿清单和现状对照。");
            sb.AppendLine();
            sb.AppendLine("【打印测试台】");
            sb.AppendLine("· 真发一张测试页，再用两道独立证据判断出没出纸：设备页数计数器前后差、PrintService 事件 307。");
            sb.AppendLine("· 只有页数真的涨了才算「真出纸」；事件有、页数没动 = 假成功，直接指向驱动语言不被设备接受。");
            sb.AppendLine();
            sb.AppendLine("【关于权限，别浪费时间】");
            sb.AppendLine("· 这个工具不需要常驻管理员：日常校准 IP、改名、打测试页都不需要。");
            sb.AppendLine("· 改注册表、防火墙、DISM、装驱动才要提权，需要时它会自己以管理员身份重开一个窗口。");
            sb.AppendLine("· 如果日志里出现「低完整性（受限）」——说明这个进程是被别的受限进程拉起来的，");
            sb.AppendLine("  写系统配置会一直失败。这种情况请直接在桌面上双击本程序。");
            sb.AppendLine();
            sb.AppendLine("【两个约定】");
            sb.AppendLine("· 管理类工具不猜：给不出结论就写「没匹配 / 未知」，不编一个看起来对的答案。");
            sb.AppendLine("· 危险操作（删队列、关安全缓解、装驱动）都会先弹确认，并把改了什么写进日志。");
            sb.AppendLine();
            sb.AppendLine("代码与说明：");
            sb.AppendLine("  https://github.com/2384418321/printer-toolbox       源码 / 文档 / 下载");
            sb.AppendLine("  <程序目录>\\PrinterToolbox.exe                     可执行文件");
            sb.AppendLine("  %ProgramData%\\PrinterToolbox                      备份 / 驱动库 / 日志");
            return sb.ToString();
        }
    }
}
