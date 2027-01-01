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

        Public ReadOnly Property Tab1TimingOutput As Integer = 20

        ' Command-line options.
        Public ReadOnly Property VssId As String = "Vss"
        Public Property UseVSS As Boolean

        Public ReadOnly Property DryRunId As String = "DryRun"
        Public Property UseDryRun As Boolean

        Public ReadOnly Property VerifyId As String = "Verify"
        Public Property UseVerify As Boolean

        Public ReadOnly Property AgentId As String = "Agent"

        Public ReadOnly Property NoParallelId As String = "NoParallel"
        Public Property UseNoParallel As Boolean

        Public ReadOnly Property CompareId As String = "Compare"
        Public Property UseCompareContent As Boolean

        Public ReadOnly Property NoMftId As String = "NoMft"
        Public Property UseNoMft As Boolean

        Public ReadOnly Property IncludeId As String = "Include"
        Public Property IncludePatterns As String() = Array.Empty(Of String)

        Public ReadOnly Property ExcludeId As String = "Exclude"
        Public Property ExcludePatterns As String() = Array.Empty(Of String)

        Public ReadOnly Property DstId As String = "Dst"
        Public Property UseDst As Boolean

        Public ReadOnly Property AdbPrefixDcimId As String = "AdbPrefixDcim"
        Public Property UseAdbPrefixDcim As Boolean

        Public ReadOnly Property IncludeDay1Id As String = "IncludeDay1"
        Public Property UseIncludeDay1 As Boolean

        Public ReadOnly Property FlatId As String = "Flat"
        Public Property UseFlat As Boolean

        Public ReadOnly Property NoDeleteId As String = "NoDelete"
        Public Property UseNoDelete As Boolean


        ' neue files nicht kopieren, wenn auf den lookup drives bereits files existieren, deren timestamp sich um nicht mehr
        ' als der angegebene sekunden wert unterscheidet.
        ' die logik dabei ist, dass neue fotos immer komplett auf die lookup drives kopiert werden
        ' und danach verwackelte bilder gelöscht werden auf den lookup drives.
        ' diese gelöschten bilder sollen beim nächsten abgleich aber nicht nochmals kopiert werden (bzw. symlinks angelegt werden).
        ' es wird angenommen, dass es andere bilder gibt, die nicht gelöscht wurden mit dem timestamp diff von lookupsec.
        ' dadurch lassen sich diese unnötigen bilder ausfiltern.
        '
        ' /LookupSec <sec> ...   Exclude if timestamp diff in seconds of existing files in lookup drives is smaller, e.g. /LookupSec 5
        Public ReadOnly Property DiffSecondsId As String = "DiffSeconds"
        Public Property DiffSeconds As Integer = -1

        Public ReadOnly Property LookupDrivesId As String = "LookupDrives"
        Public Property LookupDrives As Char() = Array.Empty(Of Char)()

        Public ReadOnly Property CreateLinkId As String = "CreateLink"
        Public Property UseCreateLink As Boolean


        Public Property SrcEp As MftRemote.MirrorEndpoint_ = Nothing
        Public Property DstEp As MftRemote.MirrorEndpoint_ = Nothing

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
