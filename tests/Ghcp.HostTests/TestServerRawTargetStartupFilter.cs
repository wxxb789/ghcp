using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Ghcp.HostTests;

/// <summary>TestServer leaves <see cref="IHttpRequestFeature.RawTarget"/> empty; emulate Kestrel for raw-id routes.</summary>
public sealed class TestServerRawTargetStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                IHttpRequestFeature? feature = context.Features.Get<IHttpRequestFeature>();
                if (feature is not null && string.IsNullOrEmpty(feature.RawTarget))
                {
                    feature.RawTarget = (context.Request.Path.Value ?? string.Empty)
                        + (context.Request.QueryString.Value ?? string.Empty);
                }

                await nextMiddleware();
            });
            next(app);
        };
    }
}
