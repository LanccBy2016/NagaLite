# NagaLite

雷蛇 Naga Pro 鼠标的轻量配置工具。单文件 exe，无后台、无自启、不写任何文件，只读写鼠标板载 5 个配置槽。

- 作者：**Lancc**
- GitHub：[https://github.com/LanccBy2016/NagaLite](https://github.com/LanccBy2016/NagaLite)
- 协议：MIT

> 非官方工具，与 Razer 无关联，未使用其任何代码或授权。

## 适用范围（请务必先读）

- **仅适用于 Windows 系统**（.NET Framework 4.x；蓝牙用到 WinRT GATT 接口）
- **仅适配雷蛇 娜迦梵蛇专业版 Razer Naga Pro（12 个侧键）**：有线 PID `0x008F`、2.4G PID `0x0090`、蓝牙 PID `0x0092`
- **未适配其它雷蛇鼠标，也未适配其它型号的娜迦梵蛇**（侧键布局、灯区、命令集都不同，写错可能改坏板载配置）
- 本工具自带的 5 个配置槽名称（白/红/绿/蓝/青）及 12 键默认映射是针对上述鼠标的

## 用法

直接运行 `NagaLite.exe`（.NET Framework 4.x，系统自带，无需安装运行库）。

- 支持 **有线 / 2.4G / 蓝牙** 三种连接，功能一致
- 关闭窗口即退出，设置全部保存在鼠标板载槽里

## 界面

### 主界面

![主界面](UI1-主界面.png)

- **配置文件**：5 个板载槽，下拉切换；点铅笔图标可重命名，名字写入 exe 同目录 `names.ini`（仅存 5 个名字，板载无名称字段）
- **DPI / 回报率 / 休眠时长**：按槽读写的 DPI 档位（点 DPI 卡片编辑 5 档数值）、设备级回报率与休眠
- **灯光**：灯效 静态 / 响应 / 呼吸 / 光谱 / 波浪；颜色块（静态、响应 1 色，呼吸 2 色）；亮度 0–100%（0 即关灯，不改效果）；速度（响应 / 呼吸 / 波浪）
- **按键映射**：当前槽 12 个侧键，点击进入编辑映射
- **刷新状态**：手动从鼠标读回当前状态（界面默认实时跟随当前槽）

### 宏管理

![宏管理](UI2-宏管理.png)

- 板载宏存在鼠标里、整只鼠标共用一份（当前槽侧键可绑定任意一条）；侧键绑定按配置槽保存
- 左侧为宏列表（`+ 新建宏`），右侧为当前宏的名称与步骤编辑器
- 支持 `● 录制`（可录鼠标移动）、`＋ 按键`（含 Ctrl/Shift/Alt 组合）、`＋ 延时`、`＋ 鼠标`（左键/右键/滚轮/鼠标移动）
- 单击步骤可修改（延时行原位输入；按键重新捕获；移动改 X/Y），右键可复制/上移/下移/删除，`Del` 删除选中步骤
- 点「保存」才写入鼠标，写完逐字节回读校验；宏名称存 exe 同目录 `macros.ini`（不进仓库）

### 编辑映射

![编辑映射](UI3-编辑映射.png)

- 动作类型：鼠标按键（左键/右键/中键/后退/前进）、键盘按键（支持组合键捕获）、宏
- 绑定宏时可选播放方式：播放一次 / 按住期间 / 切换开/关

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
