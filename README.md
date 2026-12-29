# NinjaTrader 8 个人风控插件 (Risk Control AddOn)

用于 NinjaTrader 8 的极简个人风控插件（原生 `AddOnBase` 实现，随平台启动自动后台运行：对实盘/资金方账户启用全部规则；对模拟账户 `Sim101`/`SIM01` 启用除冷静期外的全部风控规则；自动排除回放账户 `Playback101`）。

## 核心功能

### 每日亏损上限 (`DailyLossPolicy` / `DailyLossLimitRule` / 自动强平锁仓)
- **硬性每日止损（默认 \$200）**：实时监控所有受控账户（实盘/资金方账户及模拟账户 `Sim101`/`SIM01`，自动排除回放账户 `Playback101`）的当日总盈亏（**已实现盈亏 Realized + 浮动盈亏 Unrealized**）。
- **触及自动强平 + 撤单 + 锁仓**：一旦当日总盈亏触及 **-\$200.00**，立即：
  1. 将账户切换为 `LiquidationOnly` 并禁用 ChartTrader / SuperDOM / BasicEntry / OrderTicket 所有新开仓入口；
  2. 自动对当前所有持仓合约执行**强平 (`Account.Flatten`)** 并撤销全部活动挂单 (`Account.Cancel`)；
  3. 锁定状态持久化至 `Documents\NinjaTrader 8\RiskControl\activity.json`，重启 NinjaTrader 或 F5 重编译后依然保持锁定，若锁定期间残留持仓/挂单将继续自动清理；
  4. 按 **美东时间 17:00（Globex 期货日切，自动适配夏/冬令时）** 自动重置解锁（模拟账户执行 Reset 时亦同步解锁）。
- **可配置**：可在 `Documents\NinjaTrader 8\RiskControl\config.json` 中调整 `MaxDailyLossUsd`（默认 `200`，设为 `0` 可关闭）。

### 最大下单手数与持仓限制 (`MaxPositionSizeRule` / `PreTradeGateEvaluator`)
- **全局限 1 手**：对所有非模拟/回放账户的全部品种（包括 `MNQ`、`MGC`、`MES` 等）强制限制单笔下单与最大持仓不超过 **1 手**（默认 `MaxContracts = 1`，防止从模拟仓切换后误下大仓位）。
- **发单前 + 订单层双重拦截**：
  1. 当 ChartTrader / SuperDOM / BasicEntry / OrderTicket 的下单数量大于 1 手，或当前已持仓 1 手试图继续加仓时，发单前直接禁用 Buy/Sell 按钮并拦截右键下单与价格梯点击；
  2. 订单层 `MaxPositionSizeRule` 同步监控，超手数订单将被立即撤单；
  3. **不影响已有持仓的正常平仓/减仓**，且自动豁免 NT8 内置模拟/回放账户（`Sim101` / `Playback101`）。

### 欧盘交易时段限制 (`TradingSessionPolicy` / `TradingSessionRule`)
- **只做欧盘及之后行情**：默认允许交易时段为 **伦敦时间 `07:00`（法兰克福 `08:00`）至 美东时间 `17:00`**（Globex 日切/闭市），欧盘盘前之前的亚盘行情一律禁止开新仓或加仓。
- **自动适配夏令时 / 冬令时与美欧错位期**：
  - 夏令时（英国 BST）：北京时间 **14:00** 自动解锁；
  - 冬令时（英国 GMT）：北京时间 **15:00** 自动解锁；
  - 每年 3 月 / 10 月美欧夏令时错位期仍精准锚定伦敦 `07:00` 与美东 `17:00`，不受时差错位影响。
- **发单前 + 订单层双重拦截**：欧盘前自动将受控账户切为 `LiquidationOnly` 并禁用开仓按钮，同时订单层拦截非减仓订单；**不影响已有持仓的正常平仓**；自动排除 NT8 内置模拟/回放账户（`Sim101` / `Playback101`）。
- **可配置**：可在 `Documents\NinjaTrader 8\RiskControl\config.json` 中调整 `EnforceTradingSession`、`SessionStartLondonTime`（默认 `"07:00"`）与 `SessionEndEasternTime`（默认 `"17:00"`）。

