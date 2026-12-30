using System;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Diagnostics;

namespace Fragment
{
    internal static partial class Checks
    {
        static readonly CancellationToken none = CancellationToken.None;
        static readonly Action<int> ignore = x =>
        {
        };
        static int count;
        static string work;
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new Exception("Failed: " + what);
            count++;
        }

        static void Reject(Action run, string match = null)
        {
            try
            {
                run();
            }
            catch (Problem ex)
            {
                Assert(match == null || ex.Message.Contains(match), ex.Message);
                Console.WriteLine("Rejected: " + ex.Message);
                return;
            }

            throw new Exception("Invalid input accepted: " + match);
        }

        static Archive Read(string file, string password = null)
        {
            return Archive.Open(file, password, none, ignore);
        }

        static void Pack(string args, string program = null)
        {
            using (var p = Process.Start(new ProcessStartInfo { FileName = program ?? Engine.Install(), UseShellExecute = false, Arguments = "a " + args, RedirectStandardOutput = true, CreateNoWindow = true }))
            {
                string log = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0)
                    throw new Exception(log);
            }
        }

        static void Prepare()
        {
            Directory.CreateDirectory("src/sub");
            Directory.CreateDirectory("src/empty");
            var buffer = new byte[174801];
            new Random(101).NextBytes(buffer);
            File.WriteAllBytes("src/data.bin", buffer);
            File.WriteAllText("src/sub/α & #1.txt", "Testing ✓");
            Pack("single.zip src");
            Pack("-v64k split.zip src");
            Pack("-v64k split.7z src");
            Pack("-pTEST -mhe=on locked.7z src");
            Pack("-pTEST protected.zip src");
            Pack("-pshíp月42 -mhe=on unicode.7z src");
            Pack("sample.tar src");
            Pack("sample.tar.gz sample.tar");
            Pack("sample.tar.xz sample.tar");
            Pack("sample.tar.bz2 sample.tar");
            Pack("data.bin.gz src/data.bin");
            string rar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "Rar.exe");
            if (File.Exists(rar))
                Pack("-r -ma5 -v64k -m0 multi.rar src", rar);
            Directory.CreateDirectory("bad");
            File.Copy("split.7z.001", "bad/split.7z.001");
            File.Copy("split.7z.002", "bad/split.7z.002");
            if (File.Exists("multi.part3.rar"))
            {
                File.Copy("multi.part1.rar", "bad/multi.part1.rar");
                File.Copy("multi.part2.rar", "bad/multi.part2.rar");
            }
        }

        static void Test()
        {
            string[] archives =
            {
                "single.zip",
                "split.7z.002",
                "split.zip.003",
                "sample.tar",
                "sample.tar.gz",
                "sample.tar.bz2",
                "sample.tar.xz",
                "protected.zip",
                "locked.7z"
            };
            foreach (string name in archives.Concat(new[] { "multi.part2.rar", "spanned.z01" }.Where(File.Exists)))
            {
                string pass = name.Contains("locked") || name.Contains("protected") ? "TEST" : null;
                using (var a = Read(name, pass))
                {
                    Console.WriteLine(name + " => " + a.Kind + " [" + a.Set.Files.Count + "]");
                    Assert(a.Data.Items.Count(x => !x.Folder) == 2, "file count");
                    a.Verify(pass, none, ignore);
                    string target = a.Extract(work, a.Data.Items, pass, none, ignore);
                    Assert(Directory.Exists(Path.Combine(target, "src/empty")), "empty folder");
                    foreach (string f in Directory.GetFiles("src", "*", SearchOption.AllDirectories))
                        Assert(File.ReadAllBytes(f).SequenceEqual(File.ReadAllBytes(Path.Combine(target, f))), "contents " + f);
                    string one = a.Extract(work, a.Data.Items.Where(x => x.Name.EndsWith(".txt")).ToList(), pass, none, ignore);
                    Assert(one != target && Directory.GetFiles(one, "*", SearchOption.AllDirectories).Length == 1, "one file only");
                    Assert(File.Exists(Path.Combine(target, "src/data.bin")), "existing output retained");
                }
            }

            using (var a = Read("data.bin.gz"))
            {
                var folder = a.Extract(work, a.Data.Items, null, none, ignore);
                Assert(File.ReadAllBytes(Path.Combine(folder, "data.bin")).SequenceEqual(File.ReadAllBytes("src/data.bin")), "gzip");
            }

            Reject(() => Read("bad/split.7z.001"));
            if (File.Exists("bad/multi.part1.rar"))
                Reject(() => Read("bad/multi.part1.rar"), "multi.part3.rar");
            using (var a = Read("unicode.7z", "shíp月42"))
            {
                a.Verify("shíp月42", none, ignore);
                Assert(a.Data.Items.Count > 0, "non-ASCII password");
            }

            if (File.Exists("native.tgz"))
                using (var a = Read("native.tgz"))
                {
                    var folder = a.Extract(work, a.Data.Items.Where(x => x.Name.Contains(".bin")).ToList(), null, none, ignore);
                    Assert(File.Exists(Path.Combine(folder, "data.bin")), "tar ./ prefix");
                }

            if (File.Exists("windows.zip"))
                using (var a = Read("windows.zip"))
                {
                    var folder = a.Extract(work, a.Data.Items, null, none, ignore);
                    Console.WriteLine("Zone check: " + folder);
                    using (var p = Process.Start(new ProcessStartInfo { FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), Arguments = "-NoProfile -NonInteractive -Command \"if ((Get-Content -LiteralPath '.\\src\\data.bin' -Stream Zone.Identifier) -notcontains 'ZoneId=3') {exit 1}\"", UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder }))
                    {
                        p.WaitForExit();
                        Assert(p.ExitCode == 0, "zone marker");
                    }
                }

            Reject(() => Read("locked.7z", "wrong"), "password");
            using (var a = Read("protected.zip"))
            {
                Assert(a.Data.Locked, "encrypted");
                Reject(() => a.Extract(work, a.Data.Items, "wrong", none, ignore), "password");
            }

            string gap = Directory.CreateDirectory(Path.Combine(work, "gap")).FullName;
            foreach (var part in new[]
            {
                "split.zip.001",
                "split.zip.003"
            }

            )
                File.Copy(part, Path.Combine(gap, part));
            Reject(() => Read(Path.Combine(gap, "split.zip.003")), "split.zip.002");
            var bad = File.ReadAllBytes("single.zip");
            bad[300] ^= 1;
            string corrupt = Path.Combine(work, "corrupt.zip");
            File.WriteAllBytes(corrupt, bad);
            using (var a = Read(corrupt))
            {
                Reject(() => a.Verify(null, none, ignore));
                Reject(() => a.Extract(work, a.Data.Items, null, none, ignore));
                File.AppendAllText(corrupt, "modified");
                Reject(() => a.Verify(null, none, ignore), "changed");
            }

            string suspicious = Path.Combine(work, "unsafe.zip");
            using (var z = ZipFile.Open(suspicious, ZipArchiveMode.Create))
                z.CreateEntry("../outside.dat");
            Reject(() => Read(suspicious));
            foreach (var p in new[]
            {
                "..\\escape",
                "/abs",
                "name:stream",
                "CON.txt",
                "C:/file",
                "aux ",
                ".\\dir\\..\\item"
            }

            )
                Reject(() => Paths.Relative(p));
            using (var a = Read("single.zip"))
            {
                try
                {
                    a.Extract(work, a.Data.Items, null, new CancellationToken(true), ignore);
                    throw new Exception("cancel failed");
                }
                catch (OperationCanceledException)
                {
                    count++;
                }
            }

            using (var a = Read("sample.tar.bz2"))
            {
                using (var cts = new CancellationTokenSource())
                {
                    try
                    {
                        a.Extract(work, a.Data.Items, null, cts.Token, p => cts.Cancel());
                        throw new Exception("live cancellation failed");
                    }
                    catch (OperationCanceledException)
                    {
                        count++;
                    }
                }
            }

            Assert(Directory.GetDirectories(work, ".fragment-*").Length == 0, "cleanup");
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 3 && args[0] == "--crash-child") return InterruptChild(args[1], args[2]);
            string old = Environment.CurrentDirectory;
            work = Archive.Temp("test");
            Recovery.Catalog = Path.Combine(work, "job-records");
            ZipPasswords.Root = Path.Combine(work, "password-test");
            try
            {
                if (args.Length == 1 && args[0] == "--interrupt")
                {
                    CrashChecks();
                    Console.WriteLine(count+" shutdown checks passed");
                    return 0;
                }
                if (args.Length == 1 && args[0] == "--zip64")
                {
                    LargeZip();
                    Console.WriteLine(count + " ZIP64 checks passed");
                    return 0;
                }

                // Run against the shipping ZIP using only disposable test archives.
                bool release = args.Length == 3 && args[0] == "--release";
                if (release)
                {
                    args[1] = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                    args[2] = Path.GetFullPath(args[2]);
                }
                if (args.Length == 0 || release)
                {
                    Environment.CurrentDirectory = work;
                    Prepare();
                }
                else
                    Environment.CurrentDirectory = Path.GetFullPath(args[0]);
                if(args.Length==2&&args[1]=="--decoder"){DecodeChecks();return 0;}
                if (args.Length == 3 && args[2] == "--ui")
                {
                    WindowChecks(args[1]);
                    Console.WriteLine(count + " UI checks passed");
                    return 0;
                }
                Saver();
                RecoveryChecks();
                WindowChecks(args.Length > 1 ? args[1] : null);
                Test();
                if (args.Length > 2)
                    using (var a = Read(args[2]))
                    {
                        a.Verify(null, none, ignore);
                        Assert(a.Data.Items.Count == 3, "only expected release files");
                        var output = a.Extract(work, a.Data.Items, null, none, ignore);
                        foreach (var name in new[]
                        {
                            "Fragment.exe",
                            "7zip-license.txt",
                            "README.md"
                        }

                        )
                        {
                            Assert(File.ReadAllBytes(Path.Combine(output, name)).SequenceEqual(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(args[2]), name))), "packaged " + name);
                        }
                    }

                Console.WriteLine(count + " checks passed");
                return 0;
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                return 1;
            }
            finally
            {
                Environment.CurrentDirectory = old;
                Paths.RemoveOwned(work);
            }
        }
    }
}
