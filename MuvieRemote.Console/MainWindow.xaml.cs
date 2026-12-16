using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Http.Headers;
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
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _refreshTimer = new();
    private readonly string _serverBaseUrl = LoadServerBaseUrl();

    private bool _isRefreshing;
    private string? _requesterToken;
    private Guid? _activeSessionId;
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
        ServerUrlText.Text = _serverBaseUrl;
        CurrentDeviceIdText.Text = _requesterDeviceId;
        _frameTimer.Interval = TimeSpan.FromMilliseconds(700);
        _frameTimer.Tick += async (_, _) => await RefreshRemoteFrameAsync();

        LoadDevices();

        Loaded += async (_, _) =>
        {
            await EnsureRequesterEnrollmentAsync();
            await RefreshServerDevicesAsync();
            _refreshTimer.Interval = TimeSpan.FromSeconds(10);
            _refreshTimer.Tick += async (_, _) => await RefreshServerDevicesAsync();
            _refreshTimer.Start();
        };

        Closing += (_, _) =>
        {
            _refreshTimer.Stop();
            _frameTimer.Stop();
            _httpClient.Dispose();
        };
    }

    private void LoadDevices()
    {
        _devices.Clear();
        var savedDevices = DeviceStore.Load();

        foreach (var device in savedDevices)
            _devices.Add(device);

        ApplyFilters();
        UpdateStatistics();
    }

    private async Task EnsureRequesterEnrollmentAsync()
    {
        try
        {
            _requesterToken = DeviceCredentials.LoadToken();
            for (int attempt = 0;
                 string.IsNullOrWhiteSpace(_requesterToken) && attempt < 20;
                 attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                _requesterToken = DeviceCredentials.LoadToken();
            }
        }
        catch (Exception ex)
        {
            _requesterToken = null;
            System.Diagnostics.Debug.WriteLine(
                $"Could not load this PC's protected Agent token: {ex.Message}");
        }
    }

    private async Task RefreshServerDevicesAsync()
    {
        if (_isRefreshing)
            return;

        _isRefreshing = true;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/devices");
            if (!string.IsNullOrWhiteSpace(_requesterToken))
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", _requesterToken);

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
                        LastSeenUtc = serverDevice.LastSeenUtc
                    };
                    _devices.Add(existingDevice);
                    DeviceStore.Save(existingDevice);
                }

                existingDevice.Name = serverDevice.Name ?? existingDevice.Name;
                existingDevice.Status = serverDevice.Status ?? "Offline";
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

    private void UpdateStatistics()
    {
        TotalComputersText.Text = _devices.Count.ToString();
        OnlineComputersText.Text = _devices.Count(d =>
            d.Status.Equals("Online", StringComparison.OrdinalIgnoreCase)).ToString();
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
        if (string.IsNullOrWhiteSpace(_requesterToken))
        {
            await EnsureRequesterEnrollmentAsync();
        }

        if (string.IsNullOrWhiteSpace(_requesterToken))
        {
            MessageBox.Show(
                "This PC's Agent is not enrolled yet. Confirm that MUVIE Agent is running and connected to the configured server.",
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
                new AuthenticationHeaderValue("Bearer", _requesterToken);
            request.Content = JsonContent.Create(new
            {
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

    private async Task RefreshRemoteFrameAsync()
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_requesterToken))
            return;

        try
        {
            using var statusRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}");
            statusRequest.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _requesterToken);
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
                    RemoteFrame.Source = null;
                }

                return;
            }

            SessionStatusText.Text = "Connected. Remote session is active.";

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/frame");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _requesterToken);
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
        await SendRemoteInputAsync("mousedown", e);
    }

    private async void RemoteFrame_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await SendRemoteInputAsync("mouseup", e);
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
            string.IsNullOrWhiteSpace(_requesterToken))
            return;

        int virtualKey = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/input");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _requesterToken);
            request.Content = JsonContent.Create(new
            {
                Type = type,
                X = 0,
                Y = 0,
                Data = virtualKey.ToString()
            });
            await _httpClient.SendAsync(request);
        }
        catch
        {
        }
    }

    private async void DisconnectRemoteSession_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_requesterToken))
            return;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/end");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _requesterToken);
            await _httpClient.SendAsync(request);
        }
        catch
        {
        }

        _frameTimer.Stop();
        RemoteFrame.Source = null;
        _activeSessionId = null;
    }

    private async Task SendRemoteInputAsync(
        string type,
        System.Windows.Input.MouseEventArgs e)
    {
        if (_activeSessionId == null ||
            string.IsNullOrWhiteSpace(_requesterToken) ||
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
        int x = _remoteWidth > 0
            ? (int)(point.X * _remoteWidth / RemoteFrame.ActualWidth)
            : (int)point.X;
        int y = _remoteHeight > 0
            ? (int)(point.Y * _remoteHeight / RemoteFrame.ActualHeight)
            : (int)point.Y;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{_serverBaseUrl}/api/sessions/{_activeSessionId}/input");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _requesterToken);
            request.Content = JsonContent.Create(new
            {
                Type = type,
                X = x,
                Y = y,
                Data = (string?)null
            });
            await _httpClient.SendAsync(request);
        }
        catch
        {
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
    }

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

        return File.Exists(settingsPath)
            ? File.ReadAllText(settingsPath).Trim().TrimEnd('/')
            : "http://127.0.0.1:5080";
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
