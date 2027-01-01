Imports System.Globalization
Imports System.IO

Namespace AdbRemote

    ''' <summary>
    ''' Reads a directory tree from an Android device via adb shell and populates the same
    ''' MftItem_ dictionary shape as ReadMft / ReadDirectoryTree (anchored under NTFS_ROOT_FRN = 5)
    ''' so CompareSubtrees and ApplyDeltas work unchanged.
    ''' </summary>
    Friend Module AdbTreeReader_Module

        Private Structure Entry_
            Dim RelPath As String
            Dim IsDir As Boolean
            Dim IsLink As Boolean
            Dim Size As Long
            Dim utcLastWriteTicks As Long

            Public Sub New(relPath As String, isDir As Boolean, isLink As Boolean, size As Long, utcTicks As Long)
                Me.New()
                Me.RelPath = relPath
                Me.IsDir = isDir
                Me.IsLink = isLink
                Me.Size = size
                Me.utcLastWriteTicks = utcTicks
            End Sub
        End Structure

        ''' <summary>
        ''' Lists remotePosixRoot recursively on the target Android device (optional serial)
        ''' and anchors the resulting nodes beneath subFolder under NTFS_ROOT_FRN (5).
        ''' </summary>
        Public Function ReadAdbTree(
                                    serial As String,
                                    remotePosixRoot As String,
                                    subFolder As String,
                                    Optional onProgress As Action(Of Long, Long) = Nothing
                                    ) As Dictionary(Of ULong, MftDecode.MftItem_)

            Dim items As New Dictionary(Of ULong, MftDecode.MftItem_)
            Dim nextId As ULong = 100UL

            Dim currentParentId As ULong = PublicVars.NTFS_ROOT_FRN
            Dim segments As String() = If(subFolder, String.Empty).Split(
                                                                         PublicVars.PathSeparator,
                                                                         StringSplitOptions.RemoveEmptyEntries)

            For Each seg As String In segments
                DoSegment(items, nextId, currentParentId, seg)
            Next seg

            Dim normalizedRoot As String = NormalizePosixRoot(remotePosixRoot)
            If String.IsNullOrEmpty(normalizedRoot) Then
                If segments.Length > 0 Then
                    items.Remove(currentParentId)
                End If
                Return items
            End If

            Dim folderIdsByRelPath As New Dictionary(Of String, ULong)(StringComparer.Ordinal) From
                {
                    {String.Empty, currentParentId}
                }
            Dim quotedRoot As String = QuotePosixSingle(normalizedRoot)

            Dim psi = GetAdbProcessStartInfo(serial)
            With psi
                .ArgumentList.Add("shell")
                ' .ArgumentList.Add($"if [ -d {quotedRoot} ]; then find {quotedRoot} -mindepth 1 -exec stat -c '%F|%s|%Y|%n' {{}} +; fi")
                .ArgumentList.Add($"find {quotedRoot}/ -mindepth 1 -exec stat -c '%F|%s|%Y|%n' {{}} +")
            End With

            Dim rootExists As Boolean = False
            Dim rootcheckPsi = GetAdbProcessStartInfo(serial)
            With rootcheckPsi
                .ArgumentList.Add("shell")
                .ArgumentList.Add($"[ -d {quotedRoot} ] && echo OK || echo MISSING")
            End With

            Using checkProc As Process = Process.Start(rootcheckPsi)
                Dim checkOut As String = checkProc.StandardOutput.ReadToEnd().Trim()
                Dim checkErr As String = checkProc.StandardError.ReadToEnd().Trim()
                checkProc.WaitForExit()
                If checkProc.ExitCode <> 0 Then
                    Throw New IOException($"adb root check failed ({checkProc.ExitCode}): {checkErr}".Trim())
                End If
                rootExists = String.Equals(checkOut, "OK", StringComparison.Ordinal)
            End Using

            If Not rootExists Then
                If segments.Length > 0 Then
                    items.Remove(currentParentId)
                End If
                Return items
            End If

            ' Collect parsed entries first so parent folders are always inserted before children
            ' even if find emits a deeper path out of order.

            Dim pendingEntries As New List(Of Entry_)
            Dim scannedBytes = DoAdbScan(onProgress, normalizedRoot, psi, pendingEntries)
            ' onProgress?.Invoke(scannedBytes, Math.Max(1L, scannedBytes))
            onProgress?.Invoke(CLng(pendingEntries.Count), -1L)

            pendingEntries.Sort(
                                Function(a, b) String.CompareOrdinal(a.RelPath, b.RelPath))

            Dim isSource As Boolean = PublicVars.SrcEp IsNot Nothing AndAlso
                                      PublicVars.SrcEp.IsAdb AndAlso
                                      String.Equals(normalizedRoot, PublicVars.SrcEp.AdbPosixPath, StringComparison.Ordinal)
            If isSource Then
                _sourcePathsByRecord.Clear()
            End If

            For Each entry In pendingEntries
                DoPendingEntry(items:=items, nextId:=nextId, normalizedRoot:=normalizedRoot,
                               folderIdsByRelPath:=folderIdsByRelPath, isSource:=isSource, entry:=entry)
            Next entry

            Return items
        End Function

        Private Function DoAdbScan(
                                   onProgress As Action(Of Long, Long),
                                   normalizedRoot As String,
                                   psi As ProcessStartInfo,
                                   pendingEntries As List(Of Entry_)
                                   ) As Long

            ' Dim scannedBytes = 0L
            Dim scannedStreamBytes As Long = 0L
            Using proc As Process = Process.Start(psi)
                Dim stderrTask = proc.StandardError.ReadToEndAsync()

                While True
                    Dim line As String = proc.StandardOutput.ReadLine()
                    If line Is Nothing Then
                        Exit While
                    End If

                    scannedStreamBytes += Text.Encoding.UTF8.GetByteCount(line) + 1L

                    Dim parsed = TryParseStatLine(line, normalizedRoot)
                    If parsed.HasValue Then
                        pendingEntries.Add(parsed.Value)
                        onProgress?.Invoke(CLng(pendingEntries.Count), 0L)
                    End If
                End While

                proc.WaitForExit()
                Dim stderrText As String = stderrTask.GetAwaiter().GetResult().Trim()
                If proc.ExitCode <> 0 AndAlso pendingEntries.Count = 0 AndAlso Not String.IsNullOrEmpty(stderrText) Then
                    Throw New IOException($"adb scan failed ({proc.ExitCode}): {stderrText}")
                End If
            End Using

            onProgress?.Invoke(scannedStreamBytes, Math.Max(1L, scannedStreamBytes))

            Return scannedStreamBytes
        End Function

        Private Sub DoSegment(
                              ByRef items As Dictionary(Of ULong, MftDecode.MftItem_),
                              ByRef nextId As ULong,
                              ByRef currentParentId As ULong,
                              seg As String
                              )

            Dim folderId As ULong = nextId
            nextId += 1UL

            Dim link As New MftDecode.MftNameLink_ With
                {
                    .ParentIndex = currentParentId,
                    .Name = seg,
                    .NamespaceId = 1,
                    .IsReparsePoint = False
                }

            items(folderId) = New MftDecode.MftItem_ With
                              {
                                  .RecordIndex = folderId,
                                  .ParentIndex = currentParentId,
                                  .Name = seg,
                                  .IsDirectory = True,
                                  .IsReparsePoint = False,
                                  .Size = 0L,
                                  .LastWriteUtcTicks = 0L,
                                  .Links = New List(Of MftDecode.MftNameLink_) From {link}
                              }

            currentParentId = folderId
        End Sub

        Private Sub DoPendingEntry(
                                   ByRef items As Dictionary(Of ULong, MftDecode.MftItem_),
                                   ByRef nextId As ULong,
                                   normalizedRoot As String,
                                   ByRef folderIdsByRelPath As Dictionary(Of String, ULong),
                                   isSource As Boolean,
                                   entry As Entry_
                                   )

            Dim slashIdx As Integer = entry.RelPath.LastIndexOf("/"c)
            Dim parentRel As String = If(slashIdx > 0, entry.RelPath.Substring(0, slashIdx), String.Empty)
            Dim itemName As String = If(slashIdx >= 0, entry.RelPath.Substring(slashIdx + 1), entry.RelPath)
            If String.IsNullOrEmpty(itemName) Then
                Return
            End If

            Dim parentId As ULong = EnsureParentFolder(parentRel, folderIdsByRelPath, items, nextId)
            Dim itemId As ULong = nextId
            nextId += 1UL

            Dim displayName = itemName
            If isSource AndAlso Not entry.IsDir AndAlso Not entry.IsLink Then
                _sourcePathsByRecord(itemId) = $"{normalizedRoot}/{entry.RelPath}"
                displayName = ApplyAdbDcimPrefixToFileName(
                                                           itemName,
                                                           normalizedRoot,
                                                           entry.RelPath,
                                                           entry.utcLastWriteTicks)
            End If

            Dim link As New MftDecode.MftNameLink_ With
                {
                    .ParentIndex = parentId,
                    .Name = displayName,
                    .NamespaceId = 1,
                    .FileNameRealSize = If(entry.IsDir OrElse entry.IsLink, 0L, entry.Size),
                    .IsReparsePoint = entry.IsLink
                }

            items(itemId) = New MftDecode.MftItem_ With
                            {
                                .RecordIndex = itemId,
                                .ParentIndex = parentId,
                                .Name = displayName,
                                .IsDirectory = entry.IsDir,
                                .IsReparsePoint = entry.IsLink,
                                .Size = If(entry.IsDir OrElse entry.IsLink, 0L, entry.Size),
                                .LastWriteUtcTicks = entry.utcLastWriteTicks,
                                .Links = New List(Of MftDecode.MftNameLink_) From {link}
                            }

            If entry.IsDir AndAlso Not entry.IsLink Then
                folderIdsByRelPath(entry.RelPath) = itemId
            End If
        End Sub

        Private ReadOnly _sourcePathsByRecord As New Dictionary(Of ULong, String)()

        Friend Function TryGetOriginalSourcePath(recordIndex As ULong, ByRef originalPosixPath As String) As Boolean
            Return _sourcePathsByRecord.TryGetValue(recordIndex, originalPosixPath)
        End Function

        Private Function TryParseStatLine(
                                          rawLine As String,
                                          normalizedRoot As String
                                          ) As Entry_?

            Dim line As String = rawLine.TrimEnd(ControlChars.Cr)
            If String.IsNullOrEmpty(line) Then
                Return Nothing
            End If

            ' Split only the first 3 '|' delimiters so filenames containing '|' remain intact.
            Dim p1 As Integer = line.IndexOf("|"c)
            If p1 <= 0 Then Return Nothing
            Dim p2 As Integer = line.IndexOf("|"c, p1 + 1)
            If p2 <= p1 Then Return Nothing
            Dim p3 As Integer = line.IndexOf("|"c, p2 + 1)
            If p3 <= p2 Then Return Nothing

            Dim fileType As String = line.Substring(0, p1).Trim().ToLowerInvariant()
            Dim sizeText As String = line.Substring(p1 + 1, p2 - p1 - 1).Trim()
            Dim unixText As String = line.Substring(p2 + 1, p3 - p2 - 1).Trim()
            Dim fullPath As String = line.Substring(p3 + 1)

            Dim prefix As String = normalizedRoot & "/"
            fullPath = fullPath.Replace("//", "/")
            If Not fullPath.StartsWith(prefix, StringComparison.Ordinal) Then
                Return Nothing
            End If

            Dim relPath As String = fullPath.Substring(prefix.Length).Trim("/"c)
            If String.IsNullOrEmpty(relPath) Then
                Return Nothing
            End If

            Dim isDir As Boolean = fileType.Contains("directory", StringComparison.Ordinal)
            Dim isLink As Boolean = fileType.Contains("symbolic link", StringComparison.Ordinal)

            Dim size As Long = 0L
            Long.TryParse(sizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, size)

            Dim dotIdx As Integer = unixText.IndexOf("."c)
            If dotIdx > 0 Then
                unixText = unixText.Substring(0, dotIdx)
            End If

            Dim unixSec As Long = 0L
            Dim utcTicks As Long = 0L
            If Long.TryParse(unixText, NumberStyles.Integer, CultureInfo.InvariantCulture, unixSec) AndAlso unixSec > 0L Then
                utcTicks = DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime.Ticks
            End If

            Return New Entry_(relPath:=relPath, isDir:=isDir, isLink:=isLink, size:=size, utcTicks:=utcTicks)
        End Function

        Private Function EnsureParentFolder(
                                            parentRel As String,
                                            folderIdsByRelPath As Dictionary(Of String, ULong),
                                            items As Dictionary(Of ULong, MftDecode.MftItem_),
                                            ByRef nextId As ULong
                                            ) As ULong
            Dim existingId As ULong = 0UL
            If folderIdsByRelPath.TryGetValue(parentRel, existingId) Then
                Return existingId
            End If
            Dim currentRel As String = String.Empty
            Dim currentId As ULong = folderIdsByRelPath(String.Empty)
            For Each seg As String In parentRel.Split("/"c, StringSplitOptions.RemoveEmptyEntries)
                currentRel = If(String.IsNullOrEmpty(currentRel), seg, $"{currentRel}/{seg}")
                Dim nextFolderId As ULong = 0UL
                If Not folderIdsByRelPath.TryGetValue(currentRel, nextFolderId) Then
                    nextFolderId = nextId
                    nextId += 1UL
                    Dim link As New MftDecode.MftNameLink_ With
                        {
                            .ParentIndex = currentId,
                            .Name = seg,
                            .NamespaceId = 1,
                            .IsReparsePoint = False
                        }
                    items(nextFolderId) = New MftDecode.MftItem_ With
                                          {
                                              .RecordIndex = nextFolderId,
                                              .ParentIndex = currentId,
                                              .Name = seg,
                                              .IsDirectory = True,
                                              .IsReparsePoint = False,
                                              .Size = 0L,
                                              .LastWriteUtcTicks = 0L,
                                              .Links = New List(Of MftDecode.MftNameLink_) From {link}
                                          }
                    folderIdsByRelPath(currentRel) = nextFolderId
                End If
                currentId = nextFolderId
            Next seg
            Return currentId
        End Function

        Private Function NormalizePosixRoot(rawRoot As String) As String
            If String.IsNullOrWhiteSpace(rawRoot) Then
                Return String.Empty
            End If

            Dim cleaned As String = rawRoot.Replace("\", "/").TrimEnd("/"c)
            If Not cleaned.StartsWith("/"c) Then
                cleaned = "/" & cleaned
            End If
            Return cleaned
        End Function

        Private Function QuotePosixSingle(value As String) As String
            Return "'" & value.Replace("'", "'''") & "'"
        End Function

    End Module

