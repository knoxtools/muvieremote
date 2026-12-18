using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace MuvieRemote.Tests;

public class RemoteSessionRelayTests
{
    [Fact]
    public async Task ApprovedSessionRelaysFramesAndInputOnlyToItsParticipants()
    {
        string statePath = GetStatePath();
        string requesterDeviceId = CreateDeviceId();
        string targetDeviceId = CreateDeviceId();

        try
        {
            using var factory = CreateFactory(statePath);
            using var client = factory.CreateClient();
            AccountResponse requester = await SignUpAsync(client, "requester@example.com");
            AccountResponse target = await SignUpAsync(client, "target@example.com");
            AccountResponse outsider = await SignUpAsync(client, "outsider@example.com");
            EnrolledDevice requesterDevice = await EnrollDeviceAsync(
                client,
                requester,
                requesterDeviceId);
            EnrolledDevice targetDevice = await EnrollDeviceAsync(
                client,
                target,
                targetDeviceId);

            using var createRequest = CreateAccountRequest(
                HttpMethod.Post,
                "/api/sessions",
                requester.AccessToken,
                new
                {
                    RequesterDeviceId = requesterDeviceId,
                    TargetDeviceId = targetDeviceId
                });
            using var createResponse = await client.SendAsync(createRequest);
            Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
            SessionResponse session =
                (await createResponse.Content.ReadFromJsonAsync<SessionResponse>())!;

            using var pendingRequest = CreateAgentRequest(
                HttpMethod.Get,
                "/api/agent/sessions/pending",
                targetDevice.DeviceToken);
            using var pendingResponse = await client.SendAsync(pendingRequest);
            Assert.Equal(HttpStatusCode.OK, pendingResponse.StatusCode);
            var pendingSessions =
                await pendingResponse.Content.ReadFromJsonAsync<List<SessionResponse>>();
            Assert.Contains(pendingSessions!, item => item.SessionId == session.SessionId);

            using var decisionRequest = CreateAgentRequest(
                HttpMethod.Post,
                $"/api/agent/sessions/{session.SessionId}/decision",
                targetDevice.DeviceToken,
                new { Approved = true });
            using var decisionResponse = await client.SendAsync(decisionRequest);
            Assert.Equal(HttpStatusCode.OK, decisionResponse.StatusCode);

            using var approvedRequest = CreateAgentRequest(
                HttpMethod.Get,
                "/api/agent/sessions/approved",
                targetDevice.DeviceToken);
            using var approvedResponse = await client.SendAsync(approvedRequest);
            Assert.Equal(HttpStatusCode.OK, approvedResponse.StatusCode);
            var approvedSessions =
                await approvedResponse.Content.ReadFromJsonAsync<List<SessionResponse>>();
            Assert.Contains(approvedSessions!, item => item.SessionId == session.SessionId);

            const string pngBase64 = "iVBORw0KGgo=";
            using var frameUploadRequest = CreateAgentRequest(
                HttpMethod.Post,
                $"/api/agent/sessions/{session.SessionId}/frame",
                targetDevice.DeviceToken,
                new { PngBase64 = pngBase64, Width = 1920, Height = 1080 });
            using var frameUploadResponse = await client.SendAsync(frameUploadRequest);
            Assert.Equal(HttpStatusCode.OK, frameUploadResponse.StatusCode);

            using var frameRequest = CreateAccountRequest(
                HttpMethod.Get,
                $"/api/sessions/{session.SessionId}/frame",
                requester.AccessToken);
            using var frameResponse = await client.SendAsync(frameRequest);
            Assert.Equal(HttpStatusCode.OK, frameResponse.StatusCode);
            var frame = await frameResponse.Content.ReadFromJsonAsync<FrameResponse>();
            Assert.Equal(pngBase64, frame?.PngBase64);
            Assert.Equal(1920, frame?.Width);
            Assert.Equal(1080, frame?.Height);

            using var outsiderFrameRequest = CreateAccountRequest(
                HttpMethod.Get,
                $"/api/sessions/{session.SessionId}/frame",
                outsider.AccessToken);
            using var outsiderFrameResponse = await client.SendAsync(outsiderFrameRequest);
            Assert.Equal(HttpStatusCode.Forbidden, outsiderFrameResponse.StatusCode);

            using var inputRequest = CreateAccountRequest(
                HttpMethod.Post,
                $"/api/sessions/{session.SessionId}/input",
                requester.AccessToken,
                new { Type = "mousedown", X = 100, Y = 200, Data = "Right" });
            using var inputResponse = await client.SendAsync(inputRequest);
            Assert.Equal(HttpStatusCode.OK, inputResponse.StatusCode);

            using var inputReadRequest = CreateAgentRequest(
                HttpMethod.Get,
                $"/api/agent/sessions/{session.SessionId}/input",
                targetDevice.DeviceToken);
            using var inputReadResponse = await client.SendAsync(inputReadRequest);
            Assert.Equal(HttpStatusCode.OK, inputReadResponse.StatusCode);
            var inputs = await inputReadResponse.Content.ReadFromJsonAsync<List<InputResponse>>();
            Assert.Single(inputs!);
            Assert.Equal("mousedown", inputs![0].Type);
            Assert.Equal("Right", inputs[0].Data);
        }
        finally
        {
            DeleteStateFiles(statePath);
        }
    }

