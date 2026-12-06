using System;

namespace GlassClicker
{
    internal struct RepeatClickStep
    {
        public readonly ScreenPoint Point;
        public readonly int Button, Gap, Hold;

        public RepeatClickStep(ScreenPoint point, int button, int gap, int hold)
        {
            Point = point; Button = button; Gap = gap; Hold = hold;
        }
    }

    internal struct RepeatClickPattern
    {
        private readonly RepeatClickStep[] steps;
        public readonly IntPtr Foreground;
        public readonly int Interval;
        public int Count { get { return steps == null ? 0 : steps.Length; } }
        public ScreenPoint Point { get { return steps[0].Point; } }
        public RepeatClickStep this[int index] { get { return steps[index]; } }

        public RepeatClickPattern(IntPtr foreground, RepeatClickStep[] steps)
        {
            Foreground = foreground;
            this.steps = steps;
            Interval = 0;
            foreach (var step in steps) Interval += step.Gap;
        }

        public RepeatClickPattern(IntPtr foreground, ScreenPoint point, int button, int interval, int hold)
            : this(foreground, new[] { new RepeatClickStep(point, button, interval, hold) }) { }
    }

    internal sealed class RepeatClickDetector
    {
        internal const int RequiredClicks = 6, MaximumSteps = 10;
        internal const int StandardGap = 2400, SlowGap = 6000;
        private const int CyclesToConfirm = 3, Capacity = MaximumSteps * CyclesToConfirm;
        private const int MaxDrift = 8, MinInterval = 45, MaxPress = 2000;
        private const int FirstCaptureRetry = 600, LastCaptureRetry = 4800;
        private readonly RepeatClickStep[] recent = new RepeatClickStep[Capacity];
        private readonly int[] measures = new int[RequiredClicks];
        private readonly long[] pointDistances = new long[RequiredClicks];
        private ScreenPoint pressedAt;
        private IntPtr foreground;
        private int pressed, count, next, phase, emittedFirst;
        private uint lastDown, startedAt, rejectedAt;
        private int retryDelay;
        private bool dragged;
        private RepeatClickPattern emitted;

        public bool TracingPress { get { return pressed != 0 && !dragged; } }
        public int Revision { get; private set; }
        internal int MaximumGap { get; private set; }

        public RepeatClickDetector()
        {
            MaximumGap = StandardGap;
        }

        internal bool SetSlowCadence(bool slow)
        {
            var gap = slow ? SlowGap : StandardGap;
            if (MaximumGap == gap) return false;
            MaximumGap = gap;
            Reset();
            return true;
        }

        public void Down(int key, ScreenPoint point, uint time)
        {
            var overlap = pressed != 0;
            if (overlap || emitted.Count != 0 && !FollowsPattern(key, point, unchecked(time - lastDown))) ClearSeries();
            pressed = key;
            pressedAt = point;
            startedAt = time;
            dragged = overlap;
        }

        public void Move(ScreenPoint point)
        {
            if (!TracingPress || Close(pressedAt, point, MaxDrift)) return;
            RejectPress();
        }

        internal bool ExpirePress(uint time)
        {
            if (!TracingPress || unchecked(time - startedAt) <= MaxPress) return false;
            RejectPress();
            return true;
        }

        private void RejectPress()
        {
            dragged = true;
            ClearSeries();
        }

        public bool Up(int key, ScreenPoint point, uint time, IntPtr owner, out RepeatClickPattern pattern)
        {
            pattern = default(RepeatClickPattern);
            if (owner == IntPtr.Zero || !CanCompletePress(key, point, time))
            {
                Reset();
                return false;
            }
            return CompletePress(time, owner, out pattern);
        }

        internal bool CanCompletePress(int key, ScreenPoint point, uint time)
        {
            return TracingPress && pressed == key && unchecked(time - startedAt) <= MaxPress && Close(pressedAt, point, MaxDrift);
        }

