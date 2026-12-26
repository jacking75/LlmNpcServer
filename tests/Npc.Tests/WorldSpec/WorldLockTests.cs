using System.Collections.Immutable;
using System.Text;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>
/// V2-102 — 번호는 한 번 주면 움직이지 않는다. 움직이면 구워 둔 플랜과 저장된 상태가 다른 것을 가리킨다.
/// </summary>
public sealed class WorldLockTests
{
    private static readonly LockSpace s_space = new([22, 23, 45], 38);

    [Fact]
    public void AddingRemovingAndReturning_NeverMovesANumber()
    {
        WorldSpecDocument first = Village();
        WorldLock before = Assign(WorldLock.Empty("village", new PresetRef("village", 1)), first);

        // 가운데 직업·장소를 지우고, 맨 앞에 새것을 끼운다.
        WorldSpecDocument second = first with
        {
            Professions = [first.Professions[0] with { Id = "miner" }, .. first.Professions.RemoveAt(1)],
            Regions = first.Regions.SetItem(0, first.Regions[0] with { Places = first.Regions[0].Places.RemoveAt(2) }),
        };
        WorldLock middle = Assign(before, second);

        foreach (LockSection section in Enum.GetValues<LockSection>())
        {
            foreach ((string name, int code) in middle.Active(section).Where(p => before.Active(section).Any(b => b.Key == p.Key)))
            {
                Assert.Equal(before.CodeOf(section, name), code);
            }
        }

        string removed = first.Professions[1].Id;
        Assert.Equal(first.Professions.Length, middle.CodeOf(LockSection.Professions, "miner"));
        Assert.Equal(before.CodeOf(LockSection.Professions, removed), middle.Retired(LockSection.Professions).Single(p => p.Key == removed).Value);

        // 지운 이름이 돌아오면 자기 번호를 되찾는다.
        WorldLock after = Assign(middle, first);
        Assert.Equal(before.Active(LockSection.Professions), after.Active(LockSection.Professions));
        Assert.Equal("miner", Assert.Single(after.Retired(LockSection.Professions)).Key);
    }

    [Fact]
    public void Render_RoundTripsAndIsStable()
    {
        WorldLock assigned = Assign(WorldLock.Empty("village", new PresetRef("village", 1)), Village());
        string text = assigned.Render();

        Assert.Equal(text, WorldLock.Parse(text).Render());
        Assert.Equal(text, Assign(WorldLock.Parse(text), Village()).Render());
    }

    /// <summary>직업은 0, 나머지는 1 부터다. 상태는 예약 구간, 행동은 내장 행동 뒤에서 받는다.</summary>
    [Fact]
    public void FirstNumbers_FollowTheV1Layout()
    {
        WorldSpecDocument document = Village() with
        {
            States = [new StateSpec { Id = "HasOrder" }, new StateSpec { Id = "HasMap" }],
            Actions = [new ActionSpec { Id = "take_order" }],
        };
        WorldLock assigned = Assign(WorldLock.Empty("village", new PresetRef("village", 1)), document);

        Assert.Equal(0, assigned.CodeOf(LockSection.Professions, document.Professions[0].Id));
        Assert.Equal(1, assigned.CodeOf(LockSection.Places, document.Regions[0].Places[0].Id));
        Assert.Equal(1, assigned.CodeOf(LockSection.Items, document.Items[0].Id));
        Assert.Equal(23, assigned.CodeOf(LockSection.States, "HasMap"));
        Assert.Equal(38, assigned.CodeOf(LockSection.Actions, "take_order"));
    }

    /// <summary>지운 상태의 bit 도 돌려받지 못한다. 자리가 다 차면 실패한다.</summary>
    [Fact]
    public void States_RunOutInsteadOfReusingBits()
    {
        WorldLock worldLock = WorldLock.Empty("village", new PresetRef("village", 1));

        foreach (string name in new[] { "A", "B", "C" })
        {
            worldLock = Assign(worldLock, Village() with { States = [new StateSpec { Id = name }] });
        }

        var bag = new DiagnosticBag();
        worldLock.Assign(Village() with { States = [new StateSpec { Id = "D" }] }, s_space, bag);

        Assert.Contains(bag.Items, d => d is { Code: "W303", Pointer: "/states/0" });
    }

