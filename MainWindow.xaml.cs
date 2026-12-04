using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ApiTester.Models;
using ApiTester.Services;

namespace ApiTester;

public partial class MainWindow : Window
{
    private const int MaxUrlHistory = 20;
    private const int MaxRequestHistory = 50;
    private const int MaxTabs = 30;

    private readonly HttpRequestService _httpService = new();
    private readonly UpdateService _updateService = new();
    private readonly ObservableCollection<HeaderItem> _headers = new();
    // Form fields reuse HeaderItem: it's just an enabled flag plus a key and value.
    private readonly ObservableCollection<HeaderItem> _formFields = new();
    private readonly ObservableCollection<string> _urlHistory = new();
    private readonly ObservableCollection<HistoryEntry> _history = new();
    private readonly ObservableCollection<RequestTabState> _tabs = new();
    private RequestTabState? _activeTab;
    // True while the editor is being filled from a tab, so edit events don't write back into it.
    private bool _switchingTab;
    // True while code is moving data between the form grid and the raw body text.
    private bool _syncingForm;
    // MinWidth from the XAML, and how much the window grew to fit the history panel.
    private double _baseMinWidth;
    private double _historyWindowGrowth;
    private bool _sessionReady;
    private bool _updateBusy;
    private string _themeId = AppThemes.Default.Id;
    private UpdateCheckResult? _pendingUpdate;

