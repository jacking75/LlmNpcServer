using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npc.Studio;
using Npc.Studio.Services;

namespace Npc.Tests.Studio;

/// <summary>
/// V2-405 — 구경이 세계를 늦추지 않는다. 세계는 틱 하나에 질문 하나만 답하므로, 열어 둔 화면의 수만큼 물으면
/// 화면끼리 서로의 차례를 빼앗고 끝내 거절당한다.
/// </summary>
public sealed class LiveWorldTests
{
    [Fact]
    public async Task ManyScreens_AskOnce()
    {
        int asked = 0, strangers = 0;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication server = builder.Build();

        server.MapGet("/admin/clock", async (HttpContext context) =>
        {
            Interlocked.Increment(ref asked);

            // 토큰은 서버가 읽는 머리말로 가야 한다. 예전에는 아무도 읽지 않는 이름으로 보냈다.
            if (context.Request.Headers.Authorization != "Bearer s3cret")
            {
                Interlocked.Increment(ref strangers);
            }

            await Task.Delay(50);

            return Results.Json(new LiveClock(true, 1, asked, null, 1_440, 600, 6));
        });
        server.MapPost("/admin/clock", () => Results.Json(new LiveClock(false, 1, 0, null, 1_440, 600, 6)));
        await server.StartAsync();

        using var client = new LiveClient(
            new StudioOptions(TestPaths.MasterData, "127.0.0.1", 0, ReadOnly: true) { Server = server.Urls.First(), Token = "s3cret" });

        LiveAnswer<LiveClock>[] screens = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.ClockAsync()));

        Assert.All(screens, s => Assert.True(s.Value!.Running));
        Assert.Equal((1, 0), (asked, strangers));

        // 사람이 세운 뒤에 앞의 답("가고 있다")을 다시 보이지 않는다.
        Assert.False((await client.SetClockAsync(run: false)).Value!.Running);
        await client.ClockAsync();
        Assert.Equal(2, asked);

        // 독립 세계가 아닌 서버에는 그 길이 없다. 빈 화면이 아니라 까닭을 말한다.
        Assert.Contains("독립 세계", (await client.EconomyAsync()).Problem, StringComparison.Ordinal);

        await server.StopAsync();
    }
}
