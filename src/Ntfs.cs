using System;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Fragment
{
    // All changes to the source go through one exclusively held file handle.
    internal static class Ntfs
    {
        const uint OpenExisting = 3, OpenReparsePoint = 0x00200000;
        [StructLayout(LayoutKind.Sequential)]
        struct Info
        {
            public uint attributes, createdLow, createdHigh, accessLow, accessHigh, modifiedLow, modifiedHigh;
            public uint volume, sizeHi, sizeLo, links, indexHigh, indexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, ref int data, uint bytes);
        [StructLayout(LayoutKind.Sequential)]
        struct StandardInfo
        {
            public long allocated, length;
            public uint links;
            public byte pending, directory;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, out StandardInfo data, int bytes);
        internal static long Allocation(FileStream file)
        {
            StandardInfo info;
            if (!GetFileInformationByHandleEx(file.SafeFileHandle, 1, out info, Marshal.SizeOf(typeof(StandardInfo))))
                throw new Win32Exception();
            return info.allocated;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetVolumePathName(string path, System.Text.StringBuilder volume, int length);
        internal static DriveInfo Drive(string file)
        {
            var volume = new System.Text.StringBuilder(1024);
            if (!GetVolumePathName(file, volume, volume.Capacity) || volume.Length != 3)
                throw new Problem("Use a local NTFS drive for space-saving extraction.");
            var drive = new DriveInfo(volume.ToString());
            if (drive.DriveFormat != "NTFS" || drive.DriveType != DriveType.Fixed)
                throw new Problem("Free space while extracting requires a local NTFS drive.");
            return drive;
        }

        internal static FileStream Lock(string file, bool allowSparse = false)
        {
            // GENERIC_READ | GENERIC_WRITE | DELETE. Fail before touching a read-only or busy file.
            var h = CreateFile(file, 0xC0010000, 0, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
            try
            {
                if (h.IsInvalid)
                    throw new Problem("Close other apps using this file and check that you can modify and delete it.");
                Info info;
                if (!GetFileInformationByHandle(h, out info))
                    throw new Win32Exception();
                var blocked = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted | FileAttributes.Compressed | FileAttributes.ReadOnly | FileAttributes.System;
                if (!allowSparse) blocked |= FileAttributes.SparseFile;
                if (info.links != 1 || ((FileAttributes)info.attributes & blocked) != 0)
                    throw new Problem("Use a regular, fully downloaded file without links, NTFS compression or sparse regions.");
                return new FileStream(h, FileAccess.ReadWrite, 65536, false);
            }
            catch
            {
                h.Dispose();
                throw;
            }
        }

        static string Identity(SafeFileHandle handle)
        {
            Info info;
            if (!GetFileInformationByHandle(handle, out info)) throw new Win32Exception();
            if (((FileAttributes)info.attributes & FileAttributes.ReparsePoint) != 0)
                throw new Problem("Linked folders cannot be used for recovery.");
            return String.Join("-", info.volume, info.indexHigh, info.indexLow, info.createdHigh, info.createdLow);
        }

        internal static string FileId(FileStream file) { return Identity(file.SafeFileHandle); }

        internal static string FolderId(string path)
        {
            const uint BackupSemantics = 0x02000000;
            using (var h = CreateFile(path, 0, 7, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
                return Identity(h);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Range { public long Start, End; }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref Range input, uint length, IntPtr output, uint size, out uint returned, IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
        static extern bool MoveFileEx(string from,string to,uint flags);

        internal static void ReplaceRecord(string from, string to)
        {
            if (!MoveFileEx(from,to,9)) throw new Win32Exception(); // replace + write through
        }

        internal static void Sparse(FileStream file)
        {
            uint count;
            var unused = new Range();
            if (!DeviceIoControl(file.SafeFileHandle,0x900c4,ref unused,0,IntPtr.Zero,0,out count,IntPtr.Zero))
                throw new Win32Exception();
        }

        internal static void Free(FileStream file,long start,long end)
        {
            if (start < 0 || start >= end || end > file.Length)
                throw new InvalidDataException();
            uint count;
            var range = new Range { Start=start, End=end };
            if (!DeviceIoControl(file.SafeFileHandle,0x980c8,ref range,16,IntPtr.Zero,0,out count,IntPtr.Zero))
                throw new Win32Exception();
        }

        internal static void DeleteWhenClosed(FileStream file)
        {
            int remove = 1;
            if (!SetFileInformationByHandle(file.SafeFileHandle, 4, ref remove, 4))
                throw new Win32Exception();
        }

        // Carry Internet-zone warnings across the streaming path without copying arbitrary streams.
        internal static bool Downloaded(string file)
        {
            using (var h = CreateFile(file + ":Zone.Identifier", 0x80000000, 7, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
            {
                if (!h.IsInvalid)
                    return true;
                if (Marshal.GetLastWin32Error() != 2)
                    throw new Problem("Unable to check this file’s Windows download marker.");
                return false;
            }
        }

        internal static void Mark(string path)
        {
            using (var h = CreateFile(path + ":Zone.Identifier", 0x40000000, 0, IntPtr.Zero, 2, 0, IntPtr.Zero))
            {
                if (h.IsInvalid)
                    throw new Win32Exception();
                using (var stream = new FileStream(h, FileAccess.Write))
                {
                    var marker = System.Text.Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                    stream.Write(marker, 0, marker.Length);
                    stream.Flush(true);
                }
            }
        }
    }
}
