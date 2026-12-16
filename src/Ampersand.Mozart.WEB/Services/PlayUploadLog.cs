using System.Text.RegularExpressions;

namespace Ampersand.Mozart.WEB.Services;

/// <summary>
/// Reads the output of the Google Play scripts: the version that went up and why Google said no.
/// </summary>
public sealed class PlayUploadLog
{
    private static readonly Regex Bundle = new(@"^bundle (\d+) -> ", RegexOptions.Compiled);
    private static readonly Regex HttpStatus = new(@"^(\d{3}) [\[{<]", RegexOptions.Compiled);
    private static readonly Regex Message = new(@"""message"":\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);

    private string? _message;
    private string? _lastLine;

    public int? VersionCode { get; private set; }

    public int? Status { get; private set; }

    /// <summary>The script said its last word: the edit is saved, checked or released.</summary>
    public bool Finished { get; private set; }

    /// <summary>The key has no right for this step.</summary>
    public bool Forbidden => Status is 401 or 403;

    public void Read(string line)
    {
        var text = line.Trim();
        if (text.Length == 0)
        {
            return;
        }

        _lastLine = text;
        if (Bundle.Match(text) is { Success: true } bundle)
        {
            VersionCode = int.Parse(bundle.Groups[1].Value);
        }

        if (HttpStatus.Match(text) is { Success: true } status)
        {
            Status = int.Parse(status.Groups[1].Value);
        }

        if (_message is null && Message.Match(text) is { Success: true } message)
        {
            _message = message.Groups[1].Value;
        }

        Finished |= text is "saved" or "checked" || text.StartsWith("released ", StringComparison.Ordinal) || text.StartsWith("checked ", StringComparison.Ordinal);
    }

    public string Reason()
    {
        var google = _message is null ? string.Empty : $" Ответ Google: {_message}";
        if (_message?.Contains("already been used", StringComparison.OrdinalIgnoreCase) == true)
        {
            return $"Такой номер версии в Google Play уже есть: собери игру ещё раз.{google}";
        }

        return Status switch
        {
            401 or 403 => $"У ключа нет права на это действие. Права выдаёт только владелец в Play Console.{google}",
            404 => $"В Google Play нет такой игры: первую публикацию делают вручную в Play Console.{google}",
            >= 500 => $"Google Play сейчас не отвечает, попробуй позже.{google}",
            not null => $"Google Play отказал ({Status}).{google}",
            _ when _lastLine?.Contains("ModuleNotFoundError", StringComparison.Ordinal) == true =>
                "Для загрузки не хватает пакетов Python: запусти PlayStore/setup-python.ps1.",
            _ when _lastLine?.Contains("RefreshError", StringComparison.Ordinal) == true => "Google не принял ключ: он удалён или отозван.",
            _ when _lastLine?.Contains("ConnectionError", StringComparison.Ordinal) == true => "Нет связи с Google Play.",
            _ => $"Загрузка не удалась: {_lastLine ?? "скрипт ничего не ответил"}",
        };
    }
}
