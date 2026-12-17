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
- New users can select **Create an account** and sign up without an Admin setup code. They should leave that optional field blank to create a standard account.
- The initial Admin is created by entering the server's one-time setup code in the account creation form. Configure `Muvie__AdminSetupCode` in the server process environment, or place the code in `admin-setup-code.txt` next to the server startup script. Keep this value on the server only and give it to the initial Admin through a trusted channel. The code is consumed once and that state is persisted.
- An Admin can promote an existing account from the Dashboard's **Admin Account Management** panel. The promoted user must sign in again before the new role appears in their dashboard.
- Account passwords are stored as salted PBKDF2 hashes. Account access tokens expire after 12 hours and require signing in again after the application restarts.
- Server account, device and device-owner records are stored in `%LOCALAPPDATA%\MuvieRemote\server-state.json` by default. Active sessions and account tokens are held in memory and end when the server restarts.

## Network and security

The installer defaults to the hosted HTTPS server. Standard users create an account or sign in, and the Dashboard securely links that Windows profile's PC to the account; they do not need the server's bootstrap key. The bootstrap key remains private to the server for administrator-managed enrollment and must not be published or embedded in a public installer. A local-only installation generates its own key. The local development server binds only to loopback, and the installer rejects non-local HTTP URLs. Server state uses JSON-file persistence. Do not expose the development server directly to the public internet.

## Deploy the Server to Render

The repository includes a Render Blueprint and Dockerfile for the .NET 8 Server. In Render, create a Blueprint from the `main` branch and review the service plan before deploying. The Blueprint uses a paid 0.5 CPU / 512 MB web service and a 1 GB persistent disk; check Render's current pricing before confirming deployment.

Before deploying, set the following secret environment variables in Render. Do not commit their values:

- `Muvie__BootstrapKey`: a long, randomly generated server-only secret. Standard Windows users do not need this value; keep it private and do not enter it into or distribute it with the installer.
- `Muvie__AdminSetupCode`: a separate one-time code for creating the initial Admin account.

The Blueprint binds the Server to Render's HTTP port, stores account and device state on `/var/data`, and uses `/api/health` for health checks. Render supplies the public HTTPS address after deployment. Configure each Windows installation to use that HTTPS address, then create an account or sign in; the Dashboard links the PC to that account.

Keep the bootstrap key and Admin setup code private. The Server's public HTTPS endpoint does not bypass account authentication or the target PC's per-session approval prompt. Active sessions and account tokens are in memory and end when the Server restarts.
