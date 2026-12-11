# Atoll Connect for Android

Native Android companion for the Atoll Windows application.

## Build

Requires JDK 17, Android SDK Platform 36, and Gradle 8.13 or newer.

```bash
gradle -p android/AtollConnect assembleDebug
```

The debug APK is written to `app/build/outputs/apk/debug/app-debug.apk`.

## Pairing

1. Open Atoll on Windows and open **Atoll Connect** from the island context menu or tray menu.
2. Keep both devices on the same Wi-Fi/LAN network.
3. Open this app, scan the QR code shown by Atoll, and wait for approval on Windows.
4. Approve the phone in the Atoll Connect window.

Pairing uses a one-time code and a per-session TLS certificate whose SHA-256 fingerprint is pinned by the QR payload. The app does not request camera permission; scanning is delegated to Google Play services Code Scanner.

This preview establishes and maintains a protected, live device session on the local network. File transfer, screen streaming, remote input, and an internet relay are not included in this first preview.
