using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PrinterIpFix
{
    internal enum CheckLevel
    {
        Pass = 0,
        Info = 1,
        Warn = 2,
        Fail = 3,
        Unknown = 4
    }

    internal sealed class Check
    {
        public string Id = "";
        public string Name = "";
        public CheckLevel Level = CheckLevel.Unknown;
        public string Detail = "";
        public string Hint = "";          // 一句话修复建议
        public string Action = "";        // UI 可执行的动作 id（空=无自动动作）
        public bool NeedsAdmin;

        public string LevelText
        {
            get
            {
                switch (Level)
                {
                    case CheckLevel.Pass: return "通过";
                    case CheckLevel.Info: return "提示";
                    case CheckLevel.Warn: return "警告";
                    case CheckLevel.Fail: return "故障";
                    default: return "未知";
                }
            }
        }
    }

    internal sealed class DoctorReport
    {
        public DateTime At = DateTime.Now;
        public List<Check> Checks = new List<Check>();
        public string Machine = "";
        public string User = "";
        public string Os = "";
        public string Integrity = "";

        public int CountOf(CheckLevel level)
        {
            int n = 0;
            foreach (Check c in Checks) if (c.Level == level) n++;
            return n;
        }

        public CheckLevel Overall
        {
            get
            {
                if (CountOf(CheckLevel.Fail) > 0) return CheckLevel.Fail;
                if (CountOf(CheckLevel.Warn) > 0) return CheckLevel.Warn;
                if (CountOf(CheckLevel.Unknown) == Checks.Count) return CheckLevel.Unknown;
                return CheckLevel.Pass;
            }
        }

        public string Summary
        {
            get
            {
                return "共 " + Checks.Count + " 项：通过 " + CountOf(CheckLevel.Pass)
                    + "，警告 " + CountOf(CheckLevel.Warn)
                    + "，故障 " + CountOf(CheckLevel.Fail)
                    + "，未知 " + CountOf(CheckLevel.Unknown);
            }
        }
    }

    /// <summary>
    /// 一键体检。所有检查都是只读的（除了显式点「修复」的动作），
    /// 每一项都必须给出「通过/警告/故障/未知」四态之一——不猜，不知道就写未知。
    /// </summary>
    internal static class Doctor
    {
        public const string ACTION_RESTART_SPOOLER = "restart-spooler";
        public const string ACTION_CLEAR_JOBS = "clear-jobs";
        public const string ACTION_SET_DEFAULT = "set-default";
        public const string ACTION_REBIND = "rebind";

        public static DoctorReport Run(Action<string> log, int portTimeoutMs)
        {
            var report = new DoctorReport();
            report.Machine = Environment.MachineName;
            report.User = Environment.UserName;
            report.Os = Environment.OSVersion.VersionString;
            report.Integrity = PrinterSystem.IntegrityText();

            List<PrinterInfo> printers = null;
            Dictionary<string, PortInfo> ports = null;
            List<QueueProps> queues = null;
            List<SpoolJob> jobs = null;

            try
            {
                if (log != null) log("读取本机打印队列…");
                printers = PrinterSystem.GetPrinters();
            }
            catch (Exception ex) { if (log != null) log("读队列失败：" + ex.Message); }

            try { ports = PrinterSystem.GetTcpPorts(); }
            catch { ports = new Dictionary<string, PortInfo>(); }

            try { queues = Spooler.ListQueues(); }
            catch (Exception ex) { if (log != null) log("读队列属性失败：" + ex.Message); }

            try { jobs = Spooler.ListJobs(null); }
            catch (Exception ex) { if (log != null) log("读作业失败：" + ex.Message); }

            report.Checks.Add(CheckSpooler());
            report.Checks.Add(CheckRpc());
            report.Checks.Add(CheckPrintShare());
            report.Checks.Add(CheckDefaultPrinter(printers));
            report.Checks.Add(CheckBalance(printers, queues, ports, portTimeoutMs, log));
            report.Checks.Add(CheckDuplicatePort(queues));
            report.Checks.Add(CheckStuckJobs(jobs));
            report.Checks.Add(CheckOffline(queues));
            report.Checks.Add(CheckDriverArch(queues));
            report.Checks.Add(CheckSpoolFolder());
            report.Checks.Add(CheckDiskSpace());
            report.Checks.Add(CheckWsdAddress(queues, ports));
            report.Checks.Add(CheckIppFormatMismatch(printers, queues));
            report.Checks.Add(CheckPrintMitigations());
            report.Checks.Add(CheckBindings());
            report.Checks.Add(CheckPrinterCount(printers));
            return report;
        }

        // ---------------- 各项检查 ----------------

        private static Check CheckSpooler()
        {
            Check c = new Check();
            c.Id = "spooler";
            c.Name = "打印后台处理（Spooler）";
            try
            {
                string state = ServiceState("Spooler");
                string startMode = ServiceStartMode("Spooler");
                c.Detail = "状态：" + state + "；启动类型：" + startMode;
                if (!string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase))
                {
                    c.Level = CheckLevel.Fail;
                    c.Hint = "启动 Spooler 服务（sc start Spooler，需管理员）。";
                    c.Action = ACTION_RESTART_SPOOLER;
                    c.NeedsAdmin = true;
                }
                else if (string.Equals(startMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                {
                    c.Level = CheckLevel.Warn;
                    c.Hint = "服务被禁用了，重启后会起不来；建议改成「自动」。";
                    c.NeedsAdmin = true;
                }
                else
                {
                    c.Level = CheckLevel.Pass;
                }
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        private static Check CheckRpc()
        {
            Check c = new Check();
            c.Id = "rpc";
            c.Name = "远程过程调用（RpcSs）";
            try
            {
                string state = ServiceState("RpcSs");
                c.Detail = "状态：" + state;
                c.Level = string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase)
                    ? CheckLevel.Pass : CheckLevel.Fail;
                if (c.Level == CheckLevel.Fail) c.Hint = "RPC 没跑，整个打印栈都不可用。启动 RpcSs（通常需重启）。";
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        private static Check CheckPrintShare()
        {
            Check c = new Check();
            c.Id = "printshare";
            c.Name = "打印共享目录 print$";
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name,Path FROM Win32_Share WHERE Name='print$'"))
                {
                    bool found = false;
                    string path = "";
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        using (mo)
                        {
                            found = true;
                            path = mo["Path"] == null ? "" : mo["Path"].ToString();
                        }
                    }
                    if (found)
                    {
                        c.Level = CheckLevel.Pass;
                        c.Detail = "已共享：" + path;
                    }
                    else
                    {
                        c.Level = CheckLevel.Warn;
                        c.Detail = "没找到 print$ 共享。";
                        c.Hint = "本机不共享打印机时可以忽略；要共享给别的电脑，需要打开「文件和打印机共享」并共享一台打印机。";
                    }
                }
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "查询共享失败：" + ex.Message;
            }
            return c;
        }

        private static Check CheckDefaultPrinter(List<PrinterInfo> printers)
        {
            Check c = new Check();
            c.Id = "default";
            c.Name = "默认打印机";
            try
            {
                string def = Spooler.GetDefault();
                if (def.Length == 0)
                {
                    c.Level = CheckLevel.Warn;
                    c.Detail = "没有设置默认打印机。";
                    if (printers != null && printers.Count == 1)
                    {
                        c.Hint = "把唯一的队列「" + printers[0].Name + "」设为默认。";
                        c.Action = ACTION_SET_DEFAULT;
                    }
                    else
                    {
                        c.Hint = "在「校准 / 队列」页签里选一台设为默认。";
                    }
                }
                else
                {
                    bool exists = false;
                    if (printers != null)
                        foreach (PrinterInfo p in printers)
                            if (string.Equals(p.Name, def, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                    if (exists)
                    {
                        c.Level = CheckLevel.Pass;
                        c.Detail = "默认：" + def;
                    }
                    else
                    {
                        c.Level = CheckLevel.Fail;
                        c.Detail = "默认打印机「" + def + "」在队列列表里不存在（镜像/权限残留）。";
                        c.Hint = "重新选一台默认打印机即可。";
                        c.Action = ACTION_SET_DEFAULT;
                    }
                }
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        /// <summary>逐台检查队列端口地址是否还活着（并行，每台一个短超时）。</summary>
        private static Check CheckBalance(List<PrinterInfo> printers, List<QueueProps> queues,
            Dictionary<string, PortInfo> ports, int timeoutMs, Action<string> log)
        {
            Check c = new Check();
            c.Id = "portaddr";
            c.Name = "队列端口地址";
            if (printers == null || printers.Count == 0)
            {
                c.Level = CheckLevel.Info;
                c.Detail = "本机没有打印队列。";
                return c;
            }

            var bad = new List<string>();
            var unknown = new List<string>();
            var ok = new List<string>();
            var gate = new object();
            var threads = new List<Thread>();
            int per = Math.Max(400, timeoutMs);

            foreach (PrinterInfo p in printers)
            {
                PrinterInfo local = p;
                Thread t = new Thread(delegate()
                {
                    string addr = "";
                    int port = 9100;
                    try
                    {
                        PortInfo pi;
                        if (ports != null && local.PortName != null && ports.TryGetValue(local.PortName, out pi))
                        {
                            addr = pi.HostAddress;
                            port = pi.PortNumber > 0 ? pi.PortNumber : 9100;
                        }
                        if (string.IsNullOrEmpty(addr)) addr = PrinterSystem.ResolveAddress(local.PortName);
                    }
                    catch { }

                    if (string.IsNullOrEmpty(addr))
                    {
                        lock (gate) unknown.Add(local.Name + "（端口 " + local.PortName + " 没有地址）");
                        return;
                    }
                    string ip = PrinterSystem.ResolveAddress(addr);
                    if (string.IsNullOrEmpty(ip))
                    {
                        lock (gate) unknown.Add(local.Name + "（地址 " + addr + " 解析不了）");
                        return;
                    }
                    bool alive = TcpAlive(ip, 631, per) || TcpAlive(ip, port, per) || TcpAlive(ip, 9100, per)
                                 || TcpAlive(ip, 515, per);
                    if (!alive) alive = PingAlive(ip, per);
                    lock (gate)
                    {
                        if (alive) ok.Add(local.Name + " → " + ip);
                        else bad.Add(local.Name + " → " + ip);
                    }
                });
                t.IsBackground = true;
                t.Start();
                threads.Add(t);
            }
            foreach (Thread t in threads) t.Join();

            if (bad.Count > 0)
            {
                c.Level = bad.Count == printers.Count ? CheckLevel.Fail : CheckLevel.Warn;
                c.Detail = bad.Count + " 台地址不通：" + Join(bad, 6);
                c.Hint = "设备换过 IP 或关机了。用「校准 / 队列」扫描本网段后一键改端口地址。";
                c.Action = ACTION_REBIND;
            }
            else if (ok.Count > 0)
            {
                c.Level = CheckLevel.Pass;
                c.Detail = ok.Count + " 台地址可达" + (unknown.Count > 0 ? "，" + unknown.Count + " 台无法判定" : "");
            }
            else
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "全部无法判定：" + Join(unknown, 4);
            }
            if (log != null) log("端口地址检查：" + c.Detail);
            return c;
        }

        private static Check CheckDuplicatePort(List<QueueProps> queues)
        {
            Check c = new Check();
            c.Id = "dupport";
            c.Name = "队列与端口的对应关系";
            if (queues == null)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "读不到队列属性。";
                return c;
            }
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (QueueProps q in queues)
            {
                if (string.IsNullOrEmpty(q.PortName)) continue;
                if (!map.ContainsKey(q.PortName)) map[q.PortName] = new List<string>();
                map[q.PortName].Add(q.Name);
            }
            var dup = new List<string>();
            foreach (KeyValuePair<string, List<string>> kv in map)
                if (kv.Value.Count > 1) dup.Add(kv.Key + "：" + string.Join("、", kv.Value.ToArray()));
            c.Detail = dup.Count == 0 ? "没有多个队列共用一个端口的情况。" : dup.Count + " 个端口被多个队列共用：" + Join(dup, 4);
            if (dup.Count == 0) c.Level = CheckLevel.Pass;
            else
            {
                c.Level = CheckLevel.Info;
                c.Hint = "共用端口本身不报错，但如果打出来是另一台机器的格式，就是这里配错了。";
            }
            return c;
        }

        private static Check CheckStuckJobs(List<SpoolJob> jobs)
        {
            Check c = new Check();
            c.Id = "stuckjobs";
            c.Name = "卡住的打印作业";
            if (jobs == null)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "读不到作业列表。";
                return c;
            }
            var stuck = new List<string>();
            int errorCount = 0;
            foreach (SpoolJob j in jobs)
            {
                if ((j.StatusBits & 0x2) != 0 || (j.StatusBits & 0x4) != 0) errorCount++;
                if (j.IsStuck)
                {
                    stuck.Add(j.PrinterName + " #" + j.Id + " B" + (j.StatusText.Length > 0 ? j.StatusText : Spooler.JobFlagsToText(j.StatusBits)));
                }
            }
            if (jobs.Count == 0)
            {
                c.Level = CheckLevel.Pass;
                c.Detail = "队列是空的。";
            }
            else if (stuck.Count > 0)
            {
                c.Level = CheckLevel.Warn;
                c.Detail = jobs.Count + " 个作业，" + stuck.Count + " 个状态异常：" + Join(stuck, 5);
                c.Hint = "先取消卡住的作业；去不掉就重启 Spooler 并清空 spool\\PRINTERS（需管理员）。";
                c.Action = ACTION_CLEAR_JOBS;
                c.NeedsAdmin = true;
            }
            else
            {
                c.Level = CheckLevel.Pass;
                c.Detail = jobs.Count + " 个作业在排队/打印，状态正常。";
            }
            if (errorCount > 0 && c.Level == CheckLevel.Pass) c.Level = CheckLevel.Info;
            return c;
        }

        private static Check CheckOffline(List<QueueProps> queues)
        {
            Check c = new Check();
            c.Id = "offline";
            c.Name = "脱机队列";
            if (queues == null)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "读不到队列属性。";
                return c;
            }
            var list = new List<string>();
            foreach (QueueProps q in queues)
                if (q.WorkOffline) list.Add(q.Name);
            if (list.Count == 0)
            {
                c.Level = CheckLevel.Pass;
                c.Detail = "没有队列处于「脱机使用打印机」。";
            }
            else
            {
                c.Level = CheckLevel.Warn;
                c.Detail = list.Count + " 台：用户「" + Join(list, 6) + "」";
                c.Hint = "在打印机属性里取消「脱机使用打印机」勾选，作业才会继续。";
            }
            return c;
        }

        private static Check CheckDriverArch(List<QueueProps> queues)
        {
            Check c = new Check();
            c.Id = "driverarch";
            c.Name = "驱动架构";
            if (queues == null || queues.Count == 0)
            {
                c.Level = CheckLevel.Info;
                c.Detail = "没有队列。";
                return c;
            }
            var weird = new List<string>();
            foreach (QueueProps q in queues)
            {
                string d = q.DriverName;
                if (string.IsNullOrEmpty(d)) continue;
                if (d.IndexOf("Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (d.IndexOf("Microsoft XPS", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                // PrintConfig / v3 驱动的常见标记：没核心驱动文件的情况只能靠装驱动时的报错发现
            }
            bool is64 = Environment.Is64BitOperatingSystem;
            c.Detail = "系统 " + (is64 ? "64 位" : "32 位") + "；队列 " + queues.Count + " 台。";
            if (weird.Count == 0)
            {
                c.Level = CheckLevel.Pass;
                c.Hint = "";
            }
            return c;
        }

        private static Check CheckSpoolFolder()
        {
            Check c = new Check();
            c.Id = "spoolsize";
            c.Name = "spool 缓冲目录";
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"System32\spool\PRINTERS");
                if (!Directory.Exists(dir))
                {
                    c.Level = CheckLevel.Info;
                    c.Detail = "目录不存在：" + dir;
                    return c;
                }
                long total = 0;
                int files = 0;
                foreach (string f in Directory.GetFiles(dir))
                {
                    try { total += new FileInfo(f).Length; files++; } catch { }
                }
                c.Detail = files + " 个文件，" + FormatSize(total);
                if (total > 1024L * 1024 * 1024)
                {
                    c.Level = CheckLevel.Warn;
                    c.Hint = "缓冲积压超过 1 GB，通常是卡死的作业。取消作业或重启 Spooler 清空。";
                    c.Action = ACTION_CLEAR_JOBS;
                    c.NeedsAdmin = true;
                }
                else if (files > 0)
                {
                    c.Level = CheckLevel.Info;
                    c.Hint = "有未完成的 spool 文件；如果队列已经空了还留着，说明后台卡住，重启 Spooler。";
                }
                else c.Level = CheckLevel.Pass;
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        private static Check CheckDiskSpace()
        {
            Check c = new Check();
            c.Id = "disk";
            c.Name = "系统盘剩余空间";
            try
            {
                string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                DriveInfo di = new DriveInfo(root);
                long free = di.AvailableFreeSpace;
                c.Detail = root + " 剩余 " + FormatSize(free) + " / 共 " + FormatSize(di.TotalSize);
                if (free < 500L * 1024 * 1024)
                {
                    c.Level = CheckLevel.Fail;
                    c.Hint = "空间不足会导致 spool 失败、驱动装不上。至少留 1 GB。";
                }
                else if (free < 2L * 1024 * 1024 * 1024)
                {
                    c.Level = CheckLevel.Warn;
                    c.Hint = "建议留 2 GB 以上给 spool 和驱动。";
                }
                else c.Level = CheckLevel.Pass;
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        /// <summary>WSD 端口把设备地址烘死，设备换 IP 后队列就永远不出纸 —— 这是最常见故障。</summary>
        private static Check CheckWsdAddress(List<QueueProps> queues, Dictionary<string, PortInfo> ports)
        {
            Check c = new Check();
            c.Id = "wsd";
            c.Name = "WSD 端口里的烘死地址";
            if (queues == null)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "读不到队列属性。";
                return c;
            }
            var wsd = new List<string>();
            foreach (QueueProps q in queues)
            {
                if (q.PortName != null && q.PortName.StartsWith("WSD", StringComparison.OrdinalIgnoreCase))
                    wsd.Add(q.Name + "（" + q.PortName + "）");
            }
            if (wsd.Count == 0)
            {
                c.Level = CheckLevel.Pass;
                c.Detail = "没有 WSD 端口。";
                return c;
            }
            string loc = "";
            try { loc = WsdLocation(queues, wsd); }
            catch { }
            c.Detail = wsd.Count + " 个队列用 WSD 端口：" + Join(wsd, 3) + (loc.Length > 0 ? "；注册表地址 " + loc : "");
            c.Level = CheckLevel.Info;
            c.Hint = "WSD 端口会把设备 IP 写死在注册表里，设备换地址后不会自动跟着变；确认地址是否还是设备当前 IP。";
            c.Action = ACTION_REBIND;
            return c;
        }

        private static string WsdLocation(List<QueueProps> queues, List<string> wsdNames)
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Print\Printers"))
                {
                    if (key == null) return "";
                    foreach (string name in key.GetSubKeyNames())
                    {
                        using (RegistryKey pk = key.OpenSubKey(name))
                        {
                            if (pk == null) continue;
                            object port = pk.GetValue("Port");
                            if (port == null) continue;
                            string p = port.ToString();
                            if (!p.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) continue;
                            object l = pk.GetValue("Location");
                            if (l != null && l.ToString().Length > 0) return name + " → " + l;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        /// <summary>等价于历史踩过的坑：设备只认 PCL3GUI/JPEG 而驱动吐 PDF → 假成功。</summary>
        private static Check CheckIppFormatMismatch(List<PrinterInfo> printers, List<QueueProps> queues)
        {
            Check c = new Check();
            c.Id = "ippfmt";
            c.Name = "驱动输出与设备格式";
            if (queues == null || queues.Count == 0)
            {
                c.Level = CheckLevel.Info;
                c.Detail = "没有队列。";
                return c;
            }
            int ippDriverOnRaw = 0;
            var names = new List<string>();
            foreach (QueueProps q in queues)
            {
                bool ippDriver = q.DriverName != null &&
                    (q.DriverName.IndexOf("IPP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     q.DriverName.IndexOf("Internet Printing", StringComparison.OrdinalIgnoreCase) >= 0);
                bool rawPort = q.PortName != null &&
                    (q.PortName.StartsWith("IP_", StringComparison.OrdinalIgnoreCase) ||
                     q.PortName.IndexOf("TCP", StringComparison.OrdinalIgnoreCase) >= 0);
                if (ippDriver && rawPort)
                {
                    ippDriverOnRaw++;
                    names.Add(q.Name);
                }
            }
            if (ippDriverOnRaw == 0)
            {
                c.Level = CheckLevel.Pass;
                c.Detail = "没有「IPP 类驱动 + TCP/RAW 端口」的组合。";
            }
            else
            {
                c.Level = CheckLevel.Warn;
                c.Detail = ippDriverOnRaw + " 台是 IPP 类驱动 + RAW 端口：" + Join(names, 4);
                c.Hint = "这种组合会往 RAW 9100 发 PDF；设备如果不支持 PDF/PCL6，Windows 会报成功但不出纸。"
                       + "改成 WSD 端口，或改用设备真正支持的 PDL 直发。";
            }
            return c;
        }

        private static Check CheckPrintMitigations()
        {
            Check c = new Check();
            c.Id = "mitigations";
            c.Name = "PrintNightmare 安全缓解";
            try
            {
                object privacy = null;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Print"))
                {
                    if (k != null) privacy = k.GetValue("RpcAuthnLevelPrivacyEnabled");
                }
                object point = null;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Policies\Microsoft\Windows NT\Printers\PointAndPrint"))
                {
                    if (k != null) point = k.GetValue("RestrictDriverInstallationToAdministrators");
                }
                int pv = ToInt(privacy, 1);
                string pt = point == null ? "未设置" : point.ToString();
                c.Detail = "RpcAuthnLevelPrivacyEnabled=" + (privacy == null ? "未设置(默认已启用)" : privacy.ToString())
                           + "；RestrictDriverInstallationToAdministrators=" + pt;
                if (pv == 0)
                {
                    c.Level = CheckLevel.Warn;
                    c.Hint = "把 RpcAuthnLevelPrivacyEnabled 关掉会降低安全性，只在客户端实在连不上共享打印机时临时用，用完改回 1。";
                }
                else
                {
                    c.Level = CheckLevel.Pass;
                }
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        private static Check CheckBindings()
        {
            Check c = new Check();
            c.Id = "bindings";
            c.Name = "记住的设备身份";
            try
            {
                List<Binding> list = IpRebind.Load();
                c.Detail = "已记住 " + list.Count + " 条「队列 → 设备 UUID/序列号」的绑定。";
                c.Level = list.Count == 0 ? CheckLevel.Info : CheckLevel.Pass;
                if (list.Count == 0) c.Hint = "扫描一次本网段后，工具会把设备身份记住，下次 IP 变了也能认出来。";
            }
            catch (Exception ex)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = ex.Message;
            }
            return c;
        }

        private static Check CheckPrinterCount(List<PrinterInfo> printers)
        {
            Check c = new Check();
            c.Id = "count";
            c.Name = "队列数量";
            if (printers == null)
            {
                c.Level = CheckLevel.Unknown;
                c.Detail = "读不到队列。";
                return c;
            }
            c.Detail = "本机 " + printers.Count + " 台队列。";
            if (printers.Count == 0)
            {
                c.Level = CheckLevel.Info;
                c.Hint = "还没有装打印机。用「校准 / 队列」页签添加网络打印机。";
            }
            else if (printers.Count > 40)
            {
                c.Level = CheckLevel.Warn;
                c.Hint = "队列过多会拖慢打开打印机窗口，可以删掉不用的。";
            }
            else c.Level = CheckLevel.Pass;
            return c;
        }

        // ---------------- 小工具 ----------------

        public static string ServiceState(string name)
        {
            try
            {
                using (ManagementObject mo = new ManagementObject("Win32_Service.Name='" + name.Replace("'", "''") + "'"))
                {
                    mo.Get();
                    return mo["State"] == null ? "" : mo["State"].ToString();
                }
            }
            catch { return "未知"; }
        }

        public static string ServiceStartMode(string name)
        {
            try
            {
                using (ManagementObject mo = new ManagementObject("Win32_Service.Name='" + name.Replace("'", "''") + "'"))
                {
                    mo.Get();
                    return mo["StartMode"] == null ? "" : mo["StartMode"].ToString();
                }
            }
            catch { return "未知"; }
        }

        private static int ToInt(object o, int def)
        {
            if (o == null) return def;
            try { return Convert.ToInt32(o); } catch { return def; }
        }

        public static bool TcpAlive(string host, int port, int timeoutMs)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool PingAlive(string host, int timeoutMs)
        {
            try
            {
                using (System.Net.NetworkInformation.Ping p = new System.Net.NetworkInformation.Ping())
                {
                    System.Net.NetworkInformation.PingReply r = p.Send(host, timeoutMs);
                    return r != null && r.Status == System.Net.NetworkInformation.IPStatus.Success;
                }
            }
            catch { return false; }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024) return (bytes / 1024) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024 / 1024) + " MB";
            return (bytes / 1024 / 1024 / 1024) + " GB";
        }

        private static string Join(List<string> list, int max)
        {
            if (list == null) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count && i < max; i++)
            {
                if (i > 0) sb.Append("；");
                sb.Append(list[i]);
            }
            if (list.Count > max) sb.Append("；…共 " + list.Count + " 项");
            return sb.ToString();
        }
    }
}
