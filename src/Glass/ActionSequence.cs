using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Input;

namespace GlassClicker
{
    internal struct ActionSpan
    {
        public readonly int Start, Length, Line, Column;
        public int End { get { return Start + Length; } }

        public ActionSpan(int start, int length, int line, int column)
        {
            Start = start; Length = length; Line = line; Column = column;
        }
    }

    internal sealed class ActionSyntaxException : FormatException
    {
        public readonly ActionSpan Location;

        public ActionSyntaxException(ActionSpan location, string message)
            : base("第 " + location.Line + " 行，" + message)
        {
            Location = location;
        }
    }

    internal sealed class ActionSequence
    {
        internal const int MaxSteps = 64, MaxInputs = 8, MaxTextLength = 4096;

        public sealed class Step
        {
            public readonly decimal Delay;
            public readonly decimal? Hold;
            public readonly StepAnchor? Anchor;
            public readonly StepAnchor? Drop;
            public readonly decimal DragTime;
            public readonly string TextInput;
            public readonly bool HasNonAsciiText;
            public readonly int WheelNotches;
            public readonly int[] Inputs;
            public readonly string Chord;
            public readonly string Line;
            public readonly bool HasKeyboard, HasMouse, HasModifiers, HasWheel, HasHover, HasDoubleClick;
            public readonly int MouseModifiers;
            private readonly ulong keys0, keys1, keys2, keys3;
            public bool IsWait { get { return Inputs.Length == 0 && TextInput == null; } }

            public Step(decimal delay, int[] inputs, decimal? hold = null, StepAnchor? anchor = null, int wheelNotches = 1,
                StepAnchor? drop = null, decimal dragTime = 300, string textInput = null)
            {
                Delay = delay;
                Hold = hold;
                Anchor = anchor;
                Drop = drop;
                DragTime = dragTime;
                TextInput = textInput;
                HasNonAsciiText = textInput != null && textInput.Any(character => character > 127);
                HasKeyboard = textInput != null;
                WheelNotches = wheelNotches;
                Inputs = inputs;
                Chord = textInput == null ? String.Join("+", inputs.Select(Name)) : "输入文本";
                foreach (var key in inputs)
                {
                    if (key < 0) HasMouse = true;
                    else
                    {
                        HasKeyboard = true;
                        var bit = 1ul << (key & 63);
                        switch (key >> 6)
                        {
                            case 0: keys0 |= bit; break;
                            case 1: keys1 |= bit; break;
                            case 2: keys2 |= bit; break;
                            case 3: keys3 |= bit; break;
                        }
                    }
                    if (PointerAction.IsWheel(key)) HasWheel = true;
                    if (key == PointerAction.Hover) HasHover = true;
                    if (PointerAction.IsDoubleClick(key)) HasDoubleClick = true;
                    if (IsModifier(key)) HasModifiers = true;
                    var baseKey = Normalize(key);
                    if (baseKey == 0x10) MouseModifiers |= 4;
                    if (baseKey == 0x11) MouseModifiers |= 8;
                }
                Line = IsWait ? "等待 " + RepeatTiming.Format(Delay) + "ms" :
                    (Delay == 0 ? "" : RepeatTiming.Format(Delay) + "ms ") +
                    (textInput == null ? Chord : "输入 " + new JavaScriptSerializer().Serialize(textInput)) +
                    (Anchor.HasValue ? " " + Anchor.Value.Text : "") +
                    (Drop.HasValue ? " -> " + Drop.Value.Text + " [耗时 " + RepeatTiming.Format(DragTime) + "ms]" : "") +
                    (Hold.HasValue ? " [按住 " + RepeatTiming.Format(Hold.Value) + "ms]" : "") +
                    (WheelNotches == 1 ? "" : " [滚动 " + WheelNotches + "格]");
            }

            internal bool SharesKeyWith(Step other)
            {
                return ((keys0 & other.keys0) | (keys1 & other.keys1) |
                    (keys2 & other.keys2) | (keys3 & other.keys3)) != 0;
            }
        }

