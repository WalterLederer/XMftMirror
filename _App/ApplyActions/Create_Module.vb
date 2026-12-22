Imports System.IO

Namespace ApplyActions

    Friend Module Create_Module

        Public Sub ApplyDirectoryCreate(srcRoot As String, dstRoot As String, deltas As List(Of MftDecode.TreeDeltaItem_))
            Dim dirsToCreate = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.CreateDir)

            ' 3. Neue leere Ordner anlegen
            For Each item In dirsToCreate
                Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
                Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))
                Try
                    Dim ts As Date? = If(Directory.Exists(srcPath), Directory.GetLastWriteTimeUtc(srcPath), CType(Nothing, Date?))
                    If WriteAction(item.Action, item.RelativePath, ts, Nothing) Then
                        Directory.CreateDirectory(dstPath)
                    End If

                Catch ex As Exception
                    WriteError(item.Action, item.RelativePath, ex)
                End Try
            Next item
        End Sub

    End Module

End Namespace
