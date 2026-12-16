using System.Text.RegularExpressions;
using Ampersand.Mozart.WEB.Models;
using Microsoft.Extensions.Options;

namespace Ampersand.Mozart.WEB.Services;

/// <summary>
/// Builds a Unity game with its own editor method and hands the file to the game's own Google Play script.
/// </summary>
public sealed class UnityReleaseService(IOptions<MozartOptions> options)
{
    private const long FreeSpaceNeeded = 2L * 1024 * 1024 * 1024;

    private static readonly Regex SecretName = new("KEY|TOKEN|SECRET|PASSW|CREDENTIAL|PRIVATE", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string ReleaseScript = Path.Combine(AppContext.BaseDirectory, "PlayStore", "release.py");

    /// <summary>
    /// Checks everything that can be checked before a long build and fails with a reason the owner can act on.
    /// </summary>
    public UnityReleasePlan Plan(CicdProject project, UnityReleaseTarget target)
    {
        var settings = project.Unity ?? throw new InvalidOperationException("У проекта нет настроек игры Unity.");
        var folder = project.ProjectPath;
        if (!UnityProjectReader.IsUnityProject(folder))
        {
            throw new InvalidOperationException($"Нет проекта Unity: {folder}");
        }

        var store = target == UnityReleaseTarget.Store;
        var method = store ? settings.StoreBuildMethod : settings.TestBuildMethod;
        var output = store ? settings.StoreOutput : settings.TestOutput;
        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(output))
        {
            throw new InvalidOperationException("В настройках проекта не указан метод сборки или готовый файл.");
        }

        var unity = string.IsNullOrWhiteSpace(settings.UnityPath) ? UnityProjectReader.DefaultUnityPath(folder) : settings.UnityPath;
        if (unity is null || !File.Exists(unity))
        {
            throw new InvalidOperationException($"Не найден Unity: {unity}");
        }

        var script = Resolve(folder, settings.UploadScript);
        if (!File.Exists(script))
        {
            throw new InvalidOperationException($"Нет скрипта загрузки: {script}");
        }

        if (string.IsNullOrWhiteSpace(settings.KeyPath) || !File.Exists(settings.KeyPath))
        {
            throw new InvalidOperationException(
                $"Нет ключа загрузки в Google Play{(string.IsNullOrWhiteSpace(settings.KeyPath) ? "" : $": {settings.KeyPath}")}. Он появляется после первой публикации игры вручную.");
        }

        var python = Environment.ExpandEnvironmentVariables(options.Value.PlayPythonPath);
        if (!File.Exists(python))
        {
            throw new InvalidOperationException("Не установлен Python для загрузки: запусти PlayStore/setup-python.ps1.");
        }

        var package = UnityProjectReader.ReadPackage(folder)
            ?? throw new InvalidOperationException("В проекте не указан пакет Android.");

        if (UnityProjectReader.IsOpenInEditor(folder))
        {
            throw new InvalidOperationException(UnityBuildLog.OpenInEditor);
        }

        return new UnityReleasePlan(
            target,
            folder,
            unity,
            $"-batchmode -quit -buildTarget Android -projectPath {Quote(folder)} -executeMethod {method} -logFile -",
            Resolve(folder, output),
            python,
            $"{Quote(script)} {Quote(settings.KeyPath)} {UploadMode(target)}",
            settings.KeyPath,
            package,
            settings.KeyMayRelease,
            settings.PlayConsoleUrl,
            [.. settings.RestoreOnCancel.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Resolve(folder, f.Trim()))]);
    }

    public async Task<int> ExecuteAsync(Job job, ProcessRunner runner, Action<LogSeverity, string> onLine, CancellationToken cancellationToken)
    {
        var plan = job.Unity ?? throw new InvalidOperationException("Job has no Unity plan.");

        var exitCode = await BuildAsync(job, plan, runner, onLine, cancellationToken);
        if (exitCode != 0)
        {
            return exitCode;
        }

        onLine(LogSeverity.System, plan.Target switch
        {
            UnityReleaseTarget.Testers => "Шаг 2: загрузка внутренним тестировщикам",
            UnityReleaseTarget.Store => "Шаг 2: загрузка в библиотеку Google Play",
            _ => "Шаг 2: Google Play проверяет файл, ничего не сохраняется",
        });
        var (uploadCode, upload) = await PlayAsync(plan, plan.UploadArguments, runner, onLine, cancellationToken);
        if (uploadCode != 0)
        {
            return Fail(job, onLine, uploadCode, upload.Reason());
        }

        var version = upload.VersionCode;
        switch (plan.Target)
        {
            case UnityReleaseTarget.Check:
                job.Summary = $"Версия {version} собрана и проверена. В Google Play ничего не отправлено.";
                return 0;
            case UnityReleaseTarget.Testers:
                job.Summary = $"Версия {version} у внутренних тестировщиков.";
                return 0;
        }

        if (version is null)
        {
            return Fail(job, onLine, -1, "Файл загружен, но скрипт не назвал номер версии. Проверь библиотеку в Play Console.");
        }

        if (!plan.KeyMayRelease)
        {
            HandOver(job, plan, version.Value);
            return 0;
        }

        onLine(LogSeverity.System, "Шаг 3: публичный релиз");
        var (releaseCode, release) = await PlayAsync(
            plan, $"{Quote(ReleaseScript)} {Quote(plan.KeyPath)} {plan.PackageName} {version}", runner, onLine, cancellationToken);
        if (releaseCode == 0)
        {
            job.Summary = $"Версия {version} отправлена всем игрокам. Она появится в магазине после проверки Google.";
            return 0;
        }

        if (release.Forbidden)
        {
            HandOver(job, plan, version.Value);
            return 0;
        }

        return Fail(job, onLine, releaseCode, $"Версия {version} уже в библиотеке, но релиз не создан. {release.Reason()}");
    }

    private static async Task<int> BuildAsync(
        Job job, UnityReleasePlan plan, ProcessRunner runner, Action<LogSeverity, string> onLine, CancellationToken cancellationToken)
    {
        // The job may have waited in the queue, so what could change is checked again.
        if (UnityProjectReader.IsOpenInEditor(plan.ProjectFolder))
        {
            return Fail(job, onLine, -1, UnityBuildLog.OpenInEditor);
        }

        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(plan.ProjectFolder))!).AvailableFreeSpace;
        if (free < FreeSpaceNeeded)
        {
            return Fail(job, onLine, -1, $"На диске мало места: свободно {Formatters.Bytes(free)}, для сборки нужно хотя бы {Formatters.Bytes(FreeSpaceNeeded)}.");
        }

        onLine(LogSeverity.System, $"Шаг 1: сборка Unity ({(plan.Target == UnityReleaseTarget.Store ? "настоящая" : "учебная")} реклама)");
        var started = DateTime.UtcNow;
        var saved = plan.RestoreOnCancel.Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        var log = new UnityBuildLog();
        int exitCode;
        try
        {
            exitCode = await runner.StreamAsync(
                plan.UnityExe, plan.BuildArguments, plan.ProjectFolder, (_, line) => onLine(log.Read(line), line), cancellationToken, BuildEnvironment());
        }
        catch (OperationCanceledException)
        {
            await RestoreAsync(saved, onLine);
            throw;
        }

        if (exitCode != 0)
        {
            return Fail(job, onLine, exitCode, log.Reason ?? $"Unity завершилась с кодом {exitCode}. Причина в конце журнала.");
        }

        // Unity can exit with 0 and leave the previous file in place.
        var file = new FileInfo(plan.OutputFile);
        if (!file.Exists || file.LastWriteTimeUtc < started.AddSeconds(-2))
        {
            return Fail(job, onLine, -1, log.Reason ?? $"Unity закончила без ошибки, но новый файл не появился: {plan.OutputFile}");
        }

        onLine(LogSeverity.System, $"Готов файл {plan.OutputFile} ({Formatters.Bytes(file.Length)}), версия {UnityProjectReader.ReadVersion(plan.ProjectFolder)}");
        return 0;
    }

    /// <summary>Changes to the environment of the editor; null removes the variable.</summary>
    private static Dictionary<string, string?> BuildEnvironment()
    {
        // A failed Android build prints every variable into the log, so the editor must not know the secrets of this machine.
        var environment = Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(name => SecretName.IsMatch(name))
            .ToDictionary(name => name, _ => (string?)null);

        // Java keeps its local sockets in %TEMP%, and on some Windows machines that folder does not work for them:
        // Gradle then dies with "Unable to establish loopback connection". Unity drops JAVA_TOOL_OPTIONS, so the folder itself is changed.
        var temp = Directory.CreateDirectory(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mozart", "temp")).FullName;
        environment["TEMP"] = temp;
        environment["TMP"] = temp;
        return environment;
    }

    private static async Task<(int ExitCode, PlayUploadLog Log)> PlayAsync(
        UnityReleasePlan plan, string arguments, ProcessRunner runner, Action<LogSeverity, string> onLine, CancellationToken cancellationToken)
    {
        onLine(LogSeverity.System, $"$ {plan.PythonExe} {arguments}");
        var log = new PlayUploadLog();
        var gate = new Lock();
        var exitCode = await runner.StreamAsync(
            plan.PythonExe,
            arguments,
            plan.ProjectFolder,
            (severity, line) =>
            {
                lock (gate)
                {
                    log.Read(line);
                }

                onLine(severity, line);
            },
            cancellationToken);
        return (exitCode == 0 && !log.Finished ? -1 : exitCode, log);
    }

    /// <summary>The bundle is in the library, the public release is the owner's: says what to press and where.</summary>
    private static void HandOver(Job job, UnityReleasePlan plan, int version)
    {
        job.Summary = $"Версия {version} в библиотеке Google Play. Осталось выпустить её вручную.";
        job.NextStep =
            $"У ключа нет права на публичный релиз, его делаешь ты. В Play Console на странице рабочей версии создай выпуск, " +
            $"нажми «Добавить из библиотеки», выбери версию {version} и отправь на проверку.";
        job.LaunchUrl = string.IsNullOrWhiteSpace(plan.PlayConsoleUrl) ? "https://play.google.com/console" : plan.PlayConsoleUrl;
    }

    private static int Fail(Job job, Action<LogSeverity, string> onLine, int exitCode, string reason)
    {
        job.Summary = reason;
        onLine(LogSeverity.Error, reason);
        return exitCode == 0 ? -1 : exitCode;
    }

    /// <summary>A killed build leaves its temporary settings (sample ads, signing key) in the project: puts the files back.</summary>
    private static async Task RestoreAsync(Dictionary<string, byte[]> saved, Action<LogSeverity, string> onLine)
    {
        foreach (var (file, content) in saved)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(content))
                    {
                        File.WriteAllBytes(file, content);
                        onLine(LogSeverity.System, $"Возвращён как был: {file}");
                    }

                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The killed editor may hold the file for a moment.
                    if (attempt == 10)
                    {
                        onLine(LogSeverity.Error, $"Не удалось вернуть {file}: {ex.Message}");
                        break;
                    }

                    await Task.Delay(500, CancellationToken.None);
                }
            }
        }
    }

    private static string UploadMode(UnityReleaseTarget target) => target switch
    {
        UnityReleaseTarget.Testers => "--testers",
        UnityReleaseTarget.Store => "--track library --no-listing",
        _ => "--testers --check",
    };

    private static string Resolve(string folder, string path) => Path.GetFullPath(Path.Combine(folder, path));

    private static string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;
}
