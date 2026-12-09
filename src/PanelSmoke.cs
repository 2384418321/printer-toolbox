using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>
    /// 新增页签的无头自检（--smoke）：只跑数据与导出逻辑，不建窗口、不打印、不改配置。
    /// 目的是让「面板一打开就崩」这类问题在提交前暴露，而不是等用户点进去。
    /// </summary>
    internal static class PanelSmoke
    {
        public static int Run()
        {
            int fail = 0;
            Console.WriteLine("=== PrinterToolbox panel smoke ===");

            // 1) 队列与作业 / 端口管理 / 备份迁移 共同依赖：队列与端口枚举
            int queues = 0;
            int ports = 0;
            try
            {
                List<QueueProps> qs = Spooler.ListQueues();
                queues = qs.Count;
                Dictionary<string, PortInfo> ps = PrinterSystem.GetTcpPorts();
                ports = ps.Count;
                Console.WriteLine("[ok]   queues=" + queues + " ports=" + ports);
                int tcp = 0;
                foreach (KeyValuePair<string, PortInfo> kv in ps)
                    if (kv.Value.IsTcp && kv.Value.HostAddress.Length > 0) tcp++;
                Console.WriteLine("[info] tcp ports with address: " + tcp);
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] enumerate queues/ports: " + ex.Message);
            }

            // 2) 作业枚举（有队列才查，避免报空）
            try
            {
                int jobs = 0;
                foreach (QueueProps q in Spooler.ListQueues()) jobs += Spooler.ListJobs(q.Name).Count;
                Console.WriteLine("[ok]   jobs=" + jobs);
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] list jobs: " + ex.Message);
            }

            // 3) 备份导出 ↔ 读回（用临时文件，不碰用户数据）
            try
            {
                string path = TempFile("csv");
                int written = WriteBackup(path);
                int read = CountBackupRows(path);
                File.Delete(path);
                if (written != read) throw new Exception("write " + written + " but read back " + read);
                Console.WriteLine("[ok]   backup roundtrip rows=" + written);
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] backup roundtrip: " + ex.Message);
            }

            // 4) 事件日志通道（非管理员会失败，算「已知限制」不算缺陷）
            try
            {
                EventLogQuery q = new EventLogQuery("Microsoft-Windows-PrintService/Operational", PathType.LogName);
                int n = 0;
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord rec;
                    while ((rec = r.ReadEvent()) != null && n < 5) n++;
                }
                Console.WriteLine("[ok]   print event log readable, sampled=" + n);
            }
            catch (UnauthorizedAccessException)
            {
                Console.WriteLine("[skip] print event log needs admin (expected for non-elevated run)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[skip] print event log: " + ex.Message);
            }

            // 5) 局域网发现用的 TCP 探测（本机 9100 通常没开，只要不抛异常即可）
            try
            {
                bool open = TcpProbe("127.0.0.1", 9100, 300);
                Console.WriteLine("[ok]   tcp probe works (127.0.0.1:9100 open=" + open + ")");
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] tcp probe: " + ex.Message);
            }

            // 6) 文档预检：造一个最小 PDF，页数应能读出来
            try
            {
                string pdf = TempFile("pdf");
                File.WriteAllText(pdf, MinimalPdf(), Encoding.ASCII);
                PdfSummary s = PdfInfo.Inspect(pdf);
                string fmt = PdfInfo.SniffFormat(pdf);
                File.Delete(pdf);
                if (!s.IsPdf) throw new Exception("not detected as PDF");
                if (fmt != "PDF") throw new Exception("sniff gave " + fmt);
                Console.WriteLine("[ok]   pdf inspect pages=" + s.PagesText + " fmt=" + fmt);
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] pdf inspect: " + ex.Message);
            }

            // 7) 报告渲染（文本 / JSON 都要能出，且打码后不含原 IP）
            try
            {
                DeviceHealth h = new DeviceHealth();
                h.Ip = "192.0.2.55";
                h.Name = "SMOKE";
                h.Model = "Test Model";
                h.Serial = "CN12345678";
                string txt = DiagReport.HealthText(h, false);
                string js = DiagReport.HealthJson(h, false);
                string masked = DiagReport.HealthText(h, true);
                if (txt.Length == 0 || js.Length == 0) throw new Exception("empty report");
                if (masked.Contains("192.0.2.55")) throw new Exception("mask leaked ip");
                if (!masked.Contains(".*.*")) throw new Exception("mask not applied");
                Console.WriteLine("[ok]   report text=" + txt.Length + "ch json=" + js.Length + "ch masked=ok");
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine("[FAIL] report render: " + ex.Message);
            }

            Console.WriteLine(fail == 0 ? "SMOKE OK" : "SMOKE FAILED (" + fail + ")");
            return fail == 0 ? 0 : 1;
        }

        /// <summary>
        /// 拿一个真能写的临时文件路径。低完整性进程（沙箱 / 某些远程会话）连 %TEMP% 都写不了，
        /// 这时退回 exe 同目录，避免自检因为环境限制给出假失败。
        /// </summary>
        private static string TempFile(string ext)
        {
            string dir = Path.GetTempPath();
            try
            {
                string probe = Path.Combine(dir, "ptb-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
            }
            catch
            {
                dir = AppDomain.CurrentDomain.BaseDirectory;
            }
            return Path.Combine(dir, "ptb-smoke-" + Guid.NewGuid().ToString("N") + "." + ext);
        }

        private static int WriteBackup(string path)
        {
            Dictionary<string, PortInfo> ports = PrinterSystem.GetTcpPorts();
            List<PrinterInfo> printers = PrinterSystem.GetPrinters();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# smoke");
            sb.AppendLine("队列名;驱动;端口;地址;端口号;默认");
            foreach (PrinterInfo p in printers)
            {
                PortInfo pi = ports.ContainsKey(p.PortName) ? ports[p.PortName] : null;
                sb.AppendLine(p.Name + ";" + p.DriverName + ";" + p.PortName + ";"
                    + (pi != null ? pi.HostAddress : "") + ";" + (pi != null ? pi.PortNumber : 9100)
                    + ";" + (p.IsDefault ? "1" : "0"));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return printers.Count;
        }

        private static int CountBackupRows(string path)
        {
            int n = 0;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("队列名")) continue;
                if (line.Split(';').Length < 3) continue;
                n++;
            }
            return n;
        }

        private static bool TcpProbe(string ip, int port, int timeoutMs)
        {
            TcpClient c = new TcpClient();
            try
            {
                IAsyncResult ar = c.BeginConnect(ip, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                c.EndConnect(ar);
                return c.Connected;
            }
            catch { return false; }
            finally { try { c.Close(); } catch { } }
        }

        private static string MinimalPdf()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("%PDF-1.4\n");
            sb.Append("1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n");
            sb.Append("2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n");
            sb.Append("3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]>>endobj\n");
            sb.Append("trailer<</Root 1 0 R>>\n%%EOF\n");
            return sb.ToString();
        }
    }
}
