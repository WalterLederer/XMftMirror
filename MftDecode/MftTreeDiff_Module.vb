Imports System.IO

Namespace MftDecode

    ''' <summary>
    ''' Compares two in-memory $MFT dictionaries top-down by (ParentIndex, Name) without
    ''' allocating full path strings for unchanged files, emitting delta items only for
    ''' additions, modifications, deletions, hardlinks, and optional reparse points.
    ''' </summary>
    Public Module MftTreeDiff_Module

        Public Enum ETreeDeltaAction
            CreateDir
            Copy                                                                                   ' for display only, not used for actual copy
            CopyNew
            CopyModified
            CopyReparse
            CopyHardlink
            DeleteFile
            DeleteDir
        End Enum

        Public Structure TreeDeltaItem_
            Public Action As ETreeDeltaAction
            Public RelativePath As String
            Public SrcRecordIndex As ULong
            Public DstRecordIndex As ULong
            Public Size As Long
            Public IsHardLink As Boolean
            Public IsDirectory As Boolean
            Public LastWriteUtcTicks As Long
        End Structure

        Private Const NTFS_ROOT_FRN As ULong = 5UL
        Private Const _twoSecondsTicks As Long = 2L * TimeSpan.TicksPerSecond
        Private ReadOnly _separator As Char() = New Char() {"\"c, "/"c}

        Private Structure TreeNodeRef_
            Public RecordIndex As ULong
            Public Name As String
            Public IsReparsePoint As Boolean
        End Structure

        ''' <summary>
        ''' Compares source and destination $MFT item maps starting at srcSub and dstSub,
        ''' returning all delta actions and populating unchangedBySrcRecord with one
        ''' existing target relative path per unchanged multi-link source record.
        ''' </summary>
        Public Function CompareSubtrees(
                                        srcItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                        dstItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                        srcSub As String,
                                        dstSub As String,
                                        copyReparsePoints As Boolean,
                                        ByRef unchangedBySrcRecord As Dictionary(Of ULong, String)
                                        ) As List(Of TreeDeltaItem_)

            Dim existingMap As New Dictionary(Of ULong, String)()
            Dim srcSegments = If(srcSub, String.Empty).Split(_separator, StringSplitOptions.RemoveEmptyEntries).ToList()
            Dim dstSegments = If(dstSub, String.Empty).Split(_separator, StringSplitOptions.RemoveEmptyEntries).ToList()

            Dim srcChildren = BuildChildrenIndex(srcItems)
            Dim dstChildren = BuildChildrenIndex(dstItems)

            Dim srcRootId As ULong = ResolveFolderRecordIndex(srcItems, srcChildren, srcSegments)
            If srcRootId = 0UL Then
                Throw New DirectoryNotFoundException($"Source folder '\{JoinPathSegments(srcSegments)}' in $MFT not found.")
            End If

            Dim dstRootId As ULong = ResolveFolderRecordIndex(dstItems, dstChildren, dstSegments)

            Dim deltas As New List(Of TreeDeltaItem_)()
            Dim pathSegments As New List(Of String)(32)

            If dstRootId = 0UL Then
                ' Destination subtree root does not exist yet; emit the entire source tree as new.
                EmitEntireSubtreeAsNew(srcRootId, srcItems, srcChildren, copyReparsePoints, pathSegments, deltas)
            Else
                CompareDirectoryPair(
                                     srcRootId,
                                     dstRootId,
                                     srcItems,
                                     dstItems,
                                     srcChildren,
                                     dstChildren,
                                     copyReparsePoints,
                                     pathSegments,
                                     deltas,
                                     existingMap)
            End If

            unchangedBySrcRecord = existingMap
            Return deltas
        End Function

        Private Function ResolveFolderRecordIndex(
                                                  items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                                  childrenIndex As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                                  segments As List(Of String)
                                                  ) As ULong

            Dim currentParent As ULong = NTFS_ROOT_FRN

            For Each seg As String In segments
                Dim children As List(Of TreeNodeRef_) = Nothing
                If Not childrenIndex.TryGetValue(currentParent, children) Then
                    Return 0UL
                End If

                Dim found As ULong = 0UL
                For Each node As TreeNodeRef_ In children
                    Dim item = items(node.RecordIndex)
                    If item.IsDirectory AndAlso
                       String.Equals(node.Name, seg, StringComparison.OrdinalIgnoreCase) Then
                        found = node.RecordIndex
                        Exit For
                    End If
                Next node

                If found = 0UL Then
                    Return 0UL
                End If
                currentParent = found
            Next seg

            Return currentParent
        End Function

        ''' <summary>
        ''' Builds a ParentIndex -> direct child link list map once per volume, skipping
        ''' NTFS root metadata entries ($MFT, $LogFile, System Volume Information, etc.).
        ''' </summary>
        Private Function BuildChildrenIndex(
                                            items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_)
                                            ) As Dictionary(Of ULong, List(Of TreeNodeRef_))

            Dim map As New Dictionary(Of ULong, List(Of TreeNodeRef_))(items.Count \ 8)

            For Each item In items.Values
                If item.RecordIndex = NTFS_ROOT_FRN OrElse item.Links Is Nothing Then
                    Continue For
                End If

                For Each link In item.Links
                    If link.ParentIndex = item.RecordIndex Then
                        Continue For
                    End If

                    If link.ParentIndex = NTFS_ROOT_FRN Then
                        If link.Name.StartsWith("$"c, StringComparison.Ordinal) OrElse
                           String.Equals(link.Name, "System Volume Information", StringComparison.OrdinalIgnoreCase) Then
                            Continue For
                        End If
                    End If

                    Dim list As List(Of TreeNodeRef_) = Nothing
                    If Not map.TryGetValue(link.ParentIndex, list) Then
                        list = New List(Of TreeNodeRef_)(8)
                        map(link.ParentIndex) = list
                    End If

                    list.Add(New TreeNodeRef_ With
                             {
                                 .RecordIndex = item.RecordIndex,
                                 .Name = link.Name,
                                 .IsReparsePoint = item.IsReparsePoint OrElse link.IsReparsePoint
                             })
                Next link
            Next item

            Return map
        End Function

        Private Sub CompareDirectoryPair(
                                         srcDirId As ULong,
                                         dstDirId As ULong,
                                         srcItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                         dstItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                         srcChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                         dstChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                         copyReparsePoints As Boolean,
                                         pathSegments As List(Of String),
                                         deltas As List(Of TreeDeltaItem_),
                                         ByRef existingBySrcRecord As Dictionary(Of ULong, String)
                                         )
            Dim srcList As List(Of TreeNodeRef_) = Nothing
            srcChildren.TryGetValue(srcDirId, srcList)

            Dim dstList As List(Of TreeNodeRef_) = Nothing
            dstChildren.TryGetValue(dstDirId, dstList)

            Dim dstByName As Dictionary(Of String, TreeNodeRef_) = Nothing
            If dstList IsNot Nothing AndAlso dstList.Count > 0 Then
                dstByName = New Dictionary(Of String, TreeNodeRef_)(
                                                                    dstList.Count,
                                                                    StringComparer.OrdinalIgnoreCase)
                For Each dstNode As TreeNodeRef_ In dstList
                    dstByName(dstNode.Name) = dstNode
                Next dstNode
            End If

            If srcList IsNot Nothing Then
                For Each srcNode As TreeNodeRef_ In srcList
                    Dim srcItem As LinearMftParser_Module.MftItem_ = srcItems(srcNode.RecordIndex)
                    Dim dstNode As TreeNodeRef_ = Nothing
                    Dim existsInDst As Boolean =
                        dstByName IsNot Nothing AndAlso dstByName.TryGetValue(srcNode.Name, dstNode)

                    If existsInDst Then
                        dstByName.Remove(srcNode.Name)
                    End If

                    pathSegments.Add(srcNode.Name)

                    If srcNode.IsReparsePoint Then
                        If copyReparsePoints Then
                            ' Leave existing destination reparse points intact instead of recreating them.
                            If existsInDst AndAlso dstNode.IsReparsePoint Then
                                pathSegments.RemoveAt(pathSegments.Count - 1)
                                Continue For
                            End If

                            If existsInDst Then
                                Dim dstItem As LinearMftParser_Module.MftItem_ = dstItems(dstNode.RecordIndex)
                                deltas.Add(New TreeDeltaItem_ With
                                           {
                                               .Action = If(dstItem.IsDirectory, ETreeDeltaAction.DeleteDir, ETreeDeltaAction.DeleteFile),
                                               .RelativePath = JoinPathSegments(pathSegments),
                                               .DstRecordIndex = dstNode.RecordIndex,
                                               .IsDirectory = dstItem.IsDirectory,
                                               .LastWriteUtcTicks = dstItem.LastWriteUtcTicks
                                           })
                            End If

                            deltas.Add(New TreeDeltaItem_ With
                                       {
                                           .Action = ETreeDeltaAction.CopyReparse,
                                           .RelativePath = JoinPathSegments(pathSegments),
                                           .SrcRecordIndex = srcNode.RecordIndex,
                                           .IsDirectory = srcItem.IsDirectory,
                                           .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                                       })
                        End If
                        pathSegments.RemoveAt(pathSegments.Count - 1)
                        Continue For
                    End If
                    If srcItem.IsDirectory Then
                        Dim dstIsNormalDir As Boolean =
                        existsInDst AndAlso
                        Not dstNode.IsReparsePoint AndAlso
                        dstItems(dstNode.RecordIndex).IsDirectory
                        If dstIsNormalDir Then
                            CompareDirectoryPair(
                                                 srcNode.RecordIndex,
                                                 dstNode.RecordIndex,
                                                 srcItems,
                                                 dstItems,
                                                 srcChildren,
                                                 dstChildren,
                                                 copyReparsePoints,
                                                 pathSegments,
                                                 deltas,
                                                 existingBySrcRecord)
                        Else
                            If existsInDst Then
                                Dim dstItem As LinearMftParser_Module.MftItem_ = dstItems(dstNode.RecordIndex)
                                deltas.Add(New TreeDeltaItem_ With
                                           {
                                               .Action = If(dstItem.IsDirectory, ETreeDeltaAction.DeleteDir, ETreeDeltaAction.DeleteFile),
                                               .RelativePath = JoinPathSegments(pathSegments),
                                               .DstRecordIndex = dstNode.RecordIndex,
                                               .IsDirectory = dstItem.IsDirectory,
                                               .LastWriteUtcTicks = dstItem.LastWriteUtcTicks
                                           })
                            End If
                            EmitEntireSubtreeAsNew(
                                                   srcNode.RecordIndex,
                                                   srcItems,
                                                   srcChildren,
                                                   copyReparsePoints,
                                                   pathSegments,
                                                   deltas)
                        End If
                    Else
                        Dim isMultiLink As Boolean = srcItem.Links IsNot Nothing AndAlso srcItem.Links.Count > 1
                        If Not existsInDst Then
                            deltas.Add(New TreeDeltaItem_ With
                                       {
                                           .Action = ETreeDeltaAction.CopyNew,
                                           .RelativePath = JoinPathSegments(pathSegments),
                                           .SrcRecordIndex = srcNode.RecordIndex,
                                           .Size = srcItem.Size,
                                           .IsHardLink = isMultiLink,
                                           .IsDirectory = srcItem.IsDirectory,
                                           .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                                       })
                        Else
                            Dim dstItem As LinearMftParser_Module.MftItem_ = dstItems(dstNode.RecordIndex)
                            If dstItem.IsDirectory OrElse dstNode.IsReparsePoint Then
                                deltas.Add(New TreeDeltaItem_ With
                                           {
                                               .Action = If(dstItem.IsDirectory, ETreeDeltaAction.DeleteDir, ETreeDeltaAction.DeleteFile),
                                               .RelativePath = JoinPathSegments(pathSegments),
                                               .DstRecordIndex = dstNode.RecordIndex,
                                               .IsDirectory = dstItem.IsDirectory,
                                               .LastWriteUtcTicks = dstItem.LastWriteUtcTicks
                                           })
                                deltas.Add(New TreeDeltaItem_ With
                                           {
                                               .Action = ETreeDeltaAction.CopyNew,
                                               .RelativePath = JoinPathSegments(pathSegments),
                                               .SrcRecordIndex = srcNode.RecordIndex,
                                               .Size = srcItem.Size,
                                               .IsHardLink = isMultiLink,
                                               .IsDirectory = srcItem.IsDirectory,
                                               .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                                           })

                            ElseIf srcItem.Size <> dstItem.Size OrElse
                            Math.Abs(srcItem.LastWriteUtcTicks - dstItem.LastWriteUtcTicks) > _twoSecondsTicks Then
                                deltas.Add(New TreeDeltaItem_ With
                                           {
                                               .Action = ETreeDeltaAction.CopyModified,
                                               .RelativePath = JoinPathSegments(pathSegments),
                                               .SrcRecordIndex = srcNode.RecordIndex,
                                               .DstRecordIndex = dstNode.RecordIndex,
                                               .Size = srcItem.Size,
                                               .IsHardLink = isMultiLink,
                                               .IsDirectory = srcItem.IsDirectory,
                                               .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                                           })

                            ElseIf isMultiLink AndAlso
                            existingBySrcRecord IsNot Nothing AndAlso
                            Not existingBySrcRecord.ContainsKey(srcNode.RecordIndex) Then
                                ' Record one up-to-date destination path per multi-link source record
                                ' so new hardlinks can link directly against it without re-copying.
                                existingBySrcRecord(srcNode.RecordIndex) = JoinPathSegments(pathSegments)
                            End If
                        End If
                    End If
                    pathSegments.RemoveAt(pathSegments.Count - 1)
                Next srcNode
            End If

            ' Remaining entries in dstByName no longer exist in the source directory.
            If dstByName IsNot Nothing Then
                For Each leftover As TreeNodeRef_ In dstByName.Values
                    Dim dstItem As LinearMftParser_Module.MftItem_ = dstItems(leftover.RecordIndex)
                    pathSegments.Add(leftover.Name)
                    deltas.Add(New TreeDeltaItem_ With
                               {
                                   .Action = If(dstItem.IsDirectory, ETreeDeltaAction.DeleteDir, ETreeDeltaAction.DeleteFile),
                                   .RelativePath = JoinPathSegments(pathSegments),
                                   .DstRecordIndex = leftover.RecordIndex,
                                   .IsDirectory = dstItem.IsDirectory,
                                   .LastWriteUtcTicks = dstItem.LastWriteUtcTicks
                               })
                    pathSegments.RemoveAt(pathSegments.Count - 1)
                Next leftover
            End If
        End Sub

        Private Function JoinPathSegments(pathSegments As List(Of String)) As String
            Return String.Join("\", pathSegments)
        End Function

        Private Sub EmitEntireSubtreeAsNew(
                                           srcDirId As ULong,
                                           srcItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                           srcChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                           copyReparsePoints As Boolean,
                                           pathSegments As List(Of String),
                                           deltas As List(Of TreeDeltaItem_)
                                           )
            Dim children As List(Of TreeNodeRef_) = Nothing
            If Not srcChildren.TryGetValue(srcDirId, children) OrElse children.Count = 0 Then
                If pathSegments.Count > 0 Then
                    deltas.Add(New TreeDeltaItem_ With
                               {
                                   .Action = ETreeDeltaAction.CreateDir,
                                   .RelativePath = JoinPathSegments(pathSegments),
                                   .SrcRecordIndex = srcDirId,
                                   .IsDirectory = True
                               })
                End If
                Return
            End If
            For Each childNode As TreeNodeRef_ In children
                Dim childItem As LinearMftParser_Module.MftItem_ = srcItems(childNode.RecordIndex)
                pathSegments.Add(childNode.Name)
                If childNode.IsReparsePoint Then
                    If copyReparsePoints Then
                        deltas.Add(New TreeDeltaItem_ With
                                   {
                                       .Action = ETreeDeltaAction.CopyReparse,
                                       .RelativePath = JoinPathSegments(pathSegments),
                                       .SrcRecordIndex = childNode.RecordIndex,
                                       .IsDirectory = childItem.IsDirectory,
                                       .LastWriteUtcTicks = childItem.LastWriteUtcTicks
                                   })
                    End If
                ElseIf childItem.IsDirectory Then
                    EmitEntireSubtreeAsNew(
                                           childNode.RecordIndex,
                                           srcItems,
                                           srcChildren,
                                           copyReparsePoints,
                                           pathSegments,
                                           deltas)
                Else
                    deltas.Add(New TreeDeltaItem_ With
                               {
                                   .Action = ETreeDeltaAction.CopyNew,
                                   .RelativePath = JoinPathSegments(pathSegments),
                                   .SrcRecordIndex = childNode.RecordIndex,
                                   .Size = childItem.Size,
                                   .IsHardLink = (childItem.Links IsNot Nothing AndAlso childItem.Links.Count > 1),
                                   .IsDirectory = childItem.IsDirectory,
                                   .LastWriteUtcTicks = childItem.LastWriteUtcTicks
                               })
                End If
                pathSegments.RemoveAt(pathSegments.Count - 1)
            Next childNode
        End Sub

    End Module

End Namespace
