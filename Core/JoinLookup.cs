using System.Net.Http;

namespace PartyMemo;

public enum JoinStatus { Queued, Searching, Confirming, Verified, Unavailable, Conflict }

public sealed class JoinState
{
    public JoinStatus Status { get; internal set; }
    public PublicProfile? Profile { get; internal set; }
    public string Message { get; internal set; } = "";
    internal PublicProfile? Candidate;
    internal long LastSeen;
    internal int Retries;
}

public sealed record JoinAlert(Member Person, Entry Entry, bool Conflict);

// All state is updated on the framework thread. Background tasks only read public pages.
public sealed class JoinLookup(
    Func<Member, CancellationToken, Task<PublicProfile>> search,
    Func<string, CancellationToken, Task<PublicProfile>> refresh) : IDisposable
{
    private readonly Dictionary<string, JoinState> roster = [];
    private Member? owner;
    private Member current;
    private CancellationTokenSource? cancel;
    private Task<PublicProfile>? request;

    public JoinState? Get(Member member) => roster.GetValueOrDefault(member.Key);

    private void StopRequest()
    {
        if (request != null)
        {
            cancel?.Cancel();
            _ = request.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        request = null;
        cancel?.Dispose();
        cancel = null;
    }

    public void Reset()
    {
        StopRequest();
        roster.Clear();
        owner = null;
    }

    public void Dispose() => Reset();

    public List<JoinAlert> Scan(Book book, Member me, IReadOnlyCollection<Member> members, long now,
                                bool ready = true)
    {
        var alerts = new List<JoinAlert>();
        if (!book.Enabled || !book.AutoLookup || !me.Valid)
        {
            if (owner != null) Reset();
            return alerts;
        }
        if (owner != me) { Reset(); owner = me; }

        var here = new Dictionary<string, Member>();
        foreach (var member in members)
        {
            if (!member.Valid || member.Key == me.Key || !here.TryAdd(member.Key, member)) continue;
            if (!roster.TryGetValue(member.Key, out var state)) roster[member.Key] = state = new();
            state.LastSeen = now;
        }

        foreach (var (key, state) in roster.ToArray())
        {
            if (here.ContainsKey(key) || now - state.LastSeen < 1800) continue;
            if (request != null && current.Key == key) StopRequest();
            roster.Remove(key);
        }

        if (request is { IsCompleted: true } done && here.ContainsKey(current.Key))
        {
            request = null;
            cancel?.Dispose();
            cancel = null;
            var state = roster[current.Key];
            try
            {
                var result = done.GetAwaiter().GetResult();
                Resolve(book, current, state, result, alerts);
            }
            catch (Exception ex)
            {
                var transient = ex is TimeoutException or LodestoneBusyException || ex.InnerException is HttpRequestException;
                if (transient && state.Retries++ == 0)
                    state.Status = JoinStatus.Queued;
                else
                    Unavailable(state, ex is InvalidOperationException or TimeoutException ? ex.Message : "官网暂时无法核实。");
            }
        }

        if (request != null || !ready) return alerts;
        // Confirm possible matches first. Never query an absent member or a stored list in bulk.
        var next = roster.Where(p => p.Value.Status == JoinStatus.Queued && here.ContainsKey(p.Key))
                         .OrderByDescending(p => p.Value.Candidate != null)
                         .ThenBy(p => p.Value.Retries).FirstOrDefault();
        if (next.Value == null) return alerts;
        current = here[next.Key];
        cancel = new CancellationTokenSource();
        var candidate = next.Value.Candidate;
        next.Value.Status = candidate == null ? JoinStatus.Searching : JoinStatus.Confirming;
        try
        {
            request = candidate == null ? search(current, cancel.Token) : refresh(candidate.Id, cancel.Token);
        }
        catch (Exception ex) { request = Task.FromException<PublicProfile>(ex); }
        return alerts;
    }

    private static void Unavailable(JoinState state, string text)
    {
        state.Status = JoinStatus.Unavailable;
        state.Candidate = null;
        state.Profile = null;
        state.Message = text;
    }

    private static void Resolve(Book book, Member member, JoinState state, PublicProfile result, List<JoinAlert> alerts)
    {
        if (new Member(result.Name, result.World).Key != member.Key ||
            !Lodestone.TryId(result.Id, out var id) || id != result.Id ||
            (state.Candidate != null && state.Candidate.Id != id))
        {
            Unavailable(state, "官网搜索与主页不一致，未确认身份。");
            return;
        }

        var local = book.Find(member);
        var linked = book.ById(id);
        var moved = linked != null && linked.Key != member.Key;
        var conflict = local is { LodestoneId.Length: > 0 } && local.LodestoneId != id;
        if ((moved || conflict) && state.Candidate == null)
        {
            state.Candidate = result;
            state.Status = JoinStatus.Queued;
            state.Retries = 0;
            return;
        }

        state.Profile = result;
        state.Candidate = null;
        state.Status = conflict ? JoinStatus.Conflict : JoinStatus.Verified;
        // An unchanged name is already handled by PartyWatch. Never rewrite a player's record here.
        if (moved && linked!.Enabled) alerts.Add(new(member, linked, false));
        else if (conflict && local!.Enabled) alerts.Add(new(member, local, true));
    }
}
