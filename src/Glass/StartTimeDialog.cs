using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassClicker
{
    internal sealed class StartTimeDialog : GlassWindow
    {
        private static readonly string[] Formats = { "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss" };
        public DateTimeOffset When { get; private set; }
        public bool RemoveReservation { get; private set; }

        public StartTimeDialog(GlassWindow owner, string group = null, int count = 0,
            DateTimeOffset? existing = null, Func<DateTimeOffset> clock = null)
            : base(group == null ? "预约启动" : "预约分组", group == null ? 354 : 378,
                  group == null ? 171 : 220, true, owner.Topmost)
        {
            var readNow = clock ?? (() => DateTimeOffset.Now);
            var initial = readNow();
            var initialDate = initial.LocalDateTime.Date;
            var shown = (existing ?? initial.AddMinutes(1)).ToLocalTime();
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var card = Glass.Card(new Thickness(16));
            var body = new StackPanel();
            card.Child = body;
            Content = card;
            var title = Glass.Text(Title, 18, Glass.Ink, true);
            title.Background = Brushes.Transparent;
            DragBy(title);
            body.Children.Add(title);
            var tomorrow = shown.Date > initialDate;
            CheckBox todayChoice = null, tomorrowChoice = null;
            if (group != null)
            {
                var scope = Glass.Text(group + " · 已绑定 " + count + " 枚", 11, Glass.Muted);
                scope.TextTrimming = TextTrimming.CharacterEllipsis;
                Glass.Hint(scope, scope.Text);
                body.Children.Add(scope);
                todayChoice = Glass.DialogToggle("今天", !tomorrow);
                tomorrowChoice = Glass.DialogToggle("明天", tomorrow);
                AutomationProperties.SetName(todayChoice, "今天");
                AutomationProperties.SetName(tomorrowChoice, "明天");
                var days = Glass.EqualButtons(30, 8, todayChoice, tomorrowChoice);
                days.Margin = new Thickness(0, 8, 0, 0);
                body.Children.Add(days);
            }
            var time = new TextBox
            {
                Text = shown.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                MaxLength = 8, FontFamily = Glass.Font, FontSize = 16, VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            AutomationProperties.SetName(time, "启动时刻");
            Glass.Hint(time, "输入本地时间，格式如 19:30 或 19:30:05。");
            var field = Glass.DialogField(time, new Thickness(8, 0, 8, 0));
            field.Height = 36;
            field.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(field);
            var preview = Glass.Text("", 11, Glass.Muted);
            body.Children.Add(Glass.DialogStatus(preview, 29));

            var choose = Glass.Button(existing.HasValue ? "保存时间" : "预约启动", Glass.Primary, Brushes.White);
            choose.IsDefault = true;
            var cancel = Glass.Button(existing.HasValue ? "返回" : "取消");
            if (existing.HasValue)
            {
                var remove = Glass.Button("取消预约");
                remove.Click += (sender, args) => { RemoveReservation = true; DialogResult = true; };
                body.Children.Add(Glass.EqualButtons(34, 8, cancel, remove, choose));
            }
            else body.Children.Add(Glass.EqualButtons(34, 8, cancel, choose));

            Func<bool> check = () =>
            {
                DateTime parsed;
                if (!DateTime.TryParseExact(time.Text.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                {
                    preview.Text = "请输入 24 小时时间，例如 19:30:05。";
                    preview.Foreground = Glass.Gold;
                    return choose.IsEnabled = false;
                }
                var now = readNow();
                var zone = TimeZoneInfo.Local;
                if (group == null) When = Next(parsed.TimeOfDay, now, zone);
                else
                {
                    var date = initialDate.AddDays(tomorrow ? 1 : 0);
                    var desired = DateTime.SpecifyKind(date + parsed.TimeOfDay, DateTimeKind.Unspecified);
                    DateTimeOffset candidate;
                    if (!TryOccurrence(desired, now, zone, out candidate) ||
                        candidate - now > TimeSpan.FromMilliseconds(RepeatTiming.MaximumDelay))
                    {
                        preview.Text = zone.IsInvalidTime(desired) ? "该时刻在本地时区不存在。" : "请选择未来 48 小时内的时间。";
                        preview.Foreground = Glass.Gold;
                        return choose.IsEnabled = false;
                    }
                    When = candidate;
                }
                preview.Text = "启动时刻 · " + When.ToString("MM-dd  HH:mm:ss", CultureInfo.InvariantCulture);
                preview.Foreground = Glass.Muted;
                return choose.IsEnabled = true;
            };
            if (todayChoice != null)
            {
                Action<bool> selectDay = nextDay =>
                {
                    tomorrow = nextDay;
                    todayChoice.IsChecked = !tomorrow;
                    tomorrowChoice.IsChecked = tomorrow;
                    check();
                };
                todayChoice.Click += (sender, args) => selectDay(false);
                tomorrowChoice.Click += (sender, args) => selectDay(true);
            }
            time.TextChanged += (sender, args) => check();
            choose.Click += (sender, args) => { if (check()) DialogResult = true; };
            cancel.Click += (sender, args) => DialogResult = false;
            PreviewKeyDown += (sender, args) =>
            {
                if (args.IsRepeat && args.Key == Key.Enter) { args.Handled = true; return; }
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                if (!args.IsRepeat) DialogResult = false;
            };
            Loaded += (sender, args) => { time.Focus(); time.SelectAll(); };
            check();
        }

        internal static DateTimeOffset Next(TimeSpan wallTime, DateTimeOffset now, TimeZoneInfo zone)
        {
            var date = TimeZoneInfo.ConvertTime(now, zone).Date;
            for (var day = 0; day < 3; day++)
            {
                var desired = DateTime.SpecifyKind(date.AddDays(day) + wallTime, DateTimeKind.Unspecified);
                DateTimeOffset result;
                if (TryOccurrence(desired, now, zone, out result)) return result;
            }
            throw new InvalidOperationException("找不到下次有效的启动时刻。");
        }

        internal static bool TryOccurrence(DateTime desired, DateTimeOffset now, TimeZoneInfo zone, out DateTimeOffset when)
        {
            when = default(DateTimeOffset);
            if (zone.IsInvalidTime(desired)) return false;
            var offsets = zone.IsAmbiguousTime(desired) ? zone.GetAmbiguousTimeOffsets(desired) : new[] { zone.GetUtcOffset(desired) };
            foreach (var occurrence in offsets.Select(offset => new DateTimeOffset(desired, offset)).OrderBy(value => value))
            {
                if (occurrence <= now) continue;
                when = occurrence;
                return true;
            }
            return false;
        }
    }
}
