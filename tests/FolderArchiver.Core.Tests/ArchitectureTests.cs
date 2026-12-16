using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace FolderArchiver.Tests;

/// 架构边界守卫（相当于 headers_check）：Core 不得反向依赖驱动和 CLI 适配器。
/// 工程引用由编译器强制；这里再钉住包引用与源码 using，CI 跑 Core.Tests 就会阻断回退。
public class ArchitectureTests
{
    static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Core", "FolderArchiver.Core.csproj"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    static string[] Packages(string rel)
    {
        var doc = XDocument.Load(Path.Combine(Root(), rel));
        return doc.Descendants("PackageReference").Select(e => (string)e.Attribute("Include")!).ToArray();
    }

    static string[] Refs(string rel)
    {
        var doc = XDocument.Load(Path.Combine(Root(), rel));
        return doc.Descendants("ProjectReference").Select(e => ((string)e.Attribute("Include")!).Replace('\\', '/')).ToArray();
    }

    static string[] CoreSources()
        => Directory.EnumerateFiles(Path.Combine(Root(), "Core"), "*.cs", SearchOption.AllDirectories)
            .Where(f => { var n = f.Replace('\\', '/'); return !n.Contains("/obj/") && !n.Contains("/bin/"); })
            .ToArray();

    [Fact]
    public void Core_HasNoDriverOrCliPackages()
    {
        var pkgs = Packages("Core/FolderArchiver.Core.csproj");
        Assert.DoesNotContain(pkgs, p => p.Contains("OpenDAL") || p.Contains("AWSSDK") || p.Contains("System.CommandLine")
            || p.Contains("Serilog") || p.Contains("Tomlyn") || p.Contains("DotNetEnv"));
    }

    [Fact]
    public void Core_Source_HasNoDriverOrCliUsings()
    {
        var pat = new Regex(@"^\s*using\s+(OpenDAL|Amazon|System\.CommandLine|Serilog|Tomlyn|DotNetEnv|System\.Diagnostics)\b");
        var bad = CoreSources().Where(f => File.ReadLines(f).Any(l => pat.IsMatch(l)))
            .Select(f => Path.GetRelativePath(Root(), f)).ToArray();
        Assert.Empty(bad);
    }

    [Fact]
    public void Core_HasNoProjectReferences()
    {
        Assert.Empty(Refs("Core/FolderArchiver.Core.csproj"));
    }

    [Fact]
    public void Storage_DependsOnlyOnCore_AndOwnsBothDrivers()
    {
        var refs = Refs("Storage/FolderArchiver.Storage.csproj");
        Assert.Single(refs);
        Assert.EndsWith("FolderArchiver.Core.csproj", refs[0]);
        var pkgs = Packages("Storage/FolderArchiver.Storage.csproj");
        Assert.Contains(pkgs, p => p.StartsWith("Apache.OpenDAL"));
        Assert.Contains(pkgs, p => p.StartsWith("AWSSDK.S3"));
    }

    [Fact]
    public void Runtime_DependsOnlyOnCore_AndOwnsConfigLogBench()
    {
        var refs = Refs("Runtime/FolderArchiver.Runtime.csproj");
        Assert.Single(refs);
        Assert.EndsWith("FolderArchiver.Core.csproj", refs[0]);
        var pkgs = Packages("Runtime/FolderArchiver.Runtime.csproj");
        Assert.Contains(pkgs, p => p.StartsWith("Serilog"));
        Assert.Contains(pkgs, p => p.StartsWith("Tomlyn"));
        Assert.Contains(pkgs, p => p.StartsWith("DotNetEnv"));
    }

    [Fact]
    public void EntryAdapters_ComposeCoreAndStorage_ButNotEachOther()
    {
        foreach (var rel in new[] { "Gui/FolderArchiver.Gui.csproj", "Cli/FolderArchiver.Cli.csproj" })
        {
            var refs = Refs(rel);
            Assert.Contains(refs, r => r.EndsWith("FolderArchiver.Core.csproj"));
            Assert.Contains(refs, r => r.EndsWith("FolderArchiver.Storage.csproj"));
            Assert.Contains(refs, r => r.EndsWith("FolderArchiver.Runtime.csproj"));
            Assert.DoesNotContain(refs, r => r.Contains("Gui") || r.Contains("Cli"));
        }
        Assert.Contains(Refs("Gui/FolderArchiver.Gui.csproj"), r => r.EndsWith("FolderArchiver.Presentation.csproj"));
        Assert.DoesNotContain(Refs("Cli/FolderArchiver.Cli.csproj"), r => r.EndsWith("FolderArchiver.Presentation.csproj"));
        Assert.Contains(Packages("Cli/FolderArchiver.Cli.csproj"), p => p == "System.CommandLine");
    }

