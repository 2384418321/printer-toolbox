using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>RAW 9100 直发：PJL 头声明语言 + 送载荷 + EOJ，再用 @PJL INFO PAGECOUNT 前后差值判断是否真的出纸。</summary>
    internal static class RawPrint
    {
        /// <summary>带 PJL 头的作业包：@PJL JOB NAME → ENTER LANGUAGE → 载荷 → EOJ → 结束符。</summary>
        public static byte[] BuildJob(string language, byte[] payload)
        {
            var sb = new StringBuilder();
            sb.Append(Bom("@PJL JOB NAME=\"PTB-TEST\"\r\n"));
            if (!string.IsNullOrEmpty(language))
                sb.Append("@PJL ENTER LANGUAGE=").Append(language).Append("\r\n");
            sb.Append(Bom("@PJL SET JOBSTATUS=INPROCESS\r\n"));
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            byte[] tail = Encoding.ASCII.GetBytes("@PJL EOJ\r\n" + (char)27 + "%-12345X\r\n");
            var outStream = new byte[head.Length + (payload == null ? 0 : payload.Length) + tail.Length];
            Array.Copy(head, 0, outStream, 0, head.Length);
            if (payload != null && payload.Length > 0) Array.Copy(payload, 0, outStream, head.Length, payload.Length);
            Array.Copy(tail, 0, outStream, head.Length + (payload == null ? 0 : payload.Length), tail.Length);
            return outStream;
        }

        private static string Bom(string s)
        {
            return (char)27 + "%-12345X" + s;
        }

        /// <summary>裸 9100 直发：不做任何改写，直接把原始字节吐到端口上。</summary>
        public static bool SendRaw(string ip, int port, byte[] data, int timeoutMs, out string msg)
        {
            msg = "";
            if (string.IsNullOrEmpty(ip)) { msg = "没有设备地址。"; return false; }
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                client.SendTimeout = Math.Max(500, timeoutMs);
                client.ReceiveTimeout = Math.Max(500, timeoutMs);
                if (!client.ConnectAsync(ip, port).Wait(Math.Max(500, timeoutMs)))
                {
                    msg = "连不上 " + ip + ":" + port + "（设备没开机或地址不对）。";
                    return false;
                }
                NetworkStream ns = client.GetStream();
                ns.Write(data, 0, data.Length);
                ns.Flush();
                return true;
            }
            catch (Exception ex)
            {
                msg = ex.Message;
                return false;
            }
            finally { if (client != null) { try { client.Close(); } catch { } } }
        }

        /// <summary>把一个文件按语言直发到 9100，可选验证前后页数。</summary>
        public static bool SendFile(string ip, int port, string path, string language,
            int timeoutMs, out string msg, out long pagesBefore, out long pagesAfter)
        {
            msg = "";
            pagesBefore = -1;
            pagesAfter = -1;

            byte[] payload;
            try
            {
                payload = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                msg = "读文件失败：" + ex.Message;
                return false;
            }

            byte[] job = BuildJob(language, payload);
            pagesBefore = ReadPageCount(ip, port, timeoutMs);
            if (!SendRaw(ip, port, job, timeoutMs, out msg))
            {
                return false;
            }
            pagesAfter = ReadPageCount(ip, port, timeoutMs);
            if (pagesAfter > 0 && pagesBefore > 0 && pagesAfter < pagesBefore)
            {
                msg = "页数回退，可能读到了旧值。";
                return false;
            }
            return true;
        }

        /// <summary>裸发（不套 PJL 头）：给已经知道设备要什么格式的场景。</summary>
        public static bool SendFileRaw(string ip, int port, string path, int timeoutMs, out string msg)
        {
            byte[] payload;
            try { payload = File.ReadAllBytes(path); }
            catch (Exception ex) { msg = "读文件失败：" + ex.Message; return false; }
            return SendRaw(ip, port, payload, timeoutMs, out msg);
        }

        /// <summary>@PJL INFO PAGECOUNT，解析出页数；设备不回应或非数字返回 -1。</summary>
        public static long ReadPageCount(string ip, int port, int timeoutMs)
        {
            if (string.IsNullOrEmpty(ip)) return -1;
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                client.SendTimeout = Math.Max(500, timeoutMs);
                client.ReceiveTimeout = Math.Max(500, timeoutMs);
                if (!client.ConnectAsync(ip, port).Wait(Math.Max(500, timeoutMs))) return -1;
                NetworkStream ns = client.GetStream();
                byte[] cmd = Encoding.ASCII.GetBytes(
                    (char)27 + "%-12345X@PJL INFO PAGECOUNT\r\n" + (char)27 + "%-12345X");
                ns.Write(cmd, 0, cmd.Length);
                ns.Flush();

                var sb = new StringBuilder();
                var buf = new byte[1024];
                DateTime deadline = DateTime.Now.AddMilliseconds(Math.Max(500, timeoutMs));
                while (DateTime.Now < deadline)
                {
                    int n = 0;
                    try { n = ns.Read(buf, 0, buf.Length); } catch { break; }
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    if (sb.Length > 512) break;
                }
                return ParsePageCount(sb.ToString());
            }
            catch { return -1; }
            finally { if (client != null) { try { client.Close(); } catch { } } }
        }

        private static long ParsePageCount(string text)
        {
            if (text.Length == 0) return -1;
            int at = text.IndexOf("PAGECOUNT", StringComparison.OrdinalIgnoreCase);
            string tail = at >= 0 ? text.Substring(at) : text;
            at = -1;
            for (int i = 0; i < tail.Length; i++)
            {
                if (char.IsDigit(tail[i])) { at = i; break; }
            }
            if (at < 0) return -1;
            int end = at;
            while (end < tail.Length && char.IsDigit(tail[end])) end++;
            string digits = tail.Substring(at, end - at);
            long v;
            if (digits.Length > 0 && long.TryParse(digits, out v)) return v;
            return -1;
        }

        /// <summary>设备支持的语言清单（@PJL INFO CONFIG 的 LANGUAGES），失败返回空。</summary>
        public static List<string> Languages(string ip, int timeoutMs)
        {
            string raw;
            return DriverCompat.DeviceLanguages(ip, timeoutMs, out raw);
        }

        /// <summary>把文件直发并做页数验证，返回「真的出纸」的结论。</summary>
        public static bool SendAndVerify(string ip, int port, string path, string language,
            int timeoutMs, out string msg)
        {
            msg = "";
            long before;
            long after;
            bool sent = SendFile(ip, port, path, language, timeoutMs, out msg, out before, out after);
            if (!sent) return false;

            if (before > 0 && after > before)
            {
                msg = "已发出并出纸：页数 " + before + " → " + after + "（+" + (after - before) + "）。";
                return true;
            }
            if (before > 0 && after == before)
            {
                msg = "数据已发出，但页数没变（" + before + "）。设备可能没真正打印，或响应没回来。";
                return false;
            }
            if (before < 0)
            {
                msg = "数据已发出，但设备没有回应 PAGECOUNT —— 无法确认是否出纸（多数设备仍会正常打印）。";
                return true;
            }
            msg = "数据已发出，页数读数异常（前 " + before + "，后 " + after + "）。";
            return false;
        }
    }
}
