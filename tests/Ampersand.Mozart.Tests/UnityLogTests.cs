using Ampersand.Mozart.WEB.Models;
using Ampersand.Mozart.WEB.Services;

namespace Ampersand.Mozart.Tests;

public class UnityLogTests
{
    [Theory]
    [InlineData("Код игры не компилируется: Assets/A.cs(3,5): error CS1002: ; expected",
        "Assets/A.cs(3,5): error CS1002: ; expected", "Scripts have compiler errors.", "UnityEditor.Build.BuildFailedException: Сборка не удалась: Failed")]
    [InlineData("Сборка для магазина с тестовой рекламой: выключи Test Ads в Ads.asset",
        "System.NullReferenceException: noise from a package", "BuildFailedException: Сборка для магазина с тестовой рекламой: выключи Test Ads в Ads.asset")]
    [InlineData("Ошибка сборки Android: Execution failed for task ':launcher:packageRelease'.",
        "FAILURE: Build failed with an exception.", "* What went wrong:", "Execution failed for task ':launcher:packageRelease'.", "BuildFailedException: Сборка не удалась: Failed")]
    [InlineData("Метод сборки не найден: Game.Nope. Проверь его имя в настройках проекта.",
        "Aborting batchmode due to failure:", "executeMethod class 'Game.Nope' could not be found.")]
    [InlineData("Игра открыта в Unity. Закрой редактор и запусти ещё раз.",
        "It looks like another Unity instance is running with this project open.")]
    [InlineData("FileNotFoundException: Нет файла с ключом подписи: x",
        "FileNotFoundException: Нет файла с ключом подписи: x")]
    [InlineData("На диске кончилось место.", "IOException: There is not enough space on the disk.")]
    [InlineData("Нет лицензии Unity: открой Unity Hub и войди в аккаунт.", "No valid Unity Editor license found. Please activate your license.")]
    [InlineData("Сборка не удалась: Failed", "BuildFailedException: Сборка не удалась: Failed")]
    public void Reason_is_the_real_cause(string expected, params string[] lines)
    {
        var log = new UnityBuildLog();
        foreach (var line in lines)
        {
            log.Read(line);
        }

        Assert.Equal(expected, log.Reason);
    }

    [Fact]
    public void Ordinary_lines_are_not_errors()
    {
        var log = new UnityBuildLog();
        Assert.Equal(LogSeverity.Info, log.Read("Refreshing native plugins"));
        Assert.Equal(LogSeverity.Info, log.Read("[Build] Succeeded 54 MB, errors 0"));
        Assert.Equal(LogSeverity.Warning, log.Read("Assets/A.cs(1,1): warning CS0618: obsolete"));
        Assert.Null(log.Reason);
    }

    [Theory]
    [InlineData("У ключа нет права на это действие. Права выдаёт только владелец в Play Console. Ответ Google: The caller does not have permission",
        "POST https://x", "403 {", "  \"error\": {", "    \"code\": 403,", "    \"message\": \"The caller does not have permission\",")]
    [InlineData("В Google Play нет такой игры: первую публикацию делают вручную в Play Console. Ответ Google: Package not found: com.x.",
        "404 {", "\"message\": \"Package not found: com.x.\",")]
    [InlineData("Такой номер версии в Google Play уже есть: собери игру ещё раз. Ответ Google: Version code 3 has already been used.",
        "403 {", "\"message\": \"Version code 3 has already been used.\",")]
    [InlineData("Для загрузки не хватает пакетов Python: запусти PlayStore/setup-python.ps1.",
        "Traceback (most recent call last):", "ModuleNotFoundError: No module named 'google'")]
    [InlineData("Загрузка не удалась: en-US: no pictures", "en-US: no pictures")]
    public void Upload_reason_is_readable(string expected, params string[] lines)
    {
        var log = new PlayUploadLog();
        foreach (var line in lines)
        {
            log.Read(line);
        }

        Assert.Equal(expected, log.Reason());
        Assert.False(log.Finished);
    }

    [Fact]
    public void Upload_reads_the_version()
    {
        var log = new PlayUploadLog();
        log.Read("bundle 12 -> internal");
        Assert.False(log.Finished);
        log.Read("saved");
        Assert.Equal(12, log.VersionCode);
        Assert.True(log.Finished);
    }
}