        private static readonly Regex DelayPrefix = new Regex(
            @"^([0-9]+(?:[.][0-9]+)?)\s*(ms|毫秒|s|秒)(?:\s+|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex HoldSuffix = new Regex(
            @"\[\s*(?:按住|hold)\s+([^\]]+)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RepeatSuffix = new Regex(@"\s[×xX]\s*([0-9]+)\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex ScrollSuffix = new Regex(@"\[\s*滚动\s*([0-9]+)\s*格\s*\]\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex DragSuffix = new Regex(@"\[\s*耗时\s+([^\]]+)\]\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex LoopBegin = new Regex(@"^(?:重复|repeat)\s+([0-9]+)\s*(?:次\s*)?\{$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly int[] EmptyInputs = new int[0];
        private static readonly Dictionary<string, int> Names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            {"Ctrl", 0x11}, {"Control", 0x11}, {"Shift", 0x10}, {"Alt", 0x12}, {"Win", 0x5B},
            {"左Shift", 0xA0}, {"右Shift", 0xA1}, {"LShift", 0xA0}, {"RShift", 0xA1},
            {"左Ctrl", 0xA2}, {"右Ctrl", 0xA3}, {"LCtrl", 0xA2}, {"RCtrl", 0xA3},
            {"左Alt", 0xA4}, {"右Alt", 0xA5}, {"LAlt", 0xA4}, {"RAlt", 0xA5},
            {"左Win", 0x5B}, {"右Win", 0x5C}, {"LWin", 0x5B}, {"RWin", 0x5C},
            {"左键", -1}, {"鼠标左键", -1}, {"LButton", -1}, {"右键", -2}, {"鼠标右键", -2}, {"RButton", -2},
            {"中键", -3}, {"鼠标中键", -3}, {"MButton", -3}, {"空格", 0x20}, {"回车", 0x0D}, {"Enter", 0x0D},
            {"侧键1", PointerAction.Side1}, {"XButton1", PointerAction.Side1}, {"后退键", PointerAction.Side1},
            {"侧键2", PointerAction.Side2}, {"XButton2", PointerAction.Side2}, {"前进键", PointerAction.Side2},
            {"滚轮上", PointerAction.WheelUp}, {"WheelUp", PointerAction.WheelUp},
            {"滚轮下", PointerAction.WheelDown}, {"WheelDown", PointerAction.WheelDown},
            {"滚轮左", PointerAction.WheelLeft}, {"WheelLeft", PointerAction.WheelLeft},
            {"滚轮右", PointerAction.WheelRight}, {"WheelRight", PointerAction.WheelRight},
            {"移动鼠标", PointerAction.Hover}, {"Hover", PointerAction.Hover},
            {"双击", PointerAction.DoubleLeft}, {"左键双击", PointerAction.DoubleLeft}, {"DoubleClick", PointerAction.DoubleLeft},
            {"右键双击", PointerAction.DoubleRight}, {"中键双击", PointerAction.DoubleMiddle},
            {"拖动", PointerAction.DragLeft}, {"左键拖动", PointerAction.DragLeft}, {"Drag", PointerAction.DragLeft},
            {"右键拖动", PointerAction.DragRight}, {"中键拖动", PointerAction.DragMiddle},
            {"退格", 8}, {"Esc", 0x1B}, {"Del", 0x2E}, {"加号", 0xBB}, {"减号", 0xBD},
            {"上", 0x26}, {"下", 0x28}, {"左", 0x25}, {"右", 0x27}, {"空白键", 0x20},
            {"PageUp", 0x21}, {"PgUp", 0x21}, {"PageDown", 0x22}, {"PgDn", 0x22},
            {"插入", 0x2D}, {"删除", 0x2E}, {"制表", 0x09}, {"退出", 0x1B},
            {"↑", 0x26}, {"↓", 0x28}, {"←", 0x25}, {"→", 0x27}
        };

        public readonly Step[] Steps;
        public readonly string Source;
        private readonly ActionSpan[] locations;
        private readonly SourceUnit[] units;
        private string canonical;
        public string Text { get { return canonical ?? (canonical = String.Join("；", Steps.Select(step => step.Line))); } }
        public bool CanHold { get { return Steps.Length == 1 && !Steps[0].HasWheel && !Steps[0].HasHover &&
            !Steps[0].HasDoubleClick && !Steps[0].Drop.HasValue && !Steps[0].IsWait &&
            Steps[0].TextInput == null && !Steps[0].Hold.HasValue; } }

        private struct Loop
        {
            public int Start, Times;
            public ActionSpan Opening;
        }

        private struct Part
        {
            public string Content;
            public ActionSpan Span;
        }

        private struct SourceUnit
        {
            public int First, End, StartOffset, EndOffset;
        }

        public ActionSequence(Step[] steps)
        {
            Steps = steps;
            Source = Text;
        }

        private ActionSequence(Step[] steps, string source, ActionSpan[] locations, SourceUnit[] units)
        {
            Steps = steps;
            Source = source;
            this.locations = locations;
            this.units = units;
        }

        public bool HasSourceLocations { get { return locations != null; } }

        public string Summary()
        {
            var step = Steps.First(item => !item.IsWait);
            var label = step.Chord;
            if (step.TextInput != null) return "输入文本";
            if (label.Length > 16)
            {
                var length = Char.IsHighSurrogate(label[14]) ? 14 : 15;
                return label.Substring(0, length) + "…";
            }
            return label.Length == 0 ? "未设置动作" : label;
        }

        internal ActionSpan Location(int index) { return locations[index]; }

        internal int Occurrences(int index)
        {
            return locations == null ? 1 : locations.Count(span => span.Start == locations[index].Start);
        }

        public static ActionSequence Parse(string text)
        {
            return Parse(text, true);
        }

        internal static ActionSequence ParseSteps(string text)
        {
            return Parse(text, false);
        }

        private static ActionSequence Parse(string text, bool requireInput)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new FormatException("输入一个连点键，或点击录制。");
            if (text.Length > MaxTextLength)
                throw new ActionSyntaxException(SpanAt(text, MaxTextLength, text.Length - MaxTextLength), "动作文本超过 4096 字。");
            var parts = SplitSteps(text);
            var capacity = Math.Min(parts.Count, MaxSteps);
            var result = new List<Step>(capacity);
            var spans = new List<ActionSpan>(capacity);
            var units = new List<SourceUnit>();
            var loops = new Stack<Loop>();
            var hasInput = false;
            for (var index = 0; index < parts.Count; index++)
            {
                var part = parts[index];
                var content = part.Content;
                try
                {
                    var loop = LoopBegin.Match(content);
                    if (loop.Success)
                    {
                        int count;
                        if (loops.Count >= 4 || !Int32.TryParse(loop.Groups[1].Value, out count) || count < 1 || count > MaxSteps)
                            throw new FormatException("重复块最多嵌套四层，次数为 1–64。");
                        loops.Push(new Loop { Start = result.Count, Times = count, Opening = part.Span });
                        continue;
                    }
                    if (content == "}")
                    {
                        if (loops.Count == 0) throw new FormatException("找不到配对的重复块。");
                        var range = loops.Pop();
                        var count = result.Count - range.Start;
                        var total = result.Count + count * (range.Times - 1);
                        if (count == 0 || total > MaxSteps)
                            throw new FormatException("重复块需要动作，展开后最多保留 64 项。");
                        if (range.Times > 1)
                        {
                            if (result.Capacity < total) result.Capacity = total;
                            if (spans.Capacity < total) spans.Capacity = total;
                            var originalEnd = result.Count;
                            for (var repeat = 1; repeat < range.Times; repeat++)
                            {
                                for (var member = range.Start; member < originalEnd; member++)
                                {
                                    result.Add(result[member]);
                                    spans.Add(spans[member]);
                                }
                            }
                        }
                        if (loops.Count == 0) units.Add(new SourceUnit { First = range.Start, End = result.Count,
                            StartOffset = range.Opening.Start, EndOffset = part.Span.End });
                        continue;
                    }
                    if (result.Count == MaxSteps) throw new FormatException("一次最多保留 64 个动作与等待。");
                    var repeats = ReadRepeats(ref content, MaxSteps - result.Count);
                    var step = ReadStep(content);
                    var core = new ActionSpan(part.Span.Start, content.Length, part.Span.Line, part.Span.Column);
                    var first = result.Count;
                    for (var copy = 0; copy < repeats; copy++) { result.Add(step); spans.Add(core); }
                    if (loops.Count == 0) units.Add(new SourceUnit { First = first, End = result.Count,
                        StartOffset = part.Span.Start, EndOffset = part.Span.End });
                    hasInput |= !step.IsWait;
                }
                catch (FormatException error) { throw new ActionSyntaxException(part.Span, error.Message); }
            }
            if (loops.Count != 0) throw new ActionSyntaxException(loops.Peek().Opening, "重复块缺少结束的右花括号。");
            if (result.Count == 0 || requireInput && !hasInput) throw new FormatException("至少添加一个键盘或鼠标动作。");
            return new ActionSequence(result.ToArray(), text, spans.ToArray(), units.ToArray());
        }

