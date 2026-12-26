using System.Collections.Immutable;
using System.Diagnostics;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData;
using Npc.MasterData.Authoring;
using Npc.Planning;

namespace Npc.Hosting;

/// <summary>
/// 어느 프롬프트로 만든 플랜을 찾는가. 프리픽스 조립은 <c>Npc.Llm</c> 의 일이라 결과만 받는다.
/// </summary>
/// <param name="Sha256">프리픽스 SHA-256 전문.</param>
/// <param name="Version">사람이 읽는 프롬프트 버전 (C-03).</param>
/// <param name="Text">프리픽스 전문. 스토어 옆에 보관한다.</param>
public sealed record PromptStamp(string Sha256, string Version, string Text);

/// <summary>플랜 스토어를 어디서 어떻게 올리는가.</summary>
public sealed record PlanStoreRequest
{
    /// <summary>스토어 루트. 없으면 폴백만 올린다.</summary>
    public string? Root { get; init; }

    /// <summary>
    /// 지금 프롬프트. <b>모르면 null 이다</b> — LLM 을 참조하지 않는 인프로세스 경로가 그렇다.
    /// 그때는 <see cref="PlanStoreLayout.Discover"/> 로 고르고 프롬프트가 낡았는지는 묻지 않는다.
    /// </summary>
    public PromptStamp? Prompt { get; init; }

    /// <summary>회차를 짧은 SHA 로 고정한다. 비어 있으면 스스로 고른다.</summary>
    public string? PlanStoreSha { get; init; }

    /// <summary>LLM 없이 도는가. 비어 있는 스토어가 정상인지 경고할 일인지가 갈린다.</summary>
    public bool NoLlm { get; init; }
}

/// <summary>
/// 폴백과 프리베이크된 버킷 플랜을 올린 플랜 스토어.
///
/// <b>폴백을 먼저 등록한다.</b> 버킷이 하나도 없어도 <c>Resolve</c> 가 유효한 플랜을 주는 것은
/// 폴백 때문이고, 그것이 LLM 전면 차단 시나리오가 통과하는 이유다 (AGENTS.md §2.6).
/// 버킷 로드는 그 위에 얹는다 — 미생성 버킷은 그대로 폴백으로 해소된다.
///
/// 마스터데이터가 스토어보다 새로우면 <b>경고만</b> 하고 계속 간다. 낡은 플랜이라도 폴백보다
/// 나은 경우가 있고, 재생성 판단은 사람이 할 일이다.
/// </summary>
public sealed class PlanStoreBoot
{
    private PlanStoreBoot(PlanStore store, int[] fallbackOf)
    {
        Store = store;
        FallbackOf = fallbackOf;
    }

    /// <summary>올린 스토어.</summary>
    public PlanStore Store { get; }

    /// <summary>아키타입 code → 폴백 플랜 id.</summary>
    public int[] FallbackOf { get; }

    /// <summary>올린 버킷 플랜 수. 폴백은 세지 않는다.</summary>
    public PlanStoreLoadReport Report { get; private init; }

