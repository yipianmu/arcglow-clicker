using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class ClickTask
    {
        public readonly RepeatWorker Worker = new RepeatWorker();
        internal readonly TaskDisplayLabels Labels = new TaskDisplayLabels();
        internal IntPtr OutlinedOutput, OutlinedEditor;
        public long JournalId;
        public GlassOrb Orb;
        public TargetBinding Target, RunningTarget;
        public ScreenPoint Home;
        public ScreenPoint? EditorHome;
        public int Color;
        public int IntervalVariation, RunSeconds, LostWindowSeconds, IdleSeconds;
        public bool Infinite = true, ContinuousHold, Tracking, ForegroundOnly;
        public bool SkipGroupStart;
        public string Name, GroupName;
        public Shortcut Hotkey;
        public TaskShortcutMode HotkeyMode;
        public bool HotkeyRegistered;
        public ActionEditor.ViewState ActionDraft;
        public WindowPicker.ViewState WindowSearch;
        public string Action = "左键", Interval = "100", Delay = "0", Hold = "0", Count = "100";
        private string parsedText, labeledText, actionLabel;
        private ActionSequence parsedAction;
        public ActionSequence ParsedAction
        {
            get
            {
                if (parsedText == Action && parsedAction != null) return parsedAction;
                parsedAction = ActionSequence.Parse(Action);
                parsedText = Action;
                return parsedAction;
            }
        }
        public string ActionLabel
        {
            get
            {
                if (labeledText == Action && actionLabel != null) return actionLabel;
                actionLabel = ParsedAction.Summary();
                labeledText = Action;
                return actionLabel;
            }
        }
        public void InstallAction(ActionSequence action)
        {
            Action = parsedText = action.Source;
            parsedAction = action;
        }
        public TargetBinding OutputTarget { get { return Worker.State.HasSession ? RunningTarget : Target; } }
        public string TargetName { get { return Target == null ? "未选择窗口" : Target.Name; } }
        public string DisplayName { get { return Name ?? "任务 " + (Color + 1); } }
        public bool OutputActive
        {
            get
            {
                var target = OutputTarget;
                return Worker.State.Phase == RunPhase.Active && target != null && target.Window != IntPtr.Zero;
            }
        }

        public SavedJob Snapshot(bool starting)
        {
            decimal interval;
            int delay, hold;
            long count;
            if (!Decimal.TryParse(Interval, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out interval) ||
                interval < RepeatTiming.MinimumInterval || interval > RepeatTiming.MaximumInterval)
            {
                if (!ContinuousHold) throw new FormatException("发送间隔请输入 10–60000 ms。");
                interval = 100;
            }
            if (!Int32.TryParse(Delay, out delay) || delay < 0 || delay > RepeatTiming.MaximumDelay)
                throw new FormatException("启动延时请输入 0–" + RepeatTiming.MaximumDelay + " ms。");
            if (!Int32.TryParse(Hold, out hold) || hold < 0 || hold > RepeatTiming.MaximumHold)
            {
                if (!ContinuousHold) throw new FormatException("按住时长请输入 0–60000 ms。");
                hold = 0;
            }
            if (!Int64.TryParse(Count, out count) || count < 1 || count > RepeatTiming.MaximumCount)
            {
                if (!Infinite && !ContinuousHold) throw new FormatException("重复次数请输入 1–9999999。");
                count = 100;
            }
            if (starting && Target == null) throw new FormatException("请先选择窗口，或把准星拖到目标窗口。");
            var action = ParsedAction;
            return new SavedJob { Name = Name, GroupName = GroupName, SkipGroupStart = SkipGroupStart,
                Action = action.Source, CompiledAction = action, Interval = interval, Delay = delay, Count = count,
                Hold = hold, ContinuousHold = ContinuousHold, Infinite = Infinite, Color = Color, Left = Home.X, Top = Home.Y,
                IntervalVariation = IntervalVariation, RunSeconds = RunSeconds, ForegroundOnly = ForegroundOnly,
                LostWindowSeconds = LostWindowSeconds,
                IdleSeconds = IdleSeconds,
                Hotkey = Hotkey == null ? null : Hotkey.Text, CompiledHotkey = Hotkey, HotkeyMode = HotkeyMode,
                EditorLeft = EditorHome.HasValue ? (int?)EditorHome.Value.X : null,
                EditorTop = EditorHome.HasValue ? (int?)EditorHome.Value.Y : null,
                Target = starting || Target == null ? null : Target.Export() };
        }
    }

    internal sealed partial class Workbench : IDisposable
    {
        [Flags]
        private enum SystemInactivity { None = 0, Locked = 1, Disconnected = 2, Sleeping = 4 }
        private const int ShortcutId = 1, OverlayKeyId = 2, EmergencyKeyId = 3, GroupPauseId = 4, FirstTaskKeyId = 100;
        private const uint F9 = 0x78, Control = 2, NoRepeat = 0x4000;
        private const long OrbsOnlyIdle = 4400, ProcessPanelIdle = 11000;
        private const long RepeatSuggestionDelay = 20000;
        private const long OutlineWatchdogMs = 1100, OutlineFallbackMs = 140;
        private const uint WindowDestroyed = 0x8001, WindowHidden = 0x8003, WindowMoved = 0x800B, WindowNameChanged = 0x800C;
        private static readonly TimeSpan ActiveUiPulse = TimeSpan.FromMilliseconds(65);
        private static readonly TimeSpan IdleUiPulse = TimeSpan.FromMilliseconds(195);
        private const string Brand = "弧光";
        private static readonly string DataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassClicker");
        private readonly Application app;
        private readonly bool rememberChanges;
        private readonly HwndSource messages;
        private readonly Forms.NotifyIcon tray;
        private readonly QuickMenu trayMenu;
        private readonly Drawing.Icon icon;
        private readonly WinEvent foregroundEvent;
        private readonly WinEvent surfaceEvent, lifecycleEvent;
        private readonly IntPtr foregroundHook, surfaceHook, lifecycleHook;
        private readonly DispatcherTimer frames, locatorPreview, layoutSaveTimer, settingsSaveTimer, undoTimer, hotkeyWatch;
        private readonly DispatcherTimer displayRecovery, targetRecovery;
        private bool watchingDisplayEvents;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<ClickTask> tasks = new List<ClickTask>();
        private readonly List<RepeatWorker> retiring = new List<RepeatWorker>();
        private readonly RunJournal runJournal = new RunJournal();
        private long journalTaskSequence;
        private RepeatWorker draftTrial;
        private MousePressWatch repeatClickWatch;
        private MousePressWatch repeatHandbackWatch;
        private readonly List<RepeatWorker> repeatHandbacks = new List<RepeatWorker>();
        private RepeatSuggestionWindow repeatSuggestion;
        private readonly RepeatSuggestionCooldowns repeatCooldowns;
        private RepeatWorker repeatTrial;
        private IntPtr repeatTrialTarget;
        private long repeatSuggestionsPausedUntil;
        private ClickTask draftTask;
        private readonly List<Motion> motions = new List<Motion>();
        private readonly Dictionary<IntPtr, WindowOutline> outlines = new Dictionary<IntPtr, WindowOutline>();
        private readonly Dictionary<IntPtr, List<int>> outlineGroups = new Dictionary<IntPtr, List<int>>();
        private readonly Stack<List<int>> outlineColors = new Stack<List<int>>();
        private readonly List<IntPtr> retiredOutlines = new List<IntPtr>();
        private readonly HashSet<IntPtr> movedOutlines = new HashSet<IntPtr>();
        private readonly List<IntPtr> outlineMoves = new List<IntPtr>();
        private readonly string dataRoot, profilesRoot, layoutPath, preferencePath, settingsPath;
        private readonly ProfileStore profiles;
        private readonly SessionSaveQueue layoutSaver;
        private readonly AppSettings preferences;
        private readonly GlassOrb hub = new GlassOrb(Palette.Get(0), true);
        private readonly Dictionary<ClickTask, ProcessRow> processRows = new Dictionary<ClickTask, ProcessRow>();
        private Shortcut shortcut, emergencyKey, groupPauseKey;
        private bool emergencyRegistered, groupPauseRegistered;
        private SystemInactivity inactiveSystem;
        private bool systemMonitoring;
        private int shortCutSuspensions, overlaySuspensions;
        private int overlayModifiers = -1;
        private int suspendedOverlayModifiers = -1;
        private bool keyRegistered, keySuspended, expanded, packing, hidden, exiting, disposed, rendering;
        private ScreenPoint hubHome;
        private TaskPanel panel;
        private SettingsDialog settingsDialog;
        internal bool ProfileLibraryBusy { get; private set; }
        private GuideWindow guide;
        private DiagnosticsWindow diagnosticsWindow;
        private DiagnosticsWindow.ViewState hiddenDiagnostics;
        private Locator locator;
        private ClickTask locatorTask;
        private bool drawingLocator;
        private ScreenPoint? pendingLocatorPoint;
        private IntPtr pointedWindow, previewCandidate;
        private ClickTask tracking;
        private MousePressWatch targetPicker;
        private IntPtr lastForeground, lastOutputForeground;
        private GlassWindow status;
        private EdgeLight statusEdge;
        private GlassOrb statusAnchor;
        private ScreenPoint? statusHome;
        private ClickTask hiddenEditor;
        private ScreenPoint? hiddenEditorPosition;
        private bool hiddenActionOpen, hiddenPickerOpen;
        private GlassOrb hiddenStatusAnchor;
        private ScreenPoint? hiddenStatusPosition;
        private bool hiddenWasExpanded;
        private GlassWindow undoToast;
        private ClickTask removedTask;
        private int removedIndex;
        private long undoUntil;
        private Button statusStart;
        private Button statusAdd;
        private StackPanel statusRows;
        private Border statusCard;
        private ClickTask[] latestJoined = new ClickTask[0];
        private long lastLabels, trayRefresh, lastOutlineLayout;
        private bool trayShowsCount;
        private long lastInteraction, mergeAt;
        private TimeSpan lastFrame = TimeSpan.MinValue;
        private ClickTask mergeAfterEditor;
        private bool outlineDirty = true, outlineQueued, labelsQueued, editingPauseQueued;
        private string profileName;
        private string startupSettingsNotice, lastLayoutError;
        private ProfileDialog profileBrowser;
        private ProfileTaskWindow profileTaskWindow;
        private TaskGroupsWindow taskGroupsWindow;
        private ProfileDialog.ViewState hiddenProfiles;
        private ProfileTaskWindow.ViewState hiddenProfileTasks;
        private readonly List<Motion> movedThisFrame = new List<Motion>();
        private readonly List<Action> finishedThisFrame = new List<Action>();
        private readonly List<Color> activeColors = new List<Color>(LayoutFile.MaxJobs);

        public string ShortcutText { get { return shortcut.Text; } }
        public bool ShortcutAvailable { get { return keyRegistered; } }
        public string EmergencyKeyText { get { return emergencyKey.Text; } }
        public bool EmergencyKeyAvailable { get { return emergencyRegistered; } }
        public string GroupPauseKeyText { get { return groupPauseKey == null ? null : groupPauseKey.Text; } }
        public bool GroupPauseKeyAvailable { get { return groupPauseRegistered; } }
        public string OverlayKeyText { get { return overlayModifiers < 0 ? null : overlayModifiers == 0 ? "F9" : "Ctrl+F9"; } }
        public bool HasRunningJobs { get { return tasks.Any(task => task.Worker.State.HasSession); } }
        public bool LocatorVisible { get { return locator != null; } }
        public bool PauseOthersWhileEditing { get { return preferences.PauseOthersWhileEditing; } }
        public bool PauseOnSystemInactivity { get { return preferences.PauseOnSystemInactivity; } }
        public bool ShowClickCounts { get { return preferences.ShowClickCounts; } }
        public bool IntervalAsRate { get { return preferences.IntervalAsRate; } }
        public bool RememberPanelPosition { get { return preferences.RememberPanelPosition; } }
        public bool RestoreLayoutOnStart { get { return preferences.RestoreLayoutOnStart; } }
        public bool AlwaysOnTop { get { return preferences.AlwaysOnTop; } }
        public bool InterfaceSounds { get { return preferences.InterfaceSounds; } }
        public bool RepeatClickSuggestions { get { return repeatClickWatch != null && repeatClickWatch.Available; } }
        public int InterfaceSoundVolume { get { return preferences.InterfaceSoundVolume ?? AppSettings.DefaultInterfaceVolume; } }
        public string CurrentProfileName { get { return profileName; } }
        public int OutlineStrength { get { return preferences.OutlineStrength; } }
        private bool Running { get { return tasks.Any(CountsAsGroupOutput); } }
        private bool Collected { get { return tasks.Count > 1 && !expanded; } }

        private static bool CountsAsGroupOutput(ClickTask task)
        {
            var state = task.Worker.State;
            return state.Running || state.PausedForEditing || state.PausedForSystem;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            LaunchOptions options;
            try
            {
                options = LaunchOptions.Parse(args);
                if (options.Help)
                {
                    MessageBox.Show(LaunchOptions.HelpText, "弧光连点器");
                    return 0;
                }
                if (options.Validation != null) return options.Validate();
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                MessageBox.Show(error.Message + Environment.NewLine + LaunchOptions.HelpText, "弧光启动参数",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return 2;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (options.Preset != null && options.Directory == null)
            {
                using (var workbench = new Workbench(app, options.Preset)) return app.Run();
            }
            using (var instance = new WorkspaceInstance(options.Directory ?? DataRoot))
            {
                if (!instance.IsOwner) return 0;
                using (var workbench = new Workbench(app, options.Preset, options.Directory))
                {
                    var activate = ThreadPool.RegisterWaitForSingleObject(instance.Activate, (state, timedOut) =>
                        app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(workbench.ShowFromTray)), null, -1, false);
                    try { return app.Run(); }
                    finally { activate.Unregister(null); }
                }
            }
        }

        private Workbench(Application app, string preset)
            : this(app, preset, null)
        {
        }

        private Workbench(Application app, string preset, string directory)
        {
            this.app = app;
            repeatCooldowns = new RepeatSuggestionCooldowns(() => clock.ElapsedMilliseconds);
            rememberChanges = preset == null || directory != null;
            dataRoot = directory ?? (preset == null ? DataRoot : Path.GetDirectoryName(Path.GetFullPath(preset)));
            profilesRoot = Path.Combine(dataRoot, "配置");
            profiles = new ProfileStore(profilesRoot);
            layoutPath = Path.Combine(dataRoot, "当前配置.clicker.json");
            layoutSaver = new SessionSaveQueue(layoutPath, (generation, error) =>
            {
                if (app.Dispatcher.HasShutdownStarted) return;
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (!disposed && !exiting && layoutSaver.IsLatest(generation)) ReportLayoutSave(error);
                }));
            });
            preferencePath = Path.Combine(dataRoot, "快捷键.txt");
            settingsPath = Path.Combine(dataRoot, "设置.json");
            preferences = ReadSettings();
            if (preferences.PausedRepeatApplications != null)
                pausedRepeatApplications.UnionWith(preferences.PausedRepeatApplications.Where(CanPauseRepeatApplication));
            preferences.InterfaceSoundVolume = InterfaceSoundVolume;
            UiSounds.Configure(InterfaceSounds, InterfaceSoundVolume);
            emergencyKey = Shortcut.Parse(preferences.EmergencyKey);
            if (!String.IsNullOrWhiteSpace(preferences.GroupPauseHotkey)) groupPauseKey = Shortcut.Parse(preferences.GroupPauseHotkey);
            lastForeground = Windows.ForegroundTarget();
            var area = Glass.Screen(Windows.Cursor()).WorkingArea;
            hubHome = new ScreenPoint(area.Right - 160, area.Top + (int)(area.Height * .62));
            var parameters = new HwndSourceParameters("GlassClicker messages") { ParentWindow = new IntPtr(-3) };
            messages = new HwndSource(parameters);
            messages.AddHook(MessageReceived);
            hotkeyWatch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
            hotkeyWatch.Tick += (sender, args) => RetryHotkeys();
            shortcut = ReadShortcut();
            if (rememberChanges)
            {
                ResumeShortcut();
                emergencyRegistered = RegisterEmergencyKey(emergencyKey);
            }

            foregroundEvent = (hook, kind, window, objectId, childId, thread, time) =>
            {
                if (repeatClickWatch != null) repeatClickWatch.ObserveForegroundChange(window, time);
                ObserveForeground();
            };
            foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, foregroundEvent, 0, 0, 2);
            lastOutputForeground = Windows.Root(Windows.CurrentForeground());
            surfaceEvent = (hook, kind, window, objectId, childId, thread, time) =>
            {
                if (objectId != 0 || childId != 0) return;
                if (kind == WindowNameChanged)
                {
                    TargetWindowChanged(window, title: true);
                    UpdateRecentWindow(window, renamed: true);
                    return;
                }
                if (repeatClickWatch != null) repeatClickWatch.ObserveWindowMoved(window, time);
                QueueOutlineMovement(window);
                if (repeatSuggestion != null) repeatSuggestion.QueuePointRefresh(window);
            };
            surfaceHook = SetWinEventHook(WindowMoved, WindowNameChanged, IntPtr.Zero, surfaceEvent, 0, 0, 2);
            lifecycleEvent = (hook, kind, window, objectId, childId, thread, time) =>
            {
                if (objectId != 0 || childId != 0) return;
                if (repeatClickWatch != null && (kind == WindowDestroyed || kind == WindowHidden))
                    repeatClickWatch.ObserveWindowUnavailable(window, time);
                if (kind != WindowDestroyed)
                {
                    TargetWindowChanged(window, visibility: true);
                    QueueOutlineMovement(window);
                    if (repeatSuggestion != null) repeatSuggestion.QueuePointRefresh(window);
                    return;
                }
                if (!Windows.RetireWindow(window, thread, time)) return;
                TargetWindowChanged(window, retired: true);
                QueueOutlineLayout();
                UpdateGroupStarts();
                RetirePausedRepeatWindow(window);
                UpdateRecentWindow(window);
                if (repeatSuggestion != null && repeatSuggestion.TargetWindow == window)
                    ObserveSuggestionForeground(IntPtr.Zero, RunEnd.TargetLost);
                else if (repeatSuggestion != null) repeatSuggestion.QueuePointRefresh(window);
                foreach (var task in tasks) task.Worker.NotifyTargetRetired(window);
                if (draftTrial != null) draftTrial.NotifyTargetRetired(window);
                if (repeatTrial != null) repeatTrial.NotifyTargetRetired(window);
            };
            lifecycleHook = SetWinEventHook(WindowDestroyed, WindowHidden, IntPtr.Zero, lifecycleEvent, 0, 0, 2);

            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("clicker.ico"))
            using (var resource = new Drawing.Icon(stream)) icon = (Drawing.Icon)resource.Clone();
            tray = new Forms.NotifyIcon { Icon = icon, Text = Brand + " · 连点器", Visible = true };
            trayMenu = CreateTrayMenu();
            tray.MouseUp += (sender, args) =>
            {
                if (args.Button == Forms.MouseButtons.Right)
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowTrayMenu));
                else if (args.Button == Forms.MouseButtons.Left)
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowFromTray));
            };

            hub.Grabbed = () => { Touch(); CancelMotion(hub); };
            hub.LocationChanged += (sender, args) =>
            {
                if (undoToast != null && tasks.Count == 0 && hub.IsVisible) MoveUndo(hub.Position);
            };
            hub.Dragged = () =>
            {
                RememberHubPosition(); RepositionPanels(hub);
                Touch(); ScheduleLayoutSave();
            };
            hub.Tapped = () => { if (tasks.Count == 0) AddTask(); else RevealTasks(); };
            hub.OutputTapped = hub.Tapped;
            hub.ProcessTapped = index => { if (index >= 0 && index < tasks.Count) ShowEditor(tasks[index]); };
            hub.ProcessMenu = index => OrbMenu(tasks[index]);
            hub.ContextMenu = OrbMenu(null);

            frames = new DispatcherTimer(DispatcherPriority.Background) { Interval = IdleUiPulse };
            frames.Tick += (sender, args) => Tick();
            targetRecovery = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(950) };
            targetRecovery.Tick += (sender, args) => RecoverIdleTargets();
            displayRecovery = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            displayRecovery.Tick += (sender, args) =>
            {
                if (PointerDrag.InProgress || packing || motions.Count != 0) return;
                displayRecovery.Stop();
                RecoverDisplayPlacement();
            };
            locatorPreview = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(32) };
            locatorPreview.Tick += (sender, args) => RefreshLocatorPreview();
            layoutSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
            layoutSaveTimer.Tick += (sender, args) =>
            {
                if (!PointerDrag.InProgress) EnqueueLayoutSave();
            };
            settingsSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            settingsSaveTimer.Tick += (sender, args) =>
            {
                if (PointerDrag.InProgress) return;
                var error = SaveSettings();
                if (error != null) ConfigurationNotice(settingsDialog, error);
            };
            undoTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(7500) };
            undoTimer.Tick += (sender, args) =>
            {
                undoTimer.Stop();
                if (undoToast != null && !undoToast.IsMouseOver) ForgetRemoval();
            };
            var first = MakeTask(null, 0);
            var initialLayout = StartupLayout(preset);
            var fresh = initialLayout == null || !LayoutFile.ExistsWithBackup(initialLayout);
            var pointer = Windows.Cursor();
            if (fresh)
            {
                first.Home = FirstHome(first.Orb, pointer);
            }
            ShowWindow(first.Orb, first.Home);
            if (fresh) first.Orb.Move(FirstHome(first.Orb, pointer), false);
            first.Home = first.Orb.Position;
            if (fresh) hubHome = first.Home;
            if (initialLayout != null)
            {
                try
                {
                    var recovered = false;
                    var layout = preset == null ? LayoutFile.ReadSession(initialLayout, out recovered) : LayoutFile.Read(initialLayout);
                    LoadLayout(layout, preset == null);
                    if (recovered) Report("当前布局无法读取，已打开上一份布局。", true);
                }
                catch (Exception error)
                {
                    if (!IsConfigError(error)) throw;
                    ResumeShortcut();
                    Report("打开配置失败。" + error.Message, true);
                }
            }
            if (startupSettingsNotice != null) Report(startupSettingsNotice, true);
            if (PauseOnSystemInactivity)
            {
                var systemError = UpdateSystemMonitoring(true);
                if (systemError != null) Report(systemError, true);
            }
            app.SessionEnding += SessionEnding;
            SystemParameters.StaticPropertyChanged += DesktopPropertyChanged;
            try
            {
                SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
                watchingDisplayEvents = true;
            }
            catch (InvalidOperationException) { }
            catch (ExternalException) { }
            ArmHotkeyWatch();
            RefreshLabels();
            SetRendering(true);
            if (preferences.RepeatClickSuggestions && !RestoreRepeatPause()) ObserveRepeatedClicks(true);
            if (rememberChanges) app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ShowFirstGuide));
        }

        private string StartupLayout(string preset)
        {
            return preset ?? (RestoreLayoutOnStart && LayoutFile.ExistsWithBackup(layoutPath) ? layoutPath : null);
        }

        private QuickMenu CreateTrayMenu()
        {
            var menu = new QuickMenu { MinWidth = 176 };
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 7, 9, 7) };
            heading.Children.Add(new Image { Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(21, 21)), Width = 21, Height = 21,
                Margin = new Thickness(0, 0, 7, 0) });
            heading.Children.Add(Glass.Text(Brand, 15, Glass.Ink, true));
            menu.Tag = heading;
            menu.Opened += (sender, args) => Touch();
            var visibility = menu.Add("隐藏悬浮界面", "M1 7 Q7 1 13 7 Q7 13 1 7 Z M5 7 A2 2 0 1 1 9 7 A2 2 0 1 1 5 7", ToggleVisibility);
            var panelItem = menu.Add("打开连点面板", "M2 2 H12 V12 H2 Z M2 5 H12 M5 8 H9", ToggleOverlay);
            var groupsItem = menu.Add("任务分组", TaskGroupsWindow.Glyph, () => ShowTaskGroups(null));
            var output = menu.Add("开始全部", "M4 2 L12 7 L4 12 Z", ToggleAll);
            var boundOnly = menu.Add("启动已绑定的任务", "M4 2 L12 7 L4 12 Z", StartBoundTasks);
            var pauseAll = menu.Add("暂停全部", "M5 2 V12 M9 2 V12", () => PauseGroup(true));
            var resumeAll = menu.Add("继续全部", "M4 2 L12 7 L4 12 Z", () => PauseGroup(false));
            var stopAll = menu.Add("停止全部", "M3 3 H11 V11 H3 Z", () => StopAll());
            var takeover = menu.Add("返回接手卡片", TakeoverGlyph, () => ShowTakeoverStatus(null));
            var repeated = menu.Add("重复点击建议", "M3 4 H11 V7 M11 7 L9 5 M11 7 L13 5 M11 10 H3 V7", () =>
            {
                var error = ChangeRepeatClickSuggestions(!RepeatSuggestionsEnabled);
                if (error != null) Report(error, true);
            });
            repeated.IsCheckable = true;
            var recentSuggestion = menu.Add("最近点击建议", "M3 2 H11 V12 H3 Z M5 5 H9 M5 8 H9", ReviewRecentRepeat);
            var repeatPause = menu.Add("暂停建议 10 分钟", "M5 2 V12 M9 2 V12", ToggleRepeatSuggestionPause);
            menu.Add("建议设置", "M1 7 H4 L6 3 L8 10 L10 5 H13", () => ShowRepeatSuggestionControls(null));
            menu.Add("设置", Glass.GearGlyph, ShowSettings);
            menu.Add("运行诊断", "M2 2 H12 V12 H2 Z M4 8 L6 6 L8 9 L10 4", () => ShowDiagnostics(null));
            menu.Separate();
            menu.Add("退出弧光", "M7 1 V7 M4 3 A5 5 0 1 0 10 3", Quit);
            menu.Opened += (sender, args) =>
            {
                visibility.Header = hidden ? "显示悬浮界面" : "隐藏悬浮界面";
                panelItem.Header = panel != null || status != null ? "收纳连点面板" : "打开连点面板";
                output.Header = Running ? "停止全部" : "开始全部";
                boundOnly.Visibility = tasks.Any(task => !task.SkipGroupStart && !task.Worker.State.HasSession &&
                    task.Target != null && task.Target.Window != IntPtr.Zero) ? Visibility.Visible : Visibility.Collapsed;
                pauseAll.Visibility = ResumeOrPauseAvailable(false) ? Visibility.Visible : Visibility.Collapsed;
                resumeAll.Visibility = ResumeOrPauseAvailable(true) ? Visibility.Visible : Visibility.Collapsed;
                stopAll.Visibility = (HasRunningJobs || PendingGroupStarts != 0) && !Running ? Visibility.Visible : Visibility.Collapsed;
                takeover.Visibility = HiddenTakeover(null) != null ? Visibility.Visible : Visibility.Collapsed;
                groupsItem.Header = PendingGroupStarts == 0 ? "任务分组" : "任务分组 · " + PendingGroupStarts + " 项预约";
                repeated.IsChecked = RepeatSuggestionsEnabled;
                repeated.Header = RepeatSuggestionsEnabled ? "关闭重复点击建议" : "开启重复点击建议";
                var hasRepeat = HasRecentRepeat();
                recentSuggestion.Visibility = hasRepeat ? Visibility.Visible : Visibility.Collapsed;
                recentSuggestion.Header = hasRepeat && TrayOnlyRepeatSuggestions && recentRepeats.Count != 0 ?
                    "最近点击建议 · " + recentRepeats.Count : "最近点击建议";
                repeatPause.Visibility = RepeatSuggestionsEnabled ? Visibility.Visible : Visibility.Collapsed;
                repeatPause.Header = RepeatSuggestionsPaused ? "恢复重复点击建议" : "暂停建议 10 分钟";
            };
            return menu;
        }

        private void ShowTrayMenu()
        {
            if (exiting || disposed) return;
            trayMenu.IsOpen = false;
            trayMenu.IsOpen = true;
        }

        private Shortcut ReadShortcut()
        {
            try { if (File.Exists(preferencePath)) return Shortcut.Parse(LayoutFile.ReadBounded(preferencePath, 1024).Trim()); }
            catch (Exception error) { if (!IsConfigError(error)) throw; }
            return Shortcut.Parse(AppSettings.DefaultShortcut);
        }

        private IntPtr MessageReceived(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x0312 || exiting || disposed) return IntPtr.Zero;
            if (wParam.ToInt32() == EmergencyKeyId && emergencyRegistered && emergencyKey.MatchesMessage(lParam))
            {
                handled = true;
                StopAll(RunEnd.Emergency);
                Report("已紧急停止全部输出");
                return IntPtr.Zero;
            }
            if (wParam.ToInt32() == OverlayKeyId)
            {
                if (overlayModifiers >= 0 && Shortcut.MatchesMessage(lParam, (int)F9, (uint)overlayModifiers))
                {
                    handled = true;
                    ToggleVisibility();
                }
                return IntPtr.Zero;
            }
            if (keySuspended) return IntPtr.Zero;
            switch (wParam.ToInt32())
            {
                case ShortcutId:
                    if (keyRegistered && shortcut.MatchesMessage(lParam)) { handled = true; ToggleAll(); }
                    break;
                case GroupPauseId:
                    if (groupPauseRegistered && groupPauseKey.MatchesMessage(lParam))
                    {
                        handled = true;
                        PauseGroup(ResumeOrPauseAvailable(false));
                    }
                    break;
                default:
                    var id = wParam.ToInt32() - FirstTaskKeyId;
                    if (id < 0 || id >= LayoutFile.MaxJobs) break;
                    var task = tasks.Find(item => item.Color == id);
                    if (task != null && task.HotkeyRegistered && task.Hotkey.MatchesMessage(lParam))
                    {
                        handled = true;
                        HandleTaskShortcut(task);
                    }
                    break;
            }
            return IntPtr.Zero;
        }

        public void SuspendShortcut(bool suspendVisibility = true)
        {
            if (suspendVisibility && overlaySuspensions++ == 0)
            {
                suspendedOverlayModifiers = overlayModifiers;
                ReleaseOverlayKey();
            }
            if (shortCutSuspensions++ != 0) return;
            keySuspended = true;
            ReleaseStartKey();
            ReleaseExtraShortcuts();
            ArmHotkeyWatch();
        }

        private void ReleaseShortcut()
        {
            ReleaseStartKey();
            ReleaseOverlayKey();
        }

        private void ReleaseStartKey()
        {
            if (keyRegistered) UnregisterHotKey(messages.Handle, ShortcutId);
            keyRegistered = false;
        }

        private void ReleaseOverlayKey()
        {
            if (overlayModifiers >= 0) UnregisterHotKey(messages.Handle, OverlayKeyId);
            overlayModifiers = -1;
        }

        public void ResumeShortcut(bool suspendVisibility = true)
        {
            if (suspendVisibility && overlaySuspensions > 0) overlaySuspensions--;
            if (shortCutSuspensions > 0) shortCutSuspensions--;
            if (exiting || disposed) return;
            if (shortCutSuspensions == 0)
            {
                keySuspended = false;
                if (!keyRegistered) keyRegistered = RegisterShortcut(shortcut);
                RegisterExtraShortcuts();
            }
            if (overlaySuspensions == 0)
            {
                suspendedOverlayModifiers = -1;
                RegisterOverlayKey();
            }
            ArmHotkeyWatch();
        }

        private void ReleaseExtraShortcuts()
        {
            if (groupPauseRegistered) UnregisterHotKey(messages.Handle, GroupPauseId);
            groupPauseRegistered = false;
            foreach (var task in tasks) ReleaseTaskShortcut(task);
        }

        private void ReleaseTaskShortcut(ClickTask task)
        {
            if (task.Worker.WatchingTrigger) task.Worker.Stop(RunEnd.ShortcutChanged);
            if (task.HotkeyRegistered) UnregisterHotKey(messages.Handle, FirstTaskKeyId + task.Color);
            task.HotkeyRegistered = false;
        }

        private void HandleTaskShortcut(ClickTask task)
        {
            switch (task.HotkeyMode)
            {
                case TaskShortcutMode.Once:
                    if (!task.Worker.State.HasSession) StartJobs(new[] { task }, true, source: RunSource.ShortcutOnce);
                    break;
                case TaskShortcutMode.WhileHeld:
                    if (!task.Worker.State.HasSession && task.Hotkey.PhysicallyHeld())
                        StartJobs(new[] { task }, false, task.Hotkey, source: RunSource.ShortcutHeld);
                    break;
                default: ToggleTask(task, RunSource.Shortcut); break;
            }
        }

        public void ChangeTaskShortcutMode(ClickTask task, TaskShortcutMode mode)
        {
            if (!tasks.Contains(task) || task.HotkeyMode == mode) return;
            if (task.Worker.WatchingTrigger) task.Worker.Stop(RunEnd.ShortcutChanged);
            task.HotkeyMode = mode;
            ScheduleLayoutSave();
        }

        private bool RegisterAdditional(int id, Shortcut key)
        {
            return RegisterHotKey(messages.Handle, id, key.Modifiers | NoRepeat, (uint)key.Key);
        }

        private void RegisterExtraShortcuts()
        {
            if (groupPauseKey != null && !groupPauseRegistered)
                groupPauseRegistered = RegisterAdditional(GroupPauseId, groupPauseKey);
            foreach (var task in tasks)
                if (task.Hotkey != null && !task.HotkeyRegistered)
                    task.HotkeyRegistered = RegisterAdditional(FirstTaskKeyId + task.Color, task.Hotkey);
        }

        private bool IsAssigned(Shortcut key, ClickTask except = null, bool includeGroup = true)
        {
            return includeGroup && key.SameKeys(groupPauseKey) || tasks.Any(task => task != except && key.SameKeys(task.Hotkey));
        }

        private bool IsOverlayKey(Shortcut key)
        {
            var modifiers = overlaySuspensions == 0 ? overlayModifiers : suspendedOverlayModifiers;
            return key.Key == F9 && modifiers >= 0 && key.Modifiers == (uint)modifiers;
        }

        public string ChangeAdditionalShortcut(ClickTask task, string text)
        {
            if (task != null && !tasks.Contains(task)) return "这枚连点已移除";
            var key = String.IsNullOrEmpty(text) ? null : Shortcut.Parse(text);
            if (key != null && (key.SameKeys(shortcut) || key.SameKeys(emergencyKey) || IsOverlayKey(key) ||
                IsAssigned(key, task, task != null))) return key.Text + " 已用于弧光的其他操作";
            var old = task == null ? groupPauseKey : task.Hotkey;
            var id = task == null ? GroupPauseId : FirstTaskKeyId + task.Color;
            var registered = task == null ? groupPauseRegistered : task.HotkeyRegistered;
            if (registered && key != null && key.SameKeys(old)) return null;
            if (task != null && task.Worker.WatchingTrigger) task.Worker.Stop(RunEnd.ShortcutChanged);
            if (registered) UnregisterHotKey(messages.Handle, id);
            var accepted = key != null && RegisterAdditional(id, key);
            if (key != null && !accepted)
            {
                var restored = registered && RegisterAdditional(id, old);
                if (task == null) groupPauseRegistered = restored;
                else task.HotkeyRegistered = restored;
                ArmHotkeyWatch();
                return key.Text + " 正被占用";
            }
            if (task == null)
            {
                groupPauseKey = key;
                groupPauseRegistered = accepted;
                preferences.GroupPauseHotkey = GroupPauseKeyText;
                ArmHotkeyWatch();
                return SaveSettings();
            }
            task.Hotkey = key;
            task.HotkeyRegistered = accepted;
            ArmHotkeyWatch();
            ScheduleLayoutSave();
            return null;
        }

        private void ArmHotkeyWatch()
        {
            var needsRetry = !exiting && !disposed && (rememberChanges && (!emergencyRegistered ||
                overlaySuspensions == 0 && overlayModifiers < 0) ||
                !keySuspended && (!keyRegistered ||
                    groupPauseKey != null && !groupPauseRegistered ||
                    tasks.Any(task => task.Hotkey != null && !task.HotkeyRegistered)));
            if (needsRetry) hotkeyWatch.Start();
            else hotkeyWatch.Stop();
        }

        private void RetryHotkeys()
        {
            if (rememberChanges && !emergencyRegistered) emergencyRegistered = RegisterEmergencyKey(emergencyKey);
            if (!keySuspended)
            {
                if (!keyRegistered)
                {
                    keyRegistered = RegisterShortcut(shortcut);
                    if (keyRegistered && panel != null) panel.ShortcutRestored();
                }
                RegisterExtraShortcuts();
            }
            RegisterOverlayKey();
            ArmHotkeyWatch();
        }

        private bool RegisterShortcut(Shortcut candidate)
        {
            return RegisterHotKey(messages.Handle, ShortcutId, candidate.Modifiers | NoRepeat, (uint)candidate.Key);
        }

        private bool RegisterEmergencyKey(Shortcut candidate)
        {
            return RegisterHotKey(messages.Handle, EmergencyKeyId, candidate.Modifiers | NoRepeat, (uint)candidate.Key);
        }

        public string ChangeEmergencyKey(string value)
        {
            var candidate = Shortcut.Parse(value);
            if (candidate.SameKeys(shortcut) || IsOverlayKey(candidate) || IsAssigned(candidate))
                return candidate.Text + " 已用于弧光的其他操作";
            if (candidate.Text == emergencyKey.Text && emergencyRegistered) return null;
            var wasRegistered = emergencyRegistered;
            if (wasRegistered) UnregisterHotKey(messages.Handle, EmergencyKeyId);
            emergencyRegistered = RegisterEmergencyKey(candidate);
            if (!emergencyRegistered)
            {
                emergencyRegistered = wasRegistered && RegisterEmergencyKey(emergencyKey);
                ArmHotkeyWatch();
                return candidate.Text + " 正被占用";
            }
            emergencyKey = candidate;
            preferences.EmergencyKey = candidate.Text;
            ArmHotkeyWatch();
            return SaveSettings();
        }

        private void RegisterOverlayKey()
        {
            if (!rememberChanges || overlayModifiers >= 0 || overlaySuspensions != 0) return;
            if (RegisterHotKey(messages.Handle, OverlayKeyId, NoRepeat, F9)) overlayModifiers = 0;
            else if (RegisterHotKey(messages.Handle, OverlayKeyId, Control | NoRepeat, F9)) overlayModifiers = (int)Control;
        }

        public void ToggleOverlay()
        {
            var fullscreen = ForegroundFullscreen();
            if (fullscreen != IntPtr.Zero && Windows.IsMinecraft(fullscreen) && Windows.CursorCaptured())
            {
                WindowSender.PauseMinecraft(fullscreen);
                if (panel != null || status != null) return;
            }
            if (panel != null) { DismissEditor(); return; }
            if (status != null) { CloseStatus(); Touch(); return; }
            if (hidden) ShowOrbs();
            if (packing) FinishPacking();
            if (tasks.Count == 0) { AddTask(); return; }
            if (tasks.Count == 1) ShowEditor(tasks[0]);
            else RevealTasks();
        }

        public void ToggleVisibility()
        {
            UiSounds.Click();
            if (!hidden)
            {
                hiddenEditor = panel == null ? null : panel.Task;
                hiddenEditorPosition = panel == null ? (ScreenPoint?)null : panel.Position;
                hiddenActionOpen = panel != null && panel.ActionEditing;
                hiddenPickerOpen = panel != null && panel.WindowPicking;
                hiddenStatusAnchor = statusAnchor;
                hiddenStatusPosition = status == null ? (ScreenPoint?)null : status.Position;
                hiddenWasExpanded = expanded;
                hiddenDiagnostics = diagnosticsWindow == null ? null : diagnosticsWindow.CaptureView();
                hiddenProfiles = profileBrowser == null ? null : profileBrowser.CaptureView();
                hiddenProfileTasks = profileTaskWindow == null ? null : profileTaskWindow.CaptureView();
                HideOrbs();
                return;
            }
            var editor = hiddenEditor;
            var editorPosition = hiddenEditorPosition;
            var showAction = hiddenActionOpen;
            var showPicker = hiddenPickerOpen;
            var anchor = hiddenStatusAnchor;
            var position = hiddenStatusPosition;
            var history = hiddenDiagnostics;
            var profilesView = hiddenProfiles;
            var tasksView = hiddenProfileTasks;
            hiddenDiagnostics = null;
            hiddenProfiles = null;
            hiddenProfileTasks = null;
            expanded = hiddenWasExpanded && tasks.Count > 1;
            ShowOrbs();
            if (editor != null && tasks.Contains(editor))
            {
                ShowEditor(editor);
                if (panel != null)
                {
                    if (editorPosition.HasValue) panel.Move(editorPosition.Value);
                    if (showAction) panel.EditAction();
                    else if (showPicker) panel.ChooseWindowFromList();
                }
            }
            else if (anchor != null && (anchor == hub || tasks.Any(task => task.Orb == anchor))) OpenStatus(anchor, position);
            if (history != null)
            {
                if (history.SettingsOwner) ShowSettings();
                var owner = history.SettingsOwner ? settingsDialog : history.TaskOwner ? (GlassWindow)panel :
                    history.ProcessOwner ? status : null;
                ShowDiagnostics(owner, history);
            }
            if (profilesView != null)
            {
                if (profilesView.SettingsOwner) ShowSettings();
                var owner = profilesView.SettingsOwner ? settingsDialog : profilesView.TaskOwner ? (GlassWindow)panel :
                    profilesView.ProcessOwner ? status : null;
                ShowConfiguration(owner, profilesView);
                if (tasksView != null && profileBrowser != null) PreviewProfileTasks(tasksView.Source, tasksView);
            }
        }

        private void ShowFromTray()
        {
            if (exiting || disposed) return;
            if (hidden) { ToggleVisibility(); return; }
            if (!PointerDrag.InProgress && motions.Count == 0) RecoverDisplayPlacement();
            if (hub.IsVisible) hub.RaiseWithoutFocus();
            foreach (var task in tasks)
                if (task.Orb.IsVisible) task.Orb.RaiseWithoutFocus();
            if (panel != null) panel.RaiseWithoutFocus();
            if (status != null) status.RaiseWithoutFocus();
            if (settingsDialog != null) settingsDialog.RaiseWithoutFocus();
            if (profileBrowser != null) profileBrowser.RaiseWithoutFocus();
            if (profileTaskWindow != null) profileTaskWindow.RaiseWithoutFocus();
            if (taskGroupsWindow != null) taskGroupsWindow.RaiseWithoutFocus();
            if (repeatSuggestion != null) repeatSuggestion.RaiseWithoutFocus();
            if (guide != null) guide.RaiseWithoutFocus();
            if (diagnosticsWindow != null) diagnosticsWindow.RaiseWithoutFocus();
        }

        private void DesktopPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "WorkArea") DisplaySettingsChanged(sender, args);
        }

        private void DisplaySettingsChanged(object sender, EventArgs args)
        {
            if (app.Dispatcher.HasShutdownStarted) return;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (disposed || exiting) return;
                displayRecovery.Stop();
                displayRecovery.Start();
            }));
        }

        private void RecoverDisplayPlacement()
        {
            if (disposed || exiting) return;
            var changed = false;
            foreach (var window in app.Windows.OfType<GlassWindow>().Where(window => window.IsVisible && window != locator &&
                !(window is RepeatPointPreview.PointMarker)))
            {
                var actionEditor = window as ActionEditor;
                if (actionEditor != null) actionEditor.FitWorkingArea();
                var history = window as DiagnosticsWindow;
                if (history != null) history.FitWorkingArea();
                var preview = window as ProfileTaskWindow;
                if (preview != null) preview.FitWorkingArea();
                if (!window.KeepOnScreen()) continue;
                changed = true;
                if (window == hub) RememberHubPosition();
                else if (window == panel && panel.Task.EditorHome.HasValue) panel.Task.EditorHome = panel.Position;
                else if (window == status && statusHome.HasValue) statusHome = status.Position;
            }
            foreach (var task in tasks)
            {
                var position = task.Orb.IsVisible ? task.Orb.Position :
                    ClampAt(task.Home, task.Orb.Width, task.Orb.Height, task.Orb.Scale);
                if (position.X == task.Home.X && position.Y == task.Home.Y) continue;
                task.Home = position;
                changed = true;
            }
            QueueOutlineLayout();
            if (repeatSuggestion != null) repeatSuggestion.QueuePointRefresh();
            if (!changed) return;
            if (hidden) EnqueueLayoutSave();
            else ScheduleLayoutSave();
        }

        private static IntPtr ForegroundFullscreen()
        {
            var foreground = Windows.ForegroundTarget();
            return Windows.IsFullscreen(foreground) ? foreground : IntPtr.Zero;
        }

        public void ChangeShortcut(string value)
        {
            var candidate = Shortcut.Parse(value);
            if (!UseShortcut(candidate)) { Report(candidate.Text + " 正被占用", true); return; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(preferencePath));
                LayoutFile.WriteTextAtomically(preferencePath, shortcut.Text);
                ScheduleLayoutSave();
                Report("已设置「" + shortcut.Text + "」。");
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                Report("快捷键当前可用。保存设置失败。", true);
            }
        }

        private bool UseShortcut(Shortcut candidate)
        {
            if (candidate.Text == shortcut.Text && keyRegistered) return true;
            if (candidate.SameKeys(emergencyKey) || IsAssigned(candidate)) return false;
            if (IsOverlayKey(candidate)) ReleaseOverlayKey();
            ReleaseStartKey();
            keyRegistered = RegisterShortcut(candidate);
            if (keyRegistered) { shortcut = candidate; RegisterOverlayKey(); }
            else ResumeShortcut();
            ArmHotkeyWatch();
            if (panel != null) panel.Refresh();
            return candidate.Text == shortcut.Text && keyRegistered;
        }

        private void ObserveForeground()
        {
            var foreground = Windows.Root(Windows.CurrentForeground());
            if (repeatSuggestion != null)
                ObserveSuggestionForeground(foreground, RunEnd.PreviewForegroundChanged);
            if (foregroundHook != IntPtr.Zero && foreground != lastOutputForeground)
            {
                var previous = lastOutputForeground;
                lastOutputForeground = foreground;
                if (outlines.Count != 0 || locator != null) QueueOutlineLayout();
                foreach (var task in tasks) task.Worker.NotifyForeground(foreground, previous);
                if (draftTrial != null) draftTrial.NotifyForeground(foreground, previous);
                if (repeatTrial != null) repeatTrial.NotifyForeground(foreground, previous);
            }
            if (locator != null && locator.IsVisible)
            {
                if (Windows.Eligible(foreground, true))
                {
                    Windows.Rectangle previewBounds;
                    Windows.Frame(foreground, out previewBounds);
                    locator.RaiseWithoutFocus();
                }
            }
            if (!Windows.Eligible(foreground)) return;
            var switched = foreground != lastForeground;
            if (switched) lastForeground = foreground;
            if (tracking != null && (switched || targetPicker == null || !targetPicker.Available))
                SelectForeground(tracking, foreground);
        }

        private void ObserveSuggestionForeground(IntPtr foreground, RunEnd trialEnd)
        {
            var prompt = repeatSuggestion;
            if (prompt == null) return;
            prompt.ForegroundChanged(foreground);
            if (prompt.IsTrial && prompt.TargetWindow != foreground) StopRepeatTrial(trialEnd);
        }

        private void SelectForeground(ClickTask task, IntPtr current)
        {
            var former = task.Target;
            var target = former != null && former.Window == current ? former :
                former != null && former.Window == IntPtr.Zero ? former.ReconnectGame(current) ?? TargetBinding.Create(current) :
                TargetBinding.Create(current);
            if (target == null) return;
            SetTarget(task, target);
            if (panel != null && panel.Task == task) Report("已选择窗口");
        }

        private void SetTarget(ClickTask task, TargetBinding target)
        {
            var changed = task.Target != target;
            if (draftTask == task && changed)
                StopDraftTrial(draftTrial, target == null ? RunEnd.Unbound : RunEnd.PreviewTargetChanged);
            task.Target = target;
            if (changed) UpdateGroupStarts();
            if (task.Worker.SwitchWindow(target))
            {
                task.RunningTarget = target;
                if (changed) UpdateTakeoverTarget(task);
            }
            Arm(null);
            QueueLabelRefresh();
            QueueOutlineLayout();
            ScheduleLayoutSave();
        }

        public void SetAction(ClickTask task, ActionSequence action)
        {
            if (task.Action == action.Source) return;
            task.InstallAction(action);
            task.Worker.SwitchAction(action);
            QueueLabelRefresh();
            ScheduleLayoutSave();
        }

        public void SetInterval(ClickTask task, decimal milliseconds)
        {
            milliseconds = Math.Round(milliseconds, 6);
            task.Interval = RepeatTiming.Store(milliseconds);
            task.Worker.SwitchInterval((double)milliseconds);
        }

        private void Arm(ClickTask task)
        {
            if (tracking != null) tracking.Tracking = false;
            if (targetPicker != null) targetPicker.Dispose();
            targetPicker = null;
            tracking = task;
            if (task == null) return;
            task.Tracking = true;
            targetPicker = new MousePressWatch(app.Dispatcher, (point, button) =>
            {
                if (button != 0x0201 || tracking != task) return;
                var window = Windows.DirectTargetAt(point);
                if (window != IntPtr.Zero) SelectForeground(task, window);
            });
        }

        public void ToggleTracking(ClickTask task)
        {
            if (task.Tracking) { Arm(null); Report(""); }
            else ChooseWindow(task);
        }

        public void SelectWindowFromList(ClickTask task, TargetBinding target)
        {
            if (!tasks.Contains(task)) return;
            if (tracking == task) Arm(null);
            var former = task.Target;
            var window = target.Window;
            if (window == IntPtr.Zero) return;
            if (former == null || former.Window != window) SetTarget(task, target);
            Report("已绑定 " + target.Name);
        }

        public void UnbindTarget(ClickTask task)
        {
            if (!tasks.Contains(task) || task.Target == null) return;
            task.Worker.Stop(RunEnd.Unbound);
            if (tracking == task) Arm(null);
            if (locatorTask == task) CloseLocator();
            SetTarget(task, null);
            Report("已解除窗口绑定");
        }

        public void ChooseWindow(ClickTask task)
        {
            var prior = task.Target;
            if (prior != null && prior.Window == IntPtr.Zero && prior.RemembersGame)
            {
                var currentGame = Windows.RecognizeGameWindow(Windows.ForegroundTarget());
                var replacement = prior.ReconnectGame(currentGame);
                if (replacement != null)
                {
                    SetTarget(task, replacement);
                    Report("已接回 " + replacement.Name);
                    return;
                }
            }
            var fullscreen = ForegroundFullscreen();
            if (fullscreen != IntPtr.Zero && panel != null && panel.FullscreenOverlay)
            {
                SelectForeground(task, fullscreen);
                return;
            }
            Arm(task);
            Report(targetPicker.Available ? "点一下或切到要控制的窗口" : "切到要控制的窗口");
        }

        private ClickTask MakeTask(SavedJob saved, int index, int? color = null, bool useSavedPosition = true)
        {
            var task = new ClickTask { Home = index == 0 ? hubHome : NewHome(index), Color = color ?? index,
                JournalId = ++journalTaskSequence };
            if (saved != null)
            {
                task.Color = color ?? saved.Color;
                if (useSavedPosition) task.Home = ClampAt(new ScreenPoint(saved.Left, saved.Top), 160, 118, hub.Scale);
                if (useSavedPosition && saved.EditorLeft.HasValue && saved.EditorTop.HasValue)
                    task.EditorHome = new ScreenPoint(saved.EditorLeft.Value, saved.EditorTop.Value);
                if (saved.CompiledAction != null && saved.CompiledAction.Source == saved.Action) task.InstallAction(saved.CompiledAction);
                else task.Action = saved.Action;
                task.Name = saved.Name;
                task.SkipGroupStart = saved.SkipGroupStart;
                task.GroupName = saved.GroupName;
                task.Interval = RepeatTiming.Store(saved.Interval);
                task.Delay = saved.Delay.ToString(CultureInfo.InvariantCulture);
                task.Hold = saved.Hold.ToString(CultureInfo.InvariantCulture);
                task.ContinuousHold = saved.ContinuousHold;
                task.IntervalVariation = saved.IntervalVariation;
                task.RunSeconds = saved.RunSeconds;
                task.ForegroundOnly = saved.ForegroundOnly;
                task.LostWindowSeconds = saved.LostWindowSeconds;
                task.IdleSeconds = saved.IdleSeconds;
                task.Hotkey = saved.ReadHotkey();
                task.HotkeyMode = saved.HotkeyMode;
                task.Count = saved.Count.ToString(CultureInfo.InvariantCulture);
                task.Infinite = saved.Infinite;
                task.Target = TargetBinding.Restore(saved.Target);
            }
            var orb = new GlassOrb(Palette.Get(task.Color));
            task.Orb = orb;
            orb.Tapped = () => ShowEditor(task);
            orb.Grabbed = () => { Touch(); CancelMotion(orb); orb.Transition(1, 1); };
            orb.Dragged = () => {
                task.Home = orb.Position;
                if (tasks.Count == 1) hubHome = task.Home;
                RepositionPanels(orb);
                Touch();
                ScheduleLayoutSave();
            };
            orb.OutputTapped = orb.Tapped;
            orb.CanDragTarget = () => task.Target == null && !task.Worker.State.HasSession;
            orb.TargetDragged = point => DrawLocator(task, point);
            orb.TargetReleased = point => FinishDrawLocator(task, point);
            orb.TargetCanceled = CancelDrawLocator;
            orb.ContextMenu = OrbMenu(task);
            tasks.Add(task);
            return task;
        }

        public void AddTask()
        {
            AddTaskCopy(null);
        }

        private void DuplicateTask(ClickTask task)
        {
            if (!tasks.Contains(task)) return;
            try { AddTaskCopy(task.Snapshot(false)); }
            catch (FormatException error) { Report(error.Message, true); }
        }

        private void AddTaskCopy(SavedJob copy)
        {
            if (tasks.Count >= LayoutFile.MaxJobs) { Report("最多可同时配置 12 枚连点。", true); return; }
            FinishPacking();
            var wasCollected = Collected;
            if (tasks.Count == 1)
            {
                var first = tasks[0];
                hubHome = first.Home;
                first.Home = NewHome(0);
                if (first.Orb.IsVisible) Fly(first.Orb, first.Home);
            }
            var color = Enumerable.Range(0, LayoutFile.MaxJobs).Where(i => tasks.All(task => task.Color != i))
                .OrderBy(i => removedTask != null && i == removedTask.Color).First();
            if (removedTask != null && color == removedTask.Color) ForgetRemoval();
            if (copy != null)
            {
                var home = NewHome(tasks.Count);
                copy.Color = color;
                copy.Left = home.X;
                copy.Top = home.Y;
                copy.EditorLeft = copy.EditorTop = null;
                copy.Hotkey = null;
                copy.Name = JobName.Copy(copy.Name);
            }
            var next = MakeTask(copy, tasks.Count, color);
            expanded = tasks.Count > 1 && !wasCollected;
            if (wasCollected) ShowOrbs();
            else hub.Hide();
            ShowEditor(next);
            mergeAfterEditor = expanded ? next : null;
            RememberCurrentLayout();
            if (copy != null) Report("已复制连点设置");
        }

        private void MoveTask(ClickTask task, int offset)
        {
            var index = tasks.IndexOf(task);
            var destination = index + offset;
            if (index < 0 || destination < 0 || destination >= tasks.Count) return;
            FinishPacking();
            tasks.RemoveAt(index);
            tasks.Insert(destination, task);
            if (hub.IsVisible) hub.SetProcesses(tasks.Select(item => item.Color).ToArray());
            if (status != null)
            {
                var anchor = statusAnchor ?? hub;
                var position = status.Position;
                CloseStatus();
                OpenStatus(anchor, position);
            }
            Touch();
            RefreshLabels();
            ScheduleLayoutSave();
        }

        private ScreenPoint NewHome(int index)
        {
            var area = Glass.Screen(hubHome).WorkingArea;
            var scale = hub.Scale;
            var width = (int)(132 * scale);
            var height = (int)(115 * scale);
            var direction = hubHome.X > area.Left + area.Width / 2 ? -1 : 1;
            var horizontalRoom = direction < 0 ? hubHome.X - area.Left : area.Right - hubHome.X - (int)(160 * scale);
            var columns = Math.Max(1, horizontalRoom / width);
            var row = index / columns;
            int vertical = row == 0 ? 0 : ((row + 1) / 2) * (row % 2 == 1 ? -height : height);
            return Glass.Clamp(new ScreenPoint(hubHome.X + direction * (index % columns + 1) * width, hubHome.Y + vertical),
                (int)(160 * scale), (int)(118 * scale));
        }

        private ContextMenu OrbMenu(ClickTask task)
        {
            var menu = new QuickMenu();
            var controls = default(RunControls);
            var output = menu.Add("输出进程", "M2 3 H12 M2 7 H12 M2 11 H12", () =>
            { if (tasks.Count == 0) AddTask(); else ToggleStatus(task == null ? hub : task.Orb); });
            var gather = menu.Add("收纳悬浮球", "M2 3 L7 7 L12 3 M2 7 L7 11 L12 7", Collapse);
            var pauseItem = task == null ? null : menu.Add("暂停这枚", "M5 2 V12 M9 2 V12",
                () => RefreshAfterRunControl(task.Worker.ApplyPause(controls)));
            var roundStop = task == null ? null : menu.Add("本轮后停", "M2 3 H9 M2 7 H9 M3 11 H7 M10 9 L12 11 L10 13",
                () => RefreshAfterRunControl(task.Worker.ApplyRoundStop(controls)));
            var stop = menu.Add(task == null ? "停止全部" : "停止这枚", "M3 3 H11 V11 H3 Z",
                () => { if (task == null) StopAll(); else RefreshAfterRunControl(task.Worker.ApplyStop(controls)); });
            var takeover = menu.Add("返回接手卡片", TakeoverGlyph, () => ShowTakeoverStatus(task));
            MenuItem duplicate = null, up = null, down = null, trial = null;
            if (task != null)
            {
                duplicate = menu.Add("复制这枚", "M2 2 H9 V9 H2 Z M5 11 H11 V5", () => DuplicateTask(task));
                trial = menu.Add("立即试跑一轮", "M4 2 L12 7 L4 12 Z", () => StartTrial(task));
                up = menu.Add("往前排", "M3 8 L7 4 L11 8", () => MoveTask(task, -1));
                down = menu.Add("往后排", "M3 5 L7 9 L11 5", () => MoveTask(task, 1));
            }
            menu.Separate();
            menu.Add("隐藏悬浮界面", "M1 7 Q7 1 13 7 Q7 13 1 7 M2 12 L12 2", ToggleVisibility);
            if (task != null) menu.Add("删除这枚", "M2 3 H12 M5 3 V1 H9 V3 M4 5 L5 12 H9 L10 5", () => RemoveTask(task), true);
            menu.Opened += (sender, args) =>
            {
                Touch();
                output.Header = tasks.Count == 0 ? "添加一枚连点" : "输出进程";
                controls = task == null ? default(RunControls) : task.Worker.ReadControls();
                stop.IsEnabled = task == null ? HasRunningJobs || PendingGroupStarts != 0 : controls.Available;
                takeover.Visibility = HiddenTakeover(task) != null ? Visibility.Visible : Visibility.Collapsed;
                if (task != null)
                {
                    var state = task.Worker.State;
                    var canResume = controls.ManuallyPaused;
                    pauseItem.Header = controls.AutomaticallyPaused ? "保持暂停" : canResume ? "继续这枚" : "暂停这枚";
                    ((System.Windows.Shapes.Path)pauseItem.Icon).Data = Geometry.Parse(canResume ? "M4 2 L12 7 L4 12 Z" : "M5 2 V12 M9 2 V12");
                    pauseItem.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
                    pauseItem.IsEnabled = controls.Available;
                    var cancel = controls.RoundStop == RoundStopAction.Cancel;
                    roundStop.Header = cancel ? "撤销本轮后停" : "本轮后停";
                    ((System.Windows.Shapes.Path)roundStop.Icon).Data = Geometry.Parse(cancel
                        ? "M5 3 L2 6 L5 9 M2 6 H9 A3 3 0 0 1 9 12 H7" : "M2 3 H9 M2 7 H9 M3 11 H7 M10 9 L12 11 L10 13");
                    roundStop.IsEnabled = controls.RoundStop != RoundStopAction.None;
                    roundStop.Visibility = roundStop.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                    duplicate.IsEnabled = tasks.Count < LayoutFile.MaxJobs;
                    trial.IsEnabled = !state.HasSession && task.Target != null;
                    var index = tasks.IndexOf(task);
                    up.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
                    down.Visibility = index >= 0 && index < tasks.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
                }
                gather.Visibility = expanded && tasks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            };
            return menu;
        }

        private void RefreshAfterRunControl(bool applied)
        {
            if (!applied) return;
            UiSounds.Click();
            RefreshLabels();
            QueueOutlineLayout();
        }

        public void RemoveTask(ClickTask task)
        {
            var originalIndex = tasks.IndexOf(task);
            if (originalIndex < 0) return;
            if (draftTask == task) StopDraftTrial(draftTrial, RunEnd.TaskRemoved);
            ForgetRemoval();
            Touch();
            FinishPacking();
            var statusPosition = status != null ? (ScreenPoint?)status.Position : null;
            var toastPosition = panel != null && panel.Task == task ? panel.Position :
                statusPosition ?? task.Home;
            if (task.Worker.State.HasSession)
            {
                task.Worker.Stop(RunEnd.TaskRemoved);
                retiring.Add(task.Worker);
            }
            tasks.RemoveAt(originalIndex);
            UpdateGroupStarts();
            ReleaseTaskShortcut(task);
            ArmHotkeyWatch();
            if (tracking == task) Arm(null);
            if (panel != null && panel.Task == task) CloseEditor(true);
            if (mergeAfterEditor == task) mergeAfterEditor = null;
            CloseStatus();
            CancelMotion(task.Orb);
            task.Orb.Hide();
            if (tasks.Count < 2) expanded = false;
            if (tasks.Count == 0) hubHome = task.Home;
            ShowOrbs();
            if (statusPosition.HasValue && tasks.Count > 0) OpenStatus(hub, statusPosition);
            removedTask = task;
            removedIndex = originalIndex;
            ShowUndo(toastPosition);
            RememberCurrentLayout();
        }

        private void ShowUndo(ScreenPoint position)
        {
            var width = status != null ? status.Width : tasks.Count == 0 ? 248 : 325;
            var toast = new GlassWindow("连点器 · 撤销删除", width, 52, false);
            var card = Glass.Card(new Thickness(13, 5, 11, 5), 15);
            var grid = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            Glass.On(grid, Glass.Text("已删除 " + removedTask.ActionLabel, 11, Glass.Ink, true), 0, 0);
            var undo = Glass.Button("撤销");
            undo.Height = 28;
            undo.Click += (sender, args) => UndoRemoval();
            Glass.On(grid, undo, 0, 1);
            card.Child = grid;
            toast.Content = card;
            undoUntil = clock.ElapsedMilliseconds + (long)undoTimer.Interval.TotalMilliseconds;
            undoToast = toast;
            toast.MouseLeave += (sender, args) =>
            {
                if (undoToast == toast && clock.ElapsedMilliseconds >= undoUntil) ForgetRemoval();
            };
            undoTimer.Start();
            MoveUndo(position);
            Glass.Animate(card, true);
        }

        private void MoveUndo(ScreenPoint fallback)
        {
            if (undoToast == null) return;
            if (status == null && tasks.Count == 0 && hub.IsVisible)
            {
                var orb = hub.Position;
                var orbCenter = CenterOf(hub, orb);
                var orbScale = hub.Scale;
                var boxWidth = (int)Math.Round(undoToast.Width * orbScale);
                var boxHeight = (int)Math.Round(undoToast.Height * orbScale);
                var padding = (int)Math.Round(8 * orbScale);
                var screen = Glass.Screen(orbCenter).WorkingArea;
                var y = orb.Y - boxHeight - padding;
                if (y < screen.Top + 4) y = orb.Y + (int)Math.Round(90 * orbScale) + padding;
                var aligned = Glass.Clamp(new ScreenPoint(orbCenter.X - boxWidth / 2, y), boxWidth, boxHeight);
                var previous = undoToast.Position;
                if (!undoToast.IsVisible || previous.X != aligned.X || previous.Y != aligned.Y)
                    ShowWindow(undoToast, aligned, false);
                return;
            }
            var point = status == null ? fallback : status.Position;
            var scale = status == null ? undoToast.Scale : status.Scale;
            var area = Glass.Screen(point).WorkingArea;
            var gap = (int)Math.Ceiling(5 * scale);
            var height = (int)Math.Round(undoToast.Height * scale);
            var top = point.Y - height - gap;
            if (top < area.Top)
                top = status == null ? point.Y + gap : point.Y + (int)Math.Round(status.Height * scale) + gap;
            var at = new ScreenPoint(point.X, Math.Max(area.Top, Math.Min(top, area.Bottom - height)));
            if (status == null) ShowWindow(undoToast, at);
            else if (!undoToast.IsVisible || undoToast.Position.X != at.X || undoToast.Position.Y != at.Y) ShowWindow(undoToast, at, false);
        }

        private void UndoRemoval()
        {
            var task = removedTask;
            if (task == null) return;
            removedTask = null;
            ForgetRemoval();
            FinishPacking();
            var statusPosition = status != null ? (ScreenPoint?)status.Position : null;
            tasks.Insert(Math.Min(removedIndex, tasks.Count), task);
            if (!keySuspended) RegisterExtraShortcuts();
            ArmHotkeyWatch();
            retiring.Remove(task.Worker);
            if (statusPosition.HasValue && Collected)
            {
                Spread(panel == null ? null : panel.Task);
            }
            else
            {
                CloseStatus();
                ShowOrbs();
            }
            if (statusPosition.HasValue) OpenStatus(hub, statusPosition);
            QueueOutlineLayout();
            RememberCurrentLayout();
        }

        private void ForgetRemoval()
        {
            undoTimer.Stop();
            var toast = undoToast;
            undoToast = null;
            if (toast != null) toast.Close();
            if (removedTask != null) { removedTask.Orb.Close(); removedTask = null; }
        }

        private void FinishPacking()
        {
            if (!packing) return;
            CancelMotion(hub);
            foreach (var task in tasks)
            {
                CancelMotion(task.Orb);
                task.Orb.Hide();
            }
            packing = false;
            hub.Transition(1, 1);
            hub.IsHitTestVisible = true;
        }

        private void RevealTasks()
        {
            if (hidden || packing) return;
            if (Collected) CloseEditor(true);
            Spread(null);
            OpenStatus(hub);
        }

        private void Spread(ClickTask editing)
        {
            if (hidden || tasks.Count < 2 || expanded) return;
            CloseStatus();
            Touch();
            var center = CenterOf(hub, HubPosition());
            CancelMotion(hub);
            hub.Hide();
            hub.Transition(1, 1);
            hub.IsHitTestVisible = true;
            packing = false;
            expanded = true;
            foreach (var task in tasks)
            {
                if (task == editing) continue;
                var orb = task.Orb;
                if (!orb.IsVisible) ShowWindow(orb, AlignedAt(orb, center));
                orb.IsHitTestVisible = true;
                orb.Transition(.64, .60);
                Fly(orb, task.Home, null, fraction => orb.Transition(.64 + .36 * Glass.Spring(fraction),
                    Math.Min(1, .60 + .62 * fraction)), 325);
            }
            RefreshLabels();
        }

        public void Collapse()
        {
            if (hidden || packing) return;
            var editing = panel == null ? null : panel.Task;
            CloseEditor(true);
            mergeAfterEditor = null;
            CloseStatus();
            if (!expanded) { ShowOrbs(); ShowFromTray(); return; }
            if (editing != null) ShowFolded(editing);

            Touch();
            expanded = false;
            packing = true;
            hub.SetProcesses(tasks.Select(task => task.Color).ToArray());
            hub.Transition(.57, 0, 0);
            hub.IsHitTestVisible = false;
            ShowWindow(hub, HubPosition());
            RememberHubPosition();
            var center = CenterOf(hub, hub.Position);
            foreach (var task in tasks)
            {
                var orb = task.Orb;
                if (!orb.IsVisible) ShowFolded(task);
                orb.IsHitTestVisible = false;
                Fly(orb, AlignedAt(orb, center), () =>
                {
                    orb.Hide();
                    orb.Transition(1, 1);
                    orb.IsHitTestVisible = true;
                },
                portion => orb.Transition(1 - .69 * portion * portion, 1 - portion * portion), 315);
            }
            Fly(hub, hub.Position, () => { packing = false; hub.Transition(1, 1); hub.IsHitTestVisible = true; },
                portion =>
                {
                    var arrival = Math.Max(0, (portion - .25) / .75);
                    var settle = Glass.Spring(arrival);
                    hub.Transition(.57 + .43 * settle, arrival, arrival);
                }, 390);
            RefreshLabels();
        }

        public void DismissEditor()
        {
            if (panel == null) return;
            var task = panel.Task;
            var location = panel.Position;
            var scale = panel.Scale;
            var origin = new ScreenPoint(location.X + (int)Math.Round(panel.Width * scale / 2),
                location.Y + (int)Math.Round(panel.Height * scale / 2));
            CloseEditor(true);
            ReturnToOrb(task, origin);
            RememberCurrentLayout();
        }

        private void ReturnToOrb(ClickTask task, ScreenPoint? origin = null)
        {
            if (hidden || !tasks.Contains(task)) return;
            Touch();
            if (Collected)
            {
                hub.SetProcesses(tasks.Select(item => item.Color).ToArray());
                hub.Transition(1, 1);
                hub.IsHitTestVisible = true;
                ShowWindow(hub, HubPosition());
                hub.RaiseWithoutFocus();
                RefreshLabels();
                return;
            }
            var orb = task.Orb;
            var duration = origin.HasValue ? 370 : 230;
            CancelMotion(orb);
            orb.IsHitTestVisible = true;
            orb.Transition(.63, .62);
            ShowWindow(orb, origin.HasValue ? AlignedAt(orb, origin.Value) : task.Home, false);
            orb.RaiseWithoutFocus();
            Fly(orb, task.Home, () => orb.Transition(1, 1), portion => orb.Transition(.63 + .37 * Glass.Spring(portion),
                Math.Min(1, .62 + .83 * portion)), duration);
            if (mergeAfterEditor == task && tasks.Count > 1) mergeAt = clock.ElapsedMilliseconds + duration + 35;
            mergeAfterEditor = null;
            RefreshLabels();
        }

        private void ShowFolded(ClickTask task)
        {
            if (hidden || !tasks.Contains(task)) return;
            CancelMotion(task.Orb);
            task.Orb.Transition(1, 1);
            task.Orb.IsHitTestVisible = true;
            ShowWindow(task.Orb, task.Home);
        }

        private void ShowEditor(ClickTask task, ScreenPoint? restoredPosition = null)
        {
            OpenEditor(task, restoredPosition, autoRecognize: true);
        }

        private void OpenEditor(ClickTask task, ScreenPoint? restoredPosition, bool autoRecognize)
        {
            if (hidden || !tasks.Contains(task)) return;
            if (packing)
            {
                FinishPacking();
                ShowOrbs();
            }
            Touch();
            CloseStatus();
            var fullscreen = ForegroundFullscreen();
            if (panel != null && panel.Task == task)
            {
                panel.RaiseWithoutFocus();
                return;
            }
            var collected = Collected;
            var anchor = collected ? hub : task.Orb;
            var anchorPosition = anchor.IsVisible ? anchor.Position : collected ? HubPosition() : task.Home;
            var recognized = autoRecognize && task.Target == null && !restoredPosition.HasValue
                ? TargetBinding.Create(Windows.RecognizeGameWindow(Windows.ForegroundTarget())) : null;
            if (recognized != null) SetTarget(task, recognized);
            var previous = panel == null ? null : panel.Task;
            CloseEditor(false);
            if (previous != null && !collected) ShowFolded(previous);
            if (mergeAfterEditor != task) mergeAfterEditor = null;
            CancelMotion(task.Orb);
            task.Orb.Hide();
            if (!collected) hub.Hide();
            var editor = new TaskPanel(this, task);
            editor.ProtectFocus(true);
            editor.FullscreenOverlay = fullscreen != IntPtr.Zero;
            panel = editor;
            UpdateEditingPause();
            editor.Closed += (sender, args) =>
            {
                if (panel != editor) return;
                panel = null;
                CloseLocator();
                if (tracking == task) Arm(null);
                QueueEditingPause();
                if (!exiting) { ReturnToOrb(task); RememberCurrentLayout(); }
            };
            var nearby = PanelPosition(editor, anchor, anchorPosition);
            ShowWindow(editor, restoredPosition ?? (RememberPanelPosition ? task.EditorHome : null) ?? nearby);
            Glass.Animate(editor.Card, true, editor.Position.X < anchorPosition.X);
            QueueOutlineLayout();
            if (!keyRegistered) editor.ShowMessage(shortcut.Text + " 正被占用", true);
            else if (recognized != null) editor.ShowMessage("已识别 " + recognized.Name);
            RefreshLabels();
        }

        public void EditorMoved(TaskPanel editor, ScreenPoint position)
        {
            if (editor != panel) return;
            editor.Task.EditorHome = position;
            QueueOutlineLayout();
            ScheduleLayoutSave();
        }

        private void CloseEditor(bool animate)
        {
            CloseLocator();
            if (panel == null) return;
            var old = panel;
            old.CaptureChildViews();
            panel = null;
            QueueEditingPause();
            OverlayInput.End(old, true);
            if (settingsDialog != null && settingsDialog.Owner == old) settingsDialog.Close();
            if (tracking == old.Task) Arm(null);
            if (animate && old.IsVisible)
            {
                old.IsHitTestVisible = false;
                Glass.Animate(old.Card, false, old.Position.X < old.Task.Home.X, old.Close);
            }
            else old.Close();
        }

        public void ToggleLocator(ClickTask task)
        {
            if (panel == null || panel.Task != task) return;
            if (locator != null) { CloseLocator(); panel.LocatorShown(false); return; }
            var marker = MakeLocator(task);
            var origin = LocatorOrigin();
            marker.Reveal(0);
            ShowWindow(marker, marker.At(origin), false);
            Fly(marker, LocatorHome(task, marker), MoveLocator, marker.Reveal, 320);
        }

        private Locator MakeLocator(ClickTask task)
        {
            Arm(null);
            var marker = new Locator(Palette.Get(task.Color));
            locator = marker;
            locatorTask = task;
            if (panel != null && panel.Task == task) panel.LocatorShown(true);
            marker.Grabbed = () => { CancelMotion(marker); marker.Reveal(1); Touch(); };
            marker.Pointed = QueueLocatorPreview;
            marker.DragEnded = ClearLocatorPreview;
            marker.Dropped = point => BindLocator(task, marker, point);
            return marker;
        }

        public void DrawLocator(ClickTask task, ScreenPoint point)
        {
            if (!drawingLocator || locatorTask != task || locator == null)
            {
                CloseLocator();
                MakeLocator(task);
                drawingLocator = true;
                UpdateEditingPause();
                locator.Reveal(1);
                ShowWindow(locator, locator.At(point), false);
            }
            locator.Follow(point);
            QueueLocatorPreview(point);
        }

        public void FinishDrawLocator(ClickTask task, ScreenPoint point)
        {
            if (locatorTask != task || locator == null || !drawingLocator) return;
            drawingLocator = false;
            QueueEditingPause();
            var marker = locator;
            marker.Hide();
            BindLocator(task, marker, point);
        }

        public void CancelDrawLocator()
        {
            if (drawingLocator) CloseLocator();
        }

        private void BindLocator(ClickTask task, Locator marker, ScreenPoint point)
        {
            ClearLocatorPreview();
            var window = Windows.TargetAt(point);
            var target = TargetBinding.Create(window, point) ?? TargetBinding.Create(window);
            var hasEditor = panel != null && panel.Task == task;
            if (target != null)
            {
                SetTarget(task, target);
                UiSounds.Click();
                if (!hasEditor) ShowEditor(task);
                Report((target.HasAnchor ? "已切换到 " : "已选择窗口 ") + target.Name);
            }
            else if (hasEditor) Report("未选中窗口，可点选窗按钮后切到目标窗口。", true);
            if (!hasEditor) CloseLocator();
            else if (locator == marker)
            {
                MoveLocator();
                if (target != null) marker.Confirm();
            }
        }

        private void PointLocatorAt(IntPtr window)
        {
            if (pointedWindow == window) return;
            pointedWindow = window;
            QueueOutlineLayout();
        }

        private void QueueLocatorPreview(ScreenPoint point)
        {
            if (OutlineStrength == 0) return;
            pendingLocatorPoint = point;
            if (!locatorPreview.IsEnabled) locatorPreview.Start();
        }

        private void RefreshLocatorPreview()
        {
            var point = pendingLocatorPoint;
            if (!point.HasValue || locator == null || OutlineStrength == 0) { ClearLocatorPreview(); return; }
            var candidate = Windows.TargetAt(point.Value);
            if (candidate != pointedWindow && candidate != previewCandidate)
            {
                previewCandidate = candidate;
                return;
            }
            locatorPreview.Stop();
            if (candidate == pointedWindow) return;
            PointLocatorAt(candidate);
            if (PointerDrag.InProgress) UpdateOutlines();
        }

        private void ClearLocatorPreview()
        {
            locatorPreview.Stop();
            pendingLocatorPoint = null;
            previewCandidate = IntPtr.Zero;
            PointLocatorAt(IntPtr.Zero);
        }

        private ScreenPoint LocatorOrigin()
        {
            var button = panel.LocateButton;
            var origin = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            return new ScreenPoint((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
        }

        private ScreenPoint LocatorHome(ClickTask task, Locator marker)
        {
            ScreenPoint point;
            var half = marker.HalfSize;
            Windows.Rectangle editor;
            Windows.GetWindowRect(panel.Hwnd, out editor);
            if (task.Target != null && task.Target.HasAnchor && task.Target.ScreenAnchor(out point) &&
                Glass.Screen(point).Bounds.Contains(point.X, point.Y))
                return marker.At(point);
            var origin = LocatorOrigin();
            var area = Glass.Screen(origin).WorkingArea;
            var gap = (int)Math.Ceiling(9 * marker.Scale);
            if (area.Right - editor.Right >= 2 * half + gap)
                return Glass.Clamp(new ScreenPoint(editor.Right + gap, origin.Y - half), 2 * half, 2 * half);
            var below = editor.Bottom + gap;
            if (below + 2 * half <= area.Bottom)
                return Glass.Clamp(new ScreenPoint(origin.X - half, below), 2 * half, 2 * half);
            var above = editor.Top - gap - 2 * half;
            if (above >= area.Top)
                return Glass.Clamp(new ScreenPoint(origin.X - half, above), 2 * half, 2 * half);
            return Glass.Clamp(new ScreenPoint(editor.Left - gap - 2 * half, origin.Y - half), 2 * half, 2 * half);
        }

        private void MoveLocator()
        {
            if (locator == null || panel == null || drawingLocator || locator.Dragging || motions.Any(motion => motion.Window == locator)) return;
            var goal = LocatorHome(panel.Task, locator);
            var old = locator.Position;
            if (!locator.IsVisible) ShowWindow(locator, goal, false);
            else if (goal.X != old.X || goal.Y != old.Y) locator.Move(goal, false);
        }

        private void CloseLocator()
        {
            if (locator == null) return;
            ClearLocatorPreview();
            var old = locator;
            locator = null; locatorTask = null; drawingLocator = false;
            CancelMotion(old); old.Close();
            QueueEditingPause();
        }

        public void StartOne(ClickTask task)
        {
            if (task.Worker.State.HasSession) return;
            StartJobs(new[] { task }, false);
        }

        public void StartTrial(ClickTask task)
        {
            if (!tasks.Contains(task) || task.Worker.State.HasSession) return;
            StartJobs(new[] { task }, true, source: RunSource.OneShot);
        }

        public RepeatWorker StartDraftTrial(ClickTask task, ActionSequence sequence)
        {
            if (disposed || exiting || !tasks.Contains(task)) throw new FormatException("这枚任务已关闭。");
            if (inactiveSystem != SystemInactivity.None) throw new FormatException("Windows 会话暂停了输出。");
            if (draftTrial != null && draftTrial.State.HasSession || repeatTrial != null && repeatTrial.State.HasSession ||
                retiring.Any(pending => pending.State.HasSession))
                throw new FormatException("上一轮输出正在结束。");
            var target = task.Target;
            var current = target == null ? null : target.Resolve();
            if (current == null) throw new FormatException("请先绑定可用的目标窗口。");
            if (task.Worker.State.HasSession || tasks.Any(item => item.Worker.State.HasSession &&
                item.OutputTarget != null && item.OutputTarget.Window == current.Window))
                throw new FormatException("该窗口已有任务输出。");
            var job = task.Snapshot(true);
            var worker = new RepeatWorker();
            var record = runJournal.Create(task.JournalId, task.Name, profileName, RunSource.Draft, job.Interval, 0, 1, worker);
            if (!worker.Start(target, sequence, (double)job.Interval, 0, 1, Stopwatch.GetTimestamp(), job.Hold,
                runSeconds: job.RunSeconds, foregroundOnly: job.ForegroundOnly, lostWindowSeconds: job.LostWindowSeconds,
                idleSeconds: job.IdleSeconds, onCompleted: record.Finish, foregroundNotifications: foregroundHook != IntPtr.Zero))
                throw new FormatException("无法开始试跑。");
            runJournal.Track(record);
            draftTrial = worker;
            draftTask = task;
            return worker;
        }

        public void StopDraftTrial(RepeatWorker worker, RunEnd reason = RunEnd.Manual)
        {
            if (worker == null || worker != draftTrial) return;
            draftTrial = null;
            draftTask = null;
            worker.Stop(reason);
            if (worker.State.HasSession) retiring.Add(worker);
        }

        public void ScheduleStart(ClickTask task, GlassWindow owner)
        {
            if (!tasks.Contains(task) || task.Worker.State.HasSession || task.Target == null) return;
            var dialog = new StartTimeDialog(owner);
            SuspendShortcut();
            try
            {
                using (new ForegroundReturn()) if (dialog.ShowDialog() != true) return;
            }
            finally { ResumeShortcut(); }
            var milliseconds = Math.Max(0, Math.Ceiling((dialog.When - DateTimeOffset.Now).TotalMilliseconds));
            if (milliseconds > RepeatTiming.MaximumDelay) { Report("预约时间超出未来 48 小时。", true); return; }
            StartJobs(new[] { task }, false, delayOverride: (int)milliseconds, source: RunSource.Scheduled, scheduledFor: dialog.When);
        }

        private void StartBoundTasks()
        {
            var ready = tasks.Where(task => !task.SkipGroupStart && !task.Worker.State.HasSession &&
                task.Target != null && task.Target.Window != IntPtr.Zero).ToArray();
            if (ready.Length > 0) StartJobs(ready, false, source: RunSource.Group);
        }

        public void ToggleOne(ClickTask task)
        {
            ToggleTask(task, RunSource.Task);
        }

        private void ToggleTask(ClickTask task, RunSource source)
        {
            if (!tasks.Contains(task)) return;
            UiSounds.Click();
            Touch();
            if (task.Worker.State.HasSession) task.Worker.TogglePause();
            else StartJobs(new[] { task }, false, source: source);
            RefreshLabels();
            QueueOutlineLayout();
        }

        public void StopOne(ClickTask task)
        {
            if (task.Worker.State.HasSession) UiSounds.Click();
            task.Worker.Stop();
            RefreshLabels();
            QueueOutlineLayout();
        }

        private void ToggleAll()
        {
            if (keySuspended) return;
            if (tasks.Count == 0) { if (hidden) ShowOrbs(); return; }
            UiSounds.Click();
            Touch();
            if (Running)
            {
                CancelGroupStarts();
                foreach (var task in tasks.Where(CountsAsGroupOutput)) task.Worker.Stop(RunEnd.Group);
            }
            else
            {
                var idle = tasks.Where(item => !item.SkipGroupStart && !item.Worker.State.HasSession).ToArray();
                if (idle.Length > 0) StartJobs(idle, false, source: RunSource.Group);
            }
            RefreshLabels();
        }

        private void StopAll(RunEnd reason = RunEnd.Group)
        {
            repeatSuggestionsPausedUntil = clock.ElapsedMilliseconds + 15000;
            if (repeatClickWatch != null) repeatClickWatch.ResetRepeatObservation();
            CancelGroupStarts();
            ClearRecentRepeats();
            if (repeatSuggestion != null && repeatSuggestion.AwaitingChoice) repeatSuggestion.Close();
            StopDraftTrial(draftTrial, reason);
            StopRepeatTrial(reason);
            foreach (var task in tasks) task.Worker.Stop(reason);
            foreach (var worker in retiring) worker.Stop(reason);
        }

        private bool ResumeOrPauseAvailable(bool resume)
        {
            return tasks.Any(task =>
            {
                var state = task.Worker.State;
                return resume ? state.Phase == RunPhase.Paused && !state.PausedForEditing && !state.PausedForSystem : state.Running;
            });
        }

        private void PauseGroup(bool value)
        {
            foreach (var task in tasks) task.Worker.SetManualPause(value);
            RefreshLabels();
            QueueOutlineLayout();
        }

        internal IReadOnlyList<ClickTask> GroupTasks { get { return tasks; } }
        internal bool FloatingInterfaceHidden { get { return hidden; } }
        internal bool CanStartTaskGroup
        {
            get
            {
                return !exiting && !disposed && tracking == null && !drawingLocator &&
                    inactiveSystem == SystemInactivity.None && (draftTrial == null || !draftTrial.State.HasSession) &&
                    (repeatTrial == null || !repeatTrial.State.HasSession) && !retiring.Any(worker => worker.State.HasSession);
            }
        }

        internal static bool InGroup(ClickTask task, string group)
        {
            return group != null && String.Equals(task.GroupName, group, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ReadyForGroup(ClickTask task, RunState state)
        {
            return !state.HasSession && task.Target != null && task.Target.Window != IntPtr.Zero;
        }

        internal string ApplyTaskGroup(string existing, string draft, ICollection<ClickTask> members)
        {
            var name = JobName.Normalize(draft, "分组名");
            if (name == null) throw new FormatException("请输入分组名。");
            if (members.Count == 0) throw new FormatException("请至少选择一枚任务。");
            if (members.Any(task => !tasks.Contains(task)) || existing != null && !tasks.Any(task => InGroup(task, existing)))
                throw new FormatException("任务列表已变化，请返回后重新选择。");
            if (tasks.Any(task => InGroup(task, name) && !InGroup(task, existing)))
                throw new FormatException("已有同名分组。");
            foreach (var task in tasks)
            {
                if (members.Contains(task)) task.GroupName = name;
                else if (InGroup(task, existing)) task.GroupName = null;
            }
            if (removedTask != null && InGroup(removedTask, existing)) removedTask.GroupName = name;
            UpdateGroupStarts(existing, name);
            RememberCurrentLayout();
            return name;
        }

        internal void DissolveTaskGroup(string name)
        {
            foreach (var task in tasks)
                if (InGroup(task, name)) task.GroupName = null;
            if (removedTask != null && InGroup(removedTask, name)) removedTask.GroupName = null;
            CancelGroupStart(name);
            if (name != null) groupScheduleNotes.Remove(name);
            RememberCurrentLayout();
        }

        internal int StartTaskGroup(string name, out string failure)
        {
            failure = null;
            if (!CanStartTaskGroup)
            {
                failure = "当前无法启动，请先结束试跑、选窗或等待输出恢复。";
                return 0;
            }
            var batch = tasks.Where(task => InGroup(task, name) && ReadyForGroup(task, task.Worker.State)).ToArray();
            if (batch.Length == 0)
            {
                failure = "组内暂无已绑定的空闲任务。";
                return 0;
            }
            string rejected = null;
            var started = StartJobs(batch, false, source: RunSource.NamedGroup, groupName: name, failed: error => rejected = error);
            if (started > 0) CancelGroupStart(name, "");
            failure = rejected;
            return started;
        }

        internal void PauseTaskGroup(string name, bool pause)
        {
            foreach (var task in tasks)
                if (InGroup(task, name)) task.Worker.SetManualPause(pause);
            RefreshLabels();
            QueueOutlineLayout();
        }

        internal void StopTaskGroup(string name)
        {
            CancelGroupStart(name);
            foreach (var task in tasks)
                if (InGroup(task, name)) task.Worker.Stop(RunEnd.NamedGroupStopped);
            RefreshLabels();
            QueueOutlineLayout();
        }

        internal int ApplyGroupRoundStop(string name, RoundStopAction action)
        {
            if (action == RoundStopAction.None) return 0;
            var runs = tasks.Where(task => InGroup(task, name) && task.Worker.State.HasSession)
                .Select(task => new { Worker = task.Worker, Controls = task.Worker.ReadControls() }).ToArray();
            if (action == RoundStopAction.Request && runs.Any(run =>
                run.Controls.Available && run.Controls.RoundStop == RoundStopAction.None)) return 0;
            var applied = 0;
            foreach (var run in runs)
                if (run.Controls.RoundStop == action && run.Worker.ApplyRoundStop(run.Controls)) applied++;
            if (applied != 0 && action == RoundStopAction.Request) CancelGroupStart(name);
            RefreshAfterRunControl(applied != 0);
            return applied;
        }

        private int StartJobs(ClickTask[] batch, bool trial, Shortcut trigger = null, int? delayOverride = null,
            RunSource source = RunSource.Task, Action<RunDiagnostics> onEnd = null, string groupName = null, Action<string> failed = null,
            DateTimeOffset? scheduledFor = null, IReadOnlyDictionary<ClickTask, TargetBinding> originalTargets = null)
        {
            if (batch.Length == 0) return 0;
            StopDraftTrial(draftTrial, RunEnd.PreviewReplaced);
            StopRepeatTrial(RunEnd.PreviewReplaced);
            if (retiring.Any(worker => worker.State.HasSession))
            {
                const string message = "正在结束上一组输出，请稍候。";
                if (failed != null) failed(message);
                else Report(message, true);
                return 0;
            }
            ObserveForeground();
            var choices = new SavedJob[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var task = batch[i];
                var target = originalTargets == null ? task.Target : originalTargets[task];
                if (target != null && target.Resolve() == null)
                {
                    if (failed != null)
                    {
                        failed(task.DisplayName + " 的目标已离线。");
                        return 0;
                    }
                    ShowOrbs();
                    ShowEditor(task);
                    ChooseWindow(task);
                    if (task.Target.Window == IntPtr.Zero) Report("原目标窗口已关闭，点要控制的窗口或拖动准星。", true);
                    return 0;
                }
                try { choices[i] = batch[i].Snapshot(true); }
                catch (FormatException error)
                {
                    if (failed != null)
                    {
                        failed(task.DisplayName + " · " + error.Message);
                        return 0;
                    }
                    ShowOrbs();
                    ShowEditor(batch[i]);
                    Report(error.Message, true);
                    return 0;
                }
            }
            Arm(null);
            var origin = Stopwatch.GetTimestamp();
            var started = 0;
            for (var i = 0; i < batch.Length; i++)
            {
                var job = choices[i];
                var task = batch[i];
                var target = originalTargets == null ? task.Target : originalTargets[task];
                var delay = trial ? 0 : delayOverride ?? job.Delay;
                var limit = trial ? 1 : job.Infinite ? 0 : job.Count;
                var record = runJournal.Create(task.JournalId, task.Name, profileName, source, job.Interval, delay, limit,
                    task.Worker, groupName, scheduledFor);
                Action<RunDiagnostics> completed = record.Finish;
                if (onEnd != null) completed += onEnd;
                if (task.Worker.Start(target, task.ParsedAction, (double)job.Interval, delay, limit, origin, job.Hold, !trial && job.ContinuousHold,
                    job.IntervalVariation, job.RunSeconds,
                    ShouldPauseForEditing(task), job.ForegroundOnly, job.LostWindowSeconds, inactiveSystem != SystemInactivity.None,
                    job.IdleSeconds, trigger, completed, pointerHandback: source == RunSource.Suggestion,
                    foregroundNotifications: foregroundHook != IntPtr.Zero))
                {
                    task.RunningTarget = target;
                    runJournal.Track(record);
                    started++;
                }
            }
            QueueOutlineLayout();
            RefreshLabels();
            return started;
        }

        private bool ShouldPauseForEditing(ClickTask task)
        {
            if (!PauseOthersWhileEditing || hidden || exiting || disposed) return false;
            if (drawingLocator && locatorTask != null) return locatorTask != task;
            if (panel != null) return panel.Task != task;
            return settingsDialog != null;
        }

        private void UpdateEditingPause()
        {
            foreach (var task in tasks) task.Worker.SetEditingPause(ShouldPauseForEditing(task));
        }

        private void QueueEditingPause()
        {
            if (editingPauseQueued || exiting || disposed) return;
            editingPauseQueued = true;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                editingPauseQueued = false;
                if (!exiting && !disposed) UpdateEditingPause();
            }));
        }

        private void ToggleStatus(GlassOrb orb)
        {
            if (status != null) { CloseStatus(); Touch(); return; }
            if (orb == hub || Collected) RevealTasks();
            else OpenStatus(orb);
        }

        private void OpenStatus(GlassOrb orb, ScreenPoint? previousPosition = null)
        {
            if (hidden || packing || status != null || tasks.Count == 0) return;
            DismissEditor();
            Touch();
            statusAnchor = orb;
            var count = tasks.Count;
            var height = 100 + Math.Min(count, 5) * 51;
            status = new GlassWindow("连点器 · 输出进程", 325, height, true);
            var fullscreen = ForegroundFullscreen();
            status.ProtectFocus(true);
            status.FullscreenOverlay = fullscreen != IntPtr.Zero;
            var card = Glass.Card(new Thickness(13, 10, 13, 11));
            card.BorderThickness = new Thickness(1.6);
            var contents = new Grid();
            contents.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contents.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contents.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(28), new GridLength(5),
                new GridLength(28), new GridLength(5), new GridLength(28), new GridLength(5), new GridLength(28),
                new GridLength(8), new GridLength(30),
                new GridLength(5), new GridLength(30));
            heading.Background = Brushes.Transparent;
            Glass.On(heading, Glass.Text("输出进程", 17, Glass.Ink, true), 0, 0);
            status.DragBy(heading, point => { statusHome = point; Touch(); ScheduleLayoutSave(); });
            status.LocationChanged += (sender, args) =>
            {
                if (ReferenceEquals(sender, status)) MoveUndo(status.Position);
            };
            var settingsButton = Glass.IconButton(Glass.GearGlyph, "设置");
            settingsButton.Click += (sender, args) => ShowSettings();
            Glass.On(heading, settingsButton, 0, 1);
            var configs = Glass.IconButton("M1 4 H5 L6.5 6 H13 V11.5 H1 Z M1 4 V2.5 H6 L7.5 4 H12 V6", "打开配置");
            configs.Click += (sender, args) => { if (status != null) OpenConfiguration(status); };
            Glass.On(heading, configs, 0, 3);
            var history = Glass.IconButton("M2 2 H12 V12 H2 Z M4 8 L6 6 L8 9 L10 4", "运行记录");
            history.Click += (sender, args) => { if (status != null) ShowDiagnostics(status); };
            Glass.On(heading, history, 0, 5);
            var namedGroups = Glass.IconButton(TaskGroupsWindow.Glyph, "任务分组");
            namedGroups.Click += (sender, args) => { if (status != null) ShowTaskGroups(status); };
            Glass.On(heading, namedGroups, 0, 7);
            var add = Glass.Button("＋"); add.FontSize = 16; add.Padding = new Thickness(0); Glass.Hint(add, "添加一枚连点");
            AutomationProperties.SetName(add, "添加一枚连点");
            add.IsEnabled = count < LayoutFile.MaxJobs;
            add.Click += (sender, args) => AddTask();
            Glass.On(heading, add, 0, 9);
            var dismiss = Glass.Button("−"); dismiss.Height = 28; dismiss.FontSize = 18; dismiss.Padding = new Thickness(0);
            Glass.Hint(dismiss, "收起到浮球，连点继续");
            AutomationProperties.SetName(dismiss, "收纳悬浮球");
            dismiss.Click += (sender, args) => Collapse();
            Glass.On(heading, dismiss, 0, 11); Glass.On(contents, heading, 0, 0);
            statusRows = new StackPanel { Margin = new Thickness(0, 5, 0, 2) };
            statusCard = card;
            statusAdd = add;
            Glass.On(contents, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = statusRows }, 1, 0);
            SyncStatusTasks();
            statusStart = Glass.Button("开始全部", Glass.Primary, Brushes.White); statusStart.Height = 30;
            statusStart.Click += (sender, args) => ToggleAll();
            Glass.On(contents, statusStart, 2, 0);
            card.Child = contents; status.Content = card;
            var opened = status;
            opened.Closed += (sender, args) => { if (status == opened) { ClearStatus(); Touch(); } };
            opened.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true; CloseStatus(); Touch();
            };
            var preferred = previousPosition ?? (RememberPanelPosition ? statusHome : null);
            ShowWindow(status, preferred ?? PanelPosition(status, orb, orb == hub ? HubPosition() : orb.Position, true));
            Glass.Animate(card, true);
            RefreshLabels();
        }

        private ProcessRow CreateStatusRow(ClickTask task)
        {
            var palette = Palette.Get(task.Color);
            var row = Glass.Tile("#F3F4F6", 11, new Thickness(2, 1, 5, 1));
            row.Margin = new Thickness(0, 0, 0, 5); row.Height = 46;
            var rowLayout = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(4), GridLength.Auto,
                new GridLength(4), GridLength.Auto);
            var edit = Glass.Button("", Brushes.Transparent);
            Glass.Hint(edit, "展开这枚连点的设置"); edit.Padding = new Thickness(8, 2, 7, 2);
            edit.Height = Double.NaN;
            edit.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            edit.Click += (sender, args) => ShowEditor(task);
            var editLayout = TaskPanel.Columns(new GridLength(13), new GridLength(1, GridUnitType.Star), new GridLength(16));
            var dot = new Border { Background = palette.Marker, Width = 7, Height = 7,
                CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
            Glass.On(editLayout, dot, 0, 0);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var summary = Glass.Text("", 11.5, Glass.Ink, true); summary.TextTrimming = TextTrimming.CharacterEllipsis;
            var target = Glass.Text(task.TargetName, 10, Glass.Muted); target.TextTrimming = TextTrimming.CharacterEllipsis;
            info.Children.Add(summary); info.Children.Add(target); Glass.On(editLayout, info, 0, 1);
            Glass.On(editLayout, Glass.Text("›", 19, Glass.Muted), 0, 2);
            edit.Content = editLayout;
            Glass.On(rowLayout, edit, 0, 0);
            var toggle = Glass.Button("开始", Glass.White);
            toggle.Height = 29; toggle.MinWidth = 53; toggle.FontSize = 11;
            toggle.Click += (sender, args) =>
            {
                if (task.Target == null && !task.Worker.State.HasSession) { ShowEditor(task); if (task.Target == null) ChooseWindow(task); }
                else ToggleOne(task);
            };
            Glass.On(rowLayout, toggle, 0, 2);
            var remove = Glass.DeleteButton(Glass.White);
            remove.Click += (sender, args) => RemoveTask(task);
            Glass.On(rowLayout, remove, 0, 4);
            row.Child = rowLayout;
            return new ProcessRow { Card = row, Summary = summary, Target = target, Edit = edit, Toggle = toggle };
        }

        private void SyncStatusTasks()
        {
            if (status == null) return;
            foreach (var removed in processRows.Keys.Where(task => !tasks.Contains(task)).ToArray())
            {
                statusRows.Children.Remove(processRows[removed].Card);
                processRows.Remove(removed);
            }
            for (var index = 0; index < tasks.Count; index++)
            {
                var task = tasks[index];
                ProcessRow row;
                if (!processRows.TryGetValue(task, out row))
                {
                    row = CreateStatusRow(task);
                    processRows.Add(task, row);
                }
                if (index < statusRows.Children.Count && statusRows.Children[index] == row.Card) continue;
                statusRows.Children.Remove(row.Card);
                statusRows.Children.Insert(index, row.Card);
            }
            statusAdd.IsEnabled = tasks.Count < LayoutFile.MaxJobs;
            status.Height = 100 + Math.Min(tasks.Count, 5) * 51;
            statusEdge = new EdgeLight(tasks.Select(task => Palette.Get(task.Color).Rim).ToArray());
            statusCard.BorderBrush = statusEdge.Brush;
            if (status.IsVisible) status.KeepOnScreen();
        }

        private void CloseStatus()
        {
            if (status == null) return;
            var old = status; ClearStatus(); old.Close();
        }

        private void ClearStatus()
        {
            status = null; statusEdge = null; statusStart = statusAdd = null; statusAnchor = null;
            statusRows = null; statusCard = null; processRows.Clear();
        }

        private void ShowOrbs()
        {
            hidden = false;
            hiddenEditor = null; hiddenEditorPosition = null; hiddenStatusAnchor = null;
            hiddenActionOpen = hiddenPickerOpen = false;
            hiddenStatusPosition = null; hiddenWasExpanded = false;
            if (profileTaskWindow != null) profileTaskWindow.RefreshCapacity();
            if (!packing && (tasks.Count == 0 || Collected))
            {
                foreach (var task in tasks) task.Orb.Hide();
                hub.SetProcesses(tasks.Select(task => task.Color).ToArray());
                hub.Transition(tasks.Count == 0 ? .82 : 1, 1);
                hub.IsHitTestVisible = true;
                ShowWindow(hub, HubPosition());
                RememberHubPosition();
            }
            else if (!packing)
            {
                hub.Hide();
                foreach (var task in tasks)
                    if (!task.Orb.IsVisible && (panel == null || panel.Task != task)) ShowFolded(task);
            }
            Touch();
            RefreshLabels();
            SetRendering(true);
            QueueOutlineLayout();
        }

        private void HideOrbs()
        {
            if (layoutSaveTimer.IsEnabled) RememberCurrentLayout();
            StopDraftTrial(draftTrial, RunEnd.Hidden);
            StopRepeatTrial(RunEnd.Hidden);
            hidden = true; expanded = false; packing = false; frames.Stop(); SetRendering(false);
            targetRecovery.Stop();
            trayMenu.IsOpen = false;
            if (guide != null) guide.Close();
            if (diagnosticsWindow != null) diagnosticsWindow.Close();
            if (taskGroupsWindow != null) taskGroupsWindow.Close();
            if (repeatSuggestionsDialog != null) repeatSuggestionsDialog.Close();
            CloseRepeatHistory(closeReview: true);
            if (settingsDialog != null) settingsDialog.Close();
            if (profileTaskWindow != null) profileTaskWindow.Close();
            if (profileBrowser != null) profileBrowser.Close();
            CloseEditor(false); CloseStatus(); ForgetRemoval();
            motions.Clear(); mergeAfterEditor = null; Touch();
            hub.Hide();
            foreach (var task in tasks) task.Orb.Hide();
            ClearOutlines();
            if (!exiting) UpdateEditingPause();
            trayShowsCount = false;
            tray.Text = Brand + " · 单击显示";
        }

        public void ShowSettings()
        {
            UiSounds.Click();
            if (settingsDialog != null) { settingsDialog.RaiseWithoutFocus(); return; }
            var editor = panel;
            var task = editor != null ? editor.Task : tasks.Count == 1 ? tasks[0] : null;
            var owner = (GlassWindow)editor ?? status;
            var dialog = new SettingsDialog(this, owner, task);
            dialog.ProtectFocus(true);
            settingsDialog = dialog;
            dialog.Closed += (sender, args) => { settingsDialog = null; QueueEditingPause(); };
            UpdateEditingPause();
            var origin = owner == null ? Windows.Cursor() : owner.Position;
            var area = Glass.Screen(origin).WorkingArea;
            dialog.Height = Math.Min(dialog.Height, Math.Max(168, area.Height / dialog.Scale - 12));
            ShowWindow(dialog, new ScreenPoint(origin.X + 14, origin.Y + 20));
            Glass.Animate((FrameworkElement)dialog.Content, true);
        }

        public void ShowDiagnostics(GlassWindow owner, DiagnosticsWindow.ViewState initial = null)
        {
            if (diagnosticsWindow != null) { diagnosticsWindow.Activate(); return; }
            var previous = new ForegroundReturn();
            var taskPanel = owner as TaskPanel;
            diagnosticsWindow = new DiagnosticsWindow(owner, runJournal, AlwaysOnTop,
                taskPanel == null ? 0 : taskPanel.Task.JournalId, initial);
            diagnosticsWindow.Closed += (sender, args) =>
            {
                diagnosticsWindow = null;
                previous.Dispose();
            };
            if (initial == null) diagnosticsWindow.Show();
            else
            {
                diagnosticsWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                ShowWindow(diagnosticsWindow, initial.Position);
            }
        }

        internal void ShowTaskGroups(GlassWindow owner)
        {
            if (disposed || exiting) return;
            if (taskGroupsWindow != null) { taskGroupsWindow.Activate(); return; }
            var foreground = new ForegroundReturn();
            var opened = new TaskGroupsWindow(this, foreground.Dispose);
            taskGroupsWindow = opened;
            opened.Closed += (sender, args) =>
            {
                if (taskGroupsWindow == opened) taskGroupsWindow = null;
                foreground.Dispose();
            };
            var origin = owner == null ? Windows.Cursor() : owner.Position;
            var area = Glass.Screen(origin).WorkingArea;
            opened.Height = Math.Min(opened.Height, Math.Max(325, area.Height / opened.Scale - 14));
            ShowWindow(opened, new ScreenPoint(origin.X + 14, origin.Y + 16));
        }

        private void ShowFirstGuide()
        {
            if (!preferences.TutorialSeen && !exiting && !disposed) ShowGuide(null, true);
        }

        public void ShowGuide(GlassWindow owner, bool first)
        {
            if (guide != null) { guide.RaiseWithoutFocus(); return; }
            var dialog = new GuideWindow(this, owner);
            guide = dialog;
            dialog.Closed += (sender, args) =>
            {
                guide = null;
                if (!first || exiting) return;
                preferences.TutorialSeen = true;
                var error = SaveSettings();
                if (error != null) Report(error, true);
            };
            var area = Glass.Screen(Windows.Cursor()).WorkingArea;
            var origin = owner == null ? new ScreenPoint(area.Left + (area.Width - 362) / 2, area.Top + (area.Height - 321) / 2) :
                new ScreenPoint(owner.Position.X + 16, owner.Position.Y + 25);
            dialog.ProtectFocus(true);
            ShowWindow(dialog, origin);
        }

        private AppSettings ReadSettings()
        {
            try
            {
                bool recovered;
                var settings = LayoutFile.ReadSessionSettings(settingsPath, out recovered);
                if (recovered) startupSettingsNotice = "当前设置无法读取，已恢复上一份设置。";
                return settings;
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                startupSettingsNotice = "无法读取设置，已载入默认设置。";
                return new AppSettings();
            }
        }

        private string SaveSettings()
        {
            settingsSaveTimer.Stop();
            try
            {
                Directory.CreateDirectory(dataRoot);
                LayoutFile.WriteSession(settingsPath, preferences);
                return null;
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                return "设置保存失败。" + error.Message;
            }
        }

        public string ChangePauseOthers(bool enabled)
        {
            preferences.PauseOthersWhileEditing = enabled;
            UpdateEditingPause();
            return SaveSettings();
        }

        public string ChangeSystemInactivityPause(bool enabled)
        {
            var error = UpdateSystemMonitoring(enabled);
            if (error != null) return error;
            preferences.PauseOnSystemInactivity = enabled;
            return SaveSettings();
        }

        public string ChangeRepeatClickSuggestions(bool enabled)
        {
            ClearRepeatPause();
            ClearRememberedRepeatPause();
            var error = ObserveRepeatedClicks(enabled);
            if (error == null)
            {
                preferences.RepeatClickSuggestions = enabled;
                error = SaveSettings();
            }
            RefreshRepeatSuggestionControls(false);
            return error;
        }

        private string ObserveRepeatedClicks(bool enabled)
        {
            if (!enabled)
            {
                ClearRecentRepeats();
                DetachRepeatClickWatch();
                repeatCooldowns.Clear();
                StopRepeatTrial(RunEnd.Hidden);
                if (repeatSuggestion != null && repeatSuggestion.AwaitingChoice) repeatSuggestion.Close();
                return null;
            }
            if (RepeatClickSuggestions) return null;
            var watcher = new MousePressWatch(app.Dispatcher, CaptureRepeatClick, PublishRepeatClick,
                CanObserveRepeatClicks, RepeatWindowFilter());
            if (!watcher.Available) return "无法启用鼠标事件监听。";
            watcher.SetSlowCadence(preferences.SlowRepeatCadence);
            repeatClickWatch = watcher;
            return null;
        }

        private bool CanObserveRepeatClicks()
        {
            return !RepeatInterfaceBusy() && CanKeepRepeatSuggestion();
        }

        private bool RepeatInterfaceBusy()
        {
            return tracking != null || drawingLocator || settingsDialog != null || profileBrowser != null || repeatSuggestionsDialog != null;
        }

        private bool CanKeepRepeatSuggestion()
        {
            if (disposed || exiting || inactiveSystem != SystemInactivity.None) return false;
            if (repeatSuggestionsPausedUntil == 0) return true;
            if (clock.ElapsedMilliseconds < repeatSuggestionsPausedUntil) return false;
            repeatSuggestionsPausedUntil = 0;
            return true;
        }

        private RepeatClickOffer.CapturedPattern CaptureRepeatClick(RepeatClickPattern pattern)
        {
            if (!RepeatClickSuggestions || !CanObserveRepeatClicks()) return null;
            var window = Windows.Root(pattern.Foreground);
            if (window == IntPtr.Zero || SkipRepeatCandidate(window) || OutputAlreadyUsing(window)) return null;
            return RepeatClickOffer.CapturePattern(pattern, window);
        }

        private void PublishRepeatClick(RepeatClickOffer.CapturedPattern captured, bool departed)
        {
            if (!RepeatClickSuggestions || !CanKeepRepeatSuggestion()) return;
            var observed = captured.Observed;
            var window = observed.Window;
            if (observed.IsCurrent && (SkipRepeatCandidate(window) || OutputAlreadyUsing(window))) return;
            var offer = RepeatClickOffer.Build(captured);
            var historyOnly = departed || RepeatInterfaceBusy() || !offer.CanRun;
            var now = clock.ElapsedMilliseconds;
            var remembered = RememberRecentRepeat(offer, now, historyOnly);
            if (historyOnly || TrayOnlyRepeatSuggestions || repeatHistory != null ||
                repeatSuggestion != null && (repeatSuggestion.TargetWindow == window || !repeatSuggestion.Replaceable) ||
                ShowRepeatOffer(remembered))
                repeatCooldowns.Delay(window, offer.Handle.Life, now + RepeatSuggestionDelay);
            else
            {
                remembered.TrayNotice = true;
                UpdateRepeatNotice();
            }
        }

        private bool OutputAlreadyUsing(IntPtr window)
        {
            if ((repeatTrial != null && repeatTrialTarget == window && repeatTrial.State.HasSession) ||
                (draftTrial != null && draftTrial.State.HasSession && draftTask != null &&
                    draftTask.Target != null && draftTask.Target.ObservesWindow(window) && draftTask.Target.Window == window))
                return true;
            foreach (var task in tasks)
            {
                var target = task.RunningTarget;
                if (target != null && target.ObservesWindow(window) && task.Worker.State.HasSession && target.Window == window)
                    return true;
            }
            return false;
        }

        private bool EnsureRepeatHandback(RepeatSuggestionWindow prompt)
        {
            if (repeatHandbackWatch != null && repeatHandbackWatch.Available) return true;
            var watch = new MousePressWatch(HandBackToPointer);
            if (!watch.Available)
            {
                prompt.Status("鼠标接回暂不可用", true);
                return false;
            }
            repeatHandbackWatch = watch;
            return true;
        }

        private bool HandBackToPointer(ScreenPoint point)
        {
            var foreground = Windows.Root(Windows.CurrentForeground());
            if (foreground == IntPtr.Zero) return false;
            var hitChecked = false;
            var handedBack = false;
            foreach (var worker in repeatHandbacks)
            {
                if (!worker.CanHandBackAt(foreground)) continue;
                if (!hitChecked && Windows.RootAt(point) != foreground) return false;
                hitChecked = true;
                handedBack |= worker.HandBackAt(foreground);
            }
            if (handedBack)
            {
                uint process;
                var thread = Windows.Thread(foreground, out process);
                if (thread != 0) repeatCooldowns.Delay(foreground, Windows.ObserveWindow(foreground, process, thread),
                    clock.ElapsedMilliseconds + 15000);
            }
            return handedBack;
        }

        private void ReleaseRepeatHandback(RepeatWorker worker)
        {
            if (!repeatHandbacks.Remove(worker) || repeatHandbacks.Count != 0) return;
            repeatHandbackWatch.Dispose();
            repeatHandbackWatch = null;
        }

        private void AcceptRepeatOffer(RepeatSuggestionWindow prompt, RepeatSuggestionChoice choice)
        {
            if (repeatSuggestion != prompt || !prompt.CanAcceptChoice || exiting || disposed) return;
            var oneStep = choice == RepeatSuggestionChoice.TrialStep;
            var offer = oneStep ? prompt.SelectedScriptStepOffer() : prompt.SelectedOffer;
            if (offer == null) return;
            if (choice == RepeatSuggestionChoice.Ignore)
            {
                ForgetRecentRepeat(repeatSuggestionEntry);
                repeatCooldowns.Delay(offer.Handle.Window, offer.Handle.Life, clock.ElapsedMilliseconds + RepeatSuggestionDelay);
                prompt.Close();
                return;
            }
            var targetCurrent = offer.Handle.IsCurrent;
            if (choice != RepeatSuggestionChoice.Add && !targetCurrent)
            {
                prompt.Status("原窗口已关闭", true);
                return;
            }
            if (choice == RepeatSuggestionChoice.PauseWindow)
            {
                var paused = PauseRepeatWindow(offer);
                if (paused == null) prompt.Status("原窗口已关闭", true);
                else
                {
                    ForgetRecentRepeat(repeatSuggestionEntry);
                    prompt.ShowWindowPaused(() => ResumeRepeatWindow(paused), CanPauseRepeatApplication(paused.Target.Image) ?
                        (Func<string>)(() => PauseRepeatApplication(prompt, paused)) : null);
                }
                return;
            }
            var output = choice != RepeatSuggestionChoice.Add;
            if (output && !prompt.RefreshPlacement()) return;
            if (output && !offer.CanRun)
            {
                prompt.Status("目标窗口或点击位置已改变", true);
                return;
            }
            if (output && (OutputAlreadyUsing(offer.Handle.Window) || inactiveSystem != SystemInactivity.None ||
                retiring.Any(worker => worker.State.HasSession) || draftTrial != null && draftTrial.State.HasSession))
            {
                prompt.Status("现有输出正在使用该窗口或结束中", true);
                return;
            }
            if (choice == RepeatSuggestionChoice.Trial || oneStep)
            {
                StartRepeatTrial(prompt, offer, oneStep);
                return;
            }
            if (tasks.Count >= LayoutFile.MaxJobs)
            {
                prompt.Status("任务已满", true);
                return;
            }
            if (output && !EnsureRepeatHandback(prompt)) return;

            var before = tasks.Count;
            var color = AvailableTaskColors()[0];
            var task = MakeTask(prompt.CreateSelectedJob(color), before, useSavedPosition: false);
            task.Target = targetCurrent ? offer.Binding : null;
            ForgetRecentRepeat(repeatSuggestionEntry);
            if (historyReview == prompt) CloseRepeatHistory();
            if (removedTask != null && removedTask.Color == color) ForgetRemoval();
            ArrangeJoinedTasks(before);
            RefreshAfterJoin();
            if (!output)
            {
                prompt.Close();
                if (hidden) ShowOrbs();
                OpenEditor(task, null, autoRecognize: false);
                return;
            }

            StartTakeover(task, offer, prompt);
        }

        private void StartRepeatTrial(RepeatSuggestionWindow prompt, RepeatClickOffer offer, bool oneStep)
        {
            if (!EnsureRepeatHandback(prompt)) return;
            prompt.StopPointPreview();
            var worker = new RepeatWorker();
            var interval = offer.Pattern.Interval;
            var timeout = (interval + 999) / 1000 + 3;
            var record = runJournal.Create(++journalTaskSequence, "点击建议", profileName, RunSource.SuggestionTrial,
                interval, 0, 1, worker);
            repeatHandbacks.Add(worker);
            if (!worker.Start(offer.Binding, offer.Sequence, interval, 0, 1, Stopwatch.GetTimestamp(),
                runSeconds: timeout, foregroundOnly: true, lostWindowSeconds: 2, onCompleted: outcome =>
                {
                    record.Finish(outcome);
                    if (app.Dispatcher.HasShutdownStarted) return;
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        ReleaseRepeatHandback(worker);
                        if (repeatTrial == worker)
                        {
                            repeatTrial = null;
                            repeatTrialTarget = IntPtr.Zero;
                        }
                        retiring.Remove(worker);
                        if (repeatSuggestion == prompt && prompt.IsVisible) prompt.ShowTrialFinished(outcome);
                    }));
                }, pointerHandback: true, foregroundNotifications: foregroundHook != IntPtr.Zero))
            {
                ReleaseRepeatHandback(worker);
                prompt.Status("试跑无法启动", true);
                return;
            }
            repeatTrial = worker;
            repeatTrialTarget = offer.Handle.Window;
            runJournal.Track(record);
            prompt.ShowRunning(worker, () => StopRepeatTrial(RunEnd.Manual), oneStep);
        }

        private void StopRepeatTrial(RunEnd reason)
        {
            var worker = repeatTrial;
            if (worker == null || !worker.State.HasSession) return;
            worker.Stop(reason);
            if (!retiring.Contains(worker)) retiring.Add(worker);
        }

        private string UpdateSystemMonitoring(bool enabled)
        {
            if (systemMonitoring == enabled) return null;
            if (enabled)
            {
                try
                {
                    SystemEvents.SessionSwitch += SystemSessionChanged;
                    SystemEvents.PowerModeChanged += PowerModeChanged;
                }
                catch (Exception error)
                {
                    if (!IsConfigError(error)) throw;
                    SystemEvents.SessionSwitch -= SystemSessionChanged;
                    return "无法监听 Windows 会话。" + error.Message;
                }
            }
            else
            {
                SystemEvents.SessionSwitch -= SystemSessionChanged;
                SystemEvents.PowerModeChanged -= PowerModeChanged;
                inactiveSystem = SystemInactivity.None;
                foreach (var task in tasks) task.Worker.SetSystemPause(false);
            }
            systemMonitoring = enabled;
            return null;
        }

        private void SystemSessionChanged(object sender, SessionSwitchEventArgs args)
        {
            switch (args.Reason)
            {
                case SessionSwitchReason.SessionLock: QueueSystemInactivity(SystemInactivity.Locked, true); break;
                case SessionSwitchReason.SessionUnlock: QueueSystemInactivity(SystemInactivity.Locked, false); break;
                case SessionSwitchReason.ConsoleDisconnect:
                case SessionSwitchReason.RemoteDisconnect: QueueSystemInactivity(SystemInactivity.Disconnected, true); break;
                case SessionSwitchReason.ConsoleConnect:
                case SessionSwitchReason.RemoteConnect: QueueSystemInactivity(SystemInactivity.Disconnected, false); break;
            }
        }

        private void PowerModeChanged(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Suspend) QueueSystemInactivity(SystemInactivity.Sleeping, true);
            else if (args.Mode == PowerModes.Resume) QueueSystemInactivity(SystemInactivity.Sleeping, false);
        }

        private void QueueSystemInactivity(SystemInactivity policy, bool paused)
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (systemMonitoring && !disposed && !exiting) ApplySystemInactivity(policy, paused);
            }));
        }

        private void ApplySystemInactivity(SystemInactivity policy, bool paused)
        {
            var wasInactive = inactiveSystem != SystemInactivity.None;
            if (paused) inactiveSystem |= policy;
            else inactiveSystem &= ~policy;
            var inactive = inactiveSystem != SystemInactivity.None;
            if (wasInactive == inactive) return;
            if (inactive)
            {
                ClearRecentRepeats();
                StopDraftTrial(draftTrial, RunEnd.SystemSuspended);
                StopRepeatTrial(RunEnd.SystemSuspended);
                if (repeatSuggestion != null && repeatSuggestion.AwaitingChoice) repeatSuggestion.Close();
            }
            foreach (var task in tasks) task.Worker.SetSystemPause(inactive);
            RefreshLabels();
            QueueOutlineLayout();
        }

        private void SessionEnding(object sender, SessionEndingCancelEventArgs args)
        {
            StopAll(RunEnd.SystemSuspended);
            RememberCurrentLayout();
        }

        public string ChangeShowClickCounts(bool enabled)
        {
            preferences.ShowClickCounts = enabled;
            if (repeatSuggestion != null) repeatSuggestion.SetShowClickCounts(enabled);
            trayRefresh = -1000;
            RefreshLabels();
            return SaveSettings();
        }

        public string ChangeIntervalDisplay(bool asRate)
        {
            preferences.IntervalAsRate = asRate;
            if (panel != null) panel.RefreshIntervalDisplay();
            return SaveSettings();
        }

        public string ChangeInterfaceSounds(bool enabled)
        {
            preferences.InterfaceSounds = enabled;
            UiSounds.Configure(enabled, InterfaceSoundVolume);
            if (enabled) UiSounds.Click();
            return SaveSettings();
        }

        public void ChangeInterfaceSoundVolume(int volume)
        {
            volume = Math.Max(0, Math.Min(100, volume));
            if (InterfaceSoundVolume == volume) return;
            preferences.InterfaceSoundVolume = volume;
            UiSounds.Configure(InterfaceSounds, volume);
            settingsSaveTimer.Stop();
            settingsSaveTimer.Start();
        }

        public void ChangeOutlineStrength(int strength)
        {
            if (OutlineStrength == strength) return;
            preferences.OutlineStrength = strength;
            if (strength == 0) { ClearLocatorPreview(); ClearOutlines(); }
            else QueueOutlineLayout();
            if (!PointerDrag.InProgress) RefreshLabels();
            settingsSaveTimer.Stop();
            settingsSaveTimer.Start();
        }

        public string ChangeRememberPanelPosition(bool enabled)
        {
            preferences.RememberPanelPosition = enabled;
            return SaveSettings();
        }

        public string ChangeRestoreLayoutOnStart(bool enabled)
        {
            preferences.RestoreLayoutOnStart = enabled;
            return SaveSettings();
        }

        public string ChangeAlwaysOnTop(bool enabled)
        {
            preferences.AlwaysOnTop = enabled;
            foreach (var window in app.Windows.OfType<GlassWindow>().ToArray())
                window.Topmost = enabled;
            return SaveSettings();
        }

        public void SaveConfiguration(SettingsDialog owner)
        {
            OverlayInput.End(owner, true);
            try
            {
                var layout = CaptureLayout();
                var name = ChooseProfileName(owner);
                if (name == null) return;
                Directory.CreateDirectory(profilesRoot);
                LayoutFile.Write(ProfilePath(name), layout);
                profileName = name;
                owner.RefreshProfileName();
                try
                {
                    layoutSaver.WriteNow(CaptureSessionLayout());
                    owner.Notice("已保存「" + name + "」");
                }
                catch (Exception error)
                {
                    if (!IsConfigError(error)) throw;
                    owner.Notice("配置已保存。启动布局写入失败。" + error.Message, true);
                }
                UiSounds.Click();
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                owner.Notice(error.Message, true);
            }
        }

        public void OpenConfiguration(GlassWindow owner)
        {
            ShowConfiguration(owner, null);
        }

        private void ShowConfiguration(GlassWindow owner, ProfileDialog.ViewState restored)
        {
            OverlayInput.End(owner, true);
            if (profileTaskWindow != null) { profileTaskWindow.RaiseWithoutFocus(); return; }
            if (profileBrowser != null) { profileBrowser.RaiseWithoutFocus(); return; }
            try
            {
                var picker = new ProfileDialog(owner, false, ProfileNames(), profileName, DeleteProfile,
                    hasOutput: () => HasRunningJobs || PendingGroupStarts != 0 || (draftTrial != null && draftTrial.State.HasSession),
                    rename: RenameProfile, duplicate: profiles.Duplicate, export: profiles.Export,
                    canRestore: () => profiles.CanRestore, restore: profiles.RestoreRemoved,
                    preview: path => PreviewProfileTasks(path, null), hasJoined: () => CanUndoJoin,
                    undoJoined: UndoProfileJoin, restored: restored, previewCurrent: () => PreviewProfileTasks(null, null),
                    confirmSwitch: path =>
                    {
                        PreviewProfileTasks(path, null);
                        if (profileTaskWindow != null) profileTaskWindow.AskReplacement();
                    });
                picker.Topmost = AlwaysOnTop;
                profileBrowser = picker;
                picker.Closed += (sender, args) => { profileBrowser = null; QueueEditingPause(); };
                picker.ShowWithoutFocus(path => LoadConfiguration(owner, path));
                UpdateEditingPause();
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                ConfigurationNotice(owner, "打开配置失败。" + error.Message);
            }
        }

        private void LoadConfiguration(GlassWindow owner, string path)
        {
            ApplyConfiguration(owner, path, null);
        }

        private void ApplyConfiguration(GlassWindow owner, string path, SavedLayout inspected)
        {
            try
            {
                var import = Path.IsPathRooted(path);
                var layout = inspected ?? LayoutFile.Read(import ? path : ProfilePath(path));
                var name = import ? ImportProfile(path, layout) : path;
                Directory.CreateDirectory(dataRoot);
                layout.ProfileName = name;
                layout.View = null;
                profileName = name;
                var keyLoaded = LoadLayout(layout, false);
                try { layoutSaver.WriteNow(CaptureSessionLayout()); }
                catch (Exception error)
                {
                    if (!IsConfigError(error)) throw;
                    ConfigurationNotice(owner, "本次已切换配置。启动布局写入失败。" + error.Message);
                    return;
                }
                if (owner != null && settingsDialog == owner && owner.IsVisible) owner.Close();
                UiSounds.Click();
                if (!keyLoaded) tray.ShowBalloonTip(3500, "已切换配置", "配置内的快捷键不可用，可从悬浮球开始。", Forms.ToolTipIcon.Warning);
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                ConfigurationNotice(owner, "切换配置失败。" + error.Message);
            }
        }

        private void PreviewProfileTasks(string source, ProfileTaskWindow.ViewState restored)
        {
            var browser = profileBrowser;
            if (browser == null) return;
            if (profileTaskWindow != null) { profileTaskWindow.RaiseWithoutFocus(); return; }
            try
            {
                var current = source == null;
                var path = current ? null : Path.IsPathRooted(source) ? Path.GetFullPath(source) : ProfilePath(source);
                var layout = restored != null ? restored.Layout : current ? CaptureLayout() : LayoutFile.Read(path);
                var owner = browser.Owner as GlassWindow;
                ProfileTaskWindow preview = null;
                Action replace = null;
                if (!current) replace = () =>
                {
                    preview.Close();
                    browser.Close();
                    ApplyConfiguration(owner, source, layout);
                };
                preview = new ProfileTaskWindow(browser, layout, source ?? "当前任务", path, () => FreeTaskSlots, PlanJoin, selection =>
                {
                    var notice = JoinProfileTasks(selection);
                    preview.Close();
                    browser.Notice(notice);
                    return notice;
                }, selection =>
                {
                    var name = profiles.SaveSelection(preview.SaveTitle(), selection);
                    browser.AddStoredProfile(name);
                    return name;
                }, replace, restored, () => PendingGroupStarts);
                profileTaskWindow = preview;
                browser.SetPreviewOpen(true);
                preview.Closed += (sender, args) =>
                {
                    if (profileTaskWindow == preview) profileTaskWindow = null;
                    if (!hidden && !exiting && profileBrowser == browser) browser.SetPreviewOpen(false);
                };
                try { preview.ShowPreview(); }
                catch
                {
                    profileTaskWindow = null;
                    browser.SetPreviewOpen(false);
                    throw;
                }
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                browser.Notice("无法预览。" + error.Message, true);
            }
        }

        private string ImportProfile(string path, SavedLayout layout)
        {
            return profiles.Import(path, layout);
        }

        private int FreeTaskSlots { get { return LayoutFile.MaxJobs - tasks.Count; } }
        private bool CanUndoJoin { get { return latestJoined.Any(tasks.Contains); } }

        private int[] AvailableTaskColors()
        {
            return Enumerable.Range(0, LayoutFile.MaxJobs).Where(color => tasks.All(task => task.Color != color))
                .OrderBy(color => removedTask != null && color == removedTask.Color).ToArray();
        }


        private ProfileMergePlan PlanJoin(ProfileSelection selection)
        {
            return new ProfileMergePlan(selection, AvailableTaskColors(), tasks.Select(task => task.Name),
                key => key.SameKeys(shortcut) || key.SameKeys(emergencyKey) || IsOverlayKey(key) || IsAssigned(key),
                tasks.Select(task => task.GroupName).Where(group => group != null));
        }

        private string JoinProfileTasks(ProfileSelection selection)
        {
            var plan = PlanJoin(selection);
            if (!plan.Fits) throw new FormatException("只剩 " + plan.Available + " 个空位。");
            var before = tasks.Count;
            var joined = new List<ClickTask>(plan.Jobs.Length);
            var conflicts = plan.HotkeyConflicts;
            try
            {
                foreach (var job in plan.Jobs)
                {
                    var task = MakeTask(job, tasks.Count, useSavedPosition: false);
                    joined.Add(task);
                    if (task.Hotkey != null && !keySuspended)
                    {
                        task.HotkeyRegistered = RegisterAdditional(FirstTaskKeyId + task.Color, task.Hotkey);
                        if (!task.HotkeyRegistered)
                        {
                            task.Hotkey = null;
                            conflicts++;
                        }
                    }
                }
            }
            catch
            {
                foreach (var task in joined)
                {
                    ReleaseTaskShortcut(task);
                    tasks.Remove(task);
                    task.Orb.Close();
                }
                throw;
            }

            latestJoined = joined.ToArray();
            if (removedTask != null && joined.Any(task => task.Color == removedTask.Color)) ForgetRemoval();
            ArrangeJoinedTasks(before);
            RefreshAfterJoin();
            var message = "已加入 " + joined.Count + " 项";
            if (plan.Renamed > 0) message += " · " + plan.Renamed + " 项避开同名";
            if (plan.GroupsRenamed > 0) message += " · " + plan.GroupsRenamed + " 组避开同名";
            if (conflicts > 0) message += " · 清除 " + conflicts + " 个冲突快捷键";
            return message;
        }

        private void ArrangeJoinedTasks(int previousCount)
        {
            if (previousCount != 1 || tasks.Count <= 1) return;
            hubHome = tasks[0].Home;
            tasks[0].Home = NewHome(0);
        }

        private string UndoProfileJoin()
        {
            var joined = latestJoined.Where(tasks.Contains).ToArray();
            latestJoined = new ClickTask[0];
            if (joined.Length == 0) return "没有可撤销的加入记录";
            foreach (var task in joined)
            {
                if (draftTask == task) StopDraftTrial(draftTrial, RunEnd.ImportUndone);
                if (task.Worker.State.HasSession)
                {
                    task.Worker.Stop(RunEnd.ImportUndone);
                    retiring.Add(task.Worker);
                }
                tasks.Remove(task);
                ReleaseTaskShortcut(task);
                if (tracking == task) Arm(null);
                if (panel != null && panel.Task == task) CloseEditor(false);
                if (mergeAfterEditor == task) mergeAfterEditor = null;
                if (statusAnchor == task.Orb) statusAnchor = hub;
                CancelMotion(task.Orb);
                task.Orb.Close();
            }
            UpdateGroupStarts();
            if (tasks.Count <= 1)
            {
                expanded = false;
                if (tasks.Count == 1) tasks[0].Home = hubHome;
            }
            RefreshAfterJoin();
            return "已撤销加入 " + joined.Length + " 项";
        }

        private void RefreshAfterJoin()
        {
            FinishPacking();
            ArmHotkeyWatch();
            if (!hidden) ShowOrbs();
            if (tasks.Count == 0) CloseStatus();
            else SyncStatusTasks();
            RefreshLabels();
            QueueOutlineLayout();
            RememberCurrentLayout();
        }

        public async void ExportProfileLibrary(SettingsDialog owner)
        {
            if (ProfileLibraryBusy) return;
            OverlayInput.End(owner, true);
            try
            {
                var picker = new SaveFileDialog
                {
                    Title = "备份配置库", FileName = "ArcGlow-配置库.zip", DefaultExt = ".zip", AddExtension = true,
                    OverwritePrompt = true, Filter = "完整配置库 (*.zip)|*.zip|便携配置库 (*.zip)|*.zip"
                };
                using (new ForegroundReturn()) if (picker.ShowDialog(owner) != true) return;
                var path = picker.FileName;
                var portable = picker.FilterIndex == 2;
                await RunProfileLibraryOperation(owner, () =>
                    Tuple.Create("已备份 " + ProfileArchive.Export(profiles, path, portable) + " 份配置", false), true);
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                owner.Notice("备份配置库失败。" + error.Message, true);
            }
        }

        public async void RestoreProfileLibrary(SettingsDialog owner)
        {
            if (ProfileLibraryBusy) return;
            OverlayInput.End(owner, true);
            try
            {
                var picker = new OpenFileDialog { Title = "恢复配置库", Filter = "弧光配置库 (*.zip)|*.zip" };
                using (new ForegroundReturn()) if (picker.ShowDialog(owner) != true) return;
                var path = picker.FileName;
                await RunProfileLibraryOperation(owner, () =>
                {
                    var result = ProfileArchive.Restore(profiles, path);
                    var message = "已恢复 " + result.Restored + " 份 · 相同的配置 " + result.Existing + " 份";
                    return Tuple.Create(result.Error == null ? message : message + "。" + result.Error, result.Error != null);
                }, false);
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                owner.Notice("恢复配置库失败。" + error.Message, true);
            }
        }

        internal async Task RunProfileLibraryOperation(SettingsDialog owner, Func<Tuple<string, bool>> work, bool backup)
        {
            if (ProfileLibraryBusy) return;
            ProfileLibraryBusy = true;
            owner.RefreshProfileLibraryControls();
            owner.Notice(backup ? "正在备份配置库…" : "正在恢复配置库…");
            try
            {
                var result = await Task.Run(work);
                (settingsDialog ?? owner).Notice(result.Item1, result.Item2);
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                (settingsDialog ?? owner).Notice((backup ? "备份配置库失败。" : "恢复配置库失败。") + error.Message, true);
            }
            finally
            {
                ProfileLibraryBusy = false;
                owner.RefreshProfileLibraryControls();
                if (settingsDialog != null && settingsDialog != owner) settingsDialog.RefreshProfileLibraryControls();
            }
        }

        public void ExportSource(SettingsDialog owner)
        {
            OverlayInput.End(owner, true);
            try
            {
                var version = typeof(Workbench).Assembly.GetName().Version.ToString(3);
                var picker = new Microsoft.Win32.SaveFileDialog { Title = "导出源码", FileName = "ArcGlow-Source-v" + version + ".zip",
                    Filter = "ZIP 压缩包 (*.zip)|*.zip", DefaultExt = ".zip", AddExtension = true, OverwritePrompt = true };
                using (new ForegroundReturn()) if (picker.ShowDialog(owner) != true) return;
                WriteSourceArchive(picker.FileName);
                owner.Notice("已导出源码");
                UiSounds.Click();
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                owner.Notice("导出失败。" + error.Message, true);
            }
        }

        private static void WriteSourceArchive(string path)
        {
            using (var source = typeof(Workbench).Assembly.GetManifestResourceStream("ArcGlow.Source.zip"))
            {
                if (source == null) throw new InvalidOperationException("这个构建未包含源码包。");
                LayoutFile.WriteAtomically(path, temporary =>
                {
                    using (var destination = File.Create(temporary)) source.CopyTo(destination);
                });
            }
        }

        private void ConfigurationNotice(GlassWindow owner, string text)
        {
            var settings = owner as SettingsDialog;
            if (settings != null && settings.IsVisible) settings.Notice(text, true);
            else Report(text, true);
        }

        private string[] ProfileNames()
        {
            return profiles.Names();
        }

        private string ChooseProfileName(SettingsDialog owner)
        {
            SuspendShortcut();
            try
            {
                var picker = new ProfileDialog(owner, true, ProfileNames(), profileName);
                picker.Topmost = AlwaysOnTop;
                using (new ForegroundReturn()) return picker.ShowDialog() == true ? picker.Value : null;
            }
            finally { ResumeShortcut(); }
        }

        private string ProfilePath(string name)
        {
            return profiles.FilePath(name);
        }

        private void DeleteProfile(string name)
        {
            profiles.Remove(name);
            if (!String.Equals(profileName, name, StringComparison.OrdinalIgnoreCase)) return;
            profileName = null;
            if (settingsDialog != null) settingsDialog.RefreshProfileName();
            ScheduleLayoutSave();
        }

        private string RenameProfile(string name, string replacement)
        {
            var renamed = profiles.Rename(name, replacement);
            if (!String.Equals(profileName, name, StringComparison.OrdinalIgnoreCase)) return renamed;
            profileName = renamed;
            if (settingsDialog != null) settingsDialog.RefreshProfileName();
            ScheduleLayoutSave();
            return renamed;
        }

        private bool LoadLayout(SavedLayout layout, bool restoreView)
        {
            CancelGroupStarts();
            ClearRecentRepeats();
            if (taskGroupsWindow != null) taskGroupsWindow.Close();
            StopDraftTrial(draftTrial, RunEnd.LayoutChanged);
            StopRepeatTrial(RunEnd.LayoutChanged);
            if (repeatSuggestion != null && (repeatSuggestion.AwaitingChoice || repeatSuggestion.IsTrial)) repeatSuggestion.Close();
            latestJoined = new ClickTask[0];
            ReleaseExtraShortcuts();
            CloseEditor(false); CloseStatus(); ForgetRemoval(); ClearOutlines();
            Arm(null); motions.Clear(); expanded = false; packing = false; mergeAfterEditor = null;
            foreach (var task in tasks)
            {
                if (task.Worker.State.HasSession)
                {
                    task.Worker.Stop(RunEnd.LayoutChanged);
                    retiring.Add(task.Worker);
                }
                task.Orb.Close();
            }
            tasks.Clear(); hub.Hide();
            var key = layout.CompiledShortcut;
            var keyLoaded = UseShortcut(key != null && key.Text == layout.Shortcut ? key : Shortcut.Parse(layout.Shortcut));
            if (layout.HubLeft.HasValue && layout.HubTop.HasValue)
                hubHome = ClampAt(new ScreenPoint(layout.HubLeft.Value, layout.HubTop.Value), 160, 118, hub.Scale);
            statusHome = layout.OutputLeft.HasValue && layout.OutputTop.HasValue
                ? (ScreenPoint?)new ScreenPoint(layout.OutputLeft.Value, layout.OutputTop.Value) : null;
            foreach (var saved in layout.Jobs) MakeTask(saved, tasks.Count, useSavedPosition: !layout.Portable);
            if (!keySuspended) RegisterExtraShortcuts();
            ArmHotkeyWatch();
            var view = restoreView ? layout.View : null;
            if (restoreView && ProfileDialog.ValidName(layout.ProfileName) && File.Exists(ProfilePath(layout.ProfileName)))
                profileName = layout.ProfileName;
            expanded = view != null && view.Expanded && tasks.Count > 1;
            ShowOrbs();
            if (view != null)
            {
                var position = view.PanelLeft.HasValue && view.PanelTop.HasValue
                    ? (ScreenPoint?)new ScreenPoint(view.PanelLeft.Value, view.PanelTop.Value) : null;
                var editor = tasks.FirstOrDefault(task => task.Color == view.EditorColor);
                if (editor != null) ShowEditor(editor, position);
                else if (view.OutputOpen && tasks.Count > 0)
                {
                    var anchor = tasks.FirstOrDefault(task => task.Color == view.OutputAnchorColor);
                    OpenStatus(anchor == null ? hub : anchor.Orb, position);
                }
            }
            return keyLoaded;
        }

        private SavedLayout CaptureLayout()
        {
            return new SavedLayout { Version = 1, Shortcut = shortcut.Text, CompiledShortcut = shortcut, HubLeft = hubHome.X, HubTop = hubHome.Y,
                OutputLeft = statusHome.HasValue ? (int?)statusHome.Value.X : null,
                OutputTop = statusHome.HasValue ? (int?)statusHome.Value.Y : null,
                Jobs = tasks.Select(task => task.Snapshot(false)).ToList() };
        }

        private SavedLayout CaptureSessionLayout()
        {
            var layout = CaptureLayout();
            var editor = hidden ? hiddenEditor : panel == null ? null : panel.Task;
            var outputAnchor = hidden ? hiddenStatusAnchor : statusAnchor;
            var position = hidden ? hiddenEditorPosition ?? hiddenStatusPosition :
                panel != null ? panel.Position : status == null ? (ScreenPoint?)null : status.Position;
            var anchorTask = tasks.FirstOrDefault(task => task.Orb == outputAnchor);
            layout.ProfileName = profileName;
            layout.View = new SavedView { Expanded = hidden ? hiddenWasExpanded : expanded,
                EditorColor = editor == null ? (int?)null : editor.Color, OutputOpen = outputAnchor != null,
                OutputAnchorColor = anchorTask == null ? (int?)null : anchorTask.Color,
                PanelLeft = position.HasValue ? (int?)position.Value.X : null,
                PanelTop = position.HasValue ? (int?)position.Value.Y : null };
            return layout;
        }

        private void RememberCurrentLayout()
        {
            layoutSaveTimer.Stop();
            if (!rememberChanges) return;
            try
            {
                layoutSaver.WriteNow(CaptureSessionLayout());
                ReportLayoutSave(null);
            }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                ReportLayoutSave(error);
            }
        }

        private void EnqueueLayoutSave()
        {
            layoutSaveTimer.Stop();
            if (!rememberChanges) return;
            try { layoutSaver.Enqueue(CaptureSessionLayout()); }
            catch (Exception error)
            {
                if (!IsConfigError(error)) throw;
                ReportLayoutSave(error);
            }
        }

        private void ReportLayoutSave(Exception error)
        {
            if (error == null) { lastLayoutError = null; return; }
            if (lastLayoutError == error.Message) return;
            lastLayoutError = error.Message;
            Report("自动保存布局失败。" + error.Message, true);
        }

        public void ScheduleLayoutSave()
        {
            if (!rememberChanges || disposed || exiting) return;
            layoutSaveTimer.Stop();
            layoutSaveTimer.Start();
        }

        internal static bool IsConfigError(Exception error)
        {
            return LayoutFile.IsConfigProblem(error);
        }

        private void Report(string message, bool important = false)
        {
            if (panel == null) { if (important) tray.ShowBalloonTip(3500, Brand, message, Forms.ToolTipIcon.Warning); return; }
            panel.Refresh();
            panel.ShowMessage(message, important);
        }

        private void Tick()
        {
            // While a pointer is captured, preview changes are handled by the locator timer.
            if (PointerDrag.InProgress) return;
            var now = clock.ElapsedMilliseconds;
            retiring.RemoveAll(worker => !worker.State.HasSession);
            if (now - lastLabels >= 125)
            {
                lastLabels = now;
                if (foregroundHook == IntPtr.Zero && !keySuspended) ObserveForeground();
                if (panel != null || status != null)
                {
                    var fullscreen = ForegroundFullscreen() != IntPtr.Zero;
                    if (panel != null) panel.FullscreenOverlay = fullscreen;
                    if (status != null) status.FullscreenOverlay = fullscreen;
                }
                RefreshLabels();
            }
            if (outlineDirty || movedOutlines.Count != 0) RefreshPendingOutlines();
            else if (outlines.Count != 0 || locator != null)
            {
                var interval = surfaceHook == IntPtr.Zero || foregroundHook == IntPtr.Zero || lifecycleHook == IntPtr.Zero ?
                    OutlineFallbackMs : OutlineWatchdogMs;
                if (now - lastOutlineLayout >= interval) RefreshOutlineLayout();
            }
            if (packing || !expanded || tasks.Count < 2 || panel != null) return;
            if (mergeAt != 0)
            {
                if (now >= mergeAt) Collapse();
                return;
            }
            if (keySuspended || settingsDialog != null || profileBrowser != null || tasks.Any(task => task.Orb.IsMouseOver || task.Orb.IsMouseCaptureWithin ||
                task.Orb.ContextMenu.IsOpen) || (status != null && (status.IsMouseOver || status.IsMouseCaptureWithin)))
                lastInteraction = now;
            if (now - lastInteraction >= (status == null ? OrbsOnlyIdle : ProcessPanelIdle)) Collapse();
        }

        private void RecoverIdleTargets()
        {
            if (PointerDrag.InProgress || hidden || disposed || exiting) return;
            var restored = false;
            foreach (var task in tasks)
            {
                var target = task.Target;
                if (target == null || !target.CanRecover || task.Worker.State.HasSession || target.Window != IntPtr.Zero) continue;
                if (target.Resolve() != null) restored = true;
            }
            if (restored) ScheduleLayoutSave();
            RefreshLabels();
        }

        private void TargetWindowChanged(IntPtr window, bool title = false, bool visibility = false, bool retired = false)
        {
            if (window == IntPtr.Zero || disposed || exiting || (hidden && !title)) return;
            var affected = false;
            foreach (var task in tasks)
            {
                affected |= MatchTargetChange(task.Target, window, title, visibility, retired);
                if (task.RunningTarget != task.Target)
                    affected |= MatchTargetChange(task.RunningTarget, window, title, visibility, retired);
            }
            if (!affected) return;
            if (title) UpdateTakeoverTarget(renamedWindow: window);
            QueueLabelRefresh();
        }

        private static bool MatchTargetChange(TargetBinding target, IntPtr window, bool title, bool visibility, bool retired)
        {
            if (target == null || !target.ObservesWindow(window, retired) || (visibility && !target.NeedsVisibilityCheck)) return false;
            if (title) target.InvalidateName();
            return true;
        }

        private void QueueLabelRefresh()
        {
            if (hidden || disposed || exiting || labelsQueued) return;
            labelsQueued = true;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                labelsQueued = false;
                if (!hidden && !disposed && !exiting) RefreshLabels();
            }));
        }

        private void Touch()
        {
            lastInteraction = clock.ElapsedMilliseconds;
            mergeAt = 0;
        }

        private void SetRendering(bool enabled)
        {
            if (rendering == enabled) return;
            rendering = enabled;
            lastFrame = TimeSpan.MinValue;
            if (enabled) CompositionTarget.Rendering += RenderFrame;
            else CompositionTarget.Rendering -= RenderFrame;
        }

        private void RenderFrame(object sender, EventArgs args)
        {
            var frame = ((RenderingEventArgs)args).RenderingTime;
            if (frame == lastFrame) return;
            lastFrame = frame;
            var now = clock.Elapsed.TotalMilliseconds;
            movedThisFrame.Clear();
            finishedThisFrame.Clear();
            for (var i = motions.Count - 1; i >= 0; i--)
            {
                var motion = motions[i];
                var portion = Math.Min(1, (now - motion.Started) / motion.Duration);
                var move = portion * portion * (3 - 2 * portion);
                var point = new ScreenPoint(motion.From.X + (int)Math.Round((motion.To.X - motion.From.X) * move),
                    motion.From.Y + (int)Math.Round((motion.To.Y - motion.From.Y) * move));
                if (point.X != motion.Last.X || point.Y != motion.Last.Y)
                {
                    motion.Last = point;
                    movedThisFrame.Add(motion);
                }
                if (motion.Visual != null) motion.Visual(portion);
                if (portion < 1) continue;
                motions.RemoveAt(i);
                if (motion.Done != null) finishedThisFrame.Add(motion.Done);
            }
            MoveAnimationWindows();
            foreach (var finished in finishedThisFrame) finished();
            if (motions.Count == 0) SetRendering(false);
        }

        private void MoveAnimationWindows()
        {
            if (movedThisFrame.Count > 1)
            {
                var batch = Windows.BeginDeferWindowPos(movedThisFrame.Count);
                foreach (var motion in movedThisFrame)
                {
                    if (batch == IntPtr.Zero) break;
                    batch = Windows.DeferWindowPos(batch, motion.Window.Hwnd, IntPtr.Zero, motion.Last.X,
                        motion.Last.Y, 0, 0, Windows.KeepOrder | 1);
                }
                if (batch != IntPtr.Zero && Windows.EndDeferWindowPos(batch)) return;
            }
            foreach (var motion in movedThisFrame) motion.Window.Move(motion.Last, false);
        }

        private void QueueOutlineLayout()
        {
            outlineDirty = true;
            movedOutlines.Clear();
            ScheduleOutlineRefresh();
        }

        private void QueueOutlineMovement(IntPtr window)
        {
            if (hidden || disposed) return;
            var markerTarget = locatorTask == null ? null : locatorTask.Target;
            if (!outlines.ContainsKey(window) && (markerTarget == null || !markerTarget.ObservesWindow(window))) return;
            if (!outlineDirty) movedOutlines.Add(window);
            ScheduleOutlineRefresh();
        }

        private void ScheduleOutlineRefresh()
        {
            if (hidden || disposed || outlineQueued || PointerDrag.InProgress) return;
            outlineQueued = true;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                outlineQueued = false;
                if (!hidden && !disposed && !PointerDrag.InProgress) RefreshPendingOutlines();
            }));
        }

        private void RefreshPendingOutlines()
        {
            if (outlineDirty)
            {
                RefreshOutlineLayout();
                return;
            }
            if (movedOutlines.Count == 0) return;
            outlineMoves.Clear();
            outlineMoves.AddRange(movedOutlines);
            movedOutlines.Clear();
            var markerTarget = locatorTask == null ? null : locatorTask.Target;
            var strength = OutlineStrength;
            foreach (var window in outlineMoves)
            {
                if (markerTarget != null && markerTarget.ObservesWindow(window)) MoveLocator();
                WindowOutline outline;
                List<int> colors;
                if (outlines.TryGetValue(window, out outline) && outlineGroups.TryGetValue(window, out colors))
                    outline.Layout(colors, strength);
            }
        }

        private void RefreshOutlineLayout()
        {
            outlineDirty = false;
            movedOutlines.Clear();
            lastOutlineLayout = clock.ElapsedMilliseconds;
            MoveLocator();
            UpdateOutlines();
        }

        private void RefreshLabels()
        {
            if (taskGroupsWindow != null) taskGroupsWindow.Refresh();
            if (repeatSuggestion != null) repeatSuggestion.SetWorkspaceFull(tasks.Count >= LayoutFile.MaxJobs);
            var outputEdge = statusEdge;
            activeColors.Clear();
            var showCounts = ShowClickCounts;
            var showHub = hub.IsVisible;
            var groupRunning = false;
            var anyIdle = false;
            var anySession = false;
            var recoveryPending = false;
            var strength = OutlineStrength;
            var outlineChanged = false;
            long total = 0;
            for (var i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i]; var state = task.Worker.State;
                groupRunning |= state.Running || state.PausedForEditing || state.PausedForSystem;
                anyIdle |= !state.HasSession && !task.SkipGroupStart;
                anySession |= state.HasSession;
                if (showCounts) total += state.Count;
                ProcessRow row;
                processRows.TryGetValue(task, out row);
                var showOrb = task.Orb.IsVisible;
                var visible = showOrb || showHub || row != null;
                var target = state.HasSession ? task.RunningTarget : task.Target;
                var checkRecovery = !hidden && !state.HasSession && target != null && (target.CanRecover || target.NeedsVisibilityCheck);
                var checkOutline = !hidden && strength > 0 && !outlineDirty && !outlineChanged &&
                    (state.Phase == RunPhase.Active || task.OutlinedOutput != IntPtr.Zero || task.OutlinedEditor != IntPtr.Zero ||
                        (panel != null && panel.Task == task));
                if (!visible && !checkRecovery && !checkOutline) continue;
                var handle = target == null ? IntPtr.Zero : target.Window;
                recoveryPending |= checkRecovery && (handle == IntPtr.Zero || target.NeedsVisibilityCheck);
                if (checkOutline)
                {
                    var outputWindow = state.Phase == RunPhase.Active ? handle : IntPtr.Zero;
                    var editorWindow = EditorShowsOtherTarget(task, state, target) ?
                        (task.Target == target ? handle : task.Target.Window) : IntPtr.Zero;
                    outlineChanged = outputWindow != task.OutlinedOutput || editorWindow != task.OutlinedEditor;
                }
                if (!visible) continue;
                var keys = state.Phase == RunPhase.Active && state.Detail != null ? state.Detail :
                    task.ActionLabel;
                var unavailable = !state.HasSession && target != null && handle == IntPtr.Zero;
                var visualPhase = unavailable ? RunPhase.Waiting : state.Phase;
                var unavailableStatus = unavailable ? target.UnavailableStatus : null;
                var phase = unavailableStatus ?? (!showCounts && state.Phase == RunPhase.Active ? "连点中" : PhaseText(state));
                if (state.HasSession && task.Worker.RoundStopPending)
                    phase = state.Phase == RunPhase.Paused ? phase + " · 本轮后停" : "本轮后停";
                var labels = task.Labels;
                labels.Update(keys, task.Name, target == null ? "未绑定窗口" : target.NameFor(handle), unavailableStatus, phase, state, showCounts);
                var destination = labels.Destination;
                var lit = state.Phase == RunPhase.Active && handle != IntPtr.Zero;
                if (lit && outputEdge != null) activeColors.Add(Palette.Get(task.Color).Rim);
                if (showOrb || showHub)
                {
                    if (showOrb)
                    {
                        task.Orb.Display(keys, labels.OrbitCount, destination, visualPhase, labels.Detail);
                        task.Orb.ShowOutputLight(lit, strength);
                    }
                    if (showHub) hub.DisplayProcess(i, keys, labels.OrbitCount, destination, visualPhase, labels.Detail,
                        panel != null && panel.Task == task, lit ? strength : 0);
                }
                if (row == null) continue;
                var summary = labels.Summary;
                if (row.Summary.Text != summary) row.Summary.Text = summary;
                if (row.Target.Text != destination)
                {
                    row.Target.Text = destination;
                    Glass.Hint(row.Target, destination);
                }
                var accessibleName = labels.EditName;
                if (AutomationProperties.GetName(row.Edit) != accessibleName)
                    AutomationProperties.SetName(row.Edit, accessibleName);
                row.Summary.Foreground = visualPhase == RunPhase.Active || visualPhase == RunPhase.Complete ? Glass.Green :
                    visualPhase == RunPhase.Waiting || visualPhase == RunPhase.Delay ? Glass.Gold :
                    visualPhase == RunPhase.Paused ? Glass.Muted : Glass.Ink;
                var control = state.PausedForEditing || state.PausedForSystem ? "保持暂停" : state.Phase == RunPhase.Paused ? "继续" :
                    state.Running ? "暂停" : task.Target == null ? "选窗口" : "开始";
                if ((string)row.Toggle.Content != control) row.Toggle.Content = control;
            }
            if (showHub) hub.Display("", "", tasks.Count == 0 ? "添加一枚连点" : "输出进程", RunPhase.Idle);
            if (outputEdge != null)
            {
                if (activeColors.Count > 0) outputEdge.SetColors(activeColors);
                outputEdge.SetLit(activeColors.Count > 0 && strength > 0, strength);
            }
            if (statusStart != null)
            {
                statusStart.IsEnabled = groupRunning || anyIdle;
                var label = groupRunning ? "停止全部" : statusStart.IsEnabled ? "开始全部" :
                    anySession ? "全部已暂停" : "暂无参与启动的任务";
                if ((string)statusStart.Content != label) statusStart.Content = label;
            }
            if (panel != null) panel.Refresh();
            if (outlineChanged) QueueOutlineLayout();
            UpdateRefreshTimers(anySession, recoveryPending);
            UpdateTray(groupRunning, showCounts, total);
        }

        private void UpdateRefreshTimers(bool anySession, bool recoveryPending)
        {
            var active = anySession || panel != null || status != null || locator != null;
            var needsRefresh = active || expanded || packing || tracking != null || retiring.Count != 0 || outlines.Count != 0 ||
                foregroundHook == IntPtr.Zero || surfaceHook == IntPtr.Zero || lifecycleHook == IntPtr.Zero;
            if (!hidden && !exiting && !disposed && needsRefresh)
            {
                var interval = active ? ActiveUiPulse : IdleUiPulse;
                if (frames.Interval != interval) frames.Interval = interval;
                frames.Start();
            }
            else frames.Stop();
            if (!hidden && !exiting && !disposed && recoveryPending) targetRecovery.Start();
            else targetRecovery.Stop();
        }

        private void UpdateTray(bool groupRunning, bool showCounts, long total)
        {
            var count = !hidden && groupRunning && showCounts;
            var now = clock.ElapsedMilliseconds;
            if (count && trayShowsCount && now - trayRefresh <= 500) return;
            trayShowsCount = count;
            trayRefresh = now;
            var text = hidden ? Brand + " · 单击显示" : !groupRunning ? Brand + " · 连点器" :
                count ? Brand + " · 已发送 " + total + " 次" : Brand + " · 连点中";
            if (tray.Text != text) tray.Text = text;
        }

        private static string PhaseText(RunState state)
        {
            switch (state.Phase)
            {
                case RunPhase.Active: return "运行中";
                case RunPhase.Delay: return "等待启动";
                case RunPhase.Waiting: return state.Detail ?? "等待恢复";
                case RunPhase.Paused: return state.PausedForSystem ? "系统暂停" : state.PausedForEditing ? "调试暂停" : "已暂停";
                case RunPhase.Complete: return state.Detail ?? "已完成";
                case RunPhase.Stopped: return state.Detail ?? "已停止";
                default: return "待启动";
            }
        }

        private bool EditorShowsOtherTarget(ClickTask task, RunState state, TargetBinding outputTarget)
        {
            return panel != null && panel.Task == task && task.Target != null && (!state.HasSession || task.Target != outputTarget);
        }

        private void UpdateOutlines()
        {
            if (OutlineStrength == 0) return;
            foreach (var colors in outlineGroups.Values)
            {
                colors.Clear();
                outlineColors.Push(colors);
            }
            outlineGroups.Clear();
            foreach (var task in tasks)
            {
                var state = task.Worker.State;
                var target = state.HasSession ? task.RunningTarget : task.Target;
                task.OutlinedOutput = state.Phase == RunPhase.Active && target != null ? target.Window : IntPtr.Zero;
                task.OutlinedEditor = EditorShowsOtherTarget(task, state, target) ? task.Target.Window : IntPtr.Zero;
                AddOutlineColor(task.OutlinedOutput, task.Color);
                AddOutlineColor(task.OutlinedEditor, task.Color);
            }
            if (locatorTask != null) AddOutlineColor(pointedWindow, locatorTask.Color);
            retiredOutlines.Clear();
            foreach (var handle in outlines.Keys)
                if (!outlineGroups.ContainsKey(handle)) retiredOutlines.Add(handle);
            foreach (var handle in retiredOutlines)
            {
                outlines[handle].Dispose(); outlines.Remove(handle);
            }
            foreach (var entry in outlineGroups)
            {
                WindowOutline outline;
                if (!outlines.TryGetValue(entry.Key, out outline)) outlines.Add(entry.Key, outline = new WindowOutline(entry.Key));
                outline.Layout(entry.Value, OutlineStrength);
            }
        }

        private void AddOutlineColor(IntPtr handle, int color)
        {
            if (handle == IntPtr.Zero) return;
            List<int> colors;
            if (!outlineGroups.TryGetValue(handle, out colors))
                outlineGroups.Add(handle, colors = outlineColors.Count == 0 ? new List<int>() : outlineColors.Pop());
            if (!colors.Contains(color)) colors.Add(color);
        }

        private void ClearOutlines()
        {
            foreach (var outline in outlines.Values) outline.Dispose();
            outlines.Clear();
            movedOutlines.Clear();
            foreach (var task in tasks) task.OutlinedOutput = task.OutlinedEditor = IntPtr.Zero;
        }

        private void ShowWindow(GlassWindow window, ScreenPoint position, bool clamp = true)
        {
            if (window.Topmost != AlwaysOnTop) window.Topmost = AlwaysOnTop;
            window.Move(position, clamp);
            if (!window.IsVisible)
            {
                window.Show();
                if (!AlwaysOnTop) window.RaiseWithoutFocus();
            }
            window.Move(position, clamp);
        }

        private ScreenPoint HubPosition()
        {
            var offset = HubSlotOffset();
            return AlignedAt(hub, new ScreenPoint(hubHome.X + offset.X, hubHome.Y + offset.Y));
        }

        private void RememberHubPosition()
        {
            var center = CenterOf(hub, hub.Position);
            var offset = HubSlotOffset();
            hubHome = new ScreenPoint(center.X - offset.X, center.Y - offset.Y);
        }

        private ScreenPoint HubSlotOffset()
        {
            var scale = hub.Scale;
            return new ScreenPoint((int)Math.Round(80 * scale), (int)Math.Round(37 * scale));
        }

        private static ScreenPoint ClampAt(ScreenPoint point, double width, double height, double scale)
        {
            return Glass.Clamp(point, (int)Math.Round(width * scale), (int)Math.Round(height * scale));
        }

        private static ScreenPoint CenterOf(GlassOrb orb, ScreenPoint home)
        {
            var offset = orb.CenterOffset;
            return new ScreenPoint(home.X + offset.X, home.Y + offset.Y);
        }

        private static ScreenPoint FirstHome(GlassOrb orb, ScreenPoint pointer)
        {
            var screen = Glass.Screen(pointer).Bounds;
            return AlignedAt(orb, new ScreenPoint(screen.Left + screen.Width / 2, screen.Top + screen.Height / 2));
        }

        private static ScreenPoint AlignedAt(GlassOrb orb, ScreenPoint center)
        {
            var offset = orb.CenterOffset;
            return new ScreenPoint(center.X - offset.X, center.Y - offset.Y);
        }

        private ScreenPoint PanelPosition(GlassWindow window, GlassOrb orb, ScreenPoint home, bool group = false)
        {
            var area = Glass.Screen(home).WorkingArea;
            var scale = orb.Scale;
            var width = (int)Math.Round(window.Width * scale);
            var height = (int)Math.Round(window.Height * scale);
            var center = CenterOf(orb, home);
            var gap = (int)((orb == hub && tasks.Count > 0 ? orb.Width / 2 + 5 : 35) * scale);
            var left = new ScreenPoint(center.X - gap - width, center.Y - gap);
            var right = new ScreenPoint(center.X + gap, center.Y - gap);
            var below = new ScreenPoint(center.X - width / 2, center.Y + (int)(Math.Max(82, gap / scale) * scale));
            var above = new ScreenPoint(center.X - width / 2, center.Y - height - gap);
            var options = group ? new[] { below, above, left, right } : new[] { left, right, below, above };
            var best = home;
            var bestCost = Double.MaxValue;
            foreach (var option in options)
            {
                var x = Math.Max(area.Left, Math.Min(option.X, area.Right - width));
                var y = Math.Max(area.Top, Math.Min(option.Y, area.Bottom - height));
                double cost = Math.Abs(x - option.X) + Math.Abs(y - option.Y);
                var placed = new Drawing.Rectangle(x, y, width, height);
                foreach (var task in tasks)
                {
                    if (!group && task.Orb == orb) continue;
                    var at = CenterOf(task.Orb, task.Home);
                    var overlap = Drawing.Rectangle.Intersect(placed, new Drawing.Rectangle(at.X - (int)(43 * scale),
                        task.Home.Y, (int)(86 * scale), (int)(118 * scale)));
                    cost += overlap.Width * overlap.Height / 8.0;
                }
                if (cost >= bestCost) continue;
                bestCost = cost;
                best = new ScreenPoint(x, y);
            }
            return best;
        }

        private void RepositionPanels(GlassOrb orb)
        {
            if (status != null && statusAnchor == orb && !(RememberPanelPosition && statusHome.HasValue))
                status.Move(PanelPosition(status, orb, orb.Position, true));
        }

        private void Fly(GlassWindow window, ScreenPoint destination, Action done = null, Action<double> visual = null, int duration = 250)
        {
            CancelMotion(window);
            var from = window.Position;
            motions.Add(new Motion { Window = window, From = from, Last = from, To = destination, Started = clock.Elapsed.TotalMilliseconds,
                Duration = duration, Done = done, Visual = visual });
            SetRendering(true);
        }

        private void CancelMotion(GlassWindow window) { motions.RemoveAll(motion => motion.Window == window); }

        private void Quit()
        {
            if (exiting) return;
            exiting = true;
            ClearRepeatPause();
            if (repeatNoticeTimer != null) repeatNoticeTimer.Stop();
            // Low-level hooks must leave before this dispatcher saves files or shuts down.
            MousePressWatch.DetachAll();
            OverlayInput.CommitPending();
            if (panel != null && panel.IsKeyboardFocusWithin) Keyboard.ClearFocus();
            StopAll(RunEnd.ApplicationClosed);
            if (settingsSaveTimer.IsEnabled) SaveSettings();
            RememberCurrentLayout();
            HideOrbs();
            app.Shutdown();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ClearRepeatPause();
            StopAll(RunEnd.ApplicationClosed);
            app.SessionEnding -= SessionEnding;
            SystemParameters.StaticPropertyChanged -= DesktopPropertyChanged;
            if (watchingDisplayEvents) SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            displayRecovery.Stop();
            UpdateSystemMonitoring(false);
            MousePressWatch.DetachAll();
            repeatHandbacks.Clear();
            repeatHandbackWatch = null;
            OverlayInput.CommitPending();
            frames.Stop(); locatorPreview.Stop(); SetRendering(false); ReleaseShortcut();
            targetRecovery.Stop();
            layoutSaveTimer.Stop();
            undoTimer.Stop();
            hotkeyWatch.Stop();
            ReleaseExtraShortcuts();
            if (settingsSaveTimer.IsEnabled) SaveSettings();
            if (emergencyRegistered) UnregisterHotKey(messages.Handle, EmergencyKeyId);
            if (guide != null) guide.Close();
            if (repeatSuggestion != null) repeatSuggestion.Close();
            if (diagnosticsWindow != null) diagnosticsWindow.Close();
            if (repeatSuggestionsDialog != null) repeatSuggestionsDialog.Close();
            if (settingsDialog != null) settingsDialog.Close();
            var wait = Stopwatch.StartNew();
            foreach (var task in tasks) task.Worker.WaitForStop(Math.Max(0, 350 - (int)wait.ElapsedMilliseconds));
            foreach (var worker in retiring) worker.WaitForStop(Math.Max(0, 350 - (int)wait.ElapsedMilliseconds));
            if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
            if (surfaceHook != IntPtr.Zero) UnhookWinEvent(surfaceHook);
            if (lifecycleHook != IntPtr.Zero) UnhookWinEvent(lifecycleHook);
            Arm(null);
            trayMenu.IsOpen = false;
            if (repeatNoticeTimer != null) repeatNoticeTimer.Stop();
            tray.Visible = false;
            tray.Dispose();
            if (repeatNoticeIcon != null) repeatNoticeIcon.Dispose();
            icon.Dispose(); messages.Dispose();
        }

        private sealed class Motion
        {
            public GlassWindow Window;
            public ScreenPoint From, To, Last;
            public double Started, Duration;
            public Action Done;
            public Action<double> Visual;
        }

        private sealed class ProcessRow
        {
            public Border Card;
            public TextBlock Summary, Target;
            public Button Edit, Toggle;
        }

        private delegate void WinEvent(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
