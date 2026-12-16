# MUVIE REMOTE

Windows remote support for PCs whose users authorize each session.

## Request a session

1. Install MUVIE REMOTE on both PCs and configure them to use the same MUVIE Server.
2. On the target PC, open the dashboard and copy its **This PC Device ID**.
3. On the requesting PC, open **Remote Sessions**, enter that ID, and select **Request Access**.
4. The target PC displays the requester's name. The target user must approve before screen capture or remote input begins.
5. Sessions expire after 15 minutes. Either user can disconnect.

Device IDs are generated once per Windows user profile and remain stable on that installation. Do not share device IDs publicly; they identify a PC but do not grant access by themselves.

## Network and security

The server currently uses in-memory state and the development HTTP API. The server and Agents must be able to reach one another; the server's bootstrap enrollment key must match on enrolled PCs. Use only on a trusted network until persistent storage, TLS, user accounts, and production authorization are configured. Do not expose the development server directly to the public internet.
