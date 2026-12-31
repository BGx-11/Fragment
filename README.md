# Fragment

Open a split download from any part. Preview the files, check the set and extract just what you need. Fragment runs offline on 64-bit Windows.

**[Download Fragment 1.5.0 for Windows x64](https://github.com/BGx-11/Fragment/releases/download/v1.5.0/Fragment-Windows-x64.zip)** · [Release notes and SHA-256](https://github.com/BGx-11/Fragment/releases/tag/v1.5.0) · [Website](https://fragment.iambgx.in/)

Unzip the download into a writable folder and run `Fragment.exe`. You need .NET Framework 4.8. The executable is unsigned. You can compare the output of `Get-FileHash .\Fragment-Windows-x64.zip` with the checksum in the release.

![Fragment 1.5 browsing a split archive with the file type sidebar](https://raw.githubusercontent.com/BGx-11/Fragment/v1.5.0/docs/fragment.png)

## What’s new in 1.5

- Drop an archive on **Preview files**, **Test archive** or **Check space**. None of these actions starts extraction. Dropping a checkpoint always opens the resume review.
- Use the sidebar to browse by file type or folder. Folder counts include files directly inside each folder. Search narrows the view further. **Show all** clears filters without changing your selection.
- The orange strip counts selected files outside the current view. Choose **Only matches** to keep just the visible results, or **Selected** to review the full selection. Extraction is disabled when every selected file is hidden.
- **Undo** and **Redo** reverse the last selection change, including a bulk change. Use **Ctrl+Z** and **Ctrl+Y** outside the search field. Opening another archive clears this history.
- Check or uncheck a file, then **Shift-click** another to apply that choice across the range. Outside search, **Ctrl+A** selects visible files and **Ctrl+Shift+A** clears them. Both shortcuts leave hidden files alone.

## Quick actions

- **Test archive** (Ctrl+T) checks an entire set from the home screen or preview without extracting it.
- **Check space** (Ctrl+D) compares your selection with the space available at the destination. Click the free-space indicator to check a different selection.
- **Compare modes** reads the archive to estimate both methods without writing output, deleting parts or starting a recovery job. It requires a supported archive on a fixed local NTFS drive, all files selected and the default destination. The app checks again before extraction. Tiny archives can need more room for checkpoints than for ordinary extraction.
- **Resume** (Ctrl+R) lists paused jobs or opens a file picker for a `.fragment-resume` checkpoint.
- **Recent** remembers the last five archives in memory until you clear the list or quit Fragment.
- **Find files** accepts extension lists such as `*.jpg;*.png`. Choose **Only matches** to select just those files.

**Short on disk space?** [Free space while extracting](#extract-on-one-drive-with-limited-free-space) can reclaim space on the same NTFS drive. It permanently deletes parts of the original as it goes. Use it only for replaceable downloads. Normal extraction keeps your archive.

## Open a download

1. Keep all the parts together with their original names. For example, put `photos.7z.001`, `photos.7z.002` and `photos.7z.003` in the same folder.
2. Start `Fragment.exe` and drop one of those files onto the window, press **Ctrl+O**, or copy a file in Explorer and press **Ctrl+V** in Fragment. The parts button lists the files Fragment found.
3. Use **Test archive** to check the entire set. For a partial extraction, search with **Ctrl+F** and click **Only matches**, or tick individual files. **Sort** orders files by name, size or their original position. Toggle **Selected** to review your choices without losing them.
4. Choose **Extract all** or **Extract selected**. Fragment creates a new folder beside the archive. **Change folder** lets you pick another parent folder. If the name is taken, the app adds a number.

**Esc** cancels an operation, clears the search, exits the selected files view or closes the current archive. **F1** opens help. You can also drop a file onto the executable or launch `Fragment.exe "D:\Downloads\photos.7z.002"`.

## Locked ZIPs

Choose **Unlock ZIP** and enter the password. Fragment checks it against the archive. **Lock ZIP** clears the password for the current session. ZIP filenames can be visible before unlocking.

- **Remember after verification** is off by default. Turning it on saves the password only after a successful archive test.
- To open the same ZIP later, choose **Use saved password**. Fragment checks the contents of every part. A renamed copy still works. Changing any part requires entering the password again. Matching and verification can take time on large files.
- To retrieve a password without the archive, open **Passwords**, select the entry, then choose **Show for 10s**. Switching away from Fragment hides it immediately. **Forget** removes that saved entry after confirmation.
- The archive name and password are protected using Windows Data Protection for the current user. The records live in `Fragment-data\Passwords` beside the app. Anyone using this Windows account can reveal them, so avoid saving on a shared login. Keep your own copy of the password. Moving the app without its data folder or losing access to the account can make saved passwords unavailable.

Fragment can only retrieve passwords you previously saved here. For an unknown password, check your password manager or contact the sender. RAR and 7Z passwords are session-only.

## Extract on one drive with limited free space

Keep all files selected and use the default destination beside the archive. Choose **Free space while extracting → Check space**. Fragment reads the archive first and estimates how much free space this layout requires. You can cancel the check without changing the input.

Compare the estimated space needed with the free space on your drive. If you can replace the download, tick the confirmation and choose **Extract & delete**. There is no full backup. Choose **Cancel** to leave the original untouched.

- Supported inputs include ZIP and ZIP64, RAR, 7Z, plain TAR and recognized split ZIP, RAR and 7Z sets with known sizes. This mode needs ordinary local files on a fixed NTFS drive. All parts must be available.
- The working folder is on the archive drive. Fragment needs room for the net expansion, one section of output, decoder read-ahead, metadata and a safety margin. Archives with tightly coupled data can require more space. If there is too little room, Fragment stops before changing the input.
- Fragment writes the output from the end toward the beginning, so the decoder can restart at the beginning of a solid stream. Each section is flushed to disk, read back and checked against the first pass. Before releasing blocks it decodes the remaining prefix with those blocks hidden and verifies the resulting data. This extra reading can make the process considerably slower.
- Fragment uses NTFS sparse files to return disk space in batches. Explorer can show full file sizes on both sides while the actual space used is smaller. Reclaimed space depends on compression and can lag behind progress. A small archive may release no space until the end.
- After final verification Fragment renames the output folder, removes the remaining archive parts and clears the checkpoints. Avoid opening partially written files.

## Pause and resume

Use **Pause** or close the window during extraction. After a crash, open Fragment under the same Windows account and choose **Resume**. Keep the original parts, the `Fragment partial …` folder and the `.fragment-resume` file in their original locations.

If the job is missing from the list, drop its `.fragment-resume` file onto Fragment. It contains protected checkpoint information and hashes. Resume asks for the password again. If you saved it earlier, you can look it up in **Passwords** before resuming. Fragment checks the saved sections, then continues at the last verified boundary. It can repeat work on the interrupted section. It may also reread earlier compressed bytes to reconstruct decoder state.

Once blocks have been released, other apps may report the archive as damaged. The partial output and the remaining archive data are both necessary. Losing either, damaging the checkpoint files, or a storage failure can prevent recovery. Only the previous version’s unfinished jobs still use a full recovery copy.

## What it reads

- ZIP, 7z, RAR, TAR, gzip, bzip2, xz and other formats supported by the bundled reader. Compressed TAR files open directly to their contents.
- Numbered volumes such as `.zip.001` and `.7z.002`, RAR sets like `.part01.rar` and `.rar` plus `.r00`, and split ZIP sets like `.z01` plus the final `.zip`.
- Password-protected archives when you know the password and the reader supports their encryption method.

The preview accepts up to 250,000 entries in one archive. Missing data cannot be reconstructed. File types with links, alternate streams, duplicate or unsafe Windows paths, and unsupported compression methods may be refused. An archive test checks readability and available checksums. It cannot tell you whether a file is safe to run.

## Local storage

Requires 64-bit Windows with .NET Framework 4.8. Run the executable from a writable folder. No installer or internet connection is required. Fragment keeps the reader and its own temporary files in `Fragment-data` beside the executable. Run it from D: or E: to keep that storage on the same drive.

Compressed TAR previews need space for a temporary TAR beside the app. Normal extraction stages files in the chosen folder under a random `.fragment-…` name until checking finishes. Fragment attempts cleanup on error and cancellation. A power interruption or forced exit can leave temporary files. Passwords stay in memory for the current archive unless you explicitly save a ZIP password. Fragment passes them to the reader through a private input pipe.

## Build and check

Run from the project folder in PowerShell on Windows.

```powershell
.\build.ps1 -Package
.\build.ps1 -Test
.\build\Checks.exe
.\build\Checks.exe --release .\build\screenshots .\dist\Fragment-Windows-x64.zip
```

The release check runs the suite, captures the desktop UI and compares each file inside the download against the build output. Screenshots use generated samples only.

The first build downloads and checks the official reader files. Output goes to `dist`. The checks generate temporary archives, compare extracted bytes, exercise the desktop controls, and test incomplete downloads, wrong passwords, optional password saving and retrieval, cancellation and unsafe paths. The password tests use a disposable folder separate from your own saved entries. Multipart RAR generation runs when WinRAR's command-line tool is installed.

The recovery tests use disposable folders on the project drive. Run `.\build\Checks.exe --interrupt` to force an exit in a child test process and check resumption mid-file for split 7Z and, if WinRAR is available, multipart RAR. Run `.\build\Checks.exe --zip64` for an optional large-file test. It creates a disposable ZIP over 4 GB, measures the reclaimed space during extraction and compares every output byte. The large test requires 10 GB free to generate the fixture and run checks. The app estimates the actual extraction space independently.

## Reporting a problem

[Open an issue](https://github.com/BGx-11/Fragment/issues/new) with the Fragment version, Windows version, archive type, part count and the step that failed. Remove private paths and filenames. Never share a password, personal archive, recovery file or the contents of `Fragment-data`.

## 7-Zip

Fragment includes unmodified 7-Zip 26.06 executables and libraries, copyright © 1999–2026 Igor Pavlov. Most components are licensed under the GNU LGPL 2.1 or later. Parts of the DLL carry the unRAR restriction or BSD licenses. See `7zip-license.txt` in the package or **Help → 7-Zip license** inside the app.

[Archive reader interfaces](https://github.com/ip7z/7zip/blob/26.06/CPP/7zip/Archive/IArchive.h) · [Matching 7-Zip source and binaries](https://github.com/ip7z/7zip/releases/tag/26.06) · [License terms](https://www.7-zip.org/license.txt)
