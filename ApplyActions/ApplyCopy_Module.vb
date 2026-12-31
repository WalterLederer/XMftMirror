Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography

Namespace ApplyActions

    ''' <summary>
    ''' Copies new and modified files ordered by SrcRecordIndex, recreates NTFS hardlinks
    ''' when multiple paths share the same source record, and optionally verifies written
    ''' bytes using SHA-256.
    ''' </summary>
    Friend Module ApplyCopy_Module

        <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function CreateHardLinkW(
                                         lpFileName As String,
                                         lpExistingFileName As String,
                                         lpSecurityAttributes As IntPtr
                                         ) As Boolean
        End Function

        Private Const SYMBOLIC_LINK_FLAG_FILE As UInteger = &H0UI
        Private Const SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE As UInteger = &H2UI

        <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function CreateSymbolicLinkW(
                                             lpSymlinkFileName As String,
                                             lpTargetFileName As String,
                                             dwFlags As UInteger
                                             ) As Boolean
        End Function

        ''' <summary>
        ''' Processes all CopyNew and CopyModified delta items, pre-seeding hardlink targets
        ''' from unchanged destination files so duplicate links are not re-copied.
        ''' </summary>
        Public Sub ApplyFileCopy(
                                 srcRoot As String,
                                 dstRoot As String,
                                 deltas As List(Of MftDecode.TreeDeltaItem_),
                                 unchangedBySrcRecord As Dictionary(Of ULong, String)
                                 )
            Dim filesToCopy = deltas.
                Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.CopyNew OrElse
                                  d.Action = MftDecode.ETreeDeltaAction.CopyModified).
                OrderBy(Function(d) d.SrcRecordIndex)

            Dim copiedBySrcRecord As New Dictionary(Of ULong, String)()
            If unchangedBySrcRecord IsNot Nothing Then
                For Each kvp In unchangedBySrcRecord
                    Dim existingFull As String = EnsureExtendedPath(Path.Combine(dstRoot, kvp.Value))
                    If File.Exists(existingFull) Then
                        copiedBySrcRecord(kvp.Key) = existingFull
                    End If
                Next kvp
            End If

            ApplyForEach(
                         action:=MftDecode.ETreeDeltaAction.Copy,
                         items:=filesToCopy,
                         applyAction:=Sub(item) ItemFileCopy(srcRoot, dstRoot, copiedBySrcRecord, item)
                         )
        End Sub

        Friend Sub EnsureParentDirectory(dstPath As String)
            Dim parentDir As String = Path.GetDirectoryName(dstPath)
            If Not String.IsNullOrEmpty(parentDir) Then
                Directory.CreateDirectory(parentDir)
            End If
        End Sub

        Private Sub ItemFileCopy(
                                 srcRoot As String,
                                 dstRoot As String,
                                 copiedBySrcRecord As Dictionary(Of ULong, String),
                                 item As MftDecode.TreeDeltaItem_
                                 )

            Dim srcIsAdb As Boolean = PublicVars.SrcEp.IsAdb
            Dim dstIsAdb As Boolean = PublicVars.DstEp.IsAdb
            If srcIsAdb OrElse dstIsAdb Then
                AdbRemote.ItemFileCopyAdb(srcRoot, dstRoot, item, srcIsAdb)
                Return
            End If


            Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
            Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))

            Try
                Dim srcInfo As New FileInfo(srcPath)
                Dim srcAttrs As FileAttributes = srcInfo.Attributes
                Dim srcLastWriteUtc As Date = srcInfo.LastWriteTimeUtc
                Dim srcSize As Long = srcInfo.Length

                Dim dstTs As Date? = Nothing
                Dim dstSize As Long? = Nothing
                Dim dstMetaExists As Boolean = ReadFileMeta(dstPath, dstTs, dstSize)

                Dim existingDstTarget As String = Nothing
                Dim linked As Boolean = False

                If item.IsHardLink AndAlso copiedBySrcRecord.TryGetValue(item.SrcRecordIndex, existingDstTarget) Then
                    ' CreateHardLinkW requires lpFileName not to exist yet.
                    If ConsoleOutput.WriteAction(MftDecode.ETreeDeltaAction.CopyHardlink, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                        EnsureParentDirectory(dstPath)
                        If dstMetaExists Then
                            ClearBlockingAttributes(dstPath)
                        End If
                        If File.Exists(dstPath) Then
                            File.Delete(dstPath)
                        End If
                        If CreateHardLinkW(dstPath, existingDstTarget, IntPtr.Zero) Then
                            linked = True
                        End If
                    Else
                        ' Suppress duplicate CopyNew/CopyModified log output during dry-run.
                        linked = True
                    End If
                End If

                If Not linked Then
                    If PublicVars.UseCreateLink Then
                        Dim linkTarget As String = Path.Combine(PublicVars.SrcEp.CopyRoot, item.RelativePath)
                        Dim existingInfo As New FileInfo(dstPath)
                        Dim linkEntryExists As Boolean = existingInfo.Exists OrElse existingInfo.LinkTarget IsNot Nothing
                        Dim alreadyValid As Boolean =
                            linkEntryExists AndAlso
                            String.Equals(existingInfo.LinkTarget, linkTarget, StringComparison.OrdinalIgnoreCase)

                        If Not alreadyValid AndAlso
                           ConsoleOutput.WriteAction(MftDecode.ETreeDeltaAction.CopyReparse, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                            EnsureParentDirectory(dstPath)
                            If dstMetaExists Then
                                ClearBlockingAttributes(dstPath)
                            End If
                            If linkEntryExists Then
                                File.Delete(dstPath)
                            End If
                            Dim flags As UInteger = SYMBOLIC_LINK_FLAG_FILE Or SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE
                            If Not CreateSymbolicLinkW(dstPath, linkTarget, flags) Then
                                Throw New ComponentModel.Win32Exception(
                                                                        Marshal.GetLastWin32Error(),
                                                                        $"CreateSymbolicLinkW failed: '{dstPath}' -> '{linkTarget}'")
                            End If
                        End If
                    Else
                        Dim isDstTimeFix As Boolean =
                                PublicVars.UseDst AndAlso
                                dstTs.HasValue AndAlso
                                dstSize.HasValue AndAlso
                                dstSize.Value = srcSize AndAlso
                                Math.Abs(Math.Abs(srcLastWriteUtc.Ticks - dstTs.Value.Ticks) - TimeSpan.TicksPerHour) <= 2L * TimeSpan.TicksPerSecond

                        If isDstTimeFix Then
                            If ConsoleOutput.WriteAction(MftDecode.ETreeDeltaAction.FixDstTime, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                                If dstMetaExists Then
                                    ClearBlockingAttributes(dstPath)
                                End If
                                File.SetLastWriteTimeUtc(dstPath, srcLastWriteUtc)
                                File.SetAttributes(dstPath, srcAttrs)
                            End If

                        ElseIf ConsoleOutput.WriteAction(item.Action, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                            EnsureParentDirectory(dstPath)
                            If dstMetaExists Then
                                ClearBlockingAttributes(dstPath)
                            End If
                            CopyAndVerify(srcPath, dstPath, item.RelativePath)
                            ' Always apply LastWriteTimeUtc before restoring attributes so ReadOnly does not block it.
                            File.SetLastWriteTimeUtc(dstPath, srcLastWriteUtc)
                            File.SetAttributes(dstPath, srcAttrs)
                        End If
                    End If
                End If

                If item.IsHardLink AndAlso Not copiedBySrcRecord.ContainsKey(item.SrcRecordIndex) Then
                    copiedBySrcRecord(item.SrcRecordIndex) = dstPath
                End If

            Catch ex As IOException
                ' Append a /VSS hint on Windows sharing (32) or byte-range lock (33) violations when /VSS is off.
                Const ERROR_SHARING_VIOLATION As Integer = 32
                Const ERROR_LOCK_VIOLATION As Integer = 33
                Dim win32Code As Integer = ex.HResult And &HFFFF
                If (win32Code = ERROR_SHARING_VIOLATION OrElse win32Code = ERROR_LOCK_VIOLATION) AndAlso Not PublicVars.UseVSS Then
                    Dim withHint As New IOException(
                                                    $"{ex.Message} Hint: The file is in use by another process — re-run with /VSS to copy from a Volume Shadow Copy snapshot.",
                                                    ex)
                    ConsoleOutput.WriteErrorException(item.Action, item.RelativePath, withHint)
                Else
                    ConsoleOutput.WriteErrorException(item.Action, item.RelativePath, ex)
                End If

            Catch ex As Exception
                ConsoleOutput.WriteErrorException(item.Action, item.RelativePath, ex)
            End Try
        End Sub

        ''' <summary>
        ''' Streams srcPath to dstPath using write-through buffering and optionally verifies
        ''' the written destination file against the source SHA-256 hash.
        ''' </summary>
        Private Sub CopyAndVerify(
                                  srcPath As String,
                                  dstPath As String,
                                  Optional displayPath As String = Nothing,
                                  Optional bufferSize As Integer = 1024 * 1024
                                  )
            Dim buffer(bufferSize - 1) As Byte
            Dim srcHash As Byte() = Nothing
            Dim sw As Stopwatch = Stopwatch.StartNew()
            Dim phaseSw As Stopwatch = Stopwatch.StartNew()
            Dim lastUpdateMs As Long = 0L
            Dim progressShown As Boolean = False
            Dim lastLineLength As Integer = 0
            Dim progressRow As Integer = -1
            Dim label As String = If(String.IsNullOrEmpty(displayPath), Path.GetFileName(dstPath), displayPath)

            Try
                Using hasher As SHA256 = If(PublicVars.UseVerify, SHA256.Create(), Nothing)
                    DoCopy(
                           srcPath, dstPath, bufferSize, buffer, srcHash,
                           sw, phaseSw, lastUpdateMs, progressShown, lastLineLength,
                           label, hasher, progressRow)
                End Using

                If PublicVars.UseVerify Then
                    DoVerify(
                             dstPath, bufferSize, buffer, srcHash,
                             sw, phaseSw, lastUpdateMs, progressShown, lastLineLength,
                             label, progressRow)
                End If
            Finally
                sw.Stop()
                phaseSw.Stop()
                If progressShown Then
                    ConsoleOutput.ClearProgressLine(lastLineLength)
                End If
            End Try
        End Sub

        Private Sub DoCopy(
                           srcPath As String,
                           dstPath As String,
                           bufferSize As Integer,
                           buffer() As Byte,
                           ByRef srcHash() As Byte,
                           sw As Stopwatch,
                           phaseSw As Stopwatch,
                           ByRef lastUpdateMs As Long,
                           ByRef progressShown As Boolean,
                           ByRef lastLineLength As Integer,
                           label As String,
                           hasher As SHA256,
                           ByRef progressRow As Integer
                           )

            Using srcStream As New FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, FileOptions.SequentialScan)

                Dim totalBytes As Long = srcStream.Length
                Dim copiedBytes As Long = 0L

                Using dstStream As New FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, FileOptions.WriteThrough Or FileOptions.SequentialScan)

                    While True
                        Dim read As Integer = srcStream.Read(buffer, 0, buffer.Length)
                        If read = 0 Then
                            Exit While
                        End If

                        hasher?.TransformBlock(buffer, 0, read, Nothing, 0)

                        dstStream.Write(buffer, 0, read)
                        copiedBytes += read

                        ConsoleOutput.UpdateProgressIfSlow("Copy", label, copiedBytes, totalBytes,
                                                           swTotal:=sw, swPhase:=phaseSw,
                                                           lastUpdateMs, progressShown, lastLineLength,
                                                           progressRow:=progressRow)
                    End While

                    If hasher IsNot Nothing Then
                        hasher.TransformFinalBlock(Array.Empty(Of Byte)(), 0, 0)
                        srcHash = hasher.Hash
                    End If

                    dstStream.Flush(flushToDisk:=True)
                End Using
            End Using
        End Sub

        Private Sub DoVerify(
                             dstPath As String,
                             bufferSize As Integer,
                             buffer() As Byte,
                             srcHash() As Byte,
                             sw As Stopwatch,
                             phaseSw As Stopwatch,
                             ByRef lastUpdateMs As Long,
                             ByRef progressShown As Boolean,
                             ByRef lastLineLength As Integer,
                             label As String,
                             ByRef progressRow As Integer
                             )
            phaseSw.Restart()

            ' Read the written destination file back sequentially and compare SHA-256 digests.
            Dim dstHash As Byte()
            Using verifyHasher As SHA256 = SHA256.Create()
                Using verifyStream As New FileStream(
                                                     dstPath,
                                                     FileMode.Open,
                                                     FileAccess.Read,
                                                     FileShare.Read,
                                                     bufferSize,
                                                     FileOptions.SequentialScan)

                    Dim totalVerifyBytes As Long = verifyStream.Length
                    Dim verifiedBytes As Long = 0L
                    While True
                        Dim read As Integer = verifyStream.Read(buffer, 0, buffer.Length)
                        If read = 0 Then
                            Exit While
                        End If
                        verifyHasher.TransformBlock(buffer, 0, read, Nothing, 0)
                        verifiedBytes += read
                        ConsoleOutput.UpdateProgressIfSlow(
                                                           "Verify", label, verifiedBytes, totalVerifyBytes,
                                                           swTotal:=sw, swPhase:=phaseSw,
                                                           lastUpdateMs, progressShown, lastLineLength,
                                                           progressRow:=progressRow)
                    End While
                    verifyHasher.TransformFinalBlock(Array.Empty(Of Byte)(), 0, 0)
                    dstHash = verifyHasher.Hash
                End Using
            End Using
            If Not CryptographicOperations.FixedTimeEquals(srcHash, dstHash) Then
                Throw New IOException($"Verify failed (SHA-256 mismatch): '{dstPath}'")
            End If
        End Sub

    End Module

End Namespace
