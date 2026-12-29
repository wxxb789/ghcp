using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    private static async Task WriteSseAsync(
        HttpContext context,
        byte[] response,
        MockUpstreamOptions options,
        MockStreamGate gate,
        string scenario)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";

        Stream body = context.Response.Body;
        int start = 0;
        bool firstFrame = true;

        while (start < response.Length)
        {
            int end = FindFrameEnd(response, start);
            if (options.StampEvents)
            {
                byte[] frame = response.AsMemory(start, end - start).ToArray();
                long ticks = (options.TimeProvider ?? TimeProvider.System).GetTimestamp();
                await body.WriteAsync(MockEventStamper.StampFrame(frame, scenario, ticks), context.RequestAborted);
            }
            else
            {
                await body.WriteAsync(response.AsMemory(start, end - start), context.RequestAborted);
            }

            await body.FlushAsync(context.RequestAborted);
            start = end;

            if (firstFrame && options.HoldStreamUntilReleased)
            {
                firstFrame = false;
                await gate.Released.WaitAsync(context.RequestAborted);
            }
            else if (options.InterEventMs > 0 && start < response.Length)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.InterEventMs), TimeProvider.System, context.RequestAborted);
            }
        }
    }
}
