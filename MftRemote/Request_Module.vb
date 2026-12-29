Imports System.IO
Imports System.IO.Compression
Imports System.IO.Pipes
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.Text
Imports XMftMirror.MftDecode.LinearMftParser_Module

Namespace MftRemote

    Friend Module Request_Module

        ''' <summary>
        ''' Server entry point (runs on the remote host with Administrator/SYSTEM privileges):
        ''' accepts a single admin-authenticated pipe connection, streams throttled progress
        ''' frames while reading $MFT, sends the filtered GZip-compressed subtree, and keeps
        ''' any temporary VSS share alive until the client signals completion.
        ''' </summary>
        Public Sub ServeSingleRequest()
            ' Restrict pipe access strictly to local Administrators and LocalSystem.
            Dim pipeSecurity As New PipeSecurity()
            pipeSecurity.AddAccessRule(New PipeAccessRule(
                                                          New SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, Nothing),
                                                          PipeAccessRights.FullControl,
                                                          AccessControlType.Allow))

            pipeSecurity.AddAccessRule(New PipeAccessRule(
                                                          New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing),
                                                          PipeAccessRights.FullControl,
                                                          AccessControlType.Allow))

            Using pipe = NamedPipeServerStreamAcl.Create(
                                                         PublicVars.AgentRunId,
                                                         PipeDirection.InOut,
                                                         1,
                                                         PipeTransmissionMode.Byte,
                                                         PipeOptions.None,
                                                         64 * 1024,
                                                         64 * 1024,
                                                         pipeSecurity)

                pipe.WaitForConnection()

                Dim driveLetter As Char
                Dim subFolder As String
                Dim useVss As Boolean = False
                Using reqReader As New BinaryReader(pipe, Encoding.UTF8, leaveOpen:=True)
                    Dim magic As UInteger = reqReader.ReadUInt32()
                    If magic <> ProtocolMagic Then
                        Throw New InvalidDataException($"Invalid protocol magic: 0x{magic:X8}")
                    End If

                    driveLetter = reqReader.ReadChar()
                    subFolder = reqReader.ReadString()
                    useVss = reqReader.ReadBoolean()
                End Using

                Dim vssShare As VolumeShadowCopyService.RemoteVssShare_ = Nothing
                Try
                    Dim allItems As Dictionary(Of ULong, MftItem_)
                    Dim shareName As String = String.Empty
                    Dim progressSw As Stopwatch = Stopwatch.StartNew()
                    Dim lastSentMs As Long = -150L

                    Using frameWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                        Dim reportRemoteProgress As Action(Of Long, Long) =
                            Sub(doneBytes As Long, totalBytes As Long)
                                Dim nowMs As Long = progressSw.ElapsedMilliseconds
                                If doneBytes < totalBytes AndAlso (nowMs - lastSentMs) < 150L Then
                                    Return
                                End If
                                lastSentMs = nowMs
                                frameWriter.Write(CByte(2))
                                frameWriter.Write(doneBytes)
                                frameWriter.Write(totalBytes)
                                frameWriter.Flush()
                            End Sub

                        If useVss Then
                            vssShare = VolumeShadowCopyService.RemoteVssShare_.Create(driveLetter)
                            shareName = vssShare.ShareName
                            allItems = MftDecode.ReadMft(
                                                         volumeOrDrive:=vssShare.SnapshotDeviceObject,
                                                         onProgress:=reportRemoteProgress)
                        Else
                            allItems = MftDecode.ReadMft(
                                                         volumeOrDrive:=driveLetter.ToString(),
                                                         onProgress:=reportRemoteProgress)
                        End If
                        progressSw.Stop()

                        ' Status byte 0 = success, followed by shareName and GZip stream.
                        frameWriter.Write(CByte(0))
                        frameWriter.Write(shareName)
                        frameWriter.Flush()
                    End Using

                    Dim subset = FilterSubtreeWithAncestors(allItems, subFolder)
                    Using gzip As New GZipStream(pipe, CompressionLevel.Fastest, leaveOpen:=True)
                        Using bw As New BinaryWriter(gzip, Encoding.UTF8, leaveOpen:=True)
                            WriteMftDictionary(bw, subset)
                        End Using
                    End Using

                    pipe.Flush()
                    pipe.WaitForPipeDrain()
                    If vssShare IsNot Nothing Then
                        Try
                            pipe.ReadByte()
                        Catch ex As IOException
                        End Try
                    End If

                Catch ex As Exception
                    Dim details As String = $"{ex.GetType().Name}: {ex.Message}"
                    ConsoleOutput.WriteAgentLog(details)
                    ' Best-effort error frame back to the calling client.
                    Try
                        Using errWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                            errWriter.Write(CByte(1))
                            errWriter.Write(details)
                            errWriter.Write(ex.HResult)
                            errWriter.Flush()
                        End Using
                        pipe.WaitForPipeDrain()
                    Catch
                    End Try
                    Throw
                Finally
                    vssShare?.Dispose()
                End Try
            End Using
        End Sub

        Private Sub WriteMftDictionary(
                                       bw As BinaryWriter,
                                       items As Dictionary(Of ULong, MftDecode.MftItem_)
                                       )
            bw.Write(ProtocolMagic)
            bw.Write(items.Count)
            For Each item In items.Values
                bw.Write(item.RecordIndex)
                ' Pack boolean item attributes into a single flag byte on the wire.
                Dim flags As Byte = 0
                If item.IsDirectory Then flags = flags Or CByte(1)
                If item.IsReparsePoint Then flags = flags Or CByte(2)
                If item.HasAttributeList Then flags = flags Or CByte(4)
                bw.Write(flags)
                bw.Write(item.Size)
                bw.Write(item.LastWriteUtcTicks)
                Dim linkCount As Integer = If(item.Links Is Nothing, 0, item.Links.Count)
                bw.Write(linkCount)
                If linkCount > 0 Then
                    For Each link In item.Links
                        bw.Write(link.ParentIndex)
                        bw.Write(link.NamespaceId)
                        bw.Write(link.IsReparsePoint)
                        bw.Write(If(link.Name, String.Empty))
                    Next link
                End If
            Next item
        End Sub

        ''' <summary>
        ''' Keeps only items beneath subFolder plus the ancestor folder chain back to
        ''' NTFS_ROOT_FRN (5) so ResolveFolderRecordIndex works identically on the client.
        ''' </summary>
        Private Function FilterSubtreeWithAncestors(
                                                    allItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                                    subFolder As String
                                                    ) As Dictionary(Of ULong, MftDecode.MftItem_)

            Dim segments As String() = If(subFolder, String.Empty).Split(
                                                                         PublicVars.PathSeparator,
                                                                         StringSplitOptions.RemoveEmptyEntries)
            If segments.Length = 0 Then
                Return allItems
            End If

            ' Build a temporary parent -> child record map for fast subtree traversal.
            Dim childrenByParent As New Dictionary(Of ULong, List(Of ULong))(allItems.Count \ 8)
            For Each item In allItems.Values
                If item.RecordIndex = PublicVars.NTFS_ROOT_FRN OrElse item.Links Is Nothing Then
                    Continue For
                End If

                For Each link In item.Links
                    If link.ParentIndex = item.RecordIndex Then
                        Continue For
                    End If
                    Dim list As List(Of ULong) = Nothing
                    If Not childrenByParent.TryGetValue(link.ParentIndex, list) Then
                        list = New List(Of ULong)(8)
                        childrenByParent(link.ParentIndex) = list
                    End If
                    list.Add(item.RecordIndex)
                Next link
            Next item

            Dim selected As New Dictionary(Of ULong, MftDecode.MftItem_)()
            Dim currentDirId As ULong = PublicVars.NTFS_ROOT_FRN

            ' Walk down from the NTFS root and retain each intermediate ancestor folder.
            For Each seg As String In segments
                Dim kids As List(Of ULong) = Nothing
                If Not childrenByParent.TryGetValue(currentDirId, kids) Then
                    Return selected
                End If

                Dim nextDirId As ULong = 0UL
                For Each kidId In kids
                    Dim kid = allItems(kidId)
                    If kid.IsDirectory AndAlso kid.Links.Any(
                                                             Function(l) l.ParentIndex = currentDirId AndAlso
                                                             String.Equals(l.Name, seg, StringComparison.OrdinalIgnoreCase)) Then
                        selected(kidId) = kid
                        nextDirId = kidId
                        Exit For
                    End If
                Next kidId

                If nextDirId = 0UL Then
                    Return selected
                End If
                currentDirId = nextDirId
            Next seg

            ' Collect the entire subtree below currentDirId without descending into reparse points.
            Dim pending As New Stack(Of ULong)()
            pending.Push(currentDirId)
            While pending.Count > 0
                Dim dirId As ULong = pending.Pop()
                Dim kids As List(Of ULong) = Nothing
                If Not childrenByParent.TryGetValue(dirId, kids) Then
                    Continue While
                End If

                For Each kidId In kids
                    Dim kid = allItems(kidId)
                    If Not selected.ContainsKey(kidId) Then
                        selected(kidId) = kid
                        If kid.IsDirectory AndAlso Not kid.IsReparsePoint Then
                            pending.Push(kidId)
                        End If
                    End If
                Next kidId
            End While

            Return selected
        End Function

    End Module

End Namespace
