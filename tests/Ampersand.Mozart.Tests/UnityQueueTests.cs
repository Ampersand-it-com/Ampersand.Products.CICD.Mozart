using Ampersand.Mozart.WEB.Models;
using Ampersand.Mozart.WEB.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ampersand.Mozart.Tests;

/// <summary>The buttons, the real queue and the real worker.</summary>
public class UnityQueueTests
{
    internal sealed class Panel : IHostEnvironment, IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly JobWorker _worker;

        public Panel(MozartOptions options)
        {
            ContentRootPath = options.DataDirectory;
            var services = new ServiceCollection();
            services.AddSingleton<IHostEnvironment>(this);
            services.AddSingleton(Options.Create(options));
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            foreach (var type in new[]
                     {
                         typeof(ProcessRunner), typeof(ProjectStore), typeof(JobManager), typeof(PublishProfileService), typeof(VersionBumpService),
                         typeof(JobLogStore), typeof(MozartErrorLog), typeof(GitCommitService), typeof(GitService), typeof(PublishCredentialService),
                         typeof(LaunchSettingsService), typeof(UnityReleaseService), typeof(ProjectOperationsService), typeof(JobWorker),
                     })
            {
                services.AddSingleton(type);
            }

            _services = services.BuildServiceProvider();
            _worker = _services.GetRequiredService<JobWorker>();
        }

        public JobManager Jobs => _services.GetRequiredService<JobManager>();

        public JobLogStore Logs => _services.GetRequiredService<JobLogStore>();

        public MozartErrorLog Errors => _services.GetRequiredService<MozartErrorLog>();

        public ProjectStore Store => _services.GetRequiredService<ProjectStore>();

        public ProjectOperationsService Ops => _services.GetRequiredService<ProjectOperationsService>();

        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "Mozart";

        public string ContentRootPath { get; set; }

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();

        public async Task<Panel> StartAsync()
        {
            await _worker.StartAsync(CancellationToken.None);
            return this;
        }

        public async ValueTask DisposeAsync()
        {
            await _worker.StopAsync(CancellationToken.None);
            await _services.DisposeAsync();
        }
    }

    private const string LongBuild = "echo started\r\nping -n 60 127.0.0.1 >nul";

    private static Task Finished(Job job) => UnityReleaseTests.Until(() => !job.IsActive && job.FinishedUtc is not null);

    [Fact]
    public async Task Failure_is_in_the_card_the_job_log_the_error_log_and_the_project()
    {
        using var game = new FakeGame("echo BuildFailedException: No signing key\r\nexit /b 1");
        await using var panel = await new Panel(game.Options).StartAsync();
        await panel.Store.SaveAsync(game.Project);

        var job = panel.Ops.ReleaseUnityGame(game.Project, UnityReleaseTarget.Testers);
        await Finished(job);
        await UnityReleaseTests.Until(() => panel.Errors.ReadAll()?.Contains("No signing key") == true);

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal("No signing key", job.Diagnose());
        Assert.Contains("Reason: No signing key", panel.Logs.ReadText(job.Id));
        Assert.Equal("No signing key", (await panel.Store.GetAsync(game.Project.Id))!.LastDeployError);
    }

    [Fact]
    public async Task Successful_release_is_remembered_and_a_check_is_not()
    {
        using var game = new FakeGame();
        await using var panel = await new Panel(game.Options).StartAsync();
        await panel.Store.SaveAsync(game.Project);

        var check = panel.Ops.ReleaseUnityGame(game.Project, UnityReleaseTarget.Check);
        await Finished(check);
        Assert.Equal(JobStatus.Succeeded, check.Status);
        Assert.Null(game.Project.LastDeployUtc);

        var release = panel.Ops.ReleaseUnityGame(game.Project, UnityReleaseTarget.Testers);
        await Finished(release);
        Assert.Equal(JobStatus.Succeeded, release.Status);
        Assert.NotNull(game.Project.LastDeployUtc);
        Assert.Equal("1.0.0 (7)", game.Project.LastVersion);
    }

    [Fact]
    public async Task Only_one_unity_build_runs_and_other_jobs_do_not_wait_for_it()
    {
        using var first = new FakeGame(LongBuild);
        using var second = new FakeGame();
        second.Options.PlayPythonPath = first.Options.PlayPythonPath;
        await using var panel = await new Panel(first.Options).StartAsync();

        var running = panel.Ops.ReleaseUnityGame(first.Project, UnityReleaseTarget.Testers);
        await UnityReleaseTests.Until(() => running.PlainLog().Contains("started"));
        var waiting = panel.Ops.ReleaseUnityGame(second.Project, UnityReleaseTarget.Testers);
        Assert.Throws<InvalidOperationException>(() => panel.Ops.ReleaseUnityGame(first.Project, UnityReleaseTarget.Store));

        var other = panel.Jobs.Enqueue(new Job
        {
            ProjectId = "x", ProjectName = "x", Kind = JobKind.Custom, Title = "x", FileName = "cmd.exe", Arguments = "/c echo hi", WorkingDirectory = first.Root,
        });
        await Finished(other);
        Assert.Equal(JobStatus.Succeeded, other.Status);
        Assert.Equal(JobStatus.Running, running.Status);
        Assert.Equal(JobStatus.Queued, waiting.Status);
        Assert.Contains("идёт другая сборка Unity", waiting.PlainLog());

        panel.Jobs.Cancel(running.Id);
        await Finished(running);
        await Finished(waiting);
        Assert.Equal(JobStatus.Canceled, running.Status);
        Assert.Equal(JobStatus.Succeeded, waiting.Status);
    }

    [Fact]
    public async Task Waiting_build_can_be_canceled()
    {
        using var first = new FakeGame(LongBuild);
        using var second = new FakeGame();
        await using var panel = await new Panel(first.Options).StartAsync();
        var running = panel.Ops.ReleaseUnityGame(first.Project, UnityReleaseTarget.Testers);
        await UnityReleaseTests.Until(() => running.PlainLog().Contains("started"));
        var waiting = panel.Ops.ReleaseUnityGame(second.Project, UnityReleaseTarget.Testers);

        Assert.True(panel.Jobs.Cancel(waiting.Id));
        panel.Jobs.Cancel(running.Id);
        await Finished(running);
        await Task.Delay(500);
        Assert.Equal(JobStatus.Canceled, waiting.Status);
        Assert.DoesNotContain("building", waiting.PlainLog());
    }

    [Fact]
    public async Task Build_over_the_time_limit_fails_with_a_reason()
    {
        using var game = new FakeGame(LongBuild);
        await using var panel = await new Panel(game.Options).StartAsync();
        var plan = game.Service.Plan(game.Project, UnityReleaseTarget.Testers);
        var job = panel.Jobs.Enqueue(new Job
        {
            ProjectId = game.Project.Id, ProjectName = "g", Kind = JobKind.UnityRelease, Title = "t", FileName = plan.UnityExe,
            Arguments = plan.BuildArguments, WorkingDirectory = game.Root, Unity = plan, TimeLimit = TimeSpan.FromSeconds(1),
        });
        await Finished(job);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("Не уложились", job.Diagnose());
    }

    [Fact]
    public async Task Deploy_all_never_releases_a_game()
    {
        using var game = new FakeGame();
        await using var panel = await new Panel(game.Options).StartAsync();
        var result = await panel.Ops.DeployAllAsync([game.Project]);
        Assert.Empty(result.Jobs);
        Assert.Contains("только своей кнопкой", Assert.Single(result.Skipped));
    }
}
