using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        private readonly List<EditorMark> pingNotices = new List<EditorMark>();
        private readonly List<EditorMark> pingHistory = new List<EditorMark>();
        internal IReadOnlyList<EditorMark> PingHistory => pingHistory;
        private EditorMark newestPing;
        private string pendingPingNavigation;
        internal IReadOnlyList<EditorMark> PingNotices => pingNotices;
        internal EditorMark NewestPing => newestPing;
        internal bool CanGoToPing(EditorMark mark) => Allowed("read", mark.Scope) && Allowed("ping", mark.Scope) && IsPresent(mark.Source);

        private void AddPingNotice(EditorMark mark)
        {
            if (mark.Source == session.ClientId || EditorPreferences.SimplePings || !CanGoToPing(mark)) return;
            if (pingNotices.Count >= 8) pingNotices.RemoveAt(0);
            pingNotices.Add(mark);
            newestPing = mark;
            if (!EditorPreferences.PingChatHistory) return;
            if (pingHistory.Count >= 30) pingHistory.RemoveAt(0);
            pingHistory.Add(mark);
        }

        private void UpdatePingNotices(DateTime now)
        {
            if (newestPing == null || now - newestPing.ReceivedAt < TimeSpan.FromSeconds(8)) return;
            newestPing = null;
            Updated?.Invoke();
        }

        internal void DismissPing(EditorMark mark)
        {
            pingNotices.Remove(mark);
            if (newestPing == mark) newestPing = null;
            Updated?.Invoke();
        }

        internal async Task GoToPing(EditorMark mark)
        {
            if (!CanGoToPing(mark)) throw new InvalidOperationException("This ping is no longer available.");
            StopFollowing();
            string request = pendingPingNavigation = mark.Id;
            int pingClient = session.ClientId;
            int owner = mark.ContextOwner == 0 ? mark.Source : mark.ContextOwner;
            string file = FindLocalContextFile(mark.Scope, mark.Path);
            if (file != null && (mark.ContextOwner == 0 || owner == session.ClientId))
            {
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, file, VSConstants.LOGVIEWID_Code, out _, out _, out var frame, out _);
                frame?.Show();
            }
            else if (owner != session.ClientId && IsPresent(owner))
            {
                if (remote.Find(owner, mark.Path) == null) remote.Remember(owner, mark.Path, mark.Revision, mark.Scope);
                await Follow(owner, mark.Path);
            }
            else throw new InvalidOperationException("The ping's script is unavailable.");

            for (int i = 0; i < 10 && pendingPingNavigation == request && session.ClientId == pingClient && CanGoToPing(mark); i++)
            {
                var editor = focused;
                if (editor != null && !editor.View.IsClosed && editor.Path == mark.Path && (editor.SharedVersion?.Scope ?? Scope) == mark.Scope)
                {
                    if (editor.Revision != mark.Revision || mark.Positions[0] > editor.View.TextSnapshot.Length)
                        throw new InvalidOperationException("Opened the script. Its contents changed since the ping.");
                    var view = editor.View;
                    var point = new SnapshotPoint(view.TextSnapshot, mark.Positions[0]);
                    view.Caret.MoveTo(point);
                    view.DisplayTextLineContainingBufferPosition(point, 0, ViewRelativePosition.Top);
                    DismissPing(mark);
                    return;
                }
                await Task.Delay(50);
            }
        }
    }
}
