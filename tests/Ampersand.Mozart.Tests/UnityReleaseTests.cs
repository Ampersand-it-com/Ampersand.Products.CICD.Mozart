using System.Text.Json;
using Ampersand.Mozart.WEB.Models;
using Ampersand.Mozart.WEB.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ampersand.Mozart.Tests;

public class UnityReleaseTests
{
    private static readonly ProcessRunner Runner = new(NullLogger<ProcessRunner>.Instance);

    private static async Task<(int Code, string Log)> RunAsync(FakeGame game, Job job, CancellationToken token = default)
    {
        var code = await game.Service.ExecuteAsync(job, Runner, job.Append, token);
        return (code, job.PlainLog());
    }

    [Fact]
    public void Detect_fills_the_settings_from_the_builder()
    {
        using var game = new FakeGame();
        var found = UnityProjectReader.Detect(game.Root);

        Assert.Equal(ProjectType.UnityGame, found.Type);
        Assert.Equal("Game.EditorTools.GameBuilder.BuildTesters", found.Unity!.TestBuildMethod);
        Assert.Equal("Game.EditorTools.GameBuilder.BuildBundle", found.Unity.StoreBuildMethod);
        Assert.Equal("Builds/Android/Game-test.aab", found.Unity.TestOutput);
        Assert.Equal("Builds/Android/Game.aab", found.Unity.StoreOutput);
        Assert.Equal(["ProjectSettings/ProjectSettings.asset", "Assets/Game/Config/Ads.asset"], found.Unity.RestoreOnCancel);
        Assert.False(found.Unity.KeyMayRelease);
        Assert.Equal("com.ampersand.game", UnityProjectReader.ReadPackage(game.Root));
        Assert.Equal("1.0.0 (7)", UnityProjectReader.ReadVersion(game.Root));
    }

    [Fact]
    public void Detect_refuses_an_ordinary_folder() =>
        Assert.Throws<InvalidOperationException>(() => UnityProjectReader.Detect(Path.GetTempPath()));

    [Fact]
    public void Project_survives_the_store_file()
    {
        using var game = new FakeGame();
        var json = JsonSerializer.Serialize(game.Project);
        var back = JsonSerializer.Deserialize<CicdProject>(json)!;
        Assert.Equal(ProjectType.UnityGame, back.Type);
        Assert.Equal(game.Project.Unity!.StoreBuildMethod, back.Unity!.StoreBuildMethod);
        Assert.Equal(game.Project.Unity.RestoreOnCancel, back.Clone().Unity!.RestoreOnCancel);

        // Projects saved before games existed stay .NET projects.
        Assert.Equal(ProjectType.Dotnet, JsonSerializer.Deserialize<CicdProject>("""{"Name":"Old"}""")!.Type);
    }

    [Theory]
    [InlineData(UnityReleaseTarget.Testers, "BuildTesters", "Game-test.aab", "--testers", null)]
    [InlineData(UnityReleaseTarget.Check, "BuildTesters", "Game-test.aab", "--testers --check", null)]
    [InlineData(UnityReleaseTarget.Store, "BuildBundle", "Game.aab", "--track library --no-listing", "--testers")]
    public void Plan_picks_the_build_and_the_upload(UnityReleaseTarget target, string method, string file, string mode, string? never)
    {
        using var game = new FakeGame();
        var plan = game.Service.Plan(game.Project, target);
        Assert.Contains($"-executeMethod Game.EditorTools.GameBuilder.{method} ", plan.BuildArguments);
        Assert.Contains("-buildTarget Android", plan.BuildArguments);
        Assert.Equal(file, Path.GetFileName(plan.OutputFile));
        Assert.EndsWith(mode, plan.UploadArguments);
        if (never is not null)
        {
            Assert.DoesNotContain(never, plan.UploadArguments);
        }
    }

    [Fact]
    public void Plan_names_what_is_missing()
    {
        using var game = new FakeGame();
        string Refusal(Action<UnityGameSettings> spoil)
        {
            var project = game.Project.Clone();
            spoil(project.Unity!);
            return Assert.Throws<InvalidOperationException>(() => game.Service.Plan(project, UnityReleaseTarget.Store)).Message;
        }

        Assert.Contains("Нет ключа загрузки", Refusal(s => s.KeyPath = null));
        Assert.Contains("Нет ключа загрузки", Refusal(s => s.KeyPath = @"C:\nope.json"));
        Assert.Contains("Не найден Unity", Refusal(s => s.UnityPath = @"C:\nope.exe"));
        Assert.Contains("Нет скрипта загрузки", Refusal(s => s.UploadScript = "nope.py"));
        Assert.Contains("метод сборки", Refusal(s => s.StoreBuildMethod = ""));

        game.Options.PlayPythonPath = @"C:\nope\python.exe";
        Assert.Contains("setup-python.ps1", Refusal(_ => { }));
    }

