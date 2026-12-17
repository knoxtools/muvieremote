
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

string statePath = builder.Configuration["Muvie:StateFile"]
    ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MuvieRemote",
        "server-state.json");
Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);

PersistedServerState persistedState = File.Exists(statePath)
    ? JsonSerializer.Deserialize<PersistedServerState>(
        File.ReadAllText(statePath))
        ?? throw new InvalidOperationException("The MUVIE server state file is invalid.")
    : new PersistedServerState();

var stateLock = new object();
var accounts = new ConcurrentDictionary<string, AccountRecord>(
    persistedState.Accounts.ToDictionary(account => account.Id),
    StringComparer.OrdinalIgnoreCase);
var deviceOwners = new ConcurrentDictionary<string, string>(
    persistedState.DeviceOwners,
    StringComparer.OrdinalIgnoreCase);
var devices = new ConcurrentDictionary<string, AgentRecord>(
    persistedState.Devices.ToDictionary(device => device.DeviceId),
    StringComparer.OrdinalIgnoreCase);
var sessions = new ConcurrentDictionary<Guid, SessionRecord>();
var frames = new ConcurrentDictionary<Guid, FrameRecord>();
var remoteInputs = new ConcurrentDictionary<Guid, ConcurrentQueue<RemoteInputRequest>>();
var accountSessions = new ConcurrentDictionary<string, AccountSessionRecord>();
bool adminSetupCodeUsed = persistedState.AdminSetupCodeUsed;

void SavePersistentState()
{
    lock (stateLock)
    {
        var state = new PersistedServerState
        {
            Accounts = accounts.Values.ToList(),
            Devices = devices.Values.ToList(),
            DeviceOwners = new Dictionary<string, string>(
                deviceOwners,
                StringComparer.OrdinalIgnoreCase),
            AdminSetupCodeUsed = adminSetupCodeUsed
        };
        string temporaryPath = statePath + ".tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(state, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
        File.Move(temporaryPath, statePath, true);
    }
}

string bootstrapKey =
    builder.Configuration["Muvie:BootstrapKey"]
    ?? throw new InvalidOperationException(
        "Muvie:BootstrapKey is missing from configuration."
    );

string? configuredAdminSetupCode =
    builder.Configuration["Muvie:AdminSetupCode"];

string HashAccountToken(string token) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

bool TryAuthenticateAccount(
    HttpContext context,
    out AccountRecord? account)
{
    account = null;
    string authorization = context.Request.Headers.Authorization.ToString();
    if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        return false;

    string token = authorization.Substring(7).Trim();
    if (string.IsNullOrWhiteSpace(token))
        return false;

    string tokenHash = HashAccountToken(token);
    if (!accountSessions.TryGetValue(tokenHash, out var session))
        return false;

    if (DateTime.UtcNow >= session.ExpiresUtc)
    {
        accountSessions.TryRemove(tokenHash, out _);
        return false;
    }

    return accounts.TryGetValue(session.AccountId, out account);
}

object CreateAccountResponse(AccountRecord account)
{
    string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    accountSessions[HashAccountToken(token)] = new AccountSessionRecord(
        account.Id,
        DateTime.UtcNow.AddHours(12));
    return new
    {
        accountId = account.Id,
        account.PersonalId,
        account.DisplayName,
        account.Email,
        account.Role,
        accessToken = token,
        expiresUtc = DateTime.UtcNow.AddHours(12)
    };
}

bool IsAdmin(AccountRecord account) =>
    account.Role.Equals("Admin", StringComparison.OrdinalIgnoreCase);

bool AccountCanAccessSession(AccountRecord account, SessionRecord session) =>
    IsAdmin(account) ||
    session.RequesterAccountId == account.Id ||
    deviceOwners.TryGetValue(session.TargetDeviceId, out string? ownerId) &&
    ownerId == account.Id;

