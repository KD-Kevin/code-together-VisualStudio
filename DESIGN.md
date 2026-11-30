# Code Together for Visual Studio

This guide follows the Unity design guide's numbered screenshot callouts and card-by-card organization. Panel captures render Visual Studio's WPF controls with preview data. Editor captures come from the installed extension using fictional participants and a sample script.

## Contents

- [Panel and presence](#panel-and-presence)
- [User](#user)
- [Connection](#connection)
- [Session](#session)
- [Chat](#chat)
- [AI](#ai)
- [Misc](#misc)
- [IDE interaction](#ide-interaction)
- [State and ownership](#state-and-ownership)
- [Capture coverage](#capture-coverage)

## Panel and presence

Open **View → Other Windows → Code Together**. User, Connection, Chat, AI and Misc stay available. Session appears when the coordinator knows about an active session, including one Visual Studio can join. Tabs share the available width and resize when Session appears or disappears. Cards collapse independently.

![Expanded and compact presence](docs/images/design/presence.png)

The banner identifies the session. **Minimize** switches to compact chips and **Expand** restores the animated cards. Each developer has one participant card with their name, session color and current activity. Connected adapters contribute activity such as In IDE, In Engine, Chatting, Idle, Away and Game-Style.

![Connection lifecycle](docs/images/design/connection-states.png)

| State | What changes |
| --- | --- |
| No session | The banner says **No session connected**. Session is hidden. Local settings and local AI remain accessible. |
| Session available | The banner says **Join in Visual Studio**. Another adapter on this computer can keep the session active while Visual Studio is detached. |
| Joining | The coordinator is attempting to connect to the session. |
| Attaching | The session exists and Visual Studio is joining it. Editor collaboration depends on attachment completing. |
| Joined | Presence, session color, roster and collaboration become available subject to role, script permission and project access. |
| Reconnecting | The coordinator is attempting to resume the connection. |
| Rejected | Read the connection error before retrying, for example to correct credentials. |
| Leaving | The connection is closing. The next stable state can be Available if another local adapter remains connected, or No session. |

## User

![Offline and joined profile](docs/images/design/profile.png)

| Control | Behavior |
| --- | --- |
| Display Name | Name teammates see across adapters. |
| Favorite Color | Shared identity preference. Also the editor tool color outside a session. |
| Session Color | Color assigned to the developer in this session. The favorite is used when available. Choose another free swatch to change it. Colors held by other participants are unavailable. |

## Connection

![Local session, manual join and hosting forms](docs/images/design/connection-forms.png)

| Card or control | Behavior |
| --- | --- |
| Local Session | Shows the current coordinator session. **Join in Visual Studio** attaches this editor. **Leave Session** leaves it. **End Hosted Session** stops local hosting when available. |
| Join by Address | **Address** names the host and **Port** selects the server endpoint. Enter a **Password** if required, then use **Join Session**. |
| Host a Session | Set the advertised **Session Name**. **Host Session** starts hosting. Expand **Settings** to configure the **Port**, optional **Password** and **Max Users**. |
| Max Users | Counts distinct developer identities. One developer using Visual Studio and Unity occupies one place. |

![Local servers, favorites and recent connections](docs/images/design/connection-discovery.png)

| Card or action | Behavior |
| --- | --- |
| Local Servers | Lists locally discovered sessions with online status and distinct developer count when known. |
| Favorites | Saved endpoints. **Unfavorite** removes the endpoint from Favorites. |
| Recent Connections | Previously used endpoints. **Favorite** keeps the endpoint and **Forget** removes its history entry. |
| Join / Rehost | Join connects to the endpoint. Rehost restarts a remembered session owned by this computer, including one originally hosted from another adapter. |

![Shared Perspective absent and configured](docs/images/design/shared-perspective.png)

**Server Folder** points to the Shared Perspective server installation. **Locate Shared Perspective** selects it and **Download** opens the distribution link. **Start Coordinator** appears when the local coordinator is stopped and needs a usable server folder to start. Other adapters on this computer can use the same installation. Runtime discovery, session attachment and AI setup can change independently.

## Session

### Participants and following

![Available and joined participant views](docs/images/design/session-participants.png)

The roster shows each developer's activity and connected adapters. **Follow Developer** starts continuous follow. **Stop Following** ends it. **Open Script**, when shown, opens a reported script once. **Inspect Scripts** browses the developer's published scripts when permission and project access allow it. The local session actions below the roster reflect attachment and hosting.

### Session settings and script activity

![Session settings and script activity](docs/images/design/session-settings.png)

| Control | Behavior |
| --- | --- |
| Session Name / Max Users | Change the advertised title and the limit on distinct developers. |
| Password status / New Password / Remove Password | Inspect whether a password is in use, set a replacement or remove it. **Save Session Settings** applies the changes when you have authority. |
| Add Current Session to Favorites | Stores the current endpoint in Favorites. |
| Version / Refresh Version | Shows the active script's revision and refreshes it for the current buffer. |
| Offer Local Version | Offers your version for another developer to review. |
| Toggle Local Lock | Changes the lock on your script. The lock and Live Coding policy both apply to remote editing. |

### Script permissions and project files

![Local script permissions, session rules and file access](docs/images/design/script-permissions.png)

| Setting | Behavior |
| --- | --- |
| Allow Remote Script Inspection | Lets eligible teammates view and browse published scripts through Inspect Scripts. |
| Allow Live Coding / Live Coding | Lets teammates type into a script context when the session rules and script lock also allow it. |
| Allow Drawing / Drawing | Allows freehand strokes and shapes over the editor. |
| Allow Highlighting / Highlighting | Allows marking character ranges. |
| Allow Pinging / Pinging | Allows location pings. |
| Allow Suggestions / Suggestions | Allows proposing code for the context owner to review. |
| Read / View | Sets permission to read or view a file in the project scope. |
| Offer and Apply File Sync | Sets permission to offer and apply file changes for the project. |
| Incoming Changes | Receives file offers for review. Inspect their differences before deciding whether to apply them. |

**My Script Permissions** apply to your context and appear in Misc as well. **Session Script Permissions** apply to the session. Everyone can view those rules and host, owner or admin authority allows editing. Disallowed tools remain visible and dimmed. The script owner controls the lock.

### Roles and access lists

![Owner, admin and member panels](docs/images/design/session-roles.png)

![Allow List, Deny List and Active Bans](docs/images/design/session-access.png)

| Card or action | Behavior |
| --- | --- |
| Permissions | Shows Owner / Host, Admin or Member. The owner can change eligible admin roles. **Ban.** opens moderation for eligible users. Members see their current role. |
| Allow List | Shows allowed identities. **Remove** revokes an entry when the moderator has authority. |
| Deny List | Shows denied identities. **Remove** clears the deny entry when authorized. |
| Active Bans | Shows a banned identity and expiry. **Remove** lifts the ban early. Empty lists display **No entries.** |

## Chat

![Chat settings, itemized messages, and a session color change](docs/images/design/chat.png)

![Editor chat placement from the earlier capture](docs/images/design/editor-chat.png)

| Control | Behavior |
| --- | --- |
| Transcript | Each message has its own row with the sender's name above the body. Names use the sender's current session color, including on earlier messages when that person changes color. With ping history on, chat can include ping navigation. |
| Composer / Send | The multiline input sits under the transcript. **Send** sits below the input, aligned right. A join hint and disabled composer appear when chat is unavailable. |
| Show Chat in Editor | Shows an editor overlay anchored at bottom-left, above any context buttons. The overlay can be minimized and expanded. |
| Show Chat at Bottom of Tabs | Shows chat in the panel footer. When AI Request also appears, both share the area. Chat comes first except on the AI tab, where AI Request comes first. |
| Chat Input Lines | Slider and numeric input set visible composer rows, including in the editor. |
| AI Request Lines | Slider and numeric input set visible AI prompt rows. |

## AI

### Workspace and request states

![Disconnected, zero-agent, one-agent and multiple-agent states](docs/images/design/ai-states.png)

![Workspace connection, sharing and credentials](docs/images/design/ai-workspace.png)

![Primary agent off and request composer ready](docs/images/design/ai-request.png)

| Control or state | Behavior |
| --- | --- |
| Connector disconnected | **Start Local Workspace** starts a connector for the current project. Joining an existing connector is also available. |
| Starting, attaching or failure | The connector reports progress or a problem such as sign-in, an older connector or an unsupported session host. |
| Join Existing Workspace | Discovers a running local workspace. If it cannot select one, enter its **Workspace URL** and **Attachment Token**. |
| Resync Workspace | Refreshes the saved attachment or the current workspace's agents. |
| Stop Connector | Replaces the start control when this user owns the running connector. |
| Configure Agent | Opens and focuses Add Agent when configuration is available. |
| Copy Setup Request for Work | Copies setup instructions for use with a coding assistant. |
| Manual Setup | Contains **Check Codex Sign-in**, **Disconnect Workspace** when attached and provider credentials when supported. |
| Provider API Keys | Select a **Provider**, enter its **API Key** and use **Apply Key for This Workspace**. The key applies to the running workspace. Provider environment variables can supply keys on future launches. |
| Attached Apps | Reports online and offline workspace adapters. |
| Share Workspace with Session | An authorized host makes the workspace available to session participants through a compatible coordinator. When both workspaces are available, **Use Local Workspace** selects the local workspace. |
| Show AI Request in Editor / at Bottom of Tabs | Controls where AI Request can appear. A ready primary agent gates request availability. |
| Prompt / Include current script and annotations / Send | Enter and send a request. Context opt-in includes the script and available highlights, drawings, active pings and last-ping position. |
| Zero agents | AI Agents shows **No agents added.** Use Add Agent to begin. |
| One agent | The row identifies the provider, nickname and state. Requests require a ready agent. |
| Multiple agents | Each row has its own state and settings. The primary handles default requests. |

### Agent management and model library

![Agent settings, creation, Model Library and setup guide](docs/images/design/ai-agent-controls.png)

| Control | Behavior |
| --- | --- |
| Agent row / Start / Stop | Displays nickname, provider, state and Primary where applicable. Start enables the configured agent. Stop turns it off. |
| Provider / Nickname | Choose the provider and the name shown to teammates. Nickname remains editable after creation. |
| Model | Select a model or enter a model ID. **Provider Default** uses the provider's model selection. |
| Mode | **Off** disables the agent. **On Request** accepts explicit prompts when ready. |
| Requests per Day | Caps requests per day. Zero means unlimited. |
| Output Tokens per Day | Caps daily output tokens for supported providers. Zero means unlimited. |
| Allow Codex to edit this project | Permits Codex to make changes to the project. |
| Endpoint / Key Variable | Compatible API settings for the full chat-completions URL and the optional environment variable holding its key. |
| Save Agent / Save Settings | Creates an agent or applies setting changes. |
| Copy Model Change Request | Copies instructions for changing the agent's model. |
| Remove Agent | Removes its configuration. |
| Model Library | Choose **Provider** and enter a **Model ID** and optional **Display Name**. **Add Model** registers it. **Load OpenAI Models** queries that provider when available. |
| Manual Setup Guide | Select **Coding Agent** or **Chat Provider**, then choose a provider to read its setup steps. |

## Misc

### Drawing and highlights

![Drawing and highlight preferences](docs/images/design/misc-tools.png)

| Control | Behavior |
| --- | --- |
| Pencil and Shape Width | Sets stroke thickness for drawings you make. |
| Eraser Brush Radius | Sets the brush's circular hit area. |
| Rehighlight to unhighlight | Controls whether marking a covered range removes your previous highlight. Overlaps never stack opacity. The earliest visible mark wins where ranges overlap. |
| Duration (s) | Highlight lifetime. Zero keeps highlights for the session. |
| Transparency (%) | Local 10–75% transparency setting for all highlights, including ones received from teammates. |
| Typing Inside | **Extend Highlight** adjusts the marked span for typing inside it. **Remove Highlight** removes the affected mark on an edit inside it. |

### Local script permissions and project access

![Local permissions and project grant fields](docs/images/design/misc-project.png)

Local script permissions remain editable before joining. See [Script permissions and project files](#script-permissions-and-project-files) for each switch.

| Project access control | Behavior |
| --- | --- |
| Local Workspace Root | Path to your local checkout. Leave blank to use the active solution or open folder. **Find Root** fills the detected path. |
| Project Scope ID | Positive number identifying the project within the session. Use the same value as teammates sharing that project. |
| Use Scope ID 1 When Joining | Resets the project scope to 1 when joining. Turn off to join with a custom ID. |
| Project Grant Token | Private credential for the selected project. The host and authorized teammates use the same value. |
| Generate Token / Copy Token | Creates a hosting grant or copies the entered token for private sharing. |
| Additional Grants / Project Grants | Registers extra project scopes when hosting. Enter comma-separated scope and token pairs in the form **ID=token**. |

### Context ping and editor presence

![Ping and live cursor settings](docs/images/design/misc-ping.png)

| Control | Behavior |
| --- | --- |
| Notification Mode | **Default** supports actionable popups and recent ping history. **Simple** uses the marker and audio without those surfaces. |
| Show Ping Popup | Defaults on. Controls whether the actionable popup appears in Default mode. |
| Show Ping History in Chat | Includes ping navigation in the local transcript when supported. |
| Ping Binding / Modifier | Pointer button and modifier for quick pings. Defaults to **Middle Click** and **Alt**. |
| Duration (s) / Size | Controls marker lifetime and display scale. |
| Reduced Motion | Reduces the animated ping effect. |
| Show Live Cursors | Shows color-coded teammate cursors when their location can be mapped into the current view. |

### Audio

![Join, disconnect and ping audio controls](docs/images/design/misc-audio.png)

**Join Sound**, **Disconnect Sound**, and **Ping Sound** select cues. Each event's slider and numeric **Volume** input represent the same value. **Preview Join**, **Preview Disconnect**, and **Preview Ping** play the configured sound at that volume. Joining and leaving concern the developer's session presence. Attaching or detaching a second adapter for the same connected developer does not trigger a new join or departure.

## IDE interaction

![Editor tools, annotations, cursors and script tabs](docs/images/design/editor-overview.png)

### Mouse, drawing, highlights and erasing

![Draw and Eraser menus with clean eraser and ping cursor samples](docs/images/design/editor-draw-erase.png)

| Tool | Gesture and result |
| --- | --- |
| Mouse | Returns to Visual Studio's normal pointer. |
| Pencil | Drag to draw a freehand stroke. |
| Line | Drag between endpoints. |
| Spline | Place control points, then press **Enter** to finish. |
| Oval / Rectangle | Drag corner to corner. Hold **Shift** for a circle or square. |
| Highlight | Drag over characters within one rendered line. The sender's color identifies the mark. Earlier marks win where they overlap. |
| Eraser (Brush) | Sweep over marks. The radius can cut a stroke or remove a hit highlight or ping when erasure is allowed. |
| Delete | Sweep to delete a connected mark. |
| Delete All | Clears your drawings from the current script context. |
| Undo / redo | With a drawing, highlight or eraser tool active, **Ctrl+Z** undoes and **Ctrl+Y** or **Ctrl+Shift+Z** redoes an annotation edit. These keys act on the text history while writing a suggestion. |
| Cancel | **Esc** exits the active tool. Right-click cancels a placement in progress. |

Shapes are cosmetic overlays and can extend into blank editor space. Highlights follow text spans. Tool sprites use your favorite color when offline and session color when joined. Teammate cursors display only their colored sprites until you hover over one with Mouse selected. The name appears during hover.

### Pings and following a developer

![Editor ping marker, Go to Ping and Dismiss](docs/images/design/editor-ping.png)

![Following a developer in the Session panel and editor](docs/images/design/editor-follow.png)

1. Use Ping and click in the script, or use the quick binding. The marker flashes briefly, becomes steady, then expires. In session, the sender's bottom-right script tab also flashes. The ping cue uses the configured volume.
2. Use **Go to Ping** from the popup, Recent Pings or chat history to open the ping location once. The destination may require a compatible local adapter or permission to open the remote script context.
3. Use **Session → Participants → Follow Developer** to move continuously with a teammate. Follow tracks compatible script context, cursor and scroll. A switch to Unity or Unreal can hand off to the local adapter when the project and scene or map match. The operating system determines whether it can bring the target application forward.
4. Use **Stop Following** to end continuous navigation. An unavailable destination suspends navigation until a compatible context is available. Unsaved work stays in its editor.

### Script tabs, remote contexts and locks

![Remote script context, owner and return controls](docs/images/design/editor-remote.png)

The bottom-right tabs show teammates' script names. The border uses the teammate's session color. The dot uses the script context owner's color. Click a tab to open that context. The buttons at bottom-left swap between eligible developers currently in the same script and project. A remote context also provides a return button. It returns to your copy when available, or to the previously open local script.

You can open an eligible remote script without a local copy. With writing permission, edits travel to the owner, who can save from their context. Only the context owner can save. Remote code uses the receiving editor's language colors. Standalone C# views use syntax classification without requiring a local project. In a teammate's context the toolbar identifies the owner with a label, dot and glow. The Lock / Unlock control belongs to the local script owner. The tool row stays aligned to the editor's right edge.

### Suggestions and incoming edits

![Inline suggestion placement from the earlier capture](docs/images/design/editor-compose.png)

![Suggestion review actions from the earlier capture](docs/images/design/editor-suggestion.png)

**Suggest** is a session writing tool in a teammate's script context. When permitted, click a position or choose a range to open a temporary draft. The **Suggestion name** field defaults to **{Name}'s Suggestion**. Replace it with a short description to identify the proposal in Incoming Changes and in its review dialog. The code input uses Visual Studio's language formatting and starts with one row. **Enter** adds a row. Press **Backspace** or **Delete** on an empty draft, or **Esc**, to close it. Use **Send** or **Ctrl+Enter** to submit. The owner opens **Review suggestion**, compares the syntax-colored **Current Range** and **Proposed Range**, and selects **Accept** or **Reject**. Accept applies a valid suggestion in the owner's editor, where the owner can save it.

## State and ownership

| Scope | Examples |
| --- | --- |
| User identity | Display name, favorite color and one identity across adapters. |
| Machine | Shared Perspective path, coordinator and local hosting ownership. |
| Visual Studio preferences | Chat and AI placement, marker appearance, cursor visibility, tool settings and audio. |
| Script context | Local permissions, lock and save authority. Collaborative actions must also satisfy session rules. |
| Session | Participants, session colors, roles, access lists, limits and session script rules. |
| Project scope | A local root maps files. A matching scope and grant determine authorized project access. |
| AI workspace | Connector attachment, app list, agents, modes, models and provider credentials. The session may expose a shared workspace. |

## Capture coverage

The editor figures show two developers' drawings and highlights, multiple colored cursors, the tool menus, eraser radius, ping marker and navigation, active follow, a remote script context, editor chat and the suggestion draft and review. The recent-ping list briefly clipped at the right edge after expanding and aligned correctly on a later render.

The chat transcript and cursor graphics were refreshed from the updated extension. The editor workflow figures still show the earlier installed build, including its old cursor labels, remote code and suggestion fields. In Screenshot Preview, **Preview Ping Cursor** and **Preview Eraser Cursor** stage the tool sprite independently of the capture pointer.

The remaining captures include live Unity and Unreal follow handoff, a live shared AI workspace viewed by a member, the manual workspace attachment dialog and provider-specific variants. Live multiplayer delivery and playback were outside this preview pass.
