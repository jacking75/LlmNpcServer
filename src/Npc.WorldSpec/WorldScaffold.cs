using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec;

/// <summary>새 세계 폴더를 만든다.</summary>
public static partial class WorldScaffold
{
    /// <summary>
    /// 세계를 돌리며 생기는 것과 다시 만들 수 있는 것을 뺀다. 사람이 고친 플랜(<c>pinned</c>)은 생성물 폴더에
    /// 있지만 다시 만들 수 없으므로 남긴다.
    /// </summary>
    private const string GitIgnore = """
        # 세계를 돌리며 생기는 것
        /state/
        /reports/

        # 생성물. `npc world build` 가 다시 만든다. 사람이 고친 플랜(pinned)은 커밋한다
        /.npc/backup/
        /.npc/generated/manifest.json
        /.npc/generated/masterdata/
        /.npc/generated/world.sim.json
        /.npc/generated/planstore/*
        !/.npc/generated/planstore/pinned/

        """;

    /// <summary>preset 을 폴더에 푼다. 파일이 이미 있는 폴더에는 쓰지 않는다.</summary>
    /// <param name="directory">만들 폴더.</param>
    /// <param name="preset">preset 이름.</param>
    /// <param name="worldId">세계 id. null 이면 폴더 이름에서 만든다.</param>
    /// <param name="bag">실패 이유.</param>
    /// <returns>쓴 파일. 실패하면 null.</returns>
    public static ImmutableArray<string>? Create(string directory, string preset, string? worldId, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(bag);

        if (WorldPresets.Read(preset) is not { } spec)
        {
            bag.Error("W605", string.Empty, $"preset '{preset}' 가 없다. 있는 것: {string.Join(" · ", WorldPresets.Names)}");
            return null;
        }

        string root = Path.GetFullPath(directory);

        if (!CanCreate(root, bag))
        {
            return null;
        }

        string id = worldId ?? IdOf(root);

        // 첫 "id" 가 world.id 다. 줄 나눔을 지키려고 글자로 바꾸고, 다시 읽어 확인한다.
        spec = FirstId().Replace(spec, $"\"id\": {JsonSerializer.Serialize(id)}", 1);

        if (WorldSpecReader.Parse(Encoding.UTF8.GetBytes(spec), bag) is not { } source)
        {
            return null;
        }

        if (source.Document.World.Id != id)
        {
            throw new InvalidOperationException("preset 에서 world.id 를 찾지 못했다.");
        }

        (string Name, string Text)[] files =
        [
            (WorldFolder.SpecFile, spec),
            (WorldFolder.SchemaFile, WorldSpecReader.RenderSchema()),
            (".gitignore", GitIgnore.ReplaceLineEndings("\n")),
            .. WorldPresets.ScenariosOf(preset).Select(s => ($"{WorldFolder.Scenarios}/{s.Name}", s.Text)),
        ];

        Directory.CreateDirectory(root);

        foreach ((string name, string text) in files)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        return [.. files.Select(f => f.Name)];
    }

    /// <summary>새 세계를 둘 수 있는 자리인가. 이미 있는 파일을 덮거나 섞지 않는다.</summary>
    internal static bool CanCreate(string root, DiagnosticBag bag)
    {
        if (!File.Exists(root)
            && (!Directory.Exists(root) || Directory.EnumerateFileSystemEntries(root).All(e => Path.GetFileName(e) == ".git")))
        {
            return true;
        }

        bag.Error("W605", string.Empty, $"이미 파일이 있는 곳이다: {root}");
        return false;
    }

    /// <summary>폴더 이름을 세계 id 로. <c>MyVillage</c> → <c>my-village</c>.</summary>
    internal static string IdOf(string root)
    {
        string words = WordBreak().Replace(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), "$1-$2").ToLowerInvariant();
        string id = NotIdentifier().Replace(words, "-").Trim('-');

        return id.Length == 0 || !char.IsAsciiLetter(id[0]) ? $"world-{id}".TrimEnd('-') : id;
    }

    [GeneratedRegex("\"id\"\\s*:\\s*\"[^\"]*\"")]
    private static partial Regex FirstId();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex WordBreak();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotIdentifier();
}
