using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassClicker
{
    internal sealed class RepeatHistoryWindow : GlassWindow
    {
        private const double RowHeight = 52;
        private const int UndoLimit = 18;
        private readonly Action<RecentRepeat> inspect;
        private readonly Func<RecentRepeat, bool> remove;
        private readonly Func<RecentRepeat, RecentRepeat> restore;
        private readonly ListBox rows;
        private readonly TextBlock empty, feedback;
        private readonly Grid feedbackLine;
        private readonly Button close, open, removeButton, undo;
        private readonly List<RecentRepeat> dismissed = new List<RecentRepeat>(UndoLimit);
        private HistoryRow commandRow;
        private Key rowCommand;
        private ScrollViewer scroll;
        private Viewport returnViewport;
        private int fittedCount;
        private bool resizeQueued;
        private ForegroundReturn previous = new ForegroundReturn();

        private struct Viewport
        {
            public HistoryRow Anchor;
            public double Offset;
            public double Inset;
        }

        public RepeatHistoryWindow(Workbench host, Action<RecentRepeat> inspect, Func<RecentRepeat, bool> remove,
            Func<RecentRepeat, RecentRepeat> restore)
            : base("最近点击建议", 408, 356, true, host.AlwaysOnTop)
        {
            this.inspect = inspect;
            this.remove = remove;
            this.restore = restore;
            var card = Glass.Card(new Thickness(16));
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            card.Child = body;
            Content = card;

            var title = Glass.Text("最近点击建议", 18, Glass.Ink, true);
            title.Background = Brushes.Transparent;
            title.Margin = new Thickness(0, 0, 0, 9);
            Glass.On(body, title, 0, 0);
            DragBy(title);

            rows = new ListBox { FontFamily = Glass.Font, FontSize = 12 };
            VirtualizingPanel.SetScrollUnit(rows, ScrollUnit.Pixel);
            AutomationProperties.SetName(rows, "最近建议列表");
            var contents = new Grid();
            contents.Children.Add(Glass.DialogList(rows));
            empty = Glass.Text("没有最近建议", 12, Glass.Muted);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.IsHitTestVisible = false;
            contents.Children.Add(empty);
            Glass.On(body, contents, 1, 0);

            feedback = Glass.Text("", 11, Glass.Gold);
            feedbackLine = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            feedbackLine.MinHeight = 27;
            undo = Glass.Button("撤销");
            undo.Height = 27;
            undo.Click += (sender, args) => UndoRemoval();
            Glass.Hint(undo, "Ctrl+Z");
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (sender, args) => UndoRemoval(),
                (sender, args) => args.CanExecute = dismissed.Count != 0));
            Glass.On(feedbackLine, feedback, 0, 0);
            Glass.On(feedbackLine, undo, 0, 2);
            Glass.On(body, feedbackLine, 2, 0);
            close = Glass.Button("关闭");
            close.Click += (sender, args) => Close();
            removeButton = Glass.Button("移除");
            removeButton.Click += (sender, args) => RemoveSelection();
            open = Glass.Button("查看脚本", Glass.Primary, Brushes.White);
            open.Click += (sender, args) => OpenSelection();
            var actions = Glass.EqualButtons(31, 8, close, removeButton, open);
            actions.Margin = new Thickness(0, 9, 0, 0);
            Glass.On(body, actions, 3, 0);
            rows.SelectionChanged += (sender, args) =>
            {
                if (rows.SelectedItem != commandRow) commandRow = null;
                UpdateControls();
                Notice("");
            };
            rows.MouseDoubleClick += (sender, args) =>
            {
                var row = ItemsControl.ContainerFromElement(rows, args.OriginalSource as DependencyObject) as HistoryRow;
                if (row != null) inspect(row.Entry);
            };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape) { args.Handled = true; return; }
                if (!rows.IsKeyboardFocusWithin || args.Key != Key.Enter && args.Key != Key.Delete) return;
                args.Handled = true;
                if (rowCommand != Key.None || args.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
                rowCommand = args.Key;
                commandRow = rows.SelectedItem as HistoryRow;
            };
            PreviewKeyUp += (sender, args) =>
            {
                if (args.Key == Key.Escape) { args.Handled = true; Close(); return; }
                if (args.Key != Key.Enter && args.Key != Key.Delete) return;
                if (args.Key != rowCommand)
                {
                    if (rows.IsKeyboardFocusWithin) args.Handled = true;
                    return;
                }
                args.Handled = true;
                var armed = commandRow;
                rowCommand = Key.None;
                commandRow = null;
                if (armed == null || armed != rows.SelectedItem || !rows.IsKeyboardFocusWithin ||
                    Keyboard.Modifiers != ModifierKeys.None) return;
                if (args.Key == Key.Enter) inspect(armed.Entry);
                else RemoveSelection();
            };
            rows.IsKeyboardFocusWithinChanged += (sender, args) =>
            {
                if (rows.IsKeyboardFocusWithin) return;
                rowCommand = Key.None;
                commandRow = null;
            };
            Closed += (sender, args) => ReturnForeground();
            UpdateControls();
            Notice("");
        }

        internal double RowPitch
        {
            get
            {
                var scale = VisualTreeHelper.GetDpi(rows).DpiScaleY;
                return Math.Round(RowHeight * scale) / scale;
            }
        }

        internal double PreferredHeight(int count)
        {
            return 120 + Math.Min(6, Math.Max(1, count)) * RowPitch;
        }

        internal void FitVisibleRows(double availableHeight)
        {
            fittedCount = rows.Items.Count;
            ResizeForRows(Math.Min(6, Math.Max(1, fittedCount)), availableHeight, true);
        }

        private void ResizeForRows(int count, double availableHeight, bool canShrink)
        {
            UpdateLayout();
            if (scroll == null) scroll = Glass.FindScrollViewer(rows);
            if (scroll == null || scroll.ViewportHeight <= 0) return;
            var height = Math.Min(availableHeight, Height + Math.Ceiling(count * RowPitch + 2 - scroll.ViewportHeight));
            if (height == Height || (!canShrink && height < Height)) return;
            Height = height;
            UpdateLayout();
            Move(Position);
        }

        private void QueueCompactResize()
        {
            if (resizeQueued || !IsVisible || fittedCount > 2 && rows.Items.Count > 2) return;
            resizeQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                resizeQueued = false;
                if (!IsVisible) return;
                FitVisibleRows(Math.Max(180, Glass.Screen(Position).WorkingArea.Height / Scale - 16));
            }));
        }

        private RecentRepeat Selection
        {
            get { var row = rows.SelectedItem as HistoryRow; return row == null ? null : row.Entry; }
        }

        internal void RefreshRows(IReadOnlyList<RecentRepeat> entries, bool refreshTargets = false)
        {
            if (!SameOrder(entries)) ReconcileRows(entries);
            for (var index = 0; index < entries.Count; index++)
                ((HistoryRow)rows.Items[index]).Refresh(refreshTargets);
        }

        private bool SameOrder(IReadOnlyList<RecentRepeat> entries)
        {
            if (rows.Items.Count != entries.Count) return false;
            for (var index = 0; index < entries.Count; index++)
                if (((HistoryRow)rows.Items[index]).Entry != entries[index]) return false;
            return true;
        }

        private static bool Contains(IReadOnlyList<RecentRepeat> entries, RecentRepeat entry)
        {
            for (var index = 0; index < entries.Count; index++)
                if (entries[index] == entry) return true;
            return false;
        }

        private void ReconcileRows(IReadOnlyList<RecentRepeat> entries)
        {
            var formerCount = rows.Items.Count;
            var viewport = IsVisible ? ReadViewport(entries) : default(Viewport);
            var selected = rows.SelectedItem as HistoryRow;
            var selectedIndex = rows.SelectedIndex;
            var hasFocus = rows.IsKeyboardFocusWithin;
            for (var index = rows.Items.Count - 1; index >= 0; index--)
                if (!Contains(entries, ((HistoryRow)rows.Items[index]).Entry)) rows.Items.RemoveAt(index);
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                if (index < rows.Items.Count && ((HistoryRow)rows.Items[index]).Entry == entry) continue;
                HistoryRow row = null;
                for (var former = index + 1; former < rows.Items.Count; former++)
                {
                    row = (HistoryRow)rows.Items[former];
                    if (row.Entry != entry) { row = null; continue; }
                    rows.Items.RemoveAt(former);
                    break;
                }
                rows.Items.Insert(index, row ?? new HistoryRow(entry));
            }
            if (selected != null && rows.Items.Contains(selected)) rows.SelectedItem = selected;
            else if (rows.Items.Count > 0) rows.SelectedIndex = Math.Max(0, Math.Min(selectedIndex, rows.Items.Count - 1));
            if (hasFocus && !ReferenceEquals(rows.SelectedItem, Keyboard.FocusedElement)) FocusSelection();
            ApplyViewport(viewport);
            empty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateControls();
            if (formerCount != entries.Count) QueueCompactResize();
        }

        internal void RefreshTarget(IntPtr window, bool renamed)
        {
            Windows.WindowLife observed = null;
            string title = null;
            for (var index = 0; index < rows.Items.Count; index++)
            {
                var row = (HistoryRow)rows.Items[index];
                var handle = row.Entry.Offer.Handle;
                if (handle.Window != window) continue;
                if (renamed && observed != handle.Life && handle.IsCurrent)
                {
                    title = Windows.Title(window);
                    observed = handle.Life;
                }
                row.Refresh(true, observed == handle.Life ? title : null);
            }
        }

        private sealed class HistoryRow : ListBoxItem
        {
            public readonly RecentRepeat Entry;
            private readonly TextBlock caption, details, sample;
            private RepeatClickOffer shownOffer;

            public HistoryRow(RecentRepeat entry)
            {
                Entry = entry;
                Tag = entry;
                Height = RowHeight;
                var labels = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);
                labels.MinHeight = 47;
                labels.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                labels.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                caption = Glass.Text("", 12, Glass.Ink, true);
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                details = Glass.Text("", 11, Glass.Muted);
                Glass.On(labels, caption, 0, 0);
                Glass.On(labels, details, 0, 2);
                sample = Glass.Text(entry.Preview, 11, Glass.Muted);
                sample.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetColumnSpan(sample, 3);
                Glass.On(labels, sample, 1, 0);
                Content = labels;
            }

            public void Refresh(bool refreshTarget, string observedTitle = null)
            {
                var offer = Entry.Offer;
                if (offer == shownOffer && !refreshTarget) return;
                shownOffer = offer;
                var handle = offer.Handle;
                var current = handle.IsCurrent;
                var title = offer.Binding.NameFor(current ? handle.Window : IntPtr.Zero, current ? observedTitle : null);
                var description = offer.Pattern.Count + " 步 · " + (current ? offer.Pattern.Interval + " ms" : "草稿");
                var preview = Entry.Preview;
                if (caption.Text == title && details.Text == description && sample.Text == preview) return;
                caption.Text = title;
                details.Text = description;
                details.Foreground = current ? Glass.Muted : Glass.Gold;
                sample.Text = preview;
                var label = title + " · " + preview;
                Glass.Hint(this, label);
                AutomationProperties.SetName(this, label + " · " + description);
            }
        }

        private void OpenSelection()
        {
            var selection = Selection;
            if (selection != null) inspect(selection);
        }

        private void RemoveSelection()
        {
            var selection = Selection;
            if (selection == null || !remove(selection)) return;
            if (dismissed.Count == UndoLimit) dismissed.RemoveAt(0);
            dismissed.Add(selection);
            Notice("");
            if (Selection == null) undo.Focus();
            else FocusSelection();
        }

        private void UndoRemoval()
        {
            if (dismissed.Count == 0) return;
            var index = dismissed.Count - 1;
            var entry = dismissed[index];
            dismissed.RemoveAt(index);
            var restored = restore(entry);
            if (restored == null)
            {
                Notice("此应用的建议已暂停");
                if (Selection == null && dismissed.Count != 0) undo.Focus();
                else FocusSelection();
                return;
            }
            foreach (HistoryRow row in rows.Items)
                if (row.Entry == restored)
                {
                    rows.SelectedItem = row;
                    break;
                }
            Notice("");
            FocusSelection();
        }

        private void UpdateControls()
        {
            open.IsEnabled = removeButton.IsEnabled = Selection != null;
        }

        internal void FocusSelection()
        {
            var row = rows.SelectedItem as ListBoxItem;
            if (row == null) close.Focus();
            else
            {
                rows.ScrollIntoView(row);
                row.Focus();
            }
        }

        internal void Notice(string message)
        {
            var canUndo = dismissed.Count != 0;
            if (message.Length == 0 && canUndo)
                message = dismissed.Count == 1 ? "已移除" : "已移除 " + dismissed.Count + " 条";
            feedback.Text = message;
            undo.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
            var visibility = feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (feedbackLine.Visibility == visibility) return;
            feedbackLine.Visibility = visibility;
            QueueCompactResize();
        }

        private Viewport ReadViewport(IReadOnlyList<RecentRepeat> remaining = null)
        {
            if (scroll == null) scroll = Glass.FindScrollViewer(rows);
            if (scroll == null || rows.Items.Count == 0 || scroll.VerticalOffset <= 0) return default(Viewport);
            var offset = scroll.VerticalOffset;
            var rowHeight = RowPitch;
            var first = Math.Min((int)(offset / rowHeight), rows.Items.Count - 1);
            for (var index = first; index < rows.Items.Count; index++)
            {
                var row = (HistoryRow)rows.Items[index];
                if (remaining == null || Contains(remaining, row.Entry))
                    return new Viewport { Anchor = row, Offset = offset, Inset = index == first ? offset - first * rowHeight : 0 };
            }
            return new Viewport { Offset = offset };
        }

        private void ApplyViewport(Viewport viewport, bool keepSelection = false)
        {
            if (scroll == null || viewport.Offset <= 0) return;
            var index = viewport.Anchor == null ? -1 : rows.Items.IndexOf(viewport.Anchor);
            var rowHeight = RowPitch;
            var offset = index < 0 ? viewport.Offset : index * rowHeight + viewport.Inset;
            if (keepSelection && rows.SelectedIndex >= 0 && scroll.ViewportHeight > 0)
            {
                var top = rows.SelectedIndex * rowHeight;
                var lowest = top + rowHeight - scroll.ViewportHeight;
                offset = Math.Min(top, Math.Max(lowest, offset));
            }
            scroll.ScrollToVerticalOffset(offset);
        }

        internal void RememberViewport() { returnViewport = ReadViewport(); }

        internal void ReturnToViewport()
        {
            var availableHeight = Math.Max(180, Glass.Screen(Position).WorkingArea.Height / Scale - 16);
            if (fittedCount <= 2 || rows.Items.Count <= 2) FitVisibleRows(availableHeight);
            else ResizeForRows(2, availableHeight, false);
            FocusSelection();
            ApplyViewport(returnViewport, keepSelection: true);
            returnViewport = default(Viewport);
        }

        internal void RememberForeground() { previous = new ForegroundReturn(); }

        internal void ReturnForeground()
        {
            if (previous == null) return;
            previous.Dispose();
            previous = null;
        }
    }
}
