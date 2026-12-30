using System;
using System.Runtime.InteropServices;

namespace Fragment
{
    internal static class FolderPicker
    {
        // Only the IFileDialog vtable through GetResult is needed.
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig]
            int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder();
            void SetFolder();
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string value);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string value);
            void SetFileNameLabel();
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string result);
        }

        internal static string Choose(IntPtr owner)
        {
            var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x02000000);
                dialog.SetTitle("Choose where to create the new folder");
                dialog.SetOkButtonLabel("Choose folder");
                int hr = dialog.Show(owner);
                if (hr == unchecked((int)0x800704C7))
                    return null;
                Marshal.ThrowExceptionForHR(hr);
                IShellItem item;
                dialog.GetResult(out item);
                try
                {
                    string path;
                    item.GetDisplayName(0x80058000, out path);
                    return path;
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
