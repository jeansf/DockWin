using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DockWin
{
    /// <summary>
    /// Fecha um menu de contexto do Dock ou da ilha com um clique em qualquer lugar fora dele.
    /// <para>
    /// O Dock e a ilha não pegam o foco (<c>WS_EX_NOACTIVATE</c>), então o menu abre com o DockWin em segundo plano.
    /// O WPF fecha o menu quando perde a captura do mouse, mas a captura de um app em segundo plano só vale em cima
    /// das janelas dele: o clique em outro app ou na área de trabalho ia direto para lá e o menu ficava aberto.
    /// Enquanto o menu está aberto, um gancho de mouse de baixo nível (<c>WH_MOUSE_LL</c>, numa thread própria como o
    /// <see cref="WinKeyHook"/>) vê os cliques; fora das janelas do DockWin, fecha o menu. Nas janelas do DockWin o
    /// próprio WPF cuida (e o clique num submenu não fecha nada).
    /// </para>
    /// </summary>
    internal static class MenuCloser
    {
        const int WH_MOUSE_LL = 14, WM_QUIT = 0x12;
        const int WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207, WM_XBUTTONDOWN = 0x20B;
        const uint GA_ROOT = 2;

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData, flags, time;
            public UIntPtr extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public int x, y;
        }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

        /// <summary>Liga o fechamento por clique fora enquanto <paramref name="menu"/> estiver aberto.</summary>
        public static void Attach(ContextMenu menu)
        {
            Watcher? watcher = null;
            menu.Opened += (_, _) =>
            {
                watcher?.Dispose();
                watcher = new Watcher(menu);
            };
            menu.Closed += (_, _) =>
            {
                watcher?.Dispose();
                watcher = null;
            };
        }

        sealed class Watcher : IDisposable
        {
            readonly ContextMenu _menu;
            readonly Dispatcher _dispatcher;
            readonly HookProc _proc; // guardado: o coletor de lixo não pode levar o delegate do gancho
            readonly Thread _thread;
            readonly uint _pid = (uint)Environment.ProcessId;
            readonly object _gate = new();
            uint _threadId;
            bool _stopped;
            IntPtr _hook;
            volatile bool _done;

            public Watcher(ContextMenu menu)
            {
                _menu = menu;
                _dispatcher = menu.Dispatcher;
                _proc = Proc;
                _thread = new Thread(Run) { IsBackground = true, Name = "DockWin.FecharMenu" };
                _thread.Start();
            }

            void Run()
            {
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // cria a fila da thread antes de alguém mandar WM_QUIT
                lock (_gate)
                {
                    if (_stopped) return;
                    _threadId = GetCurrentThreadId();
                }
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero) Log.Info("Menu: gancho do mouse não instalado (erro " + Marshal.GetLastWin32Error() + ")");
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }

            IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
            {
                if (code >= 0 && !_done)
                {
                    int msg = (int)wParam;
                    if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN)
                    {
                        try
                        {
                            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                            IntPtr root = GetAncestor(WindowFromPoint(info.pt), GA_ROOT);
                            GetWindowThreadProcessId(root, out uint pid);
                            // fora das janelas do DockWin: fecha (sem esperar a thread da interface, o clique segue para o app)
                            if (pid != _pid)
                            {
                                _done = true;
                                _dispatcher.BeginInvoke(() => _menu.IsOpen = false);
                            }
                        }
                        catch { /* o clique segue normal */ }
                    }
                }
                return CallNextHookEx(_hook, code, wParam, lParam);
            }

            public void Dispose()
            {
                _done = true;
                lock (_gate)
                {
                    _stopped = true;
                    if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
    }
}
