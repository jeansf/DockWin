using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockWin
{
    /// <summary>De onde vem um ícone da bandeja já visto (ver <see cref="Settings.TrayKnown"/>).</summary>
    internal sealed class TrayIconInfo
    {
        /// <summary>Nome do exe, em minúsculas (sem a pasta, que muda com a versão).</summary>
        [JsonPropertyName("exe")] public string Exe { get; set; } = "";
        /// <summary>Classe da janela dona do ícone, sem as partes que mudam a cada execução.</summary>
        [JsonPropertyName("classe")] public string Class { get; set; } = "";
        [JsonPropertyName("uid")] public uint Uid { get; set; }
        /// <summary>Primeira linha da dica quando foi visto (só para desempatar).</summary>
        [JsonPropertyName("nome")] public string Name { get; set; } = "";
        [JsonPropertyName("visto")] public DateTime Seen { get; set; }
    }

    /// <summary>
    /// Item fixado no Dock (a posição na lista é a posição no Dock): app, pasta, arquivo ou separador.
    /// </summary>
    internal sealed class PinnedApp
    {
        /// <summary>Alvo de um separador colocado pelo usuário ("separador:&lt;id&gt;"; o id deixa cada um único).</summary>
        public const string SeparatorPrefix = "separador:";

        public static PinnedApp NewSeparator() => new() { Target = SeparatorPrefix + Guid.NewGuid().ToString("N")[..8] };

        [JsonIgnore] public bool IsSeparator => Target.StartsWith(SeparatorPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>É um programa (tem janelas para reconhecer). Senão é pasta ou arquivo.</summary>
        [JsonIgnore] public bool IsApp => !IsSeparator && (ExePath.Length > 0 || AppId.Length > 0
            || Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || Target.StartsWith(Shell.AppsFolder, StringComparison.OrdinalIgnoreCase));

        /// <summary>Nome mostrado no balão. Vazio = nome do shell.</summary>
        [JsonPropertyName("nome")] public string Name { get; set; } = "";
        /// <summary>O que abrir: exe, atalho, pasta, arquivo ou "shell:AppsFolder\&lt;id&gt;".</summary>
        [JsonPropertyName("alvo")] public string Target { get; set; } = "";
        [JsonPropertyName("argumentos")] public string Args { get; set; } = "";
        /// <summary>Executável usado para reconhecer as janelas abertas deste app.</summary>
        [JsonPropertyName("exe")] public string ExePath { get; set; } = "";
        /// <summary>ID de app (AppUserModelID) usado para reconhecer apps da Loja e afins.</summary>
        [JsonPropertyName("appId")] public string AppId { get; set; } = "";
        /// <summary>Veio da barra do Windows (identidade lá): sai do Dock se for desafixado de lá. Vazio = fixado no Dock.</summary>
        [JsonPropertyName("daBarraWindows")] public string FromTaskbar { get; set; } = "";

        [JsonIgnore] public string Key => AppId.Length > 0 ? "id:" + AppId.ToLowerInvariant()
            : ExePath.Length > 0 ? "exe:" + ExePath.ToLowerInvariant()
            : "alvo:" + Target.ToLowerInvariant();
    }

    /// <summary>Configuração salva em %AppData%\DockWin\config.json.</summary>
    /// <summary>Onde uma parte da ilha de status aparece (gravado como número: 0, 1, 2).</summary>
    internal enum IslandWhere
    {
        Hidden = 0,
        Primary = 1,
        All = 2,
    }

    internal sealed class Settings
    {
        public const double MinSize = 32, MaxSize = 96, MaxMagnified = 140;

        [JsonPropertyName("fixados")] public List<PinnedApp> Pinned { get; set; } = new();
        /// <summary>Tamanho dos ícones (DIP).</summary>
        [JsonPropertyName("tamanho")] public double IconSize { get; set; } = 54;
        [JsonPropertyName("ampliacao")] public bool Magnify { get; set; } = true;
        /// <summary>Tamanho do ícone embaixo do mouse com a ampliação ligada (DIP).</summary>
        [JsonPropertyName("tamanhoAmpliado")] public double MagnifiedSize { get; set; } = 92;
        /// <summary>Ícone pula enquanto o app abre.</summary>
        [JsonPropertyName("animarAbertura")] public bool BounceOnLaunch { get; set; } = true;
        [JsonPropertyName("ocultarAutomaticamente")] public bool AutoHide { get; set; }
        /// <summary>Com "ocultar automaticamente": só esconde se houver janela maximizada na tela do Dock (senão fica à mostra).</summary>
        [JsonPropertyName("ocultarSoMaximizada")] public bool AutoHideOnlyMaximized { get; set; } = true;
        /// <summary>Um Dock em cada monitor; cada um mostra os apps abertos naquela tela. Desligado: só na tela principal, com tudo.</summary>
        [JsonPropertyName("todasAsTelas")] public bool AllScreens { get; set; } = true;
        /// <summary>
        /// Com um Dock em cada tela: cada um mostra só os apps abertos naquela tela; os fixados ficam no da tela principal
        /// (nas outras, só aparecem se estiverem abertos lá). Desligado: todos os Docks iguais, com tudo.
        /// </summary>
        [JsonPropertyName("appsPorTela")] public bool PerScreenApps { get; set; } = true;
        /// <summary>Mostra a prévia das janelas ao parar o mouse num app aberto.</summary>
        [JsonPropertyName("previaJanelas")] public bool WindowPreview { get; set; } = true;
        // ----- ilha de status (canto direito, na altura do Dock): três partes, cada uma oculta, só na tela principal
        // ou em todas as telas (nos Docks de cada tela)

        /// <summary>Relógio (clique: calendário).</summary>
        [JsonPropertyName("ilhaRelogio")] public IslandWhere ClockWhere { get; set; } = IslandWhere.Primary;
        /// <summary>Rede e som (clique: central de controle com Wi-Fi, Bluetooth, brilho, volume, música).</summary>
        [JsonPropertyName("ilhaControles")] public IslandWhere ControlsWhere { get; set; } = IslandWhere.Primary;
        /// <summary>Ícones da bandeja + "^" (só com a barra do Windows escondida: com ela visível, a bandeja é dela).</summary>
        [JsonPropertyName("ilhaBandeja")] public IslandWhere TrayWhere { get; set; } = IslandWhere.Primary;
        /// <summary>Botão do Gerenciador de Tarefas, à esquerda de rede e som.</summary>
        [JsonPropertyName("ilhaGerenciador")] public IslandWhere TaskMgrWhere { get; set; } = IslandWhere.Primary;

        /// <summary>Versões antigas: a ilha inteira ligada/desligada. Lido uma vez e convertido nas três opções acima.</summary>
        [JsonPropertyName("barraStatus"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyShowStatus { get; set; }
        /// <summary>Versões antigas: ícones da bandeja ligados/desligados. Convertido em <see cref="TrayWhere"/>.</summary>
        [JsonPropertyName("iconesBandeja"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyShowTray { get; set; }

        /// <summary>A parte da ilha aparece no Dock desta tela?</summary>
        public static bool On(IslandWhere where, bool primary) => where == IslandWhere.All || where == IslandWhere.Primary && primary;
        /// <summary>Alguma parte da ilha aparece em alguma tela (a bandeja só conta com a barra do Windows escondida).</summary>
        [JsonIgnore] public bool AnyIsland => ClockWhere != IslandWhere.Hidden || ControlsWhere != IslandWhere.Hidden || TaskMgrWhere != IslandWhere.Hidden || TrayWanted;
        [JsonIgnore] public bool TrayWanted => TrayWhere != IslandWhere.Hidden && HideTaskbar;
        /// <summary>
        /// Ícones da bandeja à mostra na ilha, na ordem (chave de <see cref="TrayHost.Key"/>); o resto fica no "^".
        /// null = ainda não escolheu: segue o que está à mostra na barra do Windows.
        /// </summary>
        [JsonPropertyName("bandejaFixados")] public List<string>? TrayPinned { get; set; }
        /// <summary>Ordem dos ícones da bandeja arrumada pelo usuário (na ilha e no "^"). Os que não estão aqui vêm depois.</summary>
        [JsonPropertyName("bandejaOrdem")] public List<string>? TrayOrder { get; set; }
        /// <summary>
        /// Ícones da bandeja já vistos (chave de <see cref="TrayHost.Key"/> → de onde vem). Serve para reconhecer o mesmo
        /// ícone quando a chave muda (o Discord e outros apps Electron tiram o GUID do caminho, que muda a cada versão)
        /// e para saber quais são novos (esses seguem o "à mostra" do Windows).
        /// </summary>
        [JsonPropertyName("bandejaVistos")] public Dictionary<string, TrayIconInfo>? TrayKnown { get; set; }
        /// <summary>A nossa bandeja estava ligada. Se o app caiu assim, a próxima abertura avisa os apps para devolverem os ícones ao Explorer.</summary>
        [JsonPropertyName("bandejaLigada")] public bool TrayHostedByUs { get; set; }
        /// <summary>Mostra também os apps abertos que não estão fixados.</summary>
        /// <summary>Os apps fixados na barra do Windows aparecem no Dock (e saem quando desafixados lá).</summary>
        [JsonPropertyName("seguirFixadosWindows")] public bool FollowWindowsPins { get; set; } = true;
        /// <summary>Fixados da barra do Windows já vistos (para trazer só os novos e saber quais foram desafixados).</summary>
        [JsonPropertyName("fixadosWindowsVistos")] public List<string>? WindowsPinsSeen { get; set; }
        [JsonPropertyName("mostrarAbertos")] public bool ShowRunning { get; set; } = true;
        /// <summary>Botão Iniciar: oculto, só no Dock da tela principal ou em todos (o Iniciar do DockWin abre na tela do clique).</summary>
        [JsonPropertyName("botaoIniciar")] public IslandWhere StartWhere { get; set; } = IslandWhere.Primary;
        /// <summary>Versões antigas: botão Iniciar ligado/desligado. Lido uma vez e convertido em <see cref="StartWhere"/>.</summary>
        [JsonPropertyName("mostrarIniciar"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyShowStart { get; set; }
        /// <summary>Versões antigas: Iniciar também nas outras telas. Convertido em <see cref="StartWhere"/>.</summary>
        [JsonPropertyName("iniciarTodasTelas"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyStartAll { get; set; }
        /// <summary>Tecla Windows sozinha abre o Iniciar do DockWin (na tela do mouse) em vez do Iniciar do Windows.</summary>
        [JsonPropertyName("teclaWindowsIniciar")] public bool WinKeyOpensLauncher { get; set; } = true;
        /// <summary>Iniciar do DockWin: seção "Adicionados recentemente" (apps instalados nos últimos dias), como no do Windows.</summary>
        [JsonPropertyName("iniciarRecentes")] public bool ShowRecentApps { get; set; } = true;
        /// <summary>Central de rede e som: mostra o "Tocando agora" (reprodutor de mídia).</summary>
        [JsonPropertyName("centralMidia")] public bool ShowMediaPlayer { get; set; } = true;
        /// <summary>
        /// Versões antigas tinham um Downloads fixo. Agora é uma pasta fixada como qualquer outra: ao ler um config
        /// antigo com ele ligado, vira separador + pasta Downloads (dá para arrastar para fora). Não é mais gravado.
        /// </summary>
        [JsonPropertyName("mostrarDownloads"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyDownloads { get; set; }
        [JsonPropertyName("mostrarLixeira")] public bool ShowTrash { get; set; } = true;
        /// <summary>Esconde a barra de tarefas do Windows enquanto o DockWin está aberto.</summary>
        [JsonPropertyName("esconderBarraWindows")] public bool HideTaskbar { get; set; }
        /// <summary>Estado da barra do Windows antes do DockWin mexer (ABM_GETSTATE). -1 = não lido.</summary>
        [JsonPropertyName("barraWindowsEstadoOriginal")] public int TaskbarOriginalState { get; set; } = -1;
        /// <summary>True enquanto a barra do Windows está escondida pelo DockWin (para restaurar depois de um fechamento forçado).</summary>
        [JsonPropertyName("barraWindowsEscondida")] public bool TaskbarHiddenByUs { get; set; }
        /// <summary>Ao abrir (e a cada 6 h) procura versão nova no GitHub e instala sozinho (só na cópia instalada pelo MSI).</summary>
        [JsonPropertyName("atualizarAutomaticamente")] public bool AutoUpdate { get; set; } = true;

        static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>Pasta de dados alternativa (modo --captura).</summary>
        public static string? FolderOverride { get; set; }

        /// <summary>Desenvolvimento: DOCKWIN_PASTA aponta outra pasta de dados (e não liga o "iniciar com o Windows").</summary>
        public static string? DevFolder
        {
            get
            {
                string? v = Environment.GetEnvironmentVariable("DOCKWIN_PASTA");
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }
        }

        public static string Folder
        {
            get
            {
                string dir = FolderOverride ?? DevFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DockWin");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        static string FilePath => Path.Combine(Folder, "config.json");

        public static Settings Load(out bool firstRun)
        {
            firstRun = !File.Exists(FilePath);
            if (firstRun) return CreateDefault();
            try
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? CreateDefault();
                s.Normalize();
                return s;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                return CreateDefault();
            }
        }

        public void Normalize()
        {
            Pinned ??= new();
            Pinned.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Target));
            foreach (var p in Pinned)
            {
                p.Name ??= "";
                p.Args ??= "";
                p.ExePath ??= "";
                p.AppId ??= "";
                p.FromTaskbar ??= "";
            }
            if (LegacyDownloads == true) AddDownloads();
            LegacyDownloads = null;
            if (LegacyShowStatus == false) ClockWhere = ControlsWhere = TrayWhere = IslandWhere.Hidden;
            if (LegacyShowTray == false) TrayWhere = IslandWhere.Hidden;
            LegacyShowStatus = LegacyShowTray = null;
            if (!Enum.IsDefined(ClockWhere)) ClockWhere = IslandWhere.Primary;
            if (!Enum.IsDefined(ControlsWhere)) ControlsWhere = IslandWhere.Primary;
            if (!Enum.IsDefined(TrayWhere)) TrayWhere = IslandWhere.Primary;
            if (!Enum.IsDefined(TaskMgrWhere)) TaskMgrWhere = IslandWhere.Primary;
            if (LegacyShowStart != null || LegacyStartAll != null)
                StartWhere = LegacyShowStart == false ? IslandWhere.Hidden : LegacyStartAll == true ? IslandWhere.All : IslandWhere.Primary;
            LegacyShowStart = LegacyStartAll = null;
            if (!Enum.IsDefined(StartWhere)) StartWhere = IslandWhere.Primary;
            IconSize = Math.Clamp(double.IsFinite(IconSize) ? IconSize : 54, MinSize, MaxSize);
            MagnifiedSize = Math.Clamp(double.IsFinite(MagnifiedSize) ? MagnifiedSize : 92, IconSize, MaxMagnified);
        }

        /// <summary>Separador + pasta Downloads no fim dos fixados (se ainda não estiver lá).</summary>
        void AddDownloads()
        {
            try
            {
                string folder = Shell.DownloadsFolder;
                if (folder.Length == 0 || Pinned.Exists(p => string.Equals(p.Target, folder, StringComparison.OrdinalIgnoreCase))) return;
                Pinned.Add(PinnedApp.NewSeparator());
                Pinned.Add(new PinnedApp { Name = "Downloads", Target = folder });
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        public void Save()
        {
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Primeira execução: Explorador, navegadores instalados, Terminal e Configurações.</summary>
        public static Settings CreateDefault()
        {
            var s = new Settings();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            void AddExe(string name, params string[] candidates)
            {
                foreach (var c in candidates)
                {
                    if (string.IsNullOrEmpty(c) || !File.Exists(c)) continue;
                    s.Pinned.Add(new PinnedApp { Name = name, Target = c, ExePath = c });
                    return;
                }
            }

            AddExe("Explorador de Arquivos", Path.Combine(win, "explorer.exe"));
            AddExe("Microsoft Edge", Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
            AddExe("Google Chrome", Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
            AddExe("Firefox", Path.Combine(pf, @"Mozilla Firefox\firefox.exe"), Path.Combine(pf86, @"Mozilla Firefox\firefox.exe"));
            if (File.Exists(Path.Combine(local, @"Microsoft\WindowsApps\wt.exe")))
            {
                const string terminal = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";
                s.Pinned.Add(new PinnedApp { Name = "Terminal", Target = Shell.AppsFolder + terminal, AppId = terminal });
            }
            const string settings = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
            s.Pinned.Add(new PinnedApp { Name = "Configurações", Target = Shell.AppsFolder + settings, AppId = settings });
            s.AddDownloads(); // exemplo de pasta fixada; arrastando para fora, sai
            return s;
        }
    }

    internal static class Log
    {
        static readonly object Gate = new();

        public static void Info(string message) => Write("INFO", message);
        public static void Error(Exception ex) => Write("ERRO", ex.ToString());

        static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(Settings.Folder, "log.txt");
                    if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                    File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch { /* sem log, sem drama */ }
        }
    }
}
