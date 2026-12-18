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
                Reconcile();
                Changed?.Invoke();
            };
            _shell.NotificationArea.TrayIcons.CollectionChanged += OnCollectionChanged;
            _shell.NotificationArea.Initialize();
            foreach (var i in _shell.NotificationArea.TrayIcons) Watch(i);
            Reconcile();
            _ownerCheck.Tick += (_, _) => CheckOwner();
            _ownerCheck.Start();
            CheckOwner();
        }

        // ------------------------------------------------------------------ quem recebe os ícones

        readonly DispatcherTimer _ownerCheck = new() { Interval = TimeSpan.FromSeconds(5) };
        bool _lostLogged;

        [DllImport("user32.dll")] static extern bool GetWindowBand(IntPtr hwnd, out uint band);

        /// <summary>
        /// Os apps mandam os ícones para a primeira "Shell_TrayWnd" que o <c>FindWindow</c> acha. A nossa é TOPMOST
        /// (o ManagedShell reafirma), mas uma janela numa faixa de z mais alta ganha mesmo assim: visto no Windows
        /// 26300, a barra do Explorer na faixa 6 (a do Iniciar do Windows) e a nossa na 1, e nenhum ícone chegava.
        /// Não há como baixar a faixa de outra janela: aqui só fica no log, para saber quando acontece.
        /// </summary>
        void CheckOwner()
        {
            if (_disposed) return;
            try
            {
                IntPtr first = Native.FindWindow("Shell_TrayWnd", null);
                Native.GetWindowThreadProcessId(first, out uint pid);
                bool ours = pid == (uint)Environment.ProcessId;
                if (ours)
                {
                    if (_lostLogged) Log.Info("Bandeja: os ícones voltaram a vir para o DockWin");
                    _lostLogged = false;
                    return;
                }
                if (_lostLogged) return;
                _lostLogged = true;
                GetWindowBand(first, out uint band);
                Log.Info($"Bandeja: os apps mandam os ícones para a barra do Explorer (faixa {band}), não para o DockWin");
            }
            catch { }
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
            i.GUID != Guid.Empty ? i.GUID.ToString().ToLowerInvariant() : ExeName(i) + ":" + i.UID;

        static string ExeName(MsTray.NotifyIcon i) => Path.GetFileName(i.Path ?? "").ToLowerInvariant();

        /// <summary>
        /// Classe da janela dona do ícone sem o que muda a cada execução ou versão: WPF "HwndWrapper[app;;guid]",
        /// WinForms "WindowsForms10.Window.8.app.0.hash_r9_ad1", sequências hexadecimais longas.
        /// </summary>
        static string ClassOf(MsTray.NotifyIcon i)
        {
            try
            {
                string c = Native.GetClass(i.HWnd);
                int b = c.IndexOf('[');
                if (b >= 0) c = c.Substring(0, b);
                c = Regex.Replace(c, @"\.app\..*$", ".app");
                return Regex.Replace(c, "[0-9A-Fa-f]{8,}", "#");
            }
            catch { return ""; }
        }

        // ------------------------------------------------------------------ reconhecer o mesmo ícone

        /// <summary>
        /// Anota os ícones presentes em <see cref="Settings.TrayKnown"/> e conserta a chave dos que mudaram de chave sem
        /// mudar de app. Um ícone nunca visto (fora de vistos, ordem e fixados):
        /// 1. Se o mesmo exe tem um ícone guardado que não está presente agora, é ele com outra chave (o Discord e
        ///    outros apps Electron tiram o GUID do caminho, que tem a versão; outros mudam o UID): a chave antiga é
        ///    trocada pela nova na ordem e nos fixados. Com mais de um candidato, desempata pela classe da janela,
        ///    pelo UID e pela dica; sem desempate, não troca. O explorer.exe nunca entra aqui: os ícones dele
        ///    (Bluetooth, microfone em uso, remover hardware...) têm cada um o seu GUID fixo e não podem ser trocados
        ///    entre si quando um some e outro aparece.
        /// 2. Senão é novo de verdade: depois da primeira escolha, entra à mostra se o Windows o mostra.
        /// </summary>
        void Reconcile()
        {
            if (_disposed) return;
            try
            {
                var present = _shell.NotificationArea.TrayIcons
                    .Where(i => !IsDuplicateOfIsland(i) && (i.GUID != Guid.Empty || !string.IsNullOrEmpty(i.Path)))
                    .ToList();
                // primeira vez com esta versão: o que já está aí só é anotado (não muda o que o usuário já arrumou)
                bool firstTime = _settings.TrayKnown == null;
                var known = _settings.TrayKnown ??= new Dictionary<string, TrayIconInfo>();
                var order = _settings.TrayOrder;
                var pinned = _settings.TrayPinned;
                var presentKeys = new HashSet<string>(present.Select(Key));
                bool changed = false;

                foreach (var i in present)
                {
                    string key = Key(i);
                    string exe = ExeName(i);
                    var info = new TrayIconInfo { Exe = exe, Class = ClassOf(i), Uid = i.UID, Name = DisplayName(i), Seen = DateTime.Now };
                    bool seen = firstTime || known.ContainsKey(key) || order?.Contains(key) == true || pinned?.Contains(key) == true;
                    if (!seen && exe.Length > 0 && exe != "explorer.exe")
                    {
                        string? old = FindRenamed(info, presentKeys);
                        if (old != null)
                        {
                            Log.Info($"Bandeja: {exe} trocou de chave ({old} → {key}), mantém o lugar");
                            Rename(old, key);
                            seen = true;
                        }
                    }
                    if (!seen && pinned != null && PromotedByWindows(i) && !pinned.Contains(key))
                        pinned.Add(key);
                    // grava a data só uma vez por dia (o config não precisa ser regravado a cada ícone que pisca)
                    if (!known.TryGetValue(key, out var was) || was.Exe != info.Exe || was.Class != info.Class
                        || was.Uid != info.Uid || was.Seen.Date != info.Seen.Date)
                    {
                        known[key] = info;
                        changed = true;
                    }
                    if (!seen) changed = true;
                }

                // não deixa crescer sem fim: some o que não aparece há um ano e não está na ordem nem nos fixados
                foreach (var k in known.Where(p => p.Value.Seen < DateTime.Now.AddDays(-365)
                             && order?.Contains(p.Key) != true && pinned?.Contains(p.Key) != true).Select(p => p.Key).ToList())
                {
                    known.Remove(k);
                    changed = true;
                }
                if (changed) _settings.Save();
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>A chave guardada (ausente agora) que é este mesmo ícone do mesmo exe, ou null se não der para saber.</summary>
        string? FindRenamed(TrayIconInfo now, HashSet<string> presentKeys)
        {
            var stored = new HashSet<string>();
            if (_settings.TrayKnown != null) stored.UnionWith(_settings.TrayKnown.Keys);
            if (_settings.TrayOrder != null) stored.UnionWith(_settings.TrayOrder);
            if (_settings.TrayPinned != null) stored.UnionWith(_settings.TrayPinned);

            var candidates = new List<(string Key, TrayIconInfo? Info)>();
            foreach (string k in stored)
            {
                if (presentKeys.Contains(k)) continue;
                TrayIconInfo? info = null;
                _settings.TrayKnown?.TryGetValue(k, out info);
                string exe = info?.Exe ?? ExeOfKey(k);
                if (exe == now.Exe) candidates.Add((k, info));
            }
            if (candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0].Key;
            foreach (var test in new Func<TrayIconInfo, bool>[]
                     {
                         c => c.Class == now.Class,
                         c => c.Uid == now.Uid,
                         c => c.Name.Length > 0 && string.Equals(c.Name, now.Name, StringComparison.CurrentCultureIgnoreCase),
                     })
            {
                var narrowed = candidates.Where(c => c.Info != null && test(c.Info)).ToList();
                if (narrowed.Count == 1) return narrowed[0].Key;
                if (narrowed.Count > 1) candidates = narrowed;
            }
            return null;
        }

        /// <summary>O exe de uma chave "nome do exe:UID" (configs antigos, sem <see cref="Settings.TrayKnown"/>); GUID dá "".</summary>
        static string ExeOfKey(string key)
        {
            int c = key.LastIndexOf(':');
            return c > 0 ? key.Substring(0, c) : "";
        }

        /// <summary>Troca a chave antiga pela nova na ordem, nos fixados e nos vistos, no mesmo lugar.</summary>
        void Rename(string old, string key)
        {
            static void In(List<string>? list, string old, string key)
            {
                if (list == null) return;
                int at = list.IndexOf(old);
                if (at < 0) return;
                list.Remove(key);
                at = list.IndexOf(old);
                list[at] = key;
            }
            In(_settings.TrayOrder, old, key);
            In(_settings.TrayPinned, old, key);
            _settings.TrayKnown?.Remove(old);
        }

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
            if (_windowsPromoted.TryGetValue(i.Path.ToLowerInvariant(), out bool p)) return p;
            // versão nova numa pasta nova (Discord: app-1.0.9xxx): o Windows ainda não tem esse caminho; vale a
            // escolha feita para o mesmo exe em outra pasta. O explorer.exe tem vários ícones: não generaliza.
            string exe = ExeName(i);
            if (exe.Length == 0 || exe == "explorer.exe") return false;
            return _windowsPromoted.Any(e => e.Value && Path.GetFileName(e.Key) == exe);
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
            _ownerCheck.Stop();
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
