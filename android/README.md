# DockHub for Android

The phone side of DockHub 2.0: shows the phone's notifications, battery and media in the dock, shares the clipboard and
files. It talks to the PC directly on the local network; there is no server and no account. How the connection works is
in [docs/phone.md](../docs/phone.md).

- `protocol/`: pairing, encryption and messages, plain Kotlin, tested against the same vectors as the C# side.
- `app/`: the Android app (Android 8 and newer).

```bash
./gradlew :protocol:test
```

Building `:app` needs an Android SDK (`ANDROID_HOME`). Without one Gradle leaves the module out.

## Release key

Android installs an update only when it is signed with the same key as the app that is there. The "DockHub Android"
workflow's APK is signed with a throwaway debug key, for trying a build: uninstall it before installing another one.
Releases need one key for good, made once on your own computer and kept somewhere safe:

```bash
keytool -genkeypair -keystore dockhub.keystore -storetype PKCS12 -alias dockhub -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=DockHub"
```

Then add two repository secrets:

| Secret | Value |
|---|---|
| `ANDROID_KEYSTORE` | The file in base64 (`base64 -w0 dockhub.keystore`) |
| `ANDROID_KEYSTORE_PASSWORD` | The password you gave `keytool` |

Without them the release workflow says so and publishes no Android app. If the key is lost, everyone has to uninstall
the app and pair again.
