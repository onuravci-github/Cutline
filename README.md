<img src="docs/icon-512.png" width="128" alt="Cutline icon">

# Cutline

**English** · [Türkçe](#türkçe)

Cutline is a fast, timeline-based video editor for Windows 10/11 (64-bit) by **Creaps**.
It comes with **`cutline-cli`**, a command-line tool that lets you — or an AI agent — build, edit and export
the same projects without opening the window.

![Cutline main window](docs/main-en.png)

| Title templates | Export |
|---|---|
| ![Titles](docs/titles-en.png) | ![Export](docs/export-en.png) |

## Features

- **Timeline editing:** split, trim, delete, reorder; magnetic main track; speed (0.1–10×), speed ramps, reverse, freeze frame.
- **Layers on unlimited tracks:** text, animated title templates, images, shapes and picture-in-picture video (with masks,
  crop, keyframes, speed and volume per layer).
- **Look:** color adjustments, LUTs, look effects, 9:16 / 1:1 / 4:5 canvases with blurred or black edges, rotation, flip, crop.
- **Transitions:** fades, whips, zooms, spins, glitch, light leak, burn and more.
- **Audio:** music with start offset, trim, fade, loop and ducking under speech; per-clip volume and fades; noise reduction;
  loudness normalization (−14 LUFS); silence removal; beat detection.
- **Subtitles:** import/export SRT, VTT, ASS; styles; burn into the video.
- **Export:** MP4/MKV/MOV/MP3, H.264/HEVC/AV1, NVIDIA GPU encoding when available, quick “copy without re-encoding”.
  Optional **AI upscaling** (Real-ESRGAN, fast anime-video models) and **frame interpolation** (RIFE) are included.
- **Notifications:** when a long export finishes while you are in another window, a small card with the video thumbnail,
  duration and size appears (Open / Show in folder). It never takes focus, stays quiet in fullscreen and Do Not Disturb,
  and can be turned off in Settings → General.
- **Templates:** save an edit as a template and refill it with new videos.
- **Command line:** `cutline-cli` covers the whole editor (see [For AI agents](#for-ai-agents-and-scripts)).
- English and Turkish user interface.

## System requirements

- Windows 10 or 11, 64-bit.
- .NET 10 Desktop Runtime (the installer downloads it from Microsoft if it is missing).
- Memory (measured with version 0.0.1 on Windows 10, NVIDIA GPU):
  - idle, no project: **~140 MB**
  - idle with a 3-clip 1080p project open: **~250 MB** for Cutline + **~540 MB** for the preview decoders (ffmpeg)
  - exporting a 60 s 1080p video: **~570 MB** for the export engine and ffmpeg (measured with `cutline-cli export`;
    in the app add the window's ~250 MB). 4K was not measured.
- A GPU is optional. NVIDIA GPUs speed up preview and export; AI upscaling/interpolation use Vulkan.

## Installation

1. Download `Cutline-0.0.1-Setup.exe` from the Releases page and run it. It installs for the current user only
   (no administrator rights) into `%LOCALAPPDATA%\Programs\Creaps\Cutline`, with a Start menu and (optional) desktop shortcut.
2. The executables are not code-signed, so Windows SmartScreen may show “Windows protected your PC”.
   Click **More info → Run anyway**.
3. ffmpeg is included. If it is ever missing, Cutline downloads it automatically (one time) to `%LOCALAPPDATA%\Creaps\ffmpeg`,
   which is shared with the other Creaps apps.

Updating: Cutline checks for a new version once a day (Settings → General → Updates; you can turn it off or check now).
When one is ready it shows "Cutline 0.0.x is ready" with what's new: **Update** downloads the new Setup from GitHub, checks its
SHA-256, closes Cutline, updates it and starts it again; your settings and projects are kept. Only the release information is
requested from GitHub; nothing about you is sent. Uninstalling (Settings → Apps) asks whether to delete your settings too —
your projects and videos are never deleted.

## Optional components (AI person effects, automatic subtitles)

Person cut-out / background effects, face/body tracking and automatic subtitles (Whisper) run a local Python script
(`<install folder>\ai\cutline_ai.py`). They are **not** installed by Setup. Without them those buttons are disabled and show
“Optional component required”; everything else works.

To enable them: install Python 3.10+ and run `pip install torch transformers pillow numpy` (a CUDA build of PyTorch
is strongly recommended). The models (Grounding DINO, SAM 2.1, Whisper large-v3-turbo) are downloaded by Hugging Face on first use.

## Where things are stored

| What | Where |
|---|---|
| Program | `%LOCALAPPDATA%\Programs\Creaps\Cutline\` (`Cutline.exe`, `cutline-cli.exe`, `ffmpeg\`, `ai\`) |
| Settings, templates, recent projects | `%APPDATA%\Creaps\Cutline\` (settings of the old “Kesit” are copied here on first start) |
| Cache | `%LOCALAPPDATA%\Creaps\Cutline\` |
| Projects (default) | `Documents\Cutline Projects\` (or the existing `Documents\Kesit Projeleri\`) |

Projects are saved as `.cutline`; old `.kesit` projects and `.kesit-sablon` templates still open.

## For AI agents and scripts

`cutline-cli.exe` lives next to `Cutline.exe` (it is **not** added to PATH):

```
"%LOCALAPPDATA%\Programs\Creaps\Cutline\cutline-cli.exe" help
```

Every command works on a `.cutline` project file, makes a backup before writing (`undo`/`redo`), validates the result and
supports `--json`. [`AGENTS.md`](AGENTS.md) (also installed next to the exe) is the full guide for AI agents.
The CLI's help and messages are in English.

## Building from source

Requirements: .NET 10 SDK; for the installer `creaps-pack.exe` from the Creaps Installer repo (cloned next to this one as
`..\CreapsInstaller\Dist\creaps-pack.exe`, or set `CREAPS_PACK` to its path).

1. Put the third-party tools into `deps\` (not in git): `deps\ffmpeg\` (ffmpeg.exe, ffprobe.exe, DLLs and LICENSE.txt
   from a BtbN FFmpeg-Builds “win64 gpl-shared” release, the same build the app downloads), `deps\ai\realesrgan\` (realesrgan-ncnn-vulkan.exe, vcomp140.dll, `models\realesr-animevideov3-x2/x3/x4.*`)
   and `deps\ai\rife\` (rife-ncnn-vulkan.exe, vcomp140.dll, `rife-v4.6\`). Without `deps\ffmpeg` the app downloads ffmpeg itself.
2. Double-click **`Build.cmd`** → `App\Cutline.exe` and `App\cutline-cli.exe` (log: `build.log`).
3. Double-click **`Package.cmd`** → `Dist\Cutline-0.0.1-Setup.exe` and its `.sha256` (log: `package.log`). The installer settings are in
   `Installer\manifest.json`.

UI texts are in `Localization\Strings.en.txt` / `Strings.tr.txt` (embedded; same keys in both files).

## License

Copyright © 2026 Onur AVCI. All rights reserved — see [LICENSE](LICENSE). Please ask for permission before using it.

Third-party components shipped with the installer keep their own licenses (details in
[THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)):
- **FFmpeg** n9.1 (BtbN FFmpeg-Builds, win64 gpl-shared) — GPLv3. Source: https://ffmpeg.org
- **Exact FFmpeg source of the bundled build:** `ffmpeg version n9.1-55-g7b14643730` = FFmpeg commit [7b14643730](https://github.com/FFmpeg/FFmpeg/tree/7b14643730) on the `release/9.1` branch; build scripts: [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds). The GPL v3 text ships next to it as `ffmpeg\LICENSE.txt`.
- **Real-ESRGAN ncnn Vulkan** — MIT; realesr-animevideov3 models — BSD-3-Clause (Xintao Wang)
- **RIFE ncnn Vulkan** — MIT (nihui); RIFE v4.6 model — MIT (hzwer)

---

## Türkçe

Cutline, **Creaps**'in Windows 10/11 (64 bit) için hızlı, zaman çizelgeli video düzenleyicisidir (eski adı Kesit).
Yanında **`cutline-cli`** gelir: aynı projeleri pencereyi açmadan kuran, düzenleyen ve dışa aktaran komut satırı aracı
(senin ya da bir yapay zekâ ajanının kullanması için).

![Cutline ana pencere](docs/main-tr.png)

![Dışa aktarma](docs/export-tr.png)

## Özellikler

- **Zaman çizelgesi:** böl, kırp, sil, sırala; mıknatıslı ana iz; hız (0,1–10×), hız rampası, ters oynatma, kare dondurma.
- **Sınırsız izde katman:** yazı, animasyonlu başlık şablonları, resim, şekil ve resim içinde video (maske, kırpma,
  anahtar kare, katman başına hız ve ses).
- **Görünüm:** renk ayarları, LUT, görünüm efektleri, 9:16 / 1:1 / 4:5 tuval (bulanık ya da siyah kenar), döndürme, aynalama, kadraj.
- **Geçişler:** kararma, savurma, yakınlaşma, dönme, glitch, ışık sızması, yanma ve daha fazlası.
- **Ses:** müzik (başlangıç anı, kırpma, açılış/kapanış, döngü, konuşmada kısma); klip başına ses ve açılış/kapanış; gürültü
  temizleme; ses dengeleme (−14 LUFS); sessizlikleri kesme; ritim bulma.
- **Altyazı:** SRT, VTT, ASS içe/dışa aktarma; stiller; videoya basma.
- **Dışa aktarma:** MP4/MKV/MOV/MP3, H.264/HEVC/AV1, varsa NVIDIA ekran kartıyla kodlama, yeniden kodlamadan hızlı kopya.
  İsteğe bağlı **yapay zekâ ile büyütme** (Real-ESRGAN, hızlı modeller) ve **ara kare üretme** (RIFE) kurulumla gelir.
- **Bildirim:** uzun bir dışa aktarma sen başka penceredeyken bitince videonun küçük resmi, süresi ve boyutuyla küçük bir kart
  çıkar (Aç / Klasörde göster). Odağı çalmaz, tam ekranda ve Rahatsız Etmeyin modunda sessiz kalır, Ayarlar → Genel'den kapatılabilir.
- **Şablonlar:** bir kurguyu şablon olarak kaydet, yeni videolarla doldur.
- **Komut satırı:** `cutline-cli` düzenleyicinin tamamını kapsar.
- İngilizce ve Türkçe arayüz.

## Sistem gereksinimleri

- Windows 10 ya da 11, 64 bit.
- .NET 10 Desktop Runtime (yoksa kurulum Microsoft'tan indirip kurar).
- Bellek (0.0.1 sürümüyle, Windows 10 ve NVIDIA ekran kartında ölçüldü):
  - boşta, proje açık değil: **~140 MB**
  - 3 klipli 1080p proje açıkken boşta: Cutline **~250 MB** + önizleme çözücüleri (ffmpeg) **~540 MB**
  - 60 sn'lik 1080p videoyu dışa aktarırken: dışa aktarma motoru ve ffmpeg **~570 MB** (`cutline-cli export` ile ölçüldü;
    uygulamada pencerenin ~250 MB'ı eklenir). 4K ölçülmedi.
- Ekran kartı şart değil. NVIDIA kartlar önizleme ve dışa aktarmayı hızlandırır; büyütme/ara kare Vulkan kullanır.

## Kurulum

1. Sürümler (Releases) sayfasından `Cutline-0.0.1-Setup.exe`'yi indirip çalıştır. Yalnız kendi kullanıcın için,
   yönetici izni istemeden `%LOCALAPPDATA%\Programs\Creaps\Cutline` klasörüne kurulur.
2. Exe'ler imzalı olmadığı için Windows SmartScreen “Windows bilgisayarınızı korudu” diyebilir.
   **Ek bilgi → Yine de çalıştır**'a tıkla.
3. ffmpeg kurulumla gelir. Bir gün eksik olursa Cutline onu kendisi (bir kez) `%LOCALAPPDATA%\Creaps\ffmpeg` klasörüne indirir;
   bu klasörü diğer Creaps uygulamalarıyla paylaşır.

Güncelleme: Cutline günde bir kez yeni sürüm var mı diye bakar (Ayarlar → Genel → Güncellemeler; kapatabilir ya da hemen
denetleyebilirsin). Yeni sürüm varsa "Cutline 0.0.x hazır" bildirimi yenilikleriyle çıkar: **Güncelle** yeni Setup'ı GitHub'dan indirir,
SHA-256'sını doğrular, Cutline'ı kapatıp günceller ve yeniden açar; ayarların ve projelerin korunur. GitHub'dan yalnız sürüm bilgisi
istenir, senin hakkında hiçbir şey gönderilmez. Kaldırırken (Ayarlar → Uygulamalar) ayarların da silinsin mi diye sorar; projelerin
ve videoların asla silinmez.

## İsteğe bağlı bileşenler (yapay zekâ kişi efektleri, otomatik altyazı)

Kişiyi arka plandan ayırma / arka plan efektleri, yüz/gövde takibi ve otomatik altyazı (Whisper) yerel bir Python betiğiyle
çalışır (`<kurulum klasörü>\ai\cutline_ai.py`). Setup bunları **kurmaz**. Kurulu değilse bu düğmeler kapalıdır ve
“İsteğe bağlı bileşen gerekli” der; geri kalan her şey çalışır.

Açmak için: Python 3.10+ kur ve `pip install torch transformers pillow numpy` çalıştır (CUDA'lı PyTorch önerilir).
Modeller (Grounding DINO, SAM 2.1, Whisper large-v3-turbo) ilk kullanımda Hugging Face tarafından indirilir.

## Dosyaların yeri

| Ne | Nerede |
|---|---|
| Program | `%LOCALAPPDATA%\Programs\Creaps\Cutline\` (`Cutline.exe`, `cutline-cli.exe`, `ffmpeg\`, `ai\`) |
| Ayarlar, şablonlar, son projeler | `%APPDATA%\Creaps\Cutline\` (eski “Kesit” ayarları ilk açılışta buraya kopyalanır) |
| Önbellek | `%LOCALAPPDATA%\Creaps\Cutline\` |
| Projeler (varsayılan) | `Belgeler\Kesit Projeleri\` (varsa), yoksa `Belgeler\Cutline Projects\` |

Projeler `.cutline` olarak kaydedilir; eski `.kesit` projeleri ve `.kesit-sablon` şablonları açılmaya devam eder.

## Yapay zekâ ajanları ve betikler için

`cutline-cli.exe`, `Cutline.exe`'nin yanındadır (PATH'e **eklenmez**):

```
"%LOCALAPPDATA%\Programs\Creaps\Cutline\cutline-cli.exe" help
```

Her komut bir `.cutline` proje dosyası üzerinde çalışır, yazmadan önce yedek alır (`undo`/`redo`), sonucu denetler ve
`--json` destekler. Ajanlar için tam rehber: [`AGENTS.md`](AGENTS.md) (exe'nin yanına da kurulur).

## Kaynaktan derleme

Gerekenler: .NET 10 SDK; kurulum dosyası için Creaps Installer deposundaki `creaps-pack.exe` (bu deponun yanına klonlanmışsa
`..\CreapsInstaller\Dist\creaps-pack.exe`, değilse yolunu `CREAPS_PACK` ortam değişkenine yaz).

1. Üçüncü parti araçları `deps\` klasörüne koy (git'e girmez): `deps\ffmpeg\`, `deps\ai\realesrgan\`, `deps\ai\rife\`
   (ayrıntı İngilizce bölümde). `deps\ffmpeg` yoksa uygulama ffmpeg'i kendisi indirir.
2. **`Build.cmd`**'ye çift tıkla → `App\Cutline.exe` ve `App\cutline-cli.exe` (log: `build.log`).
3. **`Package.cmd`**'ye çift tıkla → `Dist\Cutline-0.0.1-Setup.exe` ve `.sha256` dosyası (log: `package.log`). Kurulum ayarları
   `Installer\manifest.json` içinde.

## Lisans

Telif hakkı © 2026 Onur AVCI. Tüm hakları saklıdır — bkz. [LICENSE](LICENSE). Kullanmak istersen önce izin iste.

Kurulumla gelen üçüncü parti bileşenler kendi lisanslarıyla gelir ([THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)):
FFmpeg (GPLv3), Real-ESRGAN ncnn Vulkan (MIT) ve modelleri (BSD-3-Clause), RIFE ncnn Vulkan (MIT).

- **Gömülü yapının tam FFmpeg kaynağı:** `ffmpeg version n9.1-55-g7b14643730` = `release/9.1` dalındaki FFmpeg commit'i [7b14643730](https://github.com/FFmpeg/FFmpeg/tree/7b14643730); derleme betikleri: [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds). GPL v3 metni yanında `ffmpeg\LICENSE.txt` olarak gelir.