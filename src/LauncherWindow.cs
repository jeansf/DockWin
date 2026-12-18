using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DockWin
{

    /// <summary>
    /// Iniciar do DockWin: abre pelo botão Iniciar de qualquer Dock (na tela dele) e pela tecla Windows (na tela do
    /// mouse), no lugar do Iniciar do Windows, que só abre na tela principal. Pesquisa (já com o foco: é só digitar),
    /// os fixados do Iniciar do Windows e todos os apps instalados (<see cref="AppCatalog"/>, a mesma lista). A pesquisa
    /// também acha os apps pelo nome do exe/pacote ("note" → Bloco de Notas) e páginas das Configurações e do Painel de
    /// Controle (<see cref="SystemItems"/>: "Adicionar ou remover programas"…), em "Configurações" depois dos apps.
    /// Botão direito num app fixado: desafixar (fixar, o Windows só deixa pelos menus dele). Setas + Enter abrem.
    /// Rodapé: Iniciar do Windows, Explorador, Configurações e o botão de desligar.
    /// </summary>
    internal sealed class LauncherWindow : FlyoutWindow
    {
        public const double PanelWidth = 560;
        const double BodyHeight = 460;

        /// <summary>
        /// O vidro do NotchyWin (aparência "vidro" do painel dele): degradê escuro translúcido com a borda clara
        /// (<see cref="Ui.Rim"/>). Sem o acrílico (o Windows recusou), o que fica atrás atrapalharia a leitura: por isso
        /// este é bem opaco, igual ao do NotchyWin.
        /// </summary>
        static readonly Brush Glass = MakeGlass(0xD2, 0xE2);

        /// <summary>
        /// Por cima do acrílico do Windows (<see cref="FlyoutWindow"/> com <c>acrylic</c>): o mesmo degradê, bem mais
        /// transparente, para o papel de parede e as janelas aparecerem embaçados através do painel.
        /// </summary>
        static readonly Brush AcrylicGlass = MakeGlass(0x78, 0x98);

        static Brush MakeGlass(byte topAlpha, byte bottomAlpha)
        {
            var b = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(topAlpha, 0x32, 0x32, 0x37), 0),
                new GradientStop(Color.FromArgb(bottomAlpha, 0x1B, 0x1B, 0x1E), 1),
            }, new Point(0, 0), new Point(0, 1));
            b.Freeze();
            return b;
        }

        readonly TextBox _search;
        readonly TextBlock _placeholder;
        readonly ScrollViewer _scroll;
        readonly StackPanel _body;
        readonly CancellationTokenSource _cts = new();
        /// <summary>Imagens de cada app na lista atual (um fixado aparece duas vezes: em cima e em "Todos os apps").</summary>
        readonly Dictionary<AppEntry, List<Image>> _images = new();
        /// <summary>Linhas que o teclado percorre (as da lista atual), com a ação de abrir.</summary>
        readonly List<(Border Row, Action Open)> _rows = new();
        int _sel = -1;
        IReadOnlyList<AppEntry> _apps = Array.Empty<AppEntry>();
        readonly bool _showRecent;

        /// <summary>Fixados: grade de colunas fixas, como no Iniciar do Windows 11.</summary>
        const int PinColumns = 6;
        const double PinIcon = 36;

        /// <param name="showRecent">Seção "Adicionados recentemente" (opção <c>iniciarRecentes</c>).</param>
        public LauncherWindow(bool showRecent = true) : base(PanelWidth, acrylic: true)
        {
            _showRecent = showRecent;
            Title = "DockWin - Iniciar";

            // ----- pesquisa
            _search = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Ui.White,
                CaretBrush = Ui.White,
                SelectionBrush = Ui.Accent,
                FontSize = 14,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0),
            };
            _placeholder = Ui.Text("Pesquisar apps e configurações", 14, Ui.Gray);
            _placeholder.IsHitTestVisible = false;
            _placeholder.Margin = new Thickness(3, 0, 0, 0);
            var glass = Ui.Glyph("", 14, Ui.Gray);
            glass.Margin = new Thickness(0, 0, 10, 0);
            var searchGrid = new Grid();
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(_placeholder, 1);
            Grid.SetColumn(_search, 1);
            searchGrid.Children.Add(glass);
            searchGrid.Children.Add(_placeholder);
            searchGrid.Children.Add(_search);
            var searchBox = new Border
            {
                Background = Ui.Tile,
                BorderBrush = Ui.Rim,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Child = searchGrid,
            };
            _search.TextChanged += (_, _) =>
            {
                _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Fill();
            };

            // ----- corpo (fixados + todos os apps, ou resultados da pesquisa)
            _body = new StackPanel();
            _scroll = new ScrollViewer
            {
                Content = _body,
                Height = BodyHeight,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };

            // ----- rodapé
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            var windowsStart = Link("Iniciar do Windows", () =>
            {
                SafeClose();
                Native.PressWinKey();
            });
            windowsStart.ToolTip = "Abre o Iniciar do Windows (na tela principal)";
            DockPanel.SetDock(windowsStart, Dock.Left);
            footer.Children.Add(windowsStart);
            Border? power = null;
            power = FooterButton("", "Desligar, reiniciar…", () => ShowPowerMenu(power!), close: false);
            foreach (var b in new[]
            {
                power,
                FooterButton("", "Configurações", () => Native.OpenUri("ms-settings:")),
                FooterButton("", "Explorador de Arquivos", () => Native.Run("explorer.exe", "")),
            })
            {
                DockPanel.SetDock(b, Dock.Right);
                footer.Children.Add(b);
            }

            Panel.Background = Glass;
            Panel.Padding = new Thickness(14);

            var root = new StackPanel();
            root.Children.Add(searchBox);
            root.Children.Add(_scroll);
            root.Children.Add(footer);
            Panel.Child = root;

            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (_, _) =>
            {
                _search.Focus();
                Keyboard.Focus(_search);
            };
            Activated += (_, _) => Keyboard.Focus(_search);
            Closed += (_, _) => _cts.Cancel();

            _apps = (IReadOnlyList<AppEntry>?)AppCatalog.Cached ?? Array.Empty<AppEntry>();
            Fill();
            // relê em segundo plano (app instalado/removido desde a última vez)
            LoadApps();
        }


        /// <summary>Modo --captura: mostra fora da tela, já com a lista, e salva a imagem depois que os ícones chegam.</summary>
        internal void Capture(string file, string search, Action done)
        {
            Left = -20000;
            Top = -20000;
            Panel.BeginAnimation(OpacityProperty, null);
            Panel.Opacity = 1;
            Show();
            _search.Text = search;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try
                {
                    UpdateLayout();
                    double dpi = VisualTreeHelper.GetDpi(this).PixelsPerInchX * 2, k = dpi / 96.0;
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(ActualWidth * k), (int)Math.Ceiling(ActualHeight * k), dpi, dpi, PixelFormats.Pbgra32);
                    bmp.Render(this);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = File.Create(file)) enc.Save(fs);
                }
                finally
                {
                    Close();
                    done();
                }
            };
            t.Start();
        }

        // ================================================================== vidro

        /// <summary>Com o acrílico do Windows atrás, o degradê bem mais transparente; sem ele, o opaco do NotchyWin.</summary>
        protected override void AcrylicApplied(bool ok) => Panel.Background = ok ? AcrylicGlass : Glass;

        async void LoadApps()
        {
            var list = await AppCatalog.LoadAsync(TimeSpan.FromSeconds(5)); // fixou algo pelo Windows: aparece já
            if (_cts.IsCancellationRequested) return;
            static string Sig(AppEntry a) => a.Id + a.StartPinned + a.Added.Ticks;
            bool changed = list.Count != _apps.Count || !list.Select(Sig).SequenceEqual(_apps.Select(Sig));
            _apps = list;
            if (changed) Fill();
        }

        // ================================================================== lista

        void Fill()
        {
            _body.Children.Clear();
            _rows.Clear();
            _images.Clear();
            _sel = -1;
            string q = _search.Text;
            var shown = new List<AppEntry>();
            if (q.Trim().Length > 0)
            {
                var found = AppCatalog.Find(_apps, q);
                var system = SystemItems.Find(q, _apps);
                if (found.Count == 0 && system.Count == 0)
                {
                    var none = Ui.Text("Nada encontrado para “" + q.Trim() + "”.", 13, Ui.Gray);
                    none.Margin = new Thickness(8, 12, 8, 0);
                    _body.Children.Add(none);
                }
                if (found.Count > 0 && system.Count > 0) _body.Children.Add(Header("Apps", top: 0));
                foreach (var a in found)
                {
                    _body.Children.Add(AppRow(a));
                    shown.Add(a);
                }
                if (system.Count > 0)
                {
                    _body.Children.Add(Header("Configurações", top: found.Count > 0 ? 12 : 0));
                    foreach (var s in system) _body.Children.Add(SystemRow(s));
                }
                Select(_rows.Count > 0 ? 0 : -1);
            }
            else
            {
                // os fixados do Iniciar do Windows (a ordem dele não dá para ler: alfabética)
                var pins = _apps.Where(a => a.StartPinned).ToList();
                if (pins.Count > 0)
                {
                    _body.Children.Add(Header("Fixados", top: 0));
                    // colunas iguais: os ícones ficam alinhados em linhas e colunas, com o mesmo espaço entre eles
                    var grid = new UniformGrid { Columns = PinColumns, Margin = new Thickness(0, 0, 0, 2) };
                    foreach (var p in pins)
                    {
                        grid.Children.Add(PinTile(p));
                        shown.Add(p);
                    }
                    _body.Children.Add(grid);
                }
                var recent = _showRecent ? AppCatalog.Recent(_apps) : new List<AppEntry>();
                if (recent.Count > 0)
                {
                    _body.Children.Add(Header("Adicionados recentemente", top: pins.Count > 0 ? 14 : 0));
                    foreach (var a in recent)
                    {
                        _body.Children.Add(AppRow(a, RecentText(a.Added)));
                        shown.Add(a);
                    }
                }
                _body.Children.Add(Header("Todos os apps", top: pins.Count > 0 || recent.Count > 0 ? 14 : 0));
                if (_apps.Count == 0)
                {
                    var wait = Ui.Text("Carregando os apps…", 13, Ui.Gray);
                    wait.Margin = new Thickness(8, 6, 8, 0);
                    _body.Children.Add(wait);
                }
                string letter = "";
                foreach (var a in _apps)
                {
                    string l = Letter(a);
                    if (l != letter)
                    {
                        letter = l;
                        var h = Ui.Text(l, 12, Ui.Accent, FontWeights.SemiBold);
                        h.Margin = new Thickness(10, 8, 0, 2);
                        _body.Children.Add(h);
                    }
                    _body.Children.Add(AppRow(a));
                    shown.Add(a);
                }
            }
            _scroll.ScrollToTop();
            AppCatalog.LoadIcons(shown, Dispatcher, e =>
            {
                if (_images.TryGetValue(e, out var imgs))
                    foreach (var img in imgs) img.Source = e.Icon;
            }, _cts.Token);
        }

        static string Letter(AppEntry a)
        {
            string n = AppCatalog.Normalize(a.Name);
            char c = n.Length > 0 ? char.ToUpperInvariant(n[0]) : '#';
            return c >= 'A' && c <= 'Z' ? c.ToString() : "#";
        }

        static TextBlock Header(string text, double top)
        {
            var t = Ui.Text(text, 13, Ui.White, FontWeights.SemiBold);
            t.Margin = new Thickness(8, top, 0, 6);
            return t;
        }

        /// <summary>"Hoje", "Ontem", "Há 3 dias"… (embaixo do nome, em "Adicionados recentemente").</summary>
        static string RecentText(DateTime when)
        {
            int days = (DateTime.Today - when.Date).Days;
            return days <= 0 ? "Hoje" : days == 1 ? "Ontem" : "Há " + days + " dias";
        }

        /// <param name="detail">Segunda linha, menor e cinza (null = só o nome).</param>
        Border AppRow(AppEntry a, string? detail = null)
        {
            var img = new Image { Width = 28, Height = 28, Source = a.Icon, Margin = new Thickness(0, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            AddImage(a, img);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(img);
            if (detail == null) row.Children.Add(Ui.Text(a.Name, 13));
            else
            {
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Ui.Text(a.Name, 13));
                text.Children.Add(Ui.Text(detail, 11, Ui.Gray));
                row.Children.Add(text);
            }
            void Open() => OpenAndClose(a.Target, "", a.Name);
            var b = Ui.Button(row, Open, radius: 8, padding: new Thickness(10, 6, 10, 6));
            b.ToolTip = null;
            b.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowAppMenu(a, b);
            };
            AddRow(b, Open);
            return b;
        }

        /// <summary>Resultado das Configurações/Painel de Controle: ícone de engrenagem/ferramenta, nome e de onde vem.</summary>
        Border SystemRow(SystemItem s)
        {
            var icon = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = Ui.Tile,
                Margin = new Thickness(0, 0, 12, 0),
                Child = Ui.Glyph(s.IsSettings ? "\uE713" : "\uE90F", 14),
            };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(s.Name, 13));
            text.Children.Add(Ui.Text(s.Kind, 11, Ui.Gray));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(icon);
            row.Children.Add(text);
            void Open() => OpenAndClose(s.Target, s.Args, s.Name);
            var b = Ui.Button(row, Open, radius: 8, padding: new Thickness(10, 5, 10, 5));
            b.ToolTip = null;
            AddRow(b, Open);
            return b;
        }

        void AddImage(AppEntry a, Image img)
        {
            if (!_images.TryGetValue(a, out var list)) _images[a] = list = new List<Image>();
            list.Add(img);
        }

        Border PinTile(AppEntry p)
        {
            var img = new Image { Width = PinIcon, Height = PinIcon, Source = p.Icon, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            AddImage(p, img);
            // nome em no máximo 2 linhas (com reticências), na mesma altura em todos: os ícones ficam alinhados
            var name = Ui.Text(p.Name, 11.5);
            name.HorizontalAlignment = HorizontalAlignment.Stretch;
            name.TextAlignment = TextAlignment.Center;
            name.TextWrapping = TextWrapping.WrapWithOverflow; // não quebra no meio da palavra ("Configuraçõe/s")
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            name.LineHeight = 15;
            name.Height = 30;
            name.Margin = new Thickness(0, 7, 0, 0);
            var stack = new StackPanel();
            stack.Children.Add(img);
            stack.Children.Add(name);
            var b = Ui.Button(stack, () => OpenAndClose(p.Target, "", p.Name), radius: 8, padding: new Thickness(4, 10, 4, 6));
            b.Margin = new Thickness(2);
            b.ToolTip = p.Name;
            b.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowAppMenu(p, b);
            };
            return b;
        }

        /// <summary>Botão direito num app: abrir; num fixado, desafixar (muda no Iniciar do Windows também).</summary>
        void ShowAppMenu(AppEntry a, FrameworkElement anchor)
        {
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "Abrir" };
            open.Click += (_, _) => OpenAndClose(a.Target, "", a.Name);
            menu.Items.Add(open);
            // fixar não dá: o Windows recusa fixar no Iniciar por programa (só pelos menus dele). Desafixar, tenta.
            if (a.StartPinned)
            {
                var unpin = new MenuItem { Header = "Desafixar do Iniciar" };
                unpin.Click += (_, _) => AppCatalog.SetStartPinned(a, false, Dispatcher, ok =>
                {
                    if (ok && !_cts.IsCancellationRequested) Fill();
                    else if (!ok) (Application.Current as App)?.Notify("Iniciar", "O Windows não deixou desafixar " + a.Name + ". Desafixe pelo Iniciar do Windows.");
                });
                menu.Items.Add(unpin);
            }
            var where = new MenuItem { Header = "Fixar e desafixar: pelo Iniciar do Windows", IsEnabled = false };
            if (!a.StartPinned) menu.Items.Add(where);
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        void AddRow(Border b, Action open)
        {
            int index = _rows.Count;
            _rows.Add((b, open));
            b.MouseEnter += (_, _) => _sel = index;
        }

        void Select(int index)
        {
            if (_sel >= 0 && _sel < _rows.Count) _rows[_sel].Row.Background = Ui.Clear;
            _sel = index;
            if (_sel < 0 || _sel >= _rows.Count) return;
            var row = _rows[_sel].Row;
            row.Background = Ui.Hover;
            row.BringIntoView();
        }

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down:
                    if (_rows.Count > 0) Select(Math.Min(_rows.Count - 1, _sel + 1));
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (_rows.Count > 0) Select(Math.Max(0, _sel - 1));
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (_sel >= 0 && _sel < _rows.Count) _rows[_sel].Open();
                    else if (_rows.Count > 0) _rows[0].Open();
                    e.Handled = true;
                    break;
                default:
                    // digitou com o foco noutro lugar (depois de clicar na lista): volta para a pesquisa
                    if (!_search.IsKeyboardFocused && e.Key != Key.Escape && e.Key != Key.Tab) Keyboard.Focus(_search);
                    break;
            }
        }

        // ================================================================== ações

        void OpenAndClose(string target, string args, string name)
        {
            SafeClose();
            Open(target, args, name);
        }

        /// <summary>Abre um app (exe, atalho ou <c>shell:AppsFolder\id</c>), como o clique num ícone do Dock.</summary>
        public static void Open(string target, string args, string name)
        {
            if (target.Length == 0) return;
            try
            {
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
                else
                {
                    var psi = new ProcessStartInfo(target, args) { UseShellExecute = true };
                    string? dir = Path.GetDirectoryName(target);
                    if (File.Exists(target) && !string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                    Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                (Application.Current as App)?.Notify("Não foi possível abrir", name + ": " + ex.Message);
            }
        }

        Border FooterButton(string glyph, string tip, Action onClick, bool close = true)
        {
            var b = Ui.Button(Ui.Glyph(glyph, 15), () =>
            {
                if (close) SafeClose();
                onClick();
            }, radius: 8, padding: new Thickness(9, 7, 9, 7));
            b.ToolTip = tip;
            b.Margin = new Thickness(4, 0, 0, 0);
            return b;
        }

        [DllImport("user32.dll")] static extern bool LockWorkStation();
        [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

        void ShowPowerMenu(FrameworkElement anchor)
        {
            var menu = new ContextMenu();
            void Add(string text, Action a)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (_, _) =>
                {
                    SafeClose();
                    try { a(); }
                    catch (Exception ex) { Log.Error(ex); }
                };
                menu.Items.Add(mi);
            }
            Add("Bloquear", () => LockWorkStation());
            Add("Suspender", () => SetSuspendState(false, false, false));
            menu.Items.Add(new Separator());
            Add("Reiniciar", () => Native.Run("shutdown.exe", "/r /t 0"));
            Add("Desligar", () => Native.Run("shutdown.exe", "/s /t 0"));
            menu.Items.Add(new Separator());
            Add("Sair da conta", () => Native.Run("shutdown.exe", "/l"));
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }
    }
}
