using System;
using System.Collections.Generic;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>一个耗材条目的统一形态（SNMP 和 IPP 两个来源合并后都落在这里）。</summary>
    internal sealed class Supply
    {
        public string Name = "";
        public string Color = "";
        public string Type = "";
        public int Level = -1;      // 原始值，-1 = 未上报
        public int Max = -1;
        public int Percent = -1;    // -1 = 未知（绝不能当 0% 显示）
        public string Source = "";

        public bool Unknown { get { return Percent < 0; } }
        public bool IsLow { get { return Percent >= 0 && Percent <= 10; } }
        public bool IsEmpty { get { return Percent == 0; } }

        public string PercentText { get { return Percent < 0 ? "未知" : Percent + "%"; } }

        public string DisplayText
        {
            get
            {
                string n = Name.Length > 0 ? Name : "未命名耗材";
                if (Color.Length > 0) n = n + "（" + ColorText(Color) + "）";
                return n;
            }
        }

        public static string ColorText(string color)
        {
            if (string.IsNullOrEmpty(color)) return "";
            switch (color.Trim().ToLowerInvariant())
            {
                case "black": return "黑";
                case "cyan": return "青";
                case "magenta": return "品红";
                case "yellow": return "黄";
                case "red": return "红";
                case "green": return "绿";
                case "blue": return "蓝";
                case "photoblack": return "照片黑";
                case "matteblack": return "磨砂黑";
                case "gray": return "灰";
                case "lightcyan": return "浅青";
                case "lightmagenta": return "浅品红";
                case "none": return "";
                default: return color;
            }
        }
    }

    /// <summary>一台设备的体检结果：状态、能力、耗材、页数。</summary>
    internal sealed class DeviceHealth
    {
        public string Ip = "";
        public string Path = "/ipp/print";
        public string Name = "";
        public string Model = "";
        public string Serial = "";
        public string Uuid = "";
        public string Location = "";
        public string Info = "";
        public string MoreInfo = "";

        public int IppState = -1;
        public string StateReasons = "";
        public string StateMessage = "";
        public bool Accepting = true;
        public int QueuedJobs = -1;

        public long PageCount = -1;
        public long UpSeconds = -1;

        public bool FormatsProbed;
        public List<string> Formats = new List<string>();
        public List<int> Operations = new List<int>();

        public List<Supply> Supplies = new List<Supply>();
        public List<string> MediaReady = new List<string>();
        public List<string> ColorModes = new List<string>();
        public List<string> Sides = new List<string>();
        public List<string> Qualities = new List<string>();

        public string SnmpDescr = "";
        public string SnmpName = "";
        public string SnmpStatus = "";
        public string SnmpUpTime = "";
        public string SnmpErrorState = "";
        public List<string> ConsoleLines = new List<string>();
        public List<string> Notes = new List<string>();

        public string Error = "";
        public int IppElapsedMs;
        public int SnmpElapsedMs;

        public bool IppOk { get { return Error.Length == 0; } }

        public string DisplayName
        {
            get
            {
                if (Name.Length > 0) return Name;
                if (Model.Length > 0) return Model;
                if (SnmpName.Length > 0) return SnmpName;
                return Ip;
            }
        }

        public bool SupportsPdf { get { return Formats.Contains("application/pdf"); } }
        public bool SupportsJpeg { get { return Formats.Contains("image/jpeg"); } }
        public bool SupportsJobs { get { return Operations.Contains(0x0002) || Operations.Contains(0x0005); } }

        public string FormatsText
        {
            get
            {
                if (!FormatsProbed) return "未探测";
                if (Formats.Count == 0) return "设备未上报";
                return string.Join(", ", Formats.ToArray());
            }
        }

        public string StateText
        {
            get
            {
                string s = Ipp2.PrinterStateText(IppState);
                if (StateReasons.Length > 0 && StateReasons != "none") s = s + " / " + StateReasons;
                return s;
            }
        }

        /// <summary>0=正常，1=警告，2=故障。</summary>
        public int Level
        {
            get
            {
                if (!IppOk) return 2;
                if (IppState == 5) return 2;
                string r = StateReasons.ToLowerInvariant();
                if (r.IndexOf("jam", StringComparison.Ordinal) >= 0) return 2;
                if (r.IndexOf("empty", StringComparison.Ordinal) >= 0) return 2;
                if (r.IndexOf("door-open", StringComparison.Ordinal) >= 0) return 2;
                if (r.IndexOf("cover-open", StringComparison.Ordinal) >= 0) return 2;
                if (r.IndexOf("error", StringComparison.Ordinal) >= 0) return 2;
                if (!Accepting) return 2;
                foreach (Supply s in Supplies)
                {
                    if (s.IsEmpty) return 2;
                }
                if (r.IndexOf("low", StringComparison.Ordinal) >= 0) return 1;
                foreach (Supply s in Supplies)
                {
                    if (s.IsLow) return 1;
                }
                if (StateReasons.IndexOf("off-line", StringComparison.Ordinal) >= 0) return 1;
                return 0;
            }
        }

        public string Verdict
        {
            get
            {
                int level = Level;
                if (level == 2) return "故障/需处理";
                if (level == 1) return "有警告";
                return "正常";
            }
        }

        public string SupplySummary
        {
            get
            {
                if (Supplies.Count == 0) return "未上报";
                var parts = new List<string>();
                foreach (Supply s in Supplies)
                {
                    string label = s.Color.Length > 0 ? Supply.ColorText(s.Color) : s.Name;
                    if (label.Length > 12) label = label.Substring(0, 12);
                    parts.Add(label + " " + s.PercentText);
                }
                return string.Join(" / ", parts.ToArray());
            }
        }
    }

    /// <summary>把 IPP 与 SNMP 两路数据合成一份体检结果。</summary>
    internal static class DeviceProbe
    {
        /// <summary>常见 state-reason 翻成人话。</summary>
        public static string TranslateReasons(string reasons)
        {
            if (string.IsNullOrEmpty(reasons) || reasons == "none") return "无";
            string[] parts = reasons.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var outParts = new List<string>();
            foreach (string raw in parts)
            {
                string s = raw.Trim();
                string t = TranslateOne(s);
                if (t.Length > 0 && !outParts.Contains(t)) outParts.Add(t);
            }
            return outParts.Count == 0 ? reasons : string.Join("、", outParts.ToArray());
        }

        private static string TranslateOne(string s)
        {
            switch (s)
            {
                case "none": return "无";
                case "media-empty": return "缺纸";
                case "media-empty-error": return "缺纸(错误)";
                case "media-jam": return "卡纸";
                case "media-jam-error": return "卡纸(错误)";
                case "media-needed": return "需要装纸";
                case "media-low": return "纸将尽";
                case "cover-open": return "盖板打开";
                case "door-open": return "门打开";
                case "interlock-open": return "联锁未闭合";
                case "marker-supply-empty": return "耗材用尽";
                case "marker-supply-low": return "耗材不足";
                case "marker-waste-almost-full": return "废液盒将满";
                case "marker-waste-full": return "废液盒已满";
                case "off-line": return "脱机";
                case "paused": return "已暂停";
                case "moving-to-paused": return "正在暂停";
                case "shutdown": return "关机中";
                case "toner-empty": return "墨粉用尽";
                case "toner-low": return "墨粉不足";
                case "input-tray-missing": return "纸盒缺失";
                case "output-area-full": return "出纸仓满";
                case "output-tray-missing": return "出纸盒缺失";
                case "connecting-to-device": return "正在连接设备";
                case "timed-out": return "通信超时";
                case "service-requested": return "请求维修";
                case "spool-area-full": return "缓冲已满";
                case "fuser-over-temp": return "定影过热";
                case "fuser-under-temp": return "定影温度不足";
                case "opc-life-over": return "感光鼓寿命到";
                case "developer-empty": return "显影剂空";
                case "developer-low": return "显影剂不足";
                case "calibrating": return "正在校准";
                case "printing": return "打印中";
                case "processing-to-stop-point": return "正在收尾";
                default:
                    if (s.EndsWith("-report", StringComparison.Ordinal)) return TranslateOne(s.Substring(0, s.Length - 7));
                    if (s.EndsWith("-warning", StringComparison.Ordinal)) return TranslateOne(s.Substring(0, s.Length - 8));
                    return s;
            }
        }

        /// <summary>完整探测：IPP 属性 + SNMP 摘要。任一路失败不影响另一路。</summary>
        public static DeviceHealth Probe(string ip, string path, string community,
            int ippTimeoutMs, int snmpTimeoutMs, bool withSnmp)
        {
            var h = new DeviceHealth();
            h.Ip = ip;
            h.Path = string.IsNullOrEmpty(path) ? "/ipp/print" : path;

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            IppResponse resp = Ipp2.PrinterAttributes(ip, h.Path, Ipp2.DefaultAttrs, ippTimeoutMs);
            sw.Stop();
            h.IppElapsedMs = (int)sw.ElapsedMilliseconds;

            if (!resp.Ok)
            {
                h.Error = string.IsNullOrEmpty(resp.Error) ? resp.StatusText : resp.Error;
            }
            else
            {
                h.Name = resp.Text("printer-name");
                if (h.Name.Length == 0) h.Name = resp.Text("printer-info");
                h.Info = resp.Text("printer-info");
                h.Model = resp.Text("printer-make-and-model");
                h.Location = resp.Text("printer-location");
                h.Uuid = resp.Text("printer-uuid");
                h.Serial = resp.Text("printer-serial-number");
                h.MoreInfo = resp.Text("printer-more-info");
                h.IppState = resp.Int("printer-state");
                h.StateReasons = resp.Text("printer-state-reasons");
                h.StateMessage = resp.Text("printer-state-message");
                IppAttr accepting = resp.Find("printer-is-accepting-jobs");
                h.Accepting = accepting == null ? true : accepting.Bool;
                h.QueuedJobs = resp.Int("queued-job-count");

                IppAttr up = resp.Find("printer-up-time");
                if (up != null) h.UpSeconds = up.Int;

                IppAttr fmts = resp.Find("document-format-supported");
                if (fmts != null)
                {
                    h.FormatsProbed = true;
                    foreach (object o in fmts.Values)
                    {
                        string s = o as string;
                        if (!string.IsNullOrEmpty(s)) h.Formats.Add(s);
                    }
                }

                IppAttr ops = resp.Find("operations-supported");
                if (ops != null)
                {
                    foreach (object o in ops.Values)
                    {
                        if (o is int) h.Operations.Add((int)o);
                    }
                }

                ReadSupplyAttributes(resp, h);
                ReadList(resp, "media-ready", h.MediaReady);
                ReadList(resp, "print-color-mode-supported", h.ColorModes);
                ReadList(resp, "sides-supported", h.Sides);
                ReadList(resp, "print-quality-supported", h.Qualities);

                if (h.Serial.Length == 0)
                {
                    string devId = resp.Text("printer-device-id");
                    h.Serial = ExtractSerial(devId);
                }
            }

            if (withSnmp)
            {
                System.Diagnostics.Stopwatch sw2 = System.Diagnostics.Stopwatch.StartNew();
                SnmpReport sr = Snmp.Read(ip, community, snmpTimeoutMs);
                sw2.Stop();
                h.SnmpElapsedMs = (int)sw2.ElapsedMilliseconds;
                if (sr.Ok)
                {
                    h.SnmpDescr = sr.Descr;
                    h.SnmpName = sr.Name;
                    h.SnmpStatus = sr.StatusText;
                    h.SnmpUpTime = sr.UpTimeText;
                    h.SnmpErrorState = DescribeErrorState(sr.DetectedErrorState);
                    if (sr.PageCount >= 0) h.PageCount = sr.PageCount;
                    if (sr.Serial.Length > 0 && h.Serial.Length == 0) h.Serial = sr.Serial;
                    h.ConsoleLines.AddRange(sr.DisplayLines);
                    MergeSupplies(h, sr.Supplies);
                }
                else
                {
                    h.Notes.Add("SNMP 未响应（" + sr.Error + "）；耗材只能看 IPP 是否上报。");
                }
            }

            if (h.IppOk && h.PageCount < 0 && h.UpSeconds >= 0) { /* up-time 不是页数，不猜 */ }
            if (h.IppOk && h.Supplies.Count == 0 && !withSnmp)
                h.Notes.Add("这台设备没有上报 marker-* 属性，耗材未知。");
            return h;
        }

        private static void ReadSupplyAttributes(IppResponse resp, DeviceHealth h)
        {
            IppAttr names = resp.Find("marker-names");
            IppAttr levels = resp.Find("marker-levels");
            IppAttr lows = resp.Find("marker-low-levels");
            IppAttr highs = resp.Find("marker-high-levels");
            IppAttr types = resp.Find("marker-types");
            IppAttr colors = resp.Find("marker-colors");
            if (names == null && levels == null) return;

            int count = 0;
            if (names != null) count = Math.Max(count, names.Values.Count);
            if (levels != null) count = Math.Max(count, levels.Values.Count);
            if (colors != null) count = Math.Max(count, colors.Values.Count);

            for (int i = 0; i < count; i++)
            {
                Supply s = new Supply();
                s.Source = "IPP";
                s.Name = ValueAt(names, i);
                s.Color = ValueAt(colors, i);
                string typeText = ValueAt(types, i);
                if (typeText.Length > 0) s.Type = typeText;
                string lv = ValueAt(levels, i);
                int n;
                if (int.TryParse(lv, out n)) s.Level = n;
                // marker-high-levels 语义是「上限」，个别固件给的是「满值」
                string hv = ValueAt(highs, i);
                if (int.TryParse(hv, out n) && n > 0) s.Max = n;
                if (s.Max <= 0) s.Max = 100;         // 绝大多数设备直接按百分比给 level
                s.Percent = Snmp.ComputePercent(s.Level, s.Max);
                if (s.Name.Length == 0 && s.Color.Length == 0) s.Name = "耗材" + (i + 1);
                h.Supplies.Add(s);
            }
        }

        private static void MergeSupplies(DeviceHealth h, List<Supply> snmpSupplies)
        {
            if (snmpSupplies.Count == 0) return;
            // IPP 已有同色条目时，用 SNMP 的补全未知值；否则追加
            foreach (Supply s in snmpSupplies)
            {
                Supply match = null;
                foreach (Supply exist in h.Supplies)
                {
                    if (exist.Color.Length > 0 && s.Color.Length > 0 &&
                        string.Equals(exist.Color, s.Color, StringComparison.OrdinalIgnoreCase))
                    {
                        match = exist;
                        break;
                    }
                }
                if (match == null)
                {
                    h.Supplies.Add(s);
                }
                else
                {
                    if (match.Percent < 0 && s.Percent >= 0)
                    {
                        match.Percent = s.Percent;
                        match.Level = s.Level;
                        match.Max = s.Max;
                    }
                    if (match.Name.Length == 0) match.Name = s.Name;
                }
            }
        }

        private static string ValueAt(IppAttr a, int index)
        {
            if (a == null || index < 0 || index >= a.Values.Count) return "";
            object v = a.Values[index];
            if (v == null) return "";
            return Convert.ToString(v).Trim();
        }

        private static void ReadList(IppResponse resp, string name, List<string> target)
        {
            IppAttr a = resp.Find(name);
            if (a == null) return;
            foreach (object o in a.Values)
            {
                string s = o as string;
                if (!string.IsNullOrEmpty(s)) target.Add(s);
            }
        }

        private static string ExtractSerial(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return "";
            string[] parts = deviceId.Split(';');
            foreach (string p in parts)
            {
                string s = p.Trim();
                int eq = s.IndexOf('=');
                if (eq <= 0) continue;
                string key = s.Substring(0, eq).Trim().ToUpperInvariant();
                string val = s.Substring(eq + 1).Trim();
                if ((key == "SERIAL" || key == "SN" || key == "S") && val.Length >= 3) return val;
            }
            return "";
        }

        /// <summary>hrPrinterDetectedErrorState 的位定义（RFC 3805）。</summary>
        public static string DescribeErrorState(byte[] bits)
        {
            if (bits == null || bits.Length == 0) return "";
            int v = 0;
            for (int i = 0; i < bits.Length && i < 4; i++) v = (v << 8) | bits[i];
            if (v == 0) return "无";
            var parts = new List<string>();
            if ((v & 0x8000) != 0) parts.Add("低纸");
            if ((v & 0x4000) != 0) parts.Add("无纸");
            if ((v & 0x2000) != 0) parts.Add("低墨");
            if ((v & 0x1000) != 0) parts.Add("无墨");
            if ((v & 0x0800) != 0) parts.Add("门开");
            if ((v & 0x0400) != 0) parts.Add("卡纸");
            if ((v & 0x0200) != 0) parts.Add("脱机");
            if ((v & 0x0100) != 0) parts.Add("需维修");
            if ((v & 0x0080) != 0) parts.Add("输出区满");
            if ((v & 0x0040) != 0) parts.Add("输入托盘缺失");
            if ((v & 0x0020) != 0) parts.Add("输出托盘缺失");
            return parts.Count == 0 ? "0x" + v.ToString("x4") : string.Join("、", parts.ToArray());
        }
    }
}
