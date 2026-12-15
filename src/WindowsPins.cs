using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DockWin
{
    /// <summary>
    /// Apps fixados na barra de tarefas do Windows ("Fixar na barra de tarefas"), para aparecerem no Dock.
    /// A lista (na ordem da barra) fica em HKCU\...\Explorer\Taskband, valor "Favorites": entradas
    /// [byte 0][int32 tamanho][PIDL], terminadas por 0xFF. O PIDL vira o caminho do atalho em
    /// "User Pinned\TaskBar" (apps comuns) ou o ID do app (apps da Loja).
    /// </summary>
    internal static class WindowsPins
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
        const string ExplorerAppId = "Microsoft.Windows.Explorer";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);
        const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

        /// <summary>Os bytes da lista (para ver se mudou sem decodificar).</summary>
        public static byte[] RawList()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue("Favorites") as byte[] ?? Array.Empty<byte>();
            }
            catch { return Array.Empty<byte>(); }
        }

        /// <summary>Cada fixado da barra do Windows: identidade (caminho do atalho ou ID do app) e o item para o Dock.</summary>
        public static List<(string Id, PinnedApp Pin)> Read(byte[] raw)
        {
            var list = new List<(string, PinnedApp)>();
            int i = 0;
            while (i + 5 <= raw.Length && raw[i] == 0)
            {
                int size = BitConverter.ToInt32(raw, i + 1);
                if (size <= 0 || i + 5 + size > raw.Length) break;
                string? name = null;
                IntPtr pidl = Marshal.AllocCoTaskMem(size + 2);
                try
                {
                    Marshal.Copy(raw, i + 5, pidl, size);
                    Marshal.WriteInt16(pidl, size, 0);
                    if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr n) == 0)
                    {
                        name = Marshal.PtrToStringUni(n);
                        Marshal.FreeCoTaskMem(n);
                    }
                }
                catch (Exception ex) { Log.Info("Fixados do Windows: " + ex.Message); }
                finally { Marshal.FreeCoTaskMem(pidl); }
                i += 5 + size;

                if (string.IsNullOrWhiteSpace(name)) continue;
                var pin = ToPin(name);
                if (pin != null) list.Add((name.ToLowerInvariant(), pin));
            }
            return list;
        }

        static PinnedApp? ToPin(string name)
        {
            if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(name)) return null;
                var (target, args, appId) = Shell.ReadShortcut(name);
                // o atalho do Explorador não aponta para um exe: vira o explorer.exe (igual ao fixado padrão do Dock)
                if (string.Equals(appId, ExplorerAppId, StringComparison.OrdinalIgnoreCase) || target.Length == 0 &&
                    Path.GetFileNameWithoutExtension(name).Equals("File Explorer", StringComparison.OrdinalIgnoreCase))
                {
                    string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    return new PinnedApp { Target = explorer, ExePath = explorer };
                }
                return new PinnedApp
                {
                    Target = name,
                    ExePath = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : "",
                    AppId = appId,
                };
            }
            // app da Loja: "Familia_xxx!App"
            if (name.Contains('!') && !name.Contains('\\'))
                return new PinnedApp { Target = Shell.AppsFolder + name, AppId = name };
            return null;
        }

        /// <summary>O fixado do Windows já está no Dock (mesmo ID de app, mesmo exe ou mesmo alvo)?</summary>
        public static PinnedApp? Find(List<PinnedApp> pins, PinnedApp w) => pins.FirstOrDefault(p =>
            w.AppId.Length > 0 && string.Equals(p.AppId, w.AppId, StringComparison.OrdinalIgnoreCase)
            || w.ExePath.Length > 0 && string.Equals(p.ExePath, w.ExePath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Target, w.Target, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Leva para o Dock o que foi fixado na barra do Windows desde a última vez, e tira do Dock o que o Windows
        /// desafixou (só os que vieram de lá). O que o usuário tirou do Dock não volta enquanto continuar fixado no
        /// Windows (já estava em <see cref="Settings.WindowsPinsSeen"/>). Devolve true se mudou o Dock.
        /// </summary>
        public static bool Sync(Settings s, List<(string Id, PinnedApp Pin)> current)
        {
            var seen = new HashSet<string>(s.WindowsPinsSeen ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var now = new HashSet<string>(current.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            bool changed = false;

            // desafixados no Windows: saem do Dock (só os que vieram de lá)
            foreach (var gone in seen.Where(id => !now.Contains(id)).ToList())
                changed |= s.Pinned.RemoveAll(p => string.Equals(p.FromTaskbar, gone, StringComparison.OrdinalIgnoreCase)) > 0;

            // fixados novos no Windows: entram depois do último app fixado, na ordem da barra
            int at = s.Pinned.FindLastIndex(p => p.IsApp) + 1;
            foreach (var (id, pin) in current)
            {
                if (seen.Contains(id)) continue;
                if (Find(s.Pinned, pin) != null) continue;
                pin.FromTaskbar = id;
                s.Pinned.Insert(Math.Min(at, s.Pinned.Count), pin);
                at++;
                changed = true;
                Log.Info("Fixado do Windows no Dock: " + id);
            }

            var newSeen = current.Select(c => c.Id).ToList();
            if (s.WindowsPinsSeen == null || !newSeen.SequenceEqual(s.WindowsPinsSeen, StringComparer.OrdinalIgnoreCase))
            {
                s.WindowsPinsSeen = newSeen;
                s.Save();
            }
            return changed;
        }
    }
}
