using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ApiTester.Services;

public sealed class CurlParseResult
{
    public SavedRequest? Request { get; init; }
    public string? Error { get; init; }
    public bool Success => Request is not null;
}

/// <summary>Converts between this app's requests and cURL command lines.</summary>
public static class CurlConverter
{
    private static readonly string[] SupportedMethods = { "GET", "POST", "PUT", "PATCH", "DELETE" };

    // Short options that consume a value (the rest are treated as plain flags).
    private const string ShortOptionsWithValue = "XHduAbeFomTxwcKrzDEYyCt";

    // Long options that consume a value, so their value is not mistaken for the URL.
    private static readonly HashSet<string> LongOptionsWithValue = new(StringComparer.Ordinal)
    {
        "--request", "--header", "--data", "--data-raw", "--data-binary", "--data-ascii",
        "--data-urlencode", "--json", "--user", "--cookie", "--user-agent", "--url",
        "--referer", "--form", "--form-string", "--output", "--max-time", "--connect-timeout",
        "--proxy", "--proxy-user", "--cert", "--key", "--cacert", "--capath", "--write-out",
        "--upload-file", "--retry", "--retry-delay", "--limit-rate", "--resolve", "--connect-to",
        "--interface", "--dns-servers", "--cookie-jar", "--config", "--dump-header", "--stderr",
        "--trace", "--trace-ascii", "--oauth2-bearer", "--aws-sigv4", "--range", "--time-cond",
        "--ciphers", "--expect100-timeout", "--retry-max-time", "--max-redirs"
    };

    // ------------------------------------------------------------------
    // Build: request -> curl command
    // ------------------------------------------------------------------

