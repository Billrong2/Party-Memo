using System.Net;
using System.Net.Http;

namespace PartyMemo;

public static class LodestoneChecks
{
    private const string Entry = """
        <div class="entry"><a href="/lodestone/character/12345/" class="entry__link">
        <div class="entry__chara__face"><img src="test" alt=""></div>
        <div class="entry__box entry__box--world"><p class="entry__name">A&#39;b Test</p>
        <p class="entry__world"><i class="xiv-lds xiv-lds-home-world js__tooltip"
        data-tooltip="Home World"></i>Faerie [Aether]</p></div></a></div>
        """;
    private const string Profile = """
        <div class="frame__chara js__toggle_wrapper">
          <a class='frame__chara__link state_btn' href='/lodestone/character/12345/'>
            <div class="frame__chara__box">
              <p class="frame__chara__name">Changed&nbsp;Name</p>
              <p class="frame__chara__world"><i class="xiv-lds xiv-lds-home-world"></i>Siren [Aether]</p>
            </div>
          </a>
        </div>
        """;

    public static void Run()
    {
        foreach (var region in new[] { "na", "eu", "fr", "de", "jp" })
            Check(Lodestone.TryId($"https://{region}.finalfantasyxiv.com/lodestone/character/00012345/?x=1#top", out var id)
                  && id == "12345");
        Check(Lodestone.ProfileUrl(" 00012345 ") == "https://na.finalfantasyxiv.com/lodestone/character/12345/");
        foreach (var bad in new[] { "", "0", "00000", "-1", "０１２", "1/2", "12?x",
            "http://na.finalfantasyxiv.com/lodestone/character/1/",
            "https://na.finalfantasyxiv.com.evil.invalid/lodestone/character/1/",
            "https://na.finalfantasyxiv.com@evil.invalid/lodestone/character/1/",
            "https://na.finalfantasyxiv.com:999/lodestone/character/1/",
            "https://na.finalfantasyxiv.com/lodestone/character/1/blog/2/",
            "https://na.finalfantasyxiv.com/lodestone/character/1/../2/" })
            Check(!Lodestone.TryId(bad, out _));
        Check(Lodestone.SearchUrl("A'b Test", "Faerie") ==
              "https://na.finalfantasyxiv.com/lodestone/character/?q=A%27b%20Test&worldname=Faerie");
        var expected = new PublicProfile("A'b Test", "Faerie", "12345");
        var other = Entry.Replace("12345", "67890");
        Check(Lodestone.ParseSearch(Entry + other.Replace("Faerie", "Siren") + Entry, "a'B Test", "faerie") == expected);
        Reject<InvalidOperationException>(() => Lodestone.ParseSearch(Entry + other, "A'b Test", "Faerie"));
        Reject<InvalidOperationException>(() => Lodestone.ParseSearch(Entry, "A'b Tes", "Faerie"));
        Reject<InvalidOperationException>(() => Lodestone.ParseSearch(Entry, "A'b Test", "Siren"));
        Reject<InvalidOperationException>(() => Lodestone.ParseSearch(
            Entry.Replace("entry__world", "unrelated") + other.Replace("entry__name", "other"), "A'b Test", "Faerie"));
        Reject<InvalidOperationException>(() => Lodestone.ParseProfile("<html>Private</html>", "12345"));
        Reject<InvalidOperationException>(() => Lodestone.ParseProfile(Profile, "11111"));
        Check(Lodestone.ParseProfile(Profile + Entry, "12345") == new PublicProfile("Changed Name", "Siren", "12345"));

        var handler = new FixtureHandler(HttpStatusCode.OK, Entry);
        using var client = new Lodestone(handler);
        Reject<ArgumentException>(() => client.LookupAsync("A'b Test", "", default).GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => client.RefreshAsync("12345", new CancellationToken(true)).GetAwaiter().GetResult());
        Check(handler.Calls == 0);
        Check(client.LookupAsync("A'b Test", "Faerie", default).GetAwaiter().GetResult() == expected);
        Reject<InvalidOperationException>(() => client.RefreshAsync("12345", default).GetAwaiter().GetResult());
        Check(handler.Calls == 1);
        foreach (var code in new[] { HttpStatusCode.Redirect, HttpStatusCode.TooManyRequests, HttpStatusCode.Forbidden })
        {
            using var failing = new Lodestone(new FixtureHandler(code, Profile));
            Reject<InvalidOperationException>(() => failing.RefreshAsync("12345", default).GetAwaiter().GetResult());
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Lodestone self-test failed.");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Lodestone should have rejected this input: " + typeof(T).Name);
    }

    private sealed class FixtureHandler(HttpStatusCode status, string html) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.Host == "na.finalfantasyxiv.com" &&
                  request.RequestUri.Scheme == "https" && request.Content == null && !request.Headers.Contains("Cookie"));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(html) });
        }
    }
}
