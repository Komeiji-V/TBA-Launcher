using System;
using System.Drawing;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>新公告弹窗：直接显示公告完整正文（Markdown 格式化），超长时使用滚动条。</summary>
    internal sealed class NewsPopupForm : NewsDialogForm
    {
        private bool _viewAll;

        public NewsPopupForm(NewsItem item, int newCount)
        {
            Text = "新公告";
            ClientSize = new Size(720, 580);
            Font = Theme.F(15f);

            var eyebrow = NewsDialogUi.Eyebrow("TBA · 公告", 26, 15);
            Controls.Add(eyebrow);
            EnableDrag(eyebrow);

            var title = NewsDialogUi.TextLabel(item == null ? "" : item.Title, 26, 40, 596, 42,
                Theme.Text, 24f, FontStyle.Bold);
            title.AutoEllipsis = false;
            Controls.Add(title);
            EnableDrag(title);

            var meta = NewsDialogUi.TextLabel(
                item == null ? "" : (NewsTime.Format(item.PublishedAt) + (item.Pinned ? "  ·  置顶" : "")),
                26, 87, 596, 24, Theme.Muted, 12f);
            Controls.Add(meta);
            EnableDrag(meta);

            if (newCount > 1)
            {
                var more = NewsDialogUi.TextLabel("还有 " + (newCount - 1) + " 条新公告", 480, 15, 176, 24,
                    Theme.Accent, 12f);
                more.TextAlign = ContentAlignment.MiddleRight;
                Controls.Add(more);
                EnableDrag(more);
            }

            var card = new NewsCardPanel
            {
                Left = 24, Top = 120, Width = 672, Height = 362
            };
            var body = new RichTextBox
            {
                Left = 18, Top = 14, Width = 636, Height = 334,
                ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card2,
                ForeColor = Theme.Text, Font = Theme.F(16f), ScrollBars = RichTextBoxScrollBars.Vertical,
                WordWrap = true, DetectUrls = false, TabStop = false
            };
            var markdown = item == null ? "" : (string.IsNullOrEmpty(item.Body) ? item.Summary : item.Body);
            MarkdownView.Render(body, string.IsNullOrEmpty(markdown) ? "（无正文）" : markdown);
            card.Controls.Add(body);
            Controls.Add(card);

            var hint = NewsDialogUi.TextLabel("ESC 关闭", 26, 519, 200, 22, Theme.Muted, 11f);
            Controls.Add(hint);

            var all = new NewsButton("查看全部", false) { Left = 464, Top = 510, Width = 104, Height = 38 };
            all.Click += (s, e) => { _viewAll = true; Close(); };
            Controls.Add(all);

            var know = new NewsButton("知道了", true) { Left = 578, Top = 510, Width = 112, Height = 38 };
            know.Click += (s, e) => Close();
            Controls.Add(know);
            AcceptButton = know;
            CancelButton = know;

            EnableDrag(this);
            EnableDrag(card);
        }

        public bool ViewAll { get { return _viewAll; } }
    }
}
