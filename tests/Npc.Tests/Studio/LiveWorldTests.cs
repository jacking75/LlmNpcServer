using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npc.Studio;
using Npc.Studio.Services;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.Studio;

/// <summary>
/// V2-405 · V2-506 — 구경이 세계를 늦추지 않는다. 세계는 틱 하나에 질문 하나만 답하므로, 열어 둔 화면의 수만큼 물으면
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

    /// <summary>
    /// 사람마다 다른 주민을 보면 같은 질문을 나눠 주는 것으로는 막지 못한다. 몰린 질문은 상한까지만 가고 나머지는 바로 거절된다.
    /// 거절한 질문이 차례를 먹으면 몰린 뒤로 아무도 답을 못 받는다.
    /// </summary>
    [Fact]
    public async Task DifferentQuestions_ShareOneAllowance()
    {
        int asked = 0;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication server = builder.Build();
        server.MapGet("/world/residents/{npc:int}", (int npc) =>
        {
            Interlocked.Increment(ref asked);
            return Results.Json(new { npc, profession = "villager", zone = "town", tier = "Active", goal = "Routine", goalVersion = 0, urgency = 0, holdings = new { }, relations = Array.Empty<int>(), memories = Array.Empty<int>() });
        });
        server.MapGet("/admin/clock", () => Results.Json(new LiveClock(true, 1, 0, null, 1_440, 600, 6)));
        await server.StartAsync();

        using var client = new LiveClient(
            new StudioOptions(TestPaths.MasterData, "127.0.0.1", 0, ReadOnly: true) { Server = server.Urls.First() });

        LiveAnswer<ResidentState>[] crowd = await Task.WhenAll(Enumerable.Range(1, 200).Select(client.ResidentAsync));

        const int Allowed = LiveClient.QuestionBurst + (LiveClient.QuestionsPerSecond * LiveClient.MaxWaitMs / 1_000);
        Assert.InRange(asked, LiveClient.QuestionBurst, Allowed + 1);
        Assert.Equal(asked, crowd.Count(a => a.Value is not null));
        Assert.All(crowd.Where(a => a.Value is null), a => Assert.Contains("미뤘다", a.Problem, StringComparison.Ordinal));

        // 시계는 세계의 차례를 쓰지 않는다. 몰려 있어도 세울 수 있어야 한다.
        Assert.True((await client.ClockAsync()).Value!.Running);
        Assert.NotNull((await client.ResidentAsync(999)).Value);

        await server.StopAsync();
    }
}
