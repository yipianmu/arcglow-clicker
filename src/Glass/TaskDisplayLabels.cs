using System.Globalization;

namespace GlassClicker
{
    internal sealed class TaskDisplayLabels
    {
        private string keys, name, target, unavailable, phase;
        private long count;
        private bool showCounts, holding, paused;
        private string destination, rowName, editName;
        private string countText, countSuffix, orbitCount, detail, summary;

        internal void Update(string action, string taskName, string targetName, string unavailableStatus, string phaseText,
            RunState state, bool counts)
        {
            if (keys != action || name != taskName)
            {
                keys = action;
                name = taskName;
                rowName = null;
                editName = null;
                detail = null;
                summary = null;
            }
            if (target != targetName || unavailable != unavailableStatus)
            {
                target = targetName;
                unavailable = unavailableStatus;
                destination = null;
                countSuffix = null;
                editName = null;
                detail = null;
                summary = null;
            }

            var visibleCount = counts && !state.Holding ? state.Count : 0;
            var isPaused = state.Phase == RunPhase.Paused;
            if (count == visibleCount && phase == phaseText && showCounts == counts && holding == state.Holding && paused == isPaused)
                return;
            count = visibleCount;
            phase = phaseText;
            showCounts = counts;
            holding = state.Holding;
            paused = isPaused;
            countText = null;
            countSuffix = null;
            orbitCount = null;
            detail = null;
            summary = null;
        }

        private string RowName { get { return rowName ?? (rowName = name == null ? keys : name + " · " + keys); } }
        private string CountText { get { return countText ?? (countText = showCounts ? (holding ? "按住中" : count + " 次") : phase); } }
        private string CountSuffix { get { return countSuffix ?? (countSuffix = unavailable != null && !showCounts ? "" : " · " + CountText); } }

        internal string Destination { get { return destination ?? (destination = unavailable == null ? target : unavailable + " · " + target); } }
        internal string EditName { get { return editName ?? (editName = "编辑 " + RowName + " · " + Destination); } }
        internal string OrbitCount { get { return orbitCount ?? (orbitCount = " · " + (showCounts && !holding ? CompactCount(count) : CountText)); } }
        internal string Detail
        {
            get
            {
                return detail ?? (detail = (name == null ? "" : name + " · ") + Destination + CountSuffix +
                    (showCounts && paused ? " · " + phase : ""));
            }
        }
        internal string Summary
        {
            get
            {
                return summary ?? (summary = RowName + CountSuffix +
                    (showCounts && !holding && unavailable == null ? " · " + phase : ""));
            }
        }

        private static string CompactCount(long count)
        {
            if (count < 1000) return count.ToString(CultureInfo.InvariantCulture) + " 次";
            if (count >= 1000000000000L) return count.ToString("0.#e0", CultureInfo.InvariantCulture);
            var divisor = count >= 100000000L ? 100000000L : count >= 10000 ? 10000L : 1000L;
            var unit = divisor == 100000000L ? "亿" : divisor == 10000 ? "万" : "千";
            var value = (decimal)count / divisor;
            return value.ToString(value < 100 ? "0.#" : "0", CultureInfo.InvariantCulture) + unit;
        }
    }
}
