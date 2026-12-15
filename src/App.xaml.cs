using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace DockWin
{
    public partial class App : Application
    {
        const string MutexName = "DockWin.SingleInstance";
        const string ShowEventName = "DockWin.Abrir";
        const string QuitEventName = "DockWin.Sair";

        Mutex? _mutex;
        bool _ownsMutex;
        EventWaitHandle? _showEvent, _quitEvent;
        Settings _settings = new();
        WindowTracker? _tracker;
        /// <summary>Um Dock por monitor (ou só o da tela principal, com "Um Dock em cada tela" desligado).</summary>
        readonly List<DockWindow> _docks = new();
        readonly DispatcherTimer _screensDebounce = new() { Interval = TimeSpan.FromMilliseconds(800) };
        TrayIcon? _tray;
        PreferencesWindow? _prefs;
        ToastWindow? _toast;
        Updater? _updater;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // --captura <pasta>: salva dock.png, preferencias.png e o Iniciar do DockWin (pasta de dados temporária) e fecha
            int cap = Array.FindIndex(e.Args, a => a.Equals("--captura", StringComparison.OrdinalIgnoreCase));
            if (cap >= 0 && cap + 1 < e.Args.Length)
            {
                Capture(e.Args[cap + 1]);
                return;
            }

            // --listar <arquivo>: grava os apps abertos como o Dock os enxerga (diagnóstico) e fecha
            int list = Array.FindIndex(e.Args, a => a.Equals("--listar", StringComparison.OrdinalIgnoreCase));
            if (list >= 0 && list + 1 < e.Args.Length)
            {
                ListApps(e.Args[list + 1]);
                return;
            }

            bool quitOther =Array.Exists(e.Args, a => a.Equals("--sair", StringComparison.OrdinalIgnoreCase));
            _mutex = new Mutex(true, MutexName, out _ownsMutex);
            if (!_ownsMutex || quitOther)
            {
                // já está rodando: pede para a outra cópia abrir as preferências (ou sair, com --sair) e sai
                try
                {
                    if (EventWaitHandle.TryOpenExisting(quitOther ? QuitEventName : ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
                }
                catch { /* ignore */ }
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error(args.Exception);
                args.Handled = true;
            };
            // caiu de vez: devolve a barra de tarefas do Windows antes de morrer
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex) Log.Error(ex);
                TaskbarHider.Restore(_settings, background: true, waitMs: 2000);
            };
            SessionEnding += (_, _) =>
            {
                StopTrayIcons();
                TaskbarHider.Restore(_settings, background: true, waitMs: 2000);
            };

            _settings = Settings.Load(out bool firstRun);
            // fechado à força com a barra escondida e a opção desligada depois: devolve agora
            if (_settings.TaskbarHiddenByUs && !_settings.HideTaskbar) TaskbarHider.Restore(_settings);
            if (firstRun) _settings.Save();

            _tracker = new WindowTracker();
            SyncDocks();
            _tracker.Start();
            // monitor ligado/desligado ou trocado de principal: um Dock para cada tela de novo
            _screensDebounce.Tick += (_, _) =>
            {
                _screensDebounce.Stop();
                SyncDocks();
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            _tray = new TrayIcon(this, _settings);
            ListenForSecondInstance();
            SyncWinKey();
            // lista de apps e fixados do Iniciar (uns segundos, em segundo plano): o primeiro Iniciar já abre completo
            Dispatcher.BeginInvoke(() => _ = AppCatalog.LoadAsync(TimeSpan.Zero), DispatcherPriority.ApplicationIdle);

            // fixados da barra do Windows: agora e sempre que mudarem
            SyncWindowsPins();
            _windowsPinsTimer.Tick += (_, _) => SyncWindowsPins();
            _windowsPinsTimer.Start();
            // a bandeja por último, com o Dock e a ilha prontos (os ícones chegam aos poucos)
            Dispatcher.BeginInvoke(SyncTrayIcons, DispatcherPriority.ApplicationIdle);

            _updater = new Updater(() => _settings.AutoUpdate, Notify, Quit);
            _updater.Start();
            if (Updater.TakeUpdatedMarker(out _)) Notify("DockWin atualizado", "Versão " + Updater.CurrentText + " instalada.");

            if (firstRun)
            {
                if (Settings.DevFolder == null) AutoStart.Set(true);
                ShowPreferences();
            }
            else if (AutoStart.IsEnabled() && Settings.DevFolder == null)
            {
                AutoStart.Set(true); // regrava o caminho: se o exe mudou de pasta, continua iniciando com o Windows
            }
        }

        void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
        {
            _screensDebounce.Stop();
            _screensDebounce.Start();
        });

        // ================================================================== Iniciar do DockWin

        LauncherWindow? _launcher;
        IntPtr _launcherMon;
        DateTime _launcherClosedAt;
        WinKeyHook? _winKey;

        /// <summary>Monitor onde o Iniciar do DockWin está aberto (zero = fechado).</summary>
        internal IntPtr LauncherMonitor => _launcher != null ? _launcherMon : IntPtr.Zero;

        /// <summary>
        /// Abre o Iniciar do DockWin na tela do Dock (ou na tela do mouse, com <paramref name="dock"/> nulo: tecla
        /// Windows). Aberto na mesma tela, fecha; aberto em outra, muda de tela.
        /// </summary>
        internal void ToggleLauncher(DockWindow? dock)
        {
            IntPtr mon;
            if (dock != null) mon = dock.Monitor;
            else
            {
                Native.GetCursorPos(out var p);
                mon = Native.MonitorAt(p.X, p.Y);
                dock = _docks.FirstOrDefault(d => d.Monitor == mon);
            }
            if (_launcher != null)
            {
                bool same = _launcherMon == mon;
                _launcher.Close();
                if (same) return;
            }
            // o clique no botão que tirou o foco do painel (e por isso o fechou) não reabre
            else if (dock != null && (DateTime.UtcNow - _launcherClosedAt).TotalMilliseconds < 400) return;

            int right, bottom;
            double scale;
            if (dock != null) dock.LauncherAnchor(out right, out bottom, out scale);
            else
            {
                // tela sem Dock (cada tela com os seus apps e nenhum aberto nela): centrado, perto do pé
                Native.GetCursorPos(out var p);
                var b = WinForms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y)).Bounds;
                scale = Native.ScaleAt(p.X, p.Y);
                right = (int)Math.Round(b.Left + b.Width / 2.0 + LauncherWindow.PanelWidth * scale / 2);
                bottom = (int)Math.Round(b.Bottom - 24 * scale);
            }
            var w = new LauncherWindow();
            var owner = dock;
            w.Closed += (_, _) =>
            {
                if (_launcher == w)
                {
                    _launcher = null;
                    _launcherClosedAt = DateTime.UtcNow;
                }
                owner?.LauncherClosed();
            };
            _launcher = w;
            _launcherMon = mon;
            w.ShowAt(right, bottom, scale);
        }

        /// <summary>Liga/desliga a tecla Windows → Iniciar do DockWin, conforme a opção.</summary>
        void SyncWinKey()
        {
            bool want = _settings.WinKeyOpensLauncher && !IsQuitting;
            if (want && _winKey == null)
                _winKey = new WinKeyHook(() => Dispatcher.BeginInvoke(() => ToggleLauncher(null)));
            else if (!want && _winKey != null)
            {
                _winKey.Dispose();
                _winKey = null;
            }
        }

        /// <summary>A lista de fixados mudou num Dock: grava e atualiza os Docks de todas as telas.</summary>
        internal void PinsChanged()
        {
            _settings.Save();
            foreach (var d in _docks.ToList()) d.Rebuild();
        }

        // ================================================================== fixados da barra do Windows

        readonly DispatcherTimer _windowsPinsTimer = new() { Interval = TimeSpan.FromSeconds(3) };
        byte[]? _windowsPinsRaw;

        /// <summary>Os fixados da barra do Windows mudaram (ou a opção ligou): leva para o Dock.</summary>
        void SyncWindowsPins(bool force = false)
        {
            if (IsQuitting || !_settings.FollowWindowsPins) return;
            try
            {
                var raw = WindowsPins.RawList();
                if (!force && _windowsPinsRaw != null && raw.AsSpan().SequenceEqual(_windowsPinsRaw)) return;
                _windowsPinsRaw = raw;
                if (WindowsPins.Sync(_settings, WindowsPins.Read(raw))) PinsChanged();
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        // ================================================================== ícones da bandeja

        /// <summary>Bandeja nossa (ManagedShell), ligada só com a barra do Windows escondida e a ilha à mostra.</summary>
        internal TrayHost? TrayIcons { get; private set; }
        /// <summary>A bandeja foi ligada ou desligada (a ilha refaz os ícones).</summary>
        internal event Action? TrayIconsChanged;
        DateTime _ownTaskbarCreatedUntil;

        /// <summary>
        /// O "TaskbarCreated" que chegou foi o da nossa bandeja ao ligar/desligar (ela avisa os apps para mandarem os
        /// ícones), não o Explorer reiniciando: o Dock não deve refazer o registro da faixa por causa dele.
        /// </summary>
        internal bool OwnTaskbarCreated => DateTime.UtcNow < _ownTaskbarCreatedUntil;

        bool WantTray => !IsQuitting && _settings.TrayWanted;

        internal void SyncTrayIcons()
        {
            if (!WantTray && TrayIcons == null && _settings.TrayHostedByUs)
            {
                // caiu com a bandeja ligada: os apps ainda acham que os ícones estão com a gente
                _ownTaskbarCreatedUntil = DateTime.UtcNow.AddSeconds(3);
                Native.SendNotifyMessage(Native.HWND_BROADCAST, Native.RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
                _settings.TrayHostedByUs = false;
                _settings.Save();
            }
            if (WantTray == (TrayIcons != null)) return;
            _ownTaskbarCreatedUntil = DateTime.UtcNow.AddSeconds(3);
            if (TrayIcons == null)
            {
                try
                {
                    _settings.TrayHostedByUs = true;
                    _settings.Save();
                    TrayIcons = new TrayHost(_settings);
                    Log.Info("Bandeja: ligada");
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                    TrayIcons = null;
                }
            }
            else StopTrayIcons();
            TrayIconsChanged?.Invoke();
            // a ilha de uma tela pode existir só pela bandeja: os Docks refazem a deles
            foreach (var d in _docks.ToList()) d.UpdateBounds();
        }

        void StopTrayIcons()
        {
            if (TrayIcons == null) return;
            _ownTaskbarCreatedUntil = DateTime.UtcNow.AddSeconds(3);
            var t = TrayIcons;
            TrayIcons = null;
            t.Dispose(); // os apps devolvem os ícones ao Explorer
            _settings.TrayHostedByUs = false;
            _settings.Save();
            Log.Info("Bandeja: desligada");
        }

        /// <summary>Algum Dock está registrado como appbar (pedidos ao Explorer precisam ir numa thread separada).</summary>
        internal bool AnyAppBarRegistered => _docks.Any(d => d.AppBarRegistered);

        /// <summary>Abre um Dock em cada monitor que não tem e fecha os dos monitores que sumiram.</summary>
        void SyncDocks()
        {
            if (IsQuitting || _tracker == null) return;
            try
            {
                var screens = WinForms.Screen.AllScreens;
                var primary = WinForms.Screen.PrimaryScreen ?? screens.FirstOrDefault();
                var wanted = (_settings.AllScreens ? screens : primary == null ? Array.Empty<WinForms.Screen>() : new[] { primary })
                    .Select(s => s.DeviceName).ToList();
                foreach (var d in _docks.Where(d => !wanted.Contains(d.DeviceName)).ToList())
                {
                    _docks.Remove(d);
                    d.ReleaseAppBar();
                    d.CloseForGood();
                }
                // a principal primeiro: ela cuida da barra do Windows
                foreach (var name in wanted.OrderByDescending(n => n == primary?.DeviceName))
                {
                    if (_docks.Any(d => d.DeviceName == name)) continue;
                    var dock = new DockWindow(this, _settings, _tracker, name);
                    _docks.Add(dock);
                    dock.Show();
                }
                foreach (var d in _docks) d.UpdateBounds();
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        void ListenForSecondInstance()
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
            var show = _showEvent;
            var quit = _quitEvent;
            var thread = new Thread(() =>
            {
                try
                {
                    var handles = new WaitHandle[] { show, quit };
                    while (true)
                    {
                        int i = WaitHandle.WaitAny(handles);
                        if (i == 0) Dispatcher.BeginInvoke(ShowPreferences);
                        else
                        {
                            Dispatcher.BeginInvoke(Quit);
                            return;
                        }
                    }
                }
                catch { /* fechando */ }
            }) { IsBackground = true, Name = "DockWin.Abrir" };
            thread.Start();
        }

        public void ShowPreferences()
        {
            if (_prefs != null)
            {
                _prefs.Refresh();
                if (_prefs.WindowState == WindowState.Minimized) _prefs.WindowState = WindowState.Normal;
                _prefs.Activate();
                return;
            }
            _prefs = new PreferencesWindow(this, _settings);
            _prefs.Closed += (_, _) => _prefs = null;
            _prefs.Show();
            _prefs.Activate();
        }

        /// <summary>Muda uma opção, grava e aplica no Dock na hora.</summary>
        internal void ChangeSetting(Action<Settings> change)
        {
            change(_settings);
            _settings.Normalize();
            _settings.Save();
            SyncDocks();
            // primeiro os Docks das outras telas (registram/soltam a faixa), por último o principal (cuida da barra do Windows)
            foreach (var d in _docks.OrderBy(d => d.IsPrimary).ToList()) d.ApplySettings();
            SyncTrayIcons(); // depois da barra do Windows: a nossa bandeja só liga com ela escondida
            SyncWindowsPins(force: true);
            SyncWinKey();
            _prefs?.Refresh();
        }

        ToastWindow Toast
        {
            get
            {
                if (_toast == null)
                {
                    _toast = new ToastWindow();
                    _toast.Clicked += ShowPreferences;
                }
                return _toast;
            }
        }

        /// <summary>Aviso do próprio app no canto da tela.</summary>
        public void Notify(string title, string body) => Toast.ShowMessage("", title, body);

        public void CheckForUpdates() => _ = _updater?.CheckAsync(manual: true);

        /// <summary>
        /// --captura pasta: Dock com os apps padrão (sem ler as janelas reais), mouse simulado no terceiro app,
        /// e a janela de preferências. Pasta de dados temporária; nada do usuário é lido nem gravado.
        /// </summary>
        /// <summary>--captura: o Iniciar do DockWin (iniciar.png) e uma pesquisa (iniciar-pesquisa.png). Lê os apps instalados.</summary>
        async void CaptureLauncher(string folder)
        {
            try
            {
                await AppCatalog.LoadAsync(TimeSpan.Zero);
                new LauncherWindow().Capture(Path.Combine(folder, "iniciar.png"), "", () =>
                    new LauncherWindow().Capture(Path.Combine(folder, "iniciar-pesquisa.png"), "conf", Shutdown));
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(folder, "captura.erro.txt"), ex.ToString());
                Shutdown();
            }
        }

        void Capture(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                Settings.FolderOverride = Path.Combine(Path.GetTempPath(), "DockWin-captura-" + Guid.NewGuid().ToString("N"));
                _settings = Settings.CreateDefault();
                var dock = new DockWindow(this, _settings, null, WinForms.Screen.PrimaryScreen?.DeviceName ?? "", demo: true);
                dock.Show();
                var prefs = new PreferencesWindow(this, _settings) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
                prefs.Show();
                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        dock.PrepareCapture(2);
                        dock.SaveImage(Path.Combine(folder, "dock.png"));
                        prefs.SaveImage(Path.Combine(folder, "preferencias.png"));
                        prefs.SaveImage(Path.Combine(folder, "preferencias-ilha.png"), scroll: 470); // relógio, rede e som, bandeja
                    }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(folder, "captura.erro.txt"), ex.ToString()); }
                    CaptureLauncher(folder);
                }, DispatcherPriority.ApplicationIdle);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(folder, "captura.erro.txt"), ex.ToString());
                Shutdown();
            }
        }

        /// <summary>Saindo de verdade (a janela do Dock só fecha por aqui).</summary>
        internal bool IsQuitting { get; private set; }

        /// <summary>--listar: uma linha por app aberto (chave, exe, ID de app, de onde vem o ícone, janelas).</summary>
        void ListApps(string file)
        {
            try
            {
                var tracker = new WindowTracker();
                tracker.Refresh();
                var sb = new System.Text.StringBuilder();
                foreach (var a in tracker.Apps)
                {
                    sb.AppendLine($"{a.Key}");
                    sb.AppendLine($"  exe={a.ExePath}");
                    sb.AppendLine($"  appId={a.AppId} loja={a.Packaged} icone={a.IconSource} temIcone={Shell.GetIcon(a.IconSource) != null} nome={Shell.GetDisplayName(a.IconSource)}");
                    foreach (var w in a.Windows) sb.AppendLine($"  janela {w.Hwnd} classe={Native.GetClass(w.Hwnd)} minimizada={w.Minimized} titulo={w.Title}");
                }
                File.WriteAllText(file, sb.ToString());
            }
            catch (Exception ex) { File.WriteAllText(file, ex.ToString()); }
            Shutdown();
        }

        public void Quit()
        {
            if (IsQuitting) return;
            IsQuitting = true;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _screensDebounce.Stop();
            _windowsPinsTimer.Stop();
            _winKey?.Dispose();
            _winKey = null;
            _launcher?.Close();
            // antes de tudo: com a nossa bandeja ligada, os pedidos ao Explorer passariam por ela (nesta thread)
            StopTrayIcons();
            foreach (var d in _docks) d.ReleaseAppBar(); // primeiro: senão o Explorer espera o Dock e o Dock espera o Explorer
            TaskbarHider.Restore(_settings);
            _tray?.Dispose();
            _tray = null;
            foreach (var d in _docks.ToList()) d.Close();
            _docks.Clear();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _winKey?.Dispose();
            StopTrayIcons();
            TaskbarHider.Restore(_settings);
            _tray?.Dispose();
            _tracker?.Dispose();
            _showEvent?.Dispose();
            _quitEvent?.Dispose();
            if (_ownsMutex)
            {
                try { _mutex?.ReleaseMutex(); } catch { /* ignore */ }
            }
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
