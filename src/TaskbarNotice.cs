using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace DockWin
{
    /// <summary>
    /// Fecha sozinho o aviso do Explorer "Já existe uma barra de ferramentas oculta neste lado da tela", que às vezes
    /// aparece ao voltar da tela de bloqueio (ele se confunde com a própria barra em "ocultar automaticamente"; quem
    /// religa a opção é <see cref="TaskbarHider.Verify"/>). Não há nada para o usuário decidir ali: é só um OK.
    /// <para>
    /// Só fecha a caixa (<c>#32770</c>) do processo do Explorer cujo texto é exatamente o desse aviso, lido dos
    /// recursos do próprio Explorer (texto 705, no idioma do Windows). Qualquer outra janela fica como está.
    /// </para>
    /// </summary>
    internal static class TaskbarNotice
    {
        const uint EVENT_SYSTEM_DIALOGSTART = 0x0010, OUTOFCONTEXT = 0, SKIPOWNPROCESS = 2;
        const uint LOAD_LIBRARY_AS_DATAFILE = 0x2, LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;
        const uint NoticeId = 705;

        static WinEventProc? _proc; // referência viva: o Windows chama este delegate
        static IntPtr _hook;
        static int _sweeping;
        static readonly Lazy<HashSet<string>> Texts = new(LoadTexts);

        /// <summary>Liga o gancho (na thread da interface) e procura um aviso que já esteja aberto.</summary>
        public static void Start()
        {
            if (_hook != IntPtr.Zero) return;
            _proc = (_, _, _, _, _, _, _) => Sweep(retry: true);
            _hook = SetWinEventHook(EVENT_SYSTEM_DIALOGSTART, EVENT_SYSTEM_DIALOGSTART, IntPtr.Zero, _proc, 0, 0, OUTOFCONTEXT | SKIPOWNPROCESS);
            Sweep();
        }

        public static void Stop()
        {
            if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }

        /// <summary>
        /// Procura e fecha o aviso, fora da thread da interface. Chamado quando uma caixa de diálogo abre
        /// (<paramref name="retry"/>: ela pode ainda estar sendo montada) e de tempos em tempos pelo Dock, por garantia.
        /// </summary>
        public static void Sweep(bool retry = false)
        {
            if (_hook == IntPtr.Zero || Interlocked.Exchange(ref _sweeping, 1) == 1) return;
            Task.Run(async () =>
            {
                try
                {
                    CloseNotices();
                    if (!retry) return;
                    await Task.Delay(150);
                    CloseNotices();
                }
                catch (Exception ex) { Log.Error(ex); }
                finally { Volatile.Write(ref _sweeping, 0); }
            });
        }

        static void CloseNotices()
        {
            IntPtr tray = TaskbarHider.ExplorerTray();
            if (tray == IntPtr.Zero) return;
            Native.GetWindowThreadProcessId(tray, out uint explorer);
            IntPtr h = IntPtr.Zero;
            var found = new List<IntPtr>();
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "#32770", null)) != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == explorer && IsNotice(h)) found.Add(h);
            }
            foreach (var w in found)
            {
                Log.Info("Aviso do Explorer fechado (já existe uma barra oculta neste lado da tela)");
                Native.Close(w);
            }
        }

        static bool IsNotice(IntPtr dialog)
        {
            bool match = false;
            Native.EnumChildWindows(dialog, (child, _) =>
            {
                match = Texts.Value.Contains(Normalize(Native.GetTitle(child)));
                return !match;
            }, IntPtr.Zero);
            return match || Texts.Value.Contains(Normalize(ContentText(dialog)));
        }

        /// <summary>
        /// O aviso é um TaskDialog: o texto é desenhado dentro dele (<c>DirectUIHWND</c>) e nenhuma janela filha o tem;
        /// só a automação de interface (UIA) o entrega, no elemento <c>ContentText</c>.
        /// </summary>
        static string ContentText(IntPtr dialog)
        {
            try
            {
                var text = AutomationElement.FromHandle(dialog).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "ContentText"));
                return text?.Current.Name ?? "";
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or TimeoutException)
            {
                return ""; // a caixa fechou no meio da leitura
            }
        }

        /// <summary>Texto do aviso no idioma do Windows; os conhecidos em português e inglês ficam de reserva.</summary>
        static HashSet<string> LoadTexts()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Normalize("Já existe uma barra de ferramentas oculta neste lado da tela. Só é permitida uma barra de ferramentas oculta em cada lado."),
                Normalize("A toolbar is already hidden on this side of your screen. You can have only one auto-hide toolbar per side."),
            };
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var file in new[] { System.IO.Path.Combine(windows, "explorer.exe"), System.IO.Path.Combine(Environment.SystemDirectory, "Taskbar.dll") })
            {
                IntPtr mod = LoadLibraryEx(file, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
                if (mod == IntPtr.Zero) continue;
                var sb = new StringBuilder(1024);
                // o tamanho mínimo é por segurança: se o 705 virar outra coisa numa versão futura, um texto curto
                // ("OK") casaria com qualquer caixa
                if (LoadString(mod, NoticeId, sb, sb.Capacity) >= 40) set.Add(Normalize(sb.ToString()));
                FreeLibrary(mod);
            }
            return set;
        }

        static string Normalize(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadStringW")]
        static extern int LoadString(IntPtr mod, uint id, StringBuilder sb, int max);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadLibraryExW")]
        static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr mod);
    }
}