bool IsAdminSetupCodeValid(string? suppliedCode)
{
    if (string.IsNullOrWhiteSpace(configuredAdminSetupCode) ||
        string.IsNullOrWhiteSpace(suppliedCode))
        return false;

    byte[] suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedCode));
    byte[] expectedHash = SHA256.HashData(
        Encoding.UTF8.GetBytes(configuredAdminSetupCode));
    return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
}

const int PasswordIterations = 210_000;

string DerivePasswordHash(string password, byte[] salt) =>
    Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(
        password,
        salt,
        PasswordIterations,
        HashAlgorithmName.SHA256,
        32));

// AUTHENTICATE A REGISTERED DEVICE
bool TryAuthenticateDevice(
    HttpContext context,
    out AgentRecord? authenticatedDevice)
{
    authenticatedDevice = null;

    string authorization =
        context.Request.Headers.Authorization.ToString();

    if (!authorization.StartsWith(
        "Bearer ",
        StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    string token = authorization.Substring(7).Trim();

    if (string.IsNullOrWhiteSpace(token))
        return false;

    return TryAuthenticateDeviceToken(token, out authenticatedDevice);
}

bool TryAuthenticateDeviceToken(
    string token,
    out AgentRecord? authenticatedDevice)
{
    authenticatedDevice = null;
    byte[] suppliedHash = SHA256.HashData(
        Encoding.UTF8.GetBytes(token));

    foreach (var device in devices.Values)
    {
        byte[] storedHash;

        try
        {
            storedHash = Convert.FromHexString(device.TokenHash);
        }
        catch
        {
            continue;
        }

        if (suppliedHash.Length == storedHash.Length &&
            CryptographicOperations.FixedTimeEquals(
                suppliedHash,
                storedHash))
        {
            authenticatedDevice = device;
            return true;
        }
    }

    return false;
}

// EXPIRE OLD SESSION REQUESTS
void ExpireSessions()
{
    foreach (var entry in sessions.ToArray())
    {
        if ((entry.Value.Status == "Pending" ||
             entry.Value.Status == "Approved") &&
            DateTime.UtcNow >= entry.Value.ExpiresUtc)
        {
            sessions.TryUpdate(
                entry.Key,
                entry.Value with { Status = "Expired" },
                entry.Value);
            frames.TryRemove(entry.Key, out _);
            remoteInputs.TryRemove(entry.Key, out _);
        }
    }
}

// HEALTH CHECK
app.MapGet("/api/health", () =>
{
    return Results.Ok(new
    {
        application = "MUVIE REMOTE SERVER",
        status = "Running",
        timeUtc = DateTime.UtcNow
    });
});

// CREATE A USER OR CLAIM THE ONE-TIME ADMIN SETUP CODE
app.MapPost("/api/auth/signup", (SignUpRequest request) =>
{
    string email = request.Email?.Trim().ToLowerInvariant() ?? "";
    string displayName = request.DisplayName?.Trim() ?? "";
    string password = request.Password ?? "";

    if (email.Length is < 5 or > 254 ||
        !email.Contains('@') ||
        displayName.Length is < 2 or > 80 ||
        password.Length is < 12 or > 128)
    {
        return Results.BadRequest(new
        {
            message = "Enter a valid email and display name. Passwords must be 12-128 characters."
        });
    }

    bool suppliedSetupCode = !string.IsNullOrWhiteSpace(request.AdminSetupCode);
    AccountRecord account;
    lock (stateLock)
    {
        if (accounts.Values.Any(existing =>
                existing.Email.Equals(email, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.Conflict(new { message = "An account with this email already exists." });
        }

        bool isAdmin = false;
        if (suppliedSetupCode)
        {
            if (adminSetupCodeUsed || !IsAdminSetupCodeValid(request.AdminSetupCode))
            {
                return Results.Json(new
                {
                    message = "The one-time Admin setup code is invalid or has already been used."
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            isAdmin = true;
            adminSetupCodeUsed = true;
        }

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        string personalId = "MVR-" + Convert.ToHexString(
            RandomNumberGenerator.GetBytes(8));
        account = new AccountRecord(
            Guid.NewGuid().ToString("N"),
            email,
            displayName,
            personalId,
            isAdmin ? "Admin" : "User",
            Convert.ToBase64String(salt),
            DerivePasswordHash(password, salt),
            DateTime.UtcNow);

        if (!accounts.TryAdd(account.Id, account))
            return Results.Conflict(new { message = "Could not create the account." });

        SavePersistentState();
    }

    return Results.Ok(CreateAccountResponse(account));
});

// SIGN IN AND ISSUE A SHORT-LIVED ACCOUNT SESSION
app.MapPost("/api/auth/login", (LoginRequest request) =>
{
    string email = request.Email?.Trim().ToLowerInvariant() ?? "";
    var account = accounts.Values.FirstOrDefault(existing =>
        existing.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
    if (account == null)
    {
        return Results.Json(new { message = "Email or password is incorrect." },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    byte[] salt;
    byte[] expectedHash;
    try
    {
        salt = Convert.FromBase64String(account.PasswordSalt);
        expectedHash = Convert.FromBase64String(account.PasswordHash);
    }
    catch (FormatException)
    {
        return Results.Problem("Account credential data is invalid.");
    }

    byte[] suppliedHash = Rfc2898DeriveBytes.Pbkdf2(
        request.Password ?? "",
        salt,
        PasswordIterations,
        HashAlgorithmName.SHA256,
        expectedHash.Length);

    if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
        return Results.Json(new { message = "Email or password is incorrect." },
            statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(CreateAccountResponse(account));
});

app.MapGet("/api/auth/me", (HttpContext context) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    return Results.Ok(new
    {
        account!.Id,
        account.PersonalId,
        account.DisplayName,
        account.Email,
        account.Role
    });
});

app.MapPost("/api/admin/accounts/promote", (
    HttpContext context,
    PromoteAccountRequest request) =>
{
    if (!TryAuthenticateAccount(context, out var admin))
        return Results.Unauthorized();

    if (!IsAdmin(admin!))
    {
        return Results.Json(new
        {
            message = "Only Admin accounts can promote users."
        }, statusCode: StatusCodes.Status403Forbidden);
    }

    string email = request.Email?.Trim() ?? "";
    if (email.Length is < 5 or > 254 || !email.Contains('@'))
    {
        return Results.BadRequest(new { message = "Enter a valid account email." });
    }

    AccountRecord? targetAccount;
    bool changed = false;
    lock (stateLock)
    {
        targetAccount = accounts.Values.FirstOrDefault(account =>
            account.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
        if (targetAccount == null)
            return Results.NotFound(new { message = "No account exists with that email." });

        if (!IsAdmin(targetAccount))
        {
            targetAccount = targetAccount with { Role = "Admin" };
            accounts[targetAccount.Id] = targetAccount;
            SavePersistentState();
            changed = true;
        }
    }

    if (changed)
    {
        app.Logger.LogInformation(
            "Admin account {AdminAccountId} promoted account {TargetAccountId}",
            admin!.Id,
            targetAccount.Id);
    }

    return Results.Ok(new
    {
        email = targetAccount.Email,
        role = targetAccount.Role,
        changed
    });
});

// AGENT ENROLLMENT
app.MapPost("/api/agent/enroll", (
    HttpContext context,
    EnrollRequest request) =>
{
    string suppliedKey =
        context.Request.Headers["X-Muvie-Bootstrap-Key"].ToString();

    byte[] suppliedBytes = Encoding.UTF8.GetBytes(suppliedKey);
    byte[] expectedBytes = Encoding.UTF8.GetBytes(bootstrapKey);

    bool authorized =
        suppliedBytes.Length == expectedBytes.Length &&
        CryptographicOperations.FixedTimeEquals(
            suppliedBytes,
            expectedBytes);

    if (!authorized)
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(request.DeviceId) ||
        string.IsNullOrWhiteSpace(request.Name))
    {
        return Results.BadRequest(new
        {
            message = "Device ID and computer name are required."
        });
    }

    if (request.DeviceId.Length > 100 ||
        request.Name.Length > 100)
    {
        return Results.BadRequest(new
        {
            message = "Device ID or computer name is too long."
        });
    }

    string deviceToken = Convert.ToBase64String(
        RandomNumberGenerator.GetBytes(32));

    string tokenHash = Convert.ToHexString(
        SHA256.HashData(
            Encoding.UTF8.GetBytes(deviceToken)));

    var record = new AgentRecord(
        request.DeviceId,
        request.Name,
        tokenHash,
        DateTime.UtcNow
    );

    devices[request.DeviceId] = record;
    SavePersistentState();

    return Results.Ok(new
    {
        message = "Agent enrolled successfully.",
        deviceId = request.DeviceId,
        deviceToken
    });
});

// AGENT HEARTBEAT
app.MapPost("/api/agent/heartbeat", (
    HttpContext context,
    HeartbeatRequest request) =>
{
    if (!TryAuthenticateDevice(context, out var record))
        return Results.Unauthorized();

    if (record!.DeviceId != request.DeviceId)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var updatedRecord = record with
    {
        LastSeenUtc = DateTime.UtcNow
    };

    devices.TryUpdate(
        request.DeviceId,
        updatedRecord,
        record);
    SavePersistentState();

    return Results.Ok(new
    {
        message = "Heartbeat received.",
        deviceId = request.DeviceId,
        timeUtc = DateTime.UtcNow
    });
});

// CLAIM THIS VERIFIED AGENT FOR THE SIGNED-IN ACCOUNT
app.MapPost("/api/devices/claim", (
    HttpContext context,
    ClaimDeviceRequest request) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(request.DeviceId))
        return Results.BadRequest(new { message = "Device ID is required." });

    string deviceId = request.DeviceId;
    string deviceToken = context.Request.Headers["X-Muvie-Device-Token"].ToString();
    if (!TryAuthenticateDeviceToken(deviceToken, out var device) ||
        !device!.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase))
    {
        return Results.Unauthorized();
    }

    if (deviceOwners.TryGetValue(deviceId, out string? currentOwnerId) &&
        currentOwnerId != account!.Id &&
        !IsAdmin(account))
    {
        return Results.Conflict(new
        {
            message = "This PC is already linked to another account. Ask an Admin to reassign it."
        });
    }

    deviceOwners[deviceId] = account!.Id;
    SavePersistentState();

    return Results.Ok(new
    {
        deviceId,
        ownerPersonalId = account.PersonalId
    });
});

app.MapPost("/api/devices/enroll", (
    HttpContext context,
    EnrollAccountDeviceRequest request) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    string deviceId = request.DeviceId?.Trim().ToUpperInvariant() ?? "";
    string deviceName = request.Name?.Trim() ?? "";
    if (deviceId.Length != 27 ||
        !deviceId.StartsWith("MR-", StringComparison.Ordinal) ||
        !deviceId.Skip(3).All(Uri.IsHexDigit) ||
        deviceName.Length is < 1 or > 100)
    {
        return Results.BadRequest(new
        {
            message = "Enter a valid device ID and computer name."
        });
    }

    string deviceToken = Convert.ToBase64String(
        RandomNumberGenerator.GetBytes(32));
    string tokenHash = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(deviceToken)));

    lock (stateLock)
    {
        if (deviceOwners.TryGetValue(deviceId, out string? ownerId) &&
            ownerId != account!.Id)
        {
            return Results.Conflict(new
            {
                message = "This PC is already linked to another account."
            });
        }

        if (devices.ContainsKey(deviceId) &&
            !deviceOwners.ContainsKey(deviceId))
        {
            return Results.Conflict(new
            {
                message = "This PC is already enrolled. Ask an Admin to link it."
            });
        }

        devices[deviceId] = new AgentRecord(
            deviceId,
            deviceName,
            tokenHash,
            DateTime.UtcNow);
        deviceOwners[deviceId] = account!.Id;
        SavePersistentState();
    }

    return Results.Ok(new
    {
        deviceId,
        deviceToken,
        ownerPersonalId = account!.PersonalId
    });
});

// DEVICE STATUS: ADMINS SEE ALL; USERS SEE ONLY THEIR OWN
app.MapGet("/api/devices", (HttpContext context) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    IEnumerable<AgentRecord> visibleDevices = IsAdmin(account!)
        ? devices.Values
        : devices.Values.Where(device =>
            deviceOwners.TryGetValue(device.DeviceId, out string? ownerId) &&
            ownerId == account!.Id);

    var result = visibleDevices.Select(device => new
    {
        device.DeviceId,
        device.Name,
        device.LastSeenUtc,
        ownerPersonalId = deviceOwners.TryGetValue(
            device.DeviceId, out string? ownerId) &&
            accounts.TryGetValue(ownerId, out var owner)
                ? owner.PersonalId
                : null,
        status = DateTime.UtcNow - device.LastSeenUtc
            < TimeSpan.FromSeconds(90)
                ? "Online"
                : "Offline"
    });

    return Results.Ok(result);
});

// CREATE A REMOTE SESSION REQUEST
app.MapPost("/api/sessions", (
    HttpContext context,
    CreateSessionRequest request) =>
{
    if (!TryAuthenticateAccount(context, out var requesterAccount))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(request.TargetDeviceId) ||
        string.IsNullOrWhiteSpace(request.RequesterDeviceId))
        return Results.BadRequest(new
        {
            message = "Requester and target device IDs are required."
        });

    if (request.RequesterDeviceId.Equals(
            request.TargetDeviceId,
            StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new
        {
            message = "You cannot request a session with yourself."
        });

    if (!devices.TryGetValue(request.RequesterDeviceId, out var requesterDevice))
        return Results.NotFound(new { message = "Requester PC is not registered." });

    if (!IsAdmin(requesterAccount!) &&
        (!deviceOwners.TryGetValue(requesterDevice.DeviceId, out string? requesterOwnerId) ||
         requesterOwnerId != requesterAccount!.Id))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    if (DateTime.UtcNow - requesterDevice.LastSeenUtc > TimeSpan.FromSeconds(90))
    {
        return Results.BadRequest(new { message = "Your PC's MUVIE Agent is offline." });
    }

    if (!devices.TryGetValue(
        request.TargetDeviceId, out var target))
    {
        return Results.NotFound(new
        {
            message = "Target device is not registered."
        });
    }

    if (DateTime.UtcNow - target.LastSeenUtc >
        TimeSpan.FromSeconds(90))
    {
        return Results.BadRequest(new
        {
            message = "Target device is offline."
        });
    }

    var session = new SessionRecord(
        Guid.NewGuid(),
        requesterAccount!.Id,
        requesterDevice.DeviceId,
        requesterAccount.DisplayName,
        target.DeviceId,
        target.Name,
        "Pending",
        DateTime.UtcNow,
        DateTime.UtcNow.AddMinutes(2)
    );

    sessions[session.SessionId] = session;

    return Results.Ok(new
    {
        sessionId = session.SessionId,
        status = session.Status,
        targetDevice = session.TargetName,
        expiresUtc = session.ExpiresUtc
    });
});

// SESSION VISIBILITY IS ACCOUNT-SCOPED; ADMINS CAN AUDIT ALL SESSIONS
app.MapGet("/api/sessions", (HttpContext context) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    IEnumerable<SessionRecord> visibleSessions = IsAdmin(account!)
        ? sessions.Values
        : sessions.Values.Where(session =>
            session.RequesterAccountId == account!.Id ||
            deviceOwners.TryGetValue(session.TargetDeviceId, out string? ownerId) &&
            ownerId == account.Id);

    ExpireSessions();
    return Results.Ok(visibleSessions
        .OrderByDescending(session => session.CreatedUtc)
        .Select(session => new
        {
            session.SessionId,
            session.RequesterName,
            session.RequesterDeviceId,
            session.TargetDeviceId,
            session.TargetName,
            session.Status,
            canControl = IsAdmin(account!) ||
                         session.RequesterAccountId == account!.Id,
            session.CreatedUtc,
            session.ExpiresUtc
        }));
});

// TARGET AGENT CHECKS FOR PENDING REQUESTS
app.MapGet("/api/agent/sessions/pending", (
    HttpContext context) =>
{
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();

    ExpireSessions();

    var pending = sessions.Values
        .Where(session =>
            session.TargetDeviceId == device!.DeviceId &&
            session.Status == "Pending")
        .Select(session => new
        {
            session.SessionId,
            session.RequesterDeviceId,
            session.RequesterName,
            session.TargetName,
            session.CreatedUtc,
            session.ExpiresUtc
        });

    return Results.Ok(pending);
});

// TARGET AGENT APPROVES OR REJECTS A REQUEST
app.MapPost("/api/agent/sessions/{sessionId:guid}/decision", (
    HttpContext context,
    Guid sessionId,
    SessionDecisionRequest request) =>
{
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();

    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.TargetDeviceId != device!.DeviceId)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    if (session.Status != "Pending")
        return Results.BadRequest(new
        {
            message = "This session request is no longer pending.",
            status = session.Status
        });

    var updatedSession = session with
    {
        Status = request.Approved ? "Approved" : "Rejected",
        ExpiresUtc = request.Approved
            ? DateTime.UtcNow.AddMinutes(15)
            : session.ExpiresUtc
    };

    if (!sessions.TryUpdate(
        sessionId, updatedSession, session))
    {
        return Results.Conflict(new
        {
            message = "The session was updated by another request."
        });
    }

    return Results.Ok(new
    {
        sessionId,
        status = updatedSession.Status
    });
});

// REQUESTING OR TARGET DEVICE CHECKS SESSION STATUS
app.MapGet("/api/sessions/{sessionId:guid}", (
    HttpContext context,
    Guid sessionId) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (!AccountCanAccessSession(account!, session))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(new
    {
        session.SessionId,
        session.RequesterDeviceId,
        session.TargetDeviceId,
        session.Status,
        session.CreatedUtc,
        session.ExpiresUtc
    });
});

