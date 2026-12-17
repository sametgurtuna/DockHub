# Signing the Mac app

[← Back to Development](development.md)

*Since 1.7.* DockHub for Mac is signed with its own self-signed certificate. macOS ties the Accessibility permission (needed for window shortcuts and scenes) to the app's signature, so every release has to be signed with the same certificate. With the ad-hoc signature of 1.6 and earlier, each update looked like a new app to macOS and the permission was gone after every update.

A self-signed certificate costs nothing and keeps the permission. It does not remove Gatekeeper's warning on the first launch; only an Apple Developer ID with notarization does that (the release workflow uses one first if its secrets exist).

## Making the certificate (once)

No Mac is needed. The script runs with macOS's own LibreSSL, with the OpenSSL 3 of Git Bash on Windows, and with OpenSSL on Linux; with OpenSSL 3 it picks the older `.p12` format that macOS can import. The macOS workflow checks both paths on every build.

On a Mac or Linux, in the repository:

```bash
./macos/Scripts/make-signing-cert.sh ~/dockhub-signing
```

On Windows, open **Git Bash** (it comes with Git for Windows), go to the repository and run the same line.

The folder then holds:

| File | What to do with it |
|---|---|
| `MAC_SIGNING_CERT.txt` | Add its text as the repository secret `MAC_SIGNING_CERT` (*Settings › Secrets and variables › Actions*) |
| `MAC_SIGNING_PASSWORD.txt` | Add its text as the secret `MAC_SIGNING_PASSWORD` |
| `dockhub-signing.p12` | Keep it somewhere safe (a password manager), together with the password from `MAC_SIGNING_PASSWORD.txt`. It is the certificate with its private key, and it opens only with that password |

Then delete the two `.txt` files. The private key never needs to leave your computer and the secrets.

The certificate is valid for ten years. If it is lost or replaced, the next release is signed differently: DockHub's updater then refuses to install it by itself and points to the download page, and macOS asks for the Accessibility permission once more after the manual install.

## How the release uses it

- `.github/workflows/release.yml` loads the secrets into a temporary keychain (`macos/Scripts/signing-keychain.sh`) and `macos/Scripts/package-dmg.sh` signs `DockHub.app` with it. Without the secrets the DMG stays ad-hoc signed and the run shows a warning.
- `.github/workflows/macos.yml` runs the same scripts with a throwaway certificate on every build (made once with LibreSSL and once with OpenSSL 3) and checks that the signature names a certificate, so a broken signing path shows before a release. The DMG it makes is under the run's *Artifacts* as `mac-dmg`, for trying a build on a real Mac before a release.
- The updater (`macos/Sources/DockHubUI/Updater.swift`) installs a new version only if it satisfies the running app's designated requirement (`identifier "com.dockhub.mac" and certificate leaf = H"..."`). An ad-hoc signed DockHub (1.6 and earlier) accepts any validly signed update, which is how 1.6 moves to 1.7.
