# CustomSfxReplacer

给本地 Everest 版《蔚蓝》（Celeste）用的轻量级 C# Mod：**在游戏里的 Mod Options 里，给常见的几个实体（跳跃、冲刺、死亡……）各换一个散装音频文件**，不用 FMOD Studio 重新打包 `.bank`，不用重启游戏。

## 已部署位置（本机）

- 工程源码：`E:\DeepSeekWork\CelesteCustomSfxMod\`
- 可分发成品：`E:\DeepSeekWork\CelesteCustomSfxMod\dist\CustomSfxReplacer\`
- 游戏内实际加载：`E:\SteamLibrary\steamapps\common\Celeste\Mods\CustomSfxReplacer\`

Celeste 安装目录：`E:\SteamLibrary\steamapps\common\Celeste`（已装 Everest，`Celeste.runtimeconfig.json` 为 net8.0）。

## 怎么用（最省事）

启动游戏 → 主菜单 **Mod Options** → **CustomSfxReplacer**。

1. 点 **「导入音频文件…」**，在弹出窗口里选一个 `.wav` / `.ogg` / `.mp3`。文件会被复制进 `Mods\CustomSfxReplacer\CustomSFX\Import\`。
2. 在实体列表里点 **「跳跃」** 那一行，它会在「原版 → 你的文件 → 原版」之间循环。选到你的文件就立刻生效，不用重启。
3. 进关卡跳一下，听。

想换别的实体就点别的行。每个实体独立绑定，互不影响。

## 预置的常见实体

| 菜单名 | 对应的原版音效（event 路径） |
| --- | --- |
| 跳跃 | `char/madeline/jump` |
| 冲刺（红） | `char/madeline/dash_red_left`、`_right` |
| 冲刺（粉） | `char/madeline/dash_pink_left`、`_right` |
| 死亡 | `char/madeline/death` |
| 落地 | `char/madeline/stand` |
| 墙跳 | `char/madeline/jump_wall_left`、`_right` |
| 超级跳 | `char/madeline/jump_super` |
| 蹬墙 | `char/madeline/wallslide` |
| 松手 | `char/madeline/grab_letgo` |
| 水晶复活 | `char/madeline/revive` |
| 弹簧 | `game/general/spring` |
| 草莓 | `game/general/strawberry_touch` |
| 金草莓 | `game/general/strawberry_blue_touch` |
| 开关 | `game/general/touchswitch_any` |
| 钥匙 | `game/general/key_get` |
| 磁带 | `game/general/cassette_get` |

## 其它菜单项

| 菜单项 | 作用 |
| --- | --- |
| 启用 | Mod 总开关 |
| 音效探针 | 屏幕左上角显示最近 6 条 `event:/...` 路径（6 秒淡出），同时写日志 |
| 刷新导入列表 | 重新扫描 `CustomSFX/Import\`（直接从资源管理器丢文件进去时用） |
| 音效包 | 切换 `CustomSFX/` 下的音效包（旧的按路径映射用） |
| 重载音效 | 释放全部 FMOD.Sound 并重新扫描 |

## 手动放文件

不想用对话框也行：把音频直接复制进 `Mods\CustomSfxReplacer\CustomSFX\Import\`，然后在菜单里点一次「刷新导入列表」，就能在实体行里循环选中它。

绑定关系存在 `CustomSFX\bindings.json`，可以自己备份或删掉重来。

## 旧的按路径替换（保留）

之前那套「按 event 路径放文件」仍然可用：

```
CustomSFX\Default\char\madeline\jump.wav
CustomSFX\Default\char\madeline\jump\01.wav
CustomSFX\Default\char\madeline\jump\02.wav（同名文件夹随机抽播）
```

路径不区分大小写，支持 `.wav` / `.ogg` / `.mp3`。不想要这套的话，`CustomSFX\Default\` 留空就行。

## 目录结构

```
CelesteCustomSfxMod\
├── CustomSfxReplacer.csproj
├── Source\
│   ├── CustomSfxReplacerModule.cs   # 模块、菜单
│   ├── CustomSfxSettings.cs         # 设置项
│   ├── SfxSlots.cs                  # 预置实体表
│   ├── SfxReplacer.cs               # 钩子、FMOD 播放、绑定、导入
│   └── FileDialog.cs                # 原生文件选择框
├── Dialog\
│   ├── English.txt
│   └── Simplified Chinese.txt
├── CustomSFX\
│   ├── Import\                      # 导入的音频
│   ├── Default\                     # 旧按路径替换用的默认包
│   └── bindings.json                # 实体 ↔ 文件绑定（运行时生成）
├── everest.yaml
└── dist\CustomSfxReplacer\          # 可分发成品
```

## 工作方式

- 用 Everest 钩子拦 `On.Celeste.Audio.Play` 的五个重载。
- 先查「实体绑定」：命中就播放绑定的文件；否则走旧的按路径映射；都没有就透传原版。
- 播放用 `FMOD.Studio.System.getLowLevelSystem` 拿到底层 `FMOD.System`，`createSound` + `playSound`，并缓存 `FMOD.Sound`。
- 通道音量每帧跟随 `Audio.SfxVolume`（VCA `vca:/gameplay_sfx`），暂停静音、调音量都会同步。
- 文件加载失败、绑定文件丢失时，退回原版音效，不会吞声音。
- `Unload()` 里注销全部钩子、停止通道、`release()` 全部 `FMOD.Sound`。

## 重新编译

```powershell
cd E:\DeepSeekWork\CelesteCustomSfxMod
dotnet build -c Release
```

部署：

```powershell
$src = "E:\DeepSeekWork\CelesteCustomSfxMod"
$dst = "E:\SteamLibrary\steamapps\common\Celeste\Mods\CustomSfxReplacer"
Copy-Item "$src\bin\Release\CustomSfxReplacer.dll" "$dst\Code\" -Force
Copy-Item "$src\everest.yaml" $dst -Force
Copy-Item "$src\Dialog" $dst -Recurse -Force
```

（工程里 `CelestePath` 默认指向本机安装目录；换机器时改 csproj 里的 `CelestePath`，或 `dotnet build -c Release -p:CelestePath=...`。）

## 限制

- 只替换一次性音效（Play 系列）；BGM、环境循环走 `Loop`/`SetMusic`，不在范围内。
- 文件对话框是 Windows 原生 `comdlg32`，只在 Windows 下可用。
- 换文件后要重新导入或点重载才会重新加载（播放中的旧通道会停掉）。
