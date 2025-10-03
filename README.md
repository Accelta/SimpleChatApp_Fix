# SimpleChatApp (WPF, TCP, JSON Lines)

> **Chat Server & Client sederhana berbasis WPF** dengan protokol *JSON Lines* di atas TCP. Mendukung **username unik**, **daftar user online (username + IP/endpoint)**, **broadcast**, **private message**, **notifikasi join/leave**, **indikator “typing…”**, **logging**, **persistensi riwayat chat lokal**, **graceful shutdown**, dan **error handling** yang ramah.

> **Platform:** Windows (WPF) · **.NET:** 6.0+ · **Arsitektur:** TCP sockets + JSON per-baris

---

## ✨ Fitur

- **Username unik** — server menolak username duplikat.
- **User list (GUI)** — tampilkan **username** + **IP/endpoint** di Server & Client.
- **Broadcast** — pesan publik ke semua pengguna.
- **Private Message (PM)** — via perintah `/w <username> <pesan>` **atau** klik user → *Private Chat* → **Back to Public** untuk kembali.
- **Notifikasi sistem** — *join/leave* & *server shutdown* tampil di chat.
- **Indikator “typing…”** — tampil saat pengguna sedang mengetik (throttled).
- **Graceful shutdown** — server mengirim frame `shutdown`, semua stream/socket didispose rapi.
- **Error handling** — server down, drop mendadak, *username taken*, dsb.
- **Logging server** — file `server.log` (koneksi, join/leave, error).
- **Persistensi chat (client)** — file `chat-YYYYMMDD.log` per hari.

---

## 🧱 Struktur Proyek

```
/ChatServer
  ├─ MainWindow.xaml
  └─ MainWindow.xaml.cs
/ChatClient
  ├─ MainWindow.xaml
  └─ MainWindow.xaml.cs
SimpleChatApp.sln
README.md
```

> **Catatan:** Proyek menggunakan *code-behind WPF* untuk kesederhanaan. Produksi bisa di-MVVM-kan kemudian.

---

## 🔌 Protokol (JSON Lines)

Setiap baris di jaringan adalah satu objek JSON (UTF-8). Tipe frame yang dipakai:

```json
{
  "type": "hello|userlist|system|message|private|typing|error|shutdown",
  "from": "alice",
  "to": "bob",
  "text": "isi pesan",
  "isTyping": true,
  "timestamp": "2025-10-02T04:30:12Z",
  "users": [{"username":"alice","endpoint":"192.168.1.10:13000"}]
}
```

- **Handshake (client → server)**  
  `{"type":"hello","from":"<username>"}`
- **Pesan publik**  
  `{"type":"message","from":"alice","text":"halo"}`
- **Private message**  
  `{"type":"private","from":"alice","to":"bob","text":"psst"}`
- **Daftar user (server → semua)**  
  `{"type":"userlist","users":[{"username":"alice","endpoint":"..."}]}`
- **Notifikasi sistem**  
  `{"type":"system","text":"alice joined"}`
- **Indikator mengetik**  
  `{"type":"typing","from":"alice","to":null|"bob","isTyping":true}`
- **Error**  
  `{"type":"error","text":"Username already used"}`
- **Shutdown**  
  `{"type":"shutdown","text":"Server shutting down"}`

> Serialisasi/deserialisasi otomatis memakai `System.Text.Json` pada kelas DTO `ChatFrame` (tidak perlu merakit JSON manual).

---

## 🛠️ Prasyarat

- **Windows 10/11**
- **.NET SDK 6.0+** (disarankan 8.0/9.0 jika sudah tersedia)
- **Visual Studio 2022** atau **.NET CLI** (`dotnet`)
- Jaringan LAN/Wi‑Fi jika mau tes beda perangkat

---

## 🚀 Cara Menjalankan

### 1) Build
- **Visual Studio:** buka `SimpleChatApp.sln` → *Build Solution*.
- **.NET CLI:**
  ```bash
  dotnet build
  ```

### 2) Jalankan Server
1. Buka **ChatServer**.
2. Isi IP:
   - `0.0.0.0` untuk *listen* di semua interface (direkomendasikan untuk LAN).
   - Atau isi IP LAN spesifik (mis. `192.168.1.5`).