// TARGET AGENT UPLOADS A SCREEN FRAME AFTER THE SESSION IS APPROVED
app.MapPost("/api/agent/sessions/{sessionId:guid}/frame", (
    HttpContext context,
    Guid sessionId,
    FrameRequest request) =>
{
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.TargetDeviceId != device!.DeviceId ||
        session.Status != "Approved")
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    if (string.IsNullOrWhiteSpace(request.PngBase64))
        return Results.BadRequest(new { message = "Screen frame is required." });

    frames[sessionId] = new FrameRecord(
        request.PngBase64,
        request.Width,
        request.Height,
        DateTime.UtcNow);

    return Results.Ok(new { message = "Frame received." });
});

// APPROVED REQUESTER RETRIEVES THE LATEST SCREEN FRAME
app.MapGet("/api/sessions/{sessionId:guid}/frame", (
    HttpContext context,
    Guid sessionId) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (!AccountCanAccessSession(account!, session))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    if (session.Status != "Approved")
        return Results.Conflict(new { message = "Session is not approved." });

    if (!frames.TryGetValue(sessionId, out var frame))
        return Results.NotFound();

    return Results.Ok(new
    {
        frame.PngBase64,
        frame.Width,
        frame.Height,
        frame.CapturedUtc
    });
});

// TARGET AGENT LISTS APPROVED SESSIONS THAT ARE READY FOR STREAMING
app.MapGet("/api/agent/sessions/approved", (
    HttpContext context) =>
{
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();

    ExpireSessions();

    var approved = sessions.Values
        .Where(session =>
            session.TargetDeviceId == device!.DeviceId &&
            session.Status == "Approved")
        .Select(session => new
        {
            session.SessionId,
            session.RequesterDeviceId,
            session.RequesterName,
            session.TargetName
        });

    return Results.Ok(approved);
});

