using System.Text.RegularExpressions;
using Ampersand.Mozart.WEB.Models;

namespace Ampersand.Mozart.WEB.Services;

/// <summary>
/// Reads what a Unity project says about itself, without starting the editor.
/// </summary>
public static class UnityProjectReader
{
    private const string TestMethod = "BuildTesters";
    private const string StoreMethod = "BuildBundle";

    public static bool IsUnityProject(string folder) => File.Exists(VersionFile(folder)) && File.Exists(SettingsFile(folder));

    public static string? ReadEditorVersion(string folder) => Find(VersionFile(folder), @"^m_EditorVersion:\s*(\S+)");

    /// <summary>Android package, e.g. com.ampersand.gigadumpling.</summary>
    public static string? ReadPackage(string folder) =>
        Find(SettingsFile(folder), @"^  applicationIdentifier:[ \t]*\r?\n(?:    .*\r?\n)*?    Android:\s*(\S+)");

    public static int? ReadVersionCode(string folder) =>
        int.TryParse(Find(SettingsFile(folder), @"^  AndroidBundleVersionCode:\s*(\d+)"), out var code) ? code : null;

    /// <summary>Version with the number Google Play counts by, e.g. "1.0.0 (4)".</summary>
    public static string? ReadVersion(string folder)
    {
        var version = Find(SettingsFile(folder), @"^  bundleVersion:\s*(\S+)");
        return version is null ? null : $"{version} ({ReadVersionCode(folder)})";
    }

    public static string? DefaultUnityPath(string folder)
    {
        var version = ReadEditorVersion(folder);
        return version is null
            ? null
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor", version, "Editor", "Unity.exe");
    }

    /// <summary>The editor keeps this file locked while the project is open. A crash leaves it behind, but unlocked.</summary>
    public static bool IsOpenInEditor(string folder)
    {
        var file = Path.Combine(folder, "Temp", "UnityLockfile");
        if (!File.Exists(file))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Fills the settings of a new game from its editor builder: the methods BuildTesters and BuildBundle and the files they make.
    /// </summary>
    public static CicdProject Detect(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!IsUnityProject(folder))
        {
            throw new InvalidOperationException($"Это не папка проекта Unity (нет ProjectSettings): {folder}");
        }

        var settings = new UnityGameSettings();
        var builder = Directory
            .EnumerateFiles(Path.Combine(folder, "Assets"), "*.cs", SearchOption.AllDirectories)
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}Editor{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText)
            .FirstOrDefault(t => t.Contains($"void {TestMethod}(", StringComparison.Ordinal) && t.Contains($"void {StoreMethod}(", StringComparison.Ordinal));
        if (builder is not null)
        {
            var space = Regex.Match(builder, @"^namespace\s+([\w.]+)", RegexOptions.Multiline).Groups[1].Value;
            var type = Regex.Match(builder, @"^\s*(?:public |internal )?static class (\w+)", RegexOptions.Multiline).Groups[1].Value;
            var owner = space.Length == 0 ? type : $"{space}.{type}";
            settings.TestBuildMethod = $"{owner}.{TestMethod}";
            settings.StoreBuildMethod = $"{owner}.{StoreMethod}";
            settings.TestOutput = OutputOf(builder, TestMethod);
            settings.StoreOutput = OutputOf(builder, StoreMethod);
        }

        var package = ReadPackage(folder);
        var name = package?.Split('.')[^1];
        var key = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android-keys", $"{name}-play-upload.json");
        settings.KeyPath = name is not null && File.Exists(key) ? key : null;
        settings.RestoreOnCancel =
        [
            "ProjectSettings/ProjectSettings.asset",
            .. Directory.EnumerateDirectories(Path.Combine(folder, "Assets"))
                .Select(d => Path.Combine(d, "Config", "Ads.asset"))
                .Where(File.Exists)
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')),
        ];

        return new CicdProject
        {
            Name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)),
            Type = ProjectType.UnityGame,
            ProjectPath = folder,
            Unity = settings,
        };
    }

    private static string OutputOf(string source, string method) =>
        Regex.Match(source, $@"void {method}\(\)[^;]*?""([^""]+\.aab)""").Groups[1].Value;

    private static string VersionFile(string folder) => Path.Combine(folder, "ProjectSettings", "ProjectVersion.txt");

    private static string SettingsFile(string folder) => Path.Combine(folder, "ProjectSettings", "ProjectSettings.asset");

    private static string? Find(string file, string pattern)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var match = Regex.Match(File.ReadAllText(file), pattern, RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value : null;
    }
}
