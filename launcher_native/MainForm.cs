using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TbaLauncher
{
    /// <summary>
    /// TBA 启动器主窗口：自绘 Godot 风格界面 + 全部启动器逻辑。
    /// UI 绘制、布局与命中测试在本文件；网络/安全/版本/邀请逻辑在 MainForm.Logic.cs。
    /// </summary>
    internal sealed partial class MainForm : Form
    {
        private const string LauncherVersion = "0.2.7";
        private const string DefaultServer = "https://tba-server.komeijiv.cn";
        private const string DefaultCentral = "https://tba-hub.komeijiv.cn";
        private const string GamePrefix = "TBA_demo_komeijiv_";
        private const float CardRadius = 5f;
        private const int DesignWidth = 860;
        private const int DesignHeight = 600;
        private const int DesignMinWidth = 780;
        private const int DesignMinHeight = 540;

        // ------------------------------------------------------------ 路径与状态

        private static string AppDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar); }
        }

        private static string SettingsPath { get { return Path.Combine(AppDir, "launcher.json"); } }
        private static string StatePath { get { return Path.Combine(AppDir, "state.json"); } }
        private static string CertPath { get { return Path.Combine(AppDir, "TBA_release.cer"); } }
        private static string LocalManifestPath { get { return Path.Combine(AppDir, "client_version.json"); } }
        private static string EngineDir { get { return Path.Combine(AppDir, "engine"); } }
        private static string EngineVersionPath { get { return Path.Combine(EngineDir, "version.txt"); } }
        private static string EngineInstallPath { get { return Path.Combine(EngineDir, "install.json"); } }
        private static string EngineNamePath { get { return Path.Combine(EngineDir, "engine.txt"); } }
        private static string GameLogPath { get { return Path.Combine(EngineDir, "game-start.log"); } }
        private static string VersionsDir { get { return Path.Combine(AppDir, "versions"); } }
        private static string NewsStatePath { get { return Path.Combine(AppDir, "news_state.json"); } }
        private string _engineName = "";
        private string EngineExeName { get { return GamePrefix + _engineName + ".exe"; } }
        private string EnginePckName { get { return GamePrefix + _engineName + ".pck"; } }
        private string EngineExePath { get { return Path.Combine(EngineDir, EngineExeName); } }
        private string EnginePckPath { get { return Path.Combine(EngineDir, EnginePckName); } }
        private string LauncherPath { get { return Path.Combine(AppDir, "TBA_Launcher.exe"); } }

        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        private Dictionary<string, object> _settings = new Dictionary<string, object>();
        private Dictionary<string, object> _state = new Dictionary<string, object>();
        private X509Certificate2 _cert;
        private RSA _rsa;
        private LauncherPlan _plan;
        private bool _busy;
        private bool _closing;
        private int _gamePid;
        private bool _loading;
        private bool _strict;
        private string _activeBuild = "";
        private string _serverBuild = "";
        private bool _signed;
        private bool _hasUpdate;
        private bool _inviteRegistered;
        private bool _inviteKeyPresent;
        private string _inviteRoom;
        private string _inviteServerId;
        private string _lastForwardedRaw = "";
        private DateTime _lastForwardedAt = DateTime.MinValue;
        private System.Windows.Forms.Timer _inviteTimer;
        private bool _started;

        // 下载与本地游戏程序校验
        private int _downloadRetries = 3;
        private FileDownloader _downloader;
        private string _lastDownloadError = "";
        private bool _lastPckIncremental;
        private string _exeCachePath = "";
        private long _exeCacheSize;
        private long _exeCacheMtime;
        private string _exeCacheSha = "";
        private FileMeta _signedExeMeta;
        private FileMeta _signedPckMeta;

        // 启动监控：自己启动的游戏进程、是否运行中、启动时间。
        private Process _gameProcess;
        private bool _gameRunning;
        private DateTime _gameStartedAt = DateTime.MinValue;

        // ------------------------------------------------------------ 缩放与布局

        private float _scale = 1f;
        private float _forcedScale;
        private bool _scaling;
        private TextBox _centralBox;
        private Panel _centralHost;
        private string _serverUrl = DefaultServer;

        private Rectangle _headerRect;
        private Rectangle _leftCard;
        private Rectangle _rightCard;
        private Rectangle _footerRect;
        private Rectangle _leftInner;
        private Rectangle _rightInner;
        private Rectangle _leftViewport;
        private Rectangle _saveRect;
        private Rectangle _logViewport;
        private Rectangle _logPanelRect;
        private Rectangle _openBtn;
        private Rectangle _versionsBtn;
        private Rectangle _newsBtn;
        private Rectangle _exitBtn;
        private Rectangle _checkBtn;
        private Rectangle _playBtn;
        private Rectangle _progressRect;
        private Rectangle _progressLabelRect;
        private Rectangle _rSection;
        private Rectangle _rGrid;
        private Rectangle _rHint;
        private Rectangle _rStatus;
        private Rectangle _rLogCaption;
        private Rectangle _connRect;

        // 左栏内容坐标（滚动内容，原点 = 视口左上角）
        private Rectangle _cSection;
        private Rectangle _cCaption;
        private Rectangle _cCheck;
        private Rectangle _cCert;
        private Rectangle _cInviteTop;
        private Rectangle _cAdvLink;
        private Rectangle _cAdvCaption;
        private Rectangle _cCentralBox;
        private Rectangle _cAdvHint;
        private Rectangle _cReg;
        private Rectangle _cUnreg;
        private Rectangle _cInviteStatus;
        private Rectangle _cAdvHint2;
        private int _leftContentHeight;
        private int _certH;
        private int _inviteTopH;
        private int _advHintH;
        private int _advHint2H;
        private int _inviteStatusH;

        // 覆盖层
        private bool _versionOpen;
        private bool _confirmOpen;
        private bool _inviteModalOpen;
        private string _confirmTitle = "";
        private string _confirmText = "";
        private string _confirmFullText = "";
        private string _confirmOkLabel = "确定";
        private string _confirmCancelLabel = "取消";
        private bool _confirmShowCancel = true;
        private Action _confirmAction;
        private Action _confirmCancelAction;
        private Action _confirmCloseAction;
        private Action _inviteModalAction;
        private Rectangle _versionCard;
        private Rectangle _versionInner;
        private Rectangle _versionListArea;
        private Rectangle _versionRefresh;
        private Rectangle _versionClose;
        private Rectangle _confirmCard;
        private Rectangle _confirmOk;
        private Rectangle _confirmCancel;
        private Rectangle _inviteCard;
        private Rectangle _inviteOk;
        private Rectangle _inviteCancel;
        private readonly List<VersionEntry> _versions = new List<VersionEntry>();

        // 公告
        private NewsReadStore _newsStore;
        private readonly List<NewsItem> _newsItems = new List<NewsItem>();
        private readonly List<NewsItem> _newsPending = new List<NewsItem>();
        private bool _newsBusy;
        private bool _newsPopupOpen;
        private int _newsUnreadCount;
        private System.Windows.Forms.Timer _newsTimer;

        // 滚动
        private ScrollArea _leftScroll;
        private ScrollArea _logScroll;
        private ScrollArea _versionScroll;

        // 命中与鼠标
        private sealed class HitTarget
        {
            public string Id;
            public Rectangle Rect;
            public Rectangle Clip;
            public bool UseClip;
            public bool Enabled = true;
        }

        private readonly List<HitTarget> _hits = new List<HitTarget>();
        private string _hoverId = "";
        private string _pressedId = "";
        private Point _mouse;
        private bool _mouseInside;

        // 日志
        private readonly List<LogEntry> _logs = new List<LogEntry>();
        private readonly List<LogLine> _logLines = new List<LogLine>();
        private int _logWrapWidth = -1;
        private int _logLineHeight;

        private sealed class LogLine
        {
            public string Text;
            public Color Color;
        }

        // 状态文案
        private enum ConnState { Offline, Checking, Online }
        private ConnState _conn = ConnState.Offline;
        private string _statusText = "就绪。";
        private Color _statusColor = Theme.Muted;
        private bool _progressVisible;
        private int _progressValue;
        private string _progressText = "";
        private bool _advancedOpen;
        private string _certText = "";
        private Color _certColor = Theme.Muted;
        private string _inviteTopText = "邀请链接：未检查；在“高级设置”里注册 tba://。";
        private Color _inviteTopColor = Theme.Muted;
        private string _inviteStatusText = "tba:// 未检查";
        private Color _inviteStatusColor = Theme.Muted;

        // 缓冲
        private Bitmap _logBuffer;
        private Bitmap _versionBuffer;

        private sealed class ScrollArea
        {
            public Rectangle Viewport;
            public int Offset;
            public int ContentHeight;
            public bool Dragging;
            public bool HoverThumb;
            public int BarWidth;
            public int DragStartY;
            public int DragStartOffset;

            public int MaxOffset { get { return Math.Max(0, ContentHeight - Viewport.Height); } }
            public bool Needed { get { return MaxOffset > 0; } }

            public Rectangle BarRect
            {
                get
                {
                    return new Rectangle(Viewport.Right - BarWidth - 1, Viewport.Y,
                        BarWidth + 1, Viewport.Height);
                }
            }

            public Rectangle TrackRect
            {
                get { return new Rectangle(Viewport.Right - BarWidth - 1, Viewport.Y + 2, BarWidth + 1, Math.Max(1, Viewport.Height - 4)); }
            }

            public int ThumbHeight
            {
                get
                {
                    if (!Needed) return 0;
                    var trackH = Math.Max(1, Viewport.Height - 4);
                    var h = (int)((long)trackH * trackH / Math.Max(1, ContentHeight));
                    return Math.Min(trackH, Math.Max(28, h));
                }
            }

            public Rectangle ThumbRect
            {
                get
                {
                    if (!Needed) return Rectangle.Empty;
                    var trackH = Math.Max(1, Viewport.Height - 4);
                    var thumbH = ThumbHeight;
                    var top = Viewport.Y + 2 + (int)((long)Math.Max(0, Offset) * (trackH - thumbH) / Math.Max(1, MaxOffset));
                    var thumbW = Math.Max(4, BarWidth - 4);
                    return new Rectangle(Viewport.Right - BarWidth + (BarWidth - thumbW) / 2, top, thumbW, thumbH);
                }
            }

            public void Clamp()
            {
                if (Offset < 0) Offset = 0;
                if (Offset > MaxOffset) Offset = MaxOffset;
            }
        }

        // ------------------------------------------------------------ 构造与生命周期

        public MainForm(string inviteUrl = "")
        {
            _inviteRoom = ParseInviteValue(inviteUrl, "room");
            _inviteServerId = ParseInviteValue(inviteUrl, "server");
            _forcedScale = ParseScaleArg();

            Text = "TBA 启动器 " + LauncherVersion;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _settings = Json.LoadObject(SettingsPath) ?? new Dictionary<string, object>();
            _state = Json.LoadObject(StatePath) ?? new Dictionary<string, object>();
            _newsStore = NewsReadStore.Load(NewsStatePath);

            CreateInputBoxes();
            LoadCert();
            LoadEngineIdentity();
            MigrateLayout();
            var installedInfo = ReadInstallInfo();
            if (installedInfo != null && IsSha256Hex(installedInfo.ExeSha256) && installedInfo.ExeSize > 0)
                _signedExeMeta = new FileMeta { Sha256 = installedInfo.ExeSha256, Size = installedInfo.ExeSize };
            if (installedInfo != null && IsSha256Hex(installedInfo.PckSha256) && installedInfo.PckSize > 0)
                _signedPckMeta = new FileMeta { Sha256 = installedInfo.PckSha256, Size = installedInfo.PckSize };
            LoadSettingsToUi();
            _downloader = new FileDownloader(
                msg => Log(msg, Theme.Muted),
                DebugLog,
                () => _closing);
            _downloader.Retries = _downloadRetries;
            RefreshCurrentVersion();
            RefreshInviteStatus(false);
            SeedStartupLog();

            FormClosed += OnFormClosed;
            Shown += OnShown;
            _inviteTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _inviteTimer.Tick += (s, e) => PollPendingInvite();
            _inviteTimer.Start();
            _newsTimer = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
            _newsTimer.Tick += (s, e) => _ = RefreshNewsAsync(false);
            _newsTimer.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyScaleAndSize(true);
            ApplyDarkTitleBar();
            PositionInputBoxes();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (_forcedScale > 0) return;
            _scale = e.DeviceDpiNew / 96f;
            ApplyScaleAndSize(true);
        }

        private void ApplyScaleAndSize(bool resizeWindow)
        {
            if (_scaling) return;
            _scaling = true;
            try
            {
                var dpi = DeviceDpi <= 0 ? 96 : DeviceDpi;
                _scale = _forcedScale > 0 ? _forcedScale : dpi / 96f;
                Theme.Scale = _scale;
                Theme.ResetFonts();
                var minClient = new Size(Theme.S(DesignMinWidth), Theme.S(DesignMinHeight));
                MinimumSize = SizeFromClientSize(minClient);
                if (resizeWindow)
                {
                    var wanted = new Size(Theme.S(DesignWidth), Theme.S(DesignHeight));
                    if (ClientSize != wanted) ClientSize = wanted;
                }
                Relayout();
            }
            finally
            {
                _scaling = false;
            }
        }

        private void OnShown(object sender, EventArgs e)
        {
            if (_started) return;
            _started = true;
            ApplyDarkTitleBar();
            if (_inviteRoom != "")
            {
                Log("收到邀请链接：房间 " + _inviteRoom, Theme.Muted);
                ShowLauncher();
                _ = AutoInviteAsync();
            }
            else
            {
                _ = CheckUpdateAsync(true);
            }
            _ = RefreshNewsAsync(true);
            // 不再启动时静默注册 tba://；改为用户在高级设置里手动注册，
            // 避免“无签名程序启动即写协议注册表”这种高危启发式特征。
            BeginInvoke(new Action(() =>
            {
                try
                {
                    RefreshInviteStatus(false);
                    if (!_inviteRegistered)
                        Log("tba:// 未注册或注册不完整。要用邀请链接，请在“高级设置”里点“注册 tba:// 邀请链接”。", Theme.Muted);
                }
                catch (Exception ex) { DebugLog("refresh invite: " + ex.Message); }
            }));
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            _closing = true;
            try { if (_inviteTimer != null) { _inviteTimer.Stop(); _inviteTimer.Dispose(); } } catch { }
            try { if (_newsTimer != null) { _newsTimer.Stop(); _newsTimer.Dispose(); } } catch { }
            try { if (_rsa != null) _rsa.Dispose(); } catch { }
            try { if (_cert != null) _cert.Dispose(); } catch { }
            try { _http.Dispose(); } catch { }
            try { if (_downloader != null) _downloader.Dispose(); } catch { }
            if (_logBuffer != null) _logBuffer.Dispose();
            if (_versionBuffer != null) _versionBuffer.Dispose();
        }

        private static float ParseScaleArg()
        {
            try
            {
                foreach (var arg in Environment.GetCommandLineArgs())
                {
                    var a = (arg ?? "").Trim().Trim('"');
                    if (!a.StartsWith("--uiscale=", StringComparison.OrdinalIgnoreCase)) continue;
                    float v;
                    if (float.TryParse(a.Substring("--uiscale=".Length),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out v)
                        && v >= 0.75f && v <= 2.5f)
                        return v;
                }
            }
            catch { }
            return 0f;
        }

        // ------------------------------------------------------------ 输入框

        private void CreateInputBoxes()
        {
            _centralHost = new Panel
            {
                BackColor = Theme.Card2,
                Visible = false,
                TabStop = false
            };
            _centralBox = new WheelTextBox();
            _centralBox.Multiline = false;
            _centralBox.WordWrap = false;
            _centralBox.ScrollBars = ScrollBars.None;
            _centralBox.BorderStyle = BorderStyle.None;
            _centralBox.BackColor = Theme.Card2;
            _centralBox.ForeColor = Theme.Text;
            _centralBox.ShortcutsEnabled = true;
            _centralBox.MaxLength = 300;
            _centralBox.TextChanged += (s, e) => OnSettingsChanged();
            _centralBox.GotFocus += (s, e) => Invalidate();
            _centralBox.LostFocus += (s, e) => Invalidate();
            _centralBox.MouseWheel += (s, e) => WheelAt(e);
            _centralBox.MouseEnter += (s, e) => { _hoverId = ""; };
            _centralHost.Controls.Add(_centralBox);
            _centralHost.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) _centralBox.Focus(); };
            _centralHost.MouseWheel += (s, e) => WheelAt(e);
            _centralHost.Cursor = Cursors.IBeam;
            Controls.Add(_centralHost);
        }

        private void WheelAt(MouseEventArgs e)
        {
            ScrollAtPoint(PointToClient(Cursor.Position), -Math.Sign(e.Delta));
        }

        private void PositionInputBoxes()
        {
            var show = !_versionOpen && !_confirmOpen && !_inviteModalOpen;
            PositionOneInput(_centralHost, _centralBox, _cCentralBox, show);
        }

        private void PositionOneInput(Panel host, TextBox box, Rectangle contentRect, bool show)
        {
            if (host == null || box == null) return;
            var r = ContentToScreen(contentRect);
            var fullyVisible = _leftViewport.Contains(r);
            if (!show || contentRect.Width <= 0 || contentRect.Height <= 0 || !fullyVisible || _leftScroll == null)
            {
                if (host.Visible) host.Visible = false;
                if (box.Visible) box.Visible = false;
                return;
            }
            var edit = new Rectangle(r.X + Theme.S(2), r.Y + Theme.S(2), r.Width - Theme.S(4), r.Height - Theme.S(4));
            box.Font = Theme.F(14f);
            box.ForeColor = Theme.Text;
            box.BackColor = Theme.Card2;
            host.Bounds = edit;
            var boxH = Math.Max(Theme.S(18), box.PreferredHeight);
            box.Bounds = new Rectangle(Theme.S(8), (host.ClientSize.Height - boxH) / 2,
                Math.Max(10, host.ClientSize.Width - Theme.S(16)), boxH);
            if (!host.Visible) host.Visible = true;
            if (!box.Visible) box.Visible = true;
            // 单行 TextBox 自己会垂直居中在 32px 容器内，无需 EM_SETRECT。
        }

        private sealed class WheelTextBox : TextBox
        {
        }

        // ------------------------------------------------------------ 布局

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_scaling) return;
            Relayout();
        }

        private void Relayout()
        {
            if (!IsHandleCreated || ClientSize.Width < 10) return;
            Theme.Scale = _scale;
            var s = _scale;
            int ml = Theme.S(18), mt = Theme.S(12), mr = Theme.S(18), mb = Theme.S(10);
            var cw = ClientSize.Width;
            var ch = ClientSize.Height;

            _headerRect = new Rectangle(ml, mt, Math.Max(10, cw - ml - mr), Theme.S(62));
            var bodyTop = mt + Theme.S(62) + Theme.S(10);
            var footerTop = ch - mb - Theme.S(40);
            var bodyH = Math.Max(Theme.S(200), footerTop - Theme.S(10) - bodyTop);
            var leftW = Theme.S(360);
            _leftCard = new Rectangle(ml, bodyTop, leftW, bodyH);
            var rightW = Math.Max(Theme.S(240), cw - ml - mr - leftW - Theme.S(16));
            _rightCard = new Rectangle(ml + leftW + Theme.S(16), bodyTop, rightW, bodyH);
            _footerRect = new Rectangle(ml, footerTop, Math.Max(10, cw - ml - mr), Theme.S(40));
            _connRect = new Rectangle(_headerRect.Right - Theme.S(220), _headerRect.Y, Theme.S(220), _headerRect.Height);

            _leftInner = new Rectangle(_leftCard.X + Theme.S(14), _leftCard.Y + Theme.S(12),
                Math.Max(10, _leftCard.Width - Theme.S(28)), Math.Max(10, bodyH - Theme.S(24)));
            _rightInner = new Rectangle(_rightCard.X + Theme.S(14), _rightCard.Y + Theme.S(12),
                Math.Max(10, _rightCard.Width - Theme.S(28)), Math.Max(10, _rightCard.Height - Theme.S(24)));

            if (_leftScroll == null) _leftScroll = new ScrollArea { BarWidth = Theme.S(9) };
            _leftScroll.BarWidth = Theme.S(9);
            _saveRect = new Rectangle(_leftInner.X, _leftCard.Bottom - Theme.S(12) - Theme.S(36),
                _leftInner.Width, Theme.S(36));
            _leftViewport = new Rectangle(_leftInner.X, _leftInner.Y, _leftInner.Width,
                Math.Max(Theme.S(80), _saveRect.Y - Theme.S(8) - _leftInner.Y));
            _leftScroll.Viewport = _leftViewport;

            // 先按完整宽度排版内容，再根据内容高度决定卡片高度：
            // 折叠时卡片紧贴内容（和 Godot 版一致），展开时最高不超过右卡高度，
            // 多出来的部分在卡片内部滚动，保存按钮始终固定在卡片底部。
            LayoutLeftContent();
            var wantedCardH = _leftContentHeight + Theme.S(36) + Theme.S(8) + Theme.S(24);
            var leftCardH = Math.Min(bodyH, Math.Max(Theme.S(220), wantedCardH));
            _leftCard.Height = leftCardH;
            _leftInner.Height = leftCardH - Theme.S(24);
            _saveRect = new Rectangle(_leftInner.X, _leftCard.Bottom - Theme.S(12) - Theme.S(36),
                _leftInner.Width, Theme.S(36));
            _leftViewport = new Rectangle(_leftInner.X, _leftInner.Y, _leftInner.Width,
                Math.Max(Theme.S(80), _saveRect.Y - Theme.S(8) - _leftInner.Y));
            _leftScroll.Viewport = _leftViewport;
            LayoutRightColumn();

            _openBtn = new Rectangle(_footerRect.X, _footerRect.Y + (Theme.S(40) - Theme.S(36)) / 2,
                Theme.S(132), Theme.S(36));
            _versionsBtn = new Rectangle(_openBtn.Right + Theme.S(12), _openBtn.Y, Theme.S(110), Theme.S(36));
            _newsBtn = new Rectangle(_versionsBtn.Right + Theme.S(12), _openBtn.Y, Theme.S(96), Theme.S(36));
            _exitBtn = new Rectangle(_footerRect.Right - Theme.S(78), _openBtn.Y, Theme.S(78), Theme.S(36));

            _leftScroll.Clamp();
            PositionInputBoxes();
            if (_versionOpen) LayoutVersionOverlay();
            if (_confirmOpen) LayoutConfirm();
            if (_inviteModalOpen) LayoutInviteModal();
            BuildHits();
            InvalidateBuffers();
            Invalidate();
        }

        private int LeftContentWidth
        {
            get { return Math.Max(Theme.S(120), _leftViewport.Width - Theme.S(12)); }
        }

        private void LayoutLeftContent()
        {
            var w = LeftContentWidth;
            var f18 = Theme.F(18f);
            var f12 = Theme.F(12f);
            var f14 = Theme.F(14f);
            var lh18 = Theme.LineHeight(f18);
            var lh12 = Theme.LineHeight(f12);
            var lh14 = Theme.LineHeight(f14);
            var y = 0;

            _cSection = new Rectangle(0, y, w, Math.Max(Theme.S(30), lh18 + Theme.S(8)));
            y = _cSection.Bottom + Theme.S(6);
            _cCaption = new Rectangle(0, y, w, lh12);
            y = _cCaption.Bottom + Theme.S(10);

            _cCheck = new Rectangle(0, y, w, Theme.S(28));
            y = _cCheck.Bottom + Theme.S(8);

            _certH = Theme.WrapText(_certText, f12, w).Count * lh12;
            _cCert = new Rectangle(0, y, w, _certH);
            y = _cCert.Bottom + Theme.S(6);

            _inviteTopH = Theme.WrapText(_inviteTopText, f12, w).Count * lh12;
            _cInviteTop = new Rectangle(0, y, w, _inviteTopH);
            y = _cInviteTop.Bottom + Theme.S(6);

            _cAdvLink = new Rectangle(0, y, w, Math.Max(Theme.S(24), lh14 + Theme.S(4)));
            y = _cAdvLink.Bottom + Theme.S(2);

            if (_advancedOpen)
            {
                _cAdvCaption = new Rectangle(0, y, w, lh12);
                y = _cAdvCaption.Bottom + Theme.S(4);
                _cCentralBox = new Rectangle(0, y, w, Theme.S(32));
                y = _cCentralBox.Bottom + Theme.S(8);

                var advHint = "留空时默认使用官方 hub；私服邀请请填对应 TBA-hub 地址。";
                _advHintH = Theme.WrapText(advHint, f12, w).Count * lh12;
                _cAdvHint = new Rectangle(0, y, w, _advHintH);
                y = _cAdvHint.Bottom + Theme.S(10);

                var regW = Math.Min(Theme.S(180), Math.Max(Theme.S(120), w - Theme.S(112)));
                _cReg = new Rectangle(0, y, regW, Theme.S(36));
                _cUnreg = new Rectangle(regW + Theme.S(8), y, Math.Min(Theme.S(110), Math.Max(Theme.S(80), w - regW - Theme.S(8))), Theme.S(36));
                y = _cReg.Bottom + Theme.S(8);

                _inviteStatusH = Math.Max(lh12, Theme.WrapText(_inviteStatusText, f12, w).Count * lh12);
                _cInviteStatus = new Rectangle(0, y, w, _inviteStatusH);
                y = _cInviteStatus.Bottom + Theme.S(2);

                var hint2 = "注册后把 tba://join?room=... 粘贴到 Chrome/Edge 地址栏打开；QQ/微信内置浏览器可能不识别 tba://。仅写入 HKCU，不需要管理员。";
                _advHint2H = Theme.WrapText(hint2, f12, w).Count * lh12;
                _cAdvHint2 = new Rectangle(0, y, w, _advHint2H);
                y = _cAdvHint2.Bottom;
            }
            else
            {
                _cAdvCaption = Rectangle.Empty;
                _cCentralBox = Rectangle.Empty;
                _cAdvHint = Rectangle.Empty;
                _cReg = Rectangle.Empty;
                _cUnreg = Rectangle.Empty;
                _cInviteStatus = Rectangle.Empty;
                _cAdvHint2 = Rectangle.Empty;
            }

            _leftContentHeight = y + Theme.S(4);
            _leftScroll.ContentHeight = _leftContentHeight;
        }

        private void LayoutRightColumn()
        {
            var x = _rightInner.X;
            var w = _rightInner.Width;
            var y = _rightInner.Y;
            var lh18 = Theme.LineHeight(Theme.F(18f));
            var lh14 = Theme.LineHeight(Theme.F(14f));
            var lh12 = Theme.LineHeight(Theme.F(12f));

            _rSection = new Rectangle(x, y, w, Math.Max(Theme.S(28), lh18 + Theme.S(4)));
            y = _rSection.Bottom;
            var rowH = Math.Max(Theme.S(24), lh14 + Theme.S(6));
            _rGrid = new Rectangle(x, y, w, rowH * 4);
            y = _rGrid.Bottom + Theme.S(4);

            if (_progressVisible)
            {
                _progressRect = new Rectangle(x, y, w, Theme.S(10));
                y = _progressRect.Bottom + Theme.S(4);
                _progressLabelRect = new Rectangle(x, y, w, lh12);
                y = _progressLabelRect.Bottom + Theme.S(2);
            }
            else
            {
                _progressRect = Rectangle.Empty;
                _progressLabelRect = Rectangle.Empty;
            }

            var bw = (w - Theme.S(8)) / 2;
            _checkBtn = new Rectangle(x, y, bw, Theme.S(36));
            _playBtn = new Rectangle(x + bw + Theme.S(8), y, w - bw - Theme.S(8), Theme.S(36));
            y = _checkBtn.Bottom + Theme.S(4);

            var hint = "开始游戏直接启动 engine/ 当前版本；更新会分别处理启动器、游戏程序 exe 与游戏数据 PCK（支持增量）。";
            var hintH = Theme.WrapText(hint, Theme.F(12f), w).Count * lh12;
            _rHint = new Rectangle(x, y, w, hintH);
            y = _rHint.Bottom + Theme.S(2);

            var statusH = Theme.WrapText(_statusText, Theme.F(12f), w).Count * lh12;
            _rStatus = new Rectangle(x, y, w, Math.Max(lh12, statusH));
            y = _rStatus.Bottom + Theme.S(2);

            _rLogCaption = new Rectangle(x, y, w, Math.Max(Theme.S(18), lh12 + Theme.S(2)));
            y = _rLogCaption.Bottom + Theme.S(2);

            var logH = Math.Max(Theme.S(48), _rightInner.Bottom - y);
            _logViewport = new Rectangle(x, y, w, logH);
            _logPanelRect = _logViewport;

            if (_logScroll == null) _logScroll = new ScrollArea { BarWidth = Theme.S(9) };
            _logScroll.BarWidth = Theme.S(9);
            _logScroll.Viewport = _logViewport;
            _logScroll.ContentHeight = _logLines.Count * _logLineHeight + Theme.S(12);
            _logScroll.Clamp();

            var logWidth = LogTextWidth;
            if (logWidth > 40 && _logWrapWidth != logWidth)
            {
                RebuildLogLines(logWidth);
                _logScroll.ContentHeight = _logLines.Count * _logLineHeight + Theme.S(12);
                _logScroll.Offset = _logScroll.MaxOffset;
            }
        }

        // ------------------------------------------------------------ 内容坐标转换

        private Point LeftOffset
        {
            get { return new Point(_leftViewport.X, _leftViewport.Y - (_leftScroll == null ? 0 : _leftScroll.Offset)); }
        }

        private Rectangle ContentToScreen(Rectangle content)
        {
            var o = LeftOffset;
            return new Rectangle(content.X + o.X, content.Y + o.Y, content.Width, content.Height);
        }

        // ------------------------------------------------------------ 命中

        private void AddHit(string id, Rectangle rect, bool enabled, Rectangle clip, bool useClip)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            _hits.Add(new HitTarget { Id = id, Rect = rect, Enabled = enabled, Clip = clip, UseClip = useClip });
        }

        private void AddHit(string id, Rectangle rect, bool enabled)
        {
            AddHit(id, rect, enabled, Rectangle.Empty, false);
        }

        private void BuildHits()
        {
            _hits.Clear();
            if (_confirmOpen)
            {
                if (_confirmShowCancel) AddHit("confirmCancel", _confirmCancel, true);
                AddHit("confirmOk", _confirmOk, true);
                return;
            }
            if (_inviteModalOpen)
            {
                AddHit("inviteCancel", _inviteCancel, true);
                AddHit("inviteOk", _inviteOk, true);
                return;
            }

            if (_versionOpen)
            {
                AddHit("versionRefresh", _versionRefresh, !_busy);
                AddHit("versionClose", _versionClose, true);
                var rowH = Theme.S(54);
                for (var i = 0; i < _versions.Count; i++)
                {
                    var rowTop = _versionListArea.Y + i * rowH - _versionScroll.Offset;
                    var useRect = new Rectangle(_versionListArea.Right - Theme.S(164), rowTop + Theme.S(9), Theme.S(72), Theme.S(36));
                    var delRect = new Rectangle(_versionListArea.Right - Theme.S(84), rowTop + Theme.S(9), Theme.S(72), Theme.S(36));
                    var clip = _versionListArea;
                    AddHit("use|" + _versions[i].Build, useRect, !_versions[i].IsCurrent && !_busy, clip, true);
                    AddHit("del|" + _versions[i].Build, delRect, !_versions[i].IsCurrent && !_busy, clip, true);
                }
                return;
            }

            AddHit("openDir", _openBtn, true);
            AddHit("versions", _versionsBtn, !_busy);
            AddHit("news", _newsBtn, true);
            AddHit("exit", _exitBtn, true);
            AddHit("check", _checkBtn, !_busy);
            // 开始游戏是否可用只由 busy/运行状态决定；文件缺失/损坏时允许点击并给出明确诊断。
            AddHit("play", _playBtn, !_busy && !_gameRunning && _gamePid == 0);
            AddHit("save", _saveRect, !_busy);

            var editEnabled = !_busy;
            AddHit("advanced", ContentToScreen(_cAdvLink), editEnabled, _leftViewport, true);
            AddHit("checkSafe", ContentToScreen(_cCheck), editEnabled, _leftViewport, true);
            if (_advancedOpen)
            {
                AddHit("register", ContentToScreen(_cReg), editEnabled, _leftViewport, true);
                AddHit("unregister", ContentToScreen(_cUnreg), editEnabled && _inviteKeyPresent, _leftViewport, true);
            }
        }

        private HitTarget HitTest(Point p)
        {
            for (var i = _hits.Count - 1; i >= 0; i--)
            {
                var h = _hits[i];
                if (!h.Rect.Contains(p)) continue;
                if (h.UseClip && !h.Clip.Contains(p)) continue;
                return h;
            }
            return null;
        }

        private bool IsEnabled(string id)
        {
            for (var i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Id == id) return _hits[i].Enabled;
            return true;
        }

        // ------------------------------------------------------------ 滚动

        private void InvalidateBuffers()
        {
            _logWrapWidth = -1;
        }

        private ScrollArea ScrollbarAt(Point p)
        {
            if (_confirmOpen || _inviteModalOpen) return null;
            if (_versionOpen)
            {
                if (_versionScroll != null && _versionScroll.Needed && _versionScroll.BarRect.Contains(p)) return _versionScroll;
                return null;
            }
            if (_leftScroll != null && _leftScroll.Needed && _leftScroll.BarRect.Contains(p)) return _leftScroll;
            if (_logScroll != null && _logScroll.Needed && _logScroll.BarRect.Contains(p)) return _logScroll;
            return null;
        }

        private void ScrollAtPoint(Point p, int direction)
        {
            if (_confirmOpen || _inviteModalOpen) return;
            if (_versionOpen)
            {
                if (_versionScroll == null) return;
                if (_versionListArea.Contains(p) || _versionScroll.BarRect.Contains(p))
                    ScrollBy(_versionScroll, direction * Theme.S(60));
                return;
            }
            if (_leftViewport.Contains(p))
            {
                ScrollBy(_leftScroll, direction * Theme.S(60));
                return;
            }
            if (_logPanelRect.Contains(p) || (_logScroll != null && _logScroll.BarRect.Contains(p)))
                ScrollBy(_logScroll, direction * _logLineHeight * 3);
        }

        private void ScrollBy(ScrollArea area, int delta)
        {
            if (area == null) return;
            area.Offset += delta;
            area.Clamp();
            OnScrolled(area);
        }

        private void OnScrolled(ScrollArea area)
        {
            if (area == _logScroll)
            {
                _logScroll.Offset = Math.Max(0, Math.Min(_logScroll.Offset, _logScroll.MaxOffset));
            }
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void ScrollToBottom(ScrollArea area)
        {
            if (area == null) return;
            area.Offset = area.MaxOffset;
            OnScrolled(area);
        }

        // ------------------------------------------------------------ 鼠标与键盘

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            _mouseInside = true;
            if (_leftScroll != null && _leftScroll.Dragging) { DragScroll(_leftScroll, e.Y); return; }
            if (_logScroll != null && _logScroll.Dragging) { DragScroll(_logScroll, e.Y); return; }
            if (_versionScroll != null && _versionScroll.Dragging) { DragScroll(_versionScroll, e.Y); return; }

            var bar = ScrollbarAt(e.Location);
            var hover = "";
            var cursor = Cursors.Default;
            if (bar != null)
            {
                var overThumb = bar.ThumbRect.Contains(e.Location);
                var track = bar.Needed && bar.BarRect.Contains(e.Location);
                hover = overThumb ? "barThumb" : (track ? "barTrack" : "");
                cursor = Cursors.Hand;
                if (bar.HoverThumb != overThumb) { bar.HoverThumb = overThumb; Invalidate(); }
            }
            else
            {
                var hit = HitTest(e.Location);
                if (hit != null)
                {
                    hover = hit.Id;
                    cursor = hit.Enabled ? Cursors.Hand : Cursors.Arrow;
                }
                if (_leftScroll != null && _leftScroll.HoverThumb) { _leftScroll.HoverThumb = false; Invalidate(); }
                if (_logScroll != null && _logScroll.HoverThumb) { _logScroll.HoverThumb = false; Invalidate(); }
                if (_versionScroll != null && _versionScroll.HoverThumb) { _versionScroll.HoverThumb = false; Invalidate(); }
            }

            if (_hoverId != hover)
            {
                _hoverId = hover;
                Invalidate();
            }
            if (Cursor != cursor) Cursor = cursor;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mouseInside = false;
            if (_leftScroll != null) _leftScroll.HoverThumb = false;
            if (_logScroll != null) _logScroll.HoverThumb = false;
            if (_versionScroll != null) _versionScroll.HoverThumb = false;
            if (_hoverId != "")
            {
                _hoverId = "";
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            _mouse = e.Location;

            var bar = ScrollbarAt(e.Location);
            if (bar != null)
            {
                if (bar.ThumbRect.Contains(e.Location))
                {
                    bar.Dragging = true;
                    bar.DragStartY = e.Y;
                    bar.DragStartOffset = bar.Offset;
                    _pressedId = "";
                    Capture = true;
                    Invalidate();
                }
                else if (bar.Needed)
                {
                    var up = e.Y < bar.ThumbRect.Top;
                    ScrollBy(bar, (up ? -1 : 1) * Math.Max(Theme.S(40), bar.Viewport.Height - Theme.S(80)));
                }
                return;
            }

            var hit = HitTest(e.Location);
            if (hit != null)
            {
                _pressedId = hit.Enabled ? hit.Id : "";
                Invalidate();
            }
            else
            {
                _pressedId = "";
            }
        }

        private void DragScroll(ScrollArea area, int mouseY)
        {
            var trackH = Math.Max(1, area.Viewport.Height - 4);
            var thumbH = area.ThumbHeight;
            var range = Math.Max(1, trackH - thumbH);
            var target = area.DragStartOffset + (mouseY - area.DragStartY) * Math.Max(1, area.MaxOffset) / range;
            area.Offset = Math.Max(0, Math.Min(area.MaxOffset, target));
            OnScrolled(area);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_leftScroll != null) _leftScroll.Dragging = false;
            if (_logScroll != null) _logScroll.Dragging = false;
            if (_versionScroll != null) _versionScroll.Dragging = false;
            Capture = false;
            if (_pressedId != "")
            {
                var hit = HitTest(e.Location);
                var id = _pressedId;
                _pressedId = "";
                Invalidate();
                if (hit != null && hit.Id == id && hit.Enabled)
                {
                    DispatchAction(id);
                    return;
                }
            }
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var p = _mouseInside ? _mouse : PointToClient(Cursor.Position);
            ScrollAtPoint(p, -Math.Sign(e.Delta));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                if (_confirmOpen) { CloseConfirm(); e.Handled = true; }
                else if (_inviteModalOpen) { CloseInviteModal(); e.Handled = true; }
                else if (_versionOpen) { CloseVersionOverlay(); e.Handled = true; }
            }
            else if (e.KeyCode == Keys.Enter && _confirmOpen)
            {
                var action = _confirmAction;
                CloseConfirm();
                if (action != null) action();
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------ 覆盖层开关

        private void OpenVersionOverlay()
        {
            RefreshVersions();
            _versionOpen = true;
            LayoutVersionOverlay();
            HideInputs();
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void HideInputs()
        {
            if (_centralBox != null) _centralBox.Visible = false;
            if (_centralHost != null) _centralHost.Visible = false;
        }

        private void CloseVersionOverlay()
        {
            _versionOpen = false;
            _confirmOpen = false;
            _versionScroll = null;
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void ShowConfirm(string title, string text, string okLabel, Action action)
        {
            // 纯提示（没有确认动作）不显示“取消”，只留一个“知道了/确定”。
            ShowConfirm(title, text, okLabel, action, action == null ? "" : "取消", null, null);
        }

        private void ShowConfirm(string title, string text, string okLabel, Action action,
            string cancelLabel, Action cancelAction, Action closeAction)
        {
            _confirmTitle = title;
            _confirmFullText = text ?? "";
            _confirmText = _confirmFullText;
            _confirmOkLabel = okLabel;
            _confirmShowCancel = !string.IsNullOrEmpty(cancelLabel);
            _confirmCancelLabel = _confirmShowCancel ? cancelLabel : "取消";
            _confirmAction = action;
            _confirmCancelAction = cancelAction;
            _confirmCloseAction = closeAction;
            _confirmOpen = true;
            LayoutConfirm();
            HideInputs();
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void CloseConfirm()
        {
            var closeAction = _confirmCloseAction;
            _confirmOpen = false;
            _confirmAction = null;
            _confirmCancelAction = null;
            _confirmCloseAction = null;
            _confirmCancelLabel = "取消";
            _confirmShowCancel = true;
            _newsPopupOpen = false;
            PositionInputBoxes();
            BuildHits();
            Invalidate();
            if (closeAction != null) closeAction();
        }

        private void ShowInviteModal(Action action)
        {
            _inviteModalAction = action;
            _inviteModalOpen = true;
            LayoutInviteModal();
            HideInputs();
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void CloseInviteModal()
        {
            _inviteModalOpen = false;
            _inviteModalAction = null;
            PositionInputBoxes();
            BuildHits();
            Invalidate();
        }

        private void LayoutVersionOverlay()
        {
            var w = Math.Min(Theme.S(660), ClientSize.Width - Theme.S(24));
            var h = Math.Min(Theme.S(500), ClientSize.Height - Theme.S(24));
            _versionCard = new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
            _versionInner = new Rectangle(_versionCard.X + Theme.S(16), _versionCard.Y + Theme.S(12),
                _versionCard.Width - Theme.S(32), _versionCard.Height - Theme.S(24));
            _versionRefresh = new Rectangle(_versionInner.Right - Theme.S(76), _versionInner.Y, Theme.S(76), Theme.S(36));
            var hintY = _versionInner.Y + Theme.S(44);
            var hint1H = Theme.LineHeight(Theme.F(12f));
            var hint2H = Theme.WrapText("版本列表只读取 versions/；选择“使用”会复制到 engine/ 并立即显示为当前版本。",
                Theme.F(12f), _versionInner.Width).Count * hint1H;
            var listTop = hintY + hint1H + Theme.S(4) + hint2H + Theme.S(10);
            _versionClose = new Rectangle(_versionInner.Right - Theme.S(90), _versionInner.Bottom - Theme.S(36), Theme.S(90), Theme.S(36));
            var listBottom = _versionClose.Y - Theme.S(10);
            _versionListArea = new Rectangle(_versionInner.X, listTop, _versionInner.Width, Math.Max(Theme.S(60), listBottom - listTop));
            if (_versionScroll == null) _versionScroll = new ScrollArea { BarWidth = Theme.S(9) };
            _versionScroll.BarWidth = Theme.S(9);
            _versionScroll.Viewport = _versionListArea;
            _versionScroll.ContentHeight = _versions.Count * Theme.S(54);
            _versionScroll.Clamp();
        }

        private void LayoutConfirm()
        {
            var w = Math.Min(Theme.S(440), ClientSize.Width - Theme.S(24));
            var titleH = Theme.LineHeight(Theme.F(18f)) + Theme.S(6);
            var f13 = Theme.F(13f);
            var lineH = Math.Max(1, Theme.LineHeight(f13));
            var bodyW = w - Theme.S(32);
            var fixedH = Theme.S(14) + titleH + Theme.S(10) + Theme.S(14) + Theme.S(36) + Theme.S(14);
            // 弹窗再长也不能超出窗口：放不下时截断正文并加省略提示。
            var maxBodyH = Math.Max(lineH * 2, ClientSize.Height - Theme.S(16) - fixedH);
            _confirmText = FitConfirmText(_confirmFullText, f13, bodyW, lineH, maxBodyH);
            var bodyH = Theme.WrapText(_confirmText, f13, bodyW).Count * lineH;
            var h = fixedH + bodyH;
            _confirmCard = new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
            var inner = new Rectangle(_confirmCard.X + Theme.S(16), _confirmCard.Y + Theme.S(14),
                _confirmCard.Width - Theme.S(32), _confirmCard.Height - Theme.S(28));
            _confirmOk = new Rectangle(inner.Right - Theme.S(90), inner.Bottom - Theme.S(36), Theme.S(90), Theme.S(36));
            _confirmCancel = new Rectangle(_confirmOk.X - Theme.S(8) - Theme.S(90), _confirmOk.Y, Theme.S(90), Theme.S(36));
        }

        private static string FitConfirmText(string text, Font font, int width, int lineH, int maxBodyH)
        {
            text = text ?? "";
            if (Theme.WrapText(text, font, width).Count * lineH <= maxBodyH) return text;
            const string suffix = "\n…（内容较长，已省略）";
            var budget = Math.Max(lineH, maxBodyH - lineH * 2);
            var lo = 0;
            var hi = text.Length;
            var best = 0;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var count = Theme.WrapText(text.Substring(0, mid), font, width).Count;
                if (count * lineH <= budget)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return text.Substring(0, best).TrimEnd() + suffix;
        }

        private void LayoutInviteModal()
        {
            var w = Math.Min(Theme.S(460), ClientSize.Width - Theme.S(24));
            var titleH = Theme.LineHeight(Theme.F(18f)) + Theme.S(6);
            var body = "加入邀请需要先关闭当前游戏并重新启动。\n当前对局不会保留，是否继续？";
            var bodyH = Theme.WrapText(body, Theme.F(13f), w - Theme.S(32)).Count * Theme.LineHeight(Theme.F(13f));
            var h = Theme.S(14) + titleH + Theme.S(10) + bodyH + Theme.S(14) + Theme.S(36) + Theme.S(14);
            _inviteCard = new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
            var inner = new Rectangle(_inviteCard.X + Theme.S(16), _inviteCard.Y + Theme.S(14),
                _inviteCard.Width - Theme.S(32), _inviteCard.Height - Theme.S(28));
            _inviteOk = new Rectangle(inner.Right - Theme.S(120), inner.Bottom - Theme.S(36), Theme.S(120), Theme.S(36));
            _inviteCancel = new Rectangle(_inviteOk.X - Theme.S(8) - Theme.S(90), _inviteOk.Y, Theme.S(90), Theme.S(36));
        }

        // ------------------------------------------------------------ 动作分发

        private void DispatchAction(string id)
        {
            try
            {
                if (id == "openDir")
                {
                    Process.Start(new ProcessStartInfo { FileName = AppDir, UseShellExecute = true });
                    return;
                }
                if (id == "versions") { OpenVersionOverlay(); return; }
                if (id == "news") { OpenNewsList(); return; }
                if (id == "exit") { Close(); return; }
                if (id == "check") { _ = OnCheckButton(); return; }
                if (id == "play") { _ = PlayAsync("", ""); return; }
                if (id == "save") { if (SaveSettings()) { Log("设置已保存。", Theme.Ok); SetStatus("设置已保存。", Theme.Muted); } return; }
                if (id == "advanced") { ToggleAdvanced(); return; }
                if (id == "checkSafe") { _strict = !_strict; OnSettingsChanged(); Invalidate(); return; }
                if (id == "register") { RegisterInviteScheme(); return; }
                if (id == "unregister") { UnregisterInviteScheme(); return; }
                if (id == "versionRefresh") { RefreshVersions(); LayoutVersionOverlay(); BuildHits(); Invalidate(); return; }
                if (id == "versionClose") { CloseVersionOverlay(); return; }
                if (id == "confirmOk")
                {
                    var action = _confirmAction;
                    CloseConfirm();
                    if (action != null) action();
                    return;
                }
                if (id == "confirmCancel")
                {
                    var cancel = _confirmCancelAction;
                    CloseConfirm();
                    if (cancel != null) cancel();
                    return;
                }
                if (id == "inviteOk")
                {
                    var action = _inviteModalAction;
                    CloseInviteModal();
                    if (action != null) action();
                    return;
                }
                if (id == "inviteCancel") { CloseInviteModal(); return; }
                if (id.StartsWith("use|", StringComparison.Ordinal))
                {
                    UseVersion(id.Substring(4));
                    return;
                }
                if (id.StartsWith("del|", StringComparison.Ordinal))
                {
                    ConfirmDeleteVersion(id.Substring(4));
                    return;
                }
            }
            catch (Exception ex)
            {
                DebugLog("action " + id + ": " + ex);
                Fail("操作失败，请查看 launcher.log。");
            }
        }

        private void ToggleAdvanced()
        {
            _advancedOpen = !_advancedOpen;
            Relayout();
        }

        // ------------------------------------------------------------ 状态辅助

        private void SetStatus(string text, Color color)
        {
            if (_closing) return;
            _statusText = text ?? "";
            _statusColor = color;
            LayoutRightColumn();
            BuildHits();
            Invalidate();
        }

        private void SetConnected(ConnState state)
        {
            if (_closing) return;
            _conn = state;
            Invalidate();
        }

        private void SetBusy(bool value)
        {
            if (_closing) return;
            _busy = value;
            if (_centralBox != null) _centralBox.ReadOnly = value;
            if (value)
            {
                _pressedId = "";
                _hoverId = "";
            }
            Relayout();
        }

        private void SetProgress(bool visible, int value, string text)
        {
            if (_closing) return;
            var changed = _progressVisible != visible;
            _progressVisible = visible;
            _progressValue = Math.Max(0, Math.Min(100, value));
            _progressText = text ?? "";
            if (changed)
            {
                Relayout();
            }
            else if (_progressRect.Width > 0)
            {
                Invalidate(new Rectangle(_rightInner.X, _progressRect.Y - Theme.S(4), _rightInner.Width, Theme.S(40)));
            }
        }

        private void RefreshCurrentVersion()
        {
            if (_closing) return;
            _activeBuild = ReadActiveBuild();
            if (_activeBuild == "")
            {
                _activeBuild = InferActiveBuild();
                if (_activeBuild != "") WriteActiveBuild(_activeBuild);
            }
            if (_activeBuild == "") _activeBuild = LocalBuild();
            UpdatePlayEnabled();
            Invalidate();
        }

        private void UpdatePlayEnabled()
        {
            if (_closing) return;
            BuildHits();
            Invalidate();
        }

        private void ApplyUpdateState(bool value)
        {
            if (_closing) return;
            _hasUpdate = value;
            LayoutRightColumn();
            BuildHits();
            Invalidate();
        }

        private void Log(string message, Color color)
        {
            if (_closing) return;
            var entry = new LogEntry { At = DateTime.Now, Text = message ?? "", Color = color };
            _logs.Add(entry);
            var trimmed = false;
            while (_logs.Count > 400)
            {
                _logs.RemoveAt(0);
                trimmed = true;
            }
            var width = LogTextWidth;
            if (width > 40)
            {
                if (trimmed || _logWrapWidth != width) RebuildLogLines(width);
                else AppendLogLines(entry, width);
            }
            LayoutRightColumn();
            if (_logScroll != null) ScrollToBottom(_logScroll);
            Invalidate();
        }

        private int LogTextWidth
        {
            get
            {
                if (_logViewport.Width <= 0) return 0;
                return Math.Max(40, _logViewport.Width - Theme.S(16) - Theme.S(12));
            }
        }

        private void RebuildLogLines(int width)
        {
            _logWrapWidth = width;
            _logLines.Clear();
            _logLineHeight = Math.Max(Theme.S(16), Theme.LineHeight(Theme.Mono(12.5f)) + Theme.S(3));
            foreach (var entry in _logs) AppendWrapped(entry, width);
            if (_logScroll != null)
            {
                _logScroll.ContentHeight = _logLines.Count * _logLineHeight + Theme.S(12);
                _logScroll.Clamp();
            }
        }

        private void AppendLogLines(LogEntry entry, int width)
        {
            _logLineHeight = Math.Max(Theme.S(16), Theme.LineHeight(Theme.Mono(12.5f)) + Theme.S(3));
            AppendWrapped(entry, width);
            if (_logScroll != null)
            {
                _logScroll.ContentHeight = _logLines.Count * _logLineHeight + Theme.S(12);
                _logScroll.Clamp();
            }
        }

        private void AppendWrapped(LogEntry entry, int width)
        {
            var text = entry.At.ToString("HH:mm:ss") + "  " + entry.Text;
            foreach (var line in Theme.WrapText(text, Theme.Mono(12.5f), width))
                _logLines.Add(new LogLine { Text = line, Color = entry.Color });
        }

        private void SeedStartupLog()
        {
            _logLineHeight = Math.Max(Theme.S(16), Theme.LineHeight(Theme.Mono(12.5f)) + Theme.S(3));
            Log("点“检查更新”从 TBA-hub 获取并验证更新。", Theme.Muted);
            Log("TBA 启动器已就绪，游戏运行目录：engine/（engine " + _engineName + "）", Theme.Muted);
            if (!File.Exists(EngineExePath))
                Log("警告：engine/ 缺少 " + EngineExeName + "，开始游戏前请放入完整客户端。", Theme.Err);
            if (!File.Exists(EnginePckPath))
                Log("警告：engine/ 缺少 " + EnginePckName + "，请点“检查更新”或放入完整客户端。", Theme.Err);
        }

        private static void DebugLog(string message)
        {
            try
            {
                var path = Path.Combine(AppDir, "launcher.log");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }

        // ------------------------------------------------------------ Win32

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private void ApplyDarkTitleBar()
        {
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
    }
}
