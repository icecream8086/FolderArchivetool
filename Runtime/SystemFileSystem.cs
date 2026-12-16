using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FolderArchiver;

/// 真实磁盘文件系统适配器（System.IO 只在 Runtime 出现）。
public sealed class SystemFileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public Stream Create(string path) => File.Create(path);
    public Stream OpenRead(string path) => File.OpenRead(path);
    public Stream OpenWrite(string path) => new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
    public Stream Open(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize = 4096) => new FileStream(path, mode, access, share, bufferSize);
    public bool DeleteFile(string path) { var existed = File.Exists(path); File.Delete(path); return existed; }
    public void MoveFile(string source, string dest, bool overwrite) => File.Move(source, dest, overwrite);
    public long FileLength(string path) => new FileInfo(path).Length;
    public string ReadAllText(string path) => File.ReadAllText(path);
    public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);
    public void WriteAllText(string path, string contents, Encoding encoding) => File.WriteAllText(path, contents, encoding);
    public void WriteAllLines(string path, IEnumerable<string> lines, Encoding encoding) => File.WriteAllLines(path, lines, encoding);
    public IReadOnlyList<string> EnumerateFiles(string dir, string pattern) => Directory.EnumerateFiles(dir, pattern).ToList();
    public IReadOnlyList<string> EnumerateFileSystemEntries(string dir) => Directory.EnumerateFileSystemEntries(dir).ToList();
    public IReadOnlyList<string> EnumerateDirectories(string dir, string pattern) => Directory.EnumerateDirectories(dir, pattern).ToList();
    public IReadOnlyList<FsEntry> EnumerateTree(string root, bool ignoreInaccessible)
    {
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = ignoreInaccessible, AttributesToSkip = 0 };
        return new DirectoryInfo(root).EnumerateFileSystemInfos("*", opt)
            .Select(i => new FsEntry(i.FullName, i is DirectoryInfo, i is FileInfo fi ? fi.Length : 0, i.LastWriteTimeUtc)).ToList();
    }
    public DateTime GetLastWriteTime(string dir) => Directory.GetLastWriteTime(dir);
    public void DeleteDirectory(string dir, bool recursive) => Directory.Delete(dir, recursive);
}
