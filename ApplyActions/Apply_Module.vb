Imports System.IO
Imports XMftMirror.MftDecode.MftTreeDiff_Module

Namespace ApplyActions

    ''' <summary>
    ''' Coordinates ordered execution of delta actions (deletes before directory creation,
    ''' file copies/hardlinks, and reparse points) and provides extended-path helpers.
    ''' </summary>
    Friend Module Apply_Module

        ''' <summary>
        ''' Executes all delta operations in dependency-safe order. Skips creating the root
        ''' destination directory when dry-run mode is active.
        ''' </summary>
        Friend Sub ApplyDeltas(
                               srcRoot As String,
                               dstRoot As String,
                               deltas As List(Of MftDecode.TreeDeltaItem_),
                               unchangedBySrcRecord As Dictionary(Of ULong, String)
                               )

            If PublicVars.UseCompareContent Then
                ApplyContentCompare(srcRoot, dstRoot, deltas)
            Else
                If Not PublicVars.UseDryRun AndAlso deltas.Count > 0 AndAlso Not PublicVars.DstEp.IsAdb Then
                    Directory.CreateDirectory(EnsureExtendedPath(dstRoot))
                End If

                If Not PublicVars.UseNoDelete Then
                    ' Delete obsolete files before directories to resolve file/folder type replacements cleanly.
                    ApplyFileDelete(dstRoot, deltas)

                    ' Delete obsolete directories deepest-first.
                    ApplyDirectoryDelete(dstRoot, deltas)
                End If

                ' Create newly added empty directories.
                ApplyDirectoryCreate(srcRoot, dstRoot, deltas)

                ' Copy (and optionally verify) new or modified files, recreating NTFS hardlinks.
                ApplyFileCopy(srcRoot, dstRoot, deltas, unchangedBySrcRecord)

                ' Recreate NTFS junctions and symbolic links without following their targets.
                ApplyReparsePointCopy(srcRoot, dstRoot, deltas)
            End If
        End Sub

        ''' <summary>
        ''' Adds the Win32 extended-length prefix (\\?\ or \\?\UNC\) when not already present,
        ''' leaving device paths such as \\?\GLOBALROOT\... and \\.\X: untouched.
        ''' </summary>
        Public Function EnsureExtendedPath(path As String) As String
            If String.IsNullOrEmpty(path) Then
                Return path
            End If

            ' Already extended (including \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX\...).
            If path.StartsWith("\\?\", StringComparison.Ordinal) OrElse
               path.StartsWith("\\.\", StringComparison.Ordinal) Then
                Return path
            End If

            ' UNC path: \\server\share\... -> \\?\UNC\server\share\...
            If path.StartsWith("\\", StringComparison.Ordinal) Then
                Return String.Concat("\\?\UNC\", path.AsSpan(2))
            End If

            ' Local drive path: C:\... -> \\?\C:\...
            Return "\\?\" & IO.Path.GetFullPath(path)
        End Function

        ''' <summary>
        ''' Reads LastWriteTimeUtc and byte length for an existing file path.
        ''' Returns False and resets both outputs to Nothing if the file does not exist.
        ''' </summary>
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

        Friend Sub ApplyForEach(
                                action As ETreeDeltaAction,
                                items As IEnumerable(Of TreeDeltaItem_),
                                applyAction As Action(Of TreeDeltaItem_)
                                )

            Dim n = items.Count
            If n > 0 Then
                Dim oldTitle = Console.Title
                Try
                    ' ConsoleOutput.WriteInfo($"[{action}] Applying {n} items...")
                    Dim i = 0
                    For Each item In items
                        i += 1
                        ConsoleOutput.UpdateConsoleTitle(action, n, i)
                        applyAction(item)
                    Next item

                Finally
                    Console.Title = oldTitle
                    PublicVars.DeltaInx += n
                End Try
            End If
        End Sub

    End Module

End Namespace