// APPROVED REQUESTER SENDS AUTHORIZED INPUT
app.MapPost("/api/sessions/{sessionId:guid}/input", (
    HttpContext context,
    Guid sessionId,
    RemoteInputRequest request) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.RequesterAccountId != account!.Id &&
        !IsAdmin(account))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    if (session.Status != "Approved")
        return Results.BadRequest(new { message = "Session is not approved." });

    remoteInputs
        .GetOrAdd(sessionId, _ => new ConcurrentQueue<RemoteInputRequest>())
        .Enqueue(request);

    return Results.Ok(new
    {
        sessionId,
        accepted = true,
        request.Type,
        request.X,
        request.Y,
        request.Data
    });
});

// TARGET AGENT POLLS AUTHORIZED INPUT QUEUE
app.MapGet("/api/agent/sessions/{sessionId:guid}/input", (
    HttpContext context,
    Guid sessionId) =>
{
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.TargetDeviceId != device!.DeviceId ||
        session.Status != "Approved")
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var queue = remoteInputs.GetOrAdd(
        sessionId,
        _ => new ConcurrentQueue<RemoteInputRequest>());

    var received = new List<RemoteInputRequest>();
    while (queue.TryDequeue(out var input))
        received.Add(input);

    return Results.Ok(received);
});

