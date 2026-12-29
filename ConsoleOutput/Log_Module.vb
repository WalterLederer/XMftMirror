Imports System.Text
Imports XMftMirror.MftDecode.MftTreeDiff_Module

Namespace ConsoleOutput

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

        Public Sub WriteErrorEx(
                                action As MftDecode.ETreeDeltaAction,
                                relativePath As String,
                                ex As Exception
                                )
            Dim s = $"{GetTimestamp()} [{action}] ""{relativePath}"" -> ERROR: {ex.Message}"
            WriteError(s)
            PublicVars.ErrorCount += 1
        End Sub

        Public Sub WriteError(s As String
                                )
            WriteLineColored(s, ConsoleColor.Red)
        End Sub

        Public Sub WriteInfo(line As String)
            WriteLineColored($"{GetTimestamp()} {line}", ConsoleColor.Gray)
        End Sub

        Friend Function FormatFileSize(size As Long) As String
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

        Friend Sub UpdateConsoleTitle(
                                      action As ETreeDeltaAction,
                                      n As Integer,
                                      i As Integer
                                      )
            With PublicVars
                Console.Title = $"{ .App} { .srcEp.CopyRoot} { .dstEp.CopyRoot} | {action}:{i} / {n} | Total:{ .DeltaInx + i} / { .DeltaTotal} | Errors:{ .ErrorCount}"
            End With
        End Sub

        Public Sub ShowMftDecodeTiming(
                                       sSrc As String,
                                       dstDrive As String,
                                       srcItemsCount As Long,
                                       dstItemsCount As Long,
                                       swSrc As Stopwatch,
                                       swDst As Stopwatch,
                                       swSrcAndDst As Stopwatch
                                       )

            Dim srcRemoteID = If(PublicVars.srcEp.IsRemote, "REMOTE ", String.Empty)
            Dim dstRemoteID = If(PublicVars.dstEp.IsRemote, "REMOTE ", String.Empty)

            Const id = "ReadMft"
            Dim labelReadSrc = $"{id} Src:"
            Dim labelReadDst = $"{id} Dst:"
            Dim labelReadAll = $"{id} S+D:"

            ConsoleOutput.WriteInfo($"{labelReadSrc.PadLeft(Tab1TimingOutput)} {swSrc.Elapsed.TotalSeconds,6:F2} s ({srcItemsCount,10:N0} {srcRemoteID}entries) ""{NormalizeDriveOrPath(sSrc)}""")
            ConsoleOutput.WriteInfo($"{labelReadDst.PadLeft(Tab1TimingOutput)} {swDst.Elapsed.TotalSeconds,6:F2} s ({dstItemsCount,10:N0} {dstRemoteID}entries) ""{NormalizeDriveOrPath(dstDrive)}""")
            If Not PublicVars.UseNoParallel Then
                ConsoleOutput.WriteInfo($"{labelReadAll.PadLeft(Tab1TimingOutput)} {swSrcAndDst.Elapsed.TotalSeconds,6:F2} s (parallel tasks)")
            End If
            If PublicVars.srcEp.IsRemote Then
                ConsoleOutput.WriteInfo($"Source is remote: \\{ PublicVars.srcEp.ServerName}\{ PublicVars.srcEp.DriveLetter}$")
            End If
            If PublicVars.dstEp.IsRemote Then
                ConsoleOutput.WriteInfo($"Destination is remote: \\{ PublicVars.dstEp.ServerName}\{ PublicVars.dstEp.DriveLetter}$")
            End If
        End Sub

        Public Function GetRemoteTroubleshootingHint(
                                                     host As String,
                                                     errorText As String,
                                                     win32Code As Integer
                                                     ) As String

            win32Code = win32Code And &HFFFF
            Dim msg As String = If(errorText, String.Empty)

            If win32Code = 5 OrElse msg.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Run client elevated with an account in local Administrators on '\\{host}'. " &
                       "On non-domain (workgroup) PCs, enable LocalAccountTokenFilterPolicy = 1 under " &
                       "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System (DWORD) and reboot."
            End If

            If win32Code = 53 OrElse win32Code = 67 OrElse msg.Contains("network path", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Ensure SMB port 445 and 'File and Printer Sharing' firewall rules are enabled " &
                       $"and that '\\{host}\ADMIN$' and '\\{host}\C$' are reachable."
            End If

            If win32Code = 1053 OrElse msg.Contains("did not respond", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': The agent process exited before reporting SERVICE_RUNNING to SCM. " &
                       "Publish XMftMirror as self-contained single-file (dotnet publish -c Release -r win-x64 " &
                       "--self-contained true -p:PublishSingleFile=true) so no matching .NET runtime is needed on the remote PC."
            End If

            If win32Code = 1072 Then
                Return $"Fix on '\\{host}': Previous XMftMirrorAgent service is still marked for deletion. " &
                       "Close services.msc / MMC snap-ins on the remote host and retry after a few seconds."
            End If

            If msg.Contains("VSS", StringComparison.OrdinalIgnoreCase) OrElse
               msg.Contains("Win32_ShadowCopy", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Check Volume Shadow Copy service ('sc query vss'), ensure sufficient free space " &
                       "for shadow storage ('vssadmin list shadowstorage'), or retry without /vss."
            End If

            If msg.Contains("NetShareAdd", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Verify the 'Server' service (LanmanServer) is running and no leftover " &
                       "XMftVss_*$ shares remain ('net share')."
            End If

            If msg.Contains("pipe", StringComparison.OrdinalIgnoreCase) OrElse
               msg.Contains("timed out", StringComparison.OrdinalIgnoreCase) Then
                Return $"Fix on '\\{host}': Check '\\{host}\ADMIN$\Temp\XMftMirrorAgent.log' and Windows Event Viewer " &
                       "(System / Application) for service startup errors."
            End If

            Return $"Check '{PublicVars.AgentLogPath}' for details."
        End Function

        Public Sub WriteAgentLog(message As String)
            Try
                Dim line As String = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"
                IO.File.AppendAllText(PublicVars.AgentLogPath, line, Encoding.UTF8)
            Catch
                ' Never let diagnostic logging mask the real agent exception.
            End Try
        End Sub

    End Module

End Namespace
