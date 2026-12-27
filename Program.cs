using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ConnectivityWidget
{
    public class TargetItem
    {
        public string Name;
        public string Host;
        public string Url;
        public bool ParseCloudflareTrace;
        public string IconType;
    }

    public class ProbeResult
    {
        public bool Ok;
        public string Ip;
        public string RouterNode;
        public string RouterChain;
        public string RouterRemoteIp;
        public int StatusCode;
        public long ElapsedMs;
        public string Detail;
    }

    public class RowControls
    {
        public TargetItem Target;
        public Border Container;
        public TextBlock IpText;
        public Ellipse Dot;
        public DropShadowEffect DotGlow;
    }

    public class WidgetWindow : Window
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private readonly List<RowControls> _rows = new List<RowControls>();
        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private TextBlock _footerText;
        private Button _refreshBtn;
        private RotateTransform _refreshRotate;
        private Button _pinBtn;
        private WinForms.NotifyIcon _trayIcon;
        private bool _forceExit = false;
        private bool _isTesting = false;
        private int _refreshMinutes = 1;
        private string _stateFile;
        private string _openClashUrl = "";
        private string _openClashSecret = "";
        private string _lastStaticExitIp = "";
        private string _lastDefaultExitIp = "--";

        private TextBox _searchBox;
        private TextBlock _searchPlaceholder;
        private Button _searchClearBtn;
        private Border _searchResultPanel;
        private Ellipse _searchDot;
        private DropShadowEffect _searchDotGlow;
        private TextBlock _searchResultText;
        private TextBlock _searchIpText;
        private DispatcherTimer _searchDebounce;
        private CancellationTokenSource _searchCts;

        private static readonly SolidColorBrush BgCard = BrushFromHex("#F2222524");
        private static readonly SolidColorBrush BgRowHover = BrushFromHex("#2A2E2D");
        private static readonly SolidColorBrush BorderCard = BrushFromHex("#383D3B");
        private static readonly SolidColorBrush DividerBrush = BrushFromHex("#2E3331");
        private static readonly SolidColorBrush TextPrimary = BrushFromHex("#ECEFED");
        private static readonly SolidColorBrush TextMuted = BrushFromHex("#9AA39F");
        private static readonly SolidColorBrush TextSubtle = BrushFromHex("#6E7773");
        private static readonly SolidColorBrush DotGreen = BrushFromHex("#10B981");
        private static readonly SolidColorBrush DotRed = BrushFromHex("#F87171");
        private static readonly SolidColorBrush DotPending = BrushFromHex("#6B7280");

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(8)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ConnectivityWidget/1.0");
            return client;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        public WidgetWindow()
        {
            Title = "连通性测试";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = 340;
            ShowInTaskbar = false;
            Topmost = false;

            _stateFile = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "widget_state.txt");
            LoadConfig();
            LoadWindowState();

            BuildUI();
            BuildContextMenu();
            BuildTrayIcon();

            _timer.Tick += (s, e) => RunChecksAsync();
            ApplyRefreshInterval(_refreshMinutes, false);

            Loaded += (s, e) => RunChecksAsync();
            Closing += (s, e) =>
            {
                SaveWindowState();
                if (!_forceExit)
                {
                    e.Cancel = true;
                    Hide();
                    return;
                }
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            };
        }

        private void LoadConfig()
        {
            try
            {
                var cfgPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                if (File.Exists(cfgPath))
                {
                    var js = new JavaScriptSerializer();
                    var dict = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(cfgPath));
                    if (dict != null)
                    {
                        object u, s;
                        if (dict.TryGetValue("openclash_url", out u) && u != null) _openClashUrl = u.ToString().TrimEnd('/');
                        if (dict.TryGetValue("openclash_secret", out s) && s != null) _openClashSecret = s.ToString().Trim();
                    }
                }
            }
            catch { }
        }

        private void LoadWindowState()
        {
            try
            {
                if (File.Exists(_stateFile))
                {
                    var parts = File.ReadAllText(_stateFile).Trim().Split(',');
                    if (parts.Length >= 3)
                    {
                        double l, t;
                        bool top;
                        if (double.TryParse(parts[0], out l) && double.TryParse(parts[1], out t) && bool.TryParse(parts[2], out top))
                        {
                            WindowStartupLocation = WindowStartupLocation.Manual;
                            Left = Math.Max(0, Math.Min(SystemParameters.VirtualScreenWidth - 100, l));
                            Top = Math.Max(0, Math.Min(SystemParameters.VirtualScreenHeight - 100, t));
                            Topmost = top;
                            if (parts.Length >= 4)
                            {
                                int mins;
                                if (int.TryParse(parts[3], out mins) && (mins == 0 || mins == 1 || mins == 10 || mins == 30 || mins == 60))
                                    _refreshMinutes = mins;
                            }
                            return;
                        }
                    }
                }
            }
            catch { }

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.WorkArea.Right - 360;
            Top = SystemParameters.WorkArea.Top + 40;
        }

        private void SaveWindowState()
        {
            try
            {
                File.WriteAllText(_stateFile, string.Format("{0},{1},{2},{3}", Left, Top, Topmost, _refreshMinutes));
            }
            catch { }
        }

        private string GetRefreshLabel()
        {
            if (_refreshMinutes == 0) return "手动";
            if (_refreshMinutes == 60) return "1小时";
            return _refreshMinutes + "分钟";
        }

        private void ApplyRefreshInterval(int minutes, bool save)
        {
            _refreshMinutes = minutes;
            _timer.Stop();
            if (minutes > 0)
            {
                _timer.Interval = TimeSpan.FromMinutes(minutes);
                _timer.Start();
            }
            if (save) SaveWindowState();
            UpdateFooterText();
        }

        private void UpdateFooterText()
        {
            if (_footerText == null) return;
            string nowStr = DateTime.Now.ToString("HH:mm:ss");
            string mode = GetRefreshLabel();
            if (!string.IsNullOrEmpty(_lastStaticExitIp))
            {
                _footerText.Text = string.Format("链式 {0} · 默认 {1} · {2} · {3}", _lastStaticExitIp, _lastDefaultExitIp, mode, nowStr);
            }
            else
            {
                _footerText.Text = string.Format("默认 {0} · {1} · {2}", _lastDefaultExitIp, mode, nowStr);
            }
        }

        private void BuildUI()
        {
            var outerMargin = new Grid { Margin = new Thickness(12) };

            var card = new Border
            {
                Background = BgCard,
                BorderBrush = BorderCard,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(16, 14, 16, 12),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Opacity = 0.45
                }
            };

            card.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); SaveWindowState(); } catch { }
                }
            };

            var rootStack = new StackPanel();

            // Header
            var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titlePanel.Children.Add(BuildLinkIcon());
            titlePanel.Children.Add(new TextBlock
            {
                Text = "连通性测试",
                Foreground = TextPrimary,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(titlePanel, 0);
            header.Children.Add(titlePanel);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Pin button
            _pinBtn = CreateIconButton("M16,12V4H17V2H7V4H8V12L6,14V16H11.2V22H12.8V16H18V14L16,12Z", "窗口置顶", 13);
            _pinBtn.Foreground = Topmost ? DotGreen : TextMuted;
            _pinBtn.Click += (s, e) =>
            {
                Topmost = !Topmost;
                _pinBtn.Foreground = Topmost ? DotGreen : TextMuted;
                SaveWindowState();
            };
            btnPanel.Children.Add(_pinBtn);

            // Refresh button
            _refreshRotate = new RotateTransform(0);
            _refreshBtn = CreateIconButton("M17.65,6.35A7.958,7.958 0 0,0 12,4A8,8 0 0,0 4,12A8,8 0 0,0 12,20C15.73,20 18.84,17.45 19.73,14H17.65C16.83,16.33 14.61,18 12,18A6,6 0 0,1 6,12A6,6 0 0,1 12,6C13.66,6 15.14,6.69 16.22,7.78L13,11H20V4L17.65,6.35Z", "立即刷新", 14);
            _refreshBtn.RenderTransformOrigin = new Point(0.5, 0.5);
            _refreshBtn.RenderTransform = _refreshRotate;
            _refreshBtn.Margin = new Thickness(4, 0, 0, 0);
            _refreshBtn.Click += (s, e) => RunChecksAsync();
            btnPanel.Children.Add(_refreshBtn);

            // Close (hide to tray) button
            var closeBtn = CreateIconButton("M19,6.41L17.59,5L12,10.59L6.41,5L5,6.41L10.59,12L5,17.59L6.41,19L12,13.41L17.59,19L19,17.59L13.41,12L19,6.41Z", "隐藏到托盘（右键可退出）", 13);
            closeBtn.Margin = new Thickness(4, 0, 0, 0);
            closeBtn.Click += (s, e) => Hide();
            btnPanel.Children.Add(closeBtn);

            Grid.SetColumn(btnPanel, 1);
            header.Children.Add(btnPanel);
            rootStack.Children.Add(header);

            // Divider
            rootStack.Children.Add(new Border
            {
                Height = 1,
                Background = DividerBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            // 4 Target Rows
            var targets = new[]
            {
                new TargetItem { Name = "Gemini", Host = "gemini.google.com", Url = "https://gemini.google.com/", IconType = "gemini" },
                new TargetItem { Name = "Cloudflare", Host = "challenges.cloudflare.com", Url = "https://challenges.cloudflare.com/cdn-cgi/trace", ParseCloudflareTrace = true, IconType = "cloudflare" },
                new TargetItem { Name = "GitHub", Host = "github.com", Url = "https://github.com/", IconType = "github" },
                new TargetItem { Name = "Antigravity", Host = "daily-cloudcode-pa.googleapis.com", Url = "https://daily-cloudcode-pa.googleapis.com/", IconType = "antigravity" }
            };

            foreach (var t in targets)
            {
                var rc = BuildRow(t);
                _rows.Add(rc);
                rootStack.Children.Add(rc.Container);
            }

            // Custom URL Search Box
            rootStack.Children.Add(new Border
            {
                Height = 1,
                Background = DividerBrush,
                Margin = new Thickness(0, 6, 0, 8)
            });
            rootStack.Children.Add(BuildSearchSection());

            // Footer
            rootStack.Children.Add(new Border
            {
                Height = 1,
                Background = DividerBrush,
                Margin = new Thickness(0, 8, 0, 8)
            });

            _footerText = new TextBlock
            {
                Text = "正在检测出口 IP...",
                Foreground = TextSubtle,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            rootStack.Children.Add(_footerText);

            card.Child = rootStack;
            outerMargin.Children.Add(card);
            Content = outerMargin;
        }

        private RowControls BuildRow(TargetItem t)
        {
            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 8, 8, 8),
                Margin = new Thickness(0, 1, 0, 1)
            };
            rowBorder.MouseEnter += (s, e) => rowBorder.Background = BgRowHover;
            rowBorder.MouseLeave += (s, e) => rowBorder.Background = Brushes.Transparent;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

            var icon = BuildServiceIcon(t.IconType);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var nameTxt = new TextBlock
            {
                Text = t.Name,
                Foreground = TextPrimary,
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 6, 0)
            };
            Grid.SetColumn(nameTxt, 1);
            grid.Children.Add(nameTxt);

            var ipTxt = new TextBlock
            {
                Text = "检测中...",
                Foreground = TextMuted,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(ipTxt, 2);
            grid.Children.Add(ipTxt);

            var glow = new DropShadowEffect
            {
                Color = Colors.Transparent,
                BlurRadius = 8,
                ShadowDepth = 0,
                Opacity = 0.7
            };
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = DotPending,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Effect = glow
            };
            Grid.SetColumn(dot, 3);
            grid.Children.Add(dot);

            rowBorder.Child = grid;
            return new RowControls
            {
                Target = t,
                Container = rowBorder,
                IpText = ipTxt,
                Dot = dot,
                DotGlow = glow
            };
        }

        private UIElement BuildSearchSection()
        {
            var stack = new StackPanel();

            var inputBorder = new Border
            {
                Background = BrushFromHex("#1A1D1C"),
                BorderBrush = BrushFromHex("#343937"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 5, 6, 5)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var searchIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9.5,3A6.5,6.5 0 0,1 16,9.5C16,11.11 15.41,12.59 14.44,13.73L14.71,14H15.5L20.5,19L19,20.5L14,15.5V14.71L13.73,14.44C12.59,15.41 11.11,16 9.5,16A6.5,6.5 0 0,1 3,9.5A6.5,6.5 0 0,1 9.5,3M9.5,5C7,5 5,7 5,9.5C5,12 7,14 9.5,14C12,14 14,12 14,9.5C14,7 12,5 9.5,5Z"),
                Fill = TextSubtle,
                Stretch = Stretch.Uniform,
                Width = 13,
                Height = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(searchIcon, 0);
            grid.Children.Add(searchIcon);

            var textGrid = new Grid();
            _searchPlaceholder = new TextBlock
            {
                Text = "输入网址自动测通 (如 chatgpt.com)",
                Foreground = TextSubtle,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = TextPrimary,
                CaretBrush = DotGreen,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0)
            };
            textGrid.Children.Add(_searchPlaceholder);
            textGrid.Children.Add(_searchBox);
            Grid.SetColumn(textGrid, 1);
            grid.Children.Add(textGrid);

            _searchClearBtn = CreateIconButton("M19,6.41L17.59,5L12,10.59L6.41,5L5,6.41L10.59,12L5,17.59L6.41,19L12,13.41L17.59,19L19,17.59L13.41,12L19,6.41Z", "清空", 11);
            _searchClearBtn.Width = 20;
            _searchClearBtn.Height = 20;
            _searchClearBtn.Visibility = Visibility.Collapsed;
            _searchClearBtn.Click += (s, e) =>
            {
                _searchBox.Text = "";
                _searchResultPanel.Visibility = Visibility.Collapsed;
            };
            Grid.SetColumn(_searchClearBtn, 2);
            grid.Children.Add(_searchClearBtn);

            inputBorder.Child = grid;
            stack.Children.Add(inputBorder);

            // Result row (appears when user enters a URL)
            _searchResultPanel = new Border
            {
                Background = BrushFromHex("#272B2A"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            var resGrid = new Grid();
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

            _searchResultText = new TextBlock
            {
                Text = "",
                Foreground = TextPrimary,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(_searchResultText, 0);
            resGrid.Children.Add(_searchResultText);

            _searchIpText = new TextBlock
            {
                Text = "",
                Foreground = TextMuted,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(_searchIpText, 1);
            resGrid.Children.Add(_searchIpText);

            _searchDotGlow = new DropShadowEffect { Color = Colors.Transparent, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.7 };
            _searchDot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = DotPending,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Effect = _searchDotGlow
            };
            Grid.SetColumn(_searchDot, 2);
            resGrid.Children.Add(_searchDot);

            _searchResultPanel.Child = resGrid;
            stack.Children.Add(_searchResultPanel);

            // Debounce timer for automatic check on typing
            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            _searchDebounce.Tick += (s, e) =>
            {
                _searchDebounce.Stop();
                RunCustomSearchAsync(_searchBox.Text);
            };

            _searchBox.GotFocus += (s, e) => inputBorder.BorderBrush = DotGreen;
            _searchBox.LostFocus += (s, e) => inputBorder.BorderBrush = BrushFromHex("#343937");
            _searchBox.TextChanged += (s, e) =>
            {
                var txt = (_searchBox.Text ?? "").Trim();
                _searchPlaceholder.Visibility = string.IsNullOrEmpty(txt) ? Visibility.Visible : Visibility.Collapsed;
                _searchClearBtn.Visibility = string.IsNullOrEmpty(txt) ? Visibility.Collapsed : Visibility.Visible;
                _searchDebounce.Stop();
                if (string.IsNullOrEmpty(txt))
                {
                    if (_searchCts != null) _searchCts.Cancel();
                    _searchResultPanel.Visibility = Visibility.Collapsed;
                    return;
                }
                if (txt.Contains(".") && txt.Length >= 4)
                {
                    _searchDebounce.Start();
                }
            };
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    _searchDebounce.Stop();
                    RunCustomSearchAsync(_searchBox.Text);
                    e.Handled = true;
                }
            };

            return stack;
        }

        private async void RunCustomSearchAsync(string rawInput)
        {
            var input = (rawInput ?? "").Trim();
            if (string.IsNullOrEmpty(input)) return;

            if (_searchCts != null) _searchCts.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            string url = input;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }

            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Host) || !uri.Host.Contains("."))
            {
                _searchResultPanel.Visibility = Visibility.Visible;
                _searchResultText.Text = "网址格式无效";
                _searchIpText.Text = "--";
                _searchIpText.Foreground = DotRed;
                _searchDot.Fill = DotRed;
                _searchDotGlow.Color = (Color)ColorConverter.ConvertFromString("#F87171");
                return;
            }

            _searchResultPanel.Visibility = Visibility.Visible;
            _searchResultText.Text = uri.Host;
            _searchIpText.Text = "检测中...";
            _searchIpText.Foreground = TextMuted;
            _searchDot.Fill = DotPending;
            _searchDotGlow.Color = Colors.Transparent;

            var item = new TargetItem
            {
                Name = uri.Host,
                Host = uri.Host,
                Url = uri.ToString(),
                ParseCloudflareTrace = uri.AbsolutePath.IndexOf("cdn-cgi/trace", StringComparison.OrdinalIgnoreCase) >= 0
            };

            var res = await ProbeTargetAsync(item);
            if (token.IsCancellationRequested) return;

            string displayIp = ResolveDisplayIp(item, res, _lastStaticExitIp, _lastDefaultExitIp);
            _searchDot.Fill = res.Ok ? DotGreen : DotRed;
            _searchDotGlow.Color = res.Ok
                ? (Color)ColorConverter.ConvertFromString("#10B981")
                : (Color)ColorConverter.ConvertFromString("#F87171");
            _searchResultText.Text = string.Format("{0} ({1}ms)", uri.Host, res.ElapsedMs);
            _searchIpText.Text = displayIp;
            _searchIpText.Foreground = res.Ok ? TextMuted : DotRed;
            _searchResultPanel.ToolTip = string.Format(
                "网址: {0}\n状态: {1}\n出口/连接IP: {2}{3}\n耗时: {4} ms",
                uri.ToString(),
                res.Ok ? ("连通 (HTTP " + res.StatusCode + ")") : ("不通 (" + res.Detail + ")"),
                displayIp,
                string.IsNullOrEmpty(res.RouterChain) ? "" : ("\n路由链路: " + res.RouterChain),
                res.ElapsedMs
            );
        }

        private string ResolveDisplayIp(TargetItem target, ProbeResult res, string staticExitIp, string defaultExitIp)
        {
            string displayIp = res.Ip;
            if (!target.ParseCloudflareTrace)
            {
                if (!string.IsNullOrEmpty(res.RouterNode) &&
                    string.Equals(res.RouterNode, "JP-Static-Res", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(staticExitIp))
                {
                    displayIp = staticExitIp;
                }
                else if (!string.IsNullOrEmpty(res.RouterNode) &&
                         !string.Equals(res.RouterNode, "DIRECT", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(res.RouterNode, "JP-Static-Res", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrEmpty(defaultExitIp) && defaultExitIp != "--")
                {
                    displayIp = defaultExitIp;
                }
                else if (!string.IsNullOrEmpty(res.RouterRemoteIp))
                {
                    displayIp = res.RouterRemoteIp;
                }
            }
            return string.IsNullOrEmpty(displayIp) ? "无法获取IP" : displayIp;
        }

        private UIElement BuildLinkIcon()
        {
            var p = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M3.9,12C3.9,10.29 5.29,8.9 7,8.9H11V7H7A5,5 0 0,0 2,12A5,5 0 0,0 7,17H11V15.1H7C5.29,15.1 3.9,13.71 3.9,12M8,13H16V11H8V13M17,7H13V8.9H17C18.71,8.9 20.1,10.29 20.1,12C20.1,13.71 18.71,15.1 17,15.1H13V17H17A5,5 0 0,0 22,12A5,5 0 0,0 17,7Z"),
                Fill = TextMuted,
                Stretch = Stretch.Uniform,
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center
            };
            return p;
        }

        private Button CreateIconButton(string pathData, string tip, double size)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stretch = Stretch.Uniform,
                Width = size,
                Height = size
            };
            path.SetBinding(System.Windows.Shapes.Path.FillProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });

            var btn = new Button
            {
                Content = path,
                Width = 24,
                Height = 24,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = TextMuted,
                Cursor = Cursors.Hand,
                ToolTip = tip
            };

            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            btn.Template = tpl;

            btn.MouseEnter += (s, e) => { if (btn != _pinBtn || !Topmost) btn.Foreground = TextPrimary; };
            btn.MouseLeave += (s, e) => { if (btn == _pinBtn) btn.Foreground = Topmost ? DotGreen : TextMuted; else btn.Foreground = TextMuted; };
            return btn;
        }

        private UIElement BuildServiceIcon(string type)
        {
            var vb = new Viewbox { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var canvas = new Canvas { Width = 24, Height = 24 };

            if (type == "gemini")
            {
                var grad = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1)
                };
                grad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#4285F4"), 0.0));
                grad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9B72CB"), 0.5));
                grad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#34A853"), 1.0));
                canvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M12,1 C12.8,7.5 16.5,11.2 23,12 C16.5,12.8 12.8,16.5 12,23 C11.2,16.5 7.5,12.8 1,12 C7.5,11.2 11.2,7.5 12,1 Z"),
                    Fill = grad
                });
            }
            else if (type == "cloudflare")
            {
                canvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M19.35,10.04C18.67,6.59 15.64,4 12,4C9.11,4 6.6,5.64 5.35,8.04C2.34,8.36 0,10.91 0,14A6,6 0 0,0 6,20H19A5,5 0 0,0 24,15C24,12.36 21.95,10.22 19.35,10.04Z"),
                    Fill = BrushFromHex("#F38020")
                });
            }
            else if (type == "github")
            {
                canvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M12,2A10,10 0 0,0 2,12C2,16.42 4.87,20.17 8.84,21.5C9.34,21.58 9.5,21.27 9.5,21C9.5,20.77 9.5,20.14 9.5,19.31C6.73,19.91 6.14,17.97 6.14,17.97C5.68,16.81 5.03,16.5 5.03,16.5C4.12,15.88 5.1,15.9 5.1,15.9C6.1,15.97 6.63,16.93 6.63,16.93C7.5,18.45 8.97,18 9.54,17.76C9.63,17.11 9.89,16.67 10.17,16.42C7.95,16.17 5.62,15.31 5.62,11.5C5.62,10.39 6,9.5 6.65,8.79C6.55,8.54 6.2,7.5 6.75,6.15C6.75,6.15 7.59,5.88 9.5,7.17C10.29,6.95 11.15,6.84 12,6.84C12.85,6.84 13.71,6.95 14.5,7.17C16.41,5.88 17.25,6.15 17.25,6.15C17.8,7.5 17.45,8.54 17.35,8.79C18,9.5 18.38,10.39 18.38,11.5C18.38,15.32 16.04,16.16 13.81,16.41C14.17,16.72 14.5,17.33 14.5,18.26C14.5,19.6 14.5,20.68 14.5,21C14.5,21.27 14.66,21.59 15.17,21.5C19.14,20.16 22,16.42 22,12A10,10 0 0,0 12,2Z"),
                    Fill = BrushFromHex("#E6EDF3")
                });
            }
            else
            {
                var grad = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1)
                };
                grad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#38BDF8"), 0.0));
                grad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#818CF8"), 1.0));
                canvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M12,2 L21,20 L16.8,20 L12,10.2 L7.2,20 L3,20 Z M9.2,16 L14.8,16 L16,18.5 L8,18.5 Z"),
                    Fill = grad
                });
            }

            vb.Child = canvas;
            return vb;
        }

        private void BuildContextMenu()
        {
            var cm = new ContextMenu();

            var miRefresh = new MenuItem { Header = "立即刷新" };
            miRefresh.Click += (s, e) => RunChecksAsync();
            cm.Items.Add(miRefresh);

            var miInterval = new MenuItem { Header = "自动刷新" };
            var intervalChoices = new[]
            {
                Tuple.Create("1 分钟", 1),
                Tuple.Create("10 分钟", 10),
                Tuple.Create("30 分钟", 30),
                Tuple.Create("1 小时", 60),
                Tuple.Create("关闭", 0)
            };
            var wpfIntervalItems = new List<Tuple<MenuItem, int>>();
            foreach (var ch in intervalChoices)
            {
                int mins = ch.Item2;
                var sub = new MenuItem { Header = ch.Item1, IsCheckable = true, IsChecked = (_refreshMinutes == mins) };
                sub.Click += (s, e) => ApplyRefreshInterval(mins, true);
                miInterval.Items.Add(sub);
                wpfIntervalItems.Add(Tuple.Create(sub, mins));
            }
            cm.Items.Add(miInterval);

            var miTop = new MenuItem { Header = "窗口置顶", IsCheckable = true, IsChecked = Topmost };
            miTop.Click += (s, e) =>
            {
                Topmost = miTop.IsChecked;
                _pinBtn.Foreground = Topmost ? DotGreen : TextMuted;
                SaveWindowState();
            };
            cm.Items.Add(miTop);

            var miAuto = new MenuItem { Header = "开机自启", IsCheckable = true, IsChecked = IsAutoStartEnabled() };
            miAuto.Click += (s, e) => SetAutoStart(miAuto.IsChecked);
            cm.Items.Add(miAuto);

            cm.Items.Add(new Separator());

            var miExit = new MenuItem { Header = "退出" };
            miExit.Click += (s, e) => { _forceExit = true; Close(); };
            cm.Items.Add(miExit);

            ContextMenu = cm;
            ContextMenuOpening += (s, e) =>
            {
                miTop.IsChecked = Topmost;
                miAuto.IsChecked = IsAutoStartEnabled();
                foreach (var item in wpfIntervalItems) item.Item1.IsChecked = (_refreshMinutes == item.Item2);
            };
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        private Drawing.Icon _currentTrayIcon;

        private Drawing.Icon CreateTrayIconImage(Drawing.Color accent)
        {
            using (var bmp = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.Clear(Drawing.Color.Transparent);

                using (var path = new Drawing.Drawing2D.GraphicsPath())
                {
                    float x = 2f, y = 2f, w = 28f, h = 28f, r = 7f, d = r * 2f;
                    path.AddArc(x, y, d, d, 180, 90);
                    path.AddArc(x + w - d, y, d, d, 270, 90);
                    path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                    path.AddArc(x, y + h - d, d, d, 90, 90);
                    path.CloseFigure();

                    using (var bg = new Drawing.Drawing2D.LinearGradientBrush(
                        new Drawing.RectangleF(x, y, w, h),
                        Drawing.Color.FromArgb(255, 34, 42, 41),
                        Drawing.Color.FromArgb(255, 16, 20, 21), 90f))
                    using (var rim = new Drawing.Pen(Drawing.Color.FromArgb(190, accent.R, accent.G, accent.B), 1.4f))
                    {
                        g.FillPath(bg, path);
                        g.DrawPath(rim, path);
                    }
                }

                float cx = 16f, cy = 16.5f;
                using (var pOuter = new Drawing.Pen(Drawing.Color.FromArgb(220, 56, 189, 248), 2.1f))
                using (var pInner = new Drawing.Pen(Drawing.Color.FromArgb(235, accent.R, accent.G, accent.B), 1.9f))
                {
                    pOuter.StartCap = Drawing.Drawing2D.LineCap.Round;
                    pOuter.EndCap = Drawing.Drawing2D.LineCap.Round;
                    pInner.StartCap = Drawing.Drawing2D.LineCap.Round;
                    pInner.EndCap = Drawing.Drawing2D.LineCap.Round;
                    g.DrawArc(pOuter, cx - 9.5f, cy - 9.5f, 19f, 19f, 215, 110);
                    g.DrawArc(pOuter, cx - 9.5f, cy - 9.5f, 19f, 19f, 35, 110);
                    g.DrawArc(pInner, cx - 5.8f, cy - 5.8f, 11.6f, 11.6f, 220, 100);
                    g.DrawArc(pInner, cx - 5.8f, cy - 5.8f, 11.6f, 11.6f, 40, 100);
                }

                using (var dot = new Drawing.SolidBrush(accent))
                {
                    g.FillEllipse(dot, cx - 2.8f, cy - 2.8f, 5.6f, 5.6f);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Drawing.Icon)Drawing.Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private void UpdateTrayStatusIcon(int okCount, int totalCount)
        {
            if (_trayIcon == null) return;
            Drawing.Color accent = okCount == totalCount
                ? Drawing.Color.FromArgb(255, 16, 185, 129)
                : (okCount > 0 ? Drawing.Color.FromArgb(255, 245, 158, 11) : Drawing.Color.FromArgb(255, 248, 113, 113));
            var old = _currentTrayIcon;
            _currentTrayIcon = CreateTrayIconImage(accent);
            _trayIcon.Icon = _currentTrayIcon;
            _trayIcon.Text = string.Format("连通性测试 ({0}/{1} 连通)", okCount, totalCount);
            if (old != null) old.Dispose();
        }

        private void BuildTrayIcon()
        {
            _currentTrayIcon = CreateTrayIconImage(Drawing.Color.FromArgb(255, 16, 185, 129));
            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = _currentTrayIcon,
                Text = "连通性测试",
                Visible = true
            };

            var menu = new WinForms.ContextMenuStrip();
            var miShow = new WinForms.ToolStripMenuItem("显示 / 隐藏");
            miShow.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                if (IsVisible) Hide();
                else { Show(); Activate(); }
            });
            var miRefresh = new WinForms.ToolStripMenuItem("立即刷新");
            miRefresh.Click += (s, e) => Dispatcher.Invoke(() => RunChecksAsync());

            var miInterval = new WinForms.ToolStripMenuItem("自动刷新");
            var trayChoices = new[]
            {
                Tuple.Create("1 分钟", 1),
                Tuple.Create("10 分钟", 10),
                Tuple.Create("30 分钟", 30),
                Tuple.Create("1 小时", 60),
                Tuple.Create("关闭", 0)
            };
            var trayIntervalItems = new List<Tuple<WinForms.ToolStripMenuItem, int>>();
            foreach (var ch in trayChoices)
            {
                int mins = ch.Item2;
                var sub = new WinForms.ToolStripMenuItem(ch.Item1) { Checked = (_refreshMinutes == mins) };
                sub.Click += (s, e) => Dispatcher.Invoke(() => ApplyRefreshInterval(mins, true));
                miInterval.DropDownItems.Add(sub);
                trayIntervalItems.Add(Tuple.Create(sub, mins));
            }

            var miTop = new WinForms.ToolStripMenuItem("窗口置顶") { CheckOnClick = true, Checked = Topmost };
            miTop.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                Topmost = miTop.Checked;
                _pinBtn.Foreground = Topmost ? DotGreen : TextMuted;
                SaveWindowState();
            });

            var miAuto = new WinForms.ToolStripMenuItem("开机自启") { CheckOnClick = true, Checked = IsAutoStartEnabled() };
            miAuto.Click += (s, e) => SetAutoStart(miAuto.Checked);

            var miQuit = new WinForms.ToolStripMenuItem("退出");
            miQuit.Click += (s, e) => Dispatcher.Invoke(() => { _forceExit = true; Close(); });

            menu.Opening += (s, e) =>
            {
                miTop.Checked = Topmost;
                miAuto.Checked = IsAutoStartEnabled();
                foreach (var item in trayIntervalItems) item.Item1.Checked = (_refreshMinutes == item.Item2);
            };

            menu.Items.Add(miShow);
            menu.Items.Add(miRefresh);
            menu.Items.Add(miInterval);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(miTop);
            menu.Items.Add(miAuto);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(miQuit);

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (IsVisible) Hide();
                        else { Show(); Activate(); }
                    });
                }
            };
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return key != null && key.GetValue("ConnectivityWidget") != null;
                }
            }
            catch { return false; }
        }

        private static void SetAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable)
                        key.SetValue("ConnectivityWidget", "\"" + Process.GetCurrentProcess().MainModule.FileName + "\"");
                    else
                        key.DeleteValue("ConnectivityWidget", false);
                }
            }
            catch { }
        }

        private void StartSpin()
        {
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _refreshRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
        }

        private void StopSpin()
        {
            _refreshRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _refreshRotate.Angle = 0;
        }

        private async void RunChecksAsync()
        {
            if (_isTesting) return;
            _isTesting = true;
            StartSpin();

            try
            {
                var tasks = new List<Task<ProbeResult>>();
                foreach (var r in _rows)
                {
                    r.Dot.Fill = DotPending;
                    r.DotGlow.Color = Colors.Transparent;
                    tasks.Add(ProbeTargetAsync(r.Target));
                }

                var defaultExitTask = GetDefaultExitIpAsync();
                var results = await Task.WhenAll(tasks);
                var defaultExitIp = await defaultExitTask;

                string staticExitIp = null;
                for (int i = 0; i < _rows.Count; i++)
                {
                    if (_rows[i].Target.ParseCloudflareTrace && results[i].Ok && !string.IsNullOrEmpty(results[i].Ip))
                    {
                        staticExitIp = results[i].Ip;
                    }
                }
                if (!string.IsNullOrEmpty(staticExitIp)) _lastStaticExitIp = staticExitIp;
                if (!string.IsNullOrEmpty(defaultExitIp)) _lastDefaultExitIp = defaultExitIp;

                for (int i = 0; i < _rows.Count; i++)
                {
                    var rc = _rows[i];
                    var res = results[i];

                    rc.Dot.Fill = res.Ok ? DotGreen : DotRed;
                    rc.DotGlow.Color = res.Ok
                        ? (Color)ColorConverter.ConvertFromString("#10B981")
                        : (Color)ColorConverter.ConvertFromString("#F87171");

                    string displayIp = ResolveDisplayIp(rc.Target, res, staticExitIp, defaultExitIp);
                    rc.IpText.Text = displayIp;
                    rc.IpText.Foreground = res.Ok ? TextMuted : DotRed;

                    rc.Container.ToolTip = string.Format(
                        "{0}\n地址: {1}\n状态: {2}\n出口/连接IP: {3}{4}\n耗时: {5} ms",
                        rc.Target.Name,
                        rc.Target.Url,
                        res.Ok ? ("连通 (HTTP " + res.StatusCode + ")") : ("不通 (" + res.Detail + ")"),
                        displayIp,
                        string.IsNullOrEmpty(res.RouterChain) ? "" : ("\n路由链路: " + res.RouterChain),
                        res.ElapsedMs
                    );
                }

                UpdateFooterText();
                int okCnt = results.Count(x => x.Ok);
                UpdateTrayStatusIcon(okCnt, results.Length);
            }
            finally
            {
                StopSpin();
                _isTesting = false;
            }
        }

        private async Task<string> GetDefaultExitIpAsync()
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    var resp = await Http.GetStringAsync("http://api.ipify.org");
                    var ip = (resp ?? "").Trim();
                    IPAddress parsed;
                    if (IPAddress.TryParse(ip, out parsed)) return ip;
                }
            }
            catch { }
            return "--";
        }

        private async Task<string> FetchConnectionsJsonAsync()
        {
            if (!string.IsNullOrEmpty(_openClashUrl))
            {
                try
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500)))
                    using (var req = new HttpRequestMessage(HttpMethod.Get, _openClashUrl + "/connections"))
                    {
                        if (!string.IsNullOrEmpty(_openClashSecret))
                            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _openClashSecret);
                        using (var resp = await Http.SendAsync(req, cts.Token))
                        {
                            if (resp.IsSuccessStatusCode)
                            {
                                var raw = await resp.Content.ReadAsStringAsync();
                                if (!string.IsNullOrEmpty(raw)) return raw;
                            }
                        }
                    }
                }
                catch { }
            }

            return await Task.Run(() =>
            {
                try
                {
                    var allPipes = Directory.GetFiles(@"\\.\pipe\");
                    foreach (var fullPipe in allPipes)
                    {
                        var pipeName = fullPipe.Substring(@"\\.\pipe\".Length);
                        if (!pipeName.StartsWith("verge-mihomo-", StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            using (var np = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.InOut))
                            {
                                np.Connect(1200);
                                var reqBytes = System.Text.Encoding.ASCII.GetBytes("GET /connections HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n");
                                np.Write(reqBytes, 0, reqBytes.Length);
                                using (var sr = new StreamReader(np, System.Text.Encoding.UTF8))
                                {
                                    var raw = sr.ReadToEnd();
                                    int first = raw.IndexOf('{');
                                    int last = raw.LastIndexOf('}');
                                    if (first >= 0 && last > first)
                                    {
                                        return raw.Substring(first, last - first + 1);
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                return null;
            });
        }

        private async Task<Tuple<string, string, string>> QueryOpenClashHostAsync(string host)
        {
            try
            {
                var json = await FetchConnectionsJsonAsync();
                if (string.IsNullOrEmpty(json)) return null;

                int first = json.IndexOf('{');
                int last = json.LastIndexOf('}');
                if (first < 0 || last <= first) return null;
                json = json.Substring(first, last - first + 1);

                var js = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                var root = js.Deserialize<Dictionary<string, object>>(json);
                if (root == null || !root.ContainsKey("connections")) return null;
                var conns = root["connections"] as System.Collections.ArrayList;
                if (conns == null) return null;

                for (int i = conns.Count - 1; i >= 0; i--)
                {
                    var c = conns[i] as Dictionary<string, object>;
                    if (c == null) continue;
                    var meta = c.ContainsKey("metadata") ? c["metadata"] as Dictionary<string, object> : null;
                    if (meta == null) continue;
                    var h = meta.ContainsKey("host") && meta["host"] != null ? meta["host"].ToString() : "";
                    if (string.Equals(h, host, StringComparison.OrdinalIgnoreCase))
                    {
                        string remoteDest = meta.ContainsKey("remoteDestination") && meta["remoteDestination"] != null ? meta["remoteDestination"].ToString() : "";
                        var chainsObj = c.ContainsKey("chains") ? c["chains"] as System.Collections.ArrayList : null;
                        var chainList = new List<string>();
                        if (chainsObj != null)
                        {
                            foreach (var ch in chainsObj) if (ch != null) chainList.Add(ch.ToString());
                        }
                        string node = chainList.Count > 0 ? chainList[0] : "";
                        chainList.Reverse();
                        string chainStr = string.Join(" -> ", chainList);
                        return Tuple.Create(node, chainStr, remoteDest);
                    }
                }
            }
            catch { }
            return null;
        }

        private async Task<ProbeResult> ProbeTargetAsync(TargetItem target)
        {
            var sw = Stopwatch.StartNew();
            string resolvedIp = null;

            try
            {
                var addrs = await Dns.GetHostAddressesAsync(target.Host);
                var v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                var picked = v4 ?? addrs.FirstOrDefault();
                resolvedIp = picked != null ? picked.ToString() : null;
            }
            catch { }

            string errMsg = null;
            try
            {
                var method = target.ParseCloudflareTrace ? HttpMethod.Get : HttpMethod.Head;
                using (var req = new HttpRequestMessage(method, target.Url))
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                    int code = (int)resp.StatusCode;
                    string ipOut = resolvedIp;

                    if (target.ParseCloudflareTrace)
                    {
                        var body = await resp.Content.ReadAsStringAsync();
                        foreach (var line in body.Split('\n'))
                        {
                            if (line.StartsWith("ip="))
                            {
                                ipOut = line.Substring(3).Trim();
                                break;
                            }
                        }
                    }

                    sw.Stop();
                    var oc = await QueryOpenClashHostAsync(target.Host);
                    bool ok = code > 0 && code < 500;
                    return new ProbeResult
                    {
                        Ok = ok,
                        Ip = ipOut,
                        RouterNode = oc != null ? oc.Item1 : null,
                        RouterChain = oc != null ? oc.Item2 : null,
                        RouterRemoteIp = oc != null ? oc.Item3 : null,
                        StatusCode = code,
                        ElapsedMs = sw.ElapsedMilliseconds,
                        Detail = "HTTP " + code
                    };
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                errMsg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
            }

            var ocErr = await QueryOpenClashHostAsync(target.Host);
            return new ProbeResult
            {
                Ok = false,
                Ip = resolvedIp,
                RouterNode = ocErr != null ? ocErr.Item1 : null,
                RouterChain = ocErr != null ? ocErr.Item2 : null,
                RouterRemoteIp = ocErr != null ? ocErr.Item3 : null,
                StatusCode = 0,
                ElapsedMs = sw.ElapsedMilliseconds,
                Detail = errMsg ?? "连接失败"
            };
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application();
            app.Run(new WidgetWindow());
        }
    }
}
