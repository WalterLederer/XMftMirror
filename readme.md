# XMftMirror

**XMftMirror** is a high-speed NTFS directory and volume mirroring utility written in VB.NET for Windows (x64). Instead of walking directory trees recursively through Win32 directory queries like `robocopy`, it reads the NTFS Master File Table (`$MFT`) sequentially in large aligned chunks, compares source and target trees top-down in memory without allocating full path strings for unchanged files, and performs only the resulting delta operations.

On large rotational HDDs with millions of files, sequential `$MFT` scanning replaces tens of minutes of random seek overhead with a scan that completes in seconds.

## Key Features

* **Sequential `$MFT` parsing:** Opens local volumes (`\\.\X:`) and VSS snapshots (`\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX`) directly, queries geometry via `FSCTL_GET_NTFS_VOLUME_DATA`, follows `$MFT` data runs from record `0`, validates and applies Update Sequence Array (USA) sector fixups, and reads `$STANDARD_INFORMATION` (`0x10`), `$FILE_NAME` (`0x30`), unnamed `$DATA` (`0x80`, including extension records with `StartingVCN = 0`), and `$REPARSE_POINT` (`0xC0`).
* **Parallel volume scanning:** Reads source and destination `$MFT` tables concurrently on separate tasks and logs per-volume and combined timings.
* **Zero-path-allocation tree diffing:** Walks both directory trees top-down by `(ParentIndex, Name)` (case-insensitive) and materializes relative path strings only for changed, added, or deleted entries.
* **Hardlink preservation:** Keeps all non-DOS `$FILE_NAME` links per `$MFT` record (`NamespaceId <> 2`). When multiple paths share the same source record, XMftMirror copies the file once and recreates additional links on the NTFS target with `CreateHardLinkW` (including linking against already up-to-date target hardlinks, with automatic copy fallback if link creation fails).
* **Reparse point support:** Detects NTFS junctions (`IO_REPARSE_TAG_MOUNT_POINT`, `0xA0000003`) and file/directory symlinks (`IO_REPARSE_TAG_SYMLINK`, `0xA000000C`) via `$REPARSE_POINT` (`0xC0`) without descending into link targets, and clones raw reparse buffers with `FSCTL_GET_REPARSE_POINT` / `FSCTL_SET_REPARSE_POINT`.
* **Local and remote VSS integration:** Creates `ClientAccessible` Volume Shadow Copies via `Win32_ShadowCopy` for consistent backups of locked files and cleans them up automatically on exit.
* **Agentless remote scanning over SMB:** Supports administrative shares such as `\\server\C$\folder` by deploying a transient `SYSTEM` service (`XMftMirrorAgent`) over the remote Service Control Manager (`OpenSCManagerW` / `CreateServiceW`), streaming the GZip-compressed subtree over an admin-restricted named pipe (`\\server\pipe\XMftMirror`), optionally exposing a temporary admin-only read-only VSS share (`NetShareAdd` / `NetShareDel`), and tearing down share, snapshot, service, and binary after copying finishes.
* **Copy with SHA-256 verification and progress bar:** Copies files with `FileOptions.WriteThrough` and `Flush(flushToDisk:=True)`, hashes source bytes on the fly during the copy pass, reads the destination file back to verify SHA-256 equality, preserves `LastWriteTimeUtc` and `FileAttributes` (clearing and restoring `ReadOnly`, `Hidden`, and `System` flags as needed), and displays a single-line progress bar (`%`, `MB/s`, `ETA`) for transfers taking longer than 1 second.
* **Extended-length path support:** Automatically handles paths beyond `MAX_PATH` (260 characters) as well as `\\?\UNC\...` and `\\?\GLOBALROOT\...` device paths.

## Requirements

* **Operating system:** Windows 10 / 11 or Windows Server (x64).
* **Privileges:** Administrator rights (required for raw volume reads, `$MFT` parsing, VSS snapshot management, symlink creation, and transient remote service deployment).
* **File system:** NTFS on both source and destination volumes.
* **Runtime:** .NET 10 (`net10.0-windows`, x64) with `System.Management` (or publish as self-contained single-file x64 executable so remote hosts require no pre-installed .NET runtime).
* **Remote backups (optional):** Administrative access to `C$` / `ADMIN$`, SMB port `445`, and remote Service Control Manager access on the target machine (for non-domain workgroup hosts, `LocalAccountTokenFilterPolicy = 1` must be enabled on the remote host).

## Building

```powershell
dotnet build -c Release
```

To produce a single self-contained binary suitable for automatic deployment to remote machines:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## Usage

### Mirror

