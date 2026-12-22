using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// Timeline. The external interface works in SOURCE time (parts, playhead, in/out, clip boundaries, subtitles);
/// layers, music and beats are in OUTPUT time. By default OUTPUT time is drawn on screen (magnetic main track like CapCut:
/// cut areas are invisible, a sped-up part looks proportionally shorter). OutputView = false: source time (cut areas as hatched gaps).
/// Screen ↔ time: X(source) / T(x) → source; XOut(output) / TOut(x) → output; XV / TV → view time (ruler).
public class Timeline : DrawnElement
{
    public const double Pad = 12, RulerH = 26;
    /// Row heights (UX round 1): if they do not fit in the timeline area they shrink together between the largest and smallest (FitRows; like CapCut).
    /// Static because there is a single timeline (tests read e.g. Timeline.LaneH). Main track: thumbnails (VidH) + audio strip (AudH); music ≥ 28.
    public static double VidH { get; private set; } = 62;
    public static double AudH { get; private set; } = 46;
    public static double MusH { get; private set; } = 32;
    /// Track header column on the left (name, eye, speaker, lock); the time axis starts to its right
#if MAC
    public const double HeaderW = 122;   // room for buttons that are large enough to hit
#else
    public const double HeaderW = 74;
#endif
    /// Left edge of the time axis (second 0, without scrolling)
    public const double Left = HeaderW + Pad;
    /// Layer tracks right below the ruler (above the main video); main track, audio and music below them
    public const double LayTop = RulerH + 6;
    public double VidY => LayTop + LanesH + (LayLanes > 0 ? 6 : 0);
    public double AudY => VidY + VidH + 6;
    public double MusY => AudY + AudH + 4;

    /// Duration: source duration (sum of clips). Scroll: view time (output seconds in output view).
    public double Duration, Pps = 50, Scroll, Fps = 30;
    public double Playhead;
    public double? In, Out;
    public List<Seg> Segs = new();
    /// Whole-video setting (speed): MainWindow passes its own object
    public Look G = new();
    /// true: output time (cut areas invisible); false: source time (Settings: "Show cut areas")
    public bool OutputView = true;
    /// Are layers linked to content (chain icon and tooltip on the bar)
    public bool LinkLayers = true;
    public int Selected = -1;
    public List<BitmapSource> Thumbs;
    // when joining, each clip's thumbnails and the clip boundaries
    public List<(double off, double dur, List<BitmapSource> imgs, double interval)> ThumbSets;
    public List<double> ClipBounds;
    public double ThumbInterval = 1, ThumbAspect = 16.0 / 9;
    public float[] Peaks;
    public double PeaksPerSec = 100, WaveGain = 1, PeakNorm = 1;
    public bool WaveMuted, Snap = true, Loading;
    public string MusicName;
    /// Beats (OUTPUT time): marks on the music strip, the magnet snaps to them too
    public List<double> Beats;
    /// Music strip (OUTPUT time)
    public double MusicA = -1, MusicB = -1;
    /// Music start (Mp3Offset: positive = starts at that second of the video, negative = starts from that second of the song)
    public double MusicOffset;
    /// Music strip being dragged: first real move (undo record), new start (live), released
    public event Action MusicDragBegin, MusicDragDone;
    public event Action<double> MusicOffsetDrag;
    /// Trimming the music from an edge (IP8, nle-21): left edge (true) / right edge (false), new visible start / end (output s, live)
    public event Action<bool, double> MusicTrimDrag;
    /// Trim limits: the start extends at most to the start of the song (MusicMinA), the end to the end of the song / end of the video when looping (MusicMaxB)
    public double MusicMinA, MusicMaxB = double.MaxValue;
    /// Waveform on the music strip (UX round 1): song peak values (100 per second), scale, skipped start of the song, duration, music volume
    public float[] MusicPeaks;
    public double MusicPeakNorm = 1, MusicIn, MusicSongDur, MusicVol = 1;
    double _mDownOut, _mOff0, _mA0, _mB0;
    public double HoverX = -1;
    public TimelineOverlay Overlay;

    // ---- selection (MainWindow single selection model: only one kind is selected at a time; multi-selection within one kind)
    /// Selected parts (Selected is primary; multiple with Ctrl / Shift)
    public HashSet<int> SelSegs = new();
    /// Music strip selected
    public bool MusicSel;
    /// Vertical scroll (top of the scroll area): the ruler is drawn at this height and always stays visible (nle-17)
    public double ViewTop;
    /// Track state (0.. layer track, −1 V1, −2 music); null = default
    public Func<int, TrackState> TrackStateOf;
    /// V1 speaker (is the video's audio off)
    public bool MainMuted;
    /// Where the magnet snapped (screen x; −1 none): the playhead layer draws a vertical line
    public double SnapX = -1;

    /// A track header button was clicked: (track, "hide" | "mute" | "lock")
    public event Action<int, string> TrackButton;
    /// Right-click on a track header
    public event Action<int> TrackContext;
    /// A layer bar was pressed (index, modifiers): MainWindow does the selection. false: no drag starts (locked track, removed from selection with Ctrl)
    public Func<int, ModifierKeys, bool> LayerPressed;
    /// A layer bar was clicked and released without dragging
    public event Action<int, ModifierKeys> LayerClicked;
    /// A part on the main track was clicked (part, modifiers)
    public event Action<int, ModifierKeys> SegClick;
    /// DD fix 2: a layer or part was clicked without dragging (clicked moment, source second; modifiers). Comes after LayerClicked / SegClick.
    public event Action<double, ModifierKeys> ItemClickAt;
    /// Click on empty space (selection cleared; kept if Ctrl / Shift is held)
    public event Action<ModifierKeys> EmptyClick;
    /// Box selection ended: (layer indexes, part indexes, modifiers)
    public event Action<List<int>, List<int>, ModifierKeys> BoxSelect;
    /// The music strip was clicked
    public event Action MusicClick;
    /// Right-click: empty layer track (track, output second), main track (source second, part), subtitle block, music strip
    public event Action<int, double> LaneContext;
    public event Action<double, int> SegContext;
    public event Action<int> SubContext;
    public event Action MusicContext;
    /// Vertical scroll request from the wheel (delta, wheel units)
    public event Action<double> VScroll;
    /// Short notification (e.g. locked track)
    public event Action<string> Notice;

    bool LaneLocked(int lane) => TrackStateOf?.Invoke(lane)?.Locked == true;
    bool LaneHidden(int lane) => TrackStateOf?.Invoke(lane)?.Hidden == true;
    bool LaneMuted(int lane) => TrackStateOf?.Invoke(lane)?.Muted == true;
    public bool MainLocked => TrackStateOf?.Invoke(Tracks.Main)?.Locked == true;