        private static Step ReadStep(string content)
        {
            var wait = content.StartsWith("等待", StringComparison.Ordinal) ||
                content.StartsWith("wait ", StringComparison.OrdinalIgnoreCase);
            if (wait) content = content.Substring(content[0] == '等' ? 2 : 5).TrimStart();
            var delay = ReadDelay(ref content);
            if (content.StartsWith("输入 ", StringComparison.Ordinal) || content.StartsWith("text ", StringComparison.OrdinalIgnoreCase))
                return new Step(delay, EmptyInputs, textInput: ReadText(content));
            if (wait)
            {
                if (delay == 0 || content.Length != 0) throw new FormatException("请写成「等待 250ms」。");
                return new Step(delay, EmptyInputs);
            }
            var wheel = ReadWheel(ref content);
            var hold = ReadHold(ref content);
            var dragTime = ReadDragTime(ref content);
            var drop = ReadDrop(ref content);
            var anchor = ReadAnchor(ref content);
            var keys = content.IndexOf('+') < 0 ? new[] { Lookup(content) } :
                content.Split('+').Select(Lookup).Distinct().OrderBy(ModifierOrder).ToArray();
            if (keys.Length > MaxInputs || keys.Count(key => key < 0) > 1)
                throw new FormatException("组合动作最多 8 个键，并可包含一个鼠标动作。");
            if (anchor.HasValue && !keys.Any(key => key < 0))
                throw new FormatException("动作坐标只适用于鼠标或滚轮。");
            if (hold.HasValue && keys.All(PointerAction.IsPulse))
                throw new FormatException("滚轮和鼠标移动立即发送，可以在下一步添加等待。");
            if (keys.Any(PointerAction.IsDoubleClick) && (hold.HasValue || keys.Any(key => key > 0 && !IsModifier(key))))
                throw new FormatException("双击可搭配修饰键，使用双击动作自身的短间隔。");
            if (wheel.HasValue && !keys.Any(PointerAction.IsWheel))
                throw new FormatException("滚动格数只适用于滚轮动作。");
            var drag = keys.Any(PointerAction.IsDrag);
            if (drag && (!anchor.HasValue || !drop.HasValue || hold.HasValue || keys.Any(key => key > 0 && !IsModifier(key))))
                throw new FormatException("拖动需要起点和终点，可以搭配 Ctrl 等修饰键。");
            if (!drag && (drop.HasValue || dragTime.HasValue)) throw new FormatException("终点和耗时只用于拖动动作。");
            return new Step(delay, keys, hold, anchor, wheel ?? 1, drop, dragTime ?? 300);
        }

