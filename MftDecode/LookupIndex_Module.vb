
Imports System.IO.Enumeration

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

        Public NotInheritable Class LookupFileIndex_

            Private ReadOnly _ticksByKey As New Dictionary(Of LookupKey_, List(Of Long))

            Public ReadOnly Property Count As Integer
                Get
                    Return _allTicks.Count
                End Get
            End Property

            Private ReadOnly _allTicks As New List(Of Long)
            Private _sortedTicks As Long() = Array.Empty(Of Long)

            Friend Sub Add(
                           name As String,
                           size As Long,
                           lastWriteUtcTicks As Long
                           )

                Dim key As New LookupKey_(name, size)
                Dim ticksList As List(Of Long) = Nothing
                If Not _ticksByKey.TryGetValue(key, ticksList) Then
                    ticksList = New List(Of Long)(1)
                    _ticksByKey(key) = ticksList
                End If
                ticksList.Add(lastWriteUtcTicks)
                _allTicks.Add(lastWriteUtcTicks)
            End Sub

            Friend Sub FinalizeTimestampIndex()
                _sortedTicks = _allTicks.ToArray()
                Array.Sort(_sortedTicks)
            End Sub

            Public Function ContainsMatch(fileName As String, size As Long, lastWriteUtcTicks As Long) As Boolean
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

            ''' <summary>
            ''' Returns True when any indexed file on the lookup drives has a LastWriteTimeUtc
            ''' within +/- maxDiffSeconds of lastWriteUtcTicks.
            ''' </summary>
            Public Function ContainsTimestampWithin(lastWriteUtcTicks As Long, maxDiffSeconds As Integer) As Boolean
                If maxDiffSeconds < 0 OrElse _sortedTicks.Length = 0 Then
                    Return False
                End If

                Dim toleranceTicks As Long = CLng(maxDiffSeconds) * TimeSpan.TicksPerSecond
                Dim idx As Integer = Array.BinarySearch(_sortedTicks, lastWriteUtcTicks)
                If idx >= 0 Then
                    Return True
                End If

                ' Bitwise complement gives the insertion index of the first timestamp greater than target.
                Dim insertPos As Integer = Not idx
                If insertPos < _sortedTicks.Length AndAlso
                   Math.Abs(_sortedTicks(insertPos) - lastWriteUtcTicks) <= toleranceTicks Then
                    Return True
                End If

                If insertPos > 0 AndAlso
                   Math.Abs(lastWriteUtcTicks - _sortedTicks(insertPos - 1)) <= toleranceTicks Then
                    Return True
                End If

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

            Dim swLookup As New Stopwatch
            swLookup.Start()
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

            index.FinalizeTimestampIndex()
            swLookup.Stop()

            Dim drivesText = String.Join(",", lookupDrives.Select(Function(d) $"{Char.ToUpperInvariant(d)}:"))
            ConsoleOutput.WriteLineTab1Info(id:="LookupIndex", sw:=swLookup, nr:=index.Count, s:=$"files indexed on {drivesText}")

            Return index
        End Function

        Private Function ResolveFolderId(
                                         items As Dictionary(Of ULong, LinearMftParser_Module.MftItem_),
                                         subFolder As String
                                         ) As ULong

            Dim segments As String() = If(subFolder, String.Empty).Split(PublicVars.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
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
                    ElseIf MatchesLookupPatterns(kid.Name) Then                                    ' file is in filter list (include, exclude)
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

            Dim beforeCount As Long = deltas.Count
            Dim lookupSec As Integer = PublicVars.LookupSec
            deltas.RemoveAll(Function(d)
                                 If d.Action = MftDecode.ETreeDeltaAction.CopyNew OrElse
                                    d.Action = MftDecode.ETreeDeltaAction.CopyModified Then

                                     If lookupIndex.ContainsMatch(                                 ' remove delta if found in lookup drives
                                            IO.Path.GetFileName(d.RelativePath),
                                            d.Size,
                                            d.LastWriteUtcTicks) Then
                                         Return True
                                     End If
                                 End If

                                 If lookupSec >= 0 AndAlso d.Action = MftDecode.ETreeDeltaAction.CopyNew Then ' remove delta if timestamp diff ok in lookup drives
                                     Return lookupIndex.ContainsTimestampWithin(d.LastWriteUtcTicks, lookupSec)
                                 End If

                                 Return False
                             End Function)

            swLookup.Stop()

            ConsoleOutput.WriteLineTab1Info(id:="LookupDrives", sw:=swLookup, nr:=beforeCount - deltas.Count, s:="skipped")
        End Sub

        Private Function MatchesLookupPatterns(
                                               fileName As String
                                               ) As Boolean
            With PublicVars
                If .IncludePatterns IsNot Nothing AndAlso .IncludePatterns.Length > 0 Then
                    Dim matchedInclude As Boolean = False
                    For Each pattern In .IncludePatterns
                        If FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase:=True) Then
                            matchedInclude = True
                            Exit For
                        End If
                    Next pattern

                    If Not matchedInclude Then
                        Return False
                    End If
                End If

                If .ExcludePatterns IsNot Nothing AndAlso .ExcludePatterns.Length > 0 Then
                    For Each pattern In .ExcludePatterns
                        If FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase:=True) Then
                            Return False
                        End If
                    Next pattern
                End If
            End With

            Return True
        End Function

    End Module

End Namespace
