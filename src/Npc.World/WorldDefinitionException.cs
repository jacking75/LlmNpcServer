using System.Collections.Immutable;

namespace Npc.World;

/// <summary>정의 한 줄의 문제. <paramref name="Pointer"/> 는 JSON Pointer 다.</summary>
public readonly record struct DefinitionProblem(string Pointer, string Message);

/// <summary>정의가 성립하지 않는다. 빠진 규칙은 기본값으로 메우지 않고 전부 모아 거절한다.</summary>
public sealed class WorldDefinitionException(ImmutableArray<DefinitionProblem> problems)
    : Exception("세계 정의를 읽지 못했다.\n" + string.Join('\n', problems.Select(p => $"  {p.Pointer}: {p.Message}")))
{
    /// <summary>찾은 문제 전부.</summary>
    public ImmutableArray<DefinitionProblem> Problems { get; } = problems;
}
