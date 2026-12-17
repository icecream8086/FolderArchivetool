using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FolderArchiver;

/// 目录项（扫描用）：全路径、是否目录、文件长度。
public sealed record FsEntry(string FullName, bool IsDirectory, long Length, DateTime LastWriteTimeUtc);

/// 文件系统端口：Engine 的创建/删除/移动/流/枚举全部走它，Core 不直接碰 System.IO.File/Directory/FileStream。
public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    Stream Create(string path);
    Stream OpenRead(string path);
    Stream OpenWrite(string path);
    Stream Open(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize = 4096);
    bool DeleteFile(string path);
    void MoveFile(string source, string dest, bool overwrite);
    long FileLength(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string contents);
    void WriteAllText(string path, string contents, Encoding encoding);
    void WriteAllLines(string path, IEnumerable<string> lines, Encoding encoding);
    IReadOnlyList<string> EnumerateFiles(string dir, string pattern);
    IReadOnlyList<string> EnumerateFileSystemEntries(string dir);
    IReadOnlyList<string> EnumerateDirectories(string dir, string pattern);
    IReadOnlyList<FsEntry> EnumerateTree(string root, bool ignoreInaccessible);
    DateTime GetLastWriteTime(string dir);
    void DeleteDirectory(string dir, bool recursive);
}
