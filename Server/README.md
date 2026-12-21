# AMAN 300 Server

Server konfigurasi terpisah dari aplikasi client (`IproNvrTool`). Menyimpan registrasi NVR, kamera, user, group, dan sequence.
Video **tidak** lewat server; client tetap tersambung langsung ke NVR.

## Client (IproNvrTool) mode server
Di aplikasi client: **Setup > System > Server konfigurasi** - centang *Pakai server*, isi alamat server (mis. `http://192.168.1.5:8470`) dan akun sinkron (cukup operator), lalu *Tes koneksi dan sinkron sekarang*.
- NVR, kamera, URL RTSP, group, sequence disalin ke database lokal (cache) saat aplikasi dibuka dan saat memilih menu **Periksa pembaruan dari server** (tidak ada pengecekan otomatis berkala). Client tetap jalan dengan data terakhir bila server mati.
- Pertama kali, database lokal dicadangkan otomatis (`nvr.db.sebelum-server-...`) lalu NVR/kamera/group lokal diganti data server.
- Tab registrasi NVR/kamera menjadi hanya-lihat (diatur lewat halaman admin server). Group, sequence, dan user yang disimpan dari aplikasi dikirim ke server (butuh akun admin server).
- Login aplikasi memakai akun server; bila server mati, boleh masuk dengan akun yang pernah login di PC itu.
- Tetap lokal per PC: fisheye, map, folder device, hak per level, tampilan terakhir.

## Build
Buka `Server/IproNvrServer/IproNvrServer.csproj` di Visual Studio (net48) lalu Build, atau `dotnet build`.

## Jalankan
- Konsol: `IproNvrServer.exe` (Ctrl+C berhenti)
- Service Windows (jalankan sebagai Administrator): `IproNvrServer.exe install` (juga membuka firewall dan urlacl), `uninstall` untuk menghapus
- Pertama kali jalan dibuat user `admin` dengan password acak (tampil di konsol/log dan `data\admin-awal.txt`). Ganti: `IproNvrServer.exe setpass admin PASSWORDBARU`
- Pengaturan: `server.json` di samping exe (`Port` 8470, `DataDir`, `TokenDays` 30)
- Pendaftaran NVR: setelah NVR baru disimpan, server otomatis tes login dan membaca kamera yang terdaftar di NVR (kanal, status normal/error, jumlah kanal). Ulangi dengan tombol "Deteksi kamera".
- Menu Sequence disembunyikan di halaman admin (data dan API tetap ada).
- Isi IP kamera dari Excel: tab Kamera, tombol "Template Excel" (berisi NVR/kanal yang ada) lalu isi kolom IP Address dan "Upload Excel (IP)". Kolom: Nama NVR, Channel, IP Address, Nama Kamera, Username Kamera, Password Kamera (.xlsx atau .csv; sel kosong = tidak diubah; password tidak ikut diekspor ke template). Ada pratinjau sebelum disimpan; kamera yang belum ada dibuat.
- Group: menu Group memakai editor visual seperti aplikasi client (pilih pola layar, klik/seret kamera ke area).
- Halaman admin web: `http://SERVER:8470/`

## Merek NVR
Kolom **Merek** pada data NVR (halaman admin): i-PRO (default), Hikvision, atau Dahua. Server memakai logika yang sama dengan aplikasi client (`BrandCgi.cs` dipakai bersama) untuk tes login dan membaca daftar kamera ("Deteksi kamera"); merek ikut disinkron ke client. Kamera memiliki URL RTSP substream dan stream utama (`rtsp_main_url`, diisi tombol Deteksi RTSP). Endpoint Hikvision/Dahua belum diuji ke perangkat nyata (lihat `Knowledge/`).

## Deteksi RTSP otomatis
Di halaman admin: tab **NVR** tombol *Deteksi RTSP* (semua kamera NVR yang punya IP) atau tab **Kamera** tombol *Deteksi* (satu kamera). Syarat:
- `ffmpeg.exe` ada di folder `IproNvrServer.exe`, di PATH, atau isi `FfmpegPath` di `server.json`
- server harus bisa menjangkau IP kamera (port RTSP 554 dan ONVIF)
- isi `cam_user`/`cam_pass` dan `rtsp_template` di data NVR, serta `ip_address` kamera
- kamera yang user/password-nya berbeda dari NVR: isi `cam_user`/`cam_pass` di data kamera itu (login khusus menggantikan login NVR)
Hasil: `rtsp_url` (templat `{user}{pass}{ip}`), `codec`, `width`, `height`, `scan_detail`. Kodenya sama dengan di aplikasi client (file dipakai bersama).

## Pratinjau live kamera
Di form **Edit/Tambah kamera** tekan **▶ Live**: server membuka RTSP kamera dengan ffmpeg dan mengirimnya ke browser sebagai MJPEG (±8 fps, lebar 640, tanpa suara). Memakai nilai yang sedang terisi di form (IP, login khusus, URL RTSP), jadi bisa dicoba sebelum disimpan. Maksimal 4 pratinjau bersamaan, otomatis berhenti setelah 10 menit atau saat ditutup. Pesan error (login salah, kamera tidak terjangkau, dst.) tampil di kotak pratinjau.

