"use strict";

const api = globalThis.browser ?? globalThis.chrome;
const SERVER_URL = "https://muvie-remote-server-production.up.railway.app";
const HEARTBEAT_ALARM = "muvie-device-heartbeat";
const PENDING_ALARM = "muvie-pending-session-check";

function call(target, method, ...args) {
    return target[method](...args);
}

async function openSupportPanel(tab) {
    if (api.sidePanel?.open) {
        await call(api.sidePanel, "open", { windowId: tab.windowId });
        return;
    }

    if (api.sidebarAction?.open) {
        await call(api.sidebarAction, "open");
        return;
    }

    await call(api.tabs, "create", {
        url: api.runtime.getURL("sidebar.html")
    });
}

async function notifyPendingSessions() {
    const stored = await call(api.storage.local, "get", [
        "deviceToken",
        "notifiedSessions"
    ]);
    if (!stored.deviceToken) {
        return;
    }

    const response = await fetch(`${SERVER_URL}/api/agent/sessions/pending`, {
        headers: {
            Authorization: `Bearer ${stored.deviceToken}`
        }
    });
    if (!response.ok) {
        return;
    }

    const pending = await response.json();
    const currentIds = pending.map(session => session.sessionId);
    const notified = new Set(stored.notifiedSessions ?? []);
    for (const session of pending) {
        if (notified.has(session.sessionId)) {
            continue;
        }

        await call(api.notifications, "create", `muvie-${session.sessionId}`, {
            type: "basic",
            iconUrl: api.runtime.getURL("icons/icon128.png"),
            title: "MUVIE remote session request",
            message: `${session.requesterName} is requesting browser access. Open MUVIE REMOTE to review and approve or reject.`,
            priority: 2
        });
        notified.add(session.sessionId);
    }

    await call(api.storage.local, "set", {
        notifiedSessions: [...notified].filter(id => currentIds.includes(id))
    });
}

async function keepDeviceOnline() {
    const stored = await call(api.storage.local, "get", [
        "deviceId",
        "deviceToken"
    ]);
    if (!stored.deviceId || !stored.deviceToken) {
        return;
    }

    try {
        const response = await fetch(`${SERVER_URL}/api/agent/heartbeat`, {
            method: "POST",
            headers: {
                Authorization: `Bearer ${stored.deviceToken}`,
                "Content-Type": "application/json"
            },
            body: JSON.stringify({ deviceId: stored.deviceId })
        });
        if (response.status === 401) {
            await call(api.storage.local, "remove", [
                "deviceId",
                "deviceToken"
            ]);
            await call(api.notifications, "create", "muvie-signin-required", {
                type: "basic",
                iconUrl: api.runtime.getURL("icons/icon128.png"),
                title: "MUVIE REMOTE sign-in required",
                message: "Open the MUVIE REMOTE browser panel and sign in again."
            });
        }
    } catch (error) {
        console.warn("MUVIE browser heartbeat failed.", error);
    }
}

async function initialize() {
    await call(api.alarms, "create", HEARTBEAT_ALARM, {
        periodInMinutes: 1
    });
    await call(api.alarms, "create", PENDING_ALARM, {
        periodInMinutes: 1
    });

    if (api.sidePanel?.setPanelBehavior) {
        try {
            await call(api.sidePanel, "setPanelBehavior", {
                openPanelOnActionClick: true
            });
        } catch (error) {
            console.warn("Could not configure the MUVIE side panel.", error);
        }
    }
}

api.runtime.onInstalled.addListener(() => {
    void initialize();
});
api.runtime.onStartup?.addListener(() => {
    void initialize();
});
api.alarms.onAlarm.addListener(alarm => {
    if (alarm.name === HEARTBEAT_ALARM) {
        void keepDeviceOnline();
    } else if (alarm.name === PENDING_ALARM) {
        void notifyPendingSessions();
    }
});
api.notifications.onClicked.addListener(() => {
    void openSupportPanel({ windowId: api.windows.WINDOW_ID_CURRENT });
});
if (api.action?.onClicked) {
    api.action.onClicked.addListener(tab => {
        void openSupportPanel(tab);
    });
} else if (api.browserAction?.onClicked) {
    api.browserAction.onClicked.addListener(() => {
        void openSupportPanel({ windowId: api.windows.WINDOW_ID_CURRENT });
    });
}

void initialize();
