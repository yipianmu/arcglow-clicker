using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class ActionEditor : GlassWindow
    {
        private const double PreferredWidth = 474, PreferredHeight = 456;
        private readonly TextBox field;
        private readonly TextBlock validation;
        private readonly Button apply;
        private readonly ListBox steps;
        private readonly Button textMode, stepMode;
        private readonly Border textFrame, stepFrame;
        private readonly StackPanel tools;
        private readonly Button up, down, copy, remove, insert, wait, createStep, editStep, repeatStep, acceptRepeat;
        private readonly QuickMenu clipboard;
        private readonly Grid page;
        private readonly DockPanel body;
        private readonly StackPanel header, repeatPanel;
        private readonly Grid saveButtons;
        private readonly TextBox repetitions;
        private readonly TextBlock repeatStatus;
        private readonly Button locateError;
        private readonly TextBox findQuery;
        private readonly Grid findPanel;
        private readonly Button findPrevious, findNext;
        private readonly TextBlock findStatus;
        private readonly Button trialButton;
        private readonly DispatcherTimer trialTimer;
        private readonly Func<ActionSequence, RepeatWorker> startTrial;
        private readonly Action<RepeatWorker> stopTrial;
        private readonly string initial;
        private readonly Action<bool> captureChanged;
        private ActionSequence draft;
        private ActionStepEditor composer;
        private ActionSyntaxException syntaxError;
        private RepeatWorker trialWorker;
        private bool updatingSteps, editingSharedStep;
        private string draftSummary, parsedText;

        internal sealed class ViewState
        {
            public string StartingAction, Text;
            public int Caret, SelectionLength, FirstLine;
            public int[] SelectedSteps;
            public bool IsVisual;
            public ActionStepEditor.ViewState Composer;
            public int ComposerIndex;
            public bool EditingSharedStep;
            public bool Finding;
            public string FindQuery;
            public string Repetitions;
        }

        private sealed class StepRow
        {
            public int Number { get; set; }
            public string Description { get; set; }
            public string Timing { get; set; }
            public string FullText { get; set; }
        }

        public ActionEditor(GlassWindow owner, string initial, Action<ActionSequence> saved, ViewState restored, Action<bool> captureChanged,
            Func<ActionSequence, RepeatWorker> startTrial, Action<RepeatWorker> stopTrial)
            : base("编辑动作序列", PreferredWidth, PreferredHeight, true, owner.Topmost)
        {
            Owner = owner;
            this.initial = initial;
            this.captureChanged = captureChanged;
            this.startTrial = startTrial;
            this.stopTrial = stopTrial;
            trialTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
            trialTimer.Tick += (sender, args) => RefreshTrial();
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var card = Glass.Card(new Thickness(16));
            body = new DockPanel();
            page = new Grid();
            page.Children.Add(body);
            card.Child = page;
            Content = card;
            header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            body.Children.Add(header);
            var controls = new StackPanel();
            DockPanel.SetDock(controls, Dock.Bottom);
            body.Children.Add(controls);

            var heading = Glass.Text("编辑动作序列", 18, Glass.Ink, true);
            heading.Background = Brushes.Transparent;
            DragBy(heading);
            header.Children.Add(heading);
            textMode = Glass.Button("文本");
            stepMode = Glass.Button("步骤");
            var undo = Glass.Button("撤销");
            var redo = Glass.Button("重做");
            var import = Glass.Button("导入文本");
            var export = Glass.Button("导出文本");
            var modes = Glass.EqualButtons(29, 8, stepMode, textMode);
            modes.Margin = new Thickness(0, 8, 0, 8);
            header.Children.Add(modes);
            var find = StepButton("查找", OpenFind);
            Glass.Hint(find, "Ctrl+F 查找");
            var files = Glass.EqualButtons(27, 8, undo, redo, import, export, find);
            files.Margin = new Thickness(0, 0, 0, 8);
            header.Children.Add(files);

            field = new TextBox
            {
                Text = restored == null ? InitialText(ActionSequence.Parse(initial)) : restored.Text, AcceptsReturn = true,
                MaxLength = ActionSequence.MaxTextLength, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Glass.Font, FontSize = 13
            };
            AutomationProperties.SetName(field, "动作文本");
            Glass.StyleVerticalScrollBars(field);
            Glass.Hint(field, "每行一个动作，例如 Ctrl+K、等待 250ms 或 左键 @25%,50%。");
            steps = new ListBox { FontFamily = Glass.Font, FontSize = 12, SelectionMode = SelectionMode.Extended,
                ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
 <DockPanel AutomationProperties.Name='{Binding FullText}'>
  <TextBlock Text='{Binding Number}' DockPanel.Dock='Left' Width='29' TextAlignment='Center' Foreground='#68778D' Margin='0,0,9,0'/>
  <TextBlock Text='{Binding Timing}' DockPanel.Dock='Right' Width='92' TextAlignment='Right' Foreground='#586983'/>
  <TextBlock Text='{Binding Description}' TextTrimming='CharacterEllipsis' ToolTip='{Binding FullText}' Margin='0,0,8,0'/>
 </DockPanel>
</DataTemplate>") };
            AutomationProperties.SetName(steps, "动作步骤");
            findQuery = new TextBox { MaxLength = 128, FontFamily = Glass.Font, FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center, Text = restored == null ? "" : restored.FindQuery ?? "" };
            AutomationProperties.SetName(findQuery, "查找关键字");
            Glass.Hint(findQuery, "在步骤视图输入 #12 可跳到第 12 步。");
            var findField = Glass.DialogField(findQuery, new Thickness(8, 0, 8, 0));
            findField.Height = 29;
            findPrevious = StepButton("上一个", () => FindMatch(-1));
            findNext = StepButton("下一个", () => FindMatch(1));
            var matchButtons = Glass.EqualButtons(29, 6, findPrevious, findNext);
            findStatus = Glass.Text("", 11, Glass.Muted);
            findStatus.TextAlignment = TextAlignment.Center;
            var closeFind = Glass.Button("×");
            closeFind.Height = 29;
            closeFind.Padding = new Thickness(0);
            AutomationProperties.SetName(closeFind, "关闭查找");
            closeFind.Click += (sender, args) => CloseFind();
            findPanel = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(7), new GridLength(112),
                new GridLength(7), new GridLength(53), new GridLength(6), new GridLength(28));
            findPanel.Visibility = Visibility.Collapsed;
            findPanel.Margin = new Thickness(0, 0, 0, 8);
            Glass.On(findPanel, findField, 0, 0);
            Glass.On(findPanel, matchButtons, 0, 2);
            Glass.On(findPanel, findStatus, 0, 4);
            Glass.On(findPanel, closeFind, 0, 6);
            header.Children.Add(findPanel);
            var contents = new Grid();
            textFrame = Glass.DialogField(field, new Thickness(10, 8, 10, 8));
            stepFrame = Glass.DialogList(steps);
            contents.Children.Add(textFrame);
            contents.Children.Add(stepFrame);
            body.Children.Add(contents);
            up = StepButton("上移", () => MoveStep(-1));
            down = StepButton("下移", () => MoveStep(1));
            copy = StepButton("复制", DuplicateSteps);
            remove = StepButton("删除", RemoveStep);
            insert = StepButton("加左键", () => InsertStep(new ActionSequence.Step(0, new[] { -1 })));
            wait = StepButton("加等待", () => InsertStep(new ActionSequence.Step(250, new int[0])));
            tools = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
            createStep = StepButton("新增步骤", () => OpenComposer(-1));
            editStep = StepButton("编辑步骤", () => OpenComposer(steps.SelectedIndex));
            repeatStep = StepButton("重复所选", () => OpenRepeat("2"));
            Glass.Hint(repeatStep, "连续选中一段步骤后可重复执行。");
            clipboard = new QuickMenu();
            var exportSteps = clipboard.Add("复制步骤文本", "M4 4 H12 V12 H4 Z M2 9 V2 H9", () => TransferSelection(false));
            var cutSteps = clipboard.Add("剪切步骤", "M3 3 L11 11 M11 3 L3 11 M3 11 H11", () => TransferSelection(true));
            clipboard.Add("粘贴步骤", "M4 3 H11 V12 H3 V3 H4 M5 2 H9 V4 H5 Z", PasteSteps);
            clipboard.Add("全选步骤", "M2 2 H12 V12 H2 Z M4 7 L6 9 L10 5", steps.SelectAll);
            var selectMatches = clipboard.Add("选中匹配步骤", "M2 3 H12 M4 6 L6 8 L10 4 M2 11 H12", SelectMatches);
            clipboard.Separate();
            var sourceEntry = clipboard.Add("查看原文", "M3 2 H8 L11 5 V12 H3 Z M5 7 H9 M5 10 H9", ShowSource);
            var sharedEntry = clipboard.Add("编辑同源步骤", "M2 5 H8 M2 8 H8 M9 11 L12 7", () => OpenComposer(steps.SelectedIndex, null, true));
            var firstEntry = clipboard.Add("移至开头", "M2 3 H12 M4 8 L7 5 L10 8 M7 5 V12", () => MoveToEdge(true));
            var lastEntry = clipboard.Add("移至结尾", "M2 11 H12 M4 6 L7 9 L10 6 M7 2 V9", () => MoveToEdge(false));
            clipboard.Opened += (sender, args) =>
            {
                exportSteps.IsEnabled = steps.SelectedItems.Count > 0;
                cutSteps.IsEnabled = remove.IsEnabled;
                var one = steps.SelectedItems.Count == 1 && draft != null;
                selectMatches.IsEnabled = findPanel.IsVisible && MatchingPositions(findQuery.Text.Trim(), true).Count != 0;
                sourceEntry.IsEnabled = one && draft.HasSourceLocations;
                sharedEntry.IsEnabled = one && draft.Occurrences(steps.SelectedIndex) > 1;
                firstEntry.IsEnabled = steps.SelectedItems.Count > 0;
                lastEntry.IsEnabled = steps.SelectedItems.Count > 0;
            };
            var clipboardButton = Glass.Button("更多");
            clipboard.PlacementTarget = clipboardButton;
            clipboard.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            clipboardButton.Click += (sender, args) => clipboard.IsOpen = !clipboard.IsOpen;
            clipboardButton.ContextMenu = clipboard;
            steps.ContextMenu = clipboard;
            trialButton = StepButton("试跑所选", ToggleTrial);
            Glass.Hint(trialButton, "向当前目标发送所选步骤一次");
            var editTools = Glass.EqualButtons(30, 8, createStep, editStep, repeatStep, trialButton, clipboardButton);
            editTools.Margin = new Thickness(0, 0, 0, 6);
            tools.Children.Add(editTools);
            tools.Children.Add(Glass.EqualButtons(27, 5, up, down, copy, remove, insert, wait));
            controls.Children.Add(tools);

            validation = Glass.Text("", 11, Glass.Muted);
            validation.TextWrapping = TextWrapping.Wrap;
            validation.MaxHeight = 46;
            locateError = StepButton("定位错误", () =>
            {
                if (syntaxError != null) Reveal(syntaxError.Location);
            });
            locateError.Width = 67;
            locateError.Height = 27;
            locateError.Margin = new Thickness(6, 0, 0, 0);
            locateError.Visibility = Visibility.Collapsed;
            var status = new DockPanel();
            DockPanel.SetDock(locateError, Dock.Right);
            status.Children.Add(locateError);
            status.Children.Add(Glass.DialogStatus(validation, 38));
            status.Margin = new Thickness(0, 4, 0, 3);
            controls.Children.Add(status);
            apply = Glass.Button("保存动作", Glass.Primary, Brushes.White);
            Glass.Hint(apply, "Ctrl+Enter 保存");
            var cancel = Glass.Button("取消");
            saveButtons = Glass.EqualButtons(34, 8, cancel, apply);
            controls.Children.Add(saveButtons);

            repeatPanel = new StackPanel { Visibility = Visibility.Collapsed };
            repetitions = new TextBox { TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 4, FontSize = 13, FontFamily = Glass.Font };
            AutomationProperties.SetName(repetitions, "重复总次数");
            var countRow = TaskPanel.Columns(new GridLength(88), new GridLength(8), new GridLength(1, GridUnitType.Star));
            Glass.On(countRow, Glass.Text("重复总次数", 12, Glass.Ink, true), 0, 0);
            var countField = Glass.DialogField(repetitions, new Thickness(8, 0, 8, 0));
            countField.Height = 32;
            Glass.On(countRow, countField, 0, 2);
            repeatPanel.Children.Add(countRow);
            repeatStatus = Glass.Text("", 11, Glass.Muted);
            repeatPanel.Children.Add(Glass.DialogStatus(repeatStatus, 28));
            var backRepeat = StepButton("返回", CloseRepeat);
            acceptRepeat = Glass.Button("应用重复", Glass.Primary, Brushes.White);
            acceptRepeat.Click += (sender, args) => ApplyRepeat();
            repeatPanel.Children.Add(Glass.EqualButtons(34, 8, backRepeat, acceptRepeat));
            repetitions.TextChanged += (sender, args) => DescribeRepeat();
            controls.Children.Add(repeatPanel);

            field.TextChanged += (sender, args) => ParseDraft();
            findQuery.TextChanged += (sender, args) => FindMatch(1, true);
            findQuery.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                if (!args.IsRepeat) FindMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            };
            textMode.Click += (sender, args) =>
            {
                SetMode(false);
                field.Focus();
            };
            stepMode.Click += (sender, args) =>
            {
                if (ParseDraft() == null) return;
                SetMode(true);
                ShowSteps(SelectedSteps());
                steps.Focus();
            };
            undo.Click += (sender, args) => ChangeUndo(false);
            redo.Click += (sender, args) => ChangeUndo(true);
            import.Click += (sender, args) => ImportText();
            export.Click += (sender, args) => ExportText();
            steps.SelectionChanged += (sender, args) =>
            {
                if (updatingSteps) return;
                RefreshStepButtons();
                RefreshFind();
            };
            field.SelectionChanged += (sender, args) => RefreshFind();
            steps.MouseDoubleClick += (sender, args) =>
            {
                var clicked = args.OriginalSource as DependencyObject;
                if (clicked == null || !(ItemsControl.ContainerFromElement(steps, clicked) is ListBoxItem)) return;
                if (editStep.IsEnabled) OpenComposer(steps.SelectedIndex);
                args.Handled = true;
            };
            DataObject.AddPastingHandler(field, (sender, args) =>
            {
                var pasted = args.DataObject.GetData(DataFormats.UnicodeText) as string;
                if (pasted == null) return;
                if (field.Text.Length - field.SelectionLength + pasted.Length <= ActionSequence.MaxTextLength) return;
                args.CancelCommand();
                validation.Text = "粘贴的动作文本超过 4096 字。";
                validation.Foreground = Glass.Gold;
            });
            Action confirm = () =>
            {
                var sequence = ParseDraft();
                if (sequence == null) return;
                saved(sequence);
                Close();
            };
            apply.Click += (sender, args) => confirm();
            cancel.Click += (sender, args) => Close();
            PreviewKeyDown += (sender, args) =>
            {
                if (composer != null)
                {
                    args.Handled = composer.HandleKey(args);
                    return;
                }
                if (repeatPanel.IsVisible)
                {
                    if (args.Key != Key.Escape && args.Key != Key.Enter) return;
                    args.Handled = true;
                    if (args.IsRepeat) return;
                    if (args.Key == Key.Escape) CloseRepeat();
                    else ApplyRepeat();
                    return;
                }
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    if (args.IsRepeat) return;
                    if (clipboard.IsOpen) clipboard.IsOpen = false;
                    else if (findPanel.IsVisible) CloseFind();
                    else if (trialWorker != null) StopOrRefreshTrial();
                    else Close();
                }
                else if (args.IsRepeat) return;
                else if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    OpenFind();
                }
                else if (args.Key == Key.F3)
                {
                    args.Handled = true;
                    FindMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                }
                else if (findQuery.IsKeyboardFocusWithin) return;
                else if (args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    confirm();
                }
                else if (stepFrame.Visibility == Visibility.Visible && Keyboard.Modifiers == ModifierKeys.Control &&
                    (args.Key == Key.Z || args.Key == Key.Y))
                {
                    args.Handled = true;
                    ChangeUndo(args.Key == Key.Y);
                }
                else if (stepFrame.IsVisible && steps.IsKeyboardFocusWithin &&
                    (args.Key == Key.Insert || args.Key == Key.Enter))
                {
                    args.Handled = true;
                    if (args.Key == Key.Insert ? createStep.IsEnabled : editStep.IsEnabled)
                        OpenComposer(args.Key == Key.Insert ? -1 : steps.SelectedIndex);
                }
                else if (stepFrame.IsVisible && args.Key == Key.Delete)
                {
                    args.Handled = true;
                    RemoveStep();
                }
                else if (stepFrame.IsVisible && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    switch (args.Key)
                    {
                        case Key.A: args.Handled = true; steps.SelectAll(); break;
                        case Key.C: args.Handled = true; TransferSelection(false); break;
                        case Key.X: args.Handled = true; TransferSelection(true); break;
                        case Key.V: args.Handled = true; PasteSteps(); break;
                    }
                }
            };
            Closed += (sender, args) =>
            {
                trialTimer.Stop();
                stopTrial(trialWorker);
                if (composer != null) composer.StopCapture();
            };
            Loaded += (sender, args) =>
            {
                FitWorkingArea();
                KeepOnScreen();
                if ((restored == null || restored.IsVisual) && draft != null)
                {
                    SetMode(true);
                    ShowSteps(restored == null ? new[] { 0 } : restored.SelectedSteps);
                    steps.Focus();
                    if (restored != null && restored.Finding) findPanel.Visibility = Visibility.Visible;
                    if (restored != null && restored.Composer != null) OpenComposer(restored.ComposerIndex, restored.Composer, restored.EditingSharedStep);
                    else if (restored != null && restored.Repetitions != null) OpenRepeat(restored.Repetitions);
                    else if (restored != null && restored.Finding) OpenFind();
                    return;
                }
                field.Focus();
                if (restored == null) field.SelectAll();
                else
                {
                    field.Select(restored.Caret, restored.SelectionLength);
                    if (restored.FirstLine >= 0 && restored.FirstLine < field.LineCount) field.ScrollToLine(restored.FirstLine);
                    if (restored.Finding) OpenFind();
                }
            };
            SetMode(false);
            ParseDraft();
            LocationChanged += (sender, args) => { if (IsLoaded && IsVisible) FitWorkingArea(); };
        }

        internal void FitWorkingArea()
        {
            var area = Glass.Screen(Position).WorkingArea;
            FitAvailableSize(area.Width / Scale, area.Height / Scale);
        }

        private void FitAvailableSize(double availableWidth, double availableHeight)
        {
            Width = Math.Max(1, Math.Min(PreferredWidth, availableWidth - 12));
            Height = Math.Max(1, Math.Min(PreferredHeight, availableHeight - 12));
        }

        public ViewState CaptureView()
        {
            return new ViewState { StartingAction = initial, Text = field.Text, Caret = field.SelectionStart,
                SelectionLength = field.SelectionLength, FirstLine = field.GetFirstVisibleLineIndex(),
                IsVisual = stepFrame.Visibility == Visibility.Visible, SelectedSteps = SelectedSteps(),
                Composer = composer == null ? null : composer.CaptureView(), ComposerIndex = composer == null ? -1 : composer.Index,
                EditingSharedStep = editingSharedStep, Finding = findPanel.Visibility == Visibility.Visible, FindQuery = findQuery.Text,
                Repetitions = repeatPanel.Visibility == Visibility.Visible ? repetitions.Text : null };
        }

        private void OpenComposer(int index, ActionStepEditor.ViewState restored = null, bool shared = false)
        {
            if (composer != null || draft == null || index >= draft.Steps.Length ||
                index < 0 && draft.Steps.Length >= ActionSequence.MaxSteps) return;
            var current = index < 0 ? null : draft.Steps[index];
            editingSharedStep = shared;
            composer = new ActionStepEditor(current, index, restored, captureChanged, step =>
            {
                var edited = draft.Steps.ToList();
                var position = index < 0 ? InsertionIndex() : index;
                if (index < 0) edited.Insert(position, step);
                else edited[position] = step;
                if (edited.All(item => item.IsWait))
                {
                    composer.ShowError("序列至少保留一个实际动作。");
                    return;
                }
                var result = index < 0 ? draft.Rewrite(edited) : draft.ReplaceOccurrence(index, step, shared);
                if (result.Length > field.MaxLength)
                {
                    composer.ShowError("动作文本超过 4096 字。");
                    return;
                }
                try { ActionSequence.Parse(result); }
                catch (FormatException error) { composer.ShowError(error.Message); return; }
                CloseComposer();
                ChangeText(result, position);
            }, CloseComposer, element => DragBy(element),
                shared ? "编辑同源步骤 · " + draft.Occurrences(index) + " 次" : null);
            page.Children.Add(composer);
            body.Visibility = Visibility.Collapsed;
            composer.FocusKind();
        }

        private void CloseComposer()
        {
            composer.StopCapture();
            page.Children.Remove(composer);
            composer = null;
            editingSharedStep = false;
            body.Visibility = Visibility.Visible;
            steps.Focus();
        }

        private ActionSequence ParseDraft()
        {
            var text = field.Text;
            if (String.Equals(parsedText, text, StringComparison.Ordinal)) return draft;
            parsedText = text;
            try
            {
                var sequence = ActionSequence.Parse(text);
                draft = sequence;
                syntaxError = null;
                locateError.Visibility = Visibility.Collapsed;
                var actions = 0;
                decimal delay = 0;
                decimal hold = 0;
                decimal travel = 0;
                foreach (var step in sequence.Steps)
                {
                    if (!step.IsWait) actions++;
                    delay += step.Delay;
                    hold += step.Hold ?? 0;
                    if (step.Drop.HasValue) travel += step.DragTime;
                }
                draftSummary = actions + " 个动作 · 等待 " + RepeatTiming.Format(delay) + " ms" +
                    (hold == 0 ? "" : " · 按住 " + RepeatTiming.Format(hold) + " ms") +
                    (travel == 0 ? "" : " · 拖动 " + RepeatTiming.Format(travel) + " ms");
                validation.Text = draftSummary;
                validation.Foreground = Glass.Muted;
                apply.IsEnabled = true;
                stepMode.IsEnabled = true;
                return sequence;
            }
            catch (FormatException error)
            {
                validation.Text = error.Message;
                validation.Foreground = Glass.Gold;
                apply.IsEnabled = false;
                stepMode.IsEnabled = false;
                syntaxError = error as ActionSyntaxException;
                locateError.Visibility = syntaxError == null ? Visibility.Collapsed : Visibility.Visible;
                draft = null;
                return null;
            }
        }

        private static Button StepButton(string label, Action action)
        {
            var button = Glass.Button(label);
            button.Click += (sender, args) => action();
            return button;
        }

        private void SetMode(bool visual)
        {
            textFrame.Visibility = visual ? Visibility.Collapsed : Visibility.Visible;
            stepFrame.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
            tools.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
            textMode.Background = visual ? Glass.Surface : Glass.Selected;
            stepMode.Background = visual ? Glass.Selected : Glass.Surface;
            textMode.Foreground = visual ? Glass.Ink : Glass.Blue;
            stepMode.Foreground = visual ? Glass.Blue : Glass.Ink;
            RefreshFind();
        }

        private void RefreshStepButtons()
        {
            var count = draft == null ? 0 : draft.Steps.Length;
            var selected = SelectedSteps();
            var any = selected.Length != 0;
            up.IsEnabled = any && selected[0] > 0;
            down.IsEnabled = any && selected.Last() < count - 1;
            copy.IsEnabled = any && count + selected.Length <= ActionSequence.MaxSteps;
            insert.IsEnabled = wait.IsEnabled = count < ActionSequence.MaxSteps;
            createStep.IsEnabled = count < ActionSequence.MaxSteps;
            editStep.IsEnabled = selected.Length == 1 && selected[0] < count;
            repeatStep.IsEnabled = any && selected.Last() - selected[0] + 1 == selected.Length &&
                count + selected.Length <= ActionSequence.MaxSteps;
            remove.IsEnabled = any && draft != null && draft.Steps.Where((step, index) => !selected.Contains(index)).Any(step => !step.IsWait);
            trialButton.IsEnabled = trialWorker != null ? trialWorker.State.HasSession && !trialWorker.Stopping :
                any && draft != null && selected.Any(index => index < count && !draft.Steps[index].IsWait);
            if (draft != null && validation.Foreground == Glass.Muted)
                validation.Text = selected.Length > 1 ? draftSummary + " · 选中 " + selected.Length + " 步" : draftSummary;
        }

        private int[] SelectedSteps()
        {
            return steps.SelectedItems.Cast<StepRow>().Select(row => row.Number - 1).OrderBy(index => index).ToArray();
        }

        private int InsertionIndex()
        {
            var indices = SelectedSteps();
            return indices.Length == 0 ? 0 : indices.Last() + 1;
        }

        private void ShowSteps(params int[] selected)
        {
            var rows = draft.Steps.Select((step, index) => new StepRow { Number = index + 1, FullText = step.Line,
                Description = step.IsWait ? "等待" : step.TextInput != null ? "输入文字 · " + step.TextInput.Replace("\r", " ").Replace("\n", " ") :
                    step.Chord + (step.Anchor.HasValue ? "  " + step.Anchor.Value.Text : "") +
                    (step.Drop.HasValue ? " → " + step.Drop.Value.Text : "") +
                    (step.WheelNotches > 1 ? " · " + step.WheelNotches + " 格" : ""),
                Timing = step.IsWait ? RepeatTiming.Format(step.Delay) + " ms" :
                    step.Drop.HasValue ? RepeatTiming.Format(step.DragTime) + " ms" :
                    step.Hold.HasValue ? "按住 " + RepeatTiming.Format(step.Hold.Value) + " ms" :
                    step.Delay > 0 ? "等待 " + RepeatTiming.Format(step.Delay) + " ms" : "" }).ToArray();
            updatingSteps = true;
            try
            {
                steps.ItemsSource = rows;
                var indices = selected.Where(index => index >= 0 && index < rows.Length).ToArray();
                if (indices.Length == 0) steps.SelectedIndex = Math.Min(rows.Length - 1, selected.Length == 0 ? 0 : Math.Max(0, selected[0]));
                else foreach (var index in indices) steps.SelectedItems.Add(rows[index]);
                if (steps.SelectedItem != null) steps.ScrollIntoView(steps.SelectedItem);
            }
            finally { updatingSteps = false; }
            RefreshStepButtons();
            RefreshFind();
        }

        private void ChangeSteps(List<ActionSequence.Step> edited, params int[] selected)
        {
            var text = draft.Rewrite(edited);
            try { ActionSequence.Parse(text); }
            catch (FormatException error) { StepNotice(error.Message, true); return; }
            ChangeText(text, selected);
        }

        private void ChangeText(string text, params int[] selected)
        {
            if (text.Length > field.MaxLength)
            {
                validation.Text = "动作文本超过 4096 字。";
                validation.Foreground = Glass.Gold;
                return;
            }
            if (!String.Equals(field.Text, text, StringComparison.Ordinal))
            {
                field.BeginChange();
                try { field.SelectAll(); field.SelectedText = text; }
                finally { field.EndChange(); }
            }
            if (stepFrame.Visibility == Visibility.Visible && draft != null) ShowSteps(selected);
        }

        private void ChangeUndo(bool redo)
        {
            var selected = SelectedSteps();
            if (redo && field.CanRedo) field.Redo();
            else if (!redo && field.CanUndo) field.Undo();
            if (stepFrame.Visibility != Visibility.Visible) return;
            if (draft != null) ShowSteps(selected);
            else
            {
                SetMode(false);
                field.Focus();
            }
        }

        private void ImportText()
        {
            var picker = new OpenFileDialog { Title = "导入动作文本", Filter = "文本文件 (*.txt)|*.txt" };
            using (new ForegroundReturn()) if (picker.ShowDialog(this) != true) return;
            try
            {
                ImportSource(picker.FileName);
            }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                validation.Text = "导入失败。" + error.Message;
                validation.Foreground = Glass.Gold;
            }
        }

        private void ExportText()
        {
            var sequence = ParseDraft();
            if (sequence == null) return;
            var picker = new SaveFileDialog { Title = "导出动作文本", FileName = "ArcGlow-动作.txt", DefaultExt = ".txt",
                AddExtension = true, OverwritePrompt = true, Filter = "文本文件 (*.txt)|*.txt" };
            using (new ForegroundReturn()) if (picker.ShowDialog(this) != true) return;
            try
            {
                WriteSource(picker.FileName, sequence);
                validation.Text = "已导出动作文本";
            }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                validation.Text = "导出失败。" + error.Message;
                validation.Foreground = Glass.Gold;
            }
        }

        private void ImportSource(string path)
        {
            var sequence = ActionSequence.Parse(LayoutFile.ReadBounded(path, ActionSequence.MaxTextLength * 4 + 4));
            ChangeText(sequence.Source, 0);
        }

        private static void WriteSource(string path, ActionSequence sequence)
        {
            LayoutFile.WriteTextAtomically(path, sequence.Source);
        }

        private static string InitialText(ActionSequence sequence)
        {
            return sequence.Source == sequence.Text ? String.Join(Environment.NewLine, sequence.Steps.Select(step => step.Line)) : sequence.Source;
        }

        private void ShowSource()
        {
            if (draft != null && draft.HasSourceLocations && steps.SelectedItems.Count == 1) Reveal(draft.Location(steps.SelectedIndex));
        }

        private void Reveal(ActionSpan location)
        {
            SetMode(false);
            field.Focus();
            field.Select(Math.Min(location.Start, field.Text.Length), location.Length);
            var line = field.GetLineIndexFromCharacterIndex(field.SelectionStart);
            if (line >= 0 && line < field.LineCount) field.ScrollToLine(line);
        }

        private void MoveToEdge(bool first)
        {
            var selection = SelectedSteps();
            if (draft == null || selection.Length == 0) return;
            var remainder = draft.Steps.Where((step, index) => !selection.Contains(index)).ToList();
            var insertion = first ? 0 : remainder.Count;
            remainder.InsertRange(insertion, selection.Select(index => draft.Steps[index]));
            var positions = Enumerable.Range(insertion, selection.Length).ToArray();
            var source = draft.MoveWholeUnits(selection, first);
            if (source == null) ChangeSteps(remainder, positions);
            else ChangeText(source, positions);
        }

        private void ToggleTrial()
        {
            if (trialWorker != null)
            {
                StopOrRefreshTrial();
                return;
            }
            if (!trialButton.IsEnabled || draft == null) return;
            var selected = SelectedSteps().Select(index => draft.Steps[index]).ToArray();
            try
            {
                trialWorker = startTrial(new ActionSequence(selected));
                trialTimer.Start();
                RefreshTrial();
            }
            catch (FormatException error) { StepNotice(error.Message, true); }
        }

        private void StopOrRefreshTrial()
        {
            if (trialWorker.State.HasSession) stopTrial(trialWorker);
            RefreshTrial();
        }

        private void RefreshTrial()
        {
            var worker = trialWorker;
            if (worker == null) { trialTimer.Stop(); return; }
            var state = worker.State;
            if (state.HasSession)
            {
                var stopping = worker.Stopping;
                trialButton.Content = stopping ? "停止中" : "停止试跑";
                trialButton.IsEnabled = !stopping;
                validation.Text = stopping ? "正在释放按键" :
                    "正在试跑" + (String.IsNullOrEmpty(state.Detail) ? "" : " · " + state.Detail);
                validation.Foreground = Glass.Blue;
                return;
            }
            trialTimer.Stop();
            stopTrial(worker);
            trialWorker = null;
            trialButton.Content = "试跑所选";
            var result = worker.LatestDiagnostics();
            validation.Text = state.Phase == RunPhase.Complete ? "试跑完成 · " + result.Steps + " 步" :
                result.End == RunEnd.Manual ? "试跑已停止" : RunDiagnostics.EndText(result.End);
            validation.Foreground = Glass.Blue;
            RefreshStepButtons();
        }

        private void OpenFind()
        {
            findPanel.Visibility = Visibility.Visible;
            RefreshFind();
            findQuery.Focus();
            findQuery.SelectAll();
        }

        private void CloseFind()
        {
            findPanel.Visibility = Visibility.Collapsed;
            if (stepFrame.IsVisible) steps.Focus();
            else field.Focus();
        }

        private List<int> MatchingPositions(string query, bool visual)
        {
            var matches = new List<int>();
            if (query.Length == 0) return matches;
            if (visual)
            {
                if (draft == null) return matches;
                int number;
                if (query[0] == '#' && Int32.TryParse(RepeatTiming.NormalizeNumber(query.Substring(1), false),
                    NumberStyles.None, CultureInfo.InvariantCulture, out number))
                {
                    if (number > 0 && number <= draft.Steps.Length) matches.Add(number - 1);
                    return matches;
                }
                for (var index = 0; index < draft.Steps.Length; index++)
                {
                    var step = draft.Steps[index];
                    if (step.Line.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                        step.TextInput != null && step.TextInput.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                        matches.Add(index);
                }
            }
            else
            {
                var text = field.Text;
                var position = 0;
                while (position < text.Length)
                {
                    var match = text.IndexOf(query, position, StringComparison.OrdinalIgnoreCase);
                    if (match < 0) break;
                    matches.Add(match);
                    position = match + query.Length;
                }
            }
            return matches;
        }

        private void RefreshFind()
        {
            if (findPanel.Visibility != Visibility.Visible) return;
            var query = findQuery.Text.Trim();
            var visual = stepFrame.Visibility == Visibility.Visible;
            var matches = MatchingPositions(query, visual);
            var selected = visual ? steps.SelectedIndex : field.SelectionStart;
            var current = matches.IndexOf(selected) + 1;
            findPrevious.IsEnabled = findNext.IsEnabled = matches.Count != 0;
            findStatus.Text = query.Length == 0 ? "" : current + "/" + matches.Count;
        }

        private void FindMatch(int direction, bool includeCurrent = false)
        {
            if (findPanel.Visibility != Visibility.Visible) OpenFind();
            var query = findQuery.Text.Trim();
            var visual = stepFrame.Visibility == Visibility.Visible;
            var matches = MatchingPositions(query, visual);
            if (matches.Count != 0)
            {
                var selected = visual ? steps.SelectedIndex : field.SelectionStart;
                var offset = direction > 0 ? matches.FindIndex(index => includeCurrent ? index >= selected : index > selected) :
                    matches.FindLastIndex(index => index < selected);
                if (offset < 0) offset = direction > 0 ? 0 : matches.Count - 1;
                var target = matches[offset];
                if (visual)
                {
                    steps.SelectedIndex = target;
                    steps.ScrollIntoView(steps.SelectedItem);
                }
                else
                {
                    field.Select(target, query.Length);
                    var line = field.GetLineIndexFromCharacterIndex(target);
                    if (line >= 0 && line < field.LineCount) field.ScrollToLine(line);
                }
            }
            RefreshFind();
        }

        private void SelectMatches()
        {
            if (!findPanel.IsVisible || !stepFrame.IsVisible) return;
            var matches = MatchingPositions(findQuery.Text.Trim(), true);
            if (matches.Count == 0) return;
            updatingSteps = true;
            try
            {
                steps.SelectedItems.Clear();
                foreach (var index in matches) steps.SelectedItems.Add(steps.Items[index]);
                steps.ScrollIntoView(steps.SelectedItem);
            }
            finally { updatingSteps = false; }
            RefreshStepButtons();
            RefreshFind();
        }

        private void MoveStep(int offset)
        {
            if (offset < 0 ? !up.IsEnabled : !down.IsEnabled) return;
            var selection = SelectedSteps();
            var order = offset < 0 ? selection : selection.Reverse();
            var edited = draft.Steps.ToList();
            foreach (var from in order)
            {
                var to = from + offset;
                var step = edited[from];
                edited[from] = edited[to];
                edited[to] = step;
            }
            ChangeSteps(edited, selection.Select(index => index + offset).ToArray());
        }

        private void InsertStep(ActionSequence.Step step)
        {
            InsertSteps(new[] { step });
        }

        private void InsertSteps(ActionSequence.Step[] added)
        {
            if (draft.Steps.Length + added.Length > ActionSequence.MaxSteps)
            {
                StepNotice("序列最多保留 64 个动作与等待。", true);
                return;
            }
            var edited = draft.Steps.ToList();
            var position = InsertionIndex();
            edited.InsertRange(position, added);
            ChangeSteps(edited, Enumerable.Range(position, added.Length).ToArray());
        }

        private void DuplicateSteps()
        {
            if (copy.IsEnabled) InsertSteps(SelectedSteps().Select(index => draft.Steps[index]).ToArray());
        }

        private void RemoveStep()
        {
            if (!remove.IsEnabled) return;
            var list = SelectedSteps();
            ChangeSteps(draft.Steps.Where((step, index) => !list.Contains(index)).ToList(), list[0]);
        }

        private void TransferSelection(bool cut)
        {
            var selected = SelectedSteps();
            if (selected.Length == 0 || draft == null || cut && !remove.IsEnabled) return;
            try
            {
                Clipboard.SetText(StepText(selected));
                if (cut) RemoveStep();
                else StepNotice("已复制 " + selected.Length + " 步", false);
            }
            catch (ExternalException) { StepNotice("剪贴板暂时不可用。", true); }
        }

        private void PasteSteps()
        {
            if (draft == null) return;
            try { PasteStepText(Clipboard.GetText()); }
            catch (ExternalException) { StepNotice("剪贴板暂时不可用。", true); }
        }

        private string StepText(int[] selected)
        {
            return String.Join(Environment.NewLine, selected.Select(index => draft.Steps[index].Line));
        }

        private void PasteStepText(string text)
        {
            try { InsertSteps(ActionSequence.ParseSteps(text).Steps); }
            catch (FormatException error) { StepNotice(error.Message, true); }
        }

        private void OpenRepeat(string text)
        {
            if (!repeatStep.IsEnabled) return;
            validation.Foreground = Glass.Muted;
            RefreshStepButtons();
            header.IsEnabled = false;
            steps.IsEnabled = false;
            tools.Visibility = saveButtons.Visibility = Visibility.Collapsed;
            repeatPanel.Visibility = Visibility.Visible;
            repetitions.Text = text;
            DescribeRepeat();
            repetitions.Focus();
            repetitions.SelectAll();
        }

        private void CloseRepeat()
        {
            repeatPanel.Visibility = Visibility.Collapsed;
            header.IsEnabled = steps.IsEnabled = true;
            tools.Visibility = saveButtons.Visibility = Visibility.Visible;
            steps.Focus();
        }

        private int DescribeRepeat()
        {
            var selected = steps.SelectedItems.Count;
            var limit = selected == 0 || draft == null ? 0 : 1 + (ActionSequence.MaxSteps - draft.Steps.Length) / selected;
            int count;
            var valid = Int32.TryParse(RepeatTiming.NormalizeNumber(repetitions.Text, false), out count) && count >= 2 && count <= limit;
            repeatStatus.Text = valid ? "新增 " + (count - 1) * selected + " 步 · 共 " + (draft.Steps.Length + (count - 1) * selected) + " 步" :
                "重复总次数请输入 2–" + limit + "。";
            repeatStatus.Foreground = valid ? Glass.Muted : Glass.Gold;
            acceptRepeat.IsEnabled = valid;
            return valid ? count : 0;
        }

        private void ApplyRepeat()
        {
            var count = DescribeRepeat();
            if (count == 0) return;
            var indices = SelectedSteps();
            var block = indices.Select(index => draft.Steps[index]).ToArray();
            var edited = draft.Steps.ToList();
            var start = indices.Last() + 1;
            edited.InsertRange(start, Enumerable.Range(1, count - 1).SelectMany(index => block));
            var content = draft.WrapRepeat(indices[0], block.Length, count);
            if (content != null)
            {
                try { ActionSequence.Parse(content); }
                catch (FormatException) { content = null; }
            }
            if (content == null) content = draft.Rewrite(edited);
            if (content.Length > field.MaxLength)
            {
                repeatStatus.Text = "重复后的动作文本超过 4096 字。";
                repeatStatus.Foreground = Glass.Gold;
                return;
            }
            CloseRepeat();
            ChangeText(content, Enumerable.Range(indices[0], block.Length * count).ToArray());
        }

        private void StepNotice(string text, bool error)
        {
            validation.Text = text;
            validation.Foreground = error ? Glass.Gold : Glass.Muted;
        }
    }
}
