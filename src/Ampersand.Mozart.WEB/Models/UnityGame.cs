using System.Text.Json.Serialization;

namespace Ampersand.Mozart.WEB.Models;

[JsonConverter(typeof(JsonStringEnumConverter<ProjectType>))]
public enum ProjectType
{
    Dotnet,
    UnityGame,
}

/// <summary>Where a finished Unity build goes.</summary>
public enum UnityReleaseTarget
{
    /// <summary>Test build, Google Play validates the upload and nothing is saved there.</summary>
    Check,

    /// <summary>Sample ads, internal testers get it at once.</summary>
    Testers,

    /// <summary>Real ads, the library and then the public release.</summary>
    Store,
}

/// <summary>
/// How a Unity game is built and uploaded. Relative paths resolve against the project folder.
/// </summary>
public sealed class UnityGameSettings
{
    /// <summary>Unity.exe. Empty = the editor version the project was saved with.</summary>
    public string? UnityPath { get; set; }

    public string TestBuildMethod { get; set; } = string.Empty;

    public string TestOutput { get; set; } = string.Empty;

    public string StoreBuildMethod { get; set; } = string.Empty;

    public string StoreOutput { get; set; } = string.Empty;

    public string UploadScript { get; set; } = "Tools/loc/publish.py";

    /// <summary>Service account key. Only the path is kept, the content is never read by the panel.</summary>
    public string? KeyPath { get; set; }

    /// <summary>The owner gave this key the right to release to everyone. Off = the release is made by hand in Play Console.</summary>
    public bool KeyMayRelease { get; set; }

    /// <summary>Production page of the game in Play Console.</summary>
    public string? PlayConsoleUrl { get; set; }

    /// <summary>Files the build changes on the way and puts back at the end. A killed build cannot, so the panel does.</summary>
    public List<string> RestoreOnCancel { get; set; } = [];

    public UnityGameSettings Clone()
    {
        var copy = (UnityGameSettings)MemberwiseClone();
        copy.RestoreOnCancel = [.. RestoreOnCancel];
        return copy;
    }
}

/// <summary>Everything one release needs, checked and resolved when the button is pressed.</summary>
public sealed record UnityReleasePlan(
    UnityReleaseTarget Target,
    string ProjectFolder,
    string UnityExe,
    string BuildArguments,
    string OutputFile,
    string PythonExe,
    string UploadArguments,
    string KeyPath,
    string PackageName,
    bool KeyMayRelease,
    string? PlayConsoleUrl,
    IReadOnlyList<string> RestoreOnCancel);
