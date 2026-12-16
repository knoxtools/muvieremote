using MuvieRemote.Shared;
using System.Reflection;
using System.Text.RegularExpressions;

namespace MuvieRemote.Tests;

public class DeviceCredentialsTests
{
    [Fact]
    public void DeviceId_IsStableAndHasShareableFormat()
    {
        string first = DeviceCredentials.GetOrCreateDeviceId();
        string second = DeviceCredentials.GetOrCreateDeviceId();

        Assert.Equal(first, second);
        Assert.Matches(new Regex("^MR-[A-F0-9]{24}$"), first);
    }

    [Fact]
    public void ProtectedDeviceToken_CanBeUnprotectedForCurrentUser()
    {
        Assert.True(OperatingSystem.IsWindows());
        const string token = "test-device-token";
        byte[] source = System.Text.Encoding.UTF8.GetBytes(token);

        var protect = typeof(DeviceCredentials).GetMethod(
            "Protect",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var unprotect = typeof(DeviceCredentials).GetMethod(
            "Unprotect",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        byte[] protectedToken = (byte[])protect.Invoke(null, [source])!;
        byte[] restoredToken = (byte[])unprotect.Invoke(null, [protectedToken])!;

        Assert.Equal(token, System.Text.Encoding.UTF8.GetString(restoredToken));
    }
}
