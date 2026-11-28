# 素材来源与许可

## 存储元件贴图（临时美术）

当前 10 个存储元件（物品 1k/4k/16k/64k/256k、流体 1k/4k/16k/64k/256k）使用
`Textures/Items/ae2_cell_*.png`，来自 **Applied Energistics 2**：

- 来源仓库：`modwork/Applied-Energistics-2`（本地参考副本）
- 原始文件：`src/main/resources/assets/ae2/textures/item/item_storage_cell_<tier>.png`
  与 `fluid_storage_cell_<tier>.png`
- 许可：AE2 仓库整体以 **LGPL-3.0** 发布（见其 `LICENSE`）；本模组仅**原样引用**贴图文件，
  未修改像素，也未复制其 Java 实现。发布时保留本说明与 AE2 致谢。

选取原因：游戏 `UISettings.gridSize` 为 16（反编译 219432+7），而 AE2 这些贴图正好是
16×16 RGBA，因此一个贴图对应一个背包格子，`SetSpriteAndShapeFromMod` 推导出的形状天然是
1×1，不再出现「1×4 贴图压进 1×1 碰撞」的错位。

## 元件外壳与存储组件贴图

新增 7 个物品：2 个元件外壳 + 5 个**通用**存储组件（物品/流体/未来的合成元件共用，
与 AE2 一致）。贴图同样原样引用自 **Applied Energistics 2**，统一放在 `Textures/Items/`，
文件名即 `SetSpriteAndShapeFromMod` 的 key：

| 本模组文件（key） | AE2 原始文件 |
|---|---|
| `ae2_cell_housing_item.png` | `item_cell_housing.png` |
| `ae2_cell_housing_fluid.png` | `fluid_cell_housing.png` |
| `ae2_component_1k.png` … `ae2_component_256k.png` | `cell_component_1k.png` … `cell_component_256k.png` |

- 来源目录：`modwork/Applied-Energistics-2/src/main/resources/assets/ae2/textures/item/`
- 许可：同 AE2 仓库整体，**LGPL-3.0**；仅原样引用贴图文件，未修改像素，也未复制其 Java 实现。
- 5 个组件共用同一套分级贴图；物品元件与流体元件拆解后得到同一种组件，因此不需要按种类再分贴图。

## ME 终端贴图

`Textures/Items/ae2_terminal.png` 来自 **Applied Energistics 2**：

- 来源仓库：`modwork/Applied-Energistics-2`
- 依据：AE2 部件模型 `models/part/display_base.json`、`models/part/terminal_on.json`、
  `models/part/display_status_on.json`，以及 MC 实机截图中的正面外观。
- 合成方式（16×16 正面视图）：
  - 白色边框与紫色屏幕环：取自 `textures/part/monitor_sides.png` / `monitor_back.png` 的调色板；
  - 四条亮条：`terminal_bright.png` 原样取像素，按实机效果的粉色重新着色；
  - 最后 **NEAREST 最近邻** 2× 放大到 32×32。
- `display_status_on.json` 的指示灯位于侧面/上下方向，正面视图不叠加。
- 许可：同 AE2 仓库整体，**LGPL-3.0**。
- 该 32×32 贴图配合 `SetDataFill(2, 2, 1)` 形成终端的 2×2 形状；未做其他调色/裁剪。

## 流体格图标

`Textures/Items/ae2_fluid.png` 由用户提供的 `modwork/image.png` 导出：

- 源文件：`modwork/image.png`，16×512 调色板模式（P）PNG，纵向 32 帧，每帧 16×16。
- 导出：**仅取第 0 帧**（裁剪 `(0,0)`–`(16,16)`），转换为 RGBA 后保存为 16×16 PNG；
  像素未做任何重绘或缩放。
- 校验：导出后 256/256 像素 alpha > 0（alpha 固定为 180），颜色为灰度值 165–255。
- 用途：作为白色底图在运行时由 `CustomUIElement.SetImageColor` 按 `Liquid.color` 着色，
  因此一个图标即可表示所有液体。文件仅用于本模组，可随本模组按项目许可发布。
- 旧文件 `ae2_fluid_droplet.png` 已删除，代码不再引用。

## ME 控制器 / 驱动器 / 样板供应器贴图

将三个 2×2 机器换成 **Applied Energistics 2** 的真实方块贴图，统一放在
`Textures/Items/`，文件名即 `SetSpriteAndShapeFromMod` 的 key：

| 本模组文件（key） | AE2 原始文件 | 尺寸 |
|---|---|---|
| `ae2_controller_off.png` | `block/controller.png` | 32×32 |
| `ae2_controller_p00.png` … `ae2_controller_p47.png` | `block/controller.png` + `block/controller_lights.png` 第 0–11 帧，线性插值为 48 帧 | 32×32 × 48 |
| `ae2_drive.png` | `block/drive/drive_front.png` | 32×32 |
| `ae2_provider.png` | `block/pattern_provider.png` | 32×32 |

