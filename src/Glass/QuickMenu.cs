using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace GlassClicker
{
    internal sealed class QuickMenu : ContextMenu
    {
        private static readonly ControlTemplate MenuTemplate = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate TargetType='ContextMenu' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                <Border Background='White' BorderBrush='#DDE4ED' BorderThickness='1' CornerRadius='14' Padding='5'>
                  <DockPanel>
                    <ContentPresenter DockPanel.Dock='Top' Content='{TemplateBinding Tag}'/>
                    <ItemsPresenter/>
                  </DockPanel>
                </Border>
              </ControlTemplate>");

        private static readonly ControlTemplate MenuItemTemplate = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate TargetType='MenuItem' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                <Border Name='Face' Background='Transparent' CornerRadius='8' Padding='8,0,10,0'>
                  <Grid Height='33'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='22'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
                    <ContentPresenter ContentSource='Icon' HorizontalAlignment='Left' VerticalAlignment='Center'/>
                    <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center'/>
                  </Grid>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Face' Property='Background' Value='#EDF3FA'/></Trigger>
                  <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Face' Property='Opacity' Value='0.43'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        private static readonly ControlTemplate SeparatorTemplate = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='Separator' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Height='1' Background='#E5E9EF'/></ControlTemplate>");

        private MousePressWatch watch;

        public QuickMenu()
        {
            FontFamily = Glass.Font;
            MinWidth = 166;
            Template = MenuTemplate;
            StaysOpen = false;
            Placement = PlacementMode.MousePoint;
            Opened += (sender, args) =>
            {
                var source = PresentationSource.FromVisual(this) as HwndSource;
                if (source != null) Windows.SetNoActivate(source.Handle, true);
                watch = new MousePressWatch(Dispatcher, (point, button) => DismissOutside(point));
            };
            Closed += (sender, args) => ReleaseWatch();
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                IsOpen = false;
                args.Handled = true;
            };
        }

        private void ReleaseWatch()
        {
            if (watch != null) watch.Dispose();
            watch = null;
        }

        internal void DismissOutside(ScreenPoint point)
        {
            var source = PresentationSource.FromVisual(this) as HwndSource;
            Windows.Rectangle bounds;
            if (IsOpen && source != null && Windows.GetWindowRect(source.Handle, out bounds) && !Windows.Contains(bounds, point))
                IsOpen = false;
        }

        public MenuItem Add(string label, string glyph, Action action, bool destructive = false)
        {
            var ink = destructive ? Glass.DeleteInk : Glass.Ink;
            var item = new MenuItem
            {
                Header = label, FontFamily = Glass.Font, FontSize = 12, Foreground = ink,
                Template = MenuItemTemplate, Cursor = Cursors.Hand
            };
            item.Icon = new Path
            {
                Data = Geometry.Parse(glyph), Stroke = destructive ? ink : Glass.Muted, StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 13, Height = 13, Stretch = Stretch.Uniform, IsHitTestVisible = false
            };
            item.Click += (sender, args) => { ReleaseWatch(); IsOpen = false; action(); };
            Items.Add(item);
            return item;
        }

        public void Separate()
        {
            Items.Add(new Separator { Margin = new Thickness(7, 3, 7, 3), Template = SeparatorTemplate });
        }
    }

    internal sealed class MousePressWatch : IDisposable
    {
        private const int PendingWindowLimit = 6;
        private const uint ForegroundCheckLifetime = 4000;
        private static readonly List<MousePressWatch> Attached = new List<MousePressWatch>();
        private static readonly HookProc Callback = HandleMouse;
        private static IntPtr hook;
        private static MousePressWatch repeats, handback;
        private readonly Dispatcher dispatcher;
        private readonly Action<ScreenPoint, int> received;
        private readonly bool watchRelease;
        private readonly RepeatClickDetector detector;
        private readonly Func<RepeatClickPattern, RepeatClickOffer.CapturedPattern> captureRepeat;
        private readonly Action<RepeatClickOffer.CapturedPattern, bool> suggested;
        private readonly Func<bool> canObserveRepeat;
        private readonly Func<bool> modifiersHeld;
        private Func<IntPtr, bool> skipRepeatWindow;
        private readonly Func<ScreenPoint, bool> returnToPointer;
        private IntPtr pressForeground, seriesForeground, seriesWindow;
        private IntPtr inspectedForeground, inspectedRoot;
        private uint inspectedAt;
        private bool inspectedOwnWindow;
        private Windows.Rectangle seriesBounds;
        private bool seriesBoundsKnown;
        private uint seriesStarted, lastObservedPress;
        private bool attached;
        private bool suggestionQueued;
        private QueuedSuggestion pendingSuggestion;
        private List<QueuedSuggestion> departedSuggestions;
        private int pendingRevision, suggestionGeneration;
        public ScreenPoint? DragReleasePoint { get; private set; }
        public bool Available { get { return attached && hook != IntPtr.Zero; } }

        private struct QueuedSuggestion
        {
            public readonly RepeatClickOffer.CapturedPattern Capture;
            public readonly long Since;

            public QueuedSuggestion(RepeatClickOffer.CapturedPattern capture, long since)
            {
                Capture = capture;
                Since = since;
            }

            public bool Fresh { get { return Capture != null && Stopwatch.GetTimestamp() - Since <= 2 * Stopwatch.Frequency; } }
        }

        public MousePressWatch(Dispatcher dispatcher, Action<ScreenPoint, int> received, bool watchRelease = false)
        {
            this.dispatcher = dispatcher;
            this.received = received;
            this.watchRelease = watchRelease;
            Attach();
        }

        internal MousePressWatch(Dispatcher dispatcher, Func<RepeatClickPattern, RepeatClickOffer.CapturedPattern> captureRepeat,
            Action<RepeatClickOffer.CapturedPattern, bool> suggested, Func<bool> canObserveRepeat, Func<IntPtr, bool> skipRepeatWindow,
            Func<bool> modifiersHeld = null)
        {
            this.dispatcher = dispatcher;
            this.captureRepeat = captureRepeat;
            this.suggested = suggested;
            this.canObserveRepeat = canObserveRepeat;
            this.skipRepeatWindow = skipRepeatWindow;
            this.modifiersHeld = modifiersHeld ?? NativeInput.ModifiersHeld;
            detector = new RepeatClickDetector();
            if (repeats != null) return;
            Attach();
            if (attached) repeats = this;
        }

        internal MousePressWatch(Func<ScreenPoint, bool> returnToPointer)
        {
            this.returnToPointer = returnToPointer;
            if (handback != null) return;
            Attach();
            if (attached) handback = this;
        }

        private void Attach()
        {
            if (hook == IntPtr.Zero) hook = SetWindowsHookEx(14, Callback, GetModuleHandle(null), 0);
            attached = hook != IntPtr.Zero;
            if (attached && received != null) Attached.Add(this);
        }

        public static void DetachAll()
        {
            while (Attached.Count != 0) Attached[Attached.Count - 1].Dispose();
            if (repeats != null) repeats.Dispose();
            if (handback != null) handback.Dispose();
        }

        private static IntPtr HandleMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                var button = message.ToInt32();
                if (button == 0x0200)
                {
                    if (repeats != null) repeats.ObserveMovement(data);
                }
                else
                {
                    var returned = handback != null && handback.ObserveHandback(button, data);
                    if (!returned && repeats != null) repeats.ObservePhysical(button, data);
                    if (Attached.Count != 0 && (IsPress(button) || button == 0x0202))
                        for (var index = 0; index < Attached.Count; index++)
                            Attached[index].ObserveMouse(button, data);
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        private static bool IsPress(int button)
        {
            return button == 0x0201 || button == 0x0204 || button == 0x0207 || button == 0x020b;
        }

        private static bool IsWheel(int message) { return message == 0x020a || message == 0x020e; }
        private static bool IsInjected(IntPtr data) { return (Marshal.ReadInt32(data, 12) & 3) != 0; }

        internal bool ObserveHandback(int message, IntPtr data)
        {
            if (!(IsPress(message) || IsWheel(message)) || !Available || IsInjected(data)) return false;
            var point = new ScreenPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
            if (!returnToPointer(point)) return false;
            if (repeats != null) repeats.CancelRepeatPress();
            return true;
        }

        private void ObserveMouse(int button, IntPtr data)
        {
            if (DragReleasePoint.HasValue || !(watchRelease ? button == 0x0202 : IsPress(button))) return;
            var point = new ScreenPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, sizeof(int)));
            if (watchRelease) DragReleasePoint = point;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (Available) received(point, button);
            }));
        }

        internal void ObservePhysical(int message, IntPtr data)
        {
            if (message == 0x0200)
            {
                ObserveMovement(data);
                return;
            }
            if (IsInjected(data)) return;
            if (IsWheel(message))
            {
                var captured = pendingSuggestion.Capture;
                if (captured != null && !Windows.IsForeground(captured.Observed.Window)) PreserveDepartedSuggestion();
                CancelRepeatPress();
                return;
            }
            int button;
            switch (message)
            {
                case 0x0201: case 0x0202: button = -1; break;
                case 0x0204: case 0x0205: button = -2; break;
                case 0x0207: case 0x0208: button = -3; break;
                case 0x020b: case 0x020c:
                    button = (Marshal.ReadInt32(data, 8) >> 16) == 2 ? PointerAction.Side2 : PointerAction.Side1;
                    break;
                default: return;
            }
            var down = IsPress(message);
            if (!down && pressForeground == IntPtr.Zero) return;
            if (!down && !detector.TracingPress) { CancelRepeatPress(); return; }
            if (!canObserveRepeat()) { LeaveRepeatWindow(); return; }
            var time = unchecked((uint)Marshal.ReadInt32(data, 16));
            if (!down)
            {
                var releasedAt = new ScreenPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
                if (!detector.CanCompletePress(button, releasedAt, time)) { CancelRepeatPress(); return; }
            }
            var foreground = Windows.CurrentForeground();
            if (foreground == IntPtr.Zero) { LeaveRepeatWindow(); return; }
            var rawChanged = down ? foreground != seriesForeground : foreground != pressForeground;
            var nextWindow = seriesWindow;
            var changedWindow = false;
            if (rawChanged)
            {
                InspectForeground(foreground, time);
                nextWindow = inspectedRoot;
                changedWindow = nextWindow != seriesWindow;
                var capture = pendingSuggestion.Capture;
                if (changedWindow && (seriesWindow != IntPtr.Zero ||
                    capture != null && capture.Observed.Window != nextWindow)) LeaveRepeatWindow();
                if ((!down && changedWindow) || nextWindow == IntPtr.Zero || inspectedOwnWindow) return;
            }
            if (skipRepeatWindow(nextWindow) || modifiersHeld())
            {
                CancelRepeatPress();
                return;
            }
            if (down)
            {
                var point = new ScreenPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
                if (changedWindow || unchecked(time - lastObservedPress) > detector.MaximumGap)
                {
                    seriesWindow = nextWindow;
                    seriesBoundsKnown = Windows.GetWindowRect(seriesWindow, out seriesBounds);
                    seriesStarted = time;
                }
                seriesForeground = foreground;
                lastObservedPress = time;
                pressForeground = foreground;
                detector.Down(button, point, time);
                return;
            }
            pressForeground = IntPtr.Zero;
            RepeatClickPattern pattern;
            if (detector.CompletePress(time, seriesWindow, out pattern))
                QueueSuggestion(pattern, detector.Revision, time);
        }

        private void InspectForeground(IntPtr foreground, uint time)
        {
            if (foreground == inspectedForeground && unchecked(time - inspectedAt) <= ForegroundCheckLifetime) return;
            inspectedRoot = Windows.Root(foreground);
            uint process = 0;
            var thread = inspectedRoot == IntPtr.Zero ? 0u : Windows.Thread(inspectedRoot, out process);
            inspectedForeground = thread != 0 ? foreground : IntPtr.Zero;
            if (thread == 0) inspectedRoot = IntPtr.Zero;
            inspectedOwnWindow = thread != 0 && process == Windows.OwnProcess;
            inspectedAt = time;
        }

        private void ObserveMovement(IntPtr data)
        {
            if (!detector.TracingPress || IsInjected(data)) return;
            if (detector.ExpirePress(unchecked((uint)Marshal.ReadInt32(data, 16)))) return;
            detector.Move(new ScreenPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4)));
        }

        internal void ObserveForegroundChange(IntPtr foreground, uint time)
        {
            if (seriesForeground == IntPtr.Zero || foreground == seriesForeground || unchecked((int)(time - seriesStarted)) < 0)
                return;
            if (Windows.Root(foreground) != seriesWindow) LeaveRepeatWindow();
        }

        internal void ObserveWindowMoved(IntPtr window, uint time)
        {
            if (!IsObservedWindowEvent(window, time)) return;
            var expired = pressForeground == IntPtr.Zero && unchecked(time - lastObservedPress) > detector.MaximumGap;
            if (!expired && UnchangedSeriesBounds()) return;
            var keepCompleted = pendingRevision == detector.Revision && pendingSuggestion.Fresh &&
                pendingSuggestion.Capture.Observed.Window == window;
            CancelRepeatPress();
            if (keepCompleted) pendingRevision = detector.Revision;
        }

        internal void ObserveWindowUnavailable(IntPtr window, uint time)
        {
            if (window == inspectedRoot || window == inspectedForeground) inspectedForeground = IntPtr.Zero;
            if (IsObservedWindowEvent(window, time)) LeaveRepeatWindow();
        }

        private bool IsObservedWindowEvent(IntPtr window, uint time)
        {
            return window != IntPtr.Zero && window == seriesWindow && unchecked((int)(time - seriesStarted)) >= 0;
        }

        private bool UnchangedSeriesBounds()
        {
            Windows.Rectangle current;
            return seriesBoundsKnown && Windows.GetWindowRect(seriesWindow, out current) && seriesBounds.SameBounds(current);
        }

        private void LeaveRepeatWindow()
        {
            PreserveDepartedSuggestion();
            CancelRepeatPress();
        }

        private void CancelRepeatPress()
        {
            pressForeground = seriesForeground = seriesWindow = IntPtr.Zero;
            detector.Reset();
        }

        internal void SetSlowCadence(bool slow)
        {
            if (detector.SetSlowCadence(slow))
            {
                pressForeground = seriesForeground = seriesWindow = IntPtr.Zero;
                DiscardSuggestions();
            }
        }

        internal void SetRepeatWindowFilter(Func<IntPtr, bool> filter)
        {
            skipRepeatWindow = filter;
            ResetRepeatObservation();
        }

        internal void ResetRepeatObservation()
        {
            DiscardSuggestions();
            CancelRepeatPress();
        }

        private void QueueSuggestion(RepeatClickPattern pattern, int revision, uint releaseTime)
        {
            if (seriesBoundsKnown && !UnchangedSeriesBounds())
            {
                CancelRepeatPress();
                return;
            }
            var since = Stopwatch.GetTimestamp();
            var captured = captureRepeat(pattern);
            if (captured == null || captured.Observed.Window != seriesWindow)
            {
                detector.DeferCapture(releaseTime);
                return;
            }
            pendingSuggestion = new QueuedSuggestion(captured, since);
            pendingRevision = revision;
            ScheduleSuggestions();
        }

        private void PreserveDepartedSuggestion()
        {
            var candidate = pendingSuggestion;
            pendingSuggestion = default(QueuedSuggestion);
            if (pendingRevision != detector.Revision || !candidate.Fresh) return;
            if (departedSuggestions == null) departedSuggestions = new List<QueuedSuggestion>(PendingWindowLimit);
            for (var index = departedSuggestions.Count - 1; index >= 0; index--)
                if (departedSuggestions[index].Capture.Observed.Life == candidate.Capture.Observed.Life || !departedSuggestions[index].Fresh)
                    departedSuggestions.RemoveAt(index);
            if (departedSuggestions.Count == PendingWindowLimit) departedSuggestions.RemoveAt(0);
            departedSuggestions.Add(candidate);
            ScheduleSuggestions();
        }

        private void ScheduleSuggestions()
        {
            if (suggestionQueued) return;
            suggestionQueued = true;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(PublishSuggestions));
        }

        private void PublishSuggestions()
        {
            suggestionQueued = false;
            var earlier = departedSuggestions;
            departedSuggestions = null;
            var generation = suggestionGeneration;
            if (earlier != null)
                foreach (var candidate in earlier)
                {
                    if (!Available || generation != suggestionGeneration) return;
                    if (!candidate.Fresh) continue;
                    if (pendingRevision == detector.Revision && pendingSuggestion.Fresh &&
                        pendingSuggestion.Capture.Observed.Life == candidate.Capture.Observed.Life) continue;
                    suggested(candidate.Capture, true);
                }
            if (!Available || generation != suggestionGeneration) return;
            var latest = pendingSuggestion;
            pendingSuggestion = default(QueuedSuggestion);
            if (pendingRevision == detector.Revision && latest.Fresh) suggested(latest.Capture, false);
        }

        private void DiscardSuggestions()
        {
            pendingSuggestion = default(QueuedSuggestion);
            departedSuggestions = null;
            suggestionGeneration = unchecked(suggestionGeneration + 1);
        }

        public void Dispose()
        {
            if (!attached) return;
            attached = false;
            DiscardSuggestions();
            if (repeats == this) repeats = null;
            if (handback == this) handback = null;
            if (received != null) Attached.Remove(this);
            if (Attached.Count == 0 && repeats == null && handback == null)
            {
                UnhookWindowsHookEx(hook);
                hook = IntPtr.Zero;
            }
        }

        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc procedure, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string module);
    }
}
