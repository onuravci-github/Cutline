using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// ffmpeg-based preview player: ffmpeg decodes the picture (colors identical to export),
/// audio is played with waveOut and used as the clock. No stalls / green frames as with the Windows player.
public sealed class FFPlayer
{
    readonly Image _img;
    WriteableBitmap _wb;
    string _path;
    MediaInfo _info;
    int _w, _h;
    double _fps = 30;
    string _matrix = "bt709";
    bool _hdr;

    public event Action MediaOpened, MediaEnded;
    public event Action<string> MediaFailed;

    public int NaturalVideoWidth => _info?.Width ?? 0;
    public int NaturalVideoHeight => _info?.Height ?? 0;
    public bool IsOpen => _path != null;

    double _speed = 1, _volume = 1;
    bool _playing, _clockStarted, _ended;
    double _startT, _pos;
    readonly Stopwatch _sw = new();
    VideoStream _vs;
    AudioOut _ao;
    Frame _next;

    // single-frame requests (seeking while paused)
    double? _pendingSeek;
    bool _decodingOne;
    int _gen;

    readonly int _maxDim;
    readonly bool _audio, _video;
    /// video: false = audio only (music preview; the file's cover art isn't decoded, img may be null)
    public FFPlayer(Image img, int maxDim = 1440, bool audio = true, bool video = true) { _img = img; _maxDim = maxDim; _audio = audio; _video = video; }

    public bool Playing => _playing;
    public ImageSource Source => _wb;
    public double Duration => _info?.Duration ?? 0;
    /// Gain applied via the ffmpeg audio filter (takes effect at the next stream start). Use Volume for the level (live, 0–3).
    public double Gain = 1;
    /// Time-dependent gain (WP5, audio-4): every audio sample is multiplied by ITS OWN time → no lag at segment boundaries / fades
    /// (the level used to be applied when writing a buffer 600 ms ahead). Timeline second =
    /// GainOffset + file second × GainScale. null = 1. Total gain = Volume × GainMap; both clip-protected.
    public volatile GainMap GainMap;
    public double GainOffset, GainScale = 1;
    float GainAtFile(double tf) { var m = GainMap; return m == null ? 1f : m.At(GainOffset + tf * GainScale); }
    /// The clock is running (playing and first frame/audio ready). Repositioning before it starts increases the latency (tracks-7).
    public bool ClockRunning => _playing && _clockStarted;
    /// For the tests: time of the picture on the screen (-1: none from the running stream), position of the sound (-1: none)
    internal double ShownTime => _shownT;
    internal double SoundTime => _ao == null ? -1 : _startT + _ao.PlayedSeconds * _speed;
    /// Last measured start latency (s; from Play/seek to the first frame). When syncing, the target is moved this far ahead.
    public double StartLatency { get; private set; } = 0.15;

