using System.Net;
using System.Security.Cryptography.X509Certificates;
using Npc.Contracts;
using Npc.Wire;
using Npc.Wire.V2;

namespace Npc.Sdk.Sidecar;

/// <summary>게임서버 쪽 링크 설정. 같은 기계에서 개발할 때는 <see cref="Bundle"/> 과 <see cref="TimeScale"/> 만 주면 된다.</summary>
public sealed record SidecarOptions
{
    /// <summary>링크 비밀을 읽는 환경변수. NPC 서버와 같은 이름이다.</summary>
    public const string SecretVariable = "NPC_LINK_SECRET";

    /// <summary>연동 번들.</summary>
    public required WorldBundle Bundle { get; init; }

    /// <summary>게임 시간의 배속. <b>NPC 서버의 <c>--time-scale</c> 과 같아야 붙는다.</b></summary>
    public int TimeScale { get; init; } = 60;

    /// <summary>듣는 주소. 기본은 같은 기계에서만 붙을 수 있다. 밖으로 열려면 <see cref="Secret"/> 이 있어야 한다.</summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>듣는 포트. 0 이면 빈 포트를 고르고 <see cref="NpcSidecar.Port"/> 에 알려 준다.</summary>
    public int Port { get; init; } = 7010;

    /// <summary>
    /// 말할 수 있는 와이어 버전의 상한. 기본 2 는 NPC 서버와 협상한다.
    /// 1 로 낮추면 옛 방식으로만 말한다 — 인증·인스턴스·세력이 실리지 않는다.
    /// </summary>
    public int MaxProtocolVersion { get; init; } = FrameCodec.MaxVersion;

    /// <summary>상호 인증 비밀(32바이트). 비어 있으면 인증하지 않는다. <see cref="SecretFromEnvironment"/> 로 읽는다.</summary>
    public byte[] Secret { get; init; } = [];

    /// <summary>TLS 서버 인증서(개인키 포함). 있으면 모든 접속에 TLS 를 요구한다.</summary>
    public X509Certificate2? ServerCertificate { get; init; }

    /// <summary>
    /// 클라이언트 인증서를 발급한 루트. 주면 mTLS 다 — 이 루트로 이어지지 않는 상대를 거절한다.
    /// 인증서 검증을 끄는 설정은 없다.
    /// </summary>
    public X509Certificate2Collection? ClientRoots { get; init; }

    /// <summary>
    /// 처음 틱. <b>게임서버를 다시 띄울 때는 저장해 둔 틱부터 잇는다</b> —
    /// 붙어 있던 NPC 서버의 시계는 되감기지 않는다.
    /// </summary>
    public Tick StartTick { get; init; }

    /// <summary>
    /// 게임이 시계를 직접 가질 때의 게임 시각(하루의 몇 분째). 비우면 번들의 시작 시각과 배속으로 센다.
    /// </summary>
    public Func<Tick, int>? MinuteOfDay { get; init; }

    /// <summary>받아 두고 아직 읽지 않은 명령의 상한. 넘친 명령은 버리고 <see cref="SidecarStats.CommandsDropped"/> 에 센다.</summary>
    public int CommandCapacity { get; init; } = 16_384;

    /// <summary>보내려고 쌓아 둔 틱의 상한. 넘으면 상대가 못 따라오는 것이라 연결을 끊고 다시 맞춘다.</summary>
    public int MaxQueuedTicks { get; init; } = 100;

    /// <summary>핸드셰이크 제한 시간.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>하트비트 주기.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>이만큼 아무것도 못 받으면 끊긴 것으로 본다.</summary>
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 환경변수 <see cref="SecretVariable"/> 에서 비밀을 읽는다. 없으면 빈 배열이다.
    /// 인자나 파일에 두지 않는다 — 인자는 프로세스 목록에 보인다.
    /// </summary>
    /// <exception cref="InvalidOperationException">있는데 hex 64자가 아니다.</exception>
    public static byte[] SecretFromEnvironment()
    {
        if (Environment.GetEnvironmentVariable(SecretVariable) is not { Length: > 0 } hex)
        {
            return [];
        }

        return LinkAuth.TryParseSecret(hex, out byte[] secret, out string? error)
            ? secret
            : throw new InvalidOperationException($"{SecretVariable}: {error}");
    }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Bundle);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TimeScale);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CommandCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxQueuedTicks);
        ArgumentOutOfRangeException.ThrowIfNegative(StartTick.Value);

        if (MaxProtocolVersion is < FrameCodec.MinVersion or > FrameCodec.MaxVersion)
        {
            throw new ArgumentException(
                $"MaxProtocolVersion 은 {FrameCodec.MinVersion}~{FrameCodec.MaxVersion} 이다: {MaxProtocolVersion}");
        }

        if (Secret.Length != 0 && Secret.Length != LinkAuth.SecretBytes)
        {
            throw new ArgumentException($"Secret 은 {LinkAuth.SecretBytes}바이트다: {Secret.Length}바이트를 받았다.");
        }

        if (Secret.Length > 0 && MaxProtocolVersion < 2)
        {
            throw new ArgumentException("와이어 v1 에는 인증이 없다. Secret 을 쓰려면 MaxProtocolVersion 을 2 로 둔다.");
        }

        if (!IPAddress.IsLoopback(Address) && Secret.Length == 0)
        {
            throw new ArgumentException(
                $"{Address} 로 열려면 링크 비밀이 있어야 한다. 비밀 없이 열면 포트에 닿는 누구나 NPC 를 조종한다. "
                + $"환경변수 {SecretVariable} 를 양쪽에 같은 값으로 넣고 SidecarOptions.SecretFromEnvironment() 로 읽는다.");
        }

        if (ClientRoots is not null && ServerCertificate is null)
        {
            throw new ArgumentException("ClientRoots(mTLS)는 ServerCertificate 와 같이 준다.");
        }
    }

    /// <summary>핸드셰이크에 켜서 보낼 기능.</summary>
    internal LinkFeatures Features =>
        LinkFeatures.GlobalIds | LinkFeatures.ExtSlots | LinkFeatures.Hostility | LinkFeatures.SessionEpoch
        | (Secret.Length > 0 ? LinkFeatures.Auth : LinkFeatures.None)
        | (Bundle.DynamicRoster ? LinkFeatures.DynamicRoster : LinkFeatures.None);

    internal int MinuteOfDayAt(Tick tick) =>
        MinuteOfDay is { } own ? own(tick) : Bundle.MinuteOfDayAt(tick, TimeScale);
}
