using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Npc.WorldSpec.Runs;

namespace Npc.Studio.Services;

/// <summary>돌고 있는 세계에 물은 답. 못 받았으면 <paramref name="Problem"/> 이 까닭이다.</summary>
/// <param name="Value">답.</param>
/// <param name="Problem">사람이 읽는 까닭. 받았으면 빈 문자열이다.</param>
public sealed record LiveAnswer<T>(T? Value, string Problem)
    where T : class;

/// <summary>세계의 시계 (<c>/admin/clock</c>).</summary>
/// <param name="Running">가고 있는가.</param>
/// <param name="Speed">초당 10틱의 몇 배인가. 0 은 쉬지 않는다.</param>
/// <param name="Tick">지금 틱.</param>
/// <param name="StopAt">여기까지 가면 선다.</param>
/// <param name="TicksPerDay">게임 하루의 틱 수.</param>
/// <param name="TimeScale">세계의 배속. 도는 중에는 못 바꾼다.</param>
/// <param name="StartHour">틱 0 의 게임 시각.</param>
public sealed record LiveClock(
    bool Running, int Speed, long Tick, long? StopAt, long TicksPerDay, int TimeScale, int StartHour);

/// <summary>세계의 상태 (<c>/world/status</c>) 에서 화면이 쓰는 것.</summary>
/// <param name="WorldId">규칙 파일이 정한 이름.</param>
/// <param name="Tick">틱.</param>
/// <param name="Seq">원장의 마지막 순번.</param>
/// <param name="Fault">저장소가 고장났으면 그 까닭.</param>
/// <param name="Residents">주민 수.</param>
/// <param name="StateHash">세계 상태의 해시.</param>
/// <param name="CostP99Ms">세계 갱신이 틱에 쓴 시간의 p99.</param>
/// <param name="Broken">깨진 원장 규칙.</param>
/// <param name="SnapshotFailures">스냅숏을 남기지 못한 횟수.</param>
/// <param name="SnapshotError">마지막 스냅숏을 남기지 못한 까닭. 남겼으면 null.</param>
public sealed record LiveWorldStatus(
    string WorldId, long Tick, long Seq, string? Fault, int Residents, string StateHash, double CostP99Ms, ImmutableArray<string> Broken,
    int SnapshotFailures = 0, string? SnapshotError = null);

/// <summary>독립 세계의 읽기 질의와 시계. 값은 전부 서버가 낸 것이고 여기서 셈하지 않는다.</summary>
public sealed partial class LiveClient
{
    /// <summary>
    /// 같은 것을 이 시간 안에 다시 물으면 앞의 답을 나눠 준다. 세계는 틱 하나에 질문 하나만 답하므로, 열어 둔 화면의
    /// 수만큼 물으면 서로의 차례를 빼앗는다. 화면이 몇이든 서버가 받는 질문은 종류마다 1초에 하나다.
    /// </summary>
    public const int SharedMs = 1_000;

    /// <summary>세계에 1초에 보내는 질문의 상한. 종류와 화면이 몇이든 합쳐서 이만큼이다.</summary>
    public const int QuestionsPerSecond = 4;

    /// <summary>쉬다가 한꺼번에 물을 수 있는 수. 화면 하나를 여는 데 드는 만큼이다.</summary>
    public const int QuestionBurst = 8;

    /// <summary>차례가 이보다 멀면 기다리지 않고 거절한다. 늦게 온 답은 이미 지난 세계다.</summary>
    public const int MaxWaitMs = 2_000;

    private readonly Lock _sharing = new();
    private long _turn;
    private readonly Dictionary<string, (long At, Task Answer)> _shared = new(StringComparer.Ordinal);

    /// <summary>세계의 상태.</summary>
    public Task<LiveAnswer<LiveWorldStatus>> WorldStatusAsync() => ShareAsync<LiveWorldStatus>("world/status");

    /// <summary>경제 한 장.</summary>
    public Task<LiveAnswer<EconomyState>> EconomyAsync() => ShareAsync<EconomyState>("world/economy");

    /// <summary>주기마다의 기록.</summary>
    public Task<LiveAnswer<EconomySeries>> SeriesAsync() => ShareAsync<EconomySeries>("world/series");

