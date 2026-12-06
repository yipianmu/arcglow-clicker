using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using GlassClicker;
using Win = GlassClicker.Windows;

internal static class WorkbenchCheck
{
    private static readonly List<string> Results = new List<string>();
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    private static void Main(string[] arguments)
    {
        var folder = arguments[0];
        var receiverBinary = arguments[1];
        var mode = arguments.Length > 2 ? arguments[2] : "";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            Workbench bench = null;
            Process receiver = null;
            try
            {
                if (mode == "repeat-restart-save" || mode == "repeat-restart")
                {
                    if (mode == "repeat-restart-save") SaveRepeatPauseBeforeRestart(app, folder);
                    else await CheckRepeatPauseRestart(app, folder);
                    Environment.ExitCode = 0;
                    return;
                }
                var capture = Path.Combine(folder, "receiver-" + Guid.NewGuid().ToString("N"));
                var targetFile = capture + ".id";
                receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + capture + "\" \"Clicker UI QA\"")
                    { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
                await Wait(() => File.Exists(targetFile) && new FileInfo(targetFile).Length != 0, 6500, "isolated receiver file");
                var window = new IntPtr(Int64.Parse(File.ReadAllText(targetFile)));
                var target = TargetBinding.Create(window);
                if (target == null || target.Name != "Clicker UI QA") throw new InvalidOperationException("Isolated receiver is missing");
                var layout = Path.Combine(folder, "ui-check.clicker.json");
                LayoutFile.Write(layout, new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", HubLeft = 520, HubTop = 250,
                    Jobs = new List<SavedJob> { new SavedJob { Action = "K", Color = 0, Interval = 75, Delay = 0, Count = 9,
                        Infinite = true, Left = 520, Top = 250, Target = target.Export() } } });
                var live = mode == "live";
                if (live) LayoutFile.WriteSession(Path.Combine(folder, "设置.json"), new AppSettings { TutorialSeen = true });
                var parameters = live ? new object[] { app, layout, folder } : new object[] { app, layout };
                bench = (Workbench)Activator.CreateInstance(typeof(Workbench), Members, null, parameters, null);
                if (live)
                {
                    await CheckDeferredLayoutMaintenance(bench);
                    await CheckIdlePresentation(bench, target, capture, folder);
                    await CheckIdleTargetRecovery(bench, folder, receiverBinary);
                    CheckTaskDisplayLabels();
                    await CheckLiveEdits(bench, target, capture + ".log", folder);
                    await CheckActionEditorAndHotkeys(bench, target, folder);
                    await CheckVisualAuthoring(bench, receiverBinary, folder);
                    await CheckStructuredEditing(bench, capture + ".log", folder);
                    await CheckRunRecords(bench, target, folder);
                    await CheckForegroundTiming(bench, target, capture + ".log", folder, receiverBinary);
                    await CheckProfileTaskPreview(bench, target, capture + ".log", folder);
                    await CheckProfileLibraryBackground(bench, folder);
                    await CheckRepeatSuggestion(bench, target, capture + ".log", folder, receiverBinary);
                    await CheckTaskGroups(bench, target, capture + ".log", folder, receiverBinary);
                    await CheckWindowLifecycle(bench, target, capture);
                    await CheckTrayExit(bench);
                }
                else
                {
                    CheckEdgeLightReuse();
                    await CheckMenus(bench, folder);
                    await CheckPointerRelease();
                    await CheckSettings(bench, target, folder);
                    await CheckPassiveControls(bench, target, capture + ".text", folder);
                    await Check(bench, target, folder);
                    await CheckEditingPauseAndOutput(bench, capture + ".log", folder);
                    await CheckIndividualPause(bench, capture + ".log", folder);
                    await CheckHold(bench, capture + ".log");
                    await CheckPausedDelay(target, capture + ".log");
                    await CheckLocatorCenter(bench, target, capture + ".log", folder);
                    await CheckFullscreen(bench, target);
                    await CheckSmartWindow(bench, target, capture + ".games", folder);
                    await CheckShellPicker(bench, target, receiverBinary, capture + ".games.popup", folder);
                    await CheckRings(folder);
                    await CheckRemoval(bench, target, capture + ".log", folder);
                    await CheckConfigurationSwitch(bench, target, folder);
                    var received = ReadLog(capture + ".log");
                    Require(received.Any(r => r.StartsWith("256 75 ")) && received.Any(r => r.StartsWith("256 74 ")),
                        "Isolated receiver registered both actual key messages");
                }
                Environment.ExitCode = 0;
            }
            catch (Exception error)
            {
                Results.Add(error.ToString());
                Environment.ExitCode = 1;
            }
            finally
            {
                File.WriteAllLines(Path.Combine(folder, mode == "repeat-restart-save" ? "before-restart.txt" : "ui-result.txt"), Results);
                if (bench != null) { Invoke(bench, "Quit"); bench.Dispose(); }
                else app.Shutdown();
                if (receiver != null)
                {
                    if (!receiver.HasExited) receiver.Kill();
                    receiver.Dispose();
                }
            }
        }));
        app.Run();
    }

    private static void SaveRepeatPauseBeforeRestart(Application app, string folder)
    {
        var preset = Path.Combine(folder, "restart.clicker.json");
        var settings = Path.Combine(folder, "设置.json");
        var image = typeof(WorkbenchCheck).Assembly.Location;
        LayoutFile.Write(preset, new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() });
        LayoutFile.WriteSession(settings, new AppSettings { TutorialSeen = true, PausedRepeatApplications = new[] { image } });
        using (var first = LaunchRepeatPauseFixture(app, folder))
        {
            Require(first.RepeatClickSuggestions && first.PauseRepeatSuggestions(TimeSpan.FromSeconds(7)) == null &&
                first.RepeatSuggestionsPaused && !first.RepeatClickSuggestions,
                "A fresh instance persists the selected global pause and detaches the observer");
        }
    }

    private static Workbench LaunchRepeatPauseFixture(Application app, string folder)
    {
        return (Workbench)Activator.CreateInstance(typeof(Workbench), Members, null,
            new object[] { app, Path.Combine(folder, "restart.clicker.json"), folder }, null);
    }

    private static async Task CheckRepeatPauseRestart(Application app, string folder)
    {
        var settings = Path.Combine(folder, "设置.json");
        var image = typeof(WorkbenchCheck).Assembly.Location;
        var saved = LayoutFile.ReadSettings(settings);
        using (var restarted = LaunchRepeatPauseFixture(app, folder))
        {
            var shownUntil = restarted.RepeatPauseResumeAt;
            Require(restarted.RepeatSuggestionsPaused && !restarted.RepeatClickSuggestions &&
                restarted.RepeatPauseDuration == TimeSpan.FromSeconds(7) && shownUntil.HasValue &&
                Math.Abs((shownUntil.Value.ToUniversalTime().Ticks - saved.RepeatPauseUntilUtcTicks) /
                    (double)TimeSpan.TicksPerMillisecond) < 800 && restarted.ReadPausedRepeatApplications().Single() == image,
                "A new Windows process restores both the original deadline and the separately saved application scope");
            await Wait(() => !restarted.RepeatSuggestionsPaused && restarted.RepeatClickSuggestions, 8350,
                "the restored deadline resuming the passive observer");
            var hub = Read<GlassOrb>(restarted, "hub");
            Require((bool)Invoke(restarted, "SkipRepeatCandidate", hub.Hwnd) &&
                LayoutFile.ReadSettings(settings).RepeatPauseUntilUtcTicks == saved.RepeatPauseUntilUtcTicks,
                "The restored deadline resumes listening without a settings write and preserves the application pause");
        }
        using (var reopened = LaunchRepeatPauseFixture(app, folder))
        {
            Require(reopened.RepeatClickSuggestions && !reopened.RepeatSuggestionsPaused,
                "An expired persisted deadline does not pause the next workbench again");
            Require(reopened.PauseRepeatSuggestions(TimeSpan.FromHours(1)) == null &&
                reopened.ResumeRepeatSuggestions() == null &&
                LayoutFile.ReadSettings(settings).RepeatPauseUntilUtcTicks == 0 &&
                LayoutFile.ReadSettings(settings).RepeatPauseDurationTicks == 0,
                "Manual resumption clears the persisted deadline immediately");
        }
    }

    private static void CheckTaskDisplayLabels()
    {
        var labels = new TaskDisplayLabels();
        labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, 318), true);
        var edit = labels.EditName;
        var detail = labels.Detail;
        Require(edit == "编辑 任务 · K · 接收窗" && labels.OrbitCount == " · 318 次" &&
            labels.Summary == "任务 · K · 318 次 · 运行中",
            "Cached task labels retain the exact visible count, phase and accessible name");
        labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, 319), true);
        Require(ReferenceEquals(edit, labels.EditName) && !ReferenceEquals(detail, labels.Detail) && labels.Detail.EndsWith("319 次"),
            "An active count update reuses the accessible task name and refreshes the current count");
        labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, 320), false);
        var summary = labels.Summary;
        var badge = labels.OrbitCount;
        var tooltip = labels.Detail;
        for (var count = 321; count < 1000; count++)
            labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, count), false);
        Require(ReferenceEquals(summary, labels.Summary) && ReferenceEquals(badge, labels.OrbitCount) &&
            ReferenceEquals(tooltip, labels.Detail) && labels.OrbitCount == " · 运行中",
            "Hidden counts reuse the same badge, summary and description as output continues");
        labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, 1000), true);
        Require(labels.OrbitCount == " · 1千" && labels.Summary.Contains("1000 次"),
            "The compact badge keeps its original unit and the process row retains the exact count");
        labels.Update("K", "任务", "接收窗", null, "运行中", new RunState(RunPhase.Active, 1001, holding: true), true);
        Require(labels.OrbitCount == " · 按住中" && labels.Summary == "任务 · K · 按住中",
            "Starting a continuous hold replaces the count without adding a redundant status label");
        labels.Update("K", "任务", "接收窗", null, "系统暂停", new RunState(RunPhase.Paused, 1001, pausedForSystem: true), true);
        Require(labels.Detail.EndsWith("1001 次 · 系统暂停") && labels.Summary.EndsWith("1001 次 · 系统暂停"),
            "Changing to a system pause updates both the detailed tooltip and process summary");
        labels.Update("K", "任务", "新标题", "等待重连", "等待重连", new RunState(RunPhase.Idle, 0), false);
        Require(labels.Summary == "任务 · K" && labels.Destination == "等待重连 · 新标题" &&
            labels.EditName == "编辑 任务 · K · 等待重连 · 新标题",
            "Renaming a disconnected target updates its destination, tooltip and accessible name coherently");

        var orb = new GlassOrb(Palette.Get(0));
        try
        {
            orb.Display("K", labels.OrbitCount, labels.Destination, RunPhase.Waiting, labels.Detail);
            var member = Read<OrbBadge>(orb, "badge");
            var text = (TextBlock)((ToolTip)member.ToolTip).Tag;
            var first = text.Text;
            orb.Display("K", labels.OrbitCount, labels.Destination, RunPhase.Waiting, labels.Detail);
            Require(ReferenceEquals(first, text.Text), "Repeating the same task presentation keeps the exact tooltip text instance");
            orb.Display("J", labels.OrbitCount, labels.Destination, RunPhase.Waiting, labels.Detail);
            Require(text.Text == "J · 任务 · 等待重连 · 新标题", "Changing a visible action updates the existing native orb tooltip");
        }
        finally { orb.Close(); }
    }

    private static void CheckEdgeLightReuse()
    {
        var neutral = ((SolidColorBrush)Glass.MutedLine).Color;
        var blue = Palette.Get(0).Rim;
        var pink = Palette.Get(1).Rim;
        var green = Palette.Get(2).Rim;
        var edge = new EdgeLight(blue);
        var stops = ((LinearGradientBrush)edge.Brush).GradientStops;
        var first = stops[0];
        var second = stops[1];
        edge.SetLit(true, 50);
        Require(stops.Count == 2 && stops.All(stop => stop.Color == Glass.Mix(neutral, blue, .5)) &&
            ReferenceEquals(first, stops[0]) && ReferenceEquals(second, stops[1]),
            "Lighting one task changes two existing stops and preserves the chosen brightness");
        edge.SetColors(new[] { blue, pink, green });
        Require(stops.Count == 3 && stops[1].Offset == .5 && stops[2].Offset == 1 &&
            stops[1].Color == Glass.Mix(neutral, pink, .5) && stops[2].Color == Glass.Mix(neutral, green, .5),
            "The multi-task gradient retains palette order and even offsets as it grows");
        edge.SetLit(false);
        Require(stops.Count == 2 && first.Offset == 0 && second.Offset == 1 && stops.All(stop => stop.Color == neutral) &&
            ReferenceEquals(first, stops[0]) && ReferenceEquals(second, stops[1]),
            "Returning to idle restores both symmetric neutral stops without recreating them");
    }

    private static async Task CheckDeferredLayoutMaintenance(Workbench bench)
    {
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var initial = (SavedLayout)Invoke(bench, "CaptureSessionLayout");
        var task = tasks.Single();
        var saver = Read<SessionSaveQueue>(bench, "layoutSaver");
        var path = Read<string>(bench, "layoutPath");
        var frames = Read<DispatcherTimer>(bench, "frames");
        var saves = Read<DispatcherTimer>(bench, "layoutSaveTimer");
        bench.ToggleVisibility();
        var baseline = Read<long>(saver, "generation");
        bench.SetAction(task, ActionSequence.Parse("J"));
        await Task.Delay(120);
        bench.SetAction(task, ActionSequence.Parse("L"));
        Require(saves.IsEnabled && !frames.IsEnabled && saver.IsLatest(baseline),
            "A hidden workbench debounces its pending layout save without activating its frame timer");
        await Wait(() => CurrentSessionContains(path, job => job.Action == "L"), 1650,
            "the hidden session saving the latest task revision");
        Require(!saves.IsEnabled && !frames.IsEnabled && saver.IsLatest(baseline + 1),
            "The hidden session saves the final edit once and stops its dedicated save timer");

        bench.ToggleVisibility();
        var undo = Read<DispatcherTimer>(bench, "undoTimer");
        var interval = undo.Interval;
        undo.Interval = TimeSpan.FromMilliseconds(180);
        try
        {
            bench.RemoveTask(task);
            frames.Stop();
            Require(undo.IsEnabled && Read<GlassWindow>(bench, "undoToast").IsVisible && tasks.Count == 0,
                "Removing a task arms exactly one undo deadline with the frame timer disabled");
            await Wait(() => Read<GlassWindow>(bench, "undoToast") == null, 1000, "the undo toast expiring independently");
            Require(!undo.IsEnabled && Read<ClickTask>(bench, "removedTask") == null,
                "The expired undo window releases its timer and removed task without a frame refresh");

            Invoke(bench, "LoadLayout", initial, false);
            bench.RemoveTask(tasks.Single());
            frames.Stop();
            undo.Stop();
            bench.GetType().GetField("undoUntil", Members).SetValue(bench, 0L);
            var toast = Read<GlassWindow>(bench, "undoToast");
            toast.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent });
            Require(Read<GlassWindow>(bench, "undoToast") == null && Read<ClickTask>(bench, "removedTask") == null,
                "The mouse-leave event clears a held-open undo toast after its deadline has passed");
        }
        finally
        {
            undo.Interval = interval;
            Invoke(bench, "LoadLayout", initial, false);
        }
    }

    private static async Task CheckIdlePresentation(Workbench bench, TargetBinding receiver, string capture, string folder)
    {
        var frames = Read<DispatcherTimer>(bench, "frames");
        var recovery = Read<DispatcherTimer>(bench, "targetRecovery");
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var initial = (SavedLayout)Invoke(bench, "CaptureSessionLayout");
        var hadCounts = bench.ShowClickCounts;
        var window = receiver.Window;
        var log = capture + ".log";
        var samples = new List<string> { "jobs,elapsed_ms,frame_ticks" };
        var ticks = 0;
        EventHandler tick = (sender, args) => ticks++;
        frames.Tick += tick;
        try
        {
            Require(Read<IntPtr>(bench, "surfaceHook") != IntPtr.Zero && Read<IntPtr>(bench, "lifecycleHook") != IntPtr.Zero,
                "The idle fixture registered both native window observation hooks");
            var task = tasks.Single();
            var caption = Read<TextBlock>(task.Orb, "target");
            var previousTitle = Win.Title(window);
            var started = Stopwatch.StartNew();
            await Task.Delay(900);
            samples.Add("1," + started.ElapsedMilliseconds + "," + ticks);
            Require(ticks == 0 && !frames.IsEnabled && !recovery.IsEnabled && caption.Text == previousTitle,
                "One idle bound task keeps its visible caption with zero frame timer ticks");

            SendMessage(window, 0x803a, new IntPtr(20), IntPtr.Zero);
            await Wait(() => caption.Text == previousTitle + " (work in progress)", 500, "a native rename updating an idle caption");
            Require(!frames.IsEnabled && ticks == 0 && !recovery.IsEnabled,
                "The native name event updates the visible caption without restarting the frame timer");
            bench.ToggleVisibility();
            SendMessage(window, 0x803a, new IntPtr(19), IntPtr.Zero);
            await Wait(() => Read<long>(task.Target, "renameAt") == 0, 500, "invalidating a hidden window title cache");
            Require(caption.Text == previousTitle + " (work in progress)", "A hidden rename waits until the caption is visible again");
            bench.ToggleVisibility();
            Require(caption.Text == previousTitle && !frames.IsEnabled,
                "Showing the workbench applies the title that changed while it was hidden");

            bench.ChangeShowClickCounts(true);
            var tray = Read<System.Windows.Forms.NotifyIcon>(bench, "tray");
            await DrainDraftReceiver(window, log, 121);
            var before = ReadLog(log).Length;
            task.Infinite = false;
            task.Count = "1";
            task.Delay = "155";
            task.Hold = "125";
            bench.StartOne(task);
            Require(frames.IsEnabled && tray.Text == "弧光 · 已发送 0 次",
                "Starting a real task wakes the frame timer and immediately announces output in the tray");
            await Wait(() => !frames.IsEnabled && !task.Worker.State.HasSession, 1150, "the task finishing and the frame timer sleeping again");
            await DrainDraftReceiver(window, log, 122);
            var final = ReadLog(log).Skip(before).Select(row => row.TrimEnd()).ToArray();
            Require(tray.Text == "弧光 · 连点器" && final.Length == 2 && final[0].StartsWith("256 75 ") && final[1].StartsWith("257 75 "),
                "Completing a native run returns the tray to idle even within its count refresh window");

            SendMessage(window, 0x803a, new IntPtr(12), IntPtr.Zero);
            var tool = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".games.popup")));
            var popup = TargetBinding.Create(tool);
            Require(popup.NeedsVisibilityCheck, "The visibility fixture binds a real native tool window");
            Invoke(bench, "SetTarget", task, popup);
            await Wait(() => caption.Text == Win.Title(tool) && recovery.IsEnabled, 600, "the popup binding appearing in the idle workspace");
            var transition = Stopwatch.StartNew();
            SendMessage(window, 0x803a, new IntPtr(26), IntPtr.Zero);
            await Wait(() => caption.Text.StartsWith("窗口不可用 · "), 550, "the native popup hide notification");
            SendMessage(window, 0x803a, new IntPtr(26), new IntPtr(1));
            await Wait(() => caption.Text == Win.Title(tool), 550, "the native popup show notification");
            Require(transition.ElapsedMilliseconds < 900 && !frames.IsEnabled && recovery.IsEnabled,
                "Transient target visibility updates before the slow fallback without waking the usual frame timer");
            Invoke(bench, "SetTarget", task, receiver);
            SendMessage(window, 0x803a, new IntPtr(10), IntPtr.Zero);

            var crowded = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = Enumerable.Range(0, LayoutFile.MaxJobs)
                .Select(index => new SavedJob { Color = index, Action = "K", Interval = 75, Count = 9, Infinite = true,
                    Left = 524, Top = 254, Target = receiver.Export() }).ToList() };
            Invoke(bench, "LoadLayout", crowded, false);
            var beforeTicks = ticks;
            started.Restart();
            await Task.Delay(900);
            samples.Add(tasks.Count + "," + started.ElapsedMilliseconds + "," + (ticks - beforeTicks));
            Require(tasks.Count == 12 && Read<GlassOrb>(bench, "hub").IsVisible && ticks == beforeTicks && !recovery.IsEnabled,
                "A collapsed collector with twelve bound idle tasks makes zero frame timer ticks");
            Invoke(bench, "RevealTasks");
            Require(frames.IsEnabled && Read<GlassWindow>(bench, "status") != null,
                "Opening the collector's process panel resumes its display timer");
            bench.Collapse();
            await Wait(() => !frames.IsEnabled && Read<GlassOrb>(bench, "hub").IsVisible, 1500, "the collector going idle after collapsing");
            Require(Read<GlassWindow>(bench, "status") == null, "Collapsing the collector brings the process view back to idle");
            File.WriteAllLines(Path.Combine(folder, "idle-workbench.csv"), samples);
        }
        finally
        {
            frames.Tick -= tick;
            SendMessage(window, 0x803a, new IntPtr(19), IntPtr.Zero);
            SendMessage(window, 0x803a, new IntPtr(10), IntPtr.Zero);
            if (bench.ShowClickCounts != hadCounts) bench.ChangeShowClickCounts(hadCounts);
            Invoke(bench, "LoadLayout", initial, false);
        }
    }

    private static async Task CheckIdleTargetRecovery(Workbench bench, string folder, string receiverBinary)
    {
        var initial = (SavedLayout)Invoke(bench, "CaptureSessionLayout");
        var capture = Path.Combine(folder, "idle-recovery-receiver");
        var layoutPath = Read<string>(bench, "layoutPath");
        var frames = Read<DispatcherTimer>(bench, "frames");
        var recovery = Read<DispatcherTimer>(bench, "targetRecovery");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + capture + "\" \"Idle recovery receiver\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                await Wait(() => File.Exists(capture + ".id"), 2000, "the idle recovery receiver");
                var first = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".id")));
                var binding = TargetBinding.Create(first);
                Require(binding.CanRecover, "The idle recovery fixture permits an automatic reconnection");
                var task = Read<List<ClickTask>>(bench, "tasks").Single();
                var caption = Read<TextBlock>(task.Orb, "target");
                Invoke(bench, "SetTarget", task, binding);
                await Wait(() => CurrentSessionContains(layoutPath, job => job.Target != null && job.Target.Window == first.ToInt64()), 1650,
                    "the original window being written before destruction");
                SendMessage(first, 0x803a, new IntPtr(18), IntPtr.Zero);
                await Wait(() => recovery.IsEnabled && caption.Text.StartsWith("等待重连 · "), 700,
                    "the destruction event starting only the idle recovery timer");
                Require(!frames.IsEnabled && binding.Window == IntPtr.Zero && !task.Worker.State.HasSession,
                    "An idle lost target arms recovery and exposes a waiting state without general refreshes or output");
                await Wait(() => File.Exists(capture + ".reopened") && new FileInfo(capture + ".reopened").Length != 0,
                    1900, "the same native owner creating a replacement window");
                var replacement = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".reopened")));
                task.Orb.Tapped();
                var panel = Read<TaskPanel>(bench, "panel");
                Require(Read<TextBlock>(panel, "targetName").Text.StartsWith("等待重连 · "),
                    "The task editor shows the same unavailable target state as its orb");
                RenderDialog(folder, "idle-target-recovery-150.png", panel, 1.5);
                bench.DismissEditor();
                SendMessage(replacement, 0x803a, new IntPtr(19), IntPtr.Zero);
                await Wait(() => binding.Window == replacement && !recovery.IsEnabled && caption.Text == "Idle recovery receiver", 1800,
                    "the idle recovery timer binding the replacement and stopping");
                Require(!frames.IsEnabled && replacement != first && ReadLog(capture + ".log").Length == 0,
                    "Recovering an idle native window stops the dedicated timer and never starts the task");
                await Wait(() => CurrentSessionContains(layoutPath, job => job.Target != null && job.Target.Window == replacement.ToInt64()), 1600,
                    "saving the idle replacement binding without a manual edit");
                Require(!Read<DispatcherTimer>(bench, "layoutSaveTimer").IsEnabled,
                    "The recovered window is recorded by one deferred layout save");
            }
            finally
            {
                Invoke(bench, "LoadLayout", initial, false);
                if (!receiver.HasExited) receiver.Kill();
            }
        }
    }

    private static bool CurrentSessionContains(string path, Func<SavedJob, bool> matches)
    {
        try
        {
            bool recovered;
            var layout = LayoutFile.ReadSession(path, out recovered);
            return !recovered && layout.Jobs.Any(matches);
        }
        catch (FileNotFoundException) { return false; }
        catch (FormatException error)
        {
            if (error.InnerException is FileNotFoundException) return false;
            throw;
        }
    }

    private static async Task CheckMenus(Workbench bench, string folder)
    {
        var tray = Read<QuickMenu>(bench, "trayMenu");
        Invoke(bench, "ShowTrayMenu");
        await Task.Delay(160);
        Require(tray.IsOpen && tray.ActualHeight > 120 && Read<MousePressWatch>(tray, "watch").Available,
            "The branded tray opens the shared rounded menu and watches outside presses");
        Render(Path.Combine(folder, "tray-menu.png"), 222, 236, Place(tray, 24, 23));
        var outside = new ScreenPoint(-50000, -50000);
        tray.DismissOutside(outside);
        await Wait(() => Read<MousePressWatch>(tray, "watch") == null, 750, "tray menu close lifecycle");
        Require(!tray.IsOpen && Read<MousePressWatch>(tray, "watch") == null,
            "A click outside closes the tray menu and releases its mouse watcher");

        var orb = Read<List<ClickTask>>(bench, "tasks")[0].Orb;
        var context = (QuickMenu)orb.ContextMenu;
        context.PlacementTarget = (FrameworkElement)orb.Content;
        context.IsOpen = true;
        await Task.Delay(160);
        Require(context.IsOpen && context.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "删除这枚")),
            "The sphere uses the same menu with its per-job actions");
        Render(Path.Combine(folder, "orb-menu.png"), 222, 232, Place(context, 25, 22));
        context.DismissOutside(outside);
        await Wait(() => Read<MousePressWatch>(context, "watch") == null, 750, "sphere menu close lifecycle");
        Require(!context.IsOpen, "The per-job menu also dismisses on an outside press");
    }

    private static async Task CheckPointerRelease()
    {
        var finished = new List<ScreenPoint>();
        using (var watch = new MousePressWatch(Application.Current.Dispatcher, (point, message) =>
        {
            Require(message == 0x0202, "The drag hook forwards only the release");
            finished.Add(point);
        }, true))
        {
            Require(watch.Available, "The scoped pointer observer is installed");
            var data = Marshal.AllocHGlobal(2 * sizeof(int));
            try
            {
                for (var i = 0; i < 1500; i++)
                {
                    Marshal.WriteInt32(data, i);
                    Marshal.WriteInt32(data, sizeof(int), i / 2);
                    Invoke(watch, "ObserveMouse", 0x0200, data);
                }
                Require(!watch.DragReleasePoint.HasValue, "A burst of 1500 movements queues no UI callbacks");
                Marshal.WriteInt32(data, 1532);
                Marshal.WriteInt32(data, sizeof(int), 781);
                Invoke(watch, "ObserveMouse", 0x0202, data);
                Marshal.WriteInt32(data, 1600);
                Invoke(watch, "ObserveMouse", 0x0200, data);
                Invoke(watch, "ObserveMouse", 0x0202, data);
            }
            finally { Marshal.FreeHGlobal(data); }
            await Wait(() => finished.Count != 0, 450, "exact native release point");
            Require(finished.Count == 1 && finished[0].X == 1532 && finished[0].Y == 781,
                "Native release bypasses older movement and keeps the release coordinate");
        }
    }

    private static async Task CheckHold(Workbench bench, string path)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        task.Hold = "900";
        task.Infinite = false;
        task.Count = "1";
        var prior = ReadLog(path).Length;
        var elapsed = Stopwatch.StartNew();
        bench.StartOne(task);
        await Wait(() => ReadLog(path).Skip(prior).Any(row => row.StartsWith("256 75 ")), 1800, "held key down");
        await Task.Delay(230);
        Require(task.Worker.State.Phase == RunPhase.Active && !ReadLog(path).Skip(prior).Any(row => row.StartsWith("257 75 ")),
            "A held key remains down while the process reports active");
        await Wait(() => task.Worker.State.Phase == RunPhase.Complete, 2200, "held key up");
        var heldFor = elapsed.ElapsedMilliseconds;
        await DrainDraftReceiver(task.Target.Window, path, 233);
        Require(heldFor >= 860 && task.Worker.State.Count == 1 &&
            ReadLog(path).Skip(prior).Count(row => row.StartsWith("257 75 ")) == 1,
            "The 900 ms key hold released once and counted as one action");
        task.Action = "左键";
        task.Hold = "6000";
        prior = ReadLog(path).Length;
        bench.StartOne(task);
        await Wait(() => ReadLog(path).Skip(prior).Any(row => row.StartsWith("513 ")), 1800, "held mouse down");
        await Task.Delay(170);
        Require(!ReadLog(path).Skip(prior).Any(row => row.StartsWith("514 ")), "Mouse hold did not release prematurely");
        elapsed.Restart();
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.Running && ReadLog(path).Skip(prior).Any(row => row.StartsWith("514 ")), 1300, "held mouse release after stop");
        Require(elapsed.ElapsedMilliseconds < 600 && task.Worker.State.Count == 0, "Stopping a hold released the mouse immediately");

        var other = Read<List<ClickTask>>(bench, "tasks")[1];
        task.Action = "K";
        task.ContinuousHold = true;
        task.Hold = "25";
        prior = ReadLog(path).Length;
        bench.StartOne(task);
        await Wait(() => task.Worker.State.Holding, 1800, "continuous key down");
        bench.StartOne(other);
        await Wait(() => other.Worker.State.Count >= 3, 1800, "unrelated key on the same window keeps repeating");
        var concurrent = new RepeatWorker();
        concurrent.Start(task.Target, ActionSequence.Parse("K"), 45, 0, 1, Stopwatch.GetTimestamp());
        await Wait(() => concurrent.State.Phase == RunPhase.Waiting, 1200, "same held key remains reserved");
        var held = ReadLog(path).Skip(prior).ToArray();
        Require(task.Worker.State.Count == 1 && held.Count(row => row.StartsWith("256 75 ")) == 1 &&
            !held.Any(row => row.StartsWith("257 75 ")), "Continuous hold posts a single down across its saved duration and count");
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.Running && concurrent.State.Phase == RunPhase.Complete, 1900, "release then queued key");
        var packets = ReadLog(path).Skip(prior).Where(row => row.StartsWith("256 75 ") || row.StartsWith("257 75 ")).ToArray();
        Require(packets.Length == 4 && packets[0].StartsWith("256") && packets[1].StartsWith("257") &&
            packets[2].StartsWith("256") && packets[3].StartsWith("257"), "Stopping a sustained key releases it before another task can send it");
        bench.StopOne(other);
        await Wait(() => !other.Worker.State.Running, 1300, "finish independent task");

        task.Action = "右键";
        prior = ReadLog(path).Length;
        bench.StartOne(task);
        await Wait(() => task.Worker.State.Holding, 1600, "continuous mouse down");
        await Task.Delay(200);
        Require(ReadLog(path).Skip(prior).Count(row => row.StartsWith("516 ")) == 1 &&
            !ReadLog(path).Skip(prior).Any(row => row.StartsWith("517 ")), "Continuous mouse hold stays down once");
        bench.ToggleOne(task);
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused && ReadLog(path).Skip(prior).Any(row => row.StartsWith("517 ")),
            1400, "pausing a continuous hold releases the mouse");
        var release = ReadLog(path).Length;
        await Task.Delay(180);
        Require(task.Worker.State.Count == 1 && !ReadLog(path).Skip(release).Any(row => row.StartsWith("516 ")),
            "The paused hold leaves its count stable and emits no mouse down");
        bench.ToggleOne(task);
        await Wait(() => task.Worker.State.Holding && ReadLog(path).Skip(release).Any(row => row.StartsWith("516 ")),
            1400, "resuming re-engages the held mouse button");
        Require(task.Worker.State.Count == 1, "Resuming a continuous hold retains the same logical count");
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession && ReadLog(path).Skip(release).Any(row => row.StartsWith("517 ")),
            1400, "ending a resumed hold releases the mouse");
        task.ContinuousHold = false;
    }

    private static async Task CheckSettings(Workbench bench, TargetBinding target, string folder)
    {
        Invoke(bench, "ShowFirstGuide");
        await Task.Delay(245);
        var guide = Read<GuideWindow>(bench, "guide");
        Require(guide != null && guide.IsVisible, "A fresh installation displays the illustrated tutorial");
        Render(Path.Combine(folder, "first-guide.png"), 400, 350, Place((FrameworkElement)guide.Content, 17, 13));
        Click(FindButton(guide, "下一步"));
        Click(FindButton(guide, "下一步"));
        Click(FindButton(guide, "开始使用"));
        Invoke(bench, "ShowFirstGuide");
        Require(Read<GuideWindow>(bench, "guide") == null && LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).TutorialSeen,
            "After completion the tutorial stays dismissed through persisted settings");

        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        task.Orb.Tapped();
        var editor = Read<TaskPanel>(bench, "panel");
        Require(bench.EmergencyKeyText == AppSettings.DefaultEmergencyKey &&
            bench.ChangeEmergencyKey("Ctrl+Alt+Shift+F7") == null, "A fresh profile offers the default chord and supports rebinding around occupied keys");
        Click(FindNamed<Button>(editor, "设置"));
        await Task.Delay(230);
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        Require(settings != null && settings.IsVisible, "The editor gear opens settings");
        Require(((Shortcut)Invoke(bench, "ReadShortcut")).Text == "F10", "Fresh shortcut preferences default to F10");
        var pin = FindNamed<Button>(settings, "切换悬浮界面始终置顶");
        Require(bench.AlwaysOnTop && editor.Topmost && settings.Topmost && Equals(pin.Content, "已开启"),
            "The floating controls start pinned");
        Click(pin);
        settings.RaiseWithoutFocus();
        editor.RaiseWithoutFocus();
        Require(!bench.AlwaysOnTop && !editor.Topmost && !settings.Topmost &&
            (Win.Style(editor.Hwnd) & 8) == 0 && (Win.Style(settings.Hwnd) & 8) == 0 &&
            !LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).AlwaysOnTop,
            "Turning off pinning even survives raising the desktop controls and saves the preference");
        PreviewSettings(editor, settings, bench, folder);
        Click(pin);
        Require(editor.Topmost && settings.Topmost && LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).AlwaysOnTop,
            "Re-enabling pinning immediately applies to open controls");
        var legacySettings = Path.Combine(folder, "legacy-settings.json");
        File.WriteAllText(legacySettings, "{\"OutlineStrength\":75,\"InterfaceSounds\":true}");
        var migrated = LayoutFile.ReadSettings(legacySettings);
        Require(!migrated.InterfaceSounds && migrated.OutlineStrength == 75 && migrated.RestoreLayoutOnStart &&
            migrated.AlwaysOnTop && migrated.ShowClickCounts && !migrated.IntervalAsRate,
            "Legacy settings get the quiet default and the startup layout preference");
        var sound = FindNamed<Button>(settings, "切换界面音效");
        var volume = FindNamed<Slider>(settings, "界面音效音量");
        Require(!bench.InterfaceSounds && Equals(sound.Content, "已关闭") && !volume.IsEnabled &&
            (int)volume.Value == AppSettings.DefaultInterfaceVolume, "Sound starts disabled with a quiet volume setting");
        var cues = (long[])typeof(UiSounds).GetField("lastCue",
            BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var muted = (long[])cues.Clone();
        UiSounds.Click();
        UiSounds.Key();
        Require(muted.SequenceEqual(cues), "Muting suppresses both types of cue");
        Click(sound);
        volume.Value = 44;
        await Wait(() => LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).InterfaceSoundVolume == 44, 1000,
            "saved audio volume");
        UiSounds.Key();
        Require(bench.InterfaceSounds && volume.IsEnabled && cues[0] > muted[0] && cues[1] > muted[1],
            "Enabling audio accepts both types of cue and the volume slider persists");
        var acceptedKey = cues[1];
        UiSounds.Key();
        Require(cues[1] == acceptedKey, "Rapid typing coalesces audio feedback");
        await Task.Delay(90);
        var lastClick = cues[0];
        Click(Glass.Button("普通按钮"));
        Require(cues[0] == lastClick, "Ordinary buttons do not request audio feedback");
        volume.Value = 0;
        UiSounds.Click();
        Require(cues[0] == lastClick, "Zero audio volume suppresses clicks without changing the toggle");
        Click(sound);
        Require(!volume.IsEnabled && !LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).InterfaceSounds,
            "Turning interface sound off disables the volume control and saves the preference");
        var restore = FindNamed<Button>(settings, "切换启动时恢复布局");
        Require(bench.RestoreLayoutOnStart && Equals(restore.Content, "已开启"), "Last-layout restoration starts enabled");
        Click(restore);
        Require(!LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).RestoreLayoutOnStart, "Layout restoration can be disabled");
        Click(restore);
        Require(FindButton(settings, "导出源码") != null, "Settings provides a source archive export action");
        var pause = FindNamed<Button>(settings, "切换调试时自动暂停");
        Require(bench.PauseOthersWhileEditing && Equals(pause.Content, "已开启"), "Automatic editing pause defaults to enabled");
        var slider = FindNamed<Slider>(settings, "窗口弧光强度");
        Require(slider != null && slider.Value == 100, "The outline slider starts at the original bright setting");
        slider.Value = 43;
        var outlines = Read<Dictionary<IntPtr, WindowOutline>>(bench, "outlines");
        await Wait(() => outlines.ContainsKey(target.Window) && Read<int>(outlines[target.Window], "lastStrength") == 43,
            850, "live outline brightness change");
        var parts = Read<IList>(outlines[target.Window], "segments");
        Require(((SolidColorBrush)Read<Pen[]>(parts[0], "Glow").Last().Brush).Color.A < 140,
            "The outline slider changes the visible outline intensity immediately");
        slider.Value = 0;
        Require(outlines.Count == 0, "Zero strength immediately closes every target outline");
        var settingsFile = Path.Combine(folder, "设置.json");
        await Wait(() => LayoutFile.ReadSettings(settingsFile).OutlineStrength == 0, 900, "saved zero glow preference");
        slider.Value = 100;
        await TypeNumber(settings, TimingSurface(FindNamed<TextBox>(settings, "间隔浮动")), "24");
        await TypeNumber(settings, TimingSurface(FindNamed<TextBox>(settings, "自动停止时限")), "27");
        Click(FindButton(settings, "应用"));
        var layout = (SavedLayout)Invoke(bench, "CaptureLayout");
        var layoutPath = Path.Combine(folder, "timing-options.clicker.json");
        LayoutFile.Write(layoutPath, layout);
        var stored = LayoutFile.Read(layoutPath).Jobs[0];
        Require(stored.IntervalVariation == 24 && stored.RunSeconds == 27,
            "Both advanced timing options save and round-trip with the selected job");
        await Task.Delay(140);
        Render(Path.Combine(folder, "settings.png"), 409, (int)settings.Height + 33, Place((FrameworkElement)settings.Content, 16, 14));
        task.IntervalVariation = task.RunSeconds = 0;
        Click(FindNamed<Button>(settings, "查看使用教程"));
        Require(Read<GuideWindow>(bench, "guide") != null, "The tutorial can be reopened from the settings gear");
        Read<GuideWindow>(bench, "guide").Close();

        var profileDirectory = Path.Combine(folder, "配置");
        Directory.CreateDirectory(profileDirectory);
        var kept = Path.Combine(profileDirectory, "保留的配置.clicker.json");
        var discarded = Path.Combine(profileDirectory, "待删除的配置.clicker.json");
        LayoutFile.Write(kept, layout);
        LayoutFile.Write(discarded, layout);
        var confirmation = new TaskCompletionSource<bool>();
        var observeProfiles = settings.Dispatcher.BeginInvoke(new Action(async () =>
        {
            ProfileDialog profiles = null;
            try
            {
                await Wait(() => Application.Current.Windows.OfType<ProfileDialog>().Any(w => w.IsVisible), 900, "profile dialog on the gear path");
                profiles = Application.Current.Windows.OfType<ProfileDialog>().Single(w => w.IsVisible);
                var list = FindNamed<ListBox>(profiles, "已保存的配置");
                list.SelectedItem = "待删除的配置";
                var delete = FindNamed<Button>(profiles, "删除选中的配置");
                CheckButtonRow(profiles, "取消", "切换");
                Click(delete);
                await Task.Delay(120);
                Require(File.Exists(discarded), "Selecting delete waits for confirmation");
                CheckButtonRow(profiles, "保留", "确认删除");
                RenderDialog(folder, "profile-delete.png", profiles);
                Require(!FindButton(profiles, "切换").IsVisible && !delete.IsEnabled,
                    "The active delete confirmation exposes only its own decisions");
                Click(FindButton(profiles, "保留"));
                Require(profiles.IsVisible && delete.IsEnabled && (string)list.SelectedItem == "待删除的配置" && File.Exists(discarded),
                    "Cancel returns from deletion to the same selected profile");
                Click(delete);
                SendKey(profiles, Key.Escape, Keyboard.PreviewKeyDownEvent);
                Require(profiles.IsVisible && (string)list.SelectedItem == "待删除的配置" && File.Exists(discarded),
                    "Escape leaves the nested confirmation without closing the profile browser");
                Click(delete);
                Click(FindButton(profiles, "确认删除"));
                Require(!File.Exists(discarded) && File.Exists(kept) && list.Items.Count == 1, "Profile deletion removes only the selected saved file");
                Click(FindButton(profiles, "取消"));
                Require(!profiles.IsVisible && settings.IsVisible, "Cancel from the profile browser returns to the settings that opened it");
                confirmation.SetResult(true);
            }
            catch (Exception error) { confirmation.SetException(error); }
            finally { if (profiles != null && profiles.IsVisible) profiles.Close(); }
        }));
        Click(FindButton(settings, "切换配置"));
        await observeProfiles.Task;
        await confirmation.Task;

        Require(bench.ChangeEmergencyKey("Ctrl+Shift+F11") == null && bench.EmergencyKeyAvailable &&
            LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).EmergencyKey == "Ctrl+Shift+F11", "An independent emergency hotkey registers and persists");
        bench.StartOne(task);
        await Wait(() => task.Worker.State.Count >= 2, 950, "timed key messages before emergency stop");
        task.Worker.TogglePause();
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused, 450, "paused job waiting for emergency stop");
        bench.SuspendShortcut();
        var native = Read<HwndSource>(bench, "messages");
        SendMessage(native.Handle, 0x0312, new IntPtr(3), HotkeyArguments("Ctrl+Shift+F12"));
        Require(task.Worker.State.Phase == RunPhase.Paused, "A stale chord cannot trigger the emergency binding");
        SendMessage(native.Handle, 0x0312, new IntPtr(3), HotkeyArguments(bench.EmergencyKeyText));
        await Wait(() => !task.Worker.State.HasSession, 750, "independent emergency stop while normal hotkeys are suspended");
        Require(task.Worker.State.Phase == RunPhase.Stopped && task.Target.Window == target.Window,
            "Emergency stop ends a paused job and keeps its target and settings");
        bench.ResumeShortcut();
        Click(pause);
        Require(!bench.PauseOthersWhileEditing && !LayoutFile.ReadSettings(settingsFile).PauseOthersWhileEditing,
            "The editing-pause preference can be disabled and saved");
        settings.Close();
        bench.DismissEditor();
    }

    private static async Task CheckPassiveControls(Workbench bench, TargetBinding receiver, string seenText, string folder)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var home = task.Home;
        var pointer = new ScreenPoint(0, 0);
        var center = (ScreenPoint)typeof(Workbench).GetMethod("FirstHome", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { task.Orb, pointer });
        var orbOffset = task.Orb.CenterOffset;
        var screen = Glass.Screen(pointer).Bounds;
        Require(center.X + orbOffset.X == screen.Left + screen.Width / 2 && center.Y + orbOffset.Y == screen.Top + screen.Height / 2,
            "The center of a fresh sphere is the center of its display");

        await Wait(() => task.Orb.IsVisible, 900, "single orb before direct capture");
        task.Target = null;
        if (!PostMessage(receiver.Window, 0x803a, new IntPtr(13), IntPtr.Zero))
            throw new InvalidOperationException("Could not ask the receiver to create its edit control.");
        await Wait(() => File.Exists(seenText), 5000, "native editable receiver");
        var nativeEdit = Win.ChildWindowFromPointEx(receiver.Window, new ScreenPoint(78, 51), 0);
        Win.Rectangle editBounds;
        if (nativeEdit == IntPtr.Zero || nativeEdit == receiver.Window || !Win.GetClientRect(nativeEdit, out editBounds))
            throw new InvalidOperationException("The native edit control did not expose its client rectangle.");
        var anchor = new ScreenPoint(editBounds.Width / 3, editBounds.Height / 4);
        Require(editBounds.Width > 30 && editBounds.Height > 10 && Win.ClientToScreen(nativeEdit, ref anchor),
            "The native edit control has an exact screen location");
        Func<int> receivedCharacters = () => SendMessage(nativeEdit, 0x000E, IntPtr.Zero, IntPtr.Zero).ToInt32();
        task.Orb.TargetDragged(anchor);
        Require(bench.LocatorVisible && Read<TaskPanel>(bench, "panel") == null, "Dragging the unbound sphere launches the reticle directly");
        task.Orb.TargetReleased(anchor);
        var editor = Read<TaskPanel>(bench, "panel");
        Require(editor != null && task.Target.Window == receiver.Window && task.Target.HasAnchor,
            "Releasing the sphere's reticle binds the window and opens its editor");
        var foreground = Win.GetForegroundWindow();
        Require(editor.FocusProtected && (Win.Style(editor.Hwnd) & Win.NoActivate) != 0 &&
            SendMessage(editor.Hwnd, 0x21, IntPtr.Zero, IntPtr.Zero) == new IntPtr(3), "The windowed task panel accepts clicks without activation");
        bench.DrawLocator(task, anchor);
        var marker = Read<Locator>(bench, "locator");
        Require(marker.Center.X == anchor.X && marker.Center.Y == anchor.Y, "Direct dragging from the reticle control tracks the pointer");
        bench.FinishDrawLocator(task, anchor);
        var grip = (FrameworkElement)marker.Content;
        var drag = Read<PointerDrag>(marker, "pointer");
        grip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        await Wait(() => Read<TimeSpan>(drag, "lastFrame") != TimeSpan.MinValue, 750, "active drag compositor frame");
        var nextPixel = new ScreenPoint(anchor.X + 9, anchor.Y + 5);
        Invoke(drag, "Travel", nextPixel);
        var releasePixel = new ScreenPoint(anchor.X + 17, anchor.Y + 7);
        Require(marker.Center.X == nextPixel.X && marker.Center.Y == nextPixel.Y, "The grabbed reticle centers directly on each new pointer pixel");
        Invoke(drag, "Finish", releasePixel);
        Require(!PointerDrag.InProgress, "Releasing the reticle stops drag-frame tracking");
        ScreenPoint actual;
        Require(task.Target.ScreenAnchor(out actual) && actual.X == releasePixel.X && actual.Y == releasePixel.Y,
            "The grabbed reticle binds the actual release pixel");
        bench.StartOne(task);
        try { await Wait(() => receivedCharacters() >= 2, 1800, "native edit control received the posted keys"); }
        catch (InvalidOperationException error)
        {
            var state = task.Worker.State;
            var info = task.Worker.LatestDiagnostics();
            throw new InvalidOperationException(error.Message + " (" + state.Phase + ", " + state.Count +
                " cycles, " + state.Detail + ", last outcome " + info.End + ", bound " + task.Target.Window +
                ", receiver " + receiver.Window + ", edit " + nativeEdit + ")", error);
        }
        Click(FindNamed<Button>(editor, "设置"));
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var previousLength = receivedCharacters();
        await Wait(() => receivedCharacters() > previousLength + 1, 1600, "native text output while settings are open");
        Require(settings.FocusProtected && Win.GetForegroundWindow() == foreground,
            "The selected native text field continues to receive output while the settings window stays inactive");
        settings.Close();
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession, 800, "stop the native text fixture output");

        Click(FindButton(editor, "录制"));
        var recorder = Application.Current.Windows.OfType<RecordPanel>().Single(w => w.IsVisible);
        OverlayKey('J');
        OverlayKey('J', 0x101);
        await Wait(() => recorder.Value == "J", 700, "scoped non-activating recording");
        Require(recorder.FocusProtected && Win.GetForegroundWindow() == foreground, "Recording keys does not activate the recorder");
        Click(FindButton(recorder, "完成录制"));
        Require(task.Action == "J" && OverlayCapture() == null, "Closing the recorder releases its scoped input listener");
        task.Action = "K";
        task.Target = receiver;
        PostMessage(receiver.Window, 0x803a, new IntPtr(14), IntPtr.Zero);

        editor.Move(new ScreenPoint(home.X < screen.Left + screen.Width / 2 ? screen.Right - 460 : screen.Left + 80,
            screen.Top + 80));
        var origin = editor.Position;
        var left = Math.Min(origin.X, home.X) - 20;
        var top = Math.Min(origin.Y, home.Y) - 20;
        var width = Math.Max(origin.X + 380, home.X + 170) - left + 20;
        var height = Math.Max(origin.Y + 395, home.Y + 125) - top + 20;
        Render(Path.Combine(folder, "fold-1.png"), width, height, Place(editor.Card, origin.X - left, origin.Y - top));
        bench.DismissEditor();
        var motion = Read<IList>(bench, "motions").Cast<object>().Single(item => Read<GlassWindow>(item, "Window") == task.Orb);
        var from = Read<ScreenPoint>(motion, "From");
        var to = Read<ScreenPoint>(motion, "To");
        Require(Math.Abs(from.X + orbOffset.X - (origin.X + editor.Width * editor.Scale / 2)) < 3 && to.X == home.X && to.Y == home.Y &&
            (Math.Abs(from.X - to.X) > 30 || Math.Abs(from.Y - to.Y) > 30), "The fold flies from the editor center to the saved sphere position");
        await Task.Delay(160);
        var between = task.Orb.Position;
        Render(Path.Combine(folder, "fold-2.png"), width, height, Place(editor.Card, origin.X - left, origin.Y - top),
            Place((FrameworkElement)task.Orb.Content, between.X - left, between.Y - top));
        await Wait(() => task.Orb.Position.X == home.X && task.Orb.Position.Y == home.Y, 1150, "fold animation reaches the saved position");
        Render(Path.Combine(folder, "fold-3.png"), width, height, Place((FrameworkElement)task.Orb.Content, home.X - left, home.Y - top));
        Require(task.Orb.IsVisible && Win.GetForegroundWindow() == foreground, "The landing keeps the orb accessible and the foreground unchanged");
    }

    private static async Task CheckLiveEdits(Workbench bench, TargetBinding target, string log, string folder)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var savedAction = task.Action;
        var savedInterval = task.Interval;
        task.Action = "L";
        task.Interval = "1000";
        task.Target = target;
        task.Orb.Tapped();
        var editor = Read<TaskPanel>(bench, "panel");
        var bind = Read<Button>(editor, "bind");
        var check = Read<FrameworkElement>(editor, "actionCheck");
        var interval = Read<StackPanel>(editor, "interval");
        var surface = (Border)interval.Children[1];
        var box = ((Grid)surface.Child).Children.OfType<TextBox>().Single();
        var unit = ((Grid)surface.Child).Children.OfType<TextBlock>().Single();
        var intervalCheck = ((Grid)surface.Child).Children.OfType<System.Windows.Shapes.Path>().Single();
        var start = ReadLog(log).Length;
        bench.StartOne(task);
        await Wait(() => task.Worker.State.Count == 1 && ReadLog(log).Skip(start).Any(row => row.StartsWith("256 76 ")),
            1400, "first L before changing the interval");

        OpenNumeric(editor, surface);
        foreach (var key in "45.125") OverlayKey(key == '.' ? 0xBE : key);
        await Wait(() => box.Text == "45.125", 550, "typed fractional milliseconds");
        MouseDown(editor.Card);
        Require(task.Interval == "45.125" && !OverlayInput.Editing(surface),
            "Clicking a blank area commits the field (" + task.Interval + " / " + OverlayInput.Editing(surface) + ")");
        await Wait(() => intervalCheck.Opacity > .9, 450, "green check after clicking outside the field");
        await Wait(() => task.Worker.State.Count >= 6, 750, "fractional interval takes effect during the running task");
        Require(task.Snapshot(false).Interval == 45.125m, "The live millisecond value is also saved as a decimal");

        var before = task.Worker.State.Count;
        Click(bind);
        WithNoModifiers(() => MouseDown(bind));
        var bindingRecorded = task.Action == "左键" && OverlayCapture() == null;
        Require(bindingRecorded, "Clicking the binding control again records left mouse" +
            (bindingRecorded ? "" : " (action " + task.Action + ", modifiers " + Keyboard.Modifiers +
                ", captured " + (OverlayCapture() != null) + ")"));
        await Wait(() => check.Opacity > .9, 450, "green check after changing the binding");
        await Wait(() => task.Worker.State.Count >= before + 4 && ReadLog(log).Skip(start).Any(row => row.StartsWith("513 ")),
            900, "mouse output after changing a running L task");
        var output = ReadLog(log).Skip(start).ToArray();
        var mouseAt = Array.FindIndex(output, row => row.StartsWith("513 "));
        Require(mouseAt > 0 && !output.Skip(mouseAt).Any(row => row.StartsWith("256 76 ")) &&
            output.Take(mouseAt).Count(row => row.StartsWith("256 76 ")) == output.Take(mouseAt).Count(row => row.StartsWith("257 76 ")),
            "Running L switches to left mouse only after the old key has been released");

        Click(bind);
        OverlayKey('L');
        await Wait(() => task.Action == "L" && ReadLog(log).Skip(start + output.Length).Any(row => row.StartsWith("256 76 ")),
            850, "switch back to L through the key field");
        task.Worker.TogglePause();
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused, 750, "pause before rebinding L");
        var pausedAt = ReadLog(log).Length;
        var pausedCount = task.Worker.State.Count;
        Click(bind);
        WithNoModifiers(() => MouseDown(bind));
        await Task.Delay(140);
        Require(task.Action == "左键" && task.Worker.State.Phase == RunPhase.Paused &&
            task.Worker.State.Count == pausedCount && ReadLog(log).Length == pausedAt,
            "Rebinding a paused task keeps it paused with its original progress");
        task.Worker.TogglePause();
        await Wait(() => task.Worker.State.Count >= pausedCount + 3, 850, "resume with the newly bound mouse button");
        Require(ReadLog(log).Skip(pausedAt).Any(row => row.StartsWith("513 ")) &&
            !ReadLog(log).Skip(pausedAt).Any(row => row.StartsWith("256 76 ")),
            "Resuming uses the replacement mouse binding");

        Click(FindNamed<Button>(editor, "设置"));
        await Task.Delay(180);
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var counts = FindNamed<Button>(settings, "切换显示连点次数");
        var speed = FindNamed<Button>(settings, "切换发送间隔单位");
        Require(Equals(counts.Content, "已开启") && Equals(speed.Content, "毫秒"),
            "Count and timing settings start with counts and milliseconds");
        Click(counts);
        Click(speed);
        var persisted = LayoutFile.ReadSettings(Path.Combine(folder, "设置.json"));
        Require(!persisted.ShowClickCounts && persisted.IntervalAsRate && unit.Text == "次/秒" &&
            task.Snapshot(false).Interval == 45.125m, "Unit and count changes persist without changing the running speed");
        settings.Close();
        OpenNumeric(editor, surface);
        foreach (var key in "12.5") OverlayKey(key == '.' ? 0x6E : key);
        OverlayKey(13);
        await Wait(() => task.Interval == "80" && box.Text == "12.5", 750, "entering decimal clicks per second");
        await Wait(() => intervalCheck.Opacity > .9, 450, "green check after entering clicks per second");
        Require(intervalCheck.Opacity > .9 && task.Snapshot(false).Interval == 80m,
            "12.5 clicks per second converts to 80 milliseconds");
        Click(FindNamed<Button>(editor, "设置"));
        await Task.Delay(160);
        settings = Read<SettingsDialog>(bench, "settingsDialog");
        Render(Path.Combine(folder, "live-controls.png"), 786, 474, Place(editor.Card, 20, 29),
            Place((FrameworkElement)settings.Content, 394, 20));
        Click(FindNamed<Button>(settings, "切换发送间隔单位"));
        Require(unit.Text == "ms" && box.Text == "80" && task.Snapshot(false).Interval == 80m,
            "Switching back to milliseconds retains the same speed");
        settings.Close();
        bench.DismissEditor();
        await Wait(() => task.Orb.IsVisible &&
            AutomationProperties.GetName(Read<FrameworkElement>(task.Orb, "badge")).Contains("连点中"),
            1000, "hide running counts on the floating orb");
        Require(!AutomationProperties.GetName(Read<FrameworkElement>(task.Orb, "badge")).Contains(" 次") &&
            Read<System.Windows.Forms.NotifyIcon>(bench, "tray").Text.EndsWith("连点中"),
            "Count-off mode shows only the running status in the badge and tray");
        bench.ChangeShowClickCounts(true);
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession, 800, "finish live edit checks");
        task.Action = savedAction;
        task.Interval = savedInterval;
    }

    private static async Task CheckActionEditorAndHotkeys(Workbench bench, TargetBinding target, string folder)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        task.Orb.Tapped();
        var editor = Read<TaskPanel>(bench, "panel");
        Click(Read<Button>(editor, "editAction"));
        var action = Read<GlassWindow>(editor, "actionWindow");
        var hotkeyWindow = Read<HwndSource>(bench, "messages");
        var hideChord = HotkeyArguments(bench.OverlayKeyText);
        Require(Read<Border>(action, "stepFrame").IsVisible, "New action editors open in the visual step view");
        Click(Read<Button>(action, "textMode"));
        var field = Read<TextBox>(action, "field");
        var apply = Read<Button>(action, "apply");
        field.Text = "K @40%,50%";
        Require(!apply.IsEnabled && task.Action != field.Text, "The action editor prevents saving an invalid keyboard position");
        field.Select(2, 3);
        SendMessage(hotkeyWindow.Handle, 0x0312, new IntPtr(2), HotkeyArguments("F8"));
        Require(action.IsVisible, "An earlier overlay chord cannot hide the current editor");
        SendMessage(hotkeyWindow.Handle, 0x0312, new IntPtr(2), hideChord);
        Require(!action.IsVisible && !editor.IsVisible, "The registered visibility shortcut works while an action is being edited");
        SendMessage(hotkeyWindow.Handle, 0x0312, new IntPtr(2), hideChord);
        editor = Read<TaskPanel>(bench, "panel");
        action = Read<GlassWindow>(editor, "actionWindow");
        field = Read<TextBox>(action, "field");
        apply = Read<Button>(action, "apply");
        Require(action.IsVisible && field.Text == "K @40%,50%" && field.SelectionStart == 2 && field.SelectionLength == 3 &&
            !apply.IsEnabled && task.Action != field.Text,
            "Restoring the overlay resumes the invalid action draft and selection without committing it");
        field.Text = "左键 @25%,50% [按住 33.5ms]\n等待 55ms\n右键 @75%,50%";
        Require(apply.IsEnabled, "The editor accepts positioned mouse steps and decimal holds");
        Click(FindNamed<Button>(editor, "从窗口列表选择"));
        Require(ReferenceEquals(Read<GlassWindow>(editor, "actionWindow"), action) &&
            Read<GlassWindow>(editor, "targetWindow") == null && field.Text.StartsWith("左键"),
            "A parallel entry returns to the open action editor and keeps the draft");
        RenderDialog(folder, "action-text.png", action);
        Click(Read<Button>(action, "stepMode"));
        var steps = Read<ListBox>(action, "steps");
        steps.SelectedIndex = 1;
        Click(Read<Button>(action, "up"));
        Require(steps.Items.Count == 3 && field.Text.StartsWith("等待 55ms") && steps.SelectedIndex == 0,
            "The visual editor reorders an existing step while retaining its timing");
        Click(Read<Button>(action, "copy"));
        Require(steps.Items.Count == 4 && steps.SelectedIndex == 1, "Duplicated visual steps keep their selection in the sequence");
        Click(Read<Button>(action, "remove"));
        Require(steps.Items.Count == 3 && field.Text.Contains("右键 @75%,50%"), "Removing the clone preserves the other visual steps");
        await Task.Delay(120);
        action.UpdateLayout();
        CheckButtonRow(action, "步骤", "文本");
        CheckButtonRow(action, "上移", "下移", "复制", "删除", "加左键", "加等待");
        CheckButtonRow(action, "取消", "保存动作");
        RenderDialog(folder, "action-editor.png", action);
        RenderDialog(folder, "action-editor-150.png", action, 1.5);
        Click(apply);
        Require(task.Action.Contains("@25%,50%") && task.Action.Contains("等待 55ms") &&
            task.Snapshot(false).Action == task.Action && !action.IsVisible,
            "Saving in the action editor applies the canonical sequence to the normal task");
        Click(Read<Button>(editor, "editAction"));
        var cancelledAction = Read<GlassWindow>(editor, "actionWindow");
        Read<TextBox>(cancelledAction, "field").Text = "K";
        SendKey(cancelledAction, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(!cancelledAction.IsVisible && editor.IsVisible && task.Action.Contains("@25%,50%"),
            "Escape closes only the action editor and leaves the saved action in place");
        Click(FindNamed<Button>(editor, "从窗口列表选择"));
        var picker = Read<GlassWindow>(editor, "targetWindow");
        var chosen = Read<ListBox>(picker, "list");
        var query = Read<TextBox>(picker, "search");
        var bind = Read<Button>(picker, "apply");
        Require(((WindowPicker.Choice)chosen.SelectedItem).Window == task.Target.Window,
            "Reopening the target picker selects the bound window");
        query.Text = "A window title that cannot match";
        Require(chosen.Items.Count == 0 && !bind.IsEnabled, "Window search disables binding when there are no matches");
        RenderDialog(folder, "target-empty.png", picker);
        Click(FindButton(picker, "取消"));
        Require(!picker.IsVisible && editor.IsVisible && task.Target.Window == target.Window,
            "Cancelling the window picker preserves the parent task and its target");
        Click(FindNamed<Button>(editor, "从窗口列表选择"));
        picker = Read<GlassWindow>(editor, "targetWindow");
        chosen = Read<ListBox>(picker, "list");
        query = Read<TextBox>(picker, "search");
        bind = Read<Button>(picker, "apply");
        query.Text = "Clicker UI QA";
        Require(chosen.Items.Count == 1 && chosen.SelectedItem.ToString().Contains("PID") && bind.IsEnabled,
            "The target list displays a searchable, disambiguated candidate");
        var selected = (WindowPicker.Choice)chosen.SelectedItem;
        query.Text = "ＰＩＤ：" + String.Concat(selected.ProcessId.Select(value => (char)(value + ('０' - '0'))));
        Require(chosen.Items.Count == 1 && ((WindowPicker.Choice)chosen.SelectedItem).Window == target.Window,
            "Pasting a fullwidth PID label matches the exact process");
        query.Text = selected.ProcessName + " Clicker";
        Require(!String.IsNullOrEmpty(selected.ProcessName) && chosen.Items.Count == 1 &&
            ((WindowPicker.Choice)chosen.SelectedItem).Window == target.Window,
            "Process names are shown and combine with window titles during search");
        SendKey(query, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(picker.IsVisible && query.Text == "", "Escape first clears the search without leaving the window picker");
        query.Text = "Clicker UI QA";
        SendMessage(hotkeyWindow.Handle, 0x0312, new IntPtr(2), hideChord);
        Require(!picker.IsVisible, "The visibility shortcut hides the target picker");
        SendMessage(hotkeyWindow.Handle, 0x0312, new IntPtr(2), hideChord);
        editor = Read<TaskPanel>(bench, "panel");
        picker = Read<GlassWindow>(editor, "targetWindow");
        query = Read<TextBox>(picker, "search");
        chosen = Read<ListBox>(picker, "list");
        bind = Read<Button>(picker, "apply");
        Require(picker.IsVisible && query.Text == "Clicker UI QA" &&
            ((WindowPicker.Choice)chosen.SelectedItem).Window == target.Window,
            "Restoring the overlay resumes the window query and selected window");
        await CheckPickerSelection(picker, target.Window, folder);
        await Task.Delay(120);
        picker.UpdateLayout();
        CheckButtonRow(picker, "取消", "绑定窗口");
        RenderDialog(folder, "target-picker.png", picker);
        RenderDialog(folder, "target-picker-150.png", picker, 1.5);
        var anchor = new ScreenPoint(45, 65);
        Require(Win.ClientToScreen(target.Window, ref anchor), "The target has a native client anchor");
        var anchored = TargetBinding.Create(target.Window, anchor);
        Require(anchored != null && anchored.HasAnchor, "The target can be selected with a precise anchor");
        task.Target = anchored;
        Click(bind);
        Require(ReferenceEquals(task.Target, anchored) && !picker.IsVisible && editor.IsVisible,
            "Confirming the same window retains its existing anchor and returns to the task");
        task.Action = "K";
        task.Target = target;
        task.Interval = "80";
        task.Infinite = true;
        Require(bench.ChangeAdditionalShortcut(task, bench.ShortcutText) != null && task.Hotkey == null,
            "A task hotkey rejects the configured group start chord");
        Require(bench.ChangeAdditionalShortcut(task, "Ctrl+Alt+F7") == null && task.HotkeyRegistered &&
            bench.ChangeAdditionalShortcut(null, "Ctrl+Alt+F5") == null && bench.GroupPauseKeyAvailable,
            "The per-task and group pause shortcuts register independently");
        var native = Read<HwndSource>(bench, "messages");
        SendMessage(native.Handle, 0x0312, new IntPtr(1), HotkeyArguments("Alt+F6"));
        Require(!task.Worker.State.HasSession, "A queued message for a replaced group binding cannot start the task");
        Func<Shortcut, IntPtr> packed = key => new IntPtr((key.Key << 16) | (int)key.Modifiers);
        SendMessage(native.Handle, 0x0312, new IntPtr(100 + task.Color), packed(task.Hotkey));
        await Wait(() => task.Worker.State.Count >= 1, 950, "task hotkey starts output");
        var outside = new ScreenPoint((int)SystemParameters.VirtualScreenLeft - 1400, (int)SystemParameters.VirtualScreenTop - 850);
        editor.Move(outside, false);
        Require(!FitsWorkingArea(editor), "The display fixture moves the editor outside the work area");
        var beforeRecovery = task.Worker.State.Count;
        Invoke(bench, "DisplaySettingsChanged", bench, EventArgs.Empty);
        await Wait(() => FitsWorkingArea(editor), 1550, "display change recovers the editor");
        Require(ReferenceEquals(Read<TaskPanel>(bench, "panel"), editor) && task.Worker.State.Count >= beforeRecovery &&
            task.Worker.State.Running, "Display recovery brings the same editor back while output continues");
        editor.Move(outside, false);
        Invoke(bench, "ShowFromTray");
        Require(FitsWorkingArea(editor), "Showing the workspace from the tray recovers a stranded visible panel");
        SendMessage(native.Handle, 0x0312, new IntPtr(4), packed(Shortcut.Parse("Ctrl+Alt+F5")));
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused, 800, "group hotkey pauses output");
        var count = task.Worker.State.Count;
        SendMessage(native.Handle, 0x0312, new IntPtr(4), packed(Shortcut.Parse("Ctrl+Alt+F5")));
        await Wait(() => task.Worker.State.Count > count, 800, "group hotkey resumes output");
        Require(task.Snapshot(false).Hotkey == "Ctrl+Alt+F7" &&
            LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).GroupPauseHotkey == "Ctrl+Alt+F5",
            "The group pause key resumes the same run and both shortcut types are saved");
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession, 800, "finish additional shortcut checks");
        bench.ChangeAdditionalShortcut(task, null);
        bench.ChangeAdditionalShortcut(null, null);
        task.Name = "Private QA label";
        task.SkipGroupStart = true;
        task.Delay = "2000";
        task.ContinuousHold = true;
        Invoke(bench, "ToggleAll");
        Require(!task.Worker.State.HasSession, "A task excluded from group start remains idle");
        Require(bench.ChangeAdditionalShortcut(task, "Ctrl+Alt+F7") == null, "fixture for trial trigger");
        bench.ChangeTaskShortcutMode(task, TaskShortcutMode.Once);
        SendMessage(native.Handle, 0x0312, new IntPtr(100 + task.Color), packed(task.Hotkey));
        await Wait(() => task.Worker.State.Phase == RunPhase.Complete, 850, "run one immediate trial");
        Require(task.Worker.State.Count == 1 && task.Delay == "2000" && task.ContinuousHold && task.Snapshot(false).Name == task.Name &&
            task.Snapshot(false).HotkeyMode == TaskShortcutMode.Once,
            "The trial sends one cycle immediately and preserves name, startup delay and continuous hold settings");
        bench.ShowDiagnostics(editor);
        var diagnostics = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
        var report = (string)Invoke(diagnostics, "BuildExport", false);
        Require(report.Contains("已达次数") && report.Contains("1 轮") &&
            !report.Contains(task.Name) && !report.Contains(target.Name), "Diagnostics display recent outcomes without including names from the target or task");
        await Task.Delay(120);
        CheckButtonRow(diagnostics, "详情", "复制", "导出…", "关闭");
        RenderDialog(folder, "diagnostics.png", diagnostics);
        Click(FindButton(diagnostics, "关闭"));
        Require(!diagnostics.IsVisible && editor.IsVisible, "Closing diagnostics retains its task panel");
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        settings.UpdateLayout();
        var name = FindNamed<TextBox>(settings, "任务名称");
        var committed = task.Name ?? "";
        name.Text = "未应用的名称";
        SendKey(name, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(settings.IsVisible && name.Text == committed, "Escape first cancels the unsaved task name in place");
        SendKey(name, Key.Escape, Keyboard.KeyDownEvent);
        Require(!settings.IsVisible && editor.IsVisible && (task.Name ?? "") == committed,
            "A second Escape leaves settings and keeps the committed name");
        bench.ChangeTaskShortcutMode(task, TaskShortcutMode.Toggle);
        bench.ChangeAdditionalShortcut(task, null);
        var now = new DateTimeOffset(2026, 11, 28, 17, 30, 0, TimeSpan.Zero);
        Require(StartTimeDialog.Next(TimeSpan.FromHours(18), now, TimeZoneInfo.Utc).Day == 28 &&
            StartTimeDialog.Next(TimeSpan.FromHours(16), now, TimeZoneInfo.Utc).Day == 29,
            "Scheduled launch selects the next occurrence of a local clock time");
        var scheduleCheck = new TaskCompletionSource<bool>();
        var observeSchedule = editor.Dispatcher.BeginInvoke(new Action(async () =>
        {
            StartTimeDialog schedule = null;
            try
            {
                await Wait(() => editor.OwnedWindows.OfType<StartTimeDialog>().Any(dialog => dialog.IsVisible), 1500,
                    "scheduled start dialog on the task panel");
                schedule = editor.OwnedWindows.OfType<StartTimeDialog>().Single();
                CheckButtonRow(schedule, "取消", "预约启动");
                RenderDialog(folder, "start-time.png", schedule);
                Click(FindButton(schedule, "取消"));
                Require(!schedule.IsVisible && editor.IsVisible && !task.Worker.State.HasSession,
                    "Cancelling a scheduled start returns to the same task without starting it");
                scheduleCheck.SetResult(true);
            }
            catch (Exception error) { scheduleCheck.SetException(error); }
            finally { if (schedule != null && schedule.IsVisible) schedule.Close(); }
        }));
        bench.ScheduleStart(task, editor);
        await observeSchedule.Task;
        await scheduleCheck.Task;
        task.Infinite = false;
        task.Count = "1";
        task.ContinuousHold = false;
        Invoke(bench, "StartJobs", new[] { task }, false, null, 120, RunSource.Scheduled, null, null, null, null, null);
        await Wait(() => task.Worker.State.Phase == RunPhase.Complete, 850, "scheduled launch uses its delay override");
        Require(task.Worker.State.Count == 1 && task.Delay == "2000",
            "Scheduling uses the reserved start time without changing the job's ordinary startup delay");
        task.Name = null;
        task.SkipGroupStart = false;
        task.Delay = "0";
        task.ContinuousHold = false;
        task.Infinite = true;
    }

    private static async Task CheckPickerSelection(GlassWindow picker, IntPtr window, string folder)
    {
        var list = Read<ListBox>(picker, "list");
        var search = Read<TextBox>(picker, "search");
        var first = (WindowPicker.Choice)list.SelectedItem;
        if (!PostMessage(window, 0x803a, new IntPtr(8), IntPtr.Zero))
            throw new InvalidOperationException("The additional receiver could not open.");
        try
        {
            await Wait(() => Win.TopWindows().Any(handle =>
            {
                uint pid;
                return handle != window && Win.Thread(handle, out pid) != 0 && pid == first.Process &&
                    Win.Eligible(handle) && Win.Title(handle).Contains("Minecraft");
            }), 1500, "second window of the same process");
            Click(FindButton(picker, "刷新"));
            search.Text = first.ProcessName;
            Require(list.Items.Count == 2, "Process name search shows both windows of a native process");
            list.SelectedIndex = 0;
            SendKey(search, Key.Down, Keyboard.PreviewKeyDownEvent);
            Require(list.SelectedIndex == 1, "Down in the search box selects the next result without leaving the field");
            var picked = (WindowPicker.Choice)list.SelectedItem;
            search.Text = ((WindowPicker.Choice)list.Items[0]).Title;
            Require(list.Items.Count == 1 && ((WindowPicker.Choice)list.SelectedItem).Window != picked.Window,
                "A narrow query shows an available alternate row");
            search.Text = first.ProcessName;
            Click(FindButton(picker, "刷新"));
            Require(((WindowPicker.Choice)list.SelectedItem).Window == picked.Window,
                "Removing a filter and refreshing restores the explicitly selected native window");
            RenderDialog(folder, "picker-multiple-150.png", picker, 1.5);
            search.Text = first.Title;
            var stale = (WindowPicker.Choice)list.SelectedItem;
            stale.Created = stale.Created == 0 ? 1ul : stale.Created - 1;
            Click(Read<Button>(picker, "apply"));
            Require(picker.IsVisible && Read<TextBlock>(picker, "message").Text.Contains("已经变化"),
                "A result whose process creation identity changed cannot be bound");
        }
        finally
        {
            PostMessage(window, 0x803a, new IntPtr(10), IntPtr.Zero);
            search.Text = first.Title;
        }
    }

    private static async Task CheckVisualAuthoring(Workbench bench, string receiverBinary, string folder)
    {
        var editor = Read<TaskPanel>(bench, "panel");
        var task = editor.Task;
        var priorTarget = task.Target;
        task.Action = "K";
        Click(Read<Button>(editor, "editAction"));
        var action = Read<GlassWindow>(editor, "actionWindow");
        var field = Read<TextBox>(action, "field");
        var list = Read<ListBox>(action, "steps");
        var first = field.Text;
        var composer = Compose(action, "等待");
        FindNamed<TextBox>(composer, "等待时长").Text = "45.125";
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("等待 45.125ms") && list.SelectedIndex == 1,
            "Visual wait adds the decimal duration and selects the new step");

        composer = Compose(action, "键盘");
        var capture = FindNamed<Button>(composer, "录入按键组合");
        Click(capture);
        Require(bench.OverlayKeyText == null, "Key capture temporarily releases the app's visibility binding");
        SendKey(composer, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(bench.OverlayKeyText != null && Read<ActionStepEditor>(action, "composer") == composer,
            "Escape ends recording before it can leave the step editor");
        Click(capture);
        SendKey(composer, Key.J, Keyboard.PreviewKeyDownEvent);
        var chord = FindNamed<TextBox>(composer, "按键组合");
        Require(chord.Text == "J" && bench.OverlayKeyText != null, "A recorded keyboard gesture is shown without consuming later shortcuts");
        FindNamed<TextBox>(composer, "等待时长").Text = "22";
        var held = FindNamed<TextBox>(composer, "按住时长");
        held.Text = "34.5";
        Click(FindNamed<Button>(composer, "切换按住时长单位"));
        Require(held.Text == "0.0345", "Changing timing units preserves the exact duration");
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("22ms J [按住 34.5ms]"), "A visual keyboard step keeps its lead time and independent hold");

        composer = Compose(action, "点击");
        Click(FindNamed<Button>(composer, "右键"));
        Click(FindButton(composer, "指定坐标"));
        Click(FindNamed<Button>(composer, "切换起点横向坐标单位"));
        FindNamed<TextBox>(composer, "起点横向坐标").Text = "40";
        FindNamed<TextBox>(composer, "起点纵向坐标").Text = "30";
        CheckButtonRow(action, "键盘", "点击", "双击", "移动");
        RenderDialog(folder, "step-click.png", action);
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("右键 @40px,30%"), "Visual clicks accept independent units for the two coordinates");

        composer = Compose(action, "双击");
        Click(FindNamed<Button>(composer, "中键"));
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("中键双击"), "Visual double-click selects the native mouse button");
        composer = Compose(action, "移动");
        Click(FindButton(composer, "指定坐标"));
        SetPixels(composer, "起点", "35", "26");
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("移动鼠标 @35px,26px"), "Visual movement stores its explicit client position");

        composer = Compose(action, "滚轮");
        Click(FindNamed<Button>(composer, "滚轮向左"));
        FindNamed<TextBox>(composer, "按键组合").Text = "Ctrl";
        var notches = FindNamed<TextBox>(composer, "滚动格数");
        notches.Text = "0";
        Require(!FindButton(composer, "加入步骤").IsEnabled && !field.Text.Contains("滚轮"),
            "An invalid wheel amount stays in the form and cannot alter its parent draft");
        RenderDialog(folder, "step-wheel-error.png", action);
        var native = Read<HwndSource>(bench, "messages");
        var hidden = HotkeyArguments(bench.OverlayKeyText);
        SendMessage(native.Handle, 0x0312, new IntPtr(2), hidden);
        SendMessage(native.Handle, 0x0312, new IntPtr(2), hidden);
        editor = Read<TaskPanel>(bench, "panel");
        action = Read<GlassWindow>(editor, "actionWindow");
        composer = Read<ActionStepEditor>(action, "composer");
        Require(composer != null && FindNamed<TextBox>(composer, "滚动格数").Text == "0" &&
            FindNamed<TextBox>(composer, "按键组合").Text == "Ctrl", "Restoring an overlay resumes the unsaved nested step form");
        field = Read<TextBox>(action, "field");
        list = Read<ListBox>(action, "steps");
        FindNamed<TextBox>(composer, "滚动格数").Text = "3";
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("Ctrl+滚轮左 [滚动 3格]"), "Visual wheel steps retain their direction, amount and chord");

        composer = Compose(action, "拖动");
        Click(FindNamed<Button>(composer, "右键"));
        SetPixels(composer, "起点", "30", "32");
        SetPixels(composer, "终点", "120", "80");
        FindNamed<TextBox>(composer, "拖动耗时").Text = "151.25";
        CheckButtonRow(action, "滚轮", "拖动", "文字", "等待");
        CheckButtonRow(action, composer, "返回", "加入步骤");
        RenderDialog(folder, "step-drag-150.png", action, 1.5);
        Invoke(action, "FitAvailableSize", 390d, 356d);
        action.UpdateLayout();
        CheckButtonRow(action, composer, "返回", "加入步骤");
        Require(action.ActualHeight <= 345 && action.ActualWidth <= 379,
            "A constrained working area retains the step editor's complete return and confirm controls");
        RenderDialog(folder, "step-compact.png", action);
        Invoke(action, "FitAvailableSize", 1000d, 800d);
        action.UpdateLayout();
        Require(action.ActualWidth >= 450 && action.ActualHeight >= 435,
            "Returning to a larger working area restores the action editor's preferred size");
        CommitStep(action, composer, "加入步骤");
        Require(field.Text.Contains("右键拖动 @30px,32px -> @120px,80px [耗时 151.25ms]"),
            "Visual dragging keeps both independent points and a decimal duration");

        composer = Compose(action, "文字");
        const string payload = "弧光；\"示例\" 😀";
        var content = FindNamed<TextBox>(composer, "要输入的文字");
        content.Text = new string('字', 129);
        Require(content.Text.Length == 129 && !FindButton(composer, "加入步骤").IsEnabled,
            "Oversized text stays editable and is rejected explicitly");
        content.Text = payload;
        CommitStep(action, composer, "加入步骤");

        var previous = field.Text;
        list.SelectedIndex = 2;
        Click(FindButton(action, "编辑步骤"));
        composer = Read<ActionStepEditor>(action, "composer");
        Require(FindNamed<TextBox>(composer, "按住时长").Text == "34.5",
            "Editing an existing step loads its exact saved values");
        FindNamed<TextBox>(composer, "按键组合").Text = "Q";
        SendKey(composer, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(action.IsVisible && Read<ActionStepEditor>(action, "composer") == null && list.SelectedIndex == 2 &&
            field.Text == previous && task.Action == first,
            "Esc cancels only the current step edit, retaining the selection and the unapplied sequence");
        Click(FindButton(action, "编辑步骤"));
        composer = Read<ActionStepEditor>(action, "composer");
        FindNamed<TextBox>(composer, "按住时长").Text = "40";
        CommitStep(action, composer, "应用修改");
        Require(list.Items.Count == 9 && field.Text.Contains("22ms J [按住 40ms]") && list.SelectedIndex == 2,
            "Applying a step edit replaces just the selected row");
        RenderDialog(folder, "step-sequence.png", action);

        CheckStepBatchEdits(action, list, field);
        Click(Read<Button>(action, "apply"));
        Require(task.ParsedAction.Steps.Length == 9 && task.ParsedAction.Steps.Last().TextInput == payload,
            "The normal save entry applies the composed Unicode sequence to the task");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + Path.Combine(folder, "visual-authoring") +
            "\" \"Step authoring receiver\"") { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            var path = Path.Combine(folder, "visual-authoring");
            try
            {
                await Wait(() => File.Exists(path + ".id") && new FileInfo(path + ".id").Length > 0, 4000, "visual authoring receiver");
                var target = TargetBinding.Create(new IntPtr(Int64.Parse(File.ReadAllText(path + ".id"))));
                bench.SelectWindowFromList(task, target);
                bench.StartTrial(task);
                await Wait(() => task.Worker.State.Phase == RunPhase.Complete, 2400, "visual authoring sequence reaches its native target");
                if (!PostMessage(target.Window, 0x803a, new IntPtr(16), new IntPtr(1)))
                    throw new InvalidOperationException("The visual authoring receiver could not drain.");
                await Wait(() => File.Exists(path + ".drain-1"), 850, "visual authoring receiver drained all native packets");
                var rows = ReadLog(path + ".log");
                var keyDown = rows.Single(row => row.StartsWith("256 74 "));
                var keyUp = rows.Single(row => row.StartsWith("257 74 "));
                var elapsed = ReceivedTime(keyDown) - ReceivedTime(rows.First(row => row.StartsWith("256 75 ")));
                Require(elapsed >= 50 && ReceivedTime(keyUp) - ReceivedTime(keyDown) >= 34,
                    "The visually composed wait and keyboard hold are observed by the native receiver");
                Win.Rectangle client;
                Win.GetClientRect(target.Window, out client);
                var mixed = (((int)(client.Height * .3)) << 16) | 40;
                Require(rows.Any(row => row.StartsWith("516 2 " + mixed + " ")) &&
                    rows.Any(row => row.StartsWith("521 ")) &&
                    rows.Any(row => row.StartsWith("512 0 " + ((26 << 16) | 35) + " ")),
                    "The native receiver sees the composed positioned click, middle double-click and mouse move");
                var wheel = rows.Single(row => row.StartsWith("526 ")).Split(' ');
                Require(unchecked((short)(Int64.Parse(wheel[1]) >> 16)) == -360 &&
                    rows.Any(row => row.StartsWith("517 0 " + ((80 << 16) | 120) + " ")),
                    "The native receiver sees three horizontal notches and a drag release at the composed endpoint");
                var text = rows.Select(row => row.Split(' ')).Where(packet => packet[0] == "258" && packet[2] == "1");
                Require(new string(text.Select(packet => (char)Int32.Parse(packet[1])).ToArray()) == payload,
                    "The native receiver reads the entered Unicode text verbatim");
            }
            finally
            {
                if (!receiver.HasExited) receiver.Kill();
                bench.SelectWindowFromList(task, priorTarget);
            }
        }
    }

    private static double ReceivedTime(string row)
    {
        return Int64.Parse(row.Split(' ')[3]) * (1000.0 / Stopwatch.Frequency);
    }

    private static ActionStepEditor Compose(GlassWindow action, string type)
    {
        Click(FindButton(action, "新增步骤"));
        var composer = Read<ActionStepEditor>(action, "composer");
        composer.UpdateLayout();
        Click(FindNamed<Button>(composer, "动作类型 " + type));
        composer.UpdateLayout();
        return composer;
    }

    private static void CommitStep(GlassWindow action, ActionStepEditor composer, string caption)
    {
        var accept = FindButton(composer, caption);
        if (!accept.IsEnabled) throw new InvalidOperationException(Read<TextBlock>(composer, "message").Text);
        Click(accept);
        if (Read<ActionStepEditor>(action, "composer") != null)
            throw new InvalidOperationException(Read<TextBlock>(composer, "message").Text);
    }

    private static void SetPixels(ActionStepEditor composer, string label, string x, string y)
    {
        Click(FindNamed<Button>(composer, "切换" + label + "横向坐标单位"));
        Click(FindNamed<Button>(composer, "切换" + label + "纵向坐标单位"));
        FindNamed<TextBox>(composer, label + "横向坐标").Text = x;
        FindNamed<TextBox>(composer, label + "纵向坐标").Text = y;
    }

    private static async Task CheckStructuredEditing(Workbench bench, string log, string folder)
    {
        const string source = "// note\r\n等待 12ms\r\n重复 2 次 { // group\r\n    K // mapped\r\n    J\r\n}\r\n重复 2 次 { L }\r\n";
        var panel = Read<TaskPanel>(bench, "panel");
        var task = panel.Task;
        bench.SetAction(task, ActionSequence.Parse(source));
        Require(task.ActionLabel == "K" && task.Snapshot(false).Action == source,
            "The task badge shows its first executable action while the snapshot retains the full source");
        Click(Read<Button>(panel, "editAction"));
        var action = Read<GlassWindow>(panel, "actionWindow");
        var field = Read<TextBox>(action, "field");
        var list = Read<ListBox>(action, "steps");
        Require(field.Text == source && list.Items.Count == 7, "Opening a saved script retains formatting and shows its expanded steps");
        Click(FindButton(action, "查找"));
        var query = FindNamed<TextBox>(action, "查找关键字");
        query.Text = "K";
        Require(list.SelectedIndex == 1, "Step search finds the first matching expanded action");
        Click(FindButton(action, "下一个"));
        Require(list.SelectedIndex == 3, "Stepping through search matches reaches another occurrence");
        Click(FindButton(action, "下一个"));
        Require(list.SelectedIndex == 1, "The next match wraps from the final result");
        Click(FindButton(action, "上一个"));
        Require(list.SelectedIndex == 3, "The previous match wraps in the other direction");
        ChooseStepMenu(action, "选中匹配步骤");
        Require(list.SelectedItems.Count == 2, "All search matches can be selected for a single batch operation");
        query.Text = "#５";
        Require(list.SelectedIndex == 4 && list.SelectedItems.Count == 1, "A numbered query jumps directly to the requested step");
        RenderDialog(folder, "action-search-150.png", action, 1.5);
        var messages = Read<HwndSource>(bench, "messages");
        var hide = HotkeyArguments(bench.OverlayKeyText);
        SendMessage(messages.Handle, 0x0312, new IntPtr(2), hide);
        SendMessage(messages.Handle, 0x0312, new IntPtr(2), hide);
        panel = Read<TaskPanel>(bench, "panel");
        action = Read<GlassWindow>(panel, "actionWindow");
        field = Read<TextBox>(action, "field");
        list = Read<ListBox>(action, "steps");
        query = FindNamed<TextBox>(action, "查找关键字");
        Require(query.IsVisible && query.Text == "#５" && list.SelectedIndex == 4,
            "Restoring the overlay returns to an open search and matched step");
        SendKey(query, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(action.IsVisible && !query.IsVisible && list.SelectedIndex == 4,
            "Escape closes the search and keeps the selected step and draft");

        list.SelectedIndex = 3;
        ChooseStepMenu(action, "查看原文");
        Require(field.IsVisible && field.SelectedText == "K" && field.SelectionStart == source.IndexOf("K // mapped", StringComparison.Ordinal),
            "An expanded step opens and selects the original token inside the authored block");
        Click(FindButton(action, "查找"));
        query.Text = "group";
        Require(field.SelectedText == "group" && field.SelectionStart == source.IndexOf("group", StringComparison.Ordinal),
            "Source search can match an annotation that does not appear in the runtime steps");
        Click(FindNamed<Button>(action, "关闭查找"));
        field.Text = "// note\r\nK\r\n  ???";
        var locate = FindButton(action, "定位错误");
        Require(locate.IsVisible && !Read<Button>(action, "apply").IsEnabled, "A syntax error exposes a precise location without applying the draft");
        Click(locate);
        Require(field.SelectedText == "???" && field.SelectionStart == 14, "The error command selects the invalid source token");
        RenderDialog(folder, "action-source-error.png", action);

        field.Text = source;
        Click(Read<Button>(action, "stepMode"));
        list.SelectedIndex = 1;
        ChooseStepMenu(action, "编辑同源步骤");
        var form = Read<ActionStepEditor>(action, "composer");
        FindNamed<TextBox>(form, "按键组合").Text = "R";
        CommitStep(action, form, "应用修改");
        Require(field.Text.Contains("R // mapped") && ActionSequence.Parse(field.Text).Steps[3].Chord == "R" &&
            field.Text.Contains("重复 2 次 { // group"), "A shared edit updates both occurrences without removing the original block");
        list.SelectedIndex = 3;
        Click(FindButton(action, "编辑步骤"));
        form = Read<ActionStepEditor>(action, "composer");
        FindNamed<TextBox>(form, "按键组合").Text = "F6";
        CommitStep(action, form, "应用修改");
        var after = field.Text;
        var parsed = ActionSequence.Parse(after);
        Require(parsed.Steps[1].Chord == "R" && parsed.Steps[3].Chord == "F6" && after.EndsWith("重复 2 次 { L }\r\n"),
            "A single visual edit affects only the selected occurrence and preserves the other loop");

        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items[1]);
        list.SelectedItems.Add(list.Items[2]);
        ChooseStepMenu(action, "移至开头");
        parsed = ActionSequence.Parse(field.Text);
        Require(parsed.Steps[0].Chord == "R" && parsed.Steps[1].Chord == "J" && list.SelectedItems.Count == 2,
            "Moving selection to the beginning preserves its internal order and selection");
        Require(field.Text.Contains("重复 2 次 { L }"), "Moving whole source units keeps the unmodified loop's original notation");
        ChooseStepMenu(action, "移至结尾");
        parsed = ActionSequence.Parse(field.Text);
        Require(parsed.Steps[5].Chord == "R" && parsed.Steps[6].Chord == "J" && list.SelectedItems.Count == 2,
            "A selected block can also be moved directly to the end");
        Click(FindButton(action, "撤销"));
        Click(FindButton(action, "撤销"));
        Require(field.Text == after && task.Action == source, "Undo restores authored source and visual editing has left the task unapplied");

        var scriptPath = Path.Combine(folder, "preserved-source.txt");
        typeof(ActionEditor).GetMethod("WriteSource", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { scriptPath, ActionSequence.Parse(source) });
        Require(File.ReadAllText(scriptPath) == source, "Text export writes the authored script including its comments");
        Invoke(action, "ImportSource", scriptPath);
        Require(field.Text == source && list.Items.Count == 7, "Text import keeps loops, layout and comments editable");
        Click(Read<Button>(action, "apply"));
        Require(task.Action == source, "The normal save entry keeps structured source in the task");

        bench.SetAction(task, ActionSequence.Parse("K"));
        Click(Read<Button>(panel, "editAction"));
        action = Read<GlassWindow>(panel, "actionWindow");
        field = Read<TextBox>(action, "field");
        Click(Read<Button>(action, "textMode"));
        field.Text = "K\r\nJ [按住 120ms]\r\nL [按住 3000ms]";
        Click(Read<Button>(action, "stepMode"));
        list = Read<ListBox>(action, "steps");
        list.SelectedIndex = 1;

        task.ContinuousHold = true;
        bench.StartOne(task);
        await Wait(() => task.Worker.State.Holding, 1500, "the configured action is already holding its key");
        Click(FindButton(action, "试跑所选"));
        Require(Read<RepeatWorker>(action, "trialWorker") == null && task.Worker.State.Holding &&
            Read<TextBlock>(action, "validation").Text.Contains("已有任务"),
            "A preview cannot interrupt the task already sending to the same target");
        var running = Read<ActionSequence>(task.Worker, "requestedAction");
        bench.SetAction(task, ActionSequence.Parse("// revised note\r\nK"));
        Require(ReferenceEquals(Read<ActionSequence>(task.Worker, "requestedAction"), running) &&
            task.Worker.State.Holding && task.Action.StartsWith("// revised note"),
            "Changing only source annotations saves the edit without replacing the held action");
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession, 1550, "configured action releases before its preview");
        task.ContinuousHold = false;
        bench.SetAction(task, ActionSequence.Parse("K"));
        await DrainDraftReceiver(task.Target.Window, log, 40);
        var before = ReadLog(log).Length;
        Click(FindButton(action, "试跑所选"));
        var activePreview = Read<RepeatWorker>(action, "trialWorker");
        var recorded = Read<RunJournal>(bench, "runJournal").Snapshot()[0];
        activePreview.WaitForStop(900);
        Require(!activePreview.State.HasSession && FindButton(action, "停止试跑") != null,
            "The fixture leaves a stale Stop label for an already completed preview");
        Click(FindButton(action, "停止试跑"));
        Require(ReferenceEquals(Read<RunJournal>(bench, "runJournal").Snapshot()[0], recorded) &&
            Read<RepeatWorker>(action, "trialWorker") == null, "Clicking the old Stop label after a preview finishes does not run the selection again");
        await Wait(() => Read<TextBlock>(action, "validation").Text.Contains("试跑完成"), 2200, "one selected step completes");
        await DrainDraftReceiver(task.Target.Window, log, 41);
        var packets = ReadLog(log).Skip(before).ToArray();
        Require(packets.Count(row => row.StartsWith("256 74 ")) == 1 && packets.Count(row => row.StartsWith("257 74 ")) == 1 &&
            !packets.Any(row => row.StartsWith("256 75 ") || row.StartsWith("256 76 ")) && task.Action == "K" && !task.Worker.State.HasSession,
            "Preview sends only the unsaved selection once without changing the configured action or its run counter");
        list.SelectedIndex = 2;
        before = ReadLog(log).Length;
        Click(FindButton(action, "试跑所选"));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("256 76 ")), 1800, "preview is holding L");
        SendKey(action, Key.Escape, Keyboard.PreviewKeyDownEvent);
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("257 76 ")), 1350, "preview Escape releases L");
        Require(action.IsVisible && task.Action == "K", "Escape stops a held preview and returns to the editable step list");
        await Wait(() => Read<RepeatWorker>(action, "trialWorker") == null, 1000, "preview status returns idle");

        before = ReadLog(log).Length;
        Click(FindButton(action, "试跑所选"));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("256 76 ")), 1800, "preview holding before hide");
        SendMessage(messages.Handle, 0x0312, new IntPtr(2), hide);
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("257 76 ")), 1350, "hiding releases the preview key");
        SendMessage(messages.Handle, 0x0312, new IntPtr(2), hide);
        panel = Read<TaskPanel>(bench, "panel");
        action = Read<GlassWindow>(panel, "actionWindow");
        Require(action.IsVisible && Read<ListBox>(action, "steps").SelectedIndex == 2 && Read<RepeatWorker>(action, "trialWorker") == null,
            "Hiding stops the preview, while restoring reopens the draft without resending it");
        before = ReadLog(log).Length;
        Click(FindButton(action, "试跑所选"));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("256 76 ")), 1800, "preview holds before emergency stop");
        SendMessage(messages.Handle, 0x0312, new IntPtr(3), HotkeyArguments(bench.EmergencyKeyText));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("257 76 ")), 1350, "the emergency stop releases preview output");
        Require(action.IsVisible && !task.Worker.State.HasSession, "The emergency hotkey stops a draft preview while retaining the editor");
        var previousTarget = task.Target;
        await Wait(() => Read<RepeatWorker>(action, "trialWorker") == null && FindButton(action, "试跑所选") != null,
            1200, "preview controls settle after the emergency release");
        before = ReadLog(log).Length;
        Click(FindButton(action, "试跑所选"));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("256 76 ")), 1800, "preview starts before unbinding");
        var unbound = Read<RunJournal>(bench, "runJournal").Snapshot()[0];
        bench.UnbindTarget(task);
        await Wait(() => unbound.IsComplete && ReadLog(log).Skip(before).Any(row => row.StartsWith("257 76 ")), 1800,
            "a draft preview sends an up when its binding is removed");
        Require(unbound.Read().End == RunEnd.Unbound && action.IsVisible && task.Target == null,
            "Removing the preview target stops its output, releases its held key and retains the draft editor");
        task.Target = previousTarget;
        Click(FindButton(action, "取消"));

        var file = Path.Combine(folder, "structured-reopen.clicker.json");
        var saved = (SavedLayout)Invoke(bench, "CaptureLayout");
        saved.Jobs[0].Action = source;
        LayoutFile.Write(file, saved);
        var reloaded = LayoutFile.Read(file);
        Invoke(bench, "LoadLayout", reloaded, false);
        var reopenedTask = Read<List<ClickTask>>(bench, "tasks")[0];
        Require(ReferenceEquals(reopenedTask.ParsedAction, reloaded.Jobs[0].CompiledAction) && reopenedTask.Action == source,
            "The live workbench reuses source already compiled by layout validation");
    }

    private static void ChooseStepMenu(GlassWindow action, string caption)
    {
        Click(FindButton(action, "更多"));
        var menu = Read<QuickMenu>(action, "clipboard");
        var item = menu.Items.OfType<MenuItem>().Single(candidate => Equals(candidate.Header, caption));
        if (!item.IsEnabled) throw new InvalidOperationException("The step menu did not enable " + caption);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task CheckForegroundTiming(Workbench bench, TargetBinding target, string log, string folder, string receiverBinary)
    {
        var capture = Path.Combine(folder, "foreground-receiver");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + capture + "\" \"Foreground receiver\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            var field = typeof(Win).GetField("foregroundWindow", BindingFlags.NonPublic | BindingFlags.Static);
            var original = field.GetValue(null);
            var foreground = IntPtr.Zero;
            var foregroundReads = 0;
            field.SetValue(null, (Func<IntPtr>)(() => { Interlocked.Increment(ref foregroundReads); return foreground; }));
            try
            {
                await Wait(() => File.Exists(capture + ".id") && new FileInfo(capture + ".id").Length > 0,
                    2600, "the second foreground fixture");
                var otherWindow = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".id")));
                var layout = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>
                {
                    new SavedJob { Name = "第一窗前台", Color = 0, Action = "K", Interval = 150, Count = 1,
                        Target = target.Export(), ForegroundOnly = true },
                    new SavedJob { Name = "第二窗前台", Color = 1, Action = "J", Interval = 150, Count = 1,
                        Target = TargetBinding.Create(otherWindow).Export(), ForegroundOnly = true }
                } };
                Invoke(bench, "LoadLayout", layout, false);
                var tasks = Read<List<ClickTask>>(bench, "tasks");
                var first = tasks[0];
                var second = tasks[1];
                var journal = Read<RunJournal>(bench, "runJournal");
                Require(Read<IntPtr>(bench, "foregroundHook") != IntPtr.Zero, "The workbench registered a native foreground notification hook");
                await DrainDraftReceiver(target.Window, log, 121);
                var beforeRead = Volatile.Read(ref foregroundReads);
                Invoke(bench, "ObserveForeground");
                Require(Volatile.Read(ref foregroundReads) - beforeRead == 1,
                    "Foreground routing shares one foreground query across the output and window pickers");
                var initial = ReadLog(log).Length;
                bench.StartOne(first);
                bench.StartOne(second);
                await Wait(() => first.Worker.State.Phase == RunPhase.Waiting && second.Worker.State.Phase == RunPhase.Waiting,
                    1200, "both foreground-limited jobs waiting");
                var firstRun = journal.Snapshot().Single(record => record.TaskId == first.JournalId);
                foreground = otherWindow;
                var notifiedAt = Stopwatch.GetTimestamp();
                SendMessage(otherWindow, 0x803a, new IntPtr(24), IntPtr.Zero);
                await Wait(() => second.Worker.State.Phase == RunPhase.Complete &&
                    ReadLog(capture + ".log").Any(line => line.StartsWith("257 74 ", StringComparison.Ordinal)),
                    950, "only the second receiver resuming");
                Require(first.Worker.State.Phase == RunPhase.Waiting && ReadLog(log).Length == initial &&
                    second.Worker.LatestDiagnostics().FirstOutputAt - notifiedAt <= WaitClock.Ticks(225),
                    "A Win32 foreground notification wakes its matching task while the other native target stays idle");
                Invoke(bench, "ObserveForeground");
                Require(ReadLog(capture + ".log").Count(line => line.StartsWith("256 74 ", StringComparison.Ordinal)) == 1,
                    "A repeated foreground callback creates no second output in a completed task");

                bench.ShowDiagnostics(null);
                var diagnostics = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
                var list = Read<ListBox>(diagnostics, "list");
                list.SelectedValue = firstRun.Id;
                Click(FindButton(diagnostics, "详情"));
                var detailFields = Read<StackPanel>(diagnostics, "detailFields");
                var facts = detailFields.Children.OfType<Grid>()
                    .Select(row => row.Children.OfType<TextBlock>().Select(text => text.Text).ToArray()).ToArray();
                var waitingTile = Read<TextBlock>(diagnostics, "waiting");
                var observedWait = waitingTile.Text;
                Require(observedWait != "0 ms" &&
                    facts.Any(fact => fact[0] == "等待目标前台" && fact[1].Contains(" · ")),
                    "The live run detail shows elapsed waiting and its foreground cause while no output has arrived");
                var detailRow = detailFields.Children[0];
                await Task.Delay(100);
                Invoke(diagnostics, "RefreshDetail");
                Require(waitingTile.Text != observedWait && ReferenceEquals(detailRow, detailFields.Children[0]),
                    "Live wait updates advance values without rebuilding the run detail rows");
                var csv = (string)Invoke(diagnostics, "BuildExport", true);
                var rows = csv.TrimEnd().Split(new[] { Environment.NewLine }, StringSplitOptions.None);
                var columns = rows[0].Split(',');
                var fields = rows[1].Split(',');
                Require(Double.Parse(fields[Array.IndexOf(columns, "foreground_wait_ms")],
                    System.Globalization.CultureInfo.InvariantCulture) > 0 && fields[Array.IndexOf(columns, "idle_wait_ms")] == "0",
                    "The selected run export captures live foreground time separately from idle-policy time");
                RenderDialog(folder, "foreground-wait-detail-150.png", diagnostics, 1.5);
                SendKey(diagnostics, Key.Escape, UIElement.PreviewKeyDownEvent);
                Require(diagnostics.IsVisible && Equals(list.SelectedValue, firstRun.Id),
                    "Returning from the timed wait detail keeps the same run selected");
                diagnostics.Close();

                foreground = target.Window;
                SendMessage(target.Window, 0x803a, new IntPtr(24), IntPtr.Zero);
                await Wait(() => firstRun.IsComplete && ReadLog(log).Skip(initial).Any(line => line.StartsWith("257 75 ")),
                    950, "resuming the first native foreground target");
                Require(firstRun.Read().ForegroundWaitTicks > 0 &&
                    ReadLog(log).Skip(initial).Count(line => line.StartsWith("256 75 ")) == 1,
                    "The returning foreground completes one configured cycle with its accumulated wait preserved");
                initial = ReadLog(log).Length;
                first.Infinite = true;
                first.ContinuousHold = true;
                bench.StartOne(first);
                await Wait(() => first.Worker.State.Holding && ReadLog(log).Skip(initial).Any(line => line.StartsWith("256 75 ")),
                    950, "holding a key in the first foreground window");
                foreground = otherWindow;
                Invoke(bench, "ObserveForeground");
                await Wait(() => first.Worker.State.Phase == RunPhase.Waiting &&
                    ReadLog(log).Skip(initial).Any(line => line.StartsWith("257 75 ")), 950, "native release on foreground departure");
                first.Worker.SetManualPause(true);
                await Wait(() => first.Worker.State.Phase == RunPhase.Paused, 900, "holding the manually paused state over foreground changes");
                foreground = target.Window;
                Invoke(bench, "ObserveForeground");
                Invoke(bench, "StopAll", RunEnd.Emergency);
                await Wait(() => !first.Worker.State.HasSession, 1000, "no fresh output after stopping a queued restore");
                await DrainDraftReceiver(target.Window, log, 122);
                var delivered = ReadLog(log).Skip(initial).ToArray();
                Require(first.Worker.LatestDiagnostics().End == RunEnd.Emergency &&
                    delivered.Count(line => line.StartsWith("256 75 ")) == 1 &&
                    delivered.Count(line => line.StartsWith("257 75 ")) == 1,
                    "Emergency stop cancels a pending foreground wake without another key press");
            }
            finally
            {
                field.SetValue(null, original);
                Invoke(bench, "StopAll", RunEnd.Manual);
                if (!receiver.HasExited) receiver.Kill();
            }
        }
    }

    private static async Task CheckRunRecords(Workbench bench, TargetBinding target, string folder)
    {
        var journal = Read<RunJournal>(bench, "runJournal");
        var prior = journal.Snapshot();
        Require(prior.Any(record => record.Source == RunSource.Draft && record.Read().End == RunEnd.Emergency) &&
            prior.Any(record => record.Source == RunSource.Draft && record.Read().End == RunEnd.Hidden) &&
            prior.Any(record => record.Source == RunSource.ShortcutOnce && record.Read().End == RunEnd.CountReached) &&
            prior.Any(record => record.Source == RunSource.Scheduled && record.Delay == 120),
            "Selection previews, emergencies, hidden previews, one-shot shortcuts and scheduled starts reach the journal with their own causes");
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var first = tasks[0];
        first.Name = "诊断任务甲 · 深夜连点与较长名称的对齐回归";
        first.Target = target;
        first.Count = "3";
        first.Delay = "0";
        first.Infinite = false;
        first.ContinuousHold = first.ForegroundOnly = false;
        first.IdleSeconds = first.RunSeconds = 0;
        bench.SetAction(first, ActionSequence.Parse("K"));
        bench.StartOne(first);
        var normal = journal.Snapshot()[0];
        await Wait(() => normal.IsComplete, 1450, "completed journal run from a native task");
        Require(normal.Source == RunSource.Task && normal.Limit == 3 && normal.Read().Cycles == 3 &&
            normal.Read().Steps == 3 && normal.Read().FirstOutputAt != 0,
            "The normal task entry records its configured limit and actual completed cycles and submissions");

        Invoke(bench, "ShowEditor", first, null);
        var panel = Read<TaskPanel>(bench, "panel");
        var startMenu = (QuickMenu)Read<Button>(panel, "start").ContextMenu;
        var historyItem = startMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "运行记录"));
        historyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
        var list = Read<ListBox>(dialog, "list");
        var scoped = Read<CheckBox>(dialog, "scopeToggle");
        var query = Read<TextBox>(dialog, "query");
        Require(scoped.IsChecked == true && list.Items.Count == 1 && Equals(list.SelectedValue, normal.Id),
            "The task's own run-record entry opens scoped to its stable task identity");
        Require(Read<bool>(dialog, "watchingJournal") && !Read<DispatcherTimer>(dialog, "timer").IsEnabled,
            "A visible history of finished records listens for journal changes without periodic refresh");
        scoped.IsChecked = false;
        Require(list.Items.Count > 1, "Switching off the task scope reveals records from earlier tasks");
        var rowInPlace = list.Items[0];
        Click(FindButton(dialog, "刷新"));
        Require(ReferenceEquals(rowInPlace, list.Items[0]) && Equals(list.SelectedValue, normal.Id),
            "An unchanged refresh keeps the displayed row objects and selection in place");
        RenderDialog(folder, "run-records-150.png", dialog, 1.5);
        query.Text = "较长名称";
        Require(list.Items.Count == 1 && Equals(list.SelectedValue, normal.Id),
            "Local search can find a user-defined task name without including it in the export");
        query.Text = "＃" + String.Concat(normal.Id.ToString().Select(c => (char)(c + '０' - '0')));
        Require(list.Items.Count == 1 && Equals(list.SelectedValue, normal.Id), "A fullwidth record number finds one exact record");
        query.Text = normal.Start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Require(list.Items.Count > 0 && Equals(list.SelectedValue, normal.Id) &&
            list.Items.Count == journal.Snapshot().Count(record => record.StartSearch == query.Text),
            "The history search finds runs by their local date and clock time");
        query.Text = "没有这条记录";
        Require(list.Items.Count == 0 && !FindButton(dialog, "详情").IsEnabled && !FindButton(dialog, "导出…").IsEnabled &&
            Read<TextBlock>(dialog, "empty").Text == "没有匹配的记录", "An empty filter gives in-place feedback and disables actions on absent rows");
        query.Text = "较长名称";
        Click(FindButton(dialog, "已结束"));
        CheckButtonRow(dialog, "全部", "进行中", "已结束", "异常", "试跑");
        var letter = query.GetRectFromCharacterIndex(0);
        Require(Math.Abs(letter.Top + letter.Height / 2 - query.ActualHeight / 2) <= 2,
            "The typed search text stays vertically centered within its rounded field");
        RenderDialog(folder, "run-record-search-150.png", dialog, 1.5);
        Click(FindButton(dialog, "详情"));
        CheckButtonRow(dialog, "返回", "复制", "导出…", "关闭");
        RenderDialog(folder, "run-record-detail.png", dialog);
        var timingFacts = Read<StackPanel>(dialog, "detailFields").Children.OfType<Grid>()
            .ToDictionary(row => ((TextBlock)row.Children[0]).Text, row => ((TextBlock)row.Children[1]).Text);
        Require(timingFacts["计时样本"] == "3 步" && timingFacts["唤醒延迟"].Contains("最大") &&
            timingFacts["提交准备"].Contains(" ms") && normal.Read().TimingSamples == normal.Read().Steps,
            "Run details show timed physical steps, wake delay and preparation as separate aligned facts");
        RenderDialog(folder, "run-record-timing-150.png", dialog, 1.5);
        var csv = (string)Invoke(dialog, "BuildExport", true);
        Require(csv.TrimEnd().Split('\n').Length == 2 && csv.Contains("CountReached") &&
            !csv.Contains(first.Name) && !csv.Contains(target.Name),
            "Detail export includes the selected run alone and removes both task and window names");
        var exported = Path.Combine(folder, "运行记录.csv");
        Invoke(dialog, "SaveExport", exported, true);
        Require(File.ReadAllText(exported) == csv, "The file export path saves the exact structured snapshot shown by the detail view");
        Invoke(bench, "ToggleVisibility");
        Require(!dialog.IsVisible && !Read<DispatcherTimer>(dialog, "timer").IsEnabled,
            "Hiding diagnostics stops its live refresh timer");
        Invoke(bench, "ToggleVisibility");
        dialog = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
        query = Read<TextBox>(dialog, "query");
        list = Read<ListBox>(dialog, "list");
        await Wait(() => dialog.IsVisible && dialog.IsLoaded, 1250, "restored journal detail");
        Require(query.Text == "较长名称" && Equals(list.SelectedValue, normal.Id) &&
            FindButton(dialog, "返回").IsVisible && dialog.Owner == Read<TaskPanel>(bench, "panel"),
            "Showing the workbench restores the journal's parent, filters, selected run and detail layer");
        SendKey(dialog, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(dialog.IsVisible && FindButton(dialog, "详情").IsVisible && query.Text == "较长名称" && Equals(list.SelectedValue, normal.Id),
            "Escape from run details returns one level and preserves the list selection and search");

        await CancelNativeFileDialog(dialog, FindButton(dialog, "导出…"));
        Require(dialog.IsVisible && query.Text == "较长名称" && Equals(list.SelectedValue, normal.Id),
            "Cancelling the native file dialog returns to the same filtered run list");

        query.Clear();
        Click(FindButton(dialog, "进行中"));
        first.Delay = "3500";
        first.Infinite = true;
        bench.StartOne(first);
        var delayed = journal.Snapshot()[0];
        await Wait(() => list.Items.Count == 1 && Equals(list.SelectedValue, delayed.Id), 1900, "visible live running record");
        Require(delayed.Read().Phase == RunPhase.Delay && FindButton(dialog, "详情").IsEnabled &&
            Read<DispatcherTimer>(dialog, "timer").IsEnabled,
            "Live refresh shows a newly scheduled waiting run without closing or reopening diagnostics");
        Click(FindButton(dialog, "全部"));
        query.Text = "#" + normal.Id;
        Require(list.Items.Count == 1 && Equals(list.SelectedValue, normal.Id) && delayed.Read().EndedAt == 0 &&
            !Read<DispatcherTimer>(dialog, "timer").IsEnabled,
            "An exact run number excludes the unrelated live worker from the periodic update");
        query.Clear();
        Click(FindButton(dialog, "进行中"));
        Read<CheckBox>(dialog, "live").IsChecked = false;
        bench.StopOne(first);
        await Wait(() => delayed.IsComplete, 850, "stopped waiting record");
        await Task.Delay(1100);
        Require(list.Items.Count == 1 && delayed.Read().End == RunEnd.Manual &&
            ((string)Invoke(dialog, "BuildExport", true)).Contains(",Delay,,"),
            "Turning off live refresh freezes the list and its exports while the run finishes");
        Click(FindButton(dialog, "刷新"));
        Require(list.Items.Count == 0, "Manual refresh updates a frozen running-only view");
        Click(FindButton(dialog, "试跑"));
        Require(list.Items.Count > 0 && ((string)Invoke(dialog, "BuildExport", true)).Contains(",Draft,") &&
            !((string)Invoke(dialog, "BuildExport", true)).Contains(",Scheduled,"),
            "The preview filter and its CSV export include preview runs without scheduled runs");
        Click(FindButton(dialog, "关闭"));

        first.Delay = "0";
        first.Infinite = false;
        SendMessage(target.Window, 0x803a, new IntPtr(15), IntPtr.Zero);
        bench.StartOne(first);
        var busy = journal.Snapshot()[0];
        await Wait(() => busy.IsComplete, 1850, "native window stall and recovery");
        Require(busy.Read().Busy > 0 && busy.Read().End == RunEnd.CountReached,
            "A real busy target remains identifiable after it recovers and all requested output finishes");

        bench.AddTask();
        var other = tasks.Last();
        other.Name = "另一项诊断任务";
        other.Target = target;
        other.ContinuousHold = true;
        bench.SetAction(other, ActionSequence.Parse("L"));
        bench.DismissEditor();
        bench.StartOne(other);
        var deleted = journal.Snapshot()[0];
        await Wait(() => other.Worker.State.Holding, 850, "native hold before deleting its task");
        bench.SetAction(first, ActionSequence.Parse("L"));
        bench.StartOne(first);
        var waitingForKey = journal.Snapshot()[0];
        await Wait(() => waitingForKey.Read().LastWait == ClickOutcome.InputHeld, 1000, "the repeated native key waiting for release");
        bench.ShowDiagnostics(null);
        dialog = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
        await Wait(() => dialog != null && dialog.IsVisible, 650, "visible same-window waiting record");
        list = Read<ListBox>(dialog, "list");
        list.SelectedValue = waitingForKey.Id;
        Click(FindButton(dialog, "详情"));
        var conflictFacts = Read<StackPanel>(dialog, "detailFields").Children.OfType<Grid>()
            .ToDictionary(row => ((TextBlock)row.Children[0]).Text, row => ((TextBlock)row.Children[1]).Text);
        Require(conflictFacts["状态"] == "等待同窗按键释放" && conflictFacts["等待同窗按键"].Contains("1 次") &&
            waitingForKey.Read().Steps == 0,
            "The native run details show a separate same-window wait reason, count and duration before any down");
        RenderDialog(folder, "run-record-held-key-150.png", dialog, 1.5);
        var hiddenItems = list.ItemsSource;
        var selectedRow = list.SelectedItem;
        var incoming = journal.Create(first.JournalId, first.Name, null, RunSource.Task, 45, 0, 1, first.Worker);
        incoming.Finish(new RunDiagnostics { StartedAt = 1, EndedAt = 2, End = RunEnd.CountReached });
        journal.Track(incoming);
        Invoke(dialog, "RefreshRows", true);
        Require(ReferenceEquals(list.ItemsSource, hiddenItems) && Read<DispatcherTimer>(dialog, "timer").IsEnabled &&
            Read<RunReading>(dialog, "detailsReading").Record == waitingForKey,
            "Even a forced refresh while details are open reads the selected run and skips the hidden list");
        Click(FindButton(dialog, "返回"));
        var firstRow = list.Items[0];
        Require(list.Items.Count > 1 && Equals(firstRow.GetType().GetProperty("Id").GetValue(firstRow, null), incoming.Id) &&
            ReferenceEquals(list.SelectedItem, selectedRow) && Equals(list.SelectedValue, waitingForKey.Id),
            "Returning displays newly added runs and keeps the original selected row object");
        Click(FindButton(dialog, "关闭"));
        bench.StopOne(first);
        await Wait(() => waitingForKey.IsComplete, 850, "cancelled native reservation wait");
        Require(waitingForKey.Read().End == RunEnd.Manual && waitingForKey.Read().Steps == 0 && other.Worker.State.Holding,
            "Stopping a waiting task removes only its reservation wait and leaves the peer's actual hold intact");
        bench.SetAction(first, ActionSequence.Parse("K"));
        bench.RemoveTask(other);
        await Wait(() => deleted.IsComplete, 850, "removed task releases its hold");
        Require(deleted.Read().End == RunEnd.TaskRemoved && !tasks.Contains(other) && journal.Snapshot().Contains(deleted),
            "Deleting a running task preserves its final record and distinguishes the reason it stopped");
        Invoke(bench, "UndoRemoval");
        Require(tasks.Contains(other) && other.JournalId == deleted.TaskId && !other.Worker.State.HasSession,
            "Undo restores the same task identity and history without restarting its output");

        Invoke(bench, "ShowEditor", first, null);
        first.Infinite = true;
        var nextLayout = (SavedLayout)Invoke(bench, "CaptureLayout");
        bench.StartOne(first);
        var switched = journal.Snapshot()[0];
        await Wait(() => first.Worker.State.Count > 0, 1000, "native run before switching configuration");
        Invoke(bench, "LoadLayout", nextLayout, false);
        await Wait(() => switched.IsComplete, 850, "run after configuration switch");
        var replacement = tasks[0];
        Require(switched.Read().End == RunEnd.LayoutChanged && replacement.JournalId != first.JournalId &&
            journal.Snapshot().Contains(switched) && journal.Snapshot().Contains(deleted),
            "Switching configuration retains previous records without merging reused task colors");

        Invoke(bench, "OpenStatus", Read<GlassOrb>(bench, "hub"), null);
        var processPanel = Read<GlassWindow>(bench, "status");
        Click(FindNamed<Button>(processPanel, "运行记录"));
        dialog = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
        Require(dialog.Owner == processPanel, "The output process panel opens history directly and retains its own return path");
        list = Read<ListBox>(dialog, "list");
        Click(FindButton(dialog, "异常"));
        var incidents = (string)Invoke(dialog, "BuildExport", true);
        Require(incidents.Contains("\n" + busy.Id + ",") && !incidents.Contains("\n" + normal.Id + ","),
            "The incident filter finds the actual busy receiver without including the ordinary completed run");
        replacement.Delay = "5000";
        replacement.Infinite = true;
        bench.StartOne(replacement);
        var active = journal.Snapshot()[0];
        var restoreOrder = journal.Snapshot();
        Click(FindButton(dialog, "清空…"));
        CheckButtonRow(dialog, "取消", "清空记录");
        var before = journal.Snapshot().Length;
        SendKey(dialog, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(dialog.IsVisible && journal.Snapshot().Length == before && FindButton(dialog, "清空…").IsEnabled,
            "Cancelling the inline clear confirmation leaves history and returns directly to the current filter");
        Click(FindButton(dialog, "清空…"));
        Click(FindButton(dialog, "清空记录"));
        Click(FindButton(dialog, "全部"));
        Require(journal.Snapshot().SequenceEqual(new[] { active }) && list.Items.Count == 1 && replacement.Worker.State.HasSession,
            "Confirmed clearing removes old history while the delayed run remains in both the journal and the engine");
        var undo = FindButton(dialog, "撤销");
        Require(undo.IsEnabled, "A single undo action is offered immediately after clearing completed runs");
        CheckButtonRow(dialog, new FrameworkElement[] { Read<CheckBox>(dialog, "live"),
            FindButton(dialog, "刷新"), FindButton(dialog, "清空…"), undo });
        RenderDialog(folder, "run-record-undo-150.png", dialog, 1.5);
        Click(undo);
        Require(journal.Snapshot().SequenceEqual(restoreOrder) && list.Items.Count == restoreOrder.Length &&
            !undo.IsEnabled && replacement.Worker.State.HasSession,
            "Undo returns cleared rows in order and leaves the active task running");
        Click(FindButton(dialog, "清空…"));
        Click(FindButton(dialog, "清空记录"));
        bench.StopOne(replacement);
        await Wait(() => active.IsComplete, 850, "the retained run stops");
        Click(FindButton(dialog, "刷新"));
        Click(FindButton(dialog, "清空…"));
        Click(FindButton(dialog, "清空记录"));
        Require(list.Items.Count == 0 && Read<TextBlock>(dialog, "empty").Text == "还没有运行记录",
            "Clearing the final completed run shows the idle workspace's empty state");
        RenderDialog(folder, "run-record-empty.png", dialog);
        Click(FindButton(dialog, "关闭"));
        Require(processPanel.IsVisible, "Closing history from the process panel returns to that panel");
    }

    private static async Task CheckProfileTaskPreview(Workbench bench, TargetBinding target, string log, string folder)
    {
        const string name = "测试 · 配置任务复用";
        const string action = "// 手稿保留\r\n重复 2 次 { J; 等待 12ms }\r\n";
        var profiles = Path.Combine(folder, "配置");
        Directory.CreateDirectory(profiles);
        Func<int, string, string, SavedJob> job = (color, title, sequence) => new SavedJob
        {
            Name = title, Color = color, Action = sequence, Interval = 45, Delay = 0, Count = 3,
            Left = 450 + color * 20, Top = 360
        };
        var originalJob = job(0, "常用点击", "K");
        originalJob.Hotkey = "Ctrl+Alt+F7";
        originalJob.Infinite = true;
        originalJob.Target = target.Export();
        var initial = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob> { originalJob } };
        Invoke(bench, "LoadLayout", LayoutFile.ParseLayout(LayoutFile.ProfileJson(initial)), false);
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var original = tasks.Single();
        var first = job(2, original.Name, action);
        first.Target = target.Export();
        first.Hotkey = original.Hotkey.Text;
        first.Delay = 22;
        var second = job(4, "持续输出验证", "L");
        second.Hotkey = "Ctrl+Alt+F8";
        second.HotkeyMode = TaskShortcutMode.WhileHeld;
        second.Target = target.Export();
        second.ContinuousHold = true;
        var otherColors = Enumerable.Range(0, LayoutFile.MaxJobs).Where(color => color != 2 && color != 4);
        var source = new SavedLayout { Version = 1, Shortcut = "Ctrl+Shift+F12", Jobs = new[] { first, second }
            .Concat(otherColors.Select((color, index) => job(color, "备用任务 " + (index + 1), "右键"))).ToList() };
        var profileFile = Path.Combine(profiles, name + ProfileStore.Suffix);
        LayoutFile.Write(profileFile, source);
        var formerBytes = File.ReadAllBytes(profileFile);
        var activeProfile = bench.CurrentProfileName;
        var mainShortcut = bench.ShortcutText;

        Invoke(bench, "OpenStatus", Read<GlassOrb>(bench, "hub"), null);
        var process = Read<GlassWindow>(bench, "status");
        bench.StartOne(original);
        await Wait(() => original.Worker.State.Count >= 2, 1200, "receiver has output before browsing profiles");
        var originalRun = Read<RunJournal>(bench, "runJournal").Snapshot()[0];
        var initiallySent = original.Worker.State.Count;
        Click(FindNamed<Button>(process, "打开配置"));
        var browser = Read<ProfileDialog>(bench, "profileBrowser");
        var list = FindNamed<ListBox>(browser, "已保存的配置");
        var query = FindNamed<TextBox>(browser, "查找配置");
        query.Text = "配置任务复用";
        list.SelectedItem = name;
        await CancelNativeFileDialog(browser, FindButton(browser, "导入文件"));
        Require(browser.IsVisible && query.Text == "配置任务复用" && Equals(list.SelectedItem, name),
            "Cancelling the native import picker returns to the unchanged profile list");
        Click(FindButton(browser, "预览任务"));
        var preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        var choices = FindNamed<ListBox>(preview, "配置中的任务");
        var search = FindNamed<TextBox>(preview, "查找配置任务");
        Require(preview.Owner == browser && choices.Items.Count == 12 && tasks.Count == 1 && !FindButton(preview, "加入所选").IsEnabled,
            "A named profile opens a task preview without applying it or preselecting a batch");
        await Wait(() => original.Worker.State.Count >= initiallySent + 4, 1200, "native output advances while browsing and previewing");
        Require(original.Worker.State.Running && originalRun.Read().Pauses == 0,
            "Browsing and previewing configurations keeps the same native run advancing without an editing pause");
        Click(FindButton(preview, "全选结果"));
        Require(choices.SelectedItems.Count == 12 && !FindButton(preview, "加入所选").IsEnabled &&
            FindButton(preview, "另存配置").IsEnabled && Read<TextBlock>(preview, "feedback").Text.Contains("超出空位 1 项"),
            "An over-capacity selection blocks only the merge and leaves the full selection available for export");
        Click(FindButton(preview, "清除所选"));
        search.Text = "手稿保留";
        Require(choices.Items.Count == 1, "Task search locates a script by its authored comment");
        Click(FindButton(preview, "全选结果"));
        search.Text = "持续";
        Require(preview.CaptureView().Selection.SequenceEqual(new[] { 0 }) && Read<TextBlock>(preview, "feedback").Text.Contains("筛选外 1 项"),
            "Changing task filters keeps existing selections and shows the number outside the current filter");
        search.Text = "手稿保留";
        Click(FindButton(preview, "查看动作"));
        var raw = FindNamed<TextBox>(preview, "任务动作原文");
        Require(raw.IsReadOnly && raw.Text == action && Read<TextBlock>(preview, "detailSettings").Text.Contains("启动延迟 22 ms"),
            "Task details show exact script formatting and actual settings without changing the saved job");
        CheckButtonRow(preview, Read<Grid>(preview, "detailActions"), "返回", "复制动作");
        RenderDialog(folder, "profile-task-source.png", preview, 1.5);
        bench.ToggleVisibility();
        Require(!preview.IsVisible && original.Worker.State.Running, "Hiding both configuration layers leaves the original job running");
        bench.ToggleVisibility();
        preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        browser = Read<ProfileDialog>(bench, "profileBrowser");
        process = Read<GlassWindow>(bench, "status");
        list = FindNamed<ListBox>(browser, "已保存的配置");
        query = FindNamed<TextBox>(browser, "查找配置");
        choices = FindNamed<ListBox>(preview, "配置中的任务");
        search = FindNamed<TextBox>(preview, "查找配置任务");
        Require(browser.Owner == process && preview.Owner == browser && preview.CaptureView().Detail == 0 &&
            query.Text == "配置任务复用" && Equals(list.SelectedItem, name) && search.Text == "手稿保留",
            "Restoring the workspace rebuilds both configuration layers at their original selection and detail");
        SendKey(preview, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(preview.IsVisible && choices.SelectedItems.Count == 1 && search.Text == "手稿保留",
            "Escape from action details returns to the same filtered task selection");
        Click(FindButton(preview, "整份切换"));
        CheckButtonRow(preview, Read<Grid>(preview, "confirmActions"), "取消", "确认切换");
        RenderDialog(folder, "profile-task-confirm.png", preview);
        SendKey(preview, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(preview.IsVisible && original.Worker.State.Running && choices.SelectedItems.Count == 1,
            "Escape first cancels the whole-profile replacement and leaves the task selection and current output alone");

        var links = FindNamed<CheckBox>(preview, "保留所选任务的原窗口绑定");
        var keys = FindNamed<CheckBox>(preview, "保留可用的任务快捷键");
        Require(links.IsChecked == true && keys.IsChecked == true, "Local workspace profiles start with reusable binding and key settings enabled");
        links.IsChecked = false;
        keys.IsChecked = false;
        preview.UpdateLayout();
        var portableRow = choices.Items[0];
        Require((string)portableRow.GetType().GetProperty("Destination").GetValue(portableRow, null) == "待绑定" &&
            (string)portableRow.GetType().GetProperty("ShortcutHint").GetValue(portableRow, null) == "",
            "Removing bindings and shortcuts updates the affected row before committing the selection");
        var exportedPath = Path.Combine(folder, "所选任务.clicker.json");
        await CancelNativeFileDialog(preview, FindButton(preview, "导出…"));
        Invoke(preview, "WriteSelection", exportedPath);
        var exported = LayoutFile.Read(exportedPath);
        Require(exported.Jobs.Count == 1 && exported.Portable && exported.Jobs[0].Target == null && exported.Jobs[0].Hotkey == null &&
            exported.Jobs[0].Action == action && preview.IsVisible && choices.SelectedItems.Count == 1,
            "The selected task exports as a portable profile and cancelling the file chooser preserves its selection");
        var guard = false;
        try { Invoke(preview, "WriteSelection", profileFile); }
        catch (TargetInvocationException error) { guard = error.InnerException is IOException; }
        Require(guard && File.ReadAllBytes(profileFile).SequenceEqual(formerBytes),
            "Exporting selected tasks cannot overwrite the configuration they were previewed from");
        Click(FindButton(preview, "另存配置"));
        var subset = Path.Combine(profiles, name + " · 所选任务" + ProfileStore.Suffix);
        Require(File.Exists(subset) && LayoutFile.Read(subset).Jobs.Count == 1 && bench.CurrentProfileName == activeProfile &&
            search.Text == "手稿保留", "Saving a subset adds a separate library entry without switching the current workspace");

        links.IsChecked = true;
        keys.IsChecked = true;
        Click(FindButton(preview, "清除所选"));
        search.Clear();
        choices.SelectedItems.Add(choices.Items[1]);
        choices.SelectedItems.Add(choices.Items[0]);
        Require(Read<TextBlock>(preview, "feedback").Text.Contains("1 项同名") &&
            Read<TextBlock>(preview, "feedback").Text.Contains("1 个快捷键冲突"),
            "The live merge preview identifies conflicts before any task is added");
        var conflict = choices.Items[0];
        Require((string)conflict.GetType().GetProperty("JoinedTitle").GetValue(conflict, null) == original.Name + " (2)" &&
            (string)conflict.GetType().GetProperty("ShortcutHint").GetValue(conflict, null) == "快捷键冲突",
            "The affected task shows its actual new name and conflicting hotkey in its own row");
        CheckButtonRow(preview, Read<Grid>(preview, "normalActions"), "返回", "导出…", "另存配置", "加入所选");
        RenderDialog(folder, "profile-task-merge-150.png", preview, 1.5);
        var processRow = Read<IDictionary>(bench, "processRows")[original];
        var formerCount = original.Worker.State.Count;
        Click(FindButton(preview, "加入所选"));
        Require(!preview.IsVisible && browser.IsVisible && Equals(list.SelectedItem, name) && tasks.Count == 3 &&
            ReferenceEquals(Read<GlassWindow>(bench, "status"), process) && ReferenceEquals(Read<IDictionary>(bench, "processRows")[original], processRow),
            "Joining the selection returns to the same browser and adds rows without recreating the process window or its existing rows");
        var imported = tasks.Skip(1).ToArray();
        Require(tasks[0] == original && bench.ShortcutText == mainShortcut && bench.CurrentProfileName == activeProfile &&
            imported.All(task => !task.Worker.State.HasSession) && imported.Select(task => task.Color).Distinct().Count() == 2 &&
            imported[0].Name == original.Name + " (2)" && imported[0].Hotkey == null && original.HotkeyRegistered &&
            imported[1].HotkeyRegistered && imported[1].HotkeyMode == TaskShortcutMode.WhileHeld,
            "The join keeps the main shortcut and existing worker, appends idle tasks in source order, and protects already used hotkeys");
        await Wait(() => original.Worker.State.Count >= formerCount + 2, 1050, "output continues after joining task selection");
        Require(originalRun.Read().Pauses == 0 && imported[0].Delay == "22" && imported[0].Action == action &&
            imported[0].Target.Window == original.Target.Window && File.ReadAllBytes(profileFile).SequenceEqual(formerBytes),
            "A running task stays unpaused and the imported task retains linked timing and source without editing its profile");
        var offset = ReadLog(log).Length;
        bench.StartOne(imported[1]);
        await Wait(() => imported[1].Worker.State.Holding && ReadLog(log).Skip(offset).Any(row => row.StartsWith("256 76 ")), 1250,
            "an imported task holds its own native key before undo");
        var joinedRun = Read<RunJournal>(bench, "runJournal").Snapshot()[0];
        const string joinedSchedule = "加入后预约";
        bench.ApplyTaskGroup(null, joinedSchedule, imported);
        string joinedReservationFailure;
        Require(bench.ReserveGroupStart(joinedSchedule, DateTimeOffset.Now.AddMinutes(3), out joinedReservationFailure),
            "Tasks joined from another configuration can be included in a future group run");
        formerCount = original.Worker.State.Count;
        Click(FindButton(browser, "撤销加入"));
        await Wait(() => joinedRun.IsComplete && ReadLog(log).Skip(offset).Any(row => row.StartsWith("257 76 ")), 1250, "undo releases the imported key");
        Require(tasks.SequenceEqual(new[] { original }) && joinedRun.Read().End == RunEnd.ImportUndone &&
            !imported[1].HotkeyRegistered && original.HotkeyRegistered && original.Worker.State.Running &&
            !FindButton(browser, "撤销加入").IsEnabled, "Undo removes only the added batch, releases its keys and preserves the old job and hotkey");
        Require(bench.PendingGroupStart(joinedSchedule) == null && !Read<DispatcherTimer>(bench, "groupStartTimer").IsEnabled,
            "Undoing a configuration join removes its pending destination and stops the empty deadline timer");
        await Wait(() => original.Worker.State.Count > formerCount, 950, "the original run continues after undo");
        Require(LayoutFile.Read(Path.Combine(folder, "当前配置.clicker.json")).Jobs.Count == 1,
            "The recovered workspace layout contains the original task alone after undo");

        original.Name = "只在当前工作台的名称";
        Click(FindButton(browser, "当前任务"));
        preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        Require(preview.CaptureView().Source == null && preview.CaptureView().Layout.Jobs.Single().Name == original.Name &&
            !FindButton(preview, "整份切换").IsEnabled && FindButton(preview, "加入所选").IsEnabled,
            "Current tasks can be previewed and reused directly with their unsaved library values");
        Click(FindButton(preview, "另存配置"));
        Require(LayoutFile.Read(Path.Combine(profiles, "当前任务 · 所选任务" + ProfileStore.Suffix)).Jobs.Single().Name == original.Name &&
            original.Worker.State.Running, "Saving a current task as a reusable configuration leaves the job running");
        Click(FindButton(preview, "返回"));

        var invalid = Path.Combine(folder, "broken.clicker.json");
        LayoutFile.WriteTextAtomically(invalid, "{");
        Invoke(bench, "PreviewProfileTasks", invalid, null);
        Require(browser.IsVisible && Read<ProfileTaskWindow>(bench, "profileTaskWindow") == null &&
            Read<TextBlock>(browser, "note").Text.Contains("无法预览") && original.Worker.State.Running,
            "An invalid file stays in the configuration browser and displays feedback without stopping output");
        var external = Path.Combine(folder, "外部选择.clicker.json");
        LayoutFile.Write(external, source);
        Invoke(bench, "PreviewProfileTasks", external, null);
        preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        Require(preview.IsVisible && FindNamed<CheckBox>(preview, "保留所选任务的原窗口绑定").IsChecked == false &&
            FindNamed<CheckBox>(preview, "保留可用的任务快捷键").IsChecked == false &&
            !File.Exists(Path.Combine(profiles, "外部选择" + ProfileStore.Suffix)),
            "Previewing an external file defaults to portable reuse and makes no library change");
        Click(FindButton(preview, "返回"));
        Require(browser.IsVisible && Equals(list.SelectedItem, name) && query.Text == "配置任务复用",
            "Returning from a file preview keeps the original profile search and selection");
        var emptyPath = Path.Combine(folder, "空配置.clicker.json");
        LayoutFile.Write(emptyPath, new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() });
        Invoke(bench, "PreviewProfileTasks", emptyPath, null);
        preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        Require(Read<TextBlock>(preview, "empty").Text == "这个配置里没有任务" && !FindButton(preview, "加入所选").IsEnabled,
            "The empty task preview gives feedback and prevents adding or exporting nonexistent jobs");
        RenderDialog(folder, "profile-task-empty.png", preview);
        Click(FindButton(preview, "返回"));
        const string scheduledGroup = "换配置前的预约";
        bench.ApplyTaskGroup(null, scheduledGroup, new[] { original });
        string reservationFailure;
        Require(bench.ReserveGroupStart(scheduledGroup, DateTimeOffset.Now.AddMinutes(3), out reservationFailure),
            "A replacement configuration can be previewed while a group is scheduled");
        Invoke(bench, "PreviewProfileTasks", external, null);
        preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
        Click(FindButton(preview, "整份切换"));
        Require(Read<TextBlock>(preview, "feedback").Text.Contains("将取消 1 项分组预约") && bench.PendingGroupStarts == 1,
            "Whole-profile confirmation displays its scheduled-output consequence before committing");
        SendKey(preview, Key.Escape, Keyboard.PreviewKeyDownEvent);
        Require(preview.IsVisible && bench.PendingGroupStarts == 1,
            "Backing out of the configuration replacement keeps the existing reservation");
        Click(FindButton(preview, "整份切换"));
        Click(FindButton(preview, "确认切换"));
        await Wait(() => !original.Worker.State.HasSession, 1100, "whole-profile replacement ends the previous run");
        Require(!browser.IsVisible && !preview.IsVisible && tasks.Count == 12 && !bench.HasRunningJobs && bench.PendingGroupStarts == 0 &&
            bench.CurrentProfileName == "外部选择" && originalRun.Read().End == RunEnd.LayoutChanged,
            "Explicitly replacing with the inspected external profile closes both layers and loads the new tasks idle");
    }

    private static async Task CheckProfileLibraryBackground(Workbench bench, string folder)
    {
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var store = Read<ProfileStore>(bench, "profiles");
        var path = Path.Combine(folder, "异步备份.zip");
        var uiThread = Thread.CurrentThread.ManagedThreadId;
        var workerThread = 0;
        SettingsDialog reopened = null;
        using (var release = new ManualResetEventSlim())
        {
            var operation = bench.RunProfileLibraryOperation(settings, () =>
            {
                Interlocked.Exchange(ref workerThread, Thread.CurrentThread.ManagedThreadId);
                if (!release.Wait(5000)) throw new IOException("The fixture did not release the archive worker.");
                var count = ProfileArchive.Export(store, path, true);
                return Tuple.Create("已备份 " + count + " 份配置", false);
            }, true);
            try
            {
                await Wait(() => Volatile.Read(ref workerThread) != 0, 1500, "background profile archive worker");
                var duplicate = bench.RunProfileLibraryOperation(settings, () =>
                    { throw new InvalidOperationException("An overlapping archive operation started."); }, false);
                Require(workerThread != uiThread && !operation.IsCompleted && duplicate.IsCompleted &&
                    !Read<Button>(settings, "backupLibrary").IsEnabled && !Read<Button>(settings, "restoreLibrary").IsEnabled,
                    "Library backup runs off the dispatcher and its two entry points prevent overlapping file operations");
                settings.Close();
                bench.ShowSettings();
                reopened = Read<SettingsDialog>(bench, "settingsDialog");
                Require(reopened != settings && reopened.IsVisible &&
                    !Read<Button>(reopened, "backupLibrary").IsEnabled && !Read<Button>(reopened, "restoreLibrary").IsEnabled,
                    "Closing and reopening settings remains responsive while the same archive finishes in background");
                RenderDialog(folder, "profile-library-working-150.png", reopened, 1.5);
            }
            finally { release.Set(); }
            await operation;
        }
        Require(File.Exists(path) && !bench.ProfileLibraryBusy && Read<Button>(reopened, "backupLibrary").IsEnabled &&
            Read<Button>(reopened, "restoreLibrary").IsEnabled && Read<TextBlock>(reopened, "notice").Text.StartsWith("已备份"),
            "The reopened settings receives the completed archive and restores both actions");
        reopened.Close();
    }

    private static async Task CheckRepeatSuggestion(Workbench bench, TargetBinding target, string log, string folder, string receiverBinary)
    {
        var provider = typeof(Win).GetField("foregroundWindow", BindingFlags.NonPublic | BindingFlags.Static);
        var windowAtPoint = typeof(Win).GetField("pointWindow", BindingFlags.NonPublic | BindingFlags.Static);
        var former = provider.GetValue(null);
        var formerPoint = windowAtPoint.GetValue(null);
        var focus = target.Window;
        var underPointer = target.Window;
        var foregroundQueries = 0;
        var pointQueries = 0;
        var dispatcherThread = Thread.CurrentThread.ManagedThreadId;
        provider.SetValue(null, (Func<IntPtr>)(() => { foregroundQueries++; return focus; }));
        windowAtPoint.SetValue(null, (Func<ScreenPoint, IntPtr>)(point =>
        {
            if (Thread.CurrentThread.ManagedThreadId == dispatcherThread) pointQueries++;
            return underPointer;
        }));
        try
        {
            await CheckRepeatSuggestionInDesktop(bench, target, log, folder,
                window => focus = window, window => underPointer = window, () => foregroundQueries, () => pointQueries);
            await CheckRepeatAcrossWindows(bench, target, log, folder, receiverBinary,
                window => focus = underPointer = window);
        }
        finally
        {
            provider.SetValue(null, former);
            windowAtPoint.SetValue(null, formerPoint);
        }
    }

    private static async Task CheckRepeatSuggestionInDesktop(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground, Action<IntPtr> setUnderPointer, Func<int> foregroundQueries, Func<int> pointQueries)
    {
        Invoke(bench, "LoadLayout", new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() }, false);
        bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        Require(watcher != null && watcher.Available && bench.RepeatClickSuggestions,
            "Repeat-suggestion listening remains enabled when the workbench is hidden");

        var timer = new Stopwatch();
        AppDomain.MonitoringIsEnabled = true;
        for (var sample = 0; sample < 12000; sample++) watcher.ObservePhysical(0x0200, IntPtr.Zero);
        var allocatedBefore = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        timer.Start();
        for (var sample = 0; sample < 1000000; sample++) watcher.ObservePhysical(0x0200, IntPtr.Zero);
        timer.Stop();
        var allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - allocatedBefore;
        File.WriteAllText(Path.Combine(folder, "repeat-observer.txt"), "1000000," +
            timer.Elapsed.TotalMilliseconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + "," + allocated);
        Require(!Read<bool>(watcher, "suggestionQueued") && allocated <= 65536,
            "Idle mouse motion skips packet decoding and queues no detector callbacks");

        var probes = foregroundQueries();
        var rejected = new ScreenPoint(56, 58);
        for (var index = 0; index < 60; index++)
            FeedObservedPointer(watcher, rejected, 0x0202, 1100 + index);
        Require(foregroundQueries() == probes && !Read<bool>(watcher, "suggestionQueued"),
            "Sixty mouse releases without an observed press make no foreground queries or suggestion dispatches");
        FeedObservedPointer(watcher, rejected, 0x0201, 1440);
        FeedObservedPointer(watcher, new ScreenPoint(94, 75), 0x0200, 1450);
        probes = foregroundQueries();
        FeedObservedPointer(watcher, new ScreenPoint(94, 75), 0x0202, 1460);
        Require(foregroundQueries() == probes && !Read<bool>(watcher, "suggestionQueued"),
            "Releasing a known drag skips the passive foreground query and remains ineligible for a suggestion");
        var invalidReleases = new[]
        {
            new { Message = 0x0205, Point = rejected, Hold = 55 },
            new { Message = 0x0202, Point = new ScreenPoint(rejected.X + 18, rejected.Y), Hold = 55 },
            new { Message = 0x0202, Point = rejected, Hold = 2001 }
        };
        for (var index = 0; index < invalidReleases.Length; index++)
        {
            var input = invalidReleases[index];
            var start = 4000 + index * 3200;
            FeedObservedPointer(watcher, rejected, 0x0201, start);
            probes = foregroundQueries();
            FeedObservedPointer(watcher, input.Point, input.Message, start + input.Hold);
            Require(foregroundQueries() == probes && !Read<RepeatClickDetector>(watcher, "detector").TracingPress &&
                !Read<bool>(watcher, "suggestionQueued"),
                "Invalid button, position or duration clears the press before querying the foreground");
        }

        await Wait(() => !NativeInput.ModifiersHeld(), 1200, "neutral modifiers before the foreground switch fixture");
        var filteredWindows = new List<IntPtr>();
        var originalFilter = Read<Func<IntPtr, bool>>(watcher, "skipRepeatWindow");
        var pauseDuringPress = false;
        var changedForeground = new IntPtr(-1);
        watcher.SetRepeatWindowFilter(window =>
        {
            filteredWindows.Add(window);
            return pauseDuringPress || originalFilter(window);
        });
        try
        {
            FeedObservedPointer(watcher, rejected, 0x0201, 14000);
            Require(Read<RepeatClickDetector>(watcher, "detector").TracingPress && filteredWindows.SequenceEqual(new[] { target.Window }),
                "The valid physical down checks the original native window once");
            setForeground(changedForeground);
            FeedObservedPointer(watcher, rejected, 0x0202, 14055);
            Require(filteredWindows.SequenceEqual(new[] { target.Window }) &&
                !Read<RepeatClickDetector>(watcher, "detector").TracingPress && !Read<bool>(watcher, "suggestionQueued"),
                "Changing the foreground during a click cancels before evaluating the unrelated window's application filter");
            setForeground(target.Window);
            FeedObservedPointer(watcher, rejected, 0x0201, 14500);
            pauseDuringPress = true;
            FeedObservedPointer(watcher, rejected, 0x0202, 14555);
            Require(filteredWindows.SequenceEqual(new[] { target.Window, target.Window, target.Window }) &&
                !Read<RepeatClickDetector>(watcher, "detector").TracingPress && !Read<bool>(watcher, "suggestionQueued"),
                "The same native window still checks a pause added between the press and release");
        }
        finally
        {
            setForeground(target.Window);
            watcher.SetRepeatWindowFilter(originalFilter);
        }

        CheckEarlyRepeatFilters(bench, watcher, target.Window, rejected, setForeground, pointQueries);
        CheckRepeatMovementLifetime(watcher, target.Window, rejected, foregroundQueries);
        CheckRelatedRepeatInput(watcher, target.Window, setForeground, foregroundQueries);
        await Wait(() => !Read<bool>(watcher, "suggestionQueued"), 850, "the discarded fixture suggestion draining");
        SendMessage(target.Window, 0x803a, new IntPtr(6), IntPtr.Zero);
        var nativeFocus = Win.GetForegroundWindow();
        var point = new ScreenPoint(68, 74);
        Require(Win.ClientToScreen(target.Window, ref point), "The captured repeat-click coordinate maps to the native receiver");
        await DrainDraftReceiver(target.Window, log, 53);
        var before = ReadLog(log).Length;
        var packet = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(packet, point.X);
            Marshal.WriteInt32(packet, 4, point.Y);
            Marshal.WriteInt32(packet, 8, 0);
            Marshal.WriteInt32(packet, 12, 1);
            for (var index = 0; index < 6; index++)
            {
                Marshal.WriteInt32(packet, 16, 100 + index * 300);
                watcher.ObservePhysical(0x0201, packet);
                Marshal.WriteInt32(packet, 16, 145 + index * 300);
                watcher.ObservePhysical(0x0202, packet);
            }
            Require(!Read<bool>(watcher, "suggestionQueued") && tasks.Count == 0,
                "The low-level observer rejects injected pointer messages before running recognition");
            Marshal.WriteInt32(packet, 12, 0);
            for (var index = 0; index < 6; index++)
            {
                Marshal.WriteInt32(packet, point.X + (index == 0 ? -1 : index == 5 ? 7 : 0));
                Marshal.WriteInt32(packet, 16, 2100 + index * 300);
                watcher.ObservePhysical(0x0201, packet);
                Marshal.WriteInt32(packet, 16, 2145 + index * 300);
                watcher.ObservePhysical(0x0202, packet);
            }
        }
        finally { Marshal.FreeHGlobal(packet); }
        Require(Read<bool>(watcher, "suggestionQueued"), "One native click-observer callback is queued when the physical-series fixture qualifies");
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1300, "the low-level series proposes a script");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Win.Rectangle bounds;
        Require(prompt.FocusProtected && Win.GetForegroundWindow() == nativeFocus && Win.GetWindowRect(prompt.Hwnd, out bounds) &&
            !Win.Contains(bounds, point) && tasks.Count == 0 && ReadLog(log).Length == before,
            "A suggestion appears away from the active click point without focus changes, inputs or workspace mutations");
        Require(prompt.SelectedOffer.Pattern.Point.X == point.X && prompt.SelectedOffer.Pattern.Point.Y == point.Y,
            "The suggested script keeps the central observed point instead of adopting the final click's small drift");
        prompt.UpdateLayout();
        var cadence = Read<TextBlock>(prompt, "cadence");
        var singleRhythm = Read<FrameworkElement>(prompt, "rhythm");
        Require(cadence.Text == "左键  ·  每 300 ms" && singleRhythm.IsVisible && singleRhythm.ActualWidth > 100,
            "A single-click suggestion previews its mouse button and timing with the same centered rhythm as a multi-step pattern");
        Click(FindButton(prompt, "查看脚本"));
        Require(FindNamed<TextBox>(prompt, "建议脚本").Text == "左键 @68px,74px [按住 45ms]",
            "The detailed review keeps the copyable script with its exact position and press duration");
        Click(FindButton(prompt, "返回"));
        CheckButtonRow(prompt, "忽略", "暂停此窗", "添加脚本", "接手");
        RenderDialog(folder, "repeat-suggestion-150.png", prompt, 1.5);
        Click(FindButton(prompt, "忽略"));
        Require(!prompt.IsVisible && tasks.Count == 0 && ReadLog(log).Length == before,
            "Ignoring a repeated-click suggestion leaves both tasks and output untouched");
        var pattern = new RepeatClickPattern(target.Window, point, -1, 300, 45);
        SuggestRepeat(bench, pattern);
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "The cooldown prevents consecutive prompts for repeated activity");
        Require(Read<List<RecentRepeat>>(bench, "recentRepeats").Count == 0,
            "Ignoring a suggestion removes it from recent suggestions");

        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var passiveTimer = Read<DispatcherTimer>(prompt, "cardTimer");
        passiveTimer.Interval = TimeSpan.FromMilliseconds(75);
        await Wait(() => !prompt.IsVisible, 650, "natural dismissal leaving a recent suggestion");
        bench.PauseRepeatSuggestions(TimeSpan.FromMinutes(5));
        Require(bench.RepeatSuggestionsPaused && !watcher.Available && !bench.RepeatClickSuggestions &&
            Read<List<RecentRepeat>>(bench, "recentRepeats").Count == 1,
            "Pausing passive recognition detaches the mouse observer and keeps the previous script");
        var trayMenu = Read<QuickMenu>(bench, "trayMenu");
        var recentItem = trayMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议"));
        Invoke(bench, "ShowTrayMenu");
        Require(recentItem.IsVisible && !passiveTimer.IsEnabled, "The tray offers the latest script after passive dismissal without keeping a timer active");
        recentItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        CheckButtonRow(history, "关闭", "移除", "查看脚本");
        Click(FindButton(history, "查看脚本"));
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt != null && FindNamed<TextBox>(prompt, "建议脚本").IsVisible &&
            !history.IsVisible && !Read<DispatcherTimer>(prompt, "cardTimer").IsEnabled && ReadLog(log).Length == before && tasks.Count == 0,
            "During a timed pause the selected recent script can still be reviewed without sending input");
        Click(FindButton(prompt, "返回"));
        Require(history.IsVisible && !prompt.IsVisible && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Back from a recent script restores its parent list even when the original target is active");
        history.Close();
        Require(bench.ResumeRepeatSuggestions() == null && bench.RepeatClickSuggestions,
            "Resuming background recognition keeps the recent script available until its original expiry");
        watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var recent = Read<List<RecentRepeat>>(bench, "recentRepeats").Single();
        recent.Expires = Read<Stopwatch>(bench, "clock").ElapsedMilliseconds - 1;
        Invoke(bench, "ShowTrayMenu");
        Require(recentItem.Visibility == Visibility.Collapsed && Read<List<RecentRepeat>>(bench, "recentRepeats").Count == 0,
            "Opening the tray lazily drops an expired suggestion");
        trayMenu.IsOpen = false;

        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "添加脚本"));
        var created = tasks.Single();
        Require(created.Action == "左键 @68px,74px [按住 45ms]" && created.Interval == "300" &&
            created.ForegroundOnly && created.Target.Window == target.Window && !created.Worker.State.HasSession &&
            ReadLog(log).Length == before, "Adding the inferred script preserves timing and coordinates without running it");
        Invoke(bench, "CloseEditor", false);
        bench.StartOne(created);
        await Wait(() => created.Worker.State.Count >= 1, 1350, "the loaded task actively using the native receiver");
        ResetRepeatCooldowns(bench);
        var queriesBeforeBusyOffer = pointQueries();
        SuggestRepeat(bench, pattern);
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && pointQueries() == queriesBeforeBusyOffer,
            "An already active target rejects a redundant suggestion before looking up any learned click position");
        var outputGuard = (Func<IntPtr, bool>)Delegate.CreateDelegate(typeof(Func<IntPtr, bool>), bench,
            typeof(Workbench).GetMethod("OutputAlreadyUsing", Members));
        var busyWindow = target.Window;
        var unrelatedWindow = Read<HwndSource>(bench, "messages").Handle;
        for (var index = 0; index < 2000; index++) outputGuard(busyWindow);
        var allocationsBefore = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        var boundHits = 0;
        for (var index = 0; index < 20000; index++)
        {
            if (outputGuard(busyWindow)) boundHits++;
            if (outputGuard(unrelatedWindow)) boundHits++;
        }
        var allocation = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - allocationsBefore;
        Require(boundHits == 20000 && allocation <= 65536,
            "Forty thousand busy-target checks count only the native receiver and retain a bounded allocation budget");
        File.WriteAllText(Path.Combine(folder, "repeat-busy-target-allocations.txt"), allocation.ToString());
        bench.StopOne(created);
        await Wait(() => !created.Worker.State.HasSession, 1350, "the repeat offer fixture releasing the receiver");
        await DrainDraftReceiver(target.Window, log, 135);
        before = ReadLog(log).Length;
        bench.RemoveTask(created);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt != null && prompt.IsVisible, "A subsequent physical series can offer takeover");
        setForeground(IntPtr.Zero);
        Click(FindButton(prompt, "接手"));
        Require(prompt.IsVisible && tasks.Count == 0 && ReadLog(log).Length == before,
            "A stale foreground confirmation does not create a task or send an event");
        setForeground(target.Window);
        Click(FindButton(prompt, "接手"));
        await Wait(() => tasks.Count == 1 && ReadLog(log).Skip(before).Any(row => row.StartsWith("513 ")), 1350,
            "confirmed mouse output reaches the native receiver");
        var workerTask = tasks.Single();
        Require(workerTask.Worker.State.HasSession && FindButton(prompt, "立即停止").IsVisible &&
            Read<RunJournal>(bench, "runJournal").Snapshot()[0].Source == RunSource.Suggestion,
            "An explicit takeover starts the selected script and presents its own stop control");
        var progress = Read<TextBlock>(prompt, "cadence");
        await Wait(() => progress.Text.StartsWith("已完成 ") && progress.Text != "已完成 0 轮",
            1050, "the visible takeover showing native completions");
        Require(Read<DispatcherTimer>(prompt, "cardTimer").Interval.TotalMilliseconds == 250 &&
            !Read<FrameworkElement>(prompt, "rhythm").IsVisible,
            "The active card uses its existing timer to display completed rounds instead of the static preview");
        var beforeHidingCount = workerTask.Worker.State.Count;
        bench.ChangeShowClickCounts(false);
        await Wait(() => workerTask.Worker.State.Count > beforeHidingCount, 900, "output continuing with its count display off");
        Require(progress.Text == "连点中", "The active card follows the global count setting while native output continues");
        bench.ChangeShowClickCounts(true);
        Click(FindButton(prompt, "暂停"));
        await Wait(() => Read<TextBlock>(prompt, "status").Text == "已暂停", 1000, "the visible takeover showing a pause");
        var pausedRounds = Read<TextBlock>(prompt, "cadence").Text;
        var pausedCount = workerTask.Worker.State.Count;
        await DrainDraftReceiver(target.Window, log, 225);
        var pausedPackets = ReadLog(log).Length;
        await Task.Delay(285);
        Require(Read<TextBlock>(prompt, "cadence").Text == pausedRounds && ReadLog(log).Length == pausedPackets &&
            FindButton(prompt, "继续").IsVisible, "The takeover card pauses delivery, preserves the displayed count, and offers resume in place");
        Click(FindButton(prompt, "继续"));
        await Wait(() => Read<TextBlock>(prompt, "status").Text == "" && workerTask.Worker.State.Count > pausedCount,
            1000, "resuming native output directly from the takeover card");
        CheckButtonRow(prompt, "收起", "暂停", "本轮后停", "立即停止");
        RenderDialog(folder, "repeat-working.png", prompt);
        Click(FindButton(prompt, "立即停止"));
        await Wait(() => !workerTask.Worker.State.HasSession && ReadLog(log).Skip(before).Any(row => row.StartsWith("514 ")), 1350,
            "stopping the inferred script releases the pressed button");
        Require(!workerTask.Worker.State.HasSession && workerTask.Worker.LatestDiagnostics().End == RunEnd.Manual,
            "Stopping a takeover balances native button presses with releases");
        if (prompt.IsVisible) prompt.Close();
        Require(bench.ChangeRepeatClickSuggestions(false) == null && !watcher.Available && !bench.RepeatClickSuggestions &&
            !LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).RepeatClickSuggestions,
            "Turning off suggestions detaches its listener immediately and persists the preference");
        Require(bench.ChangeRepeatClickSuggestions(true) == null && bench.RepeatClickSuggestions,
            "Suggestions can be turned back on without restarting the app");
        bench.RemoveTask(workerTask);
        await CheckRepeatCycle(bench, target, log, folder);
        await CheckRepeatRhythms(bench, target, log, folder, setForeground, foregroundQueries, pointQueries);
        await CheckCoveredCaptureRetry(bench, target.Window, pattern.Point, log, setForeground, setUnderPointer, pointQueries);
        await CheckSettingsCaptureHandoff(bench, target.Window, pattern.Point, log, folder, setForeground);
        await CheckLongRepeatScriptsAndExport(bench, target, log, folder, setForeground);
        await CheckRepeatSuggestionPause(bench, target, log, folder);
        await CheckRepeatCadence(bench, target, log, folder, setForeground);
        await CheckRepeatQuietPresentation(bench, target, log, folder, setForeground);
        await CheckRepeatHandback(bench, target, log, folder, setForeground, setUnderPointer, pointQueries);
        await CheckTakeoverReturn(bench, target, log, folder, setForeground);
        await CheckQuickTakeoverCompletion(bench, target, log, setForeground);
        SendMessage(target.Window, 0x803a, new IntPtr(7), IntPtr.Zero);
        await CheckRepeatPointPreview(bench, target, log, folder, setForeground);
        await CheckRepeatTakeoverScope(bench, target, log, folder, setForeground);
        await CheckCustomRepeatTakeoverScope(bench, target, log, folder, setForeground);
        await CheckCustomRepeatSpeed(bench, target, log, folder, setForeground);
        await CheckTakeoverRoundStop(bench, target, log, folder, setForeground);
        await CheckTakeoverRoundKeys(bench, target, log, folder, setForeground);
        await CheckOrbRunControls(bench, target, log, folder, setForeground);
    }

    private static async Task CheckRepeatTakeoverScope(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        var hwnd = target.Window;
        setForeground(hwnd);
        var left = new ScreenPoint(60, 56);
        var right = new ScreenPoint(154, 112);
        if (!Win.ClientToScreen(hwnd, ref left) || !Win.ClientToScreen(hwnd, ref right))
            throw new InvalidOperationException("The scoped takeover fixture cannot map its input points.");
        var pattern = new RepeatClickPattern(hwnd, new[] { new RepeatClickStep(left, -1, 125, 35),
            new RepeatClickStep(right, -2, 195, 40) });
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var journal = Read<RunJournal>(bench, "runJournal");
        await DrainDraftReceiver(hwnd, log, 116);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var scopeEntry = FindButton(prompt, "接手设置");
        var staleTake = FindButton(prompt, "接手执行");
        var script = FindNamed<TextBox>(prompt, "建议脚本");
        Click(FindButton(prompt, "1.25×"));
        script.Select(0, 5);
        var scaled = script.Text;
        Require(prompt.SelectedScope.Limited == false && Read<RepeatScopePanel>(prompt, "scopePanel") == null,
            "A new suggestion keeps continuous takeover and only creates its scope editor on demand");
        CheckButtonRow(prompt, "显示点位", "接手设置", "接手执行");
        Click(scopeEntry);
        var scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        CheckButtonRow(prompt, scope.Body, "3 轮", "10 轮", "30 轮", "自定轮数");
        CheckButtonRow(prompt, scope.Body, "5 秒", "30 秒", "2 分钟", "自定时长");
        CheckButtonRow(prompt, scope.Actions, "返回", "持续运行", "应用");
        Click(FindButton(scope.Body, "10 轮"));
        Click(staleTake);
        Require(!prompt.CanAcceptChoice && scope.Draft.Rounds == 10 && tasks.Count == 0 && ReadLog(log).Length == before,
            "Choosing a scope or invoking a stale takeover control cannot create a task or send output");
        Click(scope.Back);
        Require(script.IsVisible && script.Text == scaled && script.SelectionLength == 5 && !prompt.SelectedScope.Limited &&
            Read<Button>(prompt, "keyboardButton") == scopeEntry,
            "Back cancels the draft and restores the previous script selection and focus");

        Click(scopeEntry);
        Click(FindButton(scope.Body, "30 秒"));
        OverlayKey(0x1b);
        OverlayKey(0x1b);
        await Task.Delay(30);
        Require(scope.Body.IsVisible && scope.Draft.Seconds == 30, "Holding Escape does not leave the scope editor early");
        OverlayKey(0x1b, 0x0101);
        await Wait(() => script.IsVisible && !scope.Body.IsVisible, 800, "Escape returning to the script and discarding the scope draft");
        Require(prompt.IsVisible && !prompt.SelectedScope.Limited && Read<Button>(prompt, "keyboardButton") == scopeEntry,
            "Escape discards the scope draft and returns exactly one layer");

        Click(scopeEntry);
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(scope.Body, "5 秒"), 750, "same-column scope navigation");
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(scope.Body, "3 轮"), 750, "moving to the round-count choice");
        OverlayKey(0x0d);
        await Wait(() => FindButton(scope.Body, "3 轮").Opacity < .9, 750, "visible press feedback on the round-count choice");
        Require(!scope.Draft.Limited && !prompt.SelectedScope.Limited, "A held confirmation key leaves the drafted and applied scope unchanged");
        OverlayKey(0x0d, 0x0101);
        await Wait(() => scope.Draft.Rounds == 3, 750, "the round-count selection on release");
        RenderDialog(folder, "repeat-scope-150.png", prompt, 1.5);
        Click(FindButton(scope.Actions, "应用"));
        Require(script.IsVisible && script.Text == scaled && prompt.SelectedScope.Rounds == 3 && tasks.Count == 0 &&
            AutomationProperties.GetItemStatus(staleTake) == "3 轮" && ReadLog(log).Length == before,
            "Applying a three-round limit updates the review immediately and still does not start input");
        RenderDialog(folder, "repeat-scoped-review-150.png", prompt, 1.5);

        var nativeRound = new[] { "513 1 " + ((56 << 16) | 60), "514 0 " + ((56 << 16) | 60),
            "516 2 " + ((112 << 16) | 154), "517 0 " + ((112 << 16) | 154) };
        Click(FindButton(prompt, "试跑一轮"));
        await Wait(() => prompt.AwaitingChoice, 1800, "a scoped script rehearsing exactly one round");
        await DrainDraftReceiver(hwnd, log, 117);
        Require(ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(nativeRound) &&
            prompt.SelectedScope.Rounds == 3 && tasks.Count == 0,
            "A rehearsal still sends exactly one native loop and keeps the confirmed three-round scope");
        before = ReadLog(log).Length;
        Click(staleTake);
        var limited = tasks.Single();
        Require(OverlayCapture() == null && Read<TextBlock>(prompt, "cadence").Text.EndsWith(" / 3 轮"),
            "Direct takeover starts from the reviewed script, releases the keyboard, and shows the chosen round limit");
        await Wait(() => !limited.Worker.State.HasSession && FindButton(prompt, "关闭").IsVisible, 1950, "the automatic three-round stop");
        await DrainDraftReceiver(hwnd, log, 118);
        var saved = limited.Snapshot(false);
        var countRecord = journal.Snapshot().First(row => row.TaskId == limited.JournalId && row.Source == RunSource.Suggestion);
        Require(!saved.Infinite && saved.Count == 3 && saved.RunSeconds == 0 && countRecord.Limit == 3 &&
            countRecord.Read().End == RunEnd.CountReached &&
            ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(Enumerable.Range(0, 3).SelectMany(index => nativeRound)),
            "The round limit persists on the new task and posts exactly three balanced native loops");
        prompt.Close();
        bench.RemoveTask(limited);

        ResetRepeatCooldowns(bench);
        var longerHold = new RepeatClickPattern(hwnd, left, -1, 950, 780);
        SuggestRepeat(bench, longerHold);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "接手设置"));
        scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        Click(FindButton(scope.Body, "5 秒"));
        Click(FindButton(scope.Actions, "应用"));
        Click(FindButton(prompt, "返回"));
        Require(prompt.SelectedScope.Seconds == 5 && prompt.SelectedScope.Rounds == 0 && FindButton(prompt, "接手 5 秒").IsVisible,
            "The compact suggestion shows the actual time limit after returning from review without retaining a count limit");
        before = ReadLog(log).Length;
        Click(FindButton(prompt, "接手 5 秒"));
        var timed = tasks.Single();
        Require(Read<TextBlock>(prompt, "reviewInterval").Text == "剩余 5 秒",
            "A time-limited takeover shows its remaining time alongside its live completed rounds");
        await Wait(() => !timed.Worker.State.HasSession && FindButton(prompt, "关闭").IsVisible, 6400, "the five-second native run finishing");
        await DrainDraftReceiver(hwnd, log, 119);
        var run = timed.Worker.LatestDiagnostics();
        var packets = ReadLog(log).Skip(before).Select(row => row.TrimEnd()).ToArray();
        var pair = new[] { nativeRound[0], nativeRound[1] };
        var timing = run.EndedAt - run.StartedAt;
        Require(timed.Infinite && timed.RunSeconds == 5 && run.End == RunEnd.TimeReached &&
            timing >= WaitClock.Ticks(4850) && timing <= WaitClock.Ticks(5750) && packets.Length >= 10 && packets.Length % 2 == 0 &&
            packets.SequenceEqual(Enumerable.Range(0, packets.Length / 2).SelectMany(index => pair)),
            "A timed takeover ends near its deadline and releases a native press held at that deadline");
        File.WriteAllText(Path.Combine(folder, "repeat-scope-timed.txt"),
            (timing * 1000.0 / Stopwatch.Frequency).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "," + packets.Length / 2);
        prompt.Close();
        bench.RemoveTask(timed);
        ResetRepeatCooldowns(bench);

        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "接手设置"));
        scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        Click(FindButton(scope.Body, "10 轮"));
        Click(FindButton(scope.Actions, "应用"));
        Click(FindButton(prompt, "10 轮"));
        Click(FindButton(scope.Actions, "持续运行"));
        Click(FindButton(scope.Actions, "应用"));
        Require(!prompt.SelectedScope.Limited && FindButton(prompt, "接手设置").IsVisible,
            "Restoring continuous mode clears the applied scope and its selection highlight");
        Click(FindButton(prompt, "接手设置"));
        Click(FindButton(scope.Body, "30 秒"));
        Click(FindButton(scope.Actions, "应用"));
        Click(FindButton(prompt, "返回"));
        before = ReadLog(log).Length;
        Click(FindButton(prompt, "添加脚本"));
        var added = tasks.Single();
        var configuration = Path.Combine(folder, "scoped-suggestion.clicker.json");
        LayoutFile.Write(configuration, new SavedLayout { Version = 1, Shortcut = "F10", Jobs = new[] { added.Snapshot(false) }.ToList() });
        var restored = LayoutFile.Read(configuration).Jobs.Single();
        Require(!added.Worker.State.HasSession && restored.Infinite && restored.RunSeconds == 30 && ReadLog(log).Length == before,
            "Adding a scoped suggestion saves its time limit in a readable configuration without sending input");
        Invoke(bench, "CloseEditor", false);
        bench.RemoveTask(added);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
    }

    private static async Task CheckCustomRepeatTakeoverScope(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        var hwnd = target.Window;
        setForeground(hwnd);
        var point = new ScreenPoint(72, 73);
        if (!Win.ClientToScreen(hwnd, ref point)) throw new InvalidOperationException("The custom-limit target point is unavailable.");
        var pattern = new RepeatClickPattern(hwnd, point, -1, 135, 32);
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        await DrainDraftReceiver(hwnd, log, 220);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "接手设置"));
        var scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        Click(FindButton(scope.Body, "3 轮"));
        await UseOwnedDialog<RepeatScopeValueDialog>(prompt, scope.CustomRounds, dialog =>
        {
            FindNamed<TextBox>(dialog, "轮数").Text = "8";
            Click(FindButton(dialog, "返回"));
        });
        Require(scope.Draft.Rounds == 3 && Read<TextBlock>(prompt, "title").Text == "接手设置",
            "Cancelling a custom number returns to the scope panel and retains its previous selection");

        await UseOwnedDialog<RepeatScopeValueDialog>(prompt, scope.CustomRounds, dialog =>
        {
            var input = FindNamed<TextBox>(dialog, "轮数");
            input.Text = "0";
            var confirm = FindButton(dialog, "确认");
            Require(!confirm.IsEnabled, "Zero rounds cannot be confirmed as a custom limit");
            input.Text = "７";
            Require(confirm.IsEnabled, "Fullwidth digits can be used for a valid round limit");
            CheckButtonRow(dialog, "返回", "确认");
            CheckCustomFieldCenters(dialog, input);
            RenderDialog(folder, "repeat-custom-rounds-150.png", dialog, 1.5);
            Click(confirm);
        });
        Require(scope.Draft.Rounds == 7 && !prompt.SelectedScope.Limited &&
            AutomationProperties.GetItemStatus(scope.CustomRounds) == "7 轮" && ReadLog(log).Length == before,
            "Confirming a custom count selects seven rounds as a draft until applying the scope");
        Click(FindButton(scope.Actions, "应用"));
        Require(prompt.SelectedScope.Rounds == 7 && Read<TextBlock>(prompt, "status").Text == "上限 7 轮",
            "The script card shows the custom round limit before any takeover");
        Click(FindButton(prompt, "接手执行"));
        var counted = tasks.Single();
        await Wait(() => !counted.Worker.State.HasSession && FindButton(prompt, "关闭").IsVisible, 2350,
            "a non-preset round limit ending real output");
        await DrainDraftReceiver(hwnd, log, 221);
        var native = ReadLog(log).Skip(before).Where(row => row.StartsWith("513 ") || row.StartsWith("514 ")).ToArray();
        Require(counted.Snapshot(false).Count == 7 && counted.Worker.LatestDiagnostics().End == RunEnd.CountReached &&
            native.Length == 14 && native.Where((row, index) => row.StartsWith(index % 2 == 0 ? "513 " : "514 ")).Count() == 14,
            "A custom seven-round takeover delivers exactly seven physical down and up pairs");
        prompt.Close();
        bench.RemoveTask(counted);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();

        ResetRepeatCooldowns(bench);
        before = ReadLog(log).Length;
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "接手设置"));
        scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        await UseOwnedDialog<RepeatScopeValueDialog>(prompt, scope.CustomDuration, dialog =>
        {
            var hours = FindNamed<TextBox>(dialog, "小时");
            var minutes = FindNamed<TextBox>(dialog, "分钟");
            var seconds = FindNamed<TextBox>(dialog, "秒");
            var confirm = FindButton(dialog, "确认");
            hours.Text = "24";
            minutes.Text = "0";
            seconds.Text = "1";
            Require(!confirm.IsEnabled, "A duration beyond the supported twenty-four hours cannot be applied");
            hours.Text = "0";
            minutes.Text = "60";
            Require(!confirm.IsEnabled, "The custom duration keeps minutes inside the normal time range");
            minutes.Text = "0";
            seconds.Text = "２";
            Require(confirm.IsEnabled, "A non-preset duration accepts fullwidth input and enables confirmation");
            CheckButtonRow(dialog, "返回", "确认");
            CheckCustomFieldCenters(dialog, hours, minutes, seconds);
            RenderDialog(folder, "repeat-custom-duration-150.png", dialog, 1.5);
            Click(confirm);
        });
        Click(FindButton(scope.Actions, "应用"));
        Require(prompt.SelectedScope.Seconds == 2 && prompt.SelectedScope.Rounds == 0 &&
            Read<TextBlock>(prompt, "status").Text == "时限 2 秒" && ReadLog(log).Length == before,
            "Applying a custom time limit updates the same review and does not start output");
        Click(FindButton(prompt, "接手执行"));
        var timed = tasks.Single();
        await Wait(() => !timed.Worker.State.HasSession && FindButton(prompt, "关闭").IsVisible, 3300,
            "a non-preset two-second takeover finishing");
        await DrainDraftReceiver(hwnd, log, 222);
        var outcome = timed.Worker.LatestDiagnostics();
        var elapsed = outcome.EndedAt - outcome.StartedAt;
        var pairs = ReadLog(log).Skip(before).Where(row => row.StartsWith("513 ") || row.StartsWith("514 ")).ToArray();
        Require(timed.RunSeconds == 2 && outcome.End == RunEnd.TimeReached && elapsed >= WaitClock.Ticks(1840) &&
            elapsed <= WaitClock.Ticks(2620) && pairs.Length >= 18 && pairs.Length % 2 == 0 &&
            pairs.Where((row, index) => row.StartsWith(index % 2 == 0 ? "513 " : "514 ")).Count() == pairs.Length,
            "A custom two-second takeover ends on time and releases every native input");
        prompt.Close();
        bench.RemoveTask(timed);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static async Task CheckCustomRepeatSpeed(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        var hwnd = target.Window;
        setForeground(hwnd);
        var point = new ScreenPoint(76, 73);
        if (!Win.ClientToScreen(hwnd, ref point)) throw new InvalidOperationException("The custom-speed target point is unavailable.");
        var shortPress = PrepareRepeatOffer(new RepeatClickPattern(hwnd, point, -1, 45, 1)).AtSpeed(3m);
        Require(shortPress.Pattern.Interval == 15 && shortPress.Pattern[0].Hold == 1,
            "The highest speed preserves a learned short press as an explicit one-millisecond hold");
        var pattern = new RepeatClickPattern(hwnd, point, -1, 360, 90);
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        await DrainDraftReceiver(hwnd, log, 223);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var custom = FindNamed<Button>(prompt, "自定速度");
        await UseOwnedDialog<RepeatSpeedDialog>(prompt, custom, dialog =>
        {
            var field = FindNamed<TextBox>(dialog, "回放速度");
            var confirm = FindButton(dialog, "确认");
            field.Text = "0.24";
            Require(!confirm.IsEnabled, "A speed below the supported range cannot be applied");
            field.Text = "3.01";
            Require(!confirm.IsEnabled, "A speed above the supported range cannot be applied");
            field.Text = "２．２５";
            Require(confirm.IsEnabled, "Fullwidth decimal digits are accepted for a custom speed");
            CheckButtonRow(dialog, "返回", "确认");
            CheckCustomFieldCenters(dialog, field);
            RenderDialog(folder, "repeat-custom-speed-150.png", dialog, 1.5);
            Click(confirm);
        });
        var script = FindNamed<TextBox>(prompt, "建议脚本");
        Require(custom.Content.Equals("2.25×") && prompt.PlaybackSpeed == 2.25m &&
            prompt.SelectedOffer.Pattern.Interval == 160 && script.Text == "左键 @76px,73px [按住 40ms]" &&
            ReadLog(log).Length == before, "A custom speed scales the displayed script and interval without sending input");

        Click(FindButton(prompt, "试跑一轮"));
        await Wait(() => prompt.AwaitingChoice, 1600, "a one-round custom-speed preview");
        await DrainDraftReceiver(hwnd, log, 224);
        var packets = ReadLog(log).Skip(before).Select(row => row.TrimEnd()).ToArray();
        var coordinates = (73 << 16) | 76;
        Require(packets.SequenceEqual(new[] { "513 1 " + coordinates, "514 0 " + coordinates }) &&
            prompt.PlaybackSpeed == 2.25m && tasks.Count == 0,
            "Rehearsing a custom speed posts one balanced click and returns to the same chosen speed");
        before = ReadLog(log).Length;
        Click(FindNamed<Button>(prompt, "添加脚本到工作台"));
        var added = tasks.Single();
        Require(added.Interval == "160" && added.Action == "左键 @76px,73px [按住 40ms]" &&
            !added.Worker.State.HasSession && ReadLog(log).Length == before,
            "Adding a custom-speed script keeps its exact interval and explicit hold without starting it");
        Invoke(bench, "CloseEditor", false);
        bench.RemoveTask(added);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static async Task CheckTakeoverRoundStop(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        var hwnd = target.Window;
        setForeground(hwnd);
        var left = new ScreenPoint(65, 53);
        var right = new ScreenPoint(160, 97);
        if (!Win.ClientToScreen(hwnd, ref left) || !Win.ClientToScreen(hwnd, ref right))
            throw new InvalidOperationException("The round-stop fixture positions are unavailable.");
        var pattern = new RepeatClickPattern(hwnd, new[]
        {
            new RepeatClickStep(left, -1, 440, 240),
            new RepeatClickStep(right, -2, 600, 50)
        });
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        await DrainDraftReceiver(hwnd, log, 226);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "接手"));
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("513 ")), 1200, "first native press for the round stop");
        var task = tasks.Single();
        var finish = FindButton(prompt, "本轮后停");
        Click(finish);
        Require(task.Worker.RoundStopPending && finish.IsEnabled && Equals(finish.Content, "撤销停止") &&
            FindButton(prompt, "立即停止").IsEnabled &&
            Read<TextBlock>(prompt, "status").Text == "将在本轮结束后停止",
            "The running card acknowledges a queued round stop and keeps immediate stop available");
        RenderDialog(folder, "repeat-stop-after-round-150.png", prompt, 1.5);
        await Wait(() => !task.Worker.State.HasSession && FindButton(prompt, "关闭").IsVisible, 1900, "one complete round and stop");
        await DrainDraftReceiver(hwnd, log, 227);
        var packets = ReadLog(log).Skip(before).Select(row => row.TrimEnd()).ToArray();
        var expected = new[] { "513 1 " + ((53 << 16) | 65), "514 0 " + ((53 << 16) | 65),
            "516 2 " + ((97 << 16) | 160), "517 0 " + ((97 << 16) | 160) };
        Require(packets.SequenceEqual(expected) && task.Worker.LatestDiagnostics().End == RunEnd.RoundFinished &&
            Read<TextBlock>(prompt, "cadence").Text == "已完成 1 轮",
            "The visible takeover finishes the two-step round without another press and displays its actual completed count");
        prompt.Close();
        bench.RemoveTask(task);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static async Task CheckTakeoverRoundKeys(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        setForeground(target.Window);
        Invoke(bench, "ObserveForeground");
        var left = new ScreenPoint(65, 53);
        var right = new ScreenPoint(160, 97);
        if (!Win.ClientToScreen(target.Window, ref left) || !Win.ClientToScreen(target.Window, ref right))
            throw new InvalidOperationException("The keyboard takeover fixture points are unavailable.");
        ResetRepeatCooldowns(bench);
        var before = ReadLog(log).Length;
        var pattern = new RepeatClickPattern(target.Window, new[]
        {
            new RepeatClickStep(left, -1, 1180, 160),
            new RepeatClickStep(right, -2, 490, 50)
        });
        SuggestRepeat(bench, pattern);
        var card = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(card, "接手"));
        var task = Read<List<ClickTask>>(bench, "tasks").Single();
        var foreground = Win.GetForegroundWindow();
        Require(OverlayCapture() == null, "Accepting a takeover does not capture the foreground keyboard");
        await Wait(() => ReadLog(log).Length > before, 1150, "the first native click for keyboard round control");
        var surface = (UIElement)card.Content;
        surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = surface });
        Require(OverlayCapture() != null && Win.GetForegroundWindow() == foreground &&
            Read<Button>(card, "keyboardButton") == FindButton(card, "收起") &&
            Read<DispatcherTimer>(OverlayCapture(), "focusWatch") == null,
            "Clicking the takeover card selects its safe fold action without activating the window or polling focus");
        OverlayKey(0x09);
        OverlayKey(0x09, 0x0101);
        OverlayKey(0x27);
        OverlayKey(0x27, 0x0101);
        var round = FindButton(card, "本轮后停");
        await Wait(() => Read<Button>(card, "keyboardButton") == round, 600, "visible keyboard focus on the round control");
        OverlayKey('K', expectHandled: false);
        OverlayKey(0x0d);
        await Wait(() => round.Opacity < 1, 550, "pressed feedback for the round action");
        Require(!task.Worker.RoundStopPending, "Enter displays pressed feedback before applying a round stop on release");
        OverlayKey(0x0d, 0x0101);
        await Wait(() => task.Worker.RoundStopPending && Equals(round.Content, "撤销停止"), 650, "round stop requested by keyboard");
        Require(ReferenceEquals(round.BorderBrush, Glass.Blue) && AutomationProperties.GetName(round) == "撤销本轮后停",
            "The same focused button becomes an accessible undo action");
        CheckButtonRow(card, "收起", "暂停", "撤销停止", "立即停止");
        RenderDialog(folder, "repeat-round-undo-150.png", card, 1.5);
        OverlayKey(0x20);
        OverlayKey(0x20, 0x0101);
        await Wait(() => !task.Worker.RoundStopPending && Equals(round.Content, "本轮后停"), 650, "undoing the round stop with Space");
        await Wait(() => task.Worker.State.Count >= 1, 1350, "completing the current round after undo");
        OverlayKey(0x1b);
        OverlayKey(0x1b);
        Require(card.IsVisible, "Holding Escape keeps the current layer until key release");
        OverlayKey(0x1b, 0x0101);
        await Wait(() => !card.IsVisible && OverlayCapture() == null, 650, "folding the takeover card via Escape");
        Require(task.Worker.State.HasSession && !Read<DispatcherTimer>(card, "cardTimer").IsEnabled,
            "Escape folds the takeover card and releases its keyboard capture while the same run continues");
        await Wait(() => ReadLog(log).Skip(before).Count(row => row.StartsWith("513 ")) >= 2, 1750, "the next native round after undo");
        bench.StopOne(task);
        await Wait(() => !task.Worker.State.HasSession, 950, "stopping the resumed keyboard-controlled takeover");
        await DrainDraftReceiver(target.Window, log, 231);
        var native = ReadLog(log).Skip(before).ToArray();
        Require(native.Count(row => row.StartsWith("513 ")) == native.Count(row => row.StartsWith("514 ")) &&
            native.Count(row => row.StartsWith("516 ")) == native.Count(row => row.StartsWith("517 ")),
            "Undo and keyboard folding preserve balanced native presses and releases");
        bench.RemoveTask(task);
    }

    private static async Task CheckOrbRunControls(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        setForeground(target.Window);
        var first = (ClickTask)Invoke(bench, "MakeTask", new SavedJob { Color = 0, Action = "K [按住 240ms]\r\n430ms J",
            Interval = 900, Count = 8, Infinite = true }, 0, null, false);
        var other = (ClickTask)Invoke(bench, "MakeTask", new SavedJob { Color = 1, Action = "L",
            Interval = 100, Count = 8, Infinite = true }, 1, null, false);
        first.Target = other.Target = target;
        if (Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        var menu = first.Orb.ContextMenu;
        var before = ReadLog(log).Length;
        bench.ToggleOne(other);
        bench.ToggleOne(first);
        await Wait(() => ReadLog(log).Skip(before).Any(row => row.StartsWith("256 75 ")), 1100, "native key down on the first orb's task");
        menu.IsOpen = true;
        var pause = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "暂停这枚"));
        var stop = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "停止这枚"));
        var round = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "本轮后停"));
        Require(round.IsVisible && round.IsEnabled && pause.IsEnabled && stop.IsEnabled,
            "A normal repeating task exposes pause, finish-round and immediate stop from its own orb");
        round.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = true;
        Require(first.Worker.RoundStopPending && Equals(round.Header, "撤销本轮后停") && round.IsVisible,
            "The orb switches to the undo command while its own round stop is queued");
        menu.UpdateLayout();
        if (menu.ActualWidth > 0 && menu.ActualHeight > 0)
            RenderAt(Path.Combine(folder, "orb-round-stop-150.png"), (int)Math.Ceiling(menu.ActualWidth) + 26,
                (int)Math.Ceiling(menu.ActualHeight) + 26, 1.5, Place(menu, 13, 13));
        await Wait(() => !first.Worker.State.HasSession, 1450, "only the first orb finishing its native round");
        await DrainDraftReceiver(target.Window, log, 232);
        var native = ReadLog(log).Skip(before).Where(row => row.Contains(" 75 ") || row.Contains(" 74 "))
            .Select(row => String.Join(" ", row.Split(' ').Take(2))).ToArray();
        Require(first.Worker.LatestDiagnostics().End == RunEnd.RoundFinished && first.Worker.State.Detail == "已按轮次停止" &&
            other.Worker.State.HasSession && native.SequenceEqual(new[] { "256 75", "257 75", "256 74", "257 74" }),
            "Finishing a round from the first orb balances exactly that task's keys and keeps the other task running");
        pause.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(!first.Worker.State.HasSession && menu.IsOpen == false,
            "A pause action left open after a run ends closes the menu without starting a new run");

        var replacementOffset = ReadLog(log).Length;
        bench.ToggleOne(first);
        var replacement = first.Worker.LatestDiagnostics().StartedAt;
        stop.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        round.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(first.Worker.State.HasSession && !first.Worker.Stopping && !first.Worker.RoundStopPending &&
            first.Worker.LatestDiagnostics().StartedAt == replacement,
            "Stale stop and finish-round actions cannot stop the replacement run on the same orb");
        await Wait(() => GroupPacketCount(log, replacementOffset, "257 75 ") == 1, 1050,
            "the replacement releasing its first key before the next step");
        menu.IsOpen = true;
        pause.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(() => first.Worker.State.Phase == RunPhase.Paused, 950, "pausing the replacement from its fresh orb menu");
        menu.IsOpen = true;
        Require(Equals(pause.Header, "继续这枚") && round.IsVisible && other.Worker.State.Running,
            "A paused orb offers resume or a round stop while its sibling keeps running");
        round.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Task.Delay(110);
        Require(first.Worker.RoundStopPending && first.Worker.State.Phase == RunPhase.Paused &&
            GroupPacketCount(log, replacementOffset, "256 74 ") == 0,
            "Scheduling a round stop in the middle of a paused round leaves it paused and sends no next step");
        menu.IsOpen = true;
        pause.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(() => !first.Worker.State.HasSession, 1350, "the resumed round ending");
        await DrainDraftReceiver(target.Window, log, 234);
        native = ReadLog(log).Skip(replacementOffset).Where(row => row.StartsWith("256 75 ") || row.StartsWith("257 75 ") ||
            row.StartsWith("256 74 ") || row.StartsWith("257 74 ")).Select(row => String.Join(" ", row.Split(' ').Take(2))).ToArray();
        Require(first.Worker.LatestDiagnostics().StartedAt == replacement &&
            first.Worker.LatestDiagnostics().End == RunEnd.RoundFinished &&
            native.SequenceEqual(new[] { "256 75", "257 75", "256 74", "257 74" }) && other.Worker.State.HasSession,
            "Resuming a paused round stop completes only its remaining steps on the original session");
        bench.StopOne(other);
        await Wait(() => !first.Worker.State.HasSession && !other.Worker.State.HasSession, 950, "ending both orb control fixtures");
        bench.RemoveTask(first);
        bench.RemoveTask(other);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static void CheckCustomFieldCenters(GlassWindow dialog, params TextBox[] inputs)
    {
        dialog.UpdateLayout();
        var width = ((Border)((Grid)inputs[0].Parent).Parent).ActualWidth;
        foreach (var input in inputs)
        {
            var frame = (Border)((Grid)input.Parent).Parent;
            var center = input.TranslatePoint(new Point(input.ActualWidth / 2, input.ActualHeight / 2), frame);
            if (Math.Abs(frame.ActualWidth - width) > 1 || Math.Abs(center.X - frame.ActualWidth / 2) > 1 ||
                Math.Abs(center.Y - frame.ActualHeight / 2) > 1)
                throw new InvalidOperationException("The numeric columns are not centered on their field frames.");
        }
        Results.Add("The custom numeric fields have equal widths and center their values on both field axes");
    }

    private static RepeatPointPreview.PointMarker[] VisiblePointMarkers()
    {
        return Application.Current.Windows.OfType<RepeatPointPreview.PointMarker>().Where(marker => marker.IsVisible).ToArray();
    }

    private static bool MarkersAt(RepeatPointPreview.PointMarker[] markers, params ScreenPoint[] points)
    {
        return markers.Length == points.Length && points.All(point => markers.Any(marker =>
        {
            Win.Rectangle bounds;
            return Win.GetWindowRect(marker.Hwnd, out bounds) && Math.Abs(bounds.Left + bounds.Width / 2 - point.X) <= 1 &&
                Math.Abs(bounds.Top + bounds.Height / 2 - point.Y) <= 1;
        }));
    }

    private static async Task CheckRepeatPointPreview(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        var hwnd = target.Window;
        setForeground(hwnd);
        var first = new ScreenPoint(50, 52);
        var second = new ScreenPoint(162, 101);
        Require(Win.ClientToScreen(hwnd, ref first) && Win.ClientToScreen(hwnd, ref second),
            "Both marker fixture points map to the native receiver's client area");
        var pattern = new RepeatClickPattern(hwnd, new[] { new RepeatClickStep(first, -1, 180, 30),
            new RepeatClickStep(second, -2, 210, 40), new RepeatClickStep(first, -3, 250, 35) });
        await DrainDraftReceiver(hwnd, log, 115);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var button = FindButton(prompt, "显示点位");
        Require(VisiblePointMarkers().Length == 0 && Read<DispatcherTimer>(prompt, "pointFallback") == null,
            "An unmarked script review creates neither marker windows nor geometry polling");
        var nativeForeground = Win.GetForegroundWindow();
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "0.75×"), 750, "the pace band below the point control");
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == button, 750, "the review's point control");
        OverlayKey(0x0d);
        await Wait(() => button.Opacity < .9, 750, "the marker control giving press feedback");
        Require(VisiblePointMarkers().Length == 0 && ReadLog(log).Length == before, "A held preview key produces no markers or input before release");
        OverlayKey(0x0d, 0x0101);
        await Wait(() => MarkersAt(VisiblePointMarkers(), first, second), 1050, "two centered rings for three anchored actions");
        var markers = VisiblePointMarkers();
        var styles = Win.NoActivate | Win.ClickThrough | Win.ToolWindow;
        Require(markers.All(marker => (Win.Style(marker.Hwnd) & styles) == styles) &&
            Win.GetForegroundWindow() == nativeForeground && ReadLog(log).Length == before &&
            AutomationProperties.GetItemStatus(button) == "正在显示",
            "Visual point preview coalesces identical points and uses nonactivating click-through native windows without output");
        Require(Win.Root(NativeMouse.WindowFromPoint(first)) == hwnd && Win.Root(NativeMouse.WindowFromPoint(second)) == hwnd,
            "Windows hit testing still reaches the receiver at the centers of both rendered markers");
        Require(Read<DispatcherTimer>(prompt, "pointFallback") == null,
            "Active point preview uses the available native hooks without starting a geometry timer");
        RenderDialog(folder, "repeat-point-review-150.png", prompt, 1.5);
        RenderDialog(folder, "repeat-point-ring-150.png", markers[0], 1.5);

        var selected = prompt.SelectedOffer;
        var locations = new ScreenPoint[3];
        var owners = new IntPtr[locations.Length];
        Require(Read<int[]>(selected, "firstPoints").SequenceEqual(new[] { 0, 1, 0 }) &&
            selected.CanRun && selected.TryReadScreenPoints(locations, owners) && owners.All(owner => owner == hwnd) &&
            locations[0].X == locations[2].X && locations[0].Y == locations[2].Y && locations[1].X != locations[0].X,
            "The preview and execution gate share two native coordinate checks across three ordered steps");

        var script = FindNamed<TextBox>(prompt, "建议脚本");
        var secondLine = script.Text.IndexOf('\n') + 1;
        var finalLine = script.Text.LastIndexOf('\n') + 1;
        script.Select(secondLine, 1);
        Require(MarkersAt(EmphasizedMarkers(), second), "Selecting the second script line emphasizes its own native point");
        RenderDialog(folder, "repeat-point-step-150.png", EmphasizedMarkers().Single(), 1.5);
        script.Select(finalLine, 1);
        Require(MarkersAt(EmphasizedMarkers(), first), "The later script line sharing the first coordinate emphasizes the existing first marker");
        script.Select(0, script.Text.Length);
        Require(EmphasizedMarkers().Length == 0 && VisiblePointMarkers().SequenceEqual(markers),
            "Selecting across script lines leaves the existing markers visible without emphasizing a single step");
        var keys = OverlayCapture();
        keys.RouteKey(0x0100, 0x28, ModifierKeys.Control);
        keys.RouteKey(0x0101, 0x28, ModifierKeys.Control);
        await Wait(() => MarkersAt(EmphasizedMarkers(), first), 750, "keyboard selection of the first point");
        keys.RouteKey(0x0100, 0x28, ModifierKeys.Control);
        keys.RouteKey(0x0101, 0x28, ModifierKeys.Control);
        await Wait(() => MarkersAt(EmphasizedMarkers(), second), 750, "keyboard selection of the second point");
        Require(script.SelectedText.Contains("右键") && Read<Border>(prompt, "scriptLineHighlight").IsVisible &&
            ReadLog(log).Length == before,
            "Ctrl and vertical arrows move the script line and native cue without sending an action");
        RenderDialog(folder, "repeat-selected-line-150.png", prompt, 1.5);
        script.Select(finalLine, 1);

        var shift = 41;
        SendMessage(hwnd, 0x803a, new IntPtr(25), new IntPtr(shift));
        await Wait(() => MarkersAt(VisiblePointMarkers(), new ScreenPoint(first.X + shift, first.Y),
            new ScreenPoint(second.X + shift, second.Y)), 950, "the native location notice moving both markers");
        Require(markers.SequenceEqual(VisiblePointMarkers()) && ReadLog(log).Length == before,
            "Native movement repositions both existing markers rather than recreating their windows or sending input");
        SendMessage(hwnd, 0x803a, new IntPtr(25), new IntPtr(-shift));
        await Wait(() => MarkersAt(VisiblePointMarkers(), first, second), 950, "the restored receiver location");

        Click(FindNamed<Button>(prompt, "接手设置"));
        var scope = Read<RepeatScopePanel>(prompt, "scopePanel");
        Require(VisiblePointMarkers().Length == 0 && Read<DispatcherTimer>(prompt, "pointFallback") == null,
            "Entering the takeover settings suspends the point windows and their fallback");
        Click(FindButton(scope.Actions, "返回"));
        Require(MarkersAt(VisiblePointMarkers(), first, second) && MarkersAt(EmphasizedMarkers(), first),
            "Back from the settings revalidates the original points and returns to the previously selected step");
        Click(FindButton(prompt, "1.25×"));
        var scaled = script.Text;
        Require(script.SelectedText.Contains("中键") && MarkersAt(EmphasizedMarkers(), first),
            "Changing speed keeps the same script step selected and the same native point emphasized");
        setForeground(IntPtr.Zero);
        SendMessage(hwnd, 0x803a, new IntPtr(24), IntPtr.Zero);
        await Wait(() => !button.IsEnabled && VisiblePointMarkers().Length == 0, 850, "target focus clearing all previews");
        Require(prompt.IsVisible && script.Text == scaled && ReadLog(log).Length == before && OverlayCapture() == null,
            "Leaving the target removes the cue and keeps the reviewed script and chosen speed available");
        setForeground(hwnd);
        SendMessage(hwnd, 0x803a, new IntPtr(24), IntPtr.Zero);
        await Wait(() => button.IsEnabled, 850, "the returned target re-enabling the point control");
        Require(VisiblePointMarkers().Length == 0, "Returning to the target never silently restores the previous point overlay");
        Click(button);
        await Wait(() => VisiblePointMarkers().Length == 2, 800, "reopening the points explicitly");
        Require(MarkersAt(EmphasizedMarkers(), first), "An explicit point preview restores the selected step after the target returns");
        Click(FindButton(prompt, "返回"));
        Require(VisiblePointMarkers().Length == 0 && FindButton(prompt, "查看脚本").IsVisible &&
            prompt.SelectedOffer.Pattern.Interval < pattern.Interval && OverlayCapture() == null,
            "Returning from the review removes every cue and retains the pending suggestion and chosen speed");
        prompt.Close();

        SendMessage(hwnd, 0x803a, new IntPtr(13), IntPtr.Zero);
        try
        {
            ResetRepeatCooldowns(bench);
            var adjacent = new ScreenPoint(first.X + 48, first.Y + 2);
            var fieldPattern = new RepeatClickPattern(hwnd, new[] { new RepeatClickStep(first, -1, 350, 40),
                new RepeatClickStep(adjacent, -2, 420, 50), new RepeatClickStep(first, -3, 290, 35) });
            SuggestRepeat(bench, fieldPattern);
            prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
            Click(FindButton(prompt, "查看脚本"));
            Click(FindButton(prompt, "显示点位"));
            await Wait(() => MarkersAt(VisiblePointMarkers(), first, adjacent), 800, "the original control's preview points");
            var childWatch = Read<DispatcherTimer>(prompt, "pointFallback");
            Require(childWatch != null && childWatch.IsEnabled && childWatch.Interval.TotalMilliseconds == 450,
                "Only a visible preview of a child receiver starts the slow visibility check");
            var pointPreview = Read<RepeatPointPreview>(prompt, "pointPreview");
            Require(Read<int>(pointPreview, "receiverCount") == 1 && pointPreview.HasChildReceivers && pointPreview.ReceiversVisible(),
                "Two distinct preview points in the same visible native control share one visibility check");
            SendMessage(hwnd, 0x803a, new IntPtr(29), IntPtr.Zero);
            await Wait(() => VisiblePointMarkers().Length == 0, 1000, "a hidden child invalidating its learned receiver point");
            Require(prompt.IsVisible && FindNamed<TextBox>(prompt, "建议脚本").IsVisible && ReadLog(log).Length == before &&
                !prompt.SelectedOffer.CanRun && !childWatch.IsEnabled && !FindButton(prompt, "试跑一轮").IsEnabled &&
                !FindButton(prompt, "接手执行").IsEnabled && FindButton(prompt, "显示点位").IsEnabled,
                "Hiding a learned native control clears its cue, prevents launch, and stops the check with the script review still open");
            SendMessage(hwnd, 0x803a, new IntPtr(30), IntPtr.Zero);
            Require(VisiblePointMarkers().Length == 0, "Showing the control again waits for an explicit request to preview");
            Click(FindButton(prompt, "显示点位"));
            await Wait(() => MarkersAt(VisiblePointMarkers(), first, adjacent), 800, "explicitly reopening the restored control's preview");
            Require(FindButton(prompt, "试跑一轮").IsEnabled && FindButton(prompt, "接手执行").IsEnabled,
                "Once both original points are verified again the review offers a rehearsal and takeover");
            SendMessage(hwnd, 0x803a, new IntPtr(22), IntPtr.Zero);
            await Wait(() => VisiblePointMarkers().Length == 0, 850, "a moved child invalidating its learned receiver point");
            Require(prompt.IsVisible && FindNamed<TextBox>(prompt, "建议脚本").IsVisible && ReadLog(log).Length == before,
                "A changed native receiver clears its stale marker while its available script review remains open");
            prompt.Close();
        }
        finally { SendMessage(hwnd, 0x803a, new IntPtr(14), IntPtr.Zero); }

        var fallbackOffer = PrepareRepeatOffer(pattern);
        var fallback = new RepeatSuggestionWindow(fallbackOffer, choice => { }, true, watchPointGeometry: true);
        try
        {
            fallback.ShowAt();
            Click(FindButton(fallback, "查看脚本"));
            Click(FindButton(fallback, "显示点位"));
            var timer = Read<DispatcherTimer>(fallback, "pointFallback");
            SendMessage(hwnd, 0x803a, new IntPtr(25), new IntPtr(shift));
            await Wait(() => MarkersAt(VisiblePointMarkers(), new ScreenPoint(first.X + shift, first.Y),
                new ScreenPoint(second.X + shift, second.Y)), 950, "the hookless point fallback following the target");
            Click(FindButton(fallback, "隐藏点位"));
            Require(timer.IsEnabled == false && Read<DispatcherTimer>(fallback, "pointFallback") == null &&
                VisiblePointMarkers().Length == 0 && ReadLog(log).Length == before,
                "The hookless geometry fallback is active only for an explicitly shown cue and stops on hide");
        }
        finally
        {
            SendMessage(hwnd, 0x803a, new IntPtr(25), new IntPtr(-shift));
            fallback.Close();
        }
        await CheckOneRepeatStep(bench, hwnd, pattern, log);
    }

    private static async Task CheckOneRepeatStep(Workbench bench, IntPtr window, RepeatClickPattern pattern, string log)
    {
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "1.25×"));
        var script = FindNamed<TextBox>(prompt, "建议脚本");
        var menu = script.ContextMenu;
        var single = menu.Items.OfType<MenuItem>().First();
        script.SelectAll();
        menu.IsOpen = true;
        await Wait(() => menu.IsOpen && !single.IsEnabled, 750, "the unavailable multi-line trial");
        Require(prompt.SelectedScriptStepOffer() == null,
            "Selecting multiple lines leaves the explicit single-step rehearsal unavailable");
        var keys = OverlayCapture();
        keys.RouteKey(0x0100, 0x1b, ModifierKeys.None);
        keys.RouteKey(0x0101, 0x1b, ModifierKeys.None);
        await Wait(() => !menu.IsOpen, 750, "Escape closing only the script menu");
        Require(script.IsVisible && prompt.AwaitingChoice, "Escape closes the script menu one level and keeps the existing review");
        var start = script.Text.IndexOf('\n') + 1;
        script.Select(start, 1);
        menu.IsOpen = true;
        await Wait(() => menu.IsOpen && single.IsEnabled, 750, "the available single-line trial");
        var step = prompt.SelectedScriptStepOffer();
        var expected = prompt.SelectedOffer.Pattern[1];
        Require(step != null && step.Pattern.Count == 1 && step.Pattern[0].Button == -2 &&
            expected.Hold < pattern[1].Hold && step.Pattern[0].Hold == expected.Hold && step.Pattern[0].Gap == expected.Gap &&
            step.Binding == prompt.SelectedOffer.Binding,
            "The context menu offers a rehearsal for exactly the chosen step and preserves its native binding and hold");
        menu.IsOpen = false;
        await DrainDraftReceiver(window, log, 241);
        var before = ReadLog(log).Length;
        Invoke(prompt, "StartScriptKeys", new object[] { null });
        var overlay = OverlayCapture();
        if (!overlay.RouteKey(0x0100, 0x0d, ModifierKeys.Control))
            throw new InvalidOperationException("The selected script did not accept its trial shortcut.");
        await Wait(() => Read<bool>(prompt, "trialStepKey"), 750, "single-step keypress before release");
        Require(!prompt.IsTrial && ReadLog(log).Length == before, "Holding the rehearsal shortcut sends nothing before release");
        var journal = Read<RunJournal>(bench, "runJournal");
        var previous = journal.Snapshot()[0].Id;
        overlay.RouteKey(0x0101, 0x0d, ModifierKeys.Control);
        await Wait(() =>
        {
            var current = journal.Snapshot()[0];
            return current.Id > previous && current.Source == RunSource.SuggestionTrial && current.IsComplete && prompt.AwaitingChoice;
        }, 2000, "the finished single-step rehearsal");
        await DrainDraftReceiver(window, log, 242);
        var packets = ReadLog(log).Skip(before).Where(row => row.StartsWith("51") || row.StartsWith("52")).ToArray();
        Require(packets.Length == 2 && packets[0].StartsWith("516 ") && packets[1].StartsWith("517 ") &&
            journal.Snapshot()[0].Read().Steps == 1 && script.IsVisible && prompt.SelectedOffer.Pattern.Count == 3,
            "The selected-step rehearsal submits one native right press and release then restores the full script");
        before = ReadLog(log).Length;
        previous = journal.Snapshot()[0].Id;
        menu.IsOpen = true;
        await Wait(() => menu.IsOpen && single.IsEnabled, 750, "the returned single-step menu");
        single.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, single));
        await Wait(() => journal.Snapshot()[0].Id > previous && journal.Snapshot()[0].IsComplete && prompt.AwaitingChoice,
            2000, "the menu-started single-step rehearsal");
        await DrainDraftReceiver(window, log, 243);
        packets = ReadLog(log).Skip(before).Where(row => row.StartsWith("51") || row.StartsWith("52")).ToArray();
        Require(!menu.IsOpen && packets.Length == 2 && packets[0].StartsWith("516 ") && packets[1].StartsWith("517 ") &&
            journal.Snapshot()[0].Read().Steps == 1 && script.IsVisible,
            "The script menu starts exactly the same selected step once and closes back to the review");
        prompt.Close();
    }

    private static RepeatPointPreview.PointMarker[] EmphasizedMarkers()
    {
        return VisiblePointMarkers().Where(marker => Read<bool>(marker.Content, "emphasized")).ToArray();
    }

    private static async Task CheckRepeatSuggestionPause(Workbench bench, TargetBinding target, string log, string folder)
    {
        Invoke(bench, "LoadLayout", new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() }, false);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        var taskPoint = new ScreenPoint(68, 74);
        if (!Win.ClientToScreen(target.Window, ref taskPoint)) throw new InvalidOperationException("The paused suggestion fixture cannot map its point");
        var cadence = new RepeatClickPattern(target.Window, taskPoint, -1, 300, 45);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        SuggestRepeat(bench, cadence);
        var offer = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(offer != null && offer.IsVisible, "The temporary pause test begins with a real suggestion");

        bench.PauseRepeatSuggestions(TimeSpan.FromMilliseconds(750));
        var timer = Read<DispatcherTimer>(bench, "repeatPauseTimer");
        Require(bench.RepeatSuggestionsPaused && bench.RepeatSuggestionsEnabled && !watch.Available && !bench.RepeatClickSuggestions &&
            !offer.IsVisible && timer.IsEnabled && LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).RepeatClickSuggestions,
            "Temporary pause removes the passive listener and the unopened offer while preserving the stored enable switch");
        SuggestRepeat(bench, cadence);
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "An obsolete callback cannot open a suggestion while the observer is temporarily paused");
        await Wait(() => bench.RepeatClickSuggestions && !bench.RepeatSuggestionsPaused, 1800, "automatic passive listening resumption");
        Require(!timer.IsEnabled && Read<MousePressWatch>(bench, "repeatClickWatch") != watch,
            "One deadline restores an empty passive listener and goes idle");

        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, cadence);
        offer = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(offer, "查看脚本"));
        Click(FindButton(offer, "0.75×"));
        var chosen = offer.SelectedOffer;
        bench.PauseRepeatSuggestions(TimeSpan.FromMinutes(10));
        Require(offer.IsVisible && offer.SelectedOffer == chosen && !bench.RepeatClickSuggestions,
            "Pausing future suggestions preserves a script the user explicitly opened and adjusted");
        await DrainDraftReceiver(target.Window, log, 115);
        var before = ReadLog(log).Length;
        Click(FindButton(offer, "试跑一轮"));
        await Wait(() => offer.AwaitingChoice, 1400, "an explicit rehearsal while passive suggestions are paused");
        await DrainDraftReceiver(target.Window, log, 116);
        Require(ReadLog(log).Length == before + 2 && bench.RepeatSuggestionsPaused,
            "An explicitly confirmed trial still releases its native click while passive suggestions remain paused");
        offer.Close();

        Invoke(bench, "ShowTrayMenu");
        var tray = Read<QuickMenu>(bench, "trayMenu");
        var resume = tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "恢复重复点击建议"));
        resume.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(bench.RepeatClickSuggestions && !bench.RepeatSuggestionsPaused && !timer.IsEnabled,
            "The tray can restore suggestion listening before the deadline");
        bench.PauseRepeatSuggestions(TimeSpan.FromMilliseconds(450));
        Require(bench.ChangeRepeatClickSuggestions(false) == null && !bench.RepeatSuggestionsEnabled && !timer.IsEnabled,
            "Disabling suggestions cancels a pending automatic resumption");
        await Task.Delay(520);
        Require(!bench.RepeatClickSuggestions && !LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).RepeatClickSuggestions,
            "The former deadline cannot re-enable a disabled setting");
        Require(bench.ChangeRepeatClickSuggestions(true) == null && bench.RepeatClickSuggestions,
            "The normal enable control remains usable after cancelling a pause");

        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var manage = FindNamed<Button>(settings, "建议设置");
        manage.BringIntoView();
        settings.UpdateLayout();
        Click(manage);
        var controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
        var state = FindNamed<TextBlock>(controls, "全局建议状态");
        Require(controls.Owner == settings && state.Text == "建议已开启" &&
            !FindButton(controls, "恢复此窗").IsEnabled && !FindButton(controls, "恢复所有窗口").IsEnabled,
            "Settings opens a dedicated pause panel and an empty window list has no destructive action");
        CheckButtonRow(controls, new[] { FindButton(controls, "5 分钟"), FindButton(controls, "10 分钟"),
            FindButton(controls, "30 分钟"), FindNamed<Button>(controls, "自定暂停时长") });
        CheckButtonRow(controls, "返回", "恢复此窗", "恢复所有窗口");
        var standard = FindNamed<Button>(controls, "常规");
        var slow = FindNamed<Button>(controls, "慢速");
        CheckButtonRow(controls, new[] { standard, slow });
        var standardFace = (Border)standard.Template.FindName("ButtonFace", standard);
        var slowFace = (Border)slow.Template.FindName("ButtonFace", slow);
        Require(AutomationProperties.GetItemStatus(standard) == "已选" &&
            AutomationProperties.GetItemStatus(slow) == "" &&
            standardFace.CornerRadius.Equals(new CornerRadius(10)) && slowFace.CornerRadius.Equals(standardFace.CornerRadius),
            "The default cadence is marked and both choices share the ten-DIP button radius");
        bench.PauseRepeatSuggestions(TimeSpan.FromMilliseconds(400));
        foreach (var minutes in new[] { 5, 30, 10 })
        {
            var preset = FindButton(controls, minutes + " 分钟");
            Click(preset);
            Require(bench.RepeatPauseDuration == TimeSpan.FromMinutes(minutes) &&
                AutomationProperties.GetItemStatus(preset) == "已选" && Read<DispatcherTimer>(bench, "repeatPauseTimer") == timer &&
                state.Text.StartsWith("暂停至 ", StringComparison.Ordinal) && Equals(manage.Content, "暂停中"),
                "Choosing the " + minutes + "-minute preset updates the shared deadline and both live displays");
        }
        await Task.Delay(470);
        Require(bench.RepeatSuggestionsPaused && !bench.RepeatClickSuggestions && timer.IsEnabled &&
            bench.RepeatPauseDuration == TimeSpan.FromMinutes(10),
            "Replacing the imminent deadline prevents an earlier automatic restore");
        Click(slow);
        var slowTick = (System.Windows.Shapes.Path)slow.Tag;
        var standardTick = (System.Windows.Shapes.Path)standard.Tag;
        Require(bench.SlowRepeatCadence && LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).SlowRepeatCadence &&
            AutomationProperties.GetItemStatus(slow) == "已选" && AutomationProperties.GetItemStatus(standard) == "" &&
            slowTick.IsVisible && !standardTick.IsVisible && bench.RepeatSuggestionsPaused && timer.IsEnabled,
            "Selecting slow cadence during a pause persists it and moves the visual check without resuming listening");
        RenderDialog(folder, "repeat-cadence-settings-150.png", controls, 1.5);
        Click(standard);
        RenderDialog(folder, "repeat-pause-settings-entry-150.png", settings, 1.5);
        Click(FindButton(controls, "立即恢复"));
        Require(bench.RepeatClickSuggestions && !timer.IsEnabled && state.Text == "建议已开启" &&
            Equals(manage.Content, "建议设置"), "Manually restoring in the panel cancels the deadline and refreshes Settings in place");
        bench.PauseRepeatSuggestions(TimeSpan.FromMilliseconds(380));
        await Wait(() => state.Text == "建议已开启" && Equals(manage.Content, "建议设置") && !timer.IsEnabled,
            1450, "both open control surfaces updating after automatic restoration");
        Require(!FindButton(controls, "立即恢复").IsVisible && bench.RepeatClickSuggestions,
            "The automatic deadline updates both open control surfaces without a recurring refresh timer");
        var customPause = FindNamed<Button>(controls, "自定暂停时长");
        var settingsPath = Path.Combine(folder, "设置.json");
        await UseOwnedDialog<RepeatScopeValueDialog>(controls, customPause, picker =>
        {
            var hours = FindNamed<TextBox>(picker, "小时");
            var minutes = FindNamed<TextBox>(picker, "分钟");
            var seconds = FindNamed<TextBox>(picker, "秒");
            var confirm = FindButton(picker, "确认");
            CheckButtonRow(picker, "返回", "确认");
            CheckCustomFieldCenters(picker, hours, minutes, seconds);
            Require(picker.Title == "自定暂停", "The pause duration editor has its own contextual heading");
            hours.Text = "1";
            minutes.Text = "0";
            seconds.Text = "60";
            var refused = !confirm.IsEnabled;
            seconds.Text = "02";
            Require(refused && confirm.IsEnabled, "Custom pause validates seconds and enables only a valid duration");
            RenderDialog(folder, "repeat-custom-pause-150.png", picker, 1.5);
            Click(confirm);
        });
        var chosenPause = LayoutFile.ReadSettings(settingsPath);
        Require(bench.RepeatSuggestionsPaused && bench.RepeatPauseDuration == TimeSpan.FromSeconds(3602) &&
            !bench.RepeatClickSuggestions && chosenPause.RepeatPauseDurationTicks == TimeSpan.FromSeconds(3602).Ticks &&
            Equals(customPause.Content, "1:00:02") && AutomationProperties.GetItemStatus(customPause) == "已选",
            "A confirmed custom duration uses the existing pause timer and shows the exact selected time");
        await UseOwnedDialog<RepeatScopeValueDialog>(controls, customPause, picker =>
        {
            var seconds = FindNamed<TextBox>(picker, "秒");
            Require(seconds.Text == "2", "Reopening the custom pause restores the current duration fields");
            seconds.Text = "32";
            SendKey(picker, Key.Escape, UIElement.PreviewKeyDownEvent);
        });
        Require(controls.IsVisible && bench.RepeatSuggestionsPaused &&
            LayoutFile.ReadSettings(settingsPath).RepeatPauseUntilUtcTicks == chosenPause.RepeatPauseUntilUtcTicks,
            "Escape returns to the suggestion settings while preserving the original custom deadline");
        Click(FindButton(controls, "立即恢复"));
        Require(bench.RepeatClickSuggestions && LayoutFile.ReadSettings(settingsPath).RepeatPauseUntilUtcTicks == 0,
            "Manually restoring a custom pause clears its saved deadline");
        SendKey(controls, Key.Escape, UIElement.PreviewKeyDownEvent);
        Require(Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog") == null &&
            settings.IsVisible && manage.IsVisible, "Escape leaves only the pause child and keeps the same Settings controls");
        settings.Close();

        ResetRepeatCooldowns(bench);
        await DrainDraftReceiver(target.Window, log, 117);
        before = ReadLog(log).Length;
        SuggestRepeat(bench, cadence);
        offer = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(offer, "接手"));
        var running = Read<List<ClickTask>>(bench, "tasks").Single();
        await Wait(() => ReadLog(log).Skip(before).Any(line => line.StartsWith("513 ", StringComparison.Ordinal)),
            1350, "an approved press before pausing passive suggestions");
        bench.PauseRepeatSuggestions(TimeSpan.FromMinutes(10));
        var handback = Read<MousePressWatch>(bench, "repeatHandbackWatch");
        Require(running.Worker.State.HasSession && handback.Available && !bench.RepeatClickSuggestions && offer.IsVisible,
            "Pausing future suggestions preserves approved takeover and its pointer handback");
        await Wait(() => ReadLog(log).Skip(before).Count(line => line.StartsWith("513 ", StringComparison.Ordinal)) >= 2,
            1200, "approved output continuing during the passive pause");
        Click(FindButton(offer, "停止"));
        await Wait(() => !running.Worker.State.HasSession && !handback.Available,
            1450, "normal release and handback cleanup while suggestions are paused");
        await DrainDraftReceiver(target.Window, log, 118);
        var native = ReadLog(log).Skip(before).ToArray();
        Require(native.Count(line => line.StartsWith("513 ", StringComparison.Ordinal)) ==
            native.Count(line => line.StartsWith("514 ", StringComparison.Ordinal)) && bench.RepeatSuggestionsPaused &&
            running.Worker.LatestDiagnostics().End == RunEnd.Manual,
            "Manual stop balances approved native output independently of the continuing suggestion pause");
        offer.Close();
        bench.RemoveTask(running);
        Require(bench.ResumeRepeatSuggestions() == null && bench.RepeatClickSuggestions,
            "The passive listener can resume after its active handback listener was released");
    }

    private static async Task CheckRepeatCadence(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        ResetRepeatCooldowns(bench);
        setForeground(target.Window);
        var point = new ScreenPoint(68, 74);
        if (!Win.ClientToScreen(target.Window, ref point)) throw new InvalidOperationException("The slow rhythm point is unavailable.");
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        await DrainDraftReceiver(target.Window, log, 138);
        var before = ReadLog(log).Length;
        var regular = new[] { new RepeatClickStep(point, -1, 300, 55) };
        FeedClickRhythm(watcher, regular, 77700, 6);
        Require(Read<bool>(watcher, "suggestionQueued"), "A regular burst provides a queued suggestion before changing cadence");
        Require(bench.ChangeRepeatCadence(true) == null && Read<MousePressWatch>(bench, "repeatClickWatch") == watcher,
            "Changing cadence updates the existing hook without attaching another listener");
        await Wait(() => !Read<bool>(watcher, "suggestionQueued"), 1100, "the earlier cadence callback clearing");
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && ReadLog(log).Length == before,
            "A queued suggestion from the earlier cadence is discarded without posting input");

        var slow = new[] { new RepeatClickStep(point, -1, 4200, 70) };
        FeedClickRhythm(watcher, slow, 85000, 6);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200, "the slow cadence card");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt.SelectedOffer.Pattern.Interval == 4200 && prompt.SelectedOffer.Pattern[0].Hold == 70 &&
            Read<List<ClickTask>>(bench, "tasks").Count == 0 && ReadLog(log).Length == before,
            "The live slow rhythm shows the measured script without creating a task or posting a click");
        prompt.Close();

        var clients = new[] { new ScreenPoint(50, 60), new ScreenPoint(100, 60), new ScreenPoint(150, 60),
            new ScreenPoint(50, 130), new ScreenPoint(100, 130), new ScreenPoint(150, 130) };
        var gaps = new[] { 3900, 4100, 4200, 4400, 4300, 4300 };
        var steps = clients.Select((client, index) =>
        {
            if (!Win.ClientToScreen(target.Window, ref client)) throw new InvalidOperationException("A slow rhythm point is unavailable.");
            return new RepeatClickStep(client, -1, gaps[index], 70);
        }).ToArray();
        ResetRepeatCooldowns(bench);
        FeedClickRhythm(watcher, steps, 115000, 3);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200, "the long six-step cadence");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var custom = FindNamed<Button>(prompt, "自定速度");
        await UseOwnedDialog<RepeatSpeedDialog>(prompt, custom, dialog =>
        {
            var input = FindNamed<TextBox>(dialog, "回放速度");
            var confirm = FindButton(dialog, "确认");
            input.Text = "0.41";
            var rejectsTooSlow = !confirm.IsEnabled;
            input.Text = "０．４２";
            Require(rejectsTooSlow && confirm.IsEnabled,
                "The slow script rejects speeds exceeding the runtime period and admits the exact supported edge");
            Click(confirm);
        });
        Require(prompt.PlaybackSpeed == .42m && prompt.SelectedOffer.Pattern.Count == 6 &&
            prompt.SelectedOffer.Pattern.Interval == RepeatTiming.MaximumInterval &&
            Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == prompt && ReadLog(log).Length == before,
            "Returning from the speed dialog preserves all six steps at an executable sixty-second period without output");
        prompt.Close();
        Require(bench.ChangeRepeatCadence(false) == null && !LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).SlowRepeatCadence,
            "Restoring regular cadence updates the saved setting immediately");
    }

    private static async Task CheckRepeatQuietPresentation(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        bench.ShowRepeatSuggestionControls(null);
        var controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
        var position = controls.Position;
        Require(controls.Owner == null && FindButton(controls, "关闭") != null,
            "Opening suggestion settings from the tray shows a standalone close action");
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var entry = FindNamed<Button>(settings, "建议设置");
        Click(entry);
        Require(Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog") == controls && controls.Owner == settings &&
            controls.Position.X == position.X && controls.Position.Y == position.Y && FindButton(controls, "返回") != null,
            "Opening the same panel through Settings adopts that parent without recreating or moving the panel");
        var cardChoice = FindNamed<Button>(controls, "卡片");
        var trayChoice = FindNamed<Button>(controls, "托盘");
        CheckButtonRow(controls, new[] { cardChoice, trayChoice });
        var regular = FindNamed<Button>(controls, "常规");
        Require(AutomationProperties.GetItemStatus(cardChoice) == "已选" &&
            Math.Abs(regular.ActualWidth - trayChoice.ActualWidth) <= 1 && regular.ActualHeight == trayChoice.ActualHeight,
            "Both suggestion setting groups share equal hit areas and show the default card choice");
        Click(trayChoice);
        Require(bench.TrayOnlyRepeatSuggestions &&
            LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).TrayOnlyRepeatSuggestions &&
            AutomationProperties.GetItemStatus(trayChoice) == "已选" && AutomationProperties.GetItemStatus(cardChoice) == "",
            "Tray presentation takes effect immediately and persists the selected setting");
        RenderDialog(folder, "repeat-tray-preference-150.png", controls, 1.5);
        SendKey(controls, Key.Escape, UIElement.PreviewKeyDownEvent);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(settings), entry), 1050,
            "focus returning to the settings entry");
        Require(settings.IsVisible && Read<SettingsDialog>(bench, "settingsDialog") == settings &&
            Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog") == null,
            "Escape returns to the exact Settings entry after adopting that parent");
        Click(entry);
        controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
        Click(FindButton(controls, "返回"));
        Require(settings.IsVisible && Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog") == null,
            "The visible Back button returns to the still-open Settings parent");
        Click(entry);
        settings.Close();
        Require(Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog") == null,
            "Closing Settings also closes its suggestion child without leaving an orphan");

        var point = new ScreenPoint(68, 74);
        setForeground(target.Window);
        if (!Win.ClientToScreen(target.Window, ref point)) throw new InvalidOperationException("The quiet suggestion point is unavailable.");
        var rhythm = new[] { new RepeatClickStep(point, -1, 300, 55) };
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var icon = Read<System.Drawing.Icon>(bench, "icon");
        var tray = Read<System.Windows.Forms.NotifyIcon>(bench, "tray");
        await DrainDraftReceiver(target.Window, log, 139);
        var before = ReadLog(log).Length;
        FeedClickRhythm(watcher, rhythm, 212000, 6);
        await Wait(() => entries.Count == 1, 1200, "the quiet suggestion stored in the tray");
        var badge = Read<System.Drawing.Icon>(bench, "repeatNoticeIcon");
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && tray.Icon == badge && tray.Icon != icon &&
            Read<DispatcherTimer>(bench, "repeatNoticeTimer").IsEnabled && ReadLog(log).Length == before,
            "Recognition in tray mode stores a script and changes the native tray icon without opening a card or sending input");
        using (var pixels = badge.ToBitmap())
            pixels.Save(Path.Combine(folder, "repeat-tray-notice-icon.png"), System.Drawing.Imaging.ImageFormat.Png);

        Invoke(bench, "ShowTrayMenu");
        var menu = Read<QuickMenu>(bench, "trayMenu");
        var recent = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议 · 1"));
        Require(recent.Visibility == Visibility.Visible, "The tray menu displays the number of available scripts");
        recent.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        Click(FindButton(history, "查看脚本"));
        var review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(review.IsVisible && review.SelectedOffer.Pattern.Interval == 300 &&
            Read<List<ClickTask>>(bench, "tasks").Count == 0 && ReadLog(log).Length == before,
            "The user can open and inspect a quiet script before any task or output is created");
        Require(bench.ChangeRepeatPresentation(false) == null && review.IsVisible && tray.Icon == icon,
            "Changing presentation preserves the script already being reviewed and clears the tray mark");
        Click(FindButton(review, "返回"));
        history.Close();

        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setForeground(target.Window);
        FeedClickRhythm(watcher, rhythm, 216000, 6);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200,
            "the ordinary automatic card after restoring its mode");
        var automatic = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(automatic.Replaceable && bench.ChangeRepeatPresentation(true) == null && !automatic.IsVisible &&
            entries.Count == 1 && tray.Icon == badge && ReadLog(log).Length == before,
            "Switching a pending automatic card to tray mode preserves it without replaying the script");
        entries[0].Expires = Read<Stopwatch>(bench, "clock").ElapsedMilliseconds + 160;
        Invoke(bench, "UpdateRepeatNotice");
        await Wait(() => tray.Icon == icon && !Read<DispatcherTimer>(bench, "repeatNoticeTimer").IsEnabled, 1200,
            "the last quiet suggestion mark expiring");
        Invoke(bench, "ShowTrayMenu");
        Require(recent.Visibility == Visibility.Collapsed && entries.Count == 0 &&
            ReadLog(log).Length == before && bench.ChangeRepeatPresentation(false) == null,
            "Expiry restores the regular tray icon, stops the expiry timer and retires the menu entry");
        menu.IsOpen = false;
    }

    private static void CheckEarlyRepeatFilters(Workbench bench, MousePressWatch watch, IntPtr window, ScreenPoint point,
        Action<IntPtr> setForeground, Func<int> pointQueries)
    {
        var modifierField = typeof(MousePressWatch).GetField("modifiersHeld", Members);
        var original = modifierField.GetValue(watch);
        var modifiersRead = 0;
        var modifierActive = false;
        modifierField.SetValue(watch, (Func<bool>)(() => { modifiersRead++; return modifierActive; }));
        watch.ResetRepeatObservation();
        var detector = Read<RepeatClickDetector>(watch, "detector");
        try
        {
            var ownWindow = Read<GlassOrb>(bench, "hub").Hwnd;
            var ownRoot = Win.Root(ownWindow);
            uint process;
            if (Win.Thread(ownRoot, out process) == 0 || process != Win.OwnProcess)
                throw new InvalidOperationException("The workbench owns no native window fixture.");
            var clicks = new[] { new RepeatClickStep(point, -1, 300, 45) };
            setForeground(ownWindow);
            var queries = pointQueries();
            const int start = 16000;
            FeedClickRhythm(watch, clicks, start, 12);
            Require(Read<IntPtr>(watch, "inspectedRoot") == ownRoot && Read<uint>(watch, "inspectedAt") == start &&
                modifiersRead == 0 && pointQueries() == queries && !detector.TracingPress && !Read<bool>(watch, "suggestionQueued"),
                "Repeated clicks on a workbench window share one ownership check and skip cadence, modifier and point queries");

            setForeground(window);
            var cooldowns = Read<RepeatSuggestionCooldowns>(bench, "repeatCooldowns");
            var life = new TargetBinding.Handle(window).Life;
            cooldowns.Delay(window, life, Read<Stopwatch>(bench, "clock").ElapsedMilliseconds + 9000);
            FeedClickRhythm(watch, clicks, 20000, 12);
            Require(Read<IntPtr>(watch, "inspectedRoot") == window && Read<uint>(watch, "inspectedAt") == 20000 &&
                modifiersRead == 0 && pointQueries() == queries && !detector.TracingPress,
                "A window with active cooldown skips modifier lookups and reuses its native foreground identity");
            cooldowns.Forget(window, life);
            FeedObservedPointer(watch, point, 0x0201, 23700);
            Require(detector.TracingPress && modifiersRead == 1,
                "Making the scoped window eligible again immediately restores modifier checks");
            modifierActive = true;
            FeedObservedPointer(watch, point, 0x0202, 23745);
            Require(!detector.TracingPress && modifiersRead == 2 && !Read<bool>(watch, "suggestionQueued"),
                "An eligible click still checks modifiers at release and rejects a changed chord");
        }
        finally
        {
            modifierField.SetValue(watch, original);
            watch.ResetRepeatObservation();
            ResetRepeatCooldowns(bench);
            setForeground(window);
        }
    }

    private static void CheckRepeatMovementLifetime(MousePressWatch watch, IntPtr window, ScreenPoint point,
        Func<int> foregroundQueries)
    {
        var detector = Read<RepeatClickDetector>(watch, "detector");
        const int initial = -800;
        FeedObservedPointer(watch, point, 0x0201, initial);
        FeedObservedPointer(watch, point, 0x0200, initial + 2000);
        Require(detector.TracingPress, "A stationary held click remains traceable at its exact timeout even across tick rollover");
        var probes = foregroundQueries();
        FeedObservedPointer(watch, point, 0x0200, initial + 2001);
        for (var index = 0; index < 120; index++) watch.ObservePhysical(0x0200, IntPtr.Zero);
        FeedObservedPointer(watch, point, 0x0202, initial + 2050);
        Require(!detector.TracingPress && foregroundQueries() == probes,
            "Movement past the press timeout ends decoding until a new press and the late release skips native probing");

        var steps = new[] { new RepeatClickStep(point, -1, 300, 45) };
        const int start = 24000;
        FeedClickRhythm(watch, steps, start, 5);
        var deadline = (uint)(start + 1200 + detector.MaximumGap);
        watch.ObserveWindowMoved(window, deadline);
        Require(Read<IntPtr>(watch, "seriesWindow") == window,
            "An unchanged window event at the last eligible millisecond keeps its click cadence");
        watch.ObserveWindowMoved(window, deadline + 1);
        Require(Read<IntPtr>(watch, "seriesWindow") == IntPtr.Zero && !Read<bool>(watch, "suggestionQueued"),
            "A notification after the idle cadence deadline forgets the stale window immediately");
        watch.ResetRepeatObservation();
    }

    private static void CheckRelatedRepeatInput(MousePressWatch watch, IntPtr window,
        Action<IntPtr> setForeground, Func<int> foregroundQueries)
    {
        var menuWatches = (List<MousePressWatch>)typeof(MousePressWatch)
            .GetField("Attached", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Require(watch.Available && !menuWatches.Contains(watch),
            "The installed repeat hook is not visited when dispatching menu and drag watchers");
        SendMessage(window, 0x803a, new IntPtr(13), IntPtr.Zero);
        try
        {
            var field = new ScreenPoint(53, 52);
            if (!Win.ClientToScreen(window, ref field)) throw new InvalidOperationException("The native child point is unavailable.");
            var child = NativeMouse.WindowFromPoint(field);
            if (child == window || child == IntPtr.Zero || Win.Root(child) != window)
                throw new InvalidOperationException("The foreground-alias fixture did not expose a native child.");
            var detector = Read<RepeatClickDetector>(watch, "detector");
            var start = unchecked(Environment.TickCount - 2400);
            for (var index = 0; index < 6; index++)
            {
                setForeground(index % 2 == 0 ? window : child);
                FeedObservedPointer(watch, field, 0x0201, start + index * 300);
                setForeground(index % 2 == 0 ? child : window);
                FeedObservedPointer(watch, field, 0x0202, start + index * 300 + 45);
            }
            Require(Read<IntPtr>(watch, "seriesWindow") == window && Read<bool>(watch, "suggestionQueued") &&
                Read<int>(watch, "pendingRevision") == detector.Revision,
                "Alternating native child and top-level foreground handles learns one same-window rhythm");
            var revision = detector.Revision;
            var queries = foregroundQueries();
            FeedObservedPointer(watch, field, 0x0208, start + 1600);
            Require(detector.Revision == revision && Read<int>(watch, "pendingRevision") == revision &&
                Read<bool>(watch, "suggestionQueued") && foregroundQueries() == queries,
                "An unmatched release leaves the completed suggestion intact and skips all foreground queries");
        }
        finally
        {
            setForeground(window);
            watch.ResetRepeatObservation();
            SendMessage(window, 0x803a, new IntPtr(14), IntPtr.Zero);
        }
    }

    private static async Task CheckCoveredCaptureRetry(Workbench bench, IntPtr window, ScreenPoint point, string log,
        Action<IntPtr> setForeground, Action<IntPtr> setUnderPointer, Func<int> pointQueries)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setForeground(window);
        setUnderPointer(Read<HwndSource>(bench, "messages").Handle);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        watch.ResetRepeatObservation();
        var start = unchecked(Environment.TickCount - 4200);
        var queries = pointQueries();
        var received = ReadLog(log).Length;
        const int gap = 300;
        FeedClickRhythm(watch, new[] { new RepeatClickStep(point, -1, gap, 45) }, start, 6);
        Require(pointQueries() == queries + 1 && !Read<bool>(watch, "suggestionQueued"),
            "A foreground click pattern covered by another native window attempts capture once without queuing a script");
        setUnderPointer(window);
        var moved = new ScreenPoint(point.X + 4, point.Y);
        var steps = new[] { new RepeatClickStep(moved, -1, gap, 45) };
        FeedClickRhythm(watch, steps, unchecked(start + 6 * gap), 5);
        Require(pointQueries() == queries + 1 && !Read<bool>(watch, "suggestionQueued"),
            "Removing the covering surface requires a fresh complete set of matching clicks");
        FeedClickRhythm(watch, steps, unchecked(start + 11 * gap), 1);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1150, "a suggestion after the cover is removed");
        var popup = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(pointQueries() == queries + 2 && popup.AwaitingChoice && popup.TargetWindow == window &&
            popup.SelectedOffer.Pattern.Point.X == moved.X && ReadLog(log).Length == received,
            "A continued physical series retries the capture once at its newly observed point and still waits for approval");
        popup.Close();
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
    }

    private static async Task CheckSettingsCaptureHandoff(Workbench bench, IntPtr window, ScreenPoint point, string log, string folder,
        Action<IntPtr> setForeground)
    {
        setForeground(window);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        watch.ResetRepeatObservation();
        var received = ReadLog(log).Length;
        FeedClickRhythm(watch, new[] { new RepeatClickStep(point, -1, 295, 45) }, unchecked(Environment.TickCount - 2200), 6);
        Require(Read<bool>(watch, "suggestionQueued"), "The click hook has a finished script before Settings opens");
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        FeedObservedPointer(watch, point, 0x0201, Environment.TickCount);
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        try
        {
            await Wait(() => entries.Count == 1, 1250, "the learned script saved silently while Settings is open");
            Require(settings.IsVisible && entries[0].TrayNotice && entries[0].Offer.Handle.Window == window &&
                Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && ReadLog(log).Length == received,
                "Opening Settings before publication saves the finished script without replacing that window or sending output");
        }
        finally { settings.Close(); }
        Invoke(bench, "ReviewRecentRepeat");
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var selected = rows.SelectedItem;
        RenderDialog(folder, "repeat-settings-handoff-150.png", history, 1.5);
        Click(FindButton(history, "查看脚本"));
        var popup = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(popup, "返回"));
        Require(history.IsVisible && rows.SelectedItem == selected && popup.TargetWindow == window && ReadLog(log).Length == received,
            "The script handed to history can return to the same selected row without running");
        history.Close();
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
    }

    private static async Task CheckRepeatRhythms(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground, Func<int> foregroundQueries, Func<int> pointQueries)
    {
        Invoke(bench, "LoadLayout", new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() }, false);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var journal = Read<RunJournal>(bench, "runJournal");
        var point = new ScreenPoint(68, 74);
        if (!Win.ClientToScreen(target.Window, ref point)) throw new InvalidOperationException("The local rhythm point could not be mapped");
        var alternate = new[] { new RepeatClickStep(point, -1, 55, 15), new RepeatClickStep(point, -2, 445, 65) };
        var otherPoint = new ScreenPoint(point.X + 20, point.Y + 20);
        var repeatedPoints = new[] { alternate[0], new RepeatClickStep(otherPoint, -2, 425, 66),
            alternate[1], new RepeatClickStep(otherPoint, -3, 199, 34) };
        var beforeLookups = pointQueries();
        var reusedOffer = PrepareRepeatOffer(new RepeatClickPattern(target.Window, repeatedPoints));
        Require(reusedOffer != null && pointQueries() - beforeLookups == 2 && reusedOffer.Pattern.Count == 4 &&
            reusedOffer.Pattern.Interval == repeatedPoints.Sum(step => step.Gap) &&
            reusedOffer.Sequence.Steps[0].Anchor.Value.Equals(reusedOffer.Sequence.Steps[2].Anchor.Value) &&
            reusedOffer.Sequence.Steps[1].Anchor.Value.Equals(reusedOffer.Sequence.Steps[3].Anchor.Value) &&
            reusedOffer.Sequence.Steps[0].Chord != reusedOffer.Sequence.Steps[2].Chord,
            "A four-step script with two locations validates each point once and keeps distinct actions and timing");
        CheckCaptureSurface(target.Window);

        Invoke(bench, "StopAll", RunEnd.Emergency);
        var queries = foregroundQueries();
        FeedClickRhythm(watcher, alternate, 40000, 3);
        Require(!Read<bool>(watcher, "suggestionQueued") && foregroundQueries() == queries,
            "A suspended suggestion observer skips click recognition and native foreground lookup");
        ResetRepeatCooldowns(bench);

        var elsewhere = Read<GlassOrb>(bench, "hub").Hwnd;
        Require(elsewhere != IntPtr.Zero && elsewhere != target.Window, "The cross-foreground test has a distinct real window handle");
        for (var index = 0; index < 6; index++)
        {
            setForeground(elsewhere);
            FeedObservedPointer(watcher, point, 0x0201, 45000 + 290 * index);
            setForeground(target.Window);
            FeedObservedPointer(watcher, point, 0x0202, 45045 + 290 * index);
        }
        Require(!Read<bool>(watcher, "suggestionQueued") && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Cross-window presses and releases cannot be counted as clicks on the new foreground");

        await DrainDraftReceiver(target.Window, log, 111);
        var before = ReadLog(log).Length;
        FeedClickRhythm(watcher, alternate, 49500, 3);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1250, "the same-point alternating click review");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var rhythm = Read<FrameworkElement>(prompt, "rhythm");
        prompt.UpdateLayout();
        Require(rhythm.IsVisible && rhythm.ActualWidth > 100 && tasks.Count == 0 && ReadLog(log).Length == before,
            "A same-point pattern uses a static timing preview without output or a new task");
        var bars = VisualTreeHelper.GetDrawing(rhythm).Children.OfType<GeometryDrawing>()
            .Select(drawing => drawing.Geometry.Bounds).ToArray();
        var timingScale = rhythm.ActualWidth / 500;
        Require(bars.Length == 3 && Math.Abs(bars[1].Left - (bars[0].Right - bars[2].Right)) < .05 &&
            Math.Abs(bars[2].Left - bars[1].Left - 55 * timingScale) < .05 &&
            Math.Abs(bars[1].Width - 15 * timingScale) < .05 && Math.Abs(bars[2].Width - 65 * timingScale) < .05,
            "The rhythm bars balance their two end margins and retain the unequal native timing and hold widths");
        RenderDialog(folder, "repeat-rhythm-150.png", prompt, 1.5);

        Win.Rectangle compactBounds;
        Win.GetWindowRect(prompt.Hwnd, out compactBounds);
        Click(FindButton(prompt, "查看脚本"));
        Win.Rectangle reviewBounds;
        prompt.UpdateLayout();
        Require(Win.GetWindowRect(prompt.Hwnd, out reviewBounds) &&
            reviewBounds.Top == compactBounds.Top && reviewBounds.Left == compactBounds.Left &&
            reviewBounds.Bottom > compactBounds.Bottom && !Win.Contains(reviewBounds, point),
            "The expanded script review keeps its screen origin and clear access to the learned point");
        var script = FindNamed<TextBox>(prompt, "建议脚本");
        var slow = FindButton(prompt, "0.75×");
        var normal = FindButton(prompt, "1×");
        var fast = FindButton(prompt, "1.25×");
        const string original = "左键 @68px,74px [按住 15ms]\r\n40ms 右键 @68px,74px [按住 65ms]";
        const string slowed = "左键 @68px,74px [按住 20ms]\r\n53ms 右键 @68px,74px [按住 87ms]";
        const string accelerated = "左键 @68px,74px [按住 12ms]\r\n32ms 右键 @68px,74px [按住 52ms]";
        Require(script.Text == original && AutomationProperties.GetItemStatus(normal) == "已选",
            "Review starts at the exact measured speed with testable selection feedback");
        CheckButtonRow(prompt, "0.75×", "1×", "1.25×", "自定速度");
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == slow, 750, "moving from Back to the pace row");
        OverlayKey(0x0d);
        await Wait(() => slow.Opacity < .9, 750, "pace button press feedback");
        Require(script.Text == original && ReadLog(log).Length == before, "Holding the pace key changes neither the script nor the target");
        OverlayKey(0x0d, 0x0101);
        await Wait(() => script.Text == slowed, 750, "setting the slow pace on release");
        Require(AutomationProperties.GetItemStatus(slow) == "已选" && prompt.SelectedOffer.Pattern.Interval == 667 &&
            Read<TextBlock>(prompt, "reviewInterval").Text == "每轮 667 ms" && ReadLog(log).Length == before,
            "Previewing a slower speed scales both hold durations and gaps without clicking");
        OverlayKey(0x28);
        OverlayKey(0x28, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "返回"), 750, "returning to the matching review column");
        Click(fast);
        Require(script.Text == accelerated && prompt.SelectedOffer.Pattern.Interval == 400 &&
            AutomationProperties.GetItemStatus(fast) == "已选",
            "The faster pace keeps anchored coordinates and an exactly rounded cycle duration");
        Click(normal);
        Require(script.Text == original && prompt.SelectedOffer.Pattern.Interval == 500,
            "Restoring the measured pace reproduces the original script exactly");
        Click(slow);
        RenderDialog(folder, "repeat-pace-150.png", prompt, 1.5);

        SendMessage(target.Window, 0x803a, new IntPtr(21), new IntPtr(1));
        Click(FindButton(prompt, "试跑一轮"));
        Require(prompt.IsTrial && !slow.IsEnabled && !fast.IsEnabled, "The running review locks all pace controls until its output ends");
        await Wait(() => prompt.AwaitingChoice, 1700, "the slowed one-point rehearsal returning to its review");
        await DrainDraftReceiver(target.Window, log, 112);
        SendMessage(target.Window, 0x803a, new IntPtr(21), IntPtr.Zero);
        var native = ReadLog(log).Skip(before).Select(row => row.Split(' ')).ToArray();
        var client = (74 << 16) | 68;
        var signature = new[] { "513 1 " + client, "514 0 " + client, "516 2 " + client, "517 0 " + client };
        var trialRecord = journal.Snapshot().First(row => row.Source == RunSource.SuggestionTrial);
        Require(native.Select(row => String.Join(" ", row.Take(3))).SequenceEqual(signature) && trialRecord.Interval == 667 &&
            trialRecord.Read().Cycles == 1 && script.Text == slowed && slow.IsEnabled,
            "A slowed trial posts balanced left and right clicks to the same native point and returns to its chosen pace");
        var timestamps = native.Select(row => Int64.Parse(row[3])).ToArray();
        var gap = (timestamps[2] - timestamps[0]) * 1000.0 / Stopwatch.Frequency;
        var longHold = (timestamps[3] - timestamps[2]) * 1000.0 / Stopwatch.Frequency;
        File.WriteAllText(Path.Combine(folder, "repeat-paced-timing.txt"),
            String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0},{1:0.0}", gap, longHold));
        Require(gap >= 50 && gap <= 145 && longHold >= 55 && longHold <= 155,
            "The native receiver measures the adjusted stage gap and long press");
        Click(FindButton(prompt, "返回"));
        Require(prompt.IsVisible && !script.IsVisible && Read<TextBlock>(prompt, "cadence").Text.Contains("667"),
            "Returning from pace review preserves the scaled pending offer at the previous level");
        before = ReadLog(log).Length;
        Click(FindButton(prompt, "查看脚本"));
        CheckButtonRow(prompt, "返回", "复制脚本", "导出", "试跑一轮", "添加");
        RenderDialog(folder, "repeat-review-actions-150.png", prompt, 1.5);
        var directAdd = FindNamed<Button>(prompt, "添加脚本到工作台");
        Invoke(prompt, "SelectKeyboard", directAdd);
        OverlayKey(0x26);
        OverlayKey(0x26, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindNamed<Button>(prompt, "自定速度"), 750,
            "moving up from the added rightmost button to the nearest pace control");
        OverlayKey(0x28);
        OverlayKey(0x28, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == directAdd, 750, "returning to the nearest script control");
        OverlayKey(0x0d);
        OverlayKey(0x0d, 0x0101);
        await Wait(() => tasks.Count == 1, 950, "adding directly from the script review by keyboard");
        var saved = tasks.Single();
        Require(saved.Action == slowed && saved.Interval == "667" && !saved.Worker.State.HasSession &&
            ReadLog(log).Length == before, "Adding directly from script review preserves the chosen pace without starting output");
        Invoke(bench, "CloseEditor", false);
        bench.RemoveTask(saved);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);

        var clients = new[] { new ScreenPoint(64, 62), new ScreenPoint(120, 62), new ScreenPoint(180, 62),
            new ScreenPoint(64, 132), new ScreenPoint(120, 132), new ScreenPoint(180, 132) };
        var gaps = new[] { 180, 160, 950, 140, 210, 260 };
        var holds = new[] { 30, 40, 720, 25, 65, 70 };
        var six = clients.Select((anchor, index) =>
        {
            var screen = anchor;
            if (!Win.ClientToScreen(target.Window, ref screen)) throw new InvalidOperationException("The six-stage fixture cannot place a point");
            return new RepeatClickStep(screen, -1, gaps[index], holds[index]);
        }).ToArray();
        await DrainDraftReceiver(target.Window, log, 113);
        before = ReadLog(log).Length;
        FeedClickRhythm(watcher, six, 54000, 2);
        Require(!Read<bool>(watcher, "suggestionQueued"), "Two passes of a six-step pattern are insufficient to suggest output");
        FeedClickRhythm(watcher, six, 54000 + 2 * gaps.Sum(), 1);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1250, "the complete six-step proposal");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        script = FindNamed<TextBox>(prompt, "建议脚本");
        Require(prompt.SelectedOffer.Pattern.Count == 6 && script.Text.Split('\n').Length == 6 &&
            prompt.SelectedOffer.Sequence.Steps[2].Hold == 720 && ReadLog(log).Length == before,
            "The six phases appear in the script before consent, including the prolonged third press");
        Click(FindButton(prompt, "1.25×"));
        prompt.UpdateLayout();
        script.ScrollToEnd();
        await Wait(() => script.LineCount >= 6 && script.GetLastVisibleLineIndex() >= script.LineCount - 1,
            950, "the last line of the six-step script");
        Require(script.Text.Contains("@180px,132px") && prompt.SelectedOffer.Pattern.Interval == 1520,
            "The final line of the six-step source is reachable at the selected faster pace");
        script.ScrollToHome();
        await Wait(() => script.GetFirstVisibleLineIndex() == 0, 650, "the beginning of the six-step source");
        RenderDialog(folder, "repeat-six-step-150.png", prompt, 1.5);
        Click(FindButton(prompt, "返回"));
        Click(FindButton(prompt, "接手"));
        await Wait(() => tasks.Count == 1 && ReadLog(log).Length >= before + 12, 2300, "one native pass of the accelerated six-step rhythm");
        var running = tasks.Single();
        var nativeSix = ReadLog(log).Skip(before).Take(12).ToArray();
        var expected = clients.SelectMany(anchor =>
        {
            var coordinates = (anchor.Y << 16) | anchor.X;
            return new[] { "513 1 " + coordinates, "514 0 " + coordinates };
        }).ToArray();
        Click(FindButton(prompt, "立即停止"));
        await Wait(() => !running.Worker.State.HasSession, 1200, "stopping six-step output");
        await DrainDraftReceiver(target.Window, log, 114);
        Require(nativeSix.Select(row => row.TrimEnd()).SequenceEqual(expected) && running.Interval == "1520" &&
            running.ParsedAction.Steps[2].Hold == 576 && running.Worker.LatestDiagnostics().End == RunEnd.Manual,
            "Confirmed faster takeover posts all six native down and up pairs in order and retains the scaled long press");
        if (prompt.IsVisible) prompt.Close();
        bench.RemoveTask(running);
    }

    private static async Task CheckLongRepeatScriptsAndExport(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setForeground(target.Window);
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var clients = Enumerable.Range(0, 10).Select(index => new ScreenPoint(24 + (index % 5) * 45, 57 + 68 * (index / 5))).ToArray();
        var gaps = new[] { 120, 150, 160, 112, 146, 171, 190, 154, 120, 187 };
        var steps = clients.Select((client, index) =>
        {
            if (!Win.ClientToScreen(target.Window, ref client)) throw new InvalidOperationException("A long rhythm point is unavailable.");
            return new RepeatClickStep(client, index % 2 == 0 ? -1 : -2, gaps[index], 25 + index * 5);
        }).ToArray();
        await DrainDraftReceiver(target.Window, log, 140);
        var before = ReadLog(log).Length;
        FeedClickRhythm(watcher, steps, 220000, 2);
        Require(!Read<bool>(watcher, "suggestionQueued") && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Two ten-step rounds are insufficient to offer a script");
        FeedClickRhythm(watcher, steps, 220000 + 2 * gaps.Sum(), 1);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200, "the ten-step suggestion");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var source = FindNamed<TextBox>(prompt, "建议脚本");
        var script = source.Text;
        Require(script.Split('\n').Length == 10 && prompt.SelectedOffer.Pattern.Interval == gaps.Sum() &&
            Enumerable.Range(0, 10).All(index => prompt.SelectedOffer.Pattern[index].Hold == steps[index].Hold) &&
            ReadLog(log).Length == before, "The ten-step review lists each native press and hold without posting any input");
        source.ScrollToEnd();
        await Wait(() => source.LineCount >= 10 && source.GetLastVisibleLineIndex() >= source.LineCount - 1, 950,
            "scrolling to the final learned coordinate");
        Require(source.Text.Contains("@204px,125px"), "The final learned coordinate remains reachable in the long review");
        source.ScrollToHome();

        Click(FindButton(prompt, "1.25×"));
        var export = FindNamed<Button>(prompt, "导出连点配置");
        var scope = FindNamed<Button>(prompt, "接手设置");
        Click(scope);
        Click(FindButton(prompt, "10 轮"));
        Click(FindButton(prompt, "应用"));
        await CancelNativeFileDialog(prompt, export);
        Require(prompt.IsVisible && ReferenceEquals(Read<Button>(prompt, "keyboardButton"), export) &&
            prompt.PlaybackSpeed == 1.25m && prompt.SelectedScope.Rounds == 10 && ReadLog(log).Length == before,
            "Cancelling the native save picker returns focus to Export and preserves the same script, pace and scope");
        var roundsFile = Path.Combine(folder, "十步 配置.clicker.json");
        await SaveNativeFileDialog(prompt, export, roundsFile);
        var restored = LayoutFile.Read(roundsFile);
        var saved = restored.Jobs.Single();
        Require(restored.Portable && saved.Target == null && saved.Action == source.Text &&
            saved.Interval == prompt.SelectedOffer.Pattern.Interval && saved.Count == 10 && !saved.Infinite &&
            saved.RunSeconds == 0 && saved.ForegroundOnly && Read<List<ClickTask>>(bench, "tasks").Count == 0 &&
            ReadLog(log).Length == before && Read<TextBlock>(prompt, "status").Text == "已导出脚本",
            "The native save picker exports an idle unbound profile with the reviewed script, speed and round count");
        CheckButtonRow(prompt, "返回", "复制脚本", "导出", "试跑一轮", "添加");
        source.ScrollToHome();
        prompt.UpdateLayout();
        Require(source.GetFirstVisibleLineIndex() == 0 && source.GetLastVisibleLineIndex() >= 9,
            "All ten action lines fit above the export confirmation on the test desktop");
        RenderDialog(folder, "repeat-ten-step-export-150.png", prompt, 1.5);

        Click(scope);
        Click(FindButton(prompt, "30 秒"));
        Click(FindButton(prompt, "应用"));
        var secondsFile = Path.Combine(folder, "十步 定时.clicker.json");
        await SaveNativeFileDialog(prompt, export, secondsFile);
        saved = LayoutFile.Read(secondsFile).Jobs.Single();
        Require(saved.Infinite && saved.RunSeconds == 30 && saved.Target == null &&
            saved.Interval == prompt.SelectedOffer.Pattern.Interval && saved.Action == source.Text &&
            ReadLog(log).Length == before, "Export preserves a timed scope as a runtime limit without converting it to a round count");

        Click(FindButton(prompt, "试跑一轮"));
        await Wait(() => prompt.AwaitingChoice && ReadLog(log).Length >= before + 20, 2400, "one native ten-step rehearsal");
        await DrainDraftReceiver(target.Window, log, 141);
        var packets = ReadLog(log).Skip(before).Select(row => String.Join(" ", row.TrimEnd().Split(' ').Take(3))).ToArray();
        var expected = clients.SelectMany((point, index) =>
        {
            var coords = (point.Y << 16) | point.X;
            return index % 2 == 0 ? new[] { "513 1 " + coords, "514 0 " + coords } :
                new[] { "516 2 " + coords, "517 0 " + coords };
        }).ToArray();
        Require(packets.SequenceEqual(expected) && prompt.SelectedScope.Seconds == 30,
            "One explicit ten-step rehearsal sends every ordered balanced pair and returns to the chosen duration");
        prompt.Close();

        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setForeground(target.Window);
        Require(bench.ChangeRepeatCadence(true) == null, "The slow cadence can be enabled before learning a sixty-second cycle");
        var slow = steps.Select(step => new RepeatClickStep(step.Point, step.Button, 6000, step.Hold)).ToArray();
        FeedClickRhythm(watcher, slow, 234000, 3);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200, "the sixty-second proposal");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        var slowChoice = FindButton(prompt, "0.75×");
        var fastChoice = FindButton(prompt, "1.25×");
        Click(slowChoice);
        Require(!slowChoice.IsEnabled && fastChoice.IsEnabled && prompt.PlaybackSpeed == 1 &&
            prompt.SelectedOffer.Pattern.Interval == 60000,
            "A sixty-second cycle disables its incompatible slow preset and ignores a stale button action");
        Click(fastChoice);
        Require(prompt.SelectedOffer.Pattern.Interval == 48000 && ReadLog(log).Length == before + 20 &&
            bench.ChangeRepeatCadence(false) == null, "The full slow cycle remains reviewable at a compatible speed without sending output");
        prompt.Close();
        Invoke(bench, "ClearRecentRepeats");
    }

    private static async Task CheckRepeatCycle(Workbench bench, TargetBinding target, string log, string folder)
    {
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var journal = Read<RunJournal>(bench, "runJournal");
        var first = new ScreenPoint(68, 74);
        var second = new ScreenPoint(188, 130);
        if (!Win.ClientToScreen(target.Window, ref first) || !Win.ClientToScreen(target.Window, ref second))
            throw new InvalidOperationException("The repeat cycle fixture points are unavailable");
        await DrainDraftReceiver(target.Window, log, 56);
        var before = ReadLog(log).Length;
        FeedRepeatCycle(watcher, first, second, 3500, true);
        Require(Read<bool>(watcher, "suggestionQueued"), "A recognized loop schedules a single dispatcher handoff");
        await Wait(() => !Read<bool>(watcher, "suggestionQueued"), 1000, "the interrupted handoff");
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && ReadLog(log).Length == before,
            "A wheel interruption discards an already queued repeat proposal");
        FeedRepeatCycle(watcher, first, second, 6000, false);
        FeedObservedPointer(watcher, second, 0x0204, 8160);
        await Wait(() => !Read<bool>(watcher, "suggestionQueued"), 1000, "the inconsistent press invalidating the candidate");
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "A different press invalidates a queued pattern before the user releases it");
        FeedObservedPointer(watcher, second, 0x0205, 8190);

        FeedRepeatCycle(watcher, first, second, 10000, false);
        FeedObservedPointer(watcher, first, 0x0201, 12160);
        FeedObservedPointer(watcher, second, 0x0200, 12170);
        await Wait(() => !Read<bool>(watcher, "suggestionQueued"), 1000, "the in-progress drag invalidating the candidate");
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Dragging cancels a queued pattern as soon as the pointer leaves the press area");
        FeedObservedPointer(watcher, second, 0x0202, 12190);

        FeedRepeatCycle(watcher, second, first, 15000, true);
        FeedRepeatCycle(watcher, first, second, 18000, false);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1250,
            "the latest multi-position click pattern taking over a pending callback");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Win.Rectangle bounds;
        Require(Win.GetWindowRect(prompt.Hwnd, out bounds) && !Win.Contains(bounds, first) &&
            !Win.Contains(bounds, second) && tasks.Count == 0 && ReadLog(log).Length == before,
            "A multi-position suggestion avoids both click locations and has no output before consent");
        CheckButtonRow(prompt, "忽略", "暂停此窗", "添加脚本", "接手");
        RenderDialog(folder, "repeat-cycle-150.png", prompt, 1.5);
        Require(OverlayCapture() == null, "An unsolicited suggestion leaves the target keyboard alone");
        var foreground = Win.GetForegroundWindow();
        var title = Read<TextBlock>(prompt, "title");
        var compactTitle = title.TranslatePoint(new Point(), prompt);
        Click(FindButton(prompt, "查看脚本"));
        var script = FindNamed<TextBox>(prompt, "建议脚本");
        const string source = "左键 @68px,74px [按住 45ms]\r\n225ms 中键 @188px,130px [按住 60ms]";
        Require(script.IsVisible && script.IsReadOnly && script.Text == source && ReadLog(log).Length == before &&
            !Read<DispatcherTimer>(prompt, "cardTimer").IsEnabled,
            "Review displays the exact ordered and timed script without sending it");
        Require(Read<TextBlock>(prompt, "reviewInterval").IsVisible && Read<TextBlock>(prompt, "reviewInterval").Text == "每轮 720 ms",
            "The preview keeps the full cycle interval visible alongside the exact source");
        prompt.UpdateLayout();
        var reviewTitle = title.TranslatePoint(new Point(), prompt);
        Require(Math.Abs(reviewTitle.X - compactTitle.X) < 1 && Math.Abs(reviewTitle.Y - compactTitle.Y) < 1,
            "The title stays on its original baseline when opening the script review");
        CheckButtonRow(prompt, "返回", "复制脚本", "导出", "试跑一轮", "添加");
        Require(OverlayCapture() != null && Read<DispatcherTimer>(OverlayCapture(), "focusWatch") == null &&
            Win.GetForegroundWindow() == foreground && Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "返回"),
            "Opening review selects a safe back action and scopes the keyboard with no added focus polling");
        OverlayKey(0x09);
        OverlayKey(0x09);
        OverlayKey(0x09, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "复制脚本"), 700, "visible keyboard selection");
        Require(ReferenceEquals(FindButton(prompt, "复制脚本").BorderBrush, Glass.Blue),
            "Holding Tab advances the visible focus by one action");
        RenderDialog(folder, "repeat-cycle-script.png", prompt, 1.5);
        OverlayCapture().RouteKey(0x0100, 0x09, ModifierKeys.Shift);
        OverlayKey(0x09, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "返回"), 700, "reverse keyboard navigation");
        Require(Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "返回"),
            "Shift plus Tab walks the same row in the opposite direction");
        OverlayKey('K', expectHandled: false);
        OverlayKey(0x1b, flags: 0x12, expectHandled: false);
        Require(script.IsVisible && OverlayCapture() != null,
            "Unrelated keystrokes and injected Escape pass through the review scope");
        OverlayKey(0x1b);
        OverlayKey(0x1b);
        await Task.Delay(35);
        Require(script.IsVisible, "A held Escape waits for release before changing review layers");
        OverlayKey(0x1b, 0x0101);
        await Wait(() => !script.IsVisible, 700, "Escape returning to the same suggestion");
        Require(prompt.IsVisible && FindButton(prompt, "查看脚本").IsVisible && OverlayCapture() == null,
            "Escape backs out of script review one layer and releases the target keyboard");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "显示点位"));
        await Wait(() => VisiblePointMarkers().Length == 2, 850, "both reviewed points before an approved trial");
        OverlayKey(0x25);
        OverlayKey(0x25, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindNamed<Button>(prompt, "添加脚本到工作台"), 700,
            "left navigation wrapping to the final visible action");
        OverlayKey(0x25);
        OverlayKey(0x25, 0x0101);
        await Wait(() => Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "试跑一轮"), 700,
            "left navigation reaching rehearsal without adding a task");
        OverlayKey(0x0d);
        OverlayKey(0x0d);
        await Wait(() => FindButton(prompt, "试跑一轮").Opacity < .9, 700, "keyboard press feedback");
        Require(!prompt.IsTrial && ReadLog(log).Length == before, "A highlighted rehearsal starts only on key release");
        OverlayKey(0x0d, 0x0101);
        await Wait(() => prompt.IsTrial, 1100, "keyboard confirmation starting the rehearsal");
        Require(VisiblePointMarkers().Length == 0, "Starting the approved rehearsal releases all point markers before playback");
        Require(tasks.Count == 0, "Explicit rehearsal starts without writing a task");
        await Wait(() => prompt.AwaitingChoice, 1800, "one rehearsal round and return to review");
        await DrainDraftReceiver(target.Window, log, 57);
        var signature = new[] { "513 1 " + ((74 << 16) | 68), "514 0 " + ((74 << 16) | 68),
            "519 16 " + ((130 << 16) | 188), "520 0 " + ((130 << 16) | 188) };
        var sentOnce = ReadLog(log).Skip(before).Select(row => row.TrimEnd()).ToArray();
        Require(sentOnce.SequenceEqual(signature), "One rehearsal sends exactly the four native mouse packets in order");
        var completed = journal.Snapshot().First(row => row.Source == RunSource.SuggestionTrial);
        Require(completed.IsTrial && completed.Read().End == RunEnd.CountReached &&
            completed.Read().Cycles == 1 && RunReport.SourceText(completed.Source) == "试跑点击建议",
            "The history distinguishes a completed click suggestion rehearsal");
        Require(tasks.Count == 0 &&
            FindButton(prompt, "试跑一轮").IsVisible && script.Text == source &&
            Read<Button>(prompt, "keyboardButton") == FindButton(prompt, "试跑一轮"),
            "A completed rehearsal restores the same script and keyboard selection without a saved task");

        before = ReadLog(log).Length;
        Click(FindButton(prompt, "试跑一轮"));
        await Wait(() => ReadLog(log).Length > before, 1100, "the first press of the cancellation rehearsal");
        OverlayKey(0x1b);
        OverlayKey(0x1b, 0x0101);
        await Wait(() => prompt.AwaitingChoice, 1100, "the cancelled rehearsal returning to review");
        await DrainDraftReceiver(target.Window, log, 58);
        Require(ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(signature.Take(2)) &&
            journal.Snapshot().First(row => row.Source == RunSource.SuggestionTrial).Read().End == RunEnd.Manual &&
            FindButton(prompt, "试跑一轮").IsVisible,
            "Cancelling a rehearsal releases its current click and skips the remaining phases");

        Click(FindButton(prompt, "返回"));
        Require(prompt.IsVisible && FindButton(prompt, "查看脚本").IsVisible && Read<DispatcherTimer>(prompt, "cardTimer").IsEnabled,
            "The visible back button returns to the same pending decision after a rehearsal");
        before = ReadLog(log).Length;
        SendMessage(target.Window, 0x803a, new IntPtr(21), new IntPtr(1));
        Click(FindButton(prompt, "接手"));
        await Wait(() => tasks.Count == 1 && ReadLog(log).Length >= before + 8, 2700, "two complete native replay loops");
        Click(FindButton(prompt, "立即停止"));
        var task = tasks.Single();
        await Wait(() => !task.Worker.State.HasSession, 1200, "takeover cleanup");
        await DrainDraftReceiver(target.Window, log, 59);
        SendMessage(target.Window, 0x803a, new IntPtr(21), IntPtr.Zero);
        var sent = ReadLog(log).Skip(before).Select(row => row.Split(' ')).ToArray();
        var nativeOrder = sent.Select(row => String.Join(" ", row.Take(3))).ToArray();
        Require(task.Action == source && task.Interval == "720" && nativeOrder.Take(8).SequenceEqual(signature.Concat(signature)) &&
            sent.Count(row => row[0] == "513") == sent.Count(row => row[0] == "514") &&
            sent.Count(row => row[0] == "519") == sent.Count(row => row[0] == "520"),
            "Taking over repeats the exact reviewed order and both native buttons finish balanced");
        var stamp = sent.Take(5).Select(row => Int64.Parse(row[3])).ToArray();
        var gap = (stamp[2] - stamp[0]) * 1000.0 / Stopwatch.Frequency;
        var wrap = (stamp[4] - stamp[2]) * 1000.0 / Stopwatch.Frequency;
        File.WriteAllText(Path.Combine(folder, "repeat-cycle-timing.txt"),
            String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0},{1:0.0}", gap, wrap));
        Require(gap >= 210 && gap <= 345 && wrap >= 365 && wrap <= 535,
            "Native receiver timestamps follow the distinct 270 ms stage gap and 450 ms wrap gap");
        if (prompt.IsVisible) prompt.Close();

        var jobs = Enumerable.Range(0, LayoutFile.MaxJobs).Select(color =>
            new SavedJob { Color = color, Action = "K", Interval = 300, Count = 5 }).ToList();
        Invoke(bench, "LoadLayout", new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = jobs }, false);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        ResetRepeatCooldowns(bench);
        var pattern = new RepeatClickPattern(target.Window, first, -1, 300, 45);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        before = ReadLog(log).Length;
        Require(prompt.AwaitingChoice && !FindButton(prompt, "接手").IsEnabled && !FindButton(prompt, "添加脚本").IsEnabled &&
            tasks.Count == LayoutFile.MaxJobs && ReadLog(log).Length == before,
            "A full workspace visibly disables the two actions that save a task");
        CheckButtonRow(prompt, "忽略", "暂停此窗", "添加脚本", "接手");
        RenderDialog(folder, "repeat-capacity-150.png", prompt, 1.5);
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "试跑一轮"));
        await Wait(() => prompt.AwaitingChoice, 1800, "the rehearsal with every saved task slot occupied");
        await DrainDraftReceiver(target.Window, log, 60);
        Require(tasks.Count == LayoutFile.MaxJobs &&
            ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(signature.Take(2)),
            "A one-round rehearsal is still available when there are no free task slots");
        Click(FindButton(prompt, "返回"));
        bench.RemoveTask(tasks.Last());
        Require(prompt.AwaitingChoice && FindButton(prompt, "接手").IsEnabled && FindButton(prompt, "添加脚本").IsEnabled,
            "Freeing one task slot re-enables saving and takeover on the same suggestion");
        prompt.Close();
    }

    private static async Task CheckRepeatHandback(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground, Action<IntPtr> setUnderPointer, Func<int> pointQueries)
    {
        Invoke(bench, "LoadLayout", new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>() }, false);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var journal = Read<RunJournal>(bench, "runJournal");
        var first = new ScreenPoint(68, 74);
        var second = new ScreenPoint(188, 130);
        if (!Win.ClientToScreen(target.Window, ref first) || !Win.ClientToScreen(target.Window, ref second))
            throw new InvalidOperationException("The manual handback fixture points are unavailable");
        var pattern = new RepeatClickPattern(target.Window, new[] { new RepeatClickStep(first, -1, 700, 380),
            new RepeatClickStep(second, -2, 500, 60) });
        var pair = new[] { "513 1 " + ((74 << 16) | 68), "514 0 " + ((74 << 16) | 68) };

        var offer = PrepareRepeatOffer(pattern);
        var busy = true;
        string copied = null;
        var copyProbe = new RepeatSuggestionWindow(offer, choice => { throw new InvalidOperationException("Copy should not accept a suggestion."); },
            false, source =>
            {
                if (busy) throw new ExternalException("Clipboard is busy.");
                copied = source;
            });
        copyProbe.ShowAt();
        Click(FindButton(copyProbe, "查看脚本"));
        Click(FindButton(copyProbe, "复制脚本"));
        Require(Read<TextBlock>(copyProbe, "status").Text == "剪贴板忙，请重试" && FindButton(copyProbe, "复制脚本").IsVisible,
            "A busy clipboard leaves script review and retry available");
        busy = false;
        Require(OverlayCapture().RouteKey(0x0100, 'C', ModifierKeys.Control),
            "The active script review routes its copy shortcut");
        OverlayKey('C', 0x0101);
        await Wait(() => copied != null, 700, "the script review copy shortcut");
        Require(copied == offer.Sequence.Source && Read<TextBlock>(copyProbe, "status").Text == "已复制脚本" &&
            copyProbe.FocusProtected && tasks.Count == 0,
            "Copy exports the precise formed script without accepting it or taking focus");
        var selectedText = FindNamed<TextBox>(copyProbe, "建议脚本");
        selectedText.Select(0, 9);
        copied = null;
        OverlayCapture().RouteKey(0x0100, 'C', ModifierKeys.Control);
        OverlayKey('C', 0x0101);
        await Wait(() => copied != null, 700, "the selected script text");
        Require(copied == selectedText.SelectedText && copied != offer.Sequence.Source &&
            Read<TextBlock>(copyProbe, "status").Text == "已复制所选文本",
            "The copy shortcut preserves the user's selected portion of script text");
        Click(FindButton(copyProbe, "1.25×"));
        copied = null;
        Click(FindButton(copyProbe, "复制脚本"));
        Require(copied == copyProbe.SelectedOffer.Sequence.Source && copied == selectedText.Text &&
            copied != offer.Sequence.Source && tasks.Count == 0,
            "The copy button exports the adjusted source while keeping the suggestion unaccepted");
        Invoke(OverlayCapture(), "OutsidePress", new ScreenPoint(-20000, -20000), 0x0201);
        Require(copyProbe.IsVisible && FindButton(copyProbe, "返回").IsVisible && OverlayCapture() == null,
            "Clicking outside releases the keyboard and preserves the opened script");
        copyProbe.Close();

        await DrainDraftReceiver(target.Window, log, 61);
        var before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "接手"));
        var workerTask = tasks.Single();
        var watcher = Read<MousePressWatch>(bench, "repeatHandbackWatch");
        await Wait(() => ReadLog(log).Length > before, 1150, "the first native press during takeover");
        Require(watcher.Available && ReadLog(log).Skip(before).Count() == 1,
            "Manual handback is armed while the clicker's first native button is down");
        Require(!FeedObservedPointer(watcher, first, 0x0201, 21100, flags: 1, handback: true) &&
            workerTask.Worker.State.HasSession, "Injected presses leave a guided takeover running");
        setUnderPointer(prompt.Hwnd);
        Require(!FeedObservedPointer(watcher, first, 0x0201, 21110, handback: true) && workerTask.Worker.State.HasSession,
            "A press over the suggestion surface cannot claim the target window's automation");
        setUnderPointer(target.Window);
        setForeground(IntPtr.Zero);
        Require(!FeedObservedPointer(watcher, first, 0x0201, 21120, handback: true) && workerTask.Worker.State.HasSession,
            "An event outside the original foreground window cannot stop its takeover");
        setForeground(prompt.Hwnd);
        setUnderPointer(prompt.Hwnd);
        var unrelatedQueries = pointQueries();
        var tookBackUnrelatedClick = FeedObservedPointer(watcher, first, 0x0201, 21124, handback: true);
        var tookBackUnrelatedWheel = FeedObservedPointer(watcher, first, 0x020a, 21125, handback: true);
        Require(Win.Root(prompt.Hwnd) != target.Window && pointQueries() == unrelatedQueries &&
            !tookBackUnrelatedClick && !tookBackUnrelatedWheel && workerTask.Worker.State.HasSession,
            "Unrelated native foreground presses and wheel actions skip hit testing while takeover stays active");
        setForeground(target.Window);
        setUnderPointer(target.Window);

        for (var index = 0; index < 12000; index++) watcher.ObserveHandback(0x0200, IntPtr.Zero);
        var timer = new Stopwatch();
        var memory = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        timer.Start();
        for (var index = 0; index < 1000000; index++) watcher.ObserveHandback(0x0200, IntPtr.Zero);
        timer.Stop();
        var allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - memory;
        Require(workerTask.Worker.State.HasSession && allocated <= 65536,
            "Mouse moves skip all packet reads and allocations while handback is armed");
        var matchingQueries = pointQueries();
        Require(FeedObservedPointer(watcher, first, 0x0201, 21130, handback: true) && pointQueries() == matchingQueries + 1,
            "A physical press in the original foreground window immediately requests handback");
        await Wait(() => !workerTask.Worker.State.HasSession && Read<TextBlock>(prompt, "title").Text == "鼠标已交回",
            1200, "manual handback status and output release");
        await DrainDraftReceiver(target.Window, log, 62);
        File.WriteAllText(Path.Combine(folder, "repeat-handback-timing.txt"), "1000000," +
            timer.Elapsed.TotalMilliseconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + "," + allocated);
        Require(ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(pair) &&
            Read<TextBlock>(prompt, "cadence").Text == "已完成 0 轮" && !watcher.Available,
            "Taking the mouse back balances the held press, skips later phases, and detaches its listener");
        Require(journal.Snapshot().First(row => row.Source == RunSource.Suggestion).Read().End == RunEnd.PointerHandback,
            "Run history distinguishes a user pointer handback from an explicit stop");
        RenderDialog(folder, "repeat-handback-150.png", prompt, 1.5);
        Click(FindButton(prompt, "关闭"));
        bench.RemoveTask(workerTask);
        SuggestRepeat(bench, pattern);
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "The cooldown gives the user control before another suggestion can appear");

        before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "接手"));
        workerTask = tasks.Single();
        watcher = Read<MousePressWatch>(bench, "repeatHandbackWatch");
        var runProgress = Read<DispatcherTimer>(prompt, "cardTimer");
        Click(FindButton(prompt, "收起"));
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && bench.ChangeRepeatClickSuggestions(false) == null &&
            watcher.Available && !bench.RepeatClickSuggestions,
            "Hiding the status and turning off new suggestions preserves handback for the existing takeover");
        Require(!runProgress.IsEnabled && workerTask.Worker.State.HasSession,
            "Closing the running card stops its display refresh while the actual takeover continues");
        await Wait(() => ReadLog(log).Length > before, 1100, "an active click behind the dismissed card");
        Require(FeedObservedPointer(watcher, first, 0x020e, 22000, handback: true),
            "A horizontal wheel event reclaims the hidden takeover");
        await Wait(() => !watcher.Available, 1200, "the hidden takeover releasing its observer");
        await DrainDraftReceiver(target.Window, log, 63);
        Require(ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(pair) &&
            workerTask.Worker.LatestDiagnostics().End == RunEnd.PointerHandback,
            "Handback behind the dismissed card releases the same native press exactly once");
        bench.RemoveTask(workerTask);
        Require(bench.ChangeRepeatClickSuggestions(true) == null, "Recognition remains available after a handback while disabled");

        before = ReadLog(log).Length;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, pattern);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "试跑一轮"));
        watcher = Read<MousePressWatch>(bench, "repeatHandbackWatch");
        await Wait(() => ReadLog(log).Length > before, 1100, "the first native press of the one-round rehearsal");
        Require(FeedObservedPointer(watcher, first, 0x020b, 23000, handback: true),
            "A physical side-button press also reclaims a one-round rehearsal");
        await Wait(() => prompt.AwaitingChoice, 1200, "the rehearsal after manual handback");
        await DrainDraftReceiver(target.Window, log, 64);
        Require(FindButton(prompt, "试跑一轮").IsVisible && Read<TextBlock>(prompt, "status").Text == "鼠标已交回" &&
            tasks.Count == 0 && ReadLog(log).Skip(before).Select(row => row.TrimEnd()).SequenceEqual(pair),
            "Manual interruption returns a rehearsal to its own script and releases its native press");
        prompt.Close();
    }

    private static async Task CheckTakeoverReturn(Workbench bench, TargetBinding target, string log, string folder,
        Action<IntPtr> setForeground)
    {
        setForeground(target.Window);
        Invoke(bench, "ObserveForeground");
        ResetRepeatCooldowns(bench);
        var point = new ScreenPoint(70, 75);
        Require(Win.ClientToScreen(target.Window, ref point), "The return fixture has a native click point");
        var before = ReadLog(log).Length;
        SuggestRepeat(bench, new RepeatClickPattern(target.Window, point, -1, 900, 40));
        var original = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(original, "接手"));
        var task = Read<List<ClickTask>>(bench, "tasks").Single();
        var started = task.Worker.LatestDiagnostics().StartedAt;
        await Wait(() => task.Worker.State.Count == 1, 1200, "the first native round before folding the card");
        Click(FindButton(original, "暂停"));
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused, 850, "manual pause before card recovery");
        await DrainDraftReceiver(target.Window, log, 226);
        var packets = ReadLog(log).Length;
        var position = original.Position;
        var area = Glass.Screen(position).WorkingArea;
        var shifted = new ScreenPoint(position.X + (position.X > area.Left + area.Width / 2 ? -28 : 28),
            position.Y + (position.Y > area.Top + area.Height / 2 ? -19 : 19));
        await DragRepeatCard(original, shifted);
        Require(original.Position.X == shifted.X && original.Position.Y == shifted.Y &&
            task.Worker.State.Phase == RunPhase.Paused && ReadLog(log).Length == packets,
            "Dragging the takeover header moves the card in device pixels and preserves its paused run");
        position = original.Position;
        Click(FindButton(original, "收起"));
        Require(!original.IsVisible && !Read<DispatcherTimer>(original, "cardTimer").IsEnabled &&
            Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "A folded takeover has no visible card or running card refresh timer");
        Require(bench.ChangeRepeatClickSuggestions(false) == null, "New suggestions can be disabled independently of an active takeover");

        var tray = Read<QuickMenu>(bench, "trayMenu");
        var returnFromTray = tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "返回接手卡片"));
        Invoke(bench, "ShowTrayMenu");
        Require(returnFromTray.IsVisible, "The tray offers a return to the existing paused takeover with suggestions disabled");
        returnFromTray.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var restored = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(restored != null && restored != original && restored.IsVisible &&
            restored.Position.X == position.X && restored.Position.Y == position.Y &&
            Read<RepeatWorker>(restored, "takeoverWorker") == task.Worker &&
            task.Worker.LatestDiagnostics().StartedAt == started && FindButton(restored, "继续").IsVisible &&
            Read<TextBlock>(restored, "cadence").Text == "已完成 1 轮" && ReadLog(log).Length == packets,
            "Returning through the tray restores position, count and pause on the same run without posting input");
        Invoke(bench, "ShowTrayMenu");
        Require(!returnFromTray.IsVisible, "The tray return is hidden while the card is already visible");
        tray.IsOpen = false;

        if (Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        Invoke(bench, "ShowEditor", task, null);
        var editor = Read<TaskPanel>(bench, "panel");
        var repeat = Read<object>(editor, "repeat");
        Click(Read<Button>(repeat, "Toggle"));
        await TypeNumber(editor, (Border)Read<FrameworkElement>(repeat, "field"), "7");
        await Wait(() => Read<TextBlock>(restored, "cadence").Text == "已完成 1 / 7 轮",
            850, "the changed live round limit on the card");
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        var seconds = TimingSurface(FindNamed<TextBox>(settings, "自动停止时限"));
        await TypeNumber(settings, seconds, "30");
        Click(FindButton(settings, "应用"));
        var remaining = Read<TextBlock>(restored, "reviewInterval");
        await Wait(() => remaining.IsVisible && remaining.Text.StartsWith("剩余 "), 850, "the active run deadline beside the task name");
        var firstDeadline = remaining.Text;
        await Wait(() => remaining.Text != firstDeadline, 1650, "the countdown ticking during manual pause");
        Require(FindButton(restored, "继续").IsVisible && ReadLog(log).Length == packets,
            "The actual deadline can count down without resuming output or replacing the pause feedback");
        RenderDialog(folder, "repeat-takeover-return-150.png", restored, 1.5);
        await TypeNumber(settings, seconds, "0");
        Click(FindButton(settings, "应用"));
        await Wait(() => !remaining.IsVisible, 850, "removing a changed deadline from the existing card");
        settings.Close();
        Invoke(bench, "CloseEditor", true);
        Click(FindButton(restored, "收起"));

        var orbMenu = task.Orb.ContextMenu;
        var returnFromOrb = orbMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "返回接手卡片"));
        orbMenu.IsOpen = true;
        Require(returnFromOrb.IsVisible, "The task's own orb offers to return to its folded takeover");
        returnFromOrb.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        restored = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(restored != null && restored.IsVisible && Read<TextBlock>(restored, "cadence").Text == "已完成 1 / 7 轮" &&
            FindButton(restored, "继续").IsVisible && !Read<TextBlock>(restored, "reviewInterval").IsVisible,
            "Returning through the orb reads the currently effective round and time limits");
        CheckButtonRow(restored, "收起", "继续", "本轮后停", "立即停止");
        Click(FindButton(restored, "继续"));
        await Wait(() => task.Worker.State.Count > 1, 1800, "second native round on the recovered takeover");
        Click(FindButton(restored, "立即停止"));
        await Wait(() => !task.Worker.State.HasSession && FindButton(restored, "关闭").IsVisible,
            1100, "the original run stopping from the restored card");
        await DrainDraftReceiver(target.Window, log, 227);
        var outcome = task.Worker.LatestDiagnostics();
        var native = ReadLog(log).Skip(before).Where(row => row.StartsWith("513 ") || row.StartsWith("514 ")).ToArray();
        Require(outcome.StartedAt == started && outcome.End == RunEnd.Manual && native.Length >= 4 && native.Length % 2 == 0 &&
            native.Select((row, index) => row.StartsWith(index % 2 == 0 ? "513 " : "514 ")).All(ok => ok),
            "The restored card still controls the original native run and every press is released");
        Invoke(bench, "ShowTrayMenu");
        Require(!returnFromTray.IsVisible, "The finished takeover cannot be reopened as a running card");
        tray.IsOpen = false;
        restored.Close();
        bench.RemoveTask(task);
        Require(bench.ChangeRepeatClickSuggestions(true) == null, "The test leaves suggestion recognition enabled");
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static async Task CheckQuickTakeoverCompletion(Workbench bench, TargetBinding target, string log,
        Action<IntPtr> setForeground)
    {
        setForeground(target.Window);
        var point = new ScreenPoint(68, 74);
        Require(Win.ClientToScreen(target.Window, ref point), "The fast-completion fixture has a native click point");
        var offer = PrepareRepeatOffer(new RepeatClickPattern(target.Window, point, -1, 60, 12));
        var task = (ClickTask)Invoke(bench, "MakeTask", new SavedJob { Color = 0, Action = offer.Sequence.Source,
            CompiledAction = offer.Sequence, Interval = 60, Count = 1, ForegroundOnly = true }, 0, null, false);
        task.Target = offer.Binding;
        if (Read<bool>(bench, "hidden")) bench.ToggleVisibility();
        var card = (RepeatSuggestionWindow)Invoke(bench, "NewRepeatPrompt", offer, null);
        card.ShowAt();
        Require(card.IsVisible && task.Orb.IsVisible && (bool)Invoke(bench, "EnsureRepeatHandback", card),
            "An accepted one-round takeover can start while its visible task receives a state update");
        var showCounts = bench.ShowClickCounts;
        Require(bench.ChangeShowClickCounts(false) == null, "The task's phase is available on its orb badge");
        var before = ReadLog(log).Length;
        var badge = Read<FrameworkElement>(task.Orb, "badge");
        var name = DependencyPropertyDescriptor.FromProperty(AutomationProperties.NameProperty, badge.GetType());
        var completedDuringStart = false;
        EventHandler holdRefresh = (sender, args) =>
        {
            // Let the native worker finish while the UI is still publishing its initial run state.
            task.Worker.WaitForStop(1000);
            completedDuringStart = task.Worker.LatestDiagnostics().End == RunEnd.CountReached;
        };
        name.AddValueChanged(badge, holdRefresh);
        try { Invoke(bench, "StartTakeover", task, offer, card); }
        finally
        {
            name.RemoveValueChanged(badge, holdRefresh);
            Require(bench.ChangeShowClickCounts(showCounts) == null, "The temporary count preference is restored");
        }
        Require(completedDuringStart && card.IsVisible && Read<TaskPanel>(bench, "panel") == null,
            "A run accepted and completed during its first UI update does not open the failed-start editor");
        await Wait(() => FindButton(card, "关闭").IsVisible && Read<TextBlock>(card, "cadence").Text == "已完成 1 轮",
            950, "normal completion feedback for the fast native takeover");
        await DrainDraftReceiver(target.Window, log, 228);
        var record = Read<RunJournal>(bench, "runJournal").Snapshot().First(row => row.TaskId == task.JournalId);
        Require(ReadLog(log).Skip(before).Count(row => row.StartsWith("513 ") || row.StartsWith("514 ")) == 2,
            "A takeover that completes during startup posts only its one balanced native pair");
        Require(record.Source == RunSource.Suggestion && record.Read().End == RunEnd.CountReached && record.Read().Cycles == 1,
            "The run history retains the completed one-round takeover");
        card.Close();
        bench.RemoveTask(task);
        if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
    }

    private static async Task CheckRepeatAcrossWindows(Workbench bench, TargetBinding target, string log, string folder,
        string receiverBinary, Action<IntPtr> setWindow)
    {
        var capture = Path.Combine(folder, "second-repeat-receiver");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + capture + "\" \"Second repeat receiver\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                await Wait(() => File.Exists(capture + ".id") && new FileInfo(capture + ".id").Length > 0, 2400,
                    "a second native receiver");
                var other = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".id")));
                SendMessage(target.Window, 0x803a, new IntPtr(6), IntPtr.Zero);
                SendMessage(other, 0x803a, new IntPtr(6), IntPtr.Zero);
                var first = new ScreenPoint(68, 74);
                var second = new ScreenPoint(188, 130);
                var otherPoint = new ScreenPoint(96, 80);
                if (!Win.ClientToScreen(target.Window, ref first) || !Win.ClientToScreen(target.Window, ref second) ||
                    !Win.ClientToScreen(other, ref otherPoint))
                    throw new InvalidOperationException("The repeat receiver coordinates are unavailable.");
                var original = new RepeatClickPattern(target.Window, new[] { new RepeatClickStep(first, -1, 720, 350),
                    new RepeatClickStep(second, -2, 500, 65) });
                var alternate = new RepeatClickPattern(other, otherPoint, -2, 475, 85);

                ResetRepeatCooldowns(bench);
                setWindow(target.Window);
                var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
                var detector = Read<RepeatClickDetector>(watcher, "detector");
                var rhythmStart = unchecked(Environment.TickCount - 1240);
                FeedClickRhythm(watcher, new[] { new RepeatClickStep(first, -1, 240, 45) }, rhythmStart, 5);
                FeedObservedPointer(watcher, first, 0x0201, unchecked(rhythmStart + 1200));
                watcher.ObserveForegroundChange(other, unchecked((uint)(rhythmStart - 60)));
                Require(detector.TracingPress, "A stale foreground event cannot discard a newer click series");
                SendMessage(other, 0x803a, new IntPtr(24), IntPtr.Zero);
                await Wait(() => !detector.TracingPress, 900, "the native departure between a repeated press and release");
                FeedObservedPointer(watcher, first, 0x0202, unchecked(rhythmStart + 1245));
                Require(!Read<bool>(watcher, "suggestionQueued") && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "A received foreground departure breaks repeat recognition even when the current foreground query already points back");
                await CheckStoppedRepeatObservation(bench, original, log, setWindow);
                CheckDelayedWindowMovement(bench, original, setWindow);
                await CheckMovedCaptureSeries(bench, original, setWindow);
                await CheckCompletedRepeatHandoff(bench, original, alternate, log, capture + ".log", folder, receiverBinary, setWindow);
                await CheckRepeatDuringFocusTransition(bench, original, alternate, log, setWindow);
                await CheckMirroredCapture(bench, target.Window, other, capture, folder, setWindow);

                var area = Glass.Screen(first).WorkingArea;
                var cornerClicks = new RepeatClickPattern(target.Window, new[]
                {
                    new RepeatClickStep(new ScreenPoint(area.Left + 20, area.Top + 20), -1, 320, 40),
                    new RepeatClickStep(new ScreenPoint(area.Right - 20, area.Top + 20), -1, 320, 40),
                    new RepeatClickStep(new ScreenPoint(area.Left + 20, area.Bottom - 20), -1, 320, 40),
                    new RepeatClickStep(new ScreenPoint(area.Right - 20, area.Bottom - 20), -1, 320, 40)
                });
                SuggestRepeat(bench, cornerClicks);
                var edgePrompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                var edgeBounds = default(Win.Rectangle);
                Require(edgePrompt != null && edgePrompt.IsVisible && Win.GetWindowRect(edgePrompt.Hwnd, out edgeBounds),
                    "A real suggestion with all four corners occupied can use an edge midpoint");
                var reserveHeight = (int)Math.Ceiling(Read<double>(edgePrompt, "reviewHeight") * edgePrompt.Scale);
                var edgePadding = (int)Math.Ceiling(16 * edgePrompt.Scale);
                Require((Math.Abs(edgeBounds.Top - (area.Top + (area.Height - reserveHeight) / 2)) <= 2 ||
                         Math.Abs(edgeBounds.Left - (area.Left + (area.Width - edgeBounds.Width) / 2)) <= 2) &&
                    RepeatClickOffer.NearestPointDistance(cornerClicks, edgeBounds) >= (long)edgePadding * edgePadding,
                    "The native edge position is centered and leaves a margin around every learned corner");
                RenderDialog(folder, "repeat-edge-suggestion-150.png", edgePrompt, 1.5);
                Click(FindButton(edgePrompt, "查看脚本"));
                var edgeReview = FindNamed<TextBox>(edgePrompt, "建议脚本");
                Win.Rectangle reviewBounds;
                Require(edgeReview.IsVisible && Win.GetWindowRect(edgePrompt.Hwnd, out reviewBounds) &&
                    reviewBounds.Left == edgeBounds.Left && reviewBounds.Top == edgeBounds.Top &&
                    RepeatClickOffer.NearestPointDistance(cornerClicks, reviewBounds) >= (long)edgePadding * edgePadding,
                    "Opening a script from the edge uses the reserved space without covering learned points");
                Click(FindButton(edgePrompt, "返回"));
                Require(FindButton(edgePrompt, "查看脚本").IsVisible && !edgeReview.IsVisible &&
                    Win.GetWindowRect(edgePrompt.Hwnd, out reviewBounds) && reviewBounds.Left == edgeBounds.Left && reviewBounds.Top == edgeBounds.Top,
                    "Returning from the edge review restores the compact card in the same place");
                edgePrompt.Close();
                ResetRepeatCooldowns(bench);
                var outside = new RepeatClickPattern(target.Window, new ScreenPoint(area.Right + 80, area.Bottom + 80), -1, 320, 40);
                SuggestRepeat(bench, outside);
                Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "A learned position outside the native target leaves the workbench free of overlays");
                SuggestRepeat(bench, original);
                var old = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Require(old != null && old.IsVisible, "A suggestion that could not be shown does not start a cooldown");
                Click(FindButton(old, "查看脚本"));
                Click(FindButton(old, "0.75×"));
                Click(FindButton(old, "接手设置"));
                var savedScope = Read<RepeatScopePanel>(old, "scopePanel");
                Click(FindButton(savedScope.Body, "10 轮"));
                Click(FindButton(savedScope.Actions, "应用"));
                var selectedScript = FindNamed<TextBox>(old, "建议脚本").Text;
                Click(FindButton(old, "返回"));
                setWindow(other);
                Invoke(bench, "ObserveForeground");
                Require(!old.IsVisible && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "Leaving the target retires its unreviewed passive suggestion");
                var trayMenu = Read<QuickMenu>(bench, "trayMenu");
                var recentItem = trayMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议"));
                var packetsBeforeRecall = ReadLog(log).Length;
                const int shift = 42;
                SendMessage(target.Window, 0x803a, new IntPtr(25), new IntPtr(shift));
                try
                {
                    Invoke(bench, "ShowTrayMenu");
                    Require(recentItem.IsVisible, "The latest suggestion can be explicitly reopened after switching to another window");
                    recentItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
                    Click(FindButton(history, "查看脚本"));
                    var recovered = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                    Require(recovered != null && FindNamed<TextBox>(recovered, "建议脚本").Text == selectedScript &&
                        recovered.PlaybackSpeed == .75m && recovered.SelectedScope.Rounds == 10 &&
                        !FindButton(recovered, "试跑一轮").IsEnabled && OverlayCapture() == null &&
                        ReadLog(log).Length == packetsBeforeRecall,
                        "Opening a recent script away from its native target restores its choices without stealing keys or output");
                    var moved = Read<RepeatClickPattern>(recovered, "placement");
                    Require(moved.Point.X == first.X + shift && moved.Point.Y == first.Y,
                        "Reopening after native movement reserves space away from the updated physical point");
                    Click(FindButton(recovered, "返回"));
                    Require(!recovered.IsVisible && history.IsVisible && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                        "Back from a recalled script restores the same list when its original target is elsewhere");
                    history.Close();
                }
                finally { SendMessage(target.Window, 0x803a, new IntPtr(25), new IntPtr(-shift)); }
                SuggestRepeat(bench, alternate);
                var alternatePrompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Require(alternatePrompt != null && alternatePrompt.TargetWindow == other && alternatePrompt.IsVisible,
                    "An eligible second window can offer a new script during the first window's cooldown");

                ResetRepeatCooldowns(bench);
                setWindow(target.Window);
                SuggestRepeat(bench, original);
                var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Require(!alternatePrompt.IsVisible && prompt.TargetWindow == target.Window,
                    "An eligible new window replaces a passive card even before the foreground notification arrives");
                Click(FindButton(prompt, "查看脚本"));
                var script = FindNamed<TextBox>(prompt, "建议脚本");
                var source = script.Text;
                setWindow(other);
                Invoke(bench, "ObserveForeground");
                SuggestRepeat(bench, alternate);
                Require(ReferenceEquals(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion"), prompt) &&
                    script.IsVisible && script.Text == source && OverlayCapture() == null && !FindButton(prompt, "试跑一轮").IsEnabled,
                    "An explicitly opened script survives switching windows and releases its keyboard and trial action");
                setWindow(target.Window);
                Invoke(bench, "ObserveForeground");
                Require(FindButton(prompt, "试跑一轮").IsEnabled && OverlayCapture() == null,
                    "Returning to the target re-enables rehearsal without reclaiming the keyboard");
                script.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent
                });
                Require(OverlayCapture() != null,
                    "Clicking into the open script explicitly restores keyboard navigation");

                await DrainDraftReceiver(target.Window, log, 65);
                var before = ReadLog(log).Length;
                Click(FindButton(prompt, "试跑一轮"));
                await Wait(() => ReadLog(log).Length > before, 1300, "a native held button before leaving the target");
                setWindow(other);
                Invoke(bench, "ObserveForeground");
                await Wait(() => prompt.AwaitingChoice, 1300, "foreground departure stopping rehearsal");
                await DrainDraftReceiver(target.Window, log, 66);
                var journal = Read<RunJournal>(bench, "runJournal");
                var outcome = journal.Snapshot().First(row => row.Source == RunSource.SuggestionTrial).Read();
                var expected = new[] { "513 1 " + ((74 << 16) | 68), "514 0 " + ((74 << 16) | 68) };
                Require(outcome.End == RunEnd.PreviewForegroundChanged && ReadLog(log).Skip(before)
                    .Select(row => row.TrimEnd()).SequenceEqual(expected) && script.Text == source && script.IsVisible &&
                    !FindButton(prompt, "试跑一轮").IsEnabled,
                    "Changing foreground cancels rehearsal, balances the native button and preserves the same script");
                setWindow(target.Window);
                Invoke(bench, "ObserveForeground");
                await Task.Delay(120);
                Require(prompt.AwaitingChoice && ReadLog(log).Length == before + 2 &&
                    FindButton(prompt, "试跑一轮").IsEnabled, "A cancelled rehearsal stays idle when the user returns");
                var now = Read<Stopwatch>(bench, "clock").ElapsedMilliseconds;
                Click(FindButton(prompt, "返回"));
                Click(FindButton(prompt, "忽略"));
                Require(Read<RepeatSuggestionCooldowns>(bench, "repeatCooldowns").Blocks(target.Window, now + 19995),
                    "An explicit dismissal starts a fresh quiet period for that window");

                ResetRepeatCooldowns(bench);
                SuggestRepeat(bench, original);
                prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Click(FindButton(prompt, "接手"));
                var handback = Read<MousePressWatch>(bench, "repeatHandbackWatch");
                Require(FeedObservedPointer(handback, first, 0x0201, 27100, handback: true),
                    "Taking back the first receiver exercises the window-scoped quiet period");
                await Wait(() => Read<TextBlock>(prompt, "title").Text == "鼠标已交回", 1300, "the first receiver returning the pointer");
                setWindow(other);
                Invoke(bench, "ObserveForeground");
                SuggestRepeat(bench, alternate);
                alternatePrompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Require(alternatePrompt != null && alternatePrompt.TargetWindow == other && alternatePrompt.IsVisible,
                    "Handback on the original target leaves a different target eligible for its own offer");
                alternatePrompt.Close();

                await CheckTakeoverTarget(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckUnplacedRecentPreview(bench, target.Window, log, folder, setWindow);
                await CheckRecentRepeatWindows(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckDistinctRecentRhythms(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckActiveHistoryChoices(bench, original, log, folder, setWindow);
                await CheckRecentReviewCapacity(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckRecentHistoryLifecycle(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckRepeatWindowPauses(bench, original, alternate, log, capture + ".log", folder, setWindow);
                await CheckRepeatApplicationPauses(bench, original, alternate, log, capture + ".log", folder, receiverBinary, setWindow);

                ResetRepeatCooldowns(bench);
                Invoke(bench, "StopAll", RunEnd.Group);
                setWindow(target.Window);
                SuggestRepeat(bench, original);
                setWindow(other);
                SuggestRepeat(bench, alternate);
                Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "Stop all temporarily silences suggestions across both native targets");
                ResetRepeatCooldowns(bench);
                SuggestRepeat(bench, alternate);
                prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Click(FindButton(prompt, "查看脚本"));
                PostMessage(other, 0x803a, new IntPtr(18), IntPtr.Zero);
                await Wait(() => Read<TextBlock>(prompt, "status").Text == "原窗口已关闭", 1850,
                    "destruction of the second receiver sealing its suggestion");
                Require(prompt.IsVisible && FindButton(prompt, "复制脚本").IsEnabled &&
                    !FindButton(prompt, "试跑一轮").IsEnabled && OverlayCapture() == null,
                    "A destroyed target leaves its reviewed text copyable and disables output");
                RenderDialog(folder, "repeat-target-closed.png", prompt, 1.5);
                Click(FindButton(prompt, "返回"));
                Require(!prompt.IsVisible && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "Back unwinds a reviewed suggestion whose native target has closed");
                await CheckRetiredRecentRepeat(bench, other, capture + ".log", folder);

                var reopenedPath = capture + ".reopened";
                await Wait(() => File.Exists(reopenedPath) && new FileInfo(reopenedPath).Length > 0, 1400,
                    "a fresh receiver identity for the detached draft fixture");
                var reopened = new IntPtr(Int64.Parse(File.ReadAllText(reopenedPath)));
                setWindow(reopened);
                var reopenedPoint = new ScreenPoint(96, 80);
                Require(Win.ClientToScreen(reopened, ref reopenedPoint), "The new receiver exposes a fresh native client position");
                ResetRepeatCooldowns(bench);
                SuggestRepeat(bench, new RepeatClickPattern(reopened, reopenedPoint, -2, 475, 85));
                prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Click(FindButton(prompt, "查看脚本"));
                Click(FindButton(prompt, "1.25×"));
                var draftScript = FindNamed<TextBox>(prompt, "建议脚本").Text;
                var draftTiming = RepeatTiming.Store(prompt.SelectedOffer.Pattern.Interval);
                var draftInputs = ReadLog(capture + ".log").Length;
                var tasks = Read<List<ClickTask>>(bench, "tasks");
                var draftCount = tasks.Count;
                PostMessage(reopened, 0x803a, new IntPtr(5), IntPtr.Zero);
                await Wait(() => Read<TextBlock>(prompt, "status").Text == "原窗口已关闭", 1850, "safely detaching the draft from its original target");
                RenderDialog(folder, "repeat-detached-draft-150.png", prompt, 1.5);
                Click(FindNamed<Button>(prompt, "保存为未绑定草稿"));
                var draft = tasks.Last();
                Require(tasks.Count == draftCount + 1 && draft.Target == null && draft.Action == draftScript &&
                    draft.Interval == draftTiming && !draft.Worker.State.HasSession && ReadLog(capture + ".log").Length == draftInputs &&
                    Read<TaskPanel>(bench, "panel").Task == draft,
                    "A reviewed script whose target vanished can be saved as an unbound idle draft with its selected pace");
                Invoke(bench, "CloseEditor", false);
                bench.RemoveTask(draft);
            }
            finally
            {
                setWindow(target.Window);
                SendMessage(target.Window, 0x803a, new IntPtr(7), IntPtr.Zero);
                if (!receiver.HasExited) receiver.Kill();
            }
        }
    }

    private static async Task CheckTakeoverTarget(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        Invoke(bench, "ObserveForeground");
        SuggestRepeat(bench, new RepeatClickPattern(first.Foreground, first.Point, -1, 900, 50));
        var card = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(card, "接手"));
        var task = Read<List<ClickTask>>(bench, "tasks").Last();
        await Wait(() => task.Worker.State.Count >= 1, 1200, "native output on the first target before switching");
        Click(FindButton(card, "暂停"));
        await Wait(() => task.Worker.State.Phase == RunPhase.Paused, 900, "pausing the task before rebinding it");
        await DrainDraftReceiver(first.Foreground, firstLog, 229);
        var beforeFirst = ReadLog(firstLog).Length;
        var beforeSecond = ReadLog(secondLog).Length;
        var rebound = TargetBinding.Create(second.Foreground, second.Point, recover: false);
        try
        {
            Invoke(bench, "SetTarget", task, rebound);
            Require(Read<TextBlock>(card, "targetLabel").Text == Win.Title(second.Foreground) &&
                task.RunningTarget == rebound && ReadLog(secondLog).Length == beforeSecond,
                "The visible card follows the new native target while its task remains paused");
            SendMessage(second.Foreground, 0x803a, new IntPtr(20), IntPtr.Zero);
            var changedTitle = Win.Title(second.Foreground);
            await Wait(() => changedTitle.EndsWith("(work in progress)") && Read<TextBlock>(card, "targetLabel").Text == changedTitle,
                850, "the new target title arriving through the native notification");
            Require(card.IsTakeover && FindButton(card, "继续").IsVisible,
                "A native title change updates the takeover card without changing its paused controls");

            Click(FindButton(card, "收起"));
            SendMessage(second.Foreground, 0x803a, new IntPtr(19), IntPtr.Zero);
            Invoke(bench, "ShowTrayMenu");
            var tray = Read<QuickMenu>(bench, "trayMenu");
            tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "返回接手卡片"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            card = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
            Require(card != null && Read<TextBlock>(card, "targetLabel").Text == Win.Title(second.Foreground) &&
                FindButton(card, "继续").IsVisible && ReadLog(firstLog).Length == beforeFirst,
                "The recovered card uses the current target's name even if the name changed while folded");
            RenderDialog(folder, "repeat-takeover-target-150.png", card, 1.5);
            setWindow(second.Foreground);
            Invoke(bench, "ObserveForeground");
            Click(FindButton(card, "继续"));
            await Wait(() => ReadLog(secondLog).Skip(beforeSecond).Any(row => row.StartsWith("513 ")), 1800,
                "native output at the destination displayed in the recovered card");
            Click(FindButton(card, "立即停止"));
            await Wait(() => !task.Worker.State.HasSession && FindButton(card, "关闭").IsVisible, 1100,
                "stopping the same task at the new destination");
            await DrainDraftReceiver(second.Foreground, secondLog, 230);
            Require(ReadLog(firstLog).Length == beforeFirst &&
                ReadLog(secondLog).Skip(beforeSecond).Count(row => row.StartsWith("513 ")) ==
                ReadLog(secondLog).Skip(beforeSecond).Count(row => row.StartsWith("514 ")),
                "Rebinding keeps the former receiver quiet and balances presses and releases at the displayed receiver");
        }
        finally
        {
            SendMessage(second.Foreground, 0x803a, new IntPtr(19), IntPtr.Zero);
            if (card != null && card.IsVisible) card.Close();
            bench.RemoveTask(task);
        }
    }

    private static async Task CheckUnplacedRecentPreview(Workbench bench, IntPtr window, string log, string folder,
        Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(window);
        Invoke(bench, "ObserveForeground");
        Win.Rectangle bounds;
        if (!Win.GetWindowRect(window, out bounds)) throw new InvalidOperationException("The fullscreen test receiver is missing.");
        var area = Glass.Screen(new ScreenPoint(bounds.Left + 24, bounds.Top + 24)).WorkingArea;
        var middleX = area.Left + area.Width / 2;
        var middleY = area.Top + area.Height / 2;
        var points = new[]
        {
            new ScreenPoint(area.Left + 21, area.Top + 21), new ScreenPoint(middleX, area.Top + 21),
            new ScreenPoint(area.Right - 21, area.Top + 21), new ScreenPoint(area.Right - 21, middleY),
            new ScreenPoint(area.Right - 21, area.Bottom - 21), new ScreenPoint(middleX, area.Bottom - 21),
            new ScreenPoint(area.Left + 21, area.Bottom - 21), new ScreenPoint(area.Left + 21, middleY)
        };
        var before = ReadLog(log).Length;
        var taskCount = Read<List<ClickTask>>(bench, "tasks").Count;
        var pattern = new RepeatClickPattern(window, points.Select(point => new RepeatClickStep(point, -1, 130, 28)).ToArray());
        SuggestRepeat(bench, pattern);
        Require(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null &&
            Read<List<RecentRepeat>>(bench, "recentRepeats").Any(entry => entry.Offer.Pattern.Count == points.Length),
            "A click pattern occupying every automatic placement keeps its script without showing a passive overlay");
        Require(Read<bool>(bench, "repeatNoticeVisible") && Read<List<RecentRepeat>>(bench, "recentRepeats").Single().TrayNotice &&
            !Read<RepeatSuggestionCooldowns>(bench, "repeatCooldowns").Blocks(window),
            "When every placement is unsafe the tray signals the retained script without imposing a window cooldown");

        Invoke(bench, "ShowTrayMenu");
        Read<QuickMenu>(bench, "trayMenu").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        Require(history.IsVisible && !Read<bool>(bench, "repeatNoticeVisible"),
            "Viewing the unplaced suggestion clears its tray indication");
        history.Move(new ScreenPoint(area.Left + 16, area.Top + 16));
        Click(FindButton(history, "查看脚本"));
        var review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var start = FindButton(review, "接手执行");
        var trial = FindButton(review, "试跑一轮");
        Require(review.IsVisible && !history.IsVisible && !start.IsEnabled && !trial.IsEnabled &&
            FindButton(review, "复制脚本").IsEnabled && FindNamed<TextBox>(review, "建议脚本").Text.Split('\n').Length == points.Length &&
            Read<TextBlock>(review, "status").Text == "移开卡片可试跑",
            "The history opens a readable script with clear drag feedback even when every automatic position is occupied");
        Click(start);
        Require(Read<List<ClickTask>>(bench, "tasks").Count == taskCount && ReadLog(log).Length == before,
            "A stale action on a card covering the native click points cannot start output");
        RenderDialog(folder, "repeat-preview-crowded-150.png", review, 1.5);

        var center = new ScreenPoint(middleX - (int)Math.Round(review.Width * review.Scale / 2),
            middleY - (int)Math.Round(review.Height * review.Scale / 2));
        await DragRepeatCard(review, center);
        Require(start.IsEnabled && trial.IsEnabled && ReadLog(log).Length == before,
            "Dragging the preview away from all native click points enables execution without starting it");
        Click(trial);
        await Wait(() => review.AwaitingChoice, 2350, "one complete rehearsal of the recovered script");
        await DrainDraftReceiver(window, log, 237);
        var clicks = ReadLog(log).Skip(before).Where(row => row.StartsWith("513 ") || row.StartsWith("514 ")).ToArray();
        Require(clicks.Length == points.Length * 2 &&
            clicks.Select((row, index) => row.StartsWith(index % 2 == 0 ? "513 " : "514 ")).All(paired => paired),
            "The recovered script rehearses exactly one complete native round after the card has been moved");
        Click(FindButton(review, "返回"));
        Require(history.IsVisible && !review.IsVisible, "Back from the manually placed script restores the recent list");
        history.Close();
        Invoke(bench, "ClearRecentRepeats");
    }

    private static async Task DragRepeatCard(RepeatSuggestionWindow card, ScreenPoint destination)
    {
        var start = card.Position;
        var cursor = Win.Cursor();
        var heading = (FrameworkElement)Read<TextBlock>(card, "title").Parent;
        heading.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = heading });
        var attached = (List<MousePressWatch>)typeof(MousePressWatch)
            .GetField("Attached", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        var watch = attached.LastOrDefault(item => Read<bool>(item, "watchRelease"));
        Require(PointerDrag.InProgress && watch != null && watch.Available,
            "Pressing the card header starts a drag with native release tracking");
        var packet = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(packet, cursor.X + destination.X - start.X);
            Marshal.WriteInt32(packet, 4, cursor.Y + destination.Y - start.Y);
            Invoke(watch, "ObserveMouse", 0x0202, packet);
        }
        finally { Marshal.FreeHGlobal(packet); }
        await Wait(() => !PointerDrag.InProgress, 700, "moving the card to its exact release point");
    }

    private static async Task CheckRecentRepeatWindows(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        Invoke(bench, "ObserveForeground");
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        SuggestRepeat(bench, first);
        var protectedReview = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(protectedReview, "查看脚本"));
        Click(FindButton(protectedReview, "0.75×"));
        Click(FindButton(protectedReview, "接手设置"));
        var scope = Read<RepeatScopePanel>(protectedReview, "scopePanel");
        Click(FindButton(scope.Body, "10 轮"));
        Click(FindButton(scope.Actions, "应用"));
        var originalText = FindNamed<TextBox>(protectedReview, "建议脚本").Text;

        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        setWindow(second.Foreground);
        Invoke(bench, "ObserveForeground");
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        FeedClickRhythm(watch, new[] { second[0] }, unchecked(Environment.TickCount - 4000), 6);
        await Wait(() => entries.Any(entry => entry.Offer.Handle.Window == second.Foreground), 1050,
            "a new native click series being saved behind the active review");
        Require(ReferenceEquals(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion"), protectedReview) &&
            protectedReview.IsVisible && FindNamed<TextBox>(protectedReview, "建议脚本").Text == originalText &&
            OverlayCapture() == null && ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
            "A recognized series in another window enters recent suggestions without replacing the active review or sending input");
        protectedReview.Close();

        Invoke(bench, "ShowTrayMenu");
        var tray = Read<QuickMenu>(bench, "trayMenu");
        tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var originalRow = rows.Items.OfType<ListBoxItem>().Single(row => ((RecentRepeat)row.Tag).Offer.Handle.Window == first.Foreground);
        var anotherRow = rows.Items.OfType<ListBoxItem>().Single(row => ((RecentRepeat)row.Tag).Offer.Handle.Window == second.Foreground);
        Require(rows.Items.Count == 2 && rows.SelectedItem == anotherRow && history.IsVisible,
            "Recent suggestions presents both native windows with the latest selected");
        var origin = history.Position;
        rows.SelectedItem = originalRow;
        history.FocusSelection();
        CheckButtonRow(history, "关闭", "移除", "查看脚本");
        RenderDialog(folder, "repeat-history-150.png", history, 1.5);
        await Wait(() => rows.IsKeyboardFocusWithin, 750, "keyboard focus in the selected recent suggestion");

        SendKey(rows, Key.Enter, Keyboard.PreviewKeyDownEvent);
        Require(Read<Key>(history, "rowCommand") == Key.Enter && history.IsVisible &&
            Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "The recent list arms Enter on its focused row and waits for release before opening the script");
        SendKey(rows, Key.Enter, Keyboard.PreviewKeyUpEvent);
        var reopened = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(!history.IsVisible && reopened != null && reopened.TargetWindow == first.Foreground &&
            reopened.PlaybackSpeed == .75m && reopened.SelectedScope.Rounds == 10 &&
            FindNamed<TextBox>(reopened, "建议脚本").Text == originalText && !FindButton(reopened, "试跑一轮").IsEnabled,
            "Selecting an older window keeps that script's exact pace and round limit");
        Click(FindButton(reopened, "返回"));
        Require(history.IsVisible && rows.SelectedItem == originalRow && history.Position.X == origin.X &&
            history.Position.Y == origin.Y && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Back restores the same list position and selected row");
        rows.SelectedItem = anotherRow;
        Click(FindButton(history, "查看脚本"));
        reopened = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(reopened.TargetWindow == second.Foreground && reopened.PlaybackSpeed == 1 &&
            !reopened.SelectedScope.Limited && FindButton(reopened, "试跑一轮").IsEnabled,
            "The other window keeps its own default pace and scope and can be explicitly tried");
        Click(FindButton(reopened, "返回"));
        SendKey(history, Key.Escape, Keyboard.PreviewKeyUpEvent);
        Require(!history.IsVisible && Read<RepeatHistoryWindow>(bench, "repeatHistory") == null &&
            ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
            "Escape closes only the history after returning from its child and no native output was sent");
        Invoke(bench, "ClearRecentRepeats");
    }

    private static async Task CheckDistinctRecentRhythms(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        SuggestRepeat(bench, first);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var original = entries.Single();
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "0.75×"));
        Click(FindNamed<Button>(prompt, "接手设置"));
        var limits = Read<RepeatScopePanel>(prompt, "scopePanel");
        Click(FindButton(limits.Body, "10 轮"));
        Click(FindButton(limits.Actions, "应用"));
        var activeText = FindNamed<TextBox>(prompt, "建议脚本").Text;

        var different = new[]
        {
            new RepeatClickStep(first[1].Point, first[0].Button, first[0].Gap, first[0].Hold),
            new RepeatClickStep(first[0].Point, first[1].Button, first[1].Gap, first[1].Hold)
        };
        ResetRepeatCooldowns(bench);
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        FeedClickRhythm(watcher, different, unchecked(Environment.TickCount - 7700), 3);
        await Wait(() => entries.Count == 2, 1200, "two distinct click scripts in the same native window");
        var otherRhythm = entries[0];
        Require(ReferenceEquals(entries[1], original) && otherRhythm.Offer.Handle.Life == original.Offer.Handle.Life &&
            otherRhythm.Offer.Pattern.Interval == original.Offer.Pattern.Interval && otherRhythm.Preview != original.Preview &&
            ReferenceEquals(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion"), prompt) &&
            FindNamed<TextBox>(prompt, "建议脚本").Text == activeText,
            "A different rhythm in the same native window is remembered without replacing the open script");

        ResetRepeatCooldowns(bench);
        var jitter = new RepeatClickPattern(first.Foreground, Enumerable.Range(0, first.Count).Select(index =>
        {
            var step = first[index];
            return new RepeatClickStep(step.Point, step.Button, step.Gap + 5, step.Hold + 2);
        }).ToArray());
        SuggestRepeat(bench, jitter);
        Require(entries.Count == 2 && ReferenceEquals(entries[0], original) &&
            original.Offer.Pattern.Interval == first.Interval + 10 &&
            FindNamed<TextBox>(prompt, "建议脚本").Text == activeText,
            "Minor timing changes update the matching saved observation while the open review stays intact");
        prompt.Close();
        Require(original.Speed == .75m && original.Scope.Rounds == 10 && otherRhythm.Speed == 1 && !otherRhythm.Scope.Limited,
            "Same-window scripts retain independent speed and limits after the new observation");

        ResetRepeatCooldowns(bench);
        setWindow(second.Foreground);
        Invoke(bench, "ObserveForeground");
        SuggestRepeat(bench, second);
        Read<RepeatSuggestionWindow>(bench, "repeatSuggestion").Close();
        Invoke(bench, "ReviewRecentRepeat");
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var firstRow = rows.Items.OfType<ListBoxItem>().Single(row => row.Tag == original);
        var differentRow = rows.Items.OfType<ListBoxItem>().Single(row => row.Tag == otherRhythm);
        var secondRow = rows.Items.OfType<ListBoxItem>().Single(row => ((RecentRepeat)row.Tag).Offer.Handle.Window == second.Foreground);
        Require(rows.Items.Count == 3 && AutomationProperties.GetName(firstRow) != AutomationProperties.GetName(differentRow),
            "Equal-period scripts in one window are distinguishable by their first click positions in the list");

        var secondCaption = (TextBlock)((Grid)secondRow.Content).Children[0];
        var savedCaption = secondCaption.Text;
        var oldTitle = Win.Title(first.Foreground);
        rows.SelectedItem = differentRow;
        try
        {
            secondCaption.Text = "unrelated row marker";
            SendTextMessage(first.Foreground, 0x000c, IntPtr.Zero, "已改名的点击目标");
            Invoke(bench, "UpdateRecentWindow", first.Foreground, true);
            Require(AutomationProperties.GetName(firstRow).StartsWith("已改名的点击目标", StringComparison.Ordinal) &&
                AutomationProperties.GetName(differentRow).StartsWith("已改名的点击目标", StringComparison.Ordinal) &&
                secondCaption.Text == "unrelated row marker" && rows.SelectedItem == differentRow,
                "A target rename refreshes only that window's history rows and preserves the selection");
            Require(ReferenceEquals(Read<string>(original.Offer.Binding, "shownName"),
                Read<string>(otherRhythm.Offer.Binding, "shownName")),
                "The history rows for a renamed native window reuse one freshly read title value");
        }
        finally
        {
            SendTextMessage(first.Foreground, 0x000c, IntPtr.Zero, oldTitle);
            Invoke(bench, "UpdateRecentWindow", first.Foreground, true);
            secondCaption.Text = savedCaption;
        }

        rows.SelectedItem = firstRow;
        history.FocusSelection();
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyDownEvent);
        Require(entries.Contains(original), "Holding Delete does not remove the current history record before release");
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyUpEvent);
        Require(!entries.Contains(original) && entries.Contains(otherRhythm) && rows.SelectedItem == differentRow &&
            FindButton(history, "撤销").IsVisible,
            "Removing one script leaves the other same-window history and offers immediate undo");
        RenderDialog(folder, "repeat-history-undo-150.png", history, 1.5);
        Click(FindButton(history, "撤销"));
        Require(((ListBoxItem)rows.SelectedItem).Tag == original && entries[0] == original &&
            original.Speed == .75m && original.Scope.Rounds == 10 && !FindButton(history, "撤销").IsVisible,
            "Undo restores the selected script with its own speed and scope and brings its row into view");
        RenderDialog(folder, "repeat-history-same-window-150.png", history, 1.5);

        setWindow(first.Foreground);
        Click(FindButton(history, "移除"));
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, first);
        var detectedAgain = entries[0];
        Click(FindButton(history, "撤销"));
        Require(entries.Count == 3 && detectedAgain != original && ((ListBoxItem)rows.SelectedItem).Tag == detectedAgain &&
            detectedAgain.Offer.Pattern.Interval == first.Interval && detectedAgain.Speed == .75m && detectedAgain.Scope.Rounds == 10,
            "Undo after a new capture preserves the latest timing and restores the user's script settings");
        for (var index = 0; index < 3; index++)
        {
            ResetRepeatCooldowns(bench);
            SuggestRepeat(bench, new RepeatClickPattern(first.Foreground, first.Point, -1, 740 + index * 260, 55));
        }
        Require(entries.Count == 4 && entries.Count(entry => entry.Offer.Handle.Window == first.Foreground) == 3 &&
            !entries.Contains(detectedAgain) && !entries.Contains(otherRhythm) && entries.Contains((RecentRepeat)secondRow.Tag) &&
            ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
            "The per-window history cap evicts only its older rhythms and sends no native input");
        history.Close();
        Invoke(bench, "ClearRecentRepeats");
    }

    private static async Task CheckActiveHistoryChoices(Workbench bench, RepeatClickPattern first, string log, string folder,
        Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        var before = ReadLog(log).Length;
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var a = first[0];
        var b = first[1];
        var c = new RepeatClickStep(new ScreenPoint(a.Point.X + 82, a.Point.Y + 74), -1, 540, 130);
        var initial = new RepeatClickPattern(first.Foreground, new[] { a, b, c });
        var rotated = new RepeatClickPattern(first.Foreground, new[] { b, c, a });
        var reversed = new RepeatClickPattern(first.Foreground, new[] { a, c, b });
        SuggestRepeat(bench, initial);
        var opened = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var former = entries.Single();
        Click(FindButton(opened, "查看脚本"));
        Click(FindButton(opened, "0.75×"));
        SetReviewedRoundPreset(opened, "10 轮");
        var activeScript = FindNamed<TextBox>(opened, "建议脚本").Text;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, rotated);
        Require(entries.Count == 1 && entries[0] == former && former.Offer.Pattern[0].Point.X == b.Point.X &&
            !ReferenceEquals(former.Offer, opened.OriginalOffer) && FindNamed<TextBox>(opened, "建议脚本").Text == activeScript,
            "The same cyclic clicks starting at another phase refresh one record and keep the open script stable");
        opened.Close();

        Invoke(bench, "ReviewRecentRepeat");
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var scroll = Glass.FindScrollViewer(rows);
        var row = rows.SelectedItem;
        Require(scroll.ViewportHeight >= history.RowPitch && scroll.ViewportHeight <= history.RowPitch + 6,
            "A single suggestion uses exactly one readable row without reserving an unused row");
        CheckButtonRow(history, "关闭", "移除", "查看脚本");
        RenderDialog(folder, "repeat-history-compact-150.png", history, 1.5);
        Click(FindButton(history, "查看脚本"));
        var review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(review.OriginalOffer.Pattern.Point.X == b.Point.X && review.PlaybackSpeed == .75m && review.SelectedScope.Rounds == 10,
            "Reopening the rotated cycle uses the latest starting click and the original selected pace and limit");

        var clock = Read<Stopwatch>(bench, "clock");
        former.Expires = clock.ElapsedMilliseconds - 1;
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, reversed);
        Require(entries.Count == 2 && entries.Contains(former) && entries[0].Offer.Pattern[1].Point.X == c.Point.X &&
            ReferenceEquals(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion"), review),
            "A reversed three-step cycle remains separate and a script in active review survives its deadline");
        Click(FindButton(review, "返回"));
        await Wait(() => history.IsVisible && rows.SelectedItem == row && scroll.ViewportHeight >= 2 * history.RowPitch &&
            scroll.ViewportHeight <= 2 * history.RowPitch + 6, 1000, "the two intact rows after returning from the reviewed script");
        Require(former.Expires > clock.ElapsedMilliseconds && rows.SelectedItem == row && rows.Items.Count == 2,
            "Back keeps the reviewed selection and gives an expired-in-review script enough time for a later return");

        Click(FindButton(history, "移除"));
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, rotated);
        var newEntry = entries[0];
        if (newEntry == former || entries.Contains(former)) throw new InvalidOperationException("The removed script was not relearned.");
        rows.SelectedItem = rows.Items.OfType<ListBoxItem>().Single(item => item.Tag == newEntry);
        Click(FindButton(history, "查看脚本"));
        review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(review, "1×"));
        SetReviewedRoundPreset(review, "30 轮");
        Click(FindButton(review, "返回"));
        Click(FindButton(history, "撤销"));
        Require(entries.Count == 2 && !entries.Contains(former) && newEntry.Speed == 1m && newEntry.Scope.Rounds == 30 &&
            ((ListBoxItem)rows.SelectedItem).Tag == newEntry && ReadLog(log).Length == before,
            "Undo joins a relearned suggestion without overwriting its newer pace and limit or sending input");

        Click(FindButton(history, "移除"));
        await Wait(() => rows.Items.Count == 1 && scroll.ViewportHeight >= history.RowPitch && scroll.ViewportHeight <= history.RowPitch + 6,
            950, "a compact list with an active Undo row");
        Require(FindButton(history, "撤销").IsVisible && FindButton(history, "查看脚本").IsEnabled,
            "Removing back to one suggestion keeps its whole row and the active Undo controls within the compact list");
        history.Close();
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
    }

    private static void SetReviewedRoundPreset(RepeatSuggestionWindow review, string preset)
    {
        Click(FindButton(review, "接手设置"));
        var scope = Read<RepeatScopePanel>(review, "scopePanel");
        Click(FindButton(scope.Body, preset));
        Click(FindButton(scope.Actions, "应用"));
    }

    private static async Task CheckRecentReviewCapacity(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        setWindow(first.Foreground);
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, first);
        var passive = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        if (passive != null) passive.Close();
        var original = entries.Single();
        Invoke(bench, "ReviewRecentRepeat");
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var row = (ListBoxItem)rows.Items[0];
        rows.SelectedItem = row;
        var originalPreview = original.Preview;
        Func<int, RepeatClickPattern> shiftedBy = offset => new RepeatClickPattern(first.Foreground,
            Enumerable.Range(0, first.Count).Select(index =>
            {
                var step = first[index];
                return new RepeatClickStep(new ScreenPoint(step.Point.X + offset, step.Point.Y), step.Button, step.Gap, step.Hold);
            }).ToArray());
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, shiftedBy(2));
        Require(entries.Count == 1 && entries[0] == original && rows.Items[0] == row && rows.SelectedItem == row &&
            original.Preview != originalPreview && Read<TextBlock>(row, "sample").Text == original.Preview &&
            AutomationProperties.GetName(row).Contains(original.Preview),
            "Near-identical physical points on the same native receivers update the existing visible and accessible history row");
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, shiftedBy(5));
        Require(entries.Count == 2 && entries[1] == original && entries[0].Offer.Pattern.Point.X == first.Point.X + 5,
            "Several small changes cannot move a saved click far enough to merge a separate position");
        var drift = entries[0];

        SendMessage(first.Foreground, 0x803a, new IntPtr(13), IntPtr.Zero);
        try
        {
            var edit = Win.ChildWindowFromPointEx(first.Foreground, new ScreenPoint(78, 51), 0);
            var inside = new ScreenPoint(1, 5);
            if (edit == IntPtr.Zero || edit == first.Foreground || !Win.ClientToScreen(edit, ref inside))
                throw new InvalidOperationException("The native child boundary did not map to screen points.");
            var outside = new ScreenPoint(inside.X - 2, inside.Y);
            var ground = PrepareRepeatOffer(new RepeatClickPattern(first.Foreground, outside, -1, 510, 45));
            var field = PrepareRepeatOffer(new RepeatClickPattern(first.Foreground, inside, -1, 510, 45));
            Require(ground != null && field != null && ground.MatchRecentPhase(field, ground, 0) == -1 &&
                Read<Win.WindowLife[]>(ground, "receivers")[0] == ground.Handle.Life &&
                Read<Win.WindowLife[]>(field, "receivers")[0] != field.Handle.Life,
                "Two nearby physical clicks on different native child surfaces remain separate scripts");
        }
        finally { SendMessage(first.Foreground, 0x803a, new IntPtr(14), IntPtr.Zero); }

        rows.SelectedItem = row;
        Click(FindButton(history, "查看脚本"));
        var review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(review, "0.75×"));
        foreach (var interval in new[] { 760, 1140 })
        {
            ResetRepeatCooldowns(bench);
            SuggestRepeat(bench, new RepeatClickPattern(first.Foreground, first.Point, -1, interval, 45));
        }
        Require(entries.Count == 3 && entries.Contains(original) && !entries.Contains(drift) &&
            Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == review && review.IsVisible,
            "New rhythms at the per-window limit evict the oldest unreviewed script and keep the open review");

        var additions = Path.ChangeExtension(secondLog, ".games");
        SendMessage(second.Foreground, 0x803a, new IntPtr(33), IntPtr.Zero);
        try
        {
            setWindow(second.Foreground);
            ResetRepeatCooldowns(bench);
            SuggestRepeat(bench, second);
            foreach (var handle in File.ReadAllLines(additions))
            {
                var window = new IntPtr(Int64.Parse(handle));
                var local = new ScreenPoint(70, 70);
                if (!Win.ClientToScreen(window, ref local)) throw new InvalidOperationException("The added native window could not be located.");
                setWindow(window);
                ResetRepeatCooldowns(bench);
                SuggestRepeat(bench, new RepeatClickPattern(window, local, -1, 620, 47));
            }
            Require(entries.Select(entry => entry.Offer.Handle.Life).Distinct().Count() == 6 && entries.Contains(original) &&
                entries.All(entry => entry.Offer.Handle.Window != second.Foreground) && review.IsVisible,
                "The seventh window retires the least recent unreviewed window and keeps the original review's history");
            setWindow(first.Foreground);
            Click(FindButton(review, "返回"));
            Require(history.IsVisible && rows.SelectedItem == row && original.Speed == .75m &&
                ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
                "Back after both history limits returns to the same selected row with its settings and without output");
            var scroll = Glass.FindScrollViewer(rows);
            try
            {
                await Wait(() => scroll.ViewportHeight >= 2 * history.RowPitch - 1 && scroll.ScrollableHeight > 0 &&
                    Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 3, 950, "the filled viewport at the bottom of click history");
            }
            catch (InvalidOperationException error)
            {
                RenderDialog(folder, "repeat-history-viewport-recheck.png", history, 1.5);
                throw new InvalidOperationException(error.Message + " (row " + history.RowPitch + ", viewport " + scroll.ViewportHeight +
                    ", offset " + scroll.VerticalOffset + ", extent " + scroll.ExtentHeight + ", height " + history.Height + ")", error);
            }
            var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var bottom = row.TranslatePoint(new Point(0, row.ActualHeight), viewport).Y;
            Require(rows.SelectedItem == row && rows.Items[rows.Items.Count - 1] == row &&
                bottom >= viewport.ActualHeight - 8 && bottom <= viewport.ActualHeight + 2,
                "Returning to the last script keeps its full row and the surrounding records visible at the bottom");
            CheckButtonRow(history, "关闭", "移除", "查看脚本");
            RenderDialog(folder, "repeat-history-retained-150.png", history, 1.5);
        }
        finally
        {
            SendMessage(second.Foreground, 0x803a, new IntPtr(10), IntPtr.Zero);
            Invoke(bench, "ClearRecentRepeats");
        }
    }

    private static async Task CheckRecentHistoryLifecycle(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        var clock = Read<Stopwatch>(bench, "clock");
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var beforeFirst = ReadLog(firstLog).Length;
        var beforeSecond = ReadLog(secondLog).Length;
        foreach (var target in new[] { first, second })
        {
            setWindow(target.Foreground);
            for (var index = 0; index < 3; index++)
            {
                ResetRepeatCooldowns(bench);
                SuggestRepeat(bench,
                    new RepeatClickPattern(target.Foreground, target.Point, target[0].Button, 480 + index * 220, 45));
            }
        }
        var passive = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        if (passive != null) passive.Close();
        Invoke(bench, "ReviewRecentRepeat");
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var timer = Read<DispatcherTimer>(bench, "repeatNoticeTimer");
        Require(history.IsVisible && rows.Items.Count == 6 && timer != null && timer.IsEnabled &&
            !bench.TrayOnlyRepeatSuggestions, "An open history observes one expiry deadline even in card presentation");

        history.Height = 235;
        history.UpdateLayout();
        var scroll = Glass.FindScrollViewer(rows);
        scroll.ScrollToVerticalOffset(2 * history.RowPitch);
        await Wait(() => HistoryTopIndex(scroll, history) >= 2, 800, "a scrolled click history");
        var top = (ListBoxItem)rows.Items[HistoryTopIndex(scroll, history)];
        rows.SelectedItem = top;
        history.FocusSelection();
        var position = history.Position;
        var evicted = entries[0];
        var adds = 0;
        var removes = 0;
        NotifyCollectionChangedEventHandler changes = (sender, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Add) adds++;
            if (args.Action == NotifyCollectionChangedAction.Remove) removes++;
        };
        var observable = (INotifyCollectionChanged)rows.Items;
        observable.CollectionChanged += changes;
        evicted.Expires = clock.ElapsedMilliseconds + 210;
        Invoke(bench, "UpdateRepeatNotice");
        Require(Read<long>(bench, "repeatNoticeDeadline") == evicted.Expires,
            "The only recent history timer moves to the earliest visible deadline");
        await Wait(() => rows.Items.Count == 5 && ReferenceEquals(rows.Items[HistoryTopIndex(scroll, history)], top),
            1350, "the first row expiring above the current scroll position");
        observable.CollectionChanged -= changes;
        Require(!entries.Contains(evicted) && rows.SelectedItem == top && timer.IsEnabled,
            "The expired history entry disappears on its own and keeps the visible row and selection in place");
        Require(adds == 0 && removes == 1,
            "Expiring the first history row removes exactly one container and keeps all surviving rows");

        Click(FindButton(history, "查看脚本"));
        var review = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(!history.IsVisible && review.IsVisible && !timer.IsEnabled,
            "Hiding history for review releases the expiry deadline when the tray badge is inactive");
        setWindow(evicted.Offer.Handle.Window);
        ResetRepeatCooldowns(bench);
        var preceding = evicted.Offer.Pattern[0];
        SuggestRepeat(bench,
            new RepeatClickPattern(evicted.Offer.Handle.Window, preceding.Point, preceding.Button, 1620, 45));
        Require(entries.Count == 6 && ReferenceEquals(Read<RepeatSuggestionWindow>(bench, "repeatSuggestion"), review),
            "A capture during script review updates history without switching away from the open script");
        Click(FindButton(review, "返回"));
        await Wait(() => history.IsVisible && rows.SelectedItem == top &&
            ReferenceEquals(rows.Items[HistoryTopIndex(scroll, history)], top), 1200, "the original scrolled row after Back");
        Require(history.Position.X == position.X && history.Position.Y == position.Y && rows.IsKeyboardFocusWithin,
            "Back keeps the same visible history anchor, window position and keyboard focus after a background insertion");
        RenderDialog(folder, "repeat-history-viewport-150.png", history, 1.5);

        var neighbor = (ListBoxItem)rows.Items[rows.Items.IndexOf(top) - 1];
        SendKey(rows, Key.Enter, Keyboard.PreviewKeyDownEvent);
        rows.SelectedItem = neighbor;
        history.FocusSelection();
        SendKey(rows, Key.Enter, Keyboard.PreviewKeyUpEvent);
        SendKey(rows, Key.Enter, Keyboard.PreviewKeyUpEvent);
        Require(history.IsVisible && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Enter cannot open a different row after the selection changes or from a release without a press");
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyDownEvent);
        rows.SelectedItem = top;
        history.FocusSelection();
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyUpEvent);
        Require(entries.Count == 6 && rows.SelectedItem == top,
            "Delete cannot remove the new selection after a different row was armed");

        var firstRemoval = (RecentRepeat)top.Tag;
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyDownEvent);
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyUpEvent);
        Require(entries.Count == 5 && rows.IsKeyboardFocusWithin,
            "Removing a row by keyboard leaves the next available row focused");
        var secondRemoval = (RecentRepeat)((ListBoxItem)rows.SelectedItem).Tag;
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyDownEvent);
        SendKey(rows, Key.Delete, Keyboard.PreviewKeyUpEvent);
        Require(entries.Count == 4 && !entries.Contains(firstRemoval) && !entries.Contains(secondRemoval) &&
            ApplicationCommands.Undo.CanExecute(null, history), "Consecutive deletions retain both records for undo");
        history.Height = 315;
        history.UpdateLayout();
        RenderDialog(folder, "repeat-history-multiple-undo-150.png", history, 1.5);
        ApplicationCommands.Undo.Execute(null, history);
        Require(entries.Contains(secondRemoval) && !entries.Contains(firstRemoval) &&
            ((ListBoxItem)rows.SelectedItem).Tag == secondRemoval && FindButton(history, "撤销").IsVisible,
            "The Ctrl+Z command restores the most recent deletion and leaves the earlier deletion available");
        Click(FindButton(history, "撤销"));
        Require(entries.Count == 6 && ((ListBoxItem)rows.SelectedItem).Tag == firstRemoval &&
            !ApplicationCommands.Undo.CanExecute(null, history) && !FindButton(history, "撤销").IsVisible,
            "The visible Undo button restores the previous record and clears the finished undo indicator");

        var expires = clock.ElapsedMilliseconds + 210;
        foreach (var entry in entries) entry.Expires = expires;
        Invoke(bench, "UpdateRepeatNotice");
        await Wait(() => rows.Items.Count == 0 && !timer.IsEnabled, 1350, "the last visible suggestion expiring");
        Require(history.IsVisible && !FindButton(history, "查看脚本").IsEnabled && !FindButton(history, "移除").IsEnabled &&
            FindButton(history, "关闭").IsEnabled && ReadLog(firstLog).Length == beforeFirst && ReadLog(secondLog).Length == beforeSecond,
            "The last deadline leaves an accessible empty list with Close and produces no native input");
        RenderDialog(folder, "repeat-history-expired-150.png", history, 1.5);
        SendKey(history, Key.Escape, Keyboard.PreviewKeyUpEvent);
        Invoke(bench, "ClearRecentRepeats");
    }

    private static int HistoryTopIndex(ScrollViewer scroll, RepeatHistoryWindow history)
    {
        return (int)Math.Floor((scroll.VerticalOffset + .01) / history.RowPitch);
    }

    private static async Task CheckRetiredRecentRepeat(Workbench bench, IntPtr formerWindow, string log, string folder)
    {
        var entries = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var retired = entries.Single(entry => entry.Offer.Handle.Window == formerWindow);
        Require(!retired.Offer.Handle.IsCurrent, "The recently closed native window's offer retains the retired identity");
        var count = ReadLog(log).Length;
        Invoke(bench, "ShowTrayMenu");
        Read<QuickMenu>(bench, "trayMenu").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "最近点击建议"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
        var rows = FindNamed<ListBox>(history, "最近建议列表");
        var row = rows.Items.OfType<ListBoxItem>().Single(item => item.Tag == retired);
        Require(AutomationProperties.GetName(row).EndsWith("草稿"), "Recent suggestions explicitly marks the closed window's script as a draft");
        rows.SelectedItem = row;
        Click(FindButton(history, "查看脚本"));
        var draftReview = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(draftReview != null && draftReview.IsVisible && FindButton(draftReview, "复制脚本").IsEnabled &&
            !FindButton(draftReview, "试跑一轮").IsEnabled && !FindButton(draftReview, "接手执行").IsEnabled &&
            ReadLog(log).Length == count,
            "A recovered closed-window script is copyable and its output controls are disabled");
        RenderDialog(folder, "repeat-history-draft-150.png", draftReview, 1.5);
        var savedScript = FindNamed<TextBox>(draftReview, "建议脚本").Text;
        Click(FindNamed<Button>(draftReview, "保存为未绑定草稿"));
        var draft = Read<List<ClickTask>>(bench, "tasks").Last();
        Require(draft.Target == null && draft.Action == savedScript && !draft.Worker.State.HasSession &&
            !history.IsVisible && !entries.Contains(retired) && Read<TaskPanel>(bench, "panel").Task == draft &&
            ReadLog(log).Length == count,
            "Saving the recovered draft opens its idle unbound editor and consumes only the saved suggestion");
        Invoke(bench, "CloseEditor", false);
        bench.RemoveTask(draft);
        await Task.Yield();
    }

    private static async Task CheckRepeatWindowPauses(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, Action<IntPtr> setWindow)
    {
        ResetRepeatCooldowns(bench);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        setWindow(first.Foreground);
        SuggestRepeat(bench, first);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "查看脚本"));
        Click(FindButton(prompt, "1.25×"));
        var reviewed = prompt.SelectedOffer;
        Click(FindButton(prompt, "返回"));
        var staleTakeover = FindButton(prompt, "接手");
        Click(FindButton(prompt, "暂停此窗"));
        Require(bench.ReadPausedRepeatWindows().Single().Target.Window == first.Foreground && prompt.IsVisible &&
            !prompt.AwaitingChoice && Read<MousePressWatch>(bench, "repeatClickWatch") == watch &&
            ReadLog(firstLog).Length == firstBefore && FindButton(prompt, "撤销暂停").IsVisible,
            "Pausing the native window gives immediate feedback without stopping passive observation of other targets or sending a click");
        CheckButtonRow(prompt, "完成", "暂停应用", "撤销暂停");
        RenderDialog(folder, "repeat-window-paused-150.png", prompt, 1.5);
        Click(staleTakeover);
        Require(ReadLog(firstLog).Length == firstBefore && !prompt.AwaitingChoice,
            "A stale takeover action from the replaced card cannot start output after a window pause");
        FeedClickRhythm(watch, new[] { first[0], first[1] }, 62000, 3);
        FeedObservedPointer(watch, first[0].Point, 0x0201, 65700);
        Require(!Read<RepeatClickDetector>(watch, "detector").TracingPress && !Read<bool>(watch, "suggestionQueued"),
            "The passive hook suppresses paused-window clicks before tracing a press or queuing a proposal");
        FeedObservedPointer(watch, first[0].Point, 0x0202, 65740);
        Click(FindButton(prompt, "撤销暂停"));
        Require(bench.ReadPausedRepeatWindows().Length == 0 && prompt.AwaitingChoice && prompt.SelectedOffer == reviewed &&
            ReadLog(firstLog).Length == firstBefore,
            "Undoing a scoped pause restores the same reviewed pace and offers no unsolicited output");
        Click(FindButton(prompt, "忽略"));
        FeedClickRhythm(watch, new[] { first[0], first[1] }, 67000, 3);
        Require(!Read<bool>(watch, "suggestionQueued"), "The passive hook bypasses recognition during the normal quiet period");
        ResetRepeatCooldowns(bench);
        SuggestRepeat(bench, first);
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Click(FindButton(prompt, "暂停此窗"));
        Click(FindButton(prompt, "完成"));
        setWindow(second.Foreground);
        var secondClick = new[] { second[0] };
        FeedClickRhythm(watch, secondClick, 67500, 6);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null,
            1250, "a physical series at the unpaused second receiver");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt.TargetWindow == second.Foreground && prompt.AwaitingChoice && ReadLog(secondLog).Length == secondBefore,
            "A different foreground window still qualifies a passive offer while the first window is paused");
        Click(FindButton(prompt, "暂停此窗"));
        Click(FindButton(prompt, "完成"));
        Require(bench.ChangeRepeatClickSuggestions(false) == null && bench.ReadPausedRepeatWindows().Length == 2 &&
            bench.ChangeRepeatClickSuggestions(true) == null && bench.ReadPausedRepeatWindows().Length == 2,
            "Re-enabling passive suggestions preserves both explicit window pauses");

        Invoke(bench, "ShowTrayMenu");
        var tray = Read<QuickMenu>(bench, "trayMenu");
        tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "建议设置"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
        var windows = FindNamed<ListBox>(controls, "已暂停建议的窗口");
        Require(controls.Owner == null && windows.Items.Count == 2, "The tray opens one panel listing both paused native windows");
        windows.SelectedItem = windows.Items.Cast<ListBoxItem>().Single(item =>
            ((PausedRepeatWindow)item.Tag).Target.Window == first.Foreground);
        Click(FindButton(controls, "30 分钟"));
        Require(((PausedRepeatWindow)((ListBoxItem)windows.SelectedItem).Tag).Target.Window == first.Foreground &&
            bench.RepeatSuggestionsPaused && !watch.Available,
            "A global-pause change keeps the selected independent window visible and detaches the passive hook");
        RenderDialog(folder, "repeat-pause-manager-150.png", controls, 1.5);
        Click(FindButton(controls, "恢复此窗"));
        Require(bench.RepeatSuggestionsPaused && windows.Items.Count == 1 &&
            ((PausedRepeatWindow)((ListBoxItem)windows.SelectedItem).Tag).Target.Window == second.Foreground,
            "Restoring the selected window leaves the other scope and global deadline in effect");
        Click(FindButton(controls, "立即恢复"));
        Require(bench.RepeatClickSuggestions && !bench.RepeatSuggestionsPaused && windows.Items.Count == 1,
            "Resuming the global observer keeps the other window's local pause");
        Click(FindButton(controls, "关闭"));
        setWindow(first.Foreground);
        watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        FeedClickRhythm(watch, new[] { first[0], first[1] }, 72400, 3);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null,
            1250, "a new physical series at the individually restored receiver");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt.TargetWindow == first.Foreground,
            "An individually restored window can qualify a fresh suggestion immediately");
        Click(FindButton(prompt, "暂停此窗"));
        Click(FindButton(prompt, "完成"));

        bench.ShowRepeatSuggestionControls(null);
        controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
        windows = FindNamed<ListBox>(controls, "已暂停建议的窗口");
        Click(FindButton(controls, "5 分钟"));
        Click(FindButton(controls, "恢复所有窗口"));
        Require(windows.Items.Count == 0 && !FindButton(controls, "恢复所有窗口").IsEnabled &&
            bench.RepeatSuggestionsPaused && !bench.RepeatClickSuggestions,
            "The list can restore all native windows together without overriding the global pause");
        Click(FindButton(controls, "立即恢复"));
        Click(FindButton(controls, "关闭"));
        Require(ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
            "Using the pause management controls never sends output to either native receiver");
    }

    private static async Task CheckRepeatApplicationPauses(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, string receiverBinary, Action<IntPtr> setWindow)
    {
        ResetRepeatCooldowns(bench);
        Invoke(bench, "ClearRecentRepeats");
        var watcher = Read<MousePressWatch>(bench, "repeatClickWatch");
        var originalFilter = Read<Func<IntPtr, bool>>(watcher, "skipRepeatWindow");
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        var settings = Path.Combine(folder, "设置.json");
        setWindow(first.Foreground);
        SuggestRepeat(bench, first);
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        var firstTarget = prompt.OriginalOffer.Handle;
        CheckNativeSameAppFixture(firstTarget, new TargetBinding.Handle(second.Foreground));
        Click(FindButton(prompt, "暂停此窗"));
        Click(FindButton(prompt, "暂停应用"));
        Require(Read<TextBlock>(prompt, "title").Text == "已暂停此应用建议" && bench.ReadPausedRepeatWindows().Length == 0 &&
            LayoutFile.ReadSettings(settings).PausedRepeatApplications.Single() == firstTarget.Image &&
            ReferenceEquals(watcher, Read<MousePressWatch>(bench, "repeatClickWatch")) &&
            Read<Func<IntPtr, bool>>(watcher, "skipRepeatWindow") != originalFilter,
            "Promoting a window pause remembers the application image without replacing the native observer");
        CheckButtonRow(prompt, "完成", "撤销暂停");
        Click(FindButton(prompt, "撤销暂停"));
        Require(prompt.AwaitingChoice && bench.ReadPausedRepeatApplications().Length == 0 &&
            LayoutFile.ReadSettings(settings).PausedRepeatApplications.Length == 0 && ReadLog(firstLog).Length == firstBefore &&
            Read<Func<IntPtr, bool>>(watcher, "skipRepeatWindow") == originalFilter,
            "Undo restores the exact suggestion and removes the saved application scope without input");
        Click(FindButton(prompt, "暂停此窗"));
        Click(FindButton(prompt, "暂停应用"));
        Click(FindButton(prompt, "完成"));

        setWindow(second.Foreground);
        FeedObservedPointer(watcher, second[0].Point, 0x0204, 90700);
        var matches = Read<IList>(bench, "repeatApplicationMatches");
        var cached = Read<TargetBinding.Handle>(matches[0], "Target");
        var detector = Read<RepeatClickDetector>(watcher, "detector");
        var excludedBeforeTracking = cached != null && cached.Window == second.Foreground && !detector.TracingPress;
        FeedObservedPointer(watcher, second[0].Point, 0x0205, 90785);
        FeedClickRhythm(watcher, new[] { second[0] }, 92500, 40);
        Require(excludedBeforeTracking && ReferenceEquals(cached, Read<TargetBinding.Handle>(matches[0], "Target")) &&
            !Read<bool>(watcher, "suggestionQueued") && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "A second process of the paused application is skipped before tracking and reuses one foreground identity");

        var separateReceiver = Path.Combine(folder, "其他点击接收器.exe");
        var capture = Path.Combine(folder, "separate-app-pause");
        File.Copy(receiverBinary, separateReceiver);
        using (var process = Process.Start(new ProcessStartInfo(separateReceiver,
            "receiver \"" + capture + "\" \"Independent repeat app\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                await Wait(() => File.Exists(capture + ".id") && new FileInfo(capture + ".id").Length > 0,
                    2400, "the separately installed application receiver");
                var window = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".id")));
                SendMessage(window, 0x803a, new IntPtr(6), IntPtr.Zero);
                setWindow(window);
                var point = new ScreenPoint(86, 75);
                if (!Win.ClientToScreen(window, ref point)) throw new InvalidOperationException("The independent app has no available point.");
                FeedClickRhythm(watcher, new[] { new RepeatClickStep(point, -1, 260, 50) }, 114000, 6);
                await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200,
                    "a suggestion in the independent application");
                prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
                Require(prompt.TargetWindow == window && prompt.AwaitingChoice && ReadLog(capture + ".log").Length == 0,
                    "A different executable still receives a click suggestion while the first application is paused");
                prompt.Close();
                ResetRepeatCooldowns(bench);
                var allowed = Read<TargetBinding.Handle>(matches[0], "Target");
                var filter = Read<Func<IntPtr, bool>>(watcher, "skipRepeatWindow");
                var stable = allowed.Window == window;
                for (var turn = 0; turn < 20; turn++)
                {
                    var blocked = filter(second.Foreground);
                    stable &= blocked && ReferenceEquals(cached, Read<TargetBinding.Handle>(matches[0], "Target"));
                    var admitted = !filter(window);
                    stable &= admitted && ReferenceEquals(allowed, Read<TargetBinding.Handle>(matches[0], "Target"));
                }
                Require(stable, "Alternating between paused and allowed real windows reuses both original process identity reads");

                bench.ShowRepeatSuggestionControls(null);
                var controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
                var windows = FindNamed<ListBox>(controls, "已暂停建议的窗口");
                var applications = FindNamed<ListBox>(controls, "已暂停建议的应用");
                Click(FindNamed<Button>(controls, "应用"));
                Require(applications.IsVisible && !windows.IsVisible &&
                    Equals(((ListBoxItem)applications.Items[0]).Tag, firstTarget.Image),
                    "The application tab presents the saved executable separately from temporary window pauses");
                applications.SelectedIndex = 0;
                CheckButtonRow(controls, "关闭", "恢复此应用", "恢复所有应用");
                RenderDialog(folder, "repeat-application-pause-150.png", controls, 1.5);
                Click(FindButton(controls, "恢复此应用"));
                Require(applications.Items.Count == 0 && bench.ReadPausedRepeatApplications().Length == 0 &&
                    LayoutFile.ReadSettings(settings).PausedRepeatApplications.Length == 0 && matches.Count == 0,
                    "Restoring the selected application removes its local saved rule immediately");
                Click(FindButton(controls, "关闭"));
            }
            finally
            {
                if (!process.HasExited) { process.Kill(); process.WaitForExit(1400); }
            }
        }
        setWindow(second.Foreground);
        FeedClickRhythm(watcher, new[] { second[0] }, 117000, 6);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1200,
            "a suggestion from the restored application");
        prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt.TargetWindow == second.Foreground && ReadLog(firstLog).Length == firstBefore &&
            ReadLog(secondLog).Length == secondBefore, "Restoring the app resumes suggestions in its other process without sending output");
        prompt.Close();
        Invoke(bench, "ClearRecentRepeats");
    }

    private static void CheckNativeSameAppFixture(TargetBinding.Handle first, TargetBinding.Handle second)
    {
        Require(first.Process != second.Process && first.Image != null &&
            String.Equals(first.Image, second.Image, StringComparison.OrdinalIgnoreCase),
            "The application pause fixtures use two native processes of the same executable");
    }

    private static void CheckCaptureSurface(IntPtr window)
    {
        var left = new ScreenPoint(65, 71);
        var hole = new ScreenPoint(121, 78);
        var right = new ScreenPoint(165, 87);
        if (!Win.ClientToScreen(window, ref left) || !Win.ClientToScreen(window, ref hole) || !Win.ClientToScreen(window, ref right))
            throw new InvalidOperationException("The shaped receiver points could not be mapped.");
        var first = new RepeatClickStep(left, -1, 263, 48);
        var last = new RepeatClickStep(right, -2, 389, 64);
        var pair = new RepeatClickPattern(window, new[] { first, last });
        SendMessage(window, 0x803a, new IntPtr(34), IntPtr.Zero);
        try
        {
            var supported = PrepareRepeatOffer(pair);
            var rejected = PrepareRepeatOffer(new RepeatClickPattern(window, new[] { first, new RepeatClickStep(hole, -2, 389, 64) }));
            Require(supported != null && rejected == null,
                "One sampled native window region accepts both visible lobes and rejects a later point in its cutout");
        }
        finally { SendMessage(window, 0x803a, new IntPtr(35), IntPtr.Zero); }

        CheckCaptureChangesBetweenPoints(pair, window, 27, "Moving the native window during point resolution discards the mixed client snapshot");
        CheckCaptureChangesBetweenPoints(pair, window, 28, "Resizing the client during point resolution discards the mixed client snapshot");
        Require(PrepareRepeatOffer(pair) != null, "Capture accepts both original points again after the native geometry is restored");

        SendMessage(window, 0x803a, new IntPtr(13), IntPtr.Zero);
        try
        {
            var a = new ScreenPoint(75, 50);
            var b = new ScreenPoint(130, 53);
            var child = Win.ChildWindowFromPointEx(window, a, 0);
            if (!Win.ClientToScreen(window, ref a) || !Win.ClientToScreen(window, ref b) || child == IntPtr.Zero || child == window)
                throw new InvalidOperationException("The shared native edit receiver did not expose its capture points.");
            var captured = RepeatClickOffer.CapturePattern(new RepeatClickPattern(window, new[]
            {
                new RepeatClickStep(a, -1, 345, 55), new RepeatClickStep(b, -2, 480, 60)
            }), window);
            Require(captured != null && captured.Steps[0].Receiver.Destination.Child == child &&
                captured.Steps[1].Receiver.Destination.Child == child &&
                captured.Steps[0].Receiver.Life == captured.Steps[1].Receiver.Life &&
                captured.Steps[0].Receiver.Destination.Point.X != captured.Steps[1].Receiver.Destination.Point.X,
                "Two points in one native child share its validated identity and keep separate control coordinates");
        }
        finally { SendMessage(window, 0x803a, new IntPtr(14), IntPtr.Zero); }
    }

    private static void CheckCaptureChangesBetweenPoints(RepeatClickPattern pattern, IntPtr window, int command, string label)
    {
        var provider = typeof(Win).GetField("pointWindow", BindingFlags.NonPublic | BindingFlags.Static);
        var original = provider.GetValue(null);
        Win.Rectangle before;
        if (!Win.GetWindowRect(window, out before)) throw new InvalidOperationException("The native geometry fixture was unavailable.");
        var queries = 0;
        const int delta = 11;
        provider.SetValue(null, (Func<ScreenPoint, IntPtr>)(point =>
        {
            if (++queries == 2) SendMessage(window, 0x803a, new IntPtr(command), new IntPtr(delta));
            return window;
        }));
        try
        {
            var captured = RepeatClickOffer.CapturePattern(pattern, window);
            Win.Rectangle after;
            Require(queries == 2 && Win.GetWindowRect(window, out after) && !before.SameBounds(after) && captured == null, label);
        }
        finally
        {
            provider.SetValue(null, original);
            if (queries >= 2) SendMessage(window, 0x803a, new IntPtr(command), new IntPtr(unchecked((ushort)-delta)));
        }
    }

    private static async Task CheckStoppedRepeatObservation(Workbench bench, RepeatClickPattern first, string log,
        Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var detector = Read<RepeatClickDetector>(watch, "detector");
        var step = new RepeatClickStep(first.Point, -1, 300, 55);
        var steps = new[] { step };
        var start = unchecked(Environment.TickCount - 2050);
        var before = ReadLog(log).Length;
        FeedClickRhythm(watch, steps, start, 6);
        FeedObservedPointer(watch, step.Point, 0x0201, unchecked(start + step.Gap * 6));
        Require(detector.TracingPress && Read<bool>(watch, "suggestionQueued") &&
            Read<RepeatClickOffer.CapturedPattern>(Read<object>(watch, "pendingSuggestion"), "Capture") != null,
            "The emergency stop fixture has both a completed script and a newly traced press");

        Invoke(bench, "StopAll", RunEnd.Emergency);
        Require(!detector.TracingPress && Read<RepeatClickOffer.CapturedPattern>(Read<object>(watch, "pendingSuggestion"), "Capture") == null,
            "Emergency stop clears a queued snapshot and a traced press before returning to the dispatcher");
        await Wait(() => !Read<bool>(watch, "suggestionQueued"), 900, "the stopped suggestions callback");
        var clock = Read<Stopwatch>(bench, "clock");
        Require(Read<long>(bench, "repeatSuggestionsPausedUntil") > clock.ElapsedMilliseconds,
            "The emergency stop quiet period is active before a fresh click");
        start = unchecked(Environment.TickCount - 2000);
        FeedClickRhythm(watch, steps, start, 6);
        Require(!Read<bool>(watch, "suggestionQueued") && Read<List<RecentRepeat>>(bench, "recentRepeats").Count == 0 &&
            ReadLog(log).Length == before, "Click activity during emergency quiet time yields neither a suggestion nor output");

        typeof(Workbench).GetField("repeatSuggestionsPausedUntil", Members).SetValue(bench, clock.ElapsedMilliseconds - 1);
        FeedClickRhythm(watch, steps, start, 5);
        Require(Read<long>(bench, "repeatSuggestionsPausedUntil") == 0 && !Read<bool>(watch, "suggestionQueued"),
            "The first eligible click clears the elapsed emergency deadline and starts a fresh rhythm");
        FeedClickRhythm(watch, steps, unchecked(start + step.Gap * 5), 1);
        await Wait(() => Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") != null, 1250, "the new cadence after quiet time");
        var prompt = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
        Require(prompt.TargetWindow == first.Foreground && prompt.AwaitingChoice && ReadLog(log).Length == before,
            "A fresh complete cadence after the emergency quiet period still requires user approval");
        prompt.Close();
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
    }

    private static void CheckDelayedWindowMovement(Workbench bench, RepeatClickPattern first, Action<IntPtr> setWindow)
    {
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var time = unchecked(Environment.TickCount - 2100);
        const int shift = 2;
        Win.Rectangle before;
        if (!Win.GetWindowRect(first.Foreground, out before)) throw new InvalidOperationException("The move fixture is missing.");
        FeedClickRhythm(watch, new[] { new RepeatClickStep(first.Point, -1, 300, 45) }, time, 5);
        SendMessage(first.Foreground, 0x803a, new IntPtr(25), new IntPtr(shift));
        try
        {
            Win.Rectangle after;
            Require(Win.GetWindowRect(first.Foreground, out after) && after.Left == before.Left + shift &&
                Read<IntPtr>(watch, "seriesWindow") == first.Foreground,
                "The real window has moved before its asynchronous move event reaches the click observer");
            var shifted = new ScreenPoint(first.Point.X + shift, first.Point.Y);
            FeedClickRhythm(watch, new[] { new RepeatClickStep(shifted, -1, 300, 45) }, unchecked(time + 1500), 1);
            Require(Read<IntPtr>(watch, "seriesWindow") == IntPtr.Zero && !Read<bool>(watch, "suggestionQueued"),
                "The final click cannot capture a mixed cadence while the real move notification is queued");
        }
        finally
        {
            SendMessage(first.Foreground, 0x803a, new IntPtr(25), new IntPtr(-shift));
            watch.ResetRepeatObservation();
        }
    }

    private static async Task CheckMovedCaptureSeries(Workbench bench, RepeatClickPattern first, Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var records = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var original = new RepeatClickStep(first.Point, -1, 260, 45);
        FeedClickRhythm(watch, new[] { original }, unchecked(Environment.TickCount - 2600), 5);
        Require(!Read<bool>(watch, "suggestionQueued") && Read<IntPtr>(watch, "seriesWindow") == first.Foreground,
            "Five clicks belong to the stationary native window before a location change");
        SendMessage(first.Foreground, 0x803a, new IntPtr(25), new IntPtr(2));
        var moved = true;
        try
        {
            await Wait(() => Read<IntPtr>(watch, "seriesWindow") == IntPtr.Zero, 1100, "the real native location change ending the old click series");
            var shifted = new RepeatClickStep(new ScreenPoint(first.Point.X + 2, first.Point.Y), -1, 260, 45);
            var time = unchecked(Environment.TickCount - 1890);
            FeedClickRhythm(watch, new[] { shifted }, time, 1);
            Require(!Read<bool>(watch, "suggestionQueued") && records.Count == 0,
                "A native window move breaks an unfinished cadence even when the shift is within click drift tolerance");
            FeedClickRhythm(watch, new[] { shifted }, unchecked(time + shifted.Gap), 5);
            if (!Read<bool>(watch, "suggestionQueued")) throw new InvalidOperationException("The new stationary cadence did not qualify.");
            SendMessage(first.Foreground, 0x803a, new IntPtr(25), new IntPtr(-2));
            moved = false;
            await Wait(() => records.Count == 1, 1200, "the completed capture surviving a second native location change");
            var current = records.Single().Offer;
            var points = new ScreenPoint[1];
            Require(current.Pattern.Point.X == shifted.Point.X && current.TryReadScreenPoints(points, new IntPtr[1]) &&
                points[0].X == first.Point.X && points[0].Y == first.Point.Y,
                "A finished cadence remains publishable after a native move and maps back to its original client point");
        }
        finally
        {
            if (moved) SendMessage(first.Foreground, 0x803a, new IntPtr(25), new IntPtr(-2));
            var popup = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
            if (popup != null) popup.Close();
            Invoke(bench, "ClearRecentRepeats");
            ResetRepeatCooldowns(bench);
        }
    }

    private static async Task CheckMirroredCapture(Workbench bench, IntPtr original, IntPtr fixture, string capture, string folder,
        Action<IntPtr> setWindow)
    {
        SendMessage(fixture, 0x803a, new IntPtr(36), IntPtr.Zero);
        try
        {
            var window = new IntPtr(Int64.Parse(File.ReadAllLines(capture + ".games").Single()));
            setWindow(window);
            Win.Rectangle client;
            if ((Win.Style(window) & Win.RightToLeftLayout) == 0 || !Win.GetClientRect(window, out client) || client.Width < 200)
                throw new InvalidOperationException("The mirrored receiver did not expose a right-to-left client area.");
            var first = new ScreenPoint(client.Width - 50, 75);
            var second = new ScreenPoint(55, 82);
            var a = first;
            var b = second;
            if (!Win.TryMapPoint(window, IntPtr.Zero, ref a) || !Win.TryMapPoint(window, IntPtr.Zero, ref b) || a.X >= b.X)
                throw new InvalidOperationException("The native fixture did not reverse its horizontal coordinates.");
            var pattern = new RepeatClickPattern(window, new[] { new RepeatClickStep(a, -1, 315, 48),
                new RepeatClickStep(b, -2, 478, 61) });
            CheckRejectedCapturePreflight(pattern, original);
            var offer = PrepareRepeatOffer(pattern);
            var roundtrip = new ScreenPoint[2];
            Require(offer != null && offer.Sequence.Steps[0].Anchor.Value.X == first.X && offer.Sequence.Steps[0].Anchor.Value.Y == first.Y &&
                offer.Sequence.Steps[1].Anchor.Value.X == second.X && offer.Sequence.Steps[1].Anchor.Value.Y == second.Y &&
                offer.TryReadScreenPoints(roundtrip, new IntPtr[2]) && roundtrip[0].X == a.X && roundtrip[0].Y == a.Y &&
                roundtrip[1].X == b.X && roundtrip[1].Y == b.Y,
                "Two independent capture points retain their order and round-trip positions in a mirrored native window");
            ResetRepeatCooldowns(bench);
            SuggestRepeat(bench, pattern);
            var popup = Read<RepeatSuggestionWindow>(bench, "repeatSuggestion");
            Click(FindButton(popup, "查看脚本"));
            CheckButtonRow(popup, "返回", "复制脚本", "导出", "试跑一轮", "添加");
            RenderDialog(folder, "repeat-mirrored-capture-150.png", popup, 1.5);
            Click(FindButton(popup, "返回"));
            Require(popup.AwaitingChoice && FindButton(popup, "查看脚本").IsVisible,
                "Reviewing a mirrored window keeps Back on the same suggestion card");
            popup.Close();

            CheckMirroredWindowRegion(fixture, window);
            await CheckHiddenRepeatCapture(bench, fixture, window, b);
            Require(!Win.IsFullscreen(window), "The mirrored receiver in an ordinary frame is not fullscreen");
            SendMessage(fixture, 0x803a, new IntPtr(39), IntPtr.Zero);
            await Wait(() => Win.IsFullscreen(window), 1900, "mirrored borderless fullscreen");
            Require((IntPtr)typeof(Workbench).GetMethod("ForegroundFullscreen", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[0]) == window, "The workbench recognizes the physical bounds of a mirrored fullscreen target");
            var windowPoint = new ScreenPoint(64, 65);
            if (!Win.TryMapPoint(window, IntPtr.Zero, ref windowPoint))
                throw new InvalidOperationException("The fullscreen press point could not be mapped.");
            var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
            var detector = Read<RepeatClickDetector>(watch, "detector");
            var start = unchecked(Environment.TickCount - 70);
            FeedObservedPointer(watch, windowPoint, 0x0201, start);
            if (!detector.TracingPress) throw new InvalidOperationException("The live fullscreen press was not observed.");
            SendMessage(fixture, 0x803a, new IntPtr(10), IntPtr.Zero);
            await Wait(() => !Win.IsWindowVisible(window) && !detector.TracingPress, 1200, "the retired window releasing its press trace");
            Require(Read<IntPtr>(watch, "seriesWindow") == IntPtr.Zero && !Read<bool>(watch, "suggestionQueued"),
                "A destroyed native target clears its open press without publishing a new suggestion");
        }
        finally
        {
            setWindow(original);
            SendMessage(fixture, 0x803a, new IntPtr(10), IntPtr.Zero);
            Invoke(bench, "ClearRecentRepeats");
            ResetRepeatCooldowns(bench);
        }
    }

    private static void CheckRejectedCapturePreflight(RepeatClickPattern pattern, IntPtr covering)
    {
        var hwnd = pattern.Foreground;
        var catalog = (Dictionary<IntPtr, WeakReference<Win.WindowLife>>)typeof(Win)
            .GetField("observedWindows", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var pointWindow = typeof(Win).GetField("pointWindow", BindingFlags.Static | BindingFlags.NonPublic);
        var previous = pointWindow.GetValue(null);
        var checkedPoints = 0;
        pointWindow.SetValue(null, (Func<ScreenPoint, IntPtr>)(point => { checkedPoints++; return covering; }));
        try
        {
            Require(PrepareRepeatOffer(pattern) == null && checkedPoints == 1 && !catalog.ContainsKey(hwnd),
                "The covered starting point is rejected before recording the native target identity");
            pointWindow.SetValue(null, (Func<ScreenPoint, IntPtr>)(point => { checkedPoints++; return hwnd; }));
            Win.Rectangle bounds;
            if (!Win.GetWindowRect(hwnd, out bounds)) throw new InvalidOperationException("The native preflight window is missing.");
            checkedPoints = 0;
            var outside = new ScreenPoint(bounds.Right + 10, pattern.Point.Y);
            var rejected = new RepeatClickPattern(hwnd, new[] { pattern[0], new RepeatClickStep(outside, -2, 360, 40) });
            Require(PrepareRepeatOffer(rejected) == null && checkedPoints == 1,
                "A later point outside the client bounds is discarded before its native hit test");
        }
        finally { pointWindow.SetValue(null, previous); }
    }

    private static void CheckMirroredWindowRegion(IntPtr fixture, IntPtr window)
    {
        Win.Rectangle bounds;
        if (!Win.GetWindowRect(window, out bounds)) throw new InvalidOperationException("The mirrored window bounds are missing.");
        SendMessage(fixture, 0x803a, new IntPtr(37), IntPtr.Zero);
        try
        {
            var leftEdge = new ScreenPoint(bounds.Right - 85, bounds.Top + 65);
            var rightEdge = new ScreenPoint(bounds.Right - 31, bounds.Top + 65);
            var outside = new ScreenPoint(bounds.Right - 30, bounds.Top + 65);
            Require(Win.Root(NativeMouse.WindowFromPoint(leftEdge)) == window && Win.Root(NativeMouse.WindowFromPoint(rightEdge)) == window &&
                Win.Root(NativeMouse.WindowFromPoint(outside)) != window && Win.DirectTargetAt(leftEdge) == window &&
                Win.DirectTargetAt(rightEdge) == window && Win.DirectTargetAt(outside) == IntPtr.Zero,
                "Both in-bounds mirrored region edges match native hit testing and the adjacent outside pixel is rejected");
            var inside = new RepeatClickStep(leftEdge, -1, 400, 45);
            var valid = new RepeatClickPattern(window, new[] { inside, new RepeatClickStep(rightEdge, -2, 450, 35) });
            var invalid = new RepeatClickPattern(window, new[] { inside, new RepeatClickStep(outside, -2, 450, 35) });
            Require(PrepareRepeatOffer(valid) != null && PrepareRepeatOffer(invalid) == null,
                "A mirrored cutout can form a script only from points inside its reflected native region");
        }
        finally { SendMessage(fixture, 0x803a, new IntPtr(38), IntPtr.Zero); }
    }

    private static async Task CheckHiddenRepeatCapture(Workbench bench, IntPtr fixture, IntPtr window, ScreenPoint point)
    {
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        watch.ResetRepeatObservation();
        var steps = new[] { new RepeatClickStep(point, -1, 280, 55) };
        var start = unchecked(Environment.TickCount - 1810);
        FeedClickRhythm(watch, steps, start, 5);
        Require(Read<IntPtr>(watch, "seriesWindow") == window, "The visible mirrored receiver starts an unfinished cadence");
        SendMessage(fixture, 0x803a, new IntPtr(26), IntPtr.Zero);
        await Wait(() => !Win.IsWindowVisible(window) && Read<IntPtr>(watch, "seriesWindow") == IntPtr.Zero, 1100,
            "the real window hide clearing its unfinished cadence");
        SendMessage(fixture, 0x803a, new IntPtr(26), new IntPtr(1));
        await Wait(() => Win.IsWindowVisible(window), 700, "the same native target reappearing");
        start = unchecked(Environment.TickCount - 1870);
        FeedClickRhythm(watch, steps, start, 5);
        Require(!Read<bool>(watch, "suggestionQueued"), "Clicks before a real window hide do not qualify after it reappears");
        FeedClickRhythm(watch, steps, unchecked(start + (steps[0].Gap * 5)), 1);
        if (!Read<bool>(watch, "suggestionQueued")) throw new InvalidOperationException("The restored mirrored target failed to qualify.");
        SendMessage(fixture, 0x803a, new IntPtr(26), IntPtr.Zero);
        var records = Read<List<RecentRepeat>>(bench, "recentRepeats");
        await Wait(() => records.Count == 1, 1200, "the completed cadence archived during a native window hide");
        Require(records[0].TrayNotice && records[0].Offer.Handle.Window == window &&
            Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "A native window hidden after recognition preserves the complete script without activating a card");
        SendMessage(fixture, 0x803a, new IntPtr(26), new IntPtr(1));
        await Wait(() => Win.IsWindowVisible(window), 700, "the restored fixture before fullscreen projection");
        watch.ResetRepeatObservation();
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);
    }

    private static async Task CheckRepeatDuringFocusTransition(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string log, Action<IntPtr> setWindow)
    {
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var modifierField = typeof(MousePressWatch).GetField("modifiersHeld", Members);
        var original = modifierField.GetValue(watch);
        var held = false;
        modifierField.SetValue(watch, (Func<bool>)(() => held));
        var records = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var clicks = new[] { new RepeatClickStep(first.Point, -1, 300, 45) };
        var before = ReadLog(log).Length;
        try
        {
            foreach (var destination in new[] { second.Foreground, IntPtr.Zero })
            {
                Invoke(bench, "ClearRecentRepeats");
                ResetRepeatCooldowns(bench);
                watch.ResetRepeatObservation();
                held = false;
                setWindow(first.Foreground);
                FeedClickRhythm(watch, clicks, unchecked(Environment.TickCount - 1810), 6);
                if (!Read<bool>(watch, "suggestionQueued")) throw new InvalidOperationException("The initial cadence failed to capture.");
                held = destination != IntPtr.Zero;
                setWindow(destination);
                FeedObservedPointer(watch, second.Point, 0x0201, Environment.TickCount);
                await Wait(() => records.Count == 1, 1200, "the original click script saved during the foreground transition");
                Require(records[0].Offer.Handle.Window == first.Foreground && records[0].TrayNotice &&
                    Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null && ReadLog(log).Length == before,
                    held ? "A modified click in another foreground window keeps the previously completed script in history" :
                        "A click during an empty foreground transition keeps the previously completed script in history");
            }
        }
        finally
        {
            modifierField.SetValue(watch, original);
            Invoke(bench, "ClearRecentRepeats");
            ResetRepeatCooldowns(bench);
            setWindow(first.Foreground);
        }
    }

    private static async Task CheckCompletedRepeatHandoff(Workbench bench, RepeatClickPattern first, RepeatClickPattern second,
        string firstLog, string secondLog, string folder, string receiverBinary, Action<IntPtr> setWindow)
    {
        Invoke(bench, "ClearRecentRepeats");
        var watch = Read<MousePressWatch>(bench, "repeatClickWatch");
        var records = Read<List<RecentRepeat>>(bench, "recentRepeats");
        var tray = Read<System.Windows.Forms.NotifyIcon>(bench, "tray");
        var ordinaryIcon = tray.Icon;
        var firstBefore = ReadLog(firstLog).Length;
        var secondBefore = ReadLog(secondLog).Length;
        var originalClientPoint = first.Point;
        if (!Win.ScreenToClient(first.Foreground, ref originalClientPoint))
            throw new InvalidOperationException("The original physical point could not be mapped.");
        var steps = new[] { new RepeatClickStep(first.Point, -1, 260, 45) };
        ResetRepeatCooldowns(bench);
        setWindow(first.Foreground);
        await Wait(() => !NativeInput.ModifiersHeld(), 1200, "neutral modifiers before the focus handoff fixtures");
        FeedClickRhythm(watch, steps, unchecked(Environment.TickCount - 3400), 6);
        var queued = Read<object>(watch, "pendingSuggestion");
        var snapshot = Read<RepeatClickOffer.CapturedPattern>(queued, "Capture");
        Require(Read<bool>(watch, "suggestionQueued") && snapshot != null && snapshot.Observed.Window == first.Foreground &&
            snapshot.Observed.Image == null && snapshot.Steps[0].Anchor.X == originalClientPoint.X &&
            !snapshot.Steps[0].Receiver.Life.Destroyed,
            "A qualified physical burst captures its client position and receiver while deferring the process lookup");

        setWindow(second.Foreground);
        SendMessage(first.Foreground, 0x803a, new IntPtr(27), new IntPtr(23));
        try
        {
            try { await Wait(() => records.Count == 1, 1200, "the deferred capture after a switch with no delivered foreground event"); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException(error.Message + " (records " + records.Count + ", dispatch queued " +
                    Read<bool>(watch, "suggestionQueued") + ", observation enabled " + Invoke(bench, "CanObserveRepeatClicks") + ")", error);
            }
            var saved = records.Single();
            var movedPoints = new ScreenPoint[1];
            Require(saved.Offer.Handle.Life == snapshot.Observed.Life && saved.Offer.Handle.Image != null &&
                saved.Offer.Sequence.Steps[0].Anchor.Value.X == originalClientPoint.X &&
                saved.Offer.Sequence.Steps[0].Anchor.Value.Y == originalClientPoint.Y &&
                saved.Offer.TryReadScreenPoints(movedPoints, new IntPtr[1], requireForeground: false) &&
                movedPoints[0].X == first.Point.X + 23 && movedPoints[0].Y == first.Point.Y &&
                Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null &&
                ReadLog(firstLog).Length == firstBefore && ReadLog(secondLog).Length == secondBefore,
                "A completed click burst survives a focus switch and window move with its original client coordinates and no popup or output");
            Require(saved.TrayNotice && Read<bool>(bench, "repeatNoticeVisible") && tray.Icon != ordinaryIcon,
                "A focus-suppressed script announces itself on the tray in card mode without activating a popup");
            Invoke(bench, "ReviewRecentRepeat");
            var history = Read<RepeatHistoryWindow>(bench, "repeatHistory");
            Require(history != null && history.IsVisible && records.Contains(saved) && !saved.TrayNotice && tray.Icon == ordinaryIcon,
                "Opening recent suggestions clears its quiet tray indicator while preserving the visible script");
            CheckButtonRow(history, "关闭", "移除", "查看脚本");
            RenderDialog(folder, "repeat-handoff-history-150.png", history, 1.5);
        }
        finally
        {
            SendMessage(first.Foreground, 0x803a, new IntPtr(27), new IntPtr(unchecked((ushort)-23)));
            Invoke(bench, "ClearRecentRepeats");
        }

        ResetRepeatCooldowns(bench);
        var time = unchecked(Environment.TickCount - 4650);
        setWindow(first.Foreground);
        FeedClickRhythm(watch, steps, time, 6);
        setWindow(second.Foreground);
        var alternate = new[] { new RepeatClickStep(second.Point, second[0].Button, 270, 48) };
        FeedClickRhythm(watch, alternate, time + 1850, 6);
        setWindow(first.Foreground);
        watch.ObserveForegroundChange(first.Foreground, unchecked((uint)Environment.TickCount));
        await Wait(() => records.Count == 2, 1250, "both finished windows publishing behind the same dispatcher callback");
        Require(records[0].Offer.Handle.Window == second.Foreground && records[1].Offer.Handle.Window == first.Foreground &&
            records.All(record => record.TrayNotice) && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
            "Two qualifying windows queued before dispatch each keep a separate script in capture order");
        Invoke(bench, "ClearRecentRepeats");
        ResetRepeatCooldowns(bench);

        var wasSlow = bench.SlowRepeatCadence;
        time = unchecked(Environment.TickCount - 6200);
        FeedClickRhythm(watch, steps, time, 6);
        setWindow(second.Foreground);
        FeedClickRhythm(watch, alternate, time + 1850, 6);
        var departed = Read<IList>(watch, "departedSuggestions");
        if (departed == null || departed.Count != 1) throw new InvalidOperationException("The cadence fixture did not queue both sources.");
        if (bench.ChangeRepeatCadence(!wasSlow) != null) throw new InvalidOperationException("The cadence change failed.");
        try
        {
            await Wait(() => !Read<bool>(watch, "suggestionQueued"), 1100, "dispatch after replacing the recognition cadence");
            Require(records.Count == 0 && tray.Icon == ordinaryIcon,
                "Changing cadence invalidates both the pending foreground script and the departed script without a tray indication");
        }
        finally
        {
            if (bench.ChangeRepeatCadence(wasSlow) != null) throw new InvalidOperationException("Could not restore the cadence fixture.");
            setWindow(first.Foreground);
        }

        SendMessage(first.Foreground, 0x803a, new IntPtr(13), IntPtr.Zero);
        try
        {
            var fieldPoint = new ScreenPoint(76, 51);
            var child = Win.ChildWindowFromPointEx(first.Foreground, fieldPoint, 0);
            if (child == IntPtr.Zero || child == first.Foreground || !Win.ClientToScreen(first.Foreground, ref fieldPoint))
                throw new InvalidOperationException("The handoff child control did not start.");
            var fieldSteps = new[] { new RepeatClickStep(fieldPoint, -1, 330, 50) };
            FeedClickRhythm(watch, fieldSteps, unchecked(Environment.TickCount - 5600), 6);
            queued = Read<object>(watch, "pendingSuggestion");
            snapshot = Read<RepeatClickOffer.CapturedPattern>(queued, "Capture");
            if (snapshot == null || snapshot.Steps[0].Receiver.Destination.Child != child)
                throw new InvalidOperationException("The snapshot did not capture the stationary native child.");
            SendMessage(first.Foreground, 0x803a, new IntPtr(22), IntPtr.Zero);
            await Wait(() => records.Count == 1, 1250, "the capture whose original child moved before publication");
            var changed = records.Single().Offer;
            Require(changed.Handle.IsCurrent && !changed.CanRun && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null &&
                Read<Win.WindowLife[]>(changed, "receivers")[0] == snapshot.Steps[0].Receiver.Life,
                "Moving the captured child before publication keeps the script without arming another point or control");
            SendMessage(first.Foreground, 0x803a, new IntPtr(23), IntPtr.Zero);
            Require(changed.CanRun && ReadLog(firstLog).Length == firstBefore,
                "Restoring the original child location makes the same captured script verifiable before any confirmation");
        }
        finally
        {
            SendMessage(first.Foreground, 0x803a, new IntPtr(14), IntPtr.Zero);
            Invoke(bench, "ClearRecentRepeats");
        }

        var closedCapture = Path.Combine(folder, "queued-closed-repeat");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary,
            "receiver \"" + closedCapture + "\" \"Closed before suggestion\"") { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                var identity = closedCapture + ".id";
                await Wait(() => File.Exists(identity) && new FileInfo(identity).Length > 0, 2400, "the short-lived native suggestion source");
                var window = new IntPtr(Int64.Parse(File.ReadAllText(identity)));
                var point = new ScreenPoint(72, 55);
                if (!Win.ClientToScreen(window, ref point)) throw new InvalidOperationException("The short-lived source has no client point.");
                setWindow(window);
                ResetRepeatCooldowns(bench);
                FeedClickRhythm(watch, new[] { new RepeatClickStep(point, -1, 360, 55) }, unchecked(Environment.TickCount - 4400), 6);
                if (!Read<bool>(watch, "suggestionQueued")) throw new InvalidOperationException("The short-lived source never queued its capture.");
                SendMessage(window, 0x803a, new IntPtr(5), IntPtr.Zero);
                uint process;
                if (Win.Thread(window, out process) != 0) throw new InvalidOperationException("The short-lived native source remained open.");
                setWindow(second.Foreground);
                await Wait(() => records.Count == 1, 1400, "the draft published after the original native window closes");
                var draft = records.Single().Offer;
                Require(draft.Handle.Window == window && !draft.Handle.IsCurrent && draft.Binding.Name == "Closed before suggestion" &&
                    !draft.CanRun && Read<RepeatSuggestionWindow>(bench, "repeatSuggestion") == null,
                    "A window closed before handoff leaves a named, non-running draft tied only to its retired identity");
                await CheckRetiredRecentRepeat(bench, window, closedCapture + ".log", folder);
            }
            finally
            {
                if (!receiver.HasExited) { receiver.Kill(); receiver.WaitForExit(1400); }
                setWindow(first.Foreground);
                Invoke(bench, "ClearRecentRepeats");
                ResetRepeatCooldowns(bench);
            }
        }
    }

    private static void SuggestRepeat(Workbench bench, RepeatClickPattern pattern)
    {
        var captured = (RepeatClickOffer.CapturedPattern)Invoke(bench, "CaptureRepeatClick", pattern);
        if (captured != null) Invoke(bench, "PublishRepeatClick", captured, false);
    }

    private static RepeatClickOffer PrepareRepeatOffer(RepeatClickPattern pattern)
    {
        var captured = RepeatClickOffer.CapturePattern(pattern, Win.Root(pattern.Foreground));
        return captured == null ? null : RepeatClickOffer.Build(captured);
    }

    private static void ResetRepeatCooldowns(Workbench bench)
    {
        bench.GetType().GetField("repeatSuggestionsPausedUntil", Members).SetValue(bench, 0L);
        Read<RepeatSuggestionCooldowns>(bench, "repeatCooldowns").Clear();
    }

    private static void FeedRepeatCycle(MousePressWatch watcher, ScreenPoint first, ScreenPoint second, int time, bool interrupt)
    {
        var packet = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(packet, 8, 0);
            Marshal.WriteInt32(packet, 12, 0);
            for (var cycle = 0; cycle < 3; cycle++)
            {
                FeedPhysicalClick(watcher, packet, first, 0x0201, time, 45);
                FeedPhysicalClick(watcher, packet, second, 0x0207, time + 270, 60);
                time += 720;
            }
            if (interrupt) watcher.ObservePhysical(0x020a, packet);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    private static void FeedClickRhythm(MousePressWatch watcher, RepeatClickStep[] steps, int time, int rounds)
    {
        var packet = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(packet, 8, 0);
            Marshal.WriteInt32(packet, 12, 0);
            for (var round = 0; round < rounds; round++)
                foreach (var step in steps)
                {
                    FeedPhysicalClick(watcher, packet, step.Point, step.Button == -1 ? 0x0201 : 0x0204, time, step.Hold);
                    time += step.Gap;
                }
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    private static void FeedPhysicalClick(MousePressWatch watcher, IntPtr packet, ScreenPoint point, int message,
        int time, int hold)
    {
        Marshal.WriteInt32(packet, point.X);
        Marshal.WriteInt32(packet, 4, point.Y);
        Marshal.WriteInt32(packet, 16, time);
        watcher.ObservePhysical(message, packet);
        Marshal.WriteInt32(packet, 16, time + hold);
        watcher.ObservePhysical(message + 1, packet);
    }

    private static bool FeedObservedPointer(MousePressWatch watcher, ScreenPoint point, int message, int time,
        int flags = 0, bool handback = false)
    {
        var packet = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(packet, point.X);
            Marshal.WriteInt32(packet, 4, point.Y);
            Marshal.WriteInt32(packet, 8, 0);
            Marshal.WriteInt32(packet, 12, flags);
            Marshal.WriteInt32(packet, 16, time);
            if (handback) return watcher.ObserveHandback(message, packet);
            watcher.ObservePhysical(message, packet);
            return false;
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    private static Task CancelNativeFileDialog(GlassWindow dialog, Button button)
    {
        return UseNativeFileDialog(dialog, button, popup =>
        {
            PostMessage(popup, 0x0111, new IntPtr(2), IntPtr.Zero);
            return Task.FromResult(true);
        });
    }

    private static Task SaveNativeFileDialog(GlassWindow dialog, Button button, string destination)
    {
        return UseNativeFileDialog(dialog, button, popup => Task.Run(() =>
        {
            var native = AutomationElement.FromHandle(popup);
            var fields = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
            var deadline = Stopwatch.StartNew();
            var names = new List<string>();
            while (deadline.ElapsedMilliseconds < 1650)
            {
                names.Clear();
                foreach (AutomationElement input in native.FindAll(TreeScope.Descendants, fields))
                {
                    var id = input.Current.AutomationId;
                    names.Add(id);
                    object value;
                    if (!input.TryGetCurrentPattern(ValuePattern.Pattern, out value)) continue;
                    var field = (ValuePattern)value;
                    if (field.Current.IsReadOnly || id != "1001" && !field.Current.Value.StartsWith("弧光点击脚本", StringComparison.Ordinal))
                        continue;
                    var filename = new IntPtr(input.Current.NativeWindowHandle);
                    SendMessage(filename, 0x00b1, IntPtr.Zero, new IntPtr(-1));
                    SendTextMessage(filename, 0x00c2, new IntPtr(1), destination);
                    if (!String.Equals(field.Current.Value, destination, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The native filename field did not accept the destination.");
                    var buttons = native.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    var save = buttons.Cast<AutomationElement>().FirstOrDefault(item =>
                        item.Current.AutomationId == "1" || item.Current.Name.StartsWith("保存", StringComparison.Ordinal) ||
                        item.Current.Name.StartsWith("Save", StringComparison.OrdinalIgnoreCase));
                    if (save == null || !save.TryGetCurrentPattern(InvokePattern.Pattern, out value))
                        throw new InvalidOperationException("The native save dialog did not expose its Save button.");
                    ((InvokePattern)value).Invoke();
                    return;
                }
                Thread.Sleep(35);
            }
            throw new InvalidOperationException("The native save dialog did not expose the filename field. Edit IDs: " + String.Join(", ", names));
        }));
    }

    private static async Task UseNativeFileDialog(GlassWindow dialog, Button button, Func<IntPtr, Task> operate)
    {
        var cancelled = new TaskCompletionSource<bool>();
        var observeCancel = dialog.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                IntPtr popup = IntPtr.Zero;
                await Wait(() =>
                {
                    popup = Win.GetWindow(dialog.Hwnd, 6);
                    return popup != IntPtr.Zero && popup != dialog.Hwnd && Win.Class(popup) == "#32770";
                }, 2250, "native file dialog");
                await operate(popup);
                await Wait(() => !Win.IsWindowVisible(popup), 2600, "the native file dialog to close");
                cancelled.SetResult(true);
            }
            catch (Exception error)
            {
                var popup = Win.GetWindow(dialog.Hwnd, 6);
                if (popup != IntPtr.Zero && popup != dialog.Hwnd) PostMessage(popup, 0x0010, IntPtr.Zero, IntPtr.Zero);
                cancelled.SetException(error);
            }
        }));
        Click(button);
        await observeCancel.Task;
        await cancelled.Task;
    }

    private static async Task DrainDraftReceiver(IntPtr window, string log, int stamp)
    {
        var path = Path.ChangeExtension(log, null) + ".drain-" + stamp;
        if (!PostMessage(window, 0x803a, new IntPtr(16), new IntPtr(stamp)))
            throw new InvalidOperationException("Could not wait for the native receiver to drain.");
        await Wait(() => File.Exists(path), 1800, "the preview receiver drains all posted input");
    }

    private static void CheckStepBatchEdits(GlassWindow action, ListBox list, TextBox field)
    {
        var original = field.Text;
        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items[2]);
        list.SelectedItems.Add(list.Items[3]);
        Click(Read<Button>(action, "up"));
        var moved = ActionSequence.Parse(field.Text).Steps;
        Require(list.SelectedItems.Count == 2 && moved[1].Chord == "J" && moved[2].Chord == "右键" && moved[3].IsWait,
            "Moving a selected block keeps its order and shifts both steps once");
        Click(FindButton(action, "撤销"));
        Require(field.Text == original, "One undo restores the whole batch move");
        var before = list.Items.Count;
        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items[1]);
        list.SelectedItems.Add(list.Items[2]);
        Click(Read<Button>(action, "copy"));
        Require(list.Items.Count == before + 2 && list.SelectedItems.Count == 2 &&
            ActionSequence.Parse(field.Text).Steps[3].IsWait, "Duplicating a selected block inserts the full copy together");
        Click(Read<Button>(action, "remove"));
        Require(field.Text == original, "Deleting selected rows removes only the chosen block");
        list.SelectAll();
        Require(!Read<Button>(action, "remove").IsEnabled, "Deleting every runnable step is disabled");
        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items[1]);
        list.SelectedItems.Add(list.Items[2]);
        var selectedText = (string)Invoke(action, "StepText", new[] { 1, 2 });
        Require(selectedText.StartsWith("等待 45.125ms") && selectedText.Contains("22ms J [按住 40ms]"),
            "Clipboard text contains the selected steps in sequence order");
        Invoke(action, "PasteStepText", "等待 19.75ms");
        Require(list.Items.Count == before + 1 && ActionSequence.Parse(field.Text).Steps[3].Delay == 19.75m,
            "Pasting a standalone wait step works in a complete action sequence");
        Click(Read<Button>(action, "remove"));
        Invoke(action, "PasteStepText", "invalid action!!!");
        Require(field.Text == original && list.Items.Count == before,
            "Invalid pasted steps leave the full sequence unchanged");
        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items[1]);
        list.SelectedItems.Add(list.Items[2]);
        Click(FindButton(action, "重复所选"));
        var repeatCount = FindNamed<TextBox>(action, "重复总次数");
        repeatCount.Text = "70";
        Require(!FindButton(action, "应用重复").IsEnabled, "Visual repetition rejects an expanded sequence above its step limit");
        repeatCount.Text = "３";
        Click(FindButton(action, "应用重复"));
        var repeated = ActionSequence.Parse(field.Text).Steps.Skip(1).Take(6).Select(step => step.Line).ToArray();
        Require(field.Text.Contains("重复 3 次 {") && list.Items.Count == before + 4 &&
            repeated[0] == repeated[2] && repeated[2] == repeated[4] &&
            repeated[1] == repeated[3] && repeated[3] == repeated[5],
            "Repeating a contiguous selection stores a compact loop and reproduces the ordered block");
        Click(FindButton(action, "撤销"));
        Require(field.Text == original, "Repeating a block creates one undo entry");
        var parsed = Read<ActionSequence>(action, "draft");
        Click(Read<Button>(action, "textMode"));
        Click(Read<Button>(action, "stepMode"));
        Require(ReferenceEquals(parsed, Read<ActionSequence>(action, "draft")),
            "Switching modes reuses the parsed sequence when its text has not changed");
    }

    private static bool FitsWorkingArea(GlassWindow window)
    {
        Win.Rectangle frame;
        if (!Win.GetWindowRect(window.Hwnd, out frame)) return false;
        var bounds = Glass.Screen(new ScreenPoint(frame.Left, frame.Top)).WorkingArea;
        return frame.Left >= bounds.Left && frame.Top >= bounds.Top && frame.Right <= bounds.Right && frame.Bottom <= bounds.Bottom;
    }

    private static async Task CheckTaskGroups(Workbench bench, TargetBinding target, string log, string folder, string receiverBinary)
    {
        var capture = Path.Combine(folder, "group-receiver");
        using (var receiver = Process.Start(new ProcessStartInfo(receiverBinary, "receiver \"" + capture + "\" \"Group receiver\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                await Wait(() => File.Exists(capture + ".id") && new FileInfo(capture + ".id").Length > 0, 2800, "the other group receiver");
                var other = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".id")));
                var otherLog = capture + ".log";
                var bound = target.Export();
                var imported = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>
                {
                    new SavedJob { Name = "主窗按键", Color = 0, Action = "K", Interval = 420, Hold = 200, Count = 20,
                        Infinite = true, Target = bound, SkipGroupStart = true },
                    new SavedJob { Name = "副窗按键", Color = 1, Action = "J", Interval = 320, Delay = 180, Count = 20,
                        Infinite = true, Target = TargetBinding.Create(other).Export() },
                    new SavedJob { Name = "备用未绑定", Color = 2, Action = "M", Interval = 320, Count = 20 },
                    new SavedJob { Name = "独立周期", Color = 3, Action = "L", Interval = 95, Count = 20,
                        Infinite = true, GroupName = "单独", Target = bound }
                } };
                Invoke(bench, "LoadLayout", imported, false);
                if (Read<bool>(bench, "hidden")) bench.ToggleVisibility();
                var tasks = Read<List<ClickTask>>(bench, "tasks");
                var main = tasks[0];
                var second = tasks[1];
                var unbound = tasks[2];
                var outside = tasks[3];
                if (Read<GlassWindow>(bench, "status") == null)
                    Invoke(bench, "OpenStatus", Read<GlassOrb>(bench, "hub"), (ScreenPoint?)null);
                var output = Read<GlassWindow>(bench, "status");
                Click(FindNamed<Button>(output, "任务分组"));
                var groups = Read<TaskGroupsWindow>(bench, "taskGroupsWindow");
                var list = FindNamed<ListBox>(groups, "任务分组列表");
                Require(groups.IsVisible && AutomationProperties.GetName((ListBoxItem)list.SelectedItem) == "单独",
                    "The output panel opens the real task group controls");

                Click(FindButton(groups, "新建分组"));
                var input = FindNamed<TextBox>(groups, "分组名称");
                input.Text = " 同步组 ";
                Click(FindButton(groups, "保存分组"));
                Require(Read<TextBlock>(groups, "feedback").Text.Contains("至少选择") && main.GroupName == null,
                    "An empty group draft stays editable without changing any membership");
                var choose = Read<Dictionary<ClickTask, CheckBox>>(groups, "draftMembers");
                Click(FindButton(groups, "全选"));
                Require(choose.Values.All(item => item.IsChecked == true), "Select all marks every available task in the draft");
                Click(FindButton(groups, "清空"));
                Require(choose.Values.All(item => item.IsChecked == false) && outside.GroupName == "单独",
                    "Clearing the selection affects the draft and preserves the existing group");
                choose[main].IsChecked = choose[second].IsChecked = choose[unbound].IsChecked = true;
                Require(Read<TextBlock>(groups, "feedback").Text.Length == 0,
                    "Updating the group draft clears old validation feedback immediately");
                CheckButtonRow(groups, "取消", "保存分组");
                RenderDialog(folder, "task-group-editor-150.png", groups, 1.5);
                Click(FindButton(groups, "保存分组"));
                Require(AutomationProperties.GetName((ListBoxItem)list.SelectedItem) == "同步组" &&
                    tasks.Take(3).All(task => task.GroupName == "同步组") && outside.GroupName == "单独",
                    "Saving a new group assigns exactly the checked tasks and selects the saved group");
                var start = Read<Button>(groups, "start");
                Require(start.IsEnabled && Equals(start.Content, "启动 2 枚"),
                    "The group start action counts ready bindings and leaves the unbound member inactive");
                CheckButtonRow(groups, "启动 2 枚", "暂停", "继续", "停止");
                RenderDialog(folder, "task-groups-150.png", groups, 1.5);
                var selectedRow = list.SelectedItem;
                var memberRow = Read<StackPanel>(groups, "members").Children[0];
                for (var index = 0; index < 12; index++) groups.Refresh();
                Require(ReferenceEquals(selectedRow, list.SelectedItem) &&
                    ReferenceEquals(memberRow, Read<StackPanel>(groups, "members").Children[0]),
                    "Live refresh reuses group and member controls while membership is stable");

                Click(FindButton(groups, "新建分组"));
                input.Text = "同步组";
                choose[main].IsChecked = true;
                Click(FindButton(groups, "保存分组"));
                Require(Read<TextBlock>(groups, "feedback").Text == "已有同名分组。" && groups.IsVisible,
                    "Creating a conflicting group shows the error without losing the draft");
                SendKey(groups, Key.Escape, Keyboard.PreviewKeyDownEvent);
                Require(groups.IsVisible && ReferenceEquals(selectedRow, list.SelectedItem),
                    "Escape returns from group creation to the original selection");

                var draft = bench.StartDraftTrial(outside, ActionSequence.Parse("等待 700ms\nL"));
                groups.Refresh();
                string ignored;
                Require(!start.IsEnabled && bench.StartTaskGroup("同步组", out ignored) == 0 && draft.State.HasSession,
                    "A named group cannot interrupt an unrelated draft rehearsal");
                bench.StopDraftTrial(draft, RunEnd.Manual);
                await Wait(() => !draft.State.HasSession, 1150, "draft cleanup before group startup");
                await DrainDraftReceiver(target.Window, log, 81);
                await DrainDraftReceiver(other, otherLog, 81);
                var firstOffset = ReadLog(log).Length;
                var otherOffset = ReadLog(otherLog).Length;

                bench.StartOne(outside);
                main.Interval = "3";
                groups.Refresh();
                Click(start);
                Require(!main.Worker.State.HasSession && !second.Worker.State.HasSession && outside.Worker.State.HasSession &&
                    groups.IsVisible && Read<TextBlock>(groups, "feedback").Text.Contains("主窗按键"),
                    "A failed group preflight keeps the dialog open and starts none of its members");
                main.Interval = "420";
                Click(start);
                await Wait(() => GroupPacketCount(log, firstOffset, "256 75 ") > 0 &&
                    GroupPacketCount(otherLog, otherOffset, "256 74 ") > 0, 2100, "both group member outputs");
                Require(outside.Worker.State.HasSession && !unbound.Worker.State.HasSession &&
                    GroupPacketCount(log, firstOffset, "256 77 ") == 0,
                    "Named startup reaches both bound windows, retaining the independent run and leaving unbound tasks idle");
                var journal = Read<RunJournal>(bench, "runJournal");
                var launched = journal.Snapshot().Where(row => row.Source == RunSource.NamedGroup).ToArray();
                Require(launched.Length == 2 && launched.All(row => row.GroupName == "同步组") &&
                    launched.Single(row => row.TaskId == second.JournalId).Delay == 180 &&
                    launched.All(row => row.Read().StartedAt == launched[0].Read().StartedAt),
                    "A named group shares a start origin, honors individual delays and records its launch name");

                Click(FindButton(groups, "暂停"));
                await Wait(() => main.Worker.State.Phase == RunPhase.Paused && second.Worker.State.Phase == RunPhase.Paused, 1450,
                    "only the grouped tasks pausing");
                await DrainDraftReceiver(target.Window, log, 82);
                await DrainDraftReceiver(other, otherLog, 82);
                var pausedK = GroupPacketCount(log, firstOffset, "256 75 ");
                var pausedJ = GroupPacketCount(otherLog, otherOffset, "256 74 ");
                var activeL = GroupPacketCount(log, firstOffset, "256 76 ");
                await Wait(() => GroupPacketCount(log, firstOffset, "256 76 ") > activeL, 1000, "the independent task continuing");
                Require(GroupPacketCount(log, firstOffset, "256 75 ") == pausedK && GroupPacketCount(otherLog, otherOffset, "256 74 ") == pausedJ,
                    "Pausing the named group pauses both members while the independent group continues output");

                outside.Worker.SetManualPause(true);
                await Wait(() => outside.Worker.State.Phase == RunPhase.Paused, 1200, "the independent manual pause");
                Click(FindButton(groups, "继续"));
                await Wait(() => GroupPacketCount(log, firstOffset, "256 75 ") > pausedK &&
                    GroupPacketCount(otherLog, otherOffset, "256 74 ") > pausedJ, 1750, "the paused group output resuming");
                Require(outside.Worker.State.Phase == RunPhase.Paused, "Resuming a group preserves an unrelated manual pause");
                outside.Worker.SetManualPause(false);

                Click(FindButton(groups, "编辑分组"));
                input.Text = "改名后的组";
                Click(FindButton(groups, "解散分组"));
                CheckButtonRow(groups, Read<Grid>(groups, "dissolveActions"), "返回", "确认解散");
                SendKey(groups, Key.Escape, Keyboard.PreviewKeyDownEvent);
                Require(input.IsVisible && input.Text == "改名后的组" && choose[main].IsChecked == true,
                    "Backing out of dissolve restores the existing edit draft and checkbox state");
                Click(FindButton(groups, "保存分组"));
                Require(main.GroupName == "改名后的组" && second.GroupName == "改名后的组" && main.Worker.State.HasSession &&
                    second.Worker.State.HasSession && launched.All(row => row.GroupName == "同步组"),
                    "Renaming an active group retains its outputs and the launch history's original name");
                var saved = (SavedLayout)Invoke(bench, "CaptureLayout");
                var savedPath = Path.Combine(folder, "groups-saved.clicker.json");
                LayoutFile.Write(savedPath, saved);
                Require(LayoutFile.Read(savedPath).Jobs.Count(job => job.GroupName == "改名后的组") == 3,
                    "The working group is saved through the normal workspace snapshot");

                Click(FindButton(groups, "停止"));
                await Wait(() => !main.Worker.State.HasSession && !second.Worker.State.HasSession, 1400, "group stop reaching both workers");
                await DrainDraftReceiver(target.Window, log, 83);
                await DrainDraftReceiver(other, otherLog, 83);
                Require(outside.Worker.State.HasSession && main.Worker.LatestDiagnostics().End == RunEnd.NamedGroupStopped &&
                    second.Worker.LatestDiagnostics().End == RunEnd.NamedGroupStopped &&
                    GroupPacketCount(log, firstOffset, "256 75 ") == GroupPacketCount(log, firstOffset, "257 75 ") &&
                    GroupPacketCount(otherLog, otherOffset, "256 74 ") == GroupPacketCount(otherLog, otherOffset, "257 74 "),
                    "Stopping a group releases both native keys and leaves the other group running");
                bench.ShowDiagnostics(groups);
                var history = Read<DiagnosticsWindow>(bench, "diagnosticsWindow");
                FindNamed<TextBox>(history, "查找运行记录").Text = "同步组";
                await Wait(() => Read<ListBox>(history, "list").Items.Count == 2, 1250, "searching the historical group name");
                var exported = (string)Invoke(history, "BuildExport", false);
                Require(exported.Contains("启动分组") && !exported.Contains("同步组"),
                    "The original group name is searchable in history and anonymous exports omit it");
                history.Close();
                await CheckGroupRoundStop(bench, groups, main, second, outside, target.Window, other, log, otherLog, folder);

                Invoke(bench, "DuplicateTask", main);
                var copy = tasks.Last();
                Require(copy != main && copy.GroupName == main.GroupName, "Duplicating a task keeps it in the same named group");
                bench.RemoveTask(copy);
                Invoke(bench, "UndoRemoval");
                Require(tasks.Contains(copy) && copy.GroupName == main.GroupName, "Undoing task removal restores its group membership");
                bench.RemoveTask(copy);
                Invoke(bench, "ForgetRemoval");
                groups.Refresh();
                foreach (ListBoxItem item in list.Items)
                    if (AutomationProperties.GetName(item) == "单独") { list.SelectedItem = item; break; }
                Click(FindButton(groups, "编辑分组"));
                Click(FindButton(groups, "解散分组"));
                Click(FindButton(groups, "确认解散"));
                Require(outside.GroupName == null && outside.Worker.State.HasSession && tasks.Count == 4,
                    "Dissolving a group removes its membership without deleting tasks or stopping an active worker");
                Click(FindButton(groups, "编辑分组"));
                choose[unbound].IsChecked = false;
                choose[outside].IsChecked = true;
                Click(FindButton(groups, "保存分组"));
                Require(outside.GroupName == main.GroupName && unbound.GroupName == null && outside.Worker.State.HasSession,
                    "Editing existing membership replaces the selected roster without interrupting the added task");
                bench.StopOne(outside);
                await Wait(() => !outside.Worker.State.HasSession, 1100, "the independent run ending");
                groups.Close();

                if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
                Invoke(bench, "ShowTrayMenu");
                var tray = Read<QuickMenu>(bench, "trayMenu");
                tray.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "任务分组"))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                groups = Read<TaskGroupsWindow>(bench, "taskGroupsWindow");
                Require(groups.IsVisible && Read<bool>(bench, "hidden") && !Read<DispatcherTimer>(groups, "hiddenRefresh").IsEnabled,
                    "The tray exposes group controls while keeping an idle hidden workspace free of extra refresh ticks");
                Click(Read<Button>(groups, "start"));
                await Wait(() => Read<DispatcherTimer>(groups, "hiddenRefresh").IsEnabled &&
                    main.Worker.State.HasSession && second.Worker.State.HasSession, 1100, "a group starting from the hidden workspace");
                Click(FindButton(groups, "停止"));
                await Wait(() => !Read<DispatcherTimer>(groups, "hiddenRefresh").IsEnabled &&
                    !main.Worker.State.HasSession && !second.Worker.State.HasSession && !outside.Worker.State.HasSession,
                    1600, "the hidden group and its view refresh ending");
                Require(Read<bool>(bench, "hidden"), "A hidden workspace refreshes the visible group only while it has an active session");
                groups.Close();
                await CheckGroupSchedules(bench, target, log, other, otherLog, folder);
            }
            finally { if (!receiver.HasExited) receiver.Kill(); }
        }
    }

    private static async Task CheckGroupRoundStop(Workbench bench, TaskGroupsWindow groups,
        ClickTask main, ClickTask second, ClickTask outside, IntPtr firstWindow, IntPtr secondWindow,
        string firstLog, string secondLog, string folder)
    {
        var firstAction = main.ParsedAction;
        var secondAction = second.ParsedAction;
        var firstInterval = main.Interval;
        var secondInterval = second.Interval;
        var firstHold = main.Hold;
        var endRound = Read<Button>(groups, "roundStop");
        var start = Read<Button>(groups, "start");
        var stop = Read<Button>(groups, "stop");
        var groupName = main.GroupName;
        bench.SetAction(main, ActionSequence.Parse("K [按住 420ms]\r\n600ms U"));
        bench.SetAction(second, ActionSequence.Parse("J [按住 350ms]\r\n620ms I"));
        main.Interval = second.Interval = "1480";
        main.Hold = "0";
        try
        {
            await DrainDraftReceiver(firstWindow, firstLog, 235);
            await DrainDraftReceiver(secondWindow, secondLog, 235);
            var beforeFirst = ReadLog(firstLog).Length;
            var beforeSecond = ReadLog(secondLog).Length;
            groups.Refresh();
            Click(start);
            await Wait(() => GroupPacketCount(firstLog, beforeFirst, "256 75 ") == 1 &&
                GroupPacketCount(secondLog, beforeSecond, "256 74 ") == 1, 1400, "both members inside their first native round");
            string failure;
            Require(bench.ReserveGroupStart(groupName, DateTimeOffset.Now.AddMinutes(2), out failure),
                "A running group can hold a future reservation before its round stop");
            Click(endRound);
            Require(main.Worker.RoundStopPending && second.Worker.RoundStopPending && outside.Worker.State.HasSession &&
                bench.PendingGroupStart(groupName) == null && Equals(endRound.Content, "撤销停止"),
                "A group round stop queues both current rounds and cancels its own reservation while the other group continues");
            Require(Read<IList>(groups, "memberRows").Cast<object>().Count(row => Read<TextBlock>(row, "status").Text == "本轮后停") == 2,
                "The group shows which two members are finishing their rounds");
            CheckButtonRow(groups, "关闭", "预约启动", "编辑分组", "撤销停止");
            RenderDialog(folder, "task-group-round-stop-150.png", groups, 1.5);
            Click(endRound);
            Require(!main.Worker.RoundStopPending && !second.Worker.RoundStopPending && Equals(endRound.Content, "本轮后停"),
                "Group undo clears the still-pending round stops on both members");
            await Wait(() => GroupPacketCount(firstLog, beforeFirst, "256 75 ") == 2 &&
                GroupPacketCount(secondLog, beforeSecond, "256 74 ") == 2, 2100, "the next round on both members after group undo");
            Click(endRound);
            await Wait(() => !main.Worker.State.HasSession && !second.Worker.State.HasSession, 2000, "each member ending at its own round boundary");
            await DrainDraftReceiver(firstWindow, firstLog, 236);
            await DrainDraftReceiver(secondWindow, secondLog, 236);
            var first = ReadLog(firstLog).Skip(beforeFirst).Where(row => row.StartsWith("256 75 ") || row.StartsWith("257 75 ") ||
                row.StartsWith("256 85 ") || row.StartsWith("257 85 ")).Select(row => String.Join(" ", row.Split(' ').Take(2))).ToArray();
            var secondOutput = ReadLog(secondLog).Skip(beforeSecond).Where(row => row.StartsWith("256 74 ") || row.StartsWith("257 74 ") ||
                row.StartsWith("256 73 ") || row.StartsWith("257 73 ")).Select(row => String.Join(" ", row.Split(' ').Take(2))).ToArray();
            Require(main.Worker.LatestDiagnostics().End == RunEnd.RoundFinished && second.Worker.LatestDiagnostics().End == RunEnd.RoundFinished &&
                first.SequenceEqual(new[] { "256 75", "257 75", "256 85", "257 85", "256 75", "257 75", "256 85", "257 85" }) &&
                secondOutput.SequenceEqual(new[] { "256 74", "257 74", "256 73", "257 73", "256 74", "257 74", "256 73", "257 73" }) &&
                outside.Worker.State.HasSession,
                "The group finishes each native receiver's second round in order and leaves the unrelated group running");

            bench.SetAction(main, firstAction);
            main.ContinuousHold = true;
            groups.Refresh();
            Click(start);
            await Wait(() => main.Worker.State.Holding && second.Worker.State.HasSession, 1350, "a held action mixed into the group");
            groups.Refresh();
            Require(!endRound.IsEnabled && stop.IsEnabled, "A continuous hold keeps immediate group stop available and prevents a partial round stop");
            Click(stop);
            await Wait(() => !main.Worker.State.HasSession && !second.Worker.State.HasSession, 1400, "stopping the group with the continuous hold");
        }
        finally
        {
            bench.StopTaskGroup(groupName);
            main.ContinuousHold = false;
            bench.SetAction(main, firstAction);
            bench.SetAction(second, secondAction);
            main.Interval = firstInterval;
            second.Interval = secondInterval;
            main.Hold = firstHold;
            groups.Refresh();
        }
    }

    private static async Task CheckGroupSchedules(Workbench bench, TargetBinding target, string log,
        IntPtr other, string otherLog, string folder)
    {
        const string alpha = "双窗同步", beta = "独立预约", renamed = "同步改名";
        var layout = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>
        {
            new SavedJob { Name = "主窗", Color = 0, Action = "K", Interval = 95, Delay = 210, Count = 1,
                Target = target.Export(), GroupName = alpha },
            new SavedJob { Name = "副窗", Color = 1, Action = "J", Interval = 95, Count = 1,
                Target = TargetBinding.Create(other).Export(), GroupName = alpha },
            new SavedJob { Name = "独立", Color = 2, Action = "L", Interval = 95, Count = 1,
                Target = target.Export(), GroupName = beta },
            new SavedJob { Name = "后加", Color = 3, Action = "M", Interval = 95, Count = 1, Target = target.Export() },
            new SavedJob { Name = "未绑定", Color = 4, Action = "N", Interval = 95, Count = 1, GroupName = alpha }
        } };
        Invoke(bench, "LoadLayout", layout, false);
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var main = tasks[0];
        var second = tasks[1];
        var independent = tasks[2];
        var added = tasks[3];
        var offline = tasks[4];
        var journal = Read<RunJournal>(bench, "runJournal");
        var clock = typeof(Workbench).GetField("groupScheduleNow", Members);
        var now = new DateTimeOffset(DateTime.Today.AddHours(20).AddMinutes(10));
        clock.SetValue(bench, (Func<DateTimeOffset>)(() => now));
        try
        {
            bench.ShowTaskGroups(Read<GlassOrb>(bench, "hub"));
            var groups = Read<TaskGroupsWindow>(bench, "taskGroupsWindow");
            var roster = FindNamed<ListBox>(groups, "任务分组列表");
            var selected = (ListBoxItem)roster.SelectedItem;
            var reserve = Read<Button>(groups, "schedule");
            var stop = Read<Button>(groups, "stop");
            var status = Read<TextBlock>(groups, "scheduleStatus");
            CheckButtonRow(groups, "关闭", "预约启动", "编辑分组", "本轮后停");
            var tomorrow = now.LocalDateTime.Date.AddDays(1);
            await UseGroupScheduleDialog(groups, reserve, dialog =>
            {
                CheckButtonRow(dialog, "取消", "预约启动");
                var today = FindNamed<CheckBox>(dialog, "今天");
                var next = FindNamed<CheckBox>(dialog, "明天");
                var time = FindNamed<TextBox>(dialog, "启动时刻");
                var confirm = FindButton(dialog, "预约启动");
                Require(today.IsChecked == true && next.IsChecked == false && today.ActualWidth == next.ActualWidth &&
                    today.ActualHeight == next.ActualHeight, "The reservation calendar has visually equal exclusive day choices");
                time.Text = "19:30:05";
                Require(!confirm.IsEnabled && time.Text == "19:30:05" && dialog.IsVisible,
                    "An elapsed Today time stays in the dialog and cannot silently become tomorrow");
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(confirm.IsEnabled && today.IsChecked == false && next.IsChecked == true &&
                    dialog.When.LocalDateTime == tomorrow.AddHours(19).AddMinutes(30).AddSeconds(5),
                    "Choosing Tomorrow visibly updates the exact enabled launch time to the second");
                RenderDialog(folder, "group-schedule-150.png", dialog, 1.5);
                Click(confirm);
            });
            var original = bench.PendingGroupStart(alpha);
            var timer = Read<DispatcherTimer>(bench, "groupStartTimer");
            Require(original != null && original.Count == 2 && timer.IsEnabled && tasks.All(task => !task.Worker.State.HasSession),
                "Saving a reservation includes the two bound members and creates no output session before the deadline");
            Require(roster.SelectedItem == selected && status.Text.Contains("19:30:05") && status.Text.EndsWith("2 枚") &&
                AutomationProperties.GetName(selected).Contains("预约") && Equals(reserve.Content, "修改预约"),
                "The parent retains its selected group and shows both list and task-level reservation feedback");
            RenderDialog(folder, "group-reserved-150.png", groups, 1.5);
            Invoke(bench, "ShowTrayMenu");
            var tray = Read<QuickMenu>(bench, "trayMenu");
            Require(tray.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "任务分组 · 1 项预约")),
                "The tray shows reservations while the floating workbench is hidden");
            tray.IsOpen = false;
            await UseGroupScheduleDialog(groups, reserve, dialog =>
            {
                CheckButtonRow(dialog, "返回", "取消预约", "保存时间");
                FindNamed<TextBox>(dialog, "启动时刻").Text = "17:32:06";
                RenderDialog(folder, "group-reschedule-150.png", dialog, 1.5);
                SendKey(dialog, Key.Escape, Keyboard.PreviewKeyDownEvent);
            });
            Require(bench.PendingGroupStart(alpha) == original && roster.SelectedItem == selected,
                "Escape backs out of a time edit and preserves the original reservation and selected group");
            await UseGroupScheduleDialog(groups, reserve, dialog =>
            {
                FindNamed<TextBox>(dialog, "启动时刻").Text = "17:33:06";
                Click(FindButton(dialog, "保存时间"));
            });
            var revised = bench.PendingGroupStart(alpha);
            Require(revised != original && revised.Count == 2 && revised.When.LocalDateTime ==
                tomorrow.AddHours(17).AddMinutes(33).AddSeconds(6) && bench.PendingGroupStarts == 1,
                "Saving a new time replaces the old reservation instead of leaving a second launch");
            await UseGroupScheduleDialog(groups, reserve, dialog => Click(FindButton(dialog, "取消预约")));
            Require(bench.PendingGroupStarts == 0 && !timer.IsEnabled && !Read<bool>(bench, "watchingGroupClock") &&
                status.Text == "预约已取消" && roster.SelectedItem == selected,
                "Explicit cancellation returns to the group and disarms the final timer and clock subscription");

            string failure;
            Require(!bench.ReserveGroupStart(alpha, now.AddHours(49), out failure) && !timer.IsEnabled,
                "A deadline beyond the scheduling horizon creates no pending work");
            var alphaWhen = now.AddMinutes(10);
            var betaWhen = now.AddMinutes(6);
            Require(bench.ReserveGroupStart(alpha, alphaWhen, out failure) &&
                bench.ReserveGroupStart(beta, betaWhen, out failure) && bench.PendingGroupStarts == 2 &&
                Read<DispatcherTimer>(bench, "groupStartTimer") == timer && timer.Interval == TimeSpan.FromMinutes(6),
                "Multiple groups share one wait for the nearest absolute deadline");
            now = now.AddMinutes(-1);
            Invoke(bench, "GroupClockChanged", null, EventArgs.Empty);
            await Wait(() => timer.Interval == TimeSpan.FromMinutes(7), 1000, "shared deadline rearmed after clock rewind");
            Require(tasks.All(task => !task.Worker.State.HasSession) && bench.PendingGroupStarts == 2,
                "A clock rewind extends the wait and leaves both reservations intact");
            Require(stop.IsEnabled && Equals(stop.Content, "取消预约"), "A group that is only scheduled has a reachable cancellation action");
            Click(stop);
            Require(bench.PendingGroupStart(alpha) == null && bench.PendingGroupStart(beta) != null &&
                timer.Interval == TimeSpan.FromMinutes(7), "Canceling a selected group preserves the other group's deadline");
            Require(bench.ReserveGroupStart(alpha, alphaWhen, out failure), "The original group can schedule again after scoped cancellation");
            var firstOffset = ReadLog(log).Length;
            var otherOffset = ReadLog(otherLog).Length;
            now = betaWhen;
            Invoke(bench, "DispatchGroupStarts");
            await Wait(() => GroupPacketCount(log, firstOffset, "256 76 ") == 1 && !independent.Worker.State.HasSession,
                1700, "the earliest group's native key");
            Require(bench.PendingGroupStarts == 1 && bench.PendingGroupStart(alpha) != null &&
                GroupPacketCount(log, firstOffset, "256 75 ") == 0 && GroupPacketCount(otherLog, otherOffset, "256 74 ") == 0,
                "A reservation at the earlier deadline dispatches only its own members and rearms the later group");

            var planned = bench.PendingGroupStart(alpha);
            bench.ApplyTaskGroup(alpha, renamed, new[] { main, second, added, offline });
            Require(bench.PendingGroupStart(alpha) == null && bench.PendingGroupStart(renamed) == planned &&
                planned.When == alphaWhen && planned.Count == 2, "Renaming preserves the actual reservation and excludes newly assigned members");
            bench.ApplyTaskGroup(renamed, renamed, new[] { main, added, offline });
            bench.ApplyTaskGroup(renamed, renamed, new[] { main, second, added, offline });
            Require(planned.Count == 1, "Removing and re-adding a member cannot silently put it back into an existing reservation");
            now = alphaWhen;
            Invoke(bench, "DispatchGroupStarts");
            await Wait(() => GroupPacketCount(log, firstOffset, "256 75 ") == 1 && !main.Worker.State.HasSession,
                1800, "the surviving reservation member's native key");
            var record = journal.Snapshot().First(row => row.TaskId == main.JournalId);
            Require(record.Source == RunSource.ScheduledGroup && record.GroupName == renamed && record.ScheduledFor == alphaWhen &&
                record.Delay == 210 && GroupPacketCount(log, firstOffset, "256 77 ") == 0 &&
                GroupPacketCount(otherLog, otherOffset, "256 74 ") == 0,
                "Actual output honors the retained roster, original delay, and exact scheduled date in history");

            var afterRetarget = now.AddMinutes(3);
            Require(bench.ReserveGroupStart(renamed, afterRetarget, out failure) && bench.PendingGroupStart(renamed).Count == 3,
                "An explicit new reservation includes currently eligible bindings");
            Invoke(bench, "SetTarget", second, TargetBinding.Create(target.Window));
            Require(bench.PendingGroupStart(renamed).Count == 2,
                "Changing a task's destination removes it from the pending run before any key can post to the new receiver");
            Invoke(bench, "SetTarget", second, TargetBinding.Create(other));
            bench.RemoveTask(added);
            Invoke(bench, "UndoRemoval");
            Require(bench.PendingGroupStart(renamed).Count == 1,
                "Undoing a deletion restores the task without re-enrolling it in an already scheduled run");
            now = afterRetarget.AddSeconds(5);
            Invoke(bench, "DispatchGroupStarts");
            bool warning;
            Require(!main.Worker.State.HasSession && bench.PendingGroupStarts == 0 && !timer.IsEnabled &&
                bench.ReadGroupScheduleNote(renamed, out warning) == "预约时间已错过" && warning &&
                GroupPacketCount(log, firstOffset, "256 75 ") == 1,
                "A stale deadline expires with feedback and no catch-up output");

            var conflictWhen = now.AddSeconds(10);
            Require(bench.ReserveGroupStart(renamed, conflictWhen, out failure), "A valid future deadline can be selected again");
            var rehearsal = bench.StartDraftTrial(independent, ActionSequence.Parse("等待 700ms\nL"));
            now = conflictWhen;
            Invoke(bench, "DispatchGroupStarts");
            Require(rehearsal != null && rehearsal.State.HasSession && !main.Worker.State.HasSession &&
                bench.PendingGroupStarts == 0 && bench.ReadGroupScheduleNote(renamed, out warning).Contains("输出暂不可用") && warning,
                "A due reservation never interrupts an unrelated live preview or retries after it completes");
            bench.StopDraftTrial(rehearsal, RunEnd.Manual);
            await Wait(() => !rehearsal.State.HasSession, 1500, "reservation conflict preview ending");

            independent.Count = "1";
            independent.Hold = "650";
            bench.StartOne(independent);
            var busyWhen = now.AddSeconds(10);
            Require(bench.ReserveGroupStart(beta, busyWhen, out failure), "A busy group may reserve a later launch");
            now = busyWhen;
            Invoke(bench, "DispatchGroupStarts");
            Require(independent.Worker.State.HasSession && bench.PendingGroupStart(beta) == null &&
                journal.Snapshot().Count(row => row.TaskId == independent.JournalId && row.Source == RunSource.ScheduledGroup) == 1,
                "A member still running when its deadline arrives is never restarted");
            bench.StopOne(independent);
            await Wait(() => !independent.Worker.State.HasSession, 1500, "busy member ending");

            Require(bench.ReserveGroupStart(beta, now.AddMinutes(1), out failure) &&
                bench.StartTaskGroup(beta, out failure) == 1 && bench.PendingGroupStart(beta) == null,
                "A successful explicit immediate launch consumes its scheduled alternative");
            bench.StopTaskGroup(beta);
            await Wait(() => !independent.Worker.State.HasSession, 1500, "manual group run ending");
            Require(bench.ReserveGroupStart(renamed, now.AddMinutes(1), out failure) &&
                bench.ReserveGroupStart(beta, now.AddMinutes(2), out failure), "Two pending groups are ready for the global stop control");
            Invoke(bench, "StopAll", RunEnd.Emergency);
            Require(bench.PendingGroupStarts == 0 && !timer.IsEnabled,
                "Emergency stop cancels every reservation even when no task is outputting");

            Require(bench.ReserveGroupStart(beta, now.AddMinutes(2), out failure), "A scheduled group can be dissolved from the workspace");
            bench.DissolveTaskGroup(beta);
            Require(bench.PendingGroupStarts == 0 && !timer.IsEnabled && independent.GroupName == null,
                "Dissolving a scheduled group discards its deadline and keeps the task");
            bench.ApplyTaskGroup(null, beta, new[] { independent });

            Require(bench.ReserveGroupStart(renamed, now.AddMinutes(2), out failure), "A future group is outstanding before changing configuration");
            var saved = (SavedLayout)Invoke(bench, "CaptureLayout");
            Invoke(bench, "LoadLayout", layout, false);
            Require(bench.PendingGroupStarts == 0 && !timer.IsEnabled && tasks.All(task => !task.Worker.State.HasSession) &&
                saved.Jobs.Any(job => job.GroupName == renamed),
                "Replacing a layout clears live deadlines while keeping named memberships in the source configuration");

            clock.SetValue(bench, (Func<DateTimeOffset>)(() => DateTimeOffset.Now));
            if (!Read<bool>(bench, "hidden")) bench.ToggleVisibility();
            await DrainDraftReceiver(target.Window, log, 104);
            await DrainDraftReceiver(other, otherLog, 104);
            firstOffset = ReadLog(log).Length;
            otherOffset = ReadLog(otherLog).Length;
            var deadline = DateTimeOffset.Now.AddMilliseconds(450);
            Require(bench.ReserveGroupStart(alpha, deadline, out failure) &&
                bench.ReserveGroupStart(beta, deadline, out failure), "Two groups can share an exact real Windows deadline");
            var secondOrigin = tasks[1].JournalId;
            var firstOrigin = tasks[0].JournalId;
            await Wait(() => GroupPacketCount(log, firstOffset, "257 75 ") == 1 &&
                GroupPacketCount(log, firstOffset, "257 76 ") == 1 && GroupPacketCount(otherLog, otherOffset, "257 74 ") == 1,
                2600, "the real one-shot timer sending all three native key releases");
            var completed = journal.Snapshot().Where(row => row.ScheduledFor == deadline).ToArray();
            var alphaRun = completed.Where(row => row.TaskId == firstOrigin || row.TaskId == secondOrigin).ToArray();
            Require(Read<bool>(bench, "hidden") && bench.PendingGroupStarts == 0 && !timer.IsEnabled && completed.Length == 3 &&
                completed.Last().GroupName == alpha && alphaRun.Length == 2 &&
                alphaRun[0].Read().StartedAt == alphaRun[1].Read().StartedAt && completed.All(row => row.Start >= deadline),
                "The real hidden timer fires both groups once in reservation order and shares a start origin within each group");
            Require(bench.ReadGroupScheduleNote(alpha, out warning) == "已按预约启动 2 枚" && !warning &&
                bench.ReadGroupScheduleNote(beta, out warning) == "已按预约启动 1 枚" && !warning,
                "Two groups reaching the same deadline retain independent launch feedback");
        }
        finally
        {
            clock.SetValue(bench, (Func<DateTimeOffset>)(() => DateTimeOffset.Now));
            Invoke(bench, "StopAll", RunEnd.Manual);
            var window = Read<TaskGroupsWindow>(bench, "taskGroupsWindow");
            if (window != null) window.Close();
        }
    }

    private static async Task UseGroupScheduleDialog(TaskGroupsWindow groups, Button button, Action<StartTimeDialog> exercise)
    {
        await UseOwnedDialog(groups, button, exercise);
    }

    private static async Task UseOwnedDialog<T>(GlassWindow owner, Button button, Action<T> exercise) where T : GlassWindow
    {
        var result = new TaskCompletionSource<bool>();
        var observed = owner.Dispatcher.BeginInvoke(new Action(async () =>
        {
            T dialog = null;
            try
            {
                await Wait(() => owner.OwnedWindows.OfType<T>().Any(window => window.IsVisible),
                    1500, "the " + typeof(T).Name + " dialog");
                dialog = owner.OwnedWindows.OfType<T>().Single(window => window.IsVisible);
                exercise(dialog);
                result.SetResult(true);
            }
            catch (Exception error) { result.SetException(error); }
            finally { if (dialog != null && dialog.IsVisible) dialog.Close(); }
        }));
        Click(button);
        await observed.Task;
        await result.Task;
    }

    private static int GroupPacketCount(string path, int offset, string packet)
    {
        return ReadLog(path).Skip(offset).Count(row => row.StartsWith(packet, StringComparison.Ordinal));
    }

    private static async Task CheckWindowLifecycle(Workbench bench, TargetBinding target, string capture)
    {
        var original = target.Resolve();
        var provider = typeof(Win).GetField("foregroundWindow", BindingFlags.NonPublic | BindingFlags.Static);
        var foreground = provider.GetValue(null);
        provider.SetValue(null, (Func<IntPtr>)(() => IntPtr.Zero));
        try
        {
            var pinned = TargetBinding.Create(original.Window, recover: false);
            Invoke(bench, "LoadLayout", new SavedLayout
            {
                Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>
                {
                    new SavedJob { Color = 0, Action = "K", Count = 1, Interval = 100, Target = pinned.Export(),
                        ForegroundOnly = true, LostWindowSeconds = 1 }
                }
            }, false);
            var waiting = Read<List<ClickTask>>(bench, "tasks").Single();
            var scopes = Read<Dictionary<IntPtr, PausedRepeatWindow>>(bench, "pausedRepeatWindows");
            scopes[original.Window] = new PausedRepeatWindow(original, target.Name);
            bench.ShowRepeatSuggestionControls(null);
            var controls = Read<RepeatSuggestionsDialog>(bench, "repeatSuggestionsDialog");
            var rows = FindNamed<ListBox>(controls, "已暂停建议的窗口");
            Require(rows.Items.Count == 1, "The native destruction test starts with a visible paused scope");
            bench.StartOne(waiting);
            await Wait(() => waiting.Worker.State.Phase == RunPhase.Waiting, 950, "a losing target waiting for foreground");
            SendMessage(original.Window, 0x803a, new IntPtr(18), IntPtr.Zero);
            await Wait(() => waiting.Worker.LatestDiagnostics().LastWait == ClickOutcome.LostPoint,
                300, "the destroy notification updating the waiting output before its background watchdog");
            Require(waiting.Worker.State.Phase == RunPhase.Waiting && waiting.Worker.State.Count == 0,
                "Retiring a native target wakes its waiting run and diagnoses loss without sending output");
            await Wait(() => File.Exists(capture + ".reopened") && new FileInfo(capture + ".reopened").Length > 0,
                1900, "native target recreation");
            var replacement = new IntPtr(Int64.Parse(File.ReadAllText(capture + ".reopened")));
            await Wait(() => original.Life.Destroyed, 1350, "native window destruction event");
            Require(!original.IsCurrent && replacement != original.Window,
                "A real window destruction retires its original target identity");
            Require(scopes.Count == 0 && rows.Items.Count == 0,
                "Window destruction immediately releases the pause entry and updates the open list");
            SendMessage(replacement, 0x803a, new IntPtr(19), IntPtr.Zero);
            await Wait(() => target.Resolve() != null, 1500, "reconstructed native target");
            Require(target.Window == replacement && !original.IsCurrent,
                "The replacement has a fresh identity and does not revive the original handle");
            await Wait(() => !waiting.Worker.State.HasSession, 1650, "the pinned lost-window timeout");
            Require(waiting.Worker.LatestDiagnostics().End == RunEnd.TargetLost,
                "The pinned job honors its loss timeout instead of switching to a reconstructed window");
            Click(FindButton(controls, "关闭"));
        }
        finally { provider.SetValue(null, foreground); }
    }

    private static void MouseDown(UIElement control)
    {
        control.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
    }

    private static void WithNoModifiers(Action handleInput)
    {
        var original = new byte[256];
        if (!GetKeyboardState(original)) throw new InvalidOperationException("Could not read the fixture thread's keyboard state.");
        var neutral = (byte[])original.Clone();
        foreach (var key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 })
            neutral[key] = 0;
        if (!SetKeyboardState(neutral)) throw new InvalidOperationException("Could not clear the fixture thread's modifiers.");
        try { handleInput(); }
        finally
        {
            if (!SetKeyboardState(original)) throw new InvalidOperationException("Could not restore the fixture thread's keyboard state.");
        }
    }

    private static async Task CheckTrayExit(Workbench bench)
    {
        bench.PauseRepeatSuggestions(TimeSpan.FromMinutes(5));
        var resumeTimer = Read<DispatcherTimer>(bench, "repeatPauseTimer");
        var menu = Read<QuickMenu>(bench, "trayMenu");
        Invoke(bench, "ShowTrayMenu");
        await Wait(() => Read<MousePressWatch>(menu, "watch") != null, 600, "tray exit menu");
        var trayWatch = Read<MousePressWatch>(menu, "watch");
        using (var extra = new MousePressWatch(menu.Dispatcher, (point, button) => { }))
        {
            Require(trayWatch != null && trayWatch.Available && extra.Available, "Tray exit fixture has active mouse hooks");
            var exit = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "退出弧光"));
            exit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(!trayWatch.Available && !extra.Available && !menu.IsOpen,
                "Tray exit detaches all mouse hooks synchronously");
            Require(!resumeTimer.IsEnabled && !bench.RepeatSuggestionsPaused, "Tray exit clears a scheduled suggestion resumption");
        }
    }

    private static async Task CheckEditingPauseAndOutput(Workbench bench, string log, string folder)
    {
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var first = tasks[0]; var second = tasks[1];
        var hub = Read<GlassOrb>(bench, "hub");
        Require(bench.ChangePauseOthers(true) == null, "Enable the automatic editing pause for active output testing");
        first.Action = "K"; first.ContinuousHold = true; first.Delay = "0"; first.Hold = "0";
        second.Action = "J"; second.ContinuousHold = false; second.Delay = "0";
        var before = ReadLog(log).Length;
        bench.StartOne(first); bench.StartOne(second);
        await Wait(() => first.Worker.State.Holding && second.Worker.State.Count >= 2, 1500, "two jobs before opening the editor");
        second.Orb.Tapped();
        await Wait(() => first.Worker.State.PausedForEditing && ReadLog(log).Skip(before).Any(row => row.StartsWith("257 75 ")),
            950, "automatic pause releases the held key");
        var oldCount = second.Worker.State.Count;
        await Wait(() => second.Worker.State.Count > oldCount + 1, 1000, "the edited task continues output");
        Require(first.Worker.State.Count == 1, "Editing another task temporarily releases the held key while preserving its count");
        bench.DismissEditor();
        await Wait(() => first.Worker.State.Holding, 1000, "closing the editor resumes the automatic pause");
        Require(first.Worker.State.Count == 1, "Closing the editor resumes just the automatic pause without resetting output");

        first.Worker.TogglePause();
        await Wait(() => first.Worker.State.Phase == RunPhase.Paused, 750, "manual pause on the first task");
        second.Orb.Tapped();
        bench.DismissEditor();
        await Task.Delay(160);
        Require(first.Worker.State.Phase == RunPhase.Paused && !first.Worker.State.PausedForEditing,
            "Ending editing preserves a manually paused task");

        second.Orb.Tapped();
        bench.StopOne(first);
        await Wait(() => !first.Worker.State.HasSession, 800, "clear the previous held run");
        var priorK = ReadLog(log).Count(row => row.StartsWith("256 75 "));
        bench.StartOne(first);
        await Wait(() => first.Worker.State.PausedForEditing, 750, "a job started while editing a different job");
        Require(first.Worker.State.Count == 0 && ReadLog(log).Count(row => row.StartsWith("256 75 ")) == priorK,
            "A job started during another edit waits before sending its first key");
        bench.StopOne(first); bench.StopOne(second);
        await Wait(() => !bench.HasRunningJobs, 850, "stop the test jobs including the automatic pause");
        first.ContinuousHold = false;
        bench.DismissEditor();
        bench.Collapse();
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1750, "collector after testing the auto-pause");
        hub.Tapped();
        await Task.Delay(230);
        var panel = Read<GlassWindow>(bench, "status");
        Click(FindNamed<Button>(panel, "设置"));
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        Require(settings != null && settings.Owner == panel, "The output process toolbar opens settings");
        settings.Close();
        Click(FindNamed<Button>(panel, "打开配置"));
        var browser = Read<ProfileDialog>(bench, "profileBrowser");
        Require(browser != null && browser.Owner == panel, "The output process toolbar opens the profile browser directly");
        browser.Close();
        Render(Path.Combine(folder, "output-tools.png"), 365, 309, Place((FrameworkElement)panel.Content, 19, 15));

        var overlayModifiers = typeof(Workbench).GetField("overlayModifiers", Members);
        var oldModifiers = overlayModifiers.GetValue(bench);
        overlayModifiers.SetValue(bench, 0);
        try
        {
            var messages = Read<HwndSource>(bench, "messages");
            SendMessage(messages.Handle, 0x0312, new IntPtr(2), HotkeyArguments("F9"));
            Require(Read<bool>(bench, "hidden") && Read<GlassWindow>(bench, "status") == null && !hub.IsVisible && tasks.All(task => !task.Orb.IsVisible),
                "F9 hides the process panel, outlines, and spheres in one action");
            SendMessage(messages.Handle, 0x0312, new IntPtr(2), HotkeyArguments("F9"));
            Require(!Read<bool>(bench, "hidden") && Read<GlassWindow>(bench, "status") != null,
                "F9 again brings back the previously visible process panel");
        }
        finally { overlayModifiers.SetValue(bench, oldModifiers); }
        bench.ChangePauseOthers(false);
        bench.Collapse();
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1750, "collector before the remaining regression tests");
    }

    private static async Task CheckIndividualPause(Workbench bench, string path, string folder)
    {
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var first = tasks[0];
        var second = tasks[1];
        var hub = Read<GlassOrb>(bench, "hub");
        bench.StartOne(first);
        bench.StartOne(second);
        await Wait(() => first.Worker.State.Count >= 4 && second.Worker.State.Count >= 4, 2000, "two task colors producing output");
        await Task.Delay(135);
        var previews = Read<List<OrbBadge>>(hub, "processBadges");
        previews[0].Clicked();
        await Task.Delay(345);
        var editor = Read<TaskPanel>(bench, "panel");
        Require(editor != null && editor.Task == first && IsLit(Read<EdgeLight>(editor, "edge")) &&
            hub.IsVisible && tasks.All(task => !task.Orb.IsVisible) && Read<GlassWindow>(bench, "status") == null &&
            Read<bool>(previews[0], "selected"),
            "Clicking a peripheral arc opens just that task with the collector and its other arcs intact");
        previews[1].Clicked();
        Require(Read<TaskPanel>(bench, "panel").Task == second && hub.IsVisible &&
            !Read<bool>(previews[0], "selected") && Read<bool>(previews[1], "selected") &&
            tasks.All(task => !task.Orb.IsVisible), "Selecting another arc swaps the sole editor without expanding the group");
        bench.ToggleVisibility();
        Require(!hub.IsVisible && Read<TaskPanel>(bench, "panel") == null, "F9 hides the collector and individually opened editor");
        Invoke(bench, "ShowFromTray");
        Require(hub.IsVisible && Read<TaskPanel>(bench, "panel").Task == second && tasks.All(task => !task.Orb.IsVisible),
            "A single tray restore action reopens the individually edited task without F9");
        previews[0].Clicked();
        editor = Read<TaskPanel>(bench, "panel");
        Click(FindButton(editor, "暂停这枚"));
        await Wait(() => first.Worker.State.Phase == RunPhase.Paused, 1200, "only the blue task pauses");
        var frozen = first.Worker.State.Count;
        var resumedFrom = second.Worker.State.Count;
        var before = ReadLog(path).Length;
        await Task.Delay(300);
        var packets = ReadLog(path).Skip(before).ToArray();
        Require(first.Worker.State.Count == frozen && second.Worker.State.Count > resumedFrom && !IsLit(Read<EdgeLight>(editor, "edge")) &&
            !packets.Any(row => row.StartsWith("256 75 ")) && packets.Any(row => row.StartsWith("256 74 ")),
            "The paused blue task holds its count and switches off its light while the second task keeps sending");
        var animationFrames = new HashSet<TimeSpan>();
        EventHandler observeFrame = (sender, args) => animationFrames.Add(((RenderingEventArgs)args).RenderingTime);
        CompositionTarget.Rendering += observeFrame;
        hub.Hide();
        Click(FindNamed<Button>(editor, "收起到浮球"));
        await Task.Delay(230);
        CompositionTarget.Rendering -= observeFrame;
        Require(hub.IsVisible && Read<TaskPanel>(bench, "panel") == null && tasks.All(task => !task.Orb.IsVisible),
            "The collapse control restores the collector even when its surface was hidden");
        Require(animationFrames.Count >= 8, "The spring transition renders on " + animationFrames.Count + " distinct compositor frames");
        Require(Read<Pen>(previews[0], "outputRim") == null &&
            ((SolidColorBrush)Read<Pen>(previews[1], "outputRim").Brush).Color == Palette.Get(second.Color).Rim &&
            Read<System.Windows.Shapes.Ellipse>(hub, "statusLight") == null,
            "Only the active member's curved badge lights and the center stays neutral");
        Render(Path.Combine(folder, "paused-collector.png"), 212, 195, Place((FrameworkElement)hub.Content, 39, 24));
        previews[0].Clicked();
        hub.Tapped();
        await Wait(() => Read<GlassWindow>(bench, "status") != null && tasks.All(task => task.Orb.IsVisible),
            800, "center expands the group");
        Require(!hub.IsVisible && Read<TaskPanel>(bench, "panel") == null,
            "The center expands all spheres and opens the output panel even from a single editor");
        bench.Collapse();
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible && tasks.All(task => !task.Orb.IsVisible),
            1300, "return to the collected state");
        Read<List<OrbBadge>>(hub, "processBadges")[0].Clicked();
        await Task.Delay(215);
        editor = Read<TaskPanel>(bench, "panel");
        Require(editor.Task == first && first.Worker.State.Phase == RunPhase.Paused, "Folding and reopening retains the paused job");
        Click(FindButton(editor, "继续这枚"));
        await Wait(() => first.Worker.State.Count >= frozen + 2, 1500, "resume the same task from its preserved count");
        await Task.Delay(130);
        Require(IsLit(Read<EdgeLight>(editor, "edge")), "The color returns when the resumed job actually sends");
        bench.StopOne(first);
        bench.StopOne(second);
        await Wait(() => !first.Worker.State.HasSession && !second.Worker.State.HasSession, 1300, "end the pause fixture outputs");
        bench.DismissEditor();
        bench.Collapse();
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1600, "restore the collector after the pause test");
        Require(previews.All(badge => Read<Pen>(badge, "outputRim") == null),
            "All curved badges are neutral after the jobs stop");
    }

    private static bool IsLit(EdgeLight edge)
    {
        return Read<bool>(edge, "lit");
    }

    private static async Task CheckPausedDelay(TargetBinding target, string path)
    {
        var worker = new RepeatWorker();
        var before = ReadLog(path).Length;
        worker.Start(target, ActionSequence.Parse("F6"), 62, 480, 2, Stopwatch.GetTimestamp());
        try
        {
            await Task.Delay(90);
            worker.TogglePause();
            await Wait(() => worker.State.Phase == RunPhase.Paused, 1300, "pause an initial delay");
            await Task.Delay(480);
            Require(!ReadLog(path).Skip(before).Any(row => row.StartsWith("256 117 ")), "A paused delay sends nothing after its original deadline");
            var elapsed = Stopwatch.StartNew();
            worker.TogglePause();
            await Wait(() => worker.State.Phase == RunPhase.Complete, 1600, "resume delayed finite pulses");
            Require(elapsed.ElapsedMilliseconds >= 285 && worker.State.Count == 2, "Continuing preserves the unelapsed delay and finite count");
        }
        finally { worker.Stop(); }
    }

    private static async Task CheckLocatorCenter(Workbench bench, TargetBinding target, string log, string folder)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var point = new ScreenPoint(4, 7);
        var lParam = point.Y << 16 | point.X;
        if (!Win.ClientToScreen(target.Window, ref point)) throw new InvalidOperationException("Fixture's click coordinates are unavailable");
        task.Target = TargetBinding.Create(target.Window, point);
        task.Orb.Tapped();
        await Task.Delay(345);
        var editor = Read<TaskPanel>(bench, "panel");
        Click(editor.LocateButton);
        await Task.Delay(370);
        var marker = Read<Locator>(bench, "locator");
        Require(marker.Center.X == point.X && marker.Center.Y == point.Y, "The classic reticle is centered on the exact saved click pixel");
        var before = ReadLog(log).Length;
        var worker = new RepeatWorker();
        worker.Start(task.Target, ActionSequence.Parse("左键"), 100, 0, 1, Stopwatch.GetTimestamp());
        await Wait(() => worker.State.Phase == RunPhase.Complete && ReadLog(log).Skip(before).Any(row => row.TrimEnd('\r') == "513 1 " + lParam),
            1500, "native mouse down at the reticle's exact center");
        Render(Path.Combine(folder, "classic-locator.png"), 500, 405, Place(editor.Card, 20, 18),
            Place((FrameworkElement)marker.Content, 402, 170));
        Win.Rectangle frame;
        var origin = new ScreenPoint(0, 0);
        Require(Win.Frame(target.Window, out frame) && Win.ClientToScreen(target.Window, ref origin) && origin.Y > frame.Top,
            "The receiver exposes a visible title bar");
        var caption = new ScreenPoint(frame.Left + 48, (frame.Top + origin.Y) / 2);
        marker.Hide();
        marker.Dropped(caption);
        Require(task.Target.Window == target.Window && !task.Target.HasAnchor,
            "Dropping on a title bar selects the window without creating a point outside its client area");
        task.Target = target;
        bench.DismissEditor();
        bench.Collapse();
        var hub = Read<GlassOrb>(bench, "hub");
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1700, "restore the collector after reticle test");
    }

    private static async Task CheckSmartWindow(Workbench bench, TargetBinding receiver, string gameFile, string folder)
    {
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var old = task.Target;
        await Wait(() => receiver.Resolve() != null, 3500, "receiver returns after the fullscreen fixture");
        var window = receiver.Window;
        try
        {
            if (!PostMessage(window, 0x803a, new IntPtr(8), IntPtr.Zero))
                throw new InvalidOperationException("The native receiver did not accept its first game window command.");
            await Wait(() => File.Exists(gameFile) && File.ReadAllLines(gameFile).Length == 1, 2800, "one mock Minecraft window");
            var first = new IntPtr(Int64.Parse(File.ReadAllLines(gameFile)[0]));
            task.Target = null;
            task.Orb.Tapped();
            Require(task.Target != null && task.Target.Window == first && task.Target.Name == "测试整合包 - Minecraft 1.21" &&
                !task.Worker.State.HasSession, "Opening an unbound job recognizes the single visible game without starting it");
            bench.DismissEditor();
            if (!PostMessage(window, 0x803a, new IntPtr(9), IntPtr.Zero))
                throw new InvalidOperationException("The native receiver did not accept its second game window command.");
            await Wait(() => File.ReadAllLines(gameFile).Length == 2, 2800, "a second mock Minecraft window");
            var second = new IntPtr(Int64.Parse(File.ReadAllLines(gameFile)[1]));
            Require(Win.RecognizeGameWindow(IntPtr.Zero) == IntPtr.Zero && Win.RecognizeGameWindow(second) == second,
                "Two games require a clear foreground choice");

            task.Target = TargetBinding.Create(first);
            task.Action = "K";
            task.Interval = "150";
            task.Delay = task.Hold = "0";
            task.Infinite = true;
            task.ContinuousHold = false;
            task.Orb.Tapped();
            bench.StartOne(task);
            await Wait(() => task.Worker.State.Count >= 2, 1600, "live output on the first fixture");
            var editor = Read<TaskPanel>(bench, "panel");
            Click(editor.LocateButton);
            await Task.Delay(370);
            var marker = Read<Locator>(bench, "locator");
            var drop = new ScreenPoint(62, 88);
            Require(Win.ClientToScreen(second, ref drop), "The second fixture has an exact drop point");
            var count = task.Worker.State.Count;
            marker.Hide();
            marker.Dropped(drop);
            await Wait(() => task.Worker.State.Count > count, 1200, "continued output after dropping the locator");
            Require(task.Target.Window == second && task.RunningTarget.Window == second &&
                marker.Center.X == drop.X && marker.Center.Y == drop.Y,
                "Dropping the locator switched the running job and saved the exact new center without resetting its count");
            Render(Path.Combine(folder, "locator-switched.png"), 500, 405, Place(editor.Card, 20, 18),
                Place((FrameworkElement)marker.Content, 400, 174));
        }
        finally
        {
            bench.StopOne(task);
            task.Target = old;
            PostMessage(window, 0x803a, new IntPtr(10), IntPtr.Zero);
            bench.DismissEditor();
            bench.Collapse();
        }
        var hub = Read<GlassOrb>(bench, "hub");
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1700, "restore the collector after recognition test");
    }

    private static string[] ReadLog(string path)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
            return reader.ReadToEnd().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task CheckShellPicker(Workbench bench, TargetBinding receiver, string receiverBinary, string toolPath, string folder)
    {
        PostMessage(receiver.Window, 0x803a, new IntPtr(12), IntPtr.Zero);
        await Wait(() => File.Exists(toolPath) && new FileInfo(toolPath).Length > 0, 950, "topmost tool popup");
        var tool = new IntPtr(Int64.Parse(File.ReadAllText(toolPath)));
        var insideTool = new ScreenPoint(34, 70);
        Require(Win.ClientToScreen(tool, ref insideTool) && Win.TargetAt(insideTool) == tool &&
            TargetBinding.Create(tool, insideTool).Export().Popup, "Picking an overlapping topmost tool popup selects that surface");
        PostMessage(receiver.Window, 0x803a, new IntPtr(10), IntPtr.Zero);

        var shellBinary = Path.Combine(folder, "StartMenuExperienceHost.exe");
        File.Copy(receiverBinary, shellBinary);
        var shellLog = Path.Combine(folder, "start-fixture");
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var old = task.Target;
        using (var shell = Process.Start(new ProcessStartInfo(shellBinary, "receiver \"" + shellLog + "\" \"开始（隔离测试）\"")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            try
            {
                await Wait(() => File.Exists(shellLog + ".id") && new FileInfo(shellLog + ".id").Length > 0, 3800, "shell host fixture");
                var window = new IntPtr(Int64.Parse(File.ReadAllText(shellLog + ".id")));
                if (!PostMessage(window, 0x803a, new IntPtr(11), IntPtr.Zero))
                    throw new InvalidOperationException("The shell fixture did not accept its layout command.");
                await Wait(() => File.Exists(shellLog + ".panel") && new FileInfo(shellLog + ".panel").Length > 0, 2800, "shell fixture card");
                var coordinates = File.ReadAllText(shellLog + ".panel").Split(' ').Select(Int32.Parse).ToArray();
                Win.Rectangle frame = default(Win.Rectangle);
                await Wait(() => Win.Frame(window, out frame) && Math.Abs(frame.Width - 400) <= 12 && Math.Abs(frame.Height - 345) <= 12,
                    3600, "shell rectangle from actual accessible bounds");
                Require(Math.Abs(frame.Left - coordinates[0]) <= 8 && Math.Abs(frame.Top - coordinates[1]) <= 8 && !Win.IsFullscreen(window),
                    "A screen-sized Start host resolves to its compact menu, not a fullscreen target");
                var outside = new ScreenPoint(53, 52);
                Require(Win.ClientToScreen(receiver.Window, ref outside) && !Win.Contains(frame, outside) && Win.TargetAt(outside) == receiver.Window,
                    "The invisible part of the shell host lets window picking select the application below");
                task.Orb.Tapped();
                var editor = Read<TaskPanel>(bench, "panel");
                Click(editor.LocateButton);
                await Task.Delay(365);
                var marker = Read<Locator>(bench, "locator");
                var center = new ScreenPoint(frame.Left + 96, frame.Top + 44);
                marker.Move(marker.At(center), false);
                marker.RaiseWithoutFocus();
                marker.Pointed(center);
                var outlines = Read<Dictionary<IntPtr, WindowOutline>>(bench, "outlines");
                await Wait(() => outlines.ContainsKey(window), 900, "strong preview along the Start card");
                var parts = Read<IList>(outlines[window], "segments");
                RenderOutline(folder, parts, frame, "start-arc.png");
                marker.Hide();
                marker.Dropped(center);
                var anchor = default(ScreenPoint);
                Require(task.Target.Window == window && task.Target.ScreenAnchor(out anchor) && anchor.X == center.X && anchor.Y == center.Y,
                    "The locator binds the top Start menu surface and records its exact click position");
                PostMessage(window, 0x803a, new IntPtr(3), IntPtr.Zero);
                await Wait(() => task.Target.Window == IntPtr.Zero, 850, "hidden popup is no longer an input destination");
            }
            finally
            {
                bench.DismissEditor();
                task.Target = old;
                bench.Collapse();
                if (!shell.HasExited) shell.Kill();
            }
        }
        await Wait(() => Read<GlassOrb>(bench, "hub").IsVisible && Read<GlassOrb>(bench, "hub").IsHitTestVisible,
            1600, "restore collector after shell fixture");
    }

    private static async Task Check(Workbench bench, TargetBinding target, string folder)
    {
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var first = tasks[0];
        var hub = Read<GlassOrb>(bench, "hub");
        Require(first.Orb.IsVisible && first.Target.Window == target.Window && bench.ShortcutText == "Ctrl+Alt+F6",
            "Legacy layout loaded its existing job, saved target and shortcut");
        first.Orb.Tapped();
        await Task.Delay(305);
        var editor = Read<TaskPanel>(bench, "panel");
        Require(!bench.LocatorVisible, "Collapsed locator does not appear over the target on its own");
        var source = editor.LocateButton.PointToScreen(new Point(editor.LocateButton.ActualWidth / 2, editor.LocateButton.ActualHeight / 2));
        Click(editor.LocateButton);
        var marker = Read<Locator>(bench, "locator");
        Require(Math.Abs(marker.Position.X + marker.Width * marker.Scale / 2 - source.X) <= 2 &&
            Math.Abs(marker.Position.Y + marker.Height * marker.Scale / 2 - source.Y) <= 2, "Crosshair materializes at its own control");
        Require(editor.IsVisible && marker.IsVisible && !first.Orb.IsVisible && !hub.IsVisible, "One job has either its editor or its orb");
        Require(ReferenceEquals(editor.Card.Background, Glass.White) &&
            ReferenceEquals(((System.Windows.Shapes.Path)((Grid)editor.LocateButton.Content).Children[0]).Stroke, Palette.Get(first.Color).Marker),
            "The editor has a white card and a ringless task-colored mark");
        await CheckNumbers(editor, folder);
        var repeat = Read<object>(editor, "repeat");
        var infinity = Read<Button>(repeat, "Toggle");
        var fill = (ScaleTransform)Read<Border>(repeat, "fill").RenderTransform;
        var mark = Read<FrameworkElement>(repeat, "mark");
        var label = (TranslateTransform)mark.RenderTransform;
        var count = Read<FrameworkElement>(repeat, "field");
        var hold = Read<object>(editor, "hold");
        var holdClick = Read<Button>(hold, "Toggle");
        Require(first.Infinite && Math.Abs(label.X) < .01 && fill.ScaleX == 1 && !count.IsEnabled, "Infinite fill and glyph start centered");
        Click(infinity);
        await Task.Delay(315);
        Require(!first.Infinite && label.X > 35 && fill.ScaleX < .4 && count.IsEnabled, "Finite mode reveals the count and puts infinity at right");
        await TypeNumber(editor, (Border)count, "20");
        Require(first.Count == "20", "Repeat count supports direct entry in finite mode");
        await TypeNumber(editor, (Border)count, "9");
        var center = mark.TranslatePoint(new Point(mark.ActualWidth / 2, mark.ActualHeight / 2), infinity);
        Require(Math.Abs(center.X - infinity.ActualWidth / 2) <= 1 && Math.Abs(center.Y - infinity.ActualHeight / 2) <= 1,
            "The vector infinity symbol is centered inside the finite switch on both axes");
        Require(!first.Target.HasAnchor && Math.Abs(marker.Position.X + marker.Width / 2 - source.X) < 430,
            "A remembered window without a manually picked position keeps the marker beside the editor");
        Render(Path.Combine(folder, "editor-finite.png"), 540, 430, Place(editor.Card, 20, 16), Place((FrameworkElement)marker.Content, 405, 120));
        Click(infinity);
        await Task.Delay(315);
        Require(first.Infinite && Math.Abs(label.X) < .01 && fill.ScaleX == 1 && !count.IsEnabled, "Toggling back expands the fill and recenters the glyph");
        Render(Path.Combine(folder, "editor-infinite.png"), 540, 430, Place(editor.Card, 20, 16), Place((FrameworkElement)marker.Content, 405, 120));
        Click(holdClick);
        await Task.Delay(290);
        Require(first.ContinuousHold && first.Hold == "0" && !((FrameworkElement)repeat).IsEnabled &&
            Read<TextBlock>(hold, "label").Text == "持续按住", "Long press takes the full track and disables interval/repeat while preserving milliseconds");
        var longPressLayout = Path.Combine(folder, "continuous.clicker.json");
        LayoutFile.Write(longPressLayout, (SavedLayout)Invoke(bench, "CaptureLayout"));
        Require(LayoutFile.Read(longPressLayout).Jobs[0].ContinuousHold, "The continuous hold flag survives a profile round-trip");
        Render(Path.Combine(folder, "editor-hold.png"), 540, 430, Place(editor.Card, 20, 16), Place((FrameworkElement)marker.Content, 405, 120));
        Click(holdClick);
        var hint = (ToolTip)editor.LocateButton.ToolTip;
        hint.IsOpen = true;
        await Task.Delay(235);
        Require(hint.Template != null && ((FrameworkElement)hint.Content).ActualWidth > 20, "Click controls have an anchored custom glass hint");
        hint.IsOpen = false;
        CheckShortcutDialog(bench, editor, folder);
        var picker = new ProfileDialog(editor, false, new[] { "我的挂机", "窗口测试" }, "窗口测试");
        picker.Show();
        picker.UpdateLayout();
        RenderDialog(folder, "profiles.png", picker);
        picker.Close();
        var recorder = new RecordPanel(editor, false);
        recorder.Show();
        Invoke(recorder, "AddChord", 0x4A, ModifierKeys.None);
        await Task.Delay(65);
        Invoke(recorder, "AddChord", -1, ModifierKeys.None);
        var recorded = ActionSequence.Parse(recorder.Value).Steps;
        Require(recorded.Length == 2 && recorded[0].Chord == "J" && recorded[1].Chord == "左键" && recorded[1].Delay >= 30,
            "The recorder still produces a timed key and mouse sequence");
        recorder.Close();
        editor = await CheckPanelPosition(bench, first, editor, folder);

        bench.AddTask();
        var second = tasks[1];
        Require(second.Target == null && !second.Tracking, "Adding a task does not capture an incidental foreground window");
        bench.ChooseWindow(second);
        Invoke(bench, "SelectForeground", second, target.Window);
        Require(second.Target.Window == target.Window && !second.Tracking, "Explicit picking binds one window and then stops following focus");
        second.Action = "J";
        second.Interval = "75";
        second.Delay = "140";
        Invoke(bench, "Arm", new object[] { null });
        await Task.Delay(320);
        editor = Read<TaskPanel>(bench, "panel");
        Require(editor.Task == second && first.Orb.IsVisible && !second.Orb.IsVisible && !hub.IsVisible,
            "Adding a job opens its editor beside the existing orb with no collector");
        Require(ReferenceEquals(editor.Card.Background, Glass.White) &&
            ReferenceEquals(((System.Windows.Shapes.Path)((Grid)editor.LocateButton.Content).Children[0]).Stroke, Palette.Get(second.Color).Marker),
            "The second task uses the same card with its own colored icon");

        bench.StartOne(first);
        bench.StartOne(second);
        try { await Wait(() => first.OutputActive && second.OutputActive, 3000, "two active tasks on one target"); }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException("Both tasks must become active (first " + first.Worker.State.Phase + " " +
                first.Worker.State.Detail + ", second " + second.Worker.State.Phase + " " + second.Worker.State.Detail +
                ", editing pause " + bench.PauseOthersWhileEditing + ").", error);
        }
        await Task.Delay(155);
        var outlines = Read<Dictionary<IntPtr, WindowOutline>>(bench, "outlines");
        var outline = outlines[target.Window];
        var parts = Read<IList>(outline, "segments");
        var edgeWindows = Read<Array>(outline, "edges");
        Win.Rectangle bounds = default(Win.Rectangle), edge;
        Require(parts.Count > 2 && Win.Frame(target.Window, out bounds) &&
            Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(0)).Handle, out edge) &&
            edge.Width >= bounds.Width && edge.Height < 56, "Two task colors use narrow native alpha surfaces");
        var colors = parts.Cast<object>().Select(item => ((SolidColorBrush)Read<Pen[]>(item, "Glow").Last().Brush).Color).ToArray();
        var firstColor = Palette.Get(first.Color).Rim;
        var secondColor = Palette.Get(second.Color).Rim;
        Require(colors.Distinct().Count() > 2 && colors.All(color => color.A >= 200) &&
            colors.Contains(Glass.Tint(firstColor, 248)) && colors.Contains(Glass.Tint(secondColor, 248)),
            "Two active colors blend across the same window outline");
        var blueSection = parts.Cast<object>().First(item =>
            ((SolidColorBrush)Read<Pen[]>(item, "Glow").Last().Brush).Color == Glass.Tint(firstColor, 248));
        var pinkSection = parts.Cast<object>().First(item =>
            ((SolidColorBrush)Read<Pen[]>(item, "Glow").Last().Brush).Color == Glass.Tint(secondColor, 248));
        var blueBounds = Read<Geometry>(blueSection, "Path").Bounds;
        var pinkBounds = Read<Geometry>(pinkSection, "Path").Bounds;
        Require(blueBounds.Right < pinkBounds.Left && pinkBounds.Right > blueBounds.Right,
            "The first and second task take the left and right outline respectively");
        var firstOrbRim = (LinearGradientBrush)Read<EdgeLight>(first.Orb, "edge").Brush;
        Require(firstOrbRim.GradientStops[0].Color == firstColor, "The active orb and window use the same source color");
        RenderOutline(folder, parts, bounds);
        var placements = Read<Int32Rect[]>(outline, "parts");
        Invoke(bench, "RefreshOutlineLayout");
        var fullAt = Read<long>(bench, "lastOutlineLayout");
        var countBeforeMove = first.Worker.State.Count;
        await Task.Delay(365);
        Require(Read<long>(bench, "lastOutlineLayout") == fullAt && first.Worker.State.Count > countBeforeMove,
            "A fixed target keeps delivering output without repeating full outline layout every 140 ms");
        Invoke(bench, "RefreshOutlineLayout");
        fullAt = Read<long>(bench, "lastOutlineLayout");
        var elapsed = Stopwatch.StartNew();
        SendMessage(target.Window, 0x803a, new IntPtr(27), new IntPtr(58 | 43 << 16));
        await Wait(() =>
        {
            Win.Rectangle moved, top, left;
            return Win.Frame(target.Window, out moved) && Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(0)).Handle, out top) &&
                Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(2)).Handle, out left) &&
                top.Left == left.Left && Math.Abs(moved.Left - top.Left) <= 30 && Math.Abs(moved.Top - top.Top) <= 30;
        }, 450, "glow position on moved fixture");
        Results.Add("Glow tracked a native target-window move within " + elapsed.ElapsedMilliseconds + " ms");
        Require(Read<long>(bench, "lastOutlineLayout") == fullAt && ReferenceEquals(parts, Read<IList>(outline, "segments")) &&
            ReferenceEquals(placements, Read<Int32Rect[]>(outline, "parts")),
            "An event-driven move reuses window strip geometry and avoids a full outline pass");
        SendMessage(target.Window, 0x803a, new IntPtr(28), new IntPtr(88 | 34 << 16));
        await Wait(() =>
        {
            Win.Rectangle resized, top, bottom, left, right;
            if (!Win.Frame(target.Window, out resized)) return false;
            var rim = Math.Max(9, (int)Math.Round(Win.Dpi(target.Window) / 96.0 * 12));
            return Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(0)).Handle, out top) &&
                Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(1)).Handle, out bottom) &&
                Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(2)).Handle, out left) &&
                Win.GetWindowRect(((System.Windows.Forms.NativeWindow)edgeWindows.GetValue(3)).Handle, out right) &&
                top.Width == resized.Width + 2 * rim && top.Height == bottom.Height && top.Left == left.Left &&
                top.Right == right.Right && top.Left == bottom.Left && top.Width == bottom.Width &&
                left.Width == right.Width && left.Top == right.Top && left.Bottom == right.Bottom &&
                left.Top == top.Bottom && left.Bottom == bottom.Top;
        }, 450, "glow dimensions at a native resize");
        Results.Add("Resized layered strips match the final window frame and retain alignment");
        Win.Frame(target.Window, out bounds);
        RenderOutline(folder, Read<IList>(outline, "segments"), bounds, "window-arcs-resized-150.png", 1.5);
        first.Worker.SetManualPause(true);
        await Wait(() => first.Worker.State.Phase == RunPhase.Paused &&
            Read<Dictionary<IntPtr, List<int>>>(bench, "outlineGroups")[target.Window].SequenceEqual(new[] { second.Color }),
            450, "one paused task leaves the other task's window color");
        first.Worker.SetManualPause(false);
        await Wait(() => first.Worker.State.Phase == RunPhase.Active &&
            Read<Dictionary<IntPtr, List<int>>>(bench, "outlineGroups")[target.Window].Count == 2,
            450, "resuming restores both window colors");
        Results.Add("Pausing and resuming restores the correct shared outline colors without waiting for the watchdog");
        bench.StopOne(first);
        bench.StopOne(second);
        await Wait(() => !first.Worker.State.HasSession && !second.Worker.State.HasSession, 1250, "end the shared outline fixture outputs");

        bench.DismissEditor();
        Require(first.Orb.IsVisible && second.Orb.IsVisible && !hub.IsVisible, "Closing the new panel releases its small orb first");
        await Wait(() => hub.IsVisible && !first.Orb.IsVisible && !second.Orb.IsVisible && hub.IsHitTestVisible, 1600, "new job fusion");
        Require(Read<IList>(hub, "processBadges").Count == 2, "Collector contains two separately rendered previews");
        Require(!Read<bool>(bench, "rendering"), "The collector stops requesting compositor updates after its opening animation");
        Render(Path.Combine(folder, "collector.png"), 232, 216, Place((FrameworkElement)hub.Content, 41, 29));

        hub.Tapped();
        await Task.Delay(330);
        var status = Read<GlassWindow>(bench, "status");
        Require(status.IsVisible && first.Orb.IsVisible && second.Orb.IsVisible && !hub.IsVisible && first.Orb.Position.X != second.Orb.Position.X,
            "One tap reveals both separate orbs with the actionable process panel");
        var rows = Read<IDictionary>(bench, "processRows");
        Require(rows.Count == 2, "Process panel has both jobs");
        Require(first.Target.Window == target.Window && second.Target.Window == target.Window, "Both workers are bound solely to the QA fixture");
        Click(Read<Button>(rows[first], "Toggle"));
        await Wait(() => first.Worker.State.Count >= 3, 2000, "first row start");
        Require(!second.Worker.State.Running, "Starting the first row controls only that job");
        Click(Read<Button>(rows[second], "Toggle"));
        await Wait(() => second.Worker.State.Count >= 2, 2000, "second row start");
        var runningMenu = (QuickMenu)first.Orb.ContextMenu;
        runningMenu.PlacementTarget = (FrameworkElement)first.Orb.Content;
        runningMenu.IsOpen = true;
        await Task.Delay(160);
        Render(Path.Combine(folder, "orb-menu.png"), 223, 280, Place(runningMenu, 25, 22));
        runningMenu.DismissOutside(new ScreenPoint(-50000, -50000));
        Render(Path.Combine(folder, "expanded.png"), 580, 355, Place((FrameworkElement)status.Content, 28, 127),
            Place((FrameworkElement)first.Orb.Content, 260, 14), Place((FrameworkElement)second.Orb.Content, 403, 14));
        var previousCount = first.Worker.State.Count;
        Click(FindButton(status, "−"));
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible && !first.Orb.IsVisible && !second.Orb.IsVisible,
            1600, "output minus directly collects all spheres");
        Require(Read<GlassWindow>(bench, "status") == null && first.Worker.State.Count > previousCount && second.Worker.State.Running,
            "Output minus collects immediately and preserves both running jobs");
        Render(Path.Combine(folder, "collected-output.png"), 212, 192, Place((FrameworkElement)hub.Content, 30, 20));
        var collectedBadges = Read<List<OrbBadge>>(hub, "processBadges");
        Require(((SolidColorBrush)Read<Pen>(collectedBadges[0], "outputRim").Brush).Color == firstColor &&
            ((SolidColorBrush)Read<Pen>(collectedBadges[1], "outputRim").Brush).Color == secondColor,
            "Two running jobs light their corresponding curved badges");
        bench.ChangeOutlineStrength(0);
        Require(collectedBadges.All(badge => Read<Pen>(badge, "outputRim") == null),
            "Turning the glow off also clears the collected badges");
        bench.ChangeOutlineStrength(100);
        hub.Tapped();
        await Task.Delay(345);
        Click(Read<Button>(rows[second], "Edit"));
        editor = Read<TaskPanel>(bench, "panel");
        Require(editor.Task == second && first.Orb.IsVisible && !second.Orb.IsVisible && !hub.IsVisible &&
            first.Worker.State.Running && second.Worker.State.Running, "One row edits its matching panel without interrupting either worker");
        bench.DismissEditor();
        await Task.Delay(220);
        Require(first.Orb.IsVisible && second.Orb.IsVisible && !hub.IsVisible, "Closing an existing editor returns its orb for the idle interval");
        await Wait(() => hub.IsVisible && !first.Orb.IsVisible && !second.Orb.IsVisible && hub.IsHitTestVisible,
            7200, "both orbs collected after inactivity");
        Require(second.Worker.State.Count > 15 && first.Worker.State.Running, "Workers kept running through automatic idle collection");
        hub.Tapped();
        await Task.Delay(300);
        var lastInteraction = typeof(Workbench).GetField("lastInteraction", Members);
        var clock = Read<Stopwatch>(bench, "clock");
        lastInteraction.SetValue(bench, clock.ElapsedMilliseconds - 5200);
        Invoke(bench, "Tick");
        Require(Read<GlassWindow>(bench, "status") != null, "Open process panel gets a longer idle interval than folded orbs alone");
        Invoke(bench, "HideOrbs");
        var before = first.Worker.State.Count;
        await Wait(() => first.Worker.State.Count >= before + 5, 1600, "hidden worker delivery");
        Require(!hub.IsVisible && second.Worker.State.Running, "Hiding the workbench preserves both outputs");
        Invoke(bench, "ShowOrbs");
        Invoke(bench, "ToggleAll");
        await Wait(() => !first.Worker.State.Running && !second.Worker.State.Running, 1600, "stop all");
        Require(hub.IsVisible && !first.Orb.IsVisible && !second.Orb.IsVisible, "Group toggle stops both while preserving folded state");
    }

    private static void RenderOutline(string folder, IList parts, Win.Rectangle bounds, string name = "window-arcs.png", double scale = 1)
    {
        var visual = new DrawingVisual();
        const double margin = 18;
        const double inset = 12;
        var width = bounds.Width + 2 * (margin + inset);
        var height = bounds.Height + 2 * (margin + inset);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Glass.Fill("#E5EDF5"), null, new Rect(0, 0, width, height));
            drawing.DrawRoundedRectangle(Glass.Fill("#253147"), null,
                new Rect(margin + inset, margin + inset, bounds.Width, bounds.Height), 9, 9);
            drawing.PushTransform(new TranslateTransform(margin, margin));
            for (var band = 0; band < 3; band++)
                foreach (var segment in parts)
                    drawing.DrawGeometry(null, Read<Pen[]>(segment, "Glow")[band], Read<Geometry>(segment, "Path"));
            drawing.Pop();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(Path.Combine(folder, name))) png.Save(file);
    }

    private static async Task CheckNumbers(TaskPanel editor, string folder)
    {
        var row = Read<StackPanel>(editor, "interval");
        var surface = (Border)row.Children[1];
        var grid = (Grid)surface.Child;
        var box = grid.Children.OfType<TextBox>().Single();
        var checkmark = grid.Children.OfType<System.Windows.Shapes.Path>().Single();
        var original = editor.Task.Interval;
        OpenNumeric(editor, surface);
        OverlayKey('3');
        await Wait(() => box.Text == "3", 700, "the passive numeric digit");
        var dispatched = 0;
        DispatcherHookEventHandler posted = (sender, args) =>
        {
            if (args.Operation.Priority == DispatcherPriority.Input) dispatched++;
        };
        editor.Dispatcher.Hooks.OperationPosted += posted;
        try { OverlayKey('3', 0x0101); }
        finally { editor.Dispatcher.Hooks.OperationPosted -= posted; }
        Require(dispatched == 0, "Releasing a passive numeric key with no release action posts no empty dispatcher work");
        OverlayKey(13);
        await Wait(() => box.Text == "3" && Read<TextBlock>(editor, "message").Text.Contains("10–60000"), 700, "range feedback in passive editor");
        Require(OverlayInput.Editing(surface) && !box.IsKeyboardFocused,
            "Enter keeps an out-of-range number selected without taking keyboard focus");
        Require(editor.Task.Interval == original, "An invalid draft does not change the saved interval");
        foreach (var key in "3000") OverlayKey(key);
        OverlayKey(13);
        await Wait(() => !OverlayInput.Editing(surface) && checkmark.Opacity > .9, 450,
            "passive Enter feedback (field " + box.Text + ", selection " + box.SelectionLength + ")");
        Require(!box.IsKeyboardFocused && editor.Task.Interval == "3000" && checkmark.Opacity > .9 &&
            ReferenceEquals(surface.BorderBrush, Glass.MutedLine), "Enter commits the number, removes the focus ring and shows a checkmark [" +
            box.Text + " / " + editor.Task.Interval + " / " + checkmark.Opacity + " / " + box.IsKeyboardFocused + "]");
        Render(Path.Combine(folder, "number-accepted.png"), 396, 410, Place(editor.Card, 20, 16));
        OpenNumeric(editor, surface);
        foreach (var key in "1000") OverlayKey(key);
        await Wait(() => box.Text == "1000", 700, "typing the replacement interval");
        Invoke(OverlayCapture(), "OutsidePress", new ScreenPoint(-20000, -20000), 0x0201);
        await Task.Delay(90);
        Require(!box.IsKeyboardFocused && editor.Task.Interval == "1000" && checkmark.Opacity > .9,
            "Clicking a blank card region also commits the edit and shows the checkmark");
        OpenNumeric(editor, surface);
        OverlayKey('9');
        OverlayKey(27);
        await Wait(() => !OverlayInput.Editing(surface) && box.Text == "1000", 700, "Escape restores the last confirmed interval");
        Require(editor.Task.Interval == "1000", "Escape keeps the last confirmed interval");
        OpenNumeric(editor, surface);
        OverlayKey('7'); OverlayKey('5'); OverlayKey(13);
        await Wait(() => editor.Task.Interval == "75" && !OverlayInput.Editing(surface), 750,
            "the final interval edit committing");
        await Wait(() => checkmark.Opacity == 0 && !box.IsKeyboardFocused, 1500,
            "the completed WPF confirmation animation");
        Require(checkmark.Opacity == 0 && !box.IsKeyboardFocused, "The checkmark returns to the normal field automatically");
        var delay = (Border)((StackPanel)((Grid)row.Parent).Children[1]).Children[1];
        var hold = Read<Border>(Read<object>(editor, "hold"), "field");
        await TypeNumber(editor, delay, "240");
        await TypeNumber(editor, hold, "120");
        Require(editor.Task.Delay == "240" && editor.Task.Hold == "120", "Startup delay and hold time commit from typed digits");
        await TypeNumber(editor, delay, "0");
        await TypeNumber(editor, hold, "0");
        var target = editor.Task.Target;
        editor.Task.Target = null;
        editor.Refresh();
        await Task.Delay(200);
        Render(Path.Combine(folder, "readme-interface.png"), 410, 420, Place(editor.Card, 25, 22));
        editor.Task.Target = target;
        editor.Refresh();
    }

    private static Border TimingSurface(TextBox field)
    {
        return (Border)((Grid)field.Parent).Parent;
    }

    private static async Task TypeNumber(GlassWindow editor, Border surface, string value)
    {
        OpenNumeric(editor, surface);
        var box = ((Grid)surface.Child).Children.OfType<TextBox>().Single();
        foreach (var digit in value) OverlayKey(digit);
        OverlayKey(13);
        await Wait(() => !OverlayInput.Editing(surface) && box.Text == value, 700, "commit digits " + value);
    }

    private static void OpenNumeric(GlassWindow editor, FrameworkElement surface)
    {
        var fullscreen = editor.FullscreenOverlay;
        editor.FullscreenOverlay = true;
        try
        {
            surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            });
            Require(OverlayInput.Editing(surface) && !PointerDrag.InProgress,
                "Pressing a numeric field opens typing immediately without starting a drag");
        }
        finally { editor.FullscreenOverlay = fullscreen; }
    }

    private static OverlayInput OverlayCapture()
    {
        return (OverlayInput)typeof(OverlayInput).GetField("current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    }

    private static void OverlayKey(int key, int message = 0x100, int flags = 0, bool expectHandled = true)
    {
        var capture = OverlayCapture();
        if (capture == null) throw new InvalidOperationException("The passive keyboard scope is missing.");
        var data = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(data, key);
            Marshal.WriteInt32(data, 8, flags);
            var handled = (IntPtr)Invoke(capture, "OnKey", 0, new IntPtr(message), data);
            if ((handled == new IntPtr(1)) != expectHandled)
                throw new InvalidOperationException("The overlay returned an unexpected disposition for key " + key);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static void CheckShortcutDialog(Workbench bench, TaskPanel editor, string folder)
    {
        bench.SuspendShortcut();
        var capture = new RecordPanel(editor, true, "F8");
        object hook = null;
        Exception failure = null;
        capture.ContentRendered += (sender, args) =>
        {
            try
            {
                hook = Read<object>(capture, "f8Capture");
                Require(hook != null && Read<IntPtr>(hook, "hook") != IntPtr.Zero, "The dialog installs a temporary native F8 capture");
                Render(Path.Combine(folder, "shortcut.png"), 378, 212, Place((FrameworkElement)capture.Content, 19, 17));
                SendKey(capture, Key.F8, Keyboard.PreviewKeyDownEvent);
                var pending = Read<Shortcut>(capture, "pending");
                Require(capture.IsVisible && pending != null && pending.Key == 0x77,
                    "F8 matches the existing shortcut in the recorder");
                if (pending.Modifiers != 0)
                    Invoke(capture, "QueueShortcut", pending.Key, ModifierKeys.None);
                SendKey(capture, Key.F8, Keyboard.PreviewKeyUpEvent);
            }
            catch (Exception error) { failure = error; capture.Close(); }
        };
        bool? result;
        try { result = capture.ShowDialog(); }
        finally { bench.ResumeShortcut(); }
        if (failure != null) throw failure;
        Require(result == true && capture.Value == "F8" && !capture.IsVisible && Read<IntPtr>(hook, "hook") == IntPtr.Zero,
            "Releasing the original F8 confirms and closes the dialog, then releases the native capture");
    }

    private static void SendKey(UIElement element, Key key, RoutedEvent route)
    {
        WithNoModifiers(() => element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(element), Environment.TickCount, key) { RoutedEvent = route }));
    }

    private static IntPtr HotkeyArguments(string chord)
    {
        var key = Shortcut.Parse(chord);
        return new IntPtr((key.Key << 16) | (int)key.Modifiers);
    }

    private static async Task<TaskPanel> CheckPanelPosition(Workbench bench, ClickTask task, TaskPanel editor, string folder)
    {
        var header = (Grid)((StackPanel)editor.Card.Child).Children[0];
        Require(header.Cursor == Cursors.SizeAll && header.Children.OfType<Button>().All(button => button.Cursor == Cursors.Hand),
            "The title bar is a drag area while its buttons keep their own pointer");
        var before = editor.Position;
        var area = Glass.Screen(before).WorkingArea;
        var point = new ScreenPoint(area.Left + 49, area.Top + 67);
        editor.Move(point);
        point = editor.Position;
        bench.EditorMoved(editor, point);
        Require(before.X != point.X || before.Y != point.Y, "The editor can be relocated independently of its sphere");
        bench.ToggleVisibility();
        bench.ToggleVisibility();
        editor = Read<TaskPanel>(bench, "panel");
        Require(editor.Position.X == point.X && editor.Position.Y == point.Y, "F9 restores a temporarily moved editor in place");
        bench.DismissEditor();
        await Task.Delay(410);
        task.Orb.Tapped();
        await Task.Delay(295);
        var reopened = Read<TaskPanel>(bench, "panel");
        Require(!bench.RememberPanelPosition && reopened.Position.X == before.X && reopened.Position.Y == before.Y,
            "The editor reopens beside its orb by default");
        bench.ShowSettings();
        var settings = Read<SettingsDialog>(bench, "settingsDialog");
        Click(FindNamed<Button>(settings, "切换记住面板位置"));
        Require(bench.RememberPanelPosition && LayoutFile.ReadSettings(Path.Combine(folder, "设置.json")).RememberPanelPosition,
            "Remembering dragged panel positions can be enabled in settings");
        settings.Close();
        bench.DismissEditor();
        await Task.Delay(410);
        task.Orb.Tapped();
        await Task.Delay(215);
        reopened = Read<TaskPanel>(bench, "panel");
        Require(reopened.Position.X == point.X && reopened.Position.Y == point.Y, "The editor remembers its drag position when enabled");
        var file = Path.Combine(folder, "moved-panel.clicker.json");
        LayoutFile.Write(file, (SavedLayout)Invoke(bench, "CaptureLayout"));
        var saved = LayoutFile.Read(file).Jobs.First(entry => entry.Color == task.Color);
        Require(saved.EditorLeft == point.X && saved.EditorTop == point.Y, "The separate editor position is retained in the layout");
        bench.ChangeRememberPanelPosition(false);
        return reopened;
    }

    private static async Task CheckFullscreen(Workbench bench, TargetBinding target)
    {
        var foreground = Win.GetForegroundWindow();
        var task = Read<List<ClickTask>>(bench, "tasks")[0];
        var hwnd = target.Window;
        PostMessage(hwnd, 0x803a, new IntPtr(6), IntPtr.Zero);
        await Wait(() => Win.IsFullscreen(hwnd), 2400, "receiver in fullscreen borderless mode");
        var focused = await ActivateFixture(hwnd);
        task.Orb.Tapped();
        await Task.Delay(300);
        var editor = Read<TaskPanel>(bench, "panel");
        if (!focused) editor.ProtectFocus(true);
        Require(editor.FocusProtected && (Win.Style(editor.Hwnd) & Win.NoActivate) != 0 &&
            SendMessage(editor.Hwnd, 0x21, IntPtr.Zero, IntPtr.Zero) == new IntPtr(3),
            "Fullscreen controls deliver mouse events with MA_NOACTIVATE and the no-activate style");
        if (focused) Require(Win.GetForegroundWindow() == hwnd, "Opening the editor leaves the fullscreen fixture in the foreground");
        else Require(Win.GetForegroundWindow() == foreground || Win.GetForegroundWindow() == IntPtr.Zero,
            "The isolated desktop has no active game; native focus behavior was checked at the message boundary");
        Click(editor.LocateButton);
        await Task.Delay(320);
        Require(bench.LocatorVisible && !task.Target.HasAnchor, "A fullscreen window target does not move an unplaced crosshair to center");
        if (focused)
        {
            var marker = Read<Locator>(bench, "locator");
            var bounds = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            Require(Math.Abs(marker.Position.X + marker.Width * marker.Scale / 2 - (bounds.Left + bounds.Width / 2)) > 60,
                "Fullscreen crosshair remains beside its control");
        }
        bench.ToggleOverlay();
        Require(Read<TaskPanel>(bench, "panel") == null, "Overlay shortcut folds the current settings");
        bench.ToggleOverlay();
        if (focused)
        {
            var processPanel = Read<GlassWindow>(bench, "status");
            Require(processPanel != null && processPanel.FocusProtected && Win.GetForegroundWindow() == hwnd,
                "Overlay shortcut opens the output controls without dropping fullscreen focus");
        }
        bench.ToggleOverlay();
        PostMessage(hwnd, 0x803a, new IntPtr(7), IntPtr.Zero);
        await Wait(() => !Win.IsFullscreen(hwnd), 2300, "receiver returns to window mode");
        bench.Collapse();
        var hub = Read<GlassOrb>(bench, "hub");
        await Wait(() => hub.IsVisible && hub.IsHitTestVisible, 1600, "collector after fullscreen workflow");
    }

    private static async Task<bool> ActivateFixture(IntPtr window)
    {
        if (Win.GetForegroundWindow() == window) return true;
        if (!SetForegroundWindow(window)) return false;
        await Task.Delay(85);
        return Win.ForegroundTarget() == window;
    }

    private static async Task CheckRings(string folder)
    {
        var orb = new GlassOrb(Palette.Get(0), true);
        try
        {
            orb.SetProcesses(new[] { 0, 1, 2 });
            orb.Move(new ScreenPoint(30, 30));
            orb.Show();
            orb.UpdateLayout();
            for (var i = 0; i < 3; i++) orb.DisplayProcess(i, i == 1 ? "右键" : "K",
                " · " + (106 + i * 44) + " 次", "测试窗口", RunPhase.Active);
            await Task.Delay(125);
            var items = Read<List<OrbBadge>>(orb, "processBadges");
            var top = BadgePoint(items[0]);
            var right = BadgePoint(items[1]);
            var left = BadgePoint(items[2]);
            Require(top.Y < right.Y && right.X - left.X > 74 && orb.Width <= 114 &&
                Read<double>(items[0], "radius") - 28 - 8 <= 8,
                "Three narrower arc segments wrap around the same center");
            foreach (var item in items)
            {
                var hit = VisualTreeHelper.HitTest((Visual)orb.Content, BadgePoint(item));
                if (hit == null || hit.VisualHit != item) throw new InvalidOperationException("A process arc misses its hit area");
            }
            Results.Add("Each process arc is hittable on its actual curve");
            Render(Path.Combine(folder, "three-previews.png"), 238, 224, Place((FrameworkElement)orb.Content, 44, 37));
            for (var count = 2; count <= 12; count++)
            {
                orb.SetProcesses(Enumerable.Range(0, count).ToArray());
                orb.UpdateLayout();
                var inner = Read<double>(items[0], "radius");
                var second = count > 4 ? Read<double>(items[4], "radius") : 0;
                var third = count > 9 ? Read<double>(items[9], "radius") : 0;
                if (count > 4)
                    Require(Math.Abs(Read<double>(items[4], "angle") + Math.PI / 2) < .01 &&
                        second - inner >= 22, "The fifth task starts a spacious second ring at twelve o'clock");
                if (count > 9)
                    Require(Math.Abs(Read<double>(items[9], "angle") + Math.PI / 2) < .01 &&
                        third - second >= 22, "Existing layouts over nine jobs keep a usable third ring");
                for (var i = 0; i < count; i++)
                {
                    var radius = Read<double>(items[i], "radius");
                    var center = Read<Point>(items[i], "center");
                    if (center.X != orb.Width / 2 || center.Y != orb.Height / 2)
                        throw new InvalidOperationException("A process arc does not share the sphere's center");
                    var expected = i < 4 ? inner : i < 9 ? second : third;
                    if (Math.Abs(radius - expected) > .02)
                        throw new InvalidOperationException("Preview did not fill a ring before starting the next");
                    for (var j = 0; j < i; j++)
                        if (Read<Geometry>(items[i], "hitArea").FillContainsWithDetail(Read<Geometry>(items[j], "hitArea")) != IntersectionDetail.Empty)
                            throw new InvalidOperationException("Ring labels collide: " + count + " tasks at " + i + " and " + j);
                }
            }
            Results.Add("Layouts from two to twelve use four inner slots, five second-ring slots, and have no overlapping hit regions");
            orb.SetProcesses(Enumerable.Range(0, 9).ToArray());
            for (var i = 0; i < 9; i++)
                orb.DisplayProcess(i, i % 2 == 0 ? "Ctrl+Shift+F12" : "鼠标中键",
                    " · 999.9万", "测试窗口", RunPhase.Active);
            await Task.Delay(125);
            Render(Path.Combine(folder, "collector-nine.png"), 280, 256, Place((FrameworkElement)orb.Content, 53, 41));
            orb.SetProcesses(Enumerable.Range(0, 12).ToArray());
            for (var i = 0; i < 12; i++)
                orb.DisplayProcess(i, i % 2 == 0 ? "K" : "右键", " · " + (i * 34 + 5) + " 次", "测试窗口", RunPhase.Active);
            await Task.Delay(125);
            Render(Path.Combine(folder, "collector-twelve.png"), 278, 265, Place((FrameworkElement)orb.Content, 23, 17));
            var area = Glass.Screen(orb.Position).WorkingArea;
            orb.Move(new ScreenPoint(area.Right - 3, area.Bottom - 3));
            Win.Rectangle bounds;
            Require(Win.GetWindowRect(orb.Hwnd, out bounds) && bounds.Right <= area.Right && bounds.Bottom <= area.Bottom,
                "All three collector rings fit inside the screen when placed next to its edge");
            await CheckSingleOrb(folder);
        }
        finally { orb.Close(); }
    }

    private static Point BadgePoint(OrbBadge badge)
    {
        return (Point)Invoke(badge, "PointAt", Read<double>(badge, "angle"));
    }

    private static async Task CheckSingleOrb(string folder)
    {
        var orb = new GlassOrb(Palette.Get(1));
        try
        {
            orb.Move(new ScreenPoint(30, 30));
            orb.Show();
            orb.UpdateLayout();
            orb.Display("左键", " · 95 次", "朽木呓语", RunPhase.Active);
            await Task.Delay(100);
            var action = Read<OrbBadge>(orb, "badge");
            var caption = Read<Border>(orb, "caption");
            var center = Read<Point>(action, "center");
            Require(Math.Abs(center.Y * orb.Scale - orb.CenterOffset.Y) < 1 &&
                ((TextBlock)caption.Child).Text == "朽木呓语" && caption.Margin.Top > BadgePoint(action).Y,
                "A single orb wraps the output badge and places the window name horizontally underneath");
            Render(Path.Combine(folder, "single-orb.png"), 190, 151, Place((FrameworkElement)orb.Content, 15, 15));
        }
        finally { orb.Close(); }
    }

    private static async Task CheckRemoval(Workbench bench, TargetBinding target, string log, string folder)
    {
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        var first = tasks[0];
        var second = tasks[1];
        var hub = Read<GlassOrb>(bench, "hub");
        first.Action = "K"; first.Hold = "0"; first.Interval = "75"; first.Infinite = true;
        second.Action = "J"; second.Hold = "0"; second.Interval = "75"; second.Infinite = true;
        hub.Tapped();
        await Task.Delay(300);
        var rows = Read<IDictionary>(bench, "processRows");
        Click(Read<Button>(rows[first], "Toggle"));
        Click(Read<Button>(rows[second], "Toggle"));
        await Wait(() => first.Worker.State.Count >= 3 && second.Worker.State.Count >= 3, 1800, "two workers for removal");
        var before = first.Worker.State.Count;
        var deleteRow = ((Grid)Read<Button>(rows[second], "Toggle").Parent).Children.OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "删除这枚");
        Click(deleteRow);
        Require(tasks.Count == 1 && tasks[0] == first && first.Worker.State.Running && !second.Orb.IsVisible,
            "Process row deletes one running job and leaves the other one visible and active");
        await Wait(() => !second.Worker.State.Running && first.Worker.State.Count >= before + 3, 1600, "notified worker stop");
        var toast = Read<GlassWindow>(bench, "undoToast");
        Require(toast != null && toast.IsVisible, "Job removal shows an actionable Undo");
        var output = Read<GlassWindow>(bench, "status");
        var position = output.Position;
        output.Move(new ScreenPoint(position.X - 55, position.Y + 31));
        await Wait(() => toast.Position.X == output.Position.X, 650, "aligned undo while moving the process window");
        Win.Rectangle undoFrame, outputFrame;
        Require(Win.GetWindowRect(toast.Hwnd, out undoFrame) && Win.GetWindowRect(output.Hwnd, out outputFrame) &&
            undoFrame.Left == outputFrame.Left && undoFrame.Right == outputFrame.Right,
            "Undo shares both horizontal edges with the moved process panel");
        Render(Path.Combine(folder, "aligned-undo.png"), 361, (int)(output.Height + 93),
            Place((FrameworkElement)toast.Content, 17, 15), Place((FrameworkElement)output.Content, 17, 72));
        Click(FindButton(toast, "撤销"));
        Require(tasks.Count == 2 && tasks[1] == second && !second.Worker.State.Running && first.Worker.State.Running &&
            Read<GlassWindow>(bench, "status") != null, "Undo keeps the process panel open and restores the deleted group idle");
        Invoke(bench, "ToggleAll");
        await Wait(() => !first.Worker.State.Running, 1500, "stop fixture groups");

        second.Orb.Tapped();
        await Task.Delay(285);
        var editor = Read<TaskPanel>(bench, "panel");
        Invoke(editor, "BeginBinding");
        Require(Read<bool>(editor, "binding") && Mouse.Captured != editor, "Binding listens locally without trapping the rest of the panel");
        Click(FindButton(editor, "删除这枚"));
        Require(tasks.Count == 1 && tasks[0] == first && Read<TaskPanel>(bench, "panel") == null && !second.Orb.IsVisible,
            "The editor's visible delete action works while binding is open");
        await Task.Delay(210);
        Require(!Read<bool>(bench, "keySuspended"), "Closing the binding editor releases the shortcut suspension");

        first.Action = "左键"; first.Hold = "6000";
        first.Orb.Tapped();
        var old = Read<TaskPanel>(bench, "panel");
        var existingLines = ReadLog(log).Length;
        bench.StartOne(first);
        Require(Read<TaskPanel>(bench, "panel") == old, "Starting from the editor keeps the stop control in place");
        await Wait(() => ReadLog(log).Skip(existingLines).Any(row => row.StartsWith("513 ")), 1600, "mouse hold before deleting final task");
        Click(FindButton(old, "删除这枚"));
        await Wait(() => !first.Worker.State.Running && ReadLog(log).Skip(existingLines).Any(row => row.StartsWith("514 ")),
            1600, "mouse release after removal");
        Require(tasks.Count == 0 && hub.IsVisible && !first.Orb.IsVisible && Read<GlassWindow>(bench, "status") == null,
            "The last held job releases its button and leaves the add orb");
        var emptyLayout = Path.Combine(folder, "empty.clicker.json");
        LayoutFile.Write(emptyLayout, (SavedLayout)Invoke(bench, "CaptureLayout"));
        Require(LayoutFile.Read(emptyLayout).Jobs.Count == 0, "A saved empty layout reopens without resurrecting the deleted job");

        toast = Read<GlassWindow>(bench, "undoToast");
        Require(toast != null && toast.IsVisible, "Deleting the final job keeps Undo available");
        var workArea = System.Windows.Forms.Screen.FromHandle(hub.Hwnd).WorkingArea;
        var centerPosition = new ScreenPoint(workArea.Left + workArea.Width / 2, workArea.Top + workArea.Height / 2);
        hub.Move(centerPosition);
        await Wait(() => Math.Abs(toast.Position.X + toast.Width * toast.Scale / 2 - hub.Position.X - hub.CenterOffset.X) <= 1,
            650, "centered undo after moving the add orb");
        Require(Win.GetWindowRect(toast.Hwnd, out undoFrame) && undoFrame.Bottom < hub.Position.Y &&
            Math.Abs((undoFrame.Left + undoFrame.Right) / 2 - hub.Position.X - hub.CenterOffset.X) <= 1,
            "Undo stays centered above the add orb when it moves");
        var glow = Read<System.Windows.Shapes.Path>(hub, "addGlow");
        Require(glow.Visibility == Visibility.Visible && (!SystemParameters.ClientAreaAnimation || glow.HasAnimatedProperties),
            "The visible add orb has a colored glow and follows the system animation preference");
        await Task.Delay(270);
        const int previewWidth = 300;
        Render(Path.Combine(folder, "empty.png"), previewWidth, 206,
            Place((FrameworkElement)hub.Content, (previewWidth - hub.Width) / 2, 72),
            Place((FrameworkElement)toast.Content, (previewWidth - toast.Width) / 2, 12));
        hub.Tapped();
        var added = tasks.Single();
        Require(Read<TaskPanel>(bench, "panel").Task == added && !hub.IsVisible && added.Target == null,
            "The add orb opens exactly one fresh editor");
        bench.DismissEditor();
        await Task.Delay(250);
        var menuDelete = added.Orb.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "删除这枚");
        menuDelete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(tasks.Count == 0 && hub.IsVisible, "The last folded job is also removable from its context menu");
    }

    private static Button FindButton(DependencyObject root, string label)
    {
        if (root is Button && Equals(((Button)root).Content, label)) return (Button)root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var found = FindButton(child, label);
            if (found != null) return found;
        }
        return null;
    }

    private static T FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T && AutomationProperties.GetName(root) == name) return (T)root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var found = FindNamed<T>(child, name);
            if (found != null) return found;
        }
        return null;
    }

    private static async Task CheckConfigurationSwitch(Workbench bench, TargetBinding target, string folder)
    {
        var profiles = Path.Combine(folder, "配置");
        Directory.CreateDirectory(profiles);
        Func<int, string, SavedJob> job = (color, action) => new SavedJob
        {
            Action = action, Color = color, Interval = 90, Count = 10, Infinite = true,
            Left = 280 + 160 * color, Top = 270, Target = target.Export()
        };
        var first = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob> { job(0, "K") } };
        var second = new SavedLayout { Version = 1, Shortcut = "Ctrl+Alt+F6", Jobs = new List<SavedJob>
            { job(0, "K"), job(1, "J"), job(2, "R") } };
        LayoutFile.Write(Path.Combine(profiles, "快速测试.clicker.json"), first);
        LayoutFile.Write(Path.Combine(profiles, "分组测试.clicker.json"), second);

        Action<string> select = name =>
        {
            bench.ShowSettings();
            var settings = Read<SettingsDialog>(bench, "settingsDialog");
            Click(FindButton(settings, "切换配置"));
            var picker = Read<ProfileDialog>(bench, "profileBrowser");
            var list = FindNamed<ListBox>(picker, "已保存的配置");
            Require(list.Items.Contains(name), "The configuration picker shows " + name);
            list.SelectedItem = name;
            Click(FindNamed<Button>(picker, "切换到所选配置"));
            var preview = Read<ProfileTaskWindow>(bench, "profileTaskWindow");
            if (preview != null)
            {
                Require(bench.HasRunningJobs && Read<Grid>(preview, "confirmActions").IsVisible,
                    "The ordinary switch command asks for confirmation while existing output is still running");
                Click(FindButton(preview, "确认切换"));
            }
        };
        select("快速测试");
        var tasks = Read<List<ClickTask>>(bench, "tasks");
        Require(bench.CurrentProfileName == "快速测试" && tasks.Count == 1, "Selecting the first named configuration applies it");
        var previous = tasks[0];
        previous.ContinuousHold = true;
        bench.StartOne(previous);
        await Wait(() => previous.Worker.State.Holding, 1600, "hold a key before switching configurations");
        select("分组测试");
        await Wait(() => !previous.Worker.State.HasSession, 1200, "configuration switch releases old output");
        Require(bench.CurrentProfileName == "分组测试" && tasks.Count == 3 && !bench.HasRunningJobs,
            "Switching stops the earlier output and loads the chosen configuration idle");

        var green = tasks[2];
        bench.StartOne(green);
        await Wait(() => green.OutputActive, 1500, "green task starts output");
        Invoke(bench, "RefreshLabels");
        var hub = Read<GlassOrb>(bench, "hub");
        var badges = Read<List<OrbBadge>>(hub, "processBadges");
        Require(Read<Pen>(badges[0], "outputRim") == null && Read<Pen>(badges[1], "outputRim") == null &&
            ((SolidColorBrush)Read<Pen>(badges[2], "outputRim").Brush).Color == Palette.Get(2).Rim &&
            Read<System.Windows.Shapes.Ellipse>(hub, "statusLight") == null,
            "A real running green task lights only its own R arc in the collapsed collector");
        Render(Path.Combine(folder, "live-green-arc.png"), 160, 160, Place((FrameworkElement)hub.Content, 18, 18));
        bench.StopOne(green);
        await Wait(() => !green.Worker.State.HasSession, 1100, "green output ends");

        hub.Tapped();
        await Wait(() => Read<GlassWindow>(bench, "status") != null, 900, "open the output panel before saving the session");
        var currentPath = Path.Combine(folder, "当前配置.clicker.json");
        LayoutFile.Write(currentPath, (SavedLayout)Invoke(bench, "CaptureSessionLayout"));
        var restored = LayoutFile.Read(currentPath);
        Require(restored.ProfileName == "分组测试" && restored.View.Expanded && restored.View.OutputOpen,
            "The session records the current configuration and open view");
        Require((string)Invoke(bench, "StartupLayout", new object[] { null }) == currentPath, "Startup looks up the saved layout by default");
        bench.ChangeRestoreLayoutOnStart(false);
        Require(Invoke(bench, "StartupLayout", new object[] { null }) == null &&
            (string)Invoke(bench, "StartupLayout", currentPath) == currentPath, "Disabled restoration respects an explicit launch configuration");
        bench.ChangeRestoreLayoutOnStart(true);
        Invoke(bench, "LoadLayout", restored, true);
        Require(Read<GlassWindow>(bench, "status") != null && bench.CurrentProfileName == "分组测试" && !bench.HasRunningJobs,
            "Restoring a session reopens its views with every output idle");

        var external = Path.Combine(folder, "分组测试.clicker.json");
        LayoutFile.Write(external, first);
        Invoke(bench, "LoadConfiguration", null, external);
        Require(bench.CurrentProfileName == "分组测试 (2)" &&
            LayoutFile.Read(Path.Combine(profiles, "分组测试.clicker.json")).Jobs.Count == 3 &&
            LayoutFile.Read(Path.Combine(profiles, "分组测试 (2).clicker.json")).Jobs.Count == 1,
            "Import keeps existing profiles and adds a separately selectable configuration");
    }

    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

    private static void PreviewSettings(TaskPanel editor, SettingsDialog settings, Workbench bench, string folder)
    {
        var keyMode = typeof(Workbench).GetField("overlayModifiers", Members);
        var oldMode = keyMode.GetValue(bench);
        var shortcut = Read<Button>(editor, "shortcut");
        var oldShortcut = shortcut.Content;
        var oldTarget = editor.Task.Target;
        try
        {
            keyMode.SetValue(bench, 0);
            editor.Task.Target = null;
            editor.Refresh();
            shortcut.Content = AppSettings.DefaultShortcut;
            editor.UpdateLayout();
            settings.UpdateLayout();
            Render(Path.Combine(folder, "interface-review.png"), 810, 560, Place(editor.Card, 25, 24),
                Place((FrameworkElement)settings.Content, 415, 24));
            Render(Path.Combine(folder, "readme-current.png"), 410, 420, Place(editor.Card, 25, 22));
        }
        finally
        {
            keyMode.SetValue(bench, oldMode);
            editor.Task.Target = oldTarget;
            editor.Refresh();
            shortcut.Content = oldShortcut;
        }
    }

    private sealed class Sample
    {
        public FrameworkElement Visual;
        public Point Position;
    }

    private static Sample Place(FrameworkElement value, double x, double y)
    {
        return new Sample { Visual = value, Position = new Point(x, y) };
    }

    private static void CheckButtonRow(Window dialog, params string[] captions)
    {
        CheckButtonRow(dialog, dialog, captions);
    }

    private static void CheckButtonRow(Window dialog, DependencyObject scope, params string[] captions)
    {
        CheckButtonRow(dialog, captions.Select(caption => FindButton(scope, caption)).ToArray());
    }

    private static void CheckButtonRow(Window dialog, FrameworkElement[] buttons)
    {
        dialog.UpdateLayout();
        var row = (Grid)buttons[0].Parent;
        var slots = buttons.Select(button => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(button)).ToArray();
        var gaps = slots.Skip(1).Select((slot, index) => slot.Left - slots[index].Right).ToArray();
        var card = (FrameworkElement)dialog.Content;
        var rendered = row.TransformToAncestor(card).TransformBounds(new Rect(row.RenderSize));
        Require(buttons.All(button => button.Parent == row && Math.Abs(button.ActualWidth - buttons[0].ActualWidth) <= 1 &&
            Math.Abs(button.ActualHeight - buttons[0].ActualHeight) <= 1 && button.ActualHeight >= 27 && button.ActualWidth >= 35) &&
            gaps.All(gap => gap >= 4 && Math.Abs(gap - gaps[0]) <= 1) &&
            Math.Abs(slots[0].Left - (row.ActualWidth - slots.Last().Right)) <= 1 &&
            rendered.Top >= 0 && rendered.Bottom <= card.ActualHeight - 12,
            "Matched controls use equal hit areas, even gaps and balanced edges in " + dialog.Title);
    }

    private static void RenderDialog(string folder, string file, Window dialog, double scale = 1)
    {
        dialog.UpdateLayout();
        var card = (FrameworkElement)dialog.Content;
        var width = (int)Math.Ceiling(card.ActualWidth) + 26;
        var height = (int)Math.Ceiling(card.ActualHeight) + 26;
        RenderAt(Path.Combine(folder, file), width, height, scale, Place(card, 13, 13));
    }

    private static void Render(string path, int width, int height, params Sample[] samples)
    {
        RenderAt(path, width, height, 1, samples);
    }

    private static void RenderAt(string path, int width, int height, double scale, params Sample[] samples)
    {
        var scenario = new DrawingVisual();
        using (var drawing = scenario.RenderOpen())
        {
            drawing.DrawRectangle(new LinearGradientBrush(Glass.Color("#A8B5CD"), Glass.Color("#E2EEE9"), 25),
                null, new Rect(0, 0, width, height));
            foreach (var sample in samples)
            {
                var size = new Size(sample.Visual.ActualWidth, sample.Visual.ActualHeight);
                var brush = new VisualBrush(sample.Visual) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(new Point(), size) };
                drawing.DrawRectangle(brush, null, new Rect(sample.Position, size));
            }
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(scenario);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) png.Save(file);
    }

    private static async Task Wait(Func<bool> condition, int timeout, string label)
    {
        var wait = Stopwatch.StartNew();
        while (!condition() && wait.ElapsedMilliseconds < timeout) await Task.Delay(30);
        if (!condition()) throw new InvalidOperationException("Timed out: " + label);
    }

    private static void Require(bool result, string label)
    {
        if (!result) throw new InvalidOperationException(label);
        Results.Add(label);
    }

    private static object Invoke(object target, string method, params object[] arguments)
    {
        return target.GetType().GetMethod(method, Members).Invoke(target, arguments);
    }

    private static T Read<T>(object target, string field)
    {
        return (T)target.GetType().GetField(field, Members).GetValue(target);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendTextMessage(IntPtr window, uint message, IntPtr wParam, string lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
