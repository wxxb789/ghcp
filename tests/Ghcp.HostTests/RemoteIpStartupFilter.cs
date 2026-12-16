using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Ghcp.HostTests;

/// <summary>TestServer provides no peer address; this filter sets it before routing for every request.</summary>
public sealed class RemoteIpStartupFilter : IStartupFilter
{
    private readonly RemoteIpAccessor _accessor;

    public RemoteIpStartupFilter(RemoteIpAccessor accessor)
    {
        _accessor = accessor;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                IPAddress? address = _accessor.Address;
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
}
