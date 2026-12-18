using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.IO;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MuvieRemote.Console.Models;
using MuvieRemote.Shared;

namespace MuvieRemote.Console;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ComputerDevice> _devices = new();
    private readonly ObservableCollection<ComputerDevice> _filteredDevices = new();
    private readonly ObservableCollection<SessionListItem> _sessions = new();
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _refreshTimer = new();
    private readonly string _serverBaseUrl = LoadServerBaseUrl();

    private bool _isRefreshing;
    private bool _isCurrentDeviceClaimed;
    private string? _deviceToken;
    private string? _accountToken;
    private AccountAuthResponse? _account;
    private Guid? _activeSessionId;
    private bool _activeSessionCanControl;
    private int _remoteWidth;
    private int _remoteHeight;
    private readonly DispatcherTimer _frameTimer = new();
    private readonly string _requesterDeviceId =
        DeviceCredentials.GetOrCreateDeviceId();
    private DateTime _lastMouseSentUtc = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();

        ComputerItems.ItemsSource = _filteredDevices;
        DashboardDevices.ItemsSource = _devices;
        SessionItems.ItemsSource = _sessions;
        ServerUrlText.Text = _serverBaseUrl;
        CurrentDeviceIdText.Text = _requesterDeviceId;
        _frameTimer.Interval = TimeSpan.FromMilliseconds(700);
        _frameTimer.Tick += async (_, _) => await RefreshRemoteFrameAsync();

        Loaded += async (_, _) =>
        {
            if (IsLocalServerUrl(_serverBaseUrl))
            {
                try
                {
                    await StartInstalledServicesAsync(serverOnly: true);
                }
                catch (Exception ex) when (
                    ex is IOException or
                    InvalidOperationException or
                    Win32Exception)
                {
                    MessageBox.Show(
                        $"Could not start the local MUVIE server: {ex.Message}",
                        "MUVIE REMOTE",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }

            var accountWindow = new AccountWindow(_serverBaseUrl) { Owner = this };
            if (accountWindow.ShowDialog() != true ||
                accountWindow.Account == null)
            {
                Close();
                return;
            }

            _account = accountWindow.Account;
            _accountToken = _account.AccessToken;
            SignedInNameText.Text = _account.DisplayName;
            SignedInRoleText.Text = _account.Role;
            PersonalAccountIdText.Text = _account.PersonalId;
            WelcomeText.Text = $"Welcome, {_account.DisplayName}";

            try
            {
                await StartInstalledServicesAsync();
            }
            catch (Exception ex) when (
                ex is IOException or
                InvalidOperationException or
                Win32Exception)
            {
                MessageBox.Show(
                    $"Could not start the MUVIE Agent: {ex.Message}",
                    "MUVIE REMOTE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            AdminAccountManagementPanel.Visibility =
                _account.Role.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            await RefreshServerDevicesAsync();
            await RefreshServerSessionsAsync();
            _refreshTimer.Interval = TimeSpan.FromSeconds(10);
            _refreshTimer.Tick += async (_, _) =>
            {
                await RefreshServerDevicesAsync();
                await RefreshServerSessionsAsync();
            };
            _refreshTimer.Start();
        };

        Closing += (_, _) =>
        {
            _refreshTimer.Stop();
            _frameTimer.Stop();
            _httpClient.Dispose();
        };
    }

    private static async Task StartInstalledServicesAsync(bool serverOnly = false)
    {
        string installedLauncherPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MUVIE REMOTE",
            "Start-MuvieRemote.ps1");
        string packagedLauncherPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "Start-MuvieRemote.ps1"));
        string launcherPath = File.Exists(installedLauncherPath)
            ? installedLauncherPath
            : packagedLauncherPath;
        if (!File.Exists(launcherPath))
        {
            throw new FileNotFoundException(
                "The installed MUVIE service launcher is missing. Run the installer again.",
                launcherPath);
        }

        string installRoot = Path.GetDirectoryName(launcherPath)!;
        string powershellPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = powershellPath,
            WorkingDirectory = installRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-WindowStyle");
        startInfo.ArgumentList.Add("Hidden");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(launcherPath);
        if (serverOnly)
            startInfo.ArgumentList.Add("-ServerOnly");

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Windows could not start the MUVIE service launcher.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            string details = string.Join(
                Environment.NewLine,
                new[] { await standardError, await standardOutput }
                    .Where(output => !string.IsNullOrWhiteSpace(output))
                    .Select(output => output.Trim()));
            throw new InvalidOperationException(
                $"The MUVIE service launcher exited with code {process.ExitCode}." +
                (string.IsNullOrWhiteSpace(details)
                    ? ""
                    : $"{Environment.NewLine}{details}"));
        }

        await Task.WhenAll(standardOutput, standardError);
    }

    private static bool IsLocalServerUrl(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri))
            return false;

        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsureRequesterEnrollmentAsync()
    {
        try
        {
            _deviceToken = DeviceCredentials.LoadToken();
            for (int attempt = 0;
                 string.IsNullOrWhiteSpace(_deviceToken) && attempt < 20;
                 attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                _deviceToken = DeviceCredentials.LoadToken();
            }
        }
        catch (Exception ex)
        {
            _deviceToken = null;
            System.Diagnostics.Debug.WriteLine(
                $"Could not load this PC's protected Agent token: {ex.Message}");
        }
    }

    private async Task ClaimCurrentDeviceAsync()
    {
        if (string.IsNullOrWhiteSpace(_accountToken))
        {
            SessionStatusText.Text = "Sign in to link this PC to your account.";
            return;
        }

        try
        {
            _deviceToken = DeviceCredentials.LoadToken();
        }
        catch (Exception ex)
        {
            _deviceToken = null;
            System.Diagnostics.Debug.WriteLine(
                $"Could not load this PC's protected Agent token: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(_deviceToken))
        {
            await EnrollCurrentDeviceAsync();
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/devices/claim");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            request.Headers.Add("X-Muvie-Device-Token", _deviceToken);
            request.Content = JsonContent.Create(new { DeviceId = _requesterDeviceId });

            using var response = await _httpClient.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                _isCurrentDeviceClaimed = true;
                return;
            }

            _isCurrentDeviceClaimed = false;
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                await EnrollCurrentDeviceAsync();
            }
            else
            {
                string error = await response.Content.ReadAsStringAsync();
                SessionStatusText.Text =
                    $"Could not link this PC to your account: {error}";
            }
        }
        catch (Exception ex)
        {
            SessionStatusText.Text = $"Could not link this PC: {ex.Message}";
        }
    }

    private async Task EnrollCurrentDeviceAsync()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{_serverBaseUrl}/api/devices/enroll");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _accountToken);
        request.Content = JsonContent.Create(new
        {
            DeviceId = _requesterDeviceId,
            Name = Environment.MachineName
        });

        using var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            string error = await response.Content.ReadAsStringAsync();
            SessionStatusText.Text =
                $"Could not enroll this PC: {error}";
            return;
        }

        var result = await response.Content.ReadFromJsonAsync<EnrollmentResponse>();
        if (string.IsNullOrWhiteSpace(result?.DeviceToken))
            throw new InvalidOperationException(
                "The server did not return this PC's device credential.");

        DeviceCredentials.SaveToken(result.DeviceToken);
        _deviceToken = result.DeviceToken;
        _isCurrentDeviceClaimed = true;
        SessionStatusText.Text =
            "This PC is linked to your account. Start the visible MUVIE Agent to enable remote support.";
    }

    private async Task RefreshServerDevicesAsync()
    {
        if (_isRefreshing || string.IsNullOrWhiteSpace(_accountToken))
            return;

        _isRefreshing = true;
        try
        {
            if (!_isCurrentDeviceClaimed)
                await ClaimCurrentDeviceAsync();

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/devices");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);

            using var response = await _httpClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                foreach (var device in _devices)
                    device.Status = "Offline";
                UpdateStatistics();
                return;
            }

            var serverDevices = await response.Content.ReadFromJsonAsync<List<ServerDeviceDto>>();
            if (serverDevices == null)
                return;

            var visibleDeviceIds = new HashSet<string>(
                serverDevices
                    .Where(device => !string.IsNullOrWhiteSpace(device.DeviceId))
                    .Select(device => device.DeviceId!),
                StringComparer.OrdinalIgnoreCase);
            foreach (var staleDevice in _devices
                         .Where(device => !visibleDeviceIds.Contains(device.DeviceId))
                         .ToArray())
            {
                _devices.Remove(staleDevice);
            }

            foreach (var device in _devices)
                device.Status = "Offline";

            foreach (var serverDevice in serverDevices)
            {
                if (string.IsNullOrWhiteSpace(serverDevice.DeviceId))
                    continue;

                var existingDevice = _devices.FirstOrDefault(
                    d => d.DeviceId.Equals(serverDevice.DeviceId, StringComparison.OrdinalIgnoreCase));

                if (existingDevice == null)
                {
                    existingDevice = new ComputerDevice
                    {
                        DeviceId = serverDevice.DeviceId,
                        Name = serverDevice.Name ?? "Unknown computer",
                        Description = "Registered MUVIE Agent",
                        OperatingSystem = "Windows",
                        Status = "Offline",
                        AssignedUser = serverDevice.OwnerPersonalId ?? "Unclaimed",
                        LastSeenUtc = serverDevice.LastSeenUtc
                    };
                    _devices.Add(existingDevice);
                }

                existingDevice.Name = serverDevice.Name ?? existingDevice.Name;
                existingDevice.Status = serverDevice.Status ?? "Offline";
                existingDevice.AssignedUser =
                    serverDevice.OwnerPersonalId ?? "Unclaimed";
                existingDevice.LastSeenUtc = serverDevice.LastSeenUtc;
            }

            UpdateStatistics();
        }
        catch (Exception ex)
        {
            foreach (var device in _devices)
                device.Status = "Offline";
            SessionStatusText.Text = $"Cannot reach server: {ex.Message}";
            UpdateStatistics();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private async Task RefreshServerSessionsAsync()
    {
        if (string.IsNullOrWhiteSpace(_accountToken))
            return;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/sessions");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return;

            var sessions =
                await response.Content.ReadFromJsonAsync<List<ServerSessionDto>>();
            if (sessions == null)
                return;

            _sessions.Clear();
            foreach (var session in sessions)
            {
                _sessions.Add(new SessionListItem(
                    session.SessionId,
                    $"{session.RequesterName}  →  {session.TargetName}",
                    $"{session.Status}  •  {session.TargetDeviceId}",
                    session.CanControl));
            }

            ActiveSessionsText.Text = sessions.Count(session =>
                session.Status is "Pending" or "Approved").ToString();
        }
        catch (Exception ex)
        {
            SessionStatusText.Text = $"Could not load sessions: {ex.Message}";
        }
    }

    private void UpdateStatistics()
    {
        TotalComputersText.Text = _devices.Count.ToString();
        OnlineComputersText.Text = _devices.Count(d =>
            d.Status.Equals("Online", StringComparison.OrdinalIgnoreCase)).ToString();
    }

    private async void PromoteAccount_Click(object sender, RoutedEventArgs e)
    {
        string email = AccountPromotionEmailTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            AccountPromotionStatusText.Text = "Enter an account email.";
            return;
        }

        if (!string.Equals(
                _account?.Role,
                "Admin",
                StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(_accountToken))
        {
            AccountPromotionStatusText.Text =
                "Sign in with an Admin account to promote users.";
            return;
        }

        MessageBoxResult confirmation = MessageBox.Show(
            this,
            $"Promote {email} to Admin? This grants access to all PCs and sessions.",
            "Confirm Admin promotion",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        PromoteAccountButton.IsEnabled = false;
        AccountPromotionStatusText.Text = "Updating account role...";
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/admin/accounts/promote");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            request.Content = JsonContent.Create(new { Email = email });

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync();
                AccountPromotionStatusText.Text =
                    ReadServerMessage(body) ??
                    $"The server rejected the request ({(int)response.StatusCode}).";
                return;
            }

            AccountPromotionStatusText.Text =
                $"{email} now has the Admin role. They must sign in again to refresh their access.";
        }
        catch (HttpRequestException ex)
        {
            AccountPromotionStatusText.Text =
                $"Could not update the account role: {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            AccountPromotionStatusText.Text =
                "The account role request timed out. Check the account before retrying.";
        }
        finally
        {
            PromoteAccountButton.IsEnabled = true;
        }
    }

    private static string? ReadServerMessage(string responseBody)
    {
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("message", out var message))
                return message.GetString();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private async void AddComputer_Click(object sender, RoutedEventArgs e)
    {
        var window = new AddComputerWindow { Owner = this };
        if (window.ShowDialog() != true || window.CreatedDevice == null)
            return;

        var existingDevice = _devices.FirstOrDefault(d =>
            d.DeviceId.Equals(window.CreatedDevice.DeviceId, StringComparison.OrdinalIgnoreCase));

        if (existingDevice == null)
        {
            window.CreatedDevice.OperatingSystem = "Windows";
            window.CreatedDevice.AssignedUser = "Unassigned";
            window.CreatedDevice.Group = "General";
            _devices.Add(window.CreatedDevice);
        }

        ApplyFilters();
        UpdateStatistics();
        await RefreshServerDevicesAsync();

        MessageBox.Show(
            $"Computer registered.\nInstallation code: {window.PairingCode}\n\nThe Agent must be installed and enrolled to report status.",
            "MUVIE REMOTE",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void RemoveComputer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not string deviceId)
            return;

        var device = _devices.FirstOrDefault(d =>
            d.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
        if (device == null)
            return;

        var result = MessageBox.Show(
            $"Remove {device.Name} from this workspace?",
            "Remove Computer",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
            return;

        _devices.Remove(device);
        DeviceStore.Remove(deviceId);
        ApplyFilters();
        UpdateStatistics();
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string page)
            return;

        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ComputersPage.Visibility = page == "Computers" ? Visibility.Visible : Visibility.Collapsed;
        SessionsPage.Visibility = page == "Sessions" ? Visibility.Visible : Visibility.Collapsed;
        RequestsPage.Visibility = page == "Requests" ? Visibility.Visible : Visibility.Collapsed;
        TransfersPage.Visibility = page == "Transfers" ? Visibility.Visible : Visibility.Collapsed;
        ActivityPage.Visibility = page == "Activity" ? Visibility.Visible : Visibility.Collapsed;
        SecurityPage.Visibility = page == "Security" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        PageTitle.Text = page switch
        {
            "Computers" => "Computers",
            "Sessions" => "Remote Sessions",
            "Requests" => "Session Requests",
            "Transfers" => "File Transfer",
            "Activity" => "Activity Logs",
            "Security" => "Security",
            "Settings" => "Settings",
            _ => "Dashboard"
        };
    }

    private void ComputerSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilters();

    private void GlobalSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        string search =
            (GlobalSearch?.Text ?? "")
            + " " +
            (ComputerSearch?.Text ?? "");

        string[] terms = search.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        _filteredDevices.Clear();
        foreach (var device in _devices)
        {
            string haystack =
                $"{device.Name} {device.DeviceId} {device.Description} " +
                $"{device.OperatingSystem} {device.AssignedUser} {device.Status}";

            if (terms.Length == 0 ||
                terms.All(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                _filteredDevices.Add(device);
            }
        }
    }

    private async void StartRemoteViewer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_deviceToken))
        {
            await EnsureRequesterEnrollmentAsync();
        }

        if (string.IsNullOrWhiteSpace(_deviceToken) ||
            string.IsNullOrWhiteSpace(_accountToken))
        {
            MessageBox.Show(
                "Sign in and confirm that this PC's MUVIE Agent is running and connected to the configured server.",
                "MUVIE REMOTE",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string targetDeviceId = TargetDeviceIdTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDeviceId))
        {
            MessageBox.Show(
                "Enter the target PC's device ID.",
                "MUVIE REMOTE",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (targetDeviceId.Equals(_requesterDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                "You cannot request a session with this PC itself.",
                "MUVIE REMOTE",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            request.Content = JsonContent.Create(new
            {
                RequesterDeviceId = _requesterDeviceId,
                TargetDeviceId = targetDeviceId
            });

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                string error = await response.Content.ReadAsStringAsync();
                MessageBox.Show(error, "Session Request Failed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var session = await response.Content.ReadFromJsonAsync<CreateSessionResponse>();
            if (session == null)
                return;

            _activeSessionId = session.SessionId;
            _activeSessionCanControl = true;
            SessionStatusText.Text =
                $"Request sent to {targetDeviceId}. Waiting for approval on that PC...";
            RemoteFrame.Source = null;
            RemoteFrame.Focus();
            _frameTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not start the remote session:\n{ex.Message}",
                "MUVIE REMOTE",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ConnectSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SessionListItem session })
            return;

        _activeSessionId = session.SessionId;
        _activeSessionCanControl = session.CanControl;
        RemoteFrame.Source = null;
        SessionStatusText.Text = $"Opening session with {session.Summary}...";
        _frameTimer.Start();
    }

    private async Task RefreshRemoteFrameAsync()
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_accountToken))
            return;

        try
        {
            using var statusRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}");
            statusRequest.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            using var statusResponse = await _httpClient.SendAsync(statusRequest);
            if (!statusResponse.IsSuccessStatusCode)
            {
                SessionStatusText.Text =
                    $"Session status unavailable ({(int)statusResponse.StatusCode}).";
                return;
            }

            var status = await statusResponse.Content.ReadFromJsonAsync<SessionStatusResponse>();
            if (status == null)
                return;

            if (!status.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase))
            {
                SessionStatusText.Text = status.Status switch
                {
                    "Pending" => "Waiting for the target PC user to approve...",
                    "Rejected" => "The target PC user declined the request.",
                    "Expired" => "The session request expired.",
                    "Ended" => "The remote session ended.",
                    _ => $"Session status: {status.Status}"
                };

                if (status.Status is "Rejected" or "Expired" or "Ended")
                {
                    _frameTimer.Stop();
                    _activeSessionId = null;
                    _activeSessionCanControl = false;
                    RemoteFrame.Source = null;
                }

                return;
            }

            SessionStatusText.Text = "Connected. Remote session is active.";

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/frame");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return;

            var frame = await response.Content.ReadFromJsonAsync<FrameResponse>();
            if (frame == null || string.IsNullOrWhiteSpace(frame.PngBase64))
                return;

            _remoteWidth = frame.Width;
            _remoteHeight = frame.Height;

            byte[] bytes = Convert.FromBase64String(frame.PngBase64);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            RemoteFrame.Source = bitmap;
        }
        catch (Exception ex)
        {
            SessionStatusText.Text = $"Remote session error: {ex.Message}";
        }
    }

    private async void RemoteFrame_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        await SendRemoteInputAsync("mousemove", e);
    }

    private async void RemoteFrame_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        RemoteFrame.Focus();
        await SendRemoteInputAsync("mousedown", e, e.ChangedButton.ToString());
    }

    private async void RemoteFrame_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await SendRemoteInputAsync("mouseup", e, e.ChangedButton.ToString());
    }

    private async void RemoteFrame_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        await SendKeyInputAsync("keydown", e.Key);
    }

    private async void RemoteFrame_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        await SendKeyInputAsync("keyup", e.Key);
    }

    private async Task SendKeyInputAsync(
        string type,
        System.Windows.Input.Key key)
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_accountToken) ||
            !_activeSessionCanControl)
            return;

        int virtualKey = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/input");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            request.Content = JsonContent.Create(new
            {
                Type = type,
                X = 0,
                Y = 0,
                Data = virtualKey.ToString()
            });
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                SessionStatusText.Text =
                    $"Remote key input was rejected ({(int)response.StatusCode}).";
                if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or
                    System.Net.HttpStatusCode.Unauthorized or
                    System.Net.HttpStatusCode.Conflict)
                {
                    _activeSessionCanControl = false;
                }
            }
        }
        catch (HttpRequestException ex)
        {
            SessionStatusText.Text = $"Remote key input failed: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            SessionStatusText.Text = $"Remote key input timed out: {ex.Message}";
        }
    }

    private async void DisconnectRemoteSession_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_accountToken))
            return;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/end");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                SessionStatusText.Text =
                    $"Could not disconnect the session ({(int)response.StatusCode}).";
                return;
            }
        }
        catch (HttpRequestException ex)
        {
            SessionStatusText.Text = $"Could not disconnect the session: {ex.Message}";
            return;
        }
        catch (TaskCanceledException ex)
        {
            SessionStatusText.Text = $"Disconnect timed out: {ex.Message}";
            return;
        }

        _frameTimer.Stop();
        RemoteFrame.Source = null;
        _activeSessionId = null;
        _activeSessionCanControl = false;
    }

    private async Task SendRemoteInputAsync(
        string type,
        System.Windows.Input.MouseEventArgs e,
        string? data = null)
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_accountToken) ||
            !_activeSessionCanControl ||
            RemoteFrame.ActualWidth <= 0 ||
            RemoteFrame.ActualHeight <= 0)
            return;

        if (type == "mousemove")
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastMouseSentUtc).TotalMilliseconds < 40)
                return;
            _lastMouseSentUtc = now;
        }

        var point = e.GetPosition(RemoteFrame);
        int x;
        int y;
        if (_remoteWidth > 0 && _remoteHeight > 0)
        {
            double scale = Math.Min(
                RemoteFrame.ActualWidth / _remoteWidth,
                RemoteFrame.ActualHeight / _remoteHeight);
            double renderedWidth = _remoteWidth * scale;
            double renderedHeight = _remoteHeight * scale;
            double left = (RemoteFrame.ActualWidth - renderedWidth) / 2;
            double top = (RemoteFrame.ActualHeight - renderedHeight) / 2;
            double imageX = (point.X - left) / scale;
            double imageY = (point.Y - top) / scale;
            if (imageX < 0 || imageY < 0 ||
                imageX >= _remoteWidth || imageY >= _remoteHeight)
            {
                return;
            }

            x = (int)imageX;
            y = (int)imageY;
        }
        else
        {
            x = (int)point.X;
            y = (int)point.Y;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/input");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accountToken);
            request.Content = JsonContent.Create(new
            {
                Type = type,
                X = x,
                Y = y,
                Data = data
            });
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                SessionStatusText.Text =
                    $"Remote mouse input was rejected ({(int)response.StatusCode}).";
                if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or
                    System.Net.HttpStatusCode.Unauthorized or
                    System.Net.HttpStatusCode.Conflict)
                {
                    _activeSessionCanControl = false;
                }
            }
        }
        catch (HttpRequestException ex)
        {
            SessionStatusText.Text = $"Remote mouse input failed: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            SessionStatusText.Text = $"Remote mouse input timed out: {ex.Message}";
        }
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        await RefreshServerDevicesAsync();
        MessageBox.Show(
            "Reconnect attempt finished.",
            "MUVIE REMOTE",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void DemoAction_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "This operation requires an authenticated MUVIE Agent and server-side authorization.",
            "MUVIE REMOTE",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private sealed class EnrollmentResponse
    {
        public string? DeviceToken { get; set; }
    }

    private sealed class SessionStatusResponse
    {
        public string Status { get; set; } = "";
    }

    private sealed class CreateSessionResponse
    {
        public Guid SessionId { get; set; }
    }

    private sealed class FrameResponse
    {
        public string? PngBase64 { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class ServerDeviceDto
    {
        public string? DeviceId { get; set; }
        public string? Name { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public string? Status { get; set; }
        public string? OwnerPersonalId { get; set; }
    }

    private sealed class ServerSessionDto
    {
        public Guid SessionId { get; set; }
        public string RequesterName { get; set; } = "";
        public string RequesterDeviceId { get; set; } = "";
        public string TargetDeviceId { get; set; } = "";
        public string TargetName { get; set; } = "";
        public string Status { get; set; } = "";
        public bool CanControl { get; set; }
    }

    private sealed record SessionListItem(
        Guid SessionId,
        string Summary,
        string Details,
        bool CanControl);

    private static string LoadServerBaseUrl()
    {
        string? configured = Environment.GetEnvironmentVariable("MUVIE_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.TrimEnd('/');

        string settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MUVIE REMOTE",
            "server.url.txt");
        if (!File.Exists(settingsPath))
        {
            settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MuvieRemote",
                "server.url.txt");
        }

        string serverUrl = File.Exists(settingsPath)
            ? File.ReadAllText(settingsPath).Trim().TrimEnd('/')
            : "";
        return !string.IsNullOrWhiteSpace(serverUrl)
            ? serverUrl
            : "https://muvie-remote-server-production.up.railway.app";
    }

    private void CopyDeviceId_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_requesterDeviceId);
        MessageBox.Show(
            "Device ID copied. Share it with the person requesting a session.",
            "MUVIE REMOTE",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