    [Theory]
    [InlineData("""{ "lockVersion": 1 }""")]
    [InlineData("""{ "lockVersion": 9, "worldId": "w", "preset": { "id": "village", "version": 1 } }""")]
    [InlineData("""{ "lockVersion": 1, "worldId": "w", "preset": { "id": "village", "version": 1 }, "items": { "a": 1 }, "tombstones": { "items": { "b": 1 } } }""")]
    public void BrokenLock_IsRefused(string json) => Assert.Equal(
        "W110", Assert.Single(Assert.Throws<WorldSpecException>(() => WorldLock.Parse(json)).Diagnostics).Code);

    /// <summary>
    /// 이름 바꾸기는 그 이름을 가리키는 자리만 고치고 번호와 나머지 글자를 그대로 둔다.
    /// 고친 뒤의 선언을 다시 배정해도 잠금이 같아야 "삭제 + 추가" 로 읽히지 않은 것이다.
    /// </summary>
    [Theory]
    [InlineData(LockSection.Items, "bread", "loaf")]
    [InlineData(LockSection.Professions, "merchant", "trader")]
    [InlineData(LockSection.Places, "smithy", "forge")]
    [InlineData(LockSection.Regions, "farmland", "fields")]
    public void Rename_KeepsTheNumberAndEveryOtherByte(LockSection section, string from, string to)
    {
        string text = WorldPresets.Read(WorldPresets.Default)!;
        WorldLock before = Assign(WorldLock.Empty("village", new PresetRef("village", 1)), Village());

        RenameResult result = WorldRename.Apply(Encoding.UTF8.GetBytes(text), before, section, from, to);
        string renamed = Encoding.UTF8.GetString(result.Spec);

        Assert.Equal(before.CodeOf(section, from), result.Lock.CodeOf(section, to));
        Assert.Equal(result.Lock.Render(), Assign(result.Lock, Read(renamed)).Render());

        // 되돌리면 처음 글자가 나온다 — 바꾼 자리 말고는 손대지 않았다.
        Assert.Equal(text, Encoding.UTF8.GetString(WorldRename.Apply(result.Spec, result.Lock, section, to, from).Spec));
        Assert.NotEmpty(result.Places);
    }

    [Fact]
    public void Rename_RefusesANameThatAlreadyHasANumber()
    {
        WorldSpecDocument village = Village();
        WorldLock worldLock = Assign(
            Assign(WorldLock.Empty("village", new PresetRef("village", 1)), village),
            village with { Items = village.Items.RemoveAt(0) });
        byte[] spec = Encoding.UTF8.GetBytes(WorldPresets.Read(WorldPresets.Default)!);

        Assert.Throws<WorldSpecException>(() => WorldRename.Apply(spec, worldLock, LockSection.Items, "bread", "wheat"));
        Assert.Throws<WorldSpecException>(() => WorldRename.Apply(spec, worldLock, LockSection.Items, "bread", village.Items[0].Id));
        Assert.Throws<WorldSpecException>(() => WorldRename.Apply(spec, worldLock, LockSection.Items, "no_such", "anything"));
    }

    private static WorldLock Assign(WorldLock worldLock, WorldSpecDocument document)
    {
        var bag = new DiagnosticBag();
        WorldLock result = worldLock.Assign(document, s_space, bag);
        Assert.False(bag.HasErrors, string.Join('\n', bag.Items.Select(d => d.Message)));

        return result;
    }

    private static WorldSpecDocument Village() => Read(WorldPresets.Read(WorldPresets.Default)!);

    private static WorldSpecDocument Read(string text)
    {
        var bag = new DiagnosticBag();
        WorldSource? source = WorldSpecReader.Parse(Encoding.UTF8.GetBytes(text), bag);
        Assert.True(source is not null, string.Join('\n', bag.Items.Select(d => $"{d.Code} {d.Pointer} {d.Message}")));

        return source!.Document;
    }
}
