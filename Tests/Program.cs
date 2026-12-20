using PartyMemo;
using System.Text.Json;

int passed = 0;
void Check(bool valid, string label)
{
    if (!valid) throw new Exception("Failed: " + label);
    passed++;
}
void Reject(Action action, string label)
{
    try { action(); } catch (InvalidDataException) { passed++; return; }
    throw new Exception("Should reject: " + label);
}

LodestoneChecks.Run();
JoinChecks.Run();
Console.WriteLine("PASS party join lookup, confirmation, cancellation and notification checks");
Console.WriteLine("PASS Lodestone URL, HTML, uniqueness, cancellation and network handling tests");
var day = new DateOnly(2026, 12, 20);
var self = new Member("Local Player", "Jenova");
var person = new Member("Example Person", "Siren");
var other = new Member("Example Person", "Faerie");
var a = new Entry(person, string.Concat(Enumerable.Repeat("测试备注 / Unicode\n", 1700)), "12345", true, day);
var b = new Entry(other, "independent", "12346", false, day);
var book = new Book().Edit(null, a).Edit(null, b).Edit(null,new Entry(self,"","",true,day));
var watch = new PartyWatch();
Check(watch.Scan(book,self,[self,other],0).Count==0,"self and disabled");
Check(watch.Scan(book,self,[new("EXAMPLE PERSON","siren"),person],500).Single() == a,"case-insensitive one notice");
Check(watch.Scan(book,self,[person,other],1000).Count==0,"reordering");
Check(watch.Scan(book,self,[],1500).Count==0,"one gap");
Check(watch.Scan(book,self,[person],2000).Count==0,"transient gap");
watch.Scan(book,self,[],4000);
Check(watch.Scan(book,self,[person],4500).Single()==a,"rejoin");
Check(watch.Scan(book with {Enabled=false},self,[person],5000).Count==0,"off");
Check(watch.Scan(book,self,[person],5500).Single()==a,"re-enable");
watch.Reset();
Check(watch.Scan(book,self,[other],6000).Count==0,"same name wrong world");
Check(watch.Scan(book,self,[new("Unknown 01","Jenova"),new("Unknown Name","Siren"),new("Example Person","")],6500).Count==0,"hidden or partial");
var changed = a with { Person = new("Example Renamed", "Lamia") };
var revised = book.Edit(a.Key,changed);
Check(revised.Find(person)==null && revised.Find(changed.Person)?.Note==a.Note && revised.Find(changed.Person)?.LodestoneId=="12345","rename and transfer");
Check(watch.Scan(revised,self,[changed.Person],7000).Single()==changed,"new matching name");
Reject(()=>book.Edit(null, changed),"duplicate ID");
Reject(()=>book.Edit(a.Key, a with {Person=other}),"duplicate same-world entry");
Reject(()=>book.Edit(a.Key, a with {Note=new string('x',Book.NoteBytes+1)}),"oversized");
Reject(()=>book.Edit(a.Key,a with {LodestoneId="test"}),"invalid ID");
Check(Member.ValidName("A'b Test-name") && !Member.ValidName("Unknown 02"),"name validation");
var preview=Preview.FromVisible([
    ("Example Person","\uE0BB Siren [Aether]","第一行\n第二行"),
    ("Example Person","SIREN","duplicate"),
    ("Example Person","Faerie","independent"),
    ("Unknown 02","Jenova",""),
    ("(Character name could not be retrieved.)","Siren",""),
    ("Unconfirmed Player","",""),
    ("Partial Player","Invalid","")],["Siren","Faerie","Jenova"],day);
