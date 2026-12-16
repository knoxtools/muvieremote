
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MuvieRemote.Console.Models;

public static class DeviceStore
{
    private static readonly string Folder =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "MuvieRemote"
        );

    private static readonly string FilePath =
        Path.Combine(Folder, "devices.json");

    public static List<ComputerDevice> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new List<ComputerDevice>();

            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<ComputerDevice>>(json)
                   ?? new List<ComputerDevice>();
        }
        catch
        {
            return new List<ComputerDevice>();
        }
    }

    public static void Save(ComputerDevice device)
    {
        Directory.CreateDirectory(Folder);

        List<ComputerDevice> devices = Load();
        devices.RemoveAll(existing =>
            string.Equals(existing.DeviceId, device.DeviceId,
                StringComparison.OrdinalIgnoreCase));
        devices.Add(device);

        string json = JsonSerializer.Serialize(
            devices,
            new JsonSerializerOptions { WriteIndented = true }
        );

        File.WriteAllText(FilePath, json);
    }

    public static void Remove(string deviceId)
    {
        if (!Directory.Exists(Folder))
            return;

        List<ComputerDevice> devices = Load();
        devices.RemoveAll(existing =>
            string.Equals(existing.DeviceId, deviceId,
                StringComparison.OrdinalIgnoreCase));

        string json = JsonSerializer.Serialize(
            devices,
            new JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, json);
    }
}
