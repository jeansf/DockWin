using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DockWin.Interop;
using Windows.Devices.Radios;
using Windows.Media.Control;
using Windows.Networking.Connectivity;
using Windows.Storage.Streams;
using WinForms = System.Windows.Forms;

// Controles do sistema usados pela barra de status e pela central de controle.
namespace DockWin
{
    // ====================================================================== volume

    internal sealed class AudioOutput
    {
        public string Id = "";
        public string Name = "";
        public string Detail = "";
    }

    /// <summary>
    /// Volume e mudo do dispositivo de saída padrão (Core Audio, mesmo código do AudioWin). Segue o padrão quando ele
    /// muda e avisa (<see cref="Changed"/>, na thread da interface) quando o volume muda por fora (teclas, mixer).
    /// </summary>
    internal sealed class VolumeControl : IDisposable
    {
        readonly Dispatcher _dispatcher;
        readonly IMMDeviceEnumerator _enumerator;
        readonly NotificationClient _client;
        readonly VolumeCallback _callback;
        IAudioEndpointVolume? _volume;
        static Guid _context = Guid.NewGuid();
        bool _disposed;

        public event Action? Changed;
        public string DeviceId { get; private set; } = "";
        public string DeviceName { get; private set; } = "";
        public bool Available => _volume != null;

        public VolumeControl(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            _callback = new VolumeCallback(this);
            _client = new NotificationClient(this);
            _enumerator.RegisterEndpointNotificationCallback(_client);
            OpenDefault();
        }

