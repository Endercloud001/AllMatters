# v0.1.4 地图兼容分支验收

从主仓 `dist/v014-map-branches-<提交短 SHA>/` 选择与游戏分支匹配的 `AllMatters-public` 或 `AllMatters-public-beta`。退出游戏，备份存档和原安装，把所选目录内的 `AllMatters.dll`、`AllMatters.pck`、`AllMatters.json` 一起替换到 `mods/AllMatters/`。不要混用两版文件。依赖为完整 RitsuLib 0.6.19，位于主仓 `.local/dependencies/RitsuLib-0.6.19/`，与 AllMatters 分目录安装。

## 修复后验证项

- 两版分别开启拼图并新建标准局，确认普通幕能编辑、定稿并读档。在普通商店确认瑰盐仍可购买，进战斗后可见瑰盐层数和悬停说明。
- public 使用能在该版本加载的模组做对照，不强装 beta 专用依赖。确认没有 AllMatters 提供的墓园灵魂门、藏宝窟收费和展区、耻辱机房、征程双铁路。琐事岔路账本应保留。
- public 读取带有 beta 专属收费门、展区、VIP 转换、机房或征程标记的拼图存档时，应提示切回 public-beta。使用存档副本验收。在联机大厅检查主档和已有的 `.backup` 文件仍在原位，未被改名为坏档。
- public-beta 分别进入四幕，检查[墓园](batch-v014-graveyard-test-guide.md)昼夜和灵魂门、[藏宝窟](batch-v014-vault-test-guide.md)展区和账本、[耻辱](batch-v014-shame-test-guide.md)机房和区域、[征程](batch-v014-journey-test-guide.md)铁路和双 Boss。核对保存后重进仍保留选择。
- public-beta 关闭拼图再开一局，确认四个模组使用自己的地图和岔路规则。

## 验证范围

目标为 public v0.107.1 和 public-beta v0.115.0。自动化测试使用无界面宿主和隔离存档。正式游戏的模组组合、跨版本存档副本、联机与回放需另做实机验收。
