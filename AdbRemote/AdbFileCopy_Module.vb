Imports System.IO

Namespace AdbRemote

    Friend Module AdbFileCopy_Module

        Private ReadOnly _minWin32FileTimeUtc As Date = DateTime.FromFileTimeUtc(0L)

        Friend Sub ItemFileCopyAdb(srcRoot As String, dstRoot As String, item As MftDecode.TreeDeltaItem_, srcIsAdb As Boolean)
            Try
                If srcIsAdb Then
                    Dim remoteSrc As String = Nothing
                    If Not TryGetOriginalSourcePath(item.SrcRecordIndex, remoteSrc) Then
                        remoteSrc = BuildAdbPosixPath(PublicVars.SrcEp.AdbPosixPath, item.RelativePath)
                    End If

                    Dim dstPath As String = ApplyActions.EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))
                    Dim srcLastWriteUtc As New Date(item.LastWriteUtcTicks, DateTimeKind.Utc)
                    Dim srcSize As Long = item.Size

                    Dim dstTs As Date? = Nothing
                    Dim dstSize As Long? = Nothing
                    Dim dstMetaExists As Boolean = ApplyActions.ReadFileMeta(dstPath, dstTs, dstSize)

                    If ConsoleOutput.WriteAction(item.Action, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                        ApplyActions.EnsureParentDirectory(dstPath)
                        If dstMetaExists Then
                            ApplyActions.ClearBlockingAttributes(dstPath)
                        End If
                        AdbRemote.RunAdbPullWithProgress(
                                                         serial:=PublicVars.SrcEp.AdbSerial,
                                                         remotePosixPath:=remoteSrc,
                                                         localDstPath:=dstPath,
                                                         displayPath:=item.RelativePath,
                                                         totalBytes:=srcSize)

                        If srcLastWriteUtc >= _minWin32FileTimeUtc Then
                            File.SetLastWriteTimeUtc(dstPath, srcLastWriteUtc)
                        End If
                    End If

                Else
                    Dim srcPath As String = ApplyActions.EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
                    Dim srcInfo As New FileInfo(srcPath)
                    Dim srcLastWriteUtc As Date = srcInfo.LastWriteTimeUtc
                    Dim srcSize As Long = srcInfo.Length
                    Dim remoteDst As String = BuildAdbPosixPath(PublicVars.DstEp.AdbPosixPath, item.RelativePath)

                    If ConsoleOutput.WriteAction(item.Action, item.RelativePath, srcLastWriteUtc, srcSize, Nothing, Nothing) Then
                        AdbRemote.EnsureAdbRemoteParentDir(PublicVars.DstEp.AdbSerial, remoteDst)
                        AdbRemote.RunAdbPushWithProgress(
                                                         serial:=PublicVars.DstEp.AdbSerial,
                                                         localSrcPath:=srcPath,
                                                         remotePosixPath:=remoteDst,
                                                         displayPath:=item.RelativePath,
                                                         totalBytes:=srcSize,
                                                         srcLastWriteUtc:=srcLastWriteUtc)
                        Try
                            AdbRemote.SetAdbRemoteMtime(PublicVars.DstEp.AdbSerial, remoteDst, srcLastWriteUtc)
                        Catch
                            ' Ignore mtime errors on Android FUSE / scoped-storage mounts.
                        End Try
                    End If
                End If

            Catch ex As Exception
                ConsoleOutput.WriteErrorException(item.Action, item.RelativePath, ex)
            End Try
        End Sub

        Friend Function BuildAdbPosixPath(basePosixRoot As String, relativePath As String) As String
            Dim relPosix As String = relativePath.Replace("\"c, "/"c).TrimStart("/"c)
            Return $"{basePosixRoot.TrimEnd("/"c)}/{relPosix}"
        End Function

        Friend Sub EnsureAdbRemoteParentDir(serial As String, remotePosixPath As String)
            Dim lastSlash As Integer = remotePosixPath.LastIndexOf("/"c)
            If lastSlash <= 0 Then
                Return
            End If

            Dim parentDir As String = remotePosixPath.Substring(0, lastSlash)
            Dim psi = GetAdbProcessStartInfo(serial)
            With psi
                .ArgumentList.Add("shell")
                .ArgumentList.Add($"mkdir -p {QuotePosixSingle(parentDir)}")
            End With

            Using proc As Process = Process.Start(psi)
                Dim stderrTask = proc.StandardError.ReadToEndAsync()
                Dim stdoutTask = proc.StandardOutput.ReadToEndAsync()
                proc.WaitForExit()
                Dim stderrText As String = stderrTask.GetAwaiter().GetResult()
                Dim stdoutText As String = stdoutTask.GetAwaiter().GetResult()
                If proc.ExitCode <> 0 Then
                    Throw New IOException($"adb mkdir failed ({proc.ExitCode}): {stderrText}{stdoutText}".Trim())
                End If
            End Using
        End Sub

    End Module

End Namespace
