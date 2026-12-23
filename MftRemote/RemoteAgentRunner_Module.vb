Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.InteropServices

Namespace MftRemote

    ' SCM-Starter (RemoteAgentRunner.vb) inklusive der kleinen Service-Hülle (RunAsOneShotService),
    ' die du brauchst, damit der Windows Service Control Manager (services.exe auf hase)
    ' XMftMirror.exe --agent sauber startet, ohne nach 30 Sekunden mit Fehler 1053 abzubrechen.
    ' Der Grund für die Hülle: Ein Prozess, der per CreateServiceW + StartServiceW gestartet wird,
    ' muss sich innerhalb weniger Sekunden über StartServiceCtrlDispatcherW beim SCM melden und SERVICE_RUNNING setzen –
    ' eine normale Konsolen-Main ohne SCM-Handshake würde Windows sonst sofort wieder beenden.

    Public Module RemoteAgentRunner_Module

        Private Const SC_MANAGER_CREATE_SERVICE As UInteger = &H2UI
        Private Const SC_MANAGER_CONNECT As UInteger = &H1UI
        Private Const SERVICE_ALL_ACCESS As UInteger = &HF01FFUI
        Private Const SERVICE_WIN32_OWN_PROCESS As UInteger = &H10UI
        Private Const SERVICE_DEMAND_START As UInteger = &H3UI
        Private Const SERVICE_ERROR_NORMAL As UInteger = &H1UI
        Private Const SERVICE_CONTROL_STOP As UInteger = &H1UI
        Private Const SERVICE_STOPPED As UInteger = &H1UI
        Private Const SERVICE_RUNNING As UInteger = &H4UI
        Private Const SERVICE_ACCEPT_STOP As UInteger = &H1UI
        Private Const ERROR_SERVICE_DOES_NOT_EXIST As Integer = 1060

        Private Const _agentServiceName As String = "XMftMirrorAgent"
        Private Const _remoteExeFileName As String = "XMftMirrorAgent.exe"

        Private Delegate Sub ServiceMainProc_handler(dwArgc As UInteger, lpszArgv As IntPtr)
        Private Delegate Sub ServiceCtrl_handler(dwControl As UInteger)

        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
        Private Structure SERVICE_TABLE_ENTRYW_
            Public lpServiceName As String
            Public lpServiceProc As ServiceMainProc_handler
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Private Structure SERVICE_STATUS_
            Public dwServiceType As UInteger
            Public dwCurrentState As UInteger
            Public dwControlsAccepted As UInteger
            Public dwWin32ExitCode As UInteger
            Public dwServiceSpecificExitCode As UInteger
            Public dwCheckPoint As UInteger
            Public dwWaitHint As UInteger
        End Structure

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function OpenSCManagerW(lpMachineName As String, lpDatabaseName As String, dwDesiredAccess As UInteger) As IntPtr
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function CreateServiceW(
                                        hSCManager As IntPtr,
                                        lpServiceName As String,
                                        lpDisplayName As String,
                                        dwDesiredAccess As UInteger,
                                        dwServiceType As UInteger,
                                        dwStartType As UInteger,
                                        dwErrorControl As UInteger,
                                        lpBinaryPathName As String,
                                        lpLoadOrderGroup As String,
                                        lpdwTagId As IntPtr,
                                        lpDependencies As String,
                                        lpServiceStartName As String,
                                        lpPassword As String) As IntPtr
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function OpenServiceW(hSCManager As IntPtr, lpServiceName As String, dwDesiredAccess As UInteger) As IntPtr
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Private Function StartServiceW(hService As IntPtr, dwNumServiceArgs As UInteger, lpServiceArgVectors As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Private Function ControlService(hService As IntPtr, dwControl As UInteger, ByRef lpServiceStatus As SERVICE_STATUS_) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Private Function DeleteService(hService As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Private Function CloseServiceHandle(hSCObject As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function StartServiceCtrlDispatcherW(lpServiceStartTable As SERVICE_TABLE_ENTRYW_()) As Boolean
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function RegisterServiceCtrlHandlerW(lpServiceName As String, lpHandlerProc As ServiceCtrl_handler) As IntPtr
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Private Function SetServiceStatus(hServiceStatus As IntPtr, ByRef lpServiceStatus As SERVICE_STATUS_) As Boolean
        End Function

        ' Delegaten statisch halten, damit der GC sie während des SCM-Callbacks nicht einsammelt
        Private _serviceMainDelegate As ServiceMainProc_handler
        Private _ctrlHandlerDelegate As ServiceCtrl_handler
        Private _statusHandle As IntPtr = IntPtr.Zero
        Private _pipeName As String = DefaultPipeName

        ''' <summary>
        ''' Client-Seite: Kopiert die aktuelle Executable nach \\server\ADMIN$\Temp\,
        ''' startet sie als temporären SYSTEM-Dienst, liest den MFT-Teilbaum über die
        ''' Named Pipe ein und räumt Dienst und Datei im Finally-Block wieder ab.
        ''' </summary>
        Public Function FetchViaTransientService(
                                                 serverName As String,
                                                 driveLetter As Char,
                                                 subFolder As String,
                                                 Optional pipeName As String = DefaultPipeName) As Dictionary(Of ULong, MftDecode.MftItem_
                                                 )

            Dim host As String = serverName.Trim().TrimStart("\"c)
            Dim localExe As String = Environment.ProcessPath
            Dim remoteUncExe As String = $"\\{host}\ADMIN$\Temp\{_remoteExeFileName}"
            Dim remoteLocalCmd As String = $"""%SystemRoot%\Temp\{_remoteExeFileName}"" --agent ""{pipeName}"""

            Dim scm As IntPtr = IntPtr.Zero
            Dim svc As IntPtr = IntPtr.Zero

            Try
                File.Copy(localExe, remoteUncExe, overwrite:=True)

                scm = OpenSCManagerW(host, Nothing, SC_MANAGER_CONNECT Or SC_MANAGER_CREATE_SERVICE)
                If scm = IntPtr.Zero Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"OpenSCManagerW auf '\\{host}' fehlgeschlagen.")
                End If

                ' Eventuelle Altlast aus einem abgebrochenen früheren Lauf entfernen
                Dim stale As IntPtr = OpenServiceW(scm, _agentServiceName, SERVICE_ALL_ACCESS)
                If stale <> IntPtr.Zero Then
                    Try
                        Dim ignored As SERVICE_STATUS_
                        ControlService(stale, SERVICE_CONTROL_STOP, ignored)
                        DeleteService(stale)
                    Finally
                        CloseServiceHandle(stale)
                    End Try
                End If

                svc = CreateServiceW(
                                     scm,
                                     _agentServiceName,
                                     "XMftMirror Transient MFT Agent",
                                     SERVICE_ALL_ACCESS,
                                     SERVICE_WIN32_OWN_PROCESS,
                                     SERVICE_DEMAND_START,
                                     SERVICE_ERROR_NORMAL,
                                     remoteLocalCmd,
                                     Nothing,
                                     IntPtr.Zero,
                                     Nothing,
                                     Nothing,                                                      ' LocalSystem
                                     Nothing)

                If svc = IntPtr.Zero Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"CreateServiceW auf '\\{host}' fehlgeschlagen.")
                End If

                If Not StartServiceW(svc, 0UI, IntPtr.Zero) Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"StartServiceW auf '\\{host}' fehlgeschlagen.")
                End If

                Return FetchRemoteMft(host, driveLetter, subFolder, pipeName, connectTimeoutMs:=20000)
            Finally
                If svc <> IntPtr.Zero Then
                    Try
                        Dim ignored As SERVICE_STATUS_
                        ControlService(svc, SERVICE_CONTROL_STOP, ignored)
                    Catch
                    End Try
                    DeleteService(svc)
                    CloseServiceHandle(svc)
                End If

                If scm <> IntPtr.Zero Then
                    CloseServiceHandle(scm)
                End If

                ' Kurz warten, falls der Remote-Prozess sich gerade noch beendet
                For attempt As Integer = 1 To 10
                    Try
                        If File.Exists(remoteUncExe) Then
                            File.Delete(remoteUncExe)
                        End If
                        Exit For
                    Catch
                        Threading.Thread.Sleep(250)
                    End Try
                Next attempt
            End Try
        End Function

        ''' <summary>
        ''' Server-Seite: Wird auf dem Remote-PC mit "--agent [pipeName]" aufgerufen,
        ''' meldet sich beim SCM an, bedient genau eine Pipe-Anfrage und beendet sich.
        ''' </summary>
        Public Sub RunAsOneShotService(Optional pipeName As String = DefaultPipeName)
            _pipeName = pipeName
            _serviceMainDelegate = AddressOf ServiceMain
            _ctrlHandlerDelegate = AddressOf ServiceCtrlHandler

            Dim table As SERVICE_TABLE_ENTRYW_() =
                                                   {
                                                       New SERVICE_TABLE_ENTRYW_ With {.lpServiceName = _agentServiceName, .lpServiceProc = _serviceMainDelegate},
                                                       New SERVICE_TABLE_ENTRYW_ With {.lpServiceName = Nothing, .lpServiceProc = Nothing}
                                                   }

            ' Falls manuell im Terminal getestet (nicht vom SCM gestartet), direkt lokal bedienen
            If Not StartServiceCtrlDispatcherW(table) Then
                ' TODO
                '
                ' FetchRemoteMft(host, driveLetter, subFolder, pipeName, connectTimeoutMs:=20000)
            End If
        End Sub

        Private Sub ServiceMain(dwArgc As UInteger, lpszArgv As IntPtr)
            _statusHandle = RegisterServiceCtrlHandlerW(_agentServiceName, _ctrlHandlerDelegate)
            ReportStatus(SERVICE_RUNNING, 0UI)

            Dim exitCode As UInteger = 0UI
            Try
                ' TODO
                '
                ' FetchRemoteMft(host, driveLetter, subFolder, pipeName, connectTimeoutMs:=20000)
            Catch
                exitCode = 1UI
            Finally
                ReportStatus(SERVICE_STOPPED, exitCode)
            End Try
        End Sub

        Private Sub ServiceCtrlHandler(dwControl As UInteger)
            If dwControl = SERVICE_CONTROL_STOP Then
                ReportStatus(SERVICE_STOPPED, 0UI)
            End If
        End Sub

        Private Sub ReportStatus(state As UInteger, win32ExitCode As UInteger)
            If _statusHandle = IntPtr.Zero Then
                Return
            End If

            Dim status As New SERVICE_STATUS_ With
                {
                    .dwServiceType = SERVICE_WIN32_OWN_PROCESS,
                    .dwCurrentState = state,
                    .dwControlsAccepted = If(state = SERVICE_RUNNING, SERVICE_ACCEPT_STOP, 0UI),
                    .dwWin32ExitCode = win32ExitCode
                }
            SetServiceStatus(_statusHandle, status)
        End Sub

    End Module

End Namespace
