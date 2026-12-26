using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Npc.Host.World;

/// <summary>
/// 끝난 회차의 세계를 줄로 적은 파일들. 보고서 옆에 쓴다. 한 줄이 살아 있는 서버의 읽기 질의가 주는 한 줄과 같다 —
/// 서버가 끝난 뒤에도 누가 무엇을 왜 골랐고 누구와 가까워졌는지 읽게 하려는 것이다.
/// </summary>
internal static class WorldRunFiles
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>쓴다. 대역이 멈춘 뒤에 부른다.</summary>
    /// <param name="report">보고서 경로. 이름은 여기서 만든다. <c>simulation.json</c> → <c>simulation.ledger.jsonl</c>.</param>
    /// <param name="world">세계.</param>
    /// <param name="npcs">주민의 NPC id. 나눠 맡은 세계에서 다른 샤드가 맡은 주민은 적지 않는다.</param>
    public static void Write(string report, StandaloneWorld world, IEnumerable<int> npcs)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(npcs);

        LedgerPage ledger = world.Ledger(0, 1, npc: null, kind: null);
        HistoryPage history = world.History(0, 1, kind: null);

        Lines(report, "ledger", new { schema = "npc.world.ledger/1", ledger.Oldest, ledger.Last }, Pages(
            after => world.Ledger(after, StandaloneWorld.MaxPage, npc: null, kind: null), p => p.Next, p => p.Entries));
        Lines(report, "choices", new { schema = "npc.world.choices/1", ledger.Oldest, ledger.Last }, Pages(
            after => world.Decisions(after, StandaloneWorld.MaxPage, npc: null), p => p.Next, p => p.Decisions, ledger.Last));
        Lines(report, "history", new { schema = "npc.world.history/1", history.Oldest, history.Count, history.Hash }, Pages(
            after => world.History(after, StandaloneWorld.MaxPage, kind: null), p => p.Next, p => p.Entries));
        Lines(report, "residents", new { schema = "npc.world.residents/1" }, npcs.Select(world.IndexOf).Where(i => i >= 0 && world.State.Owns(i)).Select(world.Resident));
    }

    /// <summary>끝까지 넘긴다. 거르는 질의는 빈 쪽이 나와도 끝이 아니므로 <paramref name="last"/> 까지 간다.</summary>
    private static IEnumerable<TRow> Pages<TPage, TRow>(
        Func<long, TPage> read, Func<TPage, long> next, Func<TPage, IReadOnlyList<TRow>> rows, long last = 0)
    {
        long after = 0;

        while (true)
        {
            TPage page = read(after);
            IReadOnlyList<TRow> found = rows(page);

            if (found.Count == 0 && after >= last)
            {
                yield break;
            }

            foreach (TRow row in found)
            {
                yield return row;
            }

            after = next(page);
        }
    }

    private static void Lines<T>(string report, string name, object head, IEnumerable<T> rows)
    {
        using var file = new StreamWriter(
            Path.ChangeExtension(report, $".{name}.jsonl"), append: false, new UTF8Encoding(false))
        { NewLine = "\n" };

        file.WriteLine(JsonSerializer.Serialize(head, s_json));

        foreach (T row in rows)
        {
            file.WriteLine(JsonSerializer.Serialize(row, s_json));
        }
    }
}
