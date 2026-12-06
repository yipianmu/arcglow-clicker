using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FilePath = System.IO.Path;

namespace GlassClicker
{
    internal sealed class RepeatSuggestionsDialog : GlassWindow
    {
        private static readonly Brush SelectedFill = Glass.Fill("#E1EBF9");
        private readonly Workbench host;
        private readonly TextBlock state, empty, feedback;
        private readonly ListBox windows, applications;
        private readonly FrameworkElement windowFrame, applicationFrame;
        private readonly Button resume, resumeWindow, resumeAll, close, customPause;
        private readonly Button[] cadenceChoices, presentationChoices, presets, pauseListChoices;
        private bool showingApplications;
        internal SettingsDialog SettingsOwner { get; private set; }

        public RepeatSuggestionsDialog(Workbench host, SettingsDialog owner)
            : base("建议设置", 414, 409, true, host.AlwaysOnTop)
        {
            this.host = host;
            var card = Glass.Card(new Thickness(16));
            var body = new Grid();
            for (var row = 0; row < 8; row++)
                body.RowDefinitions.Add(new RowDefinition { Height = row == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            card.Child = body;
            Content = card;

            var title = Glass.Text(Title, 18, Glass.Ink, true);
            title.Margin = new Thickness(0, 0, 0, 7);
            title.Background = Brushes.Transparent;
            Glass.On(body, title, 0, 0);
            DragBy(title);

            var choices = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(16),
                new GridLength(1, GridUnitType.Star));
            choices.Margin = new Thickness(0, 2, 0, 11);
            cadenceChoices = new[]
            {
                MakeChoice("常规", CadenceHint(RepeatClickDetector.StandardGap), () => Notice(host.ChangeRepeatCadence(false))),
                MakeChoice("慢速", CadenceHint(RepeatClickDetector.SlowGap), () => Notice(host.ChangeRepeatCadence(true)))
            };
            presentationChoices = new[]
            {
                MakeChoice("卡片", "识别到重复点击时显示卡片", () => Notice(host.ChangeRepeatPresentation(false))),
                MakeChoice("托盘", "在托盘查看新建议", () => Notice(host.ChangeRepeatPresentation(true)))
            };
            Glass.On(choices, ChoiceGroup("识别节奏", cadenceChoices), 0, 0);
            Glass.On(choices, ChoiceGroup("提示方式", presentationChoices), 0, 2);
            Glass.On(body, choices, 1, 0);

            var stateRow = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            stateRow.MinHeight = 29;
            stateRow.Margin = new Thickness(0, 0, 0, 6);
            state = Glass.Text("", 12, Glass.Muted);
            AutomationProperties.SetName(state, "全局建议状态");
            resume = MakeButton("立即恢复", () => Notice(host.ResumeRepeatSuggestions()));
            resume.Height = 27;
            Glass.On(stateRow, state, 0, 0);
            Glass.On(stateRow, resume, 0, 2);
            Glass.On(body, stateRow, 2, 0);

            presets = new[] { 5, 10, 30 }.Select(minutes =>
            {
                var duration = TimeSpan.FromMinutes(minutes);
                var button = MakeButton(minutes.ToString(CultureInfo.InvariantCulture) + " 分钟",
                    () => Notice(host.PauseRepeatSuggestions(duration)));
                button.Tag = duration;
                return button;
            }).ToArray();
            customPause = MakeButton("自定", EditCustomPause);
            AutomationProperties.SetName(customPause, "自定暂停时长");
            Glass.On(body, Glass.EqualButtons(30, 8, presets.Concat(new[] { customPause }).ToArray()), 3, 0);

            pauseListChoices = new[]
            {
                MakeChoice("窗口", null, () => SelectPauseList(false)),
                MakeChoice("应用", null, () => SelectPauseList(true))
            };
            var listTabs = Glass.EqualButtons(28, 8, pauseListChoices);
            listTabs.Margin = new Thickness(0, 13, 0, 5);
            Glass.On(body, listTabs, 4, 0);

            var contents = new Grid();
            windows = new ListBox { FontFamily = Glass.Font, FontSize = 12 };
            AutomationProperties.SetName(windows, "已暂停建议的窗口");
            windowFrame = Glass.DialogList(windows);
            contents.Children.Add(windowFrame);
            applications = new ListBox { FontFamily = Glass.Font, FontSize = 12 };
            AutomationProperties.SetName(applications, "已暂停建议的应用");
            applicationFrame = Glass.DialogList(applications);
            applicationFrame.Visibility = Visibility.Collapsed;
            contents.Children.Add(applicationFrame);
            empty = Glass.Text("没有暂停的窗口", 12, Glass.Muted);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.IsHitTestVisible = false;
            contents.Children.Add(empty);
            Glass.On(body, contents, 5, 0);

            feedback = Glass.Text("", 11, Glass.Gold);
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            Glass.On(body, Glass.DialogStatus(feedback, 22), 6, 0);
            close = MakeButton("关闭", Close);
            OpenFromSettings(owner);
            resumeWindow = MakeButton("恢复此窗", () =>
            {
                if (showingApplications)
                {
                    var row = applications.SelectedItem as ListBoxItem;
                    if (row != null) Notice(host.ResumeRepeatApplication((string)row.Tag));
                    return;
                }
                var paused = SelectedWindow;
                if (paused == null) return;
                if (!host.ResumeRepeatWindow(paused)) RefreshControls(true);
                Notice(null);
            });
            resumeAll = MakeButton("恢复所有窗口", () =>
            {
                if (showingApplications) Notice(host.ResumeAllRepeatApplications());
                else
                {
                    host.ResumeAllRepeatWindows();
                    Notice(null);
                }
            });
            Glass.On(body, Glass.EqualButtons(31, 8, close, resumeWindow, resumeAll), 7, 0);
            windows.SelectionChanged += (sender, args) => UpdateSelection();
            applications.SelectionChanged += (sender, args) => UpdateSelection();

            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (!args.IsRepeat) Close();
            };
            Loaded += (sender, args) => close.Focus();
            RefreshControls(true);
        }

