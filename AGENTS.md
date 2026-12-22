# Cutline — video editing guide for AI agents

This folder contains **Cutline** (formerly Kesit): the user's own video editor (Windows, .NET 10 WPF, Creaps).
When the user asks for something like "join these videos", "add subtitles", "add the music", "edit the video",
do the work **with `cutline-cli.exe` and through a `.cutline` project file**. Do not use the screen (mouse/keyboard).

- Talk to the user in their language.
- The user opens the result in Cutline, checks it and tells you what to change. So at the end of every job
  leave both the finished video and the project file.

## Paths

`<Cutline>` = the folder Cutline is installed in: `%LOCALAPPDATA%\Programs\Creaps\Cutline\` if installed with Setup,
the repo's `App\` folder if built from source with `Build.cmd`. This file (`AGENTS.md`) is also in the install folder.

| What | Path |
|---|---|
| CLI | `<Cutline>\cutline-cli.exe` |
| App | `<Cutline>\Cutline.exe` (`Cutline.exe <project.cutline>` opens the project) |
| ffmpeg / ffprobe | `<Cutline>\ffmpeg\`; otherwise `%LOCALAPPDATA%\Creaps\ffmpeg\` (the CLI and the app download it there themselves the first time it is needed), then PATH |
| AI script | `<Cutline>\ai\cutline_ai.py` (the CLI calls it itself; optional component, see below) |
| Upscaling / frame interpolation | `<Cutline>\ai\realesrgan\`, `<Cutline>\ai\rife\` (come with Setup) |
| Default project folder | `%USERPROFILE%\Documents\Kesit Projeleri\` (if it exists, from an old install), otherwise `%USERPROFILE%\Documents\Cutline Projects\` |
| App settings | `%APPDATA%\Creaps\Cutline\settings.json` (the CLI reads the export defaults too; on first run the old `ayarlar.json` / `%APPDATA%\Kesit` is migrated here) |
| Templates | `%APPDATA%\Creaps\Cutline\Templates\*.cutline-template` (migrated from an old install: legacy `*.kesit-sablon` files are still read) |
| AI cache | `%LOCALAPPDATA%\Creaps\Cutline\ai\` |

**On a Mac** the same commands and project files work; only the places differ: CLI `/Applications/Cutline.app/Contents/Resources/cutline-cli`,
app `open -a Cutline <project.cutline>`, ffmpeg in `Cutline.app/Contents/Helpers`, settings and templates in
`~/Library/Application Support/Creaps/Cutline/`, cache in `~/Library/Caches/Creaps.Cutline/`, projects in `~/Documents/Cutline Projects/`.
Not in the Mac version: AI upscaling / frame interpolation and stabilization (a project that uses stabilization exports without it, with a note).
A project from another computer (Windows ↔ Mac): copy its folder with the videos; the files are found next to the project, in the same subfolders and
up to two folders up.

Below, `cutline-cli` means `<Cutline>\cutline-cli.exe` (it is not on PATH; call it by full path).
Full command list: `cutline-cli help`; details and examples for one command: `cutline-cli help <command>`.
Legacy `.kesit` projects and `.kesit-sablon` templates also open; new projects are saved as `.cutline`.

## How to work

1. **Understand.** Which videos, in what order, what text? If unclear, ask, especially about text content and
   the start point of the music. Use `cutline-cli info <video>...` to get durations.
2. **Set up the project.** Put project files in a `<job name>\` folder inside the default project folder (table above):
   `cutline-cli new <project.cutline> <video1> <video2> ... [--mp3 music.mp3] [--mute]`
3. **Edit.** With the commands below. To see what you did: `cutline-cli show <project>` (everything, in output time),
   `cutline-cli parts`, `cutline-cli layers`, `cutline-cli subs`. If something goes wrong: `cutline-cli undo <project>`.
4. **Validate.** `cutline-cli validate <project>`: missing files, invalid values, layers extending past the video. Exit code 1 on errors.
5. **Export.** `cutline-cli export <project.cutline> <output.mp4>`. The output can be named like `<job name>_FINAL.mp4`.
6. **Check.** `cutline-cli frames <project> <folder> <sec> <sec> ... --sheet <folder>\all.png` extracts PNGs at key
   moments and collects them all into one labeled image. **Actually look** at these images (is the text readable, is the
   person in frame, is the transition right?). Do not say "done" without looking. For a short video preview use `cutline-cli preview`.
7. **Report.** Briefly write what you did, where the files are, and what you could and could not check.
   Say "To open in Cutline: `Cutline.exe "<project.cutline>"`".

### Important rules

- **Never overwrite the user's source videos.** Write output to a separate file. (`export` and `preview`
  already refuse to overwrite a file the project uses.)
- **Every writing command makes a backup first** (hidden `.<project name>_history\` folder, the same as Cutline's "Save history";
  backups of older projects are read too). `cutline-cli undo <project>` undoes the last change (can be called repeatedly),
  `cutline-cli redo` redoes, `cutline-cli history` lists.
- **Changes that would break the project are not written** (unknown effect/transition/animation, missing file, reversed range…).
  The command fails and states the reason. To write anyway use `--force` (rarely needed).
- `new` does not overwrite an existing project; with `--force` it does (the old one is backed up).
- A `.cutline` file is JSON. Use `set` instead of editing by hand: it validates the field name and value. If you do edit by hand,
  make sure you leave valid JSON and run `cutline-cli validate` afterwards. Do not accidentally redirect a test tool's output
  over a `.cutline` file: this has happened before (if it does, `cutline-cli undo`).
- If the Cutline app has the same project open and saves it there, your changes can be overwritten. The CLI prints a
  `WARNING:` if the project is open in Cutline. After an important change tell the user "close the project in Cutline and reopen it".
- AI steps (person analysis, auto subtitles) run on the GPU. The first run can take a few minutes,
  after that results come from the cache (`%LOCALAPPDATA%\Creaps\Cutline\ai\`; transcripts of the same audio are cached too).
  Run long commands in the background or with a long timeout. These are an **optional component**: if the computer lacks Python 3
  and the `torch`, `transformers`, `pillow`, `numpy` packages, the related commands (`add-video --cut`, `auto-subs`, exporting `Ai` effects)
  stop with a clear error. Models are downloaded to the Hugging Face cache on first run and used offline afterwards.
- `frames` and `preview` produce a low-resolution preview and cache it: as long as the project does not change, a second
  call returns instantly.
- Quoting in PowerShell: give text in `"..."`. Single quotes for JSON values: `'{"Bg":"blur"}'`.
  Plain text values can go unquoted: `set p.cutline FxKey cinema`.
- Do not build very long chains in one PowerShell call. If it hangs, run the steps one by one.

### Output, errors and exit codes

- **`--json`**: every command writes a single JSON object: `{"ok": true, "command": "...", ...}` or
  `{"ok": false, "error": "...", "hint": "..."}`. Warnings go in a `"warnings"` array. As an agent, use `--json` when you
  need to read the result (durations, numbers, frame paths).
- In plain output, errors are written to stderr as `ERROR: …` and `Hint: …`, warnings as `WARNING: …`. Progress (`40%`, `… encoding`)
  goes to stderr; `--quiet` silences it.
- Exit code: `0` success, `1` error, `2` usage error (wrong/missing argument, unknown option).
- Unknown options or values are rejected and the closest valid one is suggested (`--colr` → `--color?`).
- Global options on every command: `--json`, `--quiet`, `--no-backup`, `--force`, `--help`.

## Time and numbers

- **Output time:** the second in the finished video, i.e. time after cuts and speed changes. **All commands work in
  output time**: layers (`--at`, `--dur`, `--end`), `add-sub`/`sub-set`, `keep-range`/`cut-range`, `split`,
  `layer-key`, `frames`, `preview`, `beats` output. `show`, `layers`, `subs`, `parts` also display output time.
- **Source time:** the second in the clips placed end to end. In the file, `Segs` (parts) and `Subs[].Start/End` are
  stored in this unit; the commands convert themselves. For `keep-range`/`cut-range`/`split` source time can be given
  with `--source`. `import-subs` treats the times in the file as source time by default (`--output-time` for output time).
- Times can be written as `12.5`, `0:12.5`, `1:42` or `1:02:03.5`. In numbers `40%` = `0.4`;
  a decimal comma works too.
- **Numbers start at 1**: clip (`show`), part (`parts`), layer (`layers`), subtitle (`subs`). List indexes in `set`/`get`
  field paths also start at 1: `Layers.2.Text`.
- When cuts/speed change (`cut-range`, `keep-range`, `part-set --speed`, `ramp`, `cut-silence`…) **layers move with
  the content** (subtitles move anyway since they are in source time). To keep layers in place use `--layers-stay`.
  When adding/removing/moving clips, layers and subtitles go with their clip. A layer falling entirely inside a cut range is not
  deleted: it stays at the cut point at most 1 s long (a `WARNING` is printed); a layer left past the end of the video is pushed
  against the end; a video layer whose start is cut is trimmed from inside (`SrcIn` increases). The Cutline app does the same
  ("Link" in the timeline toolbar; the timeline shows output time by default, cut areas are not visible).
- Parts split at clip boundaries: even in a new project without cuts each clip is a separate part (`parts`, `part-set` numbers
  match the clips in Cutline). The main track is magnetic: when a part is deleted its gap closes, no hole remains.
- **Limits** (same as Cutline): speed 0.1–10 (part, whole video, video layer), volume 0–3, i.e. up to 300% (part, video layer, music).

## Commands

```
INFO
cutline-cli info <file>...                           duration, size, fps, audio (audio files work too)
cutline-cli show <project>                           everything: clips (with output range), parts, music, audio, look,
                                                     AI, layers, subtitles, warnings
