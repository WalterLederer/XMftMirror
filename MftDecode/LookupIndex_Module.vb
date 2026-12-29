
Namespace MftDecode

    ''' <summary>
    ''' Builds an in-memory file index across one or more NTFS lookup volumes so CopyNew /
    ''' CopyModified items that already exist elsewhere on those drives are skipped.
    ''' Excludes the exact &lt;src&gt; and &lt;dst&gt; subtree roots even when they reside on
    ''' one of the specified lookup drives.
    ''' </summary>
    Public Module LookupIndex_Module

        Private Const _twoSecondsTicks As Long = 2L * TimeSpan.TicksPerSecond

        Private Structure LookupKey_
            Implements IEquatable(Of LookupKey_)

            Public ReadOnly NameUpper As String
            Public ReadOnly Size As Long

            Public Sub New(name As String, size As Long)
                Me.NameUpper = name.ToUpperInvariant()
                Me.Size = size
            End Sub

            Public Overloads Function Equals(other As LookupKey_) As Boolean Implements IEquatable(Of LookupKey_).Equals
                Return Me.Size = other.Size AndAlso
                       String.Equals(Me.NameUpper, other.NameUpper, StringComparison.Ordinal)
            End Function

            Public Overrides Function Equals(obj As Object) As Boolean
                Return TypeOf obj Is LookupKey_ AndAlso Equals(DirectCast(obj, LookupKey_))
            End Function

            Public Overrides Function GetHashCode() As Integer
                Return HashCode.Combine(NameUpper, Size)
            End Function
        End Structure

        Private NotInheritable Class LookupFileIndex_
            Private ReadOnly _ticksByKey As New Dictionary(Of LookupKey_, List(Of Long))()

            Friend Sub Add(name As String, size As Long, lastWriteUtcTicks As Long)
                Dim key As New LookupKey_(name, size)
                Dim ticksList As List(Of Long) = Nothing
                If Not _ticksByKey.TryGetValue(key, ticksList) Then
                    ticksList = New List(Of Long)(1)
                    _ticksByKey(key) = ticksList
                End If
                ticksList.Add(lastWriteUtcTicks)
            End Sub

            Friend Function ContainsMatch(fileName As String, size As Long, lastWriteUtcTicks As Long) As Boolean
                Dim key As New LookupKey_(fileName, size)
                Dim ticksList As List(Of Long) = Nothing
                If Not _ticksByKey.TryGetValue(key, ticksList) Then
                    Return False
                End If

                For Each candidateTicks As Long In ticksList
                    If Math.Abs(candidateTicks - lastWriteUtcTicks) <= _twoSecondsTicks Then
                        Return True
                    End If
                Next candidateTicks
                Return False
            End Function

        End Class

        ''' <summary>
        ''' Scans all requested lookup drives (reusing already loaded srcItems/dstItems maps
        ''' when the drive matches local source or destination) and excludes srcSub / dstSub.
        ''' </summary>
        Private Function BuildLookupIndex(
                                          lookupDrives As Char(),
                                          srcIsRemote As Boolean,
                                          srcDrive As Char,
                                          srcSub As String,
                                          srcItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                          dstIsRemote As Boolean,
                                          dstDrive As Char,
                                          dstSub As String,
                                          dstItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_)
                                          ) As LookupFileIndex_

            Dim index As New LookupFileIndex_()
            If lookupDrives Is Nothing OrElse lookupDrives.Length = 0 Then
                Return index
            End If

            Dim srcUpper As Char = Char.ToUpperInvariant(srcDrive)
            Dim dstUpper As Char = Char.ToUpperInvariant(dstDrive)

            For Each drive As Char In lookupDrives
                Dim dUpper As Char = Char.ToUpperInvariant(drive)
                Dim driveItems As Dictionary(Of ULong, LinearMftParser_Module.MftItem_)

                ' Reuse already scanned local $MFT dictionaries to avoid reading the same volume twice.
                If Not srcIsRemote AndAlso dUpper = srcUpper AndAlso srcItems IsNot Nothing Then
                    driveItems = srcItems
                ElseIf Not dstIsRemote AndAlso dUpper = dstUpper AndAlso dstItems IsNot Nothing Then
                    driveItems = dstItems
                Else
                    Const count = 1
                    Dim row = ConsoleOutput.ReserveProgressRows(count)
                    Dim sw As New Stopwatch
                    driveItems = LinearMftParser_Module.ReadMftWithProgress(phase:="MftLookup", volumeOrDrive:=dUpper.ToString(), rowIndex:=row, sw:=sw)
                    ConsoleOutput.ReleaseProgressRows(firstRow:=row, rowCount:=count)
                End If

                Dim excludedRoots As New HashSet(Of ULong)()
                If Not srcIsRemote AndAlso dUpper = srcUpper Then
                    Dim srcExcludedId As ULong = ResolveFolderId(driveItems, srcSub)
                    If srcExcludedId <> 0UL Then
                        excludedRoots.Add(srcExcludedId)
                    End If
                End If

                If Not dstIsRemote AndAlso dUpper = dstUpper Then
                    Dim dstExcludedId As ULong = ResolveFolderId(driveItems, dstSub)
                    If dstExcludedId <> 0UL Then
                        excludedRoots.Add(dstExcludedId)
                    End If
                End If

                CollectDriveFiles(driveItems, excludedRoots, index)
            Next drive

            Return index
        End Function

        Private Function ResolveFolderId(
                                         items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                         subFolder As String
                                         ) As ULong
            Dim segments As String() = If(subFolder, String.Empty).Split(
                                                                         PublicVars.PathSeparator,
                                                                         StringSplitOptions.RemoveEmptyEntries)
            If segments.Length = 0 Then
                ' Entire volume root is excluded.
                Return PublicVars.NTFS_ROOT_FRN
            End If

            Dim currentId As ULong = PublicVars.NTFS_ROOT_FRN
            For Each seg As String In segments
                Dim nextId As ULong = 0UL
                For Each item In items.Values
                    If Not item.IsDirectory OrElse item.Links Is Nothing Then
                        Continue For
                    End If
                    If item.Links.Any(Function(l) l.ParentIndex = currentId AndAlso
                                                  String.Equals(l.Name, seg, StringComparison.OrdinalIgnoreCase)) Then
                        nextId = item.RecordIndex
                        Exit For
                    End If
                Next item
                If nextId = 0UL Then
                    Return 0UL
                End If
                currentId = nextId
            Next seg
            Return currentId
        End Function

        Private Sub CollectDriveFiles(
                                      items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                      excludedFolderIds As HashSet(Of ULong),
                                      index As LookupFileIndex_
                                      )
            If excludedFolderIds.Contains(PublicVars.NTFS_ROOT_FRN) Then
                Return
            End If

            Dim childrenByParent As New Dictionary(Of ULong, List(Of (Id As ULong, Name As String)))(items.Count \ 8)
            For Each item In items.Values
                If item.RecordIndex = PublicVars.NTFS_ROOT_FRN OrElse item.Links Is Nothing Then
                    Continue For
                End If
                For Each link In item.Links
                    If link.ParentIndex = item.RecordIndex Then
                        Continue For
                    End If
                    If link.ParentIndex = PublicVars.NTFS_ROOT_FRN Then
                        If link.Name.StartsWith("$"c, StringComparison.Ordinal) OrElse
                           String.Equals(link.Name, "System Volume Information", StringComparison.OrdinalIgnoreCase) Then
                            Continue For
                        End If
                    End If
                    Dim list As List(Of (Id As ULong, Name As String)) = Nothing
                    If Not childrenByParent.TryGetValue(link.ParentIndex, list) Then
                        list = New List(Of (Id As ULong, Name As String))(8)
                        childrenByParent(link.ParentIndex) = list
                    End If
                    list.Add((item.RecordIndex, link.Name))
                Next link
            Next item

            Dim pending As New Stack(Of ULong)()
            pending.Push(PublicVars.NTFS_ROOT_FRN)

            While pending.Count > 0
                Dim dirId As ULong = pending.Pop()
                Dim kids As List(Of (Id As ULong, Name As String)) = Nothing
                If Not childrenByParent.TryGetValue(dirId, kids) Then
                    Continue While
                End If

                For Each kid In kids
                    If excludedFolderIds.Contains(kid.Id) Then
                        Continue For
                    End If

                    Dim item = items(kid.Id)
                    If item.IsReparsePoint Then
                        Continue For
                    End If

                    If item.IsDirectory Then
                        pending.Push(kid.Id)
                    Else
                        index.Add(kid.Name, item.Size, item.LastWriteUtcTicks)
                    End If
                Next kid
            End While
        End Sub

        Public Sub SkipDupsOnLookupDrives(
                                          srcItems As Dictionary(Of ULong, MftItem_),
                                          dstItems As Dictionary(Of ULong, MftItem_),
                                          srcSub As String,
                                          dstSub As String,
                                          ByRef deltas As List(Of TreeDeltaItem_)
                                          )
            If PublicVars.LookupDrives.Length = 0 Then Return

            Dim swLookup As Stopwatch = Stopwatch.StartNew()
            Dim lookupIndex = MftDecode.LookupIndex_Module.BuildLookupIndex(
                                                                            PublicVars.LookupDrives,
                                                                            PublicVars.srcEp.IsRemote,
                                                                            PublicVars.srcEp.DriveLetter,
                                                                            srcSub,
                                                                            srcItems,
                                                                            PublicVars.dstEp.IsRemote,
                                                                            PublicVars.dstEp.DriveLetter,
                                                                            dstSub,
                                                                            dstItems)

            Dim beforeCount As Integer = deltas.Count
            deltas.RemoveAll(
                             Function(d)
                                 Return (
                                            d.Action = MftDecode.ETreeDeltaAction.CopyNew OrElse
                                            d.Action = MftDecode.ETreeDeltaAction.CopyModified
                                        ) AndAlso
                                        lookupIndex.ContainsMatch(IO.Path.GetFileName(d.RelativePath), d.Size, d.LastWriteUtcTicks)
                             End Function
                            )
            swLookup.Stop()

            Dim skipped As Integer = beforeCount - deltas.Count
            Dim labelLookup As String = "LookupDrives:"
            ConsoleOutput.WriteInfo($"{labelLookup.PadLeft(Tab1TimingOutput)} {swLookup.Elapsed.TotalSeconds,6:F2} s ({skipped,10:N0} skipped)")
        End Sub

    End Module

End Namespace
