using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DockWin
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    internal static class AppBarApi
    {
        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        public const uint ABE_BOTTOM = 3;
        public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
        public const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        public static APPBARDATA Data(IntPtr hwnd) => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = hwnd };
    }

    /// <summary>
    /// Registra o Dock como "barra de aplicativo" (como a barra de tarefas): o Windows reserva a faixa de baixo
    /// e as janelas maximizadas param acima dela. Também avisa quando um app entra em tela cheia.
    /// </summary>
    internal sealed class AppBar
    {
        readonly IntPtr _hwnd;
        public uint CallbackMessage { get; }
        public bool Registered { get; private set; }

        /// <summary>Alguma outra barra mudou de lugar: recalcular a posição.</summary>
        public event Action? PositionChanged;
        /// <summary>true = um app entrou em tela cheia neste monitor.</summary>
        public event Action<bool>? FullscreenChanged;

        public AppBar(IntPtr hwnd)
        {
            _hwnd = hwnd;
            CallbackMessage = Native.RegisterWindowMessage("DockWin.AppBar");
        }

        public void Register()
        {
            if (Registered) return;
            var d = AppBarApi.Data(_hwnd);
            d.uCallbackMessage = CallbackMessage;
            Registered = AppBarApi.SHAppBarMessage(AppBarApi.ABM_NEW, ref d) != UIntPtr.Zero;
        }

        public void Unregister()
        {
            if (!Registered) return;
            var d = AppBarApi.Data(_hwnd);
            AppBarApi.SHAppBarMessage(AppBarApi.ABM_REMOVE, ref d);
            Registered = false;
        }

        /// <summary>Esquece o registro sem avisar o Windows (o Explorer reiniciou e já perdeu tudo).</summary>
        public void Forget() => Registered = false;

        /// <summary>Reserva <paramref name="heightPx"/> pixels no pé do monitor. Devolve a faixa concedida.</summary>
        public RECT ReserveBottom(RECT monitor, int heightPx)
        {
            var d = AppBarApi.Data(_hwnd);
            d.uEdge = AppBarApi.ABE_BOTTOM;
            d.rc = new RECT { Left = monitor.Left, Right = monitor.Right, Top = monitor.Bottom - heightPx, Bottom = monitor.Bottom };
            AppBarApi.SHAppBarMessage(AppBarApi.ABM_QUERYPOS, ref d);
            // o Windows pode subir o fundo (barra de tarefas embaixo): mantém a altura pedida
            d.rc.Top = d.rc.Bottom - heightPx;
            AppBarApi.SHAppBarMessage(AppBarApi.ABM_SETPOS, ref d);
            return d.rc;
        }

        /// <summary>Trata a mensagem de aviso do Windows. True se era para nós.</summary>
        public bool Handle(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg != (int)CallbackMessage) return false;
            switch (wParam.ToInt32())
            {
                case AppBarApi.ABN_POSCHANGED:
                    PositionChanged?.Invoke();
                    break;
                case AppBarApi.ABN_FULLSCREENAPP:
                    FullscreenChanged?.Invoke(lParam != IntPtr.Zero);
                    break;
            }
            return true;
        }
    }

    /// <summary>
    /// Esconde e devolve a barra de tarefas do Windows. Para liberar a faixa de baixo, liga o "ocultar
    /// automaticamente" dela (lembrando o estado original) e esconde as janelas da barra.
    /// O estado fica no config.json: se o DockWin for fechado à força, a próxima abertura devolve a barra.
    /// </summary>
    internal static class TaskbarHider
    {
        /// <summary>
        /// A barra do Explorer. Com os ícones da bandeja ligados, o DockWin (ManagedShell) também tem uma janela
        /// "Shell_TrayWnd", por cima: <c>FindWindow</c> sozinho acharia a nossa.
        /// </summary>
        public static IntPtr ExplorerTray()
        {
            uint me = (uint)Environment.ProcessId;
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != me) return h;
            }
            return IntPtr.Zero;
        }

        static IEnumerable<IntPtr> TaskbarWindows()
        {
            IntPtr main = ExplorerTray();
            if (main != IntPtr.Zero) yield return main;
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                yield return h;
        }

        static int GetState()
        {
            var d = AppBarApi.Data(IntPtr.Zero);
            return (int)AppBarApi.SHAppBarMessage(AppBarApi.ABM_GETSTATE, ref d).ToUInt32();
        }

        /// <summary>
        /// Muda o "ocultar automaticamente" da barra do Windows. CUIDADO: o Explorer avisa todas as appbars
        /// (inclusive o Dock) enquanto processa o pedido; se a thread do Dock estiver presa esperando a resposta,
        /// os dois travam. Por isso, com o Dock registrado, o pedido vai numa thread separada (sem esperar).
        /// </summary>
        static void SetState(int state, bool background, int waitMs = 0)
        {
            void Send()
            {
                try
                {
                    var d = AppBarApi.Data(ExplorerTray());
                    d.lParam = new IntPtr(state);
                    AppBarApi.SHAppBarMessage(AppBarApi.ABM_SETSTATE, ref d);
                }
                catch (Exception ex) { Log.Error(ex); }
            }
            if (!background)
            {
                Send();
                return;
            }
            var t = new System.Threading.Thread(Send) { IsBackground = true, Name = "DockWin.Barra" };
            t.Start();
            if (waitMs > 0) t.Join(waitMs);
        }

        /// <param name="background">true quando o Dock está registrado como appbar (veja <see cref="SetState"/>).</param>
        public static void Hide(Settings s, bool background)
        {
            try
            {
                if (!s.TaskbarHiddenByUs)
                {
                    s.TaskbarOriginalState = GetState();
                    s.TaskbarHiddenByUs = true;
                    s.Save(); // antes de mexer: se cair agora, a próxima abertura sabe devolver
                }
                // a área de trabalho muda um pouco depois: 5 s antes de Verify poder achar que a barra não obedeceu
                _fixes = 0;
                _lastFix = DateTime.UtcNow - TimeSpan.FromSeconds(15);
                SetState(AppBarApi.ABS_AUTOHIDE | AppBarApi.ABS_ALWAYSONTOP, background);
                foreach (var h in TaskbarWindows()) Native.ShowWindowAsync(h, Native.SW_HIDE);
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        static int _checking;
        static DateTime _lastFix;
        static int _fixes;

        /// <summary>
        /// A barra do Windows perdeu o "ocultar automaticamente" (<paramref name="reserving"/>: a faixa dela voltou
        /// a ser reservada; quem confere é <see cref="DockWindow.CheckTaskbar"/>, pela área de trabalho). Visto ao
        /// voltar da tela de bloqueio: o Explorer desliga a opção sozinho (com um aviso de que já há outra barra) e
        /// a faixa de 48 px volta em todas as telas, mesmo com a janela da barra escondida por <see cref="Reapply"/>.
        /// Liga de novo; no máximo 3 vezes seguidas, 20 s entre elas, para não repetir o aviso do Explorer sem fim
        /// (volta a tentar depois de <see cref="Hide"/>, de um desbloqueio ou quando a faixa some).
        /// Não dá para conferir pelo ABM_GETSTATE: com a bandeja ligada quem responde é a nossa Shell_TrayWnd
        /// (ManagedShell), sempre 0. O ABM_SETSTATE ela repassa ao Explorer. Numa thread separada (o pedido ao
        /// Explorer avisa as appbars e não pode prender a thread da interface).
        /// </summary>
        public static void Verify(Settings s, bool reserving, string why = "")
        {
            if (!s.TaskbarHiddenByUs) return;
            if (!reserving)
            {
                if (_fixes > 0 && DateTime.UtcNow - _lastFix > TimeSpan.FromSeconds(5))
                {
                    Log.Info("Barra do Windows: a faixa reservada sumiu (ocultar automaticamente de volta)");
                    _fixes = 0;
                }
                return;
            }
            if (_fixes >= 3 || DateTime.UtcNow - _lastFix < TimeSpan.FromSeconds(20)) return;
            if (System.Threading.Interlocked.Exchange(ref _checking, 1) == 1) return;
            _lastFix = DateTime.UtcNow;
            _fixes++;
            Log.Info($"Barra do Windows voltou a reservar a faixa de baixo{why}: ligando de novo o ocultar automaticamente ({_fixes}ª vez)"
                + (_fixes >= 3 ? "; se não adiantar, só no próximo desbloqueio" : ""));
            var t = new System.Threading.Thread(() =>
            {
                try { SetState(AppBarApi.ABS_AUTOHIDE | AppBarApi.ABS_ALWAYSONTOP, background: false); }
                catch (Exception ex) { Log.Error(ex); }
                finally { _checking = 0; }
            }) { IsBackground = true, Name = "DockWin.ConfereBarra" };
            t.Start();
        }

        /// <summary>Volta a deixar <see cref="Verify"/> tentar (desbloqueio, pedido explícito).</summary>
        public static void ResetVerify()
        {
            _fixes = 0;
            _lastFix = DateTime.MinValue;
        }

        /// <summary>A barra voltou sozinha (tecla Windows, Explorer reiniciado): esconde de novo.</summary>
        public static void Reapply()
        {
            try
            {
                foreach (var h in TaskbarWindows())
                    if (Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_HIDE);
            }
            catch { /* tenta no próximo ciclo */ }
        }

        /// <param name="background">true quando o Dock ainda está registrado como appbar. Ao sair, tire o registro antes e use false.</param>
        public static void Restore(Settings s, bool background = false, int waitMs = 0)
        {
            if (!s.TaskbarHiddenByUs) return;
            try
            {
                foreach (var h in TaskbarWindows()) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
                SetState(s.TaskbarOriginalState >= 0 ? s.TaskbarOriginalState : AppBarApi.ABS_ALWAYSONTOP, background, waitMs);
            }
            catch (Exception ex) { Log.Error(ex); }
            s.TaskbarHiddenByUs = false;
            s.Save();
        }
    }
}
