Imports System.IO
Imports System.Runtime.InteropServices

Namespace MftRemote

    ''' <summary>
    ''' Checks whether an existing administrative/custom share named "XMftMirror" already
    ''' hosts the agent executable on the remote PC, or copies the full application folder
    ''' (including runtimes and companion JSON/DLL files) into ADMIN$\Temp\XMftMirror.
    ''' </summary>
    Friend Module PrepareRemoteExe_Module

        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
        Private Structure SHARE_INFO_2_
            Public shi2_netname As String
            Public shi2_type As UInteger
            Public shi2_remark As String
            Public shi2_permissions As UInteger
            Public shi2_max_uses As Integer
            Public shi2_current_uses As Integer
            Public shi2_path As String
            Public shi2_passwd As String
        End Structure

        <DllImport("netapi32.dll", CharSet:=CharSet.Unicode)>
        Private Function NetShareGetInfo(
                                         servername As String,
                                         netname As String,
                                         level As Integer,
                                         ByRef bufptr As IntPtr
                                         ) As Integer
        End Function

        <DllImport("netapi32.dll")>
        Private Function NetApiBufferFree(buffer As IntPtr) As Integer
        End Function

        Private Function TryResolveShareExe(
                                            host As String,
                                            shareName As String,
                                            exeFileName As String,
                                            ByRef localExeOnRemote As String
                                            ) As Boolean
            localExeOnRemote = Nothing
            If Not File.Exists($"\\{host}\{shareName}\{exeFileName}") Then
                Return False
            End If

            Dim bufPtr As IntPtr = IntPtr.Zero
            If NetShareGetInfo($"\\{host}", shareName, 2, bufPtr) <> 0 OrElse bufPtr = IntPtr.Zero Then
                Return False
            End If

            Try
                Dim info = Marshal.PtrToStructure(Of SHARE_INFO_2_)(bufPtr)
                If String.IsNullOrWhiteSpace(info.shi2_path) Then
                    Return False
                End If

                localExeOnRemote = Path.Combine(info.shi2_path.TrimEnd("\"c), exeFileName)
                Return True

            Finally
                Dim ret = NetApiBufferFree(bufPtr)
            End Try
        End Function

        Private Sub CopyDirectoryRecursive(srcDir As String, dstDir As String)
            Directory.CreateDirectory(dstDir)

            For Each subDir In Directory.EnumerateDirectories(srcDir, "*", SearchOption.AllDirectories)
                Dim rel As String = Path.GetRelativePath(srcDir, subDir)
                Directory.CreateDirectory(Path.Combine(dstDir, rel))
            Next subDir

            For Each srcFile In Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories)
                Dim rel As String = Path.GetRelativePath(srcDir, srcFile)
                File.Copy(srcFile, Path.Combine(dstDir, rel), overwrite:=True)
            Next srcFile
        End Sub

        ''' <summary>
        ''' Prepares the agent binary on host and outputs the lpBinaryPathName command line
        ''' for CreateServiceW. Returns True when running from an existing permanent share
        ''' (caller must NOT delete the folder on cleanup), or False when copied to temp.
        ''' </summary>
        Friend Function PrepareRemoteExe(
                                         host As String,
                                         localExe As String,
                                         ByRef remoteUncTempDir As String,
                                         ByRef remoteLocalCmd As String
                                         ) As Boolean

            Dim shareName As String = Path.GetFileNameWithoutExtension(PublicVars.App)
            Dim exeFilename As String = Path.GetFileName(localExe)
            Dim localExeOnRemote As String = Nothing

            If TryResolveShareExe(host, shareName, exeFilename, localExeOnRemote) Then
                remoteUncTempDir = Nothing
                remoteLocalCmd = $"""{localExeOnRemote}"" /agent {PublicVars.AgentRunId}"
                PublicVars.RemoteModeAgentStatus = $"Using existing share '\\{host}\{shareName}' with agent executable '{localExeOnRemote}'."
                Return True
            End If

            remoteUncTempDir = $"\\{host}\ADMIN$\Temp\{shareName}"

            Dim adminPtr As IntPtr = IntPtr.Zero
            If NetShareGetInfo($"\\{host}", "ADMIN$", 2, adminPtr) <> 0 OrElse adminPtr = IntPtr.Zero Then
                Throw New InvalidOperationException($"Failed to query ADMIN$ share path on '\\{host}'.")
            End If

            Dim adminDir As String
            Try
                Dim adminInfo = Marshal.PtrToStructure(Of SHARE_INFO_2_)(adminPtr)
                If String.IsNullOrWhiteSpace(adminInfo.shi2_path) Then
                    Throw New InvalidOperationException($"ADMIN$ share on '\\{host}' returned an empty path.")
                End If
                adminDir = adminInfo.shi2_path.TrimEnd("\"c)
            Finally
                Dim ret = NetApiBufferFree(adminPtr)
            End Try

            remoteLocalCmd = $"""{Path.Combine(adminDir, "Temp", shareName, exeFilename)}"" /agent {PublicVars.AgentRunId}"

            Dim srcDir As String = Path.GetDirectoryName(localExe)
            If String.IsNullOrEmpty(srcDir) Then
                Throw New InvalidOperationException($"Unable to determine source folder for '{localExe}'.")
            End If

            CopyDirectoryRecursive(srcDir, remoteUncTempDir)
            PublicVars.RemoteModeAgentStatus = $"Copied application folder to temporary location on remote host: {remoteUncTempDir}"

            Return False
        End Function

    End Module

End Namespace
