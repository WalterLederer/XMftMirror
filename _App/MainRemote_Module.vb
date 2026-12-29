''' <summary>
''' Orchestrates mirror runs where source, destination, or both endpoints refer to
''' administrative UNC shares on remote Windows hosts.
''' </summary>
Friend Module MainRemote_Module

    ''' <summary>
    ''' Opens remote transient agent sessions and/or local VSS snapshots (keeping them
    ''' alive until delta execution completes), scans both $MFT tables with live console
    ''' progress bars, computes the subtree delta, and applies all actions.
    ''' </summary>
    Public Sub MftRemoteProcess(
                                srcEp As MftRemote.MirrorEndpoint_,
                                dstEp As MftRemote.MirrorEndpoint_
                                )
        Dim srcSession As MftRemote.RemoteScanSession_ = Nothing
        Dim dstSession As MftRemote.RemoteScanSession_ = Nothing
        Dim localSrcSnap As VolumeShadowCopyService.VssSnapshotScope_ = Nothing

        Try
            Dim srcItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
            Dim dstItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
            Dim swSrc As New Stopwatch()
            Dim swDst As New Stopwatch()

            Dim swSrcAndDst As Stopwatch = Stopwatch.StartNew()
            If PublicVars.UseNoParallel Then
                Dim srcRow As Integer = ConsoleOutput.ReserveProgressRows(1)
                Try
                    ReadEndpointWithProgress("MftSrc", srcEp, srcRow, srcSession, localSrcSnap, srcItems, swSrc, PublicVars.UseVSS)
                Finally
                    ConsoleOutput.ReleaseProgressRows(srcRow, 1)
                End Try

                Dim dstRow As Integer = ConsoleOutput.ReserveProgressRows(1)
                Try
                    Dim ignoredSnap As VolumeShadowCopyService.VssSnapshotScope_ = Nothing
                    ReadEndpointWithProgress("MftDst", dstEp, dstRow, dstSession, ignoredSnap, dstItems, swDst, useVss:=False)
                Finally
                    ConsoleOutput.ReleaseProgressRows(dstRow, 1)
                End Try
            Else
                Const rowCount As Integer = 2
                Dim baseRow As Integer = ConsoleOutput.ReserveProgressRows(rowCount)
                Try
                    Dim srcTask = Task.Run(
                                           Function()
                                               Dim taskSession As MftRemote.RemoteScanSession_ = Nothing
                                               Dim taskSnap As VolumeShadowCopyService.VssSnapshotScope_ = Nothing
                                               Dim taskItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
                                               ReadEndpointWithProgress("MftSrc", srcEp, baseRow, taskSession, taskSnap, taskItems, swSrc, PublicVars.UseVSS)
                                               Return (Session:=taskSession, Snapshot:=taskSnap, Items:=taskItems)
                                           End Function)

                    Dim dstTask = Task.Run(
                                           Function()
                                               Dim taskSession As MftRemote.RemoteScanSession_ = Nothing
                                               Dim taskSnap As VolumeShadowCopyService.VssSnapshotScope_ = Nothing
                                               Dim taskItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
                                               ReadEndpointWithProgress("MftDst", dstEp, baseRow + 1, taskSession, taskSnap, taskItems, swDst, useVss:=False)
                                               Return (Session:=taskSession, Items:=taskItems)
                                           End Function)

                    Task.WhenAll(srcTask, dstTask).GetAwaiter().GetResult()

                    srcSession = srcTask.Result.Session
                    localSrcSnap = srcTask.Result.Snapshot
                    srcItems = srcTask.Result.Items
                    dstSession = dstTask.Result.Session
                    dstItems = dstTask.Result.Items
                Finally
                    ConsoleOutput.ReleaseProgressRows(baseRow, rowCount)
                End Try
            End If
            swSrcAndDst.Stop()

            ShowMftDecodeTiming(
                                srcEp.VolumeKey,
                                dstEp.VolumeKey,
                                srcItems.Count,
                                dstItems.Count,
                                swSrc,
                                swDst,
                                swSrcAndDst)

            Dim swCompare As Stopwatch = Stopwatch.StartNew()
            Dim unchangedBySrcRecord As Dictionary(Of ULong, String) = Nothing
            Dim deltas = MftDecode.MftTreeDiff_Module.CompareSubtrees(
                                                                      srcItems,
                                                                      dstItems,
                                                                      srcSub:=srcEp.SubFolder,
                                                                      dstSub:=dstEp.SubFolder,
                                                                      copyReparsePoints:=PublicVars.CopyReparsePoints,
                                                                      unchangedBySrcRecord:=unchangedBySrcRecord,
                                                                      includeUnchangedForCompare:=PublicVars.UseCompareContent)
            PublicVars.DeltaTotal = deltas.Count
            swCompare.Stop()

            Dim labelCompare As String = $"{NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees)}:"
            ConsoleOutput.WriteInfo($"{labelCompare.PadLeft(Tab1TimingOutput)} {swCompare.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)")

            ' Resolve the effective copy source:
            ' 1. Remote source with/without VSS -> remote session CopyRoot (\\server\XMftVss_...$ or \\server\X$)
            ' 2. Local source with /vss         -> local VSS snapshot device subpath
            ' 3. Local source without /vss      -> normal local CopyRoot
            Dim effectiveSrcRoot As String
            If srcSession IsNot Nothing Then
                effectiveSrcRoot = srcSession.CopyRoot
            ElseIf localSrcSnap IsNot Nothing Then
                effectiveSrcRoot = localSrcSnap.GetSnapshotPath(srcEp.SubFolder)
            Else
                effectiveSrcRoot = srcEp.CopyRoot
            End If

            ' Destination never uses VSS; use the remote UNC CopyRoot when pushing to a remote host.
            Dim effectiveDstRoot As String = dstEp.CopyRoot

            Dim swApply As Stopwatch = Stopwatch.StartNew()
            ApplyActions.ApplyDeltas(
                                     srcRoot:=effectiveSrcRoot,
                                     dstRoot:=effectiveDstRoot,
                                     deltas:=deltas,
                                     unchangedBySrcRecord:=unchangedBySrcRecord)
            swApply.Stop()

            Dim labelApply As String = $"{NameOf(ApplyActions.ApplyDeltas)}:"
            ConsoleOutput.WriteInfo($"{labelApply.PadLeft(Tab1TimingOutput)} {swApply.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)")
        Finally
            ' Tear down remote sessions and any local source VSS snapshot only after ApplyDeltas finishes.
            srcSession?.Dispose()
            dstSession?.Dispose()
            localSrcSnap?.Dispose()
        End Try
    End Sub

    ''' <summary>
    ''' Reads a single local or remote endpoint $MFT and updates its assigned console row
    ''' with live progress (bytes read / total valid $MFT length).
    ''' </summary>
    Private Sub ReadEndpointWithProgress(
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
                items = MftDecode.ReadMft(localSnapshot.DeviceObject, onProgress:=onProgress)
            Else
                items = MftDecode.ReadMft(endpoint.DriveLetter.ToString(), onProgress:=onProgress)
            End If
        Finally
            sw.Stop()
            progressSw.Stop()
        End Try
    End Sub

End Module
