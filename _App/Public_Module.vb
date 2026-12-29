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
        Public ReadOnly Property IncludeId As String = "INCLUDE"
        Public ReadOnly Property ExcludeId As String = "EXCLUDE"
        Public ReadOnly Property LookupDrivesId As String = "LOOKUPDRIVES"
        Public ReadOnly Property CreateLinkId As String = "CREATELINK"

        Public Property UseCreateLink As Boolean

        Public Property LookupDrives As Char() = Array.Empty(Of Char)()
        Public Property IncludePatterns As String() = Array.Empty(Of String)
        Public Property ExcludePatterns As String() = Array.Empty(Of String)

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

        Public Function LocalAgentLogPath() As String
            Dim safeId As String = IO.Path.GetFileName(AgentRunId)
            Return Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                                "Temp",
                                $"{safeId}.log")
        End Function

        Public Function RemoteAgentLogPath(host As String) As String
            Dim safeId As String = IO.Path.GetFileName(AgentRunId)
            Return Path.Combine($"\\{host}\ADMIN$\Temp", $"{safeId}.log")
        End Function

        ' Public Function ReadRemoteAgentLogTail(host As String) As String
        '    Try
        '        Dim uncLog As String = RemoteAgentLogPath(host)
        '        If File.Exists(uncLog) Then
        '            Dim lines = File.ReadAllLines(uncLog, Encoding.UTF8)
        '            Return String.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 10)))
        '        End If
        '    Catch
        '    End Try
        '    Return String.Empty
        ' End Function

        Public Function StatusColor() As ConsoleColor
            Return If(ErrorCount > 0, ConsoleColor.Red, ConsoleColor.Green)
        End Function

    End Class

    ''' <summary>Singleton configuration and state instance for the current process.</summary>
    Friend ReadOnly Property PublicVars As New PublicVars_

End Module
