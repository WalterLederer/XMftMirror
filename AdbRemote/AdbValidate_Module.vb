Imports System.IO
Imports System.Text.Json

Namespace AdbRemote

    Friend Module AdbValidate_Module

        ' "XMftMirror\bin\Debug\net9.0-windows\Resources\AdbAliasList.json"
        ' "Resources\AdbAliasList.json"
        Private ReadOnly _adbModelByAlias As Dictionary(Of String, String) = LoadAdbAliasList()

        ''' <summary>
        ''' Validates an ADB device serial or alias (e.g. S25U -> model:SM_S938B) via 'adb devices -l'
        ''' and replaces resolvedSerial with the actual connected serial number.
        ''' </summary>
        Friend Function ValidateAdbDevice(
                                          serialOrAlias As String,
                                          ByRef resolvedSerial As String,
                                          ByRef errorMessage As String
                                          ) As Boolean
            resolvedSerial = String.Empty
            errorMessage = Nothing

            Dim psi = GetAdbProcessStartInfo(serial:=Nothing)
            With psi
                .ArgumentList.Add("devices")
                .ArgumentList.Add("-l")
            End With

            Dim stdoutText As String
            Dim stderrText As String
            Dim exitCode As Integer

            Try
                Using proc As Process = Process.Start(psi)
                    Dim stderrTask = proc.StandardError.ReadToEndAsync()
                    stdoutText = proc.StandardOutput.ReadToEnd()
                    proc.WaitForExit()
                    stderrText = stderrTask.GetAwaiter().GetResult()
                    exitCode = proc.ExitCode
                End Using

            Catch ex As Exception
                errorMessage = $"Failed to execute 'adb devices -l': {ex.Message}"
                Return False
            End Try

            If exitCode <> 0 Then
                errorMessage = $"'adb devices -l' failed (exit {exitCode}): {stderrText.Trim()}".Trim()
                Return False
            End If

            Dim devices As New List(Of (Serial As String, State As String, Model As String))()
            For Each rawLine As String In stdoutText.Split(
                                                           New Char() {ControlChars.Cr, ControlChars.Lf},
                                                           StringSplitOptions.RemoveEmptyEntries)

                Dim line As String = rawLine.Trim()
                If String.IsNullOrEmpty(line) OrElse
                       line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) OrElse
                       line.StartsWith("*"c) Then
                    Continue For
                End If

                Dim parts As String() = line.Split(
                                                   New Char() {ControlChars.Tab, " "c},
                                                   StringSplitOptions.RemoveEmptyEntries)
                If parts.Length < 2 Then
                    Continue For
                End If

                Dim model As String = String.Empty
                For i As Integer = 2 To parts.Length - 1
                    If parts(i).StartsWith("model:", StringComparison.OrdinalIgnoreCase) Then
                        model = parts(i).Substring("model:".Length)
                        Exit For
                    End If
                Next i

                devices.Add((parts(0), parts(1), model))
            Next rawLine

            If String.IsNullOrEmpty(serialOrAlias) Then
                Dim ready = devices.Where(
                                          Function(d) String.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase)).ToList()
                If ready.Count = 1 Then
                    resolvedSerial = ready(0).Serial
                    Return True
                End If

                errorMessage = If(
                                  ready.Count = 0,
                                  "No authorized ADB device found (expected state 'device').",
                                  $"Multiple ADB devices connected ({ready.Count}); specify a serial or alias (e.g. adb://S25U/path).")
                Return False
            End If

            Const notFoundMsg = " not found in alias list or in 'adb devices -l'"
            Dim targetModel As String = Nothing
            If _adbModelByAlias.TryGetValue(serialOrAlias, targetModel) Then
                Dim matches = devices.Where(
                                            Function(d) String.Equals(d.Model, targetModel, StringComparison.OrdinalIgnoreCase)).ToList()
                If matches.Count = 0 Then
                    errorMessage = $"ADB alias '{serialOrAlias}' (model '{targetModel}'){notFoundMsg}.{Environment.NewLine}{FormatConnectedAdbDevices(devices)}"
                    Return False
                End If

                Dim readyMatches = matches.Where(
                                                 Function(d) String.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase)).ToList()
                If readyMatches.Count >= 1 Then
                    ' Prefer emulator-* when tools like MyPhoneExplorer also expose the same VM via 127.0.0.1:<port>.
                    Dim preferred = readyMatches.FirstOrDefault(
                                                                Function(d) d.Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
                    resolvedSerial = If(Not String.IsNullOrEmpty(preferred.Serial), preferred.Serial, readyMatches(0).Serial)
                    Return True
                End If

                errorMessage = $"ADB alias '{serialOrAlias}' ({matches(0).Serial}) is in state '{matches(0).State}' (expected 'device')."
                Return False
            End If

            Dim exact = devices.FirstOrDefault(
                                               Function(d) String.Equals(d.Serial, serialOrAlias, StringComparison.OrdinalIgnoreCase))
            If String.IsNullOrEmpty(exact.Serial) Then
                errorMessage = $"ADB device '{serialOrAlias}'{notFoundMsg}.{Environment.NewLine}{FormatConnectedAdbDevices(devices)}"
                Return False
            End If

            If Not String.Equals(exact.State, "device", StringComparison.OrdinalIgnoreCase) Then
                errorMessage = $"ADB device '{serialOrAlias}' is in state '{exact.State}' (expected 'device')."
                Return False
            End If

            resolvedSerial = exact.Serial
            Return True
        End Function

        Private Function FormatConnectedAdbDevices(
                                                   devices As List(Of (Serial As String, State As String, Model As String))
                                                   ) As String
            Dim sConnected = "Connected ADB devices:"
            If devices.Count = 0 Then
                Return $"{sConnected} (none)"
            End If

            Dim sb As New Text.StringBuilder()
            sb.AppendLine(sConnected)
            For Each d In devices
                Dim aliasName = _adbModelByAlias.FirstOrDefault(Function(kv) String.Equals(kv.Value, d.Model, StringComparison.OrdinalIgnoreCase)).Key
                Dim aliasText = If(String.IsNullOrEmpty(aliasName), "-", aliasName)
                Dim modelText = If(String.IsNullOrEmpty(d.Model), "-", d.Model)
                sb.AppendLine($"  {d.Serial} | alias: {aliasText} | model: {modelText} | state: {d.State}")
            Next d

            Return sb.ToString().TrimEnd()
        End Function

        Private Function LoadAdbAliasList() As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            Dim jsonPath As String = Path.Combine(AppContext.BaseDirectory, "Resources", "AdbAliasList.json")
            If Not File.Exists(jsonPath) Then
                Return result
            End If

            Try
                Dim rawText As String = File.ReadAllText(jsonPath)

#Disable Warning IDE0079                                                                           ' Remove unnecessary suppression
#Disable Warning CA1869                                                                            ' Cache and reuse 'JsonSerializerOptions' instances
                Static options As New JsonSerializerOptions With
                    {
                        .ReadCommentHandling = JsonCommentHandling.Skip,
                        .AllowTrailingCommas = True
                    }
#Enable Warning CA1869                                                                             ' Cache and reuse 'JsonSerializerOptions' instances
#Enable Warning IDE0079                                                                            ' Remove unnecessary suppression

                Dim parsed = JsonSerializer.Deserialize(Of Dictionary(Of String, String))(rawText, options)
                If parsed IsNot Nothing Then
                    For Each kv As KeyValuePair(Of String, String) In parsed
                        If Not String.IsNullOrWhiteSpace(kv.Key) AndAlso Not String.IsNullOrWhiteSpace(kv.Value) Then
                            result(kv.Key.Trim()) = kv.Value.Trim()
                        End If
                    Next kv
                End If

            Catch ex As Exception
                ConsoleOutput.WritelnError($"Warning: Failed to read ADB alias list '{jsonPath}': {ex.Message}")
            End Try

            Return result
        End Function

    End Module

End Namespace
