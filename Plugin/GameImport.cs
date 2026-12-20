using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PartyMemo;

public sealed partial class Plugin
{
    private Preview? gameList;

    // Explicit preview of the same three columns shown by /blist. Ignore hidden identities.
    private unsafe void ReadVisibleBlacklist()
    {
        gameList = null;
        omittedGame.Clear();
        status = "";
        try
        {
            if (!player.IsLoaded || owner != new Member(player.CharacterName, WorldName(player.HomeWorld.RowId))
                || conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51]
                || AtkStage.Instance() == null)
            {
                status = "请等待场景加载完成。";
                return;
            }
            var agent = AgentBlacklist.Instance();
            if (agent == null || !agent->IsAgentActive() || !agent->IsAddonReady())
            {
                status = "请打开 /blist 并保持窗口可见，再点击读取。";
                return;
            }
            var counts = BlackListNumberArray.Instance();
            var strings = BlackListStringArray.Instance();
            if (counts == null || strings == null || counts->BlackListCount < 0 || counts->BlackListCount > 200)
            {
                status = "名单尚未就绪，稍后重试。";
                return;
            }
            int count = counts->BlackListCount;
            if (count == 0)
            {
                status = "未读取到记录。请确认游戏列表已加载，也可以从历史日志导入。";
                return;
            }
            var rows = new List<(string,string,string)>(count);
            for (var i = 0; i < count; i++)
            {
                var n = strings->PlayerNames[i];
                var w = strings->Homeworlds[i];
                var memo = strings->Notes[i];
                rows.Add((n.HasValue ? SeString.Parse(n.AsSpan()).TextValue : "",
                          w.HasValue ? SeString.Parse(w.AsSpan()).TextValue : "",
                          memo.HasValue ? SeString.Parse(memo.AsSpan()).TextValue : ""));
            }
            gameList = Preview.FromVisible(rows, worlds.Values, DateOnly.FromDateTime(DateTime.Now));
        }
        catch (Exception ex)
        {
            status = "无法读取游戏列表。没有导入任何记录。";
            log.Warning(ex, "PartyMemo could not preview the visible blacklist.");
        }
    }
}
