using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>一个 IPP 属性（可能是 1setOf，所以值是列表）。</summary>
    internal sealed class IppAttr
    {
        public string Name = "";
        public byte Tag;
        public List<object> Values = new List<object>();

        public string Text
        {
            get
            {
                if (Values.Count == 0 || Values[0] == null) return "";
                return Values[0] as string ?? Convert.ToString(Values[0]);
            }
        }

        public int Int
        {
            get
            {
                if (Values.Count == 0 || Values[0] == null) return -1;
                object v = Values[0];
                if (v is int) return (int)v;
                if (v is bool) return ((bool)v) ? 1 : 0;
                int n;
                if (int.TryParse(Convert.ToString(v), out n)) return n;
                return -1;
            }
        }

        public bool Bool
        {
            get
            {
                if (Values.Count == 0 || Values[0] == null) return false;
                object v = Values[0];
                if (v is bool) return (bool)v;
                if (v is int) return ((int)v) != 0;
                return string.Equals(Convert.ToString(v), "true", StringComparison.OrdinalIgnoreCase);
            }
        }

        public string AllText
        {
            get
            {
                var sb = new StringBuilder();
                for (int i = 0; i < Values.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Values[i] == null ? "?" : Convert.ToString(Values[i]));
                }
                return sb.ToString();
            }
        }
    }

    internal sealed class IppGroup
    {
        public byte Tag;
        public List<IppAttr> Attrs = new List<IppAttr>();

        public string TagText
        {
            get
            {
                switch (Tag)
                {
                    case 0x01: return "operation";
                    case 0x02: return "job";
                    case 0x04: return "printer";
                    case 0x05: return "unsupported";
                    default: return "group-0x" + Tag.ToString("x2");
                }
            }
        }
    }

    internal sealed class IppResponse
    {
        public int StatusCode;
        public int RequestId;
        public int VersionMajor = 1;
        public int VersionMinor = 1;
        public List<IppGroup> Groups = new List<IppGroup>();
        public string Error = "";
        public int ElapsedMs;

        public bool Ok { get { return Error.Length == 0 && StatusCode >= 0 && StatusCode < 0x0100; } }

        public string StatusText
        {
            get { return Ipp2.StatusText(StatusCode); }
        }

        public IppGroup PrinterGroup
        {
            get
            {
                foreach (IppGroup g in Groups) if (g.Tag == 0x04) return g;
                return null;
            }
        }

        public List<IppGroup> JobGroups
        {
            get
            {
                var list = new List<IppGroup>();
                foreach (IppGroup g in Groups) if (g.Tag == 0x02) list.Add(g);
                return list;
            }
        }

        /// <summary>在全部组里按名字找属性（先 printer 组，再其余）。</summary>
        public IppAttr Find(string name)
        {
            IppAttr a = FindIn(PrinterGroup, name);
            if (a != null) return a;
            foreach (IppGroup g in Groups)
            {
                a = FindIn(g, name);
                if (a != null) return a;
            }
            return null;
        }

        public static IppAttr FindIn(IppGroup g, string name)
        {
            if (g == null) return null;
            foreach (IppAttr a in g.Attrs)
                if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }

        public string Text(string name)
        {
            IppAttr a = Find(name);
            return a == null ? "" : a.Text;
        }

        public int Int(string name)
        {
            IppAttr a = Find(name);
            return a == null ? -1 : a.Int;
        }
    }

    /// <summary>
    /// 组感知的 IPP 编解码 + 作业/状态类操作。与 Ipp.cs 的分工：
    /// Ipp.cs 只做「探设备」（把属性拍平成 Text/Ints 字典，够校准用）；
    /// 这里保留 group 结构，因为 Get-Jobs 的响应是「多个 job 组」，
    /// 拍平后就分不清哪条属性属于哪个作业了。
    /// </summary>
    internal static class Ipp2
    {
        public const int OP_PRINT_JOB = 0x0002;
        public const int OP_VALIDATE_JOB = 0x0004;
        public const int OP_CREATE_JOB = 0x0005;
        public const int OP_SEND_DOCUMENT = 0x0006;
        public const int OP_CANCEL_JOB = 0x0008;
        public const int OP_GET_JOB_ATTRIBUTES = 0x0009;
        public const int OP_GET_JOBS = 0x000A;
        public const int OP_GET_PRINTER_ATTRIBUTES = 0x000B;
        public const int OP_HOLD_JOB = 0x000C;
        public const int OP_RELEASE_JOB = 0x000D;
        public const int OP_PAUSE_PRINTER = 0x0010;
        public const int OP_RESUME_PRINTER = 0x0011;
        public const int OP_PURGE_JOBS = 0x0012;
        public const int OP_IDENTIFY_PRINTER = 0x003C;

        /// <summary>常用探测属性集合（设备体检用）。</summary>
        public static string[] DefaultAttrs = new string[]
        {
            "printer-name", "printer-info", "printer-make-and-model", "printer-location",
            "printer-uuid", "printer-dns-sd-name", "printer-device-id", "printer-serial-number",
            "printer-state", "printer-state-reasons", "printer-state-message",
            "printer-is-accepting-jobs", "queued-job-count", "printer-up-time",
            "document-format-supported", "document-format-default", "document-format-preferred",
            "operations-supported", "charset-configured", "charset-supported",
            "compression-supported", "ipp-versions-supported", "uri-security-supported",
            "uri-authentication-supported", "printer-more-info",
            "marker-names", "marker-levels", "marker-low-levels", "marker-high-levels",
            "marker-types", "marker-colors",
            "media-ready", "media-default", "media-supported",
            "print-color-mode-supported", "print-color-mode-default",
            "print-quality-supported", "sides-supported", "sides-default",
            "printer-resolution-supported", "printer-resolution-default",
            "copies-supported", "output-bin-supported", "finishings-supported",
            "job-creation-attributes-supported", "pdl-override-supported",
            "multiple-document-jobs-supported", "color-supported", "pages-per-minute",
            "pages-per-minute-color"
        };

        // ---------------- 传输 ----------------

        /// <summary>发一个 IPP 请求，返回解析后的响应（失败时 Error 非空）。</summary>
        public static IppResponse Send(string ip, string path, int operation, List<IppAttr> operationAttrs,
            byte[] document, string documentFormat, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            IppResponse resp = new IppResponse();
            try
            {
                byte[] body = Build(operation, 1, operationAttrs, document, documentFormat);
                string url = "http://" + ip + ":631" + NormalizePath(path);
                HttpWebRequest hr = (HttpWebRequest)WebRequest.Create(url);
                hr.Method = "POST";
                hr.ContentType = "application/ipp";
                hr.Accept = "application/ipp";
                hr.Timeout = timeoutMs;
                hr.ReadWriteTimeout = timeoutMs;
                hr.Proxy = null;
                hr.KeepAlive = false;
                hr.UserAgent = "PrinterToolbox/1.0";
                hr.ContentLength = body.Length;
                try { hr.ServicePoint.Expect100Continue = false; } catch { }
                using (Stream rs = hr.GetRequestStream())
                {
                    rs.Write(body, 0, body.Length);
                }
                using (HttpWebResponse wr = (HttpWebResponse)hr.GetResponse())
                {
                    byte[] raw = ReadAll(wr.GetResponseStream());
                    Parse(raw, resp);
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse wr = wex.Response as HttpWebResponse;
                if (wr != null)
                {
                    try
                    {
                        byte[] raw = ReadAll(wr.GetResponseStream());
                        Parse(raw, resp);
                        if (resp.Groups.Count == 0) resp.Error = "HTTP " + (int)wr.StatusCode + " " + wr.StatusDescription;
                    }
                    catch (Exception ex2) { resp.Error = "HTTP 响应读取失败：" + ex2.Message; }
                    finally { try { wr.Close(); } catch { } }
                }
                else if (wex.Status == WebExceptionStatus.Timeout) resp.Error = "超时（" + timeoutMs + " ms）";
                else resp.Error = wex.Message;
            }
            catch (Exception ex)
            {
                resp.Error = ex.Message;
            }
            sw.Stop();
            resp.ElapsedMs = (int)sw.ElapsedMilliseconds;
            return resp;
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "/ipp/print";
            if (path[0] != '/') path = "/" + path;
            return path;
        }

        private static byte[] ReadAll(Stream s)
        {
            var ms = new MemoryStream();
            byte[] buf = new byte[16384];
            int n, guard = 0;
            while (s != null && (n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (++guard > 512) break;
            }
            return ms.ToArray();
        }

        // ---------------- 编码 ----------------

        private static byte[] Build(int operation, int requestId, List<IppAttr> attrs, byte[] document, string docFormat)
        {
            var ms = new MemoryStream();
            ms.WriteByte(1);            // version major
            ms.WriteByte(1);            // version minor（1.1 兼容面最广）
            WriteShort(ms, operation);
            WriteInt(ms, requestId);
            ms.WriteByte(0x01);         // operation-attributes-tag

            // 这三个的顺序是硬要求：charset → language → printer-uri。
            if (Find(attrs, "attributes-charset") == null)
                WriteAttr(ms, 0x47, "attributes-charset", "utf-8", true);
            if (Find(attrs, "attributes-natural-language") == null)
                WriteAttr(ms, 0x48, "attributes-natural-language", "en", true);

            foreach (IppAttr a in attrs)
            {
                bool first = true;
                if (a.Values.Count == 0)
                {
                    WriteAttr(ms, a.Tag == 0 ? (byte)0x41 : a.Tag, a.Name, "", true);
                    continue;
                }
                foreach (object v in a.Values)
                {
                    WriteValue(ms, a.Tag == 0 ? GuessTag(v) : a.Tag, a.Name, v, first);
                    first = false;
                }
            }

            if (document != null && document.Length > 0)
            {
                if (!string.IsNullOrEmpty(docFormat))
                    WriteAttr(ms, 0x49, "document-format", docFormat, true);
                ms.WriteByte(0x02);     // job-attributes-tag
                WriteAttr(ms, 0x21, "last-document", 1, true);
            }

            ms.WriteByte(0x03);         // end-of-attributes-tag
            if (document != null && document.Length > 0) ms.Write(document, 0, document.Length);
            return ms.ToArray();
        }

        private static IppAttr Find(List<IppAttr> list, string name)
        {
            foreach (IppAttr a in list)
                if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }

        private static byte GuessTag(object v)
        {
            if (v is int) return 0x21;
            if (v is bool) return 0x22;
            return 0x41;
        }

        private static void WriteValue(MemoryStream ms, byte tag, string name, object value, bool includeName)
        {
            byte[] nb = includeName ? Encoding.UTF8.GetBytes(name ?? "") : new byte[0];
            byte[] vb;
            if (tag == 0x21 || tag == 0x23)
            {
                int iv = value is int ? (int)value : 0;
                vb = new byte[4];
                vb[0] = (byte)((iv >> 24) & 0xFF);
                vb[1] = (byte)((iv >> 16) & 0xFF);
                vb[2] = (byte)((iv >> 8) & 0xFF);
                vb[3] = (byte)(iv & 0xFF);
            }
            else if (tag == 0x22)
            {
                bool b = value is bool ? (bool)value : false;
                vb = new byte[] { (byte)(b ? 1 : 0) };
            }
            else if (tag == 0x30)
            {
                vb = value as byte[] ?? new byte[0];
            }
            else
            {
                vb = Encoding.UTF8.GetBytes(value == null ? "" : Convert.ToString(value));
            }
            WriteAttrRaw(ms, tag, nb, vb);
        }

        private static void WriteAttr(MemoryStream ms, byte tag, string name, object value, bool includeName)
        {
            WriteValue(ms, tag, name, value, includeName);
        }

        private static void WriteAttrRaw(MemoryStream ms, byte tag, byte[] nameBytes, byte[] valueBytes)
        {
            if (valueBytes.Length > 0xFFFF) throw new ArgumentException("属性值超过 65535 字节：" + Encoding.UTF8.GetString(nameBytes));
            ms.WriteByte(tag);
            WriteShort(ms, nameBytes.Length);
            if (nameBytes.Length > 0) ms.Write(nameBytes, 0, nameBytes.Length);
            WriteShort(ms, valueBytes.Length);
            if (valueBytes.Length > 0) ms.Write(valueBytes, 0, valueBytes.Length);
        }

        private static void WriteShort(MemoryStream ms, int v)
        {
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)(v & 0xFF));
        }

        private static void WriteInt(MemoryStream ms, int v)
        {
            ms.WriteByte((byte)((v >> 24) & 0xFF));
            ms.WriteByte((byte)((v >> 16) & 0xFF));
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)(v & 0xFF));
        }

        // ---------------- 解码 ----------------

        public static void Parse(byte[] raw, IppResponse resp)
        {
            if (raw == null || raw.Length < 9)
            {
                resp.Error = "响应过短（" + (raw == null ? 0 : raw.Length) + " 字节）";
                return;
            }
            if (raw.Length > 8 * 1024 * 1024)
            {
                resp.Error = "响应超过 8 MB，拒绝解析";
                return;
            }
            int pos = 0;
            resp.VersionMajor = raw[0];
            resp.VersionMinor = raw[1];
            resp.StatusCode = ReadShort(raw, ref pos);
            resp.RequestId = ReadInt32(raw, ref pos);

            IppGroup cur = null;
            string collectionParent = "";
            int depth = 0;
            int attrCount = 0;

            while (pos < raw.Length)
            {
                byte tag = raw[pos++];
                if (tag == 0x03) break;                     // end-of-attributes
                if (tag <= 0x0F)                            // delimiter / group
                {
                    cur = new IppGroup();
                    cur.Tag = tag;
                    resp.Groups.Add(cur);
                    collectionParent = "";
                    continue;
                }
                if (tag == 0x34) { depth++; continue; }      // begCollection（成员随后带 0x35）
                if (tag == 0x36) { if (depth > 0) depth--; continue; }   // endCollection
                if (tag == 0x37) { depth = 0; collectionParent = ""; continue; }

                int nameLen = ReadShort(raw, ref pos);
                if (pos + nameLen > raw.Length) { resp.Error = "属性名越界"; return; }
                string name = Encoding.UTF8.GetString(raw, pos, nameLen);
                pos += nameLen;

                int valueLen = ReadShort(raw, ref pos);
                if (pos + valueLen > raw.Length) { resp.Error = "属性值越界（" + name + "）"; return; }

                if (tag == 0x35)                        // memberAttrName：集合成员名
                {
                    collectionParent = Encoding.UTF8.GetString(raw, pos, valueLen);
                    pos += valueLen;
                    continue;
                }

                object value = DecodeValue(raw, pos, valueLen, tag);
                pos += valueLen;

                if (++attrCount > 20000) { resp.Error = "属性数超过 20000，疑似报文异常"; return; }

                if (cur == null) continue;
                if (depth > 0 && collectionParent.Length > 0)
                    name = collectionParent + "/" + name;

                // 1setOf：同名属性重复出现时并入同一个 IppAttr
                IppAttr existing = IppResponse.FindIn(cur, name);
                if (existing != null && existing.Tag == tag)
                {
                    existing.Values.Add(value);
                }
                else
                {
                    IppAttr a = new IppAttr();
                    a.Name = name;
                    a.Tag = tag;
                    a.Values.Add(value);
                    cur.Attrs.Add(a);
                }
            }
        }

        private static object DecodeValue(byte[] raw, int offset, int len, byte tag)
        {
            if (len == 0) return "";
            if (tag >= 0x10 && tag <= 0x1F)
            {
                // out-of-band：unknown / no-value / unsupported，值区内容不可解释
                return null;
            }
            if (tag == 0x21 || tag == 0x23)
            {
                if (len < 4) return 0;
                return (raw[offset] << 24) | (raw[offset + 1] << 16) | (raw[offset + 2] << 8) | raw[offset + 3];
            }
            if (tag == 0x22)
            {
                return raw[offset] != 0;
            }
            if (tag >= 0x41 && tag <= 0x49)
            {
                return Encoding.UTF8.GetString(raw, offset, len);
            }
            if (tag == 0x30)
            {
                // octetString：厂商常把 "key=value;" 塞在这里；按 Latin-1 读，不丢字节
                char[] chars = new char[len];
                for (int i = 0; i < len; i++) chars[i] = (char)raw[offset + i];
                return new string(chars);
            }
            // name/date/resolution/range/textWithLanguage 等：宽松按 UTF-8 文本读
            try { return Encoding.UTF8.GetString(raw, offset, len); }
            catch { return ""; }
        }

        private static int ReadShort(byte[] raw, ref int pos)
        {
            if (pos + 2 > raw.Length) { pos = raw.Length; return 0; }
            int v = (raw[pos] << 8) | raw[pos + 1];
            pos += 2;
            return v;
        }

        private static int ReadInt32(byte[] raw, ref int pos)
        {
            if (pos + 4 > raw.Length) { pos = raw.Length; return 0; }
            int v = (raw[pos] << 24) | (raw[pos + 1] << 16) | (raw[pos + 2] << 8) | raw[pos + 3];
            pos += 4;
            return v;
        }

        // ---------------- 便利操作 ----------------

        public static List<IppAttr> Base(string ip, string path)
        {
            var list = new List<IppAttr>();
            IppAttr uri = new IppAttr();
            uri.Name = "printer-uri";
            uri.Tag = 0x45;
            uri.Values.Add("ipp://" + ip + ":631" + NormalizePath(path));
            list.Add(uri);
            return list;
        }

        public static void AddName(List<IppAttr> list, string name, string value)
        {
            IppAttr a = new IppAttr();
            a.Name = name;
            a.Tag = 0x42;   // nameWithoutLanguage
            a.Values.Add(value);
            list.Add(a);
        }

        public static void AddKeyword(List<IppAttr> list, string name, string value)
        {
            IppAttr a = new IppAttr();
            a.Name = name;
            a.Tag = 0x44;
            a.Values.Add(value);
            list.Add(a);
        }

        public static void AddInt(List<IppAttr> list, string name, int value)
        {
            IppAttr a = new IppAttr();
            a.Name = name;
            a.Tag = 0x21;
            a.Values.Add(value);
            list.Add(a);
        }

        public static void AddText(List<IppAttr> list, string name, string value)
        {
            IppAttr a = new IppAttr();
            a.Name = name;
            a.Tag = 0x41;
            a.Values.Add(value);
            list.Add(a);
        }

        /// <summary>Get-Printer-Attributes。</summary>
        public static IppResponse PrinterAttributes(string ip, string path, string[] attrs, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            if (attrs == null || attrs.Length == 0)
            {
                AddKeyword(list, "requested-attributes", "all");
            }
            else
            {
                // requested-attributes 是 1setOf keyword，每个值都带属性名（后续值 nameLen=0）
                foreach (string a in attrs) AddKeyword(list, "requested-attributes", a);
            }
            return Send(ip, path, OP_GET_PRINTER_ATTRIBUTES, list, null, null, timeoutMs);
        }

        /// <summary>Get-Jobs；which = not-completed / completed / all，myJobs 只取当前用户提交的。</summary>
        public static IppResponse GetJobs(string ip, string path, string which, int limit, bool myJobs, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddKeyword(list, "which-jobs", string.IsNullOrEmpty(which) ? "not-completed" : which);
            if (limit > 0) AddInt(list, "limit", limit);
            AddKeyword(list, "requested-attributes", "job-id");
            AddKeyword(list, "requested-attributes", "job-name");
            AddKeyword(list, "requested-attributes", "job-state");
            AddKeyword(list, "requested-attributes", "job-state-reasons");
            AddKeyword(list, "requested-attributes", "job-originating-user-name");
            AddKeyword(list, "requested-attributes", "job-impressions-completed");
            AddKeyword(list, "requested-attributes", "job-media-sheets-completed");
            AddKeyword(list, "requested-attributes", "time-at-creation");
            AddKeyword(list, "requested-attributes", "job-k-octets");
            if (myJobs) AddName(list, "requesting-user-name", Environment.UserName);
            return Send(ip, path, OP_GET_JOBS, list, null, null, timeoutMs);
        }

        public static IppResponse GetJobAttributes(string ip, string path, int jobId, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddInt(list, "job-id", jobId);
            AddKeyword(list, "requested-attributes", "job-state");
            AddKeyword(list, "requested-attributes", "job-state-reasons");
            AddKeyword(list, "requested-attributes", "job-impressions-completed");
            AddKeyword(list, "requested-attributes", "job-media-sheets-completed");
            AddKeyword(list, "requested-attributes", "job-name");
            return Send(ip, path, OP_GET_JOB_ATTRIBUTES, list, null, null, timeoutMs);
        }

        /// <summary>取消作业。3 秒就够——取消是「尽力而为」，设备不回也要给结论。</summary>
        public static IppResponse CancelJob(string ip, string path, int jobId, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddInt(list, "job-id", jobId);
            AddName(list, "requesting-user-name", Environment.UserName);
            return Send(ip, path, OP_CANCEL_JOB, list, null, null, timeoutMs <= 0 ? 3000 : timeoutMs);
        }

        public static IppResponse PausePrinter(string ip, string path, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddName(list, "requesting-user-name", Environment.UserName);
            return Send(ip, path, OP_PAUSE_PRINTER, list, null, null, timeoutMs);
        }

        public static IppResponse ResumePrinter(string ip, string path, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddName(list, "requesting-user-name", Environment.UserName);
            return Send(ip, path, OP_RESUME_PRINTER, list, null, null, timeoutMs);
        }

        public static IppResponse PurgeJobs(string ip, string path, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddName(list, "requesting-user-name", Environment.UserName);
            return Send(ip, path, OP_PURGE_JOBS, list, null, null, timeoutMs);
        }

        public static IppResponse Identify(string ip, string path, string message, int timeoutMs)
        {
            List<IppAttr> list = Base(ip, path);
            AddName(list, "requesting-user-name", Environment.UserName);
            if (!string.IsNullOrEmpty(message)) AddText(list, "message", message);
            return Send(ip, path, OP_IDENTIFY_PRINTER, list, null, null, timeoutMs);
        }

        /// <summary>从 operations-supported 里判断设备支不支持某个操作。</summary>
        public static bool Supports(IppResponse resp, int operation)
        {
            IppAttr a = resp.Find("operations-supported");
            if (a == null) return false;
            foreach (object v in a.Values)
            {
                if (v is int && (int)v == operation) return true;
            }
            return false;
        }

        // ---------------- 状态文本 ----------------

        public static string StatusText(int code)
        {
            switch (code)
            {
                case 0x0000: return "成功";
                case 0x0001: return "成功（部分属性被忽略/替换）";
                case 0x0002: return "成功（部分属性冲突）";
                case 0x0400: return "客户端错误：请求格式错误";
                case 0x0401: return "客户端错误：禁止访问";
                case 0x0402: return "客户端错误：未认证";
                case 0x0403: return "客户端错误：未授权";
                case 0x0404: return "客户端错误：无法完成";
                case 0x0405: return "客户端错误：超时";
                case 0x0406: return "客户端错误：找不到作业/文档";
                case 0x0407: return "客户端错误：已不存在";
                case 0x0408: return "客户端错误：请求实体过大";
                case 0x0409: return "客户端错误：属性值过长";
                case 0x040A: return "客户端错误：不支持该文档格式";
                case 0x040B: return "客户端错误：属性或值不支持";
                case 0x040C: return "客户端错误：URI 方案不支持";
                case 0x040D: return "客户端错误：字符集不支持";
                case 0x040E: return "客户端错误：属性冲突";
                case 0x0500: return "服务端错误：内部错误";
                case 0x0501: return "服务端错误：不支持该操作";
                case 0x0502: return "服务端错误：服务不可用";
                case 0x0503: return "服务端错误：IPP 版本不支持";
                case 0x0504: return "服务端错误：设备错误";
                case 0x0505: return "服务端错误：临时错误";
                case 0x0506: return "服务端错误：不接受作业";
                case 0x0507: return "服务端错误：忙";
                case 0x0508: return "服务端错误：作业已取消";
                case 0x0509: return "服务端错误：不支持多文档作业";
                default: return "状态 0x" + code.ToString("x4");
            }
        }

        public static string PrinterStateText(int state)
        {
            switch (state)
            {
                case 3: return "就绪";
                case 4: return "处理中";
                case 5: return "停止";
                default: return state < 0 ? "未知" : "状态" + state;
            }
        }

        public static string JobStateText(int state)
        {
            switch (state)
            {
                case 3: return "待处理";
                case 4: return "待处理（已保留）";
                case 5: return "处理中";
                case 6: return "已停止";
                case 7: return "已取消";
                case 8: return "已中止";
                case 9: return "已完成";
                default: return state < 0 ? "未知" : "状态" + state;
            }
        }
    }
}
