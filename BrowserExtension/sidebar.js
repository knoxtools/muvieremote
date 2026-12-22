"use strict";

const api = globalThis.browser ?? globalThis.chrome;
const SERVER_URL = "https://muvie-remote-server-production.up.railway.app";
const state = {
    accountToken: null,
    deviceToken: null,
    deviceId: null,
    pending: [],
    activeShareId: null,
    sharedTabId: null,
    shareTimer: null,
    requestTimer: null,
    requesterSessionId: null,
    lastMouseSent: 0,
    signingUp: false,
    trustedTargets: []
};

function call(target, method, ...args) {
    return target[method](...args);
}

async function storageGet(keys) {
    return call(api.storage.local, "get", keys);
}

async function storageSet(values) {
    return call(api.storage.local, "set", values);
}

async function storageRemove(keys) {
    return call(api.storage.local, "remove", keys);
}

function showError(message) {
    document.getElementById("error").textContent = message;
}

async function apiRequest(path, { method = "GET", token, body } = {}) {
    const headers = {};
    if (token) {
        headers.Authorization = `Bearer ${token}`;
    }
    if (body !== undefined) {
        headers["Content-Type"] = "application/json";
    }

    const response = await fetch(`${SERVER_URL}${path}`, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body)
    });
    const text = await response.text();
    let result = null;
    if (text) {
        try {
            result = JSON.parse(text);
        } catch {
            result = { message: text };
        }
    }
    if (!response.ok) {
        throw new Error(result?.message ?? result?.title ??
            `Server returned HTTP ${response.status}.`);
    }
    return result;
}

function makeDeviceId() {
    const bytes = crypto.getRandomValues(new Uint8Array(12));
    return `MR-${Array.from(bytes, value =>
        value.toString(16).padStart(2, "0")).join("").toUpperCase()}`;
}

function browserName() {
    const ua = navigator.userAgent;
    if (ua.includes("Firefox")) return "Firefox";
    if (ua.includes("Edg/")) return "Microsoft Edge";
    return "Chrome";
}

async function enrollBrowser(accountToken, existingId) {
    const deviceId = existingId || makeDeviceId();
    const result = await apiRequest("/api/devices/enroll", {
        method: "POST",
        token: accountToken,
        body: {
            DeviceId: deviceId,
            Name: `MUVIE ${browserName()} browser`
        }
    });
    if (!result.deviceToken) {
        throw new Error("The server did not return this browser's device token.");
    }
    state.accountToken = accountToken;
    state.deviceId = deviceId;
    state.deviceToken = result.deviceToken;
    await storageSet({
        accountToken,
        deviceId,
        deviceToken: result.deviceToken,
        accountEmail: document.getElementById("email").value.trim()
    });
}

async function setAuthenticatedView() {
    document.getElementById("authView").classList.add("hidden");
    document.getElementById("appView").classList.remove("hidden");
    document.getElementById("accountLabel").textContent =
        `Signed in as ${await getAccountLabel()}`;
    document.getElementById("deviceId").textContent = state.deviceId;
    document.getElementById("connection").textContent = "Connecting";
    await loadTrustedTargets();
    await refreshState();
    if (!state.requestTimer) {
        state.requestTimer = setInterval(() => {
            void refreshState().catch(error => showError(error.message));
        }, 2000);
    }
}

async function getAccountLabel() {
    const stored = await storageGet(["accountEmail"]);
    return stored.accountEmail || "MUVIE account";
}

async function refreshState() {
    if (!state.deviceToken || !state.deviceId) {
        return;
    }
    await apiRequest("/api/agent/heartbeat", {
        method: "POST",
        token: state.deviceToken,
        body: { DeviceId: state.deviceId }
    });
    document.getElementById("connection").textContent = "Online";

    const pending = await apiRequest("/api/agent/sessions/pending", {
        token: state.deviceToken
    });
    state.pending = Array.isArray(pending) ? pending : [];
    renderPending();
    await refreshApprovedSessions();
    await refreshRequesterSession();
}

