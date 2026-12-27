# CloudSuite · 大型舰队优化

Windows · Cosmoteer 0.30.5a · v0.9.0-beta · Single player

CloudSuite reduces repeated crew, logistics, construction and blueprint queries in large fleets. See the [English and Chinese feature and installation notes](docs/Workshop.md).

## 安装

1. 备份存档。退出游戏，将 CloudCrew、CloudLogistics、CloudBuild、CloudParts、CloudBeam、CloudHeat、CloudProfiler 旧模块移出模组目录。避免同时运行修改相同方法的补丁。
2. 按 [YAML](https://steamcommunity.com/sharedfiles/filedetails/?id=3577650065) 的说明安装并启用加载器。标题画面应显示 with YAML。建议配合 [ModDeck 1.2.0](https://steamcommunity.com/sharedfiles/filedetails/?id=3857300692) 和 YAML 1.4.4 使用。
3. 从 Releases 下载 CloudSuite_0.9.0-beta.zip，解压到游戏模组管理器打开的用户模组目录。确认只有一层 CloudSuite 文件夹，里面有 mod.rules 和 CloudSuite.dll。也可以使用创意工坊订阅版，二者只装一份。
4. 启用模组，核对来源后信任 CloudSuite.dll，彻底退出并重启游戏。联机未经验证。

## 配置

| 功能 | 默认 | 行为 |
| --- | --- | --- |
| 船员与交易 | 开 | 减少稳定岗位和重复运输检查，部分派工重试延后 |
| 仓库物流 | 开 | 缓存资源来源并跳过无效搜索，影响玩家和 NPC |
| 建造与拆除 | 开 | 复用局部就绪判定，无相关任务时跳过遍历 |
| 蓝图 | 开 | 复用状态读取委托 |
| 换热器缓存、隐藏发光 | 各自关闭 | 缓存覆盖格或减少特效，可能改变视觉反馈 |
| 热网均摊、隐藏蒸汽 | 各自关闭 | 每 0.5 游戏秒分摊散热，改变局部热分布。隐藏蒸汽需要启用均摊，也可能影响音效 |
| 工程臂直连 | 关 | 所有阵营可穿敌盾，简化光束特效和声音。细线刷新默认 100 毫秒，可调 50–500 毫秒 |
| 性能分析 | 关 | 增加运行开销，日志可能记录舰名 |

ModDeck 中的总开关默认开启。除细线刷新间隔外，改动均需重启。若启动时无法读取 ModDeck，程序按默认配置运行。要完全停用，请在游戏模组列表禁用 CloudSuite 并重启。

## 排查与反馈

查看 %LOCALAPPDATA% 下 CloudSuite.log 的最新启动段。ModDeck GetAll 表示读取到了设置，Requested 表示已请求加载，具体执行情况需核对模块日志。Unsupported game build 表示游戏程序集与目标版本不一致，补丁不会加载。反馈时请说明版本、启用项、操作步骤、游戏倍率和实际模拟速度。分享前清理路径、账号、舰名等隐私信息。

## 本地构建

安装 .NET 10 SDK。PowerShell 在仓库根目录执行以下命令，替换为本机路径。

~~~powershell
.\build.ps1 -GameBin "D:\SteamLibrary\steamapps\common\Cosmoteer\bin" -HarmonyPath "D:\SteamLibrary\steamapps\workshop\content\799600\3577650065\0Harmony.dll"
~~~

GameBin 应包含原始 Cosmoteer.dll 和 HalflingCore.dll。HarmonyPath 指向实际 0Harmony.dll。脚本在 refs 生成仅供编译的引用副本，输出 CloudSuite/CloudSuite.dll。不要把 refs 放进游戏或发布包。目标游戏程序集 MVID 为 fd7c0bba-64d3-40b4-a571-bf8b34eb4277。升级游戏后需重新检查补丁签名和行为。

作者 · 坠云阁主。
整合版已通过单人生涯模式实测，包括大规模跨船物资转移、ModDeck 全功能配置及运行期间的光束刷新间隔调整。多人游戏兼容性尚未验证。

AI Disclosure / AI 使用声明
本模组采用 AI 辅助开发。作者负责优化思路、算法逻辑设计、游戏行为分析、压力测试及实际效果验收。大部分代码实现、编译调试与性能日志分析由 OpenAI ChatGPT 完成。模组运行期间不使用任何生成式 AI 服务。
This mod was developed with AI assistance. The author was responsible for optimization strategies, algorithm design, gameplay analysis, stress testing and in-game validation. Most of the implementation, compilation, debugging and performance log analysis was performed by OpenAI ChatGPT. No generative AI services are used at runtime.
