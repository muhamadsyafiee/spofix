# Spofix

Spofix is a Windows 11 app for checking grammar, translating text, changing tone and running your own writing instructions. Open it with a global hotkey, from the system tray, or from the desktop context menu.

## Install

Build the installer ZIP with the instructions below. Extract the entire ZIP and run `Install.cmd`. The installer is per-user and includes the .NET runtime. Use Windows **Settings → Apps → Installed apps → Spofix** or `Uninstall.cmd` to remove it.

On the first launch, **Appearance** shows Fluent Teal, Dark Grey and Editorial Sand. Select a theme to preview it, then choose **Save** to keep it. Settings stays open so you can continue editing. **Cancel** closes Settings and discards edits made since the last save. To configure a connection, open **Providers**. Choose the default provider under **General**.

To reopen Settings later, use the Spofix tray menu near the clock. The icon may be under **Show hidden icons**.

## Updates

Spofix checks for a new stable GitHub release after opening and every six hours while it runs. Choose **Check now** in **Settings → Updates** to check manually. Choose **Update now** to download, verify, and install an available release. **Later** keeps it in Settings and dismisses its reminder.

Install v0.1.4 or newer once to enable in-app updates. When Spofix is closed, it checks again the next time it runs. Enable **Start Spofix when I sign in to Windows** in General to get checks after signing in.

## Rewrite text

1. Select text in the current app and press **Ctrl+Alt+W**, or choose **Open Spofix** in the desktop background menu. On Windows 11 the desktop shortcut is under **Show more options**.
2. If the original field does not expose its selection to Windows, paste the text into the panel.
3. Choose one of the first three pinned actions, or open **More actions** for the rest. Select **Run** or press **Ctrl+Enter**.
4. Select **Copy** to use the result anywhere. **Replace** is available for editable selections the app can verify and inserts the result as plain text. Use **Esc** to close the panel.

Use **Settings → Actions** to add instructions, set an optional target language, and reorder or pin actions. Open **Advanced overrides** to set a specific provider or model for an action. For example, create a translation preset named *BM natural* with target *Bahasa Melayu (Malaysia)* and the instruction *Keep technical terms in English and preserve names and numbers*.

### Optional Chrome or Edge context menu

Open `chrome://extensions` or `edge://extensions`, enable **Developer mode**, and choose **Load unpacked**. Select `%LOCALAPPDATA%\WritingToolkit\BrowserExtension`. The extension uses the connection registered by the Windows installer.

Right-click on a page and choose **Open in Spofix**. The window starts with the selected text, or opens empty so you can type or paste. It can replace the selection if the Windows app can verify the original editable field. If you loaded an earlier unpacked version, reload the extension after upgrading Spofix.

In Windows apps with their own context menus, select text and use your global Spofix hotkey.

### Provider settings

| Connection | Setup |
| --- | --- |
| OpenAI API, Anthropic API, DeepSeek API | Add the provider’s API key and a model ID. |
| Custom OpenAI-compatible | Enter a Chat Completions base URL and model ID. Use HTTPS or a loopback HTTP endpoint. The API key is optional. |
| ChatGPT subscription | Use **Continue with ChatGPT** and allow plan access in the browser. Choose a model or leave it on **Automatic**, then select **Save**. For an account already connected, select **Use as default** to make it the default provider. |
| Codex CLI | Install the Codex CLI and sign in with `codex login`. Use **Test connection** to check login. Set a full executable path if the app cannot find `codex.exe`. |

Cloud requests send the text in the panel and the chosen instructions to the selected provider when you run an action. The app keeps no rewrite history. Windows protects locally saved API keys and ChatGPT credentials for the current Windows user. API providers bill usage separately. The Claude connection uses Anthropic API credentials.

## Build

Install the .NET 10 SDK on Windows. From the repository root, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File installer/Build.ps1
```

The self-contained ZIP is written to `dist/Spofix-win-x64.zip`. Pass `-Runtime win-arm64` to build for Windows on ARM. For local development use `dotnet run`.

### Publish a Windows update

Set the three-part version in `Spofix.csproj`, commit it, and build both Windows packages from that commit. Publish both ZIPs on the same stable GitHub release, tagged `v<version>` and marked latest. Keep the asset names unchanged so installed apps can match their architecture. Spofix verifies the ZIP against GitHub's SHA-256 digest and checks the executable version before installation.

See the [MIT License](LICENSE).
