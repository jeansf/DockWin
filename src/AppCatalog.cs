using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;

namespace DockWin
{
    /// <summary>Um app instalado, como na lista "Todos os apps" do Iniciar do Windows.</summary>
    internal sealed class AppEntry
    {
        public AppEntry(string name, string id)
        {
            Name = name;
            Id = id;
            Search = AppCatalog.Normalize(name);
            Aliases = AppCatalog.AliasesFor(Search, id);
        }

        public string Name { get; }
        /// <summary>Nome no <c>shell:AppsFolder</c> (ID de app da Loja ou caminho do app); abre com <see cref="Target"/>.</summary>
        public string Id { get; }
        public string Target => Shell.AppsFolder + Id;
        /// <summary>Nome sem acentos e em minúsculas, para a pesquisa.</summary>
        public string Search { get; }
        /// <summary>
        /// Outros nomes para a pesquisa (normalizados): o do exe ("notepad" para o Bloco de Notas), o do pacote da Loja
        /// e o nome em inglês dos apps do Windows. Assim "note" acha o Bloco de Notas, como no Iniciar do Windows.
        /// </summary>
        public string[] Aliases { get; }
        public ImageSource? Icon { get; set; }
        /// <summary>Fixado no Iniciar do Windows (o menu de contexto dele tem "Desafixar de Iniciar").</summary>
        public bool StartPinned { get; set; }
        /// <summary>Quando foi instalado (<see cref="DateTime.MinValue"/> = não se sabe). Ver <see cref="AppCatalog.Recent"/>.</summary>
        public DateTime Added { get; set; }
    }

    /// <summary>
    /// Os apps instalados, lidos de <c>shell:AppsFolder</c> (a mesma lista do Iniciar do Windows) numa thread STA
    /// separada. Fica guardada; cada abertura do Iniciar pede uma releitura em segundo plano (app instalado/removido).
    /// Os ícones (48 px) também são carregados fora da thread da interface e ficam guardados.
    /// </summary>
    internal static class AppCatalog
    {
        public const int IconPixels = 48;

        static List<AppEntry>? _apps;
        static DateTime _loadedAt;
        static Task<List<AppEntry>>? _loading;
        static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
        static readonly object IconLock = new();

        /// <summary>A última lista lida (null antes da primeira leitura).</summary>
        public static IReadOnlyList<AppEntry>? Cached => _apps;

        /// <summary>Lê a lista (ou devolve a guardada, se foi lida há menos de <paramref name="maxAge"/>).</summary>
        public static Task<List<AppEntry>> LoadAsync(TimeSpan maxAge)
        {
            if (_apps != null && DateTime.UtcNow - _loadedAt < maxAge) return Task.FromResult(_apps);
            if (_loading != null) return _loading;
            var tcs = new TaskCompletionSource<List<AppEntry>>();
            var t = new Thread(() =>
            {
                try
                {
                    var list = Enumerate();
                    _apps = list;
                    _loadedAt = DateTime.UtcNow;
                    tcs.SetResult(list);
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                    tcs.SetResult(_apps ?? new List<AppEntry>());
                }
                finally { _loading = null; }
            }) { IsBackground = true, Name = "DockWin.Apps" };
            t.SetApartmentState(ApartmentState.STA);
            _loading = tcs.Task;
            t.Start();
            return _loading;
        }

        static List<AppEntry> Enumerate()
        {
            var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell.Application indisponível");
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            var list = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var shortcuts = StartMenuShortcuts();
            foreach (dynamic item in folder.Items())
            {
                string name = (string)item.Name ?? "";
                string id = (string)item.Path ?? "";
                if (name.Length == 0 || id.Length == 0) continue;
                // links de sites (atalhos "Internet") não são apps
                if (id.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || id.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(name + "|" + id)) continue;
                var e = new AppEntry(name, id) { StartPinned = HasVerb(item, UnpinVerbs) };
                lock (IconLock) if (Icons.TryGetValue(id, out var icon)) e.Icon = icon;
                string linkTarget = LinkTarget(item);
                e.Added = InstallDate(id, linkTarget, shortcuts);
                list.Add(e);
            }
            MarkFirstSeen(list);
            var cmp = StringComparer.Create(new CultureInfo("pt-BR"), ignoreCase: true);
            list.Sort((a, b) => cmp.Compare(a.Name, b.Name));
            return list;
        }

