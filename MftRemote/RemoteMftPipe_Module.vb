Imports System.IO
Imports System.IO.Compression
Imports System.IO.Pipes
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.Text

Namespace MftRemote

    ' schlankes Binär-Protokoll über NamedPipeServerStream und NamedPipeClientStream (XMftMirror).
    ' Es überträgt nur den gefilterten Teilbaum (plus die Ordnerkette bis NTFS_ROOT_FRN = 5,
    ' damit MftTreeDiff.ResolveFolderRecordIndex unverändert funktioniert) komprimiert per GZipStream direkt über SMB-Port 445.

    '
    ' ### Aufruf auf beiden Seiten
    ' 1. **Remote-Modus in `Main` (`XMftMirror.exe --agent`):**
    '   If args.Length = 1 AndAlso String.Equals(args(0), "--agent", StringComparison.OrdinalIgnoreCase) Then
    '       RemoteMftPipe.ServeSingleRequest()
    '       Return 0
    '    End If

    ' 2. Client-Abruf für \\hase\C$\__Daten:vbnet
    ' Dim srcItems = RemoteMftPipe.FetchRemoteMft("hase", "C"c, "__Daten")
    '    ' srcCopyRoot für CopyAndVerify bleibt direkt "\\hase\C$\__Daten"

    Public Module RemoteMftPipe_Module

        Public Const DefaultPipeName As String = "XMftMirror"

        Private Const _protocolMagic As UInteger = &H4D465431UI                                    ' "MFT1"
        Private Const _NTFS_ROOT_FRN As ULong = 5UL
        Private ReadOnly _separator As Char() = New Char() {"\"c, "/"c}

        ''' <summary>
        ''' Server-Seite (läuft auf dem Remote-PC, z. B. "hase", mit Admin-/SYSTEM-Rechten):
        ''' Wartet auf genau eine Anfrage, liest die lokale $MFT und streamt den Teilbaum
        ''' inkl. aller Vorfahren-Ordner GZip-komprimiert über die Named Pipe zurück.
        ''' </summary>
        Public Sub ServeSingleRequest(Optional pipeName As String = DefaultPipeName)
            Dim pipeSecurity As New PipeSecurity
            pipeSecurity.AddAccessRule(New PipeAccessRule(
                                                          New SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, Nothing),
                                                          PipeAccessRights.FullControl,
                                                          AccessControlType.Allow))
            pipeSecurity.AddAccessRule(New PipeAccessRule(
                                                          New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing),
                                                          PipeAccessRights.FullControl,
                                                          AccessControlType.Allow))

            Using pipe As NamedPipeServerStream = NamedPipeServerStreamAcl.Create(
                                                                                  pipeName,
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
                Using reqReader As New BinaryReader(pipe, Encoding.UTF8, leaveOpen:=True)
                    Dim magic As UInteger = reqReader.ReadUInt32()
                    If magic <> _protocolMagic Then
                        Throw New InvalidDataException($"Ungültiges Protokoll-Magic: 0x{magic:X8}")
                    End If

                    driveLetter = reqReader.ReadChar()
                    subFolder = reqReader.ReadString()
                End Using

                Dim allItems = MftDecode.ReadMft(driveLetter.ToString)
                Dim subset = FilterSubtreeWithAncestors(allItems, subFolder)

                Using gzip As New GZipStream(pipe, CompressionLevel.Fastest, leaveOpen:=True)
                    Using bw As New BinaryWriter(gzip, Encoding.UTF8, leaveOpen:=True)
                        WriteMftDictionary(bw, subset)
                    End Using
                End Using

                pipe.Flush()
                pipe.WaitForPipeDrain()
            End Using
        End Sub

        ''' <summary>
        ''' Client-Seite (läuft auf dem Backup-PC):
        ''' Verbindet sich mit \\{serverName}\pipe\{pipeName}, fordert (driveLetter, subFolder) an
        ''' und liefert ein direkt mit MftTreeDiff.CompareSubtrees kompatibles Dictionary zurück.
        ''' </summary>
        Public Function FetchRemoteMft(
                                       serverName As String,
                                       driveLetter As Char,
                                       subFolder As String,
                                       Optional pipeName As String = DefaultPipeName,
                                       Optional connectTimeoutMs As Integer = 15000) As Dictionary(Of ULong, MftDecode.MftItem_)

            Using pipe As New NamedPipeClientStream(
                                                    serverName,
                                                    pipeName,
                                                    PipeDirection.InOut,
                                                    PipeOptions.None,
                                                    TokenImpersonationLevel.Impersonation)

                pipe.Connect(connectTimeoutMs)

                Using reqWriter As New BinaryWriter(pipe, Encoding.UTF8, leaveOpen:=True)
                    reqWriter.Write(_protocolMagic)
                    reqWriter.Write(Char.ToUpperInvariant(driveLetter))
                    reqWriter.Write(If(subFolder, String.Empty).Trim("\"c, "/"c))
                    reqWriter.Flush()
                End Using

                Using gzip As New GZipStream(pipe, CompressionMode.Decompress, leaveOpen:=True)
                    Using br As New BinaryReader(gzip, Encoding.UTF8, leaveOpen:=True)
                        Return ReadMftDictionary(br)
                    End Using
                End Using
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

        Private Function ReadMftDictionary(br As BinaryReader) As Dictionary(Of ULong, MftDecode.MftItem_)
            Dim magic As UInteger = br.ReadUInt32()
            If magic <> _protocolMagic Then
                Throw New InvalidDataException($"Ungültige Server-Antwort (Magic: 0x{magic:X8})")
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

        ''' <summary>
        ''' Behält nur Einträge unterhalb von subFolder sowie den Ordnerpfad bis NTFS_ROOT_FRN (5),
        ''' damit ResolveFolderRecordIndex auf dem Client ohne Änderung funktioniert.
        ''' </summary>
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

            Dim selected As New Dictionary(Of ULong, MftDecode.MftItem_)
            Dim currentDirId As ULong = _NTFS_ROOT_FRN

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

            ' Gesamten Teilbaum ab currentDirId per Stack einsammeln (ohne in Reparse Points abzusteigen)
            Dim pending As New Stack(Of ULong)
            pending.Push(currentDirId)

            While pending.Count > 0
                Dim dirId As ULong = pending.Pop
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
