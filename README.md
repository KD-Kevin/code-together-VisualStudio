# Code Together for Visual Studio

![Code Together for Visual Studio](docs/images/banner.webp)

Code Together brings Shared Perspective sessions and project-scoped script collaboration into Microsoft Visual Studio on Windows. Open it from **View › Code Together**.

## Build and connect

Build `CodeTogether.sln` with Visual Studio 2022 MSBuild and the **Visual Studio extension development** workload. The Release installer is `src/bin/Release/CodeTogether.VisualStudio.vsix`. The package uses the Visual Studio 17.x extension API baseline.

In **Connection › Shared Perspective**, select the Shared Perspective checkout or its `server` folder, with Node and that project's Node dependencies installed. The adapter can also read the runtime folder shared with Unity and `SHARED_PERSPECTIVE_HOME`. Connect to the coordinator to host, join by address, or join the session already active on this PC. Chat and moderation are session-wide.

For code collaboration, open **Misc > My Script Permissions > Project Access** before joining or hosting. Use **Find Root** to fill in the active solution or folder, or enter your local checkout. Use the same scope ID as the host. It starts at **1**, and **Use Scope ID 1 When Joining** resets it to 1 on each join. On the host, use **Generate Token** and **Copy Token**, then share the token privately with teammates who need script access. Everyone enters the same token before joining. The Visual Studio host starts the Shared Perspective server with Code Together's file policy. Hosts without that policy support the shared session features.

## Work on a script together

Use **Session › Participants › Follow** to open a teammate snapshot in a read-only Visual Studio editor. **Version** lists Local when available and known teammate versions of that path. Use **Draw**, **Highlight**, **Ping**, and **Eraser** in the top-right editor overlay. Place marks over text, in the empty space to its right, or below the last line. Finished marks and cursors are scoped by project, path, and revision.

Use **Draw > Spline** and click to place control points. Press **Enter** or double-click to finish, and right-click to cancel. Undo and redo work for drawing, highlighting, brush erasing, deleting a connected stroke, and deleting all of your drawings on the current revision.

Use **Suggest** in a teammate's editor and click where you want to insert text or select the range you want to replace. Press **Enter** for a new line and **Ctrl+Enter** to send. The recipient reviews removed and added text before accepting an undoable edit in the local buffer. **Offer Local Version** proposes a saved local version against the teammate revision. Save normally in Visual Studio to write to disk.

**File Permissions** lets the Owner or an Admin control Read / View, Send Suggestions, Write, and Sync. Write and Sync start off. **Locked / Unlocked** in the editor controls the persistent local override. A lock blocks both suggestions and sync. Sync also checks for unsaved local edits.

Scripts use workspace-relative paths and SHA-256 revisions of the current editor text, including unsaved changes. Previews support up to 131,072 UTF-16 code units. An authorized remote view is available when its local counterpart is missing.

## AI workspace

In the AI tab, connect to the base repository's Agent Connector using an application token from its workspace configuration. To start a connector, use the same configuration and set `CODE_TOGETHER_CLI_PATH` to the base repository's `cli/code-together.mjs` if needed. The Request composer appears when the **Primary Agent** is ready. Enable both bottom-of-tab options in **Chat** to combine Chat and Request in one card. The AI tab puts Request first. Editor context is opt-in per request.

## Verify

```powershell
msbuild CodeTogether.sln /p:Configuration=Release
dotnet test tests/CodeTogether.VisualStudio.Tests.csproj
node --test tests/code-permissions.test.cjs
```

For the integration tests, set `SHARED_PERSPECTIVE_TEST_SOURCE` to the checkout's `server/src` and use its `tsx` loader.

```powershell
$server = Split-Path $env:SHARED_PERSPECTIVE_TEST_SOURCE
$loader = [uri](Join-Path $server 'node_modules/tsx/dist/loader.mjs')
node --import $loader.AbsoluteUri --test tests/shared-server.integration.cjs tests/session-bridge.integration.cjs
```

For an IDE smoke test, use two Windows profiles or PCs so Visual Studio joins as separate developers. Join an engine adapter to the same session for the moderation and chat checks.

1. Open and dock the window, change theme, and test the six tabs and collapsible cards at a narrow width.
2. Host and join, change a shared profile setting in an engine adapter, send chat both ways, and apply a timed ban.
3. Follow a teammate file with no local counterpart. Open matching filenames in different folders. Switch between Local and a teammate version with an unsaved local edit.
4. Draw, highlight, and ping on a shared revision. Verify the marks and live cursors when scrolling both axes, wrapping, and zooming.
5. Attempt a file request without a project grant. Disable Read / View and verify the existing remote view closes.
6. Review a stale or locked suggestion, then accept a fresh suggestion and undo it once. Offer sync against a dirty local buffer and check the conflict.

[Code Together overview](https://github.com/KD-Kevin/code-together) · [Shared Perspective](https://github.com/KD-Kevin/Shared-Perspective)