        // ----- adicionados recentemente
        //
        // O Iniciar do Windows guarda a data de instalação só para ele. Aqui, cada app ganha uma data na primeira vez que
        // o DockWin o vê, guardada em apps-vistos.json (fica fixa: atualizar o app não o torna "recente" de novo, nem
        // quando o instalador recria o atalho ou a Loja troca o pacote). Essa data é a de criação do atalho do app no menu
        // Iniciar, se houver (o instalador cria ao instalar); senão, a hora em que foi visto. Na primeira leitura de
        // todas (sem o arquivo), quem não tem atalho entra sem data (já estava instalado: não é "recente").

        public const int RecentDays = 14;
        public const int RecentMax = 5;

        /// <summary>Os instalados nos últimos <see cref="RecentDays"/> dias, do mais novo para o mais antigo.</summary>
        public static List<AppEntry> Recent(IEnumerable<AppEntry> apps) =>
            apps.Where(a => a.Added > DateTime.Now.AddDays(-RecentDays))
                .OrderByDescending(a => a.Added)
                .Take(RecentMax)
                .ToList();

        static string LinkTarget(dynamic item)
        {
            try { return (string?)item.ExtendedProperty("System.Link.TargetParsingPath") ?? ""; }
            catch { return ""; }
        }

        /// <summary>Atalhos do menu Iniciar (do usuário e de todos): alvo e ID de app → quando o atalho foi criado.</summary>
        static Dictionary<string, DateTime> StartMenuShortcuts()
        {
            var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                     })
            {
                if (string.IsNullOrEmpty(root) || !System.IO.Directory.Exists(root)) continue;
                IEnumerable<string> files;
                try { files = System.IO.Directory.EnumerateFiles(root, "*.lnk", System.IO.SearchOption.AllDirectories).ToList(); }
                catch (Exception ex) { Log.Info("Recentes: " + ex.Message); continue; }
                foreach (string lnk in files)
                {
                    try
                    {
                        var when = System.IO.File.GetCreationTime(lnk);
                        var (target, _, appId) = Shell.ReadShortcut(lnk);
                        void Put(string key)
                        {
                            if (key.Length == 0) return;
                            // o mesmo app em dois atalhos: vale o mais antigo (o outro pode ter vindo de uma atualização)
                            if (!map.TryGetValue(key, out var old) || when < old) map[key] = when;
                        }
                        Put(target);
                        Put(appId);
                    }
                    catch { }
                }
            }
            return map;
        }

        /// <summary>Data de criação do atalho do app no menu Iniciar (MinValue sem atalho, como os apps da Loja).</summary>
        static DateTime InstallDate(string id, string target, Dictionary<string, DateTime> shortcuts)
        {
            if (shortcuts.TryGetValue(id, out var d)) return d;
            if (target.Length > 0 && shortcuts.TryGetValue(target, out d)) return d;
            return DateTime.MinValue;
        }

        static string FirstSeenFile => System.IO.Path.Combine(Settings.Folder, "apps-vistos.json");

        /// <summary>Fixa a data de cada app na primeira vez que ele aparece (guardada em apps-vistos.json).</summary>
        static void MarkFirstSeen(List<AppEntry> list)
        {
            try
            {
                Dictionary<string, DateTime>? seen = null;
                bool first = !System.IO.File.Exists(FirstSeenFile);
                if (!first)
                    seen = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTime>>(System.IO.File.ReadAllText(FirstSeenFile));
                seen ??= new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                seen = new Dictionary<string, DateTime>(seen, StringComparer.OrdinalIgnoreCase);
                bool changed = first;
                foreach (var e in list)
                {
                    if (!seen.TryGetValue(e.Id, out var when))
                    {
                        // e.Added aqui = data do atalho (InstallDate); sem atalho: agora, ou "sem data" na primeira leitura
                        when = e.Added != DateTime.MinValue ? e.Added : first ? DateTime.MinValue : DateTime.Now;
                        seen[e.Id] = when;
                        changed = true;
                    }
                    e.Added = when;
                }
                if (changed)
                    System.IO.File.WriteAllText(FirstSeenFile, System.Text.Json.JsonSerializer.Serialize(seen));
            }
            catch (Exception ex) { Log.Info("Recentes (apps da Loja): " + ex.Message); }
        }

        // ----- fixados do Iniciar do Windows
        //
        // O Windows 11 guarda os fixados do Iniciar em start2.bin (criptografado, formato não documentado) e não há
        // API para ler. Mas o menu de contexto de cada app em shell:AppsFolder tem "Fixar em Iniciar" ou "Desafixar
        // de Iniciar": isso diz quais estão fixados (a ordem não dá para saber: ficam em ordem alfabética). Chamar o verbo
        // "Fixar em Iniciar" por programa dá E_ACCESSDENIED (o Windows só deixa o usuário fixar pelos menus dele).
        // Os nomes dos verbos são traduzidos.

        static readonly string[] PinVerbs = { "fixar em iniciar", "pin to start", "anclar a inicio" };
        static readonly string[] UnpinVerbs = { "desafixar de iniciar", "unpin from start", "desanclar de inicio" };

        static string VerbName(dynamic verb) => ((string)verb.Name ?? "").Replace("&", "").Trim().ToLowerInvariant();

        static bool HasVerb(dynamic item, string[] names)
        {
            try
            {
                foreach (dynamic v in item.Verbs())
                    if (Array.IndexOf(names, VerbName(v)) >= 0) return true;
            }
            catch { /* item sem menu */ }
            return false;
        }

        /// <summary>Fixa/desafixa o app no Iniciar do Windows (thread STA separada). <paramref name="done"/>: deu certo?</summary>
        public static void SetStartPinned(AppEntry e, bool pin, Dispatcher ui, Action<bool> done)
        {
            var t = new Thread(() =>
            {
                bool ok = false;
                try
                {
                    var type = Type.GetTypeFromProgID("Shell.Application")!;
                    dynamic shell = Activator.CreateInstance(type)!;
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    var names = pin ? PinVerbs : UnpinVerbs;
                    foreach (dynamic item in folder.Items())
                    {
                        if (!string.Equals((string)item.Path, e.Id, StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (dynamic v in item.Verbs())
                        {
                            if (Array.IndexOf(names, VerbName(v)) < 0) continue;
                            v.DoIt();
                            ok = true;
                            break;
                        }
                        break;
                    }
                }
                catch (Exception ex) { Log.Error(ex); }
                if (ok) e.StartPinned = pin;
                else Log.Info("Iniciar: não deu para " + (pin ? "fixar " : "desafixar ") + e.Name);
                ui.BeginInvoke(() => done(ok));
            }) { IsBackground = true, Name = "DockWin.Fixar" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        /// <summary>
        /// Carrega os ícones que faltam (na ordem dada: os visíveis primeiro) numa thread STA e avisa
        /// <paramref name="loaded"/> na thread da interface. Cancela com <paramref name="token"/> (o Iniciar fechou).
        /// </summary>
        public static void LoadIcons(IReadOnlyList<AppEntry> entries, Dispatcher ui, Action<AppEntry> loaded, CancellationToken token)
        {
            var pending = entries.Where(e => e.Icon == null).ToList();
            if (pending.Count == 0) return;
            var t = new Thread(() =>
            {
                foreach (var e in pending)
                {
                    if (token.IsCancellationRequested) return;
                    ImageSource? icon;
                    bool known;
                    lock (IconLock) known = Icons.TryGetValue(e.Id, out icon);
                    if (!known)
                    {
                        icon = Shell.LoadIconSized(e.Target, IconPixels);
                        lock (IconLock) Icons[e.Id] = icon;
                    }
                    if (icon == null) continue;
                    var img = icon;
                    ui.BeginInvoke(() =>
                    {
                        e.Icon = img;
                        loaded(e);
                    }, DispatcherPriority.Background);
                }
            }) { IsBackground = true, Name = "DockWin.Icones" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        /// <summary>Minúsculas e sem acentos ("Configurações" → "configuracoes").</summary>
        public static string Normalize(string s)
        {
            var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString();
        }

        // ----- outros nomes (exe, pacote, inglês)

        /// <summary>Nome em inglês/comando dos apps do Windows, pelo nome em português (normalizado).</summary>
        static readonly Dictionary<string, string> KnownAliases = new()
        {
            ["bloco de notas"] = "notepad",
            ["calculadora"] = "calculator calc",
            ["prompt de comando"] = "cmd command prompt",
            ["gerenciador de tarefas"] = "task manager taskmgr",
            ["explorador de arquivos"] = "file explorer explorer",
            ["painel de controle"] = "control panel",
            ["editor do registro"] = "regedit registry editor",
            ["ferramenta de captura"] = "snipping tool snip print",
            ["configuracoes"] = "settings",
            ["fotos"] = "photos",
            ["relogio"] = "clock alarms timer",
            ["mapa de caracteres"] = "charmap character map",
            ["teclado virtual"] = "osk on-screen keyboard",
            ["lupa"] = "magnifier magnify",
            ["narrador"] = "narrator",
            ["conexao de area de trabalho remota"] = "mstsc rdp remote desktop",
            ["monitor de recursos"] = "resmon resource monitor",
            ["informacoes do sistema"] = "msinfo32 system information",
            ["limpeza de disco"] = "cleanmgr disk cleanup",
            ["visualizador de eventos"] = "eventvwr event viewer",
            ["gerenciamento do computador"] = "compmgmt computer management",
            ["servicos"] = "services",
            ["agendador de tarefas"] = "taskschd task scheduler",
            ["desfragmentar e otimizar unidades"] = "defrag dfrgui",
            ["gravador de som"] = "sound recorder",
            ["seguranca do windows"] = "windows security defender antivirus",
            ["central de comandos"] = "terminal",
        };

        /// <summary>Palavras que não ajudam a achar o app (aparecem em quase todos os pacotes).</summary>
        static readonly string[] NoiseWords = { "microsoft", "windows", "app", "exe", "lnk" };

        /// <summary>
        /// Outros nomes de um app: o nome do exe (ID de app de programa = caminho: "...\notepad.exe" → "notepad"), o do
        /// pacote da Loja ("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" → "windowsnotepad", "notepad") e os de
        /// <see cref="KnownAliases"/>.
        /// </summary>
        internal static string[] AliasesFor(string search, string id)
        {
            var set = new List<string>();
            void Add(string? a)
            {
                if (string.IsNullOrWhiteSpace(a)) return;
                a = Normalize(a.Trim());
                if (a.Length < 2 || set.Contains(a) || search == a || Array.IndexOf(NoiseWords, a) >= 0) return;
                set.Add(a);
            }
            void AddWithParts(string token)
            {
                Add(token);
                // "WindowsNotepad" → "notepad"; "Microsoft.ScreenSketch" → "screen", "sketch"
                foreach (var w in SplitCamel(token)) Add(w);
                foreach (var prefix in new[] { "Windows", "Microsoft" })
                    if (token.Length > prefix.Length + 2 && token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        Add(token.Substring(prefix.Length));
            }

            int bang = id.IndexOf('!');
            if (bang > 0 && id.IndexOf('\\') < 0)
            {
                // app da Loja: família do pacote (antes do "_") sem o editor ("Microsoft.")
                string family = id.Substring(0, bang);
                int us = family.IndexOf('_');
                if (us > 0) family = family.Substring(0, us);
                var segs = family.Split('.', StringSplitOptions.RemoveEmptyEntries);
                for (int i = segs.Length > 1 ? 1 : 0; i < segs.Length; i++) AddWithParts(segs[i]);
                string app = id.Substring(bang + 1);
                if (!app.Equals("App", StringComparison.OrdinalIgnoreCase)) AddWithParts(app);
            }
            else
            {
                // programa: o ID é o caminho (às vezes com uma pasta conhecida em GUID no começo)
                string file = id;
                int slash = Math.Max(file.LastIndexOf('\\'), file.LastIndexOf('/'));
                if (slash >= 0) file = file.Substring(slash + 1);
                int dot = file.LastIndexOf('.');
                if (dot > 0) file = file.Substring(0, dot);
                if (file.Length > 0 && file.IndexOf('{') < 0) AddWithParts(file);
            }

            if (KnownAliases.TryGetValue(search, out var known))
            {
                Add(known);
                foreach (var w in known.Split(' ', StringSplitOptions.RemoveEmptyEntries)) Add(w);
            }
            return set.ToArray();
        }

        /// <summary>"WindowsNotepad" → "Windows", "Notepad"; "notepad++" fica igual.</summary>
        static IEnumerable<string> SplitCamel(string s)
        {
            int start = 0;
            for (int i = 1; i < s.Length; i++)
            {
                if (char.IsUpper(s[i]) && char.IsLower(s[i - 1]))
                {
                    yield return s.Substring(start, i - start);
                    start = i;
                }
            }
            if (start > 0) yield return s.Substring(start);
        }

        static readonly char[] WordSeparators = { ' ', '-', '_', '.', '(', ')' };

        /// <summary>
        /// Nota de um texto contra a pesquisa (menor = melhor; -1 = não combina): o nome começa com o texto (0), uma
        /// palavra do nome começa com ele (1), o nome contém (2), iniciais ("vsc" → "Visual Studio Code", 3), um dos
        /// outros nomes (ou uma palavra dele) começa com ele (1) ou contém (4).
        /// </summary>
        internal static int Rank(string search, IReadOnlyList<string> aliases, string q)
        {
            if (search.StartsWith(q, StringComparison.Ordinal)) return 0;
            var words = search.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 1;
            foreach (var a in aliases)
                if (a.StartsWith(q, StringComparison.Ordinal) || a.Contains(" " + q, StringComparison.Ordinal)) return 1;
            if (search.Contains(q, StringComparison.Ordinal)) return 2;
            if (q.Length >= 2 && words.Length > 1 && string.Concat(words.Select(w => w[0])).StartsWith(q, StringComparison.Ordinal)) return 3;
            if (q.Length >= 3)
                foreach (var a in aliases)
                    if (a.Contains(q, StringComparison.Ordinal)) return 4;
            return -1;
        }

        /// <summary>
        /// Pesquisa nos apps pelo nome e pelos outros nomes (<see cref="AppEntry.Aliases"/>), na ordem de <see cref="Rank"/>.
        /// </summary>
        public static List<AppEntry> Find(IEnumerable<AppEntry> apps, string query, int max = 60)
        {
            string q = Normalize(query.Trim());
            if (q.Length == 0) return new List<AppEntry>();
            return apps.Select(e => (e, r: Rank(e.Search, e.Aliases, q))).Where(x => x.r >= 0)
                .OrderBy(x => x.r).ThenBy(x => x.e.Name.Length)
                .Take(max).Select(x => x.e).ToList();
        }
    }
}