cutline-cli parts <project>                          edit parts: output range ← clip and range within clip, speed, reverse, audio, view
cutline-cli layers <project> / cutline-cli subs <project>   layers / subtitles (number + output time)
cutline-cli keys                                     valid values (effect, transition, animation, mask, layout, template, style, ramp,
                                                     aspect, fill)
cutline-cli validate <project>                       validation (aliases: doctor, check)
cutline-cli get <project> [Field[.Sub]]              value of a field (JSON)
cutline-cli history <project>                        backups

PROJECT
cutline-cli new <project> <video>... [--mp3 m] [--mute]        project joining the videos in order
cutline-cli set <project> <Field[.Sub]> <value>                any field (name case-insensitive, value validated)
cutline-cli undo <project> / cutline-cli redo <project>        undo / redo
cutline-cli aspect <project> [9:16|16:9|1:1|4:5|original] [--fill crop|black|blur]   output aspect (current one if none given)
cutline-cli templates                                          saved templates
cutline-cli save-template <project> <name>                     save the edit as a template
cutline-cli from-template <template> <new_project> <video>...  fill a template with new videos

EDIT (times are output seconds)
cutline-cli add-clip <project> <video>... [--at index]         add clip (at the end by default)
cutline-cli remove-clip <project> <index>                      remove clip
cutline-cli move-clip <project> <index> <new_index>            move clip
cutline-cli keep-range <project> <start> <end>                 keep only this range
cutline-cli cut-range <project> <start> <end>                  cut (remove) the range
cutline-cli split <project> <sec>...                           split the part on the main track (layer on an upper track: layer-split)
cutline-cli part-set <project> <no|all> [--speed 0.1–10] [--reverse|--no-reverse] [--mute|--unmute] [--volume 0–3]
                                [--fade-in sec] [--fade-out sec] [--pitch|--keep-pitch]
                                [--bright B] [--contrast C] [--sat S] [--gamma G]
                                [--fill crop|black|blur|auto] [--zoom 0.1–5] [--x −1…1] [--y −1…1] [--rot 0|90|180|270]
                                [--angle −180…180] [--crop left,top,right,bottom|--no-crop]
                                [--flip-h|--no-flip-h] [--flip-v|--no-flip-v] [--reset-view] [--clear]
