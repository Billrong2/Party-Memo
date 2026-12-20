using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Utility;

namespace PartyMemo;

public sealed partial class Plugin
{
    private static readonly Vector4 Mint = new(0.45f, 0.88f, 0.78f, 1);
    private static readonly Vector4 Gold = new(1.0f, 0.76f, 0.40f, 1);
    private static readonly Vector4 Warning = new(1.0f, 0.54f, 0.45f, 1);
    private static readonly Vector4 Muted = new(0.68f, 0.72f, 0.79f, 1);
    private static readonly Vector4 Accent = new(0.11f, 0.39f, 0.38f, 1);
    private static float S => ImGuiHelpers.GlobalScale;
    private int page;
    private string search = "";
    private string name = "", world = "", note = "", id = "";
    private bool enabled = true, dirty, deleting;
    private Entry? original;
    private Member? pending;
    private PublicProfile? found;
    private Task<PublicProfile>? lookup;
    private CancellationTokenSource? cancel;
    private readonly HashSet<string> omittedGame = [], omittedHistory = [];
    private string searchError = "";

    private void ResetEditor()
    {
        CancelLookup();
        original = null;
        pending = null;
        name = world = note = id = status = "";
        enabled = true;
        deleting = dirty = false;
    }

    private void ShowMember(Member member)
    {
        Open();
        if (dirty)
        {
            if (new Member(name,world) == member) return;
            pending = member;
            return;
        }
        ResetEditor();
        page = page == 1 && members.Any(m => m.Key == member.Key) ? 1 : 0;
        if (!member.Valid) return;
        original = book.Find(member);
        name = original?.Person.Name ?? member.Name;
        world = original?.Person.World ?? member.World;
        enabled = original?.Enabled ?? true;
        note = original?.Note ?? "";
        id = original?.LodestoneId ?? "";
    }

