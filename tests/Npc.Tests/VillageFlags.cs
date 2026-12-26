using Npc.Core;
using Npc.MasterData;

namespace Npc.Tests;

/// <summary>
/// 저장소 예제 마을의 플래그 표와, 그 마을이 정의한 플래그 (V2-114).
///
/// 세계 정의 플래그는 <see cref="WorldFlags"/> 의 멤버가 아니다 — 이름을 표에서 푼다.
/// 코어 플래그는 여기 두지 않는다.
/// </summary>
internal static class VillageFlags
{
    public static readonly WorldFlagTable Table = CoreVocabulary.LoadWorldFlags(TestPaths.MasterData);

    public static readonly WorldFlags HasFood = Of("HasFood");
    public static readonly WorldFlags HasWater = Of("HasWater");
    public static readonly WorldFlags HasTool = Of("HasTool");
    public static readonly WorldFlags HasProduct = Of("HasProduct");
    public static readonly WorldFlags HasCoin = Of("HasCoin");
    public static readonly WorldFlags IsHungry = Of("IsHungry");
    public static readonly WorldFlags IsSleeping = Of("IsSleeping");
    public static readonly WorldFlags ResourceDepleted = Of("ResourceDepleted");

    private static WorldFlags Of(string id) =>
        Table.TryParse(id, out WorldFlags flag)
            ? flag
            : throw new InvalidDataException($"masterdata/world_flags.json 에 '{id}' 가 없다.");
}
