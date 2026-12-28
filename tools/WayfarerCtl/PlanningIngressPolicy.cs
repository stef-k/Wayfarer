namespace WayfarerCtl;

/// <summary>Exact retained Planning and Web lifecycle policies, independent of the selected application release bytes.</summary>
internal static class PlanningIngressPolicy
{
    internal const string Minimum = "1.9.24";
    internal const string Capable = "wayfarer-trip-dispatch-5-planning";
    internal const string SegmentOnly = "wayfarer-trip-dispatch-5-segment-only";
    internal const string Closed = "wayfarer-trip-dispatch-5-closed";
    internal static readonly string[] Modes = [Capable, SegmentOnly, Closed];
    private const string Uuid = "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}";

    /// <summary>Identifies the Planning transition for protocol selection only.</summary>
    internal static bool Supports(ReleaseManifest manifest) =>
        Version.Parse(manifest.Application.CompiledVersion) >= Version.Parse(Minimum);

    /// <summary>Never attest an earlier floor-five candidate as a replacement-aware writer.</summary>
    internal static string Mode(ReleaseManifest? manifest)
    {
        if (manifest is null) return Closed;
        if (!Supports(manifest)) return TripDispatchIngress.Capable(manifest) ? SegmentOnly : Closed;
        TripDispatchIngress.RequirePlanningOperator(manifest);
        return Capable;
    }

    /// <summary>Advertises lifecycle verification only with all superseded cookie writers closed.</summary>
    internal static string Render(string mode, bool external = false)
    {
        var ingress = mode switch
        {
            Capable => "X-Wayfarer-Verified-Trip-Ingress 6",
            SegmentOnly => "X-Wayfarer-Verified-Trip-Ingress 4",
            Closed => "-X-Wayfarer-Verified-Trip-Ingress",
            _ => throw new UsageException("Unknown retained Planning ingress mode.")
        };
        var segment = mode == Closed ? "" :
            "            not path_regexp protected_segment_create (?i)^/api/trips/[^/]+/editor/segments/receipt/?$\n";
        // Preserve the capable policy. Recovered writers may also accept mixed-case HTTP verbs.
        var mutations = mode == Capable ? "method POST PUT PATCH DELETE" : MethodExpression("POST|PUT|PATCH|DELETE");
        var advisory = mode == Closed ? "" : """
                    @advisory {
                        method POST
                        path_regexp planning_advisory ^/api/trips/[0-9a-f-]{36}/editor/planning/check$
                    }
                    reverse_proxy @advisory UPSTREAM {
                        header_up SIGNAL
                    }
            """;
        // The family matcher normalizes aliases. The exemption uses the original request URI.
        var qualifiedPatch = mode == Capable ?
            $"            expression `!{{http.request.orig_uri}}.matches('^/api/trips/{Uuid}/editor/planning/(trip|region|place|area|segment)/{Uuid}/receipt$')`\n" : "";
        var unavailableLifecycle = mode == Capable ? "" : @"|api/+trip-lifecycle/+web(/.*)?";
        var upstream = external ? "{$WAYFARER_UPSTREAM}" : "wayfarer:8080";
        var policy = $$"""
            {$PUBLIC_HOST} {
                route {
                    header /.well-known/wayfarer-trip-dispatch Cache-Control "no-store"
                    respond /.well-known/wayfarer-trip-dispatch "{{mode}}" 200
            {{advisory.Replace("UPSTREAM", upstream).Replace("SIGNAL", ingress)}}
            {{(mode == Capable ? "" : RecoveryWrites())}}
                    @segment {
                        {{mutations}}
                        path_regexp legacy_segments (?i)^/+api/+trips/+[^/]+/+editor/+segments(/[^/]+(/conditional)?)?/?$
            {{segment}}        }
                    @planning {
                        {{(mode == Capable ? "method PATCH" : mutations)}}
                        path_regexp legacy_planning (?i)^/+api/+trips/+[^/]+/+editor/+planning(/|$)
            {{qualifiedPatch}}        }
                    @lifecycle {
                        {{(mode == Capable ? "method POST" : MethodExpression("POST"))}}
                        path_regexp legacy_web_lifecycle (?i)^/+(user/+trip/+(create|delete|clone|import|toggleshareprogress)(/+[^/]+)?|api/+trip-compositions(/+(versions|copy|[^/]+/+(actions|finish)))?{{unavailableLifecycle}})/*$
                    }
                    handle @segment {
                        header Cache-Control "private, no-store"
                        header Content-Type "application/json"
                        respond `{"status":409,"code":"trip-write-upgrade-required"}` 409
                    }
                    handle @planning {
                        header Cache-Control "private, no-store"
                        header Content-Type "application/json"
                        respond `{"status":409,"code":"trip-write-upgrade-required"}` 409
                    }
                    handle @lifecycle {
                        header Cache-Control "private, no-store"
                        header Content-Type "application/json"
                        respond `{"status":409,"code":"trip-write-upgrade-required"}` 409
                    }
                    reverse_proxy {{upstream}} {
                        header_up {{ingress}}
                    }
                }
            }
            """;
        // The retained config never accepts an unaudited reload over Caddy's admin listener.
        const string global = "{\n\tadmin off\n}\n\n";
        return global + string.Join('\n', policy.Split('\n').Where(line => line.Length != 0).Select(CaddyIndent)) + "\n";
    }

