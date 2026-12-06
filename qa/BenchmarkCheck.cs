using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using GlassClicker;

internal static class BenchmarkCheck
{
    private const int Flush = 0x842A;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "sink")
        {
            Receive(args[1], Int32.Parse(args[2], CultureInfo.InvariantCulture));
            return 0;
        }
        var singleKey = args[0] == "decode-key";
        var decode = args[0] == "decode" || singleKey;
        var waitResources = args[0] == "wait-resources";
        var offset = decode || waitResources ? 1 : 0;
        var root = args[offset];
        Directory.CreateDirectory(root);
        try
        {
            var jobs = Int32.Parse(args[offset + 1], CultureInfo.InvariantCulture);
            var sample = Int32.Parse(args[offset + 2], CultureInfo.InvariantCulture);
            if (waitResources) MeasureWaitResources(root, jobs, sample);
            else if (decode) MeasureProfileReads(root, jobs, sample, singleKey ? "K" : "重复 12 次 { K；等待 12.5ms；J；左键 @15%,25% }");
            else Measure(root, jobs, sample);
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(root, "error.txt"), error.ToString());
            return 1;
        }
    }

    private static int MeasureImmediateWaits(int samples)
    {
        using (var cancellation = new CancellationTokenSource())
        using (var pause = new WaitFlag(false))
        using (var changes = new WaitFlag(false))
        using (var pacing = new WaitFlag(false))
        {
            var deadline = Stopwatch.GetTimestamp() - 1;
            var token = cancellation.Token;
            using (var warmup = new WaitClock(token, pause, changes, pacing, null)) warmup.Until(deadline);
            GC.KeepAlive(token.WaitHandle);
            var handles = ProcessHandles();
            var clocks = new WaitClock[samples];
            try
            {
                for (var index = 0; index < samples; index++)
                {
                    var clock = clocks[index] = new WaitClock(token, pause, changes, pacing, null);
                    if (!clock.Until(deadline)) throw new InvalidOperationException("An immediate deadline was interrupted.");
                }
                return ProcessHandles() - handles;
            }
            finally
            {
                foreach (var clock in clocks) if (clock != null) clock.Dispose();
            }
        }
    }

    private static void MeasureWaitResources(string folder, int jobs, int sampleMs)
    {
        const int samples = 128;
        var immediate = MeasureImmediateWaits(samples);
        var idFile = Path.Combine(folder, "handles.txt");
        var output = Path.Combine(folder, "receipt.txt");
        var foreground = typeof(GlassClicker.Windows).GetField("foregroundWindow", BindingFlags.Static | BindingFlags.NonPublic);
        var original = foreground.GetValue(null);
        foreground.SetValue(null, (Func<IntPtr>)(() => IntPtr.Zero));
        var workers = new List<RepeatWorker>();
        using (var sink = StartSink(folder, jobs))
        {
            try
            {
                Wait(() => File.Exists(idFile), "Waiting benchmark receiver failed to open.");
                var windows = File.ReadAllLines(idFile).Select(value => new IntPtr(Int64.Parse(value))).ToArray();
                var targets = windows.Select(window => TargetBinding.Create(window)).ToArray();
                var sequence = ActionSequence.Parse("K");
                Func<TargetBinding, RepeatWorker> start = target =>
                {
                    var worker = new RepeatWorker();
                    if (!worker.Start(target, sequence, 10, 0, 0, Stopwatch.GetTimestamp(),
                        foregroundOnly: true, foregroundNotifications: true))
                        throw new InvalidOperationException("Failed to start the waiting benchmark job.");
                    return worker;
                };
                var warmup = start(targets[0]);
                workers.Add(warmup);
                Wait(() => warmup.State.Phase == RunPhase.Waiting, "The warmup job never reached its foreground wait.");
                Thread.Sleep(90);
                warmup.Stop();
                warmup.WaitForStop(600);
                if (warmup.State.HasSession) throw new TimeoutException("The waiting warmup did not stop.");
                workers.Clear();
                var initialHandles = ProcessHandles();
                foreach (var target in targets) workers.Add(start(target));
                Wait(() => workers.All(worker => worker.State.Phase == RunPhase.Waiting), "A job never reached its foreground wait.");
                Thread.Sleep(sampleMs);
                var waiting = ProcessHandles() - initialHandles;
                var probes = workers.Sum(worker => worker.LatestDiagnostics().Background);
                foreach (var worker in workers) worker.Stop();
                foreach (var worker in workers) worker.WaitForStop(600);
                if (workers.Any(worker => worker.State.HasSession)) throw new TimeoutException("A foreground wait did not stop.");
                if (!PostMessage(windows[0], Flush, IntPtr.Zero, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Wait(() => File.Exists(output), "Waiting benchmark receiver did not confirm the packets.");
                var receipt = File.ReadAllLines(output);
                if (receipt.Length != jobs || receipt.Any(line => line.Trim() != "0"))
                    throw new InvalidOperationException("A foreground wait leaked native input.");
                File.WriteAllLines(Path.Combine(folder, "metrics.csv"), new[] {
                    "jobs,sample_ms,immediate_samples,immediate_handles,waiting_handles,foreground_checks,native_packets",
                    String.Join(",", new[] { (long)jobs, sampleMs, samples, immediate, waiting, probes, 0 }) });
            }
            finally
            {
                foreach (var worker in workers) worker.Stop();
                foreach (var worker in workers) worker.WaitForStop(600);
                foreground.SetValue(null, original);
                StopSink(sink);
            }
        }
    }

    private static int ProcessHandles()
    {
        int handles;
        if (!GetProcessHandleCount(new IntPtr(-1), out handles))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return handles;
    }

    private static Process StartSink(string folder, int jobs)
    {
        return Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "sink \"" + folder + "\" " + jobs) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
    }

    private static void StopSink(Process sink)
    {
        if (sink.WaitForExit(750)) return;
        try { sink.Kill(); }
        catch (System.ComponentModel.Win32Exception)
        {
            if (!sink.WaitForExit(1000)) throw;
        }
        if (!sink.WaitForExit(2000)) throw new TimeoutException("Benchmark receiver did not exit.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessHandleCount(IntPtr process, out int handles);

    private static void MeasureProfileReads(string folder, int jobs, int iterations, string sequence)
    {
        var file = Path.Combine(folder, "profile.clicker.json");
        var saved = new SavedLayout { Version = 1, Shortcut = "F10", Jobs = Enumerable.Range(0, jobs)
            .Select(index => new SavedJob { Color = index, Interval = 60, Count = 6, Action = sequence }).ToList() };
        LayoutFile.Write(file, saved);
        for (var warmup = 0; warmup < 12; warmup++) LayoutFile.Read(file);
        AppDomain.MonitoringIsEnabled = true;
        using (var process = Process.GetCurrentProcess())
        {
            var initialCpu = process.TotalProcessorTime.TotalMilliseconds;
            var initialBytes = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            var timer = Stopwatch.StartNew();
            for (var sample = 0; sample < iterations; sample++)
                if (LayoutFile.Read(file).Jobs.Count != jobs) throw new InvalidOperationException("A decoded profile omitted a job.");
            var elapsed = timer.Elapsed.TotalMilliseconds;
            var allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - initialBytes;
            process.Refresh();
            var cpu = process.TotalProcessorTime.TotalMilliseconds - initialCpu;
            File.WriteAllLines(Path.Combine(folder, "metrics.csv"), new[] {
                "jobs,iterations,elapsed_ms,cpu_ms,allocated_bytes",
                String.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F3},{3:F3},{4}", jobs, iterations, elapsed, cpu, allocated)
            });
        }
    }

    private static void Measure(string folder, int jobs, int sampleMs)
    {
        const double interval = 10;
        var idFile = Path.Combine(folder, "handles.txt");
        var output = Path.Combine(folder, "receipt.txt");
        AppDomain.MonitoringIsEnabled = true;
        using (var sink = StartSink(folder, jobs))
        using (var process = Process.GetCurrentProcess())
        {
            try
            {
                Wait(() => File.Exists(idFile), "Benchmark receiver failed to open.");
                var windows = File.ReadAllLines(idFile).Select(row => new IntPtr(Int64.Parse(row))).ToArray();
                var workers = new RepeatWorker[jobs];
                var sequence = ActionSequence.Parse("K");
                var start = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10;
                for (var index = 0; index < jobs; index++)
                {
                    var target = TargetBinding.Create(windows[index]);
                    var worker = new RepeatWorker();
                    if (!worker.Start(target, sequence, interval, 0, 0, start))
                        throw new InvalidOperationException("Failed to start benchmark job " + index);
                    workers[index] = worker;
                }

                Thread.Sleep(900);
                var initial = workers.Select(worker => worker.State.Count).ToArray();
                process.Refresh();
                var firstCpu = process.TotalProcessorTime.TotalMilliseconds;
                var firstAllocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                var firstCollection = GC.CollectionCount(0);
                var first = Stopwatch.GetTimestamp();
                Thread.Sleep(sampleMs);
                var last = Stopwatch.GetTimestamp();
                var cycles = workers.Select((worker, index) => worker.State.Count - initial[index]).ToArray();
                process.Refresh();
                var cpu = process.TotalProcessorTime.TotalMilliseconds - firstCpu;
                var allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - firstAllocated;
                var collections = GC.CollectionCount(0) - firstCollection;
                foreach (var worker in workers) worker.Stop();
                foreach (var worker in workers) worker.WaitForStop(600);
                Thread.Sleep(50);
                if (!PostMessage(windows[0], Flush, IntPtr.Zero, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Wait(() => File.Exists(output), "Benchmark receiver failed to write a complete receipt.");

                var gaps = new List<double>();
                long downs = 0, ups = 0;
                var series = File.ReadAllLines(output);
                if (series.Length != jobs) throw new InvalidOperationException("The receiver receipt omitted a window.");
                foreach (var line in series)
                {
                    var fields = line.Split(' ').Select(value => Int64.Parse(value)).ToArray();
                    ups += fields[0];
                    downs += fields.Length - 1;
                    var previous = 0L;
                    for (var index = 1; index < fields.Length; index++)
                    {
                        var timestamp = fields[index];
                        if (timestamp < first || timestamp > last) continue;
                        if (previous != 0) gaps.Add(Milliseconds(timestamp - previous));
                        previous = timestamp;
                    }
                }
                if (cycles.Any(count => count < sampleMs / interval * .8) || gaps.Count == 0 || downs != ups)
                    throw new InvalidOperationException("The actual receiver missed cadence or key releases.");
                gaps.Sort();
                var probes = File.ReadAllLines(Path.Combine(folder, "probes.txt")).Select(line =>
                    line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(value => Int64.Parse(value, CultureInfo.InvariantCulture)).Where(tick => tick >= start).ToArray()).ToArray();
                if (probes.Length != jobs || probes.Any(line => line.Length < 2))
                    throw new InvalidOperationException("The receiver could not observe the first renewals of all jobs.");
                var renewals = probes.Select(line => line[1]).OrderBy(tick => tick).ToArray();
                var peak = 0;
                var bucket = WaitClock.Ticks(20);
                for (int left = 0, right = 0; right < renewals.Length; right++)
                {
                    while (renewals[right] - renewals[left] > bucket) left++;
                    peak = Math.Max(peak, right - left + 1);
                }
                var elapsed = Milliseconds(last - first);
                var cells = new object[] { jobs, interval, elapsed, cpu, allocated, cycles.Sum(), cycles.Min(), cycles.Max(),
                    collections, downs, ups, gaps[gaps.Count / 2], gaps[(int)(gaps.Count * .95)],
                    probes.Sum(line => line.Count(tick => tick >= first && tick <= last)),
                    Milliseconds(renewals[renewals.Length - 1] - renewals[0]), peak };
                File.WriteAllLines(Path.Combine(folder, "metrics.csv"), new[] {
                    "jobs,interval_ms,sample_ms,cpu_ms,allocated_bytes,cycles,min_cycles,max_cycles,gen0,downs,ups,p50_gap_ms,p95_gap_ms,probes,first_renewal_span_ms,first_renewal_peak_20ms",
                    String.Join(",", cells.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))) });
            }
            finally
            {
                StopSink(sink);
            }
        }
    }

    private static double Milliseconds(long ticks) { return ticks * (1000.0 / Stopwatch.Frequency); }

    private static void Wait(Func<bool> check, string error)
    {
        var watch = Stopwatch.StartNew();
        while (!check())
        {
            if (watch.ElapsedMilliseconds > 5000) throw new InvalidOperationException(error);
            Thread.Sleep(20);
        }
    }

    private static void Receive(string folder, int count)
    {
        var windows = new Sink[count];
        Action flush = () =>
        {
            var receipt = Path.Combine(folder, "receipt.txt");
            File.WriteAllLines(Path.Combine(folder, "probes.txt"), windows.Select(window => window.SerializeProbes()));
            File.WriteAllLines(receipt + ".tmp", windows.Select(window => window.Serialize()));
            File.Move(receipt + ".tmp", receipt);
            Application.ExitThread();
        };
        for (var index = 0; index < count; index++)
        {
            windows[index] = new Sink(index, flush);
            windows[index].Show();
        }
        var ids = Path.Combine(folder, "handles.txt");
        File.WriteAllLines(ids + ".tmp", windows.Select(window => window.Handle.ToInt64().ToString(CultureInfo.InvariantCulture)));
        File.Move(ids + ".tmp", ids);
        Application.Run();
        foreach (var window in windows) window.Dispose();
    }

    private sealed class Sink : Form
    {
        private readonly Action flush;
        private readonly List<long> stamps = new List<long>(1400);
        private readonly List<long> probes = new List<long>(48);
        private long releases;
        protected override bool ShowWithoutActivation { get { return true; } }

        public Sink(int index, Action flush)
        {
            this.flush = flush;
            Text = "ArcGlow benchmark receiver " + index;
            StartPosition = FormStartPosition.Manual;
            SetBounds(10 + index * 24, 30 + index * 14, 190, 110);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Flush) { flush(); return; }
            if (message.Msg == 0) probes.Add(Stopwatch.GetTimestamp());
            if (message.Msg == 0x100) stamps.Add(Stopwatch.GetTimestamp());
            if (message.Msg == 0x101) releases++;
            base.WndProc(ref message);
        }

        public string Serialize()
        {
            return releases.ToString(CultureInfo.InvariantCulture) + " " +
                String.Join(" ", stamps.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }

        public string SerializeProbes()
        {
            return String.Join(" ", probes.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr key, IntPtr value);
}
