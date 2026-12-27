Imports XMftMirror.MftRemote

Friend Module Public_Module

    Friend Class PublicVars_

        Public ReadOnly Property CopyReparsePoints As Boolean = True

        Public Property DeltaAction As String
        Public Property DeltaTotal As Long = 0
        Public Property DeltaCurrent As Long = 0

        Public Property ErrorCount As Integer = 0

        ' cmdline options
        Public Property UseDryRun As Boolean
        Public Property UseVerify As Boolean
        Public Property UseVSS As Boolean
        Public Property UseNoParallel As Boolean

        ' remote mode
        Public Property UseRemoteModeAgent As Boolean
        Public Property UseRemoteModeClient As Boolean
        Public Property PipeName As String = RemoteMftPipe_Module.DefaultPipeName

    End Class

    Friend Property PublicVars As PublicVars_ = New PublicVars_

End Module
