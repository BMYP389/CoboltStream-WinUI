# Install CoboltStream on Windows

CoboltStream for Windows comes in two forms. Pick one from the [Releases page](https://github.com/BMYP389/CoboltStream-WinUI/releases).

## Option 1: Installer

Download `CoboltStream-WinUI-<version>-win-x64-setup.exe` and run it.

- It installs for your user only. It does not need administrator rights.
- It adds a Start menu folder with **CoboltStream** and **Uninstall CoboltStream**.
- It offers an optional desktop shortcut and an optional launch after install.
- To remove the app, use **Uninstall CoboltStream** in the Start menu or **Installed apps** in Windows Settings.
- Playlists and settings stay in `%LOCALAPPDATA%\CoboltStreamWinUI`. The uninstaller does not remove them.

## Option 2: Portable zip

Download `CoboltStream-WinUI-<version>-win-x64.zip`.

1. Extract the whole zip to a folder you can write to, such as `%LOCALAPPDATA%\CoboltStream`.
2. Open the folder and run `CoboltStreamWinUI.exe`.
3. To remove the app, delete the folder. To keep playlists and settings, keep `%LOCALAPPDATA%\CoboltStreamWinUI`.

The portable zip has no installer, no Start menu shortcut, and no uninstall entry. The built-in update works in both versions.

## If you use version 1.10.0

Version 1.10.0 cannot update itself. Do not use **Update now** in that version.

1. Download version 1.10.1 or later from the [Releases page](https://github.com/BMYP389/CoboltStream-WinUI/releases/latest).
2. Installer users: run the setup file by hand once. It installs over your current copy.
3. Portable zip users: extract the new zip and use that copy.
4. Built-in updates work again from version 1.10.1.

Your playlists and settings stay in `%LOCALAPPDATA%\CoboltStreamWinUI`. The installer does not remove them.

## Checksums

Each release includes `SHA256SUMS.txt`. It holds a SHA-256 fingerprint for the installer and the portable zip. Compare it with your downloaded file to check that the file is complete and unchanged. The app also checks the update zip against this file before it installs an update.

## Windows warning

The app and installer are not code-signed yet. Windows may show **Windows protected your PC** when you run them.

- **Installer:** click **More info**, then **Run anyway**.
- **Portable zip:** before extracting, right-click the zip file, choose **Properties**, tick **Unblock** if shown, then click **OK**. You can also click **More info**, then **Run anyway** when Windows shows the warning at launch.

On Windows 11, **Smart App Control** can block unsigned apps and does not show **Run anyway**. If Smart App Control blocks the app, turn it off in **Windows Security > App & browser control > Smart App Control settings**. This reduces protection.
