Namespace MftDecode

    ''' <summary>
    ''' Collects local, remote, VSS, and lookup-drive scan requests and executes them
    ''' sequentially (when /noParallel is set) or concurrently with one reserved console
    ''' progress row per request.
    ''' </summary>
    Public Module MftBatchReader_Module

        Private ReadOnly _requests As New List(Of MftReadRequest_)()
        Private ReadOnly _byVolume As New Dictionary(Of String, MftReadRequest_)(StringComparer.OrdinalIgnoreCase)

        ''' <summary>
        ''' Describes a single scan request (local volume, VSS snapshot, remote agent, or /noMft tree).
        ''' </summary>
        Friend NotInheritable Class MftReadRequest_

            Public Property Key As String
            Public Property Phase As String
            Public Property Endpoint As MftRemote.MirrorEndpoint_
            Public Property UseVss As Boolean

            Public Property Session As MftRemote.RemoteScanSession_
            Public Property LocalSnapshot As VolumeShadowCopyService.VssSnapshotScope_
            Public Property Items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_)
            Public ReadOnly Property SwElapsed As New Stopwatch()

            Public Sub New(phase As String, ep As MftRemote.MirrorEndpoint_, useVss As Boolean)
                Me.Key = ep.VolumeKey
                Me.Phase = phase
                Me.Endpoint = ep
                Me.UseVss = useVss
            End Sub

        End Class

        ''' <summary>
        ''' Adds an endpoint to the batch scan list unless its VolumeKey is already queued,
        ''' returning the shared MftReadRequest_ instance so duplicate volume scans are avoided.
        ''' </summary>
        Friend Function AddMftReadRequest(
                                          phase As String,
                                          ep As MftRemote.MirrorEndpoint_,
                                          Optional useVss As Boolean = False
                                          ) As MftReadRequest_
            If String.IsNullOrEmpty(phase) Then
                Return Nothing
            End If

            Dim req As MftReadRequest_ = GetMftReadRequest(ep)
            If req Is Nothing Then
                req = New MftReadRequest_(phase, ep, useVss)
                _requests.Add(req)
                _byVolume(ep.VolumeKey) = req
            ElseIf useVss Then
                ' Upgrade an already queued volume request if the source requires a VSS snapshot.
                req.UseVss = True
            End If

            Return req
        End Function

        Private Function GetMftReadRequest(ep As MftRemote.MirrorEndpoint_) As MftReadRequest_
            Dim req As MftReadRequest_ = Nothing
            _byVolume.TryGetValue(ep.VolumeKey, req)
            Return req
        End Function

        ''' <summary>
        ''' Executes all queued scan requests via ReadEndpointWithProgress, reserving one
        ''' console row per active task and printing timing summaries afterward.
        ''' </summary>
        Friend Sub ExecuteMftReads()
            If _requests.Count = 0 Then
                Return
            End If

            Dim swAll As Stopwatch = Stopwatch.StartNew()

            If PublicVars.UseNoParallel Then
                For Each req As MftReadRequest_ In _requests
                    Dim row As Integer = ConsoleOutput.ReserveProgressRows(1)
                    Try
                        ExecuteSingleRequest(req, row)
                    Finally
                        ConsoleOutput.ReleaseProgressRows(row, 1)
                    End Try
                Next req
            Else
                Dim firstRow As Integer = ConsoleOutput.ReserveProgressRows(_requests.Count)
                Try
                    Dim tasks(_requests.Count - 1) As Task
                    For i As Integer = 0 To _requests.Count - 1
                        Dim currentReq As MftReadRequest_ = _requests(i)
                        Dim targetRow As Integer = If(firstRow >= 0, firstRow + i, -1)
                        tasks(i) = Task.Run(Sub() ExecuteSingleRequest(currentReq, targetRow))
                    Next i

                    Task.WhenAll(tasks).GetAwaiter().GetResult()
                Finally
                    ConsoleOutput.ReleaseProgressRows(firstRow, _requests.Count)
                End Try
            End If

            swAll.Stop()
            ShowMftDecodeTiming(swAll)
        End Sub

        Private Sub ExecuteSingleRequest(req As MftReadRequest_, rowIndex As Integer)
            Dim session As MftRemote.RemoteScanSession_ = Nothing
            Dim localSnap As VolumeShadowCopyService.VssSnapshotScope_ = Nothing
            Dim items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_) = Nothing

            ReadEndpointWithProgress(
                                     phase:=req.Phase,
                                     endpoint:=req.Endpoint,
                                     rowIndex:=rowIndex,
                                     session:=session,
                                     localSnapshot:=localSnap,
                                     items:=items,
                                     sw:=req.SwElapsed,
                                     useVss:=req.UseVss)

            req.Session = session
            req.LocalSnapshot = localSnap
            req.Items = items
        End Sub

        ''' <summary>
        ''' Disposes any remote scan sessions or local VSS snapshots opened by this batch
        ''' and resets the internal request queue. Call after ApplyDeltas finishes.
        ''' </summary>
        Friend Sub DisposeBatchResources()
            For Each req As MftReadRequest_ In _requests
                req.Session?.Dispose()
                req.Session = Nothing
                req.LocalSnapshot?.Dispose()
                req.LocalSnapshot = Nothing
            Next req

            _requests.Clear()
            _byVolume.Clear()
        End Sub

        Private Sub ShowMftDecodeTiming(swAll As Stopwatch)
            For Each req As MftReadRequest_ In _requests
                Dim count As Integer = If(req.Items IsNot Nothing, req.Items.Count, 0)
                ConsoleOutput.WriteLineTimeCount(
                                                 phase:=req.Phase,
                                                 sw:=req.SwElapsed,
                                                 nr:=count,
                                                 desc:=$"entries | {req.Key.Quote}, {req.Endpoint.CopyRoot.Quote}")
            Next req

            Dim desc As String = If(PublicVars.UseNoParallel, "serial tasks", "parallel tasks")
            ConsoleOutput.WriteLineTimeCount(phase:="All", sw:=swAll, nr:=_requests.Count, desc:=desc)
        End Sub

    End Module

End Namespace
