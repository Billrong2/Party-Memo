using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PartyMemo;

public readonly record struct Member(string Name, string World)
{
    public override string ToString() => Name + "@" + World;
    public static string Clean(string value) => string.Join(' ', value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    public static bool ValidName(string? name) => name is {Length: >= 5 and <= 33}
        && Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z'-]{1,14} [A-Za-z][A-Za-z'-]{1,14}\z", RegexOptions.CultureInvariant)
        && !name.StartsWith("Unknown ", StringComparison.OrdinalIgnoreCase);
    public bool Valid => ValidName(Name) && World is {Length: >= 2 and <= 28}
        && Regex.IsMatch(World, @"\A[A-Za-z][A-Za-z0-9 -]*\z", RegexOptions.CultureInvariant);
    public string Key => ToString().ToUpperInvariant();
}

public sealed record Entry(Member Person, string Note, string LodestoneId, bool Enabled,
                          DateOnly Date, string Origin = "手动添加")
{
    [JsonIgnore] public string Key => Person.Key;
}

public sealed record Candidate(string Name, string World, string Date, bool Uncertain, string Note, bool FromGame = false)
{
    public Entry ToEntry() => new(new Member(Name, World), Note, "", !Uncertain,
        DateOnly.ParseExact(Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        FromGame ? "游戏名单 · 导入于" : Uncertain ? "历史日志 · 待核实" : "历史日志");
}

public sealed record Preview(Candidate[] Rows, int Skipped)
{
    public static Preview FromVisible(IEnumerable<(string Name,string World,string Note)> rows,
                                      IEnumerable<string> worlds, DateOnly date)
    {
        var known = worlds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>();
        var entries = new List<Candidate>();
        int skipped = 0;
        foreach (var (rawName,rawWorld,note) in rows)
        {
            var name = Member.Clean(rawName);
            var world = Regex.Replace(rawWorld, @"\A[\s@\p{Co}]+", "").Split('[',2)[0].Trim();
            var who = new Member(name,world);
            if (!who.Valid || !known.TryGetValue(world, out var home) || !seen.Add(who.Key))
            {
                skipped++;
                continue;
            }
            entries.Add(new(name,home,date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
                false,note.Trim(),true));
        }
        return new(entries.ToArray(),skipped);
    }
}

public sealed record Book
{
    public int Version { get; init; } = 1;
    public bool Enabled { get; init; } = true;
    public bool AutoLookup { get; init; }
    public bool ShowPreview { get; init; }
    public List<Entry> Entries { get; init; } = [];
    public const int NoteBytes = 65535;

    public Entry? Find(Member who) => Entries.Find(e =>
        e.Person.Name.Equals(who.Name, StringComparison.OrdinalIgnoreCase) &&
        e.Person.World.Equals(who.World, StringComparison.OrdinalIgnoreCase));
    public Entry? ById(string id) => id.Length == 0 ? null : Entries.Find(e => e.LodestoneId == id);

    public Book AppendGameNote(Entry existing, string note)
    {
        if (string.IsNullOrWhiteSpace(note) || existing.Note.Contains(note, StringComparison.Ordinal)) return this;
        var combined = existing.Note.Length == 0 ? note : existing.Note + "\n\n[游戏备注]\n" + note;
        return Edit(existing.Key, existing with { Note = combined });
    }

    public void Validate()
    {
        if (Version != 1 || Entries == null) throw new InvalidDataException("名单版本或格式异常。");
        var keys = new HashSet<string>();
        var ids = new HashSet<string>();
        foreach (var entry in Entries)
        {
            if (entry == null || !entry.Person.Valid || entry.Note is null || entry.Origin is null || entry.LodestoneId is null
                || entry.Note.Contains('\0') || System.Text.Encoding.UTF8.GetByteCount(entry.Note) > NoteBytes)
                throw new InvalidDataException("请检查角色名、母服和备忘录长度。");
            if (!keys.Add(entry.Key)) throw new InvalidDataException("名单中已有该角色，请打开原记录编辑。");
            if (entry.LodestoneId.Length == 0) continue;
            if (!Lodestone.TryId(entry.LodestoneId, out var id) || id != entry.LodestoneId)
                throw new InvalidDataException("Lodestone ID 无效。");
            if (!ids.Add(id)) throw new InvalidDataException("这个 Lodestone ID 已绑定另一条记录，请按 ID 搜索核对。");
        }
    }

    public Book Edit(string? oldKey, Entry value)
    {
        var copy = new List<Entry>(Entries);
        if (oldKey == null) copy.Insert(0, value);
        else
        {
            var i = copy.FindIndex(e => e.Key == oldKey);
            if (i < 0) throw new InvalidDataException("原记录已更改，请重新打开。");
            copy[i] = value;
        }
        var updated = this with { Entries = copy };
        updated.Validate();
        return updated;
    }

    public Book Import(IEnumerable<Candidate> items)
    {
        var keys = Entries.Select(e => e.Key).ToHashSet();
        var copy = new List<Entry>(Entries);
        foreach (var row in items)
        {
            var entry = row.ToEntry();
            if (keys.Add(entry.Key)) copy.Add(entry);
        }
        var result = this with { Entries = copy };
        result.Validate();
        return result;
    }
}

// Separate each character's notebook. Never overwrite an unreadable book on startup.
public sealed class BookFile(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public Book Read()
    {
        if (!File.Exists(path))
        {
            if (File.Exists(path + ".bak")) throw new InvalidDataException("名单文件缺失，已保留 .bak 备份。");
            return new Book();
        }
        using var file = File.OpenRead(path);
        using var json = JsonDocument.Parse(file);
        if (!json.RootElement.TryGetProperty("Entries", out _) || !json.RootElement.TryGetProperty("Version", out _))
            throw new InvalidDataException("无法识别名单格式。");
        var result = json.Deserialize<Book>(Options) ?? throw new InvalidDataException("名单为空。");
        result.Validate();
        return result;
    }

    public void Save(Book book)
    {
        book.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, book, Options);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

// Key by the character's visible name and home world, never by account identifiers.
public sealed class PartyWatch
{
    private readonly Dictionary<string, long> seen = [];
    public void Reset() => seen.Clear();

    public List<Entry> Scan(Book book, Member owner, IReadOnlyCollection<Member> members, long now)
    {
        var result = new List<Entry>();
        var here = new HashSet<string>();
        foreach (var member in members)
        {
            if (!member.Valid || member.Key == owner.Key || !here.Add(member.Key)) continue;
            var entry = book.Find(member);
            if (!book.Enabled || entry?.Enabled != true) continue;
            if (!seen.ContainsKey(member.Key)) result.Add(entry);
            seen[member.Key] = now;
        }
        foreach (var key in seen.Keys.ToArray())
        {
            if (!book.Enabled || !book.Entries.Any(e => e.Enabled && e.Key == key)
                || (!here.Contains(key) && now - seen[key] >= 1800)) seen.Remove(key);
        }
        return result;
    }
}
