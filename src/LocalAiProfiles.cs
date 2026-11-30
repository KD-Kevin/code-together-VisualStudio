using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal static class LocalAiProfiles
    {
        internal const string Key = "code-together.ai.agents";

        internal static bool TryReadBudget(string text, out int budget)
        {
            budget = 0;
            return string.IsNullOrWhiteSpace(text) || int.TryParse(text, out budget) && budget >= 0 && budget <= 100000000;
        }

        internal static string AgentId(JObject profile)
        {
            string identity = (string)profile["identity"] ?? (string)profile["nickname"];
            using (var hash = SHA256.Create())
                return "agent-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity.ToLowerInvariant())), 0, 12)
                    .Replace("-", "").ToLowerInvariant();
        }

        internal static JArray Display(JArray profiles, JArray connected)
        {
            var rows = new JArray();
            for (int i = 0; i < profiles.Count; i++)
            {
                if (!(profiles[i] is JObject profile) || string.IsNullOrWhiteSpace((string)profile["nickname"]) ||
                    string.IsNullOrWhiteSpace((string)profile["model"]) || (string)profile["model"] == "Custom") continue;
                string id = AgentId(profile);
                var row = (JObject)profile.DeepClone();
                row["id"] = id;
                row["provider"] = (string)profile["model"];
                row["model"] = (string)profile["modelId"] ?? ((string)profile["model"] == "Codex" || (string)profile["model"] == "Claude Code" ? "Default" : "");
                row["ready"] = false;
                for (int j = 0; connected != null && j < connected.Count; j++)
                {
                    if ((string)connected[j]["id"] != id || (string)connected[j]["model"] != (string)row["model"] ||
                        (string)connected[j]["mode"] == "off") continue;
                    row["ready"] = (bool?)connected[j]["ready"] == true;
                    break;
                }
                rows.Add(row);
            }
            return rows;
        }

        internal static void Save(JArray profiles, string id, JObject settings)
        {
            int index = -1;
            for (int i = 0; i < profiles.Count; i++)
            {
                if (!(profiles[i] is JObject existing) || string.IsNullOrWhiteSpace((string)existing["nickname"])) continue;
                if (id != null && AgentId(existing) == id) index = i;
                else if (settings != null && string.Equals((string)existing["nickname"], (string)settings["nickname"], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("That agent nickname is already in use.");
            }
            if (settings == null)
            {
                if (index >= 0) profiles.RemoveAt(index);
                return;
            }
            if (id != null && index < 0) throw new InvalidOperationException("This agent was removed in another adapter.");
            if (index < 0 && profiles.Count >= 16) throw new InvalidOperationException("This workspace supports up to 16 agents.");
            var updated = index < 0 ? new JObject { ["identity"] = Guid.NewGuid().ToString("N") } : (JObject)profiles[index].DeepClone();
            updated["identity"] = (string)updated["identity"] ?? (string)updated["nickname"];
            updated["model"] = (string)settings["provider"];
            updated["modelId"] = (string)settings["model"];
            string[] fields = { "nickname", "mode", "allowEdits", "dailyRequests", "dailyOutputTokens", "endpoint", "keyEnvironment" };
            for (int i = 0; i < fields.Length; i++)
            {
                string field = fields[i];
                JToken value = settings[field];
                if (value == null || value.Type == JTokenType.Null) updated.Remove(field);
                else updated[field] = value.DeepClone();
            }
            if (index < 0) profiles.Add(updated);
            else profiles[index] = updated;
        }
    }
}