    /// Layer bar. On a video layer ClipDur > 0 (source duration): left trim stops at SrcIn ≥ 0, right trim at the end of the source;
    /// Alt + drag slides the source (slip). Audio: 0 no audio, 1 has audio, 2 muted (speaker icon on the bar).
    /// Peaks: audio peaks of the video layer's file (100 per second; audio-15), PeakNorm: waveform scale, Volume: layer volume (0–3).
    public class LayerBar { public List<BitmapSource> Thumbs; public double ThumbInterval = 1, SrcIn, Speed = 1, ClipDur; public BitmapSource Image; public List<double> Keys; public int Index, Lane, Audio; public double A, B; public string Name, Warn; public bool Sel, Hidden; public Color Color; public float[] Peaks; public double PeakNorm = 1, Volume = 1; }
    public List<LayerBar> LayerBars = new();
    public Func<double, double> SrcToOut, OutToSrc;
    public event Action<int, double, double> LayerTimeChanged;
    /// Alt + drag on a video layer (slip): only the source in point changes, Start/End fixed (index, new SrcIn)
    public event Action<int, double> LayerSlip;
    /// The current drag slides the video layer's content (Alt + drag)
    public bool LayerSlipping => _drag == Drag.LSlip;
    /// Moment the source ends on a video bar (output s; unlimited if not video): Start + (ClipDur − SrcIn) / Speed (same as LayerLink.VideoEnd)
    static double BarVideoEnd(LayerBar b, double a, double srcIn) => b.ClipDur > 0 ? a + Math.Max(0.1, (b.ClipDur - Math.Max(0, srcIn)) / Math.Max(0.01, b.Speed)) : double.MaxValue;
    /// Tooltip while trimming / sliding: "In 3.20 s · Duration 4.00 s · 2×"
    static string VideoTip(LayerBar b) => Loc.F("tl.video_tip", b.SrcIn.ToString("0.00", CultureInfo.InvariantCulture), (b.B - b.A).ToString("0.00", CultureInfo.InvariantCulture))
        + (Math.Abs(b.Speed - 1) > 1e-3 ? $"  ·  {b.Speed.ToString("0.##", CultureInfo.InvariantCulture)}×" : "");
    /// Layer track changed (while dragging) / drag ended
    public event Action<int, int> LayerTrackChanged;
    public event Action LayerDragDone;
    /// A layer bar started being dragged: first real move, before the change (index, is it a trim). For the undo record.
    public event Action<int, bool> LayerDragBegin;
    /// The current drag trims the layer's start (keyframes and the video layer's content are adjusted accordingly)
    public bool LayerTrimStart => _drag == Drag.LTrimS;
    /// Layer bars being dragged (indexes): horizontal moves apply the same shift to all
    public IReadOnlyList<int> DraggedLayers => _lGroup.Select(g => g.b.Index).ToList();
    /// Number of tracks to show (minimum; unused empty tracks are drop targets)
    public int TrackCount;
    /// Track highlighted while media is dragged (−1 none)
    public int DropLane = -1;
    public static double LaneH { get; private set; } = 52;
    /// Height of the empty drop strip at the top (thinner than occupied tracks; UX round 1)
    public static double EmptyLaneH { get; private set; } = 30;
    /// Is the top track empty (thin drop strip). Frozen while a layer is dragged (like the track layout): rows must not jump
    bool TopLaneCompact => LayLanes > 0 && (_freeze ? _topEmptyFrozen : !LayerBars.Any(b => b.Lane == LayLanes - 1));
    bool _topEmptyFrozen;
    /// Track height (the empty strip at the top is thin)
    public double LaneHeight(int lane) => lane == LayLanes - 1 && TopLaneCompact ? EmptyLaneH : LaneH;
    /// Total height of all layer tracks
    double LanesH => LayLanes == 0 ? 0 : LayLanes * LaneH - (TopLaneCompact ? LaneH - EmptyLaneH : 0);
    /// Top edge of a track on screen: the highest-numbered track on top, V2 right above the main video. A nonexistent upper track (new track) is above the top one.
    double LaneY(int lane)
    {
        int n = LayLanes;
        if (lane >= n) return LayTop - (lane - n + 1) * LaneH;
        double y = LayTop;
        for (int l = n - 1; l > lane; l--) y += LaneHeight(l);
        return y;
    }
    /// Track at height y; above the tracks LayLanes and up (new track), below them −1
    int RawLane(double y)
    {
        int n = LayLanes;
        if (y < LayTop) return n + (int)Math.Floor((LayTop - y) / LaneH);
        for (int l = n - 1; l >= 0; l--) if (y < LaneY(l) + LaneHeight(l)) return l;
        return -1;
    }

    /// Fits row heights to the area (avail: visible height). If they do not fit they stay at minimum size, vertical scrolling snaps to track boundaries.
    public void FitRows(double avail)
    {
        if (avail <= 0) return;
        int n = LayLanes;
        bool compact = TopLaneCompact;
        int full = Math.Max(0, n - (compact ? 1 : 0));
        double Need(double k) => NeedH(full, compact, n > 0, HasSubs, k);
        // k: 1 largest, 0 old smallest, −1 compact (DD fix 1: in a small window V1 + two upper tracks + music fit without scrolling)
        double lo = -1, hi = 1;
        if (Need(1) <= avail) lo = 1;
        else if (Need(-1) < avail) for (int i = 0; i < 24; i++) { double m = (lo + hi) / 2; if (Need(m) <= avail) lo = m; else hi = m; }
        double kk = lo;
        LaneH = Math.Round(Row(36, 52, 30, kk)); VidH = Math.Round(Row(40, 62, 32, kk)); AudH = Math.Round(Row(24, 46, 14, kk)); MusH = Math.Round(Row(28, 32, 24, kk)); EmptyLaneH = Math.Round(Row(26, 30, 18, kk));
    }

    /// Row size: k in 0…1 maps min…max, in −1…0 compact…min
    static double Row(double min, double max, double tight, double k) => k >= 0 ? min + (max - min) * k : min + (min - tight) * k;

    /// Total height of the rows (full: occupied layer track, compactTop: thin empty track on top, lanes: there are layer tracks, subs: subtitle row)
    public static double NeedH(int full, bool compactTop, bool lanes, bool subs, double k)
    {
        // FitRows rounds rows: the total uses the rounded sizes too (otherwise 1 px overflows and a scrollbar appears)
        static double R(double min, double max, double tight, double k) => Math.Round(Row(min, max, tight, k));
        double h = LayTop + full * R(36, 52, 30, k) + (compactTop ? R(26, 30, 18, k) : 0) + (lanes ? 6 : 0) + R(40, 62, 32, k) + 6 + R(24, 46, 14, k) + 4 + R(28, 32, 24, k) + 4;
        if (subs) h += SubH + 4;
        return h;
    }

    /// How much space the bottom-stuck block (music, subtitles) takes on screen (so a track scrolled into view is not hidden under it)
    public double BottomBlockH => HasBottomBlock ? BlockBottom - MusY + 4 : 0;
    int _lb; double _lA, _lB, _lDownOut, _lSrcIn0;
    // layer drag: waits until the threshold is passed; track layout frozen; bars moved together and their initial times; magnet candidates (output)
    bool _lPend, _freeze;
    int _dragLanes, _lLane0;
    double _downY;
    List<(LayerBar b, double a0, double b0)> _lGroup = new();
    List<double> _lSnaps = new();
    /// On release there will be an overlap on this track (dragged bar red dashed, tooltip says it will go to a track above)
    public bool DropClash;
    // box selection
    Point _boxA, _boxB;

    // subtitle strip (source time)
    public List<SubCue> Subs;
    public double SubOffset;
    public int SubSel = -1;
    public event Action<int> SubSelect;
    public event Action<int, double, double> SubTimeChanged;
    /// A subtitle block started being dragged: first real move, before the change (index, is it a trim)
    public event Action<int, bool> SubDragBegin;
    public const double SubH = 20;
    int _sb; double _sA, _sB, _sDownV;
    static readonly Color SubColor = Color.FromRgb(0xF2, 0xC9, 0x4C);
    /// Track count. Frozen while a layer is dragged (tracks-1): rows must not shift when tracks are added / removed during a drag
    int LayLanes => _freeze ? _dragLanes : Math.Max(TrackCount, LayerBars.Count == 0 ? 0 : LayerBars.Max(l => l.Lane) + 1);
    public int LaneCount => LayLanes;
    /// Layer track at this height (−1: not the track area)
    public int LaneAt(double y) => LayLanes == 0 || y < LayTop - 2 || y >= LayTop + LanesH ? -1 : Math.Clamp(RawLane(Math.Max(LayTop, y)), 0, LayLanes - 1);
    /// Top edge of a layer track on screen (for tests and media drops)
    public double LaneTop(int lane) => LaneY(lane);
    double SubY => MusY + MusH + 4;
    bool HasSubs => Subs != null && Subs.Count > 0;

    /// UX round 2: bottom edge of the visible area (TLVScroll: scroll + visible height; 0 = unknown). Music and subtitle rows STICK to the bottom:
    /// with many tracks, even if they are further down they are drawn and clicked at the bottom of the visible area. Geometry (MusY, SubY, Height, ScrollStops) DOES NOT CHANGE;
    /// only the drawing shifts up by StickShift, mouse points (OnMouse*) are mapped back with Unstick. Tests use the real coordinates.
    public double ViewBottom;
    double BlockBottom => (HasSubs ? SubY + SubH : MusY + MusH) + 4;
    bool HasBottomBlock => MusicName != null || HasSubs;
    public double StickShift => ViewBottom <= 0 || !HasBottomBlock ? 0 : Math.Max(0, Math.Min(BlockBottom - ViewBottom, MusY - (ViewTop + RulerH + 30)));
    /// Maps a screen (stuck) point to the real geometry; not mapped while a drag (layer, clip, box) is in progress
    public Point Unstick(Point p)
    {
        double ss = StickShift;
        if (ss <= 0 || p.Y < MusY - ss - 4 || p.Y >= MusY - 4) return p;
        if (_drag is not (Drag.None or Drag.Pending or Drag.MMove or Drag.MTrimS or Drag.MTrimE or Drag.SMove or Drag.STrimS or Drag.STrimE)) return p;
        return new Point(p.X, p.Y + ss);
    }
    static readonly Brush NameStrip = Fr(new SolidColorBrush(Color.FromArgb(0xA8, 0x0C, 0x0D, 0x10)));
    static readonly Brush StickyBg = Fr(new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)));
    static readonly Pen StickyPen = Fr(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), 1));

    /// Visible height (scroll area; given by MainWindow). Rows are fitted to it; if they do not fit, the bottom margin makes scrolling snap to track boundaries.
    public double AvailH;

    public void UpdateHeight()
    {
        if (AvailH > 0) FitRows(AvailH);
        double h = MusY + MusH + 4;
        if (HasSubs) h = SubY + SubH + 4;
        // if it does not fit: the bottom scroll margin should land on a track boundary (the top track never half under the ruler)
        if (AvailH > 0 && h > AvailH + 0.5)
        {
            double over = h - AvailH;
            foreach (var st in ScrollStops()) if (st >= over - 0.5) { h = AvailH + st; break; }
        }
        if (Math.Abs(Height - h) > 0.01 || double.IsNaN(Height)) Height = h;
    }

    /// Where vertical scrolling can settle: top edge of each track, the main track and the music right below the ruler
    public IEnumerable<double> ScrollStops()
    {
        for (int l = LayLanes - 1; l >= 0; l--) yield return LaneY(l) - LayTop;
        yield return VidY - LayTop;
        // UX round 2: the music row sticks to the bottom: no scroll stop where only the music is visible (all tracks scrolled above)
        if (!HasBottomBlock) yield return MusY - LayTop;
    }

    /// Nearest track boundary for vertical scrolling (at most max; max itself allowed)
    public double SnapScroll(double off, double max)
    {
        if (max <= 0.5) return 0;
        if (off >= max - 0.5) return max;
        double best = 0, bd = double.MaxValue;
        foreach (var st in ScrollStops().Append(max)) { if (st > max + 0.5) continue; double d = Math.Abs(st - off); if (d < bd) { bd = d; best = st; } }
        return Math.Min(best, max);
    }

    Rect SubRect(int i)
    {
        var c = Subs[i];
        double x0 = X(c.Start + SubOffset), x1 = X(c.End + SubOffset);
        return new Rect(x0, SubY, Math.Max(3, x1 - x0), SubH - 4);
    }

    int SubHit(Point p, double slack = 4)
    {
        if (!HasSubs || p.Y < SubY || p.Y > SubY + SubH) return -1;
        int best = -1; double bd = double.MaxValue;
        for (int i = 0; i < Subs.Count; i++)
        {
            var r = SubRect(i);
            if (p.X < r.Left - slack || p.X > r.Right + slack) continue;
            double d = p.X < r.Left ? r.Left - p.X : p.X > r.Right ? p.X - r.Right : 0;
            if (i == SubSel) d -= 1;
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    void DrawSubs(DrawingContext dc, double w)
    {
        if (!HasSubs) return;
        var lane = new Rect(Left, SubY, Math.Max(0, w - Left - Pad), SubH - 4);
        dc.DrawRoundedRectangle(SubLaneBg, null, lane, 4, 4);
        var c = SubColor;
        var fill = new SolidColorBrush(Color.FromArgb(0x38, c.R, c.G, c.B)); fill.Freeze();
        var fillS = new SolidColorBrush(Color.FromArgb(0x80, c.R, c.G, c.B)); fillS.Freeze();
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xC0, c.R, c.G, c.B)), 1); pen.Freeze();
        var penS = new Pen(new SolidColorBrush(c), 2); penS.Freeze();
        for (int i = 0; i < Subs.Count; i++)
        {
            var s = Subs[i];
            var r = SubRect(i);
            if (r.Right < 0 || r.Left > w) continue;
            bool sel = i == SubSel;
            dc.DrawRoundedRectangle(sel ? fillS : fill, sel ? penS : pen, r, 3, 3);
            if (r.Width > 24)
            {
                var ft = Txt(s.OneLine, 10, PillText);
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawText(ft, new Point(r.Left + 5, r.Top + r.Height / 2 - ft.Height / 2));
                dc.Pop();
            }
            if (sel)
            {
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(r.Left - 2, r.Top + 3, 4, r.Height - 6), 2, 2);
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(r.Right - 2, r.Top + 3, 4, r.Height - 6), 2, 2);
            }
        }
    }

    Rect BarRect(LayerBar b)
    {
        double x0 = XOut(b.A), x1 = XOut(b.B);
        return new Rect(x0, LaneY(b.Lane) + 3, Math.Max(6, x1 - x0), LaneHeight(b.Lane) - 6);
    }

    public event Action<double> Seek;
    /// Click on empty space: playhead moves there (playback does not stop)
    public event Action<double> Jump;
    /// A part edge started being dragged: first real move, before the change (a mere click opens no record)
    public event Action EditBegin;
    public event Action Edited;
    /// Edge / range drag ended (light refresh while dragging, full refresh at the end)
    public event Action EditEnd;
    /// A clip body was dragged and dropped on the main track: (clip order, new order)
    public event Action<int, int> ClipMoved;
    public event Action ViewChanged;
    public event Action<double> RulerContext;
    public event Action UserZoomed;

    enum Drag { None, Scrub, TrimS, TrimE, InF, OutF, Pending, Range, Pan, LMove, LTrimS, LTrimE, LSlip, SMove, STrimS, STrimE, Body, CMove, Box, Vol, MMove, MTrimS, MTrimE }
    Drag _drag;
    int _dragSeg;
    double _downX, _downT, _panScroll;
    bool _begun;               // a *Begin event was raised in this drag
    ModifierKeys _mods;        // modifier keys of the last mouse event (Alt: magnet temporarily off)
    // part edge trim: initial value, part speed, magnet candidates
    double _trimBase, _trimSp = 1, _trimLen0;
    List<double> _snapOut = new(), _snapSrc = new();
    // clip body: clicked part; move: clip, drop order
    int _bodySeg = -1, _moveClip = -1, _moveTo = -1;
    /// Info shown while dragging (trimmed duration); drawn by the playhead layer
    public string DragTip;
    public double DragTipX;
    /// Top edge of the tooltip (−1: above the main track)
    public double DragTipY = -1;

    // ---- brushes
    static readonly Brush TrackBg = Fr(new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)));
    static readonly Brush VidFallback = Fr(new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x26)));
    static readonly Brush GapShade = Fr(new SolidColorBrush(Color.FromArgb(0xD8, 0x0B, 0x0C, 0x0F)));
    static readonly Brush Hatch = MakeHatch();
    static readonly Brush WaveBrush = Fr(new SolidColorBrush(Color.FromRgb(0x5A, 0xB8, 0xFF)));
    static readonly Brush WaveMutedBrush = Fr(new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x4C)));
    static readonly Brush WaveClip = Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)));
    static readonly Brush LayerWave = Fr(new SolidColorBrush(Color.FromArgb(0xB0, 0x5A, 0xB8, 0xFF)));
    static readonly Brush LayerWaveMuted = Fr(new SolidColorBrush(Color.FromArgb(0x90, 0x6A, 0x70, 0x7C)));
    static readonly Pen VolLine = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xD2, 0x3F))), 1));
    static readonly Pen VolLineHot = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x3F))), 2));
    static readonly Pen SegPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF))), 1));
    /// Selected item: 2 px white frame + edge handles (UX round 1: a purple frame was faint)
    static readonly Pen SelPen = Fr(new Pen(Fr(new SolidColorBrush(Colors.White)), 2));
    /// Unselected layer bar: thin neutral frame (a colored frame looked selected)
    static readonly Pen BarPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))), 1));
    static readonly Brush HandleBrush = Fr(new SolidColorBrush(Colors.White));
    static readonly Brush IoFill = Fr(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xB5, 0x47)));
    static readonly Brush IoBrush = Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0xB5, 0x47)));
    static readonly Pen IoPen = Fr(new Pen(IoBrush, 1.2));
    static readonly Pen TickMajor = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0x4A, 0x50, 0x5C))), 1));
    static readonly Pen TickMinor = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0x2E, 0x33, 0x3C))), 1));
    static readonly Brush TickText = Fr(new SolidColorBrush(Color.FromRgb(0x7A, 0x81, 0x8E)));
    static readonly Brush PillBg = Fr(new SolidColorBrush(Color.FromArgb(0xB0, 0x0D, 0x0E, 0x11)));
    static readonly Brush PillText = Fr(new SolidColorBrush(Color.FromRgb(0xE7, 0xE9, 0xEE)));
    static readonly Brush SpeedBadge = Fr(new SolidColorBrush(Color.FromArgb(0xE0, 0x7B, 0x6C, 0xFF)));   // layer speed badge (accent purple)
    static readonly Brush MusicBrush = Fr(new SolidColorBrush(Color.FromArgb(0x50, 0x3D, 0xDC, 0x97)));
    static readonly Pen MusicPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97))), 1));
    static readonly Pen ClipPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))), 2));
    static readonly Pen CutPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0x5C, 0x6C))), 1.5) { DashStyle = Fr(new DashStyle(new double[] { 2, 2 }, 0)) });
    static readonly Brush CutMark = Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x6C)));
    static readonly Pen WarnPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x6C))), 1.5) { DashStyle = Fr(new DashStyle(new double[] { 3, 2 }, 0)) });
    static readonly Brush GhostBrush = Fr(new SolidColorBrush(Color.FromArgb(0x50, 0x7B, 0x6C, 0xFF)));
    static readonly Pen GhostPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0xE0, 0xB4, 0xA9, 0xFF))), 1.5) { DashStyle = Fr(new DashStyle(new double[] { 4, 2 }, 0)) });
    static readonly Brush SubLaneBg = Fr(new SolidColorBrush(Color.FromArgb(0x30, 0xF2, 0xC9, 0x4C)));
    static readonly Brush MusicText = Fr(new SolidColorBrush(Color.FromRgb(0xB8, 0xF5, 0xD9)));
    static readonly Brush MusicMutedBrush = Fr(new SolidColorBrush(Color.FromArgb(0x28, 0x8A, 0x90, 0x9C)));
    static readonly Pen MusicSelPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0xB4, 0xFF, 0xDC))), 2));
    static readonly Brush MusicGrip = Fr(new SolidColorBrush(Color.FromArgb(0xE6, 0xE8, 0xFF, 0xF4)));
    static readonly Brush BoxFill = Fr(new SolidColorBrush(Color.FromArgb(0x26, 0x7B, 0x6C, 0xFF)));
    static readonly Pen BoxPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0xC0, 0xB4, 0xA9, 0xFF))), 1) { DashStyle = Fr(new DashStyle(new double[] { 3, 2 }, 0)) });
    static readonly Brush HeaderBg = Fr(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1B)));
    static readonly Brush HeaderRowBg = Fr(new SolidColorBrush(Color.FromRgb(0x1A, 0x1D, 0x23)));
    static readonly Brush RulerBg = Fr(new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1D)));
    static readonly Brush PanelBg = Fr(new SolidColorBrush(Color.FromRgb(0x15, 0x17, 0x1C)));
    static readonly Brush IconOn = Fr(new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD4)));
    static readonly Brush IconOff = Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x5C)));
    static readonly Pen StrikePen = Fr(new Pen(IconOff, 1.5));
    static readonly Brush LockHatch = MakeHatch(0x30, 0xB0, 0xB8, 0xC8);
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface FaceB = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface FaceIcons = new(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly double[] Steps = { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 };

    static Brush MakeHatch() => MakeHatch(0x22, 0xFF, 0x5C, 0x6C);
    static Brush MakeHatch(byte a, byte r, byte g0, byte b0)
    {
        var g = new GeometryGroup();
        g.Children.Add(new LineGeometry(new Point(0, 10), new Point(10, 0)));
        g.Children.Add(new LineGeometry(new Point(-1, 1), new Point(1, -1)));
        g.Children.Add(new LineGeometry(new Point(9, 11), new Point(11, 9)));
        var d = new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(a, r, g0, b0)), 1.2), g);
        var b = new DrawingBrush(d)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, 10, 10), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 10, 10), ViewboxUnits = BrushMappingMode.Absolute,
        };
        b.Freeze();
        return b.AsBrush();
    }

    public Timeline()
    {
        Height = MusY + MusH + 4;
        ClipToBounds = true;
        Focusable = true; FocusVisualStyle = null;   // clicking brings keyboard focus here (so shortcuts do not go to a text box)
        SizeChanged += (s, e) => { ClampView(); Refresh(); ViewChanged?.Invoke(); };
    }

    // ---- coordinates
    double Sp(Seg s) => OutputView ? SegOps.SpeedOf(s, G) : 1;
    /// Output duration (after cuts and speeds)
    public double OutTotal => SegOps.OutTotal(Segs, G);
    /// Length of the view: output duration in output view, source duration in source view
    public double ViewDuration => OutputView ? OutTotal : Duration;
    /// View time of a source time (in output view a cut area collapses to the cut point)
    public double ViewOf(double src) => OutputView ? SegOps.OutTime(Segs, src, G) : src;
    /// Source time of a view time (where two parts meet, the start of the next part)
    public double SrcOfView(double v) => OutputView ? (Segs.Count > 0 ? SegOps.SrcTime(Segs, v, G, true) : 0) : v;
    public double XV(double v) => Left + (v - Scroll) * Pps;
    public double TV(double x) => (x - Left) / Pps + Scroll;
    public double X(double t) => XV(ViewOf(t));
    public double T(double x) => SrcOfView(TV(x));
    /// On-screen position of an output time (layers, music, beats)
    public double XOut(double o) => OutputView ? XV(o) : X(Segs.Count > 0 ? SegOps.SrcTime(Segs, o, G, true) : o);
    /// Output time of an on-screen position
    public double TOut(double x) => OutputView ? TV(x) : SegOps.OutTime(Segs, Math.Clamp(T(x), 0, Duration), G);
    public double ViewSec => Math.Max(0.001, (ActualWidth - Left - Pad) / Pps);
    public double FitPps => ViewDuration > 0 && ActualWidth > Left + Pad ? (ActualWidth - Left - Pad) / ViewDuration : 50;
    public double MaxPps => Math.Max(FitPps * 1.01, 3000);
    /// Can zoom out a bit beyond fit: at the farthest 1.25× the content is visible (UX round 1; empty space at the end, for music / text)
    public double MinPps => FitPps * 0.8;

    public void ClampView()
    {
        Pps = Math.Clamp(Pps, MinPps, MaxPps);
        Scroll = Math.Clamp(Scroll, 0, Math.Max(0, ViewDuration + EndRoom - ViewSec));
    }

    /// How far (s) the view can scroll past the end of the video. Enabled while dragging from the library (to drop at the end), then 0.
    public double EndRoom;

    public void ZoomAt(double factor, double x)
    {
        double v = TV(x);
        Pps *= factor;
        Pps = Math.Clamp(Pps, MinPps, MaxPps);
        Scroll = v - (x - Left) / Pps;
        ClampView();
        Refresh();
        ViewChanged?.Invoke();
    }

    public void SetPps(double pps)
    {
        double center = ActualWidth / 2;
        double v = TV(center), ph = ViewOf(Playhead);
        if (ph >= Scroll && ph <= Scroll + ViewSec) { v = ph; center = XV(ph); }
        Pps = Math.Clamp(pps, MinPps, MaxPps);
        Scroll = v - (center - Left) / Pps;
        ClampView();
        Refresh();
        ViewChanged?.Invoke();
    }

    public void Fit() { Pps = FitPps; Scroll = 0; Refresh(); ViewChanged?.Invoke(); }

    public void Refresh() { InvalidateVisual(); Overlay?.InvalidateVisual(); }

    double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;
    FormattedText Txt(string s, double size, Brush b, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? FaceB : Face, Fs(size), b, Dip);

    /// Output starts of the parts (last element: output duration); source starts in source view
    double[] SegViews()
    {
        var so = new double[Segs.Count + 1];
        if (!OutputView) { for (int i = 0; i < Segs.Count; i++) so[i] = Segs[i].Start; so[Segs.Count] = Segs.Count > 0 ? Segs[^1].End : 0; return so; }
        double acc = 0;
        for (int i = 0; i < Segs.Count; i++) { so[i] = acc; acc += Segs[i].Len / Sp(Segs[i]); }
        so[Segs.Count] = acc;
        return so;
    }

    /// On-screen edges of part i
    (double a, double b) SegX(int i)
    {
        if (!OutputView) return (X(Segs[i].Start), X(Segs[i].End));
        double a = ViewOf(Segs[i].Start);
        return (XV(a), XV(a + Segs[i].Len / Sp(Segs[i])));
    }

    BitmapSource ThumbAt(double t)
    {
        if (ThumbSets != null && ThumbSets.Count > 0)
        {
            foreach (var ts in ThumbSets)
            {
                if (t < ts.off || t >= ts.off + ts.dur) continue;
                return ts.imgs[Math.Clamp((int)Math.Floor((t - ts.off) / ts.interval), 0, ts.imgs.Count - 1)];
            }
            return null;
        }
        if (Thumbs != null && Thumbs.Count > 0) return Thumbs[Math.Clamp((int)Math.Floor(t / ThumbInterval), 0, Thumbs.Count - 1)];
        return null;
    }

    // ---------------------------------------------------------------- drawing
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawRoundedRectangle(TrackBg, null, new Rect(Left, VidY, Math.Max(0, w - Left - Pad), VidH), 6, 6);
        dc.DrawRoundedRectangle(TrackBg, null, new Rect(Left, AudY, Math.Max(0, w - Left - Pad), AudH), 6, 6);
        if (Duration <= 0) return;

        // content must not overflow under the track headers
        dc.PushClip(new RectangleGeometry(new Rect(HeaderW, 0, Math.Max(0, w - HeaderW), Math.Max(0, h))));
        var so = SegViews();
        double x0 = XV(0), x1 = XV(ViewDuration);
        double cx0 = Math.Max(Left, x0), cx1 = Math.Min(w - Pad, x1);
        if (cx1 > cx0)
        {
            DrawThumbs(dc, so, x0, cx0, cx1);
            DrawWave(dc, so, cx0, cx1);
            if (OutputView) DrawCutMarks(dc, so, cx0, cx1);
            else
                foreach (var (a, b) in SegOps.Gaps(Segs, Duration))
                {
                    // dropped regions (source view)
                    double ga = Math.Max(cx0, X(a)), gb = Math.Min(cx1, X(b));
                    if (gb <= ga) continue;
                    var r = new Rect(ga, VidY, gb - ga, AudY + AudH - VidY);
                    dc.DrawRectangle(GapShade, null, r);
                    dc.DrawRectangle(Hatch, null, r);
                }
        }

        // in/out
        if (In.HasValue || Out.HasValue)
        {
            double ia = X(In ?? 0), ob = X(Out ?? Duration);
            if (ob > ia)
                dc.DrawRectangle(IoFill, null, new Rect(ia, RulerH, ob - ia, AudY + AudH - RulerH));
            if (In.HasValue) dc.DrawLine(IoPen, new Point(ia, ViewTop + 2), new Point(ia, AudY + AudH));
            if (Out.HasValue) dc.DrawLine(IoPen, new Point(ob, ViewTop + 2), new Point(ob, AudY + AudH));
        }

        // parts
        for (int i = 0; i < Segs.Count; i++)
        {
            var s = Segs[i];
            double sa = XV(so[i]), sb = OutputView ? XV(so[i + 1]) : XV(s.End);
            if (sb < 0 || sa > w) continue;
            bool sel = i == Selected || SelSegs.Contains(i);
            var r = new Rect(sa + 0.75, VidY + 0.75, Math.Max(1, sb - sa - 1.5), AudY + AudH - VidY - 1.5);
            dc.DrawRoundedRectangle(null, sel ? SelPen : SegPen, r, 5, 5);
            if (sb - sa > 34)
            {
                string badge = (s.Speed.HasValue && Math.Abs(s.Speed.Value - 1) > 1e-3 ? $"  {s.Speed.Value:0.##}×" : "") + (s.Reverse ? "  " + Loc.T("tl.badge.reverse") : "");   // audio state is shown in the audio strip (DrawWave)
                if (badge.Length == 0 && s.HasOverride) badge = "  ✦";
                var ft = Txt("#" + (i + 1) + badge, 10.5, PillText, true);
                double px = Math.Max(sa, Pad) + 6;
                if (px + ft.Width + 10 < sb)
                {
                    dc.DrawRoundedRectangle(PillBg, null, new Rect(px, VidY + 5, ft.Width + 10, ft.Height + 2), 4, 4);
                    dc.DrawText(ft, new Point(px + 5, VidY + 6));
                }
            }
            if (i == Selected && !MainLocked)
            {
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(sa - 3, VidY + VidH / 2 - 13, 6, 26), 3, 3);
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(sb - 3, VidY + VidH / 2 - 13, 6, 26), 3, 3);
            }
        }

        if (ClipBounds != null && cx1 > cx0)
            foreach (var cb in ClipBounds) { double bx = Math.Round(X(cb)) + 0.5; if (bx >= cx0 && bx <= cx1) dc.DrawLine(ClipPen, new Point(bx, VidY - 3), new Point(bx, AudY + AudH + 3)); }
        if (_drag == Drag.CMove) DrawGhost(dc);
        DrawTransMarks(dc, cx0, cx1);
        DrawLayerBars(dc);
        // UX round 2: music / subtitles stuck to the bottom (StickShift): dark background over the tracks beneath, then the shifted drawing
        double stick = StickShift;
        if (stick > 0)
        {
            double top = MusY - stick - 4;
            dc.DrawRectangle(StickyBg, null, new Rect(0, top, w, Math.Max(0, ViewBottom - top)));
            dc.DrawLine(StickyPen, new Point(0, top + 0.5), new Point(w, top + 0.5));
            dc.PushTransform(new TranslateTransform(0, -stick));
        }
        DrawSubs(dc, w);

        // music (output time)
        if (MusicName != null && MusicB > MusicA)
        {
            double ma = Math.Max(Left, XOut(MusicA)), mb = Math.Min(w - Pad, XOut(MusicB));
            if (mb > ma)
            {
                var r = new Rect(ma, MusY, mb - ma, MusH);
                bool mm = LaneMuted(Tracks.Music);
                dc.DrawRoundedRectangle(mm ? MusicMutedBrush : MusicBrush, MusicSel ? MusicSelPen : MusicPen, r, 4, 4);
                DrawMusicWave(dc, r, mm);
                // edge handles when selected (trimmed from the edges; nle-21)
                if (MusicSel && r.Width > 24)
                    foreach (double gx in new[] { r.Left + 2, r.Right - 6 })
                        dc.DrawRoundedRectangle(MusicGrip, null, new Rect(gx, MusY + 4, 4, Math.Max(4, MusH - 8)), 2, 2);
                var ft = Txt("♪  " + MusicName + (mm ? "  (" + Loc.T("tl.muted") + ")" : ""), 10.5, MusicText);
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawRoundedRectangle(PillBg, null, new Rect(ma + 5, MusY + 3, ft.Width + 10, ft.Height + 2), 4, 4);
                dc.DrawText(ft, new Point(ma + 10, MusY + 4));
                dc.Pop();
            }
        }
        if (Beats != null)
        {
            var bp = new Pen(new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xD2, 0x3F)), 1.5); bp.Freeze();
            foreach (var bt in Beats)
            {
                double bx = Math.Round(XOut(bt)) + 0.5;
                if (bx < Left || bx > w - Pad) continue;
                dc.DrawLine(bp, new Point(bx, MusY - 2), new Point(bx, MusY + MusH + 2));
            }
        }
        if (stick > 0) dc.Pop();
        if (_drag == Drag.Box)
        {
            var br = RectOf(_boxA, _boxB);
            dc.DrawRectangle(BoxFill, BoxPen, br);
        }
        dc.Pop();

        DrawHeaders(dc, w);
        DrawRuler(dc, w);   // on top: visible during vertical scrolling too
        if (In.HasValue) DrawFlag(dc, X(In.Value), true);
        if (Out.HasValue) DrawFlag(dc, X(Out.Value), false);
    }

    void DrawThumbs(DrawingContext dc, double[] so, double x0, double cx0, double cx1)
    {
        dc.PushClip(new RectangleGeometry(new Rect(cx0, VidY, cx1 - cx0, VidH), 6, 6));
        dc.DrawRectangle(VidFallback, null, new Rect(cx0, VidY, cx1 - cx0, VidH));
        bool any = ThumbSets?.Count > 0 || Thumbs?.Count > 0;
        double tw = VidH * ThumbAspect;
        if (any && OutputView)
        {
            // each part starts from its own start; in a fast part frames are sparser in the source
            for (int i = 0; i < Segs.Count; i++)
            {
                var s = Segs[i];
                double sa = XV(so[i]), sb = XV(so[i + 1]);
                if (sb <= cx0 || sa >= cx1 || sb - sa < 0.5) continue;
                double ca = Math.Max(sa, cx0), cb = Math.Min(sb, cx1);
                dc.PushClip(new RectangleGeometry(new Rect(ca, VidY, cb - ca, VidH)));
                double sp = Sp(s);
                for (double x = sa + Math.Floor((ca - sa) / tw) * tw; x < cb; x += tw)
                {
                    double t = Math.Clamp(s.Start + (x + tw / 2 - sa) / Pps * sp, s.Start, Math.Max(s.Start, s.End - 1e-4));
                    var img = ThumbAt(t);
                    if (img != null) dc.DrawImage(img, new Rect(x, VidY, tw, VidH));
                }
                dc.Pop();
            }
        }
        else if (any)
        {
            double start = x0 + Math.Floor((cx0 - x0) / tw) * tw;
            for (double x = start; x < cx1; x += tw)
            {
                var img = ThumbAt(T(x + tw / 2));
                if (img != null) dc.DrawImage(img, new Rect(x, VidY, tw, VidH));
            }
        }
        else if (Loading)
        {
            var ft = Txt(Loc.T("tl.thumbs_loading"), 11, TickText);
            dc.DrawText(ft, new Point(cx0 + 10, VidY + VidH / 2 - ft.Height / 2));
        }
        dc.Pop();
    }

    /// Main track audio gain (source second): the part's own level, muted part 0, dropped area 1 (audio-3). Used by the waveform and the volume line.
    public double WaveGainAt(double src)
    {
        int i = SegOps.IndexAt(Segs, src);
        return i < 0 ? 1 : Segs[i].Eff(G).Volume;
    }

    /// Height of the volume line (0 bottom, 1 top): 0–100% bottom 60%, 100–300% top 40% (as in CapCut, 100% above the middle)
    public static double VolFrac(double v) => v <= 1 ? 0.6 * Math.Max(0, v) : 0.6 + 0.4 * Math.Min(1, (v - 1) / 2);
    public static double FracVol(double f) => f <= 0.6 ? Math.Max(0, f) / 0.6 : 1 + Math.Min(1, (f - 0.6) / 0.4) * 2;
    /// Screen y of part i's volume line
    public double VolLineY(int i) => AudY + AudH - 4 - (AudH - 8) * VolFrac(Segs[i].Mute ? 0 : Segs[i].Eff(G).Volume);

    /// Volume line being dragged (part, new level 0–3). MainWindow writes it to all selected parts (one undo step).
    public event Action<int, double> SegVolumeDrag;
    int _volSeg = -1;

    /// Is point p over a part's volume line (±4 px, away from edge handles): part index, otherwise −1
    public int VolLineHit(Point p)
    {
        if (MainLocked || p.Y < AudY || p.Y > AudY + AudH || Segs.Count == 0) return -1;
        var so = SegViews();
        for (int i = 0; i < Segs.Count; i++)
        {
            double sa = XV(so[i]), sb = OutputView ? XV(so[i + 1]) : XV(Segs[i].End);
            if (p.X < sa + 8 || p.X > sb - 8 || sb - sa < 24) continue;
            if (Math.Abs(p.Y - VolLineY(i)) <= 4) return i;
        }
        return -1;
    }

    void DrawWave(DrawingContext dc, double[] so, double cx0, double cx1)
    {
        dc.PushClip(new RectangleGeometry(new Rect(cx0, AudY, cx1 - cx0, AudH), 6, 6));
        if (Peaks != null && Peaks.Length > 0)
        {
            double mid = AudY + AudH / 2, amp = AudH / 2 - 3;
            // each column: peak × that part's own level (audio-3). A muted part (or muted V1) is gray and full height: there is audio but it is not heard.
            var cols = new List<(double x, double v, bool muted, bool clip)>();
            const double step = 2;
            int si = 0;
            for (double x = cx0; x <= cx1 + step; x += step)
            {
                float m = 0;
                double a, b, gain = 1;
                bool ok = true, muted = WaveMuted;
                if (OutputView)
                {
                    // source equivalent of this pixel range (without crossing the part boundary)
                    double v0 = TV(x), v1 = TV(x + step);
                    while (si < Segs.Count && so[si + 1] <= v0) si++;
                    if (si >= Segs.Count) { ok = false; a = b = 0; }
                    else
                    {
                        var s = Segs[si]; double sp = Sp(s);
                        a = s.Start + Math.Max(0, v0 - so[si]) * sp;
                        b = s.Start + (Math.Min(v1, so[si + 1]) - so[si]) * sp;
                        if (s.Mute) muted = true; else gain = s.Eff(G).Volume;
                    }
                }
                else
                {
                    a = T(x); b = T(x + step);
                    int i = SegOps.IndexAt(Segs, a);
                    if (i >= 0) { if (Segs[i].Mute) muted = true; else gain = Segs[i].Eff(G).Volume; }
                }
                if (ok)
                {
                    int ia = (int)(a * PeaksPerSec), ib = (int)Math.Ceiling(b * PeaksPerSec);
                    ia = Math.Clamp(ia, 0, Peaks.Length - 1); ib = Math.Clamp(ib, ia + 1, Peaks.Length);
                    for (int i = ia; i < ib; i++) if (Peaks[i] > m) m = Peaks[i];
                }
                if (muted) gain = 1;
                cols.Add((Math.Min(x, cx1), Math.Min(1, m * PeakNorm * gain), muted, !muted && m * gain > 1));
            }
            // adjacent columns of the same kind (heard / muted) form one shape
            int k = 0;
            while (k < cols.Count)
            {
                int e = k;
                while (e + 1 < cols.Count && cols[e + 1].muted == cols[k].muted) e++;
                var top = new List<Point>();
                for (int i = k; i <= Math.Min(cols.Count - 1, e + 1); i++) top.Add(new Point(cols[i].x, mid - Math.Max(0.6, cols[i].v * amp)));
                if (top.Count >= 2)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(top[0], true, true);
                        ctx.PolyLineTo(top, false, false);
                        var bottom = new List<Point>(top.Count);
                        for (int i = top.Count - 1; i >= 0; i--) bottom.Add(new Point(top[i].X, 2 * mid - top[i].Y));
                        ctx.PolyLineTo(bottom, false, false);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(cols[k].muted ? WaveMutedBrush : WaveBrush, null, geo);
                }
                k = e + 1;
            }
            // areas clipping above 100%: top of the column red
            foreach (var c in cols)
                if (c.clip) { dc.DrawRectangle(WaveClip, null, new Rect(c.x, AudY + 2, step, 3)); dc.DrawRectangle(WaveClip, null, new Rect(c.x, AudY + AudH - 5, step, 3)); }
        }
        else if (Loading)
        {
            var ft = Txt(Loc.T("tl.wave_loading"), 11, TickText);
            dc.DrawText(ft, new Point(cx0 + 10, AudY + AudH / 2 - ft.Height / 2));
        }
        // volume line (drag: level) and state badge: lowered "40%", boosted "150%", muted (red struck-through speaker)
        if (Segs.Count > 0 && Duration > 0)
            for (int i = 0; i < Segs.Count; i++)
            {
                var s = Segs[i];
                double sa = XV(so[i]), sb = OutputView ? XV(so[i + 1]) : XV(s.End);
                if (sb < cx0 || sa > cx1 || sb - sa < 6) continue;
                double vol = s.Eff(G).Volume;
                bool sel = i == Selected || SelSegs.Contains(i), hot = sel || i == _volSeg;
                if (sb - sa >= 24 && !MainLocked)
                {
                    double y = Math.Round(VolLineY(i)) + 0.5;
                    dc.DrawLine(hot ? VolLineHot : VolLine, new Point(Math.Max(cx0, sa + 4), y), new Point(Math.Min(cx1, sb - 4), y));
                }
                bool changed = s.Mute || Math.Abs(vol - 1) > 0.005;
                if (!changed || sb - sa < 30) continue;
                string glyph = s.Mute || vol <= 0.001 ? "\uE74F" : vol < 1 ? "\uE993" : "\uE995";
                var ic = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceIcons, 10, s.Mute ? CutMark : PillText, Dip);
                var ft = Txt(s.Mute ? Loc.T("tl.muted") : Loc.F("tl.pct", vol * 100), 9.5, s.Mute ? CutMark : PillText, true);
                double bx = Math.Max(sa, cx0) + 5, bw = ic.Width + ft.Width + 13;
                if (bx + bw > sb - 4) { ft = null; bw = ic.Width + 8; }
                if (bx + bw > sb - 2) continue;
                dc.DrawRoundedRectangle(PillBg, null, new Rect(bx, AudY + 3, bw, 15), 4, 4);
                dc.DrawText(ic, new Point(bx + 4, AudY + 3 + (15 - ic.Height) / 2));
                if (ft != null) dc.DrawText(ft, new Point(bx + ic.Width + 8, AudY + 3 + (15 - ft.Height) / 2));
            }
        dc.Pop();
    }

    static readonly Brush MusicWaveBrush = Fr(new SolidColorBrush(Color.FromArgb(0xB0, 0x3D, 0xDC, 0x97)));
    static readonly Brush MusicWaveMuted = Fr(new SolidColorBrush(Color.FromArgb(0x70, 0x8A, 0x90, 0x9C)));

    /// Waveform of the music strip: output time of each screen column → song time (MusicClip.SongAt; wraps around when looping)
    void DrawMusicWave(DrawingContext dc, Rect r, bool muted)
    {
        if (MusicPeaks is not { Length: > 0 } pk || r.Width < 6) return;
        double mid = r.Top + r.Height / 2, amp = r.Height / 2 - 2;
        double gain = muted ? 1 : Math.Min(3, Math.Max(0, MusicVol));
        var top = new List<Point>();
        for (double x = r.Left; x <= r.Right; x += 2)
        {
            double o0 = TOut(x), o1 = TOut(Math.Min(r.Right, x + 2));
            double s0 = MusicClip.SongAt(o0, MusicOffset, MusicIn), s1 = MusicClip.SongAt(o1, MusicOffset, MusicIn);
            if (MusicSongDur > 0.5 && s0 >= MusicSongDur) { s0 %= MusicSongDur; s1 = s0 + Math.Max(0, (o1 - o0)); }
            int ia = Math.Clamp((int)(s0 * 100), 0, pk.Length - 1), ib = Math.Clamp((int)Math.Ceiling(s1 * 100), ia + 1, pk.Length);
            float m = 0;
            for (int i = ia; i < ib; i++) if (pk[i] > m) m = pk[i];
            top.Add(new Point(Math.Min(x, r.Right), mid - Math.Max(0.5, Math.Min(1, m * MusicPeakNorm * gain) * amp)));
        }
        if (top.Count < 2) return;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(top[0], true, true);
            ctx.PolyLineTo(top, false, false);
            var bottom = new List<Point>(top.Count);
            for (int i = top.Count - 1; i >= 0; i--) bottom.Add(new Point(top[i].X, 2 * mid - top[i].Y));
            ctx.PolyLineTo(bottom, false, false);
        }
        geo.Freeze();
        dc.PushClip(new RectangleGeometry(r, 4, 4));
        dc.DrawGeometry(muted ? MusicWaveMuted : MusicWaveBrush, null, geo);
        dc.Pop();
    }

    /// Cut areas in output view: dashed line and a small triangle on top (dropped content is there)
    void DrawCutMarks(DrawingContext dc, double[] so, double cx0, double cx1)
    {
        for (int i = 0; i <= Segs.Count; i++)
        {
            bool cut = i == 0 ? Segs.Count > 0 && Segs[0].Start > 1e-3
                : i == Segs.Count ? Segs[^1].End < Duration - 1e-3
                : Segs[i].Start > Segs[i - 1].End + 1e-3;
            if (!cut) continue;
            double x = Math.Round(XV(so[i])) + 0.5;
            if (x < cx0 - 1 || x > cx1 + 1) continue;
            dc.DrawLine(CutPen, new Point(x, VidY + 2), new Point(x, AudY + AudH - 2));
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(new Point(x - 4, VidY), true, true); c.LineTo(new Point(x + 4, VidY), true, false); c.LineTo(new Point(x, VidY + 5), true, false); }
            g.Freeze();
            dc.DrawGeometry(CutMark, null, g);
        }
    }

    static readonly Brush LaneBg = Freeze(new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)));
    static readonly Brush LaneBgDrop = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x7B, 0x6C, 0xFF)));
    static readonly Pen EmptyLanePen = MakeEmptyLanePen();
    static Pen MakeEmptyLanePen() { var p = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }; p.Freeze(); return p; }

    bool Outside(LayerBar b) => b.A >= OutTotal - 1e-3;

    void DrawLayerBars(DrawingContext dc)
    {
        // track backgrounds (V2 = right above the main video; higher numbers show on top). Names and buttons on the left (DrawHeaders)
        double w = ActualWidth;
        for (int l = 0; l < LayLanes; l++)
        {
            var lr = new Rect(HeaderW + 4, LaneY(l) + 2, Math.Max(0, w - HeaderW - 4 - Pad), LaneHeight(l) - 4);
            int lane = l;
            if (l != DropLane && !LayerBars.Any(b => b.Lane == lane))
            {
                // empty track = drop strip: dashed frame and hint (distinct from occupied tracks)
                dc.DrawRoundedRectangle(null, EmptyLanePen, lr, 4, 4);
                dc.DrawText(Txt(Loc.T("tl.drop_new_track"), 10.5, TickText), new Point(Math.Max(lr.Left + 10, XV(Scroll) + 10), lr.Top + (lr.Height - 14) / 2));
            }
            else dc.DrawRoundedRectangle(l == DropLane ? LaneBgDrop : LaneBg, null, lr, 4, 4);
            if (LaneLocked(l)) dc.DrawRectangle(LockHatch, null, lr);
        }
        if (LayerBars.Count == 0) return;
        double tot = OutTotal;
        bool dragging = _drag is Drag.LMove && !_lPend;
        foreach (var b in LayerBars)
        {
            var r = BarRect(b);
            if (r.Right < 0 || r.Left > w) continue;
            var c = b.Color;
            bool hid = b.Hidden || LaneHidden(b.Lane), locked = LaneLocked(b.Lane);
            var fill = new SolidColorBrush(Color.FromArgb((byte)(hid ? 0x18 : b.Sel ? 0x70 : 0x40), c.R, c.G, c.B));
            var pen = b.Sel ? SelPen : hid || locked ? new Pen(new SolidColorBrush(Color.FromArgb((byte)(hid ? 0x30 : 0x40), 0xFF, 0xFF, 0xFF)), 1) : BarPen;
            bool outside = b.A >= tot - 1e-3, warn = outside || b.Warn != null || (dragging && DropClash && b.Index == _lb);
            dc.DrawRoundedRectangle(fill, warn ? WarnPen : pen, r, 4, 4);
            if (b.Sel && !locked)
            {
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(r.Left - 2, r.Top + 3, 4, r.Height - 6), 2, 2);
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(r.Right - 2, r.Top + 3, 4, r.Height - 6), 2, 2);
            }
            // frames of the source on a video layer, the image itself on an image (a strip like the main track)
            if ((b.Thumbs?.Count > 0 || b.Image != null) && r.Width > 8)
            {
                dc.PushClip(new RectangleGeometry(r, 4, 4));
                var any = b.Image ?? b.Thumbs[0];
                double th = r.Height, tw = Math.Max(8, th * any.PixelWidth / Math.Max(1.0, any.PixelHeight));
                for (double x = r.Left; x < r.Right; x += tw)
                {
                    var img = b.Image;
                    if (img == null)
                    {
                        double o = TOut(x), src = b.SrcIn + Math.Max(0, o - b.A) * b.Speed;
                        img = b.Thumbs[Math.Clamp((int)(src / Math.Max(0.01, b.ThumbInterval)), 0, b.Thumbs.Count - 1)];
                    }
                    dc.DrawImage(img, new Rect(x, r.Top, tw, th));
                }
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(hid ? 0xA0 : 0x30), 0, 0, 0)), null, r);
                dc.Pop();
                dc.DrawRoundedRectangle(null, warn ? WarnPen : pen, r, 4, 4);
            }
            // audio waveform of a video layer (bottom strip): scaled by the layer volume, gray if muted (audio-15)
            if (b.ClipDur > 0 && b.Audio > 0 && b.Peaks is { Length: > 0 } pk && r.Width > 12)
            {
                double wb = r.Bottom - 2, wh = Math.Min(16, r.Height * 0.38);
                double gain = b.Audio == 2 ? 1 : Math.Min(3, b.Volume);
                var pts = new List<Point> { new(Math.Max(r.Left, 0), wb) };
                double xa = Math.Max(r.Left, HeaderW), xb = Math.Min(r.Right, w);
                for (double x = xa; x <= xb; x += 2)
                {
                    double o0 = TOut(x), o1 = TOut(x + 2);
                    double s0 = b.SrcIn + Math.Max(0, o0 - b.A) * b.Speed, s1 = b.SrcIn + Math.Max(0, o1 - b.A) * b.Speed;
                    int ia = Math.Clamp((int)(s0 * 100), 0, pk.Length - 1), ib = Math.Clamp((int)Math.Ceiling(s1 * 100), ia + 1, pk.Length);
                    float m = 0;
                    for (int i = ia; i < ib; i++) if (pk[i] > m) m = pk[i];
                    pts.Add(new Point(x, wb - Math.Max(0.5, Math.Min(1, m * b.PeakNorm * gain) * wh)));
                }
                pts.Add(new Point(xb, wb));
                if (pts.Count > 3)
                {
                    pts[0] = new Point(xa, wb);
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open()) { ctx.BeginFigure(pts[0], true, true); ctx.PolyLineTo(pts.Skip(1).ToList(), false, false); }
                    geo.Freeze();
                    dc.PushClip(new RectangleGeometry(r, 4, 4));
                    dc.DrawGeometry(b.Audio == 2 ? LayerWaveMuted : LayerWave, null, geo);
                    dc.Pop();
                }
            }
            if (b.Keys != null)
                foreach (var kt in b.Keys)
                {
                    if (kt < b.A - 1e-3 || kt > b.B + 1e-3) continue;   // a keyframe in a cut / trimmed section is outside the bar
                    double kx = XOut(kt), ky = r.Top + r.Height / 2;
                    var dg = new StreamGeometry();
                    using (var sg = dg.Open()) { sg.BeginFigure(new Point(kx, ky - 5), true, true); sg.LineTo(new Point(kx + 5, ky), true, false); sg.LineTo(new Point(kx, ky + 5), true, false); sg.LineTo(new Point(kx - 5, ky), true, false); }
                    dg.Freeze();
                    dc.DrawGeometry(Brushes.White, new Pen(new SolidColorBrush(c), 1), dg);
                }
            double textRight = r.Right;
            // UX round 2: the name comes first: icons are drawn only if at least ~44 px of the name (or all of it) fits
            var ft = Txt(string.Join(" ", (b.Name ?? "").Split((char)10, (char)13)), 10.5, PillText);
            double needText = Math.Min(ft.Width, 44) + 14;
            bool roomFor(double iconW) => textRight - iconW - r.Left >= needText;
            if (LinkLayers && r.Width > 30 && roomFor(16))
            {
                // chain: layer linked to the video (moves with the content on cuts)
                var ic = new FormattedText("\uE71B", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceIcons, 10, warn ? CutMark : PillText, Dip);
                double ix = r.Right - ic.Width - 6;
                dc.DrawText(ic, new Point(ix, r.Top + 4));
                textRight = ix - 2;
            }
            // video layer (IP4): speaker (struck through and red if muted) and speed badge "2×"
            if (b.ClipDur > 0 && r.Width > 40)
            {
                if (b.Audio > 0 && roomFor(16))
                {
                    var ic = new FormattedText(b.Audio == 2 ? "\uE74F" : "\uE767", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceIcons, 10, b.Audio == 2 ? CutMark : PillText, Dip);
                    double ix = textRight - ic.Width - 5;
                    if (ix > r.Left + 18) { dc.DrawText(ic, new Point(ix, r.Top + 4)); textRight = ix - 2; }
                    // lowered / boosted: "60%" (when muted the icon is enough)
                    if (b.Audio == 1 && Math.Abs(b.Volume - 1) > 0.005)
                    {
                        var vt = Txt(Loc.F("tl.pct", b.Volume * 100), 9.5, PillText, true);
                        if (textRight - vt.Width - 2 > r.Left + 18) { dc.DrawText(vt, new Point(textRight - vt.Width - 1, r.Top + 3)); textRight -= vt.Width + 3; }
                    }
                }
                if (Math.Abs(b.Speed - 1) > 1e-3)
                {
                    var st = Txt(b.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "×", 9.5, Brushes.White, true);
                    var pr = new Rect(textRight - st.Width - 10, r.Top + 3, st.Width + 8, st.Height + 1);
                    if (pr.Left > r.Left + 18 && roomFor(pr.Width + 2))
                    {
                        dc.DrawRoundedRectangle(SpeedBadge, null, pr, 4, 4);
                        dc.DrawText(st, new Point(pr.Left + 4, pr.Top + 0.5));
                        textRight = pr.Left - 2;
                    }
                }
            }
            // name: "…" if it does not fit, on a dark semi-transparent strip (readable over thumbnails too)
            double avail = textRight - r.Left - 12;
            if (avail >= 10)
            {
                ft.MaxTextWidth = avail; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
                double tw = Math.Min(ft.Width, avail);
                var nr = new Rect(r.Left + 3, r.Top + r.Height / 2 - ft.Height / 2 - 1, tw + 8, ft.Height + 2);
                dc.PushClip(new RectangleGeometry(r, 4, 4));
                dc.DrawRoundedRectangle(NameStrip, null, nr, 3, 3);
                dc.DrawText(ft, new Point(r.Left + 7, r.Top + r.Height / 2 - ft.Height / 2));
                dc.Pop();
            }
        }
    }

    // ---------------------------------------------------------------- track headers (left: name, eye, speaker, lock)
