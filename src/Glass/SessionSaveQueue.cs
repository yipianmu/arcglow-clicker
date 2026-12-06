using System;
using System.IO;
using System.Threading;

namespace GlassClicker
{
    internal sealed class SessionSaveQueue
    {
        private readonly string path;
        private readonly object queue = new object();
        private readonly object output = new object();
        private readonly Action<long, Exception> report;
        private SavedLayout pending;
        private long generation;
        private bool processing;

        public SessionSaveQueue(string path, Action<long, Exception> report)
        {
            this.path = path;
            this.report = report;
        }

        public void Enqueue(SavedLayout layout)
        {
            lock (queue)
            {
                pending = layout;
                generation++;
                if (processing) return;
                processing = true;
                ThreadPool.QueueUserWorkItem(Process);
            }
        }

        public bool IsLatest(long value)
        {
            lock (queue) return value == generation;
        }

        public void WriteNow(SavedLayout layout)
        {
            long version;
            lock (queue)
            {
                pending = null;
                version = ++generation;
            }
            lock (output)
            {
                if (IsLatest(version)) Write(layout);
            }
        }

        private void Process(object unused)
        {
            while (true)
            {
                SavedLayout next;
                long version;
                lock (queue)
                {
                    next = pending;
                    pending = null;
                    if (next == null)
                    {
                        processing = false;
                        return;
                    }
                    version = generation;
                }
                Exception error = null;
                lock (output)
                {
                    if (!IsLatest(version)) continue;
                    try { Write(next); }
                    catch (Exception failure)
                    {
                        if (!LayoutFile.IsConfigProblem(failure)) throw;
                        error = failure;
                    }
                }
                if (IsLatest(version) && report != null) report(version, error);
            }
        }

        private void Write(SavedLayout layout)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            LayoutFile.WriteSession(path, layout);
        }
    }
}
