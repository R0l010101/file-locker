using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileLocker;

/// <summary>
/// Keeps a locked item looking like itself, with a small padlock.
///
/// "report.xlsx" is locked to "report.xlsx-locked" in the same folder, and ".xlsx-locked" is registered
/// for this Windows user with the Excel icon plus a padlock badge (drawn from the icon Windows itself uses
/// for .xlsx). Explorer hides registered extensions by default, so the user still sees "report" with its
/// Excel icon, now with a lock. Folders become "Name.folder-locked" with the folder icon plus a lock.
/// No shell extension and no admin rights: only per-user file types under HKCU\Software\Classes.
/// </summary>
public static class FileTypes
{
    public const string Folder = "folder";
    const string Suffix = "-locked";
    const string ProgIdPrefix = "FileLocker.Locked.";

    static readonly string IconDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileLocker", "icons");

    /// <summary>Registered at install so locked files from other PCs show their icons right away.</summary>
    static readonly string[] Common =
    {
        Folder, "pdf", "doc", "docx", "xls", "xlsx", "xlsm", "csv", "ppt", "pptx", "txt", "rtf",
        "jpg", "jpeg", "png", "gif", "bmp", "heic", "mp4", "mov", "mp3", "wav", "zip", "rar", "7z",
        "json", "xml", "html", "sql", "psd", "ai",
    };

    // ------------------------------------------------------------------ naming

    /// <summary>"a.xlsx" → "a.xlsx-locked"; folder "X" → "X.folder-locked"; no usable extension → "a.locked".</summary>
    public static string LockedPathFor(string source, bool isDir)
    {
        if (isDir) return $"{source}.{Folder}{Suffix}";
        string ext = Path.GetExtension(source).TrimStart('.');
        return IsUsableType(ext) ? source + Suffix : source + Locker.Ext;
    }

