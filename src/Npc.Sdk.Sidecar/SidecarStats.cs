using Npc.Contracts;
using Npc.Wire;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 링크의 현재 상태와 누계. 운영 화면과 로그가 읽는다.
/// </summary>
/// <param name="State">접속 상태. <see cref="LinkState.Faulted"/> 는 상대가 핸드셰이크를 거절했다는 뜻이다.</param>
/// <param name="Session">지금 세션 번호. 붙을 때마다 하나씩 오르고, 붙은 적이 없으면 0 이다.</param>
/// <param name="ProtocolVersion">마지막으로 협상된 와이어 버전. 붙은 적이 없으면 0.</param>
/// <param name="Features">마지막으로 협상된 기능.</param>
/// <param name="ContentHashWarning">상대가 다른 내용의 세계를 읽고 있다. 번들을 다시 뽑는다.</param>
/// <param name="EventsSent">보낸 이벤트 수.</param>
/// <param name="FramesSent">보낸 이벤트 프레임 수.</param>
/// <param name="EventsOffline">연결이 없는 동안 낸 이벤트 수. 상태만 기억해 두고 붙을 때 다시 맞춘다.</param>
/// <param name="CommandsReceived">받은 명령 수.</param>
/// <param name="CommandsDropped">게임이 제때 읽지 않아 버린 명령 수.</param>
/// <param name="CommandsStale">지난 세션의 명령이라 게임에 주지 않은 수.</param>
/// <param name="CommandsPending">게임이 읽었지만 아직 답하지 않은 명령 수. 계속 늘면 답을 빠뜨리는 명령이 있다.</param>
/// <param name="RepliesDiscarded">받는 쪽이 없어 버린 답의 수(지난 세션의 명령 · 두 번 답한 명령).</param>
/// <param name="Warnings">연동 규약을 어겨 알린 횟수. <see cref="NpcSidecar.Warning"/> 이 내용을 준다.</param>
/// <param name="ConnectionsRejected">이미 붙어 있어 돌려보낸 접속 수.</param>
/// <param name="HandshakesFailed">핸드셰이크가 끝나지 못한 접속 수.</param>
/// <param name="LastReject">상대가 마지막으로 거절한 이유.</param>
/// <param name="LastBye">상대가 마지막으로 알린 종료 이유. 말없이 끊겼으면 null.</param>
public readonly record struct SidecarStats(
    LinkState State, int Session, int ProtocolVersion, LinkFeatures Features, bool ContentHashWarning,
    long EventsSent, long FramesSent, long EventsOffline,
    long CommandsReceived, long CommandsDropped, long CommandsStale, int CommandsPending,
    long RepliesDiscarded, long Warnings, long ConnectionsRejected, long HandshakesFailed,
    LinkRejectCode LastReject, LinkByeCode? LastBye);
