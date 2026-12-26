using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Locking;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 이름을 전부 푼 세계. 여기까지 왔으면 참조·정원·상한이 맞는다. 폴백이 실제로 이어지는지만 남는다 —
/// 그것은 생성물을 읽은 v1 검증기가 본다.
/// </summary>
internal sealed record ResolvedWorld(
    WorldSource Source,
    WorldLock Lock,
    ImmutableArray<ResolvedItem> Items,
    ImmutableArray<ResolvedRecipe> Recipes,
    ImmutableArray<ResolvedProfession> Professions,
    ImmutableArray<string> BuiltinActions)
{
    public WorldSpecDocument Document => Source.Document;

    /// <summary>독립 세계의 규칙. 경제를 켜지 않았으면 null 이다.</summary>
    public JsonObject? Simulation { get; init; }
}

/// <summary>갈래와 상태가 정해진 아이템.</summary>
internal sealed record ResolvedItem(ItemSpec Spec, string Category, ImmutableArray<string> Grants, int Stack);

/// <summary>결과 아이템이 정해진 레시피. v1 은 레시피를 결과 아이템의 이름으로 부른다.</summary>
internal sealed record ResolvedRecipe(RecipeSpec Spec, string Output);

/// <summary>이름을 푼 직업.</summary>
/// <param name="Spec">선언.</param>
/// <param name="Actions">v1 액션 id. 적은 순서다.</param>
/// <param name="Recipes">만드는 것(결과 아이템 id).</param>
/// <param name="Homes">살 수 있는 집.</param>
/// <param name="Workplaces">일할 수 있는 곳. 일터가 없으면 빈 배열.</param>
/// <param name="Fallback">v1 로 푼 하루.</param>
internal sealed record ResolvedProfession(
    ProfessionSpec Spec,
    ImmutableArray<string> Actions,
    ImmutableArray<string> Recipes,
    ImmutableArray<PlaceSpec> Homes,
    ImmutableArray<PlaceSpec> Workplaces,
    ImmutableArray<ResolvedStep> Fallback);

/// <summary>v1 로 푼 폴백 한 단계.</summary>
internal sealed record ResolvedStep(string Action, JsonObject Args, int TimeoutSeconds);
