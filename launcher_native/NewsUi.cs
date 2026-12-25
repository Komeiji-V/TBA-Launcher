using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>公告窗口统一使用原生标题栏，并应用与主启动器一致的深色标题栏/图标。</summary>
    internal abstract class NewsDialogForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected NewsDialogForm()
        {
            // 原生窗口边框 + 标题栏；顶部图标/深色标题栏与主启动器保持同一套外观。
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = true;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                var dark = 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
                DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
                var round = 2;
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch { }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            base.OnKeyDown(e);
        }

        protected void EnableDrag(Control control)
        {
            if (control == null) return;
            control.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                const int WM_NCLBUTTONDOWN = 0xA1;
                const int HTCAPTION = 2;
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            };
        }
    }

    /// <summary>与主界面配色一致的自绘圆角按钮。</summary>
    internal sealed class NewsButton : Button
    {
        private readonly bool _primary;
        private bool _hover;

        public NewsButton(string text, bool primary)
        {
            Text = text;
            _primary = primary;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Font = Theme.F(14f);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill;
            Color border;
            Color text;
            if (!Enabled)
            {
                fill = Theme.DisabledBg; border = Theme.Border; text = Theme.Muted;
            }
            else if (_primary)
            {
                fill = _hover ? Theme.AccentHover : Theme.Accent;
                border = fill;
                text = Theme.Bg;
            }
            else
            {
                fill = _hover ? Theme.CardHover : Theme.Card;
                border = _hover ? Theme.Accent : Theme.Border;
                text = Theme.Text;
            }
            Theme.FillRound(g, r, fill, border, 7f);
            TextRenderer.DrawText(g, Text, Font, r, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>卡片面板：背景跟随父窗口，绘制圆角卡片并保留给子控件的空间。</summary>
    internal sealed class NewsCardPanel : Panel
    {
        public NewsCardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card2;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.FillRound(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), BackColor, Theme.Border, 9f);
            base.OnPaint(e);
        }
    }

    internal static class NewsDialogUi
    {
        public static Label Eyebrow(string text, int left, int top)
        {
            return new Label
            {
                Text = text, Left = left, Top = top, AutoSize = true,
                ForeColor = Theme.Accent, Font = Theme.F(11f, FontStyle.Bold),
                BackColor = Color.Transparent
            };
        }

        public static Label TextLabel(string text, int left, int top, int width, int height,
            Color color, float size, FontStyle style = FontStyle.Regular)
        {
            return new Label
            {
                Text = text, Left = left, Top = top, Width = width, Height = height,
                ForeColor = color, Font = Theme.F(size, style),
                BackColor = Color.Transparent, AutoEllipsis = true
            };
        }
    }
}