#if MAC
    const double BtnS = 28, RowB = 28;
    static double IconS(int track) => 14;
#else
    const double BtnS = 18, RowB = 15;
    static double IconS(int track) => track == Tracks.Music ? 10 : 11;
#endif
    /// Button on the right of a compact row: n from the right edge (0 = last)
    static Rect RowBtn(int n, double y, double h) => new(HeaderW - (n + 1) * Sz(16, RowB) - 2, y, RowB, h);
    /// n-th button of the lower row on a tall track
    static Rect LowBtn(int n, double y) => new(6 + n * Sz(20, BtnS), y, BtnS, BtnS);

    /// Header buttons of this track (screen rectangle, what it does). Layer track: eye, speaker, lock (none if the track is empty); V1: speaker, lock; music: speaker
    List<(Rect r, string what)> HeaderButtons(int track)
    {
        var l = new List<(Rect, string)>();
        if (track >= 0)
        {
            if (track >= LayLanes || !LayerBars.Any(b => b.Lane == track) && TrackStateOf?.Invoke(track) == null) return l;
            // on a compact track (UX round 1) the name on the left, buttons on the right of the same row; on a tall track the name on top, buttons below
            double lh = LaneHeight(track);
            if (lh < 46)
            {
                double bh = Math.Min(RowB, lh - 4), y = LaneY(track) + (lh - bh) / 2;
                l.Add((RowBtn(2, y, bh), "hide")); l.Add((RowBtn(1, y, bh), "mute")); l.Add((RowBtn(0, y, bh), "lock"));
            }
            else
            {
                double y = LaneY(track) + lh - BtnS - 5;
                l.Add((LowBtn(0, y), "hide")); l.Add((LowBtn(1, y), "mute")); l.Add((LowBtn(2, y), "lock"));
            }
        }
        else if (track == Tracks.Main)
        {
            // UX round 2: on a compact V1 the buttons are also on the right of the first row (visible even if the lower part is cut off by scrolling)
            if (AudY + AudH - VidY < 96) { double y0 = VidY + Sz(5, 0); l.Add((RowBtn(1, y0, RowB), "mute")); l.Add((RowBtn(0, y0, RowB), "lock")); }
            else
            {
                double y = Math.Min(VidY + 40, AudY + AudH - BtnS - 4);
                l.Add((LowBtn(0, y), "mute")); l.Add((LowBtn(1, y), "lock"));
            }
        }
        else if (track == Tracks.Music && MusicName != null)
            l.Add((new Rect(HeaderW - Sz(24, 30), MusY + MusH / 2 - Sz(8, Math.Min(RowB, MusH) / 2), Sz(16, RowB), Sz(16, Math.Min(RowB, MusH))), "mute"));
        return l;
    }

    /// Center of a track header button (tests: position differs in compact / tall layout). null if none.
    public Point? HeaderButtonCenter(int track, string what)
    {
        foreach (var (r, w) in HeaderButtons(track)) if (w == what) return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        return null;
    }

    /// In the header column: which track (layer track 0.., −1 V1, −2 music; int.MinValue none) and which button (null: not a button)
    public (int track, string what) HeaderHit(Point p)
    {
        if (p.X >= HeaderW || Duration <= 0 || p.Y < ViewTop + RulerH) return (int.MinValue, null);
        int track = int.MinValue;
        int lane = LaneAt(p.Y);
        if (lane >= 0 && p.Y >= LayTop) track = lane;
        else if (p.Y >= VidY - 4 && p.Y < AudY + AudH + 2) track = Tracks.Main;
        else if (MusicName != null && p.Y >= MusY - 2 && p.Y < MusY + MusH + 2) track = Tracks.Music;
        if (track == int.MinValue) return (track, null);
        foreach (var (r, what) in HeaderButtons(track)) { var rr = r; rr.Inflate(Sz(2, 0), Sz(2, 0)); if (rr.Contains(p)) return (track, what); }
        return (track, null);
    }

    static string HeaderTip(int track, string what, TrackState s, bool mainMuted) => what switch
    {
        "hide" => s?.Hidden == true ? Loc.T("sel.menu.show_track") : Loc.T("tl.hdr.hide_track"),
        "mute" => track == Tracks.Main ? (mainMuted ? Loc.T("tl.hdr.unmute_video") : Loc.T("tl.hdr.mute_video"))
                 : track == Tracks.Music ? (s?.Muted == true ? Loc.T("sel.menu.unmute_music") : Loc.T("tl.hdr.mute_music"))
                 : s?.Muted == true ? Loc.T("tl.hdr.unmute_track") : Loc.T("tl.hdr.mute_track"),
        "lock" => s?.Locked == true ? Loc.T("sel.menu.unlock") : Loc.T("tl.hdr.lock_track"),
        _ => null,
    };

    void DrawHeaders(DrawingContext dc, double w)
    {
        double h = Math.Max(ActualHeight, MusY + MusH + 4);
        dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, HeaderW, h));
        void Icon(Rect r, string glyph, bool off, double size = 11)
        {
            var ic = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceIcons, size, off ? IconOff : IconOn, Dip);
            dc.DrawText(ic, new Point(r.X + (r.Width - ic.Width) / 2, r.Y + (r.Height - ic.Height) / 2));
        }
        void Buttons(int track)
        {
            var s = TrackStateOf?.Invoke(track);
            foreach (var (r, what) in HeaderButtons(track))
            {
                bool off = what switch { "hide" => s?.Hidden == true, "mute" => track == Tracks.Main ? MainMuted : s?.Muted == true, _ => s?.Locked == true };
                if (off) dc.DrawRoundedRectangle(LaneBgDrop, null, r, Sz(3, 6), Sz(3, 6));
                string g = what switch { "hide" => "\uE890", "mute" => off ? "\uE74F" : "\uE767", _ => off ? "\uE72E" : "\uE785" };
                Icon(r, g, off, IconS(track));
                if (what == "hide" && off) { double k = Sz(3, 8), c = r.Y + r.Height / 2, v = r.Width / 2 - k; dc.DrawLine(StrikePen, new Point(r.Left + k, c + v), new Point(r.Right - k, c - v)); }   // hidden: struck-through eye
            }
        }
        for (int l = 0; l < LayLanes; l++)
        {
            double y = LaneY(l), lh = LaneHeight(l);
            if (y + lh < ViewTop + RulerH - 2) continue;
            dc.DrawRoundedRectangle(l == DropLane ? LaneBgDrop : HeaderRowBg, null, new Rect(2, y + 2, HeaderW - 4, lh - 4), 4, 4);
            bool used = LayerBars.Any(b => b.Lane == l);
            var nm = Txt(Tracks.Name(l), lh < 46 ? 10.5 : 11, used ? PillText : TickText, true);
            double ny = lh < 46 ? y + (lh - nm.Height) / 2 : y + 5;
            dc.DrawText(nm, new Point(lh < 46 ? 6 : 8, ny));
            if (!used) dc.DrawText(Txt(Loc.T("tl.new_track"), 9.5, TickText), new Point(lh < 46 ? 28 : 30, ny + 1));
            Buttons(l);
        }
        // V1: main video and its audio
        dc.DrawRoundedRectangle(HeaderRowBg, null, new Rect(2, VidY, HeaderW - 4, AudY + AudH - VidY), 5, 5);
        dc.DrawText(Txt("V1", 11, PillText, true), new Point(8, VidY + 5));
        dc.DrawText(Txt(Loc.T("tl.main_video"), 9.5, TickText), new Point(8, VidY + 21));
        if (MainLocked) dc.DrawRectangle(LockHatch, null, new Rect(Left, VidY, Math.Max(0, w - Left - Pad), AudY + AudH - VidY));
        Buttons(Tracks.Main);
        double stick = StickShift;
        if (stick > 0)
        {
            double top = MusY - stick - 4;
            dc.DrawRectangle(StickyBg, null, new Rect(0, top, HeaderW, Math.Max(0, ViewBottom - top)));
            dc.PushTransform(new TranslateTransform(0, -stick));
        }
        if (MusicName != null)
        {
            dc.DrawText(Txt("♪ " + Loc.T("tl.track.music"), 9.5, MusicText), new Point(8, MusY + MusH / 2 - Sz(7, 8)));
            Buttons(Tracks.Music);
        }
        if (HasSubs) dc.DrawText(Txt(Loc.T("tl.subtitles"), 9.5, TickText), new Point(8, SubY + 1));
        if (stick > 0) dc.Pop();
    }

    /// Tooltip of a layer bar
    string BarTip(LayerBar b)
    {
        string name = (b.Name ?? "").Split((char)10, (char)13)[0];
        if (name.Length > 40) name = name[..39] + "…";
        string t = $"{name}\n{TimeFmt.Fmt(b.A)} – {TimeFmt.Fmt(b.B)}";
        if (b.ClipDur > 0)
        {
            t += "\n" + Loc.F("tl.bar.source", TimeFmt.Fmt(b.SrcIn), TimeFmt.Fmt(Math.Min(b.ClipDur, b.SrcIn + (b.B - b.A) * b.Speed)), TimeFmt.Fmt(b.ClipDur))
                 + (Math.Abs(b.Speed - 1) > 1e-3 ? $" · {b.Speed.ToString("0.##", CultureInfo.InvariantCulture)}×" : "")
                 + (b.Audio == 2 ? " · " + Loc.T("tl.muted") : b.Audio == 0 ? " · " + Loc.T("tl.no_audio") : "");
            t += "\n" + Loc.T("tl.bar.edit_hint");
        }
        if (Outside(b)) t += "\n" + Loc.T("tl.bar.after_end");
        else if (b.Warn != null) t += "\n" + b.Warn;
        t += "\n" + (LinkLayers ? Loc.T("tl.bar.linked") : Loc.T("tl.bar.free"));
        return t;
    }

    /// Ghost of a clip being moved on the main track
    void DrawGhost(DrawingContext dc)
    {
        if (_moveClip < 0) return;
        var st = ClipStarts();
        if (_moveClip >= st.Count) return;
        double a = X(st[_moveClip]), b = X(_moveClip + 1 < st.Count ? st[_moveClip + 1] : Duration);
        double dx = HoverX - _downX;
        var r = new Rect(a + dx, VidY - 4, Math.Max(6, b - a), AudY + AudH - VidY + 8);
        dc.DrawRoundedRectangle(GhostBrush, GhostPen, r, 6, 6);
    }

    void DrawFlag(DrawingContext dc, double x, bool isIn)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            double d = isIn ? 1 : -1, y = ViewTop;
            c.BeginFigure(new Point(x, y + 2), true, true);
            c.LineTo(new Point(x + 10 * d, y + 2), true, false);
            c.LineTo(new Point(x + 10 * d, y + 12), true, false);
            c.LineTo(new Point(x, y + 18), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(IoBrush, null, g);
    }

    /// The ruler shows view time (in output view the second of the finished video)
    void DrawRuler(DrawingContext dc, double w)
    {
        double y0 = ViewTop;
        // when scrolled down, the bottom of the upper track must not show in the gap between the ruler and the first track (UX round 1)
        if (y0 > 0.5) dc.DrawRectangle(PanelBg, null, new Rect(0, y0 + RulerH, w, LayTop - RulerH));
        dc.DrawRectangle(RulerBg, null, new Rect(0, y0, w, RulerH));
        double major = Steps.FirstOrDefault(s => s * Pps >= 84);
        if (major == 0) major = Steps[^1];
        int sub = major * Pps >= 160 ? 10 : 5;
        double minor = major / sub;
        long k0 = (long)Math.Floor(Math.Max(0, TV(0)) / minor);
        for (long k = k0; ; k++)
        {
            double t = k * minor;
            double x = XV(t);
            if (x > w) break;   // when zoomed out the part after the video is scaled too
            if (x < Left - 1) continue;
            bool isMajor = k % sub == 0;
            dc.DrawLine(isMajor ? TickMajor : TickMinor, new Point(x + 0.5, y0 + (isMajor ? 6 : 17)), new Point(x + 0.5, y0 + RulerH - 3));
            if (isMajor)
            {
                var ft = Txt(TimeFmt.Tick(t, major), 10.5, TickText);
                if (x + 4 + ft.Width < w) dc.DrawText(ft, new Point(x + 4, y0 + 3));
            }
        }
    }

    // ---------------------------------------------------------------- interaction
    /// Magnet (8 screen pixels): to the start, end, playhead, in/out, part edges, beats
    double SnapT(double t, double exclude = double.NaN)
    {
        t = Math.Clamp(t, 0, Duration);
        if (Snap && !_mods.HasFlag(ModifierKeys.Alt))
        {
            double xt = X(t), best = double.NaN, bd = 8;
            void TryX(double c, double cx) { if (!double.IsNaN(exclude) && Math.Abs(c - exclude) < 1e-9) return; double d = Math.Abs(cx - xt); if (d < bd) { bd = d; best = c; } }
            void Try(double c) => TryX(c, X(c));
            Try(0); Try(Duration); Try(Playhead);
            if (In.HasValue) Try(In.Value);
            if (Out.HasValue) Try(Out.Value);
            // part edges: view times are computed once (fast even in an edit with many parts)
            var so = SegViews();
            for (int i = 0; i < Segs.Count; i++) { TryX(Segs[i].Start, XV(so[i])); TryX(Segs[i].End, OutputView ? XV(so[i + 1]) : XV(Segs[i].End)); }
            if (Beats != null && Segs.Count > 0) foreach (var bt in Beats) TryX(SegOps.SrcTime(Segs, bt, G, true), XOut(bt));
            if (!double.IsNaN(best)) return best;
        }
        if (Fps > 0) t = Math.Round(t * Fps) / Fps;
        return Math.Clamp(t, 0, Duration);
    }

    /// Magnet while trimming a part edge. In output view: when dragging the end the edge follows the mouse; it snaps to things that stay in place
    /// (previous content, layers, beats). When dragging the start the edge stays in place and the content slides: it snaps to clip boundaries.
    double SnapTrim(double t, Seg s, bool start)
    {
        if (!OutputView) return SnapT(t, _trimBase);
        if (Snap && !_mods.HasFlag(ModifierKeys.Alt))
        {
            double best = double.NaN, bd = 8;
            foreach (var c in _snapSrc) { double d = Math.Abs(c - t) / _trimSp * Pps; if (d < bd) { bd = d; best = c; } }
            if (!start)
            {
                double o0 = ViewOf(s.Start), eo = o0 + (t - s.Start) / _trimSp;
                foreach (var o in _snapOut) { double d = Math.Abs(o - eo) * Pps; if (d < bd) { bd = d; best = s.Start + (o - o0) * _trimSp; } }
            }
            if (!double.IsNaN(best)) return best;
        }
        if (Fps > 0) t = Math.Round(t * Fps) / Fps;
        return t;
    }

    /// Magnet candidates at trim start (the ones that stay in place during the drag)
    void PrepareTrimSnaps(int idx, bool start)
    {
        _snapSrc = new List<double> { 0, Duration, _trimBase };
        if (ClipBounds != null) _snapSrc.AddRange(ClipBounds);
        _snapOut = new List<double>();
        if (!OutputView || start) return;
        double edge = ViewOf(Segs[idx].End);
        void O(double o) { if (o < edge - 1e-6) _snapOut.Add(o); }
        _snapOut.Add(0);
        O(ViewOf(Playhead));
        if (In.HasValue) O(ViewOf(In.Value));
        if (Out.HasValue) O(ViewOf(Out.Value));
        for (int j = 0; j <= idx; j++) O(ViewOf(Segs[j].Start));
        foreach (var b in LayerBars) { if (LinkLayers) { O(b.A); O(b.B); } else { _snapOut.Add(b.A); _snapOut.Add(b.B); } }
        if (Beats != null) _snapOut.AddRange(Beats);   // music does not shift
    }

    string TrimTip(Seg s)
    {
        double sp = OutputView ? SegOps.SpeedOf(s, G) : 1;
        double len = s.Len / sp, d = len - _trimLen0;
        string sign = d > 0.0005 ? "+" : d < -0.0005 ? "−" : "±";
        return $"#{_dragSeg + 1}  {TimeFmt.Fmt(len)}  ({sign}{Math.Abs(d).ToString("0.00", CultureInfo.InvariantCulture)} {Loc.T("tl.sec")})";
    }

    (int idx, bool start) EdgeHit(double x)
    {
        int bi = -1; bool bs = false; double bd = 7;
        var so = SegViews();
        for (int i = 0; i < Segs.Count; i++)
        {
            double sa = XV(so[i]), sb = OutputView ? XV(so[i + 1]) : XV(Segs[i].End);
            if (sb < x - 20 || sa > x + 20) continue;
            // if two parts' edges coincide the side the cursor is on wins (left: end of the previous, right: start of the next)
            double ds = Math.Abs(sa - x) + (x < sa - 0.5 ? 0.5 : 0), de = Math.Abs(sb - x) + (x > sb + 0.5 ? 0.5 : 0);
            double bias = i == Selected ? -1.5 : 0;
            if (ds + bias < bd) { bd = ds + bias; bi = i; bs = true; }
            if (de + bias < bd) { bd = de + bias; bi = i; bs = false; }
        }
        return (bi, bs);
    }

    /// Source starts of the clips (0 + ClipBounds)
    List<double> ClipStarts()
    {
        var l = new List<double> { 0 };
        if (ClipBounds != null) l.AddRange(ClipBounds);
        return l;
    }

    int ClipIndexAt(double t) => ClipBounds == null ? 0 : ClipBounds.Count(b => t >= b - 1e-9);

    // ---------------------------------------------------------------- transition icons (at clip boundaries)
    /// t: time of the boundary, Clip: the clip the transition enters, Kind: transition kind ("none" = none)
    public List<(double t, int clip, string kind)> TransMarks;
    public event Action<int> TransClick;
    int _transHover = -1;
    static readonly Brush TmBg = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x27)));
    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    /// Transition mark at a clip boundary (UX round 1: 22 px, in the middle of the thumbnails; easy to click)
    Rect TransRect(double t) { double x = Math.Round(X(t)); return new Rect(x - 11, VidY + VidH / 2 - 11, 22, 22); }

    /// Hit area of the transition mark: the drawn 22 px square (2 px margin horizontally), vertically only ±8 px around the strip's middle.
    /// IP9: the old 28 px inflated square covered almost the whole video strip on a compact track (VidH 40): at a clip boundary
    /// the edge grabbed to trim the clip's end / the next one's start opened the transition gallery. Now above and below the mark is the trim edge.
    int TransHit(Point p)
    {
        if (TransMarks == null) return -1;
        for (int i = 0; i < TransMarks.Count; i++)
        {
            var r = TransRect(TransMarks[i].t);
            double cy = r.Top + r.Height / 2;
            if (p.X >= r.Left - 2 && p.X <= r.Right + 2 && Math.Abs(p.Y - cy) <= 8) return i;
        }
        return -1;
    }

    /// Where a file dragged from media (or a moved clip) will be dropped (−1 = none)
    public double DropX = -1;

    /// Ghost of an item dragged from the library (drawn by TimelineOverlay): where and how long it will land
    public sealed class DropGhostInfo
    {
        /// Ghost bar (TL coordinates; Width 0 = none)
        public Rect R;
        public string Label;
        public Color C = Color.FromRgb(0x7B, 0x6C, 0xFF);
        /// Insertion point on the main track (vertical line, −1 none) / new track between two tracks (horizontal line, −1 none)
        public double LineX = -1, LineY = -1;
        /// Cannot be dropped (red)
        public bool Bad;
        /// Label position when there is no bar / line (mouse)
        public Point? LabelAt;
    }
    public DropGhostInfo DropGhost;

    void DrawTransMarks(DrawingContext dc, double cx0, double cx1)
    {
        if (DropX >= 0)
        {
            var dropBr = TryFindResource("Accent") as Brush ?? Brushes.MediumSlateBlue;
            dc.DrawRoundedRectangle(dropBr, null, new Rect(Math.Round(DropX) - 1.5, RulerH - 2, 3, AudY + AudH - RulerH + 6), 1.5, 1.5);
            dc.DrawEllipse(dropBr, null, new Point(Math.Round(DropX), RulerH - 2), 5, 5);
        }
        if (TransMarks == null) return;
        var acc = TryFindResource("Accent") as Brush ?? Brushes.MediumSlateBlue;
        for (int i = 0; i < TransMarks.Count; i++)
        {
            var (t, _, kind) = TransMarks[i];
            var r = TransRect(t);
            if (r.Right < cx0 || r.Left > cx1) continue;
            bool on = kind != "none", hov = i == _transHover;
            dc.DrawRoundedRectangle(on ? acc : TmBg, new Pen(hov ? Brushes.White : on ? acc : (TryFindResource("Bg4") as Brush ?? Brushes.Gray), 1), r, 5, 5);
            // icon: two triangles (⧓) if there is a transition, otherwise a plus
            var c = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            var fg = on ? Brushes.White : (TryFindResource("TextDim") as Brush ?? Brushes.Gray);
            if (on)
            {
                var g = new StreamGeometry();
                using (var s = g.Open())
                {
                    s.BeginFigure(new Point(c.X - 7, c.Y - 5), true, true); s.LineTo(new Point(c.X, c.Y), true, false); s.LineTo(new Point(c.X - 7, c.Y + 5), true, false);
                    s.BeginFigure(new Point(c.X + 7, c.Y - 5), true, true); s.LineTo(new Point(c.X, c.Y), true, false); s.LineTo(new Point(c.X + 7, c.Y + 5), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(fg, null, g);
            }
            else
            {
                var pen = new Pen(fg, 1.6);
                dc.DrawLine(pen, new Point(c.X - 5, c.Y), new Point(c.X + 5, c.Y));
                dc.DrawLine(pen, new Point(c.X, c.Y - 5), new Point(c.X, c.Y + 5));
            }
        }
    }

    // ---------------------------------------------------------------- mouse: event handlers only call the Pointer* methods,
    // tests can call the same methods directly (p: this control's coordinates)
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();   // take keyboard focus from a text box: Space / S / Delete should reach the timeline (nle-10)
        if (!PointerDown(Unstick(e.GetPosition(this)), Keyboard.Modifiers)) return;
        if (_drag != Drag.None) CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e) => PointerMove(Unstick(e.GetPosition(this)), Keyboard.Modifiers);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        PointerUp(Unstick(e.GetPosition(this)), Keyboard.Modifiers);
        ReleaseMouseCapture();
    }

    /// If mouse capture is lost (outside the window, another window) the drag counts as released: nothing left half done
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag is not (Drag.None or Drag.Pan)) PointerUp(e.GetPosition(this), Keyboard.Modifiers);
    }

    bool InRuler(Point p) => p.Y >= ViewTop && p.Y < ViewTop + RulerH;
    bool OnMusic(Point p) => MusicName != null && MusicB > MusicA && p.Y >= MusY - 1 && p.Y <= MusY + MusH + 1 && p.X >= XOut(MusicA) - 2 && p.X <= XOut(MusicB) + 2;
    /// Edge of the music strip: −1 left, +1 right, 0 body / none (7 px from the edge; if the strip is very narrow only moving)
    int MusicEdge(Point p)
    {
        if (!OnMusic(p)) return 0;
        double a = XOut(MusicA), b = XOut(MusicB);
        if (b - a < 22) return 0;
        if (Math.Abs(p.X - a) <= 7) return -1;
        if (Math.Abs(p.X - b) <= 7) return 1;
        return 0;
    }

    /// Left button pressed. false: not handled (timeline empty)
    public bool PointerDown(Point p, ModifierKeys mods)
    {
        if (Duration <= 0) return false;
        _mods = mods; _begun = false; DragTip = null; DragTipY = -1; SnapX = -1; _lPend = false; DropClash = false;
        // track headers: eye / speaker / lock
        if (p.X < HeaderW && !InRuler(p))
        {
            _drag = Drag.None;
            var (tr, what) = HeaderHit(p);
            if (tr != int.MinValue && what != null) TrackButton?.Invoke(tr, what);
            Refresh();
            return true;
        }
        int th = TransHit(p);
        if (th >= 0) { _drag = Drag.None; TransClick?.Invoke(TransMarks[th].clip); return true; }
        _downX = p.X; _downY = p.Y; _downT = T(p.X);
        if (InRuler(p))
        {
            if (In.HasValue && Math.Abs(p.X - X(In.Value)) < 8) _drag = Drag.InF;
            else if (Out.HasValue && Math.Abs(p.X - X(Out.Value)) < 8) _drag = Drag.OutF;
            else if (mods.HasFlag(ModifierKeys.Shift)) _drag = Drag.Pending;   // Shift + drag: select a range
            else { _drag = Drag.Scrub; Seek?.Invoke(SnapFrame(T(p.X))); }
            return true;
        }
        int sh = SubHit(p);
        if (sh >= 0)
        {
            var r = SubRect(sh);
            _sb = sh; _sA = Subs[sh].Start; _sB = Subs[sh].End; _sDownV = ViewOf(_sA + SubOffset);
            _drag = Math.Abs(p.X - r.Left) < 6 && r.Width > 10 ? Drag.STrimS : Math.Abs(p.X - r.Right) < 6 && r.Width > 10 ? Drag.STrimE : Drag.SMove;
            SubSel = sh;
            SubSelect?.Invoke(sh);
            Refresh();
            return true;
        }
        if (HasSubs && p.Y >= SubY) { _drag = Drag.Pending; return true; }
        if (p.Y >= LayTop && p.Y < LayTop + LanesH)
        {
            for (int i = LayerBars.Count - 1; i >= 0; i--)
            {
                var b = LayerBars[i]; var r = BarRect(b);
                if (!r.Contains(p) && !(p.Y >= r.Top && p.Y <= r.Bottom && (Math.Abs(p.X - r.Left) < 6 || Math.Abs(p.X - r.Right) < 6))) continue;
                var kind = Math.Abs(p.X - r.Left) < 7 ? Drag.LTrimS : Math.Abs(p.X - r.Right) < 7 ? Drag.LTrimE : Drag.LMove;
                if (kind == Drag.LMove && b.ClipDur > 0 && mods.HasFlag(ModifierKeys.Alt)) kind = Drag.LSlip;   // video: Alt + drag = slide the content
                // MainWindow does the selection (Ctrl: add/remove, Shift: add); no dragging on a locked track
                bool can = LayerPressed?.Invoke(b.Index, mods) ?? true;
                if (can && LaneLocked(b.Lane)) { can = false; Notice?.Invoke(Loc.F("tl.track_locked_move", Tracks.Name(b.Lane))); }
                _lb = b.Index; _lA = b.A; _lB = b.B; _lDownOut = TOut(p.X); _lLane0 = b.Lane; _lSrcIn0 = b.SrcIn;
                if (!can) { _drag = Drag.None; Refresh(); return true; }
                _drag = kind; _lPend = true;
                // the track layout freezes for the drag (the selection may have changed the track count: after it)
                _topEmptyFrozen = TopLaneCompact; _dragLanes = LayLanes; _freeze = true;
                var group = kind == Drag.LMove ? LayerBars.Where(x => (x.Sel || x.Index == b.Index) && !LaneLocked(x.Lane)) : new[] { b };
                _lGroup = group.Select(x => (x, x.A, x.B)).ToList();
                PrepareLayerSnaps();
                return true;
            }
            _drag = Drag.Pending;
            return true;
        }
        if (OnMusic(p))
        {
            // click = select; horizontal drag = move the music (audio-18)
            // edge = trim (nle-21): left edge from the start (into the song), right edge from the end
            int me = MusicEdge(p);
            _drag = LaneLocked(Tracks.Music) ? Drag.None : me < 0 ? Drag.MTrimS : me > 0 ? Drag.MTrimE : Drag.MMove;
            _mDownOut = TOut(p.X); _mOff0 = MusicOffset; _mA0 = MusicA; _mB0 = MusicB;
            MusicClick?.Invoke(); Refresh();
            return true;
        }
        // volume line (audio-16): drag up / down = the part's volume level
        int vh = VolLineHit(p);
        if (vh >= 0)
        {
            _drag = Drag.Vol; _volSeg = vh;
            if (Selected != vh && !SelSegs.Contains(vh)) SegClick?.Invoke(vh, ModifierKeys.None);
            Refresh();
            return true;
        }
        var (idx, st) = EdgeHit(p.X);
        bool onTrack = p.Y >= VidY - 4 && p.Y < AudY + AudH;
        if (Math.Abs(p.X - X(Playhead)) < 4 && idx < 0) _drag = Drag.Scrub;
        else if (idx >= 0 && p.Y < AudY + AudH && !MainLocked)
        {
            _drag = st ? Drag.TrimS : Drag.TrimE;
            _dragSeg = idx;
            var s = Segs[idx];
            _trimBase = st ? s.Start : s.End;
            _trimSp = OutputView ? SegOps.SpeedOf(s, G) : 1;
            _trimLen0 = s.Len / _trimSp;
            PrepareTrimSnaps(idx, st);
            if (Selected != idx || SelSegs.Count > 1) SegClick?.Invoke(idx, ModifierKeys.None);
        }
        else if (onTrack && SegOps.IndexAt(Segs, _downT) is int bi && bi >= 0)
        {
            // clip body: clicking only selects (playback continues), dragging moves the clip (Shift: selects a range)
            _drag = Drag.Body; _bodySeg = bi;
        }
        else _drag = Drag.Pending;
        return true;
    }

    /// Rounds to a frame; in output view does not round if rounding would land in a cut region (a cut frame must not show)
    double SnapFrame(double t)
    {
        double r = Math.Clamp(Fps > 0 ? Math.Round(t * Fps) / Fps : t, 0, Duration);
        if (OutputView && Segs.Count > 0 && SegOps.IndexAt(Segs, r) < 0 && SegOps.IndexAt(Segs, t) >= 0) r = t;
        return r;
    }

    /// Magnet candidates for a layer drag (OUTPUT time): start, end, playhead, in/out, part and clip boundaries,
    /// other layers' edges, subtitle edges, beats
    void PrepareLayerSnaps() => _lSnaps = SnapCandidates(_lGroup.Select(g => g.b).ToHashSet());

    /// Magnet candidates (OUTPUT time); exclude: layer bars not counted
    List<double> SnapCandidates(HashSet<LayerBar> dragged)
    {
        var s = new List<double> { 0, OutTotal };
        double O(double src) => Segs.Count > 0 ? SegOps.OutTime(Segs, src, G) : src;
        s.Add(O(Playhead));
        if (In.HasValue) s.Add(O(In.Value));
        if (Out.HasValue) s.Add(O(Out.Value));
        double acc = 0;
        foreach (var sg in Segs) { s.Add(acc); acc += sg.Len / SegOps.SpeedOf(sg, G); }
        if (ClipBounds != null) foreach (var cb in ClipBounds) s.Add(O(cb));
        foreach (var b in LayerBars) if (dragged == null || !dragged.Contains(b)) { s.Add(b.A); s.Add(b.B); }
        if (HasSubs) foreach (var c in Subs) { s.Add(O(c.Start + SubOffset)); s.Add(O(c.End + SubOffset)); }
        if (Beats != null) s.AddRange(Beats);
        if (MusicName != null && MusicB > MusicA) { s.Add(MusicA); s.Add(MusicB); }
        return s.Distinct().ToList();
    }

    /// Start of an item to drop from the library (OUTPUT time, length len): its start or end snaps to a magnet candidate within 8 pixels
    /// (playhead, part / clip boundaries, layer and subtitle edges, beats, music). Alt or magnet off: frame only.
    /// Sets SnapX (yellow line).
    public double SnapDrop(double o, double len, ModifierKeys mods)
    {
        SnapX = -1;
        if (Snap && !mods.HasFlag(ModifierKeys.Alt))
        {
            var cand = SnapCandidates(null);
            double bestD = 8, best = double.NaN, bx = -1, xa = XOut(o), xb = XOut(o + len);
            foreach (var c in cand)
            {
                double cx = XOut(c);
                double da = Math.Abs(cx - xa); if (da < bestD) { bestD = da; best = c; bx = cx; }
                double db = Math.Abs(cx - xb); if (len > 0 && db < bestD && c - len >= -1e-9) { bestD = db; best = c - len; bx = cx; }
            }
            if (!double.IsNaN(best)) { SnapX = bx; return Math.Max(0, best); }
        }
        return Math.Max(0, FrameQ(o));
    }

    /// Nearest magnet candidate to moment o (within 8 pixels); otherwise NaN
    double LayerSnap(double o, out double sx)
    {
        sx = -1;
        if (!Snap || _mods.HasFlag(ModifierKeys.Alt)) return double.NaN;
        double best = double.NaN, bd = 8, xo = XOut(o);
        foreach (var c in _lSnaps) { double cx = XOut(c), d = Math.Abs(cx - xo); if (d < bd) { bd = d; best = c; sx = cx; } }
        return best;
    }

    double FrameQ(double o) => Fps > 0 ? Math.Round(o * Fps) / Fps : o;

    /// Mouse move (pressed or not)
    public void PointerMove(Point p, ModifierKeys mods)
    {
        _mods = mods;
        HoverX = p.X;
        double mf = Fps > 0 ? 1 / Fps : 0.04;
        switch (_drag)
        {
            case Drag.None:
                {
                    if (p.X < HeaderW && !InRuler(p))
                    {
                        var (tr, what) = HeaderHit(p);
                        Cursor = what != null ? PressCursor : Cursors.Arrow;
                        SetTip(what != null ? HeaderTip(tr, what, TrackStateOf?.Invoke(tr), MainMuted) : null);
                        if (_transHover >= 0) { _transHover = -1; Refresh(); }
                        break;
                    }
                    int th = TransHit(p);
                    if (th != _transHover) { _transHover = th; Refresh(); }
                    if (th >= 0) { Cursor = PressCursor; SetTip(TransMarks[th].kind == "none" ? Loc.T("tl.trans_add") : Loc.F("tl.trans_change", VideoEditor.Transitions.Get(TransMarks[th].kind).Name)); break; }
                    // the edge cursor only where pressing would trim (not on an empty layer track, nle-19)
                    double edgeTop = LayLanes > 0 ? LayTop + LanesH : ViewTop + RulerH;
                    bool edge = !InRuler(p) && p.Y >= edgeTop && p.Y < AudY + AudH && !MainLocked && EdgeHit(p.X).idx >= 0;
                    int sh = SubHit(p);
                    if (sh >= 0) { SetTip(null); var r = SubRect(sh); Cursor = r.Width > 10 && (Math.Abs(p.X - r.Left) < 6 || Math.Abs(p.X - r.Right) < 6) ? Cursors.SizeWE : Cursors.SizeAll; break; }
                    if (!InRuler(p) && p.Y >= LayTop && p.Y < LayTop + LanesH)
                    {
                        var hit = LayerBars.LastOrDefault(b => { var r = BarRect(b); return p.Y >= r.Top && p.Y <= r.Bottom && p.X >= r.Left - 6 && p.X <= r.Right + 6; });
                        if (hit != null)
                        {
                            var r = BarRect(hit);
                            bool lk = LaneLocked(hit.Lane);
                            Cursor = lk ? Cursors.Arrow : Math.Abs(p.X - r.Left) < 7 || Math.Abs(p.X - r.Right) < 7 ? Cursors.SizeWE
                                   : hit.ClipDur > 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ? Cursors.ScrollWE : Cursors.SizeAll;
                            SetTip(BarTip(hit) + (lk ? "\n" + Loc.F("tl.track_locked", Tracks.Name(hit.Lane)) : ""));
                            break;
                        }
                        SetTip(null); Cursor = Cursors.Arrow;
                        break;
                    }
                    int vh = VolLineHit(p);
                    if (vh >= 0)
                    {
                        Cursor = Cursors.SizeNS;
                        var vs = Segs[vh];
                        SetTip((vs.Mute ? Loc.F("tl.vol_tip_muted", vh + 1) : Loc.F("tl.vol_tip", vh + 1, vs.Eff(G).Volume * 100)) + "\n" + Loc.T("tl.vol_tip_hint"));
                        break;
                    }
                    SetTip(OnMusic(p) ? (MusicEdge(p) != 0 ? Loc.T(MusicEdge(p) < 0 ? "tl.music_edge_start" : "tl.music_edge_end")
                                                           : Loc.T("tl.music_tip")) : null);
                    bool flag = InRuler(p) && ((In.HasValue && Math.Abs(p.X - X(In.Value)) < 8) || (Out.HasValue && Math.Abs(p.X - X(Out.Value)) < 8));
                    bool body = !edge && p.Y >= VidY && p.Y < AudY + AudH && ClipBounds?.Count > 0 && !MainLocked && SegOps.IndexAt(Segs, T(p.X)) >= 0;
                    Cursor = edge || flag || MusicEdge(p) != 0 ? Cursors.SizeWE : OnMusic(p) ? Cursors.SizeAll : body ? PressCursor : (InRuler(p) ? PressCursor : Cursors.Arrow);
                    break;
                }
            case Drag.Scrub:
                Seek?.Invoke(SnapFrame(T(p.X)));
                break;
            case Drag.TrimS:
                {
                    // by mouse DELTA: can be extended back into cut content (up to the end of the previous part); everything to the right shifts
                    if (!_begun) { _begun = true; EditBegin?.Invoke(); }
                    var s = Segs[_dragSeg];
                    double lo = _dragSeg > 0 ? Segs[_dragSeg - 1].End : 0;
                    double t = _trimBase + (p.X - _downX) / Pps * _trimSp;
                    t = Math.Clamp(SnapTrim(t, s, true), lo, s.End - mf);
                    s.Start = t;
                    DragTip = TrimTip(s); DragTipX = SegX(_dragSeg).a;
                    Edited?.Invoke(); Seek?.Invoke(t);
                    break;
                }
            case Drag.TrimE:
                {
                    if (!_begun) { _begun = true; EditBegin?.Invoke(); }
                    var s = Segs[_dragSeg];
                    double hi = _dragSeg < Segs.Count - 1 ? Segs[_dragSeg + 1].Start : Duration;
                    double t = _trimBase + (p.X - _downX) / Pps * _trimSp;
                    t = Math.Clamp(SnapTrim(t, s, false), s.Start + mf, hi);
                    s.End = t;
                    DragTip = TrimTip(s); DragTipX = SegX(_dragSeg).b;
                    Edited?.Invoke(); Seek?.Invoke(Math.Max(s.Start, t - mf));
                    break;
                }
            case Drag.InF:
                {
                    double t = SnapT(T(p.X), In ?? double.NaN);
                    if (Out.HasValue) t = Math.Min(t, Out.Value - mf);
                    In = t; Edited?.Invoke(); Seek?.Invoke(t);
                    break;
                }
            case Drag.OutF:
                {
                    double t = SnapT(T(p.X), Out ?? double.NaN);
                    if (In.HasValue) t = Math.Max(t, In.Value + mf);
                    Out = t; Edited?.Invoke(); Seek?.Invoke(t);
                    break;
                }
            case Drag.Pending:
                // Shift + drag: range (in/out); plain drag: box selection (nle-13)
                if (mods.HasFlag(ModifierKeys.Shift)) { if (Math.Abs(p.X - _downX) > 4) _drag = Drag.Range; }
                else if (Math.Abs(p.X - _downX) > 4 || Math.Abs(p.Y - _downY) > 4) { _drag = Drag.Box; _boxA = new Point(_downX, _downY); _boxB = p; InvalidateVisual(); }
                break;
            case Drag.Box:
                _boxB = p;
                InvalidateVisual();
                break;
            case Drag.MMove:
                {
                    if (!_begun && Math.Abs(p.X - _downX) < 4) break;
                    if (!_begun) { _begun = true; MusicDragBegin?.Invoke(); }
                    double nv = _mOff0 + (TOut(p.X) - _mDownOut);
                    // snaps to 0 and the playhead (8 px; Alt disables)
                    if (Snap && !mods.HasFlag(ModifierKeys.Alt))
                    {
                        double ph = Segs.Count > 0 ? SegOps.OutTime(Segs, Playhead, G) : Playhead;
                        foreach (var c in new[] { 0.0, ph })
                            if (Math.Abs(XOut(nv) - XOut(c)) < 8) { nv = c; break; }
                    }
                    nv = Math.Round(nv, 2);
                    DragTip = nv >= 0 ? Loc.F("tl.music_starts_at", nv.ToString("0.00", CultureInfo.InvariantCulture)) : Loc.F("tl.song_from", (-nv).ToString("0.00", CultureInfo.InvariantCulture));
                    DragTipX = p.X; DragTipY = Math.Max(ViewTop + RulerH + 2, MusY - 22);
                    MusicOffsetDrag?.Invoke(nv);
                    Refresh();
                    break;
                }
            case Drag.MTrimS:
            case Drag.MTrimE:
                {
                    if (!_begun && Math.Abs(p.X - _downX) < 3) break;
                    if (!_begun) { _begun = true; MusicDragBegin?.Invoke(); }
                    bool left = _drag == Drag.MTrimS;
                    double nv = (left ? _mA0 : _mB0) + (TOut(p.X) - _mDownOut);
                    if (Snap && !mods.HasFlag(ModifierKeys.Alt))
                    {
                        double ph = Segs.Count > 0 ? SegOps.OutTime(Segs, Playhead, G) : Playhead;
                        foreach (var c in new[] { 0.0, ph, OutTotal })
                            if (Math.Abs(XOut(nv) - XOut(c)) < 8) { nv = c; SnapX = XOut(c); break; }
                    }
                    nv = left ? Math.Clamp(nv, Math.Max(0, MusicMinA), MusicB - 0.2) : Math.Clamp(nv, MusicA + 0.2, Math.Min(OutTotal, MusicMaxB));
                    nv = Math.Round(nv, 2);
                    var inv = CultureInfo.InvariantCulture;
                    DragTip = left ? Loc.F("tl.music_starts_len", nv.ToString("0.00", inv), (MusicB - nv).ToString("0.00", inv))
                                   : Loc.F("tl.music_ends_len", nv.ToString("0.00", inv), (nv - MusicA).ToString("0.00", inv));
                    DragTipX = p.X; DragTipY = Math.Max(ViewTop + RulerH + 2, MusY - 22);
                    MusicTrimDrag?.Invoke(left, nv);
                    Refresh();
                    break;
                }
            case Drag.Vol:
                {
                    if (_volSeg < 0 || _volSeg >= Segs.Count) break;
                    double f = (AudY + AudH - 4 - p.Y) / Math.Max(1, AudH - 8);
                    double v = Math.Round(FracVol(Math.Clamp(f, 0, 1)), 2);
                    if (Math.Abs(v - 1) < 0.04) v = 1;   // snaps to 100%
                    if (v < 0.02) v = 0;
                    DragTip = Loc.F("tl.vol_pct", v <= 0 ? 0 : v * 100);
                    DragTipX = p.X; DragTipY = Math.Max(ViewTop + RulerH + 2, AudY - 22);
                    SegVolumeDrag?.Invoke(_volSeg, v);
                    Refresh();
                    break;
                }
            case Drag.Body:
                if (Math.Abs(p.X - _downX) > 5)
                {
                    if (mods.HasFlag(ModifierKeys.Shift) || ClipBounds == null || ClipBounds.Count == 0) _drag = Drag.Range;
                    else if (MainLocked) { _drag = Drag.None; Notice?.Invoke(Loc.T("tl.v1_locked_move")); return; }
                    else { _drag = Drag.CMove; _moveClip = ClipIndexAt(_downT); _moveTo = _moveClip; Cursor = Cursors.SizeAll; }
                    PointerMove(p, mods);
                    return;
                }
                break;
            case Drag.CMove:
                {
                    // drop position: the clip boundary nearest to the mouse
                    var st = ClipStarts();
                    double best = double.MaxValue;
                    for (int j = 0; j <= st.Count; j++)
                    {
                        double bx = X(j < st.Count ? st[j] : Duration), d = Math.Abs(bx - p.X);
                        if (d < best - 1e-9) { best = d; _moveTo = j; }
                    }
                    DropX = X(_moveTo < st.Count ? st[_moveTo] : Duration);
                    DragTip = _moveTo == _moveClip || _moveTo == _moveClip + 1 ? Loc.T("tl.clip_stays") : Loc.F("tl.clip_move_to", _moveClip + 1, _moveTo > _moveClip ? _moveTo : _moveTo + 1);
                    DragTipX = DropX;
                    InvalidateVisual();
                    break;
                }
            case Drag.LMove:
            case Drag.LTrimS:
            case Drag.LTrimE:
            case Drag.LSlip:
                LayerDragMove(p, mods);
                break;
            case Drag.SMove:
            case Drag.STrimS:
            case Drag.STrimE:
                {
                    double t = Math.Clamp(T(p.X), 0, Duration), na = _sA, nb = _sB;
                    double minL = 0.1;
                    if (_drag == Drag.SMove)
                    {
                        // to where the mouse goes on screen (jumps over cuts in output view), duration stays the same in the source
                        double ns = SrcOfView(_sDownV + (p.X - _downX) / Pps) - SubOffset;
                        if (Fps > 0) ns = Math.Round(ns * Fps) / Fps;
                        double lo = -SubOffset, hi = Math.Max(lo, Duration - SubOffset - (_sB - _sA));
                        na = Math.Clamp(ns, lo, hi); nb = na + (_sB - _sA);
                    }
                    else if (_drag == Drag.STrimS) na = Math.Clamp(SnapT(t) - SubOffset, -SubOffset, Math.Max(-SubOffset, _sB - minL));
                    else { double lo = _sA + minL; nb = Math.Clamp(SnapT(t) - SubOffset, lo, Math.Max(lo, Duration - SubOffset)); }
                    if (!_begun) { _begun = true; SubDragBegin?.Invoke(_sb, _drag != Drag.SMove); }
                    SubTimeChanged?.Invoke(_sb, na, nb);
                    InvalidateVisual();
                    break;
                }
            case Drag.Range:
                {
                    double a = SnapT(_downT), b = SnapT(T(p.X));
                    In = Math.Min(a, b); Out = Math.Max(a, b);
                    Edited?.Invoke();
                    break;
                }
            case Drag.Pan:
                Scroll = _panScroll - (p.X - _downX) / Pps;
                ClampView(); Refresh(); ViewChanged?.Invoke();
                break;
        }
        if (_drag is Drag.TrimS or Drag.TrimE or Drag.InF or Drag.OutF or Drag.Range) InvalidateVisual();
        Overlay?.InvalidateVisual();
    }

    /// A layer bar is being dragged: 3 pixel threshold, magnet or frame quantization, tracks frozen, trim limit at the neighbor on the same track
    void LayerDragMove(Point p, ModifierKeys mods)
    {
        if (_lPend)
        {
            bool far = Math.Abs(p.X - _downX) > 3 || (_drag == Drag.LMove && _lGroup.Count == 1 && Math.Abs(p.Y - _downY) > LaneH / 3);
            if (!far) return;
            _lPend = false;
        }
        if (_lGroup.Count == 0) return;
        double o = TOut(p.X), tot = OutTotal;
        if (!_begun) { _begun = true; LayerDragBegin?.Invoke(_lb, _drag != Drag.LMove); }
        SnapX = -1;
        var main = _lGroup.FirstOrDefault(g => g.b.Index == _lb);
        if (main.b == null) main = _lGroup[0];
        var bar = main.b;
        var dragSet = _lGroup.Select(g => g.b).ToHashSet();
        if (_drag == Drag.LSlip)
        {
            // slide within the source: drag right = content right (in point back), Start/End fixed; in point between 0 and the end of the source
            double maxIn = Math.Max(0, bar.ClipDur - (bar.B - bar.A) * bar.Speed);
            double si = Math.Clamp(_lSrcIn0 - (o - _lDownOut) * bar.Speed, 0, maxIn);
            if (Fps > 0) si = Math.Clamp(Math.Round(si * Fps) / Fps, 0, maxIn);
            bar.SrcIn = si;
            LayerSlip?.Invoke(_lb, si);
            DragTip = VideoTip(bar) + "  ·  " + Loc.F("tl.source_lower", TimeFmt.Fmt(si), TimeFmt.Fmt(si + (bar.B - bar.A) * bar.Speed), TimeFmt.Fmt(bar.ClipDur));
        }
        else if (_drag == Drag.LMove)
        {
            // bars moved together stay within the video (the range must not invert for a layer longer than / outside the video)
            double lo = -_lGroup.Min(g => g.a0), hi = Math.Max(lo, tot - _lGroup.Max(g => g.b0));
            double d = Math.Abs(p.X - _downX) <= 3 ? 0 : o - _lDownOut;   // horizontal jitter must not change the time when moving only vertically
            double sa = LayerSnap(main.a0 + d, out double sxa), sb = LayerSnap(main.b0 + d, out double sxb);
            double da = double.IsNaN(sa) ? double.MaxValue : Math.Abs(sa - (main.a0 + d)), db = double.IsNaN(sb) ? double.MaxValue : Math.Abs(sb - (main.b0 + d));
            if (da <= db && !double.IsNaN(sa)) { d = sa - main.a0; SnapX = sxa; }
            else if (!double.IsNaN(sb)) { d = sb - main.b0; SnapX = sxb; }
            else d = FrameQ(main.a0 + d) - main.a0;
            double dc = Math.Clamp(d, lo, hi);
            if (Math.Abs(dc - d) > 1e-9) SnapX = -1;
            foreach (var (b, a0, b0) in _lGroup) { b.A = a0 + dc; b.B = b0 + dc; LayerTimeChanged?.Invoke(b.Index, b.A, b.B); }
            if (_lGroup.Count == 1)
            {
                // vertical: to another track (track layout frozen; if the top track is occupied, above it = new track). Does not enter a locked track.
                int raw = RawLane(p.Y);
                int top = _dragLanes - 1;
                bool topUsed = top >= 0 && LayerBars.Any(x => x.Lane == top && !dragSet.Contains(x));
                int lane = Math.Clamp(raw, 0, Math.Max(0, Math.Min(Tracks.Max, topUsed ? _dragLanes : top)));
                if (LaneLocked(lane)) lane = bar.Lane;
                if (bar.Lane != lane) { bar.Lane = lane; LayerTrackChanged?.Invoke(_lb, lane); }
            }
            // overlap on the drop track: on release goes to the first free track above
            DropClash = _lGroup.Any(g => LayerBars.Any(x => !dragSet.Contains(x) && x.Lane == g.b.Lane && x.A < g.b.B - 1e-3 && g.b.A < x.B - 1e-3));
            DragTip = $"{TimeFmt.Fmt(bar.A)} – {TimeFmt.Fmt(bar.B)}  ·  {Tracks.Name(bar.Lane)}" + (_lGroup.Count > 1 ? "  ·  " + Loc.F("tl.n_layers", _lGroup.Count) : "")
                      + (DropClash ? "  ·  " + Loc.T("tl.drop_clash") : "");
        }
        else
        {
            // trim: up to the neighbor on the same track (no overlap), magnet or frame
            double left = 0, right = tot;
            foreach (var x in LayerBars)
            {
                if (dragSet.Contains(x) || x.Lane != bar.Lane) continue;
                if (x.B <= main.a0 + 1e-3) left = Math.Max(left, x.B);
                if (x.A >= main.b0 - 1e-3) right = Math.Min(right, x.A);
            }
            if (_drag == Drag.LTrimS)
            {
                double s = LayerSnap(o, out double sx);
                double na = double.IsNaN(s) ? FrameQ(o) : s;
                if (!double.IsNaN(s)) SnapX = sx;
                // video: does not extend left past the source start (SrcIn 0); the in point advances / returns with the trim
                if (bar.ClipDur > 0) left = Math.Max(left, _lA - _lSrcIn0 / Math.Max(0.01, bar.Speed));
                double nc = Math.Clamp(na, left, Math.Max(left, _lB - 0.1));
                if (Math.Abs(nc - na) > 1e-9) SnapX = -1;
                bar.A = nc;
                if (bar.ClipDur > 0) bar.SrcIn = Math.Clamp(_lSrcIn0 + (nc - _lA) * bar.Speed, 0, Math.Max(0, bar.ClipDur - 0.1));
                LayerTimeChanged?.Invoke(_lb, nc, _lB);
                DragTip = bar.ClipDur > 0 ? VideoTip(bar) : Loc.F("tl.start_len", TimeFmt.Fmt(bar.A), TimeFmt.Fmt(bar.B - bar.A));
            }
            else
            {
                double s = LayerSnap(o, out double sx);
                double nb = double.IsNaN(s) ? FrameQ(o) : s;
                if (!double.IsNaN(s)) SnapX = sx;
                right = Math.Min(right, BarVideoEnd(bar, _lA, _lSrcIn0));   // video: does not extend past the end of the source (tracks-4)
                double lo = _lA + 0.1, nc = Math.Clamp(nb, lo, Math.Max(lo, right));
                if (Math.Abs(nc - nb) > 1e-9) SnapX = -1;
                bar.B = nc;
                LayerTimeChanged?.Invoke(_lb, _lA, nc);
                DragTip = bar.ClipDur > 0 ? VideoTip(bar) + (nc >= BarVideoEnd(bar, _lA, _lSrcIn0) - 1e-3 ? "  ·  " + Loc.T("tl.source_end") : "")
                                          : Loc.F("tl.end_len", TimeFmt.Fmt(bar.B), TimeFmt.Fmt(bar.B - bar.A));
            }
        }
        var br = BarRect(bar);
        DragTipX = br.Left + Math.Min(br.Width, 160) / 2;
        DragTipY = Math.Max(ViewTop + RulerH + 2, br.Top - 22);
        InvalidateVisual();
    }

    void SetTip(string tip) { if (!Equals(ToolTip, tip)) ToolTip = tip; }

    /// Left button released
    public void PointerUp(Point p, ModifierKeys mods)
    {
        _mods = mods;
        var drag = _drag;
        _drag = Drag.None;
        DragTip = null; DragTipY = -1; SnapX = -1;
        bool lpend = _lPend; _lPend = false;
        _volSeg = -1;
        if (drag is Drag.MMove or Drag.MTrimS or Drag.MTrimE && _begun) MusicDragDone?.Invoke();
        if (drag is Drag.LMove or Drag.LTrimS or Drag.LTrimE or Drag.LSlip)
        {
            _freeze = false;   // the track layout is recomputed on release (compaction, empty track on top)
            if (lpend) { LayerClicked?.Invoke(_lb, mods); ItemClickAt?.Invoke(SnapFrame(T(p.X)), mods); }
            else LayerDragDone?.Invoke();
            _lGroup.Clear(); DropClash = false;
        }
        if (drag == Drag.Pending)
        {
            // click on empty space: playhead there, selection cleared (kept if Ctrl / Shift held)
            Jump?.Invoke(SnapFrame(T(p.X)));
            EmptyClick?.Invoke(mods);
        }
        else if (drag == Drag.Body)
        {
            // clicking a clip selects it, playback does not stop. DD fix 2: if the playhead is outside the part it moves to the clicked spot (ItemClickAt; so Split works)
            SegClick?.Invoke(_bodySeg, mods);
            ItemClickAt?.Invoke(SnapFrame(T(p.X)), mods);
        }
        else if (drag == Drag.Box)
        {
            var r = RectOf(_boxA, p);
            var lays = LayerBars.Where(b => BarRect(b).IntersectsWith(r)).Select(b => b.Index).ToList();
            var segs = new List<int>();
            if (r.Bottom >= VidY && r.Top <= AudY + AudH)
                for (int i = 0; i < Segs.Count; i++) { var (a, b) = SegX(i); if (b > r.Left && a < r.Right) segs.Add(i); }
            BoxSelect?.Invoke(lays, segs, mods);
        }
        else if (drag == Drag.CMove)
        {
            DropX = -1;
            int from = _moveClip, k = _moveTo;
            _moveClip = _moveTo = -1;
            if (from >= 0 && k >= 0 && k != from && k != from + 1) ClipMoved?.Invoke(from, k > from ? k - 1 : k);
        }
        else if (drag == Drag.Range && In.HasValue && Out.HasValue && Out - In < 1e-3)
        {
            In = Out = null; Edited?.Invoke();
        }
        if (drag is Drag.TrimS or Drag.TrimE or Drag.InF or Drag.OutF or Drag.Range) EditEnd?.Invoke();
        _begun = false;
        Refresh();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle)
        {
            _drag = Drag.Pan; _downX = e.GetPosition(this).X; _panScroll = Scroll;
            CaptureMouse(); Cursor = Cursors.ScrollWE; e.Handled = true;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && _drag == Drag.Pan) { _drag = Drag.None; ReleaseMouseCapture(); }
    }

    /// Right-click on a layer bar (layer index)
    public event Action<int> LayerContext;

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Duration <= 0) return;
        Focus();
        PointerRightUp(Unstick(e.GetPosition(this)));
        e.Handled = true;
    }

    /// Region of this point: "header", "ruler", "layer", "sub", "lane", "music", "seg", "general", "none" (the context menu depends on it)
    public string RegionAt(Point p)
    {
        if (Duration <= 0) return "none";
        if (p.X < HeaderW && !InRuler(p)) return HeaderHit(p).track == int.MinValue ? "none" : "header";
        if (InRuler(p)) return "ruler";
        if (LayerBars.Any(b => BarRect(b).Contains(p))) return "layer";
        if (SubHit(p, 1) >= 0) return "sub";
        if (LayLanes > 0 && p.Y >= LayTop && p.Y < LayTop + LanesH) return "lane";
        if (OnMusic(p)) return "music";
        if (p.Y >= VidY - 4 && p.Y < AudY + AudH && SegOps.IndexAt(Segs, T(p.X)) >= 0) return "seg";
        return "general";
    }

    /// Right-click: menu of the clicked region (nle-12). Returns: the region (RegionAt)
    public string PointerRightUp(Point p)
    {
        string r = RegionAt(p);
        double t = SnapFrame(T(p.X));
        switch (r)
        {
            case "header": TrackContext?.Invoke(HeaderHit(p).track); break;
            case "layer": LayerContext?.Invoke(LayerBars.Last(b => BarRect(b).Contains(p)).Index); break;
            case "sub": SubContext?.Invoke(SubHit(p, 1)); break;
            case "lane": LaneContext?.Invoke(LaneAt(p.Y), Math.Max(0, TOut(p.X))); break;
            case "music": MusicContext?.Invoke(); break;
            case "seg": SegContext?.Invoke(t, SegOps.IndexAt(Segs, T(p.X))); break;
            case "ruler": case "general": RulerContext?.Invoke(t); break;
        }
        return r;
    }

    protected override void OnMouseLeave(MouseEventArgs e) { HoverX = -1; Overlay?.InvalidateVisual(); }

    /// Wheel setting: true = old layout (plain wheel zooms, Shift scrolls horizontally)
    public bool WheelZooms;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Duration <= 0) return;
