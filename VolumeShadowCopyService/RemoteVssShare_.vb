Imports System.ComponentModel
Imports System.Runtime.InteropServices

Namespace VolumeShadowCopyService

    ''' <summary>
    ''' Creates a local ClientAccessible VSS snapshot on a remote host and exposes its
    ''' root directory as a hidden, administrator/SYSTEM-only read-only SMB share
    ''' (XMftVss_&lt;guid&gt;$) using NetShareAdd (SHARE_INFO_502). The share and snapshot
    ''' remain alive while the named-pipe session stays open and are torn down in order
    ''' once the client finishes applying deltas.
    ''' </summary>
    Public NotInheritable Class RemoteVssShare_
        Implements IDisposable

        Private Const _STYPE_DISKTREE As UInteger = 0UI
        Private Const _ACCESS_READ As UInteger = &H1UI
        Private Const _SHI502_FLAGS_NONE As UInteger = 0UI
        Private Const _nERR_Success As Integer = 0
        Private Const _SDDL_REVISION_1 As UInteger = 1UI

        ' Grant read/execute to Builtin Administrators (BA) and full control to LocalSystem (SY) only.
        Private Const _adminReadOnlySddl As String = "D:(A;;GRGX;;;BA)(A;;GA;;;SY)"

        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
        Private Structure SHARE_INFO_502_
            Public shi502_netname As String
            Public shi502_type As UInteger
            Public shi502_remark As String
            Public shi502_permissions As UInteger
            Public shi502_max_uses As Integer
            Public shi502_current_uses As Integer
            Public shi502_path As String
            Public shi502_passwd As String
            Public shi502_reserved As UInteger
            Public shi502_security_descriptor As IntPtr
        End Structure

        <DllImport("netapi32.dll", CharSet:=CharSet.Unicode)>
        Private Shared Function NetShareAdd(
                                            servername As String,
                                            level As Integer,
                                            ByRef buf As SHARE_INFO_502_,
                                            ByRef parm_err As UInteger
                                            ) As Integer
        End Function

        <DllImport("netapi32.dll", CharSet:=CharSet.Unicode)>
        Private Shared Function NetShareDel(
                                            servername As String,
                                            netname As String,
                                            reserved As Integer
                                            ) As Integer
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Shared Function ConvertStringSecurityDescriptorToSecurityDescriptorW(
                                                                                     StringSecurityDescriptor As String,
                                                                                     StringSDRevision As UInteger,
                                                                                     ByRef SecurityDescriptor As IntPtr,
                                                                                     ByRef SecurityDescriptorSize As UInteger
                                                                                     ) As Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function LocalFree(hMem As IntPtr) As IntPtr
        End Function

        Private ReadOnly _snapshot As VssSnapshotScope_
        Private _disposed As Boolean

        ''' <summary>Hidden administrative share name created for the snapshot (ends with "$").</summary>
        Public ReadOnly Property ShareName As String

        ''' <summary>Underlying VSS device object path (without trailing backslash).</summary>
        Public ReadOnly Property SnapshotDeviceObject As String
            Get
                Return _snapshot.DeviceObject
            End Get
        End Property

        Private Sub New(snapshot As VssSnapshotScope_, shareName As String)
            _snapshot = snapshot
            Me.ShareName = shareName
        End Sub

        ''' <summary>
        ''' Creates a ClientAccessible VSS snapshot for the given drive letter and publishes
        ''' its root as a hidden, admin-restricted read-only SMB share.
        ''' </summary>
        Public Shared Function Create(driveLetter As Char) As RemoteVssShare_
            Dim snap As VssSnapshotScope_ = VssSnapshotScope_.Create(driveLetter)
            Dim sdPtr As IntPtr = IntPtr.Zero

            Try
                Dim sdSize As UInteger = 0UI
                If Not ConvertStringSecurityDescriptorToSecurityDescriptorW(
                                                                            _adminReadOnlySddl,
                                                                            _SDDL_REVISION_1,
                                                                            sdPtr,
                                                                            sdSize) Then
                    Throw New Win32Exception(
                                             Marshal.GetLastWin32Error(),
                                             "Failed to build security descriptor from SDDL for transient VSS share.")
                End If

                ' A trailing backslash on the device object path is required so SMB clients
                ' can traverse subdirectories inside the shadow copy root.
                Dim shareTarget As String = snap.DeviceObject.TrimEnd("\"c) & "\"

                Dim info As New SHARE_INFO_502_ With
                    {
                        .shi502_netname = PublicVars.AgentRunId,
                        .shi502_type = _STYPE_DISKTREE,
                        .shi502_remark = "XMftMirror Transient VSS Share",
                        .shi502_permissions = _ACCESS_READ,
                        .shi502_max_uses = -1,
                        .shi502_path = shareTarget,
                        .shi502_passwd = Nothing,
                        .shi502_reserved = _SHI502_FLAGS_NONE,
                        .shi502_security_descriptor = sdPtr
                    }

                ' Remove any leftover share carrying the same run ID before registering the new one.
                Dim ignored = NetShareDel(Nothing, PublicVars.AgentRunId, 0)

                Dim parmErr As UInteger = 0UI
                Dim rc As Integer = NetShareAdd(Nothing, 502, info, parmErr)
                If rc <> _nERR_Success Then
                    Throw New Win32Exception(
                                             rc,
                                             $"NetShareAdd failed for '{PublicVars.AgentRunId}' (error {rc}, parm_err={parmErr}).")
                End If

                Return New RemoteVssShare_(snap, PublicVars.AgentRunId)
            Catch
                snap.Dispose()
                Throw
            Finally
                If sdPtr <> IntPtr.Zero Then
                    LocalFree(sdPtr)
                End If
            End Try
        End Function

        ''' <summary>
        ''' Removes the temporary SMB share first and then deletes the underlying VSS snapshot.
        ''' </summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then
                Return
            End If
            _disposed = True

            ' Delete the SMB share before releasing the shadow copy so Windows does not
            ' keep the snapshot pinned by an active share reference.
            Try
                Dim ret = NetShareDel(Nothing, ShareName, 0)
            Catch
                ' Ignore teardown failures so snapshot disposal still executes.
            End Try

            _snapshot?.Dispose()
        End Sub

    End Class

End Namespace
