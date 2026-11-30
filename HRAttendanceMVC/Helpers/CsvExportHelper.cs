using System.Text;

namespace HRAttendanceMVC.Helpers;

public static class CsvExportHelper
{
    private static readonly char[] FormulaTriggerChars = ['=', '+', '-', '@', '\t', '\r'];

    /// <summary>
    /// Builds a UTF-8 with BOM CSV payload that opens cleanly in Microsoft Excel
    /// while neutralizing CSV formula injection.
    /// </summary>
    public static byte[] BuildCsv<T>(
        IEnumerable<T> rows,
        IReadOnlyList<string> headers,
        Func<T, IReadOnlyList<string?>> rowSelector)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(EscapeCell)));

        foreach (var row in rows)
        {
            var cells = rowSelector(row);
            sb.AppendLine(string.Join(",", cells.Select(EscapeCell)));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    public static string EscapeCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";

        var sanitized = value;
        if (FormulaTriggerChars.Contains(sanitized[0]))
        {
            sanitized = "'" + sanitized;
        }

        sanitized = sanitized.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
        sanitized = sanitized.Replace("\"", "\"\"");
        return $"\"{sanitized}\"";
    }
}
