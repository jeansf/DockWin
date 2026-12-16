using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.Interop;
using Microsoft.Win32;
using MsTray = ManagedShell.WindowsTray;

namespace DockWin
{
    /// <summary>
    /// Ícones da bandeja (área de notificação) na ilha de status, pela biblioteca ManagedShell (Apache-2.0, a mesma do
    /// RetroBar). Ela cria uma janela "Shell_TrayWnd" nossa, por cima da do Explorer, e avisa os apps (TaskbarCreated)
    /// para mandarem os ícones para ela. Ao sair (<see cref="Dispose"/>) avisa de novo e os apps devolvem os ícones ao
    /// Explorer. Só liga com a barra do Windows escondida: com ela visível, a bandeja dela já mostra os ícones (e o
    /// ManagedShell joga a barra do Explorer para trás das janelas).
    /// </summary>
    internal sealed class TrayHost : IDisposable
    {
        readonly Settings _settings;
        readonly ShellManager _shell;
        readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
        readonly HashSet<MsTray.NotifyIcon> _watched = new();
        Dictionary<string, bool>? _windowsPromoted;
        bool _disposed;

        /// <summary>Algum ícone entrou, saiu, mudou de imagem/estado ou foi fixado (já agrupado, na thread da interface).</summary>
        public event Action? Changed;

        public TrayHost(Settings settings)
        {
            _settings = settings;
            var config = ShellManager.DefaultShellConfig;
            config.EnableTasksService = false;
            config.AutoStartTasksService = false;
            config.EnableTrayService = true;
            config.AutoStartTrayService = false;
            config.PinnedNotifyIcons = Array.Empty<string>(); // a escolha fica no nosso config (Key), não na lista deles
            _shell = new ShellManager(config);
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                Changed?.Invoke();
            };
            _shell.NotificationArea.TrayIcons.CollectionChanged += OnCollectionChanged;
            _shell.NotificationArea.Initialize();
            foreach (var i in _shell.NotificationArea.TrayIcons) Watch(i);
        }

        /// <summary>Ícones que valem a pena mostrar (sem os escondidos pelo próprio app e sem rede/volume, que a ilha já tem).</summary>
        public List<MsTray.NotifyIcon> Icons
        {
            get
            {
                if (_disposed) return new List<MsTray.NotifyIcon>();
                return _shell.NotificationArea.TrayIcons
                    .Where(i => !i.IsHidden && i.Icon != null && !IsDuplicateOfIsland(i))
                    .ToList();
            }
        }

        /// <summary>À mostra na ilha, na ordem do usuário.</summary>
        public List<MsTray.NotifyIcon> Pinned => Ordered(Icons.Where(IsPinned));

        /// <summary>No "^", na ordem do usuário.</summary>
        public List<MsTray.NotifyIcon> Unpinned => Ordered(Icons.Where(i => !IsPinned(i)));

        /// <summary>Todos, na ordem do usuário (sem ordem ainda: os à mostra primeiro, depois por nome).</summary>
        public List<MsTray.NotifyIcon> All => Ordered(Icons);