// REQUESTER OR TARGET ENDS AN ACTIVE SESSION
app.MapPost("/api/sessions/{sessionId:guid}/end", (
    HttpContext context,
    Guid sessionId) =>
{
    if (!TryAuthenticateAccount(context, out var account))
        return Results.Unauthorized();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (!IsAdmin(account!) &&
        session.RequesterAccountId != account!.Id &&
        (!deviceOwners.TryGetValue(session.TargetDeviceId, out string? ownerId) ||
         ownerId != account.Id))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var ended = session with { Status = "Ended" };
    if (!sessions.TryUpdate(sessionId, ended, session))
        return Results.Conflict();

    frames.TryRemove(sessionId, out _);
    remoteInputs.TryRemove(sessionId, out _);

    return Results.Ok(new
    {
        sessionId,
        status = ended.Status
    });
});

app.Run();

// REQUEST MODELS
record EnrollRequest(
    string? DeviceId,
    string? Name
);

record HeartbeatRequest(
    string? DeviceId
);

record CreateSessionRequest(
    string? RequesterDeviceId,
    string? TargetDeviceId
);

record ClaimDeviceRequest(
    string? DeviceId
);

record EnrollAccountDeviceRequest(
    string? DeviceId,
    string? Name
);

record SignUpRequest(
    string? Email,
    string? DisplayName,
    string? Password,
    string? AdminSetupCode
);

