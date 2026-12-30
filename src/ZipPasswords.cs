using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Fragment
{
    // Only passwords explicitly supplied and saved in Fragment are available.
    // Separate protected labels let the picker list archives without decoding secrets.
    internal sealed class SavedZip
    {
        internal string Key;
        public string Name { get; set; }
        public string Details { get; set; }
        public override string ToString() { return Name + "    ·    " + Details; }
    }

    internal static class ZipPasswords
    {
        internal static string Root = Path.Combine(Engine.DataDirectory, "Passwords");
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        // Match the exact bytes of every part. Never offer a password based on a filename.
        internal static string Identify(Parts parts, CancellationToken token, Action<int> report)
        {
            parts.Check();
            byte[] buffer = new byte[1024*1024];
            long done = 0;
            using (var hash = new SHA256Cng())
            {
                foreach (var part in parts.Files)
                using (var file = File.OpenRead(part.FullName))
                {
                    hash.TransformBlock(BitConverter.GetBytes(file.Length), 0, 8, null, 0);
                    int n;
                    while ((n = file.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.TransformBlock(buffer, 0, n, null, 0);
                        done += n;
                        report((int)(100.0 * done / parts.Bytes));
                    }
                }
                hash.TransformFinalBlock(buffer, 0, 0);
                parts.Check();
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        static string Entry(string key)
        {
            if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new InvalidDataException();
            return Path.Combine(Root, key + ".saved");
        }

        static byte[] Protect(string key, string purpose, string value)
        {
            var plain = Utf8.GetBytes(value);
            try { return ProtectedData.Protect(plain, Utf8.GetBytes(purpose + key), DataProtectionScope.CurrentUser); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        static string Read(string key, bool label)
        {
            var file = new FileInfo(Entry(key));
            if (!file.Exists || file.Length > 1048576) throw new InvalidDataException();
            using (var reader = new BinaryReader(file.OpenRead()))
            {
                if (reader.ReadInt32() != 1) throw new InvalidDataException();
                int first = reader.ReadInt32();
                if (first <= 0 || first + 8L >= reader.BaseStream.Length) throw new InvalidDataException();
                if (!label) reader.BaseStream.Position += first;
                var data = reader.ReadBytes(label ? first : (int)(reader.BaseStream.Length - reader.BaseStream.Position));
                byte[] plain = ProtectedData.Unprotect(data, Utf8.GetBytes((label ? "name:" : "zip:") + key), DataProtectionScope.CurrentUser);
                try { return Utf8.GetString(plain); }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
        }

        internal static string Recover(string key)
        {
            try { return Read(key, false); }
            catch (CryptographicException) { throw new Problem("This password isn’t available under this Windows account.", true); }
            catch (IOException) { throw new Problem("No saved password is available for this exact ZIP.", true); }
            catch (InvalidDataException) { throw new Problem("No saved password is available for this exact ZIP.", true); }
        }

        internal static bool HasEntries()
        {
            try { return Directory.Exists(Root) && Directory.EnumerateFiles(Root, "*.saved").Any(); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static List<SavedZip> Entries()
        {
            var list = new List<SavedZip>();
            if (!Directory.Exists(Root)) return list;
            foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*.saved").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                string key = Path.GetFileNameWithoutExtension(file.Name);
                try
                {
                    list.Add(new SavedZip { Key = key, Name = Read(key, true),
                        Details = file.LastWriteTime.ToString("d MMM yyyy") + "    ·    " + key.Substring(0, 8) });
                }
                catch (CryptographicException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { }
                catch (IOException) { }
            }
            return list;
        }

        internal static void SaveVerified(string key, string archiveName, string password)
        {
            if (String.IsNullOrEmpty(password)) throw new InvalidDataException();
            var label = Protect(key, "name:", Path.GetFileName(archiveName));
            var secret = Protect(key, "zip:", password);
            Directory.CreateDirectory(Root);
            string path = Entry(key);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(output))
                {
                    writer.Write(1);
                    writer.Write(label.Length);
                    writer.Write(label);
                    writer.Write(secret);
                    writer.Flush();
                    output.Flush(true);
                }
                Ntfs.ReplaceRecord(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static void Forget(SavedZip zip) { File.Delete(Entry(zip.Key)); }
    }
}