#if MAC
        // trackpad: a sideways movement scrolls sideways (Windows: WM_MOUSEHWHEEL in SelectionUI.cs)
        if (Math.Abs(e.DeltaX) > Math.Abs(e.Delta)) { HWheel(e.DeltaX); e.Handled = true; return; }
#endif
        Wheel(e.GetPosition(this), e.Delta, Keyboard.Modifiers);
        e.Handled = true;
    }

    /// Wheel (nle-18). Default (CapCut / Premiere): Ctrl = zoom at the cursor, plain = horizontal scroll,
    /// Shift / Alt or over the track headers = up / down through tracks. WheelZooms: plain = zoom, Shift = horizontal, Alt = vertical.
    public void Wheel(Point p, int delta, ModifierKeys mods)
    {
        if (Duration <= 0) return;
        bool vertical = p.X < HeaderW || mods.HasFlag(ModifierKeys.Alt) || (!WheelZooms && mods.HasFlag(ModifierKeys.Shift));
        bool zoom = !vertical && (mods.HasFlag(ModifierKeys.Control) || (WheelZooms && !mods.HasFlag(ModifierKeys.Shift)));
        if (vertical) { VScroll?.Invoke(delta); return; }
        if (zoom) { ZoomAt(Math.Pow(1.25, delta / 120.0), Math.Max(Left, p.X)); UserZoomed?.Invoke(); return; }
        HWheel(-delta);
    }

    /// Horizontal scrolling (also touchpad horizontal movement; delta > 0: right)
    public void HWheel(int delta)
    {
        if (Duration <= 0) return;
        Scroll += delta / 120.0 * ViewSec * 0.12;
        ClampView(); Refresh(); ViewChanged?.Invoke();
    }
}

