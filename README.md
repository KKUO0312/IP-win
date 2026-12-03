# ConnectivityWidget (IP-win)

轻量级 Windows 原生 WPF 桌面连通性测试小组件（单文件 `.exe`，无黑框、零额外运行库依赖）。

## 功能特性

- **4 项固定并行探测**：`Gemini`、`Cloudflare`、`GitHub`、`Antigravity`
  - 绿点 = 连通，红点 = 不通，均实时显示出口/连接 IP
  - 鼠标悬停显示 HTTP 状态码、耗时及路由器链路
- **自定义网址搜索框**：输入任意域名/网址自动探测连通性与实际出口 IP（支持回车立即检测）
- **OpenClash 接口联动（可选）**：复制 `config.example.json` 为 `config.json` 并填写路由器 OpenClash 面板地址与密钥，即可在 Fake-IP 模式下直接显示真实链式出口 IP 与路由链路
- **系统托盘驻留**：不在任务栏占位置，驻留右下角隐藏图标区；支持拖动记忆位置、窗口置顶、开机自启
- **可切换自动刷新频率**：右键菜单支持 `1 分钟` / `10 分钟` / `30 分钟` / `1 小时` / `关闭`

## 快速使用

1. 直接运行 `ConnectivityWidget.exe`；
2. 如需对接路由器 OpenClash 面板，在同目录将 `config.example.json` 复制为 `config.json` 并填入你的 `openclash_url` 与 `openclash_secret`；
3. 如需自行编译，在 Windows PowerShell 运行 `.\build.ps1`（使用系统内置 `.NET Framework 4.x csc.exe`）。
