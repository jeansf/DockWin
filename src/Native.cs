using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DockWin
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public override string ToString() => $"{Left},{Top},{Right},{Bottom}";
    }

    /// <summary>Chamadas do Windows (janelas, processos, foco, monitores).</summary>
    internal static class Native
    {
        const int GWL_STYLE = -16;
        const int GWL_EXSTYLE = -20;
        const long WS_EX_TOOLWINDOW = 0x00000080;
        const long WS_EX_APPWINDOW = 0x00040000;
        const long WS_EX_NOACTIVATE = 0x08000000;
        const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const uint GW_OWNER = 4;
        const int DWMWA_CLOAKED = 14;
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const int SW_HIDE = 0, SW_SHOWNA = 8, SW_MINIMIZE = 6, SW_RESTORE = 9, SW_SHOW = 5;
        const uint WM_CLOSE = 0x0010, WM_GETICON = 0x007F;
        const int GCLP_HICON = -14, GCLP_HICONSM = -34;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint x, out uint y);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int size);

        /// <summary>Tira a janela do Alt+Tab (e, se pedido, impede que ela roube o foco).</summary>
        public static void MakeToolWindow(IntPtr hwnd, bool noActivate)
        {
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            if (noActivate) ex |= WS_EX_NOACTIVATE;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }

        /// <summary>A janela deixa o mouse passar para o que está embaixo (fantasma do arrasto).</summary>
        public static void MakeClickThrough(IntPtr hwnd)
        {
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | 0x20 /* WS_EX_TRANSPARENT */));
        }
        public static long GetExStyle(IntPtr hwnd) => GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        public static long GetStyle(IntPtr hwnd) => GetWindowLongPtr(hwnd, -16 /* GWL_STYLE */).ToInt64();
        public static bool IsToolWindow(long ex) => (ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0;
        public static bool IsNoActivate(long ex) => (ex & WS_EX_NOACTIVATE) != 0 && (ex & WS_EX_APPWINDOW) == 0;
        public static IntPtr GetOwner(IntPtr hwnd) => GetWindow(hwnd, GW_OWNER);

        public static string GetTitle(IntPtr hwnd)
        {
            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return "";
            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetClass(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassNameW(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>Janela "camuflada" pelo DWM: apps UWP suspensos, outras áreas de trabalho virtuais.</summary>
        public static bool IsCloaked(IntPtr hwnd)
        {
            try { return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int v, sizeof(int)) == 0 && v != 0; }
            catch { return false; }
        }

        public static string GetProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint length, StringBuilder sb);

        /// <summary>ID de app do processo (só apps empacotados: Loja, MSIX). Vazio nos programas comuns.</summary>
        public static string GetProcessAppId(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                uint len = 512;
                var sb = new StringBuilder((int)len);
                return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : "";
            }
            catch { return ""; }
            finally { CloseHandle(h); }
        }

        /// <summary>Traz a janela para a frente (restaura se estiver minimizada).</summary>
        public static void Activate(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_RESTORE);
            if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;

            // o Windows às vezes recusa: liga a entrada da janela da frente à nossa e tenta de novo
            IntPtr fg = GetForegroundWindow();
            uint fgThread = GetWindowThreadProcessId(fg, out _);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(me, fgThread, false);
            }
        }

        public static void Minimize(IntPtr hwnd) => ShowWindowAsync(hwnd, SW_MINIMIZE);

        /// <summary>Pede para a janela fechar (como o X dela: o app pode perguntar se quer salvar).</summary>
        public static void Close(IntPtr hwnd) => PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        /// <summary>Ícone que a própria janela informa (último recurso quando o executável não tem ícone).</summary>
        public static IntPtr GetWindowIcon(IntPtr hwnd)
        {
            SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(1), IntPtr.Zero, 0x2 /* ABORTIFHUNG */, 100, out IntPtr icon);
            if (icon == IntPtr.Zero) SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(2), IntPtr.Zero, 0x2, 100, out icon);
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(hwnd, GCLP_HICON);
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(hwnd, GCLP_HICONSM);
            return icon;
        }

        /// <summary>Aperta e solta a tecla Windows (abre o menu Iniciar).</summary>
        public static void PressWinKey()
        {
            const byte VK_LWIN = 0x5B;
            const uint KEYUP = 0x2;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYUP, UIntPtr.Zero);
        }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd;
            public POINT ptMinPosition, ptMaxPosition;
            public RECT rcNormalPosition;
        }

        /// <summary>Monitor da janela. Minimizada: o monitor onde ela volta ao restaurar.</summary>
        public static IntPtr MonitorOf(IntPtr hwnd)
        {
            const uint NEAREST = 2;
            if (IsIconic(hwnd))
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hwnd, ref wp)) return MonitorFromRect(ref wp.rcNormalPosition, NEAREST);
            }
            return MonitorFromWindow(hwnd, NEAREST);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public uint dwFlags;
        }
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);

        /// <summary>Retângulo e área de trabalho do monitor, lidos na hora (o <c>Screen</c> do WinForms guarda cópia).</summary>
        public static bool MonitorRects(IntPtr monitor, out RECT bounds, out RECT work)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            bool ok = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi);
            bounds = mi.rcMonitor;
            work = mi.rcWork;
            return ok;
        }

        /// <summary>Monitor que contém o ponto (pixels).</summary>
        public static IntPtr MonitorAt(int x, int y) => MonitorFromPoint(new POINT { X = x, Y = y }, 2 /* NEAREST */);

        /// <summary>DPI do monitor que contém o ponto (pixels).</summary>
        public static double ScaleAt(int x, int y)
        {
            try
            {
                IntPtr mon = MonitorFromPoint(new POINT { X = x, Y = y }, 2 /* NEAREST */);
                if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) return dx / 96.0;
            }
            catch { /* Windows antigo */ }
            return 1.0;
        }

        public static void OpenUri(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex); }
        }

        public static void Run(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Abre o Explorador com o arquivo selecionado.</summary>
        public static void ShowInExplorer(string path) => Run("explorer.exe", "/select,\"" + path + "\"");
    }

    /// <summary>Iniciar com o Windows (HKCU\...\Run).</summary>
    /// <summary>
    /// Iniciar com o Windows. Duas formas juntas:
    /// <list type="bullet">
    /// <item>tarefa agendada "ao fazer logon" (só deste usuário, sem admin): roda logo na entrada. A chave Run o
    /// Windows só processa depois de carregar o resto (visto: ~1,5 min depois de entrar, com uns 20 apps);</item>
    /// <item>a chave Run, de reserva (se a tarefa não puder ser criada) e como o "ligado" que o Windows mostra em
    /// Aplicativos de inicialização.</item>
    /// </list>
    /// As duas abrem com <see cref="Arg"/>: a segunda cópia sai quieta (sem abrir as Preferências).
    /// </summary>
    internal static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string RunName = "DockWin";

        /// <summary>Argumento de quem abre o DockWin ao entrar no Windows.</summary>
        public const string Arg = "--auto";

        /// <summary>Nome da tarefa agendada (uma por usuário; o desinstalador apaga a mesma).</summary>
        static string TaskName => "DockWin (" + Environment.UserName + ")";

        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                return key?.GetValue(RunName) != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// Desligado em Configurações › Aplicativos › Inicialização ou no Gerenciador de Tarefas (a tarefa agendada
        /// não aparece lá, então quem respeita é o próprio DockWin ao abrir com <see cref="Arg"/>).
        /// </summary>
        public static bool DisabledByUser()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey, false);
                // 1º byte par = ligado (02), ímpar = desligado (03)
                return key?.GetValue(RunName) is byte[] b && b.Length > 0 && (b[0] & 1) == 1;
            }
            catch { return false; }
        }

        public static void Set(bool enable)
        {
            string? exe = Environment.ProcessPath;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
                if (enable && exe != null)
                    key.SetValue(RunName, "\"" + exe + "\" " + Arg);
                else
                    key.DeleteValue(RunName, false);
            }
            catch (Exception ex) { Log.Error(ex); }
            try
            {
                if (enable && exe != null) RegisterTask(exe);
                else DeleteTask();
            }
            catch (Exception ex) { Log.Info("Tarefa de inicialização: " + ex.Message); }
        }

        /// <summary>Cria ou atualiza a tarefa "ao fazer logon" deste usuário (Agendador de Tarefas, sem admin).</summary>
        static void RegisterTask(string exe)
        {
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("sem SID");
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Author>DockWin</Author><Description>Abre o DockWin ao entrar no Windows.</Description></RegistrationInfo>" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>false</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>" +
                "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
                // sem limite de tempo; prioridade normal (o padrão das tarefas é "abaixo do normal")
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(exe) + "</Command>" +
                "<Arguments>" + Arg + "</Arguments></Exec></Actions></Task>";
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("sem Agendador"))!;
            service.Connect();
            dynamic root = service.GetFolder("\\");
            root.RegisterTask(TaskName, xml, 6 /* CREATE_OR_UPDATE */, null, null, 3 /* INTERACTIVE_TOKEN */, null);
        }

        static void DeleteTask()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("sem Agendador"))!;
            service.Connect();
            dynamic root = service.GetFolder("\\");
            try { root.DeleteTask(TaskName, 0); }
            catch { /* não existia */ }
        }
    }
}