function renderPending() {
    const root = document.getElementById("pendingSessions");
    root.replaceChildren();
    if (state.pending.length === 0) {
        root.innerHTML = '<p class="hint">No pending requests.</p>';
        return;
    }

    for (const session of state.pending) {
        const card = document.createElement("div");
        card.className = "request";
        const summary = document.createElement("p");
        summary.textContent = `${session.requesterName || "A MUVIE user"} requested access to this browser.`;
        card.append(summary);
        const actions = document.createElement("div");
        actions.className = "request-actions";
        const approve = document.createElement("button");
        approve.textContent = "Approve";
        approve.addEventListener("click", () => void decideSession(session, true));
        const reject = document.createElement("button");
        reject.textContent = "Reject";
        reject.className = "danger";
        reject.addEventListener("click", () => void decideSession(session, false));
        actions.append(approve, reject);
        card.append(actions);
        root.append(card);
    }
}

async function decideSession(session, approved) {
    showError("");
    await apiRequest(`/api/agent/sessions/${session.sessionId}/decision`, {
        method: "POST",
        token: state.deviceToken,
        body: { Approved: approved }
    });
    if (approved) {
        state.activeShareId = session.sessionId;
        document.getElementById("shareControls").classList.remove("hidden");
        document.getElementById("shareStatus").textContent =
            "Approved. Sharing has not started yet. Choose the tab you want to share.";
        document.getElementById("startShare").classList.remove("hidden");
    }
    await refreshState();
}

async function requestBrowserShare() {
    showError("");
    const [tab] = await call(api.tabs, "query", {
        active: true,
        currentWindow: true
    });
    if (!tab?.id || !tab.url) {
        throw new Error("Select a web page tab before starting browser sharing.");
    }
    const url = new URL(tab.url);
    if (!["http:", "https:"].includes(url.protocol)) {
        throw new Error("Browser sharing is limited to normal web pages.");
    }

    const granted = await call(api.permissions, "request", {
        origins: [`${url.origin}/*`]
    });
    if (!granted) {
        throw new Error("Allow access to this site to share its browser tab.");
    }

    await call(api.scripting, "executeScript", {
        target: { tabId: tab.id },
        files: ["content.js"]
    });
    state.sharedTabId = tab.id;
    document.getElementById("startShare").classList.add("hidden");
    document.getElementById("stopShare").classList.remove("hidden");
    document.getElementById("shareStatus").textContent =
        `Sharing this tab only: ${url.hostname}. Switch tabs to stop sharing.`;
    state.shareTimer = setInterval(() => {
        void uploadTabFrame().catch(error => showError(error.message));
    }, 900);
    await uploadTabFrame();
}

async function uploadTabFrame() {
    if (!state.activeShareId || state.sharedTabId == null) {
        return;
    }
    const [tab] = await call(api.tabs, "query", {
        active: true,
        currentWindow: true
    });
    if (tab?.id !== state.sharedTabId) {
        await stopBrowserShare("Tab changed; sharing stopped.");
        return;
    }

    const dataUrl = await call(api.tabs, "captureVisibleTab", tab.windowId, {
        format: "jpeg",
        quality: 60
    });
    const image = new Image();
    image.src = dataUrl;
    await image.decode();
    const pngBase64 = dataUrl.slice(dataUrl.indexOf(",") + 1);
    await apiRequest(`/api/agent/sessions/${state.activeShareId}/frame`, {
        method: "POST",
        token: state.deviceToken,
        body: {
            PngBase64: pngBase64,
            Width: image.naturalWidth,
            Height: image.naturalHeight
        }
    });
}

async function pollIncomingInput(sessionId) {
    if (!state.deviceToken || state.sharedTabId == null) {
        return;
    }
    const inputs = await apiRequest(
        `/api/agent/sessions/${sessionId}/input`,
        { token: state.deviceToken });
    for (const input of inputs ?? []) {
        let keyboard = {};
        if (input.type === "keydown" || input.type === "keyup") {
            try {
                keyboard = JSON.parse(input.data || "{}");
            } catch {
                keyboard = { key: input.data, code: input.data };
            }
        }
        await call(api.tabs, "sendMessage", state.sharedTabId, {
            source: "muvie-remote",
            input: {
                type: input.type,
                x: input.x,
                y: input.y,
                button: input.data,
                key: keyboard.key,
                code: keyboard.code
            }
        });
    }
}

