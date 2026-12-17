# File Locker

Lock files and folders with a password on Windows. A locked item stays in the same folder, keeps
its name and icon, and gets a small padlock on the icon. Only its password (or a password remembered
on this PC) turns it back into the original.

| You lock | It becomes (same folder) | Explorer shows |
|---|---|---|
| `report.xlsx` | `report.xlsx-locked` | "report", Excel icon + padlock |
| folder `Mga Dokumento` | `Mga Dokumento.folder-locked` | "Mga Dokumento", folder icon + padlock |
| `README` (no extension) | `README.locked` | File Locker icon |

How: File Locker registers `.xlsx-locked` and the like for your Windows user (no admin, no shell
extension), with the original type's icon plus a padlock drawn on it. Explorer hides registered
extensions by default, so the name looks unchanged. Common types are set up at install; any other type
the first time something of that type is locked. The uninstaller removes them again.

## Install

No .NET, XAMPP or admin rights needed.

1. Run `FileLocker-Setup-<version>.exe`. It installs for your user only, into
   `%LOCALAPPDATA%\Programs\File Locker`. Windows SmartScreen may warn about an unknown publisher,
   because the installer isn't code-signed: click **More info → Run anyway**.
2. Keep **Add "Lock with File Locker" to the right-click menu** ticked to lock things straight from Explorer.

To update, run the newer installer. To remove it, use **Settings → Apps → Installed apps → File Locker → Uninstall**.
Uninstalling never touches your locked files or saved passwords.

Prefer no installer? Unzip `FileLocker-<version>-win-x64.zip` anywhere and run `FileLocker.exe`
(no right-click menu or `.locked` double-click then).

## Use

- **Lock:** right-click files or folders in Explorer → **Lock with File Locker**. Only the password dialog
  appears; choose a password (at least 6 characters). You can also drag them onto the File Locker window.
- **Unlock:** double-click the locked item in Explorer. Only the password prompt appears; with the right
  password the original comes back in the same folder and opens (Excel, Word, ... or Explorer for a folder).
  It stays unlocked: right-click → **Lock with File Locker** to lock it again.
- **Remember password on this PC:** tick it when locking to keep the item's key in
  **Windows Credential Manager** (Control Panel → Credential Manager → Windows Credentials,
  entries named `FileLocker:item:…`). Then it unlocks on this PC without asking. Anyone signed in to
  your Windows account can unlock it too, so leave it off for things that need the password every time.
  **Forget saved password** removes it again.
- A locked file can be copied to another PC with File Locker and opened there with its password.

**A forgotten password cannot be recovered.** There is no back door.

## How it works

- Key: PBKDF2-SHA256, 600,000 rounds, random salt per item.
- Cipher: AES-256-GCM in 1 MiB chunks; each chunk is authenticated with the header, its position and an
  end marker, so a wrong password, a changed byte or a cut-off file is always detected.
- Folders are zipped, then encrypted. The original is deleted only after the locked file has been
  written and read back successfully. (Deleted files are not wiped; on SSDs no app can guarantee that.)
- Windows, Program Files, your user profile, Desktop, Documents, Downloads and drive roots can't be
  locked as a whole, so Windows keeps working. Lock folders inside them instead.

## Build

Needs the .NET 10 SDK and [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or later.

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

This writes `FileLocker-Setup-<version>.exe` and `FileLocker-<version>-win-x64.zip` to `bin\installer`.
Raise `<Version>` in `FileLocker.csproj` before each release.

```
FileLocker.csproj, *.cs   the app (WinForms, .NET 10)
FileLocker.ico            app icon (installer\make-icon.ps1 draws it)
installer\                FileLocker.iss (Inno Setup) and build.ps1
web\                      the earlier PHP web version (XAMPP); not part of the app
```
