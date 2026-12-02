# i-PRO NVR Tool - tampilan bergaya XProtect Smart Client

Aplikasi WinForms (.NET Framework 4.8) untuk NVR i-PRO lewat CGI (juga Dahua dan Hikvision). Tampilan utamanya
sedang diubah bertahap mengikuti **Milestone XProtect Smart Client**: buka aplikasi, pilih view atau kamera, gambar langsung tampil.
Tampilan lama (tab Koneksi/Live/Playback/Info/Download) tetap ada: jalankan `IproNvrTool.exe --classic`
atau menu More > "Classic tools".

## Struktur jendela
- **Baris judul**: nama aplikasi, tanggal/jam, tombol jendela.
- **Baris tab**: Live, Playback, Sequence Explorer, Map; tab tambahan Setup dan Window 1-4 (jendela live tambahan). Di kanan: Help, Log out, More. Klik kanan atau seret tab Sequence Explorer / Map / tambahan ke bawah = pisah jadi jendela.
- **Live dan Playback** (satu tampilan yang sama)
  - Toolbar workspace: tutup/buka panel kiri, Select view, muat ulang view, pola layar (1, 2A/B, 3A-C, 4, 4A-E, 5, 6, 6A, 7, 7A, 9, 10, 13, 16, 25, 36, 49, 64), snapshot, print, kosongkan, Setup, layar penuh.
  - Panel kiri: Views (klik sekali = buka) dengan kotak cari, Cameras (pohon folder/NVR, seret kamera ke area); di tab Playback juga Quick playback dan Export; Alarms, Device errors, Network errors. Beberapa bagian boleh terbuka sekaligus.
  - Tab Playback memutar kamera di view mulai 5 menit lalu. Ganti view di tab Playback tetap memutar pada waktu yang sama. View kosong menunggu kamera ditambahkan.
  - Area gambar: seret kamera dari pohon, tukar kamera antar area dengan seret, klik ganda = perbesar, klik kanan = Snapshot / Print / Quick export / Remove camera / Save view.
  - Status bar: waktu, SEQ, langkah FF/REW, LIVE/PLAY, ERR, ALM.
  - **Item kamera**: judul dengan nama kamera dan indikator (tanda rekam, PLAYBACK, zoom digital xN, PTZ). Saat mouse di atas item muncul **toolbar**: PTZ, zoom digital - / + / reset, snapshot, perbesar/pulihkan.
  - **PTZ di atas gambar** (tombol PTZ): pad arah, Wide/Tele, preset 1-256 + Go, dan menu "..." (fokus, iris, klik gambar untuk pusatkan, AUX1-8, simpan preset). Tutup dengan tombol PTZ atau X. Di item kecil toolbar disembunyikan selama PTZ terbuka dan panel diperkecil. Tombol PTZ hanya ada bila satu kamera tampil atau item diperbesar (tidak di tampilan banyak kamera).
  - Zoom digital: tombol toolbar atau roda mouse, geser dengan tarik kiri, klik tengah = 1x (kotak GPU; kamera fisheye memakai tombol yang sama untuk sudut pandang).
  - Tab Playback, garis waktu (lihat di bawah).
  - **Mode Setup** (tombol **Setup** di kanan atas, hanya tab Live; klik lagi untuk keluar): kepala panel dan bingkai item berwarna oranye. Panel Views mendapat tombol **New group / New view / Rename / Copy / Delete** (view baru memakai layout dan kamera yang sedang tampil; menghapus group menghapus seluruh isinya). Panel **Properties** menampilkan view dan area terpilih, tampilan fisheye, Remove camera, Clear all areas. Kamera diseret dari pohon Cameras ke item; ganti layout, tukar atau hapus kamera tersimpan otomatis ke view yang terbuka. Pengaturan sistem (NVR, user, dll.) ada di More > System settings.
- **Garis waktu playback**
  - Penanda biru di tengah dengan tanggal dan jam (klik = pilih tanggal/jam). Seret = geser waktu, klik ganda = loncat, roda mouse = geser, Ctrl + roda = zoom.
  - Dua jalur rekaman: kamera terpilih dan "All cameras in view" (maks. 16 kamera; hanya NVR i-PRO). Tombol **?** = arti warna.
  - Kontrol: pilih rentang, atur awal/akhir, 1x dan slider kecepatan (0.25x-16x), gambar sebelumnya/berikutnya, putar mundur/maju (klik lagi = jeda), **shuttle** (seret = 0.5x-8x lalu FF/REW NVR; lepas = jeda), skip mundur/maju (klik kanan = lama skip), urutan rekaman sebelumnya/berikutnya (i-PRO, dicari sampai 48 jam), slider rentang 1 menit-24 jam.
  - **Bookmark** (klik kanan garis waktu): Add bookmark here, Previous/Next bookmark, Bookmarks... (daftar: loncat, ganti nama, hapus). Bookmark kamera terpilih tampil sebagai garis kuning bertanda bendera di jalur atas; klik penanda = loncat. Disimpan di database lokal aplikasi (tidak ikut sinkron server).
  - **Playback independen**: tombol **IND** di toolbar item (saat Playback) membuat item itu diputar pada waktunya sendiri. Selama item tersebut terpilih, garis waktu utama mengendalikannya; pilih item lain untuk mengendalikan grup. IND lagi = kembali ikut grup. Keluar dari Playback / ganti view mereset semua.
  - **Sequence Explorer** (jendela Sequence Explorer, tab **Sequences**): pilih kamera i-PRO, "Until" dan rentang (1-24 jam), **Load** -> setiap rekaman kontinu tampil sebagai kartu bergambar dengan jam mulai-selesai dan lama. Klik ganda kartu = putar dari awal rekaman. Thumbnail otomatis untuk 48 kartu pertama (tiap thumbnail satu login NVR); kartu lain terisi saat diklik.
  - Kolom kanan: **Export** (mengisi panel Export dengan rentang terpilih) dan **Quick export** (langsung mengekspor di sekitar waktu playback). Di panel Export, kotak **All cameras in view** mengekspor semua kamera di view satu per satu dengan rentang waktu yang sama.
  - Dahua / Hikvision: kecepatan tetap 1x dan gambar per gambar = lompat 1 detik.