    public static string BuildCommand(ApiRequest request)
    {
        var method = request.Method.ToUpperInvariant();
        var allowsBody = method is "POST" or "PUT" or "PATCH" or "DELETE";

        var lines = new List<string> { $"curl {Quote(EffectiveUrl(request))}" };

        if (method != "GET")
            lines.Add($"-X {method}");

        foreach (var (key, value) in BuildHeaders(request, allowsBody))
            lines.Add($"-H {Quote($"{key}: {value}")}");

        if (allowsBody)
            lines.Add($"--data-raw {Quote(request.Body ?? string.Empty)}");

        return string.Join(" \\\n  ", lines);
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string EffectiveUrl(ApiRequest request)
    {
        var url = request.Url.Trim();
        if (request.AuthMode == AuthMode.ApiKey &&
            request.ApiKeyLocation == ApiKeyLocation.Query &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return HttpRequestService.ApplyApiKeyQuery(uri, request).AbsoluteUri;
        }

        return url;
    }

    /// <summary>Mirrors what HttpRequestService actually puts on the wire.</summary>
    private static List<(string Key, string Value)> BuildHeaders(ApiRequest request, bool allowsBody)
    {
        var headers = new List<(string, string)>();
        var skipAuthorization = request.AuthMode == AuthMode.Bearer;
        var skipApiKeyHeaders = request.AuthMode == AuthMode.ApiKey &&
                                request.ApiKeyLocation == ApiKeyLocation.Header;

        foreach (var (key, value) in request.Headers)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            var name = key.Trim();

            if (skipAuthorization && name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                continue;

            if (skipApiKeyHeaders &&
                (name.Equals(HttpRequestService.ApiKeyHeaderName, StringComparison.OrdinalIgnoreCase) ||
                 name.Equals(HttpRequestService.ApiSecretHeaderName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (HttpRequestService.IsContentHeader(name))
                continue;

            headers.Add((name, value));
        }

        switch (request.AuthMode)
        {
            case AuthMode.Bearer when !string.IsNullOrWhiteSpace(request.BearerToken):
                headers.Add(("Authorization", $"Bearer {request.BearerToken.Trim()}"));
                break;

            case AuthMode.ApiKey when request.ApiKeyLocation == ApiKeyLocation.Header:
                if (!string.IsNullOrWhiteSpace(request.ApiKey))
                    headers.Add((HttpRequestService.ApiKeyHeaderName, request.ApiKey.Trim()));
                if (!string.IsNullOrWhiteSpace(request.ApiSecret))
                    headers.Add((HttpRequestService.ApiSecretHeaderName, request.ApiSecret));
                break;
        }

        if (allowsBody)
        {
            var contentType = request.Headers
                .FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                .Value;

            if (string.IsNullOrWhiteSpace(contentType))
                contentType = "application/json";

            headers.Add(("Content-Type", contentType));
        }

        return headers;
    }

    // ------------------------------------------------------------------
    // Parse: curl command -> request
    // ------------------------------------------------------------------

    public static CurlParseResult Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Fail("Paste a cURL command first.");

        var input = text.Trim();

        // "Copy as cURL (cmd)" from browsers escapes everything with ^ and uses Windows quoting rules.
        var windowsArgv = Regex.IsMatch(input, @"\^\r?\n") ||
                          Regex.IsMatch(input, @"^curl(\.exe)?\s+\^""", RegexOptions.IgnoreCase);
        var powerShell = !windowsArgv &&
                         (Regex.IsMatch(input, @"^curl\.exe\b", RegexOptions.IgnoreCase) ||
                          Regex.IsMatch(input, @"`\r?\n"));

        if (windowsArgv)
            input = StripCarets(input);

        if (!TryTokenize(input, windowsArgv, powerShell, out var tokens))
            return Fail("The command has an unterminated quote.");

        var index = 0;
        while (index < tokens.Count && tokens[index] is "$" or ">")
            index++;

        if (index >= tokens.Count ||
            !Path.GetFileNameWithoutExtension(tokens[index]).Equals("curl", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("That doesn't look like a cURL command. It should start with \"curl\".");
        }

        index++;

        string? explicitMethod = null;
        var headFlag = false;
        var useGet = false;
        var jsonFlag = false;
        string? bearer = null;
        var urls = new List<string>();
        var headers = new List<(string Key, string Value)>();
        var dataPieces = new List<string>();
        var cookies = new List<string>();

        string? Apply(string name, string? value)
        {
            switch (name)
            {
                case "--request":
                    explicitMethod = value!.Trim().ToUpperInvariant();
                    break;

                case "--header":
                    if (ParseHeader(value!) is { } header)
                        headers.Add(header);
                    break;

                case "--data":
                case "--data-ascii":
                case "--data-binary":
                    if (value!.StartsWith('@'))
                        return "Reading request data from a file (@file) isn't supported. Paste the data inline instead.";
                    dataPieces.Add(value);
                    break;

                case "--data-raw":
                    dataPieces.Add(value!);
                    break;

                case "--data-urlencode":
                    var encoded = EncodeDataUrlEncode(value!);
                    if (encoded is null)
                        return "Reading request data from a file (@file) isn't supported. Paste the data inline instead.";
                    dataPieces.Add(encoded);
                    break;

                case "--json":
                    if (value!.StartsWith('@'))
                        return "Reading request data from a file (@file) isn't supported. Paste the data inline instead.";
                    dataPieces.Add(value);
                    jsonFlag = true;
                    break;

                case "--user":
                    var credentials = value!.Contains(':') ? value : value + ":";
                    headers.Add(("Authorization",
                        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials))));
                    break;

                case "--cookie":
                    if (value!.Contains('='))
                        cookies.Add(value.Trim());
                    break;

                case "--user-agent":
                    headers.Add(("User-Agent", value!));
                    break;

                case "--referer":
                    headers.Add(("Referer", value!));
                    break;

                case "--url":
                    urls.Add(value!);
                    break;

                case "--form":
                case "--form-string":
                    return "Multipart form data (-F) isn't supported yet.";

                case "--oauth2-bearer":
                    bearer = value!.Trim();
                    break;

                case "--get":
                    useGet = true;
                    break;

                case "--head":
                    headFlag = true;
                    break;
            }

            return null;
        }

        for (; index < tokens.Count; index++)
        {
            var token = tokens[index];

            if (token.Length < 2 || token[0] != '-')
            {
                urls.Add(token);
                continue;
            }

            var options = new List<(string Name, string? Value)>();

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var equals = token.IndexOf('=');
                var name = equals > 0 ? token[..equals] : token;
                var value = equals > 0 ? token[(equals + 1)..] : null;

                if (LongOptionsWithValue.Contains(name) && value is null)
                {
                    if (index + 1 >= tokens.Count)
                        return Fail($"{name} needs a value.");
                    value = tokens[++index];
                }

                options.Add((name, value));
            }
            else
            {
                for (var c = 1; c < token.Length; c++)
                {
                    var letter = token[c];
                    if (ShortOptionsWithValue.Contains(letter))
                    {
                        var value = c + 1 < token.Length ? token[(c + 1)..] : null;
                        if (value is null)
                        {
                            if (index + 1 >= tokens.Count)
                                return Fail($"-{letter} needs a value.");
                            value = tokens[++index];
                        }

                        options.Add((ShortToLong(letter), value));
                        break;
                    }

                    options.Add((ShortToLong(letter), null));
                }
            }

            foreach (var (name, value) in options)
            {
                var problem = Apply(name, value);
                if (problem is not null)
                    return Fail(problem);
            }
        }

        if (urls.Count == 0)
            return Fail("No URL was found in the cURL command.");

        var url = urls[0].Trim();
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "http://" + url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Fail($"\"{url}\" isn't a valid http:// or https:// URL.");
        }

        var body = dataPieces.Count > 0 ? string.Join("&", dataPieces) : null;
        if (useGet && body is not null)
        {
            url += (url.Contains('?') ? "&" : "?") + body;
            body = null;
        }

        var method = explicitMethod ?? (headFlag ? "HEAD" : body is not null ? "POST" : "GET");
        if (!SupportedMethods.Contains(method))
        {
            return Fail($"The {method} method isn't supported by this app (GET, POST, PUT, PATCH, and DELETE only).");
        }

        if (cookies.Count > 0)
            headers.Add(("Cookie", string.Join("; ", cookies)));

        bool HasHeader(string name) =>
            headers.Any(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (jsonFlag)
        {
            if (!HasHeader("Content-Type"))
                headers.Add(("Content-Type", "application/json"));
            if (!HasHeader("Accept"))
                headers.Add(("Accept", "application/json"));
        }

        // curl sends form-urlencoded when -d is used without an explicit Content-Type.
        if (body is not null && !HasHeader("Content-Type"))
            headers.Add(("Content-Type", "application/x-www-form-urlencoded"));

        // A bearer Authorization header belongs on the Auth tab (Bearer mode skips that header row).
        for (var i = headers.Count - 1; i >= 0; i--)
        {
            if (headers[i].Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) &&
                headers[i].Value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                bearer ??= headers[i].Value["Bearer ".Length..].Trim();
                headers.RemoveAt(i);
            }
        }

        return new CurlParseResult
        {
            Request = new SavedRequest
            {
                Method = method,
                Url = url,
                Body = body ?? string.Empty,
                AuthMode = bearer is null ? "None" : "Bearer",
                BearerToken = bearer ?? string.Empty,
                Headers = headers
                    .Select(h => new SavedHeader { Enabled = true, Key = h.Key, Value = h.Value })
                    .ToList()
            }
        };
    }

