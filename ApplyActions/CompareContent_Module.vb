Imports System.IO

Namespace ApplyActions

    ''' <summary>
    ''' Compares source and destination file content for delta items marked as CompareContent.
    ''' </summary>
    '''
    Friend Module CompareContent_Module

        Private _checkedFiles As Long = 0L
        Private _totalBytesCompared As Long = 0L
        Private _mismatchCount As Long = 0L

        Public Sub ApplyContentCompare(
                                       srcRoot As String,
                                       dstRoot As String,
                                       deltas As List(Of MftDecode.TreeDeltaItem_)
                                       )

            Dim swCompare As New Stopwatch
            swCompare.Start()
            Dim itemsToCompare = deltas.Where(Function(d) d.Action = MftDecode.ETreeDeltaAction.CompareContent).
                                        OrderBy(Function(d) d.SrcRecordIndex).
                                        ToList()

            Dim comparedSrcRecords As New HashSet(Of ULong)()
            Const bufferSize As Integer = 1024 * 1024
            Dim srcBuf(bufferSize - 1) As Byte
            Dim dstBuf(bufferSize - 1) As Byte

            _checkedFiles = 0L
            _totalBytesCompared = 0L
            _mismatchCount = 0L

            For Each item In itemsToCompare
                ItemContentCompare(srcRoot, dstRoot, comparedSrcRecords, srcBuf, dstBuf, item)
            Next item

            swCompare.Stop()
            ConsoleOutput.ClearProgressLine(Console.WindowWidth)
            ConsoleOutput.WriteLineTimeCount(phase:="Compare checks", sw:=swCompare, nr:=_checkedFiles, desc:="files checked")
            ConsoleOutput.WriteLineTimeCount(phase:="Compare mismatches", sw:=swCompare, nr:=_mismatchCount, desc:="mismatch(es)")
            ConsoleOutput.WriteLineTimeCount(phase:="Compare totalbytes", sw:=swCompare, nr:=_totalBytesCompared, desc:=$"{ConsoleOutput.FormatFileSize(_totalBytesCompared)} read per side")
        End Sub

        Private Sub ItemContentCompare(
                                       srcRoot As String,
                                       dstRoot As String,
                                       comparedSrcRecords As HashSet(Of ULong),
                                       srcBuf() As Byte,
                                       dstBuf() As Byte,
                                       item As MftDecode.TreeDeltaItem_
                                       )

            ' Skip duplicate hardlink paths pointing to an already compared source $MFT record.
            If item.IsHardLink AndAlso Not comparedSrcRecords.Add(item.SrcRecordIndex) Then
                Return
            End If

            Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
            Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))

            Try
                Dim fileBytesRead As Long = 0L
                Dim isEqual As Boolean = AreFilesByteEqual(srcPath, dstPath, srcBuf, dstBuf, item.RelativePath, fileBytesRead)
                _checkedFiles += 1L
                _totalBytesCompared += fileBytesRead

                If Not isEqual Then
                    _mismatchCount += 1L
                    PublicVars.ErrorCount += 1
                    Dim srcTs As Date = IO.File.GetLastWriteTimeUtc(srcPath)
                    Dim dstTs As Date = IO.File.GetLastWriteTimeUtc(dstPath)
                    Dim srcLen As Long = New FileInfo(srcPath).Length
                    Dim dstLen As Long = New FileInfo(dstPath).Length
                    ConsoleOutput.WriteAction(MftDecode.ETreeDeltaAction.CopyModified, item.RelativePath, srcTs, srcLen, dstTs, dstLen)
                End If

            Catch ex As Exception
                ConsoleOutput.WriteErrorEx(item.Action, item.RelativePath, ex)
            End Try
        End Sub

        Private Function AreFilesByteEqual(
                                           srcPath As String,
                                           dstPath As String,
                                           srcBuf As Byte(),
                                           dstBuf As Byte(),
                                           displayPath As String,
                                           ByRef bytesReadPerSide As Long
                                           ) As Boolean
            bytesReadPerSide = 0L
            Dim swCompare As Stopwatch = Stopwatch.StartNew()
            Dim swPhase As Stopwatch = Stopwatch.StartNew()
            Dim lastUpdateMs As Long = 0L
            Dim progressShown As Boolean = False
            Dim lastLineLength As Integer = 0

            ConsoleOutput.ClearProgressLine(Console.WindowWidth)
            ConsoleOutput.WriteColored(vbCr, PublicVars.StatusColor())

            Try
                Using srcStream As New FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, srcBuf.Length, FileOptions.SequentialScan),
                      dstStream As New FileStream(dstPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, dstBuf.Length, FileOptions.SequentialScan)

                    If srcStream.Length <> dstStream.Length Then
                        Return False
                    End If

                    Dim totalBytes As Long = srcStream.Length

                    While True
                        Dim srcRead As Integer = ReadFullChunk(srcStream, srcBuf)
                        Dim dstRead As Integer = ReadFullChunk(dstStream, dstBuf)
                        bytesReadPerSide += Math.Max(srcRead, dstRead)

                        If srcRead <> dstRead Then
                            Return False
                        End If
                        If srcRead = 0 Then
                            Return True
                        End If

                        If Not srcBuf.AsSpan(0, srcRead).SequenceEqual(dstBuf.AsSpan(0, dstRead)) Then
                            Return False
                        End If

                        Dim progressRow As Integer = Console.CursorTop
                        ConsoleOutput.UpdateProgressAtRow(
                                                          phase:="Compare", label:=displayPath,
                                                          doneBytes:=bytesReadPerSide, totalBytes:=totalBytes,
                                                          swTotal:=swCompare, swPhase:=swPhase,
                                                          lastUpdateMs:=lastUpdateMs, progressShown:=progressShown,
                                                          lastLineLength:=lastLineLength, rowIndex:=progressRow)
                    End While
                End Using

            Finally
                swCompare.Stop()
                swPhase.Stop()
                If progressShown Then
                    ConsoleOutput.WriteColored(vbCr, PublicVars.StatusColor())
                End If
            End Try

            Return False
        End Function

        Private Function ReadFullChunk(stream As FileStream, buffer As Byte()) As Integer
            Dim total As Integer = 0
            While total < buffer.Length
                Dim read As Integer = stream.Read(buffer, total, buffer.Length - total)
                If read = 0 Then
                    Exit While
                End If
                total += read
            End While
            Return total
        End Function

    End Module

End Namespace
