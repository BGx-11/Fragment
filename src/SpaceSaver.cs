using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Security.Cryptography;

namespace Fragment
{
    // New jobs use LocalExtraction. Existing version 1 recovery records
    // retain their original restore path until they are completed.
    internal sealed class SpaceSaver
    {
        const long MiB = 1048576;
        internal readonly CancellationToken token;
        internal readonly Action<int> progress;
        internal readonly Action<long> commit;
        internal readonly Archive original;
        readonly List<FileStream> sources = new List<FileStream>();
        readonly List<FileStream> copies = new List<FileStream>();
        internal readonly Recovery Job;
        internal Action<long> OnReleased;
        internal Action<int> OnCheckpoint { get; set; }
        internal Action<string> OnPhase;
        internal long Reused;
        long packed, released, freed, written, checkpoint;
        int tail;
        int previous = -1;
        string output;
        readonly byte[] buffer = new byte[MiB];
        readonly byte[] compare = new byte[MiB];
        internal static bool Eligible(Archive archive)
        {
            if (archive == null || archive.Data.UnknownSize || archive.Data.Expanded <= 0 ||
                archive.Set.Files.Count != archive.Data.Volumes) return false;
            switch (archive.Kind.ToLowerInvariant())
            {
                case "zip": case "rar": case "rar5": case "7z": case "tar":
                    return true;
                default: return false;
            }
        }

        internal SpaceSaver(Archive archive, CancellationToken token, Action<int> progress, Action<long> commit)
        {
            original = archive;
            this.token = token; this.progress = progress; this.commit = commit;
            Job = Recovery.Plan(archive);
        }

        internal SpaceSaver(Recovery job, CancellationToken token, Action<int> progress)
        {
            Job = Recovery.Load(job.Record);
            this.token = token; this.progress = progress;
        }

        internal void Phase(string text)
        {
            previous = -1;
            if (OnPhase != null) OnPhase(text);
        }

        void Report(long position, long total)
        {
            int n = (int)Math.Min(100, position * 100.0 / total);
            if (n != previous) { previous = n; progress(n); }
        }

        byte[] Digest(Stream input, long length, Stream dest, Action<int> tick)
        {
            input.Position = 0;
            using (var hash = SHA256.Create())
            {
                while (length > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int n = input.Read(buffer, 0, (int)Math.Min(length, buffer.Length));
                    if (n == 0) throw new EndOfStreamException();
                    hash.TransformBlock(buffer, 0, n, null, 0);
                    if (dest != null) dest.Write(buffer, 0, n);
                    if (tick != null) tick(n);
                    length -= n;
                }
                hash.TransformFinalBlock(buffer, 0, 0);
                return hash.Hash;
            }
        }

