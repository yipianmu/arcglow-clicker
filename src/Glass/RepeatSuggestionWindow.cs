using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassClicker
{
    internal enum RepeatSuggestionChoice { Add, TakeOver, Trial, Ignore, PauseWindow, TrialStep }

    internal sealed class RepeatSuggestionWindow : GlassWindow
    {
        private const string OutsideTarget = "切回目标窗口后试跑";
        private const double CompactHeight = 200;
        private const string CoveredNote = "移开卡片可试跑";
        private const double PausedHeight = 126;
        private static readonly Brush ReviewSelection = Glass.Fill("#E1EBF9");
        private readonly RepeatClickOffer offer;
        private RepeatClickPattern placement;
        private readonly Action<RepeatSuggestionChoice> accept;
        private readonly Action<string> copyToClipboard;
        private readonly bool watchKeyboardForeground, watchPointGeometry;
        private readonly string offerTitle;
        private readonly Border card;
        private readonly TextBlock status, title, targetLabel, cadence, reviewInterval;
        private readonly TextBox sourceText;
        private readonly Border summary, statusLine, scriptLineHighlight;
        private readonly TranslateTransform scriptLinePosition = new TranslateTransform();
        private readonly RhythmPreview rhythm;
        private readonly Grid content, actions, reviewHeading, reviewBody, offerActions, reviewActions, runActions, takeoverActions, finishedActions, pausedActions;
        private readonly Button inspect, pauseWindow, add, take, hide, halt, trial;
        private readonly Button pointButton, scopeButton, reviewTake, reviewAdd, customSpeed, export;
        private readonly Button takeoverPause, finishRound, takeoverStop, pauseApplicationButton;
        private readonly Button[] speedButtons, reviewButtons, reviewNavigation, runButtons, takeoverButtons;
        private readonly Button[][] reviewRows;
        private readonly DispatcherTimer cardTimer;
        private DispatcherTimer pointFallback;
        private RepeatPointPreview pointPreview;
        private bool pointRefreshQueued;
        private bool pointsNeedCheck;
        private int? scopePreviewStep;
        private int selectedScriptStep = -1;
        private bool changingScript, trialStepKey;
        private RepeatScopePanel scopePanel;
        private RepeatWorker takeoverWorker;
        private TargetBinding takeoverTarget;
        private RunControls takeoverControls;
        private long takeoverSession;
        private bool showTakeoverCounts = true;
        private long shownCycles, shownLimit;
        private int shownSeconds = -1;
        private string shownRunStatus;
        private bool choosingScope;
        private Action stopTrial;
        private Func<string> undoWindowPause, pauseApplication;
        private bool reviewing, finished, workspaceFull;
        private bool returnToHistory, placementRestricted;
        private bool targetForeground = true, targetAvailable = true;
        private Button keyboardButton, pressedButton, formerReviewButton;
        private int pressedKey;
        private decimal playbackSpeed = 1;
        private double reviewHeight;
        internal RepeatClickOffer OriginalOffer { get { return offer; } }
        internal decimal PlaybackSpeed { get { return playbackSpeed; } }
        internal bool SpeedChosen { get; private set; }
        internal bool ScopeChosen { get; private set; }
        public RepeatClickOffer SelectedOffer { get; private set; }
        public bool IsTrial { get; private set; }
        public bool AwaitingChoice { get { return !IsTrial && !IsTakeover && !finished; } }
        public bool CanAcceptChoice { get { return AwaitingChoice && !choosingScope; } }
        public RepeatScope SelectedScope { get; private set; }
        public bool Replaceable { get { return finished || AwaitingChoice && !reviewing; } }
        internal bool IsTakeover { get { return takeoverWorker != null; } }
        public IntPtr TargetWindow { get { return offer.Handle.Window; } }

        public RepeatSuggestionWindow(RepeatClickOffer offer, Action<RepeatSuggestionChoice> accept, bool topmost,
            Action<string> copyToClipboard = null, bool watchKeyboardForeground = false, bool watchPointGeometry = false)
            : base("重复点击建议", 364, CompactHeight, true, topmost)
        {
            this.offer = offer;
            this.accept = accept;
            placement = offer.Pattern;
            SelectedOffer = offer;
            var stepCount = offer.Pattern.Count;
            reviewHeight = stepCount > 6 ? 291 + 16 * (stepCount - 6) : stepCount > 4 ? 267 : 233;
            this.copyToClipboard = copyToClipboard ?? Clipboard.SetText;
            this.watchKeyboardForeground = watchKeyboardForeground;
            this.watchPointGeometry = watchPointGeometry;
            ProtectFocus(true);
            card = Glass.Card(new Thickness(14));
            var body = new Grid();
            for (var index = 0; index < 5; index++)
                body.RowDefinitions.Add(new RowDefinition { Height = index == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            card.Child = body;
            Content = card;

            var heading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            heading.MinHeight = 28;
            heading.Background = Brushes.Transparent;
            DragBy(heading, point => RefreshPlacement());
            offerTitle = offer.Pattern.Count == 1 ? "重复点击建议" : "多步点击建议";
            title = Glass.Text(offerTitle, 16, Glass.Ink, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            Glass.On(heading, title, 0, 0);
            inspect = Glass.Button("查看脚本");
            inspect.Height = 28;
            inspect.Click += (sender, args) => ShowReview();
            Glass.On(heading, inspect, 0, 2);
            pointButton = MakeButton("显示点位", TogglePointPreview);
            scopeButton = MakeButton("接手设置", ShowScope);
            AutomationProperties.SetName(scopeButton, "接手设置");
            reviewTake = MakeButton("接手执行", () => accept(RepeatSuggestionChoice.TakeOver), true);
            var headerButtons = new[] { pointButton, scopeButton, reviewTake };
            reviewHeading = Glass.EqualButtons(28, 6, headerButtons);
            reviewHeading.Width = 244;
            Glass.On(heading, reviewHeading, 0, 2);
            Glass.On(body, heading, 0, 0);
            targetLabel = Glass.Text(offer.Binding.Name, 11, Glass.Muted);
            targetLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            Glass.Hint(targetLabel, targetLabel.Text);
            var details = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), GridLength.Auto);
            details.Margin = new Thickness(0, 4, 0, 0);
            reviewInterval = Glass.Text("每轮 " + offer.Pattern.Interval + " ms", 11, Glass.Muted);
            Glass.On(details, targetLabel, 0, 0);
            Glass.On(details, reviewInterval, 0, 2);
            Glass.On(body, details, 1, 0);

            content = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            var schedule = Caption(offer);
            cadence = Glass.Text(schedule, 12, Glass.Ink, true);
            cadence.TextTrimming = TextTrimming.CharacterEllipsis;
            cadence.TextAlignment = TextAlignment.Center;
            Glass.Hint(cadence, schedule);
            summary = Glass.Tile("#F1F4F9", 10, new Thickness(8, 5, 8, 5));
            var rhythmSummary = new StackPanel();
            rhythmSummary.Children.Add(cadence);
            rhythm = new RhythmPreview(offer.Pattern)
            {
                Height = 12, Margin = new Thickness(6, 4, 6, 0), IsHitTestVisible = false
            };
            rhythmSummary.Children.Add(rhythm);
            summary.Child = rhythmSummary;
            summary.MinHeight = 30;
            summary.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(summary);

            sourceText = new TextBox
            {
                IsReadOnly = true, Text = offer.Sequence.Source, FontFamily = Glass.Font, FontSize = 11.5,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetName(sourceText, "建议脚本");
            sourceText.SelectionChanged += (sender, args) => SelectPreviewStep();
            sourceText.PreviewMouseRightButtonDown += (sender, args) =>
            {
                var index = sourceText.GetCharacterIndexFromPoint(args.GetPosition(sourceText), false);
                if (index < 0 || index >= sourceText.SelectionStart && index < sourceText.SelectionStart + sourceText.SelectionLength) return;
                sourceText.Select(index, 0);
                SelectPreviewStep();
            };
            Glass.StyleVerticalScrollBars(sourceText);
            var script = Glass.DialogField(sourceText, new Thickness(8, 6, 8, 6));
            scriptLineHighlight = new Border
            {
                Background = ReviewSelection, CornerRadius = new CornerRadius(10), Margin = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
                RenderTransform = scriptLinePosition
            };
            var scriptSurface = new Grid { ClipToBounds = true };
            script.Child = scriptSurface;
            scriptSurface.Children.Add(scriptLineHighlight);
            scriptSurface.Children.Add(sourceText);
            sourceText.SizeChanged += (sender, args) => UpdateScriptLineHighlight();
            sourceText.IsVisibleChanged += (sender, args) => UpdateScriptLineHighlight();
            sourceText.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, args) => UpdateScriptLineHighlight()));
            reviewBody = new Grid();
            reviewBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            reviewBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(7) });
            reviewBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            speedButtons = new[] { .75m, 1m, 1.25m }.Select(speed =>
            {
                var rate = speed.ToString("0.##", CultureInfo.InvariantCulture);
                var button = MakeButton(rate + "×", () => SetPlaybackSpeed(speed));
                button.Tag = speed;
                AutomationProperties.SetName(button, "速度 " + rate + " 倍");
                if (speed < offer.MinimumPlaybackSpeed)
                {
                    Glass.Hint(button, "此脚本最低 " + offer.MinimumPlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + " 倍");
                    ToolTipService.SetShowOnDisabled(button, true);
                }
                return button;
            }).ToArray();
            customSpeed = MakeButton("自定速度", EditCustomSpeed);
            AutomationProperties.SetName(customSpeed, "自定速度");
            var speedChoices = speedButtons.Concat(new[] { customSpeed }).ToArray();
            Glass.On(reviewBody, Glass.EqualButtons(28, 8, speedChoices), 0, 0);
            Glass.On(reviewBody, script, 2, 0);
            content.Children.Add(reviewBody);
            Glass.On(body, content, 2, 0);

            status = Glass.Text("", 10.5, Glass.Muted);
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            statusLine = Glass.DialogStatus(status, 8);
            Glass.On(body, statusLine, 3, 0);
            pauseWindow = MakeButton("暂停此窗", () => accept(RepeatSuggestionChoice.PauseWindow));
            AutomationProperties.SetName(pauseWindow, "暂停此窗口的重复点击建议");
            Glass.Hint(pauseWindow, "恢复或关闭此窗口前，不再提示重复点击。");
            add = MakeButton("添加脚本", () => accept(RepeatSuggestionChoice.Add));
            take = MakeButton("接手", () => accept(RepeatSuggestionChoice.TakeOver), true);
            offerActions = Glass.EqualButtons(30, 8, MakeButton("忽略", () => accept(RepeatSuggestionChoice.Ignore)), pauseWindow, add, take);
            trial = MakeButton("试跑一轮", () => accept(RepeatSuggestionChoice.Trial));
            var copy = MakeButton("复制脚本", CopyScript);
            AutomationProperties.SetAcceleratorKey(copy, "Ctrl+C");
            export = MakeButton("导出", ExportScript);
            AutomationProperties.SetName(export, "导出连点配置");
            Glass.Hint(export, "导出为可导入的连点配置");
            reviewAdd = MakeButton("添加", () => accept(RepeatSuggestionChoice.Add));
            AutomationProperties.SetName(reviewAdd, "添加脚本到工作台");
            reviewButtons = new[] { MakeButton("返回", ExitReview), copy, export, trial, reviewAdd };
            foreach (var button in reviewButtons) button.Padding = new Thickness(5, 0, 5, 0);
            reviewNavigation = reviewButtons.Concat(speedChoices).Concat(headerButtons).ToArray();
            reviewRows = new[] { headerButtons, speedChoices, reviewButtons };
            reviewActions = Glass.EqualButtons(30, 8, reviewButtons);
            hide = MakeButton("关闭试跑", Close);
            halt = MakeButton("停止", RequestStop, true);
            runButtons = new[] { hide, halt };
            runActions = Glass.EqualButtons(30, 8, runButtons);
            takeoverPause = MakeButton("暂停", ToggleTakeoverPause);
            finishRound = MakeButton("本轮后停", ApplyTakeoverRoundStop);
            takeoverStop = MakeButton("立即停止", RequestStop, true);
            takeoverButtons = new[] { MakeButton("收起", Close), takeoverPause, finishRound, takeoverStop };
            takeoverActions = Glass.EqualButtons(30, 8, takeoverButtons);
            finishedActions = Glass.EqualButtons(30, 8, MakeButton("关闭", Close));
            pauseApplicationButton = MakeButton("暂停应用", PauseApplication);
            pausedActions = Glass.EqualButtons(30, 8, MakeButton("完成", Close),
                pauseApplicationButton, MakeButton("撤销暂停", UndoWindowPause, true));
            actions = new Grid();
            actions.Children.Add(offerActions);
            actions.Children.Add(reviewActions);
            actions.Children.Add(runActions);
            actions.Children.Add(takeoverActions);
            actions.Children.Add(finishedActions);
            actions.Children.Add(pausedActions);
            Glass.On(body, actions, 4, 0);

            cardTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(14) };
            cardTimer.Tick += (sender, args) =>
            {
                if (takeoverWorker == null) Close();
                else RefreshTakeoverProgress();
            };
            Closed += (sender, args) =>
            {
                cardTimer.Stop();
                takeoverWorker = null;
                takeoverTarget = null;
                StopPointPreview();
            };
            PreviewMouseDown += (sender, args) =>
            {
                if (args.ChangedButton != MouseButton.Left) return;
                var source = args.OriginalSource as DependencyObject;
                if (IsTakeover && OverlayInput.IsWithin(source, card))
                    StartScriptKeys(takeoverButtons.FirstOrDefault(button => OverlayInput.IsWithin(source, button)));
                else if (reviewing && OverlayInput.IsWithin(source, choosingScope ? scopePanel.Body : reviewBody))
                    StartScriptKeys();
            };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (args.IsRepeat) return;
                Escape();
            };
            UpdateSpeedButtons();
            RefreshActions();
        }

        private static Button MakeButton(string caption, Action action, bool primary = false)
        {
            var button = primary ? Glass.Button(caption, Glass.Primary, Brushes.White) : Glass.Button(caption);
            button.Click += (sender, args) => action();
            return button;
        }

        private static string Caption(RepeatClickOffer choice)
        {
            return choice.Pattern.Count == 1 ? ActionSequence.Name(choice.Pattern[0].Button) + "  ·  每 " + choice.Pattern.Interval + " ms" :
                choice.Pattern.Count + " 步循环  ·  每轮 " + choice.Pattern.Interval + " ms";
        }

        private void SetPlaybackSpeed(decimal speed)
        {
            if (!reviewing || !CanAcceptChoice) return;
            ApplyPlaybackSpeed(speed);
            if (playbackSpeed == speed) SpeedChosen = true;
        }

        private void EditCustomSpeed()
        {
            if (!reviewing || !CanAcceptChoice) return;
            var window = new RepeatSpeedDialog(this, playbackSpeed, offer.MinimumPlaybackSpeed);
            if (ShowReviewDialog(window.ShowDialog, customSpeed)) SetPlaybackSpeed(window.Value);
        }

        private void ApplyPlaybackSpeed(decimal speed)
        {
            if (playbackSpeed == speed || speed < offer.MinimumPlaybackSpeed || speed > RepeatClickOffer.MaximumSpeed) return;
            SelectedOffer = offer.AtSpeed(speed);
            playbackSpeed = speed;
            reviewInterval.Text = "每轮 " + SelectedOffer.Pattern.Interval + " ms";
            changingScript = true;
            sourceText.Text = SelectedOffer.Sequence.Source;
            changingScript = false;
            if (selectedScriptStep >= 0) SelectScriptLine(selectedScriptStep);
            else UpdateScriptLineHighlight();
            cadence.Text = Caption(SelectedOffer);
            Glass.Hint(cadence, cadence.Text);
            rhythm.Update(SelectedOffer.Pattern);
            UpdateSpeedButtons();
            if (!targetAvailable) Status("原窗口已关闭", true);
            else Status(targetForeground ? CustomScopeNote() : OutsideTarget);
        }

        private void UpdateSpeedButtons()
        {
            foreach (var button in speedButtons)
            {
                var selected = (decimal)button.Tag == playbackSpeed;
                button.Background = selected ? ReviewSelection : Glass.Surface;
                button.Foreground = selected ? Glass.Blue : Glass.Ink;
                AutomationProperties.SetItemStatus(button, selected ? "已选" : "");
            }
            var custom = speedButtons.All(button => (decimal)button.Tag != playbackSpeed);
            customSpeed.Content = custom ? playbackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "×" : "自定速度";
            customSpeed.Background = custom ? ReviewSelection : Glass.Surface;
            customSpeed.Foreground = custom ? Glass.Blue : Glass.Ink;
            AutomationProperties.SetItemStatus(customSpeed, custom ? "已选 " + customSpeed.Content : "");
        }

        public void ShowAt()
        {
            if (!offer.Handle.IsCurrent || !Windows.IsForeground(TargetWindow) || !TryPlace())
            {
                Close();
                return;
            }
            Show();
            cardTimer.Start();
            RaiseWithoutFocus();
        }

        private bool TryPlace()
        {
            var area = Glass.Screen(placement.Point).WorkingArea;
            var width = (int)Math.Ceiling(Width * Scale);
            var margin = (int)Math.Ceiling(16 * Scale);
            var usable = new Windows.Rectangle { Left = area.Left, Right = area.Right, Top = area.Top, Bottom = area.Bottom };
            var requestedHeight = reviewHeight;
            ScreenPoint origin;
            if (!RepeatClickOffer.TryFindPlacement(placement, usable, width, (int)Math.Ceiling(reviewHeight * Scale), margin, out origin))
            {
                reviewHeight = CompactHeight;
                if (!RepeatClickOffer.TryFindPlacement(placement, usable, width, (int)Math.Ceiling(Height * Scale), margin, out origin))
                {
                    reviewHeight = requestedHeight;
                    return false;
                }
            }
            Move(origin);
            if (IsAwayFromClicks()) return true;
            reviewHeight = requestedHeight;
            return false;
        }

        internal void ShowHistoryReview(ScreenPoint origin)
        {
            returnToHistory = true;
            reviewing = true;
            var available = offer.Handle.IsCurrent;
            if (available) placement = offer.CurrentPlacement();
            if (!available || !TryPlace())
            {
                Height = reviewHeight;
                Move(origin);
                placementRestricted = available && !IsAwayFromClicks();
            }
            ForegroundChanged(Windows.Root(Windows.CurrentForeground()));
            UpdateAvailability();
            Show();
            ShowReview();
            RaiseWithoutFocus();
        }

        private bool IsAwayFromClicks()
        {
            Windows.Rectangle bounds;
            var margin = (int)Math.Ceiling(16 * Scale);
            return Windows.GetWindowRect(Hwnd, out bounds) &&
                RepeatClickOffer.NearestPointDistance(placement, bounds) >= (long)margin * margin;
        }

        internal bool RefreshPlacement()
        {
            if (!AwaitingChoice || !targetAvailable) return !placementRestricted;
            placement = offer.CurrentPlacement();
            var covered = !IsAwayFromClicks();
            if (placementRestricted == covered) return !covered;
            placementRestricted = covered;
            if (covered) StopPointPreview();
            UpdateAvailability();
            Status(!targetForeground ? OutsideTarget : covered ? CoveredNote : CustomScopeNote(), targetForeground && covered);
            return !covered;
        }

        internal void RestoreChoices(decimal speed, RepeatScope scope)
        {
            ApplyPlaybackSpeed(speed);
            ApplyScope(scope);
        }

        internal void ReviewFromTray()
        {
            if (!reviewing) ShowReview();
            RaiseWithoutFocus();
        }

        private void ShowReview()
        {
            if (!AwaitingChoice) return;
            cardTimer.Stop();
            reviewing = true;
            if (sourceText.ContextMenu == null) CreateScriptMenu();
            Height = ReviewFits() ? reviewHeight : CompactHeight;
            title.Text = "点击脚本";
            if (!targetAvailable) Status("原窗口已关闭", true);
            else Status(!targetForeground ? OutsideTarget : placementRestricted ? CoveredNote : CustomScopeNote(),
                targetForeground && placementRestricted);
            RefreshActions();
            StartScriptKeys();
        }

        private bool ReviewFits()
        {
            Windows.Rectangle bounds;
            if (!Windows.GetWindowRect(Hwnd, out bounds)) return false;
            var scale = Scale;
            var margin = (int)Math.Ceiling(16 * scale);
            var area = Glass.Screen(new ScreenPoint(bounds.Left, bounds.Top)).WorkingArea;
            bounds.Bottom = bounds.Top + (int)Math.Ceiling(reviewHeight * scale);
            return bounds.Left >= area.Left && bounds.Right <= area.Right && bounds.Top >= area.Top &&
                bounds.Bottom <= area.Bottom - margin &&
                (!targetAvailable || placementRestricted || RepeatClickOffer.NearestPointDistance(placement, bounds) >= (long)margin * margin);
        }

        private void ExitReview()
        {
            if (choosingScope) return;
            StopPointPreview();
            OverlayInput.End(this, false);
            if (returnToHistory || !targetAvailable || !targetForeground)
            {
                Close();
                return;
            }
            reviewing = false;
            Height = CompactHeight;
            title.Text = offerTitle;
            Status(workspaceFull ? "任务已满，可先试跑" : CustomScopeNote());
            RefreshActions();
            cardTimer.Start();
        }

        private void ShowScope()
        {
            if (!reviewing || !CanAcceptChoice) return;
            scopePreviewStep = pointPreview == null ? (int?)null : pointPreview.SelectedStep;
            StopPointPreview();
            if (scopePanel == null)
            {
                scopePanel = new RepeatScopePanel(() => CloseScope(false), () => CloseScope(true), ReviewSelection, EditCustomScope);
                content.Children.Add(scopePanel.Body);
                actions.Children.Add(scopePanel.Actions);
            }
            choosingScope = true;
            scopePanel.Load(SelectedScope);
            title.Text = "接手设置";
            Status(targetForeground ? "" : OutsideTarget);
            RefreshActions();
            StartScriptKeys();
            if (OverlayInput.Editing(card)) SelectKeyboard(scopePanel.Back);
        }

        private void CloseScope(bool apply)
        {
            if (!choosingScope) return;
            if (apply)
            {
                ApplyScope(scopePanel.Draft);
                ScopeChosen = true;
            }
            choosingScope = false;
            title.Text = "点击脚本";
            if (!targetAvailable) Status("原窗口已关闭", true);
            else Status(targetForeground ? CustomScopeNote() : OutsideTarget);
            RefreshActions();
            StartScriptKeys();
            if (OverlayInput.Editing(card)) SelectKeyboard(scopeButton);
            var previewStep = scopePreviewStep;
            scopePreviewStep = null;
            if (previewStep.HasValue && PointPreviewAllowed()) StartPointPreview(previewStep.Value);
        }

        private RepeatScope? EditCustomScope(bool duration, RepeatScope initial)
        {
            var window = new RepeatScopeValueDialog(this, initial, duration);
            return ShowReviewDialog(window.ShowDialog, duration ? scopePanel.CustomDuration : scopePanel.CustomRounds) ?
                window.Value : (RepeatScope?)null;
        }

        private bool ShowReviewDialog(Func<bool?> show, Button returnTo)
        {
            OverlayInput.End(this, false);
            bool applied;
            using (new ForegroundReturn()) applied = show() == true;
            if (!IsVisible || !reviewing) return false;
            ForegroundChanged(Windows.Root(Windows.CurrentForeground()));
            StartScriptKeys();
            if (OverlayInput.Editing(card)) SelectKeyboard(returnTo);
            return applied;
        }

        private void ApplyScope(RepeatScope scope)
        {
            SelectedScope = scope;
            var limited = scope.Limited;
            var label = scope.Caption;
            scopeButton.Content = !limited ? "接手设置" : scope.IsPreset ? label : scope.Rounds > 0 ? "轮数上限" : "时间上限";
            scopeButton.Background = limited ? ReviewSelection : Glass.Surface;
            scopeButton.Foreground = limited ? Glass.Blue : Glass.Ink;
            Glass.Hint(scopeButton, limited ? label : "");
            AutomationProperties.SetItemStatus(scopeButton, label);
            take.Content = scope.IsPreset ? "接手 " + label : "接手";
            AutomationProperties.SetItemStatus(reviewTake, label);
        }

        private string CustomScopeNote()
        {
            if (!SelectedScope.Limited || SelectedScope.IsPreset) return "";
            return (SelectedScope.Rounds > 0 ? "上限 " : "时限 ") + SelectedScope.Caption;
        }

        private void TogglePointPreview()
        {
            if (!PointPreviewAllowed()) return;
            StartScriptKeys();
            if (pointPreview != null)
            {
                StopPointPreview();
                return;
            }
            StartPointPreview(selectedScriptStep);
        }

        private bool PointPreviewAllowed()
        {
            return reviewing && CanAcceptChoice && targetForeground && targetAvailable && !placementRestricted;
        }

        private void StartPointPreview(int selectedStep)
        {
            pointPreview = new RepeatPointPreview(SelectedOffer);
            pointPreview.SelectStep(selectedStep);
            RefreshPointPreview();
            if (pointPreview == null) return;
            if (pointsNeedCheck)
            {
                pointsNeedCheck = false;
                UpdateAvailability();
            }
            pointButton.Content = "隐藏点位";
            pointButton.Background = ReviewSelection;
            pointButton.Foreground = Glass.Blue;
            AutomationProperties.SetItemStatus(pointButton, "正在显示");
            Status(CustomScopeNote());
            RaiseWithoutFocus();
            if (watchPointGeometry || pointPreview.HasChildReceivers)
            {
                // Some native controls do not announce that they became hidden.
                var interval = watchPointGeometry ? 200 : 450;
                pointFallback = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(interval) };
                pointFallback.Tick += (sender, args) =>
                {
                    if (pointPreview != null && (watchPointGeometry || !pointPreview.ReceiversVisible())) RefreshPointPreview();
                };
                pointFallback.Start();
            }
        }

        private void SelectPreviewStep()
        {
            if (changingScript) return;
            var text = sourceText.Text;
            var start = Math.Min(sourceText.SelectionStart, text.Length);
            var end = Math.Min(start + sourceText.SelectionLength, text.Length);
            var step = 0;
            for (var index = 0; index < start; index++)
                if (text[index] == '\n') step++;
            for (var index = start; index < end; index++)
                if (text[index] == '\n') { step = -1; break; }
            selectedScriptStep = step;
            if (pointPreview != null) pointPreview.SelectStep(step);
            UpdateScriptLineHighlight();
        }

        private bool ReadScriptLine(int step, out int start, out int end)
        {
            var source = sourceText.Text;
            start = end = 0;
            if (step < 0) return false;
            for (var index = 0; index < step; index++)
            {
                var next = source.IndexOf('\n', start);
                if (next < 0) return false;
                start = next + 1;
            }
            end = source.IndexOf('\n', start);
            if (end < 0) end = source.Length;
            if (end > start && source[end - 1] == '\r') end--;
            return start < end;
        }

        private void SelectScriptLine(int step)
        {
            int start, end;
            if (!ReadScriptLine(step, out start, out end)) return;
            sourceText.Select(start, end - start);
            SelectPreviewStep();
            if (!sourceText.IsVisible) return;
            var visualLine = sourceText.GetLineIndexFromCharacterIndex(start);
            if (visualLine >= 0 && (visualLine < sourceText.GetFirstVisibleLineIndex() ||
                visualLine > sourceText.GetLastVisibleLineIndex())) sourceText.ScrollToLine(visualLine);
        }

        private void UpdateScriptLineHighlight()
        {
            int start, end;
            if (!sourceText.IsVisible || !ReadScriptLine(selectedScriptStep, out start, out end))
            {
                scriptLineHighlight.Visibility = Visibility.Collapsed;
                return;
            }
            var first = sourceText.GetRectFromCharacterIndex(start);
            var last = sourceText.GetRectFromCharacterIndex(end - 1, true);
            var top = Math.Max(2, first.Top);
            var bottom = Math.Min(sourceText.ActualHeight - 2, last.Bottom);
            if (first.IsEmpty || last.IsEmpty || bottom <= top)
            {
                scriptLineHighlight.Visibility = Visibility.Collapsed;
                return;
            }
            scriptLinePosition.Y = top;
            scriptLineHighlight.Height = bottom - top;
            scriptLineHighlight.Visibility = Visibility.Visible;
        }

        private bool CanTrialScriptStep
        {
            get { return reviewing && CanAcceptChoice && trial.IsEnabled && selectedScriptStep >= 0; }
        }

        internal RepeatClickOffer SelectedScriptStepOffer()
        {
            return CanTrialScriptStep ? SelectedOffer.ForScriptStep(selectedScriptStep) : null;
        }

        private void CreateScriptMenu()
        {
            var menu = new QuickMenu();
            var one = menu.Add("试跑所选步骤", "M3,1 L12,6.5 L3,12 Z", () => accept(RepeatSuggestionChoice.TrialStep));
            AutomationProperties.SetAcceleratorKey(one, "Ctrl+Enter");
            menu.Separate();
            menu.Add("复制", "M4,4 L12,4 L12,12 L4,12 Z M1,9 L1,1 L9,1", CopyReviewSelection);
            menu.Add("全选", "M1,1 L12,1 L12,12 L1,12 Z M3,5 L10,5 M3,8 L10,8", sourceText.SelectAll);
            menu.Opened += (sender, args) => one.IsEnabled = CanTrialScriptStep;
            sourceText.ContextMenu = menu;
        }

        internal void QueuePointRefresh(IntPtr window = default(IntPtr))
        {
            if (pointPreview == null || pointRefreshQueued || window != IntPtr.Zero && !pointPreview.Tracks(window)) return;
            pointRefreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                pointRefreshQueued = false;
                RefreshPointPreview();
            }));
        }

        private void RefreshPointPreview()
        {
            if (pointPreview == null || pointPreview.Refresh(Topmost)) return;
            StopPointPreview();
            var foreground = Windows.Root(Windows.CurrentForeground());
            if (foreground != TargetWindow || !offer.Handle.IsCurrent) ForegroundChanged(foreground);
            else
            {
                pointsNeedCheck = true;
                UpdateAvailability();
                Status("点击位置已变化", true);
            }
        }

        internal void StopPointPreview()
        {
            if (pointPreview == null) return;
            if (pointFallback != null)
            {
                pointFallback.Stop();
                pointFallback = null;
            }
            pointPreview.Dispose();
            pointPreview = null;
            pointButton.Content = "显示点位";
            pointButton.Background = Glass.Surface;
            pointButton.Foreground = Glass.Ink;
            AutomationProperties.SetItemStatus(pointButton, "");
        }

        private void StartScriptKeys(Button initialButton = null)
        {
            if (!IsVisible || OverlayInput.Editing(card)) return;
            var onTarget = IsTakeover ? takeoverTarget != null && Windows.IsForeground(takeoverTarget.Window) :
                targetForeground && targetAvailable;
            if (!onTarget) return;
            if (OverlayInput.Begin(this, card, AcceptScriptKey, PressScriptKey, committed => SelectKeyboard(null),
                ReleaseScriptKey, watchForeground: watchKeyboardForeground))
                SelectKeyboard(initialButton ?? (IsTakeover ? takeoverButtons[0] : IsTrial ? halt :
                    choosingScope ? scopePanel.Back : reviewButtons[0]));
        }

        private bool AcceptScriptKey(int key, ModifierKeys modifiers)
        {
            if (!IsTakeover && (!reviewing || !targetForeground || !targetAvailable)) return false;
            if (key == 0x09) return modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift;
            if (modifiers == ModifierKeys.Control && key == 0x0d) return CanTrialScriptStep;
            if (modifiers == ModifierKeys.Control && (key == 0x26 || key == 0x28))
                return pointPreview != null && CanAcceptChoice && SelectedOffer.Pattern.Count > 1;
            if (key == 'C') return CanAcceptChoice && modifiers == ModifierKeys.Control;
            if (!IsTakeover && !IsTrial && (key == 0x26 || key == 0x28)) return modifiers == ModifierKeys.None;
            return modifiers == ModifierKeys.None &&
                (key == 0x0d || key == 0x20 || key == 0x1b || key == 0x25 || key == 0x27);
        }

        private void PressScriptKey(int key, ModifierKeys modifiers)
        {
            if (modifiers == ModifierKeys.Control)
            {
                if (key == 0x0d) trialStepKey = CanTrialScriptStep;
                else if ((key == 0x26 || key == 0x28) && pointPreview != null)
                {
                    var next = selectedScriptStep < 0 ? 0 : selectedScriptStep + (key == 0x26 ? -1 : 1);
                    SelectScriptLine(Math.Min(SelectedOffer.Pattern.Count - 1, Math.Max(0, next)));
                }
                return;
            }
            var singleRow = IsTakeover ? takeoverButtons : IsTrial ? runButtons : null;
            if (key == 0x09)
            {
                var buttons = singleRow ?? (choosingScope ? scopePanel.Navigation : reviewNavigation);
                MoveKeyboard(buttons, modifiers == ModifierKeys.Shift ? -1 : 1);
            }
            else if (key >= 0x25 && key <= 0x28)
            {
                if (singleRow != null) MoveKeyboard(singleRow, key == 0x25 ? -1 : 1);
                else MoveKeyboardInRows(choosingScope ? scopePanel.Rows : reviewRows, key);
            }
            else if ((key == 0x0d || key == 0x20) && pressedButton == null && keyboardButton != null && keyboardButton.IsEnabled)
            {
                pressedKey = key;
                pressedButton = keyboardButton;
                pressedButton.Opacity = .78;
            }
        }

        private void ReleaseScriptKey(int key)
        {
            if (key == 0x1b)
            {
                Escape();
                return;
            }
            if (key == 'C' && CanAcceptChoice)
            {
                CopyReviewSelection();
                return;
            }
            if (key == 0x0d && trialStepKey)
            {
                trialStepKey = false;
                if (CanTrialScriptStep) accept(RepeatSuggestionChoice.TrialStep);
                return;
            }
            if (pressedButton == null || key != pressedKey) return;
            var button = pressedButton;
            ClearKeyPress();
            if (button == keyboardButton && button.IsEnabled && button.IsVisible)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }

        private void Escape()
        {
            var menu = sourceText.ContextMenu;
            if (menu != null && menu.IsOpen) menu.IsOpen = false;
            else if (IsTrial) RequestStop();
            else if (choosingScope) CloseScope(false);
            else if (reviewing && AwaitingChoice) ExitReview();
            else Close();
        }

        private void MoveKeyboard(Button[] buttons, int step)
        {
            var index = Array.IndexOf(buttons, keyboardButton);
            for (var count = 0; count < buttons.Length; count++)
            {
                index = (index + step + buttons.Length) % buttons.Length;
                if (!buttons[index].IsEnabled) continue;
                SelectKeyboard(buttons[index]);
                return;
            }
        }

        private void MoveKeyboardInRows(Button[][] rows, int key)
        {
            for (var row = 0; row < rows.Length; row++)
            {
                var index = Array.IndexOf(rows[row], keyboardButton);
                if (index < 0) continue;
                if (key == 0x25 || key == 0x27) MoveKeyboard(rows[row], key == 0x25 ? -1 : 1);
                else
                {
                    var next = row + (key == 0x26 ? -1 : 1);
                    if (next >= 0 && next < rows.Length)
                    {
                        var x = keyboardButton.TranslatePoint(new Point(keyboardButton.ActualWidth / 2, 0), card).X;
                        Button nearest = null;
                        var distance = Double.PositiveInfinity;
                        foreach (var candidate in rows[next])
                        {
                            if (!candidate.IsEnabled || !candidate.IsVisible) continue;
                            var gap = Math.Abs(x - candidate.TranslatePoint(new Point(candidate.ActualWidth / 2, 0), card).X);
                            if (gap >= distance) continue;
                            nearest = candidate;
                            distance = gap;
                        }
                        if (nearest != null) SelectKeyboard(nearest);
                    }
                }
                return;
            }
        }

        private void SelectKeyboard(Button button)
        {
            ClearKeyPress();
            if (keyboardButton != null)
            {
                keyboardButton.BorderBrush = Brushes.Transparent;
                keyboardButton.ClearValue(BorderThicknessProperty);
            }
            keyboardButton = button;
            if (button == null) return;
            button.BorderBrush = Glass.Blue;
            button.BorderThickness = new Thickness(1);
        }

        private void ClearKeyPress()
        {
            trialStepKey = false;
            if (pressedButton == null) return;
            pressedButton.ClearValue(OpacityProperty);
            pressedButton = null;
        }

        private void RefreshActions()
        {
            var pauseFeedback = undoWindowPause != null;
            inspect.Visibility = AwaitingChoice && !reviewing ? Visibility.Visible : Visibility.Collapsed;
            reviewHeading.Visibility = CanAcceptChoice && reviewing ? Visibility.Visible : Visibility.Collapsed;
            summary.Visibility = reviewing || pauseFeedback ? Visibility.Collapsed : Visibility.Visible;
            rhythm.Visibility = AwaitingChoice ? Visibility.Visible : Visibility.Collapsed;
            reviewBody.Visibility = reviewing && !choosingScope ? Visibility.Visible : Visibility.Collapsed;
            foreach (var button in speedButtons)
                button.IsEnabled = AwaitingChoice && (decimal)button.Tag >= offer.MinimumPlaybackSpeed;
            customSpeed.IsEnabled = AwaitingChoice;
            reviewInterval.Visibility = reviewing || IsTakeover && shownSeconds >= 0 ? Visibility.Visible : Visibility.Collapsed;
            offerActions.Visibility = AwaitingChoice && !reviewing ? Visibility.Visible : Visibility.Collapsed;
            reviewActions.Visibility = CanAcceptChoice && reviewing ? Visibility.Visible : Visibility.Collapsed;
            if (scopePanel != null)
            {
                scopePanel.Body.Visibility = choosingScope ? Visibility.Visible : Visibility.Collapsed;
                scopePanel.Actions.Visibility = scopePanel.Body.Visibility;
            }
            runActions.Visibility = IsTrial ? Visibility.Visible : Visibility.Collapsed;
            takeoverActions.Visibility = IsTakeover ? Visibility.Visible : Visibility.Collapsed;
            finishedActions.Visibility = finished && !pauseFeedback ? Visibility.Visible : Visibility.Collapsed;
            pausedActions.Visibility = pauseFeedback ? Visibility.Visible : Visibility.Collapsed;
            if (pauseFeedback)
            {
                var canPauseApplication = pauseApplication != null;
                pauseApplicationButton.Visibility = canPauseApplication ? Visibility.Visible : Visibility.Collapsed;
                pausedActions.ColumnDefinitions[2].Width = canPauseApplication ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                pausedActions.ColumnDefinitions[3].Width = new GridLength(canPauseApplication ? 8 : 0);
            }
        }

        private void RequestStop()
        {
            var button = IsTrial ? halt : takeoverStop;
            if (!button.IsEnabled || (!IsTrial && (!IsTakeover || !takeoverWorker.ApplyStop(takeoverControls)))) return;
            button.IsEnabled = false;
            if (!IsTrial) takeoverPause.IsEnabled = finishRound.IsEnabled = false;
            Status("正在停止");
            if (IsTrial) stopTrial();
            else UiSounds.Click();
        }

        private void ToggleTakeoverPause()
        {
            if (takeoverWorker == null || !takeoverPause.IsEnabled) return;
            takeoverWorker.ApplyPause(takeoverControls);
            RefreshTakeoverProgress();
        }

        private void ApplyTakeoverRoundStop()
        {
            if (takeoverWorker == null || !finishRound.IsEnabled) return;
            takeoverWorker.ApplyRoundStop(takeoverControls);
            RefreshTakeoverProgress();
        }

        private void CopyScript() { CopyText(SelectedOffer.Sequence.Source, "已复制脚本"); }

        private void CopyReviewSelection()
        {
            if (sourceText.SelectionLength == 0) CopyScript();
            else CopyText(sourceText.SelectedText, "已复制所选文本");
        }

        internal SavedJob CreateSelectedJob(int color)
        {
            var choice = SelectedOffer;
            var scope = SelectedScope;
            return new SavedJob
            {
                Color = color, Action = choice.Sequence.Source, CompiledAction = choice.Sequence,
                Interval = choice.Pattern.Interval, Count = scope.Rounds == 0 ? 100 : scope.Rounds,
                Infinite = scope.Rounds == 0, RunSeconds = scope.Seconds, ForegroundOnly = true, LostWindowSeconds = 2
            };
        }

        private void ExportScript()
        {
            if (!reviewing || !CanAcceptChoice) return;
            var picker = new SaveFileDialog
            {
                Title = "导出点击脚本", FileName = "弧光点击脚本" + ProfileStore.Suffix,
                Filter = "弧光连点配置 (*.clicker.json)|*.clicker.json", DefaultExt = ProfileStore.Suffix,
                AddExtension = true, OverwritePrompt = true
            };
            try
            {
                if (!ShowReviewDialog(() => picker.ShowDialog(this), export)) return;
                WriteExportedScript(picker.FileName);
                Status("已导出脚本");
            }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                Status("导出失败", true);
                Glass.Hint(status, error.Message);
            }
        }

        private void WriteExportedScript(string destination)
        {
            LayoutFile.Write(destination, new SavedLayout { Version = 1, Shortcut = AppSettings.DefaultShortcut,
                Portable = true, Jobs = new List<SavedJob> { CreateSelectedJob(0) } });
        }

        private void CopyText(string text, string feedback)
        {
            try
            {
                copyToClipboard(text);
                Status(feedback);
            }
            catch (ExternalException) { Status("剪贴板忙，请重试", true); }
        }

        public void SetWorkspaceFull(bool full)
        {
            if (full == workspaceFull) return;
            workspaceFull = full;
            UpdateAvailability();
            if (AwaitingChoice && !reviewing) Status(full ? "任务已满，可先试跑" : "");
        }

        internal void SetShowClickCounts(bool visible)
        {
            if (showTakeoverCounts == visible) return;
            showTakeoverCounts = visible;
            shownCycles = -1;
            if (takeoverWorker != null) RefreshTakeoverProgress();
        }

        public void ForegroundChanged(IntPtr foreground)
        {
            if (IsTakeover)
            {
                if (takeoverTarget == null || !takeoverTarget.ObservesWindow(foreground)) OverlayInput.End(this, false);
                return;
            }
            var available = offer.Handle.IsCurrent;
            var matching = available && foreground == TargetWindow;
            if (available == targetAvailable && matching == targetForeground) return;
            targetAvailable = available;
            targetForeground = matching;
            if (!matching)
            {
                if (sourceText.ContextMenu != null) sourceText.ContextMenu.IsOpen = false;
                scopePreviewStep = null;
                StopPointPreview();
                OverlayInput.End(this, false);
                if (Replaceable)
                {
                    Close();
                    return;
                }
            }
            UpdateAvailability();
            if (!AwaitingChoice) return;
            if (!available) Status("原窗口已关闭", true);
            else if (!matching) Status(OutsideTarget);
            else if (placementRestricted) Status(CoveredNote, true);
            else if (status.Text == OutsideTarget) Status(choosingScope ? "" : CustomScopeNote());
        }

        private void UpdateAvailability()
        {
            pauseWindow.IsEnabled = targetAvailable;
            add.IsEnabled = !workspaceFull && targetAvailable;
            reviewAdd.IsEnabled = !workspaceFull;
            reviewAdd.Content = targetAvailable ? "添加" : "存为草稿";
            AutomationProperties.SetName(reviewAdd, targetAvailable ? "添加脚本到工作台" : "保存为未绑定草稿");
            var pointPreviewReady = targetForeground && !placementRestricted;
            var ready = pointPreviewReady && !pointsNeedCheck;
            take.IsEnabled = !workspaceFull && ready;
            reviewTake.IsEnabled = take.IsEnabled;
            trial.IsEnabled = ready;
            pointButton.IsEnabled = pointPreviewReady;
        }

        public void Status(string value, bool warning = false)
        {
            status.Text = value;
            status.Foreground = warning ? Glass.Gold : Glass.Muted;
            Glass.Hint(status, value);
            statusLine.MinHeight = String.IsNullOrEmpty(value) ? 8 : 25;
        }

        public void ShowRunning(RepeatWorker worker, Action stopTrialOutput = null, bool oneStep = false)
        {
            cardTimer.Stop();
            StopPointPreview();
            stopTrial = stopTrialOutput;
            var trial = stopTrial != null;
            IsTrial = trial;
            reviewing = trial;
            if (!trial)
            {
                OverlayInput.End(this, false);
                Height = CompactHeight;
            }
            title.Text = trial ? (oneStep ? "正在试跑所选步骤" : "正在试跑一轮") : "已接手重复点击";
            halt.IsEnabled = true;
            if (trial) Status("");
            else
            {
                takeoverWorker = worker;
                takeoverSession = worker.ReadControls().Session;
                takeoverStop.IsEnabled = true;
                shownCycles = -1;
                shownLimit = -1;
                shownRunStatus = null;
                RefreshTakeoverProgress();
                cardTimer.Interval = TimeSpan.FromMilliseconds(250);
                cardTimer.Start();
            }
            RefreshActions();
            if (trial && OverlayInput.Editing(card))
            {
                formerReviewButton = keyboardButton;
                SelectKeyboard(halt);
            }
        }

        private void RefreshTakeoverProgress()
        {
            var state = takeoverWorker.State;
            var displayCount = showTakeoverCounts ? state.Count : 0;
            long limit;
            int remaining;
            takeoverWorker.ReadRunLimits(out limit, out remaining);
            if (displayCount != shownCycles || limit != shownLimit)
            {
                shownCycles = displayCount;
                shownLimit = limit;
                cadence.Text = showTakeoverCounts
                    ? "已完成 " + displayCount + (limit == 0 ? "" : " / " + limit) + " 轮"
                    : limit == 0 ? "连点中" : "上限 " + limit + " 轮";
                Glass.Hint(cadence, cadence.Text);
            }
            if (remaining != shownSeconds)
            {
                shownSeconds = remaining;
                reviewInterval.Text = remaining < 0 ? "" :
                    "剩余 " + (remaining == 0 ? "0 秒" : new RepeatScope(0, remaining).Caption);
                reviewInterval.Visibility = remaining < 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            var controls = takeoverWorker.ReadControls();
            takeoverControls = controls.Session == takeoverSession ? controls : default(RunControls);
            takeoverStop.IsEnabled = takeoverPause.IsEnabled = takeoverControls.Available;
            takeoverPause.Content = takeoverControls.AutomaticallyPaused ? "保持暂停" : takeoverControls.ManuallyPaused ? "继续" : "暂停";
            var finishing = takeoverControls.RoundStop == RoundStopAction.Cancel;
            var roundLabel = finishing ? "撤销停止" : "本轮后停";
            if (!Equals(finishRound.Content, roundLabel))
            {
                finishRound.Content = roundLabel;
                AutomationProperties.SetName(finishRound, finishing ? "撤销本轮后停" : roundLabel);
            }
            finishRound.IsEnabled = takeoverControls.RoundStop != RoundStopAction.None;
            var detail = state.Phase == RunPhase.Paused || state.Phase == RunPhase.Waiting ?
                state.Detail ?? (state.Phase == RunPhase.Paused ? "已暂停" : "等待输出") : "";
            if (!takeoverControls.Available) detail = "正在停止";
            else if (finishing) detail = detail.Length == 0 ? "将在本轮结束后停止" : detail + " · 本轮后停";
            if (shownRunStatus == detail) return;
            shownRunStatus = detail;
            Status(detail);
        }

        internal void SetTakeoverTarget(TargetBinding target)
        {
            if (!IsTakeover || target == null) return;
            if (takeoverTarget != target) OverlayInput.End(this, false);
            takeoverTarget = target;
            var name = target.Name;
            if (targetLabel.Text == name) return;
            targetLabel.Text = name;
            Glass.Hint(targetLabel, name);
        }

        public void ShowTrialFinished(RunDiagnostics outcome)
        {
            IsTrial = false;
            stopTrial = null;
            reviewing = true;
            title.Text = "点击脚本";
            Status(outcome.Phase == RunPhase.Complete ? "已试跑 " + outcome.Steps + " 步" : outcome.Detail ?? "试跑已结束");
            RefreshActions();
            if (OverlayInput.Editing(card)) SelectKeyboard(formerReviewButton ?? reviewButtons[0]);
            formerReviewButton = null;
        }

        public void ShowFinished(RunDiagnostics outcome)
        {
            cardTimer.Stop();
            OverlayInput.End(this, false);
            takeoverWorker = null;
            takeoverTarget = null;
            finished = true;
            reviewing = false;
            var returned = outcome.End == RunEnd.PointerHandback;
            title.Text = returned ? RunDiagnostics.EndText(outcome.End) : "已结束自动点击";
            cadence.Text = "已完成 " + outcome.Cycles + " 轮";
            Glass.Hint(cadence, cadence.Text);
            Status(returned ? "" : outcome.Detail);
            RefreshActions();
            cardTimer.Interval = TimeSpan.FromSeconds(6);
            cardTimer.Start();
        }

        internal void ShowWindowPaused(Action undo, Func<string> muteApplication)
        {
            ShowPauseFeedback("已暂停此窗建议", () => { undo(); return null; }, muteApplication);
        }

        internal void ShowApplicationPaused(Func<string> undo)
        {
            ShowPauseFeedback("已暂停此应用建议", undo, null);
        }

        private void ShowPauseFeedback(string caption, Func<string> undo, Func<string> muteApplication)
        {
            cardTimer.Stop();
            undoWindowPause = undo;
            pauseApplication = muteApplication;
            finished = true;
            reviewing = false;
            Height = PausedHeight;
            title.Text = caption;
            Status("");
            RefreshActions();
            cardTimer.Interval = TimeSpan.FromSeconds(6);
            cardTimer.Start();
        }

        private void PauseApplication()
        {
            if (pauseApplication == null) return;
            var error = pauseApplication();
            if (error != null) Status(error, true);
        }

        private void UndoWindowPause()
        {
            var undo = undoWindowPause;
            if (undo == null) return;
            var error = undo();
            if (error != null)
            {
                Status(error, true);
                return;
            }
            undoWindowPause = null;
            pauseApplication = null;
            if (!offer.Handle.IsCurrent || !Windows.IsForeground(TargetWindow))
            {
                Close();
                return;
            }
            cardTimer.Stop();
            cardTimer.Interval = TimeSpan.FromSeconds(14);
            finished = false;
            Height = CompactHeight;
            title.Text = offerTitle;
            RefreshActions();
            cardTimer.Start();
        }

        private sealed class RhythmPreview : FrameworkElement
        {
            private RepeatClickPattern pattern;

            public RhythmPreview(RepeatClickPattern pattern) { this.pattern = pattern; }

            public void Update(RepeatClickPattern value)
            {
                pattern = value;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawing)
            {
                const double height = 5;
                var y = (ActualHeight - height) / 2;
                drawing.DrawRoundedRectangle(Glass.MutedLine, null, new Rect(0, y, ActualWidth, height), 2.5, 2.5);
                var scale = ActualWidth / pattern.Interval;
                var last = pattern[pattern.Count - 1];
                var start = (last.Gap * scale - PressWidth(last, scale)) / 2;
                for (var index = 0; index < pattern.Count; index++)
                {
                    var step = pattern[index];
                    var width = PressWidth(step, scale);
                    var corner = Math.Min(height, width) / 2;
                    drawing.DrawRoundedRectangle(Glass.Primary, null, new Rect(start, y, width, height), corner, corner);
                    start += step.Gap * scale;
                }
            }

            private static double PressWidth(RepeatClickStep step, double scale)
            {
                return Math.Min(step.Gap * scale, Math.Max(2, step.Hold * scale));
            }
        }
    }
}
