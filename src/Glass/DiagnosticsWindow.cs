using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class DiagnosticsWindow : GlassWindow
    {
        private enum Filter { All, Running, Ended, Incidents, Trials }

        internal sealed class ViewState
        {
            public ScreenPoint Position;
            public double Scroll, DetailScroll;
            public string Query;
            public int Filter, Caret, Selection;
            public long Selected, Details, Scope;
            public bool ScopeOnly, Live, QueryFocused, SettingsOwner, ProcessOwner, TaskOwner;
        }

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly RunJournal journal;
        private readonly long scope;
        private readonly DispatcherTimer timer;
        private readonly Grid listPage, detailPage, normalFooter, confirmFooter;
        private readonly TextBox query;
        private readonly TextBlock placeholder, empty, feedback, detailTitle, detailNumber;
        private readonly ListBox list;
        private readonly Button[] tabs;
        private readonly Button detailButton, copy, export, clear, undoClear;
        private readonly CheckBox live, scopeToggle;
        private readonly StackPanel detailFields;
        private readonly ScrollViewer detailScroll;
        private readonly TextBlock cycles, submitted, elapsed, waiting;
        private readonly Button cancelClear;
        private readonly List<RunReading> visible = new List<RunReading>();
        private RunRecord[] snapshot = new RunRecord[0];
        private RunRow[] rows = new RunRow[0];
        private RunRecord detailRun;
        private RunReading detailsReading;
        private Filter filter;
        private int revision = -1;
        private int refreshQueued;
        private bool refreshing, confirming, hasActive, watchingJournal;
        private string detailSignature;

        public DiagnosticsWindow(GlassWindow owner, RunJournal journal, bool topmost, long taskScope, ViewState initial = null)
            : base("运行记录", 560, 463, true, topmost)
        {
            this.journal = journal;
            scope = initial == null ? taskScope : initial.Scope;
            Owner = owner;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;

            var card = Glass.Card(new Thickness(16));
            var body = new DockPanel();
            card.Child = body;
            Content = card;
            var heading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            heading.Background = Brushes.Transparent;
            heading.MinHeight = 28;
            heading.Margin = new Thickness(0, 0, 0, 10);
            Glass.On(heading, Glass.Text("运行记录", 18, Glass.Ink, true), 0, 0);
            DragBy(heading);
            scopeToggle = Glass.DialogToggle("本任务", scope != 0 && (initial == null || initial.ScopeOnly));
            scopeToggle.Width = 82;
            scopeToggle.Height = 28;
            scopeToggle.Margin = new Thickness(8, 0, 0, 0);
            scopeToggle.Visibility = scope == 0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(scopeToggle, "只显示当前任务的运行记录");
            Glass.On(heading, scopeToggle, 0, 1);
            DockPanel.SetDock(heading, Dock.Top);
            body.Children.Add(heading);

            var footer = new StackPanel();
            feedback = Glass.Text("", 11, Glass.Muted);
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            footer.Children.Add(Glass.DialogStatus(feedback, 28));
            var footRows = new Grid();
            detailButton = MakeButton("详情", () => { if (detailRun == null) OpenSelected(); else BackToList(); });
            copy = MakeButton("复制", Copy);
            export = MakeButton("导出…", Export);
            normalFooter = Glass.EqualButtons(35, 8, detailButton, copy, export, MakeButton("关闭", Close));
            cancelClear = MakeButton("取消", CancelClear);
            confirmFooter = Glass.EqualButtons(35, 8, cancelClear, MakeButton("清空记录", ConfirmClear));
            confirmFooter.Visibility = Visibility.Collapsed;
            footRows.Children.Add(normalFooter);
            footRows.Children.Add(confirmFooter);
            footer.Children.Add(footRows);
            DockPanel.SetDock(footer, Dock.Bottom);
            body.Children.Add(footer);

            listPage = StackPage(3);
            var tabLabels = new[] { "全部", "进行中", "已结束", "异常", "试跑" };
            tabs = tabLabels.Select((label, index) => MakeButton(label, () => SelectFilter((Filter)index))).ToArray();
            var tabRow = Glass.EqualButtons(29, 8, tabs);
            tabRow.Margin = new Thickness(0, 0, 0, 8);
            Glass.On(listPage, tabRow, 0, 0);

            var searchRow = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            var tools = TaskPanel.Columns(new GridLength(60), new GridLength(8), new GridLength(60), new GridLength(8),
                new GridLength(60), new GridLength(8), new GridLength(60));
            searchRow.Margin = new Thickness(0, 0, 0, 8);
            query = new TextBox { MaxLength = 100, FontFamily = Glass.Font, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(query, "查找运行记录");
            var searchFrame = new Grid();
            searchFrame.Children.Add(Glass.DialogField(query, new Thickness(9, 0, 9, 0)));
            placeholder = Glass.Text("查找记录", 11, Glass.Muted);
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(10, 0, 0, 0);
            searchFrame.Children.Add(placeholder);
            Glass.On(searchRow, searchFrame, 0, 0);
            live = Glass.DialogToggle("实时", initial == null || initial.Live);
            live.Height = 30;
            AutomationProperties.SetName(live, "实时刷新运行记录");
            Glass.On(tools, live, 0, 0);
            var refresh = MakeButton("刷新", () => RefreshRows(true));
            Glass.Hint(refresh, "刷新运行记录（F5）");
            refresh.Height = 30;
            Glass.On(tools, refresh, 0, 2);
            clear = MakeButton("清空…", AskClear);
            clear.Height = 30;
            Glass.On(tools, clear, 0, 4);
            undoClear = MakeButton("撤销", UndoClear);
            undoClear.Height = 30;
            AutomationProperties.SetName(undoClear, "撤销清空运行记录");
            Glass.On(tools, undoClear, 0, 6);
            Glass.On(searchRow, tools, 0, 2);
            searchRow.Height = 30;
            Glass.On(listPage, searchRow, 1, 0);

            list = new ListBox { FontFamily = Glass.Font, FontSize = 12, SelectedValuePath = "Id" };
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            AutomationProperties.SetName(list, "运行记录列表");
            list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
<Grid MinHeight='43'>
 <Grid.ColumnDefinitions>
  <ColumnDefinition Width='58'/><ColumnDefinition Width='8'/><ColumnDefinition Width='*'/>
  <ColumnDefinition Width='8'/><ColumnDefinition Width='1*'/><ColumnDefinition Width='8'/><ColumnDefinition Width='64'/>
 </Grid.ColumnDefinitions>
 <TextBlock Text='{Binding When}' Foreground='#586983' VerticalAlignment='Center'/>
 <StackPanel Grid.Column='2' VerticalAlignment='Center'>
  <TextBlock Text='{Binding Title}' ToolTip='{Binding Title}' TextTrimming='CharacterEllipsis'/>
  <TextBlock Text='{Binding Source}' FontSize='10.5' Foreground='#586983' TextTrimming='CharacterEllipsis'/>
 </StackPanel>
 <TextBlock Grid.Column='4' Text='{Binding Status}' Foreground='{Binding StatusColor}' TextTrimming='CharacterEllipsis'
  ToolTip='{Binding Status}' TextAlignment='Center' VerticalAlignment='Center'/>
 <TextBlock Grid.Column='6' Text='{Binding Rounds}' Foreground='#586983' TextTrimming='CharacterEllipsis'
  ToolTip='{Binding Rounds}' TextAlignment='Center' VerticalAlignment='Center'/>
</Grid>
</DataTemplate>");
            var listArea = new Grid();
            listArea.Children.Add(Glass.DialogList(list));
            empty = Glass.Text("", 12, Glass.Muted);
            empty.TextAlignment = TextAlignment.Center;
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.IsHitTestVisible = false;
            listArea.Children.Add(empty);
            Glass.On(listPage, listArea, 2, 0);

            detailPage = StackPage(3);
            detailPage.Visibility = Visibility.Collapsed;
            var detailHeading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            detailHeading.Margin = new Thickness(0, 0, 0, 8);
            detailTitle = Glass.Text("", 13, Glass.Ink, true);
            detailTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            detailNumber = Glass.Text("", 11, Glass.Muted);
            detailNumber.Margin = new Thickness(8, 0, 0, 0);
            Glass.On(detailHeading, detailTitle, 0, 0);
            Glass.On(detailHeading, detailNumber, 0, 1);
            Glass.On(detailPage, detailHeading, 0, 0);

            var stats = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8),
                new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star),
                new GridLength(8), new GridLength(1, GridUnitType.Star));
            stats.Margin = new Thickness(0, 0, 0, 8);
            Glass.On(stats, Metric("完成轮次", out cycles), 0, 0);
            Glass.On(stats, Metric("提交步数", out submitted), 0, 2);
            Glass.On(stats, Metric("经过时间", out elapsed), 0, 4);
            Glass.On(stats, Metric("等待时间", out waiting), 0, 6);
            Glass.On(detailPage, stats, 1, 0);
            detailFields = new StackPanel();
            detailScroll = new ScrollViewer { Content = detailFields, Height = Double.NaN,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Glass.StyleVerticalScrollBars(detailScroll);
            var factsFrame = Glass.Tile("#F8FAFD", 10, new Thickness(1, 4, 1, 4));
            factsFrame.BorderBrush = Glass.MutedLine;
            factsFrame.BorderThickness = new Thickness(1);
            factsFrame.Child = detailScroll;
            Glass.On(detailPage, factsFrame, 2, 0);

            var pages = new Grid();
            pages.Children.Add(listPage);
            pages.Children.Add(detailPage);
            body.Children.Add(pages);
            if (initial != null)
            {
                filter = (Filter)initial.Filter;
                query.Text = initial.Query;
            }
            PaintTabs();
            UpdatePlaceholder();
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (sender, args) => RefreshRows(false);
            live.Checked += (sender, args) => UpdateLive();
            live.Unchecked += (sender, args) => UpdateLive();
            IsVisibleChanged += (sender, args) => UpdateLive();
            Closed += (sender, args) => SetJournalWatch(false);
            PreviewKeyDown += OnKey;
            query.TextChanged += (sender, args) => { UpdatePlaceholder(); RefreshRows(true); };
            scopeToggle.Checked += (sender, args) => RefreshRows(true);
            scopeToggle.Unchecked += (sender, args) => RefreshRows(true);
            list.SelectionChanged += (sender, args) => { if (!refreshing) UpdateButtons(); };
            list.MouseDoubleClick += (sender, args) =>
            {
                if (ItemsControl.ContainerFromElement(list, args.OriginalSource as DependencyObject) is ListBoxItem)
                    OpenSelected();
            };
            Loaded += (sender, args) => { FitWorkingArea(); KeepOnScreen(); };
            LocationChanged += (sender, args) => { if (IsLoaded && IsVisible) FitWorkingArea(); };
            RefreshRows(true);
            if (initial != null) RestoreView(initial);
        }

        internal void FitWorkingArea()
        {
            var area = Glass.Screen(Position).WorkingArea;
            Width = Math.Max(1, Math.Min(560, area.Width / Scale - 12));
            Height = Math.Max(1, Math.Min(463, area.Height / Scale - 12));
        }

        public ViewState CaptureView()
        {
            var selection = list.SelectedItem as RunRow;
            var scroll = FindScroll(list);
            return new ViewState { Position = Position, Scroll = scroll == null ? 0 : scroll.VerticalOffset,
                Query = query.Text, Filter = (int)filter, Selected = selection == null ? 0 : selection.Id,
                Details = detailRun == null ? 0 : detailRun.Id, Scope = scope, ScopeOnly = scopeToggle.IsChecked == true,
                Live = live.IsChecked == true, SettingsOwner = Owner is SettingsDialog, TaskOwner = Owner is TaskPanel,
                ProcessOwner = Owner is GlassWindow && !(Owner is SettingsDialog) && !(Owner is TaskPanel),
                DetailScroll = detailScroll.VerticalOffset, QueryFocused = query.IsKeyboardFocusWithin,
                Caret = query.SelectionStart, Selection = query.SelectionLength };
        }

        private void RestoreView(ViewState initial)
        {
            if (initial.Selected != 0 && rows.Any(row => row.Id == initial.Selected)) list.SelectedValue = initial.Selected;
            var details = snapshot.FirstOrDefault(record => record.Id == initial.Details);
            if (details != null) ShowDetails(details, false);
            Loaded += (sender, args) =>
            {
                var scroll = FindScroll(list);
                if (scroll != null) scroll.ScrollToVerticalOffset(initial.Scroll);
                if (details != null) detailScroll.ScrollToVerticalOffset(initial.DetailScroll);
                if (details == null && initial.QueryFocused)
                {
                    query.Focus();
                    query.Select(initial.Caret, initial.Selection);
                }
                else if (detailButton.IsEnabled) detailButton.Focus();
            };
        }

        private static Grid StackPage(int rows)
        {
            var result = new Grid();
            for (var i = 0; i < rows; i++)
                result.RowDefinitions.Add(new RowDefinition { Height = i < rows - 1 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            return result;
        }

        private static Button MakeButton(string caption, Action action)
        {
            var button = Glass.Button(caption);
            button.Click += (sender, args) => action();
            return button;
        }

        private static Border Metric(string label, out TextBlock value)
        {
            var tile = Glass.Tile("#F1F4F9", 10, new Thickness(4, 6, 4, 6));
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var caption = Glass.Text(label, 10.5, Glass.Muted);
            caption.TextAlignment = TextAlignment.Center;
            content.Children.Add(caption);
            value = Glass.Text("", 14, Glass.Ink, true);
            value.TextAlignment = TextAlignment.Center;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            content.Children.Add(value);
            tile.Child = content;
            return tile;
        }

        private void UpdatePlaceholder()
        {
            placeholder.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateLive()
        {
            SetJournalWatch(IsVisible && live.IsChecked == true);
        }

        private void SetJournalWatch(bool active)
        {
            if (watchingJournal == active) return;
            watchingJournal = active;
            if (active)
            {
                journal.Changed += QueueJournalRefresh;
                RefreshRows(true);
            }
            else
            {
                journal.Changed -= QueueJournalRefresh;
                timer.Stop();
            }
        }

        private void QueueJournalRefresh()
        {
            if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref refreshQueued, 0);
                if (watchingJournal) RefreshRows(false);
            }));
        }

        private void UpdatePolling()
        {
            timer.IsEnabled = watchingJournal && (detailRun == null ? hasActive : detailsReading.Metrics.EndedAt == 0);
        }

        private void SelectFilter(Filter next)
        {
            if (filter == next) return;
            filter = next;
            PaintTabs();
            RefreshRows(true);
        }

        private void PaintTabs()
        {
            for (var i = 0; i < tabs.Length; i++)
            {
                var selected = i == (int)filter;
                tabs[i].Background = selected ? Glass.Fill("#E4EDF9") : Glass.Fill("#F0F1F3");
                tabs[i].Foreground = selected ? Glass.Blue : Glass.Ink;
                AutomationProperties.SetItemStatus(tabs[i], selected ? "已选中" : "");
            }
        }

        private void RefreshRows(bool force)
        {
            if (detailRun != null)
            {
                if (force || detailsReading.Metrics.EndedAt == 0) RefreshDetail();
                return;
            }
            var current = journal.Revision;
            if (!force && revision == current && !hasActive) return;
            if (revision != current)
            {
                snapshot = journal.Snapshot();
                revision = current;
            }
            var needle = query.Text.Trim();
            var numberQuery = needle.Length != 0 && (needle[0] == '#' || needle[0] == '＃');
            long number = 0;
            if (numberQuery) Int64.TryParse(RepeatTiming.NormalizeNumber(needle.Substring(1), false), NumberStyles.None, Invariant, out number);
            var searchTime = needle.IndexOf(':') >= 0 || needle.IndexOf('-') >= 0;
            var scopeOnly = scopeToggle.IsChecked == true;
            visible.Clear();
            var now = Stopwatch.GetTimestamp();
            var totalCycles = 0L;
            var totalSteps = 0L;
            hasActive = false;
            foreach (var record in snapshot)
            {
                if (scopeOnly && record.TaskId != scope || numberQuery && record.Id != number ||
                    filter == Filter.Trials && !record.IsTrial) continue;
                var complete = record.IsComplete;
                if (filter == Filter.Running && complete || filter == Filter.Ended && !complete) continue;
                if (!complete) hasActive = true;
                var reading = new RunReading(record, now);
                var stats = reading.Metrics;
                if (filter == Filter.Running && stats.EndedAt != 0 ||
                    filter == Filter.Incidents && !RunReport.IsIncident(stats)) continue;
                if (!numberQuery && !MatchesText(record, stats, needle, searchTime)) continue;
                totalCycles += stats.Cycles;
                totalSteps += stats.Steps;
                visible.Add(reading);
            }
            UpdateRows();

            empty.Text = snapshot.Length == 0 ? "还没有运行记录" : "没有匹配的记录";
            empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!confirming && detailRun == null && (force || feedback.Foreground == Glass.Muted))
            {
                var status = rows.Length == 0 ? "" : rows.Length + " 条 · " + totalCycles + " 轮 · " + totalSteps + " 步";
                if (force || feedback.ToolTip == null) Notice(status, false, false);
            }
            UpdateButtons();
            UpdatePolling();
        }

        private static bool MatchesText(RunRecord record, RunDiagnostics metrics, string needle, bool searchTime)
        {
            if (needle.Length == 0) return true;
            return Contains(record.Title, needle) || Contains(record.ProfileName, needle) || Contains(record.GroupName, needle) ||
                Contains(record.AnonymousTask, needle) || searchTime && Contains(record.StartSearch, needle) ||
                Contains(RunReport.SourceText(record.Source), needle) || Contains(RunReport.Status(metrics), needle);
        }

        private static bool Contains(string text, string value)
        {
            return text != null && text.IndexOf(value, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void UpdateRows()
        {
            var today = DateTime.Today;
            var index = 0;
            if (visible.Count == rows.Length)
            {
                while (index < rows.Length && rows[index].Id == visible[index].Record.Id) index++;
                if (index == rows.Length)
                {
                    for (index = 0; index < rows.Length; index++) rows[index].Refresh(visible[index], today);
                    return;
                }
            }
            var previous = new Dictionary<long, RunRow>(rows.Length);
            foreach (var row in rows) previous.Add(row.Id, row);
            var next = new RunRow[visible.Count];
            for (index = 0; index < next.Length; index++)
            {
                var reading = visible[index];
                RunRow row;
                if (previous.TryGetValue(reading.Record.Id, out row)) row.Refresh(reading, today);
                else row = new RunRow(reading, today);
                next[index] = row;
            }
            SetRows(next);
        }

        private void SetRows(RunRow[] next)
        {
            var former = list.SelectedValue;
            var scroll = FindScroll(list);
            var offset = scroll == null ? 0 : scroll.VerticalOffset;
            var oldIndex = offset > 0 ? Math.Min((int)offset, rows.Length - 1) : -1;
            var anchor = oldIndex >= 0 ? rows[oldIndex].Id : 0;
            refreshing = true;
            rows = next;
            list.ItemsSource = rows;
            if (former != null && rows.Any(row => Equals(row.Id, former))) list.SelectedValue = former;
            else if (rows.Length != 0) list.SelectedIndex = 0;
            refreshing = false;
            if (anchor != 0 && scroll != null)
            {
                var index = Array.FindIndex(rows, row => row.Id == anchor);
                scroll.ScrollToVerticalOffset(index < 0 ? offset : index);
            }
        }

        private static ScrollViewer FindScroll(DependencyObject host)
        {
            if (host == null) return null;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(host); i++)
            {
                var child = VisualTreeHelper.GetChild(host, i);
                var scroll = child as ScrollViewer ?? FindScroll(child);
                if (scroll != null) return scroll;
            }
            return null;
        }

        private void UpdateButtons()
        {
            detailButton.IsEnabled = (detailRun != null || list.SelectedItem != null) && !confirming;
            copy.IsEnabled = export.IsEnabled = (detailRun != null || rows.Length != 0) && !confirming;
            clear.IsEnabled = !confirming && snapshot.Any(item => item.IsComplete);
            undoClear.IsEnabled = !confirming && journal.CanUndoClear;
        }

        private void OpenSelected()
        {
            var selected = list.SelectedItem as RunRow;
            if (selected != null && !confirming) ShowDetails(selected.Record, true);
        }

        private void ShowDetails(RunRecord record, bool focus)
        {
            detailRun = record;
            detailSignature = null;
            detailTitle.Text = record.Title;
            Glass.Hint(detailTitle, record.Title);
            detailNumber.Text = "#" + record.Id.ToString(Invariant);
            listPage.Visibility = Visibility.Collapsed;
            detailPage.Visibility = Visibility.Visible;
            detailButton.Content = "返回";
            scopeToggle.Visibility = Visibility.Collapsed;
            detailScroll.ScrollToTop();
            RefreshDetail();
            Notice("", false, false);
            UpdateButtons();
            if (focus) detailButton.Focus();
        }

        private void BackToList()
        {
            detailRun = null;
            detailPage.Visibility = Visibility.Collapsed;
            listPage.Visibility = Visibility.Visible;
            detailButton.Content = "详情";
            scopeToggle.Visibility = scope == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshRows(true);
            list.Focus();
        }

        private void RefreshDetail()
        {
            var record = detailRun;
            var now = Stopwatch.GetTimestamp();
            detailsReading = new RunReading(record, now);
            UpdatePolling();
            var metrics = detailsReading.Metrics;
            var duration = RunReport.Elapsed(metrics, now);
            cycles.Text = metrics.Cycles.ToString("N0", Invariant);
            submitted.Text = metrics.Steps.ToString("N0", Invariant);
            elapsed.Text = RunReport.Duration(duration);
            waiting.Text = RunReport.WaitDuration(metrics.WaitTicks);

            var fields = new List<KeyValuePair<string, string>>();
            fields.Add(Fact("状态", RunReport.Status(metrics)));
            fields.Add(Fact("启动方式", RunReport.SourceText(record.Source)));
            if (!String.IsNullOrEmpty(record.GroupName)) fields.Add(Fact("分组", record.GroupName));
            if (record.ScheduledFor.HasValue)
                fields.Add(Fact("预约时间", record.ScheduledFor.Value.ToLocalTime().ToString("MM-dd HH:mm:ss", Invariant)));
            if (!String.IsNullOrEmpty(record.ProfileName)) fields.Add(Fact("配置", record.ProfileName));
            fields.Add(Fact("开始", record.Start.ToString("MM-dd HH:mm:ss.fff", Invariant)));
            if (metrics.EndedAt != 0) fields.Add(Fact("结束", record.Start.AddMilliseconds(duration).ToString("MM-dd HH:mm:ss.fff", Invariant)));
            fields.Add(Fact("设定间隔", RepeatTiming.Store(record.Interval) + " ms"));
            if (record.Delay != 0) fields.Add(Fact("启动延迟", RunReport.Duration(record.Delay)));
            fields.Add(Fact("轮次限制", record.Limit == 0 ? "不限" : record.Limit.ToString("N0", Invariant) + " 轮"));
            var first = RunReport.FirstOutput(metrics);
            if (first.HasValue) fields.Add(Fact("首次提交", RunReport.Duration(first.Value)));
            if (metrics.TimingSamples != 0)
            {
                fields.Add(Fact("计时样本", metrics.TimingSamples.ToString("N0", Invariant) + " 步"));
                fields.Add(Fact("唤醒延迟", RunReport.Timing(metrics.WakeDelayTicks, metrics.MaxWakeDelayTicks, metrics.TimingSamples)));
                fields.Add(Fact("提交准备", RunReport.Timing(metrics.PrepareTicks, metrics.MaxPrepareTicks, metrics.TimingSamples)));
            }
            if (metrics.Pauses != 0)
                fields.Add(Fact("暂停", metrics.Pauses + " 次 · " + RunReport.Duration(RunReport.PauseTime(metrics, now))));
            AddCount(fields, "动作更新", metrics.ActionChanges);
            AddCount(fields, "目标更新", metrics.TargetChanges);
            AddCount(fields, "等待目标恢复", metrics.Lost);
            AddCount(fields, "等待窗口响应", metrics.Busy);
            AddCount(fields, "等待接收权限", metrics.Blocked);
            AddTimedWait(fields, "等待目标前台", metrics.Background, metrics.ForegroundWaitTicks);
            AddTimedWait(fields, "等待用户空闲", metrics.UserActive, metrics.IdleWaitTicks);
            AddTimedWait(fields, "等待同窗按键", metrics.InputHeld, metrics.InputHoldWaitTicks);
            AddCount(fields, "发送重试", metrics.Contended - metrics.InputHeld);
            var signature = String.Join("\n", fields.Select(field => field.Key));
            if (signature == detailSignature)
            {
                for (var index = 0; index < fields.Count; index++)
                {
                    var row = (Grid)detailFields.Children[index];
                    var value = (TextBlock)row.Children[1];
                    if (value.Text != fields[index].Value) value.Text = fields[index].Value;
                }
                return;
            }
            detailSignature = signature;
            detailFields.Children.Clear();
            foreach (var field in fields)
            {
                var row = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star));
                row.Margin = new Thickness(10, 4, 10, 4);
                var label = Glass.Text(field.Key, 11, Glass.Muted);
                var value = Glass.Text(field.Value, 11, Glass.Ink);
                value.TextAlignment = TextAlignment.Right;
                value.TextWrapping = TextWrapping.Wrap;
                Glass.On(row, label, 0, 0);
                Glass.On(row, value, 0, 2);
                detailFields.Children.Add(row);
            }
        }

        private static KeyValuePair<string, string> Fact(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }

        private static void AddCount(ICollection<KeyValuePair<string, string>> rows, string label, long count)
        {
            if (count != 0) rows.Add(Fact(label, count.ToString("N0", Invariant) + " 次"));
        }

        private static void AddTimedWait(ICollection<KeyValuePair<string, string>> rows, string label, long count, long ticks)
        {
            if (ticks == 0) { AddCount(rows, label, count); return; }
            var time = RunReport.WaitDuration(ticks);
            var value = count == 0 ? time : count.ToString("N0", Invariant) + " 次 · " + time;
            rows.Add(Fact(label, value));
        }

        private void AskClear()
        {
            confirming = true;
            listPage.IsEnabled = scopeToggle.IsEnabled = false;
            normalFooter.Visibility = Visibility.Collapsed;
            confirmFooter.Visibility = Visibility.Visible;
            Notice("清空全部已结束记录？", true, false);
            UpdateButtons();
            cancelClear.Focus();
        }

        private void CancelClear()
        {
            confirming = false;
            listPage.IsEnabled = scopeToggle.IsEnabled = true;
            normalFooter.Visibility = Visibility.Visible;
            confirmFooter.Visibility = Visibility.Collapsed;
            RefreshRows(true);
            clear.Focus();
        }

        private void ConfirmClear()
        {
            var count = journal.ClearCompleted();
            CancelClear();
            Notice("已清空 " + count + " 条记录");
            if (undoClear.IsEnabled) undoClear.Focus();
            else if (!clear.IsEnabled) query.Focus();
        }

        private void UndoClear()
        {
            if (confirming || detailRun != null) return;
            var restored = journal.UndoClear();
            if (restored == 0) return;
            RefreshRows(true);
            Notice("已恢复 " + restored + " 条记录");
            if (rows.Length != 0) list.Focus();
            else query.Focus();
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                if (args.IsRepeat) return;
                if (confirming) CancelClear();
                else if (detailRun != null) BackToList();
                else if (query.IsKeyboardFocusWithin && query.Text.Length != 0) query.Clear();
                else Close();
                return;
            }
            if (args.IsRepeat || confirming) return;
            if (args.Key == Key.F5) { args.Handled = true; RefreshRows(true); }
            else if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && detailRun == null)
            {
                args.Handled = true;
                query.Focus();
                query.SelectAll();
            }
            else if (args.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && detailRun == null &&
                !query.IsKeyboardFocusWithin && undoClear.IsEnabled)
            {
                args.Handled = true;
                UndoClear();
            }
            else if (args.Key == Key.Enter && (list.IsKeyboardFocusWithin || query.IsKeyboardFocusWithin))
            {
                args.Handled = true;
                OpenSelected();
            }
        }

        private string BuildExport(bool csv)
        {
            var records = detailRun == null ? rows.Select(row => row.Reading) : new[] { detailsReading };
            return csv ? RunReport.Csv(records) : RunReport.Text(records);
        }

        private void Copy()
        {
            Perform(() => Clipboard.SetText(BuildExport(false)), "已复制报告");
        }

        private void Export()
        {
            var file = new SaveFileDialog { FileName = "ArcGlow-运行记录", Filter = "文本报告 (*.txt)|*.txt|CSV 表格 (*.csv)|*.csv",
                AddExtension = true, DefaultExt = ".txt", OverwritePrompt = true };
            using (new ForegroundReturn()) if (file.ShowDialog(this) != true) return;
            var csv = file.FilterIndex == 2 || String.Equals(System.IO.Path.GetExtension(file.FileName), ".csv", StringComparison.OrdinalIgnoreCase);
            Perform(() => SaveExport(file.FileName, csv), "已导出报告");
        }

        private void SaveExport(string path, bool csv) { LayoutFile.WriteTextAtomically(path, BuildExport(csv)); }

        private void Perform(Action action, string success)
        {
            try { action(); Notice(success); }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                Notice(error.Message, true);
            }
        }

        private void Notice(string text, bool warning = false, bool keep = true)
        {
            feedback.Text = text;
            feedback.Foreground = warning ? Glass.Gold : Glass.Muted;
            Glass.Hint(feedback, keep ? text : null);
        }

        private sealed class RunRow : INotifyPropertyChanged
        {
            public RunReading Reading { get; private set; }
            public RunRecord Record { get { return Reading.Record; } }
            public long Id { get { return Record.Id; } }
            public string Title { get { return Record.Title; } }
            public string Source { get { return RunReport.SourceText(Record.Source); } }
            public string When { get; private set; }
            public string Status { get; private set; }
            public string Rounds { get; private set; }
            public Brush StatusColor { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;
            private DateTime displayedOn;

            public RunRow(RunReading reading, DateTime today)
            {
                Refresh(reading, today);
            }

            public void Refresh(RunReading next, DateTime today)
            {
                var previous = Reading.Metrics;
                Reading = next;
                var metrics = next.Metrics;
                var status = RunReport.Status(metrics);
                var color = RunReport.IsIncident(metrics) ? Glass.Gold : metrics.EndedAt == 0 ? Glass.Blue : Glass.Muted;
                if (displayedOn != today)
                {
                    displayedOn = today;
                    var start = Record.Start;
                    var when = start.ToString(start.Date == today ? "HH:mm:ss" : "MM-dd", Invariant);
                    if (When != when) { When = when; Notify("When"); }
                }
                if (Status != status) { Status = status; Notify("Status"); }
                if (Rounds == null || previous.Cycles != metrics.Cycles)
                {
                    Rounds = metrics.Cycles.ToString("N0", Invariant) + " 轮";
                    Notify("Rounds");
                }
                if (StatusColor != color) { StatusColor = color; Notify("StatusColor"); }
            }

            private void Notify(string property)
            {
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs(property));
            }
        }
    }
}
