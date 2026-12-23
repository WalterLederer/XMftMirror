Imports System.ComponentModel
Imports System.Runtime.InteropServices

Namespace VolumeShadowCopyService

    ' Mit NetShareAdd und NetShareDel aus netapi32.dll (auf SHARE_INFO_502, damit der Share über einen SECURITY_DESCRIPTOR
    ' ausschließlich für Administratoren/SYSTEM lesbar ist) legt der Remote-Dienst auf hase bei Bedarf einen ClientAccessible-VSS-Snapshot an,
    ' gibt ihn als versteckten Read-Only-Share (XMftVss_<guid>$) frei und räumt Share und Snapshot erst dann wieder ab,
    ' wenn dein lokales ApplyDeltas mit dem Kopieren fertig ist.
    ' Dafür bleibt die Named Pipe (\\hase\pipe\<pipeName>) während des gesamten Kopierlaufs offen:
    ' Sobald der Client nach ApplyDeltas ein einzelnes Byte (1) als Abschluss-Signal schickt (oder die Pipe schließt),
    ' löscht der Dienst den Share und gibt den VssSnapshotScope frei.
    '
    ' Versteckter SMB-Share auf den Snapshot (RemoteVssShare.vb)

    Public NotInheritable Class RemoteVssShare_
        Implements IDisposable

        Private Const STYPE_DISKTREE As UInteger = 0UI
        Private Const _ACCESS_READ As UInteger = &H1UI
        Private Const _SHI502_FLAGS_NONE As UInteger = 0UI
        Private Const _NERR_Success As Integer = 0
        Private Const _SDDL_REVISION_1 As UInteger = 1UI

        ' Nur Builtin-Administratoren (BA) und LocalSystem (SY) dürfen lesen
        Private Const _AdminReadOnlySddl As String = "D:(A;;GRGX;;;BA)(A;;GA;;;SY)"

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
                                            ByRef parm_err As UInteger) As Integer
        End Function

        <DllImport("netapi32.dll", CharSet:=CharSet.Unicode)>
        Private Shared Function NetShareDel(
                                            servername As String,
                                            netname As String,
                                            reserved As Integer) As Integer
        End Function

        <DllImport("advapi32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Shared Function ConvertStringSecurityDescriptorToSecurityDescriptorW(
                                                                                     StringSecurityDescriptor As String,
                                                                                     StringSDRevision As UInteger,
                                                                                     ByRef SecurityDescriptor As IntPtr,
                                                                                     ByRef SecurityDescriptorSize As UInteger) As Boolean
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function LocalFree(hMem As IntPtr) As IntPtr
        End Function

        Private ReadOnly _snapshot As VssSnapshotScope_
        Private _disposed As Boolean

        Public ReadOnly Property ShareName As String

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
        ''' Legt lokal auf dem Remote-PC einen VSS-Snapshot an und gibt dessen Root
        ''' als versteckten, admin-beschränkten Read-Only-Share frei.
        ''' </summary>
        Public Shared Function Create(driveLetter As Char) As RemoteVssShare_
            Dim snap = VssSnapshotScope_.Create(driveLetter)
            Dim netName As String = $"XMftVss_{Guid.NewGuid():N}$"
            Dim sdPtr As IntPtr = IntPtr.Zero

            Try
                Dim sdSize As UInteger = 0UI
                If Not ConvertStringSecurityDescriptorToSecurityDescriptorW(
                                                                            _AdminReadOnlySddl,
                                                                            _SDDL_REVISION_1,
                                                                            sdPtr,
                                                                            sdSize) Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), "SDDL für VSS-Share konnte nicht erzeugt werden.")
                End If

                ' Abschließender Backslash am DeviceObject ist für SMB-Zugriff auf Unterordner Pflicht
                Dim shareTarget As String = snap.DeviceObject.TrimEnd("\"c) & "\"

                Dim info As New SHARE_INFO_502_ With
                    {
                        .shi502_netname = netName,
                        .shi502_type = STYPE_DISKTREE,
                        .shi502_remark = "XMftMirror Transient VSS Share",
                        .shi502_permissions = _ACCESS_READ,
                        .shi502_max_uses = -1,
                        .shi502_path = shareTarget,
                        .shi502_passwd = Nothing,
                        .shi502_reserved = _SHI502_FLAGS_NONE,
                        .shi502_security_descriptor = sdPtr
                    }

                Dim parmErr As UInteger = 0UI
                Dim rc As Integer = NetShareAdd(Nothing, 502, info, parmErr)
                If rc <> _NERR_Success Then
                    Throw New Win32Exception(rc, $"NetShareAdd für '{netName}' fehlgeschlagen (Fehler {rc}, parm_err={parmErr}).")
                End If

                Return New RemoteVssShare_(snap, netName)
            Catch
                snap.Dispose()
                Throw
            Finally
                If sdPtr <> IntPtr.Zero Then
                    LocalFree(sdPtr)
                End If
            End Try
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then
                Return
            End If
            _disposed = True

            Try
                Dim v = NetShareDel(Nothing, ShareName, 0)
            Catch
            End Try

            _snapshot.Dispose()
        End Sub

    End Class

End Namespace
