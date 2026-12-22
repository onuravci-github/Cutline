<img src="docs/icon-512.png" width="128" alt="Cutline icon">

# Cutline

[English](README.md) · **Türkçe**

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

## Mac'te Cutline

- Sürüm sayfasından `Cutline-<sürüm>-Mac-arm64.dmg` (Apple Silicon: M1 ve sonrası) ya da `Cutline-<sürüm>-Mac-x64.dmg` (Intel) dosyasını indir,
  aç ve Cutline'ı Uygulamalar'a sürükle. macOS 14 veya sonrası gerekir. ffmpeg içindedir.
- Cutline'ın henüz ücretli Apple sertifikası yok, bu yüzden macOS ilk açılışta durdurur: **Bitti**'yi seç, sonra
  **Sistem Ayarları → Gizlilik ve Güvenlik → Yine de Aç**. macOS güncellemeden sonra yeniden sorabilir.
- Düzenleyici ve `.cutline` projeleri Windows'takiyle aynıdır. Bir projeyi taşımak için klasörünü videolarla birlikte kopyala: Cutline dosyaları yeniden bulur.
- Dışa aktarma, H.264 ve HEVC için varsa Mac'in medya motorunu (VideoToolbox), yoksa işlemciyi kullanır. Yapay zekâ ile büyütme,
  ara kare üretme ve titreme giderme Mac sürümünde yok.
- Komut satırı: `/Applications/Cutline.app/Contents/Resources/cutline-cli help`.
- Ayarlar ve şablonlar: `~/Library/Application Support/Creaps/Cutline`, önbellek: `~/Library/Caches/Creaps.Cutline`, projeler: `~/Documents/Cutline Projects`.
  Mac sürümü `Mac/` klasöründe (Avalonia, .NET 10); `Mac/package.sh` onu Mac'te paketler.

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
- **Mac sürümü:** .NET çalışma ortamı, [Avalonia](https://avaloniaui.net), SkiaSharp ve HarfBuzzSharp: MIT lisansı; "Cutline Sans" yazı tipi
  ([Inter](https://rsms.me/inter/)'in değiştirilmiş hâli): SIL Open Font License 1.1; simgeler ([Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)): MIT;
  ayrı program olarak FFmpeg 9.1: **GNU GPL v3**, derleyen [Martin Riedl](https://ffmpeg.martin-riedl.de) ([derleme betiği](https://git.martin-riedl.de/ffmpeg/build-script)),
  kaynağı: <https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz>. Ayrıntı: [Mac/THIRD_PARTY_NOTICES-mac.txt](Mac/THIRD_PARTY_NOTICES-mac.txt); lisans metinleri [Mac/licenses](Mac/licenses) klasöründe ve uygulamanın içinde.
