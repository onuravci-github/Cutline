# Cutline for macOS

Avalonia 12 on .NET 10, Apple Silicon and Intel. Same editor, same projects, same `cutline-cli`.

**How it fits together.** The editor's code (`..\*.cs`, `..\cli\*.cs`) is compiled by both projects. On Windows it runs on WPF; here `Wpf\` gives it the
WPF names it uses, as aliases (`Usings.cs`) and small classes / extension members (`Compat*.cs`) on Avalonia. So a change in the editor is a change on both
systems. If the Mac build then misses a WPF name, add it in `Wpf\` (or use the shared helpers in `..\Platform.cs`).

| File | What |
|---|---|
| `MainWindow.axaml` | made from `..\MainWindow.xaml` by `tools\xaml2axaml.py`: run it after every change there |
| `App.axaml` | the styles of `..\App.xaml`, same names: change both |
| `ColorEffect.cs`, `AudioDevice.cs`, `MacFF.cs` | live colour (Skia), sound (Audio Queue), VideoToolbox |
| `MacUpdates.cs`, `MainWindow.Mac.cs`, `MacNative.cs`, `Text.cs` | updates, window and menu bar, system calls, emojis |
| `Assets\*.ttf` | made by `tools\make-fonts.py` (Inter, Fluent icons) |
| `Strings.mac.*.txt` | texts that differ on a Mac; "Ctrl" / "Alt" become ⌘ / ⌥ by themselves |

In the shared code "Control" means ⌘. Avalonia's `Rect`, `Point` and `Matrix` can't be changed in place: write `r = Rect.Intersect(r, x)`, not `r.Intersect(x)`.

**Build:** `dotnet build Mac\Cutline.Mac.csproj -c Release -o <folder>` (also on Windows, as a preview). **Package** (on a Mac): `bash Mac/package.sh`.
`Cutline --cli …` is `cutline-cli`.

**Tests** (`-p:SelfTest=true`, never in a release): `Cutline --selftest`; `Cutline <project> --mactest=<folder> --mactest-part=input|screens` (no window appears);
`tools/test-cli.sh`. With the local `Tests\` folder also the Windows app's `--ui-shot` / `--ui-test`.
