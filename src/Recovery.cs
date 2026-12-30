using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Fragment
{
    internal sealed class Volume
    {
        internal string Name, Identity;
        internal long Length;
        internal byte[] Digest;
    }

    // Only jobs created here can authorize further changes to a source volume.
    // Version 2 records the verified suffix and the exact source ranges that
    // may be discarded. Version 1 recovery copies are still resumable.
    internal sealed class Recovery
    {
        internal static string Catalog = Path.Combine(Engine.DataDirectory, "Jobs");
        internal LocalPlan Local;
        internal string Id, Parent, Backup, First, Target, FolderId;
        internal bool Marked;
        internal long Expanded;
        internal readonly List<Volume> Parts = new List<Volume>();
        internal long Size { get { return Parts.Sum(x => x.Length); } }
        internal string Working { get { return Path.Combine(Parent, "Fragment partial " + Id); } }
        internal string Record { get { return Path.Combine(Catalog, Id + ".job"); } }
        internal string Sidecar { get { return Path.Combine(Parent, Id + ".fragment-resume"); } }
        internal string BackupFile { get { return Path.Combine(Backup, First); } }
        internal string Source { get { return Path.Combine(Parent, First); } }
        public override string ToString() { return First + "    ·    " + Display.Bytes(Size); }

        internal static Recovery Plan(Archive archive)
        {
            var set = archive.Set;
            var job = new Recovery {
                Id = Guid.NewGuid().ToString("N"), Parent = set.DirectoryName,
                First = Path.GetFileName(set.First), Expanded = archive.Data.Expanded,
                Target = Paths.Unique(set.DirectoryName, set.Stem)
            };
            job.Local = new LocalPlan { Kind = archive.Kind };
            job.Backup = "";
            foreach (var f in set.Files)
                job.Parts.Add(new Volume { Name = f.Name, Length = f.Length });
            return job;
        }

        internal static void PrivateFolder(string folder)
        {
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new Problem("The recovery folder name is already taken. Check the destination.");
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(true, false);
            rights.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(folder, rights);
            Ntfs.FolderId(folder);
        }

        internal void Publish()
        {
            Directory.CreateDirectory(Catalog);
            byte[] journal;
            using (var memory = new MemoryStream())
            using (var writer = new BinaryWriter(memory))
            {
                writer.Write(Local == null ? 1 : 2);
                writer.Write(Parent); writer.Write(Backup); writer.Write(First);
                writer.Write(Target); writer.Write(FolderId); writer.Write(Marked);
                writer.Write(Expanded); writer.Write(Parts.Count);
                foreach (var part in Parts)
                {
                    writer.Write(part.Name); writer.Write(part.Length);
                    writer.Write(part.Identity); if (Local == null) writer.Write(part.Digest);
                }
                if (Local != null) Local.Save(writer);
                writer.Flush();
                journal = ProtectedData.Protect(memory.ToArray(), Encoding.UTF8.GetBytes(Id), DataProtectionScope.CurrentUser);
            }
            if (Local != null) SaveRecord(Sidecar,journal);
            SaveRecord(Record,journal);
        }

        static void SaveRecord(string path, byte[] journal)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                file.Write(journal, 0, journal.Length);
                file.Flush(true);
            }
            Ntfs.ReplaceRecord(temp,path);
        }

        internal static Recovery Import(string path)
        {
            var saved=Load(path);
            if (saved.Local==null || !Path.GetFullPath(path).Equals(saved.Sidecar,StringComparison.OrdinalIgnoreCase))
                throw new Problem("Put the resume file beside the original archive parts.");
            var dir=Directory.Exists(saved.Working) ? saved.Working : saved.Target;
            if (!Directory.Exists(dir) || Ntfs.FolderId(dir)!=saved.FolderId)
                throw new Problem("The matching partial folder is missing.");
            if (File.Exists(saved.Record))
            {
                Recovery existing=null;
                try { existing=Load(saved.Record); }
                catch (CryptographicException) { }
                catch (InvalidDataException) { }
                if(existing!=null && existing.Local!=null && existing.Local.Remaining<=saved.Local.Remaining) return existing;
            }
            Directory.CreateDirectory(Catalog);
            SaveRecord(saved.Record, File.ReadAllBytes(path));
            return saved;
        }

        internal static Recovery Load(string record)
        {
            string id = Path.GetFileNameWithoutExtension(record);
            Guid valid;
            if (!Guid.TryParseExact(id, "N", out valid)) throw new InvalidDataException();
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(record), Encoding.UTF8.GetBytes(id), DataProtectionScope.CurrentUser);
            using (var reader = new BinaryReader(new MemoryStream(bytes)))
            {
                int version = reader.ReadInt32();
                if (version != 1 && version != 2) throw new InvalidDataException();
                var job = new Recovery {
                    Id = id, Parent = reader.ReadString(), Backup = reader.ReadString(), First = reader.ReadString(),
                    Target = reader.ReadString(), FolderId = reader.ReadString(), Marked = reader.ReadBoolean(),
                    Expanded = reader.ReadInt64()
                };
                int count = reader.ReadInt32();
                if (count < 1 || count > 100000) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                {
                    var part = new Volume { Name = reader.ReadString(), Length = reader.ReadInt64(),
                        Identity = reader.ReadString(), Digest = version == 1 ? reader.ReadBytes(32) : null };
                    if (Path.GetFileName(part.Name) != part.Name || (version == 1 && part.Digest.Length != 32))
                        throw new InvalidDataException();
                    job.Parts.Add(part);
                }
                if (version == 2) job.Local = LocalPlan.Load(reader,job);
                return job;
            }
        }

        internal static List<Recovery> Pending()
        {
            var jobs = new List<Recovery>();
            if (Directory.Exists(Catalog))
            {
                foreach (var record in Directory.EnumerateFiles(Catalog, "*.job").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    try { jobs.Add(Load(record)); }
                    catch (CryptographicException) { }
                    // Leave unreadable or newer records intact for the matching app.
                    catch (InvalidDataException) { }
                    catch (IOException) { }
                }
            }
            return jobs;
        }
    }
}
