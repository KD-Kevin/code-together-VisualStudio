using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        private const string FollowPreference = "code-together.follow-developer";
        private (int Client, long Order, EditorOverlay Editor) appliedFollow;
        private string requestedFollowFile;
        private bool followForegroundPending = true;
        private DateTime nextFollowOpen;
        internal int FollowedUser { get; private set; }
        internal string FollowStatus { get; private set; }

        internal void FollowDeveloper(int user)
        {
            if (!session.Joined || user <= 0 || user == session.UserId) return;
            SaveFollowTarget(user);
            SetFollowTarget(user);
            UpdateFollowing();
        }

        internal void StopFollowing()
        {
            if (FollowedUser == 0) return;
            SaveFollowTarget(0);
            SetFollowTarget(0);
        }

        private void SaveFollowTarget(int user)
        {
            string sessionId = (string)session.State["server"]?["sessionId"];
            if (session.IsPreview || !session.Joined || string.IsNullOrEmpty(sessionId) || session.UserId == 0) return;
            SharedFiles.SetPreference(FollowPreference, new JObject { ["session"] = sessionId, ["localUser"] = session.UserId, ["user"] = user });
        }

        private void ReadFollowTarget()
        {
            if (!session.Joined || !((string)session.State["server"]?["sessionId"] is string sessionId)) return;
            var choice = SharedFiles.Preference(FollowPreference) as JObject;
            int user = (string)choice?["session"] == sessionId && (int?)choice?["localUser"] == session.UserId ? (int?)choice?["user"] ?? 0 : 0;
            SetFollowTarget(user <= 0 || user == session.UserId ? 0 : user);
        }

        private void SetFollowTarget(int user)
        {
            if (FollowedUser == user) return;
            if (user != 0) CancelFollow();
            FollowedUser = user;
            FollowStatus = user == 0 ? null : "Waiting for their script context.";
            appliedFollow = default;
            requestedFollowFile = null;
            nextFollowOpen = DateTime.MinValue;
            followForegroundPending = true;
            Updated?.Invoke();
        }

        private void UpdateFollowing()
        {
            if (FollowedUser == 0 || !session.Joined) return;
            if (session.IsPreview)
            {
                SetFollowStatus("Following " + Participant(FollowedUser) + " · Screenshot Preview");
                return;
            }
            JToken participant = null;
            for (int i = 0; i < session.Participants.Count; i++)
            {
                if ((int?)session.Participants[i]["userId"] != FollowedUser) continue;
                participant = session.Participants[i];
                break;
            }
            if (!(participant?["clients"] is JArray apps)) { PauseFollowing("Waiting for the developer to reconnect."); return; }
            string activity = (string)participant["activity"];
            if (activity == "engine" || activity == "gamestyle" || activity == "game-style")
            {
                PauseFollowing("Waiting for the developer to return to an IDE.");
                return;
            }

            ScriptContext context = default;
            int viewer = 0;
            for (int i = 0; i < apps.Count; i++)
            {
                int client = (int?)apps[i]["clientId"] ?? 0;
                if (!contexts.TryGetValue(client, out var candidate) || candidate.Owner == 0) continue;
                if (viewer != 0 && (candidate.Viewport.Published == context.Viewport.Published
                    ? candidate.Order <= context.Order : !candidate.Viewport.Published)) continue;
                viewer = client;
                context = candidate;
            }
            if (viewer == 0) { PauseFollowing("Waiting for their script context."); return; }
            if (context.Following) { PauseFollowing("Waiting for the developer to finish following."); return; }
            if (!context.Viewport.Published && activity == "idle")
            {
                PauseFollowing("Waiting for the developer to return to an IDE.");
                return;
            }
            if (context.Scope != Scope || !Allowed("read", context.Scope))
            {
                PauseFollowing("Waiting for a script in your shared project.");
                return;
            }

            if (!IsPresent(context.Owner)) { PauseFollowing("Waiting for the script owner to reconnect."); return; }
            var editor = focused;
            if (editor == null || editor.View.IsClosed || editor.IsRemote || editor.Path != context.Path)
            {
                string file = FindLocalContextFile(context.Scope, context.Path);
                if (file == null) { PauseFollowing("This script is unavailable in your project."); return; }
                DateTime now = DateTime.UtcNow;
                if (requestedFollowFile == file && now < nextFollowOpen) return;
                requestedFollowFile = file;
                nextFollowOpen = now.AddSeconds(2);
                try
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, file, VSConstants.LOGVIEWID_Code, out _, out _, out IVsWindowFrame frame, out _);
                    if (frame == null) { SetFollowStatus("No code editor is available for " + Path.GetFileName(file) + "."); return; }
                    frame.Show();
                    FocusFollowWindow();
                    SetFollowStatus("Opening " + Path.GetFileName(file) + "…");
                }
                catch (Exception error) when (error is COMException || error is ArgumentException || error is InvalidOperationException || error is IOException)
                {
                    SetFollowStatus("Could not open " + Path.GetFileName(file) + ".");
                }
                return;
            }

            requestedFollowFile = null;
            string name = (string)participant["username"] ?? "developer";
            string caption = "Following " + name + " · " + Path.GetFileName(context.Path);
            if (editor.Revision != context.Revision)
            {
                PauseFollowing(caption + " · Waiting for matching content to follow the cursor.");
                return;
            }

            SetFollowStatus(caption);
            FocusFollowWindow();
            if (!context.Viewport.Published || appliedFollow == (viewer, context.Order, editor)) return;
            var view = editor.View;
            var snapshot = view.TextSnapshot;
            if (!context.Viewport.Fits(snapshot.Length)) return;
            view.Caret.MoveTo(new SnapshotPoint(snapshot, context.Viewport.Caret));
            view.DisplayTextLineContainingBufferPosition(new SnapshotPoint(snapshot, context.Viewport.Top), 0, ViewRelativePosition.Top);
            view.ViewportLeft = context.Viewport.Left;
            appliedFollow = (viewer, context.Order, editor);
        }

        private void PauseFollowing(string status)
        {
            appliedFollow = default;
            requestedFollowFile = null;
            followForegroundPending = true;
            SetFollowStatus(status);
        }

        private void FocusFollowWindow()
        {
            if (!followForegroundPending) return;
            followForegroundPending = false;
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) return;
                if (IsIconic(window)) ShowWindowAsync(window, 9);
                SetForegroundWindow(window);
            }
        }

        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

        private void SetFollowStatus(string status)
        {
            if (FollowStatus == status) return;
            FollowStatus = status;
            Updated?.Invoke();
        }

        private static ScriptViewport ReadViewport(IWpfTextView view)
        {
            if (!view.InLayout && view.TextViewLines?.Count > 0)
                return new ScriptViewport(view.Caret.Position.BufferPosition.Position, view.TextViewLines.FirstVisibleLine.Start.Position, (int)Math.Min(100000, view.ViewportLeft));
            return default;
        }
    }
}
