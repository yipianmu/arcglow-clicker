using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace GlassClicker
{
    internal sealed class PausedRepeatWindow
    {
        public readonly TargetBinding.Handle Target;
        public readonly string Name;

        public PausedRepeatWindow(TargetBinding.Handle target, string name)
        {
            Target = target;
            Name = name;
        }
    }

    internal sealed partial class Workbench
    {
        private struct RepeatApplicationMatch
        {
            public readonly TargetBinding.Handle Target;
            public readonly bool Paused;
            public readonly long RetryAfter;

            public RepeatApplicationMatch(TargetBinding.Handle target, bool paused, long retryAfter)
            {
                Target = target;
                Paused = paused;
                RetryAfter = retryAfter;
            }
        }

        private const int RepeatApplicationCacheLimit = 8;
        private static readonly TimeSpan DefaultRepeatPause = TimeSpan.FromMinutes(10);
        private readonly Dictionary<IntPtr, PausedRepeatWindow> pausedRepeatWindows =
            new Dictionary<IntPtr, PausedRepeatWindow>();
        private readonly HashSet<string> pausedRepeatApplications = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<RepeatApplicationMatch> repeatApplicationMatches;
        private RepeatSuggestionsDialog repeatSuggestionsDialog;
        private DispatcherTimer repeatPauseTimer;
        private long repeatPauseDeadline;

        internal bool RepeatSuggestionsPaused { get { return repeatPauseDeadline != 0; } }
        internal bool RepeatSuggestionsEnabled { get { return RepeatClickSuggestions || RepeatSuggestionsPaused; } }
        internal bool SlowRepeatCadence { get { return preferences.SlowRepeatCadence; } }
        internal bool TrayOnlyRepeatSuggestions { get { return preferences.TrayOnlyRepeatSuggestions; } }
        internal TimeSpan RepeatPauseDuration { get; private set; }
        internal DateTime? RepeatPauseResumeAt
        {
            get
            {
                if (!RepeatSuggestionsPaused) return null;
                return DateTime.UtcNow.AddMilliseconds(Math.Max(0, repeatPauseDeadline - clock.ElapsedMilliseconds)).ToLocalTime();
            }
        }

        private void ToggleRepeatSuggestionPause()
        {
            var error = RepeatSuggestionsPaused ? ResumeRepeatSuggestions() : PauseRepeatSuggestions(DefaultRepeatPause);
            if (error != null) Report(error, true);
        }

        internal string PauseRepeatSuggestions(TimeSpan duration)
        {
            if (disposed || exiting || !RepeatSuggestionsEnabled) return null;
            if (duration <= TimeSpan.Zero || duration.TotalSeconds > LayoutFile.MaxRunSeconds)
                throw new ArgumentOutOfRangeException("duration");
            var previousUntil = preferences.RepeatPauseUntilUtcTicks;
            var previousDuration = preferences.RepeatPauseDurationTicks;
            var started = clock.ElapsedMilliseconds;
            var now = DateTime.UtcNow;
            preferences.RepeatPauseUntilUtcTicks = now.Add(duration).Ticks;
            preferences.RepeatPauseDurationTicks = duration.Ticks;
            var error = SaveSettings();
            if (error != null)
            {
                preferences.RepeatPauseUntilUtcTicks = previousUntil;
                preferences.RepeatPauseDurationTicks = previousDuration;
                return error;
            }
            BeginRepeatPause(duration, duration - TimeSpan.FromMilliseconds(clock.ElapsedMilliseconds - started));
            return null;
        }

        private void BeginRepeatPause(TimeSpan duration, TimeSpan remaining)
        {
            RepeatPauseDuration = duration;
            repeatPauseDeadline = clock.ElapsedMilliseconds + Math.Max(1, (long)Math.Ceiling(remaining.TotalMilliseconds));
            DetachRepeatClickWatch();
            if (repeatSuggestion != null && repeatSuggestion.AwaitingChoice && repeatSuggestion.Replaceable)
                repeatSuggestion.Close();
            ArmRepeatPause();
            RefreshRepeatSuggestionControls(false);
        }

        internal string ResumeRepeatSuggestions()
        {
            return EndRepeatPause(false);
        }

        private string EndRepeatPause(bool expired)
        {
            if (!RepeatSuggestionsPaused) return null;
            var previousUntil = preferences.RepeatPauseUntilUtcTicks;
            var previousDuration = preferences.RepeatPauseDurationTicks;
            ClearRememberedRepeatPause();
            var saveError = expired ? null : SaveSettings();
            if (saveError != null)
            {
                preferences.RepeatPauseUntilUtcTicks = previousUntil;
                preferences.RepeatPauseDurationTicks = previousDuration;
                return saveError;
            }
            ClearRepeatPause();
            var error = !disposed && !exiting && preferences.RepeatClickSuggestions ? ObserveRepeatedClicks(true) : null;
            RefreshRepeatSuggestionControls(false);
            return error;
        }

        private bool RestoreRepeatPause()
        {
            var until = preferences.RepeatPauseUntilUtcTicks;
            var duration = preferences.RepeatPauseDurationTicks;
            var now = DateTime.UtcNow.Ticks;
            if (until <= now || until > DateTime.MaxValue.Ticks || duration <= 0 ||
                duration > TimeSpan.FromSeconds(LayoutFile.MaxRunSeconds).Ticks)
            {
                ClearRememberedRepeatPause();
                return false;
            }
            BeginRepeatPause(TimeSpan.FromTicks(duration), TimeSpan.FromTicks(Math.Min(duration, until - now)));
            return true;
        }

        private void ClearRememberedRepeatPause()
        {
            preferences.RepeatPauseUntilUtcTicks = 0;
            preferences.RepeatPauseDurationTicks = 0;
        }

        internal string ChangeRepeatCadence(bool slow)
        {
            if (SlowRepeatCadence == slow) return null;
            preferences.SlowRepeatCadence = slow;
            var error = SaveSettings();
            if (error != null) preferences.SlowRepeatCadence = !slow;
            else if (repeatClickWatch != null) repeatClickWatch.SetSlowCadence(slow);
            RefreshRepeatSuggestionControls(false);
            return error;
        }

        internal string ChangeRepeatPresentation(bool trayOnly)
        {
            if (TrayOnlyRepeatSuggestions == trayOnly) return null;
            preferences.TrayOnlyRepeatSuggestions = trayOnly;
            var error = SaveSettings();
            if (error != null) preferences.TrayOnlyRepeatSuggestions = !trayOnly;
            else
            {
                if (trayOnly && repeatSuggestion != null && repeatSuggestion.AwaitingChoice && repeatSuggestion.Replaceable)
                    repeatSuggestion.Close();
                UpdateRepeatNotice();
            }
            RefreshRepeatSuggestionControls(false);
            return error;
        }

        private void ArmRepeatPause()
        {
            if (!RepeatSuggestionsPaused) return;
            if (repeatPauseTimer == null)
            {
                repeatPauseTimer = new DispatcherTimer(DispatcherPriority.Background);
                repeatPauseTimer.Tick += (sender, args) =>
                {
                    repeatPauseTimer.Stop();
                    if (clock.ElapsedMilliseconds < repeatPauseDeadline) ArmRepeatPause();
                    else
                    {
                        var error = EndRepeatPause(true);
                        if (error != null) Report(error, true);
                    }
                };
            }
            repeatPauseTimer.Stop();
            repeatPauseTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, repeatPauseDeadline - clock.ElapsedMilliseconds));
            repeatPauseTimer.Start();
        }

        private void ClearRepeatPause()
        {
            repeatPauseDeadline = 0;
            RepeatPauseDuration = TimeSpan.Zero;
            if (repeatPauseTimer != null) repeatPauseTimer.Stop();
        }

        private void DetachRepeatClickWatch()
        {
            if (repeatClickWatch == null) return;
            repeatClickWatch.Dispose();
            repeatClickWatch = null;
        }

        private PausedRepeatWindow PauseRepeatWindow(RepeatClickOffer offer)
        {
            if (!offer.Handle.IsCurrent) return null;
            var window = new PausedRepeatWindow(offer.Handle, offer.Binding.Name);
            pausedRepeatWindows[window.Target.Window] = window;
            RefreshRepeatSuggestionControls(true);
            return window;
        }

        internal bool ResumeRepeatWindow(PausedRepeatWindow paused)
        {
            PausedRepeatWindow current;
            var window = paused.Target.Window;
            if (!pausedRepeatWindows.TryGetValue(window, out current) || current != paused) return false;
            pausedRepeatWindows.Remove(window);
            repeatCooldowns.Forget(window, paused.Target.Life);
            RefreshRepeatSuggestionControls(true);
            return true;
        }

        internal void ResumeAllRepeatWindows()
        {
            if (pausedRepeatWindows.Count == 0) return;
            foreach (var paused in pausedRepeatWindows.Values)
                repeatCooldowns.Forget(paused.Target.Window, paused.Target.Life);
            pausedRepeatWindows.Clear();
            RefreshRepeatSuggestionControls(true);
        }

        private void RetirePausedRepeatWindow(IntPtr window)
        {
            PausedRepeatWindow paused;
            if (!pausedRepeatWindows.TryGetValue(window, out paused) || !paused.Target.Life.Destroyed) return;
            pausedRepeatWindows.Remove(window);
            RefreshRepeatSuggestionControls(true);
        }

        internal PausedRepeatWindow[] ReadPausedRepeatWindows()
        {
            if (pausedRepeatWindows.Count == 0) return new PausedRepeatWindow[0];
            foreach (var paused in pausedRepeatWindows.Values.Where(item => !item.Target.IsCurrent).ToArray())
                pausedRepeatWindows.Remove(paused.Target.Window);
            return pausedRepeatWindows.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Target.Window.ToInt64()).ToArray();
        }

        private bool SkipRepeatWindow(IntPtr window)
        {
            PausedRepeatWindow paused;
            return (pausedRepeatWindows.TryGetValue(window, out paused) && paused.Target.IsCurrent) ||
                repeatCooldowns.Blocks(window);
        }

        private bool SkipRepeatWindowWithApplications(IntPtr window)
        {
            return SkipRepeatWindow(window) || IsRepeatApplicationPaused(window);
        }

        private bool SkipRepeatCandidate(IntPtr window)
        {
            return SkipRepeatWindow(window) ||
                (pausedRepeatApplications.Count != 0 && IsRepeatApplicationPaused(window));
        }

        private Func<IntPtr, bool> RepeatWindowFilter()
        {
            return pausedRepeatApplications.Count == 0 ? (Func<IntPtr, bool>)SkipRepeatWindow : SkipRepeatWindowWithApplications;
        }

        private static bool CanPauseRepeatApplication(string image)
        {
            if (String.IsNullOrWhiteSpace(image)) return false;
            try
            {
                return Path.IsPathRooted(image) &&
                    !String.Equals(Path.GetFileName(image), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
        }

        private bool IsRepeatApplicationPaused(IntPtr window)
        {
            var matches = repeatApplicationMatches;
            if (matches != null)
                for (var index = 0; index < matches.Count; index++)
                {
                    var match = matches[index];
                    if (match.Target.Window != window) continue;
                    if (match.Target.Life.Destroyed || lifecycleHook == IntPtr.Zero && !match.Target.IsCurrent ||
                        match.RetryAfter != 0 && clock.ElapsedMilliseconds >= match.RetryAfter)
                    {
                        matches.RemoveAt(index);
                        break;
                    }
                    if (index != 0)
                    {
                        matches.RemoveAt(index);
                        matches.Insert(0, match);
                    }
                    return match.Paused;
                }

            var target = new TargetBinding.Handle(window);
            if (target.Life == null) return false;
            var paused = target.Image != null && pausedRepeatApplications.Contains(target.Image);
            if (matches == null) matches = repeatApplicationMatches = new List<RepeatApplicationMatch>(RepeatApplicationCacheLimit);
            if (matches.Count == RepeatApplicationCacheLimit) matches.RemoveAt(RepeatApplicationCacheLimit - 1);
            matches.Insert(0, new RepeatApplicationMatch(target, paused, target.Image == null ? clock.ElapsedMilliseconds + 1250 : 0));
            return paused;
        }

        internal string[] ReadPausedRepeatApplications()
        {
            return pausedRepeatApplications.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private string SavePausedApplications()
        {
            var previous = preferences.PausedRepeatApplications;
            preferences.PausedRepeatApplications = ReadPausedRepeatApplications();
            var error = SaveSettings();
            if (error != null) preferences.PausedRepeatApplications = previous;
            else
            {
                if (repeatApplicationMatches != null) repeatApplicationMatches.Clear();
                if (repeatClickWatch != null) repeatClickWatch.SetRepeatWindowFilter(RepeatWindowFilter());
            }
            return error;
        }

        private string PauseRepeatApplication(RepeatSuggestionWindow prompt, PausedRepeatWindow paused)
        {
            PausedRepeatWindow current;
            if (!pausedRepeatWindows.TryGetValue(paused.Target.Window, out current) || current != paused) return "此窗已恢复建议";
            var image = paused.Target.Image;
            if (!paused.Target.IsCurrent || !CanPauseRepeatApplication(image)) return "原应用已不可用";
            if (!pausedRepeatApplications.Add(image)) return "应用建议已暂停";
            var error = SavePausedApplications();
            if (error != null)
            {
                pausedRepeatApplications.Remove(image);
                return error;
            }
            ResumeRepeatWindow(paused);
            ForgetRecentRepeatApplication(image);
            prompt.ShowApplicationPaused(() => ResumeRepeatApplication(image));
            return null;
        }

        internal string ResumeRepeatApplication(string image)
        {
            if (!pausedRepeatApplications.Remove(image)) return null;
            var error = SavePausedApplications();
            if (error != null) pausedRepeatApplications.Add(image);
            else RefreshRepeatSuggestionControls(true);
            return error;
        }

        internal string ResumeAllRepeatApplications()
        {
            if (pausedRepeatApplications.Count == 0) return null;
            var previous = ReadPausedRepeatApplications();
            pausedRepeatApplications.Clear();
            var error = SavePausedApplications();
            if (error != null) pausedRepeatApplications.UnionWith(previous);
            else RefreshRepeatSuggestionControls(true);
            return error;
        }

        internal void ShowRepeatSuggestionControls(SettingsDialog owner)
        {
            if (disposed || exiting) return;
            if (repeatSuggestionsDialog != null)
            {
                repeatSuggestionsDialog.OpenFromSettings(owner);
                repeatSuggestionsDialog.Activate();
                return;
            }
            var foreground = new ForegroundReturn();
            var dialog = new RepeatSuggestionsDialog(this, owner);
            repeatSuggestionsDialog = dialog;
            dialog.Closed += (sender, args) =>
            {
                repeatSuggestionsDialog = null;
                if (disposed || exiting) return;
                if (dialog.SettingsOwner == null) foreground.Dispose();
                else dialog.SettingsOwner.ReturnToRepeatSettings();
            };
            var origin = owner == null ? Windows.Cursor() : owner.Position;
            var area = Glass.Screen(origin).WorkingArea;
            dialog.Height = Math.Min(dialog.Height, Math.Max(265, area.Height / dialog.Scale - 14));
            ShowWindow(dialog, new ScreenPoint(origin.X + 14, origin.Y + 16));
        }

        private void RefreshRepeatSuggestionControls(bool windowsChanged)
        {
            if (repeatSuggestionsDialog != null) repeatSuggestionsDialog.RefreshControls(windowsChanged);
            if (settingsDialog != null) settingsDialog.RefreshRepeatSuggestions();
        }
    }
}
