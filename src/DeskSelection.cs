using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fragment
{
    internal sealed partial class Desk
    {
        // Groups only change the view. Checked files remain the extraction selection.
        sealed class FileGroup
        {
            public string Title { get; set; }
            public string Caption { get; set; }
            public string Glyph { get; set; }
            public string Count { get; set; }
            public string Key;
            public bool ByFolder;

            public bool Includes(Item item)
            {
                return Key == null || String.Equals(Key, GroupKey(item, ByFolder), StringComparison.OrdinalIgnoreCase);
            }
        }

        static string GroupKey(Item item, bool folder)
        {
            string path = item.Name;
            int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            if (folder) return slash < 0 ? "" : path.Substring(0, slash);
            int dot = path.LastIndexOf('.');
            return dot <= slash + 1 || dot == path.Length - 1 ? "" : path.Substring(dot);
        }

        FileGroup group;
        bool syncingGroups;
        bool HasFilter { get { return group != null || Search.Text.Trim().Length > 0; } }

        void SetupGroups()
        {
            var entries = Get<ListBox>("Entries");
            entries.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Shift) return;
                var row = ItemsControl.ContainerFromElement(entries, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (row != null) e.Handled = ExtendSelection(row.DataContext as Item);
            };
            entries.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.Shift) return;
                var box = e.OriginalSource as CheckBox;
                if (box != null) e.Handled = ExtendSelection(box.DataContext as Item);
            };
            var groups = Get<ListBox>("Groups");
            groups.SelectionChanged += (s, e) =>
            {
                if (syncingGroups || archive == null) return;
                var choice = groups.SelectedItem as FileGroup;
                group = choice == null || choice.Key == null ? null : choice;
                selectedOnly = false;
                Filter();
            };
            Click("ClearView", () => ResetView(false));
            Click("UndoSelection", UndoSelection);
            Click("SpaceCheck", () => StorageDetails());
        }

        void BuildGroups()
        {
            var groups = Get<ListBox>("Groups");
            var choices = new List<FileGroup> {
                new FileGroup { Title = "All files", Glyph = "\uE8B7", Count = rows.Count.ToString("N0") }
            };
            foreach (bool folders in new[] { false, true })
            {
                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in rows)
                {
                    string key = GroupKey(item, folders);
                    int n;
                    counts.TryGetValue(key, out n);
                    counts[key] = n + 1;
                }
                if (counts.Count < 2) continue;
                string heading = folders ? "Folders" : "File types";
                foreach (var pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    choices.Add(new FileGroup {
                        Key = pair.Key, ByFolder = folders, Caption = heading,
                        Title = pair.Key.Length > 0 ? pair.Key : folders ? "Archive root" : "No extension",
                        Glyph = folders ? "\uE8B7" : "\uE7C3", Count = pair.Value.ToString("N0")
                    });
                    heading = null;
                }
            }
            syncingGroups = true;
            groups.ItemsSource = choices;
            groups.SelectedIndex = 0;
            syncingGroups = false;
            Show("GroupsPanel", choices.Count > 1);
        }

        void ResetView(bool onlySelected)
        {
            syncingGroups = true;
            selectedOnly = onlySelected;
            group = null;
            Get<ListBox>("Groups").SelectedIndex = 0;
            Search.Clear();
            syncingGroups = false;
            Filter();
        }

        Item rangeStart;

        internal bool ExtendSelection(Item end)
        {
            if (rangeStart == null || end == null || end == rangeStart || Busy || Dialog) return false;
            int a = visible.IndexOf(rangeStart), b = visible.IndexOf(end);
            if (a < 0 || b < 0) return false;
            var anchor = rangeStart;
            SelectSpan(Math.Min(a, b), Math.Max(a, b), anchor.Chosen);
            rangeStart = anchor;
            return true;
        }

        internal void SelectVisible(bool choose)
        {
            if (archive == null || Busy || Dialog) return;
            SelectSpan(0, visible.Count - 1, choose);
        }

        void SelectSpan(int from, int to, bool choose)
        {
            while (from <= to && visible[from].Chosen == choose) from++;
            if (from > to) return;
            RememberSelection(null);
            bulk = true;
            try
            {
                for (int i = from; i <= to; i++) visible[i].Chosen = choose;
            }
            finally { bulk = false; }
            Summary();
            if (selectedOnly) Filter();
        }

        // A reversible bulk change stores a bit per entry. A single click only needs
        // the toggled item. Neither action changes extraction mode or destination.
        System.Collections.BitArray lastSelection;
        Item lastChange;
        bool redo;

        void RememberSelection(Item item)
        {
            rangeStart = item;
            lastChange = item;
            lastSelection = null;
            if (item == null)
            {
                lastSelection = new System.Collections.BitArray(rows.Count);
                for (int i = 0; i < rows.Count; i++) lastSelection[i] = rows[i].Chosen;
            }
            redo = false;
            ShowUndo();
        }

        void ShowUndo()
        {
            Btn("UndoSelection").Content = redo ? "Redo" : "Undo";
            Btn("UndoSelection").ToolTip = redo ? "Redo selection (Ctrl+Y)" : "Undo last selection (Ctrl+Z)";
            Show("UndoSelection", lastSelection != null || lastChange != null);
        }

        void UndoSelection()
        {
            if (Busy || Dialog || archive == null || (lastSelection == null && lastChange == null)) return;
            bulk = true;
            try
            {
                if (lastChange != null) lastChange.Chosen = !lastChange.Chosen;
                else
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        bool before = rows[i].Chosen;
                        rows[i].Chosen = lastSelection[i];
                        lastSelection[i] = before;
                    }
                }
            }
            finally { bulk = false; }
            redo = !redo;
            Summary();
            Filter();
            ShowUndo();
        }

        bool SelectionKey(Key key)
        {
            if (archive == null || Search.IsKeyboardFocusWithin) return false;
            var keys = Keyboard.Modifiers;
            if (key == Key.A && (keys == ModifierKeys.Control || keys == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                SelectVisible(keys == ModifierKeys.Control);
                return true;
            }
            if (keys != ModifierKeys.Control) return false;
            if (key != Key.Z && key != Key.Y) return false;
            if (redo == (key == Key.Y)) UndoSelection();
            return true;
        }
    }
}
