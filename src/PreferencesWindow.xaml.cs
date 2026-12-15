using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DockWin
{
    /// <summary>Preferências do Dock. Cada mudança vale na hora (App.ChangeSetting).</summary>
    public partial class PreferencesWindow : Window
    {
        readonly App _app;
        readonly Settings _settings;
        bool _loading;
        readonly DispatcherTimer _sliderApply = new() { Interval = TimeSpan.FromMilliseconds(70) };

        internal PreferencesWindow(App app, Settings settings)
        {
            _app = app;
            _settings = settings;
            InitializeComponent();
            VersionText.Text = "DockWin v" + Updater.CurrentText;
            _sliderApply.Tick += (_, _) =>
            {
                _sliderApply.Stop();
                double size = Math.Round(SizeSlider.Value), mag = Math.Round(MagSlider.Value);
                _app.ChangeSetting(s =>
                {
                    s.IconSize = size;
                    s.MagnifiedSize = Math.Max(size, mag);
                });
            };
            Refresh();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };
        }

        /// <summary>Relê a configuração (ela pode mudar pelo menu do Dock ou da bandeja).</summary>
        internal void Refresh()
        {
            _loading = true;
            try
            {
                SizeSlider.Value = _settings.IconSize;
                MagSlider.Value = _settings.MagnifiedSize;
                MagnifySwitch.IsChecked = _settings.Magnify;
                MagSlider.IsEnabled = _settings.Magnify;
                BounceSwitch.IsChecked = _settings.BounceOnLaunch;
                RunningSwitch.IsChecked = _settings.ShowRunning;
                WinPinsSwitch.IsChecked = _settings.FollowWindowsPins;
                PreviewSwitch.IsChecked = _settings.WindowPreview;
                StatusSwitch.IsChecked = _settings.ShowStatus;
                TraySwitch.IsChecked = _settings.ShowTray;
                // com a barra do Windows à mostra, os ícones ficam na bandeja dela
                bool trayPossible = _settings.ShowStatus && _settings.HideTaskbar;
                TrayRow.IsEnabled = trayPossible;
                TrayRow.Opacity = trayPossible ? 1 : 0.45;
                TrayDesc.Text = !_settings.ShowStatus
                    ? "Precisa do “Relógio e controles” ligado."
                    : !_settings.HideTaskbar
                        ? "Só com “Esconder a barra de tarefas do Windows” ligado (senão os ícones ficam na bandeja dela)."
                        : "Os ícones do lado do relógio do Windows vão para a ilha. Os que você não escolher ficam no “^”.";
                ScreensSwitch.IsChecked = _settings.AllScreens;
                PerScreenSwitch.IsChecked = _settings.PerScreenApps;
                PerScreenRow.IsEnabled = _settings.AllScreens; // só faz sentido com um Dock em cada tela
                PerScreenRow.Opacity = _settings.AllScreens ? 1 : 0.45;
                StartSwitch.IsChecked = _settings.ShowStart;
                StartAllSwitch.IsChecked = _settings.StartOnAllScreens;
                WinKeySwitch.IsChecked = _settings.WinKeyOpensLauncher;
                bool startAll = _settings.ShowStart && _settings.AllScreens; // só com o Iniciar ligado e um Dock em cada tela
                StartAllRow.IsEnabled = startAll;
                StartAllRow.Opacity = startAll ? 1 : 0.45;
                TrashSwitch.IsChecked = _settings.ShowTrash;
                AutoHideSwitch.IsChecked = _settings.AutoHide;
                OnlyMaxSwitch.IsChecked = _settings.AutoHideOnlyMaximized;
                OnlyMaxRow.IsEnabled = _settings.AutoHide; // só vale com o "ocultar automaticamente"
                OnlyMaxRow.Opacity = _settings.AutoHide ? 1 : 0.45;
                TaskbarSwitch.IsChecked = _settings.HideTaskbar;
                StartupSwitch.IsChecked = AutoStart.IsEnabled();
                UpdateSwitch.IsChecked = _settings.AutoUpdate;
                UpdateValues();
            }
            finally { _loading = false; }
        }

        void UpdateValues()
        {
            SizeValue.Text = Math.Round(SizeSlider.Value) + " px";
            MagValue.Text = Math.Round(Math.Max(SizeSlider.Value, MagSlider.Value)) + " px";
        }

        void SizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => SliderChanged();

        void MagSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => SliderChanged();

        void SliderChanged()
        {
            if (SizeValue == null || MagValue == null) return; // ainda montando a janela
            UpdateValues();
            if (_loading) return;
            _sliderApply.Stop();
            _sliderApply.Start();
        }

        void Option_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool v(CheckBox c) => c.IsChecked == true;
            _app.ChangeSetting(s =>
            {
                s.Magnify = v(MagnifySwitch);
                s.BounceOnLaunch = v(BounceSwitch);
                s.ShowRunning = v(RunningSwitch);
                s.FollowWindowsPins = v(WinPinsSwitch);
                s.WindowPreview = v(PreviewSwitch);
                s.ShowStatus = v(StatusSwitch);
                s.ShowTray = v(TraySwitch);
                s.AllScreens = v(ScreensSwitch);
                s.PerScreenApps = v(PerScreenSwitch);
                s.ShowStart = v(StartSwitch);
                s.StartOnAllScreens = v(StartAllSwitch);
                s.WinKeyOpensLauncher = v(WinKeySwitch);
                s.ShowTrash = v(TrashSwitch);
                s.AutoHide = v(AutoHideSwitch);
                s.AutoHideOnlyMaximized = v(OnlyMaxSwitch);
                s.HideTaskbar = v(TaskbarSwitch);
                s.AutoUpdate = v(UpdateSwitch);
            });
            MagSlider.IsEnabled = _settings.Magnify;
        }

        void Startup_Click(object sender, RoutedEventArgs e) => AutoStart.Set(StartupSwitch.IsChecked == true);

        void CheckUpdates_Click(object sender, RoutedEventArgs e) => _app.CheckForUpdates();

        void Quit_Click(object sender, RoutedEventArgs e) => _app.Quit();

        void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        void Close_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>Modo --captura.</summary>
        internal void SaveImage(string file)
        {
            UpdateLayout();
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerInchX;
            double scale = dpi / 96.0;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale), dpi, dpi, PixelFormats.Pbgra32);
            bmp.Render(this);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = System.IO.File.Create(file);
            enc.Save(fs);
        }
    }
}
