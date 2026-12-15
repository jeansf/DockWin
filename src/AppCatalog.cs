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
        }

        public string Name { get; }
        /// <summary>Nome no <c>shell:AppsFolder</c> (ID de app da Loja ou caminho do app); abre com <see cref="Target"/>.</summary>
        public string Id { get; }
        public string Target => Shell.AppsFolder + Id;
        /// <summary>Nome sem acentos e em minúsculas, para a pesquisa.</summary>
        public string Search { get; }
        public ImageSource? Icon { get; set; }
        /// <summary>Fixado no Iniciar do Windows (o menu de contexto dele tem "Desafixar de Iniciar").</summary>
        public bool StartPinned { get; set; }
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
                list.Add(e);
            }
            var cmp = StringComparer.Create(new CultureInfo("pt-BR"), ignoreCase: true);
            list.Sort((a, b) => cmp.Compare(a.Name, b.Name));
            return list;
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

        /// <summary>
        /// Pesquisa: o nome começa com o texto, depois uma palavra do nome começa com ele, depois contém.
        /// Também aceita as iniciais ("vsc" → "Visual Studio Code").
        /// </summary>
        public static List<AppEntry> Find(IEnumerable<AppEntry> apps, string query, int max = 60)
        {
            string q = Normalize(query.Trim());
            if (q.Length == 0) return new List<AppEntry>();
            int Rank(AppEntry e)
            {
                if (e.Search.StartsWith(q, StringComparison.Ordinal)) return 0;
                var words = e.Search.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 1;
                if (e.Search.Contains(q, StringComparison.Ordinal)) return 2;
                if (q.Length >= 2 && string.Concat(words.Select(w => w[0])).StartsWith(q, StringComparison.Ordinal)) return 3;
                return -1;
            }
            return apps.Select(e => (e, r: Rank(e))).Where(x => x.r >= 0)
                .OrderBy(x => x.r).ThenBy(x => x.e.Name.Length)
                .Take(max).Select(x => x.e).ToList();
        }
    }
}
