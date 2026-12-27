using System.Security.Cryptography;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>회차 폴더의 파일 이름. <c>docs/index.html#manual-design</c> §4.</summary>
public static class RunFiles
{
    /// <summary>회차 조건과 결과 해시.</summary>
    public const string Manifest = "run.json";

    /// <summary>이벤트와 명령 기록.</summary>
    public const string Link = "link.jsonl";

    /// <summary>결정 기록.</summary>
    public const string Decisions = "decisions.jsonl";

    /// <summary>요약 수치.</summary>
    public const string Summary = "summary.json";

    /// <summary>서버 출력.</summary>
    public const string Log = "server.log";

    /// <summary>쓴 시나리오의 사본. 원본을 고쳐도 이 회차가 무엇을 겪었는지 남는다.</summary>
    public const string Scenario = "scenario.jsonl";

    /// <summary>독립 세계의 보고서(<c>npc.world.report/1</c>). 규칙 파일이 있는 세계에만 있다.</summary>
    public const string Simulation = "simulation.json";

    /// <summary>독립 세계의 원장(<c>npc.world.ledger/1</c>). 서버가 보고서 이름에서 만든다.</summary>
    public const string Ledger = "simulation.ledger.jsonl";

    /// <summary>주민이 무엇을 왜 골랐는가(<c>npc.world.choices/1</c>).</summary>
    public const string Choices = "simulation.choices.jsonl";

    /// <summary>독립 세계의 역사(<c>npc.world.history/1</c>).</summary>
    public const string History = "simulation.history.jsonl";

    /// <summary>끝난 순간의 주민들. 관계와 기억이 여기에 있다(<c>npc.world.residents/1</c>).</summary>
    public const string Residents = "simulation.residents.jsonl";

    /// <summary>
    /// 이 회차가 쓴 마스터데이터의 사본(폴더). 세계를 고친 뒤에도 고치기 전의 회차를 읽고 견줄 수 있다.
    /// </summary>
    public const string Definitions = "definitions";

    /// <summary>파일 전부. 다시 쓸 때 지우는 것도 이것과 <see cref="Definitions"/> 뿐이다.</summary>
    public static readonly string[] All = [Manifest, Link, Decisions, Summary, Log, Scenario, Simulation, Ledger, Choices, History, Residents];
}

/// <summary>
/// 끝난 회차 하나를 읽은 것. 채점·비교·설명이 전부 이것만 본다 — 서버를 띄우지 않는다.
/// </summary>
public sealed class RunRecord
{
    private readonly Lazy<EconomyReport?> _economy;
    private readonly Lazy<EconomyLedger?> _ledger;
    private readonly Lazy<WorldChoices?> _choices;
    private readonly Lazy<WorldHistory?> _history;
    private readonly Lazy<WorldResidents?> _residents;

    private RunRecord(
        string folder, RunManifest manifest, LinkLog link, DecisionLog? decisions,
        MasterDataSet data, NpcNames names, ScenarioScript scenario)
    {
        Folder = folder;
        Manifest = manifest;
        Link = link;
        Decisions = decisions;
        Data = data;
        Names = names;
        Scenario = scenario;
        _economy = new(() => Optional(RunFiles.Simulation, EconomyReport.Read));
        _ledger = new(() => Optional(RunFiles.Ledger, EconomyLedger.Read));
        _choices = new(() => Optional(RunFiles.Choices, WorldChoices.Read));
        _history = new(() => Optional(RunFiles.History, WorldHistory.Read));
        _residents = new(() => Optional(RunFiles.Residents, WorldResidents.Read));
    }

    /// <summary>폴더.</summary>
    public string Folder { get; }

    /// <summary>폴더 이름. 보고서가 회차를 부르는 이름이다.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder));

    /// <summary>회차 조건.</summary>
    public RunManifest Manifest { get; }

    /// <summary>링크 기록.</summary>
    public LinkLog Link { get; }

    /// <summary>결정 기록. 없는 회차면 null.</summary>
    public DecisionLog? Decisions { get; }

    /// <summary>회차가 쓴 마스터데이터.</summary>
    public MasterDataSet Data { get; }

    /// <summary>NPC 이름.</summary>
    public NpcNames Names { get; }

    /// <summary>회차가 겪은 시나리오. 없으면 빈 것이다.</summary>
    public ScenarioScript Scenario { get; }

    /// <summary>독립 세계의 보고서. 경제 없이 돈 회차면 null.</summary>
    public EconomyReport? Economy => _economy.Value;