```bat
Usage: XMftMirror <src> <dst> [options]

ADMIN RIGHTS REQUIRED: must be run as Administrator to read the source drive's MFT

options
    /vss        Use Volume Shadow Copy Service (VSS) to read the source drive
    /dryRun     Show what would be done, but do not actually copy or delete files
    /verify     Verify copied files by comparing their contents (slower, but safer)
    /noParallel Do not read source and destination MFTs in parallel (useful for debugging)
    /NoMft      Skip reading the $MFT tables and compare files by path and content only (slower, but works on non-NTFS volumes)
    /Compare    Compare source and destination files without making changes (includes content comparison)

    /Include       Include specified files only (useful for filtering), e.g. /Include ""*.txt,*.jpg""
    /Exclude       Exclude specified files (useful for filtering), e.g. /Exclude ""*.tmp""
    /LookupSec    Exclude if timestamp diff in seconds of existing files in lookup drives is smaller, e.g. /LookupSec 5
    /LookupDrives  Specify drives to lookup for duplicates to skip (e.g., /LookupDrives ""cde"")
    /CreateLink    Create symlink only instead of file copy
    /Dst           Check for DST (summertime) and fix 1h diffs instead of recopying files

    /agent <id>    INTERNAL USE ONLY: Use remote agent to read the source drive, e.g. \\hase\C$\__Daten M:\__Daten 
```

Examples:

```bat
REM Mirror with VSS snapshot and live SHA-256 verification
XMftMirror.exe C:\__Daten M:\__Daten /VSS

REM Preview planned deletions, directory creations, copies, and links without modifying target
XMftMirror.exe C:\__Daten M:\__Daten /VSS /dryrun

REM Mirror without VSS
XMftMirror.exe "C:\My Folder" "M:\My Folder" /VSS
```

### Remote Administrative Shares

```bat
REM Pull backup from remote PC "hase" using a transient remote agent and VSS share
XMftMirror.exe \\hase\C$\__Daten C:\__Daten /VSS
```

### One-Shot Remote Agent Mode (Internal)

When started by the remote Service Control Manager, XMftMirror runs in agent mode, serves one named-pipe request, keeps any temporary VSS share alive until the client signals completion, and exits:

```bat
XMftMirrorAgent.exe --agent
```

## How It Works

1. **Snapshot (optional):** If VSS is enabled, creates a `ClientAccessible` snapshot for the source volume (locally or on the remote host).
2. **`$MFT` read:** Reads source and destination `$MFT` extents sequentially in 4 MB sector-aligned chunks, applies USA fixups, merges extension records, and preserves all hardlink entries per record.
3. **Top-down delta calculation:** Compares direct children of matching directories (case-insensitive) by file size and `LastWriteTimeUtc` (with a 2-second tolerance), collecting `DeleteFile`, `DeleteDir`, `CreateDir`, `CopyNew`, `CopyModified`, and `CopyReparse` items.
4. **Ordered delta execution:**
   1. Deletes obsolete files (`DeleteFile`, ordered by `DstRecordIndex`).
   2. Removes obsolete directories deepest-first (`DeleteDir`), clearing blocking `ReadOnly` / `Hidden` / `System` attributes without descending into reparse points.
   3. Creates empty new directories (`CreateDir`).
   4. Copies and SHA-256-verifies new and modified files (`CopyNew` / `CopyModified`, ordered by `SrcRecordIndex`), linking duplicate hardlink targets via `CreateHardLinkW` and restoring UTC timestamps before attributes.
   5. Recreates NTFS junctions and symbolic links (`CopyReparse`).
5. **Cleanup:** Releases any remote VSS share, deletes snapshots, and stops/removes the transient remote service and agent executable.

## Operational Notes

* **Timestamp and attribute ordering:** `LastWriteTimeUtc` is always applied before restoring `FileAttributes` so `ReadOnly` files do not block timestamp updates.
* **Verify read path:** (only with /verify option) `CopyAndVerify` writes with `FileOptions.WriteThrough` and flushes to disk before computing the destination SHA-256 hash; reading the destination back adds one sequential pass per copied file in the delta.
* **Reparse point handling:** Junctions and symlinks are copied as-is without following their targets. Junctions are created with `CreateDirectoryW` and `FSCTL_SET_REPARSE_POINT`, while file symlinks are created with `CreateSymbolicLinkW`. If the target volume does not support reparse points, the operation fails gracefully.
* **Source encoding in Git:** Keep `.vb` files encoded as UTF-8 (`utf-8-bom` via `.editorconfig` and `*.vb text diff eol=crlf` in `.gitattributes`) so Git treats them as mergeable text rather than binary files.

## Exit Codes

* `0`: Completed without fatal errors (individual per-file errors are logged in red without aborting remaining items).
* `1`: Invalid command-line arguments or path syntax.
* `2`: Fatal error (for example, missing Administrator privileges, volume open failure, or VSS error).
