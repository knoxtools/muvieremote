
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MuvieRemote.Console.Models;

public class ComputerDevice : INotifyPropertyChanged
{
    private string _deviceId = "";
    private string _name = "";
    private string _description = "";
    private string _status = "Offline";
    private DateTime _createdUtc = DateTime.UtcNow;
    private string _operatingSystem = "Windows";
    private string _assignedUser = "Unassigned";
    private string _group = "General";
    private DateTime? _lastSeenUtc;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DeviceId
    {
        get => _deviceId;
        set => SetField(ref _deviceId, value);
    }

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public string Description
    {
        get => _description;
        set => SetField(ref _description, value);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public DateTime CreatedUtc
    {
        get => _createdUtc;
        set => SetField(ref _createdUtc, value);
    }

    public string OperatingSystem
    {
        get => _operatingSystem;
        set => SetField(ref _operatingSystem, value);
    }

    public string AssignedUser
    {
        get => _assignedUser;
        set => SetField(ref _assignedUser, value);
    }

    public string Group
    {
        get => _group;
        set => SetField(ref _group, value);
    }

    public DateTime? LastSeenUtc
    {
        get => _lastSeenUtc;
        set => SetField(ref _lastSeenUtc, value);
    }

    private void SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
            return;

        field = value;

        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName)
        );
    }
}
