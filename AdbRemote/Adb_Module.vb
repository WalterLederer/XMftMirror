Namespace AdbRemote

    Friend Module Adb_Module

        Friend Function FormatAdbError(
                                       stepName As String,
                                       serial As String,
                                       args As IEnumerable(Of String),
                                       exitCode As Integer,
                                       stderrText As String,
                                       stdoutText As String
                                       ) As String

            Dim target As String = If(String.IsNullOrEmpty(serial), "<default device>", serial)
            Dim cmdLine As String = "adb " & String.Join(" ", args.Select(Function(a) If(a.Contains(" "c), $"""{a}""", a)))
            Dim details As String = String.Join(
                                                " | ",
                                                New String() {stderrText?.Trim(), stdoutText?.Trim()}.Where(Function(s) Not String.IsNullOrEmpty(s)))

            If String.IsNullOrEmpty(details) Then
                details = "no output from adb"
            End If

            Return $"ADB {stepName} failed on '{target}' (exit {exitCode}). Command: {cmdLine}. Output: {details}"
        End Function

    End Module

End Namespace
