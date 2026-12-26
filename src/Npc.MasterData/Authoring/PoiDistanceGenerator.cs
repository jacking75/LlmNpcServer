using System.Buffers.Binary;
using System.Text.Json;

namespace Npc.MasterData.Authoring;

/// <summary>만든 거리표.</summary>
/// <param name="Bytes"><c>poi_distances.bin</c> 의 내용.</param>
/// <param name="Size">행렬의 한 변. 가장 큰 POI code 다.</param>
/// <param name="MaxDistance">가장 먼 두 POI 의 거리(m).</param>
public sealed record PoiDistances(byte[] Bytes, int Size, double MaxDistance);

/// <summary>가장 먼 두 POI 의 거리가 거리표의 한 칸에 담기지 않는다.</summary>
/// <param name="from">한쪽 POI 의 id.</param>
/// <param name="to">다른 쪽 POI 의 id.</param>
/// <param name="distance">둘 사이의 거리(m).</param>
public sealed class PoiDistanceRangeException(string from, string to, double distance) : Exception(
    $"'{from}' 에서 '{to}' 까지 {distance:F1}m 가 거리표의 한계 {PoiDistanceGenerator.Limit:F0}m 를 넘는다.")
{
    /// <summary>한쪽 POI 의 id.</summary>
    public string From { get; } = from;

    /// <summary>다른 쪽 POI 의 id.</summary>
    public string To { get; } = to;

    /// <summary>둘 사이의 거리(m).</summary>
    public double Distance { get; } = distance;
}

/// <summary>
/// <c>poi_distances.bin</c> 생성기. <c>tools/gen_poi_distances.cs</c> 와 <c>npc world build</c> 가 같은 코드를 부른다.
///
/// 무엇을 만드는가
///   N×N Half 행렬. 첨자는 POI code - 1 이고 N 은 <b>가장 큰 code</b> 다. POI 를 지워 번호에 구멍이 나도
///   첨자가 밀리지 않는다. 빈 번호의 칸은 무한대다.
///   Sim 의 이동 소요시간 계산과 검증기 3단의 도달 가능성 판정에 쓴다.
///
/// 어떻게 재는가
///   같은 존       : 두 POI 좌표의 직선거리
///   다른 존       : |a - centroid(zoneA)| + 존그래프 최단거리 + |centroid(zoneB) - b|
///   존그래프 최단거리는 인접 존 중심 사이의 직선거리를 간선 가중치로 둔 Floyd-Warshall 이다.
///   패스파인딩을 하지 않는다 — 경로 계산은 게임서버 소관이다.
///
/// 결정론: 난수도 시각도 쓰지 않는다. 같은 zones.json/pois.json 이면 바이트까지 같은 파일이 나온다.
/// </summary>
public static class PoiDistanceGenerator
{
    /// <summary>한 칸에 담을 수 있는 가장 먼 거리(m). 칸이 <see cref="Half"/> 라서 정해진다.</summary>
    public static double Limit => (double)Half.MaxValue;