    /// <summary>스토어를 올린다. 기동 시 1회.</summary>
    /// <param name="request">어디서 무엇을.</param>
    /// <param name="data">마스터데이터.</param>
    /// <param name="log">로그.</param>
    public static PlanStoreBoot Load(PlanStoreRequest request, MasterDataSet data, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(log);

        PlanStore plans = PlanStore.CreateIdleOnly(data);
        var fallbackOf = new int[data.Archetypes.Count];

        if (data.Fallbacks is { } table)
        {
            foreach (FallbackPlanEntry entry in table.Plans)
            {
                PlanId id = plans.Register(entry.Plan);

                plans.SetFallback(entry.Archetype, id);
                fallbackOf[entry.Archetype.Value] = id.Value;
            }
        }

        if (request.Root is not { } root)
        {
            return new PlanStoreBoot(plans, fallbackOf);
        }

        PromptStamp? prompt = request.Prompt;

        // C-03 — 프리픽스 SHA 별 디렉터리를 고른다. 없으면 옛 평면 배치, 그것도 없으면 폴백이다.
        PlanStoreLayout layout = prompt is null
            ? PlanStoreLayout.Discover(root, request.PlanStoreSha)
            : PlanStoreLayout.Resolve(root, prompt.Sha256, request.PlanStoreSha);

        // 사람이 고정한 플랜은 회차와 무관하다. LLM 을 한 번도 안 돌린 세계에는 pinned/ 만 있고,
        // 그것을 "스토어 없음" 으로 치면 손으로 쓴 플랜이 아무 말 없이 빠진다.
        if (layout.Shape == PlanStoreShape.Missing
            && !Directory.Exists(Path.Combine(layout.PinnedRoot, PlanStoreLayout.PinnedFolderName)))
        {
            log.WriteLine(request.NoLlm || prompt is null
                ? $"info: 플랜: LLM 생성 0 · 사람 고정 0 · 나머지 {plans.ColdBuckets:N0} 버킷은 직업별 기본 행동으로 돈다 (LLM 없이도 정상)"
                : $"planstore 없음 ({layout}) — 폴백 {plans.FilledFallbacks}개로 돈다. 프리픽스 {Short(prompt.Sha256)} 의 프리베이크가 필요하다.");

            SavePrefixArtifact(root, prompt, log);

            return new PlanStoreBoot(plans, fallbackOf);
        }

        if (layout.Shape == PlanStoreShape.Flat && prompt is not null)
        {
            // 어느 프리픽스로 만든 것인지 경로에 안 적혀 있다. manifest 의 prefix_hash 가
            // 그것을 말해 주고, 어긋나면 아래 WarnIfStale 이 잡는다.
            log.WriteLine($"planstore: 기존 폴더 구조를 읽었다. 새 플랜은 {Short(prompt.Sha256)}/ 에 저장된다.");
        }

        SavePrefixArtifact(root, prompt, log);

        long started = Stopwatch.GetTimestamp();
        PlanStoreLoadReport report = PlanStoreIo.LoadAll(layout.Directory, layout.PinnedRoot, plans, data);
        double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;

        log.WriteLine(
            $"planstore {(layout.Shape == PlanStoreShape.Missing ? layout.PinnedRoot : layout.ToString())} · 버킷 {report.Total}/{data.Buckets.TotalKeys} "
            + $"(pinned {report.Pinned}) · 폴백 {plans.FilledFallbacks} · "
            + (prompt is null ? string.Empty : $"프롬프트 {prompt.Version} · ")
            + $"{elapsed:0.###}s");

        if (report.Skipped + report.Failed > 0)
        {
            log.WriteLine($"warn: 플랜 {report.Skipped + report.Failed}건을 못 올렸다.");

            foreach (string error in report.Errors.Take(5))
            {
                log.WriteLine($"  {error}");
            }
        }

        if (plans.ColdBuckets > 0)
        {
            log.WriteLine(request.NoLlm && report.Total == report.Pinned
                ? $"info: 플랜: LLM 생성 0 · 사람 고정 {report.Pinned} · 나머지 {plans.ColdBuckets:N0} 버킷은 직업별 기본 행동으로 돈다 (LLM 없이도 정상)"
                : $"warn: 미생성 버킷 {plans.ColdBuckets}건. 아키타입 폴백으로 해소된다.");
        }

        if (prompt is not null && (!request.NoLlm || report.Total > report.Pinned))
        {
            WarnIfStale(layout.Directory, data, prompt.Sha256, log);
        }

        return new PlanStoreBoot(plans, fallbackOf) { Report = report };
    }

    private static string Short(string sha) => sha.Length <= 8 ? sha : sha[..8];

    /// <summary>
    /// 프리픽스 전문을 보관한다 (C-03). <b>이미 있으면 조용히 넘어간다.</b>
    ///
    /// 이것이 있어야 "이 플랜이 어떤 프롬프트로 만들어졌나" 를 사람이 확인할 수 있다 —
    /// SHA 만으로는 되돌릴 좌표는 되어도 <b>읽을 수는 없다</b>.
    /// </summary>
    private static void SavePrefixArtifact(string root, PromptStamp? prompt, TextWriter log)
    {
        if (prompt is null)
        {
            return;
        }

        try
        {
            if (PlanStoreLayout.SavePrefix(root, prompt.Sha256, prompt.Version, prompt.Text))
            {
                log.WriteLine(
                    $"prefix: {PlanStoreLayout.PrefixArtifactPath(root, prompt.Sha256)} 에 전문을 남겼다.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 보관은 진단용이다. 못 써도 서버는 뜬다 — 대신 조용히 넘어가지 않는다.
            log.WriteLine($"warn: 프리픽스 전문을 못 남겼다: {e.Message}");
        }
    }

    /// <summary>마스터데이터·프롬프트가 스토어보다 새로우면 경고한다.</summary>
    private static void WarnIfStale(string storeDir, MasterDataSet data, string prefixSha, TextWriter log)
    {
        Manifest? manifest = Manifest.LoadFrom(storeDir);

        if (manifest is null)
        {
            log.WriteLine("warn: manifest.json 이 없다. 스토어가 지금 마스터데이터로 만들어진 것인지 알 수 없다.");
            return;
        }

        InvalidationScope scope = PlanStoreValidator.Compare(
            manifest,
            data,
            prefixSha,
            out ImmutableArray<string> changed);

        if (scope == InvalidationScope.None)
        {
            return;
        }

        log.WriteLine(
            $"warn: 플랜 스토어가 낡았다 — 무효화 {scope}"
            + (changed.IsEmpty ? string.Empty : $" (바뀐 것: {string.Join(", ", changed)})")
            + ". tools/Npc.Prebake 로 재생성한다.");
    }
}
