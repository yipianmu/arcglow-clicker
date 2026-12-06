using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace GlassClicker
{
    internal struct RepeatScope
    {
        internal static readonly int[] RoundPresets = { 3, 10, 30 };
        internal static readonly int[] TimePresets = { 5, 30, 120 };
        public readonly int Rounds, Seconds;

        public RepeatScope(int rounds, int seconds)
        {
            Rounds = rounds;
            Seconds = seconds;
        }

        public bool Limited { get { return Rounds != 0 || Seconds != 0; } }
        public bool IsPreset
        {
            get { return Array.IndexOf(RoundPresets, Rounds) >= 0 || Array.IndexOf(TimePresets, Seconds) >= 0; }
        }

        public string Caption
        {
            get
            {
                if (Rounds != 0) return Rounds + " 轮";
                if (Seconds == 0) return "持续运行";
                if (Seconds % 3600 == 0) return Seconds / 3600 + " 小时";
                if (Seconds >= 3600)
                    return String.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", Seconds / 3600, Seconds / 60 % 60, Seconds % 60);
                if (Seconds >= 60 && Seconds % 60 != 0)
                    return String.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", Seconds / 60, Seconds % 60);
                return Seconds % 60 == 0 ? Seconds / 60 + " 分钟" : Seconds + " 秒";
            }
        }
    }

    internal sealed class RepeatScopePanel
    {
        private readonly Button[] choices;
        private readonly Brush selection;
        public readonly Grid Body, Actions;
        public readonly Button Back, CustomRounds, CustomDuration;
        public readonly Button[][] Rows;
        public readonly Button[] Navigation;
        public RepeatScope Draft { get; private set; }

        public RepeatScopePanel(Action close, Action apply, Brush selection, Func<bool, RepeatScope, RepeatScope?> editCustom)
        {
            this.selection = selection;
            CustomRounds = CustomChoice("自定轮数", false, editCustom);
            CustomDuration = CustomChoice("自定时长", true, editCustom);
            var roundPresets = RepeatScope.RoundPresets.Select(count => Choice(new RepeatScope(count, 0))).ToArray();
            var timePresets = RepeatScope.TimePresets.Select(time => Choice(new RepeatScope(0, time))).ToArray();
            var rounds = roundPresets.Concat(new[] { CustomRounds }).ToArray();
            var seconds = timePresets.Concat(new[] { CustomDuration }).ToArray();
            var unlimited = Choice(default(RepeatScope));
            Back = Glass.Button("返回");
            Back.Click += (sender, args) => close();
            var confirm = Glass.Button("应用", Glass.Primary, Brushes.White);
            confirm.Click += (sender, args) => apply();

            Body = new Grid { VerticalAlignment = VerticalAlignment.Center };
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Glass.On(Body, Glass.EqualButtons(32, 8, rounds), 0, 0);
            Glass.On(Body, Glass.EqualButtons(32, 8, seconds), 2, 0);
            var actions = new[] { Back, unlimited, confirm };
            Actions = Glass.EqualButtons(30, 8, actions);
            choices = roundPresets.Concat(timePresets).Concat(new[] { unlimited }).ToArray();
            Rows = new[] { rounds, seconds, actions };
            Navigation = rounds.Concat(seconds).Concat(actions).ToArray();
        }

        private Button CustomChoice(string label, bool duration, Func<bool, RepeatScope, RepeatScope?> edit)
        {
            var button = Glass.Button(label);
            button.Click += (sender, args) =>
            {
                var value = edit(duration, Draft);
                if (value.HasValue) Load(value.Value);
            };
            return button;
        }

        private Button Choice(RepeatScope option)
        {
            var button = Glass.Button(option.Caption);
            button.Tag = option;
            button.Click += (sender, args) => Load(option);
            return button;
        }

        public void Load(RepeatScope scope)
        {
            Draft = scope;
            foreach (var button in choices)
            {
                var option = (RepeatScope)button.Tag;
                var selected = scope.Rounds == option.Rounds && scope.Seconds == option.Seconds;
                SetChoice(button, selected, "已选");
            }
            SetChoice(CustomRounds, scope.Rounds > 0 && !scope.IsPreset, scope.Caption);
            SetChoice(CustomDuration, scope.Seconds > 0 && !scope.IsPreset, scope.Caption);
        }

        private void SetChoice(Button button, bool selected, string state)
        {
            button.Background = selected ? selection : Glass.Surface;
            button.Foreground = selected ? Glass.Blue : Glass.Ink;
            AutomationProperties.SetItemStatus(button, selected ? state : "");
        }
    }
}
