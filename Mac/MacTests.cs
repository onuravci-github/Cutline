// Self-tests of the Mac version; compiled only with -p:SelfTest=true.
global using ButtonBase = Avalonia.Controls.Button;
using System.IO;
using System.Text;
using Avalonia.Headless;
using System.Windows.Media.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Window = System.Windows.Window;
using AInput = Avalonia.Input;
using ABitmap = Avalonia.Media.Imaging.Bitmap;

namespace VideoEditor
{
    public static class MacTests
    {
        public static AInput.PointerPressedEventArgs PressArgs(Control c, AInput.MouseButton b = AInput.MouseButton.Left) => new(c, new AInput.Pointer(1, AInput.PointerType.Mouse, true), c, default, 0,
            new AInput.PointerPointProperties(b == AInput.MouseButton.Left ? AInput.RawInputModifiers.LeftMouseButton : AInput.RawInputModifiers.RightMouseButton, b == AInput.MouseButton.Left ? AInput.PointerUpdateKind.LeftButtonPressed : AInput.PointerUpdateKind.RightButtonPressed), 0);
        static readonly List<string> Bad = new(); static int _n;
        static void Check(string what, bool ok, string got = "") { _n++; Console.WriteLine((ok ? "ok    " : "FAIL  ") + what + (got.Length == 0 ? "" : ok ? "   · " + got : "   got: " + got)); if (!ok) Bad.Add(what); }

        /// <summary>What the process returns after --mactest: 2 until the test has reached its end.</summary>
        internal static int Result = 2;
        /// <summary>"Cutline --selftest": the bridge and the Mac parts, without a window.</summary>
        public static int Run()
        {
            try { Pictures(); if (Environment.GetEnvironmentVariable("CUTLINE_TEST_FAIL") == "1") Check("made to fail", false); else { Engine(); Pauses(); Paths(); } } catch (Exception e) { Check("no exception", false, e.ToString()); }
            foreach (var b in Bad) Console.WriteLine("FAILED: " + b);
            Console.WriteLine($"{_n - Bad.Count} of {_n} passed");
            return Bad.Count == 0 ? 0 : 1;
        }

        static void Pictures()
        {
            var wb = new WriteableBitmap(4, 2, 96, 96, PixelFormats.Bgr32, null);
            var buf = Enumerable.Repeat((byte)200, 32).ToArray(); wb.WritePixels(new Int32Rect(0, 0, 4, 2), buf, 16, 0);
            var back = new byte[32]; wb.CopyPixels(back, 16, 0);
            Check("player picture: pixels written and read back", back[0] == 200 && back[29] == 200, string.Join(",", back));
        }

        static void Engine()
        {
            foreach (var l in new[] { "en", "tr" }) { Loc.Init(l); Check($"texts ({l}): settings and shortcuts", Loc.T("settings.general.lang_auto").Contains("macOS") && Loc.T("main.undo_tip").Contains("⌘Z") && Loc.T("mac.menu.file") != "mac.menu.file", Loc.T("main.undo_tip")); }
            Loc.Init("tr"); Check("Turkish \"Alt\" (lower) stays a word", Loc.T("overlay.tpl.lower_third") == "Alt bant" && Loc.T("sel.nudge_nothing").Contains("⌥←"), Loc.T("sel.nudge_nothing"));
            Check("Retina screen: its size is in points already", SystemParameters.Units(new PixelRect(1440, 0, 1440, 900), 2, true) == new Rect(1440, 0, 1440, 900) && SystemParameters.Units(new PixelRect(0, 0, 2880, 1800), 2, false).Width == 1440);
            Check("cache and data in different folders", AppPaths.Cache != AppPaths.Data);
            Check("shortcuts shown the Mac way", KeyMap.Pretty("Ctrl+Shift+Z") == "⌘⇧Z", KeyMap.Pretty("Ctrl+Shift+Z"));
            Check("⌘H and ⌘M are left to macOS", KeyMap.Actions.All(a => a.Default is not ("Ctrl+H" or "Ctrl+M" or "Ctrl+Q")));
            foreach (var (f, glyph) in new[] { ("Segoe UI", 'ş'), ("Segoe UI Black", 'İ'), ("Segoe UI Semibold", 'ğ'), ("Segoe UI Light", 'ı'), ("Segoe MDL2 Assets", '\uE768') })
                Check("own font for " + f, new Avalonia.Media.Typeface(new Avalonia.Media.FontFamily(f)).GlyphTypeface is { } g && g.FamilyName.StartsWith("Cutline") && g.CharacterToGlyphMap.TryGetGlyph(glyph, out var id) && id != 0, new Avalonia.Media.Typeface(new Avalonia.Media.FontFamily(f)).GlyphTypeface?.FamilyName ?? "none");
            var q = MacFF.Encoder("h264", 20, 0, 8000); Check("VideoToolbox arguments", q.Contains("h264_videotoolbox") && MacFF.Quality(14) > MacFF.Quality(20) && MacFF.Quality(20) > MacFF.Quality(40), string.Join(" ", q));
            Check("ffmpeg found", FF.Available, FF.FFmpeg ?? "none");
            Console.WriteLine("… sound (native calls)");   // an error there ends the app without a message
            // the sound clock: 6 buffers of 100 ms, played in real time
            using var d = AudioDevice.Open(6, 19200); var b = new byte[19200]; int w = 0;
            while (d.FreeBuffer() is >= 0 and var i && w < 6) { d.Write(i, b, b.Length); w++; }
            Check("sound: all buffers taken", w == 6 && d.FreeBuffer() < 0, w.ToString());
            Check("sound: stands still before the start", d.Played < 0.001, d.Played.ToString("0.000"));
            // the output device may need a moment to start (seconds on GitHub's virtual Mac): measured apart from the clock
            var real = System.Diagnostics.Stopwatch.StartNew(); d.Resume(); double started = real.Elapsed.TotalSeconds; bool Until(Func<bool> f, double s) { var w0 = System.Diagnostics.Stopwatch.StartNew(); while (!f() && w0.Elapsed.TotalSeconds < s) Thread.Sleep(2); return f(); }
            Check("sound: begins to play", Until(() => d.Played > 0.001, 4), $"{d.GetType().Name}, start call {started:0.000} s, first sound after {real.Elapsed.TotalSeconds:0.000} s");
            double t0 = d.Played; real.Restart(); Thread.Sleep(250); double t = d.Played, r1 = real.Elapsed.TotalSeconds; real.Restart(); d.Pause(); double call = real.Elapsed.TotalSeconds, t2 = d.Played; Thread.Sleep(700); double t3 = d.Played;
            Check("sound: runs in real time", t - t0 > r1 - 0.12 && t - t0 < r1 + 0.08, $"{t - t0:0.000} s in {r1:0.000} s");
            Check("sound: a pause fixes the position", t3 == t2 && t2 >= t && t2 - t <= call + 0.02, $"{t2 - t:0.000} s during the call ({call:0.000} s), then {t3 - t2:0.000} s in 0.700 s");
            // plays on from there: a clock that had run on during the pause would jump to the end at once
            real.Restart(); d.Resume(); double again = real.Elapsed.TotalSeconds; Until(() => d.Played > t3 + 0.001, 4); double first = real.Elapsed.TotalSeconds, t4 = d.Played;
            Check("sound: goes on where it stopped", t4 - t3 < 0.1, $"+{t4 - t3:0.000} s; start call {again:0.000} s, sound after {first:0.000} s");
            real.Restart(); bool all = Until(() => d.AllFree, 4); double rest = real.Elapsed.TotalSeconds; Check("sound: the rest is played to the end", all && rest > 0.6 - t4 - 0.15 && rest < 0.6 - t4 + 0.25, $"{0.6 - t4:0.000} s of sound in {rest:0.000} s, position {d.Played:0.000}");
            // the clock over a longer time (a clock counted at the device's rate instead of 48 kHz would be 8 % off) and after a gap
            using var d2 = AudioDevice.Open(6, 19200); int given = 0; void Fill() { while (given < 25 && d2.FreeBuffer() is >= 0 and var i) { d2.Write(i, b, b.Length); given++; } }
            Fill(); d2.Resume(); for (int i = 0; i < 800 && d2.Played < 0.2; i++) { Fill(); Thread.Sleep(5); }
            double a0 = d2.Played; real.Restart(); while (real.Elapsed.TotalSeconds < 2) { Fill(); Thread.Sleep(5); }
            double got = d2.Played - a0, was = real.Elapsed.TotalSeconds; Check("sound: clock keeps the right speed", Math.Abs(got / was - 1) < 0.04, $"{got:0.000} s in {was:0.000} s");
            Thread.Sleep(900); given = 23; Fill(); double end = d2.Played; Thread.Sleep(80); double after = d2.Played;
            Check("sound: a gap doesn't move the clock ahead", end is > 2.3 and < 2.56 && after < 2.72, $"{end:0.000} {after:0.000}");
        }