        internal bool CompletePress(uint time, IntPtr owner, out RepeatClickPattern pattern)
        {
            pattern = default(RepeatClickPattern);
            var held = unchecked(time - startedAt);
            var key = pressed;
            pressed = 0;
            var gap = unchecked(startedAt - lastDown);
            lastDown = startedAt;
            if (foreground != owner || gap < MinInterval || gap > MaximumGap)
            {
                ClearSeries();
                foreground = owner;
                gap = 0;
            }

            if (emitted.Count != 0)
            {
                if (SimilarHold((int)held, emitted[phase].Hold) || SimilarHold((int)held, At(emittedFirst + phase).Hold))
                {
                    if (++phase == emitted.Count) phase = 0;
                    return false;
                }
                ClearSeries();
            }

            var latest = new RepeatClickStep(pressedAt, key, (int)gap, (int)held);
            recent[next] = latest;
            if (++next == Capacity) next = 0;
            if (count < Capacity) count++;
            if (retryDelay != 0 && unchecked(time - rejectedAt) < (uint)retryDelay) return false;
            for (var steps = 1; steps <= MaximumSteps; steps++)
            {
                var window = steps == 1 ? RequiredClicks : steps * CyclesToConfirm;
                if (count < window) break;
                var first = count - window;
                var reference = At(first + steps - 1);
                if (latest.Button != reference.Button || !Close(latest.Point, reference.Point, MaxDrift)) continue;
                var gapReference = steps == 1 ? At(first + 1).Gap : reference.Gap;
                if (!Similar(latest.Gap, gapReference) || !SimilarHold(latest.Hold, reference.Hold) ||
                    !Matches(first, steps, window))
                    continue;
                pattern = emitted = BuildPattern(first, steps, window);
                emittedFirst = first;
                phase = 0;
                return true;
            }
            return false;
        }

        private bool FollowsPattern(int key, ScreenPoint point, uint gap)
        {
            var expected = emitted[phase];
            if (gap > MaximumGap || expected.Button != key) return false;
            var previous = emitted[phase == 0 ? emitted.Count - 1 : phase - 1];
            if (Close(expected.Point, point, MaxDrift) && Similar((int)gap, previous.Gap)) return true;

            // The script uses typical values. Keep the original matching range for the same physical burst.
            var recorded = At(emittedFirst + phase);
            var recordedGap = At(emittedFirst + (phase == 0 ? emitted.Count : phase)).Gap;
            return Close(recorded.Point, point, MaxDrift) && Similar((int)gap, recordedGap);
        }

        public void Reset()
        {
            pressed = 0;
            ClearSeries();
        }

        internal void DeferCapture(uint time)
        {
            var delay = retryDelay == 0 ? FirstCaptureRetry : Math.Min(LastCaptureRetry, retryDelay * 2);
            ClearSeries();
            rejectedAt = time;
            retryDelay = delay;
        }

        private void ClearSeries()
        {
            count = next = retryDelay = 0;
            emitted = default(RepeatClickPattern);
            Revision = unchecked(Revision + 1);
        }

        private RepeatClickStep At(int index)
        {
            var slot = next - count + index;
            return recent[slot < 0 ? slot + Capacity : slot];
        }

        private bool Matches(int first, int length, int window)
        {
            var wrapGap = At(first + length).Gap;
            for (var stage = length - 1; stage >= 0; stage--)
            {
                var expected = At(first + stage);
                var expectedGap = stage == 0 ? wrapGap : expected.Gap;
                for (var index = length + stage; index < window - 1; index += length)
                {
                    var observed = At(first + index);
                    if (!SamePress(observed, expected) || index != length && !Similar(observed.Gap, expectedGap))
                        return false;
                }
            }
            return length == 1 || HasDistinctStages(first, length, window);
        }

        private static bool SamePress(RepeatClickStep observed, RepeatClickStep expected)
        {
            return observed.Button == expected.Button && Close(observed.Point, expected.Point, MaxDrift) &&
                SimilarHold(observed.Hold, expected.Hold);
        }