        internal void OpenFromSettings(SettingsDialog owner)
        {
            if (owner == null || owner == SettingsOwner) return;
            Owner = SettingsOwner = owner;
            close.Content = "返回";
        }

        private PausedRepeatWindow SelectedWindow
        {
            get
            {
                var selected = windows.SelectedItem as ListBoxItem;
                return selected == null ? null : selected.Tag as PausedRepeatWindow;
            }
        }

        internal void RefreshControls(bool windowsChanged)
        {
            var until = host.RepeatPauseResumeAt;
            var timeFormat = until.HasValue && until.Value.Date != DateTime.Now.Date ? "MM-dd HH:mm:ss" : "HH:mm:ss";
            state.Text = until.HasValue ? "暂停至 " + until.Value.ToString(timeFormat, CultureInfo.InvariantCulture) :
                host.RepeatSuggestionsEnabled ? "建议已开启" : "建议已关闭";
            resume.Visibility = until.HasValue ? Visibility.Visible : Visibility.Hidden;
            foreach (var preset in presets)
            {
                var selected = (TimeSpan)preset.Tag == host.RepeatPauseDuration;
                preset.IsEnabled = host.RepeatSuggestionsEnabled;
                SelectPreset(preset, selected);
            }
            SelectPair(cadenceChoices, host.SlowRepeatCadence);
            SelectPair(presentationChoices, host.TrayOnlyRepeatSuggestions);
            SelectPair(pauseListChoices, showingApplications);
            var customSelected = host.RepeatSuggestionsPaused && presets.All(preset => (TimeSpan)preset.Tag != host.RepeatPauseDuration);
            customPause.Content = customSelected ? new RepeatScope(0, (int)Math.Ceiling(host.RepeatPauseDuration.TotalSeconds)).Caption : "自定";
            customPause.IsEnabled = host.RepeatSuggestionsEnabled;
            SelectPreset(customPause, customSelected);
            if (windowsChanged)
            {
                RefreshWindows();
                RefreshApplications();
            }
            UpdateSelection();
        }

        private void EditCustomPause()
        {
            var seconds = (int)Math.Ceiling(host.RepeatPauseDuration.TotalSeconds);
            var dialog = new RepeatScopeValueDialog(this, new RepeatScope(0, seconds == 0 ? 600 : seconds),
                duration: true, titleOverride: "自定暂停");
            if (dialog.ShowDialog() == true) Notice(host.PauseRepeatSuggestions(TimeSpan.FromSeconds(dialog.Value.Seconds)));
            customPause.Focus();
        }

        private void SelectPauseList(bool showApplications)
        {
            showingApplications = showApplications;
            windowFrame.Visibility = showApplications ? Visibility.Collapsed : Visibility.Visible;
            applicationFrame.Visibility = showApplications ? Visibility.Visible : Visibility.Collapsed;
            SelectPair(pauseListChoices, showApplications);
            Notice(null);
            UpdateSelection();
        }

        private Button MakeChoice(string caption, string tooltip, Action apply)
        {
            var button = MakeButton(caption, apply);
            var label = new Grid { Width = 68 };
            label.Children.Add(new TextBlock { Text = caption, HorizontalAlignment = HorizontalAlignment.Center });
            var tick = Glass.Checkmark(Glass.Blue);
            tick.HorizontalAlignment = HorizontalAlignment.Left;
            label.Children.Add(tick);
            button.Content = label;
            button.Tag = tick;
            AutomationProperties.SetName(button, caption);
            Glass.Hint(button, tooltip);
            return button;
        }

