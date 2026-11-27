# VK AutoLike

[Русский](README.md)

A minimal Windows desktop app that collects VK posts from selected group chats, keeps the queue across restarts, and opens posts in your browser. It includes light and dark themes, a pause control, and a session log.

## Build and run

Requires Windows and .NET Framework 4.8. There are no third-party dependencies. Open PowerShell in the repository directory and run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
.\dist\VKAutoLike.exe
```

The `-Test` option runs local tests without VK credentials or network access. Omit it for a build without tests. The executable is in `dist`. Click **English** to switch the interface to English. Your selection is saved.

## VK setup

1. In your VK community settings, enable messages, **Long Poll API**, and incoming messages (`message_new`). Use a community access token with messaging permission.
2. Add the community bot to the chats with permission from their owners. Enter the community ID and comma-separated chat IDs. Use either the full `peer_id` (e.g. `2000000004`) or the corresponding community-side chat ID (e.g. `4`).
3. Click **Отслеживать** (Watch) and send a direct post link such as `https://vk.com/wall-123_456` to a selected chat. The app receives new messages visible to the community during an active session. Personal account history and messages from paused sessions are outside this workflow.
4. Select a post and click **Открыть в VK** (Open in VK). For offline intake, paste links and click **Добавить ссылки** (Add links). Duplicate posts are matched by owner and post ID across chats and restarts.
5. **Проверить лайк** (Check like) uses `likes.isLiked` for the selected post and shows the result in the log. It requires a separate user token officially issued to an application with access to that method. This build uses existing tokens for API authorization. It has no password sign-in or VK ID authorization flow.

## API availability

Requests follow the official VK API schemas. The build environment could not connect to `api.vk.com`, so live authorization and event delivery still need to be verified with your community and credentials. [Long Poll schema](https://github.com/VKCOM/api-schema-typescript/blob/master/src/methods/groups.ts) · [Like status schema](https://github.com/VKCOM/api-schema-typescript/blob/master/src/methods/likes.ts)

Automatic likes are disabled because permission for that workflow could not be verified. A CAPTCHA, rate limit, or API denial pauses monitoring and records the reason in the session log. CAPTCHA entry is handled in VK's browser interface if prompted. Open the post in VK to act manually, then start a new monitoring session after resolving the issue.

The theme, chat IDs, and post queue are stored under `%LOCALAPPDATA%\VKAutoLike`. Tokens are encrypted with Windows DPAPI for the current Windows user. Click **Удалить ключи** (Delete tokens) to remove them.
