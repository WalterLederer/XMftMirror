Imports System.Runtime.InteropServices

Namespace MftRemote

    Friend Module Win32_Module

        Friend Const SC_MANAGER_CREATE_SERVICE As UInteger = &H2UI
        Friend Const SC_MANAGER_CONNECT As UInteger = &H1UI
        Friend Const SERVICE_ALL_ACCESS As UInteger = &HF01FFUI
        Friend Const SERVICE_WIN32_OWN_PROCESS As UInteger = &H10UI
        Friend Const SERVICE_DEMAND_START As UInteger = &H3UI
        Friend Const SERVICE_ERROR_NORMAL As UInteger = &H1UI
        Friend Const SERVICE_CONTROL_STOP As UInteger = &H1UI
        Friend Const SERVICE_STOPPED As UInteger = &H1UI
        Friend Const SERVICE_RUNNING As UInteger = &H4UI
        Friend Const SERVICE_ACCEPT_STOP As UInteger = &H1UI

        Friend Delegate Sub ServiceMainProc_handler(dwArgc As UInteger, lpszArgv As IntPtr)
        Friend Delegate Sub ServiceCtrl_handler(dwControl As UInteger)

        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
        Friend Structure SERVICE_TABLE_ENTRYW_
            Public lpServiceName As String
            Public lpServiceProc As ServiceMainProc_handler
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Friend Structure SERVICE_STATUS_
            Public dwServiceType As UInteger
            Public dwCurrentState As UInteger
            Public dwControlsAccepted As UInteger
            Public dwWin32ExitCode As UInteger
            Public dwServiceSpecificExitCode As UInteger
            Public dwCheckPoint As UInteger
            Public dwWaitHint As UInteger
        End Structure

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Friend Function OpenSCManagerW(lpMachineName As String, lpDatabaseName As String, dwDesiredAccess As UInteger) As IntPtr
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Friend Function CreateServiceW(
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
        Friend Function OpenServiceW(hSCManager As IntPtr, lpServiceName As String, dwDesiredAccess As UInteger) As IntPtr
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Friend Function StartServiceW(hService As IntPtr, dwNumServiceArgs As UInteger, lpServiceArgVectors As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Friend Function ControlService(hService As IntPtr, dwControl As UInteger, ByRef lpServiceStatus As SERVICE_STATUS_) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Friend Function DeleteService(hService As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Friend Function CloseServiceHandle(hSCObject As IntPtr) As Boolean
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Friend Function StartServiceCtrlDispatcherW(lpServiceStartTable As SERVICE_TABLE_ENTRYW_()) As Boolean
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Friend Function RegisterServiceCtrlHandlerW(lpServiceName As String, lpHandlerProc As ServiceCtrl_handler) As IntPtr
        End Function

        <DllImport("advapi32.dll", SetLastError:=True)>
        Friend Function SetServiceStatus(hServiceStatus As IntPtr, ByRef lpServiceStatus As SERVICE_STATUS_) As Boolean
        End Function

    End Module

End Namespace
