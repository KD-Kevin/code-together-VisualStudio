# Code Together for Visual Studio

The adapter provides a Visual Studio tool window and a text-editor overlay. The tool window has User, Connection, Chat, AI, and Misc tabs. The Session tab appears when a session is active.

| Surface | What it shows |
| --- | --- |
| User and session header | Local profile, favorite and session colors, teammate activity, animated or compact presence |
| Connection | Manual join and host controls, saved servers, and project access |
| Session | Participants, session permissions, script activity, suggestions, developer following, and remote script comparison |
| Editor | Cursors, teammate script tabs, context switching, drawing, highlights, suggestions, and pings |
| Chat and AI | Session chat, optional editor composer, AI workspace and agent settings, and contextual requests |

Visual Studio follows a teammate’s script, cursor, and scroll position when the matching project and file are available. Unity follows the same selected teammate in a matching project. Remote script inspection requires owner opt-in and project read access. It compares copies through Visual Studio’s read-only diff viewer.

## Stage screenshots

1. Open a script and leave any live session. In Visual Studio, choose **View → Code Together Screenshot Preview**.
2. Pick a connection state, role, AI agent state, participant count, or activity. Select **Apply Preview**.
3. Bring the Code Together panel or your script into view. Select **Stage Active Script** after scrolling to a different part of the file. Select **Preview Incoming Ping** just before capturing the ping popup.
4. Select **Stop Preview** or close the preview window when finished.

The fixture can stage offline, runtime missing, join failed, available, joining, attaching, joined, reconnecting, and leaving states. Joined fixtures include sample moderation, chat, saved servers, individual presence poses, and optional editor chat and AI. On an open script the fixture uses its visible lines to place sample cursors, drawing, highlight, and suggestion. Mock requests and settings run locally in memory.