- **Window 1-4** (More > New live window): area gambar live + Views / Cameras.
- **Map**: daftar map, ikon kamera (warna status), ikon pindah-map, menu klik kanan (Live, Playback, AUX1-8).
- **Sequence Explorer**: Thumbnail search (gambar diam per interval, klik ganda = putar) dan Recording info (HDD).
- **Setup**: System, Device setting (daftar NVR & kamera, koneksi/ffmpeg/GPU), User mng. (user, level, hak akses), Folder, Group (view), Sequence, Default screen, Map (editor), Event, Maintenance.
- Notifikasi popup + buzzer saat alarm/error, auto logout, login opsional (aktifkan di Setup > System setelah membuat admin).

## Catatan teknis
- Satu UID NVR maksimum 16 stream; aplikasi otomatis membagi kamera ke beberapa UID (Pool). Live dan playback memakai UID terpisah.
- Multi-area memakai substream bila tersedia (urutan: substream NVR, RTSP substream kamera, stream utama); area diperbesar memakai stream utama.
- Download httpdl.cgi dipecah per 60 menit. Zona waktu STARTTIME/ENDTIME diatur di Setup > System.
- Data (folder, group, sequence, map, user) disimpan di SQLite yang sama dengan Daftar NVR.
- Perbaikan bug dari versi sebelumnya: `Db.Init()` punya variabel `c` di luar scope (error kompilasi); sudah dirapikan.

## Export / import database
Setup > Maintenance > **Export database** / **Import database** (berkas `.iprodb`). Isi: NVR, kamera, folder, group, sequence, map, user & hak akses, pengaturan fisheye.
Password NVR/kamera di database terikat user Windows (DPAPI), jadi saat export dipilih: dienkripsi dengan passphrase (AES-256) atau dikosongkan; saat import dienkripsi ulang untuk PC/user ini.
Import mengganti seluruh data; database lama dicadangkan otomatis (`nvr_backup_*.db` di folder data) dan aplikasi dimulai ulang. Pengaturan aplikasi (ukuran tampilan dll.) tidak ikut.

## Kamera fisheye
Klik kanan area gambar > **Fisheye**:
- **Cara 1 (dewarp di aplikasi, bawaan):** pilih Panorama, Quad (4 sudut), atau PTZ virtual (geser dengan mouse, roda = zoom). Berlaku untuk live dan playback. Area fisheye otomatis memakai stream utama (lebar dekode min. 1280) supaya hasil tajam.
- **Kalibrasi lensa...:** posisi pasang (langit-langit/dinding/meja), sudut lensa, pusat dan radius lingkaran (lingkaran kuning di gambar mentah harus pas dengan tepi lensa), putaran; pratinjau hasil langsung.
- **Cara 2 (dewarp di kamera):** di dialog yang sama pilih "pakai stream dewarp dari kamera (RTSP)" dan isi URL RTSP stream panorama/quad kamera (atur dulu di web kamera). Aplikasi tidak melakukan dewarp lagi; bila RTSP gagal, jatuh ke stream utama NVR.
Pengaturan tersimpan per kamera dan dipakai di semua jendela.

## Tidak tersedia (CGI NVR tidak menyediakan)
Pencarian event REC/VMD/wajah, heat map, decoder, system controller, kamera AI, registrasi lisensi, crop,
timeline, SD card, audio/mic, auto mode, preset HOME, EL-zoom x1. Varian pola layar A-E dan bentuk lain adalah perkiraan
dari manual. Playback H.264/H.265 (GOP -> ffmpeg) dan seluruh alur belum diuji pada NVR sungguhan; diperiksa lewat kompilasi
dan uji konstruksi UI saja. ffmpeg.exe diperlukan untuk live/playback H.264/H.265.

## Operasi 24x7

- **Auto-reconnect kamera**: stream live yang putus/gagal disambung ulang otomatis (jeda 4→60 dtk), login ulang bila gagal 3x berturut-turut; watchdog memutus stream yang diam >30 dtk; timeout baca 25 dtk.
- **Sesi NVR**: keep-alive gagal 3x → UID dibuang dan login ulang otomatis pada perintah berikutnya.
- **Supervisor** (Setup > System > Operasi 24x7): proses induk menjalankan aplikasi sebagai proses anak dan menghidupkannya lagi bila crash, hang UI >2 menit, melewati batas memori, atau restart harian. Keluar normal (tombol Exit) tidak di-restart.
- Satu instance saja, penangkap exception global (ditulis ke log), cegah PC tidur, auto-start saat login Windows, buzzer diam otomatis setelah 5 menit.
- Untuk PC wall: aktifkan auto-login Windows + "Jalankan otomatis saat login Windows", dan set Operation/Live start group di Setup > Default screen agar tampilan kembali sendiri setelah restart.
