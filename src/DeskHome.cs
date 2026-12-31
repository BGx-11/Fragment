using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Fragment
{
    internal sealed partial class Desk
    {
        internal enum HomeAction { Preview, Test, Space }
        bool droppingCheckpoint;

        internal void BeginDrop(string[] paths)
        {
            droppingCheckpoint = paths != null && paths.Length == 1 &&
                paths[0].EndsWith(".fragment-resume", StringComparison.OrdinalIgnoreCase);
            Label("DropAction").Text = droppingCheckpoint ? "Review checkpoint" : "Preview files";
            Label("DragFile").Text = paths == null || paths.Length == 0 ? "Drop your archive here" :
                paths.Length == 1 ? Path.GetFileName(paths[0]) : Display.Count(paths.Length, "file", "files");
            Show("OtherDrops", !droppingCheckpoint);
            Show("Hover", true);
            Get<Border>("Hover").UpdateLayout();
        }

        internal HomeAction DropTarget(Point point)
        {
            var sheet = Get<Border>("Hover");
            if (droppingCheckpoint || point.Y < 0 || point.Y >= sheet.ActualHeight ||
                point.X < 0 || point.X >= sheet.ActualWidth) return HomeAction.Preview;
            var lower = Get<Grid>("OtherDrops");
            if (point.Y < lower.TranslatePoint(new Point(), sheet).Y) return HomeAction.Preview;
            return point.X < sheet.ActualWidth / 2 ? HomeAction.Test : HomeAction.Space;
        }

        internal void HighlightDrop(HomeAction action)
        {
            foreach (var name in new[] { "Preview", "Test", "Space" })
            {
                var border = Get<Border>("Drop" + name);
                bool over = name == action.ToString();
                border.BorderBrush = (Brush)Window.FindResource(over ? "Orange" : "Line");
                border.Background = over ? (Brush)Window.FindResource("DropFill") : Brushes.White;
            }
        }

        // Keep paths only for the current session. No passwords, previews or history on disk.
        readonly List<string> recents = new List<string>();
        readonly TranslateTransform topLayer = new TranslateTransform();
        readonly TranslateTransform bottomLayer = new TranslateTransform();

        void SetupHome()
        {
            LoadLayer("TopSheet", "lid.png", topLayer);
            LoadLayer("MiddleSheet", "middle.png", null);
            LoadLayer("BottomSheet", "base.png", bottomLayer);

            Click("Art", () => Browse());
            Btn("Art").MouseEnter += (s,e) => AnimateLayers(topLayer.Y, -10, 200);
            Btn("Art").MouseLeave += (s,e) => AnimateLayers(topLayer.Y, 0, 260);
            Click("Formats", Help);
            Click("QuickTest", () => Browse(HomeAction.Test));
            Click("QuickSpace", () => Browse(HomeAction.Space));
            Click("QuickResume", OpenJob);
            Click("DriveStatus", () => {
                if (archive == null) Browse(HomeAction.Space);
                else StorageDetails();
            });
            Click("Recent", () => {
                var menu = Btn("Recent").ContextMenu;
                menu.PlacementTarget = Btn("Recent");
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            });
        }

        void LoadLayer(string name, string resource, TranslateTransform offset)
        {
            var image = Get<Image>(name);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                image.Source = frame;
            }
            if (offset != null) image.RenderTransform = offset;
        }

        void AnimateLayers(double from, double to, int milliseconds)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            foreach (var layer in new[] { topLayer, bottomLayer })
            {
                double direction = layer == topLayer ? 1 : -1;
                layer.Y = direction * to;
                layer.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(direction * from, direction * to, TimeSpan.FromMilliseconds(milliseconds))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
            }
        }

        void RememberArchive(string file)
        {
            recents.RemoveAll(f => String.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            recents.Insert(0, file);
            if (recents.Count > 5) recents.RemoveAt(5);
            UpdateRecentMenu();
        }

        void ForgetArchive(string file)
        {
            recents.RemoveAll(f => String.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            UpdateRecentMenu();
        }

        void UpdateRecentMenu()
        {
            var menu = Btn("Recent").ContextMenu;
            menu.Items.Clear();
            Show("Recent", recents.Count > 0);
            if (recents.Count == 0) return;
            foreach (var path in recents)
            {
                string file = path;
                var label = new StackPanel { MaxWidth = 320, Margin = new Thickness(3) };
                label.Children.Add(new TextBlock { Text = Path.GetFileName(file), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                label.Children.Add(new TextBlock { Text = Path.GetDirectoryName(file), FontSize = 12, Foreground = Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new MenuItem { Header = label, ToolTip = file };
                item.Click += (s,e) => {
                    if (!Busy && !Dialog) Open(new[] { file });
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var clear = new MenuItem { Header = "Clear recent list" };
            clear.Click += (s,e) => { recents.Clear(); UpdateRecentMenu(); };
            menu.Items.Add(clear);
        }

        void OpenJob()
        {
            if (Busy || Dialog) return;
            RefreshJobs();
            if (pending.Count > 0) { OfferResume(); return; }
            var picker = new OpenFileDialog
            {
                Title = "Open a checkpoint beside the original archive",
                Filter = "Fragment checkpoints (*.fragment-resume)|*.fragment-resume",
                CheckFileExists = true
            };
            if (picker.ShowDialog(Window) == true) Open(new[] { picker.FileName });
        }

        static string SpaceLabel(long needed, long? available)
        {
            var amount = Display.Bytes(needed);
            if (!available.HasValue) return amount;
            return available.Value >= needed ? amount + "  ·  Fits" :
                amount + "  ·  " + Display.Bytes(needed - available.Value) + " short";
        }

        internal static string SpaceAdvice(long normal, long estimate, long? free)
        {
            string advice;
            if (free.HasValue && free.Value < Math.Min(normal, estimate))
                advice = "Neither mode fits yet. Free at least " + Display.Bytes(Math.Min(normal, estimate) - free.Value) + " or choose another drive.";
            else if (normal <= estimate)
                advice = "Use normal extraction. It keeps your archive and needs no extra space for checkpoints.";
            else if (free.HasValue && free.Value >= normal)
                advice = "Both estimates fit. Normal extraction keeps the original and avoids extra verification passes.";
            else
                advice = "Space saving needs about " + Display.Bytes(normal - estimate) + " less. Use it only for replaceable downloads.";
            return advice + "\nSpace saving permanently deletes the archive in stages. This check left it unchanged.";
        }

        void StorageDetails(long? estimate = null)
        {
            if (archive == null || Busy) return;
            if (selected == 0 || unknown > 0 || bytes > long.MaxValue - Paths.ExtractionReserve)
            {
                Popup("Storage check", selected == 0 ? "Select at least one file first." :
                    "The archive does not provide a usable size for every selected file.");
                return;
            }

            string root = Path.GetPathRoot(Parent);
            long? free = null;
            if (root.Length == 3)
            {
                try { free = new DriveInfo(root).AvailableFreeSpace; }
                catch (IOException) {}
                catch (UnauthorizedAccessException) {}
            }
            long normal = bytes + Paths.ExtractionReserve;
            bool eligible = selected == rows.Count && destination == null && SpaceSaver.Eligible(archive);
            bool compare = eligible && !estimate.HasValue;
            string drive = free.HasValue ? Display.Bytes(free.Value) + " free on " + root.TrimEnd('\\') :
                "Free space unknown";
            string summary = Display.Count(selected, "file", "files") + "  ·  " + Display.Bytes(bytes) +
                " unpacked\n" + drive;
            Popup("Storage check", summary, compare ? "Compare modes" : "Done",
                compare ? new Action<string>(p => CompareModes()) : null, compare ? "Back" : null);
            Show("StoragePlan", true);
            Show("NormalBar", estimate.HasValue);
            Show("SpaceComparison", estimate.HasValue);
            Label("NormalNeed").Text = SpaceLabel(normal, free);
            Label("SaverNeed").Text = SpaceLabel(estimate.GetValueOrDefault(), free);
            double larger = Math.Max(normal, estimate.GetValueOrDefault());
            Get<ProgressBar>("NormalBar").Value = 100.0 * normal / larger;
            Get<ProgressBar>("SaverBar").Value = 100.0 * estimate.GetValueOrDefault() / larger;
            Label("PlanHint").Text = estimate.HasValue
                ? SpaceAdvice(normal, estimate.Value, free)
                : "Normal extraction includes a 16 MB margin. " + (compare
                    ? "Compare modes reads the full archive to estimate space saving on this drive. It won’t extract or delete files."
                    : destination != null || selected != rows.Count
                    ? "To compare modes, select every file and use the default destination."
                    : "This archive supports normal extraction only.");
        }

        async void CompareModes(string entered = null)
        {
            if (Busy || archive == null) return;
            var current = archive;
            string pass = entered ?? secret;
            if (current.Data.Locked && pass == null)
            {
                Ask("Enter the password to measure this archive.", CompareModes);
                return;
            }
            await Run("Measuring space", "Reading the archive. No files will be extracted or deleted.",
                (token, report) => LocalExtraction.Estimate(current, pass, token, report),
                estimate => StorageDetails(estimate), CompareModes);
        }
    }
}
