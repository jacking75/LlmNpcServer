using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>
/// 지금 이 세계를 돌리고 있는 서버. <c>npc world run</c> 이 <c>state/server.json</c> 에 적고 끝날 때 지운다.
/// 강제로 죽으면 파일이 남으므로 <b>파일이 있다는 것만으로 돌고 있다고 하지 않는다</b> — 물어봐서 답이 와야 한다.
/// </summary>
/// <param name="Url">주소.</param>
/// <param name="ContentHash">띄울 때의 콘텐츠 해시.</param>
/// <param name="Shard">맡은 샤드. 0 은 나누지 않은 것이다.</param>
public sealed record LiveServer(string Url, string ContentHash, int Shard)
{
    /// <summary>파일 형식 이름.</summary>
    public const string SchemaName = "npc.world.server/1";

    /// <summary>파일 이름. <c>state/</c> 아래에 있다.</summary>
    public const string FileName = "server.json";

    /// <summary>파일 형식 이름.</summary>
    public string Schema { get; init; } = SchemaName;

    /// <summary>적힌 자리.</summary>
    public static string PathOf(string worldDirectory) => Path.Combine(worldDirectory, WorldFolder.State, FileName);

    /// <summary>적는다. 옆에 쓴 뒤 바꿔치기한다 — <c>inspect</c> 가 언제든 읽는다.</summary>
    public void Write(string worldDirectory)
    {
        string path = PathOf(worldDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, WorldEnvelope.Json) + "\n");
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>지운다. 누가 읽는 중이라 못 지우면 둔다 — 남은 파일은 돌고 있는 서버로 읽히지 않는다.</summary>
    public static void Remove(string worldDirectory)
    {
        try
        {
            File.Delete(PathOf(worldDirectory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 다음 실행이 덮어쓴다.
        }
    }

    /// <summary>읽는다. 없거나 읽을 수 없으면 null.</summary>
    public static LiveServer? Read(string worldDirectory)
    {
        string path = PathOf(worldDirectory);

        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<LiveServer>(File.ReadAllText(path), WorldEnvelope.Json) is { Schema: SchemaName } live
                ? live
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 서버의 지금 상태. 돌고 있지 않으면 null 이다. 같은 포트에 다른 세계의 서버가 떠 있을 수 있으므로
    /// 답에 적힌 콘텐츠 해시(<c>+md.</c> 뒤)가 이 세계의 것인지 본다.
    /// </summary>
    public JsonNode? Status() =>
        Ask("/status") is { } status
        && (string?)status["version"] is { } version
        && version.LastIndexOf("+md.", StringComparison.Ordinal) is >= 0 and int at
        && ContentHash.StartsWith(version[(at + 4)..], StringComparison.Ordinal)
            ? status
            : null;

    /// <summary>서버에 묻는다. 답이 없으면 null.</summary>
    /// <param name="route">경로 (<c>/status</c>).</param>
    public JsonNode? Ask(string route)
    {
        // 자기 기계의 서버에만 묻는다. 프록시 설정을 타면 답이 없는 것과 구별되지 않는다.
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(Url), route));
            using HttpResponseMessage response = client.Send(request);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using Stream body = response.Content.ReadAsStream();
            return JsonNode.Parse(body);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }
}
