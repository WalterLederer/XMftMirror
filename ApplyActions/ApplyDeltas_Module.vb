Imports System.IO

Namespace ApplyActions

    Friend Module ApplyDeltas_Module

        Public Sub ApplyDeltas(
                               srcRoot As String,
                               dstRoot As String,
                               deltas As List(Of MftDecode.TreeDeltaItem_),
                               unchangedBySrcRecord As Dictionary(Of ULong, String)
                               )
            Directory.CreateDirectory(dstRoot)

            ApplyFileDelete(dstRoot, deltas)
            ApplyDirectoryDelete(dstRoot, deltas)
            ApplyDirectoryCreate(srcRoot, dstRoot, deltas)
            ApplyFileCopy(srcRoot, dstRoot, deltas, unchangedBySrcRecord)
            ApplyReparsePointCopy(srcRoot, dstRoot, deltas)
        End Sub

        Public Function EnsureExtendedPath(path As String) As String
            If String.IsNullOrEmpty(path) Then
                Return path
            End If

            ' Bereits erweitert (inkl. \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX\...)
            If path.StartsWith("\\?\", StringComparison.Ordinal) OrElse
               path.StartsWith("\\.\", StringComparison.Ordinal) Then
                Return path
            End If

            ' UNC-Pfad: \\Server\Freigabe\... -> \\?\UNC\Server\Freigabe\...
            If path.StartsWith("\\", StringComparison.Ordinal) Then
                Return String.Concat("\\?\UNC\", path.AsSpan(2))
            End If

            ' Lokaler Pfad: C:\... -> \\?\C:\...
            Return "\\?\" & IO.Path.GetFullPath(path)
        End Function

        Public Function ReadFileMeta(
                                     extendedPath As String,
                                     ByRef utcTime As Date?,
                                     ByRef size As Long?
                                     ) As Boolean
            If Not File.Exists(extendedPath) Then
                utcTime = Nothing
                size = Nothing
                Return False
            End If

            Dim fi As New FileInfo(extendedPath)
            utcTime = fi.LastWriteTimeUtc
            size = fi.Length
            Return True
        End Function

    End Module

End Namespace
