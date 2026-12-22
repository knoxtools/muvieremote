# MUVIE REMOTE browser extension

The extension registers each browser profile as a separate MUVIE device. It works with the Railway server and supports browser-tab viewing and page-level input only. It cannot view the desktop, browser controls, other apps, or files.

## Install for testing

Build both packages by running `Build-BrowserExtension.ps1` in PowerShell. The output is written to `dist`.

- **Chrome or Edge:** extract `MUVIE-REMOTE-chrome-extension.zip`, open `chrome://extensions` or `edge://extensions`, enable Developer mode, select **Load unpacked**, and choose the extracted `chrome` folder.
- **Firefox:** extract `MUVIE-REMOTE-firefox-extension.zip`, open `about:debugging#/runtime/this-firefox`, select **Load Temporary Add-on**, and choose `manifest.json` from the extracted `firefox` folder. Temporary add-ons are removed when Firefox restarts.

These are developer/unpacked installs, not store-published extensions. Publishing requires the owner's Chrome Web Store, Edge Add-ons, and Firefox Add-ons developer accounts and review.

## Use

1. Open the MUVIE REMOTE browser sidebar and sign in or create an account. Leave the optional admin setup code blank for a standard account.
2. The browser profile is paired to the account once; copy its device ID to the person requesting access. The requester can save this ID with a label and reuse it later.
3. Keep the browser running to report online presence. The extension sends a heartbeat while the browser is open; a closed browser or sleeping/off PC is offline.
4. Review each incoming request in the sidebar and explicitly approve or reject it.
5. After approving, click **Share the current tab** and grant access to that site. The sharing indicator remains in the sidebar. Changing tabs or hiding the sidebar ends the session.
6. To connect to another browser, enter its device ID and select **Remember this browser**. Use **Connect** from the saved list next time, then wait for the target user to approve the session.

The extension requests permission only for the specific web origin the local user chooses to share. It stores account and device credentials in the browser's extension storage. Remote page actions are synthetic DOM events, restricted to the approved tab, and cannot operate browser chrome, native dialogs, or other desktop applications. Websites may ignore synthetic input.

Each session still requires a fresh approval from the user at the target browser. Saved IDs are associated with the signed-in requester account; saving an ID does not grant access or bypass approval.