cutline-cli part-delete <project> <no>...                      remove parts
cutline-cli ramp <project> <no> <hero|montage|speedup|slowdown|bullet>   speed ramp
cutline-cli reset-cuts <project>                               remove all cuts
cutline-cli cut-silence <project> [--db -35] [--min 0.6] [--pad 0.12] [--dry]   cut silences (--dry: list only)
cutline-cli beats <project> [--every N] [--split] [--video]    music beats (output time); --split splits the edit
cutline-cli freeze <project> <sec> [--dur 2]                   freeze frame: the frame at that moment becomes a silent clip inserted there
cutline-cli set-trans <project> <index|all> <kind> [sec]       clip transition (1 = between clip 1 and 2; none = remove)

AUDIO
cutline-cli music <project> [<music file>|none] [--volume 40%] [--start 1:42 | --at sec] [--in sec] [--len sec]
                                [--fade-in sec] [--fade-out sec] [--loop] [--duck] [--mute-video]

LAYER (times are output seconds)
cutline-cli add-text <project> "<text>" --at sec --dur sec [--end sec] [--x 0.5 --y 0.8 --scale 1 --rot 0 --opacity 1
                --font F --color #FFFFFF --bg-color #99000000 --nobg --anim A --track N]
cutline-cli add-title <project> <template> "<text>" [--sub "<second line>"] --at sec --dur sec [--color accent]
cutline-cli add-image <project> <image> --at sec --dur sec [--layout pip|full|circle|split] [--mask M] [--anim A]
cutline-cli add-video <project> <video> --at sec [--dur sec] [--in sec] [--speed 0.1–10] [--layout full|pip|circle|split] [--mask M]
                [--cut] [--mute] [--volume 0–3] [--reverse]
cutline-cli layer-set <project> <no|all> [--at sec] [--dur sec] [--end sec] [--x --y --scale --rot --opacity] [--text "…"]
                [--font --color --bg-color] [--bg|--nobg] [--anim A] [--anim-in|--no-anim-in] [--anim-out|--no-anim-out]
                [--mask M] [--track N] [--show|--hide]
                on image / video layers: [--crop left,top,right,bottom|--no-crop]
                on video layers: [--speed 0.1–10] [--in sec] [--volume 0–3] [--mute|--unmute] [--reverse|--no-reverse]
                [--bright B] [--contrast C] [--sat S] [--gamma G] [--cut|--no-cut]
cutline-cli layer-key <project> <no> <sec> [--x X --y Y --scale S --rot R --opacity O]    keyframe (output second)
cutline-cli layer-key <project> <no> --clear
cutline-cli layer-split <project> <no> <sec>...                split a layer (S in Cutline with the layer selected)
cutline-cli layer-freeze <project> <no> <sec> [--dur 2]        freeze a frame in a video layer
cutline-cli remove-layer <project> <no...|all>
cutline-cli track <project> [track] [--hide|--show] [--mute|--unmute] [--lock|--unlock]   track state (lists tracks if none given)

SUBTITLES (times are output seconds)
cutline-cli add-sub <project> <start> <end> "<text>"           (\n = new line)
cutline-cli sub-set <project> <no> [--text "…"] [--start sec] [--end sec]
cutline-cli remove-sub <project> <no...|all>                   (old name: clear-subs <project> = all)
cutline-cli import-subs <project> <file.srt|vtt|ass> [--output-time] [--append]
cutline-cli export-srt <project> <output.srt>                  SRT in the finished video's timing
cutline-cli sub-style <project> [Classic|Netflix|Boxed|Yellow|Social|Cinema|Neon|Minimal] [--pos top|middle|bottom]
                [--size N] [--font F] [--color #] [--upper|--no-upper] [--burn|--no-burn]
cutline-cli auto-subs <project> [--short] [--lang tr]          subtitles from speech (Whisper). --short = TikTok style 1-3 words

OUTPUT
cutline-cli export <project> <output.mp4|mkv|mov|mp3> [--height N] [--fps N] [--cq N] [--codec h264|hevc|av1] [--cpu]
cutline-cli preview <project> <output.mp4> [--from sec] [--to sec] [--height 480]   fast low-resolution preview
cutline-cli frames <project> <folder> [sec...] [--every N] [--height 640] [--sheet file.png]   check frames
cutline-cli fx-sheet <video> <sec> <output.png>      shows every look effect side by side on one frame
```

- Subtitle style ids (`Classic`, `Netflix`, `Boxed`, `Yellow`, `Social`, `Cinema`, `Neon`, `Minimal`) are stored in the project
  as they are; use them exactly. Title template ids: `cutline-cli keys`.
- **Tracks** (same rules as Cutline, `EditTools.cs` `Tracks`): V1 is the main video, V2…V21 are layer tracks; higher numbers draw on top.
  Two layers on the same track cannot overlap in time. `--track N` (`2` = V2): if that track is occupied at that time, the layer goes
  to the first free track above it (`WARNING`). Without `--track`, the first track free at that time (from V2 up), so not every layer
  goes to a new track any more. Empty tracks are compacted (V2, V3… no gaps) and the layer list is sorted by track, then by start
  within a track: the same on every write, every read and in Cutline. So after `--track`, `layer-set --track`, `remove-layer`,
  `set Layers…` **layer numbers can change** → `cutline-cli layers`.
- `cutline-cli track`: the track header buttons in Cutline. `--hide` hides the track in preview and export, `--mute` mutes the video
  layers on the track, `--lock` disables moving/trimming/splitting/deleting in Cutline (the CLI still changes it, with a `WARNING`).
  `V1 --mute` = the videos' audio (`Mute`), `music --mute` = music is not heard.
  Example: `cutline-cli track "$P" V3 --hide`.
- `add-video` places the video **full screen** by default. For a small window in a corner use `--layout pip`.
  `--cut` separates the person from the background (AI). The lower track shows behind.
- **Video layer** (as in Cutline): `--in` is the second of the video to start from (the layer stays in place; Alt+drag in Cutline).
  `--speed` is the layer's speed: in `add-video` duration = remaining video / speed; in `layer-set` the start stays fixed and the
  duration changes in proportion to speed (limited by the next layer on the same track, the end of the source and the end of the video),
  keyframes shift proportionally. A layer does not extend past the end of its source (shortened with a `WARNING`). `--mute` turns the
  audio off, the volume level is kept (`--unmute` returns to the previous level); a volume setting on a file without audio gives a
  `WARNING` but is harmless. `--reverse` and color settings only show in export (Cutline's preview does not play reversed).
  A video layer's audio is also heard in MP3 export. Keyframes (`layer-key`) work on video layers too.
- **Part** (`part-set`): `--mute` turns the audio off, the level is kept. `--fade-in/--fade-out` fade the part's audio in / out
  (at most half the part's duration). When speed changes, pitch is preserved; with `--pitch` the pitch changes too. View: `--fill`
  edge mode (`crop` fill, `black` black bars, `blur` blurred bars, `auto` the project's setting), `--zoom` scale (1 = fitted),
  `--x/--y` offset (fraction of frame width / height), `--rot` multiple of 90, `--angle` free angle (clockwise; the frame's rotate
  handle in Cutline), `--crop left,top,right,bottom` crop from the edges (fraction of image width / height: `0.1,0,0.1,0` = 10% from the
  left and right; at least 5% remains on each axis; with a decimal comma the separator is `;`), the remaining area stays in place;
  `--no-crop` removes it. `--flip-h/--flip-v` mirror. `--reset-view` resets the view,
  `--clear` removes everything specific to the part. At discontinuous cuts (removed part, clip boundary, reverse) the audio edges are
  briefly (12 ms) smoothed.
- **Aspect** (`aspect`): the aspect menu in Cutline. `--fill crop` crops from the center (framing), `black` / `blur` fit the whole image
  into a canvas of that aspect, the empty edges black or a blurred copy of the video (`CanvasA`, `CanvasBg`). Without `--fill` the
  project's edge setting is used (`Fill`, default blurred). If only `--fill` is given, the edges of clips with a different aspect change
  (and of the selected aspect too, if one is set). Layers and subtitle size stay in place within the video content. While smart 9:16
  (`Ai.Reframe`) is on, the aspect cannot be changed.
  **Clips with a different aspect** (e.g. a vertical video in a landscape project) now fit with **blurred edges** by default (previously
  black bars); to change this use `cutline-cli aspect "$P" --fill black` or per part `part-set --fill`.
- **Layer on an upper track** (the tools Cutline has for clips on the main track): `layer-split` splits (in a video layer the right piece
  continues from the same point, in a reversed layer the left piece shows the end of the source; keyframes are split), `layer-freeze`
  turns the frame at that moment into an image layer of `--dur` seconds at the same position and size (in the `Frozen frames\` folder,
  whose name follows the app language, PNG; the layer is split, what follows shifts), `layer-set --reverse` plays it reversed,
  `layer-set --crop` crops an image / video layer (the remaining area stays in place on screen).
  The rules come from the same shared code as Cutline (`LayerLink.Split/Freeze`, `LayerCrop`). After splitting and freezing
  **numbers change** → `cutline-cli layers`.
- **Freeze** (`freeze`): the frame at that moment becomes a silent clip of `--dur` seconds (default 2), written to the `Frozen frames\`
  folder next to the project (the folder name follows the app language) and inserted there (a clip
  is split if the moment is in its middle). Later layers shift, a layer covering that moment is extended.
- **Music trimming**: `--in` extra seconds skipped from the start of the song (on top of `--start`), `--len` the music's duration in the
  video (0 = to the end), `--fade-in/--fade-out` fade in / out (seconds). Without a file the existing music is adjusted:
  `cutline-cli music "$P" --len 12 --fade-out 2`.
- `add-text` writes text in a black box by default. With `--nobg` it becomes outlined text. `--bg-color #80000000` is a semi-transparent box.
- `layer-key`: if you put the first keyframe later than the layer's start, a keyframe with the layer's own values is also added at the start;
  so the layer moves from there. On a layer with keyframes, position/size come from the keyframes.
- The default export folder is `Exports` (its name follows the app language like `Frozen frames`).

## `.cutline` fields (with `set`/`get`)

| Field | Meaning |
|---|---|
| `Clips`, `ClipDurs` | video paths and durations (order = edit order). To change, use `add-clip`/`remove-clip`/`move-clip` |
| `Segs` | kept parts (source time): `{Start, End, Speed?, Bright?, Contrast?, Sat?, Gamma?, Volume?, Mute, Reverse, View?, AFadeIn, AFadeOut, PitchShift}`. Empty = everything is kept. `Mute`: the part's audio is off (`Volume` kept). `View`: appearance on the canvas `{Fill: crop/black/blur/null, Zoom 0.1–5, X, Y (−1…1), Rot (0/90/180/270), FlipH, FlipV, Angle (−180…180, free angle), CropL/CropT/CropR/CropB (0–0.95, crop)}`. `AFadeIn/AFadeOut`: audio fade in / out (seconds). `PitchShift`: pitch changes with speed. Usually use `keep-range`, `cut-range`, `split`, `part-set` |
| `Trans` | transitions: `{At: clip index, Kind, Dur}` (usually `set-trans`) |
| `Mute` | the videos' own audio is off |
| `Mp3`, `Mp3Vol`, `Mp3Offset`, `Mp3Loop` | music (usually `music`). `Mp3Vol` 0.4 = 40% (max 3). Negative `Mp3Offset` = start from that second of the song (−102 = 1:42), positive = start at that second of the video |
| `Mp3In`, `Mp3Len`, `Mp3FadeIn`, `Mp3FadeOut` | music trimming: `Mp3In` extra seconds skipped from the song; `Mp3Len` the music's duration measured from the `Mp3Offset` moment (0 = to the end; `music --len` takes the duration in the video and converts itself); fade in / out (seconds) |
| `FadeIn`, `FadeOut` | fade from / to black at the start / end (seconds; audio too) |
| `G` | whole video: `{Bright, Contrast, Sat, Gamma, Speed, Volume}` (e.g. `set p G.Sat 1.2`) |
| `Rot`, `FlipH`, `FlipV` | rotation (multiple of 90), mirroring |
| `CropX/Y/W/H` | framing crop (pixels, after rotation) |
| `CanvasA`, `CanvasBg` | canvas with edges: aspect (width/height, 0 = none; 9:16 = 0.5625) and edge (`black`/`blur`). The video fits the canvas and is not scaled down. Usually `aspect` |
| `Fill` | edges of main-track clips with a different aspect: `crop` / `black` / `blur` (null = `blur`). A part overrides it with its own `Segs[].View.Fill` |
| `FxKey`, `FxK` | look effect and its strength (0-1) |
| `Denoise`, `Normalize`, `Duck` | noise reduction, −14 LUFS normalization, lower music during speech |
| `Stabilize`, `Lut` | stabilization, `.cube` color profile path |
| `Ai` | person effects: `{Bg: none/blur/gray/dim/color/image, BgColor, BgImage, Glow, GlowColor, Orbit: [images], OrbitSpeed, Reframe}`. `Reframe` = smart 9:16 crop (framing follows the person) |
| `Layers` | layers (usually `add-*` and `layer-set`). Key fields: `Kind` (Text/Image/Template/Shape/Video), `Text`, `Font`, `TextColor`, `Bg`, `BgColor`, `BgOpacity`, `X/Y` (0-1 center), `Scale`, `Rotation`, `Opacity`, `Start/End`, `Anim`, `NoAnimIn`/`NoAnimOut` (true: in / out animation off; in Cutline the cut side of a split layer), `Track` (0 = V2), `Visible`, `Mask`, `AiCut`, `Keys` (in the file `T` is seconds from the layer start; commands work in output seconds). Video layer: `VideoPath`, `ClipDur`, `SrcIn` (from which second of the video), `Speed` (0.1–10), `Volume` (0–3), `Mute` (audio off, `Volume` kept), `HasAudio` (only whether the file has audio; not for muting, Cutline rewrites it on open), `Reverse`, `Bright/Contrast/Sat/Gamma`. Image / video layer: `CropL/CropT/CropR/CropB` (0–0.95, fraction of the source; `layer-set --crop` also corrects the position, `set` does not). `set Layers.N.Speed` does not adjust the duration: for speed use `layer-set --speed` |
| `Tracks` | track states `[{Track, Hidden, Muted, Locked}]` (Track: 0 = V2, −1 = V1, −2 = music). Empty = all visible, audible, unlocked. Usually `cutline-cli track` |
| `Subs`, `SubStyle`, `SubBurn`, `SubOffset` | subtitle lines `{Start, End, Text}` (source time), style (stored names, see `sub-style`), burn into the video |
| `Media` | files in Cutline's media panel (informational) |

Colors are `#RRGGBB` or `#AARRGGBB` (or names like `white`, `red`).

## Common requests: recipes

**Join videos one after another, mute them, add music from 1:42 at 40%:**
```
cutline-cli new "$P" v1.mp4 v2.mp4 v3.mp4 --mute
cutline-cli music "$P" song.mp3 --volume 40% --start 1:42
cutline-cli set "$P" FadeOut 1.5
```

**Transitions:** `cutline-cli set-trans "$P" all whip_left 0.6`. The good-looking ones: `burn_up` (burning away with flames),
`zoom_in`, `whip_*`, `spin`, `glitch`, `flash`, `light_leak`, `blur`, `fade`, `fadeblack`.

**Trim the start/end, cut from the middle:** `cutline-cli keep-range "$P" 1.2 0:45` (only this part remains),
`cutline-cli cut-range "$P" 12 14.5` (this part is removed). Times are seconds of the finished video; after each operation
`cutline-cli show` shows the output duration and clip ranges.

**Fix slow motion / speed up:** first `cutline-cli parts "$P"`; if needed split with `cutline-cli split "$P" 5.9 12`, then
`cutline-cli part-set "$P" 3 --speed 2`. Slow-fast effect: `cutline-cli ramp "$P" 3 hero`. Reverse: `cutline-cli part-set "$P" 3 --reverse`.

**Remove pauses in a talking video:** `cutline-cli cut-silence "$P" --dry` (lists), then `cutline-cli cut-silence "$P"`.

**Cut to the music's beat:** `cutline-cli beats "$P" --every 2` gives the beats in output seconds; with `--split` the edit
is split at the beats, then unwanted parts are removed with `part-delete`.

**Text for every scene (shown at the scene start):** `cutline-cli show "$P" --json` → `clips[].outStart/outEnd`. For each clip
`cutline-cli add-text "$P" "<text>" --at <outStart> --dur <outEnd-outStart>` (or `add-sub` if subtitles are wanted).
Speed changes are already reflected in output time.

**Fix / move text:** `cutline-cli layers "$P"` → `cutline-cli layer-set "$P" 2 --text "New" --at 4 --y 0.15`.
Moving text: `cutline-cli layer-key "$P" 2 4 --x 0.2` and `cutline-cli layer-key "$P" 2 6 --x 0.8`.

**Auto subtitles:** `cutline-cli auto-subs "$P" --short` then `cutline-cli sub-style "$P" Social --upper`.
Fix a wrong word: `cutline-cli subs "$P"` → `cutline-cli sub-set "$P" 4 --text "correct"`.

**Bring the person forward / change the background:** `cutline-cli set "$P" Ai '{"Bg":"blur","Glow":true}'`.
Images orbiting the person: `cutline-cli set "$P" Ai.Orbit '["C:\\a.png","C:\\b.png"]'`.

**Side-by-side / picture-in-picture video:** `cutline-cli add-video "$P" second.mp4 --at 3 --layout split` or
`--layout pip --mask circle`. To cut out the person and put them in another scene: `--layout full --cut`.

**Vertical (9:16) output:** `cutline-cli aspect "$P" 9:16 --fill blur` (the whole image, blurred edges; like TikTok / Reels),
`--fill crop` crops from the center. For smart cropping that follows the person in a landscape video: `cutline-cli set "$P" Ai.Reframe true`.
To go back: `cutline-cli aspect "$P" original`.

**Pause a moment (freeze frame):** `cutline-cli freeze "$P" 0:12.4 --dur 1.5`. On an upper video: `cutline-cli layer-freeze "$P" 1 0:12.4`.

**Tilt a clip / crop its edges:** `cutline-cli part-set "$P" 2 --angle 8 --zoom 115%` or `--crop 0.1,0,0.1,0`.
Crop an upper video / image: `cutline-cli layer-set "$P" 1 --crop 0.2,0,0.2,0`.

**Split an upper video and remove a piece:** `cutline-cli layer-split "$P" 1 4 7` → `cutline-cli layers "$P"` → `cutline-cli remove-layer "$P" 2`.

**Mute / soften a clip's audio:** `cutline-cli parts "$P"` → `cutline-cli part-set "$P" 3 --mute` or `--volume 40% --fade-in 0.5 --fade-out 1`.

**Slow down an upper video, lower its volume:** `cutline-cli layers "$P"` → `cutline-cli layer-set "$P" 1 --speed 0.5 --volume 30%`
(or when adding: `cutline-cli add-video "$P" b.mp4 --at 2 --in 60 --speed 0.5 --mute --layout pip`).

**Shorten the music, fade it at the end:** `cutline-cli music "$P" --len 20 --fade-out 3`.

**Choosing an effect:** look with `cutline-cli fx-sheet <video> <sec> effects.png`, then `cutline-cli set "$P" FxKey cinema`.

**Repeat the same edit with other videos:** `cutline-cli save-template "$P" vlog`, then
`cutline-cli from-template vlog "<new.cutline>" a.mp4 b.mp4`.

## If Cutline's own code needs changing

- Source: this repo (`Cutline.csproj` the app, `cli\CutlineCli.csproj` the CLI). It is a Git repo: commit before a big change.
- CLI: `cli\` (`Program.cs` command list and help, `Cli.cs` argument/output/backup/validation infrastructure,
  `InfoCommands.cs`, `EditCommands.cs`, `LayerCommands.cs`, `RenderCommands.cs`). It references the main project.
  New command: add it to the `Program.Commands` list; valid options are read from the usage line.
  The CLI runs on the WPF dispatcher (STA): do not use `.Result` / `GetAwaiter().GetResult()` in commands, it deadlocks.
- Logic shared by the app and the CLI is in `EditTools.cs`: `SmartTools` (silence, beats, speed ramp, subtitle
  grouping), `ProjectTemplate` (templates), `ProjectHistory` (backups). Headless open/export: `Headless.cs`.
- Build: `Build.cmd` (double-click). The app and the CLI land in the `App\` folder, ffmpeg and the AI tools are copied
  from `deps\`; a running exe is renamed to `.old`. Log: `build.log`. Installer: `Package.cmd` → `Dist\Cutline-0.0.1-Setup.exe`.
- **Mac version** (`Mac\`, read `Mac\README.md`): compiles the same `*.cs` files through a small WPF bridge, so every change counts for both systems.
  After changing `MainWindow.xaml` run `python Mac\tools\xaml2axaml.py`; after changing a style in `App.xaml` change `Mac\App.axaml` too. Then build both:
  `dotnet build Mac\Cutline.Mac.csproj -c Release -o <folder>` (works on Windows).
- Manually: `dotnet build Cutline.csproj -c Release -o <folder>` and `dotnet build cli\CutlineCli.csproj -c Release -o <another folder>`.
  `-p:NoTests=true` builds without test code (Setup builds this way).
- Data and language overrides: `CREAPS_DATA_DIR=<folder>` sends all settings and data to that folder (nothing is migrated),
  `CREAPS_LANG=en|tr` forces the UI language. The author's off-screen UI tests are kept locally and are not part of this repository.
- Language: UI strings are in `Localization\Strings.en.txt` / `Strings.tr.txt` (`key=value`, same keys in the same order,
  embedded resources). In code `Loc.T("key")`, `Loc.F(...)`,
  in XAML `{l:T key}`. The CLI's help and messages are in English.
- Important files: `FF.cs` (ffmpeg export graph), `Headless.cs` (headless project open/export),
  `Model.cs` (`Seg`, `SegView`, `ClipFrame` clip placement, `SegOps` speed limits, `MusicClip` music clock), `ProjectModel.cs` (`.cutline` fields),
  `AudioMix.cs` (audio gain, part edge smoothing; shared by preview and export),
  `Transitions.cs` + `TransitionFx.cs` (transitions), `Effects.cs` (look effects), `AiFx.cs` + `AiService.cs`
  (AI), `Timeline.cs` (timeline), `Keyframes.cs` (keyframes), `EditTools.cs` (shared tools: `Tracks` track rules,
  `LayerLink` layer–content link, video layer limits, layer split / freeze, `LayerCrop` layer crop, `CanvasMap` canvas with edges),
  `Undo.cs` (undo: every path that changes something first calls `PushUndo("label")`, awaited operations use `using UndoStep("label")`;
  if you add a field to the project, update `Capture` + `ApplySnap`), `SelectionUI.cs` (selection model, track headers, timeline menus, copy/paste),
  `LayerLinkUI.cs` (layers moving with content, "Link"), `InspectorUI.cs` (right panel by selection), `ClipFrameUI.cs` (clip view),
  `FrameEditUI.cs` (clip / layer frame in the preview, framing mode), `TlInlineUI.cs` (speed / volume in the toolbar),
  `LibraryUI.cs` (left library), `ShellUI.cs` (aspect menu, Speed / Reverse / Freeze), `ExportUI.cs` (export window),
  `PreviewUI.cs` (preview scene, handles, canvas), `DropUI.cs` (drag and drop), `ConsistencyUI.cs` (output preview, frame capture),
  `VideoLayers.cs` (video layer preview).
