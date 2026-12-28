Imports XMftMirror.MftRemote

''' <summary>
''' Holds process-wide runtime options, progress counters, and remote named-pipe settings
''' shared across application modules.
''' </summary>
Friend Module Public_Module

    Friend NotInheritable Class PublicVars_

        Public ReadOnly App As String = "XMftMirror"

        ''' <summary>Controls whether NTFS junctions and symbolic links are replicated.</summary>
        Public Property CopyReparsePoints As Boolean = True

        ''' <summary>Name of the currently executing delta phase (for progress reporting).</summary>
        Public Property DeltaAction As String = String.Empty

        ''' <summary>Total item count in the currently executing delta phase.</summary>
        Public Property DeltaTotal As Long = 0L

        ''' <summary>1-based index of the item currently being processed.</summary>
        Public Property DeltaCurrent As Long = 0L

        ''' <summary>Cumulative count of per-item errors logged during the current run.</summary>
        Public Property ErrorCount As Integer = 0

        ' Command-line options.
        Public Property UseDryRun As Boolean
        Public Property UseVerify As Boolean
        Public Property UseVSS As Boolean
        Public Property UseNoParallel As Boolean

        ''' <summary>Remote agent and named-pipe options.</summary>
        Public Property UseRemoteModeAgent As Boolean
        Public Property UseRemoteModeClient As Boolean
        Public Property PipeName As String = RemoteMftPipe_Module.DefaultPipeName

    End Class

    ''' <summary>Singleton configuration and state instance for the current process.</summary>
    Friend ReadOnly Property PublicVars As New PublicVars_

End Module
