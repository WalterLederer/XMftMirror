Imports System.IO
Imports System.IO.Compression
Imports System.IO.Pipes
Imports System.Security.Principal
Imports System.Text
Imports XMftMirror.MftDecode.LinearMftParser_Module

Namespace MftRemote

    ''' <summary>
    ''' Compact binary protocol over NamedPipeServerStream and NamedPipeClientStream (SMB port 445).
    ''' Transfers live scan progress frames, status/error frames, optional temporary VSS share names,
    ''' and the GZip-compressed subtree plus its ancestor folder chain back to NTFS_ROOT_FRN (5).
    ''' </summary>
    Public Module RemoteMftPipe_Module

        Public Const DefaultPipeName As String = "XMftMirror"

        Friend ReadOnly Property ProtocolMagic As UInteger = &H4D465431UI                          ' ASCII "MFT1"

        ''' <summary>
        ''' Client entry point: connects to \\serverName\pipe\PipeName, sends the scan request
        ''' (driveLetter, subFolder, useVss), forwards any live progress frames (type 2), reads
        ''' the status byte (0 = success, 1 = error) and temporary VSS share name, and
        ''' deserializes the GZip-compressed MFT dictionary.
        ''' </summary>
        Public Function OpenRemoteSession(
                                          serverName As String,
                                          driveLetter As Char,
                                          subFolder As String,
                                          useVss As Boolean,
                                          Optional onProgress As Action(Of Long, Long) = Nothing,
                                          Optional connectTimeoutMs As Integer = 20000,
                                          Optional onDisposeCleanup As Action = Nothing
                                          ) As RemoteScanSession_

            Dim host As String = serverName.Trim().TrimStart("\"c)
            Dim driveUpper As Char = Char.ToUpperInvariant(driveLetter)
            Dim cleanSub As String = If(subFolder, String.Empty).Trim(PublicVars.PathSeparator)

            Dim pipe As New NamedPipeClientStream(
                                                  host,
                                                  PublicVars.AgentRunId,
                                                  PipeDirection.InOut,
                                                  PipeOptions.None,
                                                  TokenImpersonationLevel.Impersonation)

            Try
                pipe.Connect(connectTimeoutMs)

                ' Send fixed request header before switching to response reading.
                Using reqWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                    reqWriter.Write(ProtocolMagic)
                    reqWriter.Write(driveUpper)
                    reqWriter.Write(cleanSub)
                    reqWriter.Write(useVss)
                    reqWriter.Flush()
                End Using

                ' Read zero or more progress frames (type 2) until final status byte 0 or 1 arrives.
                Dim shareName As String = String.Empty
                Using hdrReader As New BinaryReader(pipe, Encoding.UTF8, leaveOpen:=True)
                    While True
                        Dim frameType As Byte = hdrReader.ReadByte()
                        If frameType = 2 Then
                            Dim doneBytes As Long = hdrReader.ReadInt64()
                            Dim totalBytes As Long = hdrReader.ReadInt64()
                            onProgress?.Invoke(doneBytes, totalBytes)

                        ElseIf frameType = 0 Then
                            shareName = hdrReader.ReadString()
                            Exit While

                        Else
                            Dim remoteErrorText As String = hdrReader.ReadString()
                            Dim remoteHResult As Integer = hdrReader.ReadInt32()
                            Dim win32Code As Integer = remoteHResult And &HFFFF
                            Dim hint As String = ConsoleOutput.GetRemoteTroubleshootingHint(
                                                                                            host:=host,
                                                                                            errorText:=remoteErrorText,
                                                                                            win32Code:=win32Code)
                            Throw New InvalidOperationException(
                                                                $"Remote agent on '\\{host}' failed: {remoteErrorText}{Environment.NewLine}{hint}")
                        End If
                    End While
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

        '''
        ''' Convenience wrapper that performs a single non-VSS remote scan using the exact
        ''' same wire protocol and header handling as OpenRemoteSession.
        '''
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
                                                                    onProgress:=Nothing,
                                                                    connectTimeoutMs:=connectTimeoutMs)
                Return session.Items
            End Using
        End Function

        Private Function ReadMftDictionary(
                                           br As BinaryReader
                                           ) As Dictionary(Of ULong, MftDecode.MftItem_)
            Dim magic As UInteger = br.ReadUInt32()
            If magic <> ProtocolMagic Then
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

    End Module

End Namespace
