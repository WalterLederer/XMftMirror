Imports System.IO
Imports XMftMirror.MftRemote

''' <summary>
''' Holds process-wide runtime options, progress counters, and remote named-pipe settings
''' shared across application modules.
''' </summary>
Friend Module Public_Module

    Friend NotInheritable Class PublicVars_

        Public ReadOnly App As String = "XMftMirror"
        Public ReadOnly Property AgentLogPath As String = Path.Combine(
                                                                       Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                                                                       "Temp",
                                                                       "XMftMirrorAgent.log")
        Public ReadOnly Property PathSeparator As Char() = New Char() {"\"c, "/"c}
        Public ReadOnly Property NTFS_ROOT_FRN As ULong = 5UL

        Public srcEp As MftRemote.MirrorEndpoint_ = Nothing
        Public dstEp As MftRemote.MirrorEndpoint_ = Nothing

        ''' <summary>Controls whether NTFS junctions and symbolic links are replicated.</summary>
        Public Property CopyReparsePoints As Boolean = True

        ''' <summary>Total item count in the currently executing delta phase.</summary>
        Public Property DeltaTotal As Long = 0L
        Public Property DeltaInx As Long = 0L

        ''' <summary>Cumulative count of per-item errors logged during the current run.</summary>
        Public Property ErrorCount As Integer = 0

        ' Command-line options.
        Public ReadOnly Property Vss As String = "VSS"
        Public ReadOnly Property DryRun As String = "DRYRUN"
        Public ReadOnly Property Verify As String = "VERIFY"
        Public ReadOnly Property Agent As String = "AGENT"
        Public ReadOnly Property NoParallel As String = "NOPARALLEL"
        Public ReadOnly Property Compare As String = "COMPARE"
        Public ReadOnly Property NoMft As String = "NOMFT"

        Public Property UseDryRun As Boolean
        Public Property UseVerify As Boolean
        Public Property UseVSS As Boolean
        Public Property UseNoParallel As Boolean
        Public Property UseCompareContent As Boolean
        Public Property UseNoMft As Boolean


        ''' <summary>Remote agent and named-pipe options.</summary>
        Public Property UseRemoteModeAgent As Boolean
        Public Property PipeName As String = RemoteMftPipe_Module.DefaultPipeName
        Public Property RemoteModeAgentStatus As String

        Public Function StatusColor() As ConsoleColor
            Return If(ErrorCount > 0, ConsoleColor.Red, ConsoleColor.Green)
        End Function

    End Class

    ''' <summary>Singleton configuration and state instance for the current process.</summary>
    Friend ReadOnly Property PublicVars As New PublicVars_

End Module