        void OpenDefault()
        {
            CloseVolume();
            DeviceId = DeviceName = "";
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device) != 0 || device == null) return;
            try
            {
                if (device.GetId(out var id) == 0) DeviceId = id ?? "";
                DeviceName = Describe(device)?.Name ?? "";
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out var obj) == 0 && obj is IAudioEndpointVolume v)
                {
                    _volume = v;
                    v.RegisterControlChangeNotify(_callback);
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            finally { Marshal.ReleaseComObject(device); }
        }

        void CloseVolume()
        {
            if (_volume == null) return;
            try { _volume.UnregisterControlChangeNotify(_callback); } catch { /* ignore */ }
            try { Marshal.ReleaseComObject(_volume); } catch { /* ignore */ }
            _volume = null;
        }

        /// <summary>0..1</summary>
        public float Level
        {
            get => _volume != null && _volume.GetMasterVolumeLevelScalar(out float v) == 0 ? v : 0f;
            set => _volume?.SetMasterVolumeLevelScalar(Math.Clamp(value, 0f, 1f), ref _context);
        }

        public bool Muted
        {
            get => _volume != null && _volume.GetMute(out bool m) == 0 && m;
            set => _volume?.SetMute(value, ref _context);
        }

        /// <summary>Sobe/desce o volume (roda do mouse); subir tira o mudo.</summary>
        public void Nudge(float delta)
        {
            if (_volume == null) return;
            if (delta > 0 && Muted) Muted = false;
            Level = (float)Math.Round(Level + delta, 2);
        }

        public List<AudioOutput> Outputs()
        {
            var list = new List<AudioOutput>();
            if (_enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceState.Active, out var collection) != 0 || collection == null) return list;
            try
            {
                collection.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device == null) continue;
                    try
                    {
                        var d = Describe(device);
                        if (d != null) list.Add(d);
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(collection); }
            return list;
        }

        /// <summary>Troca a saída padrão (Console + Multimídia, como o AudioWin faz com "padrão").</summary>
        public void SetDefault(string id)
        {
            object? com = null;
            try
            {
                com = new PolicyConfigClient();
                var policy = (IPolicyConfig)com;
                policy.SetDefaultEndpoint(id, ERole.Console);
                policy.SetDefaultEndpoint(id, ERole.Multimedia);
            }
            catch (Exception ex) { Log.Error(ex); }
            finally { if (com != null) Marshal.ReleaseComObject(com); }
        }

        static AudioOutput? Describe(IMMDevice device)
        {
            if (device.GetId(out var id) != 0 || id == null) return null;
            var d = new AudioOutput { Id = id };
            if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) == 0 && store != null)
            {
                try
                {
                    string? desc = ReadString(store, PropKeys.DeviceDesc);
                    string? friendly = ReadString(store, PropKeys.FriendlyName);
                    d.Name = !string.IsNullOrWhiteSpace(desc) ? desc! : friendly ?? "";
                    d.Detail = ReadString(store, PropKeys.InterfaceFriendlyName) ?? "";
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            if (string.IsNullOrEmpty(d.Name)) d.Name = "Dispositivo de áudio";
            return d;
        }

        static string? ReadString(IPropertyStore store, PropertyKey key)
        {
            if (store.GetValue(ref key, out var pv) != 0) return null;
            try
            {
                const ushort VT_LPWSTR = 31;
                return pv.vt == VT_LPWSTR && pv.pointerValue != IntPtr.Zero ? Marshal.PtrToStringUni(pv.pointerValue) : null;
            }
            finally { Ole32.PropVariantClear(ref pv); }
        }

        void Post(Action action)
        {
            if (_disposed) return;
            _dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                try { action(); } catch (Exception ex) { Log.Error(ex); }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CloseVolume();
            try { _enumerator.UnregisterEndpointNotificationCallback(_client); } catch { /* ignore */ }
            try { Marshal.ReleaseComObject(_enumerator); } catch { /* ignore */ }
        }

        // chamados pelo Windows em outra thread: só repassam para a thread da interface
        sealed class VolumeCallback : IAudioEndpointVolumeCallback
        {
            readonly VolumeControl _owner;
            public VolumeCallback(VolumeControl owner) { _owner = owner; }
            public int OnNotify(IntPtr notifyData)
            {
                _owner.Post(() => _owner.Changed?.Invoke());
                return 0;
            }
        }

        sealed class NotificationClient : IMMNotificationClient
        {
            readonly VolumeControl _owner;
            public NotificationClient(VolumeControl owner) { _owner = owner; }
            public void OnDeviceStateChanged(string deviceId, int newState) { }
            public void OnDeviceAdded(string deviceId) { }
            public void OnDeviceRemoved(string deviceId) { }
            public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
            public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
            {
                if (flow != EDataFlow.Render || role != ERole.Multimedia) return;
                _owner.Post(() =>
                {
                    _owner.OpenDefault();
                    _owner.Changed?.Invoke();
                });
            }
        }
    }

    // ====================================================================== brilho

    /// <summary>Um monitor que aceita ajuste de brilho pelo cabo (DDC/CI).</summary>
    internal sealed class BrightnessTarget
    {
        public IntPtr Handle;
        public string Label = "";
        public uint Min, Max, Current;
        public int Percent => Max > Min ? (int)Math.Round((Current - Min) * 100.0 / (Max - Min)) : 0;
        // escrita em andamento (DDC/CI é lento: só a última posição do controle vai para o monitor)
        public uint? Pending;
        public bool Busy;
    }

    /// <summary>
    /// Brilho de monitores externos por DDC/CI (dxva2: GetMonitorBrightness/SetMonitorBrightness). Cada leitura ou
    /// escrita leva dezenas de ms e trava o I2C do monitor: tudo roda fora da thread da interface, e a escrita junta
    /// os movimentos do controle. Monitor sem DDC/CI (ou com ele desligado no menu do monitor) simplesmente não aparece.
    /// </summary>
    internal static class Brightness
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint min, out uint current, out uint max);
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetMonitorBrightness(IntPtr hMonitor, uint value);
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

        static readonly object Lock = new();
        static readonly List<BrightnessTarget> Open = new();

        /// <summary>Lê de novo os monitores (lento: chame fora da thread da interface). Da esquerda para a direita.</summary>
        public static List<BrightnessTarget> Scan()
        {
            lock (Lock)
            {
                foreach (var t in Open) DestroyPhysicalMonitor(t.Handle);
                Open.Clear();
                var screens = WinForms.Screen.AllScreens.OrderBy(s => s.Bounds.Left).ToList();
                var found = new List<(BrightnessTarget T, int Index, bool Primary)>();
                for (int i = 0; i < screens.Count; i++)
                {
                    var b = screens[i].Bounds;
                    IntPtr hmon = Native.MonitorAt(b.Left + b.Width / 2, b.Top + b.Height / 2);
                    try
                    {
                        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) || n == 0) continue;
                        var arr = new PHYSICAL_MONITOR[n];
                        if (!GetPhysicalMonitorsFromHMONITOR(hmon, n, arr)) continue;
                        foreach (var pm in arr)
                        {
                            if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                            {
                                var t = new BrightnessTarget { Handle = pm.hPhysicalMonitor, Min = min, Max = max, Current = cur };
                                Open.Add(t);
                                found.Add((t, i + 1, screens[i].Primary));
                            }
                            else DestroyPhysicalMonitor(pm.hPhysicalMonitor);
                        }
                    }
                    catch (Exception ex) { Log.Info("Brilho (DDC/CI): " + ex.Message); }
                }
                // um só: sem rótulo. Vários: "Tela 1", "Tela 2 · principal"… (da esquerda para a direita)
                if (found.Count > 1)
                    foreach (var f in found) f.T.Label = "Tela " + f.Index + (f.Primary ? " · principal" : "");
                return found.Select(f => f.T).ToList();
            }
        }

        /// <summary>Muda o brilho (0..100). Volta na hora; a escrita vai em segundo plano.</summary>
        public static void Set(BrightnessTarget t, int percent)
        {
            uint value = t.Min + (uint)Math.Round((t.Max - t.Min) * Math.Clamp(percent, 0, 100) / 100.0);
            lock (t)
            {
                t.Pending = value;
                t.Current = value;
                if (t.Busy) return;
                t.Busy = true;
            }
            Task.Run(() =>
            {
                while (true)
                {
                    uint v;
                    lock (t)
                    {
                        if (t.Pending == null)
                        {
                            t.Busy = false;
                            return;
                        }
                        v = t.Pending.Value;
                        t.Pending = null;
                    }
                    lock (Lock)
                    {
                        if (Open.Contains(t) && !SetMonitorBrightness(t.Handle, v))
                            Log.Info("Brilho (DDC/CI): o monitor recusou o valor " + v);
                    }
                }
            });
        }
    }

    // ====================================================================== rede e rádios

    internal enum NetKind { None, Ethernet, Wifi }

    internal readonly record struct NetInfo(NetKind Kind, string Name, int Bars, bool Internet);

    internal static class Network
    {
        /// <summary>Conexão com a internet agora (pode levar alguns ms: chame fora da thread da interface).</summary>
        public static NetInfo Read()
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p == null) return new NetInfo(NetKind.None, "", 0, false);
                bool internet = p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
                if (p.IsWlanConnectionProfile)
                {
                    string ssid = p.WlanConnectionProfileDetails?.GetConnectedSsid() ?? p.ProfileName;
                    return new NetInfo(NetKind.Wifi, ssid, p.GetSignalBars() ?? 4, internet);
                }
                return new NetInfo(NetKind.Ethernet, p.ProfileName ?? "", 4, internet);
            }
            catch (Exception ex)
            {
                Log.Info("Rede: " + ex.Message);
                return new NetInfo(NetKind.None, "", 0, false);
            }
        }
    }

    /// <summary>Rádios de Wi-Fi e Bluetooth (ligar/desligar), se o PC tiver.</summary>
    internal static class Radios
    {
        public static async Task<(Radio? Wifi, Radio? Bluetooth)> GetAsync()
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed) Log.Info("Rádios: acesso " + access);
                var list = await Radio.GetRadiosAsync();
                return (list.FirstOrDefault(r => r.Kind == RadioKind.WiFi), list.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth));
            }
            catch (Exception ex)
            {
                Log.Info("Rádios: " + ex.Message);
                return (null, null);
            }
        }

        public static async Task<bool> SetAsync(Radio radio, bool on)
        {
            try
            {
                var r = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                if (r != RadioAccessStatus.Allowed) Log.Info($"Rádio {radio.Kind}: {r}");
                return r == RadioAccessStatus.Allowed;
            }
            catch (Exception ex)
            {
                Log.Info($"Rádio {radio.Kind}: {ex.Message}");
                return false;
            }
        }
    }

    // ====================================================================== música tocando

    /// <summary>
    /// O que está tocando agora (Spotify, navegador, players…) pela central de mídia do Windows
    /// (GlobalSystemMediaTransportControlsSessionManager). <see cref="Changed"/> chega na thread da interface.
    /// </summary>
    internal sealed class MediaControl
    {
        readonly Dispatcher _dispatcher;
        GlobalSystemMediaTransportControlsSessionManager? _manager;
        GlobalSystemMediaTransportControlsSession? _session;
        int _gen;

        public event Action? Changed;
        public bool HasSession { get; private set; }
        public string Title { get; private set; } = "";
        public string Artist { get; private set; } = "";
        public string Source { get; private set; } = "";
        public BitmapSource? Cover { get; private set; }
        public bool Playing { get; private set; }

        public MediaControl(Dispatcher dispatcher) { _dispatcher = dispatcher; }

        public async void Start()
        {
            try
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _manager.CurrentSessionChanged += (_, _) => Post(Attach);
                Attach();
            }
            catch (Exception ex) { Log.Info("Mídia: " + ex.Message); }
        }

        void Post(Action a) => _dispatcher.BeginInvoke(() =>
        {
            try { a(); } catch (Exception ex) { Log.Error(ex); }
        });

        void Attach()
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnProps;
                _session.PlaybackInfoChanged -= OnPlayback;
            }
            _session = _manager?.GetCurrentSession();
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
            }
            Refresh();
        }

        void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Post(Refresh);
        void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Post(Refresh);

        async void Refresh()
        {
            int gen = ++_gen;
            var s = _session;
            if (s == null)
            {
                HasSession = false;
                Cover = null;
                Changed?.Invoke();
                return;
            }
            try
            {
                var props = await s.TryGetMediaPropertiesAsync();
                var info = s.GetPlaybackInfo();
                BitmapSource? cover = props?.Thumbnail != null ? await LoadCover(props.Thumbnail) : null;
                if (gen != _gen) return; // chegou outra mudança enquanto lia
                Title = props?.Title ?? "";
                Artist = props?.Artist ?? "";
                Playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                Source = AppName(s.SourceAppUserModelId);
                Cover = cover;
                HasSession = Title.Length > 0;
            }
            catch (Exception ex)
            {
                Log.Info("Mídia: " + ex.Message);
                HasSession = false;
            }
            Changed?.Invoke();
        }

        static async Task<BitmapSource?> LoadCover(IRandomAccessStreamReference reference)
        {
            try
            {
                using var ras = await reference.OpenReadAsync();
                using var stream = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 112;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>"Spotify.exe" → "Spotify"; ID de app da Loja → nome do app.</summary>
        static string AppName(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return "";
            if (aumid.Contains('!'))
            {
                string name = Shell.GetDisplayName(@"shell:AppsFolder\" + aumid);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            string s = aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? aumid[..^4] : aumid;
            int bang = s.LastIndexOf('!');
            if (bang >= 0) s = s[(bang + 1)..];
            return s.Length > 0 ? char.ToUpper(s[0]) + s[1..] : s;
        }

        public async void PlayPause()
        {
            try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch (Exception ex) { Log.Info("Mídia: " + ex.Message); }
        }

        public async void Next()
        {
            try { if (_session != null) await _session.TrySkipNextAsync(); } catch (Exception ex) { Log.Info("Mídia: " + ex.Message); }
        }

        public async void Previous()
        {
            try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch (Exception ex) { Log.Info("Mídia: " + ex.Message); }
        }
    }

    // ====================================================================== NotchyWin

    /// <summary>
    /// Ligação com o NotchyWin (lado de lá: ExtensionLink.cs do NotchyWin). Rodando = o mutex dele existe.
    /// Estado em %AppData%\NotchyWin\estado.json; comandos por eventos nomeados. Versões antigas do Notchy não
    /// gravam o estado: aí o sino não aparece.
    /// </summary>
    internal static class NotchyLink
    {
        static string StatePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotchyWin", "estado.json");

        public static bool IsRunning()
        {
            try
            {
                if (!Mutex.TryOpenExisting("NotchyWin.SingleInstance", out var m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch { return false; }
        }

        /// <summary>null = Notchy fechado ou sem o canal.</summary>
        public static (int Unread, bool Paused)? ReadState()
        {
            try
            {
                if (!IsRunning() || !File.Exists(StatePath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                var root = doc.RootElement;
                int unread = root.TryGetProperty("naoLidas", out var n) ? n.GetInt32() : 0;
                bool paused = root.TryGetProperty("pausado", out var p) && p.GetBoolean();
                return (unread, paused);
            }
            catch { return null; } // o Notchy pode estar gravando agora: lê na próxima
        }

        static bool Signal(string name)
        {
            try
            {
                if (!EventWaitHandle.TryOpenExisting(name, out var h)) return false;
                using (h) h.Set();
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("NotchyWin: " + ex.Message);
                return false;
            }
        }

        public static void ShowUnread() => Signal("NotchyWin.MostrarNaoLidas");
        public static void OpenHistory() => Signal("NotchyWin.AbrirHistorico");
        public static void TogglePause() => Signal("NotchyWin.AlternarPausa");
    }
}
