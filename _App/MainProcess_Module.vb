Imports XMftMirror.MftDecode.MftTreeDiff_Module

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
    Public Function ProcessAll() As Integer
        Try
            ' 1. Register source (with optional /VSS) and destination scan requests.
            Dim srcReq = MftDecode.AddMftReadRequest("Src", PublicVars.SrcEp, useVss:=PublicVars.UseVSS)
            Dim dstReq = MftDecode.AddMftReadRequest("Dst", PublicVars.DstEp, useVss:=False)

            ' 2. Register any additional local /lookupdrives volumes (deduplicated by VolumeKey).
            Dim lookupReqs As New List(Of (Drive As Char, Req As MftDecode.BatchReader_Module.MftReadRequest_))()
            LookupRead(lookupReqs)

            ' 3. Run all queued scans together (serial with /noParallel, otherwise parallel).
            MftDecode.ExecuteMftReads()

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
            ConsoleOutput.WritelnTimeAndCount(phase:=NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees),
                                              sw:=swCompare, nr:=PublicVars.DeltaTotal, desc:="deltas")

            ' 5. Filter CopyNew / CopyModified items against /lookupdrives and optional /LookupSec.
            LookupFilter(lookupReqs, deltas)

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


            If PublicVars.SrcEp.IsUncRemote Then
                Dim s = $"Source is remote:"
                ConsoleOutput.WritelnInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} \\{PublicVars.SrcEp.ServerName}\{PublicVars.SrcEp.DriveLetter}$ " &
                                          $"{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.DstEp.IsUncRemote Then
                Dim s = $"Destination is remote:"
                ConsoleOutput.WritelnInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} \\{PublicVars.DstEp.ServerName}\{PublicVars.DstEp.DriveLetter}$  " &
                                          $"{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.RemoteModeAgentStatus <> "" Then
                Dim s = $"Remote agent:"
                ConsoleOutput.WritelnInfo($"{s.PadLeft(PublicVars.Tab1TimingOutput)} {PublicVars.RemoteModeAgentStatus}")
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
            ConsoleOutput.WritelnTimeAndCount(phase:=labelApply, sw:=swApply, nr:=PublicVars.DeltaTotal, desc:="deltas")

        Finally
            ' Tear down remote sessions, temporary VSS shares, local VSS snapshots, and batch queue.
            MftDecode.DisposeBatchResources()
        End Try

        Return 0
    End Function

    Private Sub LookupRead(
                           lookupReqs As List(Of (Drive As Char, Req As MftDecode.MftReadRequest_))
                           )

        If PublicVars.LookupDrives IsNot Nothing Then
            For Each driveChar In PublicVars.LookupDrives
                Dim cUpper = Char.ToUpperInvariant(driveChar)
                Dim lookupEp As New MftRemote.MirrorEndpoint_ With
                    {
                        .IsUncRemote = False,
                        .ServerName = String.Empty,
                        .DriveLetter = cUpper,
                        .SubFolder = String.Empty,
                        .CopyRoot = $"{cUpper}:\"
                    }
                Dim lkpReq = MftDecode.AddMftReadRequest($"Lookup", lookupEp, useVss:=False)
                lookupReqs.Add((cUpper, lkpReq))
            Next driveChar
        End If
    End Sub

    Private Sub LookupFilter(
                             lookupReqs As List(Of (Drive As Char, Req As MftDecode.MftReadRequest_)),
                             ByRef deltas As List(Of MftDecode.TreeDeltaItem_)
                             )

        If lookupReqs.Count > 0 Then
            Dim lookupIndex = MftDecode.LookupIndex_Module.BuildLookupIndex(lookupReqs, PublicVars.SrcEp, PublicVars.DstEp)
            Dim swFilter As Stopwatch = Stopwatch.StartNew()
            Dim beforeCount As Long = deltas.Count
            Dim skipped As Long = 0L
            Dim lookupSec As Integer = PublicVars.DiffSeconds
            Dim filtered As New List(Of TreeDeltaItem_)(deltas.Count)

            For Each d As TreeDeltaItem_ In deltas
                Dim matchedLookup As Boolean = False

                If d.Action = ETreeDeltaAction.CopyNew OrElse
                   d.Action = ETreeDeltaAction.CopyModified Then
                    matchedLookup = lookupIndex.ContainsMatch(
                                                              IO.Path.GetFileName(d.RelativePath),
                                                              d.Size,
                                                              d.LastWriteUtcTicks)
                End If

                If Not matchedLookup AndAlso
                   lookupSec >= 0 AndAlso
                   d.Action = ETreeDeltaAction.CopyNew Then
                    matchedLookup = lookupIndex.ContainsTimestampWithin(d.LastWriteUtcTicks, lookupSec)
                End If

                If matchedLookup Then
                    skipped += 1L
                    ' Remove an already existing destination file/symlink when it now matches a lookup drive.
                    If d.DstRecordIndex <> 0UL Then
                        If Not PublicVars.UseNoDelete Then
                            filtered.Add(New TreeDeltaItem_ With
                                         {
                                             .Action = ETreeDeltaAction.DeleteFile,
                                             .RelativePath = d.RelativePath,
                                             .DstRecordIndex = d.DstRecordIndex,
                                             .IsDirectory = False,
                                             .LastWriteUtcTicks = d.LastWriteUtcTicks
                                         })
                        End If
                    End If
                Else
                    filtered.Add(d)
                End If
            Next d

            deltas = filtered
            swFilter.Stop()
            PublicVars.DeltaTotal = deltas.Count
            ConsoleOutput.WritelnTimeAndCount(phase:="Lookup", sw:=swFilter, nr:=skipped, desc:="skipped")
            ConsoleOutput.WritelnTimeAndCount(phase:="Lookup", sw:=swFilter, nr:=PublicVars.DeltaTotal, desc:="deltas")
        End If
    End Sub

End Module
