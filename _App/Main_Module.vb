Imports System.IO
Imports System.Runtime.InteropServices.JavaScript.JSType
Imports XMftMirror.MftRemote

Friend Module Main_Module

    Public Const tab1TimingOutput = 20

    ' • Bei copyReparsePoints = False werden Junctions und Symlinks in der Quelle komplett ignoriert.
    ' • Bei copyReparsePoints = True werden sie als Link-Objekt übertragen, ohne ihrem Zielverzeichnis in der Quelle zu folgen.
    Private Const _app = "XMftMirror.exe"
    Private Const _vss = "VSS"
    Private Const _dryRun = "DRYRUN"
    Private Const _verify = "VERIFY"
    Private Const _agent = "AGENT"
    Private Const _noParallel = "NOPARALLEL"

    Public Function Main(args As String()) As Integer

        If args Is Nothing OrElse args.Length < 2 Then
            Console.Error.WriteLine($"
Usage: {_app} <src> <dst> [/{_vss}] [/{_dryRun}] [/{_verify}] [/{_noParallel}] [/{_agent}]

ADMIN RIGHTS REQUIRED: {_app} must be run as Administrator to read the source drive's MFT.

    /{_vss}      Use Volume Shadow Copy Service (VSS) to read the source drive. 
    /{_dryRun}   Show what would be done, but do not actually copy or delete files.
    /{_verify}   Verify copied files by comparing their contents (slower, but safer).
    /{_noParallel} Do not read source and destination MFTs in parallel (useful for debugging).

    /{_agent}    INTERNAL USE ONLY: Use remote agent to read the source drive, e.g. \\hase\C$\__Daten M:\__Daten 

Example: {_app} C:\__Daten M:\__Daten /{_vss} /{_verify}
")
            Return 1
        End If

        Dim srcFull As String = Nothing
        Dim dstFull As String = Nothing
        DecodeOptions(args, srcFull, dstFull)

        If Not Directory.Exists(srcFull) Then
            Console.Error.WriteLine($"Source directory ""{srcFull}"" does not exist.")
            Return 1
        End If

        If PublicVars.UseRemoteModeAgent Then
            ' MftRemote.ServeSingleRequest()
            MftRemote.RunAsOneShotService()
            Return 0
        End If

        Dim srcDriveRoot As String = Path.GetPathRoot(srcFull)
        Dim dstDriveRoot As String = Path.GetPathRoot(dstFull)
        If String.IsNullOrEmpty(srcDriveRoot) OrElse srcDriveRoot.Length < 2 OrElse srcDriveRoot(1) <> ":"c OrElse
           String.IsNullOrEmpty(dstDriveRoot) OrElse dstDriveRoot.Length < 2 OrElse dstDriveRoot(1) <> ":"c Then
            Console.Error.WriteLine("<src> and <dst> must be local drives (e.g. C:\__Daten).")
            Return 1
        End If

        WriteInfo($"{_app.PadLeft(tab1TimingOutput)} ""{srcFull}"" ""{dstFull}"" {If(PublicVars.UseVSS, _vss, "")}")

        Try
            If PublicVars.UseVSS Then
                MftMirrorVss(srcFull, dstFull)
            Else
                MftMirror(srcFull, dstFull)
            End If

        Catch ex As Exception

        End Try

        If PublicVars.ErrorCount > 0 Then
            Console.Error.WriteLine($"{PublicVars.ErrorCount} error(s) occured.")
            Return 1
        Else
            Return 0
        End If
    End Function

    Private Sub DecodeOptions(
                              args() As String,
                              ByRef srcFull As String,
                              ByRef dstFull As String
                              )
        Dim i = 0
        srcFull = NormalizeDriveOrPath(args(i))
        i += 1
        dstFull = NormalizeDriveOrPath(args(i))
        i += 1

        While i < args.Length
            Dim opt = args(i).TrimStart("/"c, "-"c).ToUpperInvariant

            With PublicVars
                If Not .UseVSS Then .UseVSS = opt = _vss
                If Not .UseDryRun Then .UseDryRun = opt = _dryRun
                If Not .UseVerify Then .UseVerify = opt = _verify
                If Not .UseRemoteModeAgent Then .UseRemoteModeAgent = opt = _agent
                If Not .UseNoParallel Then .UseNoParallel = opt = _noParallel
            End With

            i += 1
        End While
    End Sub

    Private Function NormalizeDriveOrPath(raw As String) As String
        Dim trimmed As String = raw.Trim()

        If trimmed.Length = 1 AndAlso Char.IsLetter(trimmed(0)) Then                               ' "C "
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        If trimmed.Length = 2 AndAlso Char.IsLetter(trimmed(0)) AndAlso trimmed(1) = ":"c Then     ' "C:"
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        Dim full As String = Path.GetFullPath(trimmed)
        Dim root As String = Path.GetPathRoot(full)
        ' Laufwerkswurzel ("D:\") nicht zu "D:" abschneiden
        If String.Equals(full, root, StringComparison.OrdinalIgnoreCase) Then
            Return root
        End If

        Return full.TrimEnd("\"c)
    End Function

    Private Sub MftMirror(sSrc As String, sDst As String)
        Dim srcSub = GetSub(sSrc)
        Dim dstSub = GetSub(sDst)

        MftProcess(sSrc:=sSrc.Substring(0, 1), sDst:=sDst, srcSub:=srcSub, dstSub:=dstSub, snapshotSrcRoot:=sSrc)
    End Sub

    Private Function GetSub(s As String) As String
        Dim sRoot As String = Path.GetPathRoot(s)
        Dim sSub = If(
                      s.Length <= sRoot.Length,
                      String.Empty,
                      s.Substring(sRoot.Length).Trim("\"c))
        Return sSub
    End Function

    Private Sub MftMirrorVss(sSrc As String, sDst As String)
        Dim cSrcDrive = CChar(sSrc.Substring(0, 1))
        ' Dim cDstDrive = CChar(sDst.Substring(0, 1))

        Dim srcSub = GetSub(sSrc)
        Dim dstSub = GetSub(sDst)

        Using snap = VolumeShadowCopyService.VssSnapshotScope_.Create(cSrcDrive)
            If PublicVars.UseRemoteModeAgent Then
                MftRemoteProcess(sSrc:=snap.DeviceObject, sDst:=sDst, srcSub:=srcSub, dstSub:=dstSub, snapshotSrcRoot:=snap.GetSnapshotPath(srcSub))
            Else
                MftProcess(sSrc:=snap.DeviceObject, sDst:=sDst, srcSub:=srcSub, dstSub:=dstSub, snapshotSrcRoot:=snap.GetSnapshotPath(srcSub))
            End If
        End Using
    End Sub

    Private Sub MftProcess(
                           sSrc As String,
                           sDst As String,
                           srcSub As String,
                           dstSub As String,
                           snapshotSrcRoot As String
                           )

        Dim dstDrive As String = sDst.Substring(0, 1)
        Dim srcItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
        Dim dstItems As Dictionary(Of ULong, MftDecode.LinearMftParser_Module.MftItem_) = Nothing
        Dim swSrc As New Stopwatch
        Dim swDst As New Stopwatch

        Dim swSrcAndDst As Stopwatch = Stopwatch.StartNew()
        If PublicVars.UseNoParallel Then
            GetItemsSerial(sSrc, sDst, srcItems, dstItems, swSrc, swDst)
        Else
            GetItemsParallel(sSrc, dstDrive, srcItems, dstItems, swSrc, swDst)
        End If
        swSrcAndDst.Stop()

        ShowMftDecodeTiming(sSrc, dstDrive, srcItems.Count, dstItems.Count, swSrc, swDst, swSrcAndDst)
        Dim swCompare = Stopwatch.StartNew()
        Dim unchangedBySrcRecord As Dictionary(Of ULong, String) = Nothing
        Dim deltas = MftDecode.MftTreeDiff_Module.CompareSubtrees(srcItems, dstItems, srcSub:=srcSub, dstSub:=dstSub, copyReparsePoints:=PublicVars.CopyReparsePoints, unchangedBySrcRecord:=unchangedBySrcRecord)
        swCompare.Stop()
        With True
            Dim labelCompare = $"{NameOf(MftDecode.MftTreeDiff_Module.CompareSubtrees)}:"
            WriteInfo($"{labelCompare.PadLeft(tab1TimingOutput)} {swCompare.Elapsed.TotalSeconds,6:F2} s ({deltas.Count,10:N0} deltas)")
        End With

        Dim swApply = Stopwatch.StartNew()
        ApplyActions.ApplyDeltas(srcRoot:=snapshotSrcRoot, dstRoot:=sDst, deltas:=deltas, unchangedBySrcRecord:=unchangedBySrcRecord)
        swApply.Stop()
        Console.WriteLine($"{NameOf(ApplyActions.ApplyDeltas)}: {swApply.Elapsed}, deltas: {deltas.Count}")
    End Sub

    Public Sub ShowMftDecodeTiming(
                                   sSrc As String,
                                   dstDrive As String,
                                   srcItemsCount As Long,
                                   dstItemsCount As Long,
                                   swSrc As Stopwatch,
                                   swDst As Stopwatch,
                                   swSrcAndDst As Stopwatch
                                   )
        With True
            Dim labelReadSrc = $"{NameOf(MftDecode.LinearMftParser_Module.ReadMft)} Src:"
            Dim labelReadDst = $"{NameOf(MftDecode.LinearMftParser_Module.ReadMft)} Dst:"
            Dim labelReadAll = $"{NameOf(MftDecode.LinearMftParser_Module.ReadMft)} S+D:"
            WriteInfo($"{labelReadSrc.PadLeft(tab1TimingOutput)} {swSrc.Elapsed.TotalSeconds,6:F2} s ({srcItemsCount,10:N0} entries) ""{NormalizeDriveOrPath(sSrc)}""")
            WriteInfo($"{labelReadDst.PadLeft(tab1TimingOutput)} {swDst.Elapsed.TotalSeconds,6:F2} s ({dstItemsCount,10:N0} entries) ""{NormalizeDriveOrPath(dstDrive)}""")
            If Not PublicVars.UseNoParallel Then
                WriteInfo($"{labelReadAll.PadLeft(tab1TimingOutput)} {swSrcAndDst.Elapsed.TotalSeconds,6:F2} s (parallel tasks)")
            End If
        End With
    End Sub

    Private Sub GetItemsSerial(sSrc As String, sDst As String, ByRef srcItems As Dictionary(Of ULong, MftDecode.MftItem_), ByRef dstItems As Dictionary(Of ULong, MftDecode.MftItem_), swSrc As Stopwatch, swDst As Stopwatch)
        swSrc.Start()
        srcItems = MftDecode.LinearMftParser_Module.ReadMft(sSrc)                                  ' NICHT snapshotSrcRoot, sondern das Laufwerk des Snapshots (\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX\...)
        swSrc.Stop()

        swDst.Start()
        dstItems = MftDecode.LinearMftParser_Module.ReadMft(sDst.Substring(0, 1))
        swDst.Stop()
    End Sub

    Private Sub GetItemsParallel(
                                 sSrc As String,
                                 dstDrive As String,
                                 ByRef srcItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                 ByRef dstItems As Dictionary(Of ULong, MftDecode.MftItem_),
                                 swSrc As Stopwatch,
                                 swDst As Stopwatch
                                 )
        Dim srcTask = Task.Run(Function()
                                   swSrc.Start()
                                   Dim items = MftDecode.LinearMftParser_Module.ReadMft(sSrc)
                                   swSrc.Stop()
                                   Return (items)
                               End Function)

        Dim dstTask = Task.Run(Function()
                                   swDst.Start()
                                   Dim items = MftDecode.LinearMftParser_Module.ReadMft(dstDrive)
                                   swDst.Stop()
                                   Return (items)
                               End Function)

        Task.WhenAll(srcTask, dstTask).GetAwaiter().GetResult()

        srcItems = srcTask.Result
        dstItems = dstTask.Result
    End Sub

End Module

#Region "git merge origin/master"
' git merge -s ours origin/master -m "Merge origin/master keeping local UTF-8 state"
#End Region
#Region "Main_Module.vb"

' • String.Join("\", pathSegments) läuft nur im Trefferfall Bei 500.0 unveränderten Dateien entstehen 0 Pfad-Strings.
' • Kein globales Pfad-Dictionary: Pro besuchtem Ordner existiert nur kurz ein winziges dstByName mit den direkten Kindern dieses einen Ordners.
' • Typwechsel sauber abgefangen: Wurde eine Datei durch einen gleichnamigen Ordner ersetzt (oder umgekehrt), erzeugt der Vergleich automatisch zuerst den passenden Delete- und dann den CopyNew-Eintrag.
' • Leere neue Ordner: EmitEntireSubtreeAsNew meldet Dateien; beim Kopieren legt Directory.CreateDirectory(Path.GetDirectoryName(dstPath)) alle übergeordneten Zielordner automatisch mit an.
' • Verschachtelte leere Ordner (A\B\C, alle leer): Die Rekursion steigt bis C hinab und meldet einmalig CreateDir für A\B\C; Directory.CreateDirectory legt A, B und C In einem Aufruf an.
' • Leerer Ziel-Stammordner (C:\__Daten komplett leer und M:\__Daten fehlt noch): Durch If pathSegments.Count > 0 wird kein leerer Relativpfad erzeugt – lege Directory.CreateDirectory("M:\__Daten") einmal vor der Schleife an.
' • Kein Path.GetFullPath auf \\?\GLOBALROOT\...: Der frühe Ausstieg über StartsWith("\\?\", ...) verhindert, dass Path.GetFullPath den Device-Pfad des VSS-Snapshots verändert.
' • Keine / in item.RelativePath: Windows normalisiert bei \\?\-Pfaden keine Schrägstriche und keine ..-Segmente; da MftTreeDiff ausschließlich \ zusammensetzt, passt das direkt.
' • Löschen und leere Ordner gleich mit abdecken: Wenn auf M:\__Daten ebenfalls überlange Pfade liegen können, umschließe auch Path.Combine(dstRoot, item.RelativePath) in den Schritten 1 bis 3 mit EnsureExtendedPath(...).
' • Kein mklink /d nötig: Sowohl CreateFile als auch File.Copy (über EnsureExtendedPath) akzeptieren \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyX direkt.
' • Automatisches Aufräumen: Selbst bei einer Exception während des Kopierens löscht Using snap den Snapshot beim Verlassen des Blocks wieder.
' * **`ResolveFolderRecordIndex` nutzt jetzt ebenfalls `childrenIndex`** Dadurch wird der Startpfad (z. B. `__Daten`) direkt über `TreeNodeRef` statt über einen vollen Scan aller `items.Values` aufgelöst.
' * **Reparse Points auf beiden Seiten sauber getrennt:** Liegt im Ziel ein Reparse Point, wo in der Quelle ein normaler Ordner oder eine Datei steht (oder umgekehrt), löscht der Abgleich zuerst das Zielobjekt und legt danach das korrekte Element neu an.
' • Kein Speicher-Overhead für normale Dateien: Nur Dateien mit mindestens zwei $FILE_NAME-Hardlinks im selben $MFT-Record lösen im unveränderten Zweig überhaupt String.Join("\", pathSegments) aus – alle normalen Einzeldateien bleiben weiter String-frei.
' • Sicherer Fallback: Falls die vorgemerkte Zieldatei aus irgendeinem Grund inzwischen fehlt, filtert File.Exists(existingFull) sie vorab aus und der Schleifenkörper fällt sauber auf CopyAndVerify zurück.
' • Self-Contained oder passende .NET-Runtime auf hase: Wenn XMftMirror.exe framework-abhängig gebaut ist, muss auf hase dieselbe .NET-Runtime installiert sein – oder du veröffentlichst einmalig als Single-File / Self-Contained (dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true), dann genügt genau diese eine Datei in \\hase\ADMIN$\Temp\.
' • Kein Neustart nötig: DeleteService markiert den Dienst sofort zum Entfernen, und sobald ServiceMain SERVICE_STOPPED meldet, gibt Windows die .exe frei, sodass die kurze Retry-Schleife \\hase\ADMIN$\Temp\XMftMirrorAgent.exe sauber löscht.
' • Voraussetzung auf hase: Neben Vollzugriff auf C$ und ADMIN$ muss die Remote-SCM-Verbindung (RPC / Datei- und Druckerfreigabe) erlaubt sein; bei Arbeitsgruppen-PCs ohne Domäne greift dafür die Windows-Einstellung LocalAccountTokenFilterPolicy = 1 auf hase.
' • Beide Richtungen abgedeckt: Sowohl Pull-Backups (\\hase\C$\__Daten → C:\__Daten) als auch Push-Backups (C:\__Daten → \\hase\D$\__Daten) und Laufwerkswurzeln (\\hase\D$ oder D:) laufen über denselben Parser.
' • Kein Path.GetFullPath auf \\hase\C$: Der UNC-Zweig zerlegt den String direkt anhand von \, sodass administrative Freigaben mit $ unverändert erhalten bleiben.
' • Eindeutiger Cache-Schlüssel: VolumeKey trennt \\.\C: (lokales C:) sauber von \\hase\C$ (remote C: auf hase), falls beide im selben Lauf vorkommen.

#End Region
#Region "git UTF-16 vs UTF-8"

' Das liegt tatsächlich an der VB.NET-Elementvorlage (Module.vb / Class.vb) selbst: Die älteren VB-Item-Templates In Visual Studio (die bei Hinzufügen → Modul kopiert werden) sind In der Vorlagendatei als UTF-16 LE (FF FE) abgelegt, und beim ersten Speichern behält Visual Studio das Encoding der gerade geöffneten Datei bei – solange keine explizite Speicherregel aktiv ist.
' Deshalb merken es viele andere gar nicht, weil C#-Vorlagen längst UTF-8 sind, während VB.NET über Add → Module genau diese Altlast mitschleppt.

' So übersteuert Visual Studio 2022 das UTF-16-Template beim Speichern dauerhaft

' 1. Option in Visual Studio 2022 aktivieren (ab 17.13): Unter Extras → Optionen → Umgebung → Dokumente (Tools → Options → Environment → Documents) die Option Dateien mit einer bestimmten Codierung speichern (Save files With a specific encoding / Save files With the following encoding) anhaken und Unicode (UTF-8 mit Signatur) – Codepage 65001 wählen. Ab diesem Moment schreibt Visual Studio auch eine aus der UTF-16-Vorlage erzeugte Module1.vb beim ersten Strg+S sofort als UTF-8 um.
' 2. .editorconfig ins Repo-Stammverzeichnis legen: Mit charset = utf - 8 - bom unter [*.vb] greift dieselbe Regel pro Projekt automatisch für jede neu angelegte .vb-Datei.
' 3. Alternativ direkt die Module.vb-Vorlage prüfen: Die lokalen VB-Item-Templates liegen im Visual-Studio-Installationsordner unter Common7\IDE\ItemTemplates\VisualBasic\... (oft als .zip mit Module.vb). Einmal auf UTF-8 umgespeichert, startet schon der allererste ungespeicherte Entwurf nicht mehr In UTF-16 – allerdings überschreibt ein Visual-Studio-Update diesen Ordner wieder, weshalb Punkt 1 und 2 dauerhafter sind.


' Alle .vb-Dateien einheitlich nach UTF-8 mit BOM schreiben (egal, ob eine Datei gerade UTF-16LE-BOM oder schon UTF-8 war – StreamReader mit detectEncodingFromByteOrderMarks:=True erkennt beides korrekt):

' PS C : \__Daten\Dev\VB\XMftMirror> $utf8Bom = New-Object System.Text.UTF8Encoding($true)
' PS C : \__Daten\Dev\VB\XMftMirror> Get-ChildItem -Recurse -Filter *.vb | ForEach-Object {
' >>     $sr = New-Object System.IO.StreamReader($_.FullName, [System.Text.Encoding]:UTF8, $true)
' >>     try {
' >>         $text = $sr.ReadToEnd()
' >>     } finally {
' >>         $sr.Dispose()
' >>     }
' >>     [System.IO.File]:WriteAllText($_.FullName, $text, $utf8Bom)
' >> }
' PS C : \__Daten\Dev\VB\XMftMirror>
' PS C :  \__Daten\Dev\VB\XMftMirror>


' PS C : \__Daten\Dev\VB\XMftMirror> git checkout -b tmp-origin-renorm origin/master
' branch 'tmp-origin-renorm' set up to track 'origin/master'.
' Switched to a New branch 'tmp-origin-renorm'
' PS C : \__Daten\Dev\VB\XMftMirror> @(
' >>     "*.vb text working-tree-encoding=UTF-16LE-BOM diff=text eol=crlf"
' >>     "*.Designer.vb text -working-tree-encoding diff=text eol=crlf"
' >> ) | Set-Content -Path .gitattributes -Encoding Ascii
' PS C : \__Daten\Dev\VB\XMftMirror>
' PS C : \__Daten\Dev\VB\XMftMirror> git add .gitattributes
' PS C : \__Daten\Dev\VB\XMftMirror> git add --renormalize .
' PS C : \__Daten\Dev\VB\XMftMirror> git commit -m "Renormalize origin/master .vb files"
' [tmp-origin-renorm 0464945] Renormalize origin/master .vb files
' 11 files changed, 2 insertions(+), 63 deletions(-)
' PS C : \__Daten\Dev\VB\XMftMirror>
' PS C : \__Daten\Dev\VB\XMftMirror> git checkout master
' Switched to branch 'master'
' Your branch And 'origin/master' have diverged,
' And have 4 And 1 different commits each, respectively.
'  (use "git pull" if you want to integrate the remote branch with yours)
' PS C : \__Daten\Dev\VB\XMftMirror> git merge tmp-origin-renorm
' warning: Cannot merge binary files: _App/ ApplyDeltas_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/ApplyDeltas_Module.vb
' CONFLICT(content): Merge conflict In _App/ApplyDeltas_Module.vb
' Auto-merging _App/Create_Module.vb
' CONFLICT(add / add): Merge conflict In _App/Create_Module.vb
' warning: Cannot merge binary files: _App/ Delete_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/Delete_Module.vb
' CONFLICT(content): Merge conflict In _App/Delete_Module.vb
' warning: Cannot merge binary files: _App/ FileCopy_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/FileCopy_Module.vb
' CONFLICT(content): Merge conflict In _App/FileCopy_Module.vb
' warning: Cannot merge binary files: _App/ Main_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/Main_Module.vb
' CONFLICT(content): Merge conflict In _App/Main_Module.vb
' warning: Cannot merge binary files: _App/ MftTreeDiff_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/MftTreeDiff_Module.vb
' CONFLICT(content): Merge conflict In _App/MftTreeDiff_Module.vb
' warning: Cannot merge binary files: _App/ ReparsePointCopier_Module.vb(HEAD vs. tmp-origin-renorm)
' Auto-merging _App/ReparsePointCopier_Module.vb
' CONFLICT(content): Merge conflict In _App/ReparsePointCopier_Module.vb
' Automatic merge failed; fix conflicts And Then commit the result.
' PS C : \__Daten\Dev\VB\XMftMirror>
' PS C : \__Daten\Dev\VB\XMftMirror> git merge --abort
' PS C : \__Daten\Dev\VB\XMftMirror> git diff --stat master tmp-origin-renorm
' _App/ ApplyDeltas_Module.vb        |  5 ++-
' _App/ Create_Module.vb             |  3 +-
' _App/ Delete_Module.vb             |  3 +-
' _App/ FileCopy_Module.vb           | 67 +++++++--------------------------------
' _App/ Main_Module.vb               | 15 +++------
' _App/ MftTreeDiff_Module.vb        | 27 +++-------------
' _App/ ReparsePointCopier_Module.vb |  3 +-
' 7 files changed, 25 insertions(+), 98 deletions(-)
' PS C : \__Daten\Dev\VB\XMftMirror>
' PS C : \__Daten\Dev\VB\XMftMirror> git merge -s ours tmp-origin-renorm -m "Merge tmp-origin-renorm (keep master UTF-8 state)"
' Merge made by the 'ours' strategy.
' PS C : \__Daten\Dev\VB\XMftMirror> git merge -s ours origin/master -m "Merge origin/master with UTF-16LE-BOM text attribute"
' Already up To Date.
' PS C : \__Daten\Dev\VB\XMftMirror> git branch -D tmp-origin-renorm
' Deleted branch tmp-origin-renorm (was 0464945).
' PS C : \__Daten\Dev\VB\XMftMirror> git push origin master
' Enumerating objects :  70, done.
' Counting objects :  100% (67/67), done.
' Delta compression Using up To 16 threads
' Compressing objects :  100% (45/45), done.
' Writing objects :  100% (45/45), 24.56 KiB | 2.73 MiB/s, done.
' Total 45(delta 27), reused 0 (delta 0), pack-reused 0 (from 0)
' remote: Resolving deltas :  100% (27/27), completed with 8 local objects.
' To https://github.com/WalterLederer/XMftMirror.git
'   5ce0020..9dc8a59  master -> master
' PS C : \__Daten\Dev\VB\XMftMirror>


#End Region
