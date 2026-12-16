using System.Text.RegularExpressions;
using Ampersand.Mozart.WEB.Models;

namespace Ampersand.Mozart.WEB.Services;

/// <summary>
/// Reads the Unity log line by line: marks the lines that matter and keeps the one that explains a failed build.
/// </summary>
public sealed class UnityBuildLog
{
    private sealed record Rule(int Weight, Regex Pattern, Func<Match, string> Text, bool LastWins = false);

    /// <summary>The heaviest rule wins: the real cause stands above the general "build failed" that follows it.</summary>
    private static readonly Rule[] Rules =
    [
        new(100, new(@"^(.+\(\d+,\d+\)): (error CS\d+: .+)$", RegexOptions.Compiled), m => $"Код игры не компилируется: {m.Groups[1].Value}: {m.Groups[2].Value}"),
        new(95, new(@"another Unity instance is running with this project open|Multiple Unity instances cannot open the same project", RegexOptions.Compiled | RegexOptions.IgnoreCase), _ => OpenInEditor),
        new(95, new(@"No valid Unity Editor license|No ULF license found|License is not active", RegexOptions.Compiled | RegexOptions.IgnoreCase), _ => "Нет лицензии Unity: открой Unity Hub и войди в аккаунт."),
        new(95, new(@"not enough space on the disk|No space left on device|Disk full", RegexOptions.Compiled | RegexOptions.IgnoreCase), _ => "На диске кончилось место."),
        new(90, new(@"executeMethod (?:class|method) '([^']+)'.*could not be found", RegexOptions.Compiled), m => $"Метод сборки не найден: {m.Groups[1].Value}. Проверь его имя в настройках проекта."),
        new(70, new(@"^\s*(?:\[?Error\]?:? )?Error building Player: (.+)$", RegexOptions.Compiled), m => m.Groups[1].Value),
        new(60, new(@"^(?:[\w.]+\.)?BuildFailedException: (?!Сборка не удалась)(.+)$", RegexOptions.Compiled), m => m.Groups[1].Value),
        new(50, new(@"^((?:[\w.]+\.)?(?!BuildFailed)\w+Exception): (.+)$", RegexOptions.Compiled), m => $"{m.Groups[1].Value}: {m.Groups[2].Value}", LastWins: true),
        new(10, new(@"^(?:[\w.]+\.)?BuildFailedException: (.+)$", RegexOptions.Compiled), m => m.Groups[1].Value),
    ];

    private const int GradleWeight = 80;

    private int _weight;
    private bool _gradleReasonNext;

    public const string OpenInEditor = "Игра открыта в Unity. Закрой редактор и запусти ещё раз.";

    public string? Reason { get; private set; }

    public LogSeverity Read(string line)
    {
        if (_gradleReasonNext && line.Trim().Length > 0)
        {
            _gradleReasonNext = false;
            return Keep(GradleWeight, $"Ошибка сборки Android: {line.Trim()}", false);
        }

        if (line.TrimEnd().EndsWith("* What went wrong:", StringComparison.Ordinal))
        {
            _gradleReasonNext = true;
            return LogSeverity.Error;
        }

        foreach (var rule in Rules)
        {
            var match = rule.Pattern.Match(line);
            if (match.Success)
            {
                return Keep(rule.Weight, rule.Text(match).Trim(), rule.LastWins);
            }
        }

        return line.Contains("): warning ", StringComparison.Ordinal) ? LogSeverity.Warning : LogSeverity.Info;
    }

    private LogSeverity Keep(int weight, string reason, bool lastWins)
    {
        if (weight > _weight || (lastWins && weight == _weight))
        {
            _weight = weight;
            Reason = reason;
        }

        return LogSeverity.Error;
    }
}
