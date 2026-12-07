# NinjaTrader 8 个人风控插件 (Risk Control AddOn)

用于 NinjaTrader 8 的极简个人风控插件（原生 `AddOnBase` 实现，随平台启动自动后台运行，对所有已连接账户生效）。

## 核心功能

### 订单结束后 30 分钟交易冷静期 (`TradeCooldownRule`)
- **全局生效**：无需逐账户配置，对 NinjaTrader 8 中所有已连接账户（实盘、模拟、资金方账户等）自动生效。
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
│   │   ├── PreTradeGateEvaluator.cs     # 发单前权限判定（冷静期与防反手）
│   │   ├── RiskConfig.cs                # JSON 配置加载与持久化（默认 30 分钟冷静期）
│   │   ├── RiskEngine.cs                # 风控引擎编排、账户状态同步与撤单保护
│   │   ├── RiskEvaluationContext.cs     # 订单快照模型
│   │   └── RiskLogger.cs                # 线程安全日志（NT8 Output 窗口 + 界面日志 + 按天日志文件）
│   ├── Rules\
│   │   ├── IRiskRule.cs                 # 风控规则接口
│   │   └── TradeCooldownRule.cs         # 全局 30 分钟出场冷静期与防直接反手规则
│   └── UI\
│       ├── PreTradeUiGuard.cs           # ChartTrader / SuperDOM 发单前按钮与点击拦截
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
