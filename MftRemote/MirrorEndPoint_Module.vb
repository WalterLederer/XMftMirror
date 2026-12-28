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
            Public IsRemote As Boolean

            ''' <summary>Remote host name (e.g. "hase" for \\hase\C$\__Daten), or empty when local.</summary>
            Public ServerName As String

            ''' <summary>Uppercase ASCII drive letter (A-Z) of the target NTFS volume.</summary>
            Public DriveLetter As Char

            ''' <summary>Relative subfolder path without leading/trailing backslashes, or empty at volume root.</summary>
            Public SubFolder As String

            ''' <summary>Normalized base path used for file copy and delete operations.</summary>
            Public CopyRoot As String

            ''' <summary>
            ''' Unique cache key distinguishing local volumes (\\.\C:) from remote volumes (\\hase\C$).
            ''' </summary>
            Public ReadOnly Property VolumeKey As String
                Get
                    If IsRemote Then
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
        Friend Function TryParseEndpoint(raw As String, ByRef endpoint As MirrorEndpoint_, ByRef errorMessage As String) As Boolean
            endpoint = Nothing
            errorMessage = Nothing

            If String.IsNullOrWhiteSpace(raw) Then
                errorMessage = "Empty path argument."
                Return False
            End If

            ' Remove surrounding whitespace and optional enclosing double quotes.
            Dim trimmed As String = raw.Trim().Trim(""""c)
            If String.IsNullOrWhiteSpace(trimmed) Then
                errorMessage = "Empty path argument."
                Return False
            End If

            Dim separator As Char() = New Char() {"\"c}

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
                               .IsRemote = True,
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
                           .IsRemote = False,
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

    End Module

End Namespace