async function refreshApprovedSessions() {
    const approved = await apiRequest("/api/agent/sessions/approved", {
        token: state.deviceToken
    });
    if (!state.activeShareId && (approved ?? []).length > 0) {
        state.activeShareId = approved[0].sessionId;
        document.getElementById("shareControls").classList.remove("hidden");
        document.getElementById("startShare").classList.remove("hidden");
        document.getElementById("shareStatus").textContent =
            "A session is approved. Choose the current tab to start browser-only sharing.";
    }
    if (state.activeShareId &&
        !(approved ?? []).some(item => item.sessionId === state.activeShareId)) {
        await stopBrowserShare("The session ended.");
        state.activeShareId = null;
    }
    if (state.activeShareId && state.sharedTabId != null) {
        await pollIncomingInput(state.activeShareId);
    }
}

async function stopBrowserShare(message) {
    if (state.shareTimer) {
        clearInterval(state.shareTimer);
        state.shareTimer = null;
    }
    const sessionId = state.activeShareId;
    state.sharedTabId = null;
    state.activeShareId = null;
    if (sessionId && state.accountToken) {
        try {
            await apiRequest(`/api/sessions/${sessionId}/end`, {
                method: "POST",
                token: state.accountToken
            });
        } catch (error) {
            console.warn("Could not end browser session.", error);
        }
    }
    document.getElementById("shareStatus").textContent = message;
    document.getElementById("startShare").classList.remove("hidden");
    document.getElementById("stopShare").classList.add("hidden");
    document.getElementById("shareControls").classList.add("hidden");
}

async function createSession() {
    showError("");
    const targetDeviceId = document.getElementById("targetDeviceId").value.trim();
    if (!/^MR-[0-9A-Fa-f]{24}$/.test(targetDeviceId)) {
        throw new Error("Enter a valid browser device ID (MR- plus 24 hex characters).");
    }
    const session = await apiRequest("/api/sessions", {
        method: "POST",
        token: state.accountToken,
        body: {
            RequesterDeviceId: state.deviceId,
            TargetDeviceId: targetDeviceId
        }
    });
    state.requesterSessionId = session.sessionId;
    document.getElementById("requestStatus").textContent =
        "Request sent. Waiting for the browser user to approve.";
}

function targetStorageKey() {
    return `trustedTargets:${(document.getElementById("email").value || "").trim().toLowerCase()}`;
}

async function loadTrustedTargets() {
    const stored = await storageGet([targetStorageKey()]);
    state.trustedTargets = stored[targetStorageKey()] ?? [];
    renderTrustedTargets();
}

function renderTrustedTargets() {
    const root = document.getElementById("trustedTargets");
    root.replaceChildren();
    if (state.trustedTargets.length === 0) {
        const empty = document.createElement("p");
        empty.className = "hint";
        empty.textContent = "No saved browser IDs.";
        root.append(empty);
        return;
    }

    for (const target of state.trustedTargets) {
        const row = document.createElement("div");
        row.className = "request";
        const heading = document.createElement("p");
        heading.textContent = `${target.label} (${target.deviceId})`;
        row.append(heading);
        const actions = document.createElement("div");
        actions.className = "request-actions";
        const connect = document.createElement("button");
        connect.textContent = "Connect";
        connect.addEventListener("click", () => {
            document.getElementById("targetDeviceId").value = target.deviceId;
            void createSession().catch(error => showError(error.message));
        });
        const forget = document.createElement("button");
        forget.textContent = "Forget";
        forget.className = "danger";
        forget.addEventListener("click", () => {
            void forgetTarget(target.deviceId).catch(error => showError(error.message));
        });
        actions.append(connect, forget);
        row.append(actions);
        root.append(row);
    }
}

async function rememberTarget() {
    showError("");
    const deviceId = document.getElementById("targetDeviceId").value.trim().toUpperCase();
    if (!/^MR-[0-9A-F]{24}$/.test(deviceId)) {
        throw new Error("Enter a valid browser device ID before saving it.");
    }
    const labelInput = document.getElementById("targetLabel").value.trim();
    const label = labelInput || deviceId;
    state.trustedTargets = [
        ...state.trustedTargets.filter(target => target.deviceId !== deviceId),
        { deviceId, label }
    ];
    await storageSet({ [targetStorageKey()]: state.trustedTargets });
    renderTrustedTargets();
}

