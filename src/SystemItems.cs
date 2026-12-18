using System;
using System.Collections.Generic;
using System.Linq;

namespace DockWin
{
    /// <summary>
    /// Uma página das Configurações ou ferramenta do Painel de Controle que a pesquisa do Iniciar do Windows acha
    /// ("Adicionar ou remover programas", "Som", "Variáveis de ambiente"…). Não estão em <c>shell:AppsFolder</c>.
    /// </summary>
    internal sealed class SystemItem
    {
        public SystemItem(string name, string kind, string target, string args, string keywords)
        {
            Name = name;
            Kind = kind;
            Target = target;
            Args = args;
            Search = AppCatalog.Normalize(name);
            var words = new List<string>();
            foreach (var k in keywords.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string n = AppCatalog.Normalize(k.Trim());
                if (n.Length > 0) words.Add(n);
            }
            Keywords = words.ToArray();
        }

        public string Name { get; }
        /// <summary>"Configurações" ou "Painel de Controle"/"Ferramenta do Windows" (linha de baixo do resultado).</summary>
        public string Kind { get; }
        /// <summary><c>ms-settings:…</c>, outra URI ou programa (aberto pelo shell, como em <see cref="LauncherWindow.Open"/>).</summary>
        public string Target { get; }
        public string Args { get; }
        public string Search { get; }
        /// <summary>Outros nomes (português e inglês), normalizados.</summary>
        public string[] Keywords { get; }
        public bool IsSettings => Target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A lista fixa de <see cref="SystemItem"/> e a pesquisa nela.</summary>
    internal static class SystemItems
    {
        const string Cfg = "Configurações";
        const string Ctl = "Painel de Controle";
        const string Tool = "Ferramenta do Windows";

        static SystemItem S(string name, string page, string keywords) => new(name, Cfg, "ms-settings:" + page, "", keywords);

