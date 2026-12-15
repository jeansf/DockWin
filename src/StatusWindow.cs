using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DockWin
{
    /// <summary>Pincéis, fontes e peças comuns da barra de status e das janelas que abrem dela.</summary>
    internal static class Ui
    {
        public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
        public static readonly Brush White = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF7)));
        public static readonly Brush Gray = Freeze(new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93)));
        public static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)));
        public static readonly Brush Tile = Freeze(new SolidColorBrush(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF)));
        public static readonly Brush TileHover = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        public static readonly Brush Hover = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
        public static readonly Brush Pressed = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)));
        public static readonly Brush CircleOff = Freeze(new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)));
        public static readonly Brush Clear = Freeze(new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)));

        /// <summary>O mesmo vidro escuro da prateleira do Dock.</summary>
        public static readonly Brush Glass = Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0xC8, 0x34, 0x34, 0x39), 0),
            new GradientStop(Color.FromArgb(0xDC, 0x1C, 0x1C, 0x1F), 1),
        }, new Point(0, 0), new Point(0, 1)));
        /// <summary>Vidro mais opaco das janelas que abrem por cima (texto pequeno precisa de contraste).</summary>
        public static readonly Brush Panel = Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0xF2, 0x2C, 0x2C, 0x30), 0),
            new GradientStop(Color.FromArgb(0xF5, 0x1C, 0x1C, 0x1F), 1),
        }, new Point(0, 0), new Point(0, 1)));
        public static readonly Brush Rim = Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x5A, 0xFF, 0xFF, 0xFF), 0),
            new GradientStop(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0.6),
            new GradientStop(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 1),
        }, new Point(0, 0), new Point(0, 1)));

        static T Freeze<T>(T f) where T : Freezable
        {
            f.Freeze();
            return f;
        }

        public static TextBlock Glyph(string glyph, double size, Brush? fg = null) => new()
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = size,
            Foreground = fg ?? White,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        public static TextBlock Text(string text, double size, Brush? fg = null, FontWeight? weight = null) => new()
        {
            Text = text,
            FontSize = size,
            Foreground = fg ?? White,
            FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <summary>Área clicável com realce ao passar o mouse.</summary>
        public static Border Button(UIElement content, Action onClick, double radius = 8, Thickness? padding = null)
        {
            var b = new Border
            {
                Child = content,
                CornerRadius = new CornerRadius(radius),
                Padding = padding ?? new Thickness(6),
                Background = Clear,
                Cursor = Cursors.Hand,
            };
            b.MouseEnter += (_, _) => b.Background = Hover;
            b.MouseLeave += (_, _) => b.Background = Clear;
            b.MouseLeftButtonDown += (_, e) =>
            {
                b.Background = Pressed;
                e.Handled = true;
            };
            b.MouseLeftButtonUp += (_, e) =>
            {
                b.Background = b.IsMouseOver ? Hover : Clear;
                e.Handled = true;
                onClick();
            };
            return b;
        }

        /// <summary>"ter, 15 de dez" (sem os pontos das abreviações).</summary>
        public static string ShortDate(DateTime d)
        {
            var f = CultureInfo.CurrentCulture.DateTimeFormat;
            return $"{f.GetAbbreviatedDayName(d.DayOfWeek).TrimEnd('.')}, {d.Day} de {f.GetAbbreviatedMonthName(d.Month).TrimEnd('.')}";
        }

        /// <summary>"terça-feira, 15 de dezembro de 2026".</summary>
        public static string LongDate(DateTime d) => d.ToString("D", CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// Ilha de status no canto direito da tela principal, na altura da prateleira do Dock: sino do NotchyWin, rede e
    /// volume (abre a central de controle) e relógio (abre o calendário). Janela em camadas, sem foco, como o Dock;
    /// quem a posiciona, mostra e esconde é o Dock da tela principal (<see cref="DockWindow"/>).
    /// </summary>
    internal sealed class StatusWindow : Window
    {
        const double ShadowSpace = 24, RightGap = 8;

        readonly App _app;
        readonly Settings _settings;
        internal VolumeControl? Volume { get; }
        internal MediaControl Media { get; }

        readonly Grid _root = new();
        readonly Border _shelf;
        readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly Border _bellSeg, _quickSeg, _clockSeg, _chevronSeg;
        readonly StackPanel _trayPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _chevronGlyph;
        TrayHost? _trayHost;
        TrayOverflowWindow? _overflow;
        double _segH = 40;
        readonly TextBlock _bellGlyph, _badgeText, _netGlyph, _volGlyph, _timeText, _dateText;
        readonly Border _badge;
        readonly TranslateTransform _slide = new();
        readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

        IntPtr _hwnd;
        RECT _monitor;
        int _bottomPx;
        double _scale = 1, _shelfH = 72, _bottomGap = 5;
        int _lastMinute = -1, _ticks;
        bool _hover, _menuOpen, _closing;
        double _lastWidth;
        NetInfo _net;
        (int Unread, bool Paused)? _notchy;
        ControlCenterWindow? _center;
        CalendarWindow? _calendar;

        /// <summary>A largura mudou (o Dock encolhe os ícones se não couber ao lado).</summary>
        public event Action? WidthChanged;
        /// <summary>Mouse em cima, menu ou janela aberta: o Dock não se esconde.</summary>
        public bool Busy => _hover || _menuOpen || _center != null || _calendar != null || _overflow != null
            || _trayHost != null && TrayHost.MenuOpen; // menu/painel que um app abriu pelo ícone da bandeja
        /// <summary>Largura da ilha (DIP), para o Dock deixar espaço.</summary>
        public double ShelfWidth => _shelf.ActualWidth;
        /// <summary>Borda esquerda da ilha na tela (px).</summary>
        public int LeftPx { get; private set; } = int.MaxValue;

        public StatusWindow(App app, Settings settings)
        {
            _app = app;
            _settings = settings;
            Title = "DockWin - Status";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            Left = Top = -20000;
            Width = 300;
            Height = 120;
            FontFamily = Ui.TextFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            try { Volume = new VolumeControl(Dispatcher); }
            catch (Exception ex) { Log.Error(ex); }
            Media = new MediaControl(Dispatcher);
            Media.Start();

            // sino do NotchyWin (só com ele aberto)
            _bellGlyph = Ui.Glyph("", 16);
            _badgeText = new TextBlock { FontSize = 10, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            _badge = new Border
            {
                Background = Ui.Accent,
                CornerRadius = new CornerRadius(7),
                MinWidth = 14,
                Height = 14,
                Padding = new Thickness(3, 0, 3, 0),
                Child = _badgeText,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -7, -9, 0),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            // a grade fica do tamanho do sino (centrada), para o contador encostar no sino e não no topo do botão
            var bell = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { _bellGlyph, _badge } };
            _bellSeg = Segment(bell, NotchyLink.ShowUnread);
            _bellSeg.Visibility = Visibility.Collapsed;
            _bellSeg.ToolTip = "";
            _bellSeg.ToolTipOpening += (_, _) => _bellSeg.ToolTip = _notchy is { } n
                ? (n.Paused ? "Notificações pausadas" : n.Unread == 0 ? "Nenhuma notificação não lida" : n.Unread == 1 ? "1 notificação não lida" : $"{n.Unread} notificações não lidas")
                : "NotchyWin";

            // rede + volume: abre a central de controle; a roda do mouse muda o volume
            _netGlyph = Ui.Glyph("", 16);
            _volGlyph = Ui.Glyph("", 16);
            _volGlyph.Margin = new Thickness(10, 0, 0, 0);
            var quick = new StackPanel { Orientation = Orientation.Horizontal, Children = { _netGlyph, _volGlyph } };
            _quickSeg = Segment(quick, ToggleCenter);
            _quickSeg.MouseWheel += (_, e) =>
            {
                Volume?.Nudge(e.Delta > 0 ? 0.02f : -0.02f);
                e.Handled = true;
            };
            _quickSeg.ToolTip = "";
            _quickSeg.ToolTipOpening += (_, _) => _quickSeg.ToolTip = QuickTip();

            // relógio
            _timeText = Ui.Text("", 15, Ui.White, FontWeights.Medium);
            _timeText.HorizontalAlignment = HorizontalAlignment.Right;
            _dateText = Ui.Text("", 11.5, Ui.Gray);
            _dateText.HorizontalAlignment = HorizontalAlignment.Right;
            var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _timeText, _dateText } };
            _clockSeg = Segment(clock, ToggleCalendar);
            _clockSeg.ToolTip = "";
            _clockSeg.ToolTipOpening += (_, _) => _clockSeg.ToolTip = Ui.LongDate(DateTime.Now);

            // ícones da bandeja (com a barra do Windows escondida): "^" com os outros + os escolhidos
            _chevronGlyph = Ui.Glyph("", 12, Ui.White);
            _chevronSeg = Segment(_chevronGlyph, () => ToggleOverflow(choosing: false));
            _chevronSeg.ToolTip = "Mostrar ícones ocultos";
            _chevronSeg.Visibility = Visibility.Collapsed;
            _trayPanel.Margin = new Thickness(0, 0, 2, 0);

            _row.Children.Add(_chevronSeg);
            _row.Children.Add(_trayPanel);
            _row.Children.Add(_bellSeg);
            _row.Children.Add(_quickSeg);
            _row.Children.Add(_clockSeg);

            _shelf = new Border
            {
                Background = Ui.Glass,
                BorderBrush = Ui.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 6, 0),
                Child = _row,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransform = _slide,
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 5, Direction = 270, Opacity = 0.45 },
            };
            _shelf.MouseEnter += (_, _) => _hover = true;
            _shelf.MouseLeave += (_, _) => _hover = false;
            _shelf.MouseRightButtonUp += (_, e) =>
            {
                if (TrayView.IsInside(e.OriginalSource)) return; // o menu é o do app dono do ícone
                e.Handled = true;
                ShowMenu(_bellSeg.IsMouseOver);
            };
            _shelf.SizeChanged += (_, _) => Reposition();
            _root.Children.Add(_shelf);
            Content = _root;

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, noActivate: true);
                PreviewWindow.ExcludeFromPeek(_hwnd);
                HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            };

            if (Volume != null) Volume.Changed += UpdateVolume;
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnNetworkChanged;
            _app.TrayIconsChanged += AttachTray;
            _tick.Tick += (_, _) => Tick();
            _tick.Start();
            Closed += (_, _) =>
            {
                _tick.Stop();
                _app.TrayIconsChanged -= AttachTray;
                if (_trayHost != null) _trayHost.Changed -= RebuildTray;
                _overflow?.Close();
                Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnNetworkChanged;
                _center?.Close();
                _calendar?.Close();
                Volume?.Dispose();
            };

            UpdateClock(force: true);
            UpdateVolume();
            UpdateNotchy();
            RefreshNetwork();
            AttachTray();
        }

        // ================================================================== ícones da bandeja

        /// <summary>A bandeja do app ligou ou desligou.</summary>
        void AttachTray()
        {
            if (_trayHost == _app.TrayIcons) return;
            if (_trayHost != null) _trayHost.Changed -= RebuildTray;
            _overflow?.Close();
            _trayHost = _app.TrayIcons;
            if (_trayHost != null) _trayHost.Changed += RebuildTray;
            RebuildTray();
        }

        void RebuildTray()
        {
            _trayPanel.Children.Clear();
            if (_trayHost == null)
            {
                _chevronSeg.Visibility = Visibility.Collapsed;
                return;
            }
            _chevronSeg.Visibility = Visibility.Visible;
            double size = Math.Clamp(_shelfH * 0.27, 16, 20);
            foreach (var icon in _trayHost.Pinned)
            {
                var b = TrayView.Button(icon, size, _segH);
                b.Margin = new Thickness(0.5, 0, 0.5, 0);
                _trayPanel.Children.Add(b);
            }
            // nenhum ícone oculto: o "^" fica apagado (ainda abre, para escolher)
            _chevronGlyph.Opacity = _trayHost.Unpinned.Count == 0 ? 0.45 : 1;
            Reposition();
        }

        void ToggleOverflow(bool choosing)
        {
            if (_overflow != null)
            {
                _overflow.Close();
                return;
            }
            if (_trayHost == null) return;
            _center?.Close();
            _calendar?.Close();
            _overflow = new TrayOverflowWindow(_trayHost, choosing);
            _overflow.Closed += (_, _) =>
            {
                _overflow = null;
                _chevronSeg.Background = Ui.Clear;
            };
            OpenFlyout(_overflow, _chevronSeg, TrayOverflowWindow.PanelWidth);
        }

        Border Segment(UIElement content, Action onClick)
        {
            var b = Ui.Button(content, onClick, radius: 10, padding: new Thickness(10, 6, 10, 6));
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(1, 0, 1, 0);
            return b;
        }

        /// <summary>Fecha de vez (o Dock da tela principal mudou ou a opção foi desligada).</summary>
        public void CloseForGood()
        {
            _closing = true;
            Close();
        }

        // ================================================================== posição (o Dock chama)

        /// <summary>Mesma altura e mesma base da prateleira do Dock, encostada no canto direito do monitor.</summary>
        public void Place(RECT monitor, int bottomPx, double scale, double shelfH, double radius, double bottomGap)
        {
            _monitor = monitor;
            _bottomPx = bottomPx;
            _scale = scale;
            _bottomGap = bottomGap;
            if (Math.Abs(_shelfH - shelfH) > 0.1 || _shelf.Height is double.NaN)
            {
                _shelfH = shelfH;
                _shelf.Height = shelfH;
                // letras e ícones acompanham o tamanho do Dock (dentro de um limite)
                double t = Math.Clamp(shelfH * 0.23, 13.5, 17);
                _timeText.FontSize = t;
                _dateText.FontSize = Math.Max(11, t * 0.78);
                double g = Math.Clamp(shelfH * 0.28, 16, 20);
                _bellGlyph.FontSize = _netGlyph.FontSize = _volGlyph.FontSize = g;
                // contador encostado no canto de cima à direita do sino (sobrepõe um pouco, como no macOS/iOS)
                _badge.Margin = new Thickness(0, -g * 0.34, -g * 0.42, 0);
                double pad = Math.Clamp(shelfH * 0.09, 4, 8);
                _shelf.Padding = new Thickness(pad, 0, pad, 0);
                _segH = Math.Max(30, shelfH - 2 * pad - 2);
                foreach (var seg in new[] { _bellSeg, _quickSeg, _clockSeg, _chevronSeg })
                {
                    seg.Height = _segH;
                    seg.Padding = new Thickness(Math.Clamp(shelfH * 0.15, 8, 12), 0, Math.Clamp(shelfH * 0.15, 8, 12), 0);
                    seg.CornerRadius = new CornerRadius(Math.Max(8, radius - pad));
                }
                _chevronSeg.Padding = new Thickness(Math.Clamp(shelfH * 0.1, 6, 9), 0, Math.Clamp(shelfH * 0.1, 6, 9), 0);
                RebuildTray();
            }
            _shelf.CornerRadius = new CornerRadius(radius);
            _shelf.Margin = new Thickness(ShadowSpace, ShadowSpace, RightGap, bottomGap);
            Reposition();
        }

        void Reposition()
        {
            if (_hwnd == IntPtr.Zero || _monitor.Width <= 0) return;
            _shelf.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = _shelf.DesiredSize.Width + ShadowSpace + RightGap;
            double h = _shelfH + ShadowSpace + _bottomGap;
            int wPx = (int)Math.Ceiling(w * _scale), hPx = (int)Math.Ceiling(h * _scale);
            int x = _monitor.Right - wPx, y = _bottomPx - hPx;
            LeftPx = x + (int)(ShadowSpace * _scale);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, wPx, hPx, Native.SWP_NOACTIVATE);
            double sw = _shelf.DesiredSize.Width;
            if (Math.Abs(sw - _lastWidth) > 2)
            {
                _lastWidth = sw;
                WidthChanged?.Invoke();
            }
        }

        /// <summary>Ocultar automaticamente: desce junto com o Dock.</summary>
        public void SetHide(double hide, bool hidden)
        {
            _slide.Y = hide;
            _shelf.IsHitTestVisible = !hidden;
            if (hidden) CloseFlyouts();
        }

        /// <summary>Some junto com o Dock (tela cheia).</summary>
        public void SetVisible(bool visible)
        {
            if (visible && !IsVisible)
            {
                Show();
                Reposition();
            }
            else if (!visible && IsVisible)
            {
                CloseFlyouts();
                Hide();
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            // WM_CLOSE de fora (instalador): quem fecha o app é o Dock
            if (!_closing && !_app.IsQuitting) e.Cancel = true;
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        // ================================================================== conteúdo

        void Tick()
        {
            UpdateClock(force: false);
            _center?.RefreshClock();
            _calendar?.RefreshClock();
            if (++_ticks % 2 == 0) UpdateNotchy();
            if (_ticks % 30 == 0) RefreshNetwork();
        }

        void UpdateClock(bool force)
        {
            var now = DateTime.Now;
            int minute = now.Hour * 60 + now.Minute;
            if (!force && minute == _lastMinute) return;
            _lastMinute = minute;
            _timeText.Text = now.ToString("t", CultureInfo.CurrentCulture);
            _dateText.Text = Ui.ShortDate(now);
            Reposition();
        }

        void UpdateVolume()
        {
            if (Volume == null || !Volume.Available)
            {
                _volGlyph.Text = "";
                _volGlyph.Opacity = 0.45;
                return;
            }
            _volGlyph.Opacity = 1;
            _volGlyph.Text = VolumeGlyph(Volume.Level, Volume.Muted);
        }

        internal static string VolumeGlyph(float level, bool muted) =>
            muted ? "" : level <= 0.005f ? "" : level < 0.34f ? "" : level < 0.67f ? "" : "";

        internal void UpdateNotchy()
        {
            var state = NotchyLink.ReadState();
            bool was = _bellSeg.Visibility == Visibility.Visible;
            _notchy = state;
            if (state is { } s)
            {
                _bellSeg.Visibility = Visibility.Visible;
                _bellGlyph.Text = s.Paused ? "" : "";
                _bellGlyph.Opacity = s.Paused ? 0.6 : 1;
                _badge.Visibility = s.Unread > 0 && !s.Paused ? Visibility.Visible : Visibility.Collapsed;
                _badgeText.Text = s.Unread > 99 ? "99+" : s.Unread.ToString(CultureInfo.InvariantCulture);
            }
            else _bellSeg.Visibility = Visibility.Collapsed;
            if (was != (_bellSeg.Visibility == Visibility.Visible)) Reposition();
            _center?.UpdateNotchy(state);
        }

        void OnNetworkChanged(object? sender) => Dispatcher.BeginInvoke(RefreshNetwork);

        async void RefreshNetwork()
        {
            try
            {
                _net = await Task.Run(Network.Read);
                _netGlyph.Text = NetGlyph(_net);
                _netGlyph.Opacity = _net.Kind == NetKind.None || !_net.Internet ? 0.45 : 1;
                _center?.UpdateNetwork(_net);
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        internal static string NetGlyph(NetInfo n) => n.Kind switch
        {
            NetKind.Wifi => n.Bars switch { <= 1 => "", 2 => "", 3 => "", _ => "" },
            NetKind.Ethernet => "",
            _ => "",
        };

        string QuickTip()
        {
            string net = _net.Kind switch
            {
                NetKind.Wifi => "Wi-Fi: " + _net.Name,
                NetKind.Ethernet => "Rede cabeada",
                _ => "Sem conexão",
            };
            if (_net.Kind != NetKind.None && !_net.Internet) net += " (sem internet)";
            if (Volume == null || !Volume.Available) return net;
            string vol = Volume.Muted ? "Som: mudo" : $"Volume: {Math.Round(Volume.Level * 100)}%";
            return $"{net}\n{vol} · {Volume.DeviceName}";
        }

        // ================================================================== janelas que abrem por cima

        void ToggleCenter()
        {
            if (_center != null)
            {
                _center.Close();
                return;
            }
            _calendar?.Close();
            _overflow?.Close();
            _center = new ControlCenterWindow(_app, this);
            _center.Closed += (_, _) =>
            {
                _center = null;
                _quickSeg.Background = Ui.Clear;
            };
            _center.UpdateNetwork(_net);
            _center.UpdateNotchy(_notchy);
            OpenFlyout(_center, _quickSeg);
        }

        void ToggleCalendar()
        {
            if (_calendar != null)
            {
                _calendar.Close();
                return;
            }
            _center?.Close();
            _overflow?.Close();
            _calendar = new CalendarWindow();
            _calendar.Closed += (_, _) =>
            {
                _calendar = null;
                _clockSeg.Background = Ui.Clear;
            };
            OpenFlyout(_calendar, _clockSeg);
        }

        /// <param name="centerWidth">Largura do painel (DIP) para abrir centrado em cima de <paramref name="seg"/>; 0 = encostado na direita da ilha.</param>
        void OpenFlyout(FlyoutWindow w, Border seg, double centerWidth = 0)
        {
            if (_hwnd == IntPtr.Zero) return;
            Native.GetWindowRect(_hwnd, out var r);
            int panelRight = r.Right - (int)Math.Round(RightGap * _scale);
            if (centerWidth > 0)
            {
                try
                {
                    double cx = seg.PointToScreen(new Point(seg.ActualWidth / 2, 0)).X;
                    int right = (int)Math.Round(cx + centerWidth / 2 * _scale);
                    panelRight = Math.Min(panelRight, Math.Max(right, _monitor.Left + (int)Math.Round(centerWidth * _scale) + 8));
                }
                catch { /* fica encostado na direita */ }
            }
            int panelBottom = _bottomPx - (int)Math.Round((_shelfH + _bottomGap + 10) * _scale);
            w.ShowAt(panelRight, panelBottom, _scale);
            seg.Background = Ui.Pressed;
        }

        void CloseFlyouts()
        {
            _center?.Close();
            _calendar?.Close();
            _overflow?.Close();
        }

        void ShowMenu(bool onBell)
        {
            var menu = new ContextMenu();
            MenuItem Item(string text, Action a)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (_, _) => a();
                return mi;
            }
            if (onBell && _notchy is { } n)
            {
                menu.Items.Add(Item("Mostrar não lidas", NotchyLink.ShowUnread));
                menu.Items.Add(Item("Histórico de notificações…", NotchyLink.OpenHistory));
                menu.Items.Add(new MenuItem { Header = "Pausar notificações", IsCheckable = true, IsChecked = n.Paused });
                ((MenuItem)menu.Items[2]).Click += (_, _) =>
                {
                    NotchyLink.TogglePause();
                    Delay(400, UpdateNotchy);
                };
                menu.Items.Add(new Separator());
            }
            if (_trayHost != null)
            {
                menu.Items.Add(Item("Escolher ícones da bandeja…", () => ToggleOverflow(choosing: true)));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(Item("Configurações de som", () => Native.OpenUri("ms-settings:sound")));
            menu.Items.Add(Item("Configurações de rede", () => Native.OpenUri("ms-settings:network-status")));
            menu.Items.Add(Item("Configurações de data e hora", () => Native.OpenUri("ms-settings:dateandtime")));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Preferências do Dock…", _app.ShowPreferences));
            menu.Items.Add(Item("Ocultar o relógio e os controles", () => _app.ChangeSetting(s => s.ShowStatus = false)));
            menu.PlacementTarget = _shelf;
            menu.Placement = PlacementMode.MousePoint;
            menu.Opened += (_, _) => _menuOpen = true;
            menu.Closed += (_, _) => _menuOpen = false;
            menu.IsOpen = true;
        }

        internal void Delay(int ms, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                a();
            };
            t.Start();
        }
    }
}
