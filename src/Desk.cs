using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using Microsoft.Win32;

[assembly: AssemblyTitle("Fragment")]
[assembly: AssemblyDescription("Offline archive extractor")]
[assembly: AssemblyProduct("Fragment")]
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: AssemblyFileVersion("1.5.0.0")]
[assembly: AssemblyInformationalVersion("1.5.0")]
[assembly: AssemblyCompany("Devansh Agarwal (BGx)")]
namespace Fragment
{
    internal sealed partial class Desk
    {
        internal readonly Window Window;
        internal bool Busy
        {
            get
            {
                return job != null;
            }
        }

        CancellationTokenSource job;
        Archive archive;
        List<Item> rows = new List<Item>(), visible = new List<Item>();
        bool bulk, quitting;
        Action approve;
        int selected, shownChosen, unknown;
        long bytes;
        string destination, secret;
        Action<string> confirm;
        Action dismiss;
        T Get<T>(string name)
            where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        Button Btn(string name)
        {
            return Get<Button>(name);
        }

        TextBlock Label(string name)
        {
            return Get<TextBlock>(name);
        }

        void Show(string name, bool value)
        {
            Get<FrameworkElement>(name).Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        void Click(string name, Action run)
        {
            Btn(name).Click += (s, e) => run();
        }

        bool Dialog
        {
            get
            {
                return Get<Border>("Veil").Visibility == Visibility.Visible;
            }
        }

        bool Prompting
        {
            get
            {
                return Get<StackPanel>("PasswordPanel").Visibility == Visibility.Visible;
            }
        }

        TextBox Search
        {
            get
            {
                return Get<TextBox>("Search");
            }
        }

        string Parent
        {
            get
            {
                return destination ?? (archive == null ? null : archive.Set.DirectoryName);
            }
        }

        internal Desk()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream("Window.xaml"))
                Window = (Window)XamlReader.Load(stream);
            using (var stream = assembly.GetManifestResourceStream("Fragment.ico"))
            {
                var icon = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Window.Icon = icon.Frames.Last();
                Get<Image>("Logo").Source = icon.Frames[4];
            }