        private bool HasDistinctStages(int first, int length, int window)
        {
            var start = At(first);
            var wrapGap = At(first + length).Gap;
            for (var offset = 1; offset < length; offset++)
            {
                var other = At(first + offset);
                if (start.Button != other.Button || !Close(start.Point, other.Point, MaxDrift * 2) ||
                    !SimilarHold(start.Hold, other.Hold) ||
                    (!Similar(wrapGap, other.Gap) && !Similar(other.Gap, wrapGap))) return true;
                if (Math.Abs((long)start.Point.X - other.Point.X) > MaxDrift &&
                    SeparatedPositions(first, offset, length, window, horizontal: true)) return true;
                if (Math.Abs((long)start.Point.Y - other.Point.Y) > MaxDrift &&
                    SeparatedPositions(first, offset, length, window, horizontal: false)) return true;
            }
            return false;
        }

        private bool SeparatedPositions(int first, int offset, int length, int window, bool horizontal)
        {
            var firstMin = Int32.MaxValue;
            var firstMax = Int32.MinValue;
            var otherMin = Int32.MaxValue;
            var otherMax = Int32.MinValue;
            for (var index = 0; index < window; index += length)
            {
                var a = At(first + index).Point;
                var b = At(first + index + offset).Point;
                var firstAxis = horizontal ? a.X : a.Y;
                var otherAxis = horizontal ? b.X : b.Y;
                firstMin = Math.Min(firstMin, firstAxis);
                firstMax = Math.Max(firstMax, firstAxis);
                otherMin = Math.Min(otherMin, otherAxis);
                otherMax = Math.Max(otherMax, otherAxis);
            }
            return (long)otherMin - firstMax > MaxDrift || (long)firstMin - otherMax > MaxDrift;
        }

        private RepeatClickPattern BuildPattern(int first, int length, int window)
        {
            var result = new RepeatClickStep[length];
            for (var stage = 0; stage < length; stage++)
            {
                var seen = 0;
                for (var index = stage + 1; index < window; index += length)
                    measures[seen++] = At(first + index).Gap;
                var gap = Median(seen);
                seen = 0;
                for (var index = stage; index < window; index += length)
                    measures[seen++] = At(first + index).Hold;
                var latest = At(count - length + stage);
                var hold = Math.Min(Math.Max(1, Median(seen)), gap - 1);
                result[stage] = new RepeatClickStep(RepresentativePoint(first, stage, length, window), latest.Button, gap, hold);
            }
            return new RepeatClickPattern(foreground, result);
        }

        private ScreenPoint RepresentativePoint(int first, int stage, int length, int window)
        {
            var samples = window / length;
            var start = first + stage;
            Array.Clear(pointDistances, 0, samples);
            for (var sample = 0; sample < samples - 1; sample++)
            {
                var point = At(start + sample * length).Point;
                var total = pointDistances[sample];
                for (var other = sample + 1; other < samples; other++)
                {
                    var compared = At(start + other * length).Point;
                    var distance = Math.Abs((long)point.X - compared.X) + Math.Abs((long)point.Y - compared.Y);
                    total += distance;
                    pointDistances[other] += distance;
                }
                pointDistances[sample] = total;
            }
            // Equal candidates prefer the most recent actual point.
            var best = samples - 1;
            for (var sample = best - 1; sample >= 0; sample--)
                if (pointDistances[sample] < pointDistances[best]) best = sample;
            return At(start + best * length).Point;
        }

        private int Median(int length)
        {
            if (length == 2) return (measures[0] + measures[1] + 1) / 2;
            if (length == 3)
            {
                var minimum = Math.Min(measures[0], measures[1]);
                var maximum = Math.Max(measures[0], measures[1]);
                return Math.Max(minimum, Math.Min(maximum, measures[2]));
            }
            Array.Sort(measures, 0, length);
            var middle = length / 2;
            return (length & 1) == 0 ? (measures[middle - 1] + measures[middle] + 1) / 2 : measures[middle];
        }

        private static bool Similar(int value, int expected)
        {
            return Math.Abs(value - expected) <= Math.Max(35, expected / 4);
        }

        private static bool SimilarHold(int value, int expected)
        {
            return Math.Abs(value - expected) <= Math.Max(35, Math.Max(value, expected) / 3);
        }

        private static bool Close(ScreenPoint left, ScreenPoint right, int tolerance)
        {
            var span = (ulong)tolerance * 2;
            return unchecked((ulong)((long)left.X - right.X + tolerance)) <= span &&
                unchecked((ulong)((long)left.Y - right.Y + tolerance)) <= span;
        }
    }
}