### 订单大周期方向确认 (`OrderConfirmationPolicy` / `OrderConfirmationDialog`)
- **全面覆盖**：对受控（非模拟/回放）账户在 ChartTrader、Chart 右键下单菜单、SuperDOM、BasicEntry、OrderTicket 中的所有入场（开仓/加仓）订单操作强制弹窗确认（不影响正常平仓）。
- **1 小时大周期趋势约束（不允许 5 分钟逆大周期操作）**：
  1. **上涨趋势**：仅允许买入（Buy），点击卖出（Sell）时直接禁止提交；
  2. **下跌趋势**：仅允许卖出（Sell），点击买入（Buy）时直接禁止提交；
  3. **震荡行情**：需进一步选择当前 5 分钟周期在震荡区间中的信号——**仅在区间顶部摸顶后出现下跌信号时允许卖出（Sell）**，**仅在区间底部摸底后出现上涨信号时允许买入（Buy）**，其余情况一律禁止操作。
- **强制执行与审计日志**：未通过大周期校验时“确认执行”按钮保持禁用并展示红色拦截提示；取消或关闭窗口将直接中止本次下单；所有通过、拦截与取消记录均写入实时风控日志。

### ATM 止损调整确认 (`StopLossAdjustmentPolicy` / `StopLossConfirmationDialog`)
- **首次放行，第 2 次起拦截确认**：ATM 预设止损的第 1 次调整直接放行（用于设置初始 1R 止损）；从第 2 次调整开始弹窗强制确认（不影响止盈线，自动排除模拟/回放账户）。
- **唯一允许移动止损的条件（防过早逼近止损损失利润）**：
  - **做多**：趋势已形成**更高的高点（HH）**，可将止损移至**新的低点**；
  - **做空**：趋势已形成**更低的低点（LL）**，可将止损移至**最近的高点**；
  - 其余情况一律禁止调整止损，取消后止损线自动退回原位。

### 订单结束后 30 分钟交易冷静期 (`TradeCooldownRule`)
- **适用范围**：无需逐账户配置，对 NinjaTrader 8 中所有已连接的实盘、资金方账户自动生效；自动排除 NinjaTrader 模拟账户（`Sim101` / `SIM01` 等 Simulator 账户，模拟器仅关闭冷静期，其余风控功能均保留）及回放账户（`Playback101`）。
- **平仓自动触发**：任意一笔订单完全平仓结束（回到空仓 `IsLastExit` / `Position == 0`）后，该账户立即进入 **30 分钟（1800 秒）** 冷静期。
- **发单前 + 订单层双重拦截**：
  1. 冷静期内自动将账户切换为 `LiquidationOnly` 并禁用 ChartTrader / SuperDOM 新开仓按钮，在发单前直接拦截；
  2. 订单层同步监控，任何非平仓的新订单都会被立即撤单；
  3. 禁止直接反手（Reverse），防止通过反手绕过 30 分钟冷静期；
  4. 不影响其他已有持仓的正常平仓；
  5. 冷静期状态持久化保存到 `Documents\NinjaTrader 8\RiskControl\activity.json`，重启 NinjaTrader 或重新编译（F5）后倒计时依然有效；30 分钟结束后自动恢复下单权限。

## 项目结构

```text
d:\code\ninjatrader-risk-control\
├── src\
│   ├── RiskControlAddOn.cs              # AddOnBase 入口、自动发现并监控所有账户、Control Center 菜单挂载
│   ├── Core\
│   │   ├── DailyActivityStore.cs        # 账户冷静期倒计时持久化（activity.json）
│   │   ├── OrderConfirmationPolicy.cs   # 入场/出场操作分类与强制确认清单规则
│   │   ├── PreTradeGateEvaluator.cs     # 发单前权限判定（冷静期与防反手）
│   │   ├── RiskConfig.cs                # JSON 配置加载与持久化（默认 30 分钟冷静期）
│   │   ├── RiskEngine.cs                # 风控引擎编排、账户状态同步与撤单保护
│   │   ├── RiskEvaluationContext.cs     # 订单快照模型
│   │   └── RiskLogger.cs                # 线程安全日志（NT8 Output 窗口 + 界面日志 + 按天日志文件）
│   ├── Rules\
│   │   ├── IRiskRule.cs                 # 风控规则接口
│   │   └── TradeCooldownRule.cs         # 全局 30 分钟出场冷静期与防直接反手规则
│   └── UI\
│       ├── OrderConfirmationDialog.cs   # 订单操作强制确认弹窗（须全勾选后放行）
│       ├── PreTradeUiGuard.cs           # ChartTrader / SuperDOM / BasicEntry / OrderTicket 发单前拦截与确认钩子
│       └── RiskControlWindow.cs         # Control Center -> New -> Risk Control 冷静期监控面板
├── tests\
│   └── RiskControlTests.cs              # 冷静期与发单前拦截单元测试
├── build_verify.ps1                     # 使用本机 NT8 DLLs 编译验证脚本
├── run_tests.ps1                        # 运行单元测试脚本
└── deploy.ps1                           # 部署源码到 Documents\NinjaTrader 8\bin\Custom\AddOns\RiskControl
```