    public MainWindow()
    {
        InitializeComponent();
        _baseMinWidth = MinWidth;
        Title = $"API Tester v{UpdateService.GetCurrentVersion()}";
#if DEBUG
        // Debug builds are what runs between releases (the published exe is a Release build),
        // so flag them in the title bar to make it clear this isn't a released version.
        Title += " (in development - unreleased changes)";
#endif
        HistoryList.ItemsSource = _history;
        _history.CollectionChanged += (_, _) => RefreshHistoryPanel();
        HeadersGrid.ItemsSource = _headers;
        _headers.CollectionChanged += Headers_CollectionChanged;
        FormFieldsGrid.ItemsSource = _formFields;
        _formFields.CollectionChanged += FormFields_CollectionChanged;
        UrlBox.ItemsSource = _urlHistory;
        TabStripList.ItemsSource = _tabs;
        UrlBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => UpdateActiveTabTitle()));
        MethodCombo.SelectionChanged += (_, _) => UpdateActiveTabTitle();
        var loadedSession = LoadSessionOrDefaults();
        UpdateAuthPanels();
        ApplyTheme(AppThemes.GetById(_themeId));
        RefreshBodyHighlighting();
        BodyEditor.TextChanged += (_, _) =>
        {
            RefreshBodyHighlighting();
            LoadFormFieldsFromBody();
        };
        LoadFormFieldsFromBody();
        UpdateBodyMode();
        InitializeTabs(loadedSession);
        _sessionReady = true;
        Deactivated += (_, _) => PersistSession();
        Loaded += async (_, _) => await CheckForUpdatesAsync(silent: true);
    }

    private void SeedDefaultHeaders()
    {
        _headers.Add(new HeaderItem { Enabled = true, Key = "Accept", Value = "application/json" });
        _headers.Add(new HeaderItem { Enabled = true, Key = "Content-Type", Value = "application/json" });
    }

    private SavedSession? LoadSessionOrDefaults()
    {
        var session = SessionStore.Load();
        if (session is null)
        {
            SeedDefaultHeaders();
            ApplyTheme(AppThemes.Default);
            return null;
        }

        _themeId = string.IsNullOrWhiteSpace(session.Theme) ? AppThemes.Default.Id : session.Theme;
        ApplyWindowLayout(session);

        SelectMethod(session.Method);
        LoadUrlHistory(session.UrlHistory);
        LoadRequestHistory(session.History);
        UrlBox.Text = session.Url ?? string.Empty;
        BodyEditor.Text = session.Body ?? string.Empty;
        BearerTokenBox.Text = session.BearerToken ?? string.Empty;
        ApiKeyBox.Text = session.ApiKey ?? string.Empty;
        ApiSecretBox.Text = session.ApiSecret ?? string.Empty;
        ApiKeyLocationCombo.SelectedIndex =
            string.Equals(session.ApiKeyLocation, "Query", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        AuthNone.IsChecked = false;
        AuthBearer.IsChecked = false;
        AuthApiKey.IsChecked = false;
        switch (session.AuthMode)
        {
            case "Bearer":
                AuthBearer.IsChecked = true;
                break;
            case "ApiKey":
                AuthApiKey.IsChecked = true;
                break;
            default:
                AuthNone.IsChecked = true;
                break;
        }

        _headers.Clear();
        if (session.Headers is { Count: > 0 })
        {
            foreach (var header in session.Headers)
            {
                _headers.Add(new HeaderItem
                {
                    Enabled = header.Enabled,
                    Key = header.Key ?? string.Empty,
                    Value = header.Value ?? string.Empty
                });
            }
        }
        else
        {
            SeedDefaultHeaders();
        }

        return session;
    }

    private void ApplyWindowLayout(SavedSession session)
    {
        if (session.WindowWidth is > 0)
            Width = Math.Max(MinWidth, session.WindowWidth.Value);
        if (session.WindowHeight is > 0)
            Height = Math.Max(MinHeight, session.WindowHeight.Value);

        if (session.WindowLeft is not null && session.WindowTop is not null)
        {
            var left = session.WindowLeft.Value;
            var top = session.WindowTop.Value;
            if (IsOnScreen(left, top, Width, Height))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }

        if (string.Equals(session.WindowState, "Maximized", StringComparison.OrdinalIgnoreCase))
            WindowState = WindowState.Maximized;

        if (session.RequestSectionHeight is > 0 && session.ResponseSectionHeight is > 0)
        {
            // Restore the saved split as proportions (star weights), not fixed pixels, so the
            // request, response, and history frames always fill the window when it is resized.
            RequestSectionRow.Height = new GridLength(session.RequestSectionHeight.Value, GridUnitType.Star);
            ResponseSectionRow.Height = new GridLength(session.ResponseSectionHeight.Value, GridUnitType.Star);
        }
    }

    private static bool IsOnScreen(double left, double top, double width, double height)
    {
        var workArea = SystemParameters.VirtualScreenLeft;
        var workTop = SystemParameters.VirtualScreenTop;
        var workWidth = SystemParameters.VirtualScreenWidth;
        var workHeight = SystemParameters.VirtualScreenHeight;

        var right = left + width;
        var bottom = top + height;

        // Require at least part of the title bar area to be visible.
        return right > workArea + 40 &&
               left < workArea + workWidth - 40 &&
               bottom > workTop + 40 &&
               top < workTop + workHeight - 40;
    }

    private void SelectMethod(string? method)
    {
        var target = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        for (var i = 0; i < MethodCombo.Items.Count; i++)
        {
            if (MethodCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Content?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                MethodCombo.SelectedIndex = i;
                return;
            }
        }

        MethodCombo.SelectedIndex = 0;
    }

    private SavedSession CaptureSession()
    {
        CommitGridEdits();

        var methodItem = MethodCombo.SelectedItem as ComboBoxItem;
        var authMode = "None";
        if (AuthBearer.IsChecked == true)
            authMode = "Bearer";
        else if (AuthApiKey.IsChecked == true)
            authMode = "ApiKey";

        var restore = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        return new SavedSession
        {
            Method = methodItem?.Content?.ToString() ?? "GET",
            Url = UrlBox.Text ?? string.Empty,
            Body = BodyEditor.Text ?? string.Empty,
            AuthMode = authMode,
            BearerToken = BearerTokenBox.Text ?? string.Empty,
            ApiKey = ApiKeyBox.Text ?? string.Empty,
            ApiSecret = ApiSecretBox.Text ?? string.Empty,
            ApiKeyLocation = ApiKeyLocationCombo.SelectedIndex == 1 ? "Query" : "Header",
            // Don't save the extra width that was added to fit the history panel.
            WindowWidth = WindowState == WindowState.Normal
                ? Math.Max(_baseMinWidth, restore.Width - _historyWindowGrowth)
                : restore.Width,
            WindowHeight = restore.Height,
            WindowLeft = restore.Left,
            WindowTop = restore.Top,
            WindowState = WindowState.ToString(),
            RequestSectionHeight = RequestSectionRow.ActualHeight > 0
                ? RequestSectionRow.ActualHeight
                : RequestSectionRow.Height.IsAbsolute ? RequestSectionRow.Height.Value : null,
            ResponseSectionHeight = ResponseSectionRow.ActualHeight > 0
                ? ResponseSectionRow.ActualHeight
                : ResponseSectionRow.Height.IsAbsolute ? ResponseSectionRow.Height.Value : null,
            Theme = _themeId,
            UrlHistory = _urlHistory.ToList(),
            History = _history.ToList(),
            Tabs = BuildSavedTabs(),
            ActiveTabIndex = Math.Max(0, _activeTab is null ? 0 : _tabs.IndexOf(_activeTab)),
            Headers = _headers.Select(h => new SavedHeader
            {
                Enabled = h.Enabled,
                Key = h.Key ?? string.Empty,
                Value = h.Value ?? string.Empty
            }).ToList()
        };
    }

    private void LoadUrlHistory(IEnumerable<string>? urls)
    {
        _urlHistory.Clear();
        if (urls is null)
            return;

        foreach (var url in urls
                     .Where(u => !string.IsNullOrWhiteSpace(u))
                     .Select(u => u.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Take(MaxUrlHistory))
        {
            _urlHistory.Add(url);
        }
    }

    private void RememberUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        var trimmed = url.Trim();
        // Editing the history list can drop the ComboBox's selected item, which clears its text.
        // Keep the text the user has so the request still has its URL.
        var editorText = UrlBox.Text;
        for (var i = _urlHistory.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_urlHistory[i], trimmed, StringComparison.OrdinalIgnoreCase))
                _urlHistory.RemoveAt(i);
        }

        _urlHistory.Insert(0, trimmed);
        while (_urlHistory.Count > MaxUrlHistory)
            _urlHistory.RemoveAt(_urlHistory.Count - 1);

        if (UrlBox.Text != editorText)
            UrlBox.Text = editorText;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(
            _themeId,
            themeId =>
            {
                _themeId = themeId;
                ApplyTheme(AppThemes.GetById(themeId));
                PersistSession();
            },
            AppThemes.GetById(_themeId))
        {
            Owner = this
        };

        settings.ShowDialog();
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy)
            return;

        if (_pendingUpdate is { UpdateAvailable: true, DownloadUrl: not null })
        {
            await InstallPendingUpdateAsync(_pendingUpdate);
            return;
        }

        await CheckForUpdatesAsync(silent: false);
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updateBusy)
            return;

        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        if (!silent)
            UpdateButton.Content = "Checking…";

        try
        {
            var result = await _updateService.CheckForUpdatesAsync();
            if (!result.Succeeded)
            {
                SetUpdateButtonIdle();
                if (!silent)
                {
                    ThemedMessageWindow.Show(
                        this,
                        "Updates",
                        "Update check failed",
                        result.ErrorMessage ?? "Could not check for updates.",
                        AppThemes.GetById(_themeId));
                }

                return;
            }

            if (result.UpdateAvailable)
            {
                _pendingUpdate = result;
                SetUpdateButtonReady(result.LatestVersion);
                return;
            }

            SetUpdateButtonIdle();
            if (!silent)
            {
                // Newer release exists but no downloadable asset matched (shouldn't say "up to date").
                if (!string.IsNullOrWhiteSpace(result.LatestVersion) &&
                    !string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    ThemedMessageWindow.Show(
                        this,
                        "Updates",
                        "Update found, but download is unavailable",
                        result.ErrorMessage,
                        AppThemes.GetById(_themeId));
                }
                else
                {
                    ThemedMessageWindow.Show(
                        this,
                        "Updates",
                        "You're up to date",
                        $"API Tester v{result.CurrentVersion} is the latest version.",
                        AppThemes.GetById(_themeId));
                }
            }
        }
        catch (Exception ex)
        {
            SetUpdateButtonIdle();
            if (!silent)
            {
                ThemedMessageWindow.Show(
                    this,
                    "Updates",
                    "Update check failed",
                    ex.Message,
                    AppThemes.GetById(_themeId));
            }
        }
        finally
        {
            _updateBusy = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task InstallPendingUpdateAsync(UpdateCheckResult update)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
            return;

        var confirm = new UpdateConfirmWindow(update, AppThemes.GetById(_themeId))
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
            return;

        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        PersistSession();

        try
        {
            var progress = new Progress<string>(status => UpdateButton.Content = status);
            await _updateService.ApplyUpdateAsync(update.DownloadUrl, progress);
            // Helper process is already running and waiting for this PID to exit.
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Update failed: {ex.Message}",
                "Update app",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            SetUpdateButtonReady(update.LatestVersion);
            UpdateButton.IsEnabled = true;
            _updateBusy = false;
        }
    }

    private void SetUpdateButtonIdle()
    {
        _pendingUpdate = null;
        UpdateButton.Content = "Check for updates";
        UpdateButton.Background = (Brush)FindResource("ControlBackgroundBrush");
        UpdateButton.Foreground = (Brush)FindResource("PrimaryTextBrush");
        UpdateButton.BorderBrush = (Brush)FindResource("ControlBorderBrush");
        UpdateButton.BorderThickness = new Thickness(1);
        UpdateButton.ToolTip = $"Current version v{UpdateService.GetCurrentVersion()}";
    }

    private void SetUpdateButtonReady(string? latestVersion)
    {
        UpdateButton.Content = "Update app";
        UpdateButton.Background = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27));
        UpdateButton.Foreground = Brushes.White;
        UpdateButton.BorderThickness = new Thickness(0);
        UpdateButton.ToolTip = string.IsNullOrWhiteSpace(latestVersion)
            ? "An update is ready to download"
            : $"Update to v{latestVersion}";
    }

    private void ApplyTheme(AppTheme theme)
    {
        SetBrush("WindowBackgroundBrush", theme.WindowBackground);
        SetBrush("PanelBackgroundBrush", theme.PanelBackground);
        SetBrush("SurfaceBackgroundBrush", theme.SurfaceBackground);
        SetBrush("StatusBackgroundBrush", theme.StatusBackground);
        SetBrush("PrimaryTextBrush", theme.PrimaryText);
        SetBrush("SecondaryTextBrush", theme.SecondaryText);
        SetBrush("AccentBrush", theme.Accent);
        SetBrush("AccentTextBrush", theme.AccentText);
        SetBrush("BorderBrushTheme", theme.Border);
        SetBrush("SplitterBrush", theme.Splitter);
        SetBrush("ControlBackgroundBrush", theme.ControlBackground);
        SetBrush("ControlBorderBrush", theme.ControlBorder);

        // Override system brushes used by leftover default control chrome.
        Resources[SystemColors.WindowBrushKey] = theme.ControlBackgroundBrush;
        Resources[SystemColors.WindowTextBrushKey] = theme.PrimaryTextBrush;
        Resources[SystemColors.ControlBrushKey] = theme.ControlBackgroundBrush;
        Resources[SystemColors.ControlTextBrushKey] = theme.PrimaryTextBrush;
        Resources[SystemColors.ControlLightBrushKey] = theme.SurfaceBackgroundBrush;
        Resources[SystemColors.ControlLightLightBrushKey] = theme.PanelBackgroundBrush;
        Resources[SystemColors.ControlDarkBrushKey] = theme.BorderBrush;
        Resources[SystemColors.GrayTextBrushKey] = theme.SecondaryTextBrush;
        Resources[SystemColors.HighlightBrushKey] = theme.AccentBrush;
        Resources[SystemColors.HighlightTextBrushKey] = theme.AccentTextBrush;

        Background = theme.WindowBackgroundBrush;
        SendButton.Background = theme.AccentBrush;
        SendButton.Foreground = theme.AccentTextBrush;
        BodyEditor.Foreground = theme.PrimaryTextBrush;
        BodyEditor.Background = Brushes.Transparent;
        BodyEditor.LineNumbersForeground = theme.SecondaryTextBrush;
        ResponseBodyEditor.Foreground = theme.PrimaryTextBrush;
        ResponseBodyEditor.Background = Brushes.Transparent;
        ResponseBodyEditor.LineNumbersForeground = theme.SecondaryTextBrush;

        if (_pendingUpdate is { UpdateAvailable: true })
            SetUpdateButtonReady(_pendingUpdate.LatestVersion);
        else
            SetUpdateButtonIdle();

        RefreshBodyHighlighting();
        RefreshResponseHighlighting();
    }

    private void RefreshResponseHighlighting()
    {
        if (ResponseBodyEditor is null || string.IsNullOrWhiteSpace(ResponseBodyEditor.Text))
            return;

        ResponseBodyEditor.SyntaxHighlighting = SyntaxHighlighting.ForBody(
            ResponseBodyEditor.Text,
            contentType: null,
            dark: AppThemes.GetById(_themeId).IsDark);
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private void PersistSession()
    {
        if (!_sessionReady)
            return;

        SessionStore.Save(CaptureSession());
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter &&
            (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = SendAsync();
            return;
        }

        // Esc stops the active tab's in-flight request (it keeps its normal meaning when nothing is sending).
        if (e.Key == Key.Escape && _activeTab is { IsSending: true } sendingTab)
        {
            e.Handled = true;
            sendingTab.SendCts?.Cancel();
            return;
        }

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
        if (!ctrl || alt)
            return;

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.T when !shift:
                e.Handled = true;
                AddNewTab();
                break;
            case Key.W when !shift:
                e.Handled = true;
                if (_activeTab is not null)
                    CloseTab(_activeTab);
                break;
            case Key.Tab:
                e.Handled = true;
                CycleTab(shift ? -1 : 1);
                break;
        }
    }

    private void SendButton_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private void CancelRequestButton_Click(object sender, RoutedEventArgs e) => _activeTab?.SendCts?.Cancel();

    private void AddHeader_Click(object sender, RoutedEventArgs e)
    {
        var item = new HeaderItem { Enabled = true, Key = string.Empty, Value = string.Empty };
        _headers.Add(item);
        HeadersGrid.SelectedItem = item;
        HeadersGrid.ScrollIntoView(item);
        HeadersGrid.CurrentCell = new DataGridCellInfo(item, HeadersGrid.Columns[1]);
        HeadersGrid.BeginEdit();
        PersistSession();
    }

    private void DeleteHeaderRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element)
            return;

        // The DataGrid "new item" placeholder isn't a real header row.
        if (element.DataContext is not HeaderItem item)
        {
            e.Handled = true;
            return;
        }

        HeadersGrid.CancelEdit();
        _headers.Remove(item);
        PersistSession();
        e.Handled = true;
    }

    private void AuthMode_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAuthPanels();
        PersistSession();
    }

    private void UpdateAuthPanels()
    {
        if (BearerPanel is null || ApiKeyPanel is null)
            return;

        BearerPanel.Visibility = AuthBearer.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApiKeyPanel.Visibility = AuthApiKey.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async Task SendAsync()
    {
        // Each tab sends independently: switching tabs mid-request is fine, and the
        // response lands on the tab that sent it.
        var tab = _activeTab;
        if (tab is null || tab.IsSending)
            return;

        var cts = new CancellationTokenSource();
        tab.IsSending = true;
        tab.SendCts = cts;
        tab.LastResponse = null;
        ShowTabResponse(tab);
        UpdateSendState();

        try
        {
            RememberUrl(UrlBox.Text);
            PersistSession();
            var snapshot = CaptureRequest();
            var request = BuildRequest();
            var response = await _httpService.SendAsync(request, cts.Token);

            tab.LastResponse = response;
            if (ReferenceEquals(tab, _activeTab))
                RenderResponse(response);

            if (!response.IsCancelled)
                RecordHistory(snapshot, response);
        }
        finally
        {
            cts.Dispose();
            tab.SendCts = null;
            tab.IsSending = false;
            if (ReferenceEquals(tab, _activeTab))
                UpdateSendState();
        }
    }

    private void UpdateSendState()
    {
        var sending = _activeTab?.IsSending == true;
        SendButton.IsEnabled = !sending;
        CancelRequestButton.Visibility = sending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearResponseView()
    {
        ResponseBodyEditor.Text = string.Empty;
        ResponseBodyEditor.SyntaxHighlighting = null;
        ResponseHeadersBox.Text = string.Empty;
    }

    // Shows a tab's response state (sending, last response, or the empty "Ready" state).
    private void ShowTabResponse(RequestTabState tab)
    {
        if (tab.IsSending)
        {
            ResponseStatusText.Text = "Sending…";
            ClearResponseView();
        }
        else if (tab.LastResponse is { } response)
        {
            RenderResponse(response);
        }
        else
        {
            ResponseStatusText.Text = "Ready";
            ClearResponseView();
        }
    }

    private void CommitGridEdits()
    {
        // Commit any in-progress DataGrid edit so reads see the latest values.
        HeadersGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        HeadersGrid.CommitEdit(DataGridEditingUnit.Row, true);
        FormFieldsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FormFieldsGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private ApiRequest BuildRequest()
    {
        var methodItem = MethodCombo.SelectedItem as ComboBoxItem;
        var method = methodItem?.Content?.ToString() ?? "GET";

        var headers = _headers
            .Where(h => h.Enabled && !string.IsNullOrWhiteSpace(h.Key))
            .Select(h => (h.Key.Trim(), h.Value ?? string.Empty))
            .ToList();

        var authMode = AuthMode.None;
        if (AuthBearer.IsChecked == true)
            authMode = AuthMode.Bearer;
        else if (AuthApiKey.IsChecked == true)
            authMode = AuthMode.ApiKey;

        var apiKeyLocation = ApiKeyLocation.Header;
        if (ApiKeyLocationCombo.SelectedIndex == 1)
            apiKeyLocation = ApiKeyLocation.Query;

        return new ApiRequest
        {
            Method = method,
            Url = UrlBox.Text?.Trim() ?? string.Empty,
            Headers = headers,
            Body = BodyEditor.Text,
            AuthMode = authMode,
            BearerToken = BearerTokenBox.Text,
            ApiKey = ApiKeyBox.Text,
            ApiSecret = ApiSecretBox.Text,
            ApiKeyLocation = apiKeyLocation
        };
    }

    private void RefreshBodyHighlighting()
    {
        if (BodyEditor is null)
            return;

        BodyEditor.SyntaxHighlighting = SyntaxHighlighting.ForBody(
            BodyEditor.Text,
            contentType: null,
            dark: AppThemes.GetById(_themeId).IsDark);
    }

    private void RenderResponse(ApiResponse response)
    {
        ResponseStatusText.Text = response.StatusText;

        if (response.IsError)
        {
            ResponseBodyEditor.SyntaxHighlighting = null;
            ResponseBodyEditor.Text = response.Body;
            ResponseHeadersBox.Text = string.Empty;
            return;
        }

        var formatted = JsonFormatter.TryPrettyPrint(response.Body, response.ContentType);
        ResponseBodyEditor.SyntaxHighlighting = SyntaxHighlighting.ForBody(
            formatted,
            response.ContentType,
            dark: AppThemes.GetById(_themeId).IsDark);
        ResponseBodyEditor.Text = formatted;
        ResponseHeadersBox.Text = string.Join(
            Environment.NewLine,
            response.Headers.Select(h => $"{h.Key}: {h.Value}"));
    }

    // ------------------------------------------------------------------
    // Form-urlencoded body editor
    // ------------------------------------------------------------------

    private void Headers_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (HeaderItem item in e.OldItems)
                item.PropertyChanged -= HeaderItem_PropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (HeaderItem item in e.NewItems)
                item.PropertyChanged += HeaderItem_PropertyChanged;
        }

        UpdateBodyMode();
    }

    private void HeaderItem_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateBodyMode();

    private void FormFields_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (HeaderItem item in e.OldItems)
                item.PropertyChanged -= FormField_PropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (HeaderItem item in e.NewItems)
                item.PropertyChanged += FormField_PropertyChanged;
        }

        SyncFormToBody();
    }

    private void FormField_PropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncFormToBody();

    /// <summary>Writes the enabled form fields into the raw body text (URL-encoded).</summary>
    private void SyncFormToBody()
    {
        if (_syncingForm)
            return;

        _syncingForm = true;
        try
        {
            BodyEditor.Text = FormBodyCodec.Encode(_formFields
                .Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key))
                .Select(f => (f.Key.Trim(), f.Value ?? string.Empty)));
        }
        finally
        {
            _syncingForm = false;
        }
    }

    /// <summary>Rebuilds the form grid from the raw body text whenever the text changes.</summary>
    private void LoadFormFieldsFromBody()
    {
        if (_syncingForm)
            return;

        _syncingForm = true;
        try
        {
            _formFields.Clear();
            foreach (var (key, value) in FormBodyCodec.Decode(BodyEditor.Text))
                _formFields.Add(new HeaderItem { Enabled = true, Key = key, Value = value });
        }
        finally
        {
            _syncingForm = false;
        }
    }

    private bool IsFormContentType()
    {
        var header = _headers.FirstOrDefault(h =>
            h.Enabled && h.Key.Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase));

        return header?.Value.TrimStart()
            .StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == true;
    }

    private void UpdateBodyMode()
    {
        // Radio buttons raise Checked during InitializeComponent, before later elements exist.
        if (BodyModeBar is null || FormBodyPanel is null || RawBodyBorder is null || FormViewRadio is null)
            return;

        var isForm = IsFormContentType();
        BodyModeBar.Visibility = isForm ? Visibility.Visible : Visibility.Collapsed;

        var showForm = isForm && FormViewRadio.IsChecked == true;
        FormBodyPanel.Visibility = showForm ? Visibility.Visible : Visibility.Collapsed;
        RawBodyBorder.Visibility = showForm ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BodyView_Changed(object sender, RoutedEventArgs e) => UpdateBodyMode();

    private void AddFormField_Click(object sender, RoutedEventArgs e)
    {
        var item = new HeaderItem { Enabled = true, Key = string.Empty, Value = string.Empty };
        _formFields.Add(item);
        FormFieldsGrid.SelectedItem = item;
        FormFieldsGrid.ScrollIntoView(item);
        FormFieldsGrid.CurrentCell = new DataGridCellInfo(item, FormFieldsGrid.Columns[1]);
        FormFieldsGrid.BeginEdit();
    }

    private void DeleteFormRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element)
            return;

        if (element.DataContext is not HeaderItem item)
        {
            e.Handled = true;
            return;
        }

        FormFieldsGrid.CancelEdit();
        _formFields.Remove(item);
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Capture / apply a whole request (used by history and cURL import)
    // ------------------------------------------------------------------

    private SavedRequest CaptureRequest()
    {
        CommitGridEdits();

        var methodItem = MethodCombo.SelectedItem as ComboBoxItem;
        var authMode = "None";
        if (AuthBearer.IsChecked == true)
            authMode = "Bearer";
        else if (AuthApiKey.IsChecked == true)
            authMode = "ApiKey";

        return new SavedRequest
        {
            Method = methodItem?.Content?.ToString() ?? "GET",
            Url = UrlBox.Text?.Trim() ?? string.Empty,
            Body = BodyEditor.Text ?? string.Empty,
            AuthMode = authMode,
            BearerToken = BearerTokenBox.Text ?? string.Empty,
            ApiKey = ApiKeyBox.Text ?? string.Empty,
            ApiSecret = ApiSecretBox.Text ?? string.Empty,
            ApiKeyLocation = ApiKeyLocationCombo.SelectedIndex == 1 ? "Query" : "Header",
            Headers = _headers.Select(h => new SavedHeader
            {
                Enabled = h.Enabled,
                Key = h.Key ?? string.Empty,
                Value = h.Value ?? string.Empty
            }).ToList()
        };
    }

    private void ApplyRequest(SavedRequest request)
    {
        SelectMethod(request.Method);
        UrlBox.Text = request.Url ?? string.Empty;
        BodyEditor.Text = request.Body ?? string.Empty;
        BearerTokenBox.Text = request.BearerToken ?? string.Empty;
        ApiKeyBox.Text = request.ApiKey ?? string.Empty;
        ApiSecretBox.Text = request.ApiSecret ?? string.Empty;
        ApiKeyLocationCombo.SelectedIndex =
            string.Equals(request.ApiKeyLocation, "Query", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        switch (request.AuthMode)
        {
            case "Bearer":
                AuthBearer.IsChecked = true;
                break;
            case "ApiKey":
                AuthApiKey.IsChecked = true;
                break;
            default:
                AuthNone.IsChecked = true;
                break;
        }

        _headers.Clear();
        foreach (var header in request.Headers ?? new List<SavedHeader>())
        {
            _headers.Add(new HeaderItem
            {
                Enabled = header.Enabled,
                Key = header.Key ?? string.Empty,
                Value = header.Value ?? string.Empty
            });
        }

        UpdateAuthPanels();
        PersistSession();
    }

    // ------------------------------------------------------------------
    // Request tabs
    // ------------------------------------------------------------------

    private static SavedRequest CreateBlankRequest() => new()
    {
        Headers = new List<SavedHeader>
        {
            new() { Enabled = true, Key = "Accept", Value = "application/json" },
            new() { Enabled = true, Key = "Content-Type", Value = "application/json" }
        }
    };

    private void InitializeTabs(SavedSession? session)
    {
        _tabs.Clear();
        RequestTabState active;

        _switchingTab = true;
        try
        {
            if (session?.Tabs is { Count: > 0 } saved)
            {
                foreach (var savedTab in saved.Take(MaxTabs))
                    _tabs.Add(new RequestTabState(savedTab?.Request ?? CreateBlankRequest()));

                active = _tabs[Math.Clamp(session.ActiveTabIndex, 0, _tabs.Count - 1)];
                ApplyRequest(active.Request);
            }
            else
            {
                // First run, or a session saved before tabs existed: the editor already holds the request.
                active = new RequestTabState(CaptureRequest());
                _tabs.Add(active);
            }

            _activeTab = active;
            TabStripList.SelectedItem = active;
        }
        finally
        {
            _switchingTab = false;
        }

        UpdateSendState();
        TabStripList.ScrollIntoView(active);
    }

    private List<SavedTab> BuildSavedTabs()
    {
        // The active tab's live values are in the editor, so refresh its saved copy first.
        if (_activeTab is not null && _tabs.Contains(_activeTab))
            _activeTab.Request = CaptureRequest();

        return _tabs.Select(tab => new SavedTab { Request = tab.Request }).ToList();
    }

    private void SwitchToTab(RequestTabState tab)
    {
        if (ReferenceEquals(tab, _activeTab))
            return;

        // Keep the outgoing tab's edits (unless that tab was just closed).
        if (_activeTab is not null && _tabs.Contains(_activeTab))
            _activeTab.Request = CaptureRequest();

        _activeTab = tab;
        _switchingTab = true;
        try
        {
            ApplyRequest(tab.Request);
            ShowTabResponse(tab);
        }
        finally
        {
            _switchingTab = false;
        }

        UpdateSendState();
        TabStripList.ScrollIntoView(tab);
    }

    private void UpdateActiveTabTitle()
    {
        if (_switchingTab || _activeTab is null)
            return;

        var method = (MethodCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
        _activeTab.SetTarget(method, UrlBox.Text);
    }

    private bool CanAddTab()
    {
        if (_tabs.Count < MaxTabs)
            return true;

        ThemedMessageWindow.Show(
            this,
            "Tabs",
            "Too many tabs open",
            $"You can have up to {MaxTabs} tabs open. Close one to open another.",
            AppThemes.GetById(_themeId));
        return false;
    }

    private void AddNewTab() => OpenTab(CreateBlankRequest());

    private void OpenTab(SavedRequest request)
    {
        if (!CanAddTab())
            return;

        var tab = new RequestTabState(request);
        _tabs.Add(tab);
        TabStripList.SelectedItem = tab;
    }

    // Opens a request in a tab: reuses the active tab when it is still untouched, otherwise a new one.
    private void OpenInTab(SavedRequest request)
    {
        if (_activeTab is { IsSending: false } tab && ActiveTabIsBlank())
        {
            tab.LastResponse = null;
            ApplyRequest(request);
            tab.SetTarget(request.Method, request.Url);
            ShowTabResponse(tab);
            return;
        }

        OpenTab(request);
    }

    private bool ActiveTabIsBlank() =>
        string.IsNullOrWhiteSpace(UrlBox.Text) &&
        !RequestHasContent() &&
        string.IsNullOrWhiteSpace(BearerTokenBox.Text) &&
        string.IsNullOrWhiteSpace(ApiKeyBox.Text) &&
        string.IsNullOrWhiteSpace(ApiSecretBox.Text);

    private void CloseTab(RequestTabState tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        tab.SendCts?.Cancel();

        if (_tabs.Count == 1)
        {
            // Closing the last tab leaves a fresh blank one.
            var blank = new RequestTabState(CreateBlankRequest());
            _tabs.Add(blank);
            TabStripList.SelectedItem = blank;
            _tabs.Remove(tab);
        }
        else if (ReferenceEquals(tab, _activeTab))
        {
            var neighbor = _tabs[index + 1 < _tabs.Count ? index + 1 : index - 1];
            _tabs.Remove(tab);
            TabStripList.SelectedItem = neighbor;
        }
        else
        {
            _tabs.Remove(tab);
        }

        PersistSession();
    }

    private void CycleTab(int direction)
    {
        if (_activeTab is null || _tabs.Count < 2)
            return;

        var index = (_tabs.IndexOf(_activeTab) + direction + _tabs.Count) % _tabs.Count;
        TabStripList.SelectedItem = _tabs[index];
    }

    private void TabStripList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TabStripList.SelectedItem is RequestTabState tab)
            SwitchToTab(tab);
    }

    private void NewTabButton_Click(object sender, RoutedEventArgs e) => AddNewTab();

    // The "+" sits right after the last tab. Once the tabs fill the bar, the strip stops growing
    // (and scrolls) so the "+" stays visible at the right edge.
    private void TabBarWidthProbe_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var room = TabBarWidthProbe.ActualWidth - NewTabButton.Width - NewTabButton.Margin.Left;
        TabStripList.MaxWidth = Math.Max(0, room);
    }

    private void TabCloseButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: RequestTabState tab })
            CloseTab(tab);
    }

    private void TabStripList_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
            return;

        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(TabStripList, source) is ListBoxItem { DataContext: RequestTabState tab })
        {
            e.Handled = true;
            CloseTab(tab);
        }
    }

    // The strip scrolls sideways when there are more tabs than fit; let the wheel do it.
    private void TabStripList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = FindDescendant<ScrollViewer>(TabStripList);
        if (viewer is null || viewer.ScrollableWidth <= 0)
            return;

        viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            var nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Request history
    // ------------------------------------------------------------------

    private void LoadRequestHistory(IEnumerable<HistoryEntry>? entries)
    {
        _history.Clear();
        if (entries is null)
            return;

        foreach (var entry in entries.Where(entry => entry?.Request is not null).Take(MaxRequestHistory))
            _history.Add(entry);
    }

    private void RecordHistory(SavedRequest snapshot, ApiResponse response)
    {
        // Skip requests that never left the app (for example, a missing URL).
        if (string.IsNullOrWhiteSpace(snapshot.Url))
            return;

        _history.Insert(0, new HistoryEntry
        {
            Request = snapshot,
            TimestampUtc = DateTime.UtcNow,
            StatusCode = response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            ElapsedMilliseconds = response.ElapsedMilliseconds
        });

        while (_history.Count > MaxRequestHistory)
            _history.RemoveAt(_history.Count - 1);

        PersistSession();
    }

    private void HistoryToggleButton_Changed(object sender, RoutedEventArgs e) =>
        SetHistoryPanelVisible(HistoryToggleButton.IsChecked == true);

    private void SetHistoryPanelVisible(bool visible)
    {
        HistoryToggleButton.IsChecked = visible;
        HistoryPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        // Keep the request area usable: make room for the panel, and give the space back when it closes.
        var extra = HistoryPanel.Width + HistoryPanel.Margin.Left;
        MinWidth = visible ? _baseMinWidth + extra : _baseMinWidth;

        if (WindowState == WindowState.Normal)
        {
            if (visible)
            {
                if (ActualWidth < MinWidth)
                {
                    _historyWindowGrowth = MinWidth - ActualWidth;
                    Width = MinWidth;
                }
            }
            else if (_historyWindowGrowth > 0)
            {
                Width = Math.Max(_baseMinWidth, ActualWidth - _historyWindowGrowth);
                _historyWindowGrowth = 0;
            }
        }

        if (visible)
            RefreshHistoryPanel();
    }

    private void RefreshHistoryPanel()
    {
        if (HistoryPanel is null)
            return;

        var hasItems = _history.Count > 0;
        HistoryEmptyText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        HistoryClearButton.IsEnabled = hasItems;
        HistorySubtitle.Text = hasItems
            ? $"{_history.Count} saved request{(_history.Count == 1 ? string.Empty : "s")}. Double-click one to open it in a tab."
            : "Requests you send are saved here.";
        UpdateHistorySelectionButtons();
    }

    private void UpdateHistorySelectionButtons()
    {
        if (HistoryLoadButton is null)
            return;

        var hasSelection = HistoryList.SelectedItem is HistoryEntry;
        HistoryLoadButton.IsEnabled = hasSelection;
        HistoryRemoveButton.IsEnabled = hasSelection;
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateHistorySelectionButtons();

    private void HistoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(HistoryList, source) is ListBoxItem)
        {
            LoadSelectedHistory();
        }
    }

    private void HistoryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            LoadSelectedHistory();
        }
        else if (e.Key == Key.Delete)
        {
            e.Handled = true;
            RemoveSelectedHistory();
        }
    }

    private void HistoryLoadButton_Click(object sender, RoutedEventArgs e) => LoadSelectedHistory();

    private void HistoryRemoveButton_Click(object sender, RoutedEventArgs e) => RemoveSelectedHistory();

    private void LoadSelectedHistory()
    {
        if (HistoryList.SelectedItem is HistoryEntry entry)
            OpenInTab(entry.Request);
    }

    private void RemoveSelectedHistory()
    {
        if (HistoryList.SelectedItem is not HistoryEntry entry)
            return;

        var index = HistoryList.SelectedIndex;
        _history.Remove(entry);

        if (_history.Count > 0)
            HistoryList.SelectedIndex = Math.Min(index, _history.Count - 1);

        PersistSession();
    }

    private void HistoryClearButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Remove all saved requests from history?",
            "Clear history",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        _history.Clear();
        PersistSession();
    }

    // ------------------------------------------------------------------
    // cURL copy / import
    // ------------------------------------------------------------------

    private async void CopyCurlButton_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdits();
        var command = CurlConverter.BuildCommand(BuildRequest());

        try
        {
            Clipboard.SetText(command);
        }
        catch (Exception ex)
        {
            ThemedMessageWindow.Show(
                this,
                "cURL",
                "Couldn't copy to the clipboard",
                ex.Message,
                AppThemes.GetById(_themeId));
            return;
        }

        CopyCurlButton.Content = "Copied!";
        await Task.Delay(1500);
        CopyCurlButton.Content = "Copy";
    }

    private void ImportCurlButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportCurlWindow(AppThemes.GetById(_themeId))
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true || dialog.ImportedRequest is null)
            return;

        // The import opens in its own tab (or the current one if it is still blank), so nothing is overwritten.
        OpenInTab(dialog.ImportedRequest);
    }

    private bool RequestHasContent() =>
        !string.IsNullOrWhiteSpace(BodyEditor.Text) ||
        _headers.Any(h => !IsDefaultHeader(h));

    private static bool IsDefaultHeader(HeaderItem header) =>
        header.Enabled &&
        string.Equals(header.Value?.Trim(), "application/json", StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(header.Key?.Trim(), "Accept", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(header.Key?.Trim(), "Content-Type", StringComparison.OrdinalIgnoreCase));

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        PersistSession();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _httpService.Dispose();
        _updateService.Dispose();
        base.OnClosed(e);
    }
}
