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
                    Case .AdbPrefixDcimId
                        .UseAdbPrefixDcim = True
                    Case .IncludeDay1Id
                        .UseIncludeDay1 = True
                    Case .FlatId
                        .UseFlat = True
                    Case .NoDeleteId
                        .UseNoDelete = True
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

                    ElseIf opt = PublicVars.DiffSecondsId Then
                        If i + 1 < args.Length Then
                            i += 1
                            PublicVars.DiffSeconds = ParseOptValue(args(i))
                        End If
                    ElseIf OptionWithDelim(opt, checkOption:=PublicVars.DiffSecondsId) Then
                        PublicVars.DiffSeconds = ParseOptValue(opt.Substring(PublicVars.DiffSecondsId.Length + 1))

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

End Module
