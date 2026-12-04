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
        /// <summary>
        /// Port of zapret's "YouTube WS" idea to a userspace proxy: video traffic is sent through
        /// a second copy of the outbound whose TCP window is clamped, so the carrier cannot
        /// rely on a huge receive window while it throttles googlevideo. Linux/Android only;
        /// Windows ignores tcpWindowClamp.
        /// </summary>
        public static string ApplyYoutubeClamp(string json, bool enabled, int windowClamp)
        {
            if (!enabled || string.IsNullOrWhiteSpace(json))
                return json;

            try
            {
                JObject root = JObject.Parse(json);
                if (root["outbounds"] is not JArray outbounds || outbounds.Count == 0)
                    return json;

                JObject? source = null;
                foreach (JToken item in outbounds)
                {
                    if (item is not JObject candidate)
                        continue;

                    string protocol = candidate.Value<string>("protocol") ?? string.Empty;
                    if (protocol.Length == 0
                        || protocol == "freedom"
                        || protocol == "blackhole"
                        || protocol == "dns")
                        continue;

                    source = candidate;
                    break;
                }

                if (source == null)
                    return json;

                foreach (JToken item in outbounds)
                {
                    if (item is JObject existing && existing.Value<string>("tag") == "video")
                        return json;
                }

                JObject video = (JObject)source.DeepClone();
                video["tag"] = "video";

                if (video["streamSettings"] is not JObject stream)
                {
                    stream = new JObject();
                    video["streamSettings"] = stream;
                }

                if (stream["sockopt"] is not JObject sockopt)
                {
                    sockopt = new JObject();
                    stream["sockopt"] = sockopt;
                }

                sockopt["tcpWindowClamp"] = windowClamp > 0 ? windowClamp : 65535;
                outbounds.Add(video);

                if (root["routing"] is not JObject routing)
                {
                    routing = new JObject { ["domainStrategy"] = "AsIs" };
                    root["routing"] = routing;
                }

                if (routing["rules"] is not JArray rules)
                {
                    rules = new JArray();
                    routing["rules"] = rules;
                }

                rules.Insert(0, new JObject
                {
                    ["type"] = "field",
                    ["domain"] = new JArray("googlevideo.com", "youtube.com", "ytimg.com", "ggpht.com"),
                    ["outboundTag"] = "video"
                });

                DiagnosticLog.Write("TrafficGuards", $"YouTube WS mode: video outbound clamps the TCP window to {sockopt["tcpWindowClamp"]}");
                return root.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("TrafficGuards.ApplyYoutubeClamp", ex);
                return json;
            }
        }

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