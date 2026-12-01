using Marquee.Core.Identity;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Identity;

/// <summary>Shared fixtures for the Cinemeta tests: invented names and ids, the live service's JSON shapes.</summary>
internal sealed class CinemetaTestKit : IDisposable
{
    public const string Base = CinemetaClient.BaseUrl;
    public static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-cinemeta-" + Guid.NewGuid().ToString("N"));

    public FakeTimeProvider Clock { get; } = new();
    public StubHttpHandler Stub { get; } = new();
    public List<string> Log { get; } = [];
    public string CachePath => Path.Combine(_dir, "cinemeta.json");
    public CinemetaCache Cache { get; }
    public CinemetaClient Client { get; }

    public CinemetaTestKit()
    {
        Cache = new CinemetaCache(CachePath, Clock, Log.Add);
        Client = new CinemetaClient(Cache, Clock, Stub, Log.Add);
    }

    public static string SearchJson(string id, string type, string name, string releaseInfo) =>
        $"{{\"metas\":[{{\"id\":\"{id}\",\"type\":\"{type}\",\"name\":\"{name}\",\"releaseInfo\":\"{releaseInfo}\"}}]}}";

    public static string SeriesMeta() =>
        "{\"meta\":{\"id\":\"tt0000001\",\"type\":\"series\",\"name\":\"Northbound\",\"description\":\"A crew crosses the range.\"," +
        "\"releaseInfo\":\"2019–2022\",\"videos\":[" +
        "{\"id\":\"tt0000001:1:2\",\"season\":1,\"episode\":2,\"name\":\"The Camp\"}," +
        "{\"id\":\"tt0000001:1:3\",\"season\":1,\"episode\":3,\"name\":\"The Pass\"}]}}";

    public static string MovieMeta(string id = "tt0000002") =>
        $"{{\"meta\":{{\"id\":\"{id}\",\"type\":\"movie\",\"name\":\"Glass Orchard\",\"description\":\"A quiet grove.\",\"releaseInfo\":\"2021\"}}}}";

    public static ReleaseInfo Movie(string title, int? year) => new(title, year, null, [], []);

    public static readonly ReleaseInfo NorthboundS1E3 = new("Northbound", null, 1, [3], []);

    public const string NorthboundSearch = Base + "/catalog/series/top/search=Northbound.json";
    public const string NorthboundMeta = Base + "/meta/series/tt0000001.json";
    public const string OrchardSearch = Base + "/catalog/movie/top/search=Glass%20Orchard.json";

    public StubHttpHandler RespondNorthbound() =>
        Stub.Respond(NorthboundSearch, 200, SearchJson("tt0000001", "series", "Northbound", "2019–2022"))
            .Respond(NorthboundMeta, 200, SeriesMeta());

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
