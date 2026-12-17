using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;

namespace MuvieRemote.Console;

public partial class AccountWindow : Window
{
    private readonly string _serverBaseUrl;
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private bool _isSignUp;

    internal AccountAuthResponse? Account { get; private set; }

    public AccountWindow(string serverBaseUrl)
    {
        InitializeComponent();
        _serverBaseUrl = serverBaseUrl;
        Closed += (_, _) => _httpClient.Dispose();
    }

    private void ToggleMode_Click(object sender, RoutedEventArgs e)
    {
        _isSignUp = !_isSignUp;
        DisplayNameRow.Visibility = _isSignUp
            ? Visibility.Visible
            : Visibility.Collapsed;
        AdminSetupRow.Visibility = _isSignUp
            ? Visibility.Visible
            : Visibility.Collapsed;
        PasswordRequirementText.Visibility = _isSignUp
            ? Visibility.Visible
            : Visibility.Collapsed;
        HeadingText.Text = _isSignUp
            ? "Create your account"
            : "Sign in to your account";
        SubmitButton.Content = _isSignUp ? "Create account" : "Sign in";
        ToggleModeButton.Content = _isSignUp
            ? "Back to sign in"
            : "Create an account";
        ErrorText.Text = "";
    }

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        SubmitButton.IsEnabled = false;
        ErrorText.Text = "";
        try
        {
            string endpoint = _isSignUp ? "signup" : "login";
            using var response = await _httpClient.PostAsJsonAsync(
                $"{_serverBaseUrl}/api/auth/{endpoint}",
                new
                {
                    Email = EmailTextBox.Text.Trim(),
                    DisplayName = _isSignUp ? DisplayNameTextBox.Text.Trim() : null,
                    Password = PasswordBox.Password,
                    AdminSetupCode = _isSignUp
                        ? AdminSetupCodeTextBox.Text.Trim()
                        : null
                });

            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync();
                ErrorText.Text = ReadErrorMessage(body) ??
                    $"The server rejected the request ({(int)response.StatusCode}).";
                return;
            }

            Account = await response.Content.ReadFromJsonAsync<AccountAuthResponse>();
            if (string.IsNullOrWhiteSpace(Account?.AccessToken))
            {
                ErrorText.Text = "The server returned an invalid sign-in response.";
                return;
            }

            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Could not connect to the MUVIE server: {ex.Message}";
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }

    private static string? ReadErrorMessage(string responseBody)
    {
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("message", out var message))
                return message.GetString();
            if (document.RootElement.TryGetProperty("title", out var title))
                return title.GetString();
        }
        catch (JsonException)
        {
        }

        return null;
    }
}

internal sealed class AccountAuthResponse
{
    public string AccountId { get; set; } = "";
    public string PersonalId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    public string AccessToken { get; set; } = "";
}
