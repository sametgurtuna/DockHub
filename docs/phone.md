# Phone link

DockHub 2.0 for Windows 11 can be paired with an Android phone (Android 8 or newer). It is off until you turn it on in
*Settings › Phone*.

## What it does

| From the phone | From the PC |
|---|---|
| Notifications, in the notification center and the notch | The clipboard |
| What is playing, in the notch | Play, pause, next and previous |
| Copied text, when you share it to DockHub | Ring the phone |
| Files you share to DockHub (up to 200 MB each) | |
| Battery level | |

## Pairing

1. On the PC: *Settings › Phone*, turn on the phone link, then **Pair a phone**. Windows may ask whether DockHub may
   use private networks; allow it.
2. On the phone: install `DockHub-android.apk` from the
   [releases page](https://github.com/sametgurtuna/DockHub/releases), tap **Pair** and enter the address and the code
   the PC shows. The code works once, for two minutes and three tries.
3. Android asks for notification access. Without it everything else still works.

Both devices have to be on the same network. Guest networks often keep devices apart.

## Security

- **No server.** The phone connects straight to the PC on port 47830. DockHub listens only while the phone link is on
  and closes connections from addresses outside the local network. Nothing goes through the internet.
- **Keys.** Each phone has its own random 256-bit key. The PC keeps it in Windows' Credential Manager and the phone in
  the Android Keystore; it is never in `config.json`, backups or sync. **Forget** deletes it.
- **Encryption.** Everything after the handshake is AES-256-GCM.
- **Files** are saved to the folder the settings page shows, under a cleaned name, and never opened by themselves.

## Protocol (version 1)

TCP. Every frame is a 4-byte big-endian length and that many bytes, at most 1 MiB.

**Handshake,** three plain JSON frames: the phone sends its id (`pair` while pairing) and a 16-byte nonce; the PC
answers with its own nonce and an HMAC of both under the shared key; the phone answers with its HMAC. Neither side sends
the key. While pairing, the shared key is made from the code (PBKDF2-SHA256, 100,000 rounds); the PC then gives the phone
its own key inside the encrypted link.

**After it** every frame is AES-256-GCM, with a key for each direction made from the shared key and both nonces. The
GCM nonce is a counter that is never sent, so a frame that is repeated, dropped or out of order fails and the link closes.

Messages are JSON with a type in `t`:

| `t` | Direction | Fields |
|---|---|---|
| `notif` | phone to PC | `key`, `app`, `package`, `title`, `body`, `at` |
| `media` | phone to PC | `title`, `artist`, `app`, `playing` |
| `battery` | phone to PC | `level`, `charging` |
| `notif-gone` | phone to PC | `key` |
| `clip` | both | `text` (at most 100,000 characters) |
| `file`, `chunk`, `file-end` | phone to PC | `id`, then `name` and `size`, or `data` (base64, at most 512 KB) |
| `media-cmd` | PC to phone | `cmd` |
| `ring` | PC to phone | |
| `ping`, `pong` | phone to PC, and the answer | |
| `hello` | PC to phone, first after connecting | `pc` |
| `paired` | PC to phone, once after pairing | `id`, `key`, `pc` |

The two implementations are `src/v2/Core/DockHub.Core/Phone` and `android/protocol`; both are tested against the same
vectors, so a change to one that breaks the other fails CI.
