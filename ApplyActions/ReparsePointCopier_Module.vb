Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.InteropServices
Imports Microsoft.Win32.SafeHandles

Namespace ApplyActions

    Public Module ReparsePointCopier_Module

        Private Const GENERIC_READ As UInteger = &H80000000UI
        Private Const GENERIC_WRITE As UInteger = &H40000000UI
        Private Const FILE_SHARE_READ As UInteger = &H1UI
        Private Const FILE_SHARE_WRITE As UInteger = &H2UI
        Private Const FILE_SHARE_DELETE As UInteger = &H4UI
        Private Const OPEN_EXISTING As UInteger = 3UI

        Private Const FILE_FLAG_BACKUP_SEMANTICS As UInteger = &H2000000UI
        Private Const FILE_FLAG_OPEN_REPARSE_POINT As UInteger = &H200000UI

        Private Const FSCTL_SET_REPARSE_POINT As UInteger = &H900A4UI
        Private Const FSCTL_GET_REPARSE_POINT As UInteger = &H900A8UI
        Private Const MAXIMUM_REPARSE_DATA_BUFFER_SIZE As Integer = 16 * 1024

        <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
        Private Function CreateFile(
                                    lpFileName As String,
                                    dwDesiredAccess As UInteger,
                                    dwShareMode As UInteger,
                                    lpSecurityAttributes As IntPtr,
                                    dwCreationDisposition As UInteger,
                                    dwFlagsAndAttributes As UInteger,
                                    hTemplateFile As IntPtr) As SafeFileHandle
        End Function

        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Function DeviceIoControl(
                                         hDevice As SafeFileHandle,
                                         dwIoControlCode As UInteger,
                                         lpInBuffer As Byte(),
                                         nInBufferSize As Integer,
                                         lpOutBuffer As Byte(),
                                         nOutBufferSize As Integer,
                                         ByRef lpBytesReturned As UInteger,
                                         lpOverlapped As IntPtr) As Boolean
        End Function

        Public Sub ApplyReparsePointCopy(srcRoot As String, dstRoot As String, deltas As List(Of MftDecode.TreeDeltaItem_))
            ' 5. Optionale Junctions und Symlinks übertragen
            For Each item In deltas
                If item.Action = MftDecode.ETreeDeltaAction.CopyReparse Then
                    Dim srcPath As String = EnsureExtendedPath(Path.Combine(srcRoot, item.RelativePath))
                    Dim dstPath As String = EnsureExtendedPath(Path.Combine(dstRoot, item.RelativePath))

                    Try
                        Dim parentDir As String = Path.GetDirectoryName(dstPath)
                        If Not String.IsNullOrEmpty(parentDir) Then
                            If Not PublicVars.UseDryRun Then
                                Directory.CreateDirectory(parentDir)
                            End If
                        End If

                        Dim srcTs As Date? = If(
                                                item.LastWriteUtcTicks > 0L,
                                                New Date(item.LastWriteUtcTicks, DateTimeKind.Utc),
                                                CType(Nothing, Date?))

                        Dim dstTs As Date? = Nothing
                        Dim dstSize As Long? = Nothing
                        If File.Exists(dstPath) OrElse Directory.Exists(dstPath) Then
                            dstTs = If(
                                       item.IsDirectory,
                                       Directory.GetLastWriteTimeUtc(dstPath),
                                       File.GetLastWriteTimeUtc(dstPath))
                            dstSize = 0L
                        End If

                        If WriteAction(item.Action, item.RelativePath, srcTs, size:=0L, dstTs, dstSize) Then
                            ReparsePointCopier_Module.CopyReparsePoint(srcPath, dstPath, isDir:=item.IsDirectory)
                        End If

                    Catch ex As Exception
                        WriteError(item.Action, item.RelativePath, ex)
                    End Try
                End If
            Next item
        End Sub


        ''' <summary>
        ''' Kopiert eine NTFS-Junction oder einen Datei-/Verzeichnis-Symlink inklusive Originalziel.
        ''' </summary>
        Private Sub CopyReparsePoint(
                                     srcPath As String,
                                     dstPath As String,
                                     isDir As Boolean
                                     )
            ' Dim srcAttrs As FileAttributes = File.GetAttributes(srcPath)
            ' Dim isDir As Boolean = (srcAttrs And FileAttributes.Directory) <> 0

            Dim reparseBuffer(MAXIMUM_REPARSE_DATA_BUFFER_SIZE - 1) As Byte
            Dim bytesReturned As UInteger = 0UI
            Dim openFlags As UInteger = FILE_FLAG_BACKUP_SEMANTICS Or FILE_FLAG_OPEN_REPARSE_POINT

            Using srcHandle As SafeFileHandle = CreateFile(
                                                           srcPath,
                                                           GENERIC_READ,
                                                           FILE_SHARE_READ Or FILE_SHARE_WRITE Or FILE_SHARE_DELETE,
                                                           IntPtr.Zero,
                                                           OPEN_EXISTING,
                                                           openFlags,
                                                           IntPtr.Zero)

                If srcHandle.IsInvalid Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"Reparse Point open failed: '{srcPath}'")
                End If

                If Not DeviceIoControl(
                                       srcHandle,
                                       FSCTL_GET_REPARSE_POINT,
                                       Nothing,
                                       0,
                                       reparseBuffer,
                                       reparseBuffer.Length,
                                       bytesReturned,
                                       IntPtr.Zero) Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_GET_REPARSE_POINT failed: '{srcPath}'")
                End If
            End Using

            ' Passenden Ziel-Container (leerer Ordner oder leere Datei) anlegen
            If isDir Then
                Directory.CreateDirectory(dstPath)
            Else
                Using fs = File.Create(dstPath)
                End Using
            End If

            Using dstHandle As SafeFileHandle = CreateFile(
                                                           dstPath,
                                                           GENERIC_WRITE,
                                                           FILE_SHARE_READ Or FILE_SHARE_WRITE Or FILE_SHARE_DELETE,
                                                           IntPtr.Zero,
                                                           OPEN_EXISTING,
                                                           openFlags,
                                                           IntPtr.Zero)

                If dstHandle.IsInvalid Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"Destination for Reparse Point open failed: '{dstPath}'")
                End If

                Dim dummy As UInteger = 0UI
                If Not DeviceIoControl(
                                       dstHandle,
                                       FSCTL_SET_REPARSE_POINT,
                                       reparseBuffer,
                                       CInt(bytesReturned),
                                       Nothing,
                                       0,
                                       dummy,
                                       IntPtr.Zero) Then
                    Throw New Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_SET_REPARSE_POINT failed: '{dstPath}'")
                End If
            End Using
        End Sub

    End Module

End Namespace
