Friend Module Options_Module

    Public Function GetOptionI(args() As String, i As Integer) As String
        Return args(i).Trim().TrimStart("/"c, "-"c).ToUpperInvariant()
    End Function

    ''' <summary>
    ''' Extracts the positional source/destination arguments and applies optional CLI flags
    ''' (accepting both "/" and "-" prefixes, case-insensitively).
    ''' </summary>
    Public Sub DecodeOptions(args() As String)
        For i As Integer = 2 To args.Length - 1
            Dim opt = GetOptionI(args, i)

            With PublicVars
                Select Case opt
                    Case .VssId
                        .UseVSS = True
                    Case .DryRunId
                        .UseDryRun = True
                    Case .VerifyId
                        .UseVerify = True
                    Case .AgentId
                        .UseRemoteModeAgent = True
                    Case .NoParallelId
                        .UseNoParallel = True
                    Case .CompareId
                        .UseCompareContent = True
                    Case .NoMftId
                        .UseNoMft = True
                End Select

                ' support /exclude *.tmp,*.bak, /exclude:*.tmp,*.bak and /exclude=*.tmp,*.bak mit , or ; as delims
                If opt = PublicVars.IncludeId Then
                    If i + 1 < args.Length Then
                        i += 1
                        PublicVars.IncludePatterns = ParsePatternList(args(i))
                    End If

                ElseIf opt.StartsWith(PublicVars.IncludeId & ":", StringComparison.Ordinal) OrElse
                        opt.StartsWith(PublicVars.IncludeId & "=", StringComparison.Ordinal) Then
                    PublicVars.IncludePatterns = ParsePatternList(opt.Substring(PublicVars.IncludeId.Length + 1))

                ElseIf opt = PublicVars.ExcludeId Then
                    If i + 1 < args.Length Then
                        i += 1
                        PublicVars.ExcludePatterns = ParsePatternList(args(i))
                    End If

                ElseIf opt.StartsWith(PublicVars.ExcludeId & ":", StringComparison.Ordinal) OrElse
                        opt.StartsWith(PublicVars.ExcludeId & "=", StringComparison.Ordinal) Then
                    PublicVars.ExcludePatterns = ParsePatternList(opt.Substring(PublicVars.ExcludeId.Length + 1))
                End If

            End With
        Next i
    End Sub

    Private ReadOnly _patternSeparator As Char() = New Char() {","c, ";"c}

    Private Function ParsePatternList(raw As String) As String()
        If String.IsNullOrWhiteSpace(raw) Then
            Return Array.Empty(Of String)()
        End If

        Return raw.Trim().Trim(""""c).
                   Split(_patternSeparator, StringSplitOptions.RemoveEmptyEntries Or StringSplitOptions.TrimEntries)
    End Function

    Public Sub ShowUsage()
        With PublicVars
            ' Version: {Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3)}

            Console.Error.WriteLine($"
Built: { .App} {IO.File.GetLastWriteTime(Environment.ProcessPath):yyyy-MM-dd HH:mm:ss}
Usage: { .App} <src> <dst> [options]

ADMIN RIGHTS REQUIRED: {PublicVars.App} must be run as Administrator to read the source drive's MFT.

options
    /{ .VssId}        Use Volume Shadow Copy Service (VSS) to read the source drive.
    /{ .DryRunId}     Show what would be done, but do not actually copy or delete files.
    /{ .VerifyId}     Verify copied files by comparing their contents (slower, but safer).
    /{ .NoParallelId} Do not read source and destination MFTs in parallel (useful for debugging).
    /{ .NoMftId}      Skip reading the $MFT tables and compare files by path and content only (slower, but works on non-NTFS volumes).
    /{ .CompareId}    Compare source and destination files without making changes (includes content comparison).

    /{ .IncludeId}    Include specified files only (useful for filtering), .e.g. /Include ""*.txt,*.jpg""
    /{ .ExcludeId}    Exclude specified files (useful for filtering), .e.g. /Exclude ""*.tmp""

    /{ .AgentId} <id>  INTERNAL USE ONLY: Service/agent mode for remote MFT scanning.

Example: {PublicVars.App} C:\__Daten M:\__Daten /{ .VssId} /{ .VerifyId}
")
        End With
    End Sub

End Module
