using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class ProfileDialog : GlassWindow
    {
        internal sealed class ViewState
        {
            public ScreenPoint Position;
            public string Search, Selected;
            public double Scroll;
            public bool SettingsOwner, TaskOwner, ProcessOwner;
        }

        public string Value { get; private set; }
        private Action<string> chosen;
        private readonly StackPanel body;
        private readonly ObservableCollection<string> profiles;
        private readonly TextBox search;
        private readonly ListBox list;
        private readonly TextBlock note;
        private readonly Func<bool> canUndoJoin;
        private Button undoJoin;

        public ProfileDialog(GlassWindow owner, bool save, string[] names, string current,
            Action<string> remove = null, Func<bool> hasOutput = null, Func<string, string, string> rename = null,
            Func<string, string> duplicate = null, Action<string, string, bool> export = null,
            Func<bool> canRestore = null, Func<string> restore = null, bool renameOnly = false,
            Action<string> preview = null, Func<bool> hasJoined = null, Func<string> undoJoined = null, ViewState restored = null,
            Action previewCurrent = null, Action<string> confirmSwitch = null)
            : base(renameOnly ? "重命名配置" : save ? "保存配置" : "应用内配置", preview == null ? 344 : 386, 154, true)
        {
            Owner = owner;
            if (owner != null) Topmost = owner.Topmost;
            SizeToContent = SizeToContent.Height;
            var card = Glass.Card(new Thickness(16));
            Content = card;
            body = new StackPanel();
            canUndoJoin = hasJoined;
            card.Child = body;
            var title = Glass.Text(renameOnly ? "重命名配置" : save ? "保存当前配置" : "配置", 17, Glass.Ink, true);
            title.Background = Brushes.Transparent;
            body.Children.Add(title);
            DragBy(title);
            var nameField = new TextBox { Text = current ?? "新配置", FontFamily = Glass.Font, FontSize = 12, MaxLength = 48,
                Foreground = Glass.Ink, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center };
            if (save)
            {
                var field = Glass.DialogField(nameField, new Thickness(9, 0, 9, 0));
                field.Height = 32;
                field.Margin = new Thickness(0, 8, 0, 0);
                body.Children.Add(field);
                AutomationProperties.SetName(nameField, "配置名称");
            }
            var currentLabel = Glass.Text("", 11, Glass.Muted);
            Action showCurrent = () => currentLabel.Text = "当前 · " + (current ?? "未命名配置");
            if (!save)
            {
                currentLabel.Margin = new Thickness(0, 5, 0, 1);
                currentLabel.TextTrimming = TextTrimming.CharacterEllipsis;
                showCurrent();
                body.Children.Add(currentLabel);
            }
            profiles = new ObservableCollection<string>(names);
            var view = CollectionViewSource.GetDefaultView(profiles);
            search = new TextBox { FontFamily = Glass.Font, FontSize = 12, MaxLength = 48,
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(search, "查找配置");
            var searchRow = TaskPanel.Columns(GridLength.Auto, new GridLength(8), new GridLength(1, GridUnitType.Star));
            searchRow.Margin = new Thickness(0, 6, 0, 0);
            Glass.On(searchRow, Glass.Text("查找", 11, Glass.Muted), 0, 0);
            var searchField = Glass.DialogField(search, new Thickness(8, 0, 8, 0));
            searchField.Height = 30;
            Glass.On(searchRow, searchField, 0, 2);
            if (!save) body.Children.Add(searchRow);
            list = new ListBox { ItemsSource = profiles, FontFamily = Glass.Font, FontSize = 12 };
            AutomationProperties.SetName(list, "已保存的配置");
            var listFrame = Glass.DialogList(list);
            listFrame.Margin = new Thickness(0, 8, 0, 0);
            if (names.Length > 0)
            {
                if (!save)
                    list.SelectedItem = names.FirstOrDefault(name => String.Equals(name, current, StringComparison.OrdinalIgnoreCase)) ?? names[0];
                list.SelectionChanged += (sender, args) =>
                {
                    if (save && list.SelectedItem is string) nameField.Text = (string)list.SelectedItem;
                };
            }
            body.Children.Add(listFrame);
            note = Glass.Text("", 10, Glass.Muted);
            note.TextTrimming = TextTrimming.CharacterEllipsis;
            Action showNote = () =>
            {
                if (save) return;
                note.Text = preview == null && hasOutput != null && hasOutput() ? "切换配置会停止当前输出。" :
                    profiles.Count == 0 ? "暂无配置。可以保存当前布局或导入文件。" :
                    list.Items.Count == 0 ? "没有匹配的配置。" : "";
            };
            showNote();
            list.SelectionChanged += (sender, args) => showNote();
            var confirm = Glass.Tile("#FCF1F2", 10, new Thickness(8));
            var management = new StackPanel();
            var footer = new StackPanel();
            string pending = null;
            var extraTools = !save && (rename != null || duplicate != null || export != null || restore != null);
            Action resize = () =>
            {
                var visible = list.Items.Count;
                searchRow.Visibility = save || profiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                listFrame.Visibility = visible == 0 ? Visibility.Collapsed : Visibility.Visible;
                listFrame.Height = Math.Min(visible, 4) * 32 + 14;
                confirm.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
                footer.Visibility = pending == null ? Visibility.Visible : Visibility.Collapsed;
                management.IsEnabled = pending == null;
            };
            profiles.CollectionChanged += (sender, args) => resize();
            Action clearConfirm = () =>
            {
                pending = null;
                resize();
            };
            if (!save)
            {
                search.PreviewMouseLeftButtonDown += (sender, args) =>
                {
                    if (FocusProtected && !search.IsKeyboardFocusWithin)
                        args.Handled = FocusTextBox(search);
                };
                search.TextChanged += (sender, args) =>
                {
                    var query = search.Text.Trim();
                    view.Filter = query.Length == 0 ? null : new Predicate<object>(
                        name => ((string)name).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
                    if (list.SelectedItem == null && list.Items.Count != 0) list.SelectedIndex = 0;
                    clearConfirm();
                    showNote();
                };
            }
            Button restoreButton = null;
            if (!save)
            {
                var import = Glass.Button("导入文件");
                import.Click += (sender, args) =>
                {
                    var picker = new OpenFileDialog { Filter = "连点器配置 (*.clicker.json)|*.clicker.json|JSON 文件 (*.json)|*.json" };
                    using (new ForegroundReturn()) if (picker.ShowDialog(this) != true) return;
                    if (preview != null) preview(picker.FileName);
                    else Complete(picker.FileName);
                };
                var tools = new List<Button> { import };
                if (preview != null)
                {
                    var inspect = Glass.Button("预览任务");
                    Action refreshInspect = () => inspect.IsEnabled = list.SelectedItem != null;
                    inspect.Click += (sender, args) =>
                    {
                        var name = list.SelectedItem as string;
                        if (name != null && pending == null) preview(name);
                    };
                    list.SelectionChanged += (sender, args) => refreshInspect();
                    refreshInspect();
                    tools.Add(inspect);
                }
                if (previewCurrent != null)
                {
                    var currentTasks = Glass.Button("当前任务");
                    currentTasks.Click += (sender, args) => { if (pending == null) previewCurrent(); };
                    tools.Add(currentTasks);
                }
                if (remove != null)
                {
                    var delete = Glass.Button("删除", Glass.Surface, Glass.DeleteInk);
                    AutomationProperties.SetName(delete, "删除选中的配置");
                    delete.IsEnabled = list.SelectedItem != null;
                    tools.Add(delete);
                    var line = new StackPanel();
                    var question = Glass.Text("", 11, Glass.DeleteInk, true);
                    question.TextTrimming = TextTrimming.CharacterEllipsis;
                    question.TextAlignment = TextAlignment.Center;
                    question.Margin = new Thickness(0, 0, 0, 6);
                    line.Children.Add(question);
                    var keep = Glass.Button("保留", Glass.White);
                    keep.Click += (sender, args) => clearConfirm();
                    var confirmDelete = Glass.Button("确认删除", Glass.DeleteInk, Glass.White);
                    confirmDelete.Click += (sender, args) =>
                    {
                        var name = pending;
                        if (name == null) return;
                        try
                        {
                            remove(name);
                            if (String.Equals(current, name, StringComparison.OrdinalIgnoreCase))
                            {
                                current = null;
                                showCurrent();
                            }
                            var selected = list.SelectedIndex;
                            profiles.Remove(name);
                            if (list.Items.Count != 0) list.SelectedIndex = Math.Max(0, Math.Min(selected, list.Items.Count - 1));
                            clearConfirm();
                            note.Text = "已删除「" + name + "」";
                            if (restoreButton != null) restoreButton.IsEnabled = canRestore();
                        }
                        catch (Exception error)
                        {
                            if (!Workbench.IsConfigError(error)) throw;
                            note.Text = "删除失败。" + error.Message;
                        }
                    };
                    line.Children.Add(Glass.EqualButtons(28, 8, keep, confirmDelete));
                    confirm.Child = line;
                    confirm.Margin = new Thickness(0, 8, 0, 0);
                    delete.Click += (sender, args) =>
                    {
                        pending = list.SelectedItem as string;
                        if (pending == null) return;
                        question.Text = "删除「" + pending + "」？";
                        resize();
                        keep.Focus();
                    };
                    list.SelectionChanged += (sender, args) => { clearConfirm(); delete.IsEnabled = list.SelectedItem != null; };
                    PreviewKeyDown += (sender, args) =>
                    {
                        if (args.Key != Key.Escape || pending == null) return;
                        args.Handled = true;
                        if (!args.IsRepeat) clearConfirm();
                    };
                }
                if (extraTools)
                {
                    var manage = new List<Button>();
                    Action<string, Action<string>> manageSelected = (caption, run) =>
                    {
                        var button = Glass.Button(caption);
                        button.IsEnabled = list.SelectedItem != null;
                        list.SelectionChanged += (sender, args) => button.IsEnabled = list.SelectedItem != null;
                        button.Click += (sender, args) =>
                        {
                            var name = list.SelectedItem as string;
                            if (name == null || pending != null) return;
                            try { run(name); }
                            catch (Exception error)
                            {
                                if (!Workbench.IsConfigError(error)) throw;
                                note.Text = caption + "失败。" + error.Message;
                                Glass.Hint(note, note.Text);
                            }
                        };
                        manage.Add(button);
                    };
                    Action<string> showAdded = name =>
                    {
                        var position = 0;
                        while (position < profiles.Count && StringComparer.CurrentCultureIgnoreCase.Compare(profiles[position], name) < 0)
                            position++;
                        profiles.Insert(position, name);
                        search.Text = "";
                        list.SelectedItem = name;
                        list.ScrollIntoView(name);
                        resize();
                    };
                    if (rename != null) manageSelected("重命名", name =>
                    {
                        var picker = new ProfileDialog(this, true, new string[0], name, renameOnly: true);
                        using (new ForegroundReturn()) if (picker.ShowDialog() != true) return;
                        if (String.Equals(picker.Value, name, StringComparison.Ordinal)) return;
                        var next = rename(name, picker.Value);
                        profiles.Remove(name);
                        showAdded(next);
                        if (String.Equals(current, name, StringComparison.OrdinalIgnoreCase)) { current = next; showCurrent(); }
                        note.Text = "已重命名为「" + next + "」";
                    });
                    if (duplicate != null) manageSelected("复制", name =>
                    {
                        var next = duplicate(name);
                        showAdded(next);
                        note.Text = "已保存副本「" + next + "」";
                    });
                    if (export != null) manageSelected("导出…", name =>
                    {
                        var picker = new SaveFileDialog
                        {
                            Title = "导出配置", FileName = name + ProfileStore.Suffix, DefaultExt = ProfileStore.Suffix,
                            Filter = "便携配置，去除窗口绑定 (*.clicker.json)|*.clicker.json|保留窗口绑定 (*.clicker.json)|*.clicker.json",
                            AddExtension = true, OverwritePrompt = true
                        };
                        using (new ForegroundReturn()) if (picker.ShowDialog(this) != true) return;
                        export(name, picker.FileName, picker.FilterIndex == 1);
                        note.Text = picker.FilterIndex == 1 ? "已导出便携配置" : "已导出含绑定的配置";
                    });
                    if (restore != null && canRestore != null)
                    {
                        restoreButton = Glass.Button("撤销删除");
                        restoreButton.IsEnabled = canRestore();
                        restoreButton.Click += (sender, args) =>
                        {
                            if (pending != null) return;
                            try
                            {
                                var restoredName = restore();
                                if (restoredName == null) return;
                                showAdded(restoredName);
                                restoreButton.IsEnabled = canRestore();
                                note.Text = "已恢复「" + restoredName + "」";
                            }
                            catch (Exception error)
                            {
                                if (!Workbench.IsConfigError(error)) throw;
                                note.Text = "恢复失败。" + error.Message;
                                Glass.Hint(note, note.Text);
                            }
                        };
                        manage.Add(restoreButton);
                    }
                    if (manage.Count > 0)
                    {
                        var managementRow = Glass.EqualButtons(28, 8, manage.ToArray());
                        managementRow.Margin = new Thickness(0, 6, 0, 0);
                        management.Children.Add(managementRow);
                    }
                }
                if (undoJoined != null && canUndoJoin != null)
                {
                    undoJoin = Glass.Button("撤销加入");
                    undoJoin.Click += (sender, args) => { if (pending == null && canUndoJoin()) Notice(undoJoined()); };
                    tools.Add(undoJoin);
                    RefreshUndo();
                }
                var fileRow = Glass.EqualButtons(28, 8, tools.ToArray());
                fileRow.Margin = new Thickness(0, 8, 0, 0);
                management.Children.Add(fileRow);
                body.Children.Add(management);
                body.Children.Add(confirm);
            }
            var cancel = Glass.Button("取消");
            cancel.Click += (sender, args) => { if (pending == null) Close(); else clearConfirm(); };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape || args.Handled) return;
                args.Handled = true;
                if (!args.IsRepeat) Close();
            };
            var accept = Glass.Button(renameOnly ? "重命名" : save ? "保存" : "切换", Glass.Primary, Brushes.White);
            accept.IsDefault = true;
            AutomationProperties.SetName(accept, renameOnly ? "确认重命名" :
                save ? "保存配置" : "切换到所选配置");
            accept.IsEnabled = save || list.SelectedItem != null;
            if (preview != null) Glass.Hint(accept, "整份切换配置会停止当前输出。");
            list.SelectionChanged += (sender, args) => accept.IsEnabled = save || list.SelectedItem != null;
            string overwrite = null;
            nameField.TextChanged += (sender, args) =>
            {
                if (overwrite == null) return;
                overwrite = null;
                accept.Content = "保存";
                note.Text = "";
            };
            Action submit = () =>
            {
                if (pending != null) return;
                var name = (save ? nameField.Text : list.SelectedItem as string ?? "").Trim();
                if (!ValidName(name))
                {
                    note.Text = "请输入有效的配置名称。";
                    return;
                }
                if (save && !renameOnly && profiles.Any(item => String.Equals(item, name, StringComparison.OrdinalIgnoreCase)) &&
                    !String.Equals(overwrite, name, StringComparison.Ordinal))
                {
                    overwrite = name;
                    note.Text = "再次确认以覆盖「" + name + "」。";
                    accept.Content = "确认覆盖";
                    return;
                }
                if (!save && confirmSwitch != null && hasOutput != null && hasOutput()) confirmSwitch(name);
                else Complete(name);
            };
            accept.Click += (sender, args) => submit();
            list.MouseDoubleClick += (sender, args) =>
            {
                var source = args.OriginalSource as DependencyObject;
                if (save || source == null || !(ItemsControl.ContainerFromElement(list, source) is ListBoxItem)) return;
                if (preview == null) submit();
                else if (pending == null && list.SelectedItem is string) preview((string)list.SelectedItem);
            };
            footer.Children.Add(Glass.DialogStatus(note, 25));
            footer.Children.Add(Glass.EqualButtons(34, 8, cancel, accept));
            body.Children.Add(footer);
            if (restored != null)
            {
                search.Text = restored.Search ?? "";
                if (restored.Selected != null && list.Items.Contains(restored.Selected)) list.SelectedItem = restored.Selected;
            }
            resize();
            SizeChanged += (sender, args) =>
            {
                if (IsLoaded && IsVisible && args.HeightChanged) Move(Position);
            };
            Loaded += (sender, args) =>
            {
                var position = owner == null ? Windows.Cursor() : owner.Position;
                Move(restored == null ? new ScreenPoint(position.X + 20, position.Y + 52) : restored.Position);
                if (restored != null)
                {
                    list.UpdateLayout();
                    var scroll = Glass.FindScrollViewer(list);
                    if (scroll != null) scroll.ScrollToVerticalOffset(restored.Scroll);
                }
                if (FocusProtected) return;
                if (save) { nameField.Focus(); nameField.SelectAll(); }
                else if (names.Length == 0) cancel.Focus();
                else list.Focus();
            };
        }

        public void ShowWithoutFocus(Action<string> onChosen)
        {
            chosen = onChosen;
            ProtectFocus(true);
            Show();
            RaiseWithoutFocus();
        }

        public ViewState CaptureView()
        {
            var scroll = Glass.FindScrollViewer(list);
            return new ViewState { Position = Position, Search = search.Text, Selected = list.SelectedItem as string,
                Scroll = scroll == null ? 0 : scroll.VerticalOffset, SettingsOwner = Owner is SettingsDialog,
                TaskOwner = Owner is TaskPanel, ProcessOwner = Owner != null && !(Owner is SettingsDialog) && !(Owner is TaskPanel) };
        }

        public void SetPreviewOpen(bool open)
        {
            body.IsEnabled = !open;
            if (!open && IsVisible)
            {
                RefreshUndo();
                RaiseWithoutFocus();
                if (list.SelectedItem != null) list.Focus();
            }
        }

        public void Notice(string message, bool warning = false)
        {
            note.Text = message;
            note.Foreground = warning ? Glass.Gold : Glass.Muted;
            Glass.Hint(note, message);
            RefreshUndo();
        }

        public void AddStoredProfile(string name)
        {
            var index = 0;
            while (index < profiles.Count && StringComparer.CurrentCultureIgnoreCase.Compare(profiles[index], name) < 0)
                index++;
            if (index == profiles.Count || !String.Equals(profiles[index], name, StringComparison.OrdinalIgnoreCase))
                profiles.Insert(index, name);
            Notice("已保存「" + name + "」");
        }

        public void RefreshUndo()
        {
            if (undoJoin != null) undoJoin.IsEnabled = canUndoJoin();
        }

        private void Complete(string value)
        {
            Value = value;
            if (chosen == null) { DialogResult = true; return; }
            var loaded = chosen;
            Close();
            loaded(value);
        }

        internal static bool ValidName(string name)
        {
            return ProfileStore.ValidName(name);
        }

    }
}