    // diagnostics (if the CUTLINE_DEBUG environment variable is set: player.log in the app's temp folder)
    static readonly string LogPath = Environment.GetEnvironmentVariable("CUTLINE_DEBUG") != null ? Path.Combine(AppPaths.Temp, "player.log") : null;
    int _shown, _skipped;
    double _startWall = -1, _lastBlit = -1, _maxGap;
    bool _latMeasure;
    double _lastLog;
    readonly Stopwatch _wall = Stopwatch.StartNew();
    void Log(string msg) { if (LogPath == null) return; try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)); File.AppendAllText(LogPath, $"{_wall.Elapsed.TotalSeconds:0.000} {msg}\n"); } catch { } }

    // ---------------------------------------------------------------- open
    public void Open(string path, MediaInfo info)
    {
        Stop();
        _path = path; _info = info;
        _fps = info.Fps > 0 ? info.Fps : 30;
        if (_video && info.HasVideo && info.Width > 0)
        {
            double k = Math.Min(1, (double)_maxDim / Math.Max(info.Width, info.Height));
            _w = Math.Max(2, (int)Math.Round(info.Width * k / 2) * 2);
            _h = Math.Max(2, (int)Math.Round(info.Height * k / 2) * 2);
            _wb = new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgr32, null);
            // the empty (black) bitmap isn't shown right away: the previous picture stays on screen until the new file's first frame arrives
            // (so no black frame flashes when switching between joined clips)
            if (_img.Source == null) _img.Source = _wb;
            else _swapPending = true;
        }
        else { _w = _h = 0; if (_img != null) _img.Source = null; _swapPending = false; }
        _matrix = MatrixOf(info);
        _hdr = (info.ColorTrc ?? "") is "smpte2084" or "arib-std-b67";
        _pos = 0; _ended = false;
        RequestFrame(0);
        SchedulePreroll();
        Application.Current.Dispatcher.BeginInvoke(() => MediaOpened?.Invoke());
    }

    public void Close() { Stop(); _path = null; if (_img != null) _img.Source = null; _swapPending = false; }

    /// YUV → RGB matrix in the preview (from the tag; otherwise by resolution). The transition preview uses the same.
    public static string MatrixOf(MediaInfo info)
    {
        string cs = (info?.ColorSpace ?? "").ToLowerInvariant();
        return cs switch
        {
            "bt709" => "bt709",
            "smpte170m" or "bt470bg" or "bt601" => "bt601",
            "bt2020nc" or "bt2020c" => "bt2020",
            _ => info != null && (info.Width >= 1280 || info.Height >= 720) ? "bt709" : "bt601",
        };
    }

    // ---------------------------------------------------------------- control
    public TimeSpan Position
    {
        get => TimeSpan.FromSeconds(Now());
        set => Seek(value.TotalSeconds);
    }

    public double SpeedRatio
    {
        get => _speed;
        set
        {
            value = SegOps.ClampSpeed(value);   // 0.1–10: same limit for main track, layers and export (consistency-22)
            if (Math.Abs(value - _speed) < 1e-6) return;
            double p = Now();
            _speed = value;
            if (_playing) { StartStreams(p); }
            else if (_vs != null || _ao != null) { _pos = p; StopStreams(); SchedulePreroll(); }
        }
    }

    /// UX round 2: pitch changes with speed (same as FF.PitchSpeed on export); changing it restarts the audio stream
    public bool PitchShift
    {
        get => _pitch;
        set
        {
            if (value == _pitch) return;
            _pitch = value;
            if (Math.Abs(_speed - 1) < 1e-6) return;
            double p = Now();
            if (_playing) StartStreams(p);
            else if (_vs != null || _ao != null) { _pos = p; StopStreams(); SchedulePreroll(); }
        }
    }
    bool _pitch;

    /// Volume 0–3 (300%): applied live to the samples without restarting the stream; above 1 clip-protected (preview = export)
    public double Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0, MaxVolume); _ao?.SetVolume(_volume); }
    }
    public const double MaxVolume = 3;

    public void Play()
    {
        if (_path == null || _playing) return;
        _ended = false;
        _seekId++;
        _prerollTimer?.Stop();
        _pendingSeek = null;   // a step that is still waiting to be decoded: its picture would appear after the next pause
        bool live = _vs != null || _ao != null;
        if (live && _clockStarted)
        {
            // was paused: resume instantly from where it stopped
            _playing = true;
            _ao?.Resume();
            _sw.Start();
            Log("resume");
            return;
        }
        if (live && Math.Abs(_startT - _pos) < 1e-3)
        {
            // pre-rolled stream: first frame ready, the clock starts immediately
            _playing = true;
            _startWall = _wall.Elapsed.TotalSeconds; _latMeasure = false;
            Log("play from preroll");
            return;
        }
        _playing = true;
        StartStreams(_pos);
    }

    public void Pause()
    {
        if (!_playing) return;
        // exactly the picture shown, so the next step goes to the one after it (not when the pictures have ended before the sound)
        double now = Now();
        bool pictures = _shownT >= 0 && !(_vs is { Eof: true, Empty: true } && _next == null && now > _shownT + 1 / _fps);
        _pos = pictures ? _shownT : now;
        _playing = false;
        if (_clockStarted) { _ao?.PauseOut(); _sw.Stop(); _aFrom = _ao?.PlayedSeconds ?? 0; }   // the stream stays alive → instant resume
        else
        {
            // paused right after a jump (cut, next clip, loop) before its first picture came: the old one would stay beside the new position
            StopStreams();
            _seekId++; RequestFrame(_pos); SchedulePreroll();
        }
    }

    void Seek(double t)
    {
        if (_path == null) return;
        t = Math.Clamp(t, 0, Math.Max(0, (_info?.Duration ?? 0) - 0.001));
        _pos = t; _ended = false;
        if (_playing) { StartStreams(t); return; }
        StopStreams();
        _seekId++;
        RequestFrame(t);
        SchedulePreroll();
    }

    // while stopped: when seeking settles (150 ms of quiet), pre-roll the streams from that point
    DispatcherTimer _prerollTimer;
    int _seekId;

    void SchedulePreroll()
    {
        if (_prerollTimer == null)
        {
            _prerollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _prerollTimer.Tick += (s, e) =>
            {
                _prerollTimer.Stop();
                if (_path == null || _playing || _vs != null || _ao != null) return;
                StartStreams(_pos);
                Log($"preroll at {_pos:0.000}");
            };
        }
        _prerollTimer.Stop();
        _prerollTimer.Start();
    }

    // if the audio clock stalls, switch seamlessly to the stopwatch
    bool _audioClockDead;
    double _lastA = -1, _lastAChange, _swOffset;
    double _aFrom;         // audio position at the last pause (0: from the start)
    double _shownT = -1;   // time of the picture shown by the running stream (-1: none yet)

    double Now()
    {
        if (!_playing || !_clockStarted) return _pos;
        double sw = _sw.Elapsed.TotalSeconds;
        if (_ao != null && _ao.Started && !_audioClockDead)
        {
            double a = _ao.PlayedSeconds;
            if (a > _lastA + 1e-4) { _lastA = a; _lastAChange = sw; }
            // (Mac: wireless headphones can take a moment before the first sound)
            else if (sw - _lastAChange > (a <= _aFrom + 1e-4 && OperatingSystem.IsMacOS() ? 2 : 0.35) && !_ao.Eof)
            {
                _audioClockDead = true;
                _swOffset = a - sw;
                Log($"audio clock stalled at {a:0.000} -> stopwatch, kicking waveOut");
                _ao.Kick();
            }
#if MAC
            // the sound track is shorter than the picture: go on with the stopwatch from here
            if (!_audioClockDead && _ao.Finished) { _audioClockDead = true; _swOffset = a - sw; }
#endif
            if (!_audioClockDead) return _startT + a * _speed;
        }
        return _startT + (sw + _swOffset) * _speed;
    }

    void Stop() { _playing = false; StopStreams(); }

    void StopStreams()
    {
        _gen++;
        _vs?.Dispose(); _vs = null;
        _ao?.Dispose(); _ao = null;
        if (_next != null) { FramePool.Return(_next.Buf); _next = null; }
        _clockStarted = false;
        _audioClockDead = false; _lastA = -1; _lastAChange = 0; _swOffset = 0; _aFrom = 0;
        _shownT = -1;
        _sw.Reset();
    }

    void StartStreams(double t)
    {
        Log($"start t={t:0.000}");
        if (_playing) { _startWall = _wall.Elapsed.TotalSeconds; _latMeasure = true; }
        _lastBlit = -1; _maxGap = 0;
        StopStreams();
        _startT = t; _pos = t;
        if (_w > 0) _vs = new VideoStream(_path, t, _w, _h, _fps, Graph(_w, _h, _matrix, _fps, _hdr, _fx, _fk, _extra), FF.UseHwDecode(_info));
        if (_audio && _info?.HasAudio == true && Gain > 0.001) { _ao = new AudioOut(_path, t, _speed, _volume, Gain, GainAtFile, _afx, _pitch); }
    }

    // ---------------------------------------------------------------- every frame (UI)
    public void Update()
    {
        if (!_playing) return;
        if (!_clockStarted)
        {
            bool vReady = _vs == null || _vs.HasFrame || _vs.Eof;
            bool aReady = _ao == null || _ao.Primed || _ao.Eof;
            if (!vReady || !aReady) return;
            _ao?.Start();
            _sw.Restart();
            _clockStarted = true;
            Log("clock started");
        }
        double now = Now();
        if (_vs != null)
        {
            Frame show = null;
            _next ??= _vs.TryTake();
            while (_next != null && _next.T <= now + 0.5 / _fps)
            {
                if (show != null) { FramePool.Return(show.Buf); _skipped++; }
                show = _next;
                _next = _vs.TryTake();
            }
            if (show != null)
            {
                Blit(show.Buf); FramePool.Return(show.Buf); _shown++;
                _shownT = show.T;
                double w = _wall.Elapsed.TotalSeconds;
                if (_startWall >= 0)
                {
                    double lat = w - _startWall;
                    Log($"first frame after {lat * 1000:0} ms");
                    if (_latMeasure && lat > 0 && lat < 3) StartLatency = StartLatency * 0.5 + lat * 0.5;
                    _startWall = -1;
                }
                if (_lastBlit >= 0) _maxGap = Math.Max(_maxGap, w - _lastBlit);
                _lastBlit = w;
            }
            if (LogPath != null && _wall.Elapsed.TotalSeconds - _lastLog >= 1)
            {
                _lastLog = _wall.Elapsed.TotalSeconds;
                Log($"pos={now:0.000} maxGap={_maxGap * 1000:0}ms shown={_shown} skipped={_skipped} queue={(_vs.Empty ? 0 : 1)} audio={(_ao != null ? _ao.PlayedSeconds.ToString("0.000") : "-")} aW={_ao?.Written} aR={_ao?.ReadBytes} aWait={_ao?.Waits} aEof={_ao?.Eof}");
                _shown = _skipped = 0; _maxGap = 0;
            }
            if (_vs.Eof && _next == null && _vs.Empty && (_ao == null || _ao.Eof || now >= (_info?.Duration ?? 0) - 0.05))
                End();
        }
        else if (_ao != null && _ao.Finished) End();
    }

    void End()
    {
        if (_ended) return;
        Log($"END now={Now():0.000} vEof={_vs?.Eof} vEmpty={_vs?.Empty} vRead={_vs?.Read} vErr={_vs?.Err} aEof={_ao?.Eof} aPlayed={_ao?.PlayedSeconds:0.000}");
        _ended = true;
        _pos = Math.Min(Now(), _info?.Duration ?? 0);
        _playing = false;
        StopStreams();
        MediaEnded?.Invoke();
        if (!_playing) SchedulePreroll();
    }

    /// DD fix 2: copies another player's on-screen frame into this player (same file, same size). So the new piece of a split video
    /// layer doesn't look black until its own frame is decoded (at the cut both pieces show the same frame). true: copied.
    public bool SeedFrom(FFPlayer other)
    {
        if (other?._wb == null || _wb == null || other._w != _w || other._h != _h || other._path == null) return false;
        var buf = new byte[_w * _h * 4];
        other._wb.CopyPixels(buf, _w * 4, 0);
        Blit(buf);
        return true;
    }

    bool _swapPending;
    /// The new file's first frame reached the screen (replaced the previous picture)
    public event Action SourceSwapped;

    void Blit(byte[] buf)
    {
        if (_wb == null) return;
        _wb.WritePixels(new Int32Rect(0, 0, _w, _h), buf, _w * 4, 0);
        if (_swapPending)
        {
            _swapPending = false;
            _img.Source = _wb;
            SourceSwapped?.Invoke();
        }
    }

    // ---------------------------------------------------------------- single frame
    void RequestFrame(double t)
    {
        if (_w <= 0) return;
        _pendingSeek = t;
        if (_decodingOne) return;
        _ = DecodeLoop();
    }

    async Task DecodeLoop()
    {
        _decodingOne = true;
        try
        {
            while (_pendingSeek.HasValue)
            {
                double t = _pendingSeek.Value; _pendingSeek = null;
                int sid = _seekId;
                var swd = Stopwatch.StartNew();
                var buf = await Task.Run(() => VideoStream.DecodeOne(_path, t, _w, _h, Graph(_w, _h, _matrix, 0, _hdr, _fx, _fk, _extra)));
                Log($"frame t={t:0.000} in {swd.ElapsedMilliseconds} ms");
                if (buf != null && !_playing && sid == _seekId) Blit(buf);
                if (buf != null) FramePool.Return(buf);
            }
        }
        catch (Exception ex) { MediaFailed?.Invoke(ex.Message); }
        finally { _decodingOne = false; }
    }

    // ================================================================ helpers
    sealed class Frame { public double T; public byte[] Buf; }

    static class FramePool
    {
        static readonly ConcurrentBag<byte[]> Bag = new();
        public static byte[] Rent(int size)
        {
            while (Bag.TryTake(out var b)) if (b.Length == size) return b;
            return new byte[size];
        }
        public static void Return(byte[] b) { if (b != null && Bag.Count < 16) Bag.Add(b); }
    }

    static ProcessStartInfo Psi(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    static void ReadExact(Stream s, byte[] buf, out int got)
    {
        got = 0;
        while (got < buf.Length) { int r = s.Read(buf, got, buf.Length - got); if (r <= 0) break; got += r; }
    }

    static string Vf(int w, int h, string m, double fps, bool hdr = false) =>
        (fps > 0 ? $"fps={TimeFmt.F(fps)}," : "") + (hdr
            ? $"scale={w}:{h}:flags=bilinear,zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:r=full,format=bgr0"
            : $"scale={w}:{h}:flags=bilinear:in_color_matrix={m},format=bgr0");

    /// Full filter graph ([0:v:0] → [v]); with an effect the same Effects.Graph as on export is used
    static string Graph(int w, int h, string m, double fps, bool hdr, string fx, double fk, string extra = null)
    {
        // extra filter (e.g. LUT): after color conversion, before the effect
        if (!string.IsNullOrEmpty(extra))
        {
            string pre = (fps > 0 ? $"fps={TimeFmt.F(fps)}," : "") + $"scale={w}:{h}:flags=bilinear,format=gbrp,{extra}";
            if (string.IsNullOrEmpty(fx) || fx == "none" || fk <= 0.001) return $"[0:v:0]{pre},format=bgr0[v]";
            return $"[0:v:0]{pre},format=yuv420p[e0];" + Effects.Graph(fx, fk, "e0", "e1", w, h) + $";[e1]scale=in_color_matrix=bt709:in_range=tv,format=bgr0[v]";
        }
        if (string.IsNullOrEmpty(fx) || fx == "none" || fk <= 0.001) return "[0:v:0]" + Vf(w, h, m, fps, hdr) + "[v]";
        string b = (fps > 0 ? $"fps={TimeFmt.F(fps)}," : "") + (hdr
            ? $"scale={w}:{h}:flags=bilinear,zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p"
            : $"scale={w}:{h}:flags=bilinear,format=yuv420p");
        return $"[0:v:0]{b}[e0];" + Effects.Graph(fx, fk, "e0", "e1", w, h) + $";[e1]scale=in_color_matrix={(hdr ? "bt709" : m)}:in_range=tv,format=bgr0[v]";
    }

    string _afx;
    /// Extra audio filter (noise reduction; same as the export segment chain); null = none. While playing, the stream is rebuilt from that point.
    public void SetAudioFilter(string af)
    {
        if (af == _afx) return;
        _afx = af;
        if (_path != null && _playing) StartStreams(Now());
    }
    public string AudioFilter => _afx;

    string _extra;
    /// Extra preview filter (LUT); null = none
    public void SetExtra(string vf)
    {
        if (vf == _extra) return;
        _extra = vf;
        if (_path == null) return;
        if (_playing) { StartStreams(Now()); return; }
        StopStreams(); _seekId++; RequestFrame(_pos); SchedulePreroll();
    }

    string _fx = "none";
    double _fk = 1;

    /// Changes the look effect (while playing, the stream is rebuilt from that point)
    public void SetEffect(string key, double k)
    {
        key ??= "none";
        if (key == _fx && Math.Abs(k - _fk) < 1e-4) return;
        _fx = key; _fk = k;
        if (_path == null) return;
        if (_playing) { StartStreams(Now()); return; }
        StopStreams();
        _seekId++;
        RequestFrame(_pos);
        SchedulePreroll();
    }

    // ---------------------------------------------------------------- video stream
    sealed class VideoStream : IDisposable
    {
        readonly Process _p;
        readonly Thread _th;
        readonly BlockingCollection<Frame> _q = new(6);
        readonly CancellationTokenSource _cts = new();
        volatile bool _eof;
        public bool Eof => _eof;
        public long Read;
        public string Err = "";
        public bool HasFrame => _q.Count > 0;
        public bool Empty => _q.Count == 0;

        public VideoStream(string path, double t, int w, int h, double fps, string graph, bool hw)
        {
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
            if (hw) a.AddRange(FF.HwDecodeArgs);
            a.AddRange(new[] { "-ss", TimeFmt.F(t), "-i", path, "-filter_complex", graph, "-map", "[v]", "-an", "-sn", "-dn", "-f", "rawvideo", "pipe:1" });
            _p = Process.Start(Psi(a));
            _p.ErrorDataReceived += (s, e) => { if (e.Data != null && Err.Length < 400) Err += e.Data + " | "; };
            _p.BeginErrorReadLine();
            int size = w * h * 4;
            var ct = _cts.Token;
            _th = new Thread(() =>
            {
                try
                {
                    var s = _p.StandardOutput.BaseStream;
                    for (long i = 0; !ct.IsCancellationRequested; i++)
                    {
                        var buf = FramePool.Rent(size);
                        ReadExact(s, buf, out int got);
                        if (got < size) { FramePool.Return(buf); break; }
                        _q.Add(new Frame { T = t + i / fps, Buf = buf }, ct);
                        Read = i + 1;
                    }
                }
                catch (Exception ex) { Err += "EX " + ex.GetType().Name + " " + ex.Message; }
                finally { _eof = true; }
            }) { IsBackground = true, Name = "cutline-video" };
            _th.Start();
        }

        public Frame TryTake() => _q.TryTake(out var f) ? f : null;

        public static byte[] DecodeOne(string path, double t, int w, int h, string graph)
        {
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", TimeFmt.F(t), "-i", path, "-filter_complex", graph, "-map", "[v]", "-an", "-sn", "-dn",
                "-frames:v", "1", "-f", "rawvideo", "pipe:1" };
            using var p = Process.Start(Psi(a));
            p.ErrorDataReceived += (s, e) => { };
            p.BeginErrorReadLine();
            var buf = FramePool.Rent(w * h * 4);
            ReadExact(p.StandardOutput.BaseStream, buf, out int got);
            try { p.WaitForExit(2000); } catch { }
            if (got < buf.Length) { FramePool.Return(buf); return null; }
            return buf;
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { if (!_p.HasExited) _p.Kill(true); } catch { }
            while (_q.TryTake(out var f)) FramePool.Return(f.Buf);
            try { _p.Dispose(); } catch { }
        }
    }

    // ---------------------------------------------------------------- audio output (waveOut)
    sealed class AudioOut : IDisposable
    {
        const int Rate = 48000, Bpf = 4, NBuf = 6, BufBytes = Rate * Bpf / 10; // 100 ms × 6
        /// Interval (in samples) at which the time-dependent gain is sampled: 1 ms; linear in between (no click at steps)
        const int GainBlock = 48;
        readonly Process _p;
        readonly Thread _th;
#if MAC
        AudioDevice _dev;   // Mac\AudioDevice.cs
#else
        IntPtr _hwo;
        readonly IntPtr[] _hdr = new IntPtr[NBuf], _data = new IntPtr[NBuf];
#endif
        readonly CancellationTokenSource _cts = new();
        volatile bool _eof, _primed, _started, _finished;
        public bool Eof => _eof;
        public bool Primed => _primed;
        public bool Started => _started;
        public bool Finished => _finished;
        public int Written, Waits;
        public long ReadBytes;

        readonly Func<double, float> _gainAt;
        readonly double _t0, _speed;
        long _frames;

        /// gainAt: file second → gain (null: none). File second of sample k = t + k / Rate × speed (after atempo)
        public AudioOut(string path, double t, double speed, double vol, double gain = 1, Func<double, float> gainAt = null, string extra = null, bool pitch = false)
        {
            _gainAt = gainAt; _t0 = t; _speed = speed;
            var af = new List<string>();
            if (Math.Abs(gain - 1) > 1e-3) af.Add($"volume={TimeFmt.F(gain)}");
            if (!string.IsNullOrEmpty(extra)) af.Add(extra);
            double sp = speed;
            if (pitch) af.AddRange(FF.PitchSpeed(sp));   // UX round 2: pitch changes with speed
            else
            {
                while (sp < 0.5) { af.Add("atempo=0.5"); sp /= 0.5; }
                while (sp > 2) { af.Add("atempo=2"); sp /= 2; }
                if (Math.Abs(sp - 1) > 1e-3) af.Add($"atempo={TimeFmt.F(sp)}");
            }
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", TimeFmt.F(t), "-i", path, "-map", "0:a:0", "-vn", "-sn" };
            if (af.Count > 0) { a.Add("-af"); a.Add(string.Join(",", af)); }
            a.AddRange(new[] { "-ac", "2", "-ar", Rate.ToString(), "-f", "s16le", "pipe:1" });
            _p = Process.Start(Psi(a));
            _p.ErrorDataReceived += (s, e) => { };
            _p.BeginErrorReadLine();

#if MAC
            _dev = AudioDevice.Open(NBuf, BufBytes);
            SetVolume(vol);
#else
            var fmt = new WaveFormat { wFormatTag = 1, nChannels = 2, nSamplesPerSec = Rate, nAvgBytesPerSec = Rate * Bpf, nBlockAlign = Bpf, wBitsPerSample = 16, cbSize = 0 };
            if (waveOutOpen(out _hwo, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { _hwo = IntPtr.Zero; _eof = true; _finished = true; return; }
            waveOutPause(_hwo);
            SetVolume(vol);
            for (int i = 0; i < NBuf; i++)
            {
                _data[i] = Marshal.AllocHGlobal(BufBytes);
                _hdr[i] = Marshal.AllocHGlobal(HdrSize);
                for (int k = 0; k < HdrSize; k += 4) Marshal.WriteInt32(_hdr[i], k, 0);
                Marshal.WriteIntPtr(_hdr[i], 0, _data[i]);
                Marshal.WriteInt32(_hdr[i], 8, BufBytes);
                waveOutPrepareHeader(_hwo, _hdr[i], HdrSize);
                Marshal.WriteInt32(_hdr[i], FlagsOff, Marshal.ReadInt32(_hdr[i], FlagsOff) | WHDR_DONE);
            }
#endif
            var ct = _cts.Token;
            _th = new Thread(() => Pump(ct)) { IsBackground = true, Name = "cutline-audio" };
            _th.Start();
        }

#if MAC
        int FreeBuffer() => _dev.FreeBuffer();
        bool Queue(int idx, byte[] b, int n) { lock (_lk) return _dev.Write(idx, b, n); }
        bool AllPlayed() => _dev.AllFree;
#else
        /// Index of a buffer that has been played (−1: none)
        int FreeBuffer()
        {
            for (int i = 0; i < NBuf; i++) if ((Marshal.ReadInt32(_hdr[i], FlagsOff) & WHDR_DONE) != 0) return i;
            return -1;
        }
        bool Queue(int idx, byte[] b, int n)
        {
            Marshal.Copy(b, 0, _data[idx], n);
            Marshal.WriteInt32(_hdr[idx], 8, n);
            Marshal.WriteInt32(_hdr[idx], FlagsOff, Marshal.ReadInt32(_hdr[idx], FlagsOff) & ~WHDR_DONE);
            lock (_lk) return waveOutWrite(_hwo, _hdr[idx], HdrSize) == 0;
        }
        bool AllPlayed()
        {
            for (int i = 0; i < NBuf; i++) if ((Marshal.ReadInt32(_hdr[i], FlagsOff) & WHDR_DONE) == 0) return false;
            return true;
        }
#endif

        void Pump(CancellationToken ct)
        {
            var s = _p.StandardOutput.BaseStream;
            var tmp = new byte[BufBytes];
            int written = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int idx = FreeBuffer();
                    if (idx < 0) { Waits++; Thread.Sleep(5); continue; }
                    ReadExact(s, tmp, out int got);
                    ReadBytes += got;
                    if (got <= 0) break;
                    got -= got % Bpf;
                    ApplyGain(tmp, got);
                    if (!Queue(idx, tmp, got)) Waits += 1000;
                    Written++;
                    if (++written >= 3) _primed = true;
                    if (got < BufBytes) break;
                }
            }
            catch { }
            _eof = true; _primed = true;
            // finished once all buffers have played
            while (!ct.IsCancellationRequested)
            {
                if (AllPlayed()) { _finished = true; break; }
                Thread.Sleep(20);
            }
        }

        readonly object _lk = new();
#if MAC
        public void Start() { lock (_lk) _dev.Resume(); _started = true; }
        public void PauseOut() { lock (_lk) _dev.Pause(); }
        public void Resume() { lock (_lk) _dev.Resume(); }
        public void Kick() { lock (_lk) { _dev.Pause(); _dev.Resume(); } }
        public double PlayedSeconds => _dev.Played;
#else
        public void Start() { lock (_lk) { if (_hwo != IntPtr.Zero) waveOutRestart(_hwo); } _started = true; }
        public void PauseOut() { lock (_lk) { if (_hwo != IntPtr.Zero) waveOutPause(_hwo); } }
        public void Resume() { lock (_lk) { if (_hwo != IntPtr.Zero) waveOutRestart(_hwo); } }
        public void Kick() { lock (_lk) { if (_hwo != IntPtr.Zero) { waveOutPause(_hwo); waveOutRestart(_hwo); } } }

        public double PlayedSeconds
        {
            get
            {
                if (_hwo == IntPtr.Zero) return 0;
                var mt = new MmTime { wType = TIME_BYTES };
                lock (_lk) waveOutGetPosition(_hwo, ref mt, Marshal.SizeOf<MmTime>());
                return mt.cb / (double)(Rate * Bpf);
            }
        }
#endif

        /// The volume is applied to the samples. waveOutSetVolume isn't used: on Windows it changes
        /// the app's slider in the volume mixer.
        volatile float _vol = 1;
        public void SetVolume(double v) => _vol = (float)Math.Clamp(v, 0, MaxVolume);

        /// Volume × time-dependent gain. The gain is computed once every GainBlock samples, linear in between.
        void ApplyGain(byte[] b, int n)
        {
            int frames = n / Bpf;
            long f0 = _frames;
            _frames += frames;
            float vk = _vol;
            var ga = _gainAt;
            if (ga == null) { if (vk < 0.999f || vk > 1.001f) Scale(b, n, vk); return; }
            double k = _speed / Rate;
            float g0 = vk * ga(_t0 + f0 * k);
            bool flat = true;
            // fast path: a single multiplication if the gain doesn't change across the buffer
            for (int f = GainBlock; f <= frames; f += GainBlock) if (Math.Abs(vk * ga(_t0 + (f0 + f) * k) - g0) > 1e-4) { flat = false; break; }
            if (flat && Math.Abs(vk * ga(_t0 + (f0 + frames) * k) - g0) > 1e-4) flat = false;
            if (flat) { if (g0 < 0.999f || g0 > 1.001f) Scale(b, n, g0); return; }
            for (int f = 0; f < frames; f += GainBlock)
            {
                int e = Math.Min(frames, f + GainBlock);
                float ga0 = vk * ga(_t0 + (f0 + f) * k), ga1 = vk * ga(_t0 + (f0 + e) * k);
                for (int j = f; j < e; j++)
                {
                    float gj = ga0 + (ga1 - ga0) * (j - f) / (e - f);
                    int i = j * Bpf;
                    for (int c = 0; c < 2; c++, i += 2)
                    {
                        int x = (short)(b[i] | (b[i + 1] << 8));
                        x = Math.Clamp((int)(x * gj), short.MinValue, short.MaxValue);
                        b[i] = (byte)x; b[i + 1] = (byte)(x >> 8);
                    }
                }
            }
        }

        /// Multiplies samples by k; above 1, overflowing samples are clipped (like the s16 output of ffmpeg's volume filter)
        static void Scale(byte[] b, int n, float k)
        {
            for (int i = 0; i + 1 < n; i += 2)
            {
                int x = (short)(b[i] | (b[i + 1] << 8));
                x = Math.Clamp((int)(x * k), short.MinValue, short.MaxValue);
                b[i] = (byte)x; b[i + 1] = (byte)(x >> 8);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { if (!_p.HasExited) _p.Kill(true); } catch { }
            try { _th?.Join(300); } catch { }
#if MAC
            _dev.Dispose();
#else
            if (_hwo != IntPtr.Zero)
            {
                waveOutReset(_hwo);
                for (int i = 0; i < NBuf; i++) if (_hdr[i] != IntPtr.Zero) waveOutUnprepareHeader(_hwo, _hdr[i], HdrSize);
                waveOutClose(_hwo);
                _hwo = IntPtr.Zero;
            }
            for (int i = 0; i < NBuf; i++) { if (_hdr[i] != IntPtr.Zero) Marshal.FreeHGlobal(_hdr[i]); if (_data[i] != IntPtr.Zero) Marshal.FreeHGlobal(_data[i]); _hdr[i] = _data[i] = IntPtr.Zero; }
#endif
            try { _p.Dispose(); } catch { }
        }

#if !MAC
        // ---- winmm
        static readonly int HdrSize = IntPtr.Size == 8 ? 48 : 32;
        static readonly int FlagsOff = IntPtr.Size == 8 ? 24 : 16;
        const int WHDR_DONE = 1;
        const int TIME_BYTES = 4;

        [StructLayout(LayoutKind.Sequential)]
        struct WaveFormat { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }

        [StructLayout(LayoutKind.Sequential)]
        struct MmTime { public int wType; public uint cb; public int pad; }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr hwo, int dev, ref WaveFormat fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr hwo, ref MmTime mt, int size);
#endif
    }
}