            SetupPreview();
            SetupGroups();
            SetupPasswords();
            SetupHome();
            Click("Resume", () => OfferResume());
            Click("OpenBackup", () => Folder(recoveryFolder));
            RefreshJobs();
            Click("Minimize", () => Window.WindowState = WindowState.Minimized);
            Click("Maximize", () => Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            Click("Exit", Window.Close);
            Window.StateChanged += (s, e) =>
            {
                var max = Window.WindowState == WindowState.Maximized;
                Btn("Maximize").Content = max ? "\uE923" : "\uE922";
                Get<Grid>("Root").Margin = max ? new Thickness(SystemParameters.ResizeFrameVerticalBorderWidth + 4) : new Thickness(0);
            };
            Click("Browse", () => Browse());
            Click("Another", () => Browse());
            Click("Change", () =>
            {
                try
                {
                    string folder = FolderPicker.Choose(new WindowInteropHelper(Window).Handle);
                    if (folder != null)
                    {
                        destination = folder;
                        UpdatePath();
                    }
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
            });
            Click("Reset", () =>
            {
                destination = null;
                UpdatePath();
            });
            Click("Extract", () => ProcessArchive(true));
            Get<CheckBox>("SaveSpace").Click += (s, e) => UpdateCount();
            Click("Verify", () => ProcessArchive(false));
            Click("Help", Help);
            Click("Volumes", Volumes);
            Click("Confirm", Submit);
            var consent = Get<CheckBox>("AllowRemoval");
            consent.Checked += (s, e) => Btn("Confirm").IsEnabled = true;
            consent.Unchecked += (s, e) => Btn("Confirm").IsEnabled = false;
            Click("Back", Cancel);
            Click("License", () =>
            {
                try
                {
                    Engine.Install();
                    Process.Start(new ProcessStartInfo { FileName = Path.Combine(Environment.SystemDirectory, "notepad.exe"), Arguments = "\"" + Path.Combine(Engine.Home, "7zip-license.txt") + "\"", UseShellExecute = false });
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
            });
            Click("Clear", () =>
            {
                Search.Clear();
                Search.Focus();
            });
            Click("Matches", () =>
            {
                if (shownChosen == visible.Count && selected == visible.Count) return;
                RememberSelection(null);
                var chosen = new HashSet<Item>(visible);
                bulk = true;
                foreach (var row in rows)
                    row.Chosen = chosen.Contains(row);
                bulk = false;
                Summary();
            });
            Search.TextChanged += (s, e) => { if (!syncingGroups) Filter(); };
            Get<CheckBox>("All").Click += (s, e) => SelectVisible(shownChosen != visible.Count);
            Window.PreviewDragOver += (s, e) =>
            {
                bool accept = !Dialog && e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
                if (accept)
                {
                    var sheet = Get<Border>("Hover");
                    if (sheet.Visibility != Visibility.Visible)
                        BeginDrop(e.Data.GetData(DataFormats.FileDrop) as string[]);
                    HighlightDrop(DropTarget(e.GetPosition(sheet)));
                }
                else Show("Hover", false);
                e.Handled = true;
            };
            Window.DragLeave += (s, e) => Show("Hover", false);
            Window.PreviewDrop += (s, e) =>
            {
                var sheet = Get<Border>("Hover");
                var action = sheet.IsVisible ? DropTarget(e.GetPosition(sheet)) : HomeAction.Preview;
                Show("Hover", false);
                e.Handled = true;
                if (!Dialog && e.Data.GetDataPresent(DataFormats.FileDrop))
                    Open((string[])e.Data.GetData(DataFormats.FileDrop), null, action);
            };
            Window.PreviewKeyDown += Keys;
            Window.Closing += (s, e) =>
            {
                if (Busy)
                {
                    e.Cancel = true;
                    quitting = true;
                    Cancel();
                }
                else
                {
                    Clear();
                    Get<PasswordBox>("Password").Clear();
                }
            };
            Window.Loaded += (s, e) =>
            {
                Btn("Browse").Focus();
                AnimateLayers(68, 0, 580);
            };
            Window.SizeChanged += (s, e) =>
            {
                bool compact = Window.ActualWidth < 825;
                Get<StackPanel>("Intro").Margin = new Thickness(compact ? 30 : 50,0,0,6);
                Label("DropTitle").FontSize = compact ? 31 : Window.ActualWidth > 1030 ? 49 : 41;
                Label("DropCopy").FontSize = compact ? 15 : 16;
                Get<Border>("SearchBox").Width = compact ? 177 : 228;
            };
        }

        void Keys(object sender, KeyEventArgs e)
        {
            if (Dialog)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Cancel();
                }
                else if (e.Key == Key.Enter && Prompting && Get<PasswordBox>("Password").IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    Submit();
                }

                return;
            }

            if (SelectionKey(e.Key)) { e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.T || e.Key == Key.D || e.Key == Key.R))
            {
                e.Handled = true;
                if (e.Key == Key.R) OpenJob();
                else if (archive == null) Browse(e.Key == Key.T ? HomeAction.Test : HomeAction.Space);
                else if (e.Key == Key.T) ProcessArchive(false);
                else StorageDetails();
            }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !Search.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                PasteFiles();
            }
            else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Browse();
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && archive != null)
            {
                e.Handled = true;
                Search.Focus();
                Search.SelectAll();
            }
            else if (e.Key == Key.F1)
            {
                e.Handled = true;
                Help();
            }
            else if (e.Key == Key.Escape && archive != null)
            {
                e.Handled = true;
                if (Search.Text.Length > 0)
                    Search.Clear();
                else if (selectedOnly || group != null) ResetView(false);
                else
                {
                    Clear();
                    Btn("Browse").Focus();
                }
            }
        }

        void Browse(HomeAction action = HomeAction.Preview)
        {
            var picker = new OpenFileDialog
            {
                Title = action == HomeAction.Test ? "Choose an archive to test" :
                    action == HomeAction.Space ? "Choose an archive to check space" : "Open an archive or any part",
                Multiselect = true,
                CheckFileExists = true,
                Filter = "All files (*.*)|*.*|Common archives|*.zip;*.7z;*.rar;*.tar;*.gz;*.xz;*.bz2;*.tgz;*.iso;*.zst;*.001;*.z01;*.r00"
            };
            if (picker.ShowDialog(Window) == true)
                Open(picker.FileNames, null, action);
        }

        void Clear()
        {
            foreach (var row in rows)
                row.PropertyChanged -= Selected;
            rows.Clear();
            visible = rows;
            selectedOnly = false;
            group = null;
            rangeStart = null;
            lastChange = null;
            lastSelection = null;
            ShowUndo();
            syncingGroups = true;
            Get<ListBox>("Groups").ItemsSource = null;
            syncingGroups = false;
            sortMode = 0;
            Get<ListBox>("Entries").ItemsSource = null;
            if (archive != null)
                archive.Dispose();
            archive = null;
            secret = null;
            openKey = null;
            Window.Title = "Fragment";
            Search.Clear();
            Show("Preview", false);
            Show("Start", true);
            UpdatePath();
        }

        void UpdatePath()
        {
            string path = Parent;
            if (archive != null)
                path = Paths.Unique(path, archive.Set.Stem);
            else if (path != null)
                path = path.TrimEnd('\\') + @"\  +  new folder";
            Label("Destination").ToolTip = path;
            FitDestination();
            Show("Reset", destination != null);
            DriveDetails();
            if (archive != null)
                UpdateCount();
        }

        void SetArchive(Archive value, string password)
        {
            Clear();
            archive = value;
            secret = password;
            Get<CheckBox>("SaveSpace").IsChecked = false;
            var set = value.Set;
            RememberArchive(set.First);
            var data = value.Data;
            Window.Title = "Fragment  ·  " + Path.GetFileName(set.First);
            Label("Title").Text = Path.GetFileName(set.First);
            Label("Title").ToolTip = set.First;
            var kind = value.Kind.ToUpperInvariant().Replace("RAR5", "RAR").Replace(".GZIP", ".GZ").Replace(".BZIP2", ".BZ2");
            var count = Display.Count(data.Items.Count(i => !i.Folder), "file", "files");
            Label("Summary").ToolTip = kind + "    ·    " + Display.Bytes(set.Bytes) + " packed" + (data.UnknownSize ? "" : "    ·    " + Display.Bytes(data.Expanded) + " unpacked") + "    ·    " + count;
            compactSummary = kind + "  ·  " + Display.Bytes(set.Bytes) + (data.UnknownSize ? "" : " → " + Display.Bytes(data.Expanded)) + "  ·  " + count;
            FitSummary();
            UpdateLock();
            Show("Volumes", set.Files.Count > 1);
            Btn("Volumes").Content = Display.Count(set.Files.Count, "part", "parts");
            rows = data.Items.Where(x => !x.Folder).ToList();
            if (rows.Count == 0)
                rows = data.Items.ToList();
            foreach (var row in rows)
                row.PropertyChanged += Selected;
            BuildGroups();
            Show("Start", false);
            Show("Preview", true);
            UpdatePath();
            Summary();
            Filter();
            Btn("Extract").Focus();
        }

        void Selected(object sender, PropertyChangedEventArgs e)
        {
            var item = (Item)sender;
            int step = item.Chosen ? 1 : -1;
            selected += step;
            if (item.Length < 0)
                unknown += step;
            else
                bytes += item.Length * step;
            if (!bulk)
            {
                RememberSelection(item);
                shownChosen += step;
                if (selectedOnly) Window.Dispatcher.BeginInvoke(new Action(Filter));
                else UpdateCount();
            }
        }

        void Summary()
        {
            selected = unknown = shownChosen = 0;
            bytes = 0;
            foreach (var row in rows.Where(x => x.Chosen))
            {
                selected++;
                if (row.Length < 0)
                    unknown++;
                else
                    bytes += row.Length;
            }

            shownChosen = visible.Count(x => x.Chosen);
            UpdateCount();
        }

        void Filter()
        {
            if (archive == null)
                return;
            rangeStart = null;
            SetFilter();
        }

        void UpdateCount()
        {
            bool all = selected == rows.Count;
            bool supported = SpaceSaver.Eligible(archive);
            Show("SaverRow", supported);
            var saver = Get<CheckBox>("SaveSpace");
            saver.IsEnabled = supported && all && destination == null;
            if (!saver.IsEnabled)
                saver.IsChecked = false;
            Label("SpaceHint").Text = !all ? "Requires every file" : destination != null ? "Reset the folder to enable" :
                saver.IsChecked == true ? "Deletes original after confirmation" : "Original kept";
            Label("SpaceHint").Foreground = (System.Windows.Media.Brush)Window.FindResource(saver.IsChecked == true ? "Caution" : "Muted");
            Btn("SpaceCheck").IsEnabled = selected > 0;
            var check = Get<CheckBox>("All");
            check.IsEnabled = visible.Count > 0;
            check.IsChecked = shownChosen == 0 ? false : shownChosen == visible.Count ? (bool? )true : null;
            check.Content = HasFilter || selectedOnly ? "Select visible" : "Select all";
            int hidden = Math.Max(0, selected - shownChosen);
            Show("FilterBar", HasFilter || selectedOnly);
            Label("FilterCount").Text = Display.Count(visible.Count, "file shown", "files shown") +
                (hidden > 0 ? "   ·   " + hidden.ToString("N0") + " selected outside this view" : "");
            Label("FilterCount").ToolTip = Label("FilterCount").Text;
            Show("Matches", HasFilter && !selectedOnly && visible.Count > 0);
            Btn("Matches").IsEnabled = hidden > 0 || shownChosen != visible.Count;
            Btn("Extract").IsEnabled = selected > 0 && shownChosen > 0;
            Btn("Extract").ToolTip = hidden > 0 ? "Includes " + Display.Count(hidden, "selected file", "selected files") + " outside this view. Choose Show all to review." : null;
            Show("SpaceCheck", saver.IsChecked != true);
            Btn("Extract").Content = saver.IsChecked == true ? "Check space" :
                hidden > 0 ? "Extract " + Display.Count(selected, "file", "files") : all ? "Extract all" : "Extract selected";
            Label("Count").Text = selected.ToString("N0") + " of " + rows.Count.ToString("N0") + " selected" + (unknown == 0 && selected > 0 ? "   ·   " + Display.Bytes(bytes) : "");
        }

        void Popup(string title, string body, string ok = "Done", Action<string> next = null, string back = null, Action close = null)
        {
            Show("Veil", true);
            ResetPasswordUi();
            DialogStyle(title);
            Btn("Passwords").IsEnabled = false;
            Btn("Recent").IsEnabled = false;
            Show("StoragePlan", false);
            Show("ForgetSecret", false);
            Btn("Help").IsEnabled = false;
            Get<Grid>("Body").IsEnabled = false;
            Label("Message").Text = title;
            Label("Detail").Text = body;
            Get<ScrollViewer>("DetailBox").ScrollToHome();
            Get<ScrollViewer>("DetailBox").MaxHeight = 220;
            Show("License", false);
            Show("OpenBackup", false);
            Btn("Resume").IsEnabled = false;
            Activity(Busy);
            Show("PartsList", false);
            Show("Confirm", ok != null);
            Show("Back", back != null);
            Btn("Confirm").Content = ok;
            Btn("Back").Content = back;
            Btn("Back").IsEnabled = true;
            confirm = next;
            dismiss = close;
            (ok != null ? Btn("Confirm") : Btn("Back")).Focus();
        }

        void Hide()
        {
            approve = null;
            Show("AllowRemoval", false);
            Get<CheckBox>("AllowRemoval").IsChecked = false;
            ResetPasswordUi();
            Btn("Passwords").IsEnabled = true;
            Btn("Recent").IsEnabled = true;
            Show("StoragePlan", false);
            Activity(false);
            Btn("Exit").IsEnabled = true;
            confirm = null;
            dismiss = null;
            Show("Veil", false);
            Btn("Help").IsEnabled = true;
            Btn("Resume").IsEnabled = true;
            Get<Grid>("Body").IsEnabled = true;
            (archive == null ? Btn("Browse") : Btn("Extract")).Focus();
        }

        void Submit()
        {
            if (approve != null)
            {
                if (Get<CheckBox>("AllowRemoval").IsChecked != true) return;
                var yes = approve;
                approve = null;
                yes();
                return;
            }

            if (Busy)
                return;
            string pwd = Get<PasswordBox>("Password").Password;
            if (Prompting && pwd.Length == 0)
            {
                Get<PasswordBox>("Password").Focus();
                return;
            }

            bool remember = Get<CheckBox>("Remember").IsChecked == true;
            var unlock = zipSubmit;
            var action = confirm;
            Hide();
            if (unlock != null) unlock(pwd, remember);
            else if (action != null)
                action(pwd);
        }

        void Cancel()
        {
            if (!Dialog)
                return;
            if (Busy)
            {
                approve = null;
                Show("Confirm", false);
                Label("Message").Text = active != null && File.Exists(active.Record) ? "Pausing…" : "Cancelling…";
                Btn("Back").IsEnabled = false;
                job.Cancel();
                return;
            }

            var close = dismiss;
            Hide();
            if (close != null)
                close();
        }

        void Ask(string why, Action<string> resume)
        {
            Popup("Password required", why, "Continue", resume, "Cancel");
            BeginPasswordEntry(false);
            Get<PasswordBox>("Password").Focus();
        }

        void Help()
        {
            Popup("Formats & shortcuts",
                "Fragment 1.5.0  ·  7-Zip " + Engine.Version + "\n" +
                "ZIP, 7z, RAR, TAR, GZ, XZ, BZ2, ISO, CAB and more.\n\n" +
                "Keep split downloads together with their original names. You can open any part, including .7z.002, .zip.003, .part2.rar, .r00 or .z01.\n\n" +
                "Ctrl+O    Open an archive\nCtrl+V    Paste from File Explorer\n" +
                "Ctrl+T    Test an archive\nCtrl+D    Check space\nCtrl+R    Resume a job\n" +
                "Ctrl+F    Search names or types like *.jpg;*.png\nCtrl+Z / Ctrl+Y    Undo or redo a file selection\nEsc         Cancel, clear filters or close the archive\n\n" +
                "Shift-click    Apply the last check or uncheck to a range\nCtrl+A / Ctrl+Shift+A    Select or clear visible files\n\n" +
                "Only matches selects just the files shown. Use Selected to review everything you checked.\n\n" +
                "Recent lists only this session’s files. Comparing modes never changes the archive. Extract & delete permanently removes data. Keep the checkpoint and all parts in place to resume.");
            Show("License", true);
        }

        void Volumes()
        {
            var parts = archive.Set;
            Popup(Display.Count(parts.Files.Count, "part found", "parts found"), Display.Bytes(parts.Bytes) + " total in " + parts.DirectoryName);
            Get<ListBox>("PartsList").ItemsSource = parts.Files.Select(f => f.Name + "     ·     " + Display.Bytes(f.Length)).ToList();
            Show("PartsList", true);
        }

        void Error(Exception ex, bool canResume = false)
        {
            string message = ex is Problem ? ex.Message : ex is UnauthorizedAccessException ? "Access denied. Check permissions or select another folder." : ex is PathTooLongException ? "A path is too long. Try a shorter folder path." : ex is IOException ? "Windows couldn’t read or write a file. Check free space and permissions.\n" + ex.Message : "Couldn’t finish this operation. " + ex.Message;
            string title = message.StartsWith("Missing ") ? "Missing archive part" :
                ex is UnauthorizedAccessException ? "Access denied" :
                message.Contains("free space") || message.Contains("free on ") ? "Check disk space" :
                message.Contains("data check") ? "Archive check failed" : "Couldn’t finish";
            if (message.Length > 420) message = message.Substring(0, 417) + "…";
            if (canResume)
                message += "\n\nKeep all archive parts, the partial folder and the resume file. After fixing the problem, choose Resume to retry from the saved checkpoint.";
            Popup(title, message, "Close");
        }

        async Task Run<T>(string title, string details, Func<CancellationToken, Action<int>, T> work, Action<T> done, Action<string> retry, Action<string> passwordError = null)
        {
            if (Busy)
                return;
            active = null;
            phase = title;
            var running = job = new CancellationTokenSource();
            var bar = Get<ProgressBar>("Progress");
            bar.Value = 0;
            bar.IsIndeterminate = true;
            Popup(title, details, null, null, "Cancel");
            int last = -1;
            Action<int> progress = n =>
            {
                if (n == last)
                    return;
                last = n;
                Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (running != job || running.IsCancellationRequested || approve != null)
                        return;
                    bar.IsIndeterminate = false;
                    bar.Value = n;
                    Label("Message").Text = phase;
                    Label("Percent").Text = n + "%";
                }));
            };
            try
            {
                var result = await Task.Run(() => work(running.Token, progress));
                job = null;
                Hide();
                done(result);
            }
            catch (Exception ex)
            {
                job = null;
                Hide();
                bool retained = active != null && File.Exists(active.Record);
                if (retained) Clear();
                if (retained && running.IsCancellationRequested && !quitting)
                    Popup("Extraction paused", active.Local != null
                        ? "Choose Resume to continue from the last verified section. Keep the archive parts, the .fragment-resume file and the partial folder in place."
                        : "Choose Resume to continue. Keep your recovery copy in\n" + active.Backup);
                if (!running.IsCancellationRequested)
                {
                    var issue = ex as Problem;
                    if (passwordError != null && issue != null && issue.AskPassword)
                        passwordError(issue.Message);
                    else if (issue != null && issue.AskPassword)
                        Ask(issue.Message, retry);
                    else
                        Error(ex, retained && active.Local != null);
                }
            }
            finally
            {
                active = null;
                RefreshJobs();
                running.Dispose();
                if (quitting)
                    Window.Close();
            }
        }

        internal async void Open(string[] names, string pass = null, HomeAction action = HomeAction.Preview)
        {
            if (names == null || names.Length == 0 || Busy)
                return;
            if(names.Length==1 && names[0].EndsWith(".fragment-resume",StringComparison.OrdinalIgnoreCase))
            {
                try { OfferResume(Recovery.Import(names[0])); }
                catch (Exception) { Error(new Problem("Keep this resume file and its partial folder in their original location. Open it in the same Windows account.")); }
                return;
            }
            RefreshJobs();
            var saved = pending.FirstOrDefault(j => j.Parts.Any(part => names.Any(name =>
                Path.Combine(j.Parent, part.Name).Equals(Path.GetFullPath(name), StringComparison.OrdinalIgnoreCase))));
            if (saved != null) { OfferResume(saved); return; }
            await Run("Opening archive", Path.GetFileName(names[0]), (token, report) =>
            {
                if (Directory.Exists(names[0]))
                    throw new Problem("Drop an archive file or one of its parts.");
                var a = Archive.Open(names[0], pass, token, report);
                try
                {
                    var paths = new HashSet<string>(a.Set.Files.Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
                    if (names.Any(n => !paths.Contains(Path.GetFullPath(n))))
                        throw new Problem("Choose one archive at a time. You can drop several parts of the same archive together.");
                    token.ThrowIfCancellationRequested();
                    return a;
                }
                catch
                {
                    a.Dispose();
                    throw;
                }
            }, a =>
            {
                SetArchive(a, pass);
                if (quitting) return;
                if (action == HomeAction.Test) ProcessArchive(false);
                else if (action == HomeAction.Space) StorageDetails();
            }, p => Open(names, p, action));
        }

        List<Recovery> pending = new List<Recovery>();
        Recovery active;
        string phase, recoveryFolder;

        internal void RefreshJobs()
        {
            try
            {
                pending = Recovery.Pending();
                Btn("Resume").Content = "Resume (" + pending.Count + ")";
                Show("Resume", pending.Count > 0);
            }
            catch (IOException) { pending.Clear(); Show("Resume", false); }
            catch (UnauthorizedAccessException) { pending.Clear(); Show("Resume", false); }
            Label("ResumeHint").Text = pending.Count == 0 ? "Open a checkpoint" :
                Display.Count(pending.Count, "paused job", "paused jobs");
        }

        internal void OfferResume(Recovery chosen = null)
        {
            if (Busy || Dialog) return;
            RefreshJobs();
            if (pending.Count == 0) return;
            var list = Get<ListBox>("PartsList");
            Popup("Continue extraction?", "Fragment will check saved sections and continue from the last checkpoint. It may need to read earlier data again.", "Resume", p =>
            {
                var saved = list.SelectedItem as Recovery;
                if (saved != null) Resume(saved, null);
            }, "Later");
            Show("PartsList", true);
            list.ItemsSource = pending;
            list.SelectedIndex = chosen == null ? 0 : Math.Max(0, pending.FindIndex(j => j.Id == chosen.Id));
            Btn("Back").Focus();
        }

        void ConfirmRelease(Recovery plan, long need, CancellationToken token)
        {
            long available = Ntfs.Drive(plan.Parent).AvailableFreeSpace;
            using (var answer = new ManualResetEventSlim(false))
            {
                Window.Dispatcher.Invoke(new Action(() =>
                {
                    token.ThrowIfCancellationRequested();
                    Popup("Free space as you extract?", "Fragment will permanently delete the original archive in stages. No backup is made." +
                        "\n\n" + plan.First + "    ·    " + Display.Count(plan.Parts.Count, "part", "parts") +
                        "\n" + Display.Bytes(need) + " needed    ·    " + Display.Bytes(available) + " free on " + Path.GetPathRoot(plan.Parent).TrimEnd('\\') +
                        "\nUnpacked size    ·    " + Display.Bytes(plan.Expanded) +
                        "\n\nTo resume, keep all remaining parts, the resume file and the partial folder together.",
                        "Extract & delete", null, "Cancel");
                    Activity(false);
                    Show("AllowRemoval", true);
                    Btn("Confirm").IsEnabled = false;
                    Btn("Back").Focus();
                    approve = () =>
                    {
                        Show("AllowRemoval", false);
                        Label("Message").Text = "Preparing recovery";
                        Label("Detail").Text = "Setting up checkpoints beside the archive.";
                        Get<ProgressBar>("Progress").Value = 0;
                        Btn("Back").Content = "Cancel";
                        Activity(true);
                        Show("Confirm", false);
                        answer.Set();
                    };
                }));
                answer.Wait(token);
            }
        }

        string RunProtected(SpaceSaver mode, string pass, CancellationToken token)
        {
            active = mode.Job;
            var local = mode.Job.Local;
            long returned = 0;
            Func<string> detail = () => local == null
                ? "Recovery copy on " + Path.GetPathRoot(mode.Job.Backup)
                : (mode.Job.Expanded-local.End(local.Remaining, mode.Job.Expanded))*100 / mode.Job.Expanded +
                    "% saved   ·   " + Display.Bytes(Interlocked.Read(ref returned)) + " freed this session";
            mode.OnPhase = text => Window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (job == null || token.IsCancellationRequested || approve != null) return;
                phase = text;
                var bar = Get<ProgressBar>("Progress");
                bar.IsIndeterminate = true;
                Label("Percent").Text = "";
                Label("Message").Text = text;
                bool ready = File.Exists(mode.Job.Record);
                Btn("Back").Content = ready ? "Pause" : "Cancel";
                Label("Detail").Text = ready ? detail() + "\nKeep the archive, resume file and partial folder in place."
                    : "Checking which sections can be safely released.";
            }));
            long shown = -1;
            mode.OnReleased = bytes =>
            {
                if (shown > 0 && bytes - shown < 1048576) return;
                shown = bytes;
                Interlocked.Exchange(ref returned, bytes);
                Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (job != null && !token.IsCancellationRequested)
                        Label("Detail").Text = detail();
                }));
            };
            return mode.Extract(pass);
        }

        void Folder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) throw new Problem("That folder has moved.");
                Process.Start(new ProcessStartInfo { FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    Arguments = "\"" + path + "\"", UseShellExecute = false });
            }
            catch (Exception ex) { Error(ex); }
        }

        void Finished(string path, string backup)
        {
            if (backup != null && active != null) ForgetArchive(active.Source);
            if (backup != null) Clear();
            else UpdatePath();
            Popup("Extraction complete", "Files saved to\n" + path + (backup == null ? "" :
                backup.Length == 0 ? "\n\nThe files passed verification. The original archive parts were removed." :
                "\n\nThe originals were removed. Your recovery copy remains in\n" + backup),
                "Open folder", p => Folder(path), "Done");
            recoveryFolder = backup;
            Show("OpenBackup", !String.IsNullOrEmpty(backup));
        }

        async void Resume(Recovery saved, string pass)
        {
            await Run("Checking saved sections", saved.First, (token, report) =>
            {
                var mode = new SpaceSaver(saved, token, report);
                return RunProtected(mode, pass, token);
            }, path => Finished(path, saved.Backup), p => Resume(saved, p));
        }

        async void ProcessArchive(bool extract, string entered = null)
        {
            if (Busy || archive == null) return;
            var current = archive;
            bool reuse = extract && Get<CheckBox>("SaveSpace").IsChecked == true;
            string pass = entered ?? secret;
            Action<string> retry = p => ProcessArchive(extract, p);
            bool needsPassword = !extract || !IsLockedZip || rows.Any(row => row.Chosen && row.Encrypted);
            if (IsLockedZip && pass == null && needsPassword)
            {
                ZipPrompt(extract, !extract);
                return;
            }
            if (current.Data.Locked && pass == null && needsPassword)
            {
                Ask("Enter the password to continue.", retry);
                return;
            }
            var chosen = selected == rows.Count ? current.Data.Items : rows.Where(i => i.Chosen).ToList();
            string parent = Parent;
            string backup = null;
            await Run(reuse ? "Checking archive" : extract ? "Extracting files" : "Testing archive", Path.GetFileName(current.Set.First), (token, report) =>
            {
                if (reuse)
                {
                    SpaceSaver mode = null;
                    mode = new SpaceSaver(current, token, report, needed => ConfirmRelease(mode.Job, needed, token));
                    backup = mode.Job.Backup;
                    return RunProtected(mode, pass, token);
                }
                if (extract) return current.Extract(parent, chosen, pass, token, report);
                current.Verify(pass, token, report);
                return null;
            }, path =>
            {
                secret = pass;
                UpdateLock();
                if (!extract) Popup("Archive test passed", "The reader finished checking the entire archive without errors.");
                else Finished(path, backup);
            }, retry, IsLockedZip ? new Action<string>(message =>
            {
                if (!IsLockedZip) { Error(new Problem(message)); return; }
                secret = openKey = null;
                UpdateLock();
                ZipPrompt(extract, !extract, message);
            }) : null);
        }

        [STAThread]
        static void Main(string[] args)
        {
            var app = new Application();
            var desk = new Desk();
            if (args.Length > 0)
                desk.Window.ContentRendered += (s, e) =>
                {
                    if (desk.archive == null && !desk.Dialog)
                        desk.Open(args);
                };
            else
                desk.Window.Loaded += (s, e) => desk.OfferResume();
            app.Run(desk.Window);
        }
    }
}