    /// <summary>독립 세계의 원장. 없는 회차면 null. 큰 회차는 뒤의 것만 있다.</summary>
    public EconomyLedger? Ledger => _ledger.Value;

    /// <summary>주민이 무엇을 왜 골랐는가. 없는 회차면 null.</summary>
    public WorldChoices? Choices => _choices.Value;

    /// <summary>독립 세계의 역사. 없는 회차면 null.</summary>
    public WorldHistory? History => _history.Value;

    /// <summary>끝난 순간의 주민들. 없는 회차면 null.</summary>
    public WorldResidents? Residents => _residents.Value;

    /// <summary>회차 폴더인가.</summary>
    public static bool IsRunFolder(string folder) => File.Exists(Path.Combine(folder, RunFiles.Manifest));

    /// <summary>폴더를 읽는다.</summary>
    /// <exception cref="WorldSpecException">회차 폴더가 아니거나 기록이 깨졌다.</exception>
    public static RunRecord Open(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        string full = Path.GetFullPath(folder);

        if (!IsRunFolder(full))
        {
            throw Broken($"{full} 에 {RunFiles.Manifest} 이 없다.");
        }

        try
        {
            RunManifest manifest = RunManifest.Read(Path.Combine(full, RunFiles.Manifest));
            string masterdata = Path.GetFullPath(Path.Combine(full, manifest.Masterdata));

            if (!Directory.Exists(masterdata))
            {
                throw Broken($"이 회차가 쓴 마스터데이터 폴더가 없다: {masterdata}");
            }

            // 하루치가 100MB 를 넘기도 한다. 서로 상관없는 읽기라 같이 시작한다.
            string decisions = Path.Combine(full, RunFiles.Decisions);
            Task<LinkLog> link = Task.Run(() => LinkLog.Read(Path.Combine(full, RunFiles.Link)));
            Task<DecisionLog?> decided = Task.Run(() => File.Exists(decisions) ? DecisionLog.Read(decisions) : null);
            MasterDataSet data = MasterDataLoader.Load(masterdata);

            // 번호의 뜻이 달라졌을 수 있다. 틀린 이름을 붙여 설명하느니 멈춘다.
            if (data.ContentHash != manifest.ContentHash)
            {
                throw Broken(
                    $"회차가 쓴 세계와 지금 있는 세계가 다르다. 회차의 콘텐츠 해시는 {manifest.ContentHash[..8]}, "
                    + $"지금은 {data.ContentHash[..8]} 다: {masterdata}");
            }

            string scenario = Path.Combine(full, RunFiles.Scenario);

            return new RunRecord(
                full,
                manifest,
                link.GetAwaiter().GetResult(),
                decided.GetAwaiter().GetResult(),
                data,
                new NpcNames(NpcInstanceTable.Load(Path.Combine(masterdata, "npc_instances.json"), data), data),
                ScenarioScript.Parse(File.Exists(scenario) ? File.ReadLines(scenario) : [], data));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            throw Broken($"{full}: {e.Message}");
        }
    }

    /// <summary>파일의 SHA-256. 소문자 16진수다.</summary>
    public static string HashOf(string path)
    {
        using FileStream file = File.OpenRead(path);

        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    /// <summary>
    /// 링크 기록이 회차가 끝났을 때의 것인가. 아니면 누가 고쳤거나 잘렸다.
    /// </summary>
    public bool IsIntact() => HashOf(Path.Combine(Folder, RunFiles.Link)) == Manifest.ResultHash;

    /// <summary>NPC 의 직업 id. 인스턴스 표에 없는 번호면 번호를 그대로 준다.</summary>
    public string ProfessionOf(int npc) =>
        Names.TryFind(npc.ToString(System.Globalization.CultureInfo.InvariantCulture), out NpcInstanceDef instance)
            ? Data.Archetypes[instance.Archetype].Id
            : npc.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>장소 이름. 0 이면 null.</summary>
    public string? PlaceOf(ushort poi) =>
        poi == 0 ? null : Data.Pois[new Contracts.PoiId(poi)].Id;

    private T? Optional<T>(string file, Func<string, T> read)
        where T : class => Path.Combine(Folder, file) is var path && File.Exists(path) ? read(path) : null;

    private static WorldSpecException Broken(string message)
    {
        var bag = new DiagnosticBag();
        bag.Error("W651", string.Empty, message);

        return new WorldSpecException(bag.Items);
    }
}
