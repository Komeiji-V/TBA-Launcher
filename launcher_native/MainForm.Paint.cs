using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace TbaLauncher
{
    internal sealed partial class MainForm
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            PaintHeader(g);
            PaintCardBackground(g, _leftCard);
            PaintCardBackground(g, _rightCard);
            PaintLeft(g);
            PaintRight(g);
            PaintFooter(g);

            if (_versionOpen) PaintVersionOverlay(g);
            if (_inviteModalOpen) PaintInviteModal(g);
            if (_confirmOpen) PaintConfirm(g);
        }

        private static Bitmap EnsureBuffer(ref Bitmap buffer, Size size)
        {
            if (size.Width < 1) size.Width = 1;
            if (size.Height < 1) size.Height = 1;
            if (buffer == null || buffer.Width != size.Width || buffer.Height != size.Height)
            {
                if (buffer != null) buffer.Dispose();
                buffer = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                buffer.SetResolution(96f, 96f);
            }
            return buffer;
        }

        private void PaintCardBackground(Graphics g, Rectangle card)
        {
            Theme.FillRound(g, card, Theme.Card, Theme.Border, CardRadius);
        }

        private void PaintHeader(Graphics g)
        {
            var titleFont = Theme.F(26f);
            var subFont = Theme.F(12f);
            Theme.DrawText(g, "TBA 启动器", titleFont, Theme.Text,
                new Rectangle(_headerRect.X, _headerRect.Y + Theme.S(3), _headerRect.Width, Theme.S(36)),
                ContentAlignment.MiddleLeft, false);
            Theme.DrawText(g, "东方武斗祭 Plus 重制 · 启动游戏", subFont, Theme.Muted,
                new Rectangle(_headerRect.X, _headerRect.Y + Theme.S(3) + Theme.S(34), _headerRect.Width, Theme.S(18)),
                ContentAlignment.MiddleLeft, false);

            string text;
            Color color;
            if (_conn == ConnState.Checking) { text = "● 连接中…"; color = Theme.Accent; }
            else if (_conn == ConnState.Online) { text = "● 已连接"; color = Theme.Ok; }
            else { text = "● 未连接"; color = Theme.Muted; }
            Theme.DrawText(g, text, subFont, color, _connRect, ContentAlignment.MiddleRight, false);
        }

        private void PaintFooter(Graphics g)
        {
            Theme.DrawButton(g, _openBtn, "打开游戏目录", false,
                _hoverId == "openDir", _pressedId == "openDir", true);
            Theme.DrawButton(g, _versionsBtn, "版本管理", false,
                _hoverId == "versions", _pressedId == "versions", !_busy);
            Theme.DrawButton(g, _exitBtn, "退出", false,
                _hoverId == "exit", _pressedId == "exit", true);
            var versionRect = new Rectangle(_exitBtn.X - Theme.S(14) - Theme.S(210), _footerRect.Y,
                Theme.S(210), _footerRect.Height);
            Theme.DrawText(g, "TBA 启动器 " + LauncherVersion, Theme.F(12f), Theme.Muted,
                versionRect, ContentAlignment.MiddleRight, false);
        }

        // ------------------------------------------------------------ 左栏

        private void PaintLeft(Graphics g)
        {
            var vp = _leftViewport;
            if (vp.Width <= 0 || vp.Height <= 0) return;
            var contentH = Math.Max(vp.Height, _leftContentHeight);
            using (var buffer = new Bitmap(vp.Width, contentH, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                buffer.SetResolution(96f, 96f);
                using (var bg = Graphics.FromImage(buffer))
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.Clear(Theme.Card);
                    // 关键：TextRenderer 不吃 Graphics 的平移变换，所以整块内容
                    // 按内容坐标画进位图，再按滚动偏移裁切贴到窗口上。
                    PaintLeftContent(bg);
                }
                var offset = Math.Max(0, Math.Min(_leftScroll.Offset, Math.Max(0, contentH - vp.Height)));
                var oldMode = g.CompositingMode;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(buffer, new Rectangle(vp.X, vp.Y, vp.Width, vp.Height),
                    0, offset, vp.Width, vp.Height, GraphicsUnit.Pixel);
                g.CompositingMode = oldMode;
            }
            DrawScrollBarFor(g, _leftScroll);

            Theme.DrawButton(g, _saveRect, "保存设置", false,
                _hoverId == "save", _pressedId == "save", !_busy);
            // 卡片边框最后画，保证滚动内容不会盖住边框。
            using (var pen = new Pen(Theme.Border, Math.Max(1f, _scale)))
            {
                var r = new RectangleF(_leftCard.X + pen.Width / 2f, _leftCard.Y + pen.Width / 2f,
                    _leftCard.Width - pen.Width, _leftCard.Height - pen.Width);
                using (var path = Theme.RoundRect(r, CardRadius * _scale)) g.DrawPath(pen, path);
            }
        }

        private void PaintLeftContent(Graphics g)
        {
            var f18 = Theme.F(18f);
            var f12 = Theme.F(12f);
            var f14 = Theme.F(14f);
            Theme.DrawText(g, "连接服务器", f18, Theme.Accent, _cSection, ContentAlignment.MiddleLeft, false);
            Theme.DrawText(g, "服务器地址", f12, Theme.Muted, _cCaption, ContentAlignment.MiddleLeft, false);

            if (!_versionOpen && !_confirmOpen && !_inviteModalOpen && _cServerBox.Height > 0)
                PaintInput(g, _cServerBox, IsInputFocused(_serverBox));
            DrawWrapped(g, "填服主给你的地址，例如 https://tba.example.com:8891", f12, Theme.Muted,
                _cServerHint, _serverHintH);

            PaintCheck(g, _cCheck, _strict, _hoverId == "checkSafe");
            DrawWrapped(g, _certText, f12, _certColor, _cCert, _certH);
            DrawWrapped(g, _inviteTopText, f12, _inviteTopColor, _cInviteTop, _inviteTopH);

            Theme.DrawText(g, _advancedOpen ? "高级设置 ▾" : "高级设置 ▸", f14,
                _hoverId == "advanced" ? Theme.Accent : Theme.Muted, _cAdvLink, ContentAlignment.MiddleLeft, false);

            if (_advancedOpen)
            {
                Theme.DrawText(g, "TBA-hub 地址（跨服邀请用）", f12, Theme.Muted, _cAdvCaption, ContentAlignment.MiddleLeft, false);
                if (!_versionOpen && !_confirmOpen && !_inviteModalOpen && _cCentralBox.Height > 0)
                    PaintInput(g, _cCentralBox, IsInputFocused(_centralBox));
                DrawWrapped(g, "留空时默认使用官方 hub；私服邀请请填对应 TBA-hub 地址。", f12, Theme.Muted,
                    _cAdvHint, _advHintH);
                Theme.DrawText(g, "下载 User-Agent", f12, Theme.Muted, _cUaCaption, ContentAlignment.MiddleLeft, false);
                if (!_versionOpen && !_confirmOpen && !_inviteModalOpen && _cUaBox.Height > 0)
                    PaintInput(g, _cUaBox, IsInputFocused(_uaBox));
                DrawWrapped(g, "留空表示不发送 User-Agent；默认 pan.baidu.com。", f12, Theme.Muted,
                    _cUaHint, _uaHintH);
                Theme.DrawButton(g, _cReg, "注册 tba:// 邀请链接", false,
                    _hoverId == "register", _pressedId == "register", !_busy);
                Theme.DrawButton(g, _cUnreg, "删除注册", false,
                    _hoverId == "unregister", _pressedId == "unregister", !_busy && _inviteRegistered);
                DrawWrapped(g, _inviteStatusText, f12, _inviteStatusColor, _cInviteStatus, _inviteStatusH);
                DrawWrapped(g, "注册后把 tba://join?room=... 粘贴到 Chrome/Edge 地址栏打开；QQ/微信内置浏览器可能不识别 tba://。仅写入 HKCU，不需要管理员。",
                    f12, Theme.Muted, _cAdvHint2, _advHint2H);
            }
        }

        private static bool IsInputFocused(TextBox box)
        {
            return box != null && box.Visible && box.Focused;
        }

        private void PaintInput(Graphics g, Rectangle contentRect, bool focused)
        {
            var border = focused ? Theme.Accent : Theme.Border;
            Theme.FillRound(g, contentRect, Theme.Card2, border, 5f);
        }

        private void PaintCheck(Graphics g, Rectangle contentRect, bool isChecked, bool hovered)
        {
            var r = contentRect;
            var boxH = Theme.S(17);
            var box = new Rectangle(r.X, r.Y + (r.Height - boxH) / 2, boxH, boxH);
            Theme.DrawCheck(g, box, hovered, isChecked);
            var textRect = new Rectangle(box.Right + Theme.S(8), r.Y, Math.Max(10, r.Width - box.Width - Theme.S(8)), r.Height);
            Theme.DrawText(g, "只允许官方认证版本（更安全）", Theme.F(14f), Theme.Text, textRect,
                ContentAlignment.MiddleLeft, false);
        }

        private static void DrawWrapped(Graphics g, string text, Font font, Color color, Rectangle r, int height)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 0 || height <= 0) return;
            var lines = Theme.WrapText(text, font, r.Width);
            var lineH = Math.Max(1, Theme.LineHeight(font));
            for (var i = 0; i < lines.Count; i++)
            {
                if (i * lineH >= height) break;
                var lr = new Rectangle(r.X, r.Y + i * lineH, r.Width, Math.Min(lineH, height - i * lineH));
                Theme.DrawText(g, lines[i], font, color, lr, ContentAlignment.MiddleLeft, false);
            }
        }

        // ------------------------------------------------------------ 右栏

        private void PaintRight(Graphics g)
        {
            var x = _rightInner.X;
            Theme.DrawText(g, "游戏状态", Theme.F(18f), Theme.Accent, _rSection, ContentAlignment.MiddleLeft, false);

            var rowH = _rGrid.Height / 4;
            var keyFont = Theme.F(12f);
            var valueFont = Theme.F(14f);
            var keys = new[] { "当前版本", "版本", "服务器", "安全检查" };
            for (var i = 0; i < 4; i++)
            {
                var row = new Rectangle(_rGrid.X, _rGrid.Y + i * rowH, _rGrid.Width, rowH);
                Theme.DrawText(g, keys[i], keyFont, Theme.Muted,
                    new Rectangle(row.X, row.Y, Theme.S(70), row.Height), ContentAlignment.MiddleLeft, false);
                string value;
                Color color = Theme.Text;
                if (i == 0)
                {
                    value = _activeBuild == "" ? "未知" : _activeBuild;
                }
                else if (i == 1)
                {
                    value = _serverBuild == "" ? "—" : _serverBuild + (_hasUpdate ? "    有更新" : "");
                    color = _hasUpdate ? Theme.Accent : Theme.Text;
                }
                else if (i == 2)
                {
                    value = _serverBuild == "" ? "—" : (_signed ? "官方认证" : "自建服务器");
                    if (_serverBuild != "") color = _signed ? Theme.Ok : Theme.Accent;
                }
                else
                {
                    value = _serverBuild == "" ? "—" : (_signed ? "已通过" : "未验证");
                    if (_serverBuild != "") color = _signed ? Theme.Ok : Theme.Accent;
                }
                Theme.DrawText(g, value, valueFont, color,
                    new Rectangle(row.X + Theme.S(80), row.Y, Math.Max(10, row.Width - Theme.S(80)), row.Height),
                    ContentAlignment.MiddleLeft, true);
            }

            if (_progressVisible)
            {
                var bar = _progressRect;
                Theme.FillRound(g, bar, Theme.Card2, Theme.Border, 4f);
                var fillW = (int)(bar.Width * Math.Max(0, Math.Min(100, _progressValue)) / 100.0);
                if (fillW > 1)
                    Theme.FillRound(g, new Rectangle(bar.X, bar.Y, fillW, bar.Height), Theme.Accent, Color.Transparent, 4f);
                Theme.DrawText(g, _progressText, Theme.F(12f), Theme.Muted, _progressLabelRect,
                    ContentAlignment.MiddleLeft, true);
            }

            Theme.DrawButton(g, _checkBtn, _hasUpdate ? "下载更新" : "检查更新", _hasUpdate,
                _hoverId == "check", _pressedId == "check", !_busy);
            var playEnabled = !_busy && File.Exists(EngineExePath) && File.Exists(EnginePckPath);
            Theme.DrawButton(g, _playBtn, "开始游戏", true,
                _hoverId == "play", _pressedId == "play", playEnabled);

            DrawWrapped(g, "开始游戏直接启动 engine/ 当前版本；有新版本时只下载游戏数据 pck。",
                Theme.F(12f), Theme.Muted, _rHint, _rHint.Height);
            DrawWrapped(g, _statusText, Theme.F(12f), _statusColor, _rStatus, _rStatus.Height);

            Theme.DrawText(g, "日志", Theme.F(12f), Theme.Muted, _rLogCaption, ContentAlignment.MiddleLeft, false);
            PaintLog(g);
        }

        private void PaintLog(Graphics g)
        {
            var vp = _logViewport;
            if (vp.Width <= 0 || vp.Height <= 0) return;
            var buffer = EnsureBuffer(ref _logBuffer, vp.Size);
            using (var bg = Graphics.FromImage(buffer))
            {
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                bg.Clear(Theme.Card);
                var panel = new Rectangle(0, 0, vp.Width, vp.Height);
                Theme.FillRound(bg, panel, Theme.Card2, Theme.Border, CardRadius);
                var tx = Theme.S(8);
                var ty = Theme.S(6) - _logScroll.Offset;
                var mono = Theme.Mono(12.5f);
                for (var i = 0; i < _logLines.Count; i++)
                {
                    var line = _logLines[i];
                    var y = ty + i * _logLineHeight;
                    if (y + _logLineHeight < 0) continue;
                    if (y > vp.Height) break;
                    if (y < Theme.S(2)) continue;
                    var lr = new Rectangle(tx, y, Math.Max(10, vp.Width - tx - Theme.S(10)), _logLineHeight);
                    Theme.DrawText(bg, line.Text, mono, line.Color, lr, ContentAlignment.MiddleLeft, true);
                }
                // 首行被卷出上边界时不绘制半截文字，留一点内边距更干净。
            }
            BlitBuffer(g, buffer, vp.Location);
            DrawScrollBarFor(g, _logScroll);
        }

        private static void BlitBuffer(Graphics g, Bitmap buffer, Point location)
        {
            var old = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(buffer, location);
            g.CompositingMode = old;
        }

        private void DrawScrollBarFor(Graphics g, ScrollArea area)
        {
            if (area == null || !area.Needed) return;
            Theme.DrawScrollBar(g, area.Viewport, area.ContentHeight, area.Offset, area.BarWidth,
                area.HoverThumb || _hoverId == "barThumb", area.Dragging);
        }

        // ------------------------------------------------------------ 版本管理覆盖层

        private void PaintVersionOverlay(Graphics g)
        {
            using (var dim = new SolidBrush(Color.FromArgb(166, 0, 0, 0)))
                g.FillRectangle(dim, ClientRectangle);

            Theme.FillRound(g, _versionCard, Theme.Card, Theme.Border, CardRadius);
            Theme.DrawText(g, "版本管理", Theme.F(18f), Theme.Accent,
                new Rectangle(_versionInner.X, _versionInner.Y, Math.Max(10, _versionInner.Width - Theme.S(86)), Theme.S(36)),
                ContentAlignment.MiddleLeft, false);
            Theme.DrawButton(g, _versionRefresh, "刷新", false,
                _hoverId == "versionRefresh", _pressedId == "versionRefresh", !_busy);

            var hint1H = Theme.LineHeight(Theme.F(12f));
            var hintY = _versionInner.Y + Theme.S(44);
            Theme.DrawText(g, "版本目录：" + VersionsDir, Theme.F(12f), Theme.Muted,
                new Rectangle(_versionInner.X, hintY, _versionInner.Width, hint1H), ContentAlignment.MiddleLeft, true);
            var line2 = Theme.WrapText("版本列表只读取 versions/；选择“使用”会复制到 engine/ 并立即显示为当前版本。",
                Theme.F(12f), _versionInner.Width);
            Theme.DrawLines(g, line2, Theme.F(12f), Theme.Muted, _versionInner.X, hintY + hint1H + Theme.S(4), hint1H);

            PaintVersionList(g);

            Theme.DrawButton(g, _versionClose, "关闭", false,
                _hoverId == "versionClose", _pressedId == "versionClose", true);
        }

        private void PaintVersionList(Graphics g)
        {
            var vp = _versionListArea;
            if (vp.Width <= 0 || vp.Height <= 0) return;
            var buffer = EnsureBuffer(ref _versionBuffer, vp.Size);
            using (var bg = Graphics.FromImage(buffer))
            {
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                bg.Clear(Theme.Card);
                var rowH = Theme.S(54);
                var f14 = Theme.F(14f);
                var f12 = Theme.F(12f);
                if (_versions.Count == 0)
                {
                    var msg = Theme.WrapText("versions/ 里没有 pck。点“检查更新”下载的版本会出现在这里，然后复制到 engine/ 作为当前版本。",
                        Theme.F(13f), vp.Width - Theme.S(12));
                    DrawWrapped(bg, string.Join("\n", msg), Theme.F(13f), Theme.Muted,
                        new Rectangle(Theme.S(4), Theme.S(6), vp.Width - Theme.S(16), msg.Count * Theme.LineHeight(Theme.F(13f))),
                        msg.Count * Theme.LineHeight(Theme.F(13f)));
                }
                else
                {
                    for (var i = 0; i < _versions.Count; i++)
                    {
                        var entry = _versions[i];
                        var y = i * rowH - _versionScroll.Offset;
                        if (y + rowH < 0) continue;
                        if (y > vp.Height) break;
                        var row = new Rectangle(0, y, vp.Width - Theme.S(12), rowH);
                        var hoverRow = _hoverId == "use|" + entry.Build || _hoverId == "del|" + entry.Build;
                        if (hoverRow)
                            Theme.FillRound(bg, row, Theme.CardHover, Color.Transparent, 4f);
                        var textX = row.X + Theme.S(4);
                        Theme.DrawText(bg, entry.Build, f14, Theme.Text,
                            new Rectangle(textX, row.Y + Theme.S(6), Math.Max(10, row.Width - Theme.S(176)), Theme.S(24)),
                            ContentAlignment.MiddleLeft, true);
                        var detail = "versions/　" + FormatSize(entry.Size) + "　" + entry.Modified.ToString("yyyy-MM-dd HH:mm") +
                                     (entry.IsCurrent ? "　当前版本" : "");
                        Theme.DrawText(bg, detail, f12, entry.IsCurrent ? Theme.Ok : Theme.Muted,
                            new Rectangle(textX, row.Y + Theme.S(28), Math.Max(10, row.Width - Theme.S(176)), Theme.S(20)),
                            ContentAlignment.MiddleLeft, true);

                        var use = new Rectangle(row.Right - Theme.S(152), row.Y + Theme.S(9), Theme.S(72), Theme.S(36));
                        var del = new Rectangle(row.Right - Theme.S(72), row.Y + Theme.S(9), Theme.S(72), Theme.S(36));
                        Theme.DrawButton(bg, use, "使用", false,
                            _hoverId == "use|" + entry.Build, _pressedId == "use|" + entry.Build, !entry.IsCurrent && !_busy);
                        Theme.DrawButton(bg, del, "删除", false,
                            _hoverId == "del|" + entry.Build, _pressedId == "del|" + entry.Build, !entry.IsCurrent && !_busy);
                    }
                }
            }
            BlitBuffer(g, buffer, vp.Location);
            DrawScrollBarFor(g, _versionScroll);
        }
        // ------------------------------------------------------------ 确认与邀请弹窗

        private void PaintConfirm(Graphics g)
        {
            using (var dim = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                g.FillRectangle(dim, ClientRectangle);
            Theme.FillRound(g, _confirmCard, Theme.Card, Theme.Border, CardRadius);
            var inner = new Rectangle(_confirmCard.X + Theme.S(16), _confirmCard.Y + Theme.S(14),
                _confirmCard.Width - Theme.S(32), _confirmCard.Height - Theme.S(28));
            var titleH = Theme.LineHeight(Theme.F(18f)) + Theme.S(6);
            Theme.DrawText(g, _confirmTitle, Theme.F(18f), Theme.Text,
                new Rectangle(inner.X, inner.Y, inner.Width, titleH), ContentAlignment.MiddleLeft, false);
            var bodyTop = inner.Y + titleH + Theme.S(10);
            var bodyH = Math.Max(0, _confirmOk.Y - Theme.S(10) - bodyTop);
            DrawWrapped(g, _confirmText, Theme.F(13f), Theme.Text,
                new Rectangle(inner.X, bodyTop, inner.Width, bodyH), bodyH);
            Theme.DrawButton(g, _confirmCancel, "取消", false,
                _hoverId == "confirmCancel", _pressedId == "confirmCancel", true);
            Theme.DrawButton(g, _confirmOk, _confirmOkLabel, true,
                _hoverId == "confirmOk", _pressedId == "confirmOk", true);
        }

        private void PaintInviteModal(Graphics g)
        {
            using (var dim = new SolidBrush(Color.FromArgb(166, 0, 0, 0)))
                g.FillRectangle(dim, ClientRectangle);
            Theme.FillRound(g, _inviteCard, Theme.Card, Theme.Border, CardRadius);
            var inner = new Rectangle(_inviteCard.X + Theme.S(16), _inviteCard.Y + Theme.S(14),
                _inviteCard.Width - Theme.S(32), _inviteCard.Height - Theme.S(28));
            var titleH = Theme.LineHeight(Theme.F(18f)) + Theme.S(6);
            Theme.DrawText(g, "游戏正在运行", Theme.F(18f), Theme.Text,
                new Rectangle(inner.X, inner.Y, inner.Width, titleH), ContentAlignment.MiddleLeft, false);
            var bodyTop = inner.Y + titleH + Theme.S(10);
            var bodyH = Math.Max(0, _inviteOk.Y - Theme.S(10) - bodyTop);
            DrawWrapped(g, "加入邀请需要先关闭当前游戏并重新启动。\n当前对局不会保留，是否继续？",
                Theme.F(13f), Theme.Text,
                new Rectangle(inner.X, bodyTop, inner.Width, bodyH), bodyH);
            Theme.DrawButton(g, _inviteCancel, "取消", false,
                _hoverId == "inviteCancel", _pressedId == "inviteCancel", true);
            Theme.DrawButton(g, _inviteOk, "关闭并加入", true,
                _hoverId == "inviteOk", _pressedId == "inviteOk", true);
        }
    }
}
