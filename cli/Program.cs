using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using VideoEditor;

namespace CutlineCli;

/// cutline-cli: creates, edits and exports Cutline projects without opening the UI.
static partial class Program
{
#if MAC
    /// Started by the app's own Main ("Cutline --cli …", Mac\MacProgram.cs), which has prepared drawing without a window
    public static int Start(string[] args)
#else
    [STAThread]
    static int Main(string[] args)
#endif
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        // generated file / folder names use the app's language (help and messages are not localized)
        try { Loc.Init(AppSettings.Cur.Language); } catch { }
        int code = 0;
        // WPF rendering (subtitles, layers, flames) needs STA: work runs on this thread's dispatcher.
        // So commands must NOT use .Result / GetAwaiter().GetResult() (deadlock).
        var disp = Dispatcher.CurrentDispatcher;
#if MAC
        SynchronizationContext.SetSynchronizationContext(new Avalonia.Threading.AvaloniaSynchronizationContext(disp, DispatcherPriority.Normal));
        using var stop = new CancellationTokenSource();
        disp.BeginInvoke(async () =>
        {
            try { code = await Run(args); }
            finally { stop.Cancel(); }
        });
        disp.MainLoop(stop.Token);
#else
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(disp));
        disp.BeginInvoke(async () =>
        {
            try { code = await Run(args); }
            finally { disp.InvokeShutdown(); }
        });
        Dispatcher.Run();
#endif
        return code;
    }

#if MAC
    const string TemplatesPlace = "~/Library/Application Support/Creaps/Cutline/Templates";
#else
    const string TemplatesPlace = "%APPDATA%\\Creaps\\Cutline\\Templates";
