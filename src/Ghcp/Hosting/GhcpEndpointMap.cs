using Ghcp.Features.ChatCompletions;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.DashboardM365;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.DashboardRequests;
using Ghcp.Features.DashboardShell;
using Ghcp.Features.Decisions;
using Ghcp.Features.Embeddings;
using Ghcp.Features.Health;
using Ghcp.Features.ImagesEdits;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Features.Messages;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelsList;
using Ghcp.Features.Responses;
using Ghcp.Features.ResponsesResources;
using Ghcp.Features.SystemOne;
using Ghcp.Features.TokenStatus;
using Ghcp.Features.UsageStatus;

namespace Ghcp.Hosting;

public static class GhcpEndpointMap
{
    public static void Map(WebApplication app)
    {
        ChatCompletionsEndpoint.Map(app);
        MessagesEndpoint.Map(app);
        MessagesCountTokensEndpoint.Map(app);
        ResponsesEndpoint.Map(app);
        ResponsesResourcesEndpoint.Map(app);
        EmbeddingsEndpoint.Map(app);
        ImagesGenerationsEndpoint.Map(app);
        ImagesEditsEndpoint.Map(app);
        DecisionsEndpoint.Map(app);
        SystemOneEndpoint.Map(app);
        ModelsListEndpoint.Map(app);
        HealthEndpoint.Map(app);
        TokenStatusEndpoint.Map(app);
        UsageStatusEndpoint.Map(app);
        DashboardOverviewEndpoint.Map(app);
        DashboardRequestsEndpoint.Map(app);
        DashboardModelsEndpoint.Map(app);
        DashboardBehaviorEndpoint.Map(app);
        DashboardAccountsEndpoint.Map(app);
        DashboardRefreshEndpoint.Map(app);
        DashboardM365Endpoint.Map(app);
        DashboardShellEndpoint.Map(app);
        UnknownRouteEndpoint.Map(app);
    }
}
