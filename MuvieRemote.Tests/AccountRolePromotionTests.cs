using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace MuvieRemote.Tests;

public class AccountRolePromotionTests
{
    [Fact]
    public async Task PromotionRequiresAdminAndPersistsTheNewRole()
    {
        string statePath = Path.Combine(
            Path.GetTempPath(),
            $"muvie-role-promotion-{Guid.NewGuid():N}.json");
        const string adminEmail = "admin@example.com";
        const string adminPassword = "admin-password-123";
        const string userEmail = "muviesignal@gmail.com";
        const string userPassword = "user-password-123";

        try
        {
            using var factory = CreateFactory(statePath);
            using var client = factory.CreateClient();
            var admin = await SignUpAsync(
                client,
                adminEmail,
                adminPassword,
                "test-admin-setup-code");
            var user = await SignUpAsync(
                client,
                userEmail,
                userPassword,
                adminSetupCode: null);

            using var anonymousRequest = CreatePromotionRequest(userEmail);
            using var anonymousResponse = await client.SendAsync(anonymousRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

            using var userRequest = CreatePromotionRequest(userEmail);
            userRequest.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer",
                    user.AccessToken);
            using var userResponse = await client.SendAsync(userRequest);
            Assert.Equal(HttpStatusCode.Forbidden, userResponse.StatusCode);

            using var adminRequest = CreatePromotionRequest(userEmail);
            adminRequest.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer",
                    admin.AccessToken);
            using var adminResponse = await client.SendAsync(adminRequest);
            Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);

            using var promotion = JsonDocument.Parse(
                await adminResponse.Content.ReadAsStringAsync());
            Assert.Equal(
                "Admin",
                promotion.RootElement.GetProperty("role").GetString());
            Assert.True(promotion.RootElement.GetProperty("changed").GetBoolean());

            using var persistedState = JsonDocument.Parse(
                await File.ReadAllTextAsync(statePath));
            JsonElement promotedAccount = persistedState.RootElement
                .GetProperty("Accounts")
                .EnumerateArray()
                .Single(account =>
                    account.GetProperty("Email").GetString() == userEmail);
            Assert.Equal(
                "Admin",
                promotedAccount.GetProperty("Role").GetString());

            using var loginResponse = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { Email = userEmail, Password = userPassword });
            loginResponse.EnsureSuccessStatusCode();
            var signedInUser =
                await loginResponse.Content.ReadFromJsonAsync<AccountAuthResponse>();
            Assert.Equal("Admin", signedInUser?.Role);
        }
        finally
        {
            if (File.Exists(statePath))
                File.Delete(statePath);

            string temporaryStatePath = statePath + ".tmp";
            if (File.Exists(temporaryStatePath))
                File.Delete(temporaryStatePath);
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

    private static HttpRequestMessage CreatePromotionRequest(string email)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/admin/accounts/promote")
        {
            Content = JsonContent.Create(new { Email = email })
        };
        return request;
    }

    private static async Task<AccountAuthResponse> SignUpAsync(
        HttpClient client,
        string email,
        string password,
        string? adminSetupCode)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/signup",
            new
            {
                Email = email,
                DisplayName = email,
                Password = password,
                AdminSetupCode = adminSetupCode
            });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountAuthResponse>())!;
    }

    private sealed record AccountAuthResponse(string AccessToken, string Role);
}
