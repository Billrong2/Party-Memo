# PartyMemo · 组队备忘录

在本机按角色名和母服提醒你谁进了小队。它不会拦截招募、踢人、向别人发消息或更改游戏黑名单。角色仍在游戏黑名单时，原有的 PF 限制依然生效。

## 在 Dalamud 中安装

复制下面的第三方仓库地址。

```text
https://raw.githubusercontent.com/Billrong2/Party-Memo/main/repo.json
```

1. 输入 `/xlsettings`，在 **Experimental → Custom Plugin Repositories** 中粘贴地址，点击 **+**，确认启用后保存。
2. 输入 `/xlplugins`，在 **All Plugins** 中搜索 **PartyMemo**，点击 **Install**。以后可在同一安装器中检查更新。
3. 输入 `/pmemo` 打开组队备忘录。`/pmemo test` 可测试本地提醒，不会更改名单。

从开发版迁移时，先停用旧版并移除对应的 Dev Plugin Location。保留 `pluginConfigs\PartyMemo` 目录，安装后原有名单会自动读取。无需重新导入。

## 第一次使用

1. 先输入 **/blist** 打开原生黑名单，等资料加载完成。保持它打开，在 PartyMemo 的「游戏导入」里点「读取游戏名单」。核对姓名、母服与备注，勾选后点击导入。无法识别或缺少母服的条目会跳过，先记下这些遗漏，再手动补齐。已有记录会跳过，原生备注不同的可以单独追加。
2. 如果有该角色的个人候选文件，可以再打开「历史导入」查漏。它来自本机历史提示，可能包含已经解除的条目。较早、无法核实的记录导入后默认关闭提醒。先前已有的本地记录保留。
3. 在「名单」中复查人数、记录和开关，重开插件确认已保存。可先用一位愿意配合的队友测试实际入队提醒。确认后，若要允许某人加入你开的 PF，请自行在游戏中解除该人的原生屏蔽。解除后原生屏蔽提供的隐藏、聊天和同账号限制也会失效。无需一次清空。

## 日常使用

- 右键可识别的角色选 PartyMemo，或在「当前队伍」中选人。「新增」也可直接填写完整姓名和母服。支持搜索姓名、服务器、备注或 Lodestone ID。
- 每条备注最多 65,535 个 UTF-8 字节，可输入约 2.1 万个常用汉字。可分行、追加日期、暂停单人的提醒或删除一条本地记录。编辑后点击「保存」。切换登录角色或停用插件前请先保存草稿。
- 普通小队和跨服小队都会检查，不限于自己开招募的场景。在已有队伍时加载插件也会检查当前成员。只检查所在小队，不包括其他联盟小队。过图时暂停，短时间的队伍列表闪断不会重复提醒。
- 命中后出现本地通知，点开查看详情。默认不在通知中显示备注。若启用备注预览，录屏或直播也可能看见。通知可能受 Dalamud 的通知、免打扰或隐藏界面设置影响。
- 只匹配可见的姓名和母服，不尝试还原游戏隐藏的角色。系统不追踪同服务账号的小号。改名、转服、重名、资料未加载或游戏更新均可能影响匹配。请自己核实再决定是否移出队伍。

## Lodestone

- 「按姓名查 ID」在官方公开角色搜索中匹配全名和母服。确认结果后点击「填入 ID」和「保存」。也可以直接粘贴官方角色主页链接或纯数字 ID。
- 「按 ID 核对」读取绑定的公开主页。遇到改名或转服，核实后点「确认采用官网资料」再保存。同一个 ID 只允许绑定一条记录。查询新队友时，若查到的 ID 已在本地名单里，会提示查看关联记录。
- 仅在你点击查询或打开官网时访问 Lodestone。查询使用姓名与母服或公开主页 ID，不上传备忘录。进队时使用本地已保存的姓名和母服，不会自动联网查人。网页不可用、更新延迟、资料不可见或匹配不唯一时可继续离线记录。

## 数据与备份

名单按自己登录的角色分别保存在 XIVLauncher 的 pluginConfigs\PartyMemo 文件夹中。默认位置为 %APPDATA%\XIVLauncher\pluginConfigs\PartyMemo\角色名@母服.json。文件为本机明文，多次保存后另有前一次版本的 .bak。恢复前停用插件并保留现有文件，再复制备份为对应的 .json 文件。自己改名或转服后，旧文件需手动迁移。不要把个人目录或配置文件公开分享。

发行包不含个人名单。可选的历史候选文件放在 `%APPDATA%\XIVLauncher\pluginConfigs\PartyMemo\Personal\角色名@母服.json`。插件也兼容旧版 DLL 旁的 Personal 目录。候选文件仅在登录匹配角色时供预览，必须手动导入。

## 构建和验证

在 Windows x64 安装 .NET 10 SDK 和 Dalamud API 15。构建需要本机的 Dalamud 引用文件。若未使用 XIVLauncher 默认安装目录，可将 `DALAMUD_HOME` 指向包含 `Dalamud.dll` 的文件夹。

在项目根目录运行以下命令。默认自测不访问 Lodestone。

```powershell
dotnet build PartyMemo.csproj -c Release
dotnet run --project Tests/Checks.csproj -c Release
```

默认输出为 `bin/Release/PartyMemo.dll`。需要验证公开角色的双向查询时，在测试命令末尾加 `-- --live <公开角色编号>`。测试也可接收本地候选文件路径。个人文件请保存在被 Git 忽略的 `Personal/` 目录中。

## 发布更新

同时递增 `PartyMemo.csproj` 的 Version 和 `PartyMemo.json` 的 AssemblyVersion。使用 PowerShell 7 在项目根目录运行 `./Package.ps1`，验证通过后，将代码、`repo.json` 和 `dist/` 中新生成的版本化 ZIP 一起提交到 main。保留旧版 ZIP，避免缓存中的旧清单指向错误版本。第三方仓库地址保持不变。

本项目是第三方插件，使用前请阅读 [Square Enix 的第三方工具政策](https://na.finalfantasyxiv.com/lodestone/topics/detail/36c4d699763603fadd2e61482b0c5d56cb2e4547)。