End Namespace

#Region "adb find"

' Die Zeile schickt einen kurzen POSIX-Shell-Befehl an adb shell, der alle Dateien und Unterordner unterhalb von quotedRoot in einem einzigen Durchlauf als Textzeilen (Typ|Größe|Unix-Zeitstempel|Pfad) zurückliefert:
' • if [ -d {quotedRoot} ]; then ...; fi Prüft zuerst, ob quotedRoot überhaupt als Verzeichnis existiert; fehlt der Ordner (z. B. ein noch nicht angelegter Zielordner), bricht der Befehl still ohne Fehlermeldung ab.
' • find {quotedRoot} -mindepth 1: Sucht rekursiv alle Einträge unterhalb des Startordners und lässt den Startordner selbst (depth 0) weg.
' • -exec stat -c '%F|%s|%Y|%n' {{}} +: Übergibt die gefundenen Pfade gebündelt (wie xargs, durch das + statt eines eigenen Prozesses pro Datei) an stat. Die doppelten geschweiften Klammern {{}} sind nur das VB.NET-Escaping im $""-String – in der Shell kommt {} an.
'    • %F: Dateityp als Text (regular file, Directory, symbolic link)
'    • %s: Dateigröße in Bytes
'    • %Y: Letzte Änderungszeit(mtime) als ganze UTC-Unix-Sekunden
'    • %n: Vollständiger Pfad auf dem Android-Gerät
' Da ReadAdbTree direkt darunter ohnehin schon eine eigene [ -d {quotedRoot} ]-Vorabprüfung ausführt, ist das äußere if [ -d ... ] hier nur ein doppelter Sicherheitsgurt.
' Falls du dir den doppelten adb shell-Start für die Vorabprüfung sparen möchtest, kann ich dir zeigen,
' wie du das direkt über eine MISSING-Ausgabe im else-Zweig desselben Befehls erledigst.

