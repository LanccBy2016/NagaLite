# NagaLite

雷蛇 Naga Pro 鼠标的轻量配置工具。单文件 exe，无后台、无自启、不写任何文件，只读写鼠标板载 5 个配置槽。

- 作者：**Lancc**
- GitHub：[https://github.com/LanccBy2016/NagaLite](https://github.com/LanccBy2016/NagaLite)
- 协议：MIT

> 非官方工具，与 Razer 无关联，未使用其任何代码或授权。

## 用法

直接运行 `NagaLite.exe`（.NET Framework 4.x，系统自带，无需安装运行库）。

- 支持 **有线 / 2.4G / 蓝牙** 三种连接，功能一致
- 关闭窗口即退出，设置全部保存在鼠标板载槽里

## 界面

- **配置文件**：5 个板载槽，下拉切换；`重命名` 仅本次运行有效（不落盘）
- **DPI / 回报率 / 休眠时长**：按槽读写的 DPI 档位（点 DPI 卡片编辑 5 档数值）、设备级回报率与休眠
- **灯光**：点开关控制灯开/关；灯效 静态 / 响应 / 呼吸 / 光谱 / 波浪；颜色块（静态、响应 1 色，呼吸 2 色）；亮度 0–100%（0 即关灯，不改效果）；速度（响应 / 呼吸 / 波浪）
- **按键映射**：当前槽 12 个侧键，点击修改
- **刷新状态**：手动从鼠标读回当前状态（界面默认实时跟随当前槽）

## 目录

| 文件 | 说明 |
|---|---|
| `NagaLite.exe` | 可执行程序（图标已内嵌） |
| `cs\NagaLite.cs` | 全部源码（C# WinForms 单文件） |
| `logo.ico` | 图标源 |
| `tools\roundico.cs` | 图标圆角处理工具 |

## 编译

用系统自带的 .NET Framework 4.x `csc.exe`（不需要 .NET SDK）：

```bat
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ ^
  /win32icon:logo.ico ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll ^
  /r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll ^
  /r:"C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.22621.0\Windows.winmd" ^
  /r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.WindowsRuntime.dll ^
  /out:NagaLite.exe cs\NagaLite.cs
```

`csc` 的 `System.Runtime.dll`、`Windows.winmd` 引用是蓝牙（WinRT GATT）需要的。编译前若程序在运行需先结束进程。

## 协议要点（实测）

**HID（有线 0x008F / 2.4G 0x0090）**，90 字节 feature report，tid 0x1F；**命令第一个参数字节通常是槽号**：

| 功能 | 命令 | 说明 |
|---|---|---|
| 读灯效 | `0x0F:0x82` | `[槽,5,0,0]` → effect/rate/count/RGB |
| 读亮度 | `0x0F:0x84` | `[槽,4,0]`（led 0 不支持） |
| 写灯效 | `0x0F:0x02` / `0x0F:0x03` | 静态走 `02 [槽,0,8,0,0,0]` + `03` 14 字节 RGB 行；响应 `02 [槽,zone,5,0,速度,1,r,g,b]`；呼吸/光谱/波浪/关同类 |
| 写亮度 | `0x0F:0x04` | `[槽, zone, 0..255]`，zone 5/4/1 |
| 按键 | `0x02:0x8C` 读 / `0x02:0x0C` 写 | `[槽, btn(0x40+i), 0, fn x7]` |
| DPI | `0x04:0x85/0x86` 读、`0x04:0x05/0x06` 写 | `[槽, ...]` |
| 回报率 | `0x00:0x85` 读 / `0x00:0x05` 写 | 设备级，1/2/4/8 = 1000/500/250/125 |
| 休眠 | `0x07:0x83` 读 / `0x07:0x03` 写 | 设备级，大端秒 |
| 其他 | `0x05:0x84` 当前槽、`0x05:0x80/81` 槽数列表、`0x02:0x83` 电量 | |

**蓝牙（protocol 30）**：服务 `52401523-…-6c6f4e36db1c`，写特征 `…524`，通知 `…525`，20 字节帧，状态字节在偏移 7。`0x10:0x83/0x85` 读灯效/亮度，`0x10:0x03/0x05` 写；帧带 profileId 按槽。坑：**亮度写 0 会清效果，必须把亮度 0 先写、效果 payload 后写**才能保住颜色。

## 注意

- 软件不保存任何本地配置（无 json/日志/缓存），改灯改键直接写进鼠标板载槽；重命名不持久
- 触发设备的操作放在无同步上下文的后台线程（蓝牙 WinRT 同步上下文会卡 UI）
- 蓝牙 GATT 句柄用完要 Dispose，否则下次 `FromIdAsync` 返回 null
