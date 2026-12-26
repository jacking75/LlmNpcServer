using Npc.Host.Api;
using Npc.World;

namespace Npc.Host.World;

/// <summary>
/// 나눠 맡는 세계의 라우트. <c>--world-peers</c> 를 준 서버에만 있다.
///
/// 편지함은 원장을 바꾼다. <c>/world</c> 아래라 토큰이 있으면 토큰을 요구하고, 토큰이 없으면
/// 바깥 주소에 묶는 것 자체가 기동에서 거절된다.
/// </summary>
internal static class ShardRoutes
{
    public const string Shards = "/world/shards";
    public const string Letters = "/world/shards/letters";
    public const string HandOff = "/admin/world/handoff";

    /// <summary>받은 것이 확정되기를 기다렸다 답하는 상한. 넘으면 지금까지의 번호로 답한다.</summary>
    private static readonly TimeSpan s_settle = TimeSpan.FromSeconds(1);

    /// <summary>읽기와 편지함을 연다.</summary>
    public static void MapShards(this WebApplication app, StandaloneWorld? world)
    {
        if (world?.Port is not { } port)
        {
            return;
        }

        app.MapGet(Shards, async (CancellationToken ct) => await world.AskAsync(world.ShardsView, ct) is { } view
            ? Results.Ok(view) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        app.MapPost(Letters, async (HttpRequest request, CancellationToken ct) =>
        {
            // 토큰 없이도 열리고 원장을 바꾼다. 이 PC 에서 열어 둔 웹페이지가 지어낸 편지를 넣지 못하게 한다.
            if (AdminAuth.IsFromAnotherSite(request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, ct);
            ShardLetter? letter;

            try
            {
                (_, letter) = ShardLetterCodec.Read(body.ToArray());
            }
            catch (InvalidDataException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }

            if (letter is null)
            {
                return Results.BadRequest(new { error = "빈 편지다." });
            }

            ShardVerdict verdict = port.Accept(letter);

            // 확정된 번호로 답하면 상대가 같은 것을 다시 보내지 않는다. 답하지 못해도 틀리지는 않는다.
            for (TimeSpan waited = TimeSpan.Zero;
                verdict == ShardVerdict.Ok && letter.Records is [.., var last] && waited < s_settle
                    && port.ReceivedFrom(letter.From) < last.Args[1];
                waited += TimeSpan.FromMilliseconds(20))
            {
                await Task.Delay(20, ct);
            }

            return Results.Bytes(
                ShardLetterCodec.Write(verdict, verdict == ShardVerdict.Stranger ? null : port.LetterTo(letter.From, reply: true)));
        });
    }

    /// <summary>존을 넘기는 지시. 관리 라우트와 같은 자리에서 연다.</summary>
    public static void MapHandOff(this WebApplication app, StandaloneWorld? world, AuditLog audit, Func<long> tick)
    {
        if (world?.Port is null)
        {
            return;
        }

        app.MapPost(HandOff, async (HttpContext context, string? zone, int? to, string? reason, CancellationToken ct) =>
        {
            string? refused = zone is null || to is null
                ? "zone 과 to 가 필요하다." : await world.HandOffAsync(zone, to.Value, ct);
            string detail = refused ?? $"존 '{zone}' 를 샤드 {to} 로 넘겼다. 확정되면 떠난다";

            audit.Write(new AuditEntry(
                tick(), "world-handoff", $"{zone}→{to}", context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                reason ?? "(사유 없음)", detail));

            var result = new AdminResult(refused is null, detail, []);
            return refused is null ? Results.Ok(result) : Results.BadRequest(result);
        });
    }
}
