Friend Module Options_Module

    Public Function GetOptionI(args() As String, i As Integer) As String
        Return args(i).Trim().TrimStart("/"c, "-"c).ToUpperInvariant()
    End Function

    ''' <summary>
    ''' Extracts the positional source/destination arguments and applies optional CLI flags
    ''' (accepting both "/" and "-" prefixes, case-insensitively).
    ''' </summary>
    Public Function DecodeOptions(args() As String) As Integer
        For i As Integer = 2 To args.Length - 1
            Dim opt = GetOptionI(args, i)

            With PublicVars
                Dim ok = True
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
                    Case .CreateLinkId
                        .UseCreateLink = True
                    Case .DstId
                        .UseDst = True
                    Case Else
                        ok = False
                End Select

                If Not ok Then
                    ok = True

                    ' support /exclude *.tmp,*.bak, /exclude:*.tmp,*.bak and /exclude=*.tmp,*.bak mit , or ; as delims
                    If opt = PublicVars.IncludeId Then
                        If i + 1 < args.Length Then
                            i += 1
                            PublicVars.IncludePatterns = ParsePatternList(args(i))
                        End If
                    ElseIf OptionWithDelim(opt, checkOption:=PublicVars.IncludeId) Then
                        PublicVars.IncludePatterns = ParsePatternList(opt.Substring(PublicVars.IncludeId.Length + 1))

                    ElseIf opt = PublicVars.ExcludeId Then
                        If i + 1 < args.Length Then
                            i += 1
                            PublicVars.ExcludePatterns = ParsePatternList(args(i))
                        End If
                    ElseIf OptionWithDelim(opt, checkOption:=PublicVars.ExcludeId) Then
                        PublicVars.ExcludePatterns = ParsePatternList(opt.Substring(PublicVars.ExcludeId.Length + 1))

                    ElseIf opt = PublicVars.LookupDrivesId Then
                        If i + 1 < args.Length Then
                            i += 1
                            PublicVars.LookupDrives = ParseLookupDrives(args(i))
                        End If
                    ElseIf OptionWithDelim(opt, checkOption:=PublicVars.LookupDrivesId) Then
                        PublicVars.LookupDrives = ParseLookupDrives(opt.Substring(PublicVars.LookupDrivesId.Length + 1))

                    ElseIf opt = PublicVars.LookupSecId Then
                        If i + 1 < args.Length Then
                            i += 1
                            PublicVars.LookupSec = ParseOptValue(args(i))
                        End If
                    ElseIf OptionWithDelim(opt, checkOption:=PublicVars.LookupSecId) Then
                        PublicVars.LookupSec = ParseOptValue(opt.Substring(PublicVars.LookupSecId.Length + 1))

                    Else
                        ok = False
                    End If

                    If Not ok Then
                        ConsoleOutput.WritelnError($"unknown option {opt.Quote}")
                        ShowUsage()
                        Return 1
                    End If
                End If

            End With
        Next i

        Return 0
    End Function

    Private Function ParseOptValue(s As String) As Integer
        Dim val As Integer = 0
        If Integer.TryParse(s.Trim(), val) AndAlso val >= 0 Then
        End If
        Return val
    End Function

    Private Function OptionWithDelim(
                                     opt As String,
                                     checkOption As String
                                     ) As Boolean

        Return opt.StartsWith(checkOption & ":", StringComparison.Ordinal) OrElse
                                opt.StartsWith(checkOption & "=", StringComparison.Ordinal)
    End Function

    Private Function ParseLookupDrives(raw As String) As Char()
        If String.IsNullOrWhiteSpace(raw) Then
            Return Array.Empty(Of Char)()
        End If

        Dim result As New List(Of Char)()
        For Each ch As Char In raw.TrimQuotes
            If Char.IsAsciiLetter(ch) Then
                Dim upper As Char = Char.ToUpperInvariant(ch)
                If Not result.Contains(upper) Then
                    result.Add(upper)
                End If
            End If
        Next ch
        Return result.ToArray()
    End Function

    Private ReadOnly _patternSeparator As Char() = New Char() {","c, ";"c}

    Private Function ParsePatternList(raw As String) As String()
        If String.IsNullOrWhiteSpace(raw) Then
            Return Array.Empty(Of String)()
        End If

        Return raw.TrimQuotes.
                   Split(_patternSeparator, StringSplitOptions.RemoveEmptyEntries Or StringSplitOptions.TrimEntries)
    End Function

    Public Sub ShowUsage()
        With PublicVars
            ' Version: {Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3)}

            Console.Error.Write($"
Built: {IO.File.GetLastWriteTime(Environment.ProcessPath):yyyy-MM-dd HH:mm:ss}
Usage: { .App} <src> <dst> [options]

ADMIN RIGHTS REQUIRED: {PublicVars.App} must be run as Administrator to read the source drive's MFT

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

Example: {PublicVars.App} C:\__Daten M:\__Daten /{ .VssId} /{ .VerifyId}
")
        End With
    End Sub

End Module
