Imports System.IO

Namespace ApplyActions

    ''' <summary>
    ''' Creates newly added empty directories on the destination tree and preserves their
    ''' UTC last-write timestamp when available.
    ''' </summary>
    Friend Module ApplyCreate_Module

        ''' <summary>
        ''' Iterates over all CreateDir delta items and creates each missing directory.
        ''' </summary>
        Public Sub ApplyDirectoryCreate(
                                        srcRoot As String,
                                        dstRoot As String,
                                        deltas As List(Of MftDecode.TreeDeltaItem_)
                                        )

            Dim dirsToCreate = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.CreateDir)
            ApplyForEach(
                         action:=MftDecode.ETreeDeltaAction.CreateDir,
                         items:=dirsToCreate,
                         applyAction:=Sub(item) ItemDirCreate(srcRoot, dstRoot, item)
                         )
        End Sub

        ''' <summary>
        ''' Logs and creates a single empty directory (skipped when WriteAction returns False
        ''' in dry-run mode) and restores its source LastWriteTimeUtc.
        ''' </summary>
        Private Sub ItemDirCreate(
                                  srcRoot As String,
                                  dstRoot As String,
                                  item As MftDecode.TreeDeltaItem_
                                  )

            If PublicVars.DstEp.IsAdb Then
                If ConsoleOutput.WriteAction(item.Action, item.RelativePath, Nothing, Nothing, Nothing, Nothing) Then
                    Dim dir = AdbRemote.BuildAdbPosixPath(PublicVars.DstEp.AdbPosixPath, item.RelativePath)
                    AdbRemote.EnsureAdbRemoteParentDir(PublicVars.DstEp.AdbSerial, $"{dir}/.")
                End If
                Return
            End If

            Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
            Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))

            Try
                Dim ts As Date? = If(
                                     Directory.Exists(srcPath),
                                     Directory.GetLastWriteTimeUtc(srcPath),
                                     CType(Nothing, Date?))

                ' WriteAction returns False when dry-run mode is enabled.
                If ConsoleOutput.WriteAction(item.Action, item.RelativePath, ts, Nothing) Then
                    Directory.CreateDirectory(dstPath)
                    If ts.HasValue Then
                        Directory.SetLastWriteTimeUtc(dstPath, ts.Value)
                    End If
                End If

            Catch ex As Exception
                ConsoleOutput.WriteErrorException(item.Action, item.RelativePath, ex)
            End Try
        End Sub

    End Module

End Namespace