/// Playhead and mouse cursor — only this layer is redrawn every frame.
public class TimelineOverlay : DrawnElement
{
    public Timeline TL;
    static readonly Brush HeadBrush = Fr(new SolidColorBrush(Color.FromRgb(0xFF, 0x55, 0x66)));
    static readonly Pen HeadPen = Fr(new Pen(HeadBrush, 1.5));
    static readonly Pen HoverPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF))), 1));
    static readonly Brush TipBg = Fr(new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x35)));
    static readonly Brush TipFg = Fr(new SolidColorBrush(Color.FromRgb(0xE7, 0xE9, 0xEE)));
    static readonly Brush DragBg = Fr(new SolidColorBrush(Color.FromArgb(0xE8, 0x7B, 0x6C, 0xFF)));
    static readonly Pen SnapPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xD2, 0x3F))), 1.2));
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public TimelineOverlay() { IsHitTestVisible = false; ClipToBounds = true; }

    static readonly Color BadColor = Color.FromRgb(0xFF, 0x55, 0x66);

    void DrawGhost(DrawingContext dc, Timeline.DropGhostInfo gh, double dip)
    {
        var c = gh.Bad ? BadColor : gh.C;
        double right = Math.Max(Timeline.Left, ActualWidth - Timeline.Pad);
        // limited to below the ruler (UX round 1: the new-track ghost overflowed above the ruler)
        double clipTop = TL.ViewTop + Timeline.RulerH;
        dc.PushClip(new RectangleGeometry(new Rect(Timeline.HeaderW, clipTop, Math.Max(0, ActualWidth - Timeline.HeaderW), Math.Max(0, ActualHeight - clipTop))));
        var solid = new SolidColorBrush(c); solid.Freeze();
        if (gh.LineY >= 0)
        {
            // new track between two tracks: thick horizontal line
            dc.DrawRoundedRectangle(solid, null, new Rect(Timeline.Left, gh.LineY - 1.5, Math.Max(0, right - Timeline.Left), 3), 1.5, 1.5);
        }
        if (gh.R.Width > 0 && gh.R.Height > 0)
        {
            // darker over the main track (over thumbnails), semi-transparent on a layer track
            byte a = gh.LineX >= 0 && gh.R.Width > 30 ? (byte)0x8C : (byte)0x5A;
            var fill = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); fill.Freeze();
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xF0, c.R, c.G, c.B)), 1.5) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) }; pen.Freeze();
            dc.DrawRoundedRectangle(fill, pen, gh.R, 4, 4);
        }
        if (gh.LineX >= 0)
        {
            // insertion point on the main track: thick vertical line and triangles at top / bottom
            double y0 = gh.R.Height > 0 ? gh.R.Top - 5 : TL.VidY - 5, y1 = gh.R.Height > 0 ? gh.R.Bottom + 5 : TL.AudY + Timeline.AudH + 5;
            double x = Math.Round(gh.LineX);
            // white line, colored edge: distinct from the selected clip's purple frame
            dc.DrawRoundedRectangle(solid, null, new Rect(x - 3, y0, 6, y1 - y0), 3, 3);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(x - 1.5, y0 + 1, 3, y1 - y0 - 2), 1.5, 1.5);
            var g = new StreamGeometry();
            using (var sg = g.Open())
            {
                sg.BeginFigure(new Point(x - 6, y0 - 6), true, true); sg.LineTo(new Point(x + 6, y0 - 6), true, false); sg.LineTo(new Point(x, y0), true, false);
                sg.BeginFigure(new Point(x - 6, y1 + 6), true, true); sg.LineTo(new Point(x + 6, y1 + 6), true, false); sg.LineTo(new Point(x, y1), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(solid, null, g);
        }
        if (!string.IsNullOrEmpty(gh.Label))
        {
            var ft = new FormattedText(gh.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Brushes.White, dip);
            double ax = gh.R.Width > 0 ? gh.R.Left : gh.LineX >= 0 ? gh.LineX - ft.Width / 2 - 7 : gh.LabelAt is { } la ? la.X - ft.Width / 2 - 7 : Timeline.Left;
            double ay = gh.R.Height > 0 ? gh.R.Top - 23 : gh.LineY >= 0 ? gh.LineY - 24 : gh.LabelAt is { } lb ? lb.Y - 30 : TL.VidY - 26;
            ay = Math.Max(TL.ViewTop + Timeline.RulerH + 1, ay);
            double bx = Math.Clamp(ax, Timeline.HeaderW + 2, Math.Max(Timeline.HeaderW + 2, ActualWidth - ft.Width - 16));
            var bg = new SolidColorBrush(Color.FromArgb(0xF0, (byte)(c.R * 0.55), (byte)(c.G * 0.55), (byte)(c.B * 0.55))); bg.Freeze();
            dc.DrawRoundedRectangle(bg, new Pen(solid, 1), new Rect(bx, ay, ft.Width + 14, 20), 5, 5);
            dc.DrawText(ft, new Point(bx + 7, ay + 10 - ft.Height / 2));
        }
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (TL == null || TL.Duration <= 0) return;
        double h = Math.Max(TL.AudY + Timeline.AudH, TL.ActualHeight - 2);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // cursor: same clock as the ruler (in output view the second of the finished video)
        double top = TL.ViewTop;   // the ruler stays on top during vertical scrolling
        if (TL.HoverX >= Timeline.Left && TL.HoverX <= ActualWidth - Timeline.Pad)
        {
            double v = Math.Clamp(TL.TV(TL.HoverX), 0, TL.ViewDuration);
            double hx = TL.XV(v);
            dc.DrawLine(HoverPen, new Point(hx + 0.5, top + Timeline.RulerH), new Point(hx + 0.5, h));
            var ft = new FormattedText(TimeFmt.Fmt(v), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, TipFg, dip);
            double bx = Math.Clamp(hx - ft.Width / 2 - 6, Timeline.HeaderW, ActualWidth - ft.Width - 12);
            dc.DrawRoundedRectangle(TipBg, null, new Rect(bx, top + 3, ft.Width + 12, 18), 4, 4);
            dc.DrawText(ft, new Point(bx + 6, top + 4.5));
        }

        // magnet: the snapped position
        if (TL.SnapX >= Timeline.HeaderW)
            dc.DrawLine(SnapPen, new Point(Math.Round(TL.SnapX) + 0.5, top + Timeline.RulerH), new Point(Math.Round(TL.SnapX) + 0.5, h));

        // ghost of the item dragged from the library: where and how long it will land
        if (TL.DropGhost is { } gh) DrawGhost(dc, gh, dip);

        // while dragging: trimmed duration / the moved clip's new order
        if (!string.IsNullOrEmpty(TL.DragTip))
        {
            var ft = new FormattedText(TL.DragTip, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, Brushes.White, dip);
            double bx = Math.Clamp(TL.DragTipX - ft.Width / 2 - 6, Timeline.HeaderW, Math.Max(Timeline.HeaderW, ActualWidth - ft.Width - 12));
            double ty = TL.DragTipY >= 0 ? TL.DragTipY : TL.VidY + 4;
            dc.DrawRoundedRectangle(DragBg, null, new Rect(bx, ty, ft.Width + 12, 18), 4, 4);
            dc.DrawText(ft, new Point(bx + 6, ty + 1.5));
        }

        double x = TL.X(TL.Playhead);
        if (x < Timeline.Left - 8 || x > ActualWidth - Timeline.Pad + 8) return;
        dc.PushClip(new RectangleGeometry(new Rect(Timeline.HeaderW, 0, Math.Max(0, ActualWidth - Timeline.HeaderW), Math.Max(0, ActualHeight))));
        dc.DrawLine(HeadPen, new Point(x, top + 10), new Point(x, h + 2));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x - 6, top + 1), true, true);
            c.LineTo(new Point(x + 6, top + 1), true, false);
            c.LineTo(new Point(x + 6, top + 9), true, false);
            c.LineTo(new Point(x, top + 15), true, false);
            c.LineTo(new Point(x - 6, top + 9), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(HeadBrush, null, g);
        dc.Pop();
    }
}
