Imports System.IO
Imports System.IO.Enumeration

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
            FixDstTime
            DeleteFile
            DeleteDir
            CompareContent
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
        Private ReadOnly _separator As Char() = New Char() {"\"c, "/"c}

        Friend Structure TreeNodeRef_
            Public RecordIndex As ULong
            Public Name As String
            Public IsReparsePoint As Boolean
        End Structure

        ''' <summary>
        ''' Compares source and destination $MFT item maps starting at srcSub and dstSub,
        ''' returning all delta actions and populating unchangedBySrcRecord with one
        ''' existing target relative path per unchanged multi-link source record.
        ''' </summary>
        Friend Function CompareSubtrees(
                                        srcItems As Dictionary(Of ULong, MftParser_Module.MftItem_),
                                        dstItems As Dictionary(Of ULong, MftParser_Module.MftItem_),
                                        srcSub As String,
                                        dstSub As String,
                                        copyReparsePoints As Boolean,
                                        ByRef unchangedBySrcRecord As Dictionary(Of ULong, String),
                                        Optional includeUnchangedForCompare As Boolean = False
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
                                     existingMap,
                                     includeUnchangedForCompare:=includeUnchangedForCompare)
            End If

            unchangedBySrcRecord = existingMap

            Return deltas
        End Function

        Private Function ResolveFolderRecordIndex(
                                                  items As Dictionary(Of ULong, MftParser_Module.MftItem_),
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
                                            items As Dictionary(Of ULong, MftParser_Module.MftItem_)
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

        Friend Sub EmitEntireSubtreeAsNew(
                                          srcDirId As ULong,
                                          srcItems As Dictionary(Of ULong, MftParser_Module.MftItem_),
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
                Dim childItem As MftParser_Module.MftItem_ = srcItems(childNode.RecordIndex)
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
                    If MatchesFileFilters(fileName:=childNode.Name, lastWriteUtcTicks:=childItem.LastWriteUtcTicks) Then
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
                End If
                pathSegments.RemoveAt(pathSegments.Count - 1)
            Next childNode
        End Sub

        Private Function MatchesAnyPattern(fileName As String, patterns As String()) As Boolean
            If patterns Is Nothing OrElse patterns.Length = 0 Then
                Return False
            End If

            For Each pattern As String In patterns
                If FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase:=True) Then
                    Return True
                End If
            Next pattern

            Return False
        End Function

        Friend Function MatchesFileFilters(
                                           fileName As String,
                                           lastWriteUtcTicks As Long
                                           ) As Boolean

            If PublicVars.UseIncludeDay1 Then
                If lastWriteUtcTicks <= 0L Then
                    Return False
                End If

                Dim nowLocal As Date = Date.Now
                Dim fileLocal As Date = New Date(lastWriteUtcTicks, DateTimeKind.Utc).ToLocalTime()
                If fileLocal.Year <> nowLocal.Year OrElse
                       fileLocal.Month <> nowLocal.Month OrElse
                       fileLocal.Day <> 1 Then
                    Return False
                End If
            End If

            If PublicVars.IncludePatterns IsNot Nothing AndAlso PublicVars.IncludePatterns.Length > 0 Then
                If Not MatchesAnyPattern(fileName, PublicVars.IncludePatterns) Then
                    Return False
                End If
            End If

            If MatchesAnyPattern(fileName, PublicVars.ExcludePatterns) Then
                Return False
            End If

            Return True
        End Function

    End Module

End Namespace
