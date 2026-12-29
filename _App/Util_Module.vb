Imports System.Security.Principal

Friend Module Util_Module

    ''' <summary>
    ''' Normalizes bare drive letters ("C", "C:") and local paths to a consistent form
    ''' while preserving root backslashes ("D:\").
    ''' </summary>
    Public Function NormalizeDriveOrPath(raw As String) As String
        Dim trimmed As String = raw.Trim()

        If trimmed.Length = 1 AndAlso Char.IsAsciiLetter(trimmed(0)) Then
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        If trimmed.Length = 2 AndAlso Char.IsAsciiLetter(trimmed(0)) AndAlso trimmed(1) = ":"c Then
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        If trimmed.StartsWith("\\", StringComparison.Ordinal) Then
            Return trimmed.TrimEnd("\"c)
        End If

        Dim full As String = IO.Path.GetFullPath(trimmed)
        Dim root As String = IO.Path.GetPathRoot(full)
        If String.Equals(full, root, StringComparison.OrdinalIgnoreCase) Then
            Return root
        End If

        Return full.TrimEnd("\"c)
    End Function

    Public Function GetSub(s As String) As String
        Dim sRoot As String = IO.Path.GetPathRoot(s)
        If String.IsNullOrEmpty(sRoot) OrElse s.Length <= sRoot.Length Then
            Return String.Empty
        End If
        Return s.Substring(sRoot.Length).Trim("\"c)
    End Function

    ''' <summary>
    ''' Returns True when the current process token belongs to the local Administrators group
    ''' (elevated under UAC or running as LocalSystem).
    ''' </summary>
    Public Function IsRunningAsAdministrator() As Boolean
        Using identity As WindowsIdentity = WindowsIdentity.GetCurrent()
            Dim principal As New WindowsPrincipal(identity)
            Return principal.IsInRole(WindowsBuiltInRole.Administrator)
        End Using
    End Function

    Public Function GetOptionI(args() As String, i As Integer) As String
        Return args(i).Trim().TrimStart("/"c, "-"c).ToUpperInvariant()
    End Function


    Public Sub ShowMftDecodeTiming(
                                   sSrc As String,
                                   dstDrive As String,
                                   srcItemsCount As Long,
                                   dstItemsCount As Long,
                                   swSrc As Stopwatch,
                                   swDst As Stopwatch,
                                   swSrcAndDst As Stopwatch
                                   )

        Dim srcRemoteID = If(PublicVars.srcEp.IsRemote, "REMOTE ", String.Empty)
        Dim dstRemoteID = If(PublicVars.dstEp.IsRemote, "REMOTE ", String.Empty)

        Const id = "ReadMft"
        Dim labelReadSrc = $"{id} Src:"
        Dim labelReadDst = $"{id} Dst:"
        Dim labelReadAll = $"{id} S+D:"

        ConsoleOutput.WriteInfo($"{labelReadSrc.PadLeft(Tab1TimingOutput)} {swSrc.Elapsed.TotalSeconds,6:F2} s ({srcItemsCount,10:N0} {srcRemoteID}entries) ""{NormalizeDriveOrPath(sSrc)}""")
        ConsoleOutput.WriteInfo($"{labelReadDst.PadLeft(Tab1TimingOutput)} {swDst.Elapsed.TotalSeconds,6:F2} s ({dstItemsCount,10:N0} {dstRemoteID}entries) ""{NormalizeDriveOrPath(dstDrive)}""")

        If Not PublicVars.UseNoParallel Then
            ConsoleOutput.WriteInfo($"{labelReadAll.PadLeft(Tab1TimingOutput)} {swSrcAndDst.Elapsed.TotalSeconds,6:F2} s (parallel tasks)")
        End If
        If PublicVars.RemoteModeAgentStatus <> "" Then
            ConsoleOutput.WriteInfo($"Remote agent status: {PublicVars.RemoteModeAgentStatus}")
        End If
    End Sub


    ''' <summary>
    ''' Extracts the positional source/destination arguments and applies optional CLI flags
    ''' (accepting both "/" and "-" prefixes, case-insensitively).
    ''' </summary>
    Public Sub DecodeOptions(
                             args() As String,
                             ByRef srcFull As String,
                             ByRef dstFull As String
                             )
        srcFull = args(0).Trim()
        dstFull = args(1).Trim()

        For i As Integer = 2 To args.Length - 1
            Dim opt = GetOptionI(args, i)

            With PublicVars
                Select Case opt
                    Case .Vss
                        .UseVSS = True
                    Case .DryRun
                        .UseDryRun = True
                    Case .Verify
                        .UseVerify = True
                    Case .Agent
                        .UseRemoteModeAgent = True
                    Case .NoParallel
                        .UseNoParallel = True
                    Case .Compare
                        .UseCompareContent = True
                    Case .NoMft
                        .UseNoMft = True
                End Select
            End With
        Next i
    End Sub

    Public Sub ShowUsage()
        With PublicVars
            Console.Error.WriteLine($"
Usage: { .App} <src> <dst> [/{ .Vss}] [/{ .DryRun}] [/{ .Verify}] [/{ .NoParallel}] [/{ .NoMft}] [/{ .Compare}]

ADMIN RIGHTS REQUIRED: {PublicVars.App} must be run as Administrator to read the source drive's MFT.

    /{ .Vss}        Use Volume Shadow Copy Service (VSS) to read the source drive.
    /{ .DryRun}     Show what would be done, but do not actually copy or delete files.
    /{ .Verify}     Verify copied files by comparing their contents (slower, but safer).
    /{ .NoParallel} Do not read source and destination MFTs in parallel (useful for debugging).
    /{ .NoMft}      Skip reading the $MFT tables and compare files by path and content only (slower, but works on non-NTFS volumes).
    /{ .Compare}    Compare source and destination files without making changes (includes content comparison).

    /{ .Agent}      INTERNAL USE ONLY: Service/agent mode for remote MFT scanning.

Example: {PublicVars.App} C:\__Daten M:\__Daten /{ .Vss} /{ .Verify}
")
        End With
    End Sub

End Module
