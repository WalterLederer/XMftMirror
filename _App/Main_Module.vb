''' <summary>
''' Application entry point and orchestration module for local and remote NTFS $MFT mirroring.
''' </summary>
Friend Module Main_Module

    Public ReadOnly Property Tab1TimingOutput As Integer = 20

    ''' <summary>
    ''' Parses CLI arguments, handles one-shot remote agent startup (--agent), validates
    ''' source and destination endpoints, and runs the mirror pipeline.
    ''' Returns 0 on success, 1 on argument or per-item errors, and 2 on fatal failures.
    ''' </summary>
    Public Function Main(args As String()) As Integer

        AddHandler Console.CancelKeyPress, Sub(sender, e) ConsoleOutput.RestoreCursorVisible()

        ' Handle SCM/service startup immediately before requiring <src> and <dst> arguments.
        If args IsNot Nothing AndAlso args.Length >= 1 Then
            Dim i = 0
            Dim firstFlag = GetOptionI(args, i)

            If firstFlag = PublicVars.Agent Then
                If args.Length >= 2 AndAlso Not String.IsNullOrWhiteSpace(args(1)) Then
                    PublicVars.PipeName = args(1).Trim()
                End If
                MftRemote.RunAsOneShotService()
                Return 0
            End If
        End If

        If args Is Nothing OrElse args.Length < 2 Then
            ShowUsage()
            Return 1
        End If

        Dim srcRaw As String = Nothing
        Dim dstRaw As String = Nothing
        DecodeOptions(args, srcRaw, dstRaw)

        Dim parseError As String = Nothing

        With PublicVars
            If Not MftRemote.TryParseEndpoint(srcRaw, .srcEp, parseError) OrElse
               Not MftRemote.TryParseEndpoint(dstRaw, .dstEp, parseError) Then
                Console.Error.WriteLine(parseError)
                Return 1
            End If

            ' Verify local source directories immediately; remote UNC shares are validated
            ' when the transient agent opens the volume or snapshot.
            If Not .srcEp.IsRemote AndAlso Not IO.Directory.Exists(.srcEp.CopyRoot) Then
                Console.Error.WriteLine($"Source directory ""{ .srcEp.CopyRoot}"" does not exist.")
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

            ConsoleOutput.WriteInfo($"{ .App.PadLeft(Tab1TimingOutput)} ""{ .srcEp.CopyRoot}"" ""{ .dstEp.CopyRoot}""" &
                                    $"{If(.UseVSS, $" /{ .Vss}", String.Empty)}")

            If .srcEp.IsRemote Then
                ConsoleOutput.WriteInfo($"Source is remote: \\{ .srcEp.ServerName}\{ .srcEp.DriveLetter}$")
            End If
            If .dstEp.IsRemote Then
                ConsoleOutput.WriteInfo($"Destination is remote: \\{ .dstEp.ServerName}\{ .dstEp.DriveLetter}$")
            End If
        End With

        Try
            With PublicVars
                If .srcEp.IsRemote OrElse .dstEp.IsRemote Then
                    MftRemoteProcess(.srcEp, .dstEp)

                ElseIf .UseVSS Then
                    MftMirrorVss(.srcEp.CopyRoot, .dstEp.CopyRoot)

                Else
                    MftMirror(.srcEp.CopyRoot, .dstEp.CopyRoot)
                End If
            End With

        Catch ex As Exception
            Dim savedColor As ConsoleColor = Console.ForegroundColor
            Try
                Console.ForegroundColor = ConsoleColor.Red
                ConsoleOutput.WriteError($"Fatal error: {ex.Message}")
            Finally
                Console.ForegroundColor = savedColor
            End Try
            Return 2
        End Try

        If PublicVars.ErrorCount > 0 Then
            ConsoleOutput.WriteError($"{PublicVars.ErrorCount} error(s) occurred.")
            Return 1
        End If

        Return 0
    End Function

    Private Sub MftMirror(sSrc As String, sDst As String)
        Dim srcSub As String = GetSub(sSrc)
        Dim dstSub As String = GetSub(sDst)

        MftProcess(
                   sSrc:=sSrc.Substring(0, 1),
                   sDst:=sDst,
                   srcSub:=srcSub,
                   dstSub:=dstSub,
                   snapshotSrcRoot:=sSrc)
    End Sub

    Private Sub MftMirrorVss(sSrc As String, sDst As String)
        Dim cSrcDrive As Char = Char.ToUpperInvariant(sSrc(0))
        Dim srcSub As String = GetSub(sSrc)
        Dim dstSub As String = GetSub(sDst)

        Using snap = VolumeShadowCopyService.VssSnapshotScope_.Create(cSrcDrive)
            MftProcess(
                       sSrc:=snap.DeviceObject,
                       sDst:=sDst,
                       srcSub:=srcSub,
                       dstSub:=dstSub,
                       snapshotSrcRoot:=snap.GetSnapshotPath(srcSub))
        End Using
    End Sub

    ''' <summary>
    ''' Reads source and destination $MFT tables (in parallel unless /noParallel is set),
    ''' computes the top-down subtree delta, and applies all resulting actions.
    ''' </summary>
    Private Sub MftProcess(
                           sSrc As String,
                           sDst As String,
                           srcSub As String,
                           dstSub As String,
                           snapshotSrcRoot As String
                           )
        Dim dstDrive As String = sDst.Substring(0, 1)
        Dim srcItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
        Dim dstItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
        Dim swSrc As New Stopwatch()
        Dim swDst As New Stopwatch()

        Dim swSrcAndDst As Stopwatch = Stopwatch.StartNew()
        If PublicVars.UseNoParallel Then
            GetItemsSerial(sSrc, dstDrive, snapshotSrcRoot, sDst,
                           srcSub:=srcSub, dstSub:=dstSub,
                           srcItems:=srcItems, dstItems:=dstItems,
                           swSrc:=swSrc, swDst:=swDst)
        Else
            GetItemsParallel(sSrc, dstDrive, snapshotSrcRoot, sDst,
                             srcSub:=srcSub, dstSub:=dstSub,
                             srcItems:=srcItems, dstItems:=dstItems,
                             swSrc:=swSrc, swDst:=swDst)
        End If
        swSrcAndDst.Stop()

        ShowMftDecodeTiming(sSrc, dstDrive, srcItems.Count, dstItems.Count, swSrc, swDst, swSrcAndDst)

        Dim swCompare As Stopwatch = Stopwatch.StartNew()
        Dim unchangedBySrcRecord As Dictionary(Of ULong, String) = Nothing
        Dim deltas = MftDecode.MftTreeDiff_Module.CompareSubtrees(
                                                                  srcItems,
                                                                  dstItems,
                                                                  srcSub:=srcSub,
                                                                  dstSub:=dstSub,
                                                                  copyReparsePoints:=PublicVars.CopyReparsePoints,
                                                                  unchangedBySrcRecord:=unchangedBySrcRecord,
                                                                  includeUnchangedForCompare:=PublicVars.UseCompareContent
                                                                  )
        swCompare.Stop()

        Dim labelCompare As String = $"{NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees)}:"
        PublicVars.DeltaTotal = deltas.Count
        ConsoleOutput.WriteInfo($"{labelCompare.PadLeft(Tab1TimingOutput)} {swCompare.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)")

        Dim swApply As Stopwatch = Stopwatch.StartNew()
        ApplyActions.ApplyDeltas(
                                 srcRoot:=snapshotSrcRoot,
                                 dstRoot:=sDst,
                                 deltas:=deltas,
                                 unchangedBySrcRecord:=unchangedBySrcRecord)
        swApply.Stop()

        Dim labelApply As String = $"{NameOf(ApplyActions.ApplyDeltas)}:"
        Dim inf = $"{labelApply.PadLeft(Tab1TimingOutput)} {swApply.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)"
        ConsoleOutput.WriteColored(inf, PublicVars.StatusColor())
    End Sub

    Private Function ReadEndpointItems(
                                       phase As String,
                                       volumeOrSnapshot As String,
                                       firstRow As Integer,
                                       noMftFolderRoot As String,
                                       subFolder As String,
                                       sw As Stopwatch
                                       ) As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_)
        If PublicVars.UseNoMft Then
            sw.Start()
            Dim ret = MftDecode.DirectoryTreeReader_Module.ReadDirectoryTree(noMftFolderRoot, subFolder)
            sw.Stop()
            Return ret
        End If

        Return MftDecode.ReadMftWithProgress(phase:=phase, volumeOrDrive:=volumeOrSnapshot, rowIndex:=firstRow, sw:=sw)
    End Function

    Private Sub GetItemsSerial(
                               sSrc As String,
                               dstDrive As String,
                               snapshotSrcRoot As String,
                               sDst As String,
                               srcSub As String,
                               dstSub As String,
                               ByRef srcItems As Dictionary(Of ULong, MftDecode.MftItem_),
                               ByRef dstItems As Dictionary(Of ULong, MftDecode.MftItem_),
                               swSrc As Stopwatch,
                               swDst As Stopwatch
                               )

        Const count As Integer = 1
        Dim srcRow As Integer = ConsoleOutput.ReserveProgressRows(count)
        Try
            srcItems = ReadEndpointItems(phase:="MftSrc", volumeOrSnapshot:=sSrc, firstRow:=srcRow,
                                         noMftFolderRoot:=snapshotSrcRoot, subFolder:=srcSub,
                                         sw:=swSrc)
        Finally
            ConsoleOutput.ReleaseProgressRows(srcRow, count)
        End Try

        Dim dstRow As Integer = ConsoleOutput.ReserveProgressRows(count)
        Try
            dstItems = ReadEndpointItems(phase:="MftDst", volumeOrSnapshot:=dstDrive, firstRow:=dstRow,
                                         noMftFolderRoot:=sDst, subFolder:=dstSub,
                                         sw:=swDst)
        Finally
            ConsoleOutput.ReleaseProgressRows(dstRow, count)
        End Try
    End Sub

    Private Sub GetItemsParallel(
                                 sSrc As String,
                                 dstDrive As String,
                                 snapshotSrcRoot As String,
                                 sDst As String,
                                 srcSub As String,
                                 dstSub As String,
                                 ByRef srcItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                 ByRef dstItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                 swSrc As Stopwatch,
                                 swDst As Stopwatch
                                 )

        Const count As Integer = 2
        Dim firstRow As Integer = ConsoleOutput.ReserveProgressRows(count)
        Try
            Dim srcTask = Task.Run(Function() ReadEndpointItems(phase:="MftSrc", volumeOrSnapshot:=sSrc, firstRow:=firstRow,
                                                                noMftFolderRoot:=snapshotSrcRoot, subFolder:=srcSub,
                                                                sw:=swSrc))

            Dim dstTask = Task.Run(Function() ReadEndpointItems(phase:="MftDst", volumeOrSnapshot:=dstDrive, firstRow:=firstRow + 1,
                                                                noMftFolderRoot:=sDst, subFolder:=dstSub,
                                                                sw:=swDst))

            Task.WhenAll(srcTask, dstTask).GetAwaiter().GetResult()
            srcItems = srcTask.Result
            dstItems = dstTask.Result
        Finally
            ConsoleOutput.ReleaseProgressRows(firstRow, count)
        End Try
    End Sub

End Module
