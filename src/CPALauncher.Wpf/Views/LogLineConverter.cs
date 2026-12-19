using System.Globalization;
using System.Windows.Data;
using CPALauncher.Services;

namespace CPALauncher.Views;

// Format only the visible rows. Filtering and export continue to use the original line.
public sealed class LogLineConverter : IValueConverter
{
    public sealed record Row(string Time, string Source, string Message, bool IsError)
    {
        // Keep the original message intact for diagnostics, search and export.
        private bool IsHttpLine
        {
            get
            {
                if (Message.Length < 9 || Message[0] is < '1' or > '5' || Message[3] != ' '
                    || !char.IsAsciiDigit(Message[1]) || !char.IsAsciiDigit(Message[2])) return false;
                var tail = Message.AsSpan(4).TrimStart();
                return tail.StartsWith("GET ") || tail.StartsWith("POST ") || tail.StartsWith("PUT ")
                    || tail.StartsWith("DELETE ") || tail.StartsWith("PATCH ") || tail.StartsWith("HEAD ");
            }
        }
        public string Summary => IsHttpLine ? Message[4..].TrimStart() : Message;
        public string Result => !IsHttpLine ? "" : Message.StartsWith("200", StringComparison.Ordinal) ? "200 OK" : Message[..3];
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var line = value as string ?? "";
        var error = DiagnosticLogFilter.Matches(line, "", 1);
        if (line.StartsWith("[launcher] ", StringComparison.Ordinal))
            return new Row("", "启动器", line[11..], error);

        if (line.Length >= 12 && line[0] == '[' && line[9] == ']' && line[10] == ' ')
        {
            var separator = line.IndexOf(" | ", 11, StringComparison.Ordinal);
            if (separator is > 11 and <= 19)
            {
                var source = line[11..separator];
                if (source is "stdout" or "stderr" or "launcher")
                    return new Row(line[1..9], source == "launcher" ? "启动器" : source,
                        line[(separator + 3)..], error);
            }
        }

        return new Row("", "", line, error);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
