
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MuvieRemote.Shared;

namespace MuvieRemote.Agent;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IConfiguration _configuration;
    private readonly HttpClient _httpClient;

    private string? _deviceToken;

    public Worker(
        ILogger<Worker> logger,
        IConfiguration configuration)
    {
        _logger = logger;
        _configuration = configuration;

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        string serverUrl =
            _configuration["MuvieAgent:ServerUrl"] ?? "";

        string deviceId = _configuration["MuvieAgent:DeviceId"] ?? "";
        if (string.IsNullOrWhiteSpace(deviceId))
            deviceId = DeviceCredentials.GetOrCreateDeviceId();

        string deviceName =
            _configuration["MuvieAgent:DeviceName"] ?? Environment.MachineName;
        if (string.IsNullOrWhiteSpace(deviceName))
            deviceName = Environment.MachineName;

        string bootstrapKey =
            _configuration["MuvieAgent:BootstrapKey"] ?? "";

        int heartbeatSeconds =
            _configuration.GetValue<int>(
                "MuvieAgent:HeartbeatSeconds", 20);

        if (string.IsNullOrWhiteSpace(serverUrl) ||
            string.IsNullOrWhiteSpace(deviceId) ||
            string.IsNullOrWhiteSpace(deviceName))
        {
            throw new InvalidOperationException(
                "MUVIE Agent configuration is incomplete.");
        }

        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var serverUri) ||
            (serverUri.Scheme != Uri.UriSchemeHttp &&
             serverUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                "MUVIE Agent ServerUrl must be a valid HTTP or HTTPS URL.");
        }

        if (heartbeatSeconds < 5)
            heartbeatSeconds = 5;

        serverUrl = serverUrl.TrimEnd('/');

        _logger.LogInformation(
            "MUVIE Agent starting for {DeviceName}",
            deviceName);

        bool enableSupport = await Task.Run(
            () => MessageBox.Show(
                $"Enable MUVIE remote support on {deviceName}?\n\n" +
                "The Agent will remain visible while running. " +
                "Every remote session requires approval on this PC.",
                "MUVIE REMOTE - Enable Remote Support",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes,
            stoppingToken);
        if (!enableSupport)
        {
            _logger.LogInformation("Remote support was not enabled by the local user.");
            return;
        }

        // Reuse the current user's DPAPI-protected device token when possible.
        try
        {
            try
            {
                _deviceToken = DeviceCredentials.LoadToken();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Stored device credentials could not be opened; enrolling again.");
                _deviceToken = null;
            }

            if (!string.IsNullOrWhiteSpace(_deviceToken))
            {
                using var verifyRequest = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"{serverUrl}/api/agent/heartbeat");
                verifyRequest.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", _deviceToken);
                verifyRequest.Content = JsonContent.Create(new { DeviceId = deviceId });

                using var verifyResponse = await _httpClient.SendAsync(
                    verifyRequest,
                    stoppingToken);

                if (verifyResponse.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                    _deviceToken = null;
                else
                    verifyResponse.EnsureSuccessStatusCode();
            }

            if (string.IsNullOrWhiteSpace(_deviceToken) &&
                !string.IsNullOrWhiteSpace(bootstrapKey))
            {
                using var enrollmentRequest = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"{serverUrl}/api/agent/enroll");
                enrollmentRequest.Headers.Add(
                    "X-Muvie-Bootstrap-Key",
                    bootstrapKey);
                enrollmentRequest.Content = JsonContent.Create(new
                {
                    DeviceId = deviceId,
                    Name = deviceName
                });

                using var enrollmentResponse = await _httpClient.SendAsync(
                    enrollmentRequest,
                    stoppingToken);
                enrollmentResponse.EnsureSuccessStatusCode();

                var result = await enrollmentResponse.Content
                    .ReadFromJsonAsync<EnrollResponse>(
                        cancellationToken: stoppingToken);
                _deviceToken = result?.DeviceToken;

                if (string.IsNullOrWhiteSpace(_deviceToken))
                    throw new InvalidOperationException(
                        "The server did not return a device token.");

                DeviceCredentials.SaveToken(_deviceToken);
            }

            if (string.IsNullOrWhiteSpace(_deviceToken))
            {
                _logger.LogInformation(
                    "Waiting for this PC to be linked from the signed-in Dashboard.");
                _deviceToken = await WaitForDashboardEnrollmentAsync(
                    serverUrl,
                    deviceId,
                    stoppingToken);
            }

            if (string.IsNullOrWhiteSpace(_deviceToken))
                return;

            _logger.LogInformation(
                "Device {DeviceId} enrolled successfully.",
                deviceId);
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "MUVIE Agent enrollment failed.");

            return;
        }

        // RUN HEARTBEATS AND SESSION CHECKS INDEPENDENTLY
        await Task.WhenAll(
            HeartbeatLoopAsync(
                serverUrl,
                deviceId,
                deviceName,
                heartbeatSeconds,
                stoppingToken),

            PendingSessionLoopAsync(
                serverUrl,
                deviceName,
                stoppingToken),

            ApprovedSessionLoopAsync(
                serverUrl,
                stoppingToken)
        );
    }

    private async Task<string?> WaitForDashboardEnrollmentAsync(
        string serverUrl,
        string deviceId,
        CancellationToken stoppingToken)
    {
        string? rejectedToken = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                string? candidate = DeviceCredentials.LoadToken();
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    candidate != rejectedToken)
                {
                    using var verifyRequest = new HttpRequestMessage(
                        HttpMethod.Post,
                        $"{serverUrl}/api/agent/heartbeat");
                    verifyRequest.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", candidate);
                    verifyRequest.Content = JsonContent.Create(
                        new { DeviceId = deviceId });

                    using var verifyResponse = await _httpClient.SendAsync(
                        verifyRequest,
                        stoppingToken);

                    if (verifyResponse.StatusCode ==
                        System.Net.HttpStatusCode.Unauthorized)
                    {
                        rejectedToken = candidate;
                    }
                    else
                    {
                        verifyResponse.EnsureSuccessStatusCode();
                        return candidate;
                    }
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not check for account-based device enrollment.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }

        return null;
    }

    // SEND REGULAR DEVICE HEARTBEATS
    private async Task HeartbeatLoopAsync(
        string serverUrl,
        string deviceId,
        string deviceName,
        int heartbeatSeconds,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"{serverUrl}/api/agent/heartbeat");

                request.Headers.Authorization =
                    new AuthenticationHeaderValue(
                        "Bearer",
                        _deviceToken);

                request.Content = JsonContent.Create(
                    new { DeviceId = deviceId });

                using var response = await _httpClient.SendAsync(
                    request,
                    stoppingToken);

                response.EnsureSuccessStatusCode();

                _logger.LogInformation(
                    "Heartbeat successful for {DeviceName} at {Time}",
                    deviceName,
                    DateTime.UtcNow);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Heartbeat failed. Retrying.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(heartbeatSeconds),
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    // CHECK FOR INCOMING REMOTE SESSION REQUESTS
    private async Task PendingSessionLoopAsync(
        string serverUrl,
        string deviceName,
        CancellationToken stoppingToken)
    {
        var announcedSessions = new HashSet<Guid>();

        _logger.LogInformation(
            "Incoming session request monitoring started for {DeviceName}.",
            deviceName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"{serverUrl}/api/agent/sessions/pending");

                request.Headers.Authorization =
                    new AuthenticationHeaderValue(
                        "Bearer",
                        _deviceToken);

                using var response = await _httpClient.SendAsync(
                    request,
                    stoppingToken);

                response.EnsureSuccessStatusCode();

                var pendingSessions =
                    await response.Content
                        .ReadFromJsonAsync<List<PendingSessionResponse>>(
                            cancellationToken: stoppingToken)
                    ?? new List<PendingSessionResponse>();

                var currentSessionIds = pendingSessions
                    .Select(session => session.SessionId)
                    .ToHashSet();

                foreach (var session in pendingSessions)
                {
                    if (announcedSessions.Add(session.SessionId))
                    {
                        _logger.LogInformation(
                            "INCOMING REMOTE ACCESS REQUEST: " +
                            "{RequesterName} is requesting access to {DeviceName}. " +
                            "Session ID: {SessionId}.",
                            session.RequesterName,
                            session.TargetName,
                            session.SessionId);

                        bool approved = false;
                        try
                        {
                            approved = await Task.Run(() =>
                                MessageBox.Show(
                                    $"{session.RequesterName} is requesting remote access to {deviceName}.\n\nAllow this session for up to 15 minutes?",
                                    "MUVIE REMOTE - Access Request",
                                    MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Question,
                                    MessageBoxDefaultButton.Button2) == DialogResult.Yes,
                                stoppingToken);
                        }
                        catch (OperationCanceledException)
                            when (stoppingToken.IsCancellationRequested)
                        {
                            break;
                        }

                        using var decisionRequest =
                            new HttpRequestMessage(
                                HttpMethod.Post,
                                $"{serverUrl}/api/agent/sessions/{session.SessionId}/decision");
                        decisionRequest.Headers.Authorization =
                            new AuthenticationHeaderValue("Bearer", _deviceToken);
                        decisionRequest.Content = JsonContent.Create(
                            new { Approved = approved });

                        using var decisionResponse =
                            await _httpClient.SendAsync(
                                decisionRequest,
                                stoppingToken);

                        _logger.LogInformation(
                            "Remote session {SessionId} was {Decision}.",
                            session.SessionId,
                            approved ? "approved" : "rejected");
                    }
                }

                // Forget requests that are no longer pending.
                announcedSessions.IntersectWith(currentSessionIds);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Unable to check incoming session requests. Retrying.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(5),
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ApprovedSessionLoopAsync(
        string serverUrl,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var approvedRequest = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"{serverUrl}/api/agent/sessions/approved");
                approvedRequest.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", _deviceToken);

                using var approvedResponse =
                    await _httpClient.SendAsync(approvedRequest, stoppingToken);
                approvedResponse.EnsureSuccessStatusCode();

                var approvedSessions =
                    await approvedResponse.Content
                        .ReadFromJsonAsync<List<ApprovedSessionResponse>>(cancellationToken: stoppingToken)
                    ?? new List<ApprovedSessionResponse>();

                foreach (var session in approvedSessions)
                {
                    try
                    {
                        byte[] png = await Task.Run(
                            ScreenCapture.CaptureToPng,
                            stoppingToken);

                        using var frameRequest = new HttpRequestMessage(
                            HttpMethod.Post,
                            $"{serverUrl}/api/agent/sessions/{session.SessionId}/frame");
                        frameRequest.Headers.Authorization =
                            new AuthenticationHeaderValue("Bearer", _deviceToken);
                        frameRequest.Content = JsonContent.Create(new
                        {
                            PngBase64 = Convert.ToBase64String(png),
                            Width = System.Windows.Forms.Screen.PrimaryScreen?.Bounds.Width ?? 0,
                            Height = System.Windows.Forms.Screen.PrimaryScreen?.Bounds.Height ?? 0
                        });
                        using var frameResponse = await _httpClient.SendAsync(
                            frameRequest,
                            stoppingToken);
                        if (!frameResponse.IsSuccessStatusCode)
                        {
                            _logger.LogWarning(
                                "Screen frame upload for session {SessionId} was rejected ({StatusCode}).",
                                session.SessionId,
                                (int)frameResponse.StatusCode);
                            continue;
                        }

                        using var inputRequest = new HttpRequestMessage(
                            HttpMethod.Get,
                            $"{serverUrl}/api/agent/sessions/{session.SessionId}/input");
                        inputRequest.Headers.Authorization =
                            new AuthenticationHeaderValue("Bearer", _deviceToken);
                        using var inputResponse =
                            await _httpClient.SendAsync(inputRequest, stoppingToken);

                        if (!inputResponse.IsSuccessStatusCode)
                        {
                            _logger.LogWarning(
                                "Remote input for session {SessionId} was rejected ({StatusCode}).",
                                session.SessionId,
                                (int)inputResponse.StatusCode);
                            continue;
                        }

                        var inputs =
                            await inputResponse.Content
                                .ReadFromJsonAsync<List<RemoteInputResponse>>(
                                    cancellationToken: stoppingToken)
                            ?? new List<RemoteInputResponse>();

                        foreach (var input in inputs)
                            ApplyRemoteInput(input);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex,
                            "Unable to stream approved session {SessionId}.",
                            session.SessionId);
                    }
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to poll approved sessions.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private static void ApplyRemoteInput(RemoteInputResponse input)
    {
        if (input.Type.Equals("mousemove", StringComparison.OrdinalIgnoreCase))
        {
            SetCursorPos(input.X, input.Y);
            return;
        }

        if (input.Type.Equals("mousedown", StringComparison.OrdinalIgnoreCase) ||
            input.Type.Equals("mouseup", StringComparison.OrdinalIgnoreCase))
        {
            SetCursorPos(input.X, input.Y);

            if (TryGetMouseButtonFlags(
                    input.Data,
                    input.Type.Equals("mousedown", StringComparison.OrdinalIgnoreCase),
                    out uint mouseFlags,
                    out uint mouseData))
            {
                mouse_event(mouseFlags, 0, 0, mouseData, 0);
            }

            return;
        }

        if (input.Type.Equals("keydown", StringComparison.OrdinalIgnoreCase) &&
            byte.TryParse(input.Data, out byte virtualKey))
        {
            keybd_event(virtualKey, 0, 0, 0);
        }

        if (input.Type.Equals("keyup", StringComparison.OrdinalIgnoreCase) &&
            byte.TryParse(input.Data, out byte releasedKey))
        {
            keybd_event(releasedKey, 0, 2, 0);
        }
    }

    private static bool TryGetMouseButtonFlags(
        string? button,
        bool isDown,
        out uint flags,
        out uint data)
    {
        data = 0;
        string normalizedButton = button?.ToLowerInvariant() ?? "left";
        if (normalizedButton is "xbutton1" or "xbutton2")
        {
            flags = isDown ? 0x0080u : 0x0100u;
            data = normalizedButton == "xbutton1" ? 1u : 2u;
            return true;
        }

        flags = (button?.ToLowerInvariant(), isDown) switch
        {
            ("right", true) => 0x0008u,
            ("right", false) => 0x0010u,
            ("middle", true) => 0x0020u,
            ("middle", false) => 0x0040u,
            ("left", true) or (null, true) => 0x0002u,
            ("left", false) or (null, false) => 0x0004u,
            _ => 0u
        };

        return flags != 0;
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(
        uint dwFlags, uint dx, uint dy, uint dwData, int dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern void keybd_event(
        byte bVk, byte bScan, uint dwFlags, int dwExtraInfo);

    public override void Dispose()
    {
        _httpClient.Dispose();
        base.Dispose();
    }

    private sealed record EnrollResponse(
        string Message,
        string DeviceId,
        string DeviceToken);

    private sealed record PendingSessionResponse(
        Guid SessionId,
        string RequesterDeviceId,
        string RequesterName,
        string TargetName,
        DateTime CreatedUtc,
        DateTime ExpiresUtc);

    private sealed record ApprovedSessionResponse(
        Guid SessionId,
        string RequesterDeviceId,
        string RequesterName,
        string TargetName);

    private sealed record RemoteInputResponse(
        string Type,
        int X,
        int Y,
        string? Data);
}
