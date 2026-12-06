using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassClicker
{
    internal sealed class GroupStartReservation
    {
        internal sealed class Member
        {
            public readonly ClickTask Task;
            public readonly TargetBinding Binding;
            public readonly TargetBinding.Handle Window;
            public readonly TargetBinding Output;

            public Member(ClickTask task, TargetBinding binding, TargetBinding.Handle window, TargetBinding output)
            {
                Task = task;
                Binding = binding;
                Window = window;
                Output = output;
            }

            public bool StillBound
            {
                get { return Task.Target == Binding && Binding.Window == Window.Window && Window.IsCurrent; }
            }
        }

        public string Group { get; internal set; }
        public readonly DateTimeOffset When;
        internal readonly long Order;
        internal readonly List<Member> Members;
        public int Count { get { return Members.Count; } }

        internal GroupStartReservation(string group, DateTimeOffset when, long order, List<Member> members)
        {
            Group = group;
            When = when;
            Order = order;
            Members = members;
        }
    }

    internal sealed partial class Workbench
    {
        private static readonly TimeSpan GroupScheduleGrace = TimeSpan.FromSeconds(3);
        private readonly Dictionary<string, GroupStartReservation> groupReservations =
            new Dictionary<string, GroupStartReservation>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, KeyValuePair<string, bool>> groupScheduleNotes =
            new Dictionary<string, KeyValuePair<string, bool>>(StringComparer.OrdinalIgnoreCase);
        private Func<DateTimeOffset> groupScheduleNow = () => DateTimeOffset.Now;
        private DispatcherTimer groupStartTimer;
        private bool watchingGroupClock;
        private long groupScheduleOrder;

        internal int PendingGroupStarts { get { return groupReservations.Count; } }

        internal GroupStartReservation PendingGroupStart(string group)
        {
            GroupStartReservation reservation;
            return group != null && groupReservations.TryGetValue(group, out reservation) ? reservation : null;
        }

        internal int BoundGroupMemberCount(string group)
        {
            var count = 0;
            foreach (var task in tasks)
                if (InGroup(task, group) && task.Target != null && task.Target.Window != IntPtr.Zero) count++;
            return count;
        }

        internal string ReadGroupScheduleNote(string group, out bool warning)
        {
            KeyValuePair<string, bool> note;
            if (group != null && groupScheduleNotes.TryGetValue(group, out note))
            {
                warning = note.Value;
                return note.Key;
            }
            warning = false;
            return null;
        }

        internal void EditGroupStartTime(string group, GlassWindow owner)
        {
            var existing = PendingGroupStart(group);
            var count = BoundGroupMemberCount(group);
            if (existing == null && count == 0)
            {
                SetGroupScheduleNote(group, "组内暂无已绑定的任务。", true);
                return;
            }
            var dialog = new StartTimeDialog(owner, group, count, existing == null ? (DateTimeOffset?)null : existing.When,
                groupScheduleNow);
            SuspendShortcut();
            try
            {
                using (new ForegroundReturn()) if (dialog.ShowDialog() != true) return;
            }
            finally { ResumeShortcut(); }

            if (disposed || exiting) return;
            if (PendingGroupStart(group) != existing)
            {
                SetGroupScheduleNote(group, "预约已变化，请重新打开。", true);
                return;
            }
            if (dialog.RemoveReservation)
            {
                CancelGroupStart(group);
                return;
            }
            string failure;
            if (!ReserveGroupStart(group, dialog.When, out failure)) SetGroupScheduleNote(group, failure, true);
        }

        internal bool ReserveGroupStart(string group, DateTimeOffset when, out string failure)
        {
            failure = null;
            var now = groupScheduleNow();
            if (disposed || exiting || group == null || when <= now ||
                when - now > TimeSpan.FromMilliseconds(RepeatTiming.MaximumDelay))
            {
                failure = "请选择未来 48 小时内的预约时间。";
                return false;
            }
            var members = new List<GroupStartReservation.Member>();
            foreach (var task in tasks)
            {
                if (!InGroup(task, group) || task.Target == null) continue;
                var target = task.Target;
                var window = target.Resolve();
                var output = window == null ? null : target.PinForRun(window);
                if (output != null) members.Add(new GroupStartReservation.Member(task, target, window, output));
            }
            if (members.Count == 0)
            {
                failure = "组内暂无已绑定的任务。";
                return false;
            }
            groupReservations[group] = new GroupStartReservation(group, when, ++groupScheduleOrder, members);
            SetGroupScheduleNote(group, "", false);
            ArmGroupStartTimer();
            return true;
        }

        internal bool CancelGroupStart(string group, string message = "预约已取消")
        {
            if (group == null || !groupReservations.Remove(group)) return false;
            ArmGroupStartTimer();
            SetGroupScheduleNote(group, message, false);
            return true;
        }

        private void CancelGroupStarts()
        {
            if (groupReservations.Count == 0 && groupScheduleNotes.Count == 0) return;
            groupReservations.Clear();
            groupScheduleNotes.Clear();
            ArmGroupStartTimer();
            if (taskGroupsWindow != null) taskGroupsWindow.Refresh();
        }

        private void UpdateGroupStarts(string former = null, string current = null)
        {
            if (groupReservations.Count == 0 && groupScheduleNotes.Count == 0) return;
            foreach (var group in groupScheduleNotes.Keys.ToArray())
                if (!tasks.Any(task => InGroup(task, group))) groupScheduleNotes.Remove(group);
            var renamed = PendingGroupStart(former);
            if (renamed != null && current != null && renamed.Group != current)
            {
                groupReservations.Remove(renamed.Group);
                renamed.Group = current;
                groupReservations.Add(current, renamed);
            }
            foreach (var reservation in groupReservations.Values.ToArray())
            {
                reservation.Members.RemoveAll(member => !tasks.Contains(member.Task) ||
                    !InGroup(member.Task, reservation.Group) || !member.StillBound);
                if (reservation.Count == 0)
                {
                    groupReservations.Remove(reservation.Group);
                    SetGroupScheduleNote(reservation.Group, "预约中的任务已变化", true);
                }
            }
            ArmGroupStartTimer();
            if (taskGroupsWindow != null) taskGroupsWindow.Refresh();
        }

        private void ArmGroupStartTimer()
        {
            if (groupStartTimer != null) groupStartTimer.Stop();
            if (groupReservations.Count == 0)
            {
                if (watchingGroupClock)
                {
                    SystemEvents.TimeChanged -= GroupClockChanged;
                    watchingGroupClock = false;
                }
                return;
            }
            if (groupStartTimer == null)
            {
                groupStartTimer = new DispatcherTimer(DispatcherPriority.Background);
                groupStartTimer.Tick += (sender, args) => DispatchGroupStarts();
            }
            if (!watchingGroupClock)
            {
                try
                {
                    SystemEvents.TimeChanged += GroupClockChanged;
                    watchingGroupClock = true;
                }
                catch (InvalidOperationException) { }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
            var delay = groupReservations.Values.Min(item => item.When) - groupScheduleNow();
            groupStartTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Min(Int32.MaxValue, delay.TotalMilliseconds)));
            groupStartTimer.Start();
        }

        private void GroupClockChanged(object sender, EventArgs args)
        {
            if (!app.Dispatcher.HasShutdownStarted)
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DispatchGroupStarts));
        }

        private void DispatchGroupStarts()
        {
            if (groupStartTimer != null) groupStartTimer.Stop();
            if (exiting || disposed || groupReservations.Count == 0) return;
            var now = groupScheduleNow();
            var due = groupReservations.Values.Where(item => item.When <= now)
                .OrderBy(item => item.When).ThenBy(item => item.Order).ToArray();
            foreach (var reservation in due)
            {
                if (PendingGroupStart(reservation.Group) != reservation) continue;
                groupReservations.Remove(reservation.Group);
                LaunchReservedGroup(reservation);
            }
            ArmGroupStartTimer();
            if (taskGroupsWindow != null) taskGroupsWindow.Refresh();
        }

        private void LaunchReservedGroup(GroupStartReservation reservation)
        {
            if (groupScheduleNow() - reservation.When > GroupScheduleGrace)
            {
                SetGroupScheduleNote(reservation.Group, "预约时间已错过", true);
                return;
            }
            if (!CanStartTaskGroup)
            {
                SetGroupScheduleNote(reservation.Group, "预约到点，输出暂不可用", true);
                return;
            }
            var ready = reservation.Members.Where(member => tasks.Contains(member.Task) &&
                InGroup(member.Task, reservation.Group) && member.StillBound &&
                !member.Task.Worker.State.HasSession).ToArray();
            string rejected = null;
            var started = StartJobs(ready.Select(member => member.Task).ToArray(), false, source: RunSource.ScheduledGroup,
                groupName: reservation.Group, failed: error => rejected = error, scheduledFor: reservation.When,
                originalTargets: ready.ToDictionary(member => member.Task, member => member.Output));
            var message = started == 0 ? rejected ?? "预约到点，暂无可启动任务" : "已按预约启动 " + started + " 枚";
            SetGroupScheduleNote(reservation.Group, message, started == 0);
        }

        private void SetGroupScheduleNote(string group, string message, bool warning)
        {
            if (String.IsNullOrEmpty(message) || !tasks.Any(task => InGroup(task, group))) groupScheduleNotes.Remove(group);
            else groupScheduleNotes[group] = new KeyValuePair<string, bool>(message, warning);
            if (taskGroupsWindow != null) taskGroupsWindow.Refresh();
        }
    }
}
