# Atoll Connect for Android

Native Kotlin companion app for Atoll on Windows.

## Current implementation

- QR pairing from the Windows Atoll Connect window.
- Explicit approval prompt on Windows before a device is paired.
- TLS 1.2/1.3 transport with SHA-256 certificate pinning from the pairing QR.
- Android-to-Windows file transfer over the local network.
- SHA-256 verification before the received file is committed to the Windows receive folder.

## Build

Open the `android` folder in Android Studio (JDK 17, Android SDK 35), sync Gradle, then build the `app` configuration.

## Not yet implemented

Internet relay/P2P, persistent trusted-device management and revocation, reverse file transfer, clipboard, notification forwarding, battery/ring commands, screen streaming and remote input. Screen capture/control must use Android's explicit MediaProjection/accessibility permissions. These features are intentionally not represented as working controls until their transport and permission flows are implemented.