        /// <summary>A queue that behaves like the one measured on a real Mac: the clock runs on whatever happens, buffers come back a little early, ending it reports all.</summary>
        sealed class FakeQueue(int n, Action<int> done, List<byte> heard) : AudioDevice.IQueue
        {
            readonly List<(int buf, byte[] data)> _q = new(); readonly System.Diagnostics.Stopwatch _sw = new(); double _at; bool _end; Timer _t;
            public bool Enqueue(int buffer, byte[] data, int from, int count) { lock (_q) { if (_q.Count >= n) return false; _q.Add((buffer, data[from..(from + count)])); return true; } }
            public int Start() { _sw.Start(); _t = new Timer(_ => Run(0.01), null, 1, 1); return 0; }
            public double Raw() => _sw.IsRunning ? _sw.Elapsed.TotalSeconds : -1;
            void Run(double early) { lock (_q) while (!_end && _q.Count > 0 && _at + _q[0].data.Length / 192000.0 <= _sw.Elapsed.TotalSeconds + early) { var (b, x) = _q[0]; _q.RemoveAt(0); _at += x.Length / 192000.0; heard.AddRange(x); done(b); } }
            // what has been heard of the last buffer, then the reports for everything still waiting
            public void Dispose() { lock (_q) { _t?.Dispose(); if (_sw.IsRunning) Run(0); if (_q.Count > 0 && _sw.IsRunning) heard.AddRange(_q[0].data.Take(Math.Max(0, (int)((_sw.Elapsed.TotalSeconds - _at) * 48000)) * 4)); _end = true; foreach (var (b, _) in _q) done(b); _q.Clear(); } }
        }

        /// <summary>Sound with many pauses: nothing is lost, nothing comes twice, and the clock only counts what was heard.</summary>
        static void Pauses()
        {
            var heard = new List<byte>(); using var d = new AudioDevice.QueueDevice(6, (n, done) => new FakeQueue(n, done, heard)); bool stop = false; int made = 0;
            var all = new byte[192000 * 2]; for (int i = 0; i < all.Length / 4; i++) BitConverter.TryWriteBytes(all.AsSpan(i * 4), i + 1);   // 2 s, every sample numbered
            var pump = new Thread(() => { while (!stop && made < all.Length) if (d.FreeBuffer() >= 0) { if (d.Write(0, all[made..(made + 19200)], 19200)) made += 19200; } else Thread.Sleep(2); }); pump.Start();
            Thread.Sleep(50); var on = new System.Diagnostics.Stopwatch(); double worst = 0, still = 0; int pauses = 0;
            while (d.Played < 1.95 && pauses < 60)
            {
                d.Resume(); on.Start(); Thread.Sleep(20 + pauses * 37 % 60); on.Stop(); d.Pause(); pauses++; double p = d.Played; Thread.Sleep(pauses % 5 == 0 ? 250 : 8); still = Math.Max(still, Math.Abs(d.Played - p)); worst = Math.Max(worst, Math.Abs(p - on.Elapsed.TotalSeconds));
            }
            stop = true; pump.Join(); d.Resume(); Thread.Sleep(250); d.Pause();
            var h = heard.ToArray(); int bad = 0; long last = 0, twice = 0, lost = 0;
            for (int i = 0; i + 3 < h.Length; i += 4) { long v = BitConverter.ToInt32(h, i); if (v != last + 1) { bad++; if (v <= last) twice += last - v + 1; else lost += v - last - 1; } last = v; }
            // the pretended queue notices the end of a buffer up to a few ms late: samples at a pause may be off by that much
            Check("many pauses: position stands still and counts only the time played", still == 0 && worst < 0.05, $"{pauses} pauses, moved {still:0.000} s, worst difference {worst:0.000} s");
            Check("many pauses: the sound has no holes and no repeats", last > 48000 * 1.9 && twice < 480 * pauses && lost < 480 * pauses && bad <= pauses * 2, $"{h.Length / 192000.0:0.00} s heard, {bad} joints, {twice} samples twice, {lost} lost");
        }

