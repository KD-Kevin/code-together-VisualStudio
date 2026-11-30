using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        private (int Client, uint Scope, string Nonce, TaskCompletionSource<JObject> Result) inspectionRequest;
        private bool servingInspection;

        internal int ScriptInspectionClient(JArray clients)
        {
            if (!Allowed("read") || clients == null) return 0;
            for (int i = 0; i < clients.Count; i++)
                if ((string)clients[i]["ownerApp"] == "visual-studio") return (int?)clients[i]["clientId"] ?? 0;
            return 0;
        }

        internal async Task<JObject> Inspect(int client, string path = null)
        {
            uint scope = Scope;
            if (!Allowed("read", scope) || !IsPresent(client)) throw new InvalidOperationException("Project read access is unavailable.");
            if (session.IsPreview)
            {
                string sample = active?.Path ?? "preview/Validation.cs";
                if (path == null) return new JObject { ["scripts"] = new JArray(
                    new JObject { ["path"] = sample, ["change"] = "Modified" },
                    new JObject { ["path"] = "preview/RequestValidator.cs", ["change"] = "New" }) };
                string text = path == sample ? LocalInspectionText(null, path) : null;
                return new JObject { ["path"] = path, ["text"] = "// Example validation added by Morgan.\n" +
                    (text ?? "internal static class RequestValidator { }") };
            }
            if (inspectionRequest.Result != null) throw new InvalidOperationException("A request is already in progress.");
            var result = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            string nonce = Guid.NewGuid().ToString("N");
            inspectionRequest = (client, scope, nonce, result);
            try
            {
                await Send("inspect-request", "target", new JObject { ["nonce"] = nonce, ["path"] = path }, client, scope);
                if (await Task.WhenAny(result.Task, Task.Delay(10000)) != result.Task)
                    throw new TimeoutException("The teammate did not respond. Their adapter may need an update.");
                if (result.Task.IsCanceled || !Allowed("read", scope) || Scope != scope || !IsPresent(client))
                    throw new InvalidOperationException("Project read access is unavailable.");
                var response = await result.Task;
                if ((string)response["error"] is string reason) throw new InvalidOperationException(reason);
                return response;
            }
            finally { if (inspectionRequest.Result == result) inspectionRequest = default; }
        }

        private async Task ServeInspection(uint scope, int source, JObject data)
        {
            string nonce = (string)data["nonce"], path = (string)data["path"];
            if (scope != Scope || !IsPresent(source) || !Guid.TryParseExact(nonce, "N", out _) || path != null && !ScriptChanges.IsScript(path)) return;
            var reply = new JObject { ["nonce"] = nonce };
            if (!EditorPreferences.ShareScriptChanges) reply["error"] = "This developer has remote script inspection turned off.";
            else if (servingInspection) reply["error"] = "The developer is handling another inspection request. Try again shortly.";
            else
            {
                servingInspection = true;
                try
                {
                    string root = Root;
                    var changes = await Task.Run(() => ScriptChanges.Scan(root));
                    if (!CanServe()) return;
                    for (int i = 0; i < editors.Count && changes.Count < ScriptChanges.MaxFiles; i++)
                    {
                        var editor = editors[i];
                        if (!editor.IsRemote && !editor.View.IsClosed && editor.Document?.IsDirty == true && ScriptChanges.IsScript(editor.Path) &&
                            !changes.ContainsKey(editor.Path)) changes[editor.Path] = "Unsaved";
                    }
                    if (path == null)
                    {
                        var scripts = new JArray();
                        var items = changes.GetEnumerator();
                        while (items.MoveNext()) scripts.Add(new JObject { ["path"] = items.Current.Key, ["change"] = items.Current.Value });
                        reply["scripts"] = scripts;
                    }
                    else if (!changes.ContainsKey(path)) reply["error"] = "The script is no longer in the developer's change list.";
                    else
                    {
                        string text = LocalInspectionText(root, path);
                        if (text == null) reply["error"] = "The script is unavailable or larger than the inspection limit.";
                        else { reply["path"] = path; reply["text"] = text; }
                    }
                    if (!CanServe()) return;

                    bool CanServe() => Root == root && scope == Scope && Allowed("read", scope) && IsPresent(source) && EditorPreferences.ShareScriptChanges;
                }
                finally { servingInspection = false; }
            }
            await SendPayload("inspect-result", reply, source, scope);
        }

        internal string LocalInspectionText(string root, string path)
        {
            var snapshot = Local(path)?.TextBuffer.CurrentSnapshot;
            if (snapshot != null) return snapshot.Length <= ScriptChanges.MaxText ? snapshot.GetText() : null;
            return session.IsPreview ? null : ScriptChanges.ReadDisk(root, path);
        }

        private void ReadInspection(uint scope, int source, JObject data)
        {
            var request = inspectionRequest;
            if (request.Client != source || request.Scope != scope || request.Result == null) return;
            var reply = transfers.Receive(source, "inspect-result", data);
            if (reply != null && (string)reply["nonce"] == request.Nonce) request.Result.TrySetResult(reply);
        }
    }
}
