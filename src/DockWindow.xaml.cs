using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace DockWin
{
    /// <summary>File = pasta ou arquivo fixado. Separator com Pin = separador do usuário (sem Pin = o automático antes da Lixeira).</summary>
    internal enum DockKind { Start, App, Separator, File, Trash }

    /// <summary>Um ícone do Dock e o estado da animação dele.</summary>
    internal sealed class DockItem
    {
        public DockKind Kind;
        public string Key = "";
        public PinnedApp? Pin;
        /// <summary>Janelas do app neste monitor (o ponto e o clique usam estas).</summary>
        public RunningApp? Running;
        /// <summary>Janelas do app em todas as telas.</summary>
        public RunningApp? AllRunning;
        public string Name = "";

        public readonly Image Image = new() { Stretch = Stretch.Fill };
        public readonly Border Dot = new() { Height = 4.5, CornerRadius = new CornerRadius(2.25), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        public Border? Line;

        /// <summary>0..1: entrando (nasce em 0) ou saindo (<see cref="Removing"/>).</summary>
        public double Presence;
        public bool Removing;
        /// <summary>0..1: o espaço do item (recolhe quando ele é arrastado para fora).</summary>
        public double Slot = 1;
        public double Scale = 1;
        /// <summary>Some na hora (tirado do Dock arrastando para fora).</summary>
        public bool Vanish;

        // posição calculada no último quadro (DIP, coordenadas do canvas)
        public double BaseLeft, BaseW, ScaledLeft, ScaledW, SlotLeft, SlotRight;
        public double Left, Top, Size;

        // volta suave para o lugar depois de soltar
        public double OffX, OffY;
        public bool JustDropped;
        public double DropLeft, DropTop;

        public double BounceStart = -1, BounceEnd = -1;

        public bool IsApp => Kind == DockKind.App;
        /// <summary>Dá para arrastar: app (fixado ou aberto), pasta/arquivo fixado ou separador do usuário.</summary>
        public bool Movable => (Kind == DockKind.App || Pin != null) && !Removing;
        public bool IsRunning => Running != null && Running.Windows.Count > 0;
    }

    /// <summary>
    /// O Dock no pé de um monitor: Iniciar, itens fixados (apps, pastas, arquivos, separadores), apps abertos e Lixeira
    /// (Iniciar e Lixeira só na tela principal; com "cada tela com os seus apps", as outras telas só têm os apps abertos nelas).
    /// Ampliação estilo macOS (o ponto embaixo do mouse fica parado e o resto abre espaço), pulo ao abrir app,
    /// arrastar para reordenar / tirar, soltar arquivos para fixar, abrir com o app ou mandar para a Lixeira.
    /// </summary>
    public partial class DockWindow : Window
    {
        readonly App _app;
        readonly Settings _settings;
        readonly WindowTracker? _tracker;
        readonly bool _demo;
        readonly List<DockItem> _items = new();
        readonly List<string> _runningOrder = new();
        IReadOnlyList<RunningApp> _demoRunning = Array.Empty<RunningApp>();

        IntPtr _hwnd;
        AppBar? _appBar;
        uint _taskbarCreatedMsg;
        RECT _monitor;
        double _scale = 1;
        int _winLeftPx, _winRightPx, _winTopPx, _winBottomPx;

        /// <summary>Monitor deste Dock ("\\.\DISPLAY2"). Cada monitor tem o seu Dock.</summary>
        internal string DeviceName { get; }
        /// <summary>HMONITOR atual (muda quando as telas mudam).</summary>
        IntPtr _hmon;
        internal bool IsPrimary { get; private set; }
        internal bool AppBarRegistered => _appBar?.Registered == true;
        bool _closingForGood;

        // prévia das janelas
        PreviewWindow? _preview;
        DockItem? _previewItem, _previewPending;
        bool _previewHold; // mouse em cima da prévia
        readonly DispatcherTimer _previewShowTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };
        readonly DispatcherTimer _previewHideTimer = new() { Interval = TimeSpan.FromMilliseconds(320) };
        bool PreviewVisible => _preview != null && _preview.IsVisible;

        // ilha de status (relógio, central de controle, NotchyWin): só no Dock da tela principal
        StatusWindow? _status;
        /// <summary>A ilha só nasce depois da primeira pintura do Dock (volume, rede e mídia do Windows levam ~0,5 s).</summary>
        bool _statusAllowed, _statusQueued;

        readonly Stopwatch _clock = Stopwatch.StartNew();
        double _lastFrame;
        bool _looping;

        // métricas (DIP)
        double S = 54, Pad = 9, Gap = 9, SepW = 17, ShelfH = 72, Mscale = 1.7, CanvasW = 600, CanvasH = 170;
        const double BottomGap = 5, LabelSpace = 46;
        double ShelfTop => CanvasH - BottomGap - ShelfH + _hide;

        // mouse
        bool _hovering;
        double _mouseX = -1000, _mouseY;
        double _h; // ampliação atual 0..1
        DockItem? _hovered, _pressed;
        Point _pressPoint;
        bool _menuOpen;

        // arrastar
        DockItem? _drag;
        double _dragOffsetX, _dragOffsetY;
        bool _dragRemove;
        bool _fileDragOver;

        // ocultar automaticamente / tela cheia
        bool _autoHidden;
        double _hide;
        double _lastInside;
        bool _fsAppBar, _fsPoll;

        readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
        readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer _boundsDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
        long _trashCount = -1;
        int _slowTicks;
        int _taskbarChecks;
        /// <summary>Altura da faixa que este Dock pediu ao Windows (px), quando registrado.</summary>
        int _reservedPx;

        static readonly Brush DotBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0xF2, 0xF2, 0xF7)));
        static readonly Brush DotActiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
        static readonly Brush LineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)));
        static readonly ImageSource StartIcon = MakeStartIcon();
        static readonly ImageSource GenericIcon = MakeGenericIcon();

        internal DockWindow(App app, Settings settings, WindowTracker? tracker, string deviceName, bool demo = false)
        {
            _app = app;
            _settings = settings;
            _tracker = tracker;
            _demo = demo;
            DeviceName = deviceName;
            InitializeComponent();

            _previewShowTimer.Tick += (_, _) =>
            {
                _previewShowTimer.Stop();
                if (_previewPending != null && _previewPending == _hovered && CanPreview(_previewPending)) ShowPreview(_previewPending);
            };
            _previewHideTimer.Tick += (_, _) =>
            {
                _previewHideTimer.Stop();
                if (!_previewHold && !(_hovering && _hovered != null && _hovered == _previewItem)) HidePreview();
            };

            SourceInitialized += OnSourceInitialized;
            if (_tracker != null) _tracker.Changed += Rebuild;

            _edgeTimer.Tick += (_, _) => EdgeTick();
            _slowTimer.Tick += (_, _) => SlowTick();
            _boundsDebounce.Tick += (_, _) =>
            {
                _boundsDebounce.Stop();
                UpdateBounds();
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            Closed += (_, _) =>
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
                if (_tracker != null) _tracker.Changed -= Rebuild;
                _edgeTimer.Stop();
                _slowTimer.Stop();
                _boundsDebounce.Stop();
                _preview?.Close();
                _status?.CloseForGood();
                _status = null;
                _appBar?.Unregister();
            };
            DpiChanged += (_, _) => ScheduleBounds();
        }

        /// <summary>Tira o registro da faixa reservada (antes de mexer na barra do Windows ao sair).</summary>
        internal void ReleaseAppBar() => _appBar?.Unregister();

        /// <summary>O monitor deste Dock foi desligado: fecha só ele.</summary>
        internal void CloseForGood()
        {
            _closingForGood = true;
            Close();
        }

        /// <summary>WM_CLOSE de fora (instalador, Gerenciador de Tarefas "Finalizar"): sai direitinho e devolve a barra.</summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_demo || _closingForGood || _app.IsQuitting) return;
            e.Cancel = true;
            Dispatcher.BeginInvoke(_app.Quit);
        }

        /// <summary>A tela deste Dock (a principal, se ela sumiu).</summary>
        WinForms.Screen? FindScreen()
        {
            var screens = WinForms.Screen.AllScreens;
            var s = screens.FirstOrDefault(x => x.DeviceName == DeviceName) ?? WinForms.Screen.PrimaryScreen;
            if (s != null)
            {
                var b = s.Bounds;
                _hmon = Native.MonitorAt(b.Left + b.Width / 2, b.Top + b.Height / 2);
                IsPrimary = s.Primary;
            }
            return s;
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd, noActivate: true);
            PreviewWindow.ExcludeFromPeek(_hwnd); // o Dock fica visível enquanto a prévia espia uma janela
            var source = HwndSource.FromHwnd(_hwnd);
            source?.AddHook(WndProc);
            if (!_demo)
            {
                _appBar = new AppBar(_hwnd);
                _appBar.PositionChanged += ScheduleBounds;
                _appBar.FullscreenChanged += fs =>
                {
                    _fsAppBar = fs;
                    UpdateFullscreen();
                };
                _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
                _slowTimer.Start();
            }
            FindScreen();
            Rebuild();
            ApplyTaskbar();
            UpdateBounds();
            if (_settings.AutoHide) _edgeTimer.Start();
        }

        // ================================================================== itens

        /// <summary>Monta a lista (fixados + abertos) e faz a diferença com a atual, animando quem entra e quem sai.</summary>
        internal void Rebuild()
        {
            var running = _tracker?.Apps ?? _demoRunning;
            var unmatched = running.ToList();
            var wanted = new List<(DockKind Kind, string Key, PinnedApp? Pin, RunningApp? Run, RunningApp? All)>();

            // "cada tela com os seus apps": cada Dock mostra só as janelas do seu monitor, e os fixados
            // ficam no Dock da tela principal (nas outras telas, só os fixados que estão abertos lá)
            bool perScreen = _settings.AllScreens && _settings.PerScreenApps && !_demo && _hmon != IntPtr.Zero;
            RunningApp? Local(RunningApp? r) => r == null || !perScreen ? r : r.OnMonitor(_hmon);

            // nas outras telas (modo "cada tela com os seus apps") só entram os apps abertos ali
            bool onlyRunning = perScreen && !IsPrimary && !_demo;
            bool primary = IsPrimary || _demo;

            // Iniciar na tela principal, e nas outras com a opção "Iniciar em todas as telas" (abre na tela do clique)
            if (Settings.On(_settings.StartWhere, primary)) wanted.Add((DockKind.Start, "start", null, null, null));
            int afterLastApp = wanted.Count; // os abertos não fixados entram logo depois do último app fixado
            foreach (var pin in _settings.Pinned)
            {
                if (pin.IsSeparator || !pin.IsApp)
                {
                    if (onlyRunning) continue;
                    wanted.Add((pin.IsSeparator ? DockKind.Separator : DockKind.File, "pin:" + pin.Key, pin, null, null));
                    continue;
                }
                var matches = unmatched.Where(r => Matches(pin, r)).ToList();
                foreach (var m in matches) unmatched.Remove(m);
                var all = Merge(matches);
                var local = Local(all);
                if (onlyRunning && local == null) continue;
                wanted.Add((DockKind.App, "pin:" + pin.Key, pin, local, all));
                afterLastApp = wanted.Count;
            }
            if (_settings.ShowRunning)
            {
                // ordem de chegada estável para os abertos que não estão fixados (só os desta tela)
                var here = unmatched.Select(r => (Local: Local(r), All: r)).Where(x => x.Local != null).ToList();
                var keys = here.Select(x => x.All.Key).ToHashSet();
                _runningOrder.RemoveAll(k => !keys.Contains(k));
                foreach (var x in here)
                    if (!_runningOrder.Contains(x.All.Key)) _runningOrder.Add(x.All.Key);
                int at = afterLastApp;
                // separador automático entre os fixados (ou o Iniciar) e os abertos não fixados, como no macOS
                if (_runningOrder.Count > 0 && at > 0 && wanted[at - 1].Kind is DockKind.App or DockKind.Start)
                    wanted.Insert(at++, (DockKind.Separator, "sep-run", null, null, null));
                foreach (var k in _runningOrder)
                {
                    var x = here.First(h => h.All.Key == k);
                    wanted.Insert(at++, (DockKind.App, "run:" + k, null, x.Local, x.All));
                }
            }
            if (_settings.ShowTrash && !onlyRunning)
            {
                // separador automático antes da Lixeira só se ela viria colada num app (pasta/separador já separam)
                if (wanted.Count > 0 && wanted[^1].Kind is DockKind.App or DockKind.Start)
                    wanted.Add((DockKind.Separator, "sep", null, null, null));
                wanted.Add((DockKind.Trash, "trash", null, null, null));
            }

            var existing = _items.Where(i => !i.Removing).ToList();
            var result = new List<DockItem>();
            foreach (var w in wanted)
            {
                var item = existing.FirstOrDefault(i => i.Key == w.Key);
                // app que foi fixado/desafixado aberto: reaproveita o mesmo ícone (não pisca)
                if (item == null && w.Run != null)
                    item = existing.FirstOrDefault(i => i.IsApp && i.Running != null && i.Running.Key == w.Run.Key && !wanted.Any(x => x.Key == i.Key));
                if (item != null)
                {
                    existing.Remove(item);
                    bool pinChanged = item.Pin != w.Pin;
                    item.Key = w.Key;
                    item.Pin = w.Pin;
                    item.Running = w.Run;
                    if (pinChanged) Describe(item);
                }
                else
                {
                    item = Create(w.Kind, w.Key, w.Pin, w.Run);
                }
                item.AllRunning = w.All;
                result.Add(item);
            }

            // quem saiu fica no lugar (depois do vizinho que continua) encolhendo até sumir
            var final = new List<DockItem>(result);
            DockItem? prevKept = null;
            foreach (var old in _items)
            {
                if (result.Contains(old)) { prevKept = old; continue; }
                if (!old.Removing)
                {
                    old.Removing = true;
                    if (old == _drag) _drag = null;
                }
                int at = prevKept == null ? 0 : final.IndexOf(prevKept) + 1;
                final.Insert(at, old);
                prevKept = old;
            }
            _items.Clear();
            _items.AddRange(final);

            foreach (var it in _items) UpdateDot(it);
            RefreshPreview();
            ComputeMetrics();
            ScheduleBounds();
            Kick();
        }

        static bool Matches(PinnedApp pin, RunningApp r)
        {
            if (pin.AppId.Length > 0 && r.AppId.Length > 0)
                return string.Equals(pin.AppId, r.AppId, StringComparison.OrdinalIgnoreCase);
            if (pin.AppId.Length > 0 && r.Packaged) return false;
            return pin.ExePath.Length > 0 && r.ExePath.Length > 0 && string.Equals(pin.ExePath, r.ExePath, StringComparison.OrdinalIgnoreCase);
        }

        static RunningApp? Merge(List<RunningApp> list)
        {
            if (list.Count == 0) return null;
            if (list.Count == 1) return list[0];
            var m = new RunningApp { Key = list[0].Key, ExePath = list[0].ExePath, AppId = list[0].AppId, Packaged = list[0].Packaged };
            foreach (var r in list)
            {
                m.Windows.AddRange(r.Windows);
                m.HasForeground |= r.HasForeground;
            }
            return m;
        }

        DockItem Create(DockKind kind, string key, PinnedApp? pin, RunningApp? run)
        {
            var it = new DockItem { Kind = kind, Key = key, Pin = pin, Running = run, Presence = _demo ? 1 : 0 };
            RenderOptions.SetBitmapScalingMode(it.Image, BitmapScalingMode.HighQuality);
            if (kind == DockKind.Separator)
            {
                it.Line = new Border { Width = 1, Background = LineBrush, IsHitTestVisible = false };
                Icons.Children.Add(it.Line);
            }
            else
            {
                Icons.Children.Add(it.Image);
                Icons.Children.Add(it.Dot);
            }
            Describe(it);
            return it;
        }

        /// <summary>Nome e ícone do item.</summary>
        void Describe(DockItem it)
        {
            switch (it.Kind)
            {
                case DockKind.Start:
                    it.Name = "Iniciar";
                    it.Image.Source = StartIcon;
                    break;
                case DockKind.File:
                    it.Name = it.Pin!.Name.Length > 0 ? it.Pin.Name : Shell.GetDisplayName(it.Pin.Target);
                    if (it.Name.Length == 0) it.Name = Path.GetFileName(it.Pin.Target.TrimEnd('\\'));
                    it.Image.Source = Shell.GetIcon(it.Pin.Target) ?? GenericIcon;
                    break;
                case DockKind.Trash:
                    it.Name = "Lixeira";
                    _trashCount = Shell.RecycleBinCount();
                    it.Image.Source = Shell.GetIcon(Shell.RecycleBin) ?? GenericIcon;
                    break;
                case DockKind.App:
                    if (it.Pin != null)
                    {
                        it.Name = it.Pin.Name.Length > 0 ? it.Pin.Name : Shell.GetDisplayName(it.Pin.Target);
                        it.Image.Source = Shell.GetIcon(it.Pin.Target) ?? Shell.GetIcon(it.Pin.ExePath) ?? RunningIcon(it.Running) ?? GenericIcon;
                    }
                    else if (it.Running != null)
                    {
                        it.Name = Shell.GetDisplayName(it.Running.IconSource);
                        it.Image.Source = RunningIcon(it.Running) ?? GenericIcon;
                    }
                    break;
            }
        }

        static ImageSource? RunningIcon(RunningApp? r)
        {
            if (r == null) return null;
            return Shell.GetIcon(r.IconSource)
                ?? (r.ExePath != r.IconSource ? Shell.GetIcon(r.ExePath) : null)
                ?? (r.Windows.Count > 0 ? Shell.GetWindowIcon(r.Windows[0].Hwnd) : null);
        }

        void UpdateDot(DockItem it)
        {
            bool active = it.Running?.HasForeground == true;
            it.Dot.Background = active ? DotActiveBrush : DotBrush;
            it.Dot.Width = active ? 11 : 4.5;
        }

        // ================================================================== métricas e posição da janela

        void ComputeMetrics()
        {
            double monitorDip = _monitor.Width > 0 ? _monitor.Width / _scale : SystemParameters.PrimaryScreenWidth;
            int icons = _items.Count(i => i.Kind != DockKind.Separator);
            int seps = _items.Count(i => i.Kind == DockKind.Separator);

            double s = _settings.IconSize;
            double Need(double v) => icons * (v + Math.Round(v * 0.16)) + seps * Math.Max(10, v * 0.32) + 2 * Math.Round(v * 0.15 + 1) + 24;
            // o Dock fica centralizado: com a ilha de status no canto, sobra a largura menos duas ilhas
            double avail = _status != null && _status.ShelfWidth > 0 ? monitorDip - 2 * (_status.ShelfWidth + 16) : monitorDip;
            while (s > 24 && Need(s) > avail) s -= 1; // não cabe: encolhe, como o macOS
            S = s;
            Pad = Math.Round(S * 0.15 + 1);
            Gap = Math.Round(S * 0.16);
            SepW = Math.Max(10, S * 0.32);
            ShelfH = S + 2 * Pad;
            Mscale = _settings.Magnify ? Math.Max(1, _settings.MagnifiedSize / S) : 1;

            double baseW = icons * (S + Gap) + seps * SepW;
            double extra = S * (Mscale - 1) * 2.4 + Pad + 30;
            CanvasW = Math.Min(monitorDip, Math.Ceiling(baseW + 2 * extra));
            CanvasH = Math.Ceiling(BottomGap + Pad + Math.Max(S * Mscale, S * 1.65) + LabelSpace);
            Shelf.CornerRadius = new CornerRadius(Math.Round(S * 0.30 + 4));
            Root.Width = CanvasW;
            Root.Height = CanvasH;
        }

        void ScheduleBounds()
        {
            _boundsDebounce.Stop();
            _boundsDebounce.Start();
        }

        void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ScheduleBounds);

        /// <summary>Calcula o tamanho, reserva a faixa de baixo (se não oculta) e coloca a janela no lugar.</summary>
        internal void UpdateBounds()
        {
            if (_hwnd == IntPtr.Zero) return;
            bool wasPrimary = IsPrimary;
            var screen = FindScreen();
            if (screen == null) return;
            // outro monitor virou o principal: os fixados mudam de Dock
            if (wasPrimary != IsPrimary) Dispatcher.BeginInvoke(Rebuild);
            var b = screen.Bounds;
            _monitor = new RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom };
            _scale = Native.ScaleAt(b.Left + b.Width / 2, b.Top + b.Height / 2);
            ComputeMetrics();

            int wPx = (int)Math.Ceiling(CanvasW * _scale), hPx = (int)Math.Ceiling(CanvasH * _scale);
            int bottom;
            if (_demo)
            {
                Native.SetWindowPos(_hwnd, IntPtr.Zero, -20000, -20000, wPx, hPx, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
                Layout(_clock.Elapsed.TotalSeconds);
                return;
            }
            // tela sem nenhum app aberto (Dock só com os apps da tela): some e devolve a faixa
            bool empty = !_items.Any(i => !i.Removing);
            if (empty != _hiddenEmpty)
            {
                _hiddenEmpty = empty;
                if (empty)
                {
                    HidePreview();
                    Native.ShowWindow(_hwnd, Native.SW_HIDE);
                }
                else if (!_hiddenForFullscreen) Native.ShowWindow(_hwnd, Native.SW_SHOWNA);
            }
            if (empty)
            {
                _appBar?.Unregister();
                SyncStatus(b.Bottom);
                return;
            }
            if (!_settings.AutoHide && _appBar != null)
            {
                _appBar.Register();
                int reserve = (int)Math.Ceiling((ShelfH + BottomGap + 1) * _scale);
                _reservedPx = reserve;
                bottom = _appBar.ReserveBottom(_monitor, reserve).Bottom;
            }
            else
            {
                _appBar?.Unregister();
                bottom = _settings.HideTaskbar ? b.Bottom : screen.WorkingArea.Bottom;
            }
            int x = b.Left + (b.Width - wPx) / 2;
            int y = bottom - hPx;
            _winLeftPx = x;
            _winRightPx = x + wPx;
            _winTopPx = y;
            _winBottomPx = bottom;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, wPx, hPx, Native.SWP_NOACTIVATE);
            SyncStatus(bottom);
            Kick();
        }

        /// <summary>
        /// Cria, posiciona, mostra/esconde ou fecha a ilha de status deste Dock. Cada parte (relógio, rede e som,
        /// bandeja) aparece oculta, só na tela principal ou em todas, conforme as opções.
        /// </summary>
        void SyncStatus(int bottomPx)
        {
            bool primary = IsPrimary;
            bool clock = Settings.On(_settings.ClockWhere, primary);
            bool controls = Settings.On(_settings.ControlsWhere, primary);
            bool taskMgr = Settings.On(_settings.TaskMgrWhere, primary);
            // bandeja: só com a barra do Windows escondida e com a nossa bandeja ligada (senão ficaria uma ilha vazia)
            bool tray = Settings.On(_settings.TrayWhere, primary) && _settings.HideTaskbar && _app.TrayIcons != null;
            bool want = !_demo && (clock || controls || taskMgr || tray) && !_closingForGood && !_app.IsQuitting;
            if (!want)
            {
                _status?.CloseForGood();
                _status = null;
                return;
            }
            if (_status == null)
            {
                if (!_statusAllowed)
                {
                    if (!_statusQueued)
                    {
                        _statusQueued = true;
                        Dispatcher.BeginInvoke(() =>
                        {
                            _statusAllowed = true;
                            UpdateBounds();
                        }, DispatcherPriority.Background);
                    }
                    return;
                }
                try
                {
                    _status = new StatusWindow(_app, _settings);
                    _status.WidthChanged += ScheduleBounds;
                    new WindowInteropHelper(_status).EnsureHandle();
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                    _status = null;
                    return;
                }
            }
            _status.SetParts(clock, controls, taskMgr, tray);
            _status.Place(_monitor, bottomPx, _scale, ShelfH, Shelf.CornerRadius.TopLeft, BottomGap);
            _status.SetVisible(!_hiddenForFullscreen && !_hiddenEmpty);
        }

        // ================================================================== animação

        void Kick()
        {
            if (_looping) return;
            _looping = true;
            _lastFrame = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnFrame;
        }

        void OnFrame(object? sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - _lastFrame, 0.001, 0.05);
            _lastFrame = now;
            bool busy = Step(dt, now);
            Layout(now);
            if (!busy)
            {
                CompositionTarget.Rendering -= OnFrame;
                _looping = false;
            }
        }

        static double Approach(double v, double target, double dt, double tau, ref bool busy)
        {
            double nv = target + (v - target) * Math.Exp(-dt / tau);
            if (Math.Abs(nv - target) < 0.002) return target;
            busy = true;
            return nv;
        }

        bool Step(double dt, double now)
        {
            bool busy = false;
            // com o mouse na prévia, o ícone dela continua ampliado (o Dock não "murcha" embaixo da prévia)
            double hTarget = (_hovering || _previewHold) && _settings.Magnify && !_menuOpen && _drag == null && !_autoHidden ? 1 : 0;
            _h = Approach(_h, hTarget, dt, 0.07, ref busy);

            bool removed = false;
            foreach (var it in _items)
            {
                it.Presence = Approach(it.Presence, it.Removing ? 0 : 1, dt, 0.11, ref busy);
                it.Slot = Approach(it.Slot, it == _drag && _dragRemove ? 0 : 1, dt, 0.09, ref busy);
                it.OffX = Approach(it.OffX, 0, dt, 0.08, ref busy);
                it.OffY = Approach(it.OffY, 0, dt, 0.08, ref busy);
                if (it.BounceStart >= 0 || it.JustDropped) busy = true;
                if (it.Removing && it.Presence <= 0) removed = true;
            }
            if (removed)
            {
                foreach (var it in _items.Where(i => i.Removing && i.Presence <= 0).ToList())
                {
                    Icons.Children.Remove(it.Image);
                    Icons.Children.Remove(it.Dot);
                    if (it.Line != null) Icons.Children.Remove(it.Line);
                    _items.Remove(it);
                }
                ComputeMetrics();
                ScheduleBounds();
            }

            double hideTarget = _autoHidden ? ShelfH + BottomGap + 14 : 0;
            _hide = Approach(_hide, hideTarget, dt, 0.08, ref busy);
            return busy;
        }

        const double PeekDot = 4, PeekGap = 5, PeekBottom = 3;
        int _peekCount = -1;
        int _peekLeftPx = int.MaxValue, _peekRightPx = int.MinValue;

        /// <summary>
        /// Dock escondido: a pílula aparece no pé da tela (vai surgindo enquanto o Dock desce), com um ponto por app
        /// aberto nesta tela. Mostra que o Dock existe e o que está aberto, sem precisar encostar o mouse.
        /// </summary>
        void UpdatePeek()
        {
            double max = ShelfH + BottomGap + 14;
            double t = _settings.AutoHide && max > 0 ? Math.Clamp((_hide - max * 0.55) / (max * 0.45), 0, 1) : 0;
            if (t <= 0.01)
            {
                Peek.Visibility = Visibility.Collapsed;
                _peekLeftPx = int.MaxValue;
                _peekRightPx = int.MinValue;
                return;
            }
            int n = _items.Count(i => i.IsRunning && !i.Removing);
            if (n != _peekCount)
            {
                _peekCount = n;
                PeekDots.Children.Clear();
                for (int k = 0; k < n; k++)
                {
                    PeekDots.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = PeekDot,
                        Height = PeekDot,
                        Fill = new SolidColorBrush(Color.FromArgb(0xE6, 0xF2, 0xF2, 0xF7)),
                        Margin = new Thickness(k == 0 ? 0 : PeekGap, 0, 0, 0),
                    });
                }
            }
            // sem app aberto: só uma linha discreta
            double w = n == 0 ? 36 : Math.Max(36, n * PeekDot + (n - 1) * PeekGap + 14);
            Peek.Width = w;
            Peek.Opacity = t * (n == 0 ? 0.6 : 1);
            Peek.Visibility = Visibility.Visible;
            double left = (CanvasW - w) / 2;
            Canvas.SetLeft(Peek, left);
            Canvas.SetTop(Peek, CanvasH - PeekBottom - Peek.Height);
            // onde ela está na tela (px), para o mouse em cima dela trazer o Dock
            _peekLeftPx = _winLeftPx + (int)Math.Floor((left - 6) * _scale);
            _peekRightPx = _winLeftPx + (int)Math.Ceiling((left + w + 6) * _scale);
        }

        double Bounce(DockItem it, double now)
        {
            if (it.BounceStart < 0) return 0;
            const double period = 0.6;
            double t = now - it.BounceStart;
            // o app abriu: termina o pulo atual e para
            if (it.BounceEnd < 0 && it.IsRunning && t > 0.35) it.BounceEnd = Math.Ceiling(t / period) * period;
            double end = it.BounceEnd > 0 ? it.BounceEnd : period * 4;
            if (t >= end)
            {
                it.BounceStart = it.BounceEnd = -1;
                return 0;
            }
            double phase = t % period / period;
            return S * 0.55 * 4 * phase * (1 - phase);
        }

        /// <summary>Posiciona tudo. A ampliação mantém parado o ponto que está embaixo do mouse.</summary>
        void Layout(double now)
        {
            double baseTotal = 0;
            foreach (var it in _items)
            {
                it.BaseW = it.Presence * it.Slot * (it.Kind == DockKind.Separator ? SepW : S + Gap);
                it.BaseLeft = baseTotal;
                baseTotal += it.BaseW;
            }
            double baseLeft = (CanvasW - baseTotal) / 2;
            double mx = _mouseX - baseLeft;
            double range = S * 2.5;

            double total = 0;
            foreach (var it in _items)
            {
                if (it.Kind == DockKind.Separator || it == _drag) it.Scale = 1;
                else
                {
                    double d = Math.Abs(mx - (it.BaseLeft + it.BaseW / 2)) / range;
                    double bell = d < 1 ? (Math.Cos(Math.PI * d) + 1) / 2 : 0;
                    it.Scale = 1 + (Mscale - 1) * _h * bell;
                }
                it.ScaledW = it.Presence * it.Slot * (it.Kind == DockKind.Separator ? SepW : S * it.Scale + Gap);
                it.ScaledLeft = total;
                total += it.ScaledW;
            }

            double mxScaled = mx;
            if (_h > 0 && baseTotal > 0)
            {
                if (mx >= baseTotal) mxScaled = total + (mx - baseTotal);
                else if (mx > 0)
                {
                    foreach (var it in _items)
                    {
                        if (it.BaseW <= 0 || mx >= it.BaseLeft + it.BaseW) continue;
                        mxScaled = it.ScaledLeft + (mx - it.BaseLeft) / it.BaseW * it.ScaledW;
                        break;
                    }
                }
            }
            double offset = _h > 0 ? baseLeft + mx - mxScaled : baseLeft;

            double shelfTop = ShelfTop;
            double shelfLeft = offset - Pad, shelfW = total + 2 * Pad;
            Canvas.SetLeft(Shelf, shelfLeft);
            Canvas.SetTop(Shelf, shelfTop);
            Shelf.Width = Math.Max(0, shelfW);
            Shelf.Height = ShelfH;

            // área do mouse: a prateleira e, com a ampliação, a faixa dos ícones grandes
            bool hidden = _autoHidden && _hide > 2;
            HitZone.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            _status?.SetHide(_hide, hidden);
            double hitTop = _settings.Magnify && (_hovering || _h > 0.02) ? shelfTop - S * (Mscale - 1) - 8 : shelfTop;
            Canvas.SetLeft(HitZone, shelfLeft);
            Canvas.SetTop(HitZone, hitTop);
            HitZone.Width = Math.Max(0, shelfW);
            HitZone.Height = Math.Max(0, CanvasH - hitTop);
            UpdatePeek();

            double iconBottom = shelfTop + ShelfH - Pad;
            _hovered = null;
            foreach (var it in _items)
            {
                it.SlotLeft = offset + it.ScaledLeft;
                it.SlotRight = it.SlotLeft + it.ScaledW;
                if (_hovering && !it.Removing && _mouseX >= it.SlotLeft && _mouseX < it.SlotRight) _hovered = it;

                if (it.Kind == DockKind.Separator)
                {
                    if (it.Line == null) continue;
                    double lh = S * 0.72;
                    it.Line.Height = lh;
                    double lx, ly;
                    if (it == _drag)
                    {
                        lx = _mouseX - _dragOffsetX;
                        ly = _mouseY - _dragOffsetY;
                    }
                    else
                    {
                        lx = it.SlotLeft + it.ScaledW / 2 - 0.5;
                        ly = shelfTop + (ShelfH - lh) / 2;
                        if (it.JustDropped)
                        {
                            it.JustDropped = false;
                            it.OffX = it.DropLeft - lx;
                            it.OffY = it.DropTop - ly;
                        }
                        lx += it.OffX;
                        ly += it.OffY;
                    }
                    it.Left = lx;
                    it.Top = ly;
                    it.Size = lh;
                    Canvas.SetLeft(it.Line, lx);
                    Canvas.SetTop(it.Line, ly);
                    // separador do usuário embaixo do mouse fica mais forte (dá para pegar e arrastar)
                    double lo = it.Vanish ? 0 : it.Presence * (it.Pin != null && (it == _hovered || it == _drag) ? 1.8 : 1);
                    if (it == _drag && _dragRemove) lo *= 0.4;
                    it.Line.Opacity = Math.Min(1, lo);
                    it.Line.Width = it.Pin != null && (it == _hovered || it == _drag) ? 2 : 1;
                    continue;
                }

                double size, left, top;
                if (it == _drag)
                {
                    size = S;
                    left = _mouseX - _dragOffsetX;
                    top = _mouseY - _dragOffsetY;
                }
                else
                {
                    size = S * it.Scale * Math.Min(1, it.Presence * 1.15);
                    left = it.SlotLeft + (it.ScaledW - size) / 2;
                    top = iconBottom - Bounce(it, now) - size;
                    if (it.JustDropped)
                    {
                        it.JustDropped = false;
                        it.OffX = it.DropLeft - left;
                        it.OffY = it.DropTop - top;
                    }
                    left += it.OffX;
                    top += it.OffY;
                }
                it.Left = left;
                it.Top = top;
                it.Size = size;
                Canvas.SetLeft(it.Image, left);
                Canvas.SetTop(it.Image, top);
                it.Image.Width = Math.Max(0, size);
                it.Image.Height = Math.Max(0, size);
                Panel.SetZIndex(it.Image, it == _drag ? 10 : 0);
                double opacity = it.Vanish ? 0 : Math.Min(1, it.Presence * 1.6);
                if (it == _drag && _dragRemove) opacity *= 0.55;
                else if (it == _pressed && _drag == null) opacity *= 0.7;
                it.Image.Opacity = opacity;

                bool showDot = it.IsRunning && it != _drag && !it.Vanish;
                it.Dot.Visibility = showDot ? Visibility.Visible : Visibility.Collapsed;
                if (showDot)
                {
                    Canvas.SetLeft(it.Dot, it.SlotLeft + it.ScaledW / 2 - it.Dot.Width / 2);
                    Canvas.SetTop(it.Dot, shelfTop + ShelfH - Pad / 2 - it.Dot.Height / 2 - 0.5);
                    it.Dot.Opacity = it.Presence;
                }
            }

            UpdatePreviewHover();

            // balão com o nome (a prévia aberta já mostra o nome das janelas)
            DockItem? label = _drag != null ? (_dragRemove ? _drag : null)
                : _menuOpen || _fileDragOver && _hovered == null || PreviewVisible && _hovered == _previewItem
                  || LauncherHere ? null : _hovered; // com o Iniciar aberto, o balão ficaria por cima dele
            if (label != null && label.Kind != DockKind.Separator && !hidden)
            {
                string text = _drag != null ? "Remover" : label.Name;
                if (BubbleText.Text != text) BubbleText.Text = text;
                Bubble.Visibility = Visibility.Visible;
                Bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var ds = Bubble.DesiredSize;
                double bx = Math.Clamp(label.Left + label.Size / 2 - ds.Width / 2, 4, Math.Max(4, CanvasW - ds.Width - 4));
                double by = Math.Max(2, label.Top - ds.Height - 9);
                Canvas.SetLeft(Bubble, bx);
                Canvas.SetTop(Bubble, by);
            }
            else Bubble.Visibility = Visibility.Collapsed;
        }

        // ================================================================== mouse

        DockItem? ItemAt(double x)
        {
            foreach (var it in _items)
                if (!it.Removing && x >= it.SlotLeft && x < it.SlotRight) return it.Kind == DockKind.Separator && it.Pin == null ? null : it;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var p = e.GetPosition(Root);
            _mouseX = p.X;
            _mouseY = p.Y;
            _hovering = true;
            _lastInside = _clock.Elapsed.TotalSeconds;
            if (_pressed != null && _drag == null && e.LeftButton == MouseButtonState.Pressed && _pressed.Movable
                && (Math.Abs(p.X - _pressPoint.X) > 6 || Math.Abs(p.Y - _pressPoint.Y) > 6))
                StartDrag();
            if (_drag != null) UpdateDrag();
            Kick();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_drag != null || _pressed != null) return;
            _hovering = false;
            Kick();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var p = e.GetPosition(Root);
            _pressed = ItemAt(p.X);
            _pressPoint = p;
            if (_pressed != null) Root.CaptureMouse();
            e.Handled = true;
            Kick();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var p = e.GetPosition(Root);
            var pressed = _pressed;
            _pressed = null;
            if (Root.IsMouseCaptured) Root.ReleaseMouseCapture();
            if (_drag != null) EndDrag();
            else if (pressed != null && ItemAt(p.X) == pressed)
                Click(pressed, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
            Kick();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.ChangedButton != MouseButton.Middle) return;
            var it = ItemAt(e.GetPosition(Root).X);
            if (it?.IsApp == true) Launch(it); // botão do meio = outra janela
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            e.Handled = true;
            ShowMenu(ItemAt(e.GetPosition(Root).X), e.GetPosition(Root));
        }

        // ================================================================== prévia das janelas

        bool CanPreview(DockItem it) => _settings.WindowPreview && !_demo && it.IsApp && !it.Removing && it.Running is { Windows.Count: > 0 };

        /// <summary>A cada quadro: abre a prévia depois de parar um pouco no ícone; com ela aberta, troca na hora.</summary>
        void UpdatePreviewHover()
        {
            if (_demo) return;
            var target = _hovering && _drag == null && _pressed == null && !_menuOpen && !_fileDragOver && !_autoHidden ? _hovered : null;
            if (target != null && CanPreview(target))
            {
                if (target == _previewItem && PreviewVisible)
                {
                    _previewHideTimer.Stop();
                    return;
                }
                if (PreviewVisible)
                {
                    ShowPreview(target);
                    return;
                }
                if (_previewPending != target)
                {
                    _previewPending = target;
                    _previewShowTimer.Stop();
                    _previewShowTimer.Start();
                }
            }
            else
            {
                _previewPending = null;
                _previewShowTimer.Stop();
                if (PreviewVisible && !_previewHideTimer.IsEnabled) _previewHideTimer.Start();
            }
        }

        void ShowPreview(DockItem it)
        {
            var wins = it.Running?.Windows;
            if (wins == null || wins.Count == 0 || _hwnd == IntPtr.Zero) return;
            PreviewWindow.ExcludeFromPeek(_hwnd);
            if (_preview == null)
            {
                _preview = new PreviewWindow { KeepOnTop = _hwnd };
                _preview.WindowClicked += h =>
                {
                    HidePreview();
                    Native.Activate(h);
                    _tracker?.RefreshSoon();
                };
                _preview.CloseClicked += h =>
                {
                    Native.Close(h);
                    _tracker?.RefreshSoon();
                };
                _preview.HoverChanged += inside =>
                {
                    _previewHold = inside;
                    _lastInside = _clock.Elapsed.TotalSeconds;
                    if (inside) _previewHideTimer.Stop();
                    else _previewHideTimer.Start();
                    Kick();
                };
            }
            _previewItem = it;
            _previewPending = null;
            _previewHideTimer.Stop();
            // em cima do ícone ampliado, centrada nele
            double centerX = _winLeftPx + (it.SlotLeft + it.ScaledW / 2) * _scale;
            double iconTop = ShelfTop + ShelfH - Pad - S * Mscale - 10;
            double bottom = _winTopPx + iconTop * _scale;
            _preview.ShowFor(wins, it.Image.Source, centerX, bottom, _scale, _monitor);
            Kick();
        }

        void HidePreview()
        {
            _previewShowTimer.Stop();
            _previewHideTimer.Stop();
            _previewPending = null;
            _previewItem = null;
            _previewHold = false;
            _preview?.HideNow();
            Kick();
        }

        /// <summary>As janelas mudaram com a prévia aberta: atualiza (ou fecha se o app não tem mais janelas aqui).</summary>
        void RefreshPreview()
        {
            if (!PreviewVisible || _previewItem == null) return;
            if (!_items.Contains(_previewItem) || !CanPreview(_previewItem)) HidePreview();
            else ShowPreview(_previewItem);
        }

        void Click(DockItem it, bool shift)
        {
            HidePreview();
            try
            {
                switch (it.Kind)
                {
                    case DockKind.Start:
                        OpenStart();
                        break;
                    case DockKind.File:
                        OpenFile(it.Pin!.Target);
                        break;
                    case DockKind.Trash:
                        Native.Run("explorer.exe", Shell.RecycleBin);
                        break;
                    case DockKind.App:
                        // sem janela nesta tela mas aberto em outra: vai até ela (Shift abre outra)
                        var app = it.Running is { Windows.Count: > 0 } ? it.Running : it.AllRunning;
                        if (app == null || app.Windows.Count == 0 || shift)
                        {
                            Launch(it);
                            break;
                        }
                        var wins = app.Windows;
                        IntPtr fg = Native.GetForegroundWindow();
                        if (wins.Any(w => w.Hwnd == fg))
                        {
                            // já está na frente: uma janela = minimiza; várias = passa para a próxima
                            if (wins.Count == 1) Native.Minimize(fg);
                            else Native.Activate(wins[^1].Hwnd);
                        }
                        else
                        {
                            var target = wins.FirstOrDefault(w => !w.Minimized) ?? wins[0];
                            Native.Activate(target.Hwnd);
                        }
                        _tracker?.RefreshSoon();
                        break;
                }
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Abre a pasta (no Explorador) ou o arquivo (no app padrão).</summary>
        void OpenFile(string path)
        {
            try
            {
                if (Directory.Exists(path)) Native.Run("explorer.exe", "\"" + path + "\"");
                else if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                else _app.Notify("Não encontrado", path + " não existe mais. Arraste o ícone para fora do Dock para tirar.");
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                _app.Notify("Não foi possível abrir", Path.GetFileName(path) + ": " + ex.Message);
            }
        }

        // ================================================================== Iniciar

        /// <summary>O Iniciar do DockWin está aberto na tela deste Dock (o Dock não se esconde nem mostra o balão).</summary>
        bool LauncherHere => _app.LauncherMonitor != IntPtr.Zero && _app.LauncherMonitor == _hmon;

        internal IntPtr Monitor => _hmon;

        /// <summary>Botão Iniciar: abre (ou fecha) o Iniciar do DockWin nesta tela. Quem cuida dele é o <see cref="App"/>.</summary>
        void OpenStart()
        {
            HidePreview();
            _app.ToggleLauncher(this);
        }

        /// <summary>Onde o Iniciar abre: centrado na tela, logo acima da prateleira (mesmo com o Dock escondido).</summary>
        internal void LauncherAnchor(out int rightPx, out int bottomPx, out double scale)
        {
            double centerX = (_monitor.Left + _monitor.Right) / 2.0;
            rightPx = (int)Math.Round(centerX + LauncherWindow.PanelWidth * _scale / 2);
            bottomPx = (int)Math.Round(_winTopPx + (ShelfTop - _hide - 10) * _scale);
            scale = _scale;
        }

        /// <summary>O Iniciar fechou: o Dock volta a contar o tempo para se esconder a partir de agora.</summary>
        internal void LauncherClosed()
        {
            _lastInside = _clock.Elapsed.TotalSeconds;
            Kick();
        }

        void Launch(DockItem it)
        {
            string target = it.Pin?.Target ?? it.Running?.LaunchTarget ?? "";
            string args = it.Pin?.Args ?? "";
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
                if (_settings.BounceOnLaunch)
                {
                    it.BounceStart = _clock.Elapsed.TotalSeconds;
                    it.BounceEnd = -1;
                }
                _tracker?.RefreshSoon();
                Kick();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                _app.Notify("Não foi possível abrir", it.Name + ": " + ex.Message);
            }
        }

        // ================================================================== arrastar ícones

        void StartDrag()
        {
            HidePreview();
            _drag = _pressed;
            if (_drag == null) return;
            _dragOffsetX = _pressPoint.X - _drag.Left;
            _dragOffsetY = _pressPoint.Y - _drag.Top;
            // o ícone arrastado volta ao tamanho normal: centraliza no mouse (o separador não muda de tamanho)
            double k = _drag.Kind != DockKind.Separator && _drag.Size > 0 ? S / _drag.Size : 1;
            _dragOffsetX *= k;
            _dragOffsetY *= k;
        }

        void UpdateDrag()
        {
            if (_drag == null) return;
            _dragRemove = _mouseY < ShelfTop - S * 1.15;
            var apps = _items.Where(i => i.Movable && i != _drag).ToList();
            if (apps.Count == 0) return;
            int idx = apps.Count(a => (a.SlotLeft + a.SlotRight) / 2 < _mouseX);
            var currentApps = _items.Where(i => i.Movable).ToList();
            if (currentApps.IndexOf(_drag) == idx) return;
            _items.Remove(_drag);
            int at = idx < apps.Count ? _items.IndexOf(apps[idx]) : _items.IndexOf(apps[^1]) + 1;
            _items.Insert(at, _drag);
        }

        void EndDrag()
        {
            var it = _drag!;
            _drag = null;
            bool remove = _dragRemove;
            _dragRemove = false;
            if (remove)
            {
                if (it.Pin != null)
                {
                    if (!it.IsRunning) it.Vanish = true; // "puf"
                    _settings.Pinned.Remove(it.Pin);
                    _app.PinsChanged();
                    return;
                }
                it.JustDropped = true; // app aberto não fixado: volta para o lugar
                it.DropLeft = it.Left;
                it.DropTop = it.Top;
                Rebuild();
                return;
            }

            it.JustDropped = true;
            it.DropLeft = it.Left;
            it.DropTop = it.Top;
            // grava a nova ordem; um app aberto arrastado para o meio dos fixados vira fixado
            var order = new List<PinnedApp>();
            foreach (var i in _items.Where(i => i.Movable))
            {
                if (i.Pin != null) order.Add(i.Pin);
                else if (i == it && i.Running != null)
                {
                    bool beforeAPin = _items.SkipWhile(x => x != it).Skip(1).Any(x => x.Movable && x.Pin != null);
                    if (beforeAPin) order.Add(PinFromRunning(i.Running));
                }
            }
            // os fixados que este Dock não mostra (estão só na tela principal) ficam onde estavam
            var shown = _items.Where(i => i.Movable && i.Pin != null).Select(i => i.Pin!).ToHashSet();
            var queue = new Queue<PinnedApp>(order);
            var pins = new List<PinnedApp>();
            foreach (var p in _settings.Pinned)
            {
                if (!shown.Contains(p)) pins.Add(p);
                else if (queue.Count > 0) pins.Add(queue.Dequeue());
            }
            while (queue.Count > 0) pins.Add(queue.Dequeue());
            _settings.Pinned = pins;
            _app.PinsChanged();
        }

        static PinnedApp PinFromRunning(RunningApp r) => r.Packaged && r.AppId.Length > 0
            ? new PinnedApp { Target = Shell.AppsFolder + r.AppId, AppId = r.AppId }
            : new PinnedApp { Target = r.ExePath, ExePath = r.ExePath };

        static PinnedApp PinFromPath(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".lnk")
            {
                var (target, _, appId) = Shell.ReadShortcut(path);
                return new PinnedApp
                {
                    Target = path,
                    ExePath = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : "",
                    AppId = appId
                };
            }
            if (ext == ".exe") return new PinnedApp { Target = path, ExePath = path };
            return new PinnedApp { Target = path };
        }

        void SetPinned(DockItem it, bool pinned)
        {
            if (pinned && it.Pin == null && it.Running != null)
            {
                // entra no fim dos fixados
                _settings.Pinned.Add(PinFromRunning(it.Running));
            }
            else if (!pinned && it.Pin != null)
            {
                _settings.Pinned.Remove(it.Pin);
            }
            _app.PinsChanged();
        }

        // ================================================================== soltar arquivos

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Handled = true;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            var p = e.GetPosition(Root);
            _mouseX = p.X;
            _mouseY = p.Y;
            _hovering = true;
            _fileDragOver = true;
            _lastInside = _clock.Elapsed.TotalSeconds;
            var it = ItemAt(p.X);
            e.Effects = it?.Kind == DockKind.Trash ? DragDropEffects.Move
                : it?.IsApp == true && OpenWithExe(it) != null ? DragDropEffects.Copy
                : DragDropEffects.Link;
            Kick();
        }

        protected override void OnDragLeave(DragEventArgs e)
        {
            base.OnDragLeave(e);
            _hovering = false;
            _fileDragOver = false;
            Kick();
        }

        protected override void OnDrop(DragEventArgs e)
        {
            base.OnDrop(e);
            _fileDragOver = false;
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
            var it = ItemAt(e.GetPosition(Root).X);
            try
            {
                if (it?.Kind == DockKind.Trash)
                {
                    Shell.MoveToRecycleBin(paths);
                    _trashCount = -1;
                    return;
                }
                string? exe = it?.IsApp == true ? OpenWithExe(it) : null;
                if (exe != null)
                {
                    foreach (var path in paths)
                        Process.Start(new ProcessStartInfo(exe, "\"" + path + "\"") { UseShellExecute = true });
                    if (_settings.BounceOnLaunch && it != null) it.BounceStart = _clock.Elapsed.TotalSeconds;
                    Kick();
                    return;
                }

                // fixa (programa, atalho, pasta ou arquivo) no ponto em que foi solto
                var apps = _items.Where(i => i.Movable).ToList();
                double x = e.GetPosition(Root).X;
                // posição na lista completa (este Dock pode estar sem alguns fixados, que estão só na tela principal)
                var shownPins = apps.Where(a => a.Pin != null).Select(a => a.Pin!).ToList();
                int before = apps.Count(a => a.Pin != null && (a.SlotLeft + a.SlotRight) / 2 < x);
                int insertAt = before == 0
                    ? (shownPins.Count > 0 ? Math.Max(0, _settings.Pinned.IndexOf(shownPins[0])) : _settings.Pinned.Count)
                    : _settings.Pinned.IndexOf(shownPins[before - 1]) + 1;
                foreach (var path in paths)
                {
                    var pin = PinFromPath(path);
                    if (_settings.Pinned.Any(p => p.Key == pin.Key)) continue;
                    _settings.Pinned.Insert(Math.Clamp(insertAt, 0, _settings.Pinned.Count), pin);
                    insertAt++;
                }
                _app.PinsChanged();
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Executável que abre arquivos soltos no ícone (só apps comuns, não da Loja).</summary>
        static string? OpenWithExe(DockItem it)
        {
            string exe = it.Pin?.ExePath ?? "";
            if (exe.Length == 0 && it.Running is { Packaged: false } r) exe = r.ExePath;
            if (exe.Length == 0 || !File.Exists(exe)) return null;
            if (Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return null;
            return exe;
        }

        // ================================================================== menus

        static TextBlock Glyph(string g) => new()
        {
            Text = g,
            FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xCE))
        };

        static MenuItem Item(string header, string? glyph, Action click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (glyph != null) mi.Icon = Glyph(glyph);
            mi.Click += (_, _) =>
            {
                try { click(); }
                catch (Exception ex) { Log.Error(ex); }
            };
            return mi;
        }

        static MenuItem Check(string header, bool value, Action<bool> set)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = value };
            mi.Click += (_, _) => set(mi.IsChecked);
            return mi;
        }

        static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        /// <summary>Separador do usuário logo depois do item fixado (ou no fim dos fixados).</summary>
        void AddSeparatorAfter(PinnedApp? pin)
        {
            int at = pin == null ? -1 : _settings.Pinned.IndexOf(pin);
            _settings.Pinned.Insert(at < 0 ? _settings.Pinned.Count : at + 1, PinnedApp.NewSeparator());
            _app.PinsChanged();
        }

        void AddDockOptions(ContextMenu menu)
        {
            menu.Items.Add(Item("Adicionar separador", "", () => AddSeparatorAfter(null)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Check("Ampliação", _settings.Magnify, v => _app.ChangeSetting(s => s.Magnify = v)));
            menu.Items.Add(Check("Ocultar automaticamente", _settings.AutoHide, v => _app.ChangeSetting(s => s.AutoHide = v)));
            menu.Items.Add(Check("Esconder a barra de tarefas do Windows", _settings.HideTaskbar, v => _app.ChangeSetting(s => s.HideTaskbar = v)));
            menu.Items.Add(Check("Um Dock em cada tela", _settings.AllScreens, v => _app.ChangeSetting(s => s.AllScreens = v)));
            if (_settings.AllScreens)
                menu.Items.Add(Check("Cada tela com os seus apps", _settings.PerScreenApps, v => _app.ChangeSetting(s => s.PerScreenApps = v)));
            menu.Items.Add(Check("Prévia das janelas", _settings.WindowPreview, v => _app.ChangeSetting(s => s.WindowPreview = v)));
            menu.Items.Add(Check("Relógio", _settings.ClockWhere != IslandWhere.Hidden, v => _app.ChangeSetting(s => s.ClockWhere = v ? IslandWhere.Primary : IslandWhere.Hidden)));
            menu.Items.Add(Check("Rede e som", _settings.ControlsWhere != IslandWhere.Hidden, v => _app.ChangeSetting(s => s.ControlsWhere = v ? IslandWhere.Primary : IslandWhere.Hidden)));
            menu.Items.Add(Check("Gerenciador de Tarefas", _settings.TaskMgrWhere != IslandWhere.Hidden, v => _app.ChangeSetting(s => s.TaskMgrWhere = v ? IslandWhere.Primary : IslandWhere.Hidden)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Preferências do Dock…", "", _app.ShowPreferences));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Sair do DockWin", "", _app.Quit));
        }

        void ShowMenu(DockItem? it, Point at)
        {
            HidePreview();
            var menu = new ContextMenu();
            MenuCloser.Attach(menu); // fecha com clique fora (o DockWin está em segundo plano)
            switch (it?.Kind)
            {
                case DockKind.Start:
                    menu.Items.Add(Item("Abrir o Iniciar", "", OpenStart));
                    menu.Items.Add(Item("Configurações", "", () => Native.OpenUri("ms-settings:")));
                    menu.Items.Add(Item("Gerenciador de Tarefas", "", () => Native.Run("taskmgr.exe", "")));
                    menu.Items.Add(new Separator());
                    AddDockOptions(menu);
                    break;

                case DockKind.File:
                {
                    var fileItem = it!;
                    string target = fileItem.Pin!.Target;
                    bool isFolder = Directory.Exists(target);
                    menu.Items.Add(Item(isFolder ? "Abrir " + Short(fileItem.Name, 40) : "Abrir", isFolder ? "" : "", () => OpenFile(target)));
                    if (isFolder)
                    {
                        // os 10 itens mais recentes da pasta, como a pilha do macOS
                        try
                        {
                            var recent = new DirectoryInfo(target).EnumerateFileSystemInfos()
                                .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden))
                                .OrderByDescending(f => f.LastWriteTimeUtc).Take(10).ToList();
                            if (recent.Count > 0)
                            {
                                menu.Items.Add(new Separator());
                                foreach (var f in recent)
                                {
                                    string path = f.FullName;
                                    menu.Items.Add(Item(Short(f.Name, 46), f is DirectoryInfo ? "" : "", () => OpenFile(path)));
                                }
                            }
                        }
                        catch (Exception ex) { Log.Info("Pasta fixada: " + ex.Message); }
                    }
                    menu.Items.Add(new Separator());
                    if (isFolder || File.Exists(target))
                        menu.Items.Add(Item("Mostrar no Explorador", "", () => Native.ShowInExplorer(target)));
                    menu.Items.Add(Item("Adicionar separador depois", "", () => AddSeparatorAfter(fileItem.Pin)));
                    menu.Items.Add(Item("Remover do Dock", "", () => SetPinned(fileItem, false)));
                    break;
                }

                case DockKind.Separator when it!.Pin != null:
                {
                    var sepPin = it.Pin;
                    menu.Items.Add(Item("Remover separador", "", () =>
                    {
                        _settings.Pinned.Remove(sepPin);
                        _app.PinsChanged();
                    }));
                    menu.Items.Add(new Separator());
                    AddDockOptions(menu);
                    break;
                }

                case DockKind.Trash:
                    menu.Items.Add(Item("Abrir a Lixeira", "", () => Native.Run("explorer.exe", Shell.RecycleBin)));
                    menu.Items.Add(Item("Esvaziar a Lixeira…", "", () =>
                    {
                        Shell.EmptyRecycleBin();
                        _trashCount = -1;
                    }, Shell.RecycleBinCount() > 0));
                    break;

                case DockKind.App:
                    var item = it!;
                    // as janelas desta tela; sem nenhuma aqui, as das outras telas
                    var wins = (item.Running is { Windows.Count: > 0 } ? item.Running : item.AllRunning)?.Windows ?? new List<TrackedWindow>();
                    foreach (var w in wins)
                    {
                        IntPtr h = w.Hwnd;
                        string title = Native.GetTitle(h);
                        if (title.Length == 0) title = w.Title;
                        menu.Items.Add(Item(Short(title, 52) + (Native.IsIconic(h) ? "  (minimizada)" : ""), "", () => Native.Activate(h)));
                    }
                    if (wins.Count > 0) menu.Items.Add(new Separator());
                    menu.Items.Add(Item(wins.Count > 0 ? "Nova janela" : "Abrir", "", () => Launch(item)));
                    if (item.Pin != null) menu.Items.Add(Item("Adicionar separador depois", "", () => AddSeparatorAfter(item.Pin)));
                    if (item.Pin != null) menu.Items.Add(Item("Remover do Dock","", () => SetPinned(item, false)));
                    else menu.Items.Add(Item("Manter no Dock", "", () => SetPinned(item, true)));
                    string file = item.Pin?.ExePath.Length > 0 ? item.Pin.ExePath
                        : item.Pin != null && File.Exists(item.Pin.Target) ? item.Pin.Target
                        : item.Running is { Packaged: false } r ? r.ExePath : "";
                    if (file.Length > 0 && File.Exists(file))
                        menu.Items.Add(Item("Mostrar no Explorador", "", () => Native.ShowInExplorer(file)));
                    if (wins.Count > 0)
                    {
                        menu.Items.Add(new Separator());
                        var handles = wins.Select(w => w.Hwnd).ToList();
                        menu.Items.Add(Item(wins.Count == 1 ? "Fechar janela" : $"Fechar {wins.Count} janelas", "", () =>
                        {
                            foreach (var h in handles) Native.Close(h);
                            _tracker?.RefreshSoon();
                        }));
                    }
                    break;

                default:
                    AddDockOptions(menu);
                    break;
            }

            // acima do ícone (ou do ponto clicado), centralizado
            Rect anchor = it != null ? new Rect(it.Left, it.Top - 6, Math.Max(1, it.Size), Math.Max(1, it.Size))
                : new Rect(at.X, ShelfTop - 4, 1, 1);
            menu.PlacementTarget = Root;
            menu.Placement = PlacementMode.Top;
            menu.PlacementRectangle = anchor;
            menu.Opened += (_, _) => menu.HorizontalOffset = (anchor.Width - menu.ActualWidth) / 2 + 5;
            menu.Closed += (_, _) =>
            {
                _menuOpen = false;
                _lastInside = _clock.Elapsed.TotalSeconds;
                Kick();
            };
            _menuOpen = true;
            _pressed = null;
            menu.IsOpen = true;
            Kick();
        }

        // ================================================================== opções, barra do Windows, ocultar

        /// <summary>As preferências mudaram.</summary>
        internal void ApplySettings()
        {
            Rebuild();
            ApplyTaskbar();
            if (_settings.AutoHide)
            {
                _lastInside = _clock.Elapsed.TotalSeconds;
                _edgeTimer.Start();
            }
            else
            {
                _edgeTimer.Stop();
                _autoHidden = false;
            }
            UpdateBounds();
            Kick();
        }

        /// <summary>
        /// Só no Dock da tela principal, com a barra do Windows escondida por nós: a área de trabalho desta tela
        /// termina acima do esperado (o pé da tela, menos a faixa do Dock se ele reserva uma)? Então a barra do
        /// Windows perdeu o "ocultar automaticamente" e voltou a reservar a faixa dela (ver
        /// <see cref="TaskbarHider.Verify"/>). Confere pelo efeito porque o ABM_GETSTATE não é confiável.
        /// </summary>
        internal void CheckTaskbar(string why = "")
        {
            if (_demo || !IsPrimary || !_settings.HideTaskbar || !_settings.TaskbarHiddenByUs) return;
            try
            {
                if (TaskbarHider.ExplorerTray() == IntPtr.Zero) return; // Explorer reiniciando: o TaskbarCreated cuida
                var mon = Native.MonitorAt((_monitor.Left + _monitor.Right) / 2, (_monitor.Top + _monitor.Bottom) / 2);
                if (!Native.MonitorRects(mon, out var bounds, out var work)) return;
                int expected = bounds.Bottom - (_appBar?.Registered == true ? _reservedPx : 0);
                bool reserving = work.Bottom < expected - 4;
                TaskbarHider.Verify(_settings, reserving, why);
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        void ApplyTaskbar()
        {
            // a barra do Windows é uma só: quem cuida dela é o Dock da tela principal
            if (_demo || !IsPrimary) return;
            bool wasHidden = _settings.TaskbarHiddenByUs;
            bool registered = _app.AnyAppBarRegistered; // algum Dock registrado: o pedido ao Explorer não pode travar esta thread
            if (_settings.HideTaskbar) TaskbarHider.Hide(_settings, registered);
            else TaskbarHider.Restore(_settings, registered);
            // a área de trabalho do Windows muda um pouco depois: reposiciona de novo
            if (wasHidden != _settings.TaskbarHiddenByUs || _settings.HideTaskbar)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    UpdateBounds();
                };
                t.Start();
            }
        }

        void EdgeTick()
        {
            if (!_settings.AutoHide || !IsVisible) return;
            double now = _clock.Elapsed.TotalSeconds;
            // "só com janela maximizada": com janelas na tela, mas nenhuma maximizada, o Dock fica à mostra;
            // tela vazia (nenhuma janela, ou só minimizadas) esconde como sempre
            bool stay = _settings.AutoHideOnlyMaximized && !MaximizedHere(now) && _windowsHere
                || StartMenuHere(now) // menu Iniciar (ou a pesquisa) aberto nesta tela
                || LauncherHere; // Iniciar do DockWin aberto nesta tela
            if (_autoHidden)
            {
                // mouse no pé da tela, embaixo do Dock ou da ilha de status
                if (stay || Native.GetCursorPos(out var p) && (p.Y >= _winBottomPx - 2 &&
                    (p.X >= _winLeftPx && p.X <= _winRightPx || _status != null && p.X >= _status.LeftPx && p.X <= _monitor.Right)
                    // ou em cima da pílula do Dock escondido
                    || p.Y >= _winBottomPx - (int)Math.Ceiling((PeekBottom + 9 + 6) * _scale) && p.X >= _peekLeftPx && p.X <= _peekRightPx))
                {
                    _autoHidden = false;
                    _lastInside = now;
                    Kick();
                }
            }
            else
            {
                // mouse no Dock, num menu ou na prévia das janelas: o Dock fica
                if (stay || _hovering || _menuOpen || _drag != null || _pressed != null || _fileDragOver || _previewHold || PreviewVisible || _status?.Busy == true) _lastInside = now;
                else if (now - _lastInside > 0.7)
                {
                    _autoHidden = true;
                    Kick();
                }
            }
        }

        double _startCheckedAt = -1;
        bool _startCached;
        static readonly string[] StartProcesses = { "startmenuexperiencehost", "searchhost", "searchapp", "shellexperiencehost" };

        /// <summary>O menu Iniciar (ou a pesquisa) está aberto neste monitor: é a janela da frente.</summary>
        bool StartMenuHere(double now)
        {
            if (now - _startCheckedAt < 0.2) return _startCached;
            _startCheckedAt = now;
            _startCached = false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || Native.MonitorOf(fg) != _hmon) return false;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            string exe = Path.GetFileNameWithoutExtension(Native.GetProcessPath(pid)).ToLowerInvariant();
            return _startCached = Array.IndexOf(StartProcesses, exe) >= 0;
        }

        double _maxCheckedAt = -1;
        bool _maxCached;
        /// <summary>Há janela de app à mostra (visível, não minimizada) neste monitor (atualizado por <see cref="MaximizedHere"/>).</summary>
        bool _windowsHere;

        /// <summary>
        /// Alguma janela de app maximizada (visível, não minimizada) neste monitor; de quebra, atualiza
        /// <see cref="_windowsHere"/>. Olha as janelas do <see cref="WindowTracker"/>, mas o estado e o monitor ao vivo
        /// (maximizar e arrastar de tela não avisam o tracker).
        /// </summary>
        bool MaximizedHere(double now)
        {
            if (now - _maxCheckedAt < 0.25) return _maxCached;
            _maxCheckedAt = now;
            _maxCached = _windowsHere = false;
            if (_tracker == null) return false;
            foreach (var app in _tracker.Apps)
                foreach (var w in app.Windows)
                {
                    if (Native.IsIconic(w.Hwnd) || !Native.IsWindowVisible(w.Hwnd) || Native.MonitorOf(w.Hwnd) != _hmon) continue;
                    _windowsHere = true;
                    if (IsZoomed(w.Hwnd) || SnappedToBottom(w.Hwnd)) return _maxCached = true;
                }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowArranged(IntPtr hwnd);
        static bool _noArrangedApi;

        /// <summary>
        /// Janela encaixada pelo Windows (metade, quarto, layouts de encaixe) que chega ao pé da tela, onde o Dock
        /// ficaria por cima dela. Encaixada só em cima (quarto de cima) não conta: o Dock não a cobre.
        /// </summary>
        bool SnappedToBottom(IntPtr hwnd)
        {
            bool arranged;
            try { arranged = !_noArrangedApi && IsWindowArranged(hwnd); }
            catch (EntryPointNotFoundException) { _noArrangedApi = true; arranged = false; }
            if (!arranged) return false;
            // a borda invisível de redimensionar passa alguns px do limite: margem folgada
            return Native.GetWindowRect(hwnd, out var r) && r.Bottom >= _winBottomPx - (int)Math.Ceiling(16 * _scale);
        }

        /// <summary>A cada segundo: tela cheia, barra do Windows que voltou, ícone da Lixeira.</summary>
        void SlowTick()
        {
            try
            {
                _fsPoll = TopWindowIsFullscreen(out _fsWindow);
                UpdateFullscreen();
                if (_settings.HideTaskbar && IsPrimary)
                {
                    TaskbarHider.Reapply();
                    // esconder a janela não basta: sem o "ocultar automaticamente" a faixa dela continua reservada
                    if (++_taskbarChecks % 3 == 0)
                    {
                        CheckTaskbar();
                        TaskbarNotice.Sweep(); // garantia, se o gancho não avisou (tela bloqueada)
                    }
                }
                if (_settings.ShowTrash && ++_slowTicks % 3 == 0)
                {
                    long count = Shell.RecycleBinCount();
                    if ((count == 0) != (_trashCount == 0) || _trashCount < 0)
                    {
                        _trashCount = count;
                        var trash = _items.FirstOrDefault(i => i.Kind == DockKind.Trash);
                        if (trash != null) trash.Image.Source = Shell.GetIcon(Shell.RecycleBin, refresh: true) ?? GenericIcon;
                    }
                }
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>
        /// Há um app em tela cheia neste monitor (jogo, vídeo, F11), com ou sem o foco: percorre as janelas de cima para
        /// baixo (ordem do <c>EnumWindows</c>) e olha a primeira janela de app comum desta tela. As que ficam sempre por
        /// cima (<c>TOPMOST</c>) e não cobrem a tela (miniplayer, widget) não decidem: o que está embaixo delas pode
        /// estar em tela cheia. Camadas de captura, janelas de ferramenta e as nossas não contam.
        /// </summary>
        bool TopWindowIsFullscreen(out IntPtr found)
        {
            IntPtr result = IntPtr.Zero;
            bool fs = false;
            uint self = (uint)Environment.ProcessId;
            Native.EnumWindows((h, _) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == self) return true;
                if (!Native.GetWindowRect(h, out var r)) return true;
                if (r.Right <= _monitor.Left || r.Left >= _monitor.Right || r.Bottom <= _monitor.Top || r.Top >= _monitor.Bottom) return true;
                if (r.Right - r.Left < 80 || r.Bottom - r.Top < 80) return true;
                string cls = Native.GetClass(h);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false; // chegou na área de trabalho
                if (IsOverlay(h)) return true;
                if (CoversMonitor(h, r))
                {
                    fs = true;
                    result = h;
                    return false;
                }
                // janela comum que não cobre a tela: ela está por cima do resto, então não há tela cheia à mostra
                return (Native.GetExStyle(h) & WS_EX_TOPMOST) != 0;
            }, IntPtr.Zero);
            found = result;
            return fs;
        }

        /// <summary>
        /// Cobre o monitor inteiro como tela cheia. Maximizada comum não conta: tem barra de título e passa das bordas
        /// (ou para na faixa do Dock). O Chrome em tela cheia continua "maximizado", mas sem barra de título.
        /// </summary>
        bool CoversMonitor(IntPtr h, RECT r)
        {
            bool covers = r.Left <= _monitor.Left && r.Top <= _monitor.Top && r.Right >= _monitor.Right && r.Bottom >= _monitor.Bottom;
            if (!covers) return false;
            if (!IsZoomed(h)) return true;
            // "maximizada" em tela cheia: sem barra de título e do tamanho exato da tela (a maximizada de verdade,
            // mesmo a de app sem moldura, passa das bordas pela borda invisível de redimensionar)
            const long WS_CAPTION = 0x00C00000;
            bool exact = r.Left == _monitor.Left && r.Top == _monitor.Top && r.Right == _monitor.Right && r.Bottom == _monitor.Bottom;
            return exact && (Native.GetStyle(h) & WS_CAPTION) != WS_CAPTION;
        }
        const long WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;

        /// <summary>Ferramentas de captura de tela (recorte, gravação de vídeo) e afins.</summary>
        static readonly HashSet<string> CaptureProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "ScreenClippingHost", "SnippingTool", "ScreenSketch", "ShareX", "Snagit32", "SnagitEditor", "SnagitCapture",
            "Greenshot", "Lightshot", "Flameshot", "PicPick", "Screenpresso", "Monosnap", "Loom", "obs64", "bdcam",
            "PowerToys.MeasureTool", "PowerToys.TextExtractor", "PowerToys.ScreenRuler", "GameBar", "XboxGameBarWidgets",
        };

        /// <summary>
        /// Camada por cima da tela que não é um app em tela cheia: a tela escurecida da captura (recorte, gravar vídeo),
        /// réguas, seletores de região. São transparentes/em camadas, de ferramenta ou sem foco, ou de um app de captura.
        /// Com elas na frente o Dock NÃO se esconde (aparece na gravação, como a barra do Windows).
        /// </summary>
        static bool IsOverlay(IntPtr hwnd)
        {
            long ex = Native.GetExStyle(hwnd);
            if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            string exe = Path.GetFileNameWithoutExtension(Native.GetProcessPath(pid));
            return CaptureProcesses.Contains(exe);
        }

        /// <summary>Para o log: qual janela fez o Dock se esconder (classe, processo, estilo).</summary>
        static string Describe(IntPtr hwnd)
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            return $"classe={Native.GetClass(hwnd)} processo={Path.GetFileName(Native.GetProcessPath(pid))} ex=0x{Native.GetExStyle(hwnd):X} titulo={Native.GetTitle(hwnd)}";
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsZoomed(IntPtr hwnd);

        bool _hiddenForFullscreen;
        IntPtr _fsWindow;
        bool _hiddenEmpty;

        void UpdateFullscreen()
        {
            // o aviso de tela cheia do Windows pode vir de outro monitor (só vale se a janela da frente está neste)
            // e também chega com a camada da captura de tela (essa não esconde o Dock)
            IntPtr fg = Native.GetForegroundWindow();
            bool fs = _fsPoll || _fsAppBar && fg != IntPtr.Zero && Native.MonitorOf(fg) == _hmon && !IsOverlay(fg);
            if (fs == _hiddenForFullscreen) return;
            _hiddenForFullscreen = fs;
            if (fs)
            {
                Log.Info($"Dock escondido (tela cheia) em {DeviceName}: {Describe(_fsPoll ? _fsWindow : fg)}");
                HidePreview();
                Native.ShowWindow(_hwnd, Native.SW_HIDE);
                _status?.SetVisible(false);
            }
            else if (!_hiddenEmpty)
            {
                Native.ShowWindow(_hwnd, Native.SW_SHOWNA);
                UpdateBounds();
            }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SETTINGCHANGE = 0x001A, WM_DISPLAYCHANGE = 0x007E, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
            if (_appBar != null && _appBar.Handle(msg, wParam, lParam))
            {
                handled = true;
                return IntPtr.Zero;
            }
            if (msg == WM_MOUSEACTIVATE)
            {
                // clicar no Dock não tira o foco do app da frente
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            if (_taskbarCreatedMsg != 0 && msg == (int)_taskbarCreatedMsg && !_app.OwnTaskbarCreated)
            {
                // o Explorer reiniciou: perdeu o registro da barra e mostrou a barra de tarefas de novo
                _appBar?.Forget();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    if (_settings.HideTaskbar && IsPrimary) TaskbarHider.Hide(_settings, background: _app.AnyAppBarRegistered);
                    UpdateBounds();
                };
                t.Start();
            }
            else if (msg == WM_SETTINGCHANGE && wParam.ToInt32() == 0x2F /* SPI_SETWORKAREA */ || msg == WM_DISPLAYCHANGE)
            {
                ScheduleBounds();
            }
            return IntPtr.Zero;
        }

        // ================================================================== modo --captura

        /// <summary>Marca uns apps como abertos e simula o mouse em cima do terceiro app (para o print).</summary>
        internal void PrepareCapture(int hoverApp)
        {
            var apps = _items.Where(i => i.IsApp).ToList();
            for (int i = 0; i < apps.Count; i++)
            {
                if (i is 0 or 1 or 3)
                {
                    var r = new RunningApp { Key = "demo" + i, HasForeground = i == 1 };
                    r.Windows.Add(new TrackedWindow { Title = apps[i].Name });
                    apps[i].Running = r;
                    UpdateDot(apps[i]);
                }
            }
            Layout(0);
            if (hoverApp >= 0 && hoverApp < apps.Count)
            {
                _hovering = true;
                _h = 1;
                _mouseX = (apps[hoverApp].SlotLeft + apps[hoverApp].SlotRight) / 2;
                _mouseY = ShelfTop + ShelfH / 2;
            }
            Layout(0);
        }

        internal void SaveImage(string file)
        {
            const double k = 2;
            Root.Background = new LinearGradientBrush(Color.FromRgb(0x1F, 0x3B, 0x73), Color.FromRgb(0x7B, 0x3F, 0x8C), 20);
            Root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(CanvasW * k), (int)Math.Ceiling(CanvasH * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
            bmp.Render(Root);
            Root.Background = null;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(file);
            enc.Save(fs);
        }

        // ================================================================== ícones desenhados

        static T Freeze<T>(T f) where T : Freezable
        {
            f.Freeze();
            return f;
        }

        /// <summary>Iniciar: quadrado com o degradê da marca e uma grade 2×2.</summary>
        static ImageSource MakeStartIcon()
        {
            var g = new DrawingGroup();
            var brand = new LinearGradientBrush(Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0x5E, 0x5C, 0xE6), new Point(0, 0), new Point(1, 1));
            g.Children.Add(new GeometryDrawing(brand, null, new RectangleGeometry(new Rect(6, 6, 88, 88), 22, 22)));
            var gloss = new LinearGradientBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 90);
            g.Children.Add(new GeometryDrawing(gloss, null, new RectangleGeometry(new Rect(6, 6, 88, 44), 22, 22)));
            var white = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
            const double cell = 19, gap = 6, start = 50 - cell - gap / 2;
            for (int row = 0; row < 2; row++)
                for (int col = 0; col < 2; col++)
                    g.Children.Add(new GeometryDrawing(white, null,
                        new RectangleGeometry(new Rect(start + col * (cell + gap), start + row * (cell + gap), cell, cell), 5, 5)));
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
            return Freeze(new DrawingImage(g));
        }

        /// <summary>Ícone genérico (app sem ícone).</summary>
        static ImageSource MakeGenericIcon()
        {
            var g = new DrawingGroup();
            var bg = new LinearGradientBrush(Color.FromRgb(0x5A, 0x5A, 0x62), Color.FromRgb(0x2E, 0x2E, 0x34), 90);
            g.Children.Add(new GeometryDrawing(bg, null, new RectangleGeometry(new Rect(6, 6, 88, 88), 22, 22)));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 5);
            g.Children.Add(new GeometryDrawing(null, pen, new RectangleGeometry(new Rect(30, 32, 40, 36), 6, 6)));
            g.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(30, 44), new Point(70, 44))));
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
            return Freeze(new DrawingImage(g));
        }
    }
}
