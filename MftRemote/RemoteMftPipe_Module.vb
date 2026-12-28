Imports System.IO
Imports System.IO.Compression
Imports System.IO.Pipes
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.Text
Imports XMftMirror.MftDecode.LinearMftParser_Module

Namespace MftRemote

    ''' <summary>
    ''' Compact binary protocol over NamedPipeServerStream and NamedPipeClientStream (SMB port 445).
    ''' Transfers only the requested subtree plus its ancestor folder chain back to NTFS_ROOT_FRN (5),
    ''' compressed with GZipStream so MftTreeDiff.ResolveFolderRecordIndex works unchanged.
    ''' </summary>
    Public Module RemoteMftPipe_Module

        Public Const DefaultPipeName As String = "XMftMirror"

        Private Const _protocolMagic As UInteger = &H4D465431UI                                    ' ASCII "MFT1"
        Private Const _NTFS_ROOT_FRN As ULong = 5UL
        Private ReadOnly _separator As Char() = New Char() {"\"c, "/"c}

        ''' <summary>
        ''' Client entry point: connects to \\serverName\pipe\PipeName, sends the scan request
        ''' (driveLetter, subFolder, useVss), reads the optional temporary VSS share name (or ""),
        ''' and deserializes the GZip-compressed MFT dictionary. Keeps the pipe open until
        ''' RemoteScanSession_.Dispose() runs so any remote VSS share stays mounted during copying.
        ''' </summary>
        Public Function OpenRemoteSession(
                                          serverName As String,
                                          driveLetter As Char,
                                          subFolder As String,
                                          useVss As Boolean,
                                          Optional connectTimeoutMs As Integer = 20000,
                                          Optional onDisposeCleanup As Action = Nothing
                                          ) As RemoteScanSession_

            Dim host As String = serverName.Trim().TrimStart("\"c)
            Dim driveUpper As Char = Char.ToUpperInvariant(driveLetter)
            Dim cleanSub As String = If(subFolder, String.Empty).Trim(_separator)

            Dim pipe As New NamedPipeClientStream(
                                                  host,
                                                  PublicVars.PipeName,
                                                  PipeDirection.InOut,
                                                  PipeOptions.None,
                                                  TokenImpersonationLevel.Impersonation)

            Try
                pipe.Connect(connectTimeoutMs)

                ' Send fixed request header before switching to response reading.
                Using reqWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                    reqWriter.Write(_protocolMagic)
                    reqWriter.Write(driveUpper)
                    reqWriter.Write(cleanSub)
                    reqWriter.Write(useVss)
                    reqWriter.Flush()
                End Using

                ' Read the temporary VSS share name (empty string when VSS is disabled)
                ' before wrapping the remaining stream in GZipStream.
                Dim shareName As String
                Using hdrReader As New BinaryReader(pipe, Encoding.UTF8, leaveOpen:=True)
                    Dim status As Byte = hdrReader.ReadByte()
                    If status <> 0 Then
                        Dim remoteErrorText = hdrReader.ReadString()
                        Dim remoteError = hdrReader.ReadInt32()
                        Dim hint = GetRemoteTroubleshootingHint(host:=host, errorText:=remoteErrorText, win32Code:=remoteError)
                        Throw New InvalidOperationException($"Remote agent on '\\{host}' failed: {remoteErrorText}{Environment.NewLine}{hint}")
                    End If

                    shareName = hdrReader.ReadString()
                End Using

                Dim items As Dictionary(Of ULong, MftItem_)
                Using gzip As New GZipStream(pipe, CompressionMode.Decompress, leaveOpen:=True)
                    Using br As New BinaryReader(gzip, Encoding.UTF8, leaveOpen:=True)
                        items = ReadMftDictionary(br)
                    End Using
                End Using

                Dim shareRoot As String = If(
                                             String.IsNullOrEmpty(shareName),
                                             $"\\{host}\{driveUpper}$",
                                             $"\\{host}\{shareName}")

                Dim copyRoot As String = If(
                                            String.IsNullOrEmpty(cleanSub),
                                            shareRoot,
                                            $"{shareRoot}\{cleanSub}")

                Return New RemoteScanSession_(pipe, items, shareName, copyRoot, onDisposeCleanup)
            Catch
                pipe.Dispose()
                onDisposeCleanup?.Invoke()
                Throw
            End Try
        End Function

        Public Function GetRemoteTroubleshootingHint(
                                                     host As String,
                                                     errorText As String,
                                                     win32Code As Integer
                                                     ) As String

            win32Code = win32Code And &HFFFF
            Dim msg As String = If(errorText, String.Empty)

            If win32Code = 5 OrElse msg.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Run client elevated with an account in local Administrators on '\\{host}'. " &
                       "On non-domain (workgroup) PCs, enable LocalAccountTokenFilterPolicy = 1 under " &
                       "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System (DWORD) and reboot."
            End If

            If win32Code = 53 OrElse win32Code = 67 OrElse msg.Contains("network path", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Ensure SMB port 445 and 'File and Printer Sharing' firewall rules are enabled " &
                       $"and that '\\{host}\ADMIN$' and '\\{host}\C$' are reachable."
            End If

            If win32Code = 1053 OrElse msg.Contains("did not respond", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': The agent process exited before reporting SERVICE_RUNNING to SCM. " &
                       "Publish XMftMirror as self-contained single-file (dotnet publish -c Release -r win-x64 " &
                       "--self-contained true -p:PublishSingleFile=true) so no matching .NET runtime is needed on the remote PC."
            End If

            If win32Code = 1072 Then
                Return $"Fix on '\\{host}': Previous XMftMirrorAgent service is still marked for deletion. " &
                       "Close services.msc / MMC snap-ins on the remote host and retry after a few seconds."
            End If

            If msg.Contains("VSS", StringComparison.OrdinalIgnoreCase) OrElse
               msg.Contains("Win32_ShadowCopy", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Check Volume Shadow Copy service ('sc query vss'), ensure sufficient free space " &
                       "for shadow storage ('vssadmin list shadowstorage'), or retry without /vss."
            End If

            If msg.Contains("NetShareAdd", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Verify the 'Server' service (LanmanServer) is running and no leftover " &
                       "XMftVss_*$ shares remain ('net share')."
            End If

            If msg.Contains("pipe", StringComparison.OrdinalIgnoreCase) OrElse
               msg.Contains("timed out", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Check '\\{host}\ADMIN$\Temp\XMftMirrorAgent.log' and Windows Event Viewer " &
                       "(System / Application) for service startup errors."
            End If

            Return $"Check '{_agentLogPath}' for details."
        End Function

        Public Function ReadRemoteAgentLogTail(host As String) As String
            Try
                Dim uncLog As String = $"\\{host}\ADMIN$\Temp\XMftMirrorAgent.log"
                If File.Exists(uncLog) Then
                    Dim lines = File.ReadAllLines(uncLog, Encoding.UTF8)
                    Return String.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 10)))
                End If
            Catch
            End Try
            Return String.Empty
        End Function

        ''' <summary>
        ''' Server entry point (runs on the remote host with Administrator/SYSTEM privileges):
        ''' accepts a single admin-authenticated pipe connection, reads the local $MFT (optionally
        ''' via a temporary VSS snapshot and read-only share), streams the filtered subtree back,
        ''' and holds any temporary VSS share alive until the client signals completion.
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

            Using pipe As NamedPipeServerStream = NamedPipeServerStreamAcl.Create(
                                                                                  PublicVars.PipeName,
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
                    If magic <> _protocolMagic Then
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

                    If useVss Then
                        vssShare = VolumeShadowCopyService.RemoteVssShare_.Create(driveLetter)
                        shareName = vssShare.ShareName
                        allItems = MftDecode.ReadMft(vssShare.SnapshotDeviceObject)
                    Else
                        allItems = MftDecode.ReadMft(driveLetter.ToString())
                    End If

                    Dim subset = FilterSubtreeWithAncestors(allItems, subFolder)

                    ' Always write shareName (empty when VSS is off) before starting GZipStream.
                    ' Status byte 0 = success, followed by shareName and GZip stream.
                    Using hdrWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                        hdrWriter.Write(CByte(0))
                        hdrWriter.Write(shareName)
                        hdrWriter.Flush()
                    End Using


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
                    Dim details = $"{ex.GetType().Name}: {ex.Message}"
                    WriteAgentLog(details)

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

        Friend ReadOnly _agentLogPath As String = Path.Combine(
                                                               Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                                                               "Temp",
                                                               "XMftMirrorAgent.log")

        Public Sub WriteAgentLog(message As String)
            Try
                Dim line As String = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"
                File.AppendAllText(_agentLogPath, line, Encoding.UTF8)
            Catch
                ' Never let diagnostic logging mask the real agent exception.
            End Try
        End Sub

        ''' <summary>
        ''' Convenience wrapper that performs a single non-VSS remote scan using the exact
        ''' same wire protocol and header handling as OpenRemoteSession.
        ''' </summary>
        Public Function FetchRemoteMft(
                                       serverName As String,
                                       driveLetter As Char,
                                       subFolder As String,
                                       Optional connectTimeoutMs As Integer = 15000
                                       ) As Dictionary(Of ULong, MftDecode.MftItem_)

            Using session As RemoteScanSession_ = OpenRemoteSession(
                                                                    serverName,
                                                                    driveLetter,
                                                                    subFolder,
                                                                    useVss:=False,
                                                                    connectTimeoutMs:=connectTimeoutMs)

                Return session.Items
            End Using
        End Function

        Private Sub WriteMftDictionary(
                                       bw As BinaryWriter,
                                       items As Dictionary(Of ULong, MftDecode.MftItem_)
                                       )
            bw.Write(_protocolMagic)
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

        Private Function ReadMftDictionary(
                                           br As BinaryReader
                                           ) As Dictionary(Of ULong, MftDecode.MftItem_)

            Dim magic As UInteger = br.ReadUInt32()
            If magic <> _protocolMagic Then
                Throw New InvalidDataException($"Invalid server response magic: 0x{magic:X8}")
            End If
            Dim count As Integer = br.ReadInt32()
            Dim result As New Dictionary(Of ULong, MftDecode.MftItem_)(count)

            For i As Integer = 0 To count - 1
                Dim recIndex As ULong = br.ReadUInt64()
                Dim flags As Byte = br.ReadByte()
                Dim size As Long = br.ReadInt64()
                Dim lastWriteTicks As Long = br.ReadInt64()
                Dim linkCount As Integer = br.ReadInt32()
                Dim links As New List(Of MftDecode.MftNameLink_)(linkCount)
                For j As Integer = 0 To linkCount - 1
                    links.Add(New MftDecode.MftNameLink_ With
                              {
                                  .ParentIndex = br.ReadUInt64(),
                                  .NamespaceId = br.ReadByte(),
                                  .IsReparsePoint = br.ReadBoolean(),
                                  .Name = br.ReadString()
                              })
                Next j
                Dim primaryParent As ULong = If(links.Count > 0, links(0).ParentIndex, 0UL)
                Dim primaryName As String = If(links.Count > 0, links(0).Name, String.Empty)
                result(recIndex) = New MftDecode.MftItem_ With
                                   {
                                       .RecordIndex = recIndex,
                                       .ParentIndex = primaryParent,
                                       .Name = primaryName,
                                       .IsDirectory = (flags And 1) <> 0,
                                       .IsReparsePoint = (flags And 2) <> 0,
                                       .HasAttributeList = (flags And 4) <> 0,
                                       .Size = size,
                                       .LastWriteUtcTicks = lastWriteTicks,
                                       .Links = links
                                   }
            Next i

            Return result
        End Function

        '''
        ''' Keeps only items beneath subFolder plus the ancestor folder chain back to
        ''' NTFS_ROOT_FRN (5) so ResolveFolderRecordIndex works identically on the client.
        '''
        Private Function FilterSubtreeWithAncestors(
                                                    allItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                                    subFolder As String
                                                    ) As Dictionary(Of ULong, MftDecode.MftItem_)

            Dim segments As String() = If(subFolder, String.Empty).Split(
                                                                         _separator,
                                                                         StringSplitOptions.RemoveEmptyEntries)
            If segments.Length = 0 Then
                Return allItems
            End If

            ' Build a temporary parent -> child record map for fast subtree traversal.
            Dim childrenByParent As New Dictionary(Of ULong, List(Of ULong))(allItems.Count \ 8)
            For Each item In allItems.Values
                If item.RecordIndex = _NTFS_ROOT_FRN OrElse item.Links Is Nothing Then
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
            Dim currentDirId As ULong = _NTFS_ROOT_FRN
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
