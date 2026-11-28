# 应用能源：可能是深空的（AE2: Deep Space）

![AE2 Deep Space Preview](preview.png)

> 模组 ID：`ae2_deepspace`  
> 目标游戏：Probably Stolen 0.46D  
> 开源协议：**GNU Lesser General Public License v3.0（LGPL-3.0）**（与 [Applied Energistics 2](https://github.com/AppliedEnergistics/Applied-Energistics-2) 一致，详见 [LICENSE](LICENSE)）  
> 素材与署名说明：详见 [docs/ASSET_CREDITS.md](docs/ASSET_CREDITS.md)

---

## 简介

**应用能源：可能是深空的** 将 Applied Energistics 2（AE2）风格的数字化存储、自动化物流与递归合成体系引入《Probably Stolen》的当铺经营中：

- **数字化存储（1k – 256k 物品与流体存储元件）**：将物品与散装液体存入 ME 驱动器的存储元件中，完整保留物品标签、状态、特性、价值与液体配比；支持螺丝刀拆解空元件回外壳与通用存储组件。
- **ME 终端**：AE2 风格 9 列统一视图（物品 + 流体 + 可合成条目），支持搜索、筛选、排序、自适应高度、拖放存取、液体容器存取、样板编码与实时合成任务监控。
- **五大总线（含 1×2 物品 / 流体输入输出总线）**：
  - **ME 存储总线**：把柜台、展示柜、货架、容器按优先级接入 ME 网络；
  - **ME 输入总线 / ME 输出总线 / ME 流体输入总线 / ME 流体输出总线**（1×2 平面贴图）：打开即可标记最多 **9 种物品或流体**及每秒搬运量，在线时每 **1 秒** 持续搬运，支持 **遍历**（前一项搬完再切下一项）与 **循环**（按标记轮转）两种模式；流体总线可直接拖到任意流体容器上绑定并抽/注流体。
- **ME 样板供应器 + 真实机器**：放入任意原版机器（完整保留机器内部电池与模组，跨天/读档不丢失）与最多 9 张处理样板，自动喂料、等待加工并回收产物。
- **多结构合成 CPU 与递归自动合成**：在同一格子容器内正交相邻摆放 **ME 合成单元**（内装 1k–256k 通用存储组件）与 **并行处理单元** 自动组成多结构 CPU，支持多级依赖链递归展开、循环检测、副产物复用与任务取消回滚。
- **ME 控制器供电**：放入有电电池、电流转换器或超科技电池即可驱动全店 ME 网络，可在模组配置中调整功耗倍率或开关电力需求。
- **游戏内获取方式**：
  - 通关后在王尔德的高级升级页签解锁 **“外星科技”**，获得外星商人 **“蓬莱山辉夜”** 的联系方式：解锁次日自动到访，之后每晚可在休眠面板花费 **1000 信用点** 邀请她次日前来出售 AE2 机器、总线与存储元件；
  - 亦可在 **杰克逊博士** 处及原版工具/模块掉落表中获取部分部件。

---

## 安装与构建

### 玩家安装
- 直接在 Steam 创意工坊订阅，或在 Release 下载后解压至 `<Probably Stolen 游戏目录>/Mods/AE2DeepSpace/`；
- 启动游戏，在模组菜单启用 **应用能源：可能是深空的** 并重启游戏。

### 源码构建（需要 .NET SDK）
将本仓库置于 `<Probably Stolen 游戏目录>/Modding/AE2DeepSpace/` 后运行：

```bash
dotnet build -c Release
```

构建完成后会自动将 `AE2DeepSpace.dll`、`manifest.xml`、`Localization/`、`Textures/`、`preview.png`、`README.md` 与 `LICENSE` 部署至 `../../Mods/AE2DeepSpace/`。

---

## 卸载安全说明

- 所有元件数据、总线配置、样板与合成任务均保存在对应模组物品的标签内，不破坏原版容器结构。
- 卸载前建议先通过 ME 终端取出存储中的物品与液体，并取回样板供应器内的原版机器，再保存退出。

---

## 开源协议与致谢

本项目以 **LGPL-3.0** 协议开源（与 Applied Energistics 2 相同），完整协议文本见 [LICENSE](LICENSE)。  
贴图引用与模型合成说明详见 [docs/ASSET_CREDITS.md](docs/ASSET_CREDITS.md)。
