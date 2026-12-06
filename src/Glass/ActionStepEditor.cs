using System;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassClicker
{
    internal sealed class ActionStepEditor : DockPanel
    {
        internal enum Kind { Keyboard, Click, DoubleClick, Move, Wheel, Drag, Text, Wait }

        internal sealed class ViewState
        {
            public readonly Kind Type;
            public readonly int[] Options;
            public readonly string[] Fields;
            public readonly bool[] Units;
            public readonly bool Positioned;

            public ViewState(Kind type, int[] options, string[] fields, bool[] units, bool positioned)
            {
                Type = type; Options = options; Fields = fields; Units = units; Positioned = positioned;
            }
        }

        private static readonly string[] KindNames = { "键盘", "点击", "双击", "移动", "滚轮", "拖动", "文字", "等待" };
        private static readonly string[] MouseNames = { "左键", "中键", "右键", "侧键 1", "侧键 2" };
        private static readonly string[] WheelNames = { "向上", "向下", "向左", "向右" };
        private static readonly int[] ClickKeys = { -1, -3, -2, PointerAction.Side1, PointerAction.Side2 };
        private static readonly int[] DoubleKeys = { PointerAction.DoubleLeft, PointerAction.DoubleMiddle, PointerAction.DoubleRight };
        private static readonly int[] DragKeys = { PointerAction.DragLeft, PointerAction.DragMiddle, PointerAction.DragRight };
        private static readonly int[] WheelKeys = { PointerAction.WheelUp, PointerAction.WheelDown, PointerAction.WheelLeft, PointerAction.WheelRight };
        private readonly Action<bool> onCaptureChanged;
        private readonly Action<ActionSequence.Step> accepted;
        private readonly Action cancelled;
        private readonly Button[] kinds = new Button[KindNames.Length];
        private readonly int[] option = new int[KindNames.Length];
        private readonly TextBox keys, text, notches;
        private readonly Button record, apply, targetPoint, fixedPoint;
        private readonly FrameworkElement keyRow, textRow, notchRow, positionMode, originRow, endRow;
        private readonly Border pointerRow;
        private readonly Grid timing;
        private readonly TextBlock keyLabel, originLabel, delayCaption, message;
        private readonly StackPanel delayRow, holdRow, travelRow;
        private readonly UnitField delay, hold, travel;
        private readonly CoordinateFields origin, end;
        private Kind kind;
        private bool explicitPoint, recording, refreshing;
        private ActionSequence.Step valid;
        public readonly int Index;

        public ActionStepEditor(ActionSequence.Step initial, int index, ViewState restored, Action<bool> onCaptureChanged,
            Action<ActionSequence.Step> accepted, Action cancelled, Action<FrameworkElement> dragHeader, string caption = null)
        {
            Index = index;
            this.onCaptureChanged = onCaptureChanged;
            this.accepted = accepted;
            this.cancelled = cancelled;
            refreshing = true;
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            SetDock(header, Dock.Top);
            Children.Add(header);
            var heading = Glass.Text(caption ?? (index < 0 ? "新增步骤" : "编辑步骤"), 18, Glass.Ink, true);
            heading.Background = Brushes.Transparent;
            dragHeader(heading);
            header.Children.Add(heading);
            for (var slot = 0; slot < kinds.Length; slot++)
            {
                var type = (Kind)slot;
                kinds[slot] = Glass.Button(KindNames[slot]);
                AutomationProperties.SetName(kinds[slot], "动作类型 " + KindNames[slot]);
                kinds[slot].Click += (sender, args) => { Choose(type); kinds[(int)type].Focus(); };
            }
            var kindsTop = Glass.EqualButtons(29, 8, kinds.Take(4).ToArray());
            kindsTop.Margin = new Thickness(0, 8, 0, 6);
            header.Children.Add(kindsTop);
            header.Children.Add(Glass.EqualButtons(29, 8, kinds.Skip(4).ToArray()));

            var footer = new StackPanel();
            SetDock(footer, Dock.Bottom);
            Children.Add(footer);
            message = Glass.Text("", 11, Glass.Muted);
            message.TextTrimming = TextTrimming.CharacterEllipsis;
            footer.Children.Add(Glass.DialogStatus(message, 30));
            var cancel = Glass.Button("返回");
            cancel.Click += (sender, args) => cancelled();
            apply = Glass.Button(index < 0 ? "加入步骤" : "应用修改", Glass.Primary, Brushes.White);
            apply.IsDefault = true;
            apply.Click += (sender, args) => Confirm();
            footer.Children.Add(Glass.EqualButtons(34, 8, cancel, apply));

            var fields = new StackPanel();
            var scroll = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Glass.StyleVerticalScrollBars(scroll);
            Children.Add(scroll);
            pointerRow = new Border();
            fields.Children.Add(pointerRow);
            keys = MakeTextBox("按键组合", 110);
            keyLabel = Label("按键");
            record = Glass.Button("录入");
            AutomationProperties.SetName(record, "录入按键组合");
            record.Click += (sender, args) => Capture(!recording);
            record.LostKeyboardFocus += (sender, args) => Capture(false);
            keyRow = Row(keyLabel, keys, record);
            fields.Children.Add(keyRow);
            text = MakeTextBox("要输入的文字", ActionSequence.MaxTextLength);
            text.AcceptsReturn = true;
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalContentAlignment = VerticalAlignment.Top;
            text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Glass.StyleVerticalScrollBars(text);
            var textBox = Glass.DialogField(text, new Thickness(8, 6, 8, 6));
            textBox.Height = 84;
            textRow = Section("输入内容", textBox);
            fields.Children.Add(textRow);
            notches = MakeTextBox("滚动格数", 4);
            notches.Text = "1";
            notches.TextAlignment = TextAlignment.Center;
            notchRow = Row(Label("滚动格数"), notches);
            fields.Children.Add(notchRow);

            targetPoint = Glass.Button("当前准星");
            fixedPoint = Glass.Button("指定坐标");
            targetPoint.Click += (sender, args) => SetPoint(false);
            fixedPoint.Click += (sender, args) => SetPoint(true);
            positionMode = Section("目标位置", Glass.EqualButtons(29, 8, targetPoint, fixedPoint));
            fields.Children.Add(positionMode);
            origin = new CoordinateFields("起点", 50, 50, Validate);
            end = new CoordinateFields("终点", 75, 70, Validate);
            originLabel = Label("坐标");
            originRow = Row(originLabel, origin.View);
            endRow = Row(Label("终点"), end.View);
            fields.Children.Add(originRow);
            fields.Children.Add(endRow);

            delay = new UnitField("等待时长", "ms", "s", 44, true, Validate);
            hold = new UnitField("按住时长", "ms", "s", 44, true, Validate);
            travel = new UnitField("拖动耗时", "ms", "s", 44, true, Validate);
            travel.Input.Text = "300";
            delayCaption = Label("执行前等待");
            delayRow = Section(delayCaption, delay.View);
            holdRow = Section("按住时长", hold.View);
            travelRow = Section("拖动耗时", travel.View);
            timing = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star));
            Glass.On(timing, delayRow, 0, 0);
            Glass.On(timing, holdRow, 0, 2);
            Glass.On(timing, travelRow, 0, 2);
            fields.Children.Add(timing);

            ChooseInitial(initial);
            if (restored != null) Restore(restored);
            keys.TextChanged += (sender, args) => Validate();
            text.TextChanged += (sender, args) => Validate();
            notches.TextChanged += (sender, args) => Validate();
            refreshing = false;
            Choose(kind);
        }

        private TextBox[] Inputs()
        {
            return new[] { keys, text, notches, delay.Input, hold.Input, travel.Input, origin.X.Input, origin.Y.Input, end.X.Input, end.Y.Input };
        }

        private UnitField[] Units()
        {
            return new[] { delay, hold, travel, origin.X, origin.Y, end.X, end.Y };
        }

        public ViewState CaptureView()
        {
            return new ViewState(kind, (int[])option.Clone(), Inputs().Select(input => input.Text).ToArray(),
                Units().Select(unit => unit.Alternate).ToArray(), explicitPoint);
        }

        private void Restore(ViewState restored)
        {
            kind = restored.Type;
            restored.Options.CopyTo(option, 0);
            explicitPoint = restored.Positioned;
            var inputs = Inputs();
            for (var index = 0; index < inputs.Length; index++) inputs[index].Text = restored.Fields[index];
            var units = Units();
            for (var index = 0; index < units.Length; index++) units[index].Alternate = restored.Units[index];
        }

        public void FocusKind() { kinds[(int)kind].Focus(); }
        public void StopCapture() { Capture(false); }

        private void ChooseInitial(ActionSequence.Step step)
        {
            kind = Kind.Click;
            if (step == null) return;
            var mouse = step.Inputs.FirstOrDefault(key => key < 0);
            kind = step.IsWait ? Kind.Wait : step.TextInput != null ? Kind.Text : step.Drop.HasValue ? Kind.Drag :
                step.HasDoubleClick ? Kind.DoubleClick : step.HasWheel ? Kind.Wheel : step.HasHover ? Kind.Move :
                mouse != 0 ? Kind.Click : Kind.Keyboard;
            var choices = PointerKeys(kind);
            if (choices != null) option[(int)kind] = Math.Max(0, Array.IndexOf(choices, mouse));
            keys.Text = String.Join("+", step.Inputs.Where(key => key > 0).Select(ActionSequence.Name));
            text.Text = step.TextInput ?? "";
            notches.Text = step.WheelNotches.ToString(CultureInfo.InvariantCulture);
            delay.Input.Text = step.Delay == 0 ? "" : RepeatTiming.Format(step.Delay);
            hold.Input.Text = step.Hold.HasValue ? RepeatTiming.Format(step.Hold.Value) : "";
            travel.Input.Text = RepeatTiming.Format(step.DragTime);
            explicitPoint = step.Anchor.HasValue;
            if (step.Anchor.HasValue) origin.Set(step.Anchor.Value);
            if (step.Drop.HasValue) end.Set(step.Drop.Value);
        }

        private void Choose(Kind type)
        {
            var wasWait = kind == Kind.Wait;
            kind = type;
            if (kind == Kind.Wait && !wasWait && delay.Input.Text.Length == 0)
                delay.Input.Text = delay.Alternate ? "0.25" : "250";
            for (var slot = 0; slot < kinds.Length; slot++) Select(kinds[slot], slot == (int)kind);
            var pointers = PointerKeys(kind);
            if (pointers == null) pointerRow.Child = null;
            else
            {
                var labels = kind == Kind.Wheel ? WheelNames : MouseNames;
                var buttons = new Button[pointers.Length];
                for (var index = 0; index < buttons.Length; index++)
                {
                    var choice = index;
                    var button = buttons[index] = Glass.Button(labels[index]);
                    AutomationProperties.SetName(button, kind == Kind.Wheel ? "滚轮" + labels[index] : labels[index]);
                    Select(button, index == option[(int)kind]);
                    button.Click += (sender, args) =>
                    {
                        option[(int)kind] = choice;
                        for (var slot = 0; slot < buttons.Length; slot++) Select(buttons[slot], slot == choice);
                        Validate();
                    };
                }
                pointerRow.Child = Section(kind == Kind.Wheel ? "方向" : "鼠标键", Glass.EqualButtons(29, 8, buttons));
            }
            keyLabel.Text = kind == Kind.Keyboard ? "按键" : "组合键";
            keyRow.Visibility = See(kind != Kind.Text && kind != Kind.Wait);
            textRow.Visibility = See(kind == Kind.Text);
            notchRow.Visibility = See(kind == Kind.Wheel);
            delayCaption.Text = kind == Kind.Wait ? "等待时长" : "执行前等待";
            holdRow.Visibility = See(kind == Kind.Keyboard || kind == Kind.Click ||
                (kind == Kind.Wheel || kind == Kind.Move) && !String.IsNullOrWhiteSpace(hold.Input.Text));
            travelRow.Visibility = See(kind == Kind.Drag);
            Grid.SetColumnSpan(delayRow, holdRow.Visibility == Visibility.Collapsed && travelRow.Visibility == Visibility.Collapsed ? 3 : 1);
            SetPoint(explicitPoint);
        }

        private void SetPoint(bool positioned)
        {
            explicitPoint = positioned;
            var mouse = kind != Kind.Text && kind != Kind.Wait && kind != Kind.Keyboard;
            positionMode.Visibility = See(mouse && kind != Kind.Drag);
            originLabel.Text = kind == Kind.Drag ? "起点" : "坐标";
            originRow.Visibility = See(mouse && (explicitPoint || kind == Kind.Drag));
            endRow.Visibility = See(kind == Kind.Drag);
            Select(targetPoint, !explicitPoint);
            Select(fixedPoint, explicitPoint);
            Validate();
        }

        private void Validate()
        {
            if (refreshing) return;
            try
            {
                valid = BuildStep();
                message.Text = valid.TextInput == null ? valid.Line : valid.TextInput.Length + " 字";
                message.Foreground = Glass.Muted;
            }
            catch (FormatException error)
            {
                valid = null;
                ShowError(error.Message);
            }
            if (valid != null) Glass.Hint(message, null);
            apply.IsEnabled = valid != null;
        }

        public void ShowError(string error)
        {
            message.Text = error;
            message.Foreground = Glass.Gold;
            Glass.Hint(message, error);
        }

        private ActionSequence.Step BuildStep()
        {
            var lead = delay.Milliseconds(kind == Kind.Wait ? "等待时长" : "执行前等待", kind == Kind.Wait ? .001m : 0m, kind == Kind.Wait ? 250 : 0);
            if (kind == Kind.Wait) return new ActionSequence.Step(lead, new int[0]);
            var prefix = lead == 0 ? "" : RepeatTiming.Format(lead) + "ms ";
            if (kind == Kind.Text) return ParseOne(prefix + "输入 " + new JavaScriptSerializer().Serialize(text.Text));

            var pointer = PointerKeys(kind);
            var mouse = kind == Kind.Move ? PointerAction.Hover : pointer == null ? 0 : pointer[option[(int)kind]];
            var chord = keys.Text.Trim();
            if (mouse == 0 && chord.Length == 0) throw new FormatException("请选择要发送的按键。");
            if (mouse != 0) chord = chord.Length == 0 ? ActionSequence.Name(mouse) : chord + "+" + ActionSequence.Name(mouse);
            var line = prefix + chord;
            if (mouse != 0 && (explicitPoint || kind == Kind.Drag)) line += " " + origin.Read().Text;
            if (kind == Kind.Drag) line += " -> " + end.Read().Text + " [耗时 " +
                RepeatTiming.Format(travel.Milliseconds("拖动耗时", 20, 300)) + "ms]";
            if (holdRow.Visibility == Visibility.Visible)
            {
                var duration = hold.Milliseconds("按住时长", 0, 0);
                if (duration != 0) line += " [按住 " + RepeatTiming.Format(duration) + "ms]";
            }
            if (kind == Kind.Wheel) line += " [滚动 " + RepeatTiming.NormalizeNumber(notches.Text, false) + "格]";
            var step = ParseOne(line);
            if (step.TextInput != null || step.IsWait || step.HasMouse != (mouse != 0) || mouse != 0 && !step.Inputs.Contains(mouse))
                throw new FormatException("请在按键栏中录入或填写键盘组合。");
            return step;
        }

        private static ActionSequence.Step ParseOne(string line)
        {
            var sequence = ActionSequence.ParseSteps(line);
            if (sequence.Steps.Length != 1) throw new FormatException("每次添加一个步骤。");
            return sequence.Steps[0];
        }

        public bool HandleKey(KeyEventArgs args)
        {
            if (recording)
            {
                if (args.IsRepeat) return true;
                if (args.Key == Key.Escape) { Capture(false); return true; }
                var key = ActionSequence.ReadKey(args);
                if (key == 0 || ActionSequence.IsModifier(key)) return true;
                if (key == 9 && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) { Capture(false); return false; }
                keys.Text = String.Join("+", ActionSequence.Record(key, Keyboard.Modifiers).Select(ActionSequence.Name));
                Capture(false);
                keys.Focus();
                keys.SelectAll();
                return true;
            }
            if (args.Key == Key.Escape) { if (!args.IsRepeat) cancelled(); return true; }
            if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return false;
            if (!args.IsRepeat) Confirm();
            return true;
        }

        private void Capture(bool active)
        {
            if (active == recording) return;
            recording = active;
            onCaptureChanged(active);
            record.Content = active ? "按下组合键" : "录入";
            Select(record, active);
            if (active) record.Focus();
        }

        private void Confirm()
        {
            Validate();
            if (valid != null) accepted(valid);
        }

        private static int[] PointerKeys(Kind type)
        {
            switch (type)
            {
                case Kind.Click: return ClickKeys;
                case Kind.DoubleClick: return DoubleKeys;
                case Kind.Wheel: return WheelKeys;
                case Kind.Drag: return DragKeys;
                default: return null;
            }
        }

        private static void Select(Button choice, bool selected)
        {
            choice.Background = selected ? Glass.Selected : Glass.Surface;
            choice.Foreground = selected ? Glass.Blue : Glass.Ink;
        }

        private static Visibility See(bool value) { return value ? Visibility.Visible : Visibility.Collapsed; }
        private static TextBlock Label(string caption) { return Glass.Text(caption, 11, Glass.Muted, true); }

        private static TextBox MakeTextBox(string name, int max)
        {
            var input = new TextBox { MaxLength = max, FontFamily = Glass.Font, FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(input, name);
            return input;
        }

        private static StackPanel Section(string name, FrameworkElement control) { return Section(Label(name), control); }

        private static StackPanel Section(TextBlock label, FrameworkElement control)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            label.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(label);
            stack.Children.Add(control);
            return stack;
        }

        private static Grid Row(TextBlock label, TextBox input, Button extra = null)
        {
            var border = Glass.DialogField(input, new Thickness(8, 0, 8, 0));
            border.Height = 31;
            return Row(label, border, extra);
        }

        private static Grid Row(TextBlock label, FrameworkElement control, Button extra = null)
        {
            var row = TaskPanel.Columns(new GridLength(58), new GridLength(8), new GridLength(1, GridUnitType.Star),
                new GridLength(extra == null ? 0 : 8), new GridLength(extra == null ? 0 : 80));
            row.Margin = new Thickness(0, 0, 0, 7);
            Glass.On(row, label, 0, 0);
            Glass.On(row, control, 0, 2);
            if (extra != null) { extra.Height = 31; Glass.On(row, extra, 0, 4); }
            return row;
        }

        private sealed class UnitField
        {
            public readonly TextBox Input;
            public readonly Grid View;
            private readonly Button units;
            private readonly string usual, secondary;
            private bool alternate;

            public bool Alternate
            {
                get { return alternate; }
                set { alternate = value; units.Content = value ? secondary : usual; }
            }

            public UnitField(string name, string usual, string secondary, double unitWidth, bool isTime, Action changed)
            {
                this.usual = usual; this.secondary = secondary;
                Input = MakeTextBox(name, 16);
                Input.TextAlignment = TextAlignment.Center;
                var surface = Glass.DialogField(Input, new Thickness(4, 0, 4, 0));
                surface.Height = 31;
                units = Glass.Button(usual);
                units.Height = 31;
                units.Padding = new Thickness(0);
                AutomationProperties.SetName(units, "切换" + name + "单位");
                View = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(4), new GridLength(unitWidth));
                Glass.On(View, surface, 0, 0);
                Glass.On(View, units, 0, 2);
                Input.TextChanged += (sender, args) => changed();
                units.Click += (sender, args) =>
                {
                    Alternate = !Alternate;
                    decimal amount;
                    if (isTime && Decimal.TryParse(RepeatTiming.NormalizeNumber(Input.Text, true), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out amount) && amount <= 60000)
                        Input.Text = RepeatTiming.Store(Alternate ? amount / 1000 : amount * 1000);
                    changed();
                };
            }

            public decimal Milliseconds(string name, decimal minimum, decimal empty)
            {
                var raw = RepeatTiming.NormalizeNumber(Input.Text, true);
                if (raw.Length == 0) return empty;
                decimal amount;
                if (!Decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) ||
                    amount > (Alternate ? 60 : 60000))
                    throw new FormatException(name + "最多为 60 秒。");
                if (Alternate) amount *= 1000;
                if (amount < minimum || Decimal.Round(amount, RepeatTiming.Precision) != amount)
                    throw new FormatException(name + "请输入 " + RepeatTiming.Format(minimum) + "–60000 ms，最多三位毫秒小数。");
                return amount;
            }
        }

        private sealed class CoordinateFields
        {
            public readonly UnitField X, Y;
            public readonly Grid View;

            public CoordinateFields(string name, decimal x, decimal y, Action changed)
            {
                X = new UnitField(name + "横向坐标", "%", "px", 36, false, changed);
                Y = new UnitField(name + "纵向坐标", "%", "px", 36, false, changed);
                X.Input.Text = RepeatTiming.Format(x);
                Y.Input.Text = RepeatTiming.Format(y);
                View = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star));
                Glass.On(View, X.View, 0, 0);
                Glass.On(View, Y.View, 0, 2);
                Glass.Hint(X.Input, "横向");
                Glass.Hint(Y.Input, "纵向");
                PlaceAxis(X, "X");
                PlaceAxis(Y, "Y");
            }

            private static void PlaceAxis(UnitField axis, string name)
            {
                axis.Input.Padding = new Thickness(19, 0, 19, 0);
                var label = Glass.Text(name, 10.5, Glass.Muted, true);
                label.Margin = new Thickness(8, 0, 0, 0);
                label.HorizontalAlignment = HorizontalAlignment.Left;
                label.IsHitTestVisible = false;
                Glass.On(axis.View, label, 0, 0);
            }

            public void Set(StepAnchor point)
            {
                X.Alternate = !point.RelativeX;
                Y.Alternate = !point.RelativeY;
                X.Input.Text = RepeatTiming.Format(point.X);
                Y.Input.Text = RepeatTiming.Format(point.Y);
            }

            public StepAnchor Read()
            {
                return new StepAnchor(ReadAxis(X, "横向"), ReadAxis(Y, "纵向"), !X.Alternate, !Y.Alternate);
            }

            private static decimal ReadAxis(UnitField value, string name)
            {
                decimal position;
                if (!Decimal.TryParse(RepeatTiming.NormalizeNumber(value.Input.Text, !value.Alternate),
                    value.Alternate ? NumberStyles.None : NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out position) ||
                    (value.Alternate ? position > 32767 : position >= 100 || Decimal.Round(position, RepeatTiming.Precision) != position))
                    throw new FormatException(name + (value.Alternate ? "坐标请输入 0–32767 px 的整数。" : "坐标请输入 0 至 100% 之间的数值。"));
                return position;
            }
        }
    }
}
