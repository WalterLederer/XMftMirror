Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading

Namespace MftRemote

    Friend Module OpenTransient_Module

        ''' <summary>
        ''' Deploys the current executable to \\server\ADMIN$\Temp\, registers and starts it as
        ''' a transient LocalSystem service, opens a named-pipe scan session, and registers a
        ''' deferred cleanup callback that stops/deletes the service and removes the binary once
        ''' the returned session is disposed (after delta copying finishes).
        ''' </summary>
        Public Function OpenTransientSession(
                                             serverName As String,
                                             driveLetter As Char,
                                             subFolder As String,
                                             useVss As Boolean,
                                             Optional onProgress As Action(Of Long, Long) = Nothing
                                             ) As RemoteScanSession_

            ' Normalize host name (strip leading backslashes if a UNC prefix was passed).
            Dim host As String = serverName.Trim().TrimStart("\"c)

            ' Resolve the running executable path; Environment.ProcessPath works for both
            ' framework-dependent builds and single-file self-contained publishes.
            Dim localExe As String = Environment.ProcessPath
            If String.IsNullOrEmpty(localExe) Then
                Throw New InvalidOperationException("Unable to determine the current executable path via Environment.ProcessPath.")
            End If

            Dim remoteUncExe As String = $"\\{host}\ADMIN$\Temp\{PublicVars.App}\{PublicVars.RemoteExeFileName}"
            Dim remoteLocalCmd As String = $"""%SystemRoot%\Temp\{PublicVars.RemoteExeFileName}"" /agent {PublicVars.AgentRunId}"

            ' Connect to the remote Service Control Manager before touching the remote binary
            ' so any leftover service instance can be stopped and released first.
            Dim scm As IntPtr = OpenSCManagerW(host, Nothing, SC_MANAGER_CONNECT Or SC_MANAGER_CREATE_SERVICE)
            If scm = IntPtr.Zero Then
                Dim err = Marshal.GetLastWin32Error()
                Dim message As String = New Win32Exception(err).Message
                Dim hint As String = ConsoleOutput.GetRemoteTroubleshootingHint(host, message, err)
                Throw New Win32Exception(err, $"OpenSCManagerW failed on '\\{host}'. {hint}")
            End If

            ' Stop and mark any leftover service entry before replacing the binary on disk.
            Dim stale As IntPtr = OpenServiceW(scm, PublicVars.AgentRunId, SERVICE_ALL_ACCESS)
            If stale <> IntPtr.Zero Then
                Try
                    Dim ignored As SERVICE_STATUS_ = Nothing
                    ControlService(stale, SERVICE_CONTROL_STOP, ignored)
                    DeleteService(stale)

                Finally
                    CloseServiceHandle(stale)
                End Try
            End If

            ' Upload / locate the agent binary (retrying briefly if the previous process is still exiting).
            Dim copied As Boolean = False
            Dim lastCopyEx As Exception = Nothing
            Dim remoteUncTempDir As String = Nothing
            Dim usedPermanentShare As Boolean = False

            For attempt As Integer = 1 To 10
                Try
                    usedPermanentShare = PrepareRemoteExe(host:=host, localExe:=localExe, remoteUncTempDir:=remoteUncTempDir,
                                                          remoteLocalCmd:=remoteLocalCmd)
                    copied = True
                    Exit For

                Catch ex As IOException
                    lastCopyEx = ex
                    If attempt < 10 Then
                        Thread.Sleep(250)
                    End If

                Catch ex As UnauthorizedAccessException
                    lastCopyEx = ex
                    If attempt < 10 Then
                        Thread.Sleep(250)
                    End If
                End Try
            Next attempt

            If Not copied Then
                CloseServiceHandle(scm)
                Dim lastMsg As String = If(lastCopyEx IsNot Nothing, lastCopyEx.Message, "Unknown copy failure.")
                Dim win32Code As Integer = If(lastCopyEx IsNot Nothing, lastCopyEx.HResult And &HFFFF, 0)
                Dim copyHint As String = ConsoleOutput.GetRemoteTroubleshootingHint(host, lastMsg, win32Code)
                Throw New IOException(
                                      $"Failed to copy agent binary to '\\{host}': {lastMsg}{Environment.NewLine}{copyHint}",
                                      lastCopyEx)
            End If

            ' Retry service creation while Windows finishes deleting the previous registration
            ' (Win32 error 1072 = ERROR_SERVICE_MARKED_FOR_DELETE).
            Const ERROR_SERVICE_MARKED_FOR_DELETE As Integer = 1072
            Dim svc As IntPtr = IntPtr.Zero
            Dim lastCreateError As Integer = 0

            For attempt As Integer = 1 To 10
                svc = CreateServiceW(
                                     hSCManager:=scm,
                                     lpServiceName:=PublicVars.AgentRunId,
                                     lpDisplayName:=$"{PublicVars.App} Transient MFT Agent",
                                     SERVICE_ALL_ACCESS,
                                     SERVICE_WIN32_OWN_PROCESS,
                                     SERVICE_DEMAND_START,
                                     SERVICE_ERROR_NORMAL,
                                     remoteLocalCmd,
                                     Nothing,
                                     IntPtr.Zero,
                                     Nothing,
                                     Nothing,                                                      ' LocalSystem account
                                     Nothing)

                If svc <> IntPtr.Zero Then
                    Exit For
                End If

                lastCreateError = Marshal.GetLastWin32Error()
                If lastCreateError <> ERROR_SERVICE_MARKED_FOR_DELETE Then
                    Exit For
                End If

                Thread.Sleep(250)
            Next attempt

            If svc = IntPtr.Zero Then
                CloseServiceHandle(scm)
                If Not usedPermanentShare AndAlso Not String.IsNullOrEmpty(remoteUncTempDir) Then
                    Try
                        If Directory.Exists(remoteUncTempDir) Then
                            Directory.Delete(remoteUncTempDir, recursive:=True)
                        End If
                    Catch
                    End Try
                End If

                Dim message As String = New Win32Exception(lastCreateError).Message
                Dim hint As String = ConsoleOutput.GetRemoteTroubleshootingHint(host, message, lastCreateError)
                Throw New Win32Exception(lastCreateError, $"CreateServiceW failed on '\\{host}'. {hint}")
            End If

            ' Deferred teardown executed when RemoteScanSession_.Dispose() runs (or on startup failure).
            ' Guard so deferred teardown never double-closes native SCM/service handles
            ' (OpenRemoteSession also invokes onDisposeCleanup on failure).
            Dim cleanupExecuted As Boolean = False
            Dim cleanup As Action = Sub()
                                        If cleanupExecuted Then
                                            Return
                                        End If
                                        cleanupExecuted = True

                                        Try
                                            Dim ignored As SERVICE_STATUS_ = Nothing
                                            ControlService(svc, SERVICE_CONTROL_STOP, ignored)
                                        Catch
                                        End Try

                                        Try
                                            DeleteService(svc)
                                        Finally
                                            CloseServiceHandle(svc)
                                            CloseServiceHandle(scm)
                                        End Try

                                        ' Retry deletion while the remote agent process finishes unloading its image.
                                        If Not usedPermanentShare AndAlso Not String.IsNullOrEmpty(remoteUncTempDir) Then
                                            For attempt As Integer = 1 To 10
                                                Try
                                                    If Directory.Exists(remoteUncTempDir) Then
                                                        Directory.Delete(remoteUncTempDir, recursive:=True)
                                                    End If
                                                    Exit For
                                                Catch
                                                    Thread.Sleep(250)
                                                End Try
                                            Next attempt
                                        End If
                                    End Sub

            Try
                If Not StartServiceW(svc, 0UI, IntPtr.Zero) Then
                    Dim startErr As Integer = Marshal.GetLastWin32Error()
                    Dim startMsg As String = New Win32Exception(startErr).Message
                    Dim startHint As String = ConsoleOutput.GetRemoteTroubleshootingHint(host, startMsg, startErr)
                    Throw New Win32Exception(startErr, $"StartServiceW failed on '\\{host}': {startMsg}{Environment.NewLine}{startHint}")
                End If

                ' Hand ownership of cleanup over to the returned session so any temporary VSS share
                ' remains mounted until the caller completes delta copying and disposes the session.
                Return OpenRemoteSession(
                                         host,
                                         driveLetter,
                                         subFolder,
                                         useVss,
                                         onProgress:=onProgress,
                                         connectTimeoutMs:=20000,
                                         onDisposeCleanup:=cleanup)
            Catch
                cleanup()
                Throw
            End Try
        End Function

    End Module

End Namespace
