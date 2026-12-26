using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Npc.Sdk;

namespace Npc.Tests.Sdk;

/// <summary>
/// SDK 의 공개 표면이 <c>PublicApi.txt</c> 와 같은가 (V2-206).
///
/// 표면은 게임 코드가 직접 부르는 계약이라, 바뀐 것을 사람이 보고 승인해야 한다. 어긋나면 새 표면을
/// <c>artifacts/PublicApi.actual.txt</c> 로 쓰고 실패한다. 의도한 변경이면 그것으로 바꿔 커밋한다.
/// </summary>
public sealed class PublicApiTests
{
    [Fact]
    public void PublicSurface_MatchesTheApprovedOne()
    {
        string approvedPath = TestPaths.At("tests", "Npc.Tests", "Sdk", "PublicApi.txt");
        string actual = Describe(typeof(NpcWorld).Assembly);
        string approved = File.Exists(approvedPath) ? File.ReadAllText(approvedPath).ReplaceLineEndings("\n") : string.Empty;

        if (approved != actual)
        {
            Directory.CreateDirectory(TestPaths.At("artifacts"));
            File.WriteAllText(TestPaths.At("artifacts", "PublicApi.actual.txt"), actual);
        }

        Assert.Equal(approved, actual);
    }

    /// <summary>
    /// 공개 표면이 내보내는 타입은 SDK 와 연동 계약의 것뿐이다.
    /// 런타임이나 마스터데이터의 타입이 새면 안쪽을 고칠 때마다 게임이 깨진다.
    /// </summary>
    [Fact]
    public void PublicSurface_ExposesOnlySdkAndContractTypes()
    {
        Assembly sdk = typeof(NpcWorld).Assembly;
        string[] allowed = ["Npc.Sdk", "Npc.Contracts"];

        IEnumerable<string> leaked = sdk.GetExportedTypes()
            .SelectMany(Members)
            .SelectMany(Mentioned)
            .SelectMany(Flatten)
            .Where(t => t.Assembly.GetName().Name!.StartsWith("Npc.", StringComparison.Ordinal))
            .Where(t => !allowed.Contains(t.Assembly.GetName().Name))
            .Select(t => t.FullName!)
            .Distinct();

        Assert.Empty(leaked);
    }

    private static string Describe(Assembly assembly)
    {
        var text = new StringBuilder();

        foreach (Type type in assembly.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            text.Append(Kind(type)).Append(' ').Append(type.FullName).Append('\n');

            IEnumerable<string> lines = type.IsEnum
                ? Enum.GetNames(type).Select(n => $"{n} = {Convert.ToInt64(Enum.Parse(type, n))}")
                : Members(type).Select(m => Line(m)).Order(StringComparer.Ordinal);

            foreach (string line in lines)
            {
                text.Append("  ").Append(line).Append('\n');
            }
        }

        return text.ToString();
    }

    private static string Kind(Type type) =>
        type.IsEnum ? "enum" : type.IsValueType ? "struct" : type.IsInterface ? "interface" : "class";

    /// <summary>쓰는 쪽이 부르는 멤버. 레코드가 저절로 만드는 것은 뺀다.</summary>
    private static IEnumerable<MemberInfo> Members(Type type) => type
        .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
        .Where(m => m is ConstructorInfo or PropertyInfo or EventInfo or FieldInfo
            || (m is MethodInfo { IsSpecialName: false } method
                && method.Name is not ("ToString" or "Equals" or "GetHashCode" or "Deconstruct" or "<Clone>$")))
        .Where(m => !type.IsEnum || m is FieldInfo { IsLiteral: true });

    private static string Line(MemberInfo member) => member switch
    {
        ConstructorInfo c => $"new({Parameters(c)})",
        MethodInfo m => $"{(m.IsStatic ? "static " : "")}{Name(m.ReturnType)} {m.Name}({Parameters(m)})",
        PropertyInfo p => $"{Name(p.PropertyType)} {p.Name} {{ {(p.CanRead ? "get; " : "")}{(p.SetMethod is { } set ? Setter(set) : "")}}}",
        FieldInfo f => $"{Name(f.FieldType)} {f.Name}",
        EventInfo e => $"event {Name(e.EventHandlerType!)} {e.Name}",
        _ => member.ToString()!,
    };

    private static string Setter(MethodInfo set) =>
        set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ? "init; " : "set; ";

    private static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(p =>
        (p.IsOut ? "out " : p.ParameterType.IsByRef ? "in " : string.Empty)
        + Name(p.ParameterType) + " " + p.Name + (p.HasDefaultValue ? " = default" : string.Empty)));

    private static string Name(Type type)
    {
        if (type.IsByRef)
        {
            return Name(type.GetElementType()!);
        }

        return type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>"
            : type.Name;
    }

    private static IEnumerable<Type> Mentioned(MemberInfo member) => member switch
    {
        ConstructorInfo c => c.GetParameters().Select(p => p.ParameterType),
        MethodInfo m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType),
        PropertyInfo p => [p.PropertyType],
        FieldInfo f => [f.FieldType],
        _ => [],
    };

    private static IEnumerable<Type> Flatten(Type type) =>
        type.HasElementType ? Flatten(type.GetElementType()!)
        : type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Append(type)
        : [type];
}
