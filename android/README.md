# Atoll Connect for Android

Native Kotlin companion app for Atoll on Windows.

## Implemented in this branch

- QR pairing from the Windows Atoll Connect window.
- Explicit approval prompt on Windows before a device is paired.
- TLS 1.2/1.3 transport with SHA-256 certificate pinning from the pairing QR.
- File transfer in both directions over the local network.
- SHA-256 verification before a received file is committed.
- Clipboard text transfer in both directions while the companion app is connected.
- Android battery and charging status forwarding.
- Optional Android notification forwarding after the user enables Notification Access in Android Settings.
- Find-phone ring command from Windows to Android.

## Build

Open the `android` folder in Android Studio (JDK 17, Android SDK 35), sync Gradle, then build the `app` configuration.

Received files from Windows are saved in the app-specific Downloads folder. Files received by Windows are saved in `Documents/Atoll Received`.

## Remaining work

Internet relay/P2P, persistent trusted-device management and revocation, screen streaming and remote input are not yet implemented. Android screen capture and remote input must use the system's explicit MediaProjection/accessibility permissions. No silent access is attempted.
