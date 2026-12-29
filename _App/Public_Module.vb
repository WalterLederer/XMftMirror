Imports System.IO

''' <summary>
''' Holds process-wide runtime options, progress counters, and remote named-pipe settings
''' shared across application modules.
''' </summary>
Friend Module Public_Module

    Friend NotInheritable Class PublicVars_

        Public ReadOnly Property App As String = "XMftMirror"
        Public ReadOnly Property PathSeparator As Char() = New Char() {"\"c, "/"c}
        Public ReadOnly Property NTFS_ROOT_FRN As ULong = 5UL

        ' Command-line options.
        Public ReadOnly Property VssId As String = "VSS"
        Public ReadOnly Property DryRunId As String = "DRYRUN"
        Public ReadOnly Property VerifyId As String = "VERIFY"
        Public ReadOnly Property AgentId As String = "AGENT"
        Public ReadOnly Property NoParallelId As String = "NOPARALLEL"
        Public ReadOnly Property CompareId As String = "COMPARE"
        Public ReadOnly Property NoMftId As String = "NOMFT"

        Public Property UseDryRun As Boolean
        Public Property UseVerify As Boolean
        Public Property UseVSS As Boolean
        Public Property UseNoParallel As Boolean
        Public Property UseCompareContent As Boolean
        Public Property UseNoMft As Boolean

        Public srcEp As MftRemote.MirrorEndpoint_ = Nothing
        Public dstEp As MftRemote.MirrorEndpoint_ = Nothing

        ''' <summary>Controls whether NTFS junctions and symbolic links are replicated.</summary>
        Public ReadOnly Property CopyReparsePoints As Boolean = True

        ''' <summary>Total item count in the currently executing delta phase.</summary>
        Public Property DeltaTotal As Long = 0L
        Public Property DeltaInx As Long = 0L

        ''' <summary>Cumulative count of per-item errors logged during the current run.</summary>
        Public Property ErrorCount As Integer = 0


        ''' <summary>Remote agent and named-pipe options.</summary>
        Public Property AgentRunId As String = $"{App}Agent_{Guid.NewGuid().ToString("N").Substring(0, 12)}"
        Public Property UseRemoteModeAgent As Boolean
        Public Property RemoteModeAgentStatus As String

        Public Function RemoteExeFileName() As String
            Return $"{App}.exe"
        End Function

        Public Function AgentLogPath() As String
            ' AgentRunId is set to a unique value for each run, so the log file is guaranteed to be unique and not collide with other runs.
            ' AgentRunId is set in Main_Module.vb before calling RunAsOneShotService(), so it is guaranteed to be set before this function is called.
            Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", $"{AgentRunId}.log")
        End Function

        Public Function StatusColor() As ConsoleColor
            Return If(ErrorCount > 0, ConsoleColor.Red, ConsoleColor.Green)
        End Function

    End Class

    ''' <summary>Singleton configuration and state instance for the current process.</summary>
    Friend ReadOnly Property PublicVars As New PublicVars_

End Module
