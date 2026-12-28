Imports System.IO.Pipes
Imports XMftMirror.MftDecode.LinearMftParser_Module

Namespace MftRemote

    ''' <summary>
    ''' Represents an active remote $MFT scan session over a named pipe. Keeps the pipe
    ''' connected until Dispose() runs so any temporary read-only VSS share created on the
    ''' remote host remains mounted throughout delta copy operations.
    ''' </summary>
    Public NotInheritable Class RemoteScanSession_
        Implements IDisposable

        Private ReadOnly _pipe As NamedPipeClientStream
        Private ReadOnly _cleanup As Action
        Private _disposed As Boolean

        ''' <summary>Deserialized $MFT subtree items received from the remote agent.</summary>
        Public ReadOnly Property Items As Dictionary(Of ULong, MftItem_)

        ''' <summary>Temporary remote VSS share name, or empty when VSS was not enabled.</summary>
        Public ReadOnly Property ShareName As String

        ''' <summary>Resolved UNC base path used as the copy source root on the client.</summary>
        Public ReadOnly Property CopyRoot As String

        ''' <summary>
        ''' Initializes a new session taking ownership of the open client pipe stream and
        ''' an optional deferred teardown callback (such as stopping the transient service).
        ''' </summary>
        Friend Sub New(
                       pipe As NamedPipeClientStream,
                       items As Dictionary(Of ULong, MftItem_),
                       shareName As String,
                       copyRoot As String,
                       cleanup As Action
                       )
            _pipe = pipe
            Me.Items = items
            Me.ShareName = shareName
            Me.CopyRoot = copyRoot
            _cleanup = cleanup
        End Sub

        ''' <summary>
        ''' Signals completion to the remote agent so it unmounts its temporary VSS share
        ''' and deletes the shadow copy, closes the pipe, and runs deferred service cleanup.
        ''' </summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then
                Return
            End If
            _disposed = True

            Try
                If _pipe IsNot Nothing AndAlso _pipe.IsConnected Then
                    ' Wake up pipe.ReadByte() on the remote server so it tears down the
                    ' temporary SMB share and VSS snapshot before the agent exits.
                    _pipe.WriteByte(1)
                    _pipe.Flush()
                End If
            Catch
                ' Ignore broken-pipe errors if the remote host already closed the stream.
            Finally
                _pipe?.Dispose()
                _cleanup?.Invoke()
            End Try
        End Sub

    End Class

End Namespace