        private static List<Part> SplitSteps(string text)
        {
            var result = new List<Part>();
            var start = -1;
            var normalize = false;
            var quoted = false;
            var escaped = false;
            var openingQuote = 0;
            var line = 1;
            var lineStart = 0;
            var startLine = 1;
            var startColumn = 1;
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                var value = NormalizeSyntax(character);
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (character == '\\') escaped = true;
                    else if (character == '"') quoted = false;
                }
                else if (value == '/' && index + 1 < text.Length && text[index + 1] == '/')
                {
                    AddPart(result, text, ref start, index, startLine, startColumn, ref normalize);
                    while (index + 1 < text.Length && text[index + 1] != '\n' && text[index + 1] != '\r') index++;
                }
                else if (value == ';' || value == '\n' || value == '\r')
                    AddPart(result, text, ref start, index, startLine, startColumn, ref normalize);
                else if (value == '}')
                {
                    AddPart(result, text, ref start, index, startLine, startColumn, ref normalize);
                    result.Add(new Part { Content = "}", Span = new ActionSpan(index, 1, line, index - lineStart + 1) });
                }
                else if (start >= 0 || !Char.IsWhiteSpace(value))
                {
                    if (start < 0) { start = index; startLine = line; startColumn = index - lineStart + 1; }
                    normalize |= character != value;
                    if (value == '"') { quoted = true; openingQuote = index; }
                    if (value == '{') AddPart(result, text, ref start, index + 1, startLine, startColumn, ref normalize);
                }
                if (character == '\r' || character == '\n')
                {
                    if (character != '\n' || index == 0 || text[index - 1] != '\r') line++;
                    lineStart = index + 1;
                }
            }
            if (quoted) throw new ActionSyntaxException(SpanAt(text, openingQuote, 1), "输入文本缺少结束引号。");
            AddPart(result, text, ref start, text.Length, startLine, startColumn, ref normalize);
            return result;
        }

        private static void AddPart(List<Part> parts, string text, ref int start, int end, int line, int column, ref bool normalize)
        {
            if (start < 0) return;
            while (end > start && Char.IsWhiteSpace(text[end - 1])) end--;
            var length = end - start;
            var content = text.Substring(start, length);
            if (normalize) content = NormalizePart(content);
            parts.Add(new Part { Content = content, Span = new ActionSpan(start, length, line, column) });
            start = -1;
            normalize = false;
        }

        private static string NormalizePart(string text)
        {
            var buffer = text.ToCharArray();
            var quoted = false;
            for (var index = 0; index < buffer.Length; index++)
            {
                if (quoted && buffer[index] == '\\') { index++; continue; }
                if (buffer[index] == '"') quoted = !quoted;
                else if (!quoted) buffer[index] = NormalizeSyntax(buffer[index]);
            }
            return new string(buffer);
        }

        private static ActionSpan SpanAt(string text, int offset, int length)
        {
            var line = 1;
            var start = 0;
            for (var index = 0; index < offset; index++)
            {
                var value = text[index];
                if (value != '\n' && value != '\r') continue;
                if (value != '\n' || index == 0 || text[index - 1] != '\r') line++;
                start = index + 1;
            }
            return new ActionSpan(offset, length, line, offset - start + 1);
        }

        internal string ReplaceOccurrence(int index, Step step, bool shared)
        {
            if (Steps[index].Line == step.Line) return Source;
            if (locations != null && (shared || Occurrences(index) == 1))
            {
                var span = locations[index];
                return Source.Substring(0, span.Start) + step.Line + Source.Substring(span.End);
            }
            var edited = Steps.ToList();
            edited[index] = step;
            return Rewrite(edited);
        }

        internal string Rewrite(IList<Step> edited)
        {
            if (units == null) return String.Join(Environment.NewLine, edited.Select(step => step.Line));
            var prefix = 0;
            var shorter = Math.Min(Steps.Length, edited.Count);
            while (prefix < shorter && ReferenceEquals(Steps[prefix], edited[prefix])) prefix++;
            var suffix = 0;
            while (suffix < shorter - prefix &&
                ReferenceEquals(Steps[Steps.Length - suffix - 1], edited[edited.Count - suffix - 1])) suffix++;
            if (prefix == Steps.Length && prefix == edited.Count) return Source;

            var newline = Source.Contains("\r\n") ? "\r\n" : Source.Contains("\n") ? "\n" : Environment.NewLine;
            var first = Array.FindIndex(units, unit => prefix < unit.End);
            if (first < 0) return Source + newline + JoinSteps(edited, prefix, edited.Count, newline);
            var lastBeforeSuffix = Steps.Length - suffix;
            if (prefix == lastBeforeSuffix && units[first].First == prefix)
            {
                var at = units[first].StartOffset;
                var separator = newline + IndentAt(at);
                return Source.Substring(0, at) + JoinSteps(edited, prefix, edited.Count - suffix, separator) +
                    separator + Source.Substring(at);
            }
            var last = Array.FindIndex(units, unit => Math.Max(prefix, lastBeforeSuffix - 1) < unit.End);
            var start = units[first].StartOffset;
            var end = units[last].EndOffset;
            var replacement = JoinSteps(edited, units[first].First, edited.Count - (Steps.Length - units[last].End), newline + IndentAt(start));
            if (replacement.Length == 0 && end < Source.Length)
            {
                if (Source[end] == '\r') end++;
                if (end < Source.Length && Source[end] == '\n') end++;
            }
            return Source.Substring(0, start) + replacement + Source.Substring(end);
        }

        internal string WrapRepeat(int first, int count, int repetitions)
        {
            if (units == null) return null;
            var head = Array.FindIndex(units, unit => unit.First == first);
            var tail = Array.FindIndex(units, unit => unit.End == first + count);
            if (head < 0 || tail < head) return null;
            var start = units[head].StartOffset;
            var end = units[tail].EndOffset;
            var indent = IndentAt(start);
            var newline = Source.Contains("\r\n") ? "\r\n" : Source.Contains("\n") ? "\n" : Environment.NewLine;
            var snippet = Source.Substring(start, end - start);
            return Source.Substring(0, start) + "重复 " + repetitions + " 次 {" + newline + indent + "    " + snippet +
                newline + indent + "}" + Source.Substring(end);
        }

        internal string MoveWholeUnits(int[] indices, bool first)
        {
            if (units == null) return null;
            var selected = new HashSet<int>(indices);
            var moving = new List<int>();
            var remaining = new List<int>();
            for (var index = 0; index < units.Length; index++)
            {
                var unit = units[index];
                var count = Enumerable.Range(unit.First, unit.End - unit.First).Count(selected.Contains);
                if (count != 0 && count != unit.End - unit.First) return null;
                (count == 0 ? remaining : moving).Add(index);
            }
            var order = (first ? moving.Concat(remaining) : remaining.Concat(moving)).ToArray();
            if (order.SequenceEqual(Enumerable.Range(0, units.Length))) return Source;
            var result = new StringBuilder(Source.Substring(0, units[0].StartOffset));
            foreach (var index in order)
            {
                var start = units[index].StartOffset;
                var next = index + 1 < units.Length ? units[index + 1].StartOffset : Source.Length;
                result.Append(Source, start, next - start);
                if (result.Length != 0 && result[result.Length - 1] != '\n' && result[result.Length - 1] != '\r')
                    result.AppendLine();
            }
            return result.ToString();
        }

        private string IndentAt(int offset)
        {
            var start = offset;
            while (start > 0 && (Source[start - 1] == ' ' || Source[start - 1] == '\t')) start--;
            return start == 0 || Source[start - 1] == '\r' || Source[start - 1] == '\n' ? Source.Substring(start, offset - start) : "";
        }

        private static string JoinSteps(IList<Step> steps, int start, int end, string separator)
        {
            return String.Join(separator, steps.Skip(start).Take(end - start).Select(step => step.Line));
        }

        private static char NormalizeSyntax(char value)
        {
            if (value >= '０' && value <= '９') return (char)('0' + value - '０');
            switch (value)
            {
                case '＋': return '+';
                case '．': return '.';
                case '＠': return '@';
                case '％': return '%';
                case '，': return ',';
                case '［': return '[';
                case '］': return ']';
                case '｛': return '{';
                case '｝': return '}';
                case '；': return ';';
                default: return value;
            }
        }

        private static string ReadText(string content)
        {
            var literal = content.Substring(content[0] == '输' ? 3 : 5).Trim();
            if (literal.Length < 2 || literal[0] != '"' || literal[literal.Length - 1] != '"')
                throw new FormatException("文本请放在双引号中。");
            string value;
            try { value = new JavaScriptSerializer().Deserialize<string>(literal); }
            catch (ArgumentException) { throw new FormatException("文本引号或转义格式有误。"); }
            if (String.IsNullOrEmpty(value) || value.Length > 128 || value.IndexOf('\0') >= 0)
                throw new FormatException("每步文本需要 1–128 个字符。");
            for (var index = 0; index < value.Length; index++)
            {
                if (!Char.IsSurrogate(value[index])) continue;
                if (index + 1 == value.Length || !Char.IsSurrogatePair(value[index], value[index + 1]))
                    throw new FormatException("文本包含不完整的 Unicode 字符。");
                index++;
            }
            return value;
        }

        private static int ReadRepeats(ref string content, int room)
        {
            var match = RepeatSuffix.Match(content);
            if (!match.Success) return 1;
            int count;
            if (!Int32.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > room)
                throw new FormatException("重复次数至少为 1，展开后最多 64 项。");
            content = content.Substring(0, match.Index).TrimEnd();
            return count;
        }

        private static decimal? ReadHold(ref string content)
        {
            var match = HoldSuffix.Match(content);
            if (!match.Success) return null;
            var value = match.Groups[1].Value.Trim();
            var time = ReadDelay(ref value);
            if (time <= 0 || value.Length != 0) throw new FormatException("按住时间请写成「[按住 50ms]」。");
            content = content.Substring(0, match.Index).TrimEnd();
            return time;
        }

        private static int? ReadWheel(ref string content)
        {
            var match = ScrollSuffix.Match(content);
            if (!match.Success) return null;
            int count;
            if (!Int32.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > 273) throw new FormatException("滚动格数请输入 1–273。");
            content = content.Substring(0, match.Index).TrimEnd();
            return count;
        }

        private static decimal? ReadDragTime(ref string content)
        {
            var match = DragSuffix.Match(content);
            if (!match.Success) return null;
            var value = match.Groups[1].Value.Trim();
            var time = ReadDelay(ref value);
            if (time < 20 || value.Length != 0) throw new FormatException("拖动耗时请写成「[耗时 300ms]」，最短 20 ms。");
            content = content.Substring(0, match.Index).TrimEnd();
            return time;
        }

        private static StepAnchor? ReadDrop(ref string content)
        {
            var arrow = content.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0) return null;
            var end = content.Substring(arrow + 2).Trim();
            var drop = ReadAnchor(ref end);
            if (!drop.HasValue || end.Length != 0) throw new FormatException("拖动终点请写成「-> @75%,60%」。");
            content = content.Substring(0, arrow).TrimEnd();
            return drop;
        }

        private static StepAnchor? ReadAnchor(ref string content)
        {
            var marker = content.IndexOf('@');
            if (marker < 0) return null;
            var values = content.Substring(marker + 1).Split(',');
            decimal x, y;
            bool relativeX, relativeY;
            if (values.Length != 2 || !ReadCoordinate(values[0], out x, out relativeX) || !ReadCoordinate(values[1], out y, out relativeY))
                throw new FormatException("动作坐标可写成「@25%,50%」或「@100px,40px」。");
            content = content.Substring(0, marker).TrimEnd();
            return new StepAnchor(x, y, relativeX, relativeY);
        }

        private static bool ReadCoordinate(string text, out decimal result, out bool relative)
        {
            result = 0;
            text = text.Trim();
            relative = text.EndsWith("%", StringComparison.Ordinal);
            var suffix = relative ? 1 : text.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            if (suffix == 0 || !Decimal.TryParse(text.Substring(0, text.Length - suffix).TrimEnd(),
                relative ? NumberStyles.AllowDecimalPoint : NumberStyles.None, CultureInfo.InvariantCulture, out result)) return false;
            return result >= 0 && (relative ? result < 100 && Decimal.Round(result, RepeatTiming.Precision) == result : result <= 32767);
        }

        private static decimal ReadDelay(ref string content)
        {
            var match = DelayPrefix.Match(content);
            if (!match.Success) return 0;
            decimal delay;
            if (!Decimal.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out delay))
                throw new FormatException("无法读取等待时长。");
            var unit = match.Groups[2].Value;
            if (unit == "秒" || unit.Equals("s", StringComparison.OrdinalIgnoreCase))
            {
                if (delay > 60) throw new FormatException("每段等待最多 60 秒。");
                delay *= 1000;
            }
            if (delay > 60000 || Decimal.Round(delay, RepeatTiming.Precision) != delay)
                throw new FormatException("每段等待最多 60 秒，毫秒值最多保留三位小数。");
            content = content.Substring(match.Length).Trim();
            return delay;
        }
        private static int Lookup(string input)
        {
            var token = input.Trim();
            int vk;
            if (Names.TryGetValue(token, out vk)) return vk;
            if (token.Length == 1)
            {
                var letter = Char.ToUpperInvariant(token[0]);
                if ((letter >= 'A' && letter <= 'Z') || (letter >= '0' && letter <= '9')) return letter;
            }
            Key key;
            if (token.Length > 0 && !Char.IsDigit(token[0]) && token.All(Char.IsLetterOrDigit) &&
                Enum.TryParse(token, true, out key) &&
                Enum.IsDefined(typeof(Key), key) && (vk = KeyInterop.VirtualKeyFromKey(key)) > 0)
                return Normalize(vk);
            throw new FormatException("无法识别「" + token + "」。例如 Ctrl+K、左键或 Alt+F4。");
        }

        public static int Normalize(int vk)
        {
            if (vk == 0xA0 || vk == 0xA1) return 0x10;
            if (vk == 0xA2 || vk == 0xA3) return 0x11;
            if (vk == 0xA4 || vk == 0xA5) return 0x12;
            return vk == 0x5C ? 0x5B : vk;
        }

        private static int ModifierOrder(int key)
        {
            key = Normalize(key);
            if (key == 0x11) return 0;
            if (key == 0x10) return 1;
            if (key == 0x12) return 2;
            return key == 0x5B ? 3 : 4;
        }

        public static bool IsModifier(int key) { return ModifierOrder(key) < 4; }

        public static int[] Record(int key, ModifierKeys mods)
        {
            var keys = new List<int>(5);
            if ((mods & ModifierKeys.Control) != 0) keys.Add(0x11);
            if ((mods & ModifierKeys.Shift) != 0) keys.Add(0x10);
            if ((mods & ModifierKeys.Alt) != 0) keys.Add(0x12);
            if ((mods & ModifierKeys.Windows) != 0) keys.Add(0x5B);
            key = Normalize(key);
            if (!keys.Contains(key)) keys.Add(key);
            return keys.ToArray();
        }

        public static int ReadKey(KeyEventArgs args)
        {
            var key = args.Key == Key.System ? args.SystemKey : args.Key == Key.ImeProcessed ? args.ImeProcessedKey : args.Key;
            return Normalize(KeyInterop.VirtualKeyFromKey(key));
        }

        public static string Name(int key)
        {
            switch (key)
            {
                case -1: return "左键";
                case -2: return "右键";
                case -3: return "中键";
                case PointerAction.Side1: return "侧键1";
                case PointerAction.Side2: return "侧键2";
                case PointerAction.WheelUp: return "滚轮上";
                case PointerAction.WheelDown: return "滚轮下";
                case PointerAction.WheelLeft: return "滚轮左";
                case PointerAction.WheelRight: return "滚轮右";
                case PointerAction.Hover: return "移动鼠标";
                case PointerAction.DoubleLeft: return "左键双击";
                case PointerAction.DoubleRight: return "右键双击";
                case PointerAction.DoubleMiddle: return "中键双击";
                case PointerAction.DragLeft: return "左键拖动";
                case PointerAction.DragRight: return "右键拖动";
                case PointerAction.DragMiddle: return "中键拖动";
                case 0x10: return "Shift";
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x5B: return "Win";
                case 0xA0: return "左Shift";
                case 0xA1: return "右Shift";
                case 0xA2: return "左Ctrl";
                case 0xA3: return "右Ctrl";
                case 0xA4: return "左Alt";
                case 0xA5: return "右Alt";
                case 0x5C: return "右Win";
                case 0x20: return "空格";
                case 0x0D: return "回车";
                case 0xBB: return "加号";
                case 0xBD: return "减号";
            }
            if ((key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9')) return ((char)key).ToString(CultureInfo.InvariantCulture);
            return KeyInterop.KeyFromVirtualKey(key).ToString();
        }
    }

    internal struct StepAnchor : IEquatable<StepAnchor>
    {
        public readonly decimal X, Y;
        public readonly bool RelativeX, RelativeY;
        public StepAnchor(decimal x, decimal y, bool relativeX, bool relativeY) { X = x; Y = y; RelativeX = relativeX; RelativeY = relativeY; }
        public string Text { get { return "@" + RepeatTiming.Format(X) + (RelativeX ? "%" : "px") + "," +
            RepeatTiming.Format(Y) + (RelativeY ? "%" : "px"); } }
        public bool Equals(StepAnchor other) { return X == other.X && Y == other.Y && RelativeX == other.RelativeX && RelativeY == other.RelativeY; }
        public override bool Equals(object other) { return other is StepAnchor && Equals((StepAnchor)other); }
        public override int GetHashCode() { return unchecked((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 4 +
            (RelativeX ? 1 : 0) + (RelativeY ? 2 : 0)); }
    }

    internal static class PointerAction
    {
        public const int Side1 = -4, Side2 = -5, WheelUp = -6, WheelDown = -7, WheelLeft = -8, WheelRight = -9;
        public const int Hover = -10, DoubleLeft = -11, DoubleRight = -12, DoubleMiddle = -13;
        public const int DragLeft = -14, DragRight = -15, DragMiddle = -16;

        public static bool IsWheel(int key) { return key <= WheelUp && key >= WheelRight; }
        public static bool IsPulse(int key) { return key == Hover || IsWheel(key); }
        public static bool IsDoubleClick(int key) { return key <= DoubleLeft && key >= DoubleMiddle; }
        public static bool IsDrag(int key) { return key <= DragLeft && key >= DragMiddle; }
        public static int PhysicalButton(int key) { return IsDoubleClick(key) ? key + 10 : IsDrag(key) ? key + 13 : key; }

        public static int Button(MouseButton button)
        {
            switch (button)
            {
                case MouseButton.Left: return -1;
                case MouseButton.Right: return -2;
                case MouseButton.Middle: return -3;
                case MouseButton.XButton1: return Side1;
                case MouseButton.XButton2: return Side2;
                default: return 0;
            }
        }

        public static int Wheel(int delta, bool horizontal = false)
        {
            if (delta == 0) return 0;
            if (horizontal) return delta > 0 ? WheelRight : WheelLeft;
            return delta > 0 ? WheelUp : WheelDown;
        }
    }
}
