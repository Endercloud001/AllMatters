# Beta v0.115.0 实机验收

2026-12-12，用户确认 Beta v0.115.0 实机验收通过。v0.1.3a 发布包沿用本次验收的构建产物。

## 安装

退出游戏，在 Steam 中确认《Slay the Spire 2》使用 `public-beta`，并在游戏安装目录的 `release_info.json` 确认 `v0.115.0`（`5b7e59a8`）。备份旧 `mods/AllMatters/`，用本次测试包中的 `AllMatters/` 替换。清单显示 `v0.1.3`，与本轮适配的基线版本相同。

先把旧 RitsuLib 目录移出 `mods/`，再将 RitsuLib 0.6.19 variant-pack 的全部内容解压到 `mods/STS2-RitsuLib/`。确认 `mod_manifest.json`、`assets.rpak`、`shared/` 和 `compat/` 直接位于该目录下。在游戏模组设置中启用 AllMatters 和 RitsuLib。联机各端使用相同的游戏版本和测试包。[RitsuLib 0.6.19](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.19)

## 修复后验证项

1. 用单人拼图模式开新局，从先古之民进入拼图界面，再进一个事件房。预期拼图和事件都能打开。
2. 多人进入低语树洞的共享页面，或在巨洞事件触发共享战斗选项。让玩家先投不同选项，再改成一致。预期分歧时保留投票界面，一致后只结算一次，各端进入同一页面或战斗。
3. 拼图模式从巨洞事件进入战斗，有战前检查点时保存并退出，再重建大厅恢复。预期两端回到同一个事件战斗，已完成的事件效果不会再触发。
4. 从游戏菜单打开反馈界面，切换到 AllMatters 的导出选项。预期显示对应的本地导出操作。
