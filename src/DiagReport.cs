using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>
    /// 诊断报告导出（HTML / JSON / 文本）。
    /// 不引第三方 JSON 库，字符串转义自己写——本工具是单 exe，不想为一份报告带依赖。
    /// 敏感信息按开关打码（内网地址、用户名、序列号），因为报告经常要发给别人看。
    /// </summary>
    internal static class DiagReport
    {
        public const string Title = "打印机工具箱 · 诊断报告";

        // ---------------- 打码 ----------------

        /// <summary>192.168.1.157 → 192.168.*.*；主机名保留首字符；序列号保留末两位。</summary>
        public static string MaskIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return ip;
            string[] parts = ip.Split('.');
            if (parts.Length == 4) return parts[0] + "." + parts[1] + ".*.*";
            return ip;
        }

        public static string MaskHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return host;
            if (host.Length <= 2) return "**";
            return host.Substring(0, 1) + new string('*', Math.Min(6, host.Length - 1));
        }

        public static string MaskSerial(string serial)
        {
            if (string.IsNullOrEmpty(serial)) return serial;
            if (serial.Length <= 2) return "**";
            return new string('*', Math.Min(6, serial.Length - 2)) + serial.Substring(serial.Length - 2);
        }

        public static string MaskUser(string user)
        {
            if (string.IsNullOrEmpty(user)) return user;
            if (user.Length <= 1) return "*";
            return user.Substring(0, 1) + new string('*', Math.Min(6, user.Length - 1));
        }

        // ---------------- JSON ----------------

        public static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string JStr(string v) { return "\"" + JsonEscape(v ?? "") + "\""; }

        private static string JNum(int v) { return v.ToString(CultureInfo.InvariantCulture); }

        private static string JNum(long v) { return v.ToString(CultureInfo.InvariantCulture); }

        private static string JNum(int? v) { return v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "null"; }

        // ---------------- 设备健康 ----------------

        public static string HealthText(DeviceHealth h, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Title + " · 设备健康");
            sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (mask) sb.AppendLine("（本报告已打码：IP、序列号）");
            sb.AppendLine(new string('-', 60));
            sb.AppendLine("IP        : " + (mask ? MaskIp(h.Ip) : h.Ip));
            sb.AppendLine("名称      : " + Or(h.Name));
            sb.AppendLine("型号      : " + Or(h.Model));
            sb.AppendLine("序列号    : " + (mask ? MaskSerial(h.Serial) : Or(h.Serial)));
            sb.AppendLine("IPP 状态  : " + (h.IppOk ? h.StateText : "（未探测/不可达）"));
            sb.AppendLine("状态原因  : " + Or(h.StateReasons));
            sb.AppendLine("能否接活  : " + (h.Accepting ? "是" : "否"));
            sb.AppendLine("排队作业  : " + (h.QueuedJobs >= 0 ? h.QueuedJobs.ToString() : "—"));
            sb.AppendLine("支持格式  : " + h.FormatsText);
            sb.AppendLine("总页数    : " + (h.PageCount > 0 ? h.PageCount.ToString() : "—"));
            sb.AppendLine("在线时长  : " + Or(h.SnmpUpTime));
            sb.AppendLine("结论      : " + h.Verdict);
            string notes = JoinList(h.Notes);
            if (notes.Length > 0) sb.AppendLine("备注      : " + notes);
            if (!string.IsNullOrEmpty(h.Error)) sb.AppendLine("错误      : " + h.Error);
            sb.AppendLine(new string('-', 60));
            sb.AppendLine("耗材：");
            if (h.Supplies.Count == 0) sb.AppendLine("  （未上报）");
            foreach (Supply s in h.Supplies)
            {
                sb.AppendLine("  " + Pad(s.Name, 22) + Pad(Supply.ColorText(s.Color), 8)
                    + Pad(s.PercentText, 8) + Pad(s.Source, 8)
                    + (s.IsEmpty ? "无墨" : (s.IsLow ? "偏低" : (s.Unknown ? "未知" : "正常"))));
            }
            return sb.ToString();
        }

        public static string HealthJson(DeviceHealth h, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"time\":").Append(JStr(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))).Append(",");
            sb.Append("\"ip\":").Append(JStr(mask ? MaskIp(h.Ip) : h.Ip)).Append(",");
            sb.Append("\"name\":").Append(JStr(h.Name)).Append(",");
            sb.Append("\"model\":").Append(JStr(h.Model)).Append(",");
            sb.Append("\"serial\":").Append(JStr(mask ? MaskSerial(h.Serial) : h.Serial)).Append(",");
            sb.Append("\"ippOk\":").Append(h.IppOk ? "true" : "false").Append(",");
            sb.Append("\"ippState\":").Append(JNum(h.IppState)).Append(",");
            sb.Append("\"stateReasons\":").Append(JStr(h.StateReasons)).Append(",");
            sb.Append("\"accepting\":").Append(h.Accepting ? "true" : "false").Append(",");
            sb.Append("\"queuedJobs\":").Append(h.QueuedJobs >= 0 ? h.QueuedJobs.ToString(CultureInfo.InvariantCulture) : "null").Append(",");
            sb.Append("\"pageCount\":").Append(h.PageCount > 0 ? h.PageCount.ToString(CultureInfo.InvariantCulture) : "null").Append(",");
            sb.Append("\"verdict\":").Append(JStr(h.Verdict)).Append(",");
            sb.Append("\"formats\":[");
            for (int i = 0; i < h.Formats.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(JStr(h.Formats[i]));
            }
            sb.Append("],");
            sb.Append("\"supplies\":[");
            for (int i = 0; i < h.Supplies.Count; i++)
            {
                Supply s = h.Supplies[i];
                if (i > 0) sb.Append(",");
                sb.Append("{");
                sb.Append("\"name\":").Append(JStr(s.Name)).Append(",");
                sb.Append("\"color\":").Append(JStr(s.Color)).Append(",");
                sb.Append("\"percent\":").Append(JNum(s.Percent)).Append(",");
                sb.Append("\"source\":").Append(JStr(s.Source)).Append(",");
                sb.Append("\"low\":").Append(s.IsLow ? "true" : "false").Append(",");
                sb.Append("\"empty\":").Append(s.IsEmpty ? "true" : "false");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static string HealthHtml(DeviceHealth h, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(HtmlHead("设备健康 · " + (mask ? MaskIp(h.Ip) : h.Ip)));
            sb.Append("<h1>").Append(Esc(Title)).Append("</h1>");
            sb.Append("<div class=sub>设备健康 · ").Append(Esc(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")))
              .Append(mask ? " · 已打码" : "").Append("</div>");
            sb.Append(VerdictBox(h.Verdict, h.Level));

            sb.Append("<h2>设备</h2><table>");
            Row(sb, "IP", mask ? MaskIp(h.Ip) : h.Ip);
            Row(sb, "名称", h.Name);
            Row(sb, "型号", h.Model);
            Row(sb, "序列号", mask ? MaskSerial(h.Serial) : h.Serial);
            Row(sb, "UUID", h.Uuid);
            Row(sb, "位置", h.Location);
            Row(sb, "IPP 状态", h.IppOk ? h.StateText : "（未探测/不可达）");
            Row(sb, "状态原因", h.StateReasons);
            Row(sb, "能否接活", h.Accepting ? "是" : "否");
            Row(sb, "排队作业", h.QueuedJobs >= 0 ? h.QueuedJobs.ToString() : "");
            Row(sb, "支持格式", h.FormatsText);
            Row(sb, "支持作业操作", JoinOps(h.Operations));
            Row(sb, "双面/颜色/质量", Join3(JoinList(h.Sides), JoinList(h.ColorModes), JoinList(h.Qualities)));
            Row(sb, "可用介质", JoinList(h.MediaReady));
            Row(sb, "总页数", h.PageCount > 0 ? h.PageCount.ToString() : "");
            Row(sb, "在线时长", h.SnmpUpTime);
            Row(sb, "SNMP 型号", h.SnmpName);
            Row(sb, "控制台提示", JoinList(h.ConsoleLines));
            Row(sb, "耗时", "IPP " + h.IppElapsedMs + " ms / SNMP " + h.SnmpElapsedMs + " ms");
            Row(sb, "备注", JoinList(h.Notes));
            Row(sb, "错误", h.Error);
            sb.Append("</table>");

            sb.Append("<h2>耗材</h2>");
            if (h.Supplies.Count == 0) sb.Append("<p class=dim>设备没有上报耗材信息（有些设备只支持厂商私有通道）。</p>");
            else
            {
                sb.Append("<table><tr><th>耗材</th><th>颜色</th><th>剩余</th><th>来源</th><th>状态</th></tr>");
                foreach (Supply s in h.Supplies)
                {
                    string cls = s.IsEmpty ? "bad" : (s.IsLow ? "warn" : (s.Unknown ? "dim" : "ok"));
                    sb.Append("<tr><td>").Append(Esc(s.Name)).Append("</td><td>").Append(Esc(Supply.ColorText(s.Color)))
                      .Append("</td><td>").Append(Esc(s.PercentText)).Append("</td><td>").Append(Esc(s.Source))
                      .Append("</td><td class=").Append(cls).Append(">")
                      .Append(s.IsEmpty ? "无墨" : (s.IsLow ? "偏低" : (s.Unknown ? "未知" : "正常")))
                      .Append("</td></tr>");
                }
                sb.Append("</table>");
            }
            sb.Append(HtmlFoot());
            return sb.ToString();
        }

        // ---------------- 体检 ----------------

        public static string DoctorText(DoctorReport r, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Title + " · 一键体检");
            sb.AppendLine("时间：" + r.At.ToString("yyyy-MM-dd HH:mm:ss"));
            if (mask) sb.AppendLine("（本报告已打码：计算机名、用户名）");
            sb.AppendLine("计算机：" + (mask ? MaskHost(r.Machine) : r.Machine)
                + "　用户：" + (mask ? MaskUser(r.User) : r.User));
            sb.AppendLine("系统：" + r.Os + "　" + r.Integrity);
            sb.AppendLine("结论：" + LevelText(r.Overall) + "（" + r.Summary + "）");
            sb.AppendLine(new string('-', 60));
            foreach (Check c in r.Checks)
            {
                sb.AppendLine("[" + c.LevelText + "] " + c.Name);
                if (c.Detail.Length > 0) sb.AppendLine("    " + c.Detail);
                if (c.Hint.Length > 0) sb.AppendLine("    建议：" + c.Hint);
            }
            return sb.ToString();
        }

        public static string DoctorJson(DoctorReport r, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"time\":").Append(JStr(r.At.ToString("yyyy-MM-dd HH:mm:ss"))).Append(",");
            sb.Append("\"machine\":").Append(JStr(mask ? MaskHost(r.Machine) : r.Machine)).Append(",");
            sb.Append("\"user\":").Append(JStr(mask ? MaskUser(r.User) : r.User)).Append(",");
            sb.Append("\"os\":").Append(JStr(r.Os)).Append(",");
            sb.Append("\"overall\":").Append(JStr(LevelText(r.Overall))).Append(",");
            sb.Append("\"checks\":[");
            for (int i = 0; i < r.Checks.Count; i++)
            {
                Check c = r.Checks[i];
                if (i > 0) sb.Append(",");
                sb.Append("{");
                sb.Append("\"id\":").Append(JStr(c.Id)).Append(",");
                sb.Append("\"name\":").Append(JStr(c.Name)).Append(",");
                sb.Append("\"level\":").Append(JStr(c.LevelText)).Append(",");
                sb.Append("\"detail\":").Append(JStr(c.Detail)).Append(",");
                sb.Append("\"hint\":").Append(JStr(c.Hint)).Append(",");
                sb.Append("\"needsAdmin\":").Append(c.NeedsAdmin ? "true" : "false");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static string DoctorHtml(DoctorReport r, bool mask)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(HtmlHead("一键体检"));
            sb.Append("<h1>").Append(Esc(Title)).Append("</h1>");
            sb.Append("<div class=sub>一键体检 · ").Append(Esc(r.At.ToString("yyyy-MM-dd HH:mm:ss")))
              .Append(mask ? " · 已打码" : "").Append("</div>");
            sb.Append(VerdictBox(LevelText(r.Overall), LevelRank(r.Overall)));
            sb.Append("<p class=dim>计算机 ").Append(Esc(mask ? MaskHost(r.Machine) : r.Machine))
              .Append("　用户 ").Append(Esc(mask ? MaskUser(r.User) : r.User))
              .Append("　").Append(Esc(r.Os)).Append("　").Append(Esc(r.Integrity))
              .Append("</p>");
            sb.Append("<table><tr><th>项目</th><th>结果</th><th>说明</th><th>建议</th></tr>");
            foreach (Check c in r.Checks)
            {
                string cls = c.Level == CheckLevel.Pass ? "ok" : (c.Level == CheckLevel.Fail ? "bad"
                    : (c.Level == CheckLevel.Warn ? "warn" : "dim"));
                sb.Append("<tr><td>").Append(Esc(c.Name)).Append("</td><td class=").Append(cls).Append(">")
                  .Append(Esc(c.LevelText)).Append("</td><td>").Append(Esc(c.Detail))
                  .Append("</td><td>").Append(Esc(c.Hint)).Append("</td></tr>");
            }
            sb.Append("</table>");
            sb.Append(HtmlFoot());
            return sb.ToString();
        }

        // ---------------- 公共骨架 ----------------

        private static string HtmlHead(string title)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=zh-CN><head><meta charset=utf-8>");
            sb.Append("<title>").Append(Esc(Title + " · " + title)).Append("</title>");
            sb.Append("<style>");
            sb.Append("body{font-family:'Microsoft YaHei UI','Microsoft YaHei',sans-serif;margin:28px auto;max-width:980px;color:#22252a;line-height:1.6}");
            sb.Append("h1{font-size:20px;margin:0 0 4px}");
            sb.Append("h2{font-size:15px;margin:22px 0 8px;padding-bottom:4px;border-bottom:1px solid #e6e8eb}");
            sb.Append(".sub{color:#7b8291;font-size:12px;margin-bottom:16px}");
            sb.Append("table{border-collapse:collapse;width:100%;font-size:13px;margin:6px 0 14px}");
            sb.Append("th,td{border:1px solid #e6e8eb;padding:6px 9px;text-align:left;vertical-align:top}");
            sb.Append("th{background:#f5f7fa;font-weight:600;color:#4a5160}");
            sb.Append(".ok{color:#167a34}.warn{color:#a86a00}.bad{color:#b02020}.dim{color:#8c94a3}");
            sb.Append(".verdict{display:inline-block;padding:6px 14px;border-radius:4px;font-weight:700;margin:6px 0 10px}");
            sb.Append(".v0{background:#eef8f0;color:#167a34}.v1{background:#fdf6e7;color:#a86a00}.v2{background:#fdeeee;color:#b02020}.v3{background:#f4f4f5;color:#6b7280}");
            sb.Append("</style></head><body>");
            return sb.ToString();
        }

        private static string HtmlFoot()
        {
            return "<p class=dim style='margin-top:26px;font-size:11px'>由打印机工具箱生成 · "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</p></body></html>";
        }

        private static string VerdictBox(string text, int level)
        {
            int v = level >= 2 ? 2 : (level == 1 ? 1 : 0);
            return "<div class='verdict v" + v + "'>" + Esc(text) + "</div>";
        }

        private static int LevelRank(CheckLevel level)
        {
            if (level == CheckLevel.Fail) return 2;
            if (level == CheckLevel.Warn) return 1;
            if (level == CheckLevel.Pass) return 0;
            return 3;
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

        private static void Row(StringBuilder sb, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            sb.Append("<tr><th style='width:150px'>").Append(Esc(key)).Append("</th><td>")
              .Append(Esc(value)).Append("</td></tr>");
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "";
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        private static string JoinList(List<string> items)
        {
            if (items == null || items.Count == 0) return "";
            return string.Join("、", items.ToArray());
        }

        private static string JoinOps(List<int> ops)
        {
            if (ops == null || ops.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (int op in ops)
            {
                if (sb.Length > 0) sb.Append('、');
                sb.Append("0x").Append(op.ToString("X4", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Join3(string a, string b, string c)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(a)) parts.Add(a);
            if (!string.IsNullOrEmpty(b)) parts.Add(b);
            if (!string.IsNullOrEmpty(c)) parts.Add(c);
            return string.Join(" / ", parts.ToArray());
        }

        private static string Or(string s) { return string.IsNullOrEmpty(s) ? "—" : s; }

        private static string Pad(string s, int width)
        {
            if (s == null) s = "";
            if (s.Length >= width) return s.Substring(0, width) + " ";
            return s + new string(' ', width - s.Length);
        }

        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                    .Replace("\"", "&quot;").Replace("\n", "<br>");
        }
    }
}
