using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DockWin
{
    /// <summary>Aviso discreto no canto da tela, perto da bandeja. Não rouba o foco.</summary>
    public partial class ToastWindow : Window
    {
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2.8) };
        int _gen;

        /// <summary>Clique no aviso (abre as preferências).</summary>
        public event Action? Clicked;

        public ToastWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle, noActivate: true);
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                HideAnimated();
            };
            MouseEnter += (_, _) => _timer.Stop();
            MouseLeave += (_, _) =>
            {
                if (IsVisible) _timer.Start();
            };
        }

        public void ShowMessage(string glyph, string title, string subtitle)
        {
            _gen++;
            Glyph.Text = glyph;
            TitleText.Text = title;
            SubText.Text = subtitle;

            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Show();
            UpdateLayout();
            var wa = SystemParameters.WorkArea;
            bool top = wa.Top > 0;
            Left = wa.Right - ActualWidth;
            Top = top ? wa.Top : wa.Bottom - ActualHeight;

            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            Slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(top ? -16 : 16, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            _timer.Stop();
            _timer.Start();
        }

        void HideAnimated()
        {
            int gen = _gen;
            var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            anim.Completed += (_, _) =>
            {
                if (gen == _gen) Hide();
            };
            BeginAnimation(OpacityProperty, anim);
        }

        void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _timer.Stop();
            _gen++;
            Hide();
            Clicked?.Invoke();
        }
    }
}