    /// <summary>거리표를 만든다.</summary>
    /// <param name="masterDataDirectory"><c>zones.json</c>·<c>pois.json</c> 이 있는 폴더.</param>
    /// <exception cref="PoiDistanceRangeException">두 POI 의 거리가 <see cref="Limit"/> 를 넘는다.</exception>
    public static PoiDistances Generate(string masterDataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(masterDataDirectory);

        using JsonDocument zonesDoc = Read(masterDataDirectory, "zones.json");
        using JsonDocument poisDoc = Read(masterDataDirectory, "pois.json");

        JsonElement[] zones = [.. zonesDoc.RootElement.GetProperty("zones").EnumerateArray()];
        JsonElement[] pois = [.. poisDoc.RootElement.GetProperty("pois").EnumerateArray()];

        // --- 존 그래프 ---
        string[] zoneIds = [.. zones.Select(z => z.GetProperty("id").GetString()!)];
        var zoneIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        for (int i = 0; i < zoneIds.Length; i++)
        {
            zoneIndex[zoneIds[i]] = i;
        }

        // --- POI ---
        int n = pois.Max(p => p.GetProperty("code").GetInt32());
        var x = new double[n];
        var y = new double[n];
        var z = new double[n];
        var poiZone = new int[n];
        Array.Fill(poiZone, -1);

        foreach (JsonElement poi in pois)
        {
            int slot = poi.GetProperty("code").GetInt32() - 1;

            if (slot < 0 || poiZone[slot] >= 0)
            {
                throw new InvalidDataException($"pois.json: code {slot + 1} 이 1보다 작거나 중복이다.");
            }

            JsonElement pos = poi.GetProperty("pos");
            x[slot] = pos.GetProperty("x").GetDouble();
            y[slot] = pos.GetProperty("y").GetDouble();
            z[slot] = pos.GetProperty("z").GetDouble();
            poiZone[slot] = zoneIndex[poi.GetProperty("zone").GetString()!];
        }

        // --- 존 중심 = 그 존 POI 좌표의 평균 ---
        int zoneCount = zoneIds.Length;
        var cx = new double[zoneCount];
        var cy = new double[zoneCount];
        var cz = new double[zoneCount];
        var members = new int[zoneCount];

        for (int i = 0; i < n; i++)
        {
            int zi = poiZone[i];

            if (zi < 0)
            {
                continue;
            }

            cx[zi] += x[i];
            cy[zi] += y[i];
            cz[zi] += z[i];
            members[zi]++;
        }

        for (int i = 0; i < zoneCount; i++)
        {
            if (members[i] == 0)
            {
                throw new InvalidDataException($"zones.json: 존 '{zoneIds[i]}' 에 POI 가 하나도 없다.");
            }

            cx[i] /= members[i];
            cy[i] /= members[i];
            cz[i] /= members[i];
        }

        double[,] zoneDist = ZoneDistances(zones, zoneIndex, zoneIds, (a, b) => Euclid(cx[a], cy[a], cz[a], cx[b], cy[b], cz[b]));

        // --- POI × POI ---
        // 존 중심까지의 거리를 미리 재둔다 (O(N) 한 번).
        var toCentroid = new double[n];

        for (int i = 0; i < n; i++)
        {
            int zi = poiZone[i];
            toCentroid[i] = zi < 0 ? 0 : Euclid(x[i], y[i], z[i], cx[zi], cy[zi], cz[zi]);
        }

        var matrix = new Half[n * n];
        double maxDistance = 0;
        (int From, int To) farthest = default;

        for (int i = 0; i < n; i++)
        {
            matrix[(i * n) + i] = (Half)0f;

            for (int j = i + 1; j < n; j++)
            {
                bool missing = poiZone[i] < 0 || poiZone[j] < 0;

                double d = missing
                    ? double.PositiveInfinity
                    : poiZone[i] == poiZone[j]
                        ? Euclid(x[i], y[i], z[i], x[j], y[j], z[j])
                        : toCentroid[i] + zoneDist[poiZone[i], poiZone[j]] + toCentroid[j];

                // 대칭성은 여기서 보장한다 — 같은 값을 두 칸에 쓴다.
                Half h = (Half)d;
                matrix[(i * n) + j] = h;
                matrix[(j * n) + i] = h;

                if (!missing && d > maxDistance)
                {
                    maxDistance = d;
                    farthest = (i, j);
                }
            }
        }

        if (maxDistance > Limit)
        {
            string IdOf(int slot) =>
                pois.First(p => p.GetProperty("code").GetInt32() == slot + 1).GetProperty("id").GetString()!;

            throw new PoiDistanceRangeException(IdOf(farthest.From), IdOf(farthest.To), maxDistance);
        }

        return new PoiDistances(Encode(matrix, n), n, maxDistance);
    }

    private static JsonDocument Read(string directory, string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, name)));

    /// <summary>존 그래프 Floyd-Warshall. 고립된 존이 있으면 던진다.</summary>
    private static double[,] ZoneDistances(
        JsonElement[] zones, Dictionary<string, int> zoneIndex, string[] zoneIds, Func<int, int, double> between)
    {
        int count = zoneIds.Length;
        var dist = new double[count, count];

        for (int i = 0; i < count; i++)
        {
            for (int j = 0; j < count; j++)
            {
                dist[i, j] = i == j ? 0 : double.PositiveInfinity;
            }
        }

        foreach (JsonElement zone in zones)
        {
            int a = zoneIndex[zone.GetProperty("id").GetString()!];

            foreach (JsonElement adjacent in zone.GetProperty("adjacent").EnumerateArray())
            {
                int b = zoneIndex[adjacent.GetString()!];
                dist[a, b] = Math.Min(dist[a, b], between(a, b));
                dist[b, a] = dist[a, b];
            }
        }

        for (int k = 0; k < count; k++)
        {
            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < count; j++)
                {
                    dist[i, j] = Math.Min(dist[i, j], dist[i, k] + dist[k, j]);
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            for (int j = 0; j < count; j++)
            {
                if (double.IsInfinity(dist[i, j]))
                {
                    throw new InvalidDataException($"zones.json: '{zoneIds[i]}' 에서 '{zoneIds[j]}' 로 갈 수 없다 (고립 존).");
                }
            }
        }

        return dist;
    }

    /// <summary>헤더 8바이트: 매직 "POID" + 한 변의 크기(int32 little-endian). 그 뒤에 N×N Half.</summary>
    private static byte[] Encode(Half[] matrix, int n)
    {
        var bytes = new byte[8 + (matrix.Length * 2)];
        "POID"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), n);

        for (int i = 0; i < matrix.Length; i++)
        {
            BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(8 + (i * 2)), matrix[i]);
        }

        return bytes;
    }

    private static double Euclid(double ax, double ay, double az, double bx, double by, double bz)
    {
        double dx = ax - bx;
        double dy = ay - by;
        double dz = az - bz;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }
}
