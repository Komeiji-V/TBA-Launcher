using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>
    /// 轻量 Markdown 渲染器：只把文本格式化到 RichTextBox，不解析 HTML、不加载远程图片、
    /// 不执行公告里的脚本或链接。
    /// </summary>
    internal static class MarkdownView
    {
        private static readonly Color CodeBack = Theme.Card;

        public static void Render(RichTextBox box, string markdown)
        {
            if (box == null) return;
            box.SuspendLayout();
            try
            {
                box.Clear();
                box.DetectUrls = false;
                var text = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                var lines = text.Split('\n');
                var inFence = false;
                var baseFont = Theme.F(16f);
                var baseColor = Theme.Text;
                var mono = Theme.Mono(14f);
                foreach (var raw in lines)
                {
                    var line = raw.TrimEnd();
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("```", StringComparison.Ordinal))
                    {
                        inFence = !inFence;
                        continue;
                    }
                    if (inFence)
                    {
                        AppendRun(box, raw + "\n", mono, Theme.Text, CodeBack);
                        continue;
                    }
                    if (trimmed.Length == 0)
                    {
                        AppendRun(box, "\n", baseFont, baseColor);
                        continue;
                    }
                    if (IsRule(trimmed))
                    {
                        AppendRun(box, "────────────────\n", baseFont, Theme.Muted);
                        continue;
                    }
                    var level = HeadingLevel(trimmed);
                    if (level > 0)
                    {
                        var heading = trimmed.Substring(level).Trim();
                        while (heading.EndsWith("#", StringComparison.Ordinal)) heading = heading.Substring(0, heading.Length - 1).TrimEnd();
                        var size = level == 1 ? 26f : level == 2 ? 21f : 17f;
                        var font = Theme.F(size);
                        RenderInline(box, heading, font, level <= 2 ? Theme.Accent : Theme.Text, true, false, false);
                        AppendRun(box, "\n", baseFont, baseColor);
                        continue;
                    }
                    if (trimmed.StartsWith(">", StringComparison.Ordinal))
                    {
                        var quote = trimmed.Substring(1).TrimStart();
                        AppendRun(box, "▎ ", baseFont, Theme.Muted);
                        RenderInline(box, quote, Theme.F(15f), Theme.Muted, false, true, false);
                        AppendRun(box, "\n", baseFont, baseColor);
                        continue;
                    }
                    if (trimmed.StartsWith("|", StringComparison.Ordinal) && trimmed.EndsWith("|", StringComparison.Ordinal))
                    {
                        AppendRun(box, line + "\n", mono, Theme.Text);
                        continue;
                    }
                    var indent = line.Length - trimmed.Length;
                    var listPrefix = ListPrefix(trimmed);
                    if (listPrefix != null)
                    {
                        var marker = new string(' ', Math.Min(indent, 16)) + listPrefix.Item1;
                        AppendRun(box, marker, baseFont, Theme.Accent);
                        RenderInline(box, listPrefix.Item2, baseFont, baseColor, false, false, false);
                        AppendRun(box, "\n", baseFont, baseColor);
                        continue;
                    }
                    RenderInline(box, line, baseFont, baseColor, false, false, false);
                    AppendRun(box, "\n", baseFont, baseColor);
                }
            }
            finally
            {
                box.SelectionStart = 0;
                box.SelectionLength = 0;
                box.ScrollToCaret();
                box.ResumeLayout();
            }
        }

        private static bool IsRule(string s)
        {
            if (s.Length < 3) return false;
            var ch = s[0];
            if (ch != '-' && ch != '*' && ch != '_') return false;
            var count = 0;
            foreach (var c in s)
            {
                if (c == ch) count++;
                else if (c != ' ') return false;
            }
            return count >= 3;
        }

        private static int HeadingLevel(string s)
        {
            var n = 0;
            while (n < s.Length && n < 6 && s[n] == '#') n++;
            if (n == 0) return 0;
            if (n < s.Length && s[n] != ' ') return 0;
            return n;
        }

        private static Tuple<string, string> ListPrefix(string s)
        {
            if (s.Length >= 2 && (s[0] == '-' || s[0] == '*' || s[0] == '+') && s[1] == ' ')
                return Tuple.Create("• ", s.Substring(2));
            var i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            if (i > 0 && i + 1 < s.Length && (s[i] == '.' || s[i] == ')') && s[i + 1] == ' ')
                return Tuple.Create(s.Substring(0, i + 1) + " ", s.Substring(i + 2));
            return null;
        }

        private static void RenderInline(RichTextBox box, string text, Font baseFont, Color color,
            bool bold, bool italic, bool strike)
        {
            var plain = new StringBuilder();
            Action flush = () =>
            {
                if (plain.Length == 0) return;
                var style = FontStyle.Regular;
                if (bold) style |= FontStyle.Bold;
                if (italic) style |= FontStyle.Italic;
                if (strike) style |= FontStyle.Strikeout;
                var font = style == FontStyle.Regular ? baseFont : new Font(baseFont, style);
                AppendRun(box, plain.ToString(), font, color);
                plain.Length = 0;
            };

            for (var i = 0; i < text.Length; )
            {
                var c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    plain.Append(text[i + 1]);
                    i += 2;
                    continue;
                }
                if (c == '`')
                {
                    var end = text.IndexOf('`', i + 1);
                    if (end > i)
                    {
                        flush();
                        AppendRun(box, text.Substring(i + 1, end - i - 1), Theme.Mono(14f), Theme.Accent, CodeBack);
                        i = end + 1;
                        continue;
                    }
                }
                if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c)
                {
                    var marker = new string(c, 2);
                    var end = text.IndexOf(marker, i + 2, StringComparison.Ordinal);
                    if (end > i + 1)
                    {
                        flush();
                        RenderInline(box, text.Substring(i + 2, end - i - 2), baseFont, color, true, italic, strike);
                        i = end + 2;
                        continue;
                    }
                }
                if ((c == '*' || c == '_') && !char.IsWhiteSpace(i + 1 < text.Length ? text[i + 1] : ' '))
                {
                    var end = text.IndexOf(c, i + 1);
                    if (end > i + 1)
                    {
                        flush();
                        RenderInline(box, text.Substring(i + 1, end - i - 1), baseFont, color, bold, true, strike);
                        i = end + 1;
                        continue;
                    }
                }
                if (c == '~' && i + 1 < text.Length && text[i + 1] == '~')
                {
                    var end = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                    if (end > i + 1)
                    {
                        flush();
                        RenderInline(box, text.Substring(i + 2, end - i - 2), baseFont, color, bold, italic, true);
                        i = end + 2;
                        continue;
                    }
                }
                if (c == '!' && i + 2 < text.Length && text[i + 1] == '[')
                {
                    var parsed = ParseLink(text, i + 1);
                    if (parsed != null)
                    {
                        flush();
                        AppendRun(box, "[图片：" + (parsed.Item1.Length > 0 ? parsed.Item1 : "未命名") + "]", baseFont, Theme.Muted);
                        if (parsed.Item2.Length > 0) AppendRun(box, " (" + parsed.Item2 + ")", baseFont, Theme.Muted);
                        i = parsed.Item3;
                        continue;
                    }
                }
                if (c == '[')
                {
                    var parsed = ParseLink(text, i);
                    if (parsed != null)
                    {
                        flush();
                        var label = parsed.Item1.Length > 0 ? parsed.Item1 : parsed.Item2;
                        AppendRun(box, label, baseFont, Theme.Accent);
                        if (parsed.Item2.Length > 0 && parsed.Item2 != label)
                            AppendRun(box, " (" + parsed.Item2 + ")", baseFont, Theme.Muted);
                        i = parsed.Item3;
                        continue;
                    }
                }
                plain.Append(c);
                i++;
            }
            flush();
        }

        // 返回 (label, url, nextIndex)；只解析 [label](url) 的纯文本形式，不打开链接。
        private static Tuple<string, string, int> ParseLink(string text, int start)
        {
            if (start >= text.Length || text[start] != '[') return null;
            var close = text.IndexOf(']', start + 1);
            if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(') return null;
            var end = text.IndexOf(')', close + 2);
            if (end < 0) return null;
            var label = text.Substring(start + 1, close - start - 1);
            var url = text.Substring(close + 2, end - close - 2).Trim();
            return Tuple.Create(label, url, end + 1);
        }

        private static void AppendRun(RichTextBox box, string text, Font font, Color color)
        {
            AppendRun(box, text, font, color, null);
        }

        private static void AppendRun(RichTextBox box, string text, Font font, Color color, Color? back)
        {
            if (string.IsNullOrEmpty(text)) return;
            var start = box.TextLength;
            box.AppendText(text);
            box.Select(start, text.Length);
            box.SelectionFont = font;
            box.SelectionColor = color;
            box.SelectionBackColor = back ?? box.BackColor;
            box.Select(box.TextLength, 0);
        }
    }
}