## API (JSON, `Authorization: Bearer <token>`)
| Endpoint | Fungsi |
|---|---|
| `POST /api/login` `{name,pass}` | token + data user (percobaan gagal 5x = kunci 1 menit per IP) |
| `GET /api/ping` | tanpa login, cek server hidup + nomor versi |
| `GET /api/version` | nomor versi konfigurasi (naik tiap ada perubahan), untuk polling client |
| `GET /api/config` | seluruh konfigurasi: nvrs, cameras, groups, sequences (+ users bila admin) |
| `GET/POST /api/{nvrs,cameras,groups,sequences,users}` | daftar / simpan (POST tanpa `id` mendaftar baru; NVR host+port, kamera nvr_id+channel, nama group sama otomatis di-update) |
| `DELETE /api/{tabel}/{id}` | hapus (NVR ikut menghapus kameranya) |

| `POST /api/preview` lalu `GET /api/stream?k=KEY&t=TOKEN` | pratinjau live MJPEG (admin) |
| `POST /api/discover` `{nvr_id, camera_ids?, overwrite?}` | deteksi URL RTSP otomatis di server (ONVIF, templat NVR, pola merk; tiap kandidat diuji ffmpeg), hasil disimpan ke kamera. Mengembalikan `job` |
| `GET /api/jobs/{id}` / `DELETE /api/jobs/{id}` | progres + log deteksi / batalkan |

Hanya admin yang boleh menulis. Format `slots` group: `nvr:ch,nvr:ch,,` (kosong = area kosong). `steps` sequence: `groupId:detik,...`.
Password NVR/kamera disimpan terenkripsi AES-256 (kunci `data\server.key`, **ikut di-backup**), dikirim ke client dalam bentuk asli — pakai HTTPS (reverse proxy/IIS ARR atau sertifikat `netsh http add sslcert`) bila jaringan tidak terpercaya.

## ASM300 proxy

The server can stand in front of the i-PRO / Panasonic NVRs that are already registered in it, so that ASM300
connects to the server instead of the NVR (HTTPS control channel: TLS is terminated here and re-opened to the real
NVR). No second NVR list is needed:

1. Add an **IP alias** on this server for every NVR you want to proxy (network adapter > IPv4 > Advanced), because
   ASM300 connects by IP and the NVRs would otherwise all use the same address.
2. Admin page > **NVRs** > open the NVR > field **ASM300 proxy address (IP:port)**, e.g. `192.168.8.50:443`.
   Empty = no proxy for that NVR. Only brand i-PRO is proxied. Host and HTTPS port of the real NVR come from the NVR
   record (port 443 unless the NVR is registered with HTTPS on another port).
3. In ASM300 enter that address as the NVR address. Changes on the admin page are picked up within about 15 seconds.

`server.json` options: `"AsmProxy": true` (false switches the feature off), `"AsmProxyLog": false` (true writes the
readable messages to `data\asmproxy\logs`, one file per connection, passwords masked; oldest files are deleted above
`"AsmProxyLogMaxMb": 200`). Keep logging off in normal operation; use it to study the protocol.

**Live view from the relay (E-series cameras at 1 fps in multiview).** ASM300 asks the NVR for the live picture of each
camera with `push.cgi?CAM=<n>&CMD=START&COMP=H264`; the answer is a multipart stream of RTP packets over the same
connection. The proxy does not forward that request to the NVR when the relay (MediaMTX) has the camera (CAM = channel of the NVR;
paths `n<host>-<port>-<channel>_m` for the main stream and `..._s` for the substream, the URLs of the camera in the server): it takes
the stream from the relay and sends it to ASM300 in the same format. ASM300 does not tell which layout it shows, so the proxy waits
0.7 s after a live request and counts the live streams of that ASM300 PC: two or more = multiview (substream), one = single camera
(main stream). The smaller multiview pictures are shown at full frame rate. There is nothing to configure. Everything else (login, playback, setup, H.265 requests, cameras without a relay
ASM300 can ask for live video in two ways, and the proxy handles both: over the same TCP connection (`INTERNETMODE=ON`) or as UDP datagrams to a `PORT` (usual on the same LAN). In UDP mode the NVR sends to the address that asked, i.e. the proxy, so the proxy forwards those datagrams to ASM300 (UDP port `PORT` must be free on the server and not blocked by its firewall).
substream, or the relay not running) still goes to the NVR. The server log says why a camera is still taken from the NVR and, every
10 s, the picture size, frame rate and bit rate of each swapped camera.

**Certificate.** ASM300 refuses an untrusted certificate ("The security certificate presented by this device was not issued by
a trusted certificate authority"). The server therefore creates a small local CA once in `data\\asmproxy` and signs the proxy
certificate with it; the certificate lists all IP addresses of this PC (add more names/IPs in `server.json` with
`"AsmProxyCertNames": ["nvr-proxy.local"]`). Install the CA certificate **once on every ASM300 PC**:

1. On the ASM300 PC open `http://<server>:8470/asm-ca.cer` in a browser (or copy `data\\asmproxy\\asmproxy-ca.cer`).
2. Double-click the file > **Install Certificate** > **Local Machine** > **Place all certificates in the following store**
   > **Trusted Root Certification Authorities** > Finish. Then restart ASM300.

Keep `asmproxy-ca.pfx` private (it can sign certificates for this CA). If the server gets another IP, the proxy certificate is
re-issued automatically at the next start; the CA stays the same, so nothing has to be installed again.

Video (UDP) is sent by the NVR straight to the ASM300 PC and does not
pass through the server. The same proxy is available as a console tool: `Tools/AsmProbe`.
