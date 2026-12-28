Imports System.IO

Namespace MftDecode

    ''' <summary>
    ''' Fallback directory scanner used when /noMft is specified (no raw volume handle or
    ''' Administrator privileges required). Populates the same MftItem_ dictionary shape as
    ''' LinearMftParser_Module.ReadMft so CompareSubtrees and ApplyDeltas work unchanged.
    ''' </summary>
    Public Module DirectoryTreeReader_Module

        Private Const NTFS_ROOT_FRN As ULong = 5UL
        Private ReadOnly _separator As Char() = New Char() {"\"c, "/"c}

        ''' <summary>
        ''' Enumerates rootPath recursively without descending into reparse points and anchors
        ''' the resulting tree beneath subFolder under NTFS_ROOT_FRN (5).
        ''' </summary>
        Public Function ReadDirectoryTree(
                                          rootPath As String,
                                          subFolder As String
                                          ) As Dictionary(Of ULong, LinearMftParser_Module.MftItem_)

            Dim items As New Dictionary(Of ULong, LinearMftParser_Module.MftItem_)
            Dim nextId As ULong = 100UL

            ' Create synthetic ancestor folder nodes from NTFS_ROOT_FRN (5) down to subFolder
            ' so MftTreeDiff_Module.ResolveFolderRecordIndex locates the root identically.
            Dim currentParentId As ULong = NTFS_ROOT_FRN
            Dim segments As String() = If(subFolder, String.Empty).Split(
                                                                         _separator,
                                                                         StringSplitOptions.RemoveEmptyEntries)

            For Each seg As String In segments
                Dim folderId As ULong = nextId
                nextId += 1UL

                Dim link As New LinearMftParser_Module.MftNameLink_ With
                    {
                        .ParentIndex = currentParentId,
                        .Name = seg,
                        .NamespaceId = 1,
                        .IsReparsePoint = False
                    }

                items(folderId) = New LinearMftParser_Module.MftItem_ With
                                  {
                                      .RecordIndex = folderId,
                                      .ParentIndex = currentParentId,
                                      .Name = seg,
                                      .IsDirectory = True,
                                      .IsReparsePoint = False,
                                      .Size = 0L,
                                      .LastWriteUtcTicks = 0L,
                                      .Links = New List(Of LinearMftParser_Module.MftNameLink_) From {link}
                                  }

                currentParentId = folderId
            Next seg

            Dim extendedRoot As String = ApplyActions.EnsureExtendedPath(rootPath)

            ' If the destination subtree root does not exist yet, return only what was resolved
            ' (empty when subFolder is missing) so CompareSubtrees emits CopyNew/CreateDir.
            If Not Directory.Exists(extendedRoot) Then
                If segments.Length > 0 Then
                    items.Remove(currentParentId)
                End If
                Return items
            End If

            ScanDirectoryRecursive(rootPath, currentParentId, items, nextId)
            Return items
        End Function

        Private Sub ScanDirectoryRecursive(
                                           dirPath As String,
                                           parentId As ULong,
                                           items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                           ByRef nextId As ULong
                                           )

            Dim opts As New EnumerationOptions With
                {
                    .IgnoreInaccessible = True,
                    .AttributesToSkip = FileAttributes.None,
                    .RecurseSubdirectories = False,
                    .ReturnSpecialDirectories = False
                }

            Dim dirInfo As New DirectoryInfo(dirPath)
            Dim entries As IEnumerable(Of FileSystemInfo)
            Try
                entries = dirInfo.EnumerateFileSystemInfos("*", opts)
            Catch ex As UnauthorizedAccessException
                Return
            Catch ex As IOException
                Return
            End Try

            For Each entry As FileSystemInfo In entries
                Dim attrs As FileAttributes = entry.Attributes
                Dim isDir As Boolean = (attrs And FileAttributes.Directory) <> 0
                Dim isReparse As Boolean = (attrs And FileAttributes.ReparsePoint) <> 0
                Dim size As Long = 0L

                If Not isDir AndAlso Not isReparse Then
                    Dim fi = TryCast(entry, FileInfo)
                    If fi IsNot Nothing Then
                        size = fi.Length
                    End If
                End If

                Dim id As ULong = nextId
                nextId += 1UL

                Dim link As New LinearMftParser_Module.MftNameLink_ With
                    {
                        .ParentIndex = parentId,
                        .Name = entry.Name,
                        .NamespaceId = 1,
                        .FileNameRealSize = size,
                        .IsReparsePoint = isReparse
                    }

                items(id) = New LinearMftParser_Module.MftItem_ With
                            {
                                .RecordIndex = id,
                                .ParentIndex = parentId,
                                .Name = entry.Name,
                                .IsDirectory = isDir,
                                .IsReparsePoint = isReparse,
                                .Size = size,
                                .LastWriteUtcTicks = entry.LastWriteTimeUtc.Ticks,
                                .Links = New List(Of LinearMftParser_Module.MftNameLink_) From {link}
                            }

                ' Descend only into real directories; never follow junctions or symlinks.
                If isDir AndAlso Not isReparse Then
                    ScanDirectoryRecursive(entry.FullName, id, items, nextId)
                End If
            Next entry
        End Sub

    End Module

End Namespace
