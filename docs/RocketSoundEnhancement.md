# 发动机与 RCS 音效适配

本目录对应 `zz_RocketSoundEnhancement/`。适配基于 KSP 1.12.5、ModuleManager 4.3.0、Rocket Sound Enhancement 0.9.13.0 和 RSE Default 1.3.1。所有补丁需要同时安装 RSE 和 RSE Default。音频沿用已安装的音库，不随 AO 分发。KIU 和 Armor Part Pack 的可选音效先执行，AO 在 `:FINAL` 中检查剩余缺口，同时移除与最终声层重复的旧音效。

## 文件分工

完整适配需要 KIU 和 Armor Part Pack 各自的 `zzz_RocketSoundEnhancement/Engines.cfg`、`RCS.cfg`。本机验证时采用 KIU `9140d4e3` 和 APP `b70abb2d`。这两套上游文件存在时优先使用它们的声层。旧安装缺少可选文件时，AO 还会处理 7 组没有匹配音源的喷口、2 组错误的变换名和 2 件共用发动机与 RCS 的零件，避免旧循环叠加。其余有传统声音的项目可能沿用原声。

| 文件 | 负责内容 |
| --- | --- |
| `00_SoundBank.cfg` | 为液体、固体、电推、涡轮、辅助推进及 RCS 定义可复用声层，按需要选择已安装的专用录音 |
| `10_Repairs.cfg` | 修正已经存在的重复模块、遗漏的发动机组、XLR129 模式及误挂的 RCS |
| `20_Engines.cfg` | 按最终发动机 ID 补齐持续声层，给确实缺少专用启动录音的部分补推力建立音 |
| `25_EffectEngines.cfg` | 对共用 KSX 标识的两台发动机分别绑定运行特效 |
| `30_PrimaryRCS.cfg` | 每件一套主喷口声层，按实际喷口数调节小输入响应和最大增益，并跟随 Block A 的安装选项开关音源 |
| `40_Loops.cfg` | 在指定零件的指定特效组里清理重叠循环，保留粒子、尾焰和分离效果 |
| `50_Events.cfg` | 清理重复点火、关机及熄火事件，避免正常关机触发爆炸音 |
| `60_SecondaryRCS.cfg` | 每个副喷口组分别配置一个 `AO_RCS_AUDIO` 和一个循环的 `RSE_AUDIO` |
| `99_End.cfg` | 在 MM 结束前移除临时声库节点 |

## 为什么要逐组检查

- RSE 0.9.13 的 `RSE_Engines` 按区分大小写的 `engineID` 取声层。一个零件有多台发动机时，未启用的模式也必须能查到。相同 ID 会让初始化的字典发生冲突。VenStockRevamp 的 `LVT15` 同一发动机写了两次 ID，实机字段最终为 `LV15`。普通 MM 引用只读到第一条，故单独读取第二条。这里保留发动机原始字段。
- `taurusNuclearEngine` 的两台发动机都使用 KSX，沿用各自的运行特效名接入 `RSE_AUDIO`。`KCLV_CZ2F_Fairing_Mid` 和 `KCLV_CZ6A_Fairing_Mid` 各有三台没有显式 ID 的分离电机，在没有已有选择器的前提下只给第二、第三台命名 `AOEject1` 和 `AOEject2`。
- `RSE_RCS` 仅读取第一组 `ModuleRCSFX`。第二个同名模块仍会跟踪第一组。KSP 逐喷口发送更新，直接连接单个 `RSE_AUDIO` 会让最后一个空闲喷口把整组写零。原生 `AUDIO_MULTI_POOL` 和 `AUDIO_MULTI` 的音源在当前组合下未进 RSE 的混音通道，后者长按时还会在采样末端断声。
- 主组输入为所有喷口归一化推力的平均值，输出又乘喷口数量。因此对整舱多喷口需要同时核对单喷低负荷和多喷并发。旧 `KK_SPX_F1S2FT` 升为 `ModuleRCSFX`，沿用原 `RSCtransform` 和白色喷气效果。`SEP_26_SHIP_CORE` 后组使用独立的 `aoAftRcs`，原喷口名称保持不变。
- `39Base` 及三个 KIU 发射台使用发动机模块驱动地面设施音效，保留专用声音。

### 轻推与型号切换

