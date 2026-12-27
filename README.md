# AllMatters · 事无巨细

你好，欢迎来到AllMatters！

## v0.1.4a 琐事·征程修复

仅更新 public-beta 的拼图模式。第三幕打完最后一位 Boss 后可以正常结算。「日食下的日晷」会按拼好的路线判断是否还有精英可打，指定遭遇只生效一次。步数耗尽时，「错印的集章册」会锁定「收下集章册」并显示「受到建筑师的惩罚」。

## v0.1.4 mod兼容

- public-beta 新增四款地图的拼图适配。 **墓园**的昼夜与灵魂门、**藏宝窟**的门票和展区、**耻辱**的三座机房、**琐事**·征程的双铁路与双 Boss 都会跟随拼出的路线。各地图需另装对应模组。详见[v0.1.4模组兼容规则](docs/v0.1.4-scope.md)。
- 新增遗物<img src="docs/images/Rose_Salt.png" alt="Rose_Salt" width="32" />"瑰盐"。

## v0.1.3 事件更新

更新了3个事件，详见[v0.1.3更新事件一览](docs/v0.1.3-scope.md)。

## v0.1.2 拼图更新

在 AllMatters 模组设置中默认会打开「局内启用拼图模式」。拼图适用于标准模式和 public-beta 的恐惧模式。

- **拼出自己的路线。** 每幕开始时可摆放、旋转并连接地图碎片，再选「由先古之民审视」。也可选「令先古之民决定」，让游戏生成地图。联机时可以一起编辑，全员同意后才开始检查地图或生成地图。

![拼图演示](docs/images/jigsaw-example.png)

- **探索与续局。** 从已探索区域前往相邻的新房间，也可以沿已探索路线折返商店。

![拼图地图演示](docs/images/jigsaw-map-example.png)

- **建筑师惩罚。** 每幕有有限的步数。耗尽后仍能探索，后续适用房间进入惩罚。密林、暗港、巢穴和荣耀均会改变怪物阵容、行动或首领机制。惩罚期间商店不允许交易，休息处仅能选择"休息"与"愈合"，普通宝箱必定为空。击败当幕Boss后移除建筑师面具。具体的改动见[此文档](docs/v0.1.2-battle-enhancement-in-hunting.md)。

![追猎演示1](docs/images/hunting-example-overgrowth-1.png)
![追猎演示2](docs/images/hunting-example-overgrowth-vantom.png)

## v0.1.1 事件、遗物与卡牌

为大部分二代事件新增或修改了交易、选牌、离开和战斗选项。具体的改动见[此文档](docs/event-in-STS2-change.md)。

![二代事件演示1](docs/images/event-example-1.png)
![二代事件演示2](docs/images/event-example-2.png)

回归了部分一代事件，但同样进行了部分修改。具体的改动见[此文档](docs/event-in-STS1-return.md)。

![一代事件演示1](docs/images/event-example-3.png)

## 下载与安装

两个分支都需要 [RitsuLib 0.6.19 完整 variant-pack](https://github.com/BAKAOLC/STS2-RitsuLib/releases/download/v0.6.19/STS2-RitsuLib.0.6.19.variant-pack.zip)。按游戏主菜单显示的版本选择安装包。联机玩家应使用相同的游戏版本和兼容模组组合。

| 游戏版本 | 安装包 |
| --- | --- |
| public / 0.107.1 | [AllMatters-v0.1.4-public.zip](https://github.com/Endercloud001/AllMatters/releases/download/v0.1.4/AllMatters-v0.1.4-public.zip) |
| public-beta / 0.115.0 | [AllMatters-v0.1.4a-public-beta.zip](https://github.com/Endercloud001/AllMatters/releases/download/v0.1.4a/AllMatters-v0.1.4a-public-beta.zip) |

public 无需更新。beta 修订包的模组清单仍显示 `v0.1.4`，请按 ZIP 文件名中的 `v0.1.4a` 确认版本。

1. 退出游戏，解压对应游戏分支的 AllMatters 安装包。
2. 在 Steam 的游戏「管理 → 浏览本地文件」打开安装目录。放入解压后的模组，确保清单位于 `mods/AllMatters/AllMatters.json`。
3. 把解压后的完整 RitsuLib 安装到 `mods/STS2-RitsuLib/`，保留原有目录结构及 `assets.rpak`。
4. 启动游戏，在模组列表中启用 RitsuLib 与 AllMatters。

## 从源码构建

准备 .NET 9 SDK、Godot 4.5.1 mono、对应分支的游戏文件和完整 RitsuLib 包。首次配置时复制 `Paths.example.props` 为 `Paths.local.props`，再按开发指南填写本机路径。

```powershell
./tools/Build.ps1 -Branch public
./tools/Build.ps1 -Branch public-beta
```

构建输出位于 `dist/<branch>/`。运行 `./tools/Check.ps1 -Branch All` 可执行完整双版自动检查。

## 反馈入口

若有bug，请使用"游戏设置"中的"反馈功能"，在"Category"中选择"For AllMatters"，然后点击Export会在游戏目录下生成当局对局的必要信息压缩包。

当然，如果你有任何想告诉作者的建议或调整，均可以发送到 ender_cloud@163.com 。
![反馈示意](docs/images/feedback-example.png)
作者很希望收到以下相关的反馈：

- 与其他mod联合使用时的bug（因为本身想主推玩法而不是仅限于修改数值/平衡性调整/一代内容回归，所以本作者鼓励玩家将本mod和其他mod一起使用）；
- 你的新玩法点子（最好是没有mod制作者做过的！）；
- 在开发层面上的建议（第一次做尖塔mod很多地方还不成熟还请包涵！）。