#endif

    static async Task<int> Run(string[] raw)
    {
        var a = raw.ToList();
        // global options (valid for every command)
        Out.Json = a.Remove("--json");
        Out.Quiet = a.Remove("--quiet") | a.Remove("-q");
        Proj.NoBackup = a.Remove("--no-backup");
        Proj.Force = a.Remove("--force");
        bool help = a.Remove("--help") | a.Remove("-h") | a.Remove("/?");
        string name = a.Count > 0 ? a[0] : "help";
        if (help) { a = new() { "help", name == "help" ? null : name }; a.RemoveAll(x => x == null); name = "help"; }
        var cmd = Find(name);
        try
        {
            if (cmd == null)
            {
                var sug = P.Suggest(name, Commands.Select(c => c.Name).Concat(Commands.SelectMany(c => c.Aliases ?? Array.Empty<string>())));
                throw new CliError($"Unknown command: {name}" + (sug != null ? $" (did you mean: {sug}?)" : ""), "Command list: cutline-cli help", 2);
            }
            if (cmd.Name is not ("help" or "keys" or "templates") && !FF.Available)
            {
                // without ffmpeg it is downloaded without asking into the shared folder (%LOCALAPPDATA%\Creaps\ffmpeg, shared with Alchemy / Capture)
                Out.Log("ffmpeg not found, downloading: " + FfmpegSetup.SharedDir);
                int lastPct = -10;
                var ok = await FfmpegSetup.EnsureAsync(p => { int pc = (int)(p * 100); if (p >= 0 && pc - lastPct >= 10) { lastPct = pc; Out.Log($"ffmpeg {pc}%"); } });
                if (!ok) throw new CliError("Could not download ffmpeg: " + FfmpegSetup.LastError, "Check the internet connection and try again. Searched: " + Path.Combine(AppContext.BaseDirectory, "ffmpeg") + ", " + FfmpegSetup.SharedDir + ", PATH");
            }
            int code = await cmd.Run(new Args(cmd, a.Skip(1)));
            Out.Finish(cmd.Name);
            return code;
        }
        catch (CliError e) { Out.Fail(cmd?.Name ?? name, e.Message, e.Hint); return e.Code; }
        catch (FileNotFoundException e) { Out.Fail(cmd?.Name ?? name, "File not found: " + (e.FileName ?? e.Message), null); return 1; }
        catch (DirectoryNotFoundException e) { Out.Fail(cmd?.Name ?? name, "Folder not found: " + e.Message, null); return 1; }
        catch (UnauthorizedAccessException e) { Out.Fail(cmd?.Name ?? name, "Cannot access the file (read-only or in use by another program): " + e.Message, null); return 1; }
        catch (JsonException e) { Out.Fail(cmd?.Name ?? name, "Cannot read JSON: " + e.Message, null); return 1; }
        catch (IOException e) { Out.Fail(cmd?.Name ?? name, "File error: " + e.Message, null); return 1; }
        catch (Exception e) when (e is NullReferenceException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidCastException or KeyNotFoundException)
        { Out.Fail(cmd?.Name ?? name, $"{e.GetType().Name}: {e.Message}", "This is a bug in cutline-cli (program defect); note the command and the project."); return 1; }
        catch (Exception e) { Out.Fail(cmd?.Name ?? name, e.Message, null); return 1; }
    }

    static Cmd Find(string n) => Commands.FirstOrDefault(c => c.Name == n || (c.Aliases?.Contains(n) ?? false));

    // ================================================================ command list
    static readonly string[] GroupOrder = { "Info", "Project", "Edit", "Audio", "Layer", "Subtitles", "Output" };

    static readonly List<Cmd> Commands = new()
    {
        new("help", "Info", "help [command]", "Command list or details of one command", HelpCmd, new[] { "cutline-cli help add-text", "cutline-cli add-text --help" }),
        new("info", "Info", "info <file>...", "Video/audio file info: duration, size, fps, audio", Info, new[] { "cutline-cli info a.mp4 b.mov --json" }),
        new("show", "Info", "show <project>", "Full project summary: clips (with output times), parts, music, look, layers, subtitles, warnings", Show),
        new("parts", "Info", "parts <project>", "Edit parts (what remains after cuts): source and output range, speed, reverse", Parts),
        new("layers", "Info", "layers <project>", "Lists layers with their numbers (numbering starts at 1; used by layer-set / remove-layer)", ListLayers),
        new("subs", "Info", "subs <project>", "Lists subtitle lines with OUTPUT times", ListSubs),
        new("keys", "Info", "keys", "Lists of valid values: effect, transition, animation, mask, layout, template, subtitle style, ramp", Keys, null, new[] { "transitions" }),
        new("validate", "Info", "validate <project>", "Checks the project: missing files, invalid values, layers outside the video, duration mismatches. Exit code 1 if there are errors", Validate, null, new[] { "doctor", "check" }),
        new("get", "Info", "get <project> [Field[.Sub]]", "Prints a field's value as JSON (whole project if no field is given). List indexes start at 1: Layers.2.Text", GetField, new[] { "cutline-cli get p.cutline Mp3Vol", "cutline-cli get p.cutline Layers.1" }),
        new("history", "Info", "history <project>", "Project backups (taken before every writing command; same folder as Cutline's Save history)", History),

        new("new", "Project", "new <project> <video>... [--mp3 music] [--mute]", "New project joining the videos in the given order. Use --force to overwrite an existing project", New, new[] { "cutline-cli new \"$P\" 1.mp4 2.mov --mute --mp3 song.mp3" }),
        new("set", "Project", "set <project> <Field[.Sub]> <value>", "Sets any project field. Field names are case-insensitive; value is JSON or plain text. Does not write a value that would break the project", SetField,
            new[] { "cutline-cli set p.cutline FxKey cinema", "cutline-cli set p.cutline Mp3Vol 40%", "cutline-cli set p.cutline Ai '{\"Bg\":\"blur\",\"Glow\":true}'", "cutline-cli set p.cutline Layers.2.BgColor #80000000" }),
        new("undo", "Project", "undo <project>", "Undoes the last change (from backup). Can be called repeatedly", UndoCmd),
        new("redo", "Project", "redo <project>", "Redoes what was undone", RedoCmd),
        new("aspect", "Project", "aspect <project> [9:16|16:9|1:1|4:5|original|ratio] [--fill crop|black|blur]", "Output aspect ratio (Cutline's ratio menu). --fill crop crops from the center; black / blur fit the whole picture on a canvas of this ratio with black or blurred edges. Without --fill the project's edge setting is used (default blur). Only --fill: edges of clips with a different ratio. Layers stay in place on the content. Without a ratio it prints the current one", AspectCmd,
            new[] { "cutline-cli aspect p.cutline 9:16 --fill blur", "cutline-cli aspect p.cutline 1:1 --fill crop", "cutline-cli aspect p.cutline original", "cutline-cli aspect p.cutline --fill black" }, new[] { "ratio" }),
        new("templates", "Project", "templates", "Lists saved templates (" + TemplatesPlace + ")", TemplatesCmd),
        new("save-template", "Project", "save-template <project> <name|file.cutline-template>", "Saves the project's edit (cuts, speed, transitions, text, subtitles, music, effects) as a template", SaveTemplate),
        new("from-template", "Project", "from-template <template> <new_project> <video>...", "Builds a new project by filling the template with new videos; cuts are scaled to the new durations. Template: name or file path", FromTemplate),

        new("add-clip", "Edit", "add-clip <project> <video>... [--at index]", "Adds videos to the edit (default at the end; --at 1 = at the start). Parts, transitions, subtitles and layers stay attached to their clips", AddClip),
        new("remove-clip", "Edit", "remove-clip <project> <index>", "Removes a clip from the edit (with its parts, transition and subtitles)", RemoveClip),
        new("move-clip", "Edit", "move-clip <project> <index> <new_index>", "Changes a clip's position", MoveClip),
        new("keep-range", "Edit", "keep-range <project> <start> <end> [--source] [--layers-stay]", "Keeps only this range and drops the rest. Times are OUTPUT seconds (--source: joined source seconds)", KeepRange),
        new("cut-range", "Edit", "cut-range <project> <start> <end> [--source] [--layers-stay]", "Cuts (drops) the range. Later layers shift with the content (not with --layers-stay)", CutRange, new[] { "cutline-cli cut-range p.cutline 4.5 6", "cutline-cli cut-range p.cutline 0:12 0:14.5" }),
        new("split", "Edit", "split <project> <sec>... [--source]", "Splits the main-track part at the given times (then edit them one by one with part-set / part-delete). To split a layer on an upper track: layer-split", SplitCmd),
        new("part-set", "Edit", "part-set <project> <no|all> [--speed 0.1–10] [--reverse|--no-reverse] [--mute|--unmute] [--volume 0–3] [--fade-in sec] [--fade-out sec] [--pitch|--keep-pitch] [--bright B] [--contrast C] [--sat S] [--gamma G] [--fill crop|black|blur|auto] [--zoom 0.1–5] [--x −1…1] [--y −1…1] [--rot 0|90|180|270] [--angle −180…180] [--crop left,top,right,bottom|--no-crop] [--flip-h|--no-flip-h] [--flip-v|--no-flip-v] [--reset-view] [--clear] [--layers-stay]",
            "Part speed, reverse playback, audio, color and picture. Audio: mute, level, fade in / out, pitch; picture: edges, scale, position, rotate (--rot multiples of 90, --angle free angle), crop, mirror. --crop: crop from the edges as a fraction of the picture's width / height (0.1 = 10%); the remaining area stays in place. --mute silences the audio, the level is kept. --pitch: pitch changes with speed too (default keeps pitch). --fill auto = the project's edge setting. --reset-view clears the picture settings, --clear clears every part-specific setting", PartSet,
            new[] { "cutline-cli part-set p.cutline 2 --speed 0.5", "cutline-cli part-set p.cutline 3 --reverse", "cutline-cli part-set p.cutline all --mute", "cutline-cli part-set p.cutline 2 --fade-in 0.5 --fade-out 1", "cutline-cli part-set p.cutline 4 --fill blur --zoom 120% --rot 90", "cutline-cli part-set p.cutline 2 --angle 15 --crop 0.1,0,0.1,0" }),
        new("part-delete", "Edit", "part-delete <project> <no>... [--layers-stay]", "Drops parts from the edit", PartDelete),
        new("ramp", "Edit", "ramp <project> <no> <hero|montage|speedup|slowdown|bullet> [--layers-stay]", "Applies a speed ramp to a part (split into 12 sub-parts)", RampCmd),
        new("reset-cuts", "Edit", "reset-cuts <project> [--layers-stay]", "Removes all cuts and part settings (videos from start to end)", ResetCuts),
        new("cut-silence", "Edit", "cut-silence <project> [--db -35] [--min 0.6] [--pad 0.12] [--dry] [--layers-stay]", "Finds and cuts silences in speech. --dry only lists them", CutSilence),
        new("beats", "Edit", "beats <project> [--every N] [--split] [--video]", "Lists the beats of the music (or the video if there is none) in OUTPUT time. --split splits the edit at the beats, --every 2 every 2nd beat", Beats),
        new("freeze", "Edit", "freeze <project> <sec> [--dur 2]", "Freezes a frame (Cutline's Freeze). The frame at that moment becomes a silent clip of --dur sec and is inserted (a clip is split if the moment is inside it). The clip is written to the \"Frozen frames\" folder next to the project (folder name follows the app language). Later layers shift with the content. For a video on an upper track: layer-freeze", FreezeCmd,
            new[] { "cutline-cli freeze p.cutline 4.2", "cutline-cli freeze p.cutline 0:12 --dur 1.5" }),
        new("set-trans", "Edit", "set-trans <project> <index|all> <type> [dur_sec]", "Clip transition: index 1 = between clip 1 and clip 2. Type none = hard cut", SetTrans, new[] { "cutline-cli set-trans p.cutline all whip_left 0.6", "cutline-cli set-trans p.cutline 2 burn_up 1.2" }, new[] { "transition" }),

        new("music", "Audio", "music <project> [music|none] [--volume 0–3] [--start 1:42] [--at sec] [--in sec] [--len sec] [--fade-in sec] [--fade-out sec] [--loop|--no-loop] [--duck|--no-duck] [--mute-video|--unmute-video]", "Adds, replaces, removes or adjusts music. Without a file the existing music is adjusted. --start: from which second of the song; --at: at which second of the video it starts; --in: extra seconds skipped in the song; --len: music duration (0 = to the end); --fade-in / --fade-out: fade in / out (sec)", Music,
            new[] { "cutline-cli music p.cutline song.mp3 --volume 40% --start 1:42", "cutline-cli music p.cutline --at 3 --len 10 --fade-out 2", "cutline-cli music p.cutline none" }),

        new("add-text", "Layer", "add-text <project> \"<text>\" --at sec --dur sec [--end sec] [--x 0.5 --y 0.8 --scale 1 --rot 0 --opacity 1 --font F --color #FFFFFF --bg-color #99000000 --nobg --anim A --track N]", "Text layer (black box by default; --nobg outlined). \\n = new line. --track N: track (2 = V2); if not given, the first track free at that time; if the track is busy, the next free track above", AddText),
        new("add-title", "Layer", "add-title <project> <template> \"<text>\" [--sub \"second line\"] --at sec --dur sec [--end sec] [--x --y --scale --rot --opacity --color --anim --track]", "Ready-made title template (list: cutline-cli keys)", AddTitle),
        new("add-image", "Layer", "add-image <project> <image> --at sec --dur sec [--end sec] [--layout pip|full|circle|split] [--mask M] [--x --y --scale --rot --opacity --anim --track]", "Image layer", AddImage),
        new("add-video", "Layer", "add-video <project> <video> --at sec [--dur sec] [--end sec] [--in sec] [--speed 0.1–10] [--layout full|pip|circle|split] [--mask M] [--cut] [--mute] [--volume 0–3] [--reverse] [--x --y --scale --rot --opacity --anim --track]", "Video layer (full screen by default). --in: from which second of the video; --speed: layer speed (duration = remaining video / speed); --mute silences the audio; --reverse plays backwards (in the output); --cut separates the person from the background (AI)", AddVideo,
            new[] { "cutline-cli add-video p.cutline b.mp4 --at 2 --layout pip", "cutline-cli add-video p.cutline b.mp4 --at 0 --in 60 --speed 0.5 --volume 50%" }),
        new("layer-set", "Layer", "layer-set <project> <no|all> [--at sec] [--dur sec] [--end sec] [--x X] [--y Y] [--scale S] [--rot R] [--opacity O] [--text \"…\"] [--sub \"…\"] [--font F] [--color #] [--bg-color #] [--bg|--nobg] [--anim A] [--anim-in|--no-anim-in] [--anim-out|--no-anim-out] [--mask M] [--track N] [--speed 0.1–10] [--in sec] [--volume 0–3] [--mute|--unmute] [--reverse|--no-reverse] [--bright B] [--contrast C] [--sat S] [--gamma G] [--cut|--no-cut] [--crop left,top,right,bottom|--no-crop] [--show|--hide]",
            "Edits / moves a layer. With --at but without --dur the duration is kept. On a video layer: --speed (start fixed, duration scales with speed), --in (source in-point; the layer stays in place), --volume / --mute, --reverse, color. On an image / video layer --crop crops from the edges (0.1 = 10%; the remaining area stays in place). --no-anim-in / --no-anim-out turn off the in / out animation", LayerSet,
            new[] { "cutline-cli layer-set p.cutline 2 --at 4 --y 0.15", "cutline-cli layer-set p.cutline all --anim pop", "cutline-cli layer-set p.cutline 1 --speed 2 --mute", "cutline-cli layer-set p.cutline 1 --in 12.5", "cutline-cli layer-set p.cutline 1 --crop 0.2,0,0.2,0" }),
        new("layer-split", "Layer", "layer-split <project> <no> <sec>...", "Splits a layer at the given times (in Cutline: S / Split with the layer selected). On a video layer the right part continues from the same point; keyframes are split. Times are OUTPUT seconds. Layer numbers change afterwards", LayerSplit,
            new[] { "cutline-cli layer-split p.cutline 1 4.5", "cutline-cli layer-split p.cutline 2 3 6 9" }),
        new("layer-freeze", "Layer", "layer-freeze <project> <no> <sec> [--dur 2]", "Freezes a frame of a video layer (Cutline's Freeze). The frame at that moment becomes an image layer of --dur sec on the same track, same position and size; the layer is split and the rest shifts. The image is written to the \"Frozen frames\" folder next to the project (folder name follows the app language)", LayerFreeze,
            new[] { "cutline-cli layer-freeze p.cutline 1 5.2", "cutline-cli layer-freeze p.cutline 2 0:12 --dur 1.5" }),
        new("layer-key", "Layer", "layer-key <project> <no> <sec> [--x X] [--y Y] [--scale S] [--rot R] [--opacity O] | layer-key <project> <no> --clear", "Adds / updates a keyframe. <sec> is an OUTPUT second (inside the layer). Values not given are taken from the current value at that moment", LayerKey,
            new[] { "cutline-cli layer-key p.cutline 1 2 --x 0.2", "cutline-cli layer-key p.cutline 1 4 --x 0.8 --scale 1.5" }),
        new("remove-layer", "Layer", "remove-layer <project> <no...|all>", "Deletes layer(s)", RemoveLayer),
        new("track", "Layer", "track <project> [track] [--hide|--show] [--mute|--unmute] [--lock|--unlock]", "Track state (Cutline's track header buttons). V2… hide / mute / lock; V1 --mute = the videos' audio; music --mute. Without a track it lists the tracks", TrackCmd,
            new[] { "cutline-cli track p.cutline", "cutline-cli track p.cutline V3 --hide", "cutline-cli track p.cutline music --mute", "cutline-cli track p.cutline V1 --lock" }),

        new("add-sub", "Subtitles", "add-sub <project> <start_sec> <end_sec> \"<text>\"", "Adds a subtitle line. Times are OUTPUT seconds (converted to source time in the file). \\n = new line", AddSub),
        new("sub-set", "Subtitles", "sub-set <project> <no> [--text \"…\"] [--start sec] [--end sec]", "Edits a subtitle line (times are OUTPUT seconds)", SubSet),
        new("remove-sub", "Subtitles", "remove-sub <project> <no...|all>", "Deletes subtitle line(s)", RemoveSub, null, new[] { "clear-subs" }),
        new("import-subs", "Subtitles", "import-subs <project> <file.srt|vtt|ass> [--output-time] [--append]", "Loads a subtitle file. By default times are taken as source video time (like Cutline); --output-time: time of the finished video", ImportSubs),
        new("export-srt", "Subtitles", "export-srt <project> <output.srt>", "Writes the subtitles as SRT in the finished video's time", ExportSrt),
        new("sub-style", "Subtitles", "sub-style <project> [style] [--pos top|middle|bottom] [--size N] [--font F] [--color #] [--upper|--no-upper] [--burn|--no-burn]", "Subtitle style (list: cutline-cli keys). --no-burn does not burn them into the video", SubStyleCmd),
        new("auto-subs", "Subtitles", "auto-subs <project> [--short] [--lang en]", "Subtitles from speech (Whisper, GPU). --short = 1-3 word TikTok style. Replaces existing subtitles (a backup is taken). The same audio comes from the cache", AutoSubs),

        new("export", "Output", "export <project> <output.mp4|mkv|mov|mp3> [--height N] [--fps N] [--cq N] [--codec h264|hevc|av1] [--cpu]", "Renders the finished video with the app's export pipeline. Defaults come from Cutline's settings", Export),
        new("preview", "Output", "preview <project> <output.mp4> [--from sec] [--to sec] [--height 480]", "Quick low-resolution preview video (cached; shared with frames)", Preview),
        new("frames", "Output", "frames <project> <folder> [sec...] [--every N] [--height 640] [--sheet file.png]", "Check frames (PNG) from the finished result. --sheet collects them all into one labeled image. The preview is cached", Frames,
            new[] { "cutline-cli frames p.cutline frames 0.5 3 7.2", "cutline-cli frames p.cutline frames --every 2 --sheet frames/all.png" }),
        new("fx-sheet", "Output", "fx-sheet <video> <sec> <output.png> [--k 1]", "Shows all look effects side by side on one frame", FxSheet),
    };

    // ================================================================ help
    static Task<int> HelpCmd(Args a)
    {
        var p = a.Pos(0, 1);
        if (p.Count == 1)
        {
            var c = Find(p[0]) ?? throw new CliError("Unknown command: " + p[0], "Command list: cutline-cli help", 2);
            if (Out.Json) { Out.Put("name", c.Name); Out.Put("usage", "cutline-cli " + c.Usage); Out.Put("description", c.Desc); Out.Put("options", c.Options.ToList()); Out.Put("examples", c.Examples); Out.Put("aliases", c.Aliases); return Task.FromResult(0); }
            Out.Say("cutline-cli " + c.Usage);
            Out.Say();
            Out.Say("  " + c.Desc);
            if (c.Aliases?.Length > 0) Out.Say("  Aliases: " + string.Join(", ", c.Aliases));
            if (c.Examples?.Length > 0) { Out.Say(); Out.Say("Examples:"); foreach (var e in c.Examples) Out.Say("  " + e); }
            Out.Say();
            Out.Say("Global options: --json (machine-readable output)  --quiet (no progress)  --no-backup  --force");
            return Task.FromResult(0);
        }
        if (Out.Json) { Out.Put("commands", Commands.Select(c => new { name = c.Name, group = c.Group, usage = "cutline-cli " + c.Usage, description = c.Desc, aliases = c.Aliases })); return Task.FromResult(0); }
        Out.Say("cutline-cli — builds, edits and exports Cutline projects without opening the UI");
        Out.Say();
        foreach (var g in GroupOrder)
        {
            Out.Say(g.ToUpperInvariant());
            foreach (var c in Commands.Where(c => c.Group == g))
                Out.Say($"  {c.Name,-14} {Short(c.Desc)}");
            Out.Say();
        }
        Out.Say("Details and examples: cutline-cli help <command>   (or cutline-cli <command> --help)");
        Out.Say();
        Out.Say("TIME: layers, subtitle commands, keep/cut-range, split, frames and beats work in OUTPUT seconds");
        Out.Say("  (seconds in the finished video). Times can be written 12.5, 1:42 or 1:02:03.5. In numbers 40% = 0.4.");
        Out.Say("NUMBERS: clip, part, layer and subtitle numbers start at 1 (as listed by show/parts/layers/subs).");
        Out.Say("LIMITS: speed 0.1–10 (part, whole video, video layer), volume 0–3 (300%; part, layer, music).");
        Out.Say("SAFETY: every writing command takes a backup first (cutline-cli history / undo). Changes that would break the project are not written.");
        Out.Say("GLOBAL OPTIONS: --json  --quiet  --no-backup  --force");
        return Task.FromResult(0);
    }

    /// First sentence of a description (period + whitespace + capital letter or option dash)
    static string Short(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, @"\.\s+(?=[A-Z-])");
        var r = m.Success ? s[..m.Index] : s;
        return r.Length > 100 ? r[..97] + "…" : r;
    }
}