3. Port mis. `13000`.
4. Klik **Start Server**.
5. Lihat **Online Users** kosong (menunggu koneksi).

### 3) Jalankan Client
1. Buka **ChatClient**.
2. Masukkan **IP Server** (IP LAN dari mesin server, bukan `127.0.0.1` jika beda device).
3. Masukkan **Port** yang sama (mis. `13000`).
4. Pilih **Username** (unik).
5. Klik **Connect**.

> **Firewall:** Jika beda perangkat, pastikan Windows Firewall mengizinkan aplikasi/port **TCP** itu. Hindari mengekspos ke internet publik (lihat *Security*).

---

## 🧭 Penggunaan

- **Public chat:** ketik pesan lalu **Enter/Send**.
- **Private chat:**
  - Ketik: `/w <username> <pesan>`
  - **Atau** di daftar user → *double‑click* / context menu **Private Chat** → status berubah ke `Mode: Private → <user>` → **Back to Public** untuk kembali.
- **Typing indicator:** muncul saat lawan bicara mengetik.
- **Notifikasi sistem:** *joined / left / server shutting down*.
- **Log file:**
  - **Server:** `server.log` di root aplikasi server.
  - **Client:** `chat-YYYYMMDD.log` di folder aplikasi client.

---

## 🧩 Arsitektur Singkat

- **Transport:** `TcpListener` / `TcpClient` (UTF‑8).
- **Protokol:** *JSON per baris* (*JSON Lines*). DTO `ChatFrame` dipakai di kedua sisi.
- **Server concurrency:** 1 thread listener + 1 thread per client. *Broadcast* via snapshot list; *lock* untuk *clients list*.
- **Kebal drop:** jika `WriteLine` gagal → koneksi otomatis dihapus + UI/userlist diperbarui.
- **Graceful shutdown:** server kirim `shutdown`, dispose stream/socket.

---

## 🧪 Troubleshooting

- **Username already used** → pakai nama lain (unik case-insensitive).
- **Tidak bisa connect beda device** → pakai IP LAN server (bukan `127.0.0.1`), cek firewall, pastikan port benar & server `Start`.
- **Port in use** → ganti port, atau hentikan proses lain yang pakai port itu.
- **Server crash saat client keluar** → sudah ditangani; pastikan pakai kode terbaru (cleanup tidak memanggil `GetStream()` di `finally`).
- **Error `CS0123` (handler event mismatch)** → event `Click` harus ke method `RoutedEventHandler` (lihat contoh `PrivateChatMenuItem_Click`), double-click ListView ke `UserListView_MouseDoubleClick` (pakai `MouseButtonEventArgs`).

---

## 🔐 Catatan Keamanan

Aplikasi ini **tidak** memiliki:
- Enkripsi/TLS
- Otentikasi/otorisasi
- Proteksi *DoS* / *rate‑limit*

Gunakan hanya di jaringan terpercaya (dev/LAN). **Jangan** diekspos langsung ke internet publik tanpa menambah TLS + auth.

---

## 🗺️ Roadmap (Opsional)

- TLS (mis. `SslStream`) & autentikasi user
- *Rooms/Channels* & *moderation*
- Rekoneksi otomatis (client)
- Penyimpanan riwayat chat di server (database)
- MVVM & unit test
- Transfer file / gambar
- *Presence* (online/away) & *last seen*

---

## 🤝 Kontribusi

*Issue* dan *PR* dipersilakan:
1. Fork repo
2. Buat branch fitur: `git checkout -b feat/nama-fitur`
3. Commit: `git commit -m "feat: deskripsi singkat"`
4. Push: `git push origin feat/nama-fitur`
5. Buka Pull Request

Silakan sertakan langkah reproduksi bug atau screenshot jika relevan.

---

## 📜 Lisensi

[MIT](LICENSE) — bebas digunakan/diubah dengan atribusi minimal. Jika butuh lisensi lain, ubah sesuai kebutuhan.

---

## 🧾 Kredit

Dibangun untuk pembelajaran socket programming WPF/.NET dan kebutuhan proyek ringan *LAN chat*. Terima kasih untuk semua *testers* yang membantu menemukan edge‑case disconnect & event handler 😄
