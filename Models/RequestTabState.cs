using System.ComponentModel;
using System.Runtime.CompilerServices;
using ApiTester.Services;

namespace ApiTester.Models;

/// <summary>
/// One open request tab: its request, its last response, and whether it is mid-send.
/// The active tab's live values are in the editor controls; they are copied into
/// <see cref="Request"/> when the tab is switched away from or the session is saved.
/// </summary>
public sealed class RequestTabState : INotifyPropertyChanged
{
    private const int MaxTitleLength = 30;

    private SavedRequest _request = new();
    private string _method = "GET";
    private string _url = string.Empty;

    public RequestTabState()
    {
    }

    public RequestTabState(SavedRequest request)
    {
        Request = request;
    }

    public SavedRequest Request
    {
        get => _request;
        set
        {
            _request = value ?? new SavedRequest();
            SetTarget(_request.Method, _request.Url);
        }
    }

    public ApiResponse? LastResponse { get; set; }
    public bool IsSending { get; set; }
    public CancellationTokenSource? SendCts { get; set; }

    public string Title
    {
        get
        {
            var url = _url.Trim();
            if (url.Length == 0)
                return "New request";

            var title = $"{(string.IsNullOrWhiteSpace(_method) ? "GET" : _method)} {DescribeUrl(url)}";
            return title.Length <= MaxTitleLength ? title : title[..(MaxTitleLength - 1)] + "…";
        }
    }

    public string ToolTipText
    {
        get
        {
            var url = _url.Trim();
            return url.Length == 0 ? "New request" : $"{_method} {url}";
        }
    }

    /// <summary>Updates the title from the editor's current method and URL.</summary>
    public void SetTarget(string? method, string? url)
    {
        var newMethod = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim();
        var newUrl = url ?? string.Empty;
        if (newMethod == _method && newUrl == _url)
            return;

        _method = newMethod;
        _url = newUrl;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ToolTipText));
    }

    // "https://host/v2/identity/token?x=1" -> "/v2/identity/token" (or "host" when there is no path).
    private static string DescribeUrl(string url)
    {
        var rest = url;
        var scheme = rest.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            rest = rest[(scheme + 3)..];

        var end = rest.IndexOfAny(new[] { '?', '#' });
        if (end >= 0)
            rest = rest[..end];

        var slash = rest.IndexOf('/');
        if (slash < 0)
            return rest.Length == 0 ? url : rest;

        var path = rest[slash..];
        return path.Length <= 1 ? rest[..slash] : path;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
