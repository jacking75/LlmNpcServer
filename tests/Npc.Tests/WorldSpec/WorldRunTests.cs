using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npc.Contracts;
using Npc.Gateway;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Tests.WorldSpec;

/// <summary>
/// 실제 <c>npc-server</c> 프로세스로 돌린 회차 셋. 같은 조건의 평범한 하루 두 번과 시장이 닫힌 하루다.
/// 회차 하나가 2초쯤이라 여기서 한 번만 돌리고 나머지 시험은 기록을 읽는다.
/// </summary>
public sealed class WorldRunFixture : IAsyncLifetime
{
    /// <summary>임시 폴더.</summary>
    public string Root { get; } = Directory.CreateTempSubdirectory("npc-world-run-").FullName;

    /// <summary>원본 세계. 마스터데이터와 상태가 같이 있다.</summary>
    public string World => Path.Combine(Root, "world");

    public RunTarget Target { get; private set; } = null!;

    public ServerLocation Server { get; private set; } = null!;

    public string HashBefore { get; private set; } = "";

    public string HashAfter { get; private set; } = "";

    public RunRecord Normal { get; private set; } = null!;

    public RunRecord NormalAgain { get; private set; } = null!;

    public RunRecord Closed { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Copy(TestPaths.At("samples", "worlds", "minimal"), Path.Combine(World, "masterdata"));
        Directory.CreateDirectory(Path.Combine(World, "planstore", "plans"));

        // 실패하면 처음으로 되돌아가는 플랜. 구운 플랜은 다 이렇고, 시장이 닫히면 같은 이동에 계속 막힌다.
        string pinned = Path.Combine(World, "planstore", "pinned", "villager@Morning.Peace.Fair.json");
        Directory.CreateDirectory(Path.GetDirectoryName(pinned)!);
        File.WriteAllText(pinned, """
            { "schema": 1, "bucket": "villager@Morning.Peace.Fair", "archetype": "villager", "version": 1, "origin": "Pinned",
              "plan": { "schema": 1, "goal": "market_morning", "loop": true, "on_step_fail": "fallback", "steps": [
                { "action": "MoveTo", "args": { "poi": "$market" }, "timeout_s": 600 },
                { "action": "Gossip", "args": { "npc": "nearest:farmer", "topic": "rumor" }, "timeout_s": 600 },
                { "action": "Wander", "args": { "duration_s": 600 }, "timeout_s": 1200 },
                { "action": "MoveTo", "args": { "poi": "$home" }, "timeout_s": 600 },
                { "action": "Sleep", "args": { "until_time": "Morning" }, "timeout_s": 7200 } ] } }
            """);
        Directory.CreateDirectory(Path.Combine(World, "state"));
        File.WriteAllText(Path.Combine(World, "state", "snapshot.bin"), "운영 상태");

        Server = ServerLocator.Find(null, null, AppContext.BaseDirectory);
        Target = RunTarget.Open(Path.Combine(World, "masterdata"));
        HashBefore = HashOf(World);
        Normal = await RunAsync("normal-day", "normal");
        NormalAgain = await RunAsync("normal-day", "again");
        Closed = await RunAsync("market-closed", "closed");
        HashAfter = HashOf(World);
    }

    public Task DisposeAsync()
    {
        Directory.Delete(Root, recursive: true);
        return Task.CompletedTask;
    }

    /// <summary>회차 폴더의 사본. 고쳐도 다른 시험에 새지 않는다.</summary>
    public string CopyOf(RunRecord run, string name)
    {
        string copy = Path.Combine(Root, name);
        Copy(run.Folder, copy);

        return copy;
    }

    private Task<RunRecord> RunAsync(string scenario, string output) => WorldRunner.RunAsync(
        new RunRequest
        {
            Target = Target,
            Output = Path.Combine(Root, output),
            Server = Server,
            Scenario = ScenarioFile.Load(scenario, World, MasterDataLoader.Load(Target.Masterdata)),
            Npcs = 60,
        },
        CancellationToken.None);

    private static string HashOf(string folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder, file)));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Copy(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}

