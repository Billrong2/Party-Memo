using System.Text.Json;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using NativePartyMember = FFXIVClientStructs.FFXIV.Client.Game.Group.PartyMember;

namespace PartyMemo;

public sealed partial class Plugin : IDalamudPlugin
{
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IPlayerState player;
    private readonly ICondition conditions;
    private readonly IPartyList party;
    private readonly IContextMenu context;
    private readonly INotificationManager notifications;
    private readonly IPluginLog log;
    private readonly IFontHandle? chinese;
    private readonly Dictionary<uint,string> worlds;
    private readonly PartyWatch watch = new();
    private readonly Lodestone lodestone = new();
    private readonly JoinLookup joins;
    private readonly List<Member> members = [];
    private readonly List<IActiveNotification> active = [];
    private Member? owner;
    private BookFile? storage;
    private Book book = new();
    private Candidate[] candidates = [];
    private string failure = "", status = "", partyStatus = "";
    private bool visible;
    private long nextTick;
    private const string Command = "/pmemo";

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IPlayerState player, ICondition conditions, IPartyList party, IDataManager data,
        IContextMenu context, INotificationManager notifications, IPluginLog log)
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        this.player = player;
        this.conditions = conditions;
        this.party = party;
        this.context = context;
        this.notifications = notifications;
        this.log = log;
        joins = new JoinLookup((m, ct) => lodestone.LookupAsync(m.Name, m.World, ct), lodestone.RefreshAsync);
        worlds = data.GetExcelSheet<World>().Where(w => w.IsPublic)
            .ToDictionary(w => w.RowId, w => w.Name.ToString());
        if (!commands.AddHandler(Command, new CommandInfo(OnCommand)
            { HelpMessage = "Open PartyMemo. /pmemo test previews a local warning.", AllowedInMacros = false }))
            throw new InvalidOperationException("The /pmemo command is already in use.");

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc");
        if (File.Exists(path))
        {
            chinese = pi.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddFontFromFile(path, new SafeFontConfig {
                    SizePx = Math.Max(16, UiBuilder.DefaultFontSizePx),
                    GlyphRanges = [0x20, 0xff, 0x2000, 0x206f, 0x3000, 0x303f, 0x4e00, 0x9fff, 0xff01, 0xff60, 0]
                })));
        }
        framework.Update += Update;
        context.OnMenuOpened += AddContextItem;
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenConfigUi += Open;
        pi.UiBuilder.OpenMainUi += Open;
    }

    private void Open() => visible = true;
    private void OnCommand(string cmd, string args)
    {
        if (args.Trim().Equals("test", StringComparison.OrdinalIgnoreCase)) { TestNotice(); return; }
        visible = !visible;
    }

    private string WorldName(uint row) => worlds.GetValueOrDefault(row, "");

    private void Update(IFramework _)
    {
        var now = Environment.TickCount64;
        if (now < nextTick) return;
        nextTick = now + 500;
        try
        {
            active.RemoveAll(n => n.DismissReason != null);
            if (!player.IsLoaded)
            {
                if (owner.HasValue) ChangeOwner(null);
                return;
            }
            if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51]) return;
            var me = new Member(player.CharacterName, WorldName(player.HomeWorld.RowId));
            if (!me.Valid) return;
            if (owner != me) ChangeOwner(me);
            if (storage == null) return;
            if (!ReadParty(me)) return;
            foreach (var hit in watch.Scan(book, me, members, now)) Notice(hit, false);
            var ready = lookup?.IsCompleted != false && lodestone.Ready;
            foreach (var hit in joins.Scan(book, me, members, now, ready)) Notice(hit.Entry, false, hit);
        }
        catch (Exception ex)
        {
            nextTick = now + 5000;
            partyStatus = "队伍数据暂不可用，稍后重试。";
            log.Warning(ex, "PartyMemo could not update the party roster.");
        }
    }

    private void ChangeOwner(Member? who)
    {
        CancelLookup();
        foreach (var n in active) n.DismissNow();
        active.Clear();
        book = new();
        candidates = [];
        gameList = null;
        omittedGame.Clear();
        omittedHistory.Clear();
        storage = null;
        owner = who;
        watch.Reset();
        joins.Reset();
        members.Clear();
        ResetEditor();
        search = failure = status = partyStatus = "";
        page = 0;
        if (who is not { } me) return;
        try
        {
            var file = new BookFile(Path.Combine(pi.GetPluginConfigDirectory(), me + ".json"));
            book = file.Read();
            storage = file;
        }
        catch (Exception ex)
        {
            failure = "无法读取名单，已停止写入以保护原文件。请检查文件或 .bak 备份。";
            log.Error(ex, "Unable to read PartyMemo file. No file was replaced.");
            Open();
            return;
        }
        // Keep optional imports across versioned installs. Support existing developer copies.
        try
        {
            var path = Path.Combine(pi.GetPluginConfigDirectory(), "Personal", me + ".json");
            if (!File.Exists(path))
                path = Path.Combine(pi.AssemblyLocation.DirectoryName!, "Personal", me + ".json");
            if (!File.Exists(path)) return;
            var history = JsonSerializer.Deserialize<Candidate[]>(File.ReadAllBytes(path)) ?? [];
            _ = new Book().Import(history);
            candidates = history;
            if (book.Entries.Count == 0) { page = 3; Open(); }
        }
        catch (Exception ex)
        {
            status = "历史候选文件格式异常，已跳过导入。";
            log.Warning(ex, "Could not read the optional PartyMemo import.");
        }
    }

    private unsafe bool ReadParty(Member me)
    {
        members.Clear();
        // IPartyList only covers GroupManager. Cross-world PF outside instances uses a separate roster.
        var cross = conditions[ConditionFlag.ParticipatingInCrossWorldPartyOrAlliance];
        if (cross)
        {
            var proxy = InfoProxyCrossRealm.Instance();
            if (proxy != null && proxy->LocalPlayerGroupIndex < proxy->CrossRealmGroups.Length)
            {
                ref var group = ref proxy->CrossRealmGroups[proxy->LocalPlayerGroupIndex];
                int size = group.GroupMemberCount;
                if (size > 0 && size <= group.GroupMembers.Length)
                {
                    for (int i = 0; i < size; i++)
                    {
                        ref var m = ref group.GroupMembers[i];
                        if (m.NameOverride.HasValue || m.HomeWorld <= 0) continue;
                        AddMember(new(m.NameString, WorldName((uint)m.HomeWorld)), me);
                    }
                    partyStatus = $"跨服小队 · {members.Count} 位可见队友";
                    return true;
                }
            }
        }
        int count = party.Length;
        if (count > 8 || (cross && count == 0))
        {
            partyStatus = "等待队伍资料";
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            var m = party[i];
            if (m == null || m.Address == 0 || ((NativePartyMember*)m.Address)->NameOverride != null) continue;
            AddMember(new(m.Name.TextValue, WorldName(m.World.RowId)), me);
        }
        partyStatus = count == 0 ? "当前未组队" : $"当前小队 · {members.Count} 位可见队友";
        return true;
    }

    private void AddMember(Member person, Member me)
    {
        if (person.Valid && person.Key != me.Key && !members.Contains(person)) members.Add(person);
    }

    private void AddContextItem(IMenuOpenedArgs args)
    {
        if (storage == null || args.Target is not MenuTargetDefault target) return;
        var member = new Member(target.TargetName, WorldName(target.TargetHomeWorld.RowId));
        if (!member.Valid || member == owner) return;
        var current = owner;
        args.AddMenuItem(new MenuItem {
            Name = "PartyMemo", PrefixChar = 'P',
            OnClicked = _ => { if (current == owner) ShowMember(member); }
        });
    }

    private void TestNotice() => Notice(new Entry(new("Sample Player", "Jenova"),
        "Example only. This does not save a record.", "", true, DateOnly.FromDateTime(DateTime.Today)), true);

    private void Notice(Entry entry, bool test, JoinAlert? identity = null)
    {
        string preview = "";
        if (book.ShowPreview && identity?.Conflict != true && !string.IsNullOrWhiteSpace(entry.Note))
        {
            var singleLine = string.Join(" ", entry.Note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var chunks = new System.Globalization.StringInfo(singleLine);
            preview = "\n" + (chunks.LengthInTextElements <= 110 ? singleLine : chunks.SubstringByTextElements(0, 110) + "...");
        }
        var who = owner;
        var label = test ? "PartyMemo / TEST" : identity switch
        {
            { Conflict: true } => "PartyMemo / Different ID",
            { } => "PartyMemo / Lodestone ID match",
            _ => "PartyMemo / Name match",
        };
        var member = identity?.Person ?? entry.Person;
        var detail = identity switch
        {
            { Conflict: true } => $"{member}\nDifferent Lodestone ID. The saved name may have been reused.",
            { } => $"{member}\nSaved as {entry.Person}",
            _ => member.ToString(),
        };
        var notification = notifications.AddNotification(new Notification {
            Type = NotificationType.Warning, Title = label,
            Content = detail + preview + "\nClick to open PartyMemo.",
            MinimizedText = label + "  " + member, Minimized = false,
            InitialDuration = TimeSpan.FromSeconds(16), RespectUiHidden = true
        });
        notification.Click += _ =>
        {
            if (disposed || who != owner) return;
            if (test) { Open(); status = "测试通知，不会添加角色或发送聊天。"; }
            else if (book.Find(entry.Person) != null) ShowMember(entry.Person);
        };
        active.Add(notification);
    }

    private bool Store(Func<Book> make)
    {
        if (storage == null) return false;
        try
        {
            var update = make();
            storage.Save(update);
            book = update;
            if (!book.AutoLookup || !book.Enabled) joins.Reset();
            return true;
        }
        catch (Exception ex)
        {
            status = ex is InvalidDataException ? ex.Message : "未能保存，原名单未改动。请检查配置目录。";
            if (ex is not InvalidDataException) log.Error(ex, "Could not save PartyMemo.");
            return false;
        }
    }

    private bool disposed;
    public void Dispose()
    {
        disposed = true;
        commands.RemoveHandler(Command);
        framework.Update -= Update;
        context.OnMenuOpened -= AddContextItem;
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenConfigUi -= Open;
        pi.UiBuilder.OpenMainUi -= Open;
        foreach (var n in active) n.DismissNow();
        CancelLookup();
        joins.Dispose();
        lodestone.Dispose();
        chinese?.Dispose();
    }
}
