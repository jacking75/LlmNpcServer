using System.Collections.Immutable;

namespace Npc.World.Storage;

/// <summary>
/// 저널에서 다른 샤드로 보낸 기록을 꺼낸다. 보낼 것을 따로 저장하지 않는다 — 저널이 곧 보낼 함이고,
/// 상대가 어디까지 받았는지는 상대가 안다.
/// </summary>
public static class ShardMail
{
    /// <summary>
    /// 지금까지 보낸 기록 전부. 순번 순서다. 저장소를 연 뒤, 첫 묶음을 넘기기 전에 부른다.
    /// </summary>
    /// <param name="dir">세계 상태 폴더.</param>
    /// <param name="identity">세계의 신원.</param>
    public static ImmutableArray<WorldRecord> Sent(string dir, string identity)
    {
        var sent = ImmutableArray.CreateBuilder<WorldRecord>();
        long last = 0;

        foreach (string path in Directory.GetFiles(dir, "journal-*.wal").Order(StringComparer.Ordinal))
        {
            using JournalReader? journal = JournalReader.Open(path, identity);

            foreach (WorldRecord record in journal?.Records(after: last) ?? [])
            {
                if (record.Seq > last)
                {
                    last = record.Seq;

                    if (record.Kind == RecordKind.Sent)
                    {
                        sent.Add(record);
                    }
                }
            }
        }

        return sent.ToImmutable();
    }
}