    [Fact]
    public void Open_editor_stops_the_release_and_a_stale_lock_does_not()
    {
        using var game = new FakeGame();
        game.Write("Temp/UnityLockfile", "");
        game.Service.Plan(game.Project, UnityReleaseTarget.Testers);

        using var held = new FileStream(game.PathOf("Temp/UnityLockfile"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var error = Assert.Throws<InvalidOperationException>(() => game.Service.Plan(game.Project, UnityReleaseTarget.Testers));
        Assert.Equal(UnityBuildLog.OpenInEditor, error.Message);
    }

    [Fact]
    public async Task Testers_get_the_build()
    {
        using var game = new FakeGame();
        var job = game.NewJob(UnityReleaseTarget.Testers);
        var (code, log) = await RunAsync(game, job);

        Assert.Equal(0, code);
        Assert.Equal("Версия 7 у внутренних тестировщиков.", job.Summary);
        Assert.Contains("ARGS", log);
        Assert.Contains("--testers", log);
        Assert.Null(job.LaunchUrl);
        Assert.DoesNotContain("SECRET-KEY-CONTENT", log);
    }

    [Fact]
    public async Task Check_says_that_nothing_was_sent()
    {
        using var game = new FakeGame(python: "echo ARGS %*\r\necho bundle 7 -^> internal\r\necho checked");
        var job = game.NewJob(UnityReleaseTarget.Check);
        var (code, log) = await RunAsync(game, job);

        Assert.Equal(0, code);
        Assert.Contains("--testers --check", log);
        Assert.Contains("ничего не отправлено", job.Summary);
    }

    [Fact]
    public async Task Store_without_the_right_hands_the_release_over_and_does_not_try()
    {
        using var game = new FakeGame();
        var job = game.NewJob(UnityReleaseTarget.Store);
        var (code, log) = await RunAsync(game, job);

        Assert.Equal(0, code);
        Assert.Contains("--track library --no-listing", log);
        Assert.DoesNotContain("release.py", log);
        Assert.Equal("https://play.google.com/console/game/production", job.LaunchUrl);
        Assert.Contains("выбери версию 7", job.NextStep);
    }

    [Fact]
    public async Task Store_with_the_right_releases_the_uploaded_version()
    {
        using var game = new FakeGame(python: "echo ARGS %*\r\nif \"%5\"==\"\" (echo released 7) else (echo bundle 7 -^> library& echo saved)");
        game.Project.Unity!.KeyMayRelease = true;
        var job = game.NewJob(UnityReleaseTarget.Store);
        var (code, log) = await RunAsync(game, job);

        Assert.Equal(0, code);
        Assert.Contains("release.py", log);
        Assert.Contains("com.ampersand.game 7", log);
        Assert.Contains("released 7", log);
        Assert.Contains("отправлена всем игрокам", job.Summary);
        Assert.Null(job.LaunchUrl);
        Assert.Null(job.NextStep);
    }

    [Fact]
    public async Task Store_refused_by_google_falls_back_to_the_console()
    {
        using var game = new FakeGame(python: "if not \"%5\"==\"\" (echo bundle 7 -^> library& echo saved& exit /b 0)\r\necho 403 {>&2\r\nexit /b 1");
        game.Project.Unity!.KeyMayRelease = true;
        var job = game.NewJob(UnityReleaseTarget.Store);
        var (code, _) = await RunAsync(game, job);

        Assert.Equal(0, code);
        Assert.NotNull(job.NextStep);
        Assert.NotNull(job.LaunchUrl);
    }

    [Fact]
    public async Task Editor_never_sees_the_secrets_of_the_machine()
    {
        Environment.SetEnvironmentVariable("MOZART_TEST_PRIVATE_KEY", "hush");
        Environment.SetEnvironmentVariable("MOZART_TEST_PLAIN", "open");
        using var game = new FakeGame("set\r\nexit /b 1");
        var job = game.NewJob(UnityReleaseTarget.Testers);
        var (_, log) = await RunAsync(game, job);

        Assert.Contains("MOZART_TEST_PLAIN=open", log);
        Assert.DoesNotContain("hush", log);
        Assert.Matches(@"TEMP=.*\\\.mozart\\temp", log);
    }

    [Fact]
    public async Task Failed_build_is_never_uploaded()
    {
        using var game = new FakeGame("echo BuildFailedException: No signing key\r\nexit /b 1");
        var job = game.NewJob(UnityReleaseTarget.Testers);
        var (code, log) = await RunAsync(game, job);

        Assert.NotEqual(0, code);
        Assert.Equal("No signing key", job.Summary);
        Assert.DoesNotContain("ARGS", log);
    }

    [Fact]
    public async Task Old_file_is_never_uploaded_as_a_new_one()
    {
        using var game = new FakeGame("echo nothing built");
        game.Write("Builds/Android/Game-test.aab", "old");
        File.SetLastWriteTimeUtc(game.PathOf("Builds/Android/Game-test.aab"), DateTime.UtcNow.AddHours(-1));
        var job = game.NewJob(UnityReleaseTarget.Testers);
        var (code, log) = await RunAsync(game, job);

        Assert.NotEqual(0, code);
        Assert.Contains("новый файл не появился", job.Summary);
        Assert.DoesNotContain("ARGS", log);
    }

    [Fact]
    public async Task Upload_that_stops_halfway_is_a_failure()
    {
        using var game = new FakeGame(python: "echo bundle 7 -^> internal");
        var job = game.NewJob(UnityReleaseTarget.Testers);
        var (code, _) = await RunAsync(game, job);
        Assert.NotEqual(0, code);
        Assert.Contains("Загрузка не удалась", job.Summary);
    }

    [Fact]
    public async Task Canceled_build_puts_the_project_back()
    {
        using var game = new FakeGame("echo TestAds: on> Assets\\Game\\Config\\Ads.asset\r\necho changed\r\nping -n 60 127.0.0.1 >nul");
        var job = game.NewJob(UnityReleaseTarget.Testers);
        using var cancel = new CancellationTokenSource();
        var run = game.Service.ExecuteAsync(job, Runner, job.Append, cancel.Token);
        await Until(() => job.PlainLog().Contains("changed"));
        Assert.Contains("TestAds: on", game.Read("Assets/Game/Config/Ads.asset"));

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal("TestAds: 0\n", game.Read("Assets/Game/Config/Ads.asset"));
    }

    internal static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 300 && !ready(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(ready(), "Timed out");
    }
}