        private static string CadenceHint(int maximumGap)
        {
            return "相邻点击最长间隔 " + (maximumGap / 1000m).ToString("0.#", CultureInfo.InvariantCulture) + " 秒";
        }

        private static StackPanel ChoiceGroup(string caption, Button[] buttons)
        {
            var group = new StackPanel();
            var heading = Glass.Text(caption, 12, Glass.Ink, true);
            heading.HorizontalAlignment = HorizontalAlignment.Center;
            heading.Margin = new Thickness(0, 0, 0, 4);
            group.Children.Add(heading);
            group.Children.Add(Glass.EqualButtons(30, 8, buttons));
            return group;
        }

        private static void SelectPair(Button[] buttons, bool alternate)
        {
            for (var index = 0; index < buttons.Length; index++)
            {
                var selected = index == (alternate ? 1 : 0);
                SelectPreset(buttons[index], selected);
                ((Path)buttons[index].Tag).Visibility = selected ? Visibility.Visible : Visibility.Hidden;
            }
        }

        private static void SelectPreset(Button button, bool selected)
        {
            button.Foreground = selected ? Glass.Blue : Glass.Ink;
            button.Background = selected ? SelectedFill : Glass.Surface;
            AutomationProperties.SetItemStatus(button, selected ? "已选" : "");
        }

        private void RefreshWindows()
        {
            var former = SelectedWindow;
            var formerIndex = windows.SelectedIndex;
            var focused = windows.IsKeyboardFocusWithin;
            var entries = host.ReadPausedRepeatWindows();
            var duplicates = entries.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
            windows.Items.Clear();
            foreach (var entry in entries)
            {
                var caption = entry.Name;
                if (duplicates.Contains(caption, StringComparer.OrdinalIgnoreCase))
                    caption += " · 0x" + entry.Target.Window.ToInt64().ToString("X", CultureInfo.InvariantCulture);
                var label = Glass.Text(caption, 12, Glass.Ink);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = new ListBoxItem { Content = label, Tag = entry };
                AutomationProperties.SetName(row, caption);
                Glass.Hint(row, caption);
                windows.Items.Add(row);
                if (ReferenceEquals(former, entry)) windows.SelectedItem = row;
            }
            if (windows.SelectedIndex < 0 && formerIndex >= 0 && entries.Length > 0)
                windows.SelectedIndex = Math.Min(formerIndex, entries.Length - 1);
            if (focused)
            {
                var selected = windows.SelectedItem as ListBoxItem;
                if (selected != null) selected.Focus();
                else close.Focus();
            }
        }

        private void RefreshApplications()
        {
            var selected = applications.SelectedItem as ListBoxItem;
            var previous = selected == null ? null : (string)selected.Tag;
            var formerIndex = applications.SelectedIndex;
            var focused = applications.IsKeyboardFocusWithin;
            var entries = host.ReadPausedRepeatApplications();
            var duplicates = entries.GroupBy(FilePath.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
            applications.Items.Clear();
            foreach (var path in entries)
            {
                var caption = FilePath.GetFileNameWithoutExtension(path);
                if (duplicates.Contains(caption, StringComparer.OrdinalIgnoreCase)) caption += " · " + FilePath.GetDirectoryName(path);
                var label = Glass.Text(caption, 12, Glass.Ink);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = new ListBoxItem { Content = label, Tag = path };
                AutomationProperties.SetName(row, caption);
                Glass.Hint(row, path);
                applications.Items.Add(row);
                if (String.Equals(path, previous, StringComparison.OrdinalIgnoreCase)) applications.SelectedItem = row;
            }
            if (applications.SelectedIndex < 0 && formerIndex >= 0 && entries.Length > 0)
                applications.SelectedIndex = Math.Min(formerIndex, entries.Length - 1);
            if (focused)
            {
                var current = applications.SelectedItem as ListBoxItem;
                if (current != null) current.Focus();
                else close.Focus();
            }
        }

        private void UpdateSelection()
        {
            var active = showingApplications ? applications : windows;
            empty.Text = showingApplications ? "没有暂停的应用" : "没有暂停的窗口";
            empty.Visibility = active.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            resumeWindow.Content = showingApplications ? "恢复此应用" : "恢复此窗";
            resumeAll.Content = showingApplications ? "恢复所有应用" : "恢复所有窗口";
            resumeWindow.IsEnabled = active.SelectedIndex >= 0;
            resumeAll.IsEnabled = active.Items.Count != 0;
        }

        private void Notice(string value)
        {
            feedback.Text = value ?? "";
            Glass.Hint(feedback, feedback.Text);
        }

        private static Button MakeButton(string label, Action action)
        {
            var button = Glass.Button(label);
            button.Click += (sender, args) => action();
            return button;
        }
    }
}
