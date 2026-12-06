using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace GlassClicker
{
    internal sealed class WindowPicker : GlassWindow
    {
        internal sealed class Choice
        {
            public IntPtr Window;
            public uint Process, Thread;
            public ulong Created;
            public string Title { get; set; }
            public string State { get; set; }
            public string ProcessName { get; set; }
            public string ProcessId, SearchTitle, SearchProcess;
            public string ProcessLabel { get { return "PID " + ProcessId; } }
            public override string ToString() { return Title + "  ·  " + State + "  ·  " + ProcessLabel; }

            public bool SameWindow(Choice other)
            {
                return other != null && Window == other.Window && Process == other.Process && Thread == other.Thread &&
                    Created == other.Created;
            }
        }

        internal sealed class ViewState
        {
            public string Query;
            public bool IncludeHidden;
            public Choice Preferred;
        }

        private sealed class ProcessDetails
        {
            public string Name, SearchName;
            public ulong Created;
        }

        private readonly TextBox search;
        private readonly ListBox list;
        private readonly CheckBox includeHidden;
        private readonly TextBlock message;
        private readonly Button apply;
        private readonly Action<TargetBinding> chosen;
        private readonly List<Choice> windows = new List<Choice>();
        private readonly IntPtr initialWindow;
        private Choice preferred;
        private bool updating;

        public WindowPicker(GlassWindow owner, Action<TargetBinding> chosen, IntPtr initialWindow, ViewState restored = null)
            : base("选择目标窗口", 456, 388, true, owner.Topmost)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            this.chosen = chosen;
            this.initialWindow = initialWindow;
            preferred = restored == null ? null : restored.Preferred;
            var card = Glass.Card(new Thickness(16));
            var body = new DockPanel();
            card.Child = body;
            Content = card;
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var footer = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            body.Children.Add(header);
            body.Children.Add(footer);
            var heading = Glass.Text("选择目标窗口", 18, Glass.Ink, true);
            heading.Background = Brushes.Transparent;
            DragBy(heading);
            header.Children.Add(heading);

            var filter = TaskPanel.Columns(GridLength.Auto, new GridLength(8), new GridLength(1, GridUnitType.Star));
            filter.Margin = new Thickness(0, 8, 0, 0);
            Glass.On(filter, Glass.Text("搜索窗口", 12, Glass.Muted), 0, 0);
            search = new TextBox { MaxLength = 120, FontFamily = Glass.Font, FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center, Foreground = Glass.Ink, Text = restored == null ? "" : restored.Query };
            AutomationProperties.SetName(search, "查找窗口标题、进程名或 PID");
            Glass.Hint(search, "标题、进程名或 PID");
            var filterField = Glass.DialogField(search, new Thickness(9, 0, 9, 0));
            filterField.Height = 32;
            Glass.On(filter, filterField, 0, 2);
            header.Children.Add(filter);

            includeHidden = Glass.DialogToggle("显示隐藏窗口", restored != null && restored.IncludeHidden);
            AutomationProperties.SetName(includeHidden, "显示已隐藏的窗口");
            var refresh = Glass.Button("刷新");
            var actions = Glass.EqualButtons(29, 8, includeHidden, refresh);
            actions.Margin = new Thickness(0, 8, 0, 0);
            header.Children.Add(actions);
            list = new ListBox { FontFamily = Glass.Font, FontSize = 12, Foreground = Glass.Ink };
            list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
 <DockPanel MinHeight='41'>
  <TextBlock DockPanel.Dock='Right' Text='{Binding ProcessLabel}' Width='86' TextAlignment='Right' VerticalAlignment='Center' Foreground='#586983'/>
  <TextBlock DockPanel.Dock='Right' Text='{Binding State}' Width='64' TextAlignment='Center' VerticalAlignment='Center' Foreground='#586983'/>
  <StackPanel VerticalAlignment='Center'>
   <TextBlock Text='{Binding Title}' TextTrimming='CharacterEllipsis' ToolTip='{Binding Title}'/>
   <TextBlock Text='{Binding ProcessName}' TextTrimming='CharacterEllipsis' Margin='0,1,0,0' FontSize='10.5' Foreground='#586983'/>
  </StackPanel>
 </DockPanel>
</DataTemplate>");
            AutomationProperties.SetName(list, "可绑定的窗口");
            body.Children.Add(Glass.DialogList(list));
            message = Glass.Text("", 11, Glass.Muted);
            footer.Children.Add(Glass.DialogStatus(message, 28));

            apply = Glass.Button("绑定窗口", Glass.Primary, Brushes.White);
            var cancel = Glass.Button("取消");
            footer.Children.Add(Glass.EqualButtons(34, 8, cancel, apply));

            apply.Click += (sender, args) => Bind();
            cancel.Click += (sender, args) => Close();
            refresh.Click += (sender, args) => RefreshWindows();
            search.TextChanged += (sender, args) => UpdateList();
            includeHidden.Checked += (sender, args) => UpdateList();
            includeHidden.Unchecked += (sender, args) => UpdateList();
            list.SelectionChanged += (sender, args) =>
            {
                if (updating) return;
                var selected = list.SelectedItem as Choice;
                if (selected != null) preferred = selected;
                apply.IsEnabled = selected != null;
            };
            list.MouseDoubleClick += (sender, args) =>
            {
                var source = args.OriginalSource as DependencyObject;
                if (source != null && ItemsControl.ContainerFromElement(list, source) is ListBoxItem) Bind();
            };
            PreviewKeyDown += Navigate;
            Loaded += (sender, args) => { RefreshWindows(); search.Focus(); };
        }

        private void RefreshWindows()
        {
            windows.Clear();
            var processes = new Dictionary<uint, ProcessDetails>();
            foreach (var window in Windows.TopWindows())
            {
                if (!Windows.Eligible(window)) continue;
                uint process;
                var thread = Windows.Thread(window, out process);
                if (thread == 0) continue;
                var title = Windows.Title(window);
                if (String.IsNullOrWhiteSpace(title)) continue;
                var state = Windows.IsIconic(window) ? "最小化" : Windows.VisibleSurface(window) ? "已显示" : "已隐藏";
                ProcessDetails details;
                if (!processes.TryGetValue(process, out details))
                {
                    string image;
                    ulong created;
                    Windows.Identity(process, out image, out created);
                    var name = image == null ? "" : Path.GetFileName(image);
                    details = new ProcessDetails { Name = name, Created = created, SearchName = Normalize(name) };
                    processes.Add(process, details);
                }
                windows.Add(new Choice { Window = window, Thread = thread, Process = process, Title = title, State = state,
                    ProcessName = details.Name, Created = details.Created, ProcessId = process.ToString(CultureInfo.InvariantCulture),
                    SearchTitle = Normalize(title), SearchProcess = details.SearchName });
            }
            windows.Sort((first, second) =>
            {
                var byTitle = StringComparer.CurrentCultureIgnoreCase.Compare(first.Title, second.Title);
                return byTitle == 0 ? first.Process.CompareTo(second.Process) : byTitle;
            });
            if (preferred == null && initialWindow != IntPtr.Zero) preferred = windows.Find(choice => choice.Window == initialWindow);
            UpdateList();
        }

        private void UpdateList()
        {
            var query = Normalize(search.Text.Trim());
            var all = includeHidden.IsChecked == true;
            uint pid;
            var exactProcess = ExactPid(query, out pid);
            var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<Choice>();
            Choice retained = null;
            foreach (var item in windows)
            {
                if (!all && item.State == "已隐藏") continue;
                if (exactProcess ? item.Process != pid : !MatchesWords(item, words)) continue;
                results.Add(item);
                if (item.SameWindow(preferred)) retained = item;
            }
            updating = true;
            try
            {
                list.ItemsSource = results;
                list.SelectedItem = retained ?? results.FirstOrDefault();
                if (retained != null) list.ScrollIntoView(retained);
            }
            finally { updating = false; }
            apply.IsEnabled = list.SelectedItem != null;
            message.Foreground = Glass.Muted;
            message.Text = results.Count == 0 ? "没有匹配的窗口。" : results.Count + " 个可选窗口";
        }

        private static string Normalize(string text)
        {
            try { return text.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { return text; }
        }

        private static bool ExactPid(string text, out uint pid)
        {
            pid = 0;
            if (text.StartsWith("#", StringComparison.Ordinal)) text = text.Substring(1).TrimStart();
            else if (text.StartsWith("PID", StringComparison.OrdinalIgnoreCase)) text = text.Substring(3).TrimStart(' ', ':', '\t');
            else return false;
            return UInt32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out pid);
        }

        private static bool MatchesWords(Choice item, string[] words)
        {
            foreach (var word in words)
                if (item.SearchTitle.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                    item.SearchProcess.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                    !item.ProcessId.Contains(word)) return false;
            return true;
        }

        private void Navigate(object sender, KeyEventArgs args)
        {
            var fromSearch = ReferenceEquals(args.OriginalSource, search) || search.IsKeyboardFocusWithin;
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                if (args.IsRepeat) return;
                if (fromSearch && search.Text.Length != 0) search.Clear();
                else Close();
            }
            else if (args.Key == Key.Enter && (fromSearch || list.IsKeyboardFocusWithin))
            {
                args.Handled = true;
                if (!args.IsRepeat) Bind();
            }
            else if (args.Key == Key.F5 || args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                if (args.IsRepeat) return;
                if (args.Key == Key.F5) RefreshWindows();
                else { search.Focus(); search.SelectAll(); }
            }
            else if (fromSearch && (args.Key == Key.Down || args.Key == Key.Up) && list.Items.Count != 0)
            {
                args.Handled = true;
                var next = list.SelectedIndex + (args.Key == Key.Down ? 1 : -1);
                list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, next));
                list.ScrollIntoView(list.SelectedItem);
            }
        }

        public ViewState CaptureView()
        {
            return new ViewState { Query = search.Text, IncludeHidden = includeHidden.IsChecked == true,
                Preferred = preferred ?? list.SelectedItem as Choice };
        }

        private void Bind()
        {
            var selection = list.SelectedItem as Choice;
            if (selection == null) return;
            uint process;
            var thread = Windows.Thread(selection.Window, out process);
            var target = thread == selection.Thread && process == selection.Process &&
                String.Equals(Windows.Title(selection.Window), selection.Title, StringComparison.Ordinal) ?
                TargetBinding.Create(selection.Window) : null;
            var verified = target == null ? null : target.Resolve();
            if (verified == null || verified.Window != selection.Window ||
                selection.Created != 0 && verified.Created != selection.Created)
            {
                RefreshWindows();
                message.Text = "该窗口已经变化。请重新选择。";
                message.Foreground = Glass.Gold;
                return;
            }
            chosen(target);
            Close();
        }
    }
}