## 编译与测试（本地）

```powershell
# 1. 验证插件可针对本机 NinjaTrader 8 DLL 编译通过
powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\build_verify.ps1"

# 2. 运行单元测试
powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\run_tests.ps1"
```

## 部署到 NinjaTrader 8

1. 运行部署脚本将源码同步到 NinjaTrader 8 的 `Custom\AddOns\RiskControl` 目录：
   ```powershell
   powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\deploy.ps1"
   ```
2. 在 NinjaTrader 8 Control Center 打开 **New -> NinjaScript Editor**，按 **F5** 编译。
3. 编译成功后插件即自动生效，可在 **New -> Risk Control** 打开监控面板查看所有账户的实时冷静期倒计时与日志。
4. 运行时配置文件与日志默认保存在：
   - 配置：`Documents\NinjaTrader 8\RiskControl\config.json`
   - 冷静期状态：`Documents\NinjaTrader 8\RiskControl\activity.json`
   - 日志：`Documents\NinjaTrader 8\RiskControl\logs\risk_control_yyyyMMdd.log`

## 系统级启动守护 (`launch-guard`：北京时间 06:00 - 14:30 禁止打开 NinjaTrader)

除 NT8 内部风控插件外，本仓库额外提供 Windows 系统级启动拦截与守护服务（**IFEO 启动劫持 + Windows 后台服务 + NTP 校时单调时钟**），用于强制限制每天北京时间 **06:00 至 14:30** 期间不能打开或运行 `NinjaTrader.exe`（不影响夜间至次日凌晨 06:00 前的美盘交易）：

- **IFEO 内核层启动拦截**：禁止时段内自动配置 `Image File Execution Options`，无论是桌面快捷方式、开始菜单还是 Safe Mode 启动，均会在软件初始化前直接拦截并弹出带实时倒计时的提示窗口；14:30 到达后自动移除拦截项，完全原生启动。
- **Windows 服务守护与进程查杀**：服务 `NinjaTraderLaunchGuard` 开机自启（带崩溃自动重启），若隔夜未关闭 NinjaTrader，到次日 06:00 会自动强杀；若手动删除注册表项或改名复制 `NinjaTrader.exe`（检测 `OriginalFilename`），服务也会在 3 秒内重新拦截并终止进程。
- **NTP 网络校时 + 单调时钟防篡改**：优先连接阿里云/腾讯云/中国池 NTP 服务器，并绑定硬件高精度单调计时器（`Stopwatch`），手动将 Windows 系统时间改快到 14:30 之后无法绕过拦截。

### 安装与使用

1. **一键安装并启用服务**（需要管理员权限，双击会自动弹出 UAC 确认）：
   - 双击运行 `d:\code\ninjatrader-risk-control\launch-guard\install_guard.bat`
   - 或在**管理员 PowerShell** 中执行：
     ```powershell
     powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\launch-guard\install_guard.ps1"
     ```
2. **查看实时状态与 NTP 倒计时**（无需管理员权限）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\launch-guard\status_guard.ps1"
   ```
3. **仅编译并运行启动守护单元测试**：
   ```powershell
   powershell -ExecutionPolicy Bypass -File "d:\code\ninjatrader-risk-control\launch-guard\build_guard.ps1"
   ```
4. **卸载并恢复原生启动**：
   - 双击运行 `d:\code\ninjatrader-risk-control\launch-guard\uninstall_guard.bat`
5. **配置文件与日志路径**：
   - 配置：`C:\ProgramData\NinjaTraderLaunchGuard\guard_config.json`（默认 `"BlockStartBeijingTime": "06:00"`，`"UnlockBeijingTime": "14:30"`）
   - 日志：`C:\ProgramData\NinjaTraderLaunchGuard\logs\launch_guard_yyyyMMdd.log`
