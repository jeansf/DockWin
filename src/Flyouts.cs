using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Windows.Devices.Radios;
using MsTray = ManagedShell.WindowsTray;

namespace DockWin
{
    /// <summary>
    /// Janela que abre por cima da ilha de status (central de controle, calendário). Ao contrário do Dock, recebe o
    /// foco (teclado, Esc) e fecha quando perde o foco, como os painéis do Windows.
    /// </summary>
    internal abstract class FlyoutWindow : Window
    {
        const double Shadow = 22;
        /// <summary>Raio dos cantos que o Windows 11 dá a uma janela com DWMWCP_ROUND.</summary>
        protected const double AcrylicRadius = 8;
        /// <summary>Margem em volta do painel (onde a sombra é desenhada); 0 na janela de acrílico.</summary>
        readonly double _pad;
        readonly bool _acrylic;
        protected readonly Border Panel;
        readonly TranslateTransform _enter = new();
        IntPtr _hwnd;
        int _rightPx, _bottomPx;
        double _scale = 1;
        bool _closing;

        /// <param name="acrylic">
        /// true = janela comum (não em camadas) com o acrílico do DWM atrás, cantos arredondados e sombra do próprio
        /// Windows 11 (como a <see cref="PreviewWindow"/>). Janela em camadas não tem o acrílico; com o
        /// <c>ACCENT_ENABLE_BLURBEHIND</c> o desfoque cobre a janela inteira e, nem com <c>SetWindowRgn</c>, respeita os
        /// cantos arredondados (ficavam cantos quadrados embaçados atrás do painel).
        /// </param>
        protected FlyoutWindow(double width, bool acrylic = false)
        {
            _acrylic = acrylic;
            _pad = acrylic ? 0 : Shadow;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = !acrylic;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.Height;
            Width = width + 2 * _pad;
            Left = Top = -20000;
            FontFamily = Ui.TextFont;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            Panel = new Border
            {
                Margin = new Thickness(_pad),
                CornerRadius = new CornerRadius(acrylic ? AcrylicRadius : 16),
                Background = Ui.Panel,
                BorderBrush = Ui.Rim,
                BorderThickness = new Thickness(acrylic ? 0 : 1), // no acrílico, a borda é a do Windows
                Padding = new Thickness(12),
                Opacity = 0,
                RenderTransform = _enter,
                Effect = acrylic ? null : new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = 270, Opacity = 0.5 },
            };
            Content = Panel;

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, noActivate: false);
                PreviewWindow.ExcludeFromPeek(_hwnd);
                if (_acrylic) ApplyAcrylic();
            };
            SizeChanged += (_, _) => Place();
            Deactivated += (_, _) =>
            {
                if (KeepOpenOnDeactivate()) return;
                SafeClose();
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) SafeClose();
            };
        }

        /// <summary>Perdeu o foco: true = continua aberta (quem decide fechar depois é a própria janela).</summary>
        protected virtual bool KeepOpenOnDeactivate() => false;

        protected void SafeClose()
        {
            if (_closing) return;
            _closing = true;
            Dispatcher.BeginInvoke(Close);
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            _closing = true;
            base.OnClosing(e);
        }

        /// <summary>Abre com a borda direita do painel em <paramref name="rightPx"/> e a de baixo em <paramref name="bottomPx"/>.</summary>
        /// <param name="activate">false = abre sem pegar o foco (arrastando um ícone; <see cref="ActivateNow"/> depois).</param>
        public void ShowAt(int rightPx, int bottomPx, double scale, bool activate = true)
        {
            _rightPx = rightPx;
            _bottomPx = bottomPx;
            _scale = scale;
            if (!activate) ShowActivated = false;
            Show();
            Place();
            if (activate) ActivateNow();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)));
            // no acrílico o fundo é a janela: o conteúdo descendo sairia dela (e deixaria uma faixa vazia em cima)
            if (!_acrylic) _enter.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }

        /// <summary>Muda a largura do painel (o canto de baixo à direita fica parado).</summary>
        protected void SetPanelWidth(double width) => Width = width + 2 * _pad;

        [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        /// <summary>
        /// Acrílico do Windows 11 atrás da janela inteira (quadro estendido + <c>DWMWA_SYSTEMBACKDROP_TYPE</c>), tema
        /// escuro e cantos arredondados pelo DWM. Avisa o resultado em <see cref="AcrylicApplied"/>.
        /// </summary>
        void ApplyAcrylic()
        {
            try
            {
                var src = HwndSource.FromHwnd(_hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref m);
                int Set(int attr, int value) => DwmSetWindowAttribute(_hwnd, attr, ref value, sizeof(int));
                Set(20, 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
                Set(33, 2); // DWMWA_WINDOW_CORNER_PREFERENCE = arredondado
                int hr = Set(38, 3); // DWMWA_SYSTEMBACKDROP_TYPE = acrílico (janela transitória)
                AcrylicApplied(hr == 0);
                if (hr != 0) Log.Info($"Painel: o Windows recusou o acrílico (0x{hr:X8})");
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                AcrylicApplied(false);
            }
        }

        /// <summary>Resultado do acrílico (true = o Windows aceitou): a janela escolhe o fundo do painel.</summary>
        protected virtual void AcrylicApplied(bool ok) { }

        /// <summary>Pega o foco (e passa a fechar quando perdê-lo).</summary>
        public void ActivateNow()
        {
            Activate();
            if (_hwnd != IntPtr.Zero) Native.Activate(_hwnd);
        }

        void Place()
        {
            if (_hwnd == IntPtr.Zero || _rightPx == 0) return;
            int w = (int)Math.Ceiling(ActualWidth * _scale), h = (int)Math.Ceiling(ActualHeight * _scale);
            int s = (int)Math.Round(_pad * _scale);
            // menu de um app da bandeja aberto (no "^"): não passa por cima dele ao mudar de tamanho
            uint keepZ = IsVisible && TrayHost.MenuOpen ? Native.SWP_NOZORDER : 0;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _rightPx + s - w, _bottomPx + s - h, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | keepZ);
        }

        /// <summary>Chamado a cada segundo pela ilha.</summary>
        public virtual void RefreshClock() { }

        // ----- peças

        protected static Border Card(UIElement child, double top = 8) => new()
        {
            Background = Ui.Tile,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, top, 0, 0),
            Child = child,
        };

        protected Slider NewSlider()
        {
            var s = new Slider { Minimum = 0, Maximum = 100, LargeChange = 10, SmallChange = 2 };
            if (TryFindResource("Slider") is Style st) s.Style = st;
            return s;
        }

        protected static Border Link(string text, Action onClick)
        {
            var t = Ui.Text(text, 12, Ui.Gray);
            var b = Ui.Button(t, onClick, radius: 6, padding: new Thickness(8, 4, 8, 4));
            b.MouseEnter += (_, _) => t.Foreground = Ui.White;
            b.MouseLeave += (_, _) => t.Foreground = Ui.Gray;
            return b;
        }
    }

    /// <summary>Um botão grande da central de controle (Wi-Fi, Bluetooth…): círculo azul quando ligado.</summary>
    internal sealed class QuickTile
    {
        public readonly Border Root;
        readonly Border _circle;
        readonly TextBlock _glyph, _title, _sub;

        public QuickTile(string glyph, string title, Action onClick, Action? onRight)
        {
            _glyph = Ui.Glyph(glyph, 15);
            _circle = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Ui.CircleOff, Child = _glyph };
            _title = Ui.Text(title, 12.5, Ui.White, FontWeights.SemiBold);
            _sub = Ui.Text("", 11, Ui.Gray);
            var texts = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _title, _sub } };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(_circle);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            Root = new Border
            {
                Background = Ui.Tile,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8),
                Margin = new Thickness(3),
                Cursor = Cursors.Hand,
                Child = grid,
            };
            Root.MouseEnter += (_, _) => Root.Background = Ui.TileHover;
            Root.MouseLeave += (_, _) => Root.Background = Ui.Tile;
            Root.MouseLeftButtonUp += (_, _) => onClick();
            if (onRight != null)
            {
                Root.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    onRight();
                };
            }
        }

        public void Set(bool on, string sub, string? glyph = null, string? title = null)
        {
            _circle.Background = on ? Ui.Accent : Ui.CircleOff;
            _sub.Text = sub;
            if (glyph != null) _glyph.Text = glyph;
            if (title != null) _title.Text = title;
        }
    }

    /// <summary>
    /// Central de controle: rede/Wi-Fi, Bluetooth, "não perturbe" do NotchyWin, luz noturna, brilho de cada monitor
    /// (DDC/CI), volume com troca de saída e o que está tocando.
    /// </summary>
    internal sealed class ControlCenterWindow : FlyoutWindow
    {
        readonly App _app;
        readonly StatusWindow _status;
        readonly VolumeControl? _volume;
        readonly MediaControl _media;

        readonly UniformGrid _tiles = new() { Columns = 2, Margin = new Thickness(-3, -3, -3, 0) };
        readonly QuickTile _netTile, _btTile, _dndTile, _nightTile;
        Radio? _wifi, _bt;
        NetInfo _net;

        readonly StackPanel _brightRows = new();
        readonly TextBlock _brightNote = Ui.Text("Lendo os monitores…", 11.5, Ui.Gray);
        readonly TextBlock _brightChevron = Ui.Glyph("", 9, Ui.Gray);
        Border? _brightToggle;
        List<BrightnessTarget> _brightTargets = new();
        /// <summary>Brilho "por tela" (um controle por monitor). Padrão: colapsado, um controle para todas.</summary>
        static bool _brightExpanded;

        readonly Slider _volSlider;
        readonly TextBlock _volGlyph = Ui.Glyph("", 15), _volPct = Ui.Text("", 11.5, Ui.Gray), _devName = Ui.Text("", 11.5, Ui.Gray);
        readonly StackPanel _devices = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        bool _updating;

        readonly Border _mediaCard;
        readonly Image _cover = new() { Width = 46, Height = 46, Stretch = Stretch.UniformToFill };
        readonly Border _coverBox;
        readonly TextBlock _mediaTitle = Ui.Text("", 13, Ui.White, FontWeights.SemiBold), _mediaSub = Ui.Text("", 11.5, Ui.Gray);
        readonly TextBlock _playGlyph = Ui.Glyph("", 16);

        public ControlCenterWindow(App app, StatusWindow status) : base(330)
        {
            _app = app;
            _status = status;
            _volume = status.Volume;
            _media = status.Media;
            Title = "DockWin - Central de controle";

            var stack = new StackPanel();

            // ----- botões grandes
            _netTile = new QuickTile("", "Rede", ToggleWifi, () => Native.OpenUri(_wifi != null ? "ms-settings:network-wifi" : "ms-settings:network-status"));
            _btTile = new QuickTile("", "Bluetooth", ToggleBluetooth, () => Native.OpenUri("ms-settings:bluetooth"));
            _dndTile = new QuickTile("", "Não perturbe", ToggleNotchy, NotchyLink.OpenHistory);
            _nightTile = new QuickTile("", "Luz noturna", () => Open("ms-settings:nightlight"), null);
            _nightTile.Set(false, "Configurações");
            _btTile.Root.Visibility = Visibility.Collapsed;
            _dndTile.Root.Visibility = Visibility.Collapsed;
            _tiles.Children.Add(_netTile.Root);
            _tiles.Children.Add(_btTile.Root);
            _tiles.Children.Add(_dndTile.Root);
            _tiles.Children.Add(_nightTile.Root);
            stack.Children.Add(_tiles);
            LoadRadios();

            // ----- brilho
            var brightHead = new DockPanel { LastChildFill = false };
            brightHead.Children.Add(Ui.Text("Brilho", 12, Ui.Gray));
            _brightChevron.Margin = new Thickness(5, 1, 0, 0);
            _brightToggle = Ui.Button(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Ui.Text("Por tela", 11.5, Ui.Gray), _brightChevron },
            }, () =>
            {
                _brightExpanded = !_brightExpanded;
                BuildBrightness();
            }, radius: 6, padding: new Thickness(6, 2, 4, 2));
            _brightToggle.ToolTip = "Ajustar o brilho de cada tela separado";
            _brightToggle.Visibility = Visibility.Collapsed; // só com mais de um monitor
            DockPanel.SetDock(_brightToggle, Dock.Right);
            brightHead.Children.Add(_brightToggle);
            _brightNote.TextWrapping = TextWrapping.Wrap;
            _brightNote.TextTrimming = TextTrimming.None;
            _brightNote.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(Card(new StackPanel { Children = { brightHead, _brightRows, _brightNote } }));
            LoadBrightness();

            // ----- som
            var soundHead = new DockPanel { LastChildFill = false };
            soundHead.Children.Add(Ui.Text("Som", 12, Ui.Gray));
            var devBtn = Ui.Button(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _devName, Ui.Glyph("", 9, Ui.Gray) },
            }, ToggleDevices, radius: 6, padding: new Thickness(6, 2, 4, 2));
            ((TextBlock)((StackPanel)devBtn.Child).Children[1]).Margin = new Thickness(5, 1, 0, 0);
            _devName.MaxWidth = 190;
            DockPanel.SetDock(devBtn, Dock.Right);
            soundHead.Children.Add(devBtn);

            _volSlider = NewSlider();
            _volSlider.ValueChanged += (_, e) =>
            {
                if (_updating || _volume == null) return;
                if (_volume.Muted && e.NewValue > 0) _volume.Muted = false;
                _volume.Level = (float)(e.NewValue / 100);
            };
            var muteBtn = Ui.Button(_volGlyph, () =>
            {
                if (_volume != null) _volume.Muted = !_volume.Muted;
            }, radius: 8, padding: new Thickness(5));
            var volRow = new Grid { Margin = new Thickness(-5, 4, 0, 0) };
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volRow.ColumnDefinitions.Add(new ColumnDefinition());
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            _volSlider.Margin = new Thickness(6, 0, 6, 0);
            _volPct.HorizontalAlignment = HorizontalAlignment.Right;
            volRow.Children.Add(muteBtn);
            Grid.SetColumn(_volSlider, 1);
            volRow.Children.Add(_volSlider);
            Grid.SetColumn(_volPct, 2);
            volRow.Children.Add(_volPct);
            stack.Children.Add(Card(new StackPanel { Children = { soundHead, volRow, _devices } }));
            if (_volume != null) _volume.Changed += UpdateVolume;
            UpdateVolume();

            // ----- tocando agora
            _coverBox = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new CornerRadius(8),
                Background = Ui.CircleOff,
                Child = Ui.Glyph("", 18, Ui.Gray),
            };
            var texts = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _mediaTitle, _mediaSub } };
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    Ui.Button(Ui.Glyph("", 13), _media.Previous, radius: 8, padding: new Thickness(7)),
                    Ui.Button(_playGlyph, _media.PlayPause, radius: 8, padding: new Thickness(7)),
                    Ui.Button(Ui.Glyph("", 13), _media.Next, radius: 8, padding: new Thickness(7)),
                },
            };
            var mediaGrid = new Grid();
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition());
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mediaGrid.Children.Add(_coverBox);
            Grid.SetColumn(texts, 1);
            mediaGrid.Children.Add(texts);
            Grid.SetColumn(buttons, 2);
            mediaGrid.Children.Add(buttons);
            _mediaCard = Card(mediaGrid);
            stack.Children.Add(_mediaCard);
            _media.Changed += UpdateMedia;
            UpdateMedia();

            // ----- rodapé
            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, -4, -4) };
            foot.Children.Add(Link("Configurações", () => Open("ms-settings:")));
            foot.Children.Add(Link("Preferências do Dock", () =>
            {
                Close();
                _app.ShowPreferences();
            }));
            stack.Children.Add(foot);

            Panel.Child = stack;
            Closed += (_, _) =>
            {
                if (_volume != null) _volume.Changed -= UpdateVolume;
                _media.Changed -= UpdateMedia;
                if (_wifi != null) _wifi.StateChanged -= OnRadioChanged;
                if (_bt != null) _bt.StateChanged -= OnRadioChanged;
            };
        }

        void Open(string uri)
        {
            Close();
            Native.OpenUri(uri);
        }

        // ----- rede e rádios

        async void LoadRadios()
        {
            (_wifi, _bt) = await Radios.GetAsync();
            if (_wifi != null) _wifi.StateChanged += OnRadioChanged;
            if (_bt != null) _bt.StateChanged += OnRadioChanged;
            UpdateRadios();
        }

        void OnRadioChanged(Radio sender, object args) => Dispatcher.BeginInvoke(UpdateRadios);

        public void UpdateNetwork(NetInfo net)
        {
            _net = net;
            UpdateRadios();
        }

        void UpdateRadios()
        {
            if (_wifi != null)
            {
                bool on = _wifi.State == RadioState.On;
                string sub = !on ? "Desligado" : _net.Kind == NetKind.Wifi ? _net.Name : _net.Kind == NetKind.Ethernet ? "Usando o cabo" : "Não conectado";
                _netTile.Set(on, sub, on && _net.Kind == NetKind.Wifi ? StatusWindow.NetGlyph(_net) : "", "Wi-Fi");
            }
            else
            {
                string sub = _net.Kind switch
                {
                    NetKind.Ethernet => _net.Internet ? "Conectado" : "Sem internet",
                    NetKind.Wifi => _net.Name,
                    _ => "Desconectado",
                };
                _netTile.Set(_net.Kind != NetKind.None && _net.Internet, sub, StatusWindow.NetGlyph(_net), "Rede");
            }
            if (_bt != null)
            {
                _btTile.Root.Visibility = Visibility.Visible;
                _btTile.Set(_bt.State == RadioState.On, _bt.State == RadioState.On ? "Ligado" : "Desligado");
            }
        }

        async void ToggleWifi()
        {
            if (_wifi == null)
            {
                Open("ms-settings:network-status");
                return;
            }
            await Radios.SetAsync(_wifi, _wifi.State != RadioState.On);
            UpdateRadios();
        }

        async void ToggleBluetooth()
        {
            if (_bt == null) return;
            await Radios.SetAsync(_bt, _bt.State != RadioState.On);
            UpdateRadios();
        }

        // ----- NotchyWin

        public void UpdateNotchy((int Unread, bool Paused)? state)
        {
            if (state is { } s)
            {
                _dndTile.Root.Visibility = Visibility.Visible;
                _dndTile.Set(s.Paused, s.Paused ? "Avisos pausados" : s.Unread == 0 ? "Desligado" : s.Unread == 1 ? "1 não lida" : $"{s.Unread} não lidas",
                    s.Paused ? "" : "");
            }
            else _dndTile.Root.Visibility = Visibility.Collapsed;
        }

        void ToggleNotchy()
        {
            NotchyLink.TogglePause();
            _status.Delay(400, _status.UpdateNotchy);
        }

        // ----- brilho

        async void LoadBrightness()
        {
            List<BrightnessTarget> list;
            try { list = await Task.Run(Brightness.Scan); }
            catch (Exception ex)
            {
                Log.Error(ex);
                list = new List<BrightnessTarget>();
            }
            if (!IsLoaded && !IsVisible) return;
            _brightRows.Children.Clear();
            if (list.Count == 0)
            {
                _brightNote.Text = "Nenhum monitor aceitou o ajuste pelo cabo. Ligue o DDC/CI no menu do monitor.";
                return;
            }
            _brightNote.Visibility = Visibility.Collapsed;
            _brightTargets = list;
            if (_brightToggle != null) _brightToggle.Visibility = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            BuildBrightness();
        }

        /// <summary>
        /// Colapsado: um controle só, que põe o mesmo brilho em todas as telas (começa na média). Expandido ("Por
        /// tela"): um controle para cada monitor, com o nome da tela.
        /// </summary>
        void BuildBrightness()
        {
            _brightRows.Children.Clear();
            var list = _brightTargets;
            if (list.Count == 0) return;
            bool each = _brightExpanded && list.Count > 1;
            _brightChevron.Text = each ? "" : "";
            if (!each)
            {
                int avg = (int)Math.Round(list.Average(t => t.Percent));
                _brightRows.Children.Add(BrightRow(avg, v =>
                {
                    foreach (var t in list) Brightness.Set(t, v);
                }));
                return;
            }
            foreach (var t in list)
            {
                if (t.Label.Length > 0)
                {
                    var label = Ui.Text(t.Label, 11, Ui.Gray);
                    label.Margin = new Thickness(0, 6, 0, -4);
                    _brightRows.Children.Add(label);
                }
                _brightRows.Children.Add(BrightRow(t.Percent, v => Brightness.Set(t, v)));
            }
        }

        Grid BrightRow(int percent, Action<int> set)
        {
            var slider = NewSlider();
            slider.Value = percent;
            slider.Margin = new Thickness(6, 0, 0, 0);
            slider.ValueChanged += (_, e) => set((int)Math.Round(e.NewValue));
            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = Ui.Glyph("", 15);
            icon.Width = 26;
            row.Children.Add(icon);
            Grid.SetColumn(slider, 1);
            row.Children.Add(slider);
            return row;
        }

        // ----- som

        void UpdateVolume()
        {
            _updating = true;
            try
            {
                if (_volume == null || !_volume.Available)
                {
                    _volSlider.IsEnabled = false;
                    _devName.Text = "Sem saída de som";
                    _volPct.Text = "";
                    _volGlyph.Text = "";
                    return;
                }
                _volSlider.IsEnabled = true;
                float level = _volume.Level;
                bool muted = _volume.Muted;
                _volSlider.Value = Math.Round(level * 100);
                _volPct.Text = muted ? "mudo" : $"{Math.Round(level * 100)}%";
                _volGlyph.Text = StatusWindow.VolumeGlyph(level, muted);
                _devName.Text = _volume.DeviceName;
                if (_devices.Visibility == Visibility.Visible) FillDevices();
            }
            finally { _updating = false; }
        }

        void ToggleDevices()
        {
            if (_devices.Visibility == Visibility.Visible)
            {
                _devices.Visibility = Visibility.Collapsed;
                return;
            }
            FillDevices();
            _devices.Visibility = Visibility.Visible;
        }

        void FillDevices()
        {
            _devices.Children.Clear();
            if (_volume == null) return;
            foreach (var d in _volume.Outputs().OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                bool current = d.Id == _volume.DeviceId;
                var check = Ui.Glyph(current ? "" : "", 12, Ui.Accent);
                check.Width = 22;
                var name = Ui.Text(d.Name, 12.5, Ui.White, current ? FontWeights.SemiBold : FontWeights.Normal);
                var detail = Ui.Text(d.Detail, 11, Ui.Gray);
                var texts = new StackPanel { Children = { name } };
                if (d.Detail.Length > 0 && d.Detail != d.Name) texts.Children.Add(detail);
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(check);
                Grid.SetColumn(texts, 1);
                row.Children.Add(texts);
                string id = d.Id;
                _devices.Children.Add(Ui.Button(row, () =>
                {
                    _volume.SetDefault(id);
                    _devices.Visibility = Visibility.Collapsed;
                }, radius: 8, padding: new Thickness(4, 5, 6, 5)));
            }
        }

        // ----- mídia

        void UpdateMedia()
        {
            // "Música na central" desligado nas Preferências (ou no menu da ilha): sem o cartão
            bool show = _media.HasSession && _status.Settings.ShowMediaPlayer;
            _mediaCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            _mediaTitle.Text = _media.Title;
            _mediaSub.Text = string.Join(" · ", new[] { _media.Artist, _media.Source }.Where(s => !string.IsNullOrWhiteSpace(s)));
            _playGlyph.Text = _media.Playing ? "" : "";
            if (_media.Cover != null)
            {
                _cover.Source = _media.Cover;
                _cover.Clip = new RectangleGeometry(new Rect(0, 0, 46, 46), 8, 8);
                _coverBox.Child = _cover;
                _coverBox.Background = Brushes.Transparent;
            }
            else
            {
                _coverBox.Child = Ui.Glyph("", 18, Ui.Gray);
                _coverBox.Background = Ui.CircleOff;
            }
        }
    }

    /// <summary>Calendário do relógio: hora com segundos, data por extenso e o mês (setas ou roda do mouse para trocar).</summary>
    internal sealed class CalendarWindow : FlyoutWindow
    {
        readonly TextBlock _time = Ui.Text("", 30, Ui.White, FontWeights.Light);
        readonly TextBlock _date = Ui.Text("", 12.5, Ui.Gray);
        readonly TextBlock _monthTitle = Ui.Text("", 13.5, Ui.White, FontWeights.SemiBold);
        readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };
        DateTime _month;
        DateTime _today = DateTime.Today;

        public CalendarWindow() : base(296)
        {
            Title = "DockWin - Calendário";
            _month = new DateTime(_today.Year, _today.Month, 1);
            var stack = new StackPanel();
            stack.Children.Add(_time);
            _date.Margin = new Thickness(1, 0, 0, 2);
            stack.Children.Add(_date);

            var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            nav.Children.Add(Ui.Button(Ui.Glyph("", 11), () => Move(-1), radius: 6, padding: new Thickness(7)));
            nav.Children.Add(Ui.Button(Ui.Glyph("", 11), () => Move(1), radius: 6, padding: new Thickness(7)));
            DockPanel.SetDock(nav, Dock.Right);
            head.Children.Add(nav);
            var title = Ui.Button(_monthTitle, () =>
            {
                _month = new DateTime(_today.Year, _today.Month, 1);
                Fill();
            }, radius: 6, padding: new Thickness(6, 4, 6, 4));
            title.HorizontalAlignment = HorizontalAlignment.Left;
            title.ToolTip = "Voltar para hoje";
            head.Children.Add(title);

            var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 2) };
            var f = CultureInfo.CurrentCulture.DateTimeFormat;
            for (int i = 0; i < 7; i++)
            {
                var dow = (DayOfWeek)(((int)f.FirstDayOfWeek + i) % 7);
                var t = Ui.Text(f.GetAbbreviatedDayName(dow).TrimEnd('.').Substring(0, 1).ToUpper(CultureInfo.CurrentCulture), 11, Ui.Gray);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                names.Children.Add(t);
            }
            var grid = new StackPanel { Children = { head, names, _days } };
            grid.MouseWheel += (_, e) => Move(e.Delta > 0 ? -1 : 1);
            stack.Children.Add(Card(grid, top: 10));

            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, -4, -4) };
            foot.Children.Add(Link("Configurações de data e hora", () =>
            {
                Close();
                Native.OpenUri("ms-settings:dateandtime");
            }));
            stack.Children.Add(foot);
            Panel.Child = stack;
            RefreshClock();
            Fill();
        }

        public override void RefreshClock()
        {
            var now = DateTime.Now;
            _time.Text = now.ToString("T", CultureInfo.CurrentCulture);
            string d = Ui.LongDate(now);
            _date.Text = d.Length > 0 ? char.ToUpper(d[0]) + d[1..] : d;
            if (now.Date != _today)
            {
                _today = now.Date;
                Fill();
            }
        }

        void Move(int months)
        {
            _month = _month.AddMonths(months);
            Fill();
        }

        void Fill()
        {
            var culture = CultureInfo.CurrentCulture;
            string title = _month.ToString("MMMM 'de' yyyy", culture);
            _monthTitle.Text = char.ToUpper(title[0]) + title[1..];
            _days.Children.Clear();
            int offset = ((int)_month.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
            var start = _month.AddDays(-offset);
            for (int i = 0; i < 42; i++)
            {
                var day = start.AddDays(i);
                bool inMonth = day.Month == _month.Month;
                bool today = day == _today;
                var text = Ui.Text(day.Day.ToString(culture), 12.5, today ? Brushes.White : inMonth ? Ui.White : Ui.Gray,
                    today ? FontWeights.SemiBold : FontWeights.Normal);
                text.HorizontalAlignment = HorizontalAlignment.Center;
                if (!inMonth) text.Opacity = 0.55;
                _days.Children.Add(new Border
                {
                    Width = 30,
                    Height = 30,
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(15),
                    Background = today ? Ui.Accent : Brushes.Transparent,
                    Child = text,
                });
            }
        }
    }

    /// <summary>Botão de um ícone da bandeja: repassa o mouse ao app dono do ícone (menu, janela, dica dele).</summary>
    internal static class TrayView
    {
        /// <summary>Marca dos botões de ícone (a ilha não abre o menu dela com o botão direito em cima deles).</summary>
        public const string Tag = "bandeja";

        /// <param name="host">
        /// Com a bandeja: o ícone pode ser arrastado (<see cref="TrayDrag"/>). Aí o clique esquerdo só vai para o app
        /// ao soltar, se o mouse não andou (andou: é arrasto, o app não recebe).
        /// </param>
        public static Border Button(MsTray.NotifyIcon icon, double size, double height, TrayHost? host = null)
        {
            var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(MsTray.NotifyIcon.Icon)) { Source = icon });
            double pad = Math.Clamp((height - size) / 2, 4, 8);
            var b = new Border
            {
                Child = img,
                Tag = Tag,
                Height = height,
                Padding = new Thickness(pad, 0, pad, 0),
                CornerRadius = new CornerRadius(Math.Min(10, height / 3)),
                Background = Ui.Clear,
                VerticalAlignment = VerticalAlignment.Center,
            };
            // a dica: a do app (sem a caixa vazia quando ele não tem)
            b.ToolTip = "";
            b.ToolTipOpening += (_, e) =>
            {
                string t = (icon.Title ?? "").Trim();
                if (t.Length == 0) e.Handled = true;
                else b.ToolTip = t;
            };
            b.MouseEnter += (_, _) =>
            {
                b.Background = Ui.Hover;
                Place(b, icon);
                TrayHost.MouseEnter(icon);
            };
            b.MouseLeave += (_, _) =>
            {
                b.Background = Ui.Clear;
                TrayHost.MouseLeave(icon);
            };
            Point? down = null; // botão esquerdo apertado aqui (ainda não foi para o app)
            b.MouseMove += (_, e) =>
            {
                if (down is not Point start)
                {
                    TrayHost.MouseMove(icon);
                    return;
                }
                if (TrayDrag.IsDragging(b))
                {
                    TrayDrag.Move();
                    return;
                }
                var p = e.GetPosition(b);
                if (Math.Abs(p.X - start.X) > 5 || Math.Abs(p.Y - start.Y) > 5) TrayDrag.Start(b, icon, host!);
            };
            b.MouseDown += (_, e) =>
            {
                e.Handled = true;
                b.Background = Ui.Pressed;
                Place(b, icon);
                if (host != null && e.ChangedButton == MouseButton.Left)
                {
                    down = e.GetPosition(b);
                    b.CaptureMouse();
                    return;
                }
                TrayHost.MouseDown(icon, e.ChangedButton);
            };
            b.MouseUp += (_, e) =>
            {
                e.Handled = true;
                if (down != null && e.ChangedButton == MouseButton.Left)
                {
                    down = null;
                    if (TrayDrag.IsDragging(b))
                    {
                        TrayDrag.Drop(); // refaz as filas (este botão sai)
                        if (b.IsMouseCaptured) b.ReleaseMouseCapture();
                        return;
                    }
                    if (b.IsMouseCaptured) b.ReleaseMouseCapture(); // antes do app abrir o menu dele
                    b.Background = b.IsMouseOver ? Ui.Hover : Ui.Clear;
                    TrayHost.MouseDown(icon, MouseButton.Left);
                    TrayHost.MouseUp(icon, MouseButton.Left);
                    return;
                }
                b.Background = b.IsMouseOver ? Ui.Hover : Ui.Clear;
                TrayHost.MouseUp(icon, e.ChangedButton);
            };
            b.LostMouseCapture += (_, _) =>
            {
                if (TrayDrag.IsDragging(b)) TrayDrag.Cancel();
                down = null;
            };
            return b;
        }

        /// <summary>Onde o ícone está (px da tela): o app pode abrir a janela dele ali.</summary>
        static void Place(FrameworkElement e, MsTray.NotifyIcon icon)
        {
            try
            {
                var a = e.PointToScreen(new Point(0, 0));
                var z = e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight));
                TrayHost.SetPlacement(icon, (int)a.X, (int)a.Y, (int)z.X, (int)z.Y);
            }
            catch { /* fora da tela */ }
        }

        /// <summary>O clique veio de um botão de ícone?</summary>
        public static bool IsInside(object? source)
        {
            var d = source as DependencyObject;
            while (d != null)
            {
                if (d is FrameworkElement { Tag: Tag }) return true;
                d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }
    }

    /// <summary>
    /// O "^" da ilha: os ícones da bandeja que não estão à mostra e, em "Escolher ícones", a lista de todos com uma
    /// chave para deixar à mostra na ilha.
    /// </summary>
    internal sealed class TrayOverflowWindow : FlyoutWindow
    {
        readonly TrayHost _tray;
        readonly StackPanel _stack = new();
        bool _choosing;
        TrayDrag.Target? _dropTarget;
        readonly double _radius;

        /// <summary>Largura do "Escolher ícones".</summary>
        public const double PanelWidth = 300;
        /// <summary>Lado de cada ícone na grade dos ocultos.</summary>
        const double Cell = 34;
        const double CompactPad = 5;

        /// <summary>Largura atual do painel (a grade dos ocultos acompanha quantos ícones há).</summary>
        public double CurrentWidth { get; private set; } = PanelWidth;

        /// <param name="radius">Arredondado da ilha: a grade dos ocultos usa o mesmo, como um pedaço dela.</param>
        public TrayOverflowWindow(TrayHost tray, bool choosing, double radius) : base(PanelWidth)
        {
            Title = "DockWin - Bandeja";
            _tray = tray;
            _choosing = choosing;
            _radius = Math.Max(10, radius);
            Panel.Child = _stack;
            _tray.Changed += OnTrayChanged;
            Closed += (_, _) =>
            {
                _tray.Changed -= OnTrayChanged;
                if (_dropTarget != null) TrayDrag.Unregister(_dropTarget);
            };
            Fill();
        }

        // ---- menu de um app aberto por um ícone daqui: a janela fica aberta enquanto ele estiver aberto

        System.Windows.Threading.DispatcherTimer? _menuWatch;

        protected override bool KeepOpenOnDeactivate()
        {
            if (!TrayHost.MenuOpen) return false;
            if (_menuWatch == null)
            {
                _menuWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _menuWatch.Tick += (_, _) => MenuWatchTick();
                Closed += (_, _) => _menuWatch?.Stop();
            }
            _menuWatch.Start();
            return true;
        }

        /// <summary>
        /// O menu fechou: se o app abriu uma janela de verdade (escolheu um item que abre algo), fecha também;
        /// se não (Esc, clique fora, item que não abre nada), volta a ficar com o foco e fecha ao perdê-lo, como antes.
        /// </summary>
        void MenuWatchTick()
        {
            if (TrayHost.MenuOpen || IsActive) return;
            _menuWatch?.Stop();
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && Native.IsWindowVisible(fg) && Native.GetWindowRect(fg, out var r) && r.Width > 200 && r.Height > 150)
            {
                Native.GetWindowThreadProcessId(fg, out uint pid);
                if (pid != (uint)Environment.ProcessId)
                {
                    SafeClose();
                    return;
                }
            }
            Activate();
            var h = new WindowInteropHelper(this).Handle;
            if (h != IntPtr.Zero) Native.Activate(h);
            // o Windows não devolveu o foco: sem ele, ela não fecharia ao clicar fora; fecha
            var check = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            check.Tick += (_, _) =>
            {
                check.Stop();
                if (!IsActive && !TrayHost.MenuOpen) SafeClose();
            };
            check.Start();
        }

        // escolhendo: não refaz a lista a cada chave (perderia a rolagem); a lista nova vem no "Concluído"
        void OnTrayChanged()
        {
            if (!_choosing && !TrayDrag.Active) Fill(); // arrastando: refaz no fim do arrasto
        }

        void Fill()
        {
            _stack.Children.Clear();
            if (_dropTarget != null) TrayDrag.Unregister(_dropTarget);
            _dropTarget = null;
            if (!_choosing)
            {
                FillIcons();
                return;
            }
            // "Escolher ícones": painel normal (título, lista, Concluído)
            Panel.Background = Ui.Panel;
            Panel.CornerRadius = new CornerRadius(16);
            Panel.Padding = new Thickness(12);
            CurrentWidth = PanelWidth;
            SetPanelWidth(PanelWidth);
            var head = Ui.Text("Ícones à mostra na ilha", 13, Ui.White, FontWeights.SemiBold);
            head.Margin = new Thickness(4, 0, 0, 2);
            _stack.Children.Add(head);
            FillChooser();
            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, -4, -4) };
            foot.Children.Add(Link("Concluído", () =>
            {
                _choosing = false;
                Fill();
            }));
            _stack.Children.Add(foot);
        }

        /// <summary>
        /// Os ocultos: uma grade enxuta, no mesmo vidro e arredondado da ilha (parece um pedaço dela), com a
        /// engrenagem do "Escolher ícones" no fim.
        /// </summary>
        void FillIcons()
        {
            Panel.Background = Ui.Glass;
            Panel.CornerRadius = new CornerRadius(_radius);
            Panel.Padding = new Thickness(CompactPad);
            var icons = _tray.Unpinned;
            int cols = Math.Clamp(icons.Count + 1, 4, 6);
            CurrentWidth = cols * Cell + 2 * CompactPad + 2;
            SetPanelWidth(CurrentWidth);

            if (icons.Count == 0)
            {
                // vazia: ainda é onde se solta um ícone da ilha para escondê-lo
                var none = Ui.Text("Arraste ícones da ilha para cá.", 11.5, Ui.Gray);
                none.TextTrimming = TextTrimming.None;
                none.TextWrapping = TextWrapping.Wrap;
                none.TextAlignment = TextAlignment.Center;
                none.Margin = new Thickness(4, 4, 4, 2);
                _stack.Children.Add(none);
            }
            var wrap = new WrapPanel { Width = cols * Cell, MinHeight = Cell };
            _dropTarget = new TrayDrag.Target { Panel = wrap, Pinned = false, Rebuild = () => { if (!_choosing) Fill(); } };
            TrayDrag.Register(_dropTarget);
            foreach (var i in icons)
            {
                var b = TrayView.Button(i, 18, Cell - 2, _tray);
                b.Width = Cell - 2;
                b.Padding = new Thickness(0);
                b.Margin = new Thickness(1);
                ((FrameworkElement)b.Child).HorizontalAlignment = HorizontalAlignment.Center;
                wrap.Children.Add(b);
            }

            var gear = Ui.Glyph("\uE713", 14, Ui.Gray);
            gear.HorizontalAlignment = HorizontalAlignment.Center;
            gear.VerticalAlignment = VerticalAlignment.Center;
            var choose = Ui.Button(gear, () =>
            {
                _choosing = true;
                Fill();
            }, radius: Math.Min(10, (Cell - 2) / 3), padding: new Thickness(0));
            choose.Width = choose.Height = Cell - 2;
            choose.Margin = new Thickness(1);
            choose.Tag = TrayDrag.FixedTag;
            choose.ToolTip = "Escolher ícones…";
            choose.MouseEnter += (_, _) => gear.Foreground = Ui.White;
            choose.MouseLeave += (_, _) => gear.Foreground = Ui.Gray;
            wrap.Children.Add(choose);
            _stack.Children.Add(wrap);
        }
        void FillChooser()
        {
            var note = Ui.Text("Os desligados ficam no “^”. Para mudar a ordem, arraste os ícones na ilha.", 11.5, Ui.Gray);
            note.TextTrimming = TextTrimming.None;
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(4, 0, 0, 4);
            _stack.Children.Add(note);
            var list = new StackPanel();
            // em ordem alfabética (a ordem de verdade é a da ilha e do "^", mudada arrastando os ícones)
            var icons = _tray.All.OrderBy(TrayHost.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (icons.Count == 0)
            {
                list.Children.Add(Ui.Text("Nenhum ícone na bandeja.", 12, Ui.Gray));
            }
            foreach (var i in icons) list.Children.Add(ChooserRow(i));
            var scroll = new ScrollViewer
            {
                Content = list,
                MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            _stack.Children.Add(Card(scroll, top: 4));
        }

        /// <summary>Linha da lista: ícone, nome e a chave para deixar à mostra na ilha.</summary>
        Border ChooserRow(MsTray.NotifyIcon icon)
        {
            var img = new Image { Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(MsTray.NotifyIcon.Icon)) { Source = icon });
            var name = Ui.Text(TrayHost.DisplayName(icon), 12.5);
            var sw = new CheckBox { IsChecked = _tray.IsPinned(icon), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand };
            if (TryFindResource("Switch") is Style st) sw.Style = st;
            sw.Click += (_, _) => _tray.SetPinned(icon, sw.IsChecked == true);
            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(img, Dock.Left);
            DockPanel.SetDock(sw, Dock.Right);
            row.Children.Add(img);
            row.Children.Add(sw);
            row.Children.Add(name);
            var box = new Border
            {
                Child = row,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 3, 2, 3),
                Background = Ui.Clear,
                ToolTip = string.IsNullOrEmpty(icon.Path) ? null : icon.Path,
            };
            box.MouseEnter += (_, _) => box.Background = Ui.Hover;
            box.MouseLeave += (_, _) => box.Background = Ui.Clear;
            return box;
        }
    }
}
