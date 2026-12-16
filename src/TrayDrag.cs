using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MsTray = ManagedShell.WindowsTray;

namespace DockWin
{
    /// <summary>
    /// Arrastar os ícones da bandeja, como na barra do Windows: na ilha muda a ordem; da ilha para a janelinha do
    /// "^" (ou em cima do "^") esconde; da janelinha para a ilha deixa à mostra; dentro da janelinha muda a ordem
    /// dos ocultos. Parar em cima do "^" arrastando abre a janelinha.
    /// </summary>
    /// <remarks>
    /// O ícone pego fica com o mouse capturado (mesmo saindo da janela dele); onde ele está é calculado pela
    /// posição do cursor na tela contra os painéis registrados (<see cref="Target"/>), porque ilha e janelinha são
    /// janelas diferentes (e pode haver uma ilha em cada tela).
    /// </remarks>
    internal static class TrayDrag
    {
        /// <summary>Um lugar onde dá para soltar: a fila de ícones de uma ilha ou a da janelinha do "^".</summary>
        internal sealed class Target
        {
            public Panel Panel = null!;
            /// <summary>true = ícones à mostra (ilha); false = ocultos (janelinha).</summary>
            public bool Pinned;
            /// <summary>Refaz a fila com a ordem gravada (no fim de todo arrasto, soltando ou não).</summary>
            public Action Rebuild = () => { };
            /// <summary>O "^" da ilha: soltar em cima esconde; parar em cima abre a janelinha (<see cref="OpenOverflow"/>).</summary>
            public FrameworkElement? Chevron;
            public Action? OpenOverflow;
            /// <summary>Largura que a fila ganha durante o arrasto se estiver vazia (para ter onde soltar).</summary>
            public double EmptyWidth;
        }

        /// <summary>Marca de um elemento da fila que não é ícone (a engrenagem da janelinha): não conta nas posições.</summary>
        public const string FixedTag = "fixo";

        static readonly List<Target> _targets = new();

        public static void Register(Target t)
        {
            if (!_targets.Contains(t)) _targets.Add(t);
        }

        public static void Unregister(Target t) => _targets.Remove(t);

        /// <summary>Um ícone está sendo arrastado (as filas não se refazem no meio; o Dock não se esconde).</summary>
        public static bool Active => _icon != null;

        /// <summary>O arrasto acabou (soltou ou cancelou).</summary>
        public static event Action? Ended;

        static MsTray.NotifyIcon? _icon;
        static TrayHost? _host;
        static Border? _source;
        static Target? _over;
        static int _index;
        static bool _onChevron;
        static Border? _placeholder;
        static TrayGhost? _ghost;
        static readonly DispatcherTimer _chevronTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
        static Target? _chevronOf;

        static TrayDrag()
        {
            _chevronTimer.Tick += (_, _) =>
            {
                _chevronTimer.Stop();
                if (Active && _onChevron && _chevronOf == _over) _chevronOf?.OpenOverflow?.Invoke();
            };
        }

        public static bool IsDragging(Border b) => Active && _source == b;

        /// <summary>O mouse andou com o botão apertado em cima de um ícone: começa a arrastar (false = não dá).</summary>
        public static bool Start(Border button, MsTray.NotifyIcon icon, TrayHost host)
        {
            if (Active) return false;
            var from = _targets.FirstOrDefault(t => t.Panel == button.Parent);
            if (from == null) return false;
            _icon = icon;
            _host = host;
            _source = button;
            _over = from;
            _index = from.Panel.Children.IndexOf(button);
            _onChevron = false;
            button.Opacity = 0.3;
            foreach (var t in _targets)
                if (t.EmptyWidth > 0 && t.Panel.Children.Count == 0) t.Panel.MinWidth = t.EmptyWidth;
            try
            {
                double size = button.Child is FrameworkElement img ? img.ActualWidth : 20;
                _ghost = new TrayGhost(icon, size > 0 ? size : 20);
                _ghost.Show();
            }
            catch (Exception ex) { Log.Error(ex); _ghost = null; }
            Move();
            return true;
        }

