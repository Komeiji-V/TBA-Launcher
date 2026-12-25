using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>公告列表/正文窗口；正文按 Markdown 格式化，不加载任何 HTML。</summary>
    internal sealed class NewsForm : NewsDialogForm
    {
        private readonly ListBox _list;
        private readonly RichTextBox _body;
        private readonly Label _title;
        private readonly Label _meta;
        private readonly Func<NewsItem, Task<string>> _loadBody;
        private readonly IList<NewsItem> _items;

        public NewsForm(IList<NewsItem> items, Func<NewsItem, Task<string>> loadBody)
        {
            _items = items ?? new List<NewsItem>();
            _loadBody = loadBody;
            Text = "公告";
            ClientSize = new Size(880, 580);
            Font = Theme.F(15f);

            var eyebrow = NewsDialogUi.Eyebrow("TBA · 公告中心", 26, 15);
            Controls.Add(eyebrow);
            EnableDrag(eyebrow);

            var heading = NewsDialogUi.TextLabel("公告中心", 26, 36, 600, 40, Theme.Text, 24f, FontStyle.Bold);
            Controls.Add(heading);
            EnableDrag(heading);

            var sub = NewsDialogUi.TextLabel("点击左侧条目阅读正文", 26, 81, 600, 24, Theme.Muted, 12f);
            Controls.Add(sub);
            EnableDrag(sub);

            var listCard = new NewsCardPanel
            {
                Left = 24, Top = 110, Width = 288, Height = 446
            };
            _list = new ListBox
            {
                Left = 10, Top = 10, Width = 268, Height = 426,
                BackColor = Theme.Card2, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 72, IntegralHeight = false
            };
            _list.DrawItem += DrawNewsItem;
            _list.SelectedIndexChanged += async (s, e) => await ShowSelectedAsync();
            listCard.Controls.Add(_list);
            Controls.Add(listCard);

            var bodyCard = new NewsCardPanel
            {
                Left = 328, Top = 110, Width = 528, Height = 446
            };
            _title = NewsDialogUi.TextLabel("", 22, 16, 484, 44, Theme.Accent, 23f, FontStyle.Bold);
            bodyCard.Controls.Add(_title);
            _meta = NewsDialogUi.TextLabel("", 22, 62, 484, 24, Theme.Muted, 12f);
            _meta.AutoEllipsis = false;
            bodyCard.Controls.Add(_meta);
            _body = new RichTextBox
            {
                Left = 22, Top = 94, Width = 484, Height = 336,
                ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card2,
                ForeColor = Theme.Text, Font = Theme.F(16f), ScrollBars = RichTextBoxScrollBars.Vertical,
                WordWrap = true, DetectUrls = false
            };
            bodyCard.Controls.Add(_body);
            Controls.Add(bodyCard);

            foreach (var item in _items) _list.Items.Add(item);
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            else _body.Text = "暂无公告。";

            EnableDrag(this);
        }

        private void DrawNewsItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count) return;
            var item = _list.Items[e.Index] as NewsItem;
            if (item == null) return;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Card2)) g.FillRectangle(b, e.Bounds);
            var selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            if (selected)
                Theme.FillRound(g, new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 4, e.Bounds.Width - 8, e.Bounds.Height - 8),
                    Theme.CardHover, Theme.Border, 7f);

            var title = (item.Pinned ? "置顶 · " : "") + item.Title;
            var titleRect = new Rectangle(e.Bounds.X + 14, e.Bounds.Y + 11, e.Bounds.Width - 28, 27);
            TextRenderer.DrawText(g, title, Theme.F(15f, item.Pinned ? FontStyle.Bold : FontStyle.Regular),
                titleRect, selected ? Theme.Accent : Theme.Text,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            var dateRect = new Rectangle(e.Bounds.X + 14, e.Bounds.Y + 40, e.Bounds.Width - 28, 21);
            TextRenderer.DrawText(g, NewsTime.Format(item.PublishedAt), Theme.F(11.5f), dateRect, Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private async Task ShowSelectedAsync()
        {
            var item = _list.SelectedItem as NewsItem;
            if (item == null) return;
            _title.Text = item.Title;
            _meta.Text = NewsTime.Format(item.PublishedAt) + (item.Pinned ? "  ·  置顶" : "");
            var body = item.Body;
            if (string.IsNullOrEmpty(body))
            {
                _body.Text = "正在加载正文…";
                try { if (_loadBody != null) body = await _loadBody(item); }
                catch { body = null; }
                if (IsDisposed || Disposing || _list.SelectedItem != item) return;
            }
            if (IsDisposed || Disposing) return;
            var shown = string.IsNullOrEmpty(body) ? (string.IsNullOrEmpty(item.Summary) ? "正文加载失败，请稍后重试。" : item.Summary) : body;
            MarkdownView.Render(_body, shown);
            _body.SelectionStart = 0;
            _body.ScrollToCaret();
        }
    }
}