'            PS C:  \__Daten\Dev\VB\XMftMirror> adb -s emulator-5554 shell "if [ -d '/storage/emulated/0/Books' ]; then find '/storage/emulated/0/Books' -mindepth 1 -exec stat -c '%F|%s|%Y|%n' {} +; fi"
' regular File|1340384|1715193780|/storage/emulated/0/Books/Schatzberg Band 2_ Eintritt In Das Reich Der Gotter, Der - Cinamar, Radu.epub
' regular File|554679|1715193780|/storage/emulated/0/Books/Schatzberg Band 4_ Das geheime Pergament, Der - Cinamar, Radu.epub
' regular File|41900406|1670585760|/storage/emulated/0/Books/Energie aus dem All_ Geheimnis einer neuen Energiequelle - Schneider, Adolf & Schneider, Inge.epub
' regular File|527511|1670585820|/storage/emulated/0/Books/Vereinigung der Populationen der Inneren und der Ausseren Erde_u den Menschen der Ausseren Erde - Reymond, Paulette Marie.epub
' regular File|1698537|1715193780|/storage/emulated/0/Books/Schatzberg Band 1_ Abenteuer in Rumanien (Transylvanian Series Book 1), Der - Cinamar, Radu.epub
' regular File|7765362|1670585820|/storage/emulated/0/Books/WIR WERDEN SIE NIE IM STICH LASSEN _ Begegnungen mit Val Thor u Reisen jenseits der Erde (German Edition) - Danaan, Elena.epub
' regular File|4083066|1715193780|/storage/emulated/0/Books/Schatzberg Band 5_ Der Weg nach Shamballah - der zweite Tunnel, Der - Cinamar, Radu.epub
' regular File|6271737|1715193780|/storage/emulated/0/Books/Schatzberg Band 6_ Geheimnisse der Menschheitsgeschichte - der Weg In die Gottlichkeit, Der - Cinamar, Radu.epub
' regular File|585826|1798726404|/storage/emulated/0/Books/Priestess Itfut - Zeland, Vadim.epub
' regular File|2121960|1715193780|/storage/emulated/0/Books/Schatzberg Band 3_ Abenteuer In Agypten_ Der Erste Tunnel, Der - Cinamar, Radu.epub
' PS C:  \__Daten\Dev\VB\XMftMirror>
' PS C:  \__Daten\Dev\VB\XMftMirror>
' PS C:  \__Daten\Dev\VB\XMftMirror> adb -s emulator-5554 shell "find '/storage/emulated/0/Books' -mindepth 1 -exec stat -c '%F|%s|%Y|%n' {} +"
' regular File|1340384|1715193780|/storage/emulated/0/Books/Schatzberg Band 2_ Eintritt In Das Reich Der Gotter, Der - Cinamar, Radu.epub
' regular File|554679|1715193780|/storage/emulated/0/Books/Schatzberg Band 4_ Das geheime Pergament, Der - Cinamar, Radu.epub
' regular File|41900406|1670585760|/storage/emulated/0/Books/Energie aus dem All_ Geheimnis einer neuen Energiequelle - Schneider, Adolf & Schneider, Inge.epub
' regular File|527511|1670585820|/storage/emulated/0/Books/Vereinigung der Populationen der Inneren und der Ausseren Erde_u den Menschen der Ausseren Erde - Reymond, Paulette Marie.epub
' regular File|1698537|1715193780|/storage/emulated/0/Books/Schatzberg Band 1_ Abenteuer in Rumanien (Transylvanian Series Book 1), Der - Cinamar, Radu.epub
' regular File|7765362|1670585820|/storage/emulated/0/Books/WIR WERDEN SIE NIE IM STICH LASSEN _ Begegnungen mit Val Thor u Reisen jenseits der Erde (German Edition) - Danaan, Elena.epub
' regular File|4083066|1715193780|/storage/emulated/0/Books/Schatzberg Band 5_ Der Weg nach Shamballah - der zweite Tunnel, Der - Cinamar, Radu.epub
' regular File|6271737|1715193780|/storage/emulated/0/Books/Schatzberg Band 6_ Geheimnisse der Menschheitsgeschichte - der Weg In die Gottlichkeit, Der - Cinamar, Radu.epub
' regular File|585826|1798726404|/storage/emulated/0/Books/Priestess Itfut - Zeland, Vadim.epub
' regular File|2121960|1715193780|/storage/emulated/0/Books/Schatzberg Band 3_ Abenteuer In Agypten_ Der Erste Tunnel, Der - Cinamar, Radu.epub
' PS C:  \__Daten\Dev\VB\XMftMirror>
' PS C:  \__Daten\Dev\VB\XMftMirror>
'
' PS C: \__Daten\Dev\VB\XMftMirror> adb -s emulator-5554 shell "find '/sdcard/' -mindepth 1 -exec stat -c '%F|%s|%Y|%n' {} +"
' PS C: \__Daten\Dev\VB\XMftMirror>
#End Region