        /// <summary>O mouse andou durante o arrasto.</summary>
        public static void Move()
        {
            if (!Active) return;
            Native.GetCursorPos(out var c);
            _ghost?.MoveTo(c.X, c.Y);

            Target? hit = null;
            bool chevron = false;
            foreach (var t in _targets)
            {
                if (!t.Panel.IsVisible) continue;
                if (t.Chevron is { IsVisible: true } ch && Contains(ch, c, 2))
                {
                    hit = t;
                    chevron = true;
                    break;
                }
                if (Contains(t.Panel, c, 10))
                {
                    hit = t;
                    break;
                }
            }

            if (chevron && (!_onChevron || _chevronOf != hit))
            {
                _chevronOf = hit;
                _chevronTimer.Stop();
                _chevronTimer.Start();
            }
            else if (!chevron) _chevronTimer.Stop();
            _onChevron = chevron;

            if (hit == null || chevron)
            {
                RemovePlaceholder();
                _over = chevron ? hit : null;
                return;
            }
            int index = IndexAt(hit.Panel, c);
            if (hit.Panel == _source!.Parent)
            {
                // na fila de onde saiu: o próprio ícone (apagado) mostra onde vai ficar
                RemovePlaceholder();
                var panel = hit.Panel;
                int cur = panel.Children.IndexOf(_source);
                if (cur != index)
                {
                    panel.Children.RemoveAt(cur);
                    panel.Children.Insert(Math.Min(index, panel.Children.Count), _source);
                }
            }
            else
            {
                // em outra fila: um espaço vazio no lugar
                if (_placeholder == null || _placeholder.Parent != hit.Panel)
                {
                    RemovePlaceholder();
                    var model = hit.Panel.Children.OfType<FrameworkElement>().FirstOrDefault(e => e != _source && e.Tag is not FixedTag) ?? _source;
                    _placeholder = new Border
                    {
                        Width = Math.Max(24, model.ActualWidth),
                        Height = Math.Max(24, model.ActualHeight),
                        Margin = model.Margin,
                        CornerRadius = new CornerRadius(8),
                        Background = Ui.Hover,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    hit.Panel.Children.Insert(Math.Min(index, hit.Panel.Children.Count), _placeholder);
                }
                else
                {
                    int cur = hit.Panel.Children.IndexOf(_placeholder);
                    if (cur != index)
                    {
                        hit.Panel.Children.RemoveAt(cur);
                        hit.Panel.Children.Insert(Math.Min(index, hit.Panel.Children.Count), _placeholder);
                    }
                }
            }
            _over = hit;
            _index = index;
        }

        /// <summary>Soltou: grava onde o ícone ficou (fora de qualquer fila: nada muda).</summary>
        public static void Drop()
        {
            if (!Active) return;
            var icon = _icon!;
            var host = _host!;
            var over = _over;
            bool chevron = _onChevron;
            int index = _index;
            Finish();
            try
            {
                if (over != null && chevron) host.Place(icon, pinned: false, int.MaxValue);
                else if (over != null) host.Place(icon, over.Pinned, index);
            }
            catch (Exception ex) { Log.Error(ex); }
            RebuildAll();
        }

        /// <summary>Perdeu o mouse no meio (outra janela pegou): volta tudo como estava.</summary>
        public static void Cancel()
        {
            if (!Active) return;
            Finish();
            RebuildAll();
        }

        static void Finish()
        {
            _chevronTimer.Stop();
            RemovePlaceholder();
            if (_source != null) _source.Opacity = 1;
            foreach (var t in _targets) t.Panel.MinWidth = 0;
            try { _ghost?.Close(); } catch { /* já fechada */ }
            _ghost = null;
            _icon = null;
            _host = null;
            _source = null;
            _over = null;
            _chevronOf = null;
            _onChevron = false;
        }

        static void RebuildAll()
        {
            foreach (var t in _targets.ToList())
            {
                try { t.Rebuild(); }
                catch (Exception ex) { Log.Error(ex); }
            }
            Ended?.Invoke();
        }

        static void RemovePlaceholder()
        {
            if (_placeholder?.Parent is Panel p) p.Children.Remove(_placeholder);
            _placeholder = null;
        }

        /// <summary>O cursor (px da tela) está em cima do elemento, com uma folga em DIP?</summary>
        static bool Contains(FrameworkElement e, POINT c, double slack)
        {
            try
            {
                if (PresentationSource.FromVisual(e) == null) return false;
                var a = e.PointToScreen(new Point(-slack, -slack));
                var z = e.PointToScreen(new Point(e.ActualWidth + slack, e.ActualHeight + slack));
                return c.X >= a.X && c.X <= z.X && c.Y >= a.Y && c.Y <= z.Y;
            }
            catch { return false; }
        }

        /// <summary>Em que posição da fila o ícone entra com o cursor ali (sem contar o próprio ícone e o espaço vazio).</summary>
        static int IndexAt(Panel panel, POINT c)
        {
            Point top, bottom;
            try
            {
                top = panel.PointToScreen(new Point(0, 0));
                bottom = panel.PointToScreen(new Point(0, panel.ActualHeight));
            }
            catch { return 0; }
            // a linha do cursor (a fila da ilha é uma linha só; a da janelinha quebra em várias)
            double y = Math.Clamp(c.Y, top.Y + 1, Math.Max(top.Y + 1, bottom.Y - 1));
            int index = 0;
            foreach (UIElement child in panel.Children)
            {
                if (child == _source || child == _placeholder || child is not FrameworkElement fe || fe.Tag is FixedTag) continue;
                Point a, z;
                try
                {
                    a = fe.PointToScreen(new Point(0, 0));
                    z = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
                }
                catch { continue; }
                if (z.Y <= y) index++;                                   // linha de cima
                else if (a.Y <= y && (a.X + z.X) / 2 < c.X) index++;     // mesma linha, à esquerda
            }
            return index;
        }
    }

    /// <summary>O ícone que acompanha o mouse durante o arrasto (não recebe clique nem foco).</summary>
    internal sealed class TrayGhost : Window
    {
        IntPtr _hwnd;

        public TrayGhost(MsTray.NotifyIcon icon, double size)
        {
            Title = "DockWin - Arrastando";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Left = Top = -20000;
            var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(MsTray.NotifyIcon.Icon)) { Source = icon });
            Content = new Border
            {
                Child = img,
                Padding = new Thickness(7),
                CornerRadius = new CornerRadius(9),
                Background = Ui.Panel,
                BorderBrush = Ui.Rim,
                BorderThickness = new Thickness(1),
                Opacity = 0.92,
            };
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, noActivate: true);
                Native.MakeClickThrough(_hwnd);
                PreviewWindow.ExcludeFromPeek(_hwnd);
            };
        }

        /// <summary>Centro do ícone um pouco acima e à direita do cursor (px da tela).</summary>
        public void MoveTo(int x, int y)
        {
            if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r)) return;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x - r.Width / 2, y - r.Height / 2 - 4, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }
}