    /// <summary>Fence shared paths before an incapable writer can parse mixed intent or issue a permit.
    /// Caddy matches the decoded path. Accept every nonempty identifier form and exempt static controls.</summary>
    private static string RecoveryWrites()
    {
        const string trips = "api/+trips/+";
        const string trip = trips + "[^/]+/+";
        const string item = "(regions|places|areas|segments)/+[^/]+";
        const string complete = "editor/+(places|segments)/+[^/]+/+receipt";
        const string fields = "(editor/+" + item + "/+conditional|conditional/+" + item + ")";
        const string planning = "(editor/+)?planning/+[^/]+/+[^/]+";
        const string metadata = "(editor/+metadata/+)?conditional";
        const string put = trips + "([^/]+|" + item + ")|" + trip + "(editor/+" + item + "|" + complete + ")";
        const string patch = trip + "(editor/+metadata|" + metadata + "|(" + fields + "|" + planning + ")(/+receipt)?)";
        const string issue = trip + "(" + metadata + "|" + complete + "|(" + fields + "|" + planning + ")/+receipt)/+operations";
        // Web imports, compositions and the whole Web lifecycle family already close below.
        const string post = trips + "(native/+import|compositions/+[^/]+/+actions|copy)|" +
            "api/+trip-lifecycle/+bearer/+(compose-apply|copy|kml-import)/+(write|operations)|" + issue;

        const string segmentOrder = "editor/+segments/+order/+receipt";
        return Fence("PUT", put, trips + "active|" + trip + "(editor/+regions/+order|" + segmentOrder + ")")
            + Fence("PATCH", patch)
            + Fence("POST", post, trip + "(conditional/+(regions|segments)/+order/+receipt|" + segmentOrder + ")/+operations");
    }

    /// <summary>Match the routed method without relying on a proxy normalizing it first.</summary>
    private static string MethodExpression(string verbs) =>
        $"expression `{{http.request.method}}.matches('(?i)^({verbs})$')`";

    /// <summary>Use the same private response as the permanent closures, leaving GET history routable.</summary>
    private static string Fence(string method, string routes, string? except = null)
    {
        var name = "replacement_" + method.ToLowerInvariant();
        var exemption = except is null ? "" : $"            not path_regexp {name}_safe (?i)^/+({except})/*$\n";
        return $$"""
                    @{{name}} {
                        {{MethodExpression(method)}}
                        path_regexp {{name}} (?i)^/+({{routes}})/*$
            {{exemption}}        }
                    handle @{{name}} {
                        header Cache-Control "private, no-store"
                        header Content-Type "application/json"
                        respond `{"status":409,"code":"trip-write-upgrade-required"}` 409
                    }

            """;
    }

    /// <summary>Uses Caddyfile tab indentation for the generated retained configuration.</summary>
    private static string CaddyIndent(string line)
    {
        var text = line.TrimStart(' ');
        return new string('\t', (line.Length - text.Length) / 4) + text;
    }
}
