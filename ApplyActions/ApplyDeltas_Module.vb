Imports System.IO
Imports XMftMirror.MftDecode.MftTreeDiff_Module

Namespace ApplyActions

    ''' <summary>
    ''' Coordinates ordered execution of delta actions (deletes before directory creation,
    ''' file copies/hardlinks, and reparse points) and provides extended-path helpers.
    ''' </summary>
    Friend Module ApplyDeltas_Module

        Public Sub DoApply(
                           snapshotSrcRoot As String,
                           sDst As String,
                           swCompare As Stopwatch,
                           unchangedBySrcRecord As Dictionary(Of ULong, String),
                           deltas As List(Of MftDecode.TreeDeltaItem_)
                           )

            PublicVars.DeltaTotal = deltas.Count

            If True Then
                Dim s As String = $"{NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees)}:"
                ConsoleOutput.WriteInfo($"{s.PadLeft(Tab1TimingOutput)} {swCompare.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)")
            End If
            If PublicVars.srcEp.IsRemote Then
                Dim s = $"Source is remote:"
                ConsoleOutput.WriteInfo($"{s.PadLeft(Tab1TimingOutput)} \\{PublicVars.srcEp.ServerName}\{PublicVars.srcEp.DriveLetter}$ " &
                                        "{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.dstEp.IsRemote Then
                Dim s = $"Destination is remote:"
                ConsoleOutput.WriteInfo($"{s.PadLeft(Tab1TimingOutput)} \\{PublicVars.dstEp.ServerName}\{PublicVars.dstEp.DriveLetter}$  " &
                                        "{NameOf(PublicVars.AgentRunId)}:{PublicVars.AgentRunId}")
            End If
            If PublicVars.RemoteModeAgentStatus <> "" Then
                Dim s = $"Remote agent:"
                ConsoleOutput.WriteInfo($"{s.PadLeft(Tab1TimingOutput)} {PublicVars.RemoteModeAgentStatus}")
            End If

            Dim swApply As Stopwatch = Stopwatch.StartNew()
            ApplyActions.ApplyDeltas(
                                     srcRoot:=snapshotSrcRoot,
                                     dstRoot:=sDst,
                                     deltas:=deltas,
                                     unchangedBySrcRecord:=unchangedBySrcRecord)
            swApply.Stop()

            Dim labelApply As String = $"{NameOf(ApplyActions.ApplyDeltas)}:"
            Dim inf = $"{labelApply.PadLeft(Tab1TimingOutput)} {swApply.Elapsed.TotalSeconds,6:F2} s ({PublicVars.DeltaTotal,10:N0} deltas)"
            ConsoleOutput.WriteLineColored(inf, PublicVars.StatusColor())
        End Sub


        ''' <summary>
        ''' Executes all delta operations in dependency-safe order. Skips creating the root
        ''' destination directory when dry-run mode is active.
        ''' </summary>
        Private Sub ApplyDeltas(
                                srcRoot As String,
                                dstRoot As String,
                                deltas As List(Of MftDecode.TreeDeltaItem_),
                                unchangedBySrcRecord As Dictionary(Of ULong, String)
                                )
            If Not PublicVars.UseDryRun Then
                Directory.CreateDirectory(EnsureExtendedPath(dstRoot))
            End If

            ' 1. Delete obsolete files before directories to resolve file/folder type replacements cleanly.
            ApplyFileDelete(dstRoot, deltas)

            ' 2. Delete obsolete directories deepest-first.
            ApplyDirectoryDelete(dstRoot, deltas)

            ' 3. Create newly added empty directories.
            ApplyDirectoryCreate(srcRoot, dstRoot, deltas)

            ' 4. Copy (and optionally verify) new or modified files, recreating NTFS hardlinks.
            ApplyFileCopy(srcRoot, dstRoot, deltas, unchangedBySrcRecord)

            ' 5. Recreate NTFS junctions and symbolic links without following their targets.
            ApplyReparsePointCopy(srcRoot, dstRoot, deltas)

            If PublicVars.UseCompareContent Then
                ApplyContentCompare(srcRoot, dstRoot, deltas)
            End If
        End Sub

        ''' <summary>
        ''' Adds the Win32 extended-length prefix (\\?\ or \\?\UNC\) when not already present,
        ''' leaving device paths such as \\?\GLOBALROOT\... and \\.\X: untouched.
        ''' </summary>
        Public Function EnsureExtendedPath(path As String) As String
            If String.IsNullOrEmpty(path) Then
                Return path
            End If

            ' Already extended (including \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX\...).
            If path.StartsWith("\\?\", StringComparison.Ordinal) OrElse
               path.StartsWith("\\.\", StringComparison.Ordinal) Then
                Return path
            End If

            ' UNC path: \\server\share\... -> \\?\UNC\server\share\...
            If path.StartsWith("\\", StringComparison.Ordinal) Then
                Return String.Concat("\\?\UNC\", path.AsSpan(2))
            End If

            ' Local drive path: C:\... -> \\?\C:\...
            Return "\\?\" & IO.Path.GetFullPath(path)
        End Function

        ''' <summary>
        ''' Reads LastWriteTimeUtc and byte length for an existing file path.
        ''' Returns False and resets both outputs to Nothing if the file does not exist.
        ''' </summary>
        Public Function ReadFileMeta(
                                     extendedPath As String,
                                     ByRef utcTime As Date?,
                                     ByRef size As Long?
                                     ) As Boolean
            If Not File.Exists(extendedPath) Then
                utcTime = Nothing
                size = Nothing
                Return False
            End If

            Dim fi As New FileInfo(extendedPath)
            utcTime = fi.LastWriteTimeUtc
            size = fi.Length
            Return True
        End Function

        Friend Sub ApplyForEach(
                                action As ETreeDeltaAction,
                                items As IEnumerable(Of TreeDeltaItem_),
                                applyAction As Action(Of TreeDeltaItem_)
                                )

            Dim n = items.Count
            If n > 0 Then
                Dim oldTitle = Console.Title
                Try
                    ' ConsoleOutput.WriteInfo($"[{action}] Applying {n} items...")
                    Dim i = 0
                    For Each item In items
                        i += 1
                        ConsoleOutput.UpdateConsoleTitle(action, n, i)
                        applyAction(item)
                    Next item

                Finally
                    Console.Title = oldTitle
                    PublicVars.DeltaInx += n
                End Try
            End If
        End Sub

    End Module

End Namespace
