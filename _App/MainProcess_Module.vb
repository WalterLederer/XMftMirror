''' <summary>
''' Orchestrates mirror runs using the shared batch reader (local, remote, VSS, /noMft,
''' and optional /lookupdrives), keeping remote agent sessions and local VSS snapshots
''' alive until delta execution completes.
''' </summary>
Friend Module MainProcess_Module

    ''' <summary>
    ''' Queues source, destination, and optional lookup-drive scan requests, executes them
    ''' via MftBatchReader_Module (parallel unless /noParallel is set), computes the subtree
    ''' delta, applies optional lookup/timestamp filters, and executes all delta actions.
    ''' </summary>
    Public Sub ProcessAll()
        Try
            ' 1. Register source (with optional /VSS) and destination scan requests.
            Dim srcReq = MftDecode.AddMftReadRequest("MftSrc", PublicVars.SrcEp, useVss:=PublicVars.UseVSS)
            Dim dstReq = MftDecode.AddMftReadRequest("MftDst", PublicVars.DstEp, useVss:=False)

            ' 2. Register any additional local /lookupdrives volumes (deduplicated by VolumeKey).
            Dim lookupReqs As New List(Of (Drive As Char, Req As MftDecode.MftBatchReader_Module.MftReadRequest_))()
            If PublicVars.LookupDrives IsNot Nothing Then
                For Each driveChar As Char In PublicVars.LookupDrives
                    Dim dUpper As Char = Char.ToUpperInvariant(driveChar)
                    Dim lookupEp As New MftRemote.MirrorEndpoint_ With
                        {
                            .IsRemote = False,
                            .ServerName = String.Empty,
                            .DriveLetter = dUpper,
                            .SubFolder = String.Empty,
                            .CopyRoot = $"{dUpper}:\"
                        }
                    Dim lkpReq = MftDecode.AddMftReadRequest($"Lkp {dUpper}:", lookupEp, useVss:=False)
                    lookupReqs.Add((dUpper, lkpReq))
                Next driveChar
            End If

            ' 3. Run all queued scans together (serial with /noParallel, otherwise parallel).
            MftDecode.ExecuteMftReads()

            If Not String.IsNullOrEmpty(PublicVars.RemoteModeAgentStatus) Then
                ConsoleOutput.WriteLineInfo(PublicVars.RemoteModeAgentStatus)
            End If

            Dim srcItems = srcReq.Items
            Dim dstItems = dstReq.Items

            ' 4. Compute top-down subtree delta with /include, /exclude, and /compare support.
            Dim swCompare As Stopwatch = Stopwatch.StartNew()
            Dim unchangedBySrcRecord As Dictionary(Of ULong, String) = Nothing
            Dim deltas = MftDecode.MftTreeDiff_Module.CompareSubtrees(
                                                                      srcItems,
                                                                      dstItems,
                                                                      srcSub:=PublicVars.SrcEp.SubFolder,
                                                                      dstSub:=PublicVars.DstEp.SubFolder,
                                                                      copyReparsePoints:=PublicVars.CopyReparsePoints,
                                                                      unchangedBySrcRecord:=unchangedBySrcRecord,
                                                                      includeUnchangedForCompare:=PublicVars.UseCompareContent)

            swCompare.Stop()

            PublicVars.DeltaTotal = deltas.Count
            ConsoleOutput.WriteLineTimeCount(phase:=NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees),
                                             sw:=swCompare, nr:=PublicVars.DeltaTotal, desc:="deltas")

            ' 5. Filter CopyNew / CopyModified items against /lookupdrives and optional /LookupSec.
            If lookupReqs.Count > 0 Then
                Dim swLookup As Stopwatch = Stopwatch.StartNew()
                Dim lookupIndex = MftDecode.LookupIndex_Module.BuildLookupIndex(lookupReqs, PublicVars.SrcEp, PublicVars.DstEp)
                Dim beforeCount As Integer = deltas.Count
                Dim lookupSec As Integer = PublicVars.LookupSec

                deltas.RemoveAll(
                                 Function(d)
                                     If d.Action = MftDecode.ETreeDeltaAction.CopyNew OrElse
                                        d.Action = MftDecode.ETreeDeltaAction.CopyModified Then
                                         If lookupIndex.ContainsMatch(
                                             IO.Path.GetFileName(d.RelativePath),
                                             d.Size,
                                             d.LastWriteUtcTicks) Then
                                             Return True
                                         End If
                                     End If

                                     If lookupSec >= 0 AndAlso d.Action = MftDecode.ETreeDeltaAction.CopyNew Then
                                         Return lookupIndex.ContainsTimestampWithin(d.LastWriteUtcTicks, lookupSec)
                                     End If

                                     Return False
                                 End Function)
                swLookup.Stop()

                Dim skipped = beforeCount - deltas.Count
                PublicVars.DeltaTotal = deltas.Count
                ConsoleOutput.WriteLineTimeCount(phase:="LookupDrives", sw:=swLookup, nr:=skipped, desc:="skipped")
            End If

            ' 6. Resolve effective copy source:
            '    - Remote source (with or without VSS) -> session CopyRoot (\\server\XMftMirrorAgent_...$ or \\server\X$)
            '    - Local source with /VSS              -> local VSS snapshot device subpath
            '    - Local source without /VSS           -> normal local CopyRoot
            Dim effectiveSrcRoot As String
            If srcReq.Session IsNot Nothing Then
                effectiveSrcRoot = srcReq.Session.CopyRoot
            ElseIf srcReq.LocalSnapshot IsNot Nothing Then
                effectiveSrcRoot = srcReq.LocalSnapshot.GetSnapshotPath(PublicVars.SrcEp.SubFolder)
            Else
                effectiveSrcRoot = PublicVars.SrcEp.CopyRoot
            End If


            If True Then
                Dim id = $"{NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees)}"
                ConsoleOutput.WriteLineTimeCount(phase:=id, sw:=swCompare, nr:=PublicVars.DeltaTotal, desc:="deltas")
            End If
            If PublicVars.SrcEp.IsRemote Then
                Dim s = $"Source is remote:"
                ConsoleOutput.WriteLineInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} \\{PublicVars.SrcEp.ServerName}\{PublicVars.SrcEp.DriveLetter}$ " &
                                            "{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.DstEp.IsRemote Then
                Dim s = $"Destination is remote:"
                ConsoleOutput.WriteLineInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} \\{PublicVars.DstEp.ServerName}\{PublicVars.DstEp.DriveLetter}$  " &
                                            "{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.RemoteModeAgentStatus <> "" Then
                Dim s = $"Remote agent:"
                ConsoleOutput.WriteLineInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} {PublicVars.RemoteModeAgentStatus}")
            End If

            ' Destination never uses VSS; use the remote UNC CopyRoot when pushing to a remote host.
            Dim effectiveDstRoot As String = PublicVars.DstEp.CopyRoot

            Dim swApply As Stopwatch = Stopwatch.StartNew()
            ApplyActions.ApplyDeltas(
                                     srcRoot:=effectiveSrcRoot,
                                     dstRoot:=effectiveDstRoot,
                                     deltas:=deltas,
                                     unchangedBySrcRecord:=unchangedBySrcRecord)
            swApply.Stop()

            Dim labelApply As String = $"{NameOf(ApplyActions.ApplyDeltas)}:"
            ConsoleOutput.WriteLineTimeCount(phase:=labelApply, sw:=swApply, nr:=PublicVars.DeltaTotal, desc:="deltas")

        Finally
            ' Tear down remote sessions, temporary VSS shares, local VSS snapshots, and batch queue.
            MftDecode.DisposeBatchResources()
        End Try
    End Sub

    ''' <summary>
    ''' Reads a single local, VSS, /noMft, or remote endpoint and updates its assigned
    ''' console progress row while recording elapsed time in sw.
    ''' </summary>
    Friend Sub ReadEndpointWithProgress(
                                        phase As String,
                                        endpoint As MftRemote.MirrorEndpoint_,
                                        rowIndex As Integer,
                                        ByRef session As MftRemote.RemoteScanSession_,
                                        ByRef localSnapshot As VolumeShadowCopyService.VssSnapshotScope_,
                                        ByRef items As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_),
                                        sw As Stopwatch,
                                        useVss As Boolean
                                        )
        Dim progressSw As Stopwatch = Stopwatch.StartNew()
        Dim lastMs As Long = 0L
        Dim shown As Boolean = False
        Dim lineLen As Integer = 0

        Dim onProgress As Action(Of Long, Long) =
            Sub(doneBytes As Long, totalBytes As Long)
                ConsoleOutput.UpdateProgressAtRow(
                    phase,
                    endpoint.VolumeKey,
                    doneBytes,
                    totalBytes,
                    progressSw,
                    progressSw,
                    lastMs,
                    shown,
                    lineLen,
                    rowIndex)
            End Sub

        ' Render an initial 0% line immediately so remote service startup does not leave a blank row.
        onProgress.Invoke(0L, 0L)

        sw.Start()
        Try
            If endpoint.IsRemote Then
                session = MftRemote.OpenTransientSession(
                                                         endpoint.ServerName,
                                                         endpoint.DriveLetter,
                                                         endpoint.SubFolder,
                                                         useVss:=useVss,
                                                         onProgress:=onProgress)
                items = session.Items

            ElseIf useVss Then
                localSnapshot = VolumeShadowCopyService.VssSnapshotScope_.Create(endpoint.DriveLetter)
                If PublicVars.UseNoMft Then
                    items = MftDecode.DirectoryTreeReader_Module.ReadDirectoryTree(
                                                                                   localSnapshot.GetSnapshotPath(endpoint.SubFolder),
                                                                                   endpoint.SubFolder)
                Else
                    items = MftDecode.ReadMft(localSnapshot.DeviceObject, onProgress:=onProgress)
                End If

            ElseIf PublicVars.UseNoMft Then
                items = MftDecode.DirectoryTreeReader_Module.ReadDirectoryTree(
                                                                               endpoint.CopyRoot,
                                                                               endpoint.SubFolder)
            Else
                items = MftDecode.ReadMft(endpoint.DriveLetter.ToString(), onProgress:=onProgress)
            End If
        Finally
            sw.Stop()
            progressSw.Stop()
        End Try
    End Sub

End Module
