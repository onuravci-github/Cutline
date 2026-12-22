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
            try { return new QueueDevice(buffers, bytes); } catch (Exception e) { App.LogError(e); }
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

    // ================================================================ macOS Audio Queue Services (AudioToolbox)
    sealed unsafe class QueueDevice : AudioDevice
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
        [DllImport(AT)] static extern int AudioQueuePause(IntPtr q);
        [DllImport(AT)] static extern int AudioQueueDispose(IntPtr q, byte immediate);
        [DllImport(AT)] static extern int AudioQueueGetCurrentTime(IntPtr q, IntPtr timeline, TimeStamp* t, byte* discontinuity);

        IntPtr _q;
        readonly IntPtr[] _buf;
        readonly int[] _free;
        GCHandle _me;
        readonly object _lk = new();
        bool _started;
        double _last, _queued, _gap;     // seconds: last known position, handed over so far, silence because nothing was ready
        readonly double[] _secs; readonly long[] _order; long _n;
        AudioDevice _silent;

        public QueueDevice(int n, int bytes)
        {
            _buf = new IntPtr[n]; _free = new int[n]; _secs = new double[n]; _order = new long[n];
            Array.Fill(_free, 1);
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
            try
            {
                if (GCHandle.FromIntPtr(user).Target is not QueueDevice d) return;
                int i = Array.IndexOf(d._buf, (IntPtr)b);
                if (i >= 0) Volatile.Write(ref d._free[i], 1);
            }
            catch { }
        }

        public override int FreeBuffer() { if (_silent is { } s) return s.FreeBuffer(); for (int i = 0; i < _free.Length; i++) if (Volatile.Read(ref _free[i]) == 1) return i; return -1; }
        public override bool AllFree { get { if (_silent is { } s) return s.AllFree; for (int i = 0; i < _free.Length; i++) if (Volatile.Read(ref _free[i]) == 0) return false; return true; } }

        public override bool Write(int i, byte[] data, int count)
        {
            lock (_lk)
            {
                if (_silent != null) return _silent.Write(i, data, count);
                if (_q == IntPtr.Zero) return false;
                // everything had been played before this came (slow disk, sleep): the system's clock ran on, the sound did not
                if (_started && AllFree && Raw() is var r && r > _queued + _gap) _gap = r - _queued;
                double secs = count / (double)(Rate * Bpf);
                var b = (QBuffer*)_buf[i];
                Marshal.Copy(data, 0, b->Data, count);
                b->Size = (uint)count;
                Volatile.Write(ref _free[i], 0);
                if (AudioQueueEnqueueBuffer(_q, _buf[i], 0, IntPtr.Zero) == 0) { _queued += secs; _secs[i] = secs; _order[i] = ++_n; return true; }
                Volatile.Write(ref _free[i], 1);
                return false;
            }
        }
        public override void Resume()
        {
            lock (_lk)
            {
                if (_silent != null) { _silent.Resume(); return; }
                if (_q == IntPtr.Zero) return;
                int e = AudioQueueStart(_q, IntPtr.Zero);
                if (e == 0) { _started = true; return; }
                VideoEditor.App.LogError(new InvalidOperationException("AudioQueueStart: " + e));
                if (_started) return;
                var s = new SilentDevice(_buf.Length);
                foreach (int i in Enumerable.Range(0, _buf.Length).Where(i => Volatile.Read(ref _free[i]) == 0).OrderBy(i => _order[i])) s.Write(i, null, (int)Math.Round(_secs[i] * Rate) * Bpf);
                s.Resume(); _silent = s;
            }
        }
        public override void Pause() { lock (_lk) if (_silent != null) _silent.Pause(); else if (_q != IntPtr.Zero) { _ = Played; AudioQueuePause(_q); } }

        public override double Played
        {
            get
            {
                lock (_lk)
                {
                    if (_silent != null) return _silent.Played;
                    // not more than was handed over, like on Windows; never backwards
                    if (_started && Raw() is var r and >= 0) _last = Math.Max(_last, Math.Min(r - _gap, _queued));
                    return _last;
                }
            }
        }
        /// <summary>Seconds on the queue's own clock (counted at the queue's rate), or -1: not known while paused or before the first sound.</summary>
        double Raw()
        {
            TimeStamp t = default;
            return _q != IntPtr.Zero && AudioQueueGetCurrentTime(_q, IntPtr.Zero, &t, null) == 0 && (t.Flags & 1) != 0 && t.SampleTime > 0 ? t.SampleTime / Rate : -1;
        }

        public override void Dispose()
        {
            IntPtr q;
            lock (_lk) { q = _q; _q = IntPtr.Zero; }
            // immediately and synchronously: after this no callback comes any more
            if (q != IntPtr.Zero) AudioQueueDispose(q, 1);
            if (_me.IsAllocated) _me.Free();
        }
    }
}
