using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace PrinterIpFix
{
    /// <summary>新页签共用的控件构造工具，保证和「驱动检测」页同一套观感。</summary>
    internal static class UiKit
    {
        public static readonly Font UiFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Color Muted = Color.FromArgb(90, 90, 90);
        public static readonly Color OkColor = Color.FromArgb(22, 122, 52);
        public static readonly Color WarnColor = Color.FromArgb(168, 106, 0);
        public static readonly Color FailColor = Color.FromArgb(176, 32, 32);

        public static Button MakeButton(string text, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.Width = width;
            b.Height = 28;
            b.Font = UiFont;
            b.Margin = new Padding(0, 2, 6, 2);
            b.UseVisualStyleBackColor = true;
            return b;
        }

        public static Label MakeLabel(string text, int width)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = false;
            l.Width = width;
            l.Height = 26;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.ForeColor = Muted;
            l.Font = UiFont;
            l.Margin = new Padding(6, 2, 0, 2);
            return l;
        }

        public static TextBox MakeText(int width)
        {
            TextBox t = new TextBox();
            t.Width = width;
            t.Height = 26;
            t.Font = UiFont;
            t.Margin = new Padding(0, 3, 6, 2);
            return t;
        }

        public static ComboBox MakeCombo(int width)
        {
            ComboBox c = new ComboBox();
            c.Width = width;
            c.Font = UiFont;
            c.DropDownStyle = ComboBoxStyle.DropDown;
            c.Margin = new Padding(0, 3, 6, 2);
            return c;
        }

        public static CheckBox MakeCheck(string text, bool value)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.AutoSize = true;
            c.Font = UiFont;
            c.Margin = new Padding(0, 5, 8, 2);
            return c;
        }

        public static ListView MakeList()
        {
            ListView lv = new ListView();
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.GridLines = true;
            lv.HideSelection = false;
            lv.MultiSelect = true;
            lv.Font = UiFont;
            lv.Dock = DockStyle.Fill;
            return lv;
        }

        public static void Column(ListView lv, string title, int width)
        {
            lv.Columns.Add(title, width);
        }

        public static TextBox MakeLog(int height)
        {
            TextBox t = new TextBox();
            t.Multiline = true;
            t.ScrollBars = ScrollBars.Vertical;
            t.ReadOnly = true;
            t.Font = new Font("Consolas", 9F);
            t.BackColor = Color.FromArgb(252, 252, 252);
            t.Dock = DockStyle.Fill;
            t.Height = height;
            return t;
        }

        public static void Log(TextBox box, string line)
        {
            if (box == null) return;
            if (box.TextLength > 200000) box.Text = box.Text.Substring(box.TextLength - 120000);
            box.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + line + Environment.NewLine);
        }

        public static void Tip(string text)
        {
            MessageBox.Show(text, "打印机工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void Bad(string text)
        {
            MessageBox.Show(text, "打印机工具箱", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>后台跑一件可能慢的事，期间把按钮禁掉。</summary>
        public static void RunAsync(Control owner, Button button, Action work)
        {
            if (work == null) return;
            if (button != null) button.Enabled = false;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { work(); }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    try
                    {
                        owner.BeginInvoke((MethodInvoker)delegate() { Bad("执行失败：" + msg); });
                    }
                    catch { }
                }
                finally
                {
                    if (button != null)
                    {
                        try { owner.BeginInvoke((MethodInvoker)delegate() { button.Enabled = true; }); }
                        catch { }
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public static void Invoke(Control c, MethodInvoker action)
        {
            if (c == null || action == null) return;
            try
            {
                if (c.InvokeRequired) c.BeginInvoke(action);
                else action();
            }
            catch { }
        }

        public static string OrDash(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }
    }
}
