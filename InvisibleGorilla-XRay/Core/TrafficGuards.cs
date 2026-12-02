using System;
using Newtonsoft.Json.Linq;

namespace InvisibleGorillaXRay.Core
{
    /// <summary>
    /// Adds routing guards that the core would otherwise not know about: when UDP is disabled
    /// the client must reject QUIC (udp/443) explicitly. Without that rule browsers keep trying
    /// QUIC and wait for a timeout instead of switching to TCP.
    /// </summary>
    public static class TrafficGuards
    {
        public static string Apply(string json, bool udpEnabled)
        {
            if (string.IsNullOrWhiteSpace(json) || udpEnabled)
                return json;

            try
            {
                JObject root = JObject.Parse(json);

                if (root["outbounds"] is not JArray outbounds)
                    return json;

                bool hasBlock = false;
                foreach (JToken item in outbounds)
                {
                    if (item is JObject outbound
                        && string.Equals(outbound.Value<string>("protocol"), "blackhole", StringComparison.OrdinalIgnoreCase))
                    {
                        hasBlock = true;
                        break;
                    }
                }

                if (!hasBlock)
                {
                    outbounds.Add(new JObject
                    {
                        ["tag"] = "blocked",
                        ["protocol"] = "blackhole",
                        ["settings"] = new JObject()
                    });
                }

                if (root["routing"] is not JObject routing)
                {
                    routing = new JObject();
                    root["routing"] = routing;
                }

                if (routing["rules"] is not JArray rules)
                {
                    rules = new JArray();
                    routing["rules"] = rules;
                }

                foreach (JToken rule in rules)
                {
                    if (rule is JObject existing
                        && string.Equals(existing.Value<string>("outboundTag"), "blocked", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(existing.Value<string>("network"), "udp", StringComparison.OrdinalIgnoreCase))
                        return json;
                }

                rules.Add(new JObject
                {
                    ["type"] = "field",
                    ["network"] = "udp",
                    ["port"] = "443",
                    ["outboundTag"] = "blocked"
                });

                DiagnosticLog.Write("TrafficGuards", "UDP is disabled: QUIC (udp/443) is rejected in routing");
                return root.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("TrafficGuards.Apply", ex);
                return json;
            }
        }
    }
}