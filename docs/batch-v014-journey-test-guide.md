# AllMatters v0.1.4 征程（琐事 mod）批次实机验收

本地集成基线：`integration/v0.1.4` @ `cde92ee`（未发布）。本包仅针对 **`public-beta`** 构建（v0.1.4 起不再考虑 `public`），覆盖琐事 mod（`STS2_Things`）征程批次全部 6 项工单：`#135`、`#136`、`#137`、`#138`、`#139`、`#144`。

## 安装包与环境核对

| 游戏分支 / `release_info.json` | 安装包路径 | 白名单产物 |
|---|---|---|
| `public-beta` v0.115.0（`0.1.0+5b7e59a8`） | `E:\Godot_v4.5.1-stable_mono_win64\sts2mod\AllMatters\dist\public-beta\AllMatters\` | `AllMatters.dll`、`AllMatters.pck`、`AllMatters.json`（仅此 3 项） |

### 手动安装步骤（请勿由 Agent 操作游戏目录）
1. 退出游戏并备份现有模组与需要保留的存档。
2. 将上述目录内的 `AllMatters.dll`、`AllMatters.pck`、`AllMatters.json` 复制到游戏 `mods/AllMatters/`，确认没有多套 AllMatters 并存。
3. 独立安装完整 `E:\Godot_v4.5.1-stable_mono_win64\sts2mod\AllMatters\.local\dependencies\RitsuLib-0.6.19\` 到 `mods/STS2-RitsuLib/`（保留 `compat` 子目录）。
4. 创意工坊启用 **STS2_Things**（本机实测 Workshop 版本：`3.4.1.0`，路径 `E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll`）。
5. 联机验收使用两台独立客户端，双方核对游戏版本、模组版本与启用列表后，由玩家手动通过 Steam 启动游戏。

## 逐票操作与预期

| 工单 | 主题 | 操作步骤 | 预期结果 |
|---|---|---|---|
| `#135` | 拼图局彻底停用岔路并保留商人功能 | 在拼图局中推进一至三幕（含征程与非征程幕），并读档恢复含旧 `THINGS_CROSSROADS` 数据的拼图存档；对照非拼图局与商人砍价、返利、音乐 | 拼图局新开与读档均彻底停用岔路（不生成、不购买、不入队、无历史/问号图标/楼层提示接管，重存不写回 `THINGS_CROSSROADS`）；非拼图局维持原岔路；商人砍价、返利与音乐正常保留 |
| `#136` | 征程两块独立 Boss 可任选首战并正确通关 | 分别在 A0–A9 与 A10+ 进入征程幕：尝试手动拼接「仅借道另一位 Boss 才能抵达」的布局，再用合法布局或自动拼图定稿；互换先打走廊 Boss 与先打日月 Boss（含最后一步先打日月），并在 A10+ 首胜后强退读档 | 走廊 Boss 与日月分为两块独立 Boss 碎块；借道另一位 Boss 或超步数预算的布局定稿被拒绝；两位 Boss 均可作为首战，最后一步先打日月仍判按时抵达；A0–A9 任一首胜即通关；A10+ 首胜后回到地图仅可选另一位 Boss（不可选普通格/商店/火堆），首胜读档不重复发奖、不跳过次战、次胜通关 |
| `#137` | 征程双铁路尽量晚汇合并路由列车战斗 | 在征程幕定稿后观察铁路布局（含环图/多叶/先古邻接场景），核对铁轨、枕木、车站、换乘站、A10+ 首胜后双 Boss 光桥，并分别进入站内与站外的普通战与精英战，读档复查 | 两条线路沿既有通路通向日月、排除走廊 Boss 与先古伪站、尽量延长独立路段并晚汇合；定稿后读档不重算拓扑；站内普通/精英战路由至列车遭遇，站外保持走廊遭遇；A10+ 恰好击败一位 Boss 后光桥由胜方指向另一位 Boss |
| `#138` | 征程沿线路进入特色房间并切换场景和音乐 | 在同一投影行的站内与站外节点分别进入事件、休息处、商店（冰窖车厢 vs 走廊天桥）、宝箱，体验换乘（站内↔站外↔换乘站）、购买商品后重访商店及读档恢复，同时留意房间场景与背景音乐切换 | 站内进入列车事件、列车休息处、冰窖车厢商店、列车宝箱与列车音乐；站外回到对应走廊表现与走廊音乐；换乘、重访及存档恢复后场景、音乐路由与线路一致，冰窖与走廊商店库存和删牌状态各自保留不重置 |
| `#139` | 征程时刻表与集章只认仍可抵达的车站 | 触发集章事件（对照类别齐全可达 vs 缺休息处/缺商店/已访问非商店阻断/断开/只能借道 Boss/先古伪站/A10+ 首胜后），完成集章任务与读档恢复；携带星轨时刻表测试站内（含换乘站）、走廊、先古与日月 Boss 房及读档；检查 A10+ 首战中与首胜恢复后的顶栏 Boss 图标与顶部计时 | 仅当剩余未访问类别沿 Jigsaw 实际可走边可达时才允许接取集章（已访问非商店节点、先古与 Boss 均不可借道补缺，已访问商店可作通道但本身不补缺）；集章与时刻表在换乘站不重复触发、先古不误触，存档恢复后任务进度、`LastTriggeredTotalFloor` 与 `PendingTurnOneDraw` 保持正确；A10+ 首胜读档后顶栏继续指向剩余 Boss，首胜不提前冻结顶部计时、终战/A0–A9 胜利正常冻结 |
| `#144` | 征程追猎致盲/牵丝与事件战检查点 | 在征程追猎中分别进入普通战、事件战（如 `ThingsMisfiledCatalog` 进入 `ThingsGreedyTomeElite`）、精英战与 Boss 战，并对照未追猎战斗、深处（`ThingsDepths`）与原版幕；在事件战中强退读档（含双人联机逐人检查） | 普通战与事件战每位玩家初始获得 2 层致盲（无牵丝、无真菌兽）；精英战每位玩家初始获得 1 层牵丝（不叠加致盲、无真菌兽）；Boss、未追猎、深处与原版幕不受影响；事件战读档恢复后不重复施加致盲且父事件流程正常 |

