Imports System.IO

Namespace MftRemote

    ' MirrorEndPoint_Module.vb: Parse a source or destination path into a MirrorEndpoint structure.
    ' This is used to determine if the path is local or remote, and to extract the server name, drive letter, and subfolder.

    ' Mit ParseEndpoint zerlegst du sowohl lokale Pfade (C:\__Daten, D:, D:\) als auch administrative UNC-Freigaben
    ' (\\hase\C$\__Daten, \\hase\C$) in ein einheitliches MirrorEndpoint-Struct –
    ' und Main entscheidet dann automatisch zwischen LinearMftParser.ReadMft (lokal) und RemoteAgentRunner.FetchViaTransientService (remote über Named Pipe).

    Friend Module MirrorEndPoint_Module

        Friend Structure MirrorEndpoint_
            Public IsRemote As Boolean
            Public ServerName As String                                                            ' z. B. "hase" bei \\hase\C$\__Daten, sonst ""
            Public DriveLetter As Char                                                             ' z. B. "C"c
            Public SubFolder As String                                                             ' z. B. "__Daten" oder "" bei Laufwerkswurzel
            Public CopyRoot As String                                                              ' z. B. "C:\__Daten" oder "\\hase\C$\__Daten"

            Public ReadOnly Property VolumeKey As String
                Get
                    If IsRemote Then
                        Return $"\\{ServerName}\{DriveLetter}$"
                    End If
                    Return $"\\.\{DriveLetter}:"
                End Get
            End Property
        End Structure

        Friend Function TryParseEndpoint(raw As String, ByRef endpoint As MirrorEndpoint_, ByRef errorMessage As String) As Boolean
            endpoint = Nothing
            errorMessage = Nothing

            If String.IsNullOrWhiteSpace(raw) Then
                errorMessage = "Leerer Pfad übergeben."
                Return False
            End If

            Dim trimmed As String = raw.Trim().Trim(""""c)
            Dim separator As Char() = New Char() {"\"c}

            ' Fall 1: Administrative UNC-Freigabe \\server\X$ oder \\server\X$\unterordner
            If trimmed.StartsWith("\\", StringComparison.Ordinal) Then
                Dim parts As String() = trimmed.Substring(2).Split(separator, StringSplitOptions.RemoveEmptyEntries)

                If parts.Length < 2 OrElse
               parts(1).Length <> 2 OrElse
               Not Char.IsLetter(parts(1)(0)) OrElse
               parts(1)(1) <> "$"c Then
                    errorMessage = $"UNC-Pfad muss eine administrative Laufwerksfreigabe sein (z. B. \\hase\C$\__Daten): '{trimmed}'"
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
                               .CopyRoot = If(String.IsNullOrEmpty(subPath),
                                                  $"\\{server}\{drive}$",
                                                  $"\\{server}\{drive}$\{subPath}")
                           }
                Return True
            End If

            ' Fall 2: Lokales Laufwerk ("D:", "D:\") oder lokaler Ordner ("C:\__Daten")
            Dim normalized As String
            If trimmed.Length = 2 AndAlso Char.IsLetter(trimmed(0)) AndAlso trimmed(1) = ":"c Then
                normalized = Char.ToUpperInvariant(trimmed(0)) & ":\"
            Else
                normalized = Path.GetFullPath(trimmed)
            End If

            Dim root As String = Path.GetPathRoot(normalized)
            If String.IsNullOrEmpty(root) OrElse root.Length < 2 OrElse root(1) <> ":"c Then
                errorMessage = $"Ungültiger lokaler Pfad: '{trimmed}'"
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