    /// <summary>원장 한 쪽.</summary>
    /// <param name="after">이 순번 뒤부터.</param>
    /// <param name="limit">줄 수.</param>
    /// <param name="npc">이 NPC 가 당사자이거나 상대인 것만.</param>
    /// <param name="kind">이 종류만.</param>
    public Task<LiveAnswer<LedgerSlice>> LedgerAsync(long after, int limit, int? npc, string? kind) =>
        ShareAsync<LedgerSlice>(string.Create(CultureInfo.InvariantCulture, $"world/ledger?after={after}&limit={limit}")
            + (npc is { } n ? "&npc=" + n.ToString(CultureInfo.InvariantCulture) : null)
            + (string.IsNullOrEmpty(kind) ? null : "&kind=" + Uri.EscapeDataString(kind)));

    /// <summary>역사 한 쪽.</summary>
    /// <param name="after">이 번호 뒤부터.</param>
    /// <param name="limit">줄 수.</param>
    /// <param name="kind">이 종류만.</param>
    public Task<LiveAnswer<HistorySlice>> HistoryAsync(long after, int limit, string? kind = null) =>
        ShareAsync<HistorySlice>(string.Create(CultureInfo.InvariantCulture, $"world/history?after={after}&limit={limit}")
            + (string.IsNullOrEmpty(kind) ? null : "&kind=" + Uri.EscapeDataString(kind)));

    /// <summary>주민이 무엇을 왜 골랐는가 한 쪽.</summary>
    /// <param name="after">원장의 이 순번 뒤부터.</param>
    /// <param name="limit">줄 수.</param>
    /// <param name="npc">이 NPC 의 것만.</param>
    public Task<LiveAnswer<ChoiceSlice>> ChoicesAsync(long after, int limit, int? npc) =>
        ShareAsync<ChoiceSlice>(string.Create(CultureInfo.InvariantCulture, $"world/decisions?after={after}&limit={limit}")
            + (npc is { } n ? "&npc=" + n.ToString(CultureInfo.InvariantCulture) : null));

    /// <summary>주민 한 사람. 관계와 기억이 여기에 있다.</summary>
    public Task<LiveAnswer<ResidentState>> ResidentAsync(int npc) =>
        ShareAsync<ResidentState>(string.Create(CultureInfo.InvariantCulture, $"world/residents/{npc}"));

    /// <summary>시계.</summary>
    public Task<LiveAnswer<LiveClock>> ClockAsync() => ShareAsync<LiveClock>("admin/clock");

    /// <summary>시계를 바꾼다. 비운 것은 그대로 둔다.</summary>
    /// <param name="run">가는가, 서는가.</param>
    /// <param name="speed">초당 10틱의 몇 배. 0 은 쉬지 않는다.</param>
    /// <param name="days">이만큼 날이 바뀔 때까지 가고 선다.</param>
    public async Task<LiveAnswer<LiveClock>> SetClockAsync(bool? run = null, int? speed = null, int? days = null)
    {
        string route = "admin/clock?reason=studio"
            + (run is { } go ? "&run=" + (go ? "true" : "false") : null)
            + (speed is { } times ? "&speed=" + times.ToString(CultureInfo.InvariantCulture) : null)
            + (days is { } more ? "&days=" + more.ToString(CultureInfo.InvariantCulture) : null);
        LiveAnswer<LiveClock> answer = await FetchAsync<LiveClock>(HttpMethod.Post, route).ConfigureAwait(false);

        lock (_sharing)
        {
            // 방금 바꾼 것을 앞의 답으로 덮지 않는다.
            _shared.Clear();
        }

        return answer;
    }

    private Task<LiveAnswer<T>> ShareAsync<T>(string route)
        where T : class
    {
        string key = Server + "|" + route;

        lock (_sharing)
        {
            long now = Environment.TickCount64;

            foreach (string old in _shared.Where(s => now - s.Value.At >= SharedMs && s.Value.Answer.IsCompleted)
                .Select(s => s.Key).ToArray())
            {
                _shared.Remove(old);
            }

            if (_shared.TryGetValue(key, out (long At, Task Answer) held))
            {
                return (Task<LiveAnswer<T>>)held.Answer;
            }

            int wait = route.StartsWith("world/", StringComparison.Ordinal) ? TakeTurn(now) : 0;

            if (wait > MaxWaitMs)
            {
                // 거절은 나눠 주지 않는다. 다음에 물으면 다시 차례를 본다.
                return Task.FromResult(new LiveAnswer<T>(null, Crowded));
            }

            Task<LiveAnswer<T>> answer = AfterAsync<T>(wait, route);
            _shared[key] = (now + wait, answer);

            return answer;
        }
    }

