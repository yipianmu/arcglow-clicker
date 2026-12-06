using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace GlassClicker
{
    internal sealed class RecentRepeat
    {
        private readonly RepeatClickOffer initial;
        private int phase;
        private string preview;
        public RepeatClickOffer Offer { get; private set; }
        public long Expires;
        public bool TrayNotice;
        public decimal Speed = 1;
        public RepeatScope Scope;
        public bool SpeedChosen, ScopeChosen;

        public RecentRepeat(RepeatClickOffer offer, long expires)
        {
            Offer = initial = offer;
            Expires = expires;
        }

        public string Preview
        {
            get
            {
                if (preview != null) return preview;
                var first = DescribeStep(Offer.Sequence.Steps[0]);
                return preview = Offer.Pattern.Count == 1 ? first : first + " → " + DescribeStep(Offer.Sequence.Steps[1]) +
                    (Offer.Pattern.Count > 2 ? " …" : "");
            }
        }

        public int MatchPhase(RepeatClickOffer offer)
        {
            return Offer.Handle.Life == offer.Handle.Life ? Offer.MatchRecentPhase(offer, initial, phase) : -1;
        }

        public void UpdateOffer(RepeatClickOffer offer, int startingPhase)
        {
            Offer = offer;
            phase = startingPhase;
            preview = null;
        }

        private static string DescribeStep(ActionSequence.Step step)
        {
            var point = step.Anchor.Value;
            return step.Chord + " " + point.X.ToString(CultureInfo.InvariantCulture) + "," +
                point.Y.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal sealed partial class Workbench
    {
        private const int RecentRepeatLifetime = 120000;
        private const int RecentRepeatWindowLimit = 6, RecentRepeatPerWindow = 3;
        private readonly List<RecentRepeat> recentRepeats = new List<RecentRepeat>(RecentRepeatWindowLimit * RecentRepeatPerWindow);
        private RepeatHistoryWindow repeatHistory;
        private RepeatSuggestionWindow historyReview;
        private RecentRepeat repeatSuggestionEntry;
        private Drawing.Icon repeatNoticeIcon;
        private DispatcherTimer repeatNoticeTimer;
        private long repeatNoticeDeadline;
        private bool repeatNoticeVisible;

        private RecentRepeat RememberRecentRepeat(RepeatClickOffer offer, long now, bool historyOnly)
        {
            TrimRecentRepeats(now);
            int phase;
            var remembered = FindRecentRhythm(offer, out phase);
            if (remembered == null) remembered = new RecentRepeat(offer, now + RecentRepeatLifetime);
            else remembered.UpdateOffer(offer, phase);
            if (historyOnly && (repeatHistory == null || !repeatHistory.IsVisible)) remembered.TrayNotice = true;
            StoreRecentRepeat(remembered, now);
            return remembered;
        }

        private RecentRepeat FindRecentRhythm(RepeatClickOffer offer, out int phase)
        {
            foreach (var entry in recentRepeats)
            {
                phase = entry.MatchPhase(offer);
                if (phase >= 0) return entry;
            }
            phase = 0;
            return null;
        }

        private RecentRepeat ActivelyReviewedRepeat()
        {
            return repeatSuggestion != null && !repeatSuggestion.Replaceable && !repeatSuggestion.IsTakeover ?
                repeatSuggestionEntry : null;
        }

        private void StoreRecentRepeat(RecentRepeat entry, long now)
        {
            if (!recentRepeats.Remove(entry))
            {
                var target = entry.Offer.Handle.Life;
                var reviewing = ActivelyReviewedRepeat();
                var count = 0;
                var earliest = -1;
                for (var index = 0; index < recentRepeats.Count; index++)
                    if (recentRepeats[index].Offer.Handle.Life == target)
                    {
                        count++;
                        if (recentRepeats[index] != reviewing) earliest = index;
                    }
                if (count >= RecentRepeatPerWindow) recentRepeats.RemoveAt(earliest);
                else if (count == 0 && recentRepeats.Count >= RecentRepeatWindowLimit)
                {
                    var windows = new HashSet<Windows.WindowLife>();
                    var protectedWindow = reviewing == null ? null : reviewing.Offer.Handle.Life;
                    Windows.WindowLife oldest = null;
                    foreach (var former in recentRepeats)
                    {
                        var life = former.Offer.Handle.Life;
                        if (windows.Add(life) && life != protectedWindow) oldest = life;
                    }
                    if (windows.Count >= RecentRepeatWindowLimit)
                        recentRepeats.RemoveAll(former => former.Offer.Handle.Life == oldest);
                }
            }
            entry.Expires = now + RecentRepeatLifetime;
            recentRepeats.Insert(0, entry);
            RefreshRepeatHistory();
            UpdateRepeatNotice();
        }

        private bool HasRecentRepeat()
        {
            if (!RepeatSuggestionsEnabled || !CanObserveRepeatClicks()) return false;
            if (TrimRecentRepeats(clock.ElapsedMilliseconds))
            {
                RefreshRepeatHistory();
                UpdateRepeatNotice();
            }
            return recentRepeats.Count != 0 || repeatHistory != null;
        }

        private bool TrimRecentRepeats(long now)
        {
            var previousCount = recentRepeats.Count;
            var reviewing = ActivelyReviewedRepeat();
            for (var index = previousCount - 1; index >= 0; index--)
                if (recentRepeats[index] != reviewing && recentRepeats[index].Expires <= now) recentRepeats.RemoveAt(index);
            return recentRepeats.Count != previousCount;
        }

        private void RefreshRepeatHistory(bool refreshTargets = false)
        {
            if (repeatHistory == null || !repeatHistory.IsVisible) return;
            TrimRecentRepeats(clock.ElapsedMilliseconds);
            repeatHistory.RefreshRows(recentRepeats, refreshTargets || lifecycleHook == IntPtr.Zero || surfaceHook == IntPtr.Zero);
        }

        private void UpdateRecentWindow(IntPtr window, bool renamed = false)
        {
            if (repeatHistory == null || !repeatHistory.IsVisible) return;
            var affected = false;
            foreach (var entry in recentRepeats)
            {
                if (entry.Offer.Handle.Window != window) continue;
                if (renamed) entry.Offer.Binding.InvalidateName();
                affected = true;
            }
            if (!affected) return;
            if (TrimRecentRepeats(clock.ElapsedMilliseconds))
            {
                repeatHistory.RefreshRows(recentRepeats);
                UpdateRepeatNotice();
            }
            repeatHistory.RefreshTarget(window, renamed);
        }

        private void ReviewRecentRepeat()
        {
            if (!HasRecentRepeat()) return;
            if (historyReview != null)
            {
                historyReview.RaiseWithoutFocus();
                return;
            }
            if (repeatSuggestion != null && !repeatSuggestion.Replaceable && !repeatSuggestion.IsTakeover)
            {
                if (repeatSuggestion.AwaitingChoice) repeatSuggestion.ReviewFromTray();
                else repeatSuggestion.RaiseWithoutFocus();
                return;
            }
            if (repeatHistory != null)
            {
                RefreshRepeatHistory(refreshTargets: true);
                repeatHistory.Activate();
                return;
            }
            if (repeatSuggestion != null) repeatSuggestion.Close();
            var dialog = new RepeatHistoryWindow(this, OpenHistoryReview, ForgetRecentRepeat, RestoreDismissedRepeat);
            repeatHistory = dialog;
            dialog.Closed += (sender, args) => { if (repeatHistory == dialog) repeatHistory = null; };
            dialog.IsVisibleChanged += (sender, args) =>
            {
                if (dialog.IsVisible)
                    foreach (var entry in recentRepeats) entry.TrayNotice = false;
                UpdateRepeatNotice();
            };
            dialog.RefreshRows(recentRepeats);
            var origin = Windows.Cursor();
            var area = Glass.Screen(origin).WorkingArea;
            var height = dialog.PreferredHeight(recentRepeats.Count);
            var availableHeight = Math.Max(180, area.Height / dialog.Scale - 16);
            dialog.Height = Math.Min(height, availableHeight);
            ShowWindow(dialog, new ScreenPoint(origin.X + 14, origin.Y + 16));
            dialog.FitVisibleRows(availableHeight);
            dialog.FocusSelection();
        }

        private void OpenHistoryReview(RecentRepeat entry)
        {
            var parent = repeatHistory;
            if (parent == null || !parent.IsVisible || !HasRecentRepeat()) return;
            if (!recentRepeats.Contains(entry))
            {
                RefreshRepeatHistory();
                parent.Notice("这条建议已过期");
                return;
            }
            parent.RememberViewport();
            parent.Hide();
            parent.ReturnForeground();
            if (!ShowRepeatOffer(entry, parent)) parent.Notice("窗口周围没有足够空间显示脚本");
        }

        private void CloseRepeatHistory(bool closeReview = false)
        {
            var review = historyReview;
            historyReview = null;
            if (repeatHistory != null) repeatHistory.Close();
            if (closeReview && review != null) review.Close();
        }

        private void ClearRecentRepeats()
        {
            recentRepeats.Clear();
            CloseRepeatHistory();
            UpdateRepeatNotice();
        }

        private bool ForgetRecentRepeat(RecentRepeat entry)
        {
            if (!recentRepeats.Remove(entry)) return false;
            RefreshRepeatHistory();
            UpdateRepeatNotice();
            return true;
        }

        private RecentRepeat RestoreDismissedRepeat(RecentRepeat entry)
        {
            if (entry.Offer.Handle.Image != null && pausedRepeatApplications.Contains(entry.Offer.Handle.Image)) return null;
            var now = clock.ElapsedMilliseconds;
            TrimRecentRepeats(now);
            int phase;
            var current = FindRecentRhythm(entry.Offer, out phase) ?? entry;
            if (current != entry)
            {
                if (!current.SpeedChosen)
                {
                    current.Speed = entry.Speed;
                    current.SpeedChosen = entry.SpeedChosen;
                }
                if (!current.ScopeChosen)
                {
                    current.Scope = entry.Scope;
                    current.ScopeChosen = entry.ScopeChosen;
                }
            }
            StoreRecentRepeat(current, now);
            return current;
        }

        private void ForgetRecentRepeatApplication(string image)
        {
            recentRepeats.RemoveAll(entry =>
            {
                var target = entry.Offer.Handle;
                if (!String.Equals(image, target.Image, StringComparison.OrdinalIgnoreCase)) return false;
                repeatCooldowns.Forget(target.Window, target.Life);
                return true;
            });
            RefreshRepeatHistory();
            UpdateRepeatNotice();
        }

        private void UpdateRepeatNotice()
        {
            if (disposed || exiting) return;
            var historyVisible = repeatHistory != null && repeatHistory.IsVisible;
            var now = clock.ElapsedMilliseconds;
            var reviewing = ActivelyReviewedRepeat();
            var first = Int64.MaxValue;
            var lastNotice = 0L;
            foreach (var entry in recentRepeats)
            {
                if (entry != reviewing) first = Math.Min(first, entry.Expires);
                if (TrayOnlyRepeatSuggestions || entry.TrayNotice) lastNotice = Math.Max(lastNotice, entry.Expires);
            }
            var visible = lastNotice > now;
            if (repeatNoticeVisible != visible)
            {
                if (visible && repeatNoticeIcon == null) repeatNoticeIcon = CreateRepeatNoticeIcon(icon);
                tray.Icon = visible ? repeatNoticeIcon : icon;
                repeatNoticeVisible = visible;
            }
            var deadline = historyVisible && first != Int64.MaxValue ? first : (visible ? lastNotice : 0);
            if (repeatNoticeTimer != null && repeatNoticeTimer.IsEnabled && repeatNoticeDeadline == deadline) return;
            if (repeatNoticeTimer != null) repeatNoticeTimer.Stop();
            repeatNoticeDeadline = deadline;
            if (deadline == 0) return;
            if (repeatNoticeTimer == null)
            {
                repeatNoticeTimer = new DispatcherTimer(DispatcherPriority.Background);
                repeatNoticeTimer.Tick += RecentRepeatDeadline;
            }
            repeatNoticeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, deadline - now));
            repeatNoticeTimer.Start();
        }

        private void RecentRepeatDeadline(object sender, EventArgs args)
        {
            repeatNoticeTimer.Stop();
            if (disposed || exiting) return;
            if (TrimRecentRepeats(clock.ElapsedMilliseconds)) RefreshRepeatHistory();
            UpdateRepeatNotice();
        }

        private static Drawing.Icon CreateRepeatNoticeIcon(Drawing.Icon original)
        {
            using (var pixels = original.ToBitmap())
            using (var marked = new Drawing.Bitmap(pixels.Width, pixels.Height))
            {
                using (var graphics = Drawing.Graphics.FromImage(marked))
                using (var accent = new Drawing.SolidBrush(Drawing.Color.FromArgb(53, 116, 192)))
                {
                    graphics.DrawImageUnscaled(pixels, 0, 0);
                    graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    var size = Math.Max(6f, pixels.Width * .34f);
                    var stroke = Math.Max(1f, size * .14f);
                    var left = pixels.Width - size - 1;
                    graphics.FillEllipse(Drawing.Brushes.White, left, 1, size, size);
                    graphics.FillEllipse(accent, left + stroke, 1 + stroke, size - 2 * stroke, size - 2 * stroke);
                }
                var handle = marked.GetHicon();
                try
                {
                    using (var icon = Drawing.Icon.FromHandle(handle)) return (Drawing.Icon)icon.Clone();
                }
                finally { DestroyIcon(handle); }
            }
        }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

        private bool ShowRepeatOffer(RecentRepeat entry, RepeatHistoryWindow parent = null)
        {
            if (repeatSuggestion != null) repeatSuggestion.Close();
            var prompt = NewRepeatPrompt(entry.Offer, entry);
            if (parent != null) historyReview = prompt;
            prompt.Closed += (sender, args) =>
            {
                if (recentRepeats.Contains(entry))
                {
                    if (prompt.AwaitingChoice)
                    {
                        entry.Speed = prompt.PlaybackSpeed;
                        entry.Scope = prompt.SelectedScope;
                        entry.SpeedChosen |= prompt.SpeedChosen;
                        entry.ScopeChosen |= prompt.ScopeChosen;
                    }
                    if (historyReview == prompt || prompt.AwaitingChoice && !prompt.Replaceable)
                    {
                        var now = clock.ElapsedMilliseconds;
                        if (entry.Expires <= now)
                        {
                            entry.Expires = now + RecentRepeatLifetime;
                            UpdateRepeatNotice();
                        }
                    }
                }
                if (historyReview != prompt) return;
                historyReview = null;
                if (repeatHistory != parent || parent == null || exiting || disposed) return;
                TrimRecentRepeats(clock.ElapsedMilliseconds);
                parent.RefreshRows(recentRepeats, refreshTargets: true);
                parent.RememberForeground();
                ShowWindow(parent, parent.Position);
                parent.ReturnToViewport();
            };
            prompt.RestoreChoices(Math.Max(entry.Speed, entry.Offer.MinimumPlaybackSpeed), entry.Scope);
            if (parent == null) prompt.ShowAt();
            else prompt.ShowHistoryReview(parent.Position);
            return prompt.IsVisible;
        }

        private RepeatSuggestionWindow NewRepeatPrompt(RepeatClickOffer offer, RecentRepeat entry = null)
        {
            RepeatSuggestionWindow prompt = null;
            prompt = new RepeatSuggestionWindow(offer, choice => AcceptRepeatOffer(prompt, choice), AlwaysOnTop,
                watchKeyboardForeground: foregroundHook == IntPtr.Zero,
                watchPointGeometry: foregroundHook == IntPtr.Zero || surfaceHook == IntPtr.Zero || lifecycleHook == IntPtr.Zero);
            repeatSuggestion = prompt;
            repeatSuggestionEntry = entry;
            prompt.Closed += (sender, args) =>
            {
                if (repeatSuggestion == prompt)
                {
                    repeatSuggestion = null;
                    repeatSuggestionEntry = null;
                }
                if (prompt.IsTrial) StopRepeatTrial(RunEnd.Hidden);
            };
            prompt.SetShowClickCounts(ShowClickCounts);
            prompt.SetWorkspaceFull(tasks.Count >= LayoutFile.MaxJobs);
            return prompt;
        }
    }
}
