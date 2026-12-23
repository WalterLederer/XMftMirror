Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography

Namespace ApplyActions

    Friend Module FileCopy_Module


        <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function CreateHardLinkW(
                                         lpFileName As String,
                                         lpExistingFileName As String,
                                         lpSecurityAttributes As IntPtr
                                         ) As Boolean
        End Function

        Public Sub ApplyFileCopy(
                                 srcRoot As String,
                                 dstRoot As String,
                                 deltas As List(Of MftDecode.TreeDeltaItem_),
                                 unchangedBySrcRecord As Dictionary(Of ULong, String)
                                 )
            ' Neue und geänderte Dateien kopieren + verifizieren (nach SrcRecordIndex sortiert)
            Dim filesToCopy = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.CopyNew OrElse d.Action = MftDecode.ETreeDeltaAction.CopyModified).
                                     OrderBy(Function(d) d.SrcRecordIndex)

            Dim copiedBySrcRecord As New Dictionary(Of ULong, String)
            If unchangedBySrcRecord IsNot Nothing Then
                For Each kvp In unchangedBySrcRecord
                    Dim existingFull As String = EnsureExtendedPath(Path.Combine(dstRoot, kvp.Value))
                    If File.Exists(existingFull) Then
                        copiedBySrcRecord(kvp.Key) = existingFull
                    End If
                Next kvp
            End If

            For Each item In filesToCopy
                Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
                Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))

                Try
                    Dim parentDir As String = Path.GetDirectoryName(dstPath)
                    If Not String.IsNullOrEmpty(parentDir) Then
                        If Not PublicVars.UseDryRun Then
                            Directory.CreateDirectory(parentDir)
                        End If
                    End If

                    Dim srcInfo As New FileInfo(srcPath)
                    Dim srcAttrs As FileAttributes = srcInfo.Attributes
                    Dim srcLastWriteUtc As Date = srcInfo.LastWriteTimeUtc
                    Dim srcSize As Long = srcInfo.Length

                    Dim dstTs As Date? = Nothing
                    Dim dstSize As Long? = Nothing
                    If ReadFileMeta(dstPath, dstTs, dstSize) Then
                        If Not PublicVars.UseDryRun Then
                            ClearBlockingAttributes(dstPath)
                        End If
                    End If

                    Dim existingDstTarget As String = Nothing
                    Dim linked As Boolean = False

                    If item.IsHardLink AndAlso copiedBySrcRecord.TryGetValue(item.SrcRecordIndex, existingDstTarget) Then
                        ' CreateHardLinkW verlangt, dass lpFileName noch nicht existiert

                        If WriteAction(MftDecode.ETreeDeltaAction.CopyHardlink, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                            If File.Exists(dstPath) Then
                                File.Delete(dstPath)
                            End If
                            If CreateHardLinkW(dstPath, existingDstTarget, IntPtr.Zero) Then
                                linked = True
                            End If
                        End If
                    End If

                    If Not linked Then
                        If WriteAction(item.Action, item.RelativePath, srcLastWriteUtc, srcSize, dstTs, dstSize) Then
                            CopyAndVerify(srcPath, dstPath, item.RelativePath)
                            File.SetLastWriteTimeUtc(dstPath, srcLastWriteUtc)
                            File.SetAttributes(dstPath, srcAttrs)
                        End If

                        If item.IsHardLink AndAlso Not copiedBySrcRecord.ContainsKey(item.SrcRecordIndex) Then
                            copiedBySrcRecord(item.SrcRecordIndex) = dstPath
                        End If
                    End If

                Catch ex As Exception
                    WriteError(item.Action, item.RelativePath, ex)
                End Try
            Next item
        End Sub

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
            Dim label As String = If(String.IsNullOrEmpty(displayPath), Path.GetFileName(dstPath), displayPath)
            Dim progressRow As Integer = -1

            Try
                Using hasher As SHA256 = SHA256.Create()
                    DoCopy(srcPath, dstPath, bufferSize, buffer, srcHash, sw, phaseSw, lastUpdateMs, progressShown, lastLineLength, label, hasher,
                           progressRow:=progressRow)
                End Using

                If PublicVars.UseVerify Then
                    DoVerify(dstPath, bufferSize, buffer, srcHash, sw, phaseSw, lastUpdateMs, progressShown, lastLineLength, label,
                             progressRow:=progressRow)
                End If

            Finally
                sw.Stop()
                If progressShown Then
                    ClearProgressLine(lastLineLength, progressRow:=progressRow)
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
                           progressRow As Integer
                           )
            Using srcStream As New FileStream(
                                              srcPath,
                                              FileMode.Open,
                                              FileAccess.Read,
                                              FileShare.ReadWrite,
                                              bufferSize,
                                              FileOptions.SequentialScan)

                Dim totalBytes As Long = srcStream.Length
                Dim copiedBytes As Long = 0L

                Using dstStream As New FileStream(
                                                  dstPath,
                                                  FileMode.Create,
                                                  FileAccess.Write,
                                                  FileShare.None,
                                                  bufferSize,
                                                  FileOptions.WriteThrough Or FileOptions.SequentialScan)

                    While True
                        Dim read As Integer = srcStream.Read(buffer, 0, buffer.Length)
                        If read = 0 Then
                            Exit While
                        End If

                        hasher.TransformBlock(buffer, 0, read, Nothing, 0)
                        dstStream.Write(buffer, 0, read)
                        copiedBytes += read

                        UpdateProgressIfSlow("Copy", label, copiedBytes, totalBytes, totalSw:=sw, phaseSw:=phaseSw,
                                             lastUpdateMs, progressShown, lastLineLength, progressRow:=progressRow)
                    End While

                    hasher.TransformFinalBlock(Array.Empty(Of Byte)(), 0, 0)
                    srcHash = hasher.Hash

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
                             progressRow As Integer
                             )

            phaseSw.Restart()

            ' Zieldatei zurücklesen und SHA-256 vergleichen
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

                        UpdateProgressIfSlow("Verify", label, verifiedBytes, totalVerifyBytes, totalSw:=sw, phaseSw:=phaseSw,
                                             lastUpdateMs, progressShown, lastLineLength, progressRow:=progressRow)
                    End While

                    verifyHasher.TransformFinalBlock(Array.Empty(Of Byte)(), 0, 0)
                    dstHash = verifyHasher.Hash
                End Using
            End Using

            If Not CryptographicOperations.FixedTimeEquals(srcHash, dstHash) Then
                Throw New IOException($"Verify failed (SHA-256 mismatch): '{dstPath}'")
            End If
        End Sub

        Private Sub UpdateProgressIfSlow(
                                         phase As String,
                                         label As String,
                                         doneBytes As Long,
                                         totalBytes As Long,
                                         totalSw As Stopwatch,
                                         phaseSw As Stopwatch,
                                         ByRef lastUpdateMs As Long,
                                         ByRef progressShown As Boolean,
                                         ByRef lastLineLength As Integer,
                                         ByRef progressRow As Integer)

            If Console.IsOutputRedirected Then
                Return
            End If

            Dim elapsedMs As Long = totalSw.ElapsedMilliseconds
            If elapsedMs < 1000L Then
                Return
            End If

            If progressShown AndAlso elapsedMs - lastUpdateMs < 100L Then
                Return
            End If

            lastUpdateMs = elapsedMs

            If Not progressShown Then
                progressShown = True
                Try
                    progressRow = Console.CursorTop
                Catch
                    progressRow = -1
                End Try
            End If

            Dim ratio As Double = If(totalBytes > 0L, Math.Min(1.0R, Math.Max(0.0R, CDbl(doneBytes) / CDbl(totalBytes))), 1.0R)
            Dim percent As Double = ratio * 100.0R

            Const barWidth As Integer = 20
            Dim filled As Integer = CInt(Math.Round(ratio * barWidth))
            Dim bar As String = New String("█"c, filled) & New String("░"c, barWidth - filled)

            Dim phaseSec As Double = phaseSw.Elapsed.TotalSeconds
            Dim bytesPerSec As Double = If(phaseSec > 0.0R, CDbl(doneBytes) / phaseSec, 0.0R)
            Dim mbPerSec As Double = bytesPerSec / (1024.0R * 1024.0R)

            Dim etaText As String = "--:--"
            If bytesPerSec > 0.0R AndAlso totalBytes > doneBytes Then
                Dim eta As TimeSpan = TimeSpan.FromSeconds((CDbl(totalBytes - doneBytes)) / bytesPerSec)
                etaText = If(
                             eta.TotalHours >= 1.0R,
                             $"{CInt(Math.Floor(eta.TotalHours))}:{eta.Minutes:00}:{eta.Seconds:00}",
                             $"{eta.Minutes:00}:{eta.Seconds:00}")
            ElseIf doneBytes >= totalBytes Then
                etaText = "00:00"
            End If

            Dim prefix As String = $"[{phase,-6}] [{bar}] {percent,5:F1}% {mbPerSec,6:F1} MB/s ETA {etaText} "

            Dim maxWidth As Integer = 78
            Try
                maxWidth = Math.Max(40, Math.Min(Console.WindowWidth, Console.BufferWidth) - 2)
            Catch
            End Try

            Dim maxLabelLen As Integer = Math.Max(8, maxWidth - prefix.Length)
            Dim shortLabel As String = ShortenLeft(label, maxLabelLen)
            Dim text As String = prefix & shortLabel

            Dim padded As String = If(text.Length < lastLineLength, text.PadRight(lastLineLength), text)
            lastLineLength = text.Length

            If progressRow >= 0 Then
                Try
                    Console.SetCursorPosition(0, progressRow)
                    Console.Write(padded)
                    Return
                Catch
                End Try
            End If

            Console.Write(vbCr & padded)
        End Sub

        Private Function ShortenLeft(text As String, maxLen As Integer) As String
            If String.IsNullOrEmpty(text) OrElse text.Length <= maxLen Then
                Return text
            End If
            If maxLen <= 3 Then
                Return text.Substring(text.Length - maxLen)
            End If
            Return String.Concat("...", text.AsSpan(text.Length - (maxLen - 3)))
        End Function

        Private Sub ClearProgressLine(lineLength As Integer, progressRow As Integer)
            If lineLength <= 0 Then
                Return
            End If

            If progressRow >= 0 Then
                Try
                    Console.SetCursorPosition(0, progressRow)
                    Console.Write(New String(" "c, lineLength))
                    Console.SetCursorPosition(0, progressRow)
                    Return
                Catch
                End Try
            End If

            Console.Write(vbCr & New String(" "c, lineLength) & vbCr)
        End Sub

    End Module

End Namespace
