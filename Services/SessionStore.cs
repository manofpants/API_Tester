using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApiTester.Services;

public sealed class SavedHeader
{
    public bool Enabled { get; set; } = true;
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

/// <summary>A complete request as it appears in the editor (used by history and cURL import).</summary>
public sealed class SavedRequest
{
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = string.Empty;
    public List<SavedHeader> Headers { get; set; } = new();
    public string Body { get; set; } = string.Empty;
    public string AuthMode { get; set; } = "None";
    public string BearerToken { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string ApiKeyLocation { get; set; } = "Header";
}

/// <summary>One open request tab as saved between runs (responses are not saved).</summary>
public sealed class SavedTab
{
    public SavedRequest Request { get; set; } = new();
}

public sealed class HistoryEntry
{
    public SavedRequest Request { get; set; } = new();
    public DateTime TimestampUtc { get; set; }
    public int? StatusCode { get; set; }
    public string? ReasonPhrase { get; set; }
    public long ElapsedMilliseconds { get; set; }

    [JsonIgnore] public string Method => Request.Method;
    [JsonIgnore] public string Url => Request.Url;

    [JsonIgnore]
    public string StatusDisplay =>
        StatusCode is { } code ? $"{code} {ReasonPhrase}".Trim() : "Error";

    [JsonIgnore]
    public string DetailDisplay =>
        $"{StatusDisplay} · {ElapsedMilliseconds} ms · {TimestampUtc.ToLocalTime():MMM d, h:mm tt}";
}

public sealed class SavedSession
{
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = string.Empty;
    public List<SavedHeader> Headers { get; set; } = new();
    public string Body { get; set; } = string.Empty;
    public string AuthMode { get; set; } = "None";
    public string BearerToken { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string ApiKeyLocation { get; set; } = "Header";

    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public string? WindowState { get; set; }
    public double? RequestSectionHeight { get; set; }
    public double? ResponseSectionHeight { get; set; }
    public string Theme { get; set; } = "ocean";
    public List<string> UrlHistory { get; set; } = new();
    public List<HistoryEntry> History { get; set; } = new();

    // Open request tabs. The request fields above always mirror the active tab, so a session
    // saved before tabs existed (Tabs empty) opens as a single tab built from those fields.
    public List<SavedTab> Tabs { get; set; } = new();
    public int ActiveTabIndex { get; set; }
}

public static class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static string FilePath
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ApiTester");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "session.json");
        }
    }

    public static SavedSession? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<SavedSession>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(SavedSession session)
    {
        try
        {
            var json = JsonSerializer.Serialize(session, JsonOptions);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // Persistence is best-effort; don't crash the app.
        }
    }
}
