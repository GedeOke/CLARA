# AutoFarmCoc

CLI automation tool berbasis `.NET 10` dan `OpenCvSharp4` untuk auto-farming resource Clash of Clans di Windows melalui **Google Play Games PC**.

Tool ini dirancang mengikuti mekanik Clash of Clans era *Clash Anytime* (tanpa waktu tunggu training troop dan pemulihan Hero). Fokus utamanya adalah menjaga efisiensi loot per jam, menyisakan satu builder khusus untuk membuang kelebihan Gold atau Elixir ke tembok (*wall dump*), menjalankan upgrade bangunan otomatis saat ada builder ekstra, serta mengatur jeda istirahat acak supaya sesi farming tidak berjalan nonstop 24 jam.

## Fitur Utama

- Capture window Google Play Games PC menggunakan Win32 `PrintWindow` (`PW_RENDERFULLCONTENT`) dengan fallback desktop `BitBlt` dan normalisasi internal ke `1280x720`.
- Global emergency kill-switch lewat tombol `F10` (maupun `Ctrl+C`) untuk menghentikan klik mouse kapan saja walaupun fokus layar sedang berada di game.
- Pembaca angka resource (`Gold`, `Elixir`, `Dark Elixir`) dan status builder (`Free/Total`) berbasis isolasi piksel HSV + *aspect-preserving binary glyph matching*.
- Aturan ekonomi `reserveBuilderForWalls`: selama opsi aktif, minimal 1 builder selalu dijaga tetap bebas untuk *wall dump*, sedangkan auto-upgrade bangunan baru dijalankan ketika jumlah builder bebas minimal 2.
- Strategi tempur `CollectorRing` (sebar melingkar di tepi luar isometrik) dengan *early surrender* otomatis begitu angka sisa loot lawan berhenti berkurang, cocok untuk pasukan farming cepat seperti Sneaky Goblin atau Baby Dragon.
- Watchdog anti-nyangkut yang menyimpan tangkapan layar diagnostik ke folder `logs/` dan mengirim `Escape` ketika layar tidak dikenali berulang kali.

## Prasyarat

- Windows 10 atau Windows 11 (x64).
- `.NET 10 SDK` (`10.0+`).
- Clash of Clans dijalankan melalui **Google Play Games PC** dalam mode *windowed* rasio `16:9` (disarankan `1280x720` atau `1600x900`).
- *Army Recipe* di dalam game sudah diset ke pasukan farming pilihan.

## Build dan Verifikasi

```powershell
dotnet build
dotnet test
```

Untuk mencoba alur state machine, aturan cadangan builder, *wall dump*, filter loot, dan *early surrender* secara offline tanpa membuka game:

```powershell
dotnet run --project src/AutoFarmCoc.Cli -- simulate --steps 11
```

## Kalibrasi Awal Template UI

Karena skala tampilan tiap monitor bisa sedikit berbeda pada antarmuka Google Play Games PC, potong template tombol satu kali dari jendela game lu sendiri sebelum menjalankan mode `run`:

1. Buka Clash of Clans di Google Play Games PC sampai berada di Home Village, lalu ambil tangkapan layar ternormalisasi `1280x720`:

   ```powershell
   dotnet run --project src/AutoFarmCoc.Cli -- capture --out logs/home.png
   ```

2. Cek daftar file template yang dibutuhkan di `assets/templates`:

   ```powershell
   dotnet run --project src/AutoFarmCoc.Cli -- calibrate check
   ```

3. Potong ikon tombol dari hasil capture `1280x720` menggunakan subcommand `calibrate crop` (atau simpan potongan PNG manual dengan nama file yang sesuai ke `assets/templates/`):

   ```powershell
   dotnet run --project src/AutoFarmCoc.Cli -- calibrate crop --image logs/home.png --name attack_btn.png --left 24 --top 592 --width 124 --height 102
   ```

4. Uji pembacaan OCR resource dan builder terhadap tangkapan layar desa maupun layar *scout* lawan:

   ```powershell
   dotnet run --project src/AutoFarmCoc.Cli -- test-ocr --image logs/home.png
   ```

   Jika font angka pada resolusi layar lu butuh override khusus, jalankan `--export-glyphs logs/glyphs` lalu salin mask angka ke `assets/digits/0.png` sampai `9.png` dan `slash.png`.

## Menjalankan Auto Farming

Setelah `calibrate check` menunjukkan seluruh template `Required` berstatus `Ready`:

```powershell
dotnet run --project src/AutoFarmCoc.Cli -- run --config config/appsettings.json
```

Tekan **`F10`** kapan saja untuk menghentikan bot seketika.

## Pengaturan Penting (`config/appsettings.json`)

- `lootFilter.mode`: `Any` menyerang jika salah satu syarat (`minCombinedGoldElixir`, pasangan `minGold` + `minElixir`, atau `minDarkElixir`) terpenuhi. `GoldAndElixir` mewajibkan Gold dan Elixir sama-sama melewati batas minimal.
- `lootFilter.maxNextCount`: batas maksimal tekan `Next` dalam satu sesi pencarian supaya Gold desa tidak terkuras habis bila OCR salah baca.
- `economy.reserveBuilderForWalls`: saat bernilai `true`, bot menjaga 1 builder tetap bebas khusus *wall dump* dan hanya mengambil upgrade bangunan jika `FreeBuilders >= 2`.
- `economy.minimumReserveGold`: batas aman Gold yang tidak boleh dipakai belanja agar biaya mencari lawan (`Next`) selalu tersedia.
- `combat.earlyEndBattleIdleSeconds`: durasi stagnasi loot lawan sebelum bot menutup serangan lebih awal demi mengejar rasio loot per jam.
- `session.minActiveMinutes` / `maxActiveMinutes` & `minBreakMinutes` / `maxBreakMinutes`: rentang waktu aktif dan istirahat acak per sesi.

## Struktur Proyek

```text
AutoFarmCoc/
├── assets/
│   ├── digits/                   # Override opsional mask angka 0-9 dan slash
│   └── templates/                # Template tombol UI 1280x720
├── config/
│   └── appsettings.json          # Konfigurasi filter loot, wall dump, builder, dan jadwal sesi
├── src/
│   ├── AutoFarmCoc.Core/         # Engine FSM, Vision/OCR, EconomyPlanner, Win32 GPG Driver
│   └── AutoFarmCoc.Cli/          # Aplikasi CLI Spectre.Console (autofarm)
└── tests/
    └── AutoFarmCoc.Tests/        # Unit & integration tests (xUnit + OpenCvSharp4)
```

## Catatan Risiko

Otomasi pihak ketiga melanggar Ketentuan Layanan Supercell. Walaupun tool ini hanya membaca piksel jendela desktop luar tanpa menyentuh memori atau paket jaringan game, risiko penangguhan akun tetap tanggung jawab pengguna sepenuhnya. Gunakan jeda sesi (`session`) yang wajar.
