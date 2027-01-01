Imports XMftMirror.AdbRemote

Namespace MftDecode

    ''' <summary>
    ''' Collects local, remote, VSS, and lookup-drive scan requests and executes them
    ''' sequentially (when /noParallel is set) or concurrently with one reserved console
    ''' progress row per request.
    ''' </summary>
    Public Module BatchReader_Module

        Private ReadOnly _requests As New List(Of MftReadRequest_)()
        Private ReadOnly _byVolume As New Dictionary(Of String, MftReadRequest_)(StringComparer.OrdinalIgnoreCase)

        Private Function DeviceReadId(
                                      req As MftReadRequest_
                                      ) As String
            Dim s = ""
            If req Is Nothing Then
            ElseIf PublicVars.UseNoMft Then
                s &= "WIN32 "
            ElseIf req.Endpoint.IsAdb Then
                s &= "ADB "
            Else
                s &= "MFT "
            End If

            Return $" {s}Read"
        End Function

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
            Public Property Items As Dictionary(Of ULong, MftParser_Module.MftItem_)
            Public ReadOnly Property SwElapsed As New Stopwatch()

            Public Sub New(phase As String, ep As MftRemote.MirrorEndpoint_, useVss As Boolean)
                Me.Key = ep.VolumeKey
                Me.Phase = phase
                Me.Endpoint = ep
                Me.UseVss = useVss
            End Sub

        End Class

        Friend Function DisplayRootPath(req As MftReadRequest_) As String
            Return $"{req.Key.Quote}, {req.Endpoint.CopyRoot.Quote}"
        End Function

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
        ''' Executes all queued scan requests, reserving one console row per active task and printing timing summaries afterward.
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
                    For i = 0 To _requests.Count - 1
                        Dim currentReq = _requests(i)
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

        Private Sub ExecuteSingleRequest(
                                         req As MftReadRequest_,
                                         rowIndex As Integer
                                         )

            Dim session As MftRemote.RemoteScanSession_ = Nothing
            Dim localSnapshot As VolumeShadowCopyService.VssSnapshotScope_ = Nothing
            Dim items As Dictionary(Of ULong, MftItem_) = Nothing
            Dim lastMs As Long = 0L
            Dim shown As Boolean = False
            Dim lineLen As Integer = 0

            req.SwElapsed.Restart()

            Dim onProgress As Action(Of Long, Long) =
                Sub(doneBytes As Long, totalBytes As Long)
                    ConsoleOutput.UpdateProgressAtRow(
                        phase:=$"{req.Phase}{DeviceReadId(req)}",
                        label:=DisplayRootPath(req),
                        doneBytes,
                        totalBytes,
                        swTotal:=req.SwElapsed,
                        swPhase:=req.SwElapsed,
                        lastMs,
                        shown,
                        lineLen,
                        rowIndex
                        )
                End Sub

            ' Render an initial 0% line immediately so remote service startup does not leave a blank row.
            onProgress.Invoke(0L, 0L)

            Try
                If req.Endpoint.IsAdb Then
                    items = AdbTreeReader_Module.ReadAdbTree(
                                                             serial:=req.Endpoint.AdbSerial,
                                                             remotePosixRoot:=req.Endpoint.AdbPosixPath,
                                                             subFolder:=req.Endpoint.SubFolder,
                                                             onProgress:=onProgress)

                ElseIf req.Endpoint.IsUncRemote Then
                    session = MftRemote.OpenTransientSession(req.Endpoint.ServerName,
                                                             req.Endpoint.DriveLetter,
                                                             req.Endpoint.SubFolder,
                                                             useVss:=req.UseVss,
                                                             onProgress:=onProgress)
                    items = session.Items

                ElseIf req.UseVss Then
                    localSnapshot = VolumeShadowCopyService.VssSnapshotScope_.Create(req.Endpoint.DriveLetter)
                    If PublicVars.UseNoMft Then
                        items = ReadDirectoryTree(localSnapshot.GetSnapshotPath(req.Endpoint.SubFolder),
                                                  req.Endpoint.SubFolder)
                    Else
                        items = ReadMft(localSnapshot.DeviceObject, onProgress:=onProgress)
                    End If

                ElseIf PublicVars.UseNoMft Then
                    items = ReadDirectoryTree(req.Endpoint.CopyRoot,
                                              req.Endpoint.SubFolder)
                Else
                    items = ReadMft(req.Endpoint.DriveLetter.ToString(), onProgress:=onProgress)
                End If

            Finally
                req.SwElapsed.Stop()

                req.Session = session
                req.LocalSnapshot = localSnapshot
                req.Items = items
            End Try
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
                Dim count = If(req.Items IsNot Nothing, req.Items.Count, 0)
                ConsoleOutput.WritelnTimeAndCount(
                                                  phase:=$"{req.Phase}{DeviceReadId(req)}",
                                                  sw:=req.SwElapsed,
                                                  nr:=count,
                                                  desc:=$"entries | {DisplayRootPath(req)}")
            Next req

            Dim desc As String = If(PublicVars.UseNoParallel, "serial tasks", "parallel tasks")
            ConsoleOutput.WritelnTimeAndCount(phase:=$"All{DeviceReadId(Nothing)}", sw:=swAll, nr:=_requests.Count, desc:=desc)
        End Sub

    End Module

End Namespace
