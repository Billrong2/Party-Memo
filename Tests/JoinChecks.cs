namespace PartyMemo;

public static class JoinChecks
{
    public static void Run()
    {
        var self = new Member("Local Player", "Jenova");
        var old = new Member("Past Name", "Siren");
        var current = new Member("New Name", "Lamia");
        var entry = new Entry(old, "local only", "12345", true, new DateOnly(2026, 1, 1));
        var book = new Book { AutoLookup = true }.Edit(null, entry);
        var profile = new PublicProfile(current.Name, current.World, entry.LodestoneId);
        var calls = new List<string>();
        var searchResult = profile;
        var detail = profile;
        using var lookup = new JoinLookup(
            (person, _) => { calls.Add(person.Key); return Task.FromResult(searchResult); },
            (id, _) => { calls.Add(id); return Task.FromResult(detail); });

        long now = 0;
        List<JoinAlert> Poll(Book b, Member person)
        {
            var alerts = new List<JoinAlert>();
            for (var i = 0; i < 6; i++)
                alerts.AddRange(lookup.Scan(b, self, [person], now += 500));
            return alerts;
        }

        Check(!new Book().AutoLookup, "opt in per notebook");
        lookup.Scan(book with { AutoLookup = false }, self, [current], now += 500);
        lookup.Scan(book with { Enabled = false }, self, [current], now += 500);
        lookup.Scan(book, self, [self, new("Unknown Name", "Siren"), new("Bad Name", "")], now += 500);
        Check(calls.Count == 0, "disabled, self and hidden members skipped");
        lookup.Scan(book, self, [current, current], now += 500, false);
        Check(calls.Count == 0 && lookup.Get(current)?.Status == JoinStatus.Queued, "wait for request budget");
        var match = Poll(book, current).Single();
        Check(match.Person == current && match.Entry == entry && !match.Conflict, "renamed and transferred");
        Check(calls.SequenceEqual([current.Key, entry.LodestoneId]), "search then confirm once");
        Check(lookup.Get(current)?.Profile == profile && lookup.Get(current)?.Status == JoinStatus.Verified,
            "confirmed profile available for display");
        Check(book.Find(old) == entry && book.Find(current) == null, "no silent changes to saved records");

        lookup.Scan(book, self, [], now += 500);
        Check(Poll(book, current).Count == 0 && calls.Count == 2, "short roster gap");
        lookup.Scan(book, self, [], now += 2500);
        Check(Poll(book, current).Count == 1 && calls.Count == 4, "check again after leaving");

        lookup.Reset();
        calls.Clear();
        searchResult = new PublicProfile(old.Name, old.World, entry.LodestoneId);
        Check(Poll(book, old).Count == 0 && calls.SequenceEqual([old.Key]), "no duplicate local alert");
        lookup.Reset();
        detail = searchResult = searchResult with { Id = "98765" };
        var conflict = Poll(book, old).Single();
        Check(conflict.Conflict && conflict.Entry == entry && lookup.Get(old)?.Status == JoinStatus.Conflict,
            "same name and world with a different ID");

        lookup.Reset();
        calls.Clear();
        searchResult = profile with { Id = "56789" };
        Check(Poll(book, current).Count == 0 && calls.SequenceEqual([current.Key])
            && lookup.Get(current)?.Status == JoinStatus.Verified, "unlisted member");
        lookup.Reset();
        searchResult = detail = profile;
        var paused = book.Edit(entry.Key, entry with { Enabled = false });
        Check(Poll(paused, current).Count == 0, "paused record stays silent");
        lookup.Reset();
        detail = profile with { World = "Faerie" };
        Check(Poll(book, current).Count == 0, "inconsistent profile cannot confirm a match");

        using var failed = new JoinLookup(
            (_, _) => Task.FromException<PublicProfile>(new InvalidOperationException("No unique result")),
            (_, _) => throw new Exception("Failed search should not trigger a profile request."));
        for (int i = 0; i < 3; i++)
            Check(failed.Scan(book, self, [current], now += 500).Count == 0, "failed search stays silent");
        Check(failed.Get(current)?.Status == JoinStatus.Unavailable, "failure visible in roster");

        var group = Enumerable.Range(0, 7).Select(i => new Member("Player " + (char)('A' + i) + "a", "Faerie")).ToArray();
        var requests = new List<string>();
        using var queue = new JoinLookup((m, _) =>
        {
            requests.Add(m.Key);
            return Task.FromResult(new PublicProfile(m.Name, m.World, (60000 + requests.Count).ToString()));
        }, (_, _) => throw new Exception("Unexpected follow-up"));
        for (int i = 0; i < 24; i++)
        {
            var result = queue.Scan(book, self, i % 2 == 0 ? group : group.Reverse().ToArray(), now += 500, i % 3 == 0);
            Check(result.Count == 0 && requests.Count <= i / 3 + 1, "request budget for full party");
        }
        Check(requests.SequenceEqual(group.Select(m => m.Key)) &&
            group.All(m => queue.Get(m)?.Status == JoinStatus.Verified), "one search per member despite reordering");

        foreach (var scenario in new[] { "disabled", "owner changed", "left party", "reset" })
        {
            var pending = new TaskCompletionSource<PublicProfile>();
            CancellationToken token = default;
            using var delayed = new JoinLookup(
                (_, ct) => { token = ct; return pending.Task; },
                (_, _) => throw new Exception("Stale lookup should not be confirmed."));
            delayed.Scan(book, self, [current], now += 500);
            Check(token.CanBeCanceled, "request accepts cancellation");
            switch (scenario)
            {
                case "disabled": delayed.Scan(book with { AutoLookup = false }, self, [current], now += 500); break;
                case "owner changed": delayed.Scan(book, old, [], now += 500); break;
                case "left party": delayed.Scan(book, self, [], now += 2500); break;
                default: delayed.Reset(); break;
            }
            Check(token.IsCancellationRequested && delayed.Get(current) == null, "discard when " + scenario);
            pending.SetResult(profile);
            Check(delayed.Scan(book, self, [], now += 500).Count == 0, "ignore late result when " + scenario);
        }
    }

    private static void Check(bool valid, string label)
    {
        if (!valid) throw new Exception("Join lookup check failed: " + label);
    }
}
