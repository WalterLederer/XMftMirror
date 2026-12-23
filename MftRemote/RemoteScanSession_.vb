Imports System.IO.Pipes

Namespace MftRemote

    Public NotInheritable Class RemoteScanSession_
        Implements IDisposable

        Private ReadOnly _pipe As NamedPipeClientStream
        Private ReadOnly _cleanup As Action
        Private _disposed As Boolean

        Public ReadOnly Property Items As Dictionary(Of ULong, MftDecode.MftItem_)
        ''' <summary>
        ''' UNC-Stamm für das Kopieren, z. B. "\\hase\XMftVss_...$\__Daten" oder "\\hase\C$\__Daten".
        ''' </summary>
        Public ReadOnly Property CopyRoot As String

        Friend Sub New(
                       pipe As NamedPipeClientStream,
                       items As Dictionary(Of ULong, MftDecode.MftItem_),
                       copyRoot As String,
                       cleanup As Action)

            _pipe = pipe
            Me.Items = items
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
                    ' Abschluss-Signal an Remote-Dienst senden -> Share & Snapshot werden gelöscht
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
