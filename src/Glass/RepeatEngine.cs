using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace GlassClicker
{
    internal enum RunPhase { Idle, Delay, Active, Waiting, Paused, Complete, Stopped }
    internal enum RoundStopAction { None, Request, Cancel }
    internal enum RunEnd
    {
        None, CountReached, TimeReached, Manual, Group, Emergency, Unbound, TaskRemoved, LayoutChanged,
        ShortcutChanged, ShortcutReleased, Hidden, SystemSuspended, PreviewReplaced, ApplicationClosed, TargetLost, ReleaseFailed,
        PreviewTargetChanged, ImportUndone, PointerHandback, PreviewForegroundChanged, NamedGroupStopped, RoundFinished,
        PeerReleaseFailed
    }

    internal struct RunState
    {
        public readonly RunPhase Phase;
        public readonly long Count;
        public readonly string Detail;
        public readonly bool Holding;
        public readonly bool PausedForEditing;
        public readonly bool PausedForSystem;
        public readonly long WakeAt;
        public RunState(RunPhase phase, long count, string detail = null, bool holding = false, bool pausedForEditing = false,
            long wakeAt = 0, bool pausedForSystem = false)
        {
            Phase = phase; Count = count; Detail = detail; Holding = holding; PausedForEditing = pausedForEditing;
            WakeAt = wakeAt;
            PausedForSystem = pausedForSystem;
        }
        public bool Running { get { return Phase == RunPhase.Delay || Phase == RunPhase.Active || Phase == RunPhase.Waiting; } }
        public bool HasSession { get { return Running || Phase == RunPhase.Paused; } }
    }

    internal struct RunControls
    {
        internal readonly long Session;
        internal readonly bool ManuallyPaused, AutomaticallyPaused;
        internal readonly RoundStopAction RoundStop;

        internal RunControls(long session, bool manuallyPaused, bool automaticallyPaused, RoundStopAction roundStop)
        {
            Session = session;
            ManuallyPaused = manuallyPaused;
            AutomaticallyPaused = automaticallyPaused;
            RoundStop = roundStop;
        }

        internal bool Available { get { return Session != 0; } }
    }

    internal struct RunDiagnostics
    {
        public long StartedAt, EndedAt;
        public long Cycles, Steps, Lost, Busy, Blocked, Background, UserActive, Contended;
        public long InputHeld, InputHoldWaitTicks;
        public long FirstOutputAt, PausedTicks, PausedSince;
        public long TimingSamples, WakeDelayTicks, MaxWakeDelayTicks, PrepareTicks, MaxPrepareTicks;
        public long WaitTicks, ForegroundWaitTicks, IdleWaitTicks, WaitingSince;
        public int Pauses, ActionChanges, TargetChanges;
        public RunPhase Phase;
        public RunEnd End;
        public ClickOutcome LastWait;
        public bool Holding, EditingPause, SystemPause;
        public string Detail;

        public void RecordDispatch(long due, long awake, long ready)
        {
            var wakeDelay = Math.Max(0, awake - due);
            var preparation = Math.Max(0, ready - awake);
            TimingSamples++;
            WakeDelayTicks += wakeDelay;
            PrepareTicks += preparation;
            MaxWakeDelayTicks = Math.Max(MaxWakeDelayTicks, wakeDelay);
            MaxPrepareTicks = Math.Max(MaxPrepareTicks, preparation);
        }

        public void RecordWait(ClickOutcome outcome, long now)
        {
            if (outcome != LastWait) EndWait(now);
            if (WaitingSince == 0) WaitingSince = now;
            LastWait = outcome;
            switch (outcome)
            {
                case ClickOutcome.LostPoint: Lost++; break;
                case ClickOutcome.Busy: Busy++; break;
                case ClickOutcome.Blocked: Blocked++; break;
                case ClickOutcome.Background: Background++; break;
                case ClickOutcome.UserActive: UserActive++; break;
                case ClickOutcome.Wait: Contended++; break;
                case ClickOutcome.InputHeld: Contended++; InputHeld++; break;
            }
        }

        public bool EndWait(long now)
        {
            if (WaitingSince == 0) return false;
            var ticks = Math.Max(0, now - WaitingSince);
            WaitingSince = 0;
            WaitTicks += ticks;
            if (LastWait == ClickOutcome.Background) ForegroundWaitTicks += ticks;
            if (LastWait == ClickOutcome.UserActive) IdleWaitTicks += ticks;
            if (LastWait == ClickOutcome.InputHeld) InputHoldWaitTicks += ticks;
            return true;
        }

        public static string EndText(RunEnd end)
        {
            switch (end)
            {
                case RunEnd.CountReached: return "已达次数";
                case RunEnd.TimeReached: return "已到运行时限";
                case RunEnd.Manual: return "手动停止";
                case RunEnd.Group: return "停止全部";
                case RunEnd.Emergency: return "紧急停止";
                case RunEnd.Unbound: return "解除窗口绑定";
                case RunEnd.TaskRemoved: return "任务已删除";
                case RunEnd.LayoutChanged: return "已切换配置";
                case RunEnd.ShortcutChanged: return "快捷键已变更";
                case RunEnd.ShortcutReleased: return "已松开快捷键";
                case RunEnd.Hidden: return "隐藏时停止试跑";
                case RunEnd.SystemSuspended: return "系统暂停试跑";
                case RunEnd.PreviewReplaced: return "开始其他输出";
                case RunEnd.ApplicationClosed: return "退出弧光";
                case RunEnd.TargetLost: return "目标失联，已停止";
                case RunEnd.ReleaseFailed: return "未能向目标提交抬键";
                case RunEnd.PeerReleaseFailed: return "同窗按键未能释放";
                case RunEnd.PreviewTargetChanged: return "更换窗口时停止试跑";
                case RunEnd.ImportUndone: return "已撤销加入任务";
                case RunEnd.PointerHandback: return "鼠标已交回";
                case RunEnd.PreviewForegroundChanged: return "已离开目标窗口，试跑已停";
                case RunEnd.NamedGroupStopped: return "已停止分组";
                case RunEnd.RoundFinished: return "已按轮次停止";
                default: return "";
            }
        }
    }

    internal sealed class RepeatWorker
    {
        private const int FirstBusyRetry = 40, MaxBusyRetry = 240;
        private enum RoundPosition { Between, Executing, EndRequested, Ended }
        private int roundPosition;
        private readonly object sync = new object();
        private readonly object stateSync = new object();
        private CancellationTokenSource active;
        private long session;
        private WaitFlag pause, changes, pacing;
        private TargetBinding requestedTarget;
        private Shortcut heldTrigger;
        private ActionSequence requestedAction;
        private double requestedInterval;
        private int requestedHold, requestedVariation, requestedRunSeconds;
        private bool requestedContinuousHold;
        private long requestedLimit, durationStart;
        private bool requestedForegroundOnly, handBackOnPointer;
        private bool foregroundNotifications, foregroundArrived, targetRetired;
        private int requestedLostWindowSeconds, requestedIdleSeconds;
        private bool manuallyPaused, editingPaused, systemPaused;
        private bool PauseRequested { get { return manuallyPaused || editingPaused || systemPaused; } }
        private RunEnd requestedStop;
        private long pausedAt, pausedTicks, totalPausedTicks;
        private int pauseCount;
        private long visiblePausedTicks, visiblePausedSince;
        private int visiblePauseCount;
        private Thread runThread;
        private RunState state;
        private RunDiagnostics diagnostics;
        private readonly RunDiagnostics[] history = new RunDiagnostics[8];
        private int historyNext, historyCount;
        public RunState State { get { lock (stateSync) return state; } }
        public bool WatchingTrigger { get { lock (sync) return active != null && heldTrigger != null; } }
        public bool Stopping { get { lock (sync) return active != null && active.IsCancellationRequested; } }
        internal bool RoundStopPending { get { return Volatile.Read(ref roundPosition) == (int)RoundPosition.EndRequested; } }

        internal RunControls ReadControls()
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested) return default(RunControls);
                var position = (RoundPosition)Volatile.Read(ref roundPosition);
                var roundStop = position == RoundPosition.EndRequested ? RoundStopAction.Cancel :
                    position != RoundPosition.Ended && !requestedContinuousHold
                        ? RoundStopAction.Request : RoundStopAction.None;
                return new RunControls(session, manuallyPaused, !manuallyPaused && (editingPaused || systemPaused), roundStop);
            }
        }

        private bool CanApply(RunControls controls)
        {
            return controls.Available && controls.Session == session && active != null && !active.IsCancellationRequested;
        }

        private void Publish(RunState next)
        {
            lock (stateSync) state = next;
        }

        private void Publish(RunState next, RunDiagnostics metrics)
        {
            lock (stateSync)
            {
                state = next;
                diagnostics = metrics;
                if (diagnostics.EndedAt == 0) return;
                history[historyNext] = diagnostics;
                historyNext = (historyNext + 1) % history.Length;
                historyCount = Math.Min(historyCount + 1, history.Length);
            }
        }

        public RunDiagnostics[] DiagnosticSnapshot()
        {
            lock (stateSync)
            {
                var inProgress = state.HasSession;
                var result = new RunDiagnostics[historyCount + (inProgress ? 1 : 0)];
                if (inProgress) result[0] = ReadDiagnosticsCore();
                for (var index = 0; index < historyCount; index++)
                    result[index + (inProgress ? 1 : 0)] = history[(historyNext + history.Length - index - 1) % history.Length];
                return result;
            }
        }

        public RunDiagnostics LatestDiagnostics()
        {
            lock (stateSync) return ReadDiagnosticsCore();
        }

        private RunDiagnostics ReadDiagnosticsCore()
        {
            var current = diagnostics;
            if (!state.HasSession) return current;
            current.Cycles = state.Count;
            current.Phase = state.Phase;
            current.Detail = state.Phase == RunPhase.Active ? null : state.Detail;
            current.Holding = state.Holding;
            current.EditingPause = state.PausedForEditing;
            current.SystemPause = state.PausedForSystem;
            current.Pauses = visiblePauseCount;
            current.PausedTicks = visiblePausedTicks;
            current.PausedSince = visiblePausedSince;
            if (visiblePausedSince != 0) current.EndWait(visiblePausedSince);
            return current;
        }

        public bool Start(TargetBinding target, ActionSequence sequence, double interval, int delay, long limit, long origin,
            int hold = 0, bool continuousHold = false, int variation = 0, int runSeconds = 0, bool pauseForEditing = false,
            bool foregroundOnly = false, int lostWindowSeconds = 0, bool pauseForSystem = false, int idleSeconds = 0,
            Shortcut trigger = null, Action<RunDiagnostics> onCompleted = null, bool pointerHandback = false,
            bool foregroundNotifications = false)
        {
            if (target == null || sequence == null || sequence.Steps.Length == 0 ||
                continuousHold && !sequence.CanHold ||
                !(interval >= (double)RepeatTiming.MinimumInterval && interval <= (double)RepeatTiming.MaximumInterval) ||
                delay < 0 || delay > RepeatTiming.MaximumDelay || hold < 0 || hold > RepeatTiming.MaximumHold ||
                limit < 0 || limit > RepeatTiming.MaximumCount || variation < 0 || variation > LayoutFile.MaxVariation ||
                runSeconds < 0 || runSeconds > LayoutFile.MaxRunSeconds ||
                lostWindowSeconds < 0 || lostWindowSeconds > LayoutFile.MaxLostWindowSeconds ||
                idleSeconds < 0 || idleSeconds > LayoutFile.MaxIdleSeconds) return false;
            lock (sync)
            {
                if (active != null) return false;
                var cancellation = new CancellationTokenSource();
                active = cancellation;
                session++;
                Volatile.Write(ref roundPosition, (int)RoundPosition.Between);
                requestedTarget = target;
                heldTrigger = trigger;
                requestedAction = sequence;
                requestedInterval = interval;
                requestedHold = hold;
                requestedContinuousHold = continuousHold;
                requestedVariation = variation;
                requestedLimit = limit;
                requestedRunSeconds = runSeconds;
                durationStart = origin + WaitClock.Ticks(delay);
                requestedForegroundOnly = foregroundOnly;
                this.foregroundNotifications = foregroundNotifications;
                foregroundArrived = false;
                targetRetired = false;
                handBackOnPointer = pointerHandback;
                requestedLostWindowSeconds = lostWindowSeconds;
                requestedIdleSeconds = idleSeconds;
                pause = new WaitFlag(pauseForEditing || pauseForSystem);
                changes = new WaitFlag(false);
                pacing = new WaitFlag(false);
                manuallyPaused = false;
                editingPaused = pauseForEditing;
                systemPaused = pauseForSystem;
                pausedAt = origin;
                pausedTicks = 0;
                totalPausedTicks = 0;
                pauseCount = PauseRequested ? 1 : 0;
                PublishPauseTotals();
                requestedStop = RunEnd.None;
                Publish(PauseRequested ? PausedState(0) :
                    new RunState(RunPhase.Delay, 0, wakeAt: durationStart + WaitClock.Ticks((double)sequence.Steps[0].Delay)),
                    new RunDiagnostics { StartedAt = origin });
                runThread = new Thread(() => Run(target, sequence, interval, delay, limit, origin, hold, continuousHold, variation,
                    foregroundOnly, lostWindowSeconds, idleSeconds, trigger, cancellation, onCompleted))
                    { IsBackground = true, Name = "Window repetition" };
                if (runSeconds > 0) SetDurationDeadline(runSeconds);
                runThread.Start();
                return true;
            }
        }

        public void Stop(RunEnd reason = RunEnd.Manual)
        {
            lock (sync) StopCore(reason);
        }

        internal bool ApplyStop(RunControls controls)
        {
            lock (sync) return CanApply(controls) && StopCore(RunEnd.Manual);
        }

        internal bool ApplyPause(RunControls controls)
        {
            lock (sync)
            {
                if (!CanApply(controls)) return false;
                SetManualPauseCore(!controls.ManuallyPaused);
                return true;
            }
        }

        internal bool ApplyRoundStop(RunControls controls)
        {
            lock (sync)
            {
                if (!CanApply(controls)) return false;
                if (controls.RoundStop == RoundStopAction.Cancel)
                    return Interlocked.CompareExchange(ref roundPosition, (int)RoundPosition.Executing,
                        (int)RoundPosition.EndRequested) == (int)RoundPosition.EndRequested;
                if (controls.RoundStop != RoundStopAction.Request || requestedContinuousHold) return false;
                return RequestRoundStop();
            }
        }

        private bool RequestRoundStop()
        {
            while (true)
            {
                var position = (RoundPosition)Volatile.Read(ref roundPosition);
                if (position == RoundPosition.EndRequested || position == RoundPosition.Ended) return false;
                var next = position == RoundPosition.Executing ? RoundPosition.EndRequested : RoundPosition.Ended;
                if (Interlocked.CompareExchange(ref roundPosition, (int)next, (int)position) != (int)position) continue;
                if (next == RoundPosition.Ended) StopCore(RunEnd.RoundFinished);
                return true;
            }
        }

        private bool CommitRoundStop()
        {
            return Interlocked.CompareExchange(ref roundPosition, (int)RoundPosition.Ended,
                (int)RoundPosition.EndRequested) == (int)RoundPosition.EndRequested;
        }

        private bool FinishRound()
        {
            while (Interlocked.CompareExchange(ref roundPosition, (int)RoundPosition.Between,
                (int)RoundPosition.Executing) == (int)RoundPosition.EndRequested)
            {
                if (CommitRoundStop()) return true;
            }
            return false;
        }

        internal void NotifyForeground(IntPtr window, IntPtr previous = default(IntPtr))
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || !foregroundNotifications ||
                    !requestedForegroundOnly || requestedTarget == null) return;
                if (requestedTarget.ObservesWindow(window))
                {
                    foregroundArrived = true;
                    pacing.Set();
                }
                else if (requestedTarget.ObservesWindow(previous))
                {
                    changes.Set();
                }
            }
        }

        internal void NotifyTargetRetired(IntPtr window)
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || requestedTarget == null ||
                    !requestedTarget.ObservesWindow(window, retired: true)) return;
                targetRetired = true;
                changes.Set();
            }
        }

        internal bool CanHandBackAt(IntPtr window)
        {
            lock (sync)
                return handBackOnPointer && active != null && !active.IsCancellationRequested &&
                    requestedTarget.ObservesWindow(window);
        }

        public bool HandBackAt(IntPtr window)
        {
            lock (sync)
            {
                if (!handBackOnPointer || active == null || requestedTarget.Window != window) return false;
                return StopCore(RunEnd.PointerHandback);
            }
        }

        private bool StopCore(RunEnd reason)
        {
            if (active == null || active.IsCancellationRequested) return false;
            requestedStop = reason;
            active.Cancel();
            return true;
        }

        public void TogglePause()
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested) return;
                SetManualPauseCore(!manuallyPaused);
            }
        }

        public void SetManualPause(bool value)
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested) return;
                SetManualPauseCore(value);
            }
        }

        private void SetManualPauseCore(bool value)
        {
            if (manuallyPaused == value) return;
            var wasPaused = PauseRequested;
            manuallyPaused = value;
            SignalPauseChange(wasPaused);
        }

        public void SetEditingPause(bool value)
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || editingPaused == value) return;
                var wasPaused = PauseRequested;
                editingPaused = value;
                SignalPauseChange(wasPaused);
            }
        }

        public void SetSystemPause(bool value)
        {
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || systemPaused == value) return;
                var wasPaused = PauseRequested;
                systemPaused = value;
                SignalPauseChange(wasPaused);
            }
        }

        private RunState PausedState(long count)
        {
            var inactive = systemPaused && !manuallyPaused;
            return new RunState(RunPhase.Paused, count, inactive ? "系统暂停" : null,
                pausedForEditing: editingPaused && !manuallyPaused && !inactive, pausedForSystem: inactive);
        }

        private void SignalPauseChange(bool wasPaused)
        {
            var isPaused = PauseRequested;
            if (isPaused != wasPaused)
            {
                var now = Stopwatch.GetTimestamp();
                if (isPaused)
                {
                    pausedAt = now;
                    pauseCount++;
                    pause.Set();
                }
                else
                {
                    var elapsed = now - pausedAt;
                    pausedTicks += elapsed;
                    totalPausedTicks += elapsed;
                }
                PublishPauseTotals();
            }
            Monitor.PulseAll(sync);
        }

        private void PublishPauseTotals()
        {
            lock (stateSync)
            {
                visiblePauseCount = pauseCount;
                visiblePausedTicks = totalPausedTicks;
                visiblePausedSince = PauseRequested ? pausedAt : 0;
            }
        }

        public void WaitForStop(int timeout)
        {
            Thread thread;
            lock (sync) thread = runThread;
            if (thread != null) thread.Join(timeout);
        }

        public bool SwitchWindow(TargetBinding target)
        {
            lock (sync)
            {
                if (target == null || active == null || active.IsCancellationRequested) return false;
                if (target == requestedTarget) return true;
                requestedTarget = target;
                changes.Set();
                return true;
            }
        }

        public void SwitchAction(ActionSequence action)
        {
            lock (sync)
            {
                if (action == null || action.Steps.Length == 0 || active == null || active.IsCancellationRequested ||
                    action.Text == requestedAction.Text) return;
                requestedAction = action;
                if (!action.CanHold) requestedContinuousHold = false;
                changes.Set();
            }
        }

        public void SwitchInterval(double interval)
        {
            if (!(interval >= (double)RepeatTiming.MinimumInterval && interval <= (double)RepeatTiming.MaximumInterval)) return;
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || interval == requestedInterval) return;
                requestedInterval = interval;
                pacing.Set();
            }
        }

        public void SwitchHold(int hold, bool continuous)
        {
            if (hold < 0 || hold > RepeatTiming.MaximumHold) return;
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested) return;
                continuous &= requestedAction.CanHold;
                var changedMode = requestedContinuousHold != continuous;
                if (!changedMode && requestedHold == hold) return;
                requestedContinuousHold = continuous;
                requestedHold = hold;
                if (changedMode) changes.Set();
                else pacing.Set();
            }
        }

        public void SwitchLimit(long limit)
        {
            if (limit < 0 || limit > RepeatTiming.MaximumCount) return;
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested || requestedLimit == limit) return;
                requestedLimit = limit;
                pacing.Set();
            }
        }

        internal void ReadRunLimits(out long cycles, out int secondsRemaining)
        {
            lock (sync)
            {
                cycles = requestedLimit;
                if (requestedRunSeconds == 0)
                {
                    secondsRemaining = -1;
                    return;
                }
                var remaining = DurationDeadline(requestedRunSeconds) - Stopwatch.GetTimestamp();
                secondsRemaining = Math.Max(0, (int)Math.Ceiling(remaining / (double)Stopwatch.Frequency));
            }
        }

        public void SwitchSchedule(int variation, int runSeconds)
        {
            if (variation < 0 || variation > LayoutFile.MaxVariation || runSeconds < 0 || runSeconds > LayoutFile.MaxRunSeconds) return;
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested) return;
                if (variation != requestedVariation)
                {
                    requestedVariation = variation;
                    pacing.Set();
                }
                if (runSeconds == requestedRunSeconds) return;
                requestedRunSeconds = runSeconds;
                SetDurationDeadline(runSeconds);
            }
        }

        private void SetDurationDeadline(int seconds)
        {
            if (seconds == 0) { active.CancelAfter(Timeout.Infinite); return; }
            var remaining = DurationDeadline(seconds) - Stopwatch.GetTimestamp();
            if (remaining <= 0) active.Cancel();
            else active.CancelAfter((int)Math.Ceiling(remaining * (1000.0 / Stopwatch.Frequency)));
        }

        private long DurationDeadline(int seconds) { return durationStart + WaitClock.Ticks(seconds * 1000.0); }

        public void SwitchWindowSafety(bool foregroundOnly, int lostWindowSeconds, int idleSeconds = 0)
        {
            if (lostWindowSeconds < 0 || lostWindowSeconds > LayoutFile.MaxLostWindowSeconds ||
                idleSeconds < 0 || idleSeconds > LayoutFile.MaxIdleSeconds) return;
            lock (sync)
            {
                if (active == null || active.IsCancellationRequested ||
                    foregroundOnly == requestedForegroundOnly && lostWindowSeconds == requestedLostWindowSeconds &&
                    idleSeconds == requestedIdleSeconds) return;
                requestedForegroundOnly = foregroundOnly;
                requestedLostWindowSeconds = lostWindowSeconds;
                requestedIdleSeconds = idleSeconds;
                changes.Set();
            }
        }

        private long WaitWhilePaused(CancellationToken token, WaitClock clock, ref long due, ref long cycleStart, ref long nominalStart,
            long count, RunPhase phase, ref RunDiagnostics counters)
        {
            using (token.Register(WakePause))
            lock (sync)
            {
                var previous = State;
                if (counters.EndWait(pausedAt)) Publish(PausedState(count), counters);
                while (PauseRequested && !clock.Cancelled)
                {
                    Publish(PausedState(count));
                    Monitor.Wait(sync, clock.HasTrigger ? WaitClock.TriggerPollMs : Timeout.Infinite);
                }
                if (clock.Cancelled) return 0;
                var elapsed = pausedTicks;
                due += pausedTicks;
                cycleStart += pausedTicks;
                nominalStart += pausedTicks;
                pausedTicks = 0;
                pause.Reset();
                if (phase == RunPhase.Waiting) counters.WaitingSince = Stopwatch.GetTimestamp();
                var detail = phase == RunPhase.Waiting ? WaitDetail(counters.LastWait) :
                    previous.Phase == RunPhase.Paused ? null : previous.Detail;
                Publish(new RunState(phase, count, detail, wakeAt: phase == RunPhase.Delay ? due : previous.WakeAt), counters);
                return elapsed;
            }
        }

        private void WakePause()
        {
            lock (sync) Monitor.PulseAll(sync);
        }

        private static string WaitDetail(ClickOutcome outcome)
        {
            switch (outcome)
            {
                case ClickOutcome.LostPoint: return "等目标窗口恢复";
                case ClickOutcome.Busy: return "等窗口响应";
                case ClickOutcome.Blocked: return "等窗口接收权限";
                case ClickOutcome.Background: return "等目标切到前台";
                case ClickOutcome.UserActive: return "等用户空闲";
                case ClickOutcome.InputHeld: return "等待同窗按键释放";
                default: return "正在重试发送";
            }
        }

        private void Run(TargetBinding target, ActionSequence sequence, double interval, int delay, long limit,
            long origin, int timedHold, bool continuousHold, int variation, bool foregroundOnly, int lostWindowSeconds, int idleSeconds,
            Shortcut trigger, CancellationTokenSource cancellation, Action<RunDiagnostics> onCompleted)
        {
            var token = cancellation.Token;
            long count = 0;
            int step = 0;
            var hold = continuousHold ? -1 : timedHold;
            var busyRetry = FirstBusyRetry;
            var completed = false;
            var stoppedAtRound = false;
            var waitingForForeground = false;
            var forcedEnd = RunEnd.None;
            long lostSince = 0;
            var counters = new RunDiagnostics { StartedAt = origin };
            var nextMetrics = origin;
            var phase = RunPhase.Delay;
            var due = origin + WaitClock.Ticks(delay + (double)sequence.Steps[0].Delay);
            var cycleStart = due;
            var nominalStart = due;
            Random random = null;
            try
            {
                using (var clock = new WaitClock(token, pause, changes, pacing, trigger))
                {
                    var sender = new WindowSender(clock);
                    var holdReported = false;
                    Action<string> onHold = chord =>
                    {
                        if (hold < 0)
                        {
                            holdReported = true;
                            phase = RunPhase.Active;
                            count = Math.Max(count, 1);
                            counters.Steps++;
                            if (counters.FirstOutputAt == 0) counters.FirstOutputAt = Stopwatch.GetTimestamp();
                        }
                        var activeState = new RunState(RunPhase.Active, count, chord, hold < 0);
                        if (hold < 0) Publish(activeState, counters);
                        else Publish(activeState);
                    };
                    try
                    {
                        while (!clock.Cancelled)
                        {
                            if (clock.Paused)
                            {
                                if (!sender.Finish())
                                {
                                    forcedEnd = RunEnd.ReleaseFailed;
                                    break;
                                }
                                var elapsed = WaitWhilePaused(token, clock, ref due, ref cycleStart, ref nominalStart, count, phase, ref counters);
                                if (lostSince != 0) lostSince += elapsed;
                                continue;
                            }
                            if (clock.Changing || clock.Pacing)
                            {
                                sender.DetachReleaseWait();
                                bool actionChanged, targetChanged, foregroundReturned, boundWindowRetired;
                                var wasContinuous = hold < 0;
                                var previousInterval = interval;
                                var previousForegroundOnly = foregroundOnly;
                                var previousLostWindowSeconds = lostWindowSeconds;
                                var previousIdleSeconds = idleSeconds;
                                var previousFirstDelay = sequence.Steps[0].Delay;
                                lock (sync)
                                {
                                    actionChanged = sequence != requestedAction;
                                    targetChanged = target != requestedTarget;
                                    sequence = requestedAction;
                                    target = requestedTarget;
                                    interval = requestedInterval;
                                    timedHold = requestedHold;
                                    continuousHold = requestedContinuousHold;
                                    variation = requestedVariation;
                                    limit = requestedLimit;
                                    foregroundOnly = requestedForegroundOnly;
                                    lostWindowSeconds = requestedLostWindowSeconds;
                                    idleSeconds = requestedIdleSeconds;
                                    foregroundReturned = foregroundArrived;
                                    boundWindowRetired = targetRetired;
                                    foregroundArrived = false;
                                    targetRetired = false;
                                    changes.Reset();
                                    pacing.Reset();
                                }
                                hold = continuousHold ? -1 : timedHold;
                                if (actionChanged) counters.ActionChanges++;
                                if (targetChanged) counters.TargetChanges++;
                                if ((actionChanged || targetChanged || hold < 0) && CommitRoundStop())
                                {
                                    stoppedAtRound = true;
                                    break;
                                }
                                if (actionChanged || targetChanged) busyRetry = FirstBusyRetry;
                                if (targetChanged) lostSince = 0;
                                if (hold >= 0 && step == 0 && limit > 0 && count >= limit)
                                {
                                    completed = true;
                                    break;
                                }
                                if (actionChanged)
                                {
                                    if (FinishRound()) { stoppedAtRound = true; break; }
                                    step = 0;
                                    if (phase != RunPhase.Delay)
                                    {
                                        due = cycleStart = nominalStart = Stopwatch.GetTimestamp() +
                                            WaitClock.Ticks((double)sequence.Steps[0].Delay);
                                        Publish(new RunState(phase, count, phase == RunPhase.Waiting ? State.Detail : null));
                                    }
                                    else
                                    {
                                        due += WaitClock.Ticks((double)(sequence.Steps[0].Delay - previousFirstDelay));
                                        Publish(new RunState(RunPhase.Delay, count, wakeAt: due));
                                    }
                                }
                                else if ((targetChanged || previousForegroundOnly != foregroundOnly ||
                                    previousLostWindowSeconds != lostWindowSeconds || previousIdleSeconds != idleSeconds) && phase == RunPhase.Waiting ||
                                    phase == RunPhase.Active && (targetChanged && hold < 0 || wasContinuous != (hold < 0)))
                                {
                                    due = Stopwatch.GetTimestamp();
                                    if (wasContinuous != (hold < 0)) Publish(new RunState(RunPhase.Active, count));
                                }
                                else if (previousInterval != interval && phase == RunPhase.Active && step == 0 && hold >= 0)
                                    due = Math.Max(Stopwatch.GetTimestamp(), due + WaitClock.Ticks(interval - previousInterval));
                                else if (phase == RunPhase.Waiting && (boundWindowRetired || waitingForForeground && foregroundReturned))
                                    due = Stopwatch.GetTimestamp();
                                continue;
                            }
                            if (!clock.Until(due, precise: phase != RunPhase.Waiting)) continue;
                            var awake = clock.ReachedAt;
                            if (step == 0 && Interlocked.CompareExchange(ref roundPosition, (int)RoundPosition.Executing,
                                (int)RoundPosition.Between) == (int)RoundPosition.Ended) break;
                            ClickOutcome outcome;
                            long pressStarted = 0;
                            var action = sequence.Steps[step];
                            var countBeforeAction = count;
                            holdReported = false;
                            try
                            {
                                if (action.IsWait)
                                {
                                    pressStarted = Stopwatch.GetTimestamp();
                                    outcome = ClickOutcome.Sent;
                                }
                                else
                                {
                                    var destination = target.Resolve();
                                    var stepHold = action.Hold.HasValue ? (double)action.Hold.Value : hold;
                                    outcome = destination == null ? ClickOutcome.LostPoint :
                                        sender.Send(target, destination, action, interval, stepHold, foregroundOnly, idleSeconds,
                                            stepHold == 0 ? null : onHold, out pressStarted);
                                }
                            }
                            catch (System.ComponentModel.Win32Exception) { outcome = ClickOutcome.Blocked; }
                            catch (InvalidOperationException) { outcome = ClickOutcome.Wait; }
                            if (holdReported && (outcome == ClickOutcome.LostPoint || outcome == ClickOutcome.ReleaseFailed))
                            {
                                count = countBeforeAction;
                                if (--counters.Steps == 0) counters.FirstOutputAt = 0;
                            }
                            if (outcome == ClickOutcome.ReleaseFailed)
                            {
                                forcedEnd = RunEnd.ReleaseFailed;
                                break;
                            }
                            if (outcome == ClickOutcome.Sent && !action.IsWait && hold >= 0)
                            {
                                counters.Steps++;
                                if (counters.FirstOutputAt == 0) counters.FirstOutputAt = pressStarted;
                                counters.RecordDispatch(due, awake, pressStarted);
                            }
                            if (token.IsCancellationRequested) break;
                            if (step == 0 && outcome != ClickOutcome.Sent && FinishRound())
                            {
                                stoppedAtRound = true;
                                break;
                            }
                            var now = Stopwatch.GetTimestamp();
                            if ((clock.Paused || clock.Changing) && (hold < 0 || outcome != ClickOutcome.Sent)) continue;
                            waitingForForeground = outcome == ClickOutcome.Background;
                            if (outcome != ClickOutcome.Sent)
                            {
                                counters.RecordWait(outcome, now);
                                if (outcome == ClickOutcome.LostPoint)
                                {
                                    if (lostSince == 0) lostSince = now;
                                    if (lostWindowSeconds > 0 && now - lostSince >= WaitClock.Ticks(lostWindowSeconds * 1000))
                                    {
                                        forcedEnd = RunEnd.TargetLost;
                                        break;
                                    }
                                }
                                else lostSince = 0;
                                var message = WaitDetail(outcome);
                                if (phase != RunPhase.Waiting || State.Detail != message || now >= nextMetrics)
                                {
                                    Publish(new RunState(RunPhase.Waiting, count, message), counters);
                                    nextMetrics = now + WaitClock.Ticks(250);
                                }
                                phase = RunPhase.Waiting;
                                if (outcome == ClickOutcome.InputHeld)
                                {
                                    if (!sender.AwaitRelease() && !clock.Interrupted && !clock.Pacing)
                                    {
                                        forcedEnd = RunEnd.PeerReleaseFailed;
                                        break;
                                    }
                                    due = Stopwatch.GetTimestamp();
                                    continue;
                                }
                                var retry = 550;
                                if (outcome == ClickOutcome.Busy)
                                {
                                    retry = busyRetry;
                                    busyRetry = Math.Min(busyRetry * 2, MaxBusyRetry);
                                }
                                else if (outcome == ClickOutcome.Wait) retry = 35;
                                else if (outcome == ClickOutcome.Background) retry = foregroundNotifications ? 450 : 60;
                                else if (outcome == ClickOutcome.UserActive) retry = 100;
                                due = now + WaitClock.Ticks(retry);
                                if (lostSince != 0 && lostWindowSeconds > 0)
                                    due = Math.Min(due, lostSince + WaitClock.Ticks(lostWindowSeconds * 1000));
                                continue;
                            }
                            var waitEnded = counters.WaitingSince != 0 && counters.EndWait(pressStarted == 0 ? now : pressStarted);
                            lostSince = 0;
                            busyRetry = FirstBusyRetry;
                            if (step == 0)
                            {
                                cycleStart = pressStarted;
                                nominalStart = due;
                            }
                            phase = RunPhase.Active;
                            if (++step < sequence.Steps.Length)
                            {
                                var next = new RunState(phase, count, sequence.Steps[step].IsWait ? "动作间等待" :
                                    sequence.Steps[step - 1].Chord);
                                if (waitEnded) Publish(next, counters);
                                else Publish(next);
                                due = now + WaitClock.Ticks((double)sequence.Steps[step].Delay);
                                continue;
                            }
                            count++;
                            step = 0;
                            stoppedAtRound = FinishRound();
                            if (waitEnded || now >= nextMetrics)
                            {
                                Publish(new RunState(phase, count), counters);
                                nextMetrics = now + WaitClock.Ticks(250);
                            }
                            else Publish(new RunState(phase, count));
                            if (stoppedAtRound) break;
                            if (limit > 0 && count >= limit) { completed = true; break; }
                            if (variation > 0 && random == null) random = new Random(unchecked((int)Stopwatch.GetTimestamp()));
                            var spacing = WaitClock.Ticks(interval + (variation == 0 ? 0 : random.Next(variation + 1)));
                            due = WaitClock.NextCycle(nominalStart, cycleStart, now, spacing) +
                                WaitClock.Ticks((double)sequence.Steps[0].Delay);
                        }
                    }
                    finally
                    {
                        if (!sender.Finish()) forcedEnd = RunEnd.ReleaseFailed;
                        else if (forcedEnd == RunEnd.None && clock.TriggerReleased) forcedEnd = RunEnd.ShortcutReleased;
                    }
                }
            }
            finally
            {
                lock (sync)
                {
                    var timedOut = token.IsCancellationRequested && requestedStop == RunEnd.None;
                    counters.End = forcedEnd != RunEnd.None && (forcedEnd != RunEnd.ShortcutReleased || requestedStop == RunEnd.None) ? forcedEnd :
                        requestedStop != RunEnd.None ? requestedStop : timedOut ? RunEnd.TimeReached :
                        stoppedAtRound ? RunEnd.RoundFinished : completed ? RunEnd.CountReached : RunEnd.Manual;
                    Volatile.Write(ref roundPosition, (int)RoundPosition.Ended);
                    counters.Phase = counters.End == RunEnd.CountReached || counters.End == RunEnd.TimeReached || counters.End == RunEnd.RoundFinished
                        ? RunPhase.Complete : RunPhase.Stopped;
                    counters.Detail = RunDiagnostics.EndText(counters.End);
                    counters.EndedAt = Stopwatch.GetTimestamp();
                    counters.EndWait(PauseRequested ? Math.Min(pausedAt, counters.EndedAt) : counters.EndedAt);
                    counters.Pauses = pauseCount;
                    counters.PausedTicks = totalPausedTicks + (PauseRequested ? counters.EndedAt - pausedAt : 0);
                    counters.Cycles = count;
                    Publish(new RunState(counters.Phase, count, forcedEnd != RunEnd.None || counters.End == RunEnd.TimeReached ||
                        counters.End == RunEnd.RoundFinished
                        ? counters.Detail : null), counters);
                    if (onCompleted != null) onCompleted(counters);
                    active = null;
                    requestedTarget = null;
                    heldTrigger = null;
                    requestedAction = null;
                    runThread = null;
                    pause.Dispose();
                    pause = null;
                    changes.Dispose();
                    changes = null;
                    pacing.Dispose();
                    pacing = null;
                    cancellation.Dispose();
                }
            }
        }
    }

    internal sealed class WaitFlag : IDisposable
    {
        private volatile bool signalled;
        public readonly ManualResetEvent Handle;

        public WaitFlag(bool initial)
        {
            signalled = initial;
            Handle = new ManualResetEvent(initial);
        }

        public bool IsSet { get { return signalled; } }
        public void Set()
        {
            if (signalled) return;
            signalled = true;
            Handle.Set();
        }
        public void Reset()
        {
            if (!signalled) return;
            Handle.Reset();
            signalled = false;
        }
        public void Dispose() { Handle.Dispose(); }
    }

    internal sealed class WaitClock : IDisposable
    {
        public const int TriggerPollMs = 20;
        private const uint Infinite = 0xffffffff, TimedOut = 258;
        private readonly CancellationToken token;
        private readonly WaitFlag pause;
        private readonly WaitFlag changes;
        private readonly WaitFlag pacing;
        private readonly Shortcut trigger;
        private WaitHandle timer;
        private SafeWaitHandle[] interruptOwners;
        private IntPtr[] holdInterrupts, scheduleInterrupts;
        private IntPtr[] holdSources, scheduleSources;
        private ManualResetEvent inputRelease;
        private IntPtr[] releaseSources;
        private bool triedNativeTimer, disposed;
        public WaitClock(CancellationToken token, WaitFlag pause, WaitFlag changes, WaitFlag pacing, Shortcut trigger)
        {
            this.token = token;
            this.pause = pause;
            this.changes = changes;
            this.pacing = pacing;
            this.trigger = trigger;
        }

        private void PrepareInterrupts()
        {
            if (scheduleInterrupts != null) return;
            var handles = new[] { token.WaitHandle, pause.Handle, changes.Handle, pacing.Handle };
            var owners = new SafeWaitHandle[handles.Length];
            var pointers = new IntPtr[handles.Length];
            try
            {
                // Keep each event alive for the lifetime of its native wait sets.
                for (var index = 0; index < handles.Length; index++)
                {
                    var handle = handles[index].SafeWaitHandle;
                    var retained = false;
                    try { handle.DangerousAddRef(ref retained); }
                    finally { if (retained) owners[index] = handle; }
                    pointers[index] = handle.DangerousGetHandle();
                }
                holdInterrupts = new[] { pointers[0], pointers[1], pointers[2] };
                scheduleInterrupts = pointers;
                interruptOwners = owners;
            }
            catch
            {
                ReleaseInterrupts(owners);
                throw;
            }
        }

        private void PrepareNativeTimer()
        {
            if (triedNativeTimer) return;
            triedNativeTimer = true;
            try
            {
                const uint HighResolution = 2, SynchronizeAndModify = 0x00100002;
                var native = CreateWaitableTimerEx(IntPtr.Zero, null, HighResolution, SynchronizeAndModify);
                if (native == IntPtr.Zero)
                    native = CreateWaitableTimerEx(IntPtr.Zero, null, 0, SynchronizeAndModify);
                if (native != IntPtr.Zero)
                {
                    timer = new TimerHandle(native);
                    holdSources = new[] { holdInterrupts[0], holdInterrupts[1], holdInterrupts[2], native };
                    scheduleSources = new[] { scheduleInterrupts[0], scheduleInterrupts[1], scheduleInterrupts[2],
                        scheduleInterrupts[3], native };
                }
            }
            catch (EntryPointNotFoundException) { }
        }

        public static long Ticks(double milliseconds) { return (long)(milliseconds * Stopwatch.Frequency / 1000.0); }
        internal static long NextCycle(long nominal, long pressed, long finished, long spacing)
        {
            if (pressed + spacing <= finished) return finished + spacing;
            // Correct small wake-up delays while leaving enough space between two real presses.
            var next = Math.Max(nominal + spacing, pressed + spacing - spacing / 8);
            return next > finished ? next : finished + spacing;
        }
        public bool HasTrigger { get { return trigger != null; } }
        public bool TriggerReleased { get; private set; }
        public bool Cancelled
        {
            get
            {
                if (token.IsCancellationRequested || TriggerReleased) return true;
                if (trigger != null && !trigger.PhysicallyHeld()) TriggerReleased = true;
                return TriggerReleased;
            }
        }
        public bool Paused { get { return pause.IsSet; } }
        public bool Changing { get { return changes.IsSet; } }
        public bool Pacing { get { return pacing.IsSet; } }
        public bool Interrupted { get { return Cancelled || Paused || Changing; } }
        public long ReachedAt { get; private set; }

        public bool Until(long deadline, bool includePacing = true, bool precise = true)
        {
            if (disposed) throw new ObjectDisposedException("WaitClock");
            while (!Interrupted && (!includePacing || !Pacing))
            {
                var now = Stopwatch.GetTimestamp();
                if (now >= deadline) { ReachedAt = now; return true; }
                var remaining = (deadline - now) * (1000.0 / Stopwatch.Frequency);
                if (HasTrigger) remaining = Math.Min(remaining, TriggerPollMs);
                PrepareInterrupts();
                if (precise) PrepareNativeTimer();
                if (precise && timer != null)
                {
                    var relativeDue = -(long)Math.Max(1, Math.Ceiling(remaining * 10000));
                    if (SetWaitableTimer(timer.SafeWaitHandle, ref relativeDue, 0, IntPtr.Zero, IntPtr.Zero, false))
                    {
                        var sources = includePacing ? scheduleSources : holdSources;
                        var signal = Wait(sources, Infinite);
                        GC.KeepAlive(timer);
                        if (signal != sources.Length - 1)
                        {
                            if (!Cancelled) CancelWaitableTimer(timer.SafeWaitHandle);
                            return false;
                        }
                        continue;
                    }
                    timer.Dispose();
                    timer = null;
                    holdSources = scheduleSources = null;
                }
                var interrupts = includePacing ? scheduleInterrupts : holdInterrupts;
                if (Wait(interrupts, (uint)Math.Min(Int32.MaxValue, Math.Ceiling(remaining))) != TimedOut)
                    return false;
            }
            return false;
        }

        internal void ArmReleaseWait()
        {
            if (inputRelease == null) inputRelease = new ManualResetEvent(false);
            else inputRelease.Reset();
        }

        internal void SignalInputRelease() { inputRelease.Set(); }

        internal void WaitForInputRelease()
        {
            PrepareInterrupts();
            if (releaseSources == null)
                releaseSources = new[] { scheduleInterrupts[0], scheduleInterrupts[1], scheduleInterrupts[2],
                    scheduleInterrupts[3], inputRelease.SafeWaitHandle.DangerousGetHandle() };
            var timeout = HasTrigger ? (uint)TriggerPollMs : Infinite;
            while (!Interrupted && !Pacing)
                if (Wait(releaseSources, timeout) != TimedOut) break;
            GC.KeepAlive(inputRelease);
        }

        private static uint Wait(IntPtr[] handles, uint milliseconds)
        {
            var result = WaitForMultipleObjects((uint)handles.Length, handles, false, milliseconds);
            if (result == Infinite) throw new System.ComponentModel.Win32Exception();
            return result;
        }

        private static void ReleaseInterrupts(SafeWaitHandle[] owners)
        {
            foreach (var owner in owners)
                if (owner != null) owner.DangerousRelease();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (timer != null) timer.Dispose();
            if (inputRelease != null) inputRelease.Dispose();
            if (interruptOwners != null) ReleaseInterrupts(interruptOwners);
        }
        private sealed class TimerHandle : WaitHandle
        {
            public TimerHandle(IntPtr native) { SafeWaitHandle = new SafeWaitHandle(native, true); }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWaitableTimerEx(
            IntPtr attributes, string name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetWaitableTimer(SafeWaitHandle timer,
            ref long due, int period, IntPtr callback, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")] private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForMultipleObjects(uint count,
            [In] IntPtr[] handles, bool waitAll, uint milliseconds);
    }

    internal sealed class WindowSender
    {
        private struct Pair { public IntPtr Window, Key, DownData, UpData, UpKey; public uint Down, Up; }
        private struct ReceiverProbe { public IntPtr Window; public long Expires; }
        private const int ProbeLifetimeMs = 210;
        private sealed class InputGate
        {
            public readonly List<WindowSender> Held = new List<WindowSender>();
            public List<WindowSender> Waiting;
            public int Users;
        }
        private static readonly Dictionary<Windows.WindowLife, InputGate> Gates = new Dictionary<Windows.WindowLife, InputGate>();
        private readonly WaitClock clock;
        private Pair[] keys;
        private int pressed;
        private TargetBinding.Handle previous;
        private InputGate gate;
        private Windows.WindowLife gateLife;
        private ActionSequence.Step reserved;
        private InputGate waitingGate;
        private ActionSequence.Step waitingStep;
        private bool peerReleaseFailed;
        private IntPtr keyLayout;
        private uint[] scanCodes;
        private bool[] mapped;
        private ActionSequence.Step preparedKeyboardStep;
        private Pair[] preparedKeys;
        private TargetBinding.Handle readyTarget;
        private ReceiverProbe[] receiverProbes;
        private int nextProbeSlot;
        private ClickOutcome deliveryFailure;
        private bool releaseMissing;
        private ActionSequence.Step typingStep;
        private TargetBinding.Handle typingTarget;
        private IntPtr typingWindow;
        private int typed;

        public WindowSender(WaitClock clock) { this.clock = clock; }

        public ClickOutcome Send(TargetBinding target, TargetBinding.Handle current, ActionSequence.Step step, double interval,
            double hold, bool foregroundOnly, int idleSeconds, Action<string> onHold, out long started)
        {
            started = 0;
            DetachReleaseWait();
            if (!ReleasePending()) return ClickOutcome.ReleaseFailed;
            releaseMissing = false;
            if (clock.Interrupted) return ClickOutcome.Wait;
            var allowed = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
            if (allowed != ClickOutcome.Sent) return allowed;
            IntPtr keyboard, mouse;
            ScreenPoint point;
            if (!target.Destinations(current, step, out keyboard, out mouse, out point)) return ClickOutcome.LostPoint;
            ScreenPoint drop = default(ScreenPoint);
            if (step.Drop.HasValue && (!target.DragEndpoint(current, mouse, step.Drop.Value, out drop) || !ValidPoint(drop)))
                return ClickOutcome.LostPoint;
            if (step.HasWheel && !Windows.ClientToScreen(mouse, ref point)) return ClickOutcome.LostPoint;
            if (step.HasMouse && !ValidPoint(point)) return ClickOutcome.LostPoint;
            if (current != readyTarget)
            {
                if (receiverProbes == null) receiverProbes = new ReceiverProbe[4];
                else Array.Clear(receiverProbes, 0, receiverProbes.Length);
                nextProbeSlot = 0;
                readyTarget = current;
            }
            var readiness = CheckReceiver(keyboard);
            if (readiness == ClickOutcome.Sent && mouse != keyboard) readiness = CheckReceiver(mouse);
            if (readiness != ClickOutcome.Sent) return readiness;
            UseGate(current.Life);
            if (!Monitor.TryEnter(gate, 2)) return ClickOutcome.Wait;
            int delivered;
            try
            {
                if (clock.Interrupted || !current.IsCurrent) return ClickOutcome.Wait;
                allowed = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                if (allowed != ClickOutcome.Sent) return allowed;
                if (HasReservationConflict(gate, step))
                {
                    clock.ArmReleaseWait();
                    if (gate.Waiting == null) gate.Waiting = new List<WindowSender>();
                    gate.Waiting.Add(this);
                    waitingGate = gate;
                    waitingStep = step;
                    peerReleaseFailed = false;
                    return ClickOutcome.InputHeld;
                }
                started = Stopwatch.GetTimestamp();
                if (step.TextInput != null) return SendText(current, keyboard, step, foregroundOnly, idleSeconds);
                delivered = Press(current, step, keyboard, mouse, point, foregroundOnly, idleSeconds);
                if (pressed != 0)
                {
                    reserved = step;
                    gate.Held.Add(this);
                }
            }
            finally { Monitor.Exit(gate); }
            var outcome = delivered == step.Inputs.Length ? ClickOutcome.Sent : deliveryFailure;
            bool released;
            try
            {
                if (delivered == step.Inputs.Length)
                {
                    if (onHold != null) onHold(step.Chord);
                    outcome = ClickOutcome.Sent;
                    if (step.HasDoubleClick)
                    {
                        outcome = DoubleClick(current, foregroundOnly, idleSeconds);
                    }
                    else if (step.Drop.HasValue)
                    {
                        outcome = Drag(current, point, drop, (double)step.DragTime, foregroundOnly, idleSeconds);
                    }
                    else if (hold < 0)
                    {
                        var poll = WaitClock.Ticks(foregroundOnly || idleSeconds > 0 ? 35 : 160);
                        while (!clock.Interrupted)
                        {
                            outcome = current.IsCurrent ? CheckPolicy(current.Window, foregroundOnly, idleSeconds) : ClickOutcome.LostPoint;
                            if (outcome != ClickOutcome.Sent || !clock.Until(Stopwatch.GetTimestamp() + poll,
                                includePacing: false, precise: false)) break;
                        }
                    }
                    else if (pressed > 0)
                    {
                        var duration = hold > 0 ? hold : step.HasMouse
                            ? Math.Min(22, Math.Max(2, interval / 3))
                            : Math.Min(35, Math.Max(2, interval / 2));
                        var end = Stopwatch.GetTimestamp() + WaitClock.Ticks(duration);
                        if (!foregroundOnly && idleSeconds == 0) clock.Until(end, false);
                        else HoldWhileAllowed(current, end, foregroundOnly, idleSeconds);
                    }
                }
            }
            finally { released = ReleasePending(); }
            if (!released) return ClickOutcome.ReleaseFailed;
            if (releaseMissing) return ClickOutcome.LostPoint;
            if (outcome == ClickOutcome.Blocked)
            {
                allowed = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                if (allowed != ClickOutcome.Sent) return allowed;
            }
            return outcome;
        }

        private static ClickOutcome CheckPolicy(IntPtr window, bool foregroundOnly, int idleSeconds)
        {
            if (foregroundOnly && !Windows.IsForeground(window)) return ClickOutcome.Background;
            if (idleSeconds > 0 && !Windows.UserIdle(idleSeconds)) return ClickOutcome.UserActive;
            return ClickOutcome.Sent;
        }

        private ClickOutcome DoubleClick(TargetBinding.Handle current, bool foregroundOnly, int idleSeconds)
        {
            var dwell = WaitClock.Ticks(8);
            if (!clock.Until(Stopwatch.GetTimestamp() + dwell, false)) return ClickOutcome.Wait;
            var mouse = keys[pressed - 1];
            lock (gate)
            {
                if (!current.Owns(mouse.Window)) return ClickOutcome.LostPoint;
                if (!Post(mouse.Window, mouse.Up, mouse.UpKey, mouse.UpData))
                    return deliveryFailure == ClickOutcome.LostPoint ? ClickOutcome.LostPoint : ClickOutcome.ReleaseFailed;
                pressed--;
            }
            if (!clock.Until(Stopwatch.GetTimestamp() + WaitClock.Ticks(32), false)) return ClickOutcome.Wait;
            lock (gate)
            {
                if (clock.Interrupted) return ClickOutcome.Wait;
                if (!current.Owns(mouse.Window)) return ClickOutcome.LostPoint;
                var policy = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                if (policy != ClickOutcome.Sent) return policy;
                if (!Post(mouse.Window, mouse.Down + 2, mouse.Key, mouse.DownData)) return deliveryFailure;
                keys[pressed++] = mouse;
            }
            clock.Until(Stopwatch.GetTimestamp() + dwell, false);
            return ClickOutcome.Sent;
        }

        private ClickOutcome Drag(TargetBinding.Handle current, ScreenPoint from, ScreenPoint to, double milliseconds,
            bool foregroundOnly, int idleSeconds)
        {
            var began = Stopwatch.GetTimestamp();
            var duration = WaitClock.Ticks(milliseconds);
            var end = began + duration;
            var refresh = WaitClock.Ticks(15);
            var at = began;
            var index = pressed - 1;
            var mouse = keys[index];
            while (at < end)
            {
                if (!clock.Until(Math.Min(end, at + refresh), false)) return ClickOutcome.Wait;
                at = Stopwatch.GetTimestamp();
                var progress = Math.Min(1, (at - began) / (double)duration);
                var next = new ScreenPoint(from.X + (int)Math.Round((to.X - from.X) * progress),
                    from.Y + (int)Math.Round((to.Y - from.Y) * progress));
                var position = Position(next);
                if (position == mouse.UpData && at < end) continue;
                lock (gate)
                {
                    if (clock.Interrupted) return ClickOutcome.Wait;
                    if (!current.Owns(mouse.Window)) return ClickOutcome.LostPoint;
                    var policy = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                    if (policy != ClickOutcome.Sent) return policy;
                    if (!Post(mouse.Window, 0x0200, mouse.Key, position)) return deliveryFailure;
                    mouse.UpData = position;
                    keys[index] = mouse;
                }
            }
            return ClickOutcome.Sent;
        }

        private void HoldWhileAllowed(TargetBinding.Handle current, long deadline, bool foregroundOnly, int idleSeconds)
        {
            var poll = WaitClock.Ticks(35);
            while (!clock.Interrupted)
            {
                if (CheckPolicy(current.Window, foregroundOnly, idleSeconds) != ClickOutcome.Sent) return;
                var now = Stopwatch.GetTimestamp();
                if (now >= deadline) break;
                clock.Until(Math.Min(deadline, now + poll), false);
            }
        }

        private static bool Conflicts(ActionSequence.Step held, ActionSequence.Step next)
        {
            if (held.HasModifiers || next.HasModifiers || held.HasMouse && next.HasMouse || next.TextInput != null) return true;
            return held.SharesKeyWith(next);
        }

        private static bool HasReservationConflict(InputGate gate, ActionSequence.Step step)
        {
            foreach (var other in gate.Held)
                if (Conflicts(other.reserved, step)) return true;
            return false;
        }

        internal bool AwaitRelease()
        {
            bool failed;
            try { clock.WaitForInputRelease(); }
            finally { failed = DetachReleaseWait(); }
            return !failed;
        }

        internal bool DetachReleaseWait()
        {
            if (waitingGate == null) return false;
            lock (waitingGate)
            {
                waitingGate.Waiting.Remove(this);
                waitingGate = null;
                waitingStep = null;
                return peerReleaseFailed;
            }
        }

        private ClickOutcome SendText(TargetBinding.Handle current, IntPtr window, ActionSequence.Step step,
            bool foregroundOnly, int idleSeconds)
        {
            if (!current.Owns(window)) return ClickOutcome.LostPoint;
            if (step.HasNonAsciiText && !IsWindowUnicode(window)) return ClickOutcome.Blocked;
            if (typingStep != step || typingTarget != current)
            {
                typingStep = step;
                typingTarget = current;
                typingWindow = window;
                typed = 0;
            }
            if (typingWindow != window && typed > 0) return ClickOutcome.LostPoint;
            typingWindow = window;
            while (typed < step.TextInput.Length)
            {
                if (clock.Interrupted) return ClickOutcome.Wait;
                if (!current.Owns(window)) return ClickOutcome.LostPoint;
                var policy = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                if (policy != ClickOutcome.Sent) return policy;
                if (!Post(window, 0x0102, (IntPtr)step.TextInput[typed], new IntPtr(1))) return deliveryFailure;
                typed++;
            }
            typed = 0;
            return ClickOutcome.Sent;
        }

        private int Press(TargetBinding.Handle current, ActionSequence.Step step, IntPtr keyboard, IntPtr mouse, ScreenPoint point,
            bool foregroundOnly, int idleSeconds)
        {
            deliveryFailure = ClickOutcome.Wait;
            Pair[] keyboardPlan = null;
            if (step.HasKeyboard)
            {
                var keyThread = current.Thread;
                if (keyboard != current.Window)
                {
                    uint keyboardProcess;
                    keyThread = Windows.Thread(keyboard, out keyboardProcess);
                    if (keyThread == 0 || keyboardProcess != current.Process)
                    {
                        deliveryFailure = ClickOutcome.LostPoint;
                        return 0;
                    }
                }
                var layout = NativeInput.KeyboardLayout(keyThread);
                if (mapped == null)
                {
                    scanCodes = new uint[256];
                    mapped = new bool[256];
                }
                else if (layout != keyLayout)
                {
                    Array.Clear(mapped, 0, mapped.Length);
                    preparedKeyboardStep = null;
                }
                keyLayout = layout;
                if (!step.HasMouse) keyboardPlan = PrepareKeyboard(step);
            }
            previous = current;
            var alt = false;
            var delivered = 0;
            for (var index = 0; index < step.Inputs.Length; index++)
            {
                var key = step.Inputs[index];
                if (clock.Interrupted) break;
                var allowed = CheckPolicy(current.Window, foregroundOnly, idleSeconds);
                if (allowed != ClickOutcome.Sent) { deliveryFailure = allowed; break; }
                var pulse = PointerAction.IsPulse(key);
                if (!pulse && keys == null) keys = new Pair[ActionSequence.MaxInputs];
                Pair packet;
                if (keyboardPlan != null)
                {
                    packet = keyboardPlan[index];
                    packet.Window = keyboard;
                }
                else
                {
                    packet = PointerAction.IsWheel(key) ? Wheel(key, mouse, point, step.MouseModifiers, step.WheelNotches) :
                        key == PointerAction.Hover ? new Pair { Window = mouse, Down = 0x0200, Key = (IntPtr)step.MouseModifiers, DownData = Position(point) } :
                        key < 0 ? Mouse(PointerAction.PhysicalButton(key), mouse, point, step.MouseModifiers) : Key(key, keyboard, Scan(key), alt);
                    if (ActionSequence.Normalize(key) == 0x12) alt = true;
                }
                if (!current.Owns(packet.Window)) { deliveryFailure = ClickOutcome.LostPoint; break; }
                if (key < 0 && !pulse && !Post(packet.Window, 0x0200, (IntPtr)step.MouseModifiers, packet.DownData)) break;
                if (!Post(packet.Window, packet.Down, packet.Key, packet.DownData)) break;
                if (!pulse) keys[pressed++] = packet;
                delivered++;
            }
            return delivered;
        }

        private Pair[] PrepareKeyboard(ActionSequence.Step step)
        {
            if (preparedKeyboardStep == step) return preparedKeys;
            if (preparedKeys == null) preparedKeys = new Pair[ActionSequence.MaxInputs];
            var alt = false;
            for (var index = 0; index < step.Inputs.Length; index++)
            {
                var key = step.Inputs[index];
                preparedKeys[index] = Key(key, IntPtr.Zero, Scan(key), alt);
                if (ActionSequence.Normalize(key) == 0x12) alt = true;
            }
            preparedKeyboardStep = step;
            return preparedKeys;
        }

        private bool Post(IntPtr window, uint message, IntPtr key, IntPtr data)
        {
            if (PostMessage(window, message, key, data)) return true;
            deliveryFailure = PostFailure(Marshal.GetLastWin32Error());
            if (receiverProbes != null)
                for (var index = 0; index < receiverProbes.Length; index++)
                    if (receiverProbes[index].Window == window) { receiverProbes[index].Expires = 0; break; }
            return false;
        }

        internal static ClickOutcome PostFailure(int error)
        {
            switch (error)
            {
                case 1816: return ClickOutcome.Busy;
                case 1400: return ClickOutcome.LostPoint;
                default: return ClickOutcome.Blocked;
            }
        }

        private uint Scan(int key)
        {
            if (!mapped[key])
            {
                scanCodes[key] = NativeInput.ScanCode(key, keyLayout);
                mapped[key] = true;
            }
            return scanCodes[key];
        }

        private void UseGate(Windows.WindowLife life)
        {
            if (gate != null && gateLife == life) return;
            DropGate();
            lock (Gates)
            {
                if (!Gates.TryGetValue(life, out gate)) Gates.Add(life, gate = new InputGate());
                gate.Users++;
                gateLife = life;
            }
        }

        private void DropGate()
        {
            if (gate == null) return;
            lock (Gates) if (--gate.Users == 0) Gates.Remove(gateLife);
            gate = null;
            gateLife = null;
        }

        private bool ReleasePending()
        {
            if (reserved == null) return true;
            lock (gate)
            {
                while (pressed > 0)
                {
                    var packet = keys[pressed - 1];
                    if (!previous.IsCurrent || packet.Window != previous.Window && !previous.Owns(packet.Window)) releaseMissing = true;
                    else if (!Post(packet.Window, packet.Up, packet.UpKey, packet.UpData))
                    {
                        if (deliveryFailure != ClickOutcome.LostPoint) return false;
                        releaseMissing = true;
                    }
                    pressed--;
                }
                ClearReservation(gate);
            }
            return true;
        }

        private void ClearReservation(InputGate gate, bool failed = false)
        {
            var released = reserved;
            gate.Held.Remove(this);
            reserved = null;
            if (released == null || gate.Waiting == null) return;
            foreach (var waiter in gate.Waiting)
            {
                if (!Conflicts(released, waiter.waitingStep)) continue;
                if (failed) waiter.peerReleaseFailed = true;
                if (failed || !HasReservationConflict(gate, waiter.waitingStep)) waiter.clock.SignalInputRelease();
            }
        }

        public bool Finish()
        {
            DetachReleaseWait();
            for (var attempt = 0; attempt < 12; attempt++)
            {
                if (ReleasePending()) break;
                if (attempt < 11) Thread.Sleep(8);
            }
            var released = pressed == 0;
            if (!released) lock (gate)
            {
                pressed = 0;
                ClearReservation(gate, failed: previous.IsCurrent);
            }
            DropGate();
            readyTarget = null;
            return released;
        }

        internal static void PauseMinecraft(IntPtr window)
        {
            uint process;
            var thread = Windows.Thread(window, out process);
            if (thread == 0 || Windows.ForegroundTarget() != window || !Windows.IsMinecraft(window) ||
                !Windows.IsFullscreen(window) || !Windows.CursorCaptured()) return;
            var escape = Key(0x1B, window, NativeInput.ScanCode(0x1B, thread), false);
            if (PostMessage(window, escape.Down, escape.Key, escape.DownData))
                PostMessage(window, escape.Up, escape.UpKey, escape.UpData);
        }

        private static ClickOutcome Probe(IntPtr window)
        {
            IntPtr discarded;
            SetLastError(0);
            if (SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0002 | 0x0020, 115, out discarded) != IntPtr.Zero)
                return ClickOutcome.Sent;
            var error = Marshal.GetLastWin32Error();
            return error == 1400 ? ClickOutcome.LostPoint : error == 5 ? ClickOutcome.Blocked : ClickOutcome.Busy;
        }

        private ClickOutcome CheckReceiver(IntPtr window)
        {
            if (window == IntPtr.Zero) return ClickOutcome.Sent;
            var known = -1;
            var vacant = -1;
            for (var index = 0; index < receiverProbes.Length; index++)
            {
                if (receiverProbes[index].Window == window) { known = index; break; }
                if (vacant < 0 && receiverProbes[index].Window == IntPtr.Zero) vacant = index;
            }
            if (known >= 0 && Stopwatch.GetTimestamp() < receiverProbes[known].Expires) return ClickOutcome.Sent;
            var result = Probe(window);
            if (result != ClickOutcome.Sent) return result;
            var slot = known >= 0 ? known : vacant;
            if (slot < 0)
            {
                slot = nextProbeSlot;
                nextProbeSlot = (nextProbeSlot + 1) % receiverProbes.Length;
            }
            var delay = known >= 0 ? ProbeLifetimeMs : FirstProbeDelay(window);
            receiverProbes[slot] = new ReceiverProbe { Window = window, Expires = Stopwatch.GetTimestamp() + WaitClock.Ticks(delay) };
            return ClickOutcome.Sent;
        }

        private static int FirstProbeDelay(IntPtr window)
        {
            // Give windows started together different first renewal dates. Later renewals use the full lifetime.
            var hash = unchecked((uint)window.ToInt64() * 2654435761u);
            return ProbeLifetimeMs - 93 + 3 * (int)(hash >> 27);
        }

        private static Pair Key(int key, IntPtr window, uint scan, bool alt)
        {
            var data = 1 | ((int)(scan & 255) << 16) | (NativeInput.IsExtended(scan) ? 1 << 24 : 0);
            var altKey = ActionSequence.Normalize(key) == 0x12;
            var system = alt || altKey || key == 0x79;
            if (alt) data |= 1 << 29;
            var up = data | unchecked((int)0xC0000000) | (altKey ? 1 << 29 : 0);
            return new Pair { Window = window, Down = system ? 0x0104u : 0x0100u, Up = system ? 0x0105u : 0x0101u,
                Key = (IntPtr)key, UpKey = (IntPtr)key, DownData = (IntPtr)data, UpData = (IntPtr)up };
        }

        private static Pair Mouse(int key, IntPtr window, ScreenPoint point, int modifiers)
        {
            var down = key == -1 ? 0x0201u : key == -2 ? 0x0204u : key == -3 ? 0x0207u : 0x020bu;
            var flag = key == -1 ? 1 : key == -2 ? 2 : key == -3 ? 16 : key == PointerAction.Side1 ? 32 : 64;
            var button = key == PointerAction.Side1 ? 1 << 16 : key == PointerAction.Side2 ? 2 << 16 : 0;
            var position = Position(point);
            return new Pair { Window = window, Down = down, Up = down + 1, Key = (IntPtr)(modifiers | flag | button),
                UpKey = (IntPtr)(modifiers | button), DownData = position, UpData = position };
        }

        private static Pair Wheel(int key, IntPtr window, ScreenPoint point, int modifiers, int notches)
        {
            var delta = (key == PointerAction.WheelUp || key == PointerAction.WheelRight ? 120 : -120) * notches;
            var direction = key == PointerAction.WheelLeft || key == PointerAction.WheelRight ? 0x020eu : 0x020au;
            return new Pair { Window = window, Down = direction, Key = (IntPtr)(modifiers | (delta << 16)), DownData = Position(point) };
        }

        private static IntPtr Position(ScreenPoint point) { return (IntPtr)((point.Y << 16) | (point.X & 65535)); }
        private static bool ValidPoint(ScreenPoint point)
        {
            return point.X >= Int16.MinValue && point.X <= Int16.MaxValue && point.Y >= Int16.MinValue && point.Y <= Int16.MaxValue;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool PostMessage(
            IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowUnicode(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendMessageTimeout(
            IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("kernel32.dll")] private static extern void SetLastError(uint error);
    }
}
