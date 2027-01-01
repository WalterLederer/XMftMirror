Namespace MftDecode

    Friend Module MftTreeCompare_Module

        Private Const _twoSecondsTicks As Long = 2L * TimeSpan.TicksPerSecond
        Private Const _oneHourTicks As Long = TimeSpan.TicksPerHour

        Private Function AreTimestampsEqual(srcUtcTicks As Long, dstUtcTicks As Long) As Boolean
            Dim diff As Long = Math.Abs(srcUtcTicks - dstUtcTicks)
            If diff <= _twoSecondsTicks Then
                Return True
            End If

            If PublicVars.UseDst AndAlso Math.Abs(diff - _oneHourTicks) <= _twoSecondsTicks Then
                Return True
            End If

            Return False
        End Function

        Friend Sub CompareDirectoryPair(
                                        srcDirId As ULong,
                                        dstDirId As ULong,
                                        srcItems As Dictionary(Of ULong, MftParser_Module.MftItem_),
                                        dstItems As Dictionary(Of ULong, MftParser_Module.MftItem_),
                                        srcChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                        dstChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                        copyReparsePoints As Boolean,
                                        pathSegments As List(Of String),
                                        deltas As List(Of TreeDeltaItem_),
                                        ByRef existingBySrcRecord As Dictionary(Of ULong, String),
                                        includeUnchangedForCompare As Boolean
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
                    Dim srcItem As MftParser_Module.MftItem_ = srcItems(srcNode.RecordIndex)
                    Dim dstNode As TreeNodeRef_ = Nothing
                    Dim existsInDst As Boolean =
                            dstByName IsNot Nothing AndAlso dstByName.TryGetValue(srcNode.Name, dstNode)

                    If existsInDst Then
                        dstByName.Remove(srcNode.Name)
                    End If

                    pathSegments.Add(srcNode.Name)

                    If srcNode.IsReparsePoint Then
                        CompareReparsePointHandling(dstItems, copyReparsePoints, pathSegments, deltas, srcNode, srcItem, dstNode, existsInDst)

                    ElseIf srcItem.IsDirectory Then
                        If Not PublicVars.UseFlat Then
                            existingBySrcRecord = CompareDirHandling(srcItems, dstItems, srcChildren, dstChildren, copyReparsePoints,
                                                                     pathSegments, deltas, existingBySrcRecord,
                                                                     includeUnchangedForCompare, srcNode, dstNode, existsInDst)
                        End If
                    Else                                                                           ' file
                        Dim isMultiLink = srcItem.Links IsNot Nothing AndAlso srcItem.Links.Count > 1

                        If MatchesFileFilters(fileName:=srcNode.Name, lastWriteUtcTicks:=srcItem.LastWriteUtcTicks) Then
                            existingBySrcRecord = CompareFileHandling(dstItems, pathSegments, deltas, existingBySrcRecord,
                                                                      includeUnchangedForCompare, srcNode, srcItem, dstNode, existsInDst, isMultiLink)
                        End If
                    End If

                    pathSegments.RemoveAt(pathSegments.Count - 1)
                Next srcNode
            End If

            ' Remaining entries in dstByName no longer exist in the source directory.
            If dstByName IsNot Nothing Then
                For Each leftover As TreeNodeRef_ In dstByName.Values
                    Dim dstItem As MftParser_Module.MftItem_ = dstItems(leftover.RecordIndex)

                    Dim hasSelectiveInclude As Boolean =
                        PublicVars.UseIncludeDay1 OrElse
                        PublicVars.UseFlat OrElse
                        (PublicVars.IncludePatterns IsNot Nothing AndAlso PublicVars.IncludePatterns.Length > 0)

                    If dstItem.IsDirectory Then
                        If hasSelectiveInclude Then
                            Continue For
                        End If
                    ElseIf Not MatchesFileFilters(fileName:=leftover.Name, lastWriteUtcTicks:=dstItem.LastWriteUtcTicks) Then
                        Continue For
                    End If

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

        Private Function CompareFileHandling(
                                             dstItems As Dictionary(Of ULong, MftItem_),
                                             pathSegments As List(Of String),
                                             deltas As List(Of TreeDeltaItem_),
                                             existingBySrcRecord As Dictionary(Of ULong, String),
                                             includeUnchangedForCompare As Boolean,
                                             srcNode As TreeNodeRef_,
                                             srcItem As MftItem_,
                                             dstNode As TreeNodeRef_,
                                             existsInDst As Boolean,
                                             isMultiLink As Boolean
                                             ) As Dictionary(Of ULong, String)

            If Not existsInDst Then                                                                ' DOES NOT exist in dst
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

            Else                                                                                   ' DOES exist in dst
                Dim dstItem As MftParser_Module.MftItem_ = dstItems(dstNode.RecordIndex)

                If PublicVars.UseCreateLink AndAlso dstNode.IsReparsePoint AndAlso Not dstItem.IsDirectory Then
                    deltas.Add(New TreeDeltaItem_ With
                               {
                                   .Action = ETreeDeltaAction.CopyNew,
                                   .RelativePath = JoinPathSegments(pathSegments),
                                   .SrcRecordIndex = srcNode.RecordIndex,
                                   .DstRecordIndex = dstNode.RecordIndex,
                                   .Size = srcItem.Size,
                                   .IsDirectory = False,
                                   .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                               })

                ElseIf dstItem.IsDirectory OrElse dstNode.IsReparsePoint Then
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
                               Not AreTimestampsEqual(srcItem.LastWriteUtcTicks, dstItem.LastWriteUtcTicks) Then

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

                Else
                    If isMultiLink AndAlso
                            existingBySrcRecord IsNot Nothing AndAlso
                            Not existingBySrcRecord.ContainsKey(srcNode.RecordIndex) Then
                        ' Record one up-to-date destination path per multi-link source record
                        ' so new hardlinks can link directly against it without re-copying.
                        existingBySrcRecord(srcNode.RecordIndex) = JoinPathSegments(pathSegments)
                    End If

                    If includeUnchangedForCompare Then
                        deltas.Add(New TreeDeltaItem_ With
                                   {
                                       .Action = ETreeDeltaAction.CompareContent,
                                       .RelativePath = JoinPathSegments(pathSegments),
                                       .SrcRecordIndex = srcNode.RecordIndex,
                                       .DstRecordIndex = dstNode.RecordIndex,
                                       .Size = srcItem.Size,
                                       .IsHardLink = isMultiLink,
                                       .IsDirectory = srcItem.IsDirectory,
                                       .LastWriteUtcTicks = srcItem.LastWriteUtcTicks
                                   })
                    End If
                End If

            End If

            Return existingBySrcRecord
        End Function

        Private Sub CompareReparsePointHandling(
                                                dstItems As Dictionary(Of ULong, MftItem_),
                                                copyReparsePoints As Boolean,
                                                pathSegments As List(Of String),
                                                deltas As List(Of TreeDeltaItem_),
                                                srcNode As TreeNodeRef_,
                                                srcItem As MftItem_,
                                                dstNode As TreeNodeRef_,
                                                existsInDst As Boolean
                                                )

            If Not copyReparsePoints Then Return
            If existsInDst AndAlso dstNode.IsReparsePoint Then Return                              ' Leave existing destination reparse points intact instead of recreating them.

            If existsInDst Then
                Dim dstItem = dstItems(dstNode.RecordIndex)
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
        End Sub

        Private Function CompareDirHandling(
                                            srcItems As Dictionary(Of ULong, MftItem_),
                                            dstItems As Dictionary(Of ULong, MftItem_),
                                            srcChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                            dstChildren As Dictionary(Of ULong, List(Of TreeNodeRef_)),
                                            copyReparsePoints As Boolean,
                                            pathSegments As List(Of String),
                                            deltas As List(Of TreeDeltaItem_),
                                            existingBySrcRecord As Dictionary(Of ULong, String),
                                            includeUnchangedForCompare As Boolean,
                                            srcNode As TreeNodeRef_,
                                            dstNode As TreeNodeRef_,
                                            existsInDst As Boolean
                                            ) As Dictionary(Of ULong, String)

            Dim dstIsNormalDir As Boolean = existsInDst AndAlso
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
                                     existingBySrcRecord,
                                     includeUnchangedForCompare:=includeUnchangedForCompare)
            Else
                If existsInDst Then
                    Dim dstItem As MftParser_Module.MftItem_ = dstItems(dstNode.RecordIndex)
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

            Return existingBySrcRecord
        End Function

    End Module

End Namespace