        List<MsTray.NotifyIcon> Ordered(IEnumerable<MsTray.NotifyIcon> icons)
        {
            var order = _settings.TrayOrder ?? new List<string>();
            var pinned = PinnedKeys();
            int Rank(MsTray.NotifyIcon i)
            {
                string k = Key(i);
                int o = order.IndexOf(k);
                if (o >= 0) return o;
                int p = pinned.IndexOf(k);
                return 1_000_000 + (p >= 0 ? p : IsPinned(i) ? 5_000 : 10_000);
            }
            return icons.OrderBy(Rank).ThenBy(DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Esta passa a ser a ordem (os ícones fechados agora guardam o lugar no fim).</summary>
        public void SetOrder(IEnumerable<MsTray.NotifyIcon> icons)
        {
            var keys = icons.Select(Key).Distinct().ToList();
            foreach (var old in _settings.TrayOrder ?? new List<string>())
                if (!keys.Contains(old)) keys.Add(old);
            _settings.TrayOrder = keys;
            _settings.Save();
            Kick();
        }

        /// <summary>
        /// O usuário arrastou um ícone: fica à mostra na ilha (<paramref name="pinned"/>) ou no "^", na posição
        /// <paramref name="index"/> daquela fila (int.MaxValue = no fim).
        /// </summary>
        public void Place(MsTray.NotifyIcon icon, bool pinned, int index)
        {
            var shown = Pinned;
            var hidden = Unpinned;
            shown.Remove(icon);
            hidden.Remove(icon);
            var group = pinned ? shown : hidden;
            group.Insert(Math.Clamp(index, 0, group.Count), icon);
            // primeira escolha: congela o que estava à mostra (seguindo o Windows) e passa a valer a lista
            var list = _settings.TrayPinned ?? Icons.Where(PromotedByWindows).Select(Key).ToList();
            string key = Key(icon);
            list.Remove(key);
            if (pinned) list.Add(key);
            _settings.TrayPinned = list;
            SetOrder(shown.Concat(hidden)); // grava e avisa
        }

        static bool IsDuplicateOfIsland(MsTray.NotifyIcon i)
        {
            string g = i.GUID.ToString();
            return string.Equals(g, MsTray.NotificationArea.VOLUME_GUID, StringComparison.OrdinalIgnoreCase)
                || string.Equals(g, MsTray.NotificationArea.NETWORK_GUID, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Chave estável do ícone: o GUID dele ou "nome do exe:UID". Só o nome: o caminho muda quando o app atualiza
        /// (pasta com a versão, WindowsApps). O Identifier do ManagedShell inclui a dica, que muda com "3 mensagens
        /// novas" e faria o ícone perder o lugar.
        /// </summary>
        public static string Key(MsTray.NotifyIcon i) =>
            i.GUID != Guid.Empty ? i.GUID.ToString().ToLowerInvariant() : Path.GetFileName(i.Path ?? "").ToLowerInvariant() + ":" + i.UID;

        List<string> PinnedKeys() => _settings.TrayPinned ?? new List<string>();

        /// <summary>À mostra na ilha. Antes da primeira escolha, segue o que está à mostra na barra do Windows.</summary>
        public bool IsPinned(MsTray.NotifyIcon i) =>
            _settings.TrayPinned != null ? _settings.TrayPinned.Contains(Key(i)) : PromotedByWindows(i);

        public void SetPinned(MsTray.NotifyIcon icon, bool pinned)
        {
            // primeira escolha: congela o que estava à mostra (seguindo o Windows) e passa a valer a lista
            var list = _settings.TrayPinned ?? Icons.Where(PromotedByWindows).Select(Key).ToList();
            string key = Key(icon);
            list.Remove(key);
            if (pinned) list.Add(key);
            _settings.TrayPinned = list;
            _settings.Save();
            Kick();
        }

        // ------------------------------------------------------------------ o que o Windows mostra

        /// <summary>
        /// "Outros ícones da bandeja" à mostra nas Configurações do Windows (HKCU\Control Panel\NotifyIconSettings,
        /// IsPromoted = 1), pelo caminho do exe. O caminho lá começa com o GUID de uma pasta conhecida.
        /// </summary>
        bool PromotedByWindows(MsTray.NotifyIcon i)
        {
            if (string.IsNullOrEmpty(i.Path)) return false;
            _windowsPromoted ??= ReadPromoted();
            return _windowsPromoted.TryGetValue(i.Path.ToLowerInvariant(), out bool p) && p;
        }

        static Dictionary<string, bool> ReadPromoted()
        {
            var map = new Dictionary<string, bool>();
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return map;
                foreach (string name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("ExecutablePath") is not string raw) continue;
                    string path = ResolveKnownFolder(raw).ToLowerInvariant();
                    bool promoted = k.GetValue("IsPromoted") is int v && v == 1;
                    // o mesmo exe aparece várias vezes (versões antigas): basta uma à mostra
                    map[path] = map.TryGetValue(path, out bool old) && old || promoted;
                }
            }
            catch (Exception ex) { Log.Info("Bandeja (preferências do Windows): " + ex.Message); }
            return map;
        }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        static string ResolveKnownFolder(string raw)
        {
            var m = Regex.Match(raw, @"^\{([0-9A-Fa-f\-]{36})\}(.*)$");
            if (!m.Success) return raw;
            try
            {
                if (SHGetKnownFolderPath(Guid.Parse(m.Groups[1].Value), 0, IntPtr.Zero, out IntPtr p) != 0) return raw;
                string folder = Marshal.PtrToStringUni(p) ?? "";
                Marshal.FreeCoTaskMem(p);
                return folder + m.Groups[2].Value;
            }
            catch { return raw; }
        }

        // ------------------------------------------------------------------ mouse (a ilha repassa os eventos)

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        /// <summary>Posição do mouse empacotada como o Windows manda para os apps da bandeja (px da tela).</summary>
        static uint MouseParam()
        {
            GetCursorPos(out var p);
            return (uint)((p.Y & 0xFFFF) << 16 | (p.X & 0xFFFF));
        }

        /// <summary>Onde o ícone está na tela (px): alguns apps abrem o menu/janela deles ali (Shell_NotifyIconGetRect).</summary>
        public static void SetPlacement(MsTray.NotifyIcon i, int left, int top, int right, int bottom) =>
            i.Placement = new NativeMethods.Rect(left, top, right, bottom);

        public static void MouseEnter(MsTray.NotifyIcon i) => Safe(() => i.IconMouseEnter(MouseParam()));
        public static void MouseLeave(MsTray.NotifyIcon i) => Safe(() => i.IconMouseLeave(MouseParam()));
        public static void MouseMove(MsTray.NotifyIcon i) => Safe(() => i.IconMouseMove(MouseParam()));
        public static void MouseDown(MsTray.NotifyIcon i, MouseButton b)
        {
            WatchMenu(i);
            Safe(() => i.IconMouseDown(b, MouseParam(), System.Windows.Forms.SystemInformation.DoubleClickTime));
        }
        public static void MouseUp(MsTray.NotifyIcon i, MouseButton b) =>
            Safe(() => i.IconMouseUp(b, MouseParam(), System.Windows.Forms.SystemInformation.DoubleClickTime));

        // ------------------------------------------------------------------ menu aberto pelo ícone

        const double MenuGraceSeconds = 1.5;
        static uint _menuPid;
        static DateTime _menuClick;
        static HashSet<IntPtr> _menuBefore = new();
        static DateTime _menuChecked;
        static bool _menuCached;

        /// <summary>
        /// Clicou num ícone: daqui em diante, o menu (ou o painel) que o app abrir segura o Dock à mostra.
        /// Guarda as janelas flutuantes que o app já tinha, para contar só as que abrirem agora.
        /// </summary>
        static void WatchMenu(MsTray.NotifyIcon i)
        {
            try
            {
                Native.GetWindowThreadProcessId(i.HWnd, out uint pid);
                _menuPid = pid;
                _menuClick = DateTime.UtcNow;
                _menuBefore = FloatingWindows(pid);
                _menuChecked = default;
            }
            catch { _menuPid = 0; }
        }

        /// <summary>
        /// O app do último ícone clicado está com um menu/painel aberto (janela nova, visível, por cima ou de
        /// ferramenta, ou o menu clássico "#32768"). Logo depois do clique vale como aberto (o menu demora a surgir).
        /// A janela principal que o clique esquerdo abre não conta: ela tem barra de título e não fica por cima.
        /// </summary>
        public static bool MenuOpen
        {
            get
            {
                if (_menuPid == 0) return false;
                var now = DateTime.UtcNow;
                if ((now - _menuClick).TotalSeconds < MenuGraceSeconds) return true;
                if ((now - _menuChecked).TotalMilliseconds < 150) return _menuCached;
                _menuChecked = now;
                _menuCached = false;
                foreach (var h in FloatingWindows(_menuPid))
                    if (!_menuBefore.Contains(h))
                    {
                        _menuCached = true;
                        break;
                    }
                if (!_menuCached) _menuPid = 0; // fechou: para de olhar
                return _menuCached;
            }
        }

        static HashSet<IntPtr> FloatingWindows(uint pid)
        {
            const long WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
            var set = new HashSet<IntPtr>();
            Native.EnumWindows((h, _) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                Native.GetWindowThreadProcessId(h, out uint p);
                if (p != pid) return true;
                long ex = Native.GetExStyle(h);
                if ((ex & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) != 0 || Native.GetClass(h) == "#32768") set.Add(h);
                return true;
            }, IntPtr.Zero);
            return set;
        }

        static void Safe(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Info("Bandeja: " + ex.Message); }
        }