    /// <summary>True for names File Locker gives to locked items (".locked" or ".something-locked").</summary>
    public static bool LooksLocked(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(Locker.Ext, StringComparison.OrdinalIgnoreCase)
            || (ext.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) && IsUsableType(ext[1..^Suffix.Length]));
    }

    /// <summary>"xlsx" for "a.xlsx-locked", "folder" for "X.folder-locked", null for "a.locked".</summary>
    public static string? TypeOf(string lockedPath)
    {
        string ext = Path.GetExtension(lockedPath);
        if (!ext.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return null;
        string t = ext[1..^Suffix.Length].ToLowerInvariant();
        return IsUsableType(t) ? t : null;
    }

    /// <summary>The original name: "a.xlsx" for "a.xlsx-locked", "X" for "X.folder-locked", "a" for "a.locked".</summary>
    public static string DisplayName(string lockedPath)
    {
        string name = Path.GetFileName(lockedPath);
        string? t = TypeOf(lockedPath);
        if (t == Folder) return name[..^(Folder.Length + Suffix.Length + 1)];
        if (t != null) return name[..^Suffix.Length];
        return name.EndsWith(Locker.Ext, StringComparison.OrdinalIgnoreCase) ? name[..^Locker.Ext.Length] : name;
    }

    static bool IsUsableType(string t) =>
        t.Length is > 0 and <= 12 && t.All(char.IsAsciiLetterOrDigit) && !t.Equals("locked", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ registration

    /// <summary>Registers the type of this locked file (if it has one). Never throws: a missing icon is cosmetic.</summary>
    public static void EnsureFor(string lockedPath)
    {
        if (TypeOf(lockedPath) is { } t) { try { if (Register(t)) NotifyExplorer(); } catch { } }
    }

    public static void RegisterCommon(IEnumerable<string>? more = null)
    {
        bool changed = false;
        foreach (var t in Common.Concat(more ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            try { changed |= Register(t); } catch { }
        if (changed) NotifyExplorer();
    }

    /// <summary>Returns true if anything changed.</summary>
    static bool Register(string type)
    {
        type = type.ToLowerInvariant();
        string progId = ProgIdPrefix + type;
        string icon = Path.Combine(IconDir, type + ".ico");
        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        string command = $"\"{exe}\" \"%1\"";
        bool changed = false;

        if (!File.Exists(icon))
        {
            Directory.CreateDirectory(IconDir);
            WriteBadgedIcon(type, icon);
            changed = true;
        }

        using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        changed |= Set(classes, "." + type + Suffix, "", progId);
        changed |= Set(classes, progId, "", type == Folder ? "Locked folder" : $"Locked {type.ToUpperInvariant()} file");
        changed |= Set(classes, progId + @"\DefaultIcon", "", icon);
        changed |= Set(classes, progId + @"\shell\open", "", "Unlock with File Locker");
        changed |= Set(classes, progId + @"\shell\open\command", "", command);
        return changed;
    }

    static bool Set(RegistryKey root, string subkey, string name, string value)
    {
        using var k = root.CreateSubKey(subkey);
        if (k.GetValue(name) as string == value) return false;
        k.SetValue(name, value);
        return true;
    }

    /// <summary>Removes every type File Locker registered (used by the uninstaller).</summary>
    public static void UnregisterAll()
    {
        using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true);
        if (classes != null)
        {
            foreach (var name in classes.GetSubKeyNames())
            {
                bool ours = name.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase);
                if (!ours && name.StartsWith('.') && name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
                {
                    using var k = classes.OpenSubKey(name);
                    ours = (k?.GetValue("") as string)?.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase) == true;
                }
                if (ours) classes.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            }
        }
        try { if (Directory.Exists(IconDir)) Directory.Delete(IconDir, true); } catch { }
        NotifyExplorer();
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>Tells Explorer that file types changed, so open windows redraw the icons.</summary>
    static void NotifyExplorer() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    // ------------------------------------------------------------------ icons

    /// <summary>Writes an .ico: the system icon for <paramref name="type"/> with a padlock in the bottom-right corner.</summary>
    public static void WriteBadgedIcon(string type, string path)
    {
        var images = new List<byte[]>();
        int[] sizes = { 16, 24, 32, 48, 256 };
        foreach (int s in sizes)
        {
            using var baseIcon = SystemIcon(type, s);
            using var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                if (baseIcon != null) g.DrawImage(baseIcon, 0, 0, s, s);
                float b = s <= 16 ? 9 : s <= 24 ? 12 : s * 0.42f;   // badge size: small, but readable at 16 px
                DrawPadlock(g, s - b, s - b, b);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            images.Add(ms.ToArray());
        }

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte d = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
            w.Write(d); w.Write(d); w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32); w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }

    /// <summary>A white-outlined blue padlock, readable on any icon.</summary>
    static void DrawPadlock(Graphics g, float x, float y, float size)
    {
        float u = size / 16f;
        var blue = Color.FromArgb(47, 91, 234);
        var shackle = new RectangleF(x + 4.5f * u, y + 1.5f * u, 7f * u, 8f * u);
        var body = new RectangleF(x + 2.2f * u, y + 6.8f * u, 11.6f * u, 8.4f * u);

        using (var outline = new Pen(Color.White, 4.6f * u) { LineJoin = LineJoin.Round })
        {
            g.DrawArc(outline, shackle, 180, 180);
            g.DrawLine(outline, shackle.Left, shackle.Top + shackle.Height / 2, shackle.Left, body.Top);
            g.DrawLine(outline, shackle.Right, shackle.Top + shackle.Height / 2, shackle.Right, body.Top);
            using var bodyPath = Rounded(body, 1.8f * u);
            g.DrawPath(outline, bodyPath);
        }
        using (var pen = new Pen(blue, 2.0f * u))
        {
            g.DrawArc(pen, shackle, 180, 180);
            g.DrawLine(pen, shackle.Left, shackle.Top + shackle.Height / 2, shackle.Left, body.Top + u);
            g.DrawLine(pen, shackle.Right, shackle.Top + shackle.Height / 2, shackle.Right, body.Top + u);
        }
        using (var fill = new SolidBrush(blue))
        using (var bodyPath = Rounded(body, 1.8f * u))
            g.FillPath(fill, bodyPath);
        if (size >= 20)
            using (var hole = new SolidBrush(Color.White))
            {
                g.FillEllipse(hole, x + 7f * u, y + 9.2f * u, 2f * u, 2f * u);
                g.FillRectangle(hole, x + 7.55f * u, y + 10.4f * u, 0.9f * u, 2.6f * u);
            }
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // System icon for a file type, from Windows' own image lists.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll")]
    static extern int SHGetImageList(int list, ref Guid iid, out IntPtr imageList);

    [DllImport("comctl32.dll")]
    static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    static Bitmap? SystemIcon(string type, int size)
    {
        var info = new SHFILEINFO();
        bool folder = type == Folder;
        const uint SHGFI_SYSICONINDEX = 0x4000, SHGFI_USEFILEATTRIBUTES = 0x10;
        if (SHGetFileInfo(folder ? "folder" : "file." + type, folder ? 0x10u : 0x80u, ref info,
                (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES) == IntPtr.Zero)
            return null;

        // 16 = SHIL_SMALL, 32 = SHIL_LARGE, 48 = SHIL_EXTRALARGE, 256 = SHIL_JUMBO
        Bitmap? Get(int list)
        {
            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"); // IID_IImageList
            if (SHGetImageList(list, ref iid, out var il) != 0 || il == IntPtr.Zero) return null;
            try
            {
                var h = ImageList_GetIcon(il, info.iIcon, 0x1 /* ILD_TRANSPARENT */);
                if (h == IntPtr.Zero) return null;
                try { using var ic = Icon.FromHandle(h); return ic.ToBitmap(); }
                finally { DestroyIcon(h); }
            }
            finally { Marshal.Release(il); }
        }

        if (size <= 16) return Get(1);
        if (size <= 32) return Get(0);
        if (size <= 48) return Get(2);
        var jumbo = Get(4);
        // Types without a large icon come back as a small icon in the corner of a 256 canvas: use the 48 one, scaled.
        if (jumbo != null && OpaqueWidth(jumbo) < 100) { jumbo.Dispose(); jumbo = null; }
        return jumbo ?? Get(2);
    }

    static int OpaqueWidth(Bitmap b)
    {
        int max = 0;
        for (int y = 0; y < b.Height; y += 4)
            for (int x = b.Width - 1; x > max; x -= 4)
                if (b.GetPixel(x, y).A > 16) { max = x; break; }
        return max;
    }
}