## 自动化验证证据与边界

- **集成树最终基线**：`integration/v0.1.4` @ `cde92ee`
- **已验证游戏版本**：`public-beta` `0.1.0+5b7e59a80e72ecce9b65546a7fcf7bd1baa35a07`（v0.115.0）
- **携带真实 Workshop `STS2_Things.dll`（v3.4.1.0）自动化结果**（全部 `-StrictDiagnostics` 验证通过）：
  - `Test.ps1 -Branch public-beta -Filter 'Journey'`：**36/36 PASS**（`BuildExit=0, HostExit=0, EngineErrors=0, ModMetadataErrors=0`，覆盖 `#136`、`#137`、`#138`、`#139`、`#144`）
  - `Test.ps1 -Branch public-beta -Filter 'crossroad'`：**6/6 PASS**（`BuildExit=0, HostExit=0, EngineErrors=0, ModMetadataErrors=0`，覆盖 `#135`）
  - `Test.ps1 -Branch public-beta -Filter 'Shame'`：**25/25 PASS**（`BuildExit=0, HostExit=0, EngineErrors=0, ModMetadataErrors=0`，相邻幕回归）
- **已知版本兼容与待人工实机验收项**：
  - 真实 Workshop `STS2_Things.dll` v3.4.1.0 相比 3.3.2 快照将 `ThingsStampBookEvent.CanReachAllStampCategories` 重构为 `CanReachRestAndShop`、将 `ThingsStampBookQuest` 改为 `HasRestStamp`/`HasShopStamp`、将走廊商人皮肤更新为 `CorridorSkybridge`；本批次代码已按 3.4.1 真实程序集验证通过，并保留了对 3.3.2 集章签名的兼容分支。
  - 待人工实机验收项（T14）：真实 Godot 地图上铁轨/枕木/车站/换乘站/A10+ 光桥渲染与征程底图/Boss 头像挂载、列车与走廊背景音乐无缝切换听感、冰窖车厢商店与宝箱视觉表现、顶栏 Boss 图标与悬浮提示、真实双端联机投票/同步/断线重连恢复，以及非拼图局与非征程幕对照。反馈请附工单号、种子、游戏版本、复现步骤与实测差异。

## v0.1.4-extension 瑰盐验收补充

- 集成提交 7878a29。
- public-beta v014-rose-salt-final 通过 52/52。
- public v014-rose-salt-final 通过 49/49。
- Omniscience 专项两版各 6/6。
- 归档目录为 .local/tests/archives/v014-rose-salt-final-20261227-044932322-5ac1ea18b95f4a5bb6f404f05f407060/。
- 双版构建和宿主退出码为 0，EngineErrors 与 ModMetadataErrors 为 0。

### 瑰盐手工验收

1. 只安装对应目录中的 AllMatters.dll、AllMatters.pck、AllMatters.json，并同时安装匹配版本的 RitsuLib variant-pack。
2. 启动 public v0.107.1 与 public-beta v0.115.0 各一局，确认瑰盐图标、Q72 文案、红蓝金色标记和中英文切换。
3. 进入普通商店、问号普通商店、假商人和临时交易，确认只有普通商店消耗保底并在第三个遗物位出现瑰盐。
4. 购买、回访、读档和重新打开商店，核对原价、成交价、金币、库存、已售状态、购买历史和每名玩家限购。
5. 战斗中执行六层、归零、横祸、通晓万物、能力牌、死亡和胜利路径，确认牌堆顶、选中实例、禁出身份和强制结束。
6. 双客户端联机购买和选牌，断开一端后重连，确认错槽、重复投递、同号不同货被拒绝且不重复扣款或扣层。
7. 录制一段战斗回放并重放，核对实例顺序、出牌来源和交易结果，不依赖当前随机流重算。
8. 检查字体、窗口缩放、牌堆多行滚动、取消并再次打开选牌界面，以及 Steam 启动后的日志。

自动化宿主没有验证真实 Steam、跨进程断线恢复、游戏启动、字体显示、完整回放文件和人工画面。上述项目在验收完成前保持未验证。
