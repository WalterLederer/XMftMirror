Friend Module Log_Module

    Public Function WriteAction(
                                action As MftDecode.ETreeDeltaAction,
                                relativePath As String,
                                utcTime As Date?,
                                size As Long?,
                                Optional dstUtcTime As Date? = Nothing,
                                Optional dstSize As Long? = Nothing
                                ) As Boolean

        Dim tsText = If(utcTime.HasValue, utcTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), "-")
        Dim sizeVal = If(size, 0L)
        Dim line = $"{GetTimestamp()} [{action,12}] "
        Dim len2 = line.Length
        line &= $"{tsText} | {FormatFileSize(sizeVal)}"
        line &= $" | {relativePath}"

        Dim line2 = ""
        If dstUtcTime.HasValue OrElse dstSize.HasValue Then
            Dim dstTsText = If(dstUtcTime.HasValue, dstUtcTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), "-")
            Dim dstSizeVal = If(dstSize, 0L)
            line2 = $"{Space(Math.Max(0, len2 - 6))} dst| {dstTsText} | {FormatFileSize(dstSizeVal)} |"
        End If

        Dim col As ConsoleColor = If(PublicVars.UseDryRun, ConsoleColor.DarkCyan, ConsoleColor.White)
        WriteLineColored(line, col)
        If line2 <> "" Then
            WriteLineColored(line2, ConsoleColor.Blue)
        End If

        Return Not PublicVars.UseDryRun
    End Function

    Public Sub WriteError(
                          action As MftDecode.ETreeDeltaAction,
                          relativePath As String,
                          ex As Exception
                          )
        Dim s = $"{GetTimestamp()} [{action}] ""{relativePath}"" -> ERROR: {ex.Message}"
        WriteLineColored(s, ConsoleColor.Red)

        PublicVars.ErrorCount += 1
    End Sub

    Public Sub WriteInfo(line As String)
        WriteLineColored($"{GetTimestamp()} {line}", ConsoleColor.Gray)
    End Sub

    Private Function FormatFileSize(size As Long) As String
        Dim s As String
        Dim bytes As Long = size
        If bytes < 1024L Then
            s = $"{bytes}  B"
        Else
            Dim units As String() = {"KB", "MB", "GB", "TB"}
            Dim value As Double = bytes / 1024.0R
            Dim unitIndex As Integer = 0

            While value >= 1024.0R AndAlso unitIndex < units.Length - 1
                value /= 1024.0R
                unitIndex += 1
            End While

            s = $"{value:0.00} {units(unitIndex)}"
        End If

        Return s.PadLeft(9)
    End Function

    Private Function GetTimestamp() As String
        Return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
    End Function

    Private ReadOnly _logGate As New Object()

    Friend Sub WriteLineColored(msg As String, col As ConsoleColor)
        SyncLock _logGate
            Dim saved = Console.ForegroundColor
            Console.ForegroundColor = col
            Console.WriteLine(msg)
            Console.ForegroundColor = saved
        End SyncLock
    End Sub

    Friend Sub WriteColored(msg As String, col As ConsoleColor)
        SyncLock _logGate
            Dim saved = Console.ForegroundColor
            Console.ForegroundColor = col
            Console.Write(msg)
            Console.ForegroundColor = saved
        End SyncLock
    End Sub

End Module
