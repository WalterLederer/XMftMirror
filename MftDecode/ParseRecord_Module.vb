Imports System.Text

Namespace MftDecode

    ''' <summary>
    ''' Parses individual NTFS $MFT file record segments into base items and extension
    ''' patches, extracting timestamps, hardlink names, unnamed data stream sizes, and
    ''' junction/symlink reparse tags.
    ''' </summary>
    Friend Module ParseRecord_Module

        Private Const ATTR_STANDARD_INFO As UInteger = &H10UI
        Private Const ATTR_ATTRIBUTE_LIST As UInteger = &H20UI
        Private Const ATTR_FILE_NAME As UInteger = &H30UI
        Private Const ATTR_REPARSE_POINT As UInteger = &HC0UI

        Private Const IO_REPARSE_TAG_MOUNT_POINT As UInteger = &HA0000003UI
        Private Const IO_REPARSE_TAG_SYMLINK As UInteger = &HA000000CUI

        Private Const FILE_RECORD_IN_USE As UShort = &H1US
        Private Const FILE_RECORD_IS_DIR As UShort = &H2US

        ''' <summary>
        ''' Decodes one fixup-validated $MFT record segment at baseOffset and inserts either
        ''' a base MftItem_ entry or an ExtensionPatch_ merged after the linear scan finishes.
        ''' </summary>
        Friend Sub ParseRecordInto(
                                   buf As Byte(),
                                   baseOffset As Integer,
                                   recordSize As Integer,
                                   bytesPerSector As Integer,
                                   recordIndex As ULong,
                                   items As Dictionary(Of ULong, MftItem_),
                                   extensions As Dictionary(Of ULong, ExtensionPatch_),
                                   fallbackSizes As Dictionary(Of ULong, Long)
                                   )
            ' Verify the 4-byte ASCII "FILE" record signature (0x46 0x49 0x4C 0x45).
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

            ' Low 48 bits hold the base record index (non-zero for extension records).
            Dim baseFileRef As ULong = BitConverter.ToUInt64(buf, baseOffset + &H20) And &HFFFFFFFFFFFFUL
            Dim attrOffset As Integer = BitConverter.ToUInt16(buf, baseOffset + &H14)
            Dim bytesUsed As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + &H18))
            Dim limit As Integer = Math.Min(recordSize, bytesUsed)

            Dim lastWriteTicks As Long = 0L
            Dim links As New List(Of MftNameLink_)(2)
            Dim dataStreamSize As Long = -1L
            Dim hasAttrList As Boolean = False
            Dim isReparsePoint As Boolean = False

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
                                ' Offset +0x08 in $STANDARD_INFORMATION is LastModificationTime (UTC FILETIME).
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

                                ' Skip DOS-only 8.3 short names (namespace 2) while preserving all hardlinks.
                                If fnNamespace <> 2 AndAlso attrOffset + valOff + 66 + fnBytes <= limit Then
                                    Dim link As New MftNameLink_ With
                                        {
                                            .ParentIndex = BitConverter.ToUInt64(buf, fnStart) And &HFFFFFFFFFFFFUL,
                                            .FileNameRealSize = BitConverter.ToInt64(buf, fnStart + 48),
                                            .NamespaceId = fnNamespace,
                                            .Name = Encoding.Unicode.GetString(buf, fnStart + 66, fnBytes)
                                        }
                                    AddOrUpdateLink(links, link)
                                End If
                            End If
                        End If

                    Case ATTR_DATA
                        ' Inspect only the unnamed default data stream (ignore Alternate Data Streams).
                        If nameLen = 0 Then
                            If nonResident = 0 AndAlso attrLen >= 20 Then
                                dataStreamSize = CLng(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 16))
                            ElseIf nonResident <> 0 AndAlso attrLen >= 56 Then
                                ' Offset +0x10 is StartingVCN; only the extent starting at VCN 0 holds RealSize (+0x30).
                                Dim startingVcn As Long = BitConverter.ToInt64(buf, baseOffset + attrOffset + 16)
                                If startingVcn = 0L Then
                                    dataStreamSize = BitConverter.ToInt64(buf, baseOffset + attrOffset + 48)
                                End If
                            End If
                        End If

                    Case ATTR_REPARSE_POINT
                        ' Treat only mount points (junctions) and symbolic links as copyable reparse points
                        ' so non-link reparse tags (such as cloud or filter tags) remain normal entries.
                        If nonResident = 0 AndAlso attrLen >= 24 Then
                            Dim valLen As Integer = CInt(BitConverter.ToUInt32(buf, baseOffset + attrOffset + 16))
                            Dim valOff As Integer = BitConverter.ToUInt16(buf, baseOffset + attrOffset + 20)
                            If valLen >= 4 AndAlso attrOffset + valOff + 4 <= limit Then
                                Dim tag As UInteger = BitConverter.ToUInt32(buf, baseOffset + attrOffset + valOff)
                                If tag = IO_REPARSE_TAG_MOUNT_POINT OrElse tag = IO_REPARSE_TAG_SYMLINK Then
                                    isReparsePoint = True
                                End If
                            End If
                        End If
                End Select

                attrOffset += attrLen
            End While

            ' Propagate the reparse flag to every link collected in this record regardless of attribute order.
            If isReparsePoint Then
                For i As Integer = 0 To links.Count - 1
                    Dim updated As MftNameLink_ = links(i)
                    updated.IsReparsePoint = True
                    links(i) = updated
                Next i
            End If

            ' Store extension record fragments in the patch table for merging into baseFileRef.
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
                                     .IsReparsePoint = isReparsePoint,
                                     .Size = If(isDir, 0L, dataStreamSize),
                                     .LastWriteUtcTicks = lastWriteTicks,
                                     .HasAttributeList = hasAttrList,
                                     .Links = links
                                 }
        End Sub

    End Module

End Namespace
