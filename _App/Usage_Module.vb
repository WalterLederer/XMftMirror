Friend Module Usage_Module

    Public Sub ShowUsage()
        With PublicVars
            ' Version: {Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3)}

            Console.Error.Write($"
Built: {IO.File.GetLastWriteTime(Environment.ProcessPath):yyyy-MM-dd HH:mm:ss}
Usage: { .App} <src> <dst> [options]

<src>, <dst>:
    C:\__Test ....... local drive
    \\hase\Test\x ... network drive
    adb:///sdcard/DCIM/Camera ... 3 slashes for serial = "" (only 1 connected device or emulator) and posixPath = ""/sdcard/DCIM/Camera""
    adb://emulator-5554/storage/emulated/0/Books ... 2 slashes for serial = ""emulator-5554"" and posixPath = ""/storage/emulated/0/Books""

Options:
    /{ .VssId}        Use Volume Shadow Copy Service (VSS) to read the source drive
    /{ .DryRunId}     Show what would be done, but do not actually copy or delete files
    /{ .VerifyId}     Verify copied files by comparing their contents (slower, but safer)
    /{ .NoParallelId} Do not read source and destination MFTs in parallel (useful for debugging)
    /{ .NoMftId}      Skip reading the $MFT tables and compare files by path and content only (slower, but works on non-NTFS volumes)
    /{ .CompareId}    Compare source and destination files without making changes (includes content comparison)

    /{ .IncludeId}       Include specified files only (useful for filtering), e.g. /Include ""*.txt,*.jpg""
    /{ .ExcludeId}       Exclude specified files (useful for filtering), e.g. /Exclude ""*.tmp""
    /{ .LookupSecId}     Exclude if timestamp diff in seconds of existing files in lookup drives is smaller, e.g. /LookupSec 5
    /{ .LookupDrivesId}  Specify drives to lookup for duplicates to skip (e.g., /LookupDrives ""cde"")
    /{ .CreateLinkId}    Create symlink only instead of file copy
    /{ .DstId}           check for DST (summertime) and fix 1h diffs instead of recopying files

    /{ .AgentId} <id>    INTERNAL USE ONLY: Service/agent mode for remote MFT scanning

Example: 
    {PublicVars.App} C:\__Daten M:\__Daten /{ .VssId} /{ .VerifyId}

ADMIN RIGHTS REQUIRED: {PublicVars.App} must be run as Administrator to read the source drive's MFT
")
        End With
    End Sub

End Module