单个喷口以 5% 工作时，`nflv-rcs-aero-heavy-2` 的五个喷口传给曲线的平均值只有 0.01。沿用两端斜率为零的旧曲线时，曲线输出为 0.000298。乘 5、零件音量 0.43 和音效音量 0.5 后为 0.00032035。本机分组测试与延长的单独测试都看到播放进度递增，但读取的信号为零。将该型号纳入大喷口组使用的 `volumeFC` 曲线，保留满推倍率和录音。更换模型后，应核对实际喷口数，再更新测试中的参照数据。

能源号 Block A 回收头锥和两种设备舱要在组装时选用 `RcsOn` 才有喷口。默认的 `RcsOff` 将额定推力设为 0。RSE 0.9.13 的 `RSE_RCS.LateUpdate` 仍按各喷口的推力除以额定推力，导致音源在 0 / 0 的情况下循环，增益为 NaN。AO 只为这三件的零推力构型追加 B9 的 `moduleActive = false`，目标是 `RSE_RCS`。保留原本的喷口功率、外观、质量和切换条件。以后若增加零额定推力的整组开关，先检查同件是否还存在别的 RCS 组及其独立音效。

检查无声时先确认模块正在喷射。不同的 B9 与 RealFuels 选项可能更换工质、喷口功率或原有特效名称。检查发动机应核对最终 ID，检查主 RCS 应看第一组喷口的推力，检查副 RCS 应核对对应的运行事件和喷口模型名。

## 副喷口与安装

更新时同时安装 `Plugins/ArmorOverhaul.dll` 和整套 cfg。插件源码在 `Source/ArmorOverhaul/AORcsAudio.cs`。它是 KSP 的 EffectBehaviour，依靠原有喷射事件工作，不增加 PartModule，不轮询飞行器，不修改 RSE 的 DLL，也不需要额外安装一个插件。AO 加载时不依赖 RSE 程序集。移除整个 AO 程序集时有原生 `AUDIO_MULTI` 兼容路径，仅保证基本触发。旧版同名 AO 程序集无法通过 MM 的 `:NEEDS` 与新版区分，请勿混装。

每个副组都需要独立的 `runningEffectName`。该组的 `AO_RCS_AUDIO.transformName` 与对应 `thrusterTransformName` 相同。这个事件记录每个喷口的功率，在全组最大值改变时转给 `aoRcsSound_<runningEffectName>` 的 `RSE_AUDIO`，整组停喷时归零。这样同一组只用一个循环音源，长按不依赖单次采样时长。若模型缺少匹配喷口或接收器，会记录 `[AO] No RCS audio receiver or nozzles`。

AO 新增的发动机声层与副组接收器关闭了自身的梳状滤波。密集启停时曾观察到 RSE 的 AirSim 梳状滤波缓冲区异常。保留已有适配的滤波选项、全局音量与真空设置。排查时先看是否产生推力，再分别检查音源、混音组与最终监听设置。在远距离、真空、地图和座舱视角，源音量与耳机听感可以不同。

## 验证和维护

在这套安装根目录运行以下只读检查。更换配置后先让 KSP 重建缓存。

```powershell
powershell.exe -NoProfile -File .\GameData\zzzArmorOverhual\tests\RocketSoundEnhancement.Tests.ps1 -FullBuild
powershell.exe -NoProfile -File .\GameData\zzzArmorOverhual\tests\RcsAudio.Tests.ps1
```

第一项省略 `-FullBuild` 时只检查已经接入 RSE 的零件。完整模式还检查漏接、重复循环、副组绑定、误用关机爆炸音以及音频资源路径。可以用 `-CachePath` 指向留存的 MM 缓存。缺少 RSE 或 RSE Default 时不应以完整模式验收。第二项从部署的 AO 程序集读取喷口聚合器，验证事件注册、选装依赖、同组多喷口、无效索引以及停喷复位。

新装零件包后先查看最终缓存，再按引擎工作介质、任务和推力添加到现有选择器。保留专用录音，阀门、分离等非推进事件独立处理。多发动机切换、B9、RealFuels 与多组 RCS 要再到飞行场景核对。检查实际 `partPrefab` 的模块、ID、喷口个数和音源输出。仅检查缓存不能发现模型加载失败、运行期重写或没有喷口的情况。
