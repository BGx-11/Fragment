using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.IO;
using System.Threading;
using System.Text;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace Fragment
{
    internal static class Engine
    {
        internal const string Version = "26.06";
        internal static readonly string DataDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fragment-data");
        internal static readonly string Home = Path.Combine(DataDirectory, "Engine", Version);
        static readonly UTF8Encoding UTF8 = new UTF8Encoding(false);
        static readonly object Gate = new object ();
        internal static string Install()
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Home);
                foreach (string name in new[]
                {
                    "7z.exe",
                    "7z.dll",
                    "7zip-license.txt"
                }

                )
                {
                    string path = Path.Combine(Home, name);
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                    using (var hash = SHA256.Create())
                    {
                        var expected = hash.ComputeHash(stream);
                        if (File.Exists(path))
                            using (var existing = File.OpenRead(path))
                            {
                                if (hash.ComputeHash(existing).SequenceEqual(expected))
                                    continue;
                            }

                        stream.Position = 0;
                        string newPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            using (var outFile = new FileStream(newPath, FileMode.CreateNew, FileAccess.Write))
                                stream.CopyTo(outFile);
                            if (File.Exists(path))
                                File.Replace(newPath, path, null);
                            else
                                File.Move(newPath, path);
                        }
                        finally
                        {
                            if (File.Exists(newPath))
                                File.Delete(newPath);
                        }
                    }
                }

                return Path.Combine(Home, "7z.exe");
            }
        }

        static string Quote(string arg)
        {
            if (arg.Contains("\"") || arg.Contains("\r") || arg.Contains("\n"))
                throw new Problem("Invalid file path.");
            return "\"" + arg + "\"";
        }

        static void Run(string command, string file, string password, CancellationToken token, Action<Stream> consume)
        {
            token.ThrowIfCancellationRequested();
            var opts = new ProcessStartInfo
            {
                FileName = Install(),
                WorkingDirectory = Home,
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = command + " -sccUTF-8 -scsUTF-8 -bse2 -y -mmt=2 -- " + Quote(file),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = UTF8,
                StandardOutputEncoding = UTF8
            };
            using (var child = new Process
            {
                StartInfo = opts
            }

            )
            {
                var log = new StringBuilder();
                child.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null && log.Length < 10000)
                        log.AppendLine(e.Data);
                };
                child.Start();
                Action terminate = () =>
                {
                    try
                    {
                        if (!child.HasExited)
                            child.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                    }
                };
                using (token.Register(terminate))
                {
                    try
                    {
                        child.BeginErrorReadLine();
                        // The password travels in the child's private input pipe. Never put it in
                        // process arguments, list files, logs, or application settings.
                        try
                        {
                            byte[] bytes = UTF8.GetBytes((password ?? "") + "\n");
                            try
                            {
                                child.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                                child.StandardInput.BaseStream.Flush();
                            }
                            finally
                            {
                                Array.Clear(bytes, 0, bytes.Length);
                                child.StandardInput.Close();
                            }
                        }
                        catch (IOException)
                        {
                        }

                        consume(child.StandardOutput.BaseStream);
                        child.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        string msg = log.ToString().Trim();
                        if (child.ExitCode != 0 || msg.IndexOf("ERROR:", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (Regex.IsMatch(msg, "password|encrypted", RegexOptions.IgnoreCase))
                                throw new Problem(String.IsNullOrEmpty(password) ? "Enter the archive password." : "That password didn’t work. Check it and try again.", true);
                            if (Regex.IsMatch(msg, "Unexpected end|Missing volume|Missing part", RegexOptions.IgnoreCase))
                                throw new Problem("The archive ends early. Check for a missing final part or an incomplete download.");
                            if (Regex.IsMatch(msg, "CRC|Data Error", RegexOptions.IgnoreCase))
                                throw new Problem("The data check failed. One of the files may be damaged or incomplete.");
                            if (Regex.IsMatch(msg, "space|disk full", RegexOptions.IgnoreCase))
                                throw new Problem("The destination drive ran out of free space.");
                            if (Regex.IsMatch(msg, "not implemented|unsupported method", RegexOptions.IgnoreCase))
                                throw new Problem("This compression method isn’t supported by the bundled reader.");
                            throw new Problem("Couldn’t read the archive. Check the format and make sure all parts finished downloading.");
                        }
                    }
                    finally
                    {
                        terminate();
                        child.WaitForExit();
                    }
                }
            }
        }

        internal static Manifest List(string path, string password, CancellationToken token)
        {
            Manifest items = null;
            Run("l -slt -bsp0", path, password, token, s =>
            {
                using (var reader = new StreamReader(s, UTF8))
                    items = Manifest.Parse(reader, path, token);
            });
            if (string.IsNullOrEmpty(items.Format))
                throw new Problem("This doesn’t look like a supported archive.");
            if (items.Format == "Split" && Regex.IsMatch(path, @"\.(zip|7z|rar|gz|tar|xz)\.\d+$", RegexOptions.IgnoreCase))
                throw new Problem("The archive could not be read across these parts. Check that you have the complete set.");
            return items;
        }

        internal static void StreamFiles(Manifest info, string list, string pass, CancellationToken token, Action<Stream> read)
        {
            string cmd = "x -so -bso0 -bsp0 -snl- -snh- -sns- -spd -r-";
            if (list != null)
                cmd += " -i@" + Quote(list);
            Run(cmd, info.FileName, pass, token, read);
        }

        internal static void ProcessEntries(Manifest info, string output, string list, string pass, CancellationToken token, Action<int> report)
        {
            string cmd = (output == null ? "t" : "x -snz -o" + Quote(output)) + " -bso0 -bsp1 -snl- -snh- -sns- -aos -spd -r-";
            if (list != null)
                cmd += " -i@" + Quote(list);
            long lastCheck = 0;
            Run(cmd, info.FileName, pass, token, s =>
            {
                int value = 0, last = -1;
                int c;
                while ((c = s.ReadByte()) != -1)
                {
                    if (c >= '0' && c <= '9')
                        value = Math.Min(1000, value * 10 + c - '0');
                    else
                    {
                        if (c == '%' && value >= 0 && value <= 100 && value != last)
                        {
                            report(value);
                            last = value;
                        }

                        if (output != null && info.UnknownSize && DateTime.UtcNow.Ticks - lastCheck > TimeSpan.TicksPerSecond)
                        {
                            Paths.Space(output, 0);
                            lastCheck = DateTime.UtcNow.Ticks;
                        }

                        value = 0;
                    }
                }
            });
        }
    }

    internal sealed class Archive : IDisposable
    {
        internal Parts Set;
        internal Manifest Data;
        internal string Kind;
        string cache;
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        internal static Archive Open(string selected, string password, CancellationToken token, Action<int> progress)
        {
            var archive = new Archive();
            try
            {
                archive.Set = Parts.Resolve(selected, token);
                Manifest m = Engine.List(archive.Set.First, password, token);
                archive.Kind = m.Format;
                // Unwrap only the conventional compressed TAR layer, never arbitrary nested archives.
                if (m.Items.Count == 1 && Regex.IsMatch(m.Format, @"^(gzip|bzip2|xz|zstd|z|lzma|lzma86|lzip)$", RegexOptions.IgnoreCase) && (Regex.IsMatch(archive.Set.First, @"\.(tar\.[a-z0-9]+|tgz|tbz2?|txz|tzst|tlz)(\.\d+)?$", RegexOptions.IgnoreCase) || m.Items[0].Name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)))
                {
                    archive.cache = Temp("wrapped");
                    Paths.Space(archive.cache, m.Expanded);
                    Engine.ProcessEntries(m, archive.cache, null, password, token, progress);
                    CheckOutput(archive.cache, m.Items, token);
                    string tar = Path.Combine(archive.cache, m.Items[0].Name);
                    m = Engine.List(tar, null, token);
                    if (!IgnoreCase.Equals(m.Format, "tar"))
                        throw new Problem("The inner file isn’t a readable TAR archive.");
                    archive.Kind = "tar." + archive.Kind;
                }

                archive.Set.Check();
                archive.Data = m;
                return archive;
            }
            catch
            {
                archive.Dispose();
                throw;
            }
        }

        internal static string Temp(string purpose)
        {
            return Directory.CreateDirectory(Path.Combine(Engine.DataDirectory, "Fragment-" + purpose + "-" + Guid.NewGuid().ToString("N"))).FullName;
        }

        internal void Verify(string password, CancellationToken token, Action<int> progress)
        {
            Set.Check();
            Engine.ProcessEntries(Data, null, null, password, token, progress);
            Set.Check();
        }

        internal string Extract(string directory, IList<Item> chosen, string password, CancellationToken token, Action<int> progress)
        {
            if (chosen == null || chosen.Count == 0)
                throw new Problem("Select at least one file.");
            if (!Directory.Exists(directory))
                throw new Problem("Choose an existing destination folder.");
            Set.Check();
            token.ThrowIfCancellationRequested();
            string parent = Path.GetFullPath(directory);
            Paths.Space(parent, chosen.Sum(i => Math.Max(0, i.Length)));
            string staging = Path.Combine(parent, ".fragment-" + Guid.NewGuid().ToString("N"));
            string temp = null;
            try
            {
                Directory.CreateDirectory(staging);
                string list = null;
                var files = chosen.Where(i => !i.Folder).ToList();
                if (files.Count > 0)
                {
                    if (files.Count != Data.Items.Count(i => !i.Folder))
                    {
                        temp = Temp("selection");
                        list = Path.Combine(temp, "selected.txt");
                        // Keep the exact member names for the reader, including the ./ prefix in POSIX archives.
                        File.WriteAllLines(list, files.Select(x => x.SourceName), new UTF8Encoding(false));
                    }

                    Engine.ProcessEntries(Data, staging, list, password, token, progress);
                }

                foreach (var entry in chosen.Where(i => i.Folder))
                {
                    token.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(Path.Combine(staging, entry.Name));
                }

                token.ThrowIfCancellationRequested();
                CheckOutput(staging, files, token);
                Set.Check();
                token.ThrowIfCancellationRequested();
                var target = Paths.Unique(parent, Set.Stem);
                Directory.Move(staging, target);
                staging = null;
                return target;
            }
            finally
            {
                if (temp != null)
                    Cleanup(temp);
                if (staging != null)
                    Cleanup(staging);
            }
        }

        internal static void CheckOutput(string dir, IList<Item> entries, CancellationToken token)
        {
            var expected = entries.ToDictionary(e => e.Name, IgnoreCase);
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(dir));
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var folder = stack.Pop();
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new Problem("Links aren’t supported.");
                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new Problem("Links aren’t supported.");
                    var sub = item as DirectoryInfo;
                    if (sub != null)
                    {
                        stack.Push(sub);
                        continue;
                    }

                    string name = item.FullName.Substring(dir.Length + 1);
                    Item original;
                    if (!expected.TryGetValue(name, out original) || original.Length >= 0 && original.Length != ((FileInfo)item).Length)
                        throw new Problem("The extracted files didn’t match the preview. Check the archive and try again.");
                    expected.Remove(name);
                }
            }

            if (expected.Count > 0)
                throw new Problem("One or more files couldn’t be restored. Check file names or choose a shorter destination path.");
        }

        static void Cleanup(string path)
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    Paths.RemoveOwned(path);
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(60);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(60);
                }
            }
        }

        public void Dispose()
        {
            if (cache != null)
            {
                Cleanup(cache);
                cache = null;
            }
        }
    }
}