        public static readonly IReadOnlyList<SystemItem> All = new[]
        {
            // ----- apps
            S("Adicionar ou remover programas", "appsfeatures", "desinstalar, remover programa, aplicativos instalados, apps instalados, programas e recursos, add or remove programs, uninstall, installed apps, appwiz"),
            new SystemItem("Programas e Recursos", Ctl, "control.exe", "appwiz.cpl", "desinstalar, adicionar ou remover programas, programs and features, uninstall, appwiz"),
            S("Aplicativos padrão", "defaultapps", "abrir com, navegador padrão, programas padrão, default apps, default browser"),
            S("Aplicativos de inicialização", "startupapps", "inicializar com o windows, iniciar com o windows, startup apps, autostart"),
            S("Recursos opcionais", "optionalfeatures", "optional features"),
            new SystemItem("Ativar ou desativar recursos do Windows", Ctl, "optionalfeatures.exe", "", "recursos do windows, windows features, hyper-v, wsl"),
            // ----- sistema
            S("Tela", "display", "monitor, resolução, escala, vídeo, hdr, display, resolution, screen"),
            S("Luz noturna", "nightlight", "night light, luz azul"),
            S("Som", "sound", "áudio, alto-falantes, microfone, saída, entrada, volume, sound, audio, speakers"),
            new SystemItem("Painel de som", Ctl, "control.exe", "mmsys.cpl", "dispositivos de reprodução, gravação, sound control panel, mmsys"),
            S("Mixer de volume", "apps-volume", "volume dos apps, volume mixer"),
            S("Notificações", "notifications", "não incomodar, notifications, do not disturb"),
            S("Energia e bateria", "powersleep", "suspender, desligar a tela, bateria, energia, power, sleep, battery"),
            new SystemItem("Opções de energia", Ctl, "control.exe", "powercfg.cpl", "plano de energia, power options, powercfg"),
            S("Armazenamento", "storagesense", "disco, espaço, limpeza, sensor de armazenamento, storage, disk space"),
            S("Área de transferência", "clipboard", "copiar, colar, clipboard history"),
            S("Multitarefa", "multitasking", "ajustar janelas, snap, alt tab, multitasking"),
            S("Área de trabalho remota", "remotedesktop", "remote desktop, rdp"),
            S("Sobre", "about", "informações do sistema, nome do computador, renomear pc, versão do windows, especificações, about, pc name"),
            S("Recuperação", "recovery", "restaurar, redefinir o pc, formatar, recovery, reset this pc"),
            S("Solução de problemas", "troubleshoot", "solucionar problemas, troubleshoot"),
            S("Ativação", "activation", "chave do produto, licença, activation, product key"),
            // ----- dispositivos
            S("Bluetooth e dispositivos", "bluetooth", "bluetooth, parear, fone, adicionar dispositivo, devices, pair"),
            S("Impressoras e scanners", "printers", "impressora, scanner, printers"),
            S("Mouse", "mousetouchpad", "ponteiro, cursor, rolagem, mouse"),
            S("Touchpad", "devices-touchpad", "trackpad, touchpad"),
            S("Digitação", "typing", "teclado, corretor, autocorreção, typing, keyboard"),
            S("Reprodução automática", "autoplay", "autoplay, pendrive"),
            new SystemItem("Gerenciador de Dispositivos", Tool, "devmgmt.msc", "", "drivers, hardware, device manager, devmgmt"),
            // ----- rede
            S("Rede e Internet", "network-status", "rede, internet, network, ethernet, ip"),
            S("Wi-Fi", "network-wifi", "wifi, wireless, rede sem fio"),
            S("VPN", "network-vpn", "vpn"),
            S("Proxy", "network-proxy", "proxy"),
            S("Modo avião", "network-airplanemode", "airplane mode, modo de voo"),
            S("Hotspot móvel", "network-mobilehotspot", "roteador, compartilhar internet, mobile hotspot, tethering"),
            new SystemItem("Conexões de rede", Ctl, "control.exe", "ncpa.cpl", "adaptadores de rede, placa de rede, network connections, adapters, ncpa"),
            new SystemItem("Firewall do Windows Defender", Ctl, "control.exe", "firewall.cpl", "firewall"),
            // ----- personalização
            S("Personalização", "personalization", "personalize, personalization"),
            S("Plano de fundo", "personalization-background", "papel de parede, wallpaper, background"),
            S("Cores", "colors", "tema escuro, modo escuro, cor de destaque, dark mode, accent color, colors"),
            S("Temas", "themes", "tema, themes"),
            S("Tela de bloqueio", "lockscreen", "lock screen"),
            S("Iniciar", "personalization-start", "menu iniciar, start menu"),
            S("Barra de tarefas", "taskbar", "taskbar, bandeja, ícones da bandeja"),
            S("Fontes", "fonts", "fonte, tipos de letra, fonts"),
            // ----- contas
            S("Suas informações", "yourinfo", "conta, foto da conta, account, your info"),
            S("Opções de entrada", "signinoptions", "senha, pin, windows hello, biometria, sign-in options, password"),
            S("Família e outros usuários", "otherusers", "adicionar usuário, outros usuários, other users, family"),
            S("Email e contas", "emailandaccounts", "email accounts"),
            // ----- hora e idioma
            S("Data e hora", "dateandtime", "relógio, fuso horário, horário, date and time, time zone, clock"),
            S("Idioma e região", "regionlanguage", "idioma, teclado, layout do teclado, região, formato, language, region, keyboard layout"),
            S("Fala", "speech", "voz, reconhecimento de fala, speech"),
            // ----- jogos, acessibilidade, privacidade
            S("Modo de jogo", "gaming-gamemode", "game mode, jogos"),
            S("Xbox Game Bar", "gaming-gamebar", "game bar, gravação de jogos"),
            S("Acessibilidade", "easeofaccess", "acessibilidade, accessibility, ease of access"),
            S("Privacidade e segurança", "privacy", "privacy, permissões"),
            S("Microfone (permissões)", "privacy-microphone", "quem está usando o microfone, acesso ao microfone, microphone privacy"),
            S("Câmera (permissões)", "privacy-webcam", "webcam, acesso à câmera, camera privacy"),
            S("Localização", "privacy-location", "gps, location"),
            new SystemItem("Segurança do Windows", Tool, "windowsdefender:", "", "antivírus, defender, vírus, windows security"),
            S("Windows Update", "windowsupdate", "atualizações, atualizar o windows, update"),
            // ----- ferramentas clássicas
            new SystemItem("Painel de Controle", Ctl, "control.exe", "", "control panel"),
            new SystemItem("Variáveis de ambiente", Ctl, "rundll32.exe", "sysdm.cpl,EditEnvironmentVariables", "path, environment variables, env"),
            new SystemItem("Configurações avançadas do sistema", Ctl, "SystemPropertiesAdvanced.exe", "", "propriedades do sistema, memória virtual, desempenho, advanced system settings, sysdm"),
            new SystemItem("Gerenciador de Credenciais", Ctl, "control.exe", "/name Microsoft.CredentialManager", "senhas salvas, credenciais, credential manager"),
            new SystemItem("Contas de usuário", Ctl, "control.exe", "/name Microsoft.UserAccounts", "user accounts, uac"),
            new SystemItem("Gerenciamento de Disco", Tool, "diskmgmt.msc", "", "partição, formatar disco, disk management, diskmgmt"),
            new SystemItem("Serviços", Tool, "services.msc", "", "services"),
            new SystemItem("Agendador de Tarefas", Tool, "taskschd.msc", "", "task scheduler, taskschd"),
            new SystemItem("Visualizador de Eventos", Tool, "eventvwr.msc", "", "event viewer, eventvwr, logs"),
            new SystemItem("Gerenciamento do Computador", Tool, "compmgmt.msc", "", "computer management, compmgmt"),
        };

        /// <summary>
        /// Pesquisa pelo nome e pelas palavras-chave (mesma nota de <see cref="AppCatalog.Rank"/>). Deixa de fora o que
        /// já aparece como app com o mesmo nome (o Painel de Controle e as ferramentas estão em "Todos os apps").
        /// </summary>
        public static List<SystemItem> Find(string query, IEnumerable<AppEntry> apps, int max = 8)
        {
            string q = AppCatalog.Normalize(query.Trim());
            if (q.Length < 2) return new List<SystemItem>();
            var appNames = new HashSet<string>(apps.Select(a => a.Search));
            return All.Where(s => !appNames.Contains(s.Search))
                .Select(s => (s, r: AppCatalog.Rank(s.Search, s.Keywords, q))).Where(x => x.r >= 0)
                .OrderBy(x => x.r).ThenBy(x => x.s.Name.Length)
                .Take(max).Select(x => x.s).ToList();
        }
    }
}
