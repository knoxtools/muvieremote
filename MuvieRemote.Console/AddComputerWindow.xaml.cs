
using System;
using System.Security.Cryptography;
using System.Windows;
using MuvieRemote.Console.Models;

namespace MuvieRemote.Console;

public partial class AddComputerWindow : Window
{
    public ComputerDevice? CreatedDevice { get; private set; }

    public string PairingCode { get; private set; } = "";

    public AddComputerWindow()
    {
        InitializeComponent();
    }

    private void Register_Click(object sender, RoutedEventArgs e)
    {
        string name = ComputerNameTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(
                "Please enter a computer name.",
                "MUVIE REMOTE",
                MessageBoxButton.OK,
                MessageBoxImage.Warning
            );

            return;
        }

        CreatedDevice = new ComputerDevice
        {
            DeviceId = Guid.NewGuid().ToString("N"),
            Name = name,
            Description = DescriptionTextBox.Text.Trim(),
            Status = "Offline",
            CreatedUtc = DateTime.UtcNow
        };

        // Generate a cryptographically random enrollment code.
        PairingCode = RandomNumberGenerator
            .GetInt32(0, 1000000)
            .ToString("D6");

        try
        {
            DeviceStore.Save(CreatedDevice);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Could not save the computer:\n" + ex.Message,
                "Registration Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
