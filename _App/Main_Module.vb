''' <summary>
''' Application entry point and orchestration module for local and remote NTFS $MFT mirroring.
''' </summary>
Friend Module Main_Module

    ''' <summary>
    ''' Parses CLI arguments, handles one-shot remote agent startup (/agent), validates
    ''' source and destination endpoints, and runs the mirror pipeline.
    ''' Returns 0 on success, 1 on argument or per-item errors, and 2 on fatal failures.
    ''' </summary>
    Public Function Main(args As String()) As Integer

        AddHandler Console.CancelKeyPress, Sub(sender, e) ConsoleOutput.RestoreCursorVisible()

        ' Handle SCM/service startup immediately before requiring <src> and <dst> arguments.
        If args IsNot Nothing AndAlso args.Length >= 1 Then
            Dim i = 0
            Dim firstFlag = GetOptionI(args, i)

            If firstFlag = PublicVars.AgentId Then
                If args.Length >= 2 AndAlso Not String.IsNullOrWhiteSpace(args(1)) Then
                    Dim id = args(1).Trim().Trim(""""c)
                    PublicVars.AgentRunId = IO.Path.GetFileName(id)
                    MftRemote.RunAsOneShotService()
                    Return 0
                End If
                ShowUsage()
                Return 1
            End If
        End If

        If args Is Nothing OrElse args.Length < 2 Then
            ShowUsage()
            Return 1
        End If

        Dim srcRaw = args(0).Trim()
        Dim dstRaw = args(1).Trim()
        DecodeOptions(args)

        With PublicVars
            Dim parseError As String = Nothing
            If Not MftRemote.TryParseEndpoint(srcRaw, .srcEp, parseError) OrElse
               Not MftRemote.TryParseEndpoint(dstRaw, .dstEp, parseError) Then
                Console.Error.WriteLine(parseError)
                Return 1
            End If

            Dim retAbort = CheckForAbort(srcRaw:=srcRaw, dstRaw:=dstRaw)
            If retAbort > 0 Then
                Return retAbort
            End If

            Dim optVss = $"{If(.UseVSS, $" /{ .VssId}", String.Empty)}"
            ConsoleOutput.WriteLineInfo($"{ .App.PadLeft(PublicVars.Tab1TimingOutput)} ""{ .srcEp.CopyRoot}"" ""{ .dstEp.CopyRoot}"" {optVss}")
        End With

        Try
            ProcessAll()

        Catch ex As Exception
            Dim savedColor As ConsoleColor = Console.ForegroundColor
            Try
                Console.ForegroundColor = ConsoleColor.Red
                ConsoleOutput.WriteLineError($"Fatal error: {ex.Message}")
            Finally
                Console.ForegroundColor = savedColor
            End Try
            Return 2
        End Try

        If PublicVars.ErrorCount > 0 Then
            ConsoleOutput.WriteLineError($"{PublicVars.ErrorCount} error(s) occurred.")
            Return 1
        End If

        Return 0
    End Function

    Private Function CheckForAbort(srcRaw As String, dstRaw As String) As Integer
        With PublicVars

            ' Verify local source directories immediately; remote UNC shares are validated
            ' when the transient agent opens the volume or snapshot.
            If Not .srcEp.IsRemote AndAlso Not IO.Directory.Exists(.srcEp.CopyRoot) Then
                Console.Error.WriteLine($"Source directory ""{ .srcEp.CopyRoot}"" does not exist.")
                Return 1
            End If

            If .srcEp.IsRemote AndAlso .dstEp.IsRemote Then
                Console.Error.WriteLine($"Source and Destination cannot be both remote")
                Return 1
            End If

            ' Fail fast with exit code 2 when launched without Administrator elevation.
            If Not IsRunningAsAdministrator() Then
                If Not .UseNoMft OrElse .UseVSS Then
                    Dim savedColor = Console.ForegroundColor
                    Try
                        Console.ForegroundColor = ConsoleColor.Red
                        Console.Error.WriteLine($"Error: { .App} requires Administrator privileges.")
                        Console.Error.WriteLine("Hint: Open Command Prompt, PowerShell, or Windows Terminal via 'Run as administrator' and re-run the command.")
                    Finally
                        Console.ForegroundColor = savedColor
                    End Try
                    Return 2
                End If
            End If
        End With

        Return 0
    End Function

End Module