async function forgetTarget(deviceId) {
    state.trustedTargets =
        state.trustedTargets.filter(target => target.deviceId !== deviceId);
    await storageSet({ [targetStorageKey()]: state.trustedTargets });
    renderTrustedTargets();
}

async function refreshRequesterSession() {
    if (!state.requesterSessionId) {
        return;
    }
    const session = await apiRequest(
        `/api/sessions/${state.requesterSessionId}`,
        { token: state.accountToken });
    document.getElementById("requestStatus").textContent =
        `Browser session: ${session.status}.`;
    if (session.status === "Ended" || session.status === "Rejected" ||
        session.status === "Expired") {
        state.requesterSessionId = null;
        document.getElementById("viewerWrap").classList.add("hidden");
        return;
    }
    if (session.status !== "Approved") {
        return;
    }

    document.getElementById("viewerWrap").classList.remove("hidden");
    let frame;
    try {
        frame = await apiRequest(
            `/api/sessions/${state.requesterSessionId}/frame`,
            { token: state.accountToken });
    } catch (error) {
        if (error.message.includes("HTTP 404")) {
            document.getElementById("requestStatus").textContent =
                "Approved. Waiting for the browser user to start sharing a tab.";
            return;
        }
        throw error;
    }
    const image = document.getElementById("remoteFrame");
    image.src = `data:image/jpeg;base64,${frame.pngBase64}`;
}

async function sendRemoteInput(type, event, data = null) {
    if (!state.requesterSessionId ||
        document.getElementById("remoteFrame").naturalWidth === 0) {
        return;
    }
    const image = document.getElementById("remoteFrame");
    let x = 0;
    let y = 0;
    if (type !== "keydown" && type !== "keyup") {
        const bounds = image.getBoundingClientRect();
        const scale = Math.min(
            bounds.width / image.naturalWidth,
            bounds.height / image.naturalHeight);
        const renderedWidth = image.naturalWidth * scale;
        const renderedHeight = image.naturalHeight * scale;
        const left = bounds.left + (bounds.width - renderedWidth) / 2;
        const top = bounds.top + (bounds.height - renderedHeight) / 2;
        x = (event.clientX - left) / scale;
        y = (event.clientY - top) / scale;
        if (x < 0 || y < 0 ||
            x >= image.naturalWidth || y >= image.naturalHeight) {
            return;
        }
    }
    if (type === "mousemove") {
        const now = Date.now();
        if (now - state.lastMouseSent < 100) return;
        state.lastMouseSent = now;
    }

    await apiRequest(`/api/sessions/${state.requesterSessionId}/input`, {
        method: "POST",
        token: state.accountToken,
        body: {
            Type: type,
            X: Math.round(x),
            Y: Math.round(y),
            Data: type === "keydown" || type === "keyup"
                ? JSON.stringify({ key: data, code: event.code })
                : data
        }
    });
}

async function endRequesterSession() {
    if (!state.requesterSessionId) return;
    await apiRequest(`/api/sessions/${state.requesterSessionId}/end`, {
        method: "POST",
        token: state.accountToken
    });
    state.requesterSessionId = null;
    document.getElementById("viewerWrap").classList.add("hidden");
    document.getElementById("requestStatus").textContent = "Session ended.";
}

async function submitAuth(event) {
    event.preventDefault();
    showError("");
    const endpoint = state.signingUp ? "signup" : "login";
    const account = await apiRequest(`/api/auth/${endpoint}`, {
        method: "POST",
        body: {
            Email: document.getElementById("email").value.trim(),
            DisplayName: state.signingUp
                ? document.getElementById("displayName").value.trim()
                : null,
            Password: document.getElementById("password").value,
            AdminSetupCode: state.signingUp
                ? document.getElementById("adminCode").value.trim()
                : null
        }
    });
    if (!account.accessToken) {
        throw new Error("The server returned an invalid sign-in response.");
    }
    const stored = await storageGet(["deviceId"]);
    await enrollBrowser(account.accessToken, stored.deviceId);
    await storageSet({ accountEmail: account.email });
    await setAuthenticatedView();
}

