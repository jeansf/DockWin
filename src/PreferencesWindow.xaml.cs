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
                SetWhere(_settings.ClockWhere, ClockOff, ClockPrimary, ClockAll);
                SetWhere(_settings.ControlsWhere, ControlsOff, ControlsPrimary, ControlsAll);
                SetWhere(_settings.TaskMgrWhere, TaskMgrOff, TaskMgrPrimary, TaskMgrAll);
                SetWhere(_settings.TrayWhere, TrayOff, TrayPrimary, TrayAll);
                SetWhere(_settings.StartWhere, StartOff, StartPrimary, StartAll);
                // "todas as telas" só existe com um Dock em cada tela
                foreach (var all in new[] { ClockAll, ControlsAll, TaskMgrAll, TrayAll, StartAll })
                {
                    all.IsEnabled = _settings.AllScreens;
                    all.Opacity = _settings.AllScreens ? 1 : 0.45;
                }
                // com a barra do Windows à mostra, os ícones ficam na bandeja dela
                TrayRow.IsEnabled = _settings.HideTaskbar;
                TrayRow.Opacity = _settings.HideTaskbar ? 1 : 0.45;
                TrayDesc.Text = !_settings.HideTaskbar
                    ? "Só com “Esconder a barra de tarefas do Windows” ligado (senão os ícones ficam na bandeja dela)."
                    : "Os ícones do lado do relógio do Windows vão para a ilha. Os que você não escolher ficam no “^”.";
                ScreensSwitch.IsChecked = _settings.AllScreens;
                PerScreenSwitch.IsChecked = _settings.PerScreenApps;
                PerScreenRow.IsEnabled = _settings.AllScreens; // só faz sentido com um Dock em cada tela
                PerScreenRow.Opacity = _settings.AllScreens ? 1 : 0.45;
                WinKeySwitch.IsChecked = _settings.WinKeyOpensLauncher;
                RecentSwitch.IsChecked = _settings.ShowRecentApps;
                MediaSwitch.IsChecked = _settings.ShowMediaPlayer;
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

        /// <summary>Partes da ilha: Oculto / Tela principal / Todas as telas.</summary>
        static void SetWhere(IslandWhere w, RadioButton off, RadioButton primary, RadioButton all)
        {
            off.IsChecked = w == IslandWhere.Hidden;
            primary.IsChecked = w == IslandWhere.Primary;
            all.IsChecked = w == IslandWhere.All;
        }

        static IslandWhere Where(RadioButton off, RadioButton primary, RadioButton all) =>
            all.IsChecked == true ? IslandWhere.All : primary.IsChecked == true ? IslandWhere.Primary : IslandWhere.Hidden;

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
                s.ClockWhere = Where(ClockOff, ClockPrimary, ClockAll);
                s.ControlsWhere = Where(ControlsOff, ControlsPrimary, ControlsAll);
                s.TaskMgrWhere = Where(TaskMgrOff, TaskMgrPrimary, TaskMgrAll);
                s.TrayWhere = Where(TrayOff, TrayPrimary, TrayAll);
                s.AllScreens = v(ScreensSwitch);
                s.PerScreenApps = v(PerScreenSwitch);
                s.StartWhere = Where(StartOff, StartPrimary, StartAll);
                s.WinKeyOpensLauncher = v(WinKeySwitch);
                s.ShowRecentApps = v(RecentSwitch);
                s.ShowMediaPlayer = v(MediaSwitch);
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
        internal void SaveImage(string file, double scroll = 0)
        {
            Scroll.ScrollToVerticalOffset(scroll);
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