- 来源目录：`modwork/Applied-Energistics-2/src/main/resources/assets/ae2/textures/block/`
- 处理方式：
  - `ae2_controller_off.png`：16×16 的 `controller.png` 直接 **NEAREST 最近邻** 2× 放大；
  - `ae2_controller_p00..p47.png`：先把 16×192 的 `controller_lights.png` 按 16×16 切成 12 帧，
    用 **alpha 合成** 叠到 `controller.png` 上（每帧 83 个发光像素）；再按 12 帧循环做
    **线性 RGB 插值**（第 11 帧到第 0 帧也插值，共 48 帧，每帧间隔 0.12 s，整圈 5.76 s），
    最后同样 **NEAREST** 2× 放大。插值只生成中间颜色，没有重绘或新增细节；
  - `ae2_drive.png` / `ae2_provider.png`：对应 16×16 方块正面贴图 **NEAREST** 2× 放大。
- 未做重绘、调色、裁剪或平滑缩放；32×32 贴图配合 `SetDataFill(2, 2, 1)` 形成 2×2 形状。
- 许可：同 AE2 仓库整体，**LGPL-3.0**；仅使用其贴图文件（含上述 alpha 合成、线性插值与
  最近邻放大），未复制其 Java 实现。

## 样板贴图

空白样板与已编码样板使用 **Applied Energistics 2** 的原始 16×16 物品贴图，放在
`Textures/Items/`，文件名即 `SetSpriteAndShapeFromMod` / `SetSpriteQuick` 的 key：

| 本模组文件（key） | AE2 原始文件 | 尺寸 |
|---|---|---|
| `ae2_blank_pattern.png` | `textures/item/blank_pattern.png` | 16×16 |
| `ae2_encoded_pattern.png` | `textures/item/processing_pattern.png` | 16×16 |

- 来源目录：`modwork/Applied-Energistics-2/src/main/resources/assets/ae2/`
- 两个源文件均为 16×16 RGBA（PNG colortype 6），**原样复制**；因为样板是 1×1 物品，
  所以**不做 2× 放大**，`SetSpriteAndShapeFromMod` 推导出的形状天然是 1×1。
- 空白样板使用 `ae2_blank_pattern`；编码成功后物品切换为 `ae2_encoded_pattern`，
  取消编码且物品仍为空白时切回 `ae2_blank_pattern`（贴图切换只改外观，不改形状）。
- 许可：同 AE2 仓库整体，**LGPL-3.0**；仅原样引用贴图文件，未修改像素，也未复制其 Java 实现。

## 合成 CPU 方块贴图

合成单元与并行处理单元使用 **Applied Energistics 2** 的 `CraftingCubeModel`（`UnitBakedModel` / `LightBakedModel`）单面方块模型合成方式，统一放在 `Textures/Items/`，文件名即 `SetSpriteAndShapeFromMod` / `SetSpriteQuick` 的 key：

| 本模组文件（key） | AE2 原始文件（单面合成） | 处理 |
|---|---|---|
| `ae2_crafting_unit.png` | `ring_corner.png` + `ring_side_hor.png` + `ring_side_ver.png` + `unit_base.png` | 按 `CraftingCubeModel` 拼接外圈 3px 边框（四角 `ring_corner`、上下 `ring_side_hor`、左右 `ring_side_ver`），中央 10×10 填入 `unit_base.png`；NEAREST 2× |
| `ae2_crafting_unit_1k.png` | 上述外圈 + `light_base.png` + `1k_storage_light.png` | 中央 10×10 以 `light_base.png` 为底，alpha 叠加 `1k_storage_light.png`；NEAREST 2× |
| `ae2_crafting_unit_4k.png` | 上述外圈 + `light_base.png` + `4k_storage_light.png` | 同上 |
| `ae2_crafting_unit_16k.png` | 上述外圈 + `light_base.png` + `16k_storage_light.png` | 同上 |
| `ae2_crafting_unit_64k.png` | 上述外圈 + `light_base.png` + `64k_storage_light.png` | 同上 |
| `ae2_crafting_unit_256k.png` | 上述外圈 + `light_base.png` + `256k_storage_light.png` | 同上 |
| `ae2_accelerator.png` | 上述外圈 + `light_base.png` + `accelerator_light.png` | 同上 |

- 来源目录：`modwork/Applied-Energistics-2/src/main/resources/assets/ae2/textures/block/crafting/`，模型参考 `CraftingCubeModel.java`、`UnitBakedModel.java`、`LightBakedModel.java`、`CraftingUnitModelProvider.java` 与 `CubeBuilder.java`。
- 原始文件均为 16×16 RGBA；单面 16×16 合成完成后统一 NEAREST 2× 输出为 32×32 PNG，配合 `SetDataFill(2, 2, 1)` 形成 2×2 形状。
- 许可：同 AE2 仓库整体，**LGPL-3.0**；仅使用其贴图文件（按模型规则单面拼接并最近邻放大），未复制其 Java 实现。

## 其余占位素材

总线物品目前仍使用游戏本体 `Items/items_tool` 图集里的占位图。终端、驱动器、样板供应器、ME 控制器、合成单元与加速器均已换用上面的 AE2 贴图。
已删除旧的 `crafting_processor` / `parallel_unit` 物品，它们的占位素材引用也一并
移除。

## 授权说明

AE2 的代码只作行为参考，本模组没有逐行复制其 Java 源码。若后续直接改编 AE2 的某段实现，
必须在该文件头注明来源并遵守 LGPL-3.0。
