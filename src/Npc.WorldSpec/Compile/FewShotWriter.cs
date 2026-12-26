using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using Npc.Core;
using Npc.Core.Plan;
using Npc.MasterData;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 프롬프트의 예시. preset 의 예시에는 이 세계에 없는 직업과 아이템이 나와서, 그대로 실으면 모델에게 반려될 플랜을
/// 가르친다. 그래서 이 세계의 폴백으로 만든다 — 폴백은 방금 검증기 1~3단을 지났다.
///
/// 전부 평온한 아침의 하루다. 형식과 어휘는 가르치지만 상황에 따라 달라지는 법은 가르치지 못한다.
/// </summary>
internal static class FewShotWriter
{
    /// <summary>싣는 예시의 수. 직업이 이보다 많으면 번호가 앞선 것만 싣는다.</summary>
    private const int Max = 6;

    /// <summary>예시 파일. 이름은 마스터데이터 폴더 기준이다.</summary>
    /// <param name="world">세계.</param>
    /// <param name="fallbacks"><c>fallback_plans.json</c> 의 내용.</param>
    /// <param name="data">어휘. 폴백 없이 읽은 것이면 된다.</param>
    public static IEnumerable<(string Name, string Text)> Render(ResolvedWorld world, string fallbacks, MasterDataSet data)
    {
        PlanTable plans = PlanTable.Parse(fallbacks, data);
        HashSet<string> active = [.. world.Professions.Select(p => p.Spec.Id)];
        int index = 0;

        foreach (ArchetypeDef profession in data.Archetypes.Archetypes.Where(a => active.Contains(a.Id)).Take(Max))
        {
            index++;

            yield return (
                string.Create(CultureInfo.InvariantCulture, $"prompt/fewshot/{index:00}_{profession.Id}.json"),
                MasterDataWriter.Text(new JsonObject
                {
                    ["request"] = Request(profession, data),
                    ["plan"] = JsonNode.Parse(plans.For(profession.Code)!.SourceJson),
                }));
        }
    }

    /// <summary>
    /// 서버가 실제로 보내는 요청과 같은 모양이다. 만드는 곳은 <c>Npc.Llm</c> 의 <c>PlanRequestSuffix</c> 인데
    /// 여기서 참조할 수 없어 한 벌 더 적는다. 어긋나면 <c>CustomActionTests</c> 가 실패한다.
    /// </summary>
    private static JsonObject Request(ArchetypeDef profession, MasterDataSet data)
    {
        var bucket = new BucketKey(profession.Code, TimeOfDay.Morning, RegionState.Peace, Climate.Fair);
        WorldFlags flags = data.InitialFlags(bucket);

        return new JsonObject
        {
            ["archetype"] = profession.Id,
            ["allowed_actions"] = MasterDataWriter.Names(profession.AllowedActions.Select(data.ActionName)),
            ["time_of_day"] = bucket.T.ToString(),
            ["region_state"] = bucket.R.ToString(),
            ["climate"] = bucket.C.ToString(),
            ["flags"] = MasterDataWriter.Names(data.Flags.Names.Where((_, i) => (flags & data.Flags.Values[i]) != 0)),
            ["traits"] = new JsonObject
            {
                ["diligence"] = profession.Traits.Diligence,
                ["sociability"] = profession.Traits.Sociability,
                ["courage"] = profession.Traits.Courage,
                ["greed"] = profession.Traits.Greed,
            },
            ["goals"] = MasterDataWriter.Names(profession.DefaultGoals),
        };
    }
}
