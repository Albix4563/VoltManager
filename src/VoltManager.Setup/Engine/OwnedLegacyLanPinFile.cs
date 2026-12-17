using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VoltManager.Setup.Engine
{
    internal static class OwnedLegacyLanPinFile
    {
        private const uint DeleteAndReadAttributes = 0x00010080; // DELETE | FILE_READ_ATTRIBUTES
        private const uint OpenReparsePoint = 0x00200000;
        private const int FileDispositionInfo = 4;
        private const int FileAttributeTagInformation = 9;

        internal static void Remove(string fullPath)
        {
            if (UninstallAppData.HasLinkedAncestor(Path.GetDirectoryName(fullPath)!))
                throw new IOException("Linked profile paths are not eligible for cleanup.");

            // This installer is elevated. Inspect and delete through the same file
            // handle, not a second path lookup in a writable user profile.
            using (SafeFileHandle handle = CreateFileW(fullPath, access: DeleteAndReadAttributes, share: 1,
                security: IntPtr.Zero, disposition: 3, flags: OpenReparsePoint, template: IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 2 || error == 3)
                        return; // the file (or an ancestor) is already absent
                    throw new Win32Exception(error);
                }

                if (!GetFileInformationByHandleEx(handle, FileAttributeTagInformation, out FileAttributeTagInfo info, 8))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                var resolved = new StringBuilder(1024);
                uint length = GetFinalPathNameByHandleW(handle, resolved, (uint)resolved.Capacity, 0);
                if (length == 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (length >= (uint)resolved.Capacity || !IsVerifiedHandle(fullPath, resolved.ToString(), info.Attributes))
                    throw new IOException("The legacy PIN file was not a regular file at the verified profile path.");

                byte delete = 1; // FILE_DISPOSITION_INFO.DeleteFile is a native BOOLEAN.
                if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, 1))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        internal static bool IsVerifiedHandle(string fullPath, string resolvedPath, FileAttributes attributes)
            => (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
               string.Equals(resolvedPath, @"\\?\" + fullPath, StringComparison.OrdinalIgnoreCase) &&
               resolvedPath.EndsWith(@"\" + Path.GetFileName(fullPath), StringComparison.Ordinal);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeTagInfo
        {
            public FileAttributes Attributes;
            public uint ReparseTag;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
            out FileAttributeTagInfo info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass,
            ref byte disposition, uint size);
    }
}
