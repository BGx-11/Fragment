using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Diagnostics;
using System.Globalization;

namespace Fragment
{
    internal sealed partial class Desk
    {
        int sortMode;
        bool selectedOnly;
        readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Stopwatch elapsed = new Stopwatch();

        string compactSummary;
        static double TextWidth(TextBlock label, string value)
        {
            var face = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
            return new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, label.FontSize, label.Foreground, null, TextFormattingMode.Display,
                VisualTreeHelper.GetDpi(label).PixelsPerDip).Width;
        }

        void FitSummary()
        {
            var label = Label("Summary");
            string full = label.ToolTip as string;
            if (full != null)
                label.Text = TextWidth(label, full) < label.ActualWidth ? full : compactSummary;
        }

        void FitDestination()
        {
            var label = Label("Destination");
            var path = label.ToolTip as string;
            if (path == null) { label.Text = "New folder beside the archive"; return; }
            int end = path.Length;
            if (end < 8 || label.ActualWidth <= 0 || TextWidth(label, path) < label.ActualWidth)
            {
                label.Text = path;
                return;
            }
            string prefix = path.Substring(0, 3) + "…";
            int start = 3;
            while (start < end)
            {
                int mid = (start + end) / 2;
                if (TextWidth(label, prefix + path.Substring(mid)) > label.ActualWidth - 6) start = mid + 1;
                else end = mid;
            }
            // Prefer whole folder names when there's room for the last segment.
            int slash = path.IndexOf('\\', start);
            if (slash >= 0) start = slash;
            else if (start < path.Length && Char.IsLowSurrogate(path[start])) start++;
            label.Text = prefix + path.Substring(start);
        }

        void SetupPreview()
        {
            Label("Destination").SizeChanged += (s,e) => FitDestination();
            Label("Summary").SizeChanged += (s,e) => FitSummary();
            Click("Home", () => { Clear(); Btn("Browse").Focus(); });
            Click("PasteFile", PasteFiles);
            Click("ShowSelected", () =>
            {
                selectedOnly = !selectedOnly;
                Filter();
            });
            var menu = Btn("Sort").ContextMenu;
            foreach (MenuItem option in menu.Items)
            {
                var choice = option;
                choice.Click += (s,e) =>
                {
                    sortMode = int.Parse(choice.Tag.ToString());
                    Filter();
                };
            }
            Click("Sort", () => {
                menu.PlacementTarget = Btn("Sort");
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            });
            clock.Tick += (s,e) => RefreshTime();
            Window.Closed += (s,e) => clock.Stop();
        }

        void PasteFiles()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (paths.Length > 0) { Open(paths); return; }
                }
                Popup("Copy an archive first", "In File Explorer, select the archive or one of its parts and press Ctrl+C. Then use Paste file here.", "Got it");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Popup("Clipboard busy", "Try pasting again, or choose Browse files to open the archive.");
            }
        }

        void RefreshTime()
        {
            Label("Time").Text = elapsed.Elapsed.TotalSeconds < 1 ? "Working…" :
                "Elapsed   " + elapsed.Elapsed.ToString(elapsed.Elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        }

        void Activity(bool on)
        {
            Show("ProgressPanel", on);
            if (on)
            {
                elapsed.Restart();
                Label("Percent").Text = "";
                RefreshTime();
                clock.Start();
            }
            else { elapsed.Stop(); clock.Stop(); }
        }

        void DriveDetails()
        {
            Show("DriveStatus", false);
            if (Parent == null) return;
            try
            {
                var root = Path.GetPathRoot(Parent);
                if (root.Length != 3) return;
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize == 0) return;
                long free = drive.AvailableFreeSpace;
                Label("Capacity").Text = drive.Name.Substring(0,2) + "    " + Display.Bytes(free) + " free";
                Get<ProgressBar>("Disk").Value = (1.0 - (double)free / drive.TotalSize) * 100;
                Get<ProgressBar>("Disk").Foreground = free < drive.TotalSize / 10 ? (Brush)Window.FindResource("Orange") : Brushes.Gray;
                Show("DriveStatus", true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void SetFilter()
        {
            string query = Search.Text.Trim();
            var list = rows.AsEnumerable();
            if (selectedOnly) list = list.Where(i => i.Chosen);
            if (query.StartsWith("*.", StringComparison.Ordinal))
            {
                // Match suffixes literally, including multi-part extensions like .tar.gz.
                var types = query.Split(';').Select(t => t.Trim()).Where(t => t.StartsWith("*.", StringComparison.Ordinal))
                    .Select(t => t.Substring(1)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                list = list.Where(item => types.Any(type => item.Name.EndsWith(type, StringComparison.OrdinalIgnoreCase)));
            }
            else if (query.Length > 0) list = list.Where(i=>i.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
            switch(sortMode)
            {
                case 1: list = list.OrderBy(i=>i.FileName,StringComparer.OrdinalIgnoreCase); break;
                case 2: list = list.OrderByDescending(i=>i.FileName,StringComparer.OrdinalIgnoreCase); break;
                case 3: list = list.OrderByDescending(i=>i.Length); break;
                case 4: list = list.OrderBy(i=>i.Length); break;
            }
            visible = list as System.Collections.Generic.List<Item> ?? list.ToList();
            Btn("Sort").Content = new[]{"Sort  ▾","Name ↑","Name ↓","Size ↓","Size ↑"}[sortMode];
            Btn("ShowSelected").Content = selectedOnly ? "✓ Selected" : "Selected";
            Btn("ShowSelected").Background = selectedOnly ? new SolidColorBrush(Color.FromRgb(255,233,217)) : Brushes.Transparent;
            Btn("ShowSelected").ToolTip = selectedOnly ? "Show all files" : "Show just the selected files";
            Get<ListBox>("Entries").ItemsSource = visible;
            shownChosen = visible.Count(x=>x.Chosen);
            Show("Hint",Search.Text.Length==0);
            Show("Clear",Search.Text.Length!=0);
            Show("Matches",query.Length>0 && visible.Count>0 && !selectedOnly);
            Show("Empty",visible.Count==0);
            Label("Empty").Text = rows.Count==0 ? "This archive is empty." : selectedOnly && selected==0 ?
                "No files selected. Click Selected to show all files." : "No matching files";
            UpdateCount();
        }

        void DialogStyle(string title)
        {
            string glyph = "\uE946";
            string bg = "#FFF0E5", ink = "#BD460F";
            if (title == "Archive test passed" || title == "Extraction complete")
            {
                glyph = "\uE73E"; bg = "#E2F2EA"; ink = "#146046";
            }
            else if (title.IndexOf("password", StringComparison.OrdinalIgnoreCase)>=0) glyph = "\uE72E";
            else if (title == "Extraction paused") glyph = "\uE769";
            else if (title == "Continue extraction?") glyph = "\uE768";
            else if (title == "Storage check") glyph = "\uEDA2";
            else if (title == "Free space as you extract?" || title.StartsWith("Couldn") || title.StartsWith("Missing"))
            { glyph="\uE7BA"; ink="#B13B19"; bg="#FFEBE4"; }
            else if (Busy) glyph = "\uE896";
            else if (title.EndsWith("parts found")) glyph = "\uE8B7";
            Label("DialogGlyph").Text = glyph;
            Label("DialogGlyph").Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ink));
            Get<Border>("DialogMark").Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bg));
            if (SystemParameters.ClientAreaAnimation)
                Get<Border>("Veil").BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0.65,1,TimeSpan.FromMilliseconds(125)));
        }
    }
}
