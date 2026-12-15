using System;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace DockWin
{
    /// <summary>Ícone da bandeja: clique abre as preferências; botão direito mostra o menu.</summary>
    internal sealed class TrayIcon : IDisposable
    {
        readonly App _app;
        readonly Settings _settings;
        readonly WinForms.NotifyIcon _icon;
        bool _disposed;

        public TrayIcon(App app, Settings settings)
        {
            _app = app;
            _settings = settings;

            var menu = new WinForms.ContextMenuStrip
            {
                Renderer = new DarkRenderer(),
                ShowImageMargin = true,
                Font = new Drawing.Font("Segoe UI", 9.5f)
            };

            var version = new WinForms.ToolStripMenuItem("DockWin  v" + Updater.CurrentText) { Enabled = false };
            var prefs = new WinForms.ToolStripMenuItem("Preferências do Dock…", null, (_, _) => _app.ShowPreferences());
            prefs.Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold);
            var magnify = new WinForms.ToolStripMenuItem("Ampliação");
            magnify.Click += (_, _) => _app.ChangeSetting(s => s.Magnify = !s.Magnify);
            var autoHide = new WinForms.ToolStripMenuItem("Ocultar o Dock automaticamente");
            autoHide.Click += (_, _) => _app.ChangeSetting(s => s.AutoHide = !s.AutoHide);
            var taskbar = new WinForms.ToolStripMenuItem("Esconder a barra de tarefas do Windows");
            taskbar.Click += (_, _) => _app.ChangeSetting(s => s.HideTaskbar = !s.HideTaskbar);
            var startup = new WinForms.ToolStripMenuItem("Iniciar com o Windows");
            startup.Click += (_, _) => AutoStart.Set(!AutoStart.IsEnabled());
            var autoUpdate = new WinForms.ToolStripMenuItem("Atualizar automaticamente");
            autoUpdate.Click += (_, _) => _app.ChangeSetting(s => s.AutoUpdate = !s.AutoUpdate);

            menu.Items.AddRange(new WinForms.ToolStripItem[]
            {
                version,
                new WinForms.ToolStripSeparator(),
                prefs,
                new WinForms.ToolStripSeparator(),
                magnify,
                autoHide,
                taskbar,
                new WinForms.ToolStripSeparator(),
                startup,
                autoUpdate,
                new WinForms.ToolStripMenuItem("Procurar atualizações", null, (_, _) => _app.CheckForUpdates()),
                new WinForms.ToolStripSeparator(),
                new WinForms.ToolStripMenuItem("Sair", null, (_, _) => _app.Quit())
            });
            menu.Opening += (_, _) =>
            {
                magnify.Checked = _settings.Magnify;
                autoHide.Checked = _settings.AutoHide;
                taskbar.Checked = _settings.HideTaskbar;
                startup.Checked = AutoStart.IsEnabled();
                autoUpdate.Checked = _settings.AutoUpdate;
            };

            _icon = new WinForms.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "DockWin",
                ContextMenuStrip = menu,
                Visible = true
            };
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left) _app.ShowPreferences();
            };
        }

        static Drawing.Icon LoadIcon()
        {
            try
            {
                var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
                if (res != null)
                {
                    using var s = res.Stream;
                    return new Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _icon.Visible = false;
            _icon.Dispose();
        }

        // ----- menu escuro (igual ao do NotchyWin e do AudioWin)

        sealed class DarkColors : WinForms.ProfessionalColorTable
        {
            static readonly Drawing.Color Bg = Drawing.Color.FromArgb(30, 30, 32);
            static readonly Drawing.Color Hover = Drawing.Color.FromArgb(52, 52, 57);
            static readonly Drawing.Color Line = Drawing.Color.FromArgb(58, 58, 62);

            public override Drawing.Color ToolStripDropDownBackground => Bg;
            public override Drawing.Color ImageMarginGradientBegin => Bg;
            public override Drawing.Color ImageMarginGradientMiddle => Bg;
            public override Drawing.Color ImageMarginGradientEnd => Bg;
            public override Drawing.Color MenuBorder => Line;
            public override Drawing.Color MenuItemBorder => Hover;
            public override Drawing.Color MenuItemSelected => Hover;
            public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
            public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
            public override Drawing.Color SeparatorDark => Line;
            public override Drawing.Color SeparatorLight => Bg;
            public override Drawing.Color CheckBackground => Bg;
            public override Drawing.Color CheckSelectedBackground => Hover;
            public override Drawing.Color CheckPressedBackground => Hover;
        }

        sealed class DarkRenderer : WinForms.ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Drawing.Color.FromArgb(240, 240, 244) : Drawing.Color.FromArgb(140, 140, 146);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                var g = e.Graphics;
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pen = new Drawing.Pen(Drawing.Color.FromArgb(10, 132, 255), 2f);
                g.DrawLines(pen, new[]
                {
                    new Drawing.PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                    new Drawing.PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                    new Drawing.PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f)
                });
            }
        }
    }
}
