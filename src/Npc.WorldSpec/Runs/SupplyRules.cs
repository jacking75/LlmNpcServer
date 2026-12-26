using System.Collections.Immutable;
using System.Text.Json;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>물건이 나는 곳.</summary>
/// <param name="Id">이름.</param>
/// <param name="Item">물건.</param>
/// <param name="Places">거두는 장소.</param>
public sealed record SupplySource(string Id, string Item, ImmutableArray<string> Places);

/// <summary>짐이 오가는 길.</summary>
/// <param name="Id">이름.</param>
/// <param name="From">보내는 계정.</param>
/// <param name="To">받는 계정.</param>
/// <param name="Item">물건.</param>
/// <param name="TravelMinutes">걸리는 게임 분.</param>
public sealed record SupplyRoute(string Id, string From, string To, string Item, int TravelMinutes);

/// <summary>
/// 규칙 파일(<c>npc.world.sim/1</c>)에서 물건이 어디서 나서 어디로 가는지만 읽은 것. 수량은 읽지 않는다 —
/// 규칙의 양은 기준 인구의 몫이라 회차의 인구에 맞춘 값은 세계만 안다.
/// </summary>
/// <param name="Sources">나는 곳.</param>
/// <param name="Recipes">재고를 따지는 레시피. 만드는 물건의 이름이다.</param>
/// <param name="Routes">길.</param>
public sealed record SupplyRules(
    ImmutableArray<SupplySource> Sources, ImmutableArray<string> Recipes, ImmutableArray<SupplyRoute> Routes)
{
    /// <summary>읽는다. 규칙이 옳은지는 세계를 여는 쪽이 본다.</summary>
    /// <param name="path">규칙 파일.</param>
    /// <exception cref="WorldSpecException">깨졌다.</exception>
    public static SupplyRules Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            File file = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllBytes(path), EconomyReport.Json)!;

            return new SupplyRules(file.Sources, file.Recipes ?? [], file.Routes ?? []);
        }
        catch (JsonException e)
        {
            throw EconomyReport.Broke(path, e.Message);
        }
    }

    private sealed record File(
        ImmutableArray<SupplySource> Sources, ImmutableArray<string>? Recipes = null, ImmutableArray<SupplyRoute>? Routes = null);
}
