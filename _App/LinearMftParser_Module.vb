Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Text
Imports Microsoft.Win32.SafeHandles

Public Module LinearMftParser_Module

    Private Const GENERIC_READ As UInteger = &H80000000UI
    Private Const FILE_SHARE_READ As UInteger = &H1UI
    Private Const FILE_SHARE_WRITE As UInteger = &H2UI
    Private Const OPEN_EXISTING As UInteger = 3UI
    Private Const FSCTL_GET_NTFS_VOLUME_DATA As UInteger = &H90064UI

    Private Const ATTR_STANDARD_INFO As UInteger = &H10UI
    Private Const ATTR_ATTRIBUTE_LIST As UInteger = &H20UI
    Private Const ATTR_FILE_NAME As UInteger = &H30UI
    Private Const ATTR_DATA As UInteger = &H80UI
    Private Const ATTR_END As UInteger = &HFFFFFFFFUI

    Private Const FILE_RECORD_IN_USE As UShort = &H1US
    Private Const FILE_RECORD_IS_DIR As UShort = &H2US
    Private Const FILE_ATTRIBUTE_REPARSE_POINT As UInteger = &H400UI
    Private Const NTFS_ROOT_FRN As ULong = 5UL

    <StructLayout(LayoutKind.Sequential)>
    Private Structure NTFS_VOLUME_DATA_BUFFER_
        Public VolumeSerialNumber As Long
        Public NumberSectors As Long
        Public TotalClusters As Long
        Public FreeClusters As Long
        Public TotalReserved As Long
        Public BytesPerSector As UInteger
        Public BytesPerCluster As UInteger
        Public BytesPerFileRecordSegment As UInteger
        Public ClustersPerFileRecordSegment As UInteger
        Public MftValidDataLength As Long
        Public MftStartLcn As Long
        Public Mft2StartLcn As Long
        Public MftZoneStart As Long
        Public MftZoneEnd As Long
    End Structure

    Private Structure DataRun_
        Public Lcn As Long
        Public ClusterCount As Long
    End Structure

    Public Structure MftNameLink_
        Public ParentIndex As ULong
        Public Name As String
        Public NamespaceId As Byte
        Public FileNameRealSize As Long
        Public IsReparsePoint As Boolean
    End Structure

    Public NotInheritable Class MftItem_
        Public Property RecordIndex As ULong
        Public Property ParentIndex As ULong
        Public Property Name As String
        Public Property IsDirectory As Boolean
        Public Property IsReparsePoint As Boolean
        Public Property Size As Long
        Public Property LastWriteUtcTicks As Long
        Public Property HasAttributeList As Boolean
        Public Property Links As List(Of MftNameLink_)

    End Class

    Private NotInheritable Class ExtensionPatch_
        Public DataStreamSize As Long = -1L
        Public LastWriteUtcTicks As Long = 0L
        Public Links As New List(Of MftNameLink_)()

    End Class

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
    Private Function CreateFile(
                                lpFileName As String,
                                dwDesiredAccess As UInteger,
                                dwShareMode As UInteger,
                                lpSecurityAttributes As IntPtr,
                                dwCreationDisposition As UInteger,
                                dwFlagsAndAttributes As UInteger,
                                hTemplateFile As IntPtr) As SafeFileHandle
    End Function

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function DeviceIoControl(
                                     hDevice As SafeFileHandle,
                                     dwIoControlCode As UInteger,
                                     lpInBuffer As IntPtr,
                                     nInBufferSize As Integer,
                                     ByRef lpOutBuffer As NTFS_VOLUME_DATA_BUFFER_,
                                     nOutBufferSize As Integer,
                                     ByRef lpBytesReturned As UInteger,
                                     lpOverlapped As IntPtr) As Boolean
    End Function

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function SetFilePointerEx(
                                      hFile As SafeFileHandle,
                                      liDistanceToMove As Long,
                                      ByRef lpNewFilePointer As Long,
                                      dwMoveMethod As UInteger) As Boolean
    End Function

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function ReadFile(
                              hFile As SafeFileHandle,
                              lpBuffer As Byte(),
                              nNumberOfBytesToRead As UInteger,
                              ByRef lpNumberOfBytesRead As UInteger,
                              lpOverlapped As IntPtr) As Boolean
    End Function

    ''' <summary>
    ''' Liest die komplette $MFT (inkl. Extension-Records mit StartingVCN = 0 und aller Hardlinks).
    ''' Akzeptiert Laufwerksbuchstaben ("M") oder Volume-/Snapshot-Gerätepfade ("\\.\M:", "\\?\GLOBALROOT\...").
    ''' </summary>
    Public Function ReadMft(volumeOrDrive As String, Optional chunkSizeBytes As Integer = 4 * 1024 * 1024) As Dictionary(Of ULong, MftItem_)
        Dim trimmed As String = volumeOrDrive.Trim().TrimEnd("\"c)
        Dim volumePath As String = If(
                                      trimmed.Length = 1 OrElse (trimmed.Length = 2 AndAlso trimmed(1) = ":"c),
                                      $"\\.\{Char.ToUpperInvariant(trimmed(0))}:",
                                      trimmed)

        Dim items As New Dictionary(Of ULong, MftItem_)()
        Dim extensions As New Dictionary(Of ULong, ExtensionPatch_)()
        Dim fallbackSizes As New Dictionary(Of ULong, Long)()

        Using handle As SafeFileHandle = CreateFile(
                                                    volumePath,
                                                    GENERIC_READ,
                                                    FILE_SHARE_READ Or FILE_SHARE_WRITE,
                                                    IntPtr.Zero,
                                                    OPEN_EXISTING,
                                                    0UI,
                                                    IntPtr.Zero)

            If handle.IsInvalid Then
                Throw New Win32Exception(Marshal.GetLastWin32Error(), $"Konnte Volume '{volumePath}' nicht öffnen.")
            End If

            Dim volData As NTFS_VOLUME_DATA_BUFFER_
            Dim returned As UInteger = 0UI
            If Not DeviceIoControl(
                                   handle,
                                   FSCTL_GET_NTFS_VOLUME_DATA,
                                   IntPtr.Zero,
                                   0,
                                   volData,
                                   Marshal.SizeOf(Of NTFS_VOLUME_DATA_BUFFER_)(),
                                   returned,
                                   IntPtr.Zero) Then
                Throw New Win32Exception(Marshal.GetLastWin32Error(), "FSCTL_GET_NTFS_VOLUME_DATA fehlgeschlagen.")
            End If

            Dim bytesPerSector As Integer = CInt(volData.BytesPerSector)
            Dim bytesPerCluster As Long = CLng(volData.BytesPerCluster)
            Dim recordSize As Integer = CInt(volData.BytesPerFileRecordSegment)

            Dim align As Integer = Math.Max(recordSize, CInt(bytesPerCluster))
            Dim alignedChunk As Integer = Math.Max(align, (chunkSizeBytes \ align) * align)

            Dim mft0(recordSize - 1) As Byte
            ReadExactAt(handle, volData.MftStartLcn * bytesPerCluster, mft0, recordSize)
            If Not ApplyFixup(mft0, 0, recordSize, bytesPerSector) Then
                Throw New InvalidDataException("Fixup-Fehler in $MFT Record 0.")
            End If

            Dim mftRuns As List(Of DataRun_) = ExtractMftSelfDataRuns(mft0, recordSize)
            If mftRuns.Count = 0 Then
                Dim fallbackClusters As Long = (volData.MftValidDataLength + bytesPerCluster - 1L) \ bytesPerCluster
                mftRuns.Add(New DataRun_ With {.Lcn = volData.MftStartLcn, .ClusterCount = fallbackClusters})
            End If

            Dim buffer(alignedChunk - 1) As Byte
            Dim remainingValidBytes As Long = volData.MftValidDataLength
            Dim currentRecordIndex As ULong = 0UL

            For Each run In mftRuns
                If remainingValidBytes <= 0L Then
                    Exit For
                End If

                Dim runBytes As Long = Math.Min(run.ClusterCount * bytesPerCluster, remainingValidBytes)
                If run.Lcn < 0L Then
                    currentRecordIndex += CULng(runBytes \ recordSize)
                    remainingValidBytes -= runBytes
                    Continue For
                End If

                Dim diskOffset As Long = run.Lcn * bytesPerCluster
                Dim runOffset As Long = 0L

                While runOffset < runBytes
                    Dim toRead As Integer = CInt(Math.Min(CLng(alignedChunk), runBytes - runOffset))
                    Dim alignedToRead As Integer = ((toRead + bytesPerSector - 1) \ bytesPerSector) * bytesPerSector
                    If alignedToRead > buffer.Length Then
                        alignedToRead = buffer.Length
                    End If

                    ReadExactAt(handle, diskOffset + runOffset, buffer, alignedToRead)

                    Dim usable As Integer = (toRead \ recordSize) * recordSize
                    Dim pos As Integer = 0
                    While pos < usable
                        ParseRecordInto(buffer, pos, recordSize, bytesPerSector, currentRecordIndex, items, extensions, fallbackSizes)
                        currentRecordIndex += 1UL
                        pos += recordSize
                    End While

                    runOffset += usable
                End While

                remainingValidBytes -= runBytes
            Next run
        End Using

        ' Extension-Records (z. B. ausgelagertes $DATA bei StartingVCN = 0 oder weitere Hardlinks) in Basis-Records mergen
        For Each kvp In extensions
            Dim baseItem As MftItem_ = Nothing
            If Not items.TryGetValue(kvp.Key, baseItem) Then
                Continue For
            End If

            Dim patch As ExtensionPatch_ = kvp.Value
            If Not baseItem.IsDirectory AndAlso patch.DataStreamSize >= 0L Then
                baseItem.Size = patch.DataStreamSize
            End If

            If patch.LastWriteUtcTicks > 0L AndAlso baseItem.LastWriteUtcTicks = 0L Then
                baseItem.LastWriteUtcTicks = patch.LastWriteUtcTicks
            End If

            For Each link As MftNameLink_ In patch.Links
                AddOrUpdateLink(baseItem.Links, link)
            Next link
        Next kvp

        ' Basis-Felder (ParentIndex, Name, IsReparsePoint) und Fallback-Größe synchronisieren
        Dim toRemove As New List(Of ULong)()
        For Each item As MftItem_ In items.Values
            If item.Links.Count = 0 Then
                toRemove.Add(item.RecordIndex)
                Continue For
            End If

            Dim primary As MftNameLink_ = item.Links(0)
            item.ParentIndex = primary.ParentIndex
            item.Name = primary.Name
            item.IsReparsePoint = primary.IsReparsePoint
            If Not item.IsDirectory AndAlso item.Size < 0L Then
                Dim fbSize As Long = 0L
                fallbackSizes.TryGetValue(item.RecordIndex, fbSize)
                item.Size = fbSize
            End If
        Next item
        For Each deadId As ULong In toRemove
            items.Remove(deadId)
        Next deadId
        Return items
    End Function

    Private Sub ParseRecordInto(
                                buf As Byte(),
                                baseOffset As Integer,
                                recordSize As Integer,
                                bytesPerSector As Integer,
                                recordIndex As ULong,
                                items As Dictionary(Of ULong, MftItem_),
                                extensions As Dictionary(Of ULong, ExtensionPatch_),
                                fallbackSizes As Dictionary(Of ULong, Long))
        ' Signatur "FILE" = 0x46 0x49 0x4C 0x45
        If buf(baseOffset) <> &H46 OrElse buf(baseOffset + 1) <> &H49 OrElse
        buf(baseOffset + 2) <> &H4C OrElse buf(baseOffset + 3) <> &H45 Then
            Return
        End If
        Dim flags As UShort = BitConverter.ToUInt16(buf, baseOffset + &H16)
        If (flags And FILE_RECORD_IN_USE) = 0US Then
            Return
        End If
        If Not ApplyFixup(buf, baseOffset, recordSize, bytesPerSector) Then
            Return
        End If
        Dim baseFileRef As ULong = BitConverter.ToUInt64(buf, baseOffset + &H20) And &HFFFFFFFFFFFFUL
        Dim attrOffset As Integer = BitConverter.ToUInt16(buf, baseOffset + &H14)
        Dim bytesUsed As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + &H18))
        Dim limit As Integer = Math.Min(recordSize, bytesUsed)
        Dim lastWriteTicks As Long = 0L
        Dim links As New List(Of MftNameLink_)(2)
        Dim dataStreamSize As Long = -1L
        Dim hasAttrList As Boolean = False
        While attrOffset + 8 <= limit
            Dim attrType As UInteger = BitConverter.ToUInt32(buf, baseOffset + attrOffset)
            If attrType = ATTR_END Then
                Exit While
            End If
            Dim attrLen As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 4))
            If attrLen <= 0 OrElse attrOffset + attrLen > limit Then
                Exit While
            End If
            Dim nonResident As Byte = buf(baseOffset + attrOffset + 8)
            Dim nameLen As Byte = buf(baseOffset + attrOffset + 9)
            Select Case attrType

                Case ATTR_STANDARD_INFO
                    If nonResident = 0 AndAlso attrLen >= 24 Then
                        Dim valLen As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 16))
                        Dim valOff As Integer = BitConverter.ToUInt16(buf, baseOffset + attrOffset + 20)
                        If valLen >= 16 AndAlso attrOffset + valOff + 16 <= limit Then
                            Dim ft As Long = BitConverter.ToInt64(buf, baseOffset + attrOffset + valOff + 8)
                            If ft > 0L Then
                                lastWriteTicks = DateTime.FromFileTimeUtc(ft).Ticks
                            End If
                        End If
                    End If

                Case ATTR_ATTRIBUTE_LIST
                    hasAttrList = True

                Case ATTR_FILE_NAME
                    If nonResident = 0 AndAlso attrLen >= 24 Then
                        Dim valLen As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 16))
                        Dim valOff As Integer = BitConverter.ToUInt16(buf, baseOffset + attrOffset + 20)
                        Dim fnStart As Integer = baseOffset + attrOffset + valOff
                        If valLen >= 66 AndAlso attrOffset + valOff + 66 <= limit Then
                            Dim fnNamespace As Byte = buf(fnStart + 65)
                            Dim fnChars As Integer = buf(fnStart + 64)
                            Dim fnBytes As Integer = fnChars * 2
                            ' ' Namespace  = reiner DOS-8.3-Kurzname -> überspringen, alle Hardlinks behalten
                            If fnNamespace <> 2 AndAlso attrOffset + valOff + 66 + fnBytes <= limit Then
                                Dim fnAttrs As UInteger = BitConverter.ToUInt32(buf, fnStart + 56)
                                Dim link As New MftNameLink_ With
                                    {
                                        .ParentIndex = BitConverter.ToUInt64(buf, fnStart) And &HFFFFFFFFFFFFUL,
                                        .FileNameRealSize = BitConverter.ToInt64(buf, fnStart + 48),
                                        .NamespaceId = fnNamespace,
                                        .IsReparsePoint = (fnAttrs And FILE_ATTRIBUTE_REPARSE_POINT) <> 0UI,
                                        .Name = Encoding.Unicode.GetString(buf, fnStart + 66, fnBytes)
                                    }
                                AddOrUpdateLink(links, link)
                            End If
                        End If
                    End If

                Case ATTR_DATA
                    ' Nur unbenannter Standard-Datenstrom (nameLen = 0)
                    If nameLen = 0 Then
                        If nonResident = 0 AndAlso attrLen >= 20 Then
                            dataStreamSize = CLng(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 16))
                        ElseIf nonResident <> 0 AndAlso attrLen >= 56 Then
                            ' Offset +0x10 (16) = StartingVCN; nur Extent mit StartingVCN = 0 trägt die gültige RealSize (+0x30)
                            Dim startingVcn As Long = BitConverter.ToInt64(buf, baseOffset + attrOffset + 16)
                            If startingVcn = 0L Then
                                dataStreamSize = BitConverter.ToInt64(buf, baseOffset + attrOffset + 48)
                            End If
                        End If
                    End If
            End Select
            attrOffset += attrLen
        End While

        ' Extension-Record -> in Patch-Tabelle für baseFileRef ablegen
        If baseFileRef <> 0UL Then
            Dim patch As ExtensionPatch_ = Nothing
            If Not extensions.TryGetValue(baseFileRef, patch) Then
                patch = New ExtensionPatch_()
                extensions(baseFileRef) = patch
            End If
            If dataStreamSize >= 0L Then
                patch.DataStreamSize = dataStreamSize
            End If
            If lastWriteTicks > 0L AndAlso patch.LastWriteUtcTicks = 0L Then
                patch.LastWriteUtcTicks = lastWriteTicks
            End If
            For Each link As MftNameLink_ In links
                AddOrUpdateLink(patch.Links, link)
            Next link
            Return
        End If

        Dim isDir As Boolean = (flags And FILE_RECORD_IS_DIR) <> 0US
        If links.Count > 0 AndAlso links(0).FileNameRealSize > 0L Then
            fallbackSizes(recordIndex) = links(0).FileNameRealSize
        End If
        items(recordIndex) = New MftItem_ With
                             {
                                 .RecordIndex = recordIndex,
                                 .IsDirectory = isDir,
                                 .Size = If(isDir, 0L, dataStreamSize),
                                 .LastWriteUtcTicks = lastWriteTicks,
                                 .HasAttributeList = hasAttrList,
                                 .Links = links
                             }
    End Sub

    Private Sub AddOrUpdateLink(target As List(Of MftNameLink_), candidate As MftNameLink_)
        For i As Integer = 0 To target.Count - 1
            Dim existing As MftNameLink_ = target(i)
            If existing.ParentIndex = candidate.ParentIndex AndAlso
            String.Equals(existing.Name, candidate.Name, StringComparison.OrdinalIgnoreCase) Then
                ' Win32 (1) oder Win32+DOS (3) gegenüber POSIX (0) bevorzugen
                If (candidate.NamespaceId = 1 OrElse candidate.NamespaceId = 3) AndAlso
                existing.NamespaceId <> 1 AndAlso existing.NamespaceId <> 3 Then
                    target(i) = candidate
                End If
                Return
            End If
        Next i
        target.Add(candidate)
    End Sub

    Private Function ApplyFixup(buf As Byte(), baseOffset As Integer, recordSize As Integer, bytesPerSector As Integer) As Boolean
        Dim usaOffset As Integer = BitConverter.ToUInt16(buf, baseOffset + 4)
        Dim usaCount As Integer = BitConverter.ToUInt16(buf, baseOffset + 6)
        If usaCount < 2 OrElse usaOffset + usaCount * 2 > recordSize Then
            Return False
        End If
        Dim usn As UShort = BitConverter.ToUInt16(buf, baseOffset + usaOffset)
        Dim sectorCount As Integer = usaCount - 1
        For i As Integer = 1 To sectorCount
            Dim sectorEnd As Integer = baseOffset + (i * bytesPerSector) - 2
            If sectorEnd + 2 > baseOffset + recordSize Then
                Return False
            End If
            If BitConverter.ToUInt16(buf, sectorEnd) <> usn Then
                Return False
            End If
            Dim origOffset As Integer = baseOffset + usaOffset + (i * 2)
            buf(sectorEnd) = buf(origOffset)
            buf(sectorEnd + 1) = buf(origOffset + 1)
        Next i
        Return True
    End Function

    Private Function ExtractMftSelfDataRuns(mft0 As Byte(), recordSize As Integer) As List(Of DataRun_)
        Dim runs As New List(Of DataRun_)()
        Dim attrOffset As Integer = BitConverter.ToUInt16(mft0, &H14)
        While attrOffset + 8 <= recordSize
            Dim attrType As UInteger = BitConverter.ToUInt32(mft0, attrOffset)
            If attrType = ATTR_END Then
                Exit While
            End If
            Dim attrLen As Integer = CInt(BitConverter.ToUInt32(mft0, attrOffset + 4))
            If attrLen <= 0 OrElse attrOffset + attrLen > recordSize Then
                Exit While
            End If
            Dim nonResident As Byte = mft0(attrOffset + 8)
            Dim nameLen As Byte = mft0(attrOffset + 9)
            If attrType = ATTR_DATA AndAlso nameLen = 0 AndAlso nonResident <> 0 AndAlso attrLen >= 34 Then
                Dim runListOffset As Integer = BitConverter.ToUInt16(mft0, attrOffset + 32)
                Dim p As Integer = attrOffset + runListOffset
                Dim endPos As Integer = attrOffset + attrLen
                Dim currentLcn As Long = 0L
                While p < endPos
                    Dim header As Byte = mft0(p)
                    If header = 0 Then
                        Exit While
                    End If
                    p += 1
                    Dim lenBytes As Integer = header And &HF
                    Dim offBytes As Integer = (header >> 4) And &HF
                    If lenBytes = 0 OrElse p + lenBytes + offBytes > endPos Then
                        Exit While
                    End If
                    Dim clusterCount As Long = 0L
                    For i As Integer = 0 To lenBytes - 1
                        clusterCount = clusterCount Or (CLng(mft0(p + i)) << (8 * i))
                    Next i
                    p += lenBytes
                    If offBytes = 0 Then
                        runs.Add(New DataRun_ With {.Lcn = -1L, .ClusterCount = clusterCount})
                    Else
                        Dim delta As Long = 0L
                        For i As Integer = 0 To offBytes - 1
                            delta = delta Or (CLng(mft0(p + i)) << (8 * i))
                        Next i
                        If (mft0(p + offBytes - 1) And &H80) <> 0 Then
                            For i As Integer = offBytes To 7
                                delta = delta Or (&HFFL << (8 * i))
                            Next i
                        End If
                        p += offBytes
                        currentLcn += delta
                        runs.Add(New DataRun_ With {.Lcn = currentLcn, .ClusterCount = clusterCount})
                    End If
                End While
                Exit While
            End If
            attrOffset += attrLen
        End While

        Return runs
    End Function

    Private Sub ReadExactAt(handle As SafeFileHandle, byteOffset As Long, buffer As Byte(), byteCount As Integer)
        Dim newPos As Long = 0L
        If Not SetFilePointerEx(handle, byteOffset, newPos, 0UI) Then
            Throw New Win32Exception(Marshal.GetLastWin32Error(), $"SetFilePointerEx auf Offset {byteOffset} fehlgeschlagen.")
        End If
        Dim bytesRead As UInteger = 0UI
        If Not ReadFile(handle, buffer, CUInt(byteCount), bytesRead, IntPtr.Zero) Then
            Throw New Win32Exception(Marshal.GetLastWin32Error(), $"ReadFile bei Offset {byteOffset} fehlgeschlagen.")
        End If
    End Sub

End Module
