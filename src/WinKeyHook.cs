using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DockWin
{
    /// <summary>
    /// Tecla Windows sozinha (apertou e soltou sem outra tecla no meio) abre o Iniciar do DockWin no lugar do
    /// Iniciar do Windows. Gancho de teclado de baixo nível (<c>WH_KEYBOARD_LL</c>) numa thread própria, com o seu
    /// laço de mensagens: o Windows pula o gancho que demora, e a thread da interface às vezes demora.
    /// <para>
    /// Para o Windows não abrir o Iniciar dele, antes de a tecla Windows subir o gancho manda uma tecla "vazia"
    /// (<c>0xFF</c>, a mesma do PowerToys): para o Windows vira uma combinação (como Win+E) e o Iniciar não abre.
    /// Os atalhos com a tecla Windows continuam normais. Eventos injetados (o <see cref="Native.PressWinKey"/> do
    /// link "Iniciar do Windows", a própria tecla vazia) passam direto.
    /// </para>
    /// </summary>
    internal sealed class WinKeyHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
        const uint LLKHF_INJECTED = 0x10;
        const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
        const byte VK_DUMMY = 0xFF;
        const uint KEYEVENTF_KEYUP = 0x2;

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT
        {
            public uint vkCode, scanCode, flags, time;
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
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

        readonly Action _tapped;
        readonly HookProc _proc; // guardado: o coletor de lixo não pode levar o delegate do gancho
        readonly Thread _thread;
        readonly ManualResetEventSlim _ready = new();
        uint _threadId;
        IntPtr _hook;
        bool _winDown, _other;

        /// <param name="tapped">Chamado na thread do gancho quando a tecla Windows foi apertada sozinha.</param>
        public WinKeyHook(Action tapped)
        {
            _tapped = tapped;
            _proc = Proc;
            _thread = new Thread(Run) { IsBackground = true, Name = "DockWin.TeclaWindows" };
            _thread.Start();
            _ready.Wait(2000);
        }

        void Run()
        {
            _threadId = GetCurrentThreadId();
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) Log.Info("Tecla Windows: gancho não instalado (erro " + Marshal.GetLastWin32Error() + ")");
            _ready.Set();
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                try
                {
                    var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if ((k.flags & LLKHF_INJECTED) == 0)
                    {
                        int msg = (int)wParam;
                        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN, up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                        bool win = k.vkCode == VK_LWIN || k.vkCode == VK_RWIN;
                        if (down && win)
                        {
                            if (!_winDown)
                            {
                                _winDown = true;
                                // Ctrl/Alt/Shift já apertados: é atalho, não toque
                                _other = Pressed(VK_SHIFT) || Pressed(VK_CONTROL) || Pressed(VK_MENU);
                            }
                        }
                        else if (down && _winDown)
                        {
                            _other = true;
                        }
                        else if (up && win && _winDown)
                        {
                            _winDown = false;
                            if (!_other)
                            {
                                // antes de a tecla Windows subir: vira "combinação" e o Iniciar do Windows não abre
                                keybd_event(VK_DUMMY, 0, 0, UIntPtr.Zero);
                                keybd_event(VK_DUMMY, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                                _tapped();
                            }
                        }
                    }
                }
                catch (Exception ex) { Log.Error(ex); }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        static bool Pressed(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _ready.Dispose();
        }
    }
}