    private static CurlParseResult Fail(string message) => new() { Error = message };

    private static string ShortToLong(char letter) => letter switch
    {
        'X' => "--request",
        'H' => "--header",
        'd' => "--data",
        'u' => "--user",
        'b' => "--cookie",
        'A' => "--user-agent",
        'e' => "--referer",
        'F' => "--form",
        'G' => "--get",
        'I' => "--head",
        _ => "-" + letter
    };

    private static (string Key, string Value)? ParseHeader(string raw)
    {
        var colon = raw.IndexOf(':');
        if (colon > 0)
        {
            var key = raw[..colon].Trim();
            var value = raw[(colon + 1)..].Trim();

            // "Name:" with no value asks curl to remove the header, so there is nothing to import.
            return key.Length == 0 || value.Length == 0 ? null : (key, value);
        }

        // "Name;" means "send this header with an empty value".
        if (raw.EndsWith(';') && raw.Length > 1)
            return (raw[..^1].Trim(), string.Empty);

        return null;
    }

    private static string? EncodeDataUrlEncode(string value)
    {
        var equals = value.IndexOf('=');
        if (equals >= 0)
        {
            var name = value[..equals];
            var content = FormBodyCodec.EncodeComponent(value[(equals + 1)..]);
            return name.Length == 0 ? content : $"{name}={content}";
        }

        // name@file or @file reads from disk.
        return value.Contains('@') ? null : FormBodyCodec.EncodeComponent(value);
    }

