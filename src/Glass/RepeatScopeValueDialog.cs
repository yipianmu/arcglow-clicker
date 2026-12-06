using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassClicker
{
    internal sealed class RepeatScopeValueDialog : GlassWindow
    {
        public RepeatScope Value { get; private set; }

        public RepeatScopeValueDialog(GlassWindow owner, RepeatScope initial, bool duration, string titleOverride = null)
            : base(titleOverride ?? (duration ? "自定时长" : "自定轮数"), 332, 183, true, owner.Topmost)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var card = Glass.Card(new Thickness(16));
            var body = new StackPanel();
            card.Child = body;
            Content = card;

            var title = Glass.Text(Title, 17, Glass.Ink, true);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(title);

            var first = Number(duration ? initial.Seconds > 0 ? initial.Seconds / 3600 : 0 :
                initial.Rounds > 0 ? initial.Rounds : 10, duration ? 2 : 7, duration ? "小时" : "轮数");
            TextBox minutes = null, seconds = null;
            if (duration)
            {
                minutes = Number(initial.Seconds / 60 % 60, 2, "分钟");
                seconds = Number(initial.Seconds > 0 ? initial.Seconds % 60 : 30, 2, "秒");
                var fields = TaskPanel.Columns(new GridLength(1, GridUnitType.Star), new GridLength(8),
                    new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star));
                fields.Margin = new Thickness(0, 10, 0, 0);
                Glass.On(fields, Glass.DialogNumberField(first, "时"), 0, 0);
                Glass.On(fields, Glass.DialogNumberField(minutes, "分"), 0, 2);
                Glass.On(fields, Glass.DialogNumberField(seconds, "秒"), 0, 4);
                body.Children.Add(fields);
            }
            else
            {
                var field = Glass.DialogNumberField(first, "轮");
                field.Margin = new Thickness(0, 10, 0, 0);
                body.Children.Add(field);
            }

            var feedback = Glass.Text("", 11, Glass.Gold);
            feedback.TextAlignment = TextAlignment.Center;
            body.Children.Add(Glass.DialogStatus(feedback, 27));
            var back = Glass.Button("返回");
            var apply = Glass.Button("确认", Glass.Primary, Brushes.White);
            apply.IsDefault = true;
            body.Children.Add(Glass.EqualButtons(34, 8, back, apply));

            Action validate = () =>
            {
                RepeatScope value;
                var valid = duration ? TryDuration(first.Text, minutes.Text, seconds.Text, out value) :
                    TryRounds(first.Text, out value);
                if (valid) Value = value;
                apply.IsEnabled = valid;
                feedback.Text = valid ? "" : duration ? "时长须在 1 秒至 24 小时内，分和秒最多 59。" :
                    "请输入 1 至 9,999,999 轮。";
            };
            first.TextChanged += (sender, args) => validate();
            if (duration)
            {
                minutes.TextChanged += (sender, args) => validate();
                seconds.TextChanged += (sender, args) => validate();
            }
            back.Click += (sender, args) => DialogResult = false;
            apply.Click += (sender, args) =>
            {
                validate();
                if (apply.IsEnabled) DialogResult = true;
            };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter && args.IsRepeat) args.Handled = true;
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (!args.IsRepeat) DialogResult = false;
            };
            Loaded += (sender, args) =>
            {
                var input = duration && initial.Seconds < 60 ? seconds : first;
                input.Focus();
                input.SelectAll();
            };
            validate();
        }

        internal static bool TryRounds(string raw, out RepeatScope scope)
        {
            int value;
            var valid = Int32.TryParse(RepeatTiming.NormalizeNumber(raw, false), NumberStyles.None, CultureInfo.InvariantCulture,
                out value) && value >= 1 && value <= RepeatTiming.MaximumCount;
            scope = valid ? new RepeatScope(value, 0) : default(RepeatScope);
            return valid;
        }

        internal static bool TryDuration(string hours, string minutes, string seconds, out RepeatScope scope)
        {
            scope = default(RepeatScope);
            int hour, minute, second;
            if (!ReadPart(hours, 24, out hour) || !ReadPart(minutes, 59, out minute) || !ReadPart(seconds, 59, out second))
                return false;
            var total = hour * 3600 + minute * 60 + second;
            if (total < 1 || total > LayoutFile.MaxRunSeconds) return false;
            scope = new RepeatScope(0, total);
            return true;
        }

        private static bool ReadPart(string raw, int maximum, out int part)
        {
            var digits = RepeatTiming.NormalizeNumber(raw, false);
            part = 0;
            return digits.Length == 0 || Int32.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out part) &&
                part <= maximum;
        }

        private static TextBox Number(int value, int maxLength, string label)
        {
            var box = new TextBox
            {
                Text = value.ToString(CultureInfo.InvariantCulture), MaxLength = maxLength, FontFamily = Glass.Font,
                FontSize = 15, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(box, label);
            return box;
        }

    }
}
