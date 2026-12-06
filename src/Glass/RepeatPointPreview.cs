using System;
using System.Windows;
using System.Windows.Media;

namespace GlassClicker
{
    internal sealed class RepeatPointPreview : IDisposable
    {
        private readonly RepeatClickOffer offer;
        private readonly ScreenPoint[] points;
        private readonly IntPtr[] receivers;
        private readonly PointMarker[] markers;
        private readonly ScreenPoint[] distinct;
        private readonly IntPtr[] distinctReceivers;
        private int receiverCount;
        internal int SelectedStep { get; private set; }

        internal RepeatPointPreview(RepeatClickOffer offer)
        {
            this.offer = offer;
            var count = offer.Pattern.Count;
            points = new ScreenPoint[count];
            receivers = new IntPtr[count];
            markers = new PointMarker[count];
            distinct = new ScreenPoint[count];
            distinctReceivers = new IntPtr[count];
            SelectedStep = -1;
        }

        internal bool Tracks(IntPtr window)
        {
            return window != IntPtr.Zero && (window == offer.Handle.Window || Array.IndexOf(distinctReceivers, window, 0, receiverCount) >= 0);
        }

        internal bool HasChildReceivers
        {
            get
            {
                for (var index = 0; index < receiverCount; index++)
                    if (distinctReceivers[index] != offer.Handle.Window) return true;
                return false;
            }
        }

        internal bool ReceiversVisible()
        {
            for (var index = 0; index < receiverCount; index++)
                if (!Windows.IsWindowVisible(distinctReceivers[index])) return false;
            return true;
        }

        internal bool Refresh(bool topmost)
        {
            if (!offer.TryReadScreenPoints(points, receivers)) return false;

            receiverCount = 0;
            foreach (var receiver in receivers)
                if (Array.IndexOf(distinctReceivers, receiver, 0, receiverCount) < 0) distinctReceivers[receiverCount++] = receiver;

            var count = 0;
            foreach (var point in points)
            {
                var index = 0;
                while (index < count && (distinct[index].X != point.X || distinct[index].Y != point.Y)) index++;
                if (index != count) continue;
                distinct[count] = point;
                var marker = markers[count] ?? (markers[count] = new PointMarker(topmost));
                marker.Place(point);
                count++;
            }
            for (var index = count; index < markers.Length && markers[index] != null; index++)
            {
                markers[index].Close();
                markers[index] = null;
            }
            RefreshEmphasis();
            return true;
        }

        internal void SelectStep(int index)
        {
            if (index >= points.Length) index = -1;
            if (SelectedStep == index) return;
            SelectedStep = index;
            RefreshEmphasis();
        }

        private void RefreshEmphasis()
        {
            var selected = SelectedStep >= 0;
            var point = selected ? points[SelectedStep] : default(ScreenPoint);
            for (var index = 0; index < markers.Length && markers[index] != null; index++)
                markers[index].Emphasize(selected && distinct[index].X == point.X && distinct[index].Y == point.Y);
        }

        public void Dispose()
        {
            for (var index = 0; index < markers.Length; index++)
            {
                if (markers[index] == null) continue;
                markers[index].Close();
                markers[index] = null;
            }
        }

        internal sealed class PointMarker : GlassWindow
        {
            private const double Diameter = 36;
            private ScreenPoint center;
            private double scale;
            private readonly PointRing ring;

            public PointMarker(bool topmost)
                : base("点击点位", Diameter, Diameter, false, topmost, clickThrough: true)
            {
                ring = new PointRing { IsHitTestVisible = false, Focusable = false };
                Content = ring;
            }

            internal void Emphasize(bool value)
            {
                ring.Emphasize(value);
            }

            public void Place(ScreenPoint point)
            {
                var dpiScale = Scale;
                if (IsVisible && point.X == center.X && point.Y == center.Y && dpiScale == scale) return;
                center = point;
                Move(Origin(dpiScale), false);
                scale = Scale;
                if (scale != dpiScale) Move(Origin(scale), false);
                if (IsVisible) return;
                Show();
                RaiseWithoutFocus();
            }

            private ScreenPoint Origin(double dpiScale)
            {
                var radius = (int)Math.Round(Diameter * dpiScale) / 2;
                return new ScreenPoint(center.X - radius, center.Y - radius);
            }
        }

        private sealed class PointRing : FrameworkElement
        {
            private static readonly Pen Halo = Line(Brushes.White, 4.5);
            private static readonly Pen Rim = Line(Glass.Blue, 2);
            private static readonly Pen DotEdge = Line(Brushes.White, 1);
            private static readonly Pen EmphasizedHalo = Line(Brushes.White, 6);
            private static readonly Pen EmphasizedRim = Line(Glass.Blue, 3.5);
            private bool emphasized;

            internal void Emphasize(bool value)
            {
                if (emphasized == value) return;
                emphasized = value;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawing)
            {
                var center = new Point(ActualWidth / 2, ActualHeight / 2);
                drawing.DrawEllipse(null, emphasized ? EmphasizedHalo : Halo, center, 12, 12);
                drawing.DrawEllipse(null, emphasized ? EmphasizedRim : Rim, center, 12, 12);
                var radius = emphasized ? 3.5 : 2.5;
                drawing.DrawEllipse(Glass.Blue, DotEdge, center, radius, radius);
            }

            private static Pen Line(Brush color, double width)
            {
                var pen = new Pen(color, width);
                pen.Freeze();
                return pen;
            }
        }
    }
}
