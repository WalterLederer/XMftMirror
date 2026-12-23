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
        Dim sizeVal = If(size, 0)
        Dim line = $"{GetTimestamp()} [{action,12}] "
        Dim len2 = line.Length
        line &= $"{tsText} | {FormatFileSize(sizeVal)}"
        line &= $" | {relativePath}"

        Dim line2 = ""
        If dstUtcTime.HasValue OrElse dstSize.HasValue Then
            Dim dstTsText = If(dstUtcTime.HasValue, dstUtcTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), "-")
            Dim dstSizeVal = If(dstSize, 0)
            line2 = $"{Space(len2 - 6)} dst| {dstTsText} | {FormatFileSize(dstSizeVal)} |"
        End If

        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            If PublicVars.UseDryRun Then
                Console.ForegroundColor = ConsoleColor.Blue
            Else
                Console.ForegroundColor = ConsoleColor.White
            End If
            Console.WriteLine($"{line}")
            If line2 <> "" Then
                Console.ForegroundColor = ConsoleColor.Blue
                Console.WriteLine($"{line2}")
            End If
        Finally
            Console.ForegroundColor = prevColor
        End Try

        Return Not PublicVars.UseDryRun
    End Function

    Public Sub WriteError(
                          action As MftDecode.ETreeDeltaAction,
                          relativePath As String,
                          ex As Exception
                          )
        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            Console.ForegroundColor = ConsoleColor.Red
            Dim s = $"{GetTimestamp()} [{action}] ""{relativePath}"" -> ERROR: {ex.Message}"
            Console.WriteLine(s)
        Finally
            Console.ForegroundColor = prevColor
        End Try

        PublicVars.ErrorCount += 1
    End Sub

    Public Sub WriteInfo(line As String)
        Dim prevColor As ConsoleColor = Console.ForegroundColor
        Try
            Console.ForegroundColor = ConsoleColor.Gray
            Console.WriteLine($"{GetTimestamp()} {line}")
        Finally
            Console.ForegroundColor = prevColor
        End Try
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

End Module
