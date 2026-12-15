using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DockWin
{
    /// <summary>
    /// Shell do Windows: ícones grandes (256 px), nomes, ID de app (AppUserModelID) das janelas e atalhos,
    /// pastas conhecidas, Lixeira. Os ícones ficam guardados na memória por chave.
    /// </summary>
    internal static class Shell
    {
        public const string AppsFolder = @"shell:AppsFolder\";
        public const string RecycleBin = "shell:RecycleBinFolder";
        public const int IconPixels = 256;

        static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

        // ----- ícones

        /// <summary>Ícone de um caminho do shell (exe, atalho, pasta, "shell:AppsFolder\id", "shell:RecycleBinFolder").</summary>
        public static ImageSource? GetIcon(string parsingName, bool refresh = false)
        {
            if (string.IsNullOrEmpty(parsingName)) return null;
            if (!refresh && IconCache.TryGetValue(parsingName, out var cached)) return cached;
            ImageSource? img = null;
            try { img = LoadIcon(parsingName); }
            catch (Exception ex) { Log.Info("Ícone indisponível para " + parsingName + ": " + ex.Message); }
            IconCache[parsingName] = img;
            return img;
        }

        /// <summary>Ícone informado pela janela (último recurso).</summary>
        public static ImageSource? GetWindowIcon(IntPtr hwnd)
        {
            try
            {
                IntPtr h = Native.GetWindowIcon(hwnd);
                if (h == IntPtr.Zero) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        /// <summary>
        /// Ícone num tamanho dado, sem o cache (pode ser chamado de outra thread STA; a imagem vem congelada).
        /// Usado pela lista de apps do Iniciar do DockWin (centenas de ícones pequenos).
        /// </summary>
        public static ImageSource? LoadIconSized(string parsingName, int pixels)
        {
            try { return LoadIcon(parsingName, pixels); }
            catch { return null; }
        }

        static ImageSource? LoadIcon(string parsingName, int pixels = IconPixels)
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out object obj);
            var factory = (IShellItemImageFactory)obj;
            try
            {
                // ICONONLY: pasta e imagem mostram o ícone, não a miniatura do conteúdo
                const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
                int hr = factory.GetImage(new SIZE { cx = pixels, cy = pixels }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out IntPtr hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return null;
                try { return FromHBitmap(hbmp); }
                finally { DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }

        /// <summary>Copia o HBITMAP de 32 bits mantendo a transparência (o CreateBitmapSourceFromHBitmap perde o alfa).</summary>
        static BitmapSource? FromHBitmap(IntPtr hbmp)
        {
            if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            if (w <= 0 || h <= 0) return null;
            var info = new BITMAPINFO
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // de cima para baixo
                biPlanes = 1,
                biBitCount = 32
            };
            var px = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                if (GetDIBits(dc, hbmp, 0, (uint)h, px, ref info, 0) == 0) return null;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }

            // ícones antigos (24 bits) vêm com alfa 0 em tudo: trata como opaco.
            // Se algum canal passa do alfa, os dados não estão pré-multiplicados.
            bool anyAlpha = false, premultiplied = true;
            for (int i = 0; i < px.Length; i += 4)
            {
                byte a = px[i + 3];
                if (a != 0) anyAlpha = true;
                if (px[i] > a || px[i + 1] > a || px[i + 2] > a) premultiplied = false;
            }
            if (!anyAlpha)
            {
                for (int i = 3; i < px.Length; i += 4) px[i] = 255;
                premultiplied = true;
            }
            var src = BitmapSource.Create(w, h, 96, 96, premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, px, w * 4);
            src.Freeze();
            return src;
        }

        // ----- nomes

        /// <summary>Nome amigável: descrição do exe, nome do app (AppsFolder) ou nome de exibição do shell.</summary>
        public static string GetDisplayName(string parsingName)
        {
            if (string.IsNullOrEmpty(parsingName)) return "";
            if (NameCache.TryGetValue(parsingName, out var cached)) return cached;
            string name = "";
            try
            {
                if (parsingName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(parsingName))
                {
                    var v = FileVersionInfo.GetVersionInfo(parsingName);
                    name = (v.FileDescription ?? "").Trim();
                    if (name.Length == 0 || name.Length > 48) name = (v.ProductName ?? "").Trim();
                    if (name.Length == 0 || name.Length > 48) name = Path.GetFileNameWithoutExtension(parsingName);
                }
                else
                {
                    Guid iid = typeof(IShellItem).GUID;
                    SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out object obj);
                    var item = (IShellItem)obj;
                    try
                    {
                        item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out IntPtr p);
                        name = Marshal.PtrToStringUni(p) ?? "";
                        Marshal.FreeCoTaskMem(p);
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            catch { /* usa o nome do arquivo */ }
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(parsingName.TrimEnd('\\'));
            NameCache[parsingName] = name;
            return name;
        }

        // ----- ID de app (AppUserModelID)

        static readonly PROPERTYKEY PKEY_AppUserModel_ID = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

        /// <summary>ID de app da janela (apps da Loja, navegadores, apps que agrupam por conta própria). Vazio se não tiver.</summary>
        public static string GetWindowAppId(IntPtr hwnd)
        {
            try
            {
                Guid iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out IPropertyStore store) != 0 || store == null) return "";
                try { return ReadString(store, PKEY_AppUserModel_ID); }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch { return ""; }
        }

        static string ReadString(IPropertyStore store, PROPERTYKEY key)
        {
            var k = key;
            if (store.GetValue(ref k, out PROPVARIANT pv) != 0) return "";
            try
            {
                const ushort VT_LPWSTR = 31;
                return pv.vt == VT_LPWSTR && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) ?? "" : "";
            }
            finally { PropVariantClear(ref pv); }
        }

        /// <summary>Lê um atalho (.lnk): destino, argumentos e ID de app.</summary>
        public static (string Target, string Args, string AppId) ReadShortcut(string lnk)
        {
            string target = "", args = "", appId = "";
            try
            {
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    ((IPersistFile)link).Load(lnk, 0);
                    var sb = new StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    target = sb.ToString();
                    sb.Clear();
                    link.GetArguments(sb, sb.Capacity);
                    args = sb.ToString();
                }
                finally { Marshal.ReleaseComObject(link); }

                Guid iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreFromParsingName(lnk, IntPtr.Zero, 0, ref iid, out IPropertyStore store) == 0 && store != null)
                {
                    try { appId = ReadString(store, PKEY_AppUserModel_ID); }
                    finally { Marshal.ReleaseComObject(store); }
                }
            }
            catch (Exception ex) { Log.Info("Atalho ilegível " + lnk + ": " + ex.Message); }
            return (target, args, appId);
        }

        // ----- pastas e Lixeira

        static readonly Guid FOLDERID_Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

        public static string DownloadsFolder
        {
            get
            {
                try
                {
                    if (SHGetKnownFolderPath(FOLDERID_Downloads, 0, IntPtr.Zero, out IntPtr p) == 0)
                    {
                        string s = Marshal.PtrToStringUni(p) ?? "";
                        Marshal.FreeCoTaskMem(p);
                        if (s.Length > 0) return s;
                    }
                }
                catch { /* cai no padrão */ }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }

        /// <summary>Quantos itens há na Lixeira (todas as unidades).</summary>
        public static long RecycleBinCount()
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBin(null, ref info) == 0 ? info.i64NumItems : 0;
            }
            catch { return 0; }
        }

        /// <summary>Esvazia a Lixeira. O próprio Windows pede confirmação.</summary>
        public static void EmptyRecycleBin()
        {
            try { SHEmptyRecycleBin(IntPtr.Zero, null, 0); }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Manda arquivos para a Lixeira (dá para desfazer). O Windows mostra o progresso e os erros.</summary>
        public static void MoveToRecycleBin(IEnumerable<string> paths)
        {
            var sb = new StringBuilder();
            foreach (var p in paths) sb.Append(p).Append('\0');
            if (sb.Length == 0) return;
            sb.Append('\0');
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 3, // FO_DELETE
                pFrom = sb.ToString(),
                fFlags = 0x0040 | 0x0010 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
            };
            try { SHFileOperation(ref op); }
            catch (Exception ex) { Log.Error(ex); }
        }

        // ----- interop

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [DllImport("shell32.dll")]
        static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore store);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr pbc, int flags, ref Guid riid, out IPropertyStore store);

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr hbmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFO info, uint usage);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        /// <summary>Cabeçalho + espaço para a tabela de cores (o GetDIBits escreve nela).</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
            public uint c0, c1, c2, c3;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(16)] public IntPtr p2;
        }

        // no x64 o shellapi.h usa alinhamento natural (Pack 8); o app só é compilado para x64
        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string? pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string? lpszProgressTitle;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }
    }
}