Check(preview.Rows.Length==2 && preview.Skipped==5,"display-only import filters and duplicates");
var synced = new Book().Import(preview.Rows);
Check(synced.Find(person)?.Note=="第一行\n第二行" && synced.Find(other)?.Note=="independent","native note preservation");
Check(book.Import(preview.Rows).Find(person)==a,"manual note not overwritten");
var appended=book.AppendGameNote(a,preview.Rows[0].Note);
Check(appended.Find(person)!.Note.StartsWith(a.Note) && appended.Find(person)!.Note.EndsWith("第二行"),"note merge");
Check(appended.AppendGameNote(appended.Find(person)!,preview.Rows[0].Note)==appended,"idempotent note merge");
Check(revised.ById("12345")==changed && revised.ById("")==null,"Lodestone linkage across rename");
var both = book.Edit(b.Key,b with {Enabled=true});
watch.Reset();
Check(watch.Scan(both,self,[person,other],8000).Count==2,"two simultaneous alerts");
Check(watch.Scan(both,self,[other,person],8500).Count==0,"no repeats after resort");
var path=Path.Combine(Path.GetTempPath(),"PartyMemo-"+Guid.NewGuid().ToString("N")+".json");
try
{
    var store = new BookFile(path);
    Check(store.Read().Entries.Count==0,"new empty book");
    store.Save(book with { AutoLookup = true });
    Check(store.Read().AutoLookup && store.Read().Find(person)==a,"join setting and Unicode notes survive restart");
    store.Save(revised);
    Check(new BookFile(path+".bak").Read().Find(person)==a,"backup");
    store.Save(book);
    Check(new BookFile(path+".bak").Read().Find(changed.Person)==changed,"rotated backup");
    File.WriteAllText(path,"{}");
    Reject(()=>store.Read(),"damaged file");
    Check(File.ReadAllText(path)=="{}","no recovery overwrite");
}
finally
{
    File.Delete(path);
    File.Delete(path+".bak");
}
var arguments = new Queue<string>(args);
string? historyFile = null, publicId = null;
while (arguments.TryDequeue(out var arg))
{
    if (arg == "--live" && arguments.TryDequeue(out var id) && Lodestone.TryId(id, out var parsed))
        publicId = parsed;
    else if (historyFile == null && !arg.StartsWith("--", StringComparison.Ordinal)) historyFile = arg;
    else throw new ArgumentException("Expected [candidate-file.json] [--live <public-character-ID>]");
}
if (historyFile != null)
{
    var history=JsonSerializer.Deserialize<Candidate[]>(File.ReadAllBytes(historyFile))!;
    Check(history.Length > 0,"non-empty import fixture");
    var imported=new Book().Import(history);
    Check(imported.Entries.Count==history.Length && imported.Entries.Count(e=>e.Enabled)==history.Count(c=>!c.Uncertain),"candidate totals");
    var special=imported.Entries[0] with {Note="private",LodestoneId="89765"};
    var merged=imported.Edit(special.Key,special).Import(history);
    Check(merged.Entries.Count==history.Length && merged.Entries[0]==special,"non-destructive import");
    Check(merged.Entries.All(e=>e.Person.World.Length>0),"all candidates have worlds");
    Check(history.Where(c=>c.Uncertain).All(c=>!c.ToEntry().Enabled),"older entries paused");
}
Console.WriteLine($"PASS {passed} notebook and notification checks");
if(publicId != null)
{
    using var api=new Lodestone();
    var sample=await api.RefreshAsync(publicId,default);
    var rosterMember = new Member(sample.Name, sample.World);
    var past = new Entry(new("Previous Example", "Siren"), "test", sample.Id, true, day);
    var liveBook = new Book { AutoLookup = true }.Edit(null, past);
    using var joins = new JoinLookup((m, ct) => api.LookupAsync(m.Name, m.World, ct), api.RefreshAsync);
    var warnings = new List<JoinAlert>();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    do
    {
        await Task.Delay(250, timeout.Token);
        warnings.AddRange(joins.Scan(liveBook, self, [rosterMember], Environment.TickCount64, api.Ready));
    } while (joins.Get(rosterMember)?.Status is JoinStatus.Queued or JoinStatus.Searching or JoinStatus.Confirming);
    Check(joins.Get(rosterMember)?.Profile == sample, "public round trip");
    Check(warnings.Single() == new JoinAlert(rosterMember, past, false), "public ID links previous record");
    Check(!joins.Scan(liveBook, self, [rosterMember], Environment.TickCount64, api.Ready).Any(), "one alert");
    Console.WriteLine("PASS public party lookup, second profile verification and single linked alert");
}
