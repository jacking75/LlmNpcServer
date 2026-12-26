using System.Collections.Immutable;
using System.Net.Http.Headers;
using Npc.Host.Api;
using Npc.World;

namespace Npc.Host.World;

/// <summary>상대 샤드의 주소.</summary>
/// <param name="Shard">샤드 번호.</param>
/// <param name="Url">그 프로세스의 웹 주소.</param>
public readonly record struct ShardAddress(int Shard, Uri Url);

/// <summary>
/// 상대 샤드에게 편지를 부친다. 상대마다 하나씩, 보낼 것이 있으면 바로, 없으면 1초마다 안부를 묻는다.
///
/// 실패는 다시 보내는 것으로 끝이다. 무엇을 보내고 받았는지는 <see cref="ShardPort"/> 와 저널이 안다.
/// </summary>
internal sealed class ShardLink(ShardPort port, ImmutableArray<ShardAddress> peers, TextWriter log) : IAsyncDisposable
{
    /// <summary>안부 간격. 끊긴 상대에게 다시 거는 간격이기도 하다.</summary>
    private static readonly TimeSpan s_heartbeat = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_look = TimeSpan.FromMilliseconds(50);

    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private Task _running = Task.CompletedTask;

    /// <summary>시작한다.</summary>
    public void Start()
    {
        if (AdminAuth.TokenFromEnvironment() is { Length: > 0 } token)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        _running = Task.WhenAll(peers.Select(p => Task.Run(() => TalkAsync(p, _stop.Token))));
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _http.Dispose();
        _stop.Dispose();
    }

    private async Task TalkAsync(ShardAddress peer, CancellationToken ct)
    {
        var url = new Uri(peer.Url, ShardRoutes.Letters);
        string? last = null;

        while (!ct.IsCancellationRequested)
        {
            string state = "아직 열리지 않았다";

            if (port.LetterTo(peer.Shard) is { } letter)
            {
                try
                {
                    using var content = new ByteArrayContent(ShardLetterCodec.Write(ShardVerdict.Ok, letter));
                    using HttpResponseMessage response = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    (ShardVerdict verdict, ShardLetter? reply) = ShardLetterCodec.Read(
                        await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                    verdict = port.AcceptReply(letter, verdict, reply);
                    state = verdict switch
                    {
                        ShardVerdict.Ok => "이어졌다",
                        ShardVerdict.Stranger => "서로 다른 세계이거나 번호가 다르다. 규칙 파일 · 인구 · 배속 · --shard · --world-peers 를 맞춘다",
                        _ => $"{verdict}",
                    };
                }
                catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException
                    || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    state = $"닿지 않는다 ({e.Message})";
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            if (state != last)
            {
                await log.WriteLineAsync($"world: 샤드 {peer.Shard} — {state}").ConfigureAwait(false);
                last = state;
            }

            // 이어져 있고 보낼 것이 있으면 바로 다음 장을 보낸다. 아니면 안부 간격까지 새 짐을 기다린다.
            bool connected = state == "이어졌다";

            for (TimeSpan idle = TimeSpan.Zero; idle < s_heartbeat; idle += s_look)
            {
                await Task.Delay(s_look, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

                if (ct.IsCancellationRequested || (connected && port.HasMailFor(peer.Shard)))
                {
                    break;
                }
            }
        }
    }
}
