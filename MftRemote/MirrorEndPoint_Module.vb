Imports System.IO

Namespace MftRemote

    ''' <summary>
    ''' Parses local paths (e.g. C:\__Daten, D:, D:\) and administrative UNC shares
    ''' (e.g. \\hase\C$\__Daten, \\hase\C$) into a uniform MirrorEndpoint_ structure so
    ''' callers can choose between local $MFT reads and remote named-pipe scanning.
    ''' </summary>
    Friend Module MirrorEndPoint_Module

        Friend Structure MirrorEndpoint_

            ''' <summary>True when targeting an administrative share on a remote host.</summary>
            Public Property IsUncRemote As Boolean

            ''' <summary>Remote host name (e.g. "hase" for \\hase\C$\__Daten), or empty when local.</summary>
            Public Property ServerName As String

            ''' <summary>Uppercase ASCII drive letter (A-Z) of the target NTFS volume.</summary>
            Public Property DriveLetter As Char

            ''' <summary>Relative subfolder path without leading/trailing backslashes, or empty at volume root.</summary>
            Public Property SubFolder As String

            ''' <summary>Normalized base path used for file copy and delete operations.</summary>
            Public Property CopyRoot As String

            Public Shared ReadOnly Property AdbPrefix As String = "adb:"
            Public Property IsAdb As Boolean
            Public Property AdbSerial As String
            Public Property AdbPosixPath As String

            ''' <summary>
            ''' Unique cache key distinguishing local volumes (\\.\C:) from remote volumes (\\hase\C$).
            ''' </summary>
            Public ReadOnly Property VolumeKey As String
                Get
                    If IsAdb Then
                        Return $"{AdbPrefix}//{AdbSerial}{AdbPosixPath}"
                    ElseIf IsUncRemote Then
                        Return $"\\{ServerName}\{DriveLetter}$"
                    End If

                    Return $"\\.\{DriveLetter}:"
                End Get
            End Property

        End Structure

        ''' <summary>
        ''' Validates and normalizes a raw CLI path argument into a MirrorEndpoint_.
        ''' Returns False with a descriptive errorMessage if the syntax is unsupported.
        ''' </summary>
        Friend Function TryParseEndpoint(
                                         rawInput As String,
                                         ByRef endpoint As MirrorEndpoint_,
                                         ByRef errorMessage As String
                                         ) As Boolean
            endpoint = Nothing
            errorMessage = Nothing

            ' Remove surrounding whitespace and optional enclosing double quotes.
            If String.IsNullOrWhiteSpace(rawInput) Then
                errorMessage = "Endpoint path cannot be empty."
                Return False
            End If

            Dim trimmed As String = rawInput.TrimQuotes
            Dim separator As Char() = New Char() {"\"c}

            If TryParseAdb(rawInput, endpoint, errorMessage, trimmed) Then Return True
            If errorMessage <> "" Then Return False

            If TryParseUnc(endpoint, errorMessage, trimmed, separator) Then Return True
            If errorMessage <> "" Then Return False

            If TryParseLocal(endpoint, errorMessage, trimmed) Then Return True
            If errorMessage <> "" Then Return False

            Return True
        End Function

        Private Function TryParseLocal(
                                       ByRef endpoint As MirrorEndpoint_,
                                       ByRef errorMessage As String,
                                       trimmed As String
                                       ) As Boolean

            ' Case 2: Local drive root ("D:", "D:\") or local folder ("C:\__Daten").
            ' Expand bare drive specs ("D:") to "D:\" so Path.GetFullPath does not treat them
            ' as drive-relative working directories.
            Dim normalized As String
            Try
                If trimmed.Length = 2 AndAlso Char.IsAsciiLetter(trimmed(0)) AndAlso trimmed(1) = ":"c Then
                    normalized = Char.ToUpperInvariant(trimmed(0)) & ":\"
                Else
                    normalized = Path.GetFullPath(trimmed)
                End If
            Catch ex As Exception
                errorMessage = $"Invalid local path '{trimmed}': {ex.Message}"
                Return False
            End Try

            Dim root As String = Path.GetPathRoot(normalized)
            If String.IsNullOrEmpty(root) OrElse
               root.Length < 2 OrElse
               Not Char.IsAsciiLetter(root(0)) OrElse
               root(1) <> ":"c Then
                errorMessage = $"Invalid local path: '{trimmed}'"
                Return False
            End If

            Dim localDrive As Char = Char.ToUpperInvariant(root(0))
            Dim localSub As String = If(
                                        normalized.Length <= root.Length,
                                        String.Empty,
                                        normalized.Substring(root.Length).Trim("\"c))

            endpoint = New MirrorEndpoint_ With
                       {
                           .IsUncRemote = False,
                           .ServerName = String.Empty,
                           .DriveLetter = localDrive,
                           .SubFolder = localSub,
                           .CopyRoot = If(
                                              String.IsNullOrEmpty(localSub),
                                              $"{localDrive}:\",
                                              $"{localDrive}:\{localSub}")
                       }
            Return True
        End Function

        Private Function TryParseUnc(
                                     ByRef endpoint As MirrorEndpoint_,
                                     ByRef errorMessage As String,
                                     trimmed As String,
                                     separator() As Char
                                     ) As Boolean

            ' Case 1: Administrative UNC share (\\server\X$ or \\server\X$\subfolder).
            ' Split directly instead of calling Path.GetFullPath so the trailing "$" share token is preserved.
            If trimmed.StartsWith("\\", StringComparison.Ordinal) Then
                Dim parts As String() = trimmed.Substring(2).Split(separator, StringSplitOptions.RemoveEmptyEntries)

                If parts.Length < 2 OrElse
                   parts(1).Length <> 2 OrElse
                   Not Char.IsAsciiLetter(parts(1)(0)) OrElse
                   parts(1)(1) <> "$"c Then
                    errorMessage = $"UNC path must be an administrative drive share (e.g. \\hase\C$\__Daten): '{trimmed}'"
                    Return False
                End If

                Dim server As String = parts(0)
                Dim drive As Char = Char.ToUpperInvariant(parts(1)(0))
                Dim subPath As String = If(
                                           parts.Length > 2,
                                           String.Join("\", parts, 2, parts.Length - 2),
                                           String.Empty)

                endpoint = New MirrorEndpoint_ With
                           {
                               .IsUncRemote = True,
                               .ServerName = server,
                               .DriveLetter = drive,
                               .SubFolder = subPath,
                               .CopyRoot = If(
                                                  String.IsNullOrEmpty(subPath),
                                                  $"\\{server}\{drive}$",
                                                  $"\\{server}\{drive}$\{subPath}")
                           }
                Return True
            End If

            Return False
        End Function

        Private Function TryParseAdb(
                                     rawInput As String,
                                     ByRef endpoint As MirrorEndpoint_,
                                     ByRef errorMessage As String,
                                     trimmed As String
                                     ) As Boolean

            ' • adb:///sdcard/DCIM/Camera: Drei Slashes ergeben serial = "" (einziges verbundenes Gerät) und posixPath = "/sdcard/DCIM/Camera".
            ' • adb://emulator-5554/storage/emulated/0/Books: Zwei Slashes ergeben serial = "emulator-5554" und posixPath = "/storage/emulated/0/Books".
            ' • Eindeutiger VolumeKey: Falls VolumeKey eine berechnete Property auf MirrorEndpoint_ ist, gib bei IsAdb = True einfach
            ' $"adb://{AdbSerial}{AdbPosixPath}" zurück – dann kollidieren weder zwei verschiedene Android-Geräte noch zwei verschiedene
            ' Ordner auf demselben Gerät im _byVolume-Dictionary von MftBatchReader_Module.
            '
            If trimmed.StartsWith(MirrorEndpoint_.AdbPrefix, StringComparison.OrdinalIgnoreCase) Then
                ' Tolerate both "adb://serial/path" and accidentally collapsed "adb:/serial/path".
                Dim afterScheme As String = trimmed.Substring("adb:".Length).Replace("\"c, "/"c)
                Dim hasTripleSlash As Boolean = afterScheme.StartsWith("///", StringComparison.Ordinal)
                Dim rest As String = afterScheme.TrimStart("/"c)

                Dim serial As String
                Dim cleanRel As String
                If hasTripleSlash Then
                    serial = String.Empty
                    cleanRel = rest.Trim("/"c)
                Else
                    Dim slashIdx As Integer = rest.IndexOf("/"c)
                    If slashIdx < 0 Then
                        errorMessage = $"Invalid ADB endpoint '{rawInput}'. Expected 'adb://[serial]/path'."
                        Return False
                    End If
                    serial = rest.Substring(0, slashIdx).Trim()
                    cleanRel = rest.Substring(slashIdx + 1).Trim("/"c)
                End If

                While cleanRel.Contains("//", StringComparison.Ordinal)
                    cleanRel = cleanRel.Replace("//", "/", StringComparison.Ordinal)
                End While

                If String.IsNullOrEmpty(cleanRel) Then
                    errorMessage = $"Invalid ADB endpoint '{rawInput}': remote path after device serial is empty."
                    Return False
                End If

                Dim posixPath As String = "/" & cleanRel
                Dim displayRoot As String = $"adb://{serial}{posixPath}"

                endpoint = New MirrorEndpoint_ With
                           {
                               .IsUncRemote = False,
                               .IsAdb = True,
                               .AdbSerial = serial,
                               .AdbPosixPath = posixPath,
                               .ServerName = serial,
                               .DriveLetter = ControlChars.NullChar,
                               .SubFolder = cleanRel.Replace("/"c, "\"c),
                               .CopyRoot = displayRoot
                           }
                Return True
            End If

            Return False
        End Function

    End Module

End Namespace
