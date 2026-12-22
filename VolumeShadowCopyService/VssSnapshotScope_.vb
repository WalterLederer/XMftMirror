Imports System.Management

Namespace VolumeShadowCopyService

    Public NotInheritable Class VssSnapshotScope_
        Implements IDisposable

        Private ReadOnly _shadowId As String
        Private _disposed As Boolean

        ''' <summary>
        ''' Gerätepfad ohne abschließenden Backslash, z. B.
        ''' \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy12
        ''' </summary>
        Public ReadOnly Property DeviceObject As String

        Private Sub New(shadowId As String, deviceObject As String)
            _shadowId = shadowId
            Me.DeviceObject = deviceObject.TrimEnd("\"c)
        End Sub

        ''' <summary>
        ''' Erstellt einen ClientAccessible-VSS-Snapshot für ein lokales Laufwerk (erfordert Adminrechte).
        ''' </summary>
        Public Shared Function Create(driveLetter As Char) As VssSnapshotScope_
            Dim volumeRoot As String = $"{Char.ToUpperInvariant(driveLetter)}:\"
            Const createId = "Create"                                                              ' xvb ignore FixUseNameOf

            Using shadowClass As New ManagementClass("root\cimv2", "Win32_ShadowCopy", Nothing)
                Using inParams As ManagementBaseObject = shadowClass.GetMethodParameters(createId)
                    inParams("Volume") = volumeRoot
                    inParams("Context") = "ClientAccessible"

                    Using outParams As ManagementBaseObject = shadowClass.InvokeMethod(createId, inParams, Nothing)
                        Dim returnValue As UInteger = Convert.ToUInt32(outParams("ReturnValue"))
                        Dim shadowId As String = TryCast(outParams("ShadowID"), String)

                        If returnValue <> 0UI OrElse String.IsNullOrEmpty(shadowId) Then
                            Throw New InvalidOperationException(
                                                                $"VSS-Snapshot for '{volumeRoot}' failed (ReturnValue: {returnValue}).")
                        End If

                        Dim deviceObj As String = ResolveDeviceObject(shadowId)
                        If String.IsNullOrEmpty(deviceObj) Then
                            DeleteShadowById(shadowId)
                            Throw New InvalidOperationException(
                                                                $"DeviceObject for ShadowID '{shadowId}' could not be resolved.")
                        End If

                        Return New VssSnapshotScope_(shadowId, deviceObj)
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>
        ''' Hängt einen relativen Unterpfad (z. B. "__Daten") direkt an den Snapshot-Device-Pfad an.
        ''' </summary>
        Public Function GetSnapshotPath(relativeSubPath As String) As String
            Dim trimmed As String = relativeSubPath.Trim("\"c, "/"c)
            If String.IsNullOrEmpty(trimmed) Then
                Return DeviceObject
            End If
            Return DeviceObject & "\" & trimmed
        End Function

        Private Shared Function ResolveDeviceObject(shadowId As String) As String
            Dim escapedId As String = shadowId.Replace("'", "''")
            Dim query As New ObjectQuery($"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID = '{escapedId}'")

            Using searcher As New ManagementObjectSearcher("root\cimv2", query.QueryString)
                For Each obj As ManagementObject In searcher.Get()
                    Using obj
                        Return TryCast(obj(NameOf(DeviceObject)), String)
                    End Using
                Next obj
            End Using

            Return Nothing
        End Function

        Private Shared Sub DeleteShadowById(shadowId As String)
            Dim escapedId As String = shadowId.Replace("'", "''")
            Dim query As New ObjectQuery($"SELECT * FROM Win32_ShadowCopy WHERE ID = '{escapedId}'")

            Using searcher As New ManagementObjectSearcher("root\cimv2", query.QueryString)
                For Each obj As ManagementObject In searcher.Get()
                    Using obj
                        obj.Delete()
                    End Using
                Next obj
            End Using
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then
                Return
            End If
            _disposed = True

            If Not String.IsNullOrEmpty(_shadowId) Then
                Try
                    DeleteShadowById(_shadowId)
                Catch
                    ' Beim Aufräumen keine Folgefehler über eine eigentliche Exception legen
                End Try
            End If
        End Sub

    End Class

End Namespace
