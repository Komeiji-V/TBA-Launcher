using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>Godot 原版配色、字体与绘制辅助。</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(11, 16, 23);        // #0b1017
        public static readonly Color Card = Color.FromArgb(20, 27, 36);      // #141b24
        public static readonly Color Card2 = Color.FromArgb(14, 21, 28);     // #0e151c
        public static readonly Color Border = Color.FromArgb(38, 50, 64);    // #263240
        public static readonly Color Text = Color.FromArgb(230, 237, 243);   // #e6edf3
        public static readonly Color Muted = Color.FromArgb(139, 152, 165);  // #8b98a5
        public static readonly Color Accent = Color.FromArgb(231, 179, 90);  // #e7b35a
        public static readonly Color AccentHover = Color.FromArgb(240, 194, 116); // #f0c274
        public static readonly Color AccentDown = Color.FromArgb(201, 149, 63);   // #c9953f
        public static readonly Color Ok = Color.FromArgb(93, 211, 158);     // #5dd39e
        public static readonly Color Err = Color.FromArgb(255, 107, 107);   // #ff6b6b
        public static readonly Color CardHover = Color.FromArgb(26, 37, 50); // #1a2532
        public static readonly Color CardDown = Color.FromArgb(17, 26, 36);  // #111a24
        public static readonly Color DisabledBg = Color.FromArgb(26, 34, 44);
        public static readonly Color ScrollThumb = Color.FromArgb(70, 88, 108);
        public static readonly Color ScrollTrack = Color.FromArgb(12, 18, 25);

        public static float Scale = 1f;

        private static string _family;
        private static readonly Dictionary<string, Font> FontCache = new Dictionary<string, Font>();
        private static readonly Dictionary<string, Font> MonoCache = new Dictionary<string, Font>();

        public static int S(float design)
        {
            return (int)Math.Round(design * Scale, MidpointRounding.AwayFromZero);
        }

        public static void ResetFonts()
        {
            // 不 Dispose：TextBox 等原生控件可能还引用着旧 Font，
            // DPI 切换时先清空缓存、等控件换上新字体即可。
            FontCache.Clear();
            MonoCache.Clear();
            _family = null;
        }

        private static string Family
        {
            get
            {
                if (_family != null) return _family;
                var wanted = new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Noto Sans CJK SC" };
                foreach (var name in wanted)
                {
                    try
                    {
                        var ff = new FontFamily(name);
                        _family = name;
                        ff.Dispose();
                        return _family;
                    }
                    catch { }
                }
                _family = "Arial";
                return _family;
            }
        }

        /// <summary>按设计稿像素创建字体（已经按 Scale 放大）。</summary>
        public static Font F(float designPx, FontStyle style = FontStyle.Regular)
        {
            var px = Math.Max(1f, designPx * Scale);
            var key = ((int)Math.Round(px * 4)).ToString() + "|" + (int)style;
            Font font;
            if (FontCache.TryGetValue(key, out font)) return font;
            try { font = new Font(Family, px, style, GraphicsUnit.Pixel); }
            catch { font = new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel); }
            FontCache[key] = font;
            return font;
        }

        public static Font Mono(float designPx)
        {
            var px = Math.Max(1f, designPx * Scale);
            var key = ((int)Math.Round(px * 4)).ToString();
            Font font;
            if (MonoCache.TryGetValue(key, out font)) return font;
            try { font = new Font("Consolas", px, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch { font = new Font(FontFamily.GenericMonospace, px, FontStyle.Regular, GraphicsUnit.Pixel); }
            MonoCache[key] = font;
            return font;
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            if (r.Width <= 0.5f || r.Height <= 0.5f)
            {
                path.AddRectangle(r);
                return path;
            }
            radius = Math.Max(0f, Math.Min(radius, Math.Min(r.Width, r.Height) / 2f));
            if (radius < 0.5f)
            {
                path.AddRectangle(r);
                return path;
            }
            var d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Rectangle r, Color fill, Color border, float radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            var rr = new RectangleF(r.X, r.Y, r.Width, r.Height);
            using (var path = RoundRect(rr, radius * Scale))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (border.A > 0)
                {
                    using (var pen = new Pen(border, Math.Max(1f, Scale)))
                    {
                        var inset = new RectangleF(r.X + pen.Width / 2f, r.Y + pen.Width / 2f,
                            r.Width - pen.Width, r.Height - pen.Width);
                        using (var bp = RoundRect(inset, Math.Max(0f, radius * Scale - pen.Width / 2f)))
                            g.DrawPath(pen, bp);
                    }
                }
            }
        }

        public static int LineHeight(Font f)
        {
            return TextRenderer.MeasureText("国Ag", f, new Size(4096, 4096),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height;
        }

        public static Size Measure(string text, Font f)
        {
            if (text == null) text = "";
            return TextRenderer.MeasureText(text, f, new Size(100000, 4096),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        private const TextFormatFlags BaseFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public static void DrawText(Graphics g, string text, Font f, Color color, Rectangle r,
            ContentAlignment align = ContentAlignment.MiddleLeft, bool ellipsis = true)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 0 || r.Height <= 0) return;
            var flags = BaseFlags | TextFormatFlags.SingleLine;
            if (ellipsis) flags |= TextFormatFlags.EndEllipsis;
            if (align == ContentAlignment.MiddleLeft || align == ContentAlignment.MiddleCenter ||
                align == ContentAlignment.MiddleRight)
                flags |= TextFormatFlags.VerticalCenter;
            if (align == ContentAlignment.MiddleCenter || align == ContentAlignment.TopCenter ||
                align == ContentAlignment.BottomCenter)
                flags |= TextFormatFlags.HorizontalCenter;
            else if (align == ContentAlignment.MiddleRight || align == ContentAlignment.TopRight ||
                     align == ContentAlignment.BottomRight)
                flags |= TextFormatFlags.Right;
            TextRenderer.DrawText(g, text, f, r, color, flags);
        }

        public static void DrawLines(Graphics g, IList<string> lines, Font f, Color color, int x, int y, int lineHeight)
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var r = new Rectangle(x, y + i * lineHeight, 10000, lineHeight);
                TextRenderer.DrawText(g, lines[i], f, r, color,
                    BaseFlags | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            }
        }

        public static List<string> WrapText(string text, Font font, int maxWidth)
        {
            var result = new List<string>();
            if (maxWidth < 8) maxWidth = 8;
            if (string.IsNullOrEmpty(text))
            {
                result.Add("");
                return result;
            }
            var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var para in paragraphs)
            {
                if (para.Length == 0)
                {
                    result.Add("");
                    continue;
                }
                var tokens = Tokenize(para);
                var line = new StringBuilder();
                foreach (var token in tokens)
                {
                    if (line.Length == 0 && token == " ")
                    {
                        line.Append(token);
                        continue;
                    }
                    var candidate = line.ToString() + token;
                    if (Measure(candidate, font).Width > maxWidth && line.Length > 0)
                    {
                        var trimmed = line.ToString().TrimEnd();
                        result.Add(trimmed);
                        line.Clear();
                        if (token == " ") continue;
                        // 单个 token 本身就超过一行：按字符硬切。
                        if (Measure(token, font).Width > maxWidth)
                        {
                            var buf = new StringBuilder();
                            foreach (var ch in SplitElements(token))
                            {
                                if (buf.Length > 0 && Measure(buf.ToString() + ch, font).Width > maxWidth)
                                {
                                    result.Add(buf.ToString());
                                    buf.Clear();
                                }
                                buf.Append(ch);
                            }
                            line.Append(buf);
                        }
                        else
                        {
                            line.Append(token);
                        }
                    }
                    else
                    {
                        line.Append(token);
                    }
                }
                var last = line.ToString().TrimEnd();
                if (last.Length > 0 || result.Count == 0) result.Add(last);
            }
            return result;
        }

        private static IEnumerable<string> SplitElements(string s)
        {
            for (var i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length)
                {
                    yield return s.Substring(i, 2);
                    i++;
                }
                else
                {
                    yield return s[i].ToString();
                }
            }
        }

        private static List<string> Tokenize(string s)
        {
            var tokens = new List<string>();
            var sb = new StringBuilder();
            foreach (var ch in SplitElements(s))
            {
                var c = ch[0];
                var isWord = char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == '/' ||
                             c == ':' || c == '?' || c == '&' || c == '=' || c == '%' || c == '#' ||
                             c == '@' || c == '+' || c == '~' || c == ',' || c == ';' || c == '\'' ||
                             c == '"' || c == '(' || c == ')' || c == '[' || c == ']';
                var cjk = c >= 0x2E80 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF ||
                          c >= 0xFF00 && c <= 0xFFEF || c >= 0x3000 && c <= 0x303F;
                if (cjk || c == ' ')
                {
                    if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); }
                    tokens.Add(ch);
                }
                else if (isWord)
                {
                    sb.Append(ch);
                }
                else
                {
                    if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); }
                    tokens.Add(ch);
                }
            }
            if (sb.Length > 0) tokens.Add(sb.ToString());
            return tokens;
        }

        public static void DrawButton(Graphics g, Rectangle r, string text, bool primary,
            bool hover, bool pressed, bool enabled)
        {
            Color fill;
            if (!enabled) fill = DisabledBg;
            else if (primary) fill = pressed ? AccentDown : (hover ? AccentHover : Accent);
            else fill = pressed ? CardDown : (hover ? CardHover : Card2);
            var border = primary ? Color.Transparent : Border;
            FillRound(g, r, fill, border, 4f);
            var color = !enabled ? Muted : (primary ? Bg : Text);
            var f = F(14f);
            DrawText(g, text, f, color, new Rectangle(r.X + S(6), r.Y, r.Width - S(12), r.Height),
                ContentAlignment.MiddleCenter);
        }

        public static void DrawCheck(Graphics g, Rectangle box, bool hovered, bool isChecked)
        {
            var radius = 3f;
            var fill = isChecked ? Accent : Card2;
            var border = isChecked ? Accent : (hovered ? Muted : Border);
            FillRound(g, box, fill, border, radius);
            if (!isChecked) return;
            var inset = Math.Max(2, box.Width / 5);
            var x = box.X + inset;
            var y = box.Y + inset;
            var w = box.Width - inset * 2;
            var h = box.Height - inset * 2;
            using (var pen = new Pen(Bg, Math.Max(1.6f, 1.8f * Scale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, new[]
                {
                    new PointF(x, y + h * 0.55f),
                    new PointF(x + w * 0.38f, y + h * 0.92f),
                    new PointF(x + w, y + h * 0.12f)
                });
            }
        }

        public static void DrawScrollBar(Graphics g, Rectangle viewport, int contentHeight, int offset,
            int barWidth, bool hovered, bool dragging, bool rightSide = true)
        {
            var max = Math.Max(0, contentHeight - viewport.Height);
            if (max <= 0 || contentHeight <= 0) return;
            var trackH = Math.Max(1, viewport.Height - S(4));
            var trackY = viewport.Y + S(2);
            var trackX = rightSide ? viewport.Right - barWidth : viewport.X;
            var trackW = Math.Max(S(2), barWidth - S(4));
            var trackLeft = trackX + (barWidth - trackW) / 2;
            using (var trackBrush = new SolidBrush(Color.FromArgb(150, ScrollTrack)))
            {
                using (var trackPath = RoundRect(new RectangleF(trackLeft, trackY, trackW, trackH), trackW / 2f))
                    g.FillPath(trackBrush, trackPath);
            }
            var thumbH = Math.Max(S(28), (int)((long)trackH * trackH / Math.Max(1, contentHeight)));
            thumbH = Math.Min(thumbH, trackH);
            var thumbY = trackY + (int)((long)Math.Max(0, offset) * (trackH - thumbH) / Math.Max(1, max));
            var thumbW = Math.Max(S(4), barWidth - S(4));
            var thumbX = trackX + (barWidth - thumbW) / 2;
            var color = (hovered || dragging) ? Accent : ScrollThumb;
            using (var brush = new SolidBrush(Color.FromArgb(dragging ? 235 : 190, color)))
            {
                using (var path = RoundRect(new RectangleF(thumbX, thumbY, thumbW, thumbH), thumbW / 2f))
                    g.FillPath(brush, path);
            }
        }
    }
}