    /// <summary>
    /// 이 질문이 기다릴 시간. 질문마다 자리를 하나씩 앞당겨 쓰고, 자리는 1초에 <see cref="QuestionsPerSecond"/> 개씩 생긴다.
    /// 거절할 질문은 자리를 쓰지 않는다 — 쓰면 몰린 뒤로 아무도 못 묻는다.
    /// </summary>
    private int TakeTurn(long now)
    {
        const int Interval = 1_000 / QuestionsPerSecond;

        long turn = Math.Max(_turn, now - ((QuestionBurst - 1) * Interval));
        long wait = Math.Max(0, turn - now);

        if (wait <= MaxWaitMs)
        {
            _turn = turn + Interval;
        }

        return (int)wait;
    }

    private async Task<LiveAnswer<T>> AfterAsync<T>(int wait, string route)
        where T : class
    {
        if (wait > 0)
        {
            await Task.Delay(wait).ConfigureAwait(false);
        }

        return await FetchAsync<T>(HttpMethod.Get, route).ConfigureAwait(false);
    }

    private async Task<LiveAnswer<T>> FetchAsync<T>(HttpMethod method, string route)
        where T : class
    {
        if (AddressOf(Server) is not { } address)
        {
            return new LiveAnswer<T>(null, ConfigProblem);
        }

        try
        {
            using var request = new HttpRequestMessage(method, new Uri(address, route));
            using HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? new LiveAnswer<T>(JsonSerializer.Deserialize<T>(body, EconomyReport.Json), string.Empty)
                : new LiveAnswer<T>(null, ProblemOf(response.StatusCode, route, body));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new LiveAnswer<T>(null, $"서버 {address} 가 답하지 않는다.");
        }
        catch (JsonException ex)
        {
            return new LiveAnswer<T>(null, $"서버의 답을 읽지 못했다. Studio 와 서버의 판이 다른지 본다: {ex.Message}");
        }
    }

    private const string Crowded = "묻는 화면이 많아 이번 답을 미뤘다. 잠시 뒤에 다시 묻는다.";

    /// <summary>세계를 나눠 맡은 서버가 알려 준, 그 주민을 맡은 샤드. 그런 답이 아니면 null.</summary>
    private static int? ShardIn(string body)
    {
        try
        {
            using JsonDocument answer = JsonDocument.Parse(body);
            return answer.RootElement.ValueKind == JsonValueKind.Object
                && answer.RootElement.TryGetProperty("shard", out JsonElement shard) ? shard.GetInt32() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ProblemOf(HttpStatusCode status, string route, string body) => status switch
    {
        HttpStatusCode.NotFound when route.StartsWith("admin/", StringComparison.Ordinal) =>
            "이 서버는 시간을 맡기지 않았다. 게임서버가 붙었거나 `--dev-control` 없이 떴다.",
        HttpStatusCode.NotFound when route.StartsWith("world/residents/", StringComparison.Ordinal)
            && body.Contains("no such npc", StringComparison.Ordinal) => "이 NPC 는 지금 도는 세계에 없다. 일부만 뽑아 돌리는 중일 수 있다.",
        HttpStatusCode.NotFound when route.StartsWith("world/residents/", StringComparison.Ordinal) && ShardIn(body) is { } shard =>
            $"이 주민은 지금 샤드 {shard} 가 맡고 있다. 그 샤드의 서버에 물어야 한다.",
        HttpStatusCode.NotFound => "이 서버는 독립 세계를 돌리지 않는다. 재고와 값은 경제를 켠 세계에만 있다.",
        HttpStatusCode.ServiceUnavailable => Crowded,
        HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests => "서버가 거절했다 — `--token` 을 확인한다.",
        _ => $"서버가 {(int)status} 로 답했다: {(body.Length > 200 ? body[..200] : body)}",
    };
}
