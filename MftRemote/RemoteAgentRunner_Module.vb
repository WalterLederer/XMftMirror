Namespace MftRemote

    ' SCM-Starter (RemoteAgentRunner.vb) inklusive der kleinen Service-Hülle (RunAsOneShotService),
    ' die du brauchst, damit der Windows Service Control Manager (services.exe auf hase)
    ' XMftMirror.exe /agent sauber startet, ohne nach 30 Sekunden mit Fehler 1053 abzubrechen.
    ' Der Grund für die Hülle: Ein Prozess, der per CreateServiceW + StartServiceW gestartet wird,
    ' muss sich innerhalb weniger Sekunden über StartServiceCtrlDispatcherW beim SCM melden und SERVICE_RUNNING setzen –
    ' eine normale Konsolen-Main ohne SCM-Handshake würde Windows sonst sofort wieder beenden.

    Public Module RemoteAgentRunner_Module

        ' Delegaten statisch halten, damit der GC sie während des SCM-Callbacks nicht einsammelt
        Private _serviceMainDelegate As ServiceMainProc_handler
        Private _ctrlHandlerDelegate As ServiceCtrl_handler
        Private _statusHandle As IntPtr = IntPtr.Zero

        ''' <summary>
        ''' Client-Seite: Kopiert die aktuelle Executable nach \\server\ADMIN$\Temp\,
        ''' startet sie als temporären SYSTEM-Dienst, liest den MFT-Teilbaum über die
        ''' Named Pipe ein und räumt Dienst und Datei im Finally-Block wieder ab.
        '''
        ''' Convenience wrapper that runs a one-shot remote MFT scan without VSS, immediately
        ''' disposes the transient session (stopping/removing the remote service and binary),
        ''' and returns the deserialized MFT item dictionary.
        ''' </summary>
        Public Function FetchViaTransientService(
                                                 serverName As String,
                                                 driveLetter As Char,
                                                 subFolder As String
                                                 ) As Dictionary(Of ULong, MftDecode.MftItem_)

            ' Reuse the transient session lifecycle so protocol header parsing (share name)
            ' and remote service teardown stay defined in a single place.
            Using session As RemoteScanSession_ = OpenTransientSession(serverName, driveLetter, subFolder, useVss:=False)
                Return session.Items
            End Using
        End Function

        ''' <summary>
        ''' Server-side entry point invoked when the executable is launched with "/agent".
        ''' Connects to the Windows Service Control Manager (SCM) to handle one named-pipe
        ''' scan request and exits; falls back to direct execution when run interactively.
        ''' </summary>
        Public Sub RunAsOneShotService()

            ' Pin callback delegates in module-level fields so the garbage collector cannot
            ' relocate or collect them while native SCM code holds function pointers to them.
            _serviceMainDelegate = AddressOf ServiceMain
            _ctrlHandlerDelegate = AddressOf ServiceCtrlHandler

            Dim table =
                        {
                            New SERVICE_TABLE_ENTRYW_ With {.lpServiceName = PublicVars.AgentRunId, .lpServiceProc = _serviceMainDelegate},
                            New SERVICE_TABLE_ENTRYW_ With {.lpServiceName = Nothing, .lpServiceProc = Nothing}
                        }

            ' StartServiceCtrlDispatcherW returns False when the process was started directly
            ' from a console rather than by services.exe, allowing local manual testing.
            If Not StartServiceCtrlDispatcherW(table) Then
                ServeSingleRequest()
            End If
        End Sub

        ''' <summary>
        ''' SCM service entry point executed on a dedicated service thread. Reports SERVICE_RUNNING
        ''' immediately to avoid error 1053 (startup timeout), processes a single pipe request,
        ''' and transitions cleanly to SERVICE_STOPPED on completion.
        ''' </summary>
        Private Sub ServiceMain(dwArgc As UInteger, lpszArgv As IntPtr)
            _statusHandle = RegisterServiceCtrlHandlerW(PublicVars.AgentRunId, _ctrlHandlerDelegate)
            ReportStatus(SERVICE_RUNNING, 0UI)

            Dim exitCode As UInteger = 0UI
            Try
                ServeSingleRequest()
            Catch
                exitCode = 1UI
            Finally
                ReportStatus(SERVICE_STOPPED, exitCode)
            End Try
        End Sub

        ''' <summary>
        ''' Receives control notifications (such as SERVICE_CONTROL_STOP) from the Windows
        ''' Service Control Manager and transitions the reported service state to stopped.
        ''' </summary>
        Private Sub ServiceCtrlHandler(dwControl As UInteger)
            ' Acknowledge stop requests from SCM (for example, during client teardown).
            If dwControl = SERVICE_CONTROL_STOP Then
                ReportStatus(SERVICE_STOPPED, 0UI)
            End If
        End Sub

        ''' <summary>
        ''' Publishes the current service lifecycle state and Win32 exit code to SCM using
        ''' the status handle returned by RegisterServiceCtrlHandlerW.
        ''' </summary>
        Private Sub ReportStatus(state As UInteger, win32ExitCode As UInteger)
            ' Ignore updates if handler registration did not yield a valid status handle.
            If _statusHandle = IntPtr.Zero Then
                Return
            End If

            ' Only accept stop commands while actively running; clear accepted controls once stopped.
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
