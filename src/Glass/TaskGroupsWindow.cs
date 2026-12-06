using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassClicker
{
    internal sealed class TaskGroupsWindow : GlassWindow
    {
        internal const string Glyph = "M2 3 H12 V6 H2 Z M2 8 H12 V11 H2 Z M4 4.5 H4.1 M4 9.5 H4.1";
        private readonly Workbench host;
        private readonly Action returnForeground;
        private readonly ListBox groups;
        private readonly StackPanel members, choices;
        private readonly Grid browse, editor, confirmation;
        private readonly Grid browseActions, emptyActions, editActions, dissolveActions;
        private readonly Border scheduleLine, feedbackLine;
        private readonly TextBlock title, groupTotal, summary, empty, feedback, dissolveText, scheduleStatus;
        private readonly Button create, edit, start, pause, resume, stop, roundStop, dissolve, keepGroup, schedule;
        private RoundStopAction roundStopAction;
        private readonly TextBox groupName;
        private readonly DispatcherTimer hiddenRefresh;
        private readonly ClickTask[] known = new ClickTask[LayoutFile.MaxJobs];
        private readonly string[] knownGroups = new string[LayoutFile.MaxJobs];
        private readonly Dictionary<ClickTask, CheckBox> draftMembers = new Dictionary<ClickTask, CheckBox>();
        private readonly List<MemberRow> memberRows = new List<MemberRow>();
        private int knownCount = -1;
        private int shownReady = -1, shownRunning = -1, shownPaused = -1, shownMembers = -1;
        private bool shownReserved;
        private bool rebuilding;
        private string editedGroup;
        private GroupRow stoppingGroup;

        public TaskGroupsWindow(Workbench host, Action returnForeground)
            : base("任务分组", 478, 444, true, host.AlwaysOnTop)
        {
            this.host = host;
            this.returnForeground = returnForeground;
            var card = Glass.Card(new Thickness(16));
            var root = new DockPanel();
            card.Child = root;
            Content = card;

            var heading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            heading.MinHeight = 32;
            heading.Margin = new Thickness(0, 0, 0, 10);
            heading.Background = Brushes.Transparent;
            title = Glass.Text("任务分组", 17, Glass.Ink, true);
            create = MakeButton("新建分组", () => OpenEditor(null));
            create.Height = 30;
            Glass.On(heading, title, 0, 0);
            Glass.On(heading, create, 0, 2);
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);
            DragBy(heading);

            start = MakeButton("启动", StartSelected, true);
            pause = MakeButton("暂停", () => PauseSelected(true));
            resume = MakeButton("继续", () => PauseSelected(false));
            stop = MakeButton("停止", StopSelected);
            roundStop = MakeButton("本轮后停", ApplyRoundStopSelected);
            schedule = MakeButton("预约启动", EditReservation);
            edit = MakeButton("编辑分组", () => OpenEditor(Selected));
            browseActions = new Grid();
            browseActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            browseActions.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            browseActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Glass.On(browseActions, Glass.EqualButtons(32, 8, start, pause, resume, stop), 0, 0);
            Glass.On(browseActions, Glass.EqualButtons(32, 8, MakeButton("关闭", Close), schedule, edit, roundStop), 2, 0);
            emptyActions = Glass.EqualButtons(32, 8, MakeButton("关闭", Close));
            var save = MakeButton("保存分组", SaveEditor, true);
            save.IsDefault = true;
            editActions = Glass.EqualButtons(32, 8, MakeButton("取消", ExitEditor), save);
            keepGroup = MakeButton("返回", CancelDissolve);
            dissolveActions = Glass.EqualButtons(32, 8, keepGroup, MakeButton("确认解散", DoDissolve, true));
            var actions = new Grid();
            foreach (var row in new[] { browseActions, emptyActions, editActions, dissolveActions })
                actions.Children.Add(row);
            var footer = new StackPanel();
            scheduleStatus = Glass.Text("", 11, Glass.Muted);
            scheduleStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            scheduleLine = Glass.DialogStatus(scheduleStatus, 27);
            scheduleLine.Visibility = Visibility.Collapsed;
            footer.Children.Add(scheduleLine);
            feedback = Glass.Text("", 11, Glass.Muted);
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            feedbackLine = Glass.DialogStatus(feedback, 27);
            footer.Children.Add(feedbackLine);
            footer.Children.Add(actions);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var pages = new Grid();
            root.Children.Add(pages);
            browse = TaskPanel.Columns(new GridLength(150), new GridLength(10), new GridLength(1, GridUnitType.Star));
            browse.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            browse.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            groupTotal = Glass.Text("", 11, Glass.Muted);
            groupTotal.Margin = new Thickness(0, 1, 0, 7);
            Glass.On(browse, groupTotal, 0, 0);
            groups = new ListBox { FontFamily = Glass.Font, FontSize = 12 };
            AutomationProperties.SetName(groups, "任务分组列表");
            groups.SelectionChanged += (sender, args) => { if (!rebuilding) SelectMembers(); };
            Glass.On(browse, Glass.DialogList(groups), 1, 0);
            summary = Glass.Text("", 11, Glass.Muted);
            summary.Margin = new Thickness(0, 1, 0, 7);
            Glass.On(browse, summary, 0, 2);
            members = new StackPanel();
            Glass.On(browse, Scroll(members, "组内任务"), 1, 2);
            pages.Children.Add(browse);
            empty = Glass.Text("暂无分组", 13, Glass.Muted, true);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            pages.Children.Add(empty);

            editor = new Grid();
            editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            editor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var nameRow = TaskPanel.Columns(new GridLength(77), new GridLength(8), new GridLength(1, GridUnitType.Star));
            nameRow.Height = 35;
            Glass.On(nameRow, Glass.Text("分组名称", 12, Glass.Muted), 0, 0);
            groupName = new TextBox { FontFamily = Glass.Font, FontSize = 13, MaxLength = JobName.Maximum,
                VerticalContentAlignment = VerticalAlignment.Center };
            groupName.TextChanged += (sender, args) => SetFeedback("");
            AutomationProperties.SetName(groupName, "分组名称");
            Glass.On(nameRow, Glass.DialogField(groupName, new Thickness(9, 0, 9, 0)), 0, 2);
            Glass.On(editor, nameRow, 0, 0);

            var chooserHeading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star),
                new GridLength(73), new GridLength(7), new GridLength(73), new GridLength(7), new GridLength(73));
            chooserHeading.Margin = new Thickness(0, 9, 0, 6);
            Glass.On(chooserHeading, Glass.Text("选择任务", 12, Glass.Muted), 0, 0);
            dissolve = MakeButton("解散分组", ConfirmDissolve);
            var all = MakeButton("全选", () => SelectAll(true));
            var clear = MakeButton("清空", () => SelectAll(false));
            dissolve.Height = all.Height = clear.Height = 27;
            Glass.On(chooserHeading, dissolve, 0, 1);
            Glass.On(chooserHeading, all, 0, 3);
            Glass.On(chooserHeading, clear, 0, 5);
            Glass.On(editor, chooserHeading, 1, 0);
            choices = new StackPanel();
            Glass.On(editor, Scroll(choices, "可选任务"), 2, 0);
            pages.Children.Add(editor);

            confirmation = new Grid();
            dissolveText = Glass.Text("", 15, Glass.Ink, true);
            dissolveText.TextAlignment = TextAlignment.Center;
            dissolveText.TextWrapping = TextWrapping.Wrap;
            dissolveText.Margin = new Thickness(20);
            dissolveText.VerticalAlignment = VerticalAlignment.Center;
            confirmation.Children.Add(dissolveText);
            pages.Children.Add(confirmation);

            hiddenRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
            hiddenRefresh.Tick += (sender, args) => Refresh();
            Closed += (sender, args) => hiddenRefresh.Stop();
            ContentRendered += (sender, args) => Refresh();
            PreviewKeyDown += (sender, args) =>
            {
                if (args.IsRepeat && (args.Key == Key.Enter || args.Key == Key.Space && Keyboard.FocusedElement is ButtonBase))
                {
                    args.Handled = true;
                    return;
                }
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (args.IsRepeat) return;
                if (confirmation.Visibility == Visibility.Visible) CancelDissolve();
                else if (editor.Visibility == Visibility.Visible) ExitEditor();
                else Close();
            };
            ShowPage(browse);
            Refresh();
        }

        private static Button MakeButton(string text, Action action, bool primary = false)
        {
            var button = primary ? Glass.Button(text, Glass.Primary, Brushes.White) : Glass.Button(text);
            button.Click += (sender, args) => action();
            return button;
        }

        private static Border Scroll(StackPanel panel, string name)
        {
            panel.Margin = new Thickness(5);
            var viewer = new ScrollViewer { Content = panel, Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            AutomationProperties.SetName(viewer, name);
            Glass.StyleVerticalScrollBars(viewer);
            var border = Glass.Tile("#F8FAFD", 10, new Thickness(0));
            border.BorderBrush = Glass.MutedLine;
            border.BorderThickness = new Thickness(1);
            border.Child = viewer;
            return border;
        }

        private GroupRow Selected
        {
            get
            {
                var item = groups.SelectedItem as ListBoxItem;
                return item == null ? null : (GroupRow)item.Tag;
            }
        }

        internal void Refresh()
        {
            if (editor.Visibility == Visibility.Visible || confirmation.Visibility == Visibility.Visible) return;
            var tasks = host.GroupTasks;
            var changed = knownCount != tasks.Count;
            for (var i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                changed |= known[i] != task || knownGroups[i] != task.GroupName;
                known[i] = task;
                knownGroups[i] = task.GroupName;
            }
            if (changed)
            {
                Array.Clear(known, tasks.Count, known.Length - tasks.Count);
                Array.Clear(knownGroups, tasks.Count, knownGroups.Length - tasks.Count);
                knownCount = tasks.Count;
                BuildGroups(Selected == null ? null : Selected.Name);
            }
            create.IsEnabled = tasks.Count != 0;
            empty.Text = tasks.Count == 0 ? "暂无任务" : "暂无分组";
            RefreshMembers();
        }

        private void BuildGroups(string earlier)
        {
            rebuilding = true;
            groups.Items.Clear();
            var rows = new Dictionary<string, GroupRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var task in host.GroupTasks)
            {
                if (task.GroupName == null) continue;
                GroupRow row;
                if (!rows.TryGetValue(task.GroupName, out row))
                {
                    row = new GroupRow(task.GroupName);
                    groups.Items.Add(row.Item);
                    rows.Add(task.GroupName, row);
                }
                row.Tasks.Add(task);
            }
            foreach (var row in rows.Values) row.Count.Text = row.Tasks.Count + " 枚";
            groupTotal.Text = rows.Count + " 组";
            GroupRow previous;
            if (earlier != null && rows.TryGetValue(earlier, out previous)) groups.SelectedItem = previous.Item;
            else groups.SelectedIndex = groups.Items.Count == 0 ? -1 : 0;
            rebuilding = false;
            SelectMembers();
        }

        private void SelectMembers()
        {
            members.Children.Clear();
            memberRows.Clear();
            var selected = Selected;
            if (selected != null)
            {
                foreach (var task in selected.Tasks)
                {
                    var row = new MemberRow(task);
                    memberRows.Add(row);
                    members.Children.Add(row.Card);
                }
            }
            SetFeedback("");
            RefreshMembers();
        }

        private void RefreshMembers()
        {
            var running = 0;
            var paused = 0;
            var resumable = 0;
            var ready = 0;
            var pausable = 0;
            var roundRequests = 0;
            var roundCancels = 0;
            var hasBoundMember = false;
            foreach (var row in memberRows)
            {
                var state = row.Task.Worker.State;
                var bound = row.Task.Target != null && row.Task.Target.Window != IntPtr.Zero;
                hasBoundMember |= bound;
                var readyToStart = !state.HasSession && bound;
                if (readyToStart) ready++;
                if (state.Running) running++;
                if (state.Phase == RunPhase.Paused) paused++;
                if (state.Phase == RunPhase.Paused && !state.PausedForEditing && !state.PausedForSystem) resumable++;
                if (state.Running || state.PausedForEditing || state.PausedForSystem) pausable++;
                var nextRoundStop = state.HasSession ? row.Task.Worker.ReadControls().RoundStop : RoundStopAction.None;
                if (nextRoundStop == RoundStopAction.Request) roundRequests++;
                if (nextRoundStop == RoundStopAction.Cancel) roundCancels++;
                row.Update(state, readyToStart, nextRoundStop == RoundStopAction.Cancel);
            }
            var selected = Selected;
            var show = selected != null;
            var reservation = show ? host.PendingGroupStart(selected.Name) : null;
            var reserved = reservation != null;
            foreach (ListBoxItem item in groups.Items)
            {
                var group = (GroupRow)item.Tag;
                group.ShowReservation(host.PendingGroupStart(group.Name));
            }
            browse.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            browseActions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            emptyActions.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (shownMembers != memberRows.Count || shownRunning != running || shownPaused != paused)
            {
                shownMembers = memberRows.Count;
                shownRunning = running;
                shownPaused = paused;
                summary.Text = shownMembers + " 枚 · " + running + " 进行中 · " + paused + " 暂停";
            }
            if (shownReady != ready || shownReserved != reserved)
            {
                shownReady = ready;
                shownReserved = reserved;
                start.Content = ready == 0 ? "启动" : (reserved ? "立即启动 " : "启动 ") + ready + " 枚";
            }
            start.IsEnabled = ready != 0 && host.CanStartTaskGroup;
            pause.IsEnabled = pausable != 0;
            resume.IsEnabled = resumable != 0;
            stop.IsEnabled = running + paused != 0 || reserved;
            stop.Content = reserved && running + paused == 0 ? "取消预约" : "停止";
            roundStopAction = roundRequests > 0 && roundRequests + roundCancels == running + paused ?
                RoundStopAction.Request : roundCancels > 0 ? RoundStopAction.Cancel : RoundStopAction.None;
            roundStop.IsEnabled = roundStopAction != RoundStopAction.None;
            roundStop.Content = roundStopAction == RoundStopAction.Cancel ? "撤销停止" : "本轮后停";
            schedule.Content = reserved ? "修改预约" : "预约启动";
            schedule.IsEnabled = reserved || hasBoundMember;
            edit.IsEnabled = show;
            bool warning;
            var note = host.ReadGroupScheduleNote(show ? selected.Name : null, out warning);
            var message = reserved && !warning ? selected.ReservationSummary : note ?? "";
            scheduleLine.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (scheduleStatus.Text != message) scheduleStatus.Text = message;
            var ink = warning ? Glass.Gold : Glass.Muted;
            if (scheduleStatus.Foreground != ink) scheduleStatus.Foreground = ink;
            RefreshFeedbackVisibility();
            if (stoppingGroup != null && selected != stoppingGroup) stoppingGroup = null;
            if (stoppingGroup != null && running + paused == 0)
            {
                stoppingGroup = null;
                SetFeedback("组内输出已停止");
            }
            if (IsVisible && host.FloatingInterfaceHidden && running + paused != 0) hiddenRefresh.Start();
            else hiddenRefresh.Stop();
        }

        private void StartSelected()
        {
            var selection = Selected;
            if (selection == null) return;
            string failure;
            var started = host.StartTaskGroup(selection.Name, out failure);
            if (started != 0)
            {
                SetFeedback("已启动 " + started + " 枚");
                returnForeground();
            }
            else SetFeedback(failure ?? "组内暂无可启动任务。", true);
            Refresh();
        }

        private void PauseSelected(bool pauseGroup)
        {
            var selection = Selected;
            if (selection == null) return;
            host.PauseTaskGroup(selection.Name, pauseGroup);
            SetFeedback(pauseGroup ? "已暂停组内输出" : "已继续组内输出");
            if (!pauseGroup) returnForeground();
        }

        private void StopSelected()
        {
            var selection = Selected;
            if (selection == null) return;
            var active = selection.Tasks.Any(task => task.Worker.State.HasSession);
            stoppingGroup = active ? selection : null;
            SetFeedback(active ? "正在停止组内输出" : "");
            host.StopTaskGroup(selection.Name);
            Refresh();
        }

        private void ApplyRoundStopSelected()
        {
            var selection = Selected;
            var action = roundStopAction;
            if (selection == null || action == RoundStopAction.None) return;
            var applied = host.ApplyGroupRoundStop(selection.Name, action);
            if (applied != 0)
                SetFeedback(action == RoundStopAction.Request ? "已安排 " + applied + " 枚本轮后停" : "已撤销 " + applied + " 项停止");
            Refresh();
        }

        private void EditReservation()
        {
            var selection = Selected;
            if (selection == null) return;
            SetFeedback("");
            host.EditGroupStartTime(selection.Name, this);
            Refresh();
        }

        private void OpenEditor(GroupRow selection)
        {
            editedGroup = selection == null ? null : selection.Name;
            groupName.Text = editedGroup ?? "";
            choices.Children.Clear();
            draftMembers.Clear();
            foreach (var task in host.GroupTasks)
            {
                var selected = Workbench.InGroup(task, editedGroup);
                var caption = task.DisplayName;
                if (!selected && task.GroupName != null) caption += " · " + task.GroupName;
                var choice = Glass.DialogToggle(caption, selected);
                choice.MinHeight = 32;
                choice.Margin = new Thickness(0, 0, 0, 3);
                choice.HorizontalContentAlignment = HorizontalAlignment.Left;
                choice.Padding = new Thickness(9, 0, 0, 0);
                var label = Glass.Text(caption, 12, Glass.Ink, true);
                label.MaxWidth = Width - 110;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                choice.Content = label;
                Glass.Hint(choice, caption);
                choice.Checked += (sender, args) => SetFeedback("");
                choice.Unchecked += (sender, args) => SetFeedback("");
                AutomationProperties.SetName(choice, caption);
                draftMembers.Add(task, choice);
                choices.Children.Add(choice);
            }
            dissolve.Visibility = editedGroup == null ? Visibility.Hidden : Visibility.Visible;
            ShowPage(editor);
            title.Text = editedGroup == null ? "新建分组" : "编辑分组";
            groupName.Focus();
            groupName.SelectAll();
        }

        private void SelectAll(bool selected)
        {
            foreach (var item in draftMembers.Values) item.IsChecked = selected;
        }

        private void SaveEditor()
        {
            string saved;
            try
            {
                saved = host.ApplyTaskGroup(editedGroup, groupName.Text,
                    draftMembers.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray());
            }
            catch (FormatException error)
            {
                SetFeedback(error.Message, true);
                return;
            }
            ExitEditor();
            foreach (ListBoxItem item in groups.Items)
            {
                if (!String.Equals(((GroupRow)item.Tag).Name, saved, StringComparison.OrdinalIgnoreCase)) continue;
                groups.SelectedItem = item;
                groups.ScrollIntoView(item);
                break;
            }
            SetFeedback("分组已保存");
        }

        private void ConfirmDissolve()
        {
            if (editedGroup == null) return;
            dissolveText.Text = "解散「" + editedGroup + "」？";
            ShowPage(confirmation);
            title.Text = "解散分组";
            keepGroup.Focus();
        }

        private void CancelDissolve()
        {
            ShowPage(editor);
            title.Text = "编辑分组";
            dissolve.Focus();
        }

        private void DoDissolve()
        {
            host.DissolveTaskGroup(editedGroup);
            ExitEditor();
            SetFeedback("分组已解散");
        }

        private void ExitEditor()
        {
            editedGroup = null;
            draftMembers.Clear();
            choices.Children.Clear();
            title.Text = "任务分组";
            ShowPage(browse);
            Refresh();
            if (Selected != null) Selected.Item.Focus();
            else create.Focus();
        }

        private void ShowPage(Grid page)
        {
            var showingGroups = page == browse;
            browse.Visibility = showingGroups ? Visibility.Visible : Visibility.Collapsed;
            editor.Visibility = page == editor ? Visibility.Visible : Visibility.Collapsed;
            confirmation.Visibility = page == confirmation ? Visibility.Visible : Visibility.Collapsed;
            editActions.Visibility = editor.Visibility;
            dissolveActions.Visibility = confirmation.Visibility;
            create.Visibility = showingGroups ? Visibility.Visible : Visibility.Hidden;
            if (showingGroups) RefreshMembers();
            else
            {
                empty.Visibility = browseActions.Visibility = emptyActions.Visibility = scheduleLine.Visibility = Visibility.Collapsed;
                hiddenRefresh.Stop();
            }
            SetFeedback("");
        }

        private void SetFeedback(string message, bool warning = false)
        {
            var ink = warning ? Glass.Gold : Glass.Muted;
            if (feedback.Text != message || feedback.Foreground != ink)
            {
                feedback.Text = message;
                feedback.Foreground = ink;
                Glass.Hint(feedback, message);
            }
            RefreshFeedbackVisibility();
        }

        private void RefreshFeedbackVisibility()
        {
            feedbackLine.Visibility = scheduleLine.Visibility == Visibility.Visible && feedback.Text.Length == 0
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private sealed class GroupRow
        {
            public readonly string Name;
            public readonly List<ClickTask> Tasks = new List<ClickTask>();
            public readonly ListBoxItem Item;
            public readonly TextBlock Count;
            private readonly FrameworkElement clock;
            private GroupStartReservation displayed;
            private int displayedCount;
            public string ReservationSummary { get; private set; }

            public GroupRow(string name)
            {
                Name = name;
                var row = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(4),
                    new GridLength(12), new GridLength(4), GridLength.Auto);
                var caption = Glass.Text(name, 12, Glass.Ink, true);
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                Glass.Hint(caption, name);
                Count = Glass.Text("", 10, Glass.Muted);
                clock = Glass.LineIcon("M12 7 A5 5 0 1 1 2 7 A5 5 0 1 1 12 7 M7 4 V7 L9 8",
                    Glass.Primary, 12, 12, 1.25);
                clock.Visibility = Visibility.Hidden;
                Glass.On(row, caption, 0, 0);
                Glass.On(row, clock, 0, 2);
                Glass.On(row, Count, 0, 4);
                Item = new ListBoxItem { Content = row, Tag = this };
                AutomationProperties.SetName(Item, name);
            }

            public void ShowReservation(GroupStartReservation reservation)
            {
                var count = reservation == null ? 0 : reservation.Count;
                if (displayed == reservation && displayedCount == count) return;
                displayed = reservation;
                displayedCount = count;
                clock.Visibility = reservation == null ? Visibility.Hidden : Visibility.Visible;
                var time = reservation == null ? null : reservation.When.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                ReservationSummary = time == null ? "" : "预约 " + time + " · " + count + " 枚";
                AutomationProperties.SetHelpText(Item, ReservationSummary);
                AutomationProperties.SetName(Item, time == null ? Name : Name + " · 预约 " + time);
            }
        }

        private sealed class MemberRow
        {
            public readonly ClickTask Task;
            public readonly Border Card;
            private readonly TextBlock name, target, status;
            private readonly string fallbackName;

            public MemberRow(ClickTask task)
            {
                Task = task;
                fallbackName = "任务 " + (task.Color + 1);
                var columns = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
                name = Glass.Text("", 12, Glass.Ink, true);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                target = Glass.Text("", 10.5, Glass.Muted);
                target.TextTrimming = TextTrimming.CharacterEllipsis;
                var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(name);
                labels.Children.Add(target);
                status = Glass.Text("", 10.5, Glass.Muted);
                Glass.On(columns, labels, 0, 0);
                Glass.On(columns, status, 0, 2);
                Card = Glass.Tile("#FFFFFF", 10, new Thickness(9, 5, 9, 5));
                Card.MinHeight = 42;
                Card.Margin = new Thickness(0, 0, 0, 4);
                Card.Child = columns;
            }

            public void Update(RunState state, bool ready, bool roundStopPending)
            {
                SetText(name, Task.Name ?? fallbackName);
                var destination = state.HasSession ? Task.RunningTarget : Task.Target;
                target.Visibility = destination == null ? Visibility.Collapsed : Visibility.Visible;
                if (destination != null) SetText(target, destination.Name);
                string label;
                switch (state.Phase)
                {
                    case RunPhase.Active: label = "运行中"; break;
                    case RunPhase.Delay: label = "等待启动"; break;
                    case RunPhase.Waiting: label = "等待输出"; break;
                    case RunPhase.Paused:
                        label = state.PausedForSystem ? "系统暂停" : state.PausedForEditing ? "编辑暂停" : "已暂停";
                        break;
                    case RunPhase.Complete: label = state.Detail ?? "已完成"; break;
                    case RunPhase.Stopped: label = "已停止"; break;
                    default: label = ready ? "待启动" : Task.Target == null ? "未绑定" : "窗口离线"; break;
                }
                if (roundStopPending) label = state.Phase == RunPhase.Paused ? label + " · 本轮后停" : "本轮后停";
                if (status.Text != label) status.Text = label;
            }

            private static void SetText(TextBlock text, string value)
            {
                if (text.Text == value) return;
                text.Text = value;
                Glass.Hint(text, value);
            }
        }
    }
}
