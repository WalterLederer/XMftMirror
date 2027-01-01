Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.InteropServices
Imports Microsoft.Win32.SafeHandles

Namespace MftDecode

    ''' <summary>
    ''' Reads an NTFS volume's Master File Table ($MFT) sequentially in large sector-aligned
    ''' chunks, applies Update Sequence Array (USA) fixups, resolves extension records, and
    ''' collects all non-DOS hardlink names per base record.
    ''' </summary>
    Public Module MftParser_Module

        Private Const GENERIC_READ As UInteger = &H80000000UI
        Private Const FILE_SHARE_READ As UInteger = &H1UI
        Private Const FILE_SHARE_WRITE As UInteger = &H2UI
        Private Const OPEN_EXISTING As UInteger = 3UI
        Private Const FSCTL_GET_NTFS_VOLUME_DATA As UInteger = &H90064UI

        Friend Const ATTR_DATA As UInteger = &H80UI
        Friend Const ATTR_END As UInteger = &HFFFFFFFFUI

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

        Friend NotInheritable Class ExtensionPatch_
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
                                    hTemplateFile As IntPtr
                                    ) As SafeFileHandle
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
                                         lpOverlapped As IntPtr
                                         ) As Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Function SetFilePointerEx(
                                          hFile As SafeFileHandle,
                                          liDistanceToMove As Long,
                                          ByRef lpNewFilePointer As Long,
                                          dwMoveMethod As UInteger
                                          ) As Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Function ReadFile(
                                  hFile As SafeFileHandle,
                                  lpBuffer As Byte(),
                                  nNumberOfBytesToRead As UInteger,
                                  ByRef lpNumberOfBytesRead As UInteger,
                                  lpOverlapped As IntPtr
                                  ) As Boolean
        End Function

        ''' <summary>
        ''' Reads the entire $MFT (including extension records with StartingVCN = 0 and all
        ''' hardlinks). Accepts drive letters ("M", "M:") or raw volume/snapshot device paths
        ''' ("\\.\M:", "\\?\GLOBALROOT\...").
        ''' </summary>
        Public Function ReadMft(
                                volumeOrDrive As String,
                                Optional onProgress As Action(Of Long, Long) = Nothing
                                ) As Dictionary(Of ULong, MftItem_)

            Dim chunkSizeBytes As Integer = 4 * 1024 * 1024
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
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open volume '{volumePath}'.")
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
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), "FSCTL_GET_NTFS_VOLUME_DATA failed.")
                End If

                Dim bytesPerSector As Integer = CInt(volData.BytesPerSector)
                Dim bytesPerCluster As Long = CLng(volData.BytesPerCluster)
                Dim recordSize As Integer = CInt(volData.BytesPerFileRecordSegment)

                Dim align As Integer = Math.Max(recordSize, CInt(bytesPerCluster))
                Dim alignedChunk As Integer = Math.Max(align, (chunkSizeBytes \ align) * align)

                ' Read record 0 ($MFT itself) to decode all physical extents (data runs) of the table.
                Dim mft0(recordSize - 1) As Byte
                ReadExactAt(handle, volData.MftStartLcn * bytesPerCluster, mft0, recordSize)
                If Not ApplyFixup(mft0, 0, recordSize, bytesPerSector) Then
                    Throw New InvalidDataException("USA fixup validation failed in $MFT record 0.")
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
                        ' Skip sparse extents while preserving exact record numbering.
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

                        If onProgress IsNot Nothing Then
                            Dim doneBytes As Long = (volData.MftValidDataLength - remainingValidBytes) + runOffset
                            onProgress.Invoke(doneBytes, volData.MftValidDataLength)
                        End If
                    End While

                    remainingValidBytes -= runBytes
                Next run

                ' set 100% progress status
                If onProgress IsNot Nothing AndAlso volData.MftValidDataLength > 0L Then
                    onProgress.Invoke(volData.MftValidDataLength, volData.MftValidDataLength)
                End If

            End Using

            ' Merge extension records (non-resident $DATA with StartingVCN = 0 and extra hardlinks)
            ' back into their owning base records regardless of record order on disk.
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
            ' Populate primary fields and fallback sizes, dropping records without usable links.
            Dim toRemove As New List(Of ULong)()
            For Each item As MftItem_ In items.Values
                If item.Links.Count = 0 Then
                    toRemove.Add(item.RecordIndex)
                    Continue For
                End If
                Dim primary As MftNameLink_ = item.Links(0)
                item.ParentIndex = primary.ParentIndex
                item.Name = primary.Name
                item.IsReparsePoint = item.IsReparsePoint OrElse primary.IsReparsePoint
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

        '''
        ''' Inserts a hardlink entry or replaces an existing POSIX entry with a preferred
        ''' Win32 (1) or Win32+DOS (3) namespace entry sharing the same parent and name.
        '''
        Friend Sub AddOrUpdateLink(target As List(Of MftNameLink_), candidate As MftNameLink_)
            For i As Integer = 0 To target.Count - 1
                Dim existing As MftNameLink_ = target(i)
                If existing.ParentIndex = candidate.ParentIndex AndAlso
                String.Equals(existing.Name, candidate.Name, StringComparison.OrdinalIgnoreCase) Then
                    If (candidate.NamespaceId = 1 OrElse candidate.NamespaceId = 3) AndAlso
                    existing.NamespaceId <> 1 AndAlso existing.NamespaceId <> 3 Then
                        target(i) = candidate
                    End If
                    Return
                End If
            Next i
            target.Add(candidate)
        End Sub

        '''
        ''' Validates the Update Sequence Number (USN) at the end of every sector inside an
        ''' $MFT record and restores the original two-byte sector tails from the USA table.
        '''
        Friend Function ApplyFixup(buf As Byte(), baseOffset As Integer, recordSize As Integer, bytesPerSector As Integer) As Boolean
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

        '''
        ''' Decodes the NTFS data-run list of the unnamed $DATA attribute inside record 0
        ''' to locate all physical cluster extents of the $MFT.
        '''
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
                            ' Sign-extend signed two's-complement relative LCN offset.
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
                Throw New Win32Exception(Marshal.GetLastWin32Error(), $"SetFilePointerEx failed at offset {byteOffset}.")
            End If
            Dim bytesRead As UInteger = 0UI
            If Not ReadFile(handle, buffer, CUInt(byteCount), bytesRead, IntPtr.Zero) Then
                Throw New Win32Exception(Marshal.GetLastWin32Error(), $"ReadFile failed at offset {byteOffset}.")
            End If
        End Sub

    End Module

End Namespace
