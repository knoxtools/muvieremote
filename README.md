# MUVIE REMOTE

Windows remote support for PCs whose users authorize each session.

## Request a session

1. Install MUVIE REMOTE on both PCs and configure them to use the same MUVIE Server.
2. On each PC, manually start **MUVIE REMOTE Agent** from the Start menu. It opens visibly and asks the local user to enable support; it does not auto-start.
3. Create an account or sign in on each PC. Each Agent is linked to an account using its locally protected device credential.
4. On the target PC, open the dashboard and share its **This PC Device ID**.
5. On the requesting PC, open **Remote Sessions**, enter that ID, and select **Request Access**.
6. The target PC displays the requester's account name. Its user must approve before screen capture or remote input begins. The remote cursor remains visible.
7. Sessions expire after 15 minutes. Either account owner or an Admin can disconnect.

Device IDs are generated once per Windows user profile and remain stable on that installation. Do not share device IDs publicly; they identify a PC but do not grant access by themselves.

## Accounts and roles

- Each account has a unique personal ID. Standard accounts can see only PCs linked to their account, and can request sessions from their own linked PC.
- An Admin account can see every enrolled PC and session and can open or control approved sessions. Admin access never bypasses the target PC's approval prompt.
- The initial Admin is created by entering the server's one-time setup code in the account creation form. Configure `Muvie__AdminSetupCode` in the server process environment, or place the code in `admin-setup-code.txt` next to the server startup script. Keep this value on the server only and give it to the initial Admin through a trusted channel. The code is consumed once and that state is persisted.
- Account passwords are stored as salted PBKDF2 hashes. Account access tokens expire after 12 hours and require signing in again after the application restarts.
- Server account, device and device-owner records are stored in `%LOCALAPPDATA%\MuvieRemote\server-state.json` by default. Active sessions and account tokens are held in memory and end when the server restarts.

## Network and security

The server and Agents must be able to reach one another; the server's bootstrap enrollment key must match on enrolled PCs. The local development server binds only to loopback, and the installer rejects non-local HTTP URLs. Server state uses JSON-file persistence. A public deployment still requires a configured HTTPS host and production-grade hosting and data protection. Do not expose the development server directly to the public internet.