async function initialize() {
    const stored = await storageGet([
        "accountToken",
        "deviceId",
        "deviceToken",
        "accountEmail"
    ]);
    if (stored.accountToken && stored.deviceId && stored.deviceToken) {
        state.accountToken = stored.accountToken;
        state.deviceId = stored.deviceId;
        state.deviceToken = stored.deviceToken;
        document.getElementById("email").value = stored.accountEmail ?? "";
        try {
            await setAuthenticatedView();
        } catch (error) {
            document.getElementById("connection").textContent = "Sign in needed";
            showError(`${error.message} Sign out and sign in again if the account token has expired.`);
        }
    }
}

document.getElementById("authForm").addEventListener("submit", event => {
    void submitAuth(event).catch(error => showError(error.message));
});
document.getElementById("toggleAuth").addEventListener("click", () => {
    state.signingUp = !state.signingUp;
    document.getElementById("authHeading").textContent =
        state.signingUp ? "Create account" : "Sign in";
    document.getElementById("submitAuth").textContent =
        state.signingUp ? "Create account" : "Sign in";
    document.getElementById("toggleAuth").textContent =
        state.signingUp ? "Back to sign in" : "Create an account";
    document.getElementById("nameLabel").classList.toggle("hidden", !state.signingUp);
    document.getElementById("adminCodeLabel").classList.toggle("hidden", !state.signingUp);
});
document.getElementById("logout").addEventListener("click", async () => {
    if (state.activeShareId) await stopBrowserShare("Signed out.");
    if (state.requestTimer) clearInterval(state.requestTimer);
    await storageRemove(["accountToken", "deviceToken", "deviceId", "accountEmail"]);
    location.reload();
});
document.getElementById("copyDeviceId").addEventListener("click", async () => {
    await navigator.clipboard.writeText(state.deviceId);
    document.getElementById("copyDeviceId").textContent = "Copied";
});
document.getElementById("startShare").addEventListener("click", () => {
    void requestBrowserShare().catch(error => showError(error.message));
});
document.getElementById("stopShare").addEventListener("click", () => {
    void stopBrowserShare("Sharing stopped by the local user.");
});
document.getElementById("requestSession").addEventListener("click", () => {
    void createSession().catch(error => showError(error.message));
});
document.getElementById("rememberTarget").addEventListener("click", () => {
    void rememberTarget().catch(error => showError(error.message));
});
document.getElementById("endSession").addEventListener("click", () => {
    void endRequesterSession().catch(error => showError(error.message));
});
const remoteFrame = document.getElementById("remoteFrame");
remoteFrame.addEventListener("mousemove", event => {
    void sendRemoteInput("mousemove", event);
});
remoteFrame.addEventListener("mousedown", event => {
    remoteFrame.focus();
    void sendRemoteInput("mousedown", event, event.button === 2 ? "right" :
        event.button === 1 ? "middle" : "left");
});
remoteFrame.addEventListener("mouseup", event => {
    void sendRemoteInput("mouseup", event, event.button === 2 ? "right" :
        event.button === 1 ? "middle" : "left");
});
remoteFrame.addEventListener("contextmenu", event => event.preventDefault());
remoteFrame.addEventListener("keydown", event => {
    event.preventDefault();
    void sendRemoteInput("keydown", { clientX: 0, clientY: 0 }, event.key);
});
remoteFrame.addEventListener("keyup", event => {
    event.preventDefault();
    void sendRemoteInput("keyup", { clientX: 0, clientY: 0 }, event.key);
});
api.tabs.onActivated.addListener(info => {
    if (state.activeShareId && state.sharedTabId !== null &&
        info.tabId !== state.sharedTabId) {
        void stopBrowserShare("Tab changed; sharing stopped.");
    }
});
api.tabs.onUpdated.addListener((tabId, changeInfo) => {
    if (state.activeShareId && tabId === state.sharedTabId && changeInfo.url) {
        void stopBrowserShare("The shared page navigated; sharing stopped.");
    }
});
document.addEventListener("visibilitychange", () => {
    if (document.hidden && state.activeShareId) {
        void stopBrowserShare("The browser sharing panel was hidden; sharing stopped.");
    }
});

void initialize().catch(error => showError(error.message));
