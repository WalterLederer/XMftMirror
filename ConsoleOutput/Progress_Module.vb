Namespace ConsoleOutput

    ''' <summary>
    ''' Renders and clears single-line and multi-row console progress bars using a single
    ''' shared formatting and locking path.
    ''' </summary>
    Friend Module Progress_Module

        Private ReadOnly _progressLock As New Object()
        Private _reservedWindowWidth As Integer = -1
        Private _reservedRowsValid As Boolean = False

        ''' <summary>
        ''' Reserves rowCount consecutive console lines upfront and hides the cursor so
        ''' parallel progress bars never overwrite each other or flicker.
        ''' </summary>
        Friend Function ReserveProgressRows(rowCount As Integer) As Integer
            If Console.IsOutputRedirected OrElse rowCount <= 0 Then
                Return -1
            End If

            SyncLock _progressLock
                Try
                    Console.CursorVisible = False
                    For i As Integer = 1 To rowCount
                        Console.WriteLine()
                    Next i

                    _reservedWindowWidth = Console.WindowWidth
                    _reservedRowsValid = True

                    Return Math.Max(0, Console.CursorTop - rowCount)
                Catch
                    Return -1
                End Try
            End SyncLock
        End Function

        ''' <summary>
        ''' Single-line progress wrapper for file copy, verify, and content compare loops.
        ''' Captures the current cursor row on first draw and updates it in place.
        ''' </summary>
        Friend Sub UpdateProgressIfSlow(
                                        phase As String,
                                        label As String,
                                        doneBytes As Long,
                                        totalBytes As Long,
                                        swTotal As Stopwatch,
                                        swPhase As Stopwatch,
                                        ByRef lastUpdateMs As Long,
                                        ByRef progressShown As Boolean,
                                        ByRef lastLineLength As Integer,
                                        ByRef progressRow As Integer
                                        )
            RenderProgress(
                           phase, label, doneBytes, totalBytes,
                           swTotal, swPhase,
                           lastUpdateMs, progressShown, lastLineLength,
                           progressRow,
                           captureRowOnFirstDraw:=True)
        End Sub

        ''' <summary>
        ''' Explicit-row progress wrapper for parallel $MFT scans using pre-reserved rows.
        ''' </summary>
        Friend Sub UpdateProgressAtRow(
                                       phase As String,
                                       label As String,
                                       doneBytes As Long,
                                       totalBytes As Long,
                                       swTotal As Stopwatch,
                                       swPhase As Stopwatch,
                                       ByRef lastUpdateMs As Long,
                                       ByRef progressShown As Boolean,
                                       ByRef lastLineLength As Integer,
                                       rowIndex As Integer
                                       )
            If rowIndex < 0 Then
                Return
            End If

            Dim targetRow As Integer = rowIndex
            RenderProgress(
                           phase, label, doneBytes, totalBytes,
                           swTotal, swPhase,
                           lastUpdateMs, progressShown, lastLineLength,
                           targetRow,
                           captureRowOnFirstDraw:=False)
        End Sub

        Private Sub RenderProgress(
                                   phase As String,
                                   label As String,
                                   doneBytes As Long,
                                   totalBytes As Long,
                                   swTotal As Stopwatch,
                                   swPhase As Stopwatch,
                                   ByRef lastUpdateMs As Long,
                                   ByRef progressShown As Boolean,
                                   ByRef lastLineLength As Integer,
                                   ByRef targetRow As Integer,
                                   captureRowOnFirstDraw As Boolean
                                   )

            Dim elapsedMs As Long = swTotal.ElapsedMilliseconds

            If Console.IsOutputRedirected Then
                Return
            End If

            Dim isMultiRow As Boolean = Not captureRowOnFirstDraw
            Dim isInitialZero As Boolean = (isMultiRow AndAlso doneBytes = 0L AndAlso totalBytes = 0L AndAlso Not progressShown)
            Dim isComplete As Boolean = (totalBytes > 0L AndAlso doneBytes >= totalBytes)

            If Not isInitialZero AndAlso Not (isMultiRow AndAlso isComplete) AndAlso elapsedMs < 1000L Then
                Return
            End If

            If progressShown AndAlso Not isComplete AndAlso (elapsedMs - lastUpdateMs) < 200L Then
                Return
            End If

            lastUpdateMs = elapsedMs

            Dim ratio As Double = If(
                                     totalBytes > 0L,
                                     Math.Min(1.0R, Math.Max(0.0R, CDbl(doneBytes) / CDbl(totalBytes))),
                                     0.0R)
            Dim percent As Double = ratio * 100.0R

            Const barWidth As Integer = 20
            Dim filled As Integer = CInt(Math.Round(ratio * barWidth))
            Dim bar As String = New String("█"c, filled) & New String("░"c, barWidth - filled)

            Dim phaseSec As Double = swPhase.Elapsed.TotalSeconds
            Dim bytesPerSec As Double = If(phaseSec > 0.0R, CDbl(doneBytes) / phaseSec, 0.0R)
            Dim mbPerSec As Double = bytesPerSec / (1024.0R * 1024.0R)

            Dim etaText As String = "--:--"
            If bytesPerSec > 0.0R AndAlso totalBytes > doneBytes Then
                Dim eta As TimeSpan = TimeSpan.FromSeconds(CDbl(totalBytes - doneBytes) / bytesPerSec)
                etaText = If(
                             eta.TotalHours >= 1.0R,
                             $"{CInt(Math.Floor(eta.TotalHours))}:{eta.Minutes:00}:{eta.Seconds:00}",
                             $"{eta.Minutes:00}:{eta.Seconds:00}")
            ElseIf totalBytes > 0L AndAlso doneBytes >= totalBytes Then
                etaText = "00:00"
            End If

            Dim prefix As String = $"[{phase,-16}] [{bar}] {percent,5:F1}% | {mbPerSec,6:F1} MB/s | ETA {etaText}    | "

            SyncLock _progressLock                                                                 ' for progressShown
                If Not progressShown Then
                    progressShown = True
                    Try
                        Console.CursorVisible = False
                    Catch
                    End Try

                    If captureRowOnFirstDraw Then
                        Try
                            targetRow = Console.CursorTop
                        Catch
                            targetRow = -1
                        End Try
                    End If
                End If

                Dim maxWidth As Integer = 78
                Try
                    maxWidth = Math.Max(40, Math.Min(Console.WindowWidth, Console.BufferWidth) - 2)
                Catch
                End Try

                Dim maxLabelLen As Integer = Math.Max(8, maxWidth - prefix.Length)
                Dim text = prefix & ShortenLeft(label, maxLabelLen)
                If text.Length > maxWidth Then
                    text = text.Substring(0, maxWidth)
                End If

                Dim padded As String = If(text.Length < lastLineLength, text.PadRight(lastLineLength), text)
                If padded.Length > maxWidth Then
                    padded = padded.Substring(0, maxWidth)
                End If
                lastLineLength = text.Length

                If _reservedRowsValid AndAlso Console.WindowWidth <> _reservedWindowWidth Then
                    _reservedRowsValid = False
                End If

                ' When the terminal was resized during a multi-row scan, skip redrawing
                ' secondary rows via vbCr so parallel tasks never stack duplicate lines.
                If Not captureRowOnFirstDraw AndAlso Not _reservedRowsValid Then
                    Return
                End If

                ' Only use absolute SetCursorPosition for pre-reserved multi-row bars;
                ' single-line copy/verify/compare bars stay resize-safe with vbCr.
                If Not captureRowOnFirstDraw AndAlso _reservedRowsValid AndAlso targetRow >= 0 AndAlso targetRow < Console.BufferHeight Then
                    Try
                        Dim savedLeft As Integer = Console.CursorLeft
                        Dim savedTop As Integer = Console.CursorTop
                        Console.SetCursorPosition(0, targetRow)
                        WriteColored(padded, PublicVars.StatusColor())
                        Console.SetCursorPosition(savedLeft, Math.Min(savedTop, Console.BufferHeight - 1))

                        Return
                    Catch
                    End Try
                End If

                WriteColored(vbCr & padded, PublicVars.StatusColor())
            End SyncLock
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

        Friend Sub ClearProgressLine(lineLength As Integer)
            If lineLength <= 0 Then
                RestoreCursorVisible()
                Return
            End If

            SyncLock _progressLock
                Try
                    Dim clearLen As Integer = lineLength
                    Try
                        clearLen = Math.Min(lineLength, Math.Max(1, Console.WindowWidth - 1))
                    Catch
                    End Try
                    Console.Write(vbCr & New String(" "c, clearLen) & vbCr)
                Catch
                Finally
                    RestoreCursorVisible()
                End Try
            End SyncLock
        End Sub

        Friend Sub ReleaseProgressRows(firstRow As Integer, rowCount As Integer)
            If Console.IsOutputRedirected OrElse firstRow < 0 OrElse rowCount <= 0 Then
                RestoreCursorVisible()
                Return
            End If

            SyncLock _progressLock
                Try
                    If _reservedRowsValid AndAlso Console.WindowWidth <> _reservedWindowWidth Then
                        _reservedRowsValid = False
                    End If

                    If _reservedRowsValid Then
                        Dim width As Integer = Math.Max(1, Math.Min(Console.WindowWidth, Console.BufferWidth) - 1)
                        Dim blank As New String(" "c, width)
                        For i As Integer = 0 To rowCount - 1
                            Console.SetCursorPosition(0, firstRow + i)
                            Console.Write(blank)
                        Next i
                        Console.SetCursorPosition(0, firstRow)
                    Else
                        ' Cursor position shifted during resize: move to a clean new line.
                        Console.WriteLine()
                    End If
                Catch
                Finally
                    RestoreCursorVisible()
                End Try
            End SyncLock
        End Sub

        Public Sub RestoreCursorVisible()
            Try
                Console.CursorVisible = True
            Catch
            End Try
        End Sub

    End Module

End Namespace
