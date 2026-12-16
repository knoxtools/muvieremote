
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

var devices = new ConcurrentDictionary<string, AgentRecord>();
var sessions = new ConcurrentDictionary<Guid, SessionRecord>();
var frames = new ConcurrentDictionary<Guid, FrameRecord>();
var remoteInputs = new ConcurrentDictionary<Guid, ConcurrentQueue<RemoteInputRequest>>();

string bootstrapKey =
    builder.Configuration["Muvie:BootstrapKey"]
    ?? throw new InvalidOperationException(
        "Muvie:BootstrapKey is missing from configuration."
    );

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
        return Results.Forbid();

    var updatedRecord = record with
    {
        LastSeenUtc = DateTime.UtcNow
    };

    devices.TryUpdate(
        request.DeviceId,
        updatedRecord,
        record);

    return Results.Ok(new
    {
        message = "Heartbeat received.",
        deviceId = request.DeviceId,
        timeUtc = DateTime.UtcNow
    });
});

// DEVICE STATUS
app.MapGet("/api/devices", (HttpContext context) =>
{
    if (!TryAuthenticateDevice(context, out _))
        return Results.Unauthorized();

    var result = devices.Values.Select(device => new
    {
        device.DeviceId,
        device.Name,
        device.LastSeenUtc,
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
    if (!TryAuthenticateDevice(context, out var requester))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(request.TargetDeviceId))
        return Results.BadRequest(new
        {
            message = "Target device ID is required."
        });

    if (requester!.DeviceId == request.TargetDeviceId)
        return Results.BadRequest(new
        {
            message = "You cannot request a session with yourself."
        });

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
        requester.DeviceId,
        requester.Name,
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
        return Results.Forbid();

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
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();

    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.RequesterDeviceId != device!.DeviceId &&
        session.TargetDeviceId != device.DeviceId)
        return Results.Forbid();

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
        return Results.Forbid();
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
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.RequesterDeviceId != device!.DeviceId &&
        session.TargetDeviceId != device.DeviceId)
    {
        return Results.Forbid();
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
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();
    ExpireSessions();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.RequesterDeviceId != device!.DeviceId)
        return Results.Forbid();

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
        return Results.Forbid();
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
    if (!TryAuthenticateDevice(context, out var device))
        return Results.Unauthorized();

    if (!sessions.TryGetValue(sessionId, out var session))
        return Results.NotFound();

    if (session.RequesterDeviceId != device!.DeviceId &&
        session.TargetDeviceId != device.DeviceId)
    {
        return Results.Forbid();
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
    string DeviceId,
    string Name
);

record HeartbeatRequest(
    string DeviceId
);

record CreateSessionRequest(
    string TargetDeviceId
);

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
    string RequesterDeviceId,
    string RequesterName,
    string TargetDeviceId,
    string TargetName,
    string Status,
    DateTime CreatedUtc,
    DateTime ExpiresUtc
);

record FrameRecord(
    string PngBase64,
    int Width,
    int Height,
    DateTime CapturedUtc
);
