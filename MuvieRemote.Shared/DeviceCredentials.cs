using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MuvieRemote.Shared;

public static class DeviceCredentials
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MuvieRemote");

    private static string TokenPath => Path.Combine(Folder, "device.token");
    private static string DeviceIdPath => Path.Combine(Folder, "device.id");

    public static string GetOrCreateDeviceId()
    {
        Directory.CreateDirectory(Folder);
        if (File.Exists(DeviceIdPath))
        {
            string existing = File.ReadAllText(DeviceIdPath).Trim();
            if (existing.StartsWith("MR-", StringComparison.Ordinal) &&
                existing.Length == 27)
            {
                return existing;
            }
        }

        string deviceId = "MR-" + Convert.ToHexString(
            RandomNumberGenerator.GetBytes(12));
        File.WriteAllText(DeviceIdPath, deviceId, Encoding.ASCII);
        return deviceId;
    }

    public static void SaveToken(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        Directory.CreateDirectory(Folder);
        byte[] protectedToken = Protect(Encoding.UTF8.GetBytes(token));
        File.WriteAllBytes(TokenPath, protectedToken);
    }

    public static string? LoadToken()
    {
        if (!File.Exists(TokenPath))
            return null;

        byte[] protectedToken = File.ReadAllBytes(TokenPath);
        byte[] tokenBytes = Unprotect(protectedToken);
        string token = Encoding.UTF8.GetString(tokenBytes);
        CryptographicOperations.ZeroMemory(tokenBytes);
        return string.IsNullOrWhiteSpace(token) ? null : token;
    }

    private static byte[] Protect(byte[] input) => Transform(input, true);

    private static byte[] Unprotect(byte[] input) => Transform(input, false);

    private static byte[] Transform(byte[] input, bool protect)
    {
        IntPtr inputMemory = Marshal.AllocHGlobal(input.Length);
        try
        {
            Marshal.Copy(input, 0, inputMemory, input.Length);
            var inputBlob = new DataBlob(input.Length, inputMemory);

            bool success;
            DataBlob outputBlob;
            if (protect)
            {
                success = CryptProtectData(
                    ref inputBlob,
                    "MUVIE REMOTE device token",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    0,
                    out outputBlob);
            }
            else
            {
                success = CryptUnprotectData(
                    ref inputBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    0,
                    out outputBlob);
            }

            if (!success)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                byte[] output = new byte[outputBlob.Length];
                Marshal.Copy(outputBlob.Data, output, 0, output.Length);
                return output;
            }
            finally
            {
                LocalFree(outputBlob.Data);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
            Marshal.FreeHGlobal(inputMemory);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DataBlob(int length, IntPtr data)
    {
        public readonly int Length = length;
        public readonly IntPtr Data = data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob input,
        string description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input,
        IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
