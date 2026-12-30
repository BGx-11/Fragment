using System;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace Fragment
{
    internal sealed class Problem : Exception
    {
        internal bool AskPassword;
        internal Problem(string message, bool prompt = false) : base(message)
        {
            AskPassword = prompt;
        }
    }

    internal static class Display
    {
        internal static string Bytes(long bytes)
        {
            if (bytes < 0)
                return "Unknown";
            var units = new[]
            {
                "B",
                "KB",
                "MB",
                "GB",
                "TB",
                "PB",
                "EB"
            };
            int i = 0;
            double num = bytes;
            while (num >= 1024 && i < units.Length - 1)
            {
                num /= 1024;
                i++;
            }

            return num.ToString(i == 0 ? "0" : "0.##") + " " + units[i];
        }

        internal static string Count(int n, string one, string plural)
        {
            return n.ToString("N0") + " " + (n == 1 ? one : plural);
        }
    }

    internal sealed class Item : INotifyPropertyChanged
    {
        public string Name { get; set; }

        public string FileName { get { return Path.GetFileName(Name); } }
        public string Location { get { return Path.GetDirectoryName(Name); } }
        public bool HasParent { get { return !String.IsNullOrEmpty(Location); } }
        public string Glyph
        {
            get
            {
                if (Folder) return "\uE8B7";
                switch (Path.GetExtension(Name).ToLowerInvariant())
                {
                    case ".jpg": case ".jpeg": case ".png": case ".webp": case ".svg": case ".heic": case ".gif": return "\uEB9F";
                    case ".mp3": case ".flac": case ".ogg": case ".wav": case ".m4a": return "\uE8D6";
                    case ".mp4": case ".mkv": case ".mov": case ".avi": return "\uE714";
                    case ".txt": case ".md": case ".doc": case ".docx": case ".pdf": return "\uE8A5";
                    case ".cs": case ".py": case ".js": case ".html": case ".json": case ".ts": return "\uE943";
                    default: return "\uE7C3";
                }
            }
        }
        public string Tint { get { return Glyph=="\uE8A5" ? "#E7F0F7" : Glyph=="\uEB9F" ? "#E5F3EE" : Folder ? "#FFE9D4" : "#F0EFEB"; } }
        public string Accent { get { return Glyph=="\uE8A5" ? "#426B87" : Glyph=="\uEB9F" ? "#22705B" : Folder ? "#A6450B" : "#615F58"; } }

        internal string SourceName;
        internal string Checksum;
        public long Length { get; set; }

        public string Size
        {
            get
            {
                return Folder ? "Folder" : Display.Bytes(Length);
            }
        }

        public bool Folder { get; set; }

        internal bool Encrypted;
        bool chosen = true;
        public bool Chosen
        {
            get
            {
                return chosen;
            }

            set
            {
                if (chosen == value)
                    return;
                chosen = value;
                if (PropertyChanged != null)
                    PropertyChanged(this, new PropertyChangedEventArgs("Chosen"));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class Parts
    {
        internal string First, Stem, DirectoryName;
        internal readonly List<FileInfo> Files = new List<FileInfo>();
        internal long Bytes;
        static readonly Regex numbered = new Regex(@"^(.+)\.(\d{3,8})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex rar = new Regex(@"^(.+)\.part(\d{1,8})\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex other = new Regex(@"^(.+)\.(zip|z\d{2,6}|rar|[r-z]\d\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static string Pad(int value, int places)
        {
            return value.ToString("D" + places, System.Globalization.CultureInfo.InvariantCulture);
        }

        static string TrimArchive(string s)
        {
            var stem = Regex.Replace(s, @"(?i)\.tar\.(gz|gzip|bz2|bzip2|xz|lzma|lz|zst|zstd|z|br)$", "");
            if (stem == s)
                stem = Path.GetFileNameWithoutExtension(s);
            return Clean(stem);
        }

        static string Clean(string value)
        {
            string name = value.Trim(' ', '.');
            if (name.Length == 0 || name.Length > 145 || Paths.Reserved(name))
                return "Extracted files";
            return name;
        }

        internal static Parts Resolve(string choice, CancellationToken token)
        {
            var selected = new FileInfo(Path.GetFullPath(choice));
            if (!selected.Exists)
                throw new Problem("That file is no longer available. Choose a file you can read.");
            string dir = selected.DirectoryName, name = selected.Name;
            var result = new Parts
            {
                DirectoryName = dir,
                First = selected.FullName,
                Stem = TrimArchive(name)
            };
            var m = numbered.Match(name);
            var r = rar.Match(name);
            var o = other.Match(name);
            if (m.Success || r.Success || o.Success)
            {
                var match = m.Success ? m : r.Success ? r : o;
                string prefix = match.Groups[1].Value;
                string ext = match.Groups[2].Value.ToLowerInvariant();
                bool isNum = m.Success, isRar = r.Success;
                bool zset = !isNum && !isRar && ext[0] == 'z';
                bool classic = !isNum && !isRar && !zset;
                var files = new SortedDictionary<int, FileInfo>();
                string start = isNum ? prefix + "." : isRar ? prefix + ".part" : prefix + ".";
                string primary = prefix + (zset ? ".zip" : ".rar");
                foreach (string f in Directory.EnumerateFiles(dir))
                {
                    token.ThrowIfCancellationRequested();
                    string leaf = Path.GetFileName(f);
                    if (!leaf.StartsWith(start, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string number = leaf.Substring(start.Length).ToLowerInvariant();
                    if (isRar)
                    {
                        if (!number.EndsWith(".rar"))
                            continue;
                        number = number.Substring(0, number.Length - 4);
                    }

                    int value = 0;
                    if (classic)
                    {
                        if (number.Length != 3 || number[0] < 'r' || number[0] > 'y')
                            continue;
                        int high = 100 * (number[0] - 'r');
                        if (!int.TryParse(number.Substring(1), out value) || value < 0 || !Regex.IsMatch(number.Substring(1), "^[0-9]{2}$"))
                            continue;
                        value += high + 1;
                    }
                    else
                    {
                        if (zset)
                        {
                            if (!number.StartsWith("z"))
                                continue;
                            number = number.Substring(1);
                        }

                        if (!Regex.IsMatch(number, @"^[0-9]{1,8}$") || !int.TryParse(number, out value))
                            continue;
                        if (isNum && number.Length < 3 || zset && number.Length < 2)
                            continue;
                    }

                    if (files.ContainsKey(value))
                        throw new Problem("Two parts have the same number. Keep only one set in this folder.");
                    files.Add(value, new FileInfo(f));
                }

                if (files.Count > 0)
                {
                    int first = (isRar || isNum) && files.ContainsKey(0) ? 0 : 1;
                    int width = classic ? 2 : files.First().Value.Name.Length - start.Length - (zset ? 1 : isRar ? 4 : 0);
                    Func<int, string> expected = i => classic ? prefix + "." + (char)('r' + (i - 1) / 100) + Pad((i - 1) % 100, 2) : start + (zset ? "z" : "") + Pad(i, width) + (isRar ? ".rar" : "");
                    int index = first;
                    foreach (var pair in files)
                    {
                        if (index != pair.Key || !expected(index).Equals(pair.Value.Name, StringComparison.OrdinalIgnoreCase))
                            throw Missing(expected(index));
                        if (index++ > 99999)
                            throw new Problem("This set has more than 100,000 parts.");
                        result.Files.Add(pair.Value);
                    }

                    if (classic || zset)
                    {
                        var file = new FileInfo(Path.Combine(dir, primary));
                        if (!file.Exists)
                            throw Missing(primary);
                        if (classic)
                            result.Files.Insert(0, file);
                        else
                            result.Files.Add(file);
                        result.First = file.FullName;
                    }
                    else
                        result.First = result.Files[0].FullName;
                    result.Stem = isNum && Path.HasExtension(prefix) ? TrimArchive(prefix) : Clean(prefix);
                }
            }

            if (result.Files.Count == 0)
                result.Files.Add(selected);
            foreach (var file in result.Files)
            {
                if (file.Length == 0)
                    throw new Problem(file.Name + " is empty. Get a complete copy and try again.");
                result.Bytes = checked(result.Bytes + file.Length);
            }

            return result;
        }

        static Problem Missing(string name)
        {
            return new Problem("Missing " + name + ". Put it beside the other parts and try again.");
        }

        internal void Check()
        {
            foreach (var file in Files)
            {
                var now = new FileInfo(file.FullName);
                if (!now.Exists || now.Length != file.Length || now.LastWriteTimeUtc != file.LastWriteTimeUtc)
                    throw new Problem(file.Name + " changed since you opened it. Reopen the archive.");
            }
        }
    }

    internal static class Paths
    {
        internal static bool Reserved(string s)
        {
            return Regex.IsMatch(s, @"^(CON|CONIN\$|CONOUT\$|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // Validate the exact relative paths before starting the native extractor.
        internal static string Relative(string v)
        {
            var name = v.Replace('/', '\\');
            while (name.StartsWith(".\\", StringComparison.Ordinal))
                name = name.Substring(2);
            if (name.EndsWith("\\"))
                name = name.Substring(0, name.Length - 1);
            if (name.Length == 0 || name.Length > 32700 || name.StartsWith("\\") || name.IndexOf(':') >= 0)
                throw new Problem("This archive contains an absolute or invalid path. Extraction stopped.");
            foreach (var piece in name.Split('\\'))
            {
                if (piece.Length == 0 || piece.Length > 255 || piece.EndsWith(".") || piece.EndsWith(" ") || Reserved(piece) || piece.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new Problem("This archive contains an unsafe or unsupported Windows file name. Extraction stopped.");
            }

            return name;
        }

        internal static string Unique(string parent, string stem)
        {
            string target = Path.Combine(parent, stem);
            for (int i = 2; Directory.Exists(target) || File.Exists(target); i++)
                target = Path.Combine(parent, stem + " (" + i + ")");
            return target;
        }

        internal const long ExtractionReserve = 16L * 1024 * 1024;

        internal static void Space(string directory, long needed)
        {
            string root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (root.Length != 3)
                return;
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace - ExtractionReserve < needed)
                throw new Problem("This location needs " + Display.Bytes(needed) + " plus 16 MB free. Choose a different drive.");
        }

        internal static void RemoveOwned(string dir)
        {
            if (String.IsNullOrEmpty(dir))
                return;
            var info = new DirectoryInfo(dir);
            if (!info.Exists)
                return;
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var f in info.GetFiles())
                {
                    if ((f.Attributes & FileAttributes.ReparsePoint) == 0)
                        f.IsReadOnly = false;
                    f.Delete();
                }

                foreach (var child in info.GetDirectories())
                    RemoveOwned(child.FullName);
            }

            info.Delete(false);
        }
    }

    internal sealed class Manifest
    {
        internal string Format;
        internal int Volumes = 1;
        internal readonly List<Item> Items = new List<Item>();
        internal long Expanded;
        internal bool UnknownSize, Locked;
        internal string FileName;
        internal void Add(Item item)
        {
            if (Items.Count >= 250000)
                throw new Problem("The archive exceeds the 250,000 entry preview limit.");
            if (item.Length < 0)
                UnknownSize = true;
            else
                Expanded = checked(Expanded + item.Length);
            Locked |= item.Encrypted;
            Items.Add(item);
        }

        internal static Manifest Parse(TextReader input, string source, CancellationToken token)
        {
            var data = new Manifest
            {
                FileName = source
            };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var part = new Dictionary<string, string>(StringComparer.Ordinal);
            bool entries = false;
            string line;
            while ((line = input.ReadLine()) != null)
            {
                token.ThrowIfCancellationRequested();
                if (line.Length > 65536)
                    throw new Problem("Archive entry too long.");
                if (line.StartsWith("ERROR = "))
                    throw new Problem(line.Substring(8) + ". Check that all parts are present.");
                if (!entries)
                {
                    if (line.StartsWith("Type = "))
                        data.Format = line.Substring(7);
                    int volumes;
                    if (line.StartsWith("Volumes = ") && int.TryParse(line.Substring(10), out volumes))
                        data.Volumes = Math.Max(volumes, data.Volumes);
                    if (line == "----------")
                        entries = true;
                    continue;
                }

                if (line.Length == 0)
                {
                    ReadItem(data, part, names);
                    part.Clear();
                    continue;
                }

                int sep = line.IndexOf(" = ", StringComparison.Ordinal);
                if (sep <= 0)
                    continue;
                var key = line.Substring(0, sep);
                if (part.ContainsKey(key))
                    throw new Problem("Ambiguous archive listing. Extraction stopped.");
                part[key] = line.Substring(sep + 3);
            }

            ReadItem(data, part, names);
            return data;
        }

        static void ReadItem(Manifest data, Dictionary<string, string> fields, HashSet<string> names)
        {
            if (fields.Count == 0)
                return;
            Func<string, string> get = k => fields.ContainsKey(k) ? fields[k] : "";
            string attributes = get("Attributes"), mode = get("Mode");
            if (get("Symbolic Link") != "" || get("Hard Link") != "" || get("Alternate Stream") == "+" || get("Reparse Point") != "" || mode.StartsWith("l") || Regex.IsMatch(attributes, @"(^|\s)l[rwx-]{9}") || get("Anti") == "+")
                throw new Problem("This archive includes links, streams or removal entries. Fragment only extracts ordinary files and folders.");
            bool dir = get("Folder") == "+" || attributes.StartsWith("D") || mode.StartsWith("d");
            var value = get("Path");
            if (dir && (value == "." || value == ".\\" || value == "./"))
                return;
            if (value == "")
                value = Path.GetFileNameWithoutExtension(data.FileName);
            string name = Paths.Relative(value);
            if (!names.Add(name))
                throw new Problem("Two entries use the same Windows path. Extraction stopped to prevent data loss.");
            long bytes;
            if (!long.TryParse(get("Size"), out bytes))
                bytes = -1;
            data.Add(new Item { Name = name, SourceName = value, Length = dir ? 0 : bytes, Folder = dir, Encrypted = get("Encrypted") == "+", Checksum = get("CRC") });
        }
    }
}
