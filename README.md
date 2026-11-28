# 游戏长按助手

用快捷键切换鼠标长按、连点和左 Ctrl 长按的 Windows 小工具。适合需要一直按住左键加速，或者想让左右键以不同速度重复点击的场景。

**[下载 Windows 免安装版](https://github.com/StraycatQ/game-hold-assistant/releases/latest/download/GameHoldAssistant.exe)** · [查看版本记录](https://github.com/StraycatQ/game-hold-assistant/releases)

![游戏长按助手主窗口，显示六项快捷键和左右键的连点频率](docs/images/game-hold-assistant.png)

图中使用了自定义快捷键，左右键连点均设为每分钟 240 次。

## 使用

把 `GameHoldAssistant.exe` 放进可写入的文件夹，双击打开，再切换到游戏。按一次快捷键启动对应操作，再按一次停止。窗口最小化后快捷键仍然生效。

| 操作 | 首次运行的默认快捷键 |
| --- | --- |
| 左键长按 | F8 |
| 左 Ctrl 长按 | F9 |
| 右键长按 | Alt + 3 |
| 左键连点 | Alt + 4 |
| 右键连点 | Alt + 5 |
| 全部停止 | F10 |

点击窗口里的快捷键按钮，再按想用的组合，例如 `Ctrl + Shift + K`。按 Esc 可取消改键。两个连点频率可以分别设置为 **1–1200 次/分钟**，默认各为 120 次/分钟。设置保存在程序旁的 `快捷键.ini`。

正在长按或连点的状态会显示为红色。同一鼠标键从长按切换到连点时，助手会先松开它。按“全部停止”或正常退出窗口，会停止连点并释放助手按住的键。程序通过 Windows 的模拟输入接口工作，实际响应取决于目标应用。

## 从源码构建

在装有 .NET Framework 4.x C# 编译器的 Windows 电脑上，打开 PowerShell，在仓库目录运行：

```powershell
.\build.ps1
```

生成的文件位于 `dist\GameHoldAssistant.exe`。构建脚本使用本机编译器、仓库里的 C# 源码和图标，可以离线运行。

## 参与贡献

欢迎通过 [Issues](https://github.com/StraycatQ/game-hold-assistant/issues) 提建议或报告问题，也欢迎提交 Pull Request。反馈快捷键或显示问题时，请附上 Windows 版本、使用的组合键和复现步骤；界面裁切问题也请注明显示缩放比例。

本项目采用 [MIT 许可证](LICENSE)。
