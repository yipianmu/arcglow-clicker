using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class ProfileTaskWindow : GlassWindow
    {
        internal sealed class ViewState
        {
            public ScreenPoint Position;
            public SavedLayout Layout;
            public string Source, Search;
            public int[] Selection;
            public bool Targets, Hotkeys, Replacing;
            public int? Detail;
            public double Scroll, DetailScroll;
        }

        private readonly SavedLayout layout;
        private readonly string source, sourceFile;
        private readonly Func<int> freeSlots;
        private readonly Func<int> pendingReservations;
        private readonly Func<ProfileSelection, ProfileMergePlan> plan;
        private readonly Func<ProfileSelection, string> join, save;
        private readonly Action replace;
        private readonly TaskRow[] rows;
        private readonly HashSet<int> selected = new HashSet<int>();
        private readonly ListBox list;
        private readonly TextBox search, sourceText;
        private readonly TextBlock placeholder, feedback, empty, availability, detailTitle, detailSettings;
        private readonly CheckBox retainTargets, retainKeys;
        private readonly Button add, export, store, all, clear, details, replaceButton, cancelReplace;
        private readonly Grid selectionPage, detailPage, normalActions, detailActions, confirmActions;
        private bool filtering, replacing;
        private int shownSlots = -1;
        private TaskRow detail;

        public ProfileTaskWindow(ProfileDialog owner, SavedLayout layout, string source, string sourceFile,
            Func<int> freeSlots, Func<ProfileSelection, ProfileMergePlan> plan, Func<ProfileSelection, string> join,
            Func<ProfileSelection, string> save, Action replace, ViewState restored = null, Func<int> pendingReservations = null)
            : base("配置任务", 518, 444, true, owner.Topmost)
        {
            this.layout = layout;
            this.pendingReservations = pendingReservations;
            this.source = source;
            this.sourceFile = sourceFile;
            this.freeSlots = freeSlots;
            this.plan = plan;
            this.join = join;
            this.save = save;
            this.replace = replace;
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.Manual;
            rows = layout.Jobs.Select((job, index) => new TaskRow(index, job)).ToArray();

            var card = Glass.Card(new Thickness(16));
            var body = new DockPanel();
            card.Child = body;
            Content = card;
            var heading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            heading.Background = Brushes.Transparent;
            heading.Margin = new Thickness(0, 0, 0, 10);
            heading.Height = 28;
            var title = Glass.Text(DisplayName(source), 17, Glass.Ink, true);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            Glass.Hint(title, title.Text);
            Glass.On(heading, title, 0, 0);
            availability = Glass.Text("", 11, Glass.Muted);
            Glass.On(heading, availability, 0, 2);
            DockPanel.SetDock(heading, Dock.Top);
            body.Children.Add(heading);
            DragBy(heading);

            feedback = Glass.Text("", 11, Glass.Muted);
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            add = Button("加入所选", Join, true);
            export = Button("导出…", Export);
            store = Button("另存配置", Save);
            normalActions = Glass.EqualButtons(34, 8, Button("返回", Close), export, store, add);
            detailActions = Glass.EqualButtons(34, 8, Button("返回", CloseDetail), Button("复制动作", CopyAction));
            cancelReplace = Button("取消", CancelReplacement);
            confirmActions = Glass.EqualButtons(34, 8, cancelReplace,
                Button("确认切换", () => { if (this.replace != null) this.replace(); }, true));
            var footer = new StackPanel();
            footer.Children.Add(Glass.DialogStatus(feedback, 28));
            var actionStack = new Grid();
            actionStack.Children.Add(normalActions);
            actionStack.Children.Add(detailActions);
            actionStack.Children.Add(confirmActions);
            footer.Children.Add(actionStack);
            DockPanel.SetDock(footer, Dock.Bottom);
            body.Children.Add(footer);

            selectionPage = new Grid();
            selectionPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            selectionPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            selectionPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var searchBar = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(74),
                new GridLength(8), new GridLength(74));
            searchBar.Height = 30;
            searchBar.Margin = new Thickness(0, 0, 0, 8);
            search = new TextBox { FontFamily = Glass.Font, FontSize = 12, MaxLength = 80,
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(search, "查找配置任务");
            var searchArea = new Grid();
            searchArea.Children.Add(Glass.DialogField(search, new Thickness(9, 0, 9, 0)));
            placeholder = Glass.Text("查找任务", 11, Glass.Muted);
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(10, 0, 0, 0);
            searchArea.Children.Add(placeholder);
            Glass.On(searchBar, searchArea, 0, 0);
            all = Button("全选结果", SelectVisible);
            clear = Button("清除所选", ClearSelected);
            all.Height = clear.Height = 30;
            Glass.On(searchBar, all, 0, 2);
            Glass.On(searchBar, clear, 0, 4);
            Glass.On(selectionPage, searchBar, 0, 0);

            list = new ListBox { SelectionMode = SelectionMode.Multiple, FontFamily = Glass.Font, FontSize = 12 };
            AutomationProperties.SetName(list, "配置中的任务");
            list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Grid MinHeight='42'>
  <Grid.ColumnDefinitions><ColumnDefinition Width='24'/><ColumnDefinition Width='1.2*'/><ColumnDefinition Width='10'/>
   <ColumnDefinition Width='*'/><ColumnDefinition Width='8'/><ColumnDefinition Width='79'/></Grid.ColumnDefinitions>
  <Border x:Name='Mark' Width='15' Height='15' HorizontalAlignment='Left' CornerRadius='4' BorderThickness='1' BorderBrush='#9CA9BC'>
   <Path x:Name='Tick' Data='M2 7 L5 10 L11 3' Stroke='#38649C' StrokeThickness='1.6' Visibility='Collapsed'/>
  </Border>
  <StackPanel Grid.Column='1' VerticalAlignment='Center'>
   <TextBlock Text='{Binding JoinedTitle}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis' ToolTip='{Binding Title}'/>
   <TextBlock Text='{Binding Action}' FontSize='10.5' Foreground='#586983' TextTrimming='CharacterEllipsis'/>
  </StackPanel>
  <StackPanel Grid.Column='3' VerticalAlignment='Center'>
   <TextBlock Text='{Binding Destination}' Foreground='#586983' TextTrimming='CharacterEllipsis' ToolTip='{Binding Target}'/>
   <TextBlock Text='{Binding ShortcutHint}' Foreground='#586983' FontSize='10.5' TextTrimming='CharacterEllipsis' ToolTip='{Binding ShortcutHint}'>
    <TextBlock.Style><Style TargetType='TextBlock'><Style.Triggers>
     <Trigger Property='Text' Value=''><Setter Property='Visibility' Value='Collapsed'/></Trigger>
    </Style.Triggers></Style></TextBlock.Style>
   </TextBlock>
  </StackPanel>
  <StackPanel Grid.Column='5' VerticalAlignment='Center'>
   <TextBlock Text='{Binding Interval}' TextAlignment='Center' TextTrimming='CharacterEllipsis'/>
   <TextBlock Text='{Binding Count}' TextAlignment='Center' Foreground='#586983' FontSize='10.5' TextTrimming='CharacterEllipsis'/>
  </StackPanel>
 </Grid>
 <DataTemplate.Triggers>
  <DataTrigger Binding='{Binding IsSelected, RelativeSource={RelativeSource AncestorType=ListBoxItem}}' Value='True'>
   <Setter TargetName='Mark' Property='Background' Value='#F5F9FF'/><Setter TargetName='Mark' Property='BorderBrush' Value='#7898C6'/>
   <Setter TargetName='Tick' Property='Visibility' Value='Visible'/>
  </DataTrigger>
 </DataTemplate.Triggers>
</DataTemplate>");
            var listArea = new Grid();
            listArea.Children.Add(Glass.DialogList(list));
            empty = Glass.Text("", 12, Glass.Muted);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.IsHitTestVisible = false;
            listArea.Children.Add(empty);
            Glass.On(selectionPage, listArea, 1, 0);

            var external = Path.IsPathRooted(source);
            var hasTargets = rows.Any(row => row.Job.Target != null);
            var hasKeys = rows.Any(row => row.Job.Hotkey != null);
            retainTargets = Glass.DialogToggle("保留绑窗", hasTargets && (restored == null ? !external : restored.Targets));
            retainTargets.IsEnabled = hasTargets;
            AutomationProperties.SetName(retainTargets, "保留所选任务的原窗口绑定");
            retainKeys = Glass.DialogToggle("保留快捷键", hasKeys && (restored == null ? !external : restored.Hotkeys));
            retainKeys.IsEnabled = hasKeys;
            AutomationProperties.SetName(retainKeys, "保留可用的任务快捷键");
            details = Button("查看动作", OpenDetail);
            replaceButton = Button("整份切换", AskReplacement);
            replaceButton.IsEnabled = replace != null;
            var tools = Glass.EqualButtons(30, 8, retainTargets, retainKeys, details, replaceButton);
            tools.Margin = new Thickness(0, 8, 0, 0);
            Glass.On(selectionPage, tools, 2, 0);

            detailPage = new Grid();
            detailPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            detailPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var facts = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            detailTitle = Glass.Text("", 14, Glass.Ink, true);
            detailTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            detailSettings = Glass.Text("", 11, Glass.Muted);
            detailSettings.TextWrapping = TextWrapping.Wrap;
            detailSettings.Margin = new Thickness(0, 3, 0, 0);
            facts.Children.Add(detailTitle);
            facts.Children.Add(detailSettings);
            Glass.On(detailPage, facts, 0, 0);
            sourceText = new TextBox { IsReadOnly = true, FontFamily = Glass.Font, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(sourceText, "任务动作原文");
            Glass.StyleVerticalScrollBars(sourceText);
            Glass.On(detailPage, Glass.DialogField(sourceText, new Thickness(10, 8, 10, 8)), 1, 0);

            var pages = new Grid();
            pages.Children.Add(selectionPage);
            pages.Children.Add(detailPage);
            body.Children.Add(pages);

            if (restored != null) selected.UnionWith(restored.Selection);
            else if (rows.Length == 1) selected.Add(rows[0].Index);
            search.Text = restored == null ? "" : restored.Search ?? "";
            search.TextChanged += (sender, args) => FilterRows();
            search.PreviewMouseLeftButtonDown += (sender, args) =>
            {
                if (FocusProtected && !search.IsKeyboardFocusWithin) args.Handled = FocusTextBox(search);
            };
            list.SelectionChanged += OnSelectionChanged;
            list.MouseDoubleClick += (sender, args) =>
            {
                var row = ItemsControl.ContainerFromElement(list, args.OriginalSource as DependencyObject) as ListBoxItem;
                if (row != null && row.Content is TaskRow)
                {
                    AddSelection((TaskRow)row.Content);
                    ShowDetail((TaskRow)row.Content);
                }
            };
            retainTargets.Checked += (sender, args) => RefreshPlan();
            retainTargets.Unchecked += (sender, args) => RefreshPlan();
            retainKeys.Checked += (sender, args) => RefreshPlan();
            retainKeys.Unchecked += (sender, args) => RefreshPlan();
            PreviewKeyDown += OnKey;
            Activated += (sender, args) => { if (detail == null && !replacing) RefreshPlan(); };
            Loaded += (sender, args) =>
            {
                FitWorkingArea();
                var origin = owner.Position;
                Move(restored == null ? new ScreenPoint(origin.X + 25, origin.Y + 22) : restored.Position);
                if (restored != null)
                {
                    var scroll = Glass.FindScrollViewer(list);
                    if (scroll != null) scroll.ScrollToVerticalOffset(restored.Scroll);
                    if (detail != null) sourceText.ScrollToVerticalOffset(restored.DetailScroll);
                }
            };
            LocationChanged += (sender, args) => { if (IsLoaded && IsVisible) FitWorkingArea(); };
            FilterRows();
            if (restored != null && restored.Detail.HasValue)
            {
                var row = rows.FirstOrDefault(item => item.Index == restored.Detail.Value);
                if (row != null) ShowDetail(row);
            }
            else if (restored != null && restored.Replacing) AskReplacement();
        }

        public static string DisplayName(string source)
        {
            return Path.IsPathRooted(source) ? Path.GetFileName(source) : source;
        }

        public string SaveTitle()
        {
            var name = DisplayName(source);
            if (!Path.IsPathRooted(source)) return name;
            return name.EndsWith(ProfileStore.Suffix, StringComparison.OrdinalIgnoreCase) ?
                name.Substring(0, name.Length - ProfileStore.Suffix.Length) : Path.GetFileNameWithoutExtension(name);
        }

        public ViewState CaptureView()
        {
            var scroll = Glass.FindScrollViewer(list);
            return new ViewState { Layout = layout, Source = sourceFile == null ? null : source,
                Position = Position, Search = search.Text,
                Selection = selected.OrderBy(index => index).ToArray(), Targets = retainTargets.IsChecked == true,
                Hotkeys = retainKeys.IsChecked == true, Detail = detail == null ? (int?)null : detail.Index,
                Replacing = replacing, Scroll = scroll == null ? 0 : scroll.VerticalOffset, DetailScroll = sourceText.VerticalOffset };
        }

        internal void FitWorkingArea()
        {
            var area = Glass.Screen(Position).WorkingArea;
            Width = Math.Max(1, Math.Min(518, area.Width / Scale - 12));
            Height = Math.Max(1, Math.Min(444, area.Height / Scale - 12));
        }

        public void ShowPreview()
        {
            ProtectFocus(true);
            Show();
            RaiseWithoutFocus();
        }

        private static Button Button(string caption, Action action, bool primary = false)
        {
            var button = primary ? Glass.Button(caption, Glass.Primary, Brushes.White) : Glass.Button(caption);
            button.Click += (sender, args) => action();
            return button;
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            if (args.IsRepeat)
            {
                if (args.Key == Key.Escape) args.Handled = true;
                return;
            }
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                if (replacing) CancelReplacement();
                else if (detail != null) CloseDetail();
                else if (search.IsKeyboardFocusWithin && search.Text.Length != 0) search.Clear();
                else Close();
            }
            else if (detail == null && !replacing && args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                if (FocusProtected) FocusTextBox(search);
                else { search.Focus(); search.SelectAll(); }
            }
            else if (detail == null && !replacing && args.Key == Key.Enter && list.IsKeyboardFocusWithin && details.IsEnabled)
            {
                args.Handled = true;
                OpenDetail();
            }
        }

        private void FilterRows()
        {
            var query = search.Text.Trim();
            filtering = true;
            var shown = query.Length == 0 ? rows : rows.Where(row => row.Matches(query)).ToArray();
            list.ItemsSource = shown;
            list.SelectedItems.Clear();
            foreach (var row in shown)
                if (selected.Contains(row.Index)) list.SelectedItems.Add(row);
            filtering = false;
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = rows.Length == 0 ? "这个配置里没有任务" : "没有匹配的任务";
            empty.Visibility = shown.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshPlan();
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (filtering) return;
            foreach (TaskRow row in args.RemovedItems) selected.Remove(row.Index);
            foreach (TaskRow row in args.AddedItems) selected.Add(row.Index);
            RefreshPlan();
        }

        private void SelectVisible()
        {
            selected.UnionWith(list.Items.Cast<TaskRow>().Select(row => row.Index));
            FilterRows();
        }

        private void ClearSelected()
        {
            selected.Clear();
            FilterRows();
        }

        private void AddSelection(TaskRow row)
        {
            selected.Add(row.Index);
            if (!list.SelectedItems.Contains(row)) list.SelectedItems.Add(row);
        }

        private void RefreshPlan()
        {
            shownSlots = freeSlots();
            availability.Text = "空位 " + shownSlots + " / " + LayoutFile.MaxJobs;
            var current = selected.Count == 0 ? null : plan(CreateSelection());
            var position = 0;
            foreach (var row in rows)
            {
                var joined = current != null && selected.Contains(row.Index) ? current.Jobs[position++] : null;
                row.ShowPlan(joined, retainTargets.IsChecked == true, retainKeys.IsChecked == true);
            }
            all.IsEnabled = list.Items.Cast<TaskRow>().Any(row => !selected.Contains(row.Index));
            clear.IsEnabled = selected.Count > 0;
            details.IsEnabled = selected.Count == 1;
            add.IsEnabled = current != null && current.Fits;
            store.IsEnabled = export.IsEnabled = current != null;
            selectionPage.IsHitTestVisible = !replacing;
            selectionPage.Opacity = replacing ? .62 : 1;
            KeyboardNavigation.SetTabNavigation(selectionPage, replacing ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
            selectionPage.Visibility = detail == null ? Visibility.Visible : Visibility.Collapsed;
            detailPage.Visibility = detail == null ? Visibility.Collapsed : Visibility.Visible;
            normalActions.Visibility = detail == null && !replacing ? Visibility.Visible : Visibility.Collapsed;
            detailActions.Visibility = detail != null ? Visibility.Visible : Visibility.Collapsed;
            confirmActions.Visibility = replacing ? Visibility.Visible : Visibility.Collapsed;
            if (detail != null || replacing) return;
            if (current == null) { Notice("", false); return; }
            var label = "已选 " + selected.Count + " 项";
            var shown = list.Items.Cast<TaskRow>().Count(row => selected.Contains(row.Index));
            if (shown != selected.Count) label += " · 筛选外 " + (selected.Count - shown) + " 项";
            if (!current.Fits) label += " · 超出空位 " + (selected.Count - current.Available) + " 项";
            if (current.Renamed > 0) label += " · " + current.Renamed + " 项同名";
            if (current.GroupsRenamed > 0) label += " · " + current.GroupsRenamed + " 组将避开同名";
            if (current.HotkeyConflicts > 0) label += " · " + current.HotkeyConflicts + " 个快捷键冲突";
            Notice(label, !current.Fits);
        }

        public void RefreshCapacity()
        {
            if (shownSlots != freeSlots()) RefreshPlan();
        }

        private void OpenDetail()
        {
            if (selected.Count == 1) ShowDetail(rows[selected.First()]);
        }

        private void ShowDetail(TaskRow row)
        {
            detail = row;
            detailTitle.Text = row.Title;
            Glass.Hint(detailTitle, row.Title);
            var job = row.Job;
            var settings = new List<string> { row.Interval, row.Count, row.Target };
            if (job.Delay > 0) settings.Add("启动延迟 " + job.Delay + " ms");
            if (job.Hold > 0 || job.ContinuousHold)
                settings.Add(job.ContinuousHold ? "持续按住" : "按住 " + job.Hold + " ms");
            if (job.RunSeconds > 0) settings.Add("限时 " + job.RunSeconds + " 秒");
            if (job.IntervalVariation > 0) settings.Add("抖动 " + job.IntervalVariation + " ms");
            if (job.ForegroundOnly) settings.Add("仅前台");
            if (job.IdleSeconds > 0) settings.Add("空闲 " + job.IdleSeconds + " 秒后输出");
            if (job.LostWindowSeconds > 0) settings.Add("失联 " + job.LostWindowSeconds + " 秒后停止");
            if (job.SkipGroupStart) settings.Add("跳过全部开始");
            if (job.Hotkey != null) settings.Add(job.Hotkey + " · " +
                (job.HotkeyMode == TaskShortcutMode.Once ? "单次" : job.HotkeyMode == TaskShortcutMode.WhileHeld ? "按住" : "启停"));
            detailSettings.Text = String.Join("  ·  ", settings);
            sourceText.Text = job.Action;
            sourceText.ScrollToHome();
            Notice("", false);
            RefreshPlan();
            if (IsVisible) detailActions.Children[0].Focus();
        }

        private void CloseDetail()
        {
            detail = null;
            RefreshPlan();
            if (!details.Focus()) list.Focus();
        }

        internal void AskReplacement()
        {
            if (replace == null) return;
            replacing = true;
            RefreshPlan();
            var pending = pendingReservations == null ? 0 : pendingReservations();
            if (pending != 0)
                Notice("将取消 " + pending + " 项分组预约，" + (rows.Length == 0 ? "停止输出并清空工作台。" : "停止输出并切换配置。"), true);
            else Notice(rows.Length == 0 ? "当前输出会停止，工作台将清空。" : "当前输出会停止，并切换整份配置。", true);
            cancelReplace.Focus();
        }

        private void CancelReplacement()
        {
            replacing = false;
            RefreshPlan();
            replaceButton.Focus();
        }

        private ProfileSelection CreateSelection()
        {
            return new ProfileSelection(layout, selected, retainTargets.IsChecked == true, retainKeys.IsChecked == true);
        }

        private void Join() { Perform(() => join(CreateSelection())); }
        private void Save() { Perform(() => "已保存「" + save(CreateSelection()) + "」"); }
        private void CopyAction() { Perform(() => { Clipboard.SetText(sourceText.Text); return "已复制动作"; }); }

        private void Export()
        {
            if (selected.Count == 0) return;
            var picker = new SaveFileDialog { Title = "导出所选任务", FileName = "弧光所选任务" + ProfileStore.Suffix,
                Filter = "连点器配置 (*.clicker.json)|*.clicker.json", DefaultExt = ProfileStore.Suffix,
                AddExtension = true, OverwritePrompt = true };
            using (new ForegroundReturn()) if (picker.ShowDialog(this) != true) return;
            Perform(() => { WriteSelection(picker.FileName); return "已导出 " + selected.Count + " 项"; });
        }

        private void WriteSelection(string destination)
        {
            if (sourceFile != null && String.Equals(Path.GetFullPath(destination), sourceFile, StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择与原配置不同的文件。");
            LayoutFile.Write(destination, CreateSelection().CreateProfile());
        }

        private void Perform(Func<string> operation)
        {
            try { var message = operation(); if (IsVisible) Notice(message, false); }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                RefreshPlan();
                Notice(error.Message, true);
            }
        }

        private void Notice(string message, bool warning)
        {
            feedback.Text = message;
            feedback.Foreground = warning ? Glass.Gold : Glass.Muted;
            Glass.Hint(feedback, message);
        }

        private sealed class TaskRow : INotifyPropertyChanged
        {
            public int Index { get; private set; }
            public SavedJob Job { get; private set; }
            public string Title { get; private set; }
            public string Action { get; private set; }
            public string Target { get; private set; }
            public string Interval { get; private set; }
            public string Count { get; private set; }
            public string JoinedTitle { get; private set; }
            public string Destination { get; private set; }
            public string ShortcutHint { get; private set; }
            public event PropertyChangedEventHandler PropertyChanged;

            public TaskRow(int index, SavedJob job)
            {
                Index = index;
                Job = job;
                Action = (job.CompiledAction ?? ActionSequence.Parse(job.Action)).Summary();
                Title = job.Name ?? Action;
                Target = job.Target == null ? "未绑定" : String.IsNullOrWhiteSpace(job.Target.Title) ? "已绑定" : job.Target.Title;
                Interval = RepeatTiming.Store(job.Interval) + " ms";
                Count = job.Infinite ? "无限轮" : job.Count.ToString("N0", CultureInfo.InvariantCulture) + " 轮";
            }

            public void ShowPlan(SavedJob joined, bool keepTargets, bool keepKeys)
            {
                var title = joined == null ? Title : joined.Name ?? Action;
                var destination = Job.Target == null || keepTargets ? Target : "待绑定";
                var shortcut = "";
                if (keepKeys && Job.Hotkey != null)
                    shortcut = joined != null && joined.Hotkey == null ? "快捷键冲突" : Job.Hotkey;
                if (JoinedTitle == title && Destination == destination && ShortcutHint == shortcut) return;
                JoinedTitle = title; Destination = destination; ShortcutHint = shortcut;
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs(null));
            }

            public bool Matches(string search)
            {
                return new[] { Title, Action, Target, Job.Hotkey, Job.Action }.Any(value =>
                    value != null && value.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0);
            }
        }
    }
}
