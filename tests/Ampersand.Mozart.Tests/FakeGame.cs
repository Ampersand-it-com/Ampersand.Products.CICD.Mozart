using System.Text;
using Ampersand.Mozart.WEB.Models;
using Ampersand.Mozart.WEB.Services;
using Microsoft.Extensions.Options;

namespace Ampersand.Mozart.Tests;

/// <summary>
/// A Unity project on disk whose editor and Python are small cmd files, so the real runner starts real processes
/// and nothing reaches Unity or Google.
/// </summary>
public sealed class FakeGame : IDisposable
{
    public const string BuildOk = "echo building\r\necho new> \"Builds\\Android\\Game-test.aab\"\r\necho new> \"Builds\\Android\\Game.aab\"";
    public const string UploadOk = "echo ARGS %*\r\necho bundle 7 -^> track\r\necho saved";

    public FakeGame(string unity = BuildOk, string python = UploadOk)
    {
        Root = Path.Combine(Path.GetTempPath(), "mozart-tests", Guid.NewGuid().ToString("N"));
        Write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.3.9f1\nm_EditorVersionWithRevision: 6000.3.9f1 (abc)\n");
        Write("ProjectSettings/ProjectSettings.asset",
            "PlayerSettings:\n  bundleVersion: 1.0.0\n  applicationIdentifier:\n    Android: com.ampersand.game\n    Standalone: com.other\n  buildNumber:\n    Standalone: 0\n  AndroidBundleVersionCode: 7\n");
        Write("Assets/Game/Config/Ads.asset", "TestAds: 0\n");
        Write("Assets/Game/Editor/GameBuilder.cs",
            """
            namespace Game.EditorTools
            {
                public static class GameBuilder
                {
                    public static void BuildApk() => Kit.Apk("Builds/Android/Game.apk");
                    public static void BuildBundle() => Kit.Bundle("Builds/Android/Game.aab", KeyFile);
                    public static void BuildTesters() => Kit.Bundle("Builds/Android/Game-test.aab", KeyFile, true);
                }
            }
            """);
        Write("Tools/loc/publish.py", "");
        Write("key.json", "SECRET-KEY-CONTENT");
        Directory.CreateDirectory(Path.Combine(Root, "Builds", "Android"));
        Write("unity.cmd", "@echo off\r\n" + unity + "\r\n");
        Write("python.cmd", "@echo off\r\n" + python + "\r\n");

        Project = UnityProjectReader.Detect(Root);
        Project.Unity!.UnityPath = PathOf("unity.cmd");
        Project.Unity.KeyPath = PathOf("key.json");
        Project.Unity.PlayConsoleUrl = "https://play.google.com/console/game/production";
        Options = new MozartOptions { DataDirectory = PathOf("data"), PlayPythonPath = PathOf("python.cmd") };
        Service = new UnityReleaseService(Microsoft.Extensions.Options.Options.Create(Options));
    }

    public string Root { get; }

    public CicdProject Project { get; }

    public MozartOptions Options { get; }

    public UnityReleaseService Service { get; }

    public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    public void Write(string relative, string text)
    {
        var file = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text, new UTF8Encoding(false));
    }

    public string Read(string relative) => File.ReadAllText(PathOf(relative));

    public Job NewJob(UnityReleaseTarget target)
    {
        var plan = Service.Plan(Project, target);
        return new Job
        {
            ProjectId = Project.Id,
            ProjectName = Project.Name,
            Kind = JobKind.UnityRelease,
            Title = target.ToString(),
            FileName = plan.UnityExe,
            Arguments = plan.BuildArguments,
            WorkingDirectory = Root,
            Unity = plan,
        };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
            // A killed process may still hold the folder; it is in the temp directory anyway.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
