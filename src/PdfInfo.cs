using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PrinterIpFix
{
    /// <summary>不依赖任何第三方库的 PDF 摘要：页数、版本、生成器、是否加密。</summary>
    internal sealed class PdfSummary
    {
        public string Path = "";
        public bool IsPdf;
        public string Version = "";
        public int Pages = -1;
        public string PagesMethod = "";      // "Count" / "Type/Page" / "未知"
        public string Producer = "";
        public string Creator = "";
        public bool Encrypted;
        public bool Linearized;
        public bool HasFont;
        public bool HasImage;
        public long SizeBytes;
        public string Error = "";

        public string PagesText { get { return Pages < 0 ? "未知" : Pages + " 页"; } }
        public string ScanHint
        {
            get
            {
                if (!IsPdf) return "";
                if (!HasFont && HasImage) return "疑似扫描件（无字体、有图像）";
                if (!HasFont) return "无字体信息，可能不含文字层";
                return "";
            }
        }
    }

    internal static class PdfInfo
    {
        /// <summary>看文件头判断是不是 PDF/JPEG/PNG/TIFF，返回人类可读的格式名。</summary>
        public static string SniffFormat(string path)
        {
            try
            {
                using (FileStream fs = File.OpenRead(path))
                {
                    byte[] head = new byte[8];
                    int n = fs.Read(head, 0, head.Length);
                    if (n >= 5 && head[0] == 0x25 && head[1] == 0x50 && head[2] == 0x44 && head[3] == 0x46)
                        return "PDF";
                    if (n >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return "JPEG";
                    if (n >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
                        return "PNG";
                    if (n >= 4 && ((head[0] == 0x49 && head[1] == 0x49) || (head[0] == 0x4D && head[1] == 0x4D)))
                        return "TIFF";
                    if (n >= 4 && head[0] == 0x50 && head[1] == 0x4B) return "ZIP/DOCX";
                    if (n >= 2 && head[0] == 0x1F && head[1] == 0x8B) return "GZIP";
                    return "未知";
                }
            }
            catch { return "未知"; }
        }

        /// <summary>
        /// 解析 PDF 摘要。只读头尾各 256 KB，遇到加密/对象流压缩时页数可能读不到，
        /// 这时 Pages 保持 -1，绝不猜一个数字。
        /// </summary>
        public static PdfSummary Inspect(string path)
        {
            var s = new PdfSummary();
            s.Path = path;
            try
            {
                FileInfo fi = new FileInfo(path);
                s.SizeBytes = fi.Length;
                using (FileStream fs = File.OpenRead(path))
                {
                    int headLen = (int)Math.Min(fi.Length, 262144);
                    byte[] head = new byte[headLen];
                    int hn = fs.Read(head, 0, headLen);
                    if (hn < 8)
                    {
                        s.Error = "文件太小";
                        return s;
                    }
                    if (!(head[0] == 0x25 && head[1] == 0x50 && head[2] == 0x44 && head[3] == 0x46))
                    {
                        s.Error = "不是 PDF（文件头不是 %PDF）";
                        return s;
                    }
                    s.IsPdf = true;
                    s.Version = Encoding.ASCII.GetString(head, 5, Math.Min(3, hn - 5)).Trim();

                    string headText = Latin1(head, hn);
                    s.Linearized = headText.IndexOf("/Linearized", StringComparison.Ordinal) >= 0;
                    s.Encrypted = headText.IndexOf("/Encrypt", StringComparison.Ordinal) >= 0;
                    s.HasFont = headText.IndexOf("/Font", StringComparison.Ordinal) >= 0;
                    s.HasImage = headText.IndexOf("/Image", StringComparison.Ordinal) >= 0;
                    s.Producer = ExtractInfo(headText, "Producer");
                    s.Creator = ExtractInfo(headText, "Creator");

                    // 页数：先数 "/Type /Page"（不含 Pages），再看 /Count
                    int typePages = CountTypePages(headText);
                    int maxCount = MaxCount(headText);

                    string tailText = "";
                    if (fi.Length > headLen)
                    {
                        long back = Math.Min(262144, fi.Length - headLen);
                        fs.Seek(fi.Length - back, SeekOrigin.Begin);
                        byte[] tail = new byte[(int)back];
                        int tn = fs.Read(tail, 0, tail.Length);
                        tailText = Latin1(tail, tn);
                        if (!s.Encrypted) s.Encrypted = tailText.IndexOf("/Encrypt", StringComparison.Ordinal) >= 0;
                        int tType = CountTypePages(tailText);
                        int tCount = MaxCount(tailText);
                        if (tType > typePages) typePages = tType;
                        if (tCount > maxCount) maxCount = tCount;
                    }

                    if (maxCount > 0)
                    {
                        s.Pages = maxCount;
                        s.PagesMethod = "Count";
                    }
                    else if (typePages > 0)
                    {
                        s.Pages = typePages;
                        s.PagesMethod = "Type/Page";
                    }
                    else
                    {
                        s.PagesMethod = "未知（可能是对象流压缩或加密）";
                    }
                }
            }
            catch (Exception ex)
            {
                s.Error = ex.Message;
            }
            return s;
        }

        private static string Latin1(byte[] data, int len)
        {
            char[] chars = new char[len];
            for (int i = 0; i < len; i++) chars[i] = (char)data[i];
            return new string(chars);
        }

        private static int CountTypePages(string text)
        {
            int count = 0;
            int idx = 0;
            while (true)
            {
                idx = text.IndexOf("/Type", idx, StringComparison.Ordinal);
                if (idx < 0) break;
                int p = idx + 5;
                while (p < text.Length && (text[p] == ' ' || text[p] == '\r' || text[p] == '\n' || text[p] == '\t')) p++;
                if (p + 5 <= text.Length && text.Substring(p, 5) == "/Page")
                {
                    // 排除 /Pages
                    if (p + 5 == text.Length || text[p + 5] != 's') count++;
                }
                idx = p;
            }
            return count;
        }

        private static int MaxCount(string text)
        {
            int best = 0;
            int idx = 0;
            while (true)
            {
                idx = text.IndexOf("/Count", idx, StringComparison.Ordinal);
                if (idx < 0) break;
                int p = idx + 6;
                while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
                int start = p;
                while (p < text.Length && text[p] >= '0' && text[p] <= '9') p++;
                if (p > start)
                {
                    int v;
                    if (int.TryParse(text.Substring(start, p - start), out v) && v > best && v < 100000) best = v;
                }
                idx = p;
            }
            return best;
        }

        private static string ExtractInfo(string text, string key)
        {
            int idx = text.IndexOf("/" + key, StringComparison.Ordinal);
            if (idx < 0) return "";
            int p = idx + key.Length + 1;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\r' || text[p] == '\n' || text[p] == '\t')) p++;
            if (p >= text.Length) return "";
            if (text[p] == '(')
            {
                int depth = 1;
                p++;
                var sb = new StringBuilder();
                while (p < text.Length && depth > 0)
                {
                    char c = text[p];
                    if (c == '\\' && p + 1 < text.Length)
                    {
                        char n = text[p + 1];
                        if (n == 'n') sb.Append('\n');
                        else if (n == 'r') sb.Append('\r');
                        else if (n == 't') sb.Append('\t');
                        else if (n == '(' || n == ')' || n == '\\') sb.Append(n);
                        else sb.Append(n);
                        p += 2;
                        continue;
                    }
                    if (c == '(') depth++;
                    else if (c == ')') depth--;
                    if (depth > 0) sb.Append(c);
                    p++;
                }
                return sb.ToString().Trim();
            }
            if (text[p] == '<')
            {
                int end = text.IndexOf('>', p);
                if (end > p) return "(UTF-16) " + text.Substring(p + 1, end - p - 1);
            }
            return "";
        }

        /// <summary>批量看一个目录里的 PDF，给「打印前预估」用。</summary>
        public static List<PdfSummary> InspectMany(IEnumerable<string> files, out int totalPages)
        {
            var list = new List<PdfSummary>();
            totalPages = 0;
            foreach (string f in files)
            {
                PdfSummary s = Inspect(f);
                list.Add(s);
                if (s.Pages > 0) totalPages += s.Pages;
            }
            return list;
        }
    }
}
