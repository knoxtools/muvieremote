using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace MuvieRemote.Tests;

public class AccountDeviceEnrollmentTests
{
    [Fact]
    public async Task AccountEnrollmentRequiresAuthenticationAndPreventsTakeover()
    {
        string statePath = GetStatePath();
        string deviceId = CreateDeviceId();

        try
        {
            using var factory = CreateFactory(statePath);
            using var client = factory.CreateClient();

            using var anonymousRequest = CreateEnrollmentRequest(deviceId);
            using var anonymousResponse = await client.SendAsync(anonymousRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

            AccountAuthResponse owner = await SignUpAsync(client, "owner@example.com");
            using var ownerRequest = CreateEnrollmentRequest(
                deviceId,
                owner.AccessToken);
            using var ownerResponse = await client.SendAsync(ownerRequest);
            Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);

            EnrollmentResponse enrollment =
                (await ownerResponse.Content.ReadFromJsonAsync<EnrollmentResponse>())!;
            Assert.False(string.IsNullOrWhiteSpace(enrollment.DeviceToken));
            await AssertHeartbeatSucceedsAsync(client, deviceId, enrollment.DeviceToken);

            AccountAuthResponse other = await SignUpAsync(client, "other@example.com");
            using var takeoverRequest = CreateEnrollmentRequest(
                deviceId.ToLowerInvariant(),
                other.AccessToken);
            using var takeoverResponse = await client.SendAsync(takeoverRequest);
            Assert.Equal(HttpStatusCode.Conflict, takeoverResponse.StatusCode);

            await AssertHeartbeatSucceedsAsync(client, deviceId, enrollment.DeviceToken);
        }
        finally
        {
            DeleteStateFiles(statePath);
        }
    }

    [Fact]
    public async Task AccountEnrollmentCannotClaimAnUnownedBootstrappedDevice()
    {
        string statePath = GetStatePath();
        string deviceId = CreateDeviceId();

        try
        {
            using var factory = CreateFactory(statePath);
            using var client = factory.CreateClient();
            using var bootstrapRequest = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/agent/enroll")
            {
                Content = JsonContent.Create(new
                {
                    DeviceId = deviceId,
                    Name = "Existing PC"
                })
            };
            bootstrapRequest.Headers.Add(
                "X-Muvie-Bootstrap-Key",
                "test-bootstrap-key");
            using var bootstrapResponse = await client.SendAsync(bootstrapRequest);
            Assert.Equal(HttpStatusCode.OK, bootstrapResponse.StatusCode);

            AccountAuthResponse account = await SignUpAsync(client, "user@example.com");
            using var enrollmentRequest = CreateEnrollmentRequest(
                deviceId,
                account.AccessToken);
            using var enrollmentResponse = await client.SendAsync(enrollmentRequest);

            Assert.Equal(HttpStatusCode.Conflict, enrollmentResponse.StatusCode);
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

    private static HttpRequestMessage CreateEnrollmentRequest(
        string deviceId,
        string? accessToken = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/devices/enroll")
        {
            Content = JsonContent.Create(new
            {
                DeviceId = deviceId,
                Name = "Test PC"
            })
        };
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return request;
    }

    private static async Task<AccountAuthResponse> SignUpAsync(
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
        return (await response.Content.ReadFromJsonAsync<AccountAuthResponse>())!;
    }

    private static async Task AssertHeartbeatSucceedsAsync(
        HttpClient client,
        string deviceId,
        string deviceToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/agent/heartbeat")
        {
            Content = JsonContent.Create(new { DeviceId = deviceId })
        };
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", deviceToken);

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string GetStatePath() => Path.Combine(
        Path.GetTempPath(),
        $"muvie-account-device-enrollment-{Guid.NewGuid():N}.json");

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

    private sealed record AccountAuthResponse(string AccessToken);

    private sealed record EnrollmentResponse(string DeviceToken);
}
