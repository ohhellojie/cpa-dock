using System.Text.RegularExpressions;

namespace CPALauncher.Services;

/// <summary>Mask the saved management key on receipt and common private data on sharing.</summary>
public static class DiagnosticLogRedactor
{
    // CPA output can contain very long, malformed input. Keep matching linear in the line length.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string Mask = "***";

    private static readonly Regex ProxyCredentials = new(@"://[^\s/""'?#]+@", Options);
    private static readonly Regex Profile = new(
        """(?:[a-z]:[\\/]+Users[\\/]+|(^|[\s"'=:：])/(?:home|Users)/)[^\\/:*?"'<>|\r\n]+""", Options);
    private static readonly Regex Cookie = new(@"(\b(?:set-)?cookie:\s*)[^\r\n]+", Options);
    private const string FieldName = @"authorization|cookie|api[-_]?keys?|(?:secret|management)[-_]?key|(?:(?:access|refresh|id)[-_]?)?token|client[-_]?secret|password";
    private static readonly Regex SecretField = new(
        $"""(\b(?:{FieldName})\b["']?\s*[:=]\s*|[?&](?:key|code)=)""" +
        """(?:"(?:\\.|[^"\\])*(?:"|$)|'(?:\\.|[^'\\])*(?:'|$)|\[[^\]\r\n]*(?:\]|$)|(?:(?:Bearer|Basic)\s+)?[^\s,;&}"'\]]+)""", Options);
    private static readonly Regex LooseSecret = new(
        """\b(?:bearer\s+[^\s,;"'&]+|sk-[\w-]{12,}|eyJ[\w-]+\.[\w-]+\.[\w-]+)|[\w.%+-]+@[\w.-]+\.[a-z]{2,}""", Options);

    public static string MaskManagementKey(string line, string? managementKey)
    {
        if (string.IsNullOrWhiteSpace(managementKey)) return line;
        if (managementKey.Length >= 6) return line.Replace(managementKey, Mask, StringComparison.Ordinal);

        // Short, manually chosen keys such as "a" must not corrupt every word in a log.
        if (!line.Contains(managementKey, StringComparison.Ordinal)) return line;
        var literal = Regex.Escape(managementKey);
        return new Regex($@"(?<![A-Za-z0-9_*]){literal}(?![A-Za-z0-9_*])").Replace(line, Mask);
    }

    public static string Redact(string line, string? managementKey = null)
    {
        line = ProxyCredentials.Replace(line, "://" + Mask + "@");
        line = Profile.Replace(line, "$1%USERPROFILE%");
        line = Cookie.Replace(line, "$1" + Mask);
        line = SecretField.Replace(line, "$1" + Mask);
        line = LooseSecret.Replace(line, Mask);
        return MaskManagementKey(line, managementKey);
    }
}
