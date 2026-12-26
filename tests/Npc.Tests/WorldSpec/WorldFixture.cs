using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>preset 을 임시 폴더에 두고 고쳐 쓴다. 고르지 않으면 village 다. 끝나면 지운다.</summary>
internal sealed class WorldFixture : IDisposable
{
    public WorldFixture(string preset = WorldPresets.Default) => Write(WorldPresets.Read(preset)!);

    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("npc-worldspec-").FullName;

    public string Generated => WorldBuilder.GeneratedOf(Directory);

    public string SpecPath => Path.Combine(Directory, WorldFolder.SpecFile);

    /// <summary>선언을 고친다.</summary>
    public WorldFixture Edit(Action<JsonNode> edit)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(SpecPath))!;
        edit(root);
        Write(root.ToJsonString(WorldEnvelope.Json));
        return this;
    }

    /// <summary>빌드한다. 성공해야 한다.</summary>
    public WorldBuild Build()
    {
        var bag = new DiagnosticBag();
        WorldBuild? build = WorldBuilder.Build(Directory, bag);

        Assert.True(build is not null, string.Join('\n', bag.Items.Select(d => WorldEnvelope.ToText(d, WorldFolder.SpecFile))));
        return build;
    }

    /// <summary>컴파일한다. 성공해야 한다.</summary>
    public CompiledWorld Compile()
    {
        var bag = new DiagnosticBag();
        CompiledWorld? world = WorldCompiler.Compile(Directory, bag);

        Assert.True(world is not null, string.Join('\n', bag.Items.Select(d => WorldEnvelope.ToText(d, WorldFolder.SpecFile))));
        return world;
    }

    /// <summary>실패해야 하는 선언의 진단.</summary>
    public IReadOnlyList<WorldDiagnostic> Fail()
    {
        var bag = new DiagnosticBag();

        Assert.Null(WorldCompiler.Compile(Directory, bag));
        Assert.True(bag.HasErrors);
        return bag.Items;
    }

    public Dictionary<string, string> Snapshot() => System.IO.Directory
        .EnumerateFiles(Directory, "*", SearchOption.AllDirectories)
        .ToDictionary(p => Path.GetRelativePath(Directory, p), p => Convert.ToHexString(File.ReadAllBytes(p)), StringComparer.Ordinal);

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    private void Write(string json) => File.WriteAllText(SpecPath, json);
}

/// <summary>JSON 을 짧게 고치는 손잡이.</summary>
internal static class WorldEdits
{
    /// <summary><c>professions/1/workplace</c> 처럼 짚는다.</summary>
    public static JsonNode At(this JsonNode root, string path)
    {
        JsonNode node = root;

        foreach (string part in path.Split('/'))
        {
            node = (int.TryParse(part, out int index) ? node[index] : node[part])
                ?? throw new InvalidOperationException($"{path} 가 없다.");
        }

        return node;
    }

    /// <summary>항목을 지운다.</summary>
    public static void Remove(this JsonNode root, string path)
    {
        int slash = path.LastIndexOf('/');
        JsonObject parent = (slash < 0 ? root : root.At(path[..slash])).AsObject();
        Assert.True(parent.Remove(path[(slash + 1)..]), $"{path} 가 없다.");
    }

    /// <summary>값을 바꾸거나 더한다. 값은 JSON 으로 적는다.</summary>
    public static void Set(this JsonNode root, string path, string json)
    {
        int slash = path.LastIndexOf('/');
        JsonNode parent = slash < 0 ? root : root.At(path[..slash]);
        string last = path[(slash + 1)..];
        JsonNode? value = JsonNode.Parse(json);

        if (parent is not JsonArray array)
        {
            parent[last] = value;
        }
        else if (last == "+")
        {
            array.Add(value);
        }
        else
        {
            array[int.Parse(last, System.Globalization.CultureInfo.InvariantCulture)] = value;
        }
    }
}
