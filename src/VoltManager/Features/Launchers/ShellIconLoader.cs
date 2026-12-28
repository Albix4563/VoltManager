#pragma warning disable CA1416
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VoltManager.Models;

namespace VoltManager.Services;

/// <summary>Extracts a file's shell icon as a small PNG data URL without System.Drawing.</summary>
internal static partial class ShellIconLoader
{
    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_LARGEICON = 0x0;

    [System.Runtime.CompilerServices.InlineArray(260)]
    private struct FixedUtf16_260 { private ushort _e0; }

    [System.Runtime.CompilerServices.InlineArray(80)]
    private struct FixedUtf16_80 { private ushort _e0; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        public FixedUtf16_260 szDisplayName;
        public FixedUtf16_80 szTypeName;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);

    public static string? TryGetPngDataUrl(string path)
    {
        var info = new SHFILEINFO();
        uint cbFileInfo = (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<SHFILEINFO>();
        IntPtr result = SHGetFileInfo(path, 0, ref info, cbFileInfo, SHGFI_ICON | SHGFI_LARGEICON);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }
}
