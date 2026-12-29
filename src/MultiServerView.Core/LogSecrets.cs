using System.Text.RegularExpressions;

namespace MultiServerView.Core;

/// <summary>
/// Hides passwords, tokens and keys in a command line before it is written to the history. It knows the usual ways to pass a
/// secret (option, variable, address, pipe); one that looks like any other word cannot be recognised.
/// </summary>
public static class LogSecrets
{
    private const string Hidden = "***";
    private const int MaxLength = 4000;
    private const string Value = """(?!\*{3})(?:"[^"]*"|'[^']*'|[^\s"',;&|]+)""";
    private const string Names = "(?:password|passwd|passphrase|passwort|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key)";

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        Rule("-----BEGIN[^-]*PRIVATE KEY-----.*?(?:-----END[^-]*-----|$)", Hidden),
        Rule(@"\b(authorization["" ']*[:=]\s*)(?:(?:bearer|basic|token)\s+)?[^\s""']+", "$1" + Hidden),
        Rule(@"\b(bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}", "$1 " + Hidden),
        Rule($@"(?<![\w-])([\w-]*{Names}[\w-]*[""']?\s*[=:]\s*){Value}", "$1" + Hidden),
        Rule($@"(?<!\S)(--?[\w-]*{Names}[\w-]*\s+)(?![-|;&]){Value}", "$1" + Hidden),
        Rule($@"\b(pass:){Value}", "$1" + Hidden),
        Rule($@"\b(sshpass\s+-p\s*){Value}", "$1" + Hidden),
        Rule($@"\b((?:mysql\w*|mariadb[\w-]*)\s(?:[^|;&]*?\s)?-p){Value}", "$1" + Hidden),
        Rule(@"(://[^\s/:@]*:)[^\s/@]+@", "$1" + Hidden + "@"),
        Rule(@"\b((?:curl|wget)\s(?:[^|;&]*?\s)?(?:-u|--user)[\s=]*[""']?[^\s:""']+:)[^\s""']+", "$1" + Hidden),
        Rule(@"\b(echo|printf)\s[^|]+(\|[^|]*(?:\bsudo\s[^|]*-\w*S|\bchpasswd|\bpasswd|\bcryptsetup|stdin\b))", "$1 " + Hidden + " $2"),
        Rule($@"(<<<\s*){Value}", "$1" + Hidden),
        Rule($@"\b(ConvertTo-SecureString\s+(?:-String\s+)?)(?!-){Value}", "$1" + Hidden),
        Rule($@"\b(net1?\s+user\s+\S+\s+)(?!/){Value}", "$1" + Hidden),
    ];

    private static (Regex, string) Rule(string pattern, string replacement) =>
        (new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)), replacement);

    public static string Hide(string text)
    {
        if (text.Length > MaxLength) text = text[..MaxLength];
        try
        {
            foreach (var (pattern, replacement) in Rules) text = pattern.Replace(text, replacement);
            return text;
        }
        catch (RegexMatchTimeoutException) { return Hidden; }
    }
}
