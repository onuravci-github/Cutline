using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace VideoEditor;

/// Project file (.cutline; legacy .kesit): videos, cuts, settings, layers and subtitles. Media files are not copied; their paths are stored.
public class ProjectFile
{
    public int Version = 1;
    public List<string> Clips = new();
    public List<double> ClipDurs = new();
    public List<SegDto> Segs = new();
    public List<TransDto> Trans = new();   // clip transitions (At = index of the clip the transition enters)
    public List<string> Media = new();     // files in the media panel (even if not in the edit)
    public bool Denoise, Normalize, Duck, Stabilize;
    public AiFx Ai;
    public string Lut;
    public Look G = new();
    public int Rot;
    public bool FlipH, FlipV, Mute;
    public double FadeIn, FadeOut;
    public string Mp3;
    public double Mp3Vol = 1, Mp3Offset;
    /// IP8 (nle-21): music trimming. Mp3In: extra seconds skipped from the start of the song (≥ 0; on top of Mp3Offset if that is negative).
    /// Mp3Len: the music lasts this many seconds starting at the Mp3Offset moment (0 = to the end of the song / video). Both 0 in old projects.
    public double Mp3In, Mp3Len;
    public bool Mp3Loop;
    /// UX round 2: music fade in / out (s; 0 = none). Measured from the music's visible start / end (MusicClip.Start / End).
    public double Mp3FadeIn, Mp3FadeOut;
    public string FxKey = "none";
    public double FxK = 1;
    public double CropX, CropY, CropW, CropH;
    /// Canvas aspect (width / height; IP7, preview-15): 0 = none (the video's or the crop's own aspect). If set, the video (after cropping) is FITTED
    /// into a canvas of this aspect and the remaining edges are filled per CanvasBg: "black" (also null) or "blur" (an enlarged, blurred copy of the video).
    /// Canvas size: grown from the video's short side (never shrunk; CanvasMap.CanvasSize). Layers and subtitles are relative to the canvas. Ignored while smart 9:16 crop is on.
    public double CanvasA;
    public string CanvasBg;
    /// UX round 2: edge mode for main-track clips with a different aspect: "crop" (fill), "black" (black bars), "blur" (blurred bars). null = "blur".
    /// A part can override it with SegDto.View.Fill (ClipFrame).
    public string Fill;
    public List<OverlayLayer> Layers = new();
    public List<TrackState> Tracks = new();   // track states (hidden / muted / locked); empty = all on. Track: 0 = V2, −1 = V1, −2 = music
    public List<SubCue> Subs = new();
    public SubStyle SubStyle;
    public string SubFile;
    public double SubOffset;
    public bool SubBurn = true, SubSaveSrt;
    public double Pos;

    public static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true, WriteIndented = true, Converters = { new ColorJson(), new JsonStringEnumConverter() },
        IgnoreReadOnlyProperties = true, IgnoreReadOnlyFields = true,
    };
}

public class SegDto
{
    public double Start, End;
    public double? Speed, Bright, Contrast, Sat, Gamma, Volume;
    public bool Mute;      // the part's audio is off (UI2; false if absent)
    public bool Reverse;
    public SegView View;                    // UX round 2: appearance on the canvas (edge, scale, position, rotate, mirror); null = default
    public double AFadeIn, AFadeOut;        // UX round 2: audio fade in / out (s)
    public bool PitchShift;                 // UX round 2: pitch changes with speed too (false = pitch preserved)
}

class ColorJson : JsonConverter<Color>
{
    public override Color Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        try { return (Color)ColorConverter.ConvertFromString(r.GetString()); } catch { return Colors.White; }
    }
    public override void Write(Utf8JsonWriter w, Color c, JsonSerializerOptions o) => w.WriteStringValue($"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
}

