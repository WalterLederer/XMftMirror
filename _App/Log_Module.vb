Friend Module Log_Module

    Public Sub WriteAction(
                           action As ETreeDeltaAction,
                           relativePath As String,
                           utcTime As Date?,
                           size As Long?,
                           Optional dstUtcTime As Date? = Nothing,
                           Optional dstSize As Long? = Nothing
                           )

        Dim tsText = If(utcTime.HasValue, utcTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), "-")
        Dim sizeText = If(size.HasValue, $"{size.Value:N0}", "-")
        Dim line = $"[{action}] ""{relativePath}"" | {tsText} | {FormatFileSize(sizeText)}"

        If dstUtcTime.HasValue OrElse dstSize.HasValue Then
            Dim dstTsText = If(dstUtcTime.HasValue, dstUtcTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), "-")
            Dim dstSizeText = If(dstSize.HasValue, $"{dstSize.Value:N0}", "-")
            line &= $" | dst({dstTsText} | {FormatFileSize(dstSizeText)})"
        End If

        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            Console.ForegroundColor = ConsoleColor.White
            Console.WriteLine($"{GetTimestamp()} {line}")
        Finally
            Console.ForegroundColor = prevColor
        End Try
    End Sub

    Public Sub WriteError(
                          action As ETreeDeltaAction,
                          relativePath As String,
                          ex As Exception
                          )
        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            Console.ForegroundColor = ConsoleColor.Red
            Console.WriteLine($"{GetTimestamp()} [{action}] ""{relativePath}"" -> ERROR: {ex.Message}")
        Finally
            Console.ForegroundColor = prevColor
        End Try
        ErrorCount += 1
    End Sub

    Public Sub WriteInfo(line As String)
        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            Console.ForegroundColor = ConsoleColor.Gray
            Console.WriteLine($"{GetTimestamp()} {line}")
        Finally
            Console.ForegroundColor = prevColor
        End Try
        ErrorCount += 1
    End Sub

    Private Function FormatFileSize(size As Long?) As String
        If Not size.HasValue Then
            Return "-"
        End If

        Dim bytes As Long = size.Value
        If bytes < 1024L Then
            Return $"{bytes} B"
        End If

        Dim units As String() = {"KB", "MB", "GB", "TB"}
        Dim value As Double = bytes / 1024.0R
        Dim unitIndex As Integer = 0

        While value >= 1024.0R AndAlso unitIndex < units.Length - 1
            value /= 1024.0R
            unitIndex += 1
        End While

        Return $"{value:0.0} {units(unitIndex)}"
    End Function

    Private Function GetTimestamp() As String
        Return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
    End Function

End Module
