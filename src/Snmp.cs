using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PrinterIpFix
{
    internal sealed class SnmpValue
    {
        public string Oid = "";
        public byte Tag;
        public long Number;
        public string Text = "";
        public byte[] Bytes;
    }

    internal sealed class SnmpReport
    {
        public bool Ok;
        public string Error = "";
        public string Descr = "";
        public string Name = "";
        public string Serial = "";
        public long UpTimeTicks = -1;
        public long PageCount = -1;
        public int HrDeviceStatus = -1;
        public int HrPrinterStatus = -1;
        public byte[] DetectedErrorState;
        public List<Supply> Supplies = new List<Supply>();
        public List<string> DisplayLines = new List<string>();

        public string StatusText
        {
            get
            {
                switch (HrPrinterStatus)
                {
                    case 1: return "其它";
                    case 2: return "未知";
                    case 3: return "空闲";
                    case 4: return "打印中";
                    case 5: return "预热";
                    default: return HrPrinterStatus < 0 ? "未上报" : "状态" + HrPrinterStatus;
                }
            }
        }

        public string UpTimeText
        {
            get
            {
                if (UpTimeTicks < 0) return "未上报";
                long sec = UpTimeTicks / 100;
                long d = sec / 86400;
                long h = (sec % 86400) / 3600;
                long m = (sec % 3600) / 60;
                if (d > 0) return d + " 天 " + h + " 小时";
                if (h > 0) return h + " 小时 " + m + " 分";
                return m + " 分";
            }
        }
    }

    /// <summary>
    /// 手写 SNMP v2c（GET / GETNEXT / WALK），零依赖。标准 Printer MIB 够读到
    /// 型号、序列号、页数、状态和耗材余量——这些 WMI 给不全、IPP 又常常不上报。
    /// </summary>
    internal static class Snmp
    {
        public const string OID_SYS_DESCR = "1.3.6.1.2.1.1.1.0";
        public const string OID_SYS_NAME = "1.3.6.1.2.1.1.5.0";
        public const string OID_SYS_UPTIME = "1.3.6.1.2.1.1.3.0";
        public const string OID_HR_DEVICE_STATUS = "1.3.6.1.2.1.25.3.2.1.5.1";
        public const string OID_HR_PRINTER_STATUS = "1.3.6.1.2.1.25.3.5.1.1.1";
        public const string OID_HR_ERROR_STATE = "1.3.6.1.2.1.25.3.5.1.2.1";
        public const string OID_PRT_SERIAL = "1.3.6.1.2.1.43.5.1.1.17.1";
        public const string OID_PRT_LIFE_COUNT = "1.3.6.1.2.1.43.10.2.1.4.1.1";
        public const string OID_SUPPLY_DESC = "1.3.6.1.2.1.43.11.1.1.6";
        public const string OID_SUPPLY_MAX = "1.3.6.1.2.1.43.11.1.1.8";
        public const string OID_SUPPLY_LEVEL = "1.3.6.1.2.1.43.11.1.1.9";
        public const string OID_MARKER_COLOR = "1.3.6.1.2.1.43.12.1.1.4";
        public const string OID_CONSOLE_TEXT = "1.3.6.1.2.1.43.18.1.1.8";

        /// <summary>一次 GET，读不到返回 false 并给出原因。</summary>
        public static bool Get(string host, string community, string oid, int timeoutMs,
            out SnmpValue value, out string error)
        {
            value = null;
            error = "";
            List<SnmpValue> rows;
            if (!Request(host, community, oid, false, timeoutMs, out rows, out error)) return false;
            if (rows.Count == 0)
            {
                error = "响应里没有 varbind";
                return false;
            }
            value = rows[0];
            return true;
        }

        /// <summary>WALK 一个子树（反复 GETNEXT 直到离开子树）。</summary>
        public static List<SnmpValue> Walk(string host, string community, string rootOid, int maxRows,
            int timeoutMs, out string error)
        {
            error = "";
            var all = new List<SnmpValue>();
            string cur = rootOid;
            for (int i = 0; i < maxRows; i++)
            {
                List<SnmpValue> rows;
                if (!Request(host, community, cur, true, timeoutMs, out rows, out error)) return all;
                if (rows.Count == 0) break;
                SnmpValue v = rows[0];
                if (!Under(v.Oid, rootOid)) break;
                if (string.Equals(v.Oid, cur, StringComparison.Ordinal)) break;   // 设备不动了，防死循环
                all.Add(v);
                cur = v.Oid;
            }
            return all;
        }

        /// <summary>sysDescr 能读到就算这台设备开了 SNMP。</summary>
        public static bool Probe(string host, string community, int timeoutMs, out string descr)
        {
            descr = "";
            SnmpValue v;
            string err;
            if (!Get(host, community, OID_SYS_DESCR, timeoutMs, out v, out err)) return false;
            descr = v.Text;
            return true;
        }

        // ---------------- 一次往返 ----------------

        private static bool Request(string host, string community, string oid, bool getNext,
            int timeoutMs, out List<SnmpValue> rows, out string error)
        {
            rows = new List<SnmpValue>();
            error = "";
            int requestId = (Environment.TickCount ^ (oid.GetHashCode() & 0x7FFF)) & 0x7FFFFFFF;
            if (requestId == 0) requestId = 1;

            byte[] packet = BuildPacket(community, requestId, oid, getNext);
            UdpClient udp = new UdpClient();
            try
            {
                udp.Client.SendTimeout = timeoutMs;
                udp.Client.ReceiveTimeout = timeoutMs;
                IPEndPoint ep = new IPEndPoint(IPAddress.Parse(host), 161);
                udp.Send(packet, packet.Length, ep);

                var remote = new IPEndPoint(IPAddress.Any, 0);
                byte[] resp = udp.Receive(ref remote);
                if (resp == null || resp.Length < 16)
                {
                    error = "响应过短";
                    return false;
                }
                return ParseResponse(resp, requestId, rows, out error);
            }
            catch (SocketException sex)
            {
                error = sex.SocketErrorCode == SocketError.TimedOut
                    ? "超时（SNMP 161 无响应）"
                    : "Socket：" + sex.SocketErrorCode;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { udp.Close(); } catch { }
            }
        }

        // ---------------- BER 编码 ----------------

        private static byte[] BuildPacket(string community, int requestId, string oid, bool getNext)
        {
            // varbind: SEQUENCE { OID, NULL }
            byte[] oidBytes = EncodeOid(oid);
            byte[] oidTlv = Tlv(0x06, oidBytes);
            byte[] nullTlv = new byte[] { 0x05, 0x00 };
            byte[] varbind = Tlv(0x30, Concat(oidTlv, nullTlv));
            byte[] varbindList = Tlv(0x30, varbind);

            byte[] pduBody = Concat(
                Tlv(0x02, EncodeInt(requestId)),
                Tlv(0x02, new byte[] { 0x00 }),   // error-status
                Tlv(0x02, new byte[] { 0x00 }),   // error-index
                varbindList);
            byte[] pdu = Tlv((byte)(getNext ? 0xA1 : 0xA0), pduBody);

            byte[] msgBody = Concat(
                Tlv(0x02, new byte[] { 0x01 }),                                  // version = 1 (v2c)
                Tlv(0x04, Encoding.ASCII.GetBytes(community ?? "public")),
                pdu);
            return Tlv(0x30, msgBody);
        }

        private static byte[] EncodeInt(int v)
        {
            if (v >= -128 && v <= 127) return new byte[] { (byte)(v & 0xFF) };
            if (v >= -32768 && v <= 32767) return new byte[] { (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF) };
            return new byte[]
            {
                (byte)((v >> 24) & 0xFF), (byte)((v >> 16) & 0xFF),
                (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF)
            };
        }

        private static byte[] EncodeOid(string oid)
        {
            string[] parts = oid.Split('.');
            var outBytes = new List<byte>();
            int first = int.Parse(parts[0], CultureInfo.InvariantCulture);
            int second = int.Parse(parts[1], CultureInfo.InvariantCulture);
            outBytes.Add((byte)(first * 40 + second));
            for (int i = 2; i < parts.Length; i++)
            {
                long v = long.Parse(parts[i], CultureInfo.InvariantCulture);
                if (v < 0) v = 0;
                var stack = new List<byte>();
                stack.Add((byte)(v & 0x7F));
                v >>= 7;
                while (v > 0)
                {
                    stack.Add((byte)((v & 0x7F) | 0x80));
                    v >>= 7;
                }
                for (int k = stack.Count - 1; k >= 0; k--) outBytes.Add(stack[k]);
            }
            return outBytes.ToArray();
        }

        private static byte[] Tlv(byte tag, byte[] value)
        {
            var ms = new System.IO.MemoryStream();
            ms.WriteByte(tag);
            int len = value.Length;
            if (len < 128) ms.WriteByte((byte)len);
            else if (len < 256) { ms.WriteByte(0x81); ms.WriteByte((byte)len); }
            else { ms.WriteByte(0x82); ms.WriteByte((byte)((len >> 8) & 0xFF)); ms.WriteByte((byte)(len & 0xFF)); }
            ms.Write(value, 0, value.Length);
            return ms.ToArray();
        }

        private static byte[] Concat(params byte[][] arrays)
        {
            int total = 0;
            foreach (byte[] a in arrays) total += a.Length;
            byte[] r = new byte[total];
            int p = 0;
            foreach (byte[] a in arrays)
            {
                Buffer.BlockCopy(a, 0, r, p, a.Length);
                p += a.Length;
            }
            return r;
        }

        // ---------------- BER 解码 ----------------

        private static bool ParseResponse(byte[] raw, int expectId, List<SnmpValue> rows, out string error)
        {
            error = "";
            int pos = 0;
            int len;
            byte tag;
            if (!ReadTlv(raw, ref pos, out tag, out len) || tag != 0x30)
            {
                error = "不是 SNMP 消息（顶层不是 SEQUENCE）";
                return false;
            }
            int msgEnd = pos + len;
            int verLen;
            if (!ReadTlv(raw, ref pos, out tag, out verLen) || tag != 0x02) { error = "缺 version"; return false; }
            pos += verLen;
            int commLen;
            if (!ReadTlv(raw, ref pos, out tag, out commLen) || tag != 0x04) { error = "缺 community"; return false; }
            pos += commLen;

            int pduLen;
            if (!ReadTlv(raw, ref pos, out tag, out pduLen))
            {
                error = "缺 PDU";
                return false;
            }
            if (tag != 0xA2)   // GetResponse
            {
                error = "不是 GetResponse（tag=0x" + tag.ToString("x2") + "）";
                return false;
            }
            int pduEnd = pos + pduLen;

            int idLen;
            if (!ReadTlv(raw, ref pos, out tag, out idLen) || tag != 0x02) { error = "缺 request-id"; return false; }
            int id = DecodeInt(raw, pos, idLen);
            pos += idLen;
            if (id != expectId)
            {
                error = "request-id 不匹配（" + id + " != " + expectId + "）";
                return false;
            }

            int esLen;
            if (!ReadTlv(raw, ref pos, out tag, out esLen) || tag != 0x02) { error = "缺 error-status"; return false; }
            int errStatus = DecodeInt(raw, pos, esLen);
            pos += esLen;
            int eiLen;
            if (!ReadTlv(raw, ref pos, out tag, out eiLen) || tag != 0x02) { error = "缺 error-index"; return false; }
            pos += eiLen;

            if (errStatus != 0)
            {
                // noSuchName(2) / endOfMibView 不一定是错，交给调用方判断
                if (errStatus == 2)
                {
                    error = "noSuchName";
                    return true;
                }
                error = "SNMP error-status=" + errStatus;
                return false;
            }

            int listLen;
            if (!ReadTlv(raw, ref pos, out tag, out listLen) || tag != 0x30) { error = "缺 varbind 列表"; return false; }
            int listEnd = pos + listLen;
            while (pos < listEnd && pos < raw.Length)
            {
                int vbLen;
                byte vbTag;
                if (!ReadTlv(raw, ref pos, out vbTag, out vbLen) || vbTag != 0x30) break;
                int vbEnd = pos + vbLen;

                int oidLen;
                byte oidTag;
                if (!ReadTlv(raw, ref pos, out oidTag, out oidLen) || oidTag != 0x06) break;
                string oid = DecodeOid(raw, pos, oidLen);
                pos += oidLen;

                int valLen;
                byte valTag;
                if (!ReadTlv(raw, ref pos, out valTag, out valLen)) break;
                SnmpValue v = new SnmpValue();
                v.Oid = oid;
                v.Tag = valTag;
                v.Bytes = new byte[valLen];
                if (valLen > 0) Buffer.BlockCopy(raw, pos, v.Bytes, 0, valLen);
                switch (valTag)
                {
                    case 0x02:   // INTEGER
                    case 0x41:   // Counter32
                    case 0x42:   // Gauge32
                    case 0x43:   // TimeTicks
                    case 0x46:   // Counter64
                        v.Number = DecodeLong(raw, pos, valLen);
                        break;
                    case 0x04:   // OCTET STRING
                        v.Text = DecodeText(v.Bytes);
                        break;
                    case 0x06:   // OID value
                        v.Text = DecodeOid(raw, pos, valLen);
                        break;
                    case 0x40:   // IpAddress
                        if (valLen == 4)
                            v.Text = v.Bytes[0] + "." + v.Bytes[1] + "." + v.Bytes[2] + "." + v.Bytes[3];
                        break;
                    case 0x05:   // NULL
                    case 0x80:   // noSuchObject
                    case 0x81:   // noSuchInstance
                    case 0x82:   // endOfMibView
                        break;
                    default:
                        v.Text = DecodeText(v.Bytes);
                        break;
                }
                pos += valLen;
                rows.Add(v);
                pos = vbEnd;
            }
            return true;
        }

        private static bool ReadTlv(byte[] raw, ref int pos, out byte tag, out int len)
        {
            tag = 0;
            len = 0;
            if (pos + 2 > raw.Length) return false;
            tag = raw[pos++];
            byte first = raw[pos++];
            if ((first & 0x80) == 0)
            {
                len = first;
            }
            else
            {
                int n = first & 0x7F;
                if (n == 0 || n > 3) return false;
                if (pos + n > raw.Length) return false;
                len = 0;
                for (int i = 0; i < n; i++) len = (len << 8) | raw[pos++];
            }
            if (pos + len > raw.Length) return false;
            return true;
        }

        private static int DecodeInt(byte[] raw, int offset, int len)
        {
            long v = DecodeLong(raw, offset, len);
            return (int)v;
        }

        private static long DecodeLong(byte[] raw, int offset, int len)
        {
            if (len <= 0) return 0;
            long v = 0;
            for (int i = 0; i < len; i++) v = (v << 8) | raw[offset + i];
            // 负数是补码：最高位为 1 且长度不足 8 时补符号
            if (len < 8 && len > 0 && (raw[offset] & 0x80) != 0)
            {
                long mask = ~((1L << (len * 8)) - 1);
                v = v | mask;
            }
            return v;
        }

        private static string DecodeOid(byte[] raw, int offset, int len)
        {
            if (len <= 0) return "";
            var sb = new StringBuilder();
            int first = raw[offset];
            sb.Append(first / 40).Append('.').Append(first % 40);
            long v = 0;
            for (int i = offset + 1; i < offset + len; i++)
            {
                v = (v << 7) | (long)(raw[i] & 0x7F);
                if ((raw[i] & 0x80) == 0)
                {
                    sb.Append('.').Append(v.ToString(CultureInfo.InvariantCulture));
                    v = 0;
                }
            }
            return sb.ToString();
        }

        private static string DecodeText(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            // 多数打印机给 UTF-8；个别给 Latin-1。先按 UTF-8 试，解出替换字符再退回。
            string s = Encoding.UTF8.GetString(bytes);
            if (s.IndexOf('\uFFFD') >= 0)
            {
                var chars = new char[bytes.Length];
                for (int i = 0; i < bytes.Length; i++) chars[i] = (char)bytes[i];
                s = new string(chars);
            }
            return s.Trim('\0', ' ', '\r', '\n');
        }

        private static bool Under(string oid, string root)
        {
            if (oid == null) return false;
            if (oid.Equals(root, StringComparison.Ordinal)) return true;
            return oid.StartsWith(root + ".", StringComparison.Ordinal);
        }

        // ---------------- 汇总读取 ----------------

        /// <summary>读一台设备的 Printer MIB 摘要。能读到什么算什么，读不到的字段保持默认。</summary>
        public static SnmpReport Read(string host, string community, int timeoutMs)
        {
            var r = new SnmpReport();
            SnmpValue v;
            string err;

            if (!Get(host, community, OID_SYS_DESCR, timeoutMs, out v, out err))
            {
                r.Error = err;
                return r;
            }
            r.Descr = v.Text;
            r.Ok = true;
            if (Get(host, community, OID_SYS_NAME, timeoutMs, out v, out err)) r.Name = v.Text;
            if (Get(host, community, OID_SYS_UPTIME, timeoutMs, out v, out err)) r.UpTimeTicks = v.Number;
            if (Get(host, community, OID_PRT_SERIAL, timeoutMs, out v, out err)) r.Serial = v.Text;
            if (Get(host, community, OID_PRT_LIFE_COUNT, timeoutMs, out v, out err)) r.PageCount = v.Number;
            if (Get(host, community, OID_HR_DEVICE_STATUS, timeoutMs, out v, out err)) r.HrDeviceStatus = (int)v.Number;
            if (Get(host, community, OID_HR_PRINTER_STATUS, timeoutMs, out v, out err)) r.HrPrinterStatus = (int)v.Number;
            if (Get(host, community, OID_HR_ERROR_STATE, timeoutMs, out v, out err)) r.DetectedErrorState = v.Bytes;

            // 耗材：描述 / 上限 / 余量 三张表按下标对齐
            List<SnmpValue> descs = Walk(host, community, OID_SUPPLY_DESC, 64, timeoutMs, out err);
            List<SnmpValue> maxes = Walk(host, community, OID_SUPPLY_MAX, 64, timeoutMs, out err);
            List<SnmpValue> levels = Walk(host, community, OID_SUPPLY_LEVEL, 64, timeoutMs, out err);
            List<SnmpValue> colors = Walk(host, community, OID_MARKER_COLOR, 64, timeoutMs, out err);

            Dictionary<string, SnmpValue> maxBySuffix = IndexBySuffix(maxes);
            Dictionary<string, SnmpValue> levelBySuffix = IndexBySuffix(levels);
            Dictionary<string, SnmpValue> colorBySuffix = IndexBySuffix(colors);

            foreach (SnmpValue d in descs)
            {
                string suffix = Suffix(d.Oid, OID_SUPPLY_DESC);
                Supply s = new Supply();
                s.Name = d.Text;
                s.Source = "SNMP";
                SnmpValue mv, lv, cv;
                if (maxBySuffix.TryGetValue(suffix, out mv)) s.Max = (int)mv.Number;
                if (levelBySuffix.TryGetValue(suffix, out lv)) s.Level = (int)lv.Number;
                if (colorBySuffix.TryGetValue(suffix, out cv)) s.Color = cv.Text;
                s.Percent = ComputePercent(s.Level, s.Max);
                r.Supplies.Add(s);
            }

            // 控制面板当前显示的文字（有的机型能读到「卡纸」「缺墨」）
            List<SnmpValue> console = Walk(host, community, OID_CONSOLE_TEXT, 8, timeoutMs, out err);
            foreach (SnmpValue c in console)
            {
                string line = c.Text.Trim();
                if (line.Length > 0) r.DisplayLines.Add(line);
            }
            return r;
        }

        public static int ComputePercent(int level, int max)
        {
            if (level < 0 || max <= 0) return -1;      // -1 = 未知，不是 0%
            long p = (long)level * 100 / max;
            if (p < 0) p = 0;
            if (p > 100) p = 100;
            return (int)p;
        }

        private static Dictionary<string, SnmpValue> IndexBySuffix(List<SnmpValue> list)
        {
            var d = new Dictionary<string, SnmpValue>();
            foreach (SnmpValue v in list)
            {
                string key = LastSuffix(v.Oid);
                if (!d.ContainsKey(key)) d[key] = v;
            }
            return d;
        }

        private static string Suffix(string oid, string root)
        {
            if (oid != null && oid.StartsWith(root, StringComparison.Ordinal))
                return oid.Substring(root.Length).TrimStart('.');
            return LastSuffix(oid);
        }

        private static string LastSuffix(string oid)
        {
            if (string.IsNullOrEmpty(oid)) return "";
            int idx = oid.LastIndexOf('.');
            return idx >= 0 ? oid.Substring(idx + 1) : oid;
        }
    }
}
