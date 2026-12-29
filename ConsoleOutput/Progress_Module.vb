Namespace ConsoleOutput

    ''' <summary>
    ''' Renders and clears a single-line or 2-lineconsole progress bar (phase, block bar, percent,
    ''' throughput in MB/s, ETA, and left-truncated path) for transfers lasting longer
    ''' than one second.
    ''' </summary>
    Friend Module Progress_Module

        Private ReadOnly _progressLock As New Object()

        ''' <summary>
        ''' Reserves rowCount consecutive console lines upfront so parallel progress bars
        ''' never overwrite each other or shift row indices when scrolling at the bottom edge.
        ''' Returns the first reserved row index, or -1 when stdout is redirected.
        ''' </summary>
        Friend Function ReserveProgressRows(rowCount As Integer) As Integer
            If Console.IsOutputRedirected OrElse rowCount <= 0 Then
                Return -1
            End If

            SyncLock _progressLock
                Try
                    For i As Integer = 1 To rowCount
                        Console.WriteLine()
                    Next i
                    Return Math.Max(0, Console.CursorTop - rowCount)
                Catch
                    Return -1
                End Try
            End SyncLock
        End Function

        ''' <summary>
        ''' Renders one progress bar at an explicit row index (thread-safe across parallel tasks).
        ''' </summary>
        Friend Sub UpdateProgressAtRow(
                                       phase As String,
                                       label As String,
                                       doneBytes As Long,
                                       totalBytes As Long,
                                       totalSw As Stopwatch,
                                       phaseSw As Stopwatch,
                                       ByRef lastUpdateMs As Long,
                                       ByRef progressShown As Boolean,
                                       ByRef lastLineLength As Integer,
                                       rowIndex As Integer
                                       )
            If Console.IsOutputRedirected OrElse rowIndex < 0 Then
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
            progressShown = True

            Dim ratio As Double = If(
                                     totalBytes > 0L,
                                     Math.Min(1.0R, Math.Max(0.0R, CDbl(doneBytes) / CDbl(totalBytes))),
                                     0.0R)
            Dim percent As Double = ratio * 100.0R

            Const barWidth As Integer = 20
            Dim filled As Integer = CInt(Math.Round(ratio * barWidth))
            Dim bar As String = New String("█"c, filled) & New String("░"c, barWidth - filled)

            Dim phaseSec As Double = phaseSw.Elapsed.TotalSeconds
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

            Dim prefix As String = $"[{phase,-6}] [{bar}] {percent,5:F1}% {mbPerSec,6:F1} MB/s ETA {etaText} "

            SyncLock _progressLock
                Try
                    Dim maxWidth As Integer = Math.Max(40, Math.Min(Console.WindowWidth, Console.BufferWidth) - 2)
                    Dim maxLabelLen As Integer = Math.Max(8, maxWidth - prefix.Length)
                    Dim text As String = prefix & ShortenLeft(label, maxLabelLen)
                    If text.Length > maxWidth Then
                        text = text.Substring(0, maxWidth)
                    End If

                    Dim padded As String = If(text.Length < lastLineLength, text.PadRight(lastLineLength), text)
                    If padded.Length > maxWidth Then
                        padded = padded.Substring(0, maxWidth)
                    End If
                    lastLineLength = text.Length

                    Dim savedLeft As Integer = Console.CursorLeft
                    Dim savedTop As Integer = Console.CursorTop
                    Console.SetCursorPosition(0, rowIndex)
                    Console.Write(padded)
                    Console.SetCursorPosition(savedLeft, savedTop)
                Catch
                End Try
            End SyncLock
        End Sub

        ''' <summary>
        ''' Clears all reserved progress rows and places the cursor back on the first row
        ''' so subsequent ReadMft timing lines print cleanly without blank gaps.
        ''' </summary>
        Friend Sub ReleaseProgressRows(firstRow As Integer, rowCount As Integer)
            If Console.IsOutputRedirected OrElse firstRow < 0 OrElse rowCount <= 0 Then
                Return
            End If

            SyncLock _progressLock
                Try
                    Dim width As Integer = Math.Max(1, Math.Min(Console.WindowWidth, Console.BufferWidth) - 1)
                    Dim blank As New String(" "c, width)
                    For i As Integer = 0 To rowCount - 1
                        Console.SetCursorPosition(0, firstRow + i)
                        Console.Write(blank)
                    Next i
                    Console.SetCursorPosition(0, firstRow)
                Catch
                End Try
            End SyncLock
        End Sub


        ''' <summary>
        ''' Updates the single-line progress indicator when total elapsed time reaches 1,000 ms,
        ''' throttled to at most one redraw every 100 ms. No-op when stdout is redirected.
        ''' </summary>
        Friend Sub UpdateProgressIfSlow(
                                        phase As String,
                                        label As String,
                                        doneBytes As Long,
                                        totalBytes As Long,
                                        totalSw As Stopwatch,
                                        phaseSw As Stopwatch,
                                        ByRef lastUpdateMs As Long,
                                        ByRef progressShown As Boolean,
                                        ByRef lastLineLength As Integer,
                                        ByRef progressRow As Integer
                                        )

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

            Dim ratio As Double = If(
                                     totalBytes > 0L,
                                     Math.Min(1.0R, Math.Max(0.0R, CDbl(doneBytes) / CDbl(totalBytes))),
                                     1.0R)
            Dim percent As Double = ratio * 100.0R

            Const barWidth As Integer = 20
            Dim filled As Integer = CInt(Math.Round(ratio * barWidth))
            Dim bar As String = New String("█"c, filled) & New String("░"c, barWidth - filled)

            Dim phaseSec As Double = phaseSw.Elapsed.TotalSeconds
            Dim bytesPerSec As Double = If(phaseSec > 0.0R, CDbl(doneBytes) / phaseSec, 0.0R)
            Dim mbPerSec As Double = bytesPerSec / (1024.0R * 1024.0R)

            Dim etaText As String = "--:--"
            If bytesPerSec > 0.0R AndAlso totalBytes > doneBytes Then
                Dim eta As TimeSpan = TimeSpan.FromSeconds(CDbl(totalBytes - doneBytes) / bytesPerSec)
                etaText = If(
                             eta.TotalHours >= 1.0R,
                             $"{CInt(Math.Floor(eta.TotalHours))}:{eta.Minutes:00}:{eta.Seconds:00}",
                             $"{eta.Minutes:00}:{eta.Seconds:00}")
            ElseIf doneBytes >= totalBytes Then
                etaText = "00:00"
            End If

            Dim prefix As String = $"[{phase,-6}] [{bar}] {percent,5:F1}% | {mbPerSec,6:F1} MB/s | ETA {etaText} | "

            ' Keep a two-column margin so the terminal never triggers line wrapping on the final column.
            Dim maxWidth As Integer = 78
            Try
                maxWidth = Math.Max(40, Math.Min(Console.WindowWidth, Console.BufferWidth) - 2)
            Catch
            End Try

            Dim maxLabelLen As Integer = Math.Max(8, maxWidth - prefix.Length)
            Dim shortLabel As String = ShortenLeft(label, maxLabelLen)
            Dim text As String = prefix & shortLabel

            ' Guard against ultra-narrow windows where prefix + shortLabel still exceeds maxWidth.
            If text.Length > maxWidth Then
                text = text.Substring(0, maxWidth)
            End If

            Dim padded As String = If(text.Length < lastLineLength, text.PadRight(lastLineLength), text)
            If padded.Length > maxWidth Then
                padded = padded.Substring(0, maxWidth)
            End If
            lastLineLength = text.Length

            Dim progressColor As ConsoleColor = If(PublicVars.ErrorCount > 0, ConsoleColor.Red, ConsoleColor.DarkGreen)
            If progressRow >= 0 Then
                Try
                    Console.SetCursorPosition(0, progressRow)
                    WriteColored(padded, progressColor)
                    Return
                Catch
                End Try
            End If

            WriteLineColored(vbCr & padded, progressColor)
        End Sub

        ''' <summary>
        ''' Truncates a path from the left with a leading ellipsis so the file name stays visible.
        ''' </summary>
        Private Function ShortenLeft(text As String, maxLen As Integer) As String
            If String.IsNullOrEmpty(text) OrElse text.Length <= maxLen Then
                Return text
            End If
            If maxLen <= 3 Then
                Return text.Substring(text.Length - maxLen)
            End If
            Return String.Concat("...", text.AsSpan(text.Length - (maxLen - 3)))
        End Function

        ''' <summary>
        ''' Erases the previously rendered progress line and resets the cursor to column 0
        ''' so subsequent log lines start cleanly.
        ''' </summary>
        Friend Sub ClearProgressLine(lineLength As Integer, progressRow As Integer)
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
