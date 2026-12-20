using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace PartyMemo;

public sealed record PublicProfile(string Name, string World, string Id);

internal sealed class LodestoneBusyException(string message) : InvalidOperationException(message);

/// <summary>Only public character pages, with a shared request budget for manual and party lookups.</summary>
public sealed class Lodestone : IDisposable
{
    private const string Root = "https://na.finalfantasyxiv.com/lodestone/character/";
    private readonly HttpClient http;
    private readonly object throttle = new();
    private long nextRequest;
    private bool busy;

    public Lodestone() : this(new HttpClientHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
    }) { }

    internal Lodestone(HttpMessageHandler handler)
    {
        http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PartyMemo/1.1");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html");
    }

    public void Dispose() => http.Dispose();

    internal bool Ready
    {
        get { lock (throttle) return !busy && Environment.TickCount64 >= nextRequest; }
    }

    internal async Task<PublicProfile> ManualAsync(string name, string world, string? id, CancellationToken token)
    {
        while (!Ready) await Task.Delay(150, token).ConfigureAwait(false);
        return await (id == null ? LookupAsync(name, world, token) : RefreshAsync(id, token))
            .ConfigureAwait(false);
    }

    private static Regex Pattern(string pattern) => new(pattern,
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant |
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(750));

    // Never send the pasted URL itself. Only its validated, public numeric ID is reused.
    private static readonly Regex ProfileId = Pattern(
        @"\A(?:([0-9]+)|https://(?:na|eu|de|fr|jp)\.finalfantasyxiv\.com(?::443)?/lodestone/character/([0-9]+)/?(?:[?#][^\s]*)?)\z");

    public static bool TryId(string input, out string id)
    {
        id = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048) return false;
        var match = ProfileId.Match(input.Trim());
        if (!match.Success) return false;
        id = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).TrimStart('0');
        return id.Length > 0;
    }

    public static string ProfileUrl(string id) => TryId(id, out var normalized)
        ? Root + normalized + "/"
        : throw new ArgumentException("请输入有效的 Lodestone 角色编号或官方角色主页链接。");

    public static string SearchUrl(string name, string world) =>
        Root + "?q=" + Uri.EscapeDataString(Clean(name)) +
        (string.IsNullOrWhiteSpace(world) ? "" : "&worldname=" + Uri.EscapeDataString(Clean(world)));

    private static readonly Regex Character = Pattern(@"\A[A-Za-z'-]+ [A-Za-z'-]+\z");
    private static readonly Regex WorldName = Pattern(@"\A[A-Za-z]+\z");

    public async Task<PublicProfile> LookupAsync(string name, string world, CancellationToken token)
    {
        name = Clean(name);
        world = Clean(world);
        if (!Valid(name, world)) throw new ArgumentException("请填写角色全名和母服，如 First Last 和 Faerie。");
        var page = await ReadAsync(SearchUrl(name, world), token).ConfigureAwait(false);
        return ParseSearch(page, name, world);
    }

    public async Task<PublicProfile> RefreshAsync(string id, CancellationToken token)
    {
        var url = ProfileUrl(id);
        var page = await ReadAsync(url, token).ConfigureAwait(false);
        return ParseProfile(page, id);
    }

    private async Task<string> ReadAsync(string url, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (throttle)
        {
            if (busy || Environment.TickCount64 < nextRequest)
                throw new LodestoneBusyException("查询进行中或间隔太短，请稍后再试。");
            busy = true;
            nextRequest = Environment.TickCount64 + 2000;
        }
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1);
                lock (throttle) nextRequest = Environment.TickCount64 + (long)Math.Max(2000, delay.TotalMilliseconds);
                throw new LodestoneBusyException("Lodestone 限制了查询频率，请稍后再试。");
            }
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                lock (throttle) nextRequest = Environment.TickCount64 + 60000;
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("角色不存在、未公开，或 Lodestone 拒绝访问。");
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode >= 500)
                {
                    lock (throttle) nextRequest = Environment.TickCount64 + 15000;
                    throw new LodestoneBusyException("Lodestone 暂时不可用，请稍后再试。");
                }
                throw new InvalidOperationException($"Lodestone 暂时无法查询（HTTP {(int)response.StatusCode}）。");
            }
            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Lodestone 查询超时，请稍后再试。");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("无法读取 Lodestone，请检查网络或稍后再试。", ex);
        }
        finally
        {
            lock (throttle) busy = false;
        }
    }

    // A result and the profile header each contain one link enclosing both fields.
    // Match inside a single link so an incomplete result cannot borrow its neighbor's world.
    private static readonly Regex Links = Pattern(@"<a\b([^>]*)>(.*?)</a\s*>");
    private static readonly Regex Paragraphs = Pattern(@"<p\b([^>]*)>(.*?)</p\s*>");
    private static readonly Regex Attributes = Pattern("""(?:^|\s)(href|class)\s*=\s*(?:"([^"]*)"|'([^']*)')""");
    private static readonly Regex Tags = Pattern("<[^>]*>");
    private static readonly Regex Spaces = Pattern(@"\s+");
    private static string Clean(string text) => Spaces.Replace(text ?? "", " ").Trim();
    private static bool Valid(string name, string world) =>
        name.Length is >= 3 and <= 32 && world.Length is >= 1 and <= 32 && Character.IsMatch(name) && WorldName.IsMatch(world);

    private static string Attribute(string attributes, string key)
    {
        foreach (Match m in Attributes.Matches(attributes))
            if (m.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase))
                return WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
        return "";
    }

    private static bool HasClass(string attributes, string expected) =>
        Clean(Attribute(attributes, "class")).Split(' ').Contains(expected, StringComparer.Ordinal);

    private static IEnumerable<PublicProfile> Cards(string html, string prefix)
    {
        foreach (Match link in Links.Matches(html))
        {
            var attrs = link.Groups[1].Value;
            if (!HasClass(attrs, prefix + "__link")) continue;
            var href = Attribute(attrs, "href");
            if (href.StartsWith("/lodestone/character/", StringComparison.Ordinal))
                href = "https://na.finalfantasyxiv.com" + href;
            if (!href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !TryId(href, out var id)) continue;
            string name = "", world = "";
            foreach (Match field in Paragraphs.Matches(link.Groups[2].Value))
            {
                var css = field.Groups[1].Value;
                var text = Clean(WebUtility.HtmlDecode(Tags.Replace(field.Groups[2].Value, "")));
                if (HasClass(css, prefix + "__name")) name = text;
                if (HasClass(css, prefix + "__world")) world = text.Split('[', 2)[0].Trim();
            }
            if (Valid(name, world)) yield return new PublicProfile(name, world, id);
        }
    }

    internal static PublicProfile ParseSearch(string html, string name, string world) =>
        Single(Cards(html, "entry").Where(p =>
            p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.World.Equals(world, StringComparison.OrdinalIgnoreCase)));

    internal static PublicProfile ParseProfile(string html, string id)
    {
        if (!TryId(id, out var normalized)) throw new ArgumentException("角色编号无效。");
        return Single(Cards(html, "frame__chara").Where(p => p.Id == normalized));
    }

    private static PublicProfile Single(IEnumerable<PublicProfile> matches)
    {
        var found = matches.Distinct().Take(2).ToArray();
        return found.Length switch
        {
            1 => found[0],
            0 => throw new InvalidOperationException("未找到匹配的公开角色。请核对姓名、母服或主页，角色也可能未公开。"),
            _ => throw new InvalidOperationException("有多个匹配结果，请改用确认过的角色主页链接。"),
        };
    }
}
