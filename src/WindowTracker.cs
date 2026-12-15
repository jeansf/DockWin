using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace DockWin
{
    internal sealed class TrackedWindow
    {
        public IntPtr Hwnd;
        public string Title = "";
        public bool Minimized;
        /// <summary>Monitor (HMONITOR) onde a janela está ou volta ao restaurar.</summary>
        public IntPtr Monitor;
        public bool IsForeground;
    }

    /// <summary>Um app aberto: janelas agrupadas pelo ID de app ou pelo executável.</summary>
    internal sealed class RunningApp
    {
        public string Key = "";
        public string ExePath = "";
        public string AppId = "";
        /// <summary>App da Loja (o exe fica em WindowsApps ou é hospedado pelo ApplicationFrameHost).</summary>
        public bool Packaged;
        /// <summary>Em ordem de profundidade: a primeira é a mais recente.</summary>
        public List<TrackedWindow> Windows = new();
        public bool HasForeground;

        /// <summary>O que abrir para uma janela nova deste app.</summary>
        public string LaunchTarget => Packaged && AppId.Length > 0 ? Shell.AppsFolder + AppId : ExePath;

        /// <summary>Caminho para pegar o ícone (apps da Loja só têm ícone bom pelo AppsFolder).</summary>
        public string IconSource => Packaged && AppId.Length > 0 ? Shell.AppsFolder + AppId : ExePath;

        /// <summary>Só as janelas que estão no monitor. Null se não houver nenhuma lá.</summary>
        public RunningApp? OnMonitor(IntPtr monitor)
        {
            var wins = Windows.Where(w => w.Monitor == monitor).ToList();
            if (wins.Count == 0) return null;
            if (wins.Count == Windows.Count) return this;
            return new RunningApp
            {
                Key = Key, ExePath = ExePath, AppId = AppId, Packaged = Packaged,
                Windows = wins, HasForeground = wins.Any(w => w.IsForeground)
            };
        }
    }

    /// <summary>
    /// Lista as janelas de app abertas (as mesmas do Alt+Tab) e avisa quando muda.
    /// Ganchos do Windows (SetWinEventHook) para reagir na hora + varredura a cada 3 s por garantia.
    /// </summary>
    internal sealed class WindowTracker : IDisposable
    {
        public event Action? Changed;
        public IReadOnlyList<RunningApp> Apps => _apps;

        List<RunningApp> _apps = new();
        string _signature = "";
        readonly uint _ownPid = (uint)Environment.ProcessId;
        readonly Dictionary<uint, string> _exeByPid = new();
        readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
        // varredura de garantia (Win+Shift+seta move a janela de tela sem nenhum aviso)
        readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
        readonly List<IntPtr> _hooks = new();
        WinEventProc? _proc; // referência viva: o Windows chama este delegate

        static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"
        };

        static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe",
            "TextInputHost.exe", "LockApp.exe", "ShellHost.exe"
        };

        public WindowTracker()
        {
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                Refresh();
            };
            _poll.Tick += (_, _) => Refresh();
        }

        public void Start()
        {
            _proc = OnWinEvent;
            const uint OUTOFCONTEXT = 0, SKIPOWNPROCESS = 2;
            void Hook(uint min, uint max)
            {
                IntPtr h = SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, OUTOFCONTEXT | SKIPOWNPROCESS);
                if (h != IntPtr.Zero) _hooks.Add(h);
            }
            Hook(0x0003, 0x0003); // EVENT_SYSTEM_FOREGROUND
            Hook(0x000B, 0x000B); // MOVESIZEEND (janela arrastada para outra tela)
            Hook(0x0016, 0x0017); // MINIMIZESTART / MINIMIZEEND
            Hook(0x8001, 0x8003); // OBJECT_DESTROY / SHOW / HIDE
            Hook(0x8017, 0x8018); // OBJECT_CLOAKED / UNCLOAKED (apps da Loja, áreas de trabalho virtuais)
            _poll.Start();
            Refresh();
        }

        void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // só a própria janela (OBJID_WINDOW)
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>Pede uma varredura logo (ex.: depois de abrir um app pelo Dock).</summary>
        public void RefreshSoon()
        {
            _debounce.Stop();
            _debounce.Start();
        }

        public void Refresh()
        {
            List<RunningApp> apps;
            try { apps = Scan(); }
            catch (Exception ex)
            {
                Log.Error(ex);
                return;
            }
            var sb = new StringBuilder();
            foreach (var a in apps)
            {
                sb.Append(a.Key).Append(a.HasForeground ? '*' : '-');
                foreach (var w in a.Windows) sb.Append(w.Hwnd.ToInt64()).Append(w.Minimized ? 'm' : 'n').Append('@').Append(w.Monitor.ToInt64()).Append(',');
                sb.Append('|');
            }
            _apps = apps;
            string sig = sb.ToString();
            if (sig == _signature) return;
            _signature = sig;
            Changed?.Invoke();
        }

        List<RunningApp> Scan()
        {
            var byKey = new Dictionary<string, RunningApp>();
            var order = new List<RunningApp>();
            var seenPids = new HashSet<uint>();
            IntPtr fg = Native.GetForegroundWindow();

            Native.EnumWindows((hwnd, _) =>
            {
                try { Consider(hwnd); }
                catch { /* janela sumiu no meio */ }
                return true;
            }, IntPtr.Zero);

            // limpa o cache de processos que já fecharam
            foreach (var pid in _exeByPid.Keys.Where(p => !seenPids.Contains(p)).ToList()) _exeByPid.Remove(pid);
            foreach (var pid in _appIdByPid.Keys.Where(p => !seenPids.Contains(p)).ToList()) _appIdByPid.Remove(pid);
            return order;

            void Consider(IntPtr hwnd)
            {
                if (!Native.IsWindowVisible(hwnd) || Native.GetOwner(hwnd) != IntPtr.Zero) return;
                long ex = Native.GetExStyle(hwnd);
                if (Native.IsToolWindow(ex) || Native.IsNoActivate(ex)) return;
                if (Native.IsCloaked(hwnd)) return;
                string cls = Native.GetClass(hwnd);
                if (IgnoredClasses.Contains(cls)) return;
                string title = Native.GetTitle(hwnd);
                if (title.Length == 0) return;
                bool minimized = Native.IsIconic(hwnd);
                if (!minimized && Native.GetWindowRect(hwnd, out var r) && (r.Width <= 1 || r.Height <= 1)) return;

                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == _ownPid) return;
                seenPids.Add(pid);
                string exe = ExeFor(pid);
                string appId = Shell.GetWindowAppId(hwnd);
                bool packaged = false;
                uint appPid = pid;

                if (exe.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    // app da Loja: o processo de verdade é o da janela filha CoreWindow
                    packaged = true;
                    uint inner = 0;
                    Native.EnumChildWindows(hwnd, (child, _) =>
                    {
                        Native.GetWindowThreadProcessId(child, out uint cpid);
                        if (cpid != pid) { inner = cpid; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (inner != 0)
                    {
                        seenPids.Add(inner);
                        exe = ExeFor(inner);
                        appPid = inner;
                    }
                    else if (appId.Length == 0) return; // moldura vazia, sem como saber o app
                }
                if (exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) packaged = true;
                if (appId.Length == 0)
                {
                    // app empacotado que não marca a janela (WhatsApp, Bloco de Notas…): o ID vem do processo
                    appId = AppIdFor(appPid);
                    if (appId.Length > 0) packaged = true;
                }
                if (exe.Length > 0 && IgnoredProcesses.Contains(Path.GetFileName(exe))) return;

                string key = appId.Length > 0 ? "id:" + appId.ToLowerInvariant()
                    : exe.Length > 0 ? "exe:" + exe.ToLowerInvariant()
                    : "pid:" + pid;
                if (!byKey.TryGetValue(key, out var app))
                {
                    app = new RunningApp { Key = key, ExePath = exe, AppId = appId, Packaged = packaged };
                    byKey[key] = app;
                    order.Add(app);
                }
                app.Windows.Add(new TrackedWindow
                {
                    Hwnd = hwnd, Title = title, Minimized = minimized,
                    Monitor = Native.MonitorOf(hwnd), IsForeground = hwnd == fg
                });
                if (hwnd == fg) app.HasForeground = true;
            }
        }

        readonly Dictionary<uint, string> _appIdByPid = new();

        string AppIdFor(uint pid)
        {
            if (_appIdByPid.TryGetValue(pid, out var id)) return id;
            id = Native.GetProcessAppId(pid);
            _appIdByPid[pid] = id;
            return id;
        }

        string ExeFor(uint pid)
        {
            if (_exeByPid.TryGetValue(pid, out var exe)) return exe;
            exe = Native.GetProcessPath(pid);
            _exeByPid[pid] = exe;
            return exe;
        }

        public void Dispose()
        {
            _poll.Stop();
            _debounce.Stop();
            foreach (var h in _hooks) UnhookWinEvent(h);
            _hooks.Clear();
        }

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint thread, uint flags);

        [DllImport("user32.dll")]
        static extern bool UnhookWinEvent(IntPtr hook);
    }
}
