using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365Target;
using Ghcp.Kernel.DashboardWire;
using Ghcp.Platform;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.Features.DashboardM365;

/// <summary>
/// Read-only projection for <c>GET /dashboard/api/m365</c> (ghc-proxy
/// <c>src/routes/dashboard/m365.ts</c>) plus the ghcp-only <c>servingBackend</c>/<c>installState</c>
/// fields (delta <c>m365-dashboard-fields</c>). Reading never acquires a token.
/// </summary>
internal static class DashboardM365Projection
{
    private const string MessagesEndpoint = "/v1/messages";
    private const string DefaultClientModel = "claude-opus-5.5";
    private const string OnboardingUnavailableReason = "This process was started without account management.";

    public static DashboardM365Response Build(
        Registry? registry,
        AccountRuntimeTable table,
        GhcpRuntimeOptions options,
        DateTimeOffset now)
    {
        var targets = CollectTargets(registry, table);
        List<DashboardM365RoutingRow> routing = targets
            .Select(static entry => new DashboardM365RoutingRow
            {
                Target = entry.Name,
                Hostname = entry.Hostname,
                Kind = entry.Kind == AccountTargetKind.M365 ? "m365" : "github",
                IsDefault = entry.IsDefault,
            })
            .ToList();
        DashboardM365Onboarding onboarding = registry is not null
            ? new DashboardM365Onboarding { Status = "available" }
            : new DashboardM365Onboarding { Status = "unavailable", Reason = OnboardingUnavailableReason };
        M365Config? saved = registry?.CurrentM365Config ?? options.M365Config;
        (string Name, string Hostname, bool IsDefault, AccountTargetKind Kind, AccountRuntime Runtime)? m365 = null;
        foreach (var entry in targets)
        {
            if (string.Equals(entry.Name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            {
                m365 = entry;
                break;
            }
        }

        if (m365 is null)
        {
            string unregisteredEndpoint = EndpointText(M365TargetEndpoints.Selected(saved));
            return new DashboardM365Response
            {
                SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
                GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
                Registered = false,
                Endpoint = unregisteredEndpoint,
                Endpoints = ServedEndpoints(unregisteredEndpoint, saved?.Endpoints),
                ModelCount = 0,
                Models = [],
                Routing = routing,
                Onboarding = onboarding,
            };
        }

        Target target = (Target)m365.Value.Runtime.Bearer;
        string endpoint = EndpointText(target.Endpoint);
        List<string> modelIds = ModelIds(target);
        string? servingBackend = target.LastServingBackend;
        return new DashboardM365Response
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
            Registered = true,
            Endpoint = endpoint,
            Endpoints = ServedEndpoints(endpoint, saved?.Endpoints),
            Hostname = m365.Value.Hostname,
            Account = OptionalText(target.Options.MscAuthAccount ?? target.Options.Account ?? saved?.Account),
            Username = OptionalText(!string.IsNullOrEmpty(target.Username) ? target.Username : target.Options.Upn),
            Tenant = OptionalText(target.Tenant),
            TokenExpiresAt = DashboardEnvelope.FormatTimestamp(target.TokenExpiresAt),
            ModelCount = modelIds.Count,
            Models = modelIds,
            Availability = Availability(m365.Value.Runtime.M365),
            Routing = routing,
            Client = new DashboardM365Client
            {
                BaseUrl = BaseUrl(m365.Value.Hostname, options.Port),
                Model = ClientModel(target),
            },
            Onboarding = onboarding,
            ServingBackend = OptionalText(servingBackend),
            InstallState = InstallState(target.GetInstallState()),
        };
    }

    private static List<(string Name, string Hostname, bool IsDefault, AccountTargetKind Kind, AccountRuntime Runtime)> CollectTargets(
        Registry? registry,
        AccountRuntimeTable table)
    {
        var targets = new List<(string Name, string Hostname, bool IsDefault, AccountTargetKind Kind, AccountRuntime Runtime)>();
        if (registry is not null)
        {
            AccountSnapshot snapshot = registry.GetSnapshot();
            foreach (AccountSnapshotEntry entry in snapshot.Accounts)
            {
                targets.Add((entry.Name, entry.Hostname, entry.IsDefault, entry.Runtime.TargetKind, entry.Runtime));
            }

            return targets;
        }

        if (!table.RoutingEnabled)
        {
            return targets;
        }

        foreach (AccountRuntime runtime in table.Runtimes.Values.OrderBy(
                     static runtime => runtime.Name,
                     StringComparer.InvariantCulture))
        {
            targets.Add((runtime.Name, runtime.Hostname ?? string.Empty, runtime.IsDefault, runtime.TargetKind, runtime));
        }

        return targets;
    }

    private static DashboardM365Availability Availability(M365TargetState? state)
    {
        if (state is null || state.IsReady)
        {
            return new DashboardM365Availability { Status = "ready" };
        }

        return new DashboardM365Availability
        {
            Status = "unavailable",
            Cause = state.Cause,
        };
    }

    private static List<string> ModelIds(Target target)
    {
        var models = target.Models;
        if (models is null)
        {
            return [];
        }

        var ids = new List<string>(models.Count);
        foreach (var model in models)
        {
            ids.Add(model.Id.ValueKind == JsonValueKind.String ? model.Id.GetString() ?? string.Empty : string.Empty);
        }

        return ids;
    }

    private static string ClientModel(Target target)
    {
        var models = target.Models;
        var first = new List<string>();
        string? messagesModel = null;
        if (models is not null)
        {
            foreach (var model in models)
            {
                string id = model.Id.ValueKind == JsonValueKind.String ? model.Id.GetString() ?? string.Empty : string.Empty;
                if (id.Length > 0)
                {
                    first.Add(id);
                }

                if (messagesModel is null
                    && id.Length > 0
                    && model.SupportedEndpoints?.Contains(MessagesEndpoint, StringComparer.Ordinal) == true)
                {
                    messagesModel = id;
                }
            }
        }

        return messagesModel ?? (first.Count > 0 ? first[0] : DefaultClientModel);
    }

    private static string BaseUrl(string hostname, int port) =>
        port > 0 ? $"http://{hostname}:{port}" : $"http://{hostname}";

    private static List<string> ServedEndpoints(string selected, IReadOnlyList<Uri>? saved)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var endpoints = new List<string>();
        foreach (Uri endpoint in M365TargetEndpoints.BuiltIns)
        {
            Add(EndpointText(endpoint));
        }

        if (saved is not null)
        {
            foreach (Uri endpoint in saved)
            {
                Add(EndpointText(endpoint));
            }
        }

        Add(selected);
        return endpoints;

        void Add(string value)
        {
            if (seen.Add(value))
            {
                endpoints.Add(value);
            }
        }
    }

    private static string EndpointText(Uri endpoint) => endpoint.AbsoluteUri;

    private static string? OptionalText(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static DashboardM365InstallState InstallState(M365BackendInstallState state) =>
        new()
        {
            Kind = state.Kind switch
            {
                M365InstallKind.NotApplicable => "not_applicable",
                M365InstallKind.NotInstalled => "not_installed",
                M365InstallKind.Installing => "installing",
                M365InstallKind.Installed => "installed",
                M365InstallKind.Failed => "failed",
                _ => "not_applicable",
            },
            Path = state.Path,
            Version = state.Version,
            Verified = state.Verified,
            Cause = state.Cause,
        };
}
