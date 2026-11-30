# 游戏长按助手

一个用全局快捷键控制鼠标长按、连点和左 Ctrl 长按的 Windows 小工具。需要游戏调速时，可以把本机的 Cheat Engine（CE）放在助手侧栏，用快捷键切换倍速。

**[下载 Windows 免安装版](https://github.com/byowenwen/game-hold-assistant/releases/latest/download/GameHoldAssistant.exe)** · [下载可选 CE 配套脚本](https://github.com/byowenwen/game-hold-assistant/releases/latest/download/GameHoldStatus.lua) · [更新日志](CHANGELOG.md)

![主界面：左侧为简体中文 CE 面板，右侧为长按、连点、三个倍速档位和当前倍率](docs/images/game-hold-assistant-zh-CN.png)

## 开始使用

将 `GameHoldAssistant.exe` 放进可写入的文件夹，双击打开，再切换到游戏。按一次快捷键启动长按或连点，再按一次停止。正在运行的操作会显示为红色。点击频率可分别设置为每分钟 1–1200 次，首次运行时各为 120 次。

升级时，退出旧版助手，把新版 exe 放回原来的文件夹。保留旁边的 `快捷键.ini` 和已有的 `快捷键.记录*.ini` 文件，即可沿用自己的设置。使用 CE 的用户也请更新下方的配套脚本。

## 默认快捷键

| 操作 | 快捷键 |
| --- | --- |
| 左键长按 / 左 Ctrl 长按 / 右键长按 | Alt + 1 / Alt + 2 / Alt + 3 |
| 左键连点 / 右键连点 | Alt + Q / Alt + W |
| 停止连点并松开长按 | Alt + S |
| 停止变速，恢复 1× | Ctrl + S |
| 全部停止（连点、长按和变速） | Ctrl + Alt + S |
| 显示 / 隐藏助手 | Alt + X |
| 倍速档位一 / 二 / 三 | Ctrl + 1 / Ctrl + 2 / Ctrl + 3 |

左键点击快捷键框，再按想用的按键组合即可改键。右键点击可解绑，录入中按 Esc 可取消。窗口隐藏后，全局快捷键仍然有效；也可以双击通知区域的助手图标恢复窗口。

## 设置与记录

![设置页：CE 显示位置、顶部菜单位置、三条配置记录和重置快捷键按钮](docs/images/settings.png)

最多可以保存三套配置，分别命名。每条记录包括全部快捷键及未绑定项、左右键点击频率和三个倍速档位。覆盖或读取前会弹出静音确认框。读取早期仅含快捷键的记录时，会沿用当前频率和档位。

“重置快捷键”可恢复上表中的默认绑定，保留点击频率、倍率和已存记录。如果目标快捷键被其他程序占用，助手会提示具体组合并保留当前绑定。

## 可选的 CE 集成

长按和连点可直接使用。如需调速和 CE 数值界面，请使用安装在默认目录的 64 位 Cheat Engine 7.7。

1. 从同一个 Release 下载 `GameHoldStatus.lua`，放入 `C:\Program Files\Cheat Engine\autorun\`。升级时替换旧脚本，然后重新打开助手。
2. 点击 CE 面板左上角的电脑图标，选择正在运行的单机游戏进程。数值扫描与编辑可在这个面板内操作。
3. 在助手中设置三个档位的倍率（0.10×–16.00×），用对应快捷键切换。主面板和独立置顶窗口都会以大字显示 CE 读回的倍率，下方显示进程名。

在“设置”里可以把 CE 放在左侧、右侧或独立标签页。分栏时拖动分隔线可调宽度，点击“收起 CE / 展开 CE”会保留当前会话。顶部菜单可靠左、靠右，也可跟随分隔线贴在助手一侧。

## 从源码构建

在有 .NET Framework 4.x C# 编译器的 Windows 电脑上，从仓库目录运行：

```powershell
.\build.ps1
```

构建脚本使用本机编译器，输出 `dist\GameHoldAssistant.exe`。CE 配套脚本在仓库根目录。

## 参与贡献

欢迎通过 [Issues](https://github.com/byowenwen/game-hold-assistant/issues) 反馈问题或提交建议，也欢迎提交 Pull Request。反馈快捷键问题时请附上按键组合，反馈布局问题时请附上 Windows 显示缩放比例和界面截图。

本项目采用 [MIT 许可证](LICENSE)。