record LoginRequest(
    string? Email,
    string? Password
);

record PromoteAccountRequest(string? Email);

record SessionDecisionRequest(
    bool Approved
);

record FrameRequest(
    string PngBase64,
    int Width,
    int Height
);

record RemoteInputRequest(
    string Type,
    int X,
    int Y,
    string? Data
);

// INTERNAL DEVICE RECORD
record AgentRecord(
    string DeviceId,
    string Name,
    string TokenHash,
    DateTime LastSeenUtc
);

// INTERNAL SESSION RECORD
record SessionRecord(
    Guid SessionId,
    string RequesterAccountId,
    string RequesterDeviceId,
    string RequesterName,
    string TargetDeviceId,
    string TargetName,
    string Status,
    DateTime CreatedUtc,
    DateTime ExpiresUtc
);

record AccountRecord(
    string Id,
    string Email,
    string DisplayName,
    string PersonalId,
    string Role,
    string PasswordSalt,
    string PasswordHash,
    DateTime CreatedUtc
);

record AccountSessionRecord(
    string AccountId,
    DateTime ExpiresUtc
);

record PersistedServerState
{
    public List<AccountRecord> Accounts { get; init; } = [];
    public List<AgentRecord> Devices { get; init; } = [];
    public Dictionary<string, string> DeviceOwners { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);
    public bool AdminSetupCodeUsed { get; init; }
}

record FrameRecord(
    string PngBase64,
    int Width,
    int Height,
    DateTime CapturedUtc
);

public partial class Program { }