    [Fact]
    public async Task TargetMustApproveBeforeFramesOrInputCanBeRelayed()
    {
        string statePath = GetStatePath();

        try
        {
            using var factory = CreateFactory(statePath);
            using var client = factory.CreateClient();
            AccountResponse requester = await SignUpAsync(client, "pending-requester@example.com");
            AccountResponse target = await SignUpAsync(client, "pending-target@example.com");
            EnrolledDevice requesterDevice = await EnrollDeviceAsync(
                client,
                requester,
                CreateDeviceId());
            EnrolledDevice targetDevice = await EnrollDeviceAsync(
                client,
                target,
                CreateDeviceId());

            using var createRequest = CreateAccountRequest(
                HttpMethod.Post,
                "/api/sessions",
                requester.AccessToken,
                new
                {
                    RequesterDeviceId = requesterDevice.DeviceId,
                    TargetDeviceId = targetDevice.DeviceId
                });
            using var createResponse = await client.SendAsync(createRequest);
            Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
            SessionResponse session =
                (await createResponse.Content.ReadFromJsonAsync<SessionResponse>())!;

            using var frameRequest = CreateAgentRequest(
                HttpMethod.Post,
                $"/api/agent/sessions/{session.SessionId}/frame",
                targetDevice.DeviceToken,
                new { PngBase64 = "iVBORw0KGgo=", Width = 1, Height = 1 });
            using var frameResponse = await client.SendAsync(frameRequest);
            Assert.Equal(HttpStatusCode.Forbidden, frameResponse.StatusCode);

            using var inputRequest = CreateAccountRequest(
                HttpMethod.Post,
                $"/api/sessions/{session.SessionId}/input",
                requester.AccessToken,
                new { Type = "keydown", X = 0, Y = 0, Data = "65" });
            using var inputResponse = await client.SendAsync(inputRequest);
            Assert.Equal(HttpStatusCode.BadRequest, inputResponse.StatusCode);
        }
        finally
        {
            DeleteStateFiles(statePath);
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string statePath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Muvie:BootstrapKey"] = "test-bootstrap-key",
                    ["Muvie:AdminSetupCode"] = "test-admin-setup-code",
                    ["Muvie:StateFile"] = statePath
                })));

    private static async Task<AccountResponse> SignUpAsync(
        HttpClient client,
        string email)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/signup",
            new
            {
                Email = email,
                DisplayName = email,
                Password = "test-password-123",
                AdminSetupCode = (string?)null
            });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountResponse>())!;
    }

    private static async Task<EnrolledDevice> EnrollDeviceAsync(
        HttpClient client,
        AccountResponse account,
        string deviceId)
    {
        using var request = CreateAccountRequest(
            HttpMethod.Post,
            "/api/devices/enroll",
            account.AccessToken,
            new { DeviceId = deviceId, Name = "Test PC" });
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        EnrollmentResponse enrollment =
            (await response.Content.ReadFromJsonAsync<EnrollmentResponse>())!;
        return new EnrolledDevice(deviceId, enrollment.DeviceToken);
    }

    private static HttpRequestMessage CreateAccountRequest(
        HttpMethod method,
        string path,
        string accountToken,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", accountToken);
        if (body != null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private static HttpRequestMessage CreateAgentRequest(
        HttpMethod method,
        string path,
        string deviceToken,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", deviceToken);
        if (body != null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private static string GetStatePath() => Path.Combine(
        Path.GetTempPath(),
        $"muvie-session-relay-{Guid.NewGuid():N}.json");

    private static string CreateDeviceId() =>
        "MR-" + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant();

    private static void DeleteStateFiles(string statePath)
    {
        if (File.Exists(statePath))
            File.Delete(statePath);

        string temporaryStatePath = statePath + ".tmp";
        if (File.Exists(temporaryStatePath))
            File.Delete(temporaryStatePath);
    }

    private sealed record AccountResponse(string AccessToken);

    private sealed record EnrollmentResponse(string DeviceToken);

    private sealed record SessionResponse(Guid SessionId, string? Status);

    private sealed record FrameResponse(string? PngBase64, int Width, int Height);

    private sealed record InputResponse(string Type, int X, int Y, string? Data);

    private sealed record EnrolledDevice(string DeviceId, string DeviceToken);
}