    private void Draw()
    {
        if (!visible) return;
        using var font = chinese?.Push();
        ImGui.SetNextWindowSize(new Vector2(870, 610) * S, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(760,510) * S, new Vector2(float.MaxValue));
        var show = ImGui.Begin("PartyMemo   |   组队备忘录###PartyMemo.Main", ref visible);
        try
        {
            if (!show) return;
            if (storage == null || owner == null)
            {
                ImGui.TextWrapped(failure.Length > 0 ? failure : "等待角色登录…");
                return;
            }
            ImGui.TextColored(Mint, owner.Value.ToString());
            ImGui.SameLine(); ImGui.TextColored(Muted, "  /  " + partyStatus);
            ImGui.SameLine();
            var watchOn = book.Enabled;
            if (ImGui.Checkbox("入队提醒", ref watchOn)) Store(() => book with { Enabled = watchOn });
            ImGui.SameLine();
            var preview = book.ShowPreview;
            if (ImGui.Checkbox("通知显示备注", ref preview)) Store(() => book with { ShowPreview = preview });
            ImGui.SameLine();
            if (ImGui.SmallButton("测试通知")) TestNotice();
            var autoLookup = book.AutoLookup;
            if (ImGui.Checkbox("入队查 Lodestone", ref autoLookup)) Store(() => book with { AutoLookup = autoLookup });
            ImGui.SameLine();
            ImGui.TextColored(Muted, !book.Enabled ? "入队提醒已关闭，自动查询暂停" :
                book.AutoLookup ? "只向官网查询可见队友的姓名、母服和角色 ID" : "开启后可用官网 ID 核对改名和转服");
            ImGui.Spacing();
            if (Button($"名单  {book.Entries.Count}###list", page == 0)) page = 0;
            ImGui.SameLine();
            if (Button($"当前队伍  {members.Count}###party", page == 1)) page = 1;
            ImGui.SameLine();
            if (Button("游戏导入", page == 3)) { page = 3; status = ""; }
            if (candidates.Length != 0)
            {
                ImGui.SameLine();
                if (Button("历史导入", page == 2)) { page = 2; status = ""; }
            }
            ImGui.SameLine();
            if (ImGui.Button("+ 新增")) ShowMember(new Member("", ""));
            ImGui.SameLine();
            ImGui.TextColored(Muted, "只在本机提醒，不自动踢人");
            ImGui.Separator();
            if (pending is { } selected)
            {
                ImGui.TextColored(Gold, "有未保存的编辑。");
                ImGui.SameLine();
                if (ImGui.Button("放弃编辑并切换")) { dirty = false; ShowMember(selected); }
                ImGui.SameLine();
                if (ImGui.Button("继续编辑")) { pending = null; page = 0; }
            }
            if (status != "") ImGui.TextWrapped(status);
            if (page is 2 or 3) { DrawImport(); return; }
            if (ImGui.BeginChild("People", new Vector2(285 * S, 0), true)) DrawList();
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("Details", Vector2.Zero, false)) DrawEditor();
            ImGui.EndChild();
        }
        finally { ImGui.End(); }
    }

    private static bool Button(string text, bool highlight)
    {
        if (highlight) ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        var clicked = ImGui.Button(text);
        if (highlight) ImGui.PopStyleColor();
        return clicked;
    }

    private void DrawList()
    {
        if (page == 0)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", "搜索角色、母服、备注或 ID", ref search, 240);
            ImGui.TextColored(Muted, $"已启用 {book.Entries.Count(e => e.Enabled)} / {book.Entries.Count}");
        }
        else ImGui.TextColored(Muted, book.Enabled && book.AutoLookup ? "Lodestone · 按入队顺序核对" : "选择队友以查看或新建备注");
        ImGui.Separator();
        var index = book.Entries.ToDictionary(e => e.Key);
        var people = page == 1 ? members.ToArray() : book.Entries.Where(Matches)
            .OrderByDescending(e => members.Contains(e.Person)).Select(e => e.Person).ToArray();
        if (people.Length == 0) ImGui.TextWrapped(page == 1 ? "暂无可见队友。" : "没有匹配记录。可右键角色选择 PartyMemo，或点击新增。");
        foreach (var person in people)
        {
            var entry = index.GetValueOrDefault(person.Key);
            var inParty = members.Any(m => m.Key == person.Key);
            ImGui.PushID(person.Key);
            if (ImGui.Selectable(person.Name, original?.Key == person.Key || (name == person.Name && world == person.World)))
                ShowMember(person);
            if (page == 1 && joins.Get(person) is { } state)
            {
                var (color, label) = JoinBadge(state);
                ImGui.TextColored(color, $"   {person.World}  ·  {label}");
            }
            else
                ImGui.TextColored(inParty && entry?.Enabled == true ? Gold : Muted,
                    "   " + person.World + (entry == null ? "  ·  未记录" : !entry.Enabled ? "  ·  已停用" : inParty ? "  ·  在队中" : "")
                    + (entry?.LodestoneId.Length > 0 ? "   /   ID" : ""));
            ImGui.Separator();
            ImGui.PopID();
        }
    }

    private (Vector4, string) JoinBadge(JoinState state) => state.Status switch
    {
        JoinStatus.Queued => (Muted, "排队中"),
        JoinStatus.Searching => (Muted, "查询中"),
        JoinStatus.Confirming => (Gold, "复核主页"),
        JoinStatus.Unavailable => (Gold, "未能核实"),
        JoinStatus.Conflict => (Warning, "同名 ID 不同"),
        _ when state.Profile != null && book.ById(state.Profile.Id) is { } linked
            => linked.Enabled ? (Warning, "ID 命中") : (Gold, "命中 · 已停用"),
        _ => (Mint, "ID 未命中"),
    };

    private void DrawJoinResult()
    {
        var person = new Member(name, world);
        if (!person.Valid || !members.Any(m => m.Key == person.Key) || joins.Get(person) is not { } state) return;
        var (color, label) = JoinBadge(state);
        ImGui.TextColored(color, "入队核对  ·  " + label);
        if (state.Profile is { } profile)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted("ID " + profile.Id);
            if (book.ById(profile.Id) is { } linked && linked.Key != person.Key)
            {
                ImGui.TextColored(Gold, $"原记录  {linked.Person}");
                ImGui.SameLine();
                if (ImGui.SmallButton("查看原备注")) ShowMember(linked.Person);
            }
            else if (state.Status == JoinStatus.Conflict)
                ImGui.TextWrapped("当前角色和同名记录的 ID 不一致，请勿直接套用旧备注。");
            else if (id.Trim().Length == 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("填入查询到的 ID"))
                {
                    CancelLookup();
                    id = profile.Id;
                    dirty = true;
                    deleting = false;
                    status = "已填入官网 ID，点击保存后生效。";
                }
            }
        }
        else if (state.Message.Length > 0) ImGui.TextWrapped(state.Message);
    }

    private bool Matches(Entry e)
    {
        var q = search.Trim();
        return q.Length == 0 || e.Person.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.Note.Contains(q, StringComparison.OrdinalIgnoreCase) || e.LodestoneId.Contains(q, StringComparison.Ordinal);
    }

    private void DrawEditor()
    {
        ImGui.TextColored(Mint, original == null ? "新增角色" : original.Person.ToString());
        ImGui.SameLine();
        ImGui.TextColored(Muted, original == null ? "填写完整姓名与母服" : $"{original.Origin}  ·  {original.Date:yyyy-MM-dd}");
        ImGui.Spacing();
        float field = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(field * .56f);
        var changed = ImGui.InputTextWithHint("##name", "角色全名  First Last", ref name, 80);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        changed |= ImGui.InputTextWithHint("##world", "母服  Home World", ref world, 50);
        ImGui.SetNextItemWidth(-1);
        changed |= ImGui.InputTextWithHint("##id", "Lodestone ID 或官方角色主页链接（可选）", ref id, 2050);
        if (changed) { dirty = true; CancelLookup(); deleting = false; status = ""; }
        DrawJoinResult();
        DrawLodestone();
        ImGui.Spacing();
        if (ImGui.Checkbox("此人入队时提醒", ref enabled)) dirty = true;
        ImGui.SameLine();
        ImGui.TextColored(Muted, "备注仅保存在本机");
        ImGui.TextUnformatted("详细备忘录");
        ImGui.SameLine();
        ImGui.TextColored(Muted, $"  {Encoding.UTF8.GetByteCount(note):N0} / {Book.NoteBytes:N0} UTF-8 字节");
        var available = Math.Max(135 * S, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2.25f);
        if (ImGui.InputTextMultiline("##note", ref note, Book.NoteBytes + 1, new Vector2(-1,available))) dirty = true;
        if (Button(dirty ? "保存修改 *" : "保存", true)) SaveEditor();
        ImGui.SameLine();
        if (ImGui.Button("撤销编辑")) { var prior = original; ResetEditor(); if (prior != null) ShowMember(prior.Person); }
        ImGui.SameLine();
        if (ImGui.Button("追加日期"))
        {
            var add = (note.Length > 0 ? "\n" : "") + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  ";
            if (Encoding.UTF8.GetByteCount(note + add) <= Book.NoteBytes) { note += add; dirty = true; }
        }
        if (original == null) return;
        ImGui.SameLine();
        if (!deleting) { if (ImGui.Button("删除…")) deleting = true; }
        else
        {
            if (ImGui.Button("确认删除记录") && Store(() => book with {
                Entries = book.Entries.Where(e => e.Key != original.Key).ToList() }))
            {
                ResetEditor();
                status = "已从本地名单删除。";
            }
            ImGui.SameLine(); if (ImGui.Button("取消")) deleting = false;
        }
    }

    private void SaveEditor()
    {
        string key = "";
        if (id.Trim() != "" && !Lodestone.TryId(id, out key)) { status = "请检查 Lodestone ID 或粘贴官方角色主页链接。"; return; }
        var canonical = worlds.Values.FirstOrDefault(w => w.Equals(world.Trim(),StringComparison.OrdinalIgnoreCase));
        if (canonical == null) { status = "找不到这个母服，请填写服务器名，例如 Jenova。"; return; }
        var person = new Member(Member.Clean(name), canonical);
        if (!person.Valid || owner?.Key == person.Key) { status = "请填写其他玩家的完整角色名。"; return; }
        var row = new Entry(person, note, key, enabled, original?.Date ?? DateOnly.FromDateTime(DateTime.Today),
            original?.Origin ?? "手动添加");
        if (!Store(() => book.Edit(original?.Key, row))) return;
        dirty = false;
        ShowMember(person);
        status = "已保存到本地名单。";
    }

    private void DrawImport()
    {
        var fromGame = page == 3;
        var omitted = fromGame ? omittedGame : omittedHistory;
        if (fromGame)
        {
            ImGui.TextColored(Mint, "先输入 /blist 打开游戏黑名单，等姓名和备注加载后再点读取。");
            ImGui.TextWrapped("仅预览当前游戏窗口的姓名、母服和备注。核对并导入后再决定是否手动解除游戏屏蔽。");
            if (ImGui.Button("读取游戏名单")) ReadVisibleBlacklist();
            if (gameList == null) return;
            ImGui.SameLine();
            ImGui.TextColored(gameList.Skipped > 0 ? Gold : Mint,
                $"识别 {gameList.Rows.Length} 条，另跳过 {gameList.Skipped} 条未知、缺失或重复记录。");
            ImGui.TextWrapped("已有记录会跳过。如有不同的游戏备注，请单独点“追加备注”。下方日期为导入日期。");
        }
        else
        {
            ImGui.TextColored(Gold, "历史记录可能已解除。建议先从游戏导入，再用日志查漏。");
            ImGui.TextWrapped("状态不明的旧记录将以停用状态保存。重复记录会跳过，现有备忘录和游戏黑名单保持原样。");
        }
        var rows = fromGame ? gameList!.Rows : candidates;
        var index = book.Entries.ToDictionary(e => e.Key);
        var available = rows.Where(c => !index.ContainsKey(new Member(c.Name,c.World).Key)).ToArray();
        var selected = available.Where(c => !omitted.Contains(new Member(c.Name,c.World).Key)).ToArray();
        if (ImGui.Button("全选")) omitted.Clear();
        ImGui.SameLine();
        if (ImGui.Button("全不选")) foreach (var c in available) omitted.Add(c.ToEntry().Key);
        ImGui.SameLine();
        if (!fromGame && ImGui.Button("只选常规记录"))
        {
            omitted.Clear();
            foreach (var c in available.Where(c => c.Uncertain)) omitted.Add(c.ToEntry().Key);
        }
        if (!fromGame) ImGui.SameLine();
        if (Button($"导入 {selected.Length} 条###import", selected.Length > 0) && selected.Length > 0
            && Store(() => book.Import(selected)))
        {
            page = 0;
            search = "";
            if (!dirty) ShowMember(selected[0].ToEntry().Person);
            status = fromGame ? $"已导入 {selected.Length} 条。请先核对备注和提醒，再手动管理游戏黑名单。"
                : $"已导入 {selected.Length} 条，其中 {selected.Count(c => c.Uncertain)} 条待核实，默认关闭提醒。";
            return;
        }
        if (ImGui.BeginChild("review", Vector2.Zero, true))
        {
            foreach (var c in rows)
            {
                var e = c.ToEntry();
                if (index.TryGetValue(e.Key, out var existing))
                {
                    ImGui.TextColored(Muted, "已记录   " + e.Person);
                    if (fromGame && c.Note.Length > 0 && !existing.Note.Contains(c.Note,StringComparison.Ordinal))
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("追加备注##" + e.Key))
                        {
                            if (dirty && original?.Key == e.Key) status = "请先保存此人的编辑，再追加备注。";
                            else if (Store(() => book.AppendGameNote(existing, c.Note)))
                            {
                                if (original?.Key == e.Key) { original = book.Find(e.Person); note = original!.Note; }
                                status = "已追加游戏备注，原备注保留。";
                            }
                        }
                        ImGui.TextColored(Gold, "尚未合并的游戏备注");
                        ImGui.TextWrapped(c.Note);
                    }
                    continue;
                }
                var include = !omitted.Contains(e.Key);
                if (ImGui.Checkbox($"{e.Person}##{e.Key}", ref include))
                {
                    if (include) omitted.Remove(e.Key); else omitted.Add(e.Key);
                }
                ImGui.SameLine();
                ImGui.TextColored(c.Uncertain ? Gold : Muted, $"  {c.Date}" + (c.Uncertain ? "   待核实 · 已停用" : "")
                    + (c.Note != "" ? (fromGame ? "   附备注" : "   母服由日志补全") : ""));
                if (fromGame && c.Note != "") ImGui.TextWrapped(c.Note);
            }
        }
        ImGui.EndChild();
    }

    private void CancelLookup()
    {
        cancel?.Cancel();
        cancel?.Dispose();
        cancel = null;
        if (lookup != null)
            _ = lookup.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        lookup = null;
        found = null;
        searchError = "";
    }

    private void StartLookup(bool byId)
    {
        CancelLookup();
        cancel = new CancellationTokenSource();
        lookup = lodestone.ManualAsync(name, world, byId ? id : null, cancel.Token);
    }

    private void DrawLodestone()
    {
        if (lookup is { IsCompleted: true } done)
        {
            lookup = null;
            try { found = done.GetAwaiter().GetResult(); }
            catch (Exception ex) { searchError = ex is ArgumentException or InvalidOperationException ? ex.Message : "Lodestone 暂时不可用。可以先离线保存。"; }
            cancel?.Dispose();
            cancel = null;
        }
        if (lookup != null)
        {
            ImGui.TextColored(Muted, "正在查询 Lodestone…");
            ImGui.SameLine();
            if (ImGui.SmallButton("取消查询")) CancelLookup();
            return;
        }
        if (ImGui.Button("按姓名查 ID")) StartLookup(false);
        ImGui.SameLine();
        if (ImGui.Button("按 ID 核对")) StartLookup(true);
        ImGui.SameLine();
        if (ImGui.Button("打开官网"))
        {
            try
            {
                if (Lodestone.TryId(id, out var profileId)) Util.OpenLink(Lodestone.ProfileUrl(profileId));
                else if (new Member(Member.Clean(name),world.Trim()).Valid) Util.OpenLink(Lodestone.SearchUrl(name,world));
                else searchError = "请先填写 ID，或角色名和母服。";
            }
            catch { searchError = "无法打开浏览器。"; }
        }
        if (found is { } result)
        {
            ImGui.TextColored(Gold, $"{result.Name}@{result.World}  /  ID {result.Id}");
            if (book.ById(result.Id) is { } linked && linked.Key != original?.Key)
            {
                ImGui.TextColored(Gold, $"此 ID 已在名单中  ·  {linked.Person}");
                if (ImGui.Button("查看关联记录")) ShowMember(linked.Person);
                ImGui.SameLine();
                if (ImGui.Button("关闭结果")) CancelLookup();
                return;
            }
            var differs = !result.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
                || !result.World.Equals(world.Trim(), StringComparison.OrdinalIgnoreCase)
                || (Lodestone.TryId(id,out var prior) && prior != result.Id);
            if (differs) ImGui.TextWrapped("与输入信息不同，请核实是否改名、转服或同名。确认后再保存。");
            if (ImGui.Button(differs ? "确认采用官网资料" : "填入 ID"))
            {
                name = result.Name; world = result.World; id = result.Id; dirty = true;
                CancelLookup();
                status = "官网资料已填入。点击保存后生效。";
            }
            ImGui.SameLine(); if (ImGui.Button("忽略")) CancelLookup();
        }
        if (searchError.Length > 0) ImGui.TextWrapped(searchError);
        else if (found == null && (!book.AutoLookup || !book.Enabled))
            ImGui.TextColored(Muted, "自动查询已关闭。手动查询仅访问官网。");
    }
}
