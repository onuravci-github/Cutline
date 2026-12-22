using System.Runtime.InteropServices;

namespace VideoEditor;

/// <summary>
/// Plays 16-bit stereo sound at 48 kHz through macOS's Audio Queue. Replaces the winmm calls of the Windows player: FFPlayer fills a free
/// buffer, starts, pauses and asks how much has been heard (that is the preview's clock).
/// Without a sound device (or on another system, for development) a silent device with a real clock takes its place.
/// </summary>
public abstract class AudioDevice : IDisposable
{
    public const int Rate = 48000, Bpf = 4;
    public static AudioDevice Open(int buffers, int bytes)
    {
        if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("CUTLINE_SILENT") != "1")
            try { return new QueueDevice(buffers, (n, done) => new SystemQueue(n, bytes, done)); } catch (Exception e) { App.LogError(e); }
        return new SilentDevice(buffers);
    }

    /// <summary>Index of a buffer that can be filled, or -1.</summary>
    public abstract int FreeBuffer();
    public abstract bool AllFree { get; }
    public abstract bool Write(int buffer, byte[] data, int count);
    public abstract void Resume();
    public abstract void Pause();
    /// <summary>Seconds of sound that have been played.</summary>
    public abstract double Played { get; }
    public abstract void Dispose();

    // ================================================================ silent device
    /// <summary>Also takes over when the sound output can't be started (no device): with the seconds that are already waiting.</summary>
    sealed class SilentDevice(int n) : AudioDevice
    {
        readonly double[] _end = new double[n];   // when each buffer has been "played"
        double _queued, _gap;   // _gap: time in which nothing was ready
        readonly System.Diagnostics.Stopwatch _sw = new();
        public override double Played { get { lock (_end) return Math.Min(_sw.Elapsed.TotalSeconds - _gap, _queued); } }
        public override int FreeBuffer() { double p = Played; lock (_end) return Array.FindIndex(_end, e => e <= p + 1e-9); }
        public override bool AllFree { get { double p = Played; lock (_end) return _end.All(e => e <= p + 1e-9); } }
        public override bool Write(int b, byte[] data, int count) { lock (_end) { _gap = Math.Max(_gap, _sw.Elapsed.TotalSeconds - _queued); _queued += count / (double)(Rate * Bpf); _end[b] = _queued; } return true; }
        public override void Resume() => _sw.Start();
        public override void Pause() => _sw.Stop();
        public override void Dispose() => _sw.Stop();
    }

    // ================================================================ playing through a queue of the system
    /// <summary>One running queue of the system. Raw: seconds since its start, or -1 while not known. done: a buffer has been used up (any thread, takes no lock).</summary>
    internal interface IQueue : IDisposable
    {
        bool Enqueue(int buffer, byte[] data, int from, int count);
        int Start();
        double Raw();
    }

    /// <summary>
    /// The clock of a macOS queue runs on while the queue is paused (measured on a real Mac), and a paused queue may play a little further. So a
    /// pause ends the queue: the sound stops at once and the position is fixed. Playing on makes a new queue with the sound from exactly there.
    /// </summary>
    internal sealed class QueueDevice : AudioDevice
    {
        sealed class Chunk { public byte[] Data; public double A, B; public volatile bool Done; }   // A, B: seconds of sound handed over before and after it
        sealed class Session { public IQueue Q; public Chunk[] In; public bool Started; }

        readonly int _n;
        readonly Func<int, Action<int>, IQueue> _open;
        readonly object _lk = new();
        readonly List<Chunk> _ch = new();   // not heard to the end yet, in order
        Session _s;                         // null: paused
        double _queued, _last, _base, _gap; // seconds: handed over, last known position, position at the queue's start, silence because nothing was ready
        SilentDevice _silent;
        bool _closed;

        public QueueDevice(int n, Func<int, Action<int>, IQueue> open) { _n = n; _open = open; _s = Open(); }

        Session Open()
        {
            var s = new Session { In = new Chunk[_n + 2] };
            s.Q = _open(s.In.Length, i => { if (Volatile.Read(ref s.In[i]) is { } c) { c.Done = true; Volatile.Write(ref s.In[i], null); } });
            return s;
        }
        static bool Put(Session s, Chunk c, int from)
        {
            int i = Array.FindIndex(s.In, x => x == null);
            if (i < 0) return false;
            s.In[i] = c;
            if (s.Q.Enqueue(i, c.Data, from, c.Data.Length - from)) return true;
            s.In[i] = null; return false;
        }

        public override int FreeBuffer()
        {
            lock (_lk)
            {
                if (_silent != null) return _silent.FreeBuffer();
                double p = Played; _ch.RemoveAll(c => c.Done && c.B <= p);
                return _ch.Count(c => !c.Done) < _n ? 0 : -1;
            }
        }
        public override bool AllFree { get { lock (_lk) return _silent?.AllFree ?? _ch.All(c => c.Done); } }

        public override bool Write(int buffer, byte[] data, int count)
        {
            lock (_lk)
            {
                if (_closed) return false;
                if (_silent != null) return _silent.Write(Math.Max(0, _silent.FreeBuffer()), data, count);
                // everything had been played before this came (slow disk, sleep): the system's clock ran on, the sound did not
                if (_s is { Started: true } && _ch.All(c => c.Done) && _s.Q.Raw() is var r && r > _queued - _base + _gap) _gap = r - (_queued - _base);
                var ch = new Chunk { Data = data[..count], A = _queued, B = _queued + count / (double)(Rate * Bpf) };
                if (_s != null && !Put(_s, ch, 0)) return false;
                _ch.Add(ch); _queued = ch.B; return true;
            }
        }

        public override void Resume()
        {
            lock (_lk)
            {
                if (_closed || _s is { Started: true }) return;
                if (_silent != null) { _silent.Resume(); return; }
                int e = -1;
                try
                {
                    if (_s == null)
                    {
                        _s = Open(); _base = _last; _gap = 0;
                        foreach (var c in _ch.Where(c => !c.Done)) Put(_s, c, From(c));
                    }
                    e = _s.Q.Start();
                }
                catch (Exception x) { VideoEditor.App.LogError(x); }
                if (e == 0) { _s.Started = true; return; }
                // no sound output: a silent one goes on with what is waiting
                VideoEditor.App.LogError(new InvalidOperationException("AudioQueueStart: " + e));
                Close(); _base = _last;
                var s = new SilentDevice(_n + 2);
                foreach (var c in _ch.Where(c => !c.Done)) s.Write(s.FreeBuffer(), null, c.Data.Length - From(c));
                s.Resume(); _silent = s;
            }
        }
        /// <summary>Where the part of a chunk begins that has not been heard yet (bytes).</summary>
        int From(Chunk c) => Math.Clamp((int)Math.Round((_last - c.A) * Rate) * Bpf, 0, c.Data.Length);

        /// <summary>Ends the queue. That is synchronous: no buffer is reported any more afterwards.</summary>
        void Close() { var s = _s; _s = null; s?.Q.Dispose(); }

        public override void Pause()
        {
            lock (_lk)
            {
                if (_silent != null) { _ = Played; _silent.Pause(); return; }
                if (_s is not { Started: true }) return;
                _last = Math.Floor(Played * Rate + 1e-6) / Rate;
                Close();
                // ending it reported all buffers as used up; what lies behind the position is still to be played
                foreach (var c in _ch) c.Done = c.B <= _last;
            }
        }

        public override double Played
        {
            get
            {
                lock (_lk)
                {
                    // not more than was handed over, like on Windows; never backwards
                    if (_silent != null) _last = Math.Max(_last, _base + _silent.Played);
                    else if (_s is { Started: true } && _s.Q.Raw() is var r and >= 0) _last = Math.Max(_last, Math.Min(_base + r - _gap, _queued));
                    return _last;
                }
            }
        }

        public override void Dispose() { lock (_lk) { _closed = true; Close(); _silent?.Dispose(); } }
    }

    // ================================================================ macOS Audio Queue Services (AudioToolbox)
    sealed unsafe class SystemQueue : IQueue
    {
        const string AT = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";

        [StructLayout(LayoutKind.Sequential)]
        struct StreamDesc { public double Rate; public uint Format, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct QBuffer { public uint Capacity; public IntPtr Data; public uint Size; public IntPtr User; public uint PdCapacity; public IntPtr Pd; public uint PdCount; }
        [StructLayout(LayoutKind.Sequential)]
        struct TimeStamp { public double SampleTime; public ulong HostTime; public double RateScalar; public ulong WordClock; public fixed byte Smpte[24]; public uint Flags, Reserved; }

        [DllImport(AT)] static extern int AudioQueueNewOutput(StreamDesc* f, delegate* unmanaged<IntPtr, IntPtr, QBuffer*, void> cb, IntPtr user, IntPtr runLoop, IntPtr mode, uint flags, out IntPtr q);
        [DllImport(AT)] static extern int AudioQueueAllocateBuffer(IntPtr q, uint size, out IntPtr buf);
        [DllImport(AT)] static extern int AudioQueueEnqueueBuffer(IntPtr q, IntPtr buf, uint n, IntPtr desc);
        [DllImport(AT)] static extern int AudioQueueStart(IntPtr q, IntPtr when);
        [DllImport(AT)] static extern int AudioQueueDispose(IntPtr q, byte immediate);
        [DllImport(AT)] static extern int AudioQueueGetCurrentTime(IntPtr q, IntPtr timeline, TimeStamp* t, byte* discontinuity);

        IntPtr _q;
        readonly IntPtr[] _buf;
        readonly Action<int> _done;
        GCHandle _me;

        public SystemQueue(int n, int bytes, Action<int> done)
        {
            _buf = new IntPtr[n]; _done = done;
            // 'lpcm', signed integer | packed
            var d = new StreamDesc { Rate = Rate, Format = 0x6C70636D, Flags = 4 | 8, BytesPerPacket = Bpf, FramesPerPacket = 1, BytesPerFrame = Bpf, Channels = 2, Bits = 16 };
            _me = GCHandle.Alloc(this);
            int e = AudioQueueNewOutput(&d, &Done, GCHandle.ToIntPtr(_me), IntPtr.Zero, IntPtr.Zero, 0, out _q);
            if (e != 0) { _q = IntPtr.Zero; _me.Free(); throw new InvalidOperationException("AudioQueueNewOutput: " + e); }
            for (int i = 0; i < n; i++)
                if ((e = AudioQueueAllocateBuffer(_q, (uint)bytes, out _buf[i])) != 0) { Dispose(); throw new InvalidOperationException("AudioQueueAllocateBuffer: " + e); }
        }

        /// <summary>The system has finished with a buffer (called on one of its own threads).</summary>
        [UnmanagedCallersOnly]
        static void Done(IntPtr user, IntPtr q, QBuffer* b)
        {
            try { if (GCHandle.FromIntPtr(user).Target is SystemQueue d && Array.IndexOf(d._buf, (IntPtr)b) is >= 0 and var i) d._done(i); } catch { }
        }

        public bool Enqueue(int i, byte[] data, int from, int count)
        {
            var b = (QBuffer*)_buf[i];
            Marshal.Copy(data, from, b->Data, count);
            b->Size = (uint)count;
            return AudioQueueEnqueueBuffer(_q, _buf[i], 0, IntPtr.Zero) == 0;
        }
        public int Start() => AudioQueueStart(_q, IntPtr.Zero);

        /// <summary>Seconds on the queue's own clock (counted at the queue's rate), or -1: not known before the first sound.</summary>
        public double Raw()
        {
            TimeStamp t = default;
            return _q != IntPtr.Zero && AudioQueueGetCurrentTime(_q, IntPtr.Zero, &t, null) == 0 && (t.Flags & 1) != 0 && t.SampleTime > 0 ? t.SampleTime / Rate : -1;
        }

        public void Dispose()
        {
            var q = _q; _q = IntPtr.Zero;
            // immediately and synchronously: after this no callback comes any more
            if (q != IntPtr.Zero) AudioQueueDispose(q, 1);
            if (_me.IsAllocated) _me.Free();
        }
    }
}
