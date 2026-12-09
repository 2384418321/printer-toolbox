using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PrinterIpFix
{
    /// <summary>打印队列里的一个作业（来自 spooler，不是 IPP）。</summary>
    internal sealed class SpoolJob
    {
        public string PrinterName = "";
        public int Id;
        public string Document = "";
        public string User = "";
        public string Datatype = "";
        public string StatusText = "";
        public uint StatusBits;
        public int TotalPages;
        public int PagesPrinted;
        public long SizeBytes;
        public DateTime Submitted = DateTime.MinValue;

        public string SizeText
        {
            get
            {
                if (SizeBytes < 1024) return SizeBytes + " B";
                if (SizeBytes < 1024 * 1024) return (SizeBytes / 1024) + " KB";
                return (SizeBytes / 1024 / 1024) + " MB";
            }
        }

        public bool IsStuck
        {
            get
            {
                // Error(0x2) / Deleting(0x4) / Printing(0x10) / Offline(0x20) /
                // Blocked(0x200) / UserIntervention(0x400) / Retained(0x2000)
                uint mask = 0x2 | 0x4 | 0x10 | 0x20 | 0x200 | 0x400 | 0x2000;
                return (StatusBits & mask) != 0;
            }
        }
    }

    /// <summary>队列的详细属性（PRINTER_INFO_2）。</summary>
    internal sealed class QueueProps
    {
        public string Name = "";
        public string PortName = "";
        public string DriverName = "";
        public string ShareName = "";
        public string Comment = "";
        public string Location = "";
        public string SeparatorFile = "";
        public string PrintProcessor = "";
        public string Datatype = "";
        public string Parameters = "";
        public uint Priority = 1;
        public uint DefaultPriority;
        public uint Attributes;
        public uint Status;
        public uint Jobs;
        public uint StartTime;
        public uint UntilTime;

        public bool KeepPrinted { get { return (Attributes & 0x00000200) != 0; } }
        public bool WorkOffline { get { return (Attributes & 0x00000400) != 0; } }
        public bool Shared { get { return (Attributes & 0x00000008) != 0; } }
        public bool Published { get { return (Attributes & 0x00001000) != 0; } }
        public bool RawOnly { get { return (Attributes & 0x00002000) != 0; } }
        public bool Queued { get { return (Attributes & 0x00000001) != 0; } }

        public string StatusText { get { return Spooler.StatusFlagsToText(Status); } }
    }

    internal sealed class PortEntry
    {
        public string Name = "";
        public string Monitor = "";
        public string Description = "";
        public uint Type;
    }

    /// <summary>
    /// 直接调 spooler API（winspool.drv）。比 WMI 快、比 PowerShell 稳，而且能拿到
    /// WMI 不给的字段（KeepPrinted 标志、SeparatorFile、Job 的 Status 位）。
    /// 所有调用失败都返回 false/空集合，并把原因写 LastError，不抛异常。
    /// </summary>
    internal static class Spooler
    {
        public static string LastError = "";

        // ---------------- 结构体 ----------------

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_INFO_2W
        {
            public string pServerName;
            public string pPrinterName;
            public string pShareName;
            public string pPortName;
            public string pDriverName;
            public string pComment;
            public string pLocation;
            public IntPtr pDevMode;
            public string pSepFile;
            public string pPrintProcessor;
            public string pDatatype;
            public string pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes;
            public uint Priority;
            public uint DefaultPriority;
            public uint StartTime;
            public uint UntilTime;
            public uint Status;
            public uint cJobs;
            public uint AveragePPM;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct JOB_INFO_1W
        {
            public uint JobId;
            public string pPrinterName;
            public string pMachineName;
            public string pUserName;
            public string pDocument;
            public string pDatatype;
            public string pStatus;
            public uint Status;
            public uint Priority;
            public uint Position;
            public uint TotalPages;
            public uint PagesPrinted;
            public SYSTEMTIME Submitted;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PORT_INFO_2W
        {
            public string pPortName;
            public string pMonitorName;
            public string pDescription;
            public uint fPortType;
            public uint Reserved;
        }

        // ---------------- P/Invoke ----------------

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

        [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool EnumPrinters(int Flags, string Name, int Level, IntPtr pPrinterEnum,
            int cbBuf, out int pcbNeeded, out int pcReturned);

        [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetPrinter(IntPtr hPrinter, int Level, IntPtr pPrinter, int cbBuf, out int pcbNeeded);

        [DllImport("winspool.drv", EntryPoint = "SetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetPrinter(IntPtr hPrinter, int Level, IntPtr pPrinter, int Command);

        [DllImport("winspool.drv", EntryPoint = "EnumJobsW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool EnumJobs(IntPtr hPrinter, int FirstJob, int NoJobs, int Level,
            IntPtr pJob, int cbBuf, out int pcbNeeded, out int pcReturned);

        [DllImport("winspool.drv", EntryPoint = "SetJobW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetJob(IntPtr hPrinter, int JobId, int Level, IntPtr pJobInfo, int Command);

        [DllImport("winspool.drv", EntryPoint = "EnumPortsW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool EnumPorts(string pName, int Level, IntPtr pPorts, int cbBuf,
            out int pcbNeeded, out int pcReturned);

        [DllImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetDefaultPrinter(StringBuilder pszBuffer, ref int pcchBuffer);

        // ---------------- 常量 ----------------

        private const int PRINTER_ENUM_LOCAL = 0x00000002;
        private const int PRINTER_ENUM_CONNECTIONS = 0x00000004;

        public const int JOB_CONTROL_PAUSE = 1;
        public const int JOB_CONTROL_RESUME = 2;
        public const int JOB_CONTROL_CANCEL = 3;
        public const int JOB_CONTROL_RESTART = 4;
        public const int JOB_CONTROL_DELETE = 5;

        public const int PRINTER_CONTROL_PAUSE = 1;
        public const int PRINTER_CONTROL_RESUME = 2;
        public const int PRINTER_CONTROL_PURGE = 3;

        // ---------------- 公共方法 ----------------

        /// <summary>所有本地 + 已连接共享队列的详细属性。失败返回空表。</summary>
        public static List<QueueProps> ListQueues()
        {
            LastError = "";
            var list = new List<QueueProps>();
            int flags = PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS;

            int needed = 0, returned = 0;
            EnumPrinters(flags, null, 2, IntPtr.Zero, 0, out needed, out returned);
            if (needed <= 0)
            {
                LastError = "EnumPrinters 探测缓冲区失败，win32=" + Marshal.GetLastWin32Error();
                return list;
            }

            IntPtr buf = Marshal.AllocHGlobal(needed);
            try
            {
                if (!EnumPrinters(flags, null, 2, buf, needed, out needed, out returned))
                {
                    LastError = "EnumPrinters(level=2) 失败，win32=" + Marshal.GetLastWin32Error();
                    return list;
                }
                int stride = Marshal.SizeOf(typeof(PRINTER_INFO_2W));
                for (int i = 0; i < returned; i++)
                {
                    IntPtr p = (IntPtr)(buf.ToInt64() + (long)stride * i);
                    PRINTER_INFO_2W raw = (PRINTER_INFO_2W)Marshal.PtrToStructure(p, typeof(PRINTER_INFO_2W));
                    QueueProps q = new QueueProps();
                    q.Name = raw.pPrinterName == null ? "" : raw.pPrinterName;
                    q.PortName = raw.pPortName == null ? "" : raw.pPortName;
                    q.DriverName = raw.pDriverName == null ? "" : raw.pDriverName;
                    q.ShareName = raw.pShareName == null ? "" : raw.pShareName;
                    q.Comment = raw.pComment == null ? "" : raw.pComment;
                    q.Location = raw.pLocation == null ? "" : raw.pLocation;
                    q.SeparatorFile = raw.pSepFile == null ? "" : raw.pSepFile;
                    q.PrintProcessor = raw.pPrintProcessor == null ? "" : raw.pPrintProcessor;
                    q.Datatype = raw.pDatatype == null ? "" : raw.pDatatype;
                    q.Parameters = raw.pParameters == null ? "" : raw.pParameters;
                    q.Attributes = raw.Attributes;
                    q.Priority = raw.Priority;
                    q.DefaultPriority = raw.DefaultPriority;
                    q.Status = raw.Status;
                    q.Jobs = raw.cJobs;
                    q.StartTime = raw.StartTime;
                    q.UntilTime = raw.UntilTime;
                    list.Add(q);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return list;
        }

        /// <summary>读单个队列的属性。</summary>
        public static QueueProps GetQueue(string printer)
        {
            LastError = "";
            IntPtr h;
            if (!OpenPrinter(printer, out h, IntPtr.Zero))
            {
                LastError = "打开队列失败，win32=" + Marshal.GetLastWin32Error();
                return null;
            }
            try
            {
                int needed = 0;
                GetPrinter(h, 2, IntPtr.Zero, 0, out needed);
                if (needed <= 0)
                {
                    LastError = "GetPrinter 探测失败，win32=" + Marshal.GetLastWin32Error();
                    return null;
                }
                IntPtr buf = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!GetPrinter(h, 2, buf, needed, out needed))
                    {
                        LastError = "GetPrinter 失败，win32=" + Marshal.GetLastWin32Error();
                        return null;
                    }
                    PRINTER_INFO_2W raw = (PRINTER_INFO_2W)Marshal.PtrToStructure(buf, typeof(PRINTER_INFO_2W));
                    QueueProps q = new QueueProps();
                    q.Name = raw.pPrinterName == null ? "" : raw.pPrinterName;
                    q.PortName = raw.pPortName == null ? "" : raw.pPortName;
                    q.DriverName = raw.pDriverName == null ? "" : raw.pDriverName;
                    q.ShareName = raw.pShareName == null ? "" : raw.pShareName;
                    q.Comment = raw.pComment == null ? "" : raw.pComment;
                    q.Location = raw.pLocation == null ? "" : raw.pLocation;
                    q.SeparatorFile = raw.pSepFile == null ? "" : raw.pSepFile;
                    q.PrintProcessor = raw.pPrintProcessor == null ? "" : raw.pPrintProcessor;
                    q.Datatype = raw.pDatatype == null ? "" : raw.pDatatype;
                    q.Parameters = raw.pParameters == null ? "" : raw.pParameters;
                    q.Attributes = raw.Attributes;
                    q.Priority = raw.Priority;
                    q.DefaultPriority = raw.DefaultPriority;
                    q.Status = raw.Status;
                    q.Jobs = raw.cJobs;
                    q.StartTime = raw.StartTime;
                    q.UntilTime = raw.UntilTime;
                    return q;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                ClosePrinter(h);
            }
        }

        /// <summary>枚举某个队列（或全部队列）的作业。</summary>
        public static List<SpoolJob> ListJobs(string printer)
        {
            var all = new List<SpoolJob>();
            LastError = "";
            List<string> targets = new List<string>();
            if (!string.IsNullOrEmpty(printer)) targets.Add(printer);
            else
            {
                foreach (QueueProps q in ListQueues()) targets.Add(q.Name);
            }
            foreach (string name in targets)
            {
                List<SpoolJob> one = ListJobsOne(name);
                if (one != null) all.AddRange(one);
            }
            all.Sort(delegate(SpoolJob a, SpoolJob b)
            {
                int c = string.Compare(a.PrinterName, b.PrinterName, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return a.Id.CompareTo(b.Id);
            });
            return all;
        }

        private static List<SpoolJob> ListJobsOne(string printer)
        {
            var jobs = new List<SpoolJob>();
            IntPtr h;
            if (!OpenPrinter(printer, out h, IntPtr.Zero)) return jobs;
            try
            {
                int needed = 0, returned = 0;
                EnumJobs(h, 0, 999, 1, IntPtr.Zero, 0, out needed, out returned);
                if (needed <= 0) return jobs;
                IntPtr buf = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!EnumJobs(h, 0, 999, 1, buf, needed, out needed, out returned)) return jobs;
                    int stride = Marshal.SizeOf(typeof(JOB_INFO_1W));
                    for (int i = 0; i < returned; i++)
                    {
                        IntPtr p = (IntPtr)(buf.ToInt64() + (long)stride * i);
                        JOB_INFO_1W raw = (JOB_INFO_1W)Marshal.PtrToStructure(p, typeof(JOB_INFO_1W));
                        SpoolJob j = new SpoolJob();
                        j.PrinterName = printer;
                        j.Id = (int)raw.JobId;
                        j.Document = raw.pDocument == null ? "" : raw.pDocument;
                        j.User = raw.pUserName == null ? "" : raw.pUserName;
                        j.Datatype = raw.pDatatype == null ? "" : raw.pDatatype;
                        j.StatusBits = raw.Status;
                        j.StatusText = raw.pStatus == null ? "" : raw.pStatus;
                        j.TotalPages = (int)raw.TotalPages;
                        j.PagesPrinted = (int)raw.PagesPrinted;
                        SYSTEMTIME st = raw.Submitted;
                        try
                        {
                            if (st.wYear >= 1601 && st.wMonth >= 1 && st.wMonth <= 12)
                                j.Submitted = new DateTime(st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond);
                        }
                        catch { }
                        jobs.Add(j);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                ClosePrinter(h);
            }
            return jobs;
        }

        /// <summary>暂停 / 继续 / 取消 / 重启 一个作业。</summary>
        public static bool JobControl(string printer, int jobId, int command, out string message)
        {
            message = "";
            IntPtr h;
            if (!OpenPrinter(printer, out h, IntPtr.Zero))
            {
                message = "打开队列失败，win32=" + Marshal.GetLastWin32Error();
                return false;
            }
            try
            {
                if (!SetJob(h, jobId, 0, IntPtr.Zero, command))
                {
                    int err = Marshal.GetLastWin32Error();
                    message = "SetJob 失败，win32=" + err + "（" + Win32Text(err) + "）";
                    if (err == 5) message += "　需要管理员权限。";
                    return false;
                }
                message = "已提交";
                return true;
            }
            finally
            {
                ClosePrinter(h);
            }
        }

        /// <summary>暂停 / 继续 / 清空 整个队列（Purge 需要管理员）。</summary>
        public static bool QueueControl(string printer, int command, out string message)
        {
            message = "";
            IntPtr h;
            if (!OpenPrinter(printer, out h, IntPtr.Zero))
            {
                message = "打开队列失败，win32=" + Marshal.GetLastWin32Error();
                return false;
            }
            try
            {
                if (!SetPrinter(h, 0, IntPtr.Zero, command))
                {
                    int err = Marshal.GetLastWin32Error();
                    message = "SetPrinter 失败，win32=" + err + "（" + Win32Text(err) + "）";
                    if (err == 5) message += "　需要管理员权限。";
                    return false;
                }
                message = "已提交";
                return true;
            }
            finally
            {
                ClosePrinter(h);
            }
        }

        /// <summary>枚举所有端口（含 WSD / USB / TCP 标准口）。</summary>
        public static List<PortEntry> EnumPortList()
        {
            var list = new List<PortEntry>();
            LastError = "";
            int needed = 0, returned = 0;
            EnumPorts(null, 2, IntPtr.Zero, 0, out needed, out returned);
            if (needed <= 0)
            {
                LastError = "EnumPorts 探测失败，win32=" + Marshal.GetLastWin32Error();
                return list;
            }
            IntPtr buf = Marshal.AllocHGlobal(needed);
            try
            {
                if (!EnumPorts(null, 2, buf, needed, out needed, out returned))
                {
                    LastError = "EnumPorts 失败，win32=" + Marshal.GetLastWin32Error();
                    return list;
                }
                int stride = Marshal.SizeOf(typeof(PORT_INFO_2W));
                for (int i = 0; i < returned; i++)
                {
                    IntPtr p = (IntPtr)(buf.ToInt64() + (long)stride * i);
                    PORT_INFO_2W raw = (PORT_INFO_2W)Marshal.PtrToStructure(p, typeof(PORT_INFO_2W));
                    PortEntry e = new PortEntry();
                    e.Name = raw.pPortName == null ? "" : raw.pPortName;
                    e.Monitor = raw.pMonitorName == null ? "" : raw.pMonitorName;
                    e.Description = raw.pDescription == null ? "" : raw.pDescription;
                    e.Type = raw.fPortType;
                    list.Add(e);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return list;
        }

        /// <summary>默认打印机名，没设置返回空串。</summary>
        public static string GetDefault()
        {
            int size = 0;
            GetDefaultPrinter(null, ref size);
            if (size <= 0) return "";
            StringBuilder sb = new StringBuilder(size);
            if (GetDefaultPrinter(sb, ref size)) return sb.ToString();
            return "";
        }

        // ---------------- spooler 维护 ----------------

        /// <summary>卡死作业清理：停 spooler → 删 spool 文件 → 起 spooler。需要管理员。</summary>
        public static bool RestartSpooler(out string message)
        {
            var lines = new List<string>();
            bool stopped = ServiceControl("Spooler", true, lines);
            if (!stopped)
            {
                message = string.Join("\r\n", lines.ToArray());
                return false;
            }
            int deleted = 0;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"System32\spool\PRINTERS");
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        try { File.Delete(f); deleted++; }
                        catch (Exception ex) { lines.Add("删不掉 " + Path.GetFileName(f) + "：" + ex.Message); }
                    }
                }
                else lines.Add("spool\\PRINTERS 不存在（可能已被清理）。");
            }
            catch (Exception ex) { lines.Add("清 spool 目录异常：" + ex.Message); }

            bool started = ServiceControl("Spooler", false, lines);
            lines.Insert(0, "已删除 spool 文件 " + deleted + " 个。");
            lines.Insert(0, started ? "spooler 已重启。" : "spooler 未能启动。");
            message = string.Join("\r\n", lines.ToArray());
            return started;
        }

        /// <summary>启动 / 停止服务。走 WMI，避免依赖 System.ServiceProcess。</summary>
        public static bool ServiceControl(string serviceName, bool stop, List<string> log)
        {
            try
            {
                string query = "SELECT * FROM Win32_Service WHERE Name='" + serviceName.Replace("'", "''") + "'";
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        using (mo)
                        {
                            string state = mo["State"] == null ? "" : mo["State"].ToString();
                            bool running = string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase);
                            if (stop && !running)
                            {
                                if (log != null) log.Add(serviceName + " 本来就是停止状态。");
                                return true;
                            }
                            if (!stop && running)
                            {
                                if (log != null) log.Add(serviceName + " 本来就在运行。");
                                return true;
                            }
                            string method = stop ? "StopService" : "StartService";
                            object ret = mo.InvokeMethod(method, null, null);
                            int code = 0;
                            try { code = Convert.ToInt32(ret); } catch { }
                            if (log != null) log.Add(serviceName + " " + method + " → 返回 " + code);
                            if (code != 0 && code != 5) return false;  // 5 = 已停止/已启动
                            WaitService(serviceName, !stop, 20);
                            return true;
                        }
                    }
                }
                if (log != null) log.Add("没找到服务 " + serviceName + "。");
                return false;
            }
            catch (Exception ex)
            {
                if (log != null) log.Add("服务操作异常：" + ex.Message);
                return false;
            }
        }

        private static void WaitService(string name, bool running, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                bool ok;
                try
                {
                    using (ManagementObject mo = new ManagementObject("Win32_Service.Name='" + name + "'"))
                    {
                        mo.Get();
                        string state = mo["State"] == null ? "" : mo["State"].ToString();
                        ok = string.Equals(state, running ? "Running" : "Stopped", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch { ok = false; }
                if (ok) return;
                Thread.Sleep(250);
            }
        }

        // ---------------- 文本化 ----------------

        public static string StatusFlagsToText(uint flags)
        {
            var parts = new List<string>();
            if ((flags & 0x00000001) != 0) parts.Add("暂停");
            if ((flags & 0x00000002) != 0) parts.Add("错误");
            if ((flags & 0x00000004) != 0) parts.Add("待删除");
            if ((flags & 0x00000008) != 0) parts.Add("卡纸");
            if ((flags & 0x00000010) != 0) parts.Add("缺纸");
            if ((flags & 0x00000020) != 0) parts.Add("需手动进纸");
            if ((flags & 0x00000040) != 0) parts.Add("纸张问题");
            if ((flags & 0x00000080) != 0) parts.Add("脱机");
            if ((flags & 0x00000100) != 0) parts.Add("IO活动");
            if ((flags & 0x00000200) != 0) parts.Add("忙");
            if ((flags & 0x00000400) != 0) parts.Add("打印中");
            if ((flags & 0x00000800) != 0) parts.Add("出纸仓满");
            if ((flags & 0x00001000) != 0) parts.Add("不可用");
            if ((flags & 0x00002000) != 0) parts.Add("等待中");
            if ((flags & 0x00004000) != 0) parts.Add("处理中");
            if ((flags & 0x00008000) != 0) parts.Add("初始化");
            if ((flags & 0x00010000) != 0) parts.Add("预热");
            if ((flags & 0x00020000) != 0) parts.Add("墨粉不足");
            if ((flags & 0x00040000) != 0) parts.Add("无墨粉");
            if ((flags & 0x00080000) != 0) parts.Add("PagePunt");
            if ((flags & 0x00100000) != 0) parts.Add("需人工干预");
            if ((flags & 0x00200000) != 0) parts.Add("内存不足");
            if ((flags & 0x00400000) != 0) parts.Add("门未关");
            if ((flags & 0x00800000) != 0) parts.Add("服务器未知");
            if ((flags & 0x01000000) != 0) parts.Add("省电");
            if ((flags & 0x02000000) != 0) parts.Add("离线");
            if (parts.Count == 0) return "正常";
            return string.Join("/", parts.ToArray());
        }

        public static string JobFlagsToText(uint flags)
        {
            var parts = new List<string>();
            if ((flags & 0x00000001) != 0) parts.Add("已暂停");
            if ((flags & 0x00000002) != 0) parts.Add("错误");
            if ((flags & 0x00000004) != 0) parts.Add("正在删除");
            if ((flags & 0x00000008) != 0) parts.Add("后台生成");
            if ((flags & 0x00000010) != 0) parts.Add("打印中");
            if ((flags & 0x00000020) != 0) parts.Add("脱机");
            if ((flags & 0x00000040) != 0) parts.Add("缺纸");
            if ((flags & 0x00000080) != 0) parts.Add("已打印");
            if ((flags & 0x00000100) != 0) parts.Add("已删除");
            if ((flags & 0x00000200) != 0) parts.Add("阻塞");
            if ((flags & 0x00000400) != 0) parts.Add("需人工处理");
            if ((flags & 0x00000800) != 0) parts.Add("待重启");
            if ((flags & 0x00001000) != 0) parts.Add("已完成");
            if ((flags & 0x00002000) != 0) parts.Add("已保留");
            if (parts.Count == 0) return "排队中";
            return string.Join("/", parts.ToArray());
        }

        public static string Win32Text(int err)
        {
            switch (err)
            {
                case 0: return "成功";
                case 2: return "找不到文件";
                case 5: return "拒绝访问（需要管理员）";
                case 6: return "句柄无效";
                case 8: return "内存不足";
                case 13: return "数据无效";
                case 57: return "网络适配器错误";
                case 63: return "文件名过长";
                case 67: return "找不到网络名";
                case 87: return "参数错误";
                case 1722: return "RPC 服务器不可用（spooler 可能没启动）";
                case 1801: return "打印机名无效";
                case 1930: return "打印机驱动不兼容";
                case 3010: return "需重启才能生效";
                default: return "err=" + err;
            }
        }
    }
}
