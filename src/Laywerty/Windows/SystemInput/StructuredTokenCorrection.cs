using System.Text.RegularExpressions;
using Laywerty.Core;
using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.SystemInput;

internal static class StructuredTokenCorrection
{
    private static readonly Regex Numeric = new(
        @"^(?<prefix>(?i:[vмп]|рис|табл|стр|гл|разд|с))?(?<initial>[.ю])?(?<number>[0-9]+(?:[.,юб][0-9]+)*)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex SlashNumber = new(@"^[0-9]+(?:/[0-9]+)+$", RegexOptions.CultureInvariant);
    private static readonly Regex Domain = new(
        @"^(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z0-9]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FileName = new(
        @"^[a-z0-9_][a-z0-9_.-]*\.[a-z0-9]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Mail = new(
        @"^[a-z0-9_+-]+(?:\.[a-z0-9_+-]+)*@(?<domain>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] LeadingPunctuation = ['(', '[', '{', '"', '\''];
    private static readonly char[] TrailingPunctuation = ['.', ',', '!', '?', ';', ':', ')', ']', '}', '"', '\''];
    private static readonly HashSet<string> Zones = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "edu", "gov", "io", "me", "ru", "su", "info", "biz", "dev",
        "app", "ai", "co", "uk", "de", "fr", "it", "es", "cn", "jp", "us", "ca", "au", "nl",
        "eu", "by", "kz", "ua", "рф", "online", "site", "tech", "pro", "cloud", "xyz", "tv"
    };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "csv", "json", "xml",
        "yaml", "yml", "html", "htm", "css", "js", "ts", "cs", "py", "cpp", "h", "exe", "dll",
        "zip", "rar", "7z", "tar", "gz", "jpg", "jpeg", "png", "gif", "webp", "svg", "bmp",
        "ico", "mp3", "wav", "mp4", "mkv", "avi", "log", "ini", "cfg", "sql", "bak"
    };

    /// <param name="terminal">Токен завершён, поэтому последняя «ю» после цифры означает точку.</param>
    internal static string? NumericReplacement(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        bool terminal = false)
    {
        // Запятую в конце не восстанавливаем: «5б» чаще обозначает класс, чем «5,».
        if (terminal && word.Length > 1 && word[^1] == 'ю' && char.IsAsciiDigit(word[^2]))
        {
            string core = word[..^1];
            if (NumericReplacement(core, current, alternative) is { } replaced)
                return replaced + ".";
            return current.Language == Language.Russian && char.IsAsciiDigit(core[0]) && Numeric.IsMatch(core)
                ? core + "."
                : null;
        }

        if (current.Language != Language.Russian)
            return null;

        Match match = Numeric.Match(word);
        if (!match.Success || !word.Any(c => c is 'ю' or 'б'))
            return null;

        string prefix = match.Groups["prefix"].Value;
        string initial = match.Groups["initial"].Value;
        if (prefix.Length == 0 && initial.Length != 0 ||
            prefix.Length != 0 && initial.Length == 0 && prefix is not ("м" or "М" or "v" or "V"))
            return null;

        if (prefix is "м" or "М" &&
            LayoutProjection.TryConvertText(current.Id!, alternative.Id!, prefix, out string? projected))
            prefix = projected;
        string result = prefix + (initial.Length == 0 ? "" : ".") + match.Groups["number"].Value
            .Replace('ю', '.').Replace('б', ',');
        return result == word ? null : result;
    }

    internal static string? ManualNumericReplacement(string word, LayoutDescriptor current, LayoutDescriptor alternative) =>
        current.Language == Language.English && SlashNumber.IsMatch(word)
            ? word.Replace('/', '.')
            : NumericReplacement(word, current, alternative, terminal: true);

    internal static bool IsNumeric(string word) =>
        word.Any(char.IsDigit) && (Numeric.IsMatch(word) || SlashNumber.IsMatch(word));

    internal static bool IsAddressOrFile(string word)
    {
        word = word.TrimStart(LeadingPunctuation).TrimEnd(TrailingPunctuation);
        if (WebHost(word) is not null)
            return true;
        int dot = word.LastIndexOf('.');
        if (dot <= 0 || dot == word.Length - 1)
            return false;
        string suffix = word[(dot + 1)..];
        if (!Zones.Contains(suffix) && !Extensions.Contains(suffix))
            return false;
        string stem = word[..dot];
        return stem.Any(char.IsLetterOrDigit) &&
            stem.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '@');
    }

    internal static string? ProjectedReplacement(string word, string alternative)
    {
        if (IsProjectedStructure(alternative, complete: true))
            return alternative;

        string core = word.TrimStart(LeadingPunctuation);
        int start = word.Length - core.Length;
        core = core.TrimEnd(TrailingPunctuation);
        if (core.Length == 0)
            return null;
        int end = start + core.Length;
        string projectedCore = alternative[start..end];
        // Символы вокруг адреса могут быть уже набраны в нужном виде.
        if (IsProjectedStructure(projectedCore.TrimEnd(TrailingPunctuation), complete: true))
            return word[..start] + projectedCore + word[end..];
        return null;
    }

    internal static bool IsProjectedStructure(string word, bool complete)
    {
        string? webHost = WebHost(word);
        var mail = Mail.Match(word);
        string candidate = webHost ?? (mail.Success ? mail.Groups["domain"].Value : word);
        int dot = candidate.LastIndexOf('.');
        if (dot <= 0)
            return false;
        string suffix = candidate[(dot + 1)..];
        // Временная завершающая точка нужна только для защиты незаконченного токена.
        string shape = suffix.Length == 0 ? candidate + "a" : candidate;
        bool domain = Domain.IsMatch(shape);
        bool file = webHost is null && !mail.Success && FileName.IsMatch(shape);
        if (complete)
            return domain && Zones.Contains(suffix) || file && Extensions.Contains(suffix);
        return domain && Zones.Any(zone => zone.StartsWith(suffix, StringComparison.OrdinalIgnoreCase)) ||
            file && Extensions.Any(extension => extension.StartsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static string? WebHost(string word) =>
        (word.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            word.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
        Uri.TryCreate(word, UriKind.Absolute, out Uri? address) && address.Host.Length != 0
            ? address.Host : null;
}