    [Fact]
    public void Presentation_DependsOnlyOnCore()
    {
        var refs = Refs("Presentation/FolderArchiver.Presentation.csproj");
        Assert.Single(refs);
        Assert.EndsWith("FolderArchiver.Core.csproj", refs[0]);
        Assert.Empty(Packages("Presentation/FolderArchiver.Presentation.csproj"));
    }

    [Fact]
    public void CliAdapter_DoesNotLiveInCore()
    {
        Assert.False(File.Exists(Path.Combine(Root(), "Core", "Cli.cs")));
        Assert.False(Directory.Exists(Path.Combine(Root(), "Core", "Cli")));
    }

    [Fact]
    public void RuntimeInfrastructure_Files_DoNotLiveInCore()
    {
        Assert.False(File.Exists(Path.Combine(Root(), "Core", "Config", "Settings.cs")));
        Assert.False(File.Exists(Path.Combine(Root(), "Core", "Config", "AppLog.cs")));
        Assert.False(File.Exists(Path.Combine(Root(), "Core", "Scheduler", "Bench.cs")));
        Assert.False(File.Exists(Path.Combine(Root(), "Core", "Scheduler", "Bench.Probe.cs")));
    }

    [Fact]
    public void Core_Source_UsesExecutorAndReporterPorts()
    {
        var pat = new Regex(@"\bnew\s+Thread\s*\(|\bTask\.Run\s*\(|\bThread\.Sleep\s*\(|\bIProgress<JobState>|\bAppLog\.");
        var bad = CoreSources().Where(f => File.ReadLines(f).Any(l => pat.IsMatch(l)))
            .Select(f => Path.GetRelativePath(Root(), f)).ToArray();
        Assert.Empty(bad);
    }

    [Fact]
    public void RuntimeAppLog_HasNoStaticUiHooks()
    {
        var appLog = File.ReadAllText(Path.Combine(Root(), "Runtime", "AppLog.cs"));
        Assert.DoesNotContain("EchoUiToConsole", appLog);
        Assert.DoesNotContain("public static Action<string>", appLog);
        Assert.DoesNotContain("public static void UiLine", appLog);
        foreach (var dir in new[] { "Core", "Gui", "Cli", "Storage", "Presentation" })
        {
            var files = Directory.EnumerateFiles(Path.Combine(Root(), dir), "*.cs", SearchOption.AllDirectories)
                .Where(f => { var n = f.Replace('\\', '/'); return !n.Contains("/obj/") && !n.Contains("/bin/") && !n.Contains("/publish/"); });
            foreach (var f in files)
            {
                var text = File.ReadAllText(f);
                Assert.DoesNotContain("AppLog.Ui", text);
                Assert.DoesNotContain("AppLog.EchoUiToConsole", text);
            }
        }
    }

    [Fact]
    public void Engine_FileOperations_GoThroughIFileSystem()
    {
        var pat = new Regex(@"\bFile\.(Exists|Open|Create|Read|Write|Delete|Move|Copy)\b|\bDirectory\.(Exists|Create|Delete|Enumerate|Get)\b|\bnew\s+(FileStream|FileInfo|DirectoryInfo)\b");
        var engineSources = Directory.EnumerateFiles(Path.Combine(Root(), "Core", "Engine"), "Engine*.cs", SearchOption.TopDirectoryOnly)
            .Where(f => { var n = Path.GetFileName(f); return n == "Engine.cs" || n.StartsWith("Engine."); });
        var bad = engineSources.SelectMany(f => File.ReadLines(f)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && pat.IsMatch(l))
                .Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToArray();
        Assert.Empty(bad);
    }

    [Fact]
    public void Core_Source_UsesIFileSystem()
    {
        var pat = new Regex(@"\bFile\.(Exists|Open|Create|Read|Write|Delete|Move|Copy)\b|\bDirectory\.(Exists|Create|Delete|Enumerate|Get)\b|\bnew\s+(FileStream|FileInfo|DirectoryInfo)\b");
        var bad = CoreSources().SelectMany(f => File.ReadLines(f)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && pat.IsMatch(l))
                .Select(l => Path.GetRelativePath(Root(), f) + ": " + l.Trim())).ToArray();
        Assert.Empty(bad);
    }
}
