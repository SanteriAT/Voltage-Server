using System.Text;

namespace VoltageServer.Data;

/// <summary>Minimal RFC 4180 CSV reader/writer (same format as the Android app's files).</summary>
public static class Csv
{
    public static List<Dictionary<string, string>> ReadFile(string path) =>
        File.Exists(path) ? ReadText(File.ReadAllText(path, Encoding.UTF8)) : [];

    /// <summary>Parses CSV text with a header row into one dictionary per row.</summary>
    public static List<Dictionary<string, string>> ReadText(string text)
    {
        var rows = Parse(text);
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim().TrimStart('﻿')).ToArray();
        var result = new List<Dictionary<string, string>>();
        foreach (var row in rows.Skip(1))
        {
            if (row.Count == 1 && row[0].Length == 0) continue;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Length; i++) map[header[i]] = i < row.Count ? row[i] : "";
            result.Add(map);
        }
        return result;
    }

    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': inQuotes = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                default: field.Append(c); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    /// <summary>Writes the file atomically (temp file + replace) so a crash never leaves half a file.</summary>
    public static void WriteFile(string path, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToText(header, rows), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public static string ToText(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', header.Select(Escape))).Append('\n');
        foreach (var r in rows) sb.Append(string.Join(',', r.Select(Escape))).Append('\n');
        return sb.ToString();
    }

    private static string Escape(string v) =>
        v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
}
