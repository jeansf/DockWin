using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DockWin
{
    /// <summary>
    /// Prévia das janelas de um app (como a da barra de tarefas do Windows): uma miniatura ao vivo por janela,
    /// com ícone, título e botão de fechar. As miniaturas são do DWM (DwmRegisterThumbnail): o Windows desenha
    /// a janela de verdade, atualizada, por cima desta. Por isso a janela NÃO é em camadas (miniatura do DWM
    /// não aparece em janela com AllowsTransparency); o fundo é acrílico do Windows 11 com um véu escuro.
    /// Nunca rouba o foco (WS_EX_NOACTIVATE + MA_NOACTIVATE), como o Dock.
    /// </summary>
    internal sealed class PreviewWindow : Window
    {
        /// <summary>Clicou numa miniatura: trazer a janela para a frente.</summary>
        public event Action<IntPtr>? WindowClicked;
        /// <summary>Clicou no X (ou botão do meio): fechar a janela.</summary>
        public event Action<IntPtr>? CloseClicked;
        /// <summary>Mouse entrou (true) ou saiu (false) da prévia.</summary>
        public event Action<bool>? HoverChanged;

        // tamanho máximo da miniatura (DIP)
        const double ThumbMaxW = 232, ThumbMaxH = 136, ThumbMinW = 96, CardMinW = 168, CardPad = 8, CardGap = 4, OuterPad = 6;

        readonly Border _frame;
        readonly StackPanel _row;
        readonly List<Card> _cards = new();
        IntPtr _hwnd;

        // espiar: com o mouse parado numa miniatura, o Windows mostra só aquela janela (as outras viram vidro)
        readonly System.Windows.Threading.DispatcherTimer _peekStart = new() { Interval = TimeSpan.FromMilliseconds(380) };
        readonly System.Windows.Threading.DispatcherTimer _peekEnd = new() { Interval = TimeSpan.FromMilliseconds(140) };
        IntPtr _peekCandidate, _peeking;

        sealed class Card
        {
            public IntPtr Source;
            public IntPtr Thumb;
            public Border Root = null!;
            public Border Box = null!;
            public TextBlock Title = null!;
            public Border Close = null!;
            public RECT SourceRect;
            public bool HasSourceRect;
        }

        static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
        static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly Brush CardHover = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        static readonly Brush CloseHover = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));

        public PreviewWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            Title = "DockWin - Prévia";
            UseLayoutRounding = true;
            FontFamily = UiFont;

            _row = new StackPanel { Orientation = Orientation.Horizontal };
            _frame = new Border
            {
                // véu escuro por cima do acrílico (se o acrílico não existir, fica um cinza escuro sólido)
                Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x1C, 0x1C, 0x1F)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(OuterPad),
                Child = _row,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Content = _frame;

            MouseEnter += (_, _) => HoverChanged?.Invoke(true);
            MouseLeave += (_, _) =>
            {
                EndPeek();
                HoverChanged?.Invoke(false);
            };
            SourceInitialized += OnSourceInitialized;
            Closed += (_, _) =>
            {
                EndPeek();
                ClearCards();
            };
            _peekStart.Tick += (_, _) =>
            {
                _peekStart.Stop();
                if (_peekCandidate != IntPtr.Zero) Peek(_peekCandidate);
            };
            _peekEnd.Tick += (_, _) => EndPeek();
        }

        /// <summary>Mouse entrou numa miniatura: espia depois de um instante; se já está espiando, troca na hora.</summary>
        void CardEntered(IntPtr hwnd)
        {
            _peekEnd.Stop();
            _peekCandidate = hwnd;
            if (_peeking != IntPtr.Zero) Peek(hwnd);
            else
            {
                _peekStart.Stop();
                _peekStart.Start();
            }
        }

        /// <summary>Mouse saiu da miniatura: para de espiar (com uma folga, para não piscar indo de uma à outra).</summary>
        void CardLeft()
        {
            _peekCandidate = IntPtr.Zero;
            _peekStart.Stop();
            if (_peeking != IntPtr.Zero)
            {
                _peekEnd.Stop();
                _peekEnd.Start();
            }
        }

        void Peek(IntPtr hwnd)
        {
            if (hwnd == _peeking) return;
            try
            {
                // a prévia continua por cima de tudo; o resto da tela fica só com a janela espiada
                // a janela que fica por cima é o Dock (a prévia já está fora da espiada por DWMWA_EXCLUDED_FROM_PEEK)
                DwmpActivateLivePreview(1, hwnd, KeepOnTop != IntPtr.Zero ? KeepOnTop : _hwnd, PeekType, IntPtr.Zero);
                _peeking = hwnd;
            }
            catch (Exception ex)
            {
                Log.Info("Espiar janela: " + ex.Message);
                _peekStart.Stop();
            }
        }

        /// <summary>Volta a tela ao normal (se estava espiando).</summary>
        public void EndPeek()
        {
            _peekStart.Stop();
            _peekEnd.Stop();
            _peekCandidate = IntPtr.Zero;
            if (_peeking == IntPtr.Zero) return;
            _peeking = IntPtr.Zero;
            try { DwmpActivateLivePreview(0, IntPtr.Zero, IntPtr.Zero, PeekType, IntPtr.Zero); }
            catch (Exception ex) { Log.Info("Espiar janela: " + ex.Message); }
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd, noActivate: true);
            var src = HwndSource.FromHwnd(_hwnd);
            if (src != null)
            {
                src.AddHook(WndProc);
                if (src.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            try
            {
                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref m);
                SetAttr(20, 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
                SetAttr(33, 2); // DWMWA_WINDOW_CORNER_PREFERENCE = arredondado
                SetAttr(38, 3); // DWMWA_SYSTEMBACKDROP_TYPE = acrílico (janela transitória)
                SetAttr(12, 1); // DWMWA_EXCLUDED_FROM_PEEK: a prévia continua visível enquanto espia uma janela
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        void SetAttr(int attr, int value) => DwmSetWindowAttribute(_hwnd, attr, ref value, sizeof(int));

        /// <summary>A janela não some quando o Windows "espia" outra (DWMWA_EXCLUDED_FROM_PEEK). O Dock também usa.</summary>
        public static void ExcludeFromPeek(IntPtr hwnd)
        {
            int on = 1;
            try { DwmSetWindowAttribute(hwnd, 12, ref on, sizeof(int)); }
            catch (Exception ex) { Log.Info("Excluir da espiada: " + ex.Message); }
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

        /// <summary>Janela do Dock dono desta prévia: continua visível enquanto espia.</summary>
        public IntPtr KeepOnTop { get; set; }

        /// <summary>Janelas mostradas agora (para saber se precisa remontar).</summary>
        public IReadOnlyList<IntPtr> Shown => _cards.Select(c => c.Source).ToList();

        /// <summary>
        /// Mostra a prévia centrada em <paramref name="centerXPx"/>, com o pé em <paramref name="bottomPx"/> (pixels),
        /// dentro do monitor. <paramref name="scale"/> = pixels por DIP do monitor do Dock.
        /// </summary>
        public void ShowFor(IReadOnlyList<TrackedWindow> windows, ImageSource? icon, double centerXPx, double bottomPx, double scale, RECT monitor)
        {
            if (windows.Count == 0)
            {
                HideNow();
                return;
            }
            new WindowInteropHelper(this).EnsureHandle();
            if (_hwnd == IntPtr.Zero) return;

            // miniaturas menores quando há muitas janelas para caber na largura do monitor
            double monitorDip = monitor.Width / scale - 24;
            double perCard = (monitorDip - 2 * OuterPad) / windows.Count - CardGap;
            double maxW = Math.Clamp(perCard - 2 * CardPad, ThumbMinW, ThumbMaxW);
            double maxH = ThumbMaxH * maxW / ThumbMaxW;

            bool same = Shown.SequenceEqual(windows.Select(w => w.Hwnd));
            if (!same) ClearCards();

            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                Card card;
                if (same) card = _cards[i];
                else
                {
                    card = MakeCard(w.Hwnd, icon);
                    _cards.Add(card);
                    _row.Children.Add(card.Root);
                    if (DwmRegisterThumbnail(_hwnd, w.Hwnd, out var thumb) == 0) card.Thumb = thumb;
                }
                card.Title.Text = string.IsNullOrWhiteSpace(w.Title) ? "(sem título)" : w.Title;

                // proporção da janela (sem a borda invisível de redimensionar do Windows 11)
                var (sw, sh) = SourceSize(card);
                double fit = Math.Min(maxW / sw, maxH / sh);
                double tw = Math.Max(24, Math.Round(sw * fit)), th = Math.Max(16, Math.Round(sh * fit));
                card.Box.Width = Math.Max(tw, CardMinW * maxW / ThumbMaxW);
                card.Box.Tag = new Size(tw, th);
                card.Root.Margin = new Thickness(i == 0 ? 0 : CardGap, 0, 0, 0);
            }
            // todos os quadros com a altura da miniatura mais alta (janela larga não deixa sobra embaixo)
            double boxH = Math.Min(maxH, _cards.Max(c => c.Box.Tag is Size sz ? sz.Height : maxH));
            foreach (var c in _cards) c.Box.Height = boxH;

            _frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var ds = _frame.DesiredSize;
            int wPx = (int)Math.Ceiling(ds.Width * scale), hPx = (int)Math.Ceiling(ds.Height * scale);
            int x = (int)Math.Round(centerXPx - wPx / 2.0);
            x = Math.Clamp(x, monitor.Left + 8, Math.Max(monitor.Left + 8, monitor.Right - 8 - wPx));
            int y = (int)Math.Round(bottomPx) - hPx;

            if (!IsVisible) Show();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, wPx, hPx, Native.SWP_NOACTIVATE);
            UpdateLayout();
            PlaceThumbs();
        }

        /// <summary>Põe cada miniatura do DWM em cima do seu quadro (pixels da área da janela).</summary>
        void PlaceThumbs()
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (var c in _cards)
            {
                if (c.Thumb == IntPtr.Zero || c.Box.Tag is not Size size) continue;
                Point p;
                try { p = c.Box.TransformToAncestor(_frame).Transform(new Point(0, 0)); }
                catch { continue; }
                double left = p.X + (c.Box.Width - size.Width) / 2;
                double top = p.Y + (c.Box.Height - size.Height) / 2;
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new RECT
                    {
                        Left = (int)Math.Round(left * dpi),
                        Top = (int)Math.Round(top * dpi),
                        Right = (int)Math.Round((left + size.Width) * dpi),
                        Bottom = (int)Math.Round((top + size.Height) * dpi),
                    },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false,
                };
                if (c.HasSourceRect)
                {
                    props.dwFlags |= DWM_TNP_RECTSOURCE;
                    props.rcSource = c.SourceRect;
                }
                DwmUpdateThumbnailProperties(c.Thumb, ref props);
            }
        }

        /// <summary>Tamanho da parte visível da janela (em pixels). Guarda o recorte sem a borda invisível.</summary>
        (double W, double H) SourceSize(Card c)
        {
            c.HasSourceRect = false;
            double w = 16, h = 10;
            if (c.Thumb != IntPtr.Zero && DwmQueryThumbnailSourceSize(c.Thumb, out var s) == 0 && s.cx > 0 && s.cy > 0)
            {
                w = s.cx;
                h = s.cy;
            }
            // janela normal: corta a borda invisível de redimensionar (fica igual à janela que se vê)
            if (!Native.IsIconic(c.Source) && Native.GetWindowRect(c.Source, out var r)
                && DwmGetWindowAttribute(c.Source, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT f, Marshal.SizeOf<RECT>()) == 0
                && r.Width > 0 && f.Width > 0 && Math.Abs(r.Width - w) <= 2 && Math.Abs(r.Height - h) <= 2)
            {
                c.SourceRect = new RECT { Left = f.Left - r.Left, Top = f.Top - r.Top, Right = f.Right - r.Left, Bottom = f.Bottom - r.Top };
                if (c.SourceRect.Width > 0 && c.SourceRect.Height > 0)
                {
                    c.HasSourceRect = true;
                    w = c.SourceRect.Width;
                    h = c.SourceRect.Height;
                }
            }
            return (w, h);
        }

        Card MakeCard(IntPtr hwnd, ImageSource? icon)
        {
            var card = new Card { Source = hwnd };

            var img = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            card.Title = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF5)),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var x = new TextBlock
            {
                Text = "",
                FontFamily = IconFont,
                FontSize = 10,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            card.Close = new Border
            {
                Width = 24, Height = 22, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
                Child = x, Opacity = 0, Margin = new Thickness(6, -3, -3, 0), ToolTip = "Fechar janela",
            };
            card.Close.MouseEnter += (_, _) => card.Close.Background = CloseHover;
            card.Close.MouseLeave += (_, _) => card.Close.Background = Brushes.Transparent;
            card.Close.MouseLeftButtonDown += (_, e) => e.Handled = true;
            card.Close.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                EndPeek();
                CloseClicked?.Invoke(hwnd);
            };

            var header = new DockPanel { LastChildFill = true, Height = 22, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(img, Dock.Left);
            DockPanel.SetDock(card.Close, Dock.Right);
            header.Children.Add(img);
            header.Children.Add(card.Close);
            header.Children.Add(card.Title);

            card.Box = new Border { Background = Brushes.Transparent };
            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(card.Box);

            card.Root = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(CardPad, CardPad - 1, CardPad, CardPad),
                Background = Brushes.Transparent,
                Child = stack,
                Cursor = Cursors.Hand,
            };
            // a largura do cartão acompanha a do quadro da miniatura (o título não alarga o cartão)
            header.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(Border.Width)) { Source = card.Box });

            card.Root.MouseEnter += (_, _) =>
            {
                card.Root.Background = CardHover;
                card.Close.Opacity = 1;
                CardEntered(hwnd);
            };
            card.Root.MouseLeave += (_, _) =>
            {
                card.Root.Background = Brushes.Transparent;
                card.Close.Opacity = 0;
                CardLeft();
            };
            card.Root.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                EndPeek();
                WindowClicked?.Invoke(hwnd);
            };
            card.Root.MouseUp += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                EndPeek();
                CloseClicked?.Invoke(hwnd); // botão do meio fecha, como na barra do Windows
            };
            return card;
        }

        void ClearCards()
        {
            EndPeek(); // a janela espiada pode ter fechado
            foreach (var c in _cards)
                if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
            _cards.Clear();
            _row.Children.Clear();
        }

        /// <summary>Esconde e solta as miniaturas (o DWM para de desenhar as janelas aqui).</summary>
        public void HideNow()
        {
            EndPeek();
            ClearCards();
            if (IsVisible) Hide();
        }

        static Brush Freeze(Brush b)
        {
            b.Freeze();
            return b;
        }

        // ------------------------------------------------------------------ DWM

        const uint DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_RECTSOURCE = 0x2, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        /// <summary>
        /// "Espiar" da barra de tarefas (Aero Peek). Função NÃO documentada do DWM (ordinal 113), a mesma que
        /// substitutos da barra de tarefas usam. peekType 1 = espiar janela; o último parâmetro existe do Windows 8.1 em diante.
        /// </summary>
        // tipo 1 = espiar janela. Testado no Windows 11: com DWMWA_EXCLUDED_FROM_PEEK na prévia e no Dock (e o Dock
        // como janela de cima), os dois continuam visíveis enquanto a janela espiada aparece sozinha
        const uint PeekType = 1;

        [DllImport("dwmapi.dll", EntryPoint = "#113")]
        static extern int DwmpActivateLivePreview(uint peekOn, IntPtr hPeekWindow, IntPtr hTopmostWindow, uint peekType, IntPtr reserved);
    }
}
