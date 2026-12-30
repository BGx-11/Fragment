using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Diagnostics;

namespace Fragment
{
    internal static partial class Checks
    {
        // Optional ZIP64 integration test. A deterministic stream keeps RAM bounded.
        static void LargeZip()
        {
            string file = Path.Combine(work, "zip64.zip");
            const int blocks = 4112;
            if (new DriveInfo(Path.GetPathRoot(work)).AvailableFreeSpace < 10L * 1024 * 1024 * 1024)
                throw new Exception("ZIP64 check needs 10 GB free");
            var bytes = new byte[1048576];
            new Random(226).NextBytes(bytes);
            using (var z = ZipFile.Open(file, ZipArchiveMode.Create))
            using (var stream = z.CreateEntry("test.bin", CompressionLevel.NoCompression).Open())
            {
                for (int i = 0; i < blocks; i++)
                {
                    BitConverter.GetBytes(i).CopyTo(bytes, 0);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }

            using (var a = Read(file))
            {
                Console.WriteLine("ZIP64 input " + a.Set.Bytes);
                Assert(a.Set.Bytes > UInt32.MaxValue, "ZIP64 input");
                bool approved = false;
                long returned = 0;
                int percent = 0;
                var mode = new SpaceSaver(a, none, p => percent = p, n =>
                {
                    Console.WriteLine("ZIP64 measured space budget " + Display.Bytes(n));
                    approved = true;
                    Assert(n < a.Set.Bytes / 4, "workspace under a quarter of the input");
                });
                mode.OnReleased = n =>
                {
                    percent = 100 - mode.Job.Local.Remaining * 100 / mode.Job.Local.Hashes.Count;
                    Console.WriteLine("ZIP64 "+percent+"%: "+Display.Bytes(n)+" returned");
                    returned = n;
                };
                string folder = mode.Extract();
                Assert(approved && returned > a.Set.Bytes * 0.8 && !File.Exists(file), "ZIP64 returned space");
                byte[] actual = new byte[bytes.Length];
                using (var result = File.OpenRead(Path.Combine(folder, "test.bin")))
                {
                    for (int i = 0; i < blocks; i++)
                    {
                        BitConverter.GetBytes(i).CopyTo(bytes, 0);
                        if (result.Read(actual, 0, actual.Length) != actual.Length)
                            throw new Exception("ZIP64 short read");
                        for (int k = 0; k < actual.Length; k++)
                            if (bytes[k] != actual[k])
                                throw new Exception("ZIP64 mismatch");
                    }

                    Assert(result.Position == result.Length, "ZIP64 all bytes");
                }
            }
        }

        static int InterruptChild(string id, string volume)
        {
            Guid key;
            if (!Guid.TryParseExact(id,"N",out key) || volume != Path.GetFileName(volume)) return 2;
            string parent = Path.Combine(Engine.DataDirectory,"Fragment-test-"+id);
            Recovery.Catalog = Path.Combine(parent,"job-records");
            using(var a=Read(Path.Combine(parent,"kill-test",volume)))
            {
                var mode = new SpaceSaver(a,none,ignore,n=>{});
                mode.OnReleased = n=>{
                    if (n > a.Set.Bytes / 4)
                    {
                        // A hard process exit exercises the path without disposal or exception cleanup.
                        Process.GetCurrentProcess().Kill();
                    }
                };
                mode.Extract();
            }
            return 3;
        }

        static void CrashChecks()
        {
            string id = Path.GetFileName(work).Substring("Fragment-test-".Length);
            string saved = Environment.CurrentDirectory;
            string test = Directory.CreateDirectory(Path.Combine(work,"kill-test")).FullName;
            try
            {
                Environment.CurrentDirectory=test;
                var bytes=new byte[32*1024*1024];
                new Random(982).NextBytes(bytes);
                File.WriteAllText("aaa.txt","Complete this file first.");
                File.WriteAllBytes("large.bin",bytes);
                Pack("-mx=1 -ms=on -v8m pieces.7z aaa.txt large.bin");
                string rar=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WinRAR","Rar.exe");
                if(File.Exists(rar))Pack("-s -v8m -m1 pieces-rar.rar aaa.txt large.bin",rar);
                foreach(var file in new[]{"pieces.7z.001","pieces-rar.part1.rar"}.Where(File.Exists))
                {
                    using(var child=Process.Start(new ProcessStartInfo{
                        FileName=Process.GetCurrentProcess().MainModule.FileName,UseShellExecute=false,CreateNoWindow=true,
                        Arguments="--crash-child "+id+" "+file}))
                    {
                        if(!child.WaitForExit(90000)){child.Kill();throw new Exception("crash test timed out");}
                        Assert(child.ExitCode!=0,"forced exit");
                    }
                    var job=Recovery.Pending().Single();
                    long already=job.Expanded-job.Local.End(job.Local.Remaining,job.Expanded);
                    Assert(already>0 && already<bytes.Length,"interrupted mid-file");
                    long actual=0;
                    foreach(var v in job.Parts)using(var input=File.OpenRead(Path.Combine(test,v.Name)))actual+=Ntfs.Allocation(input);
                    Assert(actual<job.Size,"physical space reclaimed");
                    var resumed=new SpaceSaver(job,none,ignore);
                    string result=resumed.Extract();
                    Assert(resumed.Reused>=already,"prior data reused");
                    Assert(File.ReadAllBytes(Path.Combine(result,"large.bin")).SequenceEqual(bytes),"large file identical");
                    Assert(File.ReadAllText(Path.Combine(result,"aaa.txt"))==File.ReadAllText("aaa.txt"),"smaller member intact");
                    Console.WriteLine(file+" resumed at "+Display.Bytes(already)+" of 32 MB, all bytes match");
                }
            }
            finally{ Environment.CurrentDirectory=saved; }
        }

        static void DecodeChecks()
        {
            foreach(string name in new[]{"single.zip","split.7z.002","split.zip.003","multi.part2.rar","spanned.z01","solid.7z","solid.rar","protected.zip","locked.7z","sample.tar"}.Where(File.Exists))
            {
                Console.WriteLine(name);
                var pass=name=="protected.zip"||name=="locked.7z"?"TEST":null;
                using(var a=Read(name,pass)){
                    var inputs=a.Set.Files.Select(f=>f.OpenRead()).ToList();
                    try{
                        var d=new Decoder(Recovery.Plan(a),inputs,pass,none);
                        long pos=0;
                        d.Start=x=>Console.Write(x+" ");
                        d.End=()=>{};
                        d.ReadPages=(i,l,b,n)=>{};
                        d.Data=(b,n)=>{pos+=n;return true;};
                        d.Decode(a.Kind);
                        Console.WriteLine(" => "+pos);
                        Assert(pos==a.Data.Expanded,"stream length");
                    }finally{foreach(var f in inputs)f.Dispose();}
                }
            }
        }

        static void RecoveryChecks()
        {
            Assert(Desk.SpaceAdvice(40, 20, 5).Contains("Neither"), "neither estimate fits");
            Assert(Desk.SpaceAdvice(40, 20, 25).Contains("less"), "only space saving fits");
            Assert(Desk.SpaceAdvice(40, 20, 50).Contains("Both"), "both estimates fit");
            Assert(Desk.SpaceAdvice(20, 40, 50).Contains("normal extraction"), "prefer normal for small archives");
            Directory.CreateDirectory(Recovery.Catalog);
            var stray = Path.Combine(Recovery.Catalog, "incomplete.job");
            File.WriteAllText(stray, "unfinished");
            Assert(!Recovery.Pending().Any() && File.Exists(stray), "skip unreadable job without deleting it");
            foreach (var name in new[]{"single.zip","split.7z.002","split.zip.003","multi.part2.rar","spanned.z01","solid.7z","solid.rar","protected.zip","locked.7z","sample.tar"}.Where(File.Exists))
            {
                string pass = name == "locked.7z" || name == "protected.zip" ? "TEST" : null;
                string dir = Path.Combine(work, "set-" + name);
                Directory.CreateDirectory(dir);
                using(var original = Read(name,pass))
                    foreach(var volume in original.Set.Files) File.Copy(volume.FullName,Path.Combine(dir,volume.Name));
                using(var a = Read(Path.Combine(dir,name),pass))
                using(var stop = new CancellationTokenSource())
                {
                    Console.WriteLine("Interrupting " + name + " (" + a.Data.Format + ", " + a.Data.Volumes + " parts)");
                    var sources = Directory.GetFiles(dir).ToDictionary(path => path, File.ReadAllBytes);
                    var estimate = LocalExtraction.Estimate(a, pass, none, ignore);
                    Assert(estimate > 0 && !Recovery.Pending().Any() &&
                        Directory.GetFileSystemEntries(dir).Length == sources.Count &&
                        sources.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)), "read-only estimate " + name);
                    bool cancelled = false;
                    try { LocalExtraction.Estimate(a, pass, new CancellationToken(true), ignore); }
                    catch (OperationCanceledException) { cancelled = true; }
                    Assert(cancelled && !Recovery.Pending().Any(), "cancel estimate " + name);
                    var mode = new SpaceSaver(a,stop.Token,ignore,
                        needed => Assert(needed == estimate, "same estimate as protected extraction " + name));
                    mode.OnCheckpoint = n=>stop.Cancel();
                    try { mode.Extract(pass); throw new Exception("Pause ignored"); }
                    catch(OperationCanceledException) {}
                    var job = Recovery.Pending().Single();
                    Assert(job.Local!=null && File.Exists(job.Record) && job.Local.Remaining<job.Local.Hashes.Count,"local checkpoint");
                    Assert(string.IsNullOrEmpty(job.Backup) && File.Exists(job.Sidecar),"no full copy");
                    if(name=="split.7z.002")
                    {
                        File.Delete(job.Record);
                        Assert(Recovery.Pending().Count==0,"no app cache");
                        job=Recovery.Import(job.Sidecar);
                        Assert(Recovery.Pending().Count==1,"recover record beside the archive");
                    }
                    if (name == "single.zip")
                    {
                        var old=File.ReadAllBytes(job.Source);
                        string dest = Path.Combine(job.Working, "src/data.bin");
                        var correct=File.ReadAllBytes(dest);
                        var corrupt=(byte[])correct.Clone();corrupt[corrupt.Length-1]^=1;
                        File.WriteAllBytes(dest,corrupt);
                        Reject(()=>new SpaceSaver(job,none,ignore).Extract(),"verification");
                        Assert(old.SequenceEqual(File.ReadAllBytes(job.Source)),"corrupt partial blocks deletion");
                        File.WriteAllBytes(dest,correct);
                    }
                    var resumed = new SpaceSaver(job,none,ignore);
                    var result = resumed.Extract(pass);
                    Assert(resumed.Reused>0,"reused bytes on resume");
                    Assert(!File.Exists(job.Record)&&!File.Exists(job.Sidecar),"job complete");
                    Assert(job.Parts.All(p=>!File.Exists(Path.Combine(dir,p.Name))),"source parts removed");
                    foreach(var f in Directory.GetFiles("src","*",SearchOption.AllDirectories))
                        Assert(File.ReadAllBytes(f).SequenceEqual(File.ReadAllBytes(Path.Combine(result,f))),"resume "+name);
                }
            }
        }

