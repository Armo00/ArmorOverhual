# Editor Site Switch

在 KSP 1.12.5 的 VAB 或 SPH 底部工具栏点 KSCSwitcher 的白色发射台图标。搜索场址并点一行即可切换，按 Esc 关闭。窗口可拖动。卡纳维拉尔角、文昌、拜科努尔置顶，支持中英文搜索。列表、经纬度、地形和朝向均来自 KSCSwitcher 2.2 实际加载的配置。

切换影响当前存档的整个 KSC，沿用追踪站的 LastKSC 持久化机制。选择场址会将 VAB 发射设施重置为 LaunchPad，SPH 重置为 Runway，包括之前选了 Kerbal Konstructs 异地设施的情况。只打开窗口不会改变选择。切换不会发射或重新加载载具，也不会改动其他 KK 基地的位置。

## 编译与安装

在 KSP 根目录执行以下命令。构建依赖本机 KSP 和 KSCSwitcher 程序集，Kerbal Konstructs 可选。编译输出和中间文件位于 GameData 外。

~~~powershell
dotnet build GameData/zzzArmorOverhual/Source/EditorSiteSwitch/EditorSiteSwitch.csproj -c Release
Copy-Item -LiteralPath BuildArtifacts/EditorSiteSwitch/bin/EditorSiteSwitch.dll -Destination GameData/zzzArmorOverhual/Plugins/EditorSiteSwitch.dll
~~~

下次启动游戏加载。排查时在 KSP.log 搜索 [EditorSiteSwitch]，核对切换前后场址、设施和 KSC 坐标。

## 游戏内验收

1. 在 VAB 装入载具，选择文昌，再选拜科努尔，确认编辑内容保留。选择文昌发射，核对实际起点位于文昌。
2. 在 SPH 选择 Cape，确认使用当地跑道。返回追踪站和重读存档后检查当前场址。
3. 若安装 KK，先选一个外地发射台，再用此窗口选择 RSS 场址。确认下一次发射使用新场址。只打开并关闭窗口时应保留原发射台。
