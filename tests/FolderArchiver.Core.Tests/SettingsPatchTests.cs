using System;
using System.IO;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

public class SettingsPatchTests
{
    [Fact]
    public void PatchLines_OnlyTouchesRequestedSection()
    {
        var lines = new[] { "[log]", "path = \"logs/a.log\"", "level = \"Information\"", "", "[cache]", "path = \"%TEMP%\"" };
        var result = Settings.PatchLines(lines, "log", "path", "\"C:/new.log\"");
        Assert.Equal("path = \"C:/new.log\"", result[1]);
        Assert.Equal("path = \"%TEMP%\"", result[5]);
    }

    [Fact]
    public void PatchLines_InsertsMissingKeyInsideSection_NotAtFileEnd()
    {
        var lines = new[] { "[ui]", "theme = \"dark\"", "", "[s3]", "active = \"x\"" };
        var result = Settings.PatchLines(lines, "ui", "language", "\"zh\"");
        Assert.Equal("language = \"zh\"", result[1]);
        Assert.Equal("theme = \"dark\"", result[2]);
        Assert.Equal("[s3]", result[4]);
    }

    [Fact]
    public void PatchLines_MissingSection_ReturnsOriginal()
    {
        var lines = new[] { "[ui]", "theme = \"dark\"" };
        Assert.Same(lines, Settings.PatchLines(lines, "nope", "x", "1"));
    }
}
