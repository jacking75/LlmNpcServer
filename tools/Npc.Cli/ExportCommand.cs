using System.Collections.Immutable;
using Npc.Contracts;
using Npc.MasterData;
using Npc.MasterData.Authoring;

namespace Npc.Cli;

/// <summary>게임서버 연동 번들을 파일 또는 표준출력으로 내보낸다.</summary>
internal static class ExportCommand
{
    public static int Run(CliContext ctx)
    {
        ImmutableArray<string> positional = Program.Positional(ctx, "--npcs", "--zone", "--shard", "--out");
        if (positional.Length != 1 || positional[0] != "link-bundle")
        {
            ctx.Out.WriteLine("사용법: npc export link-bundle --npcs <N> [--zone a,b | --shard N] [--dynamic-roster] [--out <path>]");
            return Program.BadUsage;
        }

        string? countText = Program.Flag(ctx, "--npcs");
        if (!int.TryParse(countText, out int count) || count <= 0)
        {
            ctx.Out.WriteLine("--npcs 에 1 이상의 NPC 수를 넣는다.");
            return Program.BadUsage;
        }

        string? shardText = Program.Flag(ctx, "--shard");

        if (shardText is not null && !IsShard(shardText, out _))
        {
            ctx.Out.WriteLine("--shard 에 1 이상의 번호를 넣는다.");
            return Program.BadUsage;
        }

        string json = Create(
            ctx.Data, ctx.MasterData, count, Program.Flag(ctx, "--zone"), shardText, Program.HasFlag(ctx, "--dynamic-roster"));
        if (Program.Flag(ctx, "--out") is { } path)
        {
            File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
            ctx.Out.WriteLine($"번들: {Path.GetFullPath(path)}");
        }
        else
        {
            ctx.Out.Write(json);
        }

        return Program.Ok;
    }

    /// <summary>샤드 번호인가. 0 은 "샤드 없음" 이라 고를 수 없다.</summary>
    public static bool IsShard(string text, out ushort shard) => ushort.TryParse(text, out shard) && shard != 0;

    /// <summary>번들을 만든다. <c>npc world export-link</c> 도 이것을 부른다.</summary>
    /// <exception cref="ArgumentException">고른 존이나 샤드가 세계에 없다.</exception>
    public static string Create(
        MasterDataSet data, string masterdata, int count, string? zoneText, string? shardText, bool dynamicRoster,
        int? startHour = null)
    {
        NpcInstanceTable instances = NpcInstanceTable.Load(Path.Combine(masterdata, "npc_instances.json"), data);
        ZoneId[] zones = ZonesOf(data, masterdata, zoneText, shardText, out ushort shard);

        return LinkBundle.Create(data, instances, count, zones, shard, dynamicRoster, startHour);
    }

    /// <summary>맡을 존. 샤드를 주면 샤드 표가 정하고, 둘 다 비면 전부(빈 배열)다.</summary>
    /// <exception cref="ArgumentException">고른 존이나 샤드가 세계에 없다.</exception>
    public static ZoneId[] ZonesOf(
        MasterDataSet data, string masterdata, string? zoneText, string? shardText, out ushort shard)
    {
        ZoneId[] zones;
        shard = 0;

        if (shardText is not null)
        {
            if (!IsShard(shardText, out shard)) throw new ArgumentException("--shard 에 1 이상의 번호를 넣는다.");

            string root = Directory.GetParent(Path.GetFullPath(masterdata))!.FullName;
            string shardPath = Path.Combine(root, ShardTable.DefaultPath);
            ShardDef? def = ShardTable.Load(shardPath, data).TryGet(shard);
            if (def is null) throw new ArgumentException($"샤드 {shard}가 {shardPath}에 없다.");
            zones = [.. def.Value.Zones];
        }
        else if (zoneText is { Length: > 0 })
        {
            string[] ids = zoneText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            zones = new ZoneId[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                if (!data.Zones.TryGet(ids[i], out ZoneDef def))
                    throw new ArgumentException($"존 '{ids[i]}'이 없다.");
                zones[i] = def.Code;
            }
        }
        else
        {
            zones = [];
        }

        return zones;
    }
}
