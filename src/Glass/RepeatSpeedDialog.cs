using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace GlassClicker
{
    internal sealed class RepeatSpeedDialog : GlassWindow
    {
        public decimal Value { get; private set; }

        public RepeatSpeedDialog(GlassWindow owner, decimal initial, decimal minimum)
            : base("自定速度", 332, 183, true, owner.Topmost)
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
            var input = new TextBox
            {
                Text = initial.ToString("0.##", CultureInfo.InvariantCulture), MaxLength = 6,
                FontFamily = Glass.Font, FontSize = 15, TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(input, "回放速度");
            var field = Glass.DialogNumberField(input, "倍");
            field.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(field);

            var feedback = Glass.Text("", 11, Glass.Gold);
            body.Children.Add(Glass.DialogStatus(feedback, 27));
            var back = Glass.Button("返回");
            var confirm = Glass.Button("确认", Glass.Primary, System.Windows.Media.Brushes.White);
            confirm.IsDefault = true;
            body.Children.Add(Glass.EqualButtons(34, 8, back, confirm));

            Action validate = () =>
            {
                decimal speed;
                confirm.IsEnabled = TrySpeed(input.Text, minimum, out speed);
                if (confirm.IsEnabled) Value = speed;
                feedback.Text = confirm.IsEnabled ? "" : "请输入 " +
                    minimum.ToString("0.##", CultureInfo.InvariantCulture) + " 至 3 倍，最多两位小数。";
            };
            input.TextChanged += (sender, args) => validate();
            back.Click += (sender, args) => DialogResult = false;
            confirm.Click += (sender, args) =>
            {
                validate();
                if (confirm.IsEnabled) DialogResult = true;
            };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter && args.IsRepeat) args.Handled = true;
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (!args.IsRepeat) DialogResult = false;
            };
            Loaded += (sender, args) => { input.Focus(); input.SelectAll(); };
            validate();
        }

        private static bool TrySpeed(string raw, decimal minimum, out decimal speed)
        {
            return Decimal.TryParse(RepeatTiming.NormalizeNumber(raw, true), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out speed) && speed >= minimum &&
                speed <= RepeatClickOffer.MaximumSpeed && Decimal.Round(speed, 2) == speed;
        }
    }
}
