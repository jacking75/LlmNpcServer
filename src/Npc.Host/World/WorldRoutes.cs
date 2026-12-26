using Npc.Host.Api;

namespace Npc.Host.World;

/// <summary>
/// 독립 세계의 읽기 전용 질의. 세계가 꺼져 있으면 라우트가 없다(404).
///
/// 상태는 드라이버 스레드에서만 읽을 수 있어 질문이 틱 끝에 줄을 선다. 줄이 차면 503 이다 —
/// 화면을 여럿 띄운 것으로 세계가 느려지지 않게 한다.
/// </summary>
internal static class WorldRoutes
{
    public const string Status = "/world/status";
    public const string Economy = "/world/economy";
    public const string Series = "/world/series";
    public const string Ledger = "/world/ledger";
    public const string History = "/world/history";
    public const string Decisions = "/world/decisions";
    public const string Resident = "/world/residents/{npc}";

    /// <summary>라우트를 연다.</summary>
    public static void MapStandaloneWorld(this WebApplication app, StandaloneWorld? world)
    {
        if (world is null)
        {
            return;
        }

        app.MapGet(Status, (CancellationToken ct) => Answer(world, world.Status, ct));
        app.MapGet(Economy, (CancellationToken ct) => Answer(world, world.Economy, ct));
        app.MapGet(Series, (CancellationToken ct) => Answer(world, world.Series, ct));
        app.MapGet(Ledger, (long? after, int? limit, int? npc, string? kind, CancellationToken ct) =>
            Answer(world, () => world.Ledger(after ?? 0, limit ?? 100, npc, kind), ct));
        app.MapGet(History, (long? after, int? limit, string? kind, CancellationToken ct) =>
            Answer(world, () => world.History(after ?? 0, limit ?? 100, kind), ct));
        app.MapGet(Decisions, (long? after, int? limit, int? npc, CancellationToken ct) =>
            Answer(world, () => world.Decisions(after ?? 0, limit ?? 100, npc), ct));
        app.MapGet(Resident, async (int npc, CancellationToken ct) =>
            world.IndexOf(npc) is var resident and >= 0
                ? await world.AskAsync(() => AnswerFor(world, resident, npc), ct) ?? TooMany()
                : Results.NotFound(new { error = "no such npc", npc }));
    }

    private static async Task<IResult> Answer<T>(StandaloneWorld world, Func<T> read, CancellationToken ct)
        where T : class =>
        await world.AskAsync(read, ct) is { } view
            ? Results.Ok(view)
            : TooMany();

    /// <summary>다른 샤드가 맡은 주민을 빈손으로 답하면 가진 것을 잃은 사람으로 보인다. 어디에 물을지를 답한다.</summary>
    private static IResult AnswerFor(StandaloneWorld world, int resident, int npc) => world.State.Owns(resident)
        ? Results.Ok(world.Resident(resident))
        : Results.NotFound(new { error = "npc is on another shard", npc, shard = world.State.OwnerOf(resident) });

    private static IResult TooMany() => Results.Json(
        new { error = "too many questions", limit = StandaloneWorld.MaxQuestions },
        statusCode: StatusCodes.Status503ServiceUnavailable);
}
