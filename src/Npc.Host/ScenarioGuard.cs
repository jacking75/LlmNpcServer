using System.Text.Json;

namespace Npc.Host;

/// <summary>
/// 시나리오가 이 실행에 맞는가. 기동 전에 본다.
///
/// <c>sim</c> 줄은 우리 쪽 게임서버 대역에게 거는 조건이다. 실제 게임서버에 붙인 회차에서는
/// 걸 상대가 없어 <b>아무 일도 일어나지 않고 조용히 지나간다</b> — 그래서 경고가 아니라 거절이다.
/// <c>world</c> 줄은 독립 세계(<c>--world</c>)에게 하는 지시라 그것 없이는 받을 상대가 없다.
/// </summary>
internal static class ScenarioGuard
{
    /// <summary>본다. 형식 검사는 <c>ScenarioScript</c> 가 하고 여기서는 조합만 본다.</summary>
    /// <param name="options">경로가 풀린 설정.</param>
    /// <param name="warning">계속 가도 되지만 알려야 할 것.</param>
    /// <param name="error">멈춰야 하는 이유.</param>
    public static bool TryCheck(HostOptions options, out string? warning, out string? error)
    {
        ArgumentNullException.ThrowIfNull(options);

        warning = null;
        error = null;

        if (options.Scenario is not { } path)
        {
            return true;
        }

        // 재생은 기록된 이벤트를 다시 흘리는 것이라 조건의 결과가 이미 그 안에 있다.
        bool hasSim = options.Link is LinkKind.Loopback or LinkKind.Replay
            || (options.Link == LinkKind.Record && !options.UsesGameServer);

        int number = 0;

        foreach (string line in File.ReadLines(path))
        {
            number++;
            string text = line.Trim();

            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            JsonElement root;

            try
            {
                root = JsonElement.Parse(text);
            }
            catch (JsonException)
            {
                return true;   // 형식 오류는 파서가 줄 번호와 함께 말한다
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            if (!hasSim && root.TryGetProperty("sim", out _))
            {
                error = $"시나리오 {number}번째 줄의 sim 은 내장 게임 대역에게만 걸 수 있다. "
                    + $"--link {options.Link.ToString().ToLowerInvariant()} 에서는 그 조건을 게임서버가 만들어야 한다: {path}";
                return false;
            }

            if (options.World is null && options.Link != LinkKind.Replay && root.TryGetProperty("world", out _))
            {
                error = $"시나리오 {number}번째 줄의 world 는 독립 세계에게 하는 지시다. "
                    + $"--world <정의 파일> 을 주거나 그 줄을 뺀다: {path}";
                return false;
            }

            if (root.TryGetProperty("time_scale", out JsonElement scale)
                && scale.ValueKind == JsonValueKind.Number
                && scale.TryGetInt32(out int expected)
                && expected != options.TimeScale)
            {
                warning = $"warn: 시나리오의 틱은 배속 {expected} 기준인데 --time-scale 은 {options.TimeScale} 이다. "
                    + "사건이 다른 게임 시각에 일어난다.";
            }
        }

        return true;
    }
}
