using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GlassClicker
{
    internal sealed class RepeatClickOffer
    {
        internal const decimal MinimumSpeed = .25m, MaximumSpeed = 3m;
        private static readonly ScreenPoint CoordinateProbe = new ScreenPoint(64, 64);
        private static readonly ScreenPoint[] CardPositions =
        {
            new ScreenPoint(2, 2), new ScreenPoint(0, 2), new ScreenPoint(2, 0), new ScreenPoint(0, 0),
            new ScreenPoint(2, 1), new ScreenPoint(0, 1), new ScreenPoint(1, 2), new ScreenPoint(1, 0)
        };
        public readonly RepeatClickPattern Pattern;
        public readonly TargetBinding Binding;
        public readonly TargetBinding.Handle Handle;
        public readonly ActionSequence Sequence;
        private readonly StepAnchor[] anchors;
        private readonly Windows.WindowLife[] receivers;
        private readonly int[] firstPoints;

        internal sealed class CapturedPattern
        {
            public readonly RepeatClickPattern Pattern;
            public readonly TargetBinding.Handle Observed;
            public readonly string Title, WindowClass;
            public readonly double X, Y;
            public readonly CapturedStep[] Steps;

            public CapturedPattern(RepeatClickPattern pattern, TargetBinding.Handle observed, string title, string windowClass,
                double x, double y, CapturedStep[] steps)
            {
                Pattern = pattern;
                Observed = observed;
                Title = title;
                WindowClass = windowClass;
                X = x;
                Y = y;
                Steps = steps;
            }
        }

        internal struct CapturedStep
        {
            public readonly StepAnchor Anchor;
            public readonly TargetBinding.LearnedMouseLocation Receiver;
            public readonly int FirstPoint;

            public CapturedStep(StepAnchor anchor, TargetBinding.LearnedMouseLocation receiver, int firstPoint)
            {
                Anchor = anchor;
                Receiver = receiver;
                FirstPoint = firstPoint;
            }
        }
        internal decimal MinimumPlaybackSpeed
        {
            get { return Math.Max(MinimumSpeed, Decimal.Ceiling(Pattern.Interval * 100m / RepeatTiming.MaximumInterval) / 100m); }
        }

        private RepeatClickOffer(RepeatClickPattern pattern, TargetBinding binding, TargetBinding.Handle handle,
            ActionSequence sequence, StepAnchor[] anchors, Windows.WindowLife[] receivers, int[] firstPoints)
        {
            Pattern = pattern; Binding = binding; Handle = handle; Sequence = sequence;
            this.anchors = anchors;
            this.receivers = receivers;
            this.firstPoints = firstPoints;
        }

        internal static CapturedPattern CapturePattern(RepeatClickPattern pattern, IntPtr window)
        {
            if (pattern.Count == 0 || !Windows.IsForeground(window) || Windows.RootAt(pattern.Point) != window) return null;
            uint process;
            var thread = Windows.Thread(window, out process);
            if (thread == 0) return null;
            var observed = new TargetBinding.Handle(window, Windows.ObserveWindow(window, process, thread), identifyProcess: false);
            Windows.Rectangle client;
            if (!Windows.GetClientRect(window, out client) || client.Width <= 0 || client.Height <= 0) return null;
            var mapped = new ScreenPoint[pattern.Count + 2];
            for (var index = 0; index < pattern.Count; index++) mapped[index] = pattern[index].Point;
            mapped[pattern.Count + 1] = CoordinateProbe;
            if (!Windows.TryMapPoints(IntPtr.Zero, window, mapped, mapped.Length)) return null;
            var origin = mapped[pattern.Count];
            var probe = mapped[pattern.Count + 1];

            Windows.ClickSurface surface;
            if (!Windows.TryCaptureClickSurface(window, pattern.Point, out surface)) return null;
            using (surface)
            {
                var steps = new CapturedStep[pattern.Count];
                for (var index = 0; index < pattern.Count; index++)
                {
                    var known = FirstOccurrence(pattern, index);
                    if (known != index)
                    {
                        steps[index] = steps[known];
                        continue;
                    }
                    var screen = pattern[index].Point;
                    var point = mapped[index];
                    TargetBinding.MouseLocation location;
                    if ((uint)point.X > Int16.MaxValue || (uint)point.Y > Int16.MaxValue || !Windows.Contains(client, point) ||
                        index != 0 && (!surface.Contains(screen) || Windows.RootAt(screen) != window) ||
                        !TargetBinding.CaptureMouseLocation(observed, point, out location)) return null;
                    var life = ReceiverLife(observed, steps, index, location);
                    if (life == null || life.Destroyed) return null;
                    steps[index] = new CapturedStep(new StepAnchor(point.X, point.Y, false, false),
                        new TargetBinding.LearnedMouseLocation { Destination = location, Life = life }, index);
                }
                var title = Windows.Title(window);
                var windowClass = Windows.StableClass(window);
                if (!UnchangedClient(observed, client, origin, probe, mapped)) return null;
                return new CapturedPattern(pattern, observed, title, windowClass,
                    ((double)steps[0].Anchor.X + .5) / client.Width, ((double)steps[0].Anchor.Y + .5) / client.Height, steps);
            }
        }

        private static Windows.WindowLife ReceiverLife(TargetBinding.Handle observed, CapturedStep[] steps, int count,
            TargetBinding.MouseLocation location)
        {
            if (location.Child == observed.Window) return observed.Life;
            for (var prior = 0; prior < count; prior++)
                if (steps[prior].Receiver.Destination.Child == location.Child) return steps[prior].Receiver.Life;
            return TargetBinding.ObserveCapturedReceiver(observed, location);
        }

        private static bool UnchangedClient(TargetBinding.Handle observed, Windows.Rectangle original,
            ScreenPoint origin, ScreenPoint probe, ScreenPoint[] work)
        {
            Windows.Rectangle current;
            if (!observed.IsCurrent || !Windows.GetClientRect(observed.Window, out current) || !original.SameBounds(current))
                return false;
            work[0] = work[2] = default(ScreenPoint);
            work[1] = CoordinateProbe;
            return Windows.TryMapPoints(IntPtr.Zero, observed.Window, work, 3) && SamePoint(work[0], origin) && SamePoint(work[1], probe);
        }

        internal static RepeatClickOffer Build(CapturedPattern captured)
        {
            var handle = new TargetBinding.Handle(captured.Observed.Window, captured.Observed.Life, identifyProcess: true);
            var binding = new TargetBinding(handle, captured.X, captured.Y, captured.Title, captured.WindowClass);
            var anchors = new StepAnchor[captured.Steps.Length];
            var receivers = new Windows.WindowLife[anchors.Length];
            var firstPoints = new int[anchors.Length];
            for (var index = 0; index < anchors.Length; index++)
            {
                var capturedStep = captured.Steps[index];
                anchors[index] = capturedStep.Anchor;
                receivers[index] = capturedStep.Receiver.Life;
                firstPoints[index] = capturedStep.FirstPoint;
                if (capturedStep.FirstPoint == index) binding.RememberReceiver(capturedStep.Anchor, capturedStep.Receiver);
            }
            return new RepeatClickOffer(captured.Pattern, binding, handle, Compile(captured.Pattern, anchors), anchors, receivers, firstPoints);
        }

        private static int FirstOccurrence(RepeatClickPattern pattern, int index)
        {
            var point = pattern[index].Point;
            for (var prior = 0; prior < index; prior++)
            {
                var earlier = pattern[prior].Point;
                if (SamePoint(point, earlier)) return prior;
            }
            return index;
        }

        private static bool SamePoint(ScreenPoint first, ScreenPoint second)
        {
            return first.X == second.X && first.Y == second.Y;
        }

        internal RepeatClickOffer AtSpeed(decimal speed)
        {
            if (speed == 1) return this;
            if (speed < MinimumPlaybackSpeed || speed > MaximumSpeed) throw new ArgumentOutOfRangeException("speed");

            var scaled = new RepeatClickStep[Pattern.Count];
            var originalEnd = 0;
            var scaledStart = 0;
            for (var index = 0; index < Pattern.Count; index++)
            {
                var step = Pattern[index];
                originalEnd += step.Gap;
                var scaledEnd = (int)Decimal.Round(originalEnd / speed, 0, MidpointRounding.AwayFromZero);
                var gap = scaledEnd - scaledStart;
                var hold = step.Hold == 0 ? 0 :
                    Math.Max(1, (int)Decimal.Round(step.Hold / speed, 0, MidpointRounding.AwayFromZero));
                scaled[index] = new RepeatClickStep(step.Point, step.Button, gap, Math.Min(hold, gap - 1));
                scaledStart = scaledEnd;
            }
            var pattern = new RepeatClickPattern(Pattern.Foreground, scaled);
            return new RepeatClickOffer(pattern, Binding, Handle, Compile(pattern, anchors), anchors, receivers, firstPoints);
        }

        internal RepeatClickOffer ForScriptStep(int index)
        {
            if ((uint)index >= (uint)Pattern.Count) return null;
            var step = Pattern[index];
            var pattern = new RepeatClickPattern(Pattern.Foreground, step.Point, step.Button, step.Gap, step.Hold);
            var point = new[] { anchors[index] };
            return new RepeatClickOffer(pattern, Binding, Handle, Compile(pattern, point), point,
                new[] { receivers[index] }, new[] { 0 });
        }

        internal int MatchRecentPhase(RepeatClickOffer other, RepeatClickOffer initial, int currentPhase)
        {
            var count = Pattern.Count;
            if (count != other.Pattern.Count) return -1;
            for (var offset = 0; offset < count; offset++)
            {
                var phase = (currentPhase + offset) % count;
                var index = 0;
                for (; index < count; index++)
                    if (!MatchesRecentStep(other, initial, index, (phase + index) % count, (offset + index) % count)) break;
                if (index == count) return phase;
            }
            return -1;
        }

        private bool MatchesRecentStep(RepeatClickOffer other, RepeatClickOffer initial, int candidate, int original, int current)
        {
            const int positionTolerance = 3;
            var left = Pattern[current];
            var right = other.Pattern[candidate];
            var destination = initial.receivers[original];
            var point = initial.anchors[original];
            var compared = other.anchors[candidate];
            return left.Button == right.Button && destination != null && !destination.Destroyed && destination == other.receivers[candidate] &&
                Math.Abs(point.X - compared.X) <= positionTolerance && Math.Abs(point.Y - compared.Y) <= positionTolerance &&
                Math.Abs(left.Gap - right.Gap) <= Math.Max(8, Math.Min(left.Gap, right.Gap) / 20) &&
                Math.Abs(left.Hold - right.Hold) <= Math.Max(4, Math.Min(left.Hold, right.Hold) / 10);
        }

        private static ActionSequence Compile(RepeatClickPattern pattern, StepAnchor[] anchors)
        {
            var source = new StringBuilder();
            for (var index = 0; index < pattern.Count; index++)
            {
                var click = pattern[index];
                if (index != 0)
                {
                    source.AppendLine();
                    var previous = pattern[index - 1];
                    source.Append((previous.Gap - previous.Hold).ToString(CultureInfo.InvariantCulture)).Append("ms ");
                }
                source.Append(ActionSequence.Name(click.Button)).Append(' ').Append(anchors[index].Text);
                if (click.Hold > 0)
                    source.Append(" [按住 ").Append(click.Hold.ToString(CultureInfo.InvariantCulture)).Append("ms]");
            }

            return ActionSequence.Parse(source.ToString());
        }

        public bool CanRun
        {
            get
            {
                if (!VisibleTarget()) return false;
                for (var index = 0; index < Sequence.Steps.Length; index++)
                {
                    if (firstPoints[index] != index) continue;
                    IntPtr mouse;
                    ScreenPoint point;
                    if (!VisibleDestination(Binding, Handle, Sequence.Steps[index], out mouse, out point)) return false;
                }
                return true;
            }
        }

        internal bool TryReadScreenPoints(ScreenPoint[] points, IntPtr[] receivers, bool requireForeground = true)
        {
            if (!Handle.IsCurrent || !Windows.VisibleSurface(Handle.Window) ||
                requireForeground && !Windows.IsForeground(Handle.Window)) return false;
            for (var index = 0; index < Sequence.Steps.Length; index++)
            {
                var first = firstPoints[index];
                if (first != index)
                {
                    points[index] = points[first];
                    receivers[index] = receivers[first];
                    continue;
                }
                if (!VisibleDestination(Binding, Handle, Sequence.Steps[index], out receivers[index], out points[index]) ||
                    !Windows.TryMapPoint(receivers[index], IntPtr.Zero, ref points[index]))
                    return false;
            }
            return true;
        }

        internal RepeatClickPattern CurrentPlacement()
        {
            var points = new ScreenPoint[Pattern.Count];
            if (!TryReadScreenPoints(points, new IntPtr[points.Length], requireForeground: false)) return Pattern;

            var moved = new RepeatClickStep[points.Length];
            for (var index = 0; index < moved.Length; index++)
            {
                var step = Pattern[index];
                moved[index] = new RepeatClickStep(points[index], step.Button, step.Gap, step.Hold);
            }
            return new RepeatClickPattern(Pattern.Foreground, moved);
        }

        private bool VisibleTarget()
        {
            return Handle.IsCurrent && Windows.IsForeground(Handle.Window) && Windows.VisibleSurface(Handle.Window);
        }

        private static bool VisibleDestination(TargetBinding binding, TargetBinding.Handle handle, ActionSequence.Step step,
            out IntPtr mouse, out ScreenPoint point)
        {
            IntPtr keyboard;
            return binding.Destinations(handle, step, out keyboard, out mouse, out point) && mouse != IntPtr.Zero &&
                (mouse == handle.Window || Windows.IsWindowVisible(mouse));
        }

        internal static bool TryFindPlacement(RepeatClickPattern pattern, Windows.Rectangle area, int width, int height,
            int padding, out ScreenPoint origin)
        {
            origin = default(ScreenPoint);
            if (width + 2 * padding > area.Width || height + 2 * padding > area.Height) return false;
            var travelX = area.Width - width - 2 * padding;
            var travelY = area.Height - height - 2 * padding;
            long best = -1;
            for (var index = 0; index < CardPositions.Length; index++)
            {
                if (index == 4 && best >= 0) break;
                var position = CardPositions[index];
                var x = area.Left + padding + travelX * position.X / 2;
                var y = area.Top + padding + travelY * position.Y / 2;
                var box = new Windows.Rectangle { Left = x, Top = y, Right = x + width, Bottom = y + height };
                var distance = NearestPointDistance(pattern, box);
                if (distance < (long)padding * padding || distance <= best) continue;
                best = distance;
                origin = new ScreenPoint(x, y);
            }
            return best >= 0;
        }

        internal static long NearestPointDistance(RepeatClickPattern pattern, Windows.Rectangle box)
        {
            var nearest = Int64.MaxValue;
            for (var index = 0; index < pattern.Count; index++)
            {
                var point = pattern[index].Point;
                var dx = Math.Max(0L, Math.Max((long)box.Left - point.X, (long)point.X - box.Right));
                var dy = Math.Max(0L, Math.Max((long)box.Top - point.Y, (long)point.Y - box.Bottom));
                nearest = Math.Min(nearest, dx * dx + dy * dy);
            }
            return nearest;
        }
    }

    internal sealed class RepeatSuggestionCooldowns
    {
        private const int MaxTargets = 32;
        private readonly Dictionary<long, Entry> targets = new Dictionary<long, Entry>();
        private readonly Func<long> readTime;

        private struct Entry
        {
            public Windows.WindowLife Life;
            public long Until;
        }

        public RepeatSuggestionCooldowns(Func<long> readTime)
        {
            this.readTime = readTime;
        }

        public bool Blocks(IntPtr window, long? now = null)
        {
            var key = window.ToInt64();
            Entry entry;
            if (!targets.TryGetValue(key, out entry)) return false;
            if (!entry.Life.Destroyed && (now ?? readTime()) < entry.Until) return true;
            targets.Remove(key);
            return false;
        }

        public void Delay(IntPtr window, Windows.WindowLife life, long until)
        {
            if (window == IntPtr.Zero || life == null || life.Destroyed) return;
            var key = window.ToInt64();
            Entry current;
            if (targets.TryGetValue(key, out current))
            {
                if (current.Life == life && current.Until >= until) return;
            }
            else if (targets.Count >= MaxTargets)
            {
                var victim = 0L;
                var earliest = Int64.MaxValue;
                foreach (var item in targets)
                {
                    if (item.Value.Life.Destroyed)
                    {
                        victim = item.Key;
                        break;
                    }
                    if (victim != 0 && item.Value.Until >= earliest) continue;
                    victim = item.Key;
                    earliest = item.Value.Until;
                }
                targets.Remove(victim);
            }
            targets[key] = new Entry { Life = life, Until = until };
        }

        public void Forget(IntPtr window, Windows.WindowLife life)
        {
            var key = window.ToInt64();
            Entry entry;
            if (targets.TryGetValue(key, out entry) && entry.Life == life) targets.Remove(key);
        }

        public void Clear() { targets.Clear(); }
    }
}
