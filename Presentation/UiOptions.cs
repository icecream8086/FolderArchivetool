using System;

namespace FolderArchiver;

/// 交互层选项 ↔ 引擎值的纯映射（ViewModel 层，可单测）。
public static class UiOptions
{
    public static string[] LevelTexts() => new[] { I18n.T("lvl.auto"), I18n.T("lvl.1"), I18n.T("lvl.3"), I18n.T("lvl.9"), I18n.T("lvl.15"), I18n.T("lvl.19") };
    public static int Level(int index) => index switch { 0 => -1, 1 => 1, 2 => 3, 3 => 9, 4 => 15, _ => 19 };

    public static string[] PackTexts() => new[] { I18n.T("pack.single"), I18n.T("pack.fair"), I18n.T("pack.auto") };
    public static int PackIndex(string? v) => v switch { "fair" => 1, "auto" => 2, _ => 0 };
    public static string PackValue(int idx) => idx switch { 1 => "fair", 2 => "auto", _ => "single" };

    public static string[] ExtractTexts() => new[] { I18n.T("ex.single"), I18n.T("ex.parallel"), I18n.T("ex.auto") };
    public static int ExtractIndex(string? v) => v switch { "single" => 0, "parallel" => 1, _ => 2 };
    public static string ExtractValue(int idx) => idx switch { 0 => "single", 1 => "parallel", _ => "auto" };

    public static string MfValue(int idx) => idx switch { 1 => "json", 2 => "both", _ => "txt" };
    public static int MfIndex(string? v) => v switch { "json" => 1, "both" => 2, _ => 0 };
    public static string[] MfTexts() => new[] { I18n.T("mf.txt"), I18n.T("mf.json"), I18n.T("mf.both") };
}