        static void Saver()
        {
            string zip = Path.Combine(work, "reuse.zip");
            File.Copy("single.zip", zip);
            using (var a = Read(zip))
            {
                try
                {
                    new SpaceSaver(a, none, ignore, n =>
                    {
                        throw new OperationCanceledException();
                    }).Extract();
                    throw new Exception("didn't cancel");
                }
                catch (OperationCanceledException)
                {
                }

                Assert(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes("single.zip")), "declining leaves ZIP intact");
                string output = new SpaceSaver(a, none, ignore, n =>
                {
                }).Extract();
                Assert(!File.Exists(zip) && File.ReadAllBytes(Path.Combine(output, "src/data.bin")).SequenceEqual(File.ReadAllBytes("src/data.bin")), "stored zip");
            }

            File.Copy("protected.zip", zip);
            using (var a = Read(zip))
                Reject(() => new SpaceSaver(a, none, ignore, n =>
                {
                }).Extract());
            Assert(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes("protected.zip")), "protected unchanged");
            string broken = Path.Combine(work, "broken.zip");
            var damaged = File.ReadAllBytes("single.zip");
            damaged[300] ^= 1;
            File.WriteAllBytes(broken, damaged);
            using (var a = Read(broken))
                Reject(() => new SpaceSaver(a, none, ignore, n =>
                {
                    throw new Exception("early commit");
                }).Extract());
            Assert(File.ReadAllBytes(broken).SequenceEqual(damaged), "corrupt unchanged");
            string big = Path.Combine(work, "large.zip");
            var random = new Random(103);
            byte[] content = new byte[72 * 1024 * 1024];
            random.NextBytes(content);
            Array.Clear(content, 16 * 1024 * 1024, 12 * 1024 * 1024);
            using (var z = ZipFile.Open(big, ZipArchiveMode.Create))
            {
                using (var outFile = z.CreateEntry("large/data.bin", CompressionLevel.Fastest).Open())
                    outFile.Write(content, 0, content.Length);
                using (var outFile = z.CreateEntry("small.txt").Open())
                    outFile.WriteByte(50);
            }

            using (var a = Read(big))
            {
                long estimated = 0, freed = 0;
                int events = 0;
                var mode = new SpaceSaver(a, none, ignore, n => estimated = n);
                mode.OnReleased = n =>
                {
                    Console.WriteLine("During extraction: " + Display.Bytes(n) + " returned");
                    if (n > freed && File.Exists(big))
                        events++;
                    freed = n;
                };
                string output = mode.Extract();
                Assert(freed >= 48 * 1024 * 1024 && events >= 2, "returned disk space before final delete");
                Assert(!File.Exists(big) && File.ReadAllBytes(Path.Combine(output, "large/data.bin")).SequenceEqual(content), "large exact bytes");
                Assert(estimated - 64 * 1024 * 1024 < content.Length, "reuse peak smaller than unpacked size");
            }
        }
    }
}
