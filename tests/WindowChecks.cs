using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;

namespace Fragment
{
    internal static partial class Checks
    {
        static void Wait(Desk desk)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                if (clock.Elapsed.TotalSeconds > 25)
                    throw new Exception("UI timeout");
                Thread.Sleep(10);
            }
            while ((desk.Busy && ((TextBlock)desk.Window.FindName("Message")).Text != "Free space as you extract?") || clock.ElapsedMilliseconds < 180);
            desk.Window.UpdateLayout();
        }

        static void Shot(Window window, string folder, string file)
        {
            if (folder == null)
                return;
            var root = (FrameworkElement)window.Content;
            const double scale = 1.5;
            var target = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            target.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            using (var stream = File.Create(Path.Combine(folder, file + ".png")))
                png.Save(stream);
        }

        static void PasswordChecks(Desk desk, Action<string> click, Func<string, string> label, string shots)
        {
            var win = desk.Window;
            var password = (PasswordBox)win.FindName("Password");
            var remember = (CheckBox)win.FindName("Remember");
            var folder = Directory.CreateDirectory(Path.Combine(work, "secret boxes")).FullName;
            var copy = Path.Combine(folder, "private.zip");
            File.Copy("protected.zip", copy);
            win.Width = win.MinWidth;
            win.Height = win.MinHeight;
            desk.Open(new[] { copy });
            Wait(desk);
            Shot(win, shots, "ziplocked");
            Assert(label("Destination").EndsWith("private"), "preserve output folder name");
            Assert(((Button)win.FindName("Unlock")).IsVisible && label("LockStatus") == "Locked", "locked ZIP preview");
            click("Unlock");
            Shot(win, shots, "password");
            Assert(remember.IsVisible && remember.IsChecked == false, "password saving opt-in");
            remember.IsChecked = true;
            password.Password = "wrong";
            click("Confirm");
            Assert(ZipPasswords.Entries().Count == 0 && label("Message") == "Password required", "wrong password rejected " + label("Detail"));
            click("HintPassword");
            Shot(win, shots, "password-help");
            Assert(((TextBlock)win.FindName("RecoveryHint")).IsVisible && password.Password.Length == 0, "recovery help");
            password.Password = "TEST";
            click("Confirm");
            Assert(label("LockStatus") == "Unlocked" && !Directory.Exists(ZipPasswords.Root), "session only");
            click("Unlock");
            Assert(label("LockStatus") == "Locked", "relock ZIP");
            click("Unlock");
            remember.IsChecked = true;
            password.Password = "TEST";
            click("Confirm");
            Assert(label("LockStatus") == "Saved" && ZipPasswords.Entries().Count == 1, "remember valid ZIP " + label("Detail"));
            Assert(password.Password.Length == 0, "clear password field");
            var saved = ZipPasswords.Entries().Single();
            Assert(saved.Name == "private.zip" && ZipPasswords.Recover(saved.Key) == "TEST", "read saved entry");
            var raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(ZipPasswords.Root, "*.saved").Single()));
            Assert(!raw.Contains("private.zip") && !raw.Contains("TEST"), "protected name and password");
            var other = Path.Combine(work, "private.zip");
            File.Copy("single.zip", other);
            using (var a = Read(other)) Reject(() => ZipPasswords.Recover(ZipPasswords.Identify(a.Set, none, ignore)), "exact ZIP");
            click("Passwords");
            Shot(win, shots, "passwords");
            click("RevealSecret");
            Assert(label("Revealed") == "TEST", "reveal saved password");
            click("RevealSecret");
            Assert(label("Revealed") != "TEST", "mask password");
            click("RevealSecret");
            var timeout = Stopwatch.StartNew();
            while (label("Revealed") == "TEST" && timeout.Elapsed.TotalSeconds < 12) Wait(desk);
            Assert(label("Revealed") != "TEST" && timeout.Elapsed.TotalSeconds >= 9, "timed password mask");
            click("Confirm");
            click("Home");
            win.Width = 852;
            win.Height = 622;
            var renamed = Path.Combine(folder, "renamed.zip");
            File.Move(copy, renamed);
            desk.Open(new[] { renamed });
            Wait(desk);
            click("Extract");
            Assert(((Button)win.FindName("UseSaved")).IsVisible, "offer previously saved password");
            Shot(win, shots, "use-saved");
            click("UseSaved");
            Assert(label("Message") == "Extraction complete", "reuse after rename " + label("Detail"));
            Assert(File.ReadAllBytes(Path.Combine(folder, "renamed/src/data.bin")).SequenceEqual(File.ReadAllBytes("src/data.bin")), "saved ZIP output");
            click("Back");
            click("Passwords");
            click("ForgetSecret");
            click("Back");
            Assert(ZipPasswords.Entries().Count == 1, "cancel forgetting");
            click("ForgetSecret");
            click("Confirm");
            Assert(ZipPasswords.Entries().Count == 0 && label("LockStatus") == "Locked", "forget and relock");
            Reject(() => ZipPasswords.Recover(saved.Key), "exact ZIP");
            click("Confirm");
            click("Extract");
            Assert(!((Button)win.FindName("UseSaved")).IsVisible, "no stale saved password option");
            Assert(!((Button)win.FindName("Confirm")).IsEnabled, "no empty submission");
            password.Password = "wrong";
            click("Confirm");
            Assert(label("Message") == "Password required" && remember.IsVisible, "retry from extraction");
            password.Password = "TEST";
            click("Confirm");
            Assert(label("Message") == "Extraction complete" && label("LockStatus") == "Unlocked", "direct extraction " + label("Detail"));
            Assert(ZipPasswords.Entries().Count == 0, "ordinary extraction does not save password");
            click("Back");
            using (var a = Read(renamed))
            {
                using (var stop = new CancellationTokenSource())
                {
                    stop.Cancel();
                    bool cancelled = false;
                    try { ZipPasswords.Identify(a.Set, stop.Token, ignore); }
                    catch (OperationCanceledException) { cancelled = true; }
                    Assert(cancelled && ZipPasswords.Entries().Count == 0, "cancel matching");
                }
                var key = ZipPasswords.Identify(a.Set, none, ignore);
                Assert(key == saved.Key, "renamed file has same identity");
                File.WriteAllText(Path.Combine(ZipPasswords.Root, key + ".saved"), "incomplete");
                Assert(ZipPasswords.Entries().Count == 0, "ignore incomplete records");
                Reject(() => ZipPasswords.Recover(key));
            }
        }

        static void WindowChecks(string shots)
        {
            var app = new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var desk = new Desk();
            var win = desk.Window;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -30000;
            win.Top = -30000;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Width = 960;
            win.Height = 600;
            win.Show();
            Action<string> click = name =>
            {
                ((Button)win.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(desk);
            };
            Func<string, string> label = name => ((TextBlock)win.FindName(name)).Text;
            try
            {
                Wait(desk);
                Wait(desk);
                Wait(desk);
                Wait(desk);
                Shot(win, shots, "start");
                var hover = (System.Windows.Controls.Border)win.FindName("Hover");
                desk.BeginDrop(new[] { "photos.7z.002" });
                var lowerLeft = new Point(100, hover.ActualHeight - 55);
                var lowerRight = new Point(hover.ActualWidth - 100, hover.ActualHeight - 55);
                Assert(desk.DropTarget(new Point(120, 130)) == Desk.HomeAction.Preview, "default drop previews");
                Assert(desk.DropTarget(lowerLeft) == Desk.HomeAction.Test, "drop to test");
                Assert(desk.DropTarget(lowerRight) == Desk.HomeAction.Space, "drop to check space");
                desk.HighlightDrop(Desk.HomeAction.Space);
                Wait(desk);
                Shot(win, shots, "drop");
                desk.BeginDrop(new[] { "photos.fragment-resume" });
                Assert(desk.DropTarget(lowerLeft) == Desk.HomeAction.Preview && !((Grid)win.FindName("OtherDrops")).IsVisible, "checkpoints always open review");
                hover.Visibility = Visibility.Collapsed;
                var recent = (Button)win.FindName("Recent");
                Assert(!recent.IsVisible && ((Button)win.FindName("QuickSpace")).IsVisible, "private start screen");
                click("Formats");
                Assert(label("Message") == "Formats & shortcuts", "formats opens help");
                Shot(win, shots, "help");
                click("Confirm");
                win.Width = win.MinWidth;
                win.Height = win.MinHeight;
                Wait(desk);
                Shot(win, shots, "small");
                desk.Open(new[] { "single.zip" }, null, Desk.HomeAction.Test);
                Wait(desk);
                Assert(label("Message") == "Archive test passed", "quick test " + label("Detail"));
                click("Confirm");
                click("Home");
                Assert(recent.IsVisible && recent.ContextMenu.Items.Count == 3, "session history");
                ((MenuItem)recent.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Wait(desk);
                Assert(label("Title") == "single.zip" && recent.ContextMenu.Items.Count == 3, "reopen recent without duplicate");
                click("Home");
                ((MenuItem)recent.ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert(!recent.IsVisible && File.Exists("single.zip"), "clear session list only");
                desk.Open(new[] { "single.zip" }, null, Desk.HomeAction.Space);
                Wait(desk);
                Assert(label("Message") == "Storage check" && !((StackPanel)win.FindName("SpaceComparison")).IsVisible, "quick storage summary");
                click("Confirm");
                Assert(label("Message") == "Storage check" && ((StackPanel)win.FindName("SpaceComparison")).IsVisible,
                    "compare storage " + label("Detail"));
                Assert(!((CheckBox)win.FindName("SaveSpace")).IsChecked.Value && File.Exists("single.zip") && !Recovery.Pending().Any(),
                    "comparison never opts into deleting");
                Shot(win, shots, "comparison");
                click("Confirm");
                click("Home");
                win.Width = 852;
                win.Height = 622;
                var folder = Path.Combine(work, "Open two parts");
                Directory.CreateDirectory(folder);
                foreach (string part in Directory.GetFiles(".", "split.7z.*"))
                    File.Copy(part, Path.Combine(folder, Path.GetFileName(part)));
                desk.Open(new[] { Path.Combine(folder, "split.7z.002"), Path.Combine(folder, "split.7z.003") });
                Wait(desk);
                Shot(win, shots, "preview");
                Assert(label("Title") == "split.7z.001", "UI split archive " + label("Detail"));
                var sort = ((Button)win.FindName("Sort")).ContextMenu;
                ((MenuItem)sort.Items[4]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Wait(desk);
                var files = (ListBox)win.FindName("Entries");
                Assert(((Item)files.Items[0]).FileName.EndsWith(".txt"), "smallest first");
                ((MenuItem)sort.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Wait(desk);
                Assert(((Item)files.Items[0]).FileName == "data.bin", "original order");
                click("Volumes");
                Assert(((ListBox)win.FindName("PartsList")).Items.Count == 3, "UI part count");
                click("Confirm");
                var filter = (TextBox)win.FindName("Search");
                var groups = (ListBox)win.FindName("Groups");
                var undo = (Button)win.FindName("UndoSelection");
                Assert(groups.IsVisible && groups.Items.Count == 5 && !undo.IsVisible, "file types and folders");
                var top = (Item)files.Items[0];
                var bottom = (Item)files.Items[1];
                Assert(!desk.ExtendSelection(top), "range needs an anchor");
                bottom.Chosen = false;
                Assert(desk.ExtendSelection(top) && !top.Chosen && label("Count").StartsWith("0 of 2"), "clear range in reverse");
                click("UndoSelection");
                Assert(top.Chosen && !bottom.Chosen, "undo only the range");
                click("UndoSelection");
                top.Chosen = true;
                Assert(desk.ExtendSelection(bottom) && bottom.Chosen && label("Count").StartsWith("2 of 2"), "select range");
                groups.SelectedIndex = 2;
                Wait(desk);
                Assert(files.Items.Count == 1 && ((Item)files.Items[0]).FileName.EndsWith(".txt"), "filter by file type");
                Assert(!desk.ExtendSelection(bottom), "no range across filters");
                desk.SelectVisible(false);
                Assert(top.Chosen && !bottom.Chosen && !((Button)win.FindName("Extract")).IsEnabled, "clear just visible files");
                desk.SelectVisible(true);
                Assert(top.Chosen && bottom.Chosen && ((Button)win.FindName("Extract")).IsEnabled, "select just visible files");
                Assert(label("FilterCount").Contains("1 selected outside") && label("Count").StartsWith("2 of 2"), "hidden selection is explicit");
                click("Matches");
                Assert(undo.IsVisible && label("Count").StartsWith("1 of 2"), "select file type");
                click("UndoSelection");
                Assert(label("Count").StartsWith("2 of 2") && (string)undo.Content == "Redo", "undo matches");
                click("UndoSelection");
                Assert(label("Count").StartsWith("1 of 2") && (string)undo.Content == "Undo", "redo matches");
                groups.SelectedIndex = 3;
                Wait(desk);
                Assert(files.Items.Count == 1 && ((Item)files.Items[0]).FileName == "data.bin", "folder scope");
                Assert(!((Button)win.FindName("Extract")).IsEnabled, "cannot extract an entirely hidden selection");
                click("ShowSelected");
                Assert(files.Items.Count == 1 && ((Item)files.Items[0]).FileName.EndsWith(".txt"), "review includes selections from other folders");
                click("ClearView");
                var first = (Item)files.Items[0];
                first.Chosen = true;
                Assert(label("Count").StartsWith("2 of 2"), "single change");
                click("UndoSelection");
                Assert(!first.Chosen && label("Count").StartsWith("1 of 2"), "undo individual selection");
                click("UndoSelection");
                Assert(first.Chosen, "redo individual selection");
                filter.Text = "nothing-matches";
                Wait(desk);
                Assert(files.Items.Count == 0 && !((Button)win.FindName("Extract")).IsEnabled, "empty result cannot extract all");
                click("ClearView");
                Assert(files.Items.Count == 2 && filter.Text == "" && !((Border)win.FindName("FilterBar")).IsVisible, "reset view preserves selection");
                click("SpaceCheck");
                Assert(label("Message") == "Storage check", "space check in preview");
                click("Confirm");
                Assert(((StackPanel)win.FindName("SpaceComparison")).IsVisible && !((CheckBox)win.FindName("SaveSpace")).IsChecked.Value, "preview comparison is read-only");
                click("Confirm");
                win.Width = win.MinWidth;
                win.Height = win.MinHeight;
                filter.Text = "*.txt";
                Wait(desk);
                Shot(win, shots, "compact");
                Assert(((Button)win.FindName("Matches")).IsVisible && ((TextBlock)win.FindName("FilterCount")).ActualWidth > 255, "compact filter controls");
                win.Width = 852;
                win.Height = 622;
                filter.Text = "*.TXT; *.jpg";
                Wait(desk);
                Assert(files.Items.Count == 1 && ((Item)files.Items[0]).FileName.EndsWith(".txt"), "filter by extension, ignore case");
                filter.Text = "*.bin;*.txt";
                Wait(desk);
                Assert(files.Items.Count == 2 && label("Count").StartsWith("2 of 2"), "multiple file types keep selection");
                filter.Text = "txt";
                Wait(desk);
                Assert(((ListBox)win.FindName("Entries")).Items.Count == 1, "filter");
                click("Matches");
                Assert(label("Count").StartsWith("1 of 2"), "only matches");
                Shot(win, shots, "selected");
                click("DriveStatus");
                Assert(label("Message") == "Storage check" && label("Detail").StartsWith("1 file") &&
                    (string)((Button)win.FindName("Confirm")).Content == "Done", "selection storage excludes destructive mode");
                click("Confirm");
                filter.Clear();
                ((CheckBox)win.FindName("All")).RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                filter.Text = "txt";
                Wait(desk);
                Shot(win, shots, "filtered");
                var check = (CheckBox)win.FindName("All");
                check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Wait(desk);
                Assert(label("Count").StartsWith("1 of 2"), "deselect filtered " + label("Count"));
                click("Clear");
                click("ShowSelected");
                Assert(files.Items.Count == 1 && ((Item)files.Items[0]).FileName == "data.bin", "review selection");
                click("ShowSelected");
                Assert(files.Items.Count == 2 && label("Count").StartsWith("1 of 2"), "keep selection");
                click("Verify");
                Assert(label("Message") == "Archive test passed", "verify button");
                click("Confirm");
                click("Extract");
                Assert(label("Message") == "Extraction complete", "extract button " + label("Detail"));
                Assert(File.Exists(Path.Combine(folder, "split/src/data.bin")) && !File.Exists(Path.Combine(folder, "split/src/sub/α & #1.txt")), "UI extraction selection");
                Shot(win, shots, "done");
                click("Back");
                desk.Open(new[] { "locked.7z" });
                Wait(desk);
                Assert(label("Message") == "Password required", "password prompt " + label("Detail"));
                ((PasswordBox)win.FindName("Password")).Password = "TEST";
                click("Confirm");
                Assert(label("Title") == "locked.7z", "unlock");
                PasswordChecks(desk, click, label, shots);
                desk.Open(new[] { "single.zip", "locked.7z" });
                Wait(desk);
                Assert(label("Detail").Contains("one archive"), "prevent mixed drop");
                click("Confirm");
                desk.Open(new[] { "single.zip" });
                click("Back");
                Assert(!desk.Busy, "cancel job");
                string copy = Path.Combine(folder, "reuse_test.zip");
                File.Copy("single.zip", copy);
                desk.Open(new[] { copy });
                Wait(desk);
                var saver = (CheckBox)win.FindName("SaveSpace");
                Assert(!undo.IsVisible && groups.SelectedIndex == 0 && filter.Text == "", "new archive clears selection history");
                Assert(saver.IsEnabled && saver.IsChecked == false, "safe default");
                saver.IsChecked = true;
                saver.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Wait(desk);
                Shot(win, shots, "saver");
                win.Width = win.MinWidth;
                win.Height = win.MinHeight;
                click("Extract");
                Shot(win, shots, "question");
                Assert(label("Message") == "Free space as you extract?", "confirm ZIP deletion " + label("Detail"));
                var consent = (CheckBox)win.FindName("AllowRemoval");
                var proceed = (Button)win.FindName("Confirm");
                Assert(consent.IsVisible && !proceed.IsEnabled && label("Detail").Contains("free on"), "space and consent prompt");
                click("Confirm");
                Assert(desk.Busy && File.Exists(copy), "cannot submit without consent");
                consent.IsChecked = true;
                Assert(proceed.IsEnabled, "enable after consent");
                click("Back");
                Assert(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes("single.zip")), "cancel deletion");
                click("Extract");
                Assert(!proceed.IsEnabled && consent.IsChecked == false, "consent must be per operation");
                consent.IsChecked = true;
                click("Confirm");
                Assert(!File.Exists(copy) && label("Message") == "Extraction complete", "delete after approval " + label("Detail"));
                Assert(File.ReadAllBytes(Path.Combine(folder, "reuse_test/src/data.bin")).SequenceEqual(File.ReadAllBytes("src/data.bin")), "saved content");
                Shot(win, shots, "complete");
                click("Back");
                using (var selected = Read(Path.Combine(folder, "split.7z.002")))
                using (var stop = new CancellationTokenSource())
                {
                    var interrupted = new SpaceSaver(selected, stop.Token, ignore, need => {});
                    interrupted.OnReleased = bytes => stop.Cancel();
                    try { interrupted.Extract(); } catch (OperationCanceledException) {}
                    desk.RefreshJobs();
                    Assert(((Button)win.FindName("Resume")).IsVisible, "resume control");
                    Assert(label("ResumeHint").Contains("paused"), "home job count");
                    click("Home");
                    click("QuickResume");
                    Assert(label("Message")=="Continue extraction?", "resume confirmation");
                    click("Back");
                    File.Delete(interrupted.Job.Record);
                    desk.Open(new[]{interrupted.Job.Sidecar});Wait(desk);
                    Assert(label("Message")=="Continue extraction?", "import resume file");
                    Shot(win,shots,"continue");
                    click("Confirm");
                    Assert(label("Message")=="Extraction complete", "UI resume "+label("Detail"));
                    Assert(!File.Exists(interrupted.Job.Record) && String.IsNullOrEmpty(interrupted.Job.Backup), "resume record completed");
                    Assert(File.ReadAllBytes(Path.Combine(interrupted.Job.Target,"src/data.bin")).SequenceEqual(File.ReadAllBytes("src/data.bin")),"UI recovery bytes");
                }
            }
            finally
            {
                win.Close();
                app.Shutdown();
            }
        }
    }
}
