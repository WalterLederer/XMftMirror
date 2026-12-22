Imports System.IO

Namespace ApplyActions

    Friend Module Delete_Module

        Public Sub ApplyDirectoryDelete(dstRoot As String, deltas As List(Of MftDecode.TreeDeltaItem_))
            ' 2. Überzählige Ordner von tief nach flach rekursiv löschen (inkl. schreibgeschützter Inhalte)
            Dim dirsToDelete = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.DeleteDir).
                                      OrderByDescending(Function(d) d.RelativePath.Length)

            For Each item In dirsToDelete
                Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))
                Try
                    Dim ts As Date? = If(Directory.Exists(dstPath), Directory.GetLastWriteTimeUtc(dstPath), CType(Nothing, Date?))
                    If WriteAction(item.Action, item.RelativePath, ts, Nothing) Then
                        DeleteDirectoryForce(dstPath)
                    End If

                Catch ex As Exception
                    WriteError(item.Action, item.RelativePath, ex)
                End Try
            Next item
        End Sub

        Public Sub ApplyFileDelete(dstRoot As String, deltas As List(Of MftDecode.TreeDeltaItem_))
            ' 1. Überzählige Dateien zuerst löschen (HDD-schonend nach DstRecordIndex sortiert)
            Dim filesToDelete = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.DeleteFile).
                                       OrderBy(Function(d) d.DstRecordIndex)


            For Each item In filesToDelete
                Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))
                Dim ts As Date? = Nothing
                Dim size As Long? = Nothing
                Try
                    ReadFileMeta(dstPath, ts, size)
                    If WriteAction(item.Action, item.RelativePath, ts, size) Then
                        DeleteFileForce(dstPath)
                    End If

                Catch ex As Exception
                    WriteError(item.Action, item.RelativePath, ex)
                End Try
            Next item
        End Sub

        Private Sub DeleteFileForce(fullPath As String)
            If Not File.Exists(fullPath) Then
                Return
            End If

            ClearBlockingAttributes(fullPath)
            File.Delete(fullPath)
        End Sub

        Private Sub DeleteDirectoryForce(fullPath As String)
            If Not Directory.Exists(fullPath) Then
                Return
            End If

            Dim opts As New EnumerationOptions With
                {
                    .IgnoreInaccessible = True,
                    .AttributesToSkip = FileAttributes.ReparsePoint,
                    .RecurseSubdirectories = True
                }

            Dim root As New DirectoryInfo(fullPath)

            ' Schreibschutz/System/Hidden an allen Dateien im Teilbaum entfernen
            For Each f As FileInfo In root.EnumerateFiles("*", enumerationOptions:=opts)
                ClearBlockingAttributes(f.FullName)
            Next f

            ' Schreibschutz an allen Unterordnern entfernen
            For Each d As DirectoryInfo In root.EnumerateDirectories("*", enumerationOptions:=opts)
                ClearBlockingAttributes(d.FullName)
            Next d

            ClearBlockingAttributes(fullPath)
            Directory.Delete(fullPath, recursive:=True)
        End Sub

        Public Sub ClearBlockingAttributes(fullPath As String)
            Const BlockingMask As FileAttributes =
            FileAttributes.ReadOnly Or FileAttributes.Hidden Or FileAttributes.System

            Dim attrs As FileAttributes = File.GetAttributes(fullPath)
            If (attrs And BlockingMask) <> 0 Then
                File.SetAttributes(fullPath, attrs And Not BlockingMask)
            End If
        End Sub

    End Module

End Namespace
