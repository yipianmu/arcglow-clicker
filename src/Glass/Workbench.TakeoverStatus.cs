using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace GlassClicker
{
    internal sealed partial class Workbench
    {
        private const string TakeoverGlyph = "M5 3 H12 V11 H5 M2 7 H9 M5 4 L2 7 L5 10";
        private readonly List<RepeatTakeover> takeovers = new List<RepeatTakeover>();

        private sealed class RepeatTakeover
        {
            public readonly ClickTask Task;
            public readonly RepeatClickOffer Offer;
            public RepeatSuggestionWindow Card;
            public ScreenPoint Position;
            public volatile bool Ended;

            public RepeatTakeover(ClickTask task, RepeatClickOffer offer)
            {
                Task = task;
                Offer = offer;
            }
        }

        private void StartTakeover(ClickTask task, RepeatClickOffer offer, RepeatSuggestionWindow prompt)
        {
            var entry = new RepeatTakeover(task, offer);
            repeatHandbacks.Add(task.Worker);
            var started = StartJobs(new[] { task }, false, source: RunSource.Suggestion, onEnd: end =>
            {
                entry.Ended = true;
                if (app.Dispatcher.HasShutdownStarted) return;
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    takeovers.Remove(entry);
                    ReleaseRepeatHandback(task.Worker);
                    if (entry.Card != null && entry.Card.IsVisible) entry.Card.ShowFinished(end);
                    if (!disposed && !exiting) RefreshLabels();
                }));
            });
            if (started != 0)
            {
                takeovers.Add(entry);
                AttachTakeoverCard(entry, prompt);
                return;
            }
            ReleaseRepeatHandback(task.Worker);
            prompt.Close();
            if (hidden) ShowOrbs();
            ShowEditor(task);
            Report("脚本已添加，未开始输出。", true);
        }

        private void AttachTakeoverCard(RepeatTakeover entry, RepeatSuggestionWindow card)
        {
            entry.Card = card;
            card.Closing += (sender, args) => { entry.Position = card.Position; };
            card.Closed += (sender, args) => { entry.Card = null; };
            card.ShowRunning(entry.Task.Worker);
            var target = entry.Task.RunningTarget;
            if (target != null)
            {
                target.InvalidateName();
                card.SetTakeoverTarget(target);
            }
        }

        private void UpdateTakeoverTarget(ClickTask task = null, IntPtr renamedWindow = default(IntPtr))
        {
            var card = repeatSuggestion;
            if (card == null || !card.IsTakeover) return;
            foreach (var entry in takeovers)
            {
                if (entry.Card != card || (task != null && entry.Task != task)) continue;
                var target = entry.Task.RunningTarget;
                if (target != null && (renamedWindow == IntPtr.Zero || target.ObservesWindow(renamedWindow)))
                    card.SetTakeoverTarget(target);
                return;
            }
        }

        private RepeatTakeover HiddenTakeover(ClickTask task)
        {
            if (repeatSuggestion != null && !repeatSuggestion.Replaceable && !repeatSuggestion.IsTakeover) return null;
            for (var index = takeovers.Count - 1; index >= 0; index--)
            {
                var entry = takeovers[index];
                if (!entry.Ended && entry.Card == null && (task == null || entry.Task == task) &&
                    entry.Task.Worker.State.HasSession && !entry.Task.Worker.Stopping)
                    return entry;
            }
            return null;
        }

        private void ShowTakeoverStatus(ClickTask task)
        {
            if (disposed || exiting) return;
            var entry = HiddenTakeover(task);
            if (entry == null) return;
            CloseRepeatHistory();
            if (repeatSuggestion != null) repeatSuggestion.Close();
            var card = NewRepeatPrompt(entry.Offer);
            AttachTakeoverCard(entry, card);
            card.Move(entry.Position);
            card.Show();
            card.KeepOnScreen();
            card.RaiseWithoutFocus();
        }
    }
}
