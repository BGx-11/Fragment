using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Fragment
{
    // Commit from the end toward the start. This preserves the decoder's
    // starting state even for archives in which many files share one stream.
    internal sealed class LocalExtraction
    {
        const long MiB = 1048576;
        const int Page = LocalPlan.Page;
        readonly SpaceSaver ui;
        readonly Recovery job;
        readonly LocalPlan plan;
        readonly CancellationToken token;
        readonly string password;
        readonly List<FileStream> parts = new List<FileStream>();
        readonly Dictionary<string, OutputMember> names = new Dictionary<string, OutputMember>(StringComparer.OrdinalIgnoreCase);
        readonly byte[] buffer = new byte[MiB];
        string folder;
        long position, start, stop, freed;
        int previous = -1;
        bool measuring, simulating;
        OutputMember current;
        FileStream output;
        HashAlgorithm hash;
        Dictionary<string,Item> preview;
        HashSet<string> seen;

        internal LocalExtraction(SpaceSaver ui, string password)
        {
            this.ui=ui; this.password=password; token=ui.token;
            job=ui.Job; plan=job.Local;
        }

        void Phase(string text)
        {
            previous=-1;
            ui.Phase(text);
        }

        void Report(long done, long total)
        {
            int percent=(int)(100.0*done/total);
            if (percent!=previous) { previous=percent; ui.progress(percent); }
        }

        static void Require(bool valid, string reason)
        {
            if (!valid) throw new Problem(reason);
        }

        internal string Run()
        {
            var original=ui.original;
            bool resume=original==null;
            if (resume && plan.Locked && password==null && plan.Remaining>0)
                throw new Problem("Enter the password to resume.",true);
            if (!resume)
            {
                Require(SpaceSaver.Eligible(original),"Use normal extraction for this archive layout.");
                original.Set.Check();
                Require(!Recovery.Pending().Any(old=>old.Backup.Equals(job.Parent,StringComparison.OrdinalIgnoreCase) ||
                    old.Parent.Equals(job.Parent,StringComparison.OrdinalIgnoreCase) &&
                    old.Parts.Select(p=>p.Name).Intersect(job.Parts.Select(p=>p.Name), StringComparer.OrdinalIgnoreCase).Any()),
                    "These files belong to a paused job. Choose Resume.");
                plan.Locked=original.Data.Locked || password!=null;
            }
            Ntfs.Drive(job.Parent);
            try
            {
                foreach(var volume in job.Parts)
                {
                    token.ThrowIfCancellationRequested();
                    string path=Path.Combine(job.Parent,volume.Name);
                    if(resume && plan.Remaining==0 && !File.Exists(path)) { parts.Add(null); continue; }
                    if(!resume) job.Marked|=Ntfs.Downloaded(path);
                    var input=Ntfs.Lock(path,resume);
                    parts.Add(input);
                    if(!resume) volume.Identity=Ntfs.FileId(input);
                    Require(volume.Identity==Ntfs.FileId(input) && input.Length==volume.Length,
                        "An archive volume changed. Restore the original part before resuming.");
                }

                if(!resume)
                {
                    original.Set.Check();
                    Measure(original);
                    token.ThrowIfCancellationRequested();
                    ui.commit(plan.Estimate);
                    token.ThrowIfCancellationRequested();
                    Space(plan.Estimate);
                    PrepareOutput();
                }
                else
                {
                    folder=Directory.Exists(job.Working)?job.Working:job.Target;
                    CheckFolder();
                    foreach(var m in plan.Members) names.Add(m.Name,m);
                    Phase("Checking saved data");
                    VerifyOutput(plan.Remaining,plan.Hashes.Count);
                    ui.Reused=job.Expanded-plan.End(plan.Remaining,job.Expanded);
                    if(plan.Remaining>0)
                    {
                        // A crash may have interrupted an idempotent hole punch.
                        // Re-prove the unread prefix before completing the release.
                        Simulate(plan.Remaining);
                        Release(plan.Remaining,plan.Hashes.Count);
                    }
                }
                while(plan.Remaining>0)
                {
                    token.ThrowIfCancellationRequested();
                    int old=plan.Remaining, next=old-1;
                    long left=plan.End(old,job.Expanded);
                    long lower=plan.End(next,job.Expanded);
                    CheckFolder();
                    // After a forced exit, part of this interval can already be
                    // allocated. Rewriting the uncommitted interval is safe.
                    if(!resume) Space(left-lower+16*MiB);
                    Phase("Extracting section " + (plan.Hashes.Count-next) + " of " + plan.Hashes.Count);
                    Decode(lower,left,false);
                    Phase("Verifying saved files");
                    VerifyOutput(next,old);
                    if(next>0 && HasReleases(next,old)) Simulate(next);
                    token.ThrowIfCancellationRequested();
                    // A durable checkpoint always precedes any destructive write.
                    plan.Remaining=next;
                    job.Publish();
                    if(ui.OnCheckpoint!=null)ui.OnCheckpoint(next);
                    token.ThrowIfCancellationRequested();
                    if(next>0) Release(next,old);
                }

                Phase("Checking completed files");
                CheckFolder();
                VerifyOutput(0,plan.Hashes.Count);
                Archive.CheckOutput(folder,plan.Members.Where(x=>!x.Folder).Select(x=>new Item{Name=x.Name,Length=x.Length}).ToList(),token);
                token.ThrowIfCancellationRequested();
                if(folder==job.Working)
                {
                    Require(!Directory.Exists(job.Target) && !File.Exists(job.Target),"Move the new item at "+job.Target+" and resume.");
                    Directory.Move(folder,job.Target);
                    folder=job.Target;
                }
                CheckFolder();
                foreach(var input in parts) if(input!=null) Ntfs.DeleteWhenClosed(input);
                Close();
                File.Delete(job.Sidecar);
                File.Delete(job.Record);
                return job.Target;
            }
            finally { Close(); }
        }

        void Close()
        {
            foreach(var input in parts) if(input!=null) input.Dispose();
            parts.Clear();
        }

        void CheckFolder()
        {
            Require(Directory.Exists(folder) && Ntfs.FolderId(folder)==job.FolderId,
                "Restore the original partial folder before resuming. No additional data was released.");
        }

        void Space(long need)
        {
            long available=Ntfs.Drive(job.Parent).AvailableFreeSpace;
            Require(available>=need, "This archive needs about "+Display.Bytes(need)+" free on this drive. Free another "+
                Display.Bytes(Math.Max(0,need-available))+" and try again.");
        }

        // The comparison tool never takes a write handle or creates a job on disk.
        // Extraction measures again under exclusive locks before asking for consent.
        internal static long Estimate(Archive archive, string pass, CancellationToken token, Action<int> report)
        {
            Require(SpaceSaver.Eligible(archive), "This archive only supports normal extraction.");
            token.ThrowIfCancellationRequested();
            archive.Set.Check();
            Ntfs.Drive(archive.Set.DirectoryName);
            var mode = new SpaceSaver(archive, token, report, null);
            var reader = new LocalExtraction(mode, pass);
            try
            {
                foreach (var file in archive.Set.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var blocked = FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline |
                        FileAttributes.Encrypted | FileAttributes.Compressed | FileAttributes.System | FileAttributes.SparseFile;
                    Require((File.GetAttributes(file.FullName) & blocked) == 0,
                        "Space saving needs regular, writable files on a local NTFS drive.");
                    reader.parts.Add(File.OpenRead(file.FullName));
                }
                archive.Set.Check();
                reader.Measure(archive, false);
                token.ThrowIfCancellationRequested();
                return reader.plan.Estimate;
            }
            finally { reader.Close(); }
        }

        void Measure(Archive original, bool requireSpace = true)
        {
            Phase("Checking archive and measuring space");
            long reserve=64*MiB + 65536L*(original.Data.Items.Count + parts.Count);
            long headroom=Ntfs.Drive(job.Parent).AvailableFreeSpace-reserve-Math.Max(0,job.Expanded-job.Size);
            long normal=Math.Max(Page,(job.Expanded+9)/10);
            long minimum=Math.Max(Page,(job.Expanded+253)/254);
            plan.Unit=Math.Max(minimum,Math.Min(normal,headroom/2));
            plan.Unit=(plan.Unit+Page-1)/Page*Page;
            long pages=job.Parts.Sum(p=>(long)LocalPlan.Pages(p.Length));
            Require(pages<=32*MiB,"This archive is too large for the local recovery map.");
            foreach(var volume in job.Parts)
            {
                var use=new byte[LocalPlan.Pages(volume.Length)];
                for(int i=0;i<use.Length;++i) use[i]=255;
                plan.Uses.Add(use);
            }
            preview=original.Data.Items.ToDictionary(x=>x.Name,StringComparer.OrdinalIgnoreCase);
            measuring=true;
            Decode(0,job.Expanded,false);
            measuring=false;
            Require(names.Count==preview.Count,"The reader did not account for every entry. The archive is unchanged.");
            plan.Remaining=plan.Hashes.Count;
            long budget=0, reclaimed=0;
            var byBatch=new long[plan.Remaining];
            for(int i=0;i<parts.Count;i++)
            {
                var map=plan.Uses[i];
                for(int p=0;p<map.Length;++p)
                    if(map[p]<byBatch.Length && (p+1L)*Page<=parts[i].Length) byBatch[map[p]]+=Page;
            }
            for(int i=plan.Remaining-1;i>=0;i--)
            {
                budget=Math.Max(budget,job.Expanded-i*plan.Unit-reclaimed);
                reclaimed+=byBatch[i];
            }
            plan.Estimate=checked(reserve+budget+pages*3);
            if(requireSpace) Space(plan.Estimate);
        }

        void PrepareOutput()
        {
            Phase("Preparing same-drive recovery");
            folder=job.Working;
            Recovery.PrivateFolder(folder);
            job.FolderId=Ntfs.FolderId(folder);
            try
            {
                foreach(var m in plan.Members)
                {
                    token.ThrowIfCancellationRequested();
                    string file=Path.Combine(folder,m.Name);
                    Directory.CreateDirectory(m.Folder?file:Path.GetDirectoryName(file));
                    CheckParents(file);
                    if(m.Folder) m.Id=Ntfs.FolderId(file);
                    else
                    {
                        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                        {
                            Ntfs.Sparse(stream);
                            stream.SetLength(m.Length);
                            stream.Flush(true);
                            m.Id=Ntfs.FileId(stream);
                        }
                        if(job.Marked) Ntfs.Mark(file);
                    }
                }
                token.ThrowIfCancellationRequested();
                job.Publish();
            }
            catch
            {
                if(!File.Exists(job.Record) && Ntfs.FolderId(folder)==job.FolderId)
                {
                    if(File.Exists(job.Sidecar)) File.Delete(job.Sidecar);
                    Paths.RemoveOwned(folder);
                }
                throw;
            }
        }

        void CheckParents(string path)
        {
            for(string dir=Path.GetDirectoryName(path);dir!=folder;dir=Path.GetDirectoryName(dir))
                Require(!String.IsNullOrEmpty(dir) && (File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0,
                    "A partial folder was replaced by a link.");
        }

        FileStream Access(OutputMember m)
        {
            string path=Path.Combine(folder,m.Name);
            CheckParents(path);
            var file=Ntfs.Lock(path,true);
            try
            {
                Require(file.Length==m.Length && Ntfs.FileId(file)==m.Id,"A partial file was replaced. Restore it before resuming.");
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        static bool Erasable(byte use, int pending) { return use!=255 && use>=pending; }

        bool HasReleases(int next,int previousCount)
        {
            foreach(var map in plan.Uses)
                foreach(byte use in map) if(use>=next && use<previousCount)return true;
            return false;
        }

        void Simulate(int pending)
        {
            if(pending==plan.Hashes.Count)return;
            Phase("Checking that the rest can resume");
            // Simulate the exact proposed sparse image, then compare *every*
            // as-yet unwritten byte against the original stream hashes.
            Decode(0,plan.End(pending,job.Expanded),true);
        }

        void Release(int next,int old)
        {
            for(int i=0;i<parts.Count;++i)
            {
                var input=parts[i];
                var map=plan.Uses[i];
                long before=Ntfs.Allocation(input);
                bool sparse=false;
                for(int p=0;p<map.Length;)
                {
                    if(map[p]<next || map[p]>=old){++p;continue;}
                    int begin=p;
                    do {++p;} while(p<map.Length && map[p]>=next && map[p]<old);
                    if(!sparse) { Ntfs.Sparse(input); sparse=true; }
                    Ntfs.Free(input,(long)begin*Page,Math.Min(input.Length,(long)p*Page));
                }
                if(sparse) input.Flush(true);
                freed+=Math.Max(0,before-Ntfs.Allocation(input));
            }
            if(ui.OnReleased!=null)ui.OnReleased(freed);
        }

        void ReadPages(int part,long at,byte[] bytes,int count)
        {
            if(!measuring && !simulating) return;
            long now=Interlocked.Read(ref position);
            var map=plan.Uses[part];
            for(int p=(int)(at/Page); p<=(at+count-1)/Page; ++p)
            {
                if(measuring) map[p]=(byte)Math.Min(map[p],now/plan.Unit);
                if(simulating && Erasable(map[p],(int)(stop/plan.Unit)))
                {
                    int first=(int)Math.Max(0,p*(long)Page-at);
                    int end=(int)Math.Min(count,(p+1L)*Page-at);
                    Array.Clear(bytes,first,end-first);
                }
            }
        }

        void BeginMember(string name)
        {
            if(name=="." || name==".\\" || name=="./"){current=null;return;}
            name=Paths.Relative(name);
            Require(seen.Add(name),"The decoder repeated an entry.");
            if(measuring)
            {
                Item item;
                Require(preview.TryGetValue(name,out item),"The decoder and preview disagree about the file names.");
                current=new OutputMember {Name=item.Name, Offset=position, Length=item.Length, Folder=item.Folder};
                names.Add(current.Name,current);
                plan.Members.Add(current);
            }
            else
            {
                Require(names.TryGetValue(name,out current) && current.Offset==position,
                    "The decoder order changed. No new source data was released.");
            }
        }

        void EndMember()
        {
            FinishFile();
            if(current!=null) Require(position==current.Offset+current.Length,"A decoded entry has an unexpected size.");
            current=null;
        }

        void FinishFile()
        {
            if(output==null)return;
            try { output.Flush(true); }
            finally { output.Dispose(); output=null; }
        }

        void FinishHash(int index)
        {
            hash.TransformFinalBlock(buffer,0,0);
            if(measuring) plan.Hashes.Add(hash.Hash);
            else Require(plan.Hashes[index].SequenceEqual(hash.Hash),
                "A section failed verification. Keep the archive and partial folder. No new source data was released.");
            hash.Initialize();
        }

        bool Accept(byte[] data,int size)
        {
            int pos=0;
            while(pos<size)
            {
                token.ThrowIfCancellationRequested();
                int index=(int)(position/plan.Unit);
                long end=Math.Min(stop,(index+1L)*plan.Unit);
                int take=(int)Math.Min(size-pos,end-position);
                Require(take>0 && current!=null && !current.Folder && position+take<=current.Offset+current.Length,
                    "Unexpected archive data. No new source data was released.");
                hash.TransformBlock(data,pos,take,null,0);
                if(!measuring && !simulating && position>=start)
                {
                    if(output==null)
                    {
                        output=Access(current);
                        output.Position=position-current.Offset;
                    }
                    output.Write(data,pos,take);
                }
                pos+=take;
                Interlocked.Add(ref position,take);
                if(position==end) FinishHash(index);
                Report(position,stop);
                if(position==stop && stop<job.Expanded) return false;
            }
            return true;
        }

        void Decode(long from,long until,bool simulate)
        {
            position=0; start=from; stop=until; simulating=simulate;
            seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            current=null;
            var decoder=new Decoder(job,parts,password,token) {
                ReadPages=ReadPages, Start=BeginMember, Data=Accept, End=EndMember
            };
            using(hash=new SHA256Cng())
            {
                try
                {
                    decoder.Decode(plan.Kind);
                    Require(position==until,"Not enough data to resume this archive. No new source data was released.");
                }
                finally { FinishFile(); }
            }
        }

        void VerifyOutput(int from,int until)
        {
            if(from==until)return;
            long at=plan.End(from,job.Expanded);
            long limit=plan.End(until,job.Expanded), first=at;
            using(hash=new SHA256Cng())
            {
                foreach(var m in plan.Files)
                {
                    if(m.Offset+m.Length<=at)continue;
                    if(m.Offset>=limit)break;
                    using(var stream=Access(m))
                    {
                        stream.Position=at-m.Offset;
                        while(at<Math.Min(limit,m.Offset+m.Length))
                        {
                            token.ThrowIfCancellationRequested();
                            int index=(int)(at/plan.Unit);
                            long end=plan.End(index+1,job.Expanded);
                            int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,Math.Min(m.Offset+m.Length,end)-at));
                            if(n<=0) throw new EndOfStreamException();
                            hash.TransformBlock(buffer,0,n,null,0);
                            at+=n;
                            if(at==end) FinishHash(index);
                            Report(at-first,limit-first);
                        }
                    }
                }
                Require(at==limit,"The saved output is incomplete.");
            }
        }
    }
}
