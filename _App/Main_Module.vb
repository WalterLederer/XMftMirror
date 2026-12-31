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
        Dim exitCode As Integer = 0
        Try
            exitCode = Init(args)
            If exitCode = 0 Then
                ProcessAll()
            ElseIf exitCode < 0 Then
                Return 0                                                                           ' agent mode, return ok = 0
            Else
                PublicVars.ErrorCount += 1
            End If

        Catch ex As Exception
            Dim savedColor As ConsoleColor = Console.ForegroundColor
            Try
                Console.ForegroundColor = ConsoleColor.Red
                ConsoleOutput.WritelnError($"Fatal error: {ex.Message}")
                PublicVars.ErrorCount += 1
            Finally
                Console.ForegroundColor = savedColor
            End Try
        End Try

        If PublicVars.ErrorCount > 0 Then
            If exitCode = 0 Then
                exitCode = 1
            End If
            Return ExitWithOptionalPause(exitCode:=exitCode)
        End If

        Return exitCode
    End Function

    Private Function Init(args() As String) As Integer
        AddHandler Console.CancelKeyPress, Sub(sender, e) ConsoleOutput.RestoreCursorVisible()

        ' Handle SCM/service startup immediately before requiring <src> and <dst> arguments.
        If args IsNot Nothing AndAlso args.Length >= 1 Then
            Dim i = 0
            Dim firstFlag = GetOptionI(args, i)

            If firstFlag = PublicVars.AgentId Then
                If args.Length >= 2 AndAlso Not String.IsNullOrWhiteSpace(args(1)) Then
                    Dim id = args(1).TrimQuotes
                    PublicVars.AgentRunId = IO.Path.GetFileName(id)
                    MftRemote.RunAsOneShotService()
                    Return -1
                End If

                ShowUsage()
                Return 1
            End If
        End If

        If args Is Nothing OrElse args.Length < 2 Then
            ShowUsage()
            Return -1
        End If

        Dim srcRaw = args(0).Trim()
        Dim dstRaw = args(1).Trim()
        Dim retOpt = DecodeOptions(args)
        If retOpt <> 0 Then
            Return retOpt
        End If

        With PublicVars
            Dim parseError As String = Nothing
            If Not MftRemote.TryParseEndpoint(srcRaw, .SrcEp, parseError) OrElse
               Not MftRemote.TryParseEndpoint(dstRaw, .DstEp, parseError) Then
                Console.Error.WriteLine(parseError)
                Return 1
            End If

            Dim retAbort = CheckForAbort(srcRaw:=srcRaw, dstRaw:=dstRaw)
            If retAbort > 0 Then
                Return retAbort
            End If

            Dim optVss = $"{If(.UseVSS, $" /{ .VssId}", String.Empty)}"
            ConsoleOutput.WritelnInfo($"{ .App.PadLeft(PublicVars.Tab1TimingOutput)} { .SrcEp.CopyRoot.Quote} { .DstEp.CopyRoot.Quote} {optVss}")
        End With

        Return 0
    End Function

    ''' <summary>
    ''' Pauses until the user presses Enter when exiting with a non-zero code in an
    ''' interactive console session. Skips waiting for redirected stdin and SCM agent runs.
    ''' </summary>
    Private Function ExitWithOptionalPause(exitCode As Integer) As Integer
        If exitCode <> 0 AndAlso
                Not PublicVars.UseRemoteModeAgent AndAlso
                Not Console.IsInputRedirected Then

            ConsoleOutput.RestoreCursorVisible()
            ConsoleOutput.WritelnError($"{PublicVars.ErrorCount} error(s) occurred.")
            ConsoleOutput.WritelnError($"Press Enter to exit...")
            Try
                While Console.ReadKey(intercept:=True).Key <> ConsoleKey.Enter
                End While
                Console.Error.WriteLine()
            Catch
                ' Ignore if no interactive console handle is attached.
            End Try
        End If

        Return exitCode
    End Function

    Private Function CheckForAbort(srcRaw As String, dstRaw As String) As Integer
        With PublicVars

            ' Verify local source directories immediately; UNC and ADB sources are checked on connect.
            If Not .SrcEp.IsUncRemote AndAlso Not .SrcEp.IsAdb AndAlso Not IO.Directory.Exists(.SrcEp.CopyRoot) Then
                Console.Error.WriteLine($"Source directory { .SrcEp.CopyRoot.Quote} does not exist.")
                Return 1
            End If

            If (.SrcEp.IsUncRemote OrElse .SrcEp.IsAdb) AndAlso (.DstEp.IsUncRemote OrElse .DstEp.IsAdb) Then
                Console.Error.WriteLine("Source and Destination cannot be both remote.")
                Return 1
            End If

            If .UseVSS AndAlso (.SrcEp.IsAdb OrElse .DstEp.IsAdb) Then
                Console.Error.WriteLine($"/{ .VssId} is not supported with adb:// endpoints.")
                Return 1
            End If

            If .UseCreateLink AndAlso .DstEp.IsAdb Then
                Console.Error.WriteLine("Creating symbolic links on an adb:// destination is not supported.")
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
