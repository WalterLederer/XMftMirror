Imports System.IO.Pipes
Imports XMftMirror.MftDecode.LinearMftParser_Module

Namespace MftRemote

    Public NotInheritable Class RemoteScanSession_
        Implements IDisposable

        Private ReadOnly _pipe As NamedPipeClientStream
        Private ReadOnly _cleanup As Action
        Private _disposed As Boolean

        Public ReadOnly Property Items As Dictionary(Of ULong, MftItem_)
        Public ReadOnly Property ShareName As String
        Public ReadOnly Property CopyRoot As String

        Friend Sub New(
                       pipe As NamedPipeClientStream,
                       items As Dictionary(Of ULong, MftItem_),
                       shareName As String,
                       copyRoot As String,
                       cleanup As Action)

            _pipe = pipe
            Me.Items = items
            Me.ShareName = shareName
            Me.CopyRoot = copyRoot
            _cleanup = cleanup
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then
                Return
            End If
            _disposed = True

            Try
                If _pipe.IsConnected Then
                    ' Weckt pipe.ReadByte() auf dem Server -> Share & VSS-Snapshot werden entfernt
                    _pipe.WriteByte(1)
                    _pipe.Flush()
                End If
            Catch
            Finally
                _pipe.Dispose()
                _cleanup?()
            End Try
        End Sub

    End Class

End Namespace
