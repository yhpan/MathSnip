# MathSnip — 轻量级绿色公式识别工具

一款面向 Windows 的绿色免安装数学公式识别软件（类似 Mathpix Snip），单文件运行、安全加密、支持云端免费/低价视觉 API 与纯本地离线 ONNX 双引擎。

## 核心特性

1. **绿色便携、免安装**
   - 基于本机 Windows .NET Desktop Runtime，单文件 `.exe` 仅十余 MB，解压即用，配置与历史记录保存于同目录 `data/` 文件夹，不写注册表。
2. **双识别引擎自由切换**
   - **云端视觉 API**：支持 **Google Gemini（免费额度）**、**硅基流动 SiliconFlow（国内直连 Qwen-VL）**、**阿里云百炼** 及 **自定义 OpenAI 兼容接口（含本地 Ollama）**。API Key 使用 Windows **DPAPI** 本机加密存储。
   - **纯本地离线 ONNX（RapidLaTeXOCR）**：支持在设置页一键从 ModelScope 国内镜像下载开源模型（约 179 MB），之后可**完全断网离线识别**，截图不上传任何服务器，零费用、绝对隐私。
3. **4 种可编辑复制格式 + MS Word 原生公式**
   - 纯 LaTeX（无包裹）
   - 行内公式 `$ ... $`
   - 行间公式 `$$ ... $$`
   - `\begin{equation} ... \end{equation}`
   - 每行均支持 **一键复制**、**行内微调编辑** 与 **放大多行编辑**（修改后自动同步所有格式并实时重新渲染）。
   - **Copy MS Word**：将 Presentation MathML（`CF_HTML` + `MathML` 剪贴板格式）写入剪贴板，在 Word 中直接 `Ctrl+V` 即可粘贴为原生可编辑公式。
   - **Copy PNG / Save PNG**：基于内置离线 KaTeX 渲染高质量公式图片并一键复制或保存。
4. **高精度截图与原图对比**
   - 支持 Per-Monitor V2 高 DPI 多屏截图遮罩、剪贴板粘贴图片（`Ctrl+V`）、打开本地图片、历史记录翻页及 `Show Original` 原图对比。

## 目录结构（绿色运行时）

```text
publish/
├── MathSnip.exe            # 主程序（单文件绿色可执行程序）
├── data/                   # 自动生成的便携配置与历史记录
│   ├── config.json         # 设置与 DPAPI 加密后的 API Key
│   ├── history.json        # 最近识别历史索引
│   └── images/             # 截图缓存
└── models/                 # 可选：离线 ONNX 模型目录
    └── rapid_latex_ocr/
        ├── image_resizer.onnx
        ├── encoder.onnx
        ├── decoder.onnx
        └── tokenizer.json
```

## 源码编译与打包

```powershell
dotnet publish MathSnip.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
