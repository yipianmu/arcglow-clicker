using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using GlassClicker;
using Win = GlassClicker.Windows;

internal static class EngineCheck
{
    private const uint Order = 0x803a;
    private static readonly List<string> Checks = new List<string>();

    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "receiver")
        {
            Application.EnableVisualStyles();
            Application.Run(new Receiver(args[1], args[2]));
            return 0;
        }
        var folder = args[0];
        Directory.CreateDirectory(folder);
        try
        {
            if (args.Length > 1 && args[1] == "soak")
                Soak(folder, args.Length == 3 ? Int32.Parse(args[2]) : 35000);
            else
            {
                Check(folder);
                CheckNewActions(folder);
                CheckGestures(folder);
                CheckTextAndLoops(folder);
                CheckLiveSchedule(folder);
                CheckStopAfterRound(folder);
                CheckWaitStrategies();
                CheckContinuousHoldWait(folder);
                CheckInputContention(folder);
                CheckFailedRelease(folder);
                CheckDispatchTiming(folder);
                CheckSenderKeyboardCache(folder);
                CheckReceiverProbeCache(folder);
                CheckForegroundNotifications(folder);
                CheckForegroundWaitLoad(folder);
                CheckRecovery(folder);
                CheckWindowReconstruction(folder);
                CheckLearnedReceivers(folder);
                CheckAuthoredActionSource(folder);
                CheckRunJournal(folder);
                CheckProfileSelection(folder);
                CheckGroupProfiles(folder);
                CheckRepeatClickDetector();
                CheckRepeatCaptureRetry();
                CheckRepeatCooldowns();
            }
        }
        catch (Exception e) { Checks.Add(e.ToString()); }
        File.WriteAllLines(Path.Combine(folder, "result.txt"), Checks);
        var expected = args.Length > 1 && args[1] == "soak" ? 1 : 197;
        return Checks.Count == expected && Checks.All(row => !row.StartsWith("System.")) ? 0 : 1;
    }

    private static void Check(string folder)
    {
        using (var first = Make(folder, "first", "Glass receiver A"))
        {
            var binding = TargetBinding.Create(first.Handle);
            Require(binding != null, "test target can be selected");
            var file = Path.Combine(folder, "replay.clicker.json");
            var layout = new SavedLayout { Version = 1, Shortcut = "Alt+F7", HubLeft = 34, HubTop = 55,
                Jobs = new List<SavedJob> { new SavedJob { Action = "Ctrl+左键；75ms K", Count = 3, Interval = 430, Delay = 700,
                    Color = 2, Left = 740, Top = 340, Infinite = false, Target = binding.Export() } } };
            LayoutFile.Write(file, layout);
            layout.Jobs[0].Count = 5;
            LayoutFile.Write(file, layout);
            var restored = LayoutFile.Read(file);
            var data = restored.Jobs[0];
            Require(restored.Shortcut == "Alt+F7" && restored.HubLeft == 34 && data.Count == 5 && data.Action == "Ctrl+左键；75ms K" &&
                data.Interval == 430 && data.Delay == 700 && data.Color == 2 && !data.Infinite && data.Left == 740 &&
                TargetBinding.Restore(data.Target).Window == first.Handle, "configuration round-trip restored target, action sequence, timing, count and hotkey");
            var worker = new RepeatWorker();
            Start(worker, binding, "Ctrl+Shift+K", 32, 0, 3);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 3000), "finite run did not complete");
            var rows = first.Read();
            Require(rows.Length == 18 && rows[0].StartsWith("256 17 ") && rows[2].StartsWith("256 75 ") &&
                rows[3].StartsWith("257 75 ") && rows[5].StartsWith("257 17 "), "finite keyboard chord delivered in down/up order");

            first.Command(2);
            Require(Wait(() => Win.IsIconic(first.Handle), 2000), "fixture minimized");
            var before = first.Read().Length;
            Start(worker, binding, "K", 33, 0, 0);
            Require(Wait(() => worker.State.Count >= 10, 2400) && first.Read().Length >= before + 20, "minimized window received keyboard input");
            var clicks = new RepeatWorker();
            Start(clicks, binding, "右键", 50, 0, 2);
            Require(Wait(() => clicks.State.Phase == RunPhase.Complete, 1800) && first.Read().Count(row => row.StartsWith("516 2 ")) == 2,
                "minimized window received right clicks at its saved client coordinates");

            first.Command(3);
            Require(Wait(() => !Win.IsWindowVisible(first.Handle), 2000), "fixture hidden");
            var prior = worker.State.Count;
            Require(Wait(() => worker.State.Count >= prior + 12, 2400), "hidden window received keyboard input");
            Start(clicks, binding, "左键", 60, 0, 2);
            Require(Wait(() => clicks.State.Phase == RunPhase.Complete, 1800) && first.Read().Count(row => row.StartsWith("513 1 ")) == 2,
                "hidden window received left clicks at its saved client coordinates");

            first.Command(4);
            Require(Wait(() => worker.State.Phase == RunPhase.Waiting, 2000), "unresponsive window entered retry state");
            prior = worker.State.Count;
            Thread.Sleep(260);
            Require(worker.State.Count == prior, "hung input queue was not flooded");
            Require(Wait(() => worker.State.Count >= prior + 8, 4600), "infinite run recovered after the target responded");

            first.Command(15);
            Require(Wait(() => first.Read().Any(row => row.StartsWith("ready ")), 1800), "fixture short window stall finished");
            Require(Wait(() => first.Read().SkipWhile(row => !row.StartsWith("ready ")).Any(row => row.StartsWith("256 75 ")), 280),
                "Keyboard repetition resumes within 300 ms of a short window stall");

            first.Close();
            Require(Wait(() => worker.State.Phase == RunPhase.Waiting, 2500), "closed target stayed armed and waited");
            before = (int)worker.State.Count;
            using (var restarted = Make(folder, "restart", "Glass receiver A"))
            {
                Require(Wait(() => worker.State.Count >= before + 12, 4500) && restarted.Read().Length >= 24,
                    "same unique window resumed after a full target process restart");
                worker.Stop();
                Require(Wait(() => !worker.State.Running, 1200), "stop responded");

                var mouse = new RepeatWorker();
                var delayed = new RepeatWorker();
                var shared = Stopwatch.GetTimestamp();
                var mouseBinding = TargetBinding.Create(restarted.Handle);
                mouse.Start(mouseBinding, ActionSequence.Parse("Ctrl+左键；75ms J"), 90, 0, 3, shared);
                delayed.Start(mouseBinding, ActionSequence.Parse("F6"), 40, 380, 2, shared);
                Require(Wait(() => mouse.State.Phase == RunPhase.Complete && delayed.State.Phase == RunPhase.Complete, 3300), "group timed tasks completed");
                var log = restarted.Read();
                Require(log.Count(row => row.StartsWith("513 9 ")) == 3 && log.Count(row => row.StartsWith("514 8 ")) == 3 &&
                    log.Count(row => row.StartsWith("256 74 ")) == 3 && log.Count(row => row.StartsWith("256 117 ")) == 2,
                    "mouse modifier messages, recorded steps and staggered action all arrived");
                CheckAdvancedTiming(restarted, mouseBinding);
            }
        }
        using (var first = Make(folder, "same-1", "Identical test target"))
        using (var other = Make(folder, "same-2", "Identical test target"))
        {
            var binding = TargetBinding.Create(first.Handle);
            var worker = new RepeatWorker();
            Start(worker, binding, "K", 30, 0, 0);
            if (!Wait(() => worker.State.Count >= 4, 1600)) throw new InvalidOperationException("ambiguous-source fixture did not start");
            first.Close();
            Thread.Sleep(1230);
            var noWrongTarget = other.Read().Length == 0 && worker.State.Phase == RunPhase.Waiting;
            worker.Stop();
            Require(noWrongTarget, "an identically named sibling did not receive stray input");
        }
        CheckLiveTiming(folder);
    }

    private static void CheckLiveTiming(string folder)
    {
        using (var receiver = Make(folder, "cadence", "Repeat cadence receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var worker = new RepeatWorker();
            Start(worker, target, "L", 60, 0, 0);
            Require(Wait(() => worker.State.Count >= 9, 1800), "fixture 60 ms keyboard cadence");
            var first = receiver.Read().Take(18).Select(PacketTime).ToArray();
            Require(first.Length == 18 && first.Where((time, i) => i % 2 == 1)
                .Select((time, i) => Milliseconds(time - first[2 * i])).OrderBy(time => time).ElementAt(4) >= 25,
                "Automatic presses at 60 ms leave a readable down phase and release each key");

            var at = worker.State.Count;
            worker.SwitchInterval(24);
            Require(Wait(() => worker.State.Count >= at + 15, 1600), "fixture live interval change");
            worker.Stop();
            worker.WaitForStop(1000);
            receiver.Drain();
            var downs = receiver.Read().Where(row => row.StartsWith("256 76 ")).Select(PacketTime).ToArray();
            var tail = downs.Skip(downs.Length - 12).ToArray();
            var gaps = tail.Skip(1).Select((time, i) => Milliseconds(time - tail[i])).ToArray();
            Require(gaps.Length == 11 && gaps.Average() >= 21 && gaps.Average() < 37 && gaps.Count(gap => gap < 19) <= 1 &&
                receiver.Read().Count(row => row.StartsWith("257 76 ")) == downs.Length,
                "A running keyboard task changes from 60 ms to 24 ms without losing count, bunching key presses or leaving a held key");

            var before = receiver.Read().Length;
            if (!worker.Start(target, ActionSequence.Parse("L"), 60, 0, 0, Stopwatch.GetTimestamp(), 0, true))
                throw new InvalidOperationException("Continuous switch fixture did not start.");
            Require(Wait(() => worker.State.Holding, 1000), "fixture held L");
            worker.SwitchAction(ActionSequence.Parse("J"));
            Require(Wait(() => receiver.Read().Skip(before).Any(row => row.StartsWith("256 74 ")), 1000), "fixture held J");
            worker.Stop();
            worker.WaitForStop(1000);
            receiver.Drain();
            var changes = receiver.Read().Skip(before).Select(row => String.Join(" ", row.Split(' ').Take(2))).ToArray();
            Require(changes.SequenceEqual(new[] { "256 76", "257 76", "256 74", "257 74" }),
                "Changing a held key releases the old key before pressing the replacement");
        }
    }

    private static void CheckNewActions(string folder)
    {
        var translated = ActionSequence.Parse("0.075秒 Ctrl＋K\r\n等待 125.25ms；\nPgDn ×2");
        Require(translated.Steps.Length == 4 && translated.Steps[0].Delay == 75 &&
            translated.Steps[1].IsWait && translated.Steps[1].Delay == 125.25m &&
            ActionSequence.Parse(translated.Text).Text == translated.Text && !ActionSequence.Parse("滚轮上").CanHold,
            "Multiline action text, translated keys, fractional waits and canonical round-trip agree");
        Require(GlassClicker.Windows.IdleDuration(UInt32.MaxValue - 9, 5) == 15 &&
            GlassClicker.Windows.IdleDuration(90, 80) == 0 &&
            WindowSender.PostFailure(1816) == ClickOutcome.Busy &&
            WindowSender.PostFailure(1400) == ClickOutcome.LostPoint && WindowSender.PostFailure(5) == ClickOutcome.Blocked,
            "Idle tick rollover and Windows delivery failures map to their distinct conditions");

        using (var receiver = Make(folder, "pointer-inputs", "Repeat cadence receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var worker = new RepeatWorker();
            ScreenPoint screen;
            Require(target.ScreenAnchor(out screen), "fixture has a screen coordinate");
            Start(worker, target, "侧键1；侧键2；右Ctrl+滚轮上；滚轮下；滚轮左；滚轮右 [滚动 3格]", 40, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 1700), "fixture pointer inputs complete");
            receiver.Drain();
            var rows = receiver.Read();
            var position = (screen.Y << 16) | (screen.X & 65535);
            Require(rows.Count(row => row.StartsWith("523 65568 ")) == 1 &&
                rows.Count(row => row.StartsWith("524 65536 ")) == 1 &&
                rows.Count(row => row.StartsWith("523 131136 ")) == 1 &&
                rows.Count(row => row.StartsWith("524 131072 ")) == 1 &&
                rows.Count(row => row.StartsWith("522 " + ((120 << 16) | 8) + " " + position + " ")) == 1 &&
                rows.Count(row => row.StartsWith("522 " + (-120 << 16) + " " + position + " ")) == 1 &&
                rows.Count(row => row.StartsWith("526 " + (-120 << 16) + " " + position + " ")) == 1 &&
                rows.Count(row => row.StartsWith("526 " + (360 << 16) + " " + position + " ")) == 1 &&
                rows.Count(row => row.StartsWith("256 163 ")) == 1 && rows.Count(row => row.StartsWith("257 163 ")) == 1,
                "Both X buttons balance down and up and each wheel direction carries the correct signed delta and screen point");

            var offset = rows.Length;
            var begin = Stopwatch.GetTimestamp();
            Start(worker, target, "100ms K；等待 110ms；20.5ms J", 45, 0, 2);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 2200), "fixture explicit waits complete");
            receiver.Drain();
            var keys = receiver.Read().Skip(offset).Where(row => row.StartsWith("256 ")).ToArray();
            Require(keys.Length == 4 && keys[0].StartsWith("256 75 ") && keys[1].StartsWith("256 74 ") &&
                Milliseconds(PacketTime(keys[0]) - begin) >= 90 &&
                Milliseconds(PacketTime(keys[1]) - PacketTime(keys[0])) >= 123 &&
                Milliseconds(PacketTime(keys[2]) - PacketTime(keys[1])) >= 120,
                "Leading delays recur each round, and a wait-only step emits no key messages");

            offset = receiver.Read().Length;
            Require(worker.Start(target, ActionSequence.Parse("K"), 35, 0, 1, Stopwatch.GetTimestamp(), foregroundOnly: true),
                "fixture foreground-only start");
            Require(Wait(() => worker.State.Detail == "等目标切到前台", 800) && receiver.Read().Length == offset,
                "Foreground-only task waits without sending to the inactive fixture");
            worker.SwitchWindowSafety(false, 0);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 800) &&
                receiver.Read().Skip(offset).Count(row => row.StartsWith("256 75 ")) == 1,
                "Removing the foreground limit during a run wakes the waiting task immediately");

            offset = receiver.Read().Length;
            GlassClicker.Windows.Rectangle client;
            Require(GlassClicker.Windows.GetClientRect(receiver.Handle, out client), "fixture has a known client size");
            Start(worker, target, "左键 ＠２５％，５０％ ［按住 110.5ms］；右键 @75%,25px", 35, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 900), "fixture anchored steps complete");
            receiver.Drain();
            var clicks = receiver.Read().Skip(offset).ToArray();
            var left = (client.Height / 2 << 16) | client.Width / 4;
            var right = (25 << 16) | (client.Width * 3 / 4);
            Require(clicks.Length == 4 && clicks[0].StartsWith("513 1 " + left + " ") &&
                clicks[2].StartsWith("516 2 " + right + " ") &&
                Milliseconds(PacketTime(clicks[1]) - PacketTime(clicks[0])) >= 106,
                "A sequence mixes relative and fixed client positions and uses an explicit fractional hold");

            Require(worker.Start(target, ActionSequence.Parse("K"), 35, 0, 0, Stopwatch.GetTimestamp(), lostWindowSeconds: 1),
                "fixture loss timeout start");
            Require(Wait(() => worker.State.Count >= 2, 800), "fixture sends before loss");
            receiver.Close();
            Require(Wait(() => worker.State.Phase == RunPhase.Stopped, 1900) && worker.State.Detail == "目标失联，已停止",
                "Lost-window timeout stops the job and provides a distinct reason");
            var history = worker.DiagnosticSnapshot();
            Require(history.Length >= 4 && history[0].EndedAt > history[0].StartedAt && history[0].Lost > 0 &&
                history[0].Steps >= 2 && history[0].Detail == "目标失联，已停止" &&
                history[2].Background > 0, "Run diagnostics preserve stopped causes, accepted steps and independent retry classes");
            Require(history[0].End == RunEnd.TargetLost && RunReport.IsIncident(history[0]) &&
                history[2].Background > 0 && !RunReport.IsIncident(history[2]),
                "Terminal target loss is an incident while intentional foreground waiting is not");
        }
    }

    private static void CheckRunJournal(string folder)
    {
        using (var receiver = Make(folder, "journal", "Left receiver"))
        using (var replacement = Make(folder, "journal-second", "Right receiver"))
        {
            var journal = new RunJournal();
            var worker = new RepeatWorker();
            var target = TargetBinding.Create(receiver.Handle);
            var another = TargetBinding.Create(replacement.Handle);
            var action = ActionSequence.Parse("K");
            var first = journal.Create(7, "Private task label", "Private profile label", RunSource.Task, 23.5m, 75, 0, worker);
            Require(worker.Start(target, action, 23.5, 75, 0, Stopwatch.GetTimestamp(), onCompleted: first.Finish),
                "fixture journal run started");
            journal.Track(first);
            Require(Wait(() => worker.State.Count >= 2, 900), "fixture journal run delivered actual keys");
            worker.SetManualPause(true);
            Require(Wait(() => worker.State.Phase == RunPhase.Paused, 800), "fixture journal run paused");
            Thread.Sleep(100);
            var paused = first.Read();
            Require(paused.Pauses == 1 && paused.PausedSince != 0 && RunReport.PauseTime(paused, Stopwatch.GetTimestamp()) >= 90 &&
                paused.EndedAt == 0 && RunReport.Status(paused) == "已暂停",
                "Live diagnostic pause time grows on the same unfinished run");
            worker.SetManualPause(false);
            Require(worker.SwitchWindow(another), "fixture journal target changes");
            worker.SwitchAction(ActionSequence.Parse("J"));
            Require(Wait(() => replacement.Read().Any(line => line.StartsWith("256 74 ")), 950),
                "fixture changed action arrives at the replacement window");
            worker.Stop(RunEnd.Group);
            worker.Stop(RunEnd.Emergency);
            Require(Wait(() => first.IsComplete, 950), "fixture journal final publication");
            worker.WaitForStop(800);
            var finished = first.Read();
            Require(finished.End == RunEnd.Group && finished.Phase == RunPhase.Stopped,
                "A second cancellation does not replace the recorded cause of the first stop");
            Require(finished.Pauses == 1 && RunReport.PauseTime(finished, Stopwatch.GetTimestamp()) >= 90 &&
                finished.PausedSince == 0 && finished.EndedAt > finished.StartedAt,
                "Completed records retain completed pause time without counting further time");
            Require(finished.ActionChanges == 1 && finished.TargetChanges == 1 &&
                RunReport.FirstOutput(finished).GetValueOrDefault() >= 70,
                "The journal records effective hot edits and time from start to first actual output");
            var second = journal.Create(7, "Private task label", null, RunSource.OneShot, 23.5m, 0, 1, worker);
            Require(worker.Start(target, action, 23.5, 0, 1, Stopwatch.GetTimestamp(), onCompleted: second.Finish),
                "fixture reusing journal worker");
            journal.Track(second);
            Require(Wait(() => second.IsComplete, 800), "fixture new one-shot result");
            Require(journal.Snapshot().SequenceEqual(new[] { second, first }) && first.Read().End == RunEnd.Group &&
                second.Read().End == RunEnd.CountReached && second.IsTrial,
                "Starting the same worker again leaves its older receipt intact and newest records come first");
            var readings = journal.Snapshot().Select(entry => new RunReading(entry, Stopwatch.GetTimestamp())).ToArray();
            var csv = RunReport.Csv(readings).TrimEnd().Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            var columns = csv[0].Split(',');
            var fields = csv[1].Split(',');
            Require(csv.Length == 3 && columns.Length == fields.Length && fields[Array.IndexOf(columns, "end_reason")] == "CountReached" &&
                fields[Array.IndexOf(columns, "interval_ms")] == "23.5" &&
                DateTimeOffset.Parse(fields[Array.IndexOf(columns, "ended_at")]) >= second.Start &&
                !String.Join(" ", csv).Contains("Private") && !RunReport.Text(readings).Contains("Private"),
                "CSV exports stable columns and timestamps without task names, profile names or raw input");
        }

        var retention = new RunJournal();
        var placeholder = new RepeatWorker();
        var current = retention.Create(8, null, null, RunSource.Task, 45, 0, 0, placeholder);
        retention.Track(current);
        for (var index = 0; index < RunJournal.Capacity + 10; index++)
        {
            var archived = retention.Create(10, null, null, RunSource.Task, 45, 0, 1, placeholder);
            archived.Finish(new RunDiagnostics { EndedAt = 2, End = RunEnd.CountReached });
            retention.Track(archived);
        }
        var kept = retention.Snapshot();
        Require(kept.Length == RunJournal.Capacity && kept.Last() == current && kept[0].Id > kept[1].Id && !kept.Any(row => row.Id == 2),
            "The bounded journal evicts the oldest finished record and keeps ongoing runs");
        Require(retention.ClearCompleted() == RunJournal.Capacity - 1 && retention.Snapshot().SequenceEqual(new[] { current }),
            "Clearing history preserves unfinished records at the time of confirmation");
        var newest = retention.Create(11, null, null, RunSource.Task, 45, 0, 1, placeholder);
        newest.Finish(new RunDiagnostics { EndedAt = 2, End = RunEnd.CountReached });
        retention.Track(newest);
        var revised = 0;
        retention.Changed += () => revised++;
        Require(retention.CanUndoClear && retention.UndoClear() == RunJournal.Capacity - 2 && !retention.CanUndoClear &&
            revised == 1 && retention.Snapshot().SequenceEqual(new[] { newest }.Concat(kept.Take(kept.Length - 2)).Concat(new[] { current })),
            "Undo restores recent cleared records in order without evicting new or active runs");
    }

    private static void CheckProfileSelection(string folder)
    {
        var target = new SavedTarget { Title = "Existing binding", WindowClass = "Fixture",
            Window = 824, X = .4, Y = .6, HasAnchor = true };
        var source = new SavedLayout { Version = 1, Shortcut = "F10", Jobs = new List<SavedJob>
        {
            new SavedJob { Color = 2, Name = "Existing", Action = "K", Interval = 27.125m, Count = 8,
                Hold = 40, Delay = 30, ForegroundOnly = true, IdleSeconds = 10, Hotkey = "Control+Alt+F7", Target = target },
            new SavedJob { Color = 4, Name = "Reused", Action = "K", Interval = 76, Count = 5,
                Hotkey = "Ctrl+Alt+F8", HotkeyMode = TaskShortcutMode.WhileHeld },
            new SavedJob { Color = 7, Name = "Reused", Action = "L", Interval = 120, Count = 3, Hotkey = "Ctrl+Alt+F8" }
        } };
        var validated = LayoutFile.ParseLayout(LayoutFile.ProfileJson(source));
        Require(validated.CompiledShortcut.Text == "F10" &&
            ReferenceEquals(validated.Jobs[0].CompiledHotkey, validated.Jobs[0].ReadHotkey()) &&
            !LayoutFile.ProfileJson(validated).Contains("Compiled"),
            "Layout validation retains normalized shortcut objects without serializing them into the profile");
        var selection = new ProfileSelection(validated, new[] { 2, 0, 1, 2 }, true, true);
        Require(selection.Jobs.SequenceEqual(validated.Jobs) &&
            ReferenceEquals(selection.CreateProfile().Jobs[0].CompiledAction, validated.Jobs[0].CompiledAction),
            "Transfer deduplicates selected indices and preserves source sequence and compiled actions");
        var portable = new ProfileSelection(validated, new[] { 0 }, false, false).CreateProfile();
        Require(portable.Portable && portable.Jobs[0].Target == null && portable.Jobs[0].Hotkey == null &&
            portable.Jobs[0].Interval == 27.125m && portable.Jobs[0].Hold == 40 &&
            validated.Jobs[0].Target.Title == "Existing binding" && validated.Jobs[0].Hotkey == "Ctrl+Alt+F7",
            "A portable subset removes binding and shortcut copies while keeping timing and the source intact");
        var linked = selection.CreateProfile();
        Require(!linked.Portable && linked.Jobs[0].Target.HasAnchor && linked.Jobs[0].ForegroundOnly &&
            linked.Jobs[0].IdleSeconds == 10 && linked.Jobs[1].HotkeyMode == TaskShortcutMode.WhileHeld,
            "A linked task subset retains window anchor, idle rule and shortcut trigger mode");
        var reserved = GlassClicker.Shortcut.Parse("Alt+Ctrl+F7");
        var plan = new ProfileMergePlan(selection, new[] { 3, 5 }, new[] { "existing", "Existing (2)" }, reserved.SameKeys);
        Require(!plan.Fits && plan.Available == 2 && plan.HotkeyConflicts == 2 && plan.Renamed == 2 &&
            plan.Jobs[0].Name == "Existing (3)" && plan.Jobs[2].Name == "Reused (2)" &&
            plan.Jobs[0].Hotkey == null && plan.Jobs[1].Hotkey == "Ctrl+Alt+F8" && plan.Jobs[2].Hotkey == null &&
            validated.Jobs[0].Color == 2 && validated.Jobs[0].Name == "Existing",
            "Preflight exposes capacity, stable suffixes and conflicting hotkeys without modifying its source");
        var colorRejected = false;
        source.Jobs[2].Color = source.Jobs[0].Color;
        try { LayoutFile.ParseLayout(LayoutFile.ProfileJson(source)); }
        catch (FormatException) { colorRejected = true; }
        source.Jobs[2].Color = 7;
        var modeRejected = false;
        source.Jobs[0].HotkeyMode = (TaskShortcutMode)(-1);
        try { LayoutFile.ParseLayout(LayoutFile.ProfileJson(source)); }
        catch (FormatException) { modeRejected = true; }
        Require(colorRejected && modeRejected, "Fast per-task validation still rejects duplicate colors and negative trigger modes");
        var library = new ProfileStore(Path.Combine(folder, "subsets"));
        var one = library.SaveSelection("Library", new ProfileSelection(validated, new[] { 2 }, false, true));
        var two = library.SaveSelection("Library", new ProfileSelection(validated, new[] { 0 }, true, true));
        Require(one != two && library.Read(one).Jobs.Single().Action == "L" &&
            library.Read(two).Jobs.Single().Action == "K",
            "Saving the same subset label twice creates separate profiles and preserves the earlier library entry");
        var unicodeFile = Path.Combine(folder, "utf16-profile.json");
        File.WriteAllText(unicodeFile, LayoutFile.ProfileJson(linked), System.Text.Encoding.Unicode);
        var limitRejected = false;
        try { LayoutFile.ReadBounded(unicodeFile, 64); } catch (FormatException) { limitRejected = true; }
        Require(LayoutFile.Read(unicodeFile).Jobs.Count == 3 && limitRejected,
            "Adaptive file reads preserve UTF-16 BOM support and enforce the existing byte limit");
    }

    private static void CheckGroupProfiles(string folder)
    {
        const string legacy = "{\"Version\":1,\"Shortcut\":\"F8\",\"Jobs\":[{\"Action\":\"K\",\"Interval\":200,\"Count\":1}]}";
        Require(LayoutFile.ParseLayout(legacy).Jobs[0].GroupName == null,
            "Older profiles load without assigning any invented task group");
        var linked = new SavedLayout { Version = 1, Shortcut = "F8", Jobs = new List<SavedJob>
        {
            new SavedJob { Action = "K", Color = 0, Interval = 200, Count = 3, GroupName = " Control " },
            new SavedJob { Action = "J", Color = 1, Interval = 300, Count = 3, GroupName = "control" },
            new SavedJob { Action = "L", Color = 2, Interval = 400, Count = 3, GroupName = "Control (2)" }
        } };
        var path = Path.Combine(folder, "grouped.clicker.json");
        LayoutFile.Write(path, linked);
        var layout = LayoutFile.Read(path);
        Require(layout.Jobs.Select(job => job.GroupName).SequenceEqual(new[] { "Control", "Control", "Control (2)" }),
            "Saved groups round-trip and case variants share a canonical group name");
        var selected = new ProfileSelection(layout, new[] { 1, 2 }, false, false);
        var portable = LayoutFile.ParseLayout(LayoutFile.ProfileJson(selected.CreateProfile()));
        Require(portable.Portable && portable.Jobs.Select(job => job.GroupName).SequenceEqual(new[] { "Control", "Control (2)" }),
            "A portable subset preserves each selected task's membership");
        selected = new ProfileSelection(layout, new[] { 0, 1, 2 }, true, true);
        var plan = new ProfileMergePlan(selected, new[] { 4, 5, 6 }, new string[0], key => false, new[] { "control" });
        Require(plan.GroupsRenamed == 1 &&
            plan.Jobs.Select(job => job.GroupName).SequenceEqual(new[] { "Control (3)", "Control (3)", "Control (2)" }) &&
            layout.Jobs[0].GroupName == "Control",
            "Joining renames only the conflicting group, preserves its members and protects existing and imported names");
        linked.Jobs[0].GroupName = "Invalid\nName";
        var invalid = false;
        try { LayoutFile.ParseLayout(LayoutFile.ProfileJson(linked)); }
        catch (FormatException error) { invalid = error.Message.Contains("分组名"); }
        Require(invalid, "Invalid group names are rejected before a linked configuration can change the workspace");
    }

    private static void CheckRepeatClickDetector()
    {
        var detector = new RepeatClickDetector();
        var owner = new IntPtr(90);
        var point = new ScreenPoint(123, 78);
        var ticks = UInt32.MaxValue - 800;
        RepeatClickPattern result = default(RepeatClickPattern);
        var cadence = new[] { 0u, 304u, 602u, 899u, 1200u, 1502u };
        var emitted = 0;
        for (var index = 0; index < cadence.Length; index++)
        {
            var eventTime = unchecked(ticks + cadence[index]);
            detector.Down(-1, point, eventTime);
            if (detector.Up(-1, new ScreenPoint(124, 79), unchecked(eventTime + 50), owner, out result)) emitted++;
        }
        Require(emitted == 1 && result.Interval == 301 && result[0].Hold == 50 && result.Point.X == 123 &&
            result.Point.Y == 78 && result.Foreground == owner, "Six regular physical click pairs infer median cadence and the press coordinate across tick rollover");
        for (var count = 6; count < 14; count++)
        {
            var eventTime = unchecked(ticks + (uint)count * 300);
            detector.Down(-1, point, eventTime);
            if (detector.Up(-1, point, unchecked(eventTime + 50), owner, out result)) emitted++;
        }
        Require(emitted == 1, "A continuing accepted cadence emits one suggestion per uninterrupted burst");

        Func<int, ScreenPoint, uint, IntPtr, bool> tap = (key, location, time, window) =>
        {
            detector.Down(key, location, time);
            return detector.Up(key, location, time + 55, window, out result);
        };
        detector.Reset();
        for (var index = 0; index < 6; index++)
        {
            var x = point.X + (index == 0 ? -1 : index == 5 ? 7 : 0);
            var y = point.Y + (index == 3 ? 3 : 0);
            if (tap(-1, new ScreenPoint(x, y), (uint)(100 + index * 300), owner)) break;
        }
        Require(result.Count == 1 && result.Point.X == point.X && result.Point.Y == point.Y,
            "The inferred single point is an observed central click even if the final press drifts to the edge");

        detector.Reset();
        emitted = 0;
        for (var index = 0; index < 6; index++)
        {
            var location = new ScreenPoint(point.X + (index % 2 == 0 ? -3 : 3), point.Y);
            var time = (uint)(100 + index * 300);
            detector.Down(-1, location, time);
            CollectRepeatCandidate(detector, -1, location, time + 55, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Point.X == point.X + 3 && result[0].Gap == 300 && result[0].Hold == 55,
            "Equally central observed points still use the latest press without changing the script timing");

        detector.Reset();
        emitted = 0;
        for (var index = 0; index < 12; index++)
        {
            var time = (uint)(100 + index * 300);
            var button = index % 2 == 0 ? -1 : -2;
            detector.Down(button, point, time);
            CollectRepeatCandidate(detector, button, point, time + 55, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Count == 2 && result[0].Button == -1 && result[1].Button == -2 &&
            result[0].Point.X == point.X && result[1].Point.X == point.X,
            "Alternating mouse buttons at the same point are inferred as distinct phases");
        detector.Reset();
        var distract = false;
        for (var count = 0; count < 15; count++)
            distract |= tap(-1, point, (uint)(100 + count * 300), count % 2 == 0 ? owner : new IntPtr(91));
        Require(!distract, "Presses spanning different foreground windows cannot become a single suggestion");

        detector.Reset();
        distract = false;
        for (var count = 0; count < 15; count++)
        {
            var time = (uint)(100 + count * 300);
            detector.Down(-1, point, time);
            if (count % 3 == 2)
            {
                detector.Move(new ScreenPoint(146, 78));
                detector.Move(point);
            }
            distract |= detector.Up(-1, point, time + 60, owner, out result);
        }
        Require(!distract, "Dragging away and back resets the candidate even when release returns to the press position");
        detector.Reset();
        uint position = 100;
        distract = false;
        foreach (var gap in new uint[] { 200, 530, 105, 440, 975, 240, 1420, 700, 115, 585, 345, 1370, 210, 925, 500, 85, 1570, 310 })
        {
            position += gap;
            distract |= tap(-1, point, position, owner);
        }
        Require(!distract, "Irregular click cadence is ignored instead of being replayed at an invented pace");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 12; index++)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 58, owner, ref emitted, ref result);
            position += index % 2 == 0 ? 230u : 515u;
        }
        Require(emitted == 1 && result.Count == 2 && result[0].Gap == 230 && result[1].Gap == 515 && result.Interval == 745,
            "Repeated short and long gaps at the same point keep their distinct timing");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 6; index++)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 15, owner, ref emitted, ref result);
            position += index % 2 == 0 ? 55u : 500u;
        }
        Require(emitted == 1 && result.Count == 2 && result[0].Gap == 55 && result[1].Gap == 500,
            "Quick paired taps retain their short separation after three complete repetitions");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 6; index++, position += 2180)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 48, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Count == 1 && result[0].Gap == 2180,
            "A steady cadence above two seconds can be learned as a single step");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 6; index++, position += 1140)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 720, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Count == 1 && result[0].Hold == 720,
            "A repeated prolonged press keeps its hold beyond the old four-hundred-millisecond limit");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 6; index++, position += 75)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 72, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result[0].Gap == 75 && result[0].Hold == 72,
            "A repeat with three milliseconds of release time preserves the entire observed press");

        detector.Reset();
        position = 100;
        emitted = 0;
        var longHolds = new uint[] { 1720, 1680, 1750, 1710, 1690, 1730 };
        foreach (var hold in longHolds)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + hold, owner, ref emitted, ref result);
            position += 2180;
        }
        Require(emitted == 1 && result.Count == 1 && result[0].Hold == 1715 && result[0].Gap == 2180,
            "Regular holds between one and two seconds become a script with measured hold and cadence");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 6; index++, position += 2320)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 2001, owner, ref emitted, ref result);
        }
        Require(emitted == 0, "Presses beyond two seconds are not counted toward a repeated-click suggestion");

        for (var axis = 0; axis < 2; axis++)
        {
            detector.Reset();
            emitted = 0;
            for (var sample = 0; sample < 6; sample++)
            {
                var offset = (sample % 2) * 12 + sample / 2 - 1;
                var location = new ScreenPoint(point.X + (axis == 0 ? offset : 0), point.Y + (axis == 1 ? offset : 0));
                var time = (uint)(100 + sample * 260);
                detector.Down(-1, location, time);
                CollectRepeatCandidate(detector, -1, location, time + 55, owner, ref emitted, ref result);
            }
            Require(emitted == 1 && result.Count == 2 && result[0].Gap == 260 && result[1].Gap == 260 &&
                (axis == 0 ? result[1].Point.X - result[0].Point.X : result[1].Point.Y - result[0].Point.Y) == 12,
                axis == 0 ? "Two stable nearby horizontal positions stay distinct in the script" :
                    "Two stable nearby vertical positions stay distinct in the script");
        }

        detector.Reset();
        position = 100;
        emitted = 0;
        foreach (var offset in new[] { 0, 11, 3, 7, 5, 4 })
        {
            var location = new ScreenPoint(point.X + offset, point.Y);
            detector.Down(-1, location, position);
            CollectRepeatCandidate(detector, -1, location, position + 55, owner, ref emitted, ref result);
            position += 260;
        }
        Require(emitted == 0, "Overlapping nearby samples do not create a second click stage from pointer drift");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 12; index++, position += 400)
        {
            detector.Down(-1, point, position);
            var hold = index % 2 == 0 ? 39u : 174u;
            CollectRepeatCandidate(detector, -1, point, position + hold, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Count == 2 && result[0].Hold == 39 && result[1].Hold == 174 && result.Interval == 800,
            "Repeated taps and long presses at the same point preserve their distinct holds");

        detector.Reset();
        position = 100;
        emitted = 0;
        for (var index = 0; index < 14; index++, position += 400)
        {
            detector.Down(-1, point, position);
            var hold = index < 6 || index % 2 != 0 ? 32u : 176u;
            CollectRepeatCandidate(detector, -1, point, position + hold, owner, ref emitted, ref result);
        }
        Require(emitted == 2 && result.Count == 2 && result[0].Hold == 176 && result[1].Hold == 32,
            "A changed hold rhythm exits the previous burst and evaluates the new repeated pattern");

        var second = new ScreenPoint(242, 103);
        detector.Reset();
        position = 100;
        emitted = 0;
        for (var cycle = 0; cycle < 6; cycle++)
        {
            detector.Down(-1, point, position);
            CollectRepeatCandidate(detector, -1, point, position + 45, owner, ref emitted, ref result);
            position += 270;
            detector.Down(-3, second, position);
            CollectRepeatCandidate(detector, -3, second, position + 60, owner, ref emitted, ref result);
            position += cycle == 0 ? 430u : cycle == 1 ? 470u : 450u;
        }
        Require(emitted == 1 && result.Count == 2 && result[0].Button == -1 && result[1].Button == -3 &&
            result[0].Point.X == point.X && result[1].Point.X == second.X,
            "Two-position cycles retain their mouse buttons and emit once even when a longer alias repeats");
        Require(result[0].Gap == 270 && result[1].Gap == 450 && result.Interval == 720 &&
            result[0].Hold == 45 && result[1].Hold == 60,
            "The cycle retains separately measured stage gaps and press durations, including the median wrap gap");

        var corners = new[] { new ScreenPoint(42, 42), new ScreenPoint(596, 42),
            new ScreenPoint(42, 432), new ScreenPoint(596, 432), new ScreenPoint(315, 42), new ScreenPoint(315, 432) };
        var area = new Win.Rectangle { Left = 0, Top = 0, Right = 640, Bottom = 480 };
        for (var length = 3; length <= corners.Length; length++)
        {
            detector.Reset();
            position = 100;
            for (var index = 0; index < 16; index++)
                if (tap(-1, new ScreenPoint(55 + 10 * index, 220 + 11 * index), position += 320, owner))
                    throw new InvalidOperationException("The irregular prefix unexpectedly matched");
            emitted = 0;
            for (var index = 0; index < length * 3; index++)
            {
                detector.Down(-1, corners[index % length], position += 320);
                CollectRepeatCandidate(detector, -1, corners[index % length], position + 58, owner, ref emitted, ref result);
            }
            Require(emitted == 1 && result.Count == length && result.Interval == length * 320 &&
                result[length - 1].Point.X == corners[length - 1].X && result[length - 1].Point.Y == corners[length - 1].Y,
                "A bounded recent history recognizes a " + length + "-position cycle after an irregular lead-in");
        }
        ScreenPoint origin;
        Require(RepeatClickOffer.TryFindPlacement(result, area, 300, 180, 16, out origin) &&
            origin.X == 324 && origin.Y == 150,
            "With all four corners blocked, the card moves to the safe middle of the right edge");
        var obstructed = new RepeatClickPattern(owner, new ScreenPoint(320, 240), -1, 320, 40);
        Require(!RepeatClickOffer.TryFindPlacement(obstructed, area, 400, 280, 16, out origin),
            "A card stays hidden when every corner and edge placement would cover a learned click");
        var diagonal = new RepeatClickPattern(owner, new[] { result[0], result[3] });
        Require(RepeatClickOffer.TryFindPlacement(diagonal, area, 300, 180, 16, out origin) &&
            (origin.X == 16 || origin.X == 324) && (origin.Y == 16 || origin.Y == 284) &&
            RepeatClickOffer.NearestPointDistance(diagonal,
                new Win.Rectangle { Left = origin.X, Top = origin.Y, Right = origin.X + 300, Bottom = origin.Y + 180 }) >= 256,
            "A safe corner still takes precedence and keeps the requested margin from every learned point");

        for (var length = 7; length <= RepeatClickDetector.MaximumSteps; length++)
        {
            var slow = length == RepeatClickDetector.MaximumSteps;
            detector.SetSlowCadence(slow);
            detector.Reset();
            var route = Enumerable.Range(0, length).Select(index =>
                new RepeatClickStep(new ScreenPoint(48 + (index % 5) * 70, 57 + (index / 5) * 88),
                    index % 2 == 0 ? -1 : -2, slow ? 6000 : 220 + index * 18, 35 + index * 6)).ToArray();
            position = UInt32.MaxValue - 6620;
            emitted = 0;
            var firstOffer = 0;
            for (var click = 0; click < length * 4; click++)
            {
                var step = route[click % length];
                RepeatClickPattern candidate;
                detector.Down(step.Button, step.Point, position);
                if (detector.Up(step.Button, step.Point, unchecked(position + (uint)step.Hold), owner, out candidate))
                {
                    if (emitted == 0) firstOffer = click + 1;
                    emitted++;
                    result = candidate;
                }
                position = unchecked(position + (uint)step.Gap);
            }
            Require(firstOffer == length * 3 && emitted == 1 && result.Count == length &&
                result.Interval == route.Sum(step => step.Gap) &&
                route.Select((source, index) => source.Point.X == result[index].Point.X &&
                    source.Point.Y == result[index].Point.Y && source.Button == result[index].Button &&
                    source.Gap == result[index].Gap && source.Hold == result[index].Hold).All(matches => matches),
                "Three complete rounds preserve every measured phase of a " + length + "-step cycle across tick rollover");
        }

        detector.SetSlowCadence(false);
        detector.Reset();
        var jitterRoute = new[] { corners[0], corners[1], corners[2] };
        position = 21000;
        emitted = 0;
        for (var round = 0; round < 3; round++)
        {
            var offset = round == 0 ? 0 : round == 1 ? -8 : 8;
            foreach (var anchor in jitterRoute)
            {
                var sample = new ScreenPoint(anchor.X + offset, anchor.Y);
                detector.Down(-1, sample, position);
                CollectRepeatCandidate(detector, -1, sample, position + 58, owner, ref emitted, ref result);
                position += 320;
            }
        }
        Require(emitted == 1 && result.Count == 3 && result.Point.X == jitterRoute[0].X,
            "Samples on opposite sides of a reference remain eligible even when adjacent rounds are farther apart");

        detector.Reset();
        emitted = 0;
        position = 22000;
        foreach (var anchor in new[] { corners[0], corners[1], corners[2], corners[0], corners[1], corners[3],
            corners[0], corners[1], corners[2] })
        {
            detector.Down(-1, anchor, position);
            CollectRepeatCandidate(detector, -1, anchor, position + 52, owner, ref emitted, ref result);
            position += 290;
        }
        Require(emitted == 0, "A matching first and last round still rejects a changed middle phase");
        for (var index = 0; index < 6; index++)
        {
            var anchor = corners[index % 3];
            detector.Down(-1, anchor, position);
            CollectRepeatCandidate(detector, -1, anchor, position + 52, owner, ref emitted, ref result);
            position += 290;
        }
        Require(emitted == 1 && result.Count == 3 && result.Interval == 870,
            "Three later complete rounds still produce their original sequence after rejecting a near match");

        detector.Reset();
        emitted = 0;
        position = 28000;
        var edges = new[] { 0, -8, -8, -8, -8, 8 };
        var edgeGaps = new uint[] { 0, 320, 240, 240, 240, 400 };
        var edgeHolds = new uint[] { 180, 130, 130, 130, 130, 225 };
        for (var index = 0; index < edges.Length; index++)
        {
            var location = new ScreenPoint(point.X + edges[index], point.Y);
            position += edgeGaps[index];
            detector.Down(-1, location, position);
            CollectRepeatCandidate(detector, -1, location, position + edgeHolds[index], owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Point.X == point.X - 8 && result[0].Gap == 240 && result[0].Hold == 130,
            "A variable but regular burst still writes typical coordinates, gap and hold to its script");
        for (var index = 0; index < 6; index++)
        {
            var location = new ScreenPoint(point.X + 8, point.Y);
            position += 400;
            detector.Down(-1, location, position);
            CollectRepeatCandidate(detector, -1, location, position + 225, owner, ref emitted, ref result);
        }
        Require(emitted == 1, "Previously validated extremes of position, gap and hold remain in the original suggestion burst");
        for (var index = 0; index < 6; index++)
        {
            var location = new ScreenPoint(point.X + 23, point.Y);
            position += 780;
            detector.Down(-1, location, position);
            CollectRepeatCandidate(detector, -1, location, position + 330, owner, ref emitted, ref result);
        }
        Require(emitted == 2 && result.Point.X == point.X + 23 && result[0].Gap == 780 && result[0].Hold == 330,
            "A later click burst outside the measured range still earns a fresh suggestion");

        detector.Reset();
        var irregularGaps = new uint[] { 52, 92, 135, 185, 252, 346, 470, 640, 871, 1245, 1810 };
        var falseOffers = 0;
        position = 31000;
        for (var index = 0; index < 7000; index++)
        {
            if (tap(-1, point, position, owner)) falseOffers++;
            position += irregularGaps[index % irregularGaps.Length];
        }
        Require(falseOffers == 0, "A rolling irregular eleven-gap sequence never aliases a usable rhythm");

        detector.Reset();
        for (var index = 0; index < 7; index++)
            if (tap(-1, point, (uint)(1000 + 4200 * index), owner)) falseOffers++;
        Require(falseOffers == 0, "The default cadence still ends a burst before slow clicks can accumulate");

        detector.SetSlowCadence(true);
        emitted = 0;
        for (var index = 0; index < 8; index++)
        {
            var time = (uint)(40000 + 6000 * index);
            detector.Down(-1, point, time);
            CollectRepeatCandidate(detector, -1, point, time + 55, owner, ref emitted, ref result);
        }
        Require(emitted == 1 && result.Count == 1 && result.Interval == 6000 && result[0].Hold == 55,
            "Slow cadence learns exactly one suggestion at the six-second gap and retains the original hold");
        detector.Reset();
        for (var index = 0; index < 8; index++)
            if (tap(-1, point, (uint)(100000 + 6001 * index), owner)) falseOffers++;
        Require(falseOffers == 0, "Clicks spaced beyond the slow cadence limit still end the observed burst");

        detector.Reset();
        for (var index = 0; index < 5; index++) tap(-1, point, (uint)(160000 + 300 * index), owner);
        var changed = detector.SetSlowCadence(false);
        for (var index = 5; index < 10; index++)
            if (tap(-1, point, (uint)(160000 + 300 * index), owner)) falseOffers++;
        Require(changed && falseOffers == 0 && tap(-1, point, 163000, owner) && result.Interval == 300,
            "Changing cadence starts a fresh observation and still learns a new regular burst");
    }

    private static void CheckRepeatCaptureRetry()
    {
        var detector = new RepeatClickDetector();
        var window = new IntPtr(74);
        var original = new ScreenPoint(150, 115);
        var shifted = new ScreenPoint(156, 116);
        var time = UInt32.MaxValue - 410;
        var result = default(RepeatClickPattern);
        Func<ScreenPoint, bool> tap = point =>
        {
            time = unchecked(time + 60);
            detector.Down(-1, point, time);
            return detector.Up(-1, point, unchecked(time + 31), window, out result);
        };
        for (var click = 0; click < 6; click++) tap(original);
        if (result.Count != 1) throw new InvalidOperationException("The initial repeat did not confirm.");
        detector.DeferCapture(unchecked(time + 31));
        var premature = false;
        for (var click = 1; click < 10; click++) premature |= tap(shifted);
        Require(!premature && tap(shifted) && result.Point.X == shifted.X && result.Point.Y == shifted.Y,
            "A rejected capture retries from fresh clicks after its first delay across tick rollover");

        detector.DeferCapture(unchecked(time + 31));
        for (var click = 1; click < 20; click++) premature |= tap(shifted);
        Require(!premature && tap(shifted), "A second failed capture lengthens its retry wait without replaying old samples");
    }

    private static void CheckRepeatCooldowns()
    {
        var clockReads = 0;
        var cooldowns = new RepeatSuggestionCooldowns(() => { clockReads++; return 100; });
        var first = new IntPtr(100);
        var second = new IntPtr(200);
        var life = new Win.WindowLife(301, 401);
        cooldowns.Delay(first, life, 230);
        var unrelatedBlocked = false;
        for (var repeat = 0; repeat < 120; repeat++) unrelatedBlocked |= cooldowns.Blocks(second);
        Require(!unrelatedBlocked && clockReads == 0 && cooldowns.Blocks(first) && clockReads == 1,
            "A different window bypasses the cooldown clock even with an active deadline in the catalog");
        Require(cooldowns.Blocks(first, 100) && !cooldowns.Blocks(second, 100),
            "A pending repeat cooldown belongs to its own native target");
        cooldowns.Delay(first, life, 150);
        Require(cooldowns.Blocks(first, 229) && !cooldowns.Blocks(first, 230),
            "An overlapping cooldown cannot shorten the quiet period and expires exactly at its deadline");
        cooldowns.Delay(first, life, 430);
        life.Destroyed = true;
        Require(!cooldowns.Blocks(first) && clockReads == 1,
            "Retiring a native window releases its cooldown immediately");
        for (var index = 1; index <= 35; index++)
            cooldowns.Delay(new IntPtr(index), new Win.WindowLife(301, 401), 500 + index);
        Require(!cooldowns.Blocks(new IntPtr(3), 341) && cooldowns.Blocks(new IntPtr(4), 341) &&
            cooldowns.Blocks(new IntPtr(35), 341), "The cooldown catalog evicts the earliest deadlines at its bounded capacity");
        var active = new IntPtr(35);
        for (var pass = 0; pass < 1000; pass++) cooldowns.Blocks(active);
        AppDomain.MonitoringIsEnabled = true;
        var before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        var blocked = 0;
        for (var pass = 0; pass < 20000; pass++)
            if (cooldowns.Blocks(active)) blocked++;
        Require(blocked == 20000 && AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before < 65536,
            "Repeated cooldown lookups for the same window avoid per-click key boxing");
    }

    private static void CollectRepeatCandidate(RepeatClickDetector detector, int button, ScreenPoint point, uint time,
        IntPtr owner, ref int emitted, ref RepeatClickPattern latest)
    {
        RepeatClickPattern candidate;
        if (!detector.Up(button, point, time, owner, out candidate)) return;
        emitted++;
        latest = candidate;
    }

    private static void CheckGestures(string folder)
    {
        using (var receiver = Make(folder, "mouse-gestures", "Gesture receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var worker = new RepeatWorker();
            Start(worker, target, "移动鼠标 @35px,26px", 35, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 650), "fixture hover completed");
            receiver.Drain();
            var rows = receiver.Read();
            Require(rows.Length == 1 && rows[0].StartsWith("512 0 " + ((26 << 16) | 35) + " "),
                "Hover moves to the requested client point without pressing a button");

            var offset = rows.Length;
            Start(worker, target, "左键双击 @35px,26px", 80, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 750), "fixture double-click completed");
            receiver.Drain();
            rows = receiver.Read();
            var clicks = rows.Skip(offset).Select(row => Int32.Parse(row.Split(' ')[0])).ToArray();
            Require(clicks.SequenceEqual(new[] { 512, 513, 514, 515, 514 }) && worker.State.Count == 1,
                "A native double-click posts both releases and counts as one action");

            offset = rows.Length;
            var expected = (81 << 16) | 133;
            Start(worker, target, "左键拖动 @28px,35px -> @133px,81px [耗时 150ms]", 45, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 850), "fixture drag completed");
            receiver.Drain();
            rows = receiver.Read();
            var drag = rows.Skip(offset).ToArray();
            Require(drag.Length >= 5 && drag[1].StartsWith("513 1 ") &&
                drag.Skip(2).Take(drag.Length - 3).All(row => row.StartsWith("512 1 ")) &&
                drag[drag.Length - 2].StartsWith("512 1 " + expected + " ") &&
                drag.Last().StartsWith("514 0 " + expected + " ") && Milliseconds(PacketTime(drag.Last()) - PacketTime(drag[1])) >= 137,
                "An anchored drag holds the correct button across intermediate moves and releases at the endpoint");

            offset = rows.Length;
            Start(worker, target, "左键拖动 @28px,35px -> @133px,81px [耗时 500ms]", 45, 0, 0);
            Require(Wait(() => receiver.Read().Skip(offset).Count(row => row.StartsWith("512 1 ")) >= 2, 500),
                "fixture interrupted drag started");
            worker.Stop();
            worker.WaitForStop(800);
            receiver.Drain();
            var stopped = receiver.Read().Skip(offset).ToArray();
            Require(stopped.Count(row => row.StartsWith("514 ")) == 1 &&
                stopped.Last().Split(' ')[2] == stopped[stopped.Length - 2].Split(' ')[2] &&
                stopped.Last().Split(' ')[2] != expected.ToString() && worker.State.Count == 0,
                "Stopping a drag releases at its last movement and leaves the incomplete cycle uncounted");
        }
    }

    private static void CheckTextAndLoops(string folder)
    {
        var expanded = ActionSequence.Parse("重复 2 次 { K；重复 2 次 { 等待 15ms；J } }");
        Require(expanded.Steps.Length == 10 && expanded.Steps[5].Chord == "K" &&
            expanded.Steps[8].Delay == 15 && expanded.Steps[9].Chord == "J",
            "Nested repetition expands a whole action block in sequence order");
        const string payload = "汉字；｛４５｝😀";
        var script = "输入 \"" + payload + "\"";
        var compiled = ActionSequence.Parse(script);
        using (var receiver = Make(folder, "text-input", "Text receiver"))
        {
            var worker = new RepeatWorker();
            Start(worker, TargetBinding.Create(receiver.Handle), script, 40, 0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 850), "fixture Unicode action completed");
            receiver.Drain();
            var text = new string(receiver.Read().Select(line => (char)Int32.Parse(line.Split(' ')[1])).ToArray());
            Require(text == payload && compiled.Steps[0].TextInput == payload && ActionSequence.Parse(compiled.Text).Text == compiled.Text,
                "A Unicode text step preserves quoted punctuation, full-width digits and surrogate pairs");
        }
    }

    private static void CheckForegroundNotifications(string folder)
    {
        using (var receiver = Make(folder, "foreground-notification", "Foreground notification receiver"))
        {
            var field = typeof(Win).GetField("foregroundWindow", BindingFlags.NonPublic | BindingFlags.Static);
            var previous = field.GetValue(null);
            var foreground = IntPtr.Zero;
            field.SetValue(null, (Func<IntPtr>)(() => foreground));
            var worker = new RepeatWorker();
            var binding = TargetBinding.Create(receiver.Handle);
            var action = ActionSequence.Parse("K");
            try
            {
                if (!worker.Start(binding, action, 100, 0, 1, Stopwatch.GetTimestamp(),
                    foregroundOnly: true, foregroundNotifications: true) ||
                    !Wait(() => worker.State.Phase == RunPhase.Waiting, 1200))
                    throw new InvalidOperationException("The foreground notification fixture could not wait.");
                Thread.Sleep(265);
                var wasIdle = receiver.Read().Length == 0;
                foreground = receiver.Handle;
                var notifyAt = Stopwatch.GetTimestamp();
                worker.NotifyForeground(receiver.Handle);
                Require(wasIdle && Wait(() => worker.State.Phase == RunPhase.Complete, 150) &&
                    worker.LatestDiagnostics().Background == 1 && worker.LatestDiagnostics().FirstOutputAt >= notifyAt,
                    "A foreground notification wakes the waiting run before its fallback deadline without repeated background probes");
                var finishedWait = worker.LatestDiagnostics();
                Require(finishedWait.WaitTicks >= WaitClock.Ticks(240) && finishedWait.ForegroundWaitTicks == finishedWait.WaitTicks &&
                    finishedWait.IdleWaitTicks == 0 && finishedWait.WaitingSince == 0,
                    "The completed foreground wait keeps its elapsed time even when only one background probe was needed");

                var origin = Stopwatch.GetTimestamp();
                if (!worker.Start(binding, action, 100, 240, 1, origin,
                    foregroundOnly: true, foregroundNotifications: true))
                    throw new InvalidOperationException("The delayed foreground notification fixture could not start.");
                worker.NotifyForeground(receiver.Handle);
                Require(Wait(() => worker.State.Phase == RunPhase.Complete, 1350) &&
                    worker.LatestDiagnostics().FirstOutputAt >= origin + WaitClock.Ticks(240),
                    "Foreground notifications do not consume the configured startup delay");
                Require(worker.LatestDiagnostics().WaitTicks == 0,
                    "A configured startup delay contributes no policy wait time");

                receiver.Drain();
                var before = receiver.Read().Length;
                if (!worker.Start(binding, action, 100, 0, 0, Stopwatch.GetTimestamp(), continuousHold: true,
                    foregroundOnly: true, foregroundNotifications: true) ||
                    !Wait(() => worker.State.Holding && receiver.Read().Length > before, 1100))
                    throw new InvalidOperationException("The notification fixture did not hold its key.");
                worker.NotifyForeground(IntPtr.Zero, receiver.Handle);
                Require(Wait(() => receiver.Read().Skip(before).Any(line => line.StartsWith("257 75 ")), 150),
                    "A departure releases the held key even if focus returned before the next policy sample");
                worker.Stop();
                worker.WaitForStop(650);
                receiver.Drain();
                Require(!worker.State.HasSession && receiver.Read().Skip(before).Count(line => line.StartsWith("256 75 ")) ==
                    receiver.Read().Skip(before).Count(line => line.StartsWith("257 75 ")),
                    "Key releases remain balanced after a recorded foreground departure and explicit stop");

                before = receiver.Read().Length;
                foreground = IntPtr.Zero;
                if (!worker.Start(binding, action, 100, 0, 1, Stopwatch.GetTimestamp(),
                    foregroundOnly: true, foregroundNotifications: true) ||
                    !Wait(() => worker.State.Phase == RunPhase.Waiting, 1100))
                    throw new InvalidOperationException("The paused foreground fixture could not enter its wait.");
                Thread.Sleep(70);
                worker.SetManualPause(true);
                if (!Wait(() => worker.State.Phase == RunPhase.Paused, 750))
                    throw new InvalidOperationException("The test could not pause the waiting worker.");
                var waitBeforePause = worker.LatestDiagnostics().WaitTicks;
                foreground = receiver.Handle;
                worker.NotifyForeground(receiver.Handle);
                Thread.Sleep(125);
                Require(worker.State.Phase == RunPhase.Paused && receiver.Read().Length == before,
                    "A foreground notification respects a manual pause that is already in force");
                Require(waitBeforePause >= WaitClock.Ticks(50) && worker.LatestDiagnostics().WaitTicks == waitBeforePause,
                    "Manual pause freezes ongoing foreground wait time instead of accumulating both durations");
                worker.SetManualPause(false);
                Require(Wait(() => worker.State.Phase == RunPhase.Complete, 150) &&
                    worker.LatestDiagnostics().End == RunEnd.CountReached,
                    "Manual resume can consume a pending foreground wake once and complete normally");

                foreground = IntPtr.Zero;
                if (!worker.Start(binding, action, 100, 0, 1, Stopwatch.GetTimestamp(),
                    foregroundOnly: true, foregroundNotifications: true) ||
                    !Wait(() => worker.State.Phase == RunPhase.Waiting, 850))
                    throw new InvalidOperationException("The missing-notification fixture could not enter its wait.");
                foreground = receiver.Handle;
                var restoredAt = Stopwatch.GetTimestamp();
                Require(Wait(() => worker.State.Phase == RunPhase.Complete, 1050) &&
                    worker.LatestDiagnostics().FirstOutputAt - restoredAt >= WaitClock.Ticks(230),
                    "The lower-frequency fallback resumes output when the foreground event does not arrive");
            }
            finally
            {
                worker.Stop();
                worker.WaitForStop(500);
                field.SetValue(null, previous);
            }
        }
        var timing = new RunDiagnostics();
        timing.RecordWait(ClickOutcome.Background, WaitClock.Ticks(50));
        timing.RecordWait(ClickOutcome.Background, WaitClock.Ticks(90));
        timing.RecordWait(ClickOutcome.UserActive, WaitClock.Ticks(150));
        timing.RecordWait(ClickOutcome.Busy, WaitClock.Ticks(220));
        timing.EndWait(WaitClock.Ticks(310));
        Require(timing.WaitTicks == WaitClock.Ticks(310) - WaitClock.Ticks(50) &&
            timing.ForegroundWaitTicks == WaitClock.Ticks(150) - WaitClock.Ticks(50) &&
            timing.IdleWaitTicks == WaitClock.Ticks(220) - WaitClock.Ticks(150) && timing.Background == 2,
            "A change of wait reason closes the older span while repeated probes leave the same span open");
    }

    private static void CheckWaitStrategies()
    {
        var nativeTimer = typeof(WaitClock).GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic);
        var interruptArray = typeof(WaitClock).GetField("scheduleInterrupts", BindingFlags.Instance | BindingFlags.NonPublic);
        using (var cancel = new CancellationTokenSource())
        using (var pause = new WaitFlag(false))
        using (var change = new WaitFlag(false))
        using (var pace = new WaitFlag(false))
        using (var clock = new WaitClock(cancel.Token, pause, change, pace, null))
        {
            Require(clock.Until(Stopwatch.GetTimestamp() - 1) && nativeTimer.GetValue(clock) == null &&
                interruptArray.GetValue(clock) == null,
                "An immediate deadline uses neither a native timer nor wait-handle arrays");
            var retry = Stopwatch.GetTimestamp() + WaitClock.Ticks(40);
            Require(clock.Until(retry, precise: false) && Stopwatch.GetTimestamp() >= retry &&
                nativeTimer.GetValue(clock) == null && interruptArray.GetValue(clock) != null,
                "A waiting-only retry stays interruptible without opening a native timer");
            var action = Stopwatch.GetTimestamp() + WaitClock.Ticks(30);
            Require(clock.Until(action) && Stopwatch.GetTimestamp() >= action && nativeTimer.GetValue(clock) != null,
                "The same clock can start its precision timer when an actual input deadline arrives");
            var handles = interruptArray.GetValue(clock);
            var signal = new Thread(() => { Thread.Sleep(25); pace.Set(); });
            signal.Start();
            bool paced;
            try { paced = clock.Until(Stopwatch.GetTimestamp() + WaitClock.Ticks(350)); }
            finally { signal.Join(); }
            var hold = Stopwatch.GetTimestamp() + WaitClock.Ticks(25);
            Require(!paced && clock.Until(hold, includePacing: false) && clock.ReachedAt >= hold &&
                ReferenceEquals(handles, interruptArray.GetValue(clock)),
                "Reused native wait sets wake on pacing and keep the current hold independent of pacing signals");
            var stop = new Thread(() => { Thread.Sleep(25); cancel.Cancel(); });
            stop.Start();
            bool interrupted;
            try { interrupted = !clock.Until(Stopwatch.GetTimestamp() + WaitClock.Ticks(350), includePacing: false, precise: false); }
            finally { stop.Join(); }
            clock.Dispose();
            var rejectsDisposed = false;
            try { clock.Until(Stopwatch.GetTimestamp()); }
            catch (ObjectDisposedException) { rejectsDisposed = true; }
            Require(interrupted && rejectsDisposed,
                "Cancellation wakes a native retry wait and disposed clocks cannot reuse released handles");
        }
    }

    private static void CheckContinuousHoldWait(string folder)
    {
        using (var receiver = Make(folder, "hold-wait", "Continuous hold wait receiver"))
        using (var cancel = new CancellationTokenSource())
        using (var pause = new WaitFlag(false))
        using (var change = new WaitFlag(false))
        using (var pace = new WaitFlag(false))
        using (var clock = new WaitClock(cancel.Token, pause, change, pace, null))
        using (var held = new ManualResetEvent(false))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var sender = new WindowSender(clock);
            var stop = new Thread(() => { if (held.WaitOne(1500)) Thread.Sleep(245); cancel.Cancel(); });
            stop.Start();
            ClickOutcome sent;
            try
            {
                long started;
                sent = sender.Send(target, target.Resolve(), ActionSequence.Parse("K").Steps[0], 40, -1, false, 0,
                    chord => held.Set(), out started);
            }
            finally { stop.Join(); sender.Finish(); }
            receiver.Drain();
            var packets = receiver.Read();
            var timer = typeof(WaitClock).GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(clock);
            Require(sent == ClickOutcome.Sent && timer == null && packets.Length == 2 &&
                packets[0].StartsWith("256 75 ") && packets[1].StartsWith("257 75 "),
                "Continuous hold checks its native receiver without a precision timer and cancellation releases the original key");
        }
    }

    private static void CheckFailedRelease(string folder)
    {
        using (var receiver = Make(folder, "release-retired", "Retired press receiver"))
        {
            var original = receiver.Handle;
            var target = TargetBinding.Create(original, recover: false);
            var worker = new RepeatWorker();
            try
            {
                if (!worker.Start(target, ActionSequence.Parse("K"),
                    1500, 0, 1, Stopwatch.GetTimestamp(), 1150, lostWindowSeconds: 1) ||
                    !Wait(() => receiver.Read().Any(row => row.StartsWith("256 75 ")), 1250))
                    throw new InvalidOperationException("The held key fixture did not reach the original window.");
                receiver.Recreate();
                if (!Wait(() => !worker.State.HasSession, 2800)) throw new InvalidOperationException("The lost window did not time out.");
                worker.WaitForStop(750);
                receiver.Drain();
                var metrics = worker.LatestDiagnostics();
                var output = receiver.Read();
                Require(receiver.Handle != original && metrics.End == RunEnd.TargetLost && metrics.Lost > 0 && metrics.Steps == 0 &&
                    metrics.Cycles == 0 && metrics.TimingSamples == 0 && output.Length == 1 && output[0].StartsWith("256 75 "),
                    "A window retired after key-down honors loss timeout without counting the step or sending to its replacement");
            }
            finally { worker.Stop(); worker.WaitForStop(1000); }
        }
        using (var receiver = Make(folder, "release-queue", "Full receipt queue receiver"))
        {
            var worker = new RepeatWorker();
            var waiting = new RepeatWorker();
            var blocked = Path.Combine(folder, "release-queue.stalled");
            try
            {
                if (!worker.Start(TargetBinding.Create(receiver.Handle), ActionSequence.Parse("K"),
                    1450, 0, 1, Stopwatch.GetTimestamp(), 1100) ||
                    !Wait(() => receiver.Read().Any(row => row.StartsWith("256 75 ")), 1150))
                    throw new InvalidOperationException("The original key did not reach the queue fixture.");
                Start(waiting, TargetBinding.Create(receiver.Handle), "K", 45, 0, 1);
                if (!Wait(() => waiting.LatestDiagnostics().LastWait == ClickOutcome.InputHeld, 850))
                    throw new InvalidOperationException("The second job did not wait for the original held key.");
                receiver.Command(32);
                if (!Wait(() => File.Exists(blocked), 650)) throw new InvalidOperationException("The receiver did not hold its private queue.");
                var queued = 0;
                while (queued < 32768 && PostMessage(receiver.Handle, 0x807f, IntPtr.Zero, IntPtr.Zero)) queued++;
                if (queued == 32768 || Marshal.GetLastWin32Error() != 1816)
                    throw new InvalidOperationException("The private queue did not return its expected quota error.");
                if (!Wait(() => !worker.State.HasSession, 1600)) throw new InvalidOperationException("The failed release did not stop the run.");
                worker.WaitForStop(500);
                var metrics = worker.LatestDiagnostics();
                if (!Wait(() => File.Exists(blocked + ".resumed"), 1800))
                    throw new InvalidOperationException("The private queue fixture did not resume.");
                receiver.Drain();
                Require(metrics.End == RunEnd.ReleaseFailed && metrics.Steps == 0 && metrics.Cycles == 0 &&
                    metrics.TimingSamples == 0 && receiver.Read().Length == 1,
                    "A full native queue stops the unpaired step and records release failure without retrying the key-down");
                waiting.WaitForStop(850);
                var peer = waiting.LatestDiagnostics();
                Require(peer.End == RunEnd.PeerReleaseFailed && peer.InputHeld == 1 && peer.Steps == 0 && peer.Cycles == 0 &&
                    peer.FirstOutputAt == 0 && RunReport.IsIncident(peer) && receiver.Read().Length == 1,
                    "A waiting same-key job stops when its peer cannot release and sends no replacement down");
            }
            finally { waiting.Stop(); worker.Stop(); waiting.WaitForStop(1000); worker.WaitForStop(1000); }
        }
    }

    private static void CheckInputContention(string folder)
    {
        var overlap = (Func<ActionSequence.Step, ActionSequence.Step, bool>)Delegate.CreateDelegate(
            typeof(Func<ActionSequence.Step, ActionSequence.Step, bool>),
            typeof(WindowSender).GetMethod("Conflicts", BindingFlags.NonPublic | BindingFlags.Static));
        var samples = new[]
        {
            new ActionSequence.Step(0, new[] { 0x1b, 0x41, 0x91, 0xdc }),
            new ActionSequence.Step(0, new[] { 0x2e, 0x42, 0x70, 0xc0 }),
            new ActionSequence.Step(0, new[] { 0x41, 0x73, 0xba, 0xde }),
            new ActionSequence.Step(0, new[] { 0x2e, 0x49, 0x5a, 0x75, 0x90, 0xbd, 0xbf, 0xc0 }),
            new ActionSequence.Step(0, new[] { 0xdc, 0x50, 0x51, 0x77, 0x91, 0xba, 0xbb, 0xdb }),
            new ActionSequence.Step(0, new[] { -1, 0x4b }),
            new ActionSequence.Step(0, new[] { -2 }),
            new ActionSequence.Step(0, new[] { 0x12, 0x4b }),
            new ActionSequence.Step(0, new int[0], textInput: "text"),
        };
        Require(samples.All(left => samples.All(right => overlap(left, right) ==
            (left.HasModifiers || right.HasModifiers || left.HasMouse && right.HasMouse || right.TextInput != null ||
                left.Inputs.Any(key => right.Inputs.Contains(key))))),
            "Keyboard overlap sets preserve exact key intersections and existing modifier, pointer and text exclusivity");

        using (var receiver = Make(folder, "input-held", "Repeat cadence receiver"))
        using (var alternate = Make(folder, "input-held-alternate", "Alternate contention receiver"))
        {
            var holder = new RepeatWorker();
            var waiting = new RepeatWorker();
            var disjoint = new RepeatWorker();
            var ledger = new RunJournal();
            var run = ledger.Create(1, null, null, RunSource.Task, 50, 0, 1, waiting);
            try
            {
                var action = ActionSequence.Parse("K");
                if (!holder.Start(TargetBinding.Create(receiver.Handle), action, 100, 0, 0, Stopwatch.GetTimestamp(), continuousHold: true) ||
                    !Wait(() => holder.State.Holding, 850))
                    throw new InvalidOperationException("The contention fixture did not hold its first key.");
                if (!waiting.Start(TargetBinding.Create(receiver.Handle), action, 50, 0, 1, Stopwatch.GetTimestamp(), onCompleted: run.Finish) ||
                    !Wait(() => waiting.LatestDiagnostics().LastWait == ClickOutcome.InputHeld, 850))
                    throw new InvalidOperationException("The second job did not observe the held key.");
                Start(disjoint, TargetBinding.Create(receiver.Handle), "L", 60, 0, 1);
                if (!Wait(() => disjoint.State.Phase == RunPhase.Complete, 850))
                    throw new InvalidOperationException("The disjoint key did not pass the same-window gate.");
                Thread.Sleep(235);
                receiver.Drain();
                var live = new RunReading(run, Stopwatch.GetTimestamp());
                Require(live.Metrics.InputHeld == 1 && live.Metrics.InputHoldWaitTicks >= WaitClock.Ticks(165) &&
                    RunReport.Status(live.Metrics) == "等待同窗按键释放" && receiver.Read().Count(row => row.StartsWith("256 75 ")) == 1,
                    "A held key is recorded once without repeat probes and a disjoint same-window key can finish during the wait");
                holder.Stop();
                holder.WaitForStop(850);
                if (!Wait(() => run.IsComplete, 900)) throw new InvalidOperationException("The blocked job did not wake on release.");
                receiver.Drain();
                var metrics = run.Read();
                var expected = new[] { "256 75", "256 76", "257 76", "257 75", "256 75", "257 75" };
                Require(receiver.Read().Select(row => String.Join(" ", row.Split(' ').Take(2))).SequenceEqual(expected) &&
                    metrics.End == RunEnd.CountReached && metrics.InputHeld == 1 && metrics.InputHoldWaitTicks > 0 &&
                    RunReport.Csv(new[] { new RunReading(run, Stopwatch.GetTimestamp()) }).Contains("input_hold_waits,input_hold_wait_ms"),
                    "The waiting press follows its peer's release and exports the completed conflict duration separately");

                if (!holder.Start(TargetBinding.Create(receiver.Handle), action, 100, 0, 0, Stopwatch.GetTimestamp(), continuousHold: true) ||
                    !Wait(() => holder.State.Holding, 850))
                    throw new InvalidOperationException("The retarget fixture failed to hold its original key.");
                Start(waiting, TargetBinding.Create(receiver.Handle), "K", 50, 0, 1);
                if (!Wait(() => waiting.LatestDiagnostics().LastWait == ClickOutcome.InputHeld, 850))
                    throw new InvalidOperationException("The retarget fixture did not wait on its original receiver.");
                waiting.SwitchWindow(TargetBinding.Create(alternate.Handle));
                if (!Wait(() => waiting.State.Phase == RunPhase.Complete, 850))
                    throw new InvalidOperationException("Retargeting did not wake the parked worker.");
                alternate.Drain();
                Require(holder.State.Holding && alternate.Read().Length == 2 && alternate.Read()[0].StartsWith("256 75 ") &&
                    alternate.Read()[1].StartsWith("257 75 ") && waiting.LatestDiagnostics().TargetChanges == 1,
                    "Retargeting leaves the old release subscription and sends a matched pair in the new window");
            }
            finally
            {
                holder.Stop();
                waiting.Stop();
                disjoint.Stop();
                holder.WaitForStop(1000);
                waiting.WaitForStop(1000);
                disjoint.WaitForStop(1000);
            }
        }
    }

    private static void CheckDispatchTiming(string folder)
    {
        var timing = new RunDiagnostics();
        timing.RecordDispatch(WaitClock.Ticks(100), WaitClock.Ticks(106), WaitClock.Ticks(125));
        timing.RecordDispatch(WaitClock.Ticks(200), WaitClock.Ticks(202), WaitClock.Ticks(205));
        Require(timing.TimingSamples == 2 && timing.WakeDelayTicks == WaitClock.Ticks(8) &&
            timing.MaxWakeDelayTicks == WaitClock.Ticks(6) && timing.PrepareTicks == WaitClock.Ticks(22) &&
            timing.MaxPrepareTicks == WaitClock.Ticks(19),
            "Dispatch timing records the deadline-to-wake and wake-to-preparation spans independently");
        using (var receiver = Make(folder, "dispatch-preparation", "Dispatch preparation receiver"))
        {
            receiver.Command(31);
            receiver.Drain();
            var worker = new RepeatWorker();
            var journal = new RunJournal();
            var record = journal.Create(1, null, null, RunSource.OneShot, 100, 0, 1, worker);
            try
            {
                if (!worker.Start(TargetBinding.Create(receiver.Handle), ActionSequence.Parse("K"), 100, 0, 1,
                    Stopwatch.GetTimestamp(), onCompleted: record.Finish) || !Wait(() => record.IsComplete, 1650))
                    throw new InvalidOperationException("The delayed receiver did not finish its timing sample.");
                var sampled = record.Read();
                var reports = new[] { new RunReading(record, Stopwatch.GetTimestamp()) };
                Require(sampled.End == RunEnd.CountReached && sampled.TimingSamples == 1 &&
                    sampled.MaxPrepareTicks == sampled.PrepareTicks && sampled.PrepareTicks >= WaitClock.Ticks(35) &&
                    sampled.PrepareTicks + sampled.WakeDelayTicks <= sampled.EndedAt - sampled.StartedAt &&
                    RunReport.Text(reports).Contains("提交准备") && RunReport.Csv(reports).Contains("wake_avg_ms,wake_max_ms,prepare_avg_ms,prepare_max_ms"),
                    "A real native preparation delay appears separately in the run record and its text and CSV exports");
            }
            finally { worker.Stop(); worker.WaitForStop(750); }
        }
    }

    private static void CheckForegroundWaitLoad(string folder)
    {
        using (var receiver = Make(folder, "foreground-load", "Waiting foreground probe receiver"))
        {
            var provider = typeof(Win).GetField("foregroundWindow", BindingFlags.NonPublic | BindingFlags.Static);
            var former = provider.GetValue(null);
            provider.SetValue(null, (Func<IntPtr>)(() => IntPtr.Zero));
            var rows = new List<string> { "sample,mode,background_checks" };
            try
            {
                var target = TargetBinding.Create(receiver.Handle);
                var action = ActionSequence.Parse("K");
                long eager = 0, eventDriven = 0;
                for (var sample = 1; sample <= 3; sample++)
                {
                    var original = CountBackgroundChecks(target, action, false);
                    var current = CountBackgroundChecks(target, action, true);
                    rows.Add(sample + ",regular," + original);
                    rows.Add(sample + ",notified," + current);
                    eager += original;
                    eventDriven += current;
                }
                Require(eventDriven > 0 && eager >= 4 * eventDriven && receiver.Read().Length == 0,
                    "Twelve inactive foreground-only jobs make fewer probes with notifications enabled without sending input");
            }
            finally { provider.SetValue(null, former); }
            File.WriteAllLines(Path.Combine(folder, "foreground-wait-load.csv"), rows);
        }
    }

    private static void CheckSenderKeyboardCache(string folder)
    {
        var scanCodes = typeof(WindowSender).GetField("scanCodes", BindingFlags.Instance | BindingFlags.NonPublic);
        var mapped = typeof(WindowSender).GetField("mapped", BindingFlags.Instance | BindingFlags.NonPublic);
        var keys = typeof(WindowSender).GetField("keys", BindingFlags.Instance | BindingFlags.NonPublic);
        var prepared = typeof(WindowSender).GetField("preparedKeyboardStep", BindingFlags.Instance | BindingFlags.NonPublic);
        using (var receiver = Make(folder, "sender-cache", "Gesture receiver"))
        using (var cancel = new CancellationTokenSource())
        using (var pause = new WaitFlag(false))
        using (var change = new WaitFlag(false))
        using (var pace = new WaitFlag(false))
        using (var clock = new WaitClock(cancel.Token, pause, change, pace, null))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var current = target.Resolve();
            var sender = new WindowSender(clock);
            try
            {
                long started;
                var move = sender.Send(target, current, ActionSequence.Parse("移动鼠标 @35px,26px").Steps[0], 30, 0, false, 0, null, out started);
                var wheel = sender.Send(target, current, ActionSequence.Parse("滚轮上 @35px,26px").Steps[0], 30, 0, false, 0, null, out started);
                receiver.Drain();
                var pulses = receiver.Read();
                Require(move == ClickOutcome.Sent && wheel == ClickOutcome.Sent && keys.GetValue(sender) == null &&
                    pulses.Select(row => row.Split(' ')[0]).SequenceEqual(new[] { "512", "522" }),
                    "Native hover and wheel output leave the release buffer unallocated");
                var click = sender.Send(target, current, ActionSequence.Parse("左键").Steps[0], 30, 0, false, 0, null, out started);
                receiver.Drain();
                var onPointer = receiver.Read();
                Require(click == ClickOutcome.Sent && scanCodes.GetValue(sender) == null && mapped.GetValue(sender) == null &&
                    onPointer.Any(row => row.StartsWith("513 ")) && onPointer.Any(row => row.StartsWith("514 ")),
                    "A real mouse-only sender posts balanced input without allocating either keyboard mapping array");
                var buffer = keys.GetValue(sender);
                var key = ActionSequence.Parse("K").Steps[0];
                var afterEdit = sender.Send(target, current, key, 30, 0, false, 0, null, out started);
                var codes = scanCodes.GetValue(sender);
                var flags = mapped.GetValue(sender);
                var repeated = sender.Send(target, current, key, 30, 0, false, 0, null, out started);
                receiver.Drain();
                var native = receiver.Read();
                Require(afterEdit == ClickOutcome.Sent && repeated == ClickOutcome.Sent && codes != null && flags != null &&
                    ReferenceEquals(codes, scanCodes.GetValue(sender)) && ReferenceEquals(flags, mapped.GetValue(sender)) &&
                    native.Count(row => row.StartsWith("256 75 ")) == 2 && native.Count(row => row.StartsWith("257 75 ")) == 2,
                    "The first keyboard action builds its layout cache and later actions reuse it with balanced native messages");
                Require(buffer != null && ReferenceEquals(buffer, keys.GetValue(sender)),
                    "The first held input prepares one release buffer that subsequent mouse and keyboard presses share");
                using (var other = Make(folder, "sender-packet-rebind", "Rebound keyboard packet receiver"))
                {
                    var chord = ActionSequence.Parse("Alt+K").Steps[0];
                    var rebound = TargetBinding.Create(other.Handle);
                    var offset = receiver.Read().Length;
                    var original = sender.Send(target, current, chord, 20, 0, false, 0, null, out started);
                    var redirected = sender.Send(rebound, rebound.Resolve(), chord, 20, 0, false, 0, null, out started);
                    receiver.Drain();
                    other.Drain();
                    var expected = new[] { "260 18", "260 75", "261 75", "261 18" };
                    Func<string, string> signature = row => String.Join(" ", row.Split(' ').Take(2));
                    Require(original == ClickOutcome.Sent && redirected == ClickOutcome.Sent &&
                        ReferenceEquals(prepared.GetValue(sender), chord) &&
                        receiver.Read().Skip(offset).Select(signature).SequenceEqual(expected) &&
                        other.Read().Select(signature).SequenceEqual(expected),
                        "A cached Alt chord retains native system-key flags and routes both releases to the current window after rebinding");
                }
            }
            finally { sender.Finish(); }
        }
    }

    private static void CheckReceiverProbeCache(string folder)
    {
        const string fixture = "receiver-probe-cache";
        var ready = Path.Combine(folder, fixture + ".text");
        using (var receiver = Make(folder, fixture, "Receiver probe fixture"))
        using (var cancel = new CancellationTokenSource())
        using (var pause = new WaitFlag(false))
        using (var change = new WaitFlag(false))
        using (var pace = new WaitFlag(false))
        using (var clock = new WaitClock(cancel.Token, pause, change, pace, null))
        {
            receiver.Command(13);
            if (!Wait(() => File.Exists(ready), 5000)) throw new InvalidOperationException("The probe child did not initialize.");
            receiver.Drain();
            var target = TargetBinding.Create(receiver.Handle);
            var identity = target.Resolve();
            var rootStep = ActionSequence.Parse("移动鼠标 @18px,85px").Steps[0];
            var childStep = ActionSequence.Parse("移动鼠标 @52px,51px").Steps[0];
            IntPtr keys, root, child;
            ScreenPoint local;
            if (!target.Destinations(identity, rootStep, out keys, out root, out local) ||
                !target.Destinations(identity, childStep, out keys, out child, out local) || root != receiver.Handle || child == root)
                throw new InvalidOperationException("The probe fixture needs distinct root and child destinations.");

            var offset = receiver.Read().Length;
            var sender = new WindowSender(clock);
            try
            {
                long began;
                for (var index = 0; index < 24; index++)
                {
                    if (sender.Send(target, identity, index % 2 == 0 ? rootStep : childStep, 35, 0, false, 0, null, out began)
                        != ClickOutcome.Sent) throw new InvalidOperationException("A healthy alternating receiver rejected a pulse.");
                }
                receiver.Drain();
                var observations = receiver.Read().Skip(offset).ToArray();
                var rootChecks = observations.Count(row => row == "probe root");
                var childChecks = observations.Count(row => row == "probe child");
                Require(rootChecks > 0 && childChecks > 0 && rootChecks + childChecks < 8 &&
                    observations.Count(row => row.StartsWith("512 ")) == 12 &&
                    observations.Count(row => row == "move child") == 12,
                    "Alternating two native receivers checks each exact route and avoids a health query on every pulse");

                Thread.Sleep(225);
                receiver.Command(15);
                receiver.Drain();
                var busy = sender.Send(target, identity, rootStep, 35, 0, false, 0, null, out began);
                Thread.Sleep(85);
                receiver.Drain();
                Require(busy == ClickOutcome.Busy && receiver.Read().Skip(offset).Count(row => row.StartsWith("512 ")) == 12,
                    "The same receiver is checked again after health expiry and receives no pulse while its queue is blocked");
            }
            finally { sender.Finish(); }
        }
        var delay = typeof(WindowSender).GetMethod("FirstProbeDelay", BindingFlags.Static | BindingFlags.NonPublic);
        var delays = Enumerable.Range(0, 12).Select(index => (int)delay.Invoke(null,
            new object[] { new IntPtr(0x44022 + index * 2) })).ToArray();
        Require(delays.Min() >= 117 && delays.Max() <= 210 && delays.Max() - delays.Min() >= 60,
            "First health renewals distribute neighboring window handles across the existing maximum freshness window");
    }

    private static void CheckStopAfterRound(string folder)
    {
        using (var receiver = Make(folder, "round-stop", "Round stop receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var worker = new RepeatWorker();
            try
            {
                const string orderedRound = "K [按住 180ms]\r\n160ms J";
                Start(worker, target, orderedRound, 620, 0, 0);
                if (!Wait(() => receiver.Read().Length != 0, 850) || !worker.ApplyRoundStop(worker.ReadControls()))
                    throw new InvalidOperationException("Could not request a stop during the first held key.");
                worker.WaitForStop(1600);
                receiver.Drain();
                var first = receiver.Read();
                Require(worker.LatestDiagnostics().End == RunEnd.RoundFinished && worker.State.Count == 1 &&
                    !worker.RoundStopPending && first.Select(row => String.Join(" ", row.Split(' ').Take(2))).SequenceEqual(
                        new[] { "256 75", "257 75", "256 74", "257 74" }),
                    "A stop requested during a hold finishes exactly the remaining steps and key release of that round");

                Start(worker, target, "K", 400, 330, 0);
                if (!worker.ApplyRoundStop(worker.ReadControls()))
                    throw new InvalidOperationException("Could not request stop during the opening delay.");
                worker.WaitForStop(850);
                receiver.Drain();
                Require(worker.LatestDiagnostics().End == RunEnd.RoundFinished && worker.State.Count == 0 &&
                    receiver.Read().Length == first.Length, "Stopping at a round boundary before the first round starts emits no input");

                Start(worker, target, "K", 1100, 0, 0);
                if (!Wait(() => worker.State.Count == 1, 750) || !worker.ApplyRoundStop(worker.ReadControls()))
                    throw new InvalidOperationException("Could not request a stop in the idle gap between rounds.");
                worker.WaitForStop(850);
                receiver.Drain();
                var gap = receiver.Read();
                Require(worker.LatestDiagnostics().End == RunEnd.RoundFinished && worker.State.Count == 1 &&
                    gap.Length == first.Length + 2, "A stop during the interval between rounds never starts the next round");

                Start(worker, target, orderedRound, 620, 0, 0);
                if (!Wait(() => receiver.Read().Length > gap.Length, 850) || !worker.ApplyRoundStop(worker.ReadControls()))
                    throw new InvalidOperationException("Could not arm the round before testing the emergency stop.");
                worker.Stop(RunEnd.Emergency);
                worker.WaitForStop(850);
                receiver.Drain();
                var emergency = receiver.Read();
                Require(worker.LatestDiagnostics().End == RunEnd.Emergency && worker.State.Count == 0 &&
                    emergency.Length == gap.Length + 2 && emergency.Last().StartsWith("257 75 "),
                    "Emergency stop overrides a queued round stop and releases the current press without sending later steps");

                Start(worker, target, orderedRound, 620, 0, 0);
                if (!Wait(() => receiver.Read().Length > emergency.Length, 850) || !worker.ApplyRoundStop(worker.ReadControls()))
                    throw new InvalidOperationException("Could not arm the round before changing its script.");
                worker.SwitchAction(ActionSequence.Parse("L"));
                worker.WaitForStop(850);
                receiver.Drain();
                var replaced = receiver.Read();
                Require(worker.LatestDiagnostics().End == RunEnd.RoundFinished && replaced.Length == emergency.Length + 2 &&
                    replaced.Last().StartsWith("257 75 "),
                    "Changing an action during a queued round stop releases the current press without starting the replacement");

                Start(worker, target, orderedRound, 550, 0, 2);
                if (!Wait(() => receiver.Read().Length > replaced.Length, 850))
                    throw new InvalidOperationException("Could not observe the first press before cancelling a round stop.");
                var request = worker.ReadControls();
                Require(request.RoundStop == RoundStopAction.Request && worker.ApplyRoundStop(request),
                    "A two-round run can queue its first round to stop");
                var undo = worker.ReadControls();
                Require(undo.RoundStop == RoundStopAction.Cancel && worker.ApplyRoundStop(undo) &&
                    !worker.RoundStopPending && !worker.ApplyRoundStop(undo),
                    "Cancelling a queued round stop is reversible and a repeated cancel cannot become a stop");
                worker.WaitForStop(1850);
                receiver.Drain();
                var continued = receiver.Read();
                Require(worker.LatestDiagnostics().End == RunEnd.CountReached && worker.State.Count == 2 &&
                    continued.Skip(replaced.Length).Select(row => String.Join(" ", row.Split(' ').Take(2))).SequenceEqual(
                        new[] { "256 75", "257 75", "256 74", "257 74", "256 75", "257 75", "256 74", "257 74" }),
                    "Undoing the round stop preserves both native rounds and the original count limit");

                Start(worker, target, "K", 400, 300, 1);
                Require(!worker.ApplyPause(request) && !worker.ApplyStop(request) && !worker.ApplyRoundStop(request),
                    "Commands from an ended run cannot change the replacement on the same worker");
                worker.WaitForStop(1000);
                receiver.Drain();
                Require(worker.LatestDiagnostics().End == RunEnd.CountReached && receiver.Read().Length == continued.Length + 2,
                    "The replacement still delivers its intended native pair after stale controls");

                Start(worker, target, "K", 400, 350, 0);
                worker.SetManualPause(true);
                var beforePausedStop = receiver.Read().Length;
                var paused = worker.ReadControls();
                if (!worker.ApplyRoundStop(paused)) throw new InvalidOperationException("Could not stop a paused run between rounds.");
                worker.WaitForStop(900);
                receiver.Drain();
                Require(paused.ManuallyPaused && worker.LatestDiagnostics().End == RunEnd.RoundFinished &&
                    worker.State.Count == 0 && receiver.Read().Length == beforePausedStop,
                    "A round stop during a paused opening delay ends immediately without sending an action");
            }
            finally
            {
                worker.Stop();
                worker.WaitForStop(950);
            }
        }
    }

    private static long CountBackgroundChecks(TargetBinding target, ActionSequence action, bool notifications)
    {
        var workers = Enumerable.Range(0, 12).Select(index => new RepeatWorker()).ToArray();
        try
        {
            var start = Stopwatch.GetTimestamp();
            foreach (var worker in workers)
                if (!worker.Start(target, action, 100, 0, 1, start,
                    foregroundOnly: true, foregroundNotifications: notifications))
                    throw new InvalidOperationException("A background probe worker did not start.");
            if (!Wait(() => workers.All(worker => worker.State.Phase == RunPhase.Waiting), 1250))
                throw new InvalidOperationException("The background probe workers did not reach waiting.");
            Thread.Sleep(850);
        }
        finally
        {
            foreach (var worker in workers) worker.Stop();
            foreach (var worker in workers) worker.WaitForStop(900);
        }
        return workers.Sum(worker => worker.LatestDiagnostics().Background);
    }

    private static void CheckLiveSchedule(string folder)
    {
        using (var receiver = Make(folder, "live-schedule", "Repeat cadence receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            var worker = new RepeatWorker();
            Require(worker.Start(target, ActionSequence.Parse("K"), 70, 0, 1, Stopwatch.GetTimestamp(), hold: 250),
                "fixture timed hold start");
            Require(Wait(() => receiver.Read().Length == 1, 600), "fixture observes a down without up");
            worker.SwitchInterval(25);
            worker.SwitchHold(80, false);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 750), "fixture timed hold completes");
            var rows = receiver.Read();
            Require(rows.Length == 2 && Milliseconds(PacketTime(rows[1]) - PacketTime(rows[0])) >= 238,
                "Changing the interval or timed hold during a down phase preserves the current hold");

            Start(worker, target, "J", 90, 0, 0);
            Require(Wait(() => worker.State.Count >= 2, 800), "fixture indefinite count advances");
            worker.SwitchLimit(1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 700) && worker.State.Count >= 2,
                "A new finite count limit completes the live run without clearing completed actions");

            Require(worker.Start(target, ActionSequence.Parse("K"), 60, 0, 0, Stopwatch.GetTimestamp(), continuousHold: true),
                "fixture continuous hold start");
            Require(Wait(() => worker.State.Holding, 750), "fixture active continuous hold");
            worker.TogglePause();
            Require(Wait(() => worker.State.Phase == RunPhase.Paused, 450), "fixture manual pause");
            worker.SwitchSchedule(0, 1);
            Require(Wait(() => worker.State.Phase == RunPhase.Complete, 1450) && worker.State.Detail == "已到运行时限",
                "Applying a time limit to an existing paused job uses the original wall-clock run start");

            var start = receiver.Read().Length;
            Require(worker.Start(target, ActionSequence.Parse("K"), 40, 0, 0, Stopwatch.GetTimestamp(), continuousHold: true),
                "fixture continuous hold for system pause");
            Require(Wait(() => worker.State.Holding, 700), "fixture shows active hold before system pause");
            worker.SetSystemPause(true);
            var paused = Wait(() => worker.State.PausedForSystem, 650);
            receiver.Drain();
            Require(paused && receiver.Read().Length == start + 2,
                "System pause immediately releases a held key and reports its own pause state");
            worker.SetManualPause(true);
            worker.SetSystemPause(false);
            Thread.Sleep(120);
            Require(worker.State.Phase == RunPhase.Paused && !worker.State.PausedForSystem && receiver.Read().Length == start + 2,
                "Restoring the system session preserves an independent manual pause");
            worker.Stop();
            worker.WaitForStop(800);

            var beforeReleasedTrigger = receiver.Read().Length;
            Require(worker.Start(target, ActionSequence.Parse("K"), 40, 0, 0, Stopwatch.GetTimestamp(),
                trigger: GlassClicker.Shortcut.Parse("Ctrl+Alt+F24")), "fixture for held shortcut without the physical key down");
            Require(Wait(() => worker.State.Phase == RunPhase.Stopped, 700) && worker.State.Detail == "已松开快捷键" &&
                receiver.Read().Length == beforeReleasedTrigger,
                "Hold-to-run stops in the worker when the physical trigger is no longer down");
        }
    }

    private static void CheckRecovery(string folder)
    {
        var file = Path.Combine(folder, "recovery.clicker.json");
        var layout = new SavedLayout { Version = 1, Shortcut = "F10", HubLeft = 100, Jobs = new List<SavedJob> {
            new SavedJob { Count = 3, Interval = 45.125m, Action = "K", ForegroundOnly = true, LostWindowSeconds = 7,
                Left = 220, Top = 120, Target = new SavedTarget { Title = "Private caption", Image = "C:\\Private.exe" } } } };
        LayoutFile.WriteSession(file, layout);
        layout.HubLeft = 200;
        LayoutFile.WriteSession(file, layout);
        File.WriteAllText(file, "{broken");
        bool recovered;
        var backup = LayoutFile.ReadSession(file, out recovered);
        LayoutFile.WriteSession(file, layout);
        Require(recovered && backup.HubLeft == 100 && backup.Jobs[0].ForegroundOnly && backup.Jobs[0].LostWindowSeconds == 7 &&
            LayoutFile.Read(file).HubLeft == 200 && LayoutFile.Read(file + ".bak").HubLeft == 100,
            "Damaged layout falls back to the previous valid version and repair preserves that backup");

        var profilesPath = Path.Combine(folder, "profiles");
        Directory.CreateDirectory(profilesPath);
        var profiles = new ProfileStore(profilesPath);
        LayoutFile.WriteNew(profiles.FilePath("QA"), layout);
        var duplicate = profiles.Duplicate("QA");
        var renamed = profiles.Rename(duplicate, "qa copy");
        profiles.Remove(renamed);
        profiles = new ProfileStore(profilesPath);
        var restored = profiles.RestoreRemoved();
        var exported = Path.Combine(folder, "portable-profile.clicker.json");
        profiles.Export(restored, exported, true);
        var portable = LayoutFile.Read(exported);
        Require(!ProfileStore.ValidName("COM¹.test") && profiles.Names().Length == 2 && restored == renamed &&
            portable.Portable && portable.HubLeft == null && portable.Jobs[0].Target == null &&
            portable.Jobs[0].Interval == 45.125m && portable.Jobs[0].ForegroundOnly,
            "Profile copy, rename, restart-safe undo and portable export preserve rules while removing window identity");
        var settingsPath = Path.Combine(folder, "recovery.settings.json");
        var settings = new AppSettings { InterfaceSoundVolume = 28, GroupPauseHotkey = "Ctrl+Alt+F7" };
        LayoutFile.WriteSession(settingsPath, settings);
        settings.InterfaceSoundVolume = 60;
        LayoutFile.WriteSession(settingsPath, settings);
        File.WriteAllText(settingsPath, "null");
        var recoveredSettings = LayoutFile.ReadSessionSettings(settingsPath, out recovered);
        Require(recovered && recoveredSettings.InterfaceSoundVolume == 28 && recoveredSettings.GroupPauseHotkey == "Ctrl+Alt+F7",
            "Settings recovery handles empty documents and keeps configured shortcut and audio volume");

        var archive = Path.Combine(folder, "all-profiles.zip");
        var targetStore = new ProfileStore(Path.Combine(folder, "archive-restore"));
        var exportedCount = ProfileArchive.Export(profiles, archive, true);
        var restoredArchive = ProfileArchive.Restore(targetStore, archive);
        var secondRestore = ProfileArchive.Restore(targetStore, archive);
        Require(exportedCount == 2 && restoredArchive.Restored == 2 && secondRestore.Existing == 2 &&
            restoredArchive.Error == null && secondRestore.Error == null && targetStore.Names().Length == 2 &&
            targetStore.Names().All(name => targetStore.Read(name).Portable && targetStore.Read(name).Jobs[0].Target == null),
            "A portable library backup restores each profile and does not duplicate entries on retry");
        CheckArchiveStorage(folder);

        var queued = Path.Combine(folder, "queued.clicker.json");
        var saver = new SessionSaveQueue(queued, null);
        for (var index = 0; index < 24; index++)
            saver.Enqueue(new SavedLayout { Version = 1, Shortcut = "F10", HubLeft = index, Jobs = new List<SavedJob>() });
        saver.WriteNow(new SavedLayout { Version = 1, Shortcut = "F10", HubLeft = 400, Jobs = new List<SavedJob>() });
        Thread.Sleep(120);
        Require(LayoutFile.Read(queued).HubLeft == 400, "A pending autosave cannot overwrite a newer explicit write");
    }

    private static void CheckArchiveStorage(string folder)
    {
        var malformed = Path.Combine(folder, "incomplete-library.zip");
        using (var archive = ZipFile.Open(malformed, ZipArchiveMode.Create))
        {
            PutArchiveText(archive, "arcglow-profiles.json", "{\"Version\":1,\"Names\":[\"原名称\",\"缺少原文\"]}");
            PutArchiveText(archive, "profiles/0000.clicker.json", "{");
            PutArchiveText(archive, "profiles/substitute.clicker.json", "{}");
        }
        var target = new ProfileStore(Path.Combine(folder, "archive-storage-target"));
        var refused = false;
        try { ProfileArchive.Restore(target, malformed); }
        catch (FormatException error) { refused = error.Message.Contains("缺少所需条目"); }
        Require(refused && target.Names().Length == 0,
            "Restore validates late ZIP entry metadata before parsing early profiles or touching the destination");

        var sourcePath = Path.Combine(folder, "archive-storage-source");
        Directory.CreateDirectory(sourcePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target.FilePath("同一名称")));
        var source = new ProfileStore(sourcePath);
        var unicode = "// " + String.Concat(Enumerable.Repeat("中😀 ", 750)) + "\nK";
        LayoutFile.Write(source.FilePath("同一名称"), ArchiveFixture(unicode));
        LayoutFile.Write(source.FilePath("同一名称 (2)"), ArchiveFixture("L"));
        LayoutFile.Write(source.FilePath("尾项"), ArchiveFixture("右键"));
        LayoutFile.Write(target.FilePath("同一名称"), ArchiveFixture("A"));
        var path = Path.Combine(folder, "mixed-library.zip");
        var count = ProfileArchive.Export(source, path, false);
        using (var archive = ZipFile.OpenRead(path))
        {
            var lengths = archive.Entries.Where(entry => entry.FullName.StartsWith("profiles/", StringComparison.Ordinal))
                .Select(entry => entry.Length).ToArray();
            Require(count == 3 && lengths.Max() - lengths.Min() > 4500,
                "The archive writer keeps the actual lengths of alternating long and short UTF-8 profiles");
        }
        var first = ProfileArchive.Restore(target, path);
        Require(first.Error == null && first.Restored == 3 && target.Read("同一名称 (3)").Jobs.Single().Action == unicode &&
            target.Read("同一名称 (2)").Jobs.Single().Action == "L" && target.Read("同一名称").Jobs.Single().Action == "A" &&
            target.Read("尾项").Jobs.Single().Action == "右键",
            "Restoring mixed-size entries preserves their UTF-8 and reserves the original titles of incoming profiles");
        var legacy = target.FilePath("同一名称 (2)");
        var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
        var contents = File.ReadAllText(legacy);
        var ordered = (IDictionary<string, object>)serializer.DeserializeObject(contents);
        var reordered = new Dictionary<string, object>();
        foreach (var property in ordered.Reverse()) reordered.Add(property.Key, property.Value);
        File.WriteAllText(legacy, "\r\n" + contents + "\r\n");
        var second = ProfileArchive.Restore(target, path);
        Require(second.Restored == 0 && second.Existing == 3 && second.Error == null && target.Names().Length == 4 &&
            LayoutFile.MatchesProfileJson(legacy, serializer.Serialize(reordered)),
            "Restoring again recognizes exact JSON and variants in whitespace or property order without making copies");
    }

    private static SavedLayout ArchiveFixture(string action)
    {
        return new SavedLayout { Version = 1, Shortcut = "F10",
            Jobs = new List<SavedJob> { new SavedJob { Action = action, Interval = 75, Count = 1 } } };
    }

    private static void PutArchiveText(ZipArchive archive, string name, string value)
    {
        using (var stream = archive.CreateEntry(name).Open())
        using (var writer = new StreamWriter(stream)) writer.Write(value);
    }

    private static long PacketTime(string row) { return Int64.Parse(row.Split(' ')[3]); }

    private static void CheckAuthoredActionSource(string folder)
    {
        var mixed = "　重复 ２ 次 ｛\r\n  输入 \"＋；｝//\\\"Q\"；A\r  等待 ５ms // 注释\n｝";
        var written = ActionSequence.Parse(mixed);
        Require(written.Source == mixed && written.Steps.Length == 6 && written.Steps[0].TextInput == "＋；｝//\"Q" &&
            written.Steps[1].Chord == "A" && written.Steps[2].Delay == 5 && written.Location(2).Line == 3 &&
            written.Location(2).Column == 3 && written.Location(4).Start == written.Location(1).Start,
            "Mixed line endings keep exact positions and fullwidth syntax outside a Unicode literal with escaped quotes");
        const string source = "// Layout note\r\n等待 10ms\r\n重复 2 次 { // left block }\r\n    K // mapped key\r\n" +
            "    输入 \"https://example.test/；😀\"\r\n}\r\n重复 2 次 { J }\r\n";
        var sequence = ActionSequence.Parse(source);
        Require(sequence.Source == source && sequence.Steps.Length == 7 && sequence.Steps[4].TextInput == "https://example.test/；😀",
            "Comments leave quoted slashes and punctuation intact while the exact authored source is retained");
        Require(sequence.Location(1).Start == sequence.Location(3).Start && sequence.Location(3).Line == 4 &&
            sequence.Location(3).Column == 5 && source.Substring(sequence.Location(3).Start, sequence.Location(3).Length) == "K",
            "Two expanded occurrences have the same physical source coordinate");
        var replacement = ActionSequence.Parse("F2").Steps[0];
        var shared = sequence.ReplaceOccurrence(1, replacement, true);
        var sharedSteps = ActionSequence.Parse(shared).Steps;
        Require(shared.Contains("    F2 // mapped key") && shared.Contains("重复 2 次 { // left block }") &&
            sharedSteps[1].Chord == "F2" && sharedSteps[3].Chord == "F2",
            "Editing a source token updates all its occurrences and keeps its comment");
        var localized = sequence.ReplaceOccurrence(3, replacement, false);
        var localizedSteps = ActionSequence.Parse(localized).Steps;
        Require(localized.StartsWith("// Layout note\r\n等待 10ms\r\n") && localized.EndsWith("重复 2 次 { J }\r\n") &&
            localizedSteps[1].Chord == "K" && localizedSteps[3].Chord == "F2",
            "Changing one occurrence expands only its original group and leaves unrelated source untouched");
        var inserted = sequence.Steps.ToList();
        inserted.Insert(5, replacement);
        var rearranged = sequence.Rewrite(inserted);
        Require(rearranged.Contains("重复 2 次 { // left block }") && rearranged.Contains("F2\r\n重复 2 次 { J }") &&
            ActionSequence.Parse(rearranged).Steps.Select(step => step.Line).SequenceEqual(inserted.Select(step => step.Line)),
            "Inserting at a group boundary retains both surrounding blocks and produces the intended sequence");
        var wrapped = sequence.WrapRepeat(5, 2, 3);
        Require(wrapped != null && wrapped.Contains("重复 3 次 {\r\n    重复 2 次 { J }") &&
            ActionSequence.Parse(wrapped).Steps.Length == 11, "Repeating whole source groups wraps them without flattening their contents");

        var maxText = ActionSequence.Parse("重复 64 次 { 输入 \"" + new string('字', 100) + "\" }");
        Require(maxText.Steps.Length == 64 && maxText.Text.Length > ActionSequence.MaxTextLength &&
            maxText.Source.Length < 140, "A bounded compact script can expand past the old expanded-text limit");
        var path = Path.Combine(folder, "authored-actions.clicker.json");
        LayoutFile.Write(path, new SavedLayout { Version = 1, Shortcut = "F8", Jobs = Enumerable.Range(0, 3).Select(index =>
            new SavedJob { Color = index, Interval = 50, Count = 2, Action = index == 2 ? maxText.Source : source }).ToList() });
        var jobs = LayoutFile.Read(path).Jobs;
        Require(jobs[0].Action == source && jobs[2].Action == maxText.Source && jobs[2].CompiledAction.Steps.Length == 64,
            "Saved layouts preserve original whitespace, comments, nested groups and compact inputs");
        Require(ReferenceEquals(jobs[0].CompiledAction, jobs[1].CompiledAction) && !File.ReadAllText(path).Contains("CompiledAction"),
            "Identical job sources share one in-memory parse without adding compiled data to the file");
        ActionSyntaxException malformed = null;
        ActionSyntaxException unclosed = null;
        try { ActionSequence.Parse("K\r\n  ???\nJ"); }
        catch (ActionSyntaxException error) { malformed = error; }
        try { ActionSequence.Parse("K\n  重复 2 次 {\nJ"); }
        catch (ActionSyntaxException error) { unclosed = error; }
        Require(malformed != null && malformed.Location.Start == 5 && malformed.Location.Line == 2 &&
            malformed.Location.Column == 3 && malformed.Location.Length == 3 &&
            unclosed != null && unclosed.Location.Start == 4 && unclosed.Location.Line == 2,
            "Invalid tokens and an unclosed loop report their physical source location");
    }

    private static void CheckWindowReconstruction(string folder)
    {
        const string title = "ArcGlow reconstruction fixture";
        using (var original = Make(folder, "original", title))
        {
            var target = TargetBinding.Create(original.Handle);
            var pinned = TargetBinding.Create(original.Handle, recover: false);
            var scheduled = target.PinForRun(target.Resolve());
            var pinnedSaved = pinned.Export();
            Require(!pinnedSaved.SameProcessAllowed && !pinnedSaved.RestartAllowed,
                "A learned binding saves both automatic reconnection paths disabled");
            var captured = pinned.Resolve();
            var click = ActionSequence.Parse("左键 @42px,65px").Steps[0];
            IntPtr keys, mouse;
            ScreenPoint location;
            if (!pinned.Destinations(captured, click, out keys, out mouse, out location))
                throw new InvalidOperationException("The fixture explicit target could not be resolved");
            pinned.RememberReceiver(click.Anchor.Value, mouse, new ScreenPoint(location.X + 10, location.Y));
            Require(!pinned.Destinations(captured, click, out keys, out mouse, out location),
                "A guarded step refuses to post when its child-local geometry differs from the accepted point");
            var pinnedForSchedule = pinned.PinForRun(captured);
            Require(pinnedForSchedule != null && !pinnedForSchedule.Destinations(captured, click, out keys, out mouse, out location),
                "A scheduled binding preserves existing guarded mouse destinations");
            original.Command(20);
            Require(Wait(() => Win.Title(original.Handle).EndsWith(" (work in progress)", StringComparison.Ordinal), 1300),
                "fixture updates its own title");
            var file = Path.Combine(folder, "temporary-title.clicker.json");
            LayoutFile.Write(file, new SavedLayout { Version = 1, Shortcut = "F8",
                Jobs = new List<SavedJob> { new SavedJob { Action = "K", Interval = 30, Count = 3, Target = target.Export() } } });
            var saved = LayoutFile.Read(file).Jobs[0].Target;
            var roundTrip = TargetBinding.Restore(saved);
            using (var other = Make(folder, "same-title-later", title))
            {
                original.Recreate();
                var worker = new RepeatWorker();
                Start(worker, target, "K", 30, 0, 3);
                Require(Wait(() => worker.State.Phase == RunPhase.Waiting, 1100) && other.Read().Length == 0,
                    "A temporary loss inside a living process does not redirect output to a later same-name process");
                original.Command(19);
                Require(Wait(() => worker.State.Phase == RunPhase.Complete, 2100), "fixture resumed after recreating its window");
                original.Drain();
                Require(target.Window == original.Handle && original.Read().Count(line => line.StartsWith("256 75 ")) == 3 &&
                    other.Read().Length == 0, "The reconstructed window in the original process receives the remaining cycles alone");
                Require(pinned.Resolve() == null && TargetBinding.Restore(pinnedSaved).Resolve() == null,
                    "An inferred binding does not follow a recreated receiver from the same process, including after reopening the script");
                Require(scheduled != null && scheduled.Resolve() == null && target.Resolve() != null &&
                    !scheduled.Export().RestartAllowed && !scheduled.Export().SameProcessAllowed,
                    "A reserved output remains pinned even when its configured target successfully reconnects");
                Require(saved.Title.EndsWith(" (work in progress)", StringComparison.Ordinal) && saved.RecoveryTitle == title &&
                    Wait(() => roundTrip.Resolve() != null, 1250) && roundTrip.Window == original.Handle,
                    "A saved temporary caption retains the original title for reconnecting");
            }
        }
    }

    private static double Milliseconds(long ticks) { return ticks * (1000.0 / Stopwatch.Frequency); }

    private static void CheckLearnedReceivers(string folder)
    {
        const string fixture = "learned";
        var editReady = Path.Combine(folder, fixture + ".text");
        using (var receiver = Make(folder, fixture, "Learned child receiver"))
        {
            receiver.Command(13);
            if (!Wait(() => File.Exists(editReady), 5000))
                throw new InvalidOperationException("The native learned control did not finish creating its edit field.");
            receiver.Drain();
            var learned = TargetBinding.Create(receiver.Handle, recover: false);
            var ordinary = TargetBinding.Create(receiver.Handle);
            const string source = "左键 @42px,51px";
            var step = ActionSequence.Parse(source).Steps[0];
            IntPtr keys, child;
            ScreenPoint local;
            if (!learned.Destinations(learned.Resolve(), step, out keys, out child, out local) || child == receiver.Handle)
                throw new InvalidOperationException("The fixture edit child did not receive the explicit anchor.");
            var originalChild = child;
            learned.RememberReceiver(step.Anchor.Value, child, local);

            var file = Path.Combine(folder, "learned.clicker.json");
            var layout = new SavedLayout { Version = 1, Shortcut = "F8", Jobs = new List<SavedJob>
            {
                new SavedJob { Action = source, Count = 4, Interval = 300, Target = learned.Export() }
            } };
            LayoutFile.Write(file, layout);
            var saved = LayoutFile.Read(file).Jobs[0].Target;
            var reopened = TargetBinding.Restore(saved);
            Require(saved.LearnedClicks.Length == 1 && saved.LearnedClicks[0].Receiver == originalChild.ToInt64() &&
                reopened.Destinations(reopened.Resolve(), step, out keys, out child, out local) && child == originalChild &&
                local.X == saved.LearnedClicks[0].ReceiverX && local.Y == saved.LearnedClicks[0].ReceiverY,
                "A linked profile round-trips the original child and client point through disk");
            saved.SameProcessAllowed = saved.RestartAllowed = true;
            var flags = TargetBinding.Restore(saved).Export();
            Require(!flags.SameProcessAllowed && !flags.RestartAllowed,
                "An imported learned receiver cannot override original-window-only recovery");

            receiver.Command(22);
            receiver.Drain();
            Require(!reopened.Destinations(reopened.Resolve(), step, out keys, out child, out local) &&
                ordinary.Destinations(ordinary.Resolve(), step, out keys, out child, out local) && child == originalChild,
                "After reload a shifted native control is blocked only for learned clicks");
            receiver.Command(23);
            receiver.Drain();
            Require(reopened.Destinations(reopened.Resolve(), step, out keys, out child, out local) && child == originalChild,
                "Restoring the same control geometry makes the guarded point available again");

            uint process;
            var thread = Win.Thread(child, out process);
            Require(Win.RetireWindow(child, thread, unchecked((uint)Environment.TickCount)) &&
                !reopened.Destinations(reopened.Resolve(), step, out keys, out child, out local),
                "A recorded control destruction invalidates its route even at the original native handle");
            receiver.Command(14);
            receiver.Command(13);
            receiver.Drain();
            Require(!reopened.Destinations(reopened.Resolve(), step, out keys, out child, out local) &&
                ordinary.Destinations(ordinary.Resolve(), step, out keys, out child, out local) &&
                child != IntPtr.Zero && child != originalChild && child != receiver.Handle,
                "A recreated child at the same geometry cannot receive the reopened learned click");

            var bad = layout.Jobs[0].Target;
            bad.LearnedClicks = new[] { saved.LearnedClicks[0], saved.LearnedClicks[0] };
            var rejected = false;
            try { LayoutFile.ParseLayout(LayoutFile.ProfileJson(layout)); }
            catch (FormatException) { rejected = true; }
            Require(rejected && TargetBinding.Restore(bad) == null,
                "A linked profile with duplicate learned points fails validation without weakening the binding");
            layout.Portable = true;
            var portable = LayoutFile.ParseLayout(LayoutFile.ProfileJson(layout));
            Require(portable.Jobs[0].Target == null && portable.Jobs[0].Action == source,
                "A portable profile discards local receiver provenance and preserves the action");
        }
    }

    private static void CheckAdvancedTiming(Connection receiver, TargetBinding binding)
    {
        var worker = new RepeatWorker();
        var starting = receiver.Read().Length;
        var timer = Stopwatch.StartNew();
        worker.Start(binding, ActionSequence.Parse("K"), 25, 0, 10, Stopwatch.GetTimestamp(), 0, false, 50);
        if (!Wait(() => worker.State.Phase == RunPhase.Complete, 2600)) throw new InvalidOperationException("Variable timing stalled");
        Require(timer.ElapsedMilliseconds >= 280 && receiver.Read().Skip(starting).Count(row => row.StartsWith("256 75 ")) == 10,
            "Variable interval adds delay without changing the finite output count");

        starting = receiver.Read().Length;
        worker.Start(binding, ActionSequence.Parse("右键"), 100, 0, 0, Stopwatch.GetTimestamp(), 0, true, 0, 1);
        if (!Wait(() => worker.State.Holding, 900)) throw new InvalidOperationException("Timed mouse hold did not begin");
        worker.TogglePause();
        if (!Wait(() => worker.State.Phase == RunPhase.Paused, 450)) throw new InvalidOperationException("Timed job did not pause");
        Require(Wait(() => worker.State.Phase == RunPhase.Complete, 1500) && worker.State.Detail == "已到运行时限" &&
            receiver.Read().Skip(starting).Count(row => row.StartsWith("516 ")) == 1 &&
            receiver.Read().Skip(starting).Count(row => row.StartsWith("517 ")) == 1,
            "Run limit expires during pause with exactly one press and release");
    }

    private static void Soak(string folder, int milliseconds)
    {
        using (var receiver = Make(folder, "soak", "Repeat endurance receiver"))
        {
            var target = TargetBinding.Create(receiver.Handle);
            receiver.Command(3);
            if (!Wait(() => !Win.IsWindowVisible(receiver.Handle), 1600)) throw new InvalidOperationException("soak fixture did not hide");
            var worker = new RepeatWorker();
            Start(worker, target, "K", 22, 0, 0);
            var watch = Stopwatch.StartNew();
            var previous = 0L;
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                Thread.Sleep(1000);
                var current = worker.State.Count;
                if (current < previous + 15 || !worker.State.Running) throw new InvalidOperationException("repeat delivery stalled");
                previous = current;
            }
            worker.Stop();
            worker.WaitForStop(1000);
            receiver.Drain();
            var completed = worker.State.Count;
            var rows = receiver.Read();
            Require((rows.Length == completed * 2 || rows.Length == (completed + 1) * 2) &&
                rows.Count(row => row.StartsWith("256 ")) == rows.Count(row => row.StartsWith("257 ")),
                "hidden receiver sustained " + completed + " input cycles in " + watch.ElapsedMilliseconds + " ms with balanced key releases");
        }
    }

    private static void Start(RepeatWorker engine, TargetBinding window, string keys, int interval, int delay, int count)
    {
        if (!engine.Start(window, ActionSequence.Parse(keys), interval, delay, count, Stopwatch.GetTimestamp()))
            throw new InvalidOperationException("could not start worker");
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        if (label.StartsWith("fixture") || label == "stop responded" || label.IndexOf("did not complete", StringComparison.Ordinal) >= 0 ||
            label == "group timed tasks completed" || label == "test target can be selected") return;
        Checks.Add(label);
    }

    private static bool Wait(Func<bool> check, int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds) { if (check()) return true; Thread.Sleep(20); }
        return check();
    }

    private sealed class Connection : IDisposable
    {
        private readonly Process process;
        private readonly string path;
        private int barriers;
        public IntPtr Handle { get; private set; }
        public Connection(Process process, string path, IntPtr handle) { this.process = process; this.path = path; Handle = handle; }
        public void Command(int value) { PostMessage(Handle, Order, (IntPtr)value, IntPtr.Zero); }
        public void Recreate()
        {
            Command(18);
            var receipt = path + ".reopened";
            if (!Wait(() => File.Exists(receipt) && new FileInfo(receipt).Length != 0, 1900))
                throw new InvalidOperationException("The receiver did not recreate its window.");
            Handle = new IntPtr(Int64.Parse(File.ReadAllText(receipt)));
        }
        public void Drain()
        {
            var barrier = ++barriers;
            var receipt = path + ".drain-" + barrier;
            if (!PostMessage(Handle, Order, (IntPtr)16, (IntPtr)barrier) || !Wait(() => File.Exists(receipt), 700))
                throw new InvalidOperationException("The receiver did not drain its posted messages.");
        }
        public string[] Read()
        {
            using (var file = new FileStream(path + ".log", FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file))
                return reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }
        public void Close()
        {
            if (process.HasExited) return;
            Command(5);
            if (!process.WaitForExit(2500)) { process.Kill(); process.WaitForExit(1000); }
        }
        public void Dispose() { Close(); process.Dispose(); }
    }

    private static Connection Make(string folder, string id, string caption)
    {
        var path = Path.Combine(folder, id);
        var process = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "receiver \"" + path + "\" \"" + caption + "\"") { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (!Wait(() => File.Exists(path + ".id") && new FileInfo(path + ".id").Length > 0, 4500))
        {
            if (!process.HasExited) process.Kill();
            throw new InvalidOperationException("The receiver did not start.");
        }
        return new Connection(process, path, (IntPtr)Int64.Parse(File.ReadAllText(path + ".id")));
    }

    private sealed class Receiver : Form
    {
        private readonly StreamWriter messages;
        private readonly string gameFile;
        private readonly string hostFile;
        private readonly string textFile;
        private readonly string drainPath, queueStallPath;
        private readonly string reopenedPath, originalTitle;
        private readonly List<IntPtr> gameWindows = new List<IntPtr>();
        private bool logCadence;
        private readonly bool logMoves;
        private readonly bool logText;
        private readonly bool logProbes;
        private int nextProbeDelay;
        protected override bool ShowWithoutActivation { get { return true; } }
        public Receiver(string path, string caption)
        {
            Text = caption;
            originalTitle = caption;
            logProbes = caption == "Receiver probe fixture";
            logMoves = caption == "Gesture receiver" || caption == "Step authoring receiver" || logProbes;
            logText = caption == "Text receiver" || caption == "Step authoring receiver";
            logCadence = caption == "Repeat cadence receiver" || logMoves;
            gameFile = path + ".games";
            hostFile = path + ".panel";
            textFile = path + ".text";
            drainPath = path + ".drain-";
            queueStallPath = path + ".stalled";
            reopenedPath = path + ".reopened";
            StartPosition = FormStartPosition.Manual;
            Left = 24; Top = 52; Width = 310; Height = 230;
            messages = new StreamWriter(new FileStream(path + ".log", FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
            Load += (sender, args) =>
            {
                File.WriteAllText(path + ".id.tmp", Handle.ToInt64().ToString());
                File.Move(path + ".id.tmp", path + ".id");
            };
            FormClosed += (sender, args) => { CloseGameWindows(); messages.Dispose(); };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Order)
            {
                switch ((int)m.WParam)
                {
                    case 2: WindowState = FormWindowState.Minimized; break;
                    case 3: Hide(); break;
                    case 4: Thread.Sleep(1850); break;
                    case 5: Close(); break;
                    case 6:
                        FormBorderStyle = FormBorderStyle.None;
                        Bounds = Screen.FromHandle(Handle).Bounds;
                        Activate();
                        break;
                    case 7:
                        FormBorderStyle = FormBorderStyle.Sizable;
                        SetBounds(24, 52, 310, 230);
                        break;
                    case 8:
                        gameWindows.Add(GameWindow.Create("测试整合包 - Minecraft 1.21", 32));
                        File.WriteAllLines(gameFile, gameWindows.Select(handle => handle.ToInt64().ToString()));
                        break;
                    case 9:
                        gameWindows.Add(GameWindow.Create("Minecraft - 识别测试", 440));
                        File.WriteAllLines(gameFile, gameWindows.Select(handle => handle.ToInt64().ToString()));
                        break;
                    case 10: CloseGameWindows(); break;
                    case 11:
                        FormBorderStyle = FormBorderStyle.None;
                        Bounds = Screen.FromHandle(Handle).Bounds;
                        TopMost = true;
                        var card = new Panel { Bounds = new System.Drawing.Rectangle(ClientSize.Width / 2 - 200,
                            ClientSize.Height - 390, 400, 345), AccessibleRole = AccessibleRole.Pane, AccessibleName = "Shell fixture card",
                            BackColor = System.Drawing.Color.White };
                        card.Controls.Add(new Button { Text = "Search", Bounds = new System.Drawing.Rectangle(16, 17, 368, 34) });
                        card.Controls.Add(new Button { Text = "Options", Bounds = new System.Drawing.Rectangle(184, 277, 175, 42) });
                        Controls.Add(card);
                        var screen = card.RectangleToScreen(card.ClientRectangle);
                        File.WriteAllText(hostFile, String.Join(" ", screen.Left, screen.Top, screen.Right, screen.Bottom));
                        break;
                    case 12:
                        var tool = GameWindow.Create("置顶弹层测试", 108, Win.ToolWindow | 8);
                        gameWindows.Add(tool);
                        File.WriteAllText(gameFile + ".popup", tool.ToInt64().ToString());
                        break;
                    case 13:
                        var field = logProbes ? new ProbeEdit(messages.WriteLine) : new TextBox();
                        field.Bounds = new System.Drawing.Rectangle(32, 41, 180, 26);
                        field.Name = "Fixture edit";
                        field.TextChanged += (sender, args) => File.WriteAllText(textFile, field.Text);
                        Controls.Add(field);
                        File.WriteAllText(textFile, "");
                        break;
                    case 14:
                        var edit = Controls.Find("Fixture edit", false).FirstOrDefault();
                        if (edit != null) { Controls.Remove(edit); edit.Dispose(); }
                        break;
                    case 15: nextProbeDelay = 180; break;
                    case 16: File.WriteAllText(drainPath + m.LParam.ToInt32(), "ready"); break;
                    case 18:
                        BeginInvoke(new Action(() =>
                        {
                            Text = originalTitle + " (recreating)";
                            RecreateHandle();
                            File.WriteAllText(reopenedPath, Handle.ToInt64().ToString());
                        }));
                        break;
                    case 19: Text = originalTitle; break;
                    case 20: Text = originalTitle + " (work in progress)"; break;
                    case 21: logCadence = m.LParam != IntPtr.Zero; break;
                    case 22:
                    case 23:
                        var moving = Controls.Find("Fixture edit", false).FirstOrDefault();
                        if (moving != null)
                        {
                            moving.Left += (int)m.WParam == 22 ? 5 : -5;
                            NotifyWinEvent(0x800B, moving.Handle, 0, 0);
                        }
                        break;
                    case 24:
                        NotifyWinEvent(3, Handle, 0, 0);
                        break;
                    case 25:
                        Left += m.LParam.ToInt32();
                        NotifyWinEvent(0x800B, Handle, 0, 0);
                        break;
                    case 26:
                        if (gameWindows.Count != 0) ShowWindow(gameWindows[gameWindows.Count - 1], m.LParam == IntPtr.Zero ? 0 : 8);
                        break;
                    case 27:
                    case 28:
                        var delta = m.LParam.ToInt32();
                        var horizontal = (short)delta;
                        var vertical = (short)(delta >> 16);
                        if ((int)m.WParam == 27)
                            SetBounds(Left + horizontal, Top + vertical, 0, 0, BoundsSpecified.Location);
                        else
                            SetBounds(0, 0, Width + horizontal, Height + vertical, BoundsSpecified.Size);
                        break;
                    case 29:
                    case 30:
                        var changing = Controls.Find("Fixture edit", false).FirstOrDefault();
                        if (changing != null) changing.Visible = (int)m.WParam == 30;
                        break;
                    case 31: nextProbeDelay = 52; break;
                    case 32:
                        File.WriteAllText(queueStallPath, "ready");
                        Thread.Sleep(1550);
                        File.WriteAllText(queueStallPath + ".resumed", "ready");
                        break;
                    case 33:
                        for (var index = 0; index < 5; index++)
                            gameWindows.Add(GameWindow.Create("Click history fixture " + index, 120 + index * 38));
                        File.WriteAllLines(gameFile, gameWindows.Select(handle => handle.ToInt64().ToString()));
                        break;
                    case 34: SetClickCutout(); break;
                    case 35: SetWindowRgn(Handle, IntPtr.Zero, true); break;
                    case 36:
                        gameWindows.Add(GameWindow.Create("Mirrored click receiver", 112, Win.RightToLeftLayout));
                        File.WriteAllLines(gameFile, gameWindows.Select(handle => handle.ToInt64().ToString()));
                        break;
                    case 37:
                        var region = CreateRectRgn(30, 50, 85, 120);
                        if (SetWindowRgn(gameWindows[gameWindows.Count - 1], region, true) == 0)
                        {
                            DeleteObject(region);
                            throw new InvalidOperationException("The mirrored test region could not be applied.");
                        }
                        break;
                    case 38: SetWindowRgn(gameWindows[gameWindows.Count - 1], IntPtr.Zero, true); break;
                    case 39: GameWindow.FillScreen(gameWindows[gameWindows.Count - 1]); break;
                }
                return;
            }
            if (m.Msg == 0 && nextProbeDelay > 0)
            {
                var delay = nextProbeDelay;
                nextProbeDelay = 0;
                Thread.Sleep(delay);
                messages.WriteLine("ready " + Stopwatch.GetTimestamp());
            }
            if (logProbes && m.Msg == 0) messages.WriteLine("probe root");
            if ((m.Msg >= 256 && m.Msg <= 257) || m.Msg == 260 || m.Msg == 261 || (m.Msg >= 513 && m.Msg <= 526) ||
                (logMoves && m.Msg == 512) || (logText && m.Msg == 258))
                messages.WriteLine(m.Msg + " " + m.WParam.ToInt64() + " " + m.LParam.ToInt64() +
                    (logCadence ? " " + Stopwatch.GetTimestamp() : ""));
            base.WndProc(ref m);
        }

        private void CloseGameWindows()
        {
            foreach (var game in gameWindows) GameWindow.DestroyWindow(game);
            gameWindows.Clear();
        }

        private void SetClickCutout()
        {
            Win.Rectangle outer;
            if (!Win.GetWindowRect(Handle, out outer)) throw new InvalidOperationException("The shaped receiver bounds are unavailable.");
            var origin = PointToScreen(System.Drawing.Point.Empty);
            var left = origin.X - outer.Left;
            var top = origin.Y - outer.Top;
            var all = CreateRectRgn(0, 0, outer.Width, outer.Height);
            var hole = CreateRectRgn(left + 105, top + 60, left + 140, top + 110);
            try
            {
                if (all == IntPtr.Zero || hole == IntPtr.Zero || CombineRgn(all, all, hole, 4) == 0 ||
                    SetWindowRgn(Handle, all, true) == 0)
                    throw new InvalidOperationException("The shaped native receiver could not be created.");
                all = IntPtr.Zero;
            }
            finally
            {
                if (all != IntPtr.Zero) DeleteObject(all);
                if (hole != IntPtr.Zero) DeleteObject(hole);
            }
        }

        [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint kind, IntPtr window, int objectId, int childId);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr target, IntPtr source, IntPtr other, int mode);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr region);

        private sealed class ProbeEdit : TextBox
        {
            private readonly Action<string> observe;
            public ProbeEdit(Action<string> observe) { this.observe = observe; }

            protected override void WndProc(ref Message message)
            {
                if (observe != null && message.Msg == 0) observe("probe child");
                if (observe != null && message.Msg == 512) observe("move child");
                base.WndProc(ref message);
            }
        }
    }

    private static class GameWindow
    {
        private const string ClassName = "GLFWGlassClickerFixture";
        private static readonly Procedure WindowProcedure = DefWindowProc;
        private static bool registered;

        public static IntPtr Create(string title, int left, int extraStyle = 0)
        {
            var module = GetModuleHandle(null);
            if (!registered)
            {
                var entry = new Entry { Name = ClassName, Instance = module, Callback = Marshal.GetFunctionPointerForDelegate(WindowProcedure) };
                if (RegisterClass(ref entry) == 0) throw new System.ComponentModel.Win32Exception();
                registered = true;
            }
            var result = CreateWindowEx(Win.NoActivate | extraStyle, ClassName, title, 0x10cf0000, left, 70, 285, 210,
                IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (result == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            return result;
        }

        public static void FillScreen(IntPtr window)
        {
            var screen = Screen.FromHandle(window).Bounds;
            var previous = SetWindowLong(window, -16, unchecked((int)0x90000000));
            if (previous == 0 || !Win.SetWindowPos(window, IntPtr.Zero, screen.Left, screen.Top, screen.Width, screen.Height,
                Win.KeepOrder | 0x0020))
                throw new InvalidOperationException("The mirrored fixture could not enter borderless fullscreen.");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Entry
        {
            public uint Style;
            public IntPtr Callback;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string Menu, Name;
        }

        private delegate IntPtr Procedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref Entry entry);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(
            int exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr window);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