        /// <summary>A project from a Windows PC: its files are found around the project.</summary>
        static void Paths()
        {
            var root = Directory.CreateTempSubdirectory("cutline-paths-").FullName;
            try
            {
                var proj = Path.Combine(root, "job", "p.cutline"); Directory.CreateDirectory(Path.Combine(root, "job", "Frozen frames")); Directory.CreateDirectory(Path.Combine(root, "raw"));
                foreach (var f in new[] { "job/a.mp4", "job/Frozen frames/x.png", "raw/şarkı.mp3", "other.mp4" }) File.WriteAllText(Path.Combine(root, f), "x");
                string F(string w) => Path.GetRelativePath(root, ProjectPaths.Find(w, proj)).Replace('\\', '/');
                Check("Windows path: next to the project", F(@"Q:\Videos\job\a.mp4") == "job/a.mp4", F(@"Q:\Videos\job\a.mp4"));
                Check("Windows path: subfolder", F(@"Q:\Videos\job\Frozen frames\x.png") == "job/Frozen frames/x.png");
                Check("Windows path: folder beside", F(@"Q:\Videos\raw\şarkı.mp3") == "raw/şarkı.mp3");
                Check("a name alone far away is not taken", ProjectPaths.Find(@"Q:\x\other.mp4", proj) == @"Q:\x\other.mp4");
                Check("file name of a Windows path", ProjectPaths.FileName(@"Q:\x\b c.mp4") == "b c.mp4");
                var p = new ProjectFile { Clips = { @"Q:\Videos\job\a.mp4" }, Mp3 = @"Q:\Videos\raw\şarkı.mp3" }; Headless.Write(proj, p); p = Headless.Read(proj);
                Check("whole project", File.Exists(p.Clips[0]) && File.Exists(p.Mp3), p.Clips[0]);
            }
            finally { Directory.Delete(root, true); }
        }

        public static void Press(Control c) => c.RaiseEvent(PressArgs(c));
    }

    /// <summary>
    /// "Cutline &lt;project&gt; --mactest=&lt;folder&gt;": the real window without a screen. Mouse, keys and drags come in like from macOS and go through the
    /// whole bridge (the shared tests in Tests\ call the editor's methods directly). Writes pictures of every screen and mactest.txt.
    /// </summary>
    public partial class MainWindow
    {
        string _mt; readonly StringBuilder _mtLog = new(); int _mtBad, _mtAll;
        void Ok(string what, bool ok, string got = "") { _mtAll++; if (!ok) _mtBad++; _mtLog.AppendLine((ok ? "ok    " : "FAIL  ") + what + (got.Length > 0 ? "   · " + got : "")); if (_mt != null) File.WriteAllText(Path.Combine(_mt, "mactest.txt"), _mtLog.ToString()); }

