using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace GlassClicker
{
    internal enum RunSource { Task, Group, Scheduled, Shortcut, OneShot, ShortcutOnce, ShortcutHeld, Draft, Suggestion, SuggestionTrial, NamedGroup, ScheduledGroup }

    internal sealed class RunRecord
    {
        private readonly object sync = new object();
        private RepeatWorker active;
        private RunDiagnostics completed;
        private readonly Action changed;
        private string startSearch;

        public readonly long Id, TaskId, Limit;
        public readonly string TaskName, ProfileName, GroupName;
        public readonly RunSource Source;
        public readonly DateTimeOffset Start;
        public readonly DateTimeOffset? ScheduledFor;
        public readonly decimal Interval;
        public readonly int Delay;

        public RunRecord(long id, long taskId, string name, string profileName, RunSource source, decimal interval, int delay,
            long limit, RepeatWorker worker, Action changed, string groupName, DateTimeOffset? scheduledFor)
        {
            Id = id;
            TaskId = taskId;
            TaskName = name;
            ProfileName = profileName;
            GroupName = groupName;
            Source = source;
            Interval = interval;
            Delay = delay;
            Limit = limit;
            Start = DateTimeOffset.Now;
            ScheduledFor = scheduledFor;
            active = worker;
            this.changed = changed;
        }

        public bool IsComplete { get { lock (sync) return active == null; } }
        public bool IsTrial { get { return Source == RunSource.Draft || Source == RunSource.OneShot ||
            Source == RunSource.ShortcutOnce || Source == RunSource.SuggestionTrial; } }
        public string AnonymousTask { get { return "任务 " + TaskId.ToString(CultureInfo.InvariantCulture); } }
        public string Title { get { return String.IsNullOrEmpty(TaskName) ? AnonymousTask : TaskName; } }
        internal string StartSearch
        {
            get { return startSearch ?? (startSearch = Start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)); }
        }

        public void Finish(RunDiagnostics metrics)
        {
            lock (sync)
            {
                completed = metrics;
                active = null;
            }
            changed();
        }

        public RunDiagnostics Read()
        {
            RepeatWorker worker;
            lock (sync)
            {
                worker = active;
                if (worker == null) return completed;
            }
            var current = worker.LatestDiagnostics();
            lock (sync) return active == null ? completed : current;
        }
    }

    internal struct RunReading
    {
        public readonly RunRecord Record;
        public readonly RunDiagnostics Metrics;
        public readonly long CapturedAt;

        public RunReading(RunRecord record, long now)
        {
            Record = record;
            var metrics = record.Read();
            metrics.EndWait(now);
            Metrics = metrics;
            CapturedAt = now;
        }
    }

    internal sealed class RunJournal
    {
        public const int Capacity = 192;
        private readonly List<RunRecord> entries = new List<RunRecord>();
        private readonly List<RunRecord> cleared = new List<RunRecord>();
        private long sequence;
        private int revision;

        public int Revision { get { return Volatile.Read(ref revision); } }
        public event Action Changed;
        public bool CanUndoClear { get { return cleared.Count > 0 && entries.Count < Capacity; } }

        public RunRecord Create(long taskId, string name, string profileName, RunSource source, decimal interval,
            int delay, long limit, RepeatWorker worker, string groupName = null, DateTimeOffset? scheduledFor = null)
        {
            return new RunRecord(++sequence, taskId, name, profileName, source, interval, delay, limit, worker, MarkChanged, groupName, scheduledFor);
        }

        public void Track(RunRecord record)
        {
            if (entries.Count >= Capacity)
            {
                var oldest = entries.FindIndex(item => item.IsComplete);
                if (oldest >= 0) entries.RemoveAt(oldest);
            }
            entries.Add(record);
            MarkChanged();
        }

        public RunRecord[] Snapshot()
        {
            var items = entries.ToArray();
            Array.Reverse(items);
            return items;
        }

        public int ClearCompleted()
        {
            var removed = new List<RunRecord>();
            entries.RemoveAll(item =>
            {
                if (!item.IsComplete) return false;
                removed.Add(item);
                return true;
            });
            if (removed.Count == 0) return 0;
            cleared.Clear();
            cleared.AddRange(removed);
            MarkChanged();
            return removed.Count;
        }

        public int UndoClear()
        {
            if (!CanUndoClear) return 0;
            var count = Math.Min(Capacity - entries.Count, cleared.Count);
            for (var index = cleared.Count - count; index < cleared.Count; index++) entries.Add(cleared[index]);
            cleared.Clear();
            entries.Sort((left, right) => left.Id.CompareTo(right.Id));
            MarkChanged();
            return count;
        }

        private void MarkChanged()
        {
            Interlocked.Increment(ref revision);
            var handler = Changed;
            if (handler != null) handler();
        }
    }

    internal static class RunReport
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static string SourceText(RunSource source)
        {
            switch (source)
            {
                case RunSource.Group: return "全部开始";
                case RunSource.Scheduled: return "预约启动";
                case RunSource.Shortcut: return "快捷键";
                case RunSource.OneShot: return "试跑一轮";
                case RunSource.ShortcutOnce: return "快捷键单次";
                case RunSource.ShortcutHeld: return "按住快捷键";
                case RunSource.Draft: return "选区试跑";
                case RunSource.Suggestion: return "接手重复点击";
                case RunSource.SuggestionTrial: return "试跑点击建议";
                case RunSource.NamedGroup: return "启动分组";
                case RunSource.ScheduledGroup: return "预约启动分组";
                default: return "开始任务";
            }
        }

        public static string Status(RunDiagnostics metrics)
        {
            if (metrics.End != RunEnd.None) return RunDiagnostics.EndText(metrics.End);
            switch (metrics.Phase)
            {
                case RunPhase.Delay: return "等待开始";
                case RunPhase.Paused: return metrics.SystemPause ? "系统暂停" : metrics.EditingPause ? "编辑暂停" : "已暂停";
                case RunPhase.Waiting:
                    switch (metrics.LastWait)
                    {
                        case ClickOutcome.LostPoint: return "等待目标恢复";
                        case ClickOutcome.Busy: return "等待窗口响应";
                        case ClickOutcome.Blocked: return "等待接收权限";
                        case ClickOutcome.Background: return "等待目标前台";
                        case ClickOutcome.UserActive: return "等待用户空闲";
                        case ClickOutcome.InputHeld: return "等待同窗按键释放";
                        default: return "重试发送";
                    }
                default: return metrics.Holding ? "按住中" : "运行中";
            }
        }

        public static bool IsIncident(RunDiagnostics metrics)
        {
            return metrics.Lost > 0 || metrics.Busy > 0 || metrics.Blocked > 0 ||
                metrics.End == RunEnd.TargetLost || metrics.End == RunEnd.ReleaseFailed || metrics.End == RunEnd.PeerReleaseFailed;
        }

        public static double Elapsed(RunDiagnostics metrics, long now)
        {
            return Milliseconds((metrics.EndedAt != 0 ? metrics.EndedAt : now) - metrics.StartedAt);
        }

        public static double PauseTime(RunDiagnostics metrics, long now)
        {
            return Milliseconds(metrics.PausedTicks + (metrics.PausedSince != 0 ? now - metrics.PausedSince : 0));
        }

        public static double? FirstOutput(RunDiagnostics metrics)
        {
            return metrics.FirstOutputAt == 0 ? (double?)null : Milliseconds(metrics.FirstOutputAt - metrics.StartedAt);
        }

        private static double Milliseconds(long ticks) { return Math.Max(0, ticks) * 1000.0 / Stopwatch.Frequency; }
        private static string Number(double milliseconds) { return milliseconds.ToString("0.###", Invariant); }

        public static string Timing(long total, long maximum, long samples)
        {
            return "平均 " + Number(Milliseconds(total) / samples) + " ms · 最大 " + Number(Milliseconds(maximum)) + " ms";
        }

        public static string Duration(double milliseconds)
        {
            if (milliseconds < 1000) return milliseconds.ToString("0", Invariant) + " ms";
            if (milliseconds < 60000) return (milliseconds / 1000).ToString("0.0", Invariant) + " 秒";
            var elapsed = TimeSpan.FromMilliseconds(milliseconds);
            return elapsed.TotalHours < 1 ? elapsed.ToString(@"m\:ss") :
                ((int)elapsed.TotalHours).ToString(Invariant) + elapsed.ToString(@"\:mm\:ss");
        }

        public static string WaitDuration(long ticks) { return Duration(Milliseconds(ticks)); }

        public static string Header()
        {
            var version = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                typeof(RunReport).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return "弧光连点器 " + (version == null ? "" : version.InformationalVersion) + Environment.NewLine +
                "Windows " + Environment.OSVersion.Version + " · " + (Environment.Is64BitProcess ? "64 位" : "32 位") + Environment.NewLine +
                "计时频率 " + Stopwatch.Frequency.ToString(Invariant) + " Hz";
        }

        public static string Text(IEnumerable<RunReading> records)
        {
            var result = new StringBuilder(Header());
            foreach (var reading in records)
            {
                var row = reading.Record;
                var run = reading.Metrics;
                var now = reading.CapturedAt;
                result.AppendLine().AppendLine().Append('#').Append(row.Id).Append(" · ").Append(row.AnonymousTask)
                    .Append(" · ").Append(row.Start.ToString("yyyy-MM-dd HH:mm:ss zzz", Invariant));
                result.AppendLine().Append(SourceText(row.Source)).Append(" · ").Append(Status(run)).Append(" · ")
                    .Append(run.Cycles).Append(" 轮 · ").Append(run.Steps).Append(" 步 · ").Append(Duration(Elapsed(run, now)));
                result.AppendLine().Append("设定间隔 ").Append(RepeatTiming.Store(row.Interval)).Append(" ms · 启动延迟 ")
                    .Append(row.Delay).Append(" ms · 轮次 ").Append(row.Limit == 0 ? "不限" : row.Limit.ToString(Invariant));
                if (FirstOutput(run).HasValue)
                    result.AppendLine().Append("首次提交 ").Append(Duration(FirstOutput(run).Value));
                if (run.TimingSamples != 0)
                {
                    result.AppendLine().Append("计时样本 ").Append(run.TimingSamples).Append(" 步");
                    result.AppendLine().Append("唤醒延迟 ").Append(Timing(run.WakeDelayTicks, run.MaxWakeDelayTicks, run.TimingSamples));
                    result.AppendLine().Append("提交准备 ").Append(Timing(run.PrepareTicks, run.MaxPrepareTicks, run.TimingSamples));
                }
                if (run.Pauses != 0)
                    result.AppendLine().Append("暂停 ").Append(run.Pauses).Append(" 次 · ").Append(Duration(PauseTime(run, now)));
                if (run.ActionChanges != 0 || run.TargetChanges != 0)
                    result.AppendLine().Append("动作热更 ").Append(run.ActionChanges).Append(" 次 · 目标热更 ").Append(run.TargetChanges).Append(" 次");
                if (run.WaitTicks != 0)
                {
                    result.AppendLine().Append("总等待 ").Append(WaitDuration(run.WaitTicks));
                    if (run.ForegroundWaitTicks != 0) result.Append(" · 等目标前台 ").Append(WaitDuration(run.ForegroundWaitTicks));
                    if (run.IdleWaitTicks != 0) result.Append(" · 等用户空闲 ").Append(WaitDuration(run.IdleWaitTicks));
                    if (run.InputHoldWaitTicks != 0) result.Append(" · 等同窗按键 ").Append(run.InputHeld)
                        .Append(" 次 · ").Append(WaitDuration(run.InputHoldWaitTicks));
                }
                if (run.Lost != 0 || run.Busy != 0 || run.Blocked != 0 || run.Background != 0 || run.UserActive != 0 || run.Contended != 0)
                    result.AppendLine().Append("等待次数 ").Append(run.Lost).Append(" 失联 / ").Append(run.Busy).Append(" 忙碌 / ")
                        .Append(run.Blocked).Append(" 权限 / ").Append(run.Background).Append(" 前台 / ")
                        .Append(run.UserActive).Append(" 用户空闲 / ").Append(run.Contended - run.InputHeld).Append(" 发送重试");
            }
            return result.AppendLine().ToString();
        }

        public static string Csv(IEnumerable<RunReading> records)
        {
            var result = new StringBuilder();
            result.AppendLine("run_id,task_id,started_at,ended_at,source,phase,end_reason,current_wait,interval_ms,delay_ms,cycle_limit," +
                "cycles,submitted_steps,elapsed_ms,first_output_ms,pauses,paused_ms,action_changes,target_changes," +
                "target_lost_retries,busy_retries,permission_retries,foreground_retries,idle_retries,contention_retries," +
                "waiting_ms,foreground_wait_ms,idle_wait_ms,timed_steps,wake_avg_ms,wake_max_ms,prepare_avg_ms,prepare_max_ms," +
                "input_hold_waits,input_hold_wait_ms");
            foreach (var reading in records)
            {
                var row = reading.Record;
                var run = reading.Metrics;
                var now = reading.CapturedAt;
                var elapsed = Elapsed(run, now);
                var fields = new object[] { row.Id, row.TaskId, row.Start.ToString("o", Invariant),
                    run.EndedAt == 0 ? "" : row.Start.AddMilliseconds(elapsed).ToString("o", Invariant), row.Source, run.Phase,
                    run.End == RunEnd.None ? "" : run.End.ToString(), run.Phase != RunPhase.Waiting ? "" : run.LastWait.ToString(),
                    row.Interval, row.Delay, row.Limit, run.Cycles, run.Steps, Number(elapsed),
                    FirstOutput(run).HasValue ? Number(FirstOutput(run).Value) : "", run.Pauses,
                    Number(PauseTime(run, now)), run.ActionChanges, run.TargetChanges, run.Lost, run.Busy, run.Blocked,
                    run.Background, run.UserActive, run.Contended, Number(Milliseconds(run.WaitTicks)),
                    Number(Milliseconds(run.ForegroundWaitTicks)), Number(Milliseconds(run.IdleWaitTicks)), run.TimingSamples,
                    run.TimingSamples == 0 ? "" : Number(Milliseconds(run.WakeDelayTicks) / run.TimingSamples),
                    run.TimingSamples == 0 ? "" : Number(Milliseconds(run.MaxWakeDelayTicks)),
                    run.TimingSamples == 0 ? "" : Number(Milliseconds(run.PrepareTicks) / run.TimingSamples),
                    run.TimingSamples == 0 ? "" : Number(Milliseconds(run.MaxPrepareTicks)), run.InputHeld,
                    Number(Milliseconds(run.InputHoldWaitTicks)) };
                result.AppendLine(String.Join(",", fields.Select(value => Convert.ToString(value, Invariant))));
            }
            return result.ToString();
        }
    }
}
