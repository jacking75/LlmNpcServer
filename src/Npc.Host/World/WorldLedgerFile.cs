using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Npc.Host.World;

/// <summary>
/// 끝난 회차의 원장(<c>npc.world.ledger/1</c>). 보고서 옆에 쓴다. 한 줄이 <c>/world/ledger</c> 의 한 줄과 같다 —
/// 서버가 끝난 뒤에도 누가 무엇을 견주다 왜 못 샀는지 읽게 하려는 것이다.
/// </summary>
internal static class WorldLedgerFile
{
    /// <summary>파일 형식 이름.</summary>
    public const string Schema = "npc.world.ledger/1";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>보고서 경로에서 원장 경로를 만든다. <c>simulation.json</c> → <c>simulation.ledger.jsonl</c>.</summary>
    public static string PathFor(string report) => Path.ChangeExtension(report, ".ledger.jsonl");

    /// <summary>쓴다. 대역이 멈춘 뒤에 부른다.</summary>
    /// <param name="path">파일.</param>
    /// <param name="world">세계.</param>
    public static void Write(string path, StandaloneWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

        using var file = new StreamWriter(path, append: false, new UTF8Encoding(false)) { NewLine = "\n" };
        LedgerPage page = world.Ledger(0, StandaloneWorld.MaxPage, npc: null, kind: null);
        file.WriteLine(JsonSerializer.Serialize(new { schema = Schema, page.Oldest, page.Last }, s_json));

        while (page.Entries.Count > 0)
        {
            foreach (LedgerEntryView entry in page.Entries)
            {
                file.WriteLine(JsonSerializer.Serialize(entry, s_json));
            }

            page = world.Ledger(page.Next, StandaloneWorld.MaxPage, npc: null, kind: null);
        }
    }
}