    // ------------------------------------------------------------------
    // Tokenizer (bash, cmd, and PowerShell style command lines)
    // ------------------------------------------------------------------

    private static string StripCarets(string input)
    {
        var builder = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] != '^')
            {
                builder.Append(input[i]);
                continue;
            }

            if (i + 1 >= input.Length)
                break;

            if (input[i + 1] == '\r' && i + 2 < input.Length && input[i + 2] == '\n')
            {
                i += 2;
                continue;
            }

            if (input[i + 1] == '\n')
            {
                i++;
                continue;
            }

            builder.Append(input[i + 1]);
            i++;
        }

        return builder.ToString();
    }

    private static bool IsNewlineAt(string input, int index) =>
        index < input.Length &&
        (input[index] == '\n' ||
         (input[index] == '\r' && index + 1 < input.Length && input[index + 1] == '\n'));

    private static int SkipNewline(string input, int index) =>
        input[index] == '\r' ? index + 2 : index + 1;

    private static bool TryTokenize(string input, bool windowsArgv, bool powerShell, out List<string> tokens)
    {
        var result = new List<string>();
        tokens = result;

        var current = new StringBuilder();
        var inToken = false;
        var i = 0;

        void Flush()
        {
            if (!inToken)
                return;

            result.Add(current.ToString());
            current.Clear();
            inToken = false;
        }

        while (i < input.Length)
        {
            var c = input[i];

            if (char.IsWhiteSpace(c))
            {
                Flush();
                i++;
                continue;
            }

            // Line continuation: \ (bash) or ` (PowerShell) right before a line break.
            if (((c == '\\' && !windowsArgv) || (c == '`' && powerShell)) && IsNewlineAt(input, i + 1))
            {
                i = SkipNewline(input, i + 1);
                continue;
            }

            if (c == '\'')
            {
                inToken = true;
                i++;
                var closed = false;
                while (i < input.Length)
                {
                    if (input[i] == '\'')
                    {
                        if (powerShell && i + 1 < input.Length && input[i + 1] == '\'')
                        {
                            current.Append('\'');
                            i += 2;
                            continue;
                        }

                        closed = true;
                        i++;
                        break;
                    }

                    current.Append(input[i]);
                    i++;
                }

                if (!closed)
                    return false;
                continue;
            }

            if (c == '"')
            {
                inToken = true;
                i++;
                var closed = false;
                while (i < input.Length)
                {
                    var d = input[i];
                    if (d == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }

                    if (windowsArgv && d == '\\')
                    {
                        // Windows rules: backslashes only matter right before a quote.
                        var run = 0;
                        while (i + run < input.Length && input[i + run] == '\\')
                            run++;

                        if (i + run < input.Length && input[i + run] == '"')
                        {
                            current.Append('\\', run / 2);
                            if (run % 2 == 1)
                            {
                                current.Append('"');
                                i += run + 1;
                            }
                            else
                            {
                                i += run;
                            }

                            continue;
                        }

                        current.Append('\\', run);
                        i += run;
                        continue;
                    }

                    if (!windowsArgv && d == '\\' && i + 1 < input.Length)
                    {
                        var next = input[i + 1];
                        if (next is '"' or '\\' or '$' or '`')
                        {
                            current.Append(next);
                            i += 2;
                            continue;
                        }

                        if (IsNewlineAt(input, i + 1))
                        {
                            i = SkipNewline(input, i + 1);
                            continue;
                        }
                    }

                    current.Append(d);
                    i++;
                }

                if (!closed)
                    return false;
                continue;
            }

            // $'...' (ANSI-C quoting), which browsers use for bodies with special characters.
            if (c == '$' && i + 1 < input.Length && input[i + 1] == '\'' && !windowsArgv)
            {
                inToken = true;
                i += 2;
                var closed = false;
                while (i < input.Length)
                {
                    var d = input[i];
                    if (d == '\'')
                    {
                        closed = true;
                        i++;
                        break;
                    }

                    if (d == '\\' && i + 1 < input.Length)
                    {
                        i = AppendAnsiEscape(input, i, current);
                        continue;
                    }

                    current.Append(d);
                    i++;
                }

                if (!closed)
                    return false;
                continue;
            }

            if (c == '\\' && !windowsArgv)
            {
                inToken = true;
                if (i + 1 < input.Length)
                {
                    current.Append(input[i + 1]);
                    i += 2;
                }
                else
                {
                    i++;
                }

                continue;
            }

            inToken = true;
            current.Append(c);
            i++;
        }

        Flush();
        return true;
    }

    /// <summary>Handles one backslash escape inside $'...' and returns the next read position.</summary>
    private static int AppendAnsiEscape(string input, int slashIndex, StringBuilder output)
    {
        var escape = input[slashIndex + 1];
        var next = slashIndex + 2;

        switch (escape)
        {
            case 'n': output.Append('\n'); return next;
            case 'r': output.Append('\r'); return next;
            case 't': output.Append('\t'); return next;
            case 'a': output.Append('\a'); return next;
            case 'b': output.Append('\b'); return next;
            case 'f': output.Append('\f'); return next;
            case 'v': output.Append('\v'); return next;
            case 'e':
            case 'E': output.Append('\u001b'); return next;
            case '\\': output.Append('\\'); return next;
            case '\'': output.Append('\''); return next;
            case '"': output.Append('"'); return next;
            case '?': output.Append('?'); return next;

            case 'x':
            case 'u':
            case 'U':
            {
                var maxDigits = escape == 'x' ? 2 : escape == 'u' ? 4 : 8;
                var value = 0;
                var digits = 0;
                while (digits < maxDigits && next < input.Length && Uri.IsHexDigit(input[next]))
                {
                    value = value * 16 + Convert.ToInt32(input[next].ToString(), 16);
                    next++;
                    digits++;
                }

                if (digits == 0)
                {
                    output.Append('\\').Append(escape);
                    return slashIndex + 2;
                }

                // \xHH is a byte in curl-style output, which for our purposes is the same code point.
                if (value is >= 0 and <= 0x10FFFF && !(value is >= 0xD800 and <= 0xDFFF))
                    output.Append(char.ConvertFromUtf32(value));
                return next;
            }

            case >= '0' and <= '7':
            {
                var value = 0;
                var digits = 0;
                next = slashIndex + 1;
                while (digits < 3 && next < input.Length && input[next] is >= '0' and <= '7')
                {
                    value = value * 8 + (input[next] - '0');
                    next++;
                    digits++;
                }

                output.Append((char)value);
                return next;
            }

            default:
                output.Append('\\').Append(escape);
                return next;
        }
    }
}
