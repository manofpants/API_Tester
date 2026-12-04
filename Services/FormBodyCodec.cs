using System.Text;

namespace ApiTester.Services;

/// <summary>Encodes and decodes application/x-www-form-urlencoded bodies.</summary>
public static class FormBodyCodec
{
    public static string EncodeComponent(string? value) =>
        Uri.EscapeDataString(value ?? string.Empty);

    public static string DecodeComponent(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch
        {
            return value;
        }
    }

    public static string Encode(IEnumerable<(string Key, string Value)> fields)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in fields)
        {
            if (builder.Length > 0)
                builder.Append('&');

            builder.Append(EncodeComponent(key));
            builder.Append('=');
            builder.Append(EncodeComponent(value));
        }

        return builder.ToString();
    }

    public static List<(string Key, string Value)> Decode(string? body)
    {
        var fields = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(body))
            return fields;

        foreach (var segment in body.Trim().Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = segment.IndexOf('=');
            if (equals < 0)
            {
                fields.Add((DecodeComponent(segment), string.Empty));
                continue;
            }

            fields.Add((
                DecodeComponent(segment[..equals]),
                DecodeComponent(segment[(equals + 1)..])));
        }

        return fields;
    }
}
