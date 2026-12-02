# CustomSfxReplacer

给 Everest 版《蔚蓝》（Celeste）用的轻量级 C# Mod：**在游戏内的 Mod Options 里，给某个音效实体换一个散装音频文件**，不用 FMOD Studio 重新打包 `.bank`，不用重启游戏。

覆盖两类声音：

- **一次性音效**（跳跃、冲刺、死亡、草莓……）：拦截 `Audio.Play` 的五个重载。
- **实体循环音**（凯文块冲锋/回程等）：拦截 `SoundSource.Play`，按 `_loop` 自动循环播放，实体停下/撞墙/离场即切。

## 安装

下载仓库根目录的 **`CustomSfxReplacer.zip`**，整个丢进 `Celeste\Mods\` 里，Everest 启动时会自动解压；或者解压后放成 `Mods\CustomSfxReplacer\`（`everest.yaml` 与 `Code\` 同级）。

## 怎么用（最省事）

启动游戏 → 主菜单 **Mod Options** → **CustomSfxReplacer**。

1. 点 **「导入音频文件…」**，选一个 `.wav` / `.ogg` / `.mp3`。文件会被复制进 `Mods\CustomSfxReplacer\CustomSFX\Import\`。
2. 在「移动 / 交互 / 界面 / 全部音效」里找到那一行，按确认键即可重新选文件（键位以游戏设置为准）。
   - **左键**：恢复原版（文件不删，先收起来）
   - **右键**：切回刚才收起来的那个文件
   - 已绑定自定义文件的行显示为**金色**；未绑定的写「原版」。
3. 进关卡听。

每个实体独立绑定，互不影响。绑定关系存在 `CustomSFX\bindings.json`。

## 菜单里还有什么

| 菜单项 | 作用 |
| --- | --- |
| 启用 | Mod 总开关 |
| 音效探针 | 屏幕左上角显示最近 6 条 `event:/...`（6 秒淡出，界面音过滤），同时写日志 |
| 试听按键 | 可绑定键。光标停在任意音效行时按它，播放**当前实际生效的**声音：有绑定就播你的文件，没有才播原版 |
| 探针开关按键 | 可绑定键。关卡内/菜单内都能快速开关探针 |
| 音效包 | 旧的按路径映射用的音效包切换 |
| 清空全部替换 | 删掉导入的音频副本、清空全部绑定（含被收起来的），一切回到原版 |

试听会临时解冻 `gameplay_sfx` 总线，并把其它正在播的原版实例逐个 `setPaused(true)`、环境音子总线 `bus:/gameplay_sfx/ambience` 一起停住，所以暂停菜单里只会响你试听的那一个；播完（或超过 2.5 秒）自动回收并恢复暂停。

## 预置的常见实体（节选）

| 菜单名 | 对应的原版音效（event 路径） |
| --- | --- |
| 跳跃 | `char/madeline/jump` |
| 冲刺（红 / 粉） | `char/madeline/dash_red_*`、`dash_pink_*` |
| 死亡 / 复活 | `char/madeline/death`、`revive` |
| 落地 / 墙跳 / 蹬墙 | `char/madeline/stand`、`jump_wall_*`、`wallslide` |
| 弹簧 / 草莓 / 金草莓 | `game/general/spring`、`strawberry_touch`、`strawberry_blue_touch` |
| 开关 / 钥匙 / 磁带 | `game/general/touchswitch_any`、`key_get`、`cassette_get` |
| 凯文块激活 / 冲锋 / 撞墙 / 回程 | `game/06_reflection/crushblock_*`（走 SoundSource） |

「全部音效」会反射 `Celeste.SFX` 自动补全（按角色 / 通用 / 各章节 / 再见 / 界面 / 其他分组），排除 music、env 与 ambience。

## 手动放文件

不想用对话框也行：把音频直接复制进 `Mods\CustomSfxReplacer\CustomSFX\Import\`，点一次「刷新导入列表」，再在实体行里选中它。

## 旧的按路径替换（保留）

```
CustomSFX\Default\char\madeline\jump.wav
CustomSFX\Default\char\madeline\jump\01.wav
CustomSFX\Default\char\madeline\jump\02.wav（同名文件夹随机抽播）
```

路径不区分大小写，支持 `.wav` / `.ogg` / `.mp3`。不想要这套的话，`CustomSFX\Default\` 留空即可。

## 目录结构

```
CelesteCustomSfxMod\
├── CustomSfxReplacer.csproj
├── Source\
│   ├── CustomSfxReplacerModule.cs   # 模块入口
│   ├── CustomSfxSettings.cs         # 设置项与菜单
│   ├── SfxSlots.cs                  # 实体表（精选 + 自动补全）
│   ├── SfxReplacer.cs               # 钩子、FMOD 播放、绑定、导入、探针、试听
│   └── FileDialog.cs                # 原生文件选择框
├── Dialog\                          # 中英文
├── CustomSFX\                       # 导入音频 / 旧包 / bindings.json
├── Tools\SlotTest\                  # 离线验证槽位表（反射读 SfxSlots，不启动游戏）
├── everest.yaml
└── dist\CustomSfxReplacer\          # 可直接丢进 Mods 的成品
```

## 工作方式

- 钩 `On.Celeste.Audio.Play`（5 个重载）与 `On.Celeste.SoundSource.Play/Stop/Removed/EntityRemoved/SceneEnd`。
- 先查实体绑定（含旧版 `auto_` id 兼容）→ 再查旧的按路径映射 → 都没有就透传原版。
- 播放用底层 `FMOD.System`：`createSound` + `playSound`，`FMOD.Sound` 按「文件 + 是否循环」缓存；`_loop` 用 `LOOP_NORMAL` + `setLoopCount(-1)`。
- 自定义循环音跟着 `SoundSource` 起停，音量跟 `Audio.SfxVolume`，暂停跟 `Audio.PauseGameplaySfx`。
- `CreateInstance` / `Loop` 也挂钩，只为试听时静音追踪，不做替换。
- `Unload()` 注销全部钩子、停通道、`release()` 全部 `FMOD.Sound`。

## 重新编译

```powershell
cd CelesteCustomSfxMod
dotnet build -c Release
```

部署（把 `bin\Release\CustomSfxReplacer.dll` 覆盖到 `Mods\CustomSfxReplacer\Code\`，`dialog` 一并复制即可）。

工程里 `CelestePath` 默认指向作者本机安装目录；换机器时改 csproj 或 `dotnet build -c Release -p:CelestePath=...`。

## 限制

- 替换覆盖 `Audio.Play` 与 `SoundSource.Play`；BGM、环境音（`SetMusic` / `SetAmbience` / `Audio.Loop`）**只参与试听静音，不做替换**。
- 文件对话框是 Windows 原生 `comdlg32`，仅 Windows。
- 换文件后要重新导入或点重载才会重新加载（播放中的旧通道会停掉）。
