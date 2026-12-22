# MUVIE REMOTE

Windows remote support for PCs whose users authorize each session.

## Request a session

1. Install MUVIE REMOTE on both PCs and configure them to use the same MUVIE Server.
2. Open the Dashboard and create an account or sign in. The Dashboard links this PC and starts the Agent automatically; its visible prompt asks the PC's user to enable remote support. For first-time setup, use the Dashboard rather than launching `MuvieRemote.Agent.exe` directly so the PC can be linked to the signed-in account.
3. Keep the Agent running. It links to the signed-in account using its locally protected device credential.
4. On the target PC, open the dashboard and share its **This PC Device ID**.
5. On the requesting PC, open **Remote Sessions**, enter that ID, and select **Request Access**.
6. The target PC displays the requester's account name. Its user must approve before screen capture or remote input begins. The remote cursor remains visible.
7. Sessions expire after 15 minutes. Either account owner or an Admin can disconnect.

Device IDs are generated once per Windows user profile and remain stable on that installation. Do not share device IDs publicly; they identify a PC but do not grant access by themselves. Declining the Agent's enable-support prompt keeps the Agent offline; open the Dashboard again or use the Start menu's **MUVIE REMOTE Agent** shortcut to try again.

## Browser-only support

The optional Chrome, Edge, and Firefox extension registers a browser profile as a separate device and allows sharing the currently selected web tab only. It sends online heartbeats while the browser is open. Install from the test packages and instructions in [BrowserExtension/README.md](./BrowserExtension/README.md); store distribution requires the publisher's store accounts and review. The extension asks for permission to the specific site being shared, stops when the tab changes or the sidebar is hidden, and requires the target user to approve each session. Saved browser IDs make repeat connection requests easier, but never bypass session approval.

The Windows installer starts the visible Agent at Windows sign-in. The Agent still asks the local user to enable support, and every remote session still requires that PC's approval. It is not a Windows service and cannot report online while the PC is off, asleep, signed out, or disconnected.

## Accounts and roles

- Each account has a unique personal ID. Standard accounts can see only PCs linked to their account, and can request sessions from their own linked PC.
- An Admin account can see every enrolled PC and session and can open or control approved sessions. Admin access never bypasses the target PC's approval prompt.
- New users can select **Create an account** and sign up without an Admin setup code. They should leave that optional field blank to create a standard account.
- The initial Admin is created by entering the server's one-time setup code in the account creation form. Configure `Muvie__AdminSetupCode` in the server process environment, or place the code in `admin-setup-code.txt` next to the server startup script. Keep this value on the server only and give it to the initial Admin through a trusted channel. The code is consumed once and that state is persisted.
- An Admin can promote an existing account from the Dashboard's **Admin Account Management** panel. The promoted user must sign in again before the new role appears in their dashboard.
- Account passwords are stored as salted PBKDF2 hashes. Account access tokens expire after 12 hours and require signing in again after the application restarts.
- Server account, device and device-owner records are stored in `%LOCALAPPDATA%\MuvieRemote\server-state.json` by default. Active sessions and account tokens are held in memory and end when the server restarts.

## Network and security

The public Windows installer configures the official Railway-hosted server at `https://muvie-remote-server-production.up.railway.app`; the hosted service is shared and does not need to be started on each user's PC. Users create an account or sign in, and the Dashboard securely links that Windows profile's PC to the account. The server bootstrap key remains private to the server and is not embedded in or distributed with the installer.

The Railway service uses `/api/health` for health checks. Keep the bootstrap key and Admin setup code private. The public HTTPS endpoint still requires account authentication and the target PC's visible approval for every remote session.