/// <summary>회차를 여러 시험이 나눠 읽는다. 클래스마다 다시 돌리지 않는다.</summary>
[CollectionDefinition(Name)]
public sealed class WorldRunCollection : ICollectionFixture<WorldRunFixture>
{
    /// <summary>모음의 이름.</summary>
    public const string Name = "world-run";
}

/// <summary>격리 회차 · 채점 · 재생.</summary>
[Collection(WorldRunCollection.Name)]
public sealed class WorldRunTests(WorldRunFixture fixture)
{
    /// <summary>미리 보기가 원본 세계·플랜 스토어·운영 상태를 한 바이트도 고치지 않는다.</summary>
    [Fact]
    public void Run_LeavesTheWorldUntouched() => Assert.Equal(fixture.HashBefore, fixture.HashAfter);

    /// <summary>
    /// 같은 시드로 두 번 돌리면 기록이 같다. 조건을 바꾸면 달라져야 한다 —
    /// 늘 같은 값이 나오는 해시라면 앞의 단언은 아무것도 지키지 않는다.
    /// </summary>
    [Fact]
    public void Run_SameSeedGivesSameResult()
    {
        Assert.Equal(fixture.Normal.Manifest.ResultHash, fixture.NormalAgain.Manifest.ResultHash);
        Assert.NotEqual(fixture.Normal.Manifest.ResultHash, fixture.Closed.Manifest.ResultHash);
        Assert.Equal(0, fixture.Normal.Manifest.LlmCalls);
    }

    /// <summary>
    /// 서버 로그의 한글이 깨지지 않는다. 한국어 Windows 의 파이프는 cp949 라, 깨지면 회차가 실패했을 때
    /// 사람이 읽을 이유가 남지 않는다.
    /// </summary>
    [Fact]
    public void Run_LogIsReadable()
    {
        string log = File.ReadAllText(Path.Combine(fixture.Normal.Folder, RunFiles.Log));

        Assert.Contains(log, c => c is >= '가' and <= '힣');
        Assert.DoesNotContain('\uFFFD', log);
    }

    /// <summary>회차 폴더가 아닌 곳은 비우지 않는다.</summary>
    [Fact]
    public async Task Run_RefusesFolderWithOtherFiles()
    {
        string folder = Path.Combine(fixture.Root, "mine");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "내 메모");

        WorldSpecException error = await Assert.ThrowsAsync<WorldSpecException>(() => WorldRunner.RunAsync(
            new RunRequest { Target = fixture.Target, Output = folder, Server = fixture.Server },
            CancellationToken.None));