        void Pic(string name)
        {
            if (_mt == null) return;
            Root.UpdateLayout();
            this.CaptureRenderedFrame()?.Save(Path.Combine(_mt, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        // without a screen tooltips lie inside the window and catch the mouse
        void ToolTip_Off() => Avalonia.Controls.ToolTip.SetServiceEnabled(this, false);
        static Task Wait(int ms = 120) => Task.Delay(ms);
        Point At(Control c, double x = 0.5, double y = 0.5) => c.TranslatePoint(new Point(c.Bounds.Width * x, c.Bounds.Height * y), this);
        async Task Click(Point p, AInput.MouseButton b = AInput.MouseButton.Left, AInput.RawInputModifiers m = 0) { this.MouseMove(p, m); this.MouseDown(p, b, m); this.MouseUp(p, b, m); await Wait(); }
        Task Click(Control c) => Click(At(c));
        async Task Drag(Point a, Point b, AInput.RawInputModifiers m = 0, AInput.MouseButton btn = AInput.MouseButton.Left)
        {
            this.MouseMove(a, m); this.MouseDown(a, btn, m); await Wait(30);
            for (int i = 1; i <= 8; i++) { this.MouseMove(new Point(a.X + (b.X - a.X) * i / 8, a.Y + (b.Y - a.Y) * i / 8), m | AInput.RawInputModifiers.LeftMouseButton); await Wait(15); }
            this.MouseUp(b, btn, m); await Wait();
        }
        /// <summary>A drag & drop waits inside the call that started it, like on macOS: the next step is set up before each one.</summary>
        async Task DragDropItem(Point a, Point b)
        {
            var done = new TaskCompletionSource();
            void Step(int i)
            {
                if (i <= 8) { var x = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(150) }; x.Tick += (_, _) => { x.Stop(); Step(i + 1); }; x.Start(); }
                var p = new Point(a.X + (b.X - a.X) * i / 8, a.Y + (b.Y - a.Y) * i / 8);
                if (i == 0) { this.MouseMove(a); this.MouseDown(a, AInput.MouseButton.Left); }
                else if (i <= 8) this.MouseMove(p, AInput.RawInputModifiers.LeftMouseButton);
                else { this.MouseUp(b, AInput.MouseButton.Left); done.TrySetResult(); }
            }
            Step(0);
            await Task.WhenAny(done.Task, Wait(4000)); await Wait();
        }
        /// <summary>⌘ on a Mac; Control in the development preview.</summary>
        static AInput.RawInputModifiers Cmd => OperatingSystem.IsMacOS() ? AInput.RawInputModifiers.Meta : AInput.RawInputModifiers.Control;
        async Task Press(Key k, AInput.RawInputModifiers m = 0) { this.KeyPress(k, m, AInput.PhysicalKey.None, null); this.KeyRelease(k, m, AInput.PhysicalKey.None, null); await Wait(); }
        Point Tl(double t, double y) => TL.TranslatePoint(new Point(TL.XOut(t), y), this);

        async Task MacUiTest(string dir)
        {
            _mt = dir; Directory.CreateDirectory(dir);
            try
            {
                for (int i = 0; i < 80 && (!_loaded || _clips.Count == 0); i++) await Wait(100);
                Ok("project opened", _loaded && _clips.Count > 0, $"{_clips.Count} clips, {_layers.Count} layers");
                await Wait(2500);
                ToolTip_Off();
                TL.Fit(); await Wait(200); Pic("01_main");
                // two halves, so they can run at the same time: --mactest-part=input | screens
                var part = App.MacTestPart;
                if (Environment.GetEnvironmentVariable("CUTLINE_TEST_FAIL") == "1") Ok("made to fail", false);
                else
                {
                    if (part != "screens") await InputTests();
                    if (part != "input") await AllScreens();
                }
            }
            catch (Exception e) { Ok("no exception", false, e.ToString()); }
            var err = Path.Combine(AppPaths.Data, "error.log");
            Ok("no unexpected errors logged", !File.Exists(err), File.Exists(err) ? File.ReadAllText(err)[..Math.Min(1500, (int)new FileInfo(err).Length)] : "");
            _mtLog.AppendLine($"{_mtAll - _mtBad} of {_mtAll} passed");
            File.WriteAllText(Path.Combine(dir, "mactest.txt"), _mtLog.ToString());
            Console.WriteLine(_mtLog);
            MacTests.Result = _mtBad == 0 ? 0 : 1;
            _closeOk = true; Close();
        }

        int _ticks; double _gap, _tickAt; readonly System.Diagnostics.Stopwatch _tickSw = System.Diagnostics.Stopwatch.StartNew();   // frames of the editor, longest time between two
        async Task InputTests()
        {
            CompositionTarget.Rendering += (_, _) => { _ticks++; double t = _tickSw.Elapsed.TotalSeconds; _gap = Math.Max(_gap, t - _tickAt); _tickAt = t; };
            // ---- buttons, keys
            await Click(BtnHelp); Ok("click: help opens", HelpOverlay.IsVisible); Pic("02_help");
            await Click(BtnHelpClose); Ok("click: help closes", !HelpOverlay.IsVisible);
            double pos0 = _pos;
            await Click(BtnNextFrame); Ok("click: next frame", _pos > pos0 + 0.01, $"{pos0:0.###} → {_pos:0.###}");
            await Press(Key.Right, AInput.RawInputModifiers.Shift); Ok("key: Shift+→ one second", Math.Abs(_pos - pos0 - FrameT - 1) < 0.1, $"{_pos:0.###}");
            await Press(Key.Home); Ok("key: Home", _pos < 0.05, $"{_pos:0.###}");

            await MenuTests();

            // ---- playing: picture and sound clock run together
            var sw = System.Diagnostics.Stopwatch.StartNew(); _ticks = 0; _gap = 0; await Press(Key.Space); Ok("key: Space plays", _playing);
            double p1 = 0, slowest = 0, seen = 0; for (int i = 0; i < 40 && (p1 = OutNow) < 0.2; i++) { await Wait(100); slowest = Math.Max(slowest, sw.Elapsed.TotalSeconds - seen); seen = sw.Elapsed.TotalSeconds; }
            string began = $"at {p1:0.00} s after {sw.Elapsed.TotalSeconds:0.00} s, longest wait for 0.1 s: {slowest:0.00} s, {_ticks} frames, longest time without one {_gap:0.00} s"; sw.Restart(); await Wait(1000); double dt = OutNow - p1, real = sw.Elapsed.TotalSeconds;
            Ok("plays in real time", Math.Abs(dt - real) < 0.25, $"{dt:0.00} s in {real:0.00} s; {began}");
            Ok("music plays with it", _mp3Path == null || _mp3.Playing && Math.Abs(_mp3.Position.TotalSeconds - OutNow) < 0.35, $"music {_mp3.Position.TotalSeconds:0.00} · video {OutNow:0.00}");
            Pic("03_playing");
            await Press(Key.Space); Ok("key: Space pauses", !_playing);
            await PauseTests();

            // ---- a sound track that is shorter than the picture
            var shortClip = Path.Combine(_mt, "short-sound.mp4");
            using (var ff = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FF.FFmpeg, ["-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=5", "-f", "lavfi", "-i", "sine=d=1", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", shortClip]) { CreateNoWindow = true })) await ff.WaitForExitAsync();
            var fp = new FFPlayer(new System.Windows.Controls.Image(), 320); fp.Open(shortClip, await FF.Probe(shortClip)); fp.Play();
            for (var end = DateTime.UtcNow.AddSeconds(3.5); DateTime.UtcNow < end; await Wait(20)) fp.Update();
            Ok("the picture goes on when its sound has ended", fp.Position.TotalSeconds is > 2.2 and < 3.7, $"{fp.Position.TotalSeconds:0.00} s"); fp.Close();

            // ---- timeline
            await Click(Tl(2, TL.ViewTop + 8)); Ok("ruler click moves the playhead", Math.Abs(OutNow - 2) < 0.2, $"{OutNow:0.00}");
            double vy = TL.VidY + 20;
            await Click(Tl(4, vy)); Ok("click selects the clip", _selKind == SelKind.Seg && _sel == SegOps.IndexAt(_segs, OutToSrc(4)), $"{_selKind} {_sel}");
            int n0 = _segs.Count; Seek(OutToSrc(3)); await Wait(); await Press(Key.S); Ok("key: S splits", _segs.Count == n0 + 1, $"{n0} → {_segs.Count}");
            await Press(Key.Z, Cmd); Ok("key: undo with the main shortcut key", _segs.Count == n0, _segs.Count.ToString());
            var L = _layers.FirstOrDefault(l => l.Kind == LayerKind.Text);
            if (L != null)
            {
                TestLane(L); await Wait(200);
                double y = TL.LaneTop(L.Track) + Timeline.LaneH / 2, s0 = L.Start;
                await Click(Tl((L.Start + L.End) / 2, y)); Ok("click selects the layer", _selLayer == L, _selLayer?.Name ?? "none");
                await Drag(Tl((L.Start + L.End) / 2, y), Tl((L.Start + L.End) / 2 + 1.5, y));
                Ok("drag moves the layer", L.Start > s0 + 0.8, $"{s0:0.00} → {L.Start:0.00}");
                await Press(Key.Z, Cmd); Ok("undo puts it back", Math.Abs(L.Start - s0) < 0.01, $"{L.Start:0.00}");
                // right click and its menu
                await Click(Tl((L.Start + L.End) / 2, y), AInput.MouseButton.Right); await Wait(200);
                Ok("right click opens the menu", _openMenu is { IsOpen: true, ItemCount: > 5 }, _openMenu?.ItemCount.ToString() ?? "none"); Pic("04_layer_menu");
                _openMenu?.Close(); await Wait();
            }
            // wheel: main key + wheel zooms
            double pps = TL.Pps; this.MouseWheel(Tl(3, vy), new Avalonia.Vector(0, 1), Cmd); await Wait(); Ok("⌘ + wheel zooms the timeline", TL.Pps > pps * 1.05, $"{pps:0.0} → {TL.Pps:0.0}"); TL.Fit(); _fitMode = true; await Wait();

            // ---- preview: move and scale a layer with the mouse
            if (L != null)
            {
                Seek(OutToSrc((L.Start + L.End) / 2)); SelectLayer(L, false); await Wait(700);
                double x0 = L.X; var c = OverlayCanvas.TranslatePoint(new Point(L.X * OW, L.Y * OH), this);
                await Drag(c, new Point(c.X + 60, c.Y + 30)); Ok("preview: drag moves the text", L.X > x0 + 0.02, $"{x0:0.000} → {L.X:0.000}");
                await Press(Key.Z, Cmd);
            }

            // ---- right panel: slider, box, switch, list
            ClearSelection(); ShowInspectorTab(InspKind.Project, "color"); await Wait(300);
            var sl = FindAll<Slider>(PSat).First(); double v0 = PSat.Value;
            await Drag(At(sl), At(sl, 0.8)); Ok("slider drag changes saturation", PSat.Value > v0 + 0.1 && _g.Sat > 1.1, $"{v0} → {PSat.Value:0.00}"); Pic("05_color");
            Ok("one undo step", _undo.Count > 0); await Press(Key.Z, Cmd); Ok("undo: saturation back", Math.Abs(_g.Sat - v0) < 0.01, $"{_g.Sat:0.00}");
            var box = PSat.Box; await Click(box); Ok("click puts the cursor into the box", box.IsFocused);
            box.SelectAll(); this.KeyTextInput("40"); await Press(Key.Enter); Ok("typing a number and Enter", _g.Sat > 1.3, $"{box.Text} → {_g.Sat:0.00}"); await Press(Key.Z, Cmd);
            ShowInspectorTab(InspKind.Project, "general"); await Wait(200);
            await Click(ChkFlipH); Ok("switch: mirror", ChkFlipH.IsChecked == true); await Press(Key.Z, Cmd); Ok("undo: mirror off", ChkFlipH.IsChecked == false);

            // ---- splitter
            double w0 = MediaCol.ActualWidth; await Drag(At(MediaSplitter), new Point(At(MediaSplitter).X + 60, At(MediaSplitter).Y)); Ok("splitter widens the library", MediaCol.ActualWidth > w0 + 30, $"{w0:0} → {MediaCol.ActualWidth:0}");

            // ---- drag from the library onto the timeline
            ShowLibrary("text"); await Wait(500);
            int lc = _layers.Count; var tile = FindAll<Border>(MediaPanel).FirstOrDefault(b => b.Cursor == Cursors.Hand && b.Bounds.Height is > 40 and < 140 && b.IsEffectivelyVisible);
            if (tile != null) { await DragDropItem(At(tile), Tl(6, Timeline.LayTop + 10)); await Wait(500); Ok("a text dragged onto the timeline becomes a layer", _layers.Count == lc + 1, $"{lc} → {_layers.Count}"); await Press(Key.Z, Cmd); }
            else Ok("library tile found", false);
            // files from Finder
            var pic = Path.Combine(Path.GetDirectoryName(_clips[0].Path), "pic.png");
            if (File.Exists(pic))
            {
                lc = _layers.Count; var t = new AInput.DataTransfer(); var it = new AInput.DataTransferItem(); it.SetFile(await StorageProvider.TryGetFileFromPathAsync(new Uri(pic))); t.Add(it);
                var at = Tl(5, Timeline.LayTop + 10);
                foreach (var ty in new[] { AInput.Raw.RawDragEventType.DragEnter, AInput.Raw.RawDragEventType.DragOver, AInput.Raw.RawDragEventType.Drop }) { this.DragDrop(at, ty, t, DragDropEffects.Copy); await Wait(100); }
                await Wait(600); Ok("a picture dropped from Finder becomes a layer", _layers.Count == lc + 1, $"{lc} → {_layers.Count}");
                // the same onto the preview
                lc = _layers.Count; at = At(PreviewBorder);
                this.DragDrop(at, AInput.Raw.RawDragEventType.DragEnter, t, DragDropEffects.Copy); this.DragDrop(at, AInput.Raw.RawDragEventType.DragOver, t, DragDropEffects.Copy); await Wait(200);
                Ok("dragging over the preview shows where it goes", _prevGhost.IsVisible);
                this.DragDrop(at, AInput.Raw.RawDragEventType.Drop, t, DragDropEffects.Copy); await Wait(600); Ok("a picture dropped onto the preview becomes a layer", _layers.Count == lc + 1, $"{lc} → {_layers.Count}");
            }
            // ---- subtitles: a new line leaves the text of the others alone
            var before = _subs.Select(s => s.Text).ToList(); int un = _undo.Count;
            if (before.Count > 0)
            {
                ShowLibrary("subs"); await Wait(300); SelectSub(0, false); await Wait(300); Ok("selecting a subtitle changes nothing", _undo.Count == un, $"{un} → {_undo.Count}");
                InsertSub(1); await Wait(400); Ok("a new subtitle line keeps the others' text", _subs.Count == before.Count + 1 && before.All(x => _subs.Any(s => s.Text == x)), string.Join(" | ", _subs.Select(s => s.Text)));
                Keyboard.ClearFocus(); await Wait(); for (int i = 0; i < 5 && _subs.Count > before.Count; i++) { Undo(); await Wait(200); }
                Ok("undo removes it again", _subs.Count == before.Count, _subs.Count.ToString());
            }
            // ---- a box gives the keyboard up for good after Enter
            ClearSelection(); await Wait(200);   // with something selected the panel would go back to it
            ShowInspectorTab(InspKind.Project, "color"); await Wait(200); await Click(PSat.Box); await Press(Key.Enter); await Click(BtnAspect); for (int i = 0; i < 60 && _openMenu is not { IsOpen: true }; i++) await Wait(50); bool opened = _openMenu is { IsOpen: true }; _openMenu?.Close(); for (int i = 0; i < 60 && _openMenu is { IsOpen: true }; i++) await Wait(50); await Wait(); Ok("aspect menu opens and closes", opened && _openMenu is { IsOpen: false }, $"{opened}");
            Ok("after Enter the keyboard stays with the editor", Keyboard.FocusedElement is not TextBox, Keyboard.FocusedElement?.GetType().Name ?? "none");
            // ---- menu bar while typing
            await Wait(400); await Click(PSat.Box); if (!PSat.Box.IsFocused) await Click(PSat.Box); int nl = _layers.Count, ns = _segs.Count; MenuAction("selectAll"); MenuAction("delete"); await Wait(); Ok("menu bar: Delete while typing clears the box only", _layers.Count == nl && _segs.Count == ns && PSat.Box.Text == "", $"\"{PSat.Box.Text}\" focus {Keyboard.FocusedElement?.GetType().Name}"); await Press(Key.Escape); Keyboard.ClearFocus();
            // ---- trackpad: many small movements
            if (L != null)
            {
                Seek(OutToSrc((L.Start + L.End) / 2)); SelectLayer(L, false); await Wait(500); double sc = L.Scale, ro = L.Rotation; var c = OverlayCanvas.TranslatePoint(new Point(L.X * OW, L.Y * OH), this);
                for (int i = 0; i < 20; i++) this.MouseWheel(c, new Avalonia.Vector(0.05, 0.05)); await Wait(); Ok("trackpad: 20 small movements = one wheel step", Math.Abs(L.Scale / sc - 1.08) < 0.01, $"{L.Scale / sc:0.000}");
                for (int i = 0; i < 20; i++) this.MouseWheel(c, new Avalonia.Vector(0, 0.05), AInput.RawInputModifiers.Shift); await Wait(); Ok("trackpad with Shift: one turn step", Math.Abs(L.Rotation - ro - 5) < 0.01, $"{L.Rotation - ro:0.0}°");
                // ---- colour picker
                var pk = new ColorPickerPopup(BtnAspect, Colors.Red); pk.Open(); await Wait(400); Pic("06_colour_picker"); await Click(new Point(5, 400));   // a click beside it closes it
            }
            // lists
            ShowExportDialog(); await Wait(300); await Click(CbRes); await Wait(200); Ok("list opens", CbRes.IsDropDownOpen); Pic("06_export_list");
            await Press(Key.Down); await Press(Key.Enter); Ok("list: arrow and Enter choose, nothing is exported", !CbRes.IsDropDownOpen && CbRes.SelectedIndex == 1 && _exCts == null && !ExportOverlay.IsVisible, CbRes.SelectedIndex.ToString()); CbRes.SelectedIndex = 0; CbRes.IsDropDownOpen = false;
            Ok("AI tools that aren't there are not shown", FF.HasEsrgan || !CbUpscale.IsEffectivelyVisible);
            await Press(Key.Escape); Ok("Esc closes the export window", !ExportDlg.IsVisible);

            // ---- a short export from the window
            PushUndo("test"); _segs = new() { new Seg(3, 6) }; _sel = -1; RefreshAll(); await Wait(200);
            var outp = Path.Combine(_mt, "exported.mp4");
            ShowExportDialog(); await Wait(200); _exDir = _mt; TbExName.Text = "exported"; SelectTag(CbRes, "480"); await Wait(200);
            await Click(BtnExport); for (int i = 0; i < 300 && !BtnExClose.IsVisible; i++) await Wait(100);
            outp = _exOut ?? outp;
            var mi = File.Exists(outp) ? await FF.Probe(outp) : null;
            Ok("export from the window", mi != null && Math.Abs(mi.Duration - 3) < 0.15 && mi.Height == 480 && mi.HasAudio, mi == null ? ExTitle.Text + " " + ExError.Text : $"{mi.Duration:0.00} s {mi.Width}×{mi.Height} {mi.VCodec}/{mi.ACodec} {Path.GetFileName(outp)}"); Pic("07_export_done");
            await Click(BtnExClose);
        }

        byte[] Shown() { var b = (ABitmap)VideoImage.Source; var z = new byte[b.PixelSize.Width * b.PixelSize.Height * 4]; b.CopyPixels(z, b.PixelSize.Width * 4, 0); return z; }
        static double Diff(byte[] a, byte[] b) { if (a.Length != b.Length) return 999; double s = 0; for (int i = 0; i < a.Length; i += 7) s += Math.Abs(a[i] - b[i]); return s / (a.Length / 7); }

        /// <summary>After a pause the playhead is on the picture shown; steps go to its neighbours; playing on doesn't jump.</summary>
        async Task PauseTests()
        {
            double off = 0, moved = 0, jump = 0, sync = 0, next = 999, twoSteps = 0; int n = 0; string detail = "";
            var busy = typeof(FFPlayer).GetField("_decodingOne", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            // drawing without a screen happens on this thread too and goes before everything that waits (10 s on GitHub's Mac): what must happen in time goes before drawing
            Task Quick(Func<Task> what) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(what, Avalonia.Threading.DispatcherPriority.Send);
            async Task Settled() { for (int i = 0, quiet = 0; i < 1500 && quiet < 4; i++) { await Wait(20); quiet = (bool)busy.GetValue(Player) ? 0 : quiet + 1; } }   // the picture asked for has been decoded and shown
            async Task<byte[]> At(double t) { Seek(t); await Settled(); return Shown(); }
            // output seconds: plain places, and just before each cut and each new clip (the player jumps there)
            var starts = new List<double> { 0.3, 0.6 }; double end = OutTotal - 1.5;
            for (int i = 1; i < _segs.Count; i++) if (SegOps.OutTime(_segs, _segs[i].Start, _g) is var c && c > 0.5 && c < end) { starts.Add(c - 0.15); starts.Add(c - 0.03); }
            for (int k = 0; k < Math.Min(8, starts.Count); k++)
            {
                // on a picture: started between two, ffmpeg may double the first one and the playhead is one picture off after the pause (known, small)
                await At(Math.Round(OutToSrc(starts[k]) / FrameT) * FrameT);
                var sw0 = System.Diagnostics.Stopwatch.StartNew(); double before = OutNow, j0 = 0, began = 0, wall = 0, p = 0, pl = 0; bool was = false; string run = "";
                await Quick(async () =>
                {
                TogglePlay(); for (int i = 0; i < 400 && OutNow - before < 0.02; i++) await Wait(5);
                j0 = OutNow - before; began = sw0.Elapsed.TotalSeconds; jump = Math.Max(jump, j0 - began);
                if (starts[k] > 0.7) for (int i = 0; i < 100 && OutNow - before < 0.031 + (k % 2) * 0.13; i++) await Wait(5); else await Wait(260);   // near a jump: pause as soon as it has happened
                if (_mp3Path != null && _mp3.ClockRunning && Player.ClockRunning) sync = Math.Max(sync, Math.Abs(_mp3.Position.TotalSeconds - MusicClip.SongAt(OutNow, PMp3Off.Value, _mp3In)));
                was = _playing; wall = sw0.Elapsed.TotalSeconds; run = Player.ClockRunning ? $"picture {Player.ShownTime + CurOff:0.000}, sound {Player.SoundTime + CurOff:0.000}" : "no picture yet"; TogglePlay();
                p = _pos; pl = Player.Position.TotalSeconds + CurOff;
                });
                await Wait(k % 2 == 0 ? 700 : 60); double q = _pos; await Wait(30); moved = Math.Max(moved, Math.Abs(_pos - q)); await Settled(); var pic = Shown();
                double o1 = Diff(pic, await At(q)); off = Math.Max(off, o1);
                detail += $"\n        {k}: from {starts[k]:0.00}, first frames after {began:0.00} s (+{j0:0.000}); paused after {wall:0.00} s{(was ? "" : " NOT PLAYING")}: {run}, player {pl:0.000}, playhead {p:0.000} → {q:0.000}; difference {o1:0.00}";
                if (o1 > 0.6) detail += $", before {Diff(pic, await At(q - FrameT)):0.00}, after {Diff(pic, await At(q + FrameT)):0.00}";   // the picture that belongs to the playhead
                next = Math.Min(next, Diff(pic, await At(q + FrameT))); twoSteps = Math.Max(twoSteps, Diff(pic, await At(q))); n++;      // the one after it, and back
            }
            Ok("paused: the playhead stands on the picture shown", off < 0.6 && moved == 0, $"difference {off:0.00}, moved {moved:0.000} s, {n} pauses{detail}");
            Ok("one step forward is another picture, one back the same again", next > off + 0.1 && twoSteps < 0.6, $"{next:0.00} / {twoSteps:0.00}");
            Ok("playing on doesn't jump", jump < 0.06, $"{jump:0.000} s more than the time that passed"); Ok("music stays with the picture after pauses", sync < 0.5, $"{sync:0.000} s");
            // steps in quick succession, then play and pause: a picture that was still being decoded for a step must not appear afterwards
            double late = 0; for (int k = 0; k < 4; k++) { for (int i = 0; i < 4; i++) Step(FrameT * 8); await Quick(async () => { TogglePlay(); for (int i = 0; i < 600 && !Player.ClockRunning; i++) await Wait(10); await Wait(30); TogglePlay(); }); await Settled(); var pic = Shown(); late = Math.Max(late, Diff(pic, await At(_pos))); }
            Ok("a late picture of a step doesn't replace the paused one", late < 0.6, $"{late:0.00}");
            // without seeking in between: the running stream goes on
            await At(OutToSrc(0.5)); double a0 = 0, w0 = 0, el = 0;
            await Quick(async () => { TogglePlay(); for (int i = 0; i < 600 && OutNow < 0.9; i++) await Wait(10); TogglePlay(); a0 = OutNow; await Wait(900); var sw = System.Diagnostics.Stopwatch.StartNew(); TogglePlay(); await Wait(200); w0 = OutNow - a0; el = sw.Elapsed.TotalSeconds; TogglePlay(); });
            Ok("a long pause is not counted when playing on", w0 < el + 0.06, $"{w0:0.000} s in {el:0.000} s");
            await Press(Key.Home);
        }

        /// <summary>The menu bar, each key once, questions, and the buttons of the track headers.</summary>
        async Task MenuTests()
        {
            var bar = NativeMenu.GetMenu(this); var app = NativeMenu.GetMenu(Application.Current);
            string Heads(IEnumerable<NativeMenuItemBase> l) => string.Join(" | ", l.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).Select(i => i.Header));
            // on a Mac Avalonia adds the system's entries; here they are put in as it does
            if (!app.Items.OfType<NativeMenuItem>().Any(i => i.Header == Loc.T("mac.menu.services"))) { foreach (var h in new[] { "Services", "Hide Cutline", "Hide Others", "Show All", "Quit" }) app.Add(new NativeMenuItem(h)); MacMenu.Translate(Application.Current); }
            Ok("app menu in one language", Heads(app.Items) == string.Join(" | ", new[] { "about", "settings", "updates", "services", "hide", "hide_others", "show_all", "quit" }.Select(k => Loc.T("mac.menu." + k))), Heads(app.Items));
            Ok("File, Edit, View, Window, Help", Heads(bar.Items) == string.Join(" | ", new[] { "mac.menu.file", "mac.menu.edit", "mac.menu.view", "mac.menu.window", "main.help" }.Select(k => Loc.T(k))), Heads(bar.Items));
            var all = MacMenu.All(bar).Concat(MacMenu.All(app)).ToList(); var keyed = all.Where(i => i.Gesture != null).ToList();
            Ok("every key in the menus once, always with ⌘", keyed.Count > 18 && keyed.Select(i => i.Gesture).Distinct().Count() == keyed.Count && keyed.All(i => (i.Gesture.KeyModifiers & (AInput.KeyModifiers.Meta | AInput.KeyModifiers.Control)) != 0), string.Join(" ", keyed.Select(i => i.Header + "=" + i.Gesture)));
            void Choose(string head) => ((INativeMenuItemExporterEventsImplBridge)all.First(i => i.Header == head)).RaiseClicked();
            string undo = all.First(i => i.Gesture is { Key: AInput.Key.Z } g && (g.KeyModifiers & AInput.KeyModifiers.Shift) == 0).Header;
            // the same press arrives through the menu and through the window (or the other way round): it counts once
            double now = 1; var old = MacMenu.EventTime; MacMenu.EventTime = () => now;
            try
            {
                bool f0 = (ChkFlipH.IsChecked == true); int u0 = _undo.Count;
                ShowInspectorTab(InspKind.Project, "general"); await Wait(200); for (int i = 0; i < 4; i++) { await Click(ChkFlipH); await Wait(700); }
                int u1 = _undo.Count; now++; Choose(undo); await Press(Key.Z, Cmd); int u2 = _undo.Count; now++; await Press(Key.Z, Cmd); Choose(undo); await Wait(); int u3 = _undo.Count;
                Ok("⌘Z through menu and window counts once", u1 - u2 == 1 && u2 - u3 == 1, $"{u0} {u1} {u2} {u3}");
                now++; await Press(Key.Z, Cmd); now++; await Press(Key.Z, Cmd); Ok("two presses count twice", u3 - _undo.Count == 2, $"{u3} → {_undo.Count}"); Ok("back where it was", (ChkFlipH.IsChecked == true) == f0);
                HelpOverlay.IsVisible = true; now++; await Press(Key.W, Cmd); Ok("⌘W closes what lies on top", !HelpOverlay.IsVisible && IsVisible);
            }
            finally { MacMenu.EventTime = old; }
            // a new shortcut in Settings: also one that a menu entry has now
            _setTab = "keys"; ShowSettings(); await Wait(300); var kb = FindAll<Button>(SettingsOverlay).First(b => b.Content as string == KeyMap.Pretty("K")); await Click(kb);
            Choose(all.First(i => i.Gesture is { Key: AInput.Key.D }).Header); await Wait(); Ok("Settings records a ⌘ key, the menu doesn't take it", !RecordsKey && SettingsOverlay.IsVisible && _keyWarn.IsVisible, _keyWarn?.Text ?? ""); CloseSettings();
            // questions
            var q = Ask("?", "?", "Replace", "Cancel", true); await Wait(); await Press(Key.Enter); Ok("Return doesn't press what can't be undone", DialogOverlay.IsVisible && !q.IsCompleted); await Press(Key.Escape); Ok("Esc cancels", q.IsCompleted && !q.Result);
            q = Ask("?", "?", "OK", "Cancel"); await Wait(); await Press(Key.Enter); Ok("Return presses the main button otherwise", q.IsCompleted && q.Result);
            // track headers
            bool m0 = TL.MainMuted; var hb = TL.HeaderButtonCenter(Tracks.Main, "mute");
            await Click(TL.TranslatePoint(hb.Value, this)); Ok("speaker button of V1", TL.MainMuted != m0); await Click(TL.TranslatePoint(hb.Value, this)); Ok("and back", TL.MainMuted == m0);
        }

        void TestLane(OverlayLayer L) { TLVScroll.Offset = default; TL.ViewTop = 0; TL.Refresh(); }
        static IEnumerable<T> FindAll<T>(Avalonia.Visual v) where T : Avalonia.Visual => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<T>();
        ContextMenu _openMenu => System.Windows.Controls.ContextMenu.LastOpened;

        async Task AllScreens()
        {
            foreach (var (k, _, _, _) in LibTabs) { ShowLibrary(k); await Wait(k is "fx" or "trans" ? 1500 : 300); Pic("10_library_" + k); }
            ShowLibrary("media");
            foreach (var t in new[] { "general", "color", "audio", "tools" }) { ClearSelection(); ShowInspectorTab(InspKind.Project, t); await Wait(250); Pic("11_project_" + t); }
            SelectSegs(new[] { 0 }, 0); foreach (var t in new[] { "basic", "speed", "audio", "color" }) { ShowInspectorTab(InspKind.Clip, t); await Wait(250); Pic("12_clip_" + t); }
            foreach (var k in new[] { LayerKind.Text, LayerKind.Video })
                if (_layers.FirstOrDefault(l => l.Kind == k) is { } L)
                { Seek(OutToSrc(L.Start + 0.5)); SelectLayer(L, false); await Wait(900); foreach (var t in k == LayerKind.Text ? new[] { "text", "style", "anim" } : new[] { "basic", "speed", "audio", "color", "anim" }) { ShowInspectorTab(InspKind.Layer, t); await Wait(250); Pic($"13_{k}_{t}".ToLowerInvariant()); } }
            ClearSelection();
            foreach (var t in new[] { "general", "export", "keys", "preview", "look" }) { _setTab = t; ShowSettings(); await Wait(250); Pic("14_settings_" + t); }
            CloseSettings();
            ShowExportDialog(); await Wait(500); Pic("15_export"); ExAdvanced.IsVisible = true; await Wait(200); Pic("15_export_advanced"); await Press(Key.Escape);
            await Click(BtnProject); await Wait(200); Pic("16_project_menu"); _openMenu?.Close();
            await Click(BtnAspect); await Wait(200); Pic("17_aspect_menu"); _openMenu?.Close();
            _ = AskChoice(Loc.T("project.ask_save_title"), Loc.T("project.ask_save_text"), Loc.T("common.save"), Loc.T("project.dont_save"), Loc.T("common.cancel")); await Wait(200); Pic("18_question"); CloseDialog(0);
            _ = Ask(Loc.T("export.ask.exists_title"), Loc.F("export.ask.exists_text", "video.mp4"), Loc.T("export.ask.overwrite"), Loc.T("common.cancel"), true); await Wait(200); Pic("18_question_no_undo"); CloseDialog(0);
            Width = 1440; Height = 790; await Wait(500); Pic("19_macbook");
            Width = 1080; Height = 700; await Wait(500); Pic("19_small_window");
            foreach (var n in new[] { "notify", "update" }) { _shotDir = _mt; if (n == "notify") await NotifySelfTest(); else await UpdateSelfTest(); _shotDir = null; }
        }

        /// <summary>Pictures of the "export finished" card and of the update card.</summary>
        async Task NotifySelfTest()
        {
            var file = _clips[0].Path;
            foreach (var (f, tag) in new[] { (file, "video"), (_mp3Path, "mp3") })
            {
                if (f == null) continue;
                var t = new ExportToast(f, await FF.Probe(f), new FileInfo(f).Length);
                if (tag == "video") { await t.WaitThumb(8000); await Task.Delay(400); }
                CardShot(t, t.Visual, "notify_" + tag);
            }
        }
        Task UpdateSelfTest()
        {
            var t = new UpdateToast(new Creaps.Updates.UpdateInfo { Status = Creaps.Updates.UpdateStatus.Available, Version = "9.9.9", NotesEnglish = "## What's new\n- Faster export\n- A few fixes", NotesTurkish = "- Daha hızlı dışa aktarma\n- Birkaç düzeltme" });
            CardShot(t, t.Visual, "update");
            return Task.CompletedTask;
        }
        void CardShot(Window t, Control root, string name)
        {
            t.Content = null;
            var host = new Border { Child = root, Background = (Avalonia.Media.IBrush)FindResource("Bg4"), Width = 440, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            Root.Children.Add(host); Grid.SetRowSpan(host, 4); Root.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)host.Bounds.Width, (int)host.Bounds.Height, 96, 96, PixelFormats.Pbgra32); rtb.Render(host);
            ((ABitmap)rtb).Save(Path.Combine(_shotDir, name + "_" + Loc.Lang + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Root.Children.Remove(host);
        }
    }
}

// ---- names only the shared tests (Tests\, local) use
namespace System.Windows.Compat
{
    public static class TestExt
    {
        extension(Avalonia.Controls.ScrollViewer s)
        {
            public void ScrollToBottom() => s.ScrollToEnd();
            public double ViewportWidth => s.Viewport.Width;
        }
        extension(Avalonia.Controls.Control c) { public void BringIntoView() => Avalonia.Controls.ControlExtensions.BringIntoView(c); }
        extension(Keyboard) { public static void Focus(Avalonia.Controls.Control c) => c.Focus(); }
        extension(System.Windows.Media.VisualTreeHelper) { public static Avalonia.Rect GetDescendantBounds(Avalonia.Visual v) => new(v.Bounds.Size); }
        extension(System.Windows.Media.LogicalTreeHelper) { public static IEnumerable<object> GetChildren(AvaloniaObject o) => (o as Avalonia.LogicalTree.ILogical)?.LogicalChildren ?? Enumerable.Empty<object>(); }
    }
}
namespace System.Windows.Media.Imaging
{
    public abstract class MadeBitmap
    {
        protected ABitmap B;
        public int PixelWidth => B.PixelSize.Width; public int PixelHeight => B.PixelSize.Height;
        public void CopyPixels(byte[] b, int stride, int o) => B.CopyPixels(b, stride, o);
        public static implicit operator ABitmap(MadeBitmap m) => m.B;
    }
    public sealed class FormatConvertedBitmap : MadeBitmap { public FormatConvertedBitmap(ABitmap b, PixelFormat f, object pal, double a) => B = b; }
    public sealed class TransformedBitmap : MadeBitmap { public TransformedBitmap(ABitmap b, ScaleTransform s) => B = b.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(b.PixelSize.Width * s.ScaleX)), Math.Max(1, (int)Math.Round(b.PixelSize.Height * s.ScaleY)))); }
    public sealed class CroppedBitmap : MadeBitmap
    {
        public CroppedBitmap(RenderTargetBitmap r, Int32Rect c)
        {
            var b = (ABitmap)r; var buf = new byte[c.Width * c.Height * 4];
            b.CopyPixels(c, buf, c.Width * 4, 0);
            B = ABitmap.Create(c.Width, c.Height, 96, 96, PixelFormats.Pbgra32, null, buf, c.Width * 4);
        }
    }
}