        /// <summary>Nome para a lista de escolha: a primeira linha da dica ou o nome do exe.</summary>
        public static string DisplayName(MsTray.NotifyIcon i)
        {
            string t = (i.Title ?? "").Split('\n')[0].Trim();
            if (t.Length > 0) return t;
            return string.IsNullOrEmpty(i.Path) ? "Ícone" : Path.GetFileNameWithoutExtension(i.Path);
        }

        // ------------------------------------------------------------------ mudanças

        void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null) foreach (MsTray.NotifyIcon i in e.NewItems) Watch(i);
            if (e.OldItems != null)
                foreach (MsTray.NotifyIcon i in e.OldItems)
                {
                    i.PropertyChanged -= OnIconChanged;
                    _watched.Remove(i);
                    _shown.Remove(i);
                }
            Kick();
        }

        void Watch(MsTray.NotifyIcon i)
        {
            if (!_watched.Add(i)) return;
            _shown[i] = !i.IsHidden && i.Icon != null;
            i.PropertyChanged += OnIconChanged;
        }

        readonly Dictionary<MsTray.NotifyIcon, bool> _shown = new();

        void OnIconChanged(object? sender, PropertyChangedEventArgs e)
        {
            // a imagem e a dica mudam sozinhas (ligação de dados na ilha); só refaz a lista se mudar quem entra nela
            if (sender is not MsTray.NotifyIcon i) return;
            bool shown = !i.IsHidden && i.Icon != null;
            if (!_shown.TryGetValue(i, out bool was) || was != shown)
            {
                _shown[i] = shown;
                Kick();
            }
        }

        void Kick()
        {
            if (_disposed) return;
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>Solta a bandeja: os apps devolvem os ícones ao Explorer (TaskbarCreated).</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _debounce.Stop();
            try
            {
                _shell.NotificationArea.TrayIcons.CollectionChanged -= OnCollectionChanged;
                foreach (var i in _watched) i.PropertyChanged -= OnIconChanged;
                _watched.Clear();
                _shell.Dispose();
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }
}