        void Protect()
        {
            Phase("Checking recovery files");
            long copied = 0;
            Action<int> tick = n => { copied += n; Report(copied, packed); };
            foreach (var part in Job.Parts)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(Job.Parent, part.Name);
                string backup = Path.Combine(Job.Backup, part.Name);
                FileStream input = null;
                if (File.Exists(path))
                {
                    input = Ntfs.Lock(path);
                    sources.Add(input);
                    var id = Ntfs.FileId(input);
                    if (id != part.Identity || input.Length > part.Length)
                        throw new Problem("An original part changed. Fragment won’t modify it. Check " + part.Name);
                    released += part.Length - input.Length;
                    if (input.Length > 0) tail = sources.Count - 1;
                }
                else
                {
                    sources.Add(null);
                    released += part.Length;
                }

                var copy = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read, 131072);
                copies.Add(copy);
                if (copy.Length != part.Length || !Digest(copy, copy.Length, null, tick).SequenceEqual(part.Digest))
                    throw new Problem("The recovery copy failed verification. Restore the correct " + part.Name + " in " + Job.Backup + " before resuming.");
                if (input != null && !Digest(input, input.Length, null, null).SequenceEqual(Digest(copy, input.Length, null, null)))
                    throw new Problem("The remaining original data changed. Fragment won’t erase it. The complete archive is in " + Job.Backup);
            }
        }

        void CloseHandles()
        {
            foreach (var file in copies) file.Dispose();
            foreach (var file in sources) if (file != null) file.Dispose();
            copies.Clear(); sources.Clear();
        }

        internal string Extract(string password = null)
        {
            if (Job.Local != null) return new LocalExtraction(this, password).Run();
            packed = Job.Size;
            bool resume = original == null;

            try
            {
                {
                    Ntfs.FolderId(Job.Backup);
                    Protect();
                }
                using (var backup = Archive.Open(Job.BackupFile, password, token, progress))
                {
                    if (!Eligible(backup) || backup.Data.Expanded != Job.Expanded ||
                        !backup.Set.Files.Select(f => f.Name).SequenceEqual(Job.Parts.Select(p => p.Name), StringComparer.OrdinalIgnoreCase))
                        throw new Problem("The recovery set differs from the original files. Check the recovery folder.");
                    if (resume && backup.Data.Locked)
                    {
                        Phase("Checking password");
                        backup.Verify(password, token, progress);
                    }
                    output = Directory.Exists(Job.Working) ? Job.Working : Job.Target;
                    if (!Directory.Exists(output) || Ntfs.FolderId(output) != Job.FolderId)
                        throw new Problem("The partial output folder has moved. The complete archive is in " + Job.Backup);
                    WriteFiles(backup.Data, password, resume);
                    token.ThrowIfCancellationRequested();
                    Archive.CheckOutput(output, backup.Data.Items.Where(i => !i.Folder).ToList(), token);
                    if (output == Job.Working)
                    {
                        if (Directory.Exists(Job.Target) || File.Exists(Job.Target))
                            throw new Problem("A new item is using " + Job.Target + ". Move that item and resume.");
                        Directory.Move(output, Job.Target);
                    }
                    if (Ntfs.FolderId(Job.Target) != Job.FolderId)
                        throw new Problem("The destination changed. The recovery archive remains in " + Job.Backup);
                    foreach (var source in sources) if (source != null) Ntfs.DeleteWhenClosed(source);
                }
                CloseHandles();
                File.Delete(Job.Record);
                return Job.Target;
            }
            finally { CloseHandles(); }
        }

        // Only after the output is flushed, shorten the original volumes
        // from the end. A complete verified set remains on the other drive.
        void Checkpoint(FileStream file, bool force)
        {
            long interval = Math.Max(65536, Math.Min(16 * MiB, Job.Expanded / 10));
            if (!force && written - checkpoint < interval) return;
            if (file != null) file.Flush(true);
            token.ThrowIfCancellationRequested();
            checkpoint = written;
            long goal = (long)((decimal)packed * written / Job.Expanded);
            long delta = goal - released;
            if (delta <= 0) return;
            long amount = delta;
            for (int i = tail; i >= 0 && amount > 0; --i)
            {
                var f = sources[i];
                if (f == null || f.Length == 0) continue;
                long count = Math.Min(f.Length, amount);
                long before = Ntfs.Allocation(f);
                f.SetLength(f.Length - count);
                f.Flush(true);
                freed += Math.Max(0, before - Ntfs.Allocation(f));
                tail = f.Length == 0 ? i - 1 : i;
                released += count;
                amount -= count;
            }
            if (OnReleased != null)
                OnReleased(freed);
        }

        static uint[] MakeLookup()
        {
            var lookup = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320 : c >> 1;
                lookup[i] = c;
            }
            return lookup;
        }
        static readonly uint[] lookup = MakeLookup();

        bool Matches(Item item, FileStream file)
        {
            uint expected;
            if (file.Length != item.Length || !uint.TryParse(item.Checksum,
                System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out expected))
                return false;
            file.Position = 0;
            uint crc = 0xffffffff;
            int n;
            while ((n = file.Read(compare, 0, compare.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < n; i++) crc = (crc >> 8) ^ lookup[(crc ^ compare[i]) & 255];
            }
            return ~crc == expected;
        }

        void EnsureDirectory(string name)
        {
            if (String.IsNullOrEmpty(name)) return;
            string path = output;
            foreach (string segment in name.Split('\\'))
            {
                path = Path.Combine(path, segment);
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new Problem("Remove links from the partial output folder before resuming.");
            }
        }

        void WriteFiles(Manifest data, string password, bool resume)
        {
            var pending = new List<Item>();
            int complete = 0;
            Phase(resume ? "Checking saved files" : "Preparing files");
            foreach (var item in data.Items)
            {
                token.ThrowIfCancellationRequested();
                EnsureDirectory(item.Folder ? item.Name : Path.GetDirectoryName(item.Name));
                if (item.Folder) continue;
                string dest = Path.Combine(output, item.Name);
                if (resume && File.Exists(dest))
                {
                    bool ok;
                    using (var file = Ntfs.Lock(dest)) ok = Matches(item, file);
                    if (ok)
                    {
                        if (Job.Marked) Ntfs.Mark(dest);
                        ++complete;
                        Reused += item.Length;
                        written += item.Length;
                        Report(written, Job.Expanded);
                        continue;
                    }
                }
                pending.Add(item);
            }

            Phase("Extracting files");
            Report(written, Job.Expanded);
            Checkpoint(null, true);
            if (pending.Count == 0) return;
            string selection = null;
            try
            {
                if (complete > 0)
                {
                    selection = Path.Combine(Recovery.Catalog, Guid.NewGuid().ToString("N") + ".txt");
                    File.WriteAllLines(selection, pending.Select(f => f.SourceName), new System.Text.UTF8Encoding(false));
                }
                Engine.StreamFiles(data, selection, password, token, stream =>
                {
                    foreach (var item in pending)
                    {
                        token.ThrowIfCancellationRequested();
                        WriteEntry(item, stream, resume);
                    }
                    if (stream.ReadByte() != -1) throw new Problem("Unexpected data after the last member. Your recovery copy is intact.");
                });
            }
            finally { if (selection != null) File.Delete(selection); }
            if (written != Job.Expanded) throw new Problem("The output size did not match the archive.");
            Checkpoint(null, true);
        }

        static void ReadExact(Stream input, byte[] bytes, int count)
        {
            int pos = 0;
            while (pos < count)
            {
                int n = input.Read(bytes, pos, count - pos);
                if (n == 0) throw new Problem("The reader stopped early. Keep the recovery folder and resume.");
                pos += n;
            }
        }

        // Solid compression can require replaying an earlier block. In that
        // case compare the prefix already on disk and only append missing bytes.
        void WriteEntry(Item item, Stream stream, bool resume)
        {
            string dest = Path.Combine(output, item.Name);
            using (var hash = SHA256.Create())
            using (var file = resume && File.Exists(dest) ? Ntfs.Lock(dest) :
                new FileStream(dest, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072))
            {
                if (file.Length > item.Length) throw Changed(dest);
                long left = item.Length, prefix = file.Length;
                while (left > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(buffer.Length, left);
                    ReadExact(stream, buffer, n);
                    hash.TransformBlock(buffer, 0, n, null, 0);
                    int keep = (int)Math.Min(prefix, n);
                    if (keep > 0)
                    {
                        ReadExact(file, compare, keep);
                        for (int i = 0; i < keep; i++) if (buffer[i] != compare[i]) throw Changed(dest);
                        prefix -= keep;
                        Reused += keep;
                    }
                    if (keep < n) file.Write(buffer, keep, n - keep);
                    left -= n;
                    written += n;
                    Report(written, Job.Expanded);
                    Checkpoint(file, false);
                }
                file.Flush(true);
                hash.TransformFinalBlock(buffer, 0, 0);
                if (file.Length != item.Length || !hash.Hash.SequenceEqual(Digest(file, item.Length, null, null)) ||
                    item.Checksum.Length == 8 && !Matches(item, file))
                    throw Changed(dest);
            }
            if (Job.Marked) Ntfs.Mark(dest);
        }

        static Problem Changed(string path)
        {
            return new Problem("A saved file differs from the archive. Move it out of the partial folder, then choose Resume to recreate it.\n" + path);
        }
    }
}