        Assert.Equal("W653", Assert.Single(error.Diagnostics).Code);
        Assert.Equal("내 메모", File.ReadAllText(Path.Combine(folder, "notes.txt")));
    }

    /// <summary>
    /// 그만둔 회차는 회차로 남지 않는다. 서버는 취소돼도 드레인하고 0 으로 끝나므로, 한때 돌다 만 하루가
    /// 온전한 하루처럼 목록에 올라왔다.
    /// </summary>
    [Fact]
    public async Task Run_CancelledLeavesNoRun()
    {
        string folder = Path.Combine(fixture.Root, "cancelled");
        using var stop = new CancellationTokenSource();

        WorldSpecException error = await Assert.ThrowsAsync<WorldSpecException>(() => WorldRunner.RunAsync(
            new RunRequest
            {
                Target = fixture.Target,
                Output = folder,
                Server = fixture.Server,
                Npcs = 60,
                TimeScale = 60,
                OnLine = _ => stop.Cancel(),
            },
            stop.Token));

        Assert.Equal("W650", Assert.Single(error.Diagnostics).Code);
        Assert.False(RunRecord.IsRunFolder(folder));
    }

    /// <summary>세계가 바뀐 뒤의 회차는 읽지 않는다. 번호가 다른 뜻이 됐을 수 있다.</summary>
    [Fact]
    public void Open_RefusesRunOfAnotherWorld()
    {
        string copy = fixture.CopyOf(fixture.Normal, "other-world");
        RunManifest manifest = RunManifest.Read(Path.Combine(copy, RunFiles.Manifest));
        (manifest with { ContentHash = new string('0', 64) }).Write(Path.Combine(copy, RunFiles.Manifest));

        WorldSpecException error = Assert.Throws<WorldSpecException>(() => RunRecord.Open(copy));

        Assert.Equal("W651", Assert.Single(error.Diagnostics).Code);
    }

    /// <summary>빠른 읽기가 기록기의 타입과 같은 값을 본다. 기록기의 필드 이름이 바뀌면 여기서 드러난다.</summary>
    [Fact]
    public void LinkLog_AgreesWithTheRecorder()
    {
        string path = Path.Combine(fixture.Closed.Folder, RunFiles.Link);
        var expected = new List<LinkRow>();
        int line = 0;

        foreach (string text in File.ReadLines(path))
        {
            line++;
            LinkRecord record = JsonSerializer.Deserialize(text, LinkRecordJsonContext.Default.LinkRecord)!;

            if (record.Command is { } command && record.Kind == RecordKind.Command)
            {
                expected.Add(new LinkRow(
                    line, true, (byte)command.Kind, command.Npc.Value, command.IssuedAt.Value, 0,
                    command.Correlation.Value, command.TargetPoi.Value, command.Zone.Value, 0, 0));
            }
            else if (record.Event is { } ev && ev.Kind != GameEventKind.TickSync)
            {
                expected.Add(new LinkRow(
                    line, false, (byte)ev.Kind, ev.Npc.Value, ev.OccurredAt.Value, ev.Sequence,
                    ev.Correlation.Value, ev.Poi.Value, ev.Zone.Value, ev.Code, 0));
            }
        }

        Assert.Equal(expected, fixture.Closed.Link.Rows.Select(r => r with { Signature = 0 }));
    }

    /// <summary>기록을 재생하면 같은 명령이 나오고, 한 건을 고치면 바로 그 자리를 짚는다.</summary>
    [Fact]
    public async Task Replay_PointsAtTheFirstMismatch()
    {
        ReplayResult same = await WorldRunner.ReplayAsync(fixture.Closed, fixture.Server, CancellationToken.None);

        Assert.True(same.Match);
        Assert.Equal(fixture.Closed.Link.Commands, same.Emitted);

        string copy = fixture.CopyOf(fixture.Closed, "tampered");
        string path = Path.Combine(copy, RunFiles.Link);
        string[] lines = File.ReadAllLines(path);
        LinkRow[] commands = [.. fixture.Closed.Link.Rows.Where(r => r.IsCommand)];
        LinkRow victim = commands[100];

        lines[victim.Line - 1] = lines[victim.Line - 1].Replace(
            $"\"IssuedAt\":{{\"Value\":{victim.Tick}}}", $"\"IssuedAt\":{{\"Value\":{victim.Tick + 1}}}", StringComparison.Ordinal);
        File.WriteAllLines(path, lines);

        RunRecord tampered = RunRecord.Open(copy);
        ReplayResult broken = await WorldRunner.ReplayAsync(tampered, fixture.Server, CancellationToken.None);

        Assert.False(tampered.IsIntact());
        Assert.False(broken.Match);
        Assert.Equal(100, broken.FirstMismatch);
        Assert.Equal(victim.Tick + 1, broken.Expected!.Tick);
        Assert.Equal(victim.Tick, broken.Actual!.Tick);
    }

    /// <summary>정상 시나리오는 통과하고, 같은 기대를 조건이 다른 회차에 대면 깨진다.</summary>
    [Fact]
    public void Score_PassesOnlyUnderItsOwnCondition()
    {
        Assert.True(ScenarioScorer.Score(fixture.Normal).Passed);
        Assert.True(ScenarioScorer.Score(fixture.Closed).Passed);
        Assert.False(ScenarioScorer.Score(fixture.Closed, fixture.Normal.Scenario).Passed);
        Assert.False(ScenarioScorer.Score(fixture.Normal, fixture.Closed.Scenario).Passed);

        // 대조군은 기대가 깨져야 통과다. 조건이 그대로면 통과가 아니다.
        ScenarioScript control = fixture.Normal.Scenario with { NegativeControl = true };
        Assert.True(ScenarioScorer.Score(fixture.Closed, control).Passed);
        Assert.False(ScenarioScorer.Score(fixture.Normal, control).Passed);
    }

    /// <summary>
    /// 판정할 수 없는 기대는 통과가 아니다. <c>expect_not</c> 과 대조군이 특히 위험하다 —
    /// 못 찾은 것을 "없었다" 로 세면 아무것도 보지 않고 통과한다.
    /// </summary>
    [Theory]
    [InlineData("""{"expect_not": "NpcAt", "npc": "dragon_01", "place": "market"}""")]
    [InlineData("""{"expect_not": "NpcAt", "npc": "farmer", "place": "tavern", "to_tick": 99999}""")]
    [InlineData("""{"expect_not": "Event", "event": "NpcActionFailed", "from_tick": 5000, "to_tick": 6000}""")]
    public void Score_UnjudgedIsNotAPass(string expectation)
    {
        ScenarioScript script = ScenarioScript.Parse([expectation], fixture.Normal.Data);

        ScenarioScore score = ScenarioScorer.Score(fixture.Normal, script);

        Assert.False(score.Passed);
        Assert.Equal(ExpectationOutcome.Unjudged, Assert.Single(score.Verdicts).Outcome);
        Assert.False(ScenarioScorer.Score(fixture.Normal, script with { NegativeControl = true }).Passed);
    }

    /// <summary>회차 끝을 넘는 구간이라도 이미 일어난 일은 판정된다. 열린 구간의 끝은 회차의 끝이다.</summary>
    [Fact]
    public void Score_FoundEvidenceNeedsNoFurtherTicks()
    {
        ScenarioScript script = ScenarioScript.Parse(
            ["""{"expect": "NpcAt", "place": "market", "to_tick": 99999}"""], fixture.Normal.Data);

        Assert.True(ScenarioScorer.Score(fixture.Normal, script).Passed);
    }

    /// <summary>기대 0건 · 틱 0 · 명령 0 인 회차는 실패다. 대조군이어도 그렇다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Score_EmptyRunNeverPasses(bool negative)
    {
        ScenarioScript none = ScenarioScript.Parse([], fixture.Normal.Data) with { NegativeControl = negative };
        Assert.False(ScenarioScorer.Score(fixture.Normal, none).Passed);

        string copy = fixture.CopyOf(fixture.Closed, $"empty-{negative}");
        File.WriteAllText(Path.Combine(copy, RunFiles.Link), string.Empty);

        ScenarioScript script = ScenarioScript.Parse(
            ["""{"expect": "NpcAt", "place": "market"}"""], fixture.Normal.Data);
        ScenarioScore score = ScenarioScorer.Score(RunRecord.Open(copy), script with { NegativeControl = negative });

        Assert.False(score.Passed);
        Assert.NotEmpty(score.Problems);
    }

    /// <summary>
    /// 내장 시나리오와 대조군의 기대는 글자까지 같다. 한쪽만 고치면 대조군이 다른 것을 시험하게 된다.
    /// </summary>
    [Fact]
    public void Presets_KeepTheSameExpectationsAsTheirControls()
    {
        MasterDataSet data = fixture.Normal.Data;
        string[] originals = [.. ScenarioFile.Presets.Where(p => !p.EndsWith("-negative", StringComparison.Ordinal))];

        Assert.NotEmpty(originals);

        foreach (string id in originals)
        {
            ScenarioFile original = ScenarioFile.Load(id, fixture.World, data);
            ScenarioFile control = ScenarioFile.Load(id + "-negative", fixture.World, data);

            Assert.False(original.Script.NegativeControl);
            Assert.True(control.Script.NegativeControl);
            Assert.Equal(original.Script.TimeScale, control.Script.TimeScale);
            Assert.Equal(
                original.Script.Expectations.Select(e => e.Text), control.Script.Expectations.Select(e => e.Text));
        }
    }
}
