Imports System.Runtime.CompilerServices
Imports System.Security.Principal

Friend Module Util_Module

    ''' <summary>
    ''' Normalizes bare drive letters ("C", "C:") and local paths to a consistent form
    ''' while preserving root backslashes ("D:\").
    ''' </summary>
    Public Function NormalizeDriveOrPath(raw As String) As String
        Dim trimmed As String = raw.Trim()

        If trimmed.Length = 1 AndAlso Char.IsAsciiLetter(trimmed(0)) Then
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        If trimmed.Length = 2 AndAlso Char.IsAsciiLetter(trimmed(0)) AndAlso trimmed(1) = ":"c Then
            Return Char.ToUpperInvariant(trimmed(0)) & ":\"
        End If

        If trimmed.StartsWith("\\", StringComparison.Ordinal) Then
            Return trimmed.TrimEnd("\"c)
        End If

        Dim full As String = IO.Path.GetFullPath(trimmed)
        Dim root As String = IO.Path.GetPathRoot(full)
        If String.Equals(full, root, StringComparison.OrdinalIgnoreCase) Then
            Return root
        End If

        Return full.TrimEnd("\"c)
    End Function

    Public Function GetSubDirectory(s As String) As String
        Dim sRoot As String = IO.Path.GetPathRoot(s)
        If String.IsNullOrEmpty(sRoot) OrElse s.Length <= sRoot.Length Then
            Return String.Empty
        End If
        Return s.Substring(sRoot.Length).Trim("\"c)
    End Function

    ''' <summary>
    ''' Returns True when the current process token belongs to the local Administrators group
    ''' (elevated under UAC or running as LocalSystem).
    ''' </summary>
    Public Function IsRunningAsAdministrator() As Boolean
        Using identity As WindowsIdentity = WindowsIdentity.GetCurrent()
            Dim principal As New WindowsPrincipal(identity)
            Return principal.IsInRole(WindowsBuiltInRole.Administrator)
        End Using
    End Function

    Private Function Enclose(
                             leftDelim As String,
                             source As String,
                             rightDelim As String,
                             Optional withBlank As Boolean = False
                             ) As String
        Dim s = ""
        ' If Not source.Begins(left) Then
        s += leftDelim
        ' End If
        If withBlank Then
            s += " "
        End If
        If s <> "" Then
            s += source
        End If
        If withBlank Then
            s += " "
        End If
        ' If Not source.Ends(right) Then
        s += rightDelim
        ' End If

        Return s
    End Function

    <Extension>
    Public Function Quote(
                          source As String,
                          Optional withBlank As Boolean = False
                          ) As String

        Return Enclose("""", source, """", withBlank)
    End Function

    <Extension>
    Public Function TrimQuotes(
                               source As String
                               ) As String

        Return source.Trim().Trim(""""c)
    End Function

    Friend Function JoinPathSegments(pathSegments As List(Of String)) As String
        Return String.Join("\", pathSegments)
    End Function

End Module
